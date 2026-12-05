using System.Buffers.Binary;
using System.Text;

namespace I76.Formats.Bwd2;

/// <summary>
/// The PARTS CATALOG's cut "Call !" weapons the port restores (docs/hidden-content.md §6): definitions no install ships, made
/// in memory from a stock file of the same kind and served by <see cref="Vfs.AssetVfs"/> under their own names, so the parts
/// database, the pickers, the restrictions and the armoury read them as they read the shipped ones. Nothing is written to an
/// install. Each is an invention or a completion, not the original (docs/deviations.md).
/// </summary>
public static class CutWeapons
{
    /// <summary>
    /// The Smoke Screen's ordnance kind, the port's own (the original's kinds stop at 0x16): a cloud laid on the ground behind
    /// the car that drifts with the wind and breaks locks and targeting through it (I76.Sim's Combat.Smoke).
    /// </summary>
    public const uint SmokeKind = 0x20;

    /// <summary>The Smoke Screen's file. The shells' dropper bans name <c>gsmo*</c>, so the base game's stock pickers leave it out.</summary>
    public const string SmokeScreen = "gsmoke.gdf";

    /// <summary>The restored definitions by file name: each made from the stock files it is read with.</summary>
    public static readonly IReadOnlyDictionary<string, Func<Func<string, byte[]?>, byte[]?>> Builders =
        new Dictionary<string, Func<Func<string, byte[]?>, byte[]?>>(StringComparer.OrdinalIgnoreCase)
        {
            [SmokeScreen] = BuildSmokeScreen,
        };

    /// <summary>
    /// The Smoke Screen (dropper class 6, tier 1: the 1997 engine's plate table keeps that slot for SMOKE SCREEN), made from the
    /// Oil Slick's <c>goilslck.gdf</c>: its name, the blueprint's cloud (<c>drp02</c>), the shipped SMOKE SCREEN plates,
    /// one cloud a second while held, 10 charges, a cloud's life of 10 s, 55 units of weight, the oil's hiss played once a cloud
    /// (sound mode 0), no damage and no impacts. Null when the install has no oil slick.
    /// </summary>
    public static byte[]? BuildSmokeScreen(Func<string, byte[]?> read)
    {
        if (read("goilslck.gdf") is not { } src) return null;
        var d = (byte[])src.Clone();
        Bwd2File f;
        try { f = new Bwd2File(d); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException) { return null; }
        if (f.First("GDFC") is not { PayloadSize: >= 0xa4 } g || f.First("ORDF") is not { PayloadSize: >= 0x89 } o) return null;
        int p = g.PayloadOffset;
        Str(d, p, 16, "Smoke Screen");
        U32(d, p + 0x10, 6);              // class: dropper
        U32(d, p + 0x14, 1);              // tier 1
        U32(d, p + 0x2c, 0);              // no damage
        U32(d, p + 0x30, 200);            // the weapon's own HP, as every dropper's
        F32(d, p + 0x34, 55f);            // weight
        Str(d, p + 0x38, 13, "drp02");    // the garage's blueprint: bank 0x39's cloud
        F32(d, p + 0x46, 10f);            // a cloud's life (s)
        F32(d, p + 0x4a, 0f);             // no burst delay
        F32(d, p + 0x4e, 1f);             // one cloud a second while held
        U32(d, p + 0x52, 1);              // bursts of one
        F32(d, p + 0x56, 1f);
        U32(d, p + 0x5a, SmokeKind);
        U32(d, p + 0x5e, 10);             // charges
        F32(d, p + 0x62, 0f);             // no spread
        Str(d, p + 0x66, 13, "null");     // no muzzle flash
        Str(d, p + 0x73, 13, "doil.wav"); // the oil dropper's hiss
        U32(d, p + 0x80, 0);              // once a shot, not a loop
        Str(d, p + 0x84, 16, "3smokescrn_on");
        Str(d, p + 0x94, 16, "3smokescrn_off");
        int q = o.PayloadOffset;
        U32(d, q, SmokeKind);
        F32(d, q + 4, 0f);
        U32(d, q + 0xc, 0);               // no damage channels
        U32(d, q + 0x10, 0);
        foreach (int at in new[] { 0x21, 0x2e, 0x3b, 0x48, 0x55, 0x62, 0x6f, 0x7c }) Str(d, q + at, 13, "null");
        return d;
    }

    private static void U32(byte[] d, int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(at), v);
    private static void F32(byte[] d, int at, float v) => BinaryPrimitives.WriteSingleLittleEndian(d.AsSpan(at), v);

    private static void Str(byte[] d, int at, int width, string s)
    {
        d.AsSpan(at, width).Clear();
        Encoding.ASCII.GetBytes(s.AsSpan(0, Math.Min(s.Length, width - 1)), d.AsSpan(at, width));
    }
}
