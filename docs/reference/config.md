# `config.json` 规格

> 读者：要增删引擎、改默认参数、调测速口径的人。
> 覆盖源码：`LlmLauncher/3.功能实现/1.配置与状态/ConfigService.cs`、`LlmLauncher/config.json.example`
> 校对：aaf13d2

## 0. 一句话

**全工程只有一份 `LlmLauncher/config.json`**（**不进 git，不复制到输出目录**）。运行时 `ConfigService` 从 exe 目录
向上逐级找到第一份 `config.json`，以它所在目录为相对路径基准（`AppRoot`）。发布态把 `config.json` 放在 exe 同目录即可。

> **首次克隆必做一步**：`config.json` 含各引擎 exe 的本机绝对路径，随机器而变，所以**不进 git**。
> 进 git 的是模板 [`LlmLauncher/config.json.example`](../../LlmLauncher/config.json.example)，先复制再改：
> ```
> copy LlmLauncher\config.json.example LlmLauncher\config.json
> ```
> 不复制也能启动 —— `ConfigService.Load` 找不到文件时只记 `Warnings` 并按空配置继续（引擎列表为空），**不抛异常**。
>
> ⚠️ **代价（已知）**：本页 §2 的「当前引擎表」是**手工快照**，而防漂检查一按 `git diff -- LlmLauncher/` 筛选，
> **不在 git 的文件永远不进它的视野** —— 改了引擎表而没同步本页，检查一不会报。所以改 `config.json` 时
> 请顺手同步 `config.json.example` 与本页（`config.json.example` 在 git 里，改了它会触发检查一）。

## 1. 全部键

| 键 | 类型 | 含义 |
|---|---|---|
| `引擎目录` | string | 引擎根目录。**本机写绝对路径**（本机为 `C:\Local_Llm\engines`），避免相对路径歧义 |
| `模型目录` | string | 模型根目录，`.gguf` + `.ninfer` **同一根**，递归扫描 |
| `模板目录` | string | chat 模板目录（`--chat-template-file` 的重写目标之一） |
| `引擎` | object | **字典**，键 = 引擎内部名（可任意增删）。每项见 §2 |
| `模型` | object | **字典**，键 = 相对 `模型目录` 的路径（`/` 分隔、含扩展名）。每项见 §3 |
| `测速` | object | 可选，缺省即默认值。见 §4 |

三个目录键都会经 `ConfigService.Resolve` 展开：非空且非绝对路径时按 `AppRoot` 拼接。
引擎的 `exe路径` 同样展开；`模型格式` 经 `Normalize` 归一化（`"gguf"` / `".GGUF"` → `"gguf"`，空串保持空）。

**`null` 节点兜底**（`config.json` 里显式写 `null` 会绕过 C# 默认值）：`引擎` / `模型` 为 null → 换成空字典；
某个引擎项为 `null` → 跳过；`默认参数` 为 `null` → 换成空数组；`环境变量` 为 `null` → 换成空字典；
**`测速` 为 `null` → 换成默认 `BenchmarkConfig`**（漏了它测速窗读 `Rounds` 会 NRE，2026-10-10 修复）。
这些分支都由 `ConfigService.Load` 处理，全部不抛异常。

## 2. `引擎.<名>` 的字段

| 字段 | 含义 |
|---|---|
| `显示名` | UI 下拉里显示的名字 |
| `模型格式` | `gguf` / `ninfer`。选引擎后模型列表只列该格式 |
| `exe名` | 搜索用文件名（如 `llama-server.exe`）。按**文件名**识别引擎，**不依赖目录名** |
| `exe路径` | **显式指定优先**；留空则按 `exe名` 递归搜索 |
| `模型参数` | `-m` = 用 `-m <路径>` 传模型；**空串 = 位置参数** `<路径>` |
| `默认参数` | **token 数组**。仅当模型**没有**同名 `.txt` 时使用（**二选一，不叠加**） |

**`exe路径` 为什么必须显式写**：引擎目录下同名 exe 重名是真实情况 ——
`ninfer-serve.exe` 曾在 `build/apps/` 与 `build-vision/apps/` 下各有一个（字节不同、`--help` 完全一致）。
同名文件无法靠搜索决定用哪个。留空则退化为「递归搜索 + 命中多个时取**字典序第一个**」并在 UI 报警告。

**当前引擎表（5 个，本机实际）**：

| 键 | 显示名 | 格式 | exe名 |
|---|---|---|---|
| `llama_cpp_CUDA` | llama.cpp_CUDA | gguf | `llama-server.exe` |
| `llama_cpp_CPU` | llama.cpp_CPU | gguf | `llama-server.exe` |
| `llama-kvmem_cpp` | llama-kvmem.cpp | gguf | `llama-kvmem-server.exe` |
| `Kvmem_NInfer_SSS` | Kvmem_NInfer_SSS | ninfer | `ninfer-serve-120a.exe` |
| `Kvmem_NInfer` | Kvmem_NInfer | ninfer | `ninfer-kvmem-server.exe` |

CUDA 与 CPU 两个 llama 都叫 `llama-server.exe`，靠各自的 `exe路径` 钉到不同目录区分。

**默认参数来源 = 本机真实 bat**，不是凭感觉写的：
- llama 系（`llama_cpp_CUDA` / `llama_cpp_CPU` / `llama-kvmem_cpp`）：
  `--host 127.0.0.1 --port 24548 -ngl 99 -c 4096 -t 8`；
- NInfer 系（`Kvmem_NInfer_SSS` / `Kvmem_NInfer`）：
  `--host 127.0.0.1 --port 8080 --host-kv-mib 2048 --host-state-slots 2 --max-context 195000
  --kv-capacity auto --kv-dtype nvfp4 --max-concurrency 1`。
  **不含 `--cors`**（2026-10-10 评审后删除：本地单机使用，引擎不需要跨域；开着会让任意网页
  JS 无认证打本机 `/v1/chat/completions` 白耗 GPU）。

> ⚠️ 旧文档里的 NInfer 默认参数还含 `--spec dflash2 --draft-tokens 3 --lm-head-draft --wddm-evictable-budget`
> 四项，**当前 `config.json` 里没有**。以文件为准。

## 3. `模型.<相对路径>.环境变量`

键 = **相对 `模型目录` 的路径**（`/` 分隔、含扩展名），与磁盘文件一一对应 —— 换模型根目录也不串键
（`ConfigService.ModelKey`）。

值是一个对象：`"变量名": "值"`，启动时等效 `set VAR=VAL` 注入引擎进程。由 `EnvDialog`（`EnvBtn`）编辑。

**按模型而非按引擎**：与磁盘模型对应的 `ninfer_start.bat` 本身不 `set CUDA_VISIBLE_DEVICES`
（只有跑本机不存在模型的 `start_4090.bat` 才设），所以环境变量挂在模型维度。当前 5 个模型都配了
`NINFER_*` 系列变量。

**写回语义**（`ConfigService.SaveModelEnv`）：直接在**原始 JSON 树**上只改 `模型` 节点（不是把强类型 `Config`
序列化回去 —— 后者会抹掉未知节点和注释）。env 为空 → 删除该模型的节点；`模型` 变空 → 整个节点删除。
成功后自动 `Reload`。

> ⚠️ **写回会丢 `//` 注释**：`JsonNode` 整树重写必然丢注释。所以写回前先覆盖式备份一份
> `config.json.bak`（**单份**，只保证「上一次的配置」还在）。用户手写的参数说明只能从备份找回。

## 4. `测速` 节点（可选）

```json
"测速": {
  "prompt": "",                // 非空 = 测速窗「自定义」语料勾选项；空 = 不提供
  "maxTokens": 1000,           // 长出（短出 128 固定在场景里）
  "model": "",                 // 空 = 不发该字段（llama-server 不匹配会 404）
  "reasoningEffort": "none",   // 空 = 不发；none 防思考吃掉 max_tokens
  "rounds": 3,                 // 每场景正式轮数（预热 1 轮自动丢弃）
  "timeoutSeconds": 300,
  "historyRuns": 10            // bench-history.csv 只保留最近多少次运行（0 = 不裁）
}
```

`temperature=0` 在代码里固定，不进配置。其余场景选项（语料 / 阶梯 / 并发 / 专项）在测速窗勾选，也不进配置。

**历史裁剪**（`historyRuns`）：`BenchmarkRunner.TrimHistoryFile` 按「同一时间戳 = 同一次运行（一次运行写多行场景）」
取末 N 组，每次落盘后重写整个文件 —— 重写同时归一化老行的时间列、清掉列错位修复留下的空行/残行。
写入侧一次运行只取一次 `DateTime.Now`（原先逐行取，跨秒即被切成两次运行）。

> 当前 `config.json` **没有** `测速` 节点，全部走默认值。

## 5. `UiState`（另一个文件，别混淆）

`ui-state.json` 在 **AppRoot** 下，**不进仓库**。它记的是**界面状态**（上次选的引擎/模型），
不是配置 —— 单独一个文件是因为 `config.json` 是「手写、可带注释、会被 `SaveModelEnv` 整树重写」的配置，
混进去会让保存环境变量时顺带改写用户手写的内容。

字段：`引擎`（引擎名）、`模型`（相对 `模型目录` 的键，同 §3）。
读不到 / 解析失败 → 全空（等于没有记忆）；写失败静默。丢了无害。

## 6. 只读 vs 可写

- 三个目录键、`引擎` 节点：**只读**，本版本不改写。
- `模型.<...>.环境变量`：**唯一可写**的部分，只能经 `EnvDialog` 写，且写前备份。

> AI生成
