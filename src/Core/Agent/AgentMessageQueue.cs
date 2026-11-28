using System.Collections.Concurrent;
using Core.Data;
using LlmChatMessage = LlmTornado.Chat.ChatMessage;

namespace Core.Agent;

/// <summary>
/// Agent 内部单向消息队列（系统通知注入）。
/// 只支持 enqueue / drain / clear；用户输入不进入此队列——运行中必须停止后重新发送。
/// </summary>
public sealed class AgentMessageQueue
{
    private readonly ConcurrentQueue<LlmChatMessage> _messages = new();

    /// <summary>是否有待处理的消息。</summary>
    public bool HasPending => !_messages.IsEmpty;

    /// <summary>
    /// 是否有需要继续 ReAct 循环的消息。自动检查结果只作为静默上下文，
    /// 不由它单独触发下一轮；其余系统通知保持原有续跑语义。
    /// </summary>
    public bool HasPendingContinuation
    {
        get
        {
            foreach (var message in _messages)
            {
                if (!SessionInternalMessages.SuppressesContinuation(message.Content))
                    return true;
            }
            return false;
        }
    }

    /// <summary>将消息加入队列。</summary>
    public void Enqueue(LlmChatMessage message) => _messages.Enqueue(message);

    /// <summary>取出全部消息并清空队列。</summary>
    public IReadOnlyList<LlmChatMessage> DequeueAll()
    {
        if (_messages.IsEmpty)
            return [];

        var result = new List<LlmChatMessage>(_messages.Count);
        while (_messages.TryDequeue(out var message))
            result.Add(message);
        return result;
    }

    /// <summary>清空队列。</summary>
    public void Clear()
    {
        while (_messages.TryDequeue(out _)) { }
    }
}
