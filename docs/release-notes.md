# 发行说明 · v0.1.0

> 面向最终用户；与工程版本 `0.1.0` 对应。

## 下载与运行

- 支持 Windows 10/11 x64；发行包内置 .NET 10 运行时，解压即用，无需另装 .NET。
- 提供 `LlmLauncher-single.zip`（单文件 exe）与 `LlmLauncher-folder.zip`（完整运行目录）两种 SKU。
- 发行包**不包含**引擎、模型或 `config.json`；引擎与模型由用户自备，完全本地使用。
- 首次启动自动在 `%LOCALAPPDATA%\LlmLauncher\config.json` 生成脱敏配置。
- 当前未做代码签名；Windows SmartScreen 可能提示未知发布者，请确认来源后选择「更多信息 → 仍要运行」。

## 首次使用

1. 解压到全英文路径，双击 `LlmLauncher.exe`。
2. 准备页首启向导：目录设置 → 添加引擎（llama.cpp / NInfer / Strata / Basalt 模板或自定义）→ 导入本地模型 → 启动服务。
3. 运行页展开「连接到客户端」，把 Base URL 和模型 ID 填入 OpenAI 兼容客户端；可用「验证生成」自检。

## 本版重点

- 新增首启向导卡、空态原因与一键入口；修复无引擎/模型时「启动服务」假可用、点击无反馈的问题。
- 添加引擎支持四类引擎家族模板，预填模型格式、日志族、模型参数和默认 `--host/--port`；保存前校验端点或要求显式确认仅命令行使用。
- 支持从本地选择模型文件导入模型目录；不提供任何在线下载或外部链接。
- 引擎解析失败等诊断纳入配置警告与配置诊断弹窗；设置菜单增加「目录设置…」。
- 默认保存最近一次引擎日志（有限轮转；启动命令脱敏），软件/崩溃日志保持默认关闭。
- 修复参数档导入、BenchCli 参数保留/脱敏、配置读改写并发锁、测速边界与监控释放等问题。
- 新增 `--version`、应用清单（`asInvoker`）、单一版本源 `0.1.0`；发布脚本强制校验版本提交、LICENSE 并生成 SHA256 校验文件。

## 已知限制

- 仅 Windows x64；不提供 macOS/Linux 版本。
- 不做聊天界面；聊天、RAG、Agent 请使用 Open WebUI、Jan、Cherry Studio 等下游客户端。
- 不提供引擎/模型下载器；引擎与模型需用户自备。
- 当前发行包未签名。

## 许可

本项目采用 MIT + No Capture License 1.1（MITNC-1.1，SPDX：`LicenseRef-MITNC-1.1`），是源码可用许可而非 OSI 开源许可。完整条款见发行包内 `LICENSE`。

## 校验

发布目录同时提供 `SHA256SUMS-<sku>.txt`（zip 校验）与 zip 内 `SHA256SUMS.txt`（包内文件校验）；请核对后再运行。
