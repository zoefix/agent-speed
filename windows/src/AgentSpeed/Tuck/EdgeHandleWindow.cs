using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Automation.Provider;
using AgentSpeed.App;
using AgentSpeed.Interop;
using AgentSpeed.Orb.Gpu;
using AgentSpeed.Presentation.Layout;

namespace AgentSpeed.Tuck;

/// <summary>What an edge handle's window reports.</summary>
internal interface IEdgeHandleInput
{
    IRawElementProviderSimple AutomationProvider { get; }

    /// <summary>The pointer came onto the handle's target, or left it.</summary>
    void OnHandleHover(bool over);

    void OnHandlePressed();

    void OnHandleDpiChanged();
}

/// <summary>
/// The window of an edge handle (DESIGN 2, <i>Tuck into the edge</i>): a small layered popup over the handle's pointer target,
/// never activated, a tool window (no taskbar button, no Alt+Tab), drawn from one bitmap. The window it stands for owns it, so
/// it never outlives that window.
/// </summary>
internal sealed unsafe class EdgeHandleWindow : IDisposable
{
    private const string ClassName = "AgentSpeedEdgeHandle";
    private static readonly Dictionary<nint, EdgeHandleWindow> Windows = [];
    private static bool s_registered;

    private readonly IEdgeHandleInput _input;
    private readonly nint _owner;
    private bool _topmost;
    private bool _trackingLeave;

    public EdgeHandleWindow(nint owner, IEdgeHandleInput input)
    {
        _owner = owner;
        _input = input;
        EnsureClass();
        Handle = User32.CreateWindowEx(WS_EX.LAYERED | WS_EX.TOOLWINDOW | WS_EX.NOACTIVATE, ClassName, "Agent Speed Edge Handle", WS.POPUP,
            -32000, -32000, 1, 1, owner, 0, Kernel32.GetModuleHandle(null), 0);
        if (Handle == 0)
        {
            throw new InvalidOperationException($"CreateWindowEx failed ({Marshal.GetLastPInvokeError()}).");
        }

        Windows[Handle] = this;
    }

    public nint Handle { get; private set; }

    /// <summary>Moves the window to a rectangle in physical pixels.</summary>
    public void Place(RectD rect) =>
        User32.SetWindowPos(Handle, 0, (int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height, SWP.NOZORDER | SWP.NOACTIVATE | SWP.NOOWNERZORDER);

    /// <summary>
    /// Comes up without taking the focus: above every normal window like its owner, or right above its owner, so that what
    /// covers the window covers its handle.
    /// </summary>
    public void Show(bool topmost)
    {
        SetTopmost(topmost);
        var above = topmost ? HWND.TOPMOST : User32.GetWindow(_owner, GW.HWNDPREV);
        var flags = SWP.NOMOVE | SWP.NOSIZE | SWP.NOACTIVATE | SWP.NOOWNERZORDER | SWP.SHOWWINDOW;
        User32.SetWindowPos(Handle, above, 0, 0, 0, 0, above == Handle ? flags | SWP.NOZORDER : flags);
    }

    public void SetTopmost(bool topmost)
    {
        if (_topmost != topmost)
        {
            _topmost = topmost;
            User32.SetWindowPos(Handle, topmost ? HWND.TOPMOST : HWND.NOTOPMOST, 0, 0, 0, 0,
                SWP.NOMOVE | SWP.NOSIZE | SWP.NOACTIVATE | SWP.NOOWNERZORDER);
        }
    }

    public void Hide()
    {
        _trackingLeave = false;
        User32.ShowWindow(Handle, SW.HIDE);
    }

    public void Dispose()
    {
        if (Handle != 0)
        {
            var handle = Handle;
            Windows.Remove(handle);
            Handle = 0;
            User32.DestroyWindow(handle);
        }
    }

    private nint OnMessage(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        switch (message)
        {
            case WM.MOUSEACTIVATE:
                return MA.NOACTIVATE;
            case WM.NCHITTEST:
                return OrbNative.HTCLIENT;
            case WM.MOUSEMOVE:
                if (!_trackingLeave)
                {
                    var track = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = TME.LEAVE, hwndTrack = hwnd };
                    _trackingLeave = User32.TrackMouseEvent(ref track);
                    _input.OnHandleHover(true);
                }

                return 0;
            case WM.MOUSELEAVE:
                _trackingLeave = false;
                _input.OnHandleHover(false);
                return 0;
            case WM.LBUTTONDOWN:
            case WM.RBUTTONDOWN:
                _input.OnHandlePressed();
                return 0;
            case WM.DPICHANGED:
                _input.OnHandleDpiChanged();
                return 0;
            case OrbNative.WM_GETOBJECT:
                if ((int)(long)lParam == OrbNative.UiaRootObjectId)
                {
                    return AutomationInteropProvider.ReturnRawElementProvider(hwnd, (nint)wParam, lParam, _input.AutomationProvider);
                }

                break;
            case WM.ERASEBKGND:
                return 1;
            case WM.NCDESTROY:
                // Destroyed with its owner.
                Windows.Remove(hwnd);
                Handle = 0;
                break;
        }

        return User32.DefWindowProc(hwnd, message, wParam, lParam);
    }

    private static void EnsureClass()
    {
        if (s_registered)
        {
            return;
        }

        fixed (char* name = ClassName)
        {
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)sizeof(WNDCLASSEX),
                lpfnWndProc = &WindowProc,
                hInstance = Kernel32.GetModuleHandle(null),
                hCursor = User32.LoadCursor(0, IDC.ARROW),
                lpszClassName = name,
            };
            if (User32.RegisterClassEx(wc) == 0 && Marshal.GetLastPInvokeError() != Errors.ERROR_CLASS_ALREADY_EXISTS)
            {
                throw new InvalidOperationException($"RegisterClassEx failed ({Marshal.GetLastPInvokeError()}).");
            }
        }

        s_registered = true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WindowProc(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        try
        {
            if (Windows.TryGetValue(hwnd, out var window))
            {
                return window.OnMessage(hwnd, message, wParam, lParam);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"Edge handle message 0x{message:X4} failed.", ex);
        }

        return User32.DefWindowProc(hwnd, message, wParam, lParam);
    }
}
