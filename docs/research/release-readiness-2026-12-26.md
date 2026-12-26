# 发行就绪差距调研（2026-12-26 基线）

> 读者：准备发行版本的维护者、接手发行工作的 AI
> 覆盖源码：（无对应源码；带日期快照的差距调研，不随源码更新）
> 校对：dc6be6f（2026-12-26 基线快照）

## 0. 一句话

代码与发布管线已就绪，差距集中在「发行外壳」：版本元数据、LICENSE、开箱配置、发行包内容、权限语义、签名与自动发布。
本页是唯一事实源；执行拆分见 GitHub 地图票 [#1 发行就绪整改](https://github.com/zhusunzsw/llm-launcher/issues/1)（子票 RR-01..09），每张票只写自己的验收判据。

## 1. 基线与方法

- 基线 commit：`dc6be6f`（2026-12-26，Asia/Shanghai）；本页冻结，不随源码更新。
- 证据来源：`git grep` 元数据与清单扫描、`scripts/publish.ps1` 与两份 `PublishProfiles/*.pubxml` 实读、`publish/single/LlmLauncher.exe` 体积实测（51.7 MB）、`nuget.org` flatcontainer API 实查、`LlmLauncher.Core/Config/ConfigService.cs:Load` 与 `LlmLauncher.App/ViewModels/MonitorViewModel.cs:NeedsAdmin` 实读。
- 判据写法：每条差距给出「现状证据 → 目标 → 可检查验收判据」，避免「完善」「优化」这类无法判定完成的措辞。

## 2. 已经就绪（不要重复做）

| 项 | 证据 |
|---|---|
| 发布管线 | `scripts/publish.ps1` + `LlmLauncher.App/Properties/PublishProfiles/win-x64-folder.pubxml`、`win-x64-single.pubxml`；`SelfContained=true`、PDB 已排除；实测单文件 51.7 MB |
| 依赖可公开还原 | NuGet 仅 nuget.org 与 VS 离线源；`TKCode.Arc` 1.3.0 在 nuget.org 可用（MIT），Avalonia 12.1.6、LibHardwareMonitor 0.9.6 |
| 应用资产 | `LlmLauncher.App/Assets/Icons/app.ico` 与 4 个托盘图标；单实例互斥锁 |
| 自检与门禁 | `scripts/verify.ps1`（构建 0 错误 0 警告 + `--selftest`）、`docs/plan/manual-check.md`（22 条手工路径） |
| 文档体系 | `docs/README.md` 清单 + R1..R7 规则；根 `README.md` 门面；`AGENTS.md` 总入口 |

## 3. 差距清单

### P0 · 发行前必须闭环

| 编号 | 现状证据 | 目标 | 可检查验收判据 | 票 |
|---|---|---|---|---|
| RR-01 | `git grep` 无任何 `AssemblyVersion` / `FileVersion` / `InformationalVersion` / `<Version>` / `--version`；产物属性恒为 1.0.0.0 | 单一版本源 + 命令行可读版本 | ① 工程文件定义 `<Version>` 且只定义一次；② `LlmLauncher.exe --version` 输出与 `<Version>` 一致并退出码 0；③ `scripts/verify.ps1` 覆盖版本断言 | RR-01 |
| RR-02 | 仓库根无 LICENSE，根 `README.md` 无许可段 | 明确对外授权 | ① 根目录新增 `LICENSE`（MIT 或 Apache-2.0，二选一并在文档中写死）；② `README.md` 有「许可」段指向它；③ 依赖许可（TKCode.Arc MIT 等）不与之冲突 | RR-02 |
| RR-03 | `LlmLauncher.Core/Config/ConfigService.cs:Load` 找不到配置只加诊断并返回空配置；`LlmLauncher.App/config.json.example` 154 行含本机绝对路径 `C:\Local_Llm\engines\...\infer-engine-sm120a-20261002`、`basalt-v0.11.0-windows-x64` 与 `--api-key 1111` | 新机器脱敏模板 + 明确首次启动引导 | ① 模板不含任何 `C:\Local_Llm` 或个人目录名，`--api-key` 用占位说明；② 至少含 1 条可用通用引擎条目，目录键用相对路径或占位；③ 缺 `config.json` 时程序给出「复制模板并编辑哪几个键」的可执行指引（或自动生成模板）；④ `--selftest` 或 `scripts/verify.ps1` 校验模板可解析 | RR-03 |
| RR-04 | `publish/single/` 只有 `LlmLauncher.exe`，无模板、LICENSE、README | 可分发的完整压缩包 | ① `scripts/publish.ps1` 产出 zip，至少含 exe、`config.json.example`、`LICENSE`、`README.md`；② `single` 与 `folder` 两种 SKU 均产出可解压 zip；③ 解压到新目录后按 README 步骤可完成首次配置 | RR-04 |
| RR-05 | `scripts/verify.ps1` 注释称「WinExe 直接启动会因清单要求管理员报 740」，但仓库无 `app.manifest`；`LlmLauncher.App/ViewModels/MonitorViewModel.cs:NeedsAdmin` 表明磁盘/传感器需管理员 | 权限策略显式且一致 | ① 明确选定 `asInvoker` 或 `requireAdministrator` 并写进 `app.manifest`（若选前者须在 UI/文档说明管理员解锁哪些指标）；② 删除或修正 `scripts/verify.ps1` 中与所选策略矛盾的注释；③ 实测双击启动与 `--selftest` 均无 740 | RR-05 |

### P1 · 公开发布质量

| 编号 | 现状证据 | 目标 | 可检查验收判据 | 票 |
|---|---|---|---|---|
| RR-06 | 无任何代码签名配置或证书 | 降低 SmartScreen 拦截 | ① 记录签名决策（购证签名 / 明确暂不签名）与原因；② 若签名：`publish.ps1` 集成 `signtool` 且产物有有效签名；③ 若不签名：`README.md` 写明未签名与用户端处理方式；④ 两种路径都写进发行说明 | RR-06 |
| RR-07 | `.github/workflows/` 不存在；发版靠本地脚本 + 手工上传 | tag 触发自动构建与发布 | ① 存在 `release.yml`，在 `v*` tag 触发；② 执行 `scripts/verify.ps1`、两种 SKU 发布、打包 zip；③ 自动创建 GitHub Release 并上传全部资产；④ 用 dry-run 或测试 tag 验证工作流可解析 | RR-07 |
| RR-08 | `docs/CHANGELOG.md` 为内部流水账（228 KB，标注「历史，不代表当前」）；根 `README.md` 面向开发者 | 面向最终用户的发行说明 | ① 有 `docs/release-notes.md` 或 Release 模板，写明支持系统（Win10/11 x64）、内置 .NET 10 无需另装、引擎与模型自备、首次配置步骤、已知限制与体积；② 与 RR-01 版本号对应；③ 不复制 `docs/CHANGELOG.md` 内容 | RR-08 |
| RR-09 | 22 条手工清单靠人工记忆执行，没有与发版动作绑定 | 发行前 gate 明确 | ① 在 `docs/plan/manual-check.md` 或发行清单中给出「发版前必须逐项勾选」的判定口径；② 明确未通过时的处理（禁止发版 / 记录豁免）；③ 不引入新测试框架 | RR-09 |

### P2 · 发行后可选（不单独开票）

- 体积：single 51.7 MB / folder 约 118 MB（`PublishTrimmed=false`，`docs/plan/architecture-optimization.md` 中 AO-09 保持冻结），在 RR-08 的发行说明中如实标注即可。
- `README.md` 中「文档地图」一处措辞与 `AGENTS.md` 现行「文档指针」不一致，随 RR-08 顺手同步。

## 4. 非目标与边界

- 不把引擎或模型打进发行包（体积与授权原因，现行架构边界不变）。
- 不做跨平台发行（Avalonia Windows-only 六包 + LHM 仅 Windows）。
- 不引入文档站工具链、安装包框架或新测试框架；沿用现有 `publish.ps1`、PowerShell 与 GitHub Actions。
- 不改 `docs/plan/architecture-optimization.md` 的 AO-09 冻结项（Trim/AOT）。

## 5. 最小发行路径

RR-01 + RR-02 + RR-03 + RR-05（可并行）→ RR-04（依赖 RR-02/RR-03）→ RR-06 + RR-07 + RR-08（依赖前述）→ RR-09 作为发版 gate → 打 `v0.1.0` tag 发布首个 Release。

> AI生成
