using CloudDiagnosis;
using Core.Data;
using LlmTornado.Code;
using Xunit;
using LlmChatMessage = LlmTornado.Chat.ChatMessage;

namespace Host.Tests.CloudDiagnosis;

/// <summary>SceneGoal 只能来自作者/正常助手输出，内部注入与系统提醒不得污染。</summary>
public sealed class WritingFlowHookGoalTests
{
    [Fact]
    public void InternalUserAndSystemAssistant_AreIgnored()
    {
        var messages = new List<LlmChatMessage>
        {
            new(ChatMessageRoles.User, "[自动检查] 下章检查设定"),
            new(ChatMessageRoles.Assistant, "[系统提醒] 下章继续"),
            new(ChatMessageRoles.Assistant, "建议下章写主角回家。"),
        };

        Assert.Equal("下章写主角回家", WritingFlowHook.ResolveSceneGoalFromMessages(messages));
    }

    [Fact]
    public void OnlyInternalMessages_ReturnNull()
    {
        var messages = new List<LlmChatMessage>
        {
            new(ChatMessageRoles.User, "[云端诊断] 下章检查结果"),
            new(ChatMessageRoles.Assistant, "[系统] 下章继续"),
        };

        Assert.Null(WritingFlowHook.ResolveSceneGoalFromMessages(messages));
    }
}
