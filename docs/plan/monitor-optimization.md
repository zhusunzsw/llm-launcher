> 读者：要改性能监控页（主窗监控页 / 独立监控壳）的人。
> 覆盖源码：（无对应源码；方案文档）
> 校对：754be97

# 计划：性能监控页优化（MO-00..07）

## 0. 一句话

对标 Strata v0.2.27 的监控页后，只有三件事值得先做：**把已经算好却没画的「上下文占用」上线**、
**加一张「最近请求」表**（Strata 的 `/metrics` 直接给 `requests[]`，不必解析日志）、
**收口每秒刷新里的白做**。风扇 / 频率 / 显存结温实测零成本，可顺手加；
环形图、概览/详细切换、截图式「保存快照」一律不做。

现状不是「差一代」：三路数据源、每格写原因、峰值/清零/电费与断档都是本项目更强的地方，
真正的缺口只有两个（D1、D2），其余是把已有数据摆到该在的位置。

## 1. 对标结论（2026-12-05）

事实来源：用户提供的 Strata 监控页截图；`C:\Local_Llm\engines\Strata\control\serve\server.py:metrics`；
`C:\Local_Llm\engines\Strata\host\dist\assets\Monitor-*.js`（打包压缩，只取数据源与文案）。

| 维度 | Strata | 本项目 | 判断 |
|---|---|---|---|
| 数据源 | `/metrics` 1s 轮询 → SSE 推送；硬件另每 10s 一次，25s 后降到 30s | 三路并发：LHM 1s、`/metrics` 1s、控制台行即时；有视图 1s / 无视图 3s / 无视图无会话整段跳过 | 本项目更强（nvtop 口径：设备采样 ≥1s 才有意义） |
| 无值呈现 | 一律「—」，连单位一起隐藏 | 「—」+ **每格自己那行写原因**（无端点 / 服务未运行 / 需管理员） | 本项目更强 |
| 峰值 / 清零 / 电费 / 断档 | 无清零；只有累计能耗与费用 | 有峰值、清峰值、复位；Wh + 金额 + tooltip 里的覆盖范围与断档 | 本项目更强 |
| 上下文占用 | 270° 环 + `17k / 256K` | **算了但没画**（`T_CTX` 有值有历史，XAML 无 `Tiles[13]`） | 缺，且是白捡 |
| 请求级历史 | 12 行表：时间 / 状态 / 提示词 / 已复用 / 输出 / 词元每秒 / 显存命中率 / 时长 | 无表格、无持久历史 | 真缺 |
| 首字延迟 | 无此列 | 有 `LiveGenParser.PrefillMs`，只在 note 里 | 有数据没摆出来 |
| 风扇 / GPU 频率 / SSD 温度 | 有 | 无 | 数据已在同一个 `Computer` 里，实测零成本 |
| 密度切换 | 概览 / 详细两档 | 一套布局；主窗嵌入与独立壳共用 | 不做（收益低于维护成本） |

Strata 不照抄的几处：`76.5 % +7.9 % PCIe` 把命中率与 PCIe 占比并排成「变化量」样式（不是变化量）；
`k` / `K` 混排；表格时间按 1s 反推而非真实采样时刻；「保存快照」实际是一次截图；
无 TTFT 分位、无排序、无下钻。

## 2. 差距（只列真的缺）

- **D1 上下文占用算了不画**：`T_CTX` 已算好 `17.0K / 256K`、百分比与 60 点历史，XAML 无对应格。
  运行页页头那个「上下文」是**声明窗口**（`MainViewModel.cs:ContextTextFromArgs` 读 `-c` 参数），
  与「当前占用了多少」是两回事，不构成重复 —— 页脚注释「已由页头承接」指的是前者。
- **D2 无请求级历史**：面板只能看「此刻」，答不了「刚才那三次请求各自多快、复用了多少」。
  Strata 的 `/metrics` 已经把最近 12 条请求连同 `reused` / `decode_tok_s` / `prompt_ms` 一起吐出来。
- **D3 刷新路径白做**：`MonitorViewModel` 构造与 `AttachView` 各刷一次首帧；
  每帧对 15 格无条件写值（值没变也派发通知）；每条曲线每帧拷一份新数组给 `MetricBar`。
- **D4 面板上没有风扇 / 频率 / 显存结温**：数据在现有 `Computer` 的 GPU 组里，只是没读。
- **D5 首字延迟与复用不显性**：有值但藏在 note 的后半句，跟 Strata 的表列对不上。

## 3. 方案（MO-01..07）

### MO-01 上下文占用上线（P0，小，**已实施 2026-12-05**）

- 现状：`T_CTX` 已产出 `17.0K / 256K`、百分比与柱值，历史也在写；XAML 里没有这一格。
- 改法：紧凑带补一格（主窗与壳同源，壳没有页头也不缺项），值 `N K / M K`，note 百分比 +
  `/metrics` 不可用时的原因。**不新造环形控件** —— `MetricBar` 的条 + 折线不输 270° 环。
- 判据：Strata 运行中显示 `17.0K / 256K` 与百分比；只给 KV 计数器时降级 `KV N tok`；引擎没起「—」+ 原因。

> 2026-12-05 拍板：**MO-02 的表只出现在主窗监控页，独立壳不显示**（页矮，一屏看硬件即可）。

### MO-02 最近请求表（P0，中，**已实施 2026-12-05**）

- 数据来源（已核实）：Strata `/metrics` 返回 `requests`（最近 12 条，`requests_kept` 为总保留数），
  每条含 `time`、`duration_s`、`finish`、`prompt_tokens`、`reused`、`output_tokens`、
  `prompt_ms`、`decode_ms`、`decode_tok_s`、`hit_rate`、`drafts_offered/accepted`。
  **不必解析控制台行**，也不必新开端口。
- 改法：`EngineMetrics` 的 JSON 解析路径多收一个 `Requests` 列表（Prometheus 路径留空）；
  面板加 12 行环形表，列：时间 / 状态 / 提示词 / 复用 / 输出 / 词元每秒 / 首字 / 时长。
  无 `requests` 的引擎（llama.cpp 系只有计数器）整表显「该引擎不提供请求记录」，不逐格「—」。
- 判据：Strata 跑一次对话后表里出现一行且八列同源；`reused` 与 `/metrics` 数字一致；换别的引擎后整表换成原因行。
- 边界：只读、只在有视图时更新；不排序、不翻页、不做下钻（12 行足够回答「刚才那几次」）。

### MO-03 刷新路径收口（P0，小）

四处都只是删与合并，不改结构：

1. 首帧只刷一次（构造或 `AttachView` 二选一，去掉另一处）。
2. `SetValue` / `SetNote` / `SetBar` 先比较再写，值相同不派发通知（每秒 15 格 × 数个属性）。
3. 曲线数组复用同一块缓冲，只在长度真的变化时重分配。
4. 有会话但无视图时只做电量积分，不写 15 格 UI。
5. `Dispose` 里的采样线程 `Join` 不放 UI 线程（关窗不再可能卡 3 秒）。

判据：同一会话开面板 60s，UI 线程每秒工作量为「渲染」而非「格式化 + 分配」；
关窗即时；电量积分口径与现在一致（口径是硬约束，别改小）。

### MO-04 风扇 / GPU 频率 / 显存结温（P1，小，零新依赖）

实测（本机 RTX 5060 Ti，非管理员，独立探针进程读 0.9.6）：

| 读数 | LHM 位置 | 结果 |
|---|---|---|
| GPU 风扇 | GPU 组 `SensorType.Fan` / `Control` | 有 `GPU Fan 1/2`，控制值 0 % |
| GPU 频率 | GPU 组 `SensorType.Clock` | `GPU Core` 2805 MHz、`GPU Memory` 14201 MHz |
| 显存结温 | GPU 组 `SensorType.Temperature` | `GPU Memory Junction` 42 ℃ |
| SSD 温度 | Storage 组 `Temperature` | 非管理员**无盘实体**；管理员下才有 |
| CPU 频率 | CPU 组 `Clock` | 本机为 0 / 空，**不显示** |
| 主板风扇 | Motherboard 组 | 缺 `System.Management` 时 `Computer.Open()` 直接抛 `FileNotFoundException` —— **不做** |

- 改法：全挂在现有那个 `Computer` 上（`SystemSampler`），不新开、不 `Close()`；
  `Snapshot` 加三个 `double?`；紧凑带加两格（风扇 %、GPU 频率），显存结温并入显存格的 note。
- **Fan 的 0 是真值**（风扇停转），不能套 CPU 温度那条 `>0` 守卫；读不到仍是 `null`。
- 判据：非管理员下风扇与频率有数、SSD 温度显「—（需管理员）」；管理员两种都正确；
  开监视期间点「启动服务」后整排不变成「—」（坑 6 的回归点）。

### MO-05 阈值着色与越限提示（P1，小）

- 改法：温度 ≥85 ℃、显存 ≥90 %、上下文 ≥85 % 用现有 `ValueBrush` 变红，页脚给一行「为什么红」。
- 判据：人为压低阈值跑一次，三格变红且页脚说明与格子一致；复位后颜色回退。
- 来源：Grafana 默认阈值 80 起红，这里取 85/90 是为了避免自家机器常年泛红。

### MO-06 首字延迟与复用显性化（P1，小）

- 改法：Prefill 格 note 改成「首字 5.5s · 复用 12.3K」；MO-02 的表里 `prompt_ms` 单独一列。
- 口径：**prefill 与 decode 永不合成一个数**（vLLM 文档：`tokens_per_second` 含 prefill，
  `generation_time_ms` 不含）。本项目的 `Freshness`（Live / LastRequest）继续标注。

### MO-07 请求表导出 CSV（P2，条件触发）

- 只在有人真的拿它做对比时做：复用 `bench-history.csv` 的追加写法，不引序列化框架。

## 3.1 UI 布局（2026-12-05 三次拍板后定稿）

界面自上而下：状态条 → **模型栏 6 格**（模型状态 / 解码 / Prefill / Draft / 上下文 / 存活时间）→ **硬件 4 卡**（CPU / GPU / 内存 / 显存）→ **紧凑带 9 格**（纯硬件）→ 最近请求（仅主窗页）→ 页脚。
→ 紧凑带 10 格（一格一事实，宽度不够换行）→ **最近请求**（仅主窗页，`MinHeight=272`，空态有说明）→ 页脚。

- 系统内存只在「内存」卡出现，别处不重复。
- 上下文控件是第 5 张卡，主窗与独立壳同源 —— 壳没有页头，看不到就等于没有。
- 卡片形态不放大字：环是主视觉，小字只放「环表达不了的那个量」（峰值 / 占用总量）；温度、风扇、频率、落盘仍归紧凑带。
- 火花条用「面填充 + 折线 + 末点」，不画进度条：比例已由环表达。
- 环的准入线：**只给有真实分母的百分比**。速度 / 吞吐 / 时长 / 温度继续用数字。

## 4. 实施顺序与估算

| 顺序 | 票 | 规模 | 依赖 |
|---|---|---|---|
| 1 | MO-01 | 小 | 无 |
| 2 | MO-03 | 小 | 无（与 MO-01 同文件，可并一个提交） |
| 3 | MO-02 | 中 | 无（Core 扩字段 + 面板加表） |
| 4 | MO-06 | 小 | 依赖 MO-02 的表列 |
| 5 | MO-04 | 小 | 无（先跑两种权限的手工验证） |
| 6 | MO-05 | 小 | 与 MO-04 同批更省事 |
| 7 | MO-07 | 小 | 条件触发 |

每票一个提交，可独立回滚；1-2 合一个提交也不违规（同一处刷新路径）。

## 5. 风险与边界

- **LHM 进程级 `Ring0`**：全进程只有一个带 CPU 组的 `Computer`（`SystemSampler`），
  新指标一律挂它；`Close()` 是毒药，另开实例同样会伤到采样线程（见 `docs/modules/monitor.md` 开头）。
- **MO-02 只读 Strata 家族**：llama.cpp / NInfer 的 `/metrics` 没有请求列表，必须整表降级并写原因，
  不许拿控制台行去拼一张「看起来完整」的表（口径不同，拼出来是假数据）。
- **口径不动**：电量积分、峰值、`Live` / `LastRequest` 的新鲜度语义都不在本次改动范围。
- **不做多 GPU**：现在单卡口径，MO-04 也只取第一张卡。

## 6. 明确不做

- 270° 环形图（条 + 折线够用）。
- 概览 / 详细两档切换（主窗嵌入与独立壳已覆盖两种密度）。
- 截图式「保存快照」（要留证据就导 CSV，MO-07）。
- 把刷新频率提到 1s 以上（LHM 采样本身失真）。
- 主板风扇 / 芯片组温度（要新增 `System.Management` 依赖，且缺包时 `Open()` 直接抛）。
- 请求表排序、下钻、翻页。

## 7. 取证

- 面板现状：`LlmLauncher.App/Views/MonitorPanel.axaml`（无 `Tiles[13]`）、
  `LlmLauncher.App/ViewModels/MonitorViewModel.cs:T_CTX`（有值有历史）。
- 数据源：`C:\Local_Llm\engines\Strata\control\serve\server.py:metrics` 返回
  `engine` / `live` / `requests` / `totals` / `hardware`；请求记录字段见同文件 `record`。
- 传感器：2026-12-05 用 0.9.6 独立探针（`C:\Temp\_lhmprobe2`）读本机，输出节选：

```
== GpuNvidia NVIDIA GeForce RTX 5060 Ti
   Clock    GPU Core 2805      Fan GPU Fan 1 0
   Temperature GPU Memory Junction 42
   Throughput GPU PCIe Rx 16571392
```

- 联网调研（口径与图表惯例）：llama.cpp server README、vLLM Per-Request Metrics / Production Metrics、
  Ollama `/api/ps`、LM Studio REST endpoints、Grafana Stat 面板与 Thresholds、nvtop 的采样间隔说明。

## 8. 实施记录（2026-12-05）

| 票 | 结果 | 落点 / 偏差 |
|---|---|---|
| MO-01 | ✅ | 紧凑带第 8 格；空态在格内写原因（`读不到上下文` / `服务未运行`） |
| MO-02 | ✅ | Core 读 `requests[]`；12 行表只在主窗页（`ShowRequestTable`，壳传 `False`）；无该字段的引擎整表降级成一行原因 |
| MO-03 | 部分 | 删掉构造里的首帧双刷；**「先比较再写」作废** —— `ObservableObject.SetProperty` 本身就比较相等，原票按「无条件写」描述是误判；曲线数组必须换新实例绑定才会重绘，复用缓冲不做 |
| MO-04 | ✅（改形态） | 瓷砖下标 0..15 已满，加格要动 `TileCount`、峰值数组与整段 XAML → 改为并进「GPU 温度（显存 ℃）」「GPU 功耗（风扇 % · MHz）」两格小字；实测风扇 0 %、2,722 MHz、显存 42 ℃ |
| MO-05 | 取消 | 阈值着色（`LoadColor`/`TempColor`/`CtxColor`：70/85/90/95）本来就有；再叠一条页脚横幅属于重复信息 |
| MO-06 | ✅ | Prefill 小字带「复用 N tok」（`live.reused`），0 或缺失时不写 |
| MO-07 | 未做 | 仍按条件触发 |

> AI生成
