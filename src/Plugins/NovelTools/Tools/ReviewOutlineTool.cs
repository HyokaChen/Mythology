using System.ComponentModel;
using System.Security.Cryptography;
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

        var request = new HarnessRequest
        {
            NovelId = args.NovelId,
            Capability = "fiction.outline.check",
            Depth = "standard",
            Locale = "zh-CN",
            Output = "report",
            Chapters = [],
            Target = target,
            Outline = outline,
            ReviewOptions = new ReviewOptionsInput("audit", AutoRepair: args.ApplyRepair),
        };
        try
        {
            var serialized = JsonSerializer.Serialize(request, ClientJsonDefaults.Cloud);
            var hash = Convert
                .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serialized)))[..12]
                .ToLowerInvariant();
            var result = await cloudHarness.ExecuteAsync(
                request,
                $"outline-review-{args.NovelId}-{level}-{hash}",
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

            var repaired = args.ApplyRepair ? await ApplyRepairsAsync(args, level, report, ct) : "";
            return new AgentToolResult<DiagnosisReport>
            {
                Content = [new TextContent(BuildText(report) + repaired)],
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
                    p.ReferenceNames,
                    p.Id
                ))
                .ToArray(),
            Characters: characters
                .Select(c => new CloudCharacterInput(c.Name, c.Role.ToString().ToLowerInvariant()))
                .ToArray()
        );
    }

    private static IReadOnlyList<int>? ChapterRange(string? volumeId, NovelStructure structure)
    {
        if (volumeId is null)
            return null;
        var orders = structure
            .Chapters.Where(c => c.VolumeId == volumeId)
            .OrderBy(c => c.Order)
            .Select(c => c.Order)
            .ToArray();
        return orders.Length == 0 ? null : [orders[0], orders[^1]];
    }

    private async Task<string> ApplyRepairsAsync(
        ReviewOutlineParams args,
        string level,
        DiagnosisReport report,
        CancellationToken ct
    )
    {
        if (report.Extensions.OutlinePatches is not { Count: > 0 } patches)
            return "";
        var changed = new List<string>();
        if (level == "volume")
        {
            var volume = await store.GetVolume(args.NovelId, args.VolumeId ?? "", ct);
            if (volume is null)
                return "\n\n（大纲修复未应用：卷不存在）";
            foreach (var patch in patches)
            {
                switch (patch.Field)
                {
                    case "goal":
                        volume.Goal = patch.Value;
                        changed.Add("卷目标");
                        break;
                    case "summary":
                        volume.Summary = patch.Value;
                        changed.Add("卷梗概");
                        break;
                    case "description":
                        volume.Description = patch.Value;
                        changed.Add("卷描述");
                        break;
                    case "notes":
                        volume.Notes = patch.Value;
                        changed.Add("卷备注");
                        break;
                }
            }
            if (changed.Count > 0)
                await store.SaveVolume(volume, ct);
        }
        else if (level == "book")
        {
            var novel = await store.GetNovel(args.NovelId, ct);
            if (novel is null)
                return "\n\n（大纲修复未应用：小说不存在）";
            var outline = patches.FirstOrDefault(p => p.Field == "outline");
            if (outline is not null)
            {
                novel.Outline = outline.Value;
                await store.SaveNovel(novel, ct);
                changed.Add("总纲");
            }
        }
        return changed.Count == 0 ? "" : $"\n\n已自动修改：{string.Join("、", changed)}";
    }

    private static string BuildText(DiagnosisReport report)
    {
        var builder = new StringBuilder();
        builder.AppendLine("## 大纲检查");
        if (report.Score?.Value is { } score)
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

    [Description("是否让 LLM 自动修改卷纲/总纲；默认 true")]
    public bool ApplyRepair { get; init; } = true;
}
