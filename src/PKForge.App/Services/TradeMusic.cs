namespace PKForge.App.Services;

/// <summary>
/// The trade's music: the player's own music fades out where it is as the trade scene starts, the evolution music
/// (<see cref="GameSound.Evolution"/>) plays timed so its chime rings as what came over shows in colour and its
/// fanfare plays under the line, and when the scene ends the player's music fades back in from its place.
/// </summary>
public sealed class TradeMusic
{
    private CancellationTokenSource? _timed;
    private bool _ended;

    private static MusicPlayer? Music =>
        IPlatformApplication.Current?.Services.GetService<Domain.IMusicPlayer>() as MusicPlayer;

    /// <summary>Sets the player's music aside, fading it out.</summary>
    public static TradeMusic Begin()
    {
        Music?.SetAside(true);
        return new TradeMusic();
    }

    /// <summary>Starts the evolution music <paramref name="chimeIn"/> before its chime is due (now, when that is sooner).</summary>
    public void ChimeAfter(TimeSpan chimeIn)
    {
        if (_ended) return;
        var timed = _timed = new CancellationTokenSource();
        var lead = TimeSpan.FromSeconds(Chrome.EvolutionScenePaint.RevealAt / (double)Chrome.EvolutionScenePaint.FramesPerSecond);
        var wait = chimeIn - lead;
        _ = Task.Run(async () =>
        {
            try
            {
                if (wait > TimeSpan.Zero) await Task.Delay(wait, timed.Token);
                if (!timed.IsCancellationRequested) await GameSound.Evolution.StartAsync();
            }
            catch (OperationCanceledException)
            {
                // The scene ended first.
            }
        });
    }

    /// <summary>Stops the evolution music and fades the player's music back in.</summary>
    public void End()
    {
        if (_ended) return;
        _ended = true;
        _timed?.Cancel();
        GameSound.Evolution.Stop();
        Music?.SetAside(false);
    }
}
