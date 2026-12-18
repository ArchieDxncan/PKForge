using SkiaSharp;

namespace PKForge.Chrome;

/// <summary>
/// The trade scene, played when a trade completes: on the evolution scene's stage (<see cref="EvolutionScenePaint"/>)
/// the Pokémon sent away flashes and shrinks into its ball, the ball wobbles and shoots up out of the band, two
/// lights race along the link from either end and cross in a burst, the other ball falls in, bounces, wobbles and
/// opens, and the Pokémon that came over grows out of the light into colour, hops and sparkles while the line says
/// what came. Drawn in art pixels at 30 frames a second, stepped like a game's effect; the colours are the theme's,
/// the balls each Pokémon's own (a drawn ball when there is no art).
/// </summary>
public static class TradeScenePaint
{
    /// <summary>The whole scene: about six seconds, the last two on what came over and its line.</summary>
    public const int Length = 186;

    private const int StandAt = 3;
    private const int FlashAt = 14;
    private const int ShrinkAt = 22;
    private const int WobbleAt = 30;
    private const int RiseAt = 38;
    private const int LinkAt = 50;
    private const int CrossAt = 68;
    private const int FallAt = 86;
    private const int RestAt = 103;
    private const int OpenAt = 112;
    private const int ColourAt = 124;
    private const int LettersPerFrame = 3;

    private static readonly SKSamplingOptions Nearest = new(SKFilterMode.Nearest, SKMipmapMode.None);

    /// <summary>
    /// Draws frame <paramref name="tick"/> on an art canvas <paramref name="width"/> × <paramref name="height"/>.
    /// <paramref name="sentBall"/> and <paramref name="gotBall"/> are the two balls' art (null: drawn). Returns where
    /// the line goes once it shows, as <see cref="EvolutionScenePaint.Draw"/> does.
    /// </summary>
    public static EvolutionCaption? Draw(SKCanvas c, int width, int height, EvolutionMon sent, SKImage? sentBall,
        EvolutionMon got, SKImage? gotBall, int letters, int tick, SKPaint dot)
    {
        if (tick < 0) return null;
        var p = EvolutionScenePaint.Palette.Current();
        var (band, plate) = EvolutionScenePaint.Layout(width, height);
        var fx = width / 2;
        var feet = band.Top + 114;
        var foot = feet + 2;
        var rest = foot - 7;
        // The band flashes as the lights cross and as the ball opens.
        SKColor? fill = (tick - CrossAt, tick - OpenAt) switch
        {
            (0, _) => p.Blue,
            (_, 0) => p.Cyan,
            (_, 1) => p.Blue,
            _ => null,
        };
        EvolutionScenePaint.Band(c, width, height, band, p, tick, fill, dot);
        if (tick < StandAt) return null;
        EvolutionScenePaint.Base(c, fx, feet, 46, 9, p, dot, tick - OpenAt is >= 0 and <= 2 ? p.Pale : null);

        if (tick < ShrinkAt)
        {
            // Standing, then blinking white as the ball calls it back.
            var white = tick >= FlashAt && (tick - FlashAt) / 2 % 2 == 0;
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
            Pull(c, fx, rest, tick - ShrinkAt, p, dot);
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
            var t = tick - RiseAt;
            var y = rest - t * t * 1.1f;
            for (var i = 1; i <= 4; i++)
            {
                dot.Color = i < 2 ? SKColors.White : i < 4 ? p.Pale : p.Cyan;
                c.DrawRect(fx - 1, MathF.Round(y + 8 + i * (3 + t / 2)), 2, 2, dot);
            }
            if (y > band.Top - 12) Ball(c, sentBall, fx, y, p, dot);
            return null;
        }
        if (tick < FallAt)
        {
            Link(c, width, band, tick, sentBall, gotBall, p, dot);
            return null;
        }
        if (tick < OpenAt)
        {
            Ball(c, gotBall, fx + (tick >= RestAt ? Wobble(tick - RestAt) : 0), Fall(tick - FallAt, band.Top - 12, rest), p, dot);
            return null;
        }

        var r = tick - OpenAt;
        if (r < 3) Burst(c, fx, rest, r, 10, p, dot);
        if (tick < ColourAt)
        {
            // Out of the light: growing white, then its shape, then in colour.
            var t = Math.Min(1f, (r + 1) / 8f);
            var size = 0.15f + 0.85f * t;
            var image = r < 8 ? got.Flash : r % 2 == 0 ? got.Silhouette : got.Flash;
            Mon(c, image, fx, Lerp(rest, foot - got.Height / 2f, t), got, size);
            if (r < 6) Burst(c, fx, rest, r + 3, 14, p, dot);
            return null;
        }
        var s = tick - ColourAt;
        var hop = s switch { 1 => 2, 2 => 4, 3 => 4, 4 => 2, _ => 0 };
        Mon(c, got.Colour, fx, foot - got.Height / 2f - hop, got, 1f);
        for (var i = 0; i < 5; i++)
        {
            var x = fx - got.Width / 2 + (int)(EvolutionScenePaint.Hash(i * 7 + 5) % (uint)Math.Max(1, got.Width));
            var y = foot - got.Height + (int)(EvolutionScenePaint.Hash(i * 17 + 3) % (uint)Math.Max(1, got.Height));
            EvolutionScenePaint.Sparkle(c, x, y, s - 2 - i * 3, p, dot);
        }
        EvolutionScenePaint.Plate(c, plate, p, dot);
        return new EvolutionCaption(plate, Math.Clamp((s - 2) * LettersPerFrame, 0, letters));
    }

    /// <summary>The link: a lane across the band with its light running, one ball's glow from each end, crossing in
    /// the middle in a burst and going on out the other side.</summary>
    private static void Link(SKCanvas c, int width, SKRectI band, int tick, SKImage? sentBall, SKImage? gotBall,
        EvolutionScenePaint.Palette p, SKPaint dot)
    {
        var t = tick - LinkAt;
        var y = band.MidY;
        // The lane opens from the middle out over a few frames.
        var half = Math.Min(width / 2, (t + 1) * width / 8);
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
        if (t < 3) return;

        // The two balls race in from either end, meet at CrossAt, and carry on out.
        var span = CrossAt - (LinkAt + 3);
        var along = (tick - (LinkAt + 3)) / (float)span;
        // Not held at the middle: they go on past each other and out of the far ends.
        var sentX = -12 + (width / 2f + 12) * along;
        var gotX = width + 12 - (width / 2f + 12) * along;
        Glow(c, sentX, y, -1, p, dot);
        Glow(c, gotX, y, 1, p, dot);
        if (Math.Abs(sentX - gotX) > 14 || tick > CrossAt)
        {
            Ball(c, sentBall, sentX, y, p, dot);
            Ball(c, gotBall, gotX, y, p, dot);
        }
        var since = tick - CrossAt;
        if (since >= 0 && since < 10) Burst(c, width / 2, y, since, 12, p, dot);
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

    /// <summary>Three rocks to and fro, then still.</summary>
    private static int Wobble(int t) => t switch { 1 or 2 => -1, 4 or 5 => 1, 7 => -1, _ => 0 };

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
