using System.Buffers.Binary;
using System.Text;

namespace I76.Formats.Bwd2;

// The Craterizer (gcrater.gdf): a dropper (class 6, tier 7) whose round (kind 0x13, the original's round kind with code and no
// weapon) settles on the ground, blinks for its fuse and blows a crater (Combat.Craterizer). Made from the Landmines (glandmin.gdf):
// their dropper geometry, drop sound and ordnance, with the port's name, numbers, kind, blueprint (the catalogue's seventh dropper
// drawing, drp07, which no shipped part uses), plate names and, on the ground, a car's death explosion and its sound (xcarx1.xdf,
// vexplode.wav) for its blast.
public static partial class CutWeapons
{
    public const string CraterizerFile = "gcrater.gdf";
    /// <summary>The Craterizer's round kind: 0x13, a dropped object that settles (start speed 5), left unused by the original.</summary>
    public const uint CraterizerKind = 0x13;
    /// <summary>The Craterizer's GDFC class and tier (the catalogue's droppers, past the Car-E-Racer's 6/6).</summary>
    public const int CraterizerClass = 6, CraterizerTier = 7;

    /// <summary>The Craterizer's numbers (GDFC): what the garage and the round take from it.</summary>
    public const string CraterizerName = "Craterizer";
    public const uint CraterizerDamage = 900;      // at the blast's centre, less with distance (Combat.Craterizer; a landmine's hit is 240)
    public const uint CraterizerHp = 300;          // the dropper's own hit points
    public const float CraterizerMass = 120f;      // kg, added to the car's (the Landmines' 60)
    public const float CraterizerFuse = 4f;        // s, the round's life
    public const float CraterizerDelay = 3f;       // s after a drop
    public const float CraterizerRate = 0.5f;      // drops a second
    public const uint CraterizerAmmo = 4;

    /// <summary>The Craterizer's .gdf made from the Landmines' (a 1997 CD's shorter GDFC grows to the 1998 struct, for the plates).</summary>
    public static byte[]? Craterizer(byte[] landmines)
    {
        Bwd2File f;
        try { f = new Bwd2File(landmines); } catch (InvalidDataException) { return null; }
        if (f.First("GDFC") is null || f.First("ORDF") is null) return null;
        var o = new MemoryStream();
        foreach (var c in f.Chunks)
        {
            if (c.Tag == "GDFC")
            {
                var p = new byte[Bwd2File.TypeChunkSize["GDFC"]];
                Array.Copy(landmines, c.PayloadOffset, p, 0, Math.Min(p.Length, c.PayloadSize));
                Str(p, 0, 16, CraterizerName);
                U32(p, 0x10, CraterizerClass); U32(p, 0x14, CraterizerTier);
                U32(p, 0x2c, CraterizerDamage); U32(p, 0x30, CraterizerHp); F32(p, 0x34, CraterizerMass);
                Str(p, 0x38, 13, "drp07");
                F32(p, 0x46, CraterizerFuse); F32(p, 0x4a, CraterizerDelay); F32(p, 0x4e, CraterizerRate); U32(p, 0x52, 1);
                F32(p, 0x56, 5f); U32(p, 0x5a, CraterizerKind); U32(p, 0x5e, CraterizerAmmo);
                Str(p, 0x84, 16, "3craterizer_on"); Str(p, 0x94, 16, "3craterizer_off");
                Chunk(o, "GDFC", p);
            }
            else if (c.Tag == "ORDF")
            {
                var p = landmines.AsSpan(c.PayloadOffset, c.PayloadSize).ToArray();
                U32(p, 0, CraterizerKind);
                U32(p, 0x0c, 2);   // explosive
                // its blast on the ground: a car's death explosion (drawn bigger) and its sound
                Str(p, 0x21, 13, "xcarx1.xdf"); Str(p, 0x2e, 13, "vexplode.wav");
                Chunk(o, "ORDF", p);
            }
            else o.Write(landmines, c.Offset, c.Size);
        }
        return o.ToArray();
    }

    private static void Chunk(MemoryStream o, string tag, byte[] payload)
    {
        Span<byte> h = stackalloc byte[Bwd2File.HeaderSize];
        Encoding.Latin1.GetBytes(tag, h);
        BinaryPrimitives.WriteInt32LittleEndian(h[4..], payload.Length + Bwd2File.HeaderSize);
        o.Write(h);
        o.Write(payload);
    }
}
