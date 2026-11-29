using Core.Shared;
using Microsoft.Extensions.Configuration;

namespace CloudDiagnosis;

/// <summary>
/// 云端诊断配置（HARNESS-CLOUD §9 配置节 CloudDiagnosis:*）。
/// 不可变；由 IConfiguration 读取构造。这里的数值只做本地安全上限/UX 阈值，
/// 不镜像云端评分线、校准参数或定价。
/// </summary>
public sealed class CloudDiagnosisOptions
{
    /// <summary>总开关。false 时 Hook 直接走本地信号路径。</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>会话内深度诊断的本地额度上限；真正限流由云端额度裁决。</summary>
    public int DeepBudgetPerSession { get; init; } = 100;

    /// <summary>每小说持久深度预算池上限（跨会话累计的本地安全上限）。</summary>
    public int DeepBudgetPerNovel { get; init; } = 100;

    /// <summary>单请求超时秒数（链接 CTS；60s CloudApiTimeout 仅作安全网）。</summary>
    public int RequestTimeoutSeconds { get; init; } = 15;

    /// <summary>人工裁决等待超时秒数（§5.2：超时留题 + 挂起轻信号）。</summary>
    public int DecisionTimeoutSeconds { get; init; } = 120;

    /// <summary>
    /// 质量未达标时由 Agent 自主决定继续/改写，不创建阻塞式人工裁决。
    /// 默认关闭以保留显式问答；生产 appsettings 开启（长任务无人值守）。
    /// </summary>
    public bool AutonomousDecisions { get; init; }

    /// <summary>同一章连续自动改写的上限；达到后保留问题并继续，避免无限修稿。</summary>
    public int AutonomousRepairMaxRounds { get; init; } = 3;

    /// <summary>M-1 阈值：连续自动推进章数（§7.1，默认 8）。</summary>
    public int MonotonyChapterThreshold { get; init; } = 8;

    /// <summary>M-2 平坦窗口大小（§7.1，默认 5）。</summary>
    public int MonotonyFlatWindow { get; init; } = 5;

    /// <summary>P3 DECISION 每会话频率上限（§16.2）。</summary>
    public int DecisionMaxPerSession { get; init; } = 3;

    /// <summary>
    /// 层 1「采样门槛（本地）」：当前章实质性字符数低于此值 → 本地跳过云端诊断。
    /// 只拦空/纯标点等退化输入；短但非退化的样本由云端能力层自行裁决。
    /// </summary>
    public int MinTargetContentChars { get; init; } = 2;

    /// <summary>§16.2 DECISION 前置过滤：结构化角色数低于此值 → 跳过人工裁决（默认 3）。</summary>
    public int DecisionMinCharacters { get; init; } = 3;

    /// <summary>§16.2 DECISION 前置过滤：章节序低于此值（小说早期）→ 跳过人工裁决（默认 5）。</summary>
    public int DecisionMinChapterOrder { get; init; } = 5;

    /// <summary>
    /// P3 章节重要性权重：后半段（Order > 总章数 x 此比值）L2 命中时
    /// 强制允许深度诊断，即使预算耗尽。（§16.5 方案 A）
    /// </summary>
    public double LateNovelOrderRatio { get; init; } = 0.7;

    /// <summary>用量对账章序间隔：每 N 章低频拉取一次服务端用量摘要（/v1/agent/usage）。</summary>
    public int UsageReconcileChapterInterval { get; init; } = 5;

    /// <summary>服务端余额预警阈值：剩余单位 ≤ 此值时一次性提示（基础档/深度档共用额度）。</summary>
    public int UsageLowRemainingThreshold { get; init; } = 100;

    /// <summary>
    /// 双速自进化（单账本折叠架构）总开关。默认 false：零战术注入、零账本写入、零行为变化。
    /// </summary>
    public bool EvolutionEnabled { get; init; }

    /// <summary>本体 harness 总开关（写作前介入 + 硬偏差阻断云端）。默认 true。</summary>
    public bool OntologyHarnessEnabled { get; init; } = true;

    /// <summary>每章最多注入的 harness 信号数（默认 4）。</summary>
    public int OntologyHarnessMaxSignals { get; init; } = 4;

    /// <summary>情节线停转判定窗口（默认 5 章）。</summary>
    public int OntologyHarnessStallWindow { get; init; } = 5;

    /// <summary>硬偏差时阻断本轮云端诊断（默认 true）。</summary>
    public bool OntologyHarnessGateCloud { get; init; } = true;

    /// <summary>客户端预取素材提示（knowledge.hint，按次计费）。默认开启。</summary>
    public bool MaterialHintsEnabled { get; init; } = true;

    /// <summary>改用 context.retrieve 捎带 material-hints（与 MaterialHintsEnabled 互斥）。</summary>
    public bool MaterialHintsFromHarnessEnabled { get; init; }

    /// <summary>提示块字符预算（默认 800；服务端 clamp 200–4000）。</summary>
    public int MaterialHintMaxChars { get; init; } = 800;

    /// <summary>预取超时毫秒（默认 3000；超时静默跳过，不阻塞写作轮）。</summary>
    public int MaterialHintTimeoutMs { get; init; } = 3000;

    /// <summary>每章写完后自动跑一次去 AI 味检测。默认开启。</summary>
    public bool HumanizerAutoPassEnabled { get; init; } = true;

    /// <summary>每章最多自动审查次数（首检 + 复审；默认 2）。</summary>
    public int HumanizerMaxPassesPerChapter { get; init; } = 2;

    /// <summary>单次去 AI 味检测超时秒数（默认 10；超时按不可用降级）。</summary>
    public int HumanizerPassTimeoutSeconds { get; init; } = 10;

    /// <summary>去 AI 味检测最小正文长度；过短不调用云端（默认 50 字）。</summary>
    public int HumanizerMinContentChars { get; init; } = 50;

    /// <summary>
    /// 自动设定/大纲检查的防抖窗口（秒）。同一本小说同一类检查在此窗口内只跑一次；
    /// 0 = 关闭防抖（测试/显式调试）。
    /// </summary>
    public int AutoCheckDebounceSeconds { get; init; } = 3;

    /// <summary>自动设定/大纲检查的每会话上限（0 = 不限制）。</summary>
    public int AutoCheckMaxPerSession { get; init; } = 24;

    /// <summary>双速自进化：会话内战术注入块上限（默认 20）。</summary>
    public int MaxInjectPerSession { get; init; } = 20;

    /// <summary>从 IConfiguration 读取（键见 ConfigurationKeys.CloudDiagnosis*）。</summary>
    public static CloudDiagnosisOptions FromConfiguration(IConfiguration config) =>
        new()
        {
            Enabled =
                config[ConfigurationKeys.CloudDiagnosisEnabled] is not { } enabled
                || !bool.TryParse(enabled, out var on)
                || on,
            DeepBudgetPerSession = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisDeepBudgetPerSession]
                    ?? config[ConfigurationKeys.CloudDiagnosisLegacyBudgetPerSession],
                100
            ),
            DeepBudgetPerNovel = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisDeepBudgetPerNovel]
                    ?? config[ConfigurationKeys.CloudDiagnosisLegacyBudgetPerNovel],
                100
            ),
            RequestTimeoutSeconds = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisRequestTimeoutSeconds],
                15
            ),
            DecisionTimeoutSeconds = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisDecisionTimeoutSeconds],
                120
            ),
            AutonomousDecisions =
                bool.TryParse(
                    config[ConfigurationKeys.CloudDiagnosisAutonomousDecisions],
                    out var autonomous
                ) && autonomous,
            AutonomousRepairMaxRounds = Math.Clamp(
                ParseInt(config[ConfigurationKeys.CloudDiagnosisAutonomousRepairMaxRounds], 3),
                1,
                10
            ),
            MonotonyChapterThreshold = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisMonotonyChapterThreshold],
                8
            ),
            MonotonyFlatWindow = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisMonotonyFlatWindow],
                5
            ),
            DecisionMaxPerSession = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisDecisionMaxPerSession],
                3
            ),
            DecisionMinCharacters = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisDecisionMinCharacters],
                3
            ),
            MinTargetContentChars = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisMinTargetContentChars],
                2
            ),
            DecisionMinChapterOrder = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisDecisionMinChapterOrder],
                5
            ),
            LateNovelOrderRatio = ParseDouble(
                config[ConfigurationKeys.CloudDiagnosisLateNovelOrderRatio],
                0.7
            ),
            UsageReconcileChapterInterval = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisUsageReconcileChapterInterval],
                5
            ),
            UsageLowRemainingThreshold = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisUsageLowRemainingThreshold],
                100
            ),
            EvolutionEnabled =
                bool.TryParse(
                    config[ConfigurationKeys.CloudDiagnosisEvolutionEnabled],
                    out var evolution
                ) && evolution,
            OntologyHarnessEnabled =
                config[ConfigurationKeys.CloudDiagnosisOntologyHarnessEnabled] is not { } harnessOn
                || !bool.TryParse(harnessOn, out var harnessEnabled)
                || harnessEnabled,
            OntologyHarnessMaxSignals = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisOntologyHarnessMaxSignals],
                4
            ),
            OntologyHarnessStallWindow = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisOntologyHarnessStallWindow],
                5
            ),
            OntologyHarnessGateCloud =
                config[ConfigurationKeys.CloudDiagnosisOntologyHarnessGateCloud] is not { } gate
                || !bool.TryParse(gate, out var gateCloud)
                || gateCloud,
            MaterialHintsEnabled =
                config[ConfigurationKeys.CloudDiagnosisMaterialHintsEnabled]
                    is not { } materialHintsValue
                || !bool.TryParse(materialHintsValue, out var materialHintsOn)
                || materialHintsOn,
            MaterialHintsFromHarnessEnabled =
                bool.TryParse(
                    config[ConfigurationKeys.CloudDiagnosisMaterialHintsFromHarnessEnabled],
                    out var harnessHints
                ) && harnessHints,
            MaterialHintMaxChars = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisMaterialHintMaxChars],
                800
            ),
            MaterialHintTimeoutMs = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisMaterialHintTimeoutMs],
                3000
            ),
            HumanizerAutoPassEnabled =
                config[ConfigurationKeys.CloudDiagnosisHumanizerAutoPassEnabled]
                    is not { } humanizerOn
                || !bool.TryParse(humanizerOn, out var humanizerEnabled)
                || humanizerEnabled,
            HumanizerMaxPassesPerChapter = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisHumanizerMaxPassesPerChapter],
                2
            ),
            HumanizerPassTimeoutSeconds = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisHumanizerPassTimeoutSeconds],
                10
            ),
            HumanizerMinContentChars = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisHumanizerMinContentChars],
                50
            ),
            AutoCheckDebounceSeconds = Math.Max(
                0,
                ParseInt(config[ConfigurationKeys.CloudDiagnosisAutoCheckDebounceSeconds], 3)
            ),
            AutoCheckMaxPerSession = Math.Max(
                0,
                ParseInt(config[ConfigurationKeys.CloudDiagnosisAutoCheckMaxPerSession], 24)
            ),
            MaxInjectPerSession = ParseInt(
                config[ConfigurationKeys.CloudDiagnosisEvolutionMaxInjectPerSession],
                20
            ),
        };

    private static int ParseInt(string? raw, int fallback) =>
        int.TryParse(raw, out var value) ? value : fallback;

    /// <summary>double 配置解析：拒绝 NaN/Infinity（NaN 阈值会使所有比较恒 false）。</summary>
    private static double ParseDouble(string? raw, double fallback) =>
        double.TryParse(raw, out var value) && !double.IsNaN(value) && !double.IsInfinity(value)
            ? value
            : fallback;
}
