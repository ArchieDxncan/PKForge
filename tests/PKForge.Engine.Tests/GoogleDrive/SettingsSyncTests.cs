using PKForge.Domain;
using PKForge.Infrastructure;
using PKForge.Infrastructure.GoogleDrive;
using Xunit;

namespace PKForge.Engine.Tests.GoogleDrive;

/// <summary>Settings kept in step between PCs through Drive, key by key.</summary>
public sealed class SettingsSyncTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pkforge-settings-").FullName;
    private readonly FakeGoogle _google = new();
    private readonly HttpClient _http;

    public SettingsSyncTests() => _http = new HttpClient(_google);

    public void Dispose()
    {
        _http.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>Preferences as Windows keeps them: text, read back with an inferred type.</summary>
    private sealed class MemorySettings : ISettingsAccess
    {
        public Dictionary<string, (string Type, string Value)> Values { get; } = new(StringComparer.Ordinal);

        public IReadOnlyList<PreferenceValue> Read() => [.. Values.Select(p => new PreferenceValue(p.Key, p.Value.Type, p.Value.Value))];

        public void Write(SettingChange change)
        {
            if (change.Value is null) Values.Remove(change.Key);
            else Values[change.Key] = (change.Type, change.Value);
        }

        public string? this[string key]
        {
            get => Values.TryGetValue(key, out var v) ? v.Value : null;
            set { if (value is null) Values.Remove(key); else Values[key] = ("string", value); }
        }
    }

    private sealed class Pc(string root, string name)
    {
        public MemorySettings Settings { get; } = new();
        public DateTimeOffset Now { get; set; } = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        private MirrorState? _state;

        public async Task<MirrorReport> SyncAsync(GoogleDriveTreeAccess drive, string tree)
        {
            var source = new SettingsMirrorSource(Settings, Path.Combine(root, name, "settings-ledger.json"), () => Now);
            var (report, state) = await FolderMirrorSync.SyncAsync(drive, tree, [source], _state, Now);
            Assert.Null(report.Error);
            _state = state;
            return report;
        }
    }

    private GoogleDriveTreeAccess Drive() => new(_http, (force, _) => Task.FromResult(_google.ValidToken));

    [Fact]
    public async Task A_new_PC_takes_the_clouds_settings_then_changes_meet_key_by_key()
    {
        var tree = await Drive().EnsureFolderAsync();
        var first = new Pc(_root, "first");
        first.Settings["color_theme"] = "red";
        first.Settings["ui_scale"] = "2"; // this PC's screen: never travels
        Assert.Equal(1, (await first.SyncAsync(Drive(), tree)).Pushed);
        Assert.DoesNotContain("ui_scale", System.Text.Encoding.UTF8.GetString(_google.At(tree, SettingsSync.FolderPath)!.Bytes));

        // A new PC with its own defaults: the cloud's theme wins, its own extra setting goes up.
        var second = new Pc(_root, "second");
        second.Settings["color_theme"] = "blue";
        second.Settings["cries_volume"] = "40";
        second.Settings["ui_scale"] = "1";
        await second.SyncAsync(Drive(), tree);
        Assert.Equal("red", second.Settings["color_theme"]);
        Assert.Equal("1", second.Settings["ui_scale"]);
        await first.SyncAsync(Drive(), tree);
        Assert.Equal("40", first.Settings["cries_volume"]);
        Assert.Equal("2", first.Settings["ui_scale"]);

        // Each PC changes a different setting, and one is removed: both changes land on both.
        first.Now = second.Now = first.Now.AddMinutes(5);
        first.Settings["color_theme"] = "green";
        second.Settings["sfx.volume"] = "10";
        second.Settings["cries_volume"] = null;
        await first.SyncAsync(Drive(), tree);
        await second.SyncAsync(Drive(), tree);
        await first.SyncAsync(Drive(), tree);
        foreach (var pc in new[] { first, second })
        {
            Assert.Equal("green", pc.Settings["color_theme"]);
            Assert.Equal("10", pc.Settings["sfx.volume"]);
            Assert.Null(pc.Settings["cries_volume"]);
        }

        // The same setting changed on both: the later change wins on both, no conflict copy.
        first.Now = first.Now.AddMinutes(1);
        first.Settings["color_theme"] = "pink";
        second.Now = first.Now.AddMinutes(1);
        second.Settings["color_theme"] = "teal";
        await first.SyncAsync(Drive(), tree);
        var report = await second.SyncAsync(Drive(), tree);
        Assert.Empty(report.Conflicts);
        await first.SyncAsync(Drive(), tree);
        Assert.Equal("teal", first.Settings["color_theme"]);
        Assert.Equal("teal", second.Settings["color_theme"]);
        Assert.DoesNotContain(_google.Items, i => i.Name.Contains("conflict", StringComparison.Ordinal));

        // Nothing changed: nothing goes either way.
        var quiet = await second.SyncAsync(Drive(), tree);
        Assert.Equal(0, quiet.Pushed + quiet.Pulled);
    }

    [Fact]
    public void Device_settings_stay_on_their_device()
    {
        Assert.True(SettingsSync.IsSynced("color_theme"));
        Assert.True(SettingsSync.IsSynced("pkforge.pokepark.residents.v1"));
        foreach (var key in new[] { "ui_scale", "watched_emulator_roots", "scan_cache_v9", "google-drive.folder", "pkforge-folder.tree",
                     "pkforge.achievements.device", "pkforge.protection.abc", "romhack_flagged_ABC", "music_place_Home", "windows.fullscreen" })
            Assert.False(SettingsSync.IsSynced(key), key);
    }

    [Fact]
    public void Text_read_back_as_another_type_is_no_change()
    {
        var ledger = SettingsSync.Stamp(null, [new PreferenceValue("trainer", "string", "123")], 50);
        Assert.Equal(0, ledger["trainer"].ChangedMs);
        var again = SettingsSync.Stamp(ledger, [new PreferenceValue("trainer", "int", "123")], 99);
        Assert.Equal(new SyncedSetting("string", "123", 0), again["trainer"]);
        Assert.Null(SettingsSync.Parse("nope"u8.ToArray()));
    }
}
