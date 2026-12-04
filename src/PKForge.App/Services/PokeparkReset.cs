namespace PKForge.App.Services;

/// <summary>
/// Settings › Help › Reset the Poképark, for a park that crashes on opening: forgets the park's saved
/// life (an earlier version of the park wrote its residents, friendships, care and stories in ways
/// this one cannot open). Only the park's state goes: its options (auto-fill mode and size, drawing,
/// captions, screensaver, sky, the weather's place), its treasures, wild friends and photos stay.
/// Auto-fill brings residents again the next time the park opens.
/// </summary>
public static class PokeparkReset
{
    private static readonly string[] Forgotten =
    [
        "pkforge.pokepark.roster.v1",
        "pkforge.pokepark.residents.v1",
        "pkforge.pokepark.initialized.v2",
        "pkforge.pokepark.autofill-suppressed.v1",
        "pkforge.pokepark.social.v1",
        "pkforge.pokepark.care.v1",
        "pkforge.pokepark.daycare.v1",
        "pkforge.pokepark.friendship.v1",
        "pkforge.pokepark.chronicle.v1",
        "pkforge.pokepark.goals.v1",
        "pkforge.pokepark.dialogue-history.v1",
        "pkforge.pokepark.offline-journal.v1",
        "pkforge.pokepark.weather.reading.v1",
    ];

    /// <summary>Clears the park's saved state; false when it could not be (the log says why).</summary>
    public static bool Clear()
    {
        try
        {
            var prefs = Preferences.Default;
            var cleared = 0;
            foreach (var key in Forgotten)
            {
                if (!prefs.ContainsKey(key)) continue;
                prefs.Remove(key);
                cleared++;
            }
            AppLog.Info("pokepark", $"Player reset the park: {cleared} pieces of its saved state cleared");
            return true;
        }
        catch (Exception error)
        {
            AppLog.Error("pokepark", "The park's saved state could not be cleared", error);
            return false;
        }
    }
}
