using System.Diagnostics;
using System.Net;
using System.Numerics;
using I76.Net;
using I76.Server;
using I76.Sim.Session;
using LiteNetLib;
using Xunit;
using Xunit.Abstractions;

namespace I76.Net.Tests;

/// <summary>
/// Garbage on the wire: every message type, cut short at every length and with bytes changed, is rejected (a <see cref="WireException"/>,
/// which the receivers count as malformed), never another exception. On the server an exception out of a message ended its thread, the
/// game for everyone; on a client it escaped the poll (and LiteNetLib then handed the poll's other messages over out of order).
/// </summary>
[Collection("GroundGrids")]
public class FuzzTests(ITestOutputHelper output)
{
    private static NetReader R(byte[] d, NameTable? names = null) => new(d.AsSpan(1)) { Names = names };

    /// <summary>Each message type as its receiver reads it, after the type byte.</summary>
    private static readonly Dictionary<MsgType, Action<byte[]>> Parsers = new()
    {
        [MsgType.JoinAccept] = d => { var r = R(d); JoinAccept.Read(ref r); },
        [MsgType.Input] = d => { var r = R(d); InputMessage.Read(ref r); },
        [MsgType.Snapshot] = d => { var r = R(d); new SnapshotDecoder(SimRate.Default).Read(ref r); },
        [MsgType.Events] = d => { var r = R(d, new NameTable()); EventBatch.Read(ref r); },
        [MsgType.Scoreboard] = d => { var r = R(d); Scoreboard.Read(ref r, []); },
        [MsgType.Chat] = d => { var r = R(d); r.Str(); },
        [MsgType.MapOffer] = d => { var r = R(d); MapOffer.Read(ref r); },
        [MsgType.MapRequest] = d => { var r = R(d); MapRequest.Read(ref r); },
        [MsgType.MapChunk] = d => { var r = R(d); MapChunk.Read(ref r); },
        [MsgType.MapReady] = d => { var r = R(d); r.Bytes(32); },
        [MsgType.NextRound] = d => { var r = R(d); r.Str(); },
        [MsgType.CarQuery] = d => { var r = R(d); CarQuery.Read(ref r); },
        [MsgType.Cars] = d => { var r = R(d); CarList.Read(ref r); },
        [MsgType.Reconfigure] = d => { var r = R(d); Reconfigure.Read(ref r); },
        [MsgType.ReconfigureAnswer] = d => { var r = R(d); ReconfigureAnswer.Read(ref r); },
        [MsgType.MovieDone] = d => { var r = R(d); r.Str(); },
        [MsgType.LobbyState] = d => { var r = R(d); LobbyState.Read(ref r); },
        [MsgType.LobbySet] = d => { var r = R(d); LobbySet.Read(ref r); },
        [MsgType.LobbyStart] = d => { var r = R(d); LobbyStart.Read(ref r); },
        [MsgType.LobbyChat] = d => { var r = R(d); LobbyChat.Read(ref r); },
        [MsgType.LobbyName] = d => { var r = R(d); LobbyName.Read(ref r); },
        [MsgType.Voice] = d => { var r = R(d); VoicePacket.ReadUp(ref r, 1); },
        [MsgType.VoiceFrom] = d => { var r = R(d); VoicePacket.ReadDown(ref r); },
        [MsgType.VoiceMuted] = d => { var r = R(d); r.Bool(); },
        [MsgType.VoiceIgnore] = d => { var r = R(d); VoiceIgnore.Read(ref r); },
        [MsgType.GroundOffer] = d => { var r = R(d); GroundOffer.Read(ref r); },
        [MsgType.GroundRequest] = d => { var r = R(d); GroundRequest.Read(ref r); },
        [MsgType.GroundChunk] = d => { var r = R(d); GroundChunk.Read(ref r); },
        [MsgType.GroundReady] = d => { var r = R(d); r.Bytes(32); },
        [MsgType.HostCandidate] = d => { var r = R(d); HostCandidate.Read(ref r); },
        [MsgType.Successor] = d => { var r = R(d); SuccessorInfo.Read(ref r); },
    };

    private static byte[] Msg(Action<NetWriter> write)
    {
        var w = new NetWriter { Names = new NameTable() };
        write(w);
        return w.ToArray();
    }

    /// <summary>One of each message type, as the game writes them (the parsers' cases without an install).</summary>
    private static IEnumerable<byte[]> Samples()
    {
        var hash = Enumerable.Range(0, 32).Select(i => (byte)(i * 7 + 1)).ToArray();
        var cars = new[] { new CarInfo(5, "vppirna1.vcf", 1, 0, "Ann", null, [1, 2, 3]), new CarInfo(7, "vcgcour1.vcf", -1, 1, "") };
        yield return Msg(new JoinAccept(1, 7, "m01", 99, "vppirna1.vcf", false, 5, 300, 5, cars, [new StructureState(3, [1, 0, 1])])
        { GroundHash = hash, SmoothTerrain = true }.Write);
        yield return Msg(new InputMessage(40, [new CarInput { Buttons = CarButtons.ThrottleUp }, new CarInput()], 33).Write);
        yield return Msg(w => new EventBatch(9, [new KilledEvent(5, true, Before: true), new ChatEvent(1, "hi"),
            new ImpactEvent("explode1", "boom.wav", new Vector3(1, 2, 3), 2, 1, Vector3.One, Vector3.UnitY, -Vector3.UnitZ)]).Write(w));
        yield return Msg(w => new Scoreboard(10, 3.5f, [new PlayerRow(0, "Ann", 0, 3, 3, 1, 50, 5, true), new PlayerRow(2, "Bob", 1, 0, 0, 2, 70, 7, false)]).Write(w));
        yield return Msg(w => { w.U8((byte)MsgType.Chat); w.Str("/vote m05"); });
        MapOfferFile[] files = [new MapOfferFile("ratt.rac", 5000, hash), new MapOfferFile("ratt.ter", 70000, hash)];
        yield return Msg(new MapOffer("ratt.rac", I76.Formats.Mission.MapFileSet.HashOf("ratt.rac", files.Select(f => (f.Name, (long)f.Size, f.Sha256))), true, "", files).Write);
        yield return Msg(new MapRequest(hash, [(0, 0u), (1, 4096u)]).Write);
        yield return Msg(w => MapChunk.Write(w, 1, 4096, new byte[300]));
        yield return Msg(w => { w.U8((byte)MsgType.MapReady); w.Bytes(hash); });
        yield return Msg(w => { w.U8((byte)MsgType.NextRound); w.Str("m05"); });
        yield return Msg(new CarQuery([5, 7, 9]).Write);
        yield return Msg(new CarList(cars).Write);
        yield return Msg(new Reconfigure("vppirna1.vcf", new byte[200], [4, 5, 6]).Write);
        yield return Msg(new ReconfigureAnswer(false, "too many changes - wait a moment").Write);
        yield return Msg(w => { w.U8((byte)MsgType.MovieDone); w.Str("t05mov.smk"); });
        yield return Msg(new LobbyState("t01", 4, 1, 0, 1, [new LobbyMember(0, "Ann", "vppirna1.vcf", true), new LobbyMember(1, "Bob", Protocol.MissionCar, false)], "vppirna1.vcf").Write);
        yield return Msg(new LobbySet(true, "vppirna1.vcf", new byte[100], [1]).Write);
        yield return Msg(new LobbyStart(true).Write);
        yield return Msg(new LobbyChat("Ann", "ready?").Write);
        yield return Msg(new LobbyName("Annie").Write);
        yield return Msg(new VoicePacket(2, 77, VoiceFlags.Start, new byte[60]).WriteUp);
        yield return Msg(new VoicePacket(2, 77, VoiceFlags.End, new byte[60]).WriteDown);
        yield return Msg(w => { w.U8((byte)MsgType.VoiceMuted); w.Bool(true); });
        yield return Msg(new VoiceIgnore(false, [1, 3]).Write);
        yield return Msg(new GroundOffer(hash).Write);
        yield return Msg(new GroundRequest(hash, 16384).Write);
        yield return Msg(w => GroundChunk.Write(w, 16384, 300000, new byte[1000]));
        yield return Msg(w => GroundRequest.WriteReady(w, hash));
        yield return Msg(new HostCandidate(true, 7777, [IPAddress.Parse("192.168.1.5")]).Write);
        yield return Msg(new SuccessorInfo(2, "Bob", [new IPEndPoint(IPAddress.Parse("10.0.0.2"), 7777)], 1234, 5678, "Ann").Write);
    }

    /// <summary>The message cut short at every length, and copies with bytes changed (bit flips, bytes replaced, a varint's worth of 0xff).</summary>
    private static IEnumerable<byte[]> Mutations(byte[] m, Random rng, int variants = 64)
    {
        int step = Math.Max(1, m.Length / 400);
        for (int n = 1; n < m.Length; n += step) yield return m[..n];
        for (int v = 0; v < variants; v++)
        {
            var d = (byte[])m.Clone();
            int edits = 1 + rng.Next(4);
            for (int e = 0; e < edits && d.Length > 1; e++)
            {
                int at = 1 + rng.Next(d.Length - 1);   // the type byte stays
                switch (rng.Next(3))
                {
                    case 0: d[at] ^= (byte)(1 << rng.Next(8)); break;
                    case 1: d[at] = (byte)rng.Next(256); break;
                    default: for (int k = at; k < Math.Min(d.Length, at + 5); k++) d[k] = 0xff; break;
                }
            }
            yield return d;
        }
        var junk = new byte[1 + rng.Next(64)];
        rng.NextBytes(junk);
        junk[0] = m[0];
        yield return junk;
    }

    /// <summary>Feeds the parser every mutation; returns what threw anything but a WireException.</summary>
    private static List<string> Fuzz(byte[] sample, Random rng, int variants = 64)
    {
        var bad = new List<string>();
        var type = (MsgType)sample[0];
        if (!Parsers.TryGetValue(type, out var parse)) return bad;
        parse(sample);   // the sample itself reads
        foreach (var m in Mutations(sample, rng, variants))
        {
            try { parse(m); }
            catch (WireException) { }
            catch (Exception e) { bad.Add($"{type} ({m.Length} of {sample.Length} bytes: {Convert.ToHexString(m.AsSpan(0, Math.Min(m.Length, 24)))}): {e.GetType().Name}: {e.Message}"); }
        }
        return bad;
    }

    [Fact]
    public void EveryMessageTypeRejectsTruncatedAndGarbagePayloads()
    {
        var rng = new Random(76);
        var samples = Samples().ToList();
        // every type with a reader has a sample
        Assert.Empty(Parsers.Keys.Except(samples.Select(s => (MsgType)s[0])).Except([MsgType.Snapshot]));   // (a real session's, below)
        var bad = samples.SelectMany(s => Fuzz(s, rng, 400)).ToList();
        foreach (var b in bad.Take(40)) output.WriteLine(b);
        Assert.Empty(bad);
    }

    /// <summary>
    /// A snapshot that lists a car twice, fresh and then removed (a serial step of 0), is malformed; the decoder looked the fresh car up
    /// in the frame it had just been removed from (KeyNotFoundException).
    /// </summary>
    [Fact]
    public void ASnapshotListingACarTwiceIsMalformed()
    {
        var w = new NetWriter();
        w.U8((byte)MsgType.Snapshot);
        w.U32(10); w.U32(0); w.I8(0); w.VarU(0);   // tick, acked input, slack, no baseline
        w.U8(0);                                     // no own car, motion, slow state or fire
        w.VarU(2);                                   // two car entries:
        w.VarU(5); w.VarU(0);                        //   car 5, fresh, every group as zero
        w.VarU(0); w.VarU(1);                        //   car 5 again, removed
        w.VarU(0); w.U8(0); w.U8(0); w.U8(0);        // no rounds, flags, flames or script state
        var d = w.ToArray();
        Assert.Throws<WireException>(() => Parsers[MsgType.Snapshot](d));
        // the same with the second entry another car reads
        d[^6] = 1;
        Parsers[MsgType.Snapshot](d);
    }

    /// <summary>
    /// A real session's messages both ways (a joiner downloading the ground grid, inputs, chat and a chat command, a kill, a car query, a
    /// reconfigure), cut short and changed: each type's parser rejects them; fed to a joined client (and its mirror) and sent to the server
    /// from a seated player, nothing throws, the server goes on and the honest player stays in.
    /// </summary>
    [Fact]
    public void GarbageInARealSessionIsRejectedAndTheGameGoesOn()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Install = install, Arena = "m01", Port = 0, Ai = 1, Seed = 5, SmoothTerrain = true, SpectatorFeed = true });
        var log = new List<string>();
        server.Log += m => { lock (log) log.Add(m); };
        var fromClients = new List<byte[]>();
        server.Tap = d => { lock (fromClients) fromClients.Add(d); };
        server.Start();
        var fromHost = new List<byte[]>();
        using var a = new MeleeClient { HasGround = _ => false, Tap = fromHost.Add };
        a.Connect("127.0.0.1", server.Port, "Ann", "vppirna1.vcf");
        using var b = new MeleeClient();
        b.Connect("127.0.0.1", server.Port, "Bob", "vcgcour1.vcf");
        var clock = Stopwatch.StartNew();
        void Run(double seconds, params MeleeClient[] cs)
        {
            double until = clock.Elapsed.TotalSeconds + seconds;
            while (clock.Elapsed.TotalSeconds < until)
            {
                foreach (var c in cs)
                {
                    c.Poll();
                    if (c.State == ClientState.Joined) c.SendInput(new CarInput { Buttons = CarButtons.ThrottleUp });
                }
                Thread.Sleep(20);
            }
        }
        for (int i = 0; i < 300 && !(a.State == ClientState.Joined && b.State == ClientState.Joined); i++) Run(0.02, a, b);
        Assert.Equal(ClientState.Joined, a.State);
        Assert.Equal(ClientState.Joined, b.State);
        Assert.Equal(1, a.GroundDownloads);
        a.SendChat("hello");
        a.SendChat("/help");
        a.AskCars([b.Accept!.CarSerial]);
        Run(1, a, b);
        server.Invoke(h => h.Setup.Damage.Destroy(h.Seats.First(s => s.Name == "Bob").Player.Car));
        Run(1, a, b);
        b.SendReconfigure("vppirna1.vcf", null);
        Run(1.5, a, b);

        // the parsers, on what really went over the wire
        var rng = new Random(35);
        List<byte[]> Pick(List<byte[]> all) => [.. all.Where(m => m.Length > 0).GroupBy(m => m[0]).SelectMany(g => g.Take(4))];
        var hostSamples = Pick(fromHost);
        List<byte[]> clientSamples;
        lock (fromClients) clientSamples = Pick(fromClients);
        output.WriteLine($"from the host: {string.Join(", ", hostSamples.Select(m => (MsgType)m[0]).Distinct())}");
        output.WriteLine($"from the clients: {string.Join(", ", clientSamples.Select(m => (MsgType)m[0]).Distinct())}");
        foreach (var t in new[] { MsgType.GroundOffer, MsgType.GroundChunk, MsgType.JoinAccept, MsgType.Snapshot, MsgType.Events, MsgType.Scoreboard })
            Assert.Contains(hostSamples, m => m[0] == (byte)t);
        foreach (var t in new[] { MsgType.GroundRequest, MsgType.GroundReady, MsgType.Input, MsgType.Chat, MsgType.CarQuery, MsgType.Reconfigure })
            Assert.Contains(clientSamples, m => m[0] == (byte)t);
        var bad = hostSamples.Concat(clientSamples).SelectMany(s => Fuzz(s, rng)).ToList();
        foreach (var x in bad.Take(40)) output.WriteLine(x);
        Assert.Empty(bad);

        // a joined client fed the host's messages garbled (its mirror drawing them), and the server sent the clients' garbled by Bob
        var mirror = new ClientWorld(HostTests.Mirror("m01"), b.Accept!);
        int mirrorFaults = 0;
        foreach (var s in hostSamples.Where(m => m[0] is not ((byte)MsgType.JoinAccept or (byte)MsgType.NextRound)))
            foreach (var m in Mutations(s, rng, 16))
            {
                b.Received(m);
                try { mirror.Advance(0.01, b); }
                catch (Exception e) { mirrorFaults++; output.WriteLine($"mirror: {(MsgType)m[0]}: {e.GetType().Name}: {e.Message}"); }
            }
        int sent = 0;
        foreach (var s in clientSamples.Where(m => m[0] != (byte)MsgType.Leave))
            foreach (var m in Mutations(s, rng, 16))
            {
                b.SendRaw(m, DeliveryMethod.ReliableOrdered);
                if (++sent % 50 == 0) Run(0.05, a, b);
            }
        // and stray datagrams on its socket: session queries, the spectator feed's handshake and data, cut short and changed
        var stray = new NetManager(new EventBasedNetListener()) { UnconnectedMessagesEnabled = true, IPv6Enabled = false };
        stray.Start();
        try
        {
            var to = new IPEndPoint(IPAddress.Loopback, server.Port);
            var cookie = new byte[SpectatorWire.CookieBytes];
            byte[][] strays = [Discovery.Query(), SpectatorWire.Subscribe(7), SpectatorWire.Challenge(7, cookie), SpectatorWire.Confirm(cookie, 0),
                SpectatorWire.Keepalive(cookie, SpectatorWire.KeepaliveFlags.Baseline), SpectatorWire.Leave(cookie),
                .. SpectatorWire.Fragments(SpectatorStream.Observation, SpectatorWire.DataFlags.Whole, 3, new byte[3000])];
            foreach (var st in strays)
                foreach (var m in Mutations([0, .. st], rng, 32))
                {
                    stray.SendUnconnectedMessage(m.AsSpan(1).ToArray(), to);
                    if (++sent % 50 == 0) Run(0.02, a, b);
                }
        }
        finally { stray.Stop(); }
        Run(2, a, b);
        lock (log) foreach (var l in log.Where(l => l.Contains("failed") || l.Contains("malformed")).Take(20)) output.WriteLine(l);
        output.WriteLine($"Bob: {b.Malformed} malformed, {b.Faults} faults; {sent} garbled messages sent; server faults {server.Faults}; Bob {b.State} {b.Reason}");
        Assert.Equal(0, b.Faults);
        Assert.Equal(0, mirrorFaults);
        Assert.Null(server.Fault);
        Assert.Equal(0, server.Faults);
        Assert.True(server.Running);
        Assert.Equal(ClientState.Joined, a.State);
        uint tick = a.NewestTick;
        Run(1, a, b);
        Assert.True(a.NewestTick > tick, "the server stopped sending");
    }

    /// <summary>
    /// A host that sends nothing of its ground (an older server that could not pack it, or answered a request with nothing) does not
    /// keep the joiner on its loading screen for good: a long while without a piece ends the join, saying so.
    /// </summary>
    [Fact]
    public void AJoinGivesUpOnAHostThatStopsSendingItsGround()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Install = install, Arena = "m05", Port = 0, SmoothTerrain = true, MapBytesPerSecond = 0 });
        server.Log += m => output.WriteLine($"[server] {m}");
        server.Start();
        using var c = new MeleeClient { HasGround = _ => false, GroundStallSeconds = 2 };
        c.Log += m => output.WriteLine($"[c] {m}");
        c.Connect("127.0.0.1", server.Port, "Cid", "vppirna1.vcf");
        var t = Stopwatch.StartNew();
        while (c.State == ClientState.Connecting && t.ElapsedMilliseconds < 15000) { c.Poll(); Thread.Sleep(10); }
        Assert.Equal(ClientState.Disconnected, c.State);
        Assert.Equal("the host stopped sending its ground", c.Reason);
        Assert.InRange(t.Elapsed.TotalSeconds, 2, 10);
    }

    /// <summary>
    /// A ground request from past the grid's end had the server send nothing and wait for good, the joiner on its loading screen for
    /// good (the request disarms the offer's answer timeout): it is refused.
    /// </summary>
    [Fact]
    public void AGroundRequestPastTheEndIsRefused()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Install = install, Arena = "m05", Port = 0, SmoothTerrain = true, MapBytesPerSecond = 1024 });
        server.Log += m => output.WriteLine($"[server] {m}");
        server.Start();
        var hash = server.Host.Ground!.Hash;
        using var c = new MeleeClient { HasGround = _ => false };
        c.Connect("127.0.0.1", server.Port, "Cid", "vppirna1.vcf");
        var t = Stopwatch.StartNew();
        while (c.GroundDownload is null && t.ElapsedMilliseconds < 10000) { c.Poll(); Thread.Sleep(10); }
        Assert.NotNull(c.GroundDownload);
        c.SendRaw(Msg(new GroundRequest(hash, uint.MaxValue).Write), DeliveryMethod.ReliableOrdered);
        t.Restart();
        while (c.State == ClientState.Connecting && t.ElapsedMilliseconds < 10000) { c.Poll(); Thread.Sleep(10); }
        output.WriteLine($"{c.State}: {c.Reason}");
        Assert.NotEqual(ClientState.Connecting, c.State);
        Assert.Equal("malformed ground request", c.Reason);
        Assert.Null(server.Fault);
    }

    /// <summary>
    /// A server that stops on an error of its own tells its players at once: they sat in a frozen game until the connection timed out
    /// (15 s), and a listen host's game never said why.
    /// </summary>
    [Fact]
    public void AServerThatStopsOnAnErrorTellsItsPlayers()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = new NetMeleeServer(new ServerOptions { Install = install, Arena = "m05", Port = 0 });
        server.Start();
        using var c = new MeleeClient();
        c.Connect("127.0.0.1", server.Port, "Cid", "vppirna1.vcf");
        var t = Stopwatch.StartNew();
        while (c.State != ClientState.Joined && t.ElapsedMilliseconds < 10000) { c.Poll(); Thread.Sleep(10); }
        Assert.Equal(ClientState.Joined, c.State);
        server.Tap = _ => throw new InvalidOperationException("a test's fault in the server's own code");
        c.SendInput(new CarInput());
        t.Restart();
        while (c.State == ClientState.Joined && t.ElapsedMilliseconds < 14000) { c.Poll(); Thread.Sleep(10); }
        Assert.Equal((ClientState.Disconnected, NetMeleeServer.StoppedReason), (c.State, c.Reason));
        Assert.InRange(t.Elapsed.TotalSeconds, 0, 5);
        Assert.IsType<InvalidOperationException>(server.Fault);
        Assert.False(server.Running);
    }
}
