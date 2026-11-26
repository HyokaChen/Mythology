using System.ComponentModel;
using System.Text;
using System.Text.Json;
using ClientPlatform;
using Core.Cloud;
using Core.Data;
using Core.Novels;
using Core.Shared;
using Core.Tools;

namespace Plugins.NovelTools.Tools;

/// <summary>
/// 大纲评审工具：加载本地章节细纲/卷纲/总纲，调用 fiction.outline.check。
/// 不读正文；只上传大纲字段、beat 与相邻章细纲。
/// </summary>
public sealed class ReviewOutlineTool(INovelStore store, IFictionHarnessClient? cloudHarness = null)
    : AgentTool<ReviewOutlineParams, DiagnosisReport>
{
    public override string Name => "review_outline";
    public override string[] Aliases => ["大纲检查", "细纲检查", "卷纲检查"];
    public override string[] ExampleQueries => ["检查这一章细纲", "检查第二卷卷纲"];
    public override string Label => "大纲检查";
    public override string Description =>
        "检查章节细纲、卷纲或总纲的目标、阻力、转折、状态变化、beat、弧线与收束；不读正文。";
    public override ToolCategory Category => ToolCategory.EntityRead;

    public override async Task<AgentToolResult<DiagnosisReport>> ExecuteAsync(
        string toolCallId,
        ReviewOutlineParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<DiagnosisReport>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        if (cloudHarness is null)
            return Error("云端未配置，无法执行大纲检查。");

        var structure = await store.GetStructure(args.NovelId, ct);
        if (structure is null)
            return Error("未找到小说结构。");
        var plotlines = await store.GetPlotlines(args.NovelId, ct);
        var characters = await store.GetCharacters(args.NovelId, ct);
        ThrowIfCancelled(ct);

        var level = args.Level.Trim().ToLowerInvariant();
        var target = BuildTarget(level, args, structure);
        var outline = BuildOutline(level, args, structure, plotlines, characters);

        try
        {
            var result = await cloudHarness.ExecuteAsync(
                new HarnessRequest
                {
                    NovelId = args.NovelId,
                    Capability = "fiction.outline.check",
                    Depth = "standard",
                    Locale = "zh-CN",
                    Output = "report",
                    Chapters = [],
                    Target = target,
                    Outline = outline,
                    ReviewOptions = new ReviewOptionsInput("audit"),
                },
                $"outline-review-{args.NovelId}-{level}-{args.VolumeId}-{args.ChapterId}",
                ct
            );
            if (result.Result is not JsonElement element)
                return Error("大纲检查返回空结果。");
            var report = JsonSerializer.Deserialize<DiagnosisReport>(
                element.GetRawText(),
                ClientJsonDefaults.Cloud
            );
            if (report is null)
                return Error("大纲检查结果无法解析。");

            return new AgentToolResult<DiagnosisReport>
            {
                Content = [new TextContent(BuildText(report))],
                Details = report,
            };
        }
        catch (CloudApiException ex) when (ex.Code is "invalid_api_key" or "unauthorized")
        {
            return Error("云端未登录，无法执行大纲检查。使用 :cloud login 登录后重试。");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error($"大纲检查失败：{ex.Message}");
        }
    }

    private static ReviewTargetInput BuildTarget(
        string level,
        ReviewOutlineParams args,
        NovelStructure structure
    ) =>
        level switch
        {
            "volume" => new ReviewTargetInput(
                "volume-outline",
                NovelId: args.NovelId,
                VolumeId: args.VolumeId,
                ChapterRange: ChapterRange(args.VolumeId, structure)
            ),
            "book" => new ReviewTargetInput("book-outline", NovelId: args.NovelId),
            _ => new ReviewTargetInput(
                "chapter-outline",
                NovelId: args.NovelId,
                ChapterId: args.ChapterId,
                Order: structure.Chapters.FirstOrDefault(c => c.Id == args.ChapterId)?.Order
            ),
        };

    private static OutlineReviewInput BuildOutline(
        string level,
        ReviewOutlineParams args,
        NovelStructure structure,
        IReadOnlyList<Plotline> plotlines,
        IReadOnlyList<Character> characters
    )
    {
        var chapterByOrder = structure.Chapters.ToDictionary(c => c.Order);
        var validOrders = chapterByOrder.Keys.ToHashSet();
        var beatsByOrder = plotlines
            .SelectMany(p =>
                TurnpointsBeatParser
                    .Parse(p.Turnpoints, validOrders)
                    .Select(b => new
                    {
                        PlotlineId = p.Id,
                        b.ChapterOrder,
                        b.Type,
                        b.Tension,
                        b.Description,
                    })
            )
            .ToLookup(b => b.ChapterOrder);

        OutlineChapterInput MapChapter(Chapter chapter) =>
            new(
                chapter.Id,
                chapter.Order,
                chapter.Title,
                chapter.Summary,
                chapter.Notes,
                chapter.PlotlineIds,
                chapter.CharacterIds,
                beatsByOrder[chapter.Order]
                    .Select(b => new OutlineBeatInput(
                        b.PlotlineId,
                        b.Type,
                        b.Tension,
                        b.Description
                    ))
                    .ToArray()
            );

        var chapter = structure.Chapters.FirstOrDefault(c => c.Id == args.ChapterId);
        var volumeId = args.VolumeId ?? chapter?.VolumeId;
        var volume = structure.Volumes.FirstOrDefault(v => v.Id == volumeId);
        return new OutlineReviewInput(
            Book: new OutlineBookInput(structure.Novel.Title, structure.Novel.Outline),
            Volume: volume is null
                ? null
                : new OutlineVolumeInput(
                    volume.Id,
                    volume.Order,
                    volume.Name,
                    volume.Summary,
                    volume.Description,
                    volume.Goal,
                    volume.Notes,
                    volume.PlotlineIds,
                    volume.CharacterIds,
                    structure
                        .Chapters.Where(c => c.VolumeId == volume.Id)
                        .OrderBy(c => c.Order)
                        .Select(MapChapter)
                        .ToArray()
                ),
            Chapter: chapter is null ? null : MapChapter(chapter),
            Volumes: level == "book"
                ? structure
                    .Volumes.OrderBy(v => v.Order)
                    .Select(v => new OutlineVolumeInput(
                        v.Id,
                        v.Order,
                        v.Name,
                        v.Summary,
                        v.Description,
                        v.Goal,
                        v.Notes,
                        v.PlotlineIds,
                        v.CharacterIds,
                        structure
                            .Chapters.Where(c => c.VolumeId == v.Id)
                            .OrderBy(c => c.Order)
                            .Select(MapChapter)
                            .ToArray()
                    ))
                    .ToArray()
                : null,
            Plotlines: plotlines
                .Select(p => new CloudPlotlineInput(
                    p.Name,
                    p.Type.ToString().ToLowerInvariant(),
                    p.ResolvedAtChapterId,
                    p.PlannedRevealChapterId,
                    p.ReferenceNames
                ))
                .ToArray(),
            Characters: characters
                .Select(c => new CloudCharacterInput(c.Name, c.Role.ToString().ToLowerInvariant()))
                .ToArray()
        );
    }

    private static IReadOnlyList<int>? ChapterRange(string volumeId, NovelStructure structure)
    {
        var orders = structure
            .Chapters.Where(c => c.VolumeId == volumeId)
            .OrderBy(c => c.Order)
            .Select(c => c.Order)
            .ToArray();
        return orders.Length == 0 ? null : [orders[0], orders[^1]];
    }

    private static string BuildText(DiagnosisReport report)
    {
        var builder = new StringBuilder();
        builder.AppendLine("## 大纲检查");
        if (report.Score is { } score)
            builder.AppendLine($"**可写性**: {score:F1} / 100");
        builder.AppendLine(report.Summary);
        foreach (var finding in report.Findings.Take(8))
        {
            builder.AppendLine(
                $"- [{finding.Category} · {finding.SeverityLabel}] {finding.Problem}"
            );
            if (!string.IsNullOrWhiteSpace(finding.Suggestion))
                builder.AppendLine($"  建议：{finding.Suggestion}");
        }
        return builder.ToString();
    }

    private static AgentToolResult<DiagnosisReport> Error(string message) =>
        new() { Content = [new TextContent(message)], IsError = true };
}

public sealed record ReviewOutlineParams
{
    [Description("小说项目 ID")]
    public string NovelId { get; init; } = "";

    [Description("检查层级：chapter（细纲）/ volume（卷纲）/ book（总纲）")]
    public string Level { get; init; } = "chapter";

    [Description("卷 ID；volume 层级必填")]
    public string? VolumeId { get; init; }

    [Description("章节 ID；chapter 层级必填")]
    public string? ChapterId { get; init; }
}
