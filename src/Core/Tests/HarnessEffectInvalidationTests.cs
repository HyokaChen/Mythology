using Core.Agent;
using Core.Tools;
using LlmTornado;
using LlmTornado.Code;
using Xunit;
using LlmChatMessage = LlmTornado.Chat.ChatMessage;

namespace Core.Tests;

/// <summary>effect 版本失效：同 GroupKey 只保留最新；过期 effect 不进入模型上下文。</summary>
public sealed class HarnessEffectInvalidationTests
{
    private static ConversationLoop CreateLoop() =>
        new(
            api: new TornadoApi([new ProviderAuthentication(LLmProviders.OpenAi, "test-key")]),
            modelName: "gpt-test",
            systemPrompt: "system",
            thinkingLevel: "medium",
            toolRegistry: new ToolRegistry(),
            toolExecution: ToolExecutionMode.Parallel
        );

    [Fact]
    public async Task NewerSameGroup_ReplacesOlder_OnRestore()
    {
        var oldMessage = new LlmChatMessage(ChatMessageRoles.User, "[本体 harness] 旧建议");
        var newMessage = new LlmChatMessage(ChatMessageRoles.User, "[本体 harness] 新建议");
        var oldEffect = new HarnessEffect(
            "old",
            HarnessEffectSource.Ontology,
            "n1",
            HarnessEffectScope.Chapter,
            HarnessEffectPlane.Diagnosis,
            "v1",
            DateTimeOffset.UtcNow.AddMinutes(-2),
            GroupKey: "chapter:1"
        );
        var newEffect = oldEffect with
        {
            EffectId = "new",
            SourceVersion = "v2",
            CreatedAt = DateTimeOffset.UtcNow,
        };
        HarnessEffectRegistry.Set(oldMessage, oldEffect);
        HarnessEffectRegistry.Set(newMessage, newEffect);

        var loop = CreateLoop();
        loop.RestoreFromMessages([oldMessage, newMessage]);

        // 持久化列表保持完整（宿主增量游标）；只有模型上下文丢弃旧 effect。
        Assert.Equal(2, loop.PersistedMessages.Count);
        Assert.DoesNotContain(loop.Conversation!.Messages, m => ReferenceEquals(m, oldMessage));
        Assert.Contains(loop.Conversation.Messages, m => ReferenceEquals(m, newMessage));

        await loop.DisposeAsync();
    }

    [Fact]
    public async Task InvalidatedEffect_DoesNotEnterConversation()
    {
        var key = $"chapter:test-{Guid.NewGuid():N}";
        var message = new LlmChatMessage(ChatMessageRoles.User, "[本体 harness] 已撤回");
        HarnessEffectRegistry.Set(
            message,
            new HarnessEffect(
                "invalidated",
                HarnessEffectSource.Ontology,
                "n1",
                HarnessEffectScope.Chapter,
                HarnessEffectPlane.Diagnosis,
                "v1",
                DateTimeOffset.UtcNow.AddMinutes(-1),
                InvalidationKeys: [key]
            )
        );
        HarnessEffectRegistry.Invalidate([key]);

        var loop = CreateLoop();
        loop.RestoreFromMessages([message]);

        Assert.Single(loop.PersistedMessages);
        Assert.DoesNotContain(loop.Conversation!.Messages, m => ReferenceEquals(m, message));

        await loop.DisposeAsync();
    }

    [Fact]
    public async Task EffectCreatedAfterInvalidation_IsNotInvalidated()
    {
        var key = $"chapter:test-{Guid.NewGuid():N}";
        HarnessEffectRegistry.Invalidate([key]);
        var message = new LlmChatMessage(ChatMessageRoles.User, "[本体 harness] 新版本");
        HarnessEffectRegistry.Set(
            message,
            new HarnessEffect(
                "fresh",
                HarnessEffectSource.Ontology,
                "n1",
                HarnessEffectScope.Chapter,
                HarnessEffectPlane.Diagnosis,
                "v2",
                DateTimeOffset.UtcNow.AddMinutes(1),
                InvalidationKeys: [key]
            )
        );

        var loop = CreateLoop();
        loop.RestoreFromMessages([message]);

        Assert.Contains(loop.Conversation!.Messages, m => ReferenceEquals(m, message));

        await loop.DisposeAsync();
    }

    [Fact]
    public async Task ExpiredEffect_DoesNotEnterConversation()
    {
        var message = new LlmChatMessage(ChatMessageRoles.User, "[本体 harness] 过期");
        HarnessEffectRegistry.Set(
            message,
            new HarnessEffect(
                "expired",
                HarnessEffectSource.Ontology,
                "n1",
                HarnessEffectScope.Chapter,
                HarnessEffectPlane.Diagnosis,
                "v1",
                DateTimeOffset.UtcNow.AddMinutes(-10),
                ExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-1)
            )
        );

        var loop = CreateLoop();
        loop.RestoreFromMessages([message]);

        Assert.Single(loop.PersistedMessages);
        Assert.DoesNotContain(loop.Conversation!.Messages, m => ReferenceEquals(m, message));

        await loop.DisposeAsync();
    }
}
