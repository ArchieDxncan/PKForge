using PKForge.App.Services;
using PKForge.Chrome;
using PKForge.Domain;
using SkiaSharp;

namespace PKForge.App.Views;

/// <summary>
/// The evolution scene (<see cref="EvolutionScenePaint"/>) played over a page once an evolution
/// has been written: the silhouettes trade places, the stage flashes, the new Pokémon appears
/// in colour and the line says what happened. It lasts three seconds, five with its music
/// (<see cref="SceneMusic"/>), which stops with it. It plays on Full and Reduced; with
/// Animations Off the caller says it in words.
/// </summary>
internal static class EvolutionOverlay
{
    /// <summary>
    /// Plays the scene for <paramref name="choice"/> over <paramref name="host"/> (a page's root
    /// grid). Call only once the evolution has been written. Completes when the scene has ended
    /// (or at once when it does not play: Animations Off, or the sprites cannot be read).
    /// </summary>
    public static Task PlayAsync(Grid host, EvolutionChoice choice, ISpriteService sprites) => StageOverlay.PlayAsync(host, async () =>
    {
        var shiny = choice.Plan.Shiny;
        var before = await FrontAsync(sprites, SpriteLook.Of(choice.Plan.Species, choice.Plan.Form, shiny));
        var after = await FrontAsync(sprites, SpriteLook.Of(choice.Option.Species, choice.Option.Form, shiny));
        if (before is null || after is null || host.Handler is null) return null;
        StageOverlay.Stop();
        var from = await Task.Run(() => new EvolutionMon(before));
        var into = await Task.Run(() => new EvolutionMon(after));
        // The music starts last, so the scene's clock starts with it: the chime rings as the new Pokémon shows.
        var music = SceneMusic.Begin();
        music?.RevealAfter(TimeSpan.FromSeconds(EvolutionScenePaint.RevealAt / (double)EvolutionScenePaint.FramesPerSecond));
        return new StageOverlay.Scene(music is null ? EvolutionScenePaint.Length : EvolutionScenePaint.LengthWithSound,
            EvolutionScenePaint.ScaleFor,
            (c, width, height, tick, dot) => EvolutionScenePaint.Draw(c, width, height, from, into, choice.Line.Length, tick, dot),
            choice.Line, () => music?.End(),
            () =>
            {
                from.Dispose();
                into.Dispose();
            });
    });

    /// <summary>The Gen 5 front (PKHeX's art when Showdown has none), waiting a moment for a load; null when there is none.</summary>
    internal static async Task<SKBitmap?> FrontAsync(ISpriteService sprites, SpriteLook look)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (sprites.TryGetShowdownFront(look, () => loaded.TrySetResult(), out var front))
                return front ?? sprites.GetSprite(look);
            // The menu warmed both looks, so this is rare: wait for the load, never long.
            await Task.WhenAny(loaded.Task, Task.Delay(600));
        }
        return sprites.GetSprite(look);
    }
}
