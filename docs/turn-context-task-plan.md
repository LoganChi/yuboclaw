# Task Plan: Turn Context Architecture

## Goal
为 `Yubo.AI.Claw` 产出一份可评审的核心上下文架构方案，明确项目核心抽象、分层边界、迁移路径与待确认决策。

## Phases
- [x] Phase 1: 阅读参考文档与当前仓库核心代码
- [x] Phase 2: 提炼现状事实、问题与设计约束
- [x] Phase 3: 撰写方案主文档
- [x] Phase 4: 自查结构并整理待确认项

## Key Questions
1. `Yubo.AI.Claw` 的核心应定义为 `Prompt Manager` 还是 `Turn Context Orchestrator`？
2. `Skill / Tool / MCP / AgentProfile / PromptModule` 应该如何统一进入同一套能力模型？
3. 当前全量拼接 prompt 的方式，最先该拆哪一层，才能最小代价获得架构收益？

## Decisions Made
- 使用独立文档沉淀方案，而不是继续把关键判断散落在对话里。
- 方案以“增量演进”为前提，不要求一次性重写现有运行时。
- 主文档重点放在 `TurnContext`、能力编目、按需激活和预算治理，而不是先谈 plugin 外壳。

## Errors Encountered
- `docs/task_plan.md` 已被历史任务使用，不覆盖，改为新增本次任务专用计划文件。
- 初次读取 `Yubo.AI.Claw\\Models\\SkillDefinition.cs` 路径错误，已更正为 `Yubo.AI.Claw\\Skills\\SkillDefinition.cs`。

## Status
**Completed** - 已产出主方案文档、研究笔记与本次任务计划文件，等待你确认方向与优先级。
