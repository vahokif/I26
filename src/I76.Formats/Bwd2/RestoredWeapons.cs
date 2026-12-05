using System.Buffers.Binary;
using System.Text;

namespace I76.Formats.Bwd2;

/// <summary>
/// The port's weapons for the PARTS CATALOG's cut "Call !" items whose names alone survive (docs/hidden-content.md §6): the
/// Devolver, a six-shot revolver cannon, and the Unhappiness Delivery System, a sticky napalm thrower, each with the turret twin
/// the catalogue's footnote promises. No .gdf of theirs ever shipped, so each is made here, in memory, from a shipped donor's
/// file (its model, muzzle points, ordnance and effects) with the numbers below written over its GDFC. The install's archive is
/// never written; <see cref="Vfs.AssetVfs"/> serves the result under the names below, and only where the donor is present.
/// </summary>
public static class RestoredWeapons
{
    /// <summary>One made weapon: its file, the donor it is made from and the GDFC fields written over the donor's.</summary>
    public sealed record Spec(
        string File, string Donor, string Name, uint Class, uint Tier, uint Damage, uint HitPoints, float Mass, string Code,
        float Life, float Delay, float Rate, uint Burst, float Speed, uint Ammo, float Spread, string Flash, string Sound, string Plate)
    {
        /// <summary>The model's scale about the gizmo's origin (the muzzle points follow it).</summary>
        public float Scale { get; init; } = 1f;
        /// <summary>A shipped .gdf whose OGEO (its ordnance's model) replaces the donor's.</summary>
        public string? OrdnanceModelFrom { get; init; }
        public string Stem => File[..^4];
    }

    /// <summary>The Devolver's cylinder: six rounds a burst.</summary>
    public const int Cylinder = 6;

    /// <summary>
    /// The four weapons. Devolver: the 30mm Cannon (class 2 tier 5) made a fifth bigger, its six rounds 0.25 s apart (rate 4,
    /// burst 6) then 3 s to reload the cylinder (the burst's delay), each a 130-point cannon shell; at class 2 tier 9 (tier 7
    /// would put its turret on the Nitro Pack's 12.5mm MG at 107, 8 on its Light m/g at 108; 10 and up is the 1997 rule's turret
    /// mark). Unhappiness Delivery System: the Napalm Hose (class 5 tier 2, style heavy) at 50 a point (between the Napalm Hose's
    /// 45 and the Pyro-Tomic's 60), at class 5 tier 4; its stream is shorter and what it touches keeps burning (Combat), and the
    /// fire-dropper's ground fire is its puddles' model.
    /// </summary>
    public static readonly Spec[] All =
    [
        new("gcdevolv.gdf", "gcheavy.gdf", "Devolver", 2, 9, 130, 600, 175, "slg06", 2.5f, 3f, 4f, Cylinder, 200, 180, 0.3f, "xmuzz1.xdf", "whcan.wav", "devolvr") { Scale = 1.2f },
        new("tcdevolv.gdf", "tcheavy.gdf", "Devolver Turret", 2, 109, 130, 600, 175, "slg06", 2.5f, 3f, 4f, Cylinder, 200, 180, 0.3f, "xmuzz1.xdf", "whcan.wav", "devolvr_trt") { Scale = 1.2f },
        new("gfuds.gdf", "gfheavy.gdf", "Unhappiness DS", 5, 4, 50, 600, 110, "flm04", 9f, 0f, 20f, 1, 5, 550, 0.01f, "null", "whflame.wav", "uds") { OrdnanceModelFrom = "gfirdrop.gdf" },
        new("tfuds.gdf", "tfheavy.gdf", "Unhappiness Trt", 5, 104, 50, 600, 110, "flm04", 9f, 0f, 20f, 1, 5, 550, 0.01f, "null", "whflame.wav", "uds_trt") { OrdnanceModelFrom = "gfirdrop.gdf" },
    ];

    /// <summary>The made weapon of this file name (with or without .gdf), or null.</summary>
    public static Spec? Of(string? gdf)
    {
        if (string.IsNullOrEmpty(gdf)) return null;
        foreach (var s in All)
            if (s.File.Equals(gdf, StringComparison.OrdinalIgnoreCase) || s.Stem.Equals(gdf, StringComparison.OrdinalIgnoreCase)) return s;
        return null;
    }

    /// <summary>The Devolver (gun or turret): its GDFC class and tier.</summary>
    public static bool IsDevolver(GizmoDef d) => d.Class == 2 && d.Tier % 100 == 9;

    /// <summary>The Unhappiness Delivery System (gun or turret): its GDFC class and tier.</summary>
    public static bool IsUds(GizmoDef d) => d.Class == 5 && d.Tier % 100 == 4;

    /// <summary>The plate's sprite names in the weapon's GDFC (lit, unlit; 16 characters at most), with the low-resolution '3' every shipped one has.</summary>
    public static (string On, string Off) PlateNames(Spec s) => ($"3{s.Plate}_on", $"3{s.Plate}_off");

    /// <summary>The made files, from the donors <paramref name="read"/> finds (a donor it lacks makes nothing).</summary>
    public static IEnumerable<(string Name, byte[] Data)> Build(Func<string, byte[]?> read)
    {
        foreach (var s in All)
            if (Make(s, read) is { } d) yield return (s.File, d);
    }

    /// <summary>A weapon's file from its donor's: the GDFC fields, the scaled model and muzzle points, the ordnance model.</summary>
    public static byte[]? Make(Spec s, Func<string, byte[]?> read)
    {
        if (read(s.Donor) is not { } donor) return null;
        Bwd2File f;
        try { f = new Bwd2File(donor); }
        catch (InvalidDataException) { return null; }
        if (f.First("GDFC") is not { } g) return null;
        byte[]? ogeo = null;
        if (s.OrdnanceModelFrom is { } from && read(from) is { } od)
        {
            try { if (new Bwd2File(od).First("OGEO") is { } oc) ogeo = od.AsSpan(oc.Offset, oc.Size).ToArray(); }
            catch (InvalidDataException) { }
        }
        var outp = new List<byte>(donor.Length + (ogeo?.Length ?? 0));
        outp.AddRange(donor.AsSpan(0, f.Chunks.Count > 0 ? f.Chunks[0].Offset : donor.Length).ToArray());
        foreach (var c in f.Chunks)
        {
            var chunk = donor.AsSpan(c.Offset, c.Size).ToArray();
            int p = Bwd2File.HeaderSize;
            switch (c.Tag)
            {
                case "GDFC":
                    WriteGdfc(chunk, p, c.PayloadSize, s);
                    break;
                case "GPOF" when s.Scale != 1f:
                    // the muzzle points' places scale with the model, their turns stay
                    for (int i = 0; p + (i + 1) * 48 <= c.Size; i++)
                        for (int k = 0; k < 3; k++) Scale(chunk, p + i * 48 + 36 + 4 * k, s.Scale);
                    break;
                case "GGEO" when s.Scale != 1f:
                    ScaleRoots(chunk, p, c.PayloadSize, s.Scale);
                    break;
                case "OGEO" when ogeo is not null:
                    chunk = ogeo;
                    break;
            }
            outp.AddRange(chunk);
        }
        return [.. outp];
    }

    private static void WriteGdfc(byte[] d, int p, int size, Spec s)
    {
        void Str(int at, int width, string v)
        {
            if (at + width > size) return;
            Array.Clear(d, p + at, width);
            var b = Encoding.Latin1.GetBytes(v);
            Array.Copy(b, 0, d, p + at, Math.Min(b.Length, width - (width == Bwd2File.NameField ? 0 : 1)));
        }
        void U(int at, uint v) { if (at + 4 <= size) BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(p + at), v); }
        void F(int at, float v) { if (at + 4 <= size) BinaryPrimitives.WriteSingleLittleEndian(d.AsSpan(p + at), v); }
        Str(0, Bwd2File.NameField, s.Name);
        U(0x10, s.Class); U(0x14, s.Tier);
        U(0x2c, s.Damage); U(0x30, s.HitPoints); F(0x34, s.Mass);
        Str(0x38, Bwd2File.FileField, s.Code);
        F(0x46, s.Life); F(0x4a, s.Delay); F(0x4e, s.Rate); U(0x52, s.Burst); F(0x56, s.Speed); U(0x5e, s.Ammo); F(0x62, s.Spread);
        Str(0x66, Bwd2File.FileField, s.Flash); Str(0x73, Bwd2File.FileField, s.Sound);
        // the plates' fields only in the 1998 GDFC (the 1997 CD's 128 bytes end before them)
        var (on, off) = PlateNames(s);
        Str(0x84, 16, on); Str(0x94, 16, off);
    }

    private static void Scale(byte[] d, int at, float k) =>
        BinaryPrimitives.WriteSingleLittleEndian(d.AsSpan(at), BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(at)) * k);

    /// <summary>
    /// The scene's top nodes scaled (their 3x3 and their place): what hangs under them follows. A top node is a root or one whose
    /// parent is not in the scene (the model's assembly composes a node through parents it finds only).
    /// </summary>
    private static void ScaleRoots(byte[] d, int p, int size, float k)
    {
        int stride = Bwd2File.GeoStride["GGEO"];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int q = p + 4; q + stride <= p + size; q += stride) names.Add(Bin.CStr(d, q, Bwd2File.NodeName));
        for (int q = p + 4; q + stride <= p + size; q += stride)
        {
            var name = Bin.CStr(d, q, Bwd2File.NodeName);
            var parent = Bin.CStr(d, q + Bwd2File.NodeParentAt, Bwd2File.NodeName);
            if (!parent.Equals(Bwd2File.RootParent, StringComparison.OrdinalIgnoreCase) && (names.Contains(parent) && !parent.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
            for (int i = 0; i < 12; i++) Scale(d, q + Bwd2File.NodeName + 4 * i, k);
        }
    }
}
