using Core.Data;
using Core.Evolution;
using Xunit;

namespace Core.Tests;

/// <summary>
/// 本体 harness 的 as-of 回归：未来状态不回溯、未来实体不参与悬空判断、
/// 情节线停转只按当前章之前的章节、Pending 不触发硬阻断；并用真实小说夹具做一次加载。
/// </summary>
public sealed class OntologyHarnessPolicyAsOfTests : IAsyncDisposable
{
    private readonly string _root;
    private readonly FileNovelStore _store;

    public OntologyHarnessPolicyAsOfTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"ontology-asof-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _store = new FileNovelStore(_root, Path.Combine(_root, ".mythology"));
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch { }
        return default;
    }

    [Fact]
    public async Task FutureDeath_DoesNotBackfill_EarlierChapter()
    {
        await _store.SaveNovel(new Novel { Id = "n1", Title = "as-of" });
        await _store.SaveCharacter(
            new Character
            {
                Id = "lin",
                NovelId = "n1",
                Name = "林长歌",
                Status = CharacterStatus.Deceased,
            }
        );
        await SaveChapterAsync("ch1", 1);
        await SaveChapterAsync("ch50", 50);
        await SaveSceneAsync("sc1", "ch1", ["lin"]);
        await SaveSceneAsync("sc50", "ch50", ["lin"]);
        await _store.SaveEntityStateChanges(
            "n1",
            "ch50",
            [
                new EntityStateChange
                {
                    Id = "death-50",
                    NovelId = "n1",
                    TargetEntityType = EntityType.Character,
                    TargetId = "lin",
                    ChapterId = "ch50",
                    Aspect = EvolutionAspect.Status,
                    FromSummary = "active",
                    ToSummary = "deceased",
                    Summary = "林长歌在第50章死亡",
                    Lifecycle = ChangeLifecycle.Committed,
                    Sequence = 1,
                    CreatedAt = DateTime.UtcNow,
                },
            ]
        );

        var novel = (await _store.GetNovel("n1"))!;
        var view = await EntityTimelineView.BuildAsync(_store, "n1");
        var first = novel.Chapters.Single(c => c.Id == "ch1");
        var late = novel.Chapters.Single(c => c.Id == "ch50");

        var earlyResult = await EvaluateAsync(novel, first, view);
        Assert.DoesNotContain(earlyResult.Signals, s => s.Id == "drift.dead:lin");

        var lateResult = await EvaluateAsync(novel, late, view);
        Assert.Contains(lateResult.Signals, s => s.Id == "drift.dead:lin");
    }

    [Fact]
    public async Task FutureOnlyEntity_IsDangling_InEarlierChapter()
    {
        await _store.SaveNovel(new Novel { Id = "n2", Title = "existence" });
        await _store.SaveCharacter(
            new Character
            {
                Id = "future",
                NovelId = "n2",
                Name = "未来人",
                Status = CharacterStatus.Active,
            }
        );
        await SaveChapterAsync("ch1", 1, novelId: "n2");
        await SaveChapterAsync("ch50", 50, novelId: "n2");
        await SaveSceneAsync("sc1", "ch1", ["future"], novelId: "n2");
        await _store.SaveChapterAppearances(
            "n2",
            "ch50",
            [
                new AppearanceRecord
                {
                    Id = "app-future",
                    NovelId = "n2",
                    EntityType = EntityType.Character,
                    EntityId = "future",
                    ChapterId = "ch50",
                    Mode = AppearanceMode.Present,
                    Source = AuditSource.System,
                },
            ]
        );

        var novel = (await _store.GetNovel("n2"))!;
        var view = await EntityTimelineView.BuildAsync(_store, "n2");
        var first = novel.Chapters.Single(c => c.Id == "ch1");
        var result = await EvaluateAsync(novel, first, view);

        Assert.Contains(result.Signals, s => s.Id == "drift.dangling:character:future");
    }

    [Fact]
    public async Task FuturePlotlineAdvance_DoesNotHide_Stall()
    {
        await _store.SaveNovel(new Novel { Id = "n3", Title = "stall" });
        await _store.SavePlotline(
            new Plotline
            {
                Id = "p1",
                NovelId = "n3",
                Name = "主线",
                Status = PlotlineStatus.Active,
            }
        );
        await SaveChapterAsync("ch1", 1, novelId: "n3");
        await SaveChapterAsync("ch2", 2, novelId: "n3", plotlineIds: ["p1"]);
        await SaveChapterAsync("ch10", 10, novelId: "n3");
        await SaveChapterAsync("ch50", 50, novelId: "n3", plotlineIds: ["p1"]);

        var novel = (await _store.GetNovel("n3"))!;
        var view = await EntityTimelineView.BuildAsync(_store, "n3");
        var current = novel.Chapters.Single(c => c.Id == "ch10");
        var result = await EvaluateAsync(novel, current, view);

        Assert.Contains(result.Signals, s => s.Id == "stall.plotline:p1");
    }

    [Fact]
    public async Task PendingStatusChange_DoesNotBlockCloud()
    {
        await _store.SaveNovel(new Novel { Id = "n4", Title = "pending" });
        await _store.SaveCharacter(
            new Character
            {
                Id = "lin",
                NovelId = "n4",
                Name = "林长歌",
                Status = CharacterStatus.Active,
            }
        );
        await SaveChapterAsync("ch1", 1, novelId: "n4");
        await SaveSceneAsync("sc1", "ch1", ["lin"], novelId: "n4");
        await _store.SaveEntityStateChanges(
            "n4",
            "ch1",
            [
                new EntityStateChange
                {
                    Id = "pending-death",
                    NovelId = "n4",
                    TargetEntityType = EntityType.Character,
                    TargetId = "lin",
                    ChapterId = "ch1",
                    Aspect = EvolutionAspect.Status,
                    FromSummary = "active",
                    ToSummary = "deceased",
                    Summary = "待发布：林长歌死亡",
                    Lifecycle = ChangeLifecycle.Pending,
                    Sequence = 1,
                    CreatedAt = DateTime.UtcNow,
                },
            ]
        );

        var novel = (await _store.GetNovel("n4"))!;
        var view = await EntityTimelineView.BuildAsync(_store, "n4");
        var chapter = novel.Chapters.Single(c => c.Id == "ch1");
        var result = await EvaluateAsync(novel, chapter, view);

        Assert.DoesNotContain(result.Signals, s => s.Id == "drift.dead:lin");
        Assert.False(result.BlocksCloud);
    }

    [Fact]
    public async Task RealNovelFixture_LoadsAndEvaluates()
    {
        var fixture = FindFixture();
        var novelsRoot = Path.Combine(_root, "novels");
        CopyDirectory(fixture, Path.Combine(novelsRoot, "恋爱吧！折花君"));
        var store = new FileNovelStore(novelsRoot, Path.Combine(_root, ".mythology"));
        var novel = await store.GetNovel("22b30e6861e5");

        Assert.NotNull(novel);
        Assert.Contains("恋爱吧", novel!.Title);
        var chapter = novel.Chapters.OrderBy(c => c.Order).First();
        var scenes = await store.GetScenesByChapter(chapter.Id);
        var view = await EntityTimelineView.BuildAsync(store, novel.Id);
        var result = OntologyHarnessPolicy.Evaluate(
            novel,
            chapter,
            scenes,
            [],
            view,
            [],
            new OntologyHarnessRules(4, 5, true)
        );

        Assert.NotNull(result);
        Assert.NotNull(result.Signals);
    }

    [Fact]
    public async Task RealNovelFixture_CreationStageRoundTrips()
    {
        var fixture = FindFixture();
        var novelsRoot = Path.Combine(_root, "novels");
        CopyDirectory(fixture, Path.Combine(novelsRoot, "恋爱吧！折花君"));
        var store = new FileNovelStore(novelsRoot, Path.Combine(_root, ".mythology"));
        var novel = await store.GetNovel("22b30e6861e5");
        Assert.NotNull(novel);
        Assert.Equal(NovelStage.Unspecified, novel!.CreationStage);

        novel.CreationStage = NovelStage.Revision;
        await store.SaveNovel(novel);

        var reopened = new FileNovelStore(novelsRoot, Path.Combine(_root, ".mythology2"));
        var loaded = await reopened.GetNovel(novel.Id);
        Assert.NotNull(loaded);
        Assert.Equal(NovelStage.Revision, loaded!.CreationStage);
    }

    private async Task SaveChapterAsync(
        string id,
        int order,
        string novelId = "n1",
        IReadOnlyList<string>? plotlineIds = null
    ) =>
        await _store.SaveChapter(
            new Chapter
            {
                Id = id,
                NovelId = novelId,
                Title = $"第{order}章",
                Order = order,
                Content = "正文",
                PlotlineIds = plotlineIds?.ToList() ?? [],
            }
        );

    private async Task SaveSceneAsync(
        string id,
        string chapterId,
        IReadOnlyList<string> participants,
        string novelId = "n1"
    ) =>
        await _store.SaveScene(
            new SceneDefinition
            {
                Id = id,
                NovelId = novelId,
                ChapterId = chapterId,
                Title = "场景",
                Order = 1,
                ParticipantIds = participants.ToList(),
                PlannedDeltas =
                [
                    new PlannedDelta
                    {
                        Kind = PlannedDeltaKind.StateChange,
                        TargetEntityType = EntityType.Character,
                        TargetId = participants.FirstOrDefault() ?? "none",
                        FromSummary = "a",
                        ToSummary = "b",
                        Summary = "计划变化",
                    },
                ],
            }
        );

    private async Task<OntologyHarnessResult> EvaluateAsync(
        Novel novel,
        Chapter chapter,
        EntityTimelineView view
    )
    {
        var scenes = await _store.GetScenesByChapter(chapter.Id);
        return OntologyHarnessPolicy.Evaluate(
            novel,
            chapter,
            scenes,
            [],
            view,
            [],
            new OntologyHarnessRules(4, 5, true)
        );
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

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var dir in Directory.GetDirectories(source))
        {
            CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
        }
    }
}
