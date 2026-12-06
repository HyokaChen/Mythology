using Core.Shared;
using Core.Tools;
using LlmTornado.Chat;
using Tui.Services;
using XenoAtom.Terminal.UI;
using XenoAtom.Terminal.UI.Controls;
using XenoAtom.Terminal.UI.Figlet;
using XenoAtom.Terminal.UI.Geometry;
using XenoAtom.Terminal.UI.Styling;

namespace Tui.Controls;

using Data;

/// <summary>
/// 对话面板 — 显示用户和 AI 的消息，支持工具调用渲染。
/// </summary>
public sealed class ConversationPanel
{
    private readonly BackgroundPanel _panel; // 背景面板
    private PanelColors _colors; // 面板颜色配置
    private readonly AgentEventAdapter _adapter; // Agent 事件适配器
    private readonly ToolRegistry _registry; // 工具注册表

    private readonly StreamBubbleManager _streamBubbleManager; // 流式气泡管理器
    private readonly MessageRestorer _messageRestorer; // 消息恢复器

    private readonly Dictionary<string, int> _toolCallItemIndices = new(); // 工具调用项索引
    private readonly Dictionary<string, string> _toolCallNames = new(); // 工具调用名称
    private readonly Dictionary<string, string> _toolCallArgs = new(); // 工具调用参数
    private readonly HashSet<string> _pendingToolKeys = new(); // 参数生成中、尚未开始执行的工具 key
    private int? _compactProgressIndex; // compact 进行中的占位索引

    /// <summary>explore 工具变体选择事件。参数：toolCallId, details object。</summary>
    public event Action<string, object?>? OnExploreVariant;

    /// <summary>导航到实体事件。</summary>
    public event Action<string, string>? OnNavigateToEntity;

    /// <summary>Agent 状态变更事件（UI 三态，见 AgentUiState）。</summary>
    public event Action<TuiState>? AgentStateChanged;

    /// <summary>Agent 回合结束事件。</summary>
    public event Action? AgentTurnEnded;

    /// <summary>获取面板视觉元素。</summary>
    public Visual Visual => _panel;
    private DocumentFlow Flow { get; } // 文档流布局容器，承载所有气泡和工具调用项

    /// <summary>
    /// 初始化 ConversationPanel 实例。
    /// </summary>
    /// <param name="adapter">Agent 事件适配器。</param>
    /// <param name="registry">工具注册表。</param>
    /// <param name="colors">面板颜色配置。</param>
    public ConversationPanel(AgentEventAdapter adapter, ToolRegistry registry, PanelColors colors)
    {
        _adapter = adapter;
        _registry = registry;
        _colors = colors;

        Flow = new DocumentFlow
        {
            FollowTail = true,
            ItemSpacing = 0,
            WheelScrollStep = 4,
        };
        Flow.SetStyle(
            new ScrollViewerStyle
            {
                ScrollBarThickness = 1,
                TrackStyle = Style
                    .None.WithBackground(colors.ConversationBg)
                    .WithForeground(colors.ConversationBg),
                ThumbStyle = Style
                    .None.WithBackground(colors.ConversationBg)
                    .WithForeground(colors.ConversationBg),
            }
        );

        _panel = new BackgroundPanel
        {
            FillStyle = Style.None.WithBackground(colors.ConversationBg),
            Content = Flow,
        };
        _panel.DescendantExpanded += (_, _) => Flow.FollowTail = false;

        _streamBubbleManager = new StreamBubbleManager(Flow, colors);
        _messageRestorer = new MessageRestorer(Flow, registry, colors, OnNavigateToEntity);

        AddHeader();
        WireEvents();
    }

    /// <summary>
    /// 添加对话面板头部：原 Figlet 金色标题保留，左侧配小 logo 点缀（MythMark 字符画）。
    /// Logo 透明处透出面板背景，与 Figlet 渐变均主题无关。
    /// </summary>
    private void AddHeader()
    {
        var logoFiglet = new TextFiglet(ProductInfo.Name)
        {
            Font = FigletPredefinedFont.Ogre,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = Align.Center,
        };
        var gradientBrush = Brush.LinearGradient(
            new GradientPoint(0f, 0f),
            new GradientPoint(1f, 1f),
            [
                new GradientStop(0f, Color.Rgb(0xFA, 0xBD, 0x2F)),
                new GradientStop(0.5f, Color.Rgb(0xFF, 0xF4, 0xD6)),
                new GradientStop(1f, Color.Rgb(0xD6, 0x8A, 0x48)),
            ]
        );
        logoFiglet.Style(
            TextFigletStyle.Default with
            {
                TextStyle = Style.None | TextStyle.Bold,
                ForegroundBrush = gradientBrush,
            }
        );

        Flow.Items.Add(
            new DocumentFlowItem
            {
                Content = new FlowDocument().Add(
                    new Padder
                    {
                        Content = new HStack(MythMark.Build(), logoFiglet).Spacing(2),
                        Padding = new Thickness(0, 1, 0, 1),
                        HorizontalAlignment = Align.Center,
                    }
                ),
                Alignment = DocumentFlowAlignment.Stretch,
                Padding = new Thickness(0),
            }
        );
    }

    /// <summary>
    /// 连接 Agent 事件到 UI 更新。
    /// </summary>
    private void WireEvents()
    {
        _adapter.OnUserMessage += AppendUserMessage;

        _adapter.OnAssistantStart += () => _streamBubbleManager.Clear();

        _adapter.OnThinkingUpdate += accumulatedText =>
            _streamBubbleManager.UpdateThinking(accumulatedText);

        _adapter.OnThinkingEnd += () => _streamBubbleManager.FinalizeThinking();

        _adapter.OnAssistantDelta += delta => _streamBubbleManager.AppendAssistantDelta(delta);

        _adapter.OnAssistantEnd += _ => _streamBubbleManager.FinalizeAssistant();

        _adapter.OnToolPending += (id, name) =>
        {
            // 上下文接续机制对用户隐藏（new_context / history_* 不渲染）
            if (HiddenTools.IsHidden(name))
            {
                _pendingToolKeys.Remove(id);
                return;
            }

            // 参数流一旦开始，思考阶段已经确定结束；收口 thinking 泡泡的 spinner。
            _streamBubbleManager.FinalizeThinking();

            // Started 只发一次；防御性去重，避免 provider alias 变化导致重复卡。
            if (_toolCallItemIndices.ContainsKey(id))
                return;

            _toolCallNames[id] = name;
            _toolCallArgs[id] = "";
            _pendingToolKeys.Add(id);

            var item = ToolCallRenderer.BuildToolCallItem(
                name,
                "正在生成参数…",
                "",
                isRunning: true,
                isError: false,
                _colors
            );

            Flow.Items.Add(item);
            _toolCallItemIndices[id] = Flow.Items.Count - 1;
        };

        _adapter.OnToolStart += (id, name, args) =>
        {
            // 与 OnToolPending 对称：隐藏工具从未建卡
            if (HiddenTools.IsHidden(name))
            {
                _pendingToolKeys.Remove(id);
                return;
            }

            _streamBubbleManager.FinalizeThinking();
            _pendingToolKeys.Remove(id);
            _toolCallNames[id] = name;
            _toolCallArgs[id] = args;

            var (subtitle, paramDisplay) = ToolCallRenderer.ParseToolArgs(args);
            var item = ToolCallRenderer.BuildToolCallItem(
                name,
                subtitle,
                paramDisplay,
                isRunning: true,
                isError: false,
                _colors,
                argsJson: args
            );

            // pending 卡已由参数流事件建好：原地切换为执行中，绝不新增第二张卡。
            if (
                _toolCallItemIndices.TryGetValue(id, out var idx)
                && idx >= 0
                && idx < Flow.Items.Count
            )
            {
                Flow.Items[idx] = item;
                return;
            }

            Flow.Items.Add(item);
            _toolCallItemIndices[id] = Flow.Items.Count - 1;
        };

        _adapter.OnToolEnd += (id, _, isError, result, details) =>
        {
            _pendingToolKeys.Remove(id);

            // 与 OnToolStart 对称：隐藏工具从未建卡，End 直接早退
            if (!_toolCallNames.ContainsKey(id))
            {
                _toolCallArgs.Remove(id);
                _toolCallItemIndices.Remove(id);
                return;
            }

            var toolName = _toolCallNames.GetValueOrDefault(id, "tool");
            _toolCallNames.Remove(id);
            var argsStr = _toolCallArgs.GetValueOrDefault(id, "");
            _toolCallArgs.Remove(id);

            if (!_toolCallItemIndices.Remove(id, out var idx))
                return;
            if (idx < 0 || idx >= Flow.Items.Count)
                return;

            var tool = _registry.TryGet(toolName);
            var category = tool?.Category ?? ToolCategory.Generic;
            var entityType = tool?.EntityType;

            var (subtitle, paramDisplay) = ToolCallRenderer.ParseToolArgs(argsStr);

            Flow.Items[idx] = ToolCallRenderer.BuildToolCallResultItem(
                category,
                entityType,
                toolName,
                subtitle,
                paramDisplay,
                isError,
                // tool_search 卡片：隐藏工具名脱敏（模型侧结果文本不变，仅渲染层处理）
                toolName == "tool_search"
                    ? HiddenTools.Redact(result)
                    : result,
                _colors,
                OnNavigateToEntity,
                details,
                argsStr
            );

            // Explore/enhance tools: trigger variant selection event for any tool returning ExploreDetails
            if (!isError && details is ExploreDetails)
                OnExploreVariant?.Invoke(id, details);
        };

        _adapter.OnInterrupted += () =>
        {
            FinalizeToolCalls(interrupted: true);
            AgentStateChanged?.Invoke(TuiState.Idle);
            AddInterruptMessage();
        };

        _adapter.OnRateLimitWait += (attempt, maxAttempts, delay) =>
        {
            var seconds = Math.Max(1, (int)Math.Round(delay.TotalSeconds));
            AddSystemMessage($"⏳ TPM 限流，等待 {seconds} 秒后自动重试（{attempt}/{maxAttempts}）");
        };

        _adapter.OnError += (rawMessage, httpStatusCode, isContextOverflow, recoverable) =>
        {
            FinalizeToolCalls(interrupted: false);
            AgentStateChanged?.Invoke(TuiState.Idle);
            AddErrorMessage(rawMessage, httpStatusCode, isContextOverflow, recoverable);
        };

        _adapter.OnAgentStart += () => AgentStateChanged?.Invoke(TuiState.Run);
        _adapter.OnAgentEnd += () =>
        {
            FinalizeToolCalls(interrupted: false);
            AgentStateChanged?.Invoke(TuiState.Idle);
            AgentTurnEnded?.Invoke();
        };

        _adapter.OnCompactStart += () =>
        {
            AgentStateChanged?.Invoke(TuiState.Compact);

            var compactBlock = new TextBlock("🔄 正在压缩上下文...")
                .TextAlignment(TextAlignment.Left)
                .HorizontalAlignment(Align.Stretch)
                .Style(
                    new TextBlockStyle
                    {
                        Foreground = _colors.Dim,
                        Background = _colors.ConversationBg,
                        FillBackground = true,
                    }
                );

            Flow.Items.Add(
                new DocumentFlowItem
                {
                    Content = new FlowDocument().Add(compactBlock),
                    Alignment = DocumentFlowAlignment.Stretch,
                    BackgroundStyle = Style
                        .None.WithBackground(_colors.ConversationBg)
                        .WithForeground(_colors.Dim),
                    Padding = new Thickness(3, 1, 3, 1),
                }
            );
            _compactProgressIndex = Flow.Items.Count - 1;
        };

        _adapter.OnCompactEnd += message =>
        {
            if (_compactProgressIndex is { } idx and >= 0 && idx < Flow.Items.Count)
            {
                var doneBlock = new TextBlock($"✅ {message}")
                    .TextAlignment(TextAlignment.Left)
                    .HorizontalAlignment(Align.Stretch)
                    .Style(
                        new TextBlockStyle
                        {
                            Foreground = _colors.Dim,
                            Background = _colors.ConversationBg,
                            FillBackground = true,
                        }
                    );

                Flow.Items[idx] = new DocumentFlowItem
                {
                    Content = new FlowDocument().Add(doneBlock),
                    Alignment = DocumentFlowAlignment.Stretch,
                    BackgroundStyle = Style
                        .None.WithBackground(_colors.ConversationBg)
                        .WithForeground(_colors.Dim),
                    Padding = new Thickness(3, 1, 3, 1),
                };
            }
            _compactProgressIndex = null;
            AgentStateChanged?.Invoke(TuiState.Idle);
        };

        _adapter.OnCircuitBreaker += (_, reason) =>
        {
            ToastService.Show(() =>
                new Toast
                {
                    Title = "断路器触发",
                    // Content 的 string → Visual 隐式转换生成 TextBlock（纯文本，不解析 markup）→ 不转义
                    Content = reason,
                    Severity = ToastSeverity.Error,
                    Duration = TimeSpan.FromSeconds(5),
                }
            );
        };
    }

    /// <summary>
    /// 输入框 Enter 的本地回显：在上下文注入、压缩预检和 Agent 请求之前先把用户气泡画出来。
    /// 调用方随后通过 <see cref="AgentEventAdapter.SuppressNextUserEcho"/> 吞掉 Agent 的
    /// MessageStart 回显，避免同一句话出现两次。
    /// </summary>
    public void ShowUserMessage(string text) => AppendUserMessage(text);

    /// <summary>用户消息气泡的唯一渲染实现（本地回显与 Agent 事件共用）。</summary>
    private void AppendUserMessage(string text)
    {
        _streamBubbleManager.Clear();

        var userBlock = new TextBlock($"👤 {text}")
            .TextAlignment(TextAlignment.Left)
            .Wrap(true)
            .HorizontalAlignment(Align.Stretch)
            .Style(
                new TextBlockStyle
                {
                    Foreground = _colors.UserBubbleFg,
                    Background = _colors.UserBubbleBg,
                    FillBackground = true,
                }
            );
        Flow.Items.Add(
            new DocumentFlowItem
            {
                Content = new FlowDocument().Add(userBlock),
                Alignment = DocumentFlowAlignment.Stretch,
                BackgroundStyle = Style
                    .None.WithBackground(_colors.UserBubbleBg)
                    .WithForeground(_colors.UserBubbleFg),
                Padding = new Thickness(3, 1, 3, 1),
            }
        );
    }

    /// <summary>
    /// 收口仍处于 pending/执行中的工具卡。AgentEnd / 中断 / 错误时调用，
    /// 避免参数流或执行流缺少 End 事件时留下永久 spinner。
    /// </summary>
    private void FinalizeToolCalls(bool interrupted)
    {
        _streamBubbleManager.FinalizeThinking();

        if (_toolCallItemIndices.Count == 0)
        {
            _pendingToolKeys.Clear();
            return;
        }

        foreach (var key in _toolCallItemIndices.Keys.ToList())
        {
            var wasPending = _pendingToolKeys.Contains(key);
            var toolName = _toolCallNames.GetValueOrDefault(key, "tool");
            var argsStr = _toolCallArgs.GetValueOrDefault(key, "");

            _toolCallNames.Remove(key);
            _toolCallArgs.Remove(key);
            _pendingToolKeys.Remove(key);

            if (!_toolCallItemIndices.Remove(key, out var idx))
                continue;
            if (idx < 0 || idx >= Flow.Items.Count)
                continue;

            var tool = _registry.TryGet(toolName);
            var reason =
                interrupted ? "已中断"
                : wasPending ? "未执行"
                : "未完成";
            var (subtitle, paramDisplay) = ToolCallRenderer.ParseToolArgs(argsStr);

            Flow.Items[idx] = ToolCallRenderer.BuildToolCallResultItem(
                tool?.Category ?? ToolCategory.Generic,
                tool?.EntityType,
                toolName,
                string.IsNullOrWhiteSpace(subtitle) ? reason : $"{subtitle} · {reason}",
                paramDisplay,
                isError: true,
                reason,
                _colors,
                onNavigateToEntity: OnNavigateToEntity,
                details: null,
                argsJson: argsStr
            );
        }

        _pendingToolKeys.Clear();
    }

    /// <summary>
    /// 应用主题颜色。
    /// </summary>
    /// <param name="colors">面板颜色配置。</param>
    public void ApplyTheme(PanelColors colors)
    {
        _colors = colors;
        _messageRestorer.SetColors(colors); // 重建气泡时用当前主题色
        _panel.FillStyle = Style.None.WithBackground(colors.ConversationBg);

        Flow.SetStyle(
            new ScrollViewerStyle
            {
                ScrollBarThickness = 1,
                TrackStyle = Style
                    .None.WithBackground(colors.ConversationBg)
                    .WithForeground(colors.ConversationBg),
                ThumbStyle = Style
                    .None.WithBackground(colors.ConversationBg)
                    .WithForeground(colors.ConversationBg),
            }
        );

        // ★ 强制面板重绘：FillStyle 是普通属性，set 不触发渲染；Refresh() 通过 detach/attach
        // 子内容触发 AttachChild → 渲染 + 面板进脏区，新 FillStyle 立即生效。
        _panel.Refresh();
    }

    /// <summary>
    /// 清空对话内容。
    /// </summary>
    public void Clear()
    {
        Flow.Items.Clear();
        _toolCallItemIndices.Clear();
        _toolCallNames.Clear();
        _toolCallArgs.Clear();
        _pendingToolKeys.Clear();
        _streamBubbleManager.Clear();
        AddHeader();
    }

    /// <summary>
    /// 恢复消息到对话面板。
    /// </summary>
    /// <param name="messages">消息数组。</param>
    public void RestoreMessages(ChatMessage[] messages)
    {
        _messageRestorer.Restore(messages);
    }

    /// <summary>
    /// 添加中断消息。
    /// </summary>
    private void AddInterruptMessage()
    {
        _streamBubbleManager.Clear();

        var interruptBlock = new TextBlock("⛔ 中断输出")
            .TextAlignment(TextAlignment.Left)
            .HorizontalAlignment(Align.Stretch)
            .Style(
                new TextBlockStyle
                {
                    Foreground = _colors.InterruptBubbleFg,
                    Background = _colors.InterruptBubbleBg,
                    FillBackground = true,
                }
            );

        Flow.Items.Add(
            new DocumentFlowItem
            {
                Content = new FlowDocument().Add(interruptBlock),
                Alignment = DocumentFlowAlignment.Stretch,
                BackgroundStyle = Style
                    .None.WithBackground(_colors.InterruptBubbleBg)
                    .WithForeground(_colors.InterruptBubbleFg),
                Padding = new Thickness(3, 1, 3, 1),
            }
        );
    }

    /// <summary>
    /// 添加 LLM 错误消息气泡。直接展示 LLM API 原始错误消息，不翻译。
    /// </summary>
    /// <param name="rawMessage">LLM API 原始错误消息。</param>
    /// <param name="httpStatusCode">HTTP 状态码（null = 非 HTTP 错误）。</param>
    /// <param name="isContextOverflow">是否为上下文溢出错误。</param>
    /// <param name="recoverable">是否可自动恢复。</param>
    private void AddErrorMessage(
        string rawMessage,
        int? httpStatusCode,
        bool isContextOverflow,
        bool recoverable
    )
    {
        _streamBubbleManager.Clear();

        var icon = recoverable ? "❗" : "❌";
        var errorText = AgentErrorFormatter.Format(rawMessage, httpStatusCode);
        var errorBlock = new TextBlock($"{icon} 调用出错：{errorText}")
            .TextAlignment(TextAlignment.Left)
            .Wrap(true)
            .HorizontalAlignment(Align.Stretch)
            .Style(
                new TextBlockStyle
                {
                    Foreground = _colors.ErrorBubbleFg,
                    Background = _colors.ErrorBubbleBg,
                    FillBackground = true,
                }
            );

        Flow.Items.Add(
            new DocumentFlowItem
            {
                Content = new FlowDocument().Add(errorBlock),
                Alignment = DocumentFlowAlignment.Stretch,
                BackgroundStyle = Style
                    .None.WithBackground(_colors.ErrorBubbleBg)
                    .WithForeground(_colors.ErrorBubbleFg),
                Padding = new Thickness(3, 1, 3, 1),
            }
        );
    }

    /// <summary>
    /// 添加系统消息。
    /// </summary>
    /// <param name="text">消息文本。</param>
    public void AddSystemMessage(string text)
    {
        var systemBlock = new TextBlock(text)
            .TextAlignment(TextAlignment.Left)
            .Wrap(true)
            .HorizontalAlignment(Align.Stretch)
            .Style(
                new TextBlockStyle
                {
                    Foreground = _colors.ThinkingBubbleFg,
                    Background = _colors.ThinkingBubbleBg,
                    FillBackground = true,
                }
            );

        Flow.Items.Add(
            new DocumentFlowItem
            {
                Content = new FlowDocument().Add(systemBlock),
                Alignment = DocumentFlowAlignment.Stretch,
                BackgroundStyle = Style
                    .None.WithBackground(_colors.ThinkingBubbleBg)
                    .WithForeground(_colors.ThinkingBubbleFg),
                Padding = new Thickness(3, 1, 3, 1),
            }
        );
    }
}
