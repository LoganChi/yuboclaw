# Yubo.AI.Claw 提示词管理方案研讨稿

> 这不是实现说明书，而是拍板文档。先把方向定死，不然你继续改，只会把“上下文编排”和“字符串拼接”搅成一锅更难收拾的粥。

## 1. 先说结论

你现在真正缺的，不是一个“提示词编辑页面”，而是一套：

**Catalog + Profile + Session Binding + Preview 的提示词管理系统**

如果继续把“提示词管理”理解成：

- 改一段 system prompt
- 勾几个 skill
- 再把内容拼进消息体

那这条路是错的，而且是会越做越错的那种错。

最离谱的现状已经摆在这了：

- 后端已经开始往 `TurnContextAssembler` 方向走。
- 前端却还在 [src/stores/chat.ts](D:/Job/self/Yubo.AI.Claw.Desktop/src/stores/chat.ts) 里，把本地 skill 全文直接塞进 `Message`。

这不是“小问题”，这是架构打架。你如果不先把这个口子堵上，后面所有“提示词管理”都会沦为假管理。

## 2. 当前问题，不要自欺欺人

### 2.1 后端有编排地基，但没有管理层

现在后端已经有这些东西：

- [CapabilityCatalog.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Capabilities/CapabilityCatalog.cs)
- [TurnContextAssembler.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Runtime/TurnContextAssembler.cs)
- [TurnContextRuntimeFactory.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Runtime/TurnContextRuntimeFactory.cs)

说明方向已经开始对了：系统核心正在从“手工拼 prompt”转向“按 turn 组装上下文”。

但问题是，真正能被用户管理的概念还没有建立：

- 没有 prompt profile
- 没有 profile 持久化
- 没有 session 绑定 profile
- 没有 prompt preview
- 没有配置变更 API

所以现在只能算“后端能组”，还远远不是“后端可管理”。

### 2.2 Prompt 还是全量拼装，没真正进入按需展开

[SkillPromptBuilder.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Skills/SkillPromptBuilder.cs) 现在还是：

- base prompt
- 所有 module
- 所有 skill 正文

直接拼成一个大 system prompt。

这说明你虽然已经补了能力目录层，但真正的 prompt 生成还停在 demo 思维。这个不改，“完整提示词管理”就是一句空话。

### 2.3 前端现在是假的“技能管理”

[src/stores/skill.ts](D:/Job/self/Yubo.AI.Claw.Desktop/src/stores/skill.ts) 管的是前端本地持久化技能。

这套状态：

- 不是后端实际 Skill 目录
- 不参与后端 CapabilityCatalog 的真实选择
- 只是在前端本地留了个安装/启用列表

更糟的是 [src/stores/chat.ts](D:/Job/self/Yubo.AI.Claw.Desktop/src/stores/chat.ts) 会把这些本地 skill 的 `content` 直接拼进用户消息。

这相当于：

- 后端维护一套 prompt 组装逻辑
- 前端再偷偷维护一套 prompt 注入逻辑

你这不是双保险，是双重污染。

### 2.4 Prompt 资产和运行时 Prompt 还是两套世界

当前项目里有两类 prompt：

- 文件型模块：`Yubo.AI.Claw/Prompts/*.md`
- 代码型模板：`ContinuationPrompt.cs`、`BudgetLimitPrompt.cs`、`CompactPrompt.cs`

这意味着你后面必须明确：

- 哪些是“可管理资产”
- 哪些是“运行时内核规则”

如果你什么都暴露给前端编辑，系统会很快失控。

## 3. 我建议你怎么定义“完整提示词管理”

完整，不是“大而全”，而是边界清楚。

我建议第一阶段把提示词管理定义为四层：

### 3.1 Catalog 层

系统自动发现、只读展示的能力目录。

包括：

- Base Prompt 来源
- Prompt Modules
- Skills
- Tools
- MCP Servers / MCP Capabilities

这层的职责是：**告诉用户系统里有什么可用资产。**

### 3.2 Profile 层

用户可编辑的提示词配置方案。

一个 profile 应该至少包含：

- `id`
- `name`
- `description`
- `basePromptOverride`
- `enabledPromptModules`
- `disabledPromptModules`
- `enabledSkills`
- `disabledSkills`
- `toolExposureOverrides`
- `mcpServerOverrides`
- `moduleOrder`
- `notes`

这层的职责是：**定义“这类对话该怎么装配上下文”。**

### 3.3 Session Binding 层

会话绑定哪个 profile，以及会话级覆盖。

至少包含：

- `sessionId`
- `profileId`
- `sessionPromptNote`
- `temporaryOverrides`

这层的职责是：**把 profile 真正落到一次对话上。**

### 3.4 Preview / Explain 层

这个是很多人会偷懒不做，但你这里必须做。

至少能看到：

- 本 profile 最终启用了哪些 module / skill / tool
- system prompt 预览
- 预算估算
- 本轮被裁掉了什么

这层的职责是：**让提示词管理可解释，不是玄学。**

## 4. 第一阶段边界，必须收住

别上来就想着让前端在线改 `SKILL.md`、改 `Prompts/*.md`、改所有代码模板。那不是雄心，是作死。

### 4.1 第一阶段建议纳入 GUI 管理的

- base prompt 覆盖文本
- prompt module 启停与排序
- skill 启停
- tool 暴露策略覆盖
- MCP server 启停覆盖
- session 绑定 profile
- 组装预览

### 4.2 第一阶段不要纳入 GUI 直接编辑的

- `SKILL.md` 正文文件
- `references/`、`scripts/`、`assets/`
- `ContinuationPrompt.cs` / `CompactPrompt.cs` 这类内核模板
- 任意代码生成式 prompt patch

换句话说：

**第一阶段管理“编排配置”，不要管理“底层资产源码”。**

这才是稳的。

## 5. 目标架构

## 5.1 后端核心模型

建议新增这些核心对象：

```csharp
public sealed class PromptCatalogSnapshot
{
    public required string BasePrompt { get; init; }
    public required IReadOnlyList<PromptModuleDefinition> PromptModules { get; init; }
    public required IReadOnlyList<SkillDefinition> Skills { get; init; }
    public required IReadOnlyList<CapabilityDescriptor> Tools { get; init; }
    public required IReadOnlyList<CapabilityDescriptor> McpCapabilities { get; init; }
}

public sealed class PromptProfile
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public string? BasePromptOverride { get; init; }
    public List<string> EnabledPromptModules { get; init; } = [];
    public List<string> DisabledPromptModules { get; init; } = [];
    public List<string> EnabledSkills { get; init; } = [];
    public List<string> DisabledSkills { get; init; } = [];
    public Dictionary<string, string> ToolExposureOverrides { get; init; } = new();
    public Dictionary<string, bool> McpServerOverrides { get; init; } = new();
    public List<string> ModuleOrder { get; init; } = [];
    public string Notes { get; init; } = "";
}

public sealed class SessionPromptBinding
{
    public required string SessionId { get; init; }
    public required string ProfileId { get; init; }
    public string? SessionPromptNote { get; init; }
}

public sealed class PromptAssemblyPreview
{
    public required string ProfileId { get; init; }
    public required string FinalSystemPrompt { get; init; }
    public required IReadOnlyList<string> ActiveModules { get; init; }
    public required IReadOnlyList<string> ActiveSkills { get; init; }
    public required IReadOnlyList<string> ActiveTools { get; init; }
    public required ContextBudgetReport BudgetReport { get; init; }
}
```

### 5.2 数据来源分层

我建议你定死这条规则：

- 文件系统发现出来的 `Skills/`、`Prompts/`、Tools、MCP 是 **Catalog**
- Desktop 改的是 **Profile**
- Session 用的是 **Binding**

不要让 GUI 第一阶段直接反写 `SKILL.md`。

这是我给你的一个明显超出你当前思考框架的建议：  
**把“资产编辑”和“装配管理”强行拆开。**

不拆开，你后面一定会被版本漂移、多人协作、热更新冲突狠狠干一顿。

### 5.3 持久化建议

第一阶段不必上复杂数据库设计，建议：

- `PromptProfiles` 独立 JSON 文件或独立 sqlite 表
- `SessionPromptBinding` 放入现有 `Session` 持久化结构

推荐优先级：

1. `PromptProfiles` 用 JSON 文件
2. `SessionPromptBinding` 写进 `SessionDto`

原因很简单：

- profile 是配置资产，天然适合导入导出
- session binding 是会话状态，天然跟 session 走

## 6. 后端 API 方案

当前 [SessionApi.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw.Web/Endpoints/SessionApi.cs) 不够用，建议新增一组独立 API：

### 6.1 Catalog API

- `GET /api/prompt-management/catalog`
  - 返回 base prompt、prompt modules、skills、tools、mcp capabilities

### 6.2 Profile API

- `GET /api/prompt-management/profiles`
- `POST /api/prompt-management/profiles`
- `GET /api/prompt-management/profiles/{id}`
- `PUT /api/prompt-management/profiles/{id}`
- `DELETE /api/prompt-management/profiles/{id}`

### 6.3 Preview API

- `POST /api/prompt-management/profiles/{id}/preview`
  - 输入：可选 message / sessionId
  - 输出：最终 system prompt、激活项、预算报告

### 6.4 Session Binding API

- `GET /api/prompt-management/sessions/{id}/binding`
- `PUT /api/prompt-management/sessions/{id}/binding`

### 6.5 Reload API

- `POST /api/prompt-management/reload`
  - 重新扫描 `Skills/` 与 `Prompts/`

## 7. 后端运行时改造点

### 7.1 `TurnContextRequest` 要带 profile 信息

建议增加：

- `ProfileId`
- `SessionPromptNote`
- `ManualModuleOverrides`

### 7.2 `TurnContextAssembler` 要接入 profile

现在它还是：

- 从 catalog 里选 skill
- 选 tool
- 所有 prompt modules 直接进来

这不够。

建议改成：

1. 读取 session binding
2. 加载 profile
3. 基于 profile 过滤 modules / skills / tools / mcp
4. 再做 turn-level selection
5. 输出 preview 与 plan

### 7.3 `SkillPromptBuilder` 要降级为纯构建器

它不该再负责“决定用什么”，只负责“按已选结果构建最终文本”。

也就是：

- 选择逻辑归 `PromptProfileService + TurnContextAssembler`
- 拼接逻辑留在 `SkillPromptBuilder`

### 7.4 聊天入口要停止接受前端拼好的 skill 正文

这是强制项。

`/api/chat/stream` 接收的必须是：

- 纯用户消息
- sessionId
- 可选 profileId

不能再让前端把 skill 正文拼进 `Message` 字段。

不然你整个后端编排层就是摆设。

## 8. Desktop 前端方案

### 8.1 入口建议

Desktop 现在结构比较清楚：

- Sidebar 有导航
- MainPanel 有主工作区
- WorkspaceOverlays 有 Drawer/Modal 承载能力

第一阶段我建议新增一个 Drawer：

- `prompt-studio`

而不是新开一个庞杂页面。

原因：

- 你的主工作区已经塞了很多“伪功能页”
- 提示词管理更像配置与预览，不像独立业务场景

### 8.2 前端状态调整

[src/stores/workspace.ts](D:/Job/self/Yubo.AI.Claw.Desktop/src/stores/workspace.ts) 建议新增：

- `activeDrawer: 'settings' | 'skill-store' | 'prompt-studio' | null`
- `selectedPromptProfileId`
- `promptPreviewOpen`

新增一个 `promptManagementStore`，管理：

- catalog
- profiles
- selected profile
- preview
- loading / dirty 状态

### 8.3 UI 结构建议

`Prompt Studio Drawer` 内部分三栏信息，但视觉上可做成上下分区：

1. Profile 区
   - 选择 profile
   - 新建 / 复制 / 删除

2. Assembly 区
   - Base Prompt
   - Prompt Modules 列表与排序
   - Skills 启停
   - Tools / MCP 覆盖

3. Preview 区
   - 最终 prompt 预览
   - 预算统计
   - 激活项列表

### 8.4 New Chat Modal 联动

[WorkspaceOverlays.tsx](D:/Job/self/Yubo.AI.Claw.Desktop/src/components/workspace/WorkspaceOverlays.tsx) 里的 `NewChatModal` 现在只有 mode/model/knowledge。

建议新增：

- `Prompt Profile` 选择器

创建会话时就绑定 profile，别等消息发出去后再补。

### 8.5 Chat 发送逻辑必须改

[src/stores/chat.ts](D:/Job/self/Yubo.AI.Claw.Desktop/src/stores/chat.ts) 里的这段本地 skill 注入逻辑必须删掉：

- 读取本地 enabled skills
- 拼 `[Skill: xxx]\ncontent`
- 拼接到 messageText

替代为：

- 只发用户原始文本
- session 已绑定 profile 就走 session
- 或显式附带 `profileId`

这一步不改，后面全是假的。

## 9. 建议的实现顺序

### Phase 1：补管理模型和 API

- 新增 `PromptProfile`
- 新增 `SessionPromptBinding`
- 新增 `PromptManagementService`
- 新增 catalog / profile / preview / binding API

### Phase 2：接入 TurnContextAssembler

- assembler 支持 profile 过滤与覆盖
- `SkillPromptBuilder` 降为纯拼接器
- preview 输出走同一套组装链路

### Phase 3：Desktop Prompt Studio

- 新增 drawer
- 新增 store + API client
- 新增 new chat profile 选择

### Phase 4：拆除旧脏逻辑

- 删除前端本地 skill 注入消息体
- skill-store 与 prompt-studio 关系重构

### Phase 5：验证

- 后端构建
- Desktop 构建
- 新建 profile
- 绑定 session
- 预览 prompt
- 发消息验证后端实际按 profile 生效

## 10. 我建议你现在就拍板的几件事

### 决策 1

是否接受这条边界：

**第一阶段只管理编排配置，不直接编辑底层 skill 资产文件。**

我强烈建议你接受。

### 决策 2

是否接受前端本地 skill 注入消息体是必须立即删除的脏设计。

这条别犹豫。犹豫就是继续养病灶。

### 决策 3

是否接受 Prompt 管理要覆盖：

- prompt modules
- skills
- tools
- mcp
- session binding

而不是只做 system prompt 文本框。

如果你只想做文本框，那我可以直说：这不叫“完整提示词管理”，这叫玩具设置页。

### 决策 4

是否接受“Catalog 只读、Profile 可编辑、Session 可绑定、Preview 可解释”作为你这个项目的提示词管理核心模型。

这条一旦拍板，后面代码就能稳稳往下走。

## 11. 我的判断

你现在最容易犯的错误，是继续沉迷“再补几个能力点”，比如：

- 再做点 Skill UI
- 再做点 MCP UI
- 再做点 Agent 花活

这些都不解决核心问题。

核心问题只有一个：

**系统里到底是谁，在哪一层，决定了这一轮会把哪些上下文注入给模型。**

这个问题不收口，后面所有“管理”都只是错位操作。

所以我的建议很明确：

下一步不要再发散了，直接按这份文档的第一阶段落地后端 Profile/API，再联动 Desktop。

这才是正路。
