using Core.Data;

namespace Core.Data;

/// <summary>阶段门禁问题。默认只是“需作者确认”，不自动改写、不硬阻断。</summary>
public sealed record IntentGateIssue(
    string Code,
    string Message,
    string? EntityId = null,
    bool RequiresAuthorConfirmation = true,
    bool Blocks = false
);

/// <summary>阶段转换门禁预览结果。</summary>
public sealed record IntentGateResult(
    NovelStage From,
    NovelStage To,
    IReadOnlyList<IntentGateIssue> Issues
)
{
    public bool HasIssues => Issues.Count > 0;
    public bool HasBlocking => Issues.Any(issue => issue.Blocks);
}

/// <summary>
/// 网文意图账本的本地只读门禁：检查作者意图是否足够支撑下一阶段。
/// 只产生建议/待确认项；不写模型、不改 CoreSpark/MustKeep、不调用云端。
/// </summary>
public static class IntentGate
{
    public static IntentGateResult Evaluate(
        Novel novel,
        IReadOnlyList<Volume> volumes,
        NovelStage from,
        NovelStage to
    )
    {
        if (to is NovelStage.Unspecified || to <= from)
            return new IntentGateResult(from, to, []);

        var issues = new List<IntentGateIssue>();
        if (to >= NovelStage.Premise)
            AddPremiseIssues(novel, issues);
        if (to >= NovelStage.Setup)
            AddSetupIssues(novel, issues);
        if (to >= NovelStage.Outline)
            AddOutlineIssues(volumes, issues);
        if (to >= NovelStage.Draft)
            AddOpeningIssues(novel, issues);
        if (to >= NovelStage.Revision)
            AddRetentionIssues(novel, volumes, issues);

        return new IntentGateResult(from, to, issues);
    }

    /// <summary>黄金三章：前三章都要有细纲梗概与追读/章末落点；不要求三章都堆冲突。</summary>
    public static IReadOnlyList<IntentGateIssue> CheckOpening3(Novel novel)
    {
        var issues = new List<IntentGateIssue>();
        var firstThree = novel.Chapters.OrderBy(chapter => chapter.Order).Take(3).ToList();
        if (firstThree.Count < 3)
        {
            issues.Add(
                new IntentGateIssue(
                    "opening3.chapters",
                    $"黄金三章当前只有 {firstThree.Count} 章；请补齐前三章细纲/追读任务。"
                )
            );
        }

        foreach (var chapter in firstThree)
        {
            if (string.IsNullOrWhiteSpace(chapter.Summary))
            {
                issues.Add(
                    new IntentGateIssue(
                        "opening3.summary",
                        $"第{chapter.Order}章「{chapter.Title}」缺少细纲梗概。",
                        chapter.Id
                    )
                );
            }
            if (string.IsNullOrWhiteSpace(chapter.Retention))
            {
                issues.Add(
                    new IntentGateIssue(
                        "opening3.retention",
                        $"第{chapter.Order}章「{chapter.Title}」缺少追读理由/章末落点。",
                        chapter.Id
                    )
                );
            }
        }
        return issues;
    }

    /// <summary>卷末回收与断章：卷目标、最近章节的 retention。</summary>
    public static IReadOnlyList<IntentGateIssue> CheckRetention(
        Novel novel,
        IReadOnlyList<Volume> volumes
    )
    {
        var issues = new List<IntentGateIssue>();
        foreach (var volume in volumes.OrderBy(volume => volume.Order))
        {
            if (string.IsNullOrWhiteSpace(volume.Goal))
            {
                issues.Add(
                    new IntentGateIssue(
                        "retention.volume-goal",
                        $"第{volume.Order}卷「{volume.Name}」缺少卷目标/核心冲突。",
                        volume.Id
                    )
                );
            }
        }

        var tail = novel.Chapters.OrderByDescending(chapter => chapter.Order).Take(3).ToList();
        foreach (var chapter in tail)
        {
            if (string.IsNullOrWhiteSpace(chapter.Retention))
            {
                issues.Add(
                    new IntentGateIssue(
                        "retention.chapter-hook",
                        $"第{chapter.Order}章「{chapter.Title}」缺少断章/追读落点。",
                        chapter.Id
                    )
                );
            }
        }
        return issues;
    }

    private static void AddPremiseIssues(Novel novel, List<IntentGateIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(novel.Premise))
        {
            issues.Add(
                new IntentGateIssue(
                    "premise.missing",
                    "缺少一句话故事/立意：请写清主角、欲望、阻力、代价、正负价值。"
                )
            );
        }
    }

    private static void AddSetupIssues(Novel novel, List<IntentGateIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(novel.GenrePromise))
        {
            issues.Add(
                new IntentGateIssue(
                    "setup.genre-promise",
                    "缺少题材承诺：请写清频道/品类/目标读者/核心卖点/金手指/代入感/爽点类型。"
                )
            );
        }
        if (novel.CoreSparks.Count == 0)
        {
            issues.Add(
                new IntentGateIssue(
                    "setup.core-sparks",
                    "缺少核心高能画面：至少保留 1 个名场面/情绪瞬间（建议 3–5 个）。"
                )
            );
        }
        else if (novel.CoreSparks.Count < 3)
        {
            issues.Add(
                new IntentGateIssue(
                    "setup.core-sparks-count",
                    $"核心高能画面当前 {novel.CoreSparks.Count} 个；建议补齐到 3–5 个。"
                )
            );
        }

        var protagonist = novel.Characters.FirstOrDefault(character => character.Primary)
            ?? novel.Characters.FirstOrDefault(character =>
                character.Role == CharacterRole.Protagonist
            );
        if (protagonist is null)
        {
            issues.Add(
                new IntentGateIssue("setup.protagonist", "尚未声明主角（Primary 或 Protagonist）。")
            );
        }
        else if (
            string.IsNullOrWhiteSpace(protagonist.Arc)
            && string.IsNullOrWhiteSpace(protagonist.Motivation)
            && string.IsNullOrWhiteSpace(protagonist.Weakness)
        )
        {
            issues.Add(
                new IntentGateIssue(
                    "setup.arc",
                    $"主角「{protagonist.Name}」缺少人物弧线/动机/弱点。",
                    protagonist.Id
                )
            );
        }
    }

    private static void AddOutlineIssues(
        IReadOnlyList<Volume> volumes,
        List<IntentGateIssue> issues
    )
    {
        foreach (var volume in volumes.OrderBy(volume => volume.Order))
        {
            if (string.IsNullOrWhiteSpace(volume.Goal))
            {
                issues.Add(
                    new IntentGateIssue(
                        "outline.volume-goal",
                        $"第{volume.Order}卷「{volume.Name}」缺少卷目标/核心冲突。",
                        volume.Id
                    )
                );
            }
        }
    }

    private static void AddOpeningIssues(Novel novel, List<IntentGateIssue> issues) =>
        issues.AddRange(CheckOpening3(novel));

    private static void AddRetentionIssues(
        Novel novel,
        IReadOnlyList<Volume> volumes,
        List<IntentGateIssue> issues
    ) => issues.AddRange(CheckRetention(novel, volumes));
}
