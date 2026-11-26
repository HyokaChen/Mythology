using Core.Cloud;
using Desktop.ViewModels;
using ReactiveUI;

namespace Desktop.Models;

/// <summary>设定检查中的字段级提案绑定模型。</summary>
public sealed class SetupProposalItem : ViewModelBase
{
    public string ProposalId { get; init; } = "";
    public string Kind { get; init; } = "";
    public string EntityType { get; init; } = "";
    public string EntityId { get; init; } = "";
    public string EntityName { get; init; } = "";
    public string Reason { get; init; } = "";
    public string? Evidence { get; init; }
    public string? ApplyTool { get; init; }
    public string? Risk { get; init; }
    public bool RequiresAuthor { get; init; } = true;
    public IReadOnlyList<ReviewFieldPatch> Patches { get; init; } = [];
    public IReadOnlyDictionary<string, string>? EntityDraft { get; init; }
    public string? SourceChapterId { get; init; }

    public string Target => $"{EntityType}:{EntityId}";

    public string PatchSummary =>
        string.Join("；", Patches.Select(p => $"{p.Field}: {p.From ?? "?"} -> {p.To ?? "(清空)"}"));

    public string RiskLabel => Risk == "high" ? "高风险" : "中风险";

    public bool HasEvidence => !string.IsNullOrWhiteSpace(Evidence);

    /// <summary>当前 UI 只自动应用 update + set/clear；remove/create 请打开实体编辑。</summary>
    public bool CanApply =>
        Kind == "update"
        && EntityType != "relationship"
        && Patches.Count > 0
        && Patches.All(p => p.Operation is "set" or "clear");

    public bool Applied
    {
        get => field;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public string StatusText =>
        Applied ? "已应用"
        : CanApply ? "可应用"
        : "需手动处理";
}
