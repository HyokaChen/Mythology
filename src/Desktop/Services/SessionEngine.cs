using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ClientPlatform;
using Core.Agent;
using Core.Data;
using Core.Notes;
using Core.Shared;
using Core.Stability;
using Core.Tools;
using Core.Vector;
using LlmTornado.Chat;
using LlmTornado.ChatFunctions;
using LlmTornado.Code;
using Microsoft.Extensions.Logging;
using AgentProfile = global::StabilityHarness.AgentProfile;
using LlmChatMessage = LlmTornado.Chat.ChatMessage;

namespace Desktop.Services;

/// <summary>会话持久化故障（写入失败，继续生成会造成无法恢复的历史缺口）。</summary>
internal sealed class SessionPersistenceException(string message, Exception innerException)
    : Exception(message, innerException) { }

/// <summary>压缩结果（引擎内部）。</summary>
/// <remarks>
/// 两种「被拒绝」必须分开：<see cref="RejectedInProgress"/> 是 B4 防重入（稍后重试可能成功）；
/// <see cref="RejectedWrongMode"/> 是模式互斥兜底（接续模式不产生 compact 条目，重试永远无用）。
/// </remarks>
internal enum CompactResult
{
    Success,
    RejectedInProgress,
    RejectedWrongMode,
    TooSmall,
    Failed,
}

/// <summary>压缩对外结果（供 /compact 命令呈现）。</summary>
public enum CompactOutcomeKind
{
    Done,
    Rejected,
    Failed,
}

public sealed record CompactOutcome(CompactOutcomeKind Kind, int Before, int After, string? Error);

/// <summary>
/// Desktop 会话引擎：把 TUI（TuiApp.Session.cs + TuiApp.Compact.cs）的会话生命周期、
/// JSONL 增量持久化、四级上下文压缩、分支导航、变体持久化逐段移植为 Desktop 本地实现。
///
/// 每对话一个实例（Transient），共享同一个单例 Agent：Agent 上下文随 <see cref="SwitchToAsync"/>/
/// <see cref="NewSession"/> 重置，<see cref="Activate"/> 把 ConversationLoop 的每轮持久化回调
/// 重指向本引擎。所有持久化直接走 Core 的 FileSessionStore，与 TUI/Host 完全同源。
/// </summary>
public sealed class SessionEngine(
    DesktopAgentBridge bridge,
    FileSessionStore store,
    INovelStore novelStore,
    TodoStore todoStore,
    ContextTokenCalibrator calibrator,
    ConfigStore configStore,
    ILogger log,
    RetrievalKernel? retrievalKernel = null,
    Core.Interactions.InteractionHub? interactionHub = null,
    string? todoRoot = null
)
{
    private readonly Agent agent = bridge.Agent;
    private readonly CompactionEngine _compactor = new(
        bridge.Agent,
        store,
        novelStore,
        log,
        todoStore
    );
    private string? _lastCompactSummary;
    private string? _lastCompactError;

    /// <summary>
    /// 是否有一条「已开始、尚未结束」的压缩状态事件。压缩 Start/End 必须严格一对一：
    /// 被引擎拒绝的尝试不能发 Start，否则它的 End 会清掉真正进行中的状态行，
    /// 等真正压缩结束时又新增一条「压缩中」，用户就会看到两次压缩状态。
    /// </summary>
    private bool _compactUiActive;
    private readonly string _todoRoot = string.IsNullOrWhiteSpace(todoRoot)
        ? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".mythology",
            "todos"
        )
        : todoRoot;

    // ── 会话 ID 与增量持久化追踪 ──
    private string _sessionId = "";
    private bool _sessionPersistenceFaulted;

    /// <summary>会话持久化是否故障（变体采用前的守卫，对齐 TUI _sessionPersistenceFaulted）。</summary>
    public bool IsPersistenceFaulted => _sessionPersistenceFaulted;

    private string? _lastParentEntryId;
    private int _persistedMessageCount;

    /// <summary>随手记捕获扫描游标：已扫描到 Agent 消息列表的哪一位（压缩/换页/切会话后回退自愈）。</summary>
    private int _noteScanIndex;
    private int _nextOrder;

    private readonly List<string> _inputHistory = [];
    private ExploreDetails? _lastExploreDetails;

    /// <summary>当前 turn 的宿主（桌面 / 微信）；交互 owner 由它决定。</summary>
    public string TurnHost { get; set; } = "desktop";

    /// <summary>当前会话 ID。</summary>
    public string SessionId => _sessionId;

    /// <summary>是否有压缩进行中。</summary>
    public bool IsCompacting => _compactor.IsCompacting;

    /// <summary>最近的变体组（会话恢复/重新打开用）。</summary>
    public ExploreDetails? LastVariantSet => _lastExploreDetails;

    /// <summary>用户输入历史（上下键翻阅）。</summary>
    public IReadOnlyList<string> InputHistory => _inputHistory;

    /// <summary>系统通知（压缩/中断/持久化故障文案，替代 TUI ToastService）。</summary>
    public event Action<string>? OnSystemNotice;

    /// <summary>压缩开始。</summary>
    public event Action? OnCompactStart;

    /// <summary>压缩结束（参数：结果文案、摘要正文；摘要留给 UI 展开，不进入状态行正文）。</summary>
    public event Action<string, string?>? OnCompactEnd;

    /// <summary>
    /// 用户消息成功落盘（参数：显示文本、entryId）。后台线程触发；
    /// UI 用它把本地气泡绑定到真实 entryId，compact 后 retry/edit 仍能精确定位。
    /// </summary>
    public event Action<string, string>? UserMessagePersisted;

    // ══════════════════════════════════════════════════════════
    //  增量持久化状态机
    // ══════════════════════════════════════════════════════════

    /// <summary>DEBUG 条件断言：验证 _persistedMessageCount ≤ _nextOrder 不变量。</summary>
    [Conditional("DEBUG")]
    private void AssertOrderInvariant()
    {
        Debug.Assert(
            _persistedMessageCount <= _nextOrder,
            $"Order invariant violated: _persistedMessageCount={_persistedMessageCount} > _nextOrder={_nextOrder}. "
                + "Non-message entries consume order bits but should not exceed message count."
        );
    }

    private void HandleSessionPersistenceFailure(Exception ex)
    {
        _sessionPersistenceFaulted = true;
        log.LogWarning(ex, "persist session messages failed");
        OnSystemNotice?.Invoke(
            "会话保存失败，已停止生成以保护历史记录。请检查磁盘和会话文件后重启。"
        );
    }

    /// <summary>
    /// 持久化新增消息（失败路由 HandleSessionPersistenceFailure）。
    /// 变体采用（AppendMessage 后落盘）等 UI 直写路径使用；返回 false 表示持久化已故障。
    /// </summary>
    public async Task<bool> TryPersistNewMessagesAsync()
    {
        try
        {
            await PersistNewMessagesAsync();
            return true;
        }
        catch (SessionPersistenceException ex)
        {
            HandleSessionPersistenceFailure(ex);
            return false;
        }
    }

    private async Task PersistNewMessagesAsync() => await PersistBatchAsync(agent.State.Messages);

    /// <summary>
    /// 会话随手记捕获：把本轮新用户消息里带触发词的句子落成候选笔记（旁路，失败不影响对话）。
    /// </summary>
    private async Task CaptureNotesAsync(CancellationToken ct)
    {
        var novelId = agent.CurrentNovelId;
        if (string.IsNullOrEmpty(novelId))
            return;

        try
        {
            var messages = agent.State.Messages;
            if (messages.Count < _noteScanIndex)
                _noteScanIndex = 0; // 压缩/换页/切会话后自愈
            var capturedOrder = NoteCaptureScanner.MaxWrittenOrderOf(
                await novelStore.GetStructure(novelId, ct)
            );
            await new NoteCaptureScanner(novelStore, retrievalKernel).ScanAsync(
                novelId,
                _sessionId,
                messages,
                _noteScanIndex,
                capturedOrder,
                ct
            );
            _noteScanIndex = messages.Count;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "capture notes from session");
        }
    }

    /// <summary>ConversationLoop 每轮消息就绪回调：即时写入 JSONL，不等整体停止。</summary>
    private Task PersistReadyMessagesAsync(
        IReadOnlyList<LlmChatMessage> readyMessages,
        CancellationToken _
    ) => PersistBatchAsync(readyMessages);

    /// <summary>将指定消息集合从 _persistedMessageCount 起增量写入 JSONL 的公共实现。</summary>
    private async Task PersistBatchAsync(IReadOnlyList<LlmChatMessage> messages)
    {
        try
        {
            var novelId = agent.CurrentNovelId ?? "";
            var newCount = messages.Count;
            if (newCount == _persistedMessageCount)
                return;
            if (newCount < _persistedMessageCount)
            {
                // 上下文被整体替换（回退/恢复）后游标必须跟随，否则后续消息永远被
                // `newCount <= _persistedMessageCount` 静默跳过，造成整段历史丢失。
                log.LogWarning(
                    "persist: message list shrank {Before} -> {After}; resetting persisted cursor",
                    _persistedMessageCount,
                    newCount
                );
                _persistedMessageCount = newCount;
                return;
            }

            var newMessages = new LlmChatMessage[newCount - _persistedMessageCount];
            for (var i = 0; i < newMessages.Length; i++)
                newMessages[i] = messages[_persistedMessageCount + i];
            var lastEntryId = await store.SaveSessionMessages(
                _sessionId,
                novelId,
                newMessages,
                lastParentEntryId: _lastParentEntryId,
                startOrder: _nextOrder
            );
            _persistedMessageCount = newCount;
            _nextOrder += newMessages.Length;
            AssertOrderInvariant();
            if (lastEntryId is not null)
                _lastParentEntryId = lastEntryId;

            // UI 本地气泡在发送时还没有 entryId；落盘后把真实 id 回填给它，
            // 之后 compact 即使让该消息离开 active 列表，retry/edit 仍可用 id 定位。
            foreach (var m in newMessages)
            {
                if (
                    m.Role != ChatMessageRoles.User
                    || m.NativeObject is not string id
                    || SessionInternalMessages.IsInjectedUserMessage(m.Content)
                )
                    continue;
                try
                {
                    UserMessagePersisted?.Invoke(m.Content ?? "", id);
                }
                catch (Exception ex)
                {
                    // 订阅方异常不能把已成功的持久化变成会话故障。
                    log.LogDebug(ex, "user message persisted handler failed");
                }
            }
        }
        catch (Exception ex)
        {
            throw new SessionPersistenceException(
                "Session message persistence failed (session="
                    + _sessionId
                    + ", messageCount="
                    + messages.Count
                    + ")",
                ex
            );
        }
    }

    /// <summary>循环以可恢复原因停止时，将停止原因写入会话 JSONL。</summary>
    private async Task PersistLoopStopEventAsync()
    {
        var stop = agent.LastLoopStop;
        if (stop is null)
            return;
        try
        {
            await store.SaveSessionEvent(
                _sessionId,
                agent.CurrentNovelId ?? "",
                new SessionEvent
                {
                    EventType = SessionEventType.Error,
                    ParentEntryId = _lastParentEntryId,
                    Order = _nextOrder,
                    ErrorCode = stop.Code,
                    Content = stop.Message,
                }
            );
            _nextOrder++;
        }
        catch (Exception ex)
        {
            HandleSessionPersistenceFailure(ex);
        }
    }

    // ══════════════════════════════════════════════════════════
    //  恢复
    // ══════════════════════════════════════════════════════════

    /// <summary>从 JSONL 恢复当前分支的完整 UI 历史（含 compact 之前的原文）。</summary>
    public async Task<List<Core.Data.ChatMessage>> GetUiMessagesAsync()
    {
        try
        {
            return await store.GetUiHistoryMessages(_sessionId);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "restore session messages failed");
            return [];
        }
    }

    /// <summary>从 compact 后的上下文恢复 LLM 消息（仅保留 compact 点之后的消息）。</summary>
    private async Task RestoreContextFromDbAsync(string sessionId)
    {
        try
        {
            var boundary = await store.GetWindowBoundaryAsync(sessionId);

            var dbMessages = await store.GetContextMessages(sessionId);
            if (dbMessages.Count == 0)
            {
                agent.ReplaceMessages([]);
                // ★ 两个分支都要同步页状态（否则空页 / 全被压缩的会话恢复后页状态丢失）
                agent.SetContextWindowState(boundary);
                return;
            }
            agent.ReplaceMessages(dbMessages.Select(MapDbMessageToChatMessage).ToArray());
            agent.SetContextWindowState(boundary);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "restore session context failed");
            agent.ReplaceMessages([]);
        }
    }

    /// <summary>将 JSONL 消息记录映射为 LlmChatMessage（透传 EntryId 锚点、恢复 ToolCalls）。</summary>
    private static LlmChatMessage MapDbMessageToChatMessage(Core.Data.ChatMessage m)
    {
        var role = MessageRoleMapping.ToChatMessageRoles(m.Role);
        var msg = new LlmChatMessage(role, m.Content)
        {
            Name = m.ToolName,
            ToolCallId = m.ToolCallId,
            ToolInvocationSucceeded = !m.IsError,
            Tokens = m.Tokens, // 透传上下文 token 锚点（恢复时作精确锚点）
            NativeObject = m.EntryId, // B3 ref 稳定：EntryId 透传，跨压缩保留
        };

        if (m.Role == MessageRole.Assistant && !string.IsNullOrEmpty(m.ReasoningContent))
            msg.ReasoningContent = m.ReasoningContent;

        if (m.Role == MessageRole.Assistant && !string.IsNullOrEmpty(m.ToolCallsJson))
            RestoreToolCallsFromJson(m.ToolCallsJson, msg);

        if (m.Effect is { } effect)
            HarnessEffectRegistry.Set(msg, effect);

        return msg;
    }

    private static void RestoreToolCallsFromJson(string json, LlmChatMessage msg)
    {
        var items = ToolCallItemDto.DeserializeList(json);
        if (items is null or { Count: 0 })
            return;

        msg.ToolCalls = items
            .Select(tc => new ToolCall
            {
                Id = tc.Id ?? "",
                Type = "function",
                FunctionCall = new FunctionCall
                {
                    Name = tc.Name ?? "",
                    Arguments = tc.Arguments ?? "",
                },
            })
            .ToList();

        if (string.IsNullOrWhiteSpace(msg.Content))
            msg.Content = null;
    }

    // ══════════════════════════════════════════════════════════
    //  会话生命周期
    // ══════════════════════════════════════════════════════════

    /// <summary>新建会话：中止旧 Agent → 落盘旧会话任务 → 重置上下文与追踪器。</summary>
    public void NewSession()
    {
        SaveCurrentSessionTodos();
        _sessionId = Guid.NewGuid().ToString("N")[..12];
        todoStore.Reset();
        agent.ReplaceMessages([]);
        agent.SetContextWindowState(ContextWindowState.First);
        _lastParentEntryId = null;
        _persistedMessageCount = 0;
        _sessionPersistenceFaulted = false;
        _nextOrder = 0;
        _noteScanIndex = 0;
        _lastExploreDetails = null;
        _inputHistory.Clear();
        _autoContinueCount = 0;
        _lastRollReason = null;
        AssertOrderInvariant();
        Activate();
    }

    /// <summary>保存当前会话 Todo 快照（切换会话前由宿主调用）。</summary>
    public void SaveTodos() => SaveCurrentSessionTodos();

    /// <summary>
    /// 把面板重新绑定到当前会话：优先恢复该会话快照；没有快照则显式清空，
    /// 绝不保留上一个会话的任务。
    /// </summary>
    public void ReloadTodosForCurrentSession()
    {
        if (string.IsNullOrEmpty(_sessionId))
        {
            todoStore.Reset();
            return;
        }

        try
        {
            todoStore.ReplaceFromFileOrEmpty(TodoPathFor(_sessionId));
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "load session todos failed");
            todoStore.Reset();
        }
    }

    /// <summary>切换到已有会话：恢复 UI 消息/LLM 上下文/增量状态/输入历史/任务/变体组。</summary>
    public async Task SwitchToAsync(string sessionId, string novelId)
    {
        // 共享 TodoStore 此刻承载的是「当前活跃会话」的任务；宿主在切换前已
        // SaveTodos 落盘。这里不能再向本引擎的旧 _sessionId 保存，否则会把
        // 另一个会话的任务清单覆盖进目标会话的快照文件。
        var session = await store.GetSession(sessionId);
        if (session is null)
        {
            // 会话不存在 → 退化为新会话
            NewSession();
            agent.CurrentNovelId = novelId;
            Activate();
            return;
        }

        _sessionId = session.Id;
        agent.CurrentNovelId = novelId;
        _sessionPersistenceFaulted = false;
        LoadSessionTodosOrEmpty(_sessionId);
        await HarnessEffectRegistry.LoadFromStoreAsync(novelStore, novelId);

        // LLM 仅加载 compact 后的上下文消息
        await RestoreContextFromDbAsync(_sessionId);

        // 恢复增量追踪状态：从 JSONL 轻量元数据推导
        var (nextOrder, lastEntryId) = await store.GetSessionMetadataAsync(_sessionId);
        _nextOrder = nextOrder;
        _persistedMessageCount = agent.State.Messages.Count;
        _noteScanIndex = agent.State.Messages.Count;
        _autoContinueCount = 0;
        _lastRollReason = null;
        AssertOrderInvariant();
        _lastParentEntryId = lastEntryId;

        // 恢复输入历史
        try
        {
            var dbHistory = await store.GetInputHistory(_sessionId, limit: 100);
            dbHistory.Reverse();
            _inputHistory.Clear();
            _inputHistory.AddRange(dbHistory);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "load session input history failed");
        }

        await LoadLastVariantSetAsync();
        Activate();
    }

    /// <summary>把 ConversationLoop 的每轮持久化回调指向本引擎（切换对话后必须调用）。</summary>
    public void Activate()
    {
        agent.SessionId = _sessionId;
        agent.OnMessagesReady = PersistReadyMessagesAsync;

        // ★ 上下文接续：换页请求交给 Host 执行（写 window 条目 + 清空模型侧 + 记账）。
        // 必须在首次 prompt 之前装配（循环首次创建时取走回调与选项）。
        // compact 模式下 agent.ContextManagement == null，走原压缩路径。
        agent.OnNewContextRequested = (reason, _) => RollContextWindowAsync(reason);
    }

    // ══════════════════════════════════════════════════════════
    //  编排：RunPromptAsync
    // ══════════════════════════════════════════════════════════

    /// <summary>
    /// 手工编辑 config.yaml 不会走设置页的 Reapply；发送前比较当前模型配置，
    /// 只刷新 context window / thinking 预算。模型名不一致时留给设置页/重启处理，
    /// 避免在 API 实例仍是旧模型时只改 profile 造成口径错配。
    /// </summary>
    private void RefreshContextProfileFromConfig()
    {
        if (agent.State.ModelName is not { Length: > 0 } modelName)
            return;

        var config = configStore.Load();
        if (
            !string.Equals(
                config.Providers.DefaultModel,
                modelName,
                StringComparison.OrdinalIgnoreCase
            )
        )
            return;

        var profile = AgentProfile.BuildProfile(
            modelName,
            config.Providers.ContextWindowSize,
            config.Providers.ThinkingLevel
        );
        if (
            agent.ModelProfile is { } current
            && current.ContextWindowTokens == profile.ContextWindowTokens
            && current.ThinkingBudgetTokens == profile.ThinkingBudgetTokens
            && current.IsAdaptiveThinking == profile.IsAdaptiveThinking
        )
            return;

        agent.ApplyModelProfile(profile);
        log.LogInformation(
            "context profile refreshed from config: window={Window} thinking={Thinking}",
            profile.ContextWindowTokens,
            profile.ThinkingBudgetTokens
        );
    }

    private void SetInteractionContext()
    {
        if (interactionHub is null)
            return;
        interactionHub.CurrentContext = new Core.Interactions.InteractionContext(
            TurnHost,
            _sessionId,
            agent.CurrentNovelId,
            TurnId: Guid.NewGuid().ToString("N")[..12]
        );
    }

    /// <summary>
    /// 发送用户消息：主动压缩预检 → 更新 token 显示 → bridge.SendAsync → 持久化。
    /// 处理取消（interrupt 事件）、上下文溢出（compact + 成功恢复后重试）、通用异常。
    /// </summary>
    public async Task RunPromptAsync(string text, CancellationToken ct)
    {
        if (_sessionPersistenceFaulted)
        {
            OnSystemNotice?.Invoke("会话保存故障尚未恢复，已拒绝继续生成以防止历史记录缺失。");
            return;
        }

        // 手工编辑 config.yaml 不会触发设置页保存路径；在发送前按当前配置重建
        // profile，保证 context-window-size 这类手工修改下一轮生效。
        RefreshContextProfileFromConfig();

        await RunTurnAsync(
            prepare: async () =>
            {
                await InjectNovelContextAsync();

                // 主动压缩预检：接近动态阈值时先压缩再发送，阈值与显示分母一致（ModelProfile 窗口）
                var estimatedTokens = calibrator.Project(
                    ConversationLoop.EstimateMessagesTokens(agent.State.Messages)
                );
                var compactPercent = agent.ModelProfile?.CompactThresholdPercent ?? 0.85;
                var contextWindow = agent.ModelProfile?.ContextWindowTokens
                    ?? configStore.Load().Providers.ContextWindowSize;
                var compactThreshold = (long)(contextWindow * compactPercent);
                var keepRecentTokens = agent.ModelProfile?.ScaledKeepRecentTokens ?? 20_000;
                // ★ 模式互斥：接续模式在发送前只换页（不压缩）；compact 模式保持原压缩路径。
                if (estimatedTokens > compactThreshold)
                {
                    if (_contextManagement is { Mode: ContextMode.Continuation })
                        await RollContextWindowAsync("threshold");
                    else
                        await AutoCompactAsync(keepRecentTokens, ct, text);
                }

                // ★ 新用户消息 = 新的接续预算（自动接续次数清零，上一轮的换页原因作废）
                _autoContinueCount = 0;
                _lastRollReason = null;
            },
            send: token => bridge.SendAsync(text, token),
            // 溢出发生在已提交的 turn 内：用户消息/工具结果已在上下文里。
            // 压缩后必须“继续”同一上下文，绝不能重新 Prompt(text) 再追加一次用户消息。
            retryAfterOverflow: token => RunContinuationAsync(token),
            captureNotes: true,
            ct: ct
        );
    }

    /// <summary>
    /// 重新生成某个用户回合：把模型上下文裁到目标用户消息（纯重试保留它，编辑则裁到它之前），
    /// 后续消息以目标父节点为新 parent 追加，旧助手分支自然落到非活跃路径。
    /// </summary>
    /// <param name="visibleUserMessageOrdinal">目标用户消息在 UI 可见用户消息中的零基序号
    /// （过滤注入消息/ask_user 回复，与 <see cref="SessionMessageMapper"/> 一致）。</param>
    /// <param name="editedText">编辑后的文本；null = 纯重试（保留原用户消息）。</param>
    /// <param name="targetEntryId">持久化目标 entryId；有则优先于序号（UI 列表可能因 compact 已过期）。</param>
    public async Task<bool> RetryFromUserMessageAsync(
        int visibleUserMessageOrdinal,
        string? editedText,
        CancellationToken ct,
        string? targetEntryId = null
    )
    {
        if (_sessionPersistenceFaulted)
        {
            OnSystemNotice?.Invoke("会话保存故障尚未恢复，已拒绝继续生成以防止历史记录缺失。");
            return false;
        }
        if (bridge.IsProcessing)
        {
            OnSystemNotice?.Invoke("Agent 正在处理中，请等待当前回合结束后再重试");
            return false;
        }

        List<Core.Data.ChatMessage> active;
        try
        {
            active = await store.GetActiveMessages(_sessionId);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "retry: read active messages failed");
            OnSystemNotice?.Invoke("读取会话历史失败，无法重试");
            return false;
        }

        Core.Data.ChatMessage? target;
        if (!string.IsNullOrEmpty(targetEntryId))
        {
            // UI 列表可能停在 compact 之前：目标已不在当前 active path，但 entryId 仍在
            // append-only 分片里。按 as-of 上下文精确取回它，而不是用过期序号猜。
            target = active.FirstOrDefault(m =>
                string.Equals(m.EntryId, targetEntryId, StringComparison.Ordinal)
                && IsVisibleUserMessage(m)
            );
            if (target is null)
            {
                var asOf = await store.GetContextMessages(
                    _sessionId,
                    ct,
                    asOfEntryId: targetEntryId
                );
                target = asOf.FirstOrDefault(m =>
                    string.Equals(m.EntryId, targetEntryId, StringComparison.Ordinal)
                    && IsVisibleUserMessage(m)
                );
            }
        }
        else
        {
            var visibleUsers = active.Where(IsVisibleUserMessage).ToList();
            target =
                visibleUserMessageOrdinal >= 0 && visibleUserMessageOrdinal < visibleUsers.Count
                    ? visibleUsers[visibleUserMessageOrdinal]
                    : null;
        }

        if (target is null || string.IsNullOrEmpty(target.EntryId) || !IsVisibleUserMessage(target))
        {
            OnSystemNotice?.Invoke("找不到可重试的用户消息");
            return false;
        }

        // 纯重试：保留目标用户消息，只丢弃它之后的助手分支。
        // 编辑后重发：新用户消息从目标消息的父节点开始，旧用户消息本身也不再属于活跃路径。
        var branchParent = editedText is null ? target.EntryId : target.ParentEntryId;

        try
        {
            var restored = await RestoreContextToEntryAsync(
                target.EntryId,
                includeEntry: editedText is null,
                ct
            );
            if (!restored)
            {
                OnSystemNotice?.Invoke("上下文恢复失败，无法重试");
                return false;
            }

            var (nextOrder, _) = await store.GetSessionMetadataAsync(_sessionId);
            _nextOrder = nextOrder;
            _persistedMessageCount = agent.State.Messages.Count;
            // 不依赖 leaf：新消息的 parentId 链决定活跃路径，旧助手分支自然被排除。
            _lastParentEntryId = branchParent;
            // 回退后的前缀已经扫描过，避免「编辑后重发」再次扫描旧消息产生重复随手记。
            _noteScanIndex = agent.State.Messages.Count;
            _autoContinueCount = 0;
            _lastRollReason = null;
            AssertOrderInvariant();
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "retry: rewind context failed");
            OnSystemNotice?.Invoke("回退会话上下文失败，无法重试");
            return false;
        }

        if (editedText is null)
        {
            await RunContinuationAsync(ct);
        }
        else
        {
            // 编辑后重发走完整 prompt 路径：先由 RunPromptAsync 的 prepare 做 novel 上下文
            // 注入与主动压缩，再由 Agent.Prompt 追加用户消息。这样 BeforeRun 注入的本体
            // harness 会排在用户消息之前；若在这里手工追加再 Continue，harness 会被注入到
            // 用户消息之后，同时上下文里还留着旧 harness，形成重复与错序。
            await RunPromptAsync(editedText, ct);
        }
        return true;
    }

    /// <summary>
    /// 把模型上下文裁到指定 entry：用于重试/编辑后重发。
    /// 与 <see cref="RestoreContextFromDbAsync"/> 不同，这里按 entryId 截断，而不是按 leaf。
    /// </summary>
    private async Task<bool> RestoreContextToEntryAsync(
        string entryId,
        bool includeEntry,
        CancellationToken ct
    )
    {
        // as-of target：目标之后的 window/compact 不能先截断上下文再截取前缀。
        var context = await store.GetContextMessages(_sessionId, ct, asOfEntryId: entryId);
        var index = context.FindIndex(message =>
            string.Equals(message.EntryId, entryId, StringComparison.Ordinal)
        );
        if (index < 0)
            return false;

        var count = includeEntry ? index + 1 : index;
        var prefix = new LlmChatMessage[count];
        for (var i = 0; i < count; i++)
            prefix[i] = MapDbMessageToChatMessage(context[i]);

        agent.ReplaceMessages(prefix);
        var boundary = await store.GetWindowBoundaryAsync(_sessionId, ct, asOfEntryId: entryId);
        agent.SetContextWindowState(boundary);
        return true;
    }

    /// <summary>继续当前回合（不追加用户消息），供重试与自动接续共用。</summary>
    private Task RunContinuationAsync(CancellationToken ct) =>
        RunTurnAsync(
            prepare: InjectNovelContextAsync,
            send: token => bridge.ContinueAsync(token),
            retryAfterOverflow: token => RunContinuationAsync(token),
            captureNotes: false,
            ct: ct
        );

    /// <summary>
    /// 一轮发送/继续的公共执行体：准备上下文 → 调 Agent → 增量落盘 → 错误恢复。
    /// 发送与重试共用同一套取消/溢出/持久化故障语义。
    /// </summary>
    private async Task RunTurnAsync(
        Func<Task> prepare,
        Func<CancellationToken, Task> send,
        Func<CancellationToken, Task> retryAfterOverflow,
        bool captureNotes,
        CancellationToken ct
    )
    {
        // ★ 取消的唯一出口：prepare / send / 溢出恢复（包括 catch 块里再发起的压缩）都可能抛
        // OperationCanceledException。异常一旦逃出命令任务，ReactiveUI 会把它升级成
        // UnhandledErrorException 并直接终止进程——用户按“停止”就崩，根因就在这里。
        // C# 的 catch 块内抛出的异常不会被同级的后续 catch 捕获，所以必须在这层兜住。
        try
        {
            await RunTurnCoreAsync(prepare, send, retryAfterOverflow, captureNotes, ct);
        }
        catch (OperationCanceledException)
        {
            await PersistInterruptAsync();
        }
    }

    /// <summary>
    /// 落盘用户中断。必须使用 <see cref="CancellationToken.None"/>：此时 ct 已取消，
    /// 继续传 ct 会让中断记录写不进去，还会被误判成“会话保存故障”而锁死后续发送。
    /// </summary>
    private async Task PersistInterruptAsync()
    {
        try
        {
            // 回合被中断，in_progress 任务不可能再被模型完成，回退避免界面卡在「进行中」。
            // 这一步也放进 try：本方法从 catch 块调用，绝不能再抛出任何异常。
            todoStore.RevertInProgressToPending();
            if (!await TryPersistNewMessagesAsync())
                return;

            await store.SaveSessionEvent(
                _sessionId,
                agent.CurrentNovelId ?? "",
                new SessionEvent
                {
                    EventType = SessionEventType.Interrupt,
                    ParentEntryId = _lastParentEntryId,
                    Order = _nextOrder,
                    Content = "用户中断生成",
                },
                CancellationToken.None
            );
            _nextOrder++;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "persist interrupt failed");
        }
    }

    private async Task RunTurnCoreAsync(
        Func<Task> prepare,
        Func<CancellationToken, Task> send,
        Func<CancellationToken, Task> retryAfterOverflow,
        bool captureNotes,
        CancellationToken ct
    )
    {
        try
        {
            await prepare();
            // 提交准备期间（上下文注入 / 压缩预检）用户可能已按停止：进入 Agent 循环前兑现取消，
            // 避免已取消的请求仍然开跑、停止按钮看起来无效。
            ct.ThrowIfCancellationRequested();
            SetInteractionContext();

            await send(ct);
            await PersistNewMessagesAsync();
            if (captureNotes)
                await CaptureNotesAsync(ct);
            await PersistLoopStopEventAsync();

            // ★ 被迫换页或可恢复停止后自动接续（直接接着做；模型判断已完成会自然停下）
            while (
                ContextRollPolicy.ShouldAutoContinue(_lastRollReason, _autoContinueCount)
                || ContextRollPolicy.ShouldAutoContinueAfterStop(
                    agent.LastLoopStop?.Code,
                    _autoContinueCount
                )
            )
            {
                _autoContinueCount++;
                _lastRollReason = null;
                SetInteractionContext();
                await bridge.ContinueAsync(ct);
                await PersistNewMessagesAsync();
                await PersistLoopStopEventAsync();
            }
        }
        catch (SessionPersistenceException ex)
        {
            // 持久化故障终止本轮：in_progress 任务不可能再被模型完成，回退避免卡在「进行中」
            todoStore.RevertInProgressToPending();
            HandleSessionPersistenceFailure(ex);
        }
        catch (ContextOverflowException ex)
        {
            // provider 的真实报错必须留痕：仅 compact 条目记录了 reason=overflow，
            // 但 1M 配置下究竟是真溢出、max_tokens 拒绝还是网关限长，需要原文判断。
            log.LogWarning(
                ex,
                "context overflow: message={Message} http={HttpStatus} window={Window} live={Live} projected={Projected} messages={Messages}",
                ex.Message,
                ex.HttpStatusCode,
                agent.ModelProfile?.ContextWindowTokens,
                agent.LiveContextTokens,
                calibrator.Project(CompactionEngine.EstimateContextTokens(agent.State.Messages)),
                agent.State.Messages.Count
            );

            // 上下文溢出自动恢复：按模式走各自唯一路径。
            // 一次成功压缩本身就是有效的恢复，重置重试计数；若压缩未显著降低
            // token，CompactForOverflowAsync 会返回 false，不会进入无界重试。
            if (!await TryPersistNewMessagesAsync())
                return;

            if (_sessionPersistenceFaulted)
            {
                todoStore.RevertInProgressToPending();
                return;
            }

            var keepRecentTokensOverflow = agent.ModelProfile?.ScaledKeepRecentTokens ?? 20_000;
            var relieved = await RelieveOverflowAsync(keepRecentTokensOverflow, ct);
            if (relieved)
            {
                // compact 模式的完成行已经展示「压缩完成 + 摘要」，不再追加
                // “已压缩，正在继续…”；接续模式没有摘要行，仍保留换页提示。
                if (_contextManagement is { Mode: ContextMode.Continuation })
                    OnSystemNotice?.Invoke("上下文过长，已开启新的上下文页，正在继续...");
                await retryAfterOverflow(ct);
                return;
            }
            todoStore.RevertInProgressToPending();
            OnSystemNotice?.Invoke(
                _contextManagement is { Mode: ContextMode.Continuation }
                    ? "上下文过长，页切换失败。请开启新会话。"
                    : "上下文过长，自动恢复未成功。请使用 /compact 或开启新会话。"
            );
        }
        // 取消不在这里处理：必须冒泡到 RunTurnAsync 的单一出口，否则会逃进 ReactiveCommand。
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 任意非中断异常终止本轮：in_progress 任务回退，避免 UI 永远显示「进行中」
            todoStore.RevertInProgressToPending();
            if (!await TryPersistNewMessagesAsync())
                return;
            try
            {
                var (httpStatusCode, _, isContextOverflow) =
                    Core.Infrastructure.LlmErrorHelper.Extract(ex);
                var errorCode =
                    ex is StabilityHarness.Lyapunov.StabilityViolationException ? "stability"
                    : isContextOverflow ? "context_overflow"
                    : httpStatusCode?.ToString() ?? "network";
                await store.SaveSessionEvent(
                    _sessionId,
                    agent.CurrentNovelId ?? "",
                    new SessionEvent
                    {
                        EventType = SessionEventType.Error,
                        ParentEntryId = _lastParentEntryId,
                        Order = _nextOrder,
                        ErrorCode = errorCode,
                        Content = ex.InnerException?.Message ?? ex.Message,
                    },
                    // 错误可能由取消引发；收尾写入不能再被已取消的 token 打断。
                    CancellationToken.None
                );
                _nextOrder++;
            }
            catch (Exception innerEx)
            {
                HandleSessionPersistenceFailure(innerEx);
            }
        }
    }

    /// <summary>UI 可见用户消息的过滤口径（与 SessionMessageMapper 的历史气泡一致）。</summary>
    private static bool IsVisibleUserMessage(Core.Data.ChatMessage message)
    {
        var text = message.Content ?? "";
        return message.Role == MessageRole.User
            && message.EventType != SessionEventType.Compact
            && !string.IsNullOrWhiteSpace(text)
            && !SessionInternalMessages.IsInjectedUserMessage(text)
            && !SessionInternalMessages.IsAskUserReply(text);
    }

    /// <summary>更新小说上下文（每次发消息前调用）。文本块与 TUI 逐字符一致。</summary>
    private async Task InjectNovelContextAsync()
    {
        var novelId = agent.CurrentNovelId;
        if (string.IsNullOrEmpty(novelId))
        {
            agent.SetNovelContext(
                "⚡ 当前没有加载任何小说项目。如果用户想创建新小说，先用 ask_user 确认，不要直接调用 create_novel。"
            );
            return;
        }

        try
        {
            var novel = await novelStore.GetNovel(novelId);
            if (novel is null)
                return;

            // 与 TUI 共用同一构建器（Core.Prompts.NovelContextBlock）：总纲摘要 + 卷纲概览 + 章节进度
            var chapters = novel.Chapters.OrderBy(c => c.Order).ToList();
            var volumes = await novelStore.GetVolumes(novelId);
            agent.SetNovelContext(Core.Prompts.NovelContextBlock.Build(novel, chapters, volumes));
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "inject novel context failed");
        }
    }

    // ══════════════════════════════════════════════════════════
    //  压缩引擎
    // ══════════════════════════════════════════════════════════

    /// <summary>
    /// 尝试开启一次「会被引擎真正执行」的压缩。已有压缩时返回 false 且不发任何事件：
    /// UI 的压缩状态行必须严格一对一，否则被拒绝的尝试会用 End 清掉真正进行中的状态行。
    /// </summary>
    private bool TryBeginCompact()
    {
        if (_compactUiActive || _compactor.IsCompacting)
            return false;

        _compactUiActive = true;
        OnCompactStart?.Invoke();
        return true;
    }

    /// <summary>结束当前压缩状态；没有 Start 的 End 一律忽略，保证事件配对。</summary>
    private void EndCompact(string message, string? summary = null)
    {
        if (!_compactUiActive)
            return;

        _compactUiActive = false;
        OnCompactEnd?.Invoke(message, summary);
    }

    /// <summary>把引擎给出的失败原因并进状态行文案，避免只显示笼统的“压缩失败”。</summary>
    private string CompactFailureMessage(string prefix) =>
        string.IsNullOrWhiteSpace(_lastCompactError) ? prefix : $"{prefix}：{_lastCompactError}";

    /// <summary>手动/智能压缩入口（/compact）。</summary>
    public async Task<CompactOutcome> CompactAsync(
        bool smart,
        int keepRecent,
        CancellationToken ct = default
    )
    {
        // ★ 模式互斥：接续模式不使用压缩（有损摘要与换页语义互相干扰），指路到换页机制
        if (_contextManagement is { Mode: ContextMode.Continuation })
            return new CompactOutcome(
                CompactOutcomeKind.Rejected,
                0,
                0,
                "接续模式不使用压缩：上下文接近上限时会自动开启新页。"
            );

        var messages = agent.State.Messages;
        var novelId = agent.CurrentNovelId;
        if (string.IsNullOrEmpty(novelId) || messages.Count == 0)
            return new CompactOutcome(CompactOutcomeKind.Rejected, 0, 0, "没有可压缩的会话");
        if (messages.Count <= keepRecent)
            return new CompactOutcome(
                CompactOutcomeKind.Rejected,
                messages.Count,
                messages.Count,
                $"消息数 ({messages.Count}) 未超过保留阈值 ({keepRecent})，无需压缩"
            );

        if (smart && agent.MessageScorer is not null)
            return await CompactSmartCoreAsync(keepRecent, ct);

        if (!TryBeginCompact())
            return new CompactOutcome(
                CompactOutcomeKind.Rejected,
                messages.Count,
                messages.Count,
                "压缩进行中，请稍候再试"
            );

        _lastCompactSummary = null;
        var keep = Math.Min(keepRecent, messages.Count);
        var endMessage = "上下文压缩失败";
        try
        {
            var result = await PrepareAndCompactAsync(
                messages,
                keep,
                "manual",
                willRetry: false,
                ct: ct
            );
            if (result is CompactResult.RejectedInProgress or CompactResult.RejectedWrongMode)
            {
                endMessage = DescribeRejection(result);
                return new CompactOutcome(
                    CompactOutcomeKind.Rejected,
                    messages.Count,
                    keep,
                    RejectionMessage(result)
                );
            }
            if (result == CompactResult.TooSmall)
            {
                endMessage = CompactionEngine.TooSmallMessage;
                return new CompactOutcome(
                    CompactOutcomeKind.Failed,
                    messages.Count,
                    messages.Count,
                    CompactionEngine.TooSmallMessage
                );
            }
            if (result == CompactResult.Failed)
            {
                endMessage = CompactFailureMessage("上下文压缩失败");
                return new CompactOutcome(
                    CompactOutcomeKind.Failed,
                    messages.Count,
                    keep,
                    endMessage
                );
            }
            endMessage = $"上下文压缩完成：{messages.Count} → {KeptMessageCountAfterCompact()} 条";
            return new CompactOutcome(
                CompactOutcomeKind.Done,
                messages.Count,
                KeptMessageCountAfterCompact(),
                null
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 用户停止：正常控制流，不报错、不外抛（手动压缩也可能被停止按钮取消）。
            endMessage = "压缩已取消";
            return new CompactOutcome(
                CompactOutcomeKind.Failed,
                messages.Count,
                messages.Count,
                endMessage
            );
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "compact session failed");
            _lastCompactError = ex.Message;
            endMessage = CompactFailureMessage("上下文压缩失败");
            return new CompactOutcome(CompactOutcomeKind.Failed, messages.Count, 0, endMessage);
        }
        finally
        {
            EndCompact(endMessage, _lastCompactSummary);
        }
    }

    private async Task<CompactOutcome> CompactSmartCoreAsync(int keepRecent, CancellationToken ct)
    {
        var messages = agent.State.Messages;
        if (!TryBeginCompact())
            return new CompactOutcome(
                CompactOutcomeKind.Rejected,
                messages.Count,
                messages.Count,
                "压缩进行中，请稍候再试"
            );

        _lastCompactSummary = null;
        var endMessage = "智能压缩失败";
        try
        {
            var result = await PrepareAndCompactAsync(
                messages,
                keepRecent,
                "smart",
                willRetry: false,
                ct: ct,
                smart: true
            );

            if (result is CompactResult.RejectedInProgress or CompactResult.RejectedWrongMode)
            {
                endMessage = DescribeRejection(result);
                return new CompactOutcome(
                    CompactOutcomeKind.Rejected,
                    messages.Count,
                    messages.Count,
                    RejectionMessage(result)
                );
            }
            if (result == CompactResult.TooSmall)
            {
                endMessage = CompactionEngine.TooSmallMessage;
                return new CompactOutcome(
                    CompactOutcomeKind.Failed,
                    messages.Count,
                    messages.Count,
                    CompactionEngine.TooSmallMessage
                );
            }
            if (result == CompactResult.Failed)
            {
                endMessage = CompactFailureMessage("智能压缩失败");
                return new CompactOutcome(
                    CompactOutcomeKind.Failed,
                    messages.Count,
                    messages.Count,
                    endMessage
                );
            }
            endMessage = $"智能压缩完成：{messages.Count} → {KeptMessageCountAfterCompact()} 条";
            return new CompactOutcome(
                CompactOutcomeKind.Done,
                messages.Count,
                KeptMessageCountAfterCompact(),
                null
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            endMessage = "智能压缩已取消";
            return new CompactOutcome(
                CompactOutcomeKind.Failed,
                messages.Count,
                messages.Count,
                endMessage
            );
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "compact session with message scorer failed");
            _lastCompactError = ex.Message;
            endMessage = CompactFailureMessage("智能压缩失败");
            return new CompactOutcome(CompactOutcomeKind.Failed, messages.Count, 0, endMessage);
        }
        finally
        {
            EndCompact(endMessage, _lastCompactSummary);
        }
    }

    /// <summary>自动压缩：token 阈值触发，按 token 预算切尾，静默执行。</summary>
    private async Task AutoCompactAsync(
        int keepRecentTokens,
        CancellationToken ct,
        string? pendingAuthorMessage = null
    )
    {
        var messages = agent.State.Messages;
        var novelId = agent.CurrentNovelId;
        if (string.IsNullOrEmpty(novelId) || messages.Count == 0)
            return;

        // 已有压缩在跑：不能再发一条 Start/End，否则它的 End 会把对方的状态行提前收掉，
        // 等对方真正结束时又新增一条「压缩中」——用户会看到压缩状态闪两次。
        if (!TryBeginCompact())
        {
            log.LogDebug("auto-compact skipped: another compaction is in progress");
            return;
        }

        _lastCompactSummary = null;
        var endMessage = "自动压缩失败";
        try
        {
            var r = await PrepareAndCompactAsync(
                messages,
                keepRecent: 0,
                "threshold",
                willRetry: false,
                keepRecentTokens: keepRecentTokens,
                pendingAuthorMessage: pendingAuthorMessage,
                ct: ct
            );
            endMessage = DescribeAutoCompact(r, messages.Count);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            endMessage = "自动压缩已取消";
            throw;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "auto-compact session failed");
            _lastCompactError = ex.Message;
            endMessage = CompactFailureMessage("自动压缩失败");
        }
        finally
        {
            // 无论成功、失败还是取消，都必须结束 UI 的压缩态，否则界面永久停在「压缩中」。
            EndCompact(endMessage, _lastCompactSummary);
        }
    }

    private string DescribeAutoCompact(CompactResult result, int before) =>
        result switch
        {
            CompactResult.RejectedInProgress or CompactResult.RejectedWrongMode =>
                DescribeRejection(result),
            CompactResult.TooSmall => CompactionEngine.TooSmallMessage,
            CompactResult.Failed => CompactFailureMessage("自动压缩失败"),
            _ => $"自动压缩完成：{before} → {KeptMessageCountAfterCompact()} 条",
        };

    /// <summary>上下文溢出时压缩：compact 后验证 token 是否真的降低，无效时返回 false 防死循环。</summary>
    private async Task<bool> CompactForOverflowAsync(int keepRecentTokens, CancellationToken ct)
    {
        var messages = agent.State.Messages;
        var novelId = agent.CurrentNovelId;

        // 消息不足时：若监控器冻结（累计口径虚高触发 BudgetExhausted），解冻重设基线即恢复
        if (string.IsNullOrEmpty(novelId) || messages.Count == 0)
        {
            var monitor = agent.StabilityMonitor;
            if (monitor is not null && monitor.IsFrozen)
            {
                monitor.Unfreeze(
                    calibrator.Project(CompactionEngine.EstimateContextTokens(messages))
                );
                return true;
            }
            return false;
        }

        // 已有压缩在跑：不能再发一条 Start/End（会提前收掉对方的状态行）。
        if (!TryBeginCompact())
        {
            log.LogDebug(
                "compact after context overflow skipped: another compaction is in progress"
            );
            return false;
        }

        var tokensBefore = calibrator.Project(CompactionEngine.EstimateContextTokens(messages));
        _lastCompactSummary = null;
        var endMessage = "上下文溢出压缩失败";
        try
        {
            var result = await PrepareAndCompactAsync(
                messages,
                keepRecent: 0,
                "overflow",
                willRetry: true,
                keepRecentTokens: keepRecentTokens,
                ct: ct
            );

            // 两种拒绝语义分开：已有压缩进行中 → true 交上层重试；模式互斥 → false 停止重试
            // （接续模式下什么都不做，重试永远无用；此路径仅在未来新增触发源漏判模式时才可达）。
            if (result is CompactResult.RejectedInProgress or CompactResult.RejectedWrongMode)
            {
                log.LogDebug(
                    "compact after context overflow: rejected ({Reason})",
                    result == CompactResult.RejectedInProgress ? "in progress" : "wrong mode"
                );
                endMessage = DescribeRejection(result);
                return result == CompactResult.RejectedInProgress;
            }
            if (result == CompactResult.TooSmall)
            {
                endMessage = CompactionEngine.TooSmallMessage;
                return false;
            }
            if (result == CompactResult.Failed)
            {
                endMessage = CompactFailureMessage("上下文溢出压缩失败");
                return false;
            }

            var tokensAfter = calibrator.Project(
                CompactionEngine.EstimateContextTokens(agent.State.Messages)
            );
            var requiredDrop = Math.Max(1_024L, tokensBefore / 10);
            if (tokensAfter >= tokensBefore - requiredDrop)
            {
                log.LogWarning(
                    "compact after context overflow: token count did not drop enough (before={Before}, after={After}, requiredDrop={RequiredDrop})",
                    tokensBefore,
                    tokensAfter,
                    requiredDrop
                );
                endMessage = "上下文溢出压缩未显著降低 token，请开启新会话";
                return false;
            }

            // 压缩后仍高于 pre-flight 阈值：再重试只会重复溢出，直接失败并保留 UI 提示。
            if (
                agent.ModelProfile is { ContextWindowTokens: > 0 } profile
                && tokensAfter >= profile.ContextWindowTokens * profile.PreflightThresholdPercent
            )
            {
                log.LogWarning(
                    "compact after context overflow: still above preflight threshold (after={After}, threshold={Threshold})",
                    tokensAfter,
                    profile.ContextWindowTokens * profile.PreflightThresholdPercent
                );
                endMessage = "上下文溢出压缩后仍在安全阈值以上，请开启新会话";
                return false;
            }
            endMessage =
                $"上下文溢出压缩完成：{messages.Count} → {KeptMessageCountAfterCompact()} 条";
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            endMessage = "上下文溢出压缩已取消";
            // 交给 RunTurnAsync 的单一取消出口：这里再抛一次也只会逃出 catch 块，
            // 正是此前“按停止就崩溃”的根因。
            throw;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "compact after context overflow failed");
            _lastCompactError = ex.Message;
            endMessage = CompactFailureMessage("上下文溢出压缩失败");
            return false;
        }
        finally
        {
            EndCompact(endMessage, _lastCompactSummary);
        }
    }

    /// <summary>压缩被拒绝时的结束事件文案（两种拒绝语义不同，不能混）。</summary>
    private static string DescribeRejection(CompactResult result) =>
        result == CompactResult.RejectedInProgress
            ? "压缩请求被拒绝（已有压缩进行中）"
            : "压缩请求被拒绝（当前为接续模式）";

    /// <summary>压缩被拒绝时展示给用户的原因。</summary>
    private static string RejectionMessage(CompactResult result) =>
        result == CompactResult.RejectedInProgress
            ? "压缩进行中，请稍候再试"
            : "接续模式不使用压缩：上下文接近上限时会自动开启新页。";

    /// <summary>宿主适配：把压缩请求交给 Core.CompactionEngine，并推进本会话的计数链。</summary>
    private async Task<CompactResult> PrepareAndCompactAsync(
        IReadOnlyList<LlmChatMessage> messages,
        int keepRecent,
        string reason,
        bool willRetry,
        CancellationToken ct = default,
        int keepRecentTokens = 0,
        bool smart = false,
        string? pendingAuthorMessage = null
    )
    {
        var execution = await _compactor.CompactAsync(
            new CompactionRequest(
                _sessionId,
                agent.CurrentNovelId ?? "",
                reason,
                _nextOrder,
                KeepRecent: keepRecent,
                KeepRecentTokens: keepRecentTokens,
                Smart: smart,
                WillRetry: willRetry,
                ParentEntryId: _lastParentEntryId,
                PendingAuthorMessage: pendingAuthorMessage
            ),
            ct
        );

        _lastCompactSummary =
            execution.Status == CompactionStatus.Success ? execution.Summary : null;
        _lastCompactError = execution.Status == CompactionStatus.Success ? null : execution.Error;

        if (execution.Status == CompactionStatus.Success)
        {
            _nextOrder += execution.OrderConsumed;
            _persistedMessageCount = agent.State.Messages.Count;
            AssertOrderInvariant();
            if (execution.CompactEntryId is not null)
                _lastParentEntryId = execution.CompactEntryId;
            ResetStabilityMonitor(
                calibrator.Project(CompactionEngine.EstimateContextTokens(agent.State.Messages))
            );
        }

        return execution.Status switch
        {
            CompactionStatus.Success => CompactResult.Success,
            CompactionStatus.RejectedInProgress => CompactResult.RejectedInProgress,
            CompactionStatus.RejectedWrongMode => CompactResult.RejectedWrongMode,
            CompactionStatus.TooSmall => CompactResult.TooSmall,
            _ => CompactResult.Failed,
        };
    }

    /// <summary>压缩后 LLM 可见的保留消息数（不含摘要消息；outcome/toast 用实际值而非请求值）。</summary>
    private int KeptMessageCountAfterCompact() => Math.Max(0, agent.State.Messages.Count - 1);

    // ══════════════════════════════════════════════════════════
    //  decompress
    // ══════════════════════════════════════════════════════════

    /// <summary>恢复被压缩的消息原文。无 blockId 返回块列表 Markdown；有则写文件，返回结果文案 Markdown。</summary>
    public async Task<string> DecompressAsync(string blockId)
    {
        if (string.IsNullOrEmpty(_sessionId))
            return "没有活动会话。";

        try
        {
            if (string.IsNullOrWhiteSpace(blockId))
            {
                var blocks = await store.ListCompactBlocksAsync(_sessionId);
                if (blocks.Count == 0)
                    return "当前没有可恢复的压缩块。";

                var list = string.Join(
                    "\n",
                    blocks.Select(b =>
                        $"- `{b.BlockId}`（{b.MessageCount} 条）：{b.Summary[..Math.Min(60, b.Summary.Length)]}"
                    )
                );
                return $"可恢复的压缩块:\n\n{list}\n\n用 `/decompress <blockId>` 恢复指定块。";
            }

            var messages = await store.ReadCompactedMessagesAsync(_sessionId, blockId);
            if (messages is null || messages.Count == 0)
                return $"压缩块 {blockId} 无法恢复（不存在或创建于迁移前）。";

            var text = string.Join("\n\n", messages.Select(m => $"[{m.Role}]\n{m.Content}"));
            var cacheDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".cache",
                "mythology",
                "decompress"
            );
            Directory.CreateDirectory(cacheDir);
            var ts = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
            var filePath = Path.Combine(cacheDir, $"{blockId}-{ts}.txt");
            await File.WriteAllTextAsync(filePath, text);

            return $"压缩块 {blockId}（{messages.Count} 条消息）已写入：\n`{filePath}`";
        }
        catch (Exception ex)
        {
            return $"恢复失败: {ex.Message}";
        }
    }

    // ══════════════════════════════════════════════════════════
    //  分支导航 + 标签
    // ══════════════════════════════════════════════════════════

    /// <summary>切换分支：中止 Agent → 可选生成分支摘要 → 保存 leaf → 双恢复 → 重导元数据。</summary>
    public async Task SwitchBranchAsync(string branchPointEntryId, bool generateSummary)
    {
        bridge.Stop(); // 中止运行中的 Agent，防止旧事件污染新上下文

        if (generateSummary)
            await GenerateAndSaveBranchSummaryAsync(branchPointEntryId);

        await store.SaveSessionLeaf(
            _sessionId,
            agent.CurrentNovelId ?? "",
            new SessionLeaf { TargetId = branchPointEntryId }
        );

        await RestoreContextFromDbAsync(_sessionId);

        // ★ 分支回溯到最后一页之前：该分支的上下文已被页边界封住（模型拿到空上下文）。
        // 复位为首页语义——页片段仍会注入并提示可用 history_* 检索该分支的历史。
        if (agent.State.Messages.Count == 0 && agent.ContextWindowState.StartOrder > 0)
        {
            agent.SetContextWindowState(ContextWindowState.First);
            log.LogInformation(
                "branch navigation: branch point precedes last context window → reset to first page"
            );
        }

        var (nextOrder, lastEntryId) = await store.GetSessionMetadataAsync(_sessionId);
        _nextOrder = nextOrder;
        _persistedMessageCount = agent.State.Messages.Count;
        AssertOrderInvariant();
        _lastParentEntryId = lastEntryId;

        OnSystemNotice?.Invoke(generateSummary ? "已导航到新分支点（含摘要）" : "已导航到新分支点");
    }

    private async Task GenerateAndSaveBranchSummaryAsync(string branchPointEntryId)
    {
        try
        {
            var activeMessages = await store.GetActiveMessages(_sessionId);
            var branchMessages = activeMessages
                .Where(m => m.EntryId is not null && m.ParentEntryId is not null)
                .ToList();

            var fromIndex = branchMessages.FindIndex(m => m.ParentEntryId == branchPointEntryId);
            if (fromIndex < 0)
                return;

            var abandonedMessages = branchMessages.Skip(fromIndex).ToList();
            if (abandonedMessages.Count == 0)
                return;

            var contentBuilder = new StringBuilder();
            foreach (var msg in abandonedMessages)
            {
                var role = msg.Role switch
                {
                    MessageRole.User => "用户",
                    MessageRole.Assistant => "助手",
                    MessageRole.Tool => $"工具({msg.ToolName})",
                    _ => "系统",
                };
                var text = msg.Content;
                if (text.Length > 200)
                    text = text[..200] + "...";
                contentBuilder.AppendLine($"[{role}] {text}");
            }

            var summary = await GenerateSummaryWithLlmAsync(contentBuilder.ToString());
            var firstAbandonedEntryId = abandonedMessages.FirstOrDefault()?.EntryId;

            await store.SaveBranchSummary(
                _sessionId,
                agent.CurrentNovelId ?? "",
                new BranchSummary
                {
                    EntryId = null,
                    ParentEntryId = branchPointEntryId,
                    FromId = firstAbandonedEntryId,
                    Summary = summary,
                    Order = _nextOrder,
                }
            );
            _nextOrder++;
        }
        catch (Exception ex)
        {
            OnSystemNotice?.Invoke($"生成分支摘要失败: {ex.Message}");
        }
    }

    private async Task<string> GenerateSummaryWithLlmAsync(
        string abandonedContent,
        CancellationToken ct = default
    )
    {
        var api = agent.TornadoApi;
        if (api is null)
            return "（无法生成摘要：未配置 LLM）";

        var conversation = api.Chat.CreateConversation();
        conversation.AddSystemMessage(
            "你是一个对话摘要助手。请用1-3句话简洁概括以下对话内容的核心要点，"
                + "重点关注：1) 用户的主要意图 2) 助手的关键输出 3) 为什么可能被放弃。"
                + "只输出摘要文本，不要加任何前缀或格式。"
        );
        conversation.AddUserMessage($"请概括以下被放弃的对话分支：\n\n{abandonedContent}");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(CloudTimings.AuxiliaryLlmTimeout);
        var sb = new StringBuilder();
        await foreach (var chunk in conversation.StreamResponseEnumerable(token: timeoutCts.Token))
            sb.Append(chunk);
        var response = sb.ToString();
        return string.IsNullOrWhiteSpace(response) ? "（摘要生成失败）" : response.Trim();
    }

    /// <summary>为分支节点添加可读标签。</summary>
    public async Task LabelAsync(string branchPointEntryId, string targetEntryId, string labelText)
    {
        try
        {
            await store.SaveSessionLabel(
                _sessionId,
                agent.CurrentNovelId ?? "",
                new SessionLabel
                {
                    EntryId = null,
                    ParentEntryId = branchPointEntryId,
                    TargetId = targetEntryId,
                    Label = labelText,
                    Order = _nextOrder,
                }
            );
            _nextOrder++;
            OnSystemNotice?.Invoke($"已添加标签: {labelText}");
        }
        catch (Exception ex)
        {
            OnSystemNotice?.Invoke($"添加标签失败: {ex.Message}");
        }
    }

    // ══════════════════════════════════════════════════════════
    //  变体持久化 + 输入历史 + Todo 快照
    // ══════════════════════════════════════════════════════════

    /// <summary>持久化变体组到 JSONL（VariantSetCreated），确保会话恢复后可重新打开。</summary>
    public async Task PersistVariantSetAsync(ExploreDetails explore)
    {
        _lastExploreDetails = explore;
        try
        {
            var json = JsonSerializer.Serialize(explore, JsonHelper.JsonOptions);
            await store.SaveSessionEvent(
                _sessionId,
                agent.CurrentNovelId ?? "",
                new SessionEvent
                {
                    EventType = SessionEventType.VariantSetCreated,
                    ParentEntryId = _lastParentEntryId,
                    Order = _nextOrder,
                    Content = json,
                }
            );
            _nextOrder++;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "persist variant set failed");
        }
    }

    /// <summary>会话恢复时加载最近变体组（内存优先，否则从 JSONL 反序列化）。</summary>
    private async Task LoadLastVariantSetAsync()
    {
        _lastExploreDetails = null;
        try
        {
            var json = await store.GetLastVariantSetContentAsync(_sessionId);
            if (!string.IsNullOrWhiteSpace(json))
            {
                var explore = JsonSerializer.Deserialize<ExploreDetails>(
                    json,
                    JsonHelper.JsonOptions
                );
                if (explore?.Variants is { Count: > 0 })
                    _lastExploreDetails = explore;
            }
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "load variant set failed");
        }
    }

    /// <summary>记录一条输入历史（JSONL + 内存）。</summary>
    public async Task SaveInputHistoryAsync(string text)
    {
        var t = text.Trim();
        if (t.Length == 0)
            return;
        if (_inputHistory.Count == 0 || _inputHistory[^1] != t)
            _inputHistory.Add(t);
        try
        {
            await store.SaveInputHistory(_sessionId, t);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "save input history failed");
        }
    }

    private void SaveCurrentSessionTodos()
    {
        if (string.IsNullOrEmpty(_sessionId))
            return;
        try
        {
            todoStore.SaveTo(TodoPathFor(_sessionId));
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "save session todos failed");
        }
    }

    private void LoadSessionTodosOrEmpty(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
            return;
        try
        {
            todoStore.ReplaceFromFileOrEmpty(TodoPathFor(sessionId));
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "load session todos failed");
            todoStore.Reset();
        }
    }

    private string TodoPathFor(string sessionId) => Path.Combine(_todoRoot, $"{sessionId}.json");

    // ═══════════════════════════════════════════════════════════
    //  上下文接续（Codex context management 语义）— 镜像 TuiApp.NewContext.cs
    //
    //  时序不变量：Agent._messages 是 ConversationLoop._persistedMessages 的镜像，
    //  唯一正确的重置点是 agent.ReplaceMessages([])；_persistedMessageCount 必须与清空绑定；
    //  _nextOrder 只递增（window 行占用一个 order）。
    // ═══════════════════════════════════════════════════════════

    /// <summary>上下文管理选项（null = compact 模式：不注入页片段与提醒、不走换页分支）。</summary>
    /// <summary>
    /// 上下文管理选项（null = compact）。<b>直读 Agent</b>而不是缓存副本：设置页支持运行期热切换，
    /// 缓存副本会让换页/压缩守卫读到过期模式。
    /// </summary>
    private ContextManagementOptions? _contextManagement => agent.ContextManagement;

    /// <summary>
    /// 压缩 / 换页后重置稳定性监控器：Unfreeze 在未冻结时直接 return，只调它会让
    /// TotalTokens 停留在高位 → 重试首轮再次被 pre-flight 拦截。Reset 归零后
    /// SeedTokenCount 只在 TotalTokens == 0 时生效，用于从新基线起步。
    /// </summary>
    private void ResetStabilityMonitor(long estimatedTokens)
    {
        if (agent.StabilityMonitor is not { } monitor)
            return;

        monitor.Reset();
        if (estimatedTokens > 0)
            monitor.SeedTokenCount(estimatedTokens);
    }

    /// <summary>
    /// 执行一次换页（**run 边界**调用：循环登记、run 正常结束后执行）：写 window 条目（滚动分片 + 记账），
    /// 并把模型侧消息清空（UI 不动）。
    /// 返回 false = 模式不是接续 / 无会话 / 本页为空 / 落盘失败（调用方按模式处理，**绝不回落压缩**）。
    /// </summary>
    /// <summary>最近一次换页原因（threshold | overflow | model）；用于决定新页是否自动接续。</summary>
    private string? _lastRollReason;

    /// <summary>当前用户消息下已自动接续的次数（用户每发一条新消息清零，防无界消耗）。</summary>
    private int _autoContinueCount;

    private async Task<bool> RollContextWindowAsync(string reason)
    {
        // ★ 模式互斥：只有接续模式产生 page —— compact 模式下任何调用都是空操作
        if (_contextManagement is not { Mode: ContextMode.Continuation })
            return false;

        if (string.IsNullOrEmpty(_sessionId) || string.IsNullOrEmpty(agent.CurrentNovelId))
            return false;

        // 空页不换：本页没有可封存的内容，再换只会白写条目并原地打转。
        if (agent.State.Messages.Count == 0)
            return false;

        try
        {
            var novelId = agent.CurrentNovelId;
            var previousWindowId = agent.ContextWindowState.WindowId;

            // 交接说明（new_context(note:)，模型自写）与任务锚点（系统自动，封页最后一条用户消息）：
            // note 同时写进 window 行（重启/恢复后仍可见）与新页状态；锚点只进页状态。
            var handoffNote = agent.ConsumeNewContextNote();
            var taskAnchor = await TryReadTaskAnchorAsync(previousWindowId);

            var (windowId, entryId, order) = await store.StartNewContextWindowAsync(
                _sessionId,
                novelId,
                reason,
                _nextOrder,
                note: handoffNote
            );

            _nextOrder = order + 1;
            _lastParentEntryId = entryId;

            agent.ReplaceMessages([]);
            _persistedMessageCount = 0;

            agent.SetContextWindowState(
                new ContextWindowState(
                    windowId,
                    previousWindowId,
                    "w0",
                    _nextOrder,
                    taskAnchor,
                    reason,
                    handoffNote
                )
            );
            _lastRollReason = reason;

            ResetStabilityMonitor(calibrator.Project(CompactionEngine.EstimateContextTokens([])));
            AssertOrderInvariant();

            // 不弹通知、不写会话面板：机制对用户隐藏（仅日志可查）
            log.LogInformation(
                "context window roll: reason={Reason} window={Window} order={Order}",
                reason,
                windowId,
                order
            );

            TryIndexSealedWindow(previousWindowId, novelId);
            return true;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "context window roll failed");
            return false;
        }
    }

    /// <summary>任务锚点最大长度（超出截断；它在每轮片段里出现，必须便宜）。</summary>
    private const int TaskAnchorMaxChars = 300;

    /// <summary>
    /// 读取刚封页的最后一条用户消息作为任务锚点 —— 换页不携带历史，但模型必须知道自己在做什么
    /// （跨页续做时用户往往只说「继续」）。失败/空 → null，绝不影响换页本身。
    /// </summary>
    private async Task<string?> TryReadTaskAnchorAsync(string sealedWindowId)
    {
        if (string.IsNullOrEmpty(_sessionId) || string.IsNullOrEmpty(sealedWindowId))
            return null;

        try
        {
            var items = await store.ListHistoryItemsAsync(
                _sessionId,
                sealedWindowId,
                role: "user",
                toolName: null,
                limit: 1,
                recentFirst: true,
                maxCharsPerItem: TaskAnchorMaxChars * 4,
                CancellationToken.None
            );
            var content = items.Count > 0 ? items[0].Content?.Trim() : null;
            if (string.IsNullOrEmpty(content))
                return null;
            return content.Length <= TaskAnchorMaxChars
                ? content
                : content[..TaskAnchorMaxChars] + "…";
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "read task anchor failed");
            return null;
        }
    }

    /// <summary>
    /// 溢出恢复分支（**模式互斥**，唯一入口）：接续 → 换页；compact → 分片压缩。
    /// 两条路径互不回落——接续模式下换页失败即报错，不做有损压缩。
    /// </summary>
    private Task<bool> RelieveOverflowAsync(int keepRecentTokens, CancellationToken ct) =>
        _contextManagement is { Mode: ContextMode.Continuation }
            ? RollContextWindowAsync("overflow")
            : CompactForOverflowAsync(keepRecentTokens, ct);

    /// <summary>
    /// 封页后异步建立向量索引（仅 vector_retrieval: true 且注入 kernel 时）。
    /// fire-and-forget：失败只记日志。
    /// </summary>
    private void TryIndexSealedWindow(string windowId, string novelId)
    {
        if (_contextManagement is not { VectorRetrieval: true })
            return;
        var kernel = retrievalKernel;
        if (kernel is null)
            return;

        var sessionId = _sessionId;
        _ = Task.Run(async () =>
        {
            try
            {
                var items = await store.ListHistoryItemsAsync(
                    sessionId,
                    windowId,
                    role: null,
                    toolName: null,
                    limit: 200,
                    recentFirst: false,
                    maxCharsPerItem: 0
                );
                foreach (var item in items)
                    await Core.Vector.ConversationHistorySearch.IndexItemAsync(
                        kernel,
                        novelId,
                        sessionId,
                        item
                    );
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "index sealed window failed");
            }
        });
    }
}
