using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Core.Data;
using Core.Tools;
using Desktop.ViewModels;
using Desktop.Views;
using Xunit;

namespace Desktop.Tests;

/// <summary>设定面板搜索框：Esc 清空当前搜索并保持焦点，不把按键漏给宿主窗口。</summary>
public sealed class SetUpPanelSearchKeyboardTests : IDisposable
{
    private const string NovelId = "n1";
    private readonly string _root;
    private readonly FileNovelStore _store;

    public SetUpPanelSearchKeyboardTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"desktop-setup-search-{Guid.NewGuid():N}");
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
    public async Task Escape_ClearsActiveSectionSearch()
    {
        await _store.SaveNovel(new Novel { Id = NovelId, Title = "搜索键盘测试" });
        await _store.SaveCharacter(
            new Character
            {
                Id = "c1",
                NovelId = NovelId,
                Name = "阿风",
            }
        );
        var vm = new SetUpPanelViewModel(
            _store,
            null,
            new ToolRegistry(),
            null,
            () => NovelId,
            null,
            a => a()
        );
        await vm.RefreshAsync();
        vm.ActiveSection = 1;

        HeadlessUiHost.Instance.Run(() =>
        {
            var view = new SetUpPanelView { DataContext = vm };
            var window = new Window
            {
                Content = view,
                Width = 360,
                Height = 640,
            };
            window.Show();

            var search = WaitForSearchBox(view);
            search.Focus();
            search.Text = "不存在的名字";
            for (var i = 0; i < 40 && vm.SearchText != search.Text; i++)
                Pump();
            Assert.Equal("不存在的名字", vm.SearchText);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);

            Assert.Equal("", vm.SearchText);
            Assert.True(search.IsFocused, "Esc 清空后焦点应留在搜索框");
        });
    }

    private static TextBox WaitForSearchBox(Control view)
    {
        for (var i = 0; i < 100; i++)
        {
            Dispatcher.UIThread.RunJobs();
            var search = view.GetVisualDescendants()
                .OfType<TextBox>()
                .FirstOrDefault(t => t.Classes.Contains("SearchField") && t.IsEffectivelyVisible);
            if (search is not null)
                return search;
            Thread.Sleep(5);
        }
        Assert.Fail("未找到设定面板搜索框");
        throw new InvalidOperationException();
    }

    private static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(5);
    }
}
