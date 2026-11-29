using Core.Data;

namespace CloudDiagnosis;

/// <summary>
/// 创作阶段 → 自动 harness cadence。只描述“默认是否允许自动运行”；
/// 作者显式调用 check_setup/review_outline 等工具不受此表限制。
///
/// 关键边界：
/// - Draft（正文连载）默认静默：不自动评分、不自动去 AI 味、不自动素材提示、
///   不自动设定/大纲检查；只保留本体硬约束/连续性阻断。
/// - Unspecified 是旧项目兼容模式，保持 Phase 1 之前的全量行为。
/// </summary>
public sealed record StageCadence(
    NovelStage Stage,
    bool AllowProseDiagnosis,
    bool AllowHumanizer,
    bool AllowMaterialHints,
    bool AllowAutoSetupCheck,
    bool AllowAutoOutlineCheck
)
{
    /// <summary>是否处于“只保留硬约束”的静默阶段。</summary>
    public bool IsSilent => !AllowProseDiagnosis;

    public static StageCadence For(NovelStage stage) =>
        stage switch
        {
            NovelStage.Revision => new StageCadence(
                stage,
                AllowProseDiagnosis: true,
                AllowHumanizer: true,
                AllowMaterialHints: true,
                AllowAutoSetupCheck: true,
                AllowAutoOutlineCheck: true
            ),
            NovelStage.Draft => new StageCadence(
                stage,
                AllowProseDiagnosis: false,
                AllowHumanizer: false,
                AllowMaterialHints: false,
                AllowAutoSetupCheck: false,
                AllowAutoOutlineCheck: false
            ),
            NovelStage.Outline => new StageCadence(
                stage,
                AllowProseDiagnosis: false,
                AllowHumanizer: false,
                AllowMaterialHints: false,
                AllowAutoSetupCheck: true,
                AllowAutoOutlineCheck: true
            ),
            NovelStage.Setup => new StageCadence(
                stage,
                AllowProseDiagnosis: false,
                AllowHumanizer: false,
                AllowMaterialHints: false,
                AllowAutoSetupCheck: true,
                AllowAutoOutlineCheck: false
            ),
            NovelStage.Spark or NovelStage.Premise => new StageCadence(
                stage,
                AllowProseDiagnosis: false,
                AllowHumanizer: false,
                AllowMaterialHints: false,
                AllowAutoSetupCheck: false,
                AllowAutoOutlineCheck: false
            ),
            _ => new StageCadence(
                stage,
                AllowProseDiagnosis: true,
                AllowHumanizer: true,
                AllowMaterialHints: true,
                AllowAutoSetupCheck: true,
                AllowAutoOutlineCheck: true
            ),
        };
}
