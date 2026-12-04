using PKForge.App.Services;
using PKForge.App.Theme;
using PKForge.Chrome;
using PKForge.Domain;
using PKForge.Infrastructure;
using SkiaSharp;
using SkiaSharp.Views.Maui;

namespace PKForge.App.Views;

/// <summary>
/// The Bank's side panel: the selected Pokémon's header, HOME render, facts and a Pokédex entry.
/// The Bank screen and the HOME-style screen's Bank view both draw it, so they show the same panel.
/// It loads each Pokémon's full summary in the background (latest wins) and asks for a repaint
/// when that summary, or a sprite it is waiting for, arrives.
/// </summary>
internal sealed class BankMonPanel(IBankService bank, ISpriteService sprites, IGameDataService data, Action invalidate)
{
    private readonly IBankService _bank = bank;
    private readonly ISpriteService _sprites = sprites;
    private readonly IGameDataService _data = data;
    private readonly Action _invalidate = invalidate;

    private Guid? _factFor;
    private int _factPick;

    // The full summary of the shown entry, decoded in the background.
    private MonSummary? _summary;
    private Guid? _for;
    private CancellationTokenSource? _cancel;

    // The cry chip under the render (in canvas pixels, empty when none shows) and its waves.
    private SKRect _cryChip;
    private Guid _wavesFor;
    private long _wavesUntil;

    /// <summary>A press on the panel at <paramref name="location"/> (canvas pixels) hits the cry chip.</summary>
    public bool HitsCry(SKPoint location)
    {
        if (_cryChip.IsEmpty) return false;
        // A little slack around the chip.
        var slack = _cryChip.Height * 0.3f;
        return SKRect.Inflate(_cryChip, slack, slack).Contains(location);
    }

    /// <summary>
    /// The cry button (the panel's chip, R3 or its hint): <paramref name="entry"/> cries now,
    /// restarting a cry already playing; the chip shows its waves for a moment. False when it has
    /// no cry or its summary is not in yet.
    /// </summary>
    public bool PlayCry(BankEntry? entry, Func<Guid?> shown, Action<string> notice)
    {
        if (entry is null || _for != entry.Id || _summary is not { } summary) return false;
        var info = entry.Info;
        var gigantamax = info.Traits?.Gigantamax == true;
        if (!CryButton.Shows(info.Species, info.Form, info.Generation, gigantamax, summary.IsEgg)) return false;
        _ = PlayCryAsync(entry.Id, info, gigantamax, summary.IsEgg, shown, notice);
        return true;
    }

    private async Task PlayCryAsync(Guid id, BankEntryInfo info, bool gigantamax, bool egg, Func<Guid?> shown, Action<string> notice)
    {
        // A download that fails after the cursor moved on says nothing about the Pokémon now shown.
        var waves = await CryButton.PlayAsync(info.Species, info.Form, info.Generation, gigantamax, egg, line =>
        {
            if (shown() == id) notice(line);
        });
        if (!waves || shown() != id) return;
        _wavesFor = id;
        _wavesUntil = Environment.TickCount64 + CryButton.WavesMs;
        _invalidate();
        _ = Task.Delay(CryButton.WavesMs + 16).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(_invalidate), TaskScheduler.Default);
    }

    /// <summary>Drops the summary so the next request decodes the entry again (after an in-place edit).</summary>
    public void Forget()
    {
        _cancel?.Cancel();
        _for = null;
        _summary = null;
    }

    /// <summary>Another Pokédex entry for the shown Pokémon (the panel flips through them).</summary>
    public void NextFact() => _factPick++;

    /// <summary>Decodes <paramref name="entry"/>'s summary (debounced, latest wins); <paramref name="loaded"/> runs on the main thread once it is in.</summary>
    public void Request(BankEntry? entry, Action loaded)
    {
        if (entry?.Id == _for) return;
        _cancel?.Cancel();
        _for = entry?.Id;
        _summary = null;
        if (entry is null) return;
        var services = IPlatformApplication.Current?.Services;
        if (services?.GetService<ISaveEngine>() is not { } engine || services.GetService<IMonSummaryService>() is not { } summaries) return;
        var cancel = _cancel = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(40, cancel.Token);
                var summary = await SummaryLoaders.FromBank(_bank, engine, summaries, entry, analyzeLegality: false);
                if (cancel.IsCancellationRequested) return;
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (cancel.IsCancellationRequested || _for != entry.Id) return;
                    _summary = summary;
                    loaded();
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
            {
                // Unreadable entry: the panel keeps the facts the index already has.
            }
        });
    }

    /// <summary>
    /// The selected Pokémon at a glance. The Bank keeps its own identity inside the panel
    /// look: the name and species tabs and a soft wash take the Pokémon's first type colour,
    /// its HOME render stands in a lit card beside the facts, and one of its Pokédex entries
    /// (a different one every visit and every little while) sits in a card along the bottom.
    /// Rows that do not fit are left out rather than squeezed.
    /// </summary>
    public void Paint(SKCanvas canvas, SKImageInfo surface, BankEntry? selected, string boxTitle, int boxCount)
    {
        canvas.Clear(SKColors.Transparent);
        var bounds = new SKRect(0, 0, surface.Width, surface.Height);
        var unit = surface.Width / EditorPaint.DesignWidth;
        StoragePaint.WellPanel(canvas, bounds, unit);
        const float text = 30;
        var rowHeight = 60f;
        var width = EditorPaint.DesignWidth;
        var height = surface.Height / unit;
        var face = BoxBrowserPage.PixelTypeface();
        canvas.Save();
        canvas.Scale(unit);

        if (selected is not { } entry)
        {
            var count = boxCount;
            EditorPaint.PaintSection(canvas, new SKRect(0, 40, width, 104), boxTitle, face, 1);
            SummaryInk.Draw(canvas, count == 0 ? "This box is empty." : $"An empty space · {count} / {IBankService.SlotsPerBox} in this box",
                width / 2, SummaryInk.Center(150, text), text, EditorPaint.ExpInk, align: SKTextAlign.Center);
            canvas.Restore();
            return;
        }

        var info = entry.Info;
        var summary = _summary is { } loaded && _for == entry.Id ? loaded : null;
        var species = summary?.SpeciesName
            ?? ((uint)info.Species < (uint)_data.SpeciesNames.Count ? _data.SpeciesNames[info.Species] : $"#{info.Species}");
        var name = summary?.DisplayName ?? (string.IsNullOrWhiteSpace(info.Nickname) ? species : info.Nickname);
        SKColor? accent = summary?.Types is { Count: > 0 } types ? InfoKit.TypeColor(types[0]).ToSKColor() : null;

        // A soft wash of the type colour down from the top.
        if (accent is { } wash)
        {
            using var shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, height * 0.75f),
                [wash.WithAlpha(70), wash.WithAlpha(0)], SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = shader, IsAntialias = true };
            canvas.DrawRoundRect(new SKRect(3, 3, width - 3, height - 3), 25, 25, paint);
        }
        var from = string.IsNullOrWhiteSpace(info.SourceName) ? $"Gen {info.Generation}" : $"From {info.SourceName}";
        // Shown as HOME holds it (its tracker, met data, ribbons, with its play on top).
        if (BankHomeForms.ShownAsHome(entry.Id)) from += " · as in HOME";
        EditorPaint.PaintHeader(canvas, new SKRect(0, 0, width, EditorPaint.DesignHeaderHeight),
            new EditorPaint.Header(name, info.Level, info.Shiny, summary?.Gender ?? -1, species, from, accent), face, 1);

        // The Pokédex entry card along the bottom, as tall as its text.
        const float dexText = 28;
        var (dexLines, version) = DexEntryLines(entry.Id, info.Species, dexText, width - 100);
        var dexHeight = dexLines.Count == 0 ? 0 : 40 + dexLines.Count * SummaryInk.Leading(dexText);
        var dexTop = height - 24 - dexHeight;

        // The HOME render in a lit card on the left; the facts on the right.
        var top = EditorPaint.DesignHeaderHeight + 18;
        var bottom = (dexLines.Count > 0 ? dexTop : height) - 18;
        // The cry chip stands under the render once the entry is read (an egg has none).
        var cry = summary is { } known && CryButton.Shows(info.Species, info.Form, info.Generation, info.Traits?.Gigantamax == true, known.IsEgg);
        var portrait = new SKRect(24, top, 280, Math.Min(bottom - (cry ? 62 : 0), top + 330));
        PaintPortrait(canvas, portrait, info.Look, accent);
        _cryChip = SKRect.Empty;
        if (cry)
        {
            var font = CryButton.Font(CryButton.TextSize);
            var chip = CryChipPaint.Layout(0, portrait.Bottom + 14, 44, font);
            chip.Offset(MathF.Round(portrait.MidX - chip.MidX), 0);
            var playing = _wavesFor == entry.Id && Environment.TickCount64 < _wavesUntil;
            CryChipPaint.Draw(canvas, chip, CryButton.Icon(playing), font, playing);
            _cryChip = new SKRect(chip.Left * unit, chip.Top * unit, chip.Right * unit, chip.Bottom * unit);
        }

        var rows = new List<(string Label, Action<float> Value)>();
        const float labelX = 304, valueX = 440;
        void Text(string label, string? value) => rows.Add((label, cy =>
            SummaryInk.Draw(canvas, SummaryInk.Fit(value ?? "None", text, width - valueX - 24), valueX, SummaryInk.Center(cy, text), text, EditorPaint.Value)));
        if (info.Species > 0) Text($"No.{info.Species:000}", DexFacts.Default.Genus(info.Species) ?? species);
        if (summary is not null)
        {
            if (summary.Types.Count > 0)
                rows.Add(("Type", cy =>
                {
                    var x = valueX;
                    foreach (var type in summary.Types)
                    {
                        TypePlates.Paint(canvas, new SKRect(x, cy - 19, x + 124, cy + 19), type);
                        x += 134;
                    }
                }));
            Text("Nature", summary.NatureName);
            Text("Ability", summary.AbilityName);
            Text("Item", summary.HeldItem > 0 ? summary.HeldItemName : "None");
            Text("OT", summary is { TrainerId: not null, Met.Ids: var ids } ? $"{summary.OriginalTrainer} · {ids.TidText}" : summary.OriginalTrainer);
            rows.Add(("Ball", cy =>
            {
                var x = valueX;
                if (_sprites.GetBall(summary.Ball) is { } ball)
                {
                    var ballImage = Services.SpriteImages.Of(ball);
                    canvas.DrawImage(ballImage, SKRect.Create(x, cy - 20, 40, 40), BoxGridRenderer.SpriteSampling);
                    x += 52;
                }
                else _sprites.WarmBall(summary.Ball, _invalidate);
                SummaryInk.Draw(canvas, SummaryInk.Fit(summary.BallName, text, width - x - 24), x, SummaryInk.Center(cy, text), text, EditorPaint.Value);
            }));
        }
        // The facts down to the held item always show: under the section tabs the rows tighten a
        // little rather than leave the item out.
        if (rows.Count >= 5) rowHeight = Math.Clamp(MathF.Floor((bottom - top) / 5f), 44f, 60f);
        var y = top;
        for (var i = 0; i < rows.Count && y + rowHeight <= bottom; i++)
        {
            using (var band = new SKPaint { Color = EditorPaint.RowBand(i % 2 == 0) }) canvas.DrawRect(new SKRect(292, y, width - 3, y + rowHeight), band);
            SummaryInk.Draw(canvas, rows[i].Label, labelX, SummaryInk.Center(y + rowHeight / 2, text), text, EditorPaint.Label);
            rows[i].Value(y + rowHeight / 2);
            y += rowHeight;
        }

        if (dexLines.Count > 0)
        {
            var card = new SKRect(24, dexTop, width - 24, height - 24);
            using (var fill = new SKPaint { Color = ColorTheme.Current.DexCard.WithAlpha(235), IsAntialias = true }) canvas.DrawRoundRect(card, 18, 18, fill);
            using (var rim = new SKPaint { Color = (accent is { } a ? PksmPaint.Mix(a, SKColors.White, 0.2f) : EditorPaint.Cyan).WithAlpha(170), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 3 })
                canvas.DrawRoundRect(SKRect.Inflate(card, -1.5f, -1.5f), 18, 18, rim);
            PaintDexEntry(canvas, SKRect.Inflate(card, -26, -20), dexLines, version, dexText);
        }
        canvas.Restore();
    }

    /// <summary>
    /// The HOME render on a card lit in the type colour; the pixel sprite stands in only when
    /// no render will come, and while it loads the card stays empty for a blink.
    /// </summary>
    private void PaintPortrait(SKCanvas canvas, SKRect card, SpriteLook look, SKColor? accent)
    {
        var glow = accent ?? EditorPaint.Cyan;
        using (var shader = SKShader.CreateRadialGradient(new SKPoint(card.MidX, card.MidY + card.Height * 0.12f), card.Width * 0.75f,
                   [PksmPaint.Mix(glow, SKColors.White, 0.1f).WithAlpha(120), PksmPaint.Mix(glow, StoragePaint.Well, 0.75f).WithAlpha(230)], SKShaderTileMode.Clamp))
        using (var fill = new SKPaint { Shader = shader, IsAntialias = true })
            canvas.DrawRoundRect(card, 22, 22, fill);
        using (var rim = new SKPaint { Color = PksmPaint.Mix(glow, SKColors.White, 0.3f).WithAlpha(200), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 3 })
            canvas.DrawRoundRect(SKRect.Inflate(card, -1.5f, -1.5f), 22, 22, rim);

        var home = _sprites.GetHome(look);
        if (home is null) _sprites.WarmHome(look, _invalidate);
        var standIn = home is null && _sprites.HomeUnavailable(look);
        var picture = home ?? (standIn ? _sprites.GetSprite(look) : null);
        if (standIn && picture is null) _sprites.Warm(look, _invalidate);
        if (picture is null) return;
        var side = Math.Min(card.Width, card.Height) - 24;
        var scale = side / Math.Max(picture.Width, picture.Height);
        var w = picture.Width * scale;
        var h = picture.Height * scale;
        var image = Services.SpriteImages.Of(picture);
        canvas.DrawImage(image, new SKRect(card.MidX - w / 2, card.MidY - h / 2, card.MidX + w / 2, card.MidY + h / 2),
            home is null ? BoxGridRenderer.SpriteSampling : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    }

    private const int DexMaxLines = 3;

    /// <summary>
    /// The Pokédex entry to show, wrapped, and its game. Only entries that fit whole in
    /// <see cref="DexMaxLines"/> lines (the game's name included) are picked; a species whose
    /// entries are all longer shows its shortest, cut at the last line.
    /// </summary>
    private (List<string> Lines, string Version) DexEntryLines(Guid entryId, int species, float size, float width)
    {
        var entries = DexFacts.Default.Entries(species);
        if (entries.Count == 0) return ([], "");
        List<string> Wrap(DexEntry fact)
        {
            var lines = SummaryInk.Wrap(fact.Text, size, width);
            var credit = SummaryInk.Width($"Pokémon {fact.Version}", size) + 16;
            // The game's name rides the last line when there is room, else it takes its own.
            if (lines.Count == 0 || SummaryInk.Width(lines[^1], size) + credit > width) lines.Add("");
            return lines;
        }
        var wrapped = entries.Select(Wrap).ToList();
        var fitting = Enumerable.Range(0, entries.Count).Where(i => wrapped[i].Count <= DexMaxLines).ToList();
        if (_factFor != entryId)
        {
            _factFor = entryId;
            _factPick = Random.Shared.Next(Math.Max(1, fitting.Count));
        }
        if (fitting.Count == 0)
        {
            var shortest = Enumerable.Range(0, entries.Count).MinBy(i => wrapped[i].Count);
            var cut = wrapped[shortest].Take(DexMaxLines).ToList();
            cut[^1] = SummaryInk.Fit(cut[^1] + " …", size, width - SummaryInk.Width($"Pokémon {entries[shortest].Version}", size) - 16);
            return (cut, entries[shortest].Version);
        }
        var pick = fitting[_factPick % fitting.Count];
        return (wrapped[pick], entries[pick].Version);
    }

    /// <summary>The entry's text in bright ink, its game's name closing the last line.</summary>
    private static void PaintDexEntry(SKCanvas canvas, SKRect area, List<string> lines, string version, float size)
    {
        var y = area.Top + size;
        foreach (var line in lines)
        {
            SummaryInk.Draw(canvas, line, area.Left, y, size, Pksm.Ink);
            y += SummaryInk.Leading(size);
        }
        SummaryInk.Draw(canvas, $"Pokémon {version}", area.Right, y - SummaryInk.Leading(size), size, EditorPaint.Cyan, align: SKTextAlign.Right);
    }
}
