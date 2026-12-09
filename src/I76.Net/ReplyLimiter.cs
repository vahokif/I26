using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;

namespace I76.Net;

/// <summary>
/// Keeps the game port's answers to unauthenticated datagrams (the session query, the hole punch's probe) from being an amplifier:
/// a few bytes with a forged source would otherwise have the host send up to a datagram to whoever they name, as often as asked. Each
/// source (an IPv4 address, an IPv6 /64) has a token bucket of replies, and all replies together one of bytes. Loopback is not limited
/// (it cannot come from outside). The table is bounded: a source idle long enough for its bucket to be full again is forgotten (nothing
/// is lost), and at the cap the longest idle one goes. Thread-safe.
/// </summary>
public sealed class ReplyLimiter
{
    /// <summary>Per source: <paramref name="PerSecond"/> replies a second after a burst of <paramref name="Burst"/>; all together <paramref name="BytesPerSecond"/> (a second's worth at once).</summary>
    public sealed record Limits(double PerSecond, double Burst, double BytesPerSecond, int MaxSources);

    /// <summary>
    /// The session query: a roster asks each game once a second (an address book entry, a listed game at its address, the LAN
    /// broadcast), so one player is a few a second at most; 8 a second after 16 at once leaves room for several behind one NAT. All
    /// answers together 128 KiB/s: about 100 full answers (<see cref="SessionInfo.AnswerBytes"/>) a second, far more of a usual size.
    /// </summary>
    public static readonly Limits SessionQuery = new(8, 16, 128 * 1024, 4096);

    /// <summary>The hole punch's answers: a joiner probes each of a host's addresses 5 times a second (<see cref="Anet.HolePunch.Interval"/>).</summary>
    public static readonly Limits PunchAnswer = new(10, 20, 16 * 1024, 1024);

    private sealed class Source(ulong key)
    {
        public readonly ulong Key = key;
        public double Tokens, At;
        public LinkedListNode<Source>? Node;
    }

    private readonly Limits _l;
    private readonly Dictionary<ulong, Source> _sources = [];
    /// <summary>The sources, the longest idle first.</summary>
    private readonly LinkedList<Source> _byAge = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _lock = new();
    private double _bytes, _bytesAt = double.NaN;

    /// <summary>Replies allowed and refused so far (the server's log, tests).</summary>
    public long Allowed, Refused;

    public ReplyLimiter(Limits limits) => _l = limits;

    public Limits Settings => _l;
    /// <summary>The sources being remembered.</summary>
    public int Sources { get { lock (_lock) return _sources.Count; } }
    /// <summary>Seconds on the limiter's own clock (the time the overloads without one use).</summary>
    public double Now => _clock.Elapsed.TotalSeconds;

    /// <summary>A reply of <paramref name="bytes"/> to <paramref name="from"/> may go: both buckets have room (and are drawn on).</summary>
    public bool Allow(IPAddress from, int bytes) => Allow(from, bytes, Now);

    public bool Allow(IPAddress from, int bytes, double now)
    {
        if (Exempt(from)) return true;
        lock (_lock)
        {
            var s = Touch(from, now);
            Refill(now);
            if (s.Tokens < 1 || _bytes < bytes) { Refused++; return false; }
            s.Tokens--;
            _bytes -= bytes;
            Allowed++;
            return true;
        }
    }

    /// <summary>
    /// The first half of <see cref="Allow(IPAddress,int)"/>, for a reply that costs something to write: the source's bucket alone
    /// (drawn on when it has room). <see cref="TakeBytes(IPAddress,int)"/> then checks the written reply against the total.
    /// </summary>
    public bool TakeSource(IPAddress from) => TakeSource(from, Now);

    public bool TakeSource(IPAddress from, double now)
    {
        if (Exempt(from)) return true;
        lock (_lock)
        {
            var s = Touch(from, now);
            if (s.Tokens < 1) { Refused++; return false; }
            s.Tokens--;
            return true;
        }
    }

    /// <summary>The second half: a reply of <paramref name="bytes"/> to a source <see cref="TakeSource(IPAddress)"/> let through.</summary>
    public bool TakeBytes(IPAddress from, int bytes) => TakeBytes(from, bytes, Now);

    public bool TakeBytes(IPAddress from, int bytes, double now)
    {
        if (Exempt(from)) return true;
        lock (_lock)
        {
            Refill(now);
            if (_bytes < bytes) { Refused++; return false; }
            _bytes -= bytes;
            Allowed++;
            return true;
        }
    }

    private static bool Exempt(IPAddress a) => IPAddress.IsLoopback(a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a);

    /// <summary>
    /// The bucket's key: an IPv6 address's /64 (one site's, which picks the rest freely), or an IPv4 address (an IPv4-mapped IPv6 one as
    /// itself) under ffff:ffff::/32, multicast, which no datagram comes from.
    /// </summary>
    public static ulong KeyOf(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        Span<byte> b = stackalloc byte[16];
        a.TryWriteBytes(b, out int n);
        return n == 4 ? 0xffff_ffff_0000_0000UL | BinaryPrimitives.ReadUInt32BigEndian(b) : BinaryPrimitives.ReadUInt64BigEndian(b);
    }

    private Source Touch(IPAddress from, double now)
    {
        ulong key = KeyOf(from);
        Forget(now);
        if (_sources.TryGetValue(key, out var s))
        {
            s.Tokens = Math.Min(_l.Burst, s.Tokens + Math.Max(0, now - s.At) * _l.PerSecond);
            _byAge.Remove(s.Node!);
        }
        else
        {
            if (_sources.Count >= _l.MaxSources && _byAge.First is { } oldest) Drop(oldest.Value);
            s = new Source(key) { Tokens = _l.Burst };
            s.Node = new LinkedListNode<Source>(s);
            _sources[key] = s;
        }
        s.At = now;
        _byAge.AddLast(s.Node!);
        return s;
    }

    /// <summary>The sources whose buckets have filled again since they were last heard: as good as never seen.</summary>
    private void Forget(double now)
    {
        double full = _l.Burst / _l.PerSecond;
        while (_byAge.First is { } f && now - f.Value.At >= full) Drop(f.Value);
    }

    private void Drop(Source s)
    {
        _byAge.Remove(s.Node!);
        _sources.Remove(s.Key);
    }

    private void Refill(double now)
    {
        _bytes = double.IsNaN(_bytesAt) ? _l.BytesPerSecond : Math.Min(_l.BytesPerSecond, _bytes + Math.Max(0, now - _bytesAt) * _l.BytesPerSecond);
        _bytesAt = now;
    }
}
