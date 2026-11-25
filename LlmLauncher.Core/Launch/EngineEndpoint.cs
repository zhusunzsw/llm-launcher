using System;

namespace LlmLauncher.Core;

/// <summary>引擎网络端点的唯一解释层：声明值用于显示，Bind/Connect/HTTP 各自使用正确的 host 形式。</summary>
public readonly record struct EngineEndpoint(string DeclaredHost, int Port)
{
    public string BindHost => TrimBrackets(DeclaredHost.Trim());

    public string ConnectHost
    {
        get
        {
            var host = BindHost;
            return host is "0.0.0.0" or "::" ? "127.0.0.1" : host;
        }
    }

    public string HttpHost => ConnectHost.Contains(':') ? "[" + ConnectHost + "]" : ConnectHost;

    public string Display => $"{NormalizeDisplayHost(DeclaredHost)}:{Port}";

    public string WebUiUrl(string path = "/") => BuildUri(NormalizePath(path)).AbsoluteUri;

    public Uri MetricsUri => BuildUri("/metrics");

    public Uri ModelsUri => BuildUri("/v1/models");

    public Uri ChatCompletionsUri => BuildUri("/v1/chat/completions");

    public static string NormalizePath(string? path)
    {
        var p = string.IsNullOrWhiteSpace(path) ? "/" : path.Trim();
        return p.StartsWith("/", StringComparison.Ordinal) ? p : "/" + p;
    }

    public override string ToString() => Display;

    private Uri BuildUri(string path) => new($"http://{HttpHost}:{Port}{path}");

    private static string TrimBrackets(string host) =>
        host.Length >= 2 && host[0] == '[' && host[^1] == ']' ? host[1..^1] : host;

    private static string NormalizeDisplayHost(string host)
    {
        var h = host.Trim();
        return h.Contains(':') && !h.StartsWith("[", StringComparison.Ordinal) ? "[" + h + "]" : h;
    }
}
