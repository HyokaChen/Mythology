using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Desktop.Controls;

/// <summary>
/// 输入法组合串（拼音未上屏）判定：Enter/Esc 在组合期间属于候选词操作，
/// 不能触发提交、保存或关闭窗口。
///
/// 只看当前聚焦的输入控件及其 TextPresenter，不做整棵视觉树扫描——
/// 键盘事件是高频路径，旧实现每次按键遍历全部 TextPresenter。
/// </summary>
internal static class ImeGuard
{
    /// <summary>当前焦点是否在输入法组合态。</summary>
    public static bool IsComposing(InputElement? focused)
    {
        if (focused is null)
            return false;

        if (focused is TextPresenter presenter)
            return !string.IsNullOrEmpty(presenter.PreeditText);

        if (focused is TextBox textBox)
            return textBox
                .GetVisualDescendants()
                .OfType<TextPresenter>()
                .Any(p => !string.IsNullOrEmpty(p.PreeditText));

        return false;
    }

    /// <summary>TopLevel 焦点是否在输入法组合态。</summary>
    public static bool IsComposing(TopLevel? topLevel) =>
        IsComposing(topLevel?.FocusManager?.GetFocusedElement() as InputElement);

    /// <summary>控件所在 TopLevel 的焦点是否在输入法组合态。</summary>
    public static bool IsComposing(Visual owner) => IsComposing(TopLevel.GetTopLevel(owner));

    /// <summary>窗口焦点是否在输入法组合态。</summary>
    public static bool IsComposing(Window window) =>
        IsComposing(window.FocusManager?.GetFocusedElement() as InputElement);
}
