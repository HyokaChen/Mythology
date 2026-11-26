using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Core.Cloud;
using Core.Data;
using Core.Evolution;
using Core.Shared;
using Core.Tools;
using Core.Vector;
using EntityTypeEnum = Core.Data.EntityType;

namespace Plugins.NovelTools.Tools;

/// <summary>
/// 应用设定提案：create / update / remove / relationship 全部走同一入口。
/// update 仍复用 EntityFieldWriter（字段白名单、成员双写、落盘、索引）；
/// create 先构造目标实体，再应用 entity-draft 字段。
/// </summary>
public sealed class ApplySettingProposalTool(INovelStore store, RetrievalKernel? kernel = null)
    : AgentTool<ApplySettingProposalParams, ApplySettingProposalDetails>
{
    private static readonly JsonNamingPolicy Kebab = JsonNamingPolicy.KebabCaseLower;

    public override string Name => "apply_setting_proposal";
    public override string[] Aliases => ["应用设定提案", "接受设定建议"];
    public override string[] ExampleQueries => ["应用这条设定检查建议"];
    public override string Label => "应用设定提案";
    public override string Description =>
        "应用 setup.check 的字段级设定提案（create/update/remove/relationship）。"
        + "写入走 INovelStore；不会绕过字段白名单。";
    public override ToolCategory Category => ToolCategory.EntityCrud;
    public override ToolExecutionMode ExecutionMode => ToolExecutionMode.Sequential;

    public override async Task<AgentToolResult<ApplySettingProposalDetails>> ExecuteAsync(
        string toolCallId,
        ApplySettingProposalParams args,
        CancellationToken ct,
        IProgress<AgentToolResult<ApplySettingProposalDetails>>? onUpdate = null
    )
    {
        ThrowIfCancelled(ct);
        if (string.IsNullOrWhiteSpace(args.NovelId) || args.Proposal is null)
            return Error("需要 novel-id 与 proposal。");

        var proposal = args.Proposal;
        var entityType = ParseType(proposal.Artifact?.EntityType);
        if (entityType is null)
            return Error($"不支持的实体类型：{proposal.Artifact?.EntityType}");

        // 自动应用也是 AI 来源：写本体 journal 时带上提案 ID/证据，便于审计回溯。
        using var ontologyScope = OntologyWriteContext.Begin(
            AuditSource.Ai,
            Name,
            evidence: proposal.Evidence?.Quote ?? proposal.Evidence?.Detail,
            proposalId: proposal.ProposalId
        );

        try
        {
            if (proposal.Kind == "create")
                return await CreateAsync(args.NovelId, entityType.Value, proposal, ct);
            if (proposal.Kind == "update" || proposal.Kind == "remove")
                return await UpdateAsync(args.NovelId, entityType.Value, proposal, ct);
            return Error($"暂不支持的提案类型：{proposal.Kind}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error($"应用设定提案失败：{ex.Message}");
        }
    }

    private async Task<AgentToolResult<ApplySettingProposalDetails>> CreateAsync(
        string novelId,
        EntityType type,
        ReviewProposal proposal,
        CancellationToken ct
    )
    {
        var draft = proposal.EntityDraft ?? new Dictionary<string, string>();
        var entity = CreateEntity(type, novelId, draft, proposal.EntityName);
        if (entity is null)
            return Error($"无法创建 {type}。");

        var patches = ToPatches(
            entity,
            draft
                .Where(kv => kv.Key is not ("name" or "title" or "source-id" or "target-id"))
                .Select(kv => new ReviewFieldPatch(kv.Key, "set", null, kv.Value))
                .ToArray()
        );
        var before = EntityFieldWriter.CaptureMembership(entity);
        var changes = await EntityFieldWriter.ApplyAsync(store, novelId, entity, type, patches, ct);
        await EntityFieldWriter.SaveAsync(store, entity, before, ct);
        await EntityFieldWriter.IndexAsync(kernel, entity, ct);
        return Success(
            entity.Id,
            $"已创建 {type}「{EntityFieldWriter.DisplayName(entity)}」：{string.Join("；", changes)}"
        );
    }

    private async Task<AgentToolResult<ApplySettingProposalDetails>> UpdateAsync(
        string novelId,
        EntityType type,
        ReviewProposal proposal,
        CancellationToken ct
    )
    {
        var entity = await LoadAsync(novelId, type, proposal.Artifact?.EntityId, ct);
        if (entity is null)
            return Error(
                $"实体不存在：{proposal.Artifact?.EntityType}:{proposal.Artifact?.EntityId}"
            );

        // status 不能直接改字段：必须走 record_evolution，才能生成 EntityStateChange，
        // 让出场连续性/as-of/素材边界共享同一条审计事实。
        if (TryGetStatusPatch(proposal, out var statusPatch))
            return await UpdateStatusAsync(novelId, type, entity, proposal, statusPatch, ct);

        var patches = ToPatches(entity, proposal.FieldPatches ?? []);
        if (patches.Count == 0)
            return Error("提案没有可应用字段。");

        var before = EntityFieldWriter.CaptureMembership(entity);
        var changes = await EntityFieldWriter.ApplyAsync(store, novelId, entity, type, patches, ct);
        await EntityFieldWriter.SaveAsync(store, entity, before, ct);
        await EntityFieldWriter.IndexAsync(kernel, entity, ct);
        return Success(
            entity.Id,
            $"已更新 {type}「{EntityFieldWriter.DisplayName(entity)}」：{string.Join("；", changes)}"
        );
    }

    /// <summary>
    /// 状态字段必须走 record_evolution：它会创建 EntityStateChange（草稿章 Pending，
    /// 已发布章立即补记），而不是只改当前快照。否则出场矩阵/as-of 看不到这次死亡。
    /// </summary>
    private async Task<AgentToolResult<ApplySettingProposalDetails>> UpdateStatusAsync(
        string novelId,
        EntityType type,
        Entity entity,
        ReviewProposal proposal,
        ReviewFieldPatch patch,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(proposal.SourceChapterId))
            return Error("状态变化缺少来源章（source-chapter-id），不能绕过本体审计直接改快照。");
        if (string.IsNullOrWhiteSpace(patch.To))
            return Error("状态变化缺少目标值（to）。");

        var evolution = new RecordEvolutionTool(store);
        var result = await evolution.ExecuteAsync(
            "apply_setting_proposal",
            new RecordEvolutionParams
            {
                NovelId = novelId,
                TargetId = entity.Id,
                TargetType = type,
                ChapterId = proposal.SourceChapterId,
                Aspect = EvolutionAspect.Status,
                From = patch.From,
                To = patch.To,
                Evidence = proposal.Evidence?.Quote ?? proposal.Evidence?.Detail,
                Summary = proposal.Reason,
                ProposalId = proposal.ProposalId,
            },
            ct
        );

        var text = string.Join(" ", result.Content.Select(c => c.ToString()));
        if (result.IsError)
            return Error(text);

        return new AgentToolResult<ApplySettingProposalDetails>
        {
            Content = [new TextContent(text)],
            Details = new ApplySettingProposalDetails
            {
                Applied = true,
                EntityId = entity.Id,
            },
        };
    }

    private static bool TryGetStatusPatch(
        ReviewProposal proposal,
        out ReviewFieldPatch patch
    )
    {
        patch = null!;
        var patches = proposal.FieldPatches ?? [];
        if (patches.Count != 1)
            return false;
        var candidate = patches[0];
        if (
            !string.Equals(candidate.Field, "status", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(candidate.Operation, "set", StringComparison.OrdinalIgnoreCase)
        )
            return false;
        patch = candidate;
        return true;
    }

    private static Entity? CreateEntity(
        EntityType type,
        string novelId,
        IReadOnlyDictionary<string, string> draft,
        string? fallbackName
    )
    {
        var name = draft.GetValueOrDefault("name")
            ?? draft.GetValueOrDefault("title")
            ?? fallbackName
            ?? "";
        return type switch
        {
            EntityTypeEnum.Character => new Character { NovelId = novelId, Name = name },
            EntityTypeEnum.Faction => new Faction { NovelId = novelId, Name = name },
            EntityTypeEnum.Location => new Location { NovelId = novelId, Name = name },
            EntityTypeEnum.Plotline => new Plotline { NovelId = novelId, Name = name },
            EntityTypeEnum.Scene => new SceneDefinition { NovelId = novelId, Title = name },
            EntityTypeEnum.Item => new Item { NovelId = novelId, Name = name },
            EntityTypeEnum.Relationship => new Relationship
            {
                NovelId = novelId,
                CharacterAId = draft.GetValueOrDefault("source-id")
                    ?? draft.GetValueOrDefault("character-a-id")
                    ?? "",
                CharacterBId = draft.GetValueOrDefault("target-id")
                    ?? draft.GetValueOrDefault("character-b-id")
                    ?? "",
                Description = draft.GetValueOrDefault("description") ?? "",
            },
            _ => null,
        };
    }

    private async Task<Entity?> LoadAsync(
        string novelId,
        EntityType type,
        string? rawId,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(rawId))
            return null;
        if (type == EntityTypeEnum.Relationship)
        {
            var parts = rawId.Split('|');
            if (parts.Length == 3)
            {
                var relationships = await store.GetRelationshipsByNovel(novelId, ct);
                return relationships.FirstOrDefault(r =>
                    r.CharacterAId == parts[0]
                    && string.Equals(
                        r.Type.ToString(),
                        parts[1],
                        StringComparison.OrdinalIgnoreCase
                    )
                    && r.CharacterBId == parts[2]
                );
            }
            return await store.GetRelationship(novelId, rawId, ct);
        }
        var lookup = await NovelReferenceResolver.EntityAsync(store, novelId, type, rawId, ct);
        return lookup.Value;
    }

    private static IReadOnlyList<EntityFieldPatch> ToPatches(
        Entity entity,
        IReadOnlyList<ReviewFieldPatch> patches
    ) => patches.Select(p => ToPatch(entity, p)).ToArray();

    private static EntityFieldPatch ToPatch(Entity entity, ReviewFieldPatch patch)
    {
        var property = entity
            .GetType()
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(prop =>
                string.Equals(
                    Kebab.ConvertName(prop.Name),
                    patch.Field,
                    StringComparison.OrdinalIgnoreCase
                ) || string.Equals(prop.Name, patch.Field, StringComparison.OrdinalIgnoreCase)
            );
        var isList =
            property is not null
            && typeof(IEnumerable<string>).IsAssignableFrom(property.PropertyType)
            && property.PropertyType != typeof(string);
        if (patch.Operation == "remove")
        {
            var current = property?.GetValue(entity) as IEnumerable<string> ?? [];
            var remaining = current.Where(v => v != patch.To).ToArray();
            return new EntityFieldPatch { Field = patch.Field, Values = remaining.ToList() };
        }
        if (patch.Operation == "clear")
            return new EntityFieldPatch
            {
                Field = patch.Field,
                Value = isList ? null : "",
                Values = isList ? [] : null,
            };
        if (isList)
            return new EntityFieldPatch
            {
                Field = patch.Field,
                Values = patch.To is null ? [] : [patch.To],
            };
        return new EntityFieldPatch { Field = patch.Field, Value = patch.To ?? "" };
    }

    private static EntityType? ParseType(string? raw) =>
        Enum.TryParse<EntityType>(raw, ignoreCase: true, out var type) ? type : null;

    private static AgentToolResult<ApplySettingProposalDetails> Success(
        string entityId,
        string message
    ) =>
        new()
        {
            Content = [new TextContent(message)],
            Details = new ApplySettingProposalDetails { Applied = true, EntityId = entityId },
        };

    private static AgentToolResult<ApplySettingProposalDetails> Error(string message) =>
        new()
        {
            Content = [new TextContent(message)],
            IsError = true,
            Details = new ApplySettingProposalDetails { Applied = false },
        };
}

public sealed record ApplySettingProposalParams
{
    [Description("小说项目 ID")]
    public string NovelId { get; init; } = "";

    [Description("setup.check 返回的 proposal 对象")]
    public ReviewProposal? Proposal { get; init; }
}

public sealed record ApplySettingProposalDetails
{
    public bool Applied { get; init; }
    public string EntityId { get; init; } = "";
}
