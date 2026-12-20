using Xunit;

namespace StabilityHarness.Tests;

public class VsaCoreTests
{
    [Fact]
    public void EncodeText_IsDeterministicAndBipolar()
    {
        const int dimension = 257;
        var first = VSA.VsaCore.EncodeText("system prompt invariant", dimension);
        var second = VSA.VsaCore.EncodeText("system prompt invariant", dimension);

        Assert.Equal(dimension, first.Length);
        Assert.Equal(first, second);
        Assert.All(first, v => Assert.True(v is 1 or -1));
    }

    [Fact]
    public void EncodeText_SimilarTexts_RetainHigherSimilarityThanUnrelated()
    {
        const int dimension = 10_000;
        var baseText = VSA.VsaCore.EncodeText(
            "the quick brown fox jumps over the lazy dog",
            dimension
        );
        var similarText = VSA.VsaCore.EncodeText(
            "the quick brown fox jumps over the lazy cat",
            dimension
        );
        var unrelatedText = VSA.VsaCore.EncodeText(
            "alpha beta gamma delta epsilon zeta eta",
            dimension
        );

        var similar = VSA.VsaCore.CosineSimilarity(baseText, similarText);
        var unrelated = VSA.VsaCore.CosineSimilarity(baseText, unrelatedText);
        Assert.True(similar > unrelated, $"similar={similar} unrelated={unrelated}");
    }

    [Fact]
    public void EncodeText_LongText_DoesNotOverflowVectorAccumulator()
    {
        const int dimension = 10_003;
        var vectors = VSA.VsaCore.EncodeText(new string('a', 35_000), dimension);

        Assert.Equal(dimension, vectors.Length);
        Assert.All(vectors, v => Assert.True(v is 1 or -1));
    }
}
