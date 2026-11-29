using PKForge.App.Views;
using PKForge.Domain;

namespace PKForge.App.Services;

/// <summary>
/// Which storage screens the app opens: the HOME-style paired screen (<see cref="PairedBoxPage"/>,
/// Bank on the left, the game or HOME on the right), or the classic screens as the original design
/// built them (the game's box screen, the Bank screen). HOME-style is the default; the setting is
/// in Settings › Look and feel. The classic screens are kept whole either way: the paired screen
/// opens them for the game's tools, the editor and the Bank's organizer.
/// </summary>
public static class StorageScreens
{
    private const string Key = "storage.screens.classic";

    /// <summary>True when the player chose the classic screens.</summary>
    public static bool Classic
    {
        get => Preferences.Default.Get(Key, false);
        set => Preferences.Default.Set(Key, value);
    }

    public static string Name => Classic ? "Classic" : "HOME-style";

    /// <summary>Opens Home's save picker's game once more (from the paired screen's Change game);
    /// set by Home, which knows how a save is opened (editions, the emulated-storage warning).</summary>
    public static Func<DetectedSave, Task<bool>>? OpenGame { get; set; }

    /// <summary>The screen a freshly opened game shows.</summary>
    public static Page GamePage(IServiceProvider services) =>
        Classic ? services.GetRequiredService<BoxBrowserPage>() : PairedBoxPage.ForGame(services);

    /// <summary>The screen the Bank card opens.</summary>
    public static Page BankPage(IServiceProvider services) =>
        Classic ? services.GetRequiredService<Views.BankPage>() : PairedBoxPage.ForBank(services);

    /// <summary>The screen Browse HOME opens.</summary>
    public static Page HomePage(IServiceProvider services) =>
        Classic ? Views.BankPage.ForHome(services) : PairedBoxPage.ForHome(services);
}
