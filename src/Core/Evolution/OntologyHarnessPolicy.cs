using System.Text;
using Core.Data;

namespace Core.Evolution;

/// <summary>harness 信号类别。</summary>
public enum HarnessSignalKind
{
    /// <summary>内容偏差（规则违反/死亡角色出场/悬空引用）。</summary>
    Drift,

    /// <summary>想象力卡顿（无计划变化/情节线停转/无状态记录）。</summary>
    Stall,

    /// <summary>文笔风险（只路由给云端诊断，不评分）。</summary>
    Quality,

    /// <summary>知识缺口。</summary>
    KnowledgeGap,
}

/// <summary>harness 严重度。</summary>
public enum HarnessSeverity
{
    /// <summary>提示。</summary>
    Info,

    /// <summary>警告：建议修正，不阻断。</summary>
    Warning,

    /// <summary>硬偏差：阻断本轮云端诊断。</summary>
    Critical,
}

/// <summary>一条本体 harness 信号。</summary>
public sealed record HarnessSignal(
    string Id,
    HarnessSignalKind Kind,
    HarnessSeverity Severity,
    string Title,
    string Detail,
    string Prescription,
    string? SuggestedTool = null,
    IReadOnlyDictionary<string, string>? SuggestedArgs = null,
    string? RuleId = null,
    EntityType? TargetEntityType = null,
    string? TargetId = null,
    string? Evidence = null
);

/// <summary>harness 策略参数。</summary>
public sealed record OntologyHarnessRules(
    int MaxSignals = 4,
    int StallWindow = 5,
    bool GateCloud = true
);

/// <summary>harness 评估结果。</summary>
public sealed record OntologyHarnessResult(
    IReadOnlyList<HarnessSignal> Signals,
    IReadOnlyList<MaterialDelta> MaterialDeltas,
    bool BlocksCloud,
    string Render
);

/// <summary>
/// 本体驱动的 harness 策略（纯函数、零 LLM/零云端积分）：
/// 把 delta/规则/出场/计划/情节线的确定性结论翻译成「风险/建议/边界」注入文本。
/// </summary>
public static class OntologyHarnessPolicy
{
    /// <summary>注入识别前缀。</summary>
    public const string Prefix = "[本体 harness]";

    public static OntologyHarnessResult Evaluate(
        Novel novel,
        Chapter chapter,
        IReadOnlyList<SceneDefinition> scenes,
        IReadOnlyList<WorldRule> rules,
        EntityTimelineView view,
        IReadOnlyList<OntologyAction> recentActions,
        OntologyHarnessRules options
    )
    {
        var boundaries = MaterialBoundaryDetector.DetectForChapter(
            view,
            novel,
            chapter,
            scenes,
            rules,
            recentActions: recentActions
        );
        var material = boundaries
            .SelectMany(b => b.Deltas)
            .Where(d => d.Need != MaterialNeed.None)
            .DistinctBy(d => d.Id, StringComparer.Ordinal)
            .Take(5)
            .ToList();

        var chapterOrder = BuildChapterOrder(novel, chapter);
        // 全部情节线已收口时无需扫描章节/场景引用（常见路径：写完的旧卷）。
        Dictionary<string, int>? lastPlotlineOrders = null;
        var signals = new List<HarnessSignal>();

        // 规则偏差
        foreach (
            var delta in material.Where(d =>
                d.Kind == PlannedDeltaKind.RuleTrigger && d.RuleId is not null
            )
        )
        {
            var rule = rules.FirstOrDefault(r =>
                string.Equals(r.Id, delta.RuleId, StringComparison.Ordinal)
            );
            if (rule is null)
            {
                continue;
            }
            signals.Add(
                new HarnessSignal(
                    Id: $"drift.rule:{rule.Id}:{delta.EntityType.ToKebabCaseString()}:{delta.EntityId}",
                    Kind: HarnessSignalKind.Drift,
                    Severity: rule.Severity switch
                    {
                        RuleSeverity.Constraint => HarnessSeverity.Critical,
                        RuleSeverity.Warning => HarnessSeverity.Warning,
                        _ => HarnessSeverity.Info,
                    },
                    Title: $"规则「{TitleOf(rule)}」",
                    Detail: delta.Summary,
                    Prescription: "先按规则后果修正，或显式说明该规则在本章不适用",
                    SuggestedTool: "check_world_rules",
                    SuggestedArgs: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["chapter-id"] = chapter.Id,
                    },
                    RuleId: rule.Id,
                    TargetEntityType: delta.EntityType,
                    TargetId: delta.EntityId
                )
            );
        }

        // 死亡/失踪仍出场
        var participantIds = scenes
            .SelectMany(s => s.ParticipantIds)
            .Concat(chapter.CharacterIds)
            .Distinct(StringComparer.Ordinal);
        foreach (var id in participantIds)
        {
            var character = novel.Characters.FirstOrDefault(c =>
                string.Equals(c.Id, id, StringComparison.Ordinal)
            );
            if (character is null)
            {
                continue;
            }
            var status = ResolveStatus(
                view,
                EntityType.Character,
                id,
                chapterOrder,
                chapter.Order,
                character.Status
            );
            if (status == CharacterStatus.Deceased)
            {
                signals.Add(
                    new HarnessSignal(
                        Id: $"drift.dead:{id}",
                        Kind: HarnessSignalKind.Drift,
                        Severity: HarnessSeverity.Critical,
                        Title: $"已死亡角色「{character.Name}」仍在本章出场",
                        Detail: "场景/章节仍列为参与者",
                        Prescription: "改为回忆/提及，或先修正角色状态或本章计划",
                        SuggestedTool: "edit_entities",
                        SuggestedArgs: new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["entity-type"] = "character",
                            ["entity-id"] = id,
                        },
                        TargetEntityType: EntityType.Character,
                        TargetId: id
                    )
                );
            }
            else if (status == CharacterStatus.Missing)
            {
                signals.Add(
                    new HarnessSignal(
                        Id: $"drift.missing:{id}",
                        Kind: HarnessSignalKind.Drift,
                        Severity: HarnessSeverity.Warning,
                        Title: $"失踪角色「{character.Name}」仍在本章出场",
                        Detail: "场景/章节仍列为参与者",
                        Prescription: "确认是否已回归，或先登记状态变化",
                        SuggestedTool: "record_evolution",
                        TargetEntityType: EntityType.Character,
                        TargetId: id
                    )
                );
            }
        }

        // 悬空引用
        var exists = BuildExistence(novel, view, chapterOrder, chapter.Order);
        foreach (var (type, id) in SceneReferences(scenes, chapter))
        {
            if (string.IsNullOrWhiteSpace(id) || exists.Contains((type, id)))
            {
                continue;
            }
            signals.Add(
                new HarnessSignal(
                    Id: $"drift.dangling:{type.ToKebabCaseString()}:{id}",
                    Kind: HarnessSignalKind.Drift,
                    Severity: HarnessSeverity.Warning,
                    Title: $"悬空引用「{id}」",
                    Detail: $"场景/章节引用了不存在的 {type.ToKebabCaseString()}",
                    Prescription: "先创建实体或从场景移除",
                    SuggestedTool: "edit_entities",
                    TargetEntityType: type,
                    TargetId: id
                )
            );
        }

        // 状态一致性：组织覆灭/道具遗失/地点毁灭/情节线解决后的悬空使用
        var dissolvedFactions = novel
            .Factions.Where(f =>
                ResolveStatus(view, EntityType.Faction, f.Id, chapterOrder, chapter.Order, f.Status)
                == FactionStatus.Dissolved
            )
            .Select(f => f.Id)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var character in novel.Characters)
        {
            if (character.FactionId is not null && dissolvedFactions.Contains(character.FactionId))
            {
                var factionName = novel
                    .Factions.FirstOrDefault(f => f.Id == character.FactionId)
                    ?.Name
                    ?? character.FactionId;
                signals.Add(
                    new HarnessSignal(
                        Id: $"drift.dissolved-faction-member:{character.Id}",
                        Kind: HarnessSignalKind.Drift,
                        Severity: HarnessSeverity.Critical,
                        Title: $"角色「{character.Name}」仍属于已覆灭组织「{factionName}」",
                        Detail: "组织状态为 Dissolved，但角色的 faction-id 仍指向它",
                        Prescription: "清空角色组织归属，或修正组织状态",
                        SuggestedTool: "record_evolution",
                        SuggestedArgs: new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["novel-id"] = novel.Id,
                            ["chapter-id"] = chapter.Id,
                        },
                        TargetEntityType: EntityType.Character,
                        TargetId: character.Id
                    )
                );
            }
        }

        var unavailableItems = novel
            .Items.Where(i =>
                ResolveStatus(view, EntityType.Item, i.Id, chapterOrder, chapter.Order, i.Status)
                    is ItemStatus.Lost
                        or ItemStatus.Destroyed
            )
            .ToDictionary(i => i.Id, i => i, StringComparer.Ordinal);
        foreach (var scene in scenes)
        {
            foreach (var itemId in scene.ItemIds)
            {
                if (unavailableItems.TryGetValue(itemId, out var item))
                {
                    var itemStatus = ResolveStatus(
                        view,
                        EntityType.Item,
                        itemId,
                        chapterOrder,
                        chapter.Order,
                        item.Status
                    );
                    signals.Add(
                        new HarnessSignal(
                            Id: $"drift.lost-item-used:{scene.Id}:{itemId}",
                            Kind: HarnessSignalKind.Drift,
                            Severity: HarnessSeverity.Warning,
                            Title: $"场景使用了已{itemStatus}的道具「{item.Name}」",
                            Detail: $"场景「{scene.Title}」的 item-ids 含该道具",
                            Prescription: "改为回忆/提及，或先登记道具恢复",
                            SuggestedTool: "record_evolution",
                            TargetEntityType: EntityType.Item,
                            TargetId: itemId
                        )
                    );
                }
            }
        }

        var ruinedLocations = novel
            .Locations.Where(l =>
                ResolveStatus(
                    view,
                    EntityType.Location,
                    l.Id,
                    chapterOrder,
                    chapter.Order,
                    l.Status
                )
                    is LocationStatus.Destroyed
                        or LocationStatus.Sealed
            )
            .ToDictionary(l => l.Id, l => l, StringComparer.Ordinal);
        foreach (var scene in scenes)
        {
            if (
                scene.LocationId is not null
                && ruinedLocations.TryGetValue(scene.LocationId, out var location)
            )
            {
                var locationStatus = ResolveStatus(
                    view,
                    EntityType.Location,
                    location.Id,
                    chapterOrder,
                    chapter.Order,
                    location.Status
                );
                signals.Add(
                    new HarnessSignal(
                        Id: $"drift.destroyed-location:{scene.Id}:{location.Id}",
                        Kind: HarnessSignalKind.Drift,
                        Severity: HarnessSeverity.Critical,
                        Title: $"场景发生在已{locationStatus}的地点「{location.Name}」",
                        Detail: $"场景「{scene.Title}」的 location-id 指向该地点",
                        Prescription: "改到可用地点，或先登记地点恢复/替代",
                        SuggestedTool: "manage_scene",
                        TargetEntityType: EntityType.Location,
                        TargetId: location.Id
                    )
                );
            }
        }

        var chapterPlotlineRefs = chapter
            .PlotlineIds.Concat(scenes.SelectMany(s => s.PlotlineIds))
            .Distinct(StringComparer.Ordinal);
        foreach (var plotlineId in chapterPlotlineRefs)
        {
            var plotline = novel.Plotlines.FirstOrDefault(p =>
                string.Equals(p.Id, plotlineId, StringComparison.Ordinal)
            );
            if (plotline is null)
                continue;
            if (
                !IsPlotlineClosedAsOf(plotline, chapterOrder, chapter.Order)
                || string.Equals(plotline.ResolvedAtChapterId, chapter.Id, StringComparison.Ordinal)
            )
            {
                continue;
            }
            var closedWord = plotline.Status == PlotlineStatus.Abandoned ? "放弃" : "解决";
            signals.Add(
                new HarnessSignal(
                    Id: $"drift.resolved-plotline:{plotline.Id}",
                    Kind: HarnessSignalKind.Drift,
                    Severity: HarnessSeverity.Warning,
                    Title: $"本章推进了已{closedWord}的情节线「{plotline.Name}」",
                    Detail: "章节/场景仍引用该情节线",
                    Prescription: "确认是否需要重新激活，或从本章引用中移除",
                    SuggestedTool: "record_evolution",
                    TargetEntityType: EntityType.Plotline,
                    TargetId: plotline.Id
                )
            );
        }

        // 未登记死亡（正文检测的特例）
        var deceasedAsOf = BuildDeceasedAsOf(novel, view, chapterOrder, chapter.Order);
        foreach (
            var death in DeathCandidateDetector.Detect(
                novel,
                chapter,
                view.GetChapterCommittedStateChanges(chapter.Id),
                deceasedAsOf
            )
        )
        {
            signals.Add(
                new HarnessSignal(
                    Id: $"drift.unrecorded-death:{death.CharacterId}",
                    Kind: HarnessSignalKind.Drift,
                    Severity: HarnessSeverity.Warning,
                    Title: $"{death.Summary}",
                    Detail: death.Evidence,
                    Prescription: "登记 status=deceased 的变化，或确认误报忽略",
                    SuggestedTool: "record_evolution",
                    SuggestedArgs: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["novel-id"] = novel.Id,
                        ["chapter-id"] = chapter.Id,
                        ["target-id"] = death.CharacterId,
                        ["aspect"] = "status",
                        ["to"] = "deceased",
                    },
                    TargetEntityType: EntityType.Character,
                    TargetId: death.CharacterId,
                    Evidence: death.Evidence
                )
            );
        }

        // 卡顿：没有计划变化
        if (scenes.Count == 0 || scenes.All(s => s.PlannedDeltas.Count == 0))
        {
            signals.Add(
                new HarnessSignal(
                    Id: $"stall.no-planned-delta:{chapter.Id}",
                    Kind: HarnessSignalKind.Stall,
                    Severity: HarnessSeverity.Warning,
                    Title: "本章没有声明计划变化",
                    Detail: "缺少行动/状态/关系/规则的计划，容易写成平推或卡住",
                    Prescription: "用 plan_scene_deltas 至少声明一条变化",
                    SuggestedTool: "plan_scene_deltas",
                    SuggestedArgs: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["novel-id"] = novel.Id,
                        ["scene-id"] = scenes.Count == 1 ? scenes[0].Id : "",
                    }
                )
            );
        }

        // 卡顿：情节线停转
        foreach (var plotline in novel.Plotlines)
        {
            if (IsPlotlineClosedAsOf(plotline, chapterOrder, chapter.Order))
            {
                continue;
            }
            lastPlotlineOrders ??= BuildLastPlotlineOrders(novel, chapterOrder, chapter.Order);
            if (
                !lastPlotlineOrders.TryGetValue(plotline.Id, out var lastOrder)
                || chapter.Order - lastOrder < options.StallWindow
            )
            {
                continue;
            }
            signals.Add(
                new HarnessSignal(
                    Id: $"stall.plotline:{plotline.Id}",
                    Kind: HarnessSignalKind.Stall,
                    Severity: HarnessSeverity.Warning,
                    Title: $"情节线「{plotline.Name}」已 {chapter.Order - lastOrder} 章未推进",
                    Detail: "最近窗口内没有章节/场景推进该情节线",
                    Prescription: "在本章挂上该情节线，或标记已解决",
                    SuggestedTool: "advance_plotline",
                    SuggestedArgs: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["novel-id"] = novel.Id,
                        ["plotline-id"] = plotline.Id,
                        ["chapter-id"] = chapter.Id,
                    },
                    TargetEntityType: EntityType.Plotline,
                    TargetId: plotline.Id
                )
            );
        }

        // 文笔风险（只路由）
        var density = WritingProfile.ScanAiBuzzwordDensity(chapter.Content);
        if (density > 1.0)
        {
            signals.Add(
                new HarnessSignal(
                    Id: $"quality.ai-buzz:{chapter.Id}",
                    Kind: HarnessSignalKind.Quality,
                    Severity: HarnessSeverity.Warning,
                    Title: "AI 味密度偏高",
                    Detail: $"{density:0.0}/千字（阈值 1.0）",
                    Prescription: "写完后按云端诊断的 A-9 处方改写；本体 harness 不评分文笔"
                )
            );
        }

        // 卡顿：本章无状态记录
        // 草稿章的登记是 Pending（发布后才生效）；这里统计“已登记”，否则刚 record_evolution
        // 完也照样提示，逼模型反复登记。
        if (chapter.Content.Length > 800 && view.GetChapterStateChanges(chapter.Id).Count == 0)
        {
            signals.Add(
                new HarnessSignal(
                    Id: $"stall.no-state-change:{chapter.Id}",
                    Kind: HarnessSignalKind.Stall,
                    Severity: HarnessSeverity.Info,
                    Title: "本章尚未登记状态变化",
                    Detail: "正文已超过 800 字，但没有 EntityStateChange",
                    Prescription: "如确有变化，调用 scan_ontology 提案或 record_evolution 登记",
                    SuggestedTool: "scan_ontology",
                    SuggestedArgs: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["chapter-ids"] = chapter.Id,
                    }
                )
            );
        }

        var selected = signals
            .OrderByDescending(s => s.Severity)
            .ThenBy(s => s.Kind)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .Take(Math.Max(1, options.MaxSignals))
            .ToList();
        // 只有 canon 平面的 Drift 硬矛盾可以阻断云端；plan/intent/quality 不参与硬阻断。
        var blocksCloud =
            options.GateCloud
            && selected.Any(s =>
                s.Severity == HarnessSeverity.Critical && s.Kind == HarnessSignalKind.Drift
            );
        return new OntologyHarnessResult(
            selected,
            material,
            blocksCloud,
            Render(chapter, material, selected)
        );
    }

    private static string Render(
        Chapter chapter,
        IReadOnlyList<MaterialDelta> material,
        IReadOnlyList<HarnessSignal> signals
    )
    {
        if (material.Count == 0 && signals.Count == 0)
        {
            return "";
        }

        var text = new StringBuilder();
        text.AppendLine(
            $"{Prefix} 第{chapter.Order}章 · {chapter.Title}（chapter-id: {chapter.Id}）"
        );
        if (material.Count > 0)
        {
            text.AppendLine("本体变化：");
            foreach (var delta in material)
            {
                text.AppendLine($"- {delta.Summary}（{delta.EntityName}）");
            }
        }
        if (signals.Count > 0)
        {
            text.AppendLine("风险：");
            foreach (var signal in signals)
            {
                text.AppendLine(
                    $"- [{SeverityLabel(signal.Severity)}] {signal.Title}：{signal.Detail} → {signal.Prescription}"
                );
            }
            text.AppendLine("建议：");
            text.AppendLine(
                "- 先调用 check_world_rules(chapter_id=\"…\")；需要素材时调用 knowledge_hint；没有变化请忽略本提示。"
            );
        }
        text.AppendLine("边界：本地只做结构检查与文笔路由，不评分；文笔/爽感由云端诊断负责。");
        return text.ToString().TrimEnd();
    }

    private static string SeverityLabel(HarnessSeverity severity) =>
        severity switch
        {
            HarnessSeverity.Critical => "硬约束",
            HarnessSeverity.Warning => "警告",
            _ => "提示",
        };

    private static string TitleOf(WorldRule rule) =>
        !string.IsNullOrWhiteSpace(rule.Description) ? rule.Description : rule.Type;

    private static HashSet<(EntityType Type, string Id)> BuildExistence(
        Novel novel,
        EntityTimelineView view,
        IReadOnlyDictionary<string, int> chapterOrder,
        int currentOrder
    )
    {
        // 出场记录按实体聚合一次，避免每个引用都重新扫全量记录。
        var appearanceOrders = new Dictionary<(EntityType, string), List<int>>();
        foreach (var record in view.AllAppearances)
        {
            if (!chapterOrder.TryGetValue(record.ChapterId, out var order))
                continue;
            var key = (record.EntityType, record.EntityId);
            if (!appearanceOrders.TryGetValue(key, out var orders))
            {
                orders = [];
                appearanceOrders[key] = orders;
            }
            orders.Add(order);
        }

        bool Exists(EntityType type, string id)
        {
            // 没有出场记录 = 无法证明“未来才出现”，保守按存在处理（避免旧书误报）。
            if (!appearanceOrders.TryGetValue((type, id), out var orders) || orders.Count == 0)
                return true;
            return orders.Any(order => order <= currentOrder);
        }

        var result = new HashSet<(EntityType, string)>();
        foreach (var c in novel.Characters)
            if (Exists(EntityType.Character, c.Id))
                result.Add((EntityType.Character, c.Id));
        foreach (var f in novel.Factions)
            if (Exists(EntityType.Faction, f.Id))
                result.Add((EntityType.Faction, f.Id));
        foreach (var l in novel.Locations)
            if (Exists(EntityType.Location, l.Id))
                result.Add((EntityType.Location, l.Id));
        foreach (var i in novel.Items)
            if (Exists(EntityType.Item, i.Id))
                result.Add((EntityType.Item, i.Id));
        foreach (var p in novel.Plotlines)
            if (Exists(EntityType.Plotline, p.Id))
                result.Add((EntityType.Plotline, p.Id));
        foreach (var s in novel.Scenes)
            if (Exists(EntityType.Scene, s.Id))
                result.Add((EntityType.Scene, s.Id));
        return result;
    }

    private static IReadOnlyDictionary<string, int> BuildChapterOrder(Novel novel, Chapter chapter)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in novel.Chapters)
            map[item.Id] = item.Order;
        map[chapter.Id] = chapter.Order;
        return map;
    }

    /// <summary>
    /// as-of 状态：有 ≤ 当前章的 Committed 变化则按变化；未来有变化而当前章没有记录时返回 null
    /// （不拿未来快照回溯），完全没有变化记录时才回退当前快照。
    /// </summary>
    private static T? ResolveStatus<T>(
        EntityTimelineView view,
        EntityType type,
        string id,
        IReadOnlyDictionary<string, int> chapterOrder,
        int currentOrder,
        T current
    )
        where T : struct, Enum
    {
        var raw = view.GetStatusAsOf(type, id, chapterOrder, currentOrder, current.ToString());
        if (raw is null)
            return null;
        return StateEffectValidator.TryParseStatus(type, raw, out var parsed) && parsed is T value
            ? value
            : null;
    }

    private static HashSet<string> BuildDeceasedAsOf(
        Novel novel,
        EntityTimelineView view,
        IReadOnlyDictionary<string, int> chapterOrder,
        int currentOrder
    )
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var character in novel.Characters)
        {
            if (
                ResolveStatus(
                    view,
                    EntityType.Character,
                    character.Id,
                    chapterOrder,
                    currentOrder,
                    character.Status
                ) == CharacterStatus.Deceased
            )
                result.Add(character.Id);
        }
        return result;
    }

    private static IEnumerable<(EntityType Type, string Id)> SceneReferences(
        IReadOnlyList<SceneDefinition> scenes,
        Chapter chapter
    )
    {
        foreach (var scene in scenes)
        {
            foreach (var id in scene.ParticipantIds)
                yield return (EntityType.Character, id);
            if (!string.IsNullOrWhiteSpace(scene.LocationId))
                yield return (EntityType.Location, scene.LocationId);
            foreach (var id in scene.ItemIds)
                yield return (EntityType.Item, id);
            foreach (var id in scene.PlotlineIds)
                yield return (EntityType.Plotline, id);
        }
        foreach (var id in chapter.CharacterIds)
            yield return (EntityType.Character, id);
        foreach (var id in chapter.PlotlineIds)
            yield return (EntityType.Plotline, id);
    }

    /// <summary>
    /// 每条情节线在本章（含）之前的最后章序：章节引用与场景引用一次扫描。
    /// 原实现按线逐个扫全书，且每线都重建一次 Id→Order 映射（O(P×C)）。
    /// </summary>
    private static Dictionary<string, int> BuildLastPlotlineOrders(
        Novel novel,
        IReadOnlyDictionary<string, int> chapterOrder,
        int currentOrder
    )
    {
        var last = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var chapter in novel.Chapters)
        {
            if (chapter.Order > currentOrder)
                continue;
            foreach (var id in chapter.PlotlineIds)
                Bump(id, chapter.Order);
        }
        foreach (var scene in novel.Scenes)
        {
            if (
                scene.ChapterId is not { } chapterId
                || !chapterOrder.TryGetValue(chapterId, out var order)
                || order > currentOrder
            )
                continue;
            foreach (var id in scene.PlotlineIds)
                Bump(id, order);
        }
        return last;

        void Bump(string id, int order)
        {
            if (!last.TryGetValue(id, out var previous) || order > previous)
                last[id] = order;
        }
    }

    /// <summary>
    /// 情节线在“当前章”时是否已收口：解决章 ≤ 当前章，或显式已解决/放弃。
    /// 解决章解析不到（章节被删）按已收口处理，不制造假警告。
    /// </summary>
    private static bool IsPlotlineClosedAsOf(
        Plotline plotline,
        IReadOnlyDictionary<string, int> chapterOrder,
        int currentOrder
    )
    {
        if (plotline.Status == PlotlineStatus.Abandoned)
            return true;
        if (!string.IsNullOrEmpty(plotline.ResolvedAtChapterId))
            return !chapterOrder.TryGetValue(plotline.ResolvedAtChapterId, out var order)
                || order <= currentOrder;
        return plotline.Status == PlotlineStatus.Resolved;
    }
}
