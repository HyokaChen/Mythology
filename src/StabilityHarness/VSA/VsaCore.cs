using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace StabilityHarness.VSA;

public static class VsaCore
{
    private static readonly Random _rng = new();
    private static readonly Vector128<short>[] SignBlockTable = CreateSignBlockTable();
    private const ulong FnvOffset = 0xcbf29ce484222325;
    private const ulong FnvPrime = 0x100000001b3;

    // 每个 short 车道累计 ±1；超过 30000 个 trigram 先落到 int 桶，避免 short 溢出。
    private const int MaxVectorTrigrams = 30_000;

    private static Vector128<short>[] CreateSignBlockTable()
    {
        var table = new Vector128<short>[256];
        for (var mask = 0; mask < 256; mask++)
        {
            table[mask] = Vector128.Create(
                (short)((mask & 1) != 0 ? 1 : -1),
                (short)((mask & 2) != 0 ? 1 : -1),
                (short)((mask & 4) != 0 ? 1 : -1),
                (short)((mask & 8) != 0 ? 1 : -1),
                (short)((mask & 16) != 0 ? 1 : -1),
                (short)((mask & 32) != 0 ? 1 : -1),
                (short)((mask & 64) != 0 ? 1 : -1),
                (short)((mask & 128) != 0 ? 1 : -1)
            );
        }
        return table;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Bind(ReadOnlySpan<sbyte> a, ReadOnlySpan<sbyte> b, Span<sbyte> result)
    {
        for (var i = 0; i < a.Length; i++)
            result[i] = (sbyte)(a[i] * b[i]);
    }

    public static sbyte[] Bind(ReadOnlySpan<sbyte> a, ReadOnlySpan<sbyte> b)
    {
        var result = new sbyte[a.Length];
        Bind(a, b, result);
        return result;
    }

    public static sbyte[] Bundle(IReadOnlyList<sbyte[]> vectors, int dimension)
    {
        var accum = new int[dimension];
        foreach (var vec in vectors)
            for (var i = 0; i < dimension; i++)
                accum[i] += vec[i];

        var result = new sbyte[dimension];
        for (var i = 0; i < dimension; i++)
            result[i] = accum[i] >= 0 ? (sbyte)1 : (sbyte)-1;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double CosineSimilarity(ReadOnlySpan<sbyte> a, ReadOnlySpan<sbyte> b)
    {
        long dot = 0;
        for (var i = 0; i < a.Length; i++)
            dot += (long)a[i] * b[i];
        return (double)dot / a.Length;
    }

    public static sbyte[] GenerateRandomVector(int dimension)
    {
        var result = new sbyte[dimension];
        for (var i = 0; i < dimension; i++)
            result[i] = _rng.Next(2) == 0 ? (sbyte)1 : (sbyte)-1;
        return result;
    }

    public static sbyte[] GenerateRandomVector(int dimension, Random rng)
    {
        var result = new sbyte[dimension];
        for (var i = 0; i < dimension; i++)
            result[i] = rng.Next(2) == 0 ? (sbyte)1 : (sbyte)-1;
        return result;
    }

    public static sbyte[] EncodeText(string text, int dimension)
    {
        if (string.IsNullOrEmpty(text))
            return new sbyte[dimension];

        var lower = text.ToLowerInvariant();
        if (lower.Length < 3)
        {
            var seed = Fnv1a64(lower);
            return GenerateRandomVector(dimension, new Random((int)(seed & 0x7FFFFFFF)));
        }

        var blocks = (dimension + 7) >> 3;
        var vectorAccum = new Vector128<short>[blocks];
        var accum = new int[dimension];
        var trigrams = 0;

        for (var i = 0; i <= lower.Length - 3; i++)
        {
            // 只取低字节，保持原有 FNV trigram 哈希口径。
            var hash = FnvOffset;
            hash = unchecked((hash ^ (byte)lower[i]) * FnvPrime);
            hash = unchecked((hash ^ (byte)lower[i + 1]) * FnvPrime);
            hash = unchecked((hash ^ (byte)lower[i + 2]) * FnvPrime);
            var state = hash | 1UL;

            for (var block = 0; block < blocks; )
            {
                state = MixState(state);
                var remaining = Math.Min(8, blocks - block);
                for (var k = 0; k < remaining; k++, block++)
                    vectorAccum[block] += SignBlockTable[(byte)(state >> (k << 3))];
            }

            if (++trigrams == MaxVectorTrigrams)
            {
                FlushVectors(vectorAccum, accum, dimension);
                trigrams = 0;
            }
        }

        if (trigrams > 0)
            FlushVectors(vectorAccum, accum, dimension);

        var result = new sbyte[dimension];
        for (var i = 0; i < dimension; i++)
            result[i] = accum[i] >= 0 ? (sbyte)1 : (sbyte)-1;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong MixState(ulong state)
    {
        state ^= state << 13;
        state ^= state >> 7;
        state ^= state << 17;
        return state;
    }

    private static void FlushVectors(Vector128<short>[] vectorAccum, int[] accum, int dimension)
    {
        for (var block = 0; block < vectorAccum.Length; block++)
        {
            var vector = vectorAccum[block];
            var offset = block << 3;
            for (var lane = 0; lane < 8 && offset + lane < dimension; lane++)
                accum[offset + lane] += vector.GetElement(lane);
            vectorAccum[block] = Vector128<short>.Zero;
        }
    }

    private static ulong Fnv1a64(ReadOnlySpan<char> s)
    {
        var hash = FnvOffset;
        foreach (var t in s)
        {
            hash ^= (byte)t;
            hash *= FnvPrime;
        }
        return hash;
    }

    private static ulong Fnv1a64(string s)
    {
        var hash = FnvOffset;
        foreach (var c in s)
        {
            hash ^= (byte)c;
            hash *= FnvPrime;
        }
        return hash;
    }
}
