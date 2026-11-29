using Core.Data;
using Core.Shared;
using Core.Tools;
using Plugins.NovelTools.Tools;
using Xunit;

namespace NovelTools.Tests;

/// <summary>完结归档：最终快照 + 清单；归档快照不被 prune 清理。</summary>
public sealed class ArchiveNovelToolTests : IAsyncDisposable
{
    private readonly string _root;
    private readonly FileNovelStore _store;

    public ArchiveNovelToolTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"archive-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _store = new FileNovelStore(_root, Path.Combine(_root, ".mythology"));
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch
        {
            // best effort
        }
        return default;
    }

    [Fact]
    public async Task Export_WritesAuthorReadableMarkdownFromArchive()
    {
        const string novelId = "nov-archive-export";
        await _store.SaveNovel(
            new Novel
            {
                Id = novelId,
                Title = "导出归档",
                Premise = "一句话",
                CompletionStatus = "completed",
            }
        );
        await _store.SaveChapter(
            new Chapter
            {
                Id = "c1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
                Content = "归档正文",
                Summary = "细纲",
                Retention = "章末钩子",
            }
        );
        var tool = new ArchiveNovelTool(_store);
        var created = await tool.ExecuteAsync(
            "create",
            new ArchiveNovelParams { Action = "create", NovelId = novelId },
            CancellationToken.None
        );
        // 归档后当前稿继续变化；报告必须只读归档快照。
        var current = await _store.GetNovel(novelId);
        current!.Chapters[0].Content = "当前正文";
        await _store.SaveNovel(current);
        await _store.SaveChapter(current.Chapters[0]);

        var result = await tool.ExecuteAsync(
            "export",
            new ArchiveNovelParams { Action = "export", NovelId = novelId },
            CancellationToken.None
        );

        Assert.False(result.IsError);
        Assert.Equal("archive/report.md", result.TypedDetails!.ReportPath);
        var markdown = await _store.GetNovelArchiveReportAsync(novelId);
        Assert.NotNull(markdown);
        Assert.Contains("# 导出归档 归档报告", markdown);
        Assert.Contains($"归档快照: {created.TypedDetails!.SnapshotId}", markdown);
        Assert.Contains("| 1 | 第一章 |", markdown);
        Assert.Contains("章末钩子", markdown);
        Assert.Contains("不会自动发布", markdown);
        Assert.DoesNotContain("当前正文", markdown);
        Assert.Equal("当前正文", (await _store.GetNovel(novelId))!.Chapters[0].Content);
    }

    [Fact]
    public async Task ExportNovel_WithArchiveSnapshotId_UsesSnapshotContent()
    {
        const string novelId = "nov-archive-export-snapshot";
        await _store.SaveNovel(
            new Novel
            {
                Id = novelId,
                Title = "快照导出",
                CompletionStatus = "completed",
            }
        );
        await _store.SaveChapter(
            new Chapter
            {
                Id = "c1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
                Content = "归档正文",
            }
        );
        var archive = new ArchiveNovelTool(_store);
        var created = await archive.ExecuteAsync(
            "create",
            new ArchiveNovelParams { Action = "create", NovelId = novelId },
            CancellationToken.None
        );
        var current = await _store.GetNovel(novelId);
        current!.Chapters[0].Content = "当前正文";
        await _store.SaveNovel(current);
        await _store.SaveChapter(current.Chapters[0]);

        var exporter = new ExportNovelTool(_store);
        var exported = await exporter.ExecuteAsync(
            "export-snapshot",
            new ExportNovelParams
            {
                NovelId = novelId,
                SnapshotId = created.TypedDetails!.SnapshotId,
                Format = "markdown",
                IncludeAppendix = false,
            },
            CancellationToken.None
        );

        Assert.False(exported.IsError);
        var text = ToolDispatcher.ExtractText(exported.Content);
        Assert.Contains("归档正文", text);
        Assert.DoesNotContain("当前正文", text);
        Assert.Equal(created.TypedDetails.SnapshotId, exported.TypedDetails!.SnapshotId);
        Assert.Equal("当前正文", (await _store.GetNovel(novelId))!.Chapters[0].Content);
    }

    [Fact]
    public async Task Audit_DetectsManifestSnapshotMismatch_WithoutRepairing()
    {
        const string novelId = "nov-archive-audit";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "审计归档" });
        await _store.SaveChapter(
            new Chapter
            {
                Id = "c1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
                Content = "正文",
            }
        );
        var tool = new ArchiveNovelTool(_store);
        await tool.ExecuteAsync(
            "create",
            new ArchiveNovelParams { Action = "create", NovelId = novelId },
            CancellationToken.None
        );
        var manifest = (await _store.GetNovelArchiveManifestAsync(novelId))!;
        await _store.SaveNovelArchiveManifestAsync(
            novelId,
            manifest with
            {
                ChapterCount = manifest.ChapterCount + 1,
                TotalWords = manifest.TotalWords + 1,
            }
        );

        var audit = await tool.ExecuteAsync(
            "audit",
            new ArchiveNovelParams { Action = "audit", NovelId = novelId },
            CancellationToken.None
        );

        Assert.False(audit.IsError);
        Assert.False(audit.TypedDetails!.Consistent);
        Assert.Equal(2, audit.TypedDetails.IssueCount);
        Assert.Contains("归档一致性", ToolDispatcher.ExtractText(audit.Content));
        Assert.Contains("章节数", ToolDispatcher.ExtractText(audit.Content));

        var report = await tool.ExecuteAsync(
            "report",
            new ArchiveNovelParams { Action = "report", NovelId = novelId },
            CancellationToken.None
        );
        Assert.False(report.TypedDetails!.Consistent);
        Assert.Equal(2, report.TypedDetails.IssueCount);
        Assert.Equal(
            manifest.ChapterCount + 1,
            (await _store.GetNovelArchiveManifestAsync(novelId))!.ChapterCount
        );
    }

    [Fact]
    public async Task Export_HistoricalArchiveSnapshot_WritesSeparateReport()
    {
        const string novelId = "nov-archive-export-history";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "历史报告" });
        await _store.SaveChapter(
            new Chapter
            {
                Id = "c1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
                Content = "第一版",
            }
        );
        var tool = new ArchiveNovelTool(_store);
        var first = await tool.ExecuteAsync(
            "create",
            new ArchiveNovelParams { Action = "create", NovelId = novelId },
            CancellationToken.None
        );
        var chapter = (await _store.GetChapter(novelId, "c1"))!;
        chapter.Title = "第二版标题";
        chapter.Content = "第二版内容";
        await _store.SaveChapter(chapter);
        await tool.ExecuteAsync(
            "create",
            new ArchiveNovelParams { Action = "create", NovelId = novelId },
            CancellationToken.None
        );

        var current = await tool.ExecuteAsync(
            "export",
            new ArchiveNovelParams { Action = "export", NovelId = novelId },
            CancellationToken.None
        );
        Assert.Equal("archive/report.md", current.TypedDetails!.ReportPath);

        var historical = await tool.ExecuteAsync(
            "export",
            new ArchiveNovelParams
            {
                Action = "export",
                NovelId = novelId,
                SnapshotId = first.TypedDetails!.SnapshotId,
            },
            CancellationToken.None
        );

        Assert.False(historical.IsError);
        Assert.True(historical.TypedDetails!.Historical);
        var reportPath = historical.TypedDetails.ReportPath;
        Assert.StartsWith("archive/report-", reportPath);
        var reportFile = Assert.Single(
            Directory.GetFiles(_root, Path.GetFileName(reportPath), SearchOption.AllDirectories)
        );
        var markdown = await File.ReadAllTextAsync(reportFile);
        Assert.Contains("第一章", markdown);
        Assert.DoesNotContain("第二版标题", markdown);
        var currentMarkdown = await _store.GetNovelArchiveReportAsync(novelId);
        Assert.Contains("第二版标题", currentMarkdown);
    }

    [Fact]
    public async Task History_ListsArchives_AndPruneKeepsAllArchiveSnapshots()
    {
        const string novelId = "nov-archive-history";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "归档历史" });
        await _store.SaveChapter(
            new Chapter
            {
                Id = "c1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
                Content = "正文",
            }
        );
        var archive = new ArchiveNovelTool(_store);
        var first = await archive.ExecuteAsync(
            "create",
            new ArchiveNovelParams { Action = "create", NovelId = novelId },
            CancellationToken.None
        );
        var second = await archive.ExecuteAsync(
            "create",
            new ArchiveNovelParams { Action = "create", NovelId = novelId },
            CancellationToken.None
        );
        var snapshots = new SaveSnapshotTool(_store);
        await snapshots.ExecuteAsync(
            "save",
            new SaveSnapshotParams
            {
                Action = "save",
                NovelId = novelId,
                Label = "newest",
            },
            CancellationToken.None
        );

        var history = await archive.ExecuteAsync(
            "history",
            new ArchiveNovelParams { Action = "history", NovelId = novelId },
            CancellationToken.None
        );

        Assert.False(history.IsError);
        Assert.Equal(2, history.TypedDetails!.SnapshotCount);
        var historyText = ToolDispatcher.ExtractText(history.Content);
        Assert.Contains(first.TypedDetails!.SnapshotId, historyText);
        Assert.Contains(second.TypedDetails!.SnapshotId, historyText);
        Assert.Contains("当前清单", historyText);
        Assert.Contains("历史", historyText);

        var prune = await snapshots.ExecuteAsync(
            "prune",
            new SaveSnapshotParams
            {
                Action = "prune",
                NovelId = novelId,
                Keep = 1,
            },
            CancellationToken.None
        );

        Assert.False(prune.IsError);
        var remaining = await _store.GetNovelSnapshotsAsync(novelId);
        Assert.Contains(remaining, item => item.Id == first.TypedDetails.SnapshotId);
        Assert.Contains(remaining, item => item.Id == second.TypedDetails.SnapshotId);
        Assert.Equal(3, remaining.Count);
    }

    [Fact]
    public async Task Verify_DetectsPostArchiveChangesWithoutRestoring()
    {
        const string novelId = "nov-archive-verify";
        await _store.SaveNovel(
            new Novel
            {
                Id = novelId,
                Title = "归档校验",
                Premise = "旧一句话",
                CompletionStatus = "completed",
            }
        );
        var tool = new ArchiveNovelTool(_store);
        await tool.ExecuteAsync(
            "create",
            new ArchiveNovelParams { Action = "create", NovelId = novelId },
            CancellationToken.None
        );

        var same = await tool.ExecuteAsync(
            "verify",
            new ArchiveNovelParams { Action = "verify", NovelId = novelId },
            CancellationToken.None
        );
        Assert.False(same.TypedDetails!.Changed);

        var novel = (await _store.GetNovel(novelId))!;
        novel.Premise = "新一句话";
        await _store.SaveNovel(novel);
        var changed = await tool.ExecuteAsync(
            "verify",
            new ArchiveNovelParams { Action = "verify", NovelId = novelId },
            CancellationToken.None
        );

        Assert.True(changed.TypedDetails!.Changed);
        Assert.Contains("旧一句话", Assert.Single(changed.Content.OfType<TextContent>()).Text);
        Assert.Equal("新一句话", (await _store.GetNovel(novelId))!.Premise);
    }

    [Fact]
    public async Task Create_ArchivesSnapshotAndManifest_AndPruneProtectsIt()
    {
        const string novelId = "nov-archive";
        await _store.SaveNovel(
            new Novel
            {
                Id = novelId,
                Title = "归档书",
                CompletionStatus = "completed",
            }
        );
        await _store.SaveChapter(
            new Chapter
            {
                Id = "c1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
                Content = "正文内容",
            }
        );
        var tool = new ArchiveNovelTool(_store);
        var created = await tool.ExecuteAsync(
            "create",
            new ArchiveNovelParams { Action = "create", NovelId = novelId },
            CancellationToken.None
        );

        Assert.False(created.IsError);
        var manifest = await _store.GetNovelArchiveManifestAsync(novelId);
        Assert.NotNull(manifest);
        Assert.Equal("completed", manifest!.CompletionStatus);
        Assert.Contains(await _store.GetNovelSnapshotsAsync(novelId), snapshot =>
            snapshot.Id == manifest.SnapshotId
        );

        var save = new SaveSnapshotTool(_store);
        await save.ExecuteAsync(
            "save",
            new SaveSnapshotParams
            {
                Action = "save",
                NovelId = novelId,
                Label = "extra-1",
            },
            CancellationToken.None
        );
        await save.ExecuteAsync(
            "save",
            new SaveSnapshotParams
            {
                Action = "save",
                NovelId = novelId,
                Label = "extra-2",
            },
            CancellationToken.None
        );
        var prune = await save.ExecuteAsync(
            "prune",
            new SaveSnapshotParams
            {
                Action = "prune",
                NovelId = novelId,
                Keep = 1,
            },
            CancellationToken.None
        );

        Assert.False(prune.IsError);
        Assert.Contains(await _store.GetNovelSnapshotsAsync(novelId), snapshot =>
            snapshot.Id == manifest.SnapshotId
        );
    }
}
