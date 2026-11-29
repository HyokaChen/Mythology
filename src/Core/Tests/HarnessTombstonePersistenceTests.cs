using Core.Agent;
using Core.Data;
using Core.Evolution;
using Xunit;

namespace Core.Tests;

/// <summary>
/// 跨进程 tombstone：撤回写入小说目录，下一次进程从存储加载后仍能失效旧 effect；
/// 撤回之后创建的新 effect 不被旧墓碑误杀。
/// </summary>
[Collection("FileNovelStore")]
public sealed class HarnessTombstonePersistenceTests : IAsyncDisposable
{
    private readonly string _root;
    private readonly FileNovelStore _store;

    public HarnessTombstonePersistenceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"tombstone-{Guid.NewGuid():N}");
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
    public async Task Unpublish_TombstonesSurviveStoreReopen()
    {
        const string novelId = "nov-tomb";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "墓碑测试" });
        await _store.SaveChapter(
            new Chapter
            {
                Id = "ch-tomb",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
                Content = "正文",
                Status = ChapterStatus.Published,
            }
        );

        HarnessEffectRegistry.ClearInvalidations();
        var result = await new ChapterLifecycleService(_store).UnpublishAsync(novelId, "ch-tomb");
        Assert.True(result.Success, result.Error);
        Assert.Contains($"novel:{novelId}", result.InvalidatedKeys);

        var persisted = await _store.GetHarnessInvalidationsAsync(novelId);
        var novelStamp = Assert
            .Single(persisted, item => item.Key == $"novel:{novelId}")
            .InvalidatedAt;

        // 模拟新进程：清空静态墓碑，只从磁盘恢复。
        HarnessEffectRegistry.ClearInvalidations();
        var reopened = new FileNovelStore(_root, Path.Combine(_root, ".mythology"));
        await HarnessEffectRegistry.LoadFromStoreAsync(reopened, novelId);

        var oldEffect = new HarnessEffect(
            "old",
            HarnessEffectSource.Ontology,
            novelId,
            HarnessEffectScope.Chapter,
            HarnessEffectPlane.Diagnosis,
            "v1",
            novelStamp.AddSeconds(-1),
            InvalidationKeys: [$"novel:{novelId}"]
        );
        var freshEffect = oldEffect with
        {
            EffectId = "fresh",
            CreatedAt = novelStamp.AddSeconds(1),
        };

        Assert.True(HarnessEffectRegistry.IsInvalidated(oldEffect));
        Assert.False(HarnessEffectRegistry.IsInvalidated(freshEffect));
    }
}
