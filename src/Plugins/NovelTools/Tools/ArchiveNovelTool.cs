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
        "检查/创建完结归档：最终快照 + 统计清单；只记录，不自动恢复或发布。action=report/create。";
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
            _ => Error($"未知操作: {args.Action}。支持: report/create"),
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
        var text = manifest is null
            ? $"尚未归档：{novel.Title}，{novel.Chapters.Count} 章，"
                + $"{novel.Chapters.Sum(chapter => chapter.Content.Length)} 字；"
                + $"未完成修订 {openTasks}。用 action=create 创建只读归档。"
            : $"已归档：{manifest.Title}（{manifest.ArchivedAt:yyyy-MM-dd HH:mm}）；"
                + $"快照 {manifest.SnapshotId}；{manifest.ChapterCount} 章/"
                + $"{manifest.TotalWords} 字；反馈覆盖 {manifest.FeedbackChapters} 章。";
        return Ok(
            text + "\n归档不会自动恢复/发布/改稿。",
            new ArchiveNovelDetails
            {
                Action = "report",
                Archived = manifest is not null,
                SnapshotId = manifest?.SnapshotId ?? "",
                ChapterCount = novel.Chapters.Count,
                FeedbackChapters = feedback.Count,
                OpenRevisionTasks = openTasks,
            }
        );
    }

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
    [Description("操作: report（检查）/ create（创建归档）")]
    public string Action { get; init; } = "report";

    [Description("小说项目ID")]
    public string NovelId { get; init; } = "";
}

public sealed record ArchiveNovelDetails
{
    public string Action { get; init; } = "report";
    public bool Archived { get; init; }
    public string SnapshotId { get; init; } = "";
    public int ChapterCount { get; init; }
    public int FeedbackChapters { get; init; }
    public int OpenRevisionTasks { get; init; }
}
