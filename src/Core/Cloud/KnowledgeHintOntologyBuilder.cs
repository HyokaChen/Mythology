using Core.Data;
using Core.Evolution;
using Core.Shared;

namespace Core.Cloud;

/// <summary>
/// 把当前章/场景的本体边界投影成 <c>knowledge.hint</c> 的 ontology.deltas。
///
/// 单一构建入口：<c>knowledge_hint</c> 工具与 <c>WritingFlowHook</c> 的自动预取
/// 必须使用同一份 persisted + planned + ruleTrigger 投影；否则两者会检索到不同的素材。
/// 只读、失败静默（返回 null = 退回纯文本检索）。
/// </summary>
public static class KnowledgeHintOntologyBuilder
{
    public static async Task<KnowledgeHintOntology?> BuildAsync(
        INovelStore store,
        Novel novel,
        Chapter chapter,
        string? sceneId = null,
        CancellationToken ct = default
    )
    {
        try
        {
            var scenes = await store.GetScenesByChapter(chapter.Id, ct);
            var worldRules = await store.GetWorldRules(novel.Id, ct);
            var view = await EntityTimelineView.BuildAsync(store, novel.Id, ct);
            var recentActions = await store.GetOntologyActions(novel.Id, ct);
            var boundaries = MaterialBoundaryDetector.DetectForChapter(
                view,
                novel,
                chapter,
                scenes,
                worldRules,
                recentActions: recentActions
            );
            var selected = string.IsNullOrWhiteSpace(sceneId)
                ? boundaries
                : boundaries.Where(b => b.Scene.Id == sceneId);
            var deltas = selected
                .SelectMany(b => b.Deltas)
                .GroupBy(d => d.Id, StringComparer.Ordinal)
                .Select(g => g.First())
                .Take(20)
                .ToList();
            if (deltas.Count == 0)
                return null;

            return new KnowledgeHintOntology(
                chapter.Order,
                deltas
                    .Select(d => new KnowledgeHintOntologyDelta(
                        Id: d.Id,
                        Kind: d.Kind.ToString().ToLowerInvariant(),
                        EntityType: d.EntityType.ToKebabCaseString(),
                        EntityId: d.EntityId,
                        EntityName: d.EntityName,
                        Aspect: d.Aspect?.ToString().ToLowerInvariant(),
                        From: d.From,
                        To: d.To,
                        Summary: d.Summary,
                        Need: d.Need.ToString().ToLowerInvariant()
                    ))
                    .ToList()
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 素材提示是增强路径：本体缺失/损坏不得阻断写作或检索。
            return null;
        }
    }
}
