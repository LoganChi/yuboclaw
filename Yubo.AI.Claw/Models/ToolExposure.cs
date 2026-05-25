namespace Yubo.AI.Claw;

/// <summary>
/// 工具暴露级别。控制工具是否对模型可见。
/// </summary>
public enum ToolExposure
{
    /// <summary>默认，完全暴露给模型。</summary>
    Direct,

    /// <summary>按需注入（如 Goal 工具只在 Goal 模式激活时暴露）。</summary>
    OnDemand,

    /// <summary>内部使用，不暴露给模型。</summary>
    Hidden
}
