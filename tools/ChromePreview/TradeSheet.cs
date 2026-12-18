using PKForge.Chrome;
using SkiaSharp;

namespace ChromePreview;

/// <summary>Draws frames of <see cref="TradeScenePaint"/> on one sheet, to check the scene without a device.</summary>
internal static class TradeSheet
{
    public static void Render(string root, string output)
    {
        var sprites = Path.Combine(root, "external/PKHeX/PKHeX.Drawing.PokeSprite/Resources/img/Big Pokemon Sprites");
        var balls = Path.Combine(root, "external/PKHeX/PKHeX.Drawing.PokeSprite/Resources/img/ball");
        using var sentBitmap = SKBitmap.Decode(Path.Combine(sprites, "b_25.png"));
        using var gotBitmap = SKBitmap.Decode(Path.Combine(sprites, "b_658.png"));
        using var sent = new EvolutionMon(sentBitmap);
        using var got = new EvolutionMon(gotBitmap);
        using var sentBall = SKImage.FromEncodedData(Path.Combine(balls, "_ball4.png"));
        using var dot = new SKPaint { IsAntialias = false };
        int[] ticks = [6, 16, 25, 33, 42, 56, 64, 68, 72, 80, 90, 98, 106, 113, 118, 122, 128, 150];
        const int width = 384, height = 216, scale = 2, columns = 3;
        var rows = (ticks.Length + columns - 1) / columns;
        using var sheet = SKSurface.Create(new SKImageInfo(width * scale * columns, height * scale * rows));
        sheet.Canvas.Clear(new SKColor(0x30, 0x30, 0x30));
        using var art = SKSurface.Create(new SKImageInfo(width, height));
        using var label = new SKPaint { Color = SKColors.Yellow };
        using var font = new SKFont(SKTypeface.Default, 20);
        for (var i = 0; i < ticks.Length; i++)
        {
            art.Canvas.Clear(new SKColor(0x50, 0x60, 0x70));
            // The ball that comes over is drawn (no art): both looks show on the sheet.
            TradeScenePaint.Draw(art.Canvas, width, height, sent, sentBall, got, null, 20, ticks[i], dot);
            using var frame = art.Snapshot();
            var x = i % columns * width * scale;
            var y = i / columns * height * scale;
            sheet.Canvas.DrawImage(frame, SKRect.Create(x, y, width * scale, height * scale), new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None));
            sheet.Canvas.DrawText($"tick {ticks[i]}", x + 8, y + 24, font, label);
        }
        using var image = sheet.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(output, data.ToArray());
        Console.WriteLine($"wrote {output}");
    }
}
