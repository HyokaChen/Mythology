using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Core.Data;
using Desktop.Controls;
using Xunit;

namespace Desktop.Tests;

/// <summary>
/// 分支树：消息/标签搜索必须即时过滤；现有提示里的 s / l 快捷键必须真的可用。
/// </summary>
public sealed class TreeWindowSearchTests
{
    private static readonly HeadlessUiHost Ui = HeadlessUiHost.Instance;

    private static SessionTreeStructure Tree() =>
        new()
        {
            ActiveEntryIds = ["root"],
            ActiveLeafId = "root",
            Nodes =
            [
                new SessionTreeNode
                {
                    EntryId = "root",
                    DisplayText = "开场",
                    Type = JsonlEntryType.Message,
                    Role = "user",
                    Order = 1,
                    ChildIds = ["b", "c"],
                },
                new SessionTreeNode
                {
                    EntryId = "b",
                    ParentEntryId = "root",
                    DisplayText = "雨夜伏笔",
                    Type = JsonlEntryType.Message,
                    Role = "assistant",
                    Order = 2,
                    Labels = ["线索"],
                },
                new SessionTreeNode
                {
                    EntryId = "c",
                    ParentEntryId = "root",
                    DisplayText = "普通消息",
                    Type = JsonlEntryType.Message,
                    Role = "assistant",
                    Order = 3,
                },
            ],
        };

    [Fact]
    public void SearchFiltersMessagesAndLabels()
    {
        Ui.Run(() =>
        {
            var window = new TreeWindow(Tree(), _ => { });
            window.Show();
            try
            {
                var list = window.FindControl<ListBox>("TreeList")!;
                var search = window.FindControl<TextBox>("SearchBox")!;
                Dispatcher.UIThread.RunJobs();

                search.Text = "线索";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, list.ItemCount);
                Assert.Contains(
                    "雨夜伏笔",
                    list.SelectedItem!.ToString(),
                    StringComparison.Ordinal
                );

                search.Text = "不存在";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, list.ItemCount);
                Assert.True(window.FindControl<TextBlock>("EmptyNote")!.IsVisible);

                search.Text = "";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(3, list.ItemCount);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void SShortcut_NavigatesWithSummary_AndLShortcutOpensLabelInput()
    {
        Ui.Run(() =>
        {
            NavigationResult? result = null;
            var window = new TreeWindow(Tree(), value => result = value);
            window.Show();
            try
            {
                var list = window.FindControl<ListBox>("TreeList")!;
                var labelPanel = window.FindControl<StackPanel>("LabelPanel")!;
                Dispatcher.UIThread.RunJobs();

                list.SelectedIndex = 1;
                list.Focus();
                window.KeyPress(Key.L, RawInputModifiers.None, PhysicalKey.L, null);
                Assert.True(labelPanel.IsVisible);

                // Esc 先收起标签面板并把焦点还给列表，再按 s 才走分支快捷键。
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Assert.False(labelPanel.IsVisible);
                window.KeyPress(Key.S, RawInputModifiers.None, PhysicalKey.S, null);
                Assert.NotNull(result);
                Assert.True(result!.GenerateSummary);
                Assert.Equal("b", result.EntryId);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
