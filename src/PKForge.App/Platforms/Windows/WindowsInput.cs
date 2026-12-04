using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using PKForge.App.Services;
using Gamepad = global::Windows.Gaming.Input.Gamepad;
using GamepadButtons = global::Windows.Gaming.Input.GamepadButtons;
using VirtualKey = global::Windows.System.VirtualKey;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// The pad on a PC: the keyboard and any XInput controller (Xbox and compatible pads) drive the
/// same <see cref="GamepadRouter"/> as the handheld's buttons, with the same hold-to-repeat as
/// MainActivity on Android (directions, and L/R where a screen pages with them).
///
/// Keys follow melonDS's defaults, plus the keys a desktop expects:
/// A = X / Enter / Space, B = Z / Esc / Backspace, X = S, Y = A, L = Q / Page Up, R = W / Page Down,
/// Start = Tab, Select = Shift, directions = the arrow keys. While a text field has the keyboard,
/// only the arrows up and down, Esc and Tab reach the pad: the rest is typing.
/// </summary>
internal static class WindowsInput
{
    private const int HatHoldDelayMs = 320, HatRepeatMs = 80;
    // A whole box or page changes per step: a slower cadence keeps each one readable.
    private const int ShoulderHoldDelayMs = 380, ShoulderRepeatMs = 140;
    private const double StickDeadZone = 0.25, StickDirection = 0.6, TriggerPress = 0.5;

    private static readonly HashSet<UIElement> Attached = [];
    // PKForge's windows that have the focus: a pad drives PKForge only while one does, never
    // while the player is in the emulator beside it.
    private static readonly HashSet<Microsoft.UI.Xaml.Window> Focused = [];
    private static IDispatcherTimer? _poll;

    // One held button repeats at a time, whichever device holds it.
    private static PadButton? _repeatButton;
    private static long _repeatAt;

    private static PadButton? _heldPadDirection;
    private static bool _sticksMoving;
    private static readonly HashSet<PadButton> HeldPadButtons = [];

    private static GamepadRouter? Router => IPlatformApplication.Current?.Services.GetService<GamepadRouter>();

    /// <summary>Starts reading the keyboard of <paramref name="window"/> and, once, every controller.</summary>
    public static void Attach(Microsoft.UI.Xaml.Window window)
    {
        var closed = false;
        void Hook()
        {
            // A window closing (to install an update, say) can still be activated once more: its
            // content is gone then, and asking for it throws.
            if (closed) return;
            UIElement? content;
            try { content = window.Content as UIElement; }
            catch (System.Runtime.InteropServices.COMException) { closed = true; return; }
            if (content is not { } root || !Attached.Add(root)) return;
            // Preview: before a scroll view or a button takes an arrow key or Enter for itself.
            root.PreviewKeyDown += OnKeyDown;
            root.PreviewKeyUp += OnKeyUp;
        }
        Hook();
        window.Activated += (_, args) =>
        {
            Hook(); // MAUI sets the content after the window is created
            if (args.WindowActivationState == WindowActivationState.Deactivated) Focused.Remove(window);
            else Focused.Add(window);
            if (Focused.Count == 0) StopRepeat();
        };
        window.Closed += (_, _) =>
        {
            Focused.Remove(window);
            if (closed) return;
            closed = true;
            UIElement? content;
            try { content = window.Content as UIElement; }
            catch (System.Runtime.InteropServices.COMException) { return; }
            if (content is { } root && Attached.Remove(root))
            {
                root.PreviewKeyDown -= OnKeyDown;
                root.PreviewKeyUp -= OnKeyUp;
            }
        };
        StartPolling();
    }

    // ── Keyboard ──────────────────────────────────────────────────────────────

    private static void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Resolve(e.Key, TypingIn(sender)) is not { } button) return;
        var router = Router;
        if (e.KeyStatus.WasKeyDown)
        {
            // Windows' own key repeat would stack on PKForge's timer and double the speed.
            e.Handled = IsRepeatable(button);
            return;
        }
        var repeats = IsDirectional(button) || (IsRepeatable(button) && router?.TopPagesWithShoulders == true);
        if (router?.Dispatch(button) == true)
        {
            e.Handled = true;
            if (repeats) StartRepeat(button);
            return;
        }
        // Arrows never fall through to WinUI's focus navigation: the pad's cursor is PKForge's.
        if (IsDirectional(button)) e.Handled = true;
    }

    private static void OnKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (Resolve(e.Key, TypingIn(sender)) is not { } button) return;
        if (button == _repeatButton) StopRepeat();
        Router?.DispatchRelease(button);
    }

    /// <summary>A text field has the keyboard: letters, Enter, Space, Backspace and left/right are typing.</summary>
    private static bool TypingIn(object sender) =>
        sender is UIElement { XamlRoot: { } root }
        && FocusManager.GetFocusedElement(root) is Microsoft.UI.Xaml.Controls.TextBox
            or Microsoft.UI.Xaml.Controls.PasswordBox or Microsoft.UI.Xaml.Controls.AutoSuggestBox
            or Microsoft.UI.Xaml.Controls.RichEditBox;

    private static PadButton? Resolve(VirtualKey key, bool typing) => key switch
    {
        VirtualKey.Up => PadButton.Up,
        VirtualKey.Down => PadButton.Down,
        VirtualKey.Escape => PadButton.B,
        VirtualKey.Tab => PadButton.Start,
        _ when typing => null,
        VirtualKey.Left => PadButton.Left,
        VirtualKey.Right => PadButton.Right,
        VirtualKey.Enter or VirtualKey.Space or VirtualKey.X => PadButton.A,
        VirtualKey.Back or VirtualKey.Z => PadButton.B,
        VirtualKey.S => PadButton.X,
        VirtualKey.A => PadButton.Y,
        VirtualKey.Q or VirtualKey.PageUp => PadButton.L,
        VirtualKey.W or VirtualKey.PageDown => PadButton.R,
        VirtualKey.E => PadButton.ZL,
        VirtualKey.R => PadButton.ZR,
        VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift => PadButton.Select,
        VirtualKey.GamepadA => PadButton.A, // a pad's buttons can arrive as keys too
        VirtualKey.GamepadB => PadButton.B,
        _ => null,
    };

    // ── Controllers ───────────────────────────────────────────────────────────

    private static void StartPolling()
    {
        if (_poll is not null || Microsoft.Maui.Controls.Application.Current?.Dispatcher is not { } dispatcher) return;
        _poll = dispatcher.CreateTimer();
        _poll.Interval = TimeSpan.FromMilliseconds(16);
        _poll.Tick += (_, _) => Poll();
        _poll.Start();
    }

    private static void Poll()
    {
        var now = Environment.TickCount64;
        IReadOnlyList<Gamepad> pads;
        try { pads = Focused.Count > 0 ? Gamepad.Gamepads : []; }
        catch (System.Runtime.InteropServices.COMException) { pads = []; }

        var pressed = new HashSet<PadButton>();
        PadButton? direction = null;
        float lx = 0, ly = 0, rx = 0, ry = 0;
        foreach (var pad in pads)
        {
            var reading = pad.GetCurrentReading();
            var buttons = reading.Buttons;
            void Map(GamepadButtons flag, PadButton button) { if (buttons.HasFlag(flag)) pressed.Add(button); }
            Map(GamepadButtons.A, PadButton.A);
            Map(GamepadButtons.B, PadButton.B);
            Map(GamepadButtons.X, PadButton.X);
            Map(GamepadButtons.Y, PadButton.Y);
            Map(GamepadButtons.Menu, PadButton.Start);
            Map(GamepadButtons.View, PadButton.Select);
            Map(GamepadButtons.LeftShoulder, PadButton.L);
            Map(GamepadButtons.RightShoulder, PadButton.R);
            // A press on either stick: R3 is the cry button, L3 does the same where nothing else uses it.
            Map(GamepadButtons.LeftThumbstick, PadButton.L3);
            Map(GamepadButtons.RightThumbstick, PadButton.R3);
            // LT/RT (the ROG Ally's, any XInput pad's) are ZL/ZR; a screen without them pages with them.
            if (reading.LeftTrigger > TriggerPress) pressed.Add(PadButton.ZL);
            if (reading.RightTrigger > TriggerPress) pressed.Add(PadButton.ZR);
            direction ??= buttons.HasFlag(GamepadButtons.DPadUp) ? PadButton.Up
                : buttons.HasFlag(GamepadButtons.DPadDown) ? PadButton.Down
                : buttons.HasFlag(GamepadButtons.DPadLeft) ? PadButton.Left
                : buttons.HasFlag(GamepadButtons.DPadRight) ? PadButton.Right
                : null;
            // Android's axes point down for a push forward; XInput's point up.
            lx = Strongest(lx, Axis(reading.LeftThumbstickX));
            ly = Strongest(ly, -Axis(reading.LeftThumbstickY));
            rx = Strongest(rx, Axis(reading.RightThumbstickX));
            ry = Strongest(ry, -Axis(reading.RightThumbstickY));
        }

        var router = Router;
        // The sticks go to a screen that reads them (the Poképark's camera); elsewhere the left
        // stick moves the cursor like the d-pad.
        // Only while a pad is there, and once more at rest after a push, as Android's motion events come.
        var moving = lx != 0 || ly != 0 || rx != 0 || ry != 0;
        var stickRead = pads.Count > 0 && (moving || _sticksMoving) && router?.DispatchStick(lx, ly, rx, ry) == true;
        _sticksMoving = moving;
        if (direction is null && !stickRead && Math.Max(Math.Abs(lx), Math.Abs(ly)) >= StickDirection)
            direction = Math.Abs(ly) >= Math.Abs(lx) ? (ly < 0 ? PadButton.Up : PadButton.Down) : (lx < 0 ? PadButton.Left : PadButton.Right);

        if (direction != _heldPadDirection)
        {
            if (_heldPadDirection is { } released)
            {
                if (_repeatButton == released) StopRepeat();
                router?.DispatchRelease(released);
            }
            _heldPadDirection = direction;
            if (direction is { } button && router?.Dispatch(button) == true) StartRepeat(button);
        }

        foreach (var button in pressed.Except(HeldPadButtons).ToArray())
        {
            var repeats = IsRepeatable(button) && router?.TopPagesWithShoulders == true;
            if (router?.Dispatch(button) == true && repeats) StartRepeat(button);
        }
        foreach (var button in HeldPadButtons.Except(pressed).ToArray())
        {
            if (_repeatButton == button) StopRepeat();
            router?.DispatchRelease(button);
        }
        HeldPadButtons.Clear();
        HeldPadButtons.UnionWith(pressed);

        if (_repeatButton is { } held && now >= _repeatAt)
        {
            if (!IsDirectional(held) && router?.TopPagesWithShoulders != true) StopRepeat();
            else if (router?.Dispatch(held) != true) StopRepeat();
            else _repeatAt = now + (IsDirectional(held) ? HatRepeatMs : ShoulderRepeatMs);
        }
    }

    // A stick's axis past its dead zone (worn sticks drift), rescaled to start at 0.
    private static float Axis(double value)
    {
        var size = Math.Abs(value);
        return size <= StickDeadZone ? 0 : (float)(Math.Sign(value) * Math.Min(1, (size - StickDeadZone) / (1 - StickDeadZone)));
    }

    private static float Strongest(float a, float b) => Math.Abs(b) > Math.Abs(a) ? b : a;

    // ── Repeat ────────────────────────────────────────────────────────────────

    private static void StartRepeat(PadButton button)
    {
        _repeatButton = button;
        _repeatAt = Environment.TickCount64 + (IsDirectional(button) ? HatHoldDelayMs : ShoulderHoldDelayMs);
    }

    private static void StopRepeat() => _repeatButton = null;

    private static bool IsDirectional(PadButton button) =>
        button is PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right;

    private static bool IsRepeatable(PadButton button) =>
        IsDirectional(button) || button is PadButton.L or PadButton.R;
}
