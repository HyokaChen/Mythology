using System.Reflection;
using Core.Agent;
using Core.Tools;
using LlmTornado.Chat;
using LlmTornado.Code;
using Tui.Controls;
using Tui.Services;
using XenoAtom.Terminal.UI.Controls;
using Xunit;

namespace Tui.Tests;

/// <summary>
/// 用户按 Enter 后，气泡必须由输入路径立即回显；Agent 在处理完上下文预检后才发的
/// MessageStart 只能被吞掉一次，避免同一句话出现两次。
/// </summary>
public sealed class ConversationPanelUserEchoTests
{
    [Fact]
    public void ShowUserMessage_RendersImmediately_AndSuppressesOnlyTheNextAgentEcho()
    {
        var adapter = new AgentEventAdapter();
        var panel = new ConversationPanel(adapter, new ToolRegistry(), PanelThemes.Dark);
        var flow = GetFlow(panel);
        var initialCount = flow.Items.Count;

        panel.ShowUserMessage("本地回显");
        adapter.SuppressNextUserEcho();
        Assert.Equal(initialCount + 1, flow.Items.Count);

        adapter.OnAgentEvent(new MessageStart(new ChatMessage(ChatMessageRoles.User, "本地回显")));
        adapter.DispatchAll();
        Assert.Equal(initialCount + 1, flow.Items.Count);

        adapter.OnAgentEvent(new MessageStart(new ChatMessage(ChatMessageRoles.User, "下一条")));
        adapter.DispatchAll();
        Assert.Equal(initialCount + 2, flow.Items.Count);
    }

    private static DocumentFlow GetFlow(ConversationPanel panel)
    {
        var property = typeof(ConversationPanel).GetProperty(
            "Flow",
            BindingFlags.Instance | BindingFlags.NonPublic
        );
        return (DocumentFlow)(
            property?.GetValue(panel)
            ?? throw new InvalidOperationException("ConversationPanel.Flow not found")
        );
    }
}
