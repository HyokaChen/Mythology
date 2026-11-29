using Core.Data;
using Xunit;

namespace Core.Tests;

/// <summary>阶段门禁：只读、只提示；前三章/卷末落点/意图字段按阶段累计检查。</summary>
public sealed class IntentGateTests
{
    [Fact]
    public void SparkToPremise_RequiresPremise()
    {
        var novel = Novel();

        var result = IntentGate.Evaluate(novel, [], NovelStage.Spark, NovelStage.Premise);

        Assert.Contains(result.Issues, issue => issue.Code == "premise.missing");
        Assert.False(result.HasBlocking);
    }

    [Fact]
    public void SkippingToDraft_ChecksCumulativeIntentAndOpening()
    {
        var novel = Novel();
        novel.Premise = "少年为救妹妹闯入仙门";
        novel.GenrePromise = "男频升级流，金手指是残剑";
        novel.CoreSparks = ["雨夜拔剑", "宗门大比反杀", "妹妹苏醒"];
        novel.Characters =
        [
            new Character
            {
                Id = "hero",
                NovelId = novel.Id,
                Name = "林默",
                Role = CharacterRole.Protagonist,
                Primary = true,
                Arc = "want: 救妹 / need: 接受代价 / wound: 灭门",
            },
        ];

        var result = IntentGate.Evaluate(
            novel,
            [
                new Volume
                {
                    Id = "v1",
                    NovelId = novel.Id,
                    Name = "第一卷",
                    Order = 1,
                },
            ],
            NovelStage.Outline,
            NovelStage.Draft
        );

        Assert.Contains(result.Issues, issue => issue.Code == "opening3.chapters");
        Assert.Contains(result.Issues, issue => issue.Code == "outline.volume-goal");
    }

    [Fact]
    public void CompleteOpening3_HasNoGateIssues()
    {
        var novel = Novel();
        novel.Premise = "少年为救妹妹闯入仙门";
        novel.GenrePromise = "男频升级流，金手指是残剑";
        novel.CoreSparks = ["雨夜拔剑", "宗门大比反杀", "妹妹苏醒"];
        novel.Characters =
        [
            new Character
            {
                Id = "hero",
                NovelId = novel.Id,
                Name = "林默",
                Role = CharacterRole.Protagonist,
                Primary = true,
                Arc = "want: 救妹 / need: 接受代价 / wound: 灭门",
            },
        ];
        novel.Chapters =
        [
            Chapter(novel.Id, "c1", 1, "雨夜", "少年在雨夜拔剑。", "三秒冲突：刀已到喉"),
            Chapter(novel.Id, "c2", 2, "入门", "少年踏进仙门。", "追读：金手指第一次觉醒"),
            Chapter(
                novel.Id,
                "c3",
                3,
                "试炼",
                "少年在试炼中反杀。",
                "章末：妹妹的名字出现在名单上"
            ),
        ];

        var result = IntentGate.Evaluate(
            novel,
            [
                new Volume
                {
                    Id = "v1",
                    NovelId = novel.Id,
                    Name = "第一卷",
                    Order = 1,
                    Goal = "入门与第一次反杀",
                },
            ],
            NovelStage.Outline,
            NovelStage.Draft
        );

        Assert.Empty(result.Issues);
    }

    [Fact]
    public void Opening3_OnlyChecksFirstThreeChapters()
    {
        var novel = Novel();
        novel.Chapters =
        [
            Chapter(novel.Id, "c1", 1, "一", "梗概", "追读"),
            Chapter(novel.Id, "c2", 2, "二", "梗概", "追读"),
            Chapter(novel.Id, "c3", 3, "三", "梗概", "追读"),
            Chapter(novel.Id, "c4", 4, "四", "", ""),
        ];

        Assert.Empty(IntentGate.CheckOpening3(novel));
    }

    [Fact]
    public void RevisionGate_RequiresOpeningSetupAndRetention()
    {
        var novel = Novel();
        novel.Premise = "一句话";
        novel.GenrePromise = "卖点";
        novel.CoreSparks = ["高能一", "高能二", "高能三"];
        novel.Characters =
        [
            new Character
            {
                Id = "hero",
                NovelId = novel.Id,
                Name = "林默",
                Role = CharacterRole.Protagonist,
                Primary = true,
                Arc = "want/need/wound",
            },
        ];
        novel.Chapters =
        [
            Chapter(novel.Id, "c1", 1, "一", "细纲", "追读"),
            Chapter(novel.Id, "c2", 2, "二", "细纲", "追读"),
            Chapter(novel.Id, "c3", 3, "三", "细纲", ""),
        ];

        var result = IntentGate.Evaluate(
            novel,
            [
                new Volume
                {
                    Id = "v1",
                    NovelId = novel.Id,
                    Name = "第一卷",
                    Order = 1,
                },
            ],
            NovelStage.Draft,
            NovelStage.Revision
        );

        Assert.Contains(result.Issues, issue => issue.Code == "retention.volume-goal");
        Assert.Contains(result.Issues, issue => issue.Code == "retention.chapter-hook");
        Assert.False(result.HasBlocking);
    }

    [Fact]
    public void Retention_ChecksVolumeGoalAndTailHooks()
    {
        var novel = Novel();
        novel.Chapters =
        [
            Chapter(novel.Id, "c1", 1, "一", "", "追读"),
            Chapter(novel.Id, "c2", 2, "二", "", "追读"),
            Chapter(novel.Id, "c3", 3, "三", "", ""),
        ];

        var issues = IntentGate.CheckRetention(
            novel,
            [
                new Volume
                {
                    Id = "v1",
                    NovelId = novel.Id,
                    Name = "第一卷",
                    Order = 1,
                },
            ]
        );

        Assert.Contains(issues, issue => issue.Code == "retention.volume-goal");
        Assert.Contains(issues, issue => issue.Code == "retention.chapter-hook");
    }

    [Fact]
    public async Task RealNovelFixture_LoadsAndEvaluatesWithoutMutation()
    {
        var fixture = FindFixture();
        var novelsRoot = Directory.GetParent(fixture)!.FullName;
        var mythology = Path.Combine(Path.GetTempPath(), $"intent-gate-fixture-{Guid.NewGuid():N}");
        var store = new FileNovelStore(novelsRoot, mythology);
        var novel = await store.GetNovel("22b30e6861e5");
        Assert.NotNull(novel);
        var volumes = await store.GetVolumes(novel!.Id);
        var before = novel.Premise;

        var result = IntentGate.Evaluate(novel, volumes, NovelStage.Outline, NovelStage.Draft);

        Assert.NotNull(result.Issues);
        Assert.Equal(before, novel.Premise);
    }

    private static string FindFixture()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "novels", "恋爱吧！折花君");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("找不到 src/novels/恋爱吧！折花君 夹具");
    }

    private static Novel Novel() => new() { Id = "n-gate", Title = "门禁测试" };

    private static Chapter Chapter(
        string novelId,
        string id,
        int order,
        string title,
        string summary,
        string retention
    ) =>
        new()
        {
            Id = id,
            NovelId = novelId,
            Title = title,
            Order = order,
            Summary = summary,
            Retention = retention,
        };
}
