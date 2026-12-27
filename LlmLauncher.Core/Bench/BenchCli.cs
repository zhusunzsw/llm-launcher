using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

/// <summary>
/// 无界面测速入口（LlmLauncher.exe --bench）。AI 调参协议里「一次测量」的最小单元：
/// 解析引擎/模型/参数档 → 生成与 GUI 完全一致的启动计划 → 起引擎（或 --attach 复用）→ 跑基准 → 落 JSON。
/// 只依赖 Core，不碰 Avalonia；参数语义全部复用 GUI 的同一批 Core 原语。
/// </summary>
public static class BenchCli
{
    private const string UsageHint =
        "用法：LlmLauncher.exe --bench --engine <引擎> --model <模型> [--profile fast|standard|full] [--dry-run]（--help 查看全部参数）";

    private const string HelpText = @"无界面测速（AI 调参的测量单元）。

用法：
  LlmLauncher.exe --bench --engine <名称> --model <模型> [选项]
  LlmLauncher.exe --bench --attach --endpoint http://127.0.0.1:8080 [--model <模型>]

选择：
  --engine <名称>       引擎名或显示名（--attach 时可省略）
  --model <模型>        模型显示名 / 文件名 / 完整路径（--attach 时可省略）
  --tier <标签>         参数档标签（模型 Presets 里的 Tag）
  --param-file <路径>   直接指定参数文件（优先于参数档）
  --profile <档位>      fast | standard | full（默认 fast）
  --port <端口>         覆盖参数文件里的端口
  --endpoint <地址>     http://host:port 或 host:port
  --api-key <key>       客户端鉴权 key（不改引擎启动参数；改引擎用 --arg）
  --arg <token>         追加一个引擎参数（可重复）

运行：
  --dry-run             只打印启动计划，不启动引擎
  --attach              直接测已运行的服务（不启动、不停止）
  --rounds <n>          正式轮数（覆盖 config 的 测速.rounds）
  --max-tokens <n>      单场景最长输出（覆盖 config 的 测速.maxTokens）
  --timeout <秒>        单请求超时（覆盖 config 的 测速.timeoutSeconds）
  --out <路径>          把完整结果 JSON 写到文件
  --no-history          不写 bench-history.csv
  --help                显示本帮助

退出码：0 成功；1 启动/就绪/致命失败；2 用法或配置错误；3 有场景失败；130 已取消。";

    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Regex SecretKey = new("TOKEN|KEY|SECRET|PASSWORD",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>CLI 层退出码（与 GUI 无关，供脚本/调参协议消费）。</summary>
    private static class ExitCode
    {
        public const int Ok = 0;
        public const int Failed = 1;
        public const int Usage = 2;
        public const int ScenariosFailed = 3;
        public const int Cancelled = 130;
    }

    private sealed class CliOptions
    {
        public string Engine = "";
        public string Model = "";
        public string Tier = "";
        public string ParamFile = "";
        public string EndpointText = "";
        public EngineEndpoint? Endpoint;
        public string ApiKey = "";
        public string Out = "";
        public BenchLevel Level = BenchLevel.Fast;
        public int? Rounds;
        public int? MaxTokens;
        public int? Timeout;
        public int? Port;
        public bool DryRun;
        public bool Attach;
        public bool NoHistory;
        public bool Help;
        public readonly List<string> ExtraArgs = new();
    }

    private sealed record ResolvedSelection(
        Engine Engine,
        Model Model,
        Param Param,
        IReadOnlyDictionary<string, string> Environment,
        LaunchPlan Plan,
        string TierLabel);

    /// <summary>Ctrl+C 处理器要停的 runner；只有运行阶段才非空。</summary>
    private sealed class RunnerSlot
    {
        public BenchmarkRunner? Runner;
    }

    // ================= 入口 =================

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (!TryParse(args, out var options, out var error))
        {
            stderr.WriteLine(error);
            stderr.WriteLine(UsageHint);
            return ExitCode.Usage;
        }

        if (options.Help)
        {
            stdout.WriteLine(HelpText);
            return ExitCode.Ok;
        }

        try
        {
            return Execute(options, stdout, stderr);
        }
        catch (Exception ex)
        {
            stderr.WriteLine("基准运行失败：" + ex.Message);
            return ExitCode.Failed;
        }
    }

    // ================= 参数解析（纯函数，自检直接用） =================

    private sealed class UsageException : Exception
    {
        public UsageException(string message) : base(message) { }
    }

    private static bool TryParse(string[] args, out CliOptions options, out string error)
    {
        options = new CliOptions();
        error = "";
        try
        {
            ParseArgs(args, options);
            return true;
        }
        catch (UsageException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void ParseArgs(string[] args, CliOptions options)
    {
        var i = 0;
        string? Next()
        {
            if (i >= args.Length) return null;
            return args[i++];
        }

        while (i < args.Length)
        {
            var flag = args[i++];
            string? value;
            switch (flag)
            {
                case "--help":
                case "-h":
                case "/?":
                    options.Help = true;
                    continue;
                case "--dry-run":
                    options.DryRun = true;
                    continue;
                case "--attach":
                    options.Attach = true;
                    continue;
                case "--no-history":
                    options.NoHistory = true;
                    continue;
                case "--engine":
                    value = Next();
                    if (value is null) throw new UsageException("--engine 缺少值");
                    options.Engine = value;
                    continue;
                case "--model":
                    value = Next();
                    if (value is null) throw new UsageException("--model 缺少值");
                    options.Model = value;
                    continue;
                case "--tier":
                    value = Next();
                    if (value is null) throw new UsageException("--tier 缺少值");
                    options.Tier = value;
                    continue;
                case "--param-file":
                    value = Next();
                    if (value is null) throw new UsageException("--param-file 缺少值");
                    options.ParamFile = value;
                    continue;
                case "--profile":
                    value = Next();
                    if (value is null) throw new UsageException("--profile 缺少值");
                    if (!TryParseProfile(value, out var level))
                        throw new UsageException("--profile 只接受 fast|standard|full：" + value);
                    options.Level = level;
                    continue;
                case "--rounds":
                    value = Next();
                    if (value is null) throw new UsageException("--rounds 缺少值");
                    if (!TryParseInt(value, 1, 10, out var rounds)) throw new UsageException("--rounds 必须为 1..10：" + value);
                    options.Rounds = rounds;
                    continue;
                case "--max-tokens":
                    value = Next();
                    if (value is null) throw new UsageException("--max-tokens 缺少值");
                    if (!TryParseInt(value, 1, 1_000_000, out var maxTokens)) throw new UsageException("--max-tokens 必须为 1..1000000：" + value);
                    options.MaxTokens = maxTokens;
                    continue;
                case "--timeout":
                    value = Next();
                    if (value is null) throw new UsageException("--timeout 缺少值");
                    if (!TryParseInt(value, 1, 3600, out var timeout)) throw new UsageException("--timeout 必须为 1..3600 秒：" + value);
                    options.Timeout = timeout;
                    continue;
                case "--port":
                    value = Next();
                    if (value is null) throw new UsageException("--port 缺少值");
                    if (!TryParseInt(value, 1, 65535, out var port)) throw new UsageException("--port 必须为 1..65535：" + value);
                    options.Port = port;
                    continue;
                case "--endpoint":
                    value = Next();
                    if (value is null) throw new UsageException("--endpoint 缺少值");
                    options.EndpointText = value;
                    continue;
                case "--api-key":
                    value = Next();
                    if (value is null) throw new UsageException("--api-key 缺少值");
                    options.ApiKey = value;
                    continue;
                case "--out":
                    value = Next();
                    if (value is null) throw new UsageException("--out 缺少值");
                    options.Out = value;
                    continue;
                case "--arg":
                    value = Next();
                    if (value is null) throw new UsageException("--arg 缺少值");
                    options.ExtraArgs.Add(value);
                    continue;
                default:
                    throw new UsageException("未知参数：" + flag);
            }
        }

        if (options.Help) return;

        if (!options.Attach)
        {
            if (string.IsNullOrWhiteSpace(options.Engine)) throw new UsageException("缺少 --engine");
            if (string.IsNullOrWhiteSpace(options.Model)) throw new UsageException("缺少 --model");
        }

        if (options.EndpointText.Length > 0)
        {
            if (!TryParseEndpoint(options.EndpointText, out var endpoint))
                throw new UsageException("无法解析 --endpoint：" + options.EndpointText + "（应形如 http://127.0.0.1:8080）");
            options.Endpoint = endpoint;
        }

        if (options.Attach && options.Endpoint is null)
            throw new UsageException("--attach 需要 --endpoint");

        if (options.ParamFile.Length > 0 && !File.Exists(options.ParamFile))
            throw new UsageException("--param-file 不存在：" + options.ParamFile);
    }

    private static bool TryParseProfile(string text, out BenchLevel level)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "fast":
                level = BenchLevel.Fast;
                return true;
            case "standard":
                level = BenchLevel.Standard;
                return true;
            case "full":
                level = BenchLevel.Full;
                return true;
            default:
                level = BenchLevel.Fast;
                return false;
        }
    }

    private static bool TryParseInt(string text, int min, int max, out int value)
    {
        value = 0;
        return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
               && value >= min && value <= max;
    }

    private static bool TryParseEndpoint(string text, out EngineEndpoint endpoint)
    {
        endpoint = default;
        var value = text.Trim();
        if (value.Length == 0) return false;

        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
                return false;
            endpoint = new EngineEndpoint(uri.Host, uri.Port);
            return true;
        }

        // host:port，兼容 [::1]:8080
        var colon = value.LastIndexOf(':');
        if (colon <= 0 || colon == value.Length - 1) return false;
        var host = value[..colon].Trim();
        if (host.Length == 0) return false;
        if (!int.TryParse(value[(colon + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) ||
            port is < 1 or > 65535) return false;
        endpoint = new EngineEndpoint(host, port);
        return true;
    }

    // ================= 主流程 =================

    private static int Execute(CliOptions options, TextWriter stdout, TextWriter stderr)
    {
        var cfg = new ConfigService();
        var snapshot = cfg.LoadSnapshot();
        var catalog = new CatalogService().Scan(cfg.Current, 0, snapshot.Diagnostics);

        ResolvedSelection? selection = null;
        EngineEndpoint endpoint;
        if (!options.Attach)
        {
            var launchPort = options.Port;
            if (options.Endpoint is { } probeEndpoint)
            {
                if (launchPort is not null && launchPort != probeEndpoint.Port)
                {
                    stderr.WriteLine($"--port {launchPort} 与 --endpoint 的端口 {probeEndpoint.Port} 不一致");
                    return ExitCode.Usage;
                }
                launchPort = probeEndpoint.Port;
            }
            if (!TryResolve(cfg, catalog, options, launchPort, stderr, out selection))
                return ExitCode.Usage;
            var declared = options.Endpoint ?? selection.Plan.Endpoint;
            if (declared is null)
            {
                stderr.WriteLine("无法确定引擎端口：请在参数文件里写 --port，或用 --port / --endpoint 指定");
                return ExitCode.Usage;
            }
            endpoint = declared.Value;
        }
        else
        {
            endpoint = options.Endpoint!.Value;
        }

        var apiKey = options.ApiKey.Length > 0 ? options.ApiKey : selection?.Plan.ApiKey ?? "";

        if (options.DryRun)
            return DryRun(options, cfg, selection, endpoint, stdout);

        return options.Attach
            ? RunAttach(options, cfg, endpoint, apiKey, stdout, stderr)
            : RunFull(options, cfg, selection!, endpoint, apiKey, stdout, stderr);
    }

    private static bool TryResolve(ConfigService cfg, CatalogSnapshot catalog, CliOptions options, int? port,
                                   TextWriter stderr, out ResolvedSelection selection)
    {
        selection = null!;

        var engine = catalog.Engines.FirstOrDefault(e =>
            e.Name.Equals(options.Engine, StringComparison.OrdinalIgnoreCase) ||
            e.Display.Equals(options.Engine, StringComparison.OrdinalIgnoreCase));
        if (engine is null)
        {
            stderr.WriteLine("找不到引擎：" + options.Engine);
            stderr.WriteLine(catalog.Engines.Count == 0
                ? "配置里没有可用引擎（检查 config.json 的 引擎目录）"
                : "可用引擎：" + string.Join("、", catalog.Engines.Select(e => e.Name)));
            return false;
        }

        var models = catalog.ModelsFor(engine.Name);
        var model = models.FirstOrDefault(m => MatchesModel(m, options.Model));
        if (model is null)
        {
            stderr.WriteLine($"引擎 {engine.Name} 下找不到模型：{options.Model}");
            stderr.WriteLine(models.Count == 0
                ? "该引擎没有可用模型（检查 config.json 的 模型目录）"
                : "可用模型：" + string.Join("、", models.Select(m => m.Display)));
            return false;
        }

        ParamTier? preset = null;
        if (options.Tier.Length > 0)
        {
            preset = model.Presets.FirstOrDefault(p => p.Tag.Equals(options.Tier, StringComparison.OrdinalIgnoreCase));
            if (preset is null)
            {
                stderr.WriteLine($"模型 {model.Display} 没有参数档：{options.Tier}");
                stderr.WriteLine(model.Presets.Count == 0
                    ? "该模型没有 .档.txt 参数档"
                    : "可用参数档：" + string.Join("、", model.Presets.Select(p => p.Tag)));
                return false;
            }
        }

        var tierTag = preset is not null ? preset.Tag : model.HasParamFile ? "" : null;
        var tierLabel = engine.ModelIsConfigFile
            ? "配置内参数"
            : preset is not null
                ? preset.Tag
                : model.HasParamFile ? "默认" : "引擎默认";

        var read = ParamSelectionReader.Read(new ParamService(), cfg, engine, model, tierTag,
            catalog.ModelDir, catalog.TemplateDir, catalog.ModelFormats, tierLabel);
        if (options.ParamFile.Length > 0)
        {
            var explicitRead = new ParamService().Read(Path.GetFullPath(options.ParamFile),
                catalog.ModelDir, catalog.TemplateDir, engine, catalog.ModelFormats);
            read = new ParamSelection(explicitRead.Param, read.Environment,
                LaunchPlanBuilder.Build(engine, model, explicitRead.Param, read.Environment, port, tierLabel),
                explicitRead.Diagnostics);
        }

        var param = read.Param ?? new Param();
        Engine buildEngine = engine;
        if (options.ExtraArgs.Count > 0)
        {
            // 有参数文件时追加到参数 token 末尾；否则追加到引擎默认参数末尾。
            // 都发生在 Build 之前，LaunchFingerprint 才能覆盖 --arg（否则历史 CSV 会把不同参数混成一条）。
            if (!engine.ModelIsConfigFile && param.HasFile && param.Args.Count > 0)
                param = CloneParam(param, options.ExtraArgs);
            else
                buildEngine = CloneEngine(engine, options.ExtraArgs);
        }

        var plan = LaunchPlanBuilder.Build(buildEngine, model, param, read.Environment,
            port, tierLabel);
        selection = new ResolvedSelection(engine, model, param, read.Environment, plan, tierLabel);
        return true;
    }

    private static bool MatchesModel(Model model, string want)
    {
        if (model.Display.Equals(want, StringComparison.OrdinalIgnoreCase)) return true;
        if (model.Path.Equals(want, StringComparison.OrdinalIgnoreCase)) return true;
        if (Path.GetFileName(model.Path).Equals(want, StringComparison.OrdinalIgnoreCase)) return true;
        if ((model.Display + Path.GetExtension(model.Path)).Equals(want, StringComparison.OrdinalIgnoreCase)) return true;
        return Path.GetFileName(model.Display).Equals(want, StringComparison.OrdinalIgnoreCase);
    }

    private static Param CloneParam(Param source, IReadOnlyList<string> extra)
    {
        var clone = new Param { SourceFile = source.SourceFile, ProfileSource = source.ProfileSource };
        clone.Args.AddRange(source.Args);
        clone.Args.AddRange(extra);
        clone.Rewritten.AddRange(source.Rewritten);
        return clone;
    }

    private static Engine CloneEngine(Engine source, IReadOnlyList<string> extra) => new()
    {
        Name = source.Name,
        Display = source.Display,
        ModelFormat = source.ModelFormat,
        BinaryPath = source.BinaryPath,
        BinaryName = source.BinaryName,
        DefaultArgs = source.DefaultArgs.Concat(extra).ToArray(),
        Capabilities = source.Capabilities,
    };

    // ================= dry-run =================

    private static int DryRun(CliOptions options, ConfigService cfg, ResolvedSelection? selection,
                              EngineEndpoint endpoint, TextWriter stdout)
    {
        var root = new JsonObject
        {
            ["schema"] = 1,
            ["generatedAt"] = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            ["dryRun"] = true,
            ["selection"] = SelectionJson(options, selection, endpoint),
        };
        JsonNode? plan = selection is null ? null : PlanJson(selection, cfg);
        root["plan"] = plan;

        var json = root.ToJsonString(IndentedJson);
        if (options.Out.Length > 0) WriteOut(options.Out, json);
        stdout.WriteLine(json);
        return ExitCode.Ok;
    }

    // ================= 全流程：起引擎 → 测 → 停 =================

    private static int RunFull(CliOptions options, ConfigService cfg, ResolvedSelection selection,
                               EngineEndpoint endpoint, string apiKey, TextWriter stdout, TextWriter stderr)
    {
        if (TcpAccepts(endpoint))
        {
            stderr.WriteLine($"端口 {endpoint.Port} 已有服务在监听；可用 --port 换端口，或加 --attach 直接测已有服务");
            return ExitCode.Usage;
        }

        var cts = new CancellationTokenSource();
        var slot = new RunnerSlot();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
            slot.Runner?.Stop();
        };
        var hooked = TryHookCancel(onCancel);

        var launch = new LauncherService();
        var startedUtc = DateTime.UtcNow;
        var results = new List<BenchScenarioResult>();
        BenchOptions? benchOptions = null;
        var exitCode = ExitCode.Ok;
        var exitReason = "ok";
        try
        {
            launch.Output.LineAdded += entry => stderr.WriteLine("[engine] " + entry.Text);
            var runId = launch.Start(selection.Plan, out var startError);
            if (runId == 0)
            {
                stderr.WriteLine("启动引擎失败：" + startError);
                exitCode = ExitCode.Failed;
                exitReason = "start-failed";
                return exitCode;
            }

            stderr.WriteLine($"[bench] 引擎已启动（run #{runId}），等待就绪…");
            var ready = ReadyProbe.WaitAsync(endpoint, apiKey, TimeSpan.FromSeconds(120), cts.Token)
                                  .GetAwaiter().GetResult();
            if (!ready.Ready)
            {
                stderr.WriteLine("引擎未就绪：" + ReadyReason(ready));
                exitCode = ExitCode.Failed;
                exitReason = "not-ready";
                return exitCode;
            }

            var requestModel = string.IsNullOrWhiteSpace(cfg.Current.Benchmark.Model)
                ? ready.ModelId ?? ""
                : cfg.Current.Benchmark.Model;
            benchOptions = BuildOptions(cfg, options, selection.Plan.LaunchFingerprint,
                selection.Plan.EngineDisplay, selection.Plan.ModelDisplay, requestModel,
                selection.TierLabel, selection.Plan.Capabilities.SupportsStreamUsage);
            var service = new BenchmarkService(launch.Output, runId);
            exitCode = RunBench(benchOptions, service, endpoint, apiKey, cts, slot, results, stderr);
            exitReason = ReasonOf(exitCode);
            return exitCode;
        }
        catch (OperationCanceledException)
        {
            exitCode = ExitCode.Cancelled;
            exitReason = "cancelled";
            return exitCode;
        }
        catch (Exception ex)
        {
            stderr.WriteLine("测速失败：" + ex.Message);
            exitCode = ExitCode.Failed;
            exitReason = "run-failed";
            return exitCode;
        }
        finally
        {
            if (hooked) TryUnhookCancel(onCancel);
            StopEngine(launch, stderr);
            WriteReport(options, cfg, selection, endpoint, benchOptions, results,
                exitReason, startedUtc, stdout);
        }
    }

    // ================= attach：只测已有服务 =================

    private static int RunAttach(CliOptions options, ConfigService cfg, EngineEndpoint endpoint,
                                 string apiKey, TextWriter stdout, TextWriter stderr)
    {
        var cts = new CancellationTokenSource();
        var slot = new RunnerSlot();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
            slot.Runner?.Stop();
        };
        var hooked = TryHookCancel(onCancel);
        var startedUtc = DateTime.UtcNow;
        var results = new List<BenchScenarioResult>();
        BenchOptions? benchOptions = null;
        var exitCode = ExitCode.Ok;
        var exitReason = "ok";
        try
        {
            var probe = ReadyProbe.ProbeAsync(endpoint, apiKey, cts.Token).GetAwaiter().GetResult();
            if (!probe.Ready)
            {
                stderr.WriteLine("服务未就绪：" + ReadyReason(probe));
                exitCode = ExitCode.Failed;
                exitReason = "not-ready";
                return exitCode;
            }

            var requestModel = options.Model.Length > 0 ? options.Model : probe.ModelId ?? "";
            benchOptions = BuildOptions(cfg, options, "attach:" + endpoint.Display,
                options.Engine.Length > 0 ? options.Engine : "attach", requestModel, requestModel, "", false);
            var service = new BenchmarkService(new EngineOutputHub(), 0);
            exitCode = RunBench(benchOptions, service, endpoint, apiKey, cts, slot, results, stderr);
            exitReason = ReasonOf(exitCode);
            return exitCode;
        }
        catch (OperationCanceledException)
        {
            exitCode = ExitCode.Cancelled;
            exitReason = "cancelled";
            return exitCode;
        }
        catch (Exception ex)
        {
            stderr.WriteLine("测速失败：" + ex.Message);
            exitCode = ExitCode.Failed;
            exitReason = "run-failed";
            return exitCode;
        }
        finally
        {
            if (hooked) TryUnhookCancel(onCancel);
            WriteReport(options, cfg, null, endpoint, benchOptions, results,
                exitReason, startedUtc, stdout);
        }
    }

    // ================= 跑基准 =================

    private static int RunBench(BenchOptions options, BenchmarkService service, EngineEndpoint endpoint,
                                string apiKey, CancellationTokenSource cts, RunnerSlot slot,
                                List<BenchScenarioResult> results, TextWriter stderr)
    {
        var runner = new BenchmarkRunner(service, endpoint, options.RequestModel,
            string.IsNullOrEmpty(apiKey) ? null : apiKey);
        slot.Runner = runner;
        var gate = new object();

        runner.LogLine += line => stderr.WriteLine("[bench] " + line);
        runner.ScenarioDone += result =>
        {
            lock (gate) results.Add(result);
            stderr.WriteLine("[bench] " + ProgressLine(result));
        };
        runner.AllDone += list =>
        {
            lock (gate)
            {
                results.Clear();
                results.AddRange(list);
            }
        };

        try
        {
            Task.Run(() => runner.Run(options)).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            // Stop() 走的就是取消路径；结果由下方统一判定
        }
        finally
        {
            slot.Runner = null;
        }

        lock (gate)
        {
            if (cts.IsCancellationRequested) return ExitCode.Cancelled;
            if (results.Any(r => r.Fatal)) return ExitCode.Failed;
            if (results.Any(r => r.Failed)) return ExitCode.ScenariosFailed;
            return ExitCode.Ok;
        }
    }

    private static string ProgressLine(BenchScenarioResult result)
    {
        var status = result.Fatal ? "致命失败" : result.Failed ? "失败" : result.Cancelled ? "已取消" : "完成";
        var text = result.Failed || result.Fatal
            ? (result.Error.Length > 0 ? result.Error : status)
            : $"decode {result.DecodeMed:0.0} tok/s · prefill {result.PrefillMed:0.0} tok/s · TTFT {result.TtftMed:0} ms";
        return $"{result.Name}：{status} · {text}";
    }

    private static string ReasonOf(int exitCode)
    {
        switch (exitCode)
        {
            case ExitCode.Ok: return "ok";
            case ExitCode.ScenariosFailed: return "failed-scenarios";
            case ExitCode.Cancelled: return "cancelled";
            default: return "fatal";
        }
    }

    private static string ReadyReason(BenchProbeResult probe)
        => probe.Reason.Length > 0 ? probe.Reason : "HTTP " + probe.StatusCode.ToString(CultureInfo.InvariantCulture);

    // ================= 选项 =================

    private static BenchOptions BuildOptions(ConfigService cfg, CliOptions options, string launchKey,
                                             string engineDisplay, string modelDisplay,
                                             string requestModel, string tierLabel,
                                             bool sendStreamOptions)
    {
        var configured = cfg.Current.Benchmark;
        var opt = new BenchOptions
        {
            Level = options.Level,
            Rounds = options.Rounds ?? (configured.Rounds > 0 ? configured.Rounds : 3),
            MaxTokens = options.MaxTokens ?? (configured.MaxTokens > 0 ? configured.MaxTokens : 1000),
            TimeoutSeconds = options.Timeout ?? (configured.TimeoutSeconds > 0 ? configured.TimeoutSeconds : 300),
            ReasoningEffort = configured.ReasoningEffort,
            SendStreamOptions = sendStreamOptions,
            KvPoolTokens = 16384,
            EngineDisplay = engineDisplay,
            ModelDisplay = modelDisplay,
            RequestModel = requestModel,
            ParameterTier = tierLabel,
            AppRoot = options.NoHistory ? "" : cfg.StateRoot,
            HistoryRuns = configured.HistoryRuns,
            CustomPrompt = configured.Prompt,
            ColdRun = !options.Attach,
            ShortOut = false,
            ReuseTest = false,
            PagingTest = false,
        };

        // 与 GUI 的三级矩阵一致：Fast 固定一条数数字场景；Standard 三语料 + 128/4K/16K；Full 再加 64K/并发/复用/换页。
        if (options.Level != BenchLevel.Fast)
        {
            opt.Corpora.Add(BenchCorpus.Counting);
            opt.Corpora.Add(BenchCorpus.RandomDigits);
            opt.Corpora.Add(BenchCorpus.Prose);
            opt.LadderTokens.Add(128);
            opt.LadderTokens.Add(4096);
            opt.LadderTokens.Add(16384);
            opt.ShortOut = true;
            if (options.Level == BenchLevel.Full)
            {
                opt.LadderTokens.Add(65536);
                opt.Concurrency.Add(2);
                opt.Concurrency.Add(4);
                opt.Concurrency.Add(8);
                opt.ReuseTest = true;
                opt.PagingTest = true;
            }
        }

        opt.HistoryFingerprint = BenchmarkRunner.RunFingerprint(launchKey, opt);
        return opt;
    }

    // ================= JSON 输出 =================

    private static void WriteReport(CliOptions options, ConfigService cfg, ResolvedSelection? selection,
                                    EngineEndpoint endpoint, BenchOptions? benchOptions,
                                    List<BenchScenarioResult> results, string exitReason,
                                    DateTime startedUtc, TextWriter stdout)
    {
        try
        {
            var report = BuildReport(options, cfg, selection, endpoint, benchOptions, results, exitReason, startedUtc);
            var json = report.ToJsonString(IndentedJson);
            if (options.Out.Length > 0) WriteOut(options.Out, json);
            stdout.WriteLine(SummaryJson(report, options).ToJsonString(CompactJson));
        }
        catch (Exception ex)
        {
            throw new IOException("写结果失败：" + ex.Message, ex);
        }
    }

    private static JsonObject BuildReport(CliOptions options, ConfigService cfg, ResolvedSelection? selection,
                                          EngineEndpoint endpoint, BenchOptions? benchOptions,
                                          List<BenchScenarioResult> results, string exitReason, DateTime startedUtc)
    {
        var report = new JsonObject
        {
            ["schema"] = 1,
            ["generatedAt"] = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            ["selection"] = SelectionJson(options, selection, endpoint),
        };
        report["plan"] = selection is null ? null : PlanJson(selection, cfg);
        report["options"] = benchOptions is null ? null : OptionsJson(benchOptions);
        report["scenarios"] = ScenariosJson(results);
        report["totals"] = new JsonObject
        {
            ["scenarios"] = results.Count,
            ["failed"] = results.Count(r => r.Failed || r.Fatal),
        };
        report["history"] = HistoryJson(benchOptions, startedUtc);
        report["exitReason"] = exitReason;
        return report;
    }

    private static JsonObject SummaryJson(JsonObject report, CliOptions options)
    {
        var summary = new JsonObject
        {
            ["schema"] = 1,
            ["generatedAt"] = report["generatedAt"]!.GetValue<string>(),
            ["selection"] = report["selection"]?.DeepClone(),
            ["totals"] = report["totals"]?.DeepClone(),
            ["history"] = report["history"]?.DeepClone(),
            ["exitReason"] = report["exitReason"]!.GetValue<string>(),
            ["out"] = options.Out.Length > 0 ? Path.GetFullPath(options.Out) : "",
        };
        return summary;
    }

    private static JsonObject SelectionJson(CliOptions options, ResolvedSelection? selection,
                                            EngineEndpoint endpoint)
        => new()
        {
            ["engine"] = selection?.Engine.Name ?? options.Engine,
            ["engineDisplay"] = selection?.Engine.Display ?? (options.Engine.Length > 0 ? options.Engine : "attach"),
            ["model"] = selection?.Model.Path ?? options.Model,
            ["modelDisplay"] = selection?.Model.Display ?? options.Model,
            ["profile"] = options.Level.ToString().ToLowerInvariant(),
            ["tier"] = selection?.TierLabel ?? "",
            ["endpoint"] = endpoint.Display,
            ["attach"] = options.Attach,
        };

    private static JsonObject PlanJson(ResolvedSelection selection, ConfigService cfg)
    {
        var plan = selection.Plan;
        return new JsonObject
        {
            ["engine"] = new JsonObject
            {
                ["name"] = plan.EngineName,
                ["display"] = plan.EngineDisplay,
                ["version"] = EngineVersion(cfg, plan.EngineName),
            },
            ["model"] = new JsonObject
            {
                ["path"] = plan.ModelPath,
                ["display"] = plan.ModelDisplay,
            },
            ["tier"] = plan.ParameterTier,
            ["paramSource"] = plan.ParamSourceFile,
            ["binary"] = plan.BinaryPath,
            ["workingDirectory"] = plan.WorkingDirectory,
            // 报告默认脱敏：--api-key 等凭据不得进入 --out 文件或 dry-run stdout。
            ["arguments"] = StringArray(LaunchPlanBuilder.RedactArguments(plan.Arguments)),
            ["environment"] = EnvironmentJson(plan.Environment),
            ["endpoint"] = plan.Endpoint?.Display ?? "",
            ["apiKeyPresent"] = !string.IsNullOrEmpty(plan.ApiKey),
            ["launchFingerprint"] = plan.LaunchFingerprint,
        };
    }

    private static string EngineVersion(ConfigService cfg, string engineName)
        => cfg.Current.Engines.TryGetValue(engineName, out var engine) ? engine.VersionTag : "";

    private static JsonObject EnvironmentJson(IReadOnlyDictionary<string, string> environment)
    {
        var node = new JsonObject();
        foreach (var pair in environment)
            node[pair.Key] = SecretKey.IsMatch(pair.Key) ? "***" : pair.Value;
        return node;
    }

    private static JsonObject OptionsJson(BenchOptions options)
        => new()
        {
            ["level"] = options.Level.ToString().ToLowerInvariant(),
            ["rounds"] = options.Rounds,
            ["maxTokens"] = options.MaxTokens,
            ["timeoutSeconds"] = options.TimeoutSeconds,
            ["reasoningEffort"] = options.ReasoningEffort,
            ["sendStreamOptions"] = options.SendStreamOptions,
            ["kvPoolTokens"] = options.KvPoolTokens,
            ["engineDisplay"] = options.EngineDisplay,
            ["modelDisplay"] = options.ModelDisplay,
            ["requestModel"] = options.RequestModel,
            ["parameterTier"] = options.ParameterTier,
            ["appRoot"] = options.AppRoot,
            ["historyRuns"] = options.HistoryRuns,
            ["customPrompt"] = options.CustomPrompt,
            ["shortOut"] = options.ShortOut,
            ["reuseTest"] = options.ReuseTest,
            ["pagingTest"] = options.PagingTest,
            ["coldRun"] = options.ColdRun,
            ["corpora"] = StringArray(options.Corpora.Select(c => c.ToString())),
            ["ladders"] = IntArray(options.LadderTokens),
            ["concurrency"] = IntArray(options.Concurrency),
        };

    private static JsonArray ScenariosJson(IReadOnlyList<BenchScenarioResult> results)
    {
        var array = new JsonArray();
        foreach (var result in results)
        {
            var curve = new JsonArray();
            foreach (var point in result.Curve)
                curve.Add(new JsonObject { ["tok"] = point.AtTok, ["tps"] = point.TokS });

            array.Add(new JsonObject
            {
                ["name"] = result.Name,
                ["corpus"] = result.Corpus,
                ["promptTokens"] = result.PromptTokens,
                ["outTokens"] = result.OutTokens,
                ["concurrency"] = result.Concurrency,
                ["rounds"] = result.Rounds,
                ["ttftMed"] = result.TtftMed,
                ["prefillMed"] = result.PrefillMed,
                ["decodeMed"] = result.DecodeMed,
                ["decodeBest"] = result.DecodeBest,
                ["decodeP95"] = result.DecodeP95,
                ["specAccepted"] = result.SpecAccepted,
                ["cachePct"] = result.CachePct,
                ["source"] = result.Source,
                ["historyFingerprint"] = result.HistoryFingerprint,
                ["notes"] = result.Notes,
                ["failed"] = result.Failed,
                ["fatal"] = result.Fatal,
                ["cancelled"] = result.Cancelled,
                ["error"] = result.Error,
                ["curve"] = curve,
                ["selectLines"] = result.SelectLines,
                ["completionMed"] = result.CompletionMed,
                ["decodeMean"] = result.DecodeMean,
                ["decodeStd"] = result.DecodeStd,
                ["coldStart"] = result.ColdStart,
                ["itlP50Med"] = result.ItlP50Med,
                ["itlP95Med"] = result.ItlP95Med,
                ["tpotMed"] = result.TpotMed,
                ["e2eMed"] = result.E2eMed,
                ["matrixSnapshot"] = result.MatrixSnapshot,
                ["stamp"] = result.Stamp,
            });
        }
        return array;
    }

    private static JsonObject HistoryJson(BenchOptions? options, DateTime startedUtc)
    {
        var path = options is null || options.AppRoot.Length == 0
            ? ""
            : Path.Combine(options.AppRoot, "bench-history.csv");
        var written = false;
        if (path.Length > 0)
        {
            try
            {
                written = File.Exists(path) && File.GetLastWriteTimeUtc(path) >= startedUtc;
            }
            catch (Exception)
            {
                // 读不到时间就当没写：报告里宁可少一句，不误导调参
            }
        }
        return new JsonObject { ["written"] = written, ["path"] = path };
    }

    private static JsonArray StringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values) array.Add(value);
        return array;
    }

    private static JsonArray IntArray(IEnumerable<int> values)
    {
        var array = new JsonArray();
        foreach (var value in values) array.Add(value);
        return array;
    }

    private static void WriteOut(string path, string json)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = full + ".tmp";
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        File.Move(tmp, full, overwrite: true);
    }

    // ================= 进程 / 端口 =================

    private static bool TcpAccepts(EngineEndpoint endpoint)
    {
        try
        {
            using var client = new TcpClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            client.ConnectAsync(endpoint.ConnectHost, endpoint.Port, timeout.Token).GetAwaiter().GetResult();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void StopEngine(LauncherService launch, TextWriter stderr)
    {
        try
        {
            var stop = launch.Stop();
            if (!stop.Success)
                stderr.WriteLine("[bench] 引擎停止：" + (stop.Error ?? (stop.ProcessStillRunning ? "进程仍在运行" : "已退出")));
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (launch.IsRunning && DateTime.UtcNow < deadline) Thread.Sleep(100);
        }
        catch (Exception ex)
        {
            stderr.WriteLine("[bench] 停止引擎失败：" + ex.Message);
        }
        finally
        {
            try { launch.Dispose(); } catch (Exception) { }
        }
    }

    private static bool TryHookCancel(ConsoleCancelEventHandler handler)
    {
        try
        {
            Console.CancelKeyPress += handler;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void TryUnhookCancel(ConsoleCancelEventHandler handler)
    {
        try { Console.CancelKeyPress -= handler; } catch (Exception) { }
    }

    // ================= 自检（纯解析，不读配置、不起进程） =================

    internal static void RunSelfTest()
    {
        Check(!TryParse(new[] { "--nope" }, out _, out var unknown) && unknown.Contains("未知参数"),
            "bench cli rejects unknown flag");
        Check(!TryParse(new[] { "--engine" }, out _, out var missing) && missing.Contains("缺少值"),
            "bench cli rejects missing value");

        Check(!TryParse(new[] { "--attach" }, out _, out var attachError) && attachError.Contains("--endpoint"),
            "bench attach requires endpoint");
        Check(!TryParse(new[] { "--engine", "e" }, out _, out var modelError) && modelError.Contains("--model"),
            "bench run requires model");
        Check(!TryParse(new[] { "--engine", "e", "--model", "m", "--profile", "turbo" }, out _, out var profileError) &&
              profileError.Contains("--profile"),
            "bench cli rejects bad profile");

        Check(TryParse(new[] { "--profile", "Full", "--engine", "e", "--model", "m" }, out var parsed, out _) &&
              parsed.Level == BenchLevel.Full,
            "bench parses profile");
        Check(TryParse(new[] { "--help" }, out var help, out _) && help.Help,
            "bench parses help");

        Check(TryParse(new[] { "--engine", "e", "--model", "m", "--arg", "--metrics", "--arg", "--foo=1" },
                       out var extra, out _) &&
              extra.ExtraArgs.Count == 2 &&
              extra.ExtraArgs[0] == "--metrics" && extra.ExtraArgs[1] == "--foo=1",
            "bench collects repeated --arg including dash values");

        Check(TryParse(new[] { "--attach", "--endpoint", "http://127.0.0.1:8188" }, out var attach, out _) &&
              attach.Endpoint is { Port: 8188 },
            "bench parses http endpoint");
        Check(TryParseEndpoint("127.0.0.1:8080", out var shortEndpoint) && shortEndpoint.Port == 8080,
            "bench parses host:port endpoint");
        Check(!TryParseEndpoint("127.0.0.1", out _),
            "bench rejects endpoint without port");

        var structured = new Param { ProfileSource = "config.json" };
        structured.Args.AddRange(new[] { "--host", "127.0.0.1", "--port", "8093" });
        var cloned = CloneParam(structured, new[] { "--arg", "value" });
        Check(cloned.HasFile && cloned.ProfileSource == "config.json" &&
              cloned.Args.Contains("--host") && cloned.Args[^1] == "value",
            "clone keeps structured profile and appends extra args");

        var redacted = LaunchPlanBuilder.RedactArguments(new[] { "--api-key", "top-secret", "--port", "8093" });
        Check(!redacted.Contains("top-secret") && redacted.Contains("***") && redacted.Contains("8093"),
            "report arguments redact credentials");
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new InvalidOperationException("BenchCli 自检失败：" + what);
    }
}
