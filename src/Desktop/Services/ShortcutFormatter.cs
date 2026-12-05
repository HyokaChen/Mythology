using Avalonia.Input;

namespace Desktop.Services;

/// <summary>
/// 平台命令键：macOS = ⌘(Meta)，Windows/Linux = Ctrl。
/// 快捷键派发与展示（命令面板 / 帮助 / tooltip）共用这一个真源，
/// 避免出现「代码只认 Control、界面写 Ctrl、macOS 用户按 ⌘ 没反应」的漂移。
/// </summary>
internal static class ShortcutFormatter
{
    /// <summary>平台命令修饰键（macOS Command，其余 Control）。</summary>
    public static KeyModifiers CommandModifiers =>
        OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <summary>按平台格式化单键快捷键（如 ⌘N / Ctrl+N）。</summary>
    public static string Format(Key key, KeyModifiers extra = KeyModifiers.None) =>
        new KeyGesture(key, CommandModifiers | extra).ToString("p", null);
}
