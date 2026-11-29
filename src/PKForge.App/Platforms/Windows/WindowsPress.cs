using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// Tap and long press on a view from the native pointer stream, as Home's shelf has them on
/// Android: a press released where it started is a tap, one that rests for the long-press time
/// is a long press, a drag (the shelf scrolling) cancels it. A right click is a long press too:
/// on a desktop that is the press that opens a thing's options.
/// </summary>
internal static class WindowsPress
{
    private static readonly TimeSpan LongPress = TimeSpan.FromMilliseconds(500);
    private const double Slop = 8;

    public static void Attach(View view, Action onTap, Action onLongPress)
    {
        UIElement? attached = null;
        var token = 0;
        var pressing = false;
        global::Windows.Foundation.Point down = default;

        void Pressed(object sender, PointerRoutedEventArgs e)
        {
            var element = (UIElement)sender;
            var point = e.GetCurrentPoint(element);
            e.Handled = true;
            if (point.Properties.IsRightButtonPressed)
            {
                token++;
                pressing = false;
                onLongPress();
                return;
            }
            if (!point.Properties.IsLeftButtonPressed && e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) return;
            var pressed = ++token;
            pressing = true;
            down = point.Position;
            element.CapturePointer(e.Pointer);
            view.Dispatcher.DispatchDelayed(LongPress, () =>
            {
                if (pressed != token || !pressing) return;
                pressing = false;
                onLongPress();
            });
        }

        void Moved(object sender, PointerRoutedEventArgs e)
        {
            if (!pressing) return;
            var at = e.GetCurrentPoint((UIElement)sender).Position;
            if (Math.Abs(at.X - down.X) > Slop || Math.Abs(at.Y - down.Y) > Slop) pressing = false;
        }

        void Released(object sender, PointerRoutedEventArgs e)
        {
            // Read before letting the capture go: losing it counts as a cancel.
            var tap = pressing;
            pressing = false;
            token++;
            e.Handled = true;
            ((UIElement)sender).ReleasePointerCapture(e.Pointer);
            if (tap) onTap();
        }

        void Cancelled(object sender, PointerRoutedEventArgs e)
        {
            token++;
            pressing = false;
        }

        var pressedHandler = new PointerEventHandler(Pressed);
        var releasedHandler = new PointerEventHandler(Released);
        view.HandlerChanged += (_, _) =>
        {
            if (attached is not null)
            {
                attached.RemoveHandler(UIElement.PointerPressedEvent, pressedHandler);
                attached.PointerMoved -= Moved;
                attached.RemoveHandler(UIElement.PointerReleasedEvent, releasedHandler);
                attached.PointerCanceled -= Cancelled;
                attached.PointerCaptureLost -= Cancelled;
                attached = null;
            }
            if (view.Handler?.PlatformView is not UIElement element) return;
            // AddHandler with handledEventsToo: a control inside may already have handled the press.
            element.AddHandler(UIElement.PointerPressedEvent, pressedHandler, true);
            element.PointerMoved += Moved;
            element.AddHandler(UIElement.PointerReleasedEvent, releasedHandler, true);
            element.PointerCanceled += Cancelled;
            element.PointerCaptureLost += Cancelled;
            attached = element;
        };
    }
}
