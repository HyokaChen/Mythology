using Core.Data;
using LlmTornado;
using LlmTornado.Code;

namespace Core.Inference;

/// <summary>
/// 模型列表发现：按 <see cref="ApiKeyEntry"/> + <see cref="ProviderDefinition"/> 查询
/// OpenAI 兼容 /models 端点，供 TUI 设置页与 Desktop 设置页的模型下拉共用。
/// 任何异常返回空列表（UI 回退到手动输入）——发现失败不该阻断设置页。
/// </summary>
public static class ModelDiscoveryService
{
    /// <summary>异步获取可用模型 ID（升序）；无法发现时返回空列表。</summary>
    public static async Task<List<string>> GetModelsAsync(
        ApiKeyEntry entry,
        ProviderDefinition? def
    )
    {
        try
        {
            if (string.IsNullOrEmpty(entry.ApiKey))
                return [];

            TornadoApi api;
            if (def?.LlmProvider is { } provider)
            {
                // 预设提供商：内置枚举直接查询
                api = new TornadoApi([new ProviderAuthentication(provider, entry.ApiKey)]);
                var models = await api.Models.GetModels(provider);
                return models?.Select(m => m.Id).OrderBy(x => x, StringComparer.Ordinal).ToList()
                    ?? [];
            }

            // 自定义提供商：按 BaseUrl 拼 /models 路径；已带 /v1、/v2 后缀时只追加模型段
            var baseUrl = entry.BaseUrl ?? "";
            if (string.IsNullOrEmpty(baseUrl))
                return [];

            var trimmed = baseUrl.TrimEnd('/');
            var format =
                trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
                || trimmed.EndsWith("/v2", StringComparison.OrdinalIgnoreCase)
                    ? trimmed + "/{1}"
                    : trimmed + "/{0}/{1}";

            api = new TornadoApi([new ProviderAuthentication(LLmProviders.Custom, entry.ApiKey)])
            {
                ApiUrlFormat = format,
            };
            var customModels = await api.Models.GetModels(LLmProviders.Custom);
            return customModels?.Select(m => m.Id).OrderBy(x => x, StringComparer.Ordinal).ToList()
                ?? [];
        }
        catch
        {
            return [];
        }
    }
}
