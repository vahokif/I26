using System.Diagnostics;
using System.Net;
using I76.Net.Anet;
using LiteNetLib;
using LiteNetLib.Layers;

namespace I76.Net;

/// <summary>One whole frame of the spectator feed: its stream, its number in it, whether it needs no earlier one, and its JSON (UTF-8).</summary>
public sealed record SpectatorFrame(SpectatorStream Stream, uint Seq, bool Whole, byte[] Json)
{
    public string Text => System.Text.Encoding.UTF8.GetString(Json);
}

/// <summary>Where a <see cref="SpectatorFeedClient"/> stands.</summary>
public enum SpectatorState { Idle, Punching, Subscribing, Confirming, Streaming, Failed }

/// <summary>
/// A reader of a game's spectator feed (docs/spectator-feed.md), for any program that wants to watch a game without a seat:
/// it asks the game's own UDP port, directly (<see cref="Connect"/>) or after the hole punch through an anet server that lists
/// the game (<see cref="ConnectVia"/>, as a joiner's), answers the host's cookie, keeps the stream going, puts the pieces of each
/// frame together and hands out whole frames (<see cref="Received"/>). The observation frames are handed out in order with none
/// missing: a delta after a lost frame is dropped and a whole observation asked for again, so feeding every
/// <see cref="SpectatorStream.Observation"/> frame to <c>ObservationPipe.Decode</c> (src/I76.Server) gives whole samples.
/// The roster and the CB frames stand alone. Call <see cref="Poll"/> often (every few milliseconds to every 100); the events are
/// raised from it. Not thread-safe.
/// </summary>
public sealed class SpectatorFeedClient : IDisposable
{
    private readonly EventBasedNetListener _listener = new();
    private readonly NetManager _net;
    private readonly AnetLayer _layer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<(SpectatorStream, uint), Partial> _partials = [];
    private AnetJoiner? _joiner;
    private IPEndPoint? _host;
    private byte[]? _cookie;
    private uint _nonce;
    private double _lastSent, _lastHeard, _lastKeepalive, _lastBaselineAsk = double.NegativeInfinity;
    private long? _lastObservation;
    /// <summary>A delta came with nothing under it, or after a gap: a whole observation is asked for until one comes.</summary>
    private bool _wantBaseline;

    private sealed class Partial(int count, double at)
    {
        public readonly byte[]?[] Pieces = new byte[]?[count];
        public int Got;
        public readonly double At = at;
        public SpectatorWire.DataFlags Flags;
    }

    /// <summary>The streams asked for (bit stream − 1); all by default. Read when the subscription is confirmed.</summary>
    public byte Streams { get; set; } = SpectatorWire.AllStreams;
    /// <summary>How often a keepalive goes (the host drops a reader silent for 10 s).</summary>
    public double KeepaliveSeconds { get; init; } = 2;
    /// <summary>Silence this long while streaming, and the reader subscribes again from the start.</summary>
    public double SilenceSeconds { get; init; } = 10;
    /// <summary>A frame not complete after this long is dropped.</summary>
    public double FragmentSeconds { get; init; } = 2;

    public SpectatorState State { get; private set; }
    /// <summary>Why the hole punch failed (<see cref="SpectatorState.Failed"/>).</summary>
    public string? Failure { get; private set; }
    /// <summary>The host's address being read (the punch's, once reached).</summary>
    public IPEndPoint? Host => _host;

    /// <summary>Whole frames: every roster and CB frame that arrived, the observation frames in order (above).</summary>
    public event Action<SpectatorFrame>? Received;
    public event Action<string>? Log;

    /// <summary>Counts (diagnostics, tests): datagrams and bytes in, frames handed out, observation frames lost, whole ones asked for, pieces dropped.</summary>
    public long Datagrams, Bytes, Frames, ObservationsLost, BaselinesAsked, FramesDropped, Challenges;

    /// <param name="inner">A packet layer under the socket (the tests' NAT).</param>
    public SpectatorFeedClient(PacketLayerBase? inner = null)
    {
        _layer = new AnetLayer(inner);
        _net = new NetManager(_listener, _layer) { UnconnectedMessagesEnabled = true, AutoRecycle = true, IPv6Enabled = false };
        _listener.NetworkReceiveUnconnectedEvent += (ep, reader, type) =>
        {
            var d = reader.GetRemainingBytesSpan();
            if (_joiner?.HandleUnconnected(ep, d) == true) return;
            Receive(AnetLayer.Normal(ep), d);
        };
    }

    /// <summary>The reader's own UDP port (once started).</summary>
    public int LocalPort => _net.LocalPort;

    private double Now => _clock.Elapsed.TotalSeconds;

    /// <summary>Reads the game at host:port (its own UDP port, 7676 by default).</summary>
    public void Connect(IPEndPoint host)
    {
        if (!_net.IsRunning) NetBind.Start(_net);
        _host = AnetLayer.Normal(host);
        Subscribe();
    }

    public void Connect(string host, int port) =>
        Connect(new IPEndPoint(IPAddress.TryParse(host, out var a) ? a : Dns.GetHostAddresses(host).First(x => x.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork), port));

    /// <summary>
    /// Reads a game listed on an anet server, through the server's introduction and the hole punch (<see cref="AnetJoiner"/>, as a
    /// player's join): for a host behind a NAT that lets nobody in unasked. The feed is asked for at the address that answers.
    /// </summary>
    public void ConnectVia(string serverHost, int serverPort, AnetSession game, AnetAddress? privateOverride = null)
    {
        if (!_net.IsRunning) NetBind.Start(_net);
        State = SpectatorState.Punching;
        _joiner = new AnetJoiner(new LiteNetAnetTransport(_net, _layer), serverHost, serverPort, game, (ep, d) => _net.SendUnconnectedMessage(d, ep),
            privateOverride: privateOverride);
        _joiner.Log += m => Log?.Invoke(m);
    }

    private void Subscribe()
    {
        State = SpectatorState.Subscribing;
        _cookie = null;
        _lastObservation = null;
        // the host sends a new reader a whole observation first: asked for only if a delta comes before it
        _wantBaseline = false;
        _partials.Clear();
        _nonce = (uint)Random.Shared.Next();
        Send(SpectatorWire.Subscribe(_nonce));
    }

    private void Send(byte[] d)
    {
        if (_host is null) return;
        _lastSent = Now;
        _net.SendUnconnectedMessage(d, _host);
    }

    public void Poll()
    {
        _net.PollEvents();
        double now = Now;
        if (_joiner is { } j)
        {
            j.Update();
            if (j.Reached is { } at)
            {
                Log?.Invoke($"the host answered from {at}");
                j.Dispose();
                _joiner = null;
                _host = at;
                Subscribe();
            }
            else if (j.Failed is { } why)
            {
                j.Dispose();
                _joiner = null;
                Failure = why;
                State = SpectatorState.Failed;
            }
            return;
        }
        switch (State)
        {
            // the question or its answer lost: asked again (a new nonce each time is not needed: the host keeps nothing)
            case SpectatorState.Subscribing when now - _lastSent >= 0.5:
                Send(SpectatorWire.Subscribe(_nonce));
                break;
            case SpectatorState.Confirming when now - _lastSent >= 0.5:
                Send(SpectatorWire.Confirm(_cookie, Streams));
                break;
            case SpectatorState.Streaming:
                if (now - _lastHeard > SilenceSeconds) { Log?.Invoke("the feed went silent: subscribing again"); Subscribe(); break; }
                bool ask = _wantBaseline && now - _lastBaselineAsk >= 0.5;
                if (ask || now - _lastKeepalive >= KeepaliveSeconds)
                {
                    if (ask) { _lastBaselineAsk = now; BaselinesAsked++; }
                    _lastKeepalive = now;
                    Send(SpectatorWire.Keepalive(_cookie, ask ? SpectatorWire.KeepaliveFlags.Baseline : SpectatorWire.KeepaliveFlags.None));
                }
                break;
        }
        foreach (var key in _partials.Where(p => now - p.Value.At > FragmentSeconds).Select(p => p.Key).ToList())
        {
            _partials.Remove(key);
            FramesDropped++;
        }
    }

    private void Receive(IPEndPoint from, ReadOnlySpan<byte> d)
    {
        if (_host is null || !from.Equals(_host)) return;
        switch (SpectatorWire.KindOf(d))
        {
            case SpectatorWire.Kind.Challenge when State == SpectatorState.Subscribing:
                if (!SpectatorWire.TryReadChallenge(d, out uint nonce, out var cookie) || nonce != _nonce) return;
                Challenges++;
                _cookie = cookie;
                State = SpectatorState.Confirming;
                Send(SpectatorWire.Confirm(cookie, Streams));
                break;
            case SpectatorWire.Kind.Data when State is SpectatorState.Confirming or SpectatorState.Streaming:
                if (!SpectatorWire.TryReadData(d, out var h, out var part)) return;
                Datagrams++;
                Bytes += d.Length + 1;
                _lastHeard = Now;
                if (State == SpectatorState.Confirming) { State = SpectatorState.Streaming; _lastKeepalive = Now; }
                Piece(h, part);
                break;
        }
    }

    private void Piece(SpectatorWire.DataHeaderFields h, ReadOnlySpan<byte> part)
    {
        byte[] payload;
        if (h.Count == 1) payload = part.ToArray();
        else
        {
            var key = (h.Stream, h.Seq);
            if (!_partials.TryGetValue(key, out var p))
            {
                // an observation older than the last handed out will never be used
                if (h.Stream == SpectatorStream.Observation && _lastObservation is { } last && h.Seq <= last) return;
                if (_partials.Count >= 64) return;
                _partials[key] = p = new Partial(h.Count, Now) { Flags = h.Flags };
            }
            if (p.Pieces.Length != h.Count || p.Pieces[h.Index] is not null) return;
            p.Pieces[h.Index] = part.ToArray();
            if (++p.Got < h.Count) return;
            _partials.Remove(key);
            payload = [.. p.Pieces.SelectMany(x => x!)];
        }
        if ((h.Flags & SpectatorWire.DataFlags.Brotli) != 0)
        {
            if (SpectatorWire.Decompress(payload) is not { } plain) { FramesDropped++; return; }
            payload = plain;
        }
        bool whole = (h.Flags & SpectatorWire.DataFlags.Whole) != 0;
        if (h.Stream == SpectatorStream.Observation)
        {
            if (whole)
            {
                // an older whole one (overtaken on the way) is not gone back to
                if (_lastObservation is { } last && h.Seq <= last) return;
                _wantBaseline = false;
            }
            else if (_lastObservation is not { } last || _wantBaseline)
            {
                // a delta with nothing (or the wrong thing) under it: the whole one is asked for, and waited for
                _wantBaseline = true;
                return;
            }
            else if (h.Seq <= last) return;
            else if (h.Seq != last + 1)
            {
                ObservationsLost += h.Seq - last - 1;
                Log?.Invoke($"observations {last + 1}..{h.Seq - 1} lost: asking for a whole one");
                _wantBaseline = true;
                _lastBaselineAsk = double.NegativeInfinity;
                return;
            }
            _lastObservation = h.Seq;
        }
        Frames++;
        Received?.Invoke(new SpectatorFrame(h.Stream, h.Seq, whole, payload));
    }

    /// <summary>Tells the host the reader is gone (it would drop it after 10 s of silence anyway).</summary>
    public void Leave()
    {
        if (_cookie is not null && State is SpectatorState.Confirming or SpectatorState.Streaming) Send(SpectatorWire.Leave(_cookie));
        State = SpectatorState.Idle;
        _cookie = null;
    }

    public void Dispose()
    {
        Leave();
        _joiner?.Dispose();
        _net.Stop();
    }
}
