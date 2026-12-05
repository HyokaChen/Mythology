using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Core.Data;
using Desktop.Controls;
using Xunit;

namespace Desktop.Tests;

/// <summary>
/// 世界规则表单的键盘闭环：Esc 取消当前表单，Ctrl/⌘+Enter 保存当前表单。
/// 用真实 FileNovelStore + headless 控件树，验证键路确实接到表单而不是只存在 handler。
/// </summary>
public sealed class WorldRulePanelKeyboardTests : IDisposable
{
    private const string NovelId = "n1";
    private readonly string _root;
    private readonly FileNovelStore _store;

    public WorldRulePanelKeyboardTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"desktop-world-rule-{Guid.NewGuid():N}");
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
    public async Task Escape_CancelsRuleForm_AndCommandEnterSavesSetting()
    {
        await _store.SaveNovel(new Novel { Id = NovelId, Title = "规则键盘测试" });

        HeadlessUiHost.Instance.Run(() =>
        {
            var panel = new WorldRulePanel(_store, NovelId);
            var window = new Window
            {
                Content = panel,
                Width = 760,
                Height = 900,
            };
            window.Show();
            PumpUntil(
                () =>
                    panel.GetVisualDescendants().OfType<Button>().Any(b => HasText(b, "新建规则")),
                "世界规则面板加载"
            );

            var newRule = panel
                .GetVisualDescendants()
                .OfType<Button>()
                .First(b => HasText(b, "新建规则"));
            newRule.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var ruleForm = Form(panel, "RuleFormScroll");
            PumpUntil(() => ruleForm.IsVisible, "规则表单打开");

            var ruleDescription = panel
                .GetVisualDescendants()
                .OfType<TextBox>()
                .First(t =>
                    t.PlaceholderText?.StartsWith("说明", StringComparison.Ordinal) == true
                );
            ruleDescription.Focus();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            PumpUntil(() => !ruleForm.IsVisible, "Esc 应取消规则表单");

            var tabs = panel
                .GetVisualDescendants()
                .OfType<TabControl>()
                .First(t => string.Equals(t.Name, "ViewTabs", StringComparison.Ordinal));
            tabs.SelectedIndex = 1;
            Pump();
            var addSetting = panel
                .GetVisualDescendants()
                .OfType<Button>()
                .First(b => HasText(b, "新建设定"));
            addSetting.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var settingForm = Form(panel, "SettingFormScroll");
            PumpUntil(() => settingForm.IsVisible, "设定表单打开");

            var title = panel
                .GetVisualDescendants()
                .OfType<TextBox>()
                .First(t =>
                    t.PlaceholderText?.StartsWith("设定标题", StringComparison.Ordinal) == true
                );
            var content = panel
                .GetVisualDescendants()
                .OfType<TextBox>()
                .First(t => t.AcceptsReturn);
            title.Text = "宗门礼制";
            content.Text = "外门弟子不得御剑。";
            title.Focus();

            var command = OperatingSystem.IsMacOS()
                ? RawInputModifiers.Meta
                : RawInputModifiers.Control;
            window.KeyPress(Key.Enter, command, PhysicalKey.Enter, null);
            PumpUntil(() => !settingForm.IsVisible, "Ctrl/⌘+Enter 应保存设定");
        });

        var setting = Assert.Single(
            (await _store.GetWorldRules(NovelId)).Where(r =>
                r.EntryKind == WorldRuleEntryKind.Setting
            )
        );
        Assert.Equal("宗门礼制", setting.Description);
        Assert.Equal("外门弟子不得御剑。", setting.Content);
    }

    private static ScrollViewer Form(Control panel, string name) =>
        panel
            .GetVisualDescendants()
            .OfType<ScrollViewer>()
            .First(s => string.Equals(s.Name, name, StringComparison.Ordinal));

    private static bool HasText(Button button, string text) =>
        button.Content is TextBlock block
            ? string.Equals(block.Text, text, StringComparison.Ordinal)
            : string.Equals(button.Content as string, text, StringComparison.Ordinal);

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
        for (var i = 0; i < 200; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
                return;
            Thread.Sleep(10);
        }
        Assert.Fail($"等待超时：{message}");
    }
}
