using Core.Agent;
using Core.Data;

namespace Core.Tools;

/// <summary>
/// AfterToolCall 钩子：<c>manage_novel</c> 成功时切换当前小说上下文。
/// 设置 <see cref="Agent.CurrentNovelId"/>（连带清空 tool_search 展开缓存）、
/// 让 Tacos 语义服务切到新小说，并把 <see cref="WritingProfile"/> 注入 Agent 上下文。
/// 两个宿主共用同一实现，避免 TUI / Desktop 切换行为漂移。
/// </summary>
public sealed class LoadNovelHook(
    Agent.Agent agent,
    INovelStore store,
    NovelSemanticService? semantic = null
) : IToolHook
{
    /// <inheritdoc />
    public Task<ToolCallBeforeResult> BeforeToolCallAsync(
        ToolHookContext context,
        CancellationToken ct
    ) => Task.FromResult(ToolCallBeforeResult.Allow);

    /// <inheritdoc />
    public async Task AfterToolCallAsync(ToolHookContext context, CancellationToken ct)
    {
        if (context.Result is null || context.Result.IsError)
            return;
        if (context.ToolName != "manage_novel")
            return;
        if (context.Result.Details is not INovelDetails details || string.IsNullOrEmpty(details.Id))
            return;

        agent.CurrentNovelId = details.Id;
        semantic?.SwitchNovel(details.Id);

        try
        {
            var novel = await store.GetNovel(details.Id, ct);
            if (novel is not null)
                agent.SetNovelContext(WritingProfile.FromNovel(novel).ToContextString());
        }
        catch
        {
            // 上下文注入失败不应阻塞工具调用流程
        }
    }
}
