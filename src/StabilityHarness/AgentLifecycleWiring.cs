using Core.Agent;
using Core.Shared;
using Core.Stability;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace StabilityHarness;

/// <summary>
/// Agent 生命周期接线：回合结束的稳定性诊断 + 中断/结束时的 Todo 快照。
/// 两个宿主（TUI / Desktop）装配一致，不再各写一份 OnEvent 处理。
/// </summary>
public static class AgentLifecycleWiring
{
    /// <summary>
    /// 订阅 Agent 事件：
    /// <list type="bullet">
    /// <item>AgentEnd 且稳定性监控触发 → 输出失败模式诊断（模式/置信度/成本/建议）。</item>
    /// <item>AgentInterrupted → 进行中任务回退 pending；AgentEnd / AgentInterrupted → 保存 Todo 快照。</item>
    /// </list>
    /// </summary>
    /// <param name="agent">Agent 实例。</param>
    /// <param name="provider">DI 服务提供者（解析 TodoStore 与日志器）。</param>
    /// <param name="mythologyDir">~/.mythology 目录（todos/ 快照路径）。</param>
    public static void AttachDiagnostics(
        Agent agent,
        IServiceProvider provider,
        string mythologyDir
    )
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(provider);

        var todoStore = provider.GetRequiredService<TodoStore>();
        var logger = provider.GetService<ILogger<Agent>>();
        var todosDir = Path.Combine(mythologyDir, "todos");

        agent.OnEvent += (evt, _) =>
        {
            if (evt is AgentEnd && agent.StabilityMonitor is IGrowthRatioGuard guard)
            {
                try
                {
                    var report = global::StabilityHarness.StabilityHarness.Analyze(guard);
                    if (report.IsTripped)
                    {
                        logger?.LogWarning(
                            "Agent 稳定性诊断 | Pattern={Pattern} Confidence={Confidence:P0} | "
                                + "Tokens={Tokens} Steps={Steps} | Cost=${Cost:F4} | "
                                + "Suggestions: {Suggestions}",
                            report.Pattern,
                            report.Confidence,
                            report.TotalTokens,
                            report.TotalSteps,
                            report.CostEstimateUsd ?? 0,
                            string.Join(
                                ";",
                                report.Suggestions.Select(s => $"[{s.Priority}] {s.Action}")
                            )
                        );
                    }
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "稳定性诊断失败");
                }
            }

            if (evt is AgentInterrupted or AgentEnd)
            {
                if (evt is AgentInterrupted)
                    todoStore.RevertInProgressToPending();
                if (!string.IsNullOrEmpty(agent.SessionId))
                {
                    try
                    {
                        Directory.CreateDirectory(todosDir);
                        todoStore.SaveTo(Path.Combine(todosDir, $"{agent.SessionId}.json"));
                    }
                    catch (Exception ex)
                    {
                        logger?.LogWarning(
                            ex,
                            "Todo 快照保存失败 (SessionId={SessionId})",
                            agent.SessionId
                        );
                    }
                }
            }

            return Task.CompletedTask;
        };
    }
}
