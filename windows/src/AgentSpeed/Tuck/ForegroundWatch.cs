using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using AgentSpeed.Interop;

namespace AgentSpeed.Tuck;

/// <summary>Tells when another window becomes the active one than the one that was at the start.</summary>
internal sealed unsafe class ForegroundWatch : IDisposable
{
    private static readonly Dictionary<nint, ForegroundWatch> Watches = [];

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly nint _before = User32.GetForegroundWindow();
    private Action? _left;
    private nint _hook;

    public ForegroundWatch(Action left)
    {
        _left = left;
        _hook = User32.SetWinEventHook(WinEvent.EVENT_SYSTEM_FOREGROUND, WinEvent.EVENT_SYSTEM_FOREGROUND, 0, &OnForegroundChanged, 0, 0,
            WinEvent.WINEVENT_OUTOFCONTEXT);
        if (_hook != 0)
        {
            Watches[_hook] = this;
        }
    }

    public void Dispose()
    {
        _left = null;
        if (_hook != 0)
        {
            Watches.Remove(_hook);
            User32.UnhookWinEvent(_hook);
            _hook = 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnForegroundChanged(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            if (Watches.TryGetValue(hook, out var watch) && hwnd != watch._before)
            {
                watch._dispatcher.BeginInvoke(() => watch._left?.Invoke());
            }
        }
        catch
        {
            // Never let an exception cross the native boundary.
        }
    }
}
