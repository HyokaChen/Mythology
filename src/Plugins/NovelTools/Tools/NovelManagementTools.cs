using System.ComponentModel;
using Core.Data;
using Core.Evolution;
using Core.Prose;
using Core.Shared;
using Core.Tools;
using Core.Vector;

namespace Plugins.NovelTools.Tools;

// ── 4.2.1 项目管理（独立工具，未被 manage_novel 吸收） ──

/// <summary>
/// 项目摘要工具：获取项目统计（总字数、章节数、角色数等）
/// </summary>
public sealed class GetProjectSummaryTool(INovelStore store)
    : AgentTool<GetProjectSummaryParams, ProjectSummary>
{
    /// <summary>工具唯一标识符</summary>
    public override string Name => "get_project_summary";
    public override string[] Aliases => ["项目摘要", "小说概况", "总结"];
    public override string[] ExampleQueries => ["看看小说的整体情况"];

    /// <summary>工具显示名称</summary>
    public override string Label => "项目摘要";
    public override string Description => "获取项目统计（总字数、章节数、角色数等）";
    public override ToolCategory Category => ToolCategory.ChapterManagement;

    /// <summary>
    /// 执行项目摘要查询
    /// </summary>
    /// <param name="toolCallId">工具调用ID</param>
    /// <param name="args">查询参数</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="onUpdate">进度更新回调</param>
    /// <returns>项目摘要</returns>
    public override async Task<AgentToolResult<ProjectSummary>> ExecuteAsync(
        string toolCallId,
        GetProjectSummaryParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<ProjectSummary>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        var novel = await store.GetNovelSummary(args.NovelId, ct);
        ThrowIfCancelled(ct);
        if (novel is null)
            return new AgentToolResult<ProjectSummary>
            {
                Content = [new TextContent($"小说 {args.NovelId} 不存在")],
                IsError = true,
            };
        var chapterCountTask = store.GetChapterCount(args.NovelId, ct);
        var characterCountTask = store.GetCharacterCount(args.NovelId, ct);
        var totalWordCountTask = store.GetTotalWordCount(args.NovelId, ct);
        await Task.WhenAll(chapterCountTask, characterCountTask, totalWordCountTask);
        ThrowIfCancelled(ct);
        var summary = new ProjectSummary
        {
            Title = novel.Title,
            ChapterCount = chapterCountTask.Result,
            CharacterCount = characterCountTask.Result,
            TotalWordCount = totalWordCountTask.Result,
        };
        return new AgentToolResult<ProjectSummary>
        {
            Content =
            [
                new TextContent(
                    $"项目「{summary.Title}」: {summary.ChapterCount} 章, "
                        + $"{summary.CharacterCount} 个角色, 共 {summary.TotalWordCount} 字"
                ),
            ],
            Details = summary,
        };
    }
}

public sealed record GetProjectSummaryParams
{
    [Description("小说项目ID，留空则自动使用当前项目")]
    public string NovelId { get; init; } = "";
}

public sealed record ProjectSummary
{
    public string Title { get; init; } = "";
    public int ChapterCount { get; init; }
    public int CharacterCount { get; init; }
    public int TotalWordCount { get; init; }
}

// ── 4.2.2 章节与大纲 ──

/// <summary>
/// 演化记录安全包装（entity-evolution-lifecycle §4.1/§4.2）：L0 扫描失败只丢打底数据、
/// 不阻断写作主流程；OperationCanceledException 照常上抛（用户取消语义优先）。
/// </summary>
internal static class EvolutionHook
{
    public static async Task RecordEvolutionSafeAsync(
        INovelStore store,
        string novelId,
        Chapter chapter,
        CancellationToken ct
    )
    {
        try
        {
            await AppearanceEvolutionRecorder.RecordChapterAsync(store, novelId, chapter, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // 演化记录是派生增强（L0 可重建）：静默降级，写作主流程不受影响
        }
    }
}

public sealed class WriteChapterTool(
    INovelStore store,
    RetrievalKernel? kernel = null,
    IProseHarness? proseHarness = null
) : AgentTool<WriteChapterParams, ChapterDetails>
{
    /// <summary>工具唯一标识符</summary>
    public override string Name => "write_chapter";
    public override string[] Aliases => ["写章节", "写作", "续写", "更新章节"];
    public override string[] ExampleQueries => ["继续写第三章", "把第二章扩展两千字"];

    /// <summary>工具显示名称</summary>
    public override string Label => "写章节";
    public override string Description =>
        "创建或更新章节内容；新建章节必须传 volume-id，不能落到未分卷";
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential; // 写入类：强制串行防并发写冲突
    public override ToolCategory Category => ToolCategory.FileEdit;

    /// <summary>
    /// 执行写章节操作
    /// </summary>
    /// <param name="toolCallId">工具调用ID</param>
    /// <param name="args">写作参数</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="onUpdate">进度更新回调</param>
    /// <returns>写作结果</returns>
    public override async Task<AgentToolResult<ChapterDetails>> ExecuteAsync(
        string toolCallId,
        WriteChapterParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<ChapterDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        // 正文候选原样进入 AI 分隔符 harness；由它通读全章后决定保留/新增/删除独立分隔符。
        // 这里不做正则检测、固定数量或密度收敛。
        var candidateContent = args.Content ?? "";
        EditHunk[]? hunks = null;
        var novel = await store.GetNovel(args.NovelId, ct);
        if (
            novel is
            {
                CreationStage: NovelStage.Spark
                    or NovelStage.Premise
                    or NovelStage.Setup
                    or NovelStage.Outline,
            }
        )
        {
            return VolumeError(
                $"当前创作阶段为 {novel.CreationStage.ToDisplayName()}，不能直接写正文。"
                    + "先用 manage_novel action=gate stage=draft 预览门禁，作者确认后 update stage=draft acknowledge-gate=true。"
            );
        }
        var existingChapters = await store.GetChapters(args.NovelId, ct);
        ThrowIfCancelled(ct);
        Chapter? existing;
        if (!string.IsNullOrWhiteSpace(args.ChapterId))
        {
            var lookup = NovelReferenceResolver.FindChapterLookup(existingChapters, args.ChapterId);
            if (lookup.Value is null)
                return VolumeError(
                    $"{lookup.Error}。可用章节：{FormatChapterChoices(existingChapters)}"
                );
            existing = lookup.Value;
        }
        else
        {
            existing = existingChapters.Find(c => c.Title == args.Title && c.Order == args.Order);
        }

        var volumes = await store.GetVolumes(args.NovelId, ct);
        ThrowIfCancelled(ct);
        string? volumeId = null;
        if (!string.IsNullOrWhiteSpace(args.VolumeId))
        {
            var lookup = NovelReferenceResolver.FindVolumeLookup(volumes, args.VolumeId);
            if (lookup.Value is null)
                return VolumeError(
                    $"{lookup.Error}，章节未保存。可用分卷：{FormatVolumeChoices(volumes)}"
                );
            volumeId = lookup.Value.Id;
        }

        if (existing is not null)
        {
            // 显式传 volume-id = 移动章节；不传则保留原有分卷归属。
            if (volumeId is not null)
                existing.VolumeId = volumeId;
            if (args.Retention is not null)
                existing.Retention = args.Retention;
            // 复用已有章节：保留 ID、CreatedAt、Status，只更新内容和元数据。
            // 保存前交给 AI 分隔符 harness 通读全章；它拥有最终决定权。
            var reviewed = await ProseHarnessRunner.ReviewAsync(
                proseHarness,
                store,
                args.NovelId,
                existing.Id,
                existing.Order,
                existing.Title,
                existing.Summary,
                candidateContent,
                "update",
                ct
            );
            var content = reviewed.Content;
            hunks = [EditHunk.FromFullContent(existing.Content, content)];
            existing.Content = content;
            await store.SaveChapter(existing, ct);
            ThrowIfCancelled(ct);
            if (kernel is not null)
            {
                var (doc, chunks) = kernel.Builder.BuildChapterBodyChunks(existing);
                await kernel.IndexDocumentAsync(doc, chunks, ct);
            }
            await EvolutionHook.RecordEvolutionSafeAsync(store, args.NovelId, existing, ct);
            ThrowIfCancelled(ct);
            var wordCount = content.Length;
            return new AgentToolResult<ChapterDetails>
            {
                Content =
                [
                    new TextContent(
                        $"章节「{existing.Title}」已保存 ({wordCount} 字{reviewed.ToolNote})"
                    ),
                ],
                Details = new ChapterDetails
                {
                    Id = existing.Id,
                    WordCount = wordCount,
                    Hunks = hunks,
                },
            };
        }

        // 新章节才创建：必须有明确分卷，禁止静默落到「未分卷」后让作者手动搬。
        if (volumeId is null)
            return VolumeError(
                "新建章节必须提供 volume-id，章节未保存。"
                    + $"可用分卷：{FormatVolumeChoices(volumes)}"
            );
        if (args.Order <= 0)
            return VolumeError("新建章节必须提供有效 order（从 1 开始），章节未保存。");
        if (string.IsNullOrWhiteSpace(args.Title))
            return VolumeError("新建章节必须提供 title，章节未保存。");
        if (existingChapters.Any(c => c.Order == args.Order))
            return VolumeError(
                $"第 {args.Order} 章已存在，章节未保存。请换一个全局序号。"
                    + $"现有章节：{FormatChapterChoices(existingChapters)}"
            );

        // 新章节也先让 AI harness 通读；它决定独立分隔符，不按固定数量或密度。
        var reviewedNew = await ProseHarnessRunner.ReviewAsync(
            proseHarness,
            store,
            args.NovelId,
            "",
            args.Order,
            args.Title.Trim(),
            "",
            candidateContent,
            "write",
            ct
        );
        var chapter = new Chapter
        {
            NovelId = args.NovelId,
            Title = args.Title.Trim(),
            Order = args.Order,
            Content = reviewedNew.Content,
            Status = ChapterStatus.Draft,
            VolumeId = volumeId,
            Retention = args.Retention ?? "",
        };
        await store.SaveChapter(chapter, ct);
        ThrowIfCancelled(ct);
        if (kernel is not null)
        {
            var (doc, chunks) = kernel.Builder.BuildChapterBodyChunks(chapter);
            await kernel.IndexDocumentAsync(doc, chunks, ct);
        }
        await EvolutionHook.RecordEvolutionSafeAsync(store, args.NovelId, chapter, ct);
        ThrowIfCancelled(ct);
        var wordCount2 = reviewedNew.Content.Length;
        return new AgentToolResult<ChapterDetails>
        {
            Content =
            [
                new TextContent(
                    $"章节「{chapter.Title}」已保存 ({wordCount2} 字{reviewedNew.ToolNote})"
                ),
            ],
            Details = new ChapterDetails
            {
                Id = chapter.Id,
                WordCount = wordCount2,
                Hunks = hunks,
            },
        };
    }

    private static AgentToolResult<ChapterDetails> VolumeError(string message) =>
        new() { Content = [new TextContent(message)], IsError = true };

    private static string FormatVolumeChoices(IReadOnlyList<Volume> volumes) =>
        volumes.Count == 0
            ? "当前没有分卷，请先调用 manage_volume 建卷"
            : string.Join(
                "、",
                volumes.OrderBy(v => v.Order).Select(v => $"第{v.Order}卷 {v.Name} [ID:{v.Id}]")
            );

    private static string FormatChapterChoices(IReadOnlyList<Chapter> chapters) =>
        chapters.Count == 0
            ? "当前没有章节"
            : string.Join(
                "、",
                chapters.OrderBy(c => c.Order).Select(c => $"第{c.Order}章 {c.Title} [ID:{c.Id}]")
            );
}

public sealed record WriteChapterParams
{
    [Description("小说项目ID，留空则自动使用当前项目")]
    public string NovelId { get; init; } = "";

    [Description(
        "章节标题：名字不是说明，2~8 字具体名词短语；不加破折号/冒号解释，不写成一句话梗概"
    )]
    public string Title { get; init; } = "";

    [Description("要覆盖的章节ID。提供后按ID更新，留空则按标题和序号匹配或创建新章节")]
    public string? ChapterId { get; init; }

    [Description("章节序号（从 1 开始）")]
    public int Order { get; init; }

    [Description(
        "所属分卷 ID（新章节必填；从 <novel_context> 或 get_outline 的 [ID:…] 读取。更新已有章节时留空则保留原分卷）"
    )]
    public string VolumeId { get; init; } = "";

    [Description(
        "章节正文内容。必须去除 AI 味道：不用「此外/至关重要/充满活力的/标志着/象征着」等词"
    )]
    public string Content { get; init; } = "";

    [Description("本章追读任务 / 章末落点 / 断章类型；作者意图，自动检查不得改写")]
    public string? Retention { get; init; }
}

public sealed record ChapterDetails : IDiffDetails, IChapterWriteResult
{
    public string Id { get; init; } = "";
    public int WordCount { get; init; }

    /// <summary>
    /// Diff hunks for TUI rendering. Null when creating a new chapter (no prior content).
    /// Uses truncated hunks to avoid storing full chapter content in memory.
    /// </summary>
    public EditHunk[]? Hunks { get; init; }

    // IDiffDetails — ChapterDetails 无 Path 概念，返回 null
    string? IDiffDetails.Path => null;
}

/// <summary>
/// 获取大纲工具：获取当前小说的章节大纲
/// </summary>
public sealed class GetOutlineTool(INovelStore store) : AgentTool<GetOutlineParams, OutlineDetails>
{
    /// <summary>工具唯一标识符</summary>
    public override string Name => "get_outline";
    public override string[] Aliases => ["查看大纲", "大纲内容"];
    public override string[] ExampleQueries => ["查看当前大纲"];

    /// <summary>工具显示名称</summary>
    public override string Label => "获取大纲";
    public override string Description => "获取当前小说的章节大纲";
    public override ToolCategory Category => ToolCategory.ChapterManagement;

    /// <summary>
    /// 执行获取大纲操作
    /// </summary>
    /// <param name="toolCallId">工具调用ID</param>
    /// <param name="args">查询参数</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="onUpdate">进度更新回调</param>
    /// <returns>大纲详情</returns>
    public override async Task<AgentToolResult<OutlineDetails>> ExecuteAsync(
        string toolCallId,
        GetOutlineParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<OutlineDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        var chapters = await store.GetChapters(args.NovelId, ct);
        ThrowIfCancelled(ct);

        var volumes = await store.GetVolumes(args.NovelId, ct);

        // 大纲三层共用本工具：一层=总纲（Novel.Outline）、二层=卷纲（卷行 + 卷梗概）、三层=章节细纲（章行 + 梗概）
        var lines = new List<string>();
        var novel = await store.GetNovel(args.NovelId, ct);
        if (novel is not null)
        {
            lines.Add("📖 总纲（大纲一层）");
            lines.Add(
                string.IsNullOrWhiteSpace(novel.Outline)
                    ? "  （未填写：全书走向/主题/核心冲突/结局方向。可用 manage_novel action=update outline=… 写入）"
                    : novel.Outline.ReplaceLineEndings("\n  ")
            );
            lines.Add("");
            if (
                !string.IsNullOrWhiteSpace(novel.Premise)
                || novel.CoreSparks.Count > 0
                || !string.IsNullOrWhiteSpace(novel.GenrePromise)
                || novel.MustKeep.Count > 0
            )
            {
                lines.Add("🎯 意图账本（作者拥有，自动增强只能给候选）");
                if (!string.IsNullOrWhiteSpace(novel.Premise))
                    lines.Add("  一句话/立意: " + novel.Premise.ReplaceLineEndings("\n  "));
                if (novel.CoreSparks.Count > 0)
                    lines.Add("  核心高能: " + string.Join("；", novel.CoreSparks.Take(5)));
                if (!string.IsNullOrWhiteSpace(novel.GenrePromise))
                    lines.Add("  题材承诺: " + novel.GenrePromise.ReplaceLineEndings("\n  "));
                if (novel.MustKeep.Count > 0)
                    lines.Add("  必须保留: " + string.Join("；", novel.MustKeep.Take(5)));
                lines.Add("");
            }
        }

        lines.Add("📚 分卷与章节（二层卷纲 / 三层章节细纲）");
        foreach (var volume in volumes.OrderBy(v => v.Order))
        {
            var inVolume = chapters.Where(c => c.VolumeId == volume.Id).OrderBy(c => c.Order);
            var chapterLines = inVolume.Select(FormatChapterLine).ToList();
            lines.Add(
                $"📦 第{volume.Order}卷 {volume.Name}（{chapterLines.Count}章）{FormatVolumeBrief(volume)} [ID:{volume.Id}]"
            );
            lines.AddRange(chapterLines.Select(l => "  " + l));
        }

        var unassigned = chapters
            .Where(c => string.IsNullOrEmpty(c.VolumeId) || volumes.All(v => v.Id != c.VolumeId))
            .OrderBy(c => c.Order)
            .ToList();
        if (volumes.Count > 0 && unassigned.Count > 0)
            lines.Add("（未分卷）");
        lines.AddRange(unassigned.Select(c => FormatChapterLine(c)));

        var text = chapters.Count == 0 ? "暂无章节" : string.Join("\n", lines);
        return new AgentToolResult<OutlineDetails>
        {
            Content = [new TextContent(text)],
            Details = new OutlineDetails
            {
                ChapterCount = chapters.Count,
                VolumeCount = volumes.Count,
            },
        };
    }

    /// <summary>章节行：`第N章 [id]: 标题 (状态, 字数) — 细纲梗概`（梗概非空时追加）。</summary>
    private static string FormatChapterLine(Chapter chapter)
    {
        var line =
            $"第{chapter.Order}章 [{chapter.Id}]: {chapter.Title} ({chapter.Status}, {chapter.Content.Length}字)";
        return string.IsNullOrWhiteSpace(chapter.Summary) ? line : $"{line} — {chapter.Summary}";
    }

    /// <summary>卷行尾部简报：梗概非空时追加。</summary>
    private static string FormatVolumeBrief(Volume volume) =>
        string.IsNullOrWhiteSpace(volume.Summary) ? "" : $" — {volume.Summary}";
}

public sealed record GetOutlineParams
{
    [Description("小说项目ID，留空则自动使用当前项目")]
    public string NovelId { get; init; } = "";
}

public sealed record OutlineDetails
{
    public int ChapterCount { get; init; }
    public int VolumeCount { get; init; }
}

/// <summary>
/// 读取章节工具：按章节 ID 或 novel-id + 章节号读取正文；只读，不修改。
/// </summary>
public sealed class ReadChapterTool(INovelStore store)
    : AgentTool<ReadChapterParams, ReadChapterDetails>
{
    public override string Name => "read_chapter";
    public override string[] Aliases =>
        ["get_chapter", "manage_chapter", "查看章节", "读取章节", "章节正文"];
    public override string[] ExampleQueries => ["查看第一章正文", "读取第3章内容"];
    public override string Label => "读取章节";
    public override string Description =>
        "读取指定章节正文（按章节 ID，或 novel-id + 章节号）。只读，不修改。"
        + "诊断/去AI味/check 由 diagnose_writing 或云端 story.check 直接读取章节，不需要先调用本工具；"
        + "改写前用本工具取正文，再用 rewrite_selection；不要用通用 read 按文件路径读取章节。";
    public override ToolCategory Category => ToolCategory.EntityRead;

    public override async Task<AgentToolResult<ReadChapterDetails>> ExecuteAsync(
        string toolCallId,
        ReadChapterParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<ReadChapterDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        var chapter = await store.GetChapter(args.ChapterId, ct);
        if (chapter is null && !string.IsNullOrWhiteSpace(args.NovelId))
        {
            var lookup = await NovelReferenceResolver.ChapterLookupAsync(
                store,
                args.NovelId,
                args.ChapterId,
                ct
            );
            chapter = lookup.Value;
        }
        ThrowIfCancelled(ct);
        if (chapter is null)
            return new AgentToolResult<ReadChapterDetails>
            {
                Content =
                [
                    new TextContent(
                        $"章节 {args.ChapterId} 不存在；按序号/标题读取时请同时提供 novel-id"
                    ),
                ],
                IsError = true,
            };

        var content = chapter.Content;
        return new AgentToolResult<ReadChapterDetails>
        {
            Content =
            [
                new TextContent(
                    string.IsNullOrEmpty(content)
                        ? $"第{chapter.Order}章「{chapter.Title}」暂无正文"
                        : content
                ),
            ],
            Details = new ReadChapterDetails
            {
                Id = chapter.Id,
                Title = chapter.Title,
                Order = chapter.Order,
                WordCount = content.Length,
            },
        };
    }
}

public sealed record ReadChapterParams
{
    [Description("章节 ID（GUID，如 7b2be66d2f56；也支持章节号如 1、2）")]
    public string ChapterId { get; init; } = "";

    [Description("小说 ID；chapter-id 传章节号时必填，用于按序号定位")]
    public string? NovelId { get; init; }
}

public sealed record ReadChapterDetails
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public int Order { get; init; }
    public int WordCount { get; init; }
}

/// <summary>
/// 导出章节工具：导出指定章节为 Markdown 文本
/// </summary>
public sealed class ExportChapterTool(INovelStore store)
    : AgentTool<ExportChapterParams, ExportChapterDetails>
{
    /// <summary>工具唯一标识符</summary>
    public override string Name => "export_chapter";

    /// <summary>工具显示名称</summary>
    public override string Label => "导出章节";
    public override string Description => "导出指定章节为 Markdown 文本";
    public override ToolCategory Category => ToolCategory.ChapterManagement;

    /// <summary>
    /// 执行导出章节操作
    /// </summary>
    /// <param name="toolCallId">工具调用ID</param>
    /// <param name="args">导出参数</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="onUpdate">进度更新回调</param>
    /// <returns>导出结果</returns>
    public override async Task<AgentToolResult<ExportChapterDetails>> ExecuteAsync(
        string toolCallId,
        ExportChapterParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<ExportChapterDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        var chapter = await store.GetChapter(args.ChapterId, ct);
        if (chapter is null && !string.IsNullOrWhiteSpace(args.NovelId))
        {
            var lookup = await NovelReferenceResolver.ChapterLookupAsync(
                store,
                args.NovelId,
                args.ChapterId,
                ct
            );
            chapter = lookup.Value;
        }
        ThrowIfCancelled(ct);
        if (chapter is null)
            return new AgentToolResult<ExportChapterDetails>
            {
                Content =
                [
                    new TextContent(
                        $"章节 {args.ChapterId} 不存在；按序号/标题导出时请同时提供 novel-id"
                    ),
                ],
                IsError = true,
            };
        var format = args.Format?.ToLowerInvariant() ?? "markdown";
        var output = format is "txt" or "text"
            ? $"{chapter.Title}\n\n{chapter.Content}"
            : $"# {chapter.Title}\n\n{chapter.Content}";
        return new AgentToolResult<ExportChapterDetails>
        {
            Content = [new TextContent(output)],
            Details = new ExportChapterDetails
            {
                Id = chapter.Id,
                Title = chapter.Title,
                WordCount = chapter.Content.Length,
            },
        };
    }
}

public sealed record ExportChapterParams
{
    [Description("章节ID（GUID，如 7b2be66d2f56；也支持章节号或标题）")]
    public string ChapterId { get; init; } = "";

    [Description("小说 ID；chapter-id 传章节号/标题时必填")]
    public string? NovelId { get; init; }

    [Description("导出格式，支持 markdown 或 txt")]
    public string? Format { get; init; }
}

public sealed record ExportChapterDetails
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public int WordCount { get; init; }
}

/// <summary>
/// 编辑文本工具：对已有章节文本执行插入、替换、删除操作
/// </summary>
public sealed class EditTextTool(
    INovelStore store,
    RetrievalKernel? kernel = null,
    IProseHarness? proseHarness = null
) : AgentTool<EditTextParams, EditTextDetails>
{
    /// <summary>工具唯一标识符</summary>
    public override string Name => "edit_text";
    public override string[] Aliases => ["修改文本", "改写", "编辑"];
    public override string[] ExampleQueries => ["修改第三章第三段的描写"];

    /// <summary>工具显示名称</summary>
    public override string Label => "编辑文本";
    public override string Description => "对已有章节文本执行插入、替换、删除操作";
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential; // 写入类：强制串行防并发写冲突
    public override ToolCategory Category => ToolCategory.FileEdit;

    /// <summary>
    /// 执行编辑文本操作
    /// </summary>
    /// <param name="toolCallId">工具调用ID</param>
    /// <param name="args">编辑参数</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="onUpdate">进度更新回调</param>
    /// <returns>编辑结果</returns>
    public override async Task<AgentToolResult<EditTextDetails>> ExecuteAsync(
        string toolCallId,
        EditTextParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<EditTextDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        if (string.IsNullOrWhiteSpace(args.ChapterId))
            return Error("编辑文本需要 chapter-id");

        var chapter = await store.GetChapter(args.ChapterId, ct);
        if (chapter is null && !string.IsNullOrWhiteSpace(args.NovelId))
        {
            var lookup = await NovelReferenceResolver.ChapterLookupAsync(
                store,
                args.NovelId,
                args.ChapterId,
                ct
            );
            chapter = lookup.Value;
        }
        ThrowIfCancelled(ct);
        if (chapter is null)
            return Error($"章节 {args.ChapterId} 不存在；按序号/标题编辑时请同时提供 novel-id");

        var originalContent = chapter.Content;
        var content = originalContent;
        var operation = (args.Operation ?? "replace").Trim().ToLowerInvariant();
        var oldText = args.OldText ?? "";
        var newText = args.NewText ?? "";
        EditHunk? hunk = null;

        switch (operation)
        {
            case "replace":
            {
                if (string.IsNullOrEmpty(oldText))
                    return Error("replace 操作需要 old-text");
                if (!content.Contains(oldText, StringComparison.Ordinal))
                    return Error("未找到匹配的旧文本");
                if (oldText == newText)
                    return Error("旧文本与新文本相同，未产生修改");

                var idx = content.IndexOf(oldText, StringComparison.Ordinal);
                var oldStartLine = content[..idx].Count(c => c == '\n') + 1;
                hunk = new EditHunk
                {
                    OldStartLine = oldStartLine,
                    OldText = oldText,
                    NewText = newText,
                };
                content = content.Replace(oldText, newText, StringComparison.Ordinal);
                break;
            }
            case "insert":
            {
                if (string.IsNullOrEmpty(newText))
                    return Error("insert 操作需要 new-text");

                var pos = Math.Clamp(args.Position ?? content.Length, 0, content.Length);
                var oldStartLine =
                    content[..Math.Min(pos, content.Length)].Count(c => c == '\n') + 1;
                hunk = new EditHunk
                {
                    OldStartLine = oldStartLine,
                    OldText = "",
                    NewText = newText,
                };
                content = string.Concat(content.AsSpan(0, pos), newText, content.AsSpan(pos));
                break;
            }
            case "delete":
            {
                if (string.IsNullOrEmpty(oldText))
                    return Error("delete 操作需要 old-text");
                if (!content.Contains(oldText, StringComparison.Ordinal))
                    return Error("未找到匹配的旧文本");

                var idx = content.IndexOf(oldText, StringComparison.Ordinal);
                var oldStartLine = content[..idx].Count(c => c == '\n') + 1;
                hunk = new EditHunk
                {
                    OldStartLine = oldStartLine,
                    OldText = oldText,
                    NewText = "",
                };
                content = content.Replace(oldText, "", StringComparison.Ordinal);
                break;
            }
            default:
                return Error($"未知 operation: {args.Operation}。支持 replace/insert/delete");
        }

        // 保存前由 AI 分隔符 harness 通读最终正文，自主决定保留/新增/删除独立分隔符。
        // harness 不可用或失败时按候选正文保存；这里不做任何本地密度/数量兜底。
        var reviewed = await ProseHarnessRunner.ReviewAsync(
            proseHarness,
            store,
            chapter.NovelId,
            chapter.Id,
            chapter.Order,
            chapter.Title,
            chapter.Summary,
            content,
            "edit",
            ct
        );
        var reviewedContent = reviewed.Content;
        if (!string.Equals(reviewedContent, content, StringComparison.Ordinal) && hunk is not null)
            hunk = EditHunk.FromFullContent(originalContent, reviewedContent);
        content = reviewedContent;
        chapter.Content = content;
        await store.SaveChapter(chapter, ct);
        if (kernel is not null)
        {
            var (doc, chunks) = kernel.Builder.BuildChapterBodyChunks(chapter);
            await kernel.IndexDocumentAsync(doc, chunks, ct);
        }
        return new AgentToolResult<EditTextDetails>
        {
            Content =
            [
                new TextContent(
                    $"章节「{chapter.Title}」文本已更新 ({content.Length} 字{reviewed.ToolNote})"
                ),
            ],
            Details = new EditTextDetails
            {
                Id = chapter.Id,
                NewLength = content.Length,
                Hunks = hunk is not null ? [hunk] : null,
            },
        };
    }

    private static AgentToolResult<EditTextDetails> Error(string message) =>
        new() { Content = [new TextContent(message)], IsError = true };
}

public sealed record EditTextParams
{
    [Description("章节ID；也支持章节号或标题（需同时提供 novel-id）")]
    public string ChapterId { get; init; } = "";

    [Description("小说 ID；chapter-id 传章节号/标题时必填")]
    public string? NovelId { get; init; }

    [Description("操作类型：replace（替换）/ insert（插入）/ delete（删除）")]
    public string? Operation { get; init; }

    [Description("要匹配的旧文本（replace/delete 操作时必填）")]
    public string? OldText { get; init; }

    [Description("新文本（replace/insert 操作时必填）")]
    public string? NewText { get; init; }

    [Description("插入位置字符索引（insert 操作时可选，默认末尾）")]
    public int? Position { get; init; }
}

public sealed record EditTextDetails : IDiffDetails
{
    public string Id { get; init; } = "";
    public int NewLength { get; init; }

    /// <summary>
    /// Structured diff data for the edit operation.
    /// Null when no edit was applied.
    /// </summary>
    public EditHunk[]? Hunks { get; init; }

    // IDiffDetails — EditTextDetails 无 Path 概念，返回 null
    string? IDiffDetails.Path => null;
}

/// <summary>
/// 获取字数工具：获取项目或指定章节的字数
/// </summary>
public sealed class GetWordCountTool(INovelStore store)
    : AgentTool<GetWordCountParams, WordCountDetails>
{
    /// <summary>工具唯一标识符</summary>
    public override string Name => "get_word_count";
    public override string[] Aliases => ["字数", "统计"];
    public override string[] ExampleQueries => ["当前写了多少字"];

    /// <summary>工具显示名称</summary>
    public override string Label => "获取字数";
    public override string Description => "获取项目或指定章节的字数";
    public override ToolCategory Category => ToolCategory.ChapterManagement;

    /// <summary>
    /// 执行获取字数操作
    /// </summary>
    /// <param name="toolCallId">工具调用ID</param>
    /// <param name="args">查询参数</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="onUpdate">进度更新回调</param>
    /// <returns>字数统计结果</returns>
    public override async Task<AgentToolResult<WordCountDetails>> ExecuteAsync(
        string toolCallId,
        GetWordCountParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<WordCountDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        if (!string.IsNullOrEmpty(args.ChapterId))
        {
            var chapter = await store.GetChapter(args.ChapterId, ct);
            if (chapter is null && !string.IsNullOrWhiteSpace(args.NovelId))
            {
                var lookup = await NovelReferenceResolver.ChapterLookupAsync(
                    store,
                    args.NovelId,
                    args.ChapterId,
                    ct
                );
                chapter = lookup.Value;
            }
            ThrowIfCancelled(ct);
            if (chapter is null)
                return new AgentToolResult<WordCountDetails>
                {
                    Content =
                    [
                        new TextContent(
                            $"章节 {args.ChapterId} 不存在；按序号/标题统计时请同时提供 novel-id"
                        ),
                    ],
                    IsError = true,
                };
            return new AgentToolResult<WordCountDetails>
            {
                Content =
                [
                    new TextContent($"章节「{chapter.Title}」共 {chapter.Content.Length} 字"),
                ],
                Details = new WordCountDetails { Count = chapter.Content.Length },
            };
        }

        var total = await store.GetTotalWordCount(args.NovelId, ct);
        ThrowIfCancelled(ct);
        return new AgentToolResult<WordCountDetails>
        {
            Content = [new TextContent($"项目共 {total} 字")],
            Details = new WordCountDetails { Count = total },
        };
    }
}

public sealed record GetWordCountParams
{
    [Description("小说项目ID，留空则自动使用当前项目")]
    public string NovelId { get; init; } = "";

    [Description("可选：指定章节ID；也支持章节号或标题（需同时提供 novel-id）")]
    public string? ChapterId { get; init; }
}

public sealed record WordCountDetails
{
    public int Count { get; init; }
}

// ── 章节状态管理 ──

/// <summary>
/// 设置章节状态工具（draft/published）——发布/撤回的唯一工具入口。
/// 发布会应用待生效变化与联动；撤回按变更集精确回滚。
/// </summary>
public sealed class SetChapterStatusTool(INovelStore store)
    : AgentTool<SetChapterStatusParams, ChapterStatusDetails>
{
    /// <summary>工具唯一标识符</summary>
    public override string Name => "set_chapter_status";

    /// <summary>工具显示名称</summary>
    public override string Label => "设置章节状态";
    public override string Description =>
        "设置章节状态：draft（草稿）/ published（发布）。发布会应用待生效变化与联动；撤回自动回滚。";
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential; // 写入类：强制串行防并发写冲突
    public override ToolCategory Category => ToolCategory.ChapterManagement;

    public override async Task<AgentToolResult<ChapterStatusDetails>> ExecuteAsync(
        string toolCallId,
        SetChapterStatusParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<ChapterStatusDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        var novelId = args.NovelId;
        var lookup = await NovelReferenceResolver.ChapterLookupAsync(
            store,
            novelId,
            args.ChapterId,
            ct
        );
        var chapter = lookup.Value;
        ThrowIfCancelled(ct);
        if (chapter is null)
            return Error(lookup.Error ?? $"章节 {args.ChapterId} 不存在");

        var target = args.Status?.Trim().ToLowerInvariant() switch
        {
            "draft" or "草稿" => ChapterStatus.Draft,
            "published" or "publish" or "发布" => ChapterStatus.Published,
            _ => (ChapterStatus?)null,
        };
        if (target is null)
            return Error($"无效状态: {args.Status}。仅支持: draft, published");
        if (chapter.Status == target)
            return Error($"章节「{chapter.Title}」已经是 {chapter.Status}");

        var service = new Core.Evolution.ChapterLifecycleService(store);
        if (target == ChapterStatus.Published)
        {
            var preview = await service.PreviewPublishAsync(novelId, chapter.Id, ct);
            var blocking = preview.ValidationIssues.Where(i => i.BlocksPublish).ToList();
            if (blocking.Count > 0)
            {
                return Error(
                    "发布预检未通过：" + string.Join("；", blocking.Take(5).Select(i => i.Message))
                );
            }
            var result = await service.PublishAsync(
                novelId,
                chapter.Id,
                new Core.Evolution.PublishOptions(),
                ct
            );
            if (!result.Success)
                return Error(result.Error ?? "发布失败");

            var warnings =
                result.Warnings.Count == 0
                    ? ""
                    : "；警告：" + string.Join("；", result.Warnings.Take(5));
            return new AgentToolResult<ChapterStatusDetails>
            {
                Content =
                [
                    new TextContent(
                        $"已发布「{chapter.Title}」：待生效变化 {preview.PendingChanges.Count} 条，"
                            + $"联动 {result.AppliedSuggestionCount} 条，新建纪念地 {result.CreatedEntityCount} 个{warnings}"
                    ),
                ],
                Details = new ChapterStatusDetails
                {
                    Id = chapter.Id,
                    OldStatus = ChapterStatus.Draft,
                    NewStatus = ChapterStatus.Published,
                    PendingCount = preview.PendingChanges.Count,
                    AppliedSuggestionCount = result.AppliedSuggestionCount,
                    ChangeSetId = result.ChangeSetId,
                    Warnings = result.Warnings,
                },
            };
        }

        var unpublish = await service.UnpublishAsync(novelId, chapter.Id, ct);
        if (!unpublish.Success)
            return Error(unpublish.Error ?? "撤回失败");
        return new AgentToolResult<ChapterStatusDetails>
        {
            Content =
            [
                new TextContent(
                    $"已撤回「{chapter.Title}」：回滚 {unpublish.RevertedEntries} 项变更"
                        + (
                            unpublish.Warnings.Count == 0
                                ? ""
                                : "；警告：" + string.Join("；", unpublish.Warnings)
                        )
                ),
            ],
            Details = new ChapterStatusDetails
            {
                Id = chapter.Id,
                OldStatus = ChapterStatus.Published,
                NewStatus = ChapterStatus.Draft,
                RevertedEntries = unpublish.RevertedEntries,
                Warnings = unpublish.Warnings,
            },
        };
    }

    private static AgentToolResult<ChapterStatusDetails> Error(string message) =>
        new() { Content = [new TextContent(message)], IsError = true };
}

public sealed record SetChapterStatusParams
{
    [Description("小说项目ID，留空则自动使用当前项目")]
    public string NovelId { get; init; } = "";

    [Description("章节ID（GUID，如 7b2be66d2f56；也支持章节号如 1、2）")]
    public string ChapterId { get; init; } = "";

    [Description("目标状态：draft（草稿）/ published（发布）")]
    public string? Status { get; init; }
}

public sealed record ChapterStatusDetails
{
    public string Id { get; init; } = "";
    public ChapterStatus OldStatus { get; init; }
    public ChapterStatus NewStatus { get; init; }
    public int PendingCount { get; init; }
    public int AppliedSuggestionCount { get; init; }
    public int RevertedEntries { get; init; }
    public string? ChangeSetId { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

// ── save_snapshot / branch diff ──

/// <summary>
/// 分支/替代方案快照：保存、列出、只读比较；不提供自动回滚/应用。
/// 快照落在小说目录 snapshots/{id}.json，比较只读当前/历史投影。
/// </summary>
public sealed class SaveSnapshotTool(INovelStore store)
    : AgentTool<SaveSnapshotParams, SnapshotDetails>
{
    public override string Name => "save_snapshot";
    public override string Label => "保存/比较分支快照";
    public override string Description =>
        "保存当前小说快照、列出快照或比较两个快照（含意图/大纲/实体元数据）；只读比较，不自动应用或回滚。";
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential;
    public override ToolCategory Category => ToolCategory.ChapterManagement;

    public override async Task<AgentToolResult<SnapshotDetails>> ExecuteAsync(
        string toolCallId,
        SaveSnapshotParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<SnapshotDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        if (string.IsNullOrWhiteSpace(args.NovelId))
            return Error("快照操作需要 novel-id（当前工具不猜项目）");
        return args.Action.Trim().ToLowerInvariant() switch
        {
            "" or "save" => await SaveAsync(args, ct),
            "list" => await ListAsync(args, ct),
            "diff" or "compare" or "preview" => await DiffAsync(args, ct),
            "prune" => await PruneAsync(args, ct),
            _ => Error($"未知快照操作: {args.Action}。支持: save/list/diff/prune"),
        };
    }

    private async Task<AgentToolResult<SnapshotDetails>> SaveAsync(
        SaveSnapshotParams args,
        CancellationToken ct
    )
    {
        var current = await LoadCurrentAsync(args.NovelId, ct);
        if (current is null)
            return Error($"小说 {args.NovelId} 不存在");
        var snapshotId = Guid.NewGuid().ToString("N")[..12];
        var snapshot = current with
        {
            Id = snapshotId,
            Label = string.IsNullOrWhiteSpace(args.Label) ? "手动快照" : args.Label.Trim(),
            CreatedAt = DateTimeOffset.UtcNow,
        };
        await store.SaveNovelSnapshotAsync(snapshot, ct);
        var totalWords = snapshot.Novel.Chapters.Sum(chapter => chapter.Content.Length);
        var text =
            $"分支快照 #{snapshot.Id} 已保存（{snapshot.Label}）：{snapshot.Novel.Chapters.Count} 章，"
            + $"{totalWords} 字。只读快照，不自动回滚；后续用 action=diff 比较。";
        return Ok(
            text,
            new SnapshotDetails
            {
                Action = "save",
                SnapshotId = snapshot.Id,
                ChapterCount = snapshot.Novel.Chapters.Count,
                CharacterCount = snapshot.Novel.Characters.Count,
                TotalWords = totalWords,
                SnapshotCount = (await store.GetNovelSnapshotsAsync(args.NovelId, ct)).Count,
            }
        );
    }

    private async Task<AgentToolResult<SnapshotDetails>> ListAsync(
        SaveSnapshotParams args,
        CancellationToken ct
    )
    {
        var snapshots = await store.GetNovelSnapshotsAsync(args.NovelId, ct);
        if (snapshots.Count == 0)
            return Ok(
                "暂无分支快照。用 action=save label=… 创建。",
                new SnapshotDetails { Action = "list" }
            );
        var lines = snapshots.Select(snapshot =>
            $"- #{snapshot.Id} | {snapshot.Label} | {snapshot.CreatedAt:yyyy-MM-dd HH:mm} | "
            + $"{snapshot.ChapterCount}章/{snapshot.TotalWords}字"
        );
        return Ok(
            "分支快照：\n" + string.Join("\n", lines),
            new SnapshotDetails { Action = "list", SnapshotCount = snapshots.Count }
        );
    }

    private async Task<AgentToolResult<SnapshotDetails>> DiffAsync(
        SaveSnapshotParams args,
        CancellationToken ct
    )
    {
        var current = await LoadCurrentAsync(args.NovelId, ct);
        if (current is null)
            return Error($"小说 {args.NovelId} 不存在");

        NovelSnapshot left;
        if (!string.IsNullOrWhiteSpace(args.SnapshotId))
        {
            left = await store.GetNovelSnapshotAsync(args.NovelId, args.SnapshotId, ct)
                ?? throw new InvalidOperationException($"快照 {args.SnapshotId} 不存在");
        }
        else
        {
            left = current;
        }

        NovelSnapshot right;
        if (!string.IsNullOrWhiteSpace(args.CompareSnapshotId))
        {
            right = await store.GetNovelSnapshotAsync(args.NovelId, args.CompareSnapshotId, ct)
                ?? throw new InvalidOperationException($"快照 {args.CompareSnapshotId} 不存在");
        }
        else
        {
            right = current;
        }

        var diff = BuildDiff(left, right);
        return Ok(
            diff,
            new SnapshotDetails
            {
                Action = "diff",
                SnapshotId = left.Id == "current" ? "" : left.Id,
                SnapshotCount = (await store.GetNovelSnapshotsAsync(args.NovelId, ct)).Count,
                Diff = diff,
            }
        );
    }

    /// <summary>
    /// 显式清理历史快照：保留最新 N 个，以及被 RevisionTask 引用的基线；不自动执行。
    /// </summary>
    private async Task<AgentToolResult<SnapshotDetails>> PruneAsync(
        SaveSnapshotParams args,
        CancellationToken ct
    )
    {
        var keep = Math.Clamp(args.Keep <= 0 ? 20 : args.Keep, 1, 200);
        var snapshots = await store.GetNovelSnapshotsAsync(args.NovelId, ct);
        var tasks = await store.GetRevisionTasksAsync(args.NovelId, ct);
        var protectedIds = tasks
            .Select(task => task.BaselineSnapshotId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .ToHashSet(StringComparer.Ordinal);
        if (await store.GetNovelArchiveManifestAsync(args.NovelId, ct) is { } archive)
            protectedIds.Add(archive.SnapshotId);
        // 归档快照是定稿历史：重复归档产生的旧版本也不能被 prune 静默清理。
        foreach (
            var snapshot in snapshots.Where(snapshot =>
                snapshot.Label.StartsWith("archive:", StringComparison.Ordinal)
            )
        )
            protectedIds.Add(snapshot.Id);
        var keepIds = snapshots
            .OrderByDescending(snapshot => snapshot.CreatedAt)
            .Take(keep)
            .Select(snapshot => snapshot.Id)
            .Concat(protectedIds)
            .ToHashSet(StringComparer.Ordinal);
        var deleted = new List<string>();
        foreach (var snapshot in snapshots)
        {
            if (keepIds.Contains(snapshot.Id))
                continue;
            await store.DeleteNovelSnapshotAsync(args.NovelId, snapshot.Id, ct);
            deleted.Add(snapshot.Id);
        }
        return Ok(
            deleted.Count == 0
                ? $"快照清理完成：无需删除（保留 {keepIds.Count} 个）。"
                : $"快照清理完成：删除 {deleted.Count} 个，保留 {keepIds.Count} 个"
                    + $"（最新 {keep} + 修订基线 + 归档快照）。",
            new SnapshotDetails
            {
                Action = "prune",
                ChapterCount = 0,
                SnapshotCount = snapshots.Count - deleted.Count,
                Deleted = deleted.Count,
            }
        );
    }

    private async Task<NovelSnapshot?> LoadCurrentAsync(string novelId, CancellationToken ct)
    {
        var novel = await store.GetNovel(novelId, ct);
        if (novel is null)
            return null;
        var volumes = await store.GetVolumes(novelId, ct);
        return new NovelSnapshot("current", novelId, "当前", DateTimeOffset.UtcNow, novel, volumes);
    }

    internal static string BuildDiff(NovelSnapshot left, NovelSnapshot right)
    {
        var sb = new System.Text.StringBuilder();
        AddTextDiff(sb, "一句话/立意", left.Novel.Premise, right.Novel.Premise);
        AddListDiff(sb, "核心高能", left.Novel.CoreSparks, right.Novel.CoreSparks);
        AddTextDiff(sb, "题材承诺", left.Novel.GenrePromise, right.Novel.GenrePromise);
        AddListDiff(sb, "必须保留", left.Novel.MustKeep, right.Novel.MustKeep);
        AddTextDiff(sb, "总纲", left.Novel.Outline, right.Novel.Outline);

        var volumeIds = left
            .Volumes.Select(volume => volume.Id)
            .Concat(right.Volumes.Select(volume => volume.Id))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal);
        foreach (var id in volumeIds)
        {
            var before = left.Volumes.FirstOrDefault(volume => volume.Id == id);
            var after = right.Volumes.FirstOrDefault(volume => volume.Id == id);
            if (before is null || after is null)
            {
                sb.AppendLine($"卷 {id}: {(before is null ? "新增" : "删除")}");
                continue;
            }
            AddTextDiff(sb, $"卷 {id} 名称", before.Name, after.Name);
            AddTextDiff(sb, $"卷 {id} 目标", before.Goal, after.Goal);
            AddTextDiff(sb, $"卷 {id} 梗概", before.Summary, after.Summary);
        }

        var chapterIds = left
            .Novel.Chapters.Select(chapter => chapter.Id)
            .Concat(right.Novel.Chapters.Select(chapter => chapter.Id))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal);
        foreach (var id in chapterIds)
        {
            var before = left.Novel.Chapters.FirstOrDefault(chapter => chapter.Id == id);
            var after = right.Novel.Chapters.FirstOrDefault(chapter => chapter.Id == id);
            if (before is null || after is null)
            {
                sb.AppendLine($"章 {id}: {(before is null ? "新增" : "删除")}");
                continue;
            }
            AddTextDiff(sb, $"章 {id} 标题", before.Title, after.Title);
            AddTextDiff(sb, $"章 {id} 细纲", before.Summary, after.Summary);
            AddTextDiff(sb, $"章 {id} 追读落点", before.Retention, after.Retention);
            if (before.Order != after.Order)
                sb.AppendLine($"章 {id} 序号: {before.Order} → {after.Order}");
            if (!string.Equals(before.Content, after.Content, StringComparison.Ordinal))
                sb.AppendLine(
                    $"章 {id} 正文: {before.Content.Length} → {after.Content.Length} 字（内容不同，未展开）"
                );
        }

        foreach (
            var id in left
                .Novel.Characters.Select(c => c.Id)
                .Concat(right.Novel.Characters.Select(c => c.Id))
                .Distinct(StringComparer.Ordinal)
        )
        {
            var before = left.Novel.Characters.FirstOrDefault(character => character.Id == id);
            var after = right.Novel.Characters.FirstOrDefault(character => character.Id == id);
            if (before is null || after is null)
            {
                sb.AppendLine($"角色 {id}: {(before is null ? "新增" : "删除")}");
                continue;
            }
            AddTextDiff(sb, $"角色 {id} 弧线", before.Arc, after.Arc);
            AddTextDiff(sb, $"角色 {id} 动机", before.Motivation, after.Motivation);
        }

        return sb.Length == 0
            ? "无差异（只比较意图/大纲/实体元数据，不应用任何修改）。"
            : $"分支比较：{left.Id}（{left.Label}） → {right.Id}（{right.Label}）\n"
                + sb.ToString().TrimEnd();
    }

    private static void AddTextDiff(
        System.Text.StringBuilder sb,
        string section,
        string? before,
        string? after
    )
    {
        if (string.Equals(before ?? "", after ?? "", StringComparison.Ordinal))
            return;
        sb.AppendLine($"[{section}]");
        sb.AppendLine($"  旧: {Preview(before)}");
        sb.AppendLine($"  新: {Preview(after)}");
    }

    private static void AddListDiff(
        System.Text.StringBuilder sb,
        string section,
        IReadOnlyList<string> before,
        IReadOnlyList<string> after
    )
    {
        if (before.SequenceEqual(after, StringComparer.Ordinal))
            return;
        sb.AppendLine($"[{section}]");
        sb.AppendLine($"  旧: {Preview(string.Join(" / ", before))}");
        sb.AppendLine($"  新: {Preview(string.Join(" / ", after))}");
    }

    private static string Preview(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "(空)";
        var singleLine = value.ReplaceLineEndings(" ");
        return singleLine.Length <= 160 ? singleLine : singleLine[..160] + "…";
    }

    private static AgentToolResult<SnapshotDetails> Ok(string text, SnapshotDetails details) =>
        new() { Content = [new TextContent(text)], Details = details };

    private static AgentToolResult<SnapshotDetails> Error(string message) =>
        new() { Content = [new TextContent(message)], IsError = true };
}

public sealed record SaveSnapshotParams
{
    [Description("操作: save（保存）/ list（列出）/ diff（只读比较）/ prune（显式清理）")]
    public string Action { get; init; } = "save";

    [Description("小说项目ID（必填）")]
    public string NovelId { get; init; } = "";

    [Description("快照标签（save 时可选）")]
    public string? Label { get; init; }

    [Description("基线快照 ID（diff 时可选；留空表示当前状态）")]
    public string? SnapshotId { get; init; }

    [Description("对照快照 ID（diff 时可选；留空表示当前状态）")]
    public string? CompareSnapshotId { get; init; }

    [Description("prune 保留最新快照数（默认 20，1–200；修订基线始终保留）")]
    public int Keep { get; init; } = 20;
}

public sealed record SnapshotDetails
{
    public string Action { get; init; } = "save";
    public string SnapshotId { get; init; } = "";
    public int ChapterCount { get; init; }
    public int CharacterCount { get; init; }
    public int TotalWords { get; init; }
    public int SnapshotCount { get; init; }
    public int Deleted { get; init; }
    public string? Diff { get; init; }
}

// ── reorder_chapters ──

/// <summary>
/// 重排序章节工具：调整章节顺序
/// </summary>
public sealed class ReorderChaptersTool(INovelStore store)
    : AgentTool<ReorderChaptersParams, ReorderChaptersDetails>
{
    /// <summary>工具唯一标识符</summary>
    public override string Name => "reorder_chapters";

    /// <summary>工具显示名称</summary>
    public override string Label => "重排序章节";
    public override string Description => "调整章节顺序，传入章节ID列表（按新顺序排列）";
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential; // 写入类：强制串行防并发写冲突
    public override ToolCategory Category => ToolCategory.ChapterManagement;

    /// <summary>
    /// 执行重排序章节操作
    /// </summary>
    /// <param name="toolCallId">工具调用ID</param>
    /// <param name="args">排序参数</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="onUpdate">进度更新回调</param>
    /// <returns>排序结果</returns>
    public override async Task<AgentToolResult<ReorderChaptersDetails>> ExecuteAsync(
        string toolCallId,
        ReorderChaptersParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<ReorderChaptersDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        var requested = (args.ChapterIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .ToArray();
        if (requested.Length == 0)
            return Error("至少提供一个章节 ID/序号/标题，不能做空重排");
        if (requested.Distinct(StringComparer.OrdinalIgnoreCase).Count() != requested.Length)
            return Error("章节列表包含重复项，未做任何修改");

        var novelId = args.NovelId?.Trim() ?? "";
        if (novelId.Length == 0)
        {
            var first = await store.GetChapter(requested[0], ct);
            if (first is null)
                return Error("无法从第一个章节反推小说；请同时提供 novel-id");
            novelId = first.NovelId;
        }

        var all = await store.GetChapters(novelId, ct);
        if (all.Count == 0)
            return Error("当前小说没有章节，无法重排");

        var resolved = new List<Chapter>(requested.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in requested)
        {
            var lookup = NovelReferenceResolver.FindChapterLookup(all, key);
            if (lookup.Value is null)
                return Error($"{lookup.Error}，未做任何修改");
            if (!seen.Add(lookup.Value.Id))
                return Error($"章节 {key} 解析到重复条目，未做任何修改");
            resolved.Add(lookup.Value);
        }

        if (resolved.Count != all.Count)
        {
            var missing = all.Where(c => !seen.Contains(c.Id))
                .OrderBy(c => c.Order)
                .Select(c => $"第{c.Order}章 {c.Title} [ID:{c.Id}]");
            return Error(
                $"重排必须覆盖全部 {all.Count} 章；当前只给了 {resolved.Count} 章。"
                    + $"未列出的章节：{string.Join("、", missing)}"
            );
        }

        var assignments = resolved
            .Select((chapter, index) => new ChapterOrderAssignment(chapter.Id, index + 1))
            .ToList();
        await store.ReorderAllChapters(novelId, assignments, ct);
        ThrowIfCancelled(ct);
        return new AgentToolResult<ReorderChaptersDetails>
        {
            Content = [new TextContent($"已重排序 {assignments.Count} 个章节")],
            Details = new ReorderChaptersDetails { Count = assignments.Count },
        };
    }

    private static AgentToolResult<ReorderChaptersDetails> Error(string message) =>
        new() { Content = [new TextContent(message)], IsError = true };
}

public sealed record ReorderChaptersParams
{
    [Description("按新顺序排列的章节ID/序号/标题，必须覆盖全部章节且不重复")]
    public string[] ChapterIds { get; init; } = [];

    [Description("小说 ID；章节列表用序号/标题时必填")]
    public string? NovelId { get; init; }
}

public sealed record ReorderChaptersDetails
{
    public int Count { get; init; }
}

// ── create_outline ──

/// <summary>
/// 创建大纲工具：创建/更新大纲（树状章节结构）
/// </summary>
public sealed class CreateOutlineTool(INovelStore store, RetrievalKernel? kernel = null)
    : AgentTool<CreateOutlineParams, OutlineDetails>
{
    /// <summary>工具唯一标识符</summary>
    public override string Name => "create_outline";
    public override string[] Aliases => ["创建大纲", "大纲", "规划章节"];
    public override string[] ExampleQueries => ["为小说创建二十章大纲"];

    /// <summary>工具显示名称</summary>
    public override string Label => "创建大纲";
    public override string Description =>
        "创建/更新大纲（树状章节结构），传入章节标题列表按顺序创建";
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential; // 写入类：强制串行防并发写冲突
    public override ToolCategory Category => ToolCategory.FileEdit;

    /// <summary>
    /// 执行创建大纲操作
    /// </summary>
    /// <param name="toolCallId">工具调用ID</param>
    /// <param name="args">大纲参数</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="onUpdate">进度更新回调</param>
    /// <returns>创建结果</returns>
    public override async Task<AgentToolResult<OutlineDetails>> ExecuteAsync(
        string toolCallId,
        CreateOutlineParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<OutlineDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);

        // 空参数不是「创建 0 章」的合法请求：模型漏传 chapter-titles 时必须明确报错，
        // 否则会静默返回成功文案，掩盖调用方问题（历史 bug：arguments="" 时也走到这里）。
        var titles = (args.ChapterTitles ?? [])
            .Where(title => !string.IsNullOrWhiteSpace(title))
            .Select(title => title.Trim())
            .ToArray();
        if (titles.Length == 0)
        {
            return new AgentToolResult<OutlineDetails>
            {
                Content =
                [
                    new TextContent(
                        "创建大纲需要至少一个章节标题（chapter-titles），当前参数为空。"
                    ),
                ],
                IsError = true,
                Details = new OutlineDetails { ChapterCount = 0 },
            };
        }
        if (titles.Distinct(StringComparer.OrdinalIgnoreCase).Count() != titles.Length)
        {
            return new AgentToolResult<OutlineDetails>
            {
                Content = [new TextContent("chapter-titles 包含重复标题，未创建任何章节")],
                IsError = true,
                Details = new OutlineDetails { ChapterCount = 0 },
            };
        }

        var existingChapters = await store.GetChapters(args.NovelId, ct);
        ThrowIfCancelled(ct);
        var volumes = await store.GetVolumes(args.NovelId, ct);
        ThrowIfCancelled(ct);
        string? volumeId = null;
        if (!string.IsNullOrWhiteSpace(args.VolumeId))
        {
            var lookup = NovelReferenceResolver.FindVolumeLookup(volumes, args.VolumeId);
            if (lookup.Value is null)
                return Error(
                    $"{lookup.Error}，未创建章节。可用分卷：{FormatVolumeChoices(volumes)}"
                );
            volumeId = lookup.Value.Id;
        }
        else if (volumes.Count > 0)
        {
            return Error(
                "新建章节必须提供 volume-id，未创建章节。"
                    + $"可用分卷：{FormatVolumeChoices(volumes)}"
            );
        }

        var created = 0;
        var skipped = 0;
        var startOrder = existingChapters.Count > 0 ? existingChapters.Max(c => c.Order) + 1 : 1;

        foreach (var title in titles)
        {
            // 查找是否已有同标题章节，跳过以保留内容和 ID
            var existing = existingChapters.Find(c =>
                string.Equals(c.Title.Trim(), title, StringComparison.OrdinalIgnoreCase)
            );
            if (existing is not null)
            {
                skipped++;
                continue;
            }

            var chapter = new Chapter
            {
                NovelId = args.NovelId,
                Title = title,
                Order = startOrder + created,
                Content = "",
                Status = ChapterStatus.Draft,
                VolumeId = volumeId,
            };
            await store.SaveChapter(chapter, ct);
            ThrowIfCancelled(ct);
            if (kernel is not null)
            {
                var (doc, chunks) = kernel.Builder.BuildChapterBodyChunks(chapter);
                await kernel.IndexDocumentAsync(doc, chunks, ct);
            }
            ThrowIfCancelled(ct);
            created++;
        }

        var msg =
            skipped > 0
                ? $"已创建 {created} 个新章节大纲（跳过 {skipped} 个已有章节）"
                : $"已创建 {created} 个章节大纲";
        return new AgentToolResult<OutlineDetails>
        {
            Content = [new TextContent(msg)],
            Details = new OutlineDetails { ChapterCount = created },
        };
    }

    private static AgentToolResult<OutlineDetails> Error(string message) =>
        new() { Content = [new TextContent(message)], IsError = true };

    private static string FormatVolumeChoices(IReadOnlyList<Volume> volumes) =>
        volumes.Count == 0
            ? "当前没有分卷"
            : string.Join(
                "、",
                volumes.OrderBy(v => v.Order).Select(v => $"第{v.Order}卷 {v.Name} [ID:{v.Id}]")
            );
}

public sealed record CreateOutlineParams
{
    [Description("小说项目ID，留空则自动使用当前项目")]
    public string NovelId { get; init; } = "";

    [Description("按顺序排列的章节标题列表")]
    public string[] ChapterTitles { get; init; } = [];

    [Description("归属分卷 ID（有分卷时必填；从 <novel_context> 或 get_outline 的 [ID:…] 读取）")]
    public string? VolumeId { get; init; }
}

// ── rewrite_selection ──

/// <summary>
/// 重写段落工具：重写章节中的选中段落
/// </summary>
public sealed class RewriteSelectionTool(
    INovelStore store,
    RetrievalKernel? kernel = null,
    IProseHarness? proseHarness = null
) : AgentTool<RewriteSelectionParams, RewriteSelectionDetails>
{
    /// <summary>工具唯一标识符</summary>
    public override string Name => "rewrite_selection";
    public override string[] Aliases => ["改写选中", "重写片段"];
    public override string[] ExampleQueries => ["重写第一章开篇五百字"];

    /// <summary>工具显示名称</summary>
    public override string Label => "重写段落";
    public override string Description => "重写章节中的选中段落，用新文本替换旧文本";
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential; // 写入类：强制串行防并发写冲突
    public override ToolCategory Category => ToolCategory.FileEdit;

    /// <summary>
    /// 执行重写段落操作
    /// </summary>
    /// <param name="toolCallId">工具调用ID</param>
    /// <param name="args">重写参数</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="onUpdate">进度更新回调</param>
    /// <returns>重写结果</returns>
    public override async Task<AgentToolResult<RewriteSelectionDetails>> ExecuteAsync(
        string toolCallId,
        RewriteSelectionParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<RewriteSelectionDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        var chapter = await store.GetChapter(args.ChapterId, ct);
        if (chapter is null && !string.IsNullOrWhiteSpace(args.NovelId))
        {
            var lookup = await NovelReferenceResolver.ChapterLookupAsync(
                store,
                args.NovelId,
                args.ChapterId,
                ct
            );
            chapter = lookup.Value;
        }
        ThrowIfCancelled(ct);
        if (chapter is null)
            return new AgentToolResult<RewriteSelectionDetails>
            {
                Content =
                [
                    new TextContent(
                        $"章节 {args.ChapterId} 不存在；按序号/标题改写时请同时提供 novel-id"
                    ),
                ],
                IsError = true,
            };

        if (string.IsNullOrEmpty(args.OldText))
            return new AgentToolResult<RewriteSelectionDetails>
            {
                Content = [new TextContent("未提供要替换的旧文本")],
                IsError = true,
            };

        var newContent = chapter.Content.Replace(args.OldText, args.NewText ?? "");
        if (newContent == chapter.Content)
            return new AgentToolResult<RewriteSelectionDetails>
            {
                Content = [new TextContent("未找到匹配的旧文本")],
                IsError = true,
            };

        // 保存前由 AI 分隔符 harness 通读全章，自主决定保留/新增/删除独立分隔符。
        // harness 不可用或失败时按候选正文保存；这里不做任何本地密度/数量兜底。
        var reviewed = await ProseHarnessRunner.ReviewAsync(
            proseHarness,
            store,
            chapter.NovelId,
            chapter.Id,
            chapter.Order,
            chapter.Title,
            chapter.Summary,
            newContent,
            "rewrite",
            ct
        );
        newContent = reviewed.Content;
        var oldLength = chapter.Content.Length;
        chapter.Content = newContent;
        await store.SaveChapter(chapter, ct);
        ThrowIfCancelled(ct);
        if (kernel is not null)
        {
            var (doc, chunks) = kernel.Builder.BuildChapterBodyChunks(chapter);
            await kernel.IndexDocumentAsync(doc, chunks, ct);
        }
        await EvolutionHook.RecordEvolutionSafeAsync(store, chapter.NovelId, chapter, ct);
        ThrowIfCancelled(ct);
        var diff = newContent.Length - oldLength;
        return new AgentToolResult<RewriteSelectionDetails>
        {
            Content =
            [
                new TextContent(
                    $"章节「{chapter.Title}」段落已重写 ({diff:+0;-0} 字变化{reviewed.ToolNote})"
                ),
            ],
            Details = new RewriteSelectionDetails
            {
                Id = chapter.Id,
                NewLength = newContent.Length,
            },
        };
    }
}

public sealed record RewriteSelectionParams
{
    [Description("章节ID（也支持章节号或标题，需同时提供 novel-id）")]
    public string ChapterId { get; init; } = "";

    [Description("小说 ID；chapter-id 传章节号/标题时必填")]
    public string? NovelId { get; init; }

    [Description("要被替换的旧文本")]
    public string OldText { get; init; } = "";

    [Description("替换后的新文本")]
    public string? NewText { get; init; }
}

public sealed record RewriteSelectionDetails : IChapterWriteResult
{
    public string Id { get; init; } = "";
    public int NewLength { get; init; }
    int IChapterWriteResult.WordCount => NewLength;
}

// ── suggest_continuation ──

/// <summary>
/// 建议续写方向工具：基于当前小说状态分析并建议后续发展可能方向
/// </summary>
public sealed class SuggestContinuationTool(INovelStore store)
    : AgentTool<SuggestContinuationParams, SuggestContinuationDetails>
{
    /// <summary>工具唯一标识符</summary>
    public override string Name => "suggest_continuation";
    public override string[] Aliases => ["续写建议", "接续", "接下来写什么"];
    public override string[] ExampleQueries => ["主角刚离开宗门，接下来写什么"];

    /// <summary>工具显示名称</summary>
    public override string Label => "建议续写方向";
    public override string Description =>
        "基于当前小说状态（大纲、角色、情节线）分析并建议后续发展可能方向";
    public override ToolCategory Category => ToolCategory.ChapterManagement;

    /// <summary>
    /// 执行建议续写方向操作
    /// </summary>
    /// <param name="toolCallId">工具调用ID</param>
    /// <param name="args">续写参数</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="onUpdate">进度更新回调</param>
    /// <returns>续写建议</returns>
    public override async Task<AgentToolResult<SuggestContinuationDetails>> ExecuteAsync(
        string toolCallId,
        SuggestContinuationParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<SuggestContinuationDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        var chaptersTask = store.GetChapters(args.NovelId, ct);
        var charactersTask = store.GetCharacters(args.NovelId, ct);
        var openPlotsTask = store.GetOpenPlotlines(args.NovelId, ct);
        await Task.WhenAll(chaptersTask, charactersTask, openPlotsTask);
        ThrowIfCancelled(ct);
        var chapters = chaptersTask.Result;
        var characters = charactersTask.Result;
        var openPlots = openPlotsTask.Result;

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("当前小说状态分析：");
        sb.AppendLine($"- 已完成 {chapters.Count} 章");
        sb.AppendLine($"- {characters.Count} 个角色");
        sb.AppendLine($"- {openPlots.Count} 条未解决的情节线/伏笔");

        if (openPlots.Count > 0)
        {
            var chMap = chapters.ToDictionary(c => c.Id, c => $"第{c.Order}章 {c.Title}");
            sb.AppendLine("\n建议优先处理以下情节线：");
            foreach (var p in openPlots.OrderBy(p => p.PlannedRevealChapterId))
            {
                var reveal =
                    p.PlannedRevealChapterId != null
                    && chMap.TryGetValue(p.PlannedRevealChapterId, out var rn)
                        ? rn
                        : "未设定";
                sb.AppendLine($"- {p.Name} (类型: {p.Type}, 计划揭示: {reveal})");
            }
        }

        if (chapters.Count > 0)
        {
            var lastChapter = chapters.MaxBy(c => c.Order);
            if (lastChapter is not null)
                sb.AppendLine(
                    $"\n当前进度: 第{lastChapter.Order}章「{lastChapter.Title}」({lastChapter.Status})"
                );
        }

        sb.AppendLine("\n请基于以上信息，建议接下来 2-3 个可行的续写方向：");

        return new AgentToolResult<SuggestContinuationDetails>
        {
            Content = [new TextContent(sb.ToString())],
            Details = new SuggestContinuationDetails
            {
                ChapterCount = chapters.Count,
                OpenPlotlineCount = openPlots.Count,
            },
        };
    }
}

public sealed record SuggestContinuationParams
{
    [Description("小说项目ID，留空则自动使用当前项目")]
    public string NovelId { get; init; } = "";
}

public sealed record SuggestContinuationDetails
{
    public int ChapterCount { get; init; }
    public int OpenPlotlineCount { get; init; }
}

// ── delete_chapter ──

/// <summary>
/// 删除章节工具：删除指定章节
/// </summary>
public sealed class DeleteChapterTool(INovelStore store)
    : AgentTool<DeleteChapterParams, DeleteChapterDetails>
{
    /// <summary>工具唯一标识符</summary>
    public override string Name => "delete_chapter";

    /// <summary>工具显示名称</summary>
    public override string Label => "删除章节";
    public override string Description => "删除指定章节";
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential; // 写入类：强制串行防并发写冲突
    public override ToolCategory Category => ToolCategory.ChapterManagement;

    /// <summary>
    /// 执行删除章节操作
    /// </summary>
    /// <param name="toolCallId">工具调用ID</param>
    /// <param name="args">删除参数</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="onUpdate">进度更新回调</param>
    /// <returns>删除结果</returns>
    public override async Task<AgentToolResult<DeleteChapterDetails>> ExecuteAsync(
        string toolCallId,
        DeleteChapterParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<DeleteChapterDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        var chapter = await store.GetChapter(args.ChapterId, ct);
        if (chapter is null && !string.IsNullOrWhiteSpace(args.NovelId))
        {
            var lookup = await NovelReferenceResolver.ChapterLookupAsync(
                store,
                args.NovelId,
                args.ChapterId,
                ct
            );
            chapter = lookup.Value;
        }
        ThrowIfCancelled(ct);
        if (chapter is null)
            return new AgentToolResult<DeleteChapterDetails>
            {
                Content =
                [
                    new TextContent(
                        $"章节 {args.ChapterId} 不存在；按序号/标题删除时请同时提供 novel-id"
                    ),
                ],
                IsError = true,
            };
        var title = chapter.Title;
        // 已发布章必须先撤回（回滚实体与变更集），再删除。
        var service = new Core.Evolution.ChapterLifecycleService(store);
        var deleted = await service.DeleteChapterAsync(chapter.NovelId, chapter.Id, ct);
        if (!deleted.Success)
        {
            return new AgentToolResult<DeleteChapterDetails>
            {
                Content = [new TextContent($"删除失败：{deleted.Error}")],
                IsError = true,
            };
        }
        ThrowIfCancelled(ct);
        return new AgentToolResult<DeleteChapterDetails>
        {
            Content = [new TextContent($"章节「{title}」已删除")],
            Details = new DeleteChapterDetails { Id = chapter.Id },
        };
    }
}

public sealed record DeleteChapterParams
{
    [Description("要删除的章节ID；也支持章节号或标题（需同时提供 novel-id）")]
    public string ChapterId { get; init; } = "";

    [Description("小说 ID；chapter-id 传章节号/标题时必填")]
    public string? NovelId { get; init; }
}

public sealed record DeleteChapterDetails
{
    public string Id { get; init; } = "";
}
