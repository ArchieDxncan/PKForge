using PKForge.Engine.Cobblemon;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests.Cobblemon;

/// <summary>Forms between Cobblemon and the games: by name, whatever number each gives them, and kept
/// through formats (and a Cobblemon) that cannot hold them.</summary>
public sealed class CobblemonFormTests
{
    private static PK9 Mon(Species species, byte form = 0, uint ec = 0x1234ABCD)
    {
        var pk = new PK9 { Species = (ushort)species, Form = form, CurrentLevel = 30, Version = GameVersion.SL, OriginalTrainerName = "MiniDuncan", Language = 2, Move1 = 33, Ball = 4 };
        pk.EncryptionConstant = ec;
        pk.PID = ec ^ 0x5A5A5A5A;
        pk.ResetPartyStats();
        pk.RefreshChecksum();
        return pk;
    }

    private static SAVCobblemon Cobblemon() => new(new CobblemonPack { Kind = CobblemonPackKind.Legacy, Files = [] });

    [Theory]
    [InlineData(Species.Genesect, "douse", 1)]
    [InlineData(Species.Genesect, "shock", 2)]
    [InlineData(Species.Genesect, "burn", 3)]
    [InlineData(Species.Genesect, "chill", 4)]
    [InlineData(Species.Unown, "exclamation", 26)]
    [InlineData(Species.Unown, "question", 27)]
    [InlineData(Species.Unown, "b", 1)]
    [InlineData(Species.Pumpkaboo, "super", 3)]
    [InlineData(Species.Gourgeist, "super", 3)]
    [InlineData(Species.Vivillon, "icysnow", 0)]
    [InlineData(Species.Vivillon, "meadow", 6)]
    [InlineData(Species.Minior, "green", 10)]
    public void Forms_named_differently_map_both_ways(Species species, string formId, byte form)
    {
        if (form != 0) Assert.Equal(form, CobblemonTables.Form((ushort)species, formId));
        Assert.Equal(formId, CobblemonTables.FormId((ushort)species, form));
        var back = CobblemonConverter.ToPkm(CobblemonConverter.ToCobblemon(Mon(species, form), null))!;
        Assert.Equal(form, back.Form);
    }

    [Fact]
    public void A_Meteor_Minior_keeps_its_colour()
    {
        for (byte form = 0; form < 7; form++)
        {
            var mon = CobblemonConverter.ToCobblemon(Mon(Species.Minior, form), null);
            Assert.Equal("meteor", mon.GetString("FormId"));
            Assert.Equal(form, CobblemonConverter.ToPkm(mon)!.Form);
        }
    }

    [Fact]
    public void A_form_Cobblemon_lacks_survives_Cobblemon_saving_the_base_form()
    {
        // An Original Cap Pikachu: Cobblemon has no caps, shows a plain Pikachu and saves "normal".
        var mon = CobblemonConverter.ToCobblemon(Mon(Species.Pikachu, 1), null);
        mon.SetString("FormId", "normal");
        Assert.Equal(1, CobblemonConverter.ToPkm(mon)!.Form);
        // A Scatterbug's pattern too.
        var bug = CobblemonConverter.ToCobblemon(Mon(Species.Scatterbug, 12, 0x2222), null);
        bug.SetString("FormId", "normal");
        Assert.Equal(12, CobblemonConverter.ToPkm(bug)!.Form);
    }

    [Fact]
    public void A_Rock_Star_Pikachu_from_Cobblemon_is_a_Rock_Star_in_Omega_Ruby()
    {
        var mon = CobblemonConverter.ToCobblemon(Mon(Species.Pikachu, 0, 0x7777), null);
        mon.SetString("FormId", "rockstar");
        var pk9 = CobblemonConverter.ToPkm(mon)!;
        Assert.Equal(0, pk9.Form); // Scarlet and Violet's numbering has no Rock Star: never Original Cap.
        var oras = CrossFormatConverter.Convert(pk9, new SAV6AO(), out _)!.Entity;
        Assert.Equal("Rock Star", CarriedForms.Name(25, oras.Form, EntityContext.Gen6));
        // And back into Cobblemon as one, as the cosplay add-on saves it.
        var again = CobblemonConverter.ToCobblemon(pk9, null);
        Assert.Equal("rockstar", again.GetString("FormId"));
        Assert.Contains(again.GetList("Features")!.Items.OfType<NbtCompound>(), f => f.GetString("cosplay") == "rock_star");
    }

    [Fact]
    public void A_Rock_Star_Pikachu_from_Omega_Ruby_is_a_Rock_Star_in_Cobblemon_and_back()
    {
        var pk6 = new PK6 { Species = 25, Form = 1, CurrentLevel = 20, Version = GameVersion.AS, OriginalTrainerName = "Archie", Move1 = 84, Language = 2, PID = 0x13572468, EncryptionConstant = 0x24681357 };
        pk6.RefreshChecksum();
        var cobblemon = Cobblemon();
        var arrived = CrossFormatConverter.Convert(pk6, cobblemon, out _)!.Entity;
        Assert.Equal(0, arrived.Form); // Not an Original Cap.
        Assert.Equal("rockstar", CobblemonConverter.ToCobblemon(arrived, null).GetString("FormId"));
        var home = CrossFormatConverter.Convert(arrived, new SAV6AO(), out _)!.Entity;
        Assert.Equal(1, home.Form);
        // In Scarlet it is a plain Pikachu, never a cap.
        Assert.Equal(0, CrossFormatConverter.Convert(pk6, new SAV9SV(), out _)!.Entity.Form);
    }

    [Fact]
    public void An_Original_Cap_is_never_made_a_Rock_Star_and_comes_back_a_cap()
    {
        var cap = Mon(Species.Pikachu, 1, 0x9999);
        var oras = CrossFormatConverter.Convert(cap, new SAV6AO(), out _)!.Entity;
        Assert.Equal(0, oras.Form);
        Assert.Equal(1, CrossFormatConverter.Convert(oras, new SAV9SV(), out _)!.Entity.Form);
    }

    [Fact]
    public void Cobblemon_takes_Pokemon_Scarlet_and_Violet_do_not_have()
    {
        var pidgey = new PK7 { Species = (ushort)Species.Pidgey, CurrentLevel = 20, Version = GameVersion.US, OriginalTrainerName = "Archie", Language = 2, Move1 = 216, Move2 = 16, Ability = 51, PID = 0x10203040, EncryptionConstant = 0x50607080 };
        pidgey.RefreshChecksum();
        var arrived = CrossFormatConverter.Convert(pidgey, Cobblemon(), out var refusal);
        Assert.Null(refusal);
        Assert.Equal((ushort)Species.Pidgey, arrived!.Entity.Species);
        Assert.Equal(216, arrived.Entity.Move1); // Return: gone from Scarlet and Violet, not from Cobblemon.
        var furfrou = new PK6 { Species = (ushort)Species.Furfrou, Form = 1, CurrentLevel = 20, Version = GameVersion.X, OriginalTrainerName = "Archie", Language = 2, Move1 = 33, PID = 0x11, EncryptionConstant = 0x22 };
        furfrou.RefreshChecksum();
        Assert.NotNull(CrossFormatConverter.Convert(furfrou, Cobblemon(), out _));
        // Scarlet and Violet themselves still refuse it: their own table is untouched.
        Assert.Null(CrossFormatConverter.Convert(pidgey, new SAV9SV(), out var refused));
        Assert.NotNull(refused);
        Assert.False(PersonalTable.SV[(ushort)Species.Pidgey, 0].IsPresentInGame);
    }
}
