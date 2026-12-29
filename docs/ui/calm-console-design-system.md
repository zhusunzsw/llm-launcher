# UI：Calm Console 设计画布与维护工作流

> 读者：要改界面视觉/布局、把设计落成实现，或维护设计画布与 UI 实施追踪的人（含接手 AI）。
> 覆盖源码：（无对应源码；设计画布、实施追踪与维护流程）
> 校对：176623e（2026-12-29 按画板 REV 1.12 与追踪 #75/#77–#80 核对）

## 0. 一句话

Calm Console 是 2026-12-27 基于全 UI 复核形成的**目标视觉与组件规范**，载体是 Open Artifacts 的 `design` 画布；它不替代现行界面契约：**画布写目标态，[`main-form.md`](main-form.md) / [`aux-forms.md`](aux-forms.md) 写已实现行为**。精确色值、字号、间距、圆角、组件尺寸只在画布 `Foundations.dc.html` / `Components.dc.html` 维护，本页不复制。

## 1. 画布在哪里

| 项 | 值 |
|---|---|
| 标题 | `本地大模型启动器 · Calm Console UI 系统` |
| 类型 / Artifact id | `design` / `art_0my5rbb0dacafac5a5c50d6ea` |
| 可编辑源目录 | `artifacts/本地大模型启动器-calm-console-ui-系统/project/`（相对仓库根，即 `C:\llm-launcher\artifacts\本地大模型启动器-calm-console-ui-系统\project\`） |
| 画布清单 | `project/canvas.json`：页面、15 个 board 的顺序/坐标/标题；launch 指向 `canvas` 第一页 |
| 画板 | `project/*.dc.html`（共 15 个）；一个文件一个独立 HTML artboard |
| 产物元数据 | `../.artifact.json`（位于 artifact 根目录，记录类型与 id） |
| 打开方式 | Open Artifacts 库按标题或 id 找；agent 用 Artifact list/open |

**设计真源 = artifact 标题 / id + 本机 `project/` 目录。** 本机页面 URL（`http://127.0.0.1:4800/a/art_0my5rbb0dacafac5a5c50d6ea` 这类地址）只是本机 daemon 的临时地址，端口与可达性随会话变化，仅作本机会话参考，不当长期真源，也不要抄进其他文档或 issue 当链接源。

目录结构：

```text
artifacts/本地大模型启动器-calm-console-ui-系统/
├─ .artifact.json        # artifact 类型与 id
├─ project/              # 可编辑源：canvas.json + 15 个 *.dc.html
├─ _agent/snapshots/     # 工具生成的渲染快照，勿手改
└─ history/              # Open Artifacts 生成的历史，勿手改
```

**不要把它当 git 仓库内容，也不要随手删：** `artifacts/.gitignore` 的规则是 `*`，画布只存在当前本机工作区，`git status` 看不见它。换机器、清理目录或重建 profile 前先备份/导出 `project/` 或整个 artifact 目录；如需团队版本化，是单独决定（改 ignore / 导出并提交），不要用 `git add -f` 偷偷塞进去。`.temp/ui-review/canvas-renders/` 下的预览是评审草稿，不是源，也不是长期产物。

## 2. 画板索引（3 组）

完整 board 名称、文件、顺序与坐标见 `project/canvas.json`；历史基线追踪见 [#54](https://github.com/zhusunzsw/llm-launcher/issues/54)，监控页重构追踪见 [#75](https://github.com/zhusunzsw/llm-launcher/issues/75)。本页不逐 board 抄录：

| 画布页 | 范围 | 实施追踪 |
|---|---|---|
| 01 基础与组件 | 系统总览、设计语言（色彩/字体/间距/圆角）、组件库 | [#55](https://github.com/zhusunzsw/llm-launcher/issues/55) |
| 02 主界面 | 准备 / 运行 → #56；测速 / 监控 / 测试 → #57；**监控页按画板 REV 1.12 重构**（`MonitorStrata.dc.html`，子票 #77–#80）→ #75；Token 使用记录（FRAME 03/04 Phase 2 · Magpie 式用量面板）→ #76 | [#56](https://github.com/zhusunzsw/llm-launcher/issues/56)、[#57](https://github.com/zhusunzsw/llm-launcher/issues/57)、[#75](https://github.com/zhusunzsw/llm-launcher/issues/75)、[#76](https://github.com/zhusunzsw/llm-launcher/issues/76) |
| 03 对话框与验证 | 日志设置/引擎编辑对话框、最小窗口 860×700（首屏）、860 DIP 共享组件验证板（共享控件基线归 #55，整页窄窗归 #58） | [#58](https://github.com/zhusunzsw/llm-launcher/issues/58)、[#55](https://github.com/zhusunzsw/llm-launcher/issues/55) |

其中监控页画板为 `project/MonitorStrata.dc.html`（REV 1.12）：FRAME 01（桌面，运行中）与 FRAME 02（860×700 窄窗单列）+ 板下口径 / 实现校准 / 验收 A1–A9。真源属该画板，实施追踪 #75、子票 #77–#80；FRAME 03/04（Magpie 式用量面板）仍是 Phase 2 目标态，属独立票 #76。

画布里的运行日志、tok/s、温度、时间等是**标注过的示例数据**；实现必须来自真实模型/引擎/遥测状态，禁止把示例值、示例模型名写进生产。图上的当前态表示设计目标，不代表本页撰写时已经上线。

## 3. UI 实施追踪（先查重，再改）

实施追踪用 GitHub Issues。**#54 是历史 UI 基线实施追踪母单，#75 是当前监控页重构实施追踪母单，都不是 wayfinder 地图，不使用 `wayfinder:*` 标签**；父子与阻塞关系以 GitHub 原生 sub-issue / blocked-by 为准，issue 正文只做摘要，不在本页另抄关系表。

- [#54](https://github.com/zhusunzsw/llm-launcher/issues/54) 实施追踪母单：已关闭（子票 #55–#58 全部关闭，旧缺陷 #39–#53 已收口）。
- [#55](https://github.com/zhusunzsw/llm-launcher/issues/55) 已关闭：共享 token / 共享组件基线（Compact 32 / Standard 40 等）已落库。
- [#56](https://github.com/zhusunzsw/llm-launcher/issues/56)、[#57](https://github.com/zhusunzsw/llm-launcher/issues/57)、[#58](https://github.com/zhusunzsw/llm-launcher/issues/58) 已关闭：外壳+准备/运行、测速/监控/测试、日志/引擎对话框+窄窗均已实现并实机验证；实现子票 #60–#68、#74 全部关闭。
- [#39](https://github.com/zhusunzsw/llm-launcher/issues/39)–[#53](https://github.com/zhusunzsw/llm-launcher/issues/53) 复核缺陷/规范输入已全部关闭；其中 #53 的按钮/排布研究由 #55 共享基线吸收。
- [#75](https://github.com/zhusunzsw/llm-launcher/issues/75) **当前实施追踪母单**：监控页按画板 `MonitorStrata.dc.html`（REV 1.12）重构。原子票 #77（① 页头与 01 硬件区）→ #78（② 02 模型使用：引擎运行 / 上下文环 / 专家缓存）→ #79（③ 最近请求卡与缓存复用环）→ #80（④ 整页/独立壳/文档/实机验收）；父子与 blocked-by 以 GitHub 原生关系为准。
- [#76](https://github.com/zhusunzsw/llm-launcher/issues/76) 独立后续票（Phase 2，不阻塞 #75）：Token 使用记录与 Magpie 式用量面板（画板 FRAME 03/04 目标态）。
- issue 写作规范见 [`../agents/issue-tracker.md`](../agents/issue-tracker.md) 与 [`../agents/triage-labels.md`](../agents/triage-labels.md)：`gh` 是规范写路径；本页只给追踪索引，不抄 issue 正文。

## 4. 工作流

### 4.1 改设计 / 加界面（先在画布改）

1. **先看现状与范围**：读本页、[`main-form.md`](main-form.md) / [`aux-forms.md`](aux-forms.md) 对应章节、相关 GitHub issue（监控页另读 `project/MonitorStrata.dc.html` 的 FRAME 01/02 与板下验收，追踪 #75 及子票 #77–#80）；能跑应用时对照实机，不拿旧截图当现状。只改一个组件也要看 `Foundations`/`Components` 是否受影响。
2. **改现有画布，不新建副本**：用 Open Artifacts 打开本 artifact（按标题/id 或 `Artifact {action:"list"}` 查），或直接编辑 `project/*.dc.html`。`_agent/`、`history/` 由工具管理，不手改。
3. **同步影响面**：改 token → 同时改 `Foundations`、`Components` 和所有引用它的屏幕；改页面 → 同时看 `Narrow.dc.html` 与相关对话框；新增 screen/state → 加 HTML board 并登记到 `canvas.json` 的 pages/boards/order，不孤立写一个文件。
4. **校验与目检**：对 artifact 调 `check`，必须 0 problems；渲染受影响 board 的截图并目检文字截断/溢出/重叠/数据层级。示例数据要标为示例。
5. **改范围就改 issue**：在对应子 issue 下评论变更摘要+画布文件名；新主题先查重，必要才新建子 issue 并挂到对应实施母单（当前监控页重构 → #75；历史 UI 基线 → #54）。不要一次性重开所有旧 issue。

### 4.2 落实现（画布 → 令牌 → 页面 → 验收）

1. **按依赖顺序**：历史基线先 #55（共享 token/组件基线），再 #56/#57/#58；#56–#58 分派前按 §3 先拆纵向用户流子票。#39–#52 中未关闭的问题仍按各自的 overflow/状态/文案验收处理。监控页按 REV 1.12 的后续改动走 #75 的子票（已完成 ①–③ #77–#79；④ #80 负责整页/独立壳收尾与实机验收），不重开已关闭的基线子票。
2. **先读对应画板与子 issue 验收**，再读目标页面 AXAML/VM/服务；不要从静态截图猜 DOM 结构或直接复制 HTML 结构进 Avalonia。画布是视觉/交互规格，Avalonia 用现有 Arc 组件和共享样式实现。
3. **只从 token/共享样式取值**：不在页面里再写一份 `Button.primary-action`、按钮固定 Height/Padding 或局部颜色；缺 token 先补 #55 对应画布/规范再全局使用。精确尺寸/变量名/focus 状态以 `Foundations`/`Components` 为设计源；实现命名遵循现有代码结构。
4. **实现偏离必须回写画布**：框架做不到、性能/可访问性需要改形时，先改画布与子 issue 验收（评一句原因），再落代码；不能代码里悄悄变样让画布失真。
5. **文档同步**：实现改变实际布局/行为时，同一改动更新对应现行契约 `main-form.md` / `aux-forms.md`；本页只在路径、画板索引、实施追踪、工作流变化时更新。设计细节变更不改本页表格以外的规范副本。
6. **验证**：`dotnet build LlmLauncher.slnx` 0 错 0 警；按 AGENTS 跑 `scripts/verify.ps1`；实机在默认 1360×860、目标 1440×1000 与最小 860×700 DIP（现有机器另看 125% 缩放）截取受影响页面/对话框，Win32 `PrintWindow` + UIA 读控件实际 Bounds、焦点、可访问名称与状态；对照画布与 issue 验收项。不恢复 `Tests/` 工程。

### 4.3 交付、维护与退出

- **设计已确认 ≠ 已实现**：issue 关闭必须有代码/验收入口与实机证据；各实施母单（历史基线 #54；当前监控页重构 #75）在子票全部关闭且相关旧缺陷处理完后再关。
- **新组件先入册**：用已有组件能表达就不新增；确需新组件，先在 `Components` 定义尺寸/变体/状态/禁用原因与无障碍，再在屏幕中使用。
- **画布备份**：见 §1。
- **禁改区**：不删画布以“省空间”；不把 `.temp/ui-review/shots/` 的复核截屏、`_agent/snapshots/`、本轮 `research` 草稿当规范源；规范只认 `project/*.dc.html` 与本页指到的现行契约。
- **提交粒度**：一个逻辑改动一个 commit；代码与对应现行文档可同 commit；无关文档不混入。画布不在 git，按 §1 备份/导出交付，不要求 commit。

## 5. 最短接手路径

接手 UI 改动时按顺序读：`AGENTS.md` → `docs/README.md` → 本页 → `docs/ui/main-form.md` / `aux-forms.md` → 画布 `Main`/`Foundations`/`Components` 与目标 board（监控页重构读 `MonitorStrata.dc.html` 的 FRAME 01/02 与板下口径/验收）→ 对应实施母单及子 issue（历史 UI 基线 #54；当前监控页重构 #75，子票 #77–#80）。Token 使用记录 / Magpie 式用量面板属独立后续票 #76（Phase 2，不阻塞 #75）。仅改实际行为时按现行契约做；改视觉/布局时先在画布改并回写 issue。

## 6. 相关一手依据

精确调研来源与 URL 已在 GitHub #53（按钮尺寸与排布研究）和画布 `Foundations.dc.html` 的参考区；本页不复制调研笔记或色值，单一来源不重复维护。
