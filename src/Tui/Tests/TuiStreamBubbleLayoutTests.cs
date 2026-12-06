using Tui.Controls;
using XenoAtom.Terminal.UI;
using XenoAtom.Terminal.UI.Controls;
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
}
