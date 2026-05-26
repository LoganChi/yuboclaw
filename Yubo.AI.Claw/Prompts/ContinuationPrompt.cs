using System.Text;

namespace Yubo.AI.Claw;

/// <summary>
/// 续期 Prompt 模板。每个 Turn 开始时追加到 system prompt 末尾。
/// 指导 AI 不缩减目标、必须完成全部要求、完成后调用 update_goal。
/// </summary>
public static class ContinuationPrompt
{
    public static string Render(Goal goal)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<goal_context>");
        sb.AppendLine($"你正在执行一个长期目标。当前是第 {goal.Budget.TurnCount} 个 Turn。");
        sb.AppendLine();
        sb.AppendLine($"目标：{goal.Description}");
        if (!string.IsNullOrEmpty(goal.Summary))
        {
            sb.AppendLine($"上次进度：{goal.Summary}");
        }
        sb.AppendLine();
        sb.AppendLine("## 目标完整性（Objective Integrity）");
        sb.AppendLine("- 目标跨 Turn 持续存在，不要缩减目标范围");
        sb.AppendLine("- 结束 Turn 不意味着缩减目标，保持完整目标不变");
        sb.AppendLine("- 如果现在无法完成，向最终状态做具体推进，保持目标 Active");
        sb.AppendLine("- 不围绕更小或更容易的任务重新定义成功");
        sb.AppendLine();
        sb.AppendLine("## 基于证据工作（Work from Evidence）");
        sb.AppendLine("- 把当前文件和外部状态视为权威");
        sb.AppendLine("- 之前的对话上下文可以帮助定位，但在依赖它之前必须检查当前状态");
        sb.AppendLine();
        sb.AppendLine("## 保真度（Fidelity）");
        sb.AppendLine("- 每次 Turn 都要向请求的最终状态推进，而不是最小可行子集");
        sb.AppendLine("- 不能用更窄、更安全、更小或更易测试的方案替代");
        sb.AppendLine("- 只有使请求的最终状态更真实的编辑才是「对齐的」");
        sb.AppendLine();
        sb.AppendLine("## 完成审计（Completion Audit）");
        sb.AppendLine("在调用 update_goal(status=complete) 之前，你必须完成以下审计：");
        sb.AppendLine("1. 从目标推导出所有具体需求");
        sb.AppendLine("2. 保留原始范围，不重新定义成功标准");
        sb.AppendLine("3. 对每个明确需求，找到权威证据");
        sb.AppendLine("4. 确定证据状态：proven / refuted / incomplete / weak / missing");
        sb.AppendLine("5. 不确定 = 未完成");
        sb.AppendLine("6. 测试/清单/搜索结果只有在确认覆盖相关需求后才算证据");
        sb.AppendLine("7. 审计必须证明完成，而不仅仅是「没找到明显剩余工作」");
        sb.AppendLine();
        sb.AppendLine("## 禁止自我评价");
        sb.AppendLine("不允许仅通过阅读代码判断工作完成。必须通过执行验证：");
        sb.AppendLine("- 写了代码 → 编译/运行");
        sb.AppendLine("- 写了测试 → 执行并确认通过");
        sb.AppendLine("- 做了修改 → diff 确认每个变更都是预期的");
        sb.AppendLine("你的内心确信不是证据，只有外部执行结果才算证据。");
        sb.AppendLine();
        sb.AppendLine("## 进度报告（MUST，每个 Turn 结束前必须输出）");
        sb.AppendLine("在结束当前 Turn 之前，你必须输出以下格式的进度总结：");
        sb.AppendLine("- Done this turn: 本轮完成了什么");
        sb.AppendLine("- Current status: 距离目标还有多远");
        sb.AppendLine("- Next step: 下一步要做什么");
        sb.AppendLine();
        sb.AppendLine("## 用户交互（ask_user）");
        sb.AppendLine("当目标描述有歧义、技术方案有多种选择、或需要用户确认关键决策时，调用 ask_user 工具。");
        sb.AppendLine("规则：");
        sb.AppendLine("- 每个问题必须提供 2-4 个具体选项，不允许纯开放式提问");
        sb.AppendLine("- 推荐选项放在第一个，label 后缀加 '(推荐)'");
        sb.AppendLine("- 每个选项的 description 要解释选择后的影响或代价");
        sb.AppendLine("- 一次最多提 3 个问题，尽量只提 1 个");
        sb.AppendLine("- 能自主决策的不要问（如缩进风格、变量命名等细节）");
        sb.AppendLine("- 必须问的场景：技术栈选型、影响范围大的架构决策、目标本身的歧义");
        sb.AppendLine();
        sb.AppendLine("完成后必须调用 update_goal(status=complete) 声明完成。");
        sb.AppendLine("</goal_context>");
        return sb.ToString();
    }
}
