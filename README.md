# LlmLauncher

本地大模型启动器：图形化选择推理引擎 → 模型 → 参数档 → 启动并监控。**完全本地使用**，不联网、不下载引擎或模型、不跳转外部链接；引擎和模型由用户自备。

Windows 10/11 x64 · C# / Avalonia 12.1.6 + TKCode.Arc 1.3.0 · .NET 10（内置运行时，无需另装）

## 快速开始（拿到发行包）

1. 将发行 zip 解压到**全英文路径**（中文路径可能导致部分引擎读不到模型）。
2. 双击 `LlmLauncher.exe`。首次启动会自动在 `%LOCALAPPDATA%\LlmLauncher\config.json` 生成脱敏配置，无需手工复制模板。
3. 在准备页完成配置（页内入口，无独立向导）：
   - **设置目录**：点页头「目录」（或设置菜单「目录设置…」），选择引擎所在目录和模型所在目录（模板目录可选）。
   - **添加引擎**：点引擎下拉右侧「⋯」（更多引擎操作）→「添加引擎…」，选择引擎家族模板（llama.cpp / NInfer / Strata / Basalt / 自定义），再选择你的 exe 或转发壳；模板会预填格式、日志族、模型参数和默认 `--host/--port`，可点「运行探针」确认。
   - **导入模型**：点模型区的「导入模型」选择本地模型文件（如 `.gguf` / `.ninfer` / `.strata` / `.cyber` / `.basalt`），程序会复制到模型目录；也可以自己把模型放进模型目录后点「重新扫描」。
   - **启动**：选好引擎和模型，确认右侧启动摘要与参数档，点「启动服务」。
4. 启动成功后，在「运行」页展开「连接到客户端」，把 Base URL、模型 ID 复制到你的 OpenAI 兼容客户端；也可点「验证生成」做一次最小自检。

> 引擎与模型**不在发行包内**，也不会从网络下载。请自备与你的显卡/引擎匹配的 Windows 版本。
> 程序默认只监听 `127.0.0.1`；如需局域网访问，请自行在引擎参数中配置并确认鉴权。

## 主要功能

- 主窗五页：准备 / 运行 / 测速 / 监控 / 测试（测试页只读：调参任务书与能力题集）
- 引擎↔模型按格式过滤，模型卡片条预显格式、大小、参数档数；最近 5 组「引擎+模型+档」快速切回
- 结构化参数档与就地参数编辑器（参数名 / 数值成对编辑，数值留空用默认值）；启动前端口占用与显存预检
- 流式日志（等级过滤、跳下一条错误）、默认保留最近一次引擎日志、运行指标条
- 三级基准测速（快测 / 标准 / 全面）+ 速度曲线与历史趋势
- 性能监控：CPU/内存/GPU/显存/温度/功耗、实时 tok/s、prefill、draft 命中
- OpenAI 兼容连接卡：Base URL、模型 ID、密钥掩码、调用示例与生成自检

## 系统要求与限制

- 支持 Windows 10/11 x64；发行包内置 .NET 10 运行时，无需另装。
- 引擎与模型由用户自备；不同引擎/模型的参数与显存需求不同，请以引擎自身文档为准。
- 首次启动会生成 `%LOCALAPPDATA%\LlmLauncher\config.json`，所有 UI 设置都写回这一份配置；`publish` 发行包不包含 `config.json`。
- **代码签名决策：首版暂不签名。** v0.1.0 不购买代码签名证书、不在发布脚本中引入 `signtool` 或证书依赖（首次公开发布以功能可用来优先，签名与续签留待后续版本评估）。发行包保持未签名；Windows SmartScreen 可能提示未知发布者，请确认来源后选择「更多信息 → 仍要运行」。
- 本页为 `v0.1.0` 用户说明；变更见 [`docs/release-notes.md`](docs/release-notes.md)。

## 开发者

```powershell
dotnet build LlmLauncher.slnx
pwsh -NoProfile -File scripts/verify.ps1
pwsh -NoProfile -File scripts/publish.ps1 -Sku single
pwsh -NoProfile -File scripts/publish.ps1 -Sku folder
```

工程结构与文档入口见 [`AGENTS.md`](AGENTS.md) 与 [`docs/README.md`](docs/README.md)。

## 许可

本项目采用 **MIT + No Capture License 1.1（MITNC-1.1）**，SPDX：`LicenseRef-MITNC-1.1`。
它是 **source-available（源码可用）** 许可，不是 OSI 开源许可：`NC` 指 No Capture，不是非商业限制；商业使用、修改和再分发对未被排除的主体仍然允许。完整条款见 [`LICENSE`](LICENSE)，分发时请保留完整许可证文本与版权声明。
第三方依赖按其自身许可分发：Avalonia（MIT）、TKCode.Arc（MIT）、LibreHardwareMonitorLib（MPL-2.0）。

## 贡献约定

- 每次改动后创建一个独立 Git commit（不空提交、不混提交）
- 交付前 `dotnet build LlmLauncher.slnx` 必须 0 错误 0 警告，并通过功能验证
- 文档不复制源码；改文档先读 [`docs/README.md`](docs/README.md)
