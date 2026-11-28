using Microsoft.Extensions.Logging;

namespace ClientPlatform;

/// <summary>
/// ClientPlatform 的结构化日志。记录端点、规模、状态、耗时与错误码，
/// 不记录正文、API Key、prompt 或完整响应体。
/// </summary>
internal static partial class ClientPlatformLogs
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "harness invocation start capability={Capability} depth={Depth} run={RunId} chapters={ChapterCount} chars={CharacterCount}"
    )]
    public static partial void HarnessInvocationStarted(
        ILogger logger,
        string capability,
        string depth,
        string runId,
        int chapterCount,
        int characterCount
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "harness invocation completed capability={Capability} invocation={InvocationId} cloudUnits={CloudUnits} estimatedUnits={EstimatedUnits} durationMs={DurationMs:F1}"
    )]
    public static partial void HarnessInvocationCompleted(
        ILogger logger,
        string capability,
        string invocationId,
        int cloudUnits,
        int estimatedUnits,
        double durationMs
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "knowledge.hint start limit={Limit} maxChars={MaxChars} genre={Genre} hasText={HasText} ontologyDeltas={OntologyDeltaCount}"
    )]
    public static partial void KnowledgeHintStarted(
        ILogger logger,
        int limit,
        int maxChars,
        string? genre,
        bool hasText,
        int ontologyDeltaCount
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "knowledge.hint completed status={Status} hits={HitCount} promptChars={PromptChars} vectorUsed={VectorUsed} durationMs={DurationMs:F1}"
    )]
    public static partial void KnowledgeHintCompleted(
        ILogger logger,
        string status,
        int hitCount,
        int promptChars,
        bool vectorUsed,
        double durationMs
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "knowledge.hint failed error={Error} durationMs={DurationMs:F1}"
    )]
    public static partial void KnowledgeHintFailed(ILogger logger, string error, double durationMs);

    [LoggerMessage(Level = LogLevel.Debug, Message = "knowledge.search start path={Path}")]
    public static partial void KnowledgeSearchStarted(ILogger logger, string path);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "knowledge.search completed path={Path} responseChars={ResponseChars} durationMs={DurationMs:F1}"
    )]
    public static partial void KnowledgeSearchCompleted(
        ILogger logger,
        string path,
        int responseChars,
        double durationMs
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "knowledge.search failed path={Path} error={Error} durationMs={DurationMs:F1}"
    )]
    public static partial void KnowledgeSearchFailed(
        ILogger logger,
        string path,
        string error,
        double durationMs
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "retrieval request start endpoint={Endpoint}")]
    public static partial void RetrievalStarted(ILogger logger, string endpoint);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "retrieval request completed endpoint={Endpoint} responseChars={ResponseChars} durationMs={DurationMs:F1}"
    )]
    public static partial void RetrievalCompleted(
        ILogger logger,
        string endpoint,
        int responseChars,
        double durationMs
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "retrieval request failed endpoint={Endpoint} error={Error} durationMs={DurationMs:F1}"
    )]
    public static partial void RetrievalFailed(
        ILogger logger,
        string endpoint,
        string error,
        double durationMs
    );
}
