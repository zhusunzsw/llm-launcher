using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

public enum RunState { Idle, Starting, Running, Stopping, Stopped, Failed }

/// <summary>当前或最近一次运行会话的不可变快照。</summary>
public sealed record ActiveRun(
    long RunId,
    RunState State,
    LaunchPlan? Plan,
    DateTime? StartedAt,
    int? ExitCode,
    bool UserRequestedStop,
    string? Error);

/// <summary>停止结果。只有确认进程已经退出才算成功。</summary>
public readonly record struct StopResult(
    bool Stopped,
    bool ProcessStillRunning,
    int? ExitCode,
    string? Error)
{
    public bool Success => Stopped && !ProcessStillRunning;
}

/// <summary>一次确认后真正要启动的不可变快照。预览、进程参数与环境变量都从这里读取。</summary>
public sealed class LaunchPlan
{
    public required string EngineName { get; init; }
    public required string EngineDisplay { get; init; }
    public required string ModelDisplay { get; init; }
    public required string ModelPath { get; init; }
    public required string ModelFormat { get; init; }
    public required string BinaryPath { get; init; }
    public required string WorkingDirectory { get; init; }
    public required IReadOnlyList<string> Arguments { get; init; }
    public required IReadOnlyDictionary<string, string> Environment { get; init; }
    public required string DisplayCommand { get; init; }
    /// <summary>脱敏后的命令行：只给日志与界面预览；复制命令仍用 <see cref="DisplayCommand"/>。</summary>
    public required string LogCommand { get; init; }
    /// <summary>软件审计摘要：只含参数数量，绝不输出任何 token 或参数名。</summary>
    public string LogArgumentNames => LaunchPlanBuilder.SummarizeArgumentNames(Arguments);
    public string ParamSourceFile { get; init; } = string.Empty;
    public string ParameterTier { get; init; } = string.Empty;
    public required string LaunchFingerprint { get; init; }
    public EngineEndpoint? Endpoint { get; init; }
    public string? ApiKey { get; init; }
    public required EngineCapabilities Capabilities { get; init; }
    public int? PortOverride { get; init; }
}

/// <summary>把当前选择与参数结果收成一份 <see cref="LaunchPlan"/>。纯逻辑，不启动进程。</summary>
public static class LaunchPlanBuilder
{
    private static readonly IReadOnlyDictionary<string, string> EmptyEnv =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>());

    public static LaunchPlan Build(Engine engine, Model model, Param? param,
                                   IReadOnlyDictionary<string, string>? env,
                                   int? portOverride = null,
                                   string parameterTier = "")
    {
        var args = BuildArgs(engine, model, param, portOverride);
        var frozenArgs = Array.AsReadOnly(args.ToArray());
        var frozenEnv = FreezeEnv(env);
        var capabilities = engine.Capabilities;
        var paramSource = capabilities.ModelParameterMode == ModelParameterMode.ConfigFile
            ? string.Empty : param?.SourceFile ?? string.Empty;
        return new LaunchPlan
        {
            EngineName = engine.Name,
            EngineDisplay = engine.Display,
            ModelDisplay = model.Display,
            ModelPath = model.Path,
            ModelFormat = engine.ModelFormat,
            BinaryPath = engine.BinaryPath,
            WorkingDirectory = Path.GetDirectoryName(engine.BinaryPath) ?? Environment.CurrentDirectory,
            Arguments = frozenArgs,
            Environment = frozenEnv,
            DisplayCommand = engine.BinaryPath + " " + string.Join(" ", frozenArgs.Select(Quote)),
            LogCommand = engine.BinaryPath + " " + string.Join(" ", RedactArgs(frozenArgs.Select(Quote))),
            ParamSourceFile = paramSource,
            ParameterTier = parameterTier,
            LaunchFingerprint = Fingerprint(engine, model, capabilities, frozenArgs, frozenEnv,
                                            paramSource, parameterTier),
            Endpoint = LaunchProbe.FindEndpoint(frozenArgs),
            ApiKey = LaunchProbe.FindApiKey(frozenArgs),
            Capabilities = capabilities,
            PortOverride = portOverride,
        };
    }

    /// <summary>拼参数。确认预览与进程启动共用，端口覆盖只改这一份结果。</summary>
    public static List<string> BuildArgs(Engine engine, Model model, Param? param, int? portOverride = null)
    {
        var args = new List<string>();

        var capabilities = engine.Capabilities;
        switch (capabilities.ModelParameterMode)
        {
            case ModelParameterMode.Positional:
                args.Add(model.Path);
                break;
            case ModelParameterMode.ConfigFile:
                if (!string.IsNullOrWhiteSpace(capabilities.ModelArgFlag))
                    args.Add(capabilities.ModelArgFlag);
                args.Add(model.Path);
                break;
            default:
                if (!string.IsNullOrWhiteSpace(capabilities.ModelArgFlag))
                    args.Add(capabilities.ModelArgFlag);
                args.Add(model.Path);
                break;
        }

        if (capabilities.ModelParameterMode != ModelParameterMode.ConfigFile &&
            param is { HasFile: true, Args.Count: > 0 })
            args.AddRange(param.Args);
        else
            args.AddRange(engine.DefaultArgs);

        if (portOverride is { } np)
        {
            var at = -1;
            var inline = false;
            for (var i = 0; i < args.Count; i++)
            {
                if (args[i] == "--port" && i + 1 < args.Count)
                {
                    at = i + 1;
                    inline = false;
                }
                else if (args[i].StartsWith("--port=", StringComparison.Ordinal))
                {
                    at = i;
                    inline = true;
                }
            }
            if (at >= 0)
                args[at] = inline
                    ? "--port=" + np.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : np.ToString(System.Globalization.CultureInfo.InvariantCulture);
            else { args.Add("--port"); args.Add(np.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        }

        return args;
    }

    private static string Fingerprint(
        Engine engine, Model model, EngineCapabilities capabilities,
        IReadOnlyList<string> args, IReadOnlyDictionary<string, string> env,
        string paramSource, string parameterTier)
    {
        var sb = new StringBuilder();
        void Add(string key, string? value) =>
            sb.Append(key).Append(':').Append(value?.Length ?? -1).Append(':')
              .Append(value).Append('\n');

        Add("engine", engine.Name);
        Add("binary", engine.BinaryPath);
        try
        {
            var binary = new FileInfo(engine.BinaryPath);
            if (binary.Exists)
            {
                Add("binary-size", binary.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Add("binary-ticks", binary.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        catch { }
        Add("model", model.Path);
        long modelSize = model.SizeBytes;
        long modelTicks = model.Modified.Ticks;
        try
        {
            var currentModel = new FileInfo(model.Path);
            if (currentModel.Exists)
            {
                modelSize = currentModel.Length;
                modelTicks = currentModel.LastWriteTimeUtc.Ticks;
            }
        }
        catch { }
        Add("model-size", modelSize.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add("model-ticks", modelTicks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add("tier", parameterTier);
        Add("param-source", paramSource);
        Add("model-mode", capabilities.ModelParameterMode.ToString());
        Add("model-flag", capabilities.ModelArgFlag);
        Add("log-parser", capabilities.LogParser.ToString());
        Add("stream-usage", capabilities.SupportsStreamUsage.ToString());
        Add("metrics", capabilities.Metrics.ToString());
        Add("web-ui", capabilities.WebUiEnabled + ":" + capabilities.WebUiPath);
        Add("engine-version", capabilities.VersionTag);
        Add("aux-prefix", capabilities.AuxModelPrefix);
        foreach (var arg in args) Add("arg", arg);
        foreach (var flag in capabilities.ModelFlags) Add("model-flag-set", flag);
        foreach (var flag in capabilities.PathValueFlags) Add("path-flag-set", flag);
        foreach (var kv in env.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            Add("env-key", kv.Key);
            Add("env-value", kv.Value);
        }

        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))[..6]);
    }

    private static IReadOnlyDictionary<string, string> FreezeEnv(IReadOnlyDictionary<string, string>? env)
    {
        if (env is not { Count: > 0 }) return EmptyEnv;

        var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in env)
            if (!string.IsNullOrWhiteSpace(kv.Key))
                copy[kv.Key] = kv.Value;
        return new ReadOnlyDictionary<string, string>(copy);
    }

    /// <summary>IR-05：日志与预览不许带凭据 flag 的值（分离与 = 两种写法都覆盖，flag 名大小写不敏感）。</summary>
    private static readonly string[] SecretFlags =
    {
        "--api-key", "-api-key", "--apikey", "--api_key",
        "--token", "--hf-token", "--password", "--secret",
    };

    /// <summary>
    /// 只生成 argc/switches/values 三个数量，绝不输出任何 token 或参数名。
    /// 未知参数的值即使呈开关外形，也无法借摘要泄露；已知密钥参数仍按值计数并跳过。
    /// </summary>
    internal static string SummarizeArgumentNames(IReadOnlyList<string> arguments)
    {
        var switches = 0;
        var values = 0;
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i] ?? string.Empty;
            if (!TryGetSwitchName(argument, out var name, out var inlineValue))
            {
                values++;
                continue;
            }

            switches++;
            if (inlineValue)
            {
                values++;
                continue;
            }

            if (i + 1 < arguments.Count &&
                (IsSecretSwitch(name) || !LooksLikeSwitch(arguments[i + 1])))
            {
                values++;
                i++;
            }
        }

        return $"argc={arguments.Count.ToString(CultureInfo.InvariantCulture)}; " +
               $"switches={switches.ToString(CultureInfo.InvariantCulture)}; " +
               $"values={values.ToString(CultureInfo.InvariantCulture)}";
    }

    private static bool TryGetSwitchName(string argument, out string name, out bool inlineValue)
    {
        name = string.Empty;
        inlineValue = false;
        if (string.IsNullOrEmpty(argument) || argument[0] != '-') return false;
        var length = argument.IndexOf('=');
        if (length < 0) length = argument.Length;
        if (length <= 1 || length > 128) return false;
        for (var i = 1; i < length; i++)
        {
            var c = argument[i];
            if (!char.IsLetterOrDigit(c) && c != '-' && c != '_') return false;
        }
        name = argument[..length];
        inlineValue = length < argument.Length;
        return true;
    }

    private static bool IsSecretSwitch(string name)
        => SecretFlags.Any(flag => string.Equals(flag, name, StringComparison.OrdinalIgnoreCase));

    private static bool LooksLikeSwitch(string? argument)
    {
        if (string.IsNullOrEmpty(argument) || argument[0] != '-') return false;
        // 负数不是开关；交给调用方按值计数并跳过。
        return argument.Length > 1 && !char.IsDigit(argument[1]);
    }

    private static IEnumerable<string> RedactArgs(IEnumerable<string> quotedArgs)
    {
        var hideNext = false;
        foreach (var a in quotedArgs)
        {
            if (hideNext) { hideNext = false; yield return "***"; continue; }

            var bare = a.Trim('"');
            var eq = bare.IndexOf('=');
            var flag = eq >= 0 ? bare[..eq] : bare;
            if (!IsSecretSwitch(flag))
            {
                yield return a;
                continue;
            }

            if (eq >= 0) yield return bare[..eq] + "=***";
            else { hideNext = true; yield return a; }
        }
    }

    /// <summary>环境变量名像凭据（KEY / TOKEN / SECRET / PASSWORD）时，日志里也不写值。</summary>
    internal static bool IsSecretEnvKey(string key) =>
        key.Contains("key", StringComparison.OrdinalIgnoreCase)
        || key.Contains("token", StringComparison.OrdinalIgnoreCase)
        || key.Contains("secret", StringComparison.OrdinalIgnoreCase)
        || key.Contains("password", StringComparison.OrdinalIgnoreCase);

    /// <summary>IR-05：[env] 日志行里的值，凭据类键名打码。</summary>
    internal static string LogEnvValue(string key, string value) =>
        IsSecretEnvKey(key) ? "***" : value;

    private static string Quote(string a) =>
        a.Length > 0 && !a.Any(char.IsWhiteSpace) && a.IndexOf('"') < 0
            ? a
            : "\"" + a.Replace("\"", "\\\"") + "\"";

    internal static void RunSelfTest()
    {
        var engine = new Engine
        {
            Name = "selftest",
            Display = "selftest",
            ModelFormat = "gguf",
            BinaryPath = @"C:\selftest\server.exe",
            BinaryName = "server",
            DefaultArgs = new[] { "--host", "127.0.0.1", "--port", "8080" },
            Capabilities = EngineCapabilities.Create(
                "gguf", "-m", "llama", false, "none", true, "/", null, null),
        };
        var model = new Model
        {
            Display = "model",
            Path = @"C:\selftest\model.gguf",
        };
        var param = new Param
        {
            SourceFile = @"C:\selftest\model.txt",
            Args = { "--host", "127.0.0.1", "--port", "8080" },
        };
        var sourceEnv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["TEST_ENV"] = "1",
        };

        var plan = Build(engine, model, param, sourceEnv);
        Check(plan.Arguments.Take(2).SequenceEqual(new[] { "-m", model.Path }), "launch plan model flag");
        Check(plan.Endpoint is { DeclaredHost: "127.0.0.1", Port: 8080 }, "launch plan endpoint");
        Check(plan.Environment["TEST_ENV"] == "1", "launch plan env copy");
        Check(plan.LaunchFingerprint.Length == 12, "launch fingerprint length");
        Check(plan.LogArgumentNames == "argc=6; switches=3; values=3",
              "launch argument audit returns counts only");
        Check(!plan.LogArgumentNames.Contains("-m", StringComparison.Ordinal) &&
              !plan.LogArgumentNames.Contains("--host", StringComparison.Ordinal) &&
              !plan.LogArgumentNames.Contains("--port", StringComparison.Ordinal),
              "launch argument audit excludes every token and name");
        Check(!plan.LogArgumentNames.Contains(model.Path, StringComparison.Ordinal) &&
              !plan.LogArgumentNames.Contains("127.0.0.1", StringComparison.Ordinal) &&
              !plan.LogArgumentNames.Contains("8080", StringComparison.Ordinal),
              "launch argument audit excludes values and paths");
        Check(Build(engine, model, param, sourceEnv).LaunchFingerprint == plan.LaunchFingerprint,
              "launch fingerprint stable");
        Check(Build(engine, model, param, sourceEnv, parameterTier: "fast").LaunchFingerprint !=
              plan.LaunchFingerprint, "parameter tier changes fingerprint");
        sourceEnv["TEST_ENV"] = "2";
        Check(plan.Environment["TEST_ENV"] == "1", "launch plan env freeze");

        var overridden = Build(engine, model, param, null, 9090);
        Check(overridden.Endpoint is { DeclaredHost: "127.0.0.1", Port: 9090 }, "launch plan port override");
        Check(overridden.DisplayCommand.Contains("9090", StringComparison.Ordinal), "launch plan preview");

        var inlineParam = new Param
        {
            SourceFile = @"C:\selftest\inline.txt",
            Args =
            {
                "--host=127.0.0.1",
                "--port=8081",
                "--api-key=inline-key,unused",
            },
        };
        var inline = Build(engine, model, inlineParam, null, 9091);
        Check(inline.Endpoint is { DeclaredHost: "127.0.0.1", Port: 9091 }, "launch plan inline endpoint override");
        Check(inline.ApiKey == "inline-key", "launch plan inline api key");
        Check(inline.Arguments.Any(a => a == "--port=9091"), "launch plan inline port rewritten");
        Check(inline.DisplayCommand.Contains("inline-key", StringComparison.Ordinal), "launch plan copy keeps key");
        Check(!inline.LogCommand.Contains("inline-key", StringComparison.Ordinal), "launch plan log command hides key");
        Check(inline.LogCommand.Contains("--api-key=***", StringComparison.Ordinal), "launch plan log command redacts");
        Check(inline.LogArgumentNames == "argc=5; switches=4; values=4" &&
              !inline.LogArgumentNames.Contains("--api-key", StringComparison.Ordinal) &&
              !inline.LogArgumentNames.Contains("inline-key", StringComparison.Ordinal),
              "launch argument audit omits inline flag names and values");
        Check(IsSecretEnvKey("HF_TOKEN") && !IsSecretEnvKey("TEST_ENV"), "launch plan secret env key");

        var upperParam = new Param
        {
            SourceFile = @"C:\selftest\upper.txt",
            Args = { "--API-KEY=upper-key" },
        };
        Check(!Build(engine, model, upperParam, null, 9091).LogCommand.Contains("upper-key", StringComparison.Ordinal),
              "launch plan log command hides upper-case key");

        var separateParam = new Param
        {
            SourceFile = @"C:\selftest\separate.txt",
            Args = { "--api-key", "separate-key" },
        };
        var separate = Build(engine, model, separateParam, null, 9091);
        Check(!separate.LogCommand.Contains("separate-key", StringComparison.Ordinal),
              "launch plan log command hides separated key");
        Check(separate.LogCommand.Contains("--api-key ***", StringComparison.Ordinal),
              "launch plan log command keeps separated flag");
        Check(separate.LogArgumentNames == "argc=6; switches=3; values=3" &&
              !separate.LogArgumentNames.Contains("--api-key", StringComparison.Ordinal) &&
              !separate.LogArgumentNames.Contains("separate-key", StringComparison.Ordinal),
              "launch argument audit omits separated flag names and values");
        Check(separate.DisplayCommand.Contains("separate-key", StringComparison.Ordinal),
              "launch plan copy keeps separated key");
        var customSecretParam = new Param
        {
            SourceFile = @"C:\selftest\custom-secret.txt",
            Args = { "--custom-credential", "custom-secret-value", "--prompt-file", @"C:\private\prompt.txt" },
        };
        var customSecretPlan = Build(engine, model, customSecretParam, null);
        Check(customSecretPlan.LogArgumentNames == "argc=6; switches=3; values=3" &&
              !customSecretPlan.LogArgumentNames.Contains("--custom-credential", StringComparison.Ordinal) &&
              !customSecretPlan.LogArgumentNames.Contains("--prompt-file", StringComparison.Ordinal) &&
              !customSecretPlan.LogArgumentNames.Contains("custom-secret-value", StringComparison.Ordinal) &&
              !customSecretPlan.LogArgumentNames.Contains(@"C:\private\prompt.txt", StringComparison.Ordinal),
              "launch argument audit excludes custom credentials, names, and paths");
        Check(SummarizeArgumentNames(new[] { "--metrics", "-ngl", "-1" }) ==
              "argc=3; switches=2; values=1",
              "launch argument audit counts switches and negative values");
        Check(SummarizeArgumentNames(new[] { "--api-key", "--do-not-leak", "--metrics" }) ==
              "argc=3; switches=2; values=1",
              "launch argument audit counts switch-looking known secret values");

        const string credentialSentinel = "CUSTOM-CREDENTIAL-SENTINEL";
        var tokenFreeAudit = SummarizeArgumentNames(new[]
        {
            "--custom-credential", credentialSentinel,
            "--custom-secondary", "--s3cr3t",
            "--prompt-file", "--private",
        });
        Check(tokenFreeAudit == "argc=6; switches=5; values=1" &&
              !tokenFreeAudit.Contains(credentialSentinel, StringComparison.Ordinal) &&
              !tokenFreeAudit.Contains("--custom-credential", StringComparison.Ordinal) &&
              !tokenFreeAudit.Contains("--s3cr3t", StringComparison.Ordinal) &&
              !tokenFreeAudit.Contains("--private", StringComparison.Ordinal),
              "launch argument audit never emits custom credential sentinels or switch-looking values");
        Check(LogEnvValue("HF_TOKEN", "secret") == "***" && LogEnvValue("TEST_ENV", "1") == "1",
              "launch plan env log value");
        Check(!inline.Arguments.Contains("--port"), "launch plan inline port not appended");

        var positionalEngine = new Engine
        {
            Name = "positional",
            Display = "positional",
            ModelFormat = "ninfer",
            BinaryPath = @"C:\selftest\ninfer.exe",
            BinaryName = "ninfer",
            DefaultArgs = Array.Empty<string>(),
            Capabilities = EngineCapabilities.Create(
                "ninfer", string.Empty, "ninfer", false, "none", true, "/", null, null),
        };
        var positional = Build(positionalEngine, model, null, null);
        Check(positional.Arguments[0] == model.Path, "launch plan positional model");

        var configEngine = new Engine
        {
            Name = "config",
            Display = "config",
            ModelFormat = "strata",
            BinaryPath = @"C:\selftest\run.cmd",
            BinaryName = "run",
            DefaultArgs = Array.Empty<string>(),
            Capabilities = EngineCapabilities.Create(
                "strata", "--config", "strata", true, "strata", true, "/", null, null),
        };
        var config = Build(configEngine, model, null, null);
        Check(config.Arguments.Take(2).SequenceEqual(new[] { "--config", model.Path }), "launch plan config flag");
        var configWithTxt = Build(configEngine, model, param, null);
        Check(!configWithTxt.Arguments.Contains("--host") && configWithTxt.ParamSourceFile.Length == 0,
              "config mode ignores external txt params");
        var forcedPositional = new Engine
        {
            Name = "forced-positional",
            Display = "forced-positional",
            ModelFormat = "ninfer",
            BinaryPath = @"C:\selftest\ninfer.exe",
            BinaryName = "ninfer",
            DefaultArgs = Array.Empty<string>(),
            Capabilities = EngineCapabilities.Create(
                "ninfer", "--ignored", "ninfer", false, "none", true, "/", null, null,
                modelParameterMode: "positional"),
        };
        var forcedPositionalPlan = Build(forcedPositional, model, null, null);
        Check(forcedPositionalPlan.Arguments[0] == model.Path &&
              !forcedPositionalPlan.Arguments.Contains("--ignored"),
              "explicit positional mode ignores model flag");
        Check(new EngineEndpoint("127.0.0.1", 8080).WebUiUrl() == "http://127.0.0.1:8080/",
              "web ui root path");
        Check(new EngineEndpoint("127.0.0.1", 8080).WebUiUrl("chat") == "http://127.0.0.1:8080/chat",
              "web ui custom path");
        var wildcard = new EngineEndpoint("0.0.0.0", 8080);
        Check(wildcard.Display == "0.0.0.0:8080" && wildcard.ConnectHost == "127.0.0.1",
              "wildcard endpoint keeps display and connects loopback");
        var ipv6 = new EngineEndpoint("[::1]", 8080);
        Check(ipv6.ConnectHost == "::1" && ipv6.HttpHost == "[::1]" &&
              ipv6.MetricsUri.AbsoluteUri == "http://[::1]:8080/metrics",
              "ipv6 endpoint brackets");
        Check(LaunchProbe.FindEndpoint(new[] { "--host", "127.0.0.1", "--port", "70000" }) is null,
              "endpoint rejects invalid port");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("LaunchPlan selftest failed: " + name);
    }
}
