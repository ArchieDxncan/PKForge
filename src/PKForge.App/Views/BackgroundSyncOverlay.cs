using PKForge.Infrastructure;

namespace PKForge.App.Views;

/// <summary>
/// A background sync's progress, over whatever screen is in front, shown only once something comes in
/// from the other side (a sync that only looks, or only sends, never shows). Cancel hides it; the sync
/// itself carries on to the end.
/// </summary>
internal sealed class BackgroundSyncOverlay(string title, string? subtitle) : IProgress<MirrorProgress>
{
    private readonly Lock _gate = new();
    private LoadingOverlay? _overlay;
    private bool _opening, _done;

    public void Report(MirrorProgress value)
    {
        lock (_gate)
        {
            if (_done) return;
            if (_overlay is { } shown)
            {
                shown.Report(value.Text, value.Fraction);
                return;
            }
            if (!value.Incoming || _opening) return;
            _opening = true;
        }
        MainThread.BeginInvokeOnMainThread(() =>
        {
            lock (_gate)
                if (_done) return;
            if (DriveNotices.Host() is not { } host) return;
            var overlay = LoadingOverlay.Show(host, title, subtitle);
            overlay.Report(value.Text, value.Fraction);
            bool over;
            lock (_gate)
            {
                over = _done; // the sync ended while it opened
                if (!over) _overlay = overlay;
            }
            if (over) overlay.Close();
            else overlay.Cancellation.Token.Register(Close);
        });
    }

    /// <summary>The sync is over (or the player hid it): the overlay goes, and stays gone.</summary>
    public void Close()
    {
        LoadingOverlay? shown;
        lock (_gate)
        {
            _done = true;
            shown = _overlay;
            _overlay = null;
        }
        shown?.Close();
    }
}
