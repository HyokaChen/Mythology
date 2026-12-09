using Core.Agent;
using Core.Data;
using Core.Plugins;
using Core.Shared;
using Core.Vector;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Core.Tools;

/// <summary>
/// 两个宿主（TUI / Desktop）共用的 Core 工具装配：
/// <list type="number">
/// <item><b>tool_search 管线</b>：ToolSearchEngine + 延迟插件名单 + ToolInjector + tool_search 工具 + 外部 MCP 连接。</item>
/// <item><b>Core 工具组</b>：decompress + 13 个 AgentMemory 工具 + 4 个偏好工具 + memory_analyze_style。</item>
/// <item><b>索引时机</b>：所有工具（插件 + Core 工具组）注册完成后调用一次
/// <see cref="ToolInjector.RebuildIndexAsync"/>——索引只建一次，且不会漏掉后注册的工具。</item>
/// </list>
/// </summary>
public static class CoreToolSet
{
    private const string CorePluginName = "Core";
    private const int DefaultSearchRateLimit = 8;

    /// <summary>默认延迟插件名单：检索 / 网络搜索辅助插件按需发现，核心写作与分析工具常驻。</summary>
    private static readonly string[] DefaultDeferredPlugins =
    [
        "Semantic Retrieval Tool",
        "Web Search Tools",
    ];

    /// <summary>内置插件名单：不在名单里的插件（第三方）默认延迟，避免未知插件撑爆上下文。</summary>
    private static readonly HashSet<string> BuiltinPluginNames = new(
        [
            "FileSystem Tools",
            "Novel Writing Tools",
            "Semantic Retrieval Tool",
            "Web Search Tools",
            "Writing Enhancement Tools",
        ],
        StringComparer.OrdinalIgnoreCase
    );

    /// <summary>
    /// 建立按需工具注入管线（不构建索引）：注册 <c>tool_search</c>、连接外部 MCP 服务器、
    /// 把 <see cref="ToolInjector"/> 挂到 Agent。调用方在注册完全部工具后再重建索引。
    /// </summary>
    public static async Task<ToolInjector> SetupToolSearchAsync(
        ToolRegistry registry,
        Agent.Agent agent,
        PluginLoader pluginLoader,
        IEmbeddingService embeddingService,
        IConfiguration config,
        ConfigStore configStore,
        ILoggerFactory loggerFactory,
        bool useDebug,
        CancellationToken ct = default
    )
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(configStore);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        var toolSearchEngine = new ToolSearchEngine(
            embeddingService,
            loggerFactory.CreateLogger<ToolSearchEngine>()
        );
        pluginLoader.OnPluginUnloaded = _ => toolSearchEngine.InvalidateIndex();

        var deferredPlugins = ResolveDeferredPlugins(config, pluginLoader);
        var dynamicMode = !string.Equals(
            config[ConfigurationKeys.AgentToolSearchMode],
            "all",
            StringComparison.OrdinalIgnoreCase
        );

        var toolInjector = new ToolInjector(
            registry,
            toolSearchEngine,
            deferredPluginNames: deferredPlugins,
            dynamicMode: dynamicMode
        );

        var searchRateLimit = int.TryParse(
            config[ConfigurationKeys.AgentToolSearchRateLimit],
            out var configuredRateLimit
        )
            ? configuredRateLimit
            : DefaultSearchRateLimit;
        registry.Register(
            new ToolSearchTool(toolSearchEngine, toolInjector, searchRateLimit),
            CorePluginName
        );
        agent.ToolInjector = toolInjector;

        await ConnectExternalMcpAsync(registry, configStore, loggerFactory, ct);

        if (useDebug)
        {
            Console.WriteLine(
                $"[Debug] Tool Search: 延迟插件 [{string.Join(",", deferredPlugins)}], 模式 {(dynamicMode ? "dynamic" : "all")}"
            );
        }

        return toolInjector;
    }

    /// <summary>
    /// 注册 Core 工具组：decompress（恢复压缩原文）、Agent 记忆域（13 个记忆工具）、
    /// 用户记忆域（4 个偏好工具）、风格候选推断。记忆工具全部 <c>DeferLoading</c>，
    /// 经 tool_search 按需展开。
    /// </summary>
    public static void RegisterCoreTools(
        ToolRegistry registry,
        Agent.Agent agent,
        FileSessionStore sessionStore,
        RetrievalKernel? retrievalKernel,
        INovelStore store
    )
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(sessionStore);
        ArgumentNullException.ThrowIfNull(store);

        registry.Register(new DecompressTool(agent, sessionStore), CorePluginName);

        if (retrievalKernel?.AgentMemory is not { } memStore)
            return;

        agent.MemoryStore = memStore;

        registry.Register(new StoreMemoryTool(agent, memStore), CorePluginName);
        registry.Register(new RecallMemoryTool(agent, memStore), CorePluginName);
        registry.Register(new ReinforceMemoryTool(memStore), CorePluginName);
        registry.Register(new ForgetMemoryTool(memStore), CorePluginName);
        registry.Register(new MarkUsefulTool(memStore), CorePluginName);
        registry.Register(new MarkUselessTool(memStore), CorePluginName);
        registry.Register(new FindConflictsTool(agent, memStore), CorePluginName);
        registry.Register(new ResolveConflictTool(memStore), CorePluginName);
        registry.Register(new SnapshotTool(memStore), CorePluginName);
        registry.Register(new AsOfTool(agent, memStore), CorePluginName);
        registry.Register(new DiffTool(agent, memStore), CorePluginName);
        registry.Register(new PackTool(agent, memStore), CorePluginName);
        registry.Register(new ConsolidateTool(memStore), CorePluginName);

        registry.Register(new RecallPreferenceTool(agent, retrievalKernel), CorePluginName);
        registry.Register(new SavePreferenceTool(agent, memStore), CorePluginName);
        registry.Register(new ListPreferencesTool(agent, memStore), CorePluginName);
        registry.Register(new DeletePreferenceTool(memStore), CorePluginName);
        registry.Register(new AnalyzeStyleTool(agent, store), CorePluginName);
    }

    /// <summary>
    /// 解析延迟插件名单：显式配置优先；未配置时 = 内置默认（检索/网络）+ 所有第三方插件。
    /// </summary>
    private static HashSet<string> ResolveDeferredPlugins(
        IConfiguration config,
        PluginLoader pluginLoader
    )
    {
        var deferred = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var configured = config[ConfigurationKeys.AgentToolSearchDeferredPlugins];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            foreach (
                var name in configured.Split(
                    ',',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                )
            )
                deferred.Add(name);
            return deferred;
        }

        deferred.UnionWith(DefaultDeferredPlugins);
        foreach (var plugin in pluginLoader.LoadedPlugins)
        {
            if (!BuiltinPluginNames.Contains(plugin.Name))
                deferred.Add(plugin.Name);
        }
        return deferred;
    }

    /// <summary>
    /// 连接 config.yaml 中启用的外部 MCP 服务器；工具注册到「External MCP」组。
    /// 连接失败只记日志——MCP 不可用不该阻断启动。
    /// </summary>
    private static async Task ConnectExternalMcpAsync(
        ToolRegistry registry,
        ConfigStore configStore,
        ILoggerFactory loggerFactory,
        CancellationToken ct
    )
    {
        try
        {
            var mcpConfig = configStore.Load().Mcp;
            if (mcpConfig.Servers is not { Count: > 0 })
                return;

            var bridge = new Mcp.ExternalMcpBridge(
                loggerFactory.CreateLogger<Mcp.ExternalMcpBridge>()
            );
            var mcpTools = await bridge.ConnectAsync(mcpConfig.Servers, ct);
            if (mcpTools.Count > 0)
                registry.RegisterRange(mcpTools, "External MCP");
        }
        catch (Exception ex)
        {
            loggerFactory
                .CreateLogger(typeof(CoreToolSet))
                .LogWarning(ex, "外部 MCP 服务器连接失败");
        }
    }
}
