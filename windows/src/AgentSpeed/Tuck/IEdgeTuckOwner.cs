namespace AgentSpeed.Tuck;

/// <summary>The floating window an <see cref="EdgeTuck"/> tucks away.</summary>
internal interface IEdgeTuckOwner
{
    nint Handle { get; }

    /// <summary>The pointer is on the window where it rests: on its disc or square, or on its name plate.</summary>
    bool IsPointerOver { get; }

    /// <summary>The session is locked: nothing is drawn.</summary>
    bool IsLocked { get; }

    /// <summary>The window starts to fold or to come out, or got there.</summary>
    void OnTuckChanged();

    /// <summary>A frame of the way in or out: the window's picture goes where <see cref="EdgeTuck.Sample"/> says.</summary>
    void OnTuckFrame(double now);

    /// <summary>
    /// The pointer is on the place of the handle, or between it and the window: for the idle rules it is on the window.
    /// </summary>
    void OnPointerHeld();

    /// <summary>The window is in its handle: it leaves the screen and draws nothing.</summary>
    void EnterHandle();

    /// <summary>The window comes out: back on the screen, still where the handle is.</summary>
    /// <param name="toFront">The user went for it, so it comes in front of its level.</param>
    void LeaveHandle(bool toFront);

    /// <summary>The handle's display changed its scale.</summary>
    void OnHandleDpiChanged();

    /// <summary>An assistive app brought the window out: it says what it shows.</summary>
    void AnnounceExpanded();
}
