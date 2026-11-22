using System.Collections.Concurrent;
using LlmTornado.Chat;

namespace Core.Agent;

/// <summary>
/// Agent 内部单向消息队列（系统通知注入）。
/// 只支持 enqueue / drain / clear；用户输入不进入此队列——运行中必须停止后重新发送。
/// </summary>
public sealed class AgentMessageQueue
{
    private readonly ConcurrentQueue<ChatMessage> _messages = new();

    /// <summary>是否有待处理的消息。</summary>
    public bool HasPending => !_messages.IsEmpty;

    /// <summary>将消息加入队列。</summary>
    public void Enqueue(ChatMessage message) => _messages.Enqueue(message);

    /// <summary>取出全部消息并清空队列。</summary>
    public IReadOnlyList<ChatMessage> DequeueAll()
    {
        if (_messages.IsEmpty)
            return [];

        var result = new List<ChatMessage>(_messages.Count);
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
