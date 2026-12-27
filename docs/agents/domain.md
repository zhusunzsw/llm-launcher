# Domain Docs

> 读者：AI 工程技能
> 覆盖源码：（无对应源码；技能配置）
> 校对：91f67b3（技能配置，不随源码校对）

How the engineering skills should consume this repo's domain documentation when exploring the codebase.

本仓库是 **single-context**：`LlmLauncher.App/` 与 `LlmLauncher.Core/` 全仓库共用一份领域词汇和一份架构决策记录。两个位置都可缺；缺失即静默跳过，不报错、不阻塞，也不要求事先创建。

## Where domain docs live

- **`GLOSSARY.md`**（仓库根目录）：领域术语及定义。缺失即跳过。
- **`docs/adr/`**：架构决策记录（ADR）；读与当前改动区域相关的条目。缺失即跳过。

两个位置都由 `/domain-modeling` 在术语或决策真正落定时懒创建，不在任务开始前强制建立。

## Use the glossary's vocabulary

When your output names a domain concept (in an issue title, a refactor proposal, a hypothesis, a test name), use the term as defined in `GLOSSARY.md`. Don't drift to synonyms the glossary explicitly avoids.

If the concept you need isn't in the glossary yet, that's a signal: either you're inventing language the project doesn't use (reconsider) or there's a real gap (note it for `/domain-modeling`).

## Flag ADR conflicts

If your output contradicts an existing ADR, surface it explicitly rather than silently overriding, e.g. state which ADR it contradicts and why reopening is worth it.

## Recording decisions (single-context)

术语落定后补进根目录 `GLOSSARY.md`；架构或领域决策落定后记入 `docs/adr/`（一条决策一个文件）。只记录真正落定的术语与决策；需要建模、记录或修订时走 `/domain-modeling`，由它懒创建相应的文件或目录。
