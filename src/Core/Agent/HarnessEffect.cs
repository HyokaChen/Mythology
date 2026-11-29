using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Core.Data;
using ChatMessage = LlmTornado.Chat.ChatMessage;

namespace Core.Agent;

/// <summary>注入来源（用于 provenance 与失效）。</summary>
public enum HarnessEffectSource
{
    Unknown,
    Ontology,
    AutoCheck,
    Diagnosis,
    Hint,
    Humanizer,
    Forecast,
    Associative,
    Decision,
    Usage,
    Audit,
    System,
}

/// <summary>effect 作用域。</summary>
public enum HarnessEffectScope
{
    Book,
    Volume,
    Chapter,
    Scene,
    Session,
}

/// <summary>effect 所属平面；只有 Canon 可以硬阻断。</summary>
public enum HarnessEffectPlane
{
    Canon,
    Plan,
    Intent,
    Diagnosis,
}

/// <summary>UI/压缩可见性。</summary>
public enum HarnessEffectVisibility
{
    Internal,
    Author,
}

/// <summary>是否应触发下一轮 Assistant。</summary>
public enum HarnessEffectContinuation
{
    Suppress,
    Continue,
    Ask,
}

/// <summary>
/// 一条注入 effect 的生命周期元数据。消息本身仍是 ChatMessage；
/// effect 通过 <see cref="HarnessEffectRegistry"/> 关联，并随会话 JSONL 持久化。
/// </summary>
public sealed record HarnessEffect(
    string EffectId,
    HarnessEffectSource Source,
    string NovelId,
    HarnessEffectScope Scope,
    HarnessEffectPlane Plane,
    string SourceVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt = null,
    int? TtlChapters = null,
    HarnessEffectVisibility Visibility = HarnessEffectVisibility.Internal,
    HarnessEffectContinuation Continuation = HarnessEffectContinuation.Continue,
    int Priority = 0,
    string? Payload = null,
    IReadOnlyList<string>? InvalidationKeys = null,
    string? GroupKey = null
)
{
    /// <summary>null ExpiresAt = 不过期。</summary>
    public bool IsActive(DateTimeOffset now) => ExpiresAt is null || ExpiresAt > now;

    /// <summary>序列化为 JSONL DTO。</summary>
    public HarnessEffectEntry ToEntry() =>
        new()
        {
            EffectId = EffectId,
            Source = Source.ToString(),
            NovelId = NovelId,
            Scope = Scope.ToString(),
            Plane = Plane.ToString(),
            SourceVersion = SourceVersion,
            CreatedAt = CreatedAt,
            ExpiresAt = ExpiresAt,
            TtlChapters = TtlChapters,
            Visibility = Visibility.ToString(),
            Continuation = Continuation.ToString(),
            Priority = Priority,
            Payload = Payload,
            InvalidationKeys = InvalidationKeys?.ToList(),
            GroupKey = GroupKey,
        };

    /// <summary>从 JSONL DTO 恢复；未知枚举回退默认值，旧条目 null 兼容。</summary>
    public static HarnessEffect? FromEntry(HarnessEffectEntry? entry)
    {
        if (entry is null || string.IsNullOrWhiteSpace(entry.EffectId))
            return null;

        return new HarnessEffect(
            entry.EffectId,
            Parse(entry.Source, HarnessEffectSource.Unknown),
            entry.NovelId ?? "",
            Parse(entry.Scope, HarnessEffectScope.Session),
            Parse(entry.Plane, HarnessEffectPlane.Diagnosis),
            entry.SourceVersion ?? "",
            entry.CreatedAt,
            entry.ExpiresAt,
            entry.TtlChapters,
            Parse(entry.Visibility, HarnessEffectVisibility.Internal),
            Parse(entry.Continuation, HarnessEffectContinuation.Continue),
            entry.Priority,
            entry.Payload,
            entry.InvalidationKeys,
            entry.GroupKey
        );
    }

    /// <summary>
    /// 无显式元数据时的兜底 effect：按前缀推断 source，按现有 continuation 语义决定是否续跑。
    /// 这样所有生产注入都至少有 provenance/持久化，不会出现“无 effect 的消息”。
    /// </summary>
    public static HarnessEffect CreateDefault(ChatMessage message)
    {
        var content = message.Content ?? "";
        var hash = Convert
            .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)))[..16]
            .ToLowerInvariant();
        var source = InferSource(content);
        var continuation =
            source == HarnessEffectSource.AutoCheck
            || SessionInternalMessages.SuppressesContinuation(content)
                ? HarnessEffectContinuation.Suppress
                : HarnessEffectContinuation.Continue;

        return new HarnessEffect(
            $"default:{source}:{hash}",
            source,
            "",
            HarnessEffectScope.Session,
            HarnessEffectPlane.Diagnosis,
            $"content:{hash}",
            DateTimeOffset.UtcNow,
            Continuation: continuation,
            InvalidationKeys: [$"content:{hash}"]
        );
    }

    private static HarnessEffectSource InferSource(string content)
    {
        var text = content.TrimStart();
        return text switch
        {
            _ when text.StartsWith("[本体 harness]", StringComparison.Ordinal) =>
                HarnessEffectSource.Ontology,
            _ when text.StartsWith(
                    SessionInternalMessages.AutoCheckPrefix,
                    StringComparison.Ordinal
                ) => HarnessEffectSource.AutoCheck,
            _ when text.StartsWith("[云端诊断]", StringComparison.Ordinal) =>
                HarnessEffectSource.Diagnosis,
            _ when text.StartsWith("[写作战术", StringComparison.Ordinal) =>
                HarnessEffectSource.Diagnosis,
            _ when text.StartsWith("[风格观察]", StringComparison.Ordinal) =>
                HarnessEffectSource.Diagnosis,
            _ when text.StartsWith("[远期推演]", StringComparison.Ordinal) =>
                HarnessEffectSource.Forecast,
            _ when text.StartsWith("[联想记忆]", StringComparison.Ordinal) =>
                HarnessEffectSource.Associative,
            _ when text.StartsWith("[人工裁决]", StringComparison.Ordinal) =>
                HarnessEffectSource.Decision,
            _ when text.StartsWith("[本地自检]", StringComparison.Ordinal) =>
                HarnessEffectSource.Humanizer,
            _ when text.StartsWith("[系统通知]", StringComparison.Ordinal) =>
                HarnessEffectSource.System,
            _ when text.StartsWith("📋 审计未通过", StringComparison.Ordinal) =>
                HarnessEffectSource.Audit,
            _ => HarnessEffectSource.Unknown,
        };
    }

    private static T Parse<T>(string? raw, T fallback)
        where T : struct, Enum =>
        Enum.TryParse<T>(raw, ignoreCase: true, out var value) ? value : fallback;
}

/// <summary>
/// ChatMessage → effect 的弱引用关联。ChatMessage 类型不新增字段；
/// FileSessionStore 写入/恢复 JSONL 时通过它读写 effect 元数据。
/// </summary>
public static class HarnessEffectRegistry
{
    private static readonly ConditionalWeakTable<ChatMessage, HarnessEffect> Effects = new();
    private static readonly Dictionary<string, DateTimeOffset> InvalidatedAt = new(
        StringComparer.Ordinal
    );
    private static readonly object Gate = new();

    public static void Set(ChatMessage message, HarnessEffect effect)
    {
        lock (Gate)
        {
            Effects.Remove(message);
            Effects.Add(message, effect);
        }
    }

    public static bool TryGet(ChatMessage message, out HarnessEffect effect) =>
        Effects.TryGetValue(message, out effect!);

    /// <summary>
    /// 记录失效键（章节回撤/变更集回滚）。只失效 CreatedAt 不晚于失效时刻的 effect：
    /// 回撤后重新生成的新 effect 不会被旧墓碑误杀。
    /// </summary>
    public static void Invalidate(IEnumerable<string> invalidationKeys, DateTimeOffset? at = null)
    {
        var now = at ?? DateTimeOffset.UtcNow;
        lock (Gate)
        {
            foreach (var key in invalidationKeys)
            {
                if (string.IsNullOrWhiteSpace(key))
                    continue;
                if (!InvalidatedAt.TryGetValue(key, out var existing) || now > existing)
                    InvalidatedAt[key] = now;
            }
        }
    }

    /// <summary>合并已持久化的失效键（跨进程恢复；只接受更新的时间戳）。</summary>
    public static void Load(IEnumerable<HarnessInvalidation> invalidations)
    {
        lock (Gate)
        {
            foreach (var item in invalidations)
            {
                if (string.IsNullOrWhiteSpace(item.Key))
                    continue;
                if (
                    !InvalidatedAt.TryGetValue(item.Key, out var existing)
                    || item.InvalidatedAt > existing
                )
                    InvalidatedAt[item.Key] = item.InvalidatedAt;
            }
        }
    }

    /// <summary>从小说存储加载跨进程失效键（会话恢复前调用）。</summary>
    public static async Task LoadFromStoreAsync(
        INovelStore store,
        string novelId,
        CancellationToken ct = default
    )
    {
        if (string.IsNullOrWhiteSpace(novelId))
            return;
        Load(await store.GetHarnessInvalidationsAsync(novelId, ct));
    }

    /// <summary>测试专用：清空静态墓碑，模拟新进程。</summary>
    internal static void ClearInvalidations()
    {
        lock (Gate)
            InvalidatedAt.Clear();
    }

    /// <summary>effect 是否命中任一失效键且创建时间不晚于失效时刻。</summary>
    public static bool IsInvalidated(HarnessEffect effect)
    {
        if (effect.InvalidationKeys is not { Count: > 0 } keys)
            return false;

        lock (Gate)
        {
            foreach (var key in keys)
            {
                if (InvalidatedAt.TryGetValue(key, out var at) && effect.CreatedAt <= at)
                    return true;
            }
        }
        return false;
    }
}
