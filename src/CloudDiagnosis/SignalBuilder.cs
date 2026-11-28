using System.Text;
using Core.Cloud;

namespace CloudDiagnosis;

/// <summary>
/// 云端诊断注入文本的唯一格式化入口。
/// 只消费服务端已脱敏的 <see cref="DiagnosisReport"/>；不解析原始 payload，
/// 不输出规则码、维度键、阈值、能力 ID 或计费单位。
/// </summary>
public static class SignalBuilder
{
    /// <summary>所有注入信号的识别锚点。</summary>
    public const string Prefix = "[云端诊断]";

    /// <summary>云端不可用时的本地自检提醒（不伪造 findings）。</summary>
    public const string HumanizerUnavailableMessage =
        "[本地自检] 云端去AI味校验未完成。交付前按写作风格规范自检"
        + "（对举/结论冒号/口头禅/翻译腔/同义称呼/同骨架构句/独立分隔符是否服务于真实场景切换），"
        + "并在回复中标注「云端去AI味校验未完成」；不要伪造检测结果。";

    public static string Format(
        DiagnosisReport report,
        IReadOnlyList<DiagnosisFinding> localFindings
    )
    {
        var builder = new StringBuilder();
        builder.Append(Prefix).Append(" 结果：").Append(report.Verdict.Label);
        builder.Append('\n').Append("检查：云端诊断");
        builder.Append('\n').Append("结论：").Append(OneLine(report.Summary));
        AppendDigest(builder, report.Extensions.Digest);
        AppendProposals(builder, report.Extensions.Proposals);

        if (report.Verdict.Action == "proceed")
            return builder.ToString();

        AppendFindings(builder, report, localFindings);

        if (report.Verdict.Action == "ask-author")
        {
            if (report.Decision?.Question is { Length: > 0 } question)
                builder.Append('\n').Append("需要作者决定：").Append(OneLine(question));
            if (report.Decision?.Options is { Count: > 0 } options)
            {
                builder.Append('\n').Append("选项：");
                for (var i = 0; i < options.Count; i++)
                {
                    if (i > 0)
                        builder.Append(' ');
                    builder.Append(i + 1).Append(". ").Append(OneLine(options[i]));
                }
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// 无人值守质量决策：不向作者提问，把诊断交给 Agent 自己判断「改写本章」还是「继续」。
    /// 达到自动修复上限后明确要求停止改写并继续推进，避免长任务卡死或无限修稿。
    /// </summary>
    public static string FormatAutonomousDecision(
        DiagnosisReport report,
        IReadOnlyList<DiagnosisFinding> localFindings,
        int round,
        int maxRounds
    )
    {
        var builder = new StringBuilder();
        builder
            .Append(Prefix)
            .Append(" 质量未达标，Agent 自主处理（")
            .Append(round)
            .Append('/')
            .Append(maxRounds)
            .Append('）');
        builder.Append('\n').Append("结论：").Append(OneLine(report.Summary));
        AppendDigest(builder, report.Extensions.Digest);
        AppendProposals(builder, report.Extensions.Proposals);
        AppendFindings(builder, report, localFindings);
        builder
            .Append('\n')
            .Append("请自行判断并直接行动，不要调用 ask_user，也不要停下来等待作者确认：");
        builder.Append('\n').Append("- 优先修改本章，解决高严重度问题后继续复检；");
        builder.Append('\n').Append("- 仅当剩余问题属于可接受的过渡/铺垫时，按建议继续下一章；");
        builder.Append('\n').Append("- 不要只解释诊断或复述问题，必须实际改写或推进。");

        if (round >= maxRounds)
        {
            builder
                .Append('\n')
                .Append(
                    "- 已到本轮自动修复上限：停止继续改写，保留未解决问题记录并继续推进，不要再次询问。"
                );
        }

        return builder.ToString();
    }

    /// <summary>设定/大纲变更提案：最多 5 条，明确目标、字段、证据与应用工具。</summary>
    private static void AppendProposals(
        StringBuilder builder,
        IReadOnlyList<ReviewProposal>? proposals
    )
    {
        if (proposals is not { Count: > 0 })
            return;
        builder.Append('\n').Append("变更建议：");
        var count = 0;
        foreach (var proposal in proposals.Take(5))
        {
            count++;
            var artifact = proposal.Artifact;
            var target = artifact is null
                ? "实体"
                : $"{artifact.EntityType ?? artifact.Kind}:{artifact.EntityId ?? "-"}";
            builder
                .Append('\n')
                .Append(count)
                .Append(". [")
                .Append(target)
                .Append("] ")
                .Append(OneLine(proposal.Reason));
            foreach (var patch in proposal.FieldPatches ?? [])
            {
                builder
                    .Append('\n')
                    .Append("   ")
                    .Append(patch.Field)
                    .Append(": ")
                    .Append(patch.From ?? "?")
                    .Append(" -> ")
                    .Append(patch.To ?? "(清空)");
            }
            if (!string.IsNullOrWhiteSpace(proposal.Evidence?.Detail))
                builder.Append('\n').Append("   证据：").Append(OneLine(proposal.Evidence.Detail));
            if (!string.IsNullOrWhiteSpace(proposal.ApplyTool))
                builder
                    .Append('\n')
                    .Append("   应用：")
                    .Append(proposal.ApplyTool)
                    .Append(proposal.RequiresAuthor ? "（需作者确认）" : "");
        }
    }

    private static void AppendDigest(StringBuilder builder, ReviewDigest? digest)
    {
        if (digest is null)
            return;
        if (digest.Score is { } score)
            builder
                .Append('\n')
                .Append("综合：")
                .Append(score.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture))
                .Append("/100（")
                .Append(ScoreLabel(digest.ScoreLabel))
                .Append('）');
        if (digest.Weakest is { Count: > 0 } weakest)
        {
            builder
                .Append('\n')
                .Append("最弱：")
                .Append(
                    string.Join(
                        "、",
                        weakest
                            .Where(d => d.Score is not null)
                            .Select(d =>
                                $"{d.Label} {d.Score!.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}"
                            )
                    )
                );
        }
        if (digest.Constraints is { Count: > 0 } constraints)
        {
            builder.Append('\n').Append("边界：").Append(OneLine(string.Join("；", constraints)));
        }
    }

    private static string ScoreLabel(string? label) =>
        label switch
        {
            "content-quality" => "正文质量",
            "setting-readiness" => "设定完备度",
            "chapter-plan-readiness" => "章节规划可写性",
            "chapter-context-readiness" => "上下文完备度",
            _ => "综合",
        };

    private static void AppendFindings(
        StringBuilder builder,
        DiagnosisReport report,
        IReadOnlyList<DiagnosisFinding> localFindings
    )
    {
        var cloudFindings = report.Extensions.Digest?.Findings ?? report.Findings;
        var selected = new List<DiagnosisFinding>();
        selected.AddRange(cloudFindings.Where(f => f.Action is "fix-now" or "suggest").Take(5));
        selected.AddRange(localFindings.Take(2));

        for (var i = 0; i < selected.Count; i++)
        {
            var finding = selected[i];
            builder
                .Append('\n')
                .Append("问题 ")
                .Append(i + 1)
                .Append("（")
                .Append(finding.Category)
                .Append(" · ")
                .Append(finding.SeverityLabel)
                .Append('）');
            builder.Append('\n').Append("问题：").Append(OneLine(finding.Problem));
            if (!string.IsNullOrWhiteSpace(finding.Evidence))
                builder.Append('\n').Append("证据：").Append(OneLine(finding.Evidence));
            if (!string.IsNullOrWhiteSpace(finding.Suggestion))
                builder.Append('\n').Append("建议：").Append(OneLine(finding.Suggestion));
        }
    }

    private static string OneLine(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
