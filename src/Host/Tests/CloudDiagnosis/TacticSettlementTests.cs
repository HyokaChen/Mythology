using CloudDiagnosis;
using Core.Agent;
using Xunit;

namespace Host.Tests.CloudDiagnosis;

/// <summary>战术结算按 chapter ID 的当前 order 判断，重排后不落到错误章。</summary>
public sealed class TacticSettlementTests
{
    [Fact]
    public void ReorderedChapter_UsesCurrentOrder_NotInjectionOrder()
    {
        // 注入时 ch2 是第 5 章；重排后 ch2 变成第 1 章，当前写 ch1（第 2 章）。
        var pending = new PendingInjection("t1", "A-3", "n1", "ch2", 5);
        var orderById = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["ch1"] = 2,
            ["ch2"] = 1,
        };

        Assert.True(WritingFlowHook.IsEarlierInjection(pending, orderById, "ch1", 2));
        Assert.False(WritingFlowHook.IsEarlierInjection(pending, orderById, "ch2", 1));
    }

    [Fact]
    public void LegacyPendingWithoutChapterId_UsesRecordedOrder()
    {
        var pending = new PendingInjection("t1", "A-3", "n1", "", 5);
        var orderById = new Dictionary<string, int>(StringComparer.Ordinal);

        Assert.True(WritingFlowHook.IsEarlierInjection(pending, orderById, "ch9", 9));
        Assert.False(WritingFlowHook.IsEarlierInjection(pending, orderById, "ch2", 2));
    }

    [Fact]
    public void MissingChapter_Abstains()
    {
        var pending = new PendingInjection("t1", "A-3", "n1", "deleted", 5);
        var orderById = new Dictionary<string, int>(StringComparer.Ordinal) { ["ch1"] = 1 };

        Assert.False(WritingFlowHook.IsEarlierInjection(pending, orderById, "ch2", 2));
    }
}
