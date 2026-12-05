using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Desktop.Controls;
using Desktop.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Desktop.Views;

public partial class MainWindow : Window
{
    private double _normalWidth = Core.Data.UiConfig.DefaultWindowWidth;
    private double _normalHeight = Core.Data.UiConfig.DefaultWindowHeight;
    private int _normalX = int.MinValue;
    private int _normalY = int.MinValue;
    private bool _windowGeometrySaved;
    private bool _sidePanelCollapsed;
    private double _sidePanelWidth = Core.Data.UiConfig.DefaultOutlinePanelWidth;

    public MainWindow()
    {
        InitializeComponent();
        KeyDown += MainWindow_OnKeyDown;
        Loaded += OnLoadedRestorePanelWidth;
        SizeChanged += (_, _) => CaptureNormalGeometry();
        PositionChanged += (_, _) => CaptureNormalGeometry();
        Closing += OnClosingSaveGeometry;
    }

    /// <summary>只记录正常态位置/尺寸；最大化时的屏幕尺寸不能覆盖下次的还原尺寸。</summary>
    private void CaptureNormalGeometry()
    {
        if (WindowState != WindowState.Normal)
            return;
        if (!double.IsFinite(Width) || !double.IsFinite(Height))
            return;
        _normalWidth = Width;
        _normalHeight = Height;
        _normalX = Position.X;
        _normalY = Position.Y;
    }

    private void OnClosingSaveGeometry(object? sender, WindowClosingEventArgs e)
    {
        if (_windowGeometrySaved)
            return;
        _windowGeometrySaved = true;
        CaptureNormalGeometry();

        var store = ConfigStoreAccessor();
        if (store is null)
            return;

        var config = store.Load();
        config.Ui.WindowWidth = Core.Data.UiConfig.ClampWindowWidth(_normalWidth);
        config.Ui.WindowHeight = Core.Data.UiConfig.ClampWindowHeight(_normalHeight);
        config.Ui.WindowX = _normalX;
        config.Ui.WindowY = _normalY;
        config.Ui.WindowMaximized = WindowState == WindowState.Maximized;
        _ = store.SaveAsync(config);
    }

    /// <summary>启动时恢复上次的窗口位置/尺寸与设定面板列宽（非法/缺失 → 默认）。</summary>
    private void OnLoadedRestorePanelWidth(object? sender, RoutedEventArgs e)
    {
        Loaded -= OnLoadedRestorePanelWidth;
        var config = ConfigStoreAccessor()?.Load();
        if (config is null)
            return;
        var ui = config.Ui;

        // 先回到 Normal 才能设置正常态尺寸/位置；最后再恢复最大化。
        WindowState = WindowState.Normal;
        Width = Core.Data.UiConfig.ClampWindowWidth(ui.WindowWidth);
        Height = Core.Data.UiConfig.ClampWindowHeight(ui.WindowHeight);
        if (ui.WindowX != int.MinValue && ui.WindowY != int.MinValue)
        {
            var position = new PixelPoint(ui.WindowX, ui.WindowY);
            if (IsVisibleOnAnyScreen(position))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = position;
            }
        }

        _normalWidth = Width;
        _normalHeight = Height;
        _normalX = Position.X;
        _normalY = Position.Y;

        if (ui.WindowMaximized)
            WindowState = WindowState.Maximized;

        if (MainColumns.ColumnDefinitions.Count >= 3)
        {
            _sidePanelWidth = Core.Data.UiConfig.ClampWidth(ui.OutlinePanelWidth);
            MainColumns.ColumnDefinitions[2].Width = new GridLength(
                _sidePanelWidth,
                GridUnitType.Pixel
            );
        }
    }

    /// <summary>保存的位置至少落在某块屏幕内，否则交给系统居中（拔掉外接屏后不跑到屏幕外）。</summary>
    private bool IsVisibleOnAnyScreen(PixelPoint position) =>
        Screens.All.Any(screen =>
            position.X >= screen.Bounds.X
            && position.X < screen.Bounds.X + screen.Bounds.Width
            && position.Y >= screen.Bounds.Y
            && position.Y < screen.Bounds.Y + screen.Bounds.Height
        );

    /// <summary>拖拽结束：列宽归一后落盘（先 Load 再改字段再 Save，避免覆盖 providers 等其它节）。</summary>
    private async void SidePanelSplitter_OnDragCompleted(object? sender, VectorEventArgs e)
    {
        if (MainColumns.ColumnDefinitions.Count < 3)
            return;
        await PersistPanelWidthAsync(MainColumns.ColumnDefinitions[2].ActualWidth);
    }

    /// <summary>双击分隔条：复位到默认 320 并落盘。</summary>
    private async void SidePanelSplitter_OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (MainColumns.ColumnDefinitions.Count < 3)
            return;
        await PersistPanelWidthAsync(Core.Data.UiConfig.DefaultOutlinePanelWidth);
    }

    private async Task PersistPanelWidthAsync(double rawWidth)
    {
        var store = ConfigStoreAccessor();
        if (store is null || MainColumns.ColumnDefinitions.Count < 3)
            return;

        var width = Core.Data.UiConfig.ClampWidth(rawWidth);
        _sidePanelWidth = width;
        MainColumns.ColumnDefinitions[2].Width = new GridLength(width, GridUnitType.Pixel);
        var config = store.Load();
        config.Ui.OutlinePanelWidth = width;
        await store.SaveAsync(config);
    }

    /// <summary>DI 里的 ConfigStore（测试/设计时可能为 null）。</summary>
    private static Core.Data.ConfigStore? ConfigStoreAccessor() =>
        Program.Services?.GetService<Core.Data.ConfigStore>();

    /// <summary>
    /// 全局快捷键（对齐 TUI：Ctrl/⌘+P 设置 / O 项目 / N 新建 / F1 帮助 / T 主题）。
    ///
    /// 注意：快捷键注册在 Window.KeyDown；输入框内组合键由 TextBox 自行处理，
    /// 此处仅捕获未被输入控件消费的全局组合键。
    /// </summary>
    private void MainWindow_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not ViewModels.MainWindowViewModel vm)
            return;

        // F1 是跨平台帮助键；macOS 的 Cmd+H 被系统 Hide 占用，不再抢。
        if (e.Key == Key.F1)
        {
            ShowAbout();
            e.Handled = true;
            return;
        }

        var command = e.KeyModifiers.HasFlag(ShortcutFormatter.CommandModifiers);
        if (!command)
            return;

        switch (e.Key)
        {
            case Key.P:
            case Key.OemComma:
                OpenSettings();
                e.Handled = true;
                break;
            case Key.O:
                vm.ShowNovelPicker();
                e.Handled = true;
                break;
            case Key.E:
                vm.ShowSessionPicker();
                e.Handled = true;
                break;
            case Key.N:
                vm.NewConversationCommand.Execute();
                e.Handled = true;
                break;
            case Key.H when !OperatingSystem.IsMacOS():
                ShowAbout();
                e.Handled = true;
                break;
            case Key.T:
                vm.ToggleTheme();
                e.Handled = true;
                break;
            case Key.K:
                vm.ShowCommandPalette();
                e.Handled = true;
                break;
            case Key.B:
                ToggleSidePanel();
                e.Handled = true;
                break;
        }
    }

    /// <summary>Ctrl/⌘+B：折叠/展开右侧设定面板；展开时回到折叠前的宽度。</summary>
    private void ToggleSidePanel()
    {
        if (MainColumns.ColumnDefinitions.Count < 3)
            return;

        var splitterColumn = MainColumns.ColumnDefinitions[1];
        var panelColumn = MainColumns.ColumnDefinitions[2];
        _sidePanelCollapsed = !_sidePanelCollapsed;

        if (_sidePanelCollapsed)
        {
            _sidePanelWidth = Math.Max(
                Core.Data.UiConfig.MinOutlinePanelWidth,
                panelColumn.ActualWidth
            );
            splitterColumn.Width = new GridLength(0);
            panelColumn.MinWidth = 0;
            panelColumn.Width = new GridLength(0);
        }
        else
        {
            panelColumn.MinWidth = Core.Data.UiConfig.MinOutlinePanelWidth;
            splitterColumn.Width = new GridLength(6);
            panelColumn.Width = new GridLength(
                Core.Data.UiConfig.ClampWidth(_sidePanelWidth),
                GridUnitType.Pixel
            );
        }

        SidePanelSplitter.IsVisible = !_sidePanelCollapsed;
        SetUpPanel.IsVisible = !_sidePanelCollapsed;
        TodoPanel.IsVisible = !_sidePanelCollapsed;
    }

    /// <summary>打开设置窗口。</summary>
    private void OpenSettings()
    {
        if (Program.Services is null)
            return;
        var vm = Program.Services.GetRequiredService<ViewModels.SettingsViewModel>().Refresh();
        var window = new SettingsWindow { DataContext = vm };
        window.ShowDialog(this);
    }

    /// <summary>显示帮助对话框。</summary>
    private void ShowAbout()
    {
        var about = new AboutDialog();
        about.ShowDialog(this);
    }

    /// <summary>设置按钮 → 模态设置窗口。</summary>
    private void SettingsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        OpenSettings();
    }

    /// <summary>Header 小说按钮 → 打开项目选择器（同 Ctrl+O）。</summary>
    private void NovelButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ViewModels.MainWindowViewModel vm)
            vm.ShowNovelPicker();
    }

    /// <summary>Header 会话按钮 → 打开会话管理器（同 Ctrl+E）。</summary>
    private void SessionButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ViewModels.MainWindowViewModel vm)
            vm.ShowSessionPicker();
    }

    /// <summary>☁️ 云端按钮 → 已登录打开账号管理；未登录/失效打开登录窗。</summary>
    private void CloudButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ViewModels.MainWindowViewModel vm)
            vm.HandleCloudButtonClick();
    }

    /// <summary>吊销横幅「立即重新登录」→ 打开登录窗（非模态，不打断创作）。</summary>
    private void CloudReloginButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ViewModels.MainWindowViewModel vm)
            vm.ReloginFromInvalidBanner();
    }

    /// <summary>吊销横幅「×」→ 关闭横幅（可随时点击 ☁️ 重登）。</summary>
    private void CloudBannerDismiss_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ViewModels.MainWindowViewModel vm)
            vm.DismissCloudInvalidBanner();
    }

    /// <summary>Header 主题按钮：切换浅/深色（同 Ctrl+T）。</summary>
    private void ThemeButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ViewModels.MainWindowViewModel vm)
            vm.ToggleTheme();
    }

    /// <summary>状态栏左侧临时提示：点击一次立即关闭并还原诗词。</summary>
    private void StatusText_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is ViewModels.MainWindowViewModel vm)
            vm.DismissStatusHint();
    }

    /// <summary>状态栏模型区 → 快速切换模型（当前提供商模型列表）。</summary>
    private async void ModelButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ViewModels.MainWindowViewModel vm)
            await vm.ShowModelQuickSwitchAsync();
    }

    /// <summary>状态栏上下文区 → 会话状态（/state：消息数 / 上下文 / 模式）。</summary>
    private void StatusContext_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ViewModels.MainWindowViewModel vm)
            vm.ActiveConversationVm?.TryExecuteCommand("/state");
    }

    /// <summary>状态栏工具区 → 设置·工具 Tab（索引 4）。</summary>
    private void StatusTools_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ViewModels.MainWindowViewModel vm)
            vm.OpenSettings(initialTab: 4);
    }
}
