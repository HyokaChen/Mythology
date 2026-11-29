using System.Collections.Concurrent;
using Core.Data;
using ChatMessage = LlmTornado.Chat.ChatMessage;

namespace Core.Agent;

/// <summary>队列项：消息 + 可选 effect + durable 回调（回调只在消息落盘成功后调用）。</summary>
public readonly record struct QueuedMessage(
    ChatMessage Message,
    HarnessEffect? Effect,
    Func<CancellationToken, Task>? OnDurable
);

/// <summary>
/// Agent 内部单向消息队列（系统通知注入）。
/// 只支持 enqueue / drain / clear；用户输入不进入此队列——运行中必须停止后重新发送。
/// </summary>
public sealed class AgentMessageQueue
{
    private readonly ConcurrentQueue<QueuedMessage> _messages = new();

    /// <summary>是否有待处理的消息。</summary>
    public bool HasPending => !_messages.IsEmpty;

    /// <summary>
    /// 是否有需要继续 ReAct 循环的消息。effect 的 Continuation 优先；
    /// 无 effect 时退回内容前缀语义（兼容旧调用/测试）。
    /// </summary>
    public bool HasPendingContinuation
    {
        get
        {
            foreach (var queued in _messages)
            {
                if (queued.Effect is { } effect)
                {
                    if (effect.Continuation != HarnessEffectContinuation.Suppress)
                        return true;
                    continue;
                }

                if (!SessionInternalMessages.SuppressesContinuation(queued.Message.Content))
                    return true;
            }
            return false;
        }
    }

    /// <summary>将消息加入队列；自动补默认 effect（source/前缀推断、内容 hash、continuation）。</summary>
    public void Enqueue(ChatMessage message) =>
        Enqueue(message, HarnessEffect.CreateDefault(message), onDurable: null);

    /// <summary>显式 effect 入队；<paramref name="onDurable"/> 在消息持久化成功后由 loop 调用。</summary>
    public void Enqueue(
        ChatMessage message,
        HarnessEffect? effect,
        Func<CancellationToken, Task>? onDurable = null
    ) => _messages.Enqueue(new QueuedMessage(message, effect, onDurable));

    /// <summary>取出全部消息并清空队列（保留给只关心消息的调用方/测试）。</summary>
    public IReadOnlyList<ChatMessage> DequeueAll()
    {
        if (_messages.IsEmpty)
            return [];

        var result = new List<ChatMessage>(_messages.Count);
        while (_messages.TryDequeue(out var queued))
            result.Add(queued.Message);
        return result;
    }

    /// <summary>取出全部 envelope 并清空队列（ConversationLoop 用；保留 effect/回调）。</summary>
    public IReadOnlyList<QueuedMessage> DequeueAllEnvelopes()
    {
        if (_messages.IsEmpty)
            return [];

        var result = new List<QueuedMessage>(_messages.Count);
        while (_messages.TryDequeue(out var queued))
            result.Add(queued);
        return result;
    }

    /// <summary>清空队列。</summary>
    public void Clear()
    {
        while (_messages.TryDequeue(out _)) { }
    }
}
