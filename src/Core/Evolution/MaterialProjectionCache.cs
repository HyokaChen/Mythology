using System.Collections.Concurrent;
using Core.Data;

namespace Core.Evolution;

/// <summary>一次素材投影的只读输入集合。</summary>
public sealed record MaterialProjection(
    EntityTimelineView Timeline,
    IReadOnlyList<WorldRule> WorldRules,
    IReadOnlyList<OntologyAction> RecentActions
);

/// <summary>
/// 素材投影缓存：按 novel + 文件投影戳复用 EntityTimelineView / 世界规则 / 本体动作。
///
/// MaterialBoundaryDetector 本身是纯函数；昂贵的部分是全量出场、演化、规则和 journal
/// 的读取。缓存只保存这些“输入”，不保存某个章节的 delta，因此章节/场景切换仍由
/// detector 现算，避免把写作上下文缓存成陈旧结果。
///
/// 戳由 <see cref="INovelStore.GetMaterialProjectionStamp"/> 提供；文件存储覆盖
/// appearances/evolution/scenes/entities/rules/chapters，非文件存储退回 journal stamp。
/// </summary>
public static class MaterialProjectionCache
{
    private sealed record Entry(long Stamp, MaterialProjection Projection);

    private static readonly ConcurrentDictionary<
        (INovelStore Store, string NovelId),
        Entry
    > Entries = new();
    private static readonly ConcurrentDictionary<
        (INovelStore Store, string NovelId),
        SemaphoreSlim
    > Gates = new();

    public static async Task<MaterialProjection> GetAsync(
        INovelStore store,
        string novelId,
        CancellationToken ct = default
    )
    {
        var key = (store, novelId);
        var gate = Gates.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var stamp = await store.GetMaterialProjectionStamp(novelId, ct);
            if (Entries.TryGetValue(key, out var cached) && cached.Stamp == stamp)
                return cached.Projection;

            var projection = new MaterialProjection(
                await EntityTimelineView.BuildAsync(store, novelId, ct),
                await store.GetWorldRules(novelId, ct),
                await store.GetOntologyActions(novelId, ct)
            );
            Entries[key] = new Entry(stamp, projection);
            return projection;
        }
        finally
        {
            gate.Release();
        }
    }
}
