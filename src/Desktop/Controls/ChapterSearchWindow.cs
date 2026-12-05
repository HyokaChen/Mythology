using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Core.Data;
using Core.Novels;

namespace Desktop.Controls;

/// <summary>
/// 全书检索结果窗口（Desktop）：跨章节列出命中（序号 + 标题 + 字段 + 处数 + 片段），
/// 双击/Enter 打开该章内容。定位场景是「我忘了这个设定在哪章提过」——离线、结果确定。
/// </summary>
public sealed class ChapterSearchWindow : Window
{
    private readonly INovelStore _store;
    private readonly string _novelId;
    private readonly ListBox _list = new();
    private readonly List<ChapterSearchHit> _hits;
    private readonly List<SearchRow> _rows;
    private readonly TextBox _search;
    private readonly TextBlock _hint;

    /// <summary>构造检索结果窗口（已在 UI 线程）。</summary>
    public ChapterSearchWindow(
        INovelStore store,
        string novelId,
        string query,
        IReadOnlyList<ChapterSearchHit> hits
    )
    {
        _store = store;
        _novelId = novelId;
        _hits = [.. hits];
        _rows = _hits.Select(h => new SearchRow(h)).ToList();

        DialogTheme.ApplyWindowStyle(this, $"「{query}」· {hits.Count} 章命中", 720, 520);

        _search = new TextBox
        {
            Name = "SearchBox",
            Classes = { "Adaline" },
            PlaceholderText = "筛选命中：标题 / 字段 / 片段…（Ctrl/⌘F）",
            Margin = new Thickness(14, 8, 14, 0),
        };
        AutomationProperties.SetName(_search, "筛选章节检索结果");
        _search.TextChanged += (_, _) => ApplyFilter(_search.Text ?? "");
        _search.KeyDown += Search_OnKeyDown;

        _hint = new TextBlock
        {
            Margin = new Thickness(14, 6, 14, 6),
            FontSize = 11,
            Opacity = 0.7,
        };

        _list.DoubleTapped += (_, _) => OpenSelected();
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                OpenSelected();
                e.Handled = true;
            }
        };
        // 行容器与逐项入场：与 XAML 侧的列表同一套（Adaline 扁平行 + Sage Mist 状态雾 + 错峰淡入）
        _list.ItemContainerTheme = (ControlTheme)
            Application.Current!.Resources["AdalineRowContainer"]!;
        Desktop.Styles.Motion.SetStagger(_list, true);

        KeyDown += (_, e) =>
        {
            if (ImeGuard.IsComposing(this))
                return;
            if (
                e.Key == Key.F
                && e.KeyModifiers.HasFlag(Desktop.Services.ShortcutFormatter.CommandModifiers)
            )
            {
                _search.Focus();
                _search.SelectAll();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape)
            {
                if (!string.IsNullOrEmpty(_search.Text))
                {
                    _search.Text = "";
                    _search.Focus();
                }
                else
                    Close();
                e.Handled = true;
            }
        };
        Opened += (_, _) => _search.Focus();

        // 窗口入场由 App 级 WindowOpened 处理器统一负责（淡入 + 上浮），此处无需重复挂。
        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(_search);
        header.Children.Add(_hint);
        DockPanel.SetDock(header, Dock.Top);

        var panel = new DockPanel { LastChildFill = true };
        panel.Children.Add(header);
        panel.Children.Add(_list);
        Content = panel;

        ApplyFilter("");
    }

    private void Search_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (ImeGuard.IsComposing(_search))
            return;
        switch (e.Key)
        {
            case Key.Enter:
                OpenSelected();
                e.Handled = true;
                break;
            case Key.Down:
                MoveSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                MoveSelection(-1);
                e.Handled = true;
                break;
            case Key.Escape when !string.IsNullOrEmpty(_search.Text):
                _search.Text = "";
                e.Handled = true;
                break;
        }
    }

    private void MoveSelection(int delta)
    {
        if (_list.ItemCount == 0)
            return;
        var index = Math.Clamp(_list.SelectedIndex + delta, 0, _list.ItemCount - 1);
        _list.SelectedIndex = index;
        _list.ScrollIntoView(index);
    }

    /// <summary>标题 / 字段 / 片段过滤；保留当前命中章节，空查询恢复完整结果。</summary>
    private void ApplyFilter(string query)
    {
        var q = query.Trim();
        var selectedChapterId = (_list.SelectedItem as SearchRow)?.Hit.Chapter.Id;
        var filtered =
            q.Length == 0
                ? _rows
                : _rows
                    .Where(row =>
                        row.Hit.Chapter.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || NovelTextSearch
                            .FieldLabel(row.Hit.Field)
                            .Contains(q, StringComparison.OrdinalIgnoreCase)
                        || row.Hit.Snippet.Contains(q, StringComparison.OrdinalIgnoreCase)
                    )
                    .ToList();

        _list.ItemsSource = filtered;
        var index = filtered.FindIndex(row => row.Hit.Chapter.Id == selectedChapterId);
        if (index < 0 && filtered.Count > 0)
            index = 0;
        _list.SelectedIndex = index;
        if (index >= 0)
            _list.ScrollIntoView(index);

        _hint.Text =
            q.Length == 0
                ? $"双击（或 Enter）打开该章内容 · 共 {_hits.Count} 章命中，按命中处数排序"
            : filtered.Count == 0 ? $"没有命中包含「{q}」的结果 · 清空筛选或换个关键词"
            : $"筛选 {filtered.Count}/{_hits.Count} 章 · 双击（或 Enter）打开";
    }

    /// <summary>打开当前选中章节的阅读器。</summary>
    private void OpenSelected()
    {
        if (_list.SelectedItem is not SearchRow row)
            return;
        var reader = new ChapterReaderWindow(_store, _novelId, row.Hit.Chapter.Id);
        reader.Show(this);
    }

    /// <summary>列表行（模板用；避免在 Selector 上写 XAML）。</summary>
    private sealed record SearchRow(ChapterSearchHit Hit)
    {
        public override string ToString()
        {
            var h = Hit;
            return $"第{h.Chapter.Order}章 {h.Chapter.Title}  ·  {NovelTextSearch.FieldLabel(h.Field)} {h.MatchCount} 处\n{h.Snippet}";
        }
    }
}
