using System.Collections.Concurrent;
using CloudDiagnosis;
using Core;
using Core.Agent;
using Core.Cloud;
using Core.Data;
using Core.Data.Migrations;
using Core.Forecast;
using Core.Infrastructure;
using Core.Interactions;
using Core.Plugins;
using Core.Shared;
using Core.Stability;
using Core.Tools;
using Core.Vector;
using LlmTornado;
using LlmTornado.Code;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using AgentLifecycleWiring = global::StabilityHarness.AgentLifecycleWiring;
using AgentProfile = global::StabilityHarness.AgentProfile;
using LlmChatMessage = LlmTornado.Chat.ChatMessage;

namespace Host;

/// <summary>
/// 应用程序引导器：配置 DI 容器、数据库、向量存储、插件加载和 Agent 配置。
/// 从 Program.cs 中分离，保持入口点简洁。
/// </summary>
public static class HostBootstrapper
{
    /// <summary>
    /// 初始化应用程序的所有服务。
    /// </summary>
    /// <param name="config">配置对象</param>
    /// <param name="novelId">小说 ID（可选）</param>
    /// <param name="sessionId">会话 ID（可选）</param>
    /// <param name="useDebug">是否使用调试模式</param>
    /// <param name="useMock">是否使用 Mock 模式</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>Agent、工具注册表、小说存储、会话存储、问题存储、配置存储、插件加载器、检索内核、云端吊销事件总线、TUI 云端连接门面、云端诊断调度器（宿主退出结算用）、harness 客户端、小说同步服务、用量客户端的元组</returns>
    public static async Task<(
        Agent Agent,
        ToolRegistry Registry,
        FileNovelStore Store,
        FileSessionStore SessionStore,
        UserQuestionStore QuestionStore,
        InteractionHub InteractionHub,
        TodoStore TodoStore,
        ConfigStore ConfigStore,
        PluginLoader PluginLoader,
        ContextModeSwitcher ContextModeSwitcher,
        RetrievalKernel? RetrievalKernel,
        ClientPlatform.CloudAuthInvalidationBus CloudAuthBus,
        Tui.Services.CloudConnectionService CloudConnection,
        ILogger<Tui.TuiApp> TuiLogger,
        CloudDiagnosis.DiagnosisScheduler? CloudScheduler,
        Core.Cloud.IFictionHarnessClient? CloudHarness,
        ClientPlatform.CloudNovelSyncService? NovelSync,
        ClientPlatform.UsageRestClient? CloudUsage,
        ClientPlatform.GenreCatalogService GenreCatalog,
        Channels.WeChat.WeChatChannelService WeChat,
        ILoggerFactory LoggerFactory
    )> InitializeAsync(
        IConfiguration config,
        string? novelId,
        string? sessionId,
        bool useDebug,
        bool useMock,
        CancellationToken ct,
        string? explicitNovelsPath = null
    )
    {
        // ── 日志配置（Core 共用：滚动文件 + 凭据脱敏）──
        var serilogLogger = CoreServiceExtensions.CreateFileLogger(
            MythologyPaths.GetMythologyDir()
        );

        // ── 存储路径：项目目录工作区（与 Desktop 共用 Core 解析链 + workspaces.json 清单）──
        var workspace = NovelWorkspace.Open(config, explicitNovelsPath);
        var novelsRoot = workspace.ActiveRoot;
        var mythologyDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".mythology"
        );

        // ── 数据迁移（优先于所有服务构建） ──
        var migrationLogger = new LoggerFactory()
            .AddSerilog(serilogLogger)
            .CreateLogger<MigrationRunner>();
        await new MigrationRunner(mythologyDir, novelsRoot, migrationLogger).RunAsync(ct);

        // ── DI 容器注册 ──
        var services = new ServiceCollection();
        services.AddSingleton(config);
        services.AddLogging(builder => builder.AddSerilog(serilogLogger, dispose: true));
        // 云端基础设施实例先于注册创建：云端 embedding 客户端在容器构建前构造，
        // 必须与容器内消费者共享同一吊销总线 / 凭据存储实例。
        var cloudInvalidationBus = new ClientPlatform.CloudAuthInvalidationBus();
        var cloudSessionStore = new ClientPlatform.CloudSessionStore(mythologyDir);
        RegisterStores(
            services,
            workspace,
            mythologyDir,
            config[ConfigurationKeys.StoreMode],
            cloudSessionStore,
            cloudInvalidationBus
        );

        // ── LLM 提供商配置（appsettings → 环境变量，启动期初始 API） ──
        var (tornadoApi, llmModel) = ConfigureLlm(config, useDebug);

        // ── config.yaml 覆盖：用户在 TUI 设置中保存的 Provider/Embedding 优先 ──
        var bootConfigStore = new ConfigStore(mythologyDir);
        ConfigData? savedConfig = null;
        try
        {
            savedConfig = bootConfigStore.Load();
        }
        catch
        {
            // config.yaml 不存在或损坏时回退到 appsettings 的 tornadoApi
        }
        if (
            savedConfig is { } cfg
            && cfg.Providers.ApiKeys.Exists(k => !string.IsNullOrEmpty(k.ApiKey))
        )
        {
            var (savedApi, savedModel, _) = LlmApiFactory.CreateFromProviderConfig(cfg.Providers);
            tornadoApi = savedApi;
            llmModel = savedModel;
        }
        TornadoApi? embeddingApi = null;
        string? savedEmbeddingModel = null;
        if (savedConfig?.Embedding is { ApiKeys.Count: > 0 } emb)
        {
            var (embApi, embModel, _) = LlmApiFactory.CreateFromEmbeddingConfig(emb);
            embeddingApi = embApi;
            savedEmbeddingModel = embModel;
        }
        else if (!string.IsNullOrWhiteSpace(savedConfig?.Embedding?.Model))
        {
            savedEmbeddingModel = savedConfig.Embedding.Model;
        }
        // 注意：Model 为空 = 未配置 embedding（纯 BM25/FTS，不发起任何远程调用）。
        // 不能把 DefaultModel（占位默认 text-embedding-3-small）当作已配置——否则未配置
        // 用户也会对聊天连接器发 embedding 请求，远端无此模型时每次启动拖爆 15s 同步预算。

        // ── 云端 embedding（显式 opt-in：config.yaml Embedding.Provider = "cloud"）──
        IEmbeddingService? cloudEmbedding = null;
        if (
            string.Equals(
                savedConfig?.Embedding.Provider,
                "cloud",
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            cloudEmbedding = new ClientPlatform.CloudEmbeddingClient(
                ClientPlatform.CloudEndpoints.ResolveCloudBaseUrl(),
                () => cloudSessionStore.Load()?.ApiKey,
                invalidationBus: cloudInvalidationBus,
                logger: new LoggerFactory()
                    .AddSerilog(serilogLogger)
                    .CreateLogger<ClientPlatform.CloudEmbeddingClient>()
            );
            if (useDebug)
                Console.WriteLine("[Debug] Embedding: 云端 /v1/embedding（provider=cloud）");
        }

        // ── 本地判定模型（System One / d1-omni；可选，默认关闭，不启用时零请求）──
        var systemOneClient = new Core.Inference.SystemOneClient(
            savedConfig?.SystemOne ?? new SystemOneConfig()
        );
        services.AddSingleton<Core.Inference.ISystemOneClient>(systemOneClient);
        if (useDebug && systemOneClient.Enabled)
            Console.WriteLine($"[Debug] System One: {systemOneClient.Options.BaseUrl}");

        // ── Embedding / Vector / 检索内核 ──
        var (embeddingService, retrievalStore, retrievalKernel) = await ConfigureRetrievalAsync(
            config,
            services,
            mythologyDir,
            useDebug,
            tornadoApi,
            embeddingApi,
            savedEmbeddingModel,
            cloudEmbedding,
            systemOneClient,
            ct
        );

        // ── Agent 注册到 DI ──
        services.AddSingleton<Agent>(sp =>
        {
            var registry = sp.GetRequiredService<ToolRegistry>();
            return new Agent(registry, tornadoApi);
        });

        // ── 单次 BuildServiceProvider，避免单例撕裂 ──
        var provider = services.BuildServiceProvider();

        // ── 核心服务解析 ──
        var store = provider.GetRequiredService<FileNovelStore>();
        var semantic = provider.GetService<NovelSemanticService>()
            ?? new NovelSemanticService(workspace);
        var questionStore = provider.GetRequiredService<UserQuestionStore>();
        var interactionHub = provider.GetRequiredService<InteractionHub>();
        var agent = provider.GetRequiredService<Agent>();
        agent.InteractionHub = interactionHub;
        var registry = provider.GetRequiredService<ToolRegistry>();
        var todoStore = provider.GetRequiredService<TodoStore>();

        // ── 插件加载 ──
        var pluginLoader = CoreServiceExtensions.LoadPlugins(provider, config, useDebug);
        agent.SetTools(registry.GetAll());

        // ── Tool Search 基础设施（Core 共用装配：延迟名单 / tool_search / 外部 MCP）──
        var toolInjector = await CoreToolSet.SetupToolSearchAsync(
            registry,
            agent,
            pluginLoader,
            embeddingService,
            config,
            provider.GetRequiredService<ConfigStore>(),
            provider.GetRequiredService<ILoggerFactory>(),
            useDebug,
            ct
        );

        // ── 上下文管理模式热切换（compact ↔ continuation）──
        var contextModeSwitcher = new ContextModeSwitcher(
            registry,
            agent,
            provider.GetRequiredService<ConfigStore>(),
            toolInjector,
            ContextModeSwitcher.Find(pluginLoader)
        );

        // ── 稳定性监控 + Agent 配置 ──
        ConfigureAgentStability(agent, provider, mythologyDir, sessionId);
        var cloudHarness = provider.GetService<Core.Cloud.IFictionHarnessClient>(); // CHANGE_10 §4.3
        var novelSync = provider.GetService<ClientPlatform.CloudNovelSyncService>(); // cloud-novel-sync v3
        var cloudUsage = provider.GetService<ClientPlatform.UsageRestClient>(); // :cloud status 积分余量
        var weChat = provider.GetRequiredService<Channels.WeChat.WeChatChannelService>(); // 微信通道（单例）
        var loggerFactory = provider.GetRequiredService<ILoggerFactory>(); // TuiApp 构造微信桥接需要
        var cloudScheduler = ConfigureAgentHooks(
            agent,
            store,
            retrievalKernel,
            provider,
            config,
            questionStore,
            interactionHub,
            Path.Combine(mythologyDir, "vectors.db")
        );
        ConfigureAgentAuditLoop(agent, provider, semantic);

        // ── 基本参数 ──
        agent.SetSystemPrompt(config[ConfigurationKeys.AgentSystemPrompt] ?? "");
        agent.SetModelName(llmModel);
        agent.SetThinkingLevel(config[ConfigurationKeys.AgentThinkingLevel] ?? "medium");

        // ── 检索索引增量同步（后台；不阻塞 TUI 启动） ──
        await CoreServiceExtensions.StartRetrievalIndexSyncInBackground(provider, ct);

        var sessionStore = provider.GetRequiredService<FileSessionStore>();
        var configStore = provider.GetRequiredService<ConfigStore>();
        var cloudAuthBus = provider.GetRequiredService<ClientPlatform.CloudAuthInvalidationBus>();
        var cloudConnection = provider.GetRequiredService<Tui.Services.CloudConnectionService>();
        var tuiLogger = provider.GetRequiredService<ILogger<Tui.TuiApp>>();

        // ── Core 工具组：decompress + Agent 记忆域 + 用户记忆域 + 风格推断 ──
        // 必须在插件加载之后注册，且注册完成后重建一次工具搜索索引（否则延迟工具搜不到）。
        CoreToolSet.RegisterCoreTools(
            registry,
            agent,
            sessionStore,
            retrievalKernel,
            provider.GetRequiredService<INovelStore>()
        );
        await toolInjector.RebuildIndexAsync(ct);

        // ── B3: ref 稳定——从 LlmChatMessage.NativeObject 提取 EntryId（TuiApp 透传）──
        // Core 不依赖 NativeObject 字段，只依赖 Func 委托；TuiApp 负责写入（MapDbMessageToChatMessage）。
        agent.EntryIdProvider = msg => msg.NativeObject as string;

        var genreCatalog = provider.GetRequiredService<ClientPlatform.GenreCatalogService>();

        return (
            agent,
            registry,
            store,
            sessionStore,
            questionStore,
            interactionHub,
            todoStore,
            configStore,
            pluginLoader,
            contextModeSwitcher,
            retrievalKernel,
            cloudAuthBus,
            cloudConnection,
            tuiLogger,
            cloudScheduler,
            cloudHarness,
            novelSync,
            cloudUsage,
            genreCatalog,
            weChat,
            loggerFactory
        );
    }

    // ══════════════════════════════════════════════════════════
    //  子步骤：日志
    // ══════════════════════════════════════════════════════════

    // ══════════════════════════════════════════════════════════
    //  子步骤：DI 存储
    // ══════════════════════════════════════════════════════════

    /// <summary>
    /// 注册数据存储（委托 Core 共享注册）+ TUI 入口特有的云端客户端 / 微信通道 / 账本。
    /// </summary>
    /// <param name="services">DI 服务集合。</param>
    /// <param name="workspace">小说项目目录工作区（读取 = 清单并集，写入 = ActiveRoot）。</param>
    /// <param name="mythologyDir">~/.mythology 目录。</param>
    /// <param name="storeMode">Data:StoreMode 灰度开关。</param>
    /// <param name="cloudSessionStore">云端凭据存储实例（由 InitializeAsync 创建，与容器外消费者共享）。</param>
    /// <param name="cloudInvalidationBus">云端吊销事件总线实例（同上，云端 embedding 客户端经它送达 401/403）。</param>
    internal static void RegisterStores(
        ServiceCollection services,
        NovelWorkspace workspace,
        string mythologyDir,
        string? storeMode,
        ClientPlatform.CloudSessionStore cloudSessionStore,
        ClientPlatform.CloudAuthInvalidationBus cloudInvalidationBus
    )
    {
        // Core 共享注册：ConfigStore / FileNovelStore（含 NovelSemanticService + StoreMode）/
        // FileSessionStore / PluginStore / ToolRegistry / TodoStore / UserQuestionStore / InteractionHub。
        CoreServiceExtensions.RegisterStores(services, workspace, mythologyDir, storeMode);

        // ── 双速自进化账本（单账本折叠架构）：append-only ledger.jsonl 的唯一运行时单例，
        //    写作钩子（结算/注入）与 get_writing_stats(tactics) 共用同一实例。──
        services.AddSingleton(_ => new TacticLedger(mythologyDir));

        // ── C4 收口：IHttpClientFactory 统一管理云端 HTTP 连接（handler 池化 + DNS 轮换）──
        services.AddHttpClient();

        // ── 数据面命名客户端：官方 Microsoft.Extensions.Http.Resilience 重试流水线 ──
        // 只重试 429/502/503/504 + HttpRequestException（500 直接上抛），优先 Retry-After（≤30s），
        // 否则 500ms 指数退避（封顶 4s）+ 20% jitter；1 原始 + 2 重试。不设总/尝试超时，避免掐断
        // SSE 长连接（HttpFictionHarnessClient / DeviceAuthorizationClient 流式路径共享本客户端）。
        services
            .AddHttpClient("MythologyCloud")
            .AddResilienceHandler("mythology-cloud", static b =>
                ClientPlatform.CloudHttpResilience.ConfigureRetry(b)
            );

        // ── 登录/探活命名客户端：OAuth/设备码一次性凭证交换非幂等，不重试（文章：只重试幂等操作）──
        services.AddHttpClient("MythologyAuth");

        // ── §13.6 云端吊销事件总线（DI 单例）：云端客户端 Raise，TUI 认证门面订阅 ──
        // 实例由 InitializeAsync 创建后传入：云端 embedding 客户端在 DI 容器构建前构造，
        // 与容器内消费者共享同一实例，401/403 才能送达认证门面。
        services.AddSingleton(cloudInvalidationBus);

        // ── 云端凭据存储 + TUI 连接门面（DI 单例，与客户端共享同一容器）──
        // mythologyDir 与 ConfigStore/FileSessionStore 等一致（~/.mythology）；store 负责
        // Windows DPAPI 加密/解密 cloud-session.json，客户端一律经 Load() 取 key，禁止明文解析。
        services.AddSingleton(cloudSessionStore);
        services.AddSingleton<Tui.Services.CloudConnectionService>();
        // 能力目录缓存（探活成功写入 last-known-good 快照；诊断调度按服务端声明组装请求）。
        // CloudConnectionService 由容器按类型构造 → 自动注入本单例。
        services.AddSingleton<ClientPlatform.CloudCapabilityCatalogStore>();

        // ── 微信通道（DI 单例）：凭证与状态在 <mythologyDir>/wechat/，ownerLabel 用于诊断与锁归属。
        // 不注册 IHostedService：TUI 没有 IHost 概念，通道由 TuiApp 构造时接管（见 TuiApp 构造函数）。
        services.AddSingleton(sp => new Channels.WeChat.WeChatChannelService(
            Path.Combine(mythologyDir, "wechat"),
            "tui",
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<ILoggerFactory>()
        ));

        // ── 云端检索（Retrieval REST 客户端）──
        // 端点：共享收口 CloudEndpoints.ResolveCloudBaseUrl()（MYTHOLOGY_CLOUD_URL，默认生产地址 https://api.mythology.work，
        // 与 Desktop 统一），与 TUI :cloud 命令一致。
        // API Key：每次调用从 DI 单例 CloudSessionStore 动态读取（登录/登出后自动刷新），
        // 经 Load() 解密（Windows 上文件为 DPAPI 密文），禁止直接解析明文。
        services.AddSingleton<ClientPlatform.RetrievalRestClient>(sp =>
        {
            var store = sp.GetRequiredService<ClientPlatform.CloudSessionStore>();
            var baseUrl = ClientPlatform.CloudEndpoints.ResolveCloudBaseUrl();
            return new ClientPlatform.RetrievalRestClient(
                baseUrl,
                () => store.Load()?.ApiKey,
                http: sp.GetRequiredService<IHttpClientFactory>().CreateClient("MythologyCloud"),
                invalidationBus: sp.GetRequiredService<ClientPlatform.CloudAuthInvalidationBus>(),
                logger: sp.GetService<ILogger<ClientPlatform.RetrievalRestClient>>()
            );
        });

        // ── 云端素材知识库（KnowledgeRestClient：knowledge.search/browse/categories/document）──
        // 与检索 REST 同款：动态 Key（DI 单例 CloudSessionStore）+ 共享吊销总线 + 命名客户端。
        services.AddSingleton<ClientPlatform.KnowledgeRestClient>(sp =>
        {
            var store = sp.GetRequiredService<ClientPlatform.CloudSessionStore>();
            return new ClientPlatform.KnowledgeRestClient(
                ClientPlatform.CloudEndpoints.ResolveCloudBaseUrl(),
                () => store.Load()?.ApiKey,
                http: sp.GetRequiredService<IHttpClientFactory>().CreateClient("MythologyCloud"),
                invalidationBus: sp.GetRequiredService<ClientPlatform.CloudAuthInvalidationBus>(),
                logger: sp.GetService<ILogger<ClientPlatform.KnowledgeRestClient>>()
            );
        });

        // ── 云端爬取任务（CrawlRestClient：提交/快照/取消，Idempotency-Key 必填）──
        services.AddSingleton<ClientPlatform.CrawlRestClient>(sp =>
        {
            var store = sp.GetRequiredService<ClientPlatform.CloudSessionStore>();
            return new ClientPlatform.CrawlRestClient(
                ClientPlatform.CloudEndpoints.ResolveCloudBaseUrl(),
                () => store.Load()?.ApiKey,
                http: sp.GetRequiredService<IHttpClientFactory>().CreateClient("MythologyCloud"),
                invalidationBus: sp.GetRequiredService<ClientPlatform.CloudAuthInvalidationBus>(),
                logger: sp.GetService<ILogger<ClientPlatform.CrawlRestClient>>()
            );
        });

        // ── 云端用量（UsageRestClient：:cloud status 积分余量 + 账本，零价查询）──
        // 与检索/知识库/爬取同款：动态 Key（DI 单例 CloudSessionStore）+ 共享吊销总线 + 命名客户端。
        services.AddSingleton<ClientPlatform.UsageRestClient>(sp =>
        {
            var store = sp.GetRequiredService<ClientPlatform.CloudSessionStore>();
            return new ClientPlatform.UsageRestClient(
                ClientPlatform.CloudEndpoints.ResolveCloudBaseUrl(),
                () => store.Load()?.ApiKey,
                http: sp.GetRequiredService<IHttpClientFactory>().CreateClient("MythologyCloud"),
                invalidationBus: sp.GetRequiredService<ClientPlatform.CloudAuthInvalidationBus>(),
                logger: sp.GetService<ILogger<ClientPlatform.UsageRestClient>>()
            );
        });

        // ── 云端创作题材目录（GenreCatalogRestClient：GET /v1/fiction/genres，零价）──
        // 与 Desktop 共用 ClientPlatform.GenreCatalogService：缓存优先，后台刷新云端；
        // TUI 的新建项目与小说信息编辑都从这里取同一份父子题材树。
        services.AddSingleton<ClientPlatform.GenreCatalogRestClient>(sp =>
        {
            var store = sp.GetRequiredService<ClientPlatform.CloudSessionStore>();
            return new ClientPlatform.GenreCatalogRestClient(
                ClientPlatform.CloudEndpoints.ResolveCloudBaseUrl(),
                () => store.Load()?.ApiKey,
                http: sp.GetRequiredService<IHttpClientFactory>().CreateClient("MythologyCloud"),
                invalidationBus: sp.GetRequiredService<ClientPlatform.CloudAuthInvalidationBus>(),
                logger: sp.GetService<ILogger<ClientPlatform.GenreCatalogRestClient>>()
            );
        });
        services.AddSingleton<ClientPlatform.GenreCatalogService>(sp =>
            new(
                sp.GetRequiredService<ClientPlatform.GenreCatalogRestClient>(),
                Path.Combine(mythologyDir, "genre-catalog.yaml"),
                sp.GetService<ILogger<ClientPlatform.GenreCatalogService>>()
            )
        );

        // ── 云端小说同步（cloud-novel-sync v3：:cloud sync / :cloud sync all / :cloud pull）──
        // 端点：共享收口 CloudEndpoints.ResolveCloudBaseUrl() + /v1/sync（与 :cloud 命令一致）。
        // API Key 每次调用从 DI 单例 CloudSessionStore 动态读取；novel-sync 状态文件在 mythologyDir 下。
        services.AddSingleton<ClientPlatform.ICloudNovelSyncClient>(
            sp => new ClientPlatform.CloudNovelSyncClient(
                sp.GetRequiredService<IHttpClientFactory>().CreateClient("MythologyCloud"),
                () => sp.GetRequiredService<ClientPlatform.CloudSessionStore>().Load()?.ApiKey,
                ClientPlatform.CloudEndpoints.ResolveCloudBaseUrl(),
                invalidationBus: sp.GetRequiredService<ClientPlatform.CloudAuthInvalidationBus>(),
                logger: sp.GetService<ILogger<ClientPlatform.CloudNovelSyncClient>>()
            )
        );
        services.AddSingleton(sp => new ClientPlatform.CloudNovelSyncService(
            sp.GetRequiredService<ClientPlatform.ICloudNovelSyncClient>(),
            new ClientPlatform.CloudSyncStateStore(mythologyDir),
            workspace,
            mythologyDir,
            logger: sp.GetService<ILogger<ClientPlatform.CloudNovelSyncService>>()
        ));

        // ── 云端分析 Harness（IFictionHarnessClient）──
        // 端点：共享收口 CloudEndpoints.ResolveCloudBaseUrl() + /v1/agent/runs（与 :cloud 命令一致）。
        // API Key 每次调用从 DI 单例 CloudSessionStore 动态读取（登录/登出后自动刷新）。
        services.AddSingleton<IFictionHarnessClient>(sp =>
        {
            var store = sp.GetRequiredService<ClientPlatform.CloudSessionStore>();
            var baseUrl = ClientPlatform.CloudEndpoints.ResolveCloudBaseUrl();
            return new ClientPlatform.HttpFictionHarnessClient(
                sp.GetRequiredService<IHttpClientFactory>().CreateClient("MythologyCloud"),
                () => store.Load()?.ApiKey,
                baseUrl,
                invalidationBus: sp.GetRequiredService<ClientPlatform.CloudAuthInvalidationBus>(),
                logger: sp.GetService<ILogger<ClientPlatform.HttpFictionHarnessClient>>()
            );
        });
    }

    // ══════════════════════════════════════════════════════════
    //  子步骤：LLM 提供商
    // ══════════════════════════════════════════════════════════

    /// <summary>
    /// 配置 LLM 提供商：从配置文件和环境变量读取 API Key，创建 TornadoApi 实例。
    /// </summary>
    /// <param name="config">配置对象。</param>
    /// <param name="useDebug">是否输出调试日志。</param>
    /// <returns>TornadoApi 实例和默认模型名称。</returns>
    private static (TornadoApi? Api, string Model) ConfigureLlm(
        IConfiguration config,
        bool useDebug
    )
    {
        var llmProvider = config[ConfigurationKeys.LlmProvider]?.ToLowerInvariant();
        var llmModel = config[ConfigurationKeys.LlmModel] ?? "gpt-4o-mini";
        var apiKeyEnv = ResolveKey(config[ConfigurationKeys.LlmApiKey]) ?? "";

        // 遍历所有支持 LLM 的提供商定义，读取其 API Key
        var providerKeys = new Dictionary<string, string?>();
        foreach (var def in ProviderDefinition.All.Where(d => d.LlmProvider is not null))
        {
            var pascalKey = char.ToUpperInvariant(def.ConfigKey[0]) + def.ConfigKey[1..];
            var configKey = $"LLM:Providers:{pascalKey}:ApiKey";
            providerKeys[def.ConfigKey] = ResolveKey(config[configKey]);
        }

        // 旧格式兼容：LLM:ApiKey 作为全局 key，当该提供商无独立 key 时回退使用
        if (!string.IsNullOrEmpty(apiKeyEnv) && llmProvider is not null and not "mock")
        {
            if (string.IsNullOrEmpty(providerKeys.GetValueOrDefault(llmProvider)))
                providerKeys[llmProvider] = apiKeyEnv;
        }

        var authentications = new List<ProviderAuthentication>();
        foreach (var (name, key) in providerKeys)
        {
            if (string.IsNullOrEmpty(key))
                continue;
            var def = ProviderDefinition.FindByConfigKey(name);
            if (def.LlmProvider is not null)
                authentications.Add(new ProviderAuthentication(def.LlmProvider.Value, key));
        }

        TornadoApi? tornadoApi = null;

        if (authentications.Count > 0)
        {
            // 多提供商模式：按模型名自动路由
            tornadoApi = LlmProvider.CreateApi(authentications);
            LlmProvider.DebugMode = useDebug;
            if (useDebug)
            {
                var providerNames = string.Join(", ", authentications.Select(a => a.Provider));
                Console.WriteLine($"[Debug] LLM: {providerNames}/{llmModel}");
            }
        }
        else if (!string.IsNullOrEmpty(apiKeyEnv) && llmProvider is not null and not "mock")
        {
            // 单提供商回退：仅配置了全局 LLM:ApiKey
            var def = ProviderDefinition.FindByConfigKey(llmProvider);
            var providerEnum = def.LlmProvider ?? LLmProviders.OpenAi;
            tornadoApi = LlmProvider.CreateApi(providerEnum, apiKeyEnv);
            LlmProvider.DebugMode = useDebug;
            if (useDebug)
                Console.WriteLine($"[Debug] LLM: {llmProvider}/{llmModel}");
        }
        else if (llmProvider != "mock")
        {
            // 无 API Key 警告（mock 模式除外）
            Console.WriteLine("[Warning] 未配置 LLM API Key，Agent 将无法调用 LLM");
        }

        return (tornadoApi, llmModel);
    }

    // ══════════════════════════════════════════════════════════
    //  子步骤：Embedding / 检索内核
    // ══════════════════════════════════════════════════════════

    /// <summary>
    /// 配置 Embedding 服务、向量存储、检索内核和用户记忆存储。
    /// 初始化失败时回退到 DummyEmbeddingService / InMemoryRetrievalStore。
    /// </summary>
    /// <param name="config">配置对象。</param>
    /// <param name="services">DI 服务集合（注册单例）。</param>
    /// <param name="mythologyDir">~/.mythology 目录。</param>
    /// <param name="useDebug">是否输出调试日志。</param>
    /// <param name="tornadoApi">TornadoApi 实例（已被 config.yaml 覆盖过 provider）。</param>
    /// <param name="savedEmbeddingModel">从 config.yaml 读取的 embedding 模型名（可为 null）。</param>
    /// <param name="cloudEmbedding">云端 embedding 客户端（Embedding.Provider="cloud" 时非 null，优先级最高）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>Embedding 服务、检索存储和检索内核。</returns>
    private static async Task<(
        IEmbeddingService EmbeddingService,
        IRetrievalStore RetrievalStore,
        RetrievalKernel? RetrievalKernel
    )> ConfigureRetrievalAsync(
        IConfiguration config,
        ServiceCollection services,
        string mythologyDir,
        bool useDebug,
        TornadoApi? tornadoApi,
        TornadoApi? embeddingApi,
        string? savedEmbeddingModel,
        IEmbeddingService? cloudEmbedding,
        Core.Inference.ISystemOneClient? systemOne,
        CancellationToken ct
    )
    {
        var vectorDbPath = Path.Combine(mythologyDir, "vectors.db");
        // 向量维度固定为 VectorDefaults.Dimension（1024，与主流 embedding 模型对齐）——
        // 不启动探测：那是启动链路上的远程调用，云端不可达时会把入口拖到提供商超时。
        // 模型维度不一致会在真实索引时显式失败并记录日志。
        const int effectiveDimension = VectorDefaults.Dimension;

        // ── Embedding 服务 ──
        // 显式 opt-in：仅当用户配置了 embedding 模型名（config.yaml Embedding.Model，
        // appsettings Embedding:Model 作回退）才走远程 embedding，且复用聊天 Provider 的
        // BaseUrl/API Key；未配置时用 DummyEmbeddingService（纯 BM25/FTS），不发任何远程请求。
        IEmbeddingService embeddingService;
        var embeddingModel = !string.IsNullOrWhiteSpace(savedEmbeddingModel)
            ? savedEmbeddingModel
            : config[ConfigurationKeys.EmbeddingModel];

        if (cloudEmbedding is not null)
        {
            // 显式 opt-in 优先：config.yaml Embedding.Provider = "cloud"（初始化时已构造并打印调试行）。
            embeddingService = cloudEmbedding;
        }
        else if (embeddingApi is not null && !string.IsNullOrWhiteSpace(embeddingModel))
        {
            embeddingService = new EmbeddingService(embeddingApi, embeddingModel);
            if (useDebug)
                Console.WriteLine($"[Debug] Embedding: LlmTornado ({embeddingModel})");
        }
        else if (tornadoApi is not null && !string.IsNullOrWhiteSpace(embeddingModel))
        {
            embeddingService = new EmbeddingService(tornadoApi, embeddingModel);
            if (useDebug)
                Console.WriteLine($"[Debug] Embedding: 回退到聊天连接器 ({embeddingModel})");
        }
        else
        {
            embeddingService = new DummyEmbeddingService();
            if (useDebug)
                Console.WriteLine(
                    "[Debug] Embedding: 未配置模型（设置 → Embedding），降级为 DummyEmbeddingService（纯 BM25/FTS）"
                );
        }

        // ── 检索存储（SQLite 优先，失败回退内存） ──
        IRetrievalStore retrievalStore;
        try
        {
            var sqliteRetrievalStore = new SqliteRetrievalStore(vectorDbPath, effectiveDimension);
            await sqliteRetrievalStore.InitializeAsync(ct);
            retrievalStore = sqliteRetrievalStore;
            if (useDebug)
                Console.WriteLine($"[Debug] 检索内核: SQLite ({vectorDbPath})");
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync(
                $"警告: 检索内核初始化失败 ({ex.Message})，使用内存回退存储"
            );
            retrievalStore = new InMemoryRetrievalStore();
        }
        services.AddSingleton(retrievalStore);
        services.AddSingleton(new DocumentBuilder());

        // ── Agent 记忆存储 ──
        // 注入 embeddingService 让 AgentMemoryStore 使用与 SqliteRetrievalStore 同一来源的，
        // 而不是各自默认 HashEmbedder（2024-05 回归修复）。
        AgentMemoryStore? agentMemoryStore = null;
        try
        {
            var agentMemory = new AgentMemoryStore(
                vectorDbPath,
                effectiveDimension,
                embeddingService: embeddingService,
                systemOne: systemOne
            );
            await agentMemory.InitializeAsync(ct);
            agentMemoryStore = agentMemory;
            if (useDebug)
                Console.WriteLine($"[Debug] Agent 记忆存储: SQLite ({vectorDbPath})");
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync(
                $"警告: Agent 记忆存储初始化失败 ({ex.Message})，agent 记忆功能不可用"
            );
        }
        if (agentMemoryStore is not null)
            services.AddSingleton(agentMemoryStore);

        var retrievalKernel = new RetrievalKernel(
            retrievalStore,
            embeddingService,
            agentMemoryStore: agentMemoryStore,
            systemOne: systemOne
        );
        services.AddSingleton(retrievalKernel);

        return (embeddingService, retrievalStore, retrievalKernel);
    }

    // ══════════════════════════════════════════════════════════
    //  子步骤：稳定性监控 + Agent 基础配置
    // ══════════════════════════════════════════════════════════

    /// <summary>
    /// 配置 Agent 的稳定性监控（GrowthRatioGuard / VSA / RGDecimator）与生命周期接线。
    /// 稳定性阈值全部由 <see cref="AgentProfile"/> 从 ModelContextProfile 动态计算；
    /// 诊断与 Todo 快照由 <see cref="AgentLifecycleWiring"/> 统一装配（两个宿主同款）。
    /// </summary>
    /// <param name="agent">Agent 实例。</param>
    /// <param name="provider">DI 服务提供者。</param>
    /// <param name="mythologyDir">~/.mythology 目录（Todo 快照路径）。</param>
    /// <param name="sessionId">会话 ID。</param>
    private static void ConfigureAgentStability(
        Agent agent,
        ServiceProvider provider,
        string mythologyDir,
        string? sessionId
    )
    {
        var providerConfig = provider.GetRequiredService<ConfigStore>().Load();
        AgentProfile.Apply(
            agent,
            AgentProfile.BuildProfile(
                providerConfig.Providers.DefaultModel,
                providerConfig.Providers.ContextWindowSize,
                providerConfig.Providers.ThinkingLevel
            )
        );

        // 本地判定客户端（可选；与检索共用同一 DI 单例 → 设置页保存即时热更新）
        agent.SystemOne = provider.GetService<Core.Inference.ISystemOneClient>();
        agent.SessionId = sessionId;

        AgentLifecycleWiring.AttachDiagnostics(agent, provider, mythologyDir);
    }

    // ══════════════════════════════════════════════════════════
    //  子步骤：Agent 钩子
    // ══════════════════════════════════════════════════════════

    /// <summary>
    /// 装配写作流水线（云端诊断 + 本地钩子），返回诊断调度器（宿主退出时结算预算用）。
    /// 装配细节收口在 <see cref="WritingPipeline"/>，与 Desktop 共用同一实现。
    /// </summary>
    private static CloudDiagnosis.DiagnosisScheduler? ConfigureAgentHooks(
        Agent agent,
        INovelStore store,
        RetrievalKernel? retrievalKernel,
        ServiceProvider provider,
        IConfiguration config,
        UserQuestionStore? questionStore,
        InteractionHub interactionHub,
        string vectorsDbPath
    ) =>
        WritingPipeline.Attach(
            agent,
            store,
            retrievalKernel,
            provider,
            config,
            questionStore,
            interactionHub,
            vectorsDbPath,
            skipAnswerInjection: true // TUI 复用 ask_user 渲染链路，答案已自动追加为 user 消息
        );

    // ══════════════════════════════════════════════════════════
    //  子步骤：完成度审计 + 反循环追踪
    // ══════════════════════════════════════════════════════════

    /// <summary>
    /// 配置回合结束检查：完成度审计（草稿章节、孤立角色、未回收伏笔）+ 反循环追踪。
    /// 审计改走方案 2B 的 Tacos L3 聚合值；聚合值未变化时不重复注入信号。
    /// </summary>
    /// <param name="agent">Agent 实例</param>
    /// <param name="provider">DI 服务提供者（获取日志器等）</param>
    /// <param name="novelsRoot">小说根目录（Tacos 旁路数据源）</param>
    /// <param name="semantic"></param>
    private static void ConfigureAgentAuditLoop(
        Agent agent,
        ServiceProvider provider,
        NovelSemanticService semantic
    )
    {
        var auditLogger = provider.GetRequiredService<ILogger<AgentAuditHook>>();
        // 方案 2B · Phase 2：审计改走 Tacos L3 聚合值。
        // 移除手写 processedIssues 消息去重，改为按“聚合值是否变化”决定是否提醒。
        // C1 冷路径缓解：启动时后台预热/对账，避免首次审计在调用线程上做完整 YAML 解析。
        _ = Task.Run(() =>
        {
            try
            {
                semantic.ProbeAll();
            }
            catch
            {
                // 预热失败不阻断启动；后续每次查询仍会做 mtime 探测。
            }
        });
        var lastAuditState =
            new ConcurrentDictionary<string, (int Draft, int Orphan, int Overdue)>();

        agent.ShouldStopAfterTurn = (_, _, _, _) =>
        {
            if (string.IsNullOrEmpty(agent.CurrentNovelId))
                return Task.FromResult(false);

            var currentNovelId = agent.CurrentNovelId;
            var gaps = new List<string>();

            try
            {
                var draftCount = semantic.DraftChapterCount(currentNovelId);
                var chapterCount = semantic.ChapterIds(currentNovelId).Length;
                if (draftCount > 0 && draftCount < chapterCount)
                    gaps.Add($"有 {draftCount} 章仍为草稿状态");

                var orphanCount = semantic.OrphanCharacterCount(currentNovelId);
                if (orphanCount > 0)
                    gaps.Add($"{orphanCount} 个角色无任何关系");

                var overdueCount = semantic.OverdueForeshadowCount(currentNovelId);
                if (overdueCount > 3)
                    gaps.Add($"有 {overdueCount} 条未回收伏笔");

                var state = (Draft: draftCount, Orphan: orphanCount, Overdue: overdueCount);
                if (
                    gaps.Count > 0
                    && lastAuditState.TryGetValue(currentNovelId, out var last)
                    && last == state
                )
                    gaps.Clear();
                lastAuditState[currentNovelId] = state;
            }
            catch (Exception ex)
            {
                auditLogger.LogWarning(
                    ex,
                    "完成度审计查询失败 (NovelId={NovelId})",
                    currentNovelId
                );
            }

            if (gaps.Count > 0)
            {
                // ★ P0d: 审计提醒改走 InjectQueue（系统生成，静默注入，不渲染为 👤 气泡）
                agent.InjectQueue.Enqueue(
                    new LlmChatMessage(
                        ChatMessageRoles.User,
                        "📋 审计未通过，请继续完成：\n"
                            + string.Join("\n", gaps.Select(g => $"- {g}"))
                            + "\n\n直接行动，不要确认或道歉。"
                    )
                );
            }
            return Task.FromResult(false);
        };
    }

    // ══════════════════════════════════════════════════════════
    //  工具方法
    // ══════════════════════════════════════════════════════════

    /// <summary>
    /// 解析配置键，支持环境变量引用（格式：${ENV_NAME}）。
    /// </summary>
    /// <param name="value">配置值</param>
    /// <returns>解析后的值</returns>
    private static string? ResolveKey(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        if (value.StartsWith("${") && value.EndsWith('}'))
        {
            var envName = value[2..^1];
            return Environment.GetEnvironmentVariable(envName);
        }
        return value;
    }

    // ── 提供商 API 工厂（统一入口） ──

    /// <summary>
    /// 根据提供商配置创建 TornadoApi 实例（逻辑自 Core.Infrastructure.LlmApiFactory，两入口共享）。
    /// </summary>
    /// <param name="cfg">提供商配置</param>
    /// <returns>TornadoApi 实例、模型名称和 CancellationHttpHandler</returns>
    public static (TornadoApi Api, string Model, CancellationHttpHandler Handler) CreateProviderApi(
        ProviderConfig cfg
    ) => LlmApiFactory.CreateFromProviderConfig(cfg);
}

/// <summary>
/// 标记类，用于 ILogger&lt;AgentAuditHook&gt; 日志分类。
/// </summary>
internal sealed class AgentAuditHook;
