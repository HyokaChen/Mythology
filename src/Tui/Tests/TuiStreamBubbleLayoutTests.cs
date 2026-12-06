using Tui.Controls;
using XenoAtom.Terminal.UI;
using XenoAtom.Terminal.UI.Controls;
using XenoAtom.Terminal.UI.Geometry;
using Xunit;

namespace Tui.Tests;

/// <summary>
/// 流式 delta 必须原地更新同一个文档视觉；如果每批 delta 都替换 DocumentFlowItem，
/// 257 条历史消息的会话会在每个 token 批次重建整段布局，输入/滚动直接卡死。
/// </summary>
[Collection(TerminalUiCollection.Name)]
public sealed class TuiStreamBubbleLayoutTests : TerminalUiFixture
{
    private DocumentFlow _flow = null!;

    protected override Visual CreateRoot()
    {
        _flow = new DocumentFlow { FollowTail = true, ItemSpacing = 0 };
        return _flow;
    }

    [Fact]
    public async Task InPlaceStreamingUpdate_GrowsExtentWithoutReplacingDocument()
    {
        var manager = new StreamBubbleManager(_flow, PanelThemes.Dark);

        await OnUiAsync(() =>
        {
            manager.AppendAssistantDelta(new string('a', 64));
            return true;
        });
        await WaitUntilAsync(
            async () =>
                await OnUiAsync(() => _flow.Items.Count == 1 && _flow.Scroll.ExtentHeight > 0),
            "首批流式内容完成布局"
        );

        var content = await OnUiAsync(() => _flow.Items[0].Content);
        var before = await OnUiAsync(() => _flow.Scroll.ExtentHeight);

        await OnUiAsync(() =>
        {
            manager.AppendAssistantDelta(new string('b', 2000));
            return true;
        });
        await WaitUntilAsync(
            async () => await OnUiAsync(() => _flow.Scroll.ExtentHeight > before),
            "原地更新后流式气泡高度增长"
        );

        var afterContent = await OnUiAsync(() => _flow.Items[0].Content);
        Assert.Same(content, afterContent);
    }

    [Fact]
    public async Task ReplacingOneItem_KeepsOtherDocumentsAndUpdatesExtent()
    {
        await OnUiAsync(() =>
        {
            for (var i = 0; i < 3; i++)
                _flow.Items.Add(MakeItem($"history {i}"));
            return true;
        });
        await WaitUntilAsync(
            async () =>
                await OnUiAsync(() => _flow.Items.Count == 3 && _flow.Scroll.ExtentHeight > 0),
            "三条历史完成布局"
        );

        var before = await OnUiAsync(() => _flow.Scroll.ExtentHeight);
        await OnUiAsync(() =>
        {
            _flow.Items[1] = MakeItem(new string('x', 1200));
            return true;
        });
        await WaitUntilAsync(
            async () => await OnUiAsync(() => _flow.Scroll.ExtentHeight > before),
            "替换中间项后布局扩展"
        );

        Assert.Equal(3, await OnUiAsync(() => _flow.Items.Count));
    }

    private static DocumentFlowItem MakeItem(string text) =>
        new()
        {
            Content = new FlowDocument().Add(new Markup(text).Wrap(true)),
            Alignment = DocumentFlowAlignment.Stretch,
            Padding = new Thickness(3, 1, 3, 1),
        };
}
