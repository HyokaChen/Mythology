using System.ComponentModel;
using Core.Data;
using Core.Shared;
using Core.Tools;

namespace Plugins.NovelTools.Tools;

/// <summary>
/// 修订队列：把低留存章节转成作者可见的任务；作者手动 update 状态。
/// 不自动修改正文、不自动选择修订方案。
/// </summary>
public sealed class RevisionQueueTool(INovelStore store)
    : AgentTool<RevisionQueueParams, RevisionQueueDetails>
{
    public override string Name => "revision_queue";
    public override string Label => "修订队列";
    public override string Description =>
        "从已导入的读者留存生成低完成率章节修订任务；支持 list/update，只做任务追踪，不改正文。";
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential;
    public override ToolCategory Category => ToolCategory.ChapterManagement;

    public override async Task<AgentToolResult<RevisionQueueDetails>> ExecuteAsync(
        string toolCallId,
        RevisionQueueParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<RevisionQueueDetails>>? onProgress = null
    )
    {
        ThrowIfCancelled(ct);
        if (string.IsNullOrWhiteSpace(args.NovelId))
            return Error("revision_queue 需要 novel-id");
        return args.Action.Trim().ToLowerInvariant() switch
        {
            "sync" or "" => await SyncAsync(args, ct),
            "list" => await ListAsync(args, ct),
            "update" => await UpdateAsync(args, ct),
            "start" => await StartAsync(args, ct),
            "complete" => await CompleteAsync(args, ct),
            "reopen" => await ReopenAsync(args, ct),
            _ => Error($"未知操作: {args.Action}。支持: sync/list/update/start/complete/reopen"),
        };
    }

    private async Task<AgentToolResult<RevisionQueueDetails>> SyncAsync(
        RevisionQueueParams args,
        CancellationToken ct
    )
    {
        var feedback = (await store.GetReaderFeedbackAsync(args.NovelId, ct)).LatestPerChapter();
        if (feedback.Count == 0)
            return Error("暂无读者反馈；先用 reader_feedback action=record 导入计数。");
        var chapters = await store.GetChapters(args.NovelId, ct);
        var chapterById = chapters.ToDictionary(chapter => chapter.Id, StringComparer.Ordinal);
        var tasks = await store.GetRevisionTasksAsync(args.NovelId, ct);
        var latest = feedback
            .Where(item => item.Reads > 0 && chapterById.ContainsKey(item.ChapterId))
            .ToDictionary(item => item.ChapterId, StringComparer.Ordinal);
        var existingChapterIds = tasks
            .Select(task => task.ChapterId)
            .ToHashSet(StringComparer.Ordinal);
        var limit = Math.Clamp(args.Limit <= 0 ? 3 : args.Limit, 1, 20);
        var remaining = Math.Max(0, limit - tasks.Count);
        var now = DateTimeOffset.UtcNow;
        var added = new List<RevisionTask>();
        var updated = 0;
        var reopenable = tasks
            .Where(task =>
                task.Status == RevisionTaskStatus.Done
                && task.OutcomeAt is { } outcomeAt
                && latest.TryGetValue(task.ChapterId, out var item)
                && item.CapturedAt > outcomeAt
            )
            .ToList();

        // Open 任务跟随最新观测刷新原因；InProgress 保留基线，Done/Dismissed 不重开。
        for (var index = 0; index < tasks.Count; index++)
        {
            var task = tasks[index];
            if (task.Status != RevisionTaskStatus.Open)
                continue;
            if (!latest.TryGetValue(task.ChapterId, out var item))
                continue;
            var reason = BuildReason(item);
            if (string.Equals(task.Reason, reason, StringComparison.Ordinal))
                continue;
            tasks[index] = task with { Reason = reason, UpdatedAt = now };
            updated++;
        }

        foreach (
            var item in latest
                .Values.Where(item => !existingChapterIds.Contains(item.ChapterId))
                .OrderBy(item => item.CompletionRate)
                .ThenBy(item => item.ChapterOrder)
                .Take(remaining)
        )
        {
            var chapter = chapterById[item.ChapterId];
            var task = new RevisionTask(
                Guid.NewGuid().ToString("N")[..12],
                args.NovelId,
                item.ChapterId,
                chapter.Order,
                BuildReason(item),
                "reader-feedback",
                tasks.Count + added.Count + 1,
                RevisionTaskStatus.Open,
                now,
                now
            );
            added.Add(task);
            existingChapterIds.Add(item.ChapterId);
        }

        if (added.Count > 0 || updated > 0)
        {
            tasks.AddRange(added);
            await store.SaveRevisionTasksAsync(args.NovelId, tasks, ct);
        }

        var sections = new List<string>();
        if (added.Count > 0)
        {
            sections.Add(
                "已加入修订队列：\n"
                    + string.Join(
                        "\n",
                        added.Select(task =>
                            $"- 第{task.ChapterOrder}章 {task.ChapterId} | {task.Reason}"
                        )
                    )
            );
        }
        if (updated > 0)
            sections.Add($"已刷新 {updated} 个 Open 任务的留存原因。");
        if (reopenable.Count > 0)
        {
            sections.Add(
                $"{reopenable.Count} 个 Done 任务有修订后的新观测，可显式 action=reopen：\n"
                    + string.Join(
                        "\n",
                        reopenable.Select(task =>
                            $"- #{task.Id} 第{task.ChapterOrder}章 {task.ChapterId}"
                        )
                    )
            );
        }
        if (sections.Count == 0)
            sections.Add("修订队列已同步：没有新的低留存章节任务。");
        return Ok(
            string.Join("\n", sections),
            new RevisionQueueDetails
            {
                Action = "sync",
                Count = tasks.Count,
                Added = added.Count,
                Updated = updated,
                Reopenable = reopenable.Count,
            }
        );
    }

    private async Task<AgentToolResult<RevisionQueueDetails>> ListAsync(
        RevisionQueueParams args,
        CancellationToken ct
    )
    {
        var tasks = await store.GetRevisionTasksAsync(args.NovelId, ct);
        if (tasks.Count == 0)
            return Ok(
                "修订队列为空。用 action=sync 从读者留存生成。",
                new RevisionQueueDetails { Action = "list" }
            );
        var lines = tasks
            .OrderBy(task =>
                task.Status == RevisionTaskStatus.Done
                || task.Status == RevisionTaskStatus.Dismissed
            )
            .ThenBy(task => task.Priority)
            .Select(task =>
                $"- #{task.Id} | 第{task.ChapterOrder}章 {task.ChapterId} | {task.Status} | "
                + $"{task.Reason} [{task.Source}]"
            );
        return Ok(
            "修订队列：\n" + string.Join("\n", lines),
            new RevisionQueueDetails { Action = "list", Count = tasks.Count }
        );
    }

    /// <summary>
    /// 开始修订：保存当前分支快照并记录基线留存；不改正文。
    /// 快照可由作者在 save_snapshot diff 中比较。
    /// </summary>
    private async Task<AgentToolResult<RevisionQueueDetails>> StartAsync(
        RevisionQueueParams args,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(args.TaskId))
            return Error("start 需要 task-id");
        var tasks = await store.GetRevisionTasksAsync(args.NovelId, ct);
        var index = tasks.FindIndex(task =>
            string.Equals(task.Id, args.TaskId, StringComparison.Ordinal)
        );
        if (index < 0)
            return Error($"修订任务 {args.TaskId} 不存在");
        var task = tasks[index];
        if (task.Status is RevisionTaskStatus.Done or RevisionTaskStatus.Dismissed)
            return Error($"修订任务 #{task.Id} 已结束，不能重新开始");

        if (task.Status == RevisionTaskStatus.InProgress && task.BaselineSnapshotId is not null)
            return Ok(
                $"修订任务 #{task.Id} 已在修订中（基线快照 {task.BaselineSnapshotId}）。",
                new RevisionQueueDetails { Action = "start", Count = tasks.Count }
            );

        var novel = await store.GetNovel(args.NovelId, ct);
        if (novel is null)
            return Error($"小说 {args.NovelId} 不存在");
        var volumes = await store.GetVolumes(args.NovelId, ct);
        var snapshot = new NovelSnapshot(
            Guid.NewGuid().ToString("N")[..12],
            args.NovelId,
            $"revision-before:{task.Id}",
            DateTimeOffset.UtcNow,
            novel,
            volumes
        );
        await store.SaveNovelSnapshotAsync(snapshot, ct);
        var feedback = (await store.GetReaderFeedbackAsync(args.NovelId, ct)).LatestPerChapter();
        var baseline = feedback.FirstOrDefault(item =>
            string.Equals(item.ChapterId, task.ChapterId, StringComparison.Ordinal)
        );
        var now = DateTimeOffset.UtcNow;
        tasks[index] = task with
        {
            Status = RevisionTaskStatus.InProgress,
            BaselineSnapshotId = snapshot.Id,
            BaselineCompletionRate = baseline?.CompletionRate,
            UpdatedAt = now,
        };
        await store.SaveRevisionTasksAsync(args.NovelId, tasks, ct);
        return Ok(
            $"修订任务 #{task.Id} 已开始：基线快照 {snapshot.Id}，"
                + $"基线留存 {(baseline is null ? "无数据" : FormatRate(baseline.CompletionRate))}。"
                + "快照只用于比较，不会自动应用。",
            new RevisionQueueDetails
            {
                Action = "start",
                Count = tasks.Count,
                CompletionRate = baseline?.CompletionRate ?? 0,
            }
        );
    }

    /// <summary>完成修订：读取最新导入反馈作为 outcome，标记 Done；不自动发布/改稿。</summary>
    private async Task<AgentToolResult<RevisionQueueDetails>> CompleteAsync(
        RevisionQueueParams args,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(args.TaskId))
            return Error("complete 需要 task-id");
        var tasks = await store.GetRevisionTasksAsync(args.NovelId, ct);
        var index = tasks.FindIndex(task =>
            string.Equals(task.Id, args.TaskId, StringComparison.Ordinal)
        );
        if (index < 0)
            return Error($"修订任务 {args.TaskId} 不存在");
        var task = tasks[index];
        if (task.Status == RevisionTaskStatus.Done)
            return Ok(
                $"修订任务 #{task.Id} 已完成。",
                new RevisionQueueDetails { Action = "complete", Count = tasks.Count }
            );
        var feedback = (await store.GetReaderFeedbackAsync(args.NovelId, ct)).LatestPerChapter();
        var outcome = feedback.FirstOrDefault(item =>
            string.Equals(item.ChapterId, task.ChapterId, StringComparison.Ordinal)
        );
        var now = DateTimeOffset.UtcNow;
        tasks[index] = task with
        {
            Status = RevisionTaskStatus.Done,
            OutcomeCompletionRate = outcome?.CompletionRate,
            OutcomeAt = now,
            UpdatedAt = now,
        };
        await store.SaveRevisionTasksAsync(args.NovelId, tasks, ct);
        var delta = tasks[index].CompletionRateDelta;
        var deltaText = delta is null ? "前后数据不足" : $"变化 {FormatDelta(delta.Value)}";
        return Ok(
            $"修订任务 #{task.Id} 已完成；{deltaText}。"
                + (outcome is null ? "尚未导入修订后读者反馈。" : "仅记录反馈，不自动发布。"),
            new RevisionQueueDetails
            {
                Action = "complete",
                Count = tasks.Count,
                CompletionRate = outcome?.CompletionRate ?? 0,
            }
        );
    }

    private static string FormatDelta(double delta) =>
        (delta >= 0 ? "+" : "")
        + (delta * 100).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
        + "%";

    /// <summary>显式重开已完成/已放弃任务；不自动重开，不改正文。</summary>
    private async Task<AgentToolResult<RevisionQueueDetails>> ReopenAsync(
        RevisionQueueParams args,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(args.TaskId))
            return Error("reopen 需要 task-id");
        var tasks = await store.GetRevisionTasksAsync(args.NovelId, ct);
        var index = tasks.FindIndex(task =>
            string.Equals(task.Id, args.TaskId, StringComparison.Ordinal)
        );
        if (index < 0)
            return Error($"修订任务 {args.TaskId} 不存在");
        if (tasks[index].Status is not (RevisionTaskStatus.Done or RevisionTaskStatus.Dismissed))
            return Error("只有 Done/Dismissed 任务可以 reopen");
        tasks[index] = tasks[index] with
        {
            Status = RevisionTaskStatus.Open,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        await store.SaveRevisionTasksAsync(args.NovelId, tasks, ct);
        return Ok(
            $"修订任务 #{tasks[index].Id} 已重新打开；下次 start 会保存新的基线快照。",
            new RevisionQueueDetails { Action = "reopen", Count = tasks.Count }
        );
    }

    private async Task<AgentToolResult<RevisionQueueDetails>> UpdateAsync(
        RevisionQueueParams args,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(args.TaskId))
            return Error("update 需要 task-id");
        if (!TryParseStatus(args.Status, out var status))
            return Error("status 支持 open/in-progress/done/dismissed");
        var tasks = await store.GetRevisionTasksAsync(args.NovelId, ct);
        var index = tasks.FindIndex(task =>
            string.Equals(task.Id, args.TaskId, StringComparison.Ordinal)
        );
        if (index < 0)
            return Error($"修订任务 {args.TaskId} 不存在");
        tasks[index] = tasks[index] with { Status = status, UpdatedAt = DateTimeOffset.UtcNow };
        await store.SaveRevisionTasksAsync(args.NovelId, tasks, ct);
        return Ok(
            $"修订任务 #{tasks[index].Id} → {tasks[index].Status}",
            new RevisionQueueDetails { Action = "update", Count = tasks.Count }
        );
    }

    private static bool TryParseStatus(string? raw, out RevisionTaskStatus status)
    {
        switch (raw?.Trim().ToLowerInvariant())
        {
            case "open":
                status = RevisionTaskStatus.Open;
                return true;
            case "in-progress":
            case "progress":
                status = RevisionTaskStatus.InProgress;
                return true;
            case "done":
                status = RevisionTaskStatus.Done;
                return true;
            case "dismissed":
            case "dismiss":
                status = RevisionTaskStatus.Dismissed;
                return true;
            default:
                status = RevisionTaskStatus.Open;
                return false;
        }
    }

    private static string BuildReason(ChapterReaderFeedback item) =>
        $"留存 {item.CompletedReads}/{item.Reads}（{FormatRate(item.CompletionRate)}），"
        + $"流失 {item.DropOffReads}";

    private static string FormatRate(double rate) =>
        (rate * 100).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "%";

    private static AgentToolResult<RevisionQueueDetails> Ok(
        string text,
        RevisionQueueDetails details
    ) => new() { Content = [new TextContent(text)], Details = details };

    private static AgentToolResult<RevisionQueueDetails> Error(string message) =>
        new() { Content = [new TextContent(message)], IsError = true };
}

public sealed record RevisionQueueParams
{
    [Description("操作: sync（从留存生成）/ list / update / start / complete / reopen")]
    public string Action { get; init; } = "list";

    [Description("小说项目ID")]
    public string NovelId { get; init; } = "";

    [Description("sync 最多新增任务数（默认 3，最大 20）")]
    public int Limit { get; init; } = 3;

    [Description("update 的任务 ID")]
    public string? TaskId { get; init; }

    [Description("任务状态: open / in-progress / done / dismissed")]
    public string? Status { get; init; }
}

public sealed record RevisionQueueDetails
{
    public string Action { get; init; } = "list";
    public int Count { get; init; }
    public int Added { get; init; }
    public int Updated { get; init; }
    public int Reopenable { get; init; }
    public double CompletionRate { get; init; }
}
