using System.Globalization;
using I76.Formats;
using I76.Formats.Bwd2;
using I76.Formats.Shell;
using I76.Formats.Vfs;

namespace I76.Sim.Trip;

/// <summary>
/// The weapons a network game does not allow (the Nitro host form's WEAPON RESTRICTIONS, docs/hidden-content.md §4), as the
/// original keeps them: every weapon (<see cref="All"/>, the original's count −1), or GDF (class, tier) pairs where tier −1
/// stands for the whole class. A weapon is matched by its .gdf's GDFC class and tier. The port adds the specials no car may
/// carry (<see cref="Specials"/>; the original restricts none).
/// </summary>
public sealed record WeaponRestrictions(bool All, IReadOnlyList<(int Class, int Tier)> Pairs)
{
    public static readonly WeaponRestrictions None = new(false, []);
    public static readonly WeaponRestrictions Everything = new(true, []);
    /// <summary>The most pairs a list carries (the original's block holds 50).</summary>
    public const int MaxPairs = 64;

    /// <summary>
    /// The specials the game does not allow (the port's SPECIALS page of the checklist, docs/hidden-content.md §5): their types as
    /// a .vcf's SPEC holds them (1 Radar Jammer .. 11 Tire Covers, the port's restored 12 Fuzz-Buster .. 14 Spiked Hubs,
    /// <see cref="PartsDatabase.SpecialNames"/>), ascending, each once.
    /// All Weapons does not cover them.
    /// </summary>
    public IReadOnlyList<int> Specials { get; init; } = [];

    /// <summary>The highest special type (the port's Reindeer Dust).</summary>
    public static int MaxSpecial => PartsDatabase.SpecialNames.Length;

    public bool IsEmpty => !All && Pairs.Count == 0 && Specials.Count == 0;

    /// <summary>No weapon is restricted (specials may be).</summary>
    public bool NoWeapons => !All && Pairs.Count == 0;

    public bool Restricts(int cls, int tier) => All || Pairs.Any(p => p.Class == cls && (p.Tier == -1 || p.Tier == tier));

    public bool RestrictsSpecial(int type) => Specials.Contains(type);

    /// <summary>
    /// The hand-held a car's hand slot holds when this list forbids it (class 1, its kind as the tier: <see cref="I76.Sim.Weapons.HandWeapons.Key"/>),
    /// else null. The .45 is the driver's own and never restricted, All Weapons included.
    /// </summary>
    public I76.Sim.Weapons.HandWeapon? RestrictsHand(string hand)
    {
        var k = I76.Sim.Weapons.HandWeapons.ByKey(hand);
        if (k == I76.Sim.Weapons.HandKind.Pistol) return null;
        var (c, t) = I76.Sim.Weapons.HandWeapons.Key(k);
        return Restricts(c, t) ? I76.Sim.Weapons.HandWeapons.Of(k) : null;
    }

    /// <summary>Equal by content (a record's own equality would compare the lists by reference).</summary>
    public bool Equals(WeaponRestrictions? o) => o is not null && All == o.All && Pairs.SequenceEqual(o.Pairs) && Specials.SequenceEqual(o.Specials);

    public override int GetHashCode() =>
        Specials.Aggregate(Pairs.Aggregate(All ? 1 : 0, (h, p) => HashCode.Combine(h, p.Class, p.Tier)), (h, s) => HashCode.Combine(h, s));

    /// <summary>The same weapons with these specials restricted (only types 1..<see cref="MaxSpecial"/>, ascending, each once); <see cref="None"/> when that leaves nothing.</summary>
    public WeaponRestrictions WithSpecials(IEnumerable<int> types)
    {
        var l = types.Where(t => t >= 1 && t <= MaxSpecial).Distinct().Order().ToList();
        if (l.Count == 0 && NoWeapons) return None;
        if (l.SequenceEqual(Specials)) return this;
        return this with { Specials = l };
    }

    /// <summary>The restricted specials among a car's (its SPEC types; 0 an empty slot), each once, in slot order.</summary>
    public List<int> SpecialViolations(IEnumerable<int> specials) => [.. specials.Where(s => s > 0 && RestrictsSpecial(s)).Distinct()];

    /// <summary>A special's name as the garage shows it (<see cref="PartsDatabase.SpecialNames"/>).</summary>
    public static string SpecialName(int type) => type >= 1 && type <= MaxSpecial ? PartsDatabase.SpecialNames[type - 1] : $"special {type}";

    /// <summary>
    /// The command line's names for the specials, by type: the first of each is the one <see cref="ToSpec"/> writes. The garage's own name
    /// without spaces or dashes (<c>radarjammer</c>, <c>xaustbrake</c>) and the part's stem (<c>spc01</c>) are taken too.
    /// </summary>
    public static readonly (int Type, string[] Names)[] SpecialKeys =
    [
        (1, ["jammer", "radar"]), (2, ["nitro", "nitrous"]), (3, ["blower"]), (4, ["exhaust", "xaust"]), (5, ["bumper", "structo"]),
        (6, ["curb", "feelers"]), (7, ["mudflaps", "mud"]), (8, ["seats", "heated"]), (9, ["cupholders", "cup"]), (10, ["mary", "dashboard"]),
        (11, ["covers", "tirecovers"]), (12, ["fuzzbuster", "fuzz", "detector"]), (13, ["pipe", "dobbs"]), (14, ["hubs", "spikes", "spikedhubs"]), (15, ["dust", "reindeer"]),
    ];

    /// <summary>A special by a command-line name (<see cref="SpecialKeys"/>, the garage's name, spcNN), or 0.</summary>
    public static int SpecialByName(string name)
    {
        var t = new string([.. name.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit)]);
        foreach (var (type, names) in SpecialKeys) if (names.Contains(t)) return type;
        for (int i = 1; i <= MaxSpecial; i++)
            if (t == new string([.. SpecialName(i).ToLowerInvariant().Where(char.IsAsciiLetterOrDigit)]) || t == $"spc{i:00}") return i;
        return 0;
    }

    /// <summary>A .gdf's GDFC class and tier, or null for a file that is not a weapon.</summary>
    public static (int Class, int Tier)? KeyOf(AssetVfs vfs, string gdf)
    {
        if (gdf.Length == 0 || gdf.Equals("null", StringComparison.OrdinalIgnoreCase)) return null;
        if (!gdf.EndsWith(".gdf", StringComparison.OrdinalIgnoreCase)) gdf += ".gdf";
        try
        {
            if (vfs.TryRead(gdf) is not { } d || new Bwd2File(d).First("GDFC") is not { } c || c.PayloadSize < 0x18) return null;
            return ((int)Bin.U32(d, c.PayloadOffset + 0x10), (int)Bin.U32(d, c.PayloadOffset + 0x14));
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException) { return null; }
    }

    /// <summary>The .gdf files of <paramref name="weapons"/> this list forbids, each once.</summary>
    public List<string> Violations(AssetVfs vfs, IEnumerable<string> weapons)
    {
        var bad = new List<string>();
        if (IsEmpty) return bad;
        foreach (var w in weapons)
            if (KeyOf(vfs, w) is { } k && Restricts(k.Class, k.Tier) && !bad.Contains(w, StringComparer.OrdinalIgnoreCase)) bad.Add(w);
        return bad;
    }

    /// <summary>The groups the command line names (the checklist's headers), by GDF class.</summary>
    public static readonly (string Name, int Class)[] Groups =
        [("slugs", 2), ("mortars", 3), ("missiles", 4), ("flames", 5), ("droppers", 6), ("handhelds", 1)];

    /// <summary>
    /// <c>i26-server --restrict</c>: a comma-separated list of <c>all</c> (every weapon), a group (<c>slugs</c>, <c>mortars</c>,
    /// <c>missiles</c>, <c>flames</c>, <c>droppers</c>, <c>handhelds</c>), a hand-held (<c>sawedoff</c>, <c>ingram</c>, <c>m79</c>, <c>molotov</c>), a weapon's file (<c>gchades</c>, <c>tdumb.gdf</c>) or <c>class:tier</c> (tier
    /// −1 or * for the whole class), a special (<see cref="SpecialKeys"/>: <c>jammer</c>, <c>nitro</c>, <c>blower</c> ...) or
    /// <c>specials</c> (every special the install's garage offers, the restored cut ones too; all fourteen without an install). Null with <paramref name="error"/>
    /// for a name it does not know.
    /// </summary>
    public static WeaponRestrictions? Parse(string spec, AssetVfs? vfs, out string error)
    {
        error = "";
        bool all = false;
        var pairs = new List<(int, int)>();
        var specials = new List<int>();
        foreach (var raw in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var t = raw.ToLowerInvariant();
            if (t == "all") { all = true; continue; }
            if (t is "specials" or "special")
            {
                specials.AddRange(vfs is null ? Enumerable.Range(1, MaxSpecial) : PartsDatabase.SpecialTypes(vfs.Install.IsNitro, hidden: true, christmas: true));
                continue;
            }
            if (SpecialByName(t) is > 0 and var sp) { specials.Add(sp); continue; }
            int group = Array.FindIndex(Groups, g => g.Name == t || g.Name.TrimEnd('s') == t);
            if (group >= 0) { pairs.Add((Groups[group].Class, -1)); continue; }
            var colon = t.Split(':');
            if (colon.Length == 2 && int.TryParse(colon[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int c)
                && (colon[1] == "*" || int.TryParse(colon[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out _)))
            {
                pairs.Add((c, colon[1] == "*" ? -1 : int.Parse(colon[1], CultureInfo.InvariantCulture)));
                continue;
            }
            if (vfs is not null && KeyOf(vfs, t) is { } k) { pairs.Add(k); continue; }
            if (I76.Sim.Weapons.HandWeapons.All.FirstOrDefault(h => h.Kind != I76.Sim.Weapons.HandKind.Pistol && (h.Cli == t || h.Key == t)) is { } hw)
            {
                pairs.Add(I76.Sim.Weapons.HandWeapons.Key(hw.Kind));
                continue;
            }
            error = $"no weapon, special or group {raw}";
            return null;
        }
        return Normalize(all, pairs).WithSpecials(specials);
    }

    /// <summary>The list as <see cref="Parse"/> reads it back: <c>all</c> or the pairs as class:tier, then the specials by their first names.</summary>
    public string ToSpec() => string.Join(",", (All ? new[] { "all" } : Pairs.Select(p => $"{p.Class}:{p.Tier}").ToArray())
        .Concat(Specials.Select(s => SpecialKeys.FirstOrDefault(k => k.Type == s).Names?[0] ?? $"spc{s:00}")));

    /// <summary>All, or the pairs without repeats and without those a whole-class pair already covers, at most <see cref="MaxPairs"/> (no specials: <see cref="WithSpecials"/>).</summary>
    public static WeaponRestrictions Normalize(bool all, IEnumerable<(int Class, int Tier)> pairs)
    {
        if (all) return Everything;
        var l = new List<(int, int)>();
        var list = pairs.ToList();
        foreach (var p in list)
        {
            if (l.Contains(p)) continue;
            if (p.Tier != -1 && list.Contains((p.Class, -1))) continue;
            l.Add(p);
        }
        return l.Count == 0 ? None : new WeaponRestrictions(false, l.Take(MaxPairs).ToList());
    }

    public override string ToString() => IsEmpty ? "none" : ToSpec();
}

/// <summary>
/// The WEAPON RESTRICTIONS popup's boxes (the clicks and the list it makes), over
/// the original's rows (<see cref="RestrictionTable"/>) and the port's own for the hidden weapons (docs/hidden-content.md §5).
/// </summary>
public sealed class RestrictionChecklist
{
    public IReadOnlyList<RestrictionRow> Rows { get; }
    public bool[] Checked { get; }

    /// <summary>
    /// The checklist art's grid (the Nitro Pack's WEAPONS RESTRICTIONS pop-up, 573 x 430): the boxes' x by column (a half's header
    /// column, then its STD and TRT columns; the left half, then the right) and their y by row, relative to the pop-up. The Nitro
    /// shell's own table carries the same numbers (<see cref="RestrictionTable.Grid"/>).
    /// </summary>
    public static readonly int[] GridX = [39, 64, 93, 321, 346, 375];
    public static readonly int[] GridY = [66, 98, 114, 130, 146, 162, 178, 210, 226, 242, 258, 274, 290, 306, 322, 338, 354, 370];

    /// <summary>The headers' names by group (1 slug throwers .. 5 droppers; 0 every weapon), as the Nitro shell's table names them.</summary>
    public static readonly string[] GroupNames = ["All Weapons", "All Slug Throwers", "All Arc Launchers", "All Missile Launchers", "All Flame Throwers", "All Droppers", "All Hand-helds"];

    /// <summary>A GDF class's group (2 slug throwers .. 6 droppers → 1 .. 5), or 0.</summary>
    public static int GroupOf(int cls) => cls switch { 2 => 1, 3 => 2, 4 => 3, 5 => 4, 6 => 5, _ => 0 };

    /// <summary>
    /// The checklist's rows for an install without the Nitro shell's table (the base game), made from its own weapons: every .gdf of
    /// the five classes the pickers offer, the complete hidden ones too, one line per weapon (its gun's box in the STD column, its
    /// turret's in the TRT column, the gun's name), grouped by class under a header as the Nitro table groups them and set out the way
    /// it is: missiles, flamethrowers and droppers down the left half (headers from rows 0, 6 and 12), slug throwers and arc-fire
    /// launchers down the right (rows 0 and 7), a group lower where the one above runs long; All Weapons on the right's last row.
    /// Lines past a half's foot are left out (their header still covers them). The restored cut weapons are not on it: they have
    /// a page of their own (<see cref="RestoredRows"/>).
    /// </summary>
    public static List<RestrictionRow> FromInstall(AssetVfs vfs, bool nitro)
    {
        // each weapon once by its (class, tier); a turret's gun is the file of its name with g for t (tdumb, gdumb)
        var weapons = new Dictionary<(int Class, int Tier), string>();
        foreach (var n in vfs.Names.Where(n => n.EndsWith(".gdf", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase))
        {
            string stem = n[..^4].ToLowerInvariant();
            if (HiddenContent.IsRestored(stem)) continue;   // on the page of their own (RestoredRows)
            if (WeaponRestrictions.KeyOf(vfs, n) is not { Class: >= 2 and <= 6 } k || !HiddenContent.Offered(stem, nitro, false, true)) continue;
            weapons.TryAdd(k, stem);
        }
        var rows = new List<RestrictionRow> { new(0, -1, -1, 3, GridY.Length - 1, GroupNames[0]) };
        Half(vfs, weapons, rows, [4, 5, 6], [0, 6, 12], 0, GridY.Length - 1);
        Half(vfs, weapons, rows, [2, 3], [0, 7], 3, GridY.Length - 2);
        return rows;
    }

    /// <summary>
    /// The port's restored cut weapons (<see cref="HiddenContent.IsRestored"/>), which the art has no line for, on a page of their
    /// own after the weapons page (MORE): set out on the same grid as <see cref="FromInstall"/> sets out its weapons, each class
    /// under its group's header (the header the same box as the weapons page's: either ticks both), slug throwers and flamethrowers
    /// down the left half, droppers, arc-fire launchers and missiles down the right. Empty when the install makes none.
    /// </summary>
    public static List<RestrictionRow> RestoredRows(AssetVfs vfs)
    {
        var weapons = new Dictionary<(int Class, int Tier), string>();
        foreach (var n in vfs.Names.Where(n => n.EndsWith(".gdf", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase))
        {
            string stem = n[..^4].ToLowerInvariant();
            if (!HiddenContent.IsRestored(stem) || WeaponRestrictions.KeyOf(vfs, n) is not { Class: >= 2 and <= 6 } k) continue;
            weapons.TryAdd(k, stem);
        }
        var rows = new List<RestrictionRow>();
        Half(vfs, weapons, rows, [2, 5], [0, 6], 0, GridY.Length - 1);
        Half(vfs, weapons, rows, [6, 3, 4], [0, 6, 12], 3, GridY.Length - 1);
        return rows;
    }

    /// <summary>One half of a page: each class's lines (gun and turret) under its header, a group lower where the one above runs long.</summary>
    private static void Half(AssetVfs vfs, Dictionary<(int Class, int Tier), string> weapons, List<RestrictionRow> rows, int[] classes, int[] at, int col, int last)
    {
        int next = 0;
        for (int g = 0; g < classes.Length; g++)
        {
            int cls = classes[g], group = GroupOf(cls);
            var mine = weapons.Where(w => w.Key.Class == cls).ToList();
            var guns = mine.Where(w => w.Key.Tier < 100).OrderBy(w => w.Key.Tier).ToList();
            (int Tier, string Stem)? TurretOf(string gun) =>
                mine.FirstOrDefault(w => w.Key.Tier >= 100 && w.Value[1..] == gun[1..] && w.Value[0] == 't') is { Value: not null } t ? (t.Key.Tier, t.Value) : null;
            // the lines: each gun with its turret, then a turret that has no gun (the Howitzer) after the gun of its tier
            var lines = guns.Select(w => (Order: w.Key.Tier * 2, Std: ((int, string)?)(w.Key.Tier, w.Value), Trt: TurretOf(w.Value))).ToList();
            foreach (var t in mine.Where(w => w.Key.Tier >= 100 && !lines.Any(l => l.Trt?.Item2 == w.Value)))
                lines.Add((t.Key.Tier % 100 * 2 + 1, null, (t.Key.Tier, t.Value)));
            if (lines.Count == 0) continue;
            int head = System.Math.Max(at[g], next);
            if (head > last - 1) break;
            rows.Add(new RestrictionRow(group, cls, -1, col, head, GroupNames[group]));
            int r = head + 1;
            foreach (var (_, std, trt) in lines.OrderBy(l => l.Order))
            {
                if (r > last) break;
                if (std is { } s) rows.Add(new RestrictionRow(group, cls, s.Item1, col + 1, r, HiddenContent.WeaponName(vfs, s.Item2)));
                if (trt is { } t) rows.Add(new RestrictionRow(group, cls, t.Item1, col + 2, r, HiddenContent.WeaponName(vfs, t.Item2)));
                r++;
            }
            // the next header a row below the last line, unless the grid's own gap lies there
            next = r < GridY.Length && GridY[r] - GridY[r - 1] > 20 ? r : r + 1;
        }
    }

    public RestrictionChecklist(IReadOnlyList<RestrictionRow> rows, bool[]? state = null)
    {
        Rows = rows;
        Checked = new bool[rows.Count];
        if (state is not null) Array.Copy(state, Checked, System.Math.Min(state.Length, Checked.Length));
    }

    /// <summary>
    /// A click on row <paramref name="i"/>: it flips. A group's header carries its new state to every row of its group; a row
    /// unchecked under a checked header clears the header; any row unchecked clears All Weapons (which itself ticks no other).
    /// </summary>
    public void Toggle(int i)
    {
        if (i < 0 || i >= Rows.Count) return;
        bool on = Checked[i] = !Checked[i];
        var r = Rows[i];
        if (r.Class == -1) return;
        if (r.IsHeader)
        {
            for (int k = 0; k < Rows.Count; k++) if (Rows[k].Group == r.Group && Rows[k].Class != -1) Checked[k] = on;
        }
        else if (!on)
        {
            for (int k = 0; k < Rows.Count; k++) if (Rows[k].Group == r.Group && Rows[k].IsHeader && Rows[k].Class != -1) Checked[k] = false;
        }
        if (!on) for (int k = 0; k < Rows.Count; k++) if (Rows[k].Class == -1) Checked[k] = false;
    }

    /// <summary>The list the boxes make: All Weapons checked is everything; a checked header its whole class; else each checked row.</summary>
    public WeaponRestrictions Build()
    {
        if (Rows.Where((r, i) => r.Class == -1 && Checked[i]).Any()) return WeaponRestrictions.Everything;
        return WeaponRestrictions.Normalize(false, Rows.Where((r, i) => Checked[i]).Select(r => (r.Class, r.Tier)));
    }

    /// <summary>Ticks the boxes a list stands for (a list kept from before): All Weapons, the headers of whole classes, each row's pair.</summary>
    public void Load(WeaponRestrictions w)
    {
        Array.Clear(Checked);
        for (int i = 0; i < Rows.Count; i++)
        {
            var r = Rows[i];
            Checked[i] = r.Class == -1 ? w.All : w.All ? false : r.IsHeader ? w.Pairs.Contains((r.Class, -1)) : w.Restricts(r.Class, r.Tier);
        }
    }
}

/// <summary>
/// The checklist's SPECIALS page (the port's; docs/hidden-content.md §5): a box for each special the install's garage offers, by
/// the garage's name, and NO SPECIALS IN GAME, set out on the WEAPONS RESTRICTIONS art's own grid. The clicks follow the
/// weapons page's: NO SPECIALS IN GAME stands for every special and does not tick the others; any row unchecked clears it.
/// </summary>
public sealed class SpecialChecklist
{
    /// <summary>The page's rows: NO SPECIALS IN GAME first (class −2, tier −1), then each special (class −2, tier its type).</summary>
    public IReadOnlyList<RestrictionRow> Rows { get; }
    public bool[] Checked { get; }

    /// <summary>The marker a special's row carries for its class (no weapon class is negative but All Weapons' −1).</summary>
    public const int Class = -2;

    public SpecialChecklist(bool nitro)
    {
        Rows = [.. ChecklistRows(nitro), .. HandRows()];
        Checked = new bool[Rows.Count];
    }

    /// <summary>The hand-held group's number (after the weapons page's five, <see cref="RestrictionChecklist.GroupNames"/>).</summary>
    public const int HandGroup = 6;

    /// <summary>
    /// The port's hand-held weapons (<see cref="I76.Sim.Weapons.HandWeapons"/>; the weapons page has no room left): a group on this page,
    /// All Hand-helds (class 1, tier −1) in the right half's header column at row 11 and the four under it, a column in. They are
    /// weapons, class 1 with the kind as the tier, so they go to the list's pairs (<see cref="Apply"/>); All Weapons covers them, and
    /// the .45 (the driver's own) has no row.
    /// </summary>
    public static List<RestrictionRow> HandRows()
    {
        var rows = new List<RestrictionRow> { new(HandGroup, I76.Sim.Weapons.HandWeapons.Class, -1, 3, 11, RestrictionChecklist.GroupNames[HandGroup]) };
        int row = 12;
        foreach (var h in I76.Sim.Weapons.HandWeapons.All.Where(h => h.Kind != I76.Sim.Weapons.HandKind.Pistol))
            rows.Add(new RestrictionRow(HandGroup, I76.Sim.Weapons.HandWeapons.Class, (int)h.Kind, 4, row++, h.Name));
        return rows;
    }

    /// <summary>A hand-held restriction pair's name (All Hand-helds for the class), or null for any other pair.</summary>
    public static string? HandName(int cls, int tier) =>
        cls != I76.Sim.Weapons.HandWeapons.Class ? null : tier == -1 ? RestrictionChecklist.GroupNames[HandGroup]
        : tier > 0 && tier < I76.Sim.Weapons.HandWeapons.All.Length ? I76.Sim.Weapons.HandWeapons.All[tier].Name : null;

    private static bool IsHand(RestrictionRow r) => r.Class == I76.Sim.Weapons.HandWeapons.Class;

    /// <summary>The weapons page's list with this page's: its hand-held pairs (All Weapons already covering them) and its specials.</summary>
    public WeaponRestrictions Apply(WeaponRestrictions weapons)
    {
        var hand = Rows.Where((r, i) => IsHand(r) && Checked[i]).ToList();
        var pairs = hand.Any(r => r.IsHeader) ? [(I76.Sim.Weapons.HandWeapons.Class, -1)] : hand.Select(r => (r.Class, r.Tier)).ToList();
        if (!weapons.All && pairs.Count > 0) weapons = WeaponRestrictions.Normalize(false, weapons.Pairs.Concat(pairs));
        return weapons.WithSpecials(Build());
    }

    /// <summary>
    /// The rows on the art's grid (its box columns 0..5 and rows 0..17): the specials one under another from the first line under
    /// the headers, the first six in the left half's header column, the rest (the port's restored cut ones last) in the right half's, and NO SPECIALS IN GAME where the
    /// weapons page has NO WEAPONS IN GAME (column 3, row 17).
    /// </summary>
    public static List<RestrictionRow> ChecklistRows(bool nitro)
    {
        var rows = new List<RestrictionRow> { new(0, Class, -1, 3, 17, "No Specials") };
        // the restored cut specials (docs/hidden-content.md §6.8) follow the install's own down the right half
        int k = 0;
        foreach (int t in PartsDatabase.SpecialTypes(nitro, hidden: true))
        {
            k++;
            rows.Add(new RestrictionRow(k <= 6 ? 1 : 2, Class, t, k <= 6 ? 0 : 3, k <= 6 ? k : k - 6, WeaponRestrictions.SpecialName(t)));
        }
        return rows;
    }

    public void Toggle(int i)
    {
        if (i < 0 || i >= Rows.Count) return;
        bool on = Checked[i] = !Checked[i];
        var r = Rows[i];
        // the hand-held group as a group of the weapons page: its header carries to its rows, a row off clears it
        if (IsHand(r) && r.IsHeader) { for (int k = 0; k < Rows.Count; k++) if (IsHand(Rows[k])) Checked[k] = on; return; }
        if (!on && !r.IsHeader) for (int k = 0; k < Rows.Count; k++) if (Rows[k].IsHeader && IsHand(Rows[k]) == IsHand(r)) Checked[k] = false;
    }

    /// <summary>The specials the boxes restrict: every one of the page's under NO SPECIALS IN GAME, else each checked row's.</summary>
    public IReadOnlyList<int> Build()
    {
        bool all = Rows.Where((r, i) => r.IsHeader && !IsHand(r) && Checked[i]).Any();
        // (the Christmas special has no box: no specials means it too)
        return [.. Rows.Where((r, i) => !r.IsHeader && !IsHand(r) && (all || Checked[i])).Select(r => r.Tier).Concat(all ? [PartsDatabase.ReindeerDust] : [])];
    }

    /// <summary>Ticks the boxes a list stands for: NO SPECIALS IN GAME alone when it restricts every special of the page, else each one's row.</summary>
    public void Load(WeaponRestrictions w)
    {
        bool all = Rows.Where(r => !r.IsHeader && !IsHand(r)).All(r => w.RestrictsSpecial(r.Tier));
        for (int i = 0; i < Rows.Count; i++)
        {
            var r = Rows[i];
            // the hand-helds as the weapons page loads a group (All Weapons is that page's box)
            if (IsHand(r)) Checked[i] = !w.All && (r.IsHeader ? w.Pairs.Contains((r.Class, -1)) : w.Restricts(r.Class, r.Tier));
            else Checked[i] = r.IsHeader ? all : !all && w.RestrictsSpecial(r.Tier);
        }
    }
}
