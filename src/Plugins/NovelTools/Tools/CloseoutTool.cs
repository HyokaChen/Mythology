using System.ComponentModel;
using Core.Data;
using Core.Shared;
using Core.Tools;

namespace Plugins.NovelTools.Tools;

/// <summary>
/// 完结收尾：报告未发布正文、未完成修订、活跃情节线与门禁提示；
/// 只有作者确认且无阻断项时才把小说标记为 completed，不自动发布/改稿。
/// </summary>
public sealed class CloseoutTool(INovelStore store) : AgentTool<CloseoutParams, CloseoutDetails>
{
    public override string Name => "closeout";
    public override string Label => "完结收尾";
    public override string Description =>
        "检查未发布正文、未完成修订、活跃情节线与门禁；action=report 只读，action=complete 需作者 acknowledge=true。";
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential;
    public override ToolCategory Category => ToolCategory.ChapterManagement;

    public override async Task<AgentToolResult<CloseoutDetails>> ExecuteAsync(
        string toolCallId,
        CloseoutParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<CloseoutDetails>>? onProgress = null
    )
    {
        ThrowIfCancelled(ct);
        if (string.IsNullOrWhiteSpace(args.NovelId))
            return Error("closeout 需要 novel-id");
        return args.Action.Trim().ToLowerInvariant() switch
        {
            "report" or "" => await ReportAsync(args, ct),
            "complete" => await CompleteAsync(args, ct),
            _ => Error($"未知操作: {args.Action}。支持: report/complete"),
        };
    }

    private async Task<AgentToolResult<CloseoutDetails>> ReportAsync(
        CloseoutParams args,
        CancellationToken ct
    )
    {
        var novel = await store.GetNovel(args.NovelId, ct);
        if (novel is null)
            return Error($"小说 {args.NovelId} 不存在");
        var volumes = await store.GetVolumes(args.NovelId, ct);
        var tasks = await store.GetRevisionTasksAsync(args.NovelId, ct);
        var gate = IntentGate.Evaluate(novel, volumes, NovelStage.Draft, NovelStage.Revision);
        var draftWithContent = novel
            .Chapters.Where(chapter =>
                chapter.Status == ChapterStatus.Draft && !string.IsNullOrWhiteSpace(chapter.Content)
            )
            .OrderBy(chapter => chapter.Order)
            .ToList();
        var openTasks = tasks.Count(task =>
            task.Status is RevisionTaskStatus.Open or RevisionTaskStatus.InProgress
        );
        var activePlotlines = novel
            .Plotlines.Where(plotline =>
                plotline.Status == PlotlineStatus.Active
                && string.IsNullOrWhiteSpace(plotline.ResolvedAtChapterId)
            )
            .OrderBy(plotline => plotline.Name)
            .ToList();
        var blockers = new List<string>();
        if (draftWithContent.Count > 0)
            blockers.Add($"有 {draftWithContent.Count} 章草稿正文未发布");
        if (openTasks > 0)
            blockers.Add($"有 {openTasks} 个未完成修订任务");
        var warnings = new List<string>();
        if (activePlotlines.Count > 0)
            warnings.Add($"仍有 {activePlotlines.Count} 条活跃情节线未解决");
        warnings.AddRange(gate.Issues.Select(issue => $"[{issue.Code}] {issue.Message}"));

        var lines = new List<string>
        {
            $"完结检查：{novel.Title}（当前 {novel.CompletionStatus}）",
            $"- 草稿正文未发布: {draftWithContent.Count}",
            $"- 未完成修订任务: {openTasks}",
            $"- 活跃未解决情节线: {activePlotlines.Count}",
            $"- 门禁提示: {gate.Issues.Count}",
        };
        lines.AddRange(blockers.Select(item => $"  [阻断] {item}"));
        lines.AddRange(warnings.Select(item => $"  [提示] {item}"));
        lines.Add(
            blockers.Count == 0
                ? "结论：无阻断项；确认完结后由作者 action=complete acknowledge=true。"
                : "结论：有阻断项；先发布正文/处理修订，再确认完结。"
        );
        lines.Add("不会自动发布、不会自动改稿、不会自动解决情节线。");

        return Ok(
            string.Join("\n", lines),
            new CloseoutDetails
            {
                Action = "report",
                Blockers = blockers.Count,
                Warnings = warnings.Count,
                DraftWithContent = draftWithContent.Count,
                OpenRevisionTasks = openTasks,
                ActivePlotlines = activePlotlines.Count,
                CompletionStatus = novel.CompletionStatus,
            }
        );
    }

    private async Task<AgentToolResult<CloseoutDetails>> CompleteAsync(
        CloseoutParams args,
        CancellationToken ct
    )
    {
        var report = await ReportAsync(args, ct);
        if (report.IsError)
            return report;
        var details = report.TypedDetails!;
        if (details.Blockers > 0)
            return Error("完结被阻断：\n" + Text(report));
        if (!args.Acknowledge)
            return Error("完结需要作者确认；先查看 report，再由作者传 acknowledge=true。");
        var novel = await store.GetNovel(args.NovelId, ct);
        if (novel is null)
            return Error($"小说 {args.NovelId} 不存在");
        novel.CompletionStatus = "completed";
        await store.SaveNovel(novel, ct);
        return Ok(
            $"小说「{novel.Title}」已标记为 completed；未自动发布/改稿。",
            details with
            {
                Action = "complete",
                CompletionStatus = "completed",
            }
        );
    }

    private static string Text(AgentToolResult<CloseoutDetails> result) =>
        string.Join("\n", result.Content.OfType<TextContent>().Select(item => item.Text));

    private static AgentToolResult<CloseoutDetails> Ok(string text, CloseoutDetails details) =>
        new() { Content = [new TextContent(text)], Details = details };

    private static AgentToolResult<CloseoutDetails> Error(string message) =>
        new() { Content = [new TextContent(message)], IsError = true };
}

public sealed record CloseoutParams
{
    [Description("操作: report（只读检查）/ complete（作者确认完结）")]
    public string Action { get; init; } = "report";

    [Description("小说项目ID")]
    public string NovelId { get; init; } = "";

    [Description("作者确认完结；complete 时必填 true")]
    public bool Acknowledge { get; init; }
}

public sealed record CloseoutDetails
{
    public string Action { get; init; } = "report";
    public int Blockers { get; init; }
    public int Warnings { get; init; }
    public int DraftWithContent { get; init; }
    public int OpenRevisionTasks { get; init; }
    public int ActivePlotlines { get; init; }
    public string CompletionStatus { get; init; } = "ongoing";
}
