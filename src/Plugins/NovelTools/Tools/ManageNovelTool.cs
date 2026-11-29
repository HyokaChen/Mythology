using System.ComponentModel;
using Core.Data;
using Core.Shared;
using Core.Tools;

namespace Plugins.NovelTools.Tools;

/// <summary>
/// 小说项目管理工具：小说项目的增删改查（CRUD）操作
/// </summary>
public sealed class ManageNovelTool(INovelStore store)
    : AgentTool<ManageNovelParams, ManageNovelDetails>
{
    /// <summary>工具唯一标识符</summary>
    public override string Name => "manage_novel";
    public override string[] Aliases => ["小说", "项目", "创建小说", "打开小说"];
    public override string[] ExampleQueries =>
        ["创建一本新小说《雾都孤影》", "修改小说简介", "把总纲写进小说"];

    /// <summary>工具显示名称</summary>
    public override string Label => "小说项目管理";
    public override string Description =>
        "小说项目 CRUD：create（创建）、update（修改标题/类型/简介/风格/总纲/创作阶段）、get（加载）、delete（删除）、list（列出）";
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential; // 写入类：强制串行防并发写冲突
    public override ToolCategory Category => ToolCategory.ChapterManagement;

    /// <summary>
    /// 执行小说项目管理操作
    /// </summary>
    /// <param name="toolCallId">工具调用ID</param>
    /// <param name="args">管理参数</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="onUpdate">进度更新回调</param>
    /// <returns>操作结果</returns>
    public override async Task<AgentToolResult<ManageNovelDetails>> ExecuteAsync(
        string toolCallId,
        ManageNovelParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<ManageNovelDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        return args.Action.ToLowerInvariant() switch
        {
            "create" => await Create(args),
            "update" => await Update(args),
            "gate" => await CheckStageAsync(args),
            "get" => await Get(args),
            "delete" => await Delete(args),
            "list" => await List(args),
            _ => Error($"未知操作: {args.Action}。支持: create/update/gate/get/delete/list"),
        };
    }

    /// <summary>
    /// 创建新小说项目
    /// </summary>
    private async Task<AgentToolResult<ManageNovelDetails>> Create(ManageNovelParams args)
    {
        if (string.IsNullOrWhiteSpace(args.Title))
            return Error("创建小说需要 title");

        var normalizedTitle = args.Title.Trim();
        var stage = NovelStage.Spark;
        if (
            args.Stage is not null
            && !NovelStageExtensions.TryParseNovelStage(args.Stage, out stage)
        )
            return Error(
                $"无效创作阶段「{args.Stage}」。支持: spark/premise/setup/outline/draft/revision"
            );

        var existingNovels = await store.GetAllNovels();
        if (
            existingNovels.Any(n =>
                string.Equals(n.Title.Trim(), normalizedTitle, StringComparison.OrdinalIgnoreCase)
            )
        )
            return Error($"小说标题「{normalizedTitle}」已存在，请换一个标题");

        var novel = new Novel
        {
            Title = normalizedTitle,
            Genre = args.Genre ?? "东方玄幻",
            Description = args.Description ?? "",
            WritingStyle = args.WritingStyle ?? "",
            CreationStage = stage,
            Premise = args.Premise ?? "",
            CoreSparks = args.CoreSparks ?? [],
            GenrePromise = args.GenrePromise ?? "",
            MustKeep = args.MustKeep ?? [],
        };
        await store.SaveNovel(novel);
        return Ok($"小说「{novel.Title}」创建成功 (ID: {novel.Id})", novel.Id, novel.Title);
    }

    /// <summary>
    /// 修改小说项目（部分更新）：只写传入的字段，未传字段保持原值。
    /// 总纲（outline）是「大纲一层」——全书走向/主题/核心冲突/结局方向，只有本操作用户/模型能写。
    /// </summary>
    private async Task<AgentToolResult<ManageNovelDetails>> Update(ManageNovelParams args)
    {
        if (string.IsNullOrEmpty(args.NovelId))
            return Error("修改小说需要 novel-id");

        var novel = await ResolveNovel(args);
        if (novel is null)
            return Error($"小说 {args.NovelId} 不存在（可用 list 查看 ID 或直接传标题）");

        var changed = new List<string>();
        if (!string.IsNullOrWhiteSpace(args.Title))
        {
            var title = args.Title.Trim();
            var novels = await store.GetAllNovels();
            if (
                novels.Any(n =>
                    n.Id != novel.Id
                    && string.Equals(n.Title.Trim(), title, StringComparison.OrdinalIgnoreCase)
                )
            )
                return Error($"小说标题「{title}」已存在，请换一个标题");
            novel.Title = title;
            changed.Add("标题");
        }
        if (!string.IsNullOrWhiteSpace(args.Genre))
        {
            novel.Genre = args.Genre!;
            changed.Add("类型");
        }
        if (args.Description is not null)
        {
            novel.Description = args.Description;
            changed.Add("简介");
        }
        if (args.WritingStyle is not null)
        {
            novel.WritingStyle = args.WritingStyle;
            changed.Add("风格");
        }
        if (args.Outline is not null)
        {
            novel.Outline = args.Outline;
            changed.Add($"总纲({args.Outline.Length} 字)");
        }
        if (args.Premise is not null)
        {
            novel.Premise = args.Premise;
            changed.Add($"一句话/立意({args.Premise.Length} 字)");
        }
        if (args.CoreSparks is not null)
        {
            novel.CoreSparks = args
                .CoreSparks.Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .ToList();
            changed.Add($"核心高能({novel.CoreSparks.Count} 条)");
        }
        if (args.GenrePromise is not null)
        {
            novel.GenrePromise = args.GenrePromise;
            changed.Add($"题材承诺({args.GenrePromise.Length} 字)");
        }
        if (args.MustKeep is not null)
        {
            novel.MustKeep = args
                .MustKeep.Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .ToList();
            changed.Add($"必须保留({novel.MustKeep.Count} 条)");
        }

        IntentGateResult? gate = null;
        NovelStage? targetStage = null;
        if (args.Stage is not null)
        {
            if (!NovelStageExtensions.TryParseNovelStage(args.Stage, out var stage))
                return Error(
                    $"无效创作阶段「{args.Stage}」。支持: spark/premise/setup/outline/draft/revision"
                );
            var full = await store.GetNovel(novel.Id) ?? novel;
            // 同一 update 里写入的意图字段要先进入 gate 预览，不能拿旧盘面判定。
            full.Premise = novel.Premise;
            full.CoreSparks = novel.CoreSparks;
            full.GenrePromise = novel.GenrePromise;
            full.MustKeep = novel.MustKeep;
            var volumes = await store.GetVolumes(novel.Id);
            gate = IntentGate.Evaluate(full, volumes, novel.CreationStage, stage);
            targetStage = stage;
            changed.Add($"创作阶段({stage.ToDisplayName()})");
        }

        if (changed.Count == 0)
            return Error(
                "修改小说需要至少一个字段（title/genre/description/writing_style/outline/premise/"
                    + "core_sparks/genre_promise/must_keep/stage）"
            );

        if (gate is { HasIssues: true } && !args.AcknowledgeGate)
        {
            return Error(
                FormatGate(gate)
                    + "\n阶段未切换。请把预览给作者确认；确认后带 acknowledge-gate=true 再执行 update。"
            );
        }

        if (targetStage is { } confirmedStage)
            novel.CreationStage = confirmedStage;
        await store.SaveNovel(novel);
        var text = $"小说「{novel.Title}」已更新: {string.Join("、", changed)}";
        if (gate is not null)
            text += "\n" + FormatGate(gate);
        return Ok(text, novel.Id, novel.Title);
    }

    /// <summary>阶段门禁预览：只读，不切换阶段、不写意图字段。</summary>
    private async Task<AgentToolResult<ManageNovelDetails>> CheckStageAsync(ManageNovelParams args)
    {
        if (string.IsNullOrEmpty(args.NovelId))
            return Error("阶段门禁预览需要 novel-id");
        if (string.IsNullOrWhiteSpace(args.Stage))
            return Error("阶段门禁预览需要 stage（目标阶段）");
        if (!NovelStageExtensions.TryParseNovelStage(args.Stage, out var target))
            return Error(
                $"无效创作阶段「{args.Stage}」。支持: spark/premise/setup/outline/draft/revision"
            );

        var summary = await ResolveNovel(args);
        if (summary is null)
            return Error($"小说 {args.NovelId} 不存在（可用 list 查看 ID 或直接传标题）");
        var novel = await store.GetNovel(summary.Id) ?? summary;
        var volumes = await store.GetVolumes(novel.Id);
        var result = IntentGate.Evaluate(novel, volumes, novel.CreationStage, target);
        return Ok(FormatGate(result), novel.Id, novel.Title);
    }

    private static string FormatGate(IntentGateResult gate)
    {
        var header = $"阶段门禁（{gate.From.ToDisplayName()} → {gate.To.ToDisplayName()}）";
        if (!gate.HasIssues)
            return header + "：无待确认项。";
        var lines = gate.Issues.Select(issue => $"- [{issue.Code}] {issue.Message}");
        return header
            + "：\n"
            + string.Join("\n", lines)
            + "\n（仅提示，不自动改写；作者确认后带 acknowledge-gate=true 再 update stage。）";
    }

    /// <summary>
    /// 获取小说项目详情
    /// </summary>
    private async Task<AgentToolResult<ManageNovelDetails>> Get(ManageNovelParams args)
    {
        if (string.IsNullOrEmpty(args.NovelId))
            return Error("加载小说需要 novel-id");

        var novel = await ResolveNovel(args);
        if (novel is null)
            return Error($"小说 {args.NovelId} 不存在（可用 list 查看 ID 或直接传标题）");

        var outlineState = string.IsNullOrWhiteSpace(novel.Outline)
            ? "总纲未填写（可用 update 写入）"
            : $"总纲已填写 {novel.Outline.Length} 字";
        var text =
            $"已加载小说「{novel.Title}」(ID: {novel.Id}, 类型: {novel.Genre}, "
            + $"创作阶段: {novel.CreationStage.ToDisplayName()}, {outlineState})";
        if (!string.IsNullOrWhiteSpace(novel.Premise))
            text += $"\n一句话/立意: {novel.Premise}";
        if (novel.CoreSparks.Count > 0)
            text += $"\n核心高能: {string.Join("；", novel.CoreSparks.Take(5))}";
        if (!string.IsNullOrWhiteSpace(novel.GenrePromise))
            text += $"\n题材承诺: {novel.GenrePromise}";
        if (novel.MustKeep.Count > 0)
            text += $"\n必须保留: {string.Join("；", novel.MustKeep.Take(5))}";
        return Ok(text, novel.Id, novel.Title);
    }

    /// <summary>
    /// 删除小说项目
    /// </summary>
    private async Task<AgentToolResult<ManageNovelDetails>> Delete(ManageNovelParams args)
    {
        if (string.IsNullOrEmpty(args.NovelId))
            return Error("删除小说需要 novel-id");

        var novel = await ResolveNovel(args);
        if (novel is null)
            return Error($"小说 {args.NovelId} 不存在（可用 list 查看 ID 或直接传标题）");

        var title = novel.Title;
        await store.DeleteNovel(novel.Id);
        return Ok($"小说「{title}」已删除", novel.Id);
    }

    /// <summary>
    /// 列出所有小说项目
    /// </summary>
    private async Task<AgentToolResult<ManageNovelDetails>> List(ManageNovelParams args)
    {
        var novels = await store.GetAllNovels();
        var lines = novels.Select(n => $"- {n.Title} (ID: {n.Id}, 类型: {n.Genre})");
        var text = novels.Count == 0 ? "暂无小说项目" : string.Join("\n", lines);
        return Ok(text, count: novels.Count);
    }

    /// <summary>
    /// 将小说 ID 或标题解析为真实小说。
    /// </summary>
    private async Task<Novel?> ResolveNovel(ManageNovelParams args)
    {
        if (string.IsNullOrEmpty(args.NovelId))
            return null;
        var novels = await store.GetAllNovels();
        return ManageHelper.ResolveByIdOrName(novels, args.NovelId, n => n.Id, n => n.Title);
    }

    /// <summary>
    /// 构建成功响应
    /// </summary>
    private static AgentToolResult<ManageNovelDetails> Ok(
        string text,
        string? id = null,
        string? name = null,
        int count = 0
    ) =>
        new()
        {
            Content = [new TextContent(text)],
            Details = new ManageNovelDetails
            {
                Id = id ?? "",
                Title = name ?? "",
                Count = count,
            },
        };

    /// <summary>
    /// 构建错误响应
    /// </summary>
    private static AgentToolResult<ManageNovelDetails> Error(string msg) =>
        new() { Content = [new TextContent(msg)], IsError = true };
}

public sealed record ManageNovelParams
{
    [Description("操作: create / update / gate / get / delete / list")]
    public string Action { get; init; } = "list";

    [Description("小说项目ID（update/get/delete 时必填；也支持直接传小说标题）")]
    public string? NovelId { get; init; }

    [Description("小说标题（create 时必填）")]
    public string? Title { get; init; }

    [Description("小说类型/流派，如「科幻」「奇幻」「推理」")]
    public string? Genre { get; init; }

    [Description("小说简介/概要描述。写具体设定和核心冲突")]
    public string? Description { get; init; }

    [Description("写作风格描述，如「古龙风格」「村上春树风格」")]
    public string? WritingStyle { get; init; }

    /// <summary>
    /// 总纲（大纲一层）：全书走向/主题/核心冲突/结局方向。作者内部规划，可含剧透。
    /// 只有 update 会写入；卷纲（二层）与章节细纲（三层）分别走 manage_volume / write_chapter。
    /// </summary>
    [Description("总纲（大纲一层）：全书走向/主题/核心冲突/结局方向；update 时写入，可含剧透")]
    public string? Outline { get; init; }

    [Description("一句话故事/立意：主角、欲望、阻力、代价、正负价值；作者意图")]
    public string? Premise { get; init; }

    [Description("核心高能画面/情绪瞬间（3–5 条）；作者意图，不得自动删除")]
    public List<string>? CoreSparks { get; init; }

    [Description("题材承诺：频道/品类/目标读者/卖点/金手指/代入感/爽点类型")]
    public string? GenrePromise { get; init; }

    [Description("必须保留的关系/台词/意象；自动改写保护清单")]
    public List<string>? MustKeep { get; init; }

    [Description(
        "创作阶段: spark（灵感）/ premise（卖点）/ setup（设定）/ outline（大纲）/ draft（正文连载，静默）/ revision（修订）。create 默认 spark；update 可切换。"
    )]
    public string? Stage { get; init; }

    [Description("阶段门禁有提示时，作者确认后才允许切换；确认后传 true（不要自动替作者确认）。")]
    public bool AcknowledgeGate { get; init; }
}

public sealed record ManageNovelDetails : INovelDetails
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public int Count { get; init; }
}
