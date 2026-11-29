using Core.Data;
using Core.Shared;
using Plugins.NovelTools.Tools;
using Xunit;

namespace NovelTools.Tests;

/// <summary>上架准备只读报告：门禁/修订任务/反馈覆盖，不自动发布。</summary>
public sealed class LaunchReadinessToolTests : IAsyncDisposable
{
    private readonly string _root;
    private readonly FileNovelStore _store;

    public LaunchReadinessToolTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"launch-ready-{Guid.NewGuid():N}");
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
    public async Task Report_ShowsOpenTasksAndFeedbackCoverageWithoutPublishing()
    {
        const string novelId = "nov-launch";
        await _store.SaveNovel(
            new Novel
            {
                Id = novelId,
                Title = "上架检查",
                CreationStage = NovelStage.Revision,
                Premise = "一句话",
                GenrePromise = "卖点",
                CoreSparks = ["一", "二", "三"],
                Characters =
                [
                    new Character
                    {
                        Id = "hero",
                        NovelId = novelId,
                        Name = "主角",
                        Role = CharacterRole.Protagonist,
                        Primary = true,
                        Arc = "want/need/wound",
                    },
                ],
            }
        );
        await _store.SaveChapter(
            new Chapter
            {
                Id = "c1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
                Summary = "细纲",
                Retention = "追读",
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
                    60,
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
                    "低留存",
                    "reader-feedback",
                    1,
                    RevisionTaskStatus.Open,
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow
                ),
            ]
        );

        var result = await new LaunchReadinessTool(_store).ExecuteAsync(
            "report",
            new LaunchReadinessParams { NovelId = novelId },
            CancellationToken.None
        );

        Assert.False(result.IsError);
        var text = Assert.Single(result.Content.OfType<TextContent>()).Text;
        Assert.Contains("未完成修订任务: 1", text);
        Assert.Contains("读者反馈覆盖: 1/1 章", text);
        Assert.Contains("不会自动发布", text);
        Assert.Equal(NovelStage.Revision, (await _store.GetNovel(novelId))!.CreationStage);
    }
}
