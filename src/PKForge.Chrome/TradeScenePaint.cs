using PKForge.Domain;
using SkiaSharp;

namespace PKForge.Chrome;

/// <summary>
/// The trade scene, played when a trade completes, timed with the Switch's own: on the evolution scene's stage
/// (<see cref="EvolutionScenePaint"/>) the Pokémon sent away stands a moment, flashes and shrinks into its ball, the
/// ball rocks and shoots up out of the band; on two link cables the balls cross, each on its own, fast, slowing as
/// they pass each other and speeding away again, and the link runs on; the other ball falls in onto the stage, bounces, rocks and opens just as the Switch shows what came over, and the
/// Pokémon grows out of the light into colour, hops and sparkles while the line says what came. It then stays there,
/// sparkling, for as long as it is drawn. Drawn in art pixels at 30 frames a second, stepped like a game's effect;
/// the colours are the theme's, the balls each Pokémon's own (a drawn ball when there is no art).
/// </summary>
public static class TradeScenePaint
{
    private const int StandAt = 3;
    /// <summary>The opening: the camera pans across to the stage, the Pokémon on it coming in from the left.</summary>
    private const int ArriveAt = 26;
    // Called back into its ball two seconds after it has arrived, as Scarlet and Violet do.
    private const int FlashAt = 90;
    private const int ShrinkAt = 110;
    private const int WobbleAt = 126;
    private const int RiseAt = 158;
    /// <summary>The rise: sucked up off the stage into the pipe's opening, then up the pipe, the camera tilting with it.</summary>
    private const int Suck = 12, Climb = 46;
    private const int LinkAt = RiseAt + Suck + Climb;
    /// <summary>The drop: down the other pipe and out of its opening onto the stage, the camera tilting back down.</summary>
    private const int Drop = 30;
    /// <summary>From the ball starting to fall to it opening: the fall, two bounces and three rocks.</summary>
    private const int FallToOpen = Drop + 32;
    private const int RestAfterFall = Drop + 8;
    private const int ColourAfterOpen = 12;
    private const int LettersPerFrame = 2;

    /// <summary>
    /// When things happen, in frames: the ball falls in at <see cref="FallAt"/> and opens at <see cref="OpenAt"/>; the
    /// link between <c>LinkAt</c> and the fall takes up whatever time is left. <see cref="Length"/> is where the scene
    /// has said its line and settled; past it, it holds, sparkling.
    /// </summary>
    public sealed record Timing(int FallAt, int OpenAt, int CrossFrames)
    {
        /// <summary>When the machine starts swapping the balls over: a little over three fifths of the way to the ball opening, where
        /// the Switch's own balls pass. The way out takes up the time before it, the way back the time after.</summary>
        public int SwapAt => Math.Clamp((int)Math.Round(OpenAt * SwapShare), LinkAt + CrossFrom + MinLeg, FallAt - Swap - MinLeg);

        public int OutLeg => SwapAt - LinkAt - CrossFrom;

        public int BackLeg => FallAt - SwapAt - Swap;

        public int RestAt => FallAt + RestAfterFall;
        public int ColourAt => OpenAt + ColourAfterOpen;
        public int Length => ColourAt + 75;
        public int LinkFrames => FallAt - LinkAt;
    }

    /// <summary>The scene's timing for a ball that opens <paramref name="openSeconds"/> after it starts (no sooner than
    /// the scene allows: about six seconds).</summary>
    public static Timing TimedFor(double openSeconds)
    {
        var open = Math.Max(LinkAt + CrossFrom + 2 * MinLeg + Swap + FallToOpen, (int)Math.Round(openSeconds * EvolutionScenePaint.FramesPerSecond));
        var fall = open - FallToOpen;
        var link = fall - LinkAt;
        // The balls cross over the whole link, once the camera has set off.
        return new Timing(fall, open, link - CrossFrom);
    }

    /// <summary>When the link's balls start along their cables, in link frames.</summary>
    private const int CrossFrom = 2;

    /// <summary>How long the pipes take to fade in (as the ball rises) and out (once the other has dropped).</summary>
    private const int CableFrames = 6;

    /// <summary>How far the camera travels on the link, per frame of the crossing, at its average pace (art pixels).</summary>
    private const float Pace = 6.5f;

    /// <summary>How far above the stage the pipes run (art pixels): the camera tilts up to them and back down.</summary>
    private const float Lift = 150;

    /// <summary>How long the machine takes to swap the balls over.</summary>
    private const int Swap = 34;

    /// <summary>How far each ball sits from the machine's middle while it swaps them.</summary>
    private const float Slot = 11;

    /// <summary>How many frames the camera trails the ball it follows, so a ball speeding up pulls ahead of it.</summary>
    private const float Lag = 4;

    /// <summary>
    /// The sounds the scene asks for and the frames they start on: the cry of the Pokémon sent away as it stands,
    /// the recall, the ball's rocks, the rise, the link, the balls passing, the other ball's fall and bounces, its
    /// rocks, the ball opening, the cry of what came over as it shows in colour, and its sparkles.
    /// </summary>
    public static IReadOnlyList<(int Tick, TradeCue Cue)> Cues(Timing timing)
    {
        // The machine starts to swap the balls over.
        var pass = timing.SwapAt;
        List<(int, TradeCue)> cues =
        [
            (ArriveAt, TradeCue.SentCry),
            (ShrinkAt, TradeCue.Recall),
            (WobbleAt + 2, TradeCue.Rock), (WobbleAt + 10, TradeCue.Rock), (WobbleAt + 18, TradeCue.Rock),
            (RiseAt, TradeCue.Rise),
            (LinkAt, TradeCue.Link),
            // The whoosh is loudest as the balls pass.
            (pass, TradeCue.Pass),
            (pass + Swap / 2, TradeCue.Rock),
            (timing.FallAt, TradeCue.Fall),
            (timing.FallAt + Drop, TradeCue.Land), (timing.FallAt + Drop + 4, TradeCue.Land), (timing.FallAt + Drop + 7, TradeCue.Land),
            (timing.RestAt + 2, TradeCue.Rock), (timing.RestAt + 10, TradeCue.Rock), (timing.RestAt + 18, TradeCue.Rock),
            (timing.OpenAt, TradeCue.Open),
            // Just after the evolution music's chime, which rings as it shows in colour.
            (timing.ColourAt + 18, TradeCue.GotCry),
        ];
        for (var i = 0; i < 5; i++) cues.Add((timing.ColourAt + 2 + i * 7, TradeCue.Sparkle));
        return cues;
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
        // The camera: along the link (pan) and up to the pipes and back down (tilt, added to every height).
        var pan = Pan(tick, timing, width);
        var tilt = Tilt(tick, timing);
        var mouth = rest - 26f;
        var pipe = band.MidY - Lift;
        var linking = tick >= RiseAt && tick < timing.FallAt + Drop + CableFrames;
        if (linking)
            Backdrop(c, width, band, tick, timing, pan, tilt, p, dot);
        c.Save();
        c.ClipRect(new SKRect(band.Left, band.Top + 1, band.Right, band.Bottom - 1));
        if (Math.Abs(pan) < width && tilt < band.Height)
            EvolutionScenePaint.Base(c, (int)MathF.Round(fx - pan), (int)MathF.Round(feet + tilt), 46, 9, p, dot,
                tick - openAt is >= 0 and <= 2 ? p.Pale : null);
        if (linking)
            Pipes(c, width, tick, timing, fx, pan, tilt, mouth, pipe, p, dot);
        if (tick >= RiseAt && tick < timing.FallAt + Drop)
        {
            Travel(c, width, tick, timing, fx, pan, tilt, rest, mouth, pipe, sentBall, gotBall, p, dot);
            c.Restore();
            return null;
        }
        c.Restore();

        if (tick < ShrinkAt)
        {
            // Standing a moment, then blinking white as the ball calls it back.
            var white = tick >= FlashAt && (tick - FlashAt) / 3 % 2 == 0;
            // Facing right, the way it is going (the sprites face left as drawn).
            Mon(c, white ? sent.Flash : sent.Colour, fx - pan, foot - sent.Height / 2f, sent, 1f, mirrored: true);
            return null;
        }
        if (tick < WobbleAt)
        {
            // It shrinks into the ball, as light, drawn in toward it.
            var t = (tick - ShrinkAt) / (float)(WobbleAt - ShrinkAt);
            var cy = Lerp(foot - sent.Height / 2f, rest, t);
            Mon(c, sent.Flash, fx, cy, sent, MathF.Max(0.08f, 1f - t), mirrored: true);
            // Facing right from the start, the way it will go.
            Ball(c, sentBall, fx, rest, p, dot, mirrored: true);
            Pull(c, fx, rest, (tick - ShrinkAt) * 8 / (WobbleAt - ShrinkAt), p, dot);
            return null;
        }
        if (tick < RiseAt)
        {
            Ball(c, sentBall, fx + Wobble(tick - WobbleAt), rest, p, dot, mirrored: true);
            return null;
        }
        if (tick < openAt)
        {
            // On the stage, bouncing, then rocking.
            Ball(c, gotBall, fx + (tick >= timing.RestAt ? Wobble(tick - timing.RestAt) : 0), Bounce(tick - timing.FallAt - Drop, rest), p, dot);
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

    /// <summary>How long each ball takes along the pipe between the stage's elbow and the machine (the crossing is two
    /// of these and the swap).</summary>
    private static int Leg(Timing timing) => (timing.OutLeg + timing.BackLeg) / 2;

    /// <summary>Where the swap falls, as a share of the time to the ball opening.</summary>
    private const double SwapShare = 0.616;

    /// <summary>The shortest a ball's way along the pipe can be.</summary>
    private const int MinLeg = 30;

    /// <summary>From the stage's elbow to the machine's middle (art pixels).</summary>
    private static float ToMachine(Timing timing, int width) => Math.Max(width * 0.9f, Leg(timing) * Pace);

    /// <summary>Where along a leg a ball is, at <paramref name="v"/> (0 to 1) of it: speeding up from rest to nearly
    /// twice its average pace and easing to a stop (smootherstep).</summary>
    private static float Along(float v)
    {
        var x = Math.Clamp(v, 0f, 1f);
        return x * x * x * (x * (6 * x - 15) + 10);
    }

    /// <summary>How fast <see cref="Along"/> goes at <paramref name="v"/>, as a share of the leg a frame of it.</summary>
    private static float AlongPace(float v)
    {
        var x = Math.Clamp(v, 0f, 1f);
        return 30 * x * x * (1 - x) * (1 - x);
    }

    /// <summary>
    /// Where the link stands at <paramref name="tick"/>: which part (0 the way to the machine, 1 the swap, 2 the way
    /// back) and how far through it (0 to 1).
    /// </summary>
    private static (int Part, float V) Stage(int tick, Timing timing)
    {
        var t = tick - LinkAt - CrossFrom;
        var leg = timing.OutLeg;
        if (t < leg) return (0, Math.Max(0, t) / (float)leg);
        if (t < leg + Swap) return (1, (t - leg) / (float)Swap);
        return (2, Math.Min(1f, (t - leg - Swap) / (float)timing.BackLeg));
    }

    /// <summary>
    /// How far the camera has moved along the link at <paramref name="tick"/> (art pixels to the right of the stage).
    /// It follows the ball sent away to the machine, settling on the machine as the ball docks; holds there while the
    /// machine swaps the balls; then follows the other ball back to the stage. It runs a few frames behind, so a ball
    /// setting off pulls ahead of it.
    /// </summary>
    private static float Pan(int tick, Timing timing, int width)
    {
        // The opening: from a screen's width to the left of the stage, easing in to stop on it.
        if (tick < ArriveAt) return width * (1 - SmoothStep(Math.Clamp((tick - StandAt) / (float)(ArriveAt - StandAt), 0f, 1f)));
        if (tick < LinkAt + CrossFrom || tick >= timing.FallAt) return 0;
        var machine = ToMachine(timing, width);
        var (part, v) = Stage(tick, timing);
        if (part == 1) return machine;
        var lag = Lag / (part == 0 ? timing.OutLeg : timing.BackLeg);
        var w = Math.Max(0, v - lag);
        // Out: the sent ball, docking at machine − Slot, with the camera drifting the last Slot onto the machine.
        if (part == 0) return (machine - Slot) * Along(w) + Slot * SmoothStep(w);
        // Back: the other ball from machine − Slot to the stage, the camera leaving the machine for it.
        return (machine - Slot) * (1 - Along(w)) + Slot * (1 - SmoothStep(w));
    }

    /// <summary>How far the camera has tilted up toward the pipe (added to every height): up with the rising ball,
    /// held along the link, down with the dropping one.</summary>
    private static float Tilt(int tick, Timing timing)
    {
        if (tick < RiseAt + Suck) return 0;
        if (tick < LinkAt) return Lift * SmoothStep(Math.Clamp((tick - RiseAt - Suck - 3) / (float)(Climb - 3), 0f, 1f));
        if (tick < timing.FallAt) return Lift;
        if (tick < timing.FallAt + Drop) return Lift * (1 - SmoothStep(Math.Clamp((tick - timing.FallAt - 2) / (float)(Drop - 5), 0f, 1f)));
        return 0;
    }

    /// <summary>
    /// The link's backdrop, fixed to the screen: light streaming past, its streaks drawn out the faster the camera
    /// moves, and the band dimmed so the pipe stands out.
    /// </summary>
    private static void Backdrop(SKCanvas c, int width, SKRectI band, int tick, Timing timing, float pan, float tilt,
        EvolutionScenePaint.Palette p, SKPaint dot)
    {
        var since = tick - RiseAt;
        var left = timing.FallAt + Drop + CableFrames - tick;
        var fade = Math.Min(since, left);
        var moveX = pan - Pan(tick - 1, timing, width);
        var moveY = tilt - Tilt(tick - 1, timing);
        Stream(c, width, band, since, fade, pan, tilt, moveX, moveY, p, dot);
        dot.Color = p.Void.WithAlpha((byte)(150 * Math.Clamp(fade / (float)CableFrames, 0f, 1f)));
        c.DrawRect(band.Left, band.Top + 1, band.Width, band.Height - 2, dot);
    }

    /// <summary>
    /// The pipe, high over the stage: it turns down at an elbow over the stage to an opening facing it, and runs off
    /// along the link through the machine to a far end. It fades in as the ball rises and out once the other has dropped.
    /// </summary>
    private static void Pipes(SKCanvas c, int width, int tick, Timing timing, int fx, float pan, float tilt, float mouth,
        float pipe, EvolutionScenePaint.Palette p, SKPaint dot)
    {
        var since = tick - RiseAt;
        var left = timing.FallAt + Drop + CableFrames - tick;
        var shown = Math.Clamp(Math.Min(since, left) / (float)CableFrames, 0f, 1f);
        if (shown <= 0) return;
        using var layer = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * shown)) };
        c.SaveLayer(layer);
        var machine = ToMachine(timing, width);
        Pipe(c, width, fx - pan, fx + 2 * machine + 16 - pan, pipe + tilt, mouth + tilt, since, pan, p, dot);
        var (part, v) = tick >= LinkAt ? Stage(tick, timing) : (0, 0f);
        Machine(c, fx + machine - pan, pipe + tilt, part == 1 ? v : part == 2 ? 1 : 0, since, p, dot);
        c.Restore();
    }

    /// <summary>
    /// The machine halfway along the link that swaps the balls over: a round housing on the pipe with lights about its
    /// rim and a turntable inside with a slot each side. Each ball docks in its slot; the turntable turns half a turn
    /// (<paramref name="turn"/>, 0 to 1), its lights racing round, so each comes out on the other's side.
    /// </summary>
    private static void Machine(SKCanvas c, float x, float y, float turn, int t, EvolutionScenePaint.Palette p, SKPaint dot)
    {
        if (x < -40 || x > c.DeviceClipBounds.Right + 40) return;
        var cx = MathF.Round(x);
        var cy = MathF.Round(y);
        using var fill = new SKPaint { IsAntialias = false };
        // The housing: a dark rim, its body and a lit edge.
        fill.Color = p.Void;
        c.DrawCircle(cx, cy, 22, fill);
        fill.Color = p.Grid;
        c.DrawCircle(cx, cy, 20, fill);
        fill.Color = p.Blue;
        fill.Style = SKPaintStyle.Stroke;
        fill.StrokeWidth = 1;
        c.DrawCircle(cx, cy, 19, fill);
        c.DrawCircle(cx, cy, 14, fill);
        fill.Style = SKPaintStyle.Fill;
        // Lights round the rim: idle, one slow beacon; swapping, all racing round with the turn.
        var spinning = turn is > 0 and < 1;
        for (var i = 0; i < 12; i++)
        {
            var angle = i * MathF.PI / 6;
            var lx = MathF.Round(cx + MathF.Cos(angle) * 17);
            var ly = MathF.Round(cy + MathF.Sin(angle) * 17);
            var lit = spinning ? (i + (int)(turn * 24)) % 3 == 0 : i == t / 4 % 12;
            dot.Color = lit ? (spinning ? SKColors.White : p.Cyan) : p.Void;
            c.DrawRect(lx - 1, ly - 1, 2, 2, dot);
        }
        // The turntable: a bar through the middle joining the two slots, turned by half a turn over the swap.
        var a = MathF.PI * SmoothStep(Math.Clamp(turn, 0f, 1f));
        fill.Color = p.Void;
        c.DrawCircle(cx, cy, 12, fill);
        fill.Color = spinning ? p.Cyan : p.Blue;
        fill.Style = SKPaintStyle.Stroke;
        fill.StrokeWidth = 3;
        c.DrawLine(cx - MathF.Cos(a) * 11, cy - MathF.Sin(a) * 11, cx + MathF.Cos(a) * 11, cy + MathF.Sin(a) * 11, fill);
        fill.Style = SKPaintStyle.Fill;
        fill.Color = p.Pale;
        c.DrawRect(cx - 1, cy - 1, 2, 2, fill);
    }

    /// <summary>
    /// The balls from the rise to the drop: the sent ball sucked up off the stage into the pipe's opening and up the
    /// pipe; out along it to the machine, while the other ball comes the other way; the machine swaps them; the other
    /// ball back along the pipe, down it and out of the opening onto the stage.
    /// </summary>
    private static void Travel(SKCanvas c, int width, int tick, Timing timing, int fx, float pan, float tilt, float rest,
        float mouth, float pipe, SKImage? sentBall, SKImage? gotBall, EvolutionScenePaint.Palette p, SKPaint dot)
    {
        if (tick < RiseAt + Suck)
        {
            // A moment's crouch, then pulled up into the opening, faster and faster, light drawn in with it.
            var k = tick - RiseAt;
            if (k < 3)
            {
                Ball(c, sentBall, fx, rest + 1, p, dot, mirrored: true);
                return;
            }
            var q = MathF.Pow((k - 3) / (float)(Suck - 3), 2);
            var y = Lerp(rest, mouth, q);
            Pull(c, fx, mouth, Math.Max(0, 8 - (k - 3)), p, dot);
            Trail(c, fx, y, 0, 1, 2 + q * 6, p, dot);
            Ball(c, sentBall, fx, y, p, dot, mirrored: true);
            return;
        }
        if (tick < LinkAt)
        {
            // Up the pipe, the camera tilting up with it: it leads, and the camera catches it up at the top.
            var v = (tick - RiseAt - Suck) / (float)Climb;
            var y = Lerp(mouth, pipe, SmoothStep(Math.Min(1, v * 1.08f))) + tilt;
            var pace = (Lift + mouth - pipe) / Climb * 1.5f * 4 * v * (1 - v) + 2;
            Trail(c, fx, y, 0, 1, pace, p, dot);
            Ball(c, sentBall, fx, y, p, dot, mirrored: true);
            return;
        }
        if (tick < timing.FallAt)
        {
            var machine = ToMachine(timing, width);
            var (part, v) = Stage(tick, timing);
            var y = pipe + tilt;
            var mx = fx + machine - pan;
            var legPace = (machine - Slot) / (part == 0 ? timing.OutLeg : timing.BackLeg) * AlongPace(v);
            switch (part)
            {
                case 0:
                {
                    // In from both ends to the machine's slots.
                    var sentX = fx + (machine - Slot) * Along(v) - pan;
                    var gotX = fx + 2 * machine - (machine - Slot) * Along(v) - pan;
                    Trail(c, sentX, y, -1, 0, legPace, p, dot);
                    Ball(c, sentBall, sentX, y, p, dot, mirrored: true);
                    if (gotX < width + 24)
                    {
                        Trail(c, gotX, y, 1, 0, legPace, p, dot);
                        Ball(c, gotBall, gotX, y, p, dot);
                    }
                    break;
                }
                case 1:
                {
                    // Turned about the machine's middle: the sent ball from the left slot over the top to the right,
                    // the other from the right under the bottom to the left.
                    var a = MathF.PI * SmoothStep(v);
                    Ball(c, sentBall, mx - MathF.Cos(a) * Slot, y - MathF.Sin(a) * Slot, p, dot, mirrored: true);
                    Ball(c, gotBall, mx + MathF.Cos(a) * Slot, y + MathF.Sin(a) * Slot, p, dot);
                    break;
                }
                default:
                {
                    // Out again: the other ball back to the stage, the sent ball away to the far end.
                    var gotX = mx - Slot - (machine - Slot) * Along(v);
                    var sentX = mx + Slot + (machine - Slot) * Along(v);
                    if (sentX > -24 && sentX < width + 24)
                    {
                        Trail(c, sentX, y, -1, 0, legPace, p, dot);
                        Ball(c, sentBall, sentX, y, p, dot, mirrored: true);
                    }
                    Trail(c, gotX, y, 1, 0, legPace, p, dot);
                    Ball(c, gotBall, gotX, y, p, dot);
                    break;
                }
            }
            return;
        }
        // Down the pipe, faster and faster, and out of the opening onto the stage; the camera tilts down with it.
        var d = (tick - timing.FallAt) / (float)Drop;
        var worldY = Lerp(pipe, rest, d * d);
        Trail(c, fx, worldY + tilt, 0, -1, 2 + d * 10, p, dot);
        Ball(c, gotBall, fx, worldY + tilt, p, dot);
    }

    /// <summary>
    /// The pipe: from its opening at <paramref name="mouth"/> up to its elbow at (<paramref name="x0"/>,
    /// <paramref name="y"/>), then along to a far end at <paramref name="x1"/>; its joints fixed to it and its light
    /// running along it, all sliding past as the camera moves.
    /// </summary>
    private static void Pipe(SKCanvas c, int width, float x0, float x1, float y, float mouth, int t, float pan,
        EvolutionScenePaint.Palette p, SKPaint dot)
    {
        var ex = (int)MathF.Round(x0);
        var ey = (int)MathF.Round(y);
        var my = (int)MathF.Round(mouth);
        var right = (int)MathF.Round(Math.Min(width + 8, x1));
        // The upright from the opening to the elbow.
        if (ex > -8 && ex < width + 8)
        {
            dot.Color = p.Void;
            c.DrawRect(ex - 4, ey - 4, 9, my - ey + 4, dot);
            dot.Color = p.Grid;
            c.DrawRect(ex - 3, ey - 3, 7, my - ey + 3, dot);
            dot.Color = p.Blue;
            c.DrawRect(ex - 3, ey + 3, 1, my - ey - 3, dot);
            c.DrawRect(ex + 3, ey + 3, 1, my - ey - 3, dot);
            dot.Color = p.Cyan;
            for (var yy = my - Mod(t * 4, 16) - 4; yy > ey + 4; yy -= 16) c.DrawRect(ex, yy, 1, 4, dot);
            // The opening, facing down at the stage.
            dot.Color = p.Void;
            c.DrawRect(ex - 7, my - 2, 15, 6, dot);
            dot.Color = p.Cyan;
            c.DrawRect(ex - 6, my - 1, 13, 4, dot);
            dot.Color = p.Pale;
            c.DrawRect(ex - 6, my + 2, 13, 1, dot);
            dot.Color = p.Void;
            c.DrawRect(ex - 4, my, 9, 2, dot);
        }
        // Along the link, from the elbow.
        var left = Math.Max(-8, ex - 4);
        if (right > left)
        {
            var inner = Math.Max(left, ex - 3);
            dot.Color = p.Void;
            c.DrawRect(left, ey - 4, right - left, 9, dot);
            dot.Color = p.Grid;
            c.DrawRect(inner, ey - 3, right - inner, 7, dot);
            dot.Color = p.Blue;
            c.DrawRect(inner, ey - 3, right - inner, 1, dot);
            c.DrawRect(Math.Max(left, ex + 4), ey + 3, right - Math.Max(left, ex + 4), 1, dot);
            dot.Color = p.Pale;
            for (var x = Mod(-(int)MathF.Round(pan), 48) - 48; x < width + 48; x += 48)
                if (x > ex + 8 && x < right - 5) c.DrawRect(x, ey - 3, 2, 7, dot);
            dot.Color = p.Cyan;
            for (var x = Mod(t * 4 - (int)MathF.Round(pan), 16) - 16; x < width + 16; x += 16)
                if (x > ex + 6 && x + 4 < right - 4) c.DrawRect(x, ey, 4, 1, dot);
        }
        // The far end, capped.
        if (x1 < width + 8)
        {
            var fx1 = (int)MathF.Round(x1);
            dot.Color = p.Void;
            c.DrawRect(fx1 - 3, ey - 7, 6, 15, dot);
            dot.Color = p.Cyan;
            c.DrawRect(fx1 - 2, ey - 6, 4, 13, dot);
            dot.Color = p.Void;
            c.DrawRect(fx1 - 1, ey - 4, 2, 9, dot);
        }
    }

    /// <summary>
    /// Light streaming past through the band while the link runs, faster nearer the middle; it slides past as the
    /// camera moves, the nearer the faster, and is drawn out along the way the camera goes (<paramref name="moveX"/>,
    /// <paramref name="moveY"/> this frame), so speed shows. It thickens over the first second (<paramref name="fade"/>
    /// frames into it or out of it) and thins away at the end.
    /// </summary>
    private static void Stream(SKCanvas c, int width, SKRectI band, int t, int fade, float pan, float tilt, float moveX, float moveY,
        EvolutionScenePaint.Palette p, SKPaint dot)
    {
        var shown = Math.Clamp(fade * 56 / 30, 0, 56);
        var rows = Math.Max(1, band.Height - 10);
        for (var i = 0; i < shown; i++)
        {
            var row = (int)(EvolutionScenePaint.Hash(i * 13 + 7) % (uint)rows);
            var depth = 0.3f + 0.7f * (EvolutionScenePaint.Hash(i * 17 + 11) % 100) / 100f;
            var yy = band.Top + 5 + Mod(row + (int)MathF.Round(tilt * depth), rows);
            var speed = 1 + (int)(depth * 5);
            var start = (int)(EvolutionScenePaint.Hash(i * 29 + 3) % (uint)(width + 40));
            var x = Mod(start + t * speed - (int)MathF.Round(pan * depth), width + 40) - 20;
            // Drawn out behind its movement across the screen.
            var dx = speed - moveX * depth;
            var dy = -moveY * depth;
            // A thin line along whichever way it moves most.
            dot.Color = depth > 0.8f ? p.Pale : depth > 0.5f ? p.Cyan : p.Blue;
            if (Math.Abs(dy) > Math.Abs(dx))
            {
                var tall = Math.Max(1, (int)MathF.Round(Math.Abs(dy) * 1.3f));
                c.DrawRect(x, dy >= 0 ? yy - tall : yy, 1, tall, dot);
            }
            else
            {
                var length = Math.Max(1, (int)MathF.Round(Math.Abs(dx) * 1.3f));
                c.DrawRect(dx >= 0 ? x - length : x, yy, length, 1, dot);
            }
            if (depth > 0.85f)
            {
                dot.Color = SKColors.White;
                c.DrawRect(x, yy, 1, 1, dot);
            }
        }
    }

    /// <summary>A ball's light trailing behind it (<paramref name="dx"/>, <paramref name="dy"/>: the way behind), longer the
    /// faster it goes (<paramref name="pace"/>, art pixels a frame).</summary>
    private static void Trail(SKCanvas c, float x, float y, int dx, int dy, float pace, EvolutionScenePaint.Palette p, SKPaint dot)
    {
        var count = (int)Math.Clamp(3 + pace * 1.6f, 3, 18);
        for (var i = 0; i < count; i++)
        {
            var share = i / (float)count;
            dot.Color = share < 0.25f ? SKColors.White : share < 0.6f ? p.Pale : p.Cyan;
            var size = share < 0.4f ? 3 : share < 0.8f ? 2 : 1;
            var step = 8 + i * 3;
            c.DrawRect(MathF.Round(x + dx * step) - size / 2, MathF.Round(y + dy * step) - size / 2, size, size, dot);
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

    /// <summary>On the stage after the drop: two bounces, then still.</summary>
    private static float Bounce(int t, float rest) => t switch
    {
        0 or 3 => rest - 4, 1 or 2 => rest - 6,
        5 or 6 => rest - 2,
        _ => rest,
    };

    private static float SmoothStep(float t) => t * t * (3 - 2 * t);

    /// <summary>Three rocks to and fro, a frame or two each, then still.</summary>
    private static int Wobble(int t) => t switch { >= 2 and <= 5 => -1, >= 10 and <= 13 => 1, >= 18 and <= 20 => -1, _ => 0 };

    private static void Mon(SKCanvas c, SKImage image, float x, float cy, EvolutionMon mon, float scale, bool mirrored = false)
    {
        var w = Math.Max(1, (int)MathF.Round(mon.Width * scale));
        var h = Math.Max(1, (int)MathF.Round(mon.Height * scale));
        var left = MathF.Round(x - w / 2f);
        c.Save();
        if (mirrored)
        {
            // About the sprite's own middle, pixel for pixel.
            c.Translate(left + w / 2f, 0);
            c.Scale(-1, 1);
            c.Translate(-(left + w / 2f), 0);
        }
        c.DrawImage(image, SKRect.Create(0, 0, mon.Width, mon.Height), SKRect.Create(left, MathF.Round(cy - h / 2f), w, h), Nearest, null);
        c.Restore();
    }

    /// <summary>A ball centred on (x, y): its own art, else a plain one in pixels.</summary>
    private static void Ball(SKCanvas c, SKImage? art, float x, float y, EvolutionScenePaint.Palette p, SKPaint dot,
        bool mirrored = false)
    {
        var left = MathF.Round(x);
        var top = MathF.Round(y);
        c.Save();
        if (mirrored)
        {
            // Mirrored about its centre, pixel for pixel, to face the other way.
            c.Translate(left, 0);
            c.Scale(-1, 1);
            c.Translate(-left, 0);
        }
        if (art is not null)
            c.DrawImage(art, SKRect.Create(left - art.Width / 2, top - art.Height / 2, art.Width, art.Height), Nearest, null);
        else DrawnBall(c, left, top, p, dot);
        c.Restore();
    }

    private static void DrawnBall(SKCanvas c, float left, float top, EvolutionScenePaint.Palette p, SKPaint dot)
    {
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

    private static int Mod(int a, int n) => (a % n + n) % n;

    private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);
}
