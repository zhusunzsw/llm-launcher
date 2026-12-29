# 客户端连接与手动生成自检

> 读者：接入其他客户端、维护运行页连接卡与生成自检的人
> 覆盖源码：`LlmLauncher.App/ViewModels/ClientConnectionViewModel.cs`、`LlmLauncher.App/ViewModels/MainViewModel.ClientConnection.cs`、`LlmLauncher.App/Views/ClientConnectionPanel.axaml`、`LlmLauncher.App/Views/ClientConnectionPanel.axaml.cs`、`LlmLauncher.Core/Launch/ClientConnectionInfo.cs`、`LlmLauncher.Core/Launch/ClientConnectionPreset.cs`、`LlmLauncher.Core/Launch/ClientConnectionCheck.cs`、`LlmLauncher.Core/Launch/ClientConnectionCheck.SelfTest.cs`、`LlmLauncher.Core/Launch/EngineEndpoint.cs`、`LlmLauncher.App/ViewModels/MainViewModel.cs`、`LlmLauncher.App/Views/MainView.axaml`、`LlmLauncher.App/Program.cs`
> 校对：a8ebc01（2026-12-15 源码复核）

## 连接信息

`LlmLauncher.Core/Launch/ClientConnectionInfo.cs:FromPlan` 从运行会话的不可变启动计划生成连接信息；没有端点时返回空，不从准备页当前选择猜测地址。
模型 ID 由现有就绪探测或本模块的实际模型列表返回，未取得 ID 时保持未知。
`LlmLauncher.Core/Launch/ClientConnectionCheck.cs:ReadModelsAsync` 只刷新模型列表，不发送生成请求；结果中的首字与流结束状态保持未验证。

- Base URL 使用实际连接地址并且只带一层 `/v1`；绑定全部网卡时沿用 `EngineEndpoint` 的本机连接地址，IPv6 保留合法括号。
- 密钥默认只显示已配置状态与掩码；`GetApiKeyForExplicitCopy` 只供明确的复制密钥动作使用。
- `BuildPowerShellExample` 生成 Windows PowerShell 的最小非流式请求示例；有鉴权时使用环境变量 `LLM_API_KEY` 占位，不嵌入真实凭据。模型 ID、JSON 与 PowerShell 字符串各自按对应规则引用。
- 连接信息和自检结果不写入配置、参数文件、测速历史或独立磁盘文件。

## 客户端预设

`LlmLauncher.Core/Launch/ClientConnectionPreset.cs:All` 提供通用 OpenAI 兼容、Open WebUI、Jan、Chatbox、Cherry Studio 五个预设；每个预设只包含设置位置文案与字段名映射（地址 / 模型 ID / 密钥），不保存地址、不联网、不打开外部链接，切换预设不触发任何请求。
`ClientConnectionPreset.ResolveBaseUrl` 对自身会追加 `/v1` 的 Cherry Studio 使用 `ClientConnectionInfo.HostRootUrl`（不含 `/v1`），其余使用 `ClientConnectionInfo.BaseUrl`。
`ClientConnectionPreset.BuildConfigText` 生成「复制预设配置」文本：客户端名、填写位置、地址、模型 ID 与密钥状态；有密钥时只写 `Bearer ***` 并提示从启动器复制，绝不嵌入真实密钥，无密钥时写「未配置密钥」。模型 ID 未取得时「复制预设配置」不可用。

## 界面接线

运行页右侧下方常显「连接到客户端」卡片（位于「当前会话」卡下方）；控件与复制按钮由 `LlmLauncher.App/Views/ClientConnectionPanel.axaml` 提供，不新增导航页。窄窗（<980 DIP）下右侧两张卡暂时收起，完整 860 窄窗重排归 #68。
`LlmLauncher.App/ViewModels/ClientConnectionViewModel.cs:ApplyCurrentRun` 只接受当前运行会话；端点缺失或服务停止时撤下连接信息并禁用操作。
`LlmLauncher.App/ViewModels/MainViewModel.cs:ProbeReadyAsync` 将已有就绪探测取得的实际模型 ID 提供给连接 VM，用户也可手动「刷新连接信息」。
「复制调用示例」与「复制预设配置」需要已取得模型 ID；密钥仍只通过「复制密钥」明确动作进入剪贴板。「客户端预设」下拉位于卡片顶部，地址 / 模型 / 密钥三行的标签与地址取值按当前预设变化；服务停止或会话切换后回到未就绪状态并禁用全部预设复制动作。
「验证生成」与「取消自检」只操作本模块请求，不停止服务、不创建测速任务、不改动只读测试页。
`LlmLauncher.App/ViewModels/ClientConnectionViewModel.cs:RunAsync` 按会话与操作身份接受进度和结果；服务停止、会话更换或 VM 释放时取消未完成请求。异步复制结果核对连接对象、会话与反馈版本，写入独立的 `CopyFeedbackText`（约 1.6 s 自动消失），不覆盖自检/刷新状态 `StatusText`；旧回调不能覆盖新卡片状态。

## 手动检查契约

`LlmLauncher.Core/Launch/ClientConnectionCheck.cs:CheckAsync` 只由用户动作触发，不在每次启动时自动生成，也不改变主窗的就绪判据。

| 步骤 | 取得的证据 | 失败行为 |
|---|---|---|
| 读取模型列表 | 当前端点可返回至少一个实际模型 ID | 鉴权拒绝、无可用 ID、非 JSON 或过大响应时停止，不猜 ID、不发生成 |
| 发送生成请求 | 固定短提示、最多 8 个输出 token、启用流式 | 使用当前会话密钥；不携带可选的 stream_options 或 reasoning_effort 字段 |
| 收到首字 | 首个非空 content 或 reasoning_content | 仅收到空结束事件不算通过 |
| 正常结束 | 取得 stop / length 结束原因，或流的 DONE 标记 | 只有文本后直接断流不算通过；流错误或其他结束原因不算通过 |

自检优先使用连接信息中的模型 ID（前提是它仍在服务返回的列表中），否则使用列表中首个合法 ID。
阶段回调只报告已经发生的事实；结果保留模型列表可读、收到首字、流已结束三个独立状态，以及生成请求起算的首字耗时。

整个检查默认最多 30 秒，包括模型列表、响应头与流读取；调用方取消与超时使用不同结果枚举。调用方负责在停止服务、会话切换、再次检查或关闭界面时取消，并用会话标识忽略旧结果。
请求不跟随 HTTP 重定向，不使用系统 HTTP 代理；只访问传入会话端点。模型列表和流的读取量有固定上限。
HTTP 错误只显示状态分类，不回显服务端原始正文或异常详情，避免服务器回显凭据；生成内容也不收集到结果中。

## 验证范围

`LlmLauncher.Core/Launch/ClientConnectionCheck.SelfTest.cs:RunSelfTest` 使用环回 HTTP 服务捕获实际请求，覆盖地址与凭据展示、预设字段映射（地址根路径 / `/v1` 解析、无外部链接、无真实密钥泄露、无密钥文案）、模型 ID 选择、鉴权、最小请求字段、阶段顺序、空结果、截断与异常 SSE、推理内容、跨行 SSE、HTTP 拒绝、重定向、读取上限、响应头/流读取超时和用户取消。
入口由 `LlmLauncher.App/Program.cs:RunSelfTest` 注册到仓库门禁。
这组自检不启动真实推理引擎，也不证明某个真实模型的质量或设备性能。

> AI生成
