using CloudDiagnosis;
using Core.Cloud;
using Xunit;

namespace Host.Tests.CloudDiagnosis;

/// <summary>章节集指纹：改正文或改细纲情节线都必须产生新幂等键。</summary>
public sealed class ChapterSetFingerprintTests
{
    [Fact]
    public void PlotlineIds_ChangeFingerprint()
    {
        var plain = new ChapterInput("ch_1", 1, "第一章", "target", "正文");
        var withIds = plain with { PlotlineIds = ["pl_1"] };

        Assert.NotEqual(Fingerprint(plain), Fingerprint(withIds));
    }

    [Fact]
    public void MissingAndEmptyPlotlineIds_AreEquivalent()
    {
        var missing = new ChapterInput("ch_1", 1, "第一章", "target", "正文");
        var empty = missing with { PlotlineIds = [] };

        Assert.Equal(Fingerprint(missing), Fingerprint(empty));
    }

    private static string Fingerprint(ChapterInput chapter) =>
        ChapterSetFingerprint.Compute([chapter]);
}
