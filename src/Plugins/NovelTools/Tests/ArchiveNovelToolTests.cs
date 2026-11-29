using Core.Data;
using Core.Shared;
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
