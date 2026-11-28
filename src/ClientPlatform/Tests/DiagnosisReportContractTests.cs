using System.Text.Json;
using Core.Cloud;
using Xunit;

namespace ClientPlatform.Tests;

public sealed class DiagnosisReportContractTests
{
    private const string ReportJson = """
        {
          "schema-version": "4.0",
          "identity": {
            "report-id": "f_8f3a2c9d1e4b7a60",
            "capability": "fiction.story.check",
            "scope": "story",
            "as-of": "ch_2",
            "generated-at": "2026-06-01T00:00:00+00:00",
            "engine-version": "test-engine",
            "ontology-version": "narrative-ontology/1.0"
          },
          "verdict": {
            "status": "revise",
            "action": "revise",
            "label": "需要修改",
            "confidence": 0.8
          },
          "summary": "主角没有主动选择。",
          "score": {
            "value": 82,
            "label": "content-quality",
            "status": "provisional",
            "scale": "0-100"
          },
          "findings": [
            {
              "id": "f_8f3a2c9d1e4b7a60",
              "category": "角色",
              "severity": "high",
              "severity-label": "严重",
              "action": "fix-now",
              "action-label": "直接修改",
              "location": "第 2 章 · 第 3 段",
              "problem": "主角没有主动选择。",
              "evidence": "他站在门口。",
              "suggestion": "让主角做一个选择。",
              "dimension": "content.immersion",
              "confidence": 0.8,
              "priority": 1,
              "fix-scope": "chapter",
              "auto-fixable": true,
              "requires-author": false,
              "expected-impact": "high",
              "provenance": {
                "source": "analyzer",
                "formula-id": "D-CHAR-AGENCY",
                "formula-version": "v1",
                "evidence": ["content.immersion"]
              },
              "evidence-detail": {
                "type": "text-span",
                "chapter-id": "ch_2",
                "paragraph": 3,
                "quote": "他站在门口。"
              }
            }
          ],
          "strengths": ["节奏紧凑"],
          "decision": null,
          "snapshot": {
            "target-chapter-ref": "ch_2",
            "chapter-count": 2,
            "previous-chapter-count": 1,
            "paragraph-count": 10,
            "narrative-entropy": 1.4,
            "satisfaction-score": 66,
            "trends": ["爽感 连续 3 章走低"],
            "absent-characters": ["冷月"]
          },
          "ontology": {
            "version": "narrative-ontology/1.0",
            "objects": [],
            "relations": [],
            "actions": [],
            "decisions": [],
            "computations": [],
            "rules": []
          },
          "extensions": {
            "materials": {
              "status": "ok",
              "prompt-block": "素材参考",
              "hits": []
            },
            "calibration": {
              "profile-id": "growth-progression",
              "profile-name": "成长/升级",
              "status": "calibrated",
              "dimensions": [
                {
                  "key": "narrative-state-h",
                  "label": "叙事状态熵",
                  "lower": 2.148272,
                  "upper": 2.321928,
                  "status": "available"
                }
              ]
            }
          }
        }
        """;

    [Fact]
    public void HarnessResult_ResultCarriesNormalizedV3Report()
    {
        var json =
            $$"""{"invocation-id":"inv_1","status":"completed","capability":"fiction.story.check","cloud-work-units":2,"estimated-units":2,"result":{{ReportJson}},"warnings":[]}""";
        var result = JsonSerializer.Deserialize<HarnessResult>(json, ClientJsonDefaults.Cloud);

        Assert.NotNull(result);
        var report = JsonSerializer
            .Deserialize<DiagnosisReport>(
                result!.Result is JsonElement element ? element.GetRawText() : "",
                ClientJsonDefaults.Cloud
            )
            ?.Normalize();
        Assert.NotNull(report);
        Assert.Equal("4.0", report!.SchemaVersion);
        Assert.Equal("fiction.story.check", report.Identity.Capability);
        Assert.Equal("story", report.Identity.Scope);
        Assert.Equal("需要修改", report.Verdict.Label);
        Assert.Equal("revise", report.Verdict.Action);
        Assert.Equal(82, report.Score!.Value);
        Assert.Matches("^f_[0-9a-f]{16}$", report.Findings[0].Id);
        Assert.Equal("角色", report.Findings[0].Category);
        Assert.Equal("严重", report.Findings[0].SeverityLabel);
        Assert.Equal("analyzer", report.Findings[0].Provenance.Source);
        Assert.Equal("text-span", report.Findings[0].EvidenceDetail!.Type);
        Assert.Equal("素材参考", report.Extensions.Materials!.PromptBlock);
        Assert.Empty(report.Extensions.Materials.Hits!);
        Assert.Equal("growth-progression", report.Extensions.Calibration!.ProfileId);
        Assert.Equal("narrative-state-h", report.Extensions.Calibration.Dimensions![0].Key);
        Assert.Equal(66, report.Snapshot.SatisfactionScore);
        Assert.Equal("narrative-ontology/1.0", report.Ontology.Version);
        Assert.NotNull(report.Extensions);
    }

    [Fact]
    public void HarnessResult_ReportV3_IsolatesCapabilityExtensions()
    {
        var json = """
            {
              "schema-version": "4.0",
              "identity": {
                "report-id": "f_1111111111111111",
                "capability": "fiction.outline.check",
                "scope": "outline",
                "as-of": "vol_3",
                "generated-at": "2026-06-01T00:00:00+00:00",
                "engine-version": "test-engine",
                "ontology-version": "narrative-ontology/1.0"
              },
              "verdict": {
                "status": "ask-author",
                "action": "ask-author",
                "label": "需要作者决定",
                "confidence": 0.9
              },
              "summary": "本卷最后 20% 没有高潮",
              "score": {
                "value": 35.1,
                "label": "volume-arc-readiness",
                "status": "provisional"
              },
              "findings": [],
              "strengths": ["角色弧清晰"],
              "decision": {
                "question": "要补高潮还是调整卷目标？",
                "options": ["补高潮", "调整卷目标"],
                "recommendation": "补高潮",
                "rationale": "卷末需要兑现张力"
              },
              "snapshot": null,
              "ontology": {
                "version": "narrative-ontology/1.0",
                "objects": [
                  {
                    "ref": "Work:n1",
                    "type": "Work",
                    "label": "示例小说",
                    "state-count": 3
                  }
                ],
                "relations": [],
                "actions": [],
                "decisions": [],
                "computations": [
                  {
                    "subject": "Work:n1",
                    "property": "plot.strength",
                    "value": { "kind": "number", "number": 68.5 },
                    "confidence": 0.8,
                    "evidence": ["volume.climax"],
                    "formula": "D-PLOT-01",
                    "formula-version": "v1",
                    "valid-from": "vol_3",
                    "provenance": {
                      "source": "computation",
                      "formula-id": "D-PLOT-01",
                      "formula-version": "v1"
                    }
                  }
                ],
                "rules": [
                  {
                    "rule-id": "R-PROMISE-OVERDUE",
                    "version": "v1",
                    "stratum": "Findings",
                    "produced": 0,
                    "fired": false
                  }
                ]
              },
              "extensions": {
                "artifact": {
                  "kind": "volume-outline",
                  "novel-id": "n1",
                  "volume-id": "vol_3",
                  "chapter-range": [61, 80]
                },
                "coverage": {
                  "input-completeness": 0.9,
                  "evidence-coverage": 0.7
                },
                "overview": {
                  "headline": "本卷最后 20% 没有高潮",
                  "counts": {
                    "total": 122,
                    "high": 8,
                    "medium": 22,
                    "low": 92,
                    "returned": 4,
                    "text-signal-count": 34
                  },
                  "dominant-issue": "本卷最后 20% 没有高潮",
                  "strongest-signal": "角色弧清晰"
                },
                "scorecard": {
                  "dimensions": [
                    {
                      "key": "volume.climax",
                      "label": "高潮",
                      "score": 28,
                      "band": "low",
                      "issue-count": 2
                    }
                  ],
                  "weakest": [
                    {
                      "key": "volume.climax",
                      "label": "高潮",
                      "score": 28,
                      "band": "low"
                    }
                  ],
                  "strongest": [
                    {
                      "key": "volume.character-arc",
                      "label": "角色弧",
                      "score": 82,
                      "band": "high"
                    }
                  ]
                },
                "gates": {
                  "blocking": [],
                  "warnings": ["本卷缺少支线"]
                },
                "next-actions": [
                  {
                    "target": "volume-outline",
                    "tool": "manage_volume",
                    "action": "update",
                    "reason": "补支线"
                  }
                ],
                "proposals": [
                  {
                    "proposal-id": "sp_1",
                    "kind": "update",
                    "artifact": {
                      "kind": "setting-entity",
                      "entity-type": "character",
                      "entity-id": "c1"
                    },
                    "reason": "第84章死亡",
                    "field-patches": [
                      {
                        "field": "status",
                        "operation": "set",
                        "from": "active",
                        "to": "deceased"
                      }
                    ],
                    "evidence": {
                      "type": "text-span",
                      "chapter-id": "ch_84",
                      "quote": "他倒下了。"
                    },
                    "confidence": 0.93,
                    "risk": "high",
                    "requires-author": true,
                    "apply-tool": "record_evolution"
                  }
                ],
                "digest": {
                  "score": 35.1,
                  "score-label": "volume-arc-readiness",
                  "score-status": "provisional",
                  "action": "revise",
                  "confidence": 0.78,
                  "counts": {
                    "total": 122,
                    "high": 8,
                    "medium": 22,
                    "low": 92,
                    "returned": 4,
                    "text-signal-count": 34
                  },
                  "weakest": [
                    {
                      "key": "volume.climax",
                      "label": "高潮",
                      "score": 28
                    }
                  ],
                  "strongest": [],
                  "findings": [],
                  "constraints": ["只改卷纲"]
                },
                "outline-patches": [
                  {
                    "field": "goal",
                    "value": "本卷末完成反攻"
                  }
                ]
              }
            }
            """;
        var report = JsonSerializer
            .Deserialize<DiagnosisReport>(json, ClientJsonDefaults.Cloud)
            ?.Normalize();

        Assert.NotNull(report);
        Assert.Equal("ask-author", report!.Verdict.Action);
        Assert.Equal("要补高潮还是调整卷目标？", report.Decision!.Question);
        Assert.Equal(2, report.Decision.Options.Count);
        Assert.Equal("volume-arc-readiness", report.Score!.Label);
        Assert.Equal(35.1, report.Score.Value);
        Assert.Equal("volume-outline", report.Extensions.Artifact!.Kind);
        Assert.Equal(0.9, report.Extensions.Coverage!.InputCompleteness);
        Assert.Equal(34, report.Extensions.Overview!.Counts!.TextSignalCount);
        Assert.Equal("高潮", report.Extensions.Scorecard!.Weakest![0].Label);
        Assert.Equal("本卷缺少支线", report.Extensions.Gates!.Warnings![0]);
        Assert.Single(report.Extensions.NextActions!);
        Assert.Equal("sp_1", report.Extensions.Proposals![0].ProposalId);
        Assert.Equal("status", report.Extensions.Proposals[0].FieldPatches![0].Field);
        Assert.Equal("volume-arc-readiness", report.Extensions.Digest!.ScoreLabel);
        Assert.Equal("只改卷纲", report.Extensions.Digest.Constraints![0]);
        Assert.Equal("goal", report.Extensions.OutlinePatches![0].Field);
        Assert.Equal("Work:n1", report.Ontology.Objects[0].Ref);
        Assert.Equal("plot.strength", report.Ontology.Computations[0].Property);
        Assert.Equal("R-PROMISE-OVERDUE", report.Ontology.Rules[0].RuleId);
        Assert.False(report.Ontology.Rules[0].Fired);
    }

    [Fact]
    public void Normalize_RejectsLegacyV2Schema()
    {
        var report = JsonSerializer.Deserialize<DiagnosisReport>(
            """{"schema-version":"2.0","summary":"旧报告"}""",
            ClientJsonDefaults.Cloud
        );

        Assert.NotNull(report);
        Assert.Null(report!.Normalize());
    }

    [Fact]
    public void Normalize_FillsMissingOptionalCollections()
    {
        var json = """
            {
              "schema-version": "4.0",
              "identity": {
                "report-id": "f_2222222222222222",
                "capability": "fiction.context.retrieve",
                "scope": "context",
                "as-of": "ch_1",
                "generated-at": "2026-06-01T00:00:00+00:00",
                "engine-version": "test-engine",
                "ontology-version": "narrative-ontology/1.0"
              },
              "verdict": {
                "status": "pass",
                "action": "proceed",
                "label": "通过",
                "confidence": 0.7
              },
              "summary": "未发现需要修改的问题。",
              "score": null,
              "ontology": {
                "version": "narrative-ontology/1.0"
              },
              "extensions": {}
            }
            """;
        var report = JsonSerializer
            .Deserialize<DiagnosisReport>(json, ClientJsonDefaults.Cloud)
            ?.Normalize();

        Assert.NotNull(report);
        Assert.Empty(report!.Findings);
        Assert.Empty(report.Strengths);
        Assert.Null(report.Decision);
        Assert.Empty(report.Ontology.Objects);
        Assert.Empty(report.Ontology.States);
        Assert.Empty(report.Ontology.Relations);
        Assert.Empty(report.Ontology.Actions);
        Assert.Empty(report.Ontology.Decisions);
        Assert.Empty(report.Ontology.Computations);
        Assert.Empty(report.Ontology.Rules);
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
                "Capability",
                "CloudWorkUnits",
                "EstimatedUnits",
                "InvocationId",
                "Result",
                "Status",
                "Warnings",
            ],
            names.Order().ToArray()
        );
        Assert.Contains("Result", names);
        Assert.DoesNotContain("Report", names);
        Assert.DoesNotContain("Data", names);
    }
}
