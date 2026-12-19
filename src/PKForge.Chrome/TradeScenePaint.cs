using SkiaSharp;

namespace PKForge.Chrome;

/// <summary>
/// The trade scene, played when a trade completes, timed with the Switch's own: on the evolution scene's stage
/// (<see cref="EvolutionScenePaint"/>) the Pokémon sent away stands a moment, flashes and shrinks into its ball, the
/// ball rocks and shoots up out of the band; along the link the ball travels away, the link runs, and the other ball
/// travels in; it falls onto the stage, bounces, rocks and opens just as the Switch shows what came over, and the
/// Pokémon grows out of the light into colour, hops and sparkles while the line says what came. It then stays there,
/// sparkling, for as long as it is drawn. Drawn in art pixels at 30 frames a second, stepped like a game's effect;
/// the colours are the theme's, the balls each Pokémon's own (a drawn ball when there is no art).
/// </summary>
public static class TradeScenePaint
{
    private const int StandAt = 3;
    private const int FlashAt = 30;
    private const int ShrinkAt = 50;
    private const int WobbleAt = 66;
    private const int RiseAt = 98;
    private const int LinkAt = 116;
    /// <summary>From the ball starting to fall to it opening: the fall, two bounces and three rocks.</summary>
    private const int FallToOpen = 40;
    private const int RestAfterFall = 18;
    private const int ColourAfterOpen = 12;
    private const int LettersPerFrame = 2;

    /// <summary>
    /// When things happen, in frames: the ball falls in at <see cref="FallAt"/> and opens at <see cref="OpenAt"/>; the
    /// link between <c>LinkAt</c> and the fall takes up whatever time is left. <see cref="Length"/> is where the scene
    /// has said its line and settled; past it, it holds, sparkling.
    /// </summary>
    public sealed record Timing(int FallAt, int OpenAt, int OutFrames, int InFrames)
    {
        public int RestAt => FallAt + RestAfterFall;
        public int ColourAt => OpenAt + ColourAfterOpen;
        public int Length => ColourAt + 75;
        public int LinkFrames => FallAt - LinkAt;
    }

    /// <summary>The scene's timing for a ball that opens <paramref name="openSeconds"/> after it starts (no sooner than
    /// the scene allows: about six seconds).</summary>
    public static Timing TimedFor(double openSeconds)
    {
        var open = Math.Max(LinkAt + 70 + FallToOpen, (int)Math.Round(openSeconds * EvolutionScenePaint.FramesPerSecond));
        var fall = open - FallToOpen;
        var link = fall - LinkAt;
        // A third of the link each way, at most four seconds a ball; the link runs on its own between.
        var travel = Math.Clamp(link * 3 / 10, 24, 120);
        return new Timing(fall, open, travel, travel);
    }

    private static readonly SKSamplingOptions Nearest = new(SKFilterMode.Nearest, SKMipmapMode.None);

    /// <summary>
    /// Draws frame <paramref name="tick"/> on an art canvas <paramref name="width"/> × <paramref name="height"/>.
    /// <paramref name="sentBall"/> and <paramref name="gotBall"/> are the two balls' art (null: drawn). Returns where
    /// the line goes once it shows, as <see cref="EvolutionScenePaint.Draw"/> does. Any tick past the end draws the
    /// held last scene: what came over, sparkling, under its whole line.
    /// </summary>
    public static EvolutionCaption? Draw(SKCanvas c, int width, int height, Timing timing, EvolutionMon sent, SKImage? sentBall,
        EvolutionMon got, SKImage? gotBall, int letters, int tick, SKPaint dot)
    {
        if (tick < 0) return null;
        var p = EvolutionScenePaint.Palette.Current();
        var (band, plate) = EvolutionScenePaint.Layout(width, height);
        var fx = width / 2;
        var feet = band.Top + 114;
        var foot = feet + 2;
        var rest = foot - 7;
        var openAt = timing.OpenAt;
        // The band flashes as the ball opens.
        SKColor? fill = (tick - openAt) switch
        {
            0 => p.Cyan,
            1 => p.Blue,
            _ => null,
        };
        EvolutionScenePaint.Band(c, width, height, band, p, tick, fill, dot);
        if (tick < StandAt) return null;
        EvolutionScenePaint.Base(c, fx, feet, 46, 9, p, dot, tick - openAt is >= 0 and <= 2 ? p.Pale : null);

        if (tick < ShrinkAt)
        {
            // Standing a moment, then blinking white as the ball calls it back.
            var white = tick >= FlashAt && (tick - FlashAt) / 3 % 2 == 0;
            Mon(c, white ? sent.Flash : sent.Colour, fx, foot - sent.Height / 2f, sent, 1f);
            return null;
        }
        if (tick < WobbleAt)
        {
            // It shrinks into the ball, as light, drawn in toward it.
            var t = (tick - ShrinkAt) / (float)(WobbleAt - ShrinkAt);
            var cy = Lerp(foot - sent.Height / 2f, rest, t);
            Mon(c, sent.Flash, fx, cy, sent, MathF.Max(0.08f, 1f - t));
            Ball(c, sentBall, fx, rest, p, dot);
            Pull(c, fx, rest, (tick - ShrinkAt) * 8 / (WobbleAt - ShrinkAt), p, dot);
            return null;
        }
        if (tick < RiseAt)
        {
            Ball(c, sentBall, fx + Wobble(tick - WobbleAt), rest, p, dot);
            return null;
        }
        if (tick < LinkAt)
        {
            // Away up out of the band, faster and faster, light trailing.
            var t = (tick - RiseAt) * 12f / (LinkAt - RiseAt);
            var y = rest - t * t * 1.1f;
            for (var i = 1; i <= 4; i++)
            {
                dot.Color = i < 2 ? SKColors.White : i < 4 ? p.Pale : p.Cyan;
                c.DrawRect(fx - 1, MathF.Round(y + 8 + i * (3 + t / 2)), 2, 2, dot);
            }
            if (y > band.Top - 12) Ball(c, sentBall, fx, y, p, dot);
            return null;
        }
        if (tick < timing.FallAt)
        {
            Link(c, width, band, tick - LinkAt, timing, sentBall, gotBall, p, dot);
            return null;
        }
        if (tick < openAt)
        {
            Ball(c, gotBall, fx + (tick >= timing.RestAt ? Wobble(tick - timing.RestAt) : 0), Fall(tick - timing.FallAt, band.Top - 12, rest), p, dot);
            return null;
        }

        var r = tick - openAt;
        if (r < 3) Burst(c, fx, rest, r, 10, p, dot);
        if (tick < timing.ColourAt)
        {
            // Out of the light: growing white, then its shape, then in colour.
            var t = Math.Min(1f, (r + 1) / 8f);
            var size = 0.15f + 0.85f * t;
            var image = r < 8 ? got.Flash : r % 2 == 0 ? got.Silhouette : got.Flash;
            Mon(c, image, fx, Lerp(rest, foot - got.Height / 2f, t), got, size);
            if (r < 6) Burst(c, fx, rest, r + 3, 14, p, dot);
            return null;
        }
        var s = tick - timing.ColourAt;
        var hop = s switch { 1 => 2, 2 => 4, 3 => 4, 4 => 2, _ => 0 };
        Mon(c, got.Colour, fx, foot - got.Height / 2f - hop, got, 1f);
        // Sparkles over it: the first five one after another, then on and on, staggered, while it is held.
        for (var i = 0; i < 5; i++)
        {
            var since = s - 2 - i * 7;
            if (since < 0) continue;
            var round = since / 35;
            var age = since % 35;
            var seed = i * 7 + 5 + round * 31;
            var x = fx - got.Width / 2 + (int)(EvolutionScenePaint.Hash(seed) % (uint)Math.Max(1, got.Width));
            var y = foot - got.Height + (int)(EvolutionScenePaint.Hash(seed * 3 + 1) % (uint)Math.Max(1, got.Height));
            EvolutionScenePaint.Sparkle(c, x, y, age, p, dot);
        }
        EvolutionScenePaint.Plate(c, plate, p, dot);
        return new EvolutionCaption(plate, Math.Clamp((s - 2) * LettersPerFrame, 0, letters));
    }

    /// <summary>
    /// The link, <paramref name="t"/> frames in: a lane opens across the band with its light running; the ball sent away
    /// travels along it and out of the far end, the lane runs on its own with lights passing, and the other ball travels
    /// in from that end to the middle, where it goes up in a burst to fall onto the stage.
    /// </summary>
    private static void Link(SKCanvas c, int width, SKRectI band, int t, Timing timing, SKImage? sentBall, SKImage? gotBall,
        EvolutionScenePaint.Palette p, SKPaint dot)
    {
        var y = band.MidY;
        var mid = width / 2f;
        var closing = timing.LinkFrames - t;
        Stream(c, width, band, t, Math.Min(t, closing), p, dot);
        // The lane opens from the middle out over a few frames, and closes the same way.
        var half = Math.Min(width / 2, Math.Min(t + 1, Math.Max(0, closing)) * width / 8);
        dot.Color = p.Void;
        c.DrawRect(width / 2 - half, y - 4, half * 2, 9, dot);
        dot.Color = p.Grid;
        c.DrawRect(width / 2 - half, y - 3, half * 2, 7, dot);
        dot.Color = p.Blue;
        c.DrawRect(width / 2 - half, y - 3, half * 2, 1, dot);
        c.DrawRect(width / 2 - half, y + 3, half * 2, 1, dot);
        // Dashes running both ways along it.
        for (var x = -16; x < width + 16; x += 16)
        {
            var right = x + t * 4 % 16;
            var left = x - t * 4 % 16 + 8;
            dot.Color = p.Cyan;
            if (Math.Abs(right - width / 2) < half) c.DrawRect(right, y - 2, 4, 1, dot);
            if (Math.Abs(left - width / 2) < half) c.DrawRect(left, y + 2, 4, 1, dot);
        }
        if (t < 4) return;

        var outEnd = 4 + timing.OutFrames;
        var inStart = timing.LinkFrames - 8 - timing.InFrames;
        if (t < outEnd)
        {
            // Away: from the middle, easing in, out of the right-hand end.
            var along = (t - 4) / (float)timing.OutFrames;
            var x = mid + (mid + 16) * along * along;
            Glow(c, x, y, -1, p, dot);
            Ball(c, sentBall, x, y, p, dot);
            return;
        }
        if (t < inStart)
        {
            // Between: lights pass along the lane, both ways, as the trade goes over.
            for (var i = 0; i < 3; i++)
            {
                var phase = (t * 3 + i * 47) % (width + 64) - 32;
                Glow(c, i % 2 == 0 ? phase : width - phase, y, i % 2 == 0 ? -1 : 1, p, dot);
            }
            return;
        }
        if (t < timing.LinkFrames - 8)
        {
            // In: from the right-hand end to the middle, slowing to a stop.
            var along = (t - inStart) / (float)timing.InFrames;
            var x = mid + (mid + 16) * (1 - along) * (1 - along);
            Glow(c, x, y, 1, p, dot);
            Ball(c, gotBall, x, y, p, dot);
            return;
        }
        // At the middle it goes up in a burst, to fall onto the stage.
        Burst(c, (int)mid, y, t - (timing.LinkFrames - 8), 12, p, dot);
    }

    /// <summary>
    /// Light streaming past through the band while the link runs, faster nearer the lane, as the trade goes over: it
    /// thickens over the first second (<paramref name="fade"/> frames into it or out of it) and thins away at the end.
    /// </summary>
    private static void Stream(SKCanvas c, int width, SKRectI band, int t, int fade, EvolutionScenePaint.Palette p, SKPaint dot)
    {
        var shown = Math.Clamp(fade * 40 / 30, 0, 40);
        for (var i = 0; i < shown; i++)
        {
            var row = (int)(EvolutionScenePaint.Hash(i * 13 + 7) % (uint)Math.Max(1, band.Height - 10));
            var yy = band.Top + 5 + row;
            // Rows near the lane go fastest; each streak's length goes with its speed.
            var near = 1f - Math.Abs(yy - band.MidY) / (float)Math.Max(1, band.Height / 2);
            var speed = 2 + (int)(near * 6) + (int)(EvolutionScenePaint.Hash(i * 5 + 1) % 2);
            var start = (int)(EvolutionScenePaint.Hash(i * 29 + 3) % (uint)(width + 40));
            var x = (start + t * speed) % (width + 40) - 20;
            var length = 2 + speed;
            dot.Color = speed >= 7 ? p.Pale : speed >= 4 ? p.Cyan : p.Blue;
            c.DrawRect(x, yy, length, 1, dot);
            if (speed >= 7)
            {
                dot.Color = SKColors.White;
                c.DrawRect(x + length - 1, yy, 1, 1, dot);
            }
        }
    }

    /// <summary>A ball's light: a short streak trailing behind it (<paramref name="behind"/> −1: to its left).</summary>
    private static void Glow(SKCanvas c, float x, int y, int behind, EvolutionScenePaint.Palette p, SKPaint dot)
    {
        for (var i = 0; i < 6; i++)
        {
            dot.Color = i < 2 ? SKColors.White : i < 4 ? p.Pale : p.Cyan;
            var size = i < 3 ? 3 : 2;
            c.DrawRect(MathF.Round(x + behind * (8 + i * 4)), y - size / 2, size, size, dot);
        }
    }

    /// <summary>Points of light drawn in toward the ball as the Pokémon goes into it.</summary>
    private static void Pull(SKCanvas c, int x, float y, int age, EvolutionScenePaint.Palette p, SKPaint dot)
    {
        for (var i = 0; i < 10; i++)
        {
            var angle = (i * 36 + 10) * (MathF.PI / 180f);
            var distance = 34f - age * 4f - i % 3 * 2;
            if (distance < 4) continue;
            dot.Color = distance < 14 ? SKColors.White : p.Pale;
            c.DrawRect(MathF.Round(x + MathF.Cos(angle) * distance), MathF.Round(y + MathF.Sin(angle) * distance * 0.7f), 2, 2, dot);
        }
    }

    /// <summary>A ring of light thrown out from a point, <paramref name="age"/> frames old.</summary>
    private static void Burst(SKCanvas c, int x, float y, int age, int points, EvolutionScenePaint.Palette p, SKPaint dot)
    {
        if (age is < 0 or > 10) return;
        for (var i = 0; i < points; i++)
        {
            var angle = (i * 360f / points + 15) * (MathF.PI / 180f);
            var distance = 6f + age * 5f;
            dot.Color = age < 3 ? SKColors.White : age < 6 ? p.Pale : p.Cyan;
            var size = age < 5 ? 2 : 1;
            c.DrawRect(MathF.Round(x + MathF.Cos(angle) * distance), MathF.Round(y + MathF.Sin(angle) * distance * 0.7f), size, size, dot);
        }
    }

    /// <summary>The ball falling in from above the band to rest, with two bounces.</summary>
    private static float Fall(int t, float from, float rest)
    {
        if (t < 10) return Lerp(from, rest, t * t / 100f);
        return t switch
        {
            10 => rest - 4, 11 => rest - 6, 12 => rest - 6, 13 => rest - 4,
            15 => rest - 2, 16 => rest - 2,
            _ => rest,
        };
    }

    /// <summary>Three rocks to and fro, a frame or two each, then still.</summary>
    private static int Wobble(int t) => t switch { >= 2 and <= 5 => -1, >= 10 and <= 13 => 1, >= 18 and <= 20 => -1, _ => 0 };

    private static void Mon(SKCanvas c, SKImage image, float x, float cy, EvolutionMon mon, float scale)
    {
        var w = Math.Max(1, (int)MathF.Round(mon.Width * scale));
        var h = Math.Max(1, (int)MathF.Round(mon.Height * scale));
        c.DrawImage(image, SKRect.Create(0, 0, mon.Width, mon.Height), SKRect.Create(MathF.Round(x - w / 2f), MathF.Round(cy - h / 2f), w, h), Nearest, null);
    }

    /// <summary>A ball centred on (x, y): its own art, else a plain one in pixels.</summary>
    private static void Ball(SKCanvas c, SKImage? art, float x, float y, EvolutionScenePaint.Palette p, SKPaint dot)
    {
        var left = MathF.Round(x);
        var top = MathF.Round(y);
        if (art is not null)
        {
            c.DrawImage(art, SKRect.Create(left - art.Width / 2, top - art.Height / 2, art.Width, art.Height), Nearest, null);
            return;
        }
        // Rows of a 12-pixel ball: dark rim, red top, white bottom, the band and button across the middle.
        int[] half = [2, 4, 5, 5, 6, 6, 6, 6, 5, 5, 4, 2];
        for (var row = 0; row < half.Length; row++)
        {
            var yy = top - 6 + row;
            dot.Color = p.Void;
            c.DrawRect(left - half[row], yy, half[row] * 2, 1, dot);
            if (row is 0 or 11) continue;
            dot.Color = row is 5 or 6 ? p.Void : row < 5 ? new SKColor(0xE0, 0x48, 0x40) : SKColors.White;
            c.DrawRect(left - half[row] + 1, yy, half[row] * 2 - 2, 1, dot);
        }
        dot.Color = SKColors.White;
        c.DrawRect(left - 1, top - 1, 2, 2, dot);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);
}
