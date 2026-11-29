using Microsoft.UI.Windowing;
using PKForge.Domain;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// The second screen on a PC: the lower screen's page in its own borderless window, full screen
/// on a monitor PKForge's main window is not on, the way a dual-screen handheld shows it on its
/// second panel. With one monitor there is no second screen and its content stays in the main
/// window. The window never keeps the keyboard: focus goes back to the main window, where the
/// pad and the keys are read. Closing the main window closes it too.
/// </summary>
public sealed class WindowsSecondaryDisplayHost(IServiceProvider services) : ISecondaryDisplayHost
{
    private Window? _window;
    private ContentPage? _page;
    private Window? _watchedMain;

    public bool IsAvailable => Services.SecondScreenMode.Allowed && OtherDisplay() is not null;

    /// <summary>Monitors stand side by side or anywhere: "the main screen", never "the top one".</summary>
    public ScreenArrangement Arrangement => ScreenArrangement.Unknown;

    public ValueTask ShowAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_window is not null)
        {
            if (_page is Views.PokeparkJournalPage journal) _ = journal.RefreshAsync(cancellationToken);
            return ValueTask.CompletedTask;
        }
        if (!Services.SecondScreenMode.Allowed || Application.Current is not { } app) return ValueTask.CompletedTask;
        if (OtherDisplay() is not { } display) throw new InvalidOperationException("No second monitor is connected.");

        var page = services.GetRequiredService<Views.SecondScreenBoxPage>();
        var window = new Window(page) { Title = "PKForge · second screen" };
        window.Created += (_, _) => Place(window, display);
        window.Destroying += (_, _) =>
        {
            // Closed by the player (Alt+F4) or with the main window: forget it, so Show builds a new one.
            if (_window != window) return;
            _window = null;
            Cleanup(page);
            _page = null;
        };
        try
        {
            app.OpenWindow(window);
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Cleanup(page);
            Services.SecondScreenMode.DisableForSession("the second monitor refused the second screen", error);
            return ValueTask.CompletedTask;
        }
        _window = window;
        _page = page;
        WatchMainWindow(app);
        Services.AppLog.Info("second", $"Second screen on monitor {display.DisplayId.Value} ({display.OuterBounds.Width}x{display.OuterBounds.Height})");
        return ValueTask.CompletedTask;
    }

    public ValueTask ShowPokeparkJournalAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_page is Views.SecondScreenBoxPage box) _ = box.RefreshPokeparkJournalAsync(cancellationToken);
        else if (_page is Views.PokeparkJournalPage journal) _ = journal.RefreshAsync(cancellationToken);
        return ValueTask.CompletedTask;
    }

    public ValueTask RefreshPokeparkJournalAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _page is Views.PokeparkJournalPage journal ? journal.RefreshAsync(cancellationToken) : ValueTask.CompletedTask;
    }

    public ValueTask DismissAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var window = _window;
        var page = _page;
        _window = null;
        _page = null;
        if (window is not null) Application.Current?.CloseWindow(window);
        if (page is not null) Cleanup(page);
        return ValueTask.CompletedTask;
    }

    private static void Cleanup(ContentPage page)
    {
        if (page is Views.SecondScreenBoxPage box) box.Cleanup();
        else if (page is Views.PokeparkJournalPage journal) journal.Cleanup();
    }

    /// <summary>Borderless and full screen on its monitor, and the keyboard handed back to the main window.</summary>
    private static void Place(Window window, DisplayArea display)
    {
        if (window.Handler?.PlatformView is not Microsoft.UI.Xaml.Window native) return;
        var appWindow = native.AppWindow;
        appWindow.MoveAndResize(display.OuterBounds);
        appWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        appWindow.IsShownInSwitchers = false;
        WindowsWindows.Main?.Activate();
    }

    private void WatchMainWindow(Application app)
    {
        var main = app.Windows.FirstOrDefault(w => w != _window);
        if (main is null || main == _watchedMain) return;
        _watchedMain = main;
        main.Destroying += (_, _) => _ = DismissAsync();
    }

    /// <summary>A monitor other than the one PKForge's main window is on, or null with only one.</summary>
    private static DisplayArea? OtherDisplay()
    {
        if (WindowsWindows.Main is not { } main) return null;
        IReadOnlyList<DisplayArea> all;
        try { all = DisplayArea.FindAll(); }
        catch (System.Runtime.InteropServices.COMException) { return null; }
        if (all.Count < 2) return null;
        var own = DisplayArea.GetFromWindowId(main.AppWindow.Id, DisplayAreaFallback.Nearest);
        return all.FirstOrDefault(d => own is null || d.DisplayId.Value != own.DisplayId.Value);
    }
}
