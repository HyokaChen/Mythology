using Core.Cloud;
using Core.Data;
using Plugins.NovelTools.Tools;
using Xunit;

namespace NovelTools.Tests;

public sealed class ApplySettingProposalToolTests
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(
        System.Text.Json.JsonSerializerDefaults.Web
    )
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.KebabCaseLower,
    };

    [Fact]
    public async Task CreateCharacter_FromEntityDraft()
    {
        var store = new FakeNovelStore();
        var tool = new ApplySettingProposalTool(store);
        var proposal = new ReviewProposal(
            "sp_1",
            "create",
            new ReviewArtifact("setting-entity", EntityType: "character", EntityId: ""),
            "正文出现新角色",
            EntityName: "亚里克",
            EntityDraft: new Dictionary<string, string>
            {
                ["role"] = "supporting",
                ["personality"] = "沉默",
            }
        );
        using var args = System.Text.Json.JsonDocument.Parse(
            System.Text.Json.JsonSerializer.Serialize(
                new Dictionary<string, object?> { ["novel-id"] = "n1", ["proposal"] = proposal },
                Json
            )
        );

        var result = await tool.ExecuteAsync("call", args.RootElement, CancellationToken.None);

        Assert.False(result.IsError, string.Join(" | ", result.Content.Select(c => c.ToString())));
        var characters = await store.GetCharacters("n1");
        Assert.Contains(characters, c => c.Name == "亚里克" && c.Role == CharacterRole.Supporting);
    }

    [Fact]
    public async Task UpdateRelationship_FromCompositeId()
    {
        var store = new FakeNovelStore();
        await store.SaveCharacter(
            new Character
            {
                NovelId = "n1",
                Id = "c1",
                Name = "甲",
            }
        );
        await store.SaveCharacter(
            new Character
            {
                NovelId = "n1",
                Id = "c2",
                Name = "乙",
            }
        );
        await store.SaveRelationship(
            new Relationship
            {
                NovelId = "n1",
                Id = "r1",
                CharacterAId = "c1",
                CharacterBId = "c2",
                Type = RelationshipType.Friend,
                Strength = RelationshipStrength.Medium,
            }
        );
        var tool = new ApplySettingProposalTool(store);
        var proposal = new ReviewProposal(
            "sp_3",
            "update",
            new ReviewArtifact(
                "setting-entity",
                EntityType: "relationship",
                EntityId: "c1|Friend|c2"
            ),
            "关系增强",
            FieldPatches: [new ReviewFieldPatch("strength", "set", To: "Strong")]
        );
        using var args = System.Text.Json.JsonDocument.Parse(
            System.Text.Json.JsonSerializer.Serialize(
                new Dictionary<string, object?> { ["novel-id"] = "n1", ["proposal"] = proposal },
                Json
            )
        );

        var result = await tool.ExecuteAsync("call", args.RootElement, CancellationToken.None);

        Assert.False(result.IsError, string.Join(" | ", result.Content.Select(c => c.ToString())));
        var relationships = await store.GetRelationshipsByNovel("n1");
        Assert.Equal(RelationshipStrength.Strong, relationships.Single(r => r.Id == "r1").Strength);
    }

    [Fact]
    public async Task UpdateCharacterStatus_GoesThroughOntologyStateChange()
    {
        var store = new FakeNovelStore();
        await store.SaveNovel(new Novel { Id = "n1", Title = "测试小说" });
        await store.SaveCharacter(
            new Character
            {
                NovelId = "n1",
                Id = "c1",
                Name = "甲",
                Status = CharacterStatus.Active,
            }
        );
        await store.SaveChapter(
            new Chapter
            {
                NovelId = "n1",
                Id = "ch_1",
                Order = 1,
                Title = "第一章",
                Status = ChapterStatus.Draft,
            }
        );
        var tool = new ApplySettingProposalTool(store);
        var proposal = new ReviewProposal(
            "sp_status",
            "update",
            new ReviewArtifact("setting-entity", EntityType: "character", EntityId: "c1"),
            "正文明确死亡",
            FieldPatches: [new ReviewFieldPatch("status", "set", From: "active", To: "deceased")],
            Evidence: new ReviewEvidence("text", Quote: "甲倒在地上"),
            ApplyTool: "record_evolution",
            SourceChapterId: "ch_1"
        );
        using var args = System.Text.Json.JsonDocument.Parse(
            System.Text.Json.JsonSerializer.Serialize(
                new Dictionary<string, object?> { ["novel-id"] = "n1", ["proposal"] = proposal },
                Json
            )
        );

        var result = await tool.ExecuteAsync("call", args.RootElement, CancellationToken.None);

        Assert.False(result.IsError, string.Join(" | ", result.Content.Select(c => c.ToString())));
        var changes = await store.GetEntityStateChanges("n1");
        var change = Assert.Single(changes);
        Assert.Equal("c1", change.TargetId);
        Assert.Equal(EvolutionAspect.Status, change.Aspect);
        Assert.Equal(ChangeLifecycle.Pending, change.Lifecycle);
        Assert.Contains("甲", change.EvidenceQuote);
        // 草稿章只登记 Pending，不提前改当前快照；发布时由 ChapterLifecycleService 应用。
        Assert.Equal(CharacterStatus.Active, (await store.GetCharacter("n1", "c1"))!.Status);
    }

    [Fact]
    public async Task UpdateCharacterStatus_WithoutSourceChapter_Rejects()
    {
        var store = new FakeNovelStore();
        await store.SaveCharacter(
            new Character
            {
                NovelId = "n1",
                Id = "c1",
                Name = "甲",
                Status = CharacterStatus.Active,
            }
        );
        var tool = new ApplySettingProposalTool(store);
        var proposal = new ReviewProposal(
            "sp_status",
            "update",
            new ReviewArtifact("setting-entity", EntityType: "character", EntityId: "c1"),
            "状态变化",
            FieldPatches: [new ReviewFieldPatch("status", "set", To: "deceased")]
        );
        using var args = System.Text.Json.JsonDocument.Parse(
            System.Text.Json.JsonSerializer.Serialize(
                new Dictionary<string, object?> { ["novel-id"] = "n1", ["proposal"] = proposal },
                Json
            )
        );

        var result = await tool.ExecuteAsync("call", args.RootElement, CancellationToken.None);

        Assert.True(result.IsError);
        Assert.Equal(CharacterStatus.Active, (await store.GetCharacter("n1", "c1"))!.Status);
    }

    [Fact]
    public async Task RemoveParticipant_FromScene()
    {
        var store = new FakeNovelStore();
        await store.SaveCharacter(
            new Character
            {
                NovelId = "n1",
                Id = "c1",
                Name = "甲",
            }
        );
        await store.SaveCharacter(
            new Character
            {
                NovelId = "n1",
                Id = "c2",
                Name = "乙",
            }
        );
        await store.SaveScene(
            new SceneDefinition
            {
                NovelId = "n1",
                Id = "s1",
                Title = "墓园",
                ParticipantIds = ["c1", "c2"],
            }
        );
        var tool = new ApplySettingProposalTool(store);
        var proposal = new ReviewProposal(
            "sp_2",
            "update",
            new ReviewArtifact("setting-entity", EntityType: "scene", EntityId: "s1"),
            "死亡角色仍在场景",
            FieldPatches: [new ReviewFieldPatch("participant-ids", "remove", To: "c1")]
        );
        using var args = System.Text.Json.JsonDocument.Parse(
            System.Text.Json.JsonSerializer.Serialize(
                new Dictionary<string, object?> { ["novel-id"] = "n1", ["proposal"] = proposal },
                Json
            )
        );

        var result = await tool.ExecuteAsync("call", args.RootElement, CancellationToken.None);

        Assert.False(result.IsError, string.Join(" | ", result.Content.Select(c => c.ToString())));
        var scenes = await store.GetScenesByNovel("n1");
        Assert.Equal(["c2"], scenes.Single(s => s.Id == "s1").ParticipantIds);
    }
}
