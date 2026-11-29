using Core.Data;
using Core.Shared;
using Plugins.NovelTools.Tools;
using Xunit;

namespace NovelTools.Tests;

/// <summary>读者反馈闭环：只记录作者/平台导入计数，本地报告不做平台数据假设。</summary>
public sealed class ReaderFeedbackToolTests : IAsyncDisposable
{
    private readonly string _root;
    private readonly FileNovelStore _store;

    public ReaderFeedbackToolTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"reader-feedback-{Guid.NewGuid():N}");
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
    public async Task RecordAndReport_ComputesDeterministicRetention()
    {
        const string novelId = "nov-reader";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "读者反馈" });
        await _store.SaveChapter(
            new Chapter
            {
                Id = "ch1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
                Content = "正文",
            }
        );
        await _store.SaveChapter(
            new Chapter
            {
                Id = "ch2",
                NovelId = novelId,
                Title = "第二章",
                Order = 2,
                Content = "正文",
            }
        );
        var tool = new ReaderFeedbackTool(_store);

        var first = await tool.ExecuteAsync(
            "record",
            new ReaderFeedbackParams
            {
                Action = "record",
                NovelId = novelId,
                ChapterId = "1",
                Reads = 100,
                CompletedReads = 80,
                Saves = 12,
                Comments = 3,
            },
            CancellationToken.None
        );
        var second = await tool.ExecuteAsync(
            "record",
            new ReaderFeedbackParams
            {
                Action = "record",
                NovelId = novelId,
                ChapterId = "第二章",
                Reads = 100,
                CompletedReads = 40,
                Saves = 2,
                Comments = 1,
            },
            CancellationToken.None
        );

        Assert.False(first.IsError);
        Assert.False(second.IsError);
        var stored = await _store.GetReaderFeedbackAsync(novelId);
        Assert.Equal(2, stored.Count);
        Assert.Equal(80, stored.Single(item => item.ChapterId == "ch1").CompletedReads);

        var report = await tool.ExecuteAsync(
            "report",
            new ReaderFeedbackParams { Action = "report", NovelId = novelId },
            CancellationToken.None
        );

        Assert.False(report.IsError);
        var text = Assert.Single(report.Content.OfType<TextContent>()).Text;
        Assert.Contains("120/200 读完（60.0%）", text);
        Assert.Contains("第2章", text);
        Assert.Contains("40.0%", text);
        Assert.Contains("不代表平台官方", text);
    }

    [Fact]
    public async Task History_PreservesObservations_AndReportUsesLatestPerChapter()
    {
        const string novelId = "nov-reader-history";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "历史" });
        await _store.SaveChapter(
            new Chapter
            {
                Id = "ch1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
            }
        );
        var tool = new ReaderFeedbackTool(_store);

        await tool.ExecuteAsync(
            "record",
            new ReaderFeedbackParams
            {
                Action = "record",
                NovelId = novelId,
                ChapterId = "ch1",
                Reads = 100,
                CompletedReads = 20,
            },
            CancellationToken.None
        );
        await tool.ExecuteAsync(
            "record",
            new ReaderFeedbackParams
            {
                Action = "record",
                NovelId = novelId,
                ChapterId = "ch1",
                Reads = 100,
                CompletedReads = 80,
            },
            CancellationToken.None
        );

        Assert.Equal(2, (await _store.GetReaderFeedbackAsync(novelId)).Count);
        var history = await tool.ExecuteAsync(
            "history",
            new ReaderFeedbackParams
            {
                Action = "history",
                NovelId = novelId,
                ChapterId = "ch1",
            },
            CancellationToken.None
        );
        Assert.Contains("2 次", Assert.Single(history.Content.OfType<TextContent>()).Text);

        var report = await tool.ExecuteAsync(
            "report",
            new ReaderFeedbackParams { Action = "report", NovelId = novelId },
            CancellationToken.None
        );
        var text = Assert.Single(report.Content.OfType<TextContent>()).Text;
        Assert.Contains("80/100 读完（80.0%）", text);
        Assert.DoesNotContain("20/100", text);
    }

    [Fact]
    public async Task Trend_ComparesLatestTwo_AndHistoryIsBounded()
    {
        const string novelId = "nov-reader-trend";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "趋势" });
        await _store.SaveChapter(
            new Chapter
            {
                Id = "ch1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
            }
        );
        var baseTime = DateTimeOffset.UtcNow.AddMinutes(-10);
        var history = Enumerable
            .Range(0, 55)
            .Select(index => new ChapterReaderFeedback(
                $"r{index}",
                novelId,
                "ch1",
                1,
                100,
                20,
                0,
                0,
                "test",
                baseTime.AddSeconds(index)
            ))
            .ToList();
        await _store.SaveReaderFeedbackAsync(novelId, history);
        var tool = new ReaderFeedbackTool(_store);

        await tool.ExecuteAsync(
            "record",
            new ReaderFeedbackParams
            {
                Action = "record",
                NovelId = novelId,
                ChapterId = "ch1",
                Reads = 100,
                CompletedReads = 80,
            },
            CancellationToken.None
        );
        var stored = await _store.GetReaderFeedbackAsync(novelId);
        Assert.Equal(50, stored.Count);
        Assert.Contains(stored, item => item.CompletedReads == 80);

        await tool.ExecuteAsync(
            "record",
            new ReaderFeedbackParams
            {
                Action = "record",
                NovelId = novelId,
                ChapterId = "ch1",
                Reads = 100,
                CompletedReads = 60,
            },
            CancellationToken.None
        );
        var trend = await tool.ExecuteAsync(
            "trend",
            new ReaderFeedbackParams
            {
                Action = "trend",
                NovelId = novelId,
                ChapterId = "ch1",
            },
            CancellationToken.None
        );
        var text = Assert.Single(trend.Content.OfType<TextContent>()).Text;
        Assert.Contains("80.0% → 60.0%", text);
        Assert.Contains("-20.0%", text);
    }

    [Fact]
    public async Task Import_ValidatesWholeBatchBeforeWriting()
    {
        const string novelId = "nov-reader-import";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "导入" });
        await _store.SaveChapter(
            new Chapter
            {
                Id = "ch1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
            }
        );
        await _store.SaveChapter(
            new Chapter
            {
                Id = "ch2",
                NovelId = novelId,
                Title = "第二章",
                Order = 2,
            }
        );
        var tool = new ReaderFeedbackTool(_store);

        var invalid = await tool.ExecuteAsync(
            "import",
            new ReaderFeedbackParams
            {
                Action = "import",
                NovelId = novelId,
                Rows =
                [
                    new ReaderFeedbackImportRow
                    {
                        ChapterId = "ch1",
                        Reads = 10,
                        CompletedReads = 8,
                    },
                    new ReaderFeedbackImportRow
                    {
                        ChapterId = "ch2",
                        Reads = 10,
                        CompletedReads = 11,
                    },
                ],
            },
            CancellationToken.None
        );
        Assert.True(invalid.IsError);
        Assert.Empty(await _store.GetReaderFeedbackAsync(novelId));

        var valid = await tool.ExecuteAsync(
            "import",
            new ReaderFeedbackParams
            {
                Action = "import",
                NovelId = novelId,
                Rows =
                [
                    new ReaderFeedbackImportRow
                    {
                        ChapterId = "1",
                        Reads = 100,
                        CompletedReads = 70,
                    },
                    new ReaderFeedbackImportRow
                    {
                        ChapterId = "第二章",
                        Reads = 100,
                        CompletedReads = 50,
                        Source = "platform-export",
                    },
                ],
            },
            CancellationToken.None
        );

        Assert.False(valid.IsError);
        var stored = await _store.GetReaderFeedbackAsync(novelId);
        Assert.Equal(2, stored.Count);
        Assert.Equal(70, stored.Single(item => item.ChapterId == "ch1").CompletedReads);
        Assert.Equal("platform-export", stored.Single(item => item.ChapterId == "ch2").Source);
    }

    [Fact]
    public async Task Record_RejectsCompletedGreaterThanReads()
    {
        const string novelId = "nov-reader-invalid";
        await _store.SaveNovel(new Novel { Id = novelId, Title = "校验" });
        await _store.SaveChapter(
            new Chapter
            {
                Id = "ch1",
                NovelId = novelId,
                Title = "第一章",
                Order = 1,
            }
        );
        var tool = new ReaderFeedbackTool(_store);

        var result = await tool.ExecuteAsync(
            "record",
            new ReaderFeedbackParams
            {
                Action = "record",
                NovelId = novelId,
                ChapterId = "ch1",
                Reads = 10,
                CompletedReads = 11,
            },
            CancellationToken.None
        );

        Assert.True(result.IsError);
        Assert.Empty(await _store.GetReaderFeedbackAsync(novelId));
    }
}
