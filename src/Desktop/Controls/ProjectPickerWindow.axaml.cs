using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using ClientPlatform;
using Core.Data;
using Desktop.Services;
using Desktop.Styles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Desktop.Controls;

/// <summary>
/// 小说项目选择窗口（移植 TUI NovelProjectDialog）：
/// 项目列表（最近更新在前，汇总全部已登记项目目录）→ 选中打开；「新建项目」切到表单（题材两级级联）；
/// 「打开其他目录…」把电脑上的另一个小说目录加入清单。
/// 为什么需要：Desktop 的 cwd 不可控（打包后双击 = /），TUI 靠 cwd/novels 的约定在这里不成立，
/// 目录必须由用户指定并持久化在 ~/.mythology/workspaces.json（与 TUI 共用同一份清单）。
/// 布局对齐 DESIGN.md（Adaline）：Linen 底 · Card 列表 · 字段标签 · Primary/Ghost 按钮。
/// </summary>
public partial class ProjectPickerWindow : Window
{
    private readonly INovelStore _store;
    private readonly NovelWorkspace _workspace;
    private readonly Action<string> _onOpenNovel;
    private readonly bool _showLlmHint;
    private readonly string? _currentNovelId;
    private readonly GenreCatalogService? _genreCatalog;

    private List<NovelItem> _items = [];

    /// <summary>防「按钮激活 + 窗口 KeyDown」双通道重复打开（打开后窗口即将关闭）。</summary>
    private bool _opened;

    /// <summary>
    /// 创建项目选择/新建窗口。
    /// </summary>
    /// <param name="workspace">项目目录清单（读取 = 并集，写入 = ActiveRoot）。</param>
    /// <param name="showLlmHint">LLM 连接器未配置时，主面板顶部展示配置提醒（onboarding 衔接）。</param>
    /// <param name="currentNovelId">当前已打开的小说：列表标「当前」并预选（回车即切回）。</param>
    public ProjectPickerWindow(
        INovelStore store,
        Action<string> onOpenNovel,
        NovelWorkspace workspace,
        bool showLlmHint = false,
        string? currentNovelId = null
    )
    {
        _store = store;
        _workspace = workspace;
        _onOpenNovel = onOpenNovel;
        _showLlmHint = showLlmHint;
        _currentNovelId = currentNovelId;

        InitializeComponent();

        // 设置 LLM 提示横幅
        LlmHintBanner.IsVisible = showLlmHint;

        // 列表事件
        NovelList.SelectionChanged += (_, _) =>
        {
            OpenButton.IsEnabled = NovelList.SelectedItem is not null;
        };
        NovelList.DoubleTapped += (_, _) => OpenSelected();
        OpenButton.Click += (_, _) => OpenSelected();
        NewButton.Click += (_, _) => ShowForm();
        AddFolderButton.Click += async (_, _) => await AddFolderAsync();
        OpenEmptyFolderButton.Click += async (_, _) => await AddFolderAsync();

        // 表单事件
        BackButton.Click += (_, _) => BackToMain();
        CreateButton.Click += async (_, _) => await CreateNovelAsync();

        // 题材：先零等待显示内置目录，再后台换缓存/云端目录。
        _genreCatalog = Program.Services?.GetService<GenreCatalogService>();
        GenrePicker.SetCatalog(GenreCatalog.Local);
        _ = LoadGenreCatalogAsync();

        KeyDown += (_, e) =>
        {
            // Esc/Enter 在表单输入法组合期间属于候选词操作，不能切层或关窗。
            if (ImeGuard.IsComposing(this))
                return;

            if (e.Key == Key.F && e.KeyModifiers.HasFlag(ShortcutFormatter.CommandModifiers))
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
                return;
            }

            // Esc 分层：表单 → 清空搜索 → 列表关窗。Enter：仅列表层打开（表单层留给输入框）
            if (e.Key == Key.Escape)
            {
                if (FormPanel.IsVisible)
                    BackToMain();
                else if (!string.IsNullOrEmpty(SearchBox.Text))
                {
                    SearchBox.Text = "";
                    SearchBox.Focus();
                }
                else
                    Close();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && MainPanel.IsVisible)
            {
                OpenSelected();
                e.Handled = true;
            }
        };
        Opened += (_, _) => SearchBox.Focus();

        _ = LoadNovelsAsync();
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
        if (NovelList.ItemCount == 0)
            return;
        var index = Math.Clamp(NovelList.SelectedIndex + delta, 0, NovelList.ItemCount - 1);
        NovelList.SelectedIndex = index;
        NovelList.ScrollIntoView(index);
    }

    /// <summary>缓存优先加载，随后尽力刷新云端目录；失败保留当前目录，选择器仍可用。</summary>
    private async Task LoadGenreCatalogAsync()
    {
        if (_genreCatalog is null)
            return;

        try
        {
            GenrePicker.SetCatalog(await _genreCatalog.LoadAsync());
            GenrePicker.SetCatalog(await _genreCatalog.RefreshAsync());
        }
        catch
        {
            // 题材目录不是创建项目的硬前提：保留内置/缓存目录。
        }
    }

    private void ShowForm()
    {
        MainPanel.IsVisible = false;
        FormPanel.IsVisible = true;
        TitleBox.Focus();
        _ = Motion.PlayEnter(FormPanel, 4, Motion.Fast);
    }

    /// <summary>切回列表层（重载项目列表；表单字段保留）。</summary>
    private void BackToMain()
    {
        FormPanel.IsVisible = false;
        MainPanel.IsVisible = true;
        _ = Motion.PlayEnter(MainPanel, 4, Motion.Fast);
        _ = LoadNovelsAsync();
    }

    private void OpenSelected()
    {
        if (_opened || NovelList.SelectedItem is not NovelItem item)
            return;
        _opened = true;

        // 打开哪本目录里的书，写入目标就跟着切过去：新建章节、云端拉取都落在该书所在目录
        var root = _workspace.FindRootForNovel(item.Id);
        if (root is not null)
            _workspace.SetActive(root);

        Close();
        _onOpenNovel(item.Id);
    }

    /// <summary>
    /// 「打开本地文件夹…」：选任意目录 → 登记进清单并设为写入目录（新建/云端拉取落点），
    /// 然后自动加载该目录下的所有小说。重复选择同一目录也视为「打开」，切换写入目标并刷新。
    /// </summary>
    private async Task AddFolderAsync()
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(
                new FolderPickerOpenOptions
                {
                    Title = "选择小说项目目录（其下每个子文件夹是一本书）",
                    AllowMultiple = false,
                }
            );
            if (folders.Count == 0)
                return;

            var path = folders[0].Path.LocalPath;
            // 选中即打开：无论是否首次登记，都设为当前写入目录
            _workspace.Add(path);
            _workspace.SetActive(path);
            await LoadNovelsAsync();
        }
        catch (Exception ex)
        {
            Program
                .Services?.GetRequiredService<ILogger<ProjectPickerWindow>>()
                .LogWarning(ex, "打开小说目录失败");
        }
    }

    private async Task LoadNovelsAsync()
    {
        try
        {
            var novels = await _store.GetAllNovels();
            var items = novels
                .OrderByDescending(n => n.UpdatedAt)
                .Select(n => new NovelItem(
                    n.Id,
                    string.IsNullOrEmpty(n.Title) ? n.Id : n.Title,
                    string.IsNullOrEmpty(n.Genre) ? "其他" : n.Genre,
                    string.IsNullOrEmpty(n.GenreParent)
                        ? GenreDefinitions.FindParent(n.Genre)?.Name ?? ""
                        : n.GenreParent,
                    n.Chapters.Count,
                    n.UpdatedAt.ToString("MM-dd"),
                    // 书所在的项目目录（清单里可能不止一个）→ 卡片角标，避免同名书分不清
                    Shorten(_store is FileNovelStore fns ? fns.FindNovelDirectory(n.Id) : null),
                    IsCurrent: n.Id == _currentNovelId
                ))
                .ToList();

            _items = items;
            ApplyListState();
            ApplyFilter(SearchBox.Text ?? "");
        }
        catch
        {
            // 加载失败：列表为空，用户仍可新建
            _items = [];
            ApplyListState();
            ApplyFilter(SearchBox.Text ?? "");
        }
    }

    /// <summary>按书名 / 题材 / 目录过滤；保留当前选中项，空查询回到完整列表。</summary>
    private void ApplyFilter(string query)
    {
        var q = query.Trim();
        var selectedId = (NovelList.SelectedItem as NovelItem)?.Id;
        var filtered =
            q.Length == 0
                ? _items
                : _items
                    .Where(item =>
                        item.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || item.GenrePath.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || item.Directory?.Contains(q, StringComparison.OrdinalIgnoreCase) == true
                    )
                    .ToList();

        NovelList.ItemsSource = filtered;
        NovelList.IsVisible = filtered.Count > 0;
        CountNote.Text =
            q.Length == 0
                ? $"共 {_items.Count} 部"
                : $"共 {_items.Count} 部 · 命中 {filtered.Count}";

        if (_items.Count == 0)
        {
            EmptyNote.IsVisible = true;
            EmptyTitle.Text = "还没有小说";
            EmptyBody.Text =
                "点上面的「新建小说」开始；打开电脑上的小说文件夹，里面的书也会自动出现在这里。";
            OpenEmptyFolderButton.IsVisible = true;
            OpenButton.IsEnabled = false;
            return;
        }

        if (filtered.Count == 0)
        {
            EmptyNote.IsVisible = true;
            EmptyTitle.Text = "没有匹配的小说";
            EmptyBody.Text = $"没有书名、题材或目录包含「{q}」。清空搜索或换个关键词。";
            OpenEmptyFolderButton.IsVisible = false;
            OpenButton.IsEnabled = false;
            return;
        }

        EmptyNote.IsVisible = false;
        var index = filtered.FindIndex(item => item.Id == selectedId);
        if (index < 0)
            index = filtered.FindIndex(item => item.IsCurrent);
        if (index < 0)
            index = 0;
        NovelList.SelectedIndex = index;
        NovelList.ScrollIntoView(index);
    }

    /// <summary>卡片始终可见：空书房也保留首行「新建小说」入口。</summary>
    private void ApplyListState()
    {
        ListCard.IsVisible = true;
        ActiveDirNote.Text =
            $"新建与拉取落到：{Shorten(_workspace.ActiveRoot) ?? _workspace.ActiveRoot}";
    }

    /// <summary>目录显示名：家目录收成 ~，过长则只留末两级（列表里够辨认即可）。</summary>
    private static string? Shorten(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return null;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var text = path.StartsWith(home, StringComparison.Ordinal)
            ? "~" + path[home.Length..]
            : path;
        var segments = text.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length <= 2 ? text : string.Join('/', segments[^2..]);
    }

    private async Task CreateNovelAsync()
    {
        var title = TitleBox.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(title))
        {
            TitleBox.Focus();
            return;
        }

        var selection = GenrePicker.SelectedGenre ?? GenreCatalog.Local.DefaultSelection;

        var novel = new Novel
        {
            Title = title,
            Genre = selection?.Child ?? "",
            GenreParent = selection?.Parent ?? "",
            Author = AuthorBox.Text?.Trim() ?? "",
            TargetWords = int.TryParse(TargetWordsBox.Text?.Trim(), out var tw) && tw > 0 ? tw : 0,
            Description = DescBox.Text?.Trim() ?? "",
            Outline = OutlineBox.Text?.Trim() ?? "",
            WritingStyle = "",
        };

        try
        {
            using var _ = Core.Evolution.OntologyWriteContext.BeginUser();
            if (_store is FileNovelStore fns)
            {
                using (fns.BeginManualWrite())
                    await _store.SaveNovel(novel);
            }
            else
            {
                await _store.SaveNovel(novel);
            }
            Close();
            _onOpenNovel(novel.Id);
        }
        catch (Exception ex)
        {
            Program
                .Services?.GetRequiredService<ILogger<ProjectPickerWindow>>()
                .LogWarning(ex, "创建小说失败");
        }
    }
}

// 顶级 internal record：XAML x:DataType 无法引用嵌套私有类型
internal sealed record NovelItem(
    string Id,
    string Title,
    string Genre,
    string GenreParent,
    int Chapters,
    string Date,
    string? Directory,
    bool IsCurrent = false
)
{
    /// <summary>列表展示「二级 │ 一级」；旧数据只有二级时仅显示二级。</summary>
    public string GenrePath =>
        string.IsNullOrEmpty(GenreParent) ? Genre : $"{Genre} │ {GenreParent}";

    public override string ToString() => $"{Title}  ·  {GenrePath} {Chapters}章 · {Date}";
}
