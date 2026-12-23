# `config.json` 规格

> 读者：要增删引擎、改默认参数、调测速口径或理解日志配置来源的人。
> 覆盖源码：`LlmLauncher.Core/Config/ConfigService.cs`、`LlmLauncher.Core/Config/RuntimeOverrideStore.cs`、`LlmLauncher.Core/Config/UiState.cs`、`LlmLauncher.Core/Logging/LoggingConfig.cs`、`LlmLauncher.Core/Data/EngineCapabilities.cs`、`LlmLauncher.App/config.json.example`
> 校对：ff66473（常用组合与客户端连接复校）

## 0. 一句话

**全工程只有一份手写 `LlmLauncher.App/config.json`**（**不进 git，不复制到输出目录，程序只读**）。运行时
`ConfigService` 从 exe 目录向上逐级找到第一份 `config.json`，以它所在目录为相对路径基准（`AppRoot`）。
发布态把 `config.json` 放在 exe 同目录即可；程序自己的模型环境变量、目录与日志设置写到
`AppRoot/runtime-overrides.json`，不再改写 `config.json`。日志三类开关默认全关，其结构、优先级、
落盘与保留细则以 [`../modules/logging.md`](../modules/logging.md) 为单一事实源。

> **首次克隆必做一步**：`config.json` 含各引擎 exe 的本机绝对路径，随机器而变，所以**不进 git**。
> 进 git 的是模板 [`LlmLauncher.App/config.json.example`](../../LlmLauncher.App/config.json.example)，先复制再改：
> ```
> copy LlmLauncher.App\config.json.example LlmLauncher.App\config.json
> ```
> 不复制也能启动 —— `ConfigService.LoadSnapshot` 找不到文件时返回配置诊断并按空配置继续（引擎列表为空），**不抛异常**。
>
> **从旧 WinForms 工程迁移（AV-09c，一次性）**：旧 AppRoot `LlmLauncher/` 已删除。从旧版本升级时，把
> `config.json`、`ui-state.json`、`runtime-overrides.json*`、`bench-history.csv`、`logs/` 从旧目录复制到
> `LlmLauncher.App/`（均不进 git）；发布态则放到 exe 同目录。
>
> ⚠️ **代价（已知）**：本页 §2 的「当前引擎表」是**手工快照**，而防漂检查一按 `git diff -- LlmLauncher.App/` 筛选，
> **不在 git 的文件永远不进它的视野** —— 改了引擎表而没同步本页，检查一不会报。所以改 `config.json` 时
> 请顺手同步 `config.json.example` 与本页（`config.json.example` 在 git 里，改了它会触发检查一）。

## 1. 全部键

| 键 | 类型 | 含义 |
|---|---|---|
| `引擎目录` | string | 引擎根目录。**本机写绝对路径**（本机为 `C:\Local_Llm\engines`），避免相对路径歧义 |
| `模型目录` | string | 模型根目录，`.gguf` + `.ninfer` + `.strata` + `.cyber` **同一根**，递归扫描 |
| `模板目录` | string | chat 模板目录（`--chat-template-file` 的重写目标之一） |
| `引擎` | object | **字典**，键 = 引擎内部名（可任意增删）。每项见 §2 |
| `模型` | object | **旧版只读兼容入口**。字典，键 = 相对 `模型目录` 的路径（`/` 分隔、含扩展名）。新值写 `runtime-overrides.json`，见 §3 |
| `测速` | object | 可选，缺省即默认值。见 §4 |
| `日志` | object | 可选，引擎 / 软件 / 崩溃三组独立开关，默认全关。`runtime-overrides.json` 同名节点整组优先；完整键、默认值与范围见 [`../modules/logging.md`](../modules/logging.md) |

三个目录键都会经 `ConfigService.Resolve` 展开：非空且非绝对路径时按 `AppRoot` 拼接。
引擎的 `exe路径` 同样展开；`模型格式` 经 `Normalize` 归一化（`"gguf"` / `".GGUF"` → `"gguf"`，空串保持空）。

**`null` 节点兜底**（`config.json` 里显式写 `null` 会绕过 C# 默认值）：`引擎` / `模型` 为 null → 换成空字典；
某个引擎项为 `null` → 跳过；`默认参数` 为 `null` → 换成空数组；`环境变量` 为 `null` → 换成空字典；
**`测速` 为 `null` → 换成默认 `BenchmarkConfig`**（漏了它测速页读 `Rounds` 会 NRE）；
`日志` 为 `null` 或损坏 → 日志单独回落默认（三类全关），不影响其余配置。
这些分支都由 `ConfigService.Load` 处理，全部不抛异常。

## 2. `引擎.<名>` 的字段

| 字段 | 含义 |
|---|---|
| `显示名` | UI 下拉里显示的名字 |
| `模型格式` | `gguf` / `ninfer` / `strata` / `cyber` / `basalt`。选引擎后模型列表只列该格式 |
| `exe名` | 搜索用文件名（如 `llama-server.exe`）。按**文件名**识别引擎，**不依赖目录名** |
| `exe路径` | **显式指定优先**；留空才按 `exe名` 递归搜索。写了但不存在/格式非法 = 失败关闭，不回退 |
| `模型参数` | `-m` = 用 `-m <路径>` 传模型；**空串 = 位置参数** `<路径>` |
| `模型参数模式` | 可选 `auto` / `flag` / `positional` / `config`。缺省 auto；自定义配置类 flag 显式写 config |
| `默认参数` | **token 数组**。仅当模型**没有**同名 `.txt` 时使用（**二选一，不叠加**） |
| `辅助模型前缀` | **可选**。模型枚举排除以此前缀开头的文件（gguf 填 `mmproj-`：视觉投影不是可启动模型）。缺省 = 不排除 |
| `日志族` | **可选**。`none` / `llama` / `ninfer` / `strata` / `basalt`，只选择实时日志解析器；未知显式值落 none |
| `流式用量` | **可选 bool**。控制测速是否发送 `stream_options.include_usage`；缺省按日志族兼容旧行为 |
| `metrics格式` | **可选**。`auto` / `none` / `strata` / `basalt` / `prometheus`；none 不启动 `/metrics` 轮询。`prometheus` 是 llama.cpp 家族的文本端点（引擎需带 `--metrics`，auto 不会自动猜） |
| `网页对话` | **可选 bool**，缺省 true |
| `网页对话路径` | **可选**，缺省 `/` |
| `引擎版本` | **可选**。包装脚本/同一路径安装升级时，用它显式标识底层版本；进入启动指纹 |
| `额外模型参数` | **可选 token 数组**。额外声明指向模型的 flag，参数规范化时连值剔除 |
| `路径参数` | **可选 token 数组**。额外声明值必须保留的路径 flag，兼容 inline `--flag=value` |

> 能力字段全部可选，缺省映射保持老配置行为：模型格式/参数 flag、日志族、stream、metrics、WebUI
> 分别派生，不再靠一个 `IsLlamaFamily` 混判。完整默认表见 [`../modules/discovery.md`](../modules/discovery.md) §2。

**`exe路径` 为什么必须显式写**：引擎目录下同名 exe 重名是真实情况 ——
`ninfer-serve.exe` 在不同构建子目录下各有一份（字节不同、`--help` 完全一致）。
同名文件无法靠搜索决定用哪个。留空才退化为「递归搜索 + 命中多个时取**字典序第一个**」并报诊断。
若显式路径写错，该引擎直接从列表移除并说明原因，不会启动另一份同名程序。
`run-strata.bat` / `run-basalt.bat` 这类转发壳如果底层组件升级但壳路径不变，应同步更新 `引擎版本`，
否则启动指纹只能看到壳文件元信息。

**当前引擎表（模板示例 8 条；本机实际 3 条）**：

| 键 | 显示名 | 格式 | exe名 |
|---|---|---|---|
| `llama_cpp_CUDA` | llama.cpp_CUDA | gguf | `llama-server.exe` |
| `llama_cpp_CPU` | llama.cpp_CPU | gguf | `llama-server.exe` |
| `llama-kvmem_cpp` | llama-kvmem.cpp | gguf | `llama-kvmem-server.exe` |
| `Kvmem_NInfer_SSS` | Kvmem_NInfer_SSS | ninfer | `ninfer-serve-120a.exe` |
| `Kvmem_NInfer` | Kvmem_NInfer | ninfer | `ninfer-kvmem-server.exe` |
| `strata` | Strata | strata | `run-strata.bat` |
| `cyber-strata` | Cyber-Strata (beta v3) | cyber | `run-strata.bat` |
| `basalt-main` | Basalt v0.11.0 | basalt | `run-basalt.bat` |

CUDA 与 CPU 两个 llama 都叫 `llama-server.exe`，靠各自的 `exe路径` 钉到不同目录区分。

**一个 basalt 条目驱动全部 `.basalt` 模型**：引擎默认参数只放所有 basalt 模型都接受的通用最小集
（host / port / api-key / gpu / kv / max-context / max-running / vision / spec / expert-cache / 显存与 RAM 预留 / 缓存池），
模型专属旗（`--prefill` / `--resident-experts` / `--adapt-*` / `--ple-io` / `--drafter` / `--control-vector-*` / 采样值）
一律写进**模型同名 `.txt` / `.档名.txt`**。原因是引擎按模型校验旗：Gemma 4 会拒收其中大半（`unknown argument`）。
代价是每个新模型都必须建一份同名 `.txt`，否则落回最小集、丢掉 drafter 与采样。

**`strata` 为什么和别的引擎不一样**（模板里的本机位置 `C:\Local_Llm\Strata`，随机器而变）：

- 引擎本体是 python 前端 `serve\server.py`（对外的 OpenAI 兼容 HTTP 层），C++ 引擎 `engine\strata.exe`
  由它自己 `popen` 拉起。启动器要跑的是**前者**，而它的参数顺序必须是 `python serve\server.py <args>`
  —— 脚本路径得在最前，`模型参数` 塞不进这个位置。
- 所以 `exe路径` 指向引擎目录里现成的转发壳 `run-strata.bat`（`cd /d "%~dp0"` +
  `.venv\Scripts\python.exe serve\server.py %*`）。实测 `ProcessStartInfo` 直接跑 `.bat` 可用：
  `ArgumentList` 的参数逐个到达、退出码透传、`WorkingDirectory`（= exe 所在目录）生效，无需改 C#。
- **「模型」= strata 自己的运行配置 JSON**（含 `exe`/`args`/`cwd`/`tokenizer`/`model_name`/`vision` 等）。
  复制到 `模型目录` 下并把扩展名改成 `.strata`，才能被
  `*.{模型格式}` 扫到；`server.py` 只按 JSON 解析，换名无碍。故 `模型参数` = `--config`。
- `默认参数` 只留 `--engine strata --host 127.0.0.1 --port 8080`。**`--port` 必须由启动器传**：
  `server.py` 的 `--port` 是 CLI 参数，**没有从 config 读 `port` 的分支**（`cfg["port"]` 只给网页用）。
  `--host` 同理（`a.host = a.host or cfg.get("host")`，CLI 优先）。这两个值也是测速页能工作的前提
  —— `LaunchProbe.FindHostPort` 只认参数里的 `--host`/`--port`，缺一个就整窗不可测速。
- `日志族 = strata`（模板已显式声明）⇒ 只启用 Strata 日志解析；
  `流式用量` 缺省 true，所以测速页仍可发 `stream_options.include_usage`。
  它读响应里的 `usage` 与 `timings`（两者都发，字段名与 llama.cpp 相同）
  → 测速可用，读数来源显示「响应 timings」。
- **实时 tok/s 可用**（`LiveGenParser` 已加 Strata 规则）：`server.py` 把引擎子进程的 stdout 吞掉路由给
  请求槽、stderr 写进 cfg 的 `log` 文件，所以引擎自己的 `n_gen = ..., tg_3s = ...` 行到不了启动器 ——
  但 **`server.py` 自己的 stdout 会实时打进度行**（约 1s 一条）：
  `[strata] thinking: 12 of max 48 tokens, 15.7 tok/s, 3 s` / `[strata] answering: ...`，
  这些**是**启动器日志里能看到的，`LiveGenParser` 已按此格式加正则 → 监控页实时 tok/s 正常显示。
  prefill 取请求末行 `[strata] request ... prefill X tok/s`（需 `STRATA_REQUEST_LINES=1`），标「上一请求」。
  **Strata 的 draft 命中率恒为 `—`**：该数只在 HTTP 响应 `timings.draft_n/draft_n_accepted` 里，
  控制台行不含 → 引擎不吐，不是解析失败。
- ⚠️ **`STRATA_REQUEST_LINES=1` 不是实时 tok/s 的前提**：
  该环境变量只多打一条**每请求一行**的汇总
  （`[strata] request prompt ... prefill X tok/s decode Y tok/s`），实时进度行**本来就有**。
  它的唯一用途是给面板提供 prefill 读数（否则 prefill 瓷砖为空）。
- **只有 swift 那份配置可跑**：`coder-iq1_m` 的 `--native` 指向 `Strata-data\models\coder-IQ1_M\`，
  该目录本机不存在。

**`cyber-strata` 与 `strata` 同形但**不是**同一个引擎**（`C:\Local_Llm\engines\cyber-on-strata-beta-v3-20261010`）：

- 分发包只带 C++ 引擎（`engine\strata.exe` + 打包好的 `cublas64_13.dll` 等 CUDA 13 DLL）与模型资产
  （`pack\iq-native` / `profile\` / `models\...MTP-UD-Q4_K_XL.gguf`），**不含 python 前端**；
  前端取自包内源码检出 `_src\cyber-on-strata-main\serve\server.py`，`run-strata.bat` 负责转发
  （`cd /d "%~dp0_src\cyber-on-strata-main"` + 复用 Strata-main 的 `.venv`，两者 `requirements.txt` 钉同一批版本）。
- **不能挂到 `strata` 引擎下**：上游那份 serve 层在 `--native` 下硬拒 `--no-ple`，而这台模型
  （`qwen35moe`，无 PLE n-gram 表）必须 `--no-ple`，否则引擎索要 `--ple-gguf` 并**静默改变所有下游数字**。
  故单列一条引擎 + 单列 `模型格式 = cyber`，避免两个引擎互相扫到对方的运行配置。
- 「模型」同样是运行配置 JSON，扩展名 `.cyber`、放 `模型目录` 下（本机 `C:\Local_Llm\models\cyber\`），
  `模型参数` = `--config`。`默认参数` = `--engine strata --host 127.0.0.1 --port 8091`
  （**与 `strata` 分开端口**，两个引擎同一时刻只能跑一个 —— 同卡双引擎会把 18.32 GiB 专家缓存挤出显存）。
- **运行配置里的 `args` 有两条是硬性的**：`--no-ple`（见上）与 `--kv-resident 0`
  （非 0 时引擎只把常驻的 N 格交给注意力、其余 cell 被 mask ⇒ **丢上下文**）。
  **不开 `--mtp` 草稿器**：该模型的 MTP 块与 MTP 运行时目录的几何不兼容，serve 模式下第一次请求
  prompt 阶段就 `exit(1)`；`--spec 2 --suffix-draft 0 --mtp-max-t 1` 保留 verify 窗口、不带草稿。
  `--vram-reserve-mib` 是**唯一必须按卡改**的参数（本机 16 GB 取 500，与 `本机调优结论-20261013.md` 一致）。
- `模型格式 = cyber` + `日志族 = strata` ⇒ 测速/监控走与 `strata` 同一条路
  （`server.py` 同一份代码，`[strata] ` 前缀的进度行与响应 `timings` 都在）。
- ⚠️ **客户端的上下文窗口必须等于运行配置里的 `--max-context`**（本机 16384）。声明得比引擎大，
  客户端会按更大的窗口算 `max_tokens` 把上下文撑爆。

**默认参数来源 = 本机真实 bat**，不是凭感觉写的：
- llama.cpp 官方版（`llama_cpp_CUDA` / `llama_cpp_CPU`）：
  `--host 127.0.0.1 --port 8093|8094 --metrics -np 1 -c 16384`（CUDA 那条再加 `-ngl 99 -fa on`）。三条取舍：
  `-np 1` —— 不写时 b12359 自动开 **4 个 slot**（日志 `n_slots = 4`），单机单人用不到，多出来的 slot 白占 KV；
  `-c 16384` —— 不写（0）取模型训练上下文，长上下文模型会一次性吃满显存，本地聊天 16K 够用；
  **不写 `-t`** —— llama.cpp 默认取**物理核**（本机 6C/12T 实测 `n_threads = 6`），手写 8 会超线程争用。
  开 `--metrics` 后监控窗能读 `/metrics`；`-fa on` 只给 CUDA 版（本机实测 189→204 tok/s）；
- llama-kvmem 版（`llama-kvmem_cpp`）：`--host 127.0.0.1 --port 24548 -ngl 99 -c 4096 -t 8`；
- NInfer 系（`Kvmem_NInfer_SSS` / `Kvmem_NInfer`）：
  `--host 127.0.0.1 --port 8080 --host-kv-mib 2048 --host-state-slots 2 --max-context 195000
  --kv-capacity auto --kv-dtype nvfp4 --max-concurrency 1`。
  **不含 `--cors`**（本地单机使用，引擎不需要跨域；开着会让任意网页
  JS 无认证打本机 `/v1/chat/completions` 白耗 GPU）。
- Strata（`strata`）：`--engine strata --host 127.0.0.1 --port 8080`。引擎参数（模型/上下文/KV 等）
  全在「模型」那份 JSON 的 `args` 数组里，不进 `默认参数`。
- Cyber-Strata（`cyber-strata`）：同形，端口改 8091（`--engine strata --host 127.0.0.1 --port 8091`）。

> ⚠️ 某些历史文档里的 NInfer 默认参数含 `--spec dflash2 --draft-tokens 3 --lm-head-draft --wddm-evictable-budget`
> 四项，**当前 `config.json` 里没有**。以文件为准。

## 3. 运行覆盖（模型环境变量、目录、日志）

本节的「模型」「目录」都是 `runtime-overrides.json` 的独立根节点；「日志」节点概览见 §3.4。

键 = **相对 `模型目录` 的路径**（`/` 分隔、含扩展名），与磁盘文件一一对应 —— 换模型根目录也不串键
（`ConfigService.ModelKey`）。值是一个对象：`"变量名": "值"`，启动时等效 `set VAR=VAL` 注入引擎进程。
由 `EnvDialog`（`EnvBtn`）编辑。

**按模型而非按引擎**：与磁盘模型对应的 `ninfer_start.bat` 本身不 `set CUDA_VISIBLE_DEVICES`
（只有跑本机不存在模型的 `start_4090.bat` 才设），所以环境变量挂在模型维度。

### 3.1 文件职责与优先级

- `config.json` 的 `模型.<相对路径>.环境变量`：**旧版只读兼容入口**。程序继续读取，但保存时永不修改它，
  也不会自动删除用户手写内容。
- `AppRoot/runtime-overrides.json`：程序可写。根下可同时有「模型」「目录」「日志」三个节点，保存任一类都会保留其他节点。
  只含模型覆盖时的结构如下：

```json
{
  "模型": {
    "Qwen3.8-27B/kvmem_ninfer/example.ninfer": {
      "环境变量": {
        "CUDA_VISIBLE_DEVICES": "0"
      }
    }
  }
}
```

读取时按模型键判断：`runtime-overrides.json` 中存在该键就**整组优先**，否则回退到旧 `config.json`
的「模型」节点。覆盖文件中写 `"环境变量": {}` 也是有效覆盖，用来屏蔽旧配置中的非空环境变量。

旧配置按模型惰性迁移：用户第一次编辑并保存某模型时，编辑器已加载的整组旧值会写进运行覆盖文件；
其他未编辑模型继续从旧节点读取。首次成功保存通过 `ModelEnvSaveResult.MigrationNotice`
返回迁移说明，但不会删除旧节点。

### 3.2 原子写与并发边界

`ConfigService.SaveModelEnv`、目录设置与 `SaveLoggingSettings` 共用同一运行覆盖写入口，均只写
`runtime-overrides.json`：

1. 进程内锁保证同一实例的读-改-写不交错；`runtime-overrides.json.lock` 文件锁串行化跨进程写入。
2. 每次保存都在同目录新建唯一临时文件，完整写入并刷到磁盘。
3. 已有目标文件时用原子替换生成 `runtime-overrides.json.bak`（单份，保存上一版）；首次创建没有旧文件，
   因此也不会凭空生成备份。
4. `config.json` 的字节内容不变。保存失败时原运行覆盖文件保持不变：模型环境变量返回
   `ModelEnvSaveResult.Success = false`，日志设置返回 `false` 与错误文本。

读取/解析/写入失败都通过相应结构化诊断返回，不抛到 UI：模型环境变量使用
`ModelEnvReadResult` / `ModelEnvSaveResult`，日志设置使用布尔结果与错误文本。
已有运行覆盖文件若无法解析，读取阶段退化为旧配置兼容入口；此后的保存会失败而不是覆盖可能是人工修复中的文件。
刷新时运行覆盖与配置一起形成候选快照；若扫描期间用户又保存了新值，候选版本会被拒绝，内存保留最新保存。

### 3.3 `目录` 运行覆盖（引擎 / 模型目录）

除模型环境变量外，运行覆盖文件还可以带一个「目录」节点，由左侧导航栏「设置 → 目录设置…」写入；
`config.json` 的三个目录键仍然只读：

```json
{
  "目录": {
    "引擎目录": "D:/Local_Llm/engines",
    "模型目录": "D:/Local_Llm/models"
  }
}
```

- **只写改动过的键**：没出现的键沿用 `config.json`；点「恢复配置值」删掉整个「目录」节点，全部回到配置值。
- 读取时逐个替换 `引擎目录` / `模型目录`；目标为空或目录不存在则**回落** `config.json` 的值，
  并留一条诊断（「运行覆盖里的「X」不存在（已回落 config.json）」）。
- 对话框只校验**改动过的**项：引擎 / 模型目录必须非空且存在；`config.json` 里本来就缺失的路径不会拦住其他改动。
  `模板目录` 只在 `config.json` 里作为参数路径重写的第二候选根（见 [`params.md`](params.md) §4），不提供覆盖。
- 原子写与 `.bak` 规则同 §3.2；应用后立即重新扫描，三页一起换目录。
- 换 `模型目录` 会让 `ui-state.json` 的模型键与运行覆盖里的环境变量键（都相对模型目录）失配：旧记录视为失效，
  不会串到新目录里的同名模型上。改目录前服务必须在停止状态。

### 3.4 `日志` 运行覆盖

「设置 → 日志设置…」把「文件夹」与引擎 / 软件 / 崩溃三组设置整组写入 `runtime-overrides.json`
的「日志」节点；「文件夹」是三类共用的日志根目录，留空为 `AppRoot/logs`，相对路径按 AppRoot
解析，绝对路径原样使用。有效节点整组优先于 `config.json`，缺失或解析失败时回落到配置默认。
保存流程同样原子替换并保留单份 `.bak`，不会改写 `config.json`。字段、默认值、校验范围、
运行中切换、目录与保留策略统一见 [`../modules/logging.md`](../modules/logging.md)，本页不重复维护。

> `runtime-overrides.json` 及其 `.bak`、`.lock` 都是运行时旁生文件，不进仓库。
> 旧版本留下的 `config.json.bak*` 不再由当前保存流程创建，可自行归档或删除。

## 4. `测速` 节点（可选）

```json
"测速": {
  "prompt": "",                // 非空 = 测速页「自定义」语料勾选项；空 = 不提供
  "maxTokens": 1000,           // 长出（短出 128 固定在场景里）
  "model": "",                 // 空 = 不发该字段（llama-server 不匹配会 404）
  "reasoningEffort": "none",   // 空 = 不发；none 防思考吃掉 max_tokens
  "rounds": 3,                 // 每场景正式轮数（预热 1 轮自动丢弃）
  "timeoutSeconds": 300,
  "historyRuns": 10            // bench-history.csv 只保留最近多少次运行（0 = 不裁）
}
```

`temperature=0` 在代码里固定，不进配置。其余场景选项（语料 / 阶梯 / 并发 / 专项）在测速页勾选，也不进配置。

**历史裁剪**（`historyRuns`）：`BenchmarkRunner.TrimHistoryFile` 按「同一时间戳 = 同一次运行（一次运行写多行场景）」
取末 N 组，每次落盘后重写整个文件 —— 重写同时归一化老行的时间列、清掉列错位残留的空行/残行。
写入侧一次运行**只取一次** `DateTime.Now`（逐行取会跨秒被切成两次运行）。

> 当前 `config.json` **没有** `测速` 节点，全部走默认值。

## 5. `UiState`（另一个文件，别混淆）

`ui-state.json` 在 **AppRoot** 下，**不进仓库**。它记的是**界面状态**（上次选的引擎/模型），
不是配置。`config.json`、`runtime-overrides.json`、`ui-state.json` 各管一类数据：`config.json` 只读，
后两者可写；运行覆盖内再分模型环境变量、目录与日志节点。

字段：`引擎`（引擎名）、`模型`（相对 `模型目录` 的键，同 §3）、
`常用组合`（每条含名称、备注、引擎名、模型相对键和参数档标签；空档标签表示默认档，
只保存选择引用，不复制参数或环境变量；界面行为见 [`../ui/main-form.md`](../ui/main-form.md) §9）、
`主窗` / `监控页`（`{x,y,w,h}`，两窗上次的位置与大小）、`监控页置顶`（bool）、
`动效级别`（`Full` / `Reduced` / `Off`，Arc 全局动效，非法值回落 `Full`）、
`电费`（`{单价, 币种}`：单价 = 每千瓦时金额，`0` = 不算钱、监控页不显示金额；币种 3 字母，空 = 跟随系统区域）。
`上次电量`（`{显卡Wh, CPUWh, 覆盖秒, 断档, 时间}`：最近一次停止/退出监控时的读数；重启后监控页仍显示「上次计量」，新会话开始即清零）。
几何字段由各窗在 `Closed` 写；还原前先判断矩形是否还与某块屏幕相交，改过分辨率/拔了副屏就回居中。
读不到 / 解析失败 → 全空（等于没有记忆）；写失败静默。丢了无害。

## 6. 只读 vs 可写

- `config.json` 全文件：**只读**，程序不改写。
- `runtime-overrides.json`：唯一由 `EnvDialog`、「目录设置」与「日志设置…」保存的运行覆盖文件
  （模型环境变量 + 引擎 / 模型目录 + 日志设置），原子写并保留单份 `.bak`。
- `ui-state.json`：界面状态，读失败等于无记忆，写失败静默。

> AI生成
