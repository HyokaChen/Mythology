using System.Diagnostics;
using System.Text.Json;
using Core.Cloud;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClientPlatform;

/// <summary>
/// 云端素材知识库客户端 — 调用 /v1/knowledge/categories|documents|documents/{id}|search|hint。
///
/// 鉴权：数据面 X-API-Key（Bearer 通道保留给控制面 JWT，API Key 走 Bearer 会被拒 401）。
/// 知识库不可用时返回统一错误码。
/// 传输（重试 / 按请求 60s 安全网 / 401→403 吊销总线 / 错误映射）由
/// <see cref="CloudRestTransport"/> 收口。
///
/// 响应形态：search/browse/categories/document 为服务端 kebab-case JSON 原文；
/// hint 使用 <see cref="KnowledgeHintRequest"/> / <see cref="KnowledgeHintResponse"/>
/// 强类型（请求 camelCase、响应 kebab-case），自动预取不再手工解析 JsonDocument。
/// 请求体走 camelCase——这些端点在服务端以 JsonDocument 手工读取字面量键
/// （limit/category/mode 等单见；多词键如未来扩展必须 camelCase，ClientJsonDefaults.Cloud 的 kebab 会静默丢弃）。
/// </summary>
public sealed class KnowledgeRestClient
{
    private readonly CloudRestTransport _transport;
    private readonly ILogger _logger;

    public KnowledgeRestClient(
        string baseUrl,
        Func<string?> apiKeyProvider,
        HttpClient? http = null,
        CloudAuthInvalidationBus? invalidationBus = null,
        ILogger? logger = null
    )
    {
        _transport = new CloudRestTransport(baseUrl, apiKeyProvider, http, invalidationBus, logger);
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>素材分类清单（全部分类与子分类及文档数，零价）。</summary>
    public Task<string> CategoriesAsync(CancellationToken ct = default) =>
        GetAsync("/v1/knowledge/categories", ct);

    /// <summary>按分类/子分类分页浏览素材文档元信息（游标翻页，零价）。</summary>
    public Task<string> BrowseAsync(
        string? category = null,
        string? subcategory = null,
        int limit = 20,
        string? cursor = null,
        CancellationToken ct = default
    )
    {
        var query = new List<string> { $"limit={Math.Clamp(limit, 1, 100)}" };
        if (!string.IsNullOrWhiteSpace(category))
            query.Add($"category={Uri.EscapeDataString(category)}");
        if (!string.IsNullOrWhiteSpace(subcategory))
            query.Add($"subcategory={Uri.EscapeDataString(subcategory)}");
        if (!string.IsNullOrWhiteSpace(cursor))
            query.Add($"cursor={Uri.EscapeDataString(cursor)}");
        return GetAsync($"/v1/knowledge/documents?{string.Join("&", query)}", ct);
    }

    /// <summary>取整篇素材文档（含 Markdown 正文，零价）。</summary>
    public Task<string> GetDocumentAsync(Guid documentId, CancellationToken ct = default) =>
        GetAsync($"/v1/knowledge/documents/{documentId}", ct);

    /// <summary>混合检索（BM25 jieba + 向量余弦 RRF；mode=lexical 强制词法单分支）。</summary>
    public async Task<string> SearchAsync(object request, CancellationToken ct = default)
    {
        const string path = "/v1/knowledge/search";
        var started = Stopwatch.GetTimestamp();
        ClientPlatformLogs.KnowledgeSearchStarted(_logger, path);
        try
        {
            var response = await _transport.SendForStringAsync(
                HttpMethod.Post,
                path,
                request,
                ClientJsonDefaults.CamelCaseRequest,
                ct,
                completionOption: HttpCompletionOption.ResponseHeadersRead
            );
            ClientPlatformLogs.KnowledgeSearchCompleted(
                _logger,
                path,
                response.Length,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds
            );
            return response;
        }
        catch (Exception ex)
        {
            ClientPlatformLogs.KnowledgeSearchFailed(
                _logger,
                path,
                ex.GetType().Name,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds
            );
            throw;
        }
    }

    /// <summary>按当前场景获取素材改写建议（卡片级；强类型请求/响应）。</summary>
    public async Task<KnowledgeHintResponse> HintAsync(
        KnowledgeHintRequest request,
        CancellationToken ct = default
    )
    {
        var started = Stopwatch.GetTimestamp();
        ClientPlatformLogs.KnowledgeHintStarted(
            _logger,
            request.Limit,
            request.MaxChars,
            request.Genre,
            !string.IsNullOrWhiteSpace(request.CurrentText),
            request.Ontology?.Deltas.Count ?? 0
        );
        try
        {
            var response = await _transport.SendForJsonAsync<KnowledgeHintResponse>(
                HttpMethod.Post,
                "/v1/knowledge/hint",
                request,
                ClientJsonDefaults.CamelCaseRequest,
                ClientJsonDefaults.Cloud,
                ct
            );
            if (response is null)
                throw new JsonException("knowledge.hint 返回空响应。");
            ClientPlatformLogs.KnowledgeHintCompleted(
                _logger,
                response.Status,
                response.Hints.Count,
                response.PromptBlock.Length,
                response.VectorUsed,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds
            );
            return response;
        }
        catch (Exception ex)
        {
            ClientPlatformLogs.KnowledgeHintFailed(
                _logger,
                ex.GetType().Name,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds
            );
            throw;
        }
    }

    private Task<string> GetAsync(string path, CancellationToken ct) =>
        _transport.SendForStringAsync(
            HttpMethod.Get,
            path,
            body: null,
            ClientJsonDefaults.CamelCaseRequest,
            ct,
            completionOption: HttpCompletionOption.ResponseHeadersRead
        );
}
