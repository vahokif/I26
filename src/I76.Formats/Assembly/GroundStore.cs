using System.Collections.Concurrent;
using I76.Formats.Mission;

namespace I76.Formats.Assembly;

/// <summary>
/// Where Smooth Terrain's ground grids live (<see cref="GroundGrid"/>; docs/multiplayer.md "The ground"): in memory while a game holds them
/// (a listen host's server and its own client share one), and on disk in the bake cache (<see cref="Cache"/>, kind "groundgrid", named by the
/// grid's hash) so a map's grid is built once, and a client downloads a host's once. A grid this machine built from its own surface is
/// also named by what it was built from ("groundgrid-key": the surface's bake key, the shaping switches, the grid's format and this build of
/// the code, which hold the grid's hash), so the next visit reads it back rather than building it again.
/// </summary>
public static class GroundStore
{
    /// <summary>The bake cache the grids are kept in (the game's; a dedicated server has none: it builds each in memory).</summary>
    public static Func<BakeCache?>? Cache { get; set; }

    private const string Kind = "groundgrid", KeyKind = "groundgrid-key";
    private static readonly ConcurrentDictionary<string, WeakReference<GroundGrid>> Grids = new();
    private static readonly ConcurrentDictionary<string, WeakReference<byte[]>> Packs = new();
    private static readonly ConcurrentDictionary<string, string> Keys = new();
    private static readonly object RecentLock = new();
    // the latest few held strongly (a grid of a big map is tens of MB, its packed bytes a few): a round's grid outlives the round's
    // world, and the next round on the same map takes it at once
    private static readonly LinkedList<GroundGrid> RecentGrids = new();
    private static readonly LinkedList<byte[]> RecentPacks = new();
    private const int KeptGrids = 2, KeptPacks = 4;

    /// <summary>
    /// I76_GROUND_GRID=0 (A/B, docs/dev-hooks.md): no grids; the cars drive on the float drawn ground as before protocol 34, and a host offers
    /// none. Both ends of a network game need it alike.
    /// </summary>
    public static bool Off { get; } = Environment.GetEnvironmentVariable("I76_GROUND_GRID") == "0";

    /// <summary>Where the store says what it built and read back (the game's log).</summary>
    public static Action<string>? Log { get; set; }

    /// <summary>Grids built, read back from the cache and opened from packed bytes this session (for the log and the tests).</summary>
    public static int Built, Read, Opened;

    private static string Hex(byte[] hash) => Convert.ToHexString(hash).ToLowerInvariant();

    private static void Hold<T>(LinkedList<T> list, T o, int keep) where T : class
    {
        lock (RecentLock)
        {
            list.Remove(o);
            list.AddFirst(o);
            while (list.Count > keep) list.RemoveLast();
        }
    }

    /// <summary>Forgets every grid held in memory (the tests' fresh client; the disk cache stays).</summary>
    public static void ForgetMemory()
    {
        Grids.Clear(); Packs.Clear(); Keys.Clear();
        lock (RecentLock) { RecentGrids.Clear(); RecentPacks.Clear(); }
    }

    /// <summary>The grid of this hash if it is in memory.</summary>
    public static GroundGrid? Held(byte[] hash) => Grids.TryGetValue(Hex(hash), out var w) && w.TryGetTarget(out var g) ? g : null;

    /// <summary>The packed bytes of the grid of this hash, from memory or the cache; null if this machine does not have it.</summary>
    public static byte[]? FindPacked(byte[] hash)
    {
        string hex = Hex(hash);
        if (Packs.TryGetValue(hex, out var wp) && wp.TryGetTarget(out var p)) return p;
        if (Held(hash) is { } g && g.Packed() is { IsCompletedSuccessfully: true } t) return t.Result;
        if (Cache?.Invoke()?.Read(Kind, hex) is [{ } blob]) { Packs[hex] = new(blob.Data); Hold(RecentPacks, blob.Data, KeptPacks); return blob.Data; }
        return null;
    }

    /// <summary>Whether this machine has the grid of this hash (in memory or in the cache).</summary>
    public static bool Has(byte[] hash) => Held(hash) is not null || FindPacked(hash) is not null;

    /// <summary>
    /// Keeps packed bytes that hash to <paramref name="hash"/> (a download, checked by the caller): in memory, and in the cache on the pool.
    /// </summary>
    public static void KeepPacked(byte[] hash, byte[] packed)
    {
        string hex = Hex(hash);
        Packs[hex] = new(packed);
        Hold(RecentPacks, packed, KeptPacks);
        if (Cache?.Invoke() is { } c) Task.Run(() => c.Write(Kind, hex, [new BakeCache.Blob(0, GroundGrid.Format, packed)]));
    }

    /// <summary>The grid of this hash for the map of <paramref name="tiles"/>: held, or opened from its packed bytes; null if this machine lacks it or they do not fit.</summary>
    public static GroundGrid? Open(byte[] hash, TerrainTiles tiles)
    {
        // a grid held for another map is not this one's, whatever hash it is asked by (its heights are that map's)
        if (Held(hash) is { } g) return g.Fits(tiles) ? g : null;
        if (FindPacked(hash) is not { } packed) return null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var opened = GroundGrid.Open(packed, tiles, hash);
        if (opened is null) { Log?.Invoke($"ground grid {GroundHash.Short(hash)}: its bytes do not open for this map"); return null; }
        Interlocked.Increment(ref Opened);
        Log?.Invoke($"ground grid {opened.ShortHash}: opened in {clock.ElapsedMilliseconds} ms ({packed.Length / 1024} KiB)");
        Remember(opened);
        return opened;
    }

    private static void Remember(GroundGrid g)
    {
        Grids[Hex(g.Hash)] = new WeakReference<GroundGrid>(g);
        Hold(RecentGrids, g, KeptGrids);
    }

    /// <summary>The key a grid built here from a surface is kept by (the surface's bake key and everything else that shapes it).</summary>
    public static string KeyOf(string surfaceKey)
    {
        using var k = new BakeCache.Key("ground-grid");
        k.Add(GroundGrid.Format).Add(surfaceKey).Add(TerrainSurface.ShapeKey).Add(typeof(GroundGrid).Assembly.ManifestModule.ModuleVersionId.ToString());
        return k.Finish()[..32];
    }

    /// <summary>
    /// This machine's own grid of a smoothed surface: the one built from the same inputs before (in memory, else in the cache), else built
    /// now from <paramref name="surface"/> (asked for only then) over the cores and kept. <paramref name="surfaceKey"/> null (an edited
    /// surface): built every time, not kept by key.
    /// </summary>
    public static GroundGrid Local(string? surfaceKey, TerrainTiles tiles, Func<ITerrainSurface> surface)
    {
        string? key = surfaceKey is null ? null : KeyOf(surfaceKey);
        if (key is not null)
        {
            if (Keys.TryGetValue(key, out var hex) && Open(Convert.FromHexString(hex), tiles) is { } known) return known;
            if (Cache?.Invoke()?.Read(KeyKind, key) is [{ Data.Length: 32 } h] && Open(h.Data, tiles) is { } kept)
            {
                Keys[key] = Hex(h.Data);
                Interlocked.Increment(ref Read);
                Log?.Invoke($"ground grid {kept.ShortHash}: read back ({kept.Chunks} chunks)");
                return kept;
            }
        }
        var s = surface();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var g = GroundGrid.Build(DrawnGround.Of(s) ?? new DrawnGround(s, tiles), tiles);
        Interlocked.Increment(ref Built);
        Log?.Invoke($"ground grid {g.ShortHash}: built in {clock.ElapsedMilliseconds} ms ({g.Chunks} chunks)");
        Remember(g);
        if (key is not null)
        {
            Keys[key] = Hex(g.Hash);
            if (Cache?.Invoke() is { } c)
                g.Packed().ContinueWith(t =>
                {
                    if (!t.IsCompletedSuccessfully) return;
                    if (c.Write(Kind, Hex(g.Hash), [new BakeCache.Blob(0, GroundGrid.Format, t.Result)]))
                        c.Write(KeyKind, key, [new BakeCache.Blob(0, 0, g.Hash)]);
                }, TaskScheduler.Default);
        }
        return g;
    }
}
