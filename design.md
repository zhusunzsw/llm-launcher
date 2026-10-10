# 大模型启动器 — 项目设计（**迁移中**）

> ⚠️ **本文件正在拆分，内容已陆续迁往 `docs/`。** 最终会被删除。
> 已迁走：目标与边界、分层架构、工程结构、技术栈、端到端启动流程、范围清单 → [`docs/architecture.md`](docs/architecture.md)
> 尚未迁走：§3 核心逻辑、§4 参数文件规格、§5 前端 UI、§8 配置、§10–§13 计划与已定项。
> 现行文档入口见 [`AGENTS.md`](AGENTS.md)；变更历史见 [`docs/CHANGELOG.md`](docs/CHANGELOG.md)。

## 3. 核心逻辑

> 逐文件 API 见 `design-technical.md` §3–§8（该文件同样在迁移中）。

### 3.1 配置（`Core/ConfigService.cs`）
- `config.json` → 强类型对象（`System.Text.Json`）。键名用中文，靠 `[JsonPropertyName]` 直接映射。
- **配置唯一一份**：只保留 `LlmLauncher/config.json`，不复制到输出目录。
  `ConfigService` 从 exe 目录向上逐级找第一份 `config.json`，以它所在目录为相对路径基准（`AppRoot`）；
  相对路径按基准展开成绝对路径 → 测试可注入临时目录。
- 缺文件 / 解析失败 → **返回空配置 + `Warnings`**，不抛异常。

### 3.2 引擎（`Core/EngineService.cs`）
- 遍历 `config.json` 的「引擎」节点（按引擎名排序 → UI 顺序稳定），逐个补全 exe 绝对路径。
- 找不到 exe → **该引擎不列入**，写进 `Warnings`（UI 展示）。
- 命中多个同名 exe → 取字典序第一个 + 警告（确定性，不再「看枚举顺序」）。

### 3.3 模型（`Core/ModelService.cs`）— 引擎↔模型对应
- `GetModels(模型目录, engine)`：递归扫 `*.{engine.ModelFormat}`（`*.gguf` / `*.ninfer`）。
- **排除 `mmproj-*`**（视觉辅助模型，不是可启动模型）。
- **同名参数**：`Path.ChangeExtension(模型, ".txt")`（**换扩展名**，真实文件是 `X.gguf` + `X.txt`），
  存在才记 `ParamPath`；不存在留空 → 走默认参数。
- **显示名** = 相对 `models/` 的路径去扩展名。真实仓库里 `mmproj-*` 这类文件**在不同子目录重名**，
  纯文件名无法区分，所以必须带父目录。

### 3.4 参数（`Core/ParamService.cs`）— 只读 + 内存规范化
- 读 `ParamPath`（UTF-8，CRLF，**行尾可能带空格** → 每 token `Trim()`）。
- 跳过空行；跳过 `#` **行首**的整行注释（保留行内 `#`）。
- `"..."` 内空格算同一个 token，引号去掉。
- **删掉第 1 个 token**（若是引擎 exe 主名）—— 真实 `.txt` 第 1 行就是完整命令行。
- **剔除模型参数**：`-m` / `--model` / `--hf` / `-hf` 连值删掉，裸的 `.gguf`/`.ninfer` 路径也删掉
  —— 模型永远由 UI 选中项决定。（实测：重复 `-m` 是「后值盖前值」，旧 `.txt` 会把 UI 选的模型顶掉。）
- **保留路径类参数**：`--mmproj` / `--chat-template-file` / `--grammar-file` / `--prompt-file` / `--lora` /
  `--draft-model` 等**连值保留**（否则 `--mmproj` 会变成悬空参数）。
- **路径重写**：`.txt` 里的绝对路径按**相对路径尾**在 `models/`、`models/templates/` 下匹配；
  命中 → 换成真实路径；未命中 → 原样保留 + 记 `Warnings`。**不再用「旧文件是否存在」来决定是否重写**。

### 3.5 启动（`Core/LauncherService.cs`）
- **拼参数**（`BuildArgs`，确认框与实际启动**共用同一份**）：
  ```
  llama_cpp : llama-server.exe  -m "<选中模型>"  { 同名 .txt 规范化结果 或 引擎默认参数 }
  NInfer    : ninfer-serve.exe      "<选中模型>"  { 同名 .txt 规范化结果 或 引擎默认参数 }
  ```
  **NInfer 默认不加 `--model-id`**（引擎读 `.ninfer` 内置 `model_id`；仅 `.txt` 显式写才覆盖）。
- **执行**：`System.Diagnostics.Process`，`UseShellExecute=false`、`CreateNoWindow=true`、
  `WorkingDirectory` = exe 所在目录（llama 要同目录 dll，NInfer 要同目录 ffmpeg 等 dll），
  stdout/stderr 重定向 → 逐行事件 → UI 日志（保留最近 2000 行）。
- **停止**：`taskkill /F /T /PID`（杀**整个进程树**）→ 失败则 `Kill(entireProcessTree: true)` 兜底。
- **单实例**：已有引擎在跑则拒绝再启动，提示「请先停止」。
- 大模型首启动慢 → 进程异步 + 流式日志，UI 不卡。

### 3.6 测速（`BenchmarkService.cs` + `BenchmarkRunner.cs` + `CorpusGen.cs` + `BenchForm.cs`）
- **独立窗口**：主窗底栏「测速」按钮（仅服务运行时可用）打开非模态测速窗——级别、语料、
  长度阶梯、并发、专项开关、过程日志、结果表、逐段速度曲线全在窗内；主窗只负责从最终参数
  解析 `--host/--port` 并把引擎日志行与启动期日志快照（capacity 行）传给它。
- **三级基准矩阵**（一次点击选档，选项随级别解锁）：
  - **L1 快测**（≈1 分钟）：数数字单场景，预热 1 轮丢弃 + N 轮取中位/最优/p95；数数字指令**带终点**
    （无界续数会被部分模型理解成一问一答，输出「301」就 EOS，实测 4/1000 未跑满、decode 全废）；
  - **L2 标准测**（≈5-10 分钟）：+ 三语料对照（数数字可预测 / 随机四位数不可预测 / 散文居中——
    三者一起才能说清投机解码的真实收益）+ 长度阶梯（pp128/4k/16k/64k）+ 短出 128 场景（看 TTFT 占比）；
  - **L3 全面测**（30 分钟以上）：+ 并发 2/4/8 路 + **超窗换页**（题面 = KV 池 ×1.25/×2.5/×5，
    统计 `kvmem_score: SELECT` 行数验证换页在跑）+ **第二轮复用测试** + nvidia-smi 1s 周期采样
    （峰值显存/温度/功耗/平均利用率——热降频会让后几轮变慢，没监控会误判成引擎问题）。
- **单轮口径对齐 NInfer 复现白皮书 §8.5「短测」**（**外部文档，未入库**）：`max_tokens`（默认 1000）+
  `temperature=0` + `reasoning_effort=none`（关思考防吃掉 max_tokens）。
- **读数三级优先**：① 引擎控制台 `req#N done` 行（NInfer 权威口径）；② 响应 `timings` 字段；
  ③ 客户端计时估算。并发场景 req# 行对不上号，主动降级到 ②③。
- **逐 token 速度曲线**：流式 delta 按字符累计采样，用引擎自报 completion_tokens 标定
  chars→token 比例，每 50 token 报一段瞬时速度。
- **防缓存命中**：prompt 首部拼随机盐；`cache% ≥ 5%` 时结果行追加警告（复用测试两轮不加盐）。
- **跑满校验**：**decode 只统计「跑满」轮**（完成 ≥98% max 或 finish=output limit）；全部早停 →
  decode 置「-」并在备注给出 finish 原因。TTFT/prefill 不受早停影响。
- **历史回归**：汇总行追加到 `<AppRoot>\bench-history.csv`（UTF-8 BOM；17 列含题面tok 与语料种子）。

### 3.7 性能监控（`SystemSampler.cs` + `LiveGenParser.cs` + `MonitorForm.cs`）
- **独立窗口**：主窗底栏「监控」按钮打开非模态监控窗（单实例）。与测速窗不同：
  **不依赖服务是否运行**——未启动也能看 CPU/内存/GPU。
- **参考但不移植**：形态取自 `denjhang/llama-monitor`，**不引入**它的 tee 代理 / live-gen 落盘 / 复活狗 / 上下文占用率。
- **硬件采样**：进程内用 `LibreHardwareMonitorLib` 每秒读一次。**读不到的项一律 `null`，绝不用 0 顶替**；
  CPU 温度/功耗额外加 `>0` 守卫（PawnIO 通道不通时 LHM 返回 **0 而非 null**）。
- **实时读数**：解析引擎控制台行，不额外开 HTTP 轮询。
- **prefill 的实时性两个引擎族都拿不到**：llama.cpp 只在请求结束行给 → 标「上一请求」；NInfer 是 5s 窗口行 → 标实时。
- **12 块瓷砖**；**进度条只画有天然上限的 6 项**——功耗/速度/存活时间没有上限，画空槽会被读成「0%」。
- **陈旧读数守卫**：三块实时瓷砖都带 `!_launch.IsRunning` 判据，服务一停立刻撤下读数。
- **已知缺口**：CPU 温度需**管理员**运行 + PawnIO 驱动（本机 2.0.1.0），且 LHM 必须 ≥0.9.6；draft 解析未经真实验证。

---

## 4. 参数文件规格（两个引擎一致）

| 项 | 规格 |
|---|---|
| **文件名** | 与模型同名，**换扩展名**为 `.txt` |
| **位置** | 与模型**同目录** |
| **格式** | 每行 1 个或多个参数；`"..."` 内空格=同一个值；`#` **行首**=注释；空行忽略 |
| **行尾** | 真实文件是 CRLF、行尾可能带空格 ⇒ 每个 token 先 `Trim()` |
| **只读** | 原文件**永不改写**；只在内存里规范化（去 exe 名 / 去模型参数 / 重写路径） |
| **路径重写** | 按**相对路径尾**重写到当前 `models/` 或 `models/templates/` |
| **无文件** | **整个改用**引擎默认参数（不叠加） |
| **编码** | UTF-8 |

> llama_cpp 真实 `.txt`（**完整命令行 + 旧绝对路径**，会去掉 exe 名与 `-m`，路径会重写）：
> ```
> llama-server.exe -m "C:\llama.cpp\models\...\X.gguf" --mmproj "C:\llama.cpp\...\mmproj-...gguf"
>   -c 80000 -ngl 99 --threads 6 --host 127.0.0.1 --port 24548 --jinja
> ```
> NInfer 真实 `.txt`（纯参数行，不以 exe 名开头）：
> ```
> --mmproj "C:\llama.cpp\...\mmproj-...gguf" -c 64000 -ngl 99 --threads 6 --host 127.0.0.1 --port 24548
> ```

---

## 5. 前端 UI（WinForm，四区，无第三方控件）

1. **引擎区**：`ComboBox` + **刷新按钮**；下方 `Label` 显示配置与引擎警告。
2. **模型区**：`ComboBox`（选引擎后按格式刷新；显示相对路径，重名可区分）。
3. **参数卡**：只读 `RichTextBox`：来源 `.txt` / 规范化后的 token / 被重写的路径 / 警告；
   无 `.txt` → 明确写「无同名 `.txt` → 使用引擎默认参数」并**列出默认参数**；底部显示「**将执行**」的完整命令。
4. **操作区**：**启动**（确认框里显示**真实命令**与参数来源）/ **停止** / **测速** / **监控** /
   流式日志（只读 `RichTextBox`）/ 状态行。
5. **测速窗（`BenchForm`，独立非模态）**：级别单选 + 轮数 + 语料/长度阶梯/并发/专项勾选项
   （随级别解锁）+ 过程日志 + 结果表（`DataGridView`）+ 逐段速度曲线（`Graphics` 手绘折线）+ 历史 CSV 入口。
6. **监控窗（`MonitorForm`，独立非模态）**：12 块瓷砖；有天然上限的项配进度条；下方状态行 + 副标题。

**交互流**：启动 → 扫描引擎（空态提示）→ 选引擎 → 模型列表刷新 → 选模型 → 参数卡刷新 →
点**启动** → 确认（看到的就是要执行的）→ 执行 → 流式日志 → **停止**（或进程自行退出 → 恢复按钮）。

> 线程：日志与退出事件来自**后台线程**，必须 `Invoke`/`BeginInvoke` 回 UI 线程。

---

## 8. 配置（`config.json`）

**完整规格见 `design-technical.md` §4.1（迁移中）。** 这里只列结构：

| 键 | 内容 |
|---|---|
| `引擎目录` / `模型目录` / `模板目录` | 三个根目录；相对路径按 exe 目录展开 |
| `引擎.<名>.显示名` / `模型格式` | UI 显示名；`gguf` / `ninfer`（大小写、带点都会归一化） |
| `引擎.<名>.exe名` / `exe路径` | `exe路径` 优先（本机 NInfer 必须显式写，因为有**两个**同名 exe） |
| `引擎.<名>.模型参数` | `-m` = 用 `-m <路径>` 传模型；**空串 = 位置参数** |
| `引擎.<名>.默认参数` | **token 数组**，无同名 `.txt` 时才用 |
| `测速`（可选） | `prompt` / `maxTokens`（1000）/ `model` / `reasoningEffort`（`none`）/ `rounds`（3）/ `timeoutSeconds`（300）/ `historyRuns` |
| `模型.<相对路径>.环境变量` | 每模型环境变量，启动时注入；`EnvBtn` 编辑 |

- 默认参数来源是**本机真实 bat**：`llamacpp-start.bat` 与 `engines/ninfer/build-vision/ninfer_start.bat`。
- **不注入环境变量**：与磁盘模型对应的 `ninfer_start.bat` 并没有 `set CUDA_VISIBLE_DEVICES`。
- 配置**只读**，本版本不改写。

---

## 10. 开发计划（分阶段，**每步一次 commit**）

- **阶段 1 — 核心（纯逻辑）**：`Data` 三实体 + 四个 Service；**产物**：核心跑通。
- **阶段 2 — 启动**：`LauncherService` + 测试。**产物**：`BuildArgs` 两引擎都正确。
- **阶段 3 — UI**：`MainForm` 四区（跨线程、确认显示真实命令、关闭时停引擎）。
- **阶段 4 — 集成**：真实引擎 + 真实模型各起停一次。**产物**：可稳定使用。

> 顺序：核心 → 启动 → UI → 集成；核心不依赖 UI。
> **历史注记**：原阶段 1/2 提到「同步写 `Tests/`」——该工程已于 2026-09-24 移除，单测判据不再适用。

**已落地的后续阶段**（各一次 commit，详见 [`docs/CHANGELOG.md`](docs/CHANGELOG.md)）：
- 测速窗（三级基准矩阵 + 速度曲线 + 历史 CSV）—— 2026-10-07/08；
- 性能监控窗（硬件采样 + 实时 tok/s / prefill / draft + 进度条 + 存活时间）—— 2026-10-10。

---

## 11. 风险与对策

> 与技术实现文档 §14 是**同一张表**（已核对逐行一致）；合并后的单一来源见 [`docs/decisions.md`](docs/decisions.md)。

| 风险 | 对策 |
|---|---|
| `.txt` 里旧模型的 `-m` 顶掉 UI 选中的模型 | 剔除模型参数（实测重复 `-m` = 后值盖前值） |
| 默认参数与 `.txt` 叠加 → 重复 `--host/--port` | **二选一**，不叠加 |
| 路径重写误命中（重名文件多） | 只按**相对路径尾**（含父目录）+ 要求 `File.Exists`；未命中保持原样 + 警告 |
| `mmproj-*.gguf` 被当模型 / `--mmproj` 变悬空 | 前缀排除；路径类参数连值保留 |
| 两个同名 `ninfer-serve.exe` | `config.json` 的 `exe路径` 显式钉死；命中多个时警告 |
| 路径基准错 | 统一以 exe 目录为起点 + `config.json` 唯一一份、向上定位 |
| 模型显示名歧义 | 用**相对模型根的路径**，不用纯文件名 |
| NInfer `--model-id` | 默认不传，读 `.ninfer` 内置；仅 `.txt` 显式写才覆盖 |
| 参数文件缺失/读失败 | 无 → 默认参数；读失败 → 提示「用默认」，不 crash |
| 中文字符名/路径 | 全程 UTF-8；`ArgumentList` 自动处理引号与空格 |
| 大模型首启动慢 | 异步进程 + 流式日志，UI 不卡 |
| 进程树残留（占显存） | `taskkill /F /T` + `Kill(entireProcessTree: true)`；关窗先停引擎 |
| 跨线程改控件 | 日志/退出事件统一 `BeginInvoke` 回 UI 线程 |

---

## 12. 已确认项（用户已答）

1. **引擎范围**：✅ 三个：llama_cpp + llama-kvmem_cpp + NInfer；都要启动。
2. **模型格式**：✅ 两种：`.gguf` + `.ninfer`；都要扫（统一根、递归）。
3. **.NET 版本**：✅ 本机 .NET 10（10.0.401）；TFM = `net10.0-windows`。
4. **工程命名**：✅ `LlmLauncher`（`LlmLauncher.csproj`）。
5. **参数规格**：✅ 同名 `.txt`；只读；引号感知 + 去 exe 名 + 去模型参数 + 路径重写；无 → **改用**默认参数（不叠加）。
6. **引擎/模型对应**：✅ 要；选引擎后模型按格式过滤（统一 `models/` 递归）。
7. **NInfer `--model-id`**：✅ 默认读 `.ninfer` 内置；仅 `.txt` 显式写才覆盖。
8. **测试（历史）**：原为「✅ 零 NuGet `Tests/` 控制台程序」；已于 2026-09-24 移除，
   当前交付判据 = 构建 0 警告 0 错误 + 功能验证。
9. **默认参数来源**：✅ 本机真实 bat，**不是** `start_4090.bat`。
10. **性能监控（2026-10-10）**：✅ 参考 `denjhang/llama-monitor` 但只做「电脑性能 + 面板读数」；
    ✅ **放行打破零 NuGet**，引 `LibreHardwareMonitorLib` 0.9.6；✅ 面板含实时 tok/s、prefill、draft、存活时间；
    ⏳ CPU 温度在管理员下能否显示，待用户实测（本机 PawnIO 2.0.1.0 + LHM 0.9.6）。

---

## 13. 下一步

**§10 的开发计划已全部落地**（阶段 1–4 + 测速窗 + 性能监控窗，逐条见 [`docs/CHANGELOG.md`](docs/CHANGELOG.md)）。

当前唯一未决项：**CPU 温度在管理员下能否显示** —— 需用户以管理员运行实测
（本机 PawnIO 2.0.1.0 + `LibreHardwareMonitorLib` 0.9.6；若面板仍为 `—`，下一步是更新 PawnIO 驱动）。

> AI生成
