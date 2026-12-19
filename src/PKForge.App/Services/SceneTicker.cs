using SkiaSharp.Views.Maui.Controls;

namespace PKForge.App.Services;

/// <summary>
/// Repaints an animated canvas on a timer, a set number of times a second, while it runs.
/// An animation must not ask for its next frame from inside its paint: on Windows the canvas's repaint is queued on
/// the UI thread at Normal priority and paints at once, so a paint that queues the next one keeps that queue full,
/// and WinUI never gets to put a frame on screen, tick a timer or take a press until the animation ends.
/// </summary>
public sealed class SceneTicker
{
    private readonly SKCanvasView _view;
    private readonly IDispatcherTimer _timer;

    public SceneTicker(SKCanvasView view, IDispatcher dispatcher, int framesPerSecond)
    {
        _view = view;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1.0 / framesPerSecond);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => _view.InvalidateSurface();
    }

    /// <summary>Paints now and then on every tick (from the UI thread).</summary>
    public void Start()
    {
        _view.InvalidateSurface();
        _timer.Start();
    }

    /// <summary>No more frames (from the UI thread).</summary>
    public void Stop() => _timer.Stop();
}
