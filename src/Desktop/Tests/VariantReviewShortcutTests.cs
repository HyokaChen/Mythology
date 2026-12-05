using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Core.Tools;
using Desktop.Controls;
using Xunit;

namespace Desktop.Tests;

/// <summary>变体审阅：按钮之外必须能用键盘完成 采用 / 继续修改。</summary>
public sealed class VariantReviewShortcutTests
{
    private static VariantReviewWindow CreateWindow() =>
        new(
            new ExploreDetails
            {
                Variants =
                [
                    new VariantResult
                    {
                        Id = "a",
                        Label = "克制版",
                        Content = "变体正文",
                    },
                ],
            }
        );

    [Fact]
    public void CtrlEnter_AppliesSelectedVariant()
    {
        HeadlessUiHost.Instance.Run(() =>
        {
            var window = CreateWindow();
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var modifiers = OperatingSystem.IsMacOS()
                ? RawInputModifiers.Meta
                : RawInputModifiers.Control;
            window.KeyPress(Key.Enter, modifiers, PhysicalKey.Enter, null);

            Assert.NotNull(window.Decision);
            Assert.Equal(VariantReviewAction.Apply, window.Decision!.Action);
            Assert.Equal("a", window.Decision.VariantId);
        });
    }

    [Fact]
    public void CtrlR_RefinesSelectedVariant()
    {
        HeadlessUiHost.Instance.Run(() =>
        {
            var window = CreateWindow();
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var modifiers = OperatingSystem.IsMacOS()
                ? RawInputModifiers.Meta
                : RawInputModifiers.Control;
            window.KeyPress(Key.R, modifiers, PhysicalKey.R, null);

            Assert.NotNull(window.Decision);
            Assert.Equal(VariantReviewAction.Refine, window.Decision!.Action);
        });
    }
}
