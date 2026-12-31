using System.Windows.Automation;
using System.Windows.Automation.Provider;

namespace AgentSpeed.Tuck;

/// <summary>
/// UI Automation for an edge handle (DESIGN 7): a button named after its window and speed, whose action brings the window out
/// and keeps it there until the user goes elsewhere. Calls arrive on the UI thread (COM threading).
/// </summary>
internal sealed class EdgeHandleAutomation(Func<nint> hwnd, Func<string> name, Action invoke) : IRawElementProviderSimple, IInvokeProvider
{
    public ProviderOptions ProviderOptions => ProviderOptions.ServerSideProvider | ProviderOptions.UseComThreading;

    public IRawElementProviderSimple? HostRawElementProvider =>
        hwnd() is var handle and not 0 ? AutomationInteropProvider.HostProviderFromHandle(handle) : null;

    public object? GetPatternProvider(int patternId) => patternId == InvokePatternIdentifiers.Pattern.Id ? this : null;

    public object? GetPropertyValue(int propertyId)
    {
        if (propertyId == AutomationElementIdentifiers.NameProperty.Id)
        {
            return name();
        }

        if (propertyId == AutomationElementIdentifiers.ControlTypeProperty.Id)
        {
            return ControlType.Button.Id;
        }

        if (propertyId == AutomationElementIdentifiers.ClassNameProperty.Id)
        {
            return "AgentSpeedEdgeHandle";
        }

        if (propertyId == AutomationElementIdentifiers.IsKeyboardFocusableProperty.Id)
        {
            return false;
        }

        if (propertyId == AutomationElementIdentifiers.IsInvokePatternAvailableProperty.Id)
        {
            return true;
        }

        return null;
    }

    public void Invoke() => System.Windows.Application.Current?.Dispatcher.BeginInvoke(invoke);
}
