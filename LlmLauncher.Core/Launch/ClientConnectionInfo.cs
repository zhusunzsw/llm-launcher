using System;
using System.Collections.Generic;
using System.Text.Json;

namespace LlmLauncher.Core;

/// <summary>当前运行会话的客户端连接信息；不保存到磁盘，也不在默认文本中包含凭据。</summary>
public sealed class ClientConnectionInfo
{
    private ClientConnectionInfo(EngineEndpoint endpoint, string? apiKey, string? modelId)
    {
        Endpoint = endpoint;
        ApiKey = apiKey;
        ModelId = modelId?.Trim() ?? string.Empty;
    }

    public EngineEndpoint Endpoint { get; }
    internal string? ApiKey { get; }
    public string ModelId { get; }
    public string HostRootUrl => Endpoint.ModelsUri.GetLeftPart(UriPartial.Authority);
    public string BaseUrl => HostRootUrl + "/v1";
    public bool HasApiKey => !string.IsNullOrEmpty(ApiKey);
    public string AuthenticationText => HasApiKey ? "Bearer · 已配置密钥" : "未配置密钥";
    public string MaskedApiKey => HasApiKey ? "***" : "—";

    public static ClientConnectionInfo? FromPlan(LaunchPlan? plan, string? modelId = null)
        => plan?.Endpoint is { } endpoint ? new ClientConnectionInfo(endpoint, plan.ApiKey, modelId) : null;

    public ClientConnectionInfo WithModelId(string? modelId) => new(Endpoint, ApiKey, modelId);

    /// <summary>仅供用户明确点击「复制密钥」的动作使用；预览、日志与示例均不调用。</summary>
    public string GetApiKeyForExplicitCopy() => ApiKey ?? string.Empty;

    /// <summary>可复制的 Windows PowerShell 示例。凭据使用环境变量占位，永不嵌入真实密钥。</summary>
    public string BuildPowerShellExample()
    {
        var body = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["model"] = ModelId.Length > 0 ? ModelId : "<MODEL_ID>",
            ["messages"] = new[] { new { role = "user", content = ClientConnectionCheck.Prompt } },
            ["max_tokens"] = ClientConnectionCheck.MaxTokens,
            ["stream"] = false,
        });
        var headers = "$headers = @{ 'Content-Type' = 'application/json' }";
        if (HasApiKey)
            headers += Environment.NewLine + "$headers['Authorization'] = 'Bearer ' + $env:LLM_API_KEY";
        return headers + Environment.NewLine
             + "Invoke-RestMethod -Method Post -Uri '" + QuotePowerShell(Endpoint.ChatCompletionsUri.AbsoluteUri)
             + "' -Headers $headers -Body '" + QuotePowerShell(body) + "'";
    }

    public override string ToString() => BaseUrl + (ModelId.Length > 0 ? " · " + ModelId : string.Empty);

    private static string QuotePowerShell(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}
