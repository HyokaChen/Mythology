using System.Security.Cryptography;
using System.Text;
using Core.Cloud;
using Core.Data;

namespace CloudDiagnosis;

/// <summary>
/// 章节集指纹（幂等键共用收口）：target + 最近 ≤3 章 previous 的确定性摘要。
/// 长度前缀避免拼接歧义；含 ClientChapterRef/Order/Role 覆盖章节排序与角色变化，
/// 含 plotline-ids 覆盖“只改细纲情节线、不改正文”的请求（否则命中旧幂等结果）。
/// DiagnosisScheduler 与 ContextSnapshotCache 两侧同式——前文改写（目标章未动）→ 新键。
/// </summary>
internal static class ChapterSetFingerprint
{
    /// <summary>完整 SHA-256（64 hex）替代 8 hex 截断，消除 32bit 碰撞面（键长仍远低于服务端 200 上限）。</summary>
    internal static string Compute(IReadOnlyList<ChapterInput> chapters)
    {
        var payload = string.Join(
            '\n',
            chapters.Select(c =>
                $"{c.ClientChapterRef}:{c.Order}:{c.Role}:{c.Content.Length}:"
                + $"{string.Join(",", c.PlotlineIds ?? [])}:{c.Content}"
            )
        );
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    /// <summary>本地章节集指纹（快照 stale 用）：ID + 当前 order + 正文长度 + 正文。</summary>
    internal static string Compute(IReadOnlyList<Chapter> chapters)
    {
        var payload = string.Join(
            '\n',
            chapters
                .OrderBy(c => c.Order)
                .ThenBy(c => c.Id, StringComparer.Ordinal)
                .Select(c => $"{c.Id}:{c.Order}:{c.Content.Length}:{c.Content}")
        );
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }
}
