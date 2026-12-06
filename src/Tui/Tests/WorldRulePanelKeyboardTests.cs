using Core.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Tui.Controls;
using Xunit;

namespace Tui.Tests;

/// <summary>世界规则表单的 Ctrl+Enter / Esc 命令必须挂在面板根上（设置窗内也能先于宿主 Esc 命中）。</summary>
public sealed class WorldRulePanelKeyboardTests
{
    [Fact]
    public void Root_RegistersSaveAndCancelCommands()
    {
        var panel = new WorldRulePanel(
            new SetUpPanelLayoutTests.FakeStore(),
            "n1",
            [],
            new Dictionary<EntityType, (string[] Names, string[] Ids)>(),
            NullLogger.Instance
        );

        Assert.Contains(panel.Root.Commands, command => command.Id == "WorldRule.Save");
        Assert.Contains(panel.Root.Commands, command => command.Id == "WorldRule.Cancel");
    }
}
