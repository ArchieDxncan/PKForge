using PKForge.App.Services;
using PKForge.App.Theme;
using PKForge.Chrome;
using PKForge.Domain;
using PKForge.Engine;
using SkiaSharp;
using SkiaSharp.Views.Maui;

namespace PKForge.App.Views;

/// <summary>
/// The trade scene (<see cref="TradeScenePaint"/>) over the trade screen once a trade completes: what was sent goes
/// into its ball and away down the link, and what came over arrives in its own ball and comes out as the Switch shows
/// it. It then stays on what came over, sparkling, until a button is pressed or the trade session ends; a press
/// before then goes straight there. The two Pokémon cry and the scene's sounds play as it goes (<see cref="TradeSound"/>),
/// over the evolution music, which gives way to a chime and fanfare as what came over appears (<see cref="SceneMusic"/>). With Animations Off it does not play.
/// </summary>
internal static class TradeOverlay
{
    /// <summary>One side of the trade: the Pokémon's Bank facts and its record (for its ball).</summary>
    public sealed record Side(BankEntry Entry, byte[] Data);

    /// <summary>Plays the scene over <paramref name="host"/>, its ball opening at <paramref name="opensAtUtc"/> (when the
    /// Switch shows what came over) and staying on what came over until a press or <paramref name="holdUntil"/> (null: it ends on its own); completes
    /// when it ends, or at once when it does not play.</summary>
    public static async Task PlayAsync(Grid host, Side sent, Side got, string line, ISpriteService sprites, DateTime opensAtUtc, Task? holdUntil)
    {
        if (!MotionSetting.Any)
        {
            AppLog.Info("trade", "No trade scene: Animations is Off.");
            return;
        }
        var music = SceneMusic.Begin();
        try { await StageOverlay.PlayAsync(host, () => MakeAsync(host, sent, got, line, sprites, opensAtUtc, holdUntil, music)); }
        finally { music?.End(); }
    }

    private static async Task<StageOverlay.Scene?> MakeAsync(Grid host, Side sent, Side got, string line, ISpriteService sprites,
        DateTime opensAtUtc, Task? holdUntil, SceneMusic? music)
    {
        var sentFront = await FrontAsync(sprites, sent.Entry.Info.Look);
        var gotFront = await FrontAsync(sprites, got.Entry.Info.Look);
        if (sentFront is null || gotFront is null || host.Handler is null)
        {
            AppLog.Warn("trade", $"No trade scene: {(host.Handler is null ? "the page has gone" : $"no sprite for {(sentFront is null ? sent : got).Entry.Info.Nickname}")}.");
            return null;
        }
        var sentBall = await BallAsync(sprites, sent);
        var gotBall = await BallAsync(sprites, got);
        await TradeSound.WarmAsync();
        // Made off the UI thread: building them reads every pixel, and the screen froze while it did.
        var from = await Task.Run(() => new EvolutionMon(sentFront));
        var into = await Task.Run(() => new EvolutionMon(gotFront));
        // Timed from now, when it starts: its ball opens as the Switch shows what came over.
        var timing = TradeScenePaint.TimedFor((opensAtUtc - DateTime.UtcNow).TotalSeconds);
        // Its sounds, each once as the scene reaches it (one well behind, after a stall, is left out).
        var cues = TradeScenePaint.Cues(timing).OrderBy(cue => cue.Tick).ToArray();
        // The music gives way to the chime as what came over shows in colour; the scene starts now.
        music?.RevealAfter(TimeSpan.FromSeconds(timing.ColourAt / (double)EvolutionScenePaint.FramesPerSecond));
        var next = 0;
        return new StageOverlay.Scene(timing.Length, EvolutionScenePaint.ScaleFor,
            (c, width, height, tick, dot) =>
            {
                for (; next < cues.Length && cues[next].Tick <= tick; next++)
                    if (tick - cues[next].Tick < 6) TradeSound.Play(cues[next].Cue, sent.Entry.Info, got.Entry.Info);
                return TradeScenePaint.Draw(c, width, height, timing, from, sentBall, into, gotBall, line.Length, tick, dot);
            },
            line, null,
            () =>
            {
                from.Dispose();
                into.Dispose();
                sentBall?.Dispose();
                gotBall?.Dispose();
            }) { HoldUntil = holdUntil, Backdrop = UiTokens.ScrimSolid.ToSKColor() };
    }

    /// <summary>The summary screen's sprite, as the evolution scene takes it; when neither it nor the box sprite is
    /// loaded yet, the box sprite is loaded and waited for (a Pokémon that just came over has never been drawn).</summary>
    private static async Task<SKBitmap?> FrontAsync(ISpriteService sprites, SpriteLook look)
    {
        if (await EvolutionOverlay.FrontAsync(sprites, look) is { } front) return front;
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sprites.Warm(look, () => loaded.TrySetResult());
        await Task.WhenAny(loaded.Task, Task.Delay(3000));
        return sprites.GetSprite(look);
    }

    /// <summary>The ball the Pokémon is in, as art; null (a drawn ball) when unknown or not loaded in time.</summary>
    private static async Task<SKImage?> BallAsync(ISpriteService sprites, Side side)
    {
        int ball;
        try { ball = EntityBytes.StoredFacts(side.Entry, side.Data)?.Ball ?? 0; }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException) { return null; }
        if (ball <= 0) return null;
        if (sprites.GetBall(ball) is null)
        {
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            sprites.WarmBall(ball, () => loaded.TrySetResult());
            await Task.WhenAny(loaded.Task, Task.Delay(600));
        }
        return sprites.GetBall(ball) is { } bitmap ? SKImage.FromBitmap(bitmap) : null;
    }
}
