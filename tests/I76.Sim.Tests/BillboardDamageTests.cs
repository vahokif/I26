using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Bwd2;
using I76.Formats.Vfs;
using I76.Sim.Collision;
using I76.Sim.Damage;
using I76.Sim.Math;
using I76.Sim.Missions;
using I76.Sim.Weapons;
using Xunit;

namespace I76.Sim.Tests;

/// <summary>
/// The roadside billboards (aobilbd0..e): four posts and a board, each its own type-2 node of 50 HP, all children of the
/// placement. A round goes to the node it meets, at the player's difficulty factor (Wimp x2, Champion x1, Badass x0.75), and
/// the board dies on the first hit larger than what it has left; the posts stand (only the root is flagged, which then
/// refuses splash). Measured in the original game, a round of each weapon fired level at the board's middle from 6 m (T01,
/// one billboard per weapon placed as Struct1, the difficulty written each frame):
///
/// | | 30cal | 50cal | 7.62mm | 20mm | 25mm | 30mm | EZK | HE | WP | Cluster |
/// |---|---|---|---|---|---|---|---|---|---|---|
/// | Wimp | 2 | 2 | 2 | 1 | 1 | 1 | 2 | 1 | 1 | 1, the posts stand |
/// | Champion | 4 | 3 | 3 | 2 | 1 | 1 | 3 | 2 | 2 | 1, its bomblets' splash empties the root: all of it goes |
/// | Badass | 5 | 3 | 3 | 2 | 2 | 1 | 3 | 2 | 2 | 1, as Champion |
///
/// Placed as a Sign, any mortar's splash throws the placement whole; a direct hit that killed the board first leaves it
/// behind (Wimp's HE, WP and cluster), EZK's 50 at Wimp leaves the board at 0 and it flies with the posts.
/// </summary>
public class BillboardDamageTests
{
    private static string? InstallDir =>
        Environment.GetEnvironmentVariable("I76_INSTALL") is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    private const float Tick = 102f / 2048;

    private static GizmoDef Gizmo(AssetVfs vfs, string file) => GizmoDef.Read(file, vfs.Read(file))!;

    private static (MissionSetup Setup, StaticObject Board, AssetVfs Vfs) Map(uint type, int difficulty)
    {
        var (s, _) = ClassIdTests.Build("t01.msn", ("aobilbd1", type, 4100, 36700, 0));
        s.Combat.Difficulty = difficulty;
        return (s, s.Statics.Objects.Single(o => o.Name == "aobilbd1"), new AssetVfs(new GameInstall(InstallDir!)));
    }

    private static int Board(StaticObject o) => o.Nodes.FindIndex(n => n.Name == "AO1_SGN1");

    /// <summary>One round of the gizmo's at its own speed, level from 6 m in front of the board's middle, stepped until spent.</summary>
    private static void Fire(MissionSetup s, StaticObject o, GizmoDef g)
    {
        var at = o.Origin + new Vector3(4.61f, 3.93f, 0.06f);
        var r = new Round
        {
            Kind = g.Kind, Shooter = s.World.Player!, Def = g, Ord = g.Ordnance!, Pos = at + new Vector3(0, 0, 6.06f),
            Rot = new Rows(-Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ), LocalVel = new Vector3(0, 0, g.Speed),
            Life = 5, Age = 3, Travelled = 100, Damage = (int)g.Damage,
        };
        s.Combat.Rounds.Add(r);
        for (int k = 0; k < 10 && s.Combat.Rounds.Contains(r); k++) s.Combat.Frame(Tick);
        // the cluster's bomblets: they go off within about a second
        for (int k = 0; k < 50; k++) s.Combat.Frame(Tick);
    }

    /// <summary>Rounds fired until the board dies (0: not within 8).</summary>
    private static int ToKill(MissionSetup s, StaticObject o, GizmoDef g)
    {
        int b = Board(o);
        for (int shot = 1; shot <= 8; shot++)
        {
            Fire(s, o, g);
            if (o.Nodes[b].Destroyed) return shot;
        }
        return 0;
    }

    [Theory]
    [InlineData("gmlight.gdf", 0, 2)]
    [InlineData("gmlight.gdf", 1, 4)]
    [InlineData("gmlight.gdf", 2, 5)]
    [InlineData("gmmedium.gdf", 0, 2)]
    [InlineData("gmmedium.gdf", 1, 3)]
    [InlineData("gmmedium.gdf", 2, 3)]
    [InlineData("gmheavy.gdf", 0, 2)]
    [InlineData("gmheavy.gdf", 1, 3)]
    [InlineData("gmheavy.gdf", 2, 3)]
    [InlineData("gclight.gdf", 0, 1)]
    [InlineData("gclight.gdf", 1, 2)]
    [InlineData("gclight.gdf", 2, 2)]
    [InlineData("gcmedium.gdf", 0, 1)]
    [InlineData("gcmedium.gdf", 1, 1)]
    [InlineData("gcmedium.gdf", 2, 2)]
    [InlineData("gcheavy.gdf", 0, 1)]
    [InlineData("gcheavy.gdf", 1, 1)]
    [InlineData("gcheavy.gdf", 2, 1)]
    [InlineData("gezkill.gdf", 0, 2)]
    [InlineData("gezkill.gdf", 1, 3)]
    [InlineData("gezkill.gdf", 2, 3)]
    [InlineData("ggrenade.gdf", 0, 1)]
    [InlineData("ggrenade.gdf", 1, 2)]
    [InlineData("ggrenade.gdf", 2, 2)]
    [InlineData("gwhiteph.gdf", 0, 1)]
    [InlineData("gwhiteph.gdf", 1, 2)]
    [InlineData("gwhiteph.gdf", 2, 2)]
    public void TheBoardTakesTheOriginalsRoundsAndThePostsStand(string gdf, int difficulty, int rounds)
    {
        if (InstallDir is null) return;
        var (s, o, vfs) = Map(2, difficulty);
        Assert.All(o.Nodes, n => Assert.Equal((2u, 50), (n.Type, n.MaxHp)));
        Assert.Equal(rounds, ToKill(s, o, Gizmo(vfs, gdf)));
        // the board's death flags the root (a direct child of it), and that is all: the posts stand, whole
        Assert.True(o.Destroyed);
        Assert.All(o.Nodes.Where(n => n.Name != "AO1_SGN1"), n => Assert.False(n.Destroyed, n.Name));
        Assert.All(o.Nodes.Where(n => n.Name != "AO1_SGN1"), n => Assert.Equal(50, n.Hp));
    }

    /// <summary>The four structure class ids: the nodes keep their own type 2, so the counts are the same.</summary>
    [Theory]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(0xbu)]
    [InlineData(0xcu)]
    public void EveryStructureClassIdTakesTheSameRounds(uint type)
    {
        if (InstallDir is null) return;
        foreach (var (gdf, rounds) in new[] { ("gmlight.gdf", 2), ("gcheavy.gdf", 1), ("gezkill.gdf", 2), ("ggrenade.gdf", 1) })
        {
            var (s, o, vfs) = Map(type, 0);
            Assert.Equal(rounds, ToKill(s, o, Gizmo(vfs, gdf)));
            Assert.All(o.Nodes.Where(n => n.Name != "AO1_SGN1"), n => Assert.False(n.Destroyed, $"{type:x} {gdf} {n.Name}"));
        }
    }

    /// <summary>
    /// The cluster bomb: at Wimp its 90 kills the board, the root is flagged and refuses the bomblets' splash, so the posts
    /// stand. At Champion and Badass the board outlives the hit (5, 17), the root still takes splash, and the hit's own and
    /// the bomblets' 45 each (at least nine of them) empty its 400: the board and all four posts go.
    /// </summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public void AClusterBombBreaksTheBoardOrAllOfIt(int difficulty, bool all)
    {
        if (InstallDir is null) return;
        var (s, o, vfs) = Map(2, difficulty);
        Fire(s, o, Gizmo(vfs, "gcluster.gdf"));
        Assert.True(o.Destroyed);
        Assert.True(o.Nodes[Board(o)].Destroyed);
        Assert.All(o.Nodes.Where(n => n.Name != "AO1_SGN1"), n => Assert.Equal(all, n.Destroyed));
    }

    /// <summary>
    /// Placed as a Sign: the direct hit goes first, to the board's own slot, then the round's splash to the root's, the sign
    /// slot, which throws the placement. Wimp's HE kills the board first: it breaks, the posts fly. EZK's 50 leaves it at 0, and
    /// Badass's HE at 17: the board flies with them.
    /// </summary>
    [Theory]
    [InlineData("ggrenade.gdf", 0, true)]
    [InlineData("gwhiteph.gdf", 0, true)]
    [InlineData("gcluster.gdf", 0, true)]
    [InlineData("gezkill.gdf", 0, false)]
    [InlineData("ggrenade.gdf", 2, false)]
    public void AsASignAMortarThrowsTheWholePlacement(string gdf, int difficulty, bool boardBroken)
    {
        if (InstallDir is null) return;
        var (s, o, vfs) = Map(4, difficulty);
        s.Damage.Events.Clear();
        Fire(s, o, Gizmo(vfs, gdf));
        Assert.True(o.Thrown);
        Assert.Equal(boardBroken, o.Nodes[Board(o)].Destroyed);
        Assert.All(o.Nodes.Where(n => n.Name != "AO1_SGN1"), n => Assert.False(n.Destroyed, n.Name));
        // the board's death came before the throw, so the view breaks it before the placement flies
        var ev = s.Damage.Events;
        int dead = ev.FindIndex(e => e is StructureDestroyed), thrown = ev.FindIndex(e => e is SignKnocked);
        Assert.True(thrown >= 0);
        Assert.True(boardBroken ? dead >= 0 && dead < thrown : dead < 0);
    }

    /// <summary>The board's SCHK: five pieces registered on AO1_SGN1, placed in the billboard's frame (the board spans x 0..9.2).</summary>
    [Fact]
    public void TheBoardBreaksIntoItsFivePieces()
    {
        if (InstallDir is null) return;
        var vfs = new AssetVfs(new GameInstall(InstallDir));
        var pieces = new Bwd2File(vfs.Read("aobilbd1.sdf")).ChunkPieces();
        Assert.Equal(["AOC1SGN1", "AOC2SGN1", "AOC3SGN1", "AOC4SGN1", "AOC5SGN1"], pieces.Select(p => p.Name));
        Assert.All(pieces, p => Assert.Equal("AO1_SGN1", p.Node));
        Assert.Equal(0.9073f, pieces[0].Transform.Translation[0], 3);
        Assert.Equal(3.9269f, pieces[0].Transform.Translation[1], 3);
        Assert.Equal(7.612f, pieces[4].Transform.Translation[0], 3);
        Assert.All(pieces, p => Assert.NotNull(vfs.TryRead(p.Name + ".geo")));
        // every stock billboard has the same five on its board
        foreach (var c in "023456789abcde")
            Assert.Equal(5, new Bwd2File(vfs.Read($"aobilbd{c}.sdf")).ChunkPieces().Count(p => p.Node == $"AO1_SGN{char.ToUpperInvariant(c)}"));
        // the debris every destroyed node throws besides
        Assert.NotNull(vfs.TryRead("chunk1.geo"));
        Assert.NotNull(vfs.TryRead("chunk2.geo"));
    }

    /// <summary>A piece's throw: 0.75 x its offset from the node's origin, held between 4 and 20 by steps of 1.25 and 0.75; straight up at 10 from the origin itself.</summary>
    [Fact]
    public void APieceIsThrownAwayFromItsNodesOrigin()
    {
        Assert.Equal(new Vector3(0, 10, 0), ThrownPiece.PieceLaunch(Vector3.Zero));
        // the board's left piece, 3.706 m left of its middle: 2.78, then 3.47, then 4.34 to the left
        var v = ThrownPiece.PieceLaunch(new Vector3(0.9073f - 4.6135f, 0, 0));
        Assert.Equal(-3.7062f * 0.75f * 1.25f * 1.25f, v.X, 4);
        Assert.Equal(0, v.Y);
        // 100 m out: 75, then 0.75 until within 20 (17.80)
        Assert.Equal(75f * MathF.Pow(0.75f, 5), ThrownPiece.PieceLaunch(new Vector3(100, 0, 0)).X, 3);
        Assert.Equal(6f, ThrownPiece.PieceLaunch(new Vector3(0, 8, 0)).Y, 5);
    }
}
