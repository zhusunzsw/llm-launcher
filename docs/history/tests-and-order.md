# 历史：零 NuGet 单测计划与分步实现顺序（已失效，冻结）

> 读者：想知道「为什么现在没有单测」以及早期实现顺序的人。**本页不代表当前工程结构。**
> 覆盖源码：（无对应源码；历史计划，已失效）
> 校对：2ebb091

## 0. 现状

`LlmLauncher/Tests/` 零 NuGet 单测工程**已于 2026-09-24 按用户要求从仓库移除，不再恢复**。
本页保留为设计记录。当前交付判据 = `dotnet build LlmLauncher/LlmLauncher.csproj` 0 警告 0 错误
+ 功能验证（引擎↔模型选择、参数读取、启动/停止）。

另：主工程自 2026-10-10 起也不再是零 NuGet —— 引入了 `LibreHardwareMonitorLib` 0.9.6。

## 1. 原测试形态

`LlmLauncher/Tests/Tests.csproj` 是**零包引用**的控制台程序（`OutputType=Exe`、`net10.0-windows`、
`UseWindowsForms=true`、`ProjectReference` 指父工程），不引 xunit / MSTest / VSTest ——
当时的设计取舍是「项目卖点 = 零 NuGet」。

```
dotnet run --project LlmLauncher/Tests/Tests.csproj
```

退出码 0 = 全绿（有失败则打印失败用例并返回非 0）。

父 `csproj` 曾加 `InternalsVisibleTo`，所以 `Tokenize` / `StripModelArgs` / `ResolveByTail`
这些 `internal` 纯函数能直接测。

## 2. 原用例清单（阶段 1：纯逻辑，全部离线可跑）

| 测试类 | 用例 |
|---|---|
| `EngineServiceTests` | ① 两引擎都列（exe 都存在）；② exe 不存在 → 不列 + `Warnings` 有原因；③ 同名 exe 多个 → 取字典序第一个 + `ambiguous`；④ `exe路径` 优先于搜索 |
| `ModelServiceTests` | ① 按 `Engine` 格式过滤（gguf/ninfer 各一次）；② **递归**枚举到子目录；③ `mmproj-` 前缀排除；④ `X.gguf` 配 `X.txt` 命中同名参数（**换扩展名**，不是 `X.gguf.txt`）；⑤ 无同名 `.txt` → `ParamPath` 为空；⑥ `Display` 含父目录、去扩展名、`/` 分隔 |
| `ParamServiceTests` | ① 引号内空格 = 一个 token；② `#` 行首整行忽略、空行忽略、行尾空格被 `Trim`；③ 首 token 是 `llama-server.exe` → 删除；④ `-m "旧路径.gguf"` 被剔除（连值）；⑤ `--mmproj "旧路径.gguf"` **被保留**且路径重写；⑥ `ResolveByTail` 处理含盘符的 `C:\llama.cpp\a\b\x.gguf` → 命中 `<root>\...\a\b\x.gguf`；⑦ 未命中且文件不存在 → 原样保留 + `Warnings` |
| `LauncherServiceTests` | ① llama：`-m` + 模型路径 + `.txt` 参数；② llama 无 `.txt`：`-m` + 模型路径 + **默认参数**；③ NInfer：位置参数（无 `-m`）+ 默认参数；④ NInfer **绝不出现 `--model-id`**（除非 `.txt` 显式写）；⑤ 有 `.txt` 时**不叠加**默认参数（不出现两次 `--port`） |
| `ConfigServiceTests` | ① 缺 `config.json` → 空配置 + `Warnings`，不抛；② 相对路径按 `AppRoot` 展开（传临时目录）；③ `模型格式` 带点/大写被 `Normalize` 成小写无点 |

**测试数据**：用例自己在临时目录里造假的 `engines/`、`models/`（含嵌套子目录、重名 `mmproj-*.gguf`）、
`models/templates/`，跑完删掉。
**不需要真 engines/真模型**：命令构建只拼字符串、不启动进程；真机验证放在集成验证步。

## 3. 原分步实现顺序（11 步，每步一次 commit）

| 步 | 文件 | 完成判据 |
|---|---|---|
| 1 | `LlmLauncher.csproj` | `dotnet build` 通过 |
| 2 | `Data/Engine.cs` `Model.cs` `Param.cs` | 编译通过 |
| 3 | `config.json` + `Core/ConfigService.cs` | 缺/坏配置不抛异常 |
| 4 | `Core/EngineService.cs` | 两引擎能列出；缺 exe 有警告 |
| 5 | `Core/ModelService.cs` | 递归 + 格式过滤 + `mmproj-` 排除 |
| 6 | `Core/ParamService.cs` | 引号/注释/去 exe 名/去模型参数/路径重写 |
| 7 | `Core/LauncherService.cs` | `BuildArgs` 两引擎都正确 |
| 8 | `Tests/`（零包引用 runner + 测试类） | `dotnet run` 退出码 0 |
| 9 | `MainForm.cs` + `MainForm.Designer.cs` | 四区可用；选引擎→模型→参数卡；确认框显示真实命令 |
| 10 | `Program.cs` | 能开窗 |
| 11 | 集成验证（真实引擎 + 真实模型） | 两引擎各起停一次；日志流式；停止后进程树清干净 |

顺序理由：**核心 → 启动 → UI → 集成**；核心不依赖 UI。

### 3.1 批次执行计划（当时为控制上下文过载而定）

11 步拆成 **7 个批次**顺序执行，每批在独立会话中进行；每批只读对应章节，代码块照抄。
按当时规定测试与代码同批提交，因此 Tests 工程骨架前移到第 3 步建立，第 8 步改为
「补齐 `LauncherServiceTests` + 全绿验证」。

| 批次 | 步 | 文件 |
|---|---|---|
| 1 | 1–2 | `LlmLauncher.csproj`；`Data/Engine.cs` `Model.cs` `Param.cs` |
| 2 | 3–4 | `config.json` + `Core/ConfigService.cs`；`Tests/Tests.csproj` + `TestRunner.cs` 骨架；`Core/EngineService.cs` + 对应测试 |
| 3 | 5 | `Core/ModelService.cs` + `ModelServiceTests` |
| 4 | 6 | `Core/ParamService.cs` + `ParamServiceTests` |
| 5 | 7–8 | `Core/LauncherService.cs` + `LauncherServiceTests` |
| 6 | 9–10 | `MainForm.cs` + `MainForm.Designer.cs`；`Program.cs` |
| 7 | 11 | 集成验证（无新文件；修复单独提交） |

## 4. 后续实际演进

上述 11 步 + 7 批次全部落地后，又追加了两批功能（各一次 commit，详见 [`../CHANGELOG.md`](../CHANGELOG.md)）：

- **测速窗**（三级基准矩阵 + 逐段速度曲线 + `bench-history.csv` 历史回归）—— 2026-10-07/08；
- **性能监控窗**（硬件采样 + 实时 tok/s / prefill / draft + 进度条 + 存活时间）—— 2026-10-10，
  同时打破零 NuGet（引 `LibreHardwareMonitorLib` 0.9.6）。

当时唯一未决项 **CPU 温度在管理员权限下能否显示** 已于 2026-10-10 实测确认可显示（见 [`../decisions.md`](../decisions.md)）。

> AI生成
