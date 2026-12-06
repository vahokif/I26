using System.Buffers.Binary;
using System.Text;

namespace I76.Formats.Bwd2;

/// <summary>
/// The PARTS CATALOG's cut "Call !" weapons the port restores (docs/hidden-content.md §6): definitions no install ships, made in
/// memory from a shipped donor of the same kind with the port's numbers written over it, and served by <see cref="Vfs.AssetVfs"/>
/// under their own names (a file of the name on disk or in the archive comes first), so the parts database, the pickers, the
/// restrictions, the server's check and the armoury read them as they read the shipped ones. Nothing is written to an install; a
/// donor the install lacks makes nothing. Each is an invention or a completion, not the original (docs/deviations.md): the Smoke
/// Screen (CutWeapons.Smoke.cs), the Devolver and the Unhappiness Delivery System with their turrets (CutWeapons.Guns.cs) and the
/// Craterizer (CutWeapons.Craterizer.cs).
/// </summary>
public static partial class CutWeapons
{
    /// <summary>The restored definitions by file name: each made from the install's files <c>read</c> finds (null without its donor).</summary>
    public static readonly IReadOnlyDictionary<string, Func<Func<string, byte[]?>, byte[]?>> Builders;

    // in the static constructor: the guns' table is another part's field, whose initializer must have run first
    static CutWeapons()
    {
        var b = new Dictionary<string, Func<Func<string, byte[]?>, byte[]?>>(StringComparer.OrdinalIgnoreCase)
        {
            [SmokeScreen] = BuildSmokeScreen,
            [CraterizerFile] = read => read("glandmin.gdf") is { } mines ? Craterizer(mines) : null,
        };
        foreach (var s in Guns) b[s.File] = read => MakeGun(s, read);
        Builders = b;
    }

    /// <summary>Whether a weapon's file (with or without .gdf) is one of the restored ones.</summary>
    public static bool Is(string? gdf) => !string.IsNullOrEmpty(gdf)
        && Builders.ContainsKey(gdf.EndsWith(".gdf", StringComparison.OrdinalIgnoreCase) ? gdf : gdf + ".gdf");

    private static void U32(byte[] d, int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(at), v);
    private static void F32(byte[] d, int at, float v) => BinaryPrimitives.WriteSingleLittleEndian(d.AsSpan(at), v);

    /// <summary>A string in its fixed-width field, the rest NULs (at least one at its end).</summary>
    private static void Str(byte[] d, int at, int width, string s)
    {
        d.AsSpan(at, width).Clear();
        Encoding.Latin1.GetBytes(s.AsSpan(0, Math.Min(s.Length, width - 1)), d.AsSpan(at, width));
    }
}
