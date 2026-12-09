using System.Numerics.Tensors;

namespace Core.Vector;

/// <summary>
/// 向量算术唯一实现：点积、范数、余弦相似度。
/// 全部走 <see cref="TensorPrimitives"/>（SIMD 分块 + 标量尾部由运行时处理），
/// 调用方不再各自手写标量循环——同一口径、同一精度、同一性能特征。
/// </summary>
public static class VectorMath
{
    /// <summary>计算两个等长向量的点积；长度不一致或为空返回 0。</summary>
    public static double Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b) =>
        a.Length == b.Length && a.Length > 0 ? TensorPrimitives.Dot(a, b) : 0d;

    /// <summary>L2 范数；空向量返回 0。</summary>
    public static double Norm(ReadOnlySpan<float> v) => v.IsEmpty ? 0d : TensorPrimitives.Norm(v);

    /// <summary>是否全零向量（未配置 embedding 的降级信号）；空向量视为零。</summary>
    public static bool IsZero(ReadOnlySpan<float> v) => v.IndexOfAnyExcept(0f) < 0;

    /// <summary>
    /// 余弦相似度，范围 [-1, 1]。
    /// 长度不一致、空向量、零向量、范数过小一律返回 0（与既有调用方约定一致）。
    /// </summary>
    public static double CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length || a.IsEmpty || IsZero(a) || IsZero(b))
            return 0d;

        var denom = Norm(a) * Norm(b);
        return denom < 1e-10 ? 0d : TensorPrimitives.Dot(a, b) / denom;
    }
}
