using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Core.Data;
using Desktop.Controls;
using Xunit;

namespace Desktop.Tests;

/// <summary>
/// 笔记窗口：状态过滤之外，标题/正文搜索必须即时重建列表；无命中时给出专用空态。
/// </summary>
public sealed class NotesWindowSearchTests : IDisposable
{
    private const string NovelId = "n1";
    private readonly string _root;
    private readonly FileNovelStore _store;

    public NotesWindowSearchTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"desktop-notes-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _store = new FileNovelStore(Path.Combine(_root, "novels"), Path.Combine(_root, "myth"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响测试结论
        }
    }

    [Fact]
    public async Task SearchFiltersTitleAndBody_AndNoMatchShowsEmptyState()
    {
        await _store.SaveNovel(new Novel { Id = NovelId, Title = "笔记测试" });
        await _store.SaveNote(
            new AuthorNote
            {
                Id = "note1",
                NovelId = NovelId,
                Title = "伏笔",
                Body = "青铜铃会在雨夜响。",
            }
        );
        await _store.SaveNote(
            new AuthorNote
            {
                Id = "note2",
                NovelId = NovelId,
                Title = "人物",
                Body = "主角怕水。",
            }
        );

        HeadlessUiHost.Instance.Run(() =>
        {
            var window = new NotesWindow(_store, null, NovelId, "笔记测试");
            window.Show();
            try
            {
                var list = window.FindControl<ListBox>("NoteList")!;
                var search = window.FindControl<TextBox>("SearchBox")!;
                PumpUntil(() => list.ItemCount == 2, "笔记加载");

                search.Text = "青铜铃";
                PumpUntil(() => list.ItemCount == 1, "正文搜索");
                Assert.Contains("伏笔", list.SelectedItem!.ToString(), StringComparison.Ordinal);

                search.Text = "不存在";
                PumpUntil(() => list.ItemCount == 0, "无匹配搜索");
                Assert.True(window.FindControl<Border>("EmptyNote")!.IsVisible);
                Assert.Equal("没有匹配的笔记", window.FindControl<TextBlock>("EmptyTitle")!.Text);

                search.Text = "";
                PumpUntil(() => list.ItemCount == 2, "清空搜索");
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void PumpUntil(Func<bool> condition, string what)
    {
        for (var i = 0; i < 100; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
                return;
            Thread.Sleep(10);
        }
        Assert.Fail($"等待超时：{what}");
    }
}
