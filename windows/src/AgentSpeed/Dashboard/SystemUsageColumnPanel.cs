using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace AgentSpeed.Dashboard;

/// <summary>
/// A column of the System usage section (DESIGN 15, Accessibility): one element named by its words
/// (<c>AutomationProperties.Name</c>), its chart the only child, so the texts it already reads are not read again.
/// </summary>
internal sealed class SystemUsageColumnPanel : StackPanel
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ColumnPeer(this);

    private sealed class ColumnPeer(SystemUsageColumnPanel owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        protected override string GetClassNameCore() => nameof(SystemUsageColumnPanel);

        protected override List<AutomationPeer> GetChildrenCore() =>
            [.. ((SystemUsageColumnPanel)Owner).Children.OfType<SystemUsageChart>().Select(UIElementAutomationPeer.CreatePeerForElement)];
    }
}
