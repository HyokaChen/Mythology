using Microsoft.Extensions.Logging;

namespace CloudDiagnosis;

/// <summary>
/// 云端诊断流程的结构化日志。只记录 ID、规模、状态、耗时与计数，
/// 不记录正文、prompt、API Key 或原始响应。
/// </summary>
internal static partial class CloudDiagnosisLogs
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "诊断决策 novel={NovelId} chapter={ChapterId} run={ShouldRun} deep={DeepCheck} hits={Hits}"
    )]
    public static partial void Decision(
        ILogger logger,
        string novelId,
        string chapterId,
        bool shouldRun,
        bool deepCheck,
        string hits
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "检查开始 capability={Capability} novel={NovelId} chapter={ChapterId} depth={Depth} chapters={ChapterCount} chars={CharacterCount}"
    )]
    public static partial void CheckStarted(
        ILogger logger,
        string capability,
        string novelId,
        string chapterId,
        string depth,
        int chapterCount,
        int characterCount
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "检查完成 capability={Capability} novel={NovelId} chapter={ChapterId} score={Score} findings={FindingCount} action={Action} durationMs={DurationMs:F1}"
    )]
    public static partial void CheckCompleted(
        ILogger logger,
        string capability,
        string novelId,
        string chapterId,
        double? score,
        int findingCount,
        string action,
        double durationMs
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "检查失败 capability={Capability} novel={NovelId} chapter={ChapterId} errorCode={ErrorCode} durationMs={DurationMs:F1}"
    )]
    public static partial void CheckFailed(
        ILogger logger,
        string capability,
        string novelId,
        string chapterId,
        string errorCode,
        double durationMs
    );

    [LoggerMessage(Level = LogLevel.Warning, Message = "检查降级 reason={Reason}")]
    public static partial void CheckDegraded(ILogger logger, string reason);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "自动实体检查触发 tool={ToolName} novel={NovelId}"
    )]
    public static partial void AutoCheckTriggered(ILogger logger, string toolName, string novelId);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "自动实体检查目标 tool={ToolName} level={Level} volume={VolumeId} chapter={ChapterId}"
    )]
    public static partial void AutoCheckTarget(
        ILogger logger,
        string toolName,
        string level,
        string? volumeId,
        string? chapterId
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "自动实体检查完成 tool={ToolName} injectedChars={InjectedChars} durationMs={DurationMs:F1}"
    )]
    public static partial void AutoCheckCompleted(
        ILogger logger,
        string toolName,
        int injectedChars,
        double durationMs
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "自动实体检查跳过 tool={ToolName} reason={Reason}"
    )]
    public static partial void AutoCheckSkipped(ILogger logger, string toolName, string reason);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "自动实体检查失败 tool={ToolName} error={Error}"
    )]
    public static partial void AutoCheckFailed(ILogger logger, string toolName, string error);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "素材预取开始 novel={NovelId} chapter={ChapterId} limit={Limit} maxChars={MaxChars} ontologyDeltas={OntologyDeltaCount}"
    )]
    public static partial void HintStarted(
        ILogger logger,
        string novelId,
        string chapterId,
        int limit,
        int maxChars,
        int ontologyDeltaCount
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "素材预取完成 novel={NovelId} chapter={ChapterId} status={Status} hits={HitCount} promptChars={PromptChars} durationMs={DurationMs:F1}"
    )]
    public static partial void HintCompleted(
        ILogger logger,
        string novelId,
        string chapterId,
        string status,
        int hitCount,
        int promptChars,
        double durationMs
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "素材预取跳过 novel={NovelId} chapter={ChapterId} reason={Reason}"
    )]
    public static partial void HintSkipped(
        ILogger logger,
        string novelId,
        string chapterId,
        string reason
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "素材预取失败 novel={NovelId} chapter={ChapterId} error={Error} durationMs={DurationMs:F1}"
    )]
    public static partial void HintFailed(
        ILogger logger,
        string novelId,
        string chapterId,
        string error,
        double durationMs
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "去AI味检查跳过 novel={NovelId} chapter={ChapterId} reason={Reason}"
    )]
    public static partial void HumanizerSkipped(
        ILogger logger,
        string novelId,
        string chapterId,
        string reason
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "去AI味检查开始 novel={NovelId} chapter={ChapterId} pass={PassNumber}"
    )]
    public static partial void HumanizerStarted(
        ILogger logger,
        string novelId,
        string chapterId,
        int passNumber
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "去AI味检查完成 novel={NovelId} chapter={ChapterId} pass={PassNumber} findings={FindingCount} action={Action} durationMs={DurationMs:F1}"
    )]
    public static partial void HumanizerCompleted(
        ILogger logger,
        string novelId,
        string chapterId,
        int passNumber,
        int findingCount,
        string action,
        double durationMs
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "去AI味检查失败 novel={NovelId} chapter={ChapterId} error={Error}"
    )]
    public static partial void HumanizerFailed(
        ILogger logger,
        string novelId,
        string chapterId,
        string error
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "写作钩子开始 tool={ToolName} novel={NovelId} chapter={ChapterId}"
    )]
    public static partial void WritingFlowStarted(
        ILogger logger,
        string toolName,
        string novelId,
        string chapterId
    );
}
