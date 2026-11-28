using System.Text.Json;
using ClientPlatform;
using Core.Cloud;

namespace Host.Tests.CloudDiagnosis;

internal static class CloudDiagnosisTestReports
{
    private static readonly DateTimeOffset GeneratedAt = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    public static string Report(
        string action = "revise",
        string label = "需要修改",
        string summary = "需要修改。",
        double? score = 82,
        IReadOnlyList<DiagnosisFinding>? findings = null,
        Core.Cloud.DiagnosisDecision? decision = null,
        AgentContextSnapshot? snapshot = null,
        string capability = "fiction.story.check",
        string scope = "story"
    ) =>
        JsonSerializer.Serialize(
            new DiagnosisReport(
                "4.0",
                new DiagnosisIdentity(
                    "f_0000000000000000",
                    capability,
                    scope,
                    "ch_test",
                    GeneratedAt,
                    "test-engine",
                    DiagnosisOntology.NarrativeVersion
                ),
                new DiagnosisVerdict(StatusFor(action), action, label, 0.8),
                summary,
                score is null ? null : new DiagnosisScore(score, "content-quality", "provisional"),
                findings ?? [],
                [],
                decision,
                snapshot,
                DiagnosisOntology.Empty,
                new DiagnosisExtensions()
            ),
            ClientJsonDefaults.Cloud
        );

    public static DiagnosisFinding Finding(
        string id,
        string category,
        string severity,
        string severityLabel,
        string action,
        string actionLabel,
        string location,
        string problem,
        string? evidence = null,
        string? suggestion = null,
        string dimension = "test",
        string formulaId = "D-TEST-01"
    ) =>
        new(
            id,
            category,
            severity,
            severityLabel,
            action,
            actionLabel,
            location,
            problem,
            evidence,
            suggestion,
            dimension,
            0.8,
            1,
            "chapter",
            action == "fix-now",
            false,
            severity == "high" ? "high"
                : severity == "medium" ? "medium"
                : "low",
            new DiagnosisProvenance(
                "analyzer",
                FormulaId: formulaId,
                FormulaVersion: "v1",
                Evidence: [dimension]
            )
        );

    private static string StatusFor(string action) =>
        action switch
        {
            "proceed" => "pass",
            "ask-author" => "ask-author",
            _ => "revise",
        };
}
