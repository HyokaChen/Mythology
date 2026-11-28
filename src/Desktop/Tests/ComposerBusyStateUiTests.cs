using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Core.Agent;
using Core.Data;
using Core.Shared;
using Core.Stability;
using Core.Tools;
using Desktop.Services;
using Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using ReactiveUI.Primitives;
using Xunit;

namespace Desktop.Tests;

/// <summary>
/// 发送/停止按钮的真实 UI 回归（无头 Avalonia）：
/// 空闲只显示发送；Enter 受理后，为等待引擎准备（上下文注入 / 压缩预检）的阶段
/// 停止必须可见、发送暂时退场，避免 ReactiveCommand 执行期的 :disabled 灰态闪帧。
///
/// 复现方式：门控 INovelStore.GetNovel，让引擎的 InjectNovelContextAsync 挂起；
/// 此窗口内真实视图的 StopButton 必须可见、SendButton 不可见。
/// </summary>
public sealed class ComposerBusyStateUiTests : IDisposable
{
    private static readonly HeadlessUiHost Ui = HeadlessUiHost.Instance;

    private readonly string _base = Path.Combine(
        Path.GetTempPath(),
        $"myth-composer-busy-{Guid.NewGuid():N}"
    );
    private readonly ConversationViewModel _vm;
    private readonly DesktopAgentBridge _bridge;
    private readonly GatedNovelStore _gate;

    public ComposerBusyStateUiTests()
    {
        var novelsRoot = Path.Combine(_base, "novels");
        var storeDir = Path.Combine(_base, "store");
        Directory.CreateDirectory(novelsRoot);
        Directory.CreateDirectory(storeDir);

        var registry = new ToolRegistry();
        var agent = new Agent(registry, null) { CurrentNovelId = "n1" };
        var store = new FileNovelStore(novelsRoot, storeDir);
        store.SaveNovel(new Novel { Id = "n1", Title = "测试小说" }).GetAwaiter().GetResult();

        var (gatedStore, gate) = GatedNovelStore.Wrap(store);
        _gate = gate;
        _bridge = new DesktopAgentBridge(agent);
        var engine = new SessionEngine(
            _bridge,
            new FileSessionStore(storeDir, novelsRoot),
            gatedStore,
            new TodoStore(),
            new ContextTokenCalibrator(),
            new ConfigStore(storeDir),
            NullLogger.Instance
        );
        _vm = new ConversationViewModel(
            _bridge,
            engine,
            gatedStore,
            tools: registry,
            novelsRoot: novelsRoot
        );
        _vm.CurrentNovelId = "n1";
        engine.NewSession();
    }

    public void Dispose()
    {
        _gate.Release();
        try
        {
            Directory.Delete(_base, recursive: true);
        }
        catch
        {
            // 清理失败不影响测试结论
        }
    }

    [Fact]
    public void Submit_ShowsStopImmediately_BeforeEnginePrepCompletes()
    {
        Ui.Run(() =>
        {
            var view = new Desktop.Views.ConversationView { DataContext = _vm };
            var send = view.FindControl<Button>("SendButton");
            var stop = view.FindControl<Button>("StopButton");
            Assert.NotNull(send);
            Assert.NotNull(stop);

            var window = new Window
            {
                Width = 900,
                Height = 700,
                Content = view,
            };
            window.Show();
            try
            {
                // 空闲只显示发送：停止按钮不是 steering 入口的常驻控件。
                Assert.False(stop!.IsVisible);
                Assert.True(send!.IsVisible);

                _vm.InputText = "继续写";
                _vm.SendMessageCommand.Execute().Subscribe();
                // ReactiveCommand 的 delegate 必须同步进入 SendMessageAsync：
                // 若这里已经是 false，说明状态翻转被调度到下一轮消息循环，灰态仍可能渲染一帧。
                Assert.True(_vm.IsSubmitting);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();

                // 引擎卡在上下文注入（门未开）：提交态必须已让发送按钮退场。
                Assert.True(_vm.IsSubmitting);
                Assert.True(_vm.IsBusy);
                Assert.False(send!.IsVisible);
                Assert.True(stop!.IsVisible);
                Assert.True(stop.IsEnabled);

                _gate.Release();
                PumpUntil(
                    () => send!.IsVisible && !stop!.IsVisible,
                    "提交结束并恢复发送按钮、隐藏停止按钮"
                );
                Assert.False(_vm.IsBusy);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>运行中：发送按钮退场，停止按钮可用；必须先停止再发送。</summary>
    [Fact]
    public void WhileProcessing_ShowsStopNotSend()
    {
        Ui.Run(() =>
        {
            var view = new Desktop.Views.ConversationView { DataContext = _vm };
            var send = view.FindControl<Button>("SendButton");
            var stop = view.FindControl<Button>("StopButton");
            Assert.NotNull(send);
            Assert.NotNull(stop);

            var window = new Window
            {
                Width = 900,
                Height = 700,
                Content = view,
            };
            window.Show();
            try
            {
                _vm.IsProcessing = true;
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();

                Assert.False(send!.IsVisible);
                Assert.True(stop!.IsVisible);
                Assert.True(stop.IsEnabled);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>
    /// 运行中且有草稿：Esc 先清空输入，绝不直接中断回合；停止需要再按一次 Esc。
    /// 锁住真实视图的 KeyDown 接线，而不只是 VM 的 HandleEscape 单测。
    /// </summary>
    [Fact]
    public void Escape_WithDraft_ClearsInputWithoutStopping()
    {
        Ui.Run(() =>
        {
            var view = new Desktop.Views.ConversationView { DataContext = _vm };
            var input = view.FindControl<TextBox>("InputBox");
            Assert.NotNull(input);

            var window = new Window
            {
                Width = 900,
                Height = 700,
                Content = view,
            };
            window.Show();
            try
            {
                _vm.IsProcessing = true;
                _vm.InputText = "草稿";
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();

                input!.Focus();
                input.RaiseEvent(
                    new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape }
                );

                Dispatcher.UIThread.RunJobs();
                Assert.Equal("", _vm.InputText);
                Assert.Equal("", input.Text);
                Assert.True(_vm.IsProcessing);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>Ctrl+C 与 Esc 同优先级：有草稿先清空，不中断。</summary>
    [Fact]
    public void CtrlC_WithDraft_ClearsInputWithoutStopping()
    {
        Ui.Run(() =>
        {
            var view = new Desktop.Views.ConversationView { DataContext = _vm };
            var input = view.FindControl<TextBox>("InputBox");
            Assert.NotNull(input);
            var window = new Window
            {
                Width = 900,
                Height = 700,
                Content = view,
            };
            window.Show();
            try
            {
                _vm.IsProcessing = true;
                _vm.InputText = "草稿";
                Dispatcher.UIThread.RunJobs();
                input!.Focus();
                input.RaiseEvent(
                    new KeyEventArgs
                    {
                        RoutedEvent = InputElement.KeyDownEvent,
                        Key = Key.C,
                        KeyModifiers = KeyModifiers.Control,
                    }
                );
                Dispatcher.UIThread.RunJobs();

                Assert.Equal("", _vm.InputText);
                Assert.Equal("", input.Text);
                Assert.True(_vm.IsProcessing);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>Ctrl+C 有选区时必须保留原生复制，不触发 Esc 优先级。</summary>
    [Fact]
    public void CtrlC_WithSelection_KeepsDraft()
    {
        Ui.Run(() =>
        {
            var view = new Desktop.Views.ConversationView { DataContext = _vm };
            var input = view.FindControl<TextBox>("InputBox");
            Assert.NotNull(input);
            var window = new Window
            {
                Width = 900,
                Height = 700,
                Content = view,
            };
            window.Show();
            try
            {
                _vm.IsProcessing = true;
                _vm.InputText = "abc";
                Dispatcher.UIThread.RunJobs();
                input!.Focus();
                input.SelectAll();
                Assert.False(string.IsNullOrEmpty(input.SelectedText));

                input.RaiseEvent(
                    new KeyEventArgs
                    {
                        RoutedEvent = InputElement.KeyDownEvent,
                        Key = Key.C,
                        KeyModifiers = KeyModifiers.Control,
                    }
                );
                Dispatcher.UIThread.RunJobs();

                Assert.Equal("abc", _vm.InputText);
                Assert.True(_vm.IsProcessing);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>输入框失焦时 Ctrl+C 也走 Esc 优先级（视图级兜底）。</summary>
    [Fact]
    public void CtrlC_OnView_FallsBackToPriority()
    {
        Ui.Run(() =>
        {
            var view = new Desktop.Views.ConversationView { DataContext = _vm };
            var window = new Window
            {
                Width = 900,
                Height = 700,
                Content = view,
            };
            window.Show();
            try
            {
                _vm.IsProcessing = true;
                _vm.InputText = "草稿";
                Dispatcher.UIThread.RunJobs();

                view.RaiseEvent(
                    new KeyEventArgs
                    {
                        RoutedEvent = InputElement.KeyDownEvent,
                        Key = Key.C,
                        KeyModifiers = KeyModifiers.Control,
                    }
                );

                Assert.Equal("", _vm.InputText);
                Assert.True(_vm.IsProcessing);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>
    /// 输入框失焦时 Esc 仍能沿视觉树冒泡到 ConversationView：有草稿先清空，不中断。
    /// </summary>
    [Fact]
    public void Escape_OnView_FallsBackToPriority()
    {
        Ui.Run(() =>
        {
            var view = new Desktop.Views.ConversationView { DataContext = _vm };
            var window = new Window
            {
                Width = 900,
                Height = 700,
                Content = view,
            };
            window.Show();
            try
            {
                _vm.IsProcessing = true;
                _vm.InputText = "草稿";
                Dispatcher.UIThread.RunJobs();

                view.RaiseEvent(
                    new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape }
                );

                Assert.Equal("", _vm.InputText);
                Assert.True(_vm.IsProcessing);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>
    /// 提交准备阶段按停止：引擎必须在进入 Agent 循环前兑现取消，
    /// 否则停止按钮可见却阻止不了这次发送。
    /// </summary>
    [Fact]
    public void StopDuringPrep_CancelsBeforeBridgeStarts()
    {
        var bridgeStarts = 0;
        _bridge.OnProcessingChanged += processing =>
        {
            if (processing)
                Interlocked.Increment(ref bridgeStarts);
        };

        Ui.Run(() =>
        {
            var view = new Desktop.Views.ConversationView { DataContext = _vm };
            var window = new Window
            {
                Width = 900,
                Height = 700,
                Content = view,
            };
            window.Show();
            try
            {
                _vm.InputText = "继续写";
                _vm.SendMessageCommand.Execute().Subscribe();
                Assert.True(_vm.IsSubmitting);

                _vm.StopProcessingCommand.Execute().Subscribe();
                _gate.Release();
                PumpUntil(() => !_vm.IsBusy, "停止完成并恢复发送按钮");

                Assert.Equal(0, Volatile.Read(ref bridgeStarts));
                Assert.False(_vm.IsProcessing);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void PumpUntil(Func<bool> condition, string what)
    {
        for (var i = 0; i < 300; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(10);
            if (condition())
                return;
        }
        Assert.Fail($"等待超时：{what}");
    }

    /// <summary>DispatchProxy 门控：GetNovel 挂起直到 Release，其余委托给真实 store。</summary>
    private class GatedNovelStore : DispatchProxy
    {
        private INovelStore _inner = null!;
        private readonly TaskCompletionSource _gate = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public GatedNovelStore() { }

        public static (INovelStore Store, GatedNovelStore Gate) Wrap(INovelStore inner)
        {
            var store = Create<INovelStore, GatedNovelStore>();
            var proxy = (GatedNovelStore)(object)store;
            proxy._inner = inner;
            return (store, proxy);
        }

        public void Release() => _gate.TrySetResult();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;
            if (targetMethod.Name == nameof(INovelStore.GetNovel))
            {
                var id = (string)args![0]!;
                var ct =
                    args.Length > 1 && args[1] is CancellationToken token
                        ? token
                        : CancellationToken.None;
                return GetNovelGatedAsync(id, ct);
            }
            return targetMethod.Invoke(_inner, args);
        }

        private async Task<Novel?> GetNovelGatedAsync(string id, CancellationToken ct)
        {
            await _gate.Task.WaitAsync(ct);
            return await _inner.GetNovel(id, ct);
        }
    }
}
