using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Desktop.Controls;

/// <summary>命令面板项（标题 + 快捷键 + 描述 + 执行动作）。</summary>
public sealed record PaletteCommand
{
    public required string Title { get; init; }

    /// <summary>快捷键提示（如 "Ctrl+N"），null 不显示。</summary>
    public string? Shortcut { get; init; }

    /// <summary>一句话描述，null 不显示。</summary>
    public string? Description { get; init; }

    /// <summary>执行动作（面板关闭后调用）。</summary>
    public required Action Execute { get; init; }
}

/// <summary>
/// 命令面板窗口（Ctrl+K）：搜索过滤 + 键盘游标 + Enter / 单击执行。
/// 命令以表格呈现（命令 / 说明 / 快捷键），不是可选列表：没有二次点击语义。
/// 执行前先关闭——防止 /tree 等命令再开窗时叠加模态层。
/// </summary>
public partial class CommandPaletteWindow : Window
{
    private readonly IReadOnlyList<PaletteCommand> _commands;
    private readonly IReadOnlyList<string> _recentTitles;
    private readonly Action<string>? _onExecuted;
    private IReadOnlyList<PaletteCommand> _filtered = [];
    private int _selectedIndex;
    private const int PageSize = 10;

    /// <summary>构造：传入全部命令；recentTitles 让最近执行项在空查询时置顶。</summary>
    public CommandPaletteWindow(
        IReadOnlyList<PaletteCommand> commands,
        IReadOnlyList<string>? recentTitles = null,
        Action<string>? onExecuted = null
    )
    {
        _commands = commands;
        _recentTitles = recentTitles ?? [];
        _onExecuted = onExecuted;

        InitializeComponent();
        DialogTheme.ApplyWindowStyle(this, "命令面板", 640, 480);
        // ApplyWindowStyle 把最小尺寸压到 460×340；三列表格要保住 520×400。
        MinWidth = 520;
        MinHeight = 400;

        // 打开即聚焦搜索框
        SearchInput.AttachedToVisualTree += (_, _) => SearchInput.Focus();
        CommandTable.Loaded += (_, _) => UpdateCurrentRow();
        RefreshFilter("");

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        KeyDown += OnKeyDown;
    }

    /// <summary>当前键盘游标指向的命令；列表为空时为 null。</summary>
    private PaletteCommand? SelectedCommand =>
        (uint)_selectedIndex < (uint)_filtered.Count ? _filtered[_selectedIndex] : null;

    /// <summary>搜索过滤：标题/描述/快捷键；标题子串与子序列优先，最近执行项加权。</summary>
    private void RefreshFilter(string query)
    {
        var q = query.Trim();
        if (q.Length == 0)
        {
            _filtered = [.. _commands.OrderBy(cmd => RecentRank(cmd.Title))];
        }
        else
        {
            _filtered =
            [
                .. _commands
                    .Select(cmd => (Command: cmd, Score: MatchScore(cmd, q)))
                    .Where(item => item.Score > 0)
                    .OrderByDescending(item => item.Score)
                    .ThenBy(item => RecentRank(item.Command.Title))
                    .Select(item => item.Command),
            ];
        }

        _selectedIndex = 0;
        CommandTable.ItemsSource = _filtered;
        EmptyNote.IsVisible = _filtered.Count == 0;

        // ItemsSource 刚替换时容器尚未生成；下一轮布局后再落一次游标。
        UpdateCurrentRow();
        Dispatcher.UIThread.Post(UpdateCurrentRow, DispatcherPriority.Loaded);
    }

    private int RecentIndex(string title)
    {
        for (var i = 0; i < _recentTitles.Count; i++)
            if (string.Equals(_recentTitles[i], title, StringComparison.Ordinal))
                return i;
        return -1;
    }

    private int RecentRank(string title)
    {
        var index = RecentIndex(title);
        return index < 0 ? int.MaxValue : index;
    }

    private int MatchScore(PaletteCommand command, string query)
    {
        var title = command.Title;
        var score = 0;
        if (title.Equals(query, StringComparison.OrdinalIgnoreCase))
            score = 10_000;
        else if (title.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            score = 8_000;
        else
        {
            var index = title.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (index >= 0)
                score = 6_000 - Math.Min(index, 100) * 5;
            else
            {
                var gaps = SubsequenceGaps(title, query);
                if (gaps >= 0)
                    score = 4_000 - Math.Min(gaps, 200) * 4;
            }
        }

        if (
            score == 0
            && command.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) == true
        )
            score = 2_000;
        if (
            score == 0
            && command.Shortcut?.Contains(query, StringComparison.OrdinalIgnoreCase) == true
        )
            score = 1_000;
        if (score > 0 && RecentIndex(title) >= 0)
            score += 500;
        return score;
    }

    /// <summary>子序列匹配返回空隙数（越小越连续）；不匹配返回 -1。</summary>
    private static int SubsequenceGaps(string text, string query)
    {
        var gaps = 0;
        var position = 0;
        foreach (var wanted in query)
        {
            var found = -1;
            for (var i = position; i < text.Length; i++)
            {
                if (char.ToUpperInvariant(text[i]) != char.ToUpperInvariant(wanted))
                    continue;
                found = i;
                break;
            }
            if (found < 0)
                return -1;
            gaps += found - position;
            position = found + 1;
        }
        return gaps;
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        // 搜索框会消费 PageUp/PageDown 的文本导航；命令面板里它们必须先移动命令游标。
        if (e.Key is Key.PageDown or Key.PageUp)
            HandleNavigation(e);
    }

    private void SearchInput_OnTextChanged(object? sender, TextChangedEventArgs e) =>
        RefreshFilter(SearchInput.Text ?? "");

    private void SearchInput_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (ImeGuard.IsComposing(this))
            return;

        HandleNavigation(e);
        if (e.Handled)
            return;
        if (e.Key == Key.Enter)
        {
            ExecuteSelected();
            e.Handled = true;
        }
    }

    private void CommandRow_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PaletteCommand command })
            Execute(command);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (ImeGuard.IsComposing(this))
            return;

        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key is Key.Down or Key.Up or Key.PageDown or Key.PageUp)
            HandleNavigation(e);
        else if (e.Key == Key.Enter)
        {
            ExecuteSelected();
            e.Handled = true;
        }
    }

    /// <summary>↑↓ / PageUp / PageDown 移动键盘游标并滚动到可见。</summary>
    private void HandleNavigation(KeyEventArgs e)
    {
        if (_filtered.Count == 0)
            return;
        switch (e.Key)
        {
            case Key.Down:
                _selectedIndex = Math.Min(_selectedIndex + 1, _filtered.Count - 1);
                UpdateCurrentRow();
                e.Handled = true;
                break;
            case Key.Up:
                _selectedIndex = Math.Max(_selectedIndex - 1, 0);
                UpdateCurrentRow();
                e.Handled = true;
                break;
            case Key.PageDown:
                _selectedIndex = Math.Min(_selectedIndex + PageSize, _filtered.Count - 1);
                UpdateCurrentRow();
                e.Handled = true;
                break;
            case Key.PageUp:
                _selectedIndex = Math.Max(_selectedIndex - PageSize, 0);
                UpdateCurrentRow();
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// 把 <c>current</c> 类写到当前行容器上（行首游标 + 20% 雾），
    /// 并滚动到可见。ItemsControl 不是 ListBox，没有 SelectedIndex/ScrollIntoView。
    /// </summary>
    private void UpdateCurrentRow()
    {
        if (_filtered.Count == 0)
            return;

        if (CommandTable.ContainerFromIndex(_selectedIndex) is null)
        {
            // End / PageDown 目标可能尚未实例化；先让 VSP 滚到目标，布局后再落游标类。
            CommandTable.ScrollIntoView(_selectedIndex);
            Dispatcher.UIThread.Post(RefreshCurrentRowClasses, DispatcherPriority.Loaded);
            return;
        }

        RefreshCurrentRowClasses();
        CommandTable.ContainerFromIndex(_selectedIndex)?.BringIntoView();
    }

    private void RefreshCurrentRowClasses()
    {
        for (var i = 0; i < _filtered.Count; i++)
        {
            if (CommandTable.ContainerFromIndex(i) is ContentPresenter { Child: Button row })
                row.Classes.Set("current", i == _selectedIndex);
        }
    }

    /// <summary>执行选中命令：先取引用 → 关闭（解除模态）→ 执行（防再开窗叠加）。</summary>
    private void ExecuteSelected()
    {
        if (SelectedCommand is { } command)
            Execute(command);
    }

    private void Execute(PaletteCommand command)
    {
        _onExecuted?.Invoke(command.Title);
        Close();
        command.Execute();
    }
}
