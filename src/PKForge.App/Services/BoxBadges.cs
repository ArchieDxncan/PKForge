namespace PKForge.App.Services;

/// <summary>
/// Which small badges the storage boxes draw on a Pokémon. The held-item badge can be turned off
/// (Settings › Look and feel) for a cleaner box; it is on by default, as it always was.
/// </summary>
public static class BoxBadges
{
    private const string HeldItemsKey = "boxes.badge.helditem";
    private const string HomeSyncKey = "boxes.badge.homesync";

    /// <summary>True when game and Bank boxes show the HOME sync badge on Pokémon linked to HOME
    /// (HOME's own boxes always do). Off by default.</summary>
    public static bool HomeSync
    {
        get => Preferences.Default.Get(HomeSyncKey, false);
        set => Preferences.Default.Set(HomeSyncKey, value);
    }

    /// <summary>True when a Pokémon holding an item shows the item badge.</summary>
    public static bool HeldItems
    {
        get => Preferences.Default.Get(HeldItemsKey, true);
        set => Preferences.Default.Set(HeldItemsKey, value);
    }
}
