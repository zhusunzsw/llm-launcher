# 功能机会调研：本地大模型启动器（2026-11-30 快照）

> 读者：产品决策者 / 下一轮功能规划的人
> 覆盖源码：（无对应源码；基于公开一手资料的调研快照，冻结）
> 校对：ca9eff7

## 口径

2026-11-30 在线检索并回到各项目一手文档、官方仓库 README 与官方规格核对。每条已有结论都带原始 URL，只写引擎或工具自己声称具备的能力。成本列按本启动器（C# Avalonia 加 .NET 10，JSON 绝对路径配置，每行一个参数的 .txt 参数档）估算：小＝半天到两天复用现有进程和日志管线；中＝数天到一周涉及新窗口或服务层；大＝超过一周改变架构或引入新依赖。

现有基线见 AGENTS.md：选引擎、选模型、选参数档、预检、启动、流式日志加指标条、停止；三级基准加 CSV 趋势；监控窗读 GET /metrics；测试页只读。

## 速览：高价值低成本优先

| 编号 | 想法 | 谁已有（一手出处） | 成本 | 用户价值 |
|---|---|---|---|---|
| 1 | 启动参数加 --api-key 并收紧 CORS，UI 一键生成或显示密钥 | llama.cpp server README 的 --api-key 与 --cors-* | 小 | 端口暴露到 LAN 时防止未授权调用 |
| 2 | GET /metrics 解析做成可选启用并加 Prometheus 文本导出 | llama.cpp server README 的 --metrics；vLLM metrics 文档的 vllm:kv_cache_usage_perc | 小 | 监控数据可导出到 Grafana |
| 3 | 量化档位向导，按显存余量推荐 GGUF 量化档 | gguf.md 的 general.quantization_version 等元数据；llama.cpp README 的 Obtaining and quantizing models | 小 | 模型卡片升级为显存放得下哪个量化档 |
| 4 | 运行指标接入 draft 接受率语义 | llama.cpp speculative.md 打印 #acc drafts 与 #gen drafts 统计 | 小 | draft-hit 格从裸计数变成可解释效率指标 |
| 5 | 空闲自动卸载 TTL 加优雅退出策略 | llama-swap TTL 指南的 ttl、unloadTimeout、api/models/pause | 小~中 | 显存按时释放 |
| 6 | 一键 OpenAI 兼容端点自检，GET /v1/models 加一次 chat 请求 | llama.cpp server README 的 /v1/models 与 /v1/chat/completions；Ollama OpenAI compatibility | 小 | 启动后一个按钮证明下游客户端能连上 |
| 7 | 提示词缓存 save、restore、erase 快捷操作 | llama.cpp server README 的 /slots/{id}?action=save 等端点 | 小 | 长上下文重复提问省去 prefill 等待 |
| 8 | 配置档 Profile，引擎加模型加参数档加环境变量打包切换 | llama-swap README 用一份 config 管理多模型启停参数 | 中 | 命名档位一键复现 |
| 9 | 模型下载更新，Hugging Face Hub | llama.cpp server README 的 -hf 与 --hf-repo；HF Hub 下载指南的 hf_hub_download 与 snapshot_download | 中~大 | 免手工下载可校验更新，但要处理断点续传和磁盘配额 |
| 10 | OpenAI 兼容 API 服务器管理加模型热切换 | llama-swap README 的多端点代理加 /running 与 /api/models/unload | 大 | 单端口多模型按需加载 |
| 11 | MCP 工具调用支持 | llama.cpp server README 的 --tools all 与 --ui-mcp-proxy；LM Studio MCP via API 的 mcp.json 与 allowed_tools | 大 | 本地模型接外部工具，但涉及进程权限与网络审计 |
| 12 | 会话聊天 UI | llama.cpp server README 自带 Llama Chat 网页 UI；openai-openapi 规格 | 大 | 与现有不建对话边界冲突，需先决策 |
| 13 | 推测解码与上下文管理参数向导 | llama.cpp speculative.md 的 --spec-type 多实现；vLLM speculative decoding feature guide | 中 | 16 题只读题集升级为可生成推荐参数档 |
| 14 | 结构化日志导出与长期回归 | llama.cpp llama-bench README 的 CSV 与 JSON 输出加 test_time 字段；vLLM metrics | 小~中 | bench-history.csv 扩展为带环境指纹的跨机对比 |
| 15 | 健康与自动重启策略 | llama-swap README 与 TTL 指南的卸载暂停恢复 API 和 cmdStop | 中 | 崩溃后自动拉起与心跳检测 |
| 16 | 多实例编排 | llama.cpp server README 的 -np 多 slot 加 -kvu 统一 KV 缓冲；llama-swap README 路由组 | 大 | 多模型并发分片，需重构端口显存与进程树 |

## 表格出处链接

- llama.cpp server README: https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md
- llama.cpp speculative.md: https://github.com/ggml-org/llama.cpp/blob/master/docs/speculative.md
- llama.cpp llama-bench README: https://github.com/ggml-org/llama.cpp/blob/master/tools/llama-bench/README.md
- GGUF 规范 gguf.md: https://github.com/ggml-org/ggml/blob/master/docs/gguf.md
- llama-swap README: https://github.com/mostlygeek/llama-swap/blob/main/README.md
- llama-swap TTL 指南: https://github.com/mostlygeek/llama-swap/blob/1112737f2e528a4ceba60c9db39f9cf1dedb29f8/docs/kb/guides/model-runtime/ttl-and-unloading.md
- Ollama OpenAI compatibility: https://docs.ollama.com/api/openai-compatibility
- LM Studio MCP via API: https://lmstudio.ai/docs/developer/core/mcp
- vLLM metrics: https://docs.vllm.ai/en/v0.14.1/usage/metrics/
- vLLM speculative decoding: https://docs.vllm.ai/en/v0.17.0/features/speculative_decoding/
- MCP 规格: https://modelcontextprotocol.io/specification/2025-06-18/index.md
- Hugging Face Hub 下载指南: https://huggingface.co/docs/huggingface_hub/zh/guides/download
- OpenAI OpenAPI 规格: https://github.com/openai/openai-openapi

## 建议短名单（先做 1 到 7）

1. 最小改动最大防风险：给参数档追加一行 --api-key 并让 UI 显示当前密钥。默认 127.0.0.1 已由引擎保证，但用户手动改成 0.0.0.0 时必须有认证；--cors-origins 默认星号，开了工具后默认收敛到 localhost（server README）。
2. 复用已有 /metrics 采样：监控窗已在读 GET /metrics，只需扩展解析覆盖面并加导出按钮。vLLM 的指标命名与 Prometheus 生态是现成参照（vLLM metrics）。
3. 量化建议是已有信息再利用：模型卡片已有格式大小参数，叠加 GGUF 元数据字段就能给出 Q4_K_M 约原大小一半这类提示（gguf.md）。注意这是估算不是精确显存预测。
4. draft 统计语义化：llama.cpp 自己打印接受率统计（speculative.md），指标条只需标注 accepted/generated，零新解析。
5. TTL 与自动卸载：llama-swap 把 ttl 与 unloadTimeout 分开的设计值得抄（TTL 指南），先自动卸载再按超时强杀，常驻档设 ttl 为 0。
6. 一键端点自检：启动后并发请求 /v1/models 与一次最小 chat，失败时在日志区给明确错误。
7. 提示词缓存快捷操作：llama.cpp 的 save、restore、erase slot 端点已存在（server README），可作为运行页三个按钮，缓存放 AppRoot 下的 sessions 目录。

## 不要先做的事

- 聊天 UI 与 MCP 工具调用突破现有不建对话、不下载模型、不跑多实例的边界，且 MCP 涉及本机文件读写与命令执行权限（llama.cpp 文档警告 --tools 不要在不信任环境开启）。若要做先单独立安全评审票。
- 多实例编排需要重新设计端口分配、进程树与显存记账，成本高；现有 -np 多 slot 已能覆盖大部分并发诉求。
- 模型下载虽有成熟 HF Hub API，但断点续传、哈希校验、许可与磁盘配额是真实工程负担，建议放到 Profile 之后。

> AI生成
