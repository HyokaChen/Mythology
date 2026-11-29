using Core.Agent;
using Core.Data;
using LlmTornado.Code;
using Xunit;
using LlmChatMessage = LlmTornado.Chat.ChatMessage;

namespace Core.Tests;

/// <summary>effect 元数据随会话 JSONL 持久化/恢复（additive 字段，旧条目兼容）。</summary>
public sealed class HarnessEffectPersistenceTests : IAsyncDisposable
{
    private readonly string _root;
    private readonly FileSessionStore _store;

    public HarnessEffectPersistenceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"harness-effect-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _store = new FileSessionStore(_root, Path.Combine(_root, ".mythology"));
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch { }
        return default;
    }

    [Fact]
    public async Task Effect_RoundTripsThroughSessionJsonl()
    {
        var message = new LlmChatMessage(ChatMessageRoles.User, "[本体 harness] 风险") { };
        var effect = new HarnessEffect(
            "e-session-1",
            HarnessEffectSource.Ontology,
            "n1",
            HarnessEffectScope.Book,
            HarnessEffectPlane.Diagnosis,
            "cursor:42",
            DateTimeOffset.UtcNow,
            Continuation: HarnessEffectContinuation.Continue,
            InvalidationKeys: ["ontology:cursor:42"]
        );
        HarnessEffectRegistry.Set(message, effect);

        await _store.SaveSessionMessages("s1", "n1", [message]);
        var active = await _store.GetActiveMessages("s1");

        var restored = Assert.Single(active);
        Assert.NotNull(restored.Effect);
        Assert.Equal("e-session-1", restored.Effect!.EffectId);
        Assert.Equal(HarnessEffectSource.Ontology, restored.Effect.Source);
        Assert.Equal("cursor:42", restored.Effect.SourceVersion);
        Assert.Contains("ontology:cursor:42", restored.Effect.InvalidationKeys!);
    }

    [Fact]
    public async Task MessageWithoutEffect_RemainsNull()
    {
        await _store.SaveSessionMessages(
            "s2",
            "n1",
            [new LlmChatMessage(ChatMessageRoles.User, "作者原话")]
        );

        var restored = Assert.Single(await _store.GetActiveMessages("s2"));
        Assert.Null(restored.Effect);
    }
}
