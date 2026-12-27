# Triage Labels

> 读者：AI 工程技能
> 覆盖源码：（无对应源码；技能配置）
> 校对：91f67b3（技能配置，不随源码校对）

技能里的 triage 角色直接使用本仓库的 GitHub 同名标签。角色分三层：状态、类别、主题。

| 标签 | 角色 | 含义 / 规则 |
|---|---|---|
| `needs-triage` | 状态（五选一） | 维护者待评估 |
| `needs-info` | 状态（五选一） | 等待报告人补充信息 |
| `ready-for-agent` | 状态（五选一） | 规格完整，可直接交给自主代理（技能里也称 AFK-ready） |
| `ready-for-human` | 状态（五选一） | 需要人工实现 |
| `wontfix` | 状态（五选一） | 不处理 |
| `bug` | 类别（二选一） | 缺陷：现有行为与规格或预期不符 |
| `enhancement` | 类别（二选一） | 增强：新增或改进能力 |
| `accessibility`、`documentation` 等 | 主题（可多个） | 主题标签，不作类别 |

## 规则

- **已 triage 的 issue 恰好一个类别 + 一个状态。** `needs-triage` 是待评估状态；尚未评估的新票可以暂时没有类别。
- **主题标签不参与类别判定。** `accessibility`、`documentation` 等可同时存在多个。
- **冲突先确认，不静默删除。** 发现一个 issue 同时带多个类别或多个状态时，先在 comment 里列出冲突标签并向维护者确认保留哪一个；确认前不删除任何标签。
- **`to-tickets` 产出的票初始保留 `needs-triage`。** 不自动贴 `ready-for-agent`；由维护者确认规格完整后，再改为 `ready-for-agent`。
