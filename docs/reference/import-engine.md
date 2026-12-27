# 新引擎 / 新模型导入指南

> 读者：要往启动器里新加一个引擎或模型的人 / AI。照本页走完**不需要读任何源码**。
> 覆盖源码：`LlmLauncher.Core/Catalog/CatalogService.cs`、`LlmLauncher.Core/Catalog/CatalogSnapshot.cs`、`LlmLauncher.Core/Catalog/EngineService.cs`、`LlmLauncher.Core/Catalog/ModelService.cs`、`LlmLauncher.Core/Data/EngineCapabilities.cs`、`LlmLauncher.Core/Launch/LaunchProbe.cs`、`LlmLauncher.Core/Launch/LauncherService.cs`、`LlmLauncher.Core/Launch/EngineOutputHub.cs`、`LlmLauncher.Core/Bench/BenchmarkService.cs`、`LlmLauncher.Core/Monitor/LiveGenParser.cs`
> 校对：4f19eca

## 0. 一句话

新加引擎 = 在准备页「添加引擎」指定 exe/转发壳、跑 `--help`/空跑探针确认能力，写入**唯一 `config.json`**，
**不改代码、不重新编译**。
唯一有难度的一步是问出「这个引擎怎么收模型、怎么给参数」—— §1 让二进制自己回答，**不要去读它的仓库源码**。

本文只讲导入流程；字段逐个的语义在 [`config.md`](config.md) §2，参数文件规则在 [`params.md`](params.md)。

## 1. 三步探针（先问二进制，再动配置）

```bash
# 1) 多数引擎自带帮助，直接看它要什么
"C:\Local_Llm\engines\<新引擎>\xxx.exe" --help
# 2) 没有帮助就空跑一次，报错信息通常直接点名必填参数
"C:\Local_Llm\engines\<新引擎>\xxx.exe"
# 3) 只有 2) 明确说「没有 serve / 需要前端」时，才去看它的仓库
```

### 1.1 按探针输出对号入座

| 探针里看到 | 形态 | 怎么填 |
|---|---|---|
| 有 `--host`/`--port`，模型是 `-m` / `--model <路径>` | OpenAI 兼容服务 | `exe路径` = 该 exe；`模型参数` = `-m` |
| 有 `--host`/`--port`，模型是裸位置参数 | 同上，位置传参 | `模型参数` = `""`（**空串，不是删掉这个键**） |
| 只吃一个 `--config X.json` | 配置文件驱动 | 把它的运行配置**改名**放进 `模型目录`；`模型参数` = `--config` |
| 没有 `--host`/`--port` | 纯 CLI，无 HTTP 层 | 见 §1.2 与 §2 |
| 启动脚本是 `.py` / `.bat` | 脚本 serve 层 | `exe路径` 指向转发壳，见 §1.2 |

### 1.2 转发壳：脚本型引擎唯一正确的接法

启动器只做一个动作：用 `ProcessStartInfo` 起 `exe路径`，把参数列表追加在后面，
工作目录 = exe 所在目录（参数由 `LaunchPlan` 产出，`UseShellExecute=false`，不起 shell）。
所以脚本型引擎要一个把参数**原样转交**的 `.bat`，放在引擎自己的目录里（**不要**放进本仓库）：

```bat
@echo off
cd /d "%~dp0"
"C:\Local_Llm\engines\<新引擎>\.venv\Scripts\python.exe" "serve\server.py" %*
```

- `%*` 原样转交是全部关键：启动器传的每个参数**已经单独转义**，壳里不要再拼引号、不要重排顺序。
- `cd /d "%~dp0"` 同样关键：脚本要按自己的目录找 `serve\` 与 `.venv\`。
- 实测 `ProcessStartInfo` 直接跑 `.bat` 可用（参数逐个到达、退出码透传）。

## 2. 功能矩阵：你的引擎能拿到哪些功能

这张表说明引擎提供的接口会启用哪些功能。测速页始终可从主窗导航进入；开始基准要求启动计划能解析出 `--host` + `--port`，
并且运行中的服务通过 `GET /v1/models` 就绪探测、支持流式 `POST /v1/chat/completions`：

| 引擎具备 | 依据 | 因此得到 |
|---|---|---|
| 参数里有 `--host` + `--port` | `LaunchProbe.FindHostPort` | 启动前端口占用检查、换空闲端口启动、WebUI 按钮 |
| `POST /v1/chat/completions` 且 `stream` 可流式 | `BenchmarkService.RunOnce` | **执行基准请求**（三级基准、速度曲线、历史 CSV） |
| 响应里有 `usage` / `timings` | 同上 | 测速读数与「来源」标注（没有就是空读数，不是失败） |
| 引擎带 `--metrics` 且 `GET /metrics` 可读 | `PrometheusProbe` | 测速可按场景请求前后差分；只作为对照备注，不覆盖主要读数；详见[测速模块](../modules/bench.md) §6.7 |
| `metrics格式=prometheus` 且启动参数带 `--metrics` | `EngineMetrics` | llama.cpp 监控只补瞬时速度与 KV 填充；其余 schema 不提供的格仍为「—」；详见[监控模块](../modules/monitor.md) §3 |
| stdout 吐下面任一族格式 | `LiveGenParser` + `日志族` 能力 | 监控页解析该族实际提供的速度、prefill 与 draft 字段；不匹配时显式 none，字段差异见[监控模块](../modules/monitor.md) §2 |

监控页认识的四类 stdout 行（由 `日志族` **单选**，未知格式落 none）：

```
n_gen = 128, tg = 42.5 t/s, tg_3s = 40.1 t/s
INFO  throughput | 5.0s | decode 38.6 tok/s (193 tok) | running 1
[strata] thinking: 12 of max 48 tokens, 15.7 tok/s, 3 s
[server] live | s1 tg=85/119522 40.4t/s | total 40t/s
```

> 日志族可解析的字段因引擎而异；例如 Strata 日志不提供 draft 命中率，Basalt 的专家缓存命中也不等同于 draft 接受率。字段口径见[监控模块](../modules/monitor.md) §2。
>
> 即使没有表中这些能力，也能加、启动并看日志；测速页仍可进入，但没有可解析的 HTTP 端点时不能开始测速。
> 有端点但不支持上述 OpenAI 接口时，就绪探测或基准请求会失败。
> **这是可接受的结果，不是失败**，但导入时要提前告知使用者，别让人以为坏了。

## 3. 填 `config.json`（四处）

1. **放模型**：模型必须落在 `模型目录` 下（递归扫描）。不在里面，下拉里就没有它 ——
   `CatalogSnapshot.ModelsFor` 只给当前引擎提供 `{模型格式}` 文件，`模型格式` 就是扩展名本身
   （无点，如 `gguf` / `ninfer`）。
2. **`引擎` 加一项**：基础字段与可选能力字段（日志族 / stream / metrics / WebUI / 额外参数 flags）
   的语义见 [`config.md`](config.md) §2；缺省值保持旧引擎行为。三条导入专属的坑：
   - `模型格式` 是**引擎↔模型的唯一连接键**。新引擎给一个**新**格式名，否则两个引擎会互相扫到对方的模型。
   - 新格式若日志或 metrics 不匹配现有已知族，显式写 `日志族 = none` / `metrics格式 = none`，
     不要让它误用 Llama。
   - `exe名` 按**文件名**识别引擎，不依赖目录名；而引擎目录下同名 exe 是真实情况 ⇒
     **一律显式写 `exe路径`**。写错会失败关闭，不会偷偷选另一份同名 exe；
     留空才递归搜索 + 命中多个时取字典序第一个并产生诊断。
   - 转发脚本（`.bat`/`.cmd`）应填 `引擎版本`；底层组件升级但脚本路径不变时，它是测速历史区分版本的关键。
3. **结构化参数档或 `默认参数` 二选一，不叠加**；旧 `.txt` 只在首启/手动「重新导入 .txt」时导入（[`params.md`](params.md) §0）。
   `--host`/`--port` 必须出现在其中之一，否则丢掉 §2 的前两行能力。
4. **`模型.<相对路径>.环境变量`**：只在引擎需要按模型注入变量时才加（[`config.md`](config.md) §3）。

## 4. 验证（5 步，从便宜到贵）

1. 打开启动器并等「正在扫描…」结束 → 引擎下拉里出现该引擎。**没出现**就点状态行看诊断：
   `未找到 <exe名>`（未写显式路径且搜索无结果）或 `显式 exe路径 不存在/格式无效`。
2. 选引擎 → 模型卡片条出现目标模型。**空的** = 扩展名与 `模型格式` 不匹配、
   模型不在 `模型目录` 下，或文件名被该引擎的 `辅助模型前缀` 排除；诊断会给出其中可确定的原因。
3. 看能力诊断：日志行能否被所选 parser 识别；显式 `流式用量=false` 时测速请求不带
   `stream_options`；`metrics格式=none` 只关闭监控页对 `/metrics` 的轮询，测速仍独立探测 Prometheus `/metrics`，
   可用差分作为备注，与该配置不联动。
4. 看确认框里的命令行：这就是将要执行的完整命令（确认框与实际启动共用 `LaunchPlan`，
   不可能不一致）。对照 §1 的结论检查模型参数的位置与 flag 对不对。
5. 启动 → 日志出到「监听 / 就绪」→ 若是 HTTP 服务，浏览器开 `http://127.0.0.1:<port>{网页对话路径}`；
   再开监控页看实时 tok/s 有没有数（依据 §2）。

> 引擎表与参数档示例不手工维护在文档里，看唯一 `config.json` 导出的只读快照
> `%LOCALAPPDATA%\LlmLauncher\export\engines.md` 与 `param-profiles.md`。

## 5. 通用避坑

- **同名 exe / 转发壳**：不同引擎可能共用同一个 `exe名`（包括 `.bat` 转发壳）——这正是 §3「一律显式写 `exe路径`」的真实原因。
- **不同引擎别共用 `--port`**：同卡双引擎会互相挤出显存。
- **日志族、stream、metrics 是三件事**：日志读得好，不代表任意 OpenAI 服务都接受 `stream_options`。
- **客户端声明的上下文窗口**要与引擎实际 `--max-context` 一致，别往大了声明。

## 6. 收尾

- 仓库根与引擎 / 模型路径**全 ASCII**（中文路径会让部分引擎读不到模型文件，见 [`AGENTS.md`](../../AGENTS.md)）。
- 只改了唯一 `config.json`（不过 `config.json.example` 内置默认模板）：它不进 git，**没有代码 / 模板 / 文档改动就不需要 commit**；
  动了代码、内置模板或规则文档，才按 [`AGENTS.md`](../../AGENTS.md) 硬性规定 1 提交，并跑 `scripts/verify.ps1` 校对模板与导出快照。
- 交付前跑 `dotnet build LlmLauncher.slnx`（纯配置改动也跑一次，确认没顺手改坏代码）。

> AI生成
