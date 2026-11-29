using Core.Data;
using Core.Shared;
using Plugins.NovelTools.Tools;
using Xunit;

namespace NovelTools.Tests;

/// <summary>读者留存 → Revision 队列：只生成/推进任务，不自动改稿。</summary>
public sealed class RevisionQueueToolTests : IAsyncDisposable
{
    private readonly string _root;
    private readonly FileNovelStore _store;
    private readonly RevisionQueueTool _tool;

    public RevisionQueueToolTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"revision-queue-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _store = new FileNovelStore(_root, Path.Combine(_root, ".mythology"));
        _tool = new RevisionQueueTool(_store);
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
    public async Task Sync_CreatesLowestRetentionTasksAndIsIdempotent()
    {
        const string novelId = "nov-queue";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "修订队列" });
        foreach (var (id, order) in new[] { ("c1", 1), ("c2", 2) })
        {
            await _store.SaveChapter(
                new Chapter
                {
                    Id = id,
                    NovelId = novelId,
                    Title = $"第{order}章",
                    Order = order,
                }
            );
        }
        await _store.SaveReaderFeedbackAsync(
            novelId,
            [
                new ChapterReaderFeedback(
                    "r1",
                    novelId,
                    "c1",
                    1,
                    100,
                    80,
                    0,
                    0,
                    "test",
                    DateTimeOffset.UtcNow
                ),
                new ChapterReaderFeedback(
                    "r2",
                    novelId,
                    "c2",
                    2,
                    100,
                    40,
                    0,
                    0,
                    "test",
                    DateTimeOffset.UtcNow
                ),
            ]
        );

        var sync = await _tool.ExecuteAsync(
            "sync",
            new RevisionQueueParams
            {
                Action = "sync",
                NovelId = novelId,
                Limit = 1,
            },
            CancellationToken.None
        );
        Assert.False(sync.IsError);
        Assert.Contains("第2章", Assert.Single(sync.Content.OfType<TextContent>()).Text);

        var tasks = await _store.GetRevisionTasksAsync(novelId);
        var task = Assert.Single(tasks);
        Assert.Equal("c2", task.ChapterId);
        Assert.Equal(RevisionTaskStatus.Open, task.Status);

        var again = await _tool.ExecuteAsync(
            "sync",
            new RevisionQueueParams
            {
                Action = "sync",
                NovelId = novelId,
                Limit = 1,
            },
            CancellationToken.None
        );
        Assert.Contains("没有新的", Assert.Single(again.Content.OfType<TextContent>()).Text);
        Assert.Single(await _store.GetRevisionTasksAsync(novelId));
    }

    [Fact]
    public async Task Update_ChangesStatus()
    {
        const string novelId = "nov-queue-update";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "状态" });
        await _store.SaveRevisionTasksAsync(
            novelId,
            [
                new RevisionTask(
                    "t1",
                    novelId,
                    "c1",
                    1,
                    "低留存",
                    "reader-feedback",
                    1,
                    RevisionTaskStatus.Open,
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow
                ),
            ]
        );

        var result = await _tool.ExecuteAsync(
            "update",
            new RevisionQueueParams
            {
                Action = "update",
                NovelId = novelId,
                TaskId = "t1",
                Status = "done",
            },
            CancellationToken.None
        );

        Assert.False(result.IsError);
        Assert.Equal(
            RevisionTaskStatus.Done,
            Assert.Single(await _store.GetRevisionTasksAsync(novelId)).Status
        );
    }

    [Fact]
    public async Task Sync_RefreshesOpenTaskReasonFromLatestFeedback()
    {
        const string novelId = "nov-queue-refresh";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "刷新" });
        await _store.SaveChapter(
            new Chapter
            {
                Id = "c1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
            }
        );
        await _store.SaveReaderFeedbackAsync(
            novelId,
            [
                new ChapterReaderFeedback(
                    "r1",
                    novelId,
                    "c1",
                    1,
                    100,
                    40,
                    0,
                    0,
                    "test",
                    DateTimeOffset.UtcNow
                ),
            ]
        );
        await _store.SaveRevisionTasksAsync(
            novelId,
            [
                new RevisionTask(
                    "t1",
                    novelId,
                    "c1",
                    1,
                    "旧留存",
                    "reader-feedback",
                    1,
                    RevisionTaskStatus.Open,
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow
                ),
            ]
        );

        var sync = await _tool.ExecuteAsync(
            "sync",
            new RevisionQueueParams
            {
                Action = "sync",
                NovelId = novelId,
                Limit = 1,
            },
            CancellationToken.None
        );

        Assert.False(sync.IsError);
        Assert.Equal(1, sync.TypedDetails!.Updated);
        Assert.Equal(0, sync.TypedDetails.Added);
        var task = Assert.Single(await _store.GetRevisionTasksAsync(novelId));
        Assert.Contains("40/100", task.Reason);
        Assert.Equal(1, (await _store.GetRevisionTasksAsync(novelId)).Count);
    }

    [Fact]
    public async Task Sync_ReportsDoneTaskWithNewerFeedback_AndReopenIsExplicit()
    {
        const string novelId = "nov-queue-reopen";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "重开" });
        await _store.SaveChapter(
            new Chapter
            {
                Id = "c1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
            }
        );
        await _store.SaveReaderFeedbackAsync(
            novelId,
            [
                new ChapterReaderFeedback(
                    "r1",
                    novelId,
                    "c1",
                    1,
                    100,
                    70,
                    0,
                    0,
                    "test",
                    DateTimeOffset.UtcNow
                ),
            ]
        );
        await _store.SaveRevisionTasksAsync(
            novelId,
            [
                new RevisionTask(
                    "t1",
                    novelId,
                    "c1",
                    1,
                    "旧结果",
                    "reader-feedback",
                    1,
                    RevisionTaskStatus.Done,
                    DateTimeOffset.UtcNow.AddHours(-2),
                    DateTimeOffset.UtcNow.AddHours(-1)
                )
                {
                    OutcomeAt = DateTimeOffset.UtcNow.AddHours(-1),
                },
            ]
        );

        var sync = await _tool.ExecuteAsync(
            "sync",
            new RevisionQueueParams
            {
                Action = "sync",
                NovelId = novelId,
                Limit = 1,
            },
            CancellationToken.None
        );
        Assert.Equal(1, sync.TypedDetails!.Reopenable);
        Assert.Contains("reopen", Assert.Single(sync.Content.OfType<TextContent>()).Text);
        Assert.Equal(
            RevisionTaskStatus.Done,
            Assert.Single(await _store.GetRevisionTasksAsync(novelId)).Status
        );

        var reopened = await _tool.ExecuteAsync(
            "reopen",
            new RevisionQueueParams
            {
                Action = "reopen",
                NovelId = novelId,
                TaskId = "t1",
            },
            CancellationToken.None
        );
        Assert.False(reopened.IsError);
        Assert.Equal(
            RevisionTaskStatus.Open,
            Assert.Single(await _store.GetRevisionTasksAsync(novelId)).Status
        );
    }

    [Fact]
    public async Task StartAndComplete_RecordsBaselineSnapshotAndOutcomeDelta()
    {
        const string novelId = "nov-queue-outcome";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "修订结果" });
        await _store.SaveChapter(
            new Chapter
            {
                Id = "c1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
                Content = "旧正文",
            }
        );
        await _store.SaveReaderFeedbackAsync(
            novelId,
            [
                new ChapterReaderFeedback(
                    "r1",
                    novelId,
                    "c1",
                    1,
                    100,
                    40,
                    0,
                    0,
                    "test",
                    DateTimeOffset.UtcNow
                ),
            ]
        );
        var sync = await _tool.ExecuteAsync(
            "sync",
            new RevisionQueueParams { Action = "sync", NovelId = novelId },
            CancellationToken.None
        );
        var taskId = Assert.Single(await _store.GetRevisionTasksAsync(novelId)).Id;

        var start = await _tool.ExecuteAsync(
            "start",
            new RevisionQueueParams
            {
                Action = "start",
                NovelId = novelId,
                TaskId = taskId,
            },
            CancellationToken.None
        );

        Assert.False(start.IsError);
        var started = Assert.Single(await _store.GetRevisionTasksAsync(novelId));
        Assert.Equal(RevisionTaskStatus.InProgress, started.Status);
        Assert.NotNull(started.BaselineSnapshotId);
        Assert.Equal(0.4, started.BaselineCompletionRate);
        Assert.Single(await _store.GetNovelSnapshotsAsync(novelId));

        await _store.SaveReaderFeedbackAsync(
            novelId,
            [
                new ChapterReaderFeedback(
                    "r1",
                    novelId,
                    "c1",
                    1,
                    100,
                    80,
                    0,
                    0,
                    "test",
                    DateTimeOffset.UtcNow
                ),
            ]
        );
        var complete = await _tool.ExecuteAsync(
            "complete",
            new RevisionQueueParams
            {
                Action = "complete",
                NovelId = novelId,
                TaskId = taskId,
            },
            CancellationToken.None
        );

        Assert.False(complete.IsError);
        var finished = Assert.Single(await _store.GetRevisionTasksAsync(novelId));
        Assert.Equal(RevisionTaskStatus.Done, finished.Status);
        Assert.Equal(0.8, finished.OutcomeCompletionRate);
        Assert.Equal(0.4, finished.CompletionRateDelta);
        Assert.Equal("旧正文", (await _store.GetChapter(novelId, "c1"))!.Content);
    }

    [Fact]
    public async Task Sync_WithoutFeedback_DoesNotCreateTasks()
    {
        const string novelId = "nov-queue-empty";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "空" });
        var result = await _tool.ExecuteAsync(
            "sync",
            new RevisionQueueParams { Action = "sync", NovelId = novelId },
            CancellationToken.None
        );

        Assert.True(result.IsError);
        Assert.Empty(await _store.GetRevisionTasksAsync(novelId));
    }
}
