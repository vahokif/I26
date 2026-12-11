using System.Numerics;
using I76.Formats.Bwd2;
using I76.Formats.Vfs;
using I76.Net;
using I76.Server;
using I76.Sim.Session;
using I76.Sim.Vehicles;
using I76.Sim.Weapons;
using Xunit;

namespace I76.Net.Tests;

public partial class CombatEffectsTests
{
    /// <summary>The car's Landmines swapped for the Craterizer in place (the server's car and the client's copy of it alike).</summary>
    private static void Craterizer(Vehicle car, GizmoDef def)
    {
        var a = car.Armory!;
        int i = a.LoadOrder.FindIndex(w => w.Def.Kind == 0xf);
        Assert.True(i >= 0, "the car has no Landmines");
        a.LoadOrder[i] = Armory.Mount(def, a.LoadOrder[i].Hardpoint);
        a.Sort();
    }

    /// <summary>
    /// A Craterizer bomb dropped in a network melee (the Craterizer, docs/deviations.md): the server blows it and stamps the crater; the
    /// client hears of it by the blast's impact alone (no message of its own) and stamps the same crater in its copy of the arena, so
    /// its own car's prediction drives on the same ground: the two grounds agree to the bit round it. With Smooth Terrain both stand on
    /// the host's ground grid, the crater on it: the ground in the bowl is the grid's less the crater's depth.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AClientStampsTheServersCrater(bool smooth)
    {
        if (HostTests.InstallDir is not { } install) return;
        var vfs = new AssetVfs(new GameInstall(install));
        var def = GizmoDef.Read(CutWeapons.CraterizerFile, vfs.Read(CutWeapons.CraterizerFile))!;
        var host = new MeleeHost(new ServerOptions { Install = install, Arena = "m01", Seed = 3, SmoothTerrain = smooth });
        var seat = host.Join("a", "vppirna1.vcf", 0);
        var c = Connect(host, seat, HostTests.Mirror("m01"));
        var rig = new Rig(host, late: 4);
        rig.Clients.Add(c);
        Craterizer(seat.Player.Car, def);
        rig.Tick(_ => default);
        Craterizer(c.Mirror.Own!.Vehicle, def);
        var key = Key(seat.Player.Car, w => w.Def.Kind == Combat.CraterKind);
        int t = 0;
        CarInput Input(Client _) => new() { Buttons = CarButtons.ThrottleUp | (t is 10 or 11 ? key : 0) };
        for (; t < 140; t++) rig.Tick(Input);
        var server = host.Setup.World.Craters!;
        var client = c.Mirror.Setup.World.Craters!;
        var crater = Assert.Single(server.Stamps);
        Assert.Equal(server.Stamps, client.Stamps);
        Assert.Contains(rig.Impacts[c], i => i.Kind == Combat.CraterKind);
        for (float dx = -9; dx <= 9; dx += 1.5f)
            for (float dz = -9; dz <= 9; dz += 1.5f)
            {
                double x = crater.X + dx, z = crater.Z + dz;
                Assert.Equal(host.Setup.World.Ground.Query(x, 200, z), c.Mirror.Setup.World.Ground.Query(x, 200, z));
            }
        var grid = I76.Sim.SimWorld.TerrainOf(c.Mirror.Setup.World.Ground)!.Grid;
        Assert.Equal(smooth, grid is not null);
        if (grid is not null)
        {
            Assert.True(grid.TryQuery(crater.X, crater.Z, out float bare, out _));
            Assert.Equal(bare - Combat.CraterDepth, c.Mirror.Setup.World.Ground.Query(crater.X, 200, crater.Z).Height, 3);
        }
        output.WriteLine($"crater at {crater.X:0.00}, {crater.Z:0.00} on the server and the client");
    }

    /// <summary>
    /// A crater's impact goes to every client however far its car is (the event interest's 600 m is for what is only seen and
    /// heard): a client stamps the crater from it, and one that missed it would drive on flat ground where the server's cars meet
    /// a hole. A blast that made no crater is only seen and heard.
    /// </summary>
    [Fact]
    public void AFarClientIsSentTheCrater()
    {
        var far = new Vector3(3000, 0, 0);
        bool For(NetEvent e) => EventInterest.Relevant(e, Vector3.Zero, 1, _ => null);
        Assert.True(For(new ImpactEvent("x", "y", far, 0, (byte)Combat.CraterKind, far, Vector3.UnitY, -Vector3.UnitY)));
        Assert.False(For(new ImpactEvent("x", "y", far, 0, (byte)Combat.CraterKind, far, Vector3.Zero, -Vector3.UnitY)));
    }

    private static bool CraterImpact(NetEvent e) => e is ImpactEvent { RoundKind: (byte)Combat.CraterKind };

    /// <summary>
    /// A client that joins after craters were made (or comes back) is sent them by the server, to it alone: its copy of the arena
    /// then has the server's craters and ground, the batch is older than its stale window (stamped, nothing drawn or played), and
    /// the client that was there all along is sent nothing (a second stamp would deepen its craters). Over real connections.
    /// </summary>
    [Fact]
    public void AJoinerGetsTheCratersAlreadyMade()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Install = install, Arena = "m01", Port = 0 });
        server.Start();
        static MeleeClient Join(NetMeleeServer server, string name)
        {
            var c = new MeleeClient();
            c.Connect("127.0.0.1", server.Port, name, "vppirna1.vcf");
            return c;
        }
        static void Pump(Func<bool> until, params MeleeClient[] clients)
        {
            for (int t = 0; t < 1500 && !until(); t++) { foreach (var c in clients) c.Poll(); Thread.Sleep(10); }
        }
        using var alice = Join(server, "Alice");
        Pump(() => alice.State == ClientState.Joined, alice);
        Assert.Equal(ClientState.Joined, alice.State);
        // two craters while Alice drives (a crater takes a bomb's drop and its 4 s fuse: the game has run a while)
        Pump(() => server.Invoke(h => h.Tick) > (uint)SimRate.Default.TicksFor(5f), alice);
        var made = server.Invoke(h =>
        {
            var p = h.Seats[0].Player.Car.Pos.ToVector3();
            var w = h.Setup.World.Craters!;
            Combat.StampCrater(w, p + new Vector3(30, 0, 0), true);
            Combat.StampCrater(w, p + new Vector3(-25, 0, 12), true);
            return w.Stamps.ToArray();
        });
        using var bob = Join(server, "Bob");
        Pump(() => bob.State == ClientState.Joined && bob.Events.SelectMany(b => b.Events).Any(CraterImpact), bob, alice);
        var batch = Assert.Single(bob.Events, b => b.Events.Any(CraterImpact));
        var mirror = new ClientWorld(HostTests.Mirror("m01"), bob.Accept!);
        Assert.True(batch.Tick + mirror.StaleTicks < server.Invoke(h => h.Tick), "the craters' batch is within the client's stale window");
        for (int t = 0; t < 400 && mirror.Setup.World.Craters!.Count < made.Length; t++) { bob.Poll(); mirror.Advance(.02, bob); Thread.Sleep(5); }
        Assert.Equal(made, mirror.Setup.World.Craters!.Stamps);
        foreach (var crater in made)
            for (float dx = -9; dx <= 9; dx += 3f)
                for (float dz = -9; dz <= 9; dz += 3f)
                {
                    double x = crater.X + dx, z = crater.Z + dz;
                    Assert.Equal(server.Invoke(h => h.Setup.World.Ground.Query(x, 200, z)), mirror.Setup.World.Ground.Query(x, 200, z));
                }
        Pump(() => false, alice);
        Assert.DoesNotContain(alice.Events.SelectMany(b => b.Events), CraterImpact);
    }
}
