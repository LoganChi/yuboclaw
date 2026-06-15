# Notes: Turn Context Architecture

## Reference

### Source 1: `codex-skill-context-architecture.md`
- 主题:
  - Skill 元数据应常驻，正文按需加载。
  - Context window 是公共资源，Skill、Tool schema、History 都在抢预算。
  - Agent、Skill、MCP、Plugin 不是平级功能点，而是不同形态的能力注入机制。
  - 缺陷集中在全量暴露、缺少 intent routing、MCP schema 无预算治理、Agent context 成本线性叠加。

### Source 2: `Yubo.AI.Claw` 当前代码
- `Program.cs`
  - 直接组装 `tools + skills + prompt modules + runtime + turn engine`。
  - 当前系统装配入口过重，架构边界还没有收束。
- `SkillPromptBuilder.cs`
  - 采用 `basePrompt + modules + 全量 skill 正文` 的拼接方式。
  - 这更像 prompt 组装器，不是上下文编排器。
- `SkillLoader.cs`
  - 已具备 `SKILL.md` 发现、frontmatter 解析、环境依赖过滤。
  - 当前 skill 元数据太薄，不足以支撑高级调度。
- `AgentRuntime.cs`
  - 已具备 tool loop、治理、hooks、compaction、token budget。
  - 已存在 `ToolExposure`，说明系统已经有“按需暴露”意识，但还没形成完整链路。
- `TurnEngine.cs`
  - 已将 Goal 模式包装为跨 turn continuation。
  - 这说明项目天然适合围绕 `TurnContext` 来定义核心。
- `DelegateTool.cs`
  - 已具备子 agent profile 与工具白名单。
  - 但仍缺少上下文继承策略、能力继承策略与统一 profile catalog。
- `ContextCompactor.cs`
  - 已具备基于 LLM 摘要的上下文压缩机制。
  - 但压缩前后保留什么、优先保留什么，还没与能力激活策略统一。
- `McpNativeTool.cs`
  - 当前 MCP 以单总工具方式暴露。
  - 易用性够，但模型对 MCP 子能力边界的感知偏弱。

## Synthesized Findings

### 当前优势
- 已有可运行的 agent runtime，不是空架子。
- 已有 `Goal / Delegation / Compaction / Governance / ToolExposure` 等系统级积木。
- 代码组织已开始向“内核 + Web 装配”分层靠近。

### 当前核心短板
- 缺少统一的 `Capability Catalog`。
- 缺少统一的 `TurnContextAssembler`。
- Skill 仍是全量正文注入，而不是“索引常驻、正文按需展开”。
- MCP 仍停留在“桥接工具”层，而不是“能力源”层。
- `Program.cs` 仍承担过多系统编排职责。

### 关键判断
- 项目核心不该再定义成“提示词管理”。
- 更合适的核心定义是: `Turn Context Orchestrator`。
- 后续所有扩展能力都应先问一句:
  - 这一轮要不要暴露？
  - 暴露哪些部分？
  - 占多少上下文预算？
  - 结束后保留什么状态？
