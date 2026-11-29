using Core.Agent;
using Core.Data;
using LlmTornado.Code;
using Xunit;
using LlmChatMessage = LlmTornado.Chat.ChatMessage;

namespace Core.Tests;

/// <summary>Effect envelope：默认推断、显式元数据、continuation 与 durable 回调。</summary>
public sealed class HarnessEffectTests
{
    [Fact]
    public void DefaultEnqueue_InfersAutoCheck_AndSuppressesContinuation()
    {
        var queue = new AgentMessageQueue();
        queue.Enqueue(
            new LlmChatMessage(ChatMessageRoles.User, "[自动检查] check_setup\n检查结果")
        );

        Assert.False(queue.HasPendingContinuation);
        var envelope = Assert.Single(queue.DequeueAllEnvelopes());
        Assert.NotNull(envelope.Effect);
        Assert.Equal(HarnessEffectSource.AutoCheck, envelope.Effect!.Source);
        Assert.Equal(HarnessEffectContinuation.Suppress, envelope.Effect.Continuation);
        Assert.False(string.IsNullOrWhiteSpace(envelope.Effect.SourceVersion));
    }

    [Fact]
    public void ExplicitEffect_PreservesMetadata_AndInvokesDurableCallback()
    {
        var queue = new AgentMessageQueue();
        var effect = new HarnessEffect(
            "e1",
            HarnessEffectSource.Ontology,
            "n1",
            HarnessEffectScope.Chapter,
            HarnessEffectPlane.Diagnosis,
            "chapter:1:v1",
            DateTimeOffset.UtcNow,
            Continuation: HarnessEffectContinuation.Continue,
            InvalidationKeys: ["chapter:1"]
        );
        var called = false;
        queue.Enqueue(new LlmChatMessage(ChatMessageRoles.User, "[本体 harness] 风险"), effect, _ =>
        {
            called = true;
            return Task.CompletedTask;
        });

        Assert.True(queue.HasPendingContinuation);
        var envelope = Assert.Single(queue.DequeueAllEnvelopes());
        Assert.Equal("e1", envelope.Effect!.EffectId);
        Assert.Equal("n1", envelope.Effect.NovelId);
        Assert.Equal("chapter:1:v1", envelope.Effect.SourceVersion);
        Assert.Contains("chapter:1", envelope.Effect.InvalidationKeys!);

        Assert.NotNull(envelope.OnDurable);
        envelope.OnDurable!(CancellationToken.None).GetAwaiter().GetResult();
        Assert.True(called);
    }

    [Fact]
    public void LocalSelfCheck_IsRecognizedAsInternalInjection()
    {
        Assert.True(SessionInternalMessages.IsInjectedUserMessage("[本地自检] 未完成"));
        Assert.Equal(
            HarnessEffectSource.Humanizer,
            HarnessEffect
                .CreateDefault(new LlmChatMessage(ChatMessageRoles.User, "[本地自检] 未完成"))
                .Source
        );
    }
}
