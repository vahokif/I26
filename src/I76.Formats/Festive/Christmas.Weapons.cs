using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using I76.Formats.Bwd2;

namespace I76.Formats.Festive;

public static partial class Christmas
{
    public const string PresentDropper = "gpresent.gdf", SnowballCannon = "gsnowbal.gdf", SnowballTurret = "tsnowbal.gdf";

    /// <summary>Their GDFC classes and tiers: a dropper past the Craterizer's 6/7, an arc launcher past the Nitro Pack's 3/4.</summary>
    public const uint DropperClass = 6, PresentTier = 8, CannonClass = 3, SnowTier = 5;

    /// <summary>A present's effect (a mine's splash, drawn as a burst of colour) and a snowball's (nothing but the puff).</summary>
    public const string GiftBurst = "xgift1.xdf", SnowPuff = "xsnow1.xdf";

    /// <summary>A gift box's model, one per wrapping; the round names the first and the view picks by the round.</summary>
    public const string GiftModel = "JYGIFT1";
    public const int Gifts = 6;
    public const string SnowballModel = "JYSNOWBL";

    // the Snowball Cannon's numbers: the HE Mortar's place in the car (its 200 HP and 70 kg), a slower, lighter shot
    public const uint SnowDamage = 20, SnowAmmo = 80;
    public const float SnowSpeed = 70f, SnowRate = 2f, SnowGravity = 1f;
    /// <summary>About where a ball from a car's roof comes down on level ground, metres ahead: the A.I.'s range for it.</summary>
    public const float SnowReach = 36f;

    public static bool IsPresent(GizmoDef d) => d.Class == DropperClass && d.Tier == PresentTier;
    public static bool IsSnowball(GizmoDef d) => d.Class == CannonClass && d.Tier % 100 == SnowTier;

    /// <summary>The Present Dropper: the Landmines (glandmin.gdf: 240 damage, 25 of them, one a second, 60 kg) with gift boxes for mines.</summary>
    private static byte[]? BuildPresentDropper(Func<string, byte[]?> read) => Remake(read, "glandmin.gdf", (tag, p) =>
    {
        switch (tag)
        {
            case "GDFC":
                Str(p, 0, 16, "Present Dropper");
                U32(p, 0x14, PresentTier);
                Str(p, 0x84, 16, "3presents_on"); Str(p, 0x94, 16, "3presents_off");
                return p;
            case "ORDF":
                foreach (int at in new[] { 0x3b, 0x55, 0x6f }) Str(p, at, 13, GiftBurst);
                return p;
            case "OGEO": return Nodes([new Node(GiftModel, "WORLD", new Vector3(0, GiftHalf, 0), 0x40)], 1);
            default: return p;
        }
    });

    /// <summary>
    /// The Snowball Cannon and its turret: the HE Mortar's file (ggrenade.gdf, which has no turret of its own) with a candy-striped barrel laid level, a slow heavy ball that
    /// falls as it flies, little damage and no splash. What it hits slides for a moment (Combat, as on an oil slick).
    /// </summary>
    private static byte[]? BuildSnowballCannon(Func<string, byte[]?> read, bool turret) => Remake(read, "ggrenade.gdf", (tag, p) =>
    {
        switch (tag)
        {
            case "GDFC":
                Str(p, 0, 16, turret ? "Snowball Turret" : "Snowball Cannon");
                U32(p, 0x10, CannonClass); U32(p, 0x14, turret ? SnowTier + 100 : SnowTier);
                U32(p, 0x2c, SnowDamage);
                F32(p, 0x46, 4f); F32(p, 0x4a, 0f); F32(p, 0x4e, SnowRate); U32(p, 0x52, 1); F32(p, 0x56, SnowSpeed); U32(p, 0x5e, SnowAmmo); F32(p, 0x62, 0.4f);
                Str(p, 0x66, 13, "null");
                Str(p, 0x84, 16, turret ? "3sno_trt_on" : "3sno_ball_on"); Str(p, 0x94, 16, turret ? "3sno_trt_off" : "3sno_ball_off");
                return p;
            case "GPOF":
                Muzzles(p);
                return p;
            case "GGEO":
                return Nodes([
                    new Node("JYSP11GN", "WORLD", default, 0x40), new Node("JYSS11GN", "WORLD", default, 0x40),
                    new Node("JYST11TU", "WORLD", new Vector3(0, 0.12f, 0), 0x40), new Node("JYST11GN", "JYST11TU", new Vector3(0, TurretPivot - 0.12f, 0), 0x40)], 4);
            case "ORDF":
                F32(p, 4, SnowSpeed); F32(p, 8, SnowGravity);
                U32(p, 0x0c, 1);        // ballistic: a knock, not a blast
                foreach (int at in new[] { 0x21, 0x3b, 0x55, 0x6f }) { Str(p, at, 13, SnowPuff); Str(p, at + 13, 13, SnowThud); }
                return p;
            case "OGEO": return Nodes([new Node(SnowballModel, "WORLD", default, 0x40)], 1);
            default: return p;
        }
    });

    private const float TurretPivot = 0.46f, BarrelY = 0.2f, MuzzleZ = 0.86f;

    /// <summary>The muzzles by mount style (on top, on a side, on a turret, inside), laid level: tipped up, a slow ball sails over the low cars.</summary>
    private static void Muzzles(byte[] p)
    {
        float[] top = [1, 0, 0, 0, 1, 0, 0, 0, 1], side = [0, 1, 0, -1, 0, 0, 0, 0, 1];   // rows: right, up, forward (a side mount lies on its side)
        (float[] R, Vector3 T)[] points = [(top, new(0, BarrelY, MuzzleZ)), (side, new(0, BarrelY, MuzzleZ)), (top, new(0, TurretPivot + 0.04f, MuzzleZ)), (top, default)];
        for (int i = 0; i < points.Length && (i + 1) * 48 <= p.Length; i++)
        {
            for (int k = 0; k < 9; k++) F32(p, i * 48 + 4 * k, points[i].R[k]);
            F32(p, i * 48 + 36, points[i].T.X); F32(p, i * 48 + 40, points[i].T.Y); F32(p, i * 48 + 44, points[i].T.Z);
        }
    }

    /// <summary>An effect's file from a shipped one's: its numbers without its pictures (the view draws ours), and without its splash unless wanted.</summary>
    private static byte[]? EffectFrom(Func<string, byte[]?> read, string donor, bool splash) => Remake(read, donor, (tag, p) =>
    {
        if (tag == "XGEO") return null;
        if (tag == "XDFC" && !splash) { F32(p, 0x1c, 0); F32(p, 0x20, 0); }
        return p;
    });

    // ---- the files' chunks ----

    /// <summary>A scene-graph record (GGEO, OGEO, VGEO): a model's name, its parent, where it stands in it, its type; an empty name is an unused slot.</summary>
    private readonly record struct Node(string Name, string Parent, Vector3 At, uint Type);

    private static byte[] Nodes(IReadOnlyList<Node> nodes, uint perGroup)
    {
        const int stride = 100;
        var d = new byte[4 + nodes.Count * stride];
        U32(d, 0, perGroup);
        for (int i = 0; i < nodes.Count; i++)
        {
            int q = 4 + i * stride;
            var n = nodes[i];
            if (string.IsNullOrEmpty(n.Name)) { Put(d, q, "NULL"); continue; }
            Put(d, q, n.Name);
            F32(d, q + 8, 1); F32(d, q + 24, 1); F32(d, q + 40, 1);
            F32(d, q + 44, n.At.X); F32(d, q + 48, n.At.Y); F32(d, q + 52, n.At.Z);
            Put(d, q + 56, n.Parent);
            U32(d, q + Bwd2File.VgeoTypeAt, n.Type);
        }
        return d;
        static void Put(byte[] d, int at, string s) => Encoding.Latin1.GetBytes(s.AsSpan(0, Math.Min(8, s.Length)), d.AsSpan(at, 8));
    }

    /// <summary>
    /// A file made from <paramref name="donor"/>'s, chunk by chunk: <paramref name="change"/> takes each chunk's payload (a copy; a type
    /// chunk grown to the 1998 build's size) and gives the new one, or null to leave the chunk out. Null without the donor.
    /// </summary>
    private static byte[]? Remake(Func<string, byte[]?> read, string donor, Func<string, byte[], byte[]?> change)
    {
        if (read(donor) is not { } src) return null;
        Bwd2File f;
        try { f = new Bwd2File(src); } catch (InvalidDataException) { return null; }
        var o = new MemoryStream();
        Span<byte> h = stackalloc byte[Bwd2File.HeaderSize];
        foreach (var c in f.Chunks)
        {
            var p = new byte[Math.Max(c.PayloadSize, Bwd2File.TypeChunkSize.GetValueOrDefault(c.Tag))];
            Array.Copy(src, c.PayloadOffset, p, 0, c.PayloadSize);
            if (change(c.Tag, p) is not { } made) continue;
            Encoding.Latin1.GetBytes(c.Tag, h);
            BinaryPrimitives.WriteInt32LittleEndian(h[4..], made.Length + Bwd2File.HeaderSize);
            o.Write(h); o.Write(made);
        }
        return o.ToArray();
    }

    private static void U32(byte[] d, int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(at), v);
    private static void F32(byte[] d, int at, float v) => BinaryPrimitives.WriteSingleLittleEndian(d.AsSpan(at), v);

    /// <summary>A string in its fixed-width field, the rest NULs (at least one at its end, but for the 16-character names).</summary>
    private static void Str(byte[] d, int at, int width, string s)
    {
        d.AsSpan(at, width).Clear();
        Encoding.Latin1.GetBytes(s.AsSpan(0, Math.Min(s.Length, width == Bwd2File.NameField ? width : width - 1)), d.AsSpan(at, width));
    }
}
