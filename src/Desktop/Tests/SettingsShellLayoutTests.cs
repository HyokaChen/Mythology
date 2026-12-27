using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desktop.ViewModels;
using Desktop.Views;
using Xunit;

namespace Desktop.Tests;

/// <summary>
/// 设置壳（左栏导航 + 模板页标题）回归锁：页面标题来自当前 Tab 的 Header（在 TabItem.Content
/// 之外，不污染设置搜索），切 Tab 时同步更新。
/// </summary>
public sealed class SettingsShellLayoutTests
{
    [Fact]
    public void PageTitle_FollowsSelectedTabHeader()
    {
        var vm = new SettingsViewModel();

        HeadlessUiHost.Instance.Run(() =>
        {
            var window = new SettingsWindow
            {
                DataContext = vm,
                Width = 760,
                Height = 720,
            };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                var view = Assert.IsType<SettingsView>(window.Content);
                var tabControl = view.FindControl<TabControl>("SettingsTabControl");
                Assert.NotNull(tabControl);

                var headings = view.GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Where(t => t.Classes.Contains("SectionHeading"))
                    .Select(t => t.Text ?? "")
                    .ToList();

                Assert.Contains("设置", headings);
                Assert.Contains("连接器", headings);

                tabControl!.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                headings = view.GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Where(t => t.Classes.Contains("SectionHeading"))
                    .Select(t => t.Text ?? "")
                    .ToList();

                Assert.Contains("嵌入", headings);
                Assert.DoesNotContain("连接器", headings);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
