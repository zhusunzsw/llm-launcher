# 大模型启动器 — 项目设计（C# WinForm · 双引擎 · 图形化选择 + 启动）

> 本文件是**方案**（目标、边界、流程、选型、计划）。
> **代码规格**（逐文件、可直接照抄的 API 与实现）在《`design-technical.md`》——两份文档有冲突时**以技术实现文档为准**，
> 且技术实现文档里每条关键结论都标了**实测来源**（本机真实 `.txt` / `.bat` / exe `--help`）。

## 0. 目标与边界

**目标（图形化界面，手动选择 + 启动）**：
1. 读取 `engines/` 中的**多个推理引擎** → 界面下拉手动选择（已确认两个：llama_cpp / NInfer）；
2. 读取 `models/` 中的**多个模型** → 界面下拉手动选择（已确认两种格式：`.gguf` / `.ninfer`）；
3. 读取模型的**同名参数文件** `.txt` → 只读展示（规范化后的结果）；
4. 选择引擎 + 模型后**必须能对应上**（按格式过滤）→ 确认 → 启动 → 流式日志 → 停止。

**两个引擎（已确认）**：
- **llama_cpp**：`llama-server.exe`，模型 `.gguf`，参数 = 同名 `.txt`（参照 `engines/llama-b10956-bin-win-cuda-13.3-x64/llamacpp-start.bat`）；
- **NInfer**：`ninfer-serve.exe`，模型 `.ninfer`，参数 = 同名 `.txt`（参照 `engines/ninfer/build-vision/ninfer_start.bat`）。

**参数取值规则（关键）**：**同名 `.txt` 与引擎默认参数是"二选一"，不是叠加** ——
有 `.txt` 就**只用** `.txt`（已按其规则规范化），没有就**只用** `config.json` 里的默认参数。
这与 `llamacpp-start.bat` 的实际行为一致；叠加会重复传 `--host/--port`。

**不做**：其他引擎（接口已预留）；多实例并发；GPU 检测；自动下载；直接启动模式（bat 的命令行指定模型）；桌面壳之外。

**设计原则**：
- 引擎 = 可执行文件（按 `exe名` 识别，**不依赖目录名**）；
- 模型 = 文件；**不同引擎对应不同格式**（llama_cpp→`.gguf`，NInfer→`.ninfer`）；
- 参数文件 = **只读**（原文件永不改写，只在内存里规范化）；
- **best-effort**：配置缺失/参数文件缺失/读失败都**不 crash**，降级 + 提示；
- **引擎 ↔ 模型匹配**：选引擎后，模型列表只显示该引擎支持的格式。

---

## 1. 总体架构（C# WinForm）

```
┌──────────────────────────────────────────────────┐
│  WinForm UI (MainForm)                           │ ← 引擎下拉+模型下拉+参数卡+启动/停止+日志
└───────────────┬──────────────────────────────────┘
                │ 事件 / 调用
┌───────────────▼──────────────────────────────────┐
│  服务层 Core（纯逻辑，可单测，不依赖 UI）        │ ← 配置·引擎·模型·参数·启动
└───┬──────────────────────────────────┬───────────┘
    │ 读文件 / 起进程                   │
┌───▼──────────────┐            ┌───────▼───────────┐
│ engines/ models/ │            │ 子进程 llama-server│
│ (git 忽略)        │            │ / ninfer-serve     │
└──────────────────┘            └───────────────────┘
```

**分层**：UI 只做"选 + 显示"，全部逻辑在 `Core/`；`Core/` 不引用 `System.Windows.Forms`，因此**可离线单测**。
本版本只做**文件系统 + 进程**（无网络）。

---

## 2. 目录结构

```
llm-launcher/                    # 仓库根
├── engines/                     # git 忽略 · 两引擎都放这里
│   ├── llama-b10956-bin-win-cuda-13.3-x64/   # llama.cpp（llama-server.exe）
│   └── ninfer/                  # NInfer 源码树，exe 在 build/apps 与 build-vision/apps
├── models/                      # git 忽略 · .gguf + .ninfer + 同名 .txt（递归；排除 mmproj-*）
│   ├── Qwen3.8-27B/             # 真实示例目录（含嵌套子目录）
│   └── templates/               # 聊天模板（chat_template.jinja）
│
├── LlmLauncher/                 # 本工程（进 git）
│   ├── LlmLauncher.csproj       # net10.0-windows · WinExe · x64 · 零包引用
│   ├── Program.cs
│   ├── config.json              # 目录 + 引擎表 + 默认参数（唯一一份，不复制到输出目录）
│   ├── MainForm.cs              # UI 逻辑
│   ├── MainForm.Designer.cs     # 控件布局
│   ├── Data/                    # Engine.cs · Model.cs · Param.cs
│   ├── Core/                    # ConfigService · EngineService · ModelService
│   │                            # ParamService · LauncherService
│   └── Tests/                   # 零 NuGet 测试工程（手写断言 + 退出码）
├── design.md                    # 本文件（方案）
├── design-technical.md          # 代码规格（实现时照它写）
└── AGENTS.md                    # 项目说明书 + 硬性规定
```

> - 两引擎都放 `engines/`；两格式都放 `models/` 同一根下**递归**枚举；参数 `.txt` 与模型**同目录**。
> - **exe 定位**：`config.json` 的 `exe路径` 优先；留空则按 `exe名` 递归搜索，命中多个时取**字典序第一个**并警告。
>   本机 `engines/ninfer/` 下正好有**两个**同名 `ninfer-serve.exe`（`build/apps`、`build-vision/apps`），
>   所以 `exe路径` 显式钉到 `build-vision`（与真实 bat、与磁盘上那个 `.ninfer` 模型同源）。

---

## 3. 核心逻辑（**API 以技术实现文档为准**）

> 下面只写"做什么/为什么"。逐行可编译的代码在《design-technical.md》§3–§8。

### 3.1 配置（`Core/ConfigService.cs`）
- `config.json` → 强类型对象（`System.Text.Json`）。键名用中文，靠 `[JsonPropertyName]` 直接映射。
- **配置唯一一份**：`config.json` 只保留 `LlmLauncher/config.json`，不复制到输出目录。
  `ConfigService` 从 exe 目录向上逐级找第一份 `config.json`，以它所在目录为相对路径基准（`AppRoot`）；
  相对路径按基准展开成绝对路径 → 测试可注入临时目录。
- 缺文件 / 解析失败 → **返回空配置 + `Warnings`**，不抛异常。

### 3.2 引擎（`Core/EngineService.cs`）
- 遍历 `config.json` 的「引擎」节点（按引擎名排序 → UI 顺序稳定），逐个补全 exe 绝对路径。
- 找不到 exe → **该引擎不列入**，写进 `Warnings`（UI 展示）。
- 命中多个同名 exe → 取字典序第一个 + 警告（确定性，不再"看枚举顺序"）。

### 3.3 模型（`Core/ModelService.cs`）— 引擎↔模型对应
- `GetModels(模型目录, engine)`：递归扫 `*.{engine.ModelFormat}`（`*.gguf` / `*.ninfer`）。
- **排除 `mmproj-*`**（视觉辅助模型，不是可启动模型）。
- **同名参数**：`Path.ChangeExtension(模型, ".txt")`（**换扩展名**，真实文件是 `X.gguf` + `X.txt`），
  存在才记 `ParamPath`；不存在留空 → 走默认参数。
- **显示名** = 相对 `models/` 的路径去扩展名（如 `Qwen3.8-27B/huihui/Huihui-...-mtp`）。
  真实仓库里 `mmproj-Qwen3.8-27B-BF16.gguf` 这类文件**在不同子目录重名**，纯文件名无法区分，所以必须带父目录。

### 3.4 参数（`Core/ParamService.cs`）— 只读 + 内存规范化
- 读 `ParamPath`（UTF-8，CRLF，**行尾可能带空格** → 每 token `Trim()`）。
- 跳过空行；跳过 `#` **行首**的整行注释（保留行内 `#`）。
- `"..."` 内空格算同一个 token，引号去掉。
- **删掉第 1 个 token**（若是引擎 exe 主名，如 `llama-server.exe`）—— 真实 `.txt` 第 1 行就是完整命令行。
- **剔除模型参数**：`-m` / `--model` / `--hf` / `-hf` 连值删掉，裸的 `.gguf`/`.ninfer` 路径也删掉
  —— 模型永远由 UI 选中项决定。（实测：重复 `-m` 是"后值盖前值"，旧 `.txt` 会把 UI 选的模型顶掉。）
- **保留路径类参数**：`--mmproj` / `--chat-template-file` / `--grammar-file` / `--prompt-file` / `--lora` /
  `--draft-model` 等**连值保留**（否则 `--mmproj` 会变成悬空参数）。
- **路径重写**：`.txt` 里的绝对路径（旧 `C:\llama.cpp\...`）按**相对路径尾**在 `models/`、`models/templates/`
  下匹配；命中 → 换成真实路径；未命中 → 原样保留 + 记 `Warnings`。
  **不再用"旧文件是否存在"来决定是否重写**（那种启发式很脆）。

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
- **单实例**：已有引擎在跑则拒绝再启动，提示"请先停止"。
- 大模型首启动慢 → 进程异步 + 流式日志，UI 不卡。

### 3.6 测速（`Core/BenchmarkService.cs` + `Core/BenchmarkRunner.cs` + `Core/CorpusGen.cs` + `BenchForm.cs`）
- **独立窗口**：主窗底栏「测速」按钮（仅服务运行时可用）打开非模态测速窗——级别、语料、
  长度阶梯、并发、专项开关、过程日志、结果表、逐段速度曲线全在窗内，主窗只负责从最终参数
  解析 `--host/--port` 并把引擎日志行与启动期日志快照（capacity 行）传给它。
- **三级基准矩阵**（一次点击选档，选项随级别解锁）：
  - **L1 快测**（≈1 分钟）：数数字单场景，预热 1 轮丢弃 + N 轮取中位/最优/p95；数数字指令**带终点**
    （「一直数到 N+10000 为止」——无界续数会被部分模型理解成一问一答，输出「301」就 EOS，实测 4/1000
    未跑满、decode 全废；带终点后同模型同参数跑满）；
  - **L2 标准测**（≈5-10 分钟）：+ 三语料对照（数数字可预测 / 随机四位数不可预测 / 散文居中——
    三者一起才能说清投机解码的真实收益，白皮书实测 600 vs 184 tok/s）+ 长度阶梯
    （pp128/4k/16k/64k，prefill 吞吐随长度非线性）+ 短出 128 场景（看 TTFT 占比）；
  - **L3 全面测**（30 分钟以上）：+ 并发 2/4/8 路（吞吐-延迟曲线；受引擎 `--max-concurrency`
    限制时为串行排队，本身也是发现）+ **超窗换页**（题面 = KV 池 ×1.25/×2.5/×5，
    统计 `kvmem_score: SELECT` 行数验证换页在跑）+ **第二轮复用测试**（长题面问一针再同会话追问，
    判据 cache ≥90% 且第二轮 TTFT 塌缩过半，针答打分不只数 token）+ nvidia-smi 1s 周期采样
    （峰值显存/温度/功耗/平均利用率——热降频会让后几轮变慢，没监控会误判成引擎问题）。
- **单轮口径对齐 NInfer 复现白皮书 §8.5「短测」**：`max_tokens`（默认 1000）+ `temperature=0` +
  `reasoning_effort=none`（关思考防吃掉 max_tokens）。可预测输出让投机解码头（mtp/dflash2）
  全速发挥——散文/思考题面实测会把 decode 拉低 3~6 倍（投机接受率 91.5% vs 28.8%）。
- **读数三级优先**：① 引擎控制台 `req#N done` 行（NInfer 权威口径，TTFT/prefill/decode/cache%/
  投机接受一次全齐）；② 响应 `timings` 字段（llama.cpp：`prompt_n/prompt_ms`、
  `predicted_n/predicted_ms`，llama 系另发 `stream_options.include_usage` 拿流末 usage）；
  ③ 客户端计时估算（TTFT ≈ prefill，总时长 − TTFT ≈ decode）。并发场景 req# 行对不上号，
  主动降级到 ②③。
- **逐 token 速度曲线**：流式 delta 按字符累计采样，用引擎自报 completion_tokens 标定
  chars→token 比例，每 50 token 报一段瞬时速度——能看出换页塌陷、收尾掉速这类终值会掩盖的退化。
- **防缓存命中**：prompt 首部拼随机盐（KV 前缀复用会让第二轮 TTFT 塌到毫秒级）；
  `cache% ≥ 5%` 时结果行追加警告（复用测试两轮不加盐，前缀必须逐字节一致）。
- **跑满校验**：**decode 只统计「跑满」轮**（完成 ≥98% max 或 finish=output limit）：早停轮的几个
  token 瞬时速度是噪声——全部早停 → decode 置「-」并在备注给出 finish 原因与实际输出数；
  部分早停 → 只统计跑满轮。TTFT/prefill 不受早停影响。结果表「出tok」列 = 实际完成中位（非上限）。
- **历史回归**：每次跑完把汇总行追加到 `<AppRoot>\bench-history.csv`（UTF-8 BOM，Excel 友好），
  换引擎版本/改参数后跑一轮即可对比。速度数连同口径（引擎/模型/场景/并发）一起入行，缺口径的数不许进结论。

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
> llama-server.exe -m "C:\llama.cpp\models\Qwen3.8-27B\...\X.gguf" --mmproj "C:\llama.cpp\...\mmproj-Qwen3.8-27B-BF16.gguf"
>   -c 80000 -ngl 99 --threads 6 --host 127.0.0.1 --port 24548 --jinja
>   --chat-template-file "C:\llama.cpp\templates\chat_template.jinja"
> ```
> NInfer 真实 `.txt`（纯参数行，不以 exe 名开头；`#` 行首那行注释会被跳过）：
> ```
> --mmproj "C:\llama.cpp\...\mmproj-Qwen3.8-27B-BF16.gguf" -c 64000 -ngl 99 --threads 6 --host 127.0.0.1 --port 24548
> ```
> 两者都能处理：整行命令 + 绝对路径（去 exe 名 + 重写），或纯参数行（分词）。

---

## 5. 前端 UI（WinForm，四区，无第三方控件）

1. **引擎区**：`ComboBox` + **刷新按钮**（重扫 config / engines / models）；下方 `Label` 显示配置与引擎警告。
2. **模型区**：`ComboBox`（选引擎后按格式刷新；显示相对路径，重名可区分）。
3. **参数卡**：只读 `RichTextBox`：来源 `.txt` / 规范化后的 token / 被重写的路径 / 警告；
   无 `.txt` → 明确写"无同名 .txt → 使用引擎默认参数"并**列出默认参数**；
   底部显示"**将执行**"的完整命令。
4. **操作区**：**启动**（确认框里显示**真实命令**与参数来源 → 是/否）/ **停止** / **测速**（开独立测速窗，见 §3.6）/
   流式日志（只读 `RichTextBox`）/ 状态行。
5. **测速窗（BenchForm，独立非模态）**：级别单选（快测/标准测/全面测）+ 轮数 + 语料/长度阶梯/并发/专项
   勾选项（随级别解锁）+ 过程日志 + 结果表（DataGridView：中位/最优/p95/投机接受/cache%/备注）+
   逐段速度曲线（Graphics 手绘折线，选中行即画）+ 历史 CSV 入口。

**交互流**：启动 → 扫描引擎（空态提示）→ 选引擎 → 模型列表刷新 → 选模型 → 参数卡刷新 →
点**启动** → 确认（看到的就是要执行的）→ 执行 → 流式日志 → **停止**（或进程自行退出 → 恢复按钮）。

> 线程：日志与退出事件来自**后台线程**，必须 `Invoke`/`BeginInvoke` 回 UI 线程。

---

## 6. 启动流程（端到端）

1. UI 点**启动** → 校验选中项 → 用 `BuildArgs` 生成**真实命令**并弹确认框。
2. 确认后 → 检查 exe / 模型文件存在 → `Process` 启动（重定向输出，日志进环形缓冲；先记一行 `[cmd]`）。
3. 前端**流式**接收日志（`OutputDataReceived` / `ErrorDataReceived`）；启动中禁用启动按钮。
4. 点**停止** → `taskkill /F /T`（后台执行，UI 不卡）→ 兜底 `Kill(entireProcessTree: true)` → 恢复按钮。
5. 进程自行退出 → 日志写退出码 → 恢复按钮。
6. 失败（exe/模型缺失、参数错、已在运行）→ 明确提示，UI 状态恢复，**不 crash、不阻塞**。
7. 关闭窗口时若引擎仍在跑 → 弹框确认 → 停止再退出（不留占显存的孤儿进程）。

---

## 7. 技术选型（最小依赖）

| 层 | 选型 | 说明 |
|---|---|---|
| 语言 | C# · .NET **10**（10.0.401）· x64 | 本机已装 |
| TFM | **`net10.0-windows`** | `UseWindowsForms=true` 必须带 `-windows`（否则 NETSDK1136） |
| UI | WinForm 标准控件 | 无第三方控件库 |
| 配置 | `System.Text.Json` | 强类型反序列化 |
| 参数 | `File.ReadAllText` | 只读 |
| 进程 | `System.Diagnostics.Process` | 启动 / 停止 / 流式日志 |
| 测试 | **零包引用控制台程序** | 手写断言 + 退出码；**不用 xunit / `dotnet test`**（会拉 VSTest + 适配器） |

**依赖零**（纯 .NET 标准库 + WinForms）：无包引用、无 NuGet。测试同样零包。

---

## 8. 配置（`config.json`）

**完整规格与示例见《design-technical.md》§4.1 —— 单一来源，避免两处漂移。** 这里只列结构：

| 键 | 内容 |
|---|---|
| `引擎目录` / `模型目录` / `模板目录` | 三个根目录；相对路径按 exe 目录展开 |
| `引擎.<名>.显示名` / `模型格式` | UI 显示名；`gguf` / `ninfer`（大小写、带点都会归一化） |
| `引擎.<名>.exe名` / `exe路径` | `exe路径` 优先（本机 NInfer 必须显式写，因为有**两个**同名 exe） |
| `引擎.<名>.模型参数` | `-m` = 用 `-m <路径>` 传模型；**空串 = 位置参数** |
| `引擎.<名>.默认参数` | **token 数组**，无同名 `.txt` 时才用 |
| `测速`（可选） | `prompt`（非空 = 测速窗「自定义」语料）/ `maxTokens`（1000）/ `model`（空 = 不发）/
  `reasoningEffort`（`none`；空 = 不发该字段）/ `rounds`（3，每场景正式轮数，预热 1 轮自动丢弃）/
  `timeoutSeconds`（300）——缺省即默认值，其余场景选项在测速窗里勾 |
| `模型.<相对路径>.环境变量` | 每模型环境变量，启动时注入；`EnvBtn` 编辑（见 §3.5 env 注入备注） |

- 默认参数来源是**本机真实 bat**：`llamacpp-start.bat`（`--host 127.0.0.1 --port 24548 -ngl 99 -c 4096 -t 8`）与
  `engines/ninfer/build-vision/ninfer_start.bat`（`--host 127.0.0.1 --port 8080 --host-kv-mib 2048 --host-state-slots 2
  --max-context 195000 --kv-capacity auto --kv-dtype nvfp4 --max-concurrency 1 --spec dflash2 --draft-tokens 3
  --lm-head-draft --wddm-evictable-budget --cors`）。
- **不注入环境变量**：与磁盘模型对应的 `ninfer_start.bat` 并没有 `set CUDA_VISIBLE_DEVICES`
  （只有 `start_4090.bat` 才设，而它跑的是**本机不存在**的 `qwen3_6_35b_a3b.ninfer`）。将来多卡真需要再加。
- 配置**只读**，本版本不改写。

---

## 9. MPV 范围（做 / 不做）

**做**：
- WinForm 四区（引擎 + 模型 + 参数卡 + 启动/停止/测速/日志/状态）；
- 枚举引擎（按 `exe名` 定位；两个引擎）；枚举模型（统一根、递归、按格式过滤、排除 `mmproj-`）；
- 引擎↔模型按格式对应；
- 读同名 `.txt`（只读、内存规范化、路径重写），无则用默认参数；
- 确认（显示真实命令）→ 启动 → 流式日志 → 停止（清进程树）；
- 每模型环境变量（编辑 + 启动注入）；
- 独立测速窗口：三级基准矩阵 + 逐段速度曲线 + 历史 CSV 回归（口径见 §3.6）；
- 空态与错误友好提示；`config.json`；两份文档。

**不做**：其他引擎（接口预留）；多实例并发；GPU 检测；自动下载；直接启动模式；参数编辑（只读）；桌面壳之外。

---

## 10. 开发计划（分阶段，**每步一次 commit**）

- **阶段 1 — 核心（纯逻辑）**：`Data` 三实体 + `ConfigService` / `EngineService` / `ModelService` / `ParamService`；
  同步写 `Tests/`（零 NuGet runner）。**产物**：核心跑通，`dotnet run --project LlmLauncher/Tests/Tests.csproj` 退出码 0。
- **阶段 2 — 启动**：`LauncherService`（拼参数 / 执行 / 日志 / 停止）+ 测试。
  **产物**：`BuildArgs` 两引擎都正确（llama 有 `-m`、NInfer 无 `--model-id`、有 `.txt` 不叠加默认）。
- **阶段 3 — UI**：`MainForm` 四区（跨线程、确认显示真实命令、关闭时停引擎）。**产物**：界面完整可操作。
- **阶段 4 — 集成**：真实引擎 + 真实模型各起停一次；完善 `config.json` 与本文件。
  **产物**：可稳定使用。

> 顺序：核心(可单测) → 启动 → UI → 集成；核心不依赖 UI。
> 遵守 AGENTS.md：**每步一次 commit**（可独立回滚），**代码与对应测试同一次提交**，交付前测试全绿。

---

## 11. 风险与对策

| 风险 | 对策 |
|---|---|
| `.txt` 里旧模型的 `-m` 顶掉 UI 选中的模型 | 剔除模型参数（实测重复 `-m` = 后值盖前值） |
| 默认参数与 `.txt` 叠加 → 重复 `--host/--port` | **二选一**，不叠加 |
| 路径重写误命中（重名文件多） | 只按**相对路径尾**（含父目录）+ 要求 `File.Exists`；未命中保持原样 + 警告 |
| `mmproj-*.gguf` 被当模型 / `--mmproj` 变悬空 | 前缀排除；路径类参数连值保留 |
| 两个同名 `ninfer-serve.exe` | `config.json` 的 `exe路径` 显式钉死；命中多个时警告 |
| 路径基准错（旧版用了不存在的 `AppContext.ExecutablePath`） | 统一以 exe 目录为起点 + `config.json` 唯一一份、向上定位 |
| 模型显示名歧义 | 用**相对模型根的路径**，不用纯文件名 |
| NInfer `--model-id` | 默认不传，读 `.ninfer` 内置；仅 `.txt` 显式写才覆盖 |
| 参数文件缺失/读失败 | 无 → 默认参数；读失败 → 提示"用默认"，不 crash |
| 中文字符名/路径 | 全程 UTF-8；`ArgumentList` 自动处理引号与空格 |
| 大模型首启动慢 | 异步进程 + 流式日志，UI 不卡 |
| 进程树残留（占显存） | `taskkill /F /T` + `Kill(entireProcessTree: true)`；关窗先停引擎 |
| 跨线程改控件 | 日志/退出事件统一 `BeginInvoke` 回 UI 线程 |

---

## 12. 已确认项（用户已答）

1. **引擎范围**：✅ 两个：llama_cpp + NInfer；都要启动。
2. **模型格式**：✅ 两种：`.gguf` + `.ninfer`；都要扫（统一根、递归）。
3. **.NET 版本**：✅ 本机 .NET 10（10.0.401）；TFM = `net10.0-windows`。
4. **工程命名**：✅ `LlmLauncher`（`LlmLauncher.csproj`）。
5. **参数规格**：✅ 同名 `.txt`；只读（原文件不改写，只在内存规范化）；引号感知 + 去 exe 名 + 去模型参数 + 路径重写；
   无 → **改用**默认参数（不叠加）。
6. **engines/模型对应**：✅ 要；选引擎后模型按格式过滤（统一 `models/` 递归）。
7. **NInfer `--model-id`**：✅ 默认读 `.ninfer` 内置；仅 `.txt` 显式写才覆盖。
8. **测试**：✅ 零 NuGet —— `Tests/` 零包引用控制台程序，手写断言 + 退出码（不用 xunit / `dotnet test`）。
9. **默认参数来源**：✅ 本机真实 bat（`llamacpp-start.bat`、`build-vision/ninfer_start.bat`），**不是** `start_4090.bat`。

---

## 13. 下一步

按《design-technical.md》§15 的顺序实现阶段 1（核心只读服务 + 零 NuGet 单测）：

1. `LlmLauncher.csproj`（含 `<Compile Remove="Tests/**" />`、`InternalsVisibleTo`、复制 `config.json`）
2. `Data/Engine.cs` · `Model.cs` · `Param.cs`
3. `config.json` + `Core/ConfigService.cs`
4. `Core/EngineService.cs`
5. `Core/ModelService.cs`
6. `Core/ParamService.cs`
7. `Core/LauncherService.cs`
8. `Tests/`（runner + 各测试类）→ 退出码 0
9. `MainForm.cs` + `MainForm.Designer.cs`
10. `Program.cs`
11. 集成验证（真实引擎 + 真实模型）

> AI生成