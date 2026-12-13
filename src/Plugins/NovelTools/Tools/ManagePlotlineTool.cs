using System.ComponentModel;
using Core.Data;
using Core.Shared;
using Core.Tools;
using Core.Vector;

namespace Plugins.NovelTools.Tools;

/// <summary>
/// 情节线管理工具：情节线的增删改查（CRUD）操作
/// </summary>
public sealed class ManagePlotlineTool(INovelStore store, RetrievalKernel? kernel = null)
    : AgentTool<ManagePlotlineParams, ManagePlotlineDetails>
{
    public override string Name => "manage_plotline";
    public override string[] Aliases =>
        ["情节线", "故事线", "主线", "支线", "伏笔管理", "管理伏笔", "暗线", "剧情线"];
    public override string[] ExampleQueries => ["新建一条支线情节", "调整主线走向", "管理伏笔回收"];

    /// <summary>工具显示名称</summary>
    public override string Label => "情节线管理";
    public override string Description =>
        "情节线 CRUD：create（创建情节线）、update（更新情节线设定）、delete（删除情节线）、get（获取未解决情节线）、list（列出所有情节线）"
        + BatchToolHints.PreferBatchForMultiple;
    public override ToolCategory Category => ToolCategory.EntityCrud;
    public override string EntityType => "plotline";
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential; // 写入类：强制串行防并发写冲突

    /// <summary>
    /// 执行情节线管理操作
    /// </summary>
    /// <param name="toolCallId">工具调用ID</param>
    /// <param name="args">管理参数</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="onUpdate">进度更新回调</param>
    /// <returns>操作结果</returns>
    public override async Task<AgentToolResult<ManagePlotlineDetails>> ExecuteAsync(
        string toolCallId,
        ManagePlotlineParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<ManagePlotlineDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        return args.Action.ToLowerInvariant() switch
        {
            "create" => await Create(args, ct),
            "update" => await Update(args, ct),
            "delete" => await Delete(args),
            "get" => await GetOpen(args),
            "list" => await List(args),
            _ => Error($"未知操作: {args.Action}。支持: create/update/delete/get/list"),
        };
    }

    /// <summary>
    /// 创建新情节线
    /// </summary>
    private async Task<AgentToolResult<ManagePlotlineDetails>> Create(
        ManagePlotlineParams args,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(args.Name))
            return Error("创建情节线需要 name");

        var existingPlotlines = await store.GetPlotlines(args.NovelId, ct);
        var normalizedName = args.Name.Trim();
        if (
            existingPlotlines.Any(p =>
                string.Equals(p.Name.Trim(), normalizedName, StringComparison.OrdinalIgnoreCase)
            )
        )
            return Error($"情节线名「{normalizedName}」已存在，请换一个名称");

        var plannedRevealChapterId = await ResolveChapterId(
            args.NovelId,
            args.PlannedRevealChapterId,
            ct
        );
        if (
            plannedRevealChapterId is null
            && !string.IsNullOrWhiteSpace(args.PlannedRevealChapterId)
        )
            return Error($"计划揭示章节 {args.PlannedRevealChapterId} 不存在");
        var resolvedAtChapterId = await ResolveChapterId(
            args.NovelId,
            args.ResolvedAtChapterId,
            ct
        );
        if (resolvedAtChapterId is null && !string.IsNullOrWhiteSpace(args.ResolvedAtChapterId))
            return Error($"解决章节 {args.ResolvedAtChapterId} 不存在");

        var type = PlotlineType.Main;
        if (!string.IsNullOrWhiteSpace(args.Type))
        {
            if (!NovelEnum.TryParse<PlotlineType>(args.Type, out type))
                return Error($"未知情节线类型: {args.Type}");
        }
        var tension = PlotlineTension.Medium;
        if (!string.IsNullOrWhiteSpace(args.Tension))
        {
            if (!NovelEnum.TryParse<PlotlineTension>(args.Tension, out tension))
                return Error($"未知情节线紧张度: {args.Tension}");
        }

        var plotline = new Plotline
        {
            NovelId = args.NovelId,
            Name = normalizedName,
            Description = args.Description ?? "",
            Type = type,
            PlannedRevealChapterId = plannedRevealChapterId,
            Tension = tension,
            Turnpoints = args.Turnpoints ?? "",
            ResolvedAtChapterId = resolvedAtChapterId,
        };
        await store.SavePlotline(plotline, ct);
        ThrowIfCancelled(ct);
        if (kernel is not null)
        {
            var (doc, chunks) = kernel.Builder.BuildPlotline(plotline);
            await kernel.IndexDocumentAsync(doc, chunks, ct);
        }
        ThrowIfCancelled(ct);
        return Ok(
            $"情节线「{plotline.Name}」创建成功 (类型: {plotline.Type})",
            plotline.Id,
            plotline.Name
        );
    }

    /// <summary>
    /// 更新情节线信息
    /// </summary>
    private async Task<AgentToolResult<ManagePlotlineDetails>> Update(
        ManagePlotlineParams args,
        CancellationToken ct
    )
    {
        if (string.IsNullOrEmpty(args.PlotlineId))
            return Error("更新情节线需要 plotline-id");

        var plotline = await ResolvePlotline(args);
        if (plotline is null)
            return Error($"情节线 {args.PlotlineId} 不存在（可用 list 查看 ID 或直接传名称）");

        var newName = plotline.Name;
        if (args.Name is not null)
        {
            if (string.IsNullOrWhiteSpace(args.Name))
                return Error("情节线 name 不能为空");
            newName = args.Name.Trim();
            var plotlines = await store.GetPlotlines(args.NovelId, ct);
            if (
                plotlines.Any(p =>
                    p.Id != plotline.Id
                    && string.Equals(p.Name.Trim(), newName, StringComparison.OrdinalIgnoreCase)
                )
            )
                return Error($"情节线名「{newName}」已存在，请换一个名称");
        }

        var newType = plotline.Type;
        if (args.Type is not null)
        {
            if (!NovelEnum.TryParse<PlotlineType>(args.Type, out newType))
                return Error($"未知情节线类型: {args.Type}");
        }
        var newTension = plotline.Tension;
        if (args.Tension is not null)
        {
            if (!NovelEnum.TryParse<PlotlineTension>(args.Tension, out newTension))
                return Error($"未知情节线紧张度: {args.Tension}");
        }

        var newPlannedRevealChapterId = plotline.PlannedRevealChapterId;
        if (args.PlannedRevealChapterId != null)
        {
            if (string.IsNullOrWhiteSpace(args.PlannedRevealChapterId))
            {
                newPlannedRevealChapterId = null;
            }
            else
            {
                newPlannedRevealChapterId = await ResolveChapterId(
                    args.NovelId,
                    args.PlannedRevealChapterId,
                    ct
                );
                if (newPlannedRevealChapterId is null)
                    return Error($"计划揭示章节 {args.PlannedRevealChapterId} 不存在");
            }
        }
        var newResolvedAtChapterId = plotline.ResolvedAtChapterId;
        if (args.ResolvedAtChapterId != null)
        {
            if (string.IsNullOrWhiteSpace(args.ResolvedAtChapterId))
            {
                newResolvedAtChapterId = null;
            }
            else
            {
                newResolvedAtChapterId = await ResolveChapterId(
                    args.NovelId,
                    args.ResolvedAtChapterId,
                    ct
                );
                if (newResolvedAtChapterId is null)
                    return Error($"解决章节 {args.ResolvedAtChapterId} 不存在");
            }
        }

        var changes = new List<string>();
        changes.AddRange(
            ManageHelper.DiffFields(
                ("名称", plotline.Name, newName),
                ("描述", plotline.Description, args.Description)
            )
        );
        if (newType != plotline.Type)
            changes.Add($"类型: {plotline.Type} → {newType}");
        if (newTension != plotline.Tension)
            changes.Add($"紧张度: {plotline.Tension} → {newTension}");
        if (newPlannedRevealChapterId != plotline.PlannedRevealChapterId)
        {
            changes.Add(
                $"计划揭示章节: {plotline.PlannedRevealChapterId ?? "未设定"} → "
                    + $"{newPlannedRevealChapterId ?? "未设定"}"
            );
        }
        if (newResolvedAtChapterId != plotline.ResolvedAtChapterId)
        {
            changes.Add(
                $"解决章节: {plotline.ResolvedAtChapterId ?? "未解决"} → "
                    + $"{newResolvedAtChapterId ?? "未解决"}"
            );
        }
        if (args.Turnpoints is not null && args.Turnpoints != plotline.Turnpoints)
            changes.Add($"关键转折: {ManageHelper.Diff(args.Turnpoints)}");

        plotline.Name = newName;
        if (args.Description is not null)
            plotline.Description = args.Description;
        plotline.Type = newType;
        plotline.Tension = newTension;
        plotline.PlannedRevealChapterId = newPlannedRevealChapterId;
        plotline.ResolvedAtChapterId = newResolvedAtChapterId;
        if (args.Turnpoints is not null)
            plotline.Turnpoints = args.Turnpoints;

        await store.SavePlotline(plotline, ct);
        if (kernel is not null)
        {
            var (doc, chunks) = kernel.Builder.BuildPlotline(plotline);
            await kernel.IndexDocumentAsync(doc, chunks, ct);
        }

        var summary =
            changes.Count > 0
                ? $"情节线「{plotline.Name}」已更新:\n{string.Join("\n", changes)}"
                : $"情节线「{plotline.Name}」无变更";
        return Ok(summary, plotline.Id, plotline.Name);
    }

    /// <summary>
    /// 删除情节线
    /// </summary>
    private async Task<AgentToolResult<ManagePlotlineDetails>> Delete(ManagePlotlineParams args)
    {
        if (string.IsNullOrEmpty(args.PlotlineId))
            return Error("删除情节线需要 plotline-id");

        var plotline = await ResolvePlotline(args);
        if (plotline is null)
            return Error($"情节线 {args.PlotlineId} 不存在（可用 list 查看 ID 或直接传名称）");

        var name = plotline.Name;
        await store.DeletePlotline(plotline.Id);
        return Ok($"情节线「{name}」已删除", plotline.Id);
    }

    /// <summary>
    /// 获取未解决的情节线
    /// </summary>
    private async Task<AgentToolResult<ManagePlotlineDetails>> GetOpen(ManagePlotlineParams args)
    {
        var plotlines = await store.GetOpenPlotlines(args.NovelId);
        var chapters = await store.GetChapters(args.NovelId);
        var chMap = chapters.ToDictionary(c => c.Id, c => $"第{c.Order}章 {c.Title}");
        var lines = plotlines.Select(p =>
        {
            var reveal =
                p.PlannedRevealChapterId != null
                && chMap.TryGetValue(p.PlannedRevealChapterId, out var rn)
                    ? rn
                    : "未设定";
            return $"- {p.Name} (类型: {p.Type}, 计划揭示: {reveal})";
        });
        var text = plotlines.Count == 0 ? "所有情节线已解决" : string.Join("\n", lines);
        return Ok(text, count: plotlines.Count);
    }

    /// <summary>
    /// 列出所有情节线
    /// </summary>
    private async Task<AgentToolResult<ManagePlotlineDetails>> List(ManagePlotlineParams args)
    {
        var plotlines = await store.GetPlotlines(args.NovelId);
        var chapters = await store.GetChapters(args.NovelId);
        var chMap = chapters.ToDictionary(c => c.Id, c => $"第{c.Order}章 {c.Title}");
        var lines = plotlines.Select(p =>
        {
            var status =
                !p.IsClosed ? "进行中"
                : p.ResolvedAtChapterId is { } resolvedId
                && chMap.TryGetValue(resolvedId, out var rn)
                    ? $"已解决({rn})"
                : p.Status == PlotlineStatus.Abandoned ? "已放弃"
                : "已解决";
            return $"- {p.Name} (ID: {p.Id}, 类型: {p.Type}, {status})";
        });
        var text = plotlines.Count == 0 ? "暂无情节线" : string.Join("\n", lines);
        return Ok(text, count: plotlines.Count);
    }

    /// <summary>
    /// 将情节线 ID 或名称解析为真实情节线（名称需配合 novel_id 缩小范围）。
    /// </summary>
    private async Task<Plotline?> ResolvePlotline(ManagePlotlineParams args)
    {
        if (string.IsNullOrEmpty(args.PlotlineId))
            return null;
        var plotlines = await store.GetPlotlines(args.NovelId);
        return ManageHelper.ResolveByIdOrName(plotlines, args.PlotlineId, p => p.Id, p => p.Name);
    }

    private async Task<string?> ResolveChapterId(
        string novelId,
        string? idOrOrder,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(idOrOrder))
            return null;
        var chapter = await NovelReferenceResolver.ChapterAsync(store, novelId, idOrOrder, ct);
        return chapter?.Id;
    }

    /// <summary>
    /// 构建成功响应
    /// </summary>
    private static AgentToolResult<ManagePlotlineDetails> Ok(
        string text,
        string? id = null,
        string? name = null,
        int count = 0
    ) =>
        new()
        {
            Content = [new TextContent(text)],
            Details = new ManagePlotlineDetails
            {
                Id = id ?? "",
                Name = name ?? "",
                Count = count,
            },
        };

    /// <summary>
    /// 构建错误响应
    /// </summary>
    private static AgentToolResult<ManagePlotlineDetails> Error(string msg) =>
        new() { Content = [new TextContent(msg)], IsError = true };
}

public sealed record ManagePlotlineParams
{
    [Description("操作: create / update / delete / get / list")]
    public string Action { get; init; } = "list";

    [Description("小说项目ID，留空则自动使用当前项目")]
    public string NovelId { get; init; } = "";

    [Description("情节线ID（update/delete 时必填；也支持直接传情节线名称）")]
    public string? PlotlineId { get; init; }

    [Description("情节线名称（create 时必填，update 时可选）")]
    public string? Name { get; init; }

    [Description("情节线详细描述。直接叙述事件，不用 AI 句式")]
    public string? Description { get; init; }

    [Description("类型：main（主线）/ side（支线）/ hidden（暗线）/ foreshadowing（伏笔）")]
    public string? Type { get; init; }

    [Description("计划揭示的章节ID（期望在哪一章揭示/解决）")]
    public string? PlannedRevealChapterId { get; init; }

    [Description("紧张度：low（低）/ medium（中）/ high（高）/ critical（临界）")]
    public string? Tension { get; init; }

    [Description("关键转折（自由文本，如\"第5章：真相揭露；第12章：盟友背叛\"）")]
    public string? Turnpoints { get; init; }

    [Description("解决章节ID（设置后标记为已解决）")]
    public string? ResolvedAtChapterId { get; init; }
}

public sealed record ManagePlotlineDetails
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public int Count { get; init; }
}
