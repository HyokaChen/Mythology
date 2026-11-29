using System.ComponentModel;
using Core.Data;
using Core.Shared;
using Core.Tools;

namespace Plugins.NovelTools.Tools;

/// <summary>
/// 完结归档：创建最终分支快照 + 归档清单；只记录，不自动恢复/发布/改稿。
/// </summary>
public sealed class ArchiveNovelTool(INovelStore store)
    : AgentTool<ArchiveNovelParams, ArchiveNovelDetails>
{
    public override string Name => "archive_novel";
    public override string Label => "完结归档";
    public override string Description =>
        "检查/创建完结归档：最终快照 + 统计清单；只记录，不自动恢复或发布。action=report/create/verify/audit/history/export。";
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential;
    public override ToolCategory Category => ToolCategory.ChapterManagement;

    public override async Task<AgentToolResult<ArchiveNovelDetails>> ExecuteAsync(
        string toolCallId,
        ArchiveNovelParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<ArchiveNovelDetails>>? onProgress = null
    )
    {
        ThrowIfCancelled(ct);
        if (string.IsNullOrWhiteSpace(args.NovelId))
            return Error("archive_novel 需要 novel-id");
        return args.Action.Trim().ToLowerInvariant() switch
        {
            "report" or "" => await ReportAsync(args, ct),
            "create" => await CreateAsync(args, ct),
            "verify" => await VerifyAsync(args, ct),
            "audit" => await AuditAsync(args, ct),
            "history" => await HistoryAsync(args, ct),
            "export" => await ExportAsync(args, ct),
            _ => Error($"未知操作: {args.Action}。支持: report/create/verify/audit/history/export"),
        };
    }

    private async Task<AgentToolResult<ArchiveNovelDetails>> ReportAsync(
        ArchiveNovelParams args,
        CancellationToken ct
    )
    {
        var novel = await store.GetNovel(args.NovelId, ct);
        if (novel is null)
            return Error($"小说 {args.NovelId} 不存在");
        var manifest = await store.GetNovelArchiveManifestAsync(args.NovelId, ct);
        var tasks = await store.GetRevisionTasksAsync(args.NovelId, ct);
        var feedback = (await store.GetReaderFeedbackAsync(args.NovelId, ct)).LatestPerChapter();
        var openTasks = tasks.Count(task =>
            task.Status is RevisionTaskStatus.Open or RevisionTaskStatus.InProgress
        );
        var issues = new List<string>();
        if (manifest is not null)
        {
            var snapshot = await store.GetNovelSnapshotAsync(args.NovelId, manifest.SnapshotId, ct);
            issues = AuditManifest(manifest, snapshot);
        }
        var text = manifest is null
            ? $"尚未归档：{novel.Title}，{novel.Chapters.Count} 章，"
                + $"{novel.Chapters.Sum(chapter => chapter.Content.Length)} 字；"
                + $"未完成修订 {openTasks}。用 action=create 创建只读归档。"
            : $"已归档：{manifest.Title}（{manifest.ArchivedAt:yyyy-MM-dd HH:mm}）；"
                + $"快照 {manifest.SnapshotId}；{manifest.ChapterCount} 章/"
                + $"{manifest.TotalWords} 字；反馈覆盖 {manifest.FeedbackChapters} 章；"
                + $"{FormatAudit(issues)}。";
        return Ok(
            text + "\n归档不会自动恢复/发布/改稿。",
            new ArchiveNovelDetails
            {
                Action = "report",
                Archived = manifest is not null,
                SnapshotId = manifest?.SnapshotId ?? "",
                ChapterCount = manifest?.ChapterCount ?? novel.Chapters.Count,
                FeedbackChapters = manifest?.FeedbackChapters ?? feedback.Count,
                OpenRevisionTasks = manifest?.OpenRevisionTasks ?? openTasks,
                Consistent = issues.Count == 0,
                IssueCount = issues.Count,
            }
        );
    }

    /// <summary>只读校验当前稿是否偏离归档快照；不恢复、不覆盖。</summary>
    private async Task<AgentToolResult<ArchiveNovelDetails>> VerifyAsync(
        ArchiveNovelParams args,
        CancellationToken ct
    )
    {
        var manifest = await store.GetNovelArchiveManifestAsync(args.NovelId, ct);
        if (manifest is null)
            return Error("尚未归档；先 action=create。");
        var archived = await store.GetNovelSnapshotAsync(args.NovelId, manifest.SnapshotId, ct);
        if (archived is null)
            return Error($"归档快照 {manifest.SnapshotId} 不存在");
        var novel = await store.GetNovel(args.NovelId, ct);
        if (novel is null)
            return Error($"小说 {args.NovelId} 不存在");
        var volumes = await store.GetVolumes(args.NovelId, ct);
        var current = new NovelSnapshot(
            "current",
            args.NovelId,
            "当前",
            DateTimeOffset.UtcNow,
            novel,
            volumes
        );
        var diff = SaveSnapshotTool.BuildDiff(archived, current);
        var changed = !diff.Contains("无差异", StringComparison.Ordinal);
        var issues = AuditManifest(manifest, archived);
        return Ok(
            changed
                ? $"归档校验：当前稿已偏离归档快照（只读比较，不恢复）：\n{diff}\n"
                    + FormatAudit(issues)
                : $"归档校验：当前稿与归档快照一致。\n{FormatAudit(issues)}",
            new ArchiveNovelDetails
            {
                Action = "verify",
                Archived = true,
                Changed = changed,
                SnapshotId = manifest.SnapshotId,
                ChapterCount = manifest.ChapterCount,
                Consistent = issues.Count == 0,
                IssueCount = issues.Count,
            }
        );
    }

    /// <summary>只读检查归档清单与归档快照是否一致；不修复、不重建。</summary>
    private async Task<AgentToolResult<ArchiveNovelDetails>> AuditAsync(
        ArchiveNovelParams args,
        CancellationToken ct
    )
    {
        var manifest = await store.GetNovelArchiveManifestAsync(args.NovelId, ct);
        if (manifest is null)
            return Error("尚未归档；先 action=create。");
        var snapshot = await store.GetNovelSnapshotAsync(args.NovelId, manifest.SnapshotId, ct);
        var issues = AuditManifest(manifest, snapshot);
        return Ok(
            issues.Count == 0
                ? $"归档一致性：正常（快照 {manifest.SnapshotId}，"
                    + $"{manifest.ChapterCount} 章 / {manifest.TotalWords} 字）。"
                : $"归档一致性：{issues.Count} 项异常（只读，不修复）：\n"
                    + string.Join("\n", issues.Select(issue => $"- {issue}")),
            new ArchiveNovelDetails
            {
                Action = "audit",
                Archived = true,
                SnapshotId = manifest.SnapshotId,
                ChapterCount = manifest.ChapterCount,
                FeedbackChapters = manifest.FeedbackChapters,
                OpenRevisionTasks = manifest.OpenRevisionTasks,
                Consistent = issues.Count == 0,
                IssueCount = issues.Count,
            }
        );
    }

    /// <summary>列出所有归档快照；旧归档版本不会被 prune 清理。</summary>
    private async Task<AgentToolResult<ArchiveNovelDetails>> HistoryAsync(
        ArchiveNovelParams args,
        CancellationToken ct
    )
    {
        var manifest = await store.GetNovelArchiveManifestAsync(args.NovelId, ct);
        var archives = (await store.GetNovelSnapshotsAsync(args.NovelId, ct))
            .Where(snapshot => snapshot.Label.StartsWith("archive:", StringComparison.Ordinal))
            .OrderByDescending(snapshot => snapshot.CreatedAt)
            .ToList();
        if (archives.Count == 0)
            return Ok(
                "暂无归档快照。用 action=create 创建只读归档。",
                new ArchiveNovelDetails { Action = "history", SnapshotCount = 0 }
            );
        var lines = archives.Select(snapshot =>
            $"- #{snapshot.Id} | {snapshot.Label} | {snapshot.CreatedAt:yyyy-MM-dd HH:mm} | "
            + $"{snapshot.ChapterCount}章/{snapshot.TotalWords}字"
            + (
                string.Equals(snapshot.Id, manifest?.SnapshotId, StringComparison.Ordinal)
                    ? " | 当前清单"
                    : " | 历史"
            )
        );
        return Ok(
            "归档快照历史（旧版本不会被 prune 清理）：\n" + string.Join("\n", lines),
            new ArchiveNovelDetails
            {
                Action = "history",
                Archived = manifest is not null,
                SnapshotId = manifest?.SnapshotId ?? "",
                SnapshotCount = archives.Count,
                ChapterCount = manifest?.ChapterCount ?? 0,
                FeedbackChapters = manifest?.FeedbackChapters ?? 0,
                OpenRevisionTasks = manifest?.OpenRevisionTasks ?? 0,
            }
        );
    }

    private static List<string> AuditManifest(
        NovelArchiveManifest manifest,
        NovelSnapshot? snapshot
    )
    {
        var issues = new List<string>();
        if (snapshot is null)
        {
            issues.Add("归档快照不存在");
            return issues;
        }
        if (!string.Equals(snapshot.NovelId, manifest.NovelId, StringComparison.Ordinal))
            issues.Add("快照 novelId 与清单不一致");
        if (!string.Equals(snapshot.Novel.Title, manifest.Title, StringComparison.Ordinal))
            issues.Add("快照标题与清单不一致");
        if (
            !string.Equals(
                snapshot.Novel.CompletionStatus,
                manifest.CompletionStatus,
                StringComparison.Ordinal
            )
        )
            issues.Add("快照完成状态与清单不一致");
        var chapterCount = snapshot.Novel.Chapters.Count;
        if (chapterCount != manifest.ChapterCount)
            issues.Add($"快照章节数 {chapterCount} ≠ 清单 {manifest.ChapterCount}");
        var totalWords = snapshot.Novel.Chapters.Sum(chapter => chapter.Content.Length);
        if (totalWords != manifest.TotalWords)
            issues.Add($"快照字数 {totalWords} ≠ 清单 {manifest.TotalWords}");
        return issues;
    }

    private static string FormatAudit(IReadOnlyList<string> issues) =>
        issues.Count == 0
            ? "归档一致性：正常"
            : $"归档一致性：{issues.Count} 项异常（{string.Join("；", issues)}）";

    /// <summary>生成作者可读的 Markdown 归档报告；只读归档快照，只写 archive/report.md。</summary>
    private async Task<AgentToolResult<ArchiveNovelDetails>> ExportAsync(
        ArchiveNovelParams args,
        CancellationToken ct
    )
    {
        var requestedSnapshotId = args.SnapshotId?.Trim() ?? "";
        var manifest = await store.GetNovelArchiveManifestAsync(args.NovelId, ct);
        var snapshotId =
            requestedSnapshotId.Length > 0 ? requestedSnapshotId : manifest?.SnapshotId ?? "";
        if (snapshotId.Length == 0)
            return Error("尚未归档；先 action=create。");
        var archived = await store.GetNovelSnapshotAsync(args.NovelId, snapshotId, ct);
        if (archived is null)
            return Error($"归档快照 {snapshotId} 不存在");
        var isCurrent = string.Equals(snapshotId, manifest?.SnapshotId, StringComparison.Ordinal);
        // 报告只读归档快照；归档后的当前稿/反馈/任务变化不得混入。
        var issues = isCurrent ? AuditManifest(manifest!, archived) : [];
        var novel = archived.Novel;
        var md = new System.Text.StringBuilder();
        md.AppendLine($"# {novel.Title} 归档报告");
        md.AppendLine();
        if (isCurrent)
        {
            md.AppendLine($"- 归档时间: {manifest!.ArchivedAt:yyyy-MM-dd HH:mm}");
            md.AppendLine($"- 完成状态: {manifest.CompletionStatus}");
            md.AppendLine($"- 归档快照: {manifest.SnapshotId}（{archived.Label}）");
            md.AppendLine($"- 章节/字数: {manifest.ChapterCount} / {manifest.TotalWords}");
            md.AppendLine(
                $"- 归档时反馈覆盖: {manifest.FeedbackChapters} 章；整体完成率 "
                    + $"{(manifest.OverallCompletionRate * 100).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)}%"
            );
            md.AppendLine($"- 归档时未完成修订任务: {manifest.OpenRevisionTasks}");
            md.AppendLine($"- {FormatAudit(issues)}");
        }
        else
        {
            md.AppendLine($"- 快照时间: {archived.CreatedAt:yyyy-MM-dd HH:mm}");
            md.AppendLine($"- 快照标签: {archived.Label}");
            md.AppendLine($"- 完成状态: {novel.CompletionStatus}");
            md.AppendLine(
                $"- 章节/字数: {novel.Chapters.Count} / {archived.Novel.Chapters.Sum(chapter => chapter.Content.Length)}"
            );
            md.AppendLine("- 历史归档快照：无当前清单统计");
        }
        md.AppendLine();
        md.AppendLine("## 创作意图");
        md.AppendLine();
        AppendField(md, "一句话/立意", novel.Premise);
        AppendField(md, "题材承诺", novel.GenrePromise);
        AppendField(md, "总纲", novel.Outline);
        if (novel.CoreSparks.Count > 0)
            md.AppendLine("- 核心高能: " + string.Join("；", novel.CoreSparks));
        if (novel.MustKeep.Count > 0)
            md.AppendLine("- 必须保留: " + string.Join("；", novel.MustKeep));
        if (archived.Volumes.Count > 0)
        {
            md.AppendLine();
            md.AppendLine("## 卷");
            md.AppendLine();
            foreach (var volume in archived.Volumes)
                md.AppendLine($"- {volume.Name}: {Escape(volume.Goal)}");
        }
        md.AppendLine();
        md.AppendLine("## 章节");
        md.AppendLine();
        md.AppendLine("| # | 标题 | 状态 | 字数 | 细纲 | 追读落点 |");
        md.AppendLine("|---:|---|---|---:|---|---|");
        foreach (var chapter in novel.Chapters.OrderBy(chapter => chapter.Order))
        {
            md.AppendLine(
                $"| {chapter.Order} | {Escape(chapter.Title)} | {chapter.Status} | "
                    + $"{chapter.Content.Length} | {Escape(chapter.Summary)} | "
                    + $"{Escape(chapter.Retention)} |"
            );
        }
        var activePlotlines = novel
            .Plotlines.Where(plotline =>
                plotline.Status == PlotlineStatus.Active
                && string.IsNullOrWhiteSpace(plotline.ResolvedAtChapterId)
            )
            .ToList();
        if (activePlotlines.Count > 0)
        {
            md.AppendLine();
            md.AppendLine("## 活跃未解决情节线");
            md.AppendLine();
            foreach (var plotline in activePlotlines)
                md.AppendLine($"- {plotline.Name}");
        }
        md.AppendLine();
        md.AppendLine(
            isCurrent
                ? "> 本报告只读归档快照与归档清单；不会自动发布或改稿。"
                : "> 本报告只读历史归档快照；不会自动发布或改稿。"
        );
        var reportPath = isCurrent
            ? "archive/report.md"
            : $"archive/report-{SafeFileToken(snapshotId)}.md";

        await store.SaveNovelArchiveReportAsync(args.NovelId, md.ToString(), reportPath, ct);
        return Ok(
            $"归档报告已写入 {reportPath}（{md.Length} 字符，快照 {snapshotId}）。",
            new ArchiveNovelDetails
            {
                Action = "export",
                Archived = true,
                SnapshotId = snapshotId,
                Historical = !isCurrent,
                ChapterCount = isCurrent ? manifest!.ChapterCount : novel.Chapters.Count,
                FeedbackChapters = isCurrent ? manifest!.FeedbackChapters : 0,
                OpenRevisionTasks = isCurrent ? manifest!.OpenRevisionTasks : 0,
                ReportPath = reportPath,
                Consistent = isCurrent ? issues.Count == 0 : true,
                IssueCount = isCurrent ? issues.Count : 0,
            }
        );
    }

    private static string SafeFileToken(string value)
    {
        var token = string.Concat(value.Where(char.IsLetterOrDigit));
        if (token.Length == 0)
            return "snapshot";
        return token.Length <= 32 ? token : token[..32];
    }

    private static void AppendField(System.Text.StringBuilder md, string label, string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            md.AppendLine($"- {label}: {value.ReplaceLineEndings(" ")}");
    }

    private static string Escape(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? ""
            : value.ReplaceLineEndings(" ").Replace("|", "\\|", StringComparison.Ordinal);

    private async Task<AgentToolResult<ArchiveNovelDetails>> CreateAsync(
        ArchiveNovelParams args,
        CancellationToken ct
    )
    {
        var novel = await store.GetNovel(args.NovelId, ct);
        if (novel is null)
            return Error($"小说 {args.NovelId} 不存在");
        var volumes = await store.GetVolumes(args.NovelId, ct);
        var tasks = await store.GetRevisionTasksAsync(args.NovelId, ct);
        var feedback = (await store.GetReaderFeedbackAsync(args.NovelId, ct)).LatestPerChapter();
        var openTasks = tasks.Count(task =>
            task.Status is RevisionTaskStatus.Open or RevisionTaskStatus.InProgress
        );
        var totalReads = feedback.Sum(item => item.Reads);
        var totalCompleted = feedback.Sum(item => item.CompletedReads);
        var overallRate = totalReads > 0 ? (double)totalCompleted / totalReads : 0;
        var now = DateTimeOffset.UtcNow;
        var snapshot = new NovelSnapshot(
            Guid.NewGuid().ToString("N")[..12],
            args.NovelId,
            $"archive:{now:yyyyMMdd-HHmmss}",
            now,
            novel,
            volumes
        );
        await store.SaveNovelSnapshotAsync(snapshot, ct);
        var manifest = new NovelArchiveManifest(
            Guid.NewGuid().ToString("N")[..12],
            args.NovelId,
            novel.Title,
            novel.CompletionStatus,
            snapshot.Id,
            now,
            novel.Chapters.Count,
            novel.Chapters.Sum(chapter => chapter.Content.Length),
            feedback.Count,
            overallRate,
            openTasks
        );
        await store.SaveNovelArchiveManifestAsync(args.NovelId, manifest, ct);
        return Ok(
            $"已归档「{novel.Title}」：快照 {snapshot.Id}，"
                + $"清单 {manifest.Id}，{manifest.ChapterCount} 章/{manifest.TotalWords} 字。"
                + "只记录，不自动恢复/发布/改稿。",
            new ArchiveNovelDetails
            {
                Action = "create",
                Archived = true,
                SnapshotId = snapshot.Id,
                ChapterCount = manifest.ChapterCount,
                FeedbackChapters = manifest.FeedbackChapters,
                OpenRevisionTasks = openTasks,
            }
        );
    }

    private static AgentToolResult<ArchiveNovelDetails> Ok(
        string text,
        ArchiveNovelDetails details
    ) => new() { Content = [new TextContent(text)], Details = details };

    private static AgentToolResult<ArchiveNovelDetails> Error(string message) =>
        new() { Content = [new TextContent(message)], IsError = true };
}

public sealed record ArchiveNovelParams
{
    [Description(
        "操作: report（检查）/ create（创建归档）/ verify（只读比对当前稿）/ audit（只读检查清单与快照一致性）/ history（归档快照历史）/ export（只读归档快照导出 Markdown，可带 snapshot-id）"
    )]
    public string Action { get; init; } = "report";

    [Description("小说项目ID")]
    public string NovelId { get; init; } = "";

    [Description("可选：导出指定归档快照；历史快照写入独立的 report-<id>.md")]
    public string? SnapshotId { get; init; }
}

public sealed record ArchiveNovelDetails
{
    public string Action { get; init; } = "report";
    public bool Archived { get; init; }
    public bool Changed { get; init; }
    public string SnapshotId { get; init; } = "";
    public int ChapterCount { get; init; }
    public int FeedbackChapters { get; init; }
    public int OpenRevisionTasks { get; init; }
    public string ReportPath { get; init; } = "";
    public bool Consistent { get; init; } = true;
    public int IssueCount { get; init; }
    public int SnapshotCount { get; init; }
    public bool Historical { get; init; }
}
