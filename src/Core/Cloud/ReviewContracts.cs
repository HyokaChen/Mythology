namespace Core.Cloud;

/// <summary>
/// 评审目标。四类 artifact 共用同一外壳，但规则/分数/证据独立：
/// chapter-content / chapter-outline / volume-outline / book-outline / setting-*。
/// </summary>
public sealed record ReviewTargetInput(
    string Kind,
    string? NovelId = null,
    string? VolumeId = null,
    string? ChapterId = null,
    int? Order = null,
    IReadOnlyList<int>? ChapterRange = null,
    IReadOnlyList<string>? EntityTypes = null,
    IReadOnlyList<string>? EntityIds = null,
    string? SourceKind = null,
    string? SourceChapterId = null
);

/// <summary>大纲评审输入（章节细纲 / 卷纲 / 总纲）。不携带正文。</summary>
public sealed record OutlineReviewInput(
    OutlineBookInput? Book = null,
    OutlineVolumeInput? Volume = null,
    OutlineChapterInput? Chapter = null,
    IReadOnlyList<OutlineVolumeInput>? Volumes = null,
    IReadOnlyList<OutlineChapterInput>? PreviousChapters = null,
    IReadOnlyList<OutlineChapterInput>? NextChapters = null,
    IReadOnlyList<CloudPlotlineInput>? Plotlines = null,
    IReadOnlyList<CloudCharacterInput>? Characters = null
);

public sealed record OutlineBookInput(string? Title = null, string? Outline = null);

public sealed record OutlineVolumeInput(
    string Id,
    int Order,
    string Name,
    string? Summary = null,
    string? Description = null,
    string? Goal = null,
    string? Notes = null,
    IReadOnlyList<string>? PlotlineIds = null,
    IReadOnlyList<string>? CharacterIds = null,
    IReadOnlyList<OutlineChapterInput>? Chapters = null
);

public sealed record OutlineChapterInput(
    string Id,
    int Order,
    string Title,
    string? Summary = null,
    string? Notes = null,
    IReadOnlyList<string>? PlotlineIds = null,
    IReadOnlyList<string>? CharacterIds = null,
    IReadOnlyList<OutlineBeatInput>? Beats = null
);

public sealed record OutlineBeatInput(
    string PlotlineId,
    string Type,
    double Tension = 0.5,
    string? Description = null,
    IReadOnlyList<string>? EntityRefs = null
);

/// <summary>评审行为选项；不进入正文分析器的通用参数。</summary>
public sealed record ReviewOptionsInput(
    string Mode = "audit",
    bool IncludeProposals = false,
    bool IncludePending = true,
    bool IncludeStale = true,
    int MaxEntities = 50,
    bool AutoRepair = false
);

/// <summary>报告 artifact 标识；wire 键与 <see cref="ReviewTargetInput"/> 同源。</summary>
public sealed record ReviewArtifact(
    string Kind,
    string? NovelId = null,
    string? VolumeId = null,
    string? ChapterId = null,
    int? Order = null,
    IReadOnlyList<int>? ChapterRange = null,
    IReadOnlyList<string>? EntityTypes = null,
    string? EntityType = null,
    string? EntityId = null
);

public sealed record ReviewCoverage(
    double? InputCompleteness = null,
    double? EvidenceCoverage = null
);

public sealed record ReviewCounts(
    int Total = 0,
    int High = 0,
    int Medium = 0,
    int Low = 0,
    int Returned = 0,
    int? TextSignalCount = null
);

public sealed record ReviewDimension(
    string Key,
    string Label,
    double? Score = null,
    string? Band = null,
    double? Weight = null,
    double? Confidence = null,
    int? IssueCount = null
);

public sealed record ReviewScorecard(
    IReadOnlyList<ReviewDimension>? Dimensions = null,
    IReadOnlyList<ReviewDimension>? Weakest = null,
    IReadOnlyList<ReviewDimension>? Strongest = null
);

public sealed record ReviewOverview(
    string? Headline = null,
    ReviewCounts? Counts = null,
    string? DominantIssue = null,
    string? StrongestSignal = null
);

public sealed record ReviewGate(
    IReadOnlyList<string>? Blocking = null,
    IReadOnlyList<string>? Warnings = null
);

public sealed record ReviewNextAction(
    string Target,
    string? Tool = null,
    string? Action = null,
    string? Reason = null
);

/// <summary>
/// 设定/大纲变更提案。只提案，不直接写 canon；
/// <see cref="ApplyTool"/> 决定走 record_evolution / edit_entities / manage_volume。
/// </summary>
public sealed record ReviewProposal(
    string ProposalId,
    string Kind,
    ReviewArtifact Artifact,
    string Reason,
    IReadOnlyList<ReviewFieldPatch>? FieldPatches = null,
    ReviewEvidence? Evidence = null,
    double? Confidence = null,
    string? Risk = null,
    bool AutoApply = false,
    bool RequiresAuthor = true,
    string? ApplyTool = null,
    string Status = "proposed",
    string? EntityName = null,
    IReadOnlyDictionary<string, string>? EntityDraft = null,
    string? SourceChapterId = null,
    string? Source = null,
    string? RuleId = null,
    string? RuleVersion = null,
    string? Actor = null,
    IReadOnlyList<string>? EvidenceRefs = null
);

public sealed record ReviewFieldPatch(
    string Field,
    string Operation,
    string? From = null,
    string? To = null
);

/// <summary>结构化证据；所有公开报告只放可读证据，不放内部指标名。</summary>
public sealed record ReviewEvidence(
    string Type,
    string? ChapterId = null,
    int? Order = null,
    int? Paragraph = null,
    string? Quote = null,
    string? Field = null,
    string? Value = null,
    string? Detail = null,
    IReadOnlyList<int>? ChapterOrders = null,
    string? EntityType = null,
    string? EntityId = null,
    string? VolumeId = null
);

/// <summary>自动注入/模型判断使用的紧凑摘要；完整报告仍保留全部可见 findings。</summary>
/// <summary>卷纲/总纲字段修复；由 review_outline 在本地应用。</summary>
public sealed record OutlinePatch(string Field, string Value);

public sealed record ReviewDigest(
    double? Score = null,
    string? ScoreLabel = null,
    string? ScoreStatus = null,
    string? Action = null,
    double? Confidence = null,
    ReviewCounts? Counts = null,
    IReadOnlyList<ReviewDimension>? Weakest = null,
    IReadOnlyList<ReviewDimension>? Strongest = null,
    IReadOnlyList<DiagnosisFinding>? Findings = null,
    IReadOnlyList<string>? Constraints = null
);

/// <summary>素材提示投影；只保留可读命中，不携带内部向量或整篇正文。</summary>
public sealed record ReviewMaterials(
    string Status,
    string? PromptBlock = null,
    IReadOnlyList<ReviewMaterialHit>? Hits = null
);

public sealed record ReviewMaterialHit(
    Guid CardId,
    Guid? DocumentId,
    string Title,
    string Kind,
    string[] Tags,
    string Excerpt,
    string Suggestion,
    double Score,
    string SourceTitle,
    string? SourceUrl,
    IReadOnlyList<Guid>? RelatedCardIds = null,
    IReadOnlyList<string>? MatchedDeltaIds = null
);

/// <summary>9 维题材校准区间的只读投影；unavailable 表示该 profile 尚未达到校准门槛。</summary>
public sealed record ReviewCalibration(
    string ProfileId,
    string ProfileName,
    string Status,
    string? Note,
    IReadOnlyList<ReviewCalibrationRange>? Dimensions = null
);

public sealed record ReviewCalibrationRange(
    string Key,
    string Label,
    double? Lower,
    double? Upper,
    string Status
);
