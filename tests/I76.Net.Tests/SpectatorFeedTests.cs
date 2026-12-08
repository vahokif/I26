using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using I76.Server;
using LiteNetLib.Layers;
using Xunit;
using Xunit.Abstractions;

namespace I76.Net.Tests;

/// <summary>
/// The spectator feed on the game's own UDP port (docs/spectator-feed.md): the handshake and its cookie, the readers' limits, the
/// observation's whole frames and deltas, loss and the whole one asked for again, the pieces of a frame, the roster's address
/// prefixes, the CB, and a host with the feed off.
/// </summary>
public class SpectatorFeedTests(ITestOutputHelper log)
{
    private static bool Wait(Func<bool> done, Action poll, int ms = 15000)
    {
        // done is asked once a round (some read a datagram)
        var t = Stopwatch.StartNew();
        while (t.ElapsedMilliseconds < ms)
        {
            if (done()) return true;
            poll();
            Thread.Sleep(5);
        }
        return false;
    }

    /// <summary>A reader on its own socket that keeps every frame it is handed.</summary>
    private sealed class Reader : IDisposable
    {
        public readonly SpectatorFeedClient Client;
        public readonly List<SpectatorFrame> Frames = [];
        public Reader(int port, PacketLayerBase? inner = null, byte streams = SpectatorWire.AllStreams)
        {
            Client = new SpectatorFeedClient(inner) { Streams = streams };
            Client.Received += Frames.Add;
            Client.Connect(new IPEndPoint(IPAddress.Loopback, port));
        }
        public IEnumerable<SpectatorFrame> Of(SpectatorStream s) => Frames.Where(f => f.Stream == s);
        public void Dispose() => Client.Dispose();
    }

    /// <summary>A datagram as LiteNetLib sends an unconnected message: its one-byte header (UnconnectedMessage, 9) and the payload.</summary>
    private static byte[] Unconnected(byte[] payload) => [9, .. payload];

    private static NetMeleeServer Server(string install, int bots = 2, Func<ServerOptions, ServerOptions>? with = null)
    {
        var o = new ServerOptions { Install = install, Arena = "m01", Port = 0, Ai = 0, Bots = bots, Seed = 5, SpectatorFeed = true };
        var server = new NetMeleeServer(with?.Invoke(o) ?? o);
        server.Start();
        return server;
    }

    private static byte[]? ReceiveWithin(UdpClient udp, int ms)
    {
        var t = Stopwatch.StartNew();
        while (t.ElapsedMilliseconds < ms)
        {
            if (udp.Available > 0) { IPEndPoint? from = null; return udp.Receive(ref from); }
            Thread.Sleep(5);
        }
        return null;
    }

    [Fact]
    public void TheAddressPrefixNeverShowsTheAddress()
    {
        Assert.Equal("203.0.113.0/24", SpectatorWire.AddressPrefix(IPAddress.Parse("203.0.113.77")));
        Assert.Equal("198.51.100.0/24", SpectatorWire.AddressPrefix(IPAddress.Parse("::ffff:198.51.100.9")));
        Assert.Equal("2001:db8:abcd::/48", SpectatorWire.AddressPrefix(IPAddress.Parse("2001:db8:abcd:12:3456::1")));
        Assert.Equal("2001:db8::/48", SpectatorWire.AddressPrefix(IPAddress.Parse("2001:db8:0:ffff::1")));
        Assert.Null(SpectatorWire.AddressPrefix(null));
    }

    [Fact]
    public void TheHandshakesAnswersAreNeverLargerThanTheQuestion()
    {
        // the only answer to a datagram from an unproven address is the challenge: no bigger than the subscribe it answers
        Assert.True(SpectatorWire.ChallengeSize <= SpectatorWire.SubscribeSize);
        var subscribe = SpectatorWire.Subscribe(77);
        Assert.Equal(SpectatorWire.SubscribeSize, subscribe.Length);
        Assert.True(SpectatorWire.TryReadSubscribe(subscribe, out uint nonce));
        Assert.Equal(77u, nonce);
        // short of the padding it is not answered
        Assert.False(SpectatorWire.TryReadSubscribe(subscribe.AsSpan(0, 10), out _));
        // the cookie is the address's and port's, and the window's
        byte[] secret = [1, 2, 3];
        var a = new IPEndPoint(IPAddress.Parse("192.0.2.1"), 5000);
        Assert.Equal(SpectatorWire.Cookie(secret, 4, a), SpectatorWire.Cookie(secret, 4, new IPEndPoint(IPAddress.Parse("::ffff:192.0.2.1"), 5000)));
        Assert.NotEqual(SpectatorWire.Cookie(secret, 4, a), SpectatorWire.Cookie(secret, 4, new IPEndPoint(a.Address, 5001)));
        Assert.NotEqual(SpectatorWire.Cookie(secret, 4, a), SpectatorWire.Cookie(secret, 5, a));
        // not a session query: an older host ignores it
        Assert.False(Discovery.IsQuery(subscribe));
    }

    [Fact]
    public void AFramesPiecesAreAllUnderADatagramAndComeBackTogetherInAnyOrder()
    {
        var payload = new byte[5000];
        new Random(3).NextBytes(payload);
        var pieces = SpectatorWire.Fragments(SpectatorStream.Observation, SpectatorWire.DataFlags.Whole, 9, payload);
        Assert.Equal(5, pieces.Count);
        Assert.All(pieces, p => Assert.True(p.Length + 1 <= SpectatorWire.MaxDatagram));
        var got = new byte[pieces.Count][];
        foreach (var p in pieces.AsEnumerable().Reverse())
        {
            Assert.True(SpectatorWire.TryReadData(p, out var h, out var part));
            Assert.Equal((SpectatorStream.Observation, 9u, (ushort)5), (h.Stream, h.Seq, h.Count));
            got[h.Index] = part.ToArray();
        }
        Assert.Equal(payload, got.SelectMany(x => x));
        // an empty frame is one piece
        Assert.Single(SpectatorWire.Fragments(SpectatorStream.Cb, SpectatorWire.DataFlags.Whole, 1, []));
    }

    /// <summary>
    /// The reader's side against a host made of a bare socket: a frame cut in pieces that come shuffled and with a stranger's
    /// datagram among them is handed out whole, once; a delta that does not follow is dropped and a whole one asked for.
    /// </summary>
    [Fact]
    public void TheReaderPutsShuffledPiecesTogetherAndAsksAgainAfterALoss()
    {
        using var host = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)host.Client.LocalEndPoint!).Port;
        using var reader = new Reader(port);
        IPEndPoint? at = null;
        var sub = host.Receive(ref at);
        Assert.Equal(9, sub[0]);
        Assert.True(SpectatorWire.TryReadSubscribe(sub.AsSpan(1), out uint nonce));
        log.WriteLine($"the reader asks from {at} (its socket's port {reader.Client.LocalPort})");
        byte[] cookie = [.. Enumerable.Range(1, 16).Select(i => (byte)i)];
        host.Send(Unconnected(SpectatorWire.Challenge(nonce, cookie)), at);
        byte[]? confirm = null;
        Assert.True(Wait(() => (confirm = ReceiveWithin(host, 5)) is { } c && SpectatorWire.KindOf(c.AsSpan(1)) == SpectatorWire.Kind.Confirm, reader.Client.Poll));
        Assert.True(SpectatorWire.TryReadCookie(confirm!.AsSpan(1), SpectatorWire.Kind.Confirm, out var echoed, out _));
        Assert.Equal(cookie, echoed.ToArray());

        void SendFrame(uint seq, bool whole, string json)
        {
            var payload = SpectatorWire.Compress(System.Text.Encoding.UTF8.GetBytes(json));
            var flags = SpectatorWire.DataFlags.Brotli | (whole ? SpectatorWire.DataFlags.Whole : 0);
            var pieces = SpectatorWire.Fragments(SpectatorStream.Observation, flags, seq, payload);
            foreach (var p in pieces.OrderBy(_ => Random.Shared.Next())) host.Send(Unconnected(p), at);
        }
        string big = JsonSerializer.Serialize(new { at = "x", noise = Convert.ToBase64String(RandomBytes(6000)) });
        SendFrame(1, true, big);
        Assert.True(Wait(() => reader.Frames.Count == 1, reader.Client.Poll, 3000));
        Assert.Equal(big, reader.Frames[0].Text);
        Assert.True(reader.Frames[0].Whole);
        SendFrame(2, false, "{\"d\":2}");
        Assert.True(Wait(() => reader.Frames.Count == 2, reader.Client.Poll, 3000));
        // 3 is lost: 4 is dropped, and the next keepalive asks for a whole one
        SendFrame(4, false, "{\"d\":4}");
        byte[]? ask = null;
        Assert.True(Wait(() => (ask = ReceiveWithin(host, 5)) is { } k && SpectatorWire.TryReadCookie(k.AsSpan(1), SpectatorWire.Kind.Keepalive, out _, out byte f)
            && (f & (byte)SpectatorWire.KeepaliveFlags.Baseline) != 0, reader.Client.Poll, 3000));
        Assert.Equal(2, reader.Frames.Count);
        Assert.Equal(1, reader.Client.ObservationsLost);
        SendFrame(5, false, "{\"d\":5}");
        SendFrame(6, true, "{\"w\":6}");
        SendFrame(7, false, "{\"d\":7}");
        Assert.True(Wait(() => reader.Frames.Count == 4, reader.Client.Poll, 3000));
        Assert.Equal([1u, 2u, 6u, 7u], reader.Frames.Select(f => f.Seq));
    }

    private static byte[] RandomBytes(int n) { var b = new byte[n]; new Random(1).NextBytes(b); return b; }

    /// <summary>The handshake on the wire as a reader in any language makes it: nothing streams until the cookie comes back, and only to its address.</summary>
    [Fact]
    public void NothingIsStreamedWithoutTheCookieAndOnlyToItsAddress()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = Server(install);
        var to = new IPEndPoint(IPAddress.Loopback, server.Port);
        using var a = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var b = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var subscribe = Unconnected(SpectatorWire.Subscribe(1234));
        a.Send(subscribe, to);
        var challenge = ReceiveWithin(a, 3000);
        Assert.NotNull(challenge);
        Assert.Equal(9, challenge[0]);
        Assert.True(challenge.Length <= subscribe.Length);
        Assert.True(SpectatorWire.TryReadChallenge(challenge.AsSpan(1), out uint nonce, out var cookie));
        Assert.Equal(1234u, nonce);
        // a subscribe alone streams nothing, nor does the observation start
        Assert.Null(ReceiveWithin(a, 1500));
        Assert.False(server.Options.Observe);
        // the cookie given back from another address (as a forger who saw it would) is not taken, and nobody is sent anything
        b.Send(Unconnected(SpectatorWire.Confirm(cookie, SpectatorWire.AllStreams)), to);
        Assert.Null(ReceiveWithin(b, 1000));
        Assert.Null(ReceiveWithin(a, 10));
        Assert.Equal(0, server.SpectatorReaders);
        // a subscribe too short for its answer is not answered
        a.Send(Unconnected(SpectatorWire.Subscribe(1)[..20]), to);
        Assert.Null(ReceiveWithin(a, 800));
        // given back from its own address: the stream starts, a whole observation and the roster first
        a.Send(Unconnected(SpectatorWire.Confirm(cookie, SpectatorWire.AllStreams)), to);
        var streams = new HashSet<SpectatorStream>();
        Assert.True(Wait(() =>
        {
            if (ReceiveWithin(a, 50) is { } d && SpectatorWire.TryReadData(d.AsSpan(1), out var h, out _)) streams.Add(h.Stream);
            return streams.Contains(SpectatorStream.Observation) && streams.Contains(SpectatorStream.Roster);
        }, () => { }, 5000));
        Assert.Equal(1, server.SpectatorReaders);
        Assert.True(server.Options.Observe);
        Assert.Null(ReceiveWithin(b, 10));
    }

    [Fact]
    public void AReaderSilentTooLongIsDropped()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = Server(install);
        server.Spectators!.ReaderTimeout = 1.5;
        using var reader = new Reader(server.Port);
        Assert.True(Wait(() => reader.Frames.Count > 3, reader.Client.Poll));
        Assert.Equal(1, server.SpectatorReaders);
        // keepalives (every 2 s by default, faster than the shortened timeout here) are what keep it: without them it goes
        var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        udp.Send(Unconnected(SpectatorWire.Subscribe(5)), new IPEndPoint(IPAddress.Loopback, server.Port));
        Assert.True(SpectatorWire.TryReadChallenge(ReceiveWithin(udp, 3000)!.AsSpan(1), out _, out var cookie));
        udp.Send(Unconnected(SpectatorWire.Confirm(cookie, SpectatorWire.AllStreams)), new IPEndPoint(IPAddress.Loopback, server.Port));
        Assert.True(Wait(() => server.SpectatorReaders == 2, reader.Client.Poll, 3000));
        Assert.True(Wait(() => server.SpectatorReaders == 1, reader.Client.Poll, 5000));
        // drained of what was sent before it went: then nothing more comes
        while (ReceiveWithin(udp, 300) is not null) { }
        Assert.Null(ReceiveWithin(udp, 1000));
        udp.Dispose();
        reader.Client.Poll();
        Assert.Equal(SpectatorState.Streaming, reader.Client.State);
    }

    [Fact]
    public void ReadersBeyondTheLimitAreNotTaken()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = Server(install, with: o => o with { SpectatorReaders = 2 });
        using var r1 = new Reader(server.Port);
        using var r2 = new Reader(server.Port);
        using var r3 = new Reader(server.Port);
        void Poll() { r1.Client.Poll(); r2.Client.Poll(); r3.Client.Poll(); }
        Assert.True(Wait(() => r1.Frames.Count > 0 && r2.Frames.Count > 0, Poll));
        Wait(() => false, Poll, 1500);
        Assert.Empty(r3.Frames);
        Assert.Equal(SpectatorState.Confirming, r3.Client.State);
        Assert.Equal(2, server.SpectatorReaders);
        Assert.True(server.Spectators!.Turned > 0);
        // one leaves: the next confirm (sent again every half second) is taken
        r1.Client.Leave();
        Assert.True(Wait(() => r3.Frames.Count > 0, Poll));
    }

    [Fact]
    public void AWholeObservationComesFirstThenDeltasThatDecodeToWholeSamples()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = Server(install);
        using var reader = new Reader(server.Port);
        Assert.True(Wait(() => reader.Of(SpectatorStream.Observation).Count() >= 20, reader.Client.Poll));
        var frames = reader.Of(SpectatorStream.Observation).ToList();
        Assert.True(frames[0].Whole);
        Assert.Contains(frames.Skip(1), f => !f.Whole);
        // consecutive: nothing handed out was skipped
        Assert.Equal(Enumerable.Range((int)frames[0].Seq, frames.Count).Select(i => (uint)i), frames.Select(f => f.Seq));
        var pipe = new ObservationPipe();
        Observation? last = null;
        foreach (var f in frames)
        {
            var sample = JsonSerializer.Deserialize<Observation>(f.Json, RosterCapture.FeedJson)!;
            Assert.Equal(!f.Whole, sample.Delta is not null);
            Assert.Null(sample.Resources);   // the host's own process is not the spectators' business
            last = pipe.Decode(sample);
        }
        Assert.Equal(2, last!.Cars.Count(c => c.Kind == "bot"));
        Assert.All(last.Cars, c => Assert.True(last.Models.ContainsKey(c.Model)));
        log.WriteLine($"{reader.Client.Frames} frames, {reader.Client.Datagrams} datagrams, {reader.Client.Bytes} bytes; first whole {frames[0].Json.Length} B of JSON");
    }

    /// <summary>A layer that drops the observation frames whose number is in <see cref="Drop"/> on their way in.</summary>
    private sealed class DropFrames : PacketLayerBase
    {
        public readonly HashSet<uint> Drop = [];
        public int Dropped;
        public DropFrames() : base(0) { }
        public override void ProcessInboundPacket(ref IPEndPoint endPoint, ref byte[] data, ref int length)
        {
            if (length > 1 && SpectatorWire.TryReadData(data.AsSpan(1, length - 1), out var h, out _) && h.Stream == SpectatorStream.Observation)
                lock (Drop) if (Drop.Contains(h.Seq)) { length = 0; Dropped++; }
        }
        public override void ProcessOutBoundPacket(ref IPEndPoint endPoint, ref byte[] data, ref int offset, ref int length) { }
    }

    [Fact]
    public void ALostObservationIsFollowedByAWholeOneAskedFor()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = Server(install);
        var drop = new DropFrames();
        using var reader = new Reader(server.Port, drop);
        Assert.True(Wait(() => reader.Of(SpectatorStream.Observation).Count() >= 5, reader.Client.Poll));
        uint lost = reader.Of(SpectatorStream.Observation).Last().Seq + 3;
        lock (drop.Drop) { drop.Drop.Add(lost); drop.Drop.Add(lost + 1); }
        Assert.True(Wait(() => reader.Of(SpectatorStream.Observation).Any(f => f.Seq > lost + 1 && f.Whole), reader.Client.Poll));
        Assert.True(Wait(() => reader.Of(SpectatorStream.Observation).Count(f => f.Seq > lost + 1) >= 5, reader.Client.Poll));
        Assert.True(drop.Dropped > 0);
        Assert.True(reader.Client.ObservationsLost >= 2);
        Assert.True(reader.Client.BaselinesAsked >= 1);
        var frames = reader.Of(SpectatorStream.Observation).ToList();
        Assert.DoesNotContain(frames, f => f.Seq == lost || f.Seq == lost + 1);
        // after the gap the first one handed out is whole, and the pipe decodes on from it
        Assert.True(frames.First(f => f.Seq > lost).Whole);
        var pipe = new ObservationPipe();
        foreach (var f in frames.Where(f => f.Seq > lost)) pipe.Decode(JsonSerializer.Deserialize<Observation>(f.Json, RosterCapture.FeedJson)!);
    }

    [Fact]
    public void TheRosterSaysOnlyTheAddressPrefix()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = Server(install, bots: 1);
        // the arrivals are counted from the first reader on (the observation's start)
        using var reader = new Reader(server.Port);
        Assert.True(Wait(() => reader.Frames.Count > 0, reader.Client.Poll));
        using var player = new MeleeClient();
        player.Connect("127.0.0.1", server.Port, "Ann", "vppirna1.vcf");
        Assert.True(Wait(() => player.State == ClientState.Joined, () => { player.Poll(); reader.Client.Poll(); }));
        JsonElement roster = default;
        Assert.True(Wait(() =>
        {
            player.Poll();
            if (reader.Of(SpectatorStream.Roster).LastOrDefault() is not { } f) return false;
            roster = JsonDocument.Parse(f.Json).RootElement;
            return roster.GetProperty("players").GetArrayLength() == 2;
        }, reader.Client.Poll));
        string text = roster.GetRawText();
        Assert.DoesNotContain("\"ip\"", text);
        Assert.DoesNotContain("127.0.0.1", text);
        var ann = roster.GetProperty("players").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Ann");
        Assert.Equal("127.0.0.0/24", ann.GetProperty("addressPrefix").GetString());
        Assert.Equal("127.0.0.0/24", roster.GetProperty("recentJoins")[0].GetProperty("addressPrefix").GetString());
        var bot = roster.GetProperty("players").EnumerateArray().Single(p => p.GetProperty("bot").GetBoolean());
        Assert.False(bot.TryGetProperty("addressPrefix", out _));
        // the control channel's roster keeps the whole address, and has no prefix
        var control = JsonSerializer.Serialize(RosterCapture.Capture(server, true, prefixes: false, new("rank"), new("vitals")), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"ip\":\"127.0.0.1\"", control);
        Assert.DoesNotContain("addressPrefix", control);
        player.Leave();
    }

    [Fact]
    public void TheCbEveryoneHearsIsInTheFeed()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = Server(install, bots: 0);
        using var ann = new MeleeClient();
        using var bob = new MeleeClient();
        ann.Connect("127.0.0.1", server.Port, "Ann", "vppirna1.vcf");
        bob.Connect("127.0.0.1", server.Port, "Bob", "vcgcour1.vcf");
        using var reader = new Reader(server.Port);
        void Poll() { ann.Poll(); bob.Poll(); reader.Client.Poll(); if (ann.State == ClientState.Joined) ann.SendInput(default); }
        Assert.True(Wait(() => ann.State == ClientState.Joined && bob.State == ClientState.Joined && reader.Frames.Count > 0, Poll));
        ann.SendVoice(new VoicePacket(0, 41, VoiceFlags.Start, [9, 8, 7]));
        Assert.True(Wait(() => reader.Of(SpectatorStream.Cb).Any(), Poll));
        var frame = JsonSerializer.Deserialize<ObservedCbFrame[]>(reader.Of(SpectatorStream.Cb).First().Json, RosterCapture.FeedJson)!.Single();
        Assert.Equal(("Ann", ann.Accept!.Slot, (ushort)41), (frame.Name, frame.Slot, frame.Seq));
        Assert.Equal([9, 8, 7], frame.Opus);
        // the control channel's copy is its own: the feed took nothing from it, and it was never turned on
        Assert.False(server.ObserveCb);
        Assert.Empty(server.TakeSpectatorCb());
    }

    [Fact]
    public void WithTheFeedOffThePortSaysNothing()
    {
        if (HostTests.InstallDir is not { } install) return;
        // off unless asked for: the options' default
        using var server = Server(install, with: o => o with { SpectatorFeed = new ServerOptions { Install = install }.SpectatorFeed });
        Assert.False(server.Options.SpectatorFeed);
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var to = new IPEndPoint(IPAddress.Loopback, server.Port);
        udp.Send(Unconnected(SpectatorWire.Subscribe(1)), to);
        udp.Send(Unconnected(SpectatorWire.Confirm(new byte[16], SpectatorWire.AllStreams)), to);
        Assert.Null(ReceiveWithin(udp, 1500));
        Assert.False(server.Options.Observe);
        // the session query is answered as before
        udp.Send(Unconnected(Discovery.Query()), to);
        var answer = ReceiveWithin(udp, 3000);
        Assert.NotNull(SessionInfo.TryRead(answer.AsSpan(1)));
    }

    /// <summary>
    /// A listen host's server, as the game builds it (MainNet: ListenHost, rounds, host migration; the shell's setting left on)
    /// serves the feed, and its own player is in it; the setting off, it does not.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AListenHostServesTheFeedUnlessItsSettingIsOff(bool on)
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = Server(install, bots: 0, with: o => o with { ListenHost = true, Rounds = true, HostMigration = true, SpectatorFeed = on });
        using var hostPlayer = new MeleeClient();
        hostPlayer.Connect("127.0.0.1", server.Port, "Host", "vppirna1.vcf");
        Assert.True(Wait(() => hostPlayer.State == ClientState.Joined, hostPlayer.Poll));
        using var reader = new Reader(server.Port);
        void Poll() { hostPlayer.Poll(); reader.Client.Poll(); if (hostPlayer.State == ClientState.Joined) hostPlayer.SendInput(default); }
        bool streamed = Wait(() => reader.Of(SpectatorStream.Roster).Any() && reader.Of(SpectatorStream.Observation).Count() > 3, Poll, on ? 15000 : 2500);
        Assert.Equal(on, streamed);
        if (!on) { Assert.Equal(SpectatorState.Subscribing, reader.Client.State); return; }
        var roster = JsonDocument.Parse(reader.Of(SpectatorStream.Roster).Last().Json).RootElement;
        Assert.Equal("Host", roster.GetProperty("players")[0].GetProperty("name").GetString());
        hostPlayer.Leave();
    }

    [Fact]
    public void ACorruptPayloadIsDroppedNotThrown()
    {
        var good = SpectatorWire.Compress(System.Text.Encoding.UTF8.GetBytes(new string('x', 5000)));
        var rand = new System.Random(1);
        for (int n = 0; n < 2000; n++)
        {
            var bad = (byte[])good.Clone();
            for (int k = 0; k < 1 + n % 8; k++) bad[rand.Next(bad.Length)] ^= (byte)(1 + rand.Next(255));
            var junk = new byte[rand.Next(1, 64)];
            rand.NextBytes(junk);
            var plain = SpectatorWire.Decompress(bad);   // either text or null, never an exception
            Assert.True(plain is null || plain.Length <= 64 << 20);
            SpectatorWire.Decompress(junk);
            SpectatorWire.Decompress(good[..(1 + n % good.Length)]);
        }
    }
}
