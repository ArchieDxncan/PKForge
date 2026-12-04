namespace PKForge.App.Services;

/// <summary>The pad's buttons. ZL/ZR are the triggers (LT/RT on an Xbox-style pad such as the
/// ROG Ally's, L2/R2 on Android handhelds); a screen that does not use them gets L/R instead.
/// L3/R3 are presses on the left/right stick; R3 is the cry button where every face button is
/// taken, and L3 does what R3 does on a screen that has no use of its own for it.</summary>
public enum PadButton { A, B, X, Y, Start, L, R, Up, Down, Left, Right, Select, ZL, ZR, R3, L3 }

/// <summary>A screen that owns the gamepad while visible. Return false to let the system handle the press.</summary>
public interface IPadHandler
{
    bool OnPadButton(PadButton button);
}

/// <summary>A screen that also needs to know when a button is let go (hold gestures).</summary>
public interface IPadReleaseHandler
{
    void OnPadReleased(PadButton button);
}

/// <summary>A screen that reads the analog sticks itself (the Poképark's camera). Values are -1 to 1,
/// past the dead zone, held until the next call; a screen that stops being on top gets zeros.</summary>
public interface IPadStickHandler
{
    void OnStick(float leftX, float leftY, float rightX, float rightY);
}

/// <summary>
/// A screen where L/R step through boxes or pages: holding a shoulder keeps stepping.
/// Screens where L/R open something stay one press, one action.
/// </summary>
public interface IPadPagingHandler : IPadHandler
{
    /// <summary>False while L/R would write something (moving a held save box), so a hold never repeats a write.</summary>
    bool ShouldersRepeat => true;
}

/// <summary>A screen that plays its own sound effects for the pad (the storage screen: pick up,
/// put down, the cursor modes). The router's own (move, confirm, back, page) are left out for it.</summary>
public interface IPadSoundOwner;

/// <summary>A screen that picks the sound of some presses itself (a message box: A moves the text on);
/// asked before the press is handled, null leaves the router's own.</summary>
public interface IPadSoundChooser
{
    Domain.SoundCue? SoundFor(PadButton button);
}

/// <summary>
/// Routes physical buttons to the top-most visible screen. Pages push themselves in
/// OnAppearing and remove themselves in OnDisappearing, so mapping is always per-screen
/// and never falls through to stale handlers.
/// </summary>
public sealed class GamepadRouter
{
    private readonly List<IPadHandler> _stack = [];

    public void Push(IPadHandler handler)
    {
        // A menu opening over a screen with a stick held: that screen lets go.
        if (_stack.Count > 0 && _stack[^1] != handler && _stack[^1] is IPadStickHandler covered) covered.OnStick(0, 0, 0, 0);
        _stack.Remove(handler);
        _stack.Add(handler);
    }

    public void Remove(IPadHandler handler)
    {
        if (handler is IPadStickHandler leaving) leaving.OnStick(0, 0, 0, 0);
        _stack.Remove(handler);
    }

    /// <summary>The sticks, to the top-most screen when it reads them; false lets Android turn them into d-pad steps.</summary>
    public bool DispatchStick(float leftX, float leftY, float rightX, float rightY)
    {
        if (_stack.Count == 0 || _stack[^1] is not IPadStickHandler handler) return false;
        handler.OnStick(leftX, leftY, rightX, rightY);
        return true;
    }

    public bool Dispatch(PadButton button)
    {
        if (_stack.Count == 0) return false;
        var top = _stack[^1];
        var chosen = (top as IPadSoundChooser)?.SoundFor(button);
        if (top.OnPadButton(button))
        {
            if (chosen is { } own) SoundEffects.Play(own);
            else Sound(top, button);
            return true;
        }
        // The triggers were the shoulders before ZL/ZR existed: a screen that does not use
        // them still pages with them. Either stick's press is the cry button.
        var shoulder = button switch { PadButton.ZL => PadButton.L, PadButton.ZR => PadButton.R, PadButton.L3 => PadButton.R3, _ => (PadButton?)null };
        if (shoulder is not { } paging || !top.OnPadButton(paging)) return false;
        Sound(top, paging);
        return true;
    }

    /// <summary>The sound of a press a screen took: the cursor moving, a choice, going back, a page.</summary>
    private static void Sound(IPadHandler handler, PadButton button)
    {
        if (handler is IPadSoundOwner) return;
        var cue = button switch
        {
            PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right => Domain.SoundCue.CursorMove,
            PadButton.A => Domain.SoundCue.Confirm,
            PadButton.B => Domain.SoundCue.Back,
            PadButton.L or PadButton.R => Domain.SoundCue.BoxChange,
            _ => (Domain.SoundCue?)null,
        };
        if (cue is { } play) SoundEffects.Play(play);
    }

    /// <summary>True when the top-most screen pages with L/R (see <see cref="IPadPagingHandler"/>).</summary>
    public bool TopPagesWithShoulders => _stack.Count > 0 && _stack[^1] is IPadPagingHandler { ShouldersRepeat: true };

    /// <summary>Tells the top-most screen a button was released, when it listens for that.</summary>
    public void DispatchRelease(PadButton button)
    {
        if (_stack.Count > 0 && _stack[^1] is IPadReleaseHandler handler)
            handler.OnPadReleased(button);
    }

    /// <summary>The top-most screen, for a screen that needs to know whether it is the one in front.</summary>
    public IPadHandler? Top => _stack.Count > 0 ? _stack[^1] : null;
}
