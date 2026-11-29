using CloudDiagnosis;
using Core.Data;
using Xunit;

namespace Host.Tests.CloudDiagnosis;

/// <summary>创作阶段 cadence：Draft 静默、预写作不做正文评分、Revision/未指定保持全量。</summary>
public sealed class StageCadenceTests
{
    [Fact]
    public void Draft_IsSilent_ForAutomaticHarness()
    {
        var cadence = StageCadence.For(NovelStage.Draft);

        Assert.True(cadence.IsSilent);
        Assert.False(cadence.AllowProseDiagnosis);
        Assert.False(cadence.AllowHumanizer);
        Assert.False(cadence.AllowMaterialHints);
        Assert.False(cadence.AllowAutoSetupCheck);
        Assert.False(cadence.AllowAutoOutlineCheck);
    }

    [Theory]
    [InlineData(NovelStage.Spark)]
    [InlineData(NovelStage.Premise)]
    public void PreWritingStages_DoNotRunProseOrSettingsChecks(NovelStage stage)
    {
        var cadence = StageCadence.For(stage);

        Assert.True(cadence.IsSilent);
        Assert.False(cadence.AllowProseDiagnosis);
        Assert.False(cadence.AllowHumanizer);
        Assert.False(cadence.AllowMaterialHints);
        Assert.False(cadence.AllowAutoSetupCheck);
        Assert.False(cadence.AllowAutoOutlineCheck);
    }

    [Fact]
    public void Setup_AllowsSetupChecks_ButNotProseOrOutline()
    {
        var cadence = StageCadence.For(NovelStage.Setup);

        Assert.False(cadence.AllowProseDiagnosis);
        Assert.True(cadence.AllowAutoSetupCheck);
        Assert.False(cadence.AllowAutoOutlineCheck);
        Assert.False(cadence.AllowHumanizer);
        Assert.False(cadence.AllowMaterialHints);
    }

    [Fact]
    public void Outline_AllowsSetupAndOutlineChecks_ButNotProse()
    {
        var cadence = StageCadence.For(NovelStage.Outline);

        Assert.False(cadence.AllowProseDiagnosis);
        Assert.True(cadence.AllowAutoSetupCheck);
        Assert.True(cadence.AllowAutoOutlineCheck);
        Assert.False(cadence.AllowHumanizer);
        Assert.False(cadence.AllowMaterialHints);
    }

    [Theory]
    [InlineData(NovelStage.Revision)]
    [InlineData(NovelStage.Unspecified)]
    public void RevisionAndLegacy_AllowFullAutomaticHarness(NovelStage stage)
    {
        var cadence = StageCadence.For(stage);

        Assert.False(cadence.IsSilent);
        Assert.True(cadence.AllowProseDiagnosis);
        Assert.True(cadence.AllowHumanizer);
        Assert.True(cadence.AllowMaterialHints);
        Assert.True(cadence.AllowAutoSetupCheck);
        Assert.True(cadence.AllowAutoOutlineCheck);
    }

    [Theory]
    [InlineData("draft", NovelStage.Draft)]
    [InlineData("Draft", NovelStage.Draft)]
    [InlineData("正文连载", NovelStage.Draft)]
    [InlineData("revision", NovelStage.Revision)]
    [InlineData("大纲", NovelStage.Outline)]
    public void StageParser_AcceptsEnumKebabAndChinese(string raw, NovelStage expected)
    {
        Assert.True(NovelStageExtensions.TryParseNovelStage(raw, out var stage));
        Assert.Equal(expected, stage);
    }

    [Fact]
    public void StageParser_RejectsUnknown()
    {
        Assert.False(NovelStageExtensions.TryParseNovelStage("not-a-stage", out _));
    }
}
