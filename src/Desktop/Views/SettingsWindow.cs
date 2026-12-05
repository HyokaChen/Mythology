using Avalonia.Controls;
using Avalonia.Input;
using Desktop.Controls;
using Desktop.Services;
using Desktop.ViewModels;
using ReactiveUI.Primitives;

namespace Desktop.Views;

/// <summary>设置模态窗口（Header ⚙ / ☁️ 打开）。对齐 DESIGN.md：Linen 底 · Adaline Tab。</summary>
public sealed class SettingsWindow : Window
{
    private readonly SettingsView _view;
    private bool _closeConfirmed;
    private bool _closePromptActive;

    public SettingsWindow(int initialTab = 0)
    {
        DialogTheme.ApplyWindowStyle(this, "Mythology — 设置", 600, 720);
        MinWidth = 480;
        MinHeight = 560;
        _view = new SettingsView { InitialTab = initialTab };
        Content = _view;
        KeyDown += (_, e) =>
        {
            if (ImeGuard.IsComposing(this))
                return;
            if (
                e.Key == Key.S
                && e.KeyModifiers.HasFlag(ShortcutFormatter.CommandModifiers)
                && DataContext is SettingsViewModel vm
            )
            {
                e.Handled = true;
                if (((System.Windows.Input.ICommand)vm.SaveCommand).CanExecute(null))
                    vm.SaveCommand.Execute().Subscribe();
                return;
            }
            if (e.Key != Key.Escape)
                return;
            Close();
            e.Handled = true;
        };
        Closing += OnClosing;
    }

    /// <summary>
    /// 设置有未保存修改时，关闭（Esc / 红绿灯）先确认放弃。
    /// 主题/减少动效即时生效，但其它字段要显式保存；确认框默认聚焦取消。
    /// </summary>
    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (
            e.CloseReason
            is WindowCloseReason.ApplicationShutdown
                or WindowCloseReason.OSShutdown
                or WindowCloseReason.OwnerWindowClosing
        )
            return;

        if (_closeConfirmed || !_view.IsDirty)
            return;

        e.Cancel = true;
        if (_closePromptActive)
            return;

        _closePromptActive = true;
        try
        {
            var dialog = new ConfirmDialog(
                "设置有未保存的修改，关闭后不会生效。",
                "未保存的修改",
                "放弃修改"
            );
            await dialog.ShowDialog(this);
            if (!dialog.Confirmed)
                return;
            _closeConfirmed = true;
            Close();
        }
        finally
        {
            _closePromptActive = false;
        }
    }
}
