using System.Text.Json;
using ClientPlatform;
using Core.Cloud;
using Core.Data;
using Core.Tools;
using Plugins.NovelTools.Tools;
using Xunit;

namespace NovelTools.Tests;

/// <summary>
/// 云端契约对齐测试：NovelTools 分析工具必须走 fiction.story.check，
/// 并从 result.dimensions.<分组> 解析结果（不再解析旧 features/dimensionScores/signals）。
/// </summary>
public sealed class CloudAnalysisStoryCheckTests
{
    private static readonly string StoryCheckJson = """
        {
          "schema": "story-check-public.v1",
          "status": "pass",
          "capability": "fiction.story.check",
          "dimensions": {
            "pace": { "label": "节奏", "score": 72.5, "issues": [], "strengths": [] },
            "characters": [
              {
                "name": "林云",
                "score": 88,
                "issues": [
                  {
                    "severity": "medium",
                    "description": "角色缺乏终点状态",
                    "suggestion": "补一个终点"
                  }
                ],
                "strengths": [ "起点明确" ]
              }
            ],
            "supporting-characters": {
              "label": "配角",
              "score": 66,
              "issues": [],
              "strengths": [],
              "characters": [
                { "name": "苏瑶", "score": 80, "issues": [], "strengths": [] }
              ]
            }
          }
        }
        """;

    private static readonly string NetworkStoryCheckJson = """
        {
          "schema": "story-check-public.v1",
          "status": "pass",
          "capability": "fiction.story.check",
          "dimensions": {
            "network": { "label": "人物网络", "issues": [], "strengths": [] }
          }
        }
        """;

    private static FakeNovelStore BuildStore()
    {
        var store = new FakeNovelStore();
        store.SaveNovel(
            new Novel
            {
                Id = "n1",
                Title = "青云之路",
                Characters =
                [
                    new Character
                    {
                        Id = "c1",
                        Name = "林云",
                        Role = CharacterRole.Protagonist,
                    },
                    new Character
                    {
                        Id = "c2",
                        Name = "苏瑶",
                        Role = CharacterRole.Supporting,
                    },
                ],
            }
        );
        store.SaveChapter(
            new Chapter
            {
                Id = "ch1",
                NovelId = "n1",
                Order = 1,
                Title = "第一章",
                Content = "林云握紧拳头走向山门。",
            }
        );
        return store;
    }

    [Fact]
    public async Task CheckCharacterCompleteness_UsesStoryCheckAndParsesCompletenessDimension()
    {
        var harness = new StubHarness(_ => JsonResult(StoryCheckJson));
        var tool = new CheckCharacterCompletenessTool(BuildStore(), harness);

        var result = await tool.ExecuteAsync(
            "call-1",
            new CheckCharacterCompletenessParams { NovelId = "n1", CharacterId = "c1" },
            CancellationToken.None
        );

        Assert.False(result.IsError);
        Assert.Equal("fiction.story.check", harness.LastRequest!.Capability);
        Assert.Equal(88, result.TypedDetails!.OverallScore);
        Assert.Equal(0, result.TypedDetails!.FieldCompletenessScore);
        Assert.False(result.TypedDetails!.HasTragicElements);
        Assert.Empty(result.TypedDetails!.FieldChecks);
        Assert.Single(result.TypedDetails!.Issues);
        Assert.Single(result.TypedDetails!.Strengths);
        Assert.NotNull(harness.LastRequest.Context?.CharacterDetails);
    }

    [Fact]
    public async Task TrackCharacterArc_UsesStoryCheckAndParsesCharacterArcs()
    {
        var harness = new StubHarness(_ => JsonResult(StoryCheckJson));
        var tool = new TrackCharacterArcTool(BuildStore(), harness);

        var result = await tool.ExecuteAsync(
            "call-2",
            new TrackCharacterArcParams { NovelId = "n1", CharacterIds = ["c1"] },
            CancellationToken.None
        );

        Assert.False(result.IsError);
        Assert.Equal("fiction.story.check", harness.LastRequest!.Capability);
        var details = result.TypedDetails!;
        Assert.Equal(1, details.CharacterCount);
        Assert.Equal(88, details.AvgCompleteness);
        var entry = Assert.Single(details.Characters);
        Assert.Equal("林云", entry.CharacterName);
        Assert.False(entry.HasStartingState);
        Assert.Empty(entry.KeyEvents);
        Assert.Single(entry.Issues);
        Assert.Single(entry.Strengths);
    }

    [Fact]
    public async Task AnalyzeSupportingCharacter_UsesStoryCheckAndParsesSupportingDimension()
    {
        var harness = new StubHarness(_ => JsonResult(StoryCheckJson));
        var tool = new AnalyzeSupportingCharacterTool(BuildStore(), harness);

        var result = await tool.ExecuteAsync(
            "call-3",
            new AnalyzeSupportingCharacterParams { NovelId = "n1" },
            CancellationToken.None
        );

        Assert.False(result.IsError);
        Assert.Equal("fiction.story.check", harness.LastRequest!.Capability);
        var details = result.TypedDetails!;
        Assert.Equal(66, details.OverallScore);
        Assert.Equal(1, details.TotalSupporting);
        Assert.Equal(1, details.TypedSupporting);
        var entry = Assert.Single(details.Characters);
        Assert.Equal("苏瑶", entry.CharacterName);
        Assert.Equal("", entry.PrimaryLabel);
        Assert.False(entry.IsToolCharacter);
    }

    [Fact]
    public async Task AnalyzePacing_UsesStoryCheckAndParsesPaceDimension()
    {
        var harness = new StubHarness(_ => JsonResult(StoryCheckJson));
        var tool = new AnalyzePacingTool(BuildStore(), harness);

        var result = await tool.ExecuteAsync(
            "call-4",
            new AnalyzePacingParams { NovelId = "n1" },
            CancellationToken.None
        );

        Assert.False(result.IsError);
        Assert.Equal("fiction.story.check", harness.LastRequest!.Capability);
        Assert.Equal(72.5, result.TypedDetails!.OverallScore);
    }

    [Fact]
    public async Task AnalyzeNetwork_ParsesNetworkDimension()
    {
        var harness = new StubHarness(_ => JsonResult(NetworkStoryCheckJson));
        var tool = new AnalyzeNetworkTool(BuildStore(), harness);

        var result = await tool.ExecuteAsync(
            "call-5",
            new AnalyzeNetworkParams { NovelId = "n1" },
            CancellationToken.None
        );

        Assert.False(result.IsError);
        Assert.Equal("fiction.story.check", harness.LastRequest!.Capability);
        var details = result.TypedDetails!;
        Assert.Null(details.CharacterPageRank);
        Assert.Empty(details.Issues);

        var text = ToolDispatcher.ExtractText(result.Content);
        Assert.Contains("网络结构", text);
        Assert.DoesNotContain("PageRank", text);
        Assert.DoesNotContain("Rank Gini", text);
        Assert.DoesNotContain("Hub Ratio", text);
        Assert.DoesNotContain("TextRank", text);
        Assert.DoesNotContain("[N3]", text);
    }

    private static HarnessResult JsonResult(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return new HarnessResult { Result = doc.RootElement.Clone() };
    }

    [Fact]
    public async Task AuthError_ShowsLoginHint_WithoutRawDetail()
    {
        var harness = new ThrowingHarness(
            new CloudApiException("unauthorized", "The API key is invalid, expired, or revoked.")
        );
        var tool = new CheckCharacterCompletenessTool(BuildStore(), harness);

        var result = await tool.ExecuteAsync(
            "call-1",
            new CheckCharacterCompletenessParams { NovelId = "n1", CharacterId = "c1" },
            CancellationToken.None
        );

        Assert.True(result.IsError);
        var text = ToolDispatcher.ExtractText(result.Content);
        Assert.Contains("请使用 :cloud login 登录后重试", text);
        Assert.DoesNotContain("invalid, expired", text); // 原始 401 技术细节不得画进对话流
    }

    [Fact]
    public async Task ConnectionError_HidesRawDetail_AndRefersToLog()
    {
        var harness = new ThrowingHarness(new CloudApiException("result_timeout", "timed out"));
        var tool = new CheckCharacterCompletenessTool(BuildStore(), harness);

        var result = await tool.ExecuteAsync(
            "call-2",
            new CheckCharacterCompletenessParams { NovelId = "n1", CharacterId = "c1" },
            CancellationToken.None
        );

        Assert.True(result.IsError);
        var text = ToolDispatcher.ExtractText(result.Content);
        Assert.Contains("详情已写入日志", text);
        Assert.DoesNotContain("result_timeout", text);
        Assert.DoesNotContain("timed out", text);
    }

    private sealed class ThrowingHarness(CloudApiException exception) : IFictionHarnessClient
    {
        public Task<HarnessResult> ExecuteAsync(
            HarnessRequest request,
            string idempotencyKey,
            CancellationToken cancellationToken
        ) => Task.FromException<HarnessResult>(exception);

        public Task<AgentContextSnapshot> GetContextAsync(
            HarnessRequest request,
            string idempotencyKey,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public Task ReportSetupFeedbackAsync(
            IReadOnlyList<(string FindingId, string Decision)> items,
            CancellationToken cancellationToken
        ) => Task.CompletedTask;
    }

    private sealed class StubHarness(Func<HarnessRequest, HarnessResult> respond)
        : IFictionHarnessClient
    {
        public HarnessRequest? LastRequest { get; private set; }

        public Task<HarnessResult> ExecuteAsync(
            HarnessRequest request,
            string idempotencyKey,
            CancellationToken cancellationToken
        )
        {
            LastRequest = request;
            return Task.FromResult(respond(request));
        }

        public Task<AgentContextSnapshot> GetContextAsync(
            HarnessRequest request,
            string idempotencyKey,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public Task ReportSetupFeedbackAsync(
            IReadOnlyList<(string FindingId, string Decision)> items,
            CancellationToken cancellationToken
        ) => Task.CompletedTask;
    }
}
