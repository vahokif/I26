using I76.Formats.Bwd2;

namespace I76.Formats.Festive;

/// <summary>
/// The Christmas extras (docs/hidden-content.md §7): Santa's sleigh, a car, two weapons, the Present Dropper and the Snowball Cannon with its turret, and a special, Reindeer Dust (I76.Sim's Specials and VehicleStep). Like
/// the restored cut weapons (<see cref="CutWeapons"/>) their files are made in memory, from a shipped donor's where one gives
/// the numbers and from code for everything seen or heard, and served by <see cref="Vfs.AssetVfs"/> under their own names;
/// nothing is written to an install, and a donor the install lacks makes nothing. They are offered only while the extras are unlocked: the menus and
/// a game's host decide that (never the simulation), with <see cref="InSeason"/> for the date.
/// </summary>
public static partial class Christmas
{
    /// <summary>The made files by name, each from the install's files <c>read</c> finds (null without its donor).</summary>
    public static readonly IReadOnlyDictionary<string, Func<Func<string, byte[]?>, byte[]?>> Builders;

    /// <summary>
    /// The made files a listing of the install's names shows: the weapons and the paint, which the parts database reads. The car's own files
    /// open by name only, so nothing that walks the install's cars or models (the A.I.'s, the editor's lists) meets the sleigh.
    /// </summary>
    public static readonly IReadOnlyList<string> Listed;

    static Christmas()
    {
        var b = new Dictionary<string, Func<Func<string, byte[]?>, byte[]?>>(StringComparer.OrdinalIgnoreCase)
        {
            [PresentDropper] = BuildPresentDropper,
            [SnowballCannon] = read => BuildSnowballCannon(read, turret: false),
            [SnowballTurret] = read => BuildSnowballCannon(read, turret: true),
            [GiftBurst] = read => EffectFrom(read, "xmine1.xdf", splash: true),
            [SnowPuff] = read => EffectFrom(read, "xmine1.xdf", splash: false),
            [SleighVdf] = BuildSleighVdf,
            [SleighVtf] = BuildSleighVtf,
            [SleighBells] = _ => Sounds.Bells(),
            [Jingle] = _ => Sounds.Jingle(),
            [SnowThud] = _ => Sounds.Thud(),
        };
        for (int i = 0; i < Variants.Length; i++) { int n = i; b[$"{SleighStem}{n + 1}.vcf"] = read => BuildSleighVcf(read, n); }
        foreach (var (name, make) in Models()) b[name + ".geo"] = _ => make().ToGeo(name);
        Builders = b;
        Listed = [PresentDropper, SnowballCannon, SnowballTurret, SleighVtf];
    }

    /// <summary>The sleigh's car files count as stock ones (its variants 1..n), though no archive has them.</summary>
    public static bool IsStockCar(string name) => name.StartsWith(SleighStem, StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase) && Builders.ContainsKey(name);

    /// <summary>Whether a weapon's file (with or without .gdf) is one of the Christmas ones.</summary>
    public static bool IsWeapon(string? gdf)
    {
        if (string.IsNullOrEmpty(gdf)) return false;
        var f = gdf.EndsWith(".gdf", StringComparison.OrdinalIgnoreCase) ? gdf : gdf + ".gdf";
        return f.Equals(PresentDropper, StringComparison.OrdinalIgnoreCase) || f.Equals(SnowballCannon, StringComparison.OrdinalIgnoreCase)
            || f.Equals(SnowballTurret, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a model's stem is the sleigh's.</summary>
    public static bool IsCar(string? stem) => SleighStem.Equals(stem, StringComparison.OrdinalIgnoreCase);

    /// <summary>The extras come out by themselves from 20 December to 6 January (the local date, given by the menus or a host's setup).</summary>
    public static bool InSeason(DateTime day) => day is { Month: 12, Day: >= 20 } or { Month: 1, Day: <= 6 };

    /// <summary>Whether they are out: forced one way (a test's), else typed for or in season.</summary>
    public static bool Unlocked(bool? forced, bool typed, DateTime now) => forced ?? (typed || InSeason(now));

    /// <summary>The environment variable that forces them out (1) or away (0), for tests and captures; anything else leaves it to the rule.</summary>
    public const string ForceVariable = "I76_CHRISTMAS";

    public static bool? ForcedBy(string? value) => value switch { "1" => true, "0" => false, _ => null };

    /// <summary>
    /// Whether a map's ground is snow, by its own data: WDEF's ground texture, whose name says its kind (letters 6-7: sw snow, sr snow on
    /// rock), or the 8-bit data's twin of the snow, tt08. A community map on the game's snow is one too.
    /// </summary>
    public static bool IsSnowGround(string? ground) =>
        Vegetation.Biomes.FamilyKind(ground) is "sw" or "sr" || (ground?.Trim().StartsWith("tt08", StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>What a player types on the main menu to bring them out at any other time.</summary>
    public const string Password = "HOHOHO";
}
