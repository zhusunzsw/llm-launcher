# 交付手工清单

> 读者：交付前做冒烟验证的人。
> 覆盖源码：（无对应源码；手工清单，自动门禁见 `scripts/verify.ps1` 与 `scripts/verify-docs.ps1`）
> 校对：4ba6cea（2026-12-27 首启向导/日志持久化复校）

**自动门禁真实覆盖**（`scripts/verify.ps1` + `scripts/verify-docs.ps1` + `scripts/verify-tools.ps1`）：构建 0 错误 0 警告、不建窗口的 `--selftest`（含内置模板/schema、**临时**导出快照往返与 Core/App 日志逻辑）、`--version`/`LICENSE`、文档结构/引用/链接/索引检查，以及工具静态语法与关键 AutomationId 漂移检查。`--selftest` 只校验内置模板与临时导出快照的往返，**不校验**真实用户运行态的导出快照或导出文件。UI、托盘、进程树、真实 sink 与真实引擎/GPU 在 `--selftest` 里结构上跑不到（`Program.cs` 在 Avalonia 初始化前退出），按下面清单人工验证；日志用例在隔离 AppRoot 副本中执行，避免清理动作碰到真实日志。

**取证工具**：

- 截图与 UIA 树：`pwsh -NoProfile -File tools/ui-capture.ps1 -ProcessId <pid> -OutDir <dir> -Name <name>`；要打开独立监控窗时加 `-InvokeAutomationId Monitor.OpenStandalone -WindowAutomationId Monitor.Window`。被测程序从 Medium 完整性副本（如 `C:\Temp`）启动；仓库目录带 Low 完整性标签，直接运行可能让 PrintWindow 返回空图。
- 画板/网页截图：`node tools/canvas-shot.mjs --url <url> --out <png>`（需 Node 22+ 与本机 Chrome/Edge）。
- 监控页与独立监控窗性能冒烟：`pwsh -NoProfile -File tools/perf-smoke.ps1 -Exe <Release exe> -Cycles 3`。

## 发版前门禁口径

- 分层执行，不再要求每次发布把全部 23 项勾一遍：
- **改动级**：跑 `scripts/verify.ps1` 与 `scripts/verify-docs.ps1`，并执行本次改动触及模块对应的受影响路径条目。
- **发布级**：自动门禁 + 本手工清单。每次发布**必跑**核心启动/停止/退出链 **#1 / #2 / #3**；其余条目仅在本次发布触及对应模块时执行，未触及的标 `N/A + 一句理由`（不计为失败）。每项记录通过 / 不通过 / 豁免（豁免须写理由与批准人）。
- 任一项不通过默认阻止发布；确需发布的，由维护者在发布记录中写明豁免项、理由与批准人。
- **CI / release workflow 只跑自动门禁**：手工清单由发版人在推 tag / 发布前执行并记录，CI 不代验手工项。

| # | 路径 | 判据 |
|---|---|---|
| 1 | 启动 | 选引擎 → 模型 → 参数档 → 启动；按钮变「停止」，日志流式滚动，运行指标条有数或写「—」 |
| 2 | 停止 | 点「停止」后进程退出；任务管理器无残留 `llama-server` / `ninfer-serve` 子进程 |
| 3 | 退出链 | 运行中普通关窗 = 缩托盘且引擎继续跑；托盘「退出」→ 进程 10 秒内退出；崩溃日志关闭时 `logs/` 无新增 crash |
| 4 | 托盘监控 / 启停 | 隐藏主窗后右键托盘「打开性能监控」只开独立监控壳，主窗仍隐藏且壳 `Owner=0`；菜单启动后切「停止模型」且引擎进程启动，停止后恢复；无模型时启动项灰置；双击仍能还原主窗，退出后单实例唤醒仍生效 |
| 5 | 日志关键路径 | 清空、等级过滤、跳到下一条错误、长行横向滚动、导出、新行自动滚动 |
| 6 | 附属页与监控 | 测速是主窗内页（无独立测速窗）：切换到测速页不中断已在跑的测速，返回后状态正确；监控页与独立监控壳打开后恢复 1 秒采样；全关且无运行会话后 CPU 占用下降；重新打开监控 1 秒内出数 |
| 7 | 独立监控窗 | 打开独立监控壳后最小化主窗，监控壳保持可见；恢复主窗、关闭监控壳后「独立窗口」入口恢复；退出主程序时监控壳一并关闭 |
| 8 | 日志默认策略 | 在无 `logs/` 的隔离 AppRoot 直接启动/停止/退出：内置模板默认引擎日志开启（仅保留最近一次引擎会话）、软件/崩溃默认关闭；不启动引擎时不创建引擎日志，软件/crash 文件或目录不创建；启动引擎后只创建引擎日志分段，UI 实时日志、过滤与跳错误正常 |
| 9 | 日志设置与持久化 | 左侧「设置 → 日志设置…」可分别切换三类并保存；设置只写唯一 `config.json` 的「日志」节点，旧 `runtime-overrides.json` 不再被读取或更新（存在时配置诊断提示迁移）；重启后保留，取消不保存，「恢复默认」+保存后回到代码默认（三类全关、参数回默认值） |
| 10 | 运行中切换引擎 sink | 先开引擎日志并启动，产出多段输出；运行中关闭后当前分段有结束页脚、文件不再增长而 UI 继续滚动；再开启或改数值参数后新建同 RunId 分段，Part 全局递增不交错，导出包含该 RunId 全部分段 |
| 11 | 目录 / 轮转 / 清理 | 用隔离副本的小阈值验证 `logs/engine/yyyy/MM`、`logs/software/yyyy/MM`、`logs/software/crash/yyyy/MM`；引擎文件名含 RunId/Part，达到阈值才新分段；旧根 `engine-*.log` / `crash-*.log` 不迁移但纳入保留，活动 RunId 不被清理 |
| 11a | 自定义日志文件夹 | 在日志设置里填相对目录与绝对路径各存一次（写入 `config.json` 的「日志 → 文件夹」，不再读取或更新旧 `runtime-overrides.json`）：三类新文件都写入新根；「打开日志目录」与状态栏路径指向新根；旧文件不迁移；运行中改根目录后引擎结束当前分段、下次启动写入新目录 |
| 12 | 软件内容与隐私抽查 | 软件文件含启动/退出、配置诊断、引擎启停、环境变量键名、设置、测速摘要、导出与 sink 降级等关键事件；`engine.session` 只有参数/开关数量，不含任何参数 token。用已知 sentinel 的 prompt、模型输出、自定义凭据参数、环境变量值抽查均未写入软件日志，也无秒级指标或普通点击流水 |
| 13 | 崩溃日志 | 关闭时正常退出与受控异常都不写 crash；在隔离副本/受控测试构建中开启后触发一次未处理异常，确认写入崩溃目录且含堆栈，连续 6 次只保留最近 5 份，旧根文件参与计数 |
| 14 | sink 降级 | 在隔离副本中锁定目标文件或让日志目录不可写：引擎输出/UI 仍持续，状态栏或通知提示降级；软件 sink 自身故障也提示且不阻断启动/停止；恢复权限后不影响实时功能 |
| 15 | 导出回退与范围 | 磁盘开启时导出仅含当前 RunId 分段，不含其他运行、软件或 crash；磁盘关闭时导出回退到当前 UI 过滤/清空后的缓冲，文件为 UTF-8 无 BOM；取消保存框不产生文件 |
| 16 | 跨进程 RunId | 用两个不同 exe 副本共享同一隔离 AppRoot，先后各启动一次：两次 RunId 不同；第二次导出不混入第一次日志，清理不按相同数字 RunId 误删/误保护 |
| 17 | 导出快照与防覆盖 | 打开导出路径对话框期间让引擎持续输出/轮转，关闭后导出能结束且包含flush屏障后的全部分段；目标选已有软件日志、其他 RunId 日志或普通文件时导出失败且原文件字节不变 |
| 18 | 空日志导出 | 当前 RunId 无磁盘分段且 UI 日志已清空时点导出：直接提示无可导出，不弹出路径对话框、不产生文件 |
| 19 | 退出收尾预算 | 让 `ui-state.json` 写入变慢或模拟 VM 停止接近超时：软件日志仍在预算内排空，`app.exited` 等末尾事件可落盘；UI 状态保存不会吃掉软件日志预留，进程仍在 10 秒内退出 |
| 20 | 测试页 | 左侧「测试」档随时可进：顶部固定显示当前引擎/模型，未选时分别为「未选择」/「—」且页面不空；默认在「调参任务书」分区，点「能力题集」切到题集、再点「调参任务书」切回；引擎或模型未选 / 任务书仍有占位符时禁用「复制任务书」并写明缺项；选定后点「复制任务书」出现 Arc Toast「已复制任务书」，粘贴到记事本与页面任务书逐字一致；窗口压到最小宽度时任务书只纵向滚动（<980 单列堆叠）；收起侧栏后第五个页签与两个分区仍可达；题集默认展开第一类，能多开分类，点「收起全部」全收起；单题「复制题面」只写「标题 + 空行 + 纯题面」（不含检查点/依据），「复制题面+检查点」写题面+检查点（不含依据），Toast/按钮/Tooltip/UIA 名称一致；展开分类头「复制本类」复制整类题面；切换引擎/模型后任务书「引擎 / 模型文件 / 模型名」随之更新；点选任务书卡内「目标 / 新档名 / 加载次数 / 总时长上限 / 显存备选」五组单选选项，任务书对应行即时更新（默认 decode +10% / tuned / 5 次 / 20 分钟 / 12 GB），再「复制任务书」粘贴结果与页面逐字一致且无残留【】占位符；未跑过引擎（显存显示「—」）时显存行按备选选项值填入、跑过一次后填入读数；顶部「冒烟测试」：服务未启动时点「开始冒烟测试」显示「进程已起 失败 · 服务未启动」且后续阶段为「跳过」；启动服务后重跑四阶段全部「通过」（推理成功含首字 ms），不发送用户数据；运行中可取消；测速结果顶部白话摘要显示首字等待/回答速度/是否正常且缺指标保持「—」，点「原始指标」展开 P95/ITL/TPOT；监控页顶部显示「模型 运行中（空闲）」与「显存余量 充足/偏紧/不足 · 余 X GB」 |
| 21 | 常用组合 | 准备页固定当前组合，填写名称/备注；同组合再次固定为编辑；重启后保留；切回精确恢复引擎/模型/具名档且不启动；删除具名档后重新扫描，条目保留、切回置灰且不冒用默认档；运行中不能切回，仍可编辑备注和取消固定 |
| 22 | 客户端连接与自检 | 运行页展开「连接到客户端」；客户端预设可选通用 OpenAI 兼容 / Open WebUI / Jan / Chatbox / Cherry Studio，切换后设置位置、地址字段（Cherry Studio 显示不含 /v1 的主机根地址）随之更新；点「复制预设配置」粘贴内容含客户端名、填写位置、地址、模型 ID 与 `Bearer ***`（或未配置密钥），绝不含真实密钥；Base URL、实际模型 ID 可复制，密钥显示掩码且仅明确复制密钥才取原文，示例使用环境变量占位；刷新只读模型列表；手动验证依次确认模型可读/首字/正常结束，错误与取消不报成功；慢请求期间停止服务并开启新会话，旧请求和旧复制回调不能覆盖新卡片；窄窗入口可达，测试页仍只读 |
| 23 | 模型导入 | 准备页把当前引擎格式的本地模型拖入（或点「导入模型」）：不联网；扩展名不符、已在模型目录、同名文件、磁盘空间不足分别给出明确失败原因且不复制任何文件；大文件复制时显示当前文件/百分比/已复制字节，点「取消导入」后无目标文件、无 `.importing-*` 残留；成功后自动重新扫描并选中新模型，可立即选参数档并启动；空态按未设目录 / 无引擎 / 目录为空 / 格式不匹配分别显示对应下一步 |

### 自动化入口索引

| # | 自动化入口 |
|---|---|
| 1 | 人工（真实引擎启动） |
| 2 | 人工（真实引擎停止与子进程检查） |
| 3 | 人工（托盘、单实例与退出链） |
| 4 | 人工（托盘监控与启停菜单） |
| 5 | 人工（日志 UI 交互） |
| 6 | `tools/perf-smoke.ps1`（监控页/独立壳开关）+ 人工（测速页与采样恢复） |
| 7 | `tools/perf-smoke.ps1`（独立壳开关）+ 人工（最小化主窗/退出联动） |
| 8 | `--selftest`（默认值/日志开关逻辑）+ 人工（隔离 AppRoot 首启） |
| 9 | 人工（日志设置 UI 与持久化） |
| 10 | 人工（运行中切换 sink） |
| 11 | `--selftest`（日志轮转/保留逻辑）+ 人工（真机文件系统） |
| 11a | 人工（自定义日志文件夹） |
| 12 | 人工（软件日志内容抽查） |
| 13 | 人工（崩溃日志） |
| 14 | 人工（sink 降级） |
| 15 | `--selftest`（导出回退逻辑）+ 人工（文件对话框/磁盘） |
| 16 | 人工（跨进程 RunId） |
| 17 | 人工（导出快照与防覆盖） |
| 18 | 人工（空日志导出） |
| 19 | 人工（退出收尾预算） |
| 20 | 人工（测试页交互与冒烟测试） |
| 21 | 人工（常用组合） |
| 22 | 人工（客户端连接与自检） |
| 23 | 人工（模型导入） |

## 发布记录模板

每次发布在 release 记录中照抄填写：

| 字段 | 内容 |
|---|---|
| 日期 | YYYY-MM-DD |
| Commit | `abcdefg`（发布 tag 指向的 commit） |
| 包 / SKU | `LlmLauncher-single.zip` / `LlmLauncher-folder.zip`（按本次实际产物填） |
| 执行人 | 姓名或角色 |
| 证据目录 | `C:\Temp\release-<日期>\`（截图、日志、命令输出） |
| 自动门禁 | `scripts/verify.ps1` 通过/失败；`scripts/verify-docs.ps1` 通过/失败 |
| #1 / #2 / #3 | 通过 / 不通过（每次发布必填） |
| 其他触及项 | 逐条 `#N：通过 / 不通过` |
| N/A 项 | 逐条 `#N：N/A — 理由` |
| 豁免与批准 | 豁免项、理由、批准人；无则写「无」 |

## 真机回归记录（2026-12-27，#36）

范围：在真实 `C:\Local_Llm\engines` / `C:\Local_Llm\models` 上跑当前 config 的 llama.cpp CUDA/CPU 与 Basalt；不改配置、不下载。

| 路径 | 实测结果 |
|---|---|
| llama.cpp CUDA（b12977，MiniCPM5-15B-A2.5B-Q4_K_M.gguf，fast/rounds1/max-tokens128） | 退出码 0；TTFT 156.4 ms，prefill 4184.7 tok/s，decode 163.4 tok/s，128/128；日志监听 127.0.0.1:8093；`/metrics` 可读（差分 decode 162.3/自报 161.0，prefill 2,841.7/自报 2,841.7，窗口 2.0 s） |
| llama.cpp CPU（b12973，同一模型，fast/rounds1/max-tokens32） | 退出码 0；TTFT 5151 ms，prefill 122.6 tok/s，decode 28.5 tok/s，32/32；`/metrics` 可读（差分 decode 29.1/自报 28.2，prefill 122.6，窗口 12.6 s） |
| Basalt v0.11.0（Swift-Qwen4-35B-A3B-NVFP4.basalt，fast/rounds1/max-tokens128） | 退出码 0；TTFT 319 ms，prefill 4181.2 tok/s，decode 445.2 tok/s，128/128；响应 timings 来源；加载期 `/metrics` 503 导致备注“不可读”，加载后手工 GET 200（2632 字节，含 `hardware.gpus[0]`）→ 已开 bug #37 |
| 并发基准（CUDA 2 路 × 出 256，Full 并发场景，rounds1，预热 1 + 正式 1） | CompletionMed 512 = 2×256 全跑满；TTFT 中位 1880.3 ms；单路 prefill 中位 161.8 tok/s；合计 decode 147.4 tok/s；`/metrics` 差分 decode 162.0（自报 161.3）、prefill 3,542.6；墙钟 5.3 s；无早停 |
| 并发早停判定（单轮 2 路：一路 256/256 跑满，另一路 12/256 EOS 早停，调 `CompleteConcurrentRound`） | `AllRoutesFull=false`、`MaxTokens=512`、`CompletionTokens=268`（上限按路数累计，不因早停缩水） |
| 长稳（CUDA 1 分钟，数数字 pp≈1100 出 256，硬上限 = 60+120=180 s） | 实际 63.1 s 结束，38 轮；CompletionMed 256；TTFT 中位 140.6 ms；prefill 4691.9 tok/s；decode 中位 174.8 tok/s；首窗 172.5 → 末窗 175.1 tok/s（101.5%，无掉速）；未触硬上限；监控窗未开故温/功耗未采 |
| 硬件监控（SystemSampler 3 s 后） | Available=true；RTX 5060 Ti：load 1%，VRAM 1821/16311 MiB，temp 40.1 °C，power 21.2 W，clock 2632 MHz，VRAM 结温 50 °C，PCIe Rx/Tx 8.2/3.7 MB/s；CPU load 7.4%；内存 16.3/95.7 GB；CPU 温度/功耗、SSD 温度、磁盘读写为 null（非管理员/PawnIO 限制，按约定 null 不顶 0） |
| 引擎清理 | 回归后 `Get-Process` 无 llama/ninfer/basalt/strata 残留 |
| 历史 CSV | 主 `%LOCALAPPDATA%\LlmLauncher\bench-history.csv` 41 行（含表头）整行去重无重复；并发/长稳隔离历史各 2 行（表头+1 条）无重复 |

未验证项（明确记录，不以源码推断冒充实测）：
- NInfer：`C:\Local_Llm` 下无 `ninfer-serve.exe` 与 `.ninfer` 模型文件，未验证。
- Strata：无 `run-strata.bat` / 推理可执行与 `.strata` 运行配置；仅有 Strata Terminal 与 `qwen4-35b-a3b/trunk40.gguf`，未验证。
- 双 GPU / 核显+独显：本机只有一块 RTX 5060 Ti，其余为虚拟显示适配器，无法验证“监控字段来自同一主 GPU”。
- 完整托盘/UI 交互未在本次自动化回归中覆盖，仍按清单 #1–#22 人工验收。

观察（未复现，不单独开票）：首采 `GpuFanPct` 曾读到 640，复采为 0；原始 LHM 风扇传感器两次均为 Fan=0，暂记为初始化瞬态。

证据文件：`C:\Temp\regression-36\cuda-fast.json`、`cpu-fast.json`、`basalt-fast.json`、`concurrent\concurrent-result.json`、`longrun\longrun-result.json`、`monitor-snapshot.json`。

## 发行双 SKU 与真实首启验收记录（2026-12-27，#28）

范围：从最终 HEAD 重新发布 v0.1.0 双 SKU，并在干净 `%LOCALAPPDATA%\LlmLauncher` 状态目录用 single SKU 走真实首启。

| 项目 | 结果 |
|---|---|
| single SKU | `publish/LlmLauncher-single.zip` 与 `publish/SHA256SUMS-single.txt` 已生成；zip 哈希与清单一致，解压 5 个文件（LlmLauncher.exe、README.md、LICENSE、RELEASE-NOTES.md、SHA256SUMS.txt），内层校验 4 条全对 |
| folder SKU | `publish/LlmLauncher-folder.zip` 与 `publish/SHA256SUMS-folder.txt` 已生成；zip 哈希与清单一致，解压 236 个文件，内层校验 235 条全对 |
| 版本/内容 | 两 SKU 的 `LlmLauncher.exe` ProductVersion 均为 `0.1.0+<发布时 HEAD 短 SHA>`（发布时已核对）；zip 均含 README/LICENSE/RELEASE-NOTES/SHA256SUMS，均不含 `config.json` / `config.json.example` |
| folder SKU 入口 | `LlmLauncher.exe --version` 输出 `LlmLauncher 0.1.0+<发布时 HEAD 短 SHA>`、退出码 0；`--selftest` 退出码 0 且输出 selftest OK |
| 真实首启（single SKU） | 空状态目录启动自动生成 `config.json`；向导首屏为「首次使用 · 第 1 步：设置目录」；填引擎目录 `C:\Local_Llm\engines`、模型目录空目录并应用 |
| 添加引擎/探针 | 添加引擎选 `llama.cpp CUDA` 预设，exe 指向 `llama-b12977-bin-win-cuda-13.5-x64\llama-server.exe`，运行探针成功（`--help` 依据、默认参数含 `--host 127.0.0.1 --port 8093 --metrics` 等）；保存后重新扫描 |
| 本地导入模型 | 通过「导入模型…」选择 `C:\Local_Llm\models\MiniCPM\MiniCPM5-15B-A2.5B-Q4_K_M.gguf`，复制到隔离模型目录完成（9,115,883,936 字节）；界面识别 1 个匹配项并自动选中 |
| 启动 | 点「启动服务」后 llama-server 启动，模型加载完成；界面显示「服务已就绪 · 127.0.0.1:8093」，日志含 `model loaded` / `listening on http://127.0.0.1:8093` |
| 客户端连接自检 | 运行页展开「连接到客户端」，Base URL `http://127.0.0.1:8093/v1`；刷新连接信息显示「模型列表可读」；点「验证生成」后显示「模型列表可读 · 已收到首字 · 生成正常结束 · 首字 73 ms」 |
| 停止 | 点「停止服务」后界面显示「已停止」「引擎已停止，显存已释放」；`Get-Process llama-server` 无进程，`GET /health` 不可达 |
| 未签名/SmartScreen | README「系统要求与限制」已写明当前发行包未做代码签名、SmartScreen 可能提示未知发布者及「更多信息 → 仍要运行」说明 |

首启过程发现的问题（已开 bug #38，不影响本次启动/连接自检/停止最终通过）：
- 默认模板自带空 exe 的 `llama_cpp_CUDA` 占位条目，导致设置目录后向导直接跳到第 3 步、跳过第 2 步；添加真实引擎时因 `gguf` 已被占位条目占用触发冲突确认，并产生两个同名 `llama.cpp CUDA` 条目，需要手动删除空占位条目。
- 导入模型并自动选中真实引擎 `llama-server` 后，「推理引擎」下拉框显示占位「选择推理引擎」，但 `ui-state.json` 的 `引擎=llama-server`，启动命令与启动行为使用真实引擎。

发布脚本修复：`scripts/publish.ps1` 原先在管道后读取 `$LASTEXITCODE` 得到空值，导致“无法读取当前 git 提交”误报；已改为在管道前保存退出码并提交 `966ea1d`。

验证：`pwsh -NoProfile -File scripts/verify.ps1` 全绿（构建 0 错误 0 警告、selftest OK、--version 0.1.0、LICENSE 与模板/导出门禁通过）。
