using Core.Data;
using Core.Shared;
using Plugins.NovelTools.Tools;
using Xunit;

namespace NovelTools.Tests;

/// <summary>
/// 阶段四分支快照：真实落盘、可列出、只读 diff；保存/比较都不改当前小说。
/// </summary>
public sealed class SaveSnapshotToolTests : IAsyncDisposable
{
    private readonly string _root;
    private readonly FileNovelStore _store;

    public SaveSnapshotToolTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"snapshot-phase4-{Guid.NewGuid():N}");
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
    public async Task SaveListDiff_IsPersistentAndReadOnly()
    {
        const string novelId = "nov-snapshot";
        await _store.SaveNovel(
            new Novel
            {
                Id = novelId,
                Title = "分支测试",
                Premise = "旧一句话",
                Outline = "旧总纲",
                CoreSparks = ["旧名场面"],
            }
        );
        await _store.SaveVolume(
            new Volume
            {
                Id = "v1",
                NovelId = novelId,
                Name = "第一卷",
                Order = 1,
                Goal = "旧卷目标",
            }
        );
        await _store.SaveChapter(
            new Chapter
            {
                Id = "c1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
                Content = "旧正文",
                Summary = "旧细纲",
                Retention = "旧追读",
            }
        );

        var tool = new SaveSnapshotTool(_store);
        var saved = await tool.ExecuteAsync(
            "save",
            new SaveSnapshotParams { NovelId = novelId, Label = "before-rework" },
            CancellationToken.None
        );
        Assert.False(saved.IsError);
        var snapshotId = saved.TypedDetails!.SnapshotId;
        Assert.NotEmpty(snapshotId);

        var list = await tool.ExecuteAsync(
            "list",
            new SaveSnapshotParams { Action = "list", NovelId = novelId },
            CancellationToken.None
        );
        Assert.Contains("before-rework", Assert.Single(list.Content.OfType<TextContent>()).Text);

        var novel = (await _store.GetNovel(novelId))!;
        novel.Premise = "新一句话";
        novel.Outline = "新总纲";
        novel.CoreSparks = ["新名场面"];
        await _store.SaveNovel(novel);
        var chapter = (await _store.GetChapter(novelId, "c1"))!;
        chapter.Retention = "新追读";
        chapter.Content = "新正文";
        await _store.SaveChapter(chapter);

        var diff = await tool.ExecuteAsync(
            "diff",
            new SaveSnapshotParams
            {
                Action = "diff",
                NovelId = novelId,
                SnapshotId = snapshotId,
            },
            CancellationToken.None
        );

        Assert.False(diff.IsError);
        var text = Assert.Single(diff.Content.OfType<TextContent>()).Text;
        Assert.Contains("旧一句话", text);
        Assert.Contains("新一句话", text);
        Assert.Contains("旧追读", text);
        Assert.Contains("新追读", text);
        Assert.Contains("正文: 3 → 3", text);

        // diff 只读：当前盘面仍是修改后的数据。
        var current = (await _store.GetNovel(novelId))!;
        Assert.Equal("新一句话", current.Premise);
        Assert.Equal("新追读", (await _store.GetChapter(novelId, "c1"))!.Retention);
    }

    [Fact]
    public async Task Prune_KeepsNewestAndProtectedRevisionBaseline()
    {
        const string novelId = "nov-snapshot-prune";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "清理" });
        var tool = new SaveSnapshotTool(_store);
        var ids = new List<string>();
        for (var index = 0; index < 3; index++)
        {
            var saved = await tool.ExecuteAsync(
                "save",
                new SaveSnapshotParams
                {
                    Action = "save",
                    NovelId = novelId,
                    Label = $"snap-{index}",
                },
                CancellationToken.None
            );
            ids.Add(saved.TypedDetails!.SnapshotId);
        }
        await _store.SaveRevisionTasksAsync(
            novelId,
            [
                new RevisionTask(
                    "t1",
                    novelId,
                    "c1",
                    1,
                    "基线",
                    "test",
                    1,
                    RevisionTaskStatus.Open,
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow
                )
                {
                    BaselineSnapshotId = ids[0],
                },
            ]
        );

        var prune = await tool.ExecuteAsync(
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
        Assert.Equal(2, remaining.Count);
        Assert.Contains(remaining, item => item.Id == ids[0]);
        Assert.Contains(remaining, item => item.Id == ids[2]);
        Assert.DoesNotContain(remaining, item => item.Id == ids[1]);
    }

    [Fact]
    public async Task DiffTwoSavedSnapshots_DoesNotTouchCurrent()
    {
        const string novelId = "nov-snapshot-two";
        await _store.SaveNovel(
            new Novel
            {
                Id = novelId,
                Title = "两快照",
                Premise = "A",
            }
        );
        var tool = new SaveSnapshotTool(_store);
        var first = await tool.ExecuteAsync(
            "save",
            new SaveSnapshotParams { NovelId = novelId, Label = "A" },
            CancellationToken.None
        );
        var novel = (await _store.GetNovel(novelId))!;
        novel.Premise = "B";
        await _store.SaveNovel(novel);
        var second = await tool.ExecuteAsync(
            "save",
            new SaveSnapshotParams { NovelId = novelId, Label = "B" },
            CancellationToken.None
        );

        var diff = await tool.ExecuteAsync(
            "diff",
            new SaveSnapshotParams
            {
                Action = "diff",
                NovelId = novelId,
                SnapshotId = first.TypedDetails!.SnapshotId,
                CompareSnapshotId = second.TypedDetails!.SnapshotId,
            },
            CancellationToken.None
        );

        var text = Assert.Single(diff.Content.OfType<TextContent>()).Text;
        Assert.Contains("A", text);
        Assert.Contains("B", text);
        Assert.Equal("B", (await _store.GetNovel(novelId))!.Premise);
    }
}
