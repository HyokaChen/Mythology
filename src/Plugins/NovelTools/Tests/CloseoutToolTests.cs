using Core.Data;
using Core.Shared;
using Plugins.NovelTools.Tools;
using Xunit;

namespace NovelTools.Tests;

/// <summary>完结收尾：草稿正文/未完成修订阻断；作者确认后才标记 completed。</summary>
public sealed class CloseoutToolTests : IAsyncDisposable
{
    private readonly string _root;
    private readonly FileNovelStore _store;

    public CloseoutToolTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"closeout-{Guid.NewGuid():N}");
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
    public async Task ReportAndComplete_BlockOnDraftContentAndOpenRevision()
    {
        const string novelId = "nov-closeout-blocked";
        await _store.SaveNovel(
            new Novel
            {
                Id = novelId,
                Title = "有阻断",
                CreationStage = NovelStage.Revision,
            }
        );
        await _store.SaveChapter(
            new Chapter
            {
                Id = "c1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
                Content = "草稿正文",
                Status = ChapterStatus.Draft,
            }
        );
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
        var tool = new CloseoutTool(_store);

        var report = await tool.ExecuteAsync(
            "report",
            new CloseoutParams { Action = "report", NovelId = novelId },
            CancellationToken.None
        );
        Assert.False(report.IsError);
        Assert.Equal(2, report.TypedDetails!.Blockers);
        Assert.Contains("[阻断]", Assert.Single(report.Content.OfType<TextContent>()).Text);

        var complete = await tool.ExecuteAsync(
            "complete",
            new CloseoutParams
            {
                Action = "complete",
                NovelId = novelId,
                Acknowledge = true,
            },
            CancellationToken.None
        );
        Assert.True(complete.IsError);
        Assert.Equal("ongoing", (await _store.GetNovel(novelId))!.CompletionStatus);
    }

    [Fact]
    public async Task Complete_RequiresAuthorAcknowledgementAndSetsCompleted()
    {
        const string novelId = "nov-closeout-clean";
        await _store.SaveNovel(
            new Novel
            {
                Id = novelId,
                Title = "可完结",
                CreationStage = NovelStage.Revision,
            }
        );
        await _store.SaveChapter(
            new Chapter
            {
                Id = "c1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
                Content = "已发布正文",
                Status = ChapterStatus.Published,
            }
        );
        var tool = new CloseoutTool(_store);

        var withoutAck = await tool.ExecuteAsync(
            "complete",
            new CloseoutParams { Action = "complete", NovelId = novelId },
            CancellationToken.None
        );
        Assert.True(withoutAck.IsError);

        var completed = await tool.ExecuteAsync(
            "complete",
            new CloseoutParams
            {
                Action = "complete",
                NovelId = novelId,
                Acknowledge = true,
            },
            CancellationToken.None
        );
        Assert.False(completed.IsError);
        Assert.Equal("completed", (await _store.GetNovel(novelId))!.CompletionStatus);
        Assert.Equal("completed", completed.TypedDetails!.CompletionStatus);
    }
}
