using Microsoft.UI.Windowing;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// PKForge's windows on Windows: the main one opens full screen, as on the handheld (F11 goes to a
/// window and back, and PKForge remembers which); as a window it is a DS-like 16:10 that fits the
/// screen, never smaller than the painted screens can be laid out in. Every window reads the
/// keyboard and the pads (<see cref="WindowsInput"/>) and is scaled to the handheld's proportions
/// (<see cref="WindowsScaler"/>).
/// </summary>
internal static class WindowsShell
{
    private const int MinWidth = 960, MinHeight = 600;
    private static bool _mainPlaced;

    private const string FullScreenKey = "windows.fullscreen";

    public static void OnWindowCreated(Microsoft.UI.Xaml.Window window)
    {
        WindowsInput.Attach(window);
        WindowsScaler.Attach(window);
        if (_mainPlaced) return; // the second screen places its own window
        _mainPlaced = true;
        window.Title = "PKForge";
        var appWindow = window.AppWindow;
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = MinWidth;
            presenter.PreferredMinimumHeight = MinHeight;
        }
        var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        if (area is { WorkArea: var work } && work.Width > 0 && work.Height > 0)
        {
            // 80% of the screen at 16:10, centered.
            var width = Math.Max(MinWidth, (int)(work.Width * 0.8));
            var height = width * 10 / 16;
            if (height > work.Height * 0.9) { height = Math.Max(MinHeight, (int)(work.Height * 0.9)); width = height * 16 / 10; }
            appWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(
                work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height));
        }
        if (Preferences.Default.Get(FullScreenKey, true)) appWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        if (window.Content is Microsoft.UI.Xaml.UIElement root) HookFullScreen(appWindow, root);
        else window.Activated += (_, _) => { if (window.Content is Microsoft.UI.Xaml.UIElement later) HookFullScreen(appWindow, later); };
    }

    private static bool _fullScreenHooked;

    private static void HookFullScreen(AppWindow appWindow, Microsoft.UI.Xaml.UIElement root)
    {
        if (_fullScreenHooked) return;
        _fullScreenHooked = true;
        root.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != global::Windows.System.VirtualKey.F11 || e.KeyStatus.WasKeyDown) return;
            e.Handled = true;
            var full = appWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen;
            appWindow.SetPresenter(full ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
            Preferences.Default.Set(FullScreenKey, full);
        };
    }
}
