# LlmLauncher

本地大模型启动器：图形化选择推理引擎 → 模型 → 参数档 → 启动并监控。
C# / Avalonia 12.1.6 + TKCode.Arc 1.3.0，.NET 10（10.0.401），Windows x64。

## 快速开始

1. 仓库使用**全英文路径**（中文路径会导致部分引擎读不到模型文件）。
2. 发行包（zip）解压后**无需复制配置模板**：首次启动由程序内置默认模板在
   `%LOCALAPPDATA%\LlmLauncher\config.json` 自动生成（不含作者本机路径），随后在 UI
   手动添加引擎并探针确认；zip 不附带 `config.json.example` 或真 `config.json`。
   引擎与模型不在仓库内，需自备并指向本机路径。

   从仓库源码开发时仍使用模板：

   ```powershell
   copy LlmLauncher.App\config.json.example LlmLauncher.App\config.json
   ```

   真配置含各引擎 exe 的本机绝对路径，不进 git；缺失时程序按空配置继续并给出诊断。
3. 构建：

   ```powershell
   dotnet build LlmLauncher.slnx
   ```

4. 在 `config.json` 里把「引擎目录」「模型目录」「模板目录」指向本机路径。
   **引擎与模型不在仓库内**，本机示例为 `C:\Local_Llm\engines` / `C:\Local_Llm\models`。

## 功能

- 主窗五页：准备 / 运行 / 测速 / 监控 / 测试
- 引擎↔模型按格式过滤，模型卡片条预显格式、大小、参数档数；支持最近 5 组「引擎+模型+档」快速切回
- 启动前端口占用与显存预检；运行中流式日志（等级过滤、跳下一条错误）+ 常驻运行指标条
- 三级基准矩阵测速（快测 / 标准 / 全面）+ 速度曲线与历史趋势
- 性能监控：CPU/内存/GPU/显存/温度/功耗、实时 tok/s、prefill、draft 命中、模型存活时间
- 测试页只读：调参任务书与八类 16 道能力题集，供人工判读

## 文档

| 入口 | 用途 |
|---|---|
| [`AGENTS.md`](AGENTS.md) | 项目总览、硬性规定、文档地图、已知坑（AI 新对话优先读） |
| [`docs/README.md`](docs/README.md) | 文档索引与维护规则（改文档前先读） |
| [`docs/architecture.md`](docs/architecture.md) | 架构、工程结构与端到端流程 |
| [`docs/reference/config.md`](docs/reference/config.md) | `config.json` 全部键与定位规则 |
| [`docs/reference/params.md`](docs/reference/params.md) | 参数文件规格 |
| [`docs/reference/import-engine.md`](docs/reference/import-engine.md) | 新引擎 / 新模型导入流程 |

## 贡献约定

- 每次改动后创建一个独立 Git commit（不空提交、不混提交）
- 交付前 `dotnet build LlmLauncher.slnx` 必须 0 错误 0 警告，并通过功能验证
- 文档不复制源码；改文档先读 `docs/README.md`
