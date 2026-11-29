using Core.Data;
using Xunit;

namespace Core.Tests;

/// <summary>跨重启 cadence：幂等集合/重写计数/提示与决策计数必须从小说目录恢复。</summary>
[Collection("FileNovelStore")]
public sealed class HarnessCadencePersistenceTests : IAsyncDisposable
{
    private readonly string _root;
    private readonly FileNovelStore _store;

    public HarnessCadencePersistenceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"cadence-{Guid.NewGuid():N}");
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
    public async Task Cadence_RoundTripsAcrossStoreReopen()
    {
        const string novelId = "nov-cadence";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "cadence" });
        var state = new HarnessCadenceState(
            ["ch1", "ch2"],
            ["ch2"],
            new Dictionary<string, int>(StringComparer.Ordinal) { ["ch1"] = 2 },
            9,
            ["nov-cadence#3"],
            "nov-cadence#3",
            new Dictionary<string, int>(StringComparer.Ordinal) { ["nov-cadence\u001f4"] = 2 },
            "nov-cadence#3",
            4,
            true,
            false
        )
        {
            HumanizerPassCounts = new(StringComparer.Ordinal) { ["nov-cadence#ch1"] = 1 },
            HumanizerContentHashes = new(StringComparer.Ordinal)
            {
                ["nov-cadence#ch1"] = "content-hash",
            },
        };

        await _store.SaveHarnessCadenceAsync(novelId, state);
        var reopened = new FileNovelStore(_root, Path.Combine(_root, ".mythology"));
        var loaded = await reopened.GetHarnessCadenceAsync(novelId);

        Assert.NotNull(loaded);
        Assert.Equal(["ch1", "ch2"], loaded!.BaseCheckedChapters);
        Assert.Equal(["ch2"], loaded.DeepCheckedChapters);
        Assert.Equal(2, loaded.RewriteCounts["ch1"]);
        Assert.Equal(9, loaded.LastCheckedMaxOrder);
        Assert.Equal(["nov-cadence#3"], loaded.HintCheckedChapters);
        Assert.Equal("nov-cadence#3", loaded.HintInjectedChapter);
        Assert.Equal(2, loaded.AutonomousDecisionRounds["nov-cadence\u001f4"]);
        Assert.Equal("nov-cadence#3", loaded.LastInjectChapterKey);
        Assert.Equal(4, loaded.SessionInjects);
        Assert.True(loaded.UsageLowWarned);
        Assert.False(loaded.UsageLimitWarned);
        Assert.Equal(1, loaded.HumanizerPassCounts["nov-cadence#ch1"]);
        Assert.Equal("content-hash", loaded.HumanizerContentHashes["nov-cadence#ch1"]);
    }
}
