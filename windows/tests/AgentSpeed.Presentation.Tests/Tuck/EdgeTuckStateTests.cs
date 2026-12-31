using AgentSpeed.Presentation.Tuck;

namespace AgentSpeed.Presentation.Tests.Tuck;

/// <summary>
/// DESIGN 2, <i>Tuck into the edge</i>, When and Pointer: when a docked window folds, what keeps it out or brings it back,
/// and that nothing runs in between.
/// </summary>
public class EdgeTuckStateTests
{
    /// <summary>A docked window, shown at 0 with the pointer away from it.</summary>
    private static EdgeTuckState Docked(bool reduceMotion = false)
    {
        var state = new EdgeTuckState { ReduceMotion = reduceMotion };
        state.Place(mayTuck: true, shown: true, now: 0);
        return state;
    }

    private static EdgeTuckState Tucked(bool reduceMotion = false)
    {
        var state = Docked(reduceMotion);
        Run(state, 5);
        Assert.Equal(EdgeTuckPhase.Tucked, state.Phase);
        return state;
    }

    /// <summary>Does what the window does: calls at every time the state asked for.</summary>
    private static void Run(EdgeTuckState state, double until)
    {
        for (var i = 0; i < 100 && state.NextWake is { } at && at <= until; i++)
        {
            state.Advance(at);
        }

        state.Advance(until);
    }

    // Folding

    [Fact]
    public void ItFoldsHalfASecondAfterThePointerLeft()
    {
        var state = Docked();
        state.Pointer(onWindow: true, onHandle: false, 0.1);
        Assert.Null(state.NextWake);
        Run(state, 5);
        Assert.Equal(EdgeTuckPhase.Out, state.Phase);

        state.Pointer(false, false, 5);
        Assert.Equal(5.5, state.NextWake!.Value, 6);
        Run(state, 5.45);
        Assert.False(state.IsTucked);
        Run(state, 5.55);
        Assert.Equal(EdgeTuckPhase.Folding, state.Phase);
        Assert.True(state.IsTucked);
        Assert.InRange(state.Progress(5.6), 0.1, 0.9);

        Run(state, 5.8);
        Assert.Equal(EdgeTuckPhase.Tucked, state.Phase);
        Assert.Equal(1, state.Progress(5.8));
        Assert.Null(state.NextWake);
    }

    [Theory]
    [InlineData(EdgeTuckHold.Drag)]
    [InlineData(EdgeTuckHold.Move)]
    [InlineData(EdgeTuckHold.Menu)]
    [InlineData(EdgeTuckHold.Card)]
    [InlineData(EdgeTuckHold.Undo)]
    [InlineData(EdgeTuckHold.Highlight)]
    public void AnythingGoingOnWithTheWindowStartsTheHalfSecondAgain(EdgeTuckHold hold)
    {
        var state = Docked();
        Run(state, 0.4);
        state.Hold(hold, true, 0.4);
        Assert.True(state.IsHeld(hold));
        Assert.Null(state.NextWake);
        Run(state, 5);
        Assert.False(state.IsTucked);

        state.Hold(hold, false, 5);
        Run(state, 5.45);
        Assert.False(state.IsTucked);
        Run(state, 5.55);
        Assert.True(state.IsTucked);
    }

    [Fact]
    public void EveryHoldHasToEnd()
    {
        var state = Docked();
        state.Hold(EdgeTuckHold.Menu, true, 0);
        state.Hold(EdgeTuckHold.Undo, true, 0);
        state.Hold(EdgeTuckHold.Menu, false, 1);
        Assert.Null(state.NextWake);
        state.Hold(EdgeTuckHold.Undo, false, 2);
        Assert.Equal(2.5, state.NextWake!.Value, 6);
    }

    [Fact]
    public void WithoutAPlaceOrHiddenItDoesNotFold()
    {
        var state = new EdgeTuckState();
        state.Place(mayTuck: false, shown: true, 0);
        Assert.Null(state.NextWake);
        state.Place(mayTuck: true, shown: false, 1);
        Assert.Null(state.NextWake);

        // Shown again, or the switch turned on while it is docked: by the same rule.
        state.Place(mayTuck: true, shown: true, 2);
        Assert.Equal(2.5, state.NextWake!.Value, 6);
        state.Place(mayTuck: true, shown: true, 2.3);
        Assert.Equal(2.5, state.NextWake!.Value, 6);
    }

    [Fact]
    public void AnEntranceComesFirst()
    {
        var state = new EdgeTuckState();
        state.Enter(0.5);
        state.Place(mayTuck: true, shown: true, 0);
        Assert.Equal(1, state.NextWake!.Value, 6);
    }

    // Coming out

    [Fact]
    public void TheHandleGrowsUnderThePointerThenTheWindowComesOut()
    {
        var state = Tucked();
        state.Pointer(onWindow: true, onHandle: true, 10);
        Assert.Equal(EdgeTuckPhase.Tucked, state.Phase);
        Assert.True(state.IsGrowing(10.06));
        Assert.Equal(0.875, state.Growth(10.06), 6);

        Run(state, 10.125);
        Assert.Equal(EdgeTuckPhase.Unfolding, state.Phase);
        Assert.False(state.IsTucked);
        Assert.True(state.ComesToFront);
        Assert.Equal(1, state.Growth(10.125));

        Run(state, 11);
        Assert.Equal(EdgeTuckPhase.Out, state.Phase);
        Assert.Equal(0, state.Growth(11));
        Assert.Null(state.NextWake);

        // Away again it goes back.
        state.Pointer(false, false, 12);
        Run(state, 13);
        Assert.Equal(EdgeTuckPhase.Tucked, state.Phase);
    }

    [Fact]
    public void APointerThatPassesByChangesNothing()
    {
        var state = Tucked();
        state.Pointer(true, true, 10);
        state.Pointer(false, false, 10.08);
        Assert.Null(state.NextWake);
        Assert.True(state.IsGrowing(10.1));
        Assert.InRange(state.Growth(10.1), 0.01, 0.99);

        Run(state, 11);
        Assert.Equal(EdgeTuckPhase.Tucked, state.Phase);
        Assert.False(state.IsGrowing(11));
        Assert.Equal(0, state.Growth(11));
    }

    [Fact]
    public void AClickOnTheHandleDoesNotWait()
    {
        var state = Tucked();
        state.Press(10);
        Assert.Equal(EdgeTuckPhase.Unfolding, state.Phase);
        Assert.True(state.ComesToFront);

        var outside = Docked();
        outside.Press(0.1);
        Assert.Equal(EdgeTuckPhase.Out, outside.Phase);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AFoldTurnsBackFromWhereItIs(bool onWindow, bool onHandle)
    {
        var state = Docked();
        state.Advance(0.5);
        Assert.Equal(EdgeTuckPhase.Folding, state.Phase);
        var folded = state.Progress(0.65);
        Assert.InRange(folded, 0.4, 0.5);

        state.Pointer(onWindow, onHandle, 0.65);
        Assert.Equal(EdgeTuckPhase.Unfolding, state.Phase);
        Assert.Equal(folded, state.Progress(0.65), 6);
        Assert.True(state.Progress(0.7) < folded);

        // And a fold that starts while it still comes out turns that back.
        state.Pointer(false, false, 0.66);
        Run(state, 1.17);
        Assert.Equal(EdgeTuckPhase.Folding, state.Phase);
    }

    [Theory]
    [InlineData(EdgeTuckHold.Highlight)]
    [InlineData(EdgeTuckHold.Undo)]
    public void TheRingFromSettingsAndTheUndoChipBringItOut(EdgeTuckHold hold)
    {
        var state = Tucked();
        state.Hold(hold, true, 10);
        Assert.Equal(EdgeTuckPhase.Unfolding, state.Phase);
        Assert.False(state.ComesToFront);
        Run(state, 20);
        Assert.Equal(EdgeTuckPhase.Out, state.Phase);

        state.Hold(hold, false, 20);
        Run(state, 21);
        Assert.Equal(EdgeTuckPhase.Tucked, state.Phase);
    }

    [Fact]
    public void WhatMayNotTuckAnyMoreComesOut()
    {
        var state = Tucked();
        state.Place(mayTuck: false, shown: true, 10);
        Assert.Equal(EdgeTuckPhase.Unfolding, state.Phase);
        Run(state, 15);
        Assert.Equal(EdgeTuckPhase.Out, state.Phase);
        Assert.Null(state.NextWake);
    }

    [Fact]
    public void HiddenItIsOutAtOnceAndStartsAfresh()
    {
        var state = Tucked();
        state.Place(mayTuck: true, shown: false, 10);
        Assert.Equal(EdgeTuckPhase.Out, state.Phase);
        Assert.Equal(0, state.Progress(10));

        // Nothing brings a hidden window back.
        state.Pointer(true, true, 10.5);
        state.Press(10.5);
        state.Expand(10.5);
        Assert.Equal(EdgeTuckPhase.Out, state.Phase);
        Assert.False(state.IsExpanded);
        Assert.Null(state.NextWake);

        state.Pointer(false, false, 11);
        state.Place(mayTuck: true, shown: true, 12);
        Assert.Equal(12.5, state.NextWake!.Value, 6);

        // Halfway into its handle too.
        state.Advance(12.5);
        Assert.True(state.IsMoving);
        state.Place(mayTuck: true, shown: false, 12.6);
        Assert.False(state.IsMoving);
        Assert.Equal(0, state.Progress(12.6));
    }

    // Assistive apps

    [Fact]
    public void BroughtOutByAnAssistiveAppItStaysUntilTheFocusLeaves()
    {
        var state = Tucked();
        state.Expand(10);
        Assert.Equal(EdgeTuckPhase.Unfolding, state.Phase);
        Assert.True(state.ComesToFront);
        state.Pointer(false, false, 11);
        Run(state, 30);
        Assert.Equal(EdgeTuckPhase.Out, state.Phase);
        Assert.True(state.IsExpanded);

        state.EndExpansion(30);
        Assert.False(state.IsExpanded);
        Assert.Equal(30.5, state.NextWake!.Value, 6);
    }

    [Fact]
    public void OnceThePointerWasOnItThePointerDecidesAgain()
    {
        var state = Tucked();
        state.Expand(10);
        Run(state, 11);
        state.Pointer(true, false, 12);
        Assert.True(state.IsExpanded);
        state.Pointer(false, false, 13);
        Assert.False(state.IsExpanded);
        Assert.Equal(13.5, state.NextWake!.Value, 6);
    }

    // Reduce Motion

    [Fact]
    public void WithReduceMotionItCrossfadesAndTheHandleGrowsAtOnce()
    {
        var state = Docked(reduceMotion: true);
        state.Advance(0.5);
        Assert.True(state.Crossfades);
        Assert.Equal(0.875, state.Progress(0.575), 6);
        Assert.Equal(0.65, state.NextWake!.Value, 6);
        Run(state, 1);
        Assert.Equal(EdgeTuckPhase.Tucked, state.Phase);

        state.Pointer(true, true, 10);
        Assert.False(state.IsGrowing(10));
        Assert.Equal(1, state.Growth(10));
        Assert.Equal(10.12, state.NextWake!.Value, 6);
    }
}
