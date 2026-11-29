using Core.Data;
using Xunit;

namespace Core.Tests;

/// <summary>
/// 本地 quick scan 只用于 L1/Hook 的非常轻量召回；泛词不能在这里再次制造 AI 味误报。
/// </summary>
public sealed class WritingProfileAiScanTests
{
    [Fact]
    public void GenericNarrativeWords_DoNotRaiseDensity()
    {
        Assert.Equal(0, WritingProfile.ScanAiBuzzwordDensity("他格局很大，持久的努力。"));
    }

    [Fact]
    public void StrongEnterpriseJargon_StillRaisesDensity()
    {
        Assert.True(WritingProfile.ScanAiBuzzwordDensity("此外，这件事至关重要。") > 0);
    }
}
