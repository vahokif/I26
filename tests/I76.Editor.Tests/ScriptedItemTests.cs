using I76.Editor.Objects;
using Xunit;

namespace I76.Editor.Tests;

/// <summary>What the palette says a Scripted item does in a melee map: the original's AI drives the vehicles there, a gate needs a script.</summary>
public class ScriptedItemTests
{
    private static CatalogueItem Item(string name, uint type, string def) =>
        new() { Name = name, Type = type, Definition = def, Category = ObjectCatalogue.Classify(name, type, def.EndsWith(".vcf"), 5, 5)!.Value };

    [Fact]
    public void VehiclesAttackInASinglePlayerMeleeAndStandOnline()
    {
        var car = Item("vcpolic1", 1, "vcpolic1.vcf");
        var ufo = Item("vxufo1", 9, "vxufo1.vcf");
        var gun = Item("vxturr1", 8, "vxturr1.vcf");
        var gate = Item("agate1", 7, "agate1.sdf");
        var barn = Item("bhbarn1", 2, "bhbarn1.sdf");
        Assert.All(new[] { car, ufo, gun, gate }, i => Assert.Equal(ObjectCategory.Scripted, i.Category));
        Assert.Contains("attacks the player", car.MeleeNote);
        Assert.Contains("attacks the player", ufo.MeleeNote);
        Assert.Contains("fires at the player", gun.MeleeNote);
        Assert.Contains("online", gun.MeleeNote);
        Assert.Contains("mission script", gate.MeleeNote);
        Assert.Null(barn.MeleeNote);
        Assert.Contains(car.MeleeNote!, car.Tooltip());
    }
}
