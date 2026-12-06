using Tui.Controls;
using XenoAtom.Terminal.UI.Controls;
using Xunit;

namespace Tui.Tests;

/// <summary>
/// 流式气泡合并回归：assistant 增量按 64 字符批量刷新，
/// thinking 保持全量、不截断；最终化必须无条件冲刷短缓冲。
/// </summary>
public sealed class StreamBubbleCoalescingTests
{
    [Fact]
    public void AssistantUnder64Chars_DoesNotCreateBubble_ThenCreatesAt64()
    {
        var flow = new DocumentFlow();
        var manager = new StreamBubbleManager(flow, PanelThemes.Dark);

        manager.AppendAssistantDelta(new string('a', 63));
        Assert.Empty(flow.Items);

        manager.AppendAssistantDelta("b");
        var first = Assert.Single(flow.Items);

        manager.AppendAssistantDelta(new string('c', 63));
        Assert.Single(flow.Items);

        manager.AppendAssistantDelta("d");
        var second = Assert.Single(flow.Items);
        // DocumentFlowItem 是 struct：验证内容对象没有被替换，而不是比较 item 值。
        Assert.Same(first.Content, second.Content);
        var doc = Assert.IsType<FlowDocument>(second.Content);
        var markup = Assert.IsType<Markup>(doc.GetBlock(0).CreateVisual());
        Assert.Contains(new string('c', 63), markup.Text);
    }

    [Fact]
    public void FinalizeAssistant_ReusesStreamingDocument()
    {
        var flow = new DocumentFlow();
        var manager = new StreamBubbleManager(flow, PanelThemes.Dark);

        manager.AppendAssistantDelta(new string('a', 64));
        var streamed = Assert.Single(flow.Items);

        manager.FinalizeAssistant();
        var finalized = Assert.Single(flow.Items);

        Assert.Same(streamed.Content, finalized.Content);
    }

    [Fact]
    public void FinalizeAssistant_FlushesShortBuffer()
    {
        var flow = new DocumentFlow();
        var manager = new StreamBubbleManager(flow, PanelThemes.Dark);

        manager.AppendAssistantDelta("short");
        Assert.Empty(flow.Items);

        manager.FinalizeAssistant();

        var item = Assert.Single(flow.Items);
        var doc = Assert.IsType<FlowDocument>(item.Content);
        var block = Assert.Single(Enumerable.Range(0, doc.BlockCount).Select(doc.GetBlock));
        var markup = Assert.IsType<Markup>(block.CreateVisual());
        Assert.Contains("short", markup.Text);
    }

    [Fact]
    public void LongThinking_IsRenderedInFullAfterFinalization()
    {
        var flow = new DocumentFlow();
        var manager = new StreamBubbleManager(flow, PanelThemes.Dark);

        var lines = Enumerable.Range(0, 200).Select(i => $"thinking {i}").ToArray();
        manager.UpdateThinking(string.Join('\n', lines));
        manager.AppendAssistantDelta("done");
        manager.FinalizeAssistant();

        var item = Assert.Single(flow.Items);
        var doc = Assert.IsType<FlowDocument>(item.Content);
        var collapsible = Assert.IsType<Collapsible>(doc.GetBlock(0).CreateVisual());
        var markup = Assert.IsType<Markup>(collapsible.Content);

        Assert.Contains("thinking 0", markup.Text);
        Assert.Contains("thinking 199", markup.Text);
        Assert.Equal(200, markup.Text!.Split('\n').Length);
    }
}
