using PKForge.App.Services;
using PKForge.Chrome;
using PKForge.Domain;
using PKForge.Engine;
using SkiaSharp;

namespace PKForge.App.Views;

/// <summary>
/// One Pokémon on a trade screen, as little as the games show: the summary screen's sprite (Showdown's front sprite,
/// PKHeX's art when it has none), the nickname, the level and the original trainer.
/// </summary>
internal sealed class TradeCard(ISpriteService sprites, Action invalidate)
{
    private Guid _otFor;
    private string? _ot;

    /// <summary>Paints the card over the whole of <paramref name="surface"/>; <paramref name="empty"/> when there is no Pokémon.</summary>
    public void Paint(SKCanvas canvas, SKImageInfo surface, BankEntry? entry, IBankService? bank, string empty)
    {
        canvas.Clear(SKColors.Transparent);
        var unit = surface.Width / EditorPaint.DesignWidth;
        StoragePaint.WellPanel(canvas, new SKRect(0, 0, surface.Width, surface.Height), unit);
        canvas.Save();
        canvas.Scale(unit);
        Paint(canvas, new SKRect(0, 0, EditorPaint.DesignWidth, surface.Height / unit), entry, bank, empty);
        canvas.Restore();
    }

    /// <summary>Paints the card's contents into <paramref name="room"/> (design units, no background).</summary>
    public void Paint(SKCanvas canvas, SKRect room, BankEntry? entry, IBankService? bank, string empty)
    {
        if (entry is null)
        {
            var lines = SummaryInk.Wrap(empty, 30, room.Width - 48);
            var top = room.MidY - (lines.Count - 1) * SummaryInk.Leading(30) / 2;
            foreach (var line in lines)
            {
                SummaryInk.Draw(canvas, line, room.MidX, SummaryInk.Center(top, 30), 30, EditorPaint.ExpInk, align: SKTextAlign.Center);
                top += SummaryInk.Leading(30);
            }
            return;
        }

        var info = entry.Info;
        var side = Math.Min(room.Height - 24, room.Width * 0.42f);
        const float name = 40, text = 32, between = 22;
        // The sprite and its three lines sit together in the middle of the card, however long the lines are.
        var room4Text = room.Width - 36 - side - between;
        var nick = SummaryInk.Fit(info.Nickname, name, room4Text);
        var level = $"Lv. {info.Level}";
        var ot = Ot(entry, bank) is { Length: > 0 } trainer ? SummaryInk.Fit($"OT {trainer}", text, room4Text) : null;
        var textWidth = Math.Max(SummaryInk.Width(nick, name), Math.Max(SummaryInk.Width(level, text), ot is null ? 0 : SummaryInk.Width(ot, text)));
        var left = room.MidX - (side + between + textWidth) / 2;
        var spriteRoom = SKRect.Create(left, room.MidY - side / 2, side, side);
        PaintSprite(canvas, spriteRoom, info.Look);

        var x = spriteRoom.Right + between;
        var gap = SummaryInk.Leading(text);
        // Two lines or three, centred on the card's middle.
        var y = room.MidY - (ot is null ? gap / 2 : gap);
        SummaryInk.Draw(canvas, nick, x, SummaryInk.Center(y, name), name, EditorPaint.Value);
        y += gap;
        SummaryInk.Draw(canvas, level, x, SummaryInk.Center(y, text), text, EditorPaint.ExpInk);
        y += gap;
        if (ot is not null) SummaryInk.Draw(canvas, ot, x, SummaryInk.Center(y, text), text, EditorPaint.ExpInk);
    }

    /// <summary>The summary screen's sprite, scaled by a whole number so its pixels stay square.</summary>
    private void PaintSprite(SKCanvas canvas, SKRect room, SpriteLook look)
    {
        if (!sprites.TryGetShowdownFront(look, invalidate, out var sprite)) return;
        if (sprite is null)
        {
            sprite = sprites.GetSprite(look);
            if (sprite is null) { sprites.Warm(look, invalidate); return; }
        }
        var k = Math.Max(1, MathF.Floor(Math.Min(room.Width / sprite.Width, room.Height / sprite.Height)));
        var w = sprite.Width * k;
        var h = sprite.Height * k;
        canvas.DrawImage(SpriteImages.Of(sprite), new SKRect(room.MidX - w / 2, room.MidY - h / 2, room.MidX + w / 2, room.MidY + h / 2),
            new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None));
    }

    /// <summary>The original trainer's name, read from the record once per Pokémon.</summary>
    private string? Ot(BankEntry entry, IBankService? bank)
    {
        if (_otFor == entry.Id) return _ot;
        _otFor = entry.Id;
        _ot = null;
        if (bank is null) return null;
        try { _ot = EntityBytes.Parse(entry, bank.GetData(entry.Id))?.OriginalTrainerName; }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or ArgumentException or IOException)
        {
            AppLog.Warn("trade", $"The original trainer could not be read: {error.Message}");
        }
        return _ot;
    }
}
