using System.ComponentModel;
using Core.Data;
using Core.Shared;
using Core.Tools;

namespace Plugins.NovelTools.Tools;

/// <summary>
/// 读者反馈/留存闭环：作者或平台导入可审计的章节计数，本地聚合为 Revision 优先级。
/// 不伪造订阅数据，不自动修改正文。
/// </summary>
public sealed class ReaderFeedbackTool(INovelStore store)
    : AgentTool<ReaderFeedbackParams, ReaderFeedbackDetails>
{
    public override string Name => "reader_feedback";
    public override string Label => "读者反馈/留存";
    public override string Description =>
        "记录/查看单章读者反馈（reads/completed/saves/comments），本地生成按章完成率的 Revision 报告；不伪造平台数据。";
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential;
    public override ToolCategory Category => ToolCategory.ChapterManagement;

    /// <summary>每章保留最近观测数，防止 feedback/reader.json 无界增长。</summary>
    internal const int MaxHistoryPerChapter = 50;

    public override async Task<AgentToolResult<ReaderFeedbackDetails>> ExecuteAsync(
        string toolCallId,
        ReaderFeedbackParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<ReaderFeedbackDetails>>? onProgress = null
    )
    {
        ThrowIfCancelled(ct);
        if (string.IsNullOrWhiteSpace(args.NovelId))
            return Error("reader_feedback 需要 novel-id");
        var action = args.Action.Trim().ToLowerInvariant();
        return action switch
        {
            "record" => await RecordAsync(args, ct),
            "import" => await ImportAsync(args, ct),
            "history" => await HistoryAsync(args, ct),
            "trend" => await TrendAsync(args, ct),
            "report" or "" => await ReportAsync(args, ct),
            _ => Error($"未知操作: {args.Action}。支持: record/import/history/trend/report"),
        };
    }

    private async Task<AgentToolResult<ReaderFeedbackDetails>> RecordAsync(
        ReaderFeedbackParams args,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(args.ChapterId))
            return Error("record 需要 chapter-id（也支持标题/序号）");
        var lookup = await NovelReferenceResolver.ChapterLookupAsync(
            store,
            args.NovelId,
            args.ChapterId,
            ct
        );
        if (lookup.Value is not { } chapter)
            return Error(lookup.Error ?? $"章节 {args.ChapterId} 不存在");
        if (args.Reads < 0 || args.CompletedReads < 0 || args.Saves < 0 || args.Comments < 0)
            return Error("反馈计数不能为负数");
        if (args.CompletedReads > args.Reads)
            return Error("completed-reads 不能大于 reads");

        var all = await store.GetReaderFeedbackAsync(args.NovelId, ct);
        var record = new ChapterReaderFeedback(
            $"reader:{chapter.Id}:{Guid.NewGuid():N}",
            args.NovelId,
            chapter.Id,
            chapter.Order,
            args.Reads,
            args.CompletedReads,
            args.Saves,
            args.Comments,
            string.IsNullOrWhiteSpace(args.Source) ? "author-import" : args.Source.Trim(),
            DateTimeOffset.UtcNow
        );
        var updated = TrimHistory(all.Append(record));
        await store.SaveReaderFeedbackAsync(args.NovelId, updated, ct);

        return Ok(
            $"已记录第{chapter.Order}章「{chapter.Title}」读者反馈："
                + $"{record.CompletedReads}/{record.Reads} 读完（{RatePercent(record.CompletionRate)}）。",
            new ReaderFeedbackDetails
            {
                Action = "record",
                ChapterId = chapter.Id,
                CompletionRate = record.CompletionRate,
                Count = updated.Count,
            }
        );
    }

    /// <summary>
    /// 批量导入平台导出计数：先全量校验章节/计数，再一次性覆盖写入；任何一行错误则不落盘。
    /// </summary>
    private async Task<AgentToolResult<ReaderFeedbackDetails>> ImportAsync(
        ReaderFeedbackParams args,
        CancellationToken ct
    )
    {
        if (args.Rows is not { Count: > 0 })
            return Error("import 需要非空 rows");
        var chapters = await store.GetChapters(args.NovelId, ct);
        var byId = chapters.ToDictionary(chapter => chapter.Id, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var resolved = new List<ChapterReaderFeedback>(args.Rows.Count);
        foreach (var row in args.Rows)
        {
            var chapter = (
                string.IsNullOrWhiteSpace(row.ChapterId)
                    ? null
                    : chapters.FirstOrDefault(item =>
                        string.Equals(item.Id, row.ChapterId, StringComparison.Ordinal)
                        || string.Equals(item.Title, row.ChapterId, StringComparison.Ordinal)
                        || string.Equals(
                            item.Order.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            row.ChapterId,
                            StringComparison.Ordinal
                        )
                    )
            );
            if (chapter is null)
                return Error($"导入行章节不存在：{row.ChapterId}");
            if (!seen.Add(chapter.Id))
                return Error($"导入行重复章节：{chapter.Id}");
            if (row.Reads < 0 || row.CompletedReads < 0 || row.Saves < 0 || row.Comments < 0)
                return Error($"第{chapter.Order}章计数不能为负数");
            if (row.CompletedReads > row.Reads)
                return Error($"第{chapter.Order}章 completed-reads 不能大于 reads");
            resolved.Add(
                new ChapterReaderFeedback(
                    $"reader:{chapter.Id}",
                    args.NovelId,
                    chapter.Id,
                    chapter.Order,
                    row.Reads,
                    row.CompletedReads,
                    row.Saves,
                    row.Comments,
                    string.IsNullOrWhiteSpace(row.Source) ? "author-import" : row.Source.Trim(),
                    DateTimeOffset.UtcNow
                )
            );
        }

        var existing = await store.GetReaderFeedbackAsync(args.NovelId, ct);
        var updated = TrimHistory(existing.Concat(resolved));
        await store.SaveReaderFeedbackAsync(args.NovelId, updated, ct);

        return Ok(
            $"已导入 {resolved.Count} 章读者反馈；覆盖章节："
                + string.Join("、", resolved.Select(item => $"第{byId[item.ChapterId].Order}章"))
                + "。来源按行 source 记录。",
            new ReaderFeedbackDetails
            {
                Action = "import",
                Count = updated.LatestPerChapter().Count,
                CompletionRate =
                    resolved.Sum(item => item.Reads) > 0
                        ? (double)resolved.Sum(item => item.CompletedReads)
                            / resolved.Sum(item => item.Reads)
                        : 0,
            }
        );
    }

    private async Task<AgentToolResult<ReaderFeedbackDetails>> HistoryAsync(
        ReaderFeedbackParams args,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(args.ChapterId))
            return Error("history 需要 chapter-id（也支持标题/序号）");
        var lookup = await NovelReferenceResolver.ChapterLookupAsync(
            store,
            args.NovelId,
            args.ChapterId,
            ct
        );
        if (lookup.Value is not { } chapter)
            return Error(lookup.Error ?? $"章节 {args.ChapterId} 不存在");
        var history = (await store.GetReaderFeedbackAsync(args.NovelId, ct))
            .Where(item => string.Equals(item.ChapterId, chapter.Id, StringComparison.Ordinal))
            .OrderByDescending(item => item.CapturedAt)
            .ThenByDescending(item => item.Id, StringComparer.Ordinal)
            .Take(MaxHistoryPerChapter)
            .ToList();
        if (history.Count == 0)
            return Ok(
                $"第{chapter.Order}章「{chapter.Title}」暂无读者反馈历史。",
                new ReaderFeedbackDetails { Action = "history", ChapterId = chapter.Id }
            );
        var lines = history.Select(item =>
            $"- {item.CapturedAt:yyyy-MM-dd HH:mm} | {item.CompletedReads}/{item.Reads} "
            + $"({RatePercent(item.CompletionRate)}) | {item.Source}"
        );
        return Ok(
            $"第{chapter.Order}章「{chapter.Title}」读者反馈历史（{history.Count} 次）：\n"
                + string.Join("\n", lines),
            new ReaderFeedbackDetails
            {
                Action = "history",
                ChapterId = chapter.Id,
                Count = history.Count,
                CompletionRate = history[0].CompletionRate,
            }
        );
    }

    private async Task<AgentToolResult<ReaderFeedbackDetails>> TrendAsync(
        ReaderFeedbackParams args,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(args.ChapterId))
            return Error("trend 需要 chapter-id（也支持标题/序号）");
        var lookup = await NovelReferenceResolver.ChapterLookupAsync(
            store,
            args.NovelId,
            args.ChapterId,
            ct
        );
        if (lookup.Value is not { } chapter)
            return Error(lookup.Error ?? $"章节 {args.ChapterId} 不存在");
        var history = (await store.GetReaderFeedbackAsync(args.NovelId, ct))
            .Where(item => string.Equals(item.ChapterId, chapter.Id, StringComparison.Ordinal))
            .OrderByDescending(item => item.CapturedAt)
            .ThenByDescending(item => item.Id, StringComparer.Ordinal)
            .Take(2)
            .ToList();
        if (history.Count < 2)
            return Ok(
                $"第{chapter.Order}章「{chapter.Title}」不足两次观测，暂无趋势。",
                new ReaderFeedbackDetails { Action = "trend", ChapterId = chapter.Id }
            );
        var latest = history[0];
        var previous = history[1];
        var delta = latest.CompletionRate - previous.CompletionRate;
        return Ok(
            $"第{chapter.Order}章「{chapter.Title}」趋势："
                + $"{RatePercent(previous.CompletionRate)} → {RatePercent(latest.CompletionRate)}"
                + $"（{FormatDelta(delta)}，{latest.CompletedReads}/{latest.Reads}）。"
                + "仅比较已导入观测，不代表平台官方数据。",
            new ReaderFeedbackDetails
            {
                Action = "trend",
                ChapterId = chapter.Id,
                Count = history.Count,
                CompletionRate = latest.CompletionRate,
                CompletionRateDelta = delta,
            }
        );
    }

    private static List<ChapterReaderFeedback> TrimHistory(
        IEnumerable<ChapterReaderFeedback> feedback
    ) =>
        feedback
            .GroupBy(item => item.ChapterId, StringComparer.Ordinal)
            .SelectMany(group =>
                group
                    .OrderByDescending(item => item.CapturedAt)
                    .ThenByDescending(item => item.Id, StringComparer.Ordinal)
                    .Take(MaxHistoryPerChapter)
            )
            .ToList();

    private static string FormatDelta(double delta) =>
        (delta >= 0 ? "+" : "-")
        + (Math.Abs(delta) * 100).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
        + "%";

    private async Task<AgentToolResult<ReaderFeedbackDetails>> ReportAsync(
        ReaderFeedbackParams args,
        CancellationToken ct
    )
    {
        var feedback = (await store.GetReaderFeedbackAsync(args.NovelId, ct)).LatestPerChapter();
        if (feedback.Count == 0)
            return Ok(
                "暂无读者反馈。用 action=record 导入可审计的 reads/completed/saves/comments。",
                new ReaderFeedbackDetails { Action = "report" }
            );

        var chapters = await store.GetChapters(args.NovelId, ct);
        var byId = chapters.ToDictionary(chapter => chapter.Id, StringComparer.Ordinal);
        var valid = feedback
            .Where(item => item.Reads > 0 && byId.ContainsKey(item.ChapterId))
            .OrderBy(item => byId[item.ChapterId].Order)
            .ToList();
        if (valid.Count == 0)
            return Ok(
                "反馈记录没有对应现存章节，未生成报告。",
                new ReaderFeedbackDetails { Action = "report" }
            );

        var totalReads = valid.Sum(item => item.Reads);
        var totalCompleted = valid.Sum(item => item.CompletedReads);
        var overall = totalReads > 0 ? (double)totalCompleted / totalReads : 0;
        var lines = new List<string>
        {
            $"留存概览：{totalCompleted}/{totalReads} 读完（{RatePercent(overall)}），{valid.Count} 章有数据。",
            "按章完成率（从低到高；用于 Revision 优先级）：",
        };
        foreach (
            var item in valid.OrderBy(item => item.CompletionRate).ThenBy(item => item.ChapterOrder)
        )
        {
            var chapter = byId[item.ChapterId];
            lines.Add(
                $"- 第{chapter.Order}章「{chapter.Title}」：{item.CompletedReads}/{item.Reads} "
                    + $"({RatePercent(item.CompletionRate)})，流失 {item.DropOffReads}，收藏 {item.Saves}，评论 {item.Comments}"
            );
        }
        lines.Add("提示：该报告只使用已导入计数，不代表平台官方订阅/追读数据；不会自动改稿。");

        return Ok(
            string.Join("\n", lines),
            new ReaderFeedbackDetails
            {
                Action = "report",
                Count = valid.Count,
                CompletionRate = overall,
            }
        );
    }

    private static string RatePercent(double rate) =>
        (rate * 100).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "%";

    private static AgentToolResult<ReaderFeedbackDetails> Ok(
        string text,
        ReaderFeedbackDetails details
    ) => new() { Content = [new TextContent(text)], Details = details };

    private static AgentToolResult<ReaderFeedbackDetails> Error(string message) =>
        new() { Content = [new TextContent(message)], IsError = true };
}

public sealed record ReaderFeedbackParams
{
    [Description(
        "操作: record（记录）/ import（批量导入）/ history（历史）/ trend（趋势）/ report（留存报告）"
    )]
    public string Action { get; init; } = "report";

    [Description("小说项目ID")]
    public string NovelId { get; init; } = "";

    [Description("章节 ID/标题/序号（record 时必填）")]
    public string? ChapterId { get; init; }

    [Description("阅读人数/次数")]
    public int Reads { get; init; }

    [Description("读完人数/次数")]
    public int CompletedReads { get; init; }

    [Description("收藏数")]
    public int Saves { get; init; }

    [Description("评论数")]
    public int Comments { get; init; }

    [Description("数据来源（默认 author-import；不要伪造平台来源）")]
    public string? Source { get; init; }

    [Description("批量导入行（import 时必填；先全量校验，失败不落盘）")]
    public List<ReaderFeedbackImportRow>? Rows { get; init; }
}

public sealed record ReaderFeedbackImportRow
{
    [Description("章节 ID/标题/序号")]
    public string ChapterId { get; init; } = "";

    public int Reads { get; init; }
    public int CompletedReads { get; init; }
    public int Saves { get; init; }
    public int Comments { get; init; }

    [Description("数据来源（可选；默认 author-import）")]
    public string? Source { get; init; }
}

public sealed record ReaderFeedbackDetails
{
    public string Action { get; init; } = "report";
    public string ChapterId { get; init; } = "";
    public int Count { get; init; }
    public double CompletionRate { get; init; }
    public double? CompletionRateDelta { get; init; }
}
