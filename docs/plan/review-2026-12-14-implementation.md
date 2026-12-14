# 实现复核（2026-12-14）

> 读者：后续 AI 修复已确认缺陷、补做运行时验收的人
> 覆盖源码：`LlmLauncher.Core/Bench/BenchmarkRunner.cs`、`LlmLauncher.Core/Bench/BenchSuite.cs`、`LlmLauncher.Core/Bench/BenchHistoryStore.cs`、`LlmLauncher.App/ViewModels/BenchViewModel.cs`、`LlmLauncher.Core/Selection/ParamSelectionReader.cs`、`LlmLauncher.Core/Catalog/ParamService.cs`、`LlmLauncher.App/ViewModels/MainViewModel.cs`、`LlmLauncher.App/ViewModels/MonitorViewModel.cs`、`LlmLauncher.Core/Monitor/SystemSampler.cs`、`LlmLauncher.Core/Monitor/EnergyMeter.cs`、`LlmLauncher.App/Theme/Palette.cs`、`LlmLauncher.App/Program.cs`、`scripts/verify.ps1`
> 校对：b4f1047

## 结论与接手方式

这是一份基于 `b4f1047` 的只读源码快照。独立验收复核确认 4 项功能缺陷：3 项 P2、1 项 P3；另有一项可清理的冗余。当前源码可能已变化，接手时先确认 `git rev-parse --short HEAD`，再按下面的 `文件:符号` 回读实现后修复。

建议顺序：先修题集提示正文和停止测速时的历史写入时序，再接通参数诊断，最后修正监控 KV 回退显示。每项单独验证对应数据路径，之后运行仓库门禁；涉及界面显示和采样新鲜度的项目还需运行时检查。

## 已确认缺陷

### P2：题集场景没有发送题目正文

- 证据：`LlmLauncher.Core/Bench/BenchmarkRunner.cs:BuildScenarios` 为题集场景保存 `Item`；`Request` 调用 `BuildPrompt`，其 `BenchCorpus.Suite` 落入 `_opt.CustomPrompt` 分支，没有使用 `Item.Prompt`。题目内容由 `LlmLauncher.Core/Bench/BenchSuite.cs:BenchSuiteItem` 保存。
- 影响：不同题目使用相同的自定义提示词；未设置自定义提示词时题集请求为空。题集结果不代表题面所描述的任务。
- 修复方向：让题集分支返回当前 `Item.Prompt`，并保持默认矩阵中的其他语料构造逻辑不变。
- 验收：用两道正文不同的题，检查实际 `BenchRequest` 的提示词分别与各自题面一致；再确认非题集场景的现有语料不变。

### P2：停止测速可能漏写最后完成的场景

- 证据：`LlmLauncher.App/ViewModels/BenchViewModel.cs:Stop` 取消后立即调用 `BenchmarkRunner.FlushHistory`；runner 的 `Run` 在场景完成后追加 `_results`，并在收尾再次刷新。`BenchmarkRunner.FlushHistory` 用未同步的 `_historyWritten` 一次性标记；`BenchHistoryStore.Append` 对传入结果集合没有同步保护。
- 影响：UI 刷新先写入已有行并设置标记后，runner 仍可能完成当前场景并追加结果；收尾刷新随后直接跳过，新结果丢失。并发刷新还可能与正在变化的结果集合冲突。
- 修复方向：由 runner 收尾路径单独负责写入；停止命令只发取消并等待 runner 完成，再呈现最终状态。若保留多写入者，则必须同时保证结果快照稳定、每批新增行恰好写一次。
- 验收：在一个场景仍运行时点停止，确保已完整完成的场景在 CSV 恰好出现一次；未完成场景不出现；重复停止与正常收尾都不重复写入。

### P2：参数读取诊断在选择读取层被丢弃

- 证据：`LlmLauncher.Core/Catalog/ParamService:Read` 返回 `ParamReadResult`，读取失败或路径无法解析时带诊断；`LlmLauncher.Core/Selection/ParamSelectionReader:Read` 只取 `.Param`，`ParamSelection` 不含诊断。`LlmLauncher.App/ViewModels/MainViewModel:ReloadParam` 只消费参数、环境变量和启动计划。
- 影响：读取失败时参数被清空并回退到引擎默认值，但用户看不到失败原因；无效路径也可能在启动前静默通过。
- 修复方向：将参数读取诊断随 `ParamSelection` 返回，在重载时以可见状态或诊断区呈现，并区分无参数文件与读取失败。
- 验收：分别验证无参数文件（无错误提示）、不可读参数文件（显示读取诊断并使用默认参数）、无法解析路径（显示警告且启动计划保持原路径）。

### P3：KV 上下文回退文本被后续赋值覆盖

- 证据：`LlmLauncher.App/ViewModels/MonitorViewModel` 的上下文格先在缺少 `MaxContext` 且有 `PromptTokens` 时显示 KV 占用，随后无条件执行的 `SetValue` 在缺少 `MaxContext` 时改写为 `—`。
- 影响：Prometheus 未提供最大上下文、但可读取 KV token 计数时，界面隐藏已取得的占用值。
- 修复方向：将 KV 回退、完整 `used / max` 和无读数三种情况合并为互斥分支，确保后续格式化不覆盖回退值。
- 验收：分别输入「只有 KV token」「有 max_context 和 token」「没有任一读数」快照，确认显示分别为 KV 占用、已用/上限、破折号。

## 清理建议

- `LlmLauncher.App/Theme/Palette.cs` 的 `Color` 字段和 `Avalonia.Media` 引用没有消费者；本次检索发现唯一生产消费者是 `LlmLauncher.App/Program.cs` 注册 `Palette.Tokens`。可删除 23 个字段及其 `using`，净减约 24 行、0 个依赖。保留 `Tokens`，并同步调整只描述 token 注册的注释。
- 删除前复查 `Palette.` 的 C# 与 AXAML 引用；验收以构建无警告和色彩 token 注册仍运行通过为准。该项属于低优先级清理，不阻塞缺陷修复。

## 待运行时验证的风险

- **硬件样本新鲜度**：`LlmLauncher.Core/Monitor/SystemSampler:Snapshot` 没有采样时间戳，`Read` 返回最近一帧；`MonitorViewModel` 以当前时刻调用能耗积分。若采样线程卡顿，旧功耗可能继续被积分。源码只确认风险路径，尚无卡顿实测；修复前先记录采样时间与能耗误差。
- **退出日志尾部**：`LlmLauncher.Core/Launch/LauncherService:OnExited` 进入退出收尾并释放 `Process`，stdout/stderr 由异步事件读取。本次没有证据证明缓冲输出必然丢失；用短命进程高频输出并检查尾行，确认后再决定是否调整排空与释放顺序。
- **启动确认重入、文件选择器异常**：源码显示确认弹窗等待期间缺少独立启动互斥；LauncherService 有运行进程检查。目录选择器异步调用没有局部异常处理。本次没有确定触发条件或实际后果，暂不作为已确认缺陷。

## 验证记录与限制

- 源码基线：`b4f1047`；评审期间工作区干净，`git status --short` 与 `git diff --check` 均退出 0。
- 门禁：本次整理后运行 `scripts/verify.ps1`，solution 构建为 0 错误、0 警告，`LlmLauncher.dll --selftest` 全绿。该门禁不覆盖真实推理引擎、GPU/传感器或完整 UI 交互。
- 独立验收：PASS，DOUBTS 为 None；验收范围是上述源码级结论。
- 未覆盖：真实推理引擎、GPU/传感器、完整 UI/托盘及进程树运行时验证。不要将源码推断的风险写成已复现故障。
- 项目源码未在本次评审中修改；本文是冻结快照，后续修复需另行回读当前代码并更新验证记录。

> AI生成
