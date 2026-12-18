using PKForge.App.Services;
using PKForge.Chrome;
using PKForge.Domain;
using PKForge.Engine;
using SkiaSharp;

namespace PKForge.App.Views;

/// <summary>
/// The trade scene (<see cref="TradeScenePaint"/>) over the trade screen once a trade completes: what was sent goes
/// into its ball and away down the link, and what came over arrives in its own ball and comes out. About six
/// seconds, skipped by any button or touch. With Animations Off it does not play.
/// </summary>
internal static class TradeOverlay
{
    /// <summary>One side of the trade: the Pokémon's Bank facts and its record (for its ball).</summary>
    public sealed record Side(BankEntry Entry, byte[] Data);

    /// <summary>Plays the scene over <paramref name="host"/>; completes when it ends, or at once when it does not play.</summary>
    public static Task PlayAsync(Grid host, Side sent, Side got, string line, ISpriteService sprites)
    {
        if (!MotionSetting.Any)
        {
            AppLog.Info("trade", "No trade scene: Animations is Off.");
            return Task.CompletedTask;
        }
        return StageOverlay.PlayAsync(host, () => MakeAsync(host, sent, got, line, sprites));
    }

    private static async Task<StageOverlay.Scene?> MakeAsync(Grid host, Side sent, Side got, string line, ISpriteService sprites)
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
        // Made off the UI thread: building them reads every pixel, and the screen froze while it did.
        var from = await Task.Run(() => new EvolutionMon(sentFront));
        var into = await Task.Run(() => new EvolutionMon(gotFront));
        SoundEffects.Play(SoundCue.Transfer);
        return new StageOverlay.Scene(TradeScenePaint.Length, EvolutionScenePaint.ScaleFor,
            (c, width, height, tick, dot) => TradeScenePaint.Draw(c, width, height, from, sentBall, into, gotBall, line.Length, tick, dot),
            line, null,
            () =>
            {
                from.Dispose();
                into.Dispose();
                sentBall?.Dispose();
                gotBall?.Dispose();
            });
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
