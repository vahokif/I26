using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using I76.Net;

namespace I76.Server;

/// <summary>
/// The host's end of the spectator feed (docs/spectator-feed.md; <see cref="SpectatorWire"/>), on the game's own socket. Nothing is
/// sent until a reader asks: a subscribe is answered with a cookie bound to its address and port (HMAC under a secret of this
/// server's, nothing kept per asker, the answer smaller than the question, at most <see cref="ChallengesPerSecond"/> a second), and
/// only a reader that gives the cookie back from that address is streamed to. A reader silent for 10 seconds is dropped; beyond <see cref="ServerOptions.SpectatorReaders"/> nobody more is taken, and a reader is sent no more than
/// <see cref="ServerOptions.SpectatorBytesPerSecond"/> (a frame that would go over is left out for it). The frames are made on a
/// thread of their own, ten times a second while anyone reads (once a second while nobody plays), each made, compressed and cut
/// once for every reader: the observation (a delta on the one before it, or whole for a reader that has just come or asked again),
/// the roster once a second (each address cut to its prefix) and the CB frames everyone hears.
/// </summary>
internal sealed class SpectatorFeedHost : IDisposable
{
    private sealed class Reader(IPEndPoint at, byte[] cookie, byte streams, double now)
    {
        public readonly IPEndPoint At = at;
        public readonly byte[] Cookie = cookie;
        public byte Streams = streams;
        public double Heard = now, BaselineAt = double.NegativeInfinity, TokensAt = now;
        public bool NeedsBaseline = true, NeedsRoster = true;
        public double Tokens;
        public bool Wants(SpectatorStream s) => (Streams & (1 << ((int)s - 1))) != 0;
    }

    /// <summary>How long a cookie's window is: a cookie is good in its window and the next.</summary>
    public const double WindowSeconds = 30;
    /// <summary>A reader silent this long is dropped (tests shorten it).</summary>
    internal double ReaderTimeout { get; set; } = 10;
    public const int ChallengesPerSecond = 64;
    /// <summary>A whole observation again for one reader at most this often.</summary>
    public const double BaselineSeconds = 0.5;
    /// <summary>The largest frame sent, compressed; a bigger one is dropped (and logged).</summary>
    public const int MaxFrameBytes = 1 << 20;

    private readonly NetMeleeServer _server;
    private readonly Action<IPEndPoint, byte[]> _sendNow;
    private readonly Action<List<(IPEndPoint, byte[])>> _sendBatch;
    private readonly Action<string> _log;
    private readonly byte[] _secret = RandomNumberGenerator.GetBytes(32);
    private readonly object _gate = new();
    private readonly Dictionary<IPEndPoint, Reader> _readers = [];
    private readonly Queue<ObservedCbFrame> _cb = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly AutoResetEvent _wake = new(false);
    private readonly ObservationPipe _pipe = new();
    private readonly ReportChannel _observationReport, _rosterReport, _cbReport, _rankingReport, _vitalsReport;
    private Thread? _thread;
    private volatile bool _stop;
    private volatile int _cbReaders;
    private double _challengeTokens = ChallengesPerSecond, _challengeAt, _nextIdle, _nextRoster, _nextResources;
    private uint _observationSeq, _rosterSeq, _cbSeq;
    private bool _forceWhole = true;
    private ObservedResources? _resources;

    /// <summary>Counts (diagnostics, tests): challenges sent and refused by the rate, readers taken and turned away, frames and bytes sent, frames left out by a reader's rate.</summary>
    public long Challenges, ChallengesLimited, Confirmed, Turned, Frames, Bytes, Datagrams, LeftOut;

    /// <param name="sendNow">Sends one datagram (from the network's thread, under the server's lock).</param>
    /// <param name="sendBatch">Sends the frames' datagrams (from the feed's thread: takes the server's lock).</param>
    public SpectatorFeedHost(NetMeleeServer server, Action<IPEndPoint, byte[]> sendNow, Action<List<(IPEndPoint, byte[])>> sendBatch, Action<string> log)
    {
        _server = server;
        _sendNow = sendNow;
        _sendBatch = sendBatch;
        _log = log;
        _observationReport = new("spectator feed", log);
        _rosterReport = new("spectator feed roster", log);
        _cbReport = new("spectator feed CB", log);
        _rankingReport = new("spectator feed rank", log);
        _vitalsReport = new("spectator feed vitals", log);
    }

    private double Now => _clock.Elapsed.TotalSeconds;
    public int Readers { get { lock (_gate) return _readers.Count; } }
    /// <summary>A reader wants the CB: <see cref="Cb"/> is worth calling.</summary>
    public bool WantsCb => _cbReaders > 0;

    /// <summary>
    /// A datagram on the game's socket (the network's thread, under the server's lock): true if it was the feed's (answered or not).
    /// A broadcast is never answered.
    /// </summary>
    public bool Handle(IPEndPoint from, ReadOnlySpan<byte> d, bool broadcast)
    {
        if (SpectatorWire.KindOf(d) is not { } kind) return false;
        if (broadcast) return true;
        from = new IPEndPoint(from.Address.IsIPv4MappedToIPv6 ? from.Address.MapToIPv4() : from.Address, from.Port);
        double now = Now;
        switch (kind)
        {
            case SpectatorWire.Kind.Subscribe:
            {
                if (!SpectatorWire.TryReadSubscribe(d, out uint nonce)) break;
                _challengeTokens = Math.Min(ChallengesPerSecond, _challengeTokens + (now - _challengeAt) * ChallengesPerSecond);
                _challengeAt = now;
                if (_challengeTokens < 1) { ChallengesLimited++; break; }
                _challengeTokens--;
                Challenges++;
                _sendNow(from, SpectatorWire.Challenge(nonce, SpectatorWire.Cookie(_secret, Window(now), from)));
                break;
            }
            case SpectatorWire.Kind.Confirm:
            {
                if (!SpectatorWire.TryReadCookie(d, kind, out var cookie, out byte streams) || !CookieGood(cookie, from, now)) break;
                streams = streams == 0 ? SpectatorWire.AllStreams : (byte)(streams & SpectatorWire.AllStreams);
                bool first = false;
                lock (_gate)
                {
                    if (_readers.TryGetValue(from, out var r) && CryptographicOperations.FixedTimeEquals(r.Cookie, cookie))
                    {
                        // the confirm again (our first frames lost on the way): the same reader
                        r.Heard = now;
                        r.Streams = streams;
                    }
                    else if (r is not null)
                    {
                        // subscribed again (it heard nothing for a while) with a newer cookie: started over
                        _readers[from] = new Reader(from, cookie.ToArray(), streams, now) { Tokens = _server.Options.SpectatorBytesPerSecond };
                    }
                    else if (_readers.Count >= Math.Max(0, _server.Options.SpectatorReaders)) { Turned++; break; }
                    else
                    {
                        _readers[from] = new Reader(from, cookie.ToArray(), streams, now) { Tokens = _server.Options.SpectatorBytesPerSecond };
                        Confirmed++;
                        first = true;
                    }
                    Recount();
                }
                if (first)
                {
                    _log($"spectator feed: a reader at {from} ({Readers} of {_server.Options.SpectatorReaders})");
                    // the observation from now on (the hooks between two ticks: this is the network's thread, under the lock)
                    _server.StartObservingFeed();
                    Start();
                }
                break;
            }
            case SpectatorWire.Kind.Keepalive or SpectatorWire.Kind.Leave:
            {
                if (!SpectatorWire.TryReadCookie(d, kind, out var cookie, out byte flags)) break;
                lock (_gate)
                {
                    if (!_readers.TryGetValue(from, out var r) || !CryptographicOperations.FixedTimeEquals(r.Cookie, cookie)) break;
                    if (kind == SpectatorWire.Kind.Leave)
                    {
                        _readers.Remove(from);
                        Recount();
                        _log($"spectator feed: the reader at {from} left");
                        break;
                    }
                    r.Heard = now;
                    if ((flags & (byte)SpectatorWire.KeepaliveFlags.Baseline) != 0) r.NeedsBaseline = true;
                }
                break;
            }
        }
        return true;
    }

    private static long Window(double now) => (long)(now / WindowSeconds);

    private bool CookieGood(ReadOnlySpan<byte> cookie, IPEndPoint from, double now)
    {
        long w = Window(now);
        return CryptographicOperations.FixedTimeEquals(cookie, SpectatorWire.Cookie(_secret, w, from))
            || CryptographicOperations.FixedTimeEquals(cookie, SpectatorWire.Cookie(_secret, w - 1, from));
    }

    private void Recount() => _cbReaders = _readers.Values.Count(r => r.Wants(SpectatorStream.Cb));

    /// <summary>A CB frame everyone hears (under the server's lock): kept for the next frame, at most 512.</summary>
    public void Cb(ObservedCbFrame frame)
    {
        lock (_gate)
        {
            if (_cb.Count == 512) _cb.Dequeue();
            _cb.Enqueue(frame);
        }
    }

    private void Start()
    {
        _wake.Set();
        if (_thread is not null) return;
        _thread = new Thread(Run) { Name = "I76 spectator feed", IsBackground = true };
        _thread.Start();
    }

    private void Run()
    {
        double next = Now;
        while (!_stop)
        {
            if (Readers == 0) { _wake.WaitOne(1000); next = Now; continue; }
            double wait = next - Now;
            if (wait > 0) { _wake.WaitOne(TimeSpan.FromSeconds(Math.Min(wait, 0.1))); continue; }
            // ten a second; a round that ran late (the first one's capture) is not made up with a burst
            next += 0.1;
            if (next < Now) next = Now + 0.1;
            try { Sample(Now); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _forceWhole = true;
                _log($"spectator feed: {e.Message}");
                I76.Formats.Diagnostics.CrashLog.Report("the spectator feed's thread", e);
            }
        }
    }

    /// <summary>One round of frames (the feed's thread; tests call it directly).</summary>
    internal void Sample(double now)
    {
        List<Reader> readers;
        ObservedCbFrame[] cb;
        lock (_gate)
        {
            foreach (var gone in _readers.Values.Where(r => now - r.Heard > ReaderTimeout).ToList())
            {
                _readers.Remove(gone.At);
                _log($"spectator feed: the reader at {gone.At} went silent");
            }
            Recount();
            readers = [.. _readers.Values];
            cb = [.. _cb];
            _cb.Clear();
            foreach (var r in readers)
            {
                r.Tokens = Math.Min(_server.Options.SpectatorBytesPerSecond, r.Tokens + (now - r.TokensAt) * _server.Options.SpectatorBytesPerSecond);
                r.TokensAt = now;
            }
        }
        if (readers.Count == 0) return;
        var batch = new List<(IPEndPoint, byte[])>();

        if (cb.Length > 0)
            _cbReport.Try(() =>
            {
                var frame = Make(SpectatorStream.Cb, ++_cbSeq, true, JsonSerializer.SerializeToUtf8Bytes(cb, RosterCapture.FeedJson));
                foreach (var r in readers) if (r.Wants(SpectatorStream.Cb)) Send(r, frame, batch);
            });

        _observationReport.Try(() => Observe(now, readers, batch));

        bool rosterDue = now >= _nextRoster;
        if (rosterDue || readers.Any(r => r.NeedsRoster && r.Wants(SpectatorStream.Roster)))
            _rosterReport.Try(() =>
            {
                if (rosterDue) _nextRoster = now + 1;
                var roster = RosterCapture.Capture(_server, _server.Options.VehicleTelemetry, prefixes: true, _rankingReport, _vitalsReport);
                var frame = Make(SpectatorStream.Roster, ++_rosterSeq, true, JsonSerializer.SerializeToUtf8Bytes(roster, RosterCapture.FeedJson));
                foreach (var r in readers)
                    if (r.Wants(SpectatorStream.Roster) && (rosterDue || r.NeedsRoster) && Send(r, frame, batch)) r.NeedsRoster = false;
            });

        if (batch.Count > 0) _sendBatch(batch);
    }

    private void Observe(double now, List<Reader> readers, List<(IPEndPoint, byte[])> batch)
    {
        var watching = readers.Where(r => r.Wants(SpectatorStream.Observation)).ToList();
        if (watching.Count == 0) return;
        bool baseline = watching.Any(r => r.NeedsBaseline && now - r.BaselineAt >= BaselineSeconds);
        // once a second while nobody plays, as the control channel's
        if (!baseline && now < _nextIdle && _server.Players == 0 && !_server.Invoke(h => h.Bots.Count > 0 || h.Departing)) return;
        _nextIdle = now + 1;
        if (now >= _nextResources) { _resources = ObservationCapture.ProcessResources(); _nextResources = now + 1; }
        // the host's own process (its memory and CPU time) is the supervisor's business, not a spectator's
        var sample = ObservationCapture.Capture(_server, _resources) with { Resources = null };
        bool forced = _forceWhole;
        _forceWhole = true;   // until this sample is out: a failure below leaves nobody a delta on a sample they never had
        var encoded = _pipe.Encode(sample, forced);
        bool allWhole = encoded.Delta is null;
        uint seq = ++_observationSeq;
        Frame? delta = null, whole = null;
        foreach (var r in watching)
        {
            bool give = allWhole || r.NeedsBaseline && now - r.BaselineAt >= BaselineSeconds;
            if (!give && r.NeedsBaseline) continue;   // still waiting for its whole one: a delta is no use to it
            var frame = give
                ? whole ??= Make(SpectatorStream.Observation, seq, true, JsonSerializer.SerializeToUtf8Bytes(sample, RosterCapture.FeedJson))
                : delta ??= Make(SpectatorStream.Observation, seq, false, JsonSerializer.SerializeToUtf8Bytes(encoded, RosterCapture.FeedJson));
            if (!Send(r, frame, batch)) continue;
            if (give) { r.NeedsBaseline = false; r.BaselineAt = now; }
        }
        _forceWhole = false;
    }

    /// <summary>A frame made once for every reader: compressed and cut into datagrams.</summary>
    private sealed record Frame(List<byte[]> Datagrams, int Size);

    private static Frame Make(SpectatorStream stream, uint seq, bool whole, byte[] json)
    {
        var flags = whole ? SpectatorWire.DataFlags.Whole : SpectatorWire.DataFlags.None;
        var payload = SpectatorWire.Compress(json);
        flags |= SpectatorWire.DataFlags.Brotli;
        if (payload.Length > MaxFrameBytes) throw new InvalidOperationException($"a {stream} frame of {payload.Length} bytes is too big to send");
        var datagrams = SpectatorWire.Fragments(stream, flags, seq, payload);
        return new(datagrams, datagrams.Sum(d => d.Length + 1));
    }

    /// <summary>The frame to the reader, within its rate; false if left out.</summary>
    private bool Send(Reader r, Frame frame, List<(IPEndPoint, byte[])> batch)
    {
        // the rate is a budget a frame may overdraw once: a whole observation is not left out for ever behind a small rate
        if (r.Tokens <= 0) { LeftOut++; return false; }
        r.Tokens -= frame.Size;
        foreach (var d in frame.Datagrams) batch.Add((r.At, d));
        Frames++;
        Datagrams += frame.Datagrams.Count;
        Bytes += frame.Size;
        return true;
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread?.Join(5000);
        _thread = null;
    }
}
