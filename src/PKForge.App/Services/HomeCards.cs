namespace PKForge.App.Services;

/// <summary>Which of Home's cards show. Dex Autopilot and Events can be hidden (Settings › Look and
/// feel); they show by default.</summary>
public static class HomeCards
{
    private const string HideExtrasKey = "home.cards.hide-extras";

    /// <summary>True when Dex Autopilot and Events are hidden from Home. Off by default.</summary>
    public static bool HideExtras
    {
        get => Preferences.Default.Get(HideExtrasKey, false);
        set => Preferences.Default.Set(HideExtrasKey, value);
    }
}
