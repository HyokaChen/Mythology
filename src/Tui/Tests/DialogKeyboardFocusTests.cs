using Tui.Controls;
using XenoAtom.Terminal;
using XenoAtom.Terminal.UI;
using XenoAtom.Terminal.UI.Controls;
using XenoAtom.Terminal.UI.Hosting;
using Xunit;

namespace Tui.Tests;

/// <summary>
/// 筛选/移动卷对话框的底部提示写着 Enter 应用/确认；打开时应把焦点放到主按钮，
/// 这样 Enter 才不是打开下拉而是执行提示的动作。
/// </summary>
[Collection(TerminalUiCollection.Name)]
public sealed class DialogKeyboardFocusTests : TerminalUiFixture
{
    protected override Visual CreateRoot() => new Markup("dialog keyboard root");

    protected override TerminalAppOptions CreateOptions() =>
        new() { HostKind = TerminalHostKind.Fullscreen };

    [Fact]
    public async Task ChapterFilter_OpensWithApplyFocused_AndEnterApplies()
    {
        ChapterListFilter? applied = null;
        await OnUiAsync(() =>
        {
            ChapterFilterDialog.Show(ChapterListFilter.None, [], filter => applied = filter);
            return true;
        });

        await WaitUntilAsync(
            async () => await OnUiAsync(() => App!.FocusedElement is Button),
            "章节筛选窗主按钮获得焦点"
        );

        Backend.PushEvent(new TerminalKeyEvent { Key = TerminalKey.Enter });
        await WaitUntilAsync(async () => applied is not null, "Enter 应用筛选条件");
        Assert.Equal(ChapterListFilter.None, applied);
    }

    [Fact]
    public async Task VolumePicker_OpensWithConfirmFocused_AndEnterPicks()
    {
        string? picked = "sentinel";
        await OnUiAsync(() =>
        {
            VolumePickerDialog.Show([], null, volumeId => picked = volumeId);
            return true;
        });

        await WaitUntilAsync(
            async () => await OnUiAsync(() => App!.FocusedElement is Button),
            "移动卷窗确认按钮获得焦点"
        );

        Backend.PushEvent(new TerminalKeyEvent { Key = TerminalKey.Enter });
        await WaitUntilAsync(async () => picked is null, "Enter 确认未分卷");
    }
}
