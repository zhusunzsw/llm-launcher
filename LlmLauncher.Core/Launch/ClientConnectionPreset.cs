using System;
using System.Collections.Generic;

namespace LlmLauncher.Core;

/// <summary>常见本地客户端的连接字段预设；只做字段映射与文本生成，不联网、不打开外部链接、不保存配置。</summary>
public sealed class ClientConnectionPreset
{
    private ClientConnectionPreset(string key, string displayName, string settingsPath, string baseUrlFieldLabel,
        string modelIdFieldLabel, string apiKeyFieldLabel, bool useHostRootUrl)
    {
        Key = key;
        DisplayName = displayName;
        SettingsPath = settingsPath;
        BaseUrlFieldLabel = baseUrlFieldLabel;
        ModelIdFieldLabel = modelIdFieldLabel;
        ApiKeyFieldLabel = apiKeyFieldLabel;
        UseHostRootUrl = useHostRootUrl;
    }

    public string Key { get; }
    public string DisplayName { get; }
    /// <summary>在目标客户端里要进入的设置位置（纯文本，不包含链接）。</summary>
    public string SettingsPath { get; }
    public string BaseUrlFieldLabel { get; }
    public string ModelIdFieldLabel { get; }
    public string ApiKeyFieldLabel { get; }
    /// <summary>目标客户端自行追加 /v1 时使用主机根地址。</summary>
    public bool UseHostRootUrl { get; }

    public static IReadOnlyList<ClientConnectionPreset> All { get; } = new[]
    {
        new ClientConnectionPreset("generic", "通用 OpenAI 兼容", "客户端中填写 OpenAI 兼容接口",
            "Base URL", "模型 ID", "API Key", false),
        new ClientConnectionPreset("open-webui", "Open WebUI", "管理面板 → 设置 → 连接 → OpenAI API",
            "Base URL", "模型 ID", "API Key", false),
        new ClientConnectionPreset("jan", "Jan", "设置 → 模型提供商 → OpenAI → 添加模型",
            "Base URL", "模型 ID", "API Key", false),
        new ClientConnectionPreset("chatbox", "Chatbox", "设置 → 模型提供商 → OpenAI API 兼容 → 添加自定义提供商",
            "API Host", "模型 ID", "API Key", false),
        new ClientConnectionPreset("cherry-studio", "Cherry Studio", "设置 → 模型服务 → 添加提供商 → OpenAI",
            "API Host（不含 /v1）", "模型 ID", "API 密钥", true),
    };

    public string ResolveBaseUrl(ClientConnectionInfo info) => UseHostRootUrl ? info.HostRootUrl : info.BaseUrl;

    /// <summary>生成可直接粘贴的字段映射说明；密钥只写状态或掩码，不包含真实凭据。</summary>
    public string BuildConfigText(ClientConnectionInfo info)
    {
        var modelId = info.ModelId.Length > 0 ? info.ModelId : "（先在启动器刷新连接信息取得模型 ID）";
        var keyText = info.HasApiKey ? "Bearer ***（在启动器「连接到客户端」点复制密钥获取）" : "未配置密钥";
        return string.Join(Environment.NewLine, new[]
        {
            DisplayName,
            "填写位置：" + SettingsPath,
            BaseUrlFieldLabel + "：" + ResolveBaseUrl(info),
            ModelIdFieldLabel + "：" + modelId,
            ApiKeyFieldLabel + "：" + keyText,
        });
    }
}
