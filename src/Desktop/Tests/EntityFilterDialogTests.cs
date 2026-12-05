using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Desktop.Controls;
using Desktop.Models;
using Xunit;

namespace Desktop.Tests;

/// <summary>实体筛选窗的键盘闭环：焦点在动作区时 Enter 等同「应用」。</summary>
public sealed class EntityFilterDialogTests
{
    [Fact]
    public void Enter_AppliesSelectedFilter()
    {
        HeadlessUiHost.Instance.Run(() =>
        {
            EntityListFilter? applied = null;
            var dialog = new EntityFilterDialog(
                "角色",
                new EntityFilterField("定位", [("全部", null), ("主角", "Protagonist")]),
                null,
                new EntityListFilter("Protagonist"),
                filter => applied = filter
            );
            dialog.Show();

            PumpUntil(
                () => dialog.FindControl<Button>("ApplyButton") is { IsEffectivelyVisible: true },
                "筛选窗动作区"
            );
            dialog.FindControl<Button>("ApplyButton")!.Focus();
            Pump();

            dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            PumpUntil(() => !dialog.IsVisible, "Enter 应关闭筛选窗");

            Assert.Equal(new EntityListFilter("Protagonist"), applied);
        });
    }

    private static void Pump()
    {
        for (var i = 0; i < 40; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }

    private static void PumpUntil(Func<bool> condition, string message)
    {
        for (var i = 0; i < 100; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
                return;
            Thread.Sleep(5);
        }
        Assert.Fail(message);
    }
}
