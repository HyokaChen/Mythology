using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Core.Cloud;
using Core.Data;
using Core.Shared;
using Core.Tools;

namespace Plugins.NovelTools.Tools;

/// <summary>
/// 网络结构分析 — 解析 fiction.story.check 的 network 维度：
/// 人物 PageRank（N1/N2）、章节枢纽（N4）、伏笔网络（N5）、
/// 跨章主角边缘化（N3）、TextRank 金句密度与章末钩子（CHANGE_04 §31）。
/// </summary>
public sealed class AnalyzeNetworkTool(
    INovelStore store,
    IFictionHarnessClient? cloudHarness = null
) : CloudAnalysisTool<AnalyzeNetworkParams, NetworkAnalysisDetails>(store, cloudHarness)
{
    public override string Name => "analyze_network_structure";
    public override string[] Aliases =>
        ["网络结构", "角色网络", "角色中心度", "枢纽章", "伏笔网络", "金句密度"];
    public override string[] ExampleQueries =>
        ["分析角色网络结构重要性", "检查是否有主角被边缘化", "找出章节枢纽与金句密度"];
    public override string Label => "网络结构分析";
    public override string Description =>
        "人物关系网络的结构重要性、章节枢纽、伏笔网络、主角存在感、金句密度与章末钩子";
    public override ToolCategory Category => ToolCategory.EntityRead;
    protected override string Capability => StoryCheckCapability;
    protected override string Dimension => "网络结构";

    public override async Task<AgentToolResult<NetworkAnalysisDetails>> ExecuteAsync(
        string toolCallId,
        AnalyzeNetworkParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<NetworkAnalysisDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        var (chapters, novel) = await LoadChaptersAsync(args.NovelId, null, ct);
        ThrowIfCancelled(ct);
        if (chapters.Count == 0)
            return new AgentToolResult<NetworkAnalysisDetails>
            {
                Content = [new TextContent("暂无章节内容可分析")],
                IsError = true,
            };
        var cloudResult = await ExecuteCloudAnalysisAsync(chapters, novel!, ct);
        if (cloudResult is null)
            return CloudUnavailableResult();
        var details = MapNetworkResult(cloudResult.Value);
        var report = BuildReportText(details);
        return new AgentToolResult<NetworkAnalysisDetails>
        {
            Content = [new TextContent(report)],
            Details = details,
        };
    }

    private static NetworkAnalysisDetails MapNetworkResult(JsonElement element)
    {
        var network = GetDimension(element, "network");
        return new NetworkAnalysisDetails
        {
            // 公开 schema 不暴露 PageRank/Hub/弧线内部结构；只保留可读 issues。
            Issues = ParseDimensionIssues(network)
                .Select(issue => new NetworkIssueEntry
                {
                    Code = "",
                    Severity = issue.Severity,
                    Description = issue.Description,
                })
                .ToList(),
        };
    }

    private static List<PlotlineRankEntry> ParsePlotlineRanks(JsonElement foreshadowing)
    {
        var result = new List<PlotlineRankEntry>();
        if (
            !foreshadowing.TryGetProperty("plotline-ranks", out var ranks)
            || ranks.ValueKind != JsonValueKind.Object
        )
            return result;

        foreach (var prop in ranks.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Number)
                result.Add(
                    new PlotlineRankEntry { Name = prop.Name, Rank = prop.Value.GetDouble() }
                );
        }

        return result.OrderByDescending(r => r.Rank).ToList();
    }

    private static string BuildReportText(NetworkAnalysisDetails d)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## 🕸️ 网络结构分析报告");
        sb.AppendLine();
        if (d.Issues.Count > 0)
        {
            sb.AppendLine("### 结构风险");
            sb.AppendLine();
            foreach (var issue in d.Issues)
                sb.AppendLine($"{IssueEmoji(issue.Severity)} {issue.Description}");
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("未发现需要调整的角色网络问题。");
            sb.AppendLine();
        }
        sb.AppendLine("> 公开维度不提供逐角色中心度明细。");
        return sb.ToString();
    }
}

public sealed record AnalyzeNetworkParams
{
    [Description("小说项目ID")]
    public string NovelId { get; init; } = "";
}

public sealed record NetworkAnalysisDetails
{
    public CharacterPageRankDetails? CharacterPageRank { get; init; }
    public ChapterHubsDetails? ChapterHubs { get; init; }
    public ForeshadowingNetworkDetails? ForeshadowingNetwork { get; init; }
    public ProtagonistArcDetails ProtagonistArc { get; init; } = new();
    public GoldenSentencesDetails GoldenSentences { get; init; } = new();
    public List<NetworkIssueEntry> Issues { get; init; } = [];
}

public sealed record CharacterPageRankDetails
{
    public string TopCharacter { get; init; } = "";
    public int ProtagonistRank { get; init; }
    public double RankGini { get; init; }
    public double HubRatio { get; init; }
    public bool N1ProtagonistEclipsed { get; init; }
    public bool N2NetworkConcentrated { get; init; }
}

public sealed record ChapterHubsDetails
{
    public int HubChapterCount { get; init; }
    public List<string> HubTitles { get; init; } = [];
    public double RankGini { get; init; }
    public bool N4HubPoverty { get; init; }
}

public sealed record ForeshadowingNetworkDetails
{
    public List<PlotlineRankEntry> PlotlineRanks { get; init; } = [];
    public bool N5PlotlineDrift { get; init; }
}

public sealed record PlotlineRankEntry
{
    public string Name { get; init; } = "";
    public double Rank { get; init; }
}

public sealed record ProtagonistArcDetails
{
    public int SlidingDeclineChapters { get; init; }
    public bool N3ProtagonistMarginalized { get; init; }
}

public sealed record GoldenSentencesDetails
{
    public double GoldenSentenceDensityPerThousand { get; init; }
    public double LastSentenceHookScore { get; init; }
}

public sealed record NetworkIssueEntry
{
    public string Code { get; init; } = "";
    public string Severity { get; init; } = "";
    public string Description { get; init; } = "";
}
