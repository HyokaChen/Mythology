using Core.Agent;
using Microsoft.Extensions.Logging;

namespace Desktop.Services;

/// <summary>
/// Agent 桥接（单例）：将 Core.Agent 的流式执行封装为 UI 友好的事件推送。
/// Desktop 直接调用 Core.Agent（本地执行），无网络层 / SignalR。
/// </summary>
public sealed class DesktopAgentBridge
{
    private readonly ILogger<DesktopAgentBridge>? _logger;

    /// <summary>Agent 事件推送（后台线程触发，UI 侧需调度到 UI 线程）。</summary>
    public event EventHandler<AgentEvent>? OnStreamEvent;

    /// <summary>处理状态变化。</summary>
    public event Action<bool>? OnProcessingChanged;

    /// <summary>Token 用量事件。</summary>
    public event Action<int, int>? OnTokenUsage;

    /// <summary>当前是否正在处理。</summary>
    public bool IsProcessing { get; private set; }

    /// <summary>底层 Agent 实例。</summary>
    public Agent Agent { get; }

    public DesktopAgentBridge(Agent agent, ILogger<DesktopAgentBridge>? logger = null)
    {
        Agent = agent;
        _logger = logger;

        // 所有 Agent 生命周期事件 → 转发给订阅者
        Agent.OnEvent += async (evt, ct) =>
        {
            try
            {
                // MessageStart 持有 Core 的可变 ChatMessage 引用；随后 InjectRefTags
                // 会给 Content 加 [mNNNN] 前缀。若 UI 处理延迟到注入之后，会把同一条
                // 用户消息当成新消息再画一个气泡。事件转发前先做内容快照。
                OnStreamEvent?.Invoke(this, SnapshotForUi(evt));
                if (evt is TokenUsageEvent tu)
                    OnTokenUsage?.Invoke(tu.PromptTokens, tu.CompletionTokens);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Agent 事件转发失败: {EventType}", evt.GetType().Name);
            }
        };
    }

    internal static AgentEvent SnapshotForUi(AgentEvent evt) =>
        evt switch
        {
            MessageStart { Message.Role: LlmTornado.Code.ChatMessageRoles.User } ms => ms with
            {
                Message = SnapshotUserMessage(ms.Message),
            },
            _ => evt,
        };

    private static LlmTornado.Chat.ChatMessage SnapshotUserMessage(
        LlmTornado.Chat.ChatMessage message
    ) =>
        new(
            message.Role ?? LlmTornado.Code.ChatMessageRoles.User,
            // Content 是 string?（assistant/tool 消息可为 null）；User 消息快照
            // 用空串归一，既满足 ChatMessage 的非空契约，也不改变 UI 语义。
            message.Content
                ?? string.Empty
        );

    /// <summary>
    /// 发送用户消息并等待 Agent 完成（流式事件通过 OnStreamEvent 推送）。
    /// </summary>
    public async Task SendAsync(string userMessage, CancellationToken ct)
    {
        if (IsProcessing)
            throw new InvalidOperationException("Agent 正在处理中，请等待当前操作完成。");

        IsProcessing = true;
        OnProcessingChanged?.Invoke(true);
        try
        {
            await Agent.Prompt(userMessage, ct);
        }
        finally
        {
            IsProcessing = false;
            OnProcessingChanged?.Invoke(false);
        }
    }

    /// <summary>
    /// 继续当前对话（不追加用户消息）：被迫换页后在新页接续上一任务，不必等用户发话。
    /// </summary>
    public async Task ContinueAsync(CancellationToken ct)
    {
        if (IsProcessing)
            throw new InvalidOperationException("Agent 正在处理中，请等待当前操作完成。");

        IsProcessing = true;
        OnProcessingChanged?.Invoke(true);
        try
        {
            await Agent.Continue(ct);
        }
        finally
        {
            IsProcessing = false;
            OnProcessingChanged?.Invoke(false);
        }
    }

    /// <summary>中断当前正在处理的请求。</summary>
    public void Stop()
    {
        if (!IsProcessing)
            return;
        try
        {
            Agent.Abort();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "中断 Agent 失败");
        }
    }

    private readonly object _stopGate = new();
    private Task? _stopTask;

    /// <summary>
    /// 中断并等待当前 turn 退出（有超时兜底），避免旧会话的迟到工具调用写进新会话。
    /// 同一时刻的多个调用共享同一次等待：/new 路径不会为同一次旧 turn 重复等 5 秒。
    /// </summary>
    public Task StopAsync(TimeSpan? timeout = null)
    {
        // IsProcessing 在 prompt 任务 finally 中才归 false；Agent 已经 Idle 时
        // 旧 turn 已经不会写回任何会话，不能再为状态栏的收尾等满 5 秒。
        if (!IsProcessing || !Agent.IsRunning)
            return Task.CompletedTask;

        lock (_stopGate)
        {
            if (_stopTask is { IsCompleted: false } active)
                return active;

            var completion = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            _stopTask = completion.Task;
            _ = StopCoreAsync(completion, timeout);
            return completion.Task;
        }
    }

    private async Task StopCoreAsync(TaskCompletionSource<bool> completion, TimeSpan? timeout)
    {
        var stopped = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        void HandleProcessingChanged(bool processing)
        {
            if (!processing)
                stopped.TrySetResult(true);
        }

        OnProcessingChanged += HandleProcessingChanged;
        try
        {
            Stop();
            await Task.WhenAny(stopped.Task, Task.Delay(timeout ?? TimeSpan.FromSeconds(5)));
        }
        finally
        {
            OnProcessingChanged -= HandleProcessingChanged;
            lock (_stopGate)
            {
                if (ReferenceEquals(_stopTask, completion.Task))
                    _stopTask = null;
            }
            completion.TrySetResult(true);
        }
    }
}
