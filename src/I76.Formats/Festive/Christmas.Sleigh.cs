using System.Numerics;
using I76.Formats.Bwd2;

namespace I76.Formats.Festive;

// Santa's sleigh as a car: the Dover Stag pickup's files (its mass, drag, collision box, wheels, engine and dash; both games have it)
// with a body of our own. The box is the Stag's, 5.4 m long, and the sleigh with its reindeer is made to fill it, so what is seen is what
// is hit; the Stag's cab part of the box moves back over the sleigh, the low front part is the team's.
public static partial class Christmas
{
    public const string SleighStem = "vsleigh", SleighVdf = "vsleigh.vdf", SleighVtf = "sleigh1.vtf";
    public const string SleighName = "Santa's Sleigh";
    private const string DonorVdf = "vdstag.vdf", DonorVtf = "stag1.vtf", DonorVcf = "vdstag1.vcf", DonorCode = "DS";

    /// <summary>The sleigh's variants: a name and the weapons on the Stag's five mounts (rear dropper, two on top, right and left side).</summary>
    public static readonly (string Name, string[] Weapons)[] Variants =
    [
        ("Naughty List", [PresentDropper, SnowballTurret, SnowballCannon, "gmmedium.gdf", "gmmedium.gdf"]),
        ("Nice List", [PresentDropper, SnowballCannon, SnowballCannon, "null", "null"]),
    ];

    /// <summary>How far the Stag's dash, driver's eye and gauges move to the sleigh's seat, higher and further back.</summary>
    public static readonly Vector3 SeatShift = new(0, 0.30f, -1.62f);

    /// <summary>The mounts' places on the sleigh, by hardpoint id (the Stag's facings and styles stay).</summary>
    private static readonly Vector3[] Mounts = [new(0, 0.45f, -2.2f), new(-0.72f, 1.42f, 0.10f), new(0.72f, 1.42f, 0.10f), new(0.90f, 0.86f, -0.9f), new(-0.90f, 0.86f, -0.9f)];

    /// <summary>Whether a .vdf is the sleigh's body (its wheels are not drawn: it stands on its runners).</summary>
    public static bool IsSleighBody(string? vdf) => SleighVdf.Equals(vdf, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A part of the team, drawn as nodes of their own so that they can trot: <c>Rn</c> the reindeer (0 the leader) and <c>BD</c> its body or <c>Lk</c>
    /// a leg (0, 1 the front ones), the node's origin the hip; <c>REIN</c> the harness and reins, which stay.
    /// </summary>
    public static (int Deer, int Leg)? TeamPart(string node) =>
        node.Length != 8 || !node.StartsWith("JY", StringComparison.OrdinalIgnoreCase) ? null
        : node.EndsWith("REIN", StringComparison.OrdinalIgnoreCase) ? (-1, -1)
        : node[4] is not ('R' or 'r') || !char.IsAsciiDigit(node[5]) ? null
        : (node[5] - '0', node[6] is 'L' or 'l' ? node[7] - '0' : -1);

    /// <summary>The leader's nose in the car's frame.</summary>
    public static Vector3 Nose => Deer[0] + NoseOnDeer;

    /// <summary>Where the reindeer stand: the leader, then the pair.</summary>
    private static readonly Vector3[] Deer = [new(0, 0, 2.02f), new(-0.38f, 0, 1.04f), new(0.38f, 0, 1.04f)];

    private static byte[]? BuildSleighVcf(Func<string, byte[]?> read, int variant)
    {
        var (name, guns) = Variants[variant];
        int mount = 0;
        var made = Remake(read, DonorVcf, (tag, p) =>
        {
            if (tag == "VCFC")
            {
                Str(p, 0, 16, name); Str(p, 0x10, 13, SleighVdf); Str(p, 0x1d, 13, SleighVtf);
            }
            else if (tag == "WEPN" && mount < guns.Length) { U32(p, 0, (uint)mount); Str(p, 4, 13, guns[mount++]); }
            return p;
        });
        if (made is null) return null;
        // its special after the car's own chunk, as a garage's variant has it
        var c = new Bwd2File(made).First("VCFC")!.Value;
        var spec = new byte[12];
        System.Text.Encoding.Latin1.GetBytes("SPEC", spec);
        U32(spec, 4, 12); U32(spec, 8, DustSpecial);
        return [.. made.AsSpan(0, c.Offset + c.Size), .. spec, .. made.AsSpan(c.Offset + c.Size)];
    }

    /// <summary>The Reindeer Dust special's type in a car's SPEC (the simulation's PartsDatabase.ReindeerDust), which the stock sleigh carries.</summary>
    public const uint DustSpecial = 15;

    private static byte[]? BuildSleighVtf(Func<string, byte[]?> read) => Remake(read, DonorVtf, (tag, p) =>
    {
        if (tag == "VTFC") { Str(p, 0, 13, SleighVdf); Str(p, 13, 16, "North Pole Red"); }
        return p;
    });

    private static byte[]? BuildSleighVdf(Func<string, byte[]?> read)
    {
        if (read(DonorVdf) is not { } donor) return null;
        return Remake(read, DonorVdf, (tag, p) =>
        {
            switch (tag)
            {
                case "VDFC": Str(p, 0, 16, SleighName); return p;
                case "VGEO": return Vgeo(p);
                case "VCHK": return null;     // the Stag's own pieces
                case "VLOC":
                    if (Bin.U32(p, 0) is 40 or 35 or 36)     // the driver's eye and the two gauges' needles
                        for (int k = 0; k < 3; k++) F32(p, 4 + 36 + 4 * k, Bin.F32(p, 4 + 36 + 4 * k) + SeatShift[k]);
                    return p;
                case "COLP":     // z descending: front, the cab's front and back, rear
                    F32(p, 4, 0.45f); F32(p, 8, -2.45f);
                    return p;
                case "HLOC":
                    if (Bin.U32(p, 0x10) is var id && id < Mounts.Length)
                        for (int k = 0; k < 3; k++) F32(p, 0x1c + 36 + 4 * k, Mounts[id][k]);
                    return p;
                default: return p;
            }
        });
    }

    /// <summary>
    /// The sleigh's scene graph, as the engine indexes a .vdf's: detail 1 the outside (the body's three zones intact, scarred and broken, state 3 the
    /// burnt shell), detail 5 the driver's view: the sleigh seen from its seat with the Stag's dash panel, gauges, wheel, visor panels and
    /// the driver's arms, moved to it. The driver, the load and the team hang from their zones, so a wreck has none of them.
    /// </summary>
    private static byte[] Vgeo(byte[] donor)
    {
        const uint Middle = 0x42, Front = 0x41, Back = 0x43, Plain = 0x3c, Head = 0x47, Brake = 0x48;
        var hung = new List<Node> { new("JY11DRVR", "JY11BDYM", default, Plain), new("JY11SACK", "JY11BDYB", default, Plain), new("JY11REIN", "JY11BDYF", default, Plain) };
        for (int d = 0; d < Deer.Length; d++)
        {
            hung.Add(new($"JY11R{d}BD", "JY11BDYF", Deer[d], Plain));
            for (int l = 0; l < 4; l++) hung.Add(new($"JY11R{d}L{l}", "JY11BDYF", Deer[d] + Hips[l], Plain));
        }
        List<Node> State(char c) =>
        [
            new($"JY1{c}BDYM", "WORLD", default, Middle), new($"JY1{c}BDYF", "WORLD", default, Front), new($"JY1{c}BDYB", "WORLD", default, Back),
            new("JY11BLGT", "WORLD", default, Brake), new("JY11HLGT", "WORLD", default, Head), new("JY11TLGT", "JY11HLGT", default, Plain),
            .. hung,
        ];
        // the driver's view: the Stag's parts by code but for its body, seat and armrest
        var cab = new List<Node> { new("JY51BDYM", "WORLD", default, Middle), new("JY51BDYF", "WORLD", default, Front) };
        int stride = Bwd2File.GeoStride["VGEO"], per = (int)Bin.U32(donor, 0), total = (donor.Length - 4) / stride;
        var types = new Dictionary<string, uint>();
        for (int i = 4 * 4 * per; i < Math.Min(total, (4 * 4 + 1) * per); i++)
        {
            int q = 4 + i * stride;
            var name = Bin.CStr(donor, q, 8);
            if (name.Length != 8 || !name.StartsWith(DonorCode, StringComparison.OrdinalIgnoreCase) || name[4..] is "BDYM" or "BDYF" or "BDYB" or "BDYT" or "SEAT" or "REST") continue;
            var at = new Vector3(Bin.F32(donor, q + 44), Bin.F32(donor, q + 48), Bin.F32(donor, q + 52)) + SeatShift;
            cab.Add(new Node(name, Bin.CStr(donor, q + 56, 8), at, Bin.U32(donor, q + Bwd2File.VgeoTypeAt)));
        }
        var states = new List<List<Node>> { State('1'), State('2'), State('3'), new() { new("JY14BDYM", "WORLD", default, Middle) } };
        int slots = Math.Max(states[0].Count, cab.Count);
        var all = new Node[7 * 4 * slots];
        for (int s = 0; s < 4; s++)
        {
            for (int k = 0; k < states[s].Count; k++) all[s * slots + k] = states[s][k];
            for (int k = 0; k < cab.Count; k++) all[(4 * 4 + s) * slots + k] = cab[k];
        }
        return Nodes(all, (uint)slots);
    }
}
