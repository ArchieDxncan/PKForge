using PKForge.App.Services;
using PKForge.App.Theme;
using PKForge.App.ViewModels;
using PKForge.Domain;

namespace PKForge.App.Views;

/// <summary>Home's ways to the National Pokédex and the achievements: two buttons above the shelf,
/// the achievements' with how many are earned. Up from the shelf reaches them; Left and Right pick.</summary>
public sealed partial class HomePage
{
    private Border _achievementsButton = null!;
    private Label _achievementsCount = null!;
    private Border _pokedexButton = null!;
    private bool _pokedexFocused;

    private Border BuildPokedexButton()
    {
        _pokedexButton = Kit.Tab("Pokédex");
        _pokedexButton.Content = new HorizontalStackLayout
        {
            Spacing = 8,
            Children =
            {
                PksmIcons.Icon("pokedex", 22, PksmIcons.Ink),
                new Label
                {
                    Text = "Pokédex", FontFamily = DsChrome.PixelFont, FontSize = UiTokens.TextLabel,
                    TextColor = UiTokens.Ink0, VerticalOptions = LayoutOptions.Center,
                },
            },
        };
        _pokedexButton.Padding = new Thickness(10, 1, 12, 1);
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => _ = ShowPokedexAsync();
        _pokedexButton.GestureRecognizers.Add(tap);
        return _pokedexButton;
    }

    /// <summary>Moves the pad between the Pokédex and Achievements buttons.</summary>
    private void FocusHeader(bool pokedex)
    {
        _pokedexFocused = pokedex;
        Kit.SetTab(_pokedexButton, pokedex);
        Kit.SetTab(_achievementsButton, !pokedex);
        _achievementsCount.TextColor = pokedex ? UiTokens.InkSoft : UiTokens.Ink0;
    }

    private void OpenHeaderSelection() => _ = _pokedexFocused ? ShowPokedexAsync() : ShowAchievementsAsync();

    private bool _pokedexOpen;

    /// <summary>The National Pokédex: every species any of your games ever saw or caught.</summary>
    private async Task ShowPokedexAsync()
    {
        if (_pokedexOpen) return;
        var services = IPlatformApplication.Current?.Services;
        if (services?.GetService<BoxBrowserViewModel>() is not { } boxes || services.GetService<IGameDataService>() is not { } data
            || services.GetService<ISpriteService>() is not { } sprites) return;
        _pokedexOpen = true;
        try { await DexModesPage.ShowAsync(_hostGrid, boxes, data, sprites, national: true); }
        finally { _pokedexOpen = false; }
    }

    private Border BuildAchievementsButton()
    {
        Label Text(string text, Color color) => new()
        {
            Text = text, FontFamily = DsChrome.PixelFont, FontSize = UiTokens.TextLabel,
            TextColor = color, VerticalOptions = LayoutOptions.Center,
        };
        _achievementsCount = Text("", UiTokens.InkSoft);
        _achievementsButton = Kit.Tab("Achievements");
        _achievementsButton.Content = new HorizontalStackLayout
        {
            Spacing = 8,
            Children = { PksmIcons.Icon("achievements", 22, PksmIcons.Ink), Text("Achievements", UiTokens.Ink0), _achievementsCount },
        };
        // No taller than the Filter button: on a 20:9 phone the shelf needs every line.
        _achievementsButton.Padding = new Thickness(10, 1, 12, 1);
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => _ = ShowAchievementsAsync();
        _achievementsButton.GestureRecognizers.Add(tap);
        return _achievementsButton;
    }

    private void FocusAchievements(bool on)
    {
        _zone = on ? 2 : 0;
        _pokedexFocused = false;
        Kit.SetTab(_pokedexButton, false);
        Kit.SetTab(_achievementsButton, on);
        _achievementsCount.TextColor = on ? UiTokens.Ink0 : UiTokens.InkSoft;
        if (on) AchievementsScreen.Prewarm(); // the page opens on its stamps
    }

    private bool _achievementsOpen;

    private async Task ShowAchievementsAsync()
    {
        if (_achievementsOpen) return;
        _achievementsOpen = true;
        try { await AchievementsScreen.ShowAsync(_hostGrid); }
        finally { _achievementsOpen = false; }
    }

    /// <summary>Reads the book off the UI thread: Home's first frame never waits for it.</summary>
    private void CountAchievements() => _ = Task.Run(() =>
    {
        try
        {
            var text = AchievementsScreen.Count();
            MainThread.BeginInvokeOnMainThread(() => _achievementsCount.Text = text);
        }
        catch (Exception error) { AppLog.Warn("achievements", $"The count could not be read: {error.Message}"); }
    });
}
