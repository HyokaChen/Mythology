namespace Core.Agent;

/// <summary>
/// 系统切断后的自动接续策略（Host 用它决定：要不要不再等用户、直接把上一任务接着做）。
///
/// 只在**系统切断**后自动接续：被迫换页（接近上限 threshold / 溢出恢复 overflow），或循环以
/// 可恢复原因停止（输出截断 / 空回合 / 只有推理没有回答）。系统切断时模型很可能被迫草草收尾，
/// 任务并没真做完。模型主动 new_context、稳定性触发、上下文窗口触达与模型自然收尾属模型或
/// 用户自己的决定，不代它继续。
///
/// 注：这不是 Codex 语义（Codex 的 new_context 无参数、无自动交接），是本仓的产品化增强：
/// 让"任务做完没做完"由模型在新页自行判断，而不是甩给用户再说一句「继续」。
/// </summary>
public static class ContextRollPolicy
{
    /// <summary>同一条用户消息下最多自动接续次数（防无界消耗：模型持续接不上也不会刷爆预算）。</summary>
    public const int MaxAutoContinuesPerUserMessage = 2;

    /// <summary>该换页原因是否属于「系统被迫切断」。</summary>
    public static bool IsForcedRoll(string? rollReason) => rollReason is "threshold" or "overflow";

    /// <summary>是否应在 run 边界换页之后自动接续（Host 调 agent.Continue，不追加用户消息）。</summary>
    public static bool ShouldAutoContinue(string? rollReason, int usedCount) =>
        IsForcedRoll(rollReason) && usedCount < MaxAutoContinuesPerUserMessage;

    /// <summary>
    /// 是否属于可由 Host 自动接续的「系统切断」停止码。
    /// 上下文窗口触达（context_window_exceeded）要交给溢出恢复路径；稳定性触发要用户介入；
    /// tool_calls_not_continued 是循环不变量诊断，不能保证工具结果已完整落盘。
    /// </summary>
    public static bool IsRecoverableStop(string? stopCode) =>
        stopCode is "output_truncated" or "empty_turn" or "reasoning_without_answer";

    /// <summary>
    /// 是否应在循环以可恢复原因停止后自动接续（Host 调 agent.Continue，不追加用户消息）。
    /// 次数与被迫换页共享同一份每用户消息预算。
    /// </summary>
    public static bool ShouldAutoContinueAfterStop(string? stopCode, int usedCount) =>
        IsRecoverableStop(stopCode) && usedCount < MaxAutoContinuesPerUserMessage;
}
