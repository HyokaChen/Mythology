using Core.Agent;
using Core.Cloud;
using Core.Data;
using Core.Forecast;
using Core.Interactions;
using Core.Shared;
using Core.Tools;
using Core.Vector;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CloudDiagnosis;

/// <summary>
/// 写作流水线装配：把云端诊断（HARNESS-CLOUD）与本地钩子串成一条 Agent 侧链路。
/// TUI 与 Desktop 共用同一份装配代码——宿主差异只有 <paramref name="skipAnswerInjection"/>
/// （TUI 复用 ask_user 渲染链路，答案已自动追加为 user 消息）。
///
/// 装配内容：
/// <list type="bullet">
/// <item><c>BeforeRun</c>：OntologyHarness（跨会话摘要 + 本体信号）。</item>
/// <item><c>AfterToolCall</c>：LoadNovelHook → WritingFlowHook → AutoEntityCheckHook →
/// （记忆钩子）→ AssociativeTriggerHook → PlotForecastHook。</item>
/// </list>
/// </summary>
public static class WritingPipeline
{
    /// <summary>
    /// 装配 Agent 的写作流水线，返回诊断调度器（宿主退出时结算预算用；云端未配置时为 null）。
    /// </summary>
    public static DiagnosisScheduler? Attach(
        Agent agent,
        INovelStore store,
        RetrievalKernel? retrievalKernel,
        IServiceProvider provider,
        IConfiguration config,
        UserQuestionStore? questionStore,
        InteractionHub interactionHub,
        string vectorsDbPath,
        bool skipAnswerInjection
    )
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(config);

        var cloudOptions = CloudDiagnosisOptions.FromConfiguration(config);

        // 始终装配：跨会话摘要（digest）不需要云端开关；信号计算由 RunAsync 内部按开关短路。
        agent.BeforeRun = new OntologyHarness(
            agent,
            store,
            cloudOptions,
            provider.GetService<ILogger<OntologyHarness>>()
        ).RunAsync;

        var cloudHarness = provider.GetService<IFictionHarnessClient>();
        var snapshotCache = cloudHarness is not null
            ? new ContextSnapshotCache(
                cloudHarness,
                vectorsDbPath,
                provider.GetService<ILogger<ContextSnapshotCache>>(),
                cloudOptions.RequestTimeoutSeconds
            )
            : null;
        var budgetStore = new NovelBudgetStore(
            vectorsDbPath,
            provider.GetService<ILogger<NovelBudgetStore>>()
        );
        var cloudUsage = provider.GetService<ClientPlatform.UsageRestClient>();
        var usageReconciler =
            cloudHarness is not null && cloudUsage is not null
                ? new UsageReconciler(
                    cloudUsage,
                    cloudOptions,
                    provider.GetService<ILogger<UsageReconciler>>()
                )
                : null;
        var scheduler =
            cloudHarness is not null && questionStore is not null
                ? new DiagnosisScheduler(
                    cloudHarness,
                    cloudOptions,
                    snapshotCache,
                    provider.GetService<ILogger<DiagnosisScheduler>>(),
                    budgetStore,
                    provider.GetService<ClientPlatform.CloudCapabilityCatalogStore>()
                )
                : null;
        var humanizerAudit = cloudHarness is not null
            ? new HumanizerAuditService(
                cloudHarness,
                cloudOptions,
                provider.GetService<ILogger<HumanizerAuditService>>()
            )
            : null;
        var autoEntityCheckHook = new AutoEntityCheckHook(
            agent,
            store,
            provider.GetRequiredService<ToolRegistry>(),
            cloudHarness,
            cloudOptions,
            provider.GetService<ILogger<AutoEntityCheckHook>>()
        );
        var decisionBridge = questionStore is not null
            ? new HumanDecisionBridge(
                interactionHub,
                cloudOptions.DecisionTimeoutSeconds,
                skipAnswerInjection: skipAnswerInjection,
                persistenceDbPath: vectorsDbPath,
                provider.GetService<ILogger<HumanDecisionBridge>>()
            )
            : null;
        var monotonyWatcher = new MonotonyWatcher(cloudOptions);
        var tacticLedger = provider.GetService<TacticLedger>();

        agent.AfterToolCall = BuildAfterToolCall(
            agent,
            store,
            retrievalKernel,
            provider,
            cloudOptions,
            scheduler,
            decisionBridge,
            snapshotCache,
            monotonyWatcher,
            questionStore,
            usageReconciler,
            tacticLedger,
            humanizerAudit,
            autoEntityCheckHook,
            cloudHarness
        );

        return scheduler;
    }

    private static CompositeToolHook BuildAfterToolCall(
        Agent agent,
        INovelStore store,
        RetrievalKernel? retrievalKernel,
        IServiceProvider provider,
        CloudDiagnosisOptions cloudOptions,
        DiagnosisScheduler? scheduler,
        HumanDecisionBridge? decisionBridge,
        ContextSnapshotCache? snapshotCache,
        MonotonyWatcher monotonyWatcher,
        UserQuestionStore? questionStore,
        UsageReconciler? usageReconciler,
        TacticLedger? tacticLedger,
        HumanizerAuditService? humanizerAudit,
        AutoEntityCheckHook autoEntityCheckHook,
        IFictionHarnessClient? cloudHarness
    )
    {
        var writingFlow = new WritingFlowHook(
            agent,
            store,
            scheduler,
            decisionBridge,
            cloudOptions,
            snapshotCache,
            monotonyWatcher,
            questionStore,
            usageReconciler,
            tacticLedger,
            humanizerAudit: humanizerAudit,
            knowledge: provider.GetService<ClientPlatform.KnowledgeRestClient>(),
            logger: provider.GetService<ILogger<WritingFlowHook>>()
        );
        var associative = new AssociativeTriggerHook(
            agent,
            store,
            cloudHarness,
            provider.GetService<ILogger<AssociativeTriggerHook>>()
        );
        var forecast = new PlotForecastHook(
            agent,
            store,
            retrievalKernel,
            provider.GetService<ILogger<PlotForecastHook>>()
        );
        var novelHook = new LoadNovelHook(
            agent,
            store,
            provider.GetService<NovelSemanticService>()
        );

        // 记忆自动钩子：memory_recall/memory_find_conflicts 成功后自动标注有用性
        if (retrievalKernel?.AgentMemory is not { } memStore)
            return new CompositeToolHook(
                novelHook,
                writingFlow,
                autoEntityCheckHook,
                associative,
                forecast
            );

        agent.MemoryStore = memStore;
        return new CompositeToolHook(
            novelHook,
            writingFlow,
            autoEntityCheckHook,
            new AgentMemoryHook(provider.GetService<ILogger<AgentMemoryHook>>()),
            associative,
            forecast
        );
    }
}
