using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desktop.Controls;
using Desktop.ViewModels;

namespace Desktop.Views;

public partial class SettingsView : UserControl
{
    /// <summary>MCP 传输选项（供下拉绑定）。</summary>
    public static readonly string[] TransportOptions = ["stdio", "streamable-http", "sse"];

    /// <summary>初始选中 Tab 索引（顺序：连接器0 / 嵌入1 / 上下文2 / MCP3 / 工具4 / 外观5 / 账号6 / 关于7）。</summary>
    public int InitialTab { get; set; }

    /// <summary>用户是否改过表单（主题即时开关不算；保存成功会复位）。</summary>
    public bool IsDirty { get; private set; }

    private bool _trackDirty;
    private string _settingQuery = "";
    private int _settingHitIndex = -1;
    private readonly List<(int TabIndex, Control Target)> _settingHits = [];

    public SettingsView()
    {
        InitializeComponent();

        // 只看用户正在操作的控件：程序化回填 / 发现模型 / 用量刷新不应弹“未保存”。
        AddHandler(TextBox.TextChangedEvent, OnSettingsInput, RoutingStrategies.Bubble);
        AddHandler(
            SelectingItemsControl.SelectionChangedEvent,
            OnSettingsInput,
            RoutingStrategies.Bubble
        );
        AddHandler(ToggleButton.IsCheckedChangedEvent, OnSettingsInput, RoutingStrategies.Bubble);
        AddHandler(KeyDownEvent, OnSettingsKeyDown, RoutingStrategies.Tunnel);
        Loaded += (_, _) =>
            Dispatcher.UIThread.Post(() => _trackDirty = true, DispatcherPriority.Loaded);

        DataContextChanged += (_, _) =>
        {
            if (_vm is not null)
                _vm.Saved -= OnSaved;
            _vm = DataContext as SettingsViewModel;
            if (_vm is not null)
                _vm.Saved += OnSaved;

            if (InitialTab > 0)
                SettingsTabControl.SelectedIndex = InitialTab;
        };
    }

    private SettingsViewModel? _vm;

    private SettingsViewModel? Vm => _vm;

    private void OnSettingsInput(object? sender, RoutedEventArgs e)
    {
        if (!_trackDirty || IsDirty)
            return;
        // TabControl 也发 SelectionChanged；切 Tab 不是表单修改。
        if (e.Source is TabControl or TabItem)
            return;
        // 下拉选择在 Popup 里完成，ComboBox 本身可能不是焦点；它仍是表单修改。
        if (e.Source is SelectingItemsControl)
        {
            IsDirty = true;
            return;
        }
        // 主题/减少动效即时生效，不参与「保存并生效」的脏判断。
        if (
            e.Source is ToggleSwitch
            {
                Name: "ThemeSwitch" or "ReducedMotionSwitch" or "FollowSystemSwitch"
            }
        )
            return;
        if (e.Source is TextBox { Name: "SettingsSearchBox" })
            return;
        if (e.Source is InputElement { IsFocused: true })
            IsDirty = true;
    }

    /// <summary>新增/删除卡片本身没有输入事件，但属于未保存修改。</summary>
    private void MarkDirty()
    {
        if (_trackDirty)
            IsDirty = true;
    }

    /// <summary>测试缝：程序化构造窗口后无需走用户输入，可直接清脏再关闭。</summary>
    internal void ClearDirty() => IsDirty = false;

    private void OnSettingsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled)
            return;
        if (e.Key == Key.F && (e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)) != 0)
        {
            FocusSearch();
            e.Handled = true;
        }
    }

    /// <summary>Ctrl/⌘+F / 搜索框：聚焦并全选，方便直接替换查询。</summary>
    internal void FocusSearch()
    {
        SettingsSearchBox.Focus();
        SettingsSearchBox.SelectAll();
    }

    private void SettingsSearchBox_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        _settingQuery = "";
        _settingHitIndex = -1;
        _settingHits.Clear();
        SettingsSearchCount.Text = "";
    }

    private void SettingsSearchBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (ImeGuard.IsComposing(SettingsSearchBox))
            return;
        switch (e.Key)
        {
            case Key.Enter:
            case Key.Down:
                SearchSettings(next: true);
                e.Handled = true;
                break;
            case Key.Up:
                SearchSettings(next: false);
                e.Handled = true;
                break;
            case Key.Escape:
                SettingsSearchBox.Text = "";
                SettingsSearchBox.Focus();
                e.Handled = true;
                break;
        }
    }

    private void SearchSettings(bool next)
    {
        var query = SettingsSearchBox.Text?.Trim() ?? "";
        if (query.Length == 0)
        {
            SettingsSearchCount.Text = "";
            return;
        }

        if (!string.Equals(query, _settingQuery, StringComparison.Ordinal))
        {
            _settingQuery = query;
            _settingHits.Clear();
            BuildSettingHits(query);
            _settingHitIndex = _settingHits.Count == 0 ? -1 : (next ? 0 : _settingHits.Count - 1);
        }
        else if (_settingHits.Count > 0)
        {
            _settingHitIndex =
                (_settingHitIndex + (next ? 1 : -1) + _settingHits.Count) % _settingHits.Count;
        }

        if (_settingHits.Count == 0)
        {
            SettingsSearchCount.Text = "无匹配";
            return;
        }

        SettingsSearchCount.Text = $"{_settingHitIndex + 1}/{_settingHits.Count}";
        var hit = _settingHits[_settingHitIndex];
        SettingsTabControl.SelectedIndex = hit.TabIndex;
        // 切换 Tab 后内容在下一帧完成布局，再滚动到具体设置项。
        Dispatcher.UIThread.Post(() => hit.Target.BringIntoView(), DispatcherPriority.Loaded);
    }

    /// <summary>逐 Tab 展开并收集可见文本匹配项；找不到时恢复原来的 Tab。</summary>
    private void BuildSettingHits(string query)
    {
        var original = SettingsTabControl.SelectedIndex;
        for (var i = 0; i < SettingsTabControl.Items.Count; i++)
        {
            SettingsTabControl.SelectedIndex = i;
            UpdateLayout();
            if (SettingsTabControl.Items[i] is not TabItem { Content: Control content })
                continue;
            foreach (var text in content.GetVisualDescendants().OfType<TextBlock>())
            {
                if (!text.IsVisible || string.IsNullOrWhiteSpace(text.Text))
                    continue;
                if (text.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
                    _settingHits.Add((i, text));
            }
        }
        SettingsTabControl.SelectedIndex = original;
    }

    /// <summary>保存成功 → 清脏并关闭设置窗口（与 TUI SettingsDialog 保存后关闭一致）。</summary>
    private void OnSaved()
    {
        IsDirty = false;
        Dispatcher.UIThread.Post(CloseWindow);
    }

    private void CloseWindow() => (TopLevel.GetTopLevel(this) as Window)?.Close();

    private void AddApiKey_OnClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm)
            return;
        // 新卡片直接进入编辑态（展示态无内容可看）；经 VM 工厂创建以订阅改名事件。
        // 插到顶部：添加按钮在列表上方，追加到末尾会掉出视口，用户还得滚到底才能填。
        var row = vm.NewApiKeyRow();
        row.IsEditing = true;
        vm.ApiKeys.Insert(0, row);
        MarkDirty();
    }

    /// <summary>卡片「修改」：切到编辑态（同一时刻只展开一张）。</summary>
    private void EditApiKey_OnClick(object? sender, RoutedEventArgs e) =>
        BeginEdit(sender, Vm?.ApiKeys);

    /// <summary>嵌入卡片「修改」。</summary>
    private void EditEmbeddingApiKey_OnClick(object? sender, RoutedEventArgs e) =>
        BeginEdit(sender, Vm?.EmbeddingApiKeys);

    /// <summary>MCP 卡片「修改」。</summary>
    private void EditMcp_OnClick(object? sender, RoutedEventArgs e) =>
        BeginEdit(sender, Vm?.McpServers);

    /// <summary>卡片「完成」：收起编辑态（三种卡片共用）。</summary>
    private void EndEdit_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is IEditToggleRow row)
            row.IsEditing = false;
    }

    private static void BeginEdit(object? sender, IReadOnlyList<IEditToggleRow>? rows)
    {
        if ((sender as Control)?.DataContext is not IEditToggleRow target)
            return;
        if (rows is not null)
            foreach (var row in rows)
                row.IsEditing = ReferenceEquals(row, target);
    }

    /// <summary>「发现模型」→ 从当前提供商 API 拉取模型列表（异步；VM 内完成状态更新）。</summary>
    private async void DiscoverModels_OnClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null)
            await Vm.DiscoverModelsAsync();
    }

    /// <summary>嵌入 Tab「发现模型」→ 同一发现逻辑（独立 embedding 连接器）。</summary>
    private async void DiscoverEmbeddingModels_OnClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null)
            await Vm.DiscoverEmbeddingModelsAsync();
    }

    private void RemoveApiKey_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ApiKeyRow row } && Vm?.ApiKeys.Remove(row) == true)
            MarkDirty();
    }

    private void AddEmbeddingApiKey_OnClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm)
            return;
        // 与聊天密钥一致：插到顶部，新卡片就在「添加密钥」按钮下方可见。
        var row = vm.NewApiKeyRow();
        row.IsEditing = true;
        vm.EmbeddingApiKeys.Insert(0, row);
        MarkDirty();
    }

    private void RemoveEmbeddingApiKey_OnClick(object? sender, RoutedEventArgs e)
    {
        if (
            sender is Button { DataContext: ApiKeyRow row }
            && Vm?.EmbeddingApiKeys.Remove(row) == true
        )
            MarkDirty();
    }

    private void AddMcp_OnClick(object? sender, RoutedEventArgs e)
    {
        // 新卡片直接进入编辑态；添加按钮在列表上方，插到顶部才落在视口内。
        Vm?.McpServers.Insert(
            0,
            new McpServerRow("", "stdio", "", "", "", true) { IsEditing = true }
        );
        MarkDirty();
    }

    private void RemoveMcp_OnClick(object? sender, RoutedEventArgs e)
    {
        if (
            sender is Button { DataContext: McpServerRow row }
            && Vm?.McpServers.Remove(row) == true
        )
            MarkDirty();
    }

    /// <summary>「去登录」→ 打开独立 CloudLoginWindow（OAuth / 设备码 / 手动 Key）。</summary>
    private async void CloudLogin_OnClick(object? sender, RoutedEventArgs e)
    {
        if (Vm?.CloudAuth is not { } cloudAuth)
            return;
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;
        var login = new CloudLoginWindow(cloudAuth);
        await login.ShowDialog(owner);
        Vm.RefreshCloudSession(); // 登录窗口关闭后刷新账号状态（不重载设置表单）
    }

    private void CloudLogout_OnClick(object? sender, RoutedEventArgs e)
    {
        Vm?.Logout();
    }

    /// <summary>「刷新」→ 重新拉取本月积分（零价查询）。</summary>
    private async void UsageRefresh_OnClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null)
            await Vm.RefreshUsageAsync();
    }

    /// <summary>「扫码绑定 / 重新扫码」→ 触发微信握手（QR 由通道服务出，卡片展示）。</summary>
    private async void WeChatBind_OnClick(object? sender, RoutedEventArgs e)
    {
        if (Vm?.WeChat is not { } weChat)
            return;

        await weChat.BindAsync();
    }

    /// <summary>「解除绑定」→ 清掉落盘凭证并释放轮询权。</summary>
    private void WeChatUnbind_OnClick(object? sender, RoutedEventArgs e)
    {
        if (Vm?.WeChat?.Unbind() != true)
            return;
    }
}
