#if ANDROID
using Android.Views;
#endif

namespace PKForge.App.Services;

/// <summary>
/// A loop that runs once per display refresh, on the UI thread, from the display's own vsync
/// (Android's Choreographer). A dispatcher timer of 16 ms is not that: Android re-arms it only
/// after each tick has run, so it really fires every 17 to 20 ms, drifts against the screen,
/// and every few frames a frame goes by with nothing new drawn. Motion stepped from this loop
/// lands on every frame, and the step is told the real time since the last one. On Windows
/// the same frame comes from the compositor (CompositionTarget.Rendering).
/// </summary>
#if ANDROID
public sealed class VsyncLoop : Java.Lang.Object, Choreographer.IFrameCallback
#else
public sealed class VsyncLoop
#endif
{
    private readonly Func<float, bool> _step;
    private long _last;
    private bool _posted;

    /// <param name="step">Called each frame with the milliseconds since the last one (at most 50);
    /// returns whether the loop goes on.</param>
    public VsyncLoop(Func<float, bool> step) => _step = step;

    public bool IsRunning { get; private set; }

    /// <summary>Starts the loop (from the UI thread); nothing happens if it already runs.</summary>
    public void Start()
    {
        if (IsRunning) return;
        IsRunning = true;
        _last = NowNanos();
        Post();
    }

    /// <summary>Stops the loop (from the UI thread): no further step runs.</summary>
    public void Stop()
    {
        if (!IsRunning) return;
        IsRunning = false;
        _posted = false;
        Unpost();
    }

#if ANDROID
    private static long NowNanos() => Java.Lang.JavaSystem.NanoTime();

    private void Post()
    {
        // One callback per frame, even when a step stops and restarts the loop.
        if (_posted) return;
        _posted = true;
        Choreographer.Instance?.PostFrameCallback(this);
    }

    private void Unpost() => Choreographer.Instance?.RemoveFrameCallback(this);
#else
    private static long NowNanos() =>
        (long)(System.Diagnostics.Stopwatch.GetTimestamp() * (1_000_000_000.0 / System.Diagnostics.Stopwatch.Frequency));

#if WINDOWS
    private void Post()
    {
        if (_posted) return;
        _posted = true;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnRendering;
    }

    private void Unpost() => Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering;

    // The compositor's next frame; one handler at a time, removed before the step runs.
    private void OnRendering(object? sender, object args)
    {
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering;
        DoFrame(NowNanos());
    }
#else
    private void Post()
    {
        if (_posted) return;
        _posted = true;
        Application.Current?.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(16), () => DoFrame(NowNanos()));
    }

    private void Unpost() { }
#endif
#endif

    public void DoFrame(long frameTimeNanos)
    {
        _posted = false;
        if (!IsRunning) return;
        // The first frame's vsync can predate the start: count it as one frame at 60 Hz.
        var elapsed = (frameTimeNanos - _last) / 1_000_000f;
        elapsed = elapsed <= 0 ? 1000f / 60f : Math.Min(elapsed, 50f);
        _last = frameTimeNanos;
        bool more;
        try { more = _step(elapsed); }
        catch (Exception error)
        {
            // A frame callback that throws would take the app down with it.
            IsRunning = false;
            AppLog.Error("frame", "An animation step failed; it was stopped", error);
            return;
        }
        if (!IsRunning) return; // the step stopped it
        if (more) Post();
        else IsRunning = false;
    }
}
