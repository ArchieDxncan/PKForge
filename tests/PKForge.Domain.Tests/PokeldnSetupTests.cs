using System.Text.Json.Nodes;
using Xunit;

namespace PKForge.Domain.Tests;

/// <summary>pokeldn's settings file as PKForge shares it, and how ldnd.exe is found and started.</summary>
public sealed class PokeldnSetupTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "pkforge-pokeldn-" + Guid.NewGuid().ToString("N"));

    public PokeldnSetupTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void A_missing_settings_file_reads_as_nothing_chosen() =>
        Assert.Equal(PokeldnChoices.Empty, PokeldnChoices.Read(Path.Combine(_folder, "settings.json")));

    [Fact]
    public void Writing_keeps_pokeldns_other_settings()
    {
        var path = Path.Combine(_folder, "settings.json");
        File.WriteAllText(path, """{ "keys": "old", "ot": "Archie", "baud": 921600, "plugins": ["a"] }""");

        new PokeldnChoices("C:\\keys\\prod.keys", "ldnd", "", "", "2357:011E").Write(path);

        var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal("Archie", (string?)json["ot"]);
        Assert.Equal(921600, (int?)json["baud"]);
        Assert.Equal("a", (string?)json["plugins"]![0]);
        Assert.Equal(new PokeldnChoices("C:\\keys\\prod.keys", "ldnd", "", "", "2357:011E"), PokeldnChoices.Read(path));
    }

    [Fact]
    public void A_broken_settings_file_reads_as_nothing_chosen()
    {
        var path = Path.Combine(_folder, "settings.json");
        File.WriteAllText(path, "{ not json");
        Assert.Equal(PokeldnChoices.Empty, PokeldnChoices.Read(path));
    }

    [Theory]
    [InlineData("0bda:c820", "0BDA:C820")]
    [InlineData(" 2357:011e ", "2357:011E")]
    [InlineData("0BDA:C820:02", "0BDA:C820")]
    [InlineData("0BDA", "")]
    [InlineData("vid_0bda", "")]
    [InlineData(null, "")]
    public void USB_IDs_are_read_as_VID_PID(string? text, string expected) => Assert.Equal(expected, LdndSetup.NormalUsbId(text));

    [Fact]
    public void The_ldnd_folder_supplies_what_was_not_chosen()
    {
        File.WriteAllText(Path.Combine(_folder, "ldnd.exe"), "");
        var older = Directory.CreateDirectory(Path.Combine(_folder, "linux-firmware-20260101")).FullName;
        File.WriteAllText(Path.Combine(older, "WHENCE"), "");
        // Unzipped into a folder of the same name: the release is one level in.
        var newer = Directory.CreateDirectory(Path.Combine(_folder, "linux-firmware-20260810", "linux-firmware-20260810")).FullName;
        File.WriteAllText(Path.Combine(newer, "WHENCE"), "");

        var setup = LdndSetup.Of(PokeldnChoices.Empty with { LdndUsb = "2357:011e" }, _folder);

        Assert.Equal(Path.Combine(_folder, "ldnd.exe"), setup.Exe);
        Assert.Equal(newer, setup.Firmware);
        Assert.Empty(setup.Problems());
        Assert.Equal(["--usb", "2357:011E", "--firmware", "linux-firmware-20260810"], setup.Arguments());
        Assert.Equal(Path.GetDirectoryName(newer), setup.WorkingFolder);
    }

    [Fact]
    public void Each_missing_piece_is_named()
    {
        var problems = LdndSetup.Of(PokeldnChoices.Empty, _folder).Problems();

        Assert.Equal(3, problems.Count);
        Assert.Contains(problems, p => p.Contains("ldnd.exe", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("linux-firmware", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("adapter", StringComparison.Ordinal));
    }

    [Fact]
    public void A_firmware_folder_without_WHENCE_is_not_a_release()
    {
        var wrong = Directory.CreateDirectory(Path.Combine(_folder, "firmware")).FullName;
        var setup = new LdndSetup(null, wrong, "2357:011E");
        Assert.Contains(setup.Problems(), p => p.Contains("WHENCE", StringComparison.Ordinal));
    }

    [Fact]
    public void A_packed_firmware_zip_is_noticed()
    {
        File.WriteAllText(Path.Combine(_folder, "linux-firmware-20260810.zip"), "");
        Assert.NotNull(LdndSetup.PackedFirmware(_folder));
        Assert.Null(LdndSetup.FindFirmware(_folder));
    }
}

/// <summary>FireRed/LeafGreen Switch saves through pokeldn's Mystery Gift host.</summary>
public sealed class PokeldnSavesTests
{
    [Fact]
    public void A_backup_names_the_game_both_ways_and_keeps_a_cut_short_one()
    {
        var args = PokeldnSaves.Backup(SwitchGbaGame.LeafGreen, "prod.keys", "new.sav", "partial");

        Assert.Equal(["--run", "bin/frlg_mg_host.py", "--live"], args.Take(3));
        Assert.Equal("leafgreen", After(args, "--version"));
        Assert.Equal("leafgreen", After(args, "--expect-console"));
        Assert.Equal("prod.keys", After(args, "--keys"));
        Assert.Equal("new.sav", After(args, "--save-backup"));
        Assert.Equal("partial", After(args, "--save-resume-dir"));
    }

    [Fact]
    public void A_restore_sends_the_one_file()
    {
        var args = PokeldnSaves.Restore(SwitchGbaGame.FireRed, "prod.keys", "FireRed (Switch).sav");
        Assert.Equal("FireRed (Switch).sav", After(args, "--save-restore"));
        Assert.DoesNotContain("--save-backup", args);
    }

    [Fact]
    public void Without_keys_nothing_runs() =>
        Assert.Throws<ArgumentException>(() => PokeldnSaves.Backup(SwitchGbaGame.FireRed, "", "a", "b"));

    [Fact]
    public void Each_game_has_its_own_file()
    {
        Assert.Equal(SwitchGbaGame.FireRed, PokeldnSaves.GameOf(Path.Combine("x", "FireRed (Switch).sav")));
        Assert.Equal(SwitchGbaGame.LeafGreen, PokeldnSaves.GameOf("leafgreen (switch).sav"));
        Assert.Null(PokeldnSaves.GameOf("FireRed.sav"));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(124, true)]
    [InlineData(130, true)]
    public void Exit_codes_say_whether_it_worked(int exit, bool failed) => Assert.Equal(failed, PokeldnSaves.Failure(exit) is not null);

    private static string After(IReadOnlyList<string> args, string flag) => args[args.ToList().IndexOf(flag) + 1];
}

public sealed class PokeldnReceivedFolderTests
{
    [Fact]
    public void The_received_folder_is_the_settings_one_else_in_documents()
    {
        var home = Path.Combine(Path.GetTempPath(), "pkforge-received-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        try
        {
            var settings = Path.Combine(home, "settings.json");
            Assert.Equal(Path.Combine(home, "pokeldn", "Received"), PokeldnChoices.ReceivedFolder(settings, home));
            Directory.CreateDirectory(Path.Combine(home, "Documents"));
            Assert.Equal(Path.Combine(home, "Documents", "pokeldn", "Received"), PokeldnChoices.ReceivedFolder(settings, home));
            File.WriteAllText(settings, """{"received": "~/Trades/In"}""");
            Assert.Equal(Path.Combine(home, "Trades/In"), PokeldnChoices.ReceivedFolder(settings, home));
            File.WriteAllText(settings, """{"received": "D:\\Mons"}""");
            Assert.Equal("D:\\Mons", PokeldnChoices.ReceivedFolder(settings, home));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }
    [Fact]
    public void The_bank_folder_is_in_documents_whatever_the_settings_say()
    {
        var home = Path.Combine(Path.GetTempPath(), "pkforge-bank-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        try
        {
            Assert.Equal(Path.Combine(home, "pokeldn", "Bank"), PokeldnChoices.BankFolder(home));
            Directory.CreateDirectory(Path.Combine(home, "Documents"));
            Assert.Equal(Path.Combine(home, "Documents", "pokeldn", "Bank"), PokeldnChoices.BankFolder(home));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }
}
