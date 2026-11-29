using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Core.Agent;
using Core.Cloud;
using Core.Data;
using Core.Shared;
using Core.Tools;
using LlmTornado.Code;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LlmChatMessage = LlmTornado.Chat.ChatMessage;

namespace CloudDiagnosis;

/// <summary>
/// 设定/大纲变更后的自动检查：工具成功写入设定图或大纲后，直接复用它所属的
/// check_setup / review_outline 工具，把结果注入 Agent 的下一轮上下文。
/// 只读复用工具，不复制请求组装；不自动应用大纲修复。
/// </summary>
public sealed class AutoEntityCheckHook(
    Agent agent,
    INovelStore store,
    ToolRegistry tools,
    IFictionHarnessClient? cloudHarness,
    CloudDiagnosisOptions options,
    ILogger<AutoEntityCheckHook>? logger = null
) : IToolHook
{
    private readonly ILogger _logger = logger ?? NullLogger<AutoEntityCheckHook>.Instance;

    private static readonly HashSet<string> SetupMutationTools = new(StringComparer.Ordinal)
    {
        "manage_character",
        "manage_faction",
        "manage_location",
        "manage_plotline",
        "manage_relationship",
        "manage_scene",
        "manage_world_rule",
        "manage_item",
        "plan_scene_deltas",
        "record_evolution",
        "reorder_chapters",
        "apply_setting_proposal",
        "batch_create_characters",
        "batch_create_factions",
        "batch_create_locations",
        "batch_create_items",
        "batch_create_plotlines",
        "batch_create_relationships",
        "batch_create_scenes",
        "build_scene",
        "advance_plotline",
        "transfer_item",
        "delete_chapter",
    };

    private static readonly HashSet<string> OutlineMutationTools = new(StringComparer.Ordinal)
    {
        "create_outline",
        "manage_volume",
        "manage_novel",
        "delete_chapter",
        "reorder_chapters",
    };

    private readonly ConcurrentDictionary<string, OutlineTarget> _pendingOutline = new(
        StringComparer.Ordinal
    );

    private readonly ConcurrentDictionary<string, HashSet<string>> _preCreateChapters = new(
        StringComparer.Ordinal
    );

    /// <summary>同一小说同一类检查的最近触发时间（防抖；单钩子单写者假设）。</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastCheckAt = new(
        StringComparer.Ordinal
    );

    /// <summary>本会话已触发的自动检查次数（跨 setup/outline 共用上限）。</summary>
    private int _checksThisSession;

    private readonly object _checkBudgetGate = new();

    private sealed record OutlineTarget(string Level, string? VolumeId, string? ChapterId);

    public async Task<ToolCallBeforeResult> BeforeToolCallAsync(
        ToolHookContext context,
        CancellationToken ct
    )
    {
        if (!options.Enabled || cloudHarness is null || !IsRelevantTool(context.ToolName))
            return ToolCallBeforeResult.Allow;

        try
        {
            if (!TryParseArguments(context.Arguments, out var args))
                return ToolCallBeforeResult.Allow;

            var novelId = ResolveNovelId(args, context.Result);
            if (string.IsNullOrWhiteSpace(novelId))
                novelId = agent.CurrentNovelId;
            if (string.IsNullOrWhiteSpace(novelId))
                return ToolCallBeforeResult.Allow;

            if (context.ToolName == "create_outline")
            {
                var chapters = await store.GetChapters(novelId, ct);
                _preCreateChapters[context.ToolCallId] = chapters
                    .Select(chapter => chapter.Id)
                    .ToHashSet(StringComparer.Ordinal);
            }

            var target = await ResolveOutlineTargetAsync(
                context.ToolName,
                args,
                novelId,
                beforeMutation: true,
                ct
            );
            if (target is not null)
                _pendingOutline[context.ToolCallId] = target;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            CloudDiagnosisLogs.AutoCheckFailed(_logger, context.ToolName, ex.GetType().Name);
        }

        return ToolCallBeforeResult.Allow;
    }

    public async Task AfterToolCallAsync(ToolHookContext context, CancellationToken ct)
    {
        if (
            !options.Enabled
            || cloudHarness is null
            || !IsRelevantTool(context.ToolName)
            || context.ToolName is "check_setup" or "review_outline"
        )
            return;
        if (context.Result is null || context.Result.IsError)
            return;

        try
        {
            if (!TryParseArguments(context.Arguments, out var args))
                return;

            var novelId = ResolveNovelId(args, context.Result);
            if (string.IsNullOrWhiteSpace(novelId))
                novelId = agent.CurrentNovelId;
            if (string.IsNullOrWhiteSpace(novelId))
                return;

            var novel = await store.GetNovel(novelId, ct);
            if (novel is null || !novel.AutoDiagnose)
                return;

            var stage = StageCadence.For(novel.CreationStage);
            CloudDiagnosisLogs.AutoCheckTriggered(_logger, context.ToolName, novelId);

            if (context.ToolName == "edit_entities")
            {
                var entityTypes = ReadEditEntityTypes(args);
                if (entityTypes.Any(IsOutlineEntity))
                {
                    if (stage.AllowAutoOutlineCheck)
                        await TryRunOutlineCheckAsync(context, args, novelId, ct);
                    else
                        CloudDiagnosisLogs.AutoCheckSkipped(
                            _logger,
                            context.ToolName,
                            $"stage-{novel.CreationStage}-outline-disabled"
                        );
                }
                if (entityTypes.Any(entityType => !IsOutlineEntity(entityType)))
                {
                    if (stage.AllowAutoSetupCheck)
                        await TryRunSetupCheckAsync(context, novelId, ct);
                    else
                        CloudDiagnosisLogs.AutoCheckSkipped(
                            _logger,
                            context.ToolName,
                            $"stage-{novel.CreationStage}-setup-disabled"
                        );
                }
                return;
            }

            if (OutlineMutationTools.Contains(context.ToolName))
            {
                if (stage.AllowAutoOutlineCheck)
                    await TryRunOutlineCheckAsync(context, args, novelId, ct);
                else
                    CloudDiagnosisLogs.AutoCheckSkipped(
                        _logger,
                        context.ToolName,
                        $"stage-{novel.CreationStage}-outline-disabled"
                    );
            }

            if (
                SetupMutationTools.Contains(context.ToolName)
                && IsWriteAction(context.ToolName, args)
            )
            {
                if (stage.AllowAutoSetupCheck)
                    await TryRunSetupCheckAsync(context, novelId, ct);
                else
                    CloudDiagnosisLogs.AutoCheckSkipped(
                        _logger,
                        context.ToolName,
                        $"stage-{novel.CreationStage}-setup-disabled"
                    );
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            CloudDiagnosisLogs.AutoCheckFailed(_logger, context.ToolName, ex.GetType().Name);
        }
    }

    private async Task TryRunSetupCheckAsync(
        ToolHookContext context,
        string novelId,
        CancellationToken ct
    )
    {
        if (!TryAcquireCheck(context.ToolName, novelId, "setup"))
            return;
        await RunSetupCheckAsync(context, novelId, ct);
    }

    private async Task TryRunOutlineCheckAsync(
        ToolHookContext context,
        JsonElement args,
        string novelId,
        CancellationToken ct
    )
    {
        if (!TryAcquireCheck(context.ToolName, novelId, "outline"))
            return;
        await RunOutlineCheckAsync(context, args, novelId, ct);
    }

    /// <summary>
    /// 防抖 + 会话上限。返回 false 时不调用云端检查。
    /// 单写者假设（同 DiagnosisScheduler）；锁只保护计数/时间戳。
    /// </summary>
    private bool TryAcquireCheck(string toolName, string novelId, string kind)
    {
        lock (_checkBudgetGate)
        {
            if (
                options.AutoCheckMaxPerSession > 0
                && _checksThisSession >= options.AutoCheckMaxPerSession
            )
            {
                CloudDiagnosisLogs.AutoCheckSkipped(_logger, toolName, "session-budget");
                return false;
            }

            var key = $"{novelId}#{kind}";
            var now = DateTimeOffset.UtcNow;
            if (
                options.AutoCheckDebounceSeconds > 0
                && _lastCheckAt.TryGetValue(key, out var last)
                && now - last < TimeSpan.FromSeconds(options.AutoCheckDebounceSeconds)
            )
            {
                CloudDiagnosisLogs.AutoCheckSkipped(_logger, toolName, "debounced");
                return false;
            }

            _lastCheckAt[key] = now;
            _checksThisSession++;
            return true;
        }
    }

    private async Task RunSetupCheckAsync(
        ToolHookContext context,
        string novelId,
        CancellationToken ct
    )
    {
        var payload = new Dictionary<string, object?>
        {
            ["novel-id"] = novelId,
            ["include-proposals"] = false,
            ["include-change-impact"] = true,
            ["max-entities"] = 50,
        };
        await InvokeAsync("check_setup", payload, novelId, context.ToolCallId, ct);
    }

    private async Task RunOutlineCheckAsync(
        ToolHookContext context,
        JsonElement args,
        string novelId,
        CancellationToken ct
    )
    {
        var target = _pendingOutline.TryRemove(context.ToolCallId, out var pending)
            ? pending
            : await ResolveOutlineTargetAsync(
                context.ToolName,
                args,
                novelId,
                beforeMutation: false,
                ct
            );

        if (context.ToolName == "create_outline")
            target = await PreferNewChapterTargetAsync(context.ToolCallId, target, novelId, ct);

        if (target is null)
        {
            CloudDiagnosisLogs.AutoCheckSkipped(_logger, context.ToolName, "target-not-resolved");
            return;
        }

        CloudDiagnosisLogs.AutoCheckTarget(
            _logger,
            context.ToolName,
            target.Level,
            target.VolumeId,
            target.ChapterId
        );

        var payload = new Dictionary<string, object?>
        {
            ["novel-id"] = novelId,
            ["level"] = target.Level,
            ["apply-repair"] = false,
        };
        if (target.VolumeId is { Length: > 0 } volumeId)
            payload["volume-id"] = volumeId;
        if (target.ChapterId is { Length: > 0 } chapterId)
            payload["chapter-id"] = chapterId;

        await InvokeAsync("review_outline", payload, novelId, context.ToolCallId, ct);
    }

    /// <summary>
    /// 无分卷的 create_outline 只创建孤立章节；book 级请求不会携带这些章节，
    /// 因此优先检查最新创建的章节细纲。
    /// </summary>
    private async Task<OutlineTarget?> PreferNewChapterTargetAsync(
        string toolCallId,
        OutlineTarget? target,
        string novelId,
        CancellationToken ct
    )
    {
        if (target is not null && target.Level != "book")
            return target;
        if (!_preCreateChapters.TryRemove(toolCallId, out var beforeIds))
            return target;

        var chapters = await store.GetChapters(novelId, ct);
        var created = chapters
            .Where(chapter => !beforeIds.Contains(chapter.Id))
            .OrderBy(chapter => chapter.Order)
            .LastOrDefault();
        return created is null ? target : new OutlineTarget("chapter", null, created.Id);
    }

    private async Task<OutlineTarget?> ResolveOutlineTargetAsync(
        string toolName,
        JsonElement args,
        string novelId,
        bool beforeMutation,
        CancellationToken ct
    )
    {
        if (toolName == "create_outline")
        {
            if (
                await ResolveVolumeIdAsync(novelId, ReadString(args, "volume-id"), ct) is
                { } volumeId
            )
                return new OutlineTarget("volume", volumeId, null);
            return beforeMutation ? new OutlineTarget("book", null, null) : null;
        }

        if (toolName == "manage_volume")
        {
            var action = ReadString(args, "action") ?? "";
            if (action.Equals("delete", StringComparison.OrdinalIgnoreCase))
                return new OutlineTarget("book", null, null);
            if (action is not ("create" or "update"))
                return null;

            var volumeId = await ResolveVolumeIdAsync(novelId, ReadString(args, "volume-id"), ct);
            if (volumeId is not null)
                return new OutlineTarget("volume", volumeId, null);
            if (action != "create")
                return null;

            var volumes = await store.GetVolumes(novelId, ct);
            var order = ReadInt(args, "order");
            var created = order is { } requestedOrder
                ? volumes.FirstOrDefault(volume => volume.Order == requestedOrder)
                : volumes.OrderByDescending(volume => volume.Order).FirstOrDefault();
            return created is null ? null : new OutlineTarget("volume", created.Id, null);
        }

        if (toolName == "manage_novel")
        {
            var action = ReadString(args, "action") ?? "";
            return
                action.Equals("update", StringComparison.OrdinalIgnoreCase)
                && args.TryGetProperty("outline", out _)
                ? new OutlineTarget("book", null, null)
                : null;
        }

        if (toolName is "delete_chapter" or "reorder_chapters")
            return new OutlineTarget("book", null, null);

        if (toolName == "edit_entities")
        {
            if (
                !args.TryGetProperty("items", out var items)
                || items.ValueKind != JsonValueKind.Array
            )
                return null;

            foreach (var item in items.EnumerateArray())
            {
                var entityType = ReadString(item, "entity-type") ?? "";
                var entityId = ReadString(item, "entity-id") ?? "";
                if (entityType.Equals("volume", StringComparison.OrdinalIgnoreCase))
                {
                    var volumeId = await ResolveVolumeIdAsync(novelId, entityId, ct);
                    if (volumeId is not null)
                        return new OutlineTarget("volume", volumeId, null);
                }
                else if (entityType.Equals("chapter", StringComparison.OrdinalIgnoreCase))
                {
                    var chapterId = await ResolveChapterIdAsync(novelId, entityId, ct);
                    if (chapterId is not null)
                        return new OutlineTarget("chapter", null, chapterId);
                }
                else if (entityType.Equals("novel", StringComparison.OrdinalIgnoreCase))
                {
                    return new OutlineTarget("book", null, null);
                }
            }
        }

        return null;
    }

    private static bool IsRelevantTool(string toolName) =>
        SetupMutationTools.Contains(toolName)
        || OutlineMutationTools.Contains(toolName)
        || toolName == "edit_entities";

    private static bool IsWriteAction(string toolName, JsonElement args)
    {
        if (!toolName.StartsWith("manage_", StringComparison.Ordinal))
            return true;
        var action = ReadString(args, "action") ?? "";
        return action is "create" or "update" or "delete";
    }

    private static List<string> ReadEditEntityTypes(JsonElement args)
    {
        var result = new List<string>();
        if (!args.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in items.EnumerateArray())
        {
            var entityType = ReadString(item, "entity-type");
            if (!string.IsNullOrWhiteSpace(entityType))
                result.Add(entityType);
        }
        return result;
    }

    private async Task<string?> ResolveChapterIdAsync(
        string novelId,
        string raw,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var chapters = await store.GetChapters(novelId, ct);
        return chapters
            .FirstOrDefault(chapter =>
                string.Equals(chapter.Id, raw, StringComparison.Ordinal)
                || string.Equals(chapter.Title, raw, StringComparison.Ordinal)
                || string.Equals(
                    chapter.Order.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    raw,
                    StringComparison.Ordinal
                )
            )
            ?.Id;
    }

    private async Task<string?> ResolveVolumeIdAsync(
        string novelId,
        string? raw,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var volumes = await store.GetVolumes(novelId, ct);
        return volumes
            .FirstOrDefault(volume =>
                string.Equals(volume.Id, raw, StringComparison.Ordinal)
                || string.Equals(volume.Name, raw, StringComparison.Ordinal)
                || string.Equals(
                    volume.Order.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    raw,
                    StringComparison.Ordinal
                )
            )
            ?.Id;
    }

    private async Task InvokeAsync(
        string toolName,
        Dictionary<string, object?> payload,
        string novelId,
        string sourceKey,
        CancellationToken ct
    )
    {
        var tool = tools.TryGet(toolName);
        if (tool is null)
        {
            CloudDiagnosisLogs.AutoCheckSkipped(_logger, toolName, "tool-not-registered");
            return;
        }

        var started = Stopwatch.GetTimestamp();
        try
        {
            var args = JsonSerializer.SerializeToElement(payload, JsonSchemaHelper.JsonOptions);
            var result = await tool.ExecuteAsync($"auto-{toolName}-{Guid.NewGuid():N}", args, ct);
            if (result.IsError)
            {
                CloudDiagnosisLogs.AutoCheckFailed(_logger, toolName, "tool-returned-error");
                return;
            }

            var text = string.Join(
                "\n",
                result.Content.OfType<TextContent>().Select(content => content.Text)
            );
            if (string.IsNullOrWhiteSpace(text))
            {
                CloudDiagnosisLogs.AutoCheckSkipped(_logger, toolName, "empty-result");
                return;
            }

            var effect = new HarnessEffect(
                $"auto-check:{novelId}:{sourceKey}:{toolName}",
                HarnessEffectSource.AutoCheck,
                novelId,
                HarnessEffectScope.Book,
                HarnessEffectPlane.Diagnosis,
                $"tool:{sourceKey}:novel:{novelId}",
                DateTimeOffset.UtcNow,
                Continuation: HarnessEffectContinuation.Suppress,
                InvalidationKeys: [$"novel:{novelId}", $"tool:{sourceKey}"],
                GroupKey: $"auto-check:{novelId}:{toolName}"
            );
            agent.InjectQueue.Enqueue(
                new LlmChatMessage(
                    ChatMessageRoles.User,
                    $"{SessionInternalMessages.AutoCheckPrefix} {toolName}\n{text}"
                ),
                effect
            );
            CloudDiagnosisLogs.AutoCheckCompleted(
                _logger,
                toolName,
                text.Length,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            CloudDiagnosisLogs.AutoCheckFailed(_logger, toolName, ex.GetType().Name);
        }
    }

    private static bool TryParseArguments(string json, out JsonElement value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(json))
            return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            value = document.RootElement.Clone();
            return value.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? ResolveNovelId(JsonElement args, object? details)
    {
        if (details is INovelDetails novelDetails && !string.IsNullOrWhiteSpace(novelDetails.Id))
            return novelDetails.Id;

        var raw = ReadString(args, "novel-id");
        return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ReadInt(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
            ? number
            : null;

    private static bool IsOutlineEntity(string entityType) =>
        entityType.Equals("chapter", StringComparison.OrdinalIgnoreCase)
        || entityType.Equals("volume", StringComparison.OrdinalIgnoreCase)
        || entityType.Equals("novel", StringComparison.OrdinalIgnoreCase);
}
