using System.Text.Json;
using CloudDiagnosis;
using Core.Agent;
using Core.Cloud;
using Core.Data;
using Core.Shared;
using Core.Tools;
using Xunit;

namespace Host.Tests.CloudDiagnosis;

public sealed class AutoEntityCheckHookTests
{
    private const string NovelId = "novel_auto_check";

    private static async Task<(
        AutoEntityCheckHook Hook,
        MockNovelStore Store,
        RecordingTool Setup,
        RecordingTool Outline,
        Agent Agent
    )> NewHookAsync(
        NovelStage stage = NovelStage.Unspecified,
        CloudDiagnosisOptions? options = null
    )
    {
        var store = new MockNovelStore();
        await store.SaveNovel(
            new Novel
            {
                Id = NovelId,
                Title = "自动检查测试",
                AutoDiagnose = true,
                CreationStage = stage,
            }
        );
        store.AddChapters(
            NovelId,
            new Chapter
            {
                Id = "ch_1",
                Title = "第一章",
                Order = 1,
                Content = "正文",
            }
        );

        var agent = new Agent(new ToolRegistry()) { CurrentNovelId = NovelId };
        var tools = new ToolRegistry();
        var setup = new RecordingTool("check_setup");
        var outline = new RecordingTool("review_outline");
        tools.Register(setup, "Test");
        tools.Register(outline, "Test");

        var hook = new AutoEntityCheckHook(
            agent,
            store,
            tools,
            new NoopHarness(),
            options ?? new CloudDiagnosisOptions()
        );
        return (hook, store, setup, outline, agent);
    }

    private static ToolHookContext Context(string toolName, string arguments) =>
        new()
        {
            ToolName = toolName,
            Arguments = arguments,
            Result = new AgentToolResult { Content = [new TextContent("ok")] },
        };

    private static async Task RunAsync(AutoEntityCheckHook hook, string toolName, string arguments)
    {
        var context = Context(toolName, arguments);
        await hook.BeforeToolCallAsync(context, TestContext.Current.CancellationToken);
        await hook.AfterToolCallAsync(context, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task SetupMutation_RunsCheckSetup()
    {
        var (hook, _, setup, outline, agent) = await NewHookAsync();

        await RunAsync(
            hook,
            "manage_character",
            $$"""{"action":"update","novel-id":"{{NovelId}}"}"""
        );

        Assert.Equal(1, setup.CallCount);
        Assert.Equal(0, outline.CallCount);
        var queued = Assert.Single(agent.InjectQueue.DequeueAllEnvelopes());
        var injected = queued.Message;
        Assert.True(
            injected.Content?.Contains("[自动检查] check_setup", StringComparison.Ordinal) == true
        );
        Assert.True(SessionInternalMessages.IsInjectedUserMessage(injected.Content));
        Assert.NotNull(queued.Effect);
        Assert.Equal(Core.Agent.HarnessEffectSource.AutoCheck, queued.Effect!.Source);
        Assert.Equal(Core.Agent.HarnessEffectContinuation.Suppress, queued.Effect.Continuation);
        Assert.Contains("check_setup", queued.Effect.EffectId);
    }

    [Fact]
    public async Task EmptyNovelId_UsesCurrentNovel()
    {
        var (hook, _, setup, outline, _) = await NewHookAsync();

        await RunAsync(hook, "manage_character", """{"action":"update","novel-id":""}""");

        Assert.Equal(1, setup.CallCount);
        Assert.Equal(0, outline.CallCount);
    }

    [Fact]
    public async Task SetupListAction_DoesNotCheck()
    {
        var (hook, _, setup, outline, _) = await NewHookAsync();

        await RunAsync(
            hook,
            "manage_character",
            $$"""{"action":"list","novel-id":"{{NovelId}}"}"""
        );

        Assert.Equal(0, setup.CallCount);
        Assert.Equal(0, outline.CallCount);
    }

    [Fact]
    public async Task CreateOutline_WithoutVolume_RunsBookReview()
    {
        var (hook, _, setup, outline, _) = await NewHookAsync();

        await RunAsync(
            hook,
            "create_outline",
            $$"""{"novel-id":"{{NovelId}}","chapter-titles":["第一章"]}"""
        );

        Assert.Equal(0, setup.CallCount);
        Assert.Equal(1, outline.CallCount);
        Assert.Equal("book", outline.LastArguments!.Value.GetProperty("level").GetString());
    }

    [Fact]
    public async Task EditChapter_RunsChapterReview()
    {
        var (hook, _, setup, outline, _) = await NewHookAsync();

        await RunAsync(
            hook,
            "edit_entities",
            $$"""{"items":[{"entity-type":"chapter","entity-id":"ch_1"}],"novel-id":"{{NovelId}}"}"""
        );

        Assert.Equal(0, setup.CallCount);
        Assert.Equal(1, outline.CallCount);
        Assert.Equal("chapter", outline.LastArguments!.Value.GetProperty("level").GetString());
        Assert.Equal("ch_1", outline.LastArguments!.Value.GetProperty("chapter-id").GetString());
    }

    [Fact]
    public async Task DraftStage_SkipsAutomaticSetupAndOutlineChecks()
    {
        var (hook, _, setup, outline, _) = await NewHookAsync(stage: NovelStage.Draft);

        await RunAsync(
            hook,
            "manage_character",
            $$"""{"action":"update","novel-id":"{{NovelId}}"}"""
        );
        await RunAsync(
            hook,
            "create_outline",
            $$"""{"novel-id":"{{NovelId}}","chapter-titles":["第一章"]}"""
        );

        Assert.Equal(0, setup.CallCount);
        Assert.Equal(0, outline.CallCount);
    }

    [Fact]
    public async Task SetupStage_AllowsSetupCheck_ButSkipsOutlineCheck()
    {
        var (hook, _, setup, outline, _) = await NewHookAsync(stage: NovelStage.Setup);

        await RunAsync(
            hook,
            "manage_character",
            $$"""{"action":"update","novel-id":"{{NovelId}}"}"""
        );
        await RunAsync(
            hook,
            "create_outline",
            $$"""{"novel-id":"{{NovelId}}","chapter-titles":["第一章"]}"""
        );

        Assert.Equal(1, setup.CallCount);
        Assert.Equal(0, outline.CallCount);
    }

    [Fact]
    public async Task RepeatedMutation_IsDebounced()
    {
        var (hook, _, setup, _, _) = await NewHookAsync(
            options: new CloudDiagnosisOptions
            {
                AutoCheckDebounceSeconds = 60,
                AutoCheckMaxPerSession = 100,
            }
        );

        await RunAsync(
            hook,
            "manage_character",
            $$"""{"action":"update","novel-id":"{{NovelId}}"}"""
        );
        await RunAsync(
            hook,
            "manage_character",
            $$"""{"action":"update","novel-id":"{{NovelId}}"}"""
        );

        Assert.Equal(1, setup.CallCount);
    }

    [Fact]
    public async Task SessionBudget_StopsFurtherAutoChecks()
    {
        var (hook, _, setup, _, _) = await NewHookAsync(
            options: new CloudDiagnosisOptions
            {
                AutoCheckDebounceSeconds = 0,
                AutoCheckMaxPerSession = 1,
            }
        );

        await RunAsync(
            hook,
            "manage_character",
            $$"""{"action":"update","novel-id":"{{NovelId}}"}"""
        );
        await RunAsync(
            hook,
            "manage_character",
            $$"""{"action":"update","novel-id":"{{NovelId}}"}"""
        );

        Assert.Equal(1, setup.CallCount);
    }

    [Fact]
    public async Task CheckTool_DoesNotRecurse()
    {
        var (hook, _, setup, outline, _) = await NewHookAsync();

        await RunAsync(hook, "check_setup", $$"""{"novel-id":"{{NovelId}}"}""");

        Assert.Equal(0, setup.CallCount);
        Assert.Equal(0, outline.CallCount);
    }

    private sealed class RecordingTool(string name) : AgentTool
    {
        public int CallCount { get; private set; }
        public JsonElement? LastArguments { get; private set; }

        public override string Name => name;
        public override string Label => name;
        public override string Description => name;
        public override JsonElement? Parameters { get; } =
            JsonSerializer.Deserialize<JsonElement>("""{"type":"object"}""");

        public override Task<AgentToolResult> ExecuteAsync(
            string toolCallId,
            JsonElement args,
            CancellationToken ct,
            IProgress<AgentToolResult>? onUpdate = null
        )
        {
            CallCount++;
            LastArguments = args.Clone();
            return Task.FromResult(
                new AgentToolResult { Content = [new TextContent($"{name} ok")] }
            );
        }
    }

    private sealed class NoopHarness : IFictionHarnessClient
    {
        public Task<HarnessResult> ExecuteAsync(
            HarnessRequest request,
            string idempotencyKey,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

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
