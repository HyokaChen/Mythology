using Core.Data;

namespace Core.Evolution;

/// <summary>
/// as-of 派生视图（entity-evolution-lifecycle §5）——「计算」要素的本地实现。
/// 内存构建：全量出场记录 + 变化事件按实体分组、按章序重放，不落盘（NKW 原则：
/// 派生视图每次现算，无失效同步问题）。
/// 数据量级：单部小说数千条，构建毫秒级。
/// </summary>
public sealed class EntityTimelineView
{
    private readonly List<AppearanceRecord> _appearances;
    private readonly List<EntityStateChange> _stateChanges;
    private readonly Dictionary<
        (EntityType Type, string Id),
        List<AppearanceRecord>
    > _appearanceIndex;
    private readonly Dictionary<(EntityType Type, string Id), List<EntityStateChange>> _changeIndex;
    private readonly Dictionary<
        (EntityType Type, string Id),
        List<(EntityStateChange Change, StateEffect Effect)>
    > _effectIndex;
    private readonly Dictionary<string, List<AppearanceRecord>> _chapterAppearanceIndex;
    private readonly Dictionary<string, List<EntityStateChange>> _chapterChangeIndex;

    private EntityTimelineView(
        List<AppearanceRecord> appearances,
        List<EntityStateChange> stateChanges,
        Dictionary<(EntityType, string), List<AppearanceRecord>> appearanceIndex,
        Dictionary<(EntityType, string), List<EntityStateChange>> changeIndex
    )
    {
        _appearances = appearances;
        _stateChanges = stateChanges;
        _appearanceIndex = appearanceIndex;
        _changeIndex = changeIndex;
        _effectIndex = stateChanges
            .SelectMany(change =>
                change.Effects.Select(effect =>
                    (Key: (effect.TargetType, effect.TargetId), Change: change, Effect: effect)
                )
            )
            .GroupBy(item => item.Key)
            .ToDictionary(
                group => group.Key,
                group => group.Select(item => (item.Change, item.Effect)).ToList()
            );
        _chapterAppearanceIndex = appearances
            .GroupBy(r => r.ChapterId)
            .ToDictionary(g => g.Key, g => g.ToList());
        _chapterChangeIndex = stateChanges
            .GroupBy(c => c.ChapterId)
            .ToDictionary(g => g.Key, g => g.ToList());
    }

    /// <summary>
    /// 从 store 全量构建视图。
    /// </summary>
    public static async Task<EntityTimelineView> BuildAsync(
        INovelStore store,
        string novelId,
        CancellationToken ct = default
    )
    {
        var appearances = await store.GetAppearances(novelId, ct);
        var changes = await store.GetEntityStateChanges(novelId, ct);

        var appearanceIndex = appearances
            .GroupBy(r => (r.EntityType, r.EntityId))
            .ToDictionary(g => g.Key, g => g.ToList());
        var changeIndex = changes
            .GroupBy(c => (c.TargetEntityType, c.TargetId))
            .ToDictionary(g => g.Key, g => g.ToList());

        return new EntityTimelineView(appearances, changes, appearanceIndex, changeIndex);
    }

    /// <summary>该小说全部出场记录（章序聚合前的原始列表）。</summary>
    public IReadOnlyList<AppearanceRecord> AllAppearances => _appearances;

    /// <summary>该小说全部变化事件。</summary>
    public IReadOnlyList<EntityStateChange> AllStateChanges => _stateChanges;

    /// <summary>本章全部出场记录（章节视图数据源；无记录返回空列表）。</summary>
    public List<AppearanceRecord> GetChapterAppearances(string chapterId) =>
        _chapterAppearanceIndex.TryGetValue(chapterId, out var records) ? records : [];

    /// <summary>本章全部变化事件（状态进展数据源；含待发布；无记录返回空列表）。</summary>
    public List<EntityStateChange> GetChapterStateChanges(string chapterId) =>
        _chapterChangeIndex.TryGetValue(chapterId, out var changes) ? changes : [];

    /// <summary>本章已生效变化（权威视图用；待发布不参与）。</summary>
    public List<EntityStateChange> GetChapterCommittedStateChanges(string chapterId) =>
        GetChapterStateChanges(chapterId)
            .Where(c => c.Lifecycle == ChangeLifecycle.Committed)
            .OrderBy(c => c.Sequence)
            .ToList();

    /// <summary>
    /// 出场频率曲线：实体出现过的章节 Order 序列（升序，含 mode）。
    /// 未出场实体返回空列表。
    /// </summary>
    public List<(int ChapterOrder, AppearanceMode Mode)> GetAppearancesAcrossChapters(
        EntityType entityType,
        string entityId,
        IReadOnlyDictionary<string, int> chapterIdToOrder
    )
    {
        if (!_appearanceIndex.TryGetValue((entityType, entityId), out var records))
            return [];
        return records
            .Where(r => chapterIdToOrder.TryGetValue(r.ChapterId, out _))
            .Select(r => (chapterIdToOrder[r.ChapterId], r.Mode))
            .OrderBy(t => t.Item1)
            .ToList();
    }

    /// <summary>
    /// as-of 状态查询：第 orderOf 章（含）时该实体的状态汇总——
    /// 重放全部 ≤ 该章的变化事件，返回每个 Aspect 的最新 ToSummary（NWM「取最新有效边」语义）。
    /// </summary>
    public Dictionary<EvolutionAspect, string?> GetStateAsOf(
        EntityType entityType,
        string entityId,
        IReadOnlyDictionary<string, int> chapterIdToOrder,
        int chapterOrder
    )
    {
        var result = new Dictionary<EvolutionAspect, string?>();
        if (!_changeIndex.TryGetValue((entityType, entityId), out var changes))
            return result;

        var committed = changes.Where(c => c.Lifecycle == ChangeLifecycle.Committed).ToList();

        // 叙事变化：按章序重放（每切面取最新）。
        var narrativeTime = new Dictionary<EvolutionAspect, DateTime>();
        foreach (
            var change in committed
                .Where(c =>
                    ChapterRefOf(c) is { Length: > 0 } chapterRef
                    && chapterIdToOrder.TryGetValue(chapterRef, out var o)
                    && o <= chapterOrder
                )
                .OrderBy(c => chapterIdToOrder[ChapterRefOf(c)])
                .ThenBy(c => c.CommittedAt ?? c.CreatedAt)
        )
        {
            result[change.Aspect] = change.ToSummary;
            narrativeTime[change.Aspect] = change.CommittedAt ?? change.CreatedAt;
        }

        // 无章序 manual：只有晚于该切面最新叙事变化时才覆盖。
        foreach (
            var manual in committed
                .Where(c =>
                    string.IsNullOrEmpty(c.ChapterId) && string.IsNullOrEmpty(c.EffectiveChapterId)
                )
                .GroupBy(c => c.Aspect)
                .Select(g => g.OrderByDescending(c => c.CommittedAt ?? c.CreatedAt).First())
        )
        {
            var manualTime = manual.CommittedAt ?? manual.CreatedAt;
            if (!narrativeTime.TryGetValue(manual.Aspect, out var latest) || manualTime > latest)
            {
                result[manual.Aspect] = manual.ToSummary;
                narrativeTime[manual.Aspect] = manualTime;
            }
        }
        return result;
    }

    /// <summary>
    /// 状态切面的 as-of 读取：有 ≤ 当前章的 Committed 变化时返回其 ToSummary；
    /// 只有未来变化而当前章无记录时返回 null（不拿未来快照回溯）；完全没有变化时回退当前快照。
    /// 返回值是原始 summary 字符串，由调用方按 EntityType 解析。
    /// </summary>
    public string? GetStatusAsOf(
        EntityType entityType,
        string entityId,
        IReadOnlyDictionary<string, int> chapterIdToOrder,
        int chapterOrder,
        string currentStatus
    )
    {
        var asOf = GetStateAsOf(entityType, entityId, chapterIdToOrder, chapterOrder);
        if (
            asOf.TryGetValue(EvolutionAspect.Status, out var value)
            && !string.IsNullOrWhiteSpace(value)
        )
            return value;

        if (!_changeIndex.TryGetValue((entityType, entityId), out var changes))
            return currentStatus;

        foreach (var change in changes)
        {
            if (
                change.Lifecycle != ChangeLifecycle.Committed
                || change.Aspect != EvolutionAspect.Status
            )
                continue;
            if (
                ChapterRefOf(change) is { Length: > 0 } chapterRef
                && chapterIdToOrder.TryGetValue(chapterRef, out var order)
                && order > chapterOrder
            )
                return null;
        }

        return currentStatus;
    }

    /// <summary>
    /// 单值字段 as-of：从当前快照反演当前章之后的 Committed 状态效果。
    /// 未来效果用其记录的前值 <see cref="StateEffect.From"/> 回退；无未来效果时返回当前值。
    /// 这是关系/成员/持有等 RuleFacts 的 as-of 读取入口。
    /// </summary>
    public string? GetFieldAsOf(
        EntityType entityType,
        string entityId,
        string field,
        IReadOnlyDictionary<string, int> chapterIdToOrder,
        int chapterOrder,
        string? currentValue
    )
    {
        var value = NullIfEmpty(currentValue);
        foreach (
            var (_, effect) in FutureEffects(
                entityType,
                entityId,
                field,
                chapterIdToOrder,
                chapterOrder
            )
        )
        {
            value = effect.Operation switch
            {
                // 未来 Clear/Set/Increment 都要回退到记录的前值；Clear 的前值不是 null。
                StateEffectOperation.Clear
                or StateEffectOperation.Set
                or StateEffectOperation.Increment => NullIfEmpty(effect.From),
                _ => value,
            };
        }
        return value;
    }

    /// <summary>
    /// 列表字段 as-of：从当前快照逆序撤销未来 Add/Remove；未来 Clear 无法恢复前值 → null
    /// （调用方按“无 facts 不猜”跳过该关系事实）。
    /// </summary>
    public IReadOnlyList<string>? GetListAsOf(
        EntityType entityType,
        string entityId,
        string field,
        IReadOnlyDictionary<string, int> chapterIdToOrder,
        int chapterOrder,
        IReadOnlyList<string> currentValues
    )
    {
        var values = currentValues.Where(value => !string.IsNullOrWhiteSpace(value)).ToList();
        foreach (
            var (_, effect) in FutureEffects(
                entityType,
                entityId,
                field,
                chapterIdToOrder,
                chapterOrder
            )
        )
        {
            if (string.IsNullOrWhiteSpace(effect.Value))
                continue;
            switch (effect.Operation)
            {
                case StateEffectOperation.Add:
                    values.RemoveAll(value =>
                        string.Equals(value, effect.Value, StringComparison.Ordinal)
                    );
                    break;
                case StateEffectOperation.Remove:
                    if (!values.Contains(effect.Value, StringComparer.Ordinal))
                        values.Add(effect.Value);
                    break;
                case StateEffectOperation.Clear:
                case StateEffectOperation.Set:
                    return null;
            }
        }
        return values;
    }

    /// <summary>未来（当前章之后）的状态效果，按叙事时间逆序。</summary>
    private IEnumerable<(int Order, StateEffect Effect)> FutureEffects(
        EntityType entityType,
        string entityId,
        string field,
        IReadOnlyDictionary<string, int> chapterIdToOrder,
        int chapterOrder
    )
    {
        if (!_effectIndex.TryGetValue((entityType, entityId), out var effects))
            return [];

        return effects
            .Where(item =>
                item.Change.Lifecycle == ChangeLifecycle.Committed
                && string.Equals(item.Effect.Field, field, StringComparison.Ordinal)
                && ChapterRefOf(item.Change) is { Length: > 0 } chapterRef
                && chapterIdToOrder.TryGetValue(chapterRef, out var order)
                && order > chapterOrder
            )
            .OrderByDescending(item => chapterIdToOrder[ChapterRefOf(item.Change)])
            .ThenByDescending(item => item.Change.Sequence)
            .ThenByDescending(item => item.Change.CommittedAt ?? item.Change.CreatedAt)
            .GroupBy(item => item.Change)
            .SelectMany(group => group.Reverse())
            .Select(item => (chapterIdToOrder[ChapterRefOf(item.Change)], item.Effect));
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>叙事章引用：普通事件用 ChapterId；manual 事件用显式 effective 章。</summary>
    private static string ChapterRefOf(EntityStateChange change) =>
        !string.IsNullOrEmpty(change.ChapterId)
            ? change.ChapterId
            : change.EffectiveChapterId ?? "";

    /// <summary>
    /// 近 window 章未出场的配角（精确版——取代 FindAbsentSupportingCandidates 的字符串扫描）。
    /// 无出场记录的实体不计（未启用 L0 打底的小说保持空结果，调用方回退扫描）。
    /// </summary>
    public List<string> FindAbsentSupporting(
        IReadOnlyList<Character> supportingCharacters,
        IReadOnlyDictionary<string, int> chapterIdToOrder,
        int latestOrder,
        int window
    )
    {
        if (window <= 0)
            return [];

        var windowStart = latestOrder - window + 1;
        var result = new List<string>();
        foreach (var c in supportingCharacters)
        {
            if (string.IsNullOrWhiteSpace(c.Name))
                continue;
            if (!_appearanceIndex.TryGetValue((EntityType.Character, c.Id), out var records))
                continue;

            var recentOrders = records
                .Where(r =>
                    chapterIdToOrder.TryGetValue(r.ChapterId, out var o) && o >= windowStart
                )
                .Select(r => chapterIdToOrder[r.ChapterId])
                .ToList();
            var appearedEarlier = records.Any(r =>
                chapterIdToOrder.TryGetValue(r.ChapterId, out var o) && o < windowStart
            );
            if (appearedEarlier && recentOrders.Count == 0)
                result.Add(c.Name);
            if (result.Count >= 2)
                break;
        }
        return result;
    }
}
