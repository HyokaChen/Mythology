using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Core.Data;
using Core.Novels;
using Desktop.Controls;
using Xunit;

namespace Desktop.Tests;

/// <summary>全书检索结果：二次筛选应按章节标题 / 命中字段 / 片段即时过滤。</summary>
public sealed class ChapterSearchWindowFilterTests
{
    [Fact]
    public void SearchFiltersHits_AndClearRestoresAll()
    {
        HeadlessUiHost.Instance.Run(() =>
        {
            var hits = new List<ChapterSearchHit>
            {
                new(
                    new Chapter
                    {
                        Id = "c1",
                        Order = 1,
                        Title = "雨夜",
                    },
                    ChapterSearchField.Content,
                    "青铜铃会在雨夜响。",
                    2
                ),
                new(
                    new Chapter
                    {
                        Id = "c2",
                        Order = 2,
                        Title = "风起",
                    },
                    ChapterSearchField.Title,
                    "风从山口来。",
                    1
                ),
            };
            var window = new ChapterSearchWindow(null!, "n1", "雨", hits);
            window.Show();
            try
            {
                var list = window.GetVisualDescendants().OfType<ListBox>().Single();
                var search = window
                    .GetVisualDescendants()
                    .OfType<TextBox>()
                    .Single(textBox => textBox.Name == "SearchBox");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, list.ItemCount);

                search.Text = "青铜";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, list.ItemCount);
                Assert.Contains("雨夜", list.SelectedItem!.ToString(), StringComparison.Ordinal);

                search.Text = "不存在";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, list.ItemCount);

                search.Text = "";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, list.ItemCount);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
