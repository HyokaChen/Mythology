using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Core.Data;
using Desktop.Controls;
using Desktop.Services;
using Microsoft.Extensions.Logging;

namespace Desktop.Controls;

/// <summary>
/// 会话管理器窗口（对齐 TUI SessionPickerDialog）：
/// 列出当前小说的 JSONL 会话，支持打开 / 删除。
/// 布局对齐 DESIGN.md（Adaline）：Linen 底 · Card 列表 · 字段标签 · Primary/Ghost 按钮。
/// </summary>
public partial class SessionManagerWindow : Window
{
    private readonly Func<Task<List<AgentSession>>> _loader;
    private readonly Action<AgentSession> _onOpen;
    private readonly Func<AgentSession, Task> _onDelete;
    private readonly Action? _onNewSession;
    private readonly string? _currentSessionId;
    private List<AgentSession> _items = [];
    private List<SessionRow> _rows = [];

    /// <summary>防「按钮激活 + 窗口 KeyDown」双通道重复触发（触发后窗口即将关闭）。</summary>
    private bool _opened;

    /// <summary>
    /// 创建会话管理器。
    /// </summary>
    /// <param name="onNewSession">列表首行「新建对话」：关闭本窗后立刻开一段新对话。</param>
    /// <param name="currentSessionId">当前会话：列表标「当前」并预选（回车即切回）。</param>
    public SessionManagerWindow(
        Func<Task<List<AgentSession>>> loader,
        Action<AgentSession> onOpen,
        Func<AgentSession, Task> onDelete,
        string? currentSessionId = null,
        Action? onNewSession = null
    )
    {
        _loader = loader;
        _onOpen = onOpen;
        _onDelete = onDelete;
        _onNewSession = onNewSession;
        _currentSessionId = currentSessionId;

        InitializeComponent();

        SessionList.SelectionChanged += (_, _) => UpdateButtons();
        SessionList.DoubleTapped += (_, _) => OpenSelected();
        SessionList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete)
            {
                e.Handled = true;
                _ = DeleteSelectedAsync();
            }
        };
        OpenButton.Click += (_, _) => OpenSelected();
        DeleteButton.Click += async (_, _) => await DeleteSelectedAsync();
        NewSessionButton.Click += (_, _) => StartNewSession();

        KeyDown += (_, e) =>
        {
            if (ImeGuard.IsComposing(this))
                return;
            if (e.Key == Key.F && e.KeyModifiers.HasFlag(ShortcutFormatter.CommandModifiers))
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape)
            {
                if (!string.IsNullOrEmpty(SearchBox.Text))
                {
                    SearchBox.Text = "";
                    SearchBox.Focus();
                }
                else
                    Close();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                OpenSelected();
                e.Handled = true;
            }
        };
        // 打开时焦点必须落在搜索框：回车走「打开当前会话」，绝不能激活列表上方的
        // 「新建对话」按钮。AttachedToVisualTree 覆盖真实 macOS 窗口的激活前态，
        // Opened 的 Input 队列兜底处理挂载后仍有布局/激活抢占焦点的情况。
        SearchBox.AttachedToVisualTree += (_, _) => FocusSearch();
        Opened += (_, _) => Dispatcher.UIThread.Post(FocusSearch, DispatcherPriority.Input);

        _ = LoadAsync();
    }

    private void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void SearchBox_OnTextChanged(object? sender, TextChangedEventArgs e) =>
        ApplyFilter(SearchBox.Text ?? "");

    private void SearchBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (ImeGuard.IsComposing(SearchBox))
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
            case Key.Escape when !string.IsNullOrEmpty(SearchBox.Text):
                SearchBox.Text = "";
                e.Handled = true;
                break;
        }
    }

    private void MoveSelection(int delta)
    {
        if (SessionList.ItemCount == 0)
            return;
        var index = Math.Clamp(SessionList.SelectedIndex + delta, 0, SessionList.ItemCount - 1);
        SessionList.SelectedIndex = index;
        SessionList.ScrollIntoView(index);
    }

    /// <summary>标题 / 更新时间过滤；保留当前选中行，空查询回到全部会话。</summary>
    private void ApplyFilter(string query)
    {
        var q = query.Trim();
        var selectedId = (SessionList.SelectedItem as SessionRow)?.Id;
        var filtered =
            q.Length == 0
                ? _rows
                : _rows
                    .Where(row =>
                        row.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || row.Meta.Contains(q, StringComparison.OrdinalIgnoreCase)
                    )
                    .ToList();

        SessionList.ItemsSource = filtered;
        SessionList.IsVisible = filtered.Count > 0;
        CountNote.Text =
            q.Length == 0 ? $"共 {_rows.Count} 条" : $"共 {_rows.Count} 条 · 命中 {filtered.Count}";

        if (_rows.Count == 0)
        {
            EmptyNote.IsVisible = true;
            EmptyTitle.Text = "还没有会话记录";
            EmptyBody.Text = "点上面的「新建对话」就能开始写；主界面里的对话也会出现在这里。";
            OpenButton.IsEnabled = false;
            DeleteButton.IsEnabled = false;
            return;
        }

        if (filtered.Count == 0)
        {
            EmptyNote.IsVisible = true;
            EmptyTitle.Text = "没有匹配的会话";
            EmptyBody.Text = $"没有标题或时间包含「{q}」。清空搜索或换个关键词。";
            OpenButton.IsEnabled = false;
            DeleteButton.IsEnabled = false;
            return;
        }

        EmptyNote.IsVisible = false;
        var index = filtered.FindIndex(row => row.Id == selectedId);
        if (index < 0)
            index = filtered.FindIndex(row => row.IsCurrent);
        if (index < 0)
            index = 0;
        SessionList.SelectedIndex = index;
        SessionList.ScrollIntoView(index);
    }

    /// <summary>「新建对话」：先关闭本窗，再切到新对话（防模态层叠加，与其他窗口同一时序）。</summary>
    private void StartNewSession()
    {
        if (_opened || _onNewSession is not { } onNew)
            return;
        _opened = true;
        Close();
        onNew();
    }

    private void UpdateButtons()
    {
        var hasSelection = SelectedSession is not null;
        OpenButton.IsEnabled = hasSelection;
        DeleteButton.IsEnabled = hasSelection;
    }

    /// <summary>行（SessionRow）→ 数据（AgentSession）映射：行模板只暴露显示字段。</summary>
    private AgentSession? SelectedSession =>
        SessionList.SelectedItem is SessionRow row
            ? _items.FirstOrDefault(s => s.Id == row.Id)
            : null;

    private async Task LoadAsync()
    {
        try
        {
            _items = await _loader();
            // 行模板用 SessionRow：标题兜底 + 本地时间（Id 仅作选择映射，不直显）
            _rows =
            [
                .. _items.Select(s => new SessionRow(
                    s.Id,
                    string.IsNullOrWhiteSpace(s.Title) ? "未命名会话" : s.Title,
                    $"更新 {s.UpdatedAt.ToLocalTime():MM-dd HH:mm}",
                    s.Id == _currentSessionId
                )),
            ];
            ListCard.IsVisible = true;
            ApplyFilter(SearchBox.Text ?? "");
        }
        catch (Exception ex)
        {
            var log = (ILogger<SessionManagerWindow>?)
                Program.Services?.GetService(typeof(ILogger<SessionManagerWindow>));
            log?.LogWarning(ex, "加载会话列表失败");
            _items = [];
            _rows = [];
            ListCard.IsVisible = true;
            ApplyFilter(SearchBox.Text ?? "");
        }
    }

    private void OpenSelected()
    {
        if (_opened || SelectedSession is not { } item)
            return;
        _opened = true;
        _onOpen(item);
        Close();
    }

    private async Task DeleteSelectedAsync()
    {
        if (SelectedSession is not { } item)
            return;
        var confirm = new ConfirmDeleteWindow("会话", item.Title ?? "未命名", async () =>
            await _onDelete(item)
        );
        await confirm.ShowDialog(this);
        await LoadAsync();
    }
}

// 顶级 internal record：XAML x:DataType 无法引用嵌套私有类型
internal sealed record SessionRow(string Id, string Title, string Meta, bool IsCurrent);
