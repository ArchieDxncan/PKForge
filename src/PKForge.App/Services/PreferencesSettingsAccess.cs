using System.Globalization;
using PKForge.Domain;
using PKForge.Infrastructure;

namespace PKForge.App.Services;

/// <summary>PKForge's stored settings (MAUI Preferences), read and written with their types, for the settings sync.</summary>
public sealed class PreferencesSettingsAccess : ISettingsAccess
{
    public IReadOnlyList<PreferenceValue> Read() => AppDataTransfer.ReadPreferences();

    public void Write(SettingChange change)
    {
        if (change.Value is null)
        {
            Preferences.Default.Remove(change.Key);
            return;
        }
        var value = change.Value;
        switch (change.Type)
        {
            case "bool": Preferences.Default.Set(change.Key, value is "true" or "True"); break;
            case "int" when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number): Preferences.Default.Set(change.Key, number); break;
            case "long" when long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var big): Preferences.Default.Set(change.Key, big); break;
            case "float" when float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var real): Preferences.Default.Set(change.Key, real); break;
            default: Preferences.Default.Set(change.Key, value); break;
        }
    }
}
