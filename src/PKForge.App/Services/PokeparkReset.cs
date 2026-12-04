namespace PKForge.App.Services;

/// <summary>
/// Once per install: forgets the Poképark's saved life from before the park went back to upstream's.
/// Our own park wrote its residents, friendships, care and stories in ways upstream's park cannot
/// open, and opening the park then crashed. Only the park's state goes: its options (auto-fill mode
/// and size, drawing, captions, screensaver, sky, the weather's place), its treasures, wild friends
/// and photos stay. Auto-fill brings residents again the next time the park opens.
/// </summary>
public static class PokeparkReset
{
    private const string DoneKey = "pkforge.pokepark.reset-upstream.v1";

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

    /// <summary>Clears the old park state the first time this version starts; does nothing after that.</summary>
    public static void RunOnce()
    {
        try
        {
            var prefs = Preferences.Default;
            if (prefs.Get(DoneKey, false)) return;
            var cleared = 0;
            foreach (var key in Forgotten)
            {
                if (!prefs.ContainsKey(key)) continue;
                prefs.Remove(key);
                cleared++;
            }
            prefs.Set(DoneKey, true);
            if (cleared > 0) AppLog.Info("pokepark", $"Cleared {cleared} pieces of the old park's saved state");
        }
        catch (Exception error)
        {
            AppLog.Error("pokepark", "The old park's saved state could not be cleared", error);
        }
    }
}
