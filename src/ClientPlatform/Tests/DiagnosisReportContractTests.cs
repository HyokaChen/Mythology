using System.Text.Json;
using Core.Cloud;
using Xunit;

namespace ClientPlatform.Tests;

public sealed class DiagnosisReportContractTests
{
    private const string ReportJson = """
        {"verdict":"需要修改","action":"revise","summary":"主角没有主动选择。","score":82,
         "findings":[{"id":"f_8f3a2c9d1e4b7a60","category":"角色","severity":"high",
           "severity-label":"严重","action":"fix-now","action-label":"直接修改",
           "location":"第 2 章 · 第 3 段","problem":"主角没有主动选择。",
           "evidence":"他站在门口。","suggestion":"让主角做一个选择。"}],
         "decision-question":null,"decision-options":null,
         "snapshot":{"target-chapter-ref":"ch_2","chapter-count":2,"previous-chapter-count":1,
           "paragraph-count":10,"narrative-entropy":1.4,"satisfaction-score":66,
           "trends":["爽感 连续 3 章走低"],"absent-characters":["冷月"],
           "material-hint":"素材参考"},
         "strengths":["节奏紧凑"]}
        """;

    [Fact]
    public void HarnessResult_ResultCarriesFullReport()
    {
        var json =
            $$"""{"invocation-id":"inv_1","status":"completed","capability":"fiction.story.check","cloud-work-units":2,"estimated-units":2,"result":{{ReportJson}},"warnings":[]}""";
        var result = JsonSerializer.Deserialize<HarnessResult>(json, ClientJsonDefaults.Cloud);

        Assert.NotNull(result);
        var report = JsonSerializer.Deserialize<DiagnosisReport>(
            result!.Result is JsonElement element ? element.GetRawText() : "",
            ClientJsonDefaults.Cloud
        );
        Assert.NotNull(report);
        Assert.Equal("需要修改", report!.Verdict);
        Assert.Equal("revise", report.Action);
        Assert.Equal(82, report.Score);
        Assert.Matches("^f_[0-9a-f]{16}$", report.Findings[0].Id);
        Assert.Equal("角色", report.Findings[0].Category);
        Assert.Equal("严重", report.Findings[0].SeverityLabel);
        Assert.Equal("素材参考", report.Snapshot!.MaterialHint);
        Assert.Equal(66, report.Snapshot.SatisfactionScore);
    }

    [Fact]
    public void HarnessResult_ReportV2_CarriesArtifactScorecardAndDigest()
    {
        var json = """
            {"verdict":"需要修改","action":"revise","summary":"34 处文字信号","score":35.1,
             "artifact":{"kind":"volume-outline","novel-id":"n1","volume-id":"vol_3","chapter-range":[61,80]},
             "score-label":"volume-arc-readiness","score-status":"provisional","confidence":0.78,
             "overview":{"headline":"本卷最后 20% 没有高潮","counts":{"total":122,"high":8,"medium":22,"low":92,"returned":4,"text-signal-count":34}},
             "scorecard":{"dimensions":[{"key":"volume.climax","label":"高潮","score":28,"band":"low","issue-count":2}],
               "weakest":[{"key":"volume.climax","label":"高潮","score":28,"band":"low"}],
               "strongest":[{"key":"volume.character-arc","label":"角色弧","score":82,"band":"high"}]},
             "gates":{"blocking":[],"warnings":["本卷缺少支线"]},
             "next-actions":[{"target":"volume-outline","tool":"manage_volume","action":"update","reason":"补支线"}],
             "proposals":[{"proposal-id":"sp_1","kind":"update","artifact":{"kind":"setting-entity","entity-type":"character","entity-id":"c1"},
               "reason":"第84章死亡","field-patches":[{"field":"status","operation":"set","from":"active","to":"deceased"}],
               "evidence":{"type":"text-span","chapter-id":"ch_84","quote":"他倒下了。"},"confidence":0.93,"risk":"high","requires-author":true,"apply-tool":"record_evolution"}],
             "digest":{"score":35.1,"score-label":"volume-arc-readiness","score-status":"provisional","action":"revise","confidence":0.78,
               "counts":{"total":122,"high":8,"medium":22,"low":92,"returned":4,"text-signal-count":34},
               "weakest":[{"key":"volume.climax","label":"高潮","score":28}],"strongest":[],"findings":[],"constraints":["只改卷纲"]},
             "findings":[{"id":"f_8f3a2c9d1e4b7a60","category":"角色","severity":"high","severity-label":"严重",
               "action":"fix-now","action-label":"直接修改","location":"第 61 章","problem":"主角没有主动选择。",
               "evidence":"他站在门口。","suggestion":"让主角做一个选择。","dimension":"content.immersion",
               "confidence":0.8,"priority":1,"fix-scope":"chapter","auto-fixable":true,"requires-author":false,
               "expected-impact":"high","evidence-detail":{"type":"text-span","chapter-id":"ch_61","paragraph":3,"quote":"他站在门口。"}}],
             "decision-question":null,"decision-options":null,"snapshot":null,"strengths":["节奏紧凑"]}
            """;
        var report = JsonSerializer.Deserialize<DiagnosisReport>(json, ClientJsonDefaults.Cloud);

        Assert.NotNull(report);
        Assert.Equal("volume-outline", report!.Artifact!.Kind);
        Assert.Equal("volume-arc-readiness", report.ScoreLabel);
        Assert.Equal("provisional", report.ScoreStatus);
        Assert.Equal(34, report.Overview!.Counts!.TextSignalCount);
        Assert.Equal("高潮", report.Scorecard!.Weakest![0].Label);
        Assert.Equal(1, report.NextActions!.Count);
        Assert.Equal("sp_1", report.Proposals![0].ProposalId);
        Assert.Equal("status", report.Proposals[0].FieldPatches![0].Field);
        Assert.Equal("text-span", report.Findings[0].EvidenceDetail!.Type);
        Assert.Equal("volume-arc-readiness", report.Digest!.ScoreLabel);
        Assert.Equal("只改卷纲", report.Digest.Constraints![0]);
    }

    [Fact]
    public void HarnessResult_HasNoParallelReportOrDataFields()
    {
        var names = typeof(HarnessResult)
            .GetProperties()
            .Select(property => property.Name)
            .ToArray();

        Assert.Equal(
            [
                "InvocationId",
                "Status",
                "Capability",
                "CloudWorkUnits",
                "EstimatedUnits",
                "Result",
                "Warnings",
            ],
            names
        );
        Assert.Contains("Result", names);
        Assert.DoesNotContain("Report", names);
        Assert.DoesNotContain("Data", names);
    }
}
