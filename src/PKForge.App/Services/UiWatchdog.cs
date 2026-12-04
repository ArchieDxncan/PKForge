namespace PKForge.App.Services;

/// <summary>
/// Notices the UI thread standing still. A freeze leaves no crash report: Windows (or the player)
/// closes the app, and the log just shows the next start. The UI thread ticks a heartbeat; a
/// background check writes to the log when it has not ticked for a while, and again when it
/// comes back, so a shared log says that the app hung and for how long, and what it last did.
/// </summary>
public static class UiWatchdog
{
    private static readonly TimeSpan Beat = TimeSpan.FromMilliseconds(500);
    private const long StuckAfterMs = 4000;

    private static long _lastBeat;
    private static int _started;
    private static IDispatcherTimer? _heart;
    private static Timer? _check;

    /// <summary>Starts watching (once, from the UI thread).</summary>
    public static void Start(IDispatcher dispatcher)
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) return;
        Volatile.Write(ref _lastBeat, Environment.TickCount64);
        _heart = dispatcher.CreateTimer();
        _heart.Interval = Beat;
        _heart.Tick += (_, _) => Volatile.Write(ref _lastBeat, Environment.TickCount64);
        _heart.Start();
        var stuckSince = 0L;
        // Held in a field: a timer nothing references is collected and stops.
        _check ??= new Timer(_ =>
        {
            var now = Environment.TickCount64;
            var silent = now - Volatile.Read(ref _lastBeat);
            if (silent >= StuckAfterMs && stuckSince == 0)
            {
                stuckSince = now - silent;
                AppLog.Warn("hang", $"The UI thread has not answered for {silent / 1000.0:0.0} s.");
            }
            else if (silent < StuckAfterMs && stuckSince != 0)
            {
                AppLog.Warn("hang", $"The UI thread answered again after {(now - stuckSince) / 1000.0:0.0} s.");
                stuckSince = 0;
            }
        }, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }
}
