using Avalonia.Threading;
using Core.Agent;
using Core.Data;
using Core.Interactions;
using Core.Shared;
using Core.Stability;
using Core.Tools;
using Desktop.Services;
using Desktop.ViewModels;
using LlmTornado.Code;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ReactiveUI.Primitives;
using Xunit;
using LlmChatMessage = LlmTornado.Chat.ChatMessage;

namespace Desktop.Tests;

/// <summary>
/// 会话切换竞态回归：新建对话清空共享 Agent 后，切回缓存会话必须完整重载。
/// 复现用户报障：打开时冒出「未命名对话」→ 切回原会话 → 新消息不入库 → 编辑重试报
/// 「找不到可重试的用户消息」。
/// </summary>
public sealed class SessionSwitchRaceTests
{
    private static readonly HeadlessUiHost Ui = HeadlessUiHost.Instance;

    [Fact]
    public async Task SwitchBackAfterUntitledConversation_ReloadsCachedSessionAndRestoresAgent()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), $"myth-switch-race-{Guid.NewGuid():N}");
        var novelsRoot = Path.Combine(baseDir, "novels");
        var storeDir = Path.Combine(baseDir, "store");
        var sessionsDir = Path.Combine(novelsRoot, "sessions");
        var todoRoot = Path.Combine(baseDir, "todos");
        Directory.CreateDirectory(novelsRoot);
        Directory.CreateDirectory(storeDir);
        Directory.CreateDirectory(todoRoot);
        try
        {
            var registry = new ToolRegistry();
            var agent = new Agent(registry, null);
            var bridge = new DesktopAgentBridge(agent);
            var novelStore = new FileNovelStore(novelsRoot, storeDir);
            var store = new FileSessionStore(sessionsDir, novelsRoot);
            var todos = new TodoStore();
            var calibrator = new ContextTokenCalibrator();
            var configStore = new ConfigStore(storeDir);
            var hub = new InteractionHub();

            SessionEngine CreateEngine() =>
                new(
                    bridge,
                    store,
                    novelStore,
                    todos,
                    calibrator,
                    configStore,
                    NullLogger.Instance,
                    interactionHub: hub,
                    todoRoot: todoRoot
                );

            var seedEngine = CreateEngine();
            var sessionId = await SeedAsync(seedEngine, agent);
            var session = await store.GetSession(sessionId)
                ?? throw new InvalidOperationException("种子会话未落盘");

            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddSingleton<UserQuestionStore>();
            services.AddSingleton(hub);
            services.AddSingleton(calibrator);
            services.AddSingleton(todos);
            services.AddSingleton(configStore);
            services.AddSingleton<DesktopThemeService>();
            services.AddTransient(_ => new ConversationViewModel(
                bridge,
                CreateEngine(),
                novelStore,
                tools: registry,
                novelsRoot: novelsRoot
            ));
            using var provider = services.BuildServiceProvider();

            Ui.Run(() =>
            {
                var main = new MainWindowViewModel(
                    provider,
                    bridge,
                    store,
                    novelStore,
                    registry,
                    agent,
                    provider.GetRequiredService<IConfiguration>(),
                    new CloudAuthService(),
                    log: NullLogger<MainWindowViewModel>.Instance
                );

                // 1) 打开并缓存会话 A。
                WaitOnUi(main.OpenConversationAsync(session));
                Assert.Equal(sessionId, main.ActiveConversationVm?.CurrentConversationId);
                Assert.Equal(sessionId, agent.SessionId);

                // 2) 新建对话完整落地：出现「未命名对话」，共享 Agent 被 NewSession 清空并换 SessionId。
                main.NewConversationCommand.Execute().Subscribe();
                var untitledId = WaitUntil(
                    () =>
                    {
                        var current = main.ActiveConversationVm?.CurrentConversationId;
                        return
                            current is { Length: > 0 }
                            && current != sessionId
                            && agent.State.Messages.Count == 0
                            && agent.SessionId == current
                            ? current
                            : null;
                    },
                    "新建对话未完成"
                );
                Assert.NotEqual(sessionId, untitledId);

                // 3) 切回缓存会话 A：旧代码只 Activate 不重载，共享 Agent 会被留在未命名会话上；
                //    现在必须完整重载上下文 / SessionId / UI EntryId。
                WaitOnUi(main.OpenConversationAsync(session));
                var active = main.ActiveConversationVm
                    ?? throw new InvalidOperationException("切回后没有活跃对话");
                Assert.Equal(sessionId, active.CurrentConversationId);
                Assert.Equal(sessionId, agent.SessionId);
                Assert.Equal(4, agent.State.Messages.Count);
                var users = active
                    .Messages.Where(m => m.Sender == Desktop.Models.MessageSender.User)
                    .ToList();
                Assert.Equal(2, users.Count);
                Assert.All(users, m => Assert.False(string.IsNullOrEmpty(m.EntryId)));
            });
        }
        finally
        {
            try
            {
                Directory.Delete(baseDir, recursive: true);
            }
            catch
            {
                // 清理失败不影响测试结论
            }
        }
    }

    private static async Task<string> SeedAsync(SessionEngine engine, Agent agent)
    {
        engine.NewSession();
        agent.AppendMessage(new LlmChatMessage(ChatMessageRoles.User, "第一问"));
        agent.AppendMessage(new LlmChatMessage(ChatMessageRoles.Assistant, "第一答"));
        agent.AppendMessage(new LlmChatMessage(ChatMessageRoles.User, "第二问"));
        agent.AppendMessage(new LlmChatMessage(ChatMessageRoles.Assistant, "第二答"));
        Assert.True(await engine.TryPersistNewMessagesAsync());
        return engine.SessionId;
    }

    /// <summary>在当前（headless UI）线程上驱动异步切换任务，同时泵 UI 队列里的续体。</summary>
    private static void WaitOnUi(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Dispatcher.UIThread.RunJobs();
        task.GetAwaiter().GetResult();
    }

    private static string WaitUntil(Func<string?> probe, string failure)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (probe() is { } value)
                return value;
            Thread.Sleep(5);
        }
        Dispatcher.UIThread.RunJobs();
        if (probe() is { } late)
            return late;
        throw new InvalidOperationException(failure);
    }
}
