using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Core.Data;
using Desktop.Controls;
using Xunit;

namespace Desktop.Tests;

/// <summary>实体编辑窗：Ctrl/⌘S 必须和保存按钮走同一条保存路径并关窗。</summary>
public sealed class EntityEditSaveShortcutTests : IDisposable
{
    private const string NovelId = "n1";
    private const string CharacterId = "c1";
    private readonly string _root;
    private readonly FileNovelStore _store;

    public EntityEditSaveShortcutTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"desktop-entity-save-{Guid.NewGuid():N}");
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
    public async Task CtrlS_SavesAndCloses()
    {
        await _store.SaveNovel(new Novel { Id = NovelId, Title = "快捷键测试" });
        await _store.SaveCharacter(
            new Character
            {
                Id = CharacterId,
                NovelId = NovelId,
                Name = "测试角色",
            }
        );

        HeadlessUiHost.Instance.Run(() =>
        {
            var window = new EntityEditWindow(_store, EntityType.Character, NovelId, CharacterId);
            window.Show();
            try
            {
                for (var i = 0; i < 100 && !window.IsVisible; i++)
                    Dispatcher.UIThread.RunJobs();

                for (
                    var i = 0;
                    i < 200
                        && !window
                            .GetVisualDescendants()
                            .OfType<TextBox>()
                            .Any(textBox => textBox.Text == "测试角色");
                    i++
                )
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(10);
                }

                var modifiers = OperatingSystem.IsMacOS()
                    ? RawInputModifiers.Meta
                    : RawInputModifiers.Control;
                window.KeyPress(Key.S, modifiers, PhysicalKey.S, null);

                for (var i = 0; i < 100 && window.IsVisible; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(10);
                }
                Assert.False(window.IsVisible);
            }
            finally
            {
                if (window.IsVisible)
                    window.Close();
            }
        });

        Assert.Equal("测试角色", (await _store.GetCharacter(NovelId, CharacterId))!.Name);
    }
}
