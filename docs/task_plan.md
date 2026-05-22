# Task Plan: Goal 模式实现

## Goal
为 Yubo.AI.Claw 新增 Goal 模式 — 一种支持 Turn 自动续期、状态机管理、Token 预算控制的长期任务运行模式，与现有普通模式并存。

## Phases
- [x] Phase 1: Goal 模型 (GoalState, Goal, GoalBudget, GoalConfig, GoalStore)
- [x] Phase 2: Goal 工具 (CreateGoalTool, GetGoalTool, UpdateGoalTool)
- [x] Phase 3: Turn 续期引擎 (TurnEngine, TurnResult)
- [x] Phase 4: Prompt 模板 (ContinuationPrompt, BudgetLimitPrompt, ObjectiveUpdatedPrompt)
- [x] Phase 5: Web 层集成 (Program.cs 路由分发 + Goal API)
- [x] Phase 6: Session 线程安全修复
- [x] Phase 7: 编译验证 — 0 error, 3 warning (均为既有警告)

## 新增文件
```
Models/GoalState.cs         — 5 状态枚举
Models/Goal.cs              — Goal 模型 + JSON 序列化
Models/GoalBudget.cs        — Token 预算追踪
Models/GoalConfig.cs        — Goal 配置
Goals/GoalStore.cs          — 持久化存储（基于 IMemoryStore）
Tools/CreateGoalTool.cs     — create_goal 工具
Tools/GetGoalTool.cs        — get_goal 工具
Tools/UpdateGoalTool.cs     — update_goal 工具
Runtime/TurnEngine.cs       — Turn 续期引擎
Runtime/TurnResult.cs       — Turn 结果枚举
Prompts/ContinuationPrompt.cs    — 续期 prompt
Prompts/BudgetLimitPrompt.cs     — 预算耗尽 prompt
Prompts/ObjectiveUpdatedPrompt.cs — 目标更新 prompt
```

## 修改文件
```
Models/Session.cs           — 添加 _historyLock 线程安全
Models/AgentStreamEvent.cs  — 添加 GoalTurnCompleted 事件
Runtime/AgentRuntime.cs     — 添加 GetSystemPrompt() 方法
Yubo.AI.Claw.Web/Program.cs — 集成 Goal 基础设施 + API 端点
```

## Status
**全部完成** — 编译通过，0 error
