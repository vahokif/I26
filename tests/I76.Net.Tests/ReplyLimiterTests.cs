using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using I76.Server;
using LiteNetLib.Layers;
using Xunit;

namespace I76.Net.Tests;

/// <summary>
/// The game port's answers to unauthenticated datagrams are rate-limited (<see cref="ReplyLimiter"/>), so a forged source cannot
/// make a host flood it: per source (an IPv4 address, an IPv6 /64) and in all, with the table of sources bounded.
/// </summary>
[Collection("AddonOverlay")]
public class ReplyLimiterTests
{
    private static readonly ReplyLimiter.Limits Q = ReplyLimiter.SessionQuery;
    private static IPAddress V4(uint n) => new(BitConverter.GetBytes(IPAddress.HostToNetworkOrder((int)n)));

    /// <summary>A flood from one address (1000 queries a second for 10 s): the burst, then 8 answers a second.</summary>
    [Fact]
    public void AFloodFromOneAddressGetsTheBurstThenTheRate()
    {
        var l = new ReplyLimiter(Q);
        var from = IPAddress.Parse("198.51.100.7");
        var perSecond = new int[10];
        for (int i = 0; i < 10_000; i++)
            if (l.Allow(from, 1300, i / 1000.0)) perSecond[i / 1000]++;
        Assert.InRange(perSecond[0], (int)Q.Burst, (int)(Q.Burst + Q.PerSecond) + 1);
        foreach (int n in perSecond[1..]) Assert.InRange(n, (int)Q.PerSecond - 1, (int)Q.PerSecond + 1);
    }

    /// <summary>IPv6 is bucketed by /64 (a site picks the rest freely); an IPv4-mapped address is its IPv4 one.</summary>
    [Fact]
    public void IPv6IsBucketedBySlash64AndMappedIPv4AsItself()
    {
        var l = new ReplyLimiter(Q);
        int Answered(params string[] from) => Enumerable.Range(0, 100).Count(i => l.Allow(IPAddress.Parse(from[i % from.Length]), 100, 0));
        Assert.Equal((int)Q.Burst, Answered("2001:db8:1:2::1", "2001:db8:1:2:ffff:abcd:1:9", "2001:db8:1:2::77"));
        Assert.Equal((int)Q.Burst, Answered("2001:db8:1:3::1"));
        Assert.Equal((int)Q.Burst, Answered("198.51.100.7", "::ffff:198.51.100.7"));
        Assert.Equal((int)Q.Burst, Answered("198.51.100.8"));
        Assert.NotEqual(ReplyLimiter.KeyOf(IPAddress.Parse("::c633:6407")), ReplyLimiter.KeyOf(IPAddress.Parse("198.51.100.7")));
    }

    /// <summary>Many addresses, one query each (a forged flood naming many victims): the answers stop at the total, 128 KiB a second.</summary>
    [Fact]
    public void ManyAddressesMeetTheTotal()
    {
        var l = new ReplyLimiter(Q);
        var bytes = new long[5];
        for (int i = 0; i < 100_000; i++)
            if (l.Allow(V4(0x0a000000u + (uint)i), 1300, i / 20_000.0)) bytes[i / 20_000] += 1300;
        Assert.InRange(bytes[0], (long)Q.BytesPerSecond, (long)(2 * Q.BytesPerSecond));
        foreach (long b in bytes[1..]) Assert.InRange(b, (long)Q.BytesPerSecond - 2600, (long)Q.BytesPerSecond + 1300);
        Assert.True(l.Refused > 90_000);
    }

    /// <summary>
    /// Browsing as the game does is never refused: a minute of 50 rosters at their own addresses, six behind one NAT, and one asking
    /// as often as the game ever does (two anet servers' listings, an address book entry and the LAN search: 4 a second), each once a
    /// second at the largest answer; and a joiner's hole punch (5 probes a second for its 16 s).
    /// </summary>
    [Fact]
    public void BrowsingAsTheGameDoesIsNeverRefused()
    {
        var l = new ReplyLimiter(Q);
        var nat = IPAddress.Parse("203.0.113.9");
        var busy = IPAddress.Parse("2001:db8:5:6::42");
        for (int ms = 0; ms < 60_000; ms += 10)
        {
            double t = ms / 1000.0;
            for (int b = 0; b < 50; b++)
                if (ms % 1000 == b * 10) Assert.True(l.Allow(V4(0xc6336400u + (uint)b), 1300, t));
            for (int p = 0; p < 6; p++)
                if (ms % 1000 == p * 130 + 5) Assert.True(l.Allow(nat, 1300, t));
            if (ms % 1000 is 0 or 10 or 20 or 500) Assert.True(l.Allow(busy, 1300, t));
        }
        Assert.Equal(0, l.Refused);
        var punch = new ReplyLimiter(ReplyLimiter.PunchAnswer);
        for (int i = 0; i < 80; i++) Assert.True(punch.Allow(nat, I76.Net.Anet.HolePunch.Size + 1, i * I76.Net.Anet.HolePunch.Interval));
    }

    /// <summary>The table stays bounded: at the cap the longest idle source goes, and a source whose bucket has filled again is forgotten.</summary>
    [Fact]
    public void TheTableStaysBounded()
    {
        var l = new ReplyLimiter(Q);
        for (int i = 0; i < 100_000; i++)
        {
            l.Allow(V4(0x0a000000u + (uint)i), 100, i / 100_000.0);
            Assert.True(l.Sources <= Q.MaxSources);
        }
        Assert.Equal(Q.MaxSources, l.Sources);
        l.Allow(IPAddress.Parse("198.51.100.7"), 100, 1 + Q.Burst / Q.PerSecond);
        Assert.Equal(1, l.Sources);
    }

    /// <summary>This machine's own queries (loopback, which cannot come from outside) are never limited nor remembered.</summary>
    [Fact]
    public void LoopbackIsNotLimited()
    {
        var l = new ReplyLimiter(Q);
        foreach (var a in new[] { IPAddress.Loopback, IPAddress.Parse("127.0.0.5"), IPAddress.IPv6Loopback, IPAddress.Parse("::ffff:127.0.0.1") })
            for (int i = 0; i < 1000; i++) Assert.True(l.Allow(a, 1300, 0));
        Assert.Equal(0, l.Sources);
    }

    /// <summary>
    /// A server's inbound datagrams from this machine's ports given a public source (one, or a new one for each datagram), and its
    /// answers to those sources sent back to the port: a query looks as if it came from outside.
    /// </summary>
    private sealed class Spoof(Func<IPEndPoint, IPAddress> source) : PacketLayerBase(0)
    {
        private readonly ConcurrentDictionary<IPEndPoint, IPEndPoint> _back = new();
        public override void ProcessInboundPacket(ref IPEndPoint endPoint, ref byte[] data, ref int length)
        {
            if (!IPAddress.IsLoopback(endPoint.Address)) return;
            var fake = new IPEndPoint(source(endPoint), endPoint.Port);
            _back[fake] = endPoint;
            endPoint = fake;
        }
        public override void ProcessOutBoundPacket(ref IPEndPoint endPoint, ref byte[] data, ref int offset, ref int length)
        {
            if (_back.TryGetValue(endPoint, out var real)) endPoint = real;
        }
    }

    private static NetMeleeServer Server(string install, PacketLayerBase layer)
    {
        var s = new NetMeleeServer(new ServerOptions { Install = install, Arena = "m01", Port = 0, Seed = 3, Name = "limited" }, layer);
        s.Start();
        return s;
    }

    /// <summary>Sends <paramref name="count"/> raw queries (as LiteNetLib frames an unconnected message) over about a second, and counts the answers.</summary>
    private static (int Answers, double Seconds, int Size) Flood(int port, int count, int spreadMs = 1000)
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        udp.Client.ReceiveBufferSize = 4 << 20;
        byte[] query = [9, .. Discovery.Query()];
        var target = new IPEndPoint(IPAddress.Loopback, port);
        var t = Stopwatch.StartNew();
        int answers = 0, size = 0;
        void Drain()
        {
            while (udp.Available > 0)
            {
                IPEndPoint? from = null;
                var d = udp.Receive(ref from);
                if (SessionInfo.TryRead(d.AsSpan(1)) is not null) { answers++; size = d.Length; }
            }
        }
        for (int i = 0; i < count; i++)
        {
            udp.Send(query, query.Length, target);
            while (t.Elapsed.TotalMilliseconds < (i + 1) * (double)spreadMs / count) { Drain(); Thread.Sleep(0); }
        }
        double sent = t.Elapsed.TotalSeconds;
        var quiet = Stopwatch.StartNew();
        while (quiet.ElapsedMilliseconds < 500) { Drain(); Thread.Sleep(5); }
        return (answers, sent, size);
    }

    /// <summary>A running server flooded with queries from one outside address answers the burst and then the rate, and logs it.</summary>
    [Fact]
    public void AServerFloodedFromOneAddressAnswersAtTheRate()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = Server(install, new Spoof(_ => IPAddress.Parse("198.51.100.7")));
        var log = new ConcurrentQueue<string>();
        server.Log += log.Enqueue;
        var (answers, seconds, _) = Flood(server.Port, 400);
        Assert.InRange(answers, (int)Q.Burst, (int)(Q.Burst + Q.PerSecond * (seconds + 0.5)) + 1);
        Assert.Equal(1, server.QueryLimit.Sources);
        Assert.Contains(log, m => m.StartsWith("unanswered queries over the rate limit"));
    }

    /// <summary>A forged flood naming a new address in each query: the server's answers stop at the total, and its table at its cap.</summary>
    [Fact]
    public void AServerFloodedFromManyAddressesStopsAtTheTotal()
    {
        if (HostTests.InstallDir is not { } install) return;
        int n = 0;
        using var server = Server(install, new Spoof(_ => V4(0x64400000u + (uint)Interlocked.Increment(ref n))));
        var (answers, seconds, size) = Flood(server.Port, 6000);
        var limit = server.QueryLimit;
        Assert.True(answers > 0 && limit.Refused > 0, $"{n} queries, {answers} answers, {limit.Refused} refused");
        Assert.InRange(limit.Sources, 1, Q.MaxSources);
        // a second's worth at once, then the rate (the answer is a few hundred bytes here)
        Assert.True(limit.Allowed * size <= Q.BytesPerSecond * (1 + seconds + 0.5) + size, $"{limit.Allowed} answers of {size} bytes in {seconds:0.00} s");
        Assert.True(answers <= limit.Allowed);
    }

    /// <summary>Six games browsing from behind one address, each asking once a second as the roster does, are always answered.</summary>
    [Fact]
    public void BrowsingFromBehindOneAddressIsAnswered()
    {
        if (HostTests.InstallDir is not { } install) return;
        using var server = Server(install, new Spoof(_ => IPAddress.Parse("203.0.113.9")));
        var browsers = Enumerable.Range(0, 6).Select(_ => new SessionBrowser()).ToList();
        try
        {
            var t = Stopwatch.StartNew();
            var askedAt = new double[browsers.Count];
            int checks = 0;
            while (t.Elapsed.TotalSeconds < 8)
            {
                for (int i = 0; i < browsers.Count; i++)
                {
                    if (t.Elapsed.TotalSeconds - askedAt[i] >= 1) { askedAt[i] = t.Elapsed.TotalSeconds; browsers[i].Ask("127.0.0.1", server.Port); }
                    browsers[i].Poll();
                }
                if (t.Elapsed.TotalSeconds > 2 && checks++ % 50 == 0)
                    Assert.All(browsers, b => Assert.Single(b.Sessions));
                Thread.Sleep(10);
            }
            Assert.Equal(0, server.QueryLimit.Refused);
            Assert.True(server.QueryLimit.Allowed >= 6 * 7);
        }
        finally { foreach (var b in browsers) b.Dispose(); }
    }
}
