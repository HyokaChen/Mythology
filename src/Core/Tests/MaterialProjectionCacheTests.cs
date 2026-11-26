using Core.Data;
using Core.Evolution;
using Xunit;

namespace Core.Tests;

/// <summary>
/// 素材投影缓存：同一 stamp 复用；appearance 写入必须改变投影戳并使缓存失效。
/// 使用 FileNovelStore 验证真实文件戳，而不是 mock 一个 never-changing value。
/// </summary>
[Collection("FileNovelStore")]
public sealed class MaterialProjectionCacheTests : IAsyncDisposable
{
    private readonly string _tempRoot;
    private readonly FileNovelStore _store;

    public MaterialProjectionCacheTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"material-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
        _store = new FileNovelStore(_tempRoot, Path.Combine(_tempRoot, ".mythology"));
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete(_tempRoot, true);
        }
        catch
        {
            // best-effort test cleanup
        }
        return default;
    }

    [Fact]
    public async Task GetAsync_SameStamp_ReturnsSameProjection()
    {
        var novel = new Novel { Id = "cache-novel", Title = "缓存测试" };
        await _store.SaveNovel(novel);
        await _store.SaveChapter(
            new Chapter
            {
                Id = "cache-ch1",
                NovelId = novel.Id,
                Title = "第一章",
                Order = 1,
            }
        );

        var first = await MaterialProjectionCache.GetAsync(_store, novel.Id);
        var second = await MaterialProjectionCache.GetAsync(_store, novel.Id);

        Assert.Same(first, second);
    }

    [Fact]
    public async Task GetAsync_AppearanceWrite_InvalidatesProjection()
    {
        var novel = new Novel { Id = "cache-invalidate", Title = "缓存失效测试" };
        await _store.SaveNovel(novel);
        await _store.SaveChapter(
            new Chapter
            {
                Id = "cache-ch2",
                NovelId = novel.Id,
                Title = "第二章",
                Order = 2,
            }
        );

        var before = await MaterialProjectionCache.GetAsync(_store, novel.Id);
        Assert.Empty(before.Timeline.AllAppearances);

        await _store.SaveChapterAppearances(
            novel.Id,
            "cache-ch2",
            [
                new AppearanceRecord
                {
                    Id = "cache-ap1",
                    NovelId = novel.Id,
                    EntityType = EntityType.Character,
                    EntityId = "cache-c1",
                    ChapterId = "cache-ch2",
                    Mode = AppearanceMode.Present,
                    Source = AuditSource.System,
                },
            ]
        );

        var after = await MaterialProjectionCache.GetAsync(_store, novel.Id);
        Assert.NotSame(before, after);
        Assert.Single(after.Timeline.AllAppearances);
    }
}
