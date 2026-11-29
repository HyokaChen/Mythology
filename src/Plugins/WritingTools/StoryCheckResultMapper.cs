using System.Text.Json;
using Core.Cloud;
using Core.Shared;

namespace Plugins.WritingTools;

/// <summary>
/// 把 fiction.story.check 的 dimensions 结果映射为本地 DiagnosticReport。
/// 后端已收敛为单一 opaque 能力，旧 features/dimensionScores/signals 不再出现。
/// </summary>
internal static class StoryCheckResultMapper
{
    /// <summary>
    /// story.check 维度分组 → 本地诊断维度键 + 分数属性。
    /// </summary>
    private static readonly (string Group, string Key, string ScoreProperty)[] ScoreMap =
    [
        ("immersion", DimensionKeys.Immersion, "score"),
        ("payoff", DimensionKeys.Satisfaction, "score"),
        ("tension", DimensionKeys.Conflict, "score"),
        ("pace", DimensionKeys.Pacing, "score"),
        ("description", DimensionKeys.Description, "score"),
        ("dialogue", DimensionKeys.Dialogue, "score"),
        ("threads", DimensionKeys.Foreshadowing, "score"),
        ("opening", DimensionKeys.Opening, "score"),
        ("plausibility", DimensionKeys.Mistake, "score"),
        ("excitement", DimensionKeys.Excitement, "score"),
        ("engagement", DimensionKeys.ReaderEngagement, "score"),
    ];

    /// <summary>把服务端公开报告映射为工具详情；不再读取原始 dimensions。</summary>
    public static DiagnosticReport Map(DiagnosisReport report, DiagnosticDepth depth)
    {
        var issues = report
            .Findings.Select(finding => new DiagnosticIssue
            {
                Dimension = finding.Category == "文字" ? DimensionKeys.Humanizer : finding.Category,
                Severity = finding.Severity switch
                {
                    "high" => Severity.High,
                    "medium" => Severity.Medium,
                    _ => Severity.Low,
                },
                Description = finding.Problem,
                Evidence = finding.Evidence ?? "",
                Suggestion = finding.Suggestion,
            })
            .ToList();
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        if (report.Score?.Value is { } score)
            scores["综合"] = score;
        if (depth == DiagnosticDepth.Quick && issues.Count > 0)
            scores[DimensionKeys.Humanizer] = 0;

        return new DiagnosticReport
        {
            Depth = depth,
            OverallScore = report.Score?.Value ?? 0,
            DimensionScores = scores,
            Issues = issues,
            Strengths = report.Strengths?.ToList() ?? [],
        };
    }

    public static DiagnosticReport Map(JsonElement root, DiagnosticDepth depth)
    {
        var scores = new Dictionary<string, double>();
        var issues = new List<DiagnosticIssue>();
        var strengths = new List<string>();

        if (
            !root.TryGetProperty("dimensions", out var dimensions)
            || dimensions.ValueKind != JsonValueKind.Object
        )
        {
            return new DiagnosticReport { Depth = depth };
        }

        foreach (var (group, key, scoreProperty) in ScoreMap)
        {
            if (!dimensions.TryGetProperty(group, out var dim))
                continue;

            var score = dim.ValueKind == JsonValueKind.Object ? GetScore(dim, scoreProperty) : 0;

            if (dim.ValueKind == JsonValueKind.Object)
                AddIssues(issues, dim, key);
            else if (dim.ValueKind == JsonValueKind.Array)
                AddIssues(issues, dim, key);

            scores[key] = score;
        }

        // characters 现在是公开角色数组：name/score/issues/strengths。
        // 不再读取 arc/completeness 的 analyzer 内部字段。
        if (
            dimensions.TryGetProperty("characters", out var characters)
            && characters.ValueKind == JsonValueKind.Array
        )
        {
            var characterScores = new List<double>();
            foreach (var item in characters.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                characterScores.Add(GetScore(item, "score"));
                AddIssues(issues, item, DimensionKeys.CharacterArc);
            }

            if (characterScores.Count > 0)
                scores[DimensionKeys.CharacterArc] = characterScores.Average();
        }

        // 汇总所有分组里的 strengths（对象维度）
        foreach (var group in dimensions.EnumerateObject())
        {
            if (group.Value.ValueKind != JsonValueKind.Object)
                continue;
            if (
                group.Value.TryGetProperty("strengths", out var arr)
                && arr.ValueKind == JsonValueKind.Array
            )
            {
                foreach (var item in arr.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        var text = item.GetString();
                        if (!string.IsNullOrWhiteSpace(text))
                            strengths.Add(text);
                    }
                }
            }
        }

        // humanizer 不计入历史 OverallScore（避免既有综合分漂移）；在算完综合分后
        // 单独挂到 DimensionScores/Issues，供 diagnose_writing(mode=deai) 与增强使用。
        var overall = scores.Count > 0 ? scores.Values.Average() : 0;
        if (dimensions.TryGetProperty("humanizer", out var humanizer))
        {
            var humanizerScore = GetScore(humanizer, "overall-score");
            scores[DimensionKeys.Humanizer] =
                humanizerScore > 0 ? humanizerScore : GetScore(humanizer, "score");
            AddIssues(issues, humanizer, DimensionKeys.Humanizer);
        }

        return new DiagnosticReport
        {
            Depth = depth,
            OverallScore = overall,
            DimensionScores = scores,
            Issues = issues,
            Strengths = strengths,
        };
    }

    private static double GetScore(JsonElement dim, string property)
    {
        if (
            dim.ValueKind == JsonValueKind.Object
            && dim.TryGetProperty(property, out var score)
            && score.ValueKind == JsonValueKind.Number
        )
            return score.GetDouble();
        return 0;
    }

    private static void AddIssues(
        List<DiagnosticIssue> issues,
        JsonElement dimensionOrArray,
        string dimensionKey
    )
    {
        var array =
            dimensionOrArray.ValueKind == JsonValueKind.Array ? dimensionOrArray
            : dimensionOrArray.ValueKind == JsonValueKind.Object
            && dimensionOrArray.TryGetProperty("issues", out var issuesProp)
                ? issuesProp
            : default;

        if (array.ValueKind != JsonValueKind.Array)
            return;

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            issues.Add(
                new DiagnosticIssue
                {
                    Dimension = dimensionKey,
                    SubType = item.TryGetProperty("sub-type", out var subType)
                        ? subType.GetString()
                        : null,
                    Level = item.TryGetProperty("level", out var level) ? level.GetString() : null,
                    Severity = item.TryGetProperty("severity", out var severity)
                        ? severity.GetString() ?? ""
                        : "",
                    Description = item.TryGetProperty("description", out var description)
                        ? description.GetString() ?? ""
                        : "",
                    Evidence = item.TryGetProperty("evidence", out var evidence)
                        ? evidence.GetString() ?? ""
                        : "",
                    Suggestion = item.TryGetProperty("suggestion", out var suggestion)
                        ? suggestion.GetString()
                        : null,
                    ParagraphIndex = item.TryGetProperty("paragraph-index", out var para)
                        ? para.GetInt32()
                        : -1,
                    ImpactScore = item.TryGetProperty("impact-score", out var impact)
                        ? impact.GetDouble()
                        : 0,
                }
            );
        }
    }
}
