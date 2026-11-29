using System.ComponentModel;
using Core.Data;
using Core.Shared;
using Core.Tools;

namespace Plugins.NovelTools.Tools;

/// <summary>上架前只读检查：意图门禁、未完成修订、读者反馈覆盖；不自动发布/改稿。</summary>
public sealed class LaunchReadinessTool(INovelStore store)
    : AgentTool<LaunchReadinessParams, LaunchReadinessDetails>
{
    public override string Name => "launch_readiness";
    public override string Label => "上架准备检查";
    public override string Description =>
        "只读检查 Revision 门禁、未完成修订任务与读者反馈覆盖；不自动发布。action=report。";
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential;
    public override ToolCategory Category => ToolCategory.ChapterManagement;

    public override async Task<AgentToolResult<LaunchReadinessDetails>> ExecuteAsync(
        string toolCallId,
        LaunchReadinessParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<LaunchReadinessDetails>>? onProgress = null
    )
    {
        ThrowIfCancelled(ct);
        if (string.IsNullOrWhiteSpace(args.NovelId))
            return Error("launch_readiness 需要 novel-id");
        if (!string.Equals(args.Action, "report", StringComparison.OrdinalIgnoreCase))
            return Error("launch_readiness 只支持 action=report");

        var novel = await store.GetNovel(args.NovelId, ct);
        if (novel is null)
            return Error($"小说 {args.NovelId} 不存在");
        var volumes = await store.GetVolumes(args.NovelId, ct);
        var tasks = await store.GetRevisionTasksAsync(args.NovelId, ct);
        var feedback = (await store.GetReaderFeedbackAsync(args.NovelId, ct)).LatestPerChapter();
        var gate = IntentGate.Evaluate(novel, volumes, NovelStage.Draft, NovelStage.Revision);
        var openTasks = tasks.Count(task =>
            task.Status is RevisionTaskStatus.Open or RevisionTaskStatus.InProgress
        );
        var feedbackChapters = feedback
            .Where(item => item.Reads > 0)
            .Select(item => item.ChapterId)
            .Distinct(StringComparer.Ordinal)
            .Count();
        var totalReads = feedback.Sum(item => item.Reads);
        var totalCompleted = feedback.Sum(item => item.CompletedReads);
        var overallRate = totalReads > 0 ? (double)totalCompleted / totalReads : 0;

        var lines = new List<string>
        {
            "上架准备（只读检查；不会自动发布）：",
            $"- 阶段门禁待确认项: {gate.Issues.Count}",
        };
        lines.AddRange(gate.Issues.Select(issue => $"  - [{issue.Code}] {issue.Message}"));
        lines.Add($"- 未完成修订任务: {openTasks}（Open/InProgress）");
        lines.Add(
            $"- 读者反馈覆盖: {feedbackChapters}/{novel.Chapters.Count} 章；"
                + (totalReads > 0 ? $"整体完成率 {FormatRate(overallRate)}" : "尚未导入计数")
        );
        lines.Add(
            openTasks == 0 && gate.Issues.Count == 0
                ? "结论：未发现硬性准备缺口，仍需作者人工发布。"
                : "结论：仍有待确认/未完成项；先处理后由作者人工发布。"
        );
        lines.Add("数据边界：读者反馈只使用已导入计数，不代表平台官方订阅数据。");

        return Ok(
            string.Join("\n", lines),
            new LaunchReadinessDetails
            {
                OpenRevisionTasks = openTasks,
                GateIssues = gate.Issues.Count,
                FeedbackChapters = feedbackChapters,
                ChapterCount = novel.Chapters.Count,
                OverallCompletionRate = overallRate,
            }
        );
    }

    private static string FormatRate(double rate) =>
        (rate * 100).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "%";

    private static AgentToolResult<LaunchReadinessDetails> Ok(
        string text,
        LaunchReadinessDetails details
    ) => new() { Content = [new TextContent(text)], Details = details };

    private static AgentToolResult<LaunchReadinessDetails> Error(string message) =>
        new() { Content = [new TextContent(message)], IsError = true };
}

public sealed record LaunchReadinessParams
{
    [Description("操作: report")]
    public string Action { get; init; } = "report";

    [Description("小说项目ID")]
    public string NovelId { get; init; } = "";
}

public sealed record LaunchReadinessDetails
{
    public int OpenRevisionTasks { get; init; }
    public int GateIssues { get; init; }
    public int FeedbackChapters { get; init; }
    public int ChapterCount { get; init; }
    public double OverallCompletionRate { get; init; }
}
