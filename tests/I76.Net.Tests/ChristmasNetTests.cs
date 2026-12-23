using I76.Formats.Festive;
using I76.Net;
using I76.Server;
using I76.ServerTool;
using I76.Sim.Session;
using I76.Sim.Trip;
using I76.Sim.Vehicles;
using I76.Sim.Weapons;
using Xunit;

namespace I76.Net.Tests;

/// <summary>
/// The Christmas extras in a network melee (docs/hidden-content.md §7, protocol 36): the host's word decides and reaches the clients; a sleigh, its presents
/// and its snowballs are the same on every machine, and a savestate and a host migration carry them.
/// </summary>
public partial class CombatEffectsTests
{
    private static MeleeHost ChristmasHost(string install, bool hidden, bool unlocked, WeaponRestrictions? restrictions = null) =>
        new(new ServerOptions { Install = install, Arena = "m01", Seed = 3, AllowHidden = hidden, ChristmasUnlocked = unlocked, Restrictions = restrictions ?? WeaponRestrictions.None });

    private static readonly DateTime December = new(2026, 12, 24), July = new(2026, 7, 4);

    /// <summary>
    /// They play only with the host's Hidden Weapons &amp; Cars on and unlocked there: off in December, refused; on in December, let in; on in July,
    /// refused; on in July with the password, let in.
    /// </summary>
    [Theory]
    [InlineData(false, true, false, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(true, false, true, true)]
    [InlineData(false, false, true, false)]
    public void TheyNeedTheHostsHiddenWeaponsAndCarsAndTheUnlock(bool hidden, bool december, bool typed, bool allowed)
    {
        if (HostTests.InstallDir is not { } install) return;
        var host = ChristmasHost(install, hidden, Christmas.Unlocked(null, typed, december ? December : July));
        var seat = host.Join("a", "vppirna1.vcf", 0);
        Assert.Equal(allowed, host.Options.ChristmasOut);
        Assert.Equal(allowed, host.AcceptFor(seat).Christmas);
        Assert.Equal(allowed, host.CheckJoin("vsleigh1.vcf", null) is null);
        Assert.Equal(allowed, host.BotChoice("vsleigh:2") is not null);
        var armed = host.CheckJoin("vppirna2.vcf", Variant(host.Vfs, "gsnowbal.gdf"));
        if (allowed) Assert.Null(armed); else Assert.Contains("put away", armed);
    }

    [Fact]
    public void TheHostsWordDecidesTheChristmasExtras()
    {
        if (HostTests.InstallDir is not { } install) return;
        var off = ChristmasHost(install, hidden: false, unlocked: true);
        var on = ChristmasHost(install, hidden: true, unlocked: true);
        var own = TripCar.FromVcf(on.Vfs.Read("vsleigh2.vcf"));
        own.Variant = "Mine";
        var armed = Variant(on.Vfs, "gsnowbal.gdf");
        Assert.Contains("put away", off.CheckJoin("vsleigh1.vcf", null));
        Assert.Contains("put away", off.CheckJoin("vsleigh9.vcf", own.ToVcf()));
        Assert.Contains("put away", off.CheckJoin("vppirna2.vcf", armed));
        Assert.Null(off.BotChoice("vsleigh"));
        for (int n = 1; n <= Christmas.Variants.Length; n++) Assert.Null(on.CheckJoin($"vsleigh{n}.vcf", null));
        Assert.Null(on.CheckJoin("vsleigh9.vcf", own.ToVcf()));
        Assert.Null(on.CheckJoin("vppirna2.vcf", armed));
        Assert.Equal("vsleigh1.vcf", on.BotChoice("vsleigh"));      // by name: every machine makes the same file
        // its restrictions hold for them too
        var no = ChristmasHost(install, true, true, WeaponRestrictions.Parse("gpresent", on.Vfs, out _)!);
        Assert.Contains("Present Dropper", no.CheckJoin("vsleigh1.vcf", null));
        // no bot is given one unasked
        Assert.DoesNotContain(on.OfferedModels, Christmas.IsCar);
    }

    [Fact]
    public void TheHostsWordGoesOverTheWire()
    {
        foreach (bool? said in new bool?[] { null, false, true })
        {
            var w = new NetWriter();
            new SessionInfo(7, Protocol.Version, "Xmas", "m01", 1, 8, false, false, 0, 0, false, [], Christmas: said).Write(w);
            var back = SessionInfo.TryRead(w.Span)!;
            Assert.Equal(said, back.Christmas);
            Assert.Equal(said != false, back.MayBringChristmas);
        }
        foreach (bool on in new[] { false, true })
        {
            var w = new NetWriter();
            new JoinAccept(2, 17, "m05", 1234, "vppirna1.vcf", false, 0, 0, 5, [], []) { Christmas = on }.Write(w);
            var r = new NetReader(w.Span);
            Assert.Equal((byte)MsgType.JoinAccept, r.U8());
            Assert.Equal(on, JoinAccept.Read(ref r).Christmas);
            Assert.Equal(0, r.Remaining);
        }
    }

    [Theory]
    [InlineData("2026-12-24", null, true)]
    [InlineData("2026-11-24", null, false)]
    [InlineData("2026-12-24", "0", false)]
    [InlineData("2026-11-24", "1", true)]
    [InlineData("2026-07-24", null, true, "--hohoho")]
    [InlineData("2026-12-24", null, true, "--hidden")]
    [InlineData("2026-07-24", "0", false, "--hohoho", "--hidden")]
    public void AServerUnlocksThemByItsDateOrHohoho(string day, string? environment, bool on, params string[] args) =>
        Assert.Equal(on, ServerSwitches.Christmas(args, environment, DateTime.Parse(day, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void HohohoWithoutHiddenSaysWhatIsMissing()
    {
        Assert.Contains("--hidden", ServerSwitches.ChristmasNotice(["--hohoho"]));
        Assert.DoesNotContain('\n', ServerSwitches.ChristmasNotice(["--hohoho"])!);
        Assert.Null(ServerSwitches.ChristmasNotice(["--hohoho", "--hidden"]));
        Assert.Null(ServerSwitches.ChristmasNotice([]));
    }

    /// <summary>A round asks the host's word again; a successor (its options come over as JSON) keeps the game's and asks nobody.</summary>
    [Fact]
    public void ARoundAsksAgainAndASuccessorKeepsTheGamesRule()
    {
        bool unlocked = true;
        var o = new ServerOptions { Install = "", Arena = "m01", AllowHidden = true, ChristmasUnlocked = true, AskChristmas = () => unlocked };
        var how = new System.Text.Json.JsonSerializerOptions { IncludeFields = true };
        var successor = System.Text.Json.JsonSerializer.Deserialize<ServerOptions>(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(o, how), how)!;
        Assert.True(successor.ChristmasOut);
        Assert.Null(successor.AskChristmas);
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(o with { Install = install, Port = 0, Rounds = true });
        Assert.True(server.Options.ChristmasOut);
        unlocked = false;
        server.StartNextRound();
        Assert.False(server.Options.ChristmasOut);
        unlocked = true;
        server.StartNextRound();
        Assert.True(server.Options.ChristmasOut);
    }

    /// <summary>A sleigh's presents and snowballs on another player's machine, and its own prediction of the sleigh against the server's.</summary>
    [Fact]
    public void ASleighIsTheSameOnEveryMachine()
    {
        if (HostTests.InstallDir is not { } install) return;
        var host = ChristmasHost(install, hidden: true, unlocked: true);
        var a = host.Join("a", "vsleigh1.vcf", 0);
        var b = host.Join("b", "vppirna1.vcf", 0);
        Assert.True(host.AcceptFor(b).Christmas);
        var ca = Connect(host, a, HostTests.Mirror("m01"));
        var cb = Connect(host, b, HostTests.Mirror("m01"));
        var rig = new Rig(host, late: 2);
        rig.Clients.Add(ca);
        rig.Clients.Add(cb);
        var drop = Key(a.Player.Car, w => Christmas.IsPresent(w.Def));
        var throwIt = Key(a.Player.Car, w => Christmas.IsSnowball(w.Def) && w.Style != 3);
        bool flew = false;
        for (int i = 0; i < 80; i++)
        {
            rig.Tick(c => c == ca ? new CarInput { Buttons = CarButtons.ThrottleUp | drop | throwIt } : default);
            flew |= cb.Combat.Rounds.Any(r => Christmas.IsSnowball(r.Def));
        }
        Assert.True(flew, "no snowball on the other machine");
        int presents = host.Setup.Combat.Rounds.Count(r => Christmas.IsPresent(r.Def));
        Assert.True(presents >= 3, $"{presents} presents");
        Assert.InRange(cb.Combat.Rounds.Count(r => Christmas.IsPresent(r.Def)), presents - 1, presents);
        var seen = cb.Mirror.Car(a.CarSerial)!;
        Assert.Equal("vsleigh1.vcf", seen.Definition);
        Assert.Equal(a.Player.Car.P.Mass, seen.P.Mass);
        // the numbers the wrappings go by are the server's on both
        var numbers = host.Setup.Combat.Rounds.Where(r => Christmas.IsPresent(r.Def)).Select(r => r.NetId).ToHashSet();
        output.WriteLine($"{presents} presents, server ids {string.Join(",", numbers)}, b's {string.Join(",", cb.Combat.Rounds.Where(r => Christmas.IsPresent(r.Def)).Select(r => r.NetId))}");
        // the driver's own machine moves the sleigh as the server does
        for (int i = 0; i < 20; i++) rig.Tick(_ => default);
        var at = ca.Mirror.Own!.Vehicle.Pos.ToVector3();
        Assert.InRange((at - a.Player.Car.Pos.ToVector3()).Length(), 0f, 0.5f);
    }
}
