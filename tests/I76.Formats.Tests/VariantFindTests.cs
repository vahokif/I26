using I76.Formats.Shell;
using Xunit;

namespace I76.Formats.Tests;

/// <summary>
/// Reconfigure opens on the car the player is in: its file (the server's or the launch's) back to the list's model and
/// variant. It used to open on the model's first variant whatever the player drove.
/// </summary>
public class VariantFindTests
{
    private static readonly string[] Stems = ["vppirna", "vd", "vdillo", "vcgcour"];
    private static readonly int[] Counts = [3, 2, 4, 5];

    [Theory]
    [InlineData("vcgcour2.vcf", 3, 2)]
    [InlineData("VCGCOUR5.VCF", 3, 5)]          // any case, and a saved variant past the stock ones
    [InlineData("vdillo3.vcf", 2, 3)]            // the longest stem: not vd's "illo3"
    [InlineData("vd2.vcf", 1, 2)]
    [InlineData("addon/vppirna1.vcf", 0, 1)]
    public void A_car_file_is_its_model_and_variant(string file, int model, int variant) =>
        Assert.Equal((model, variant), VariantFiles.Find(Stems, Counts, file));

    [Theory]
    [InlineData("vcgcour6.vcf")]                 // past the model's variants
    [InlineData("vcgcour0.vcf")]
    [InlineData("vcgcour.vcf")]
    [InlineData("vcgcour2.vsf")]
    [InlineData("zzcar1.vcf")]
    [InlineData("")]
    [InlineData("vcgcour99999999999.vcf")]
    public void Anything_else_is_none(string file) => Assert.Null(VariantFiles.Find(Stems, Counts, file));

    /// <summary>#258: a player's own variant is served in a network game under a name of the server's; the car is found by its file, else by the next name.</summary>
    [Fact]
    public void AServedVariantIsFoundByItsContent()
    {
        string[] stems = ["vppirna", "vsedan"];
        int[] counts = [2, 3];
        var files = new Dictionary<string, byte[]>
        {
            ["vppirna1.vcf"] = [1], ["vppirna2.vcf"] = [2], ["vsedan1.vcf"] = [3], ["vsedan2.vcf"] = [4], ["vsedan3.vcf"] = [5],
            ["n01234567vsedan.vcf"] = [5], ["n89abcdefvsedan.vcf"] = [9],
        };
        byte[]? Read(string f) => files.GetValueOrDefault(f);
        Assert.Equal((1, 3), VariantFiles.FindFirst(stems, counts, [null, "n01234567vsedan.vcf", "vppirna1.vcf"], Read));
        Assert.Equal((1, 2), VariantFiles.FindFirst(stems, counts, ["n89abcdefvsedan.vcf", "vsedan2.vcf"], Read));       // changed by the server: the file it was joined with
        Assert.Equal((0, 2), VariantFiles.FindFirst(stems, counts, ["vppirna2.vcf", "n01234567vsedan.vcf"], Read));
        Assert.Null(VariantFiles.FindFirst(stems, counts, ["", null, "nothing"], Read));
    }

    /// <summary>#255: two stock cars of one name (Skeeter's Van, the Army Chopper) are told apart in the list.</summary>
    [Fact]
    public void ASecondStockVariantOfTheSameNameIsNumbered()
    {
        Assert.Equal("Skeeter's Van", VariantFiles.ListedName([], "Skeeter's Van"));
        Assert.Equal("Skeeter's Van (2)", VariantFiles.ListedName(["Skeeter's Van"], "Skeeter's Van"));
        Assert.Equal("Skeeter's Van (3)", VariantFiles.ListedName(["Skeeter's Van", "Skeeter's Van (2)"], "Skeeter's Van"));
    }
}
