using System.Diagnostics;
using I76.Net;
using I76.Net.Anet;
using LiteNetLib;
using LiteNetLib.Layers;
using LiteNetLib.Utils;

namespace I76.Server;

/// <summary>
/// The network melee's server: a <see cref="MeleeHost"/> on LiteNetLib. It
/// runs the session at the fixed 36 ms tick on its own thread, applies each
/// client's next input (holding the last when none has come), and sends
/// every joined client the tick's events (reliable, ordered) and a snapshot
/// (unreliable): the cars and rounds encoded once, and the client's own car
/// and input ack in front. A scoreboard goes out once a second. Used
/// in-process by the game's listen server and by tools/I76.Server.
/// </summary>
public sealed partial class NetMeleeServer : IDisposable
{
    /// <summary>The round being played; a new one replaces it between rounds (<see cref="Round"/>).</summary>
    public MeleeHost Host { get; private set; }
    private readonly Action<string> _hostLog;
    public ServerOptions Options => Host.Options;
    public event Action<string>? Log;

    private readonly EventBasedNetListener _listener = new();
    private readonly NetManager _net;
    private readonly AnetLayer _layer;
    /// <summary>The game listed on anet servers and the hole punch's host side (<see cref="ListOn"/>); null when not listed.</summary>
    public AnetHost? Anet { get; private set; }
    private readonly Dictionary<int, Seat> _byPeer = [];
    private readonly NetWriter _msg = new(4096);
    private Thread? _thread;
    private volatile bool _stop;
    private readonly object _lock = new();

    /// <summary>Bytes sent in snapshots, events and scoreboards (per kind), and how many snapshots.</summary>
    public long SnapshotBytes, EventBytes, ScoreBytes, Snapshots, SplitSnapshots, SnapshotPieces;
    /// <summary>Event bytes sent, by <see cref="EventKind"/> (each event's size times its recipients; the load test's breakdown).</summary>
    public readonly long[] EventBytesByKind = new long[32];
    private readonly Action<I76.Net.NetEvent, int> _sized;
    public int LastSnapshotSize, MaxSnapshotSize;
    /// <summary>Snapshots sent in full (no baseline: a joiner, a client whose acks stopped).</summary>
    public long FullSnapshots;
    /// <summary>Time spent writing and sending snapshots (s), and their bytes by part: the head (own car, motion), the cars, the rounds.</summary>
    public double SnapshotSeconds;
    public long HeadBytes, CarBytes, RoundBytes;
    /// <summary>Every byte the socket has sent (LiteNetLib's count: headers, acks, resends and all).</summary>
    public long BytesSent => _net.Statistics.BytesSent;
    public long BytesReceived => _net.Statistics.BytesReceived;
    /// <summary>Each tick's time (simulation and sending, ms), raised on the tick thread (the load test's measure).</summary>
    public event Action<double>? Ticked;
    /// <summary>How long the last tick's simulation and sending took, ms.</summary>
    public double TickMs { get; private set; }
    /// <summary>Set once the game is over and the clients have been told; the console server exits some time after.</summary>
    public double? OverAt { get; private set; }
    /// <summary>Rounds played before the current one (0 in the first). Each is a new <see cref="Host"/>.</summary>
    public int Round { get; private set; }
    /// <summary>
    /// The game carries on after its end (<see cref="ServerOptions.Rounds"/>) and has not failed to: the console server stays. A co-op
    /// campaign carries on unless its last mission was won (<see cref="RoundPlan.NextCoop"/>).
    /// </summary>
    public bool CarriesOn => Options.Rounds && !_roundsFailed && (Options.Coop is null || NextCoop() is not null);
    private ServerOptions? NextCoop() => RoundPlan.NextCoop(Options, (Host.Mode as CoopMode)?.Won);
    private bool _roundsFailed, _skipPause;
    /// <summary>Seconds left of the standings pause, or null when a round is being played.</summary>
    public double? NextRoundIn { get { lock (_lock) return OverAt is { } o && CarriesOn ? Math.Max(0, Options.RoundPause - (Now - o)) : null; } }
    /// <summary>The standings pause ends now (a listen host's "Next Round").</summary>
    public void SkipPause() { lock (_lock) _skipPause = true; }
    /// <summary>A round is starting: the old one's players are being moved to the new one (tests).</summary>
    public event Action<MeleeHost>? RoundStarted;
    public int Port => _net.LocalPort;
    public int Players { get { lock (_lock) return Host.Seats.Count + _lobby.Count; } }

    /// <summary>
    /// Builds the arena (seconds, from the install) and opens the port; <see cref="Start"/> runs it. The socket carries
    /// anet's lobby traffic too (<see cref="AnetLayer"/>); <paramref name="inner"/> is a packet layer under it (the tests' NAT).
    /// </summary>
    public NetMeleeServer(ServerOptions o, PacketLayerBase? inner = null) : this(new MeleeHost(o), inner) { }

    /// <summary>On a game already built (a successor's restored one, <see cref="Resume"/>, on <paramref name="port"/>).</summary>
    private NetMeleeServer(MeleeHost host, PacketLayerBase? inner, int? port = null)
    {
        var o = host.Options;
        Host = host;
        _sized = (e, n) => EventBytesByKind[(int)e.Kind & 31] += n;
        _hostLog = m => Log?.Invoke(m);
        Host.Log += _hostLog;
        _layer = new AnetLayer(inner);
        _net = new NetManager(_listener, _layer)
        {
            AutoRecycle = true, DisconnectTimeout = 15000, EnableStatistics = true, UpdateTime = 5, MtuDiscovery = true,
            // channel 1: a custom map's pieces (MapTransferLimits.Channel), queued apart from the game's reliable messages
            ChannelsCount = 2,
            // the session queries: LAN broadcasts, and an address book's direct ones
            UnconnectedMessagesEnabled = true, BroadcastReceiveEnabled = true,
        };
        _listener.NetworkReceiveUnconnectedEvent += (ep, reader, type) =>
        {
            // a stray datagram must never stop the server: whatever goes wrong with one is logged and it is dropped
            try { Unconnected(ep, reader, type); }
            catch (Exception ex) { Faulted($"a datagram from {ep}", ex); }
        };
        if (o.SpectatorFeed)
            _spectators = new SpectatorFeedHost(this, (ep, d) => _net.SendUnconnectedMessage(d, ep),
                batch => { lock (_lock) foreach (var (ep, d) in batch) _net.SendUnconnectedMessage(d, ep); }, m => Log?.Invoke(m));
        _listener.ConnectionRequestEvent += req =>
        {
            try { OnRequest(req); }
            catch (Exception ex)
            {
                Faulted($"{req.RemoteEndPoint}'s join request", ex);
                try { req.RejectForce(); } catch (Exception) { }   // (answered already)
            }
        };
        _listener.PeerConnectedEvent += peer =>
        {
            try { OnConnected(peer); }
            catch (Exception ex) { Faulted($"{peer}'s connection", ex); Turn(peer, ServerError); }
        };
        _listener.PeerDisconnectedEvent += (p, info) =>
        {
            _joined.Remove(p.Id);
            _joinSequences.Remove(p.Id);
            _carriedMidRound.Remove(p.Id);
            if (_invites.FindIndex(x => x.Peer.Id == p.Id) is var ii and >= 0) { Log?.Invoke($"{_invites[ii].Request.Name} left before the host answered ({info.Reason})"); _invites.RemoveAt(ii); }
            if (_byPeer.Remove(p.Id, out var s)) Host.Leave(s, info.Reason.ToString());
            else if (_lobby.Find(x => x.Peer.Id == p.Id) is { } lm) LobbyLeft(lm, info.Reason.ToString());
            else if (_waiting.Remove(p.Id, out var w))
                Log?.Invoke($"{w.Request.Name} left before joining{(w.Queue.Count > 0 ? $", the map {w.Sent / 1024} KiB in" : "")} ({info.Reason})");
        };
        _listener.NetworkReceiveEvent += (p, reader, ch, how) =>
        {
            if (Tap is { } tap) tap(reader.RawData.AsSpan(reader.Position, reader.AvailableBytes).ToArray());
            // anything else a message runs into is the server's bug or a peer's garbage: that peer goes, the game goes on (on this
            // thread an escaping exception would stop the server for everyone)
            if (_waiting.TryGetValue(p.Id, out var w))
            {
                try { ReceiveWaiting(w, reader.GetRemainingBytesSpan()); }
                catch (WireException ex) { Log?.Invoke($"{w.Request.Name}: malformed message before joining ({ex.Message})"); Refuse(w, "malformed map message"); }
                catch (Exception ex) { Faulted($"{w.Request.Name}'s message before joining", ex); Refuse(w, ServerError); }
                return;
            }
            if (_lobby.Find(x => x.Peer.Id == p.Id) is { } lobbyer)
            {
                try { ReceiveLobby(lobbyer, reader.GetRemainingBytesSpan()); }
                catch (WireException ex) { Log?.Invoke($"{lobbyer.Request.Name}: malformed message ({ex.Message})"); }
                catch (Exception ex) { Faulted($"{lobbyer.Request.Name}'s message in the lobby", ex); Turn(p, ServerError); }
                return;
            }
            if (!_byPeer.TryGetValue(p.Id, out var s)) return;
            try { Receive(p, s, reader.GetRemainingBytesSpan()); }
            catch (WireException ex) { Log?.Invoke($"{s.Name}: malformed message ({ex.Message})"); }
            catch (Exception ex) { Faulted($"{s.Name}'s message", ex); Turn(p, ServerError); }
        };
        _listener.NetworkLatencyUpdateEvent += (p, latency) => { if (_byPeer.TryGetValue(p.Id, out var s)) { s.Ping.Add(p.RoundTripTime); s.Rtt = s.Ping.Low; } };
        if (!I76.Net.NetBind.Start(_net, port ?? o.Port)) throw new IOException($"could not open UDP port {port ?? o.Port}");
        Log?.Invoke($"listening on UDP {_net.LocalPort}");
        _lobbyOpen = o.Lobby && o.Coop is not null && port is null;
        if (o.HostMigration) _mig = new MigrationHostSide();
    }

    /// <summary>What the server says about its arena's files at the start (null for a stock arena).</summary>
    public string? MapNote => Host.MapOffer is { } m
        ? $"custom map {m.Mission}: {m.Files.Count} files, {m.TotalSize / 1024} KiB, hash {m.HashHex[..16]}; {(m.Shared ? "shared with players who lack it" : $"not shared: {m.Reason}")}"
        : null;

    /// <summary>What the server says about its Smooth Terrain ground grid at the start (null without one).</summary>
    public string? GroundNote => Host.Ground is { } g ? $"ground grid {g.ShortHash}: {g.Chunks} chunks, sent to players who lack it" : null;

    private readonly Dictionary<int, JoinRequest> _requests = [];

    /// <summary>What a player hears when the server drops them over its own error (the server goes on).</summary>
    public const string ServerError = "the server ran into an error with your connection (its log says more)";

    /// <summary>A peer's message or datagram ran into an exception: logged and reported; the caller drops that peer only.</summary>
    private void Faulted(string what, Exception ex)
    {
        Faults++;
        Log?.Invoke($"{what} failed: {ex}");
        I76.Formats.Diagnostics.CrashLog.Report($"the server: {what} failed; that peer was dropped", ex);
    }

    /// <summary>Messages that ran into an exception the server caught (each dropped its peer).</summary>
    public int Faults { get; private set; }
    /// <summary>Every message from a client as it came (the tests record a session's).</summary>
    internal Action<byte[]>? Tap;

    private void Unconnected(System.Net.IPEndPoint ep, NetPacketReader reader, UnconnectedMessageType type)
    {
        // (GetRemainingBytesSpan consumes the reader: taken once)
        var data = reader.GetRemainingBytesSpan();
        if (Anet?.HandleUnconnected(ep, data) == true || MigrationProbe(ep, data)) return;
        // the spectator feed's (docs/spectator-feed.md): answered when it is on, and with it off ignored as any stray datagram
        if (_spectators?.Handle(ep, data, type == UnconnectedMessageType.Broadcast) == true) return;
        if (!Discovery.IsQuery(data)) return;
        // a few bytes asking for up to a datagram: limited per source and in all, or a forged source has us flood whoever it names
        if (!QueryLimit.TakeSource(ep.Address)) { QueryRefused(); return; }
        _msg.Clear();
        Info().Write(_msg);
        if (!QueryLimit.TakeBytes(ep.Address, _msg.Length + 1)) { QueryRefused(); return; }
        _net.SendUnconnectedMessage(_msg.Span, ep);
    }

    private void OnRequest(ConnectionRequest req)
    {
        JoinRequest j;
        try
        {
            var r = new NetReader(req.Data.GetRemainingBytesSpan());
            j = JoinRequest.Read(ref r);
        }
        catch (WireException) { req.RejectForce(); return; }
        // a player of the game this one took over, coming back to its seat (host migration)
        if (j.Rejoin is not null) { RequestRejoin(req, j); return; }
        string? why;
        try
        {
            why = j.Version != Protocol.Version ? $"protocol {j.Version}; this server speaks {Protocol.Version}"
                : ServerCommands && ServerChat.Reserved(j.Name) ? "that name is the server's: choose another"
                : CheckBan(req.RemoteEndPoint.Address, j.Name) ?? CheckPassword(req.RemoteEndPoint, j.Password)
                ?? (_lobbyClosed ? LobbyClosedText : Host.Seats.Count + _lobby.Count + _requests.Count + _waiting.Count + _invites.Count >= Options.MaxPlayers ? "the server is full"
                : Host.Over ? (CarriesOn ? "between rounds: try again in a few seconds" : Options.Coop is not null ? "the mission is over" : "the melee is over")
                : Host.Mode.CanJoin() ?? Host.CheckJoin(j.Car, j.Config));
        }
        catch (Exception ex)
        {
            // whatever a request holds (its car is anyone's file), checking it must not end the game for everyone:
            // an exception here would escape the poll and stop the server (a car whose armour overflowed the check did)
            Log?.Invoke($"checking {req.RemoteEndPoint}'s join failed: {ex}");
            why = "the server could not check your car";
        }
        if (why is not null)
        {
            var w = new NetDataWriter();
            w.Put(why);
            Log?.Invoke($"refused {req.RemoteEndPoint}: {why}");
            req.Reject(w);
            return;
        }
        var peer = req.Accept();
        _requests[peer.Id] = j;
    }

    private readonly Dictionary<System.Net.IPAddress, double> _wrongAt = [];
    /// <summary>The password's answer to each address and port lately, with the password it was given and when.</summary>
    private readonly Dictionary<System.Net.IPEndPoint, (string Given, string? Why, double At)> _passwordAnswers = [];
    /// <summary>
    /// How long a join request from the same address and port with the same password counts as the same try. LiteNetLib sends a
    /// connect request again every half second (ten times) until it hears back, and when the client misses the first answer (lost
    /// on the way, or read by an older client before it had filed its own connection: <c>AnetLayer.ConnectFiled</c>) each repeat
    /// comes here as a new request, and the client takes the answer to a repeat. A repeat that counted as a try would turn a
    /// wrong password into "too many tries", and push the wait on for the right one after it.
    /// </summary>
    internal const double PasswordRepeatSeconds = 5;
    /// <summary>The password limiter's clock, in seconds (tests stand it still or move it on).</summary>
    internal Func<double> PasswordClock { get; set; } = () => Now;

    /// <summary>
    /// Why the password turns a join away (null: it is right, or the game is open). A wrong one blocks that address's next
    /// try for <see cref="Protocol.PasswordRetrySeconds"/>, whatever it holds, so guessing is not quick. Asking without a
    /// password (to learn that one is needed) does not count as a try, nor does the same request again
    /// (<see cref="PasswordRepeatSeconds"/>): it has the answer it had.
    /// </summary>
    internal string? CheckPassword(System.Net.IPEndPoint from, string given)
    {
        if (Options.Password.Length == 0) return null;
        double now = PasswordClock();
        from = new System.Net.IPEndPoint(from.Address, from.Port);   // a plain key (LiteNetLib's may be one of its own)
        if (_passwordAnswers.TryGetValue(from, out var last) && last.Given == given && now - last.At < PasswordRepeatSeconds) return last.Why;
        var why = CheckPassword(from.Address, given, now);
        if (_passwordAnswers.Count > 1024) _passwordAnswers.Clear();
        _passwordAnswers[from] = (given, why, now);
        return why;
    }

    private string? CheckPassword(System.Net.IPAddress from, string given, double now)
    {
        var want = Options.Password;
        if (_wrongAt.TryGetValue(from, out var at) && now - at < Protocol.PasswordRetrySeconds)
        {
            _wrongAt[from] = now;
            return Protocol.PasswordTooSoon;
        }
        if (given.Length == 0) return Protocol.NeedsPassword;
        if (System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(want), System.Text.Encoding.UTF8.GetBytes(given)))
        {
            _wrongAt.Remove(from);
            return null;
        }
        if (_wrongAt.Count > 1024) _wrongAt.Clear();
        _wrongAt[from] = now;
        return Protocol.WrongPassword;
    }

    /// <summary>
    /// A client connected and not yet seated: it was offered the custom arena (<see cref="MeleeHost.MapOffer"/>) and is
    /// deciding, downloading (<see cref="Queue"/>: the files and offsets still to send) or about to say it is ready. Its
    /// seat is held for it (the full check counts it).
    /// </summary>
    private sealed class Waiting(NetPeer peer, JoinRequest request, double since)
    {
        public NetPeer Peer { get; } = peer;
        public JoinRequest Request { get; } = request;
        public double Since { get; } = since;
        /// <summary>The files still to send and where each is up to, sent one after the other.</summary>
        public readonly List<(int File, uint Offset)> Queue = [];
        public bool Requested;
        public double Credit;
        public long Sent;
        /// <summary>Past the map (or without one): offered the ground grid (protocol 34); where its download is up to, −1 before it asks.</summary>
        public bool Ground;
        public long GroundFrom = -1;
    }

    private readonly Dictionary<int, Waiting> _waiting = [];
    /// <summary>What each seated peer asked for when it joined (its car and configuration, for the next round's seat).</summary>
    private readonly Dictionary<int, JoinRequest> _joined = [];
    private double _mapCredit, _lastPump;

    /// <summary>The session queries' answers (<see cref="ReplyLimiter.SessionQuery"/>) and the hole punch's (<see cref="ReplyLimiter.PunchAnswer"/>).</summary>
    public ReplyLimiter QueryLimit { get; } = new(ReplyLimiter.SessionQuery);
    public ReplyLimiter PunchLimit { get; } = new(ReplyLimiter.PunchAnswer);
    private double _queryLogAt = double.NegativeInfinity;
    private long _queryRefusedLogged;

    /// <summary>A query left unanswered by the limits: said in the log at most once a minute, with how many since.</summary>
    private void QueryRefused()
    {
        double now = QueryLimit.Now;
        if (now - _queryLogAt < 60) return;
        long refused = QueryLimit.Refused + PunchLimit.Refused;
        Log?.Invoke($"unanswered queries over the rate limit: {refused - _queryRefusedLogged} since the last report");
        (_queryLogAt, _queryRefusedLogged) = (now, refused);
    }

    private bool Refused() { QueryRefused(); return false; }

    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency * NetClock.Scale;
    /// <summary>Bytes of custom maps sent, and the clients that finished a download.</summary>
    public long MapBytes;
    public int MapDownloads;
    /// <summary>Clients connected and not yet seated (offered the map, downloading it).</summary>
    public int WaitingCount { get { lock (_lock) return _waiting.Count; } }

    private void OnConnected(NetPeer peer)
    {
        if (BindRejoin(peer)) return;
        if (!_requests.Remove(peer.Id, out var j)) { _net.DisconnectPeer(peer); return; }
        // INVITE ONLY: the join waits for the host's answer; a listen host's own join, the first, does not
        bool host = Options.ListenHost && !_hostIn;
        _hostIn = true;
        if (host) _hostPeer = peer.Id;
        if (Options.InviteOnly && !host)
        {
            _invites.Add(new Invite(peer, j, Now));
            _msg.Clear();
            _msg.U8((byte)MsgType.JoinWait);
            peer.Send(_msg.Span, DeliveryMethod.ReliableOrdered);
            Log?.Invoke($"{j.Name} asks to join from {peer} (invite only): waiting for the host's answer");
            InviteAsked?.Invoke(j.Name);
            return;
        }
        Admit(peer, j);
    }

    private bool _hostIn;

    /// <summary>A join let in: the custom arena's offer first, or the seat at once.</summary>
    private void Admit(NetPeer peer, JoinRequest j)
    {
        if (!Offer(peer, j)) Seat(peer, j);
    }

    /// <summary>
    /// What a join hears of before its seat: the custom arena's offer (its files), else the ground grid's (protocol 34: the Smooth Terrain
    /// ground the game drives on); false when there is neither, and the seat comes at once.
    /// </summary>
    private bool Offer(NetPeer peer, JoinRequest j, bool hasGround = false)
    {
        if (Host.MapOffer is { } offer)
        {
            // a custom arena: the client hears of its files first, and is seated once it has them
            _waiting[peer.Id] = new Waiting(peer, j, Now);
            _msg.Clear();
            offer.Write(_msg);
            peer.Send(_msg.Span, DeliveryMethod.ReliableOrdered);
            return true;
        }
        if (Host.Ground is null || hasGround) return false;
        OfferGround(new Waiting(peer, j, Now));
        return true;
    }

    /// <summary>The ground grid offered (by its hash): the client says it has it, or asks for it.</summary>
    private void OfferGround(Waiting w)
    {
        w.Ground = true;
        _waiting[w.Peer.Id] = w;
        _msg.Clear();
        new GroundOffer(Host.Ground!.Hash).Write(_msg);
        w.Peer.Send(_msg.Span, DeliveryMethod.ReliableOrdered);
    }

    /// <summary>An invite-only join waiting for the host: when it asked.</summary>
    private sealed record Invite(NetPeer Peer, JoinRequest Request, double Since);
    /// <summary>The joins waiting for the host's answer, the one asked about first (the head of the queue).</summary>
    private readonly List<Invite> _invites = [];

    /// <summary>The join the host is being asked about ("Let %s join the game?"): the player's name and how long ago they asked; null with none.</summary>
    public (string Name, double Seconds)? PendingInvite { get { lock (_lock) return _invites.Count > 0 ? (_invites[0].Request.Name, Now - _invites[0].Since) : null; } }
    /// <summary>How many joins are waiting for the host's answer.</summary>
    public int InvitesWaiting { get { lock (_lock) return _invites.Count; } }
    /// <summary>A join asks to be let in (an invite-only game): its name. Raised on the tick thread.</summary>
    public event Action<string>? InviteAsked;

    /// <summary>
    /// The host's answer to the join asked about (INVITE_ACCEPT / INVITE_DECLINE / INVITE_SKIP): let in, turned away ("The host has rejected you..."), or put at the back of the queue, keeping the
    /// time it asked (so a skip does not lengthen its 30 s). Returns the name answered, or null with nobody waiting.
    /// </summary>
    public string? AnswerInvite(InviteAnswer answer)
    {
        lock (_lock)
        {
            if (_invites.Count == 0) return null;
            var i = _invites[0];
            _invites.RemoveAt(0);
            switch (answer)
            {
                case InviteAnswer.Accept:
                    Log?.Invoke($"the host lets {i.Request.Name} join");
                    if (Host.Over) { Turn(i.Peer, "the melee is over"); break; }
                    Admit(i.Peer, i.Request);
                    break;
                case InviteAnswer.Decline:
                    Log?.Invoke($"the host turns {i.Request.Name} away");
                    Turn(i.Peer, Protocol.InviteDeclined);
                    break;
                default:
                    _invites.Add(i);
                    if (_invites.Count > 1) InviteAsked?.Invoke(_invites[0].Request.Name);
                    break;
            }
            return i.Request.Name;
        }
    }

    /// <summary>Joins unanswered for <see cref="Protocol.InviteSeconds"/> are turned away ("Your request timed out").</summary>
    private void ExpireInvites()
    {
        bool head = false;
        for (int k = _invites.Count - 1; k >= 0; k--)
        {
            if (Now - _invites[k].Since < Options.InviteSeconds) continue;
            var i = _invites[k];
            head |= k == 0;
            _invites.RemoveAt(k);
            Log?.Invoke($"{i.Request.Name}'s request to join timed out (no answer in {Options.InviteSeconds:0} s)");
            Turn(i.Peer, Protocol.InviteTimedOut);
        }
        if (head && _invites.Count > 0) InviteAsked?.Invoke(_invites[0].Request.Name);
    }

    private void Turn(NetPeer peer, string why)
    {
        var d = new NetDataWriter();
        d.Put(why);
        _net.DisconnectPeer(peer, d);
    }

    /// <summary>
    /// The host boots a player (BOOT_n; i26-server's <c>kick</c>): by
    /// slot number or name. The player is told (<see cref="Protocol.Booted"/>), the others see them leave, and the car is
    /// blown up as a leaver's. Returns null when done, else why not.
    /// </summary>
    public string? Kick(string who)
    {
        lock (_lock)
        {
            who = who.Trim();
            if (_lobbyOpen && KickFromLobby(who)) return null;
            if (FindSeat(who) is not { } seat) return Host.BootBot(who);
            var peer = (NetPeer)seat.Connection!;
            _byPeer.Remove(peer.Id);
            _joined.Remove(peer.Id);
            Host.Leave(seat, "booted");
            Log?.Invoke($"{seat.Name} was booted");
            Turn(peer, Protocol.Booted);
            return null;
        }
    }

    /// <summary>A connected player's seat by slot number, name, or a unique start of a name (case does not matter); null if none.</summary>
    private Seat? FindSeat(string who)
    {
        var seat = int.TryParse(who, out int slot) ? _byPeer.Values.FirstOrDefault(x => x.Slot == slot) : null;
        return seat ?? _byPeer.Values.FirstOrDefault(x => x.Name.Equals(who, StringComparison.OrdinalIgnoreCase))
            ?? (_byPeer.Values.Where(x => x.Name.StartsWith(who, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: 1 } one ? one[0] : null);
    }

    /// <summary>Boots the player in this slot (the listen host's BOOT keys).</summary>
    public string? Kick(int slot) => Kick(slot.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private void Seat(NetPeer peer, JoinRequest j)
    {
        // a connection seen before is being carried into a new round, not arriving
        bool arrival = Options.Observe && !_joined.ContainsKey(peer.Id);
        string name;
        // a co-op game that has not started gathers its players in the lobby first (NetMeleeServer.Lobby.cs)
        if (_lobbyOpen) name = LobbyJoin(peer, j);
        else
        {
            // the join was checked when it asked; a custom map's or the ground's download later the game may be another: a co-op
            // team all dead meanwhile (nobody to come in beside), its seats taken, its mission over
            if (Host.Mode.CanJoin() is { } why)
            {
                Log?.Invoke($"refused {j.Name} at the seat: {why}");
                Turn(peer, why);
                return;
            }
            Seat s;
            try { s = SeatIn(peer, j); }
            catch (Exception ex)
            {
                Faulted($"seating {j.Name}", ex);
                Turn(peer, "the server could not seat you: " + ex.Message);
                return;
            }
            SendAccept(peer, s);
            name = s.Name;
        }
        if (arrival) NoteArrival(peer, name);
    }

    private Seat SeatIn(NetPeer peer, JoinRequest j)
    {
        var s = Host.Join(j.Name, j.Car, j.Team, peer, j.Config, j.Paint);
        if (_carriedMidRound.Remove(peer.Id)) s.CarriedAcceptAt = Now;
        Host.Withhold(s);
        _byPeer[peer.Id] = s;
        _joined[peer.Id] = j;
        return s;
    }

    private void SendAccept(NetPeer peer, Seat s)
    {
        _msg.Clear();
        Host.AcceptFor(s).Write(_msg);
        peer.Send(_msg.Span, DeliveryMethod.ReliableOrdered);
        SendCraters(s);
        SendWrecks(s);
        Log?.Invoke($"{s.Name} connected from {peer}");
        if (Host.CbMuted.Contains(s.Name)) TellMuted(s, true);
    }

    /// <summary>
    /// The craters made before this client came (the Craterizer's, docs/multiplayer.md): a client stamps a crater from its blast's
    /// impact however late the event comes (<see cref="ClientWorld"/>), and an impact older than its stale window changes state only,
    /// so each crater's impact goes to the joiner alone, oldest first, dated two seconds back: stamped, not drawn or heard. The
    /// others have them already (a second stamp would deepen theirs).
    /// </summary>
    private void SendCraters(Seat s)
    {
        if (Host.Setup.World.Craters is not { Count: > 0 } craters) return;
        var stamps = new List<I76.Net.NetEvent>(craters.Count);
        foreach (var c in craters.Stamps)
        {
            var at = new System.Numerics.Vector3(c.X, 0, c.Z);   // (the stamp reads its x and z)
            stamps.Add(new ImpactEvent("null", "null", at, 0, (byte)I76.Sim.Weapons.Combat.CraterKind, at, System.Numerics.Vector3.UnitY, new System.Numerics.Vector3(0, -1, 0)));
        }
        uint back = (uint)Options.Rate.TicksFor(2f);
        SendPrivateEvents(s, stamps, Host.Tick > back ? Host.Tick - back : 0);
    }

    /// <summary>
    /// A co-op joiner's mirror builds the mission's cars whole and draws a burnt hull only on a kill event: the AI cars already destroyed
    /// are told to this game alone as wrecks made before it came (<see cref="KilledEvent.Before"/>), drawn with no explosion and no fire.
    /// One whose driver was killed (0x4000) stands whole and is left out. At most the mission's cars, once a join.
    /// </summary>
    private void SendWrecks(Seat s)
    {
        if (Host.Tick == 0 || Host.Mode is not CoopMode coop) return;
        var wrecks = Host.Setup.World.Vehicles.Where(v => ((uint)v.Flags & 0x4020) == 0x20 && coop.Group.SeatOf(v) is null)
            .Select(v => (I76.Net.NetEvent)new KilledEvent(v.NetId & 0xffffff, false, Before: true)).ToList();
        if (wrecks.Count > 0) SendPrivateEvents(s, wrecks);
    }

    private void Refuse(Waiting w, string why)
    {
        _waiting.Remove(w.Peer.Id);
        var d = new NetDataWriter();
        d.Put(why);
        _net.DisconnectPeer(w.Peer, d);
    }

    /// <summary>A player of this game on the way into a round that ended meanwhile: the next one takes it along (<see cref="StartRound"/>).</summary>
    private bool KeepsForNext(Waiting w) => CarriesOn && _joined.ContainsKey(w.Peer.Id);

    /// <summary>A client before its seat: asks for the map's files, says it has the map, or leaves.</summary>
    private void ReceiveWaiting(Waiting w, ReadOnlySpan<byte> data)
    {
        if (w.Ground) { ReceiveGround(w, data); return; }
        var offer = Host.MapOffer!;
        var r = new NetReader(data);
        switch ((MsgType)r.U8())
        {
            case MsgType.MapRequest:
            {
                var q = MapRequest.Read(ref r);
                if (!q.Hash.AsSpan().SequenceEqual(offer.Hash)) { Refuse(w, "that is not this server's map"); return; }
                if (!offer.Shared) { Refuse(w, offer.Reason.Length > 0 ? offer.Reason : "the host does not share maps"); return; }
                w.Queue.Clear();
                foreach (var (f, o) in q.From)
                {
                    if (f >= offer.Files.Count || o > offer.Files[f].Size) throw new WireException($"map file {f} from {o}");
                    if (o < offer.Files[f].Size && !w.Queue.Any(x => x.File == f)) w.Queue.Add((f, o));
                }
                if (!w.Requested) Log?.Invoke($"{w.Request.Name} is downloading the map ({q.From.Sum(x => offer.Files[x.File].Size - x.Offset) / 1024} KiB)");
                w.Requested = true;
                break;
            }
            case MsgType.MapReady:
            {
                var hash = r.Bytes(32);
                if (!hash.SequenceEqual(offer.Hash)) { Refuse(w, "the map does not match the host's"); return; }
                if (Host.Over)
                {
                    if (KeepsForNext(w)) w.Requested = true;   // (answered: it waits for the round)
                    else Refuse(w, "the melee is over");
                    return;
                }
                _waiting.Remove(w.Peer.Id);
                if (w.Requested) { MapDownloads++; Log?.Invoke($"{w.Request.Name} has the map ({w.Sent / 1024} KiB sent)"); }
                // the ground grid next, if the game has one
                if (Host.Ground is not null) OfferGround(new Waiting(w.Peer, w.Request, Now));
                else Seat(w.Peer, w.Request);
                break;
            }
            case MsgType.Leave:
                Refuse(w, "left");
                break;
        }
    }

    /// <summary>A client before its seat, offered the ground grid: asks for it, says it has it, or leaves.</summary>
    private void ReceiveGround(Waiting w, ReadOnlySpan<byte> data)
    {
        var ground = Host.Ground!;
        var r = new NetReader(data);
        switch ((MsgType)r.U8())
        {
            case MsgType.GroundRequest:
            {
                var q = GroundRequest.Read(ref r);
                if (!q.Hash.AsSpan().SequenceEqual(ground.Hash)) { Refuse(w, "that is not this server's ground"); return; }
                if (w.GroundFrom < 0) Log?.Invoke($"{w.Request.Name} is downloading the ground ({ground.ShortHash})");
                w.GroundFrom = q.Offset;
                w.Requested = true;
                // packed on the pool once (seconds on a big map): the pieces go once it is
                _ = ground.Packed();
                break;
            }
            case MsgType.GroundReady:
            {
                var hash = r.Bytes(32);
                if (!hash.SequenceEqual(ground.Hash)) { Refuse(w, "the ground does not match the host's"); return; }
                if (Host.Over)
                {
                    if (KeepsForNext(w)) w.Requested = true;   // (answered: it waits for the round)
                    else Refuse(w, "the melee is over");
                    return;
                }
                _waiting.Remove(w.Peer.Id);
                if (w.Requested) { GroundDownloads++; Log?.Invoke($"{w.Request.Name} has the ground ({w.Sent / 1024} KiB sent)"); }
                Seat(w.Peer, w.Request);
                break;
            }
            case MsgType.Leave:
                Refuse(w, "left");
                break;
        }
    }

    /// <summary>The clients that finished downloading the ground grid.</summary>
    public int GroundDownloads;

    /// <summary>
    /// The map's pieces out, each downloading client in turn: at most its rate's worth (and all together the total
    /// rate's), and none while its map channel already has <see cref="MapTransferLimits.MaxQueuedPackets"/> waiting (a
    /// slow or lossy link). Players already in the game share the line with this, so it is held well below it.
    /// </summary>
    private void PumpMaps()
    {
        double now = Now, dt = Math.Min(0.25, _lastPump == 0 ? 0 : now - _lastPump);
        _lastPump = now;
        if (_waiting.Count == 0) return;
        _mapCredit = Math.Min(_mapCredit + Options.MapTotalBytesPerSecond * dt, Options.MapTotalBytesPerSecond * 0.25);
        foreach (var w in _waiting.Values.ToList())
        {
            if (!w.Requested && now - w.Since > MapTransferLimits.AnswerSeconds) { Log?.Invoke($"{w.Request.Name} did not answer the map offer"); Refuse(w, "no answer to the map offer"); continue; }
            if (w.Ground) { PumpGround(w, dt); continue; }
            if (w.Queue.Count == 0) continue;
            w.Credit = Math.Min(w.Credit + Options.MapBytesPerSecond * dt, Options.MapBytesPerSecond * 0.25);
            while (w.Queue.Count > 0 && w.Credit > 0 && _mapCredit > 0 && w.Peer.GetPacketsCountInReliableQueue(MapTransferLimits.Channel, true) < MapTransferLimits.MaxQueuedPackets)
            {
                var (f, o) = w.Queue[0];
                var file = Host.MapData[f];
                int n = (int)Math.Min(MapTransferLimits.ChunkSize, file.Length - o);
                _msg.Clear();
                MapChunk.Write(_msg, f, o, file.AsSpan((int)o, n));
                w.Peer.Send(_msg.Span, MapTransferLimits.Channel, DeliveryMethod.ReliableOrdered);
                if (o + n < file.Length) w.Queue[0] = (f, (uint)(o + n));
                else w.Queue.RemoveAt(0);
                w.Credit -= n;
                _mapCredit -= n;
                w.Sent += n;
                MapBytes += n;
            }
        }
    }

    /// <summary>The ground grid's pieces to one client, within the same rates and queue limit as a map's.</summary>
    private void PumpGround(Waiting w, double dt)
    {
        if (w.GroundFrom < 0) return;
        var t = Host.Ground!.Packed();
        if (t.IsFaulted || t.IsCanceled)
        {
            // nothing would ever be sent: the joiner would wait on its loading screen for good
            Log?.Invoke($"{w.Request.Name}: the ground could not be packed ({t.Exception?.GetBaseException().Message})");
            Refuse(w, "the host could not send its ground");
            return;
        }
        if (!t.IsCompletedSuccessfully) return;
        var packed = t.Result;
        // (a client asks from 0; one from past the end would be sent nothing and wait for good)
        if (w.GroundFrom > packed.Length || w.GroundFrom == packed.Length && w.Sent == 0) { Refuse(w, "malformed ground request"); return; }
        w.Credit = Math.Min(w.Credit + Options.MapBytesPerSecond * dt, Options.MapBytesPerSecond * 0.25);
        while (w.GroundFrom < packed.Length && w.Credit > 0 && _mapCredit > 0 && w.Peer.GetPacketsCountInReliableQueue(MapTransferLimits.Channel, true) < MapTransferLimits.MaxQueuedPackets)
        {
            int o = (int)w.GroundFrom, n = Math.Min(MapTransferLimits.ChunkSize, packed.Length - o);
            _msg.Clear();
            GroundChunk.Write(_msg, (uint)o, (uint)packed.Length, packed.AsSpan(o, n));
            w.Peer.Send(_msg.Span, MapTransferLimits.Channel, DeliveryMethod.ReliableOrdered);
            w.GroundFrom += n;
            w.Credit -= n;
            _mapCredit -= n;
            w.Sent += n;
            MapBytes += n;
        }
    }

    private void Receive(NetPeer peer, Seat s, ReadOnlySpan<byte> data)
    {
        var r = new NetReader(data);
        var type = (MsgType)r.U8();
        switch (type)
        {
            case MsgType.Input:
            {
                var m = InputMessage.Read(ref r);
                if (s.CarriedAcceptAt is { } start && OldRoundInput(s, m, start)) break;
                s.Inputs.Add(m);
                s.InputCame(Now);
                Host.AckSnapshot(s, m.SnapshotAck);
                break;
            }
            case MsgType.Chat:
            {
                string text = r.Str();
                if (!ChatCommand(s, text)) Host.Chat(s, text);
                break;
            }
            case MsgType.Voice:
                RelayVoice(s, VoicePacket.ReadUp(ref r, (byte)s.Slot));
                break;
            case MsgType.VoiceIgnore:
                SetIgnored(s, VoiceIgnore.Read(ref r));
                break;
            case MsgType.MovieDone:
                Host.MovieDone(s, r.Str());
                break;
            case MsgType.Reconfigure:
            {
                var q = Reconfigure.Read(ref r);
                double now = Now;
                string? file = null;
                string? why;
                try { why = now - s.ReconfiguredAt < 0.5 ? "too many changes - wait a moment" : Host.Reconfigure(s, q.Car, q.Config.Length > 0 ? q.Config : null, out file, q.Paint); }
                catch (Exception ex)
                {
                    // as a join's check (OnRequest): a car that trips the check is refused, not the server's end
                    Log?.Invoke($"checking {s.Name}'s new car {q.Car} failed: {ex}");
                    why = "the server could not check that car";
                }
                s.ReconfiguredAt = now;
                if (why is null && _joined.TryGetValue(peer.Id, out var jr)) _joined[peer.Id] = jr with { Car = q.Car, Config = q.Config };
                else if (why is not null) Log?.Invoke($"{s.Name}'s new car {q.Car} refused: {why}");
                // NetHud.Reconfigured's line, for the observation's console (the client names a taken car from its shell list)
                if (Options.Observe)
                    _feed.Private(s.Slot, why is null ? $"You will come back in the {file ?? ""}." : $"New car refused: {why}", I76.Net.Hud.FeedKind.Own, why is null ? q.Car : null);
                _msg.Clear();
                new ReconfigureAnswer(why is null, why ?? file ?? "").Write(_msg);
                peer.Send(_msg.Span, DeliveryMethod.ReliableOrdered);
                break;
            }
            case MsgType.CarQuery:
                if (Host.AnswerCarQuery(s, CarQuery.Read(ref r).Serials) is { } cars)
                {
                    _msg.Clear();
                    new CarList([.. cars]).Write(_msg);
                    peer.Send(_msg.Span, DeliveryMethod.ReliableOrdered);
                }
                break;
            case MsgType.Leave:
                _byPeer.Remove(peer.Id);
                Host.Leave(s, "left");
                break;
            default:
                ReceiveMigration(peer, s, type, ref r);
                break;
        }
    }

    /// <summary>One tick: the network's news, the simulation, then the events and snapshots out.</summary>
    public void Step()
    {
        lock (_lock)
        {
            _net.PollEvents();
            Anet?.Update();
            // a server that carries on holds its round while nobody is there (and nobody is on the way in): the clock and
            // the AI stand still, so an idle server does not play rounds out to nobody and the first joiner gets a whole one
            // a game taken over waits a moment for its players to come back (host migration)
            // (a co-op mission holds by itself until its players come, and must step to end once everyone has left)
            // (nor while every player there is still loading: the bots would be off before the first picture)
            bool idle = Options.Rounds && Options.Coop is null && !Host.Over && (Host.Seats.Count == 0 && _waiting.Count == 0 || Host.OnlyLoading);
            if (!idle && !HoldForRejoins()) Host.Step();
            ExpireInvites();
            LobbyTick();
            UpdateRaceCountdown();
            Send();
            UpdateMapBrowsers();
            MigrationTick();
            // a timed rotation (--map-minutes) moves on when its time is up; till then a round that ends is played again
            bool due = MapClockTick();
            WarmNextRound();
            // a round on another arena waits for its ground (the clients are told nothing yet, and wait half a minute past the pause)
            if (_agreed is { } voted) { if (GroundReady) PlayAgreed(voted.Target, voted.Passed); }
            else if (due) { if (GroundReady) StartNextRound(); }
            else if (Host.Over && CarriesOn && OverAt is { } over && (_skipPause || Now - over >= Options.RoundPause) && (GroundReady || Now - over >= Options.RoundPause + 20)) StartNextRound(again: MapTimed);
            PumpMaps();
            _net.TriggerUpdate();
        }
    }

    private int _sinceScores;

    /// <summary>
    /// The standings pause is over: the next round is built (the same arena, or the next of the rotation) and the players
    /// still connected are seated in it as they joined (name, car and configuration, team), each told first
    /// (<see cref="MsgType.NextRound"/>), then offered a custom map or sent the accept, on the connection they have.
    /// Scores start again with the new game. A round that cannot be built (a rotation entry the install lacks) falls back to
    /// the arena just played; if that fails too the server stops carrying on and ends as with --once.
    /// A vote's map (<paramref name="to"/>: an arena, or a co-op game's mission) is the next round at once, wherever the rotation
    /// is; it is not built, the game goes on as it was. <paramref name="again"/>: the same arena again (a timed rotation's round).
    /// </summary>
    internal void StartNextRound(string? to = null, bool again = false)
    {
        var o = NextOptions(to, again);
        // a vote's map cuts the round short: the drivers' first inputs on it are checked as a control channel's change
        StartRound(o, fallback: to is null, midRound: to is not null && !Host.Over, again: again, announce: to is null);
    }

    private ServerOptions NextOptions(string? to, bool again)
    {
        var old = Host.Options;
        int seed = unchecked(old.Seed + 1);
        return to is null ? again ? old with { Seed = seed } : old.Coop is null ? RoundPlan.Next(old) : NextCoop()!
            : old.Coop is not null ? old with { Coop = to, Arena = to, Seed = seed }
            // the voted arena as the rotation's next (its kind, its goal), the rotation itself kept
            : RoundPlan.Next(old with { Rotation = [to] }) with { Rotation = old.Rotation };
    }

    private string? _warmArena;
    private Task? _warm;
    private bool GroundReady => _warm is null or { IsCompleted: true };

    /// <summary>
    /// Another arena's ground grid takes seconds to work out (T02's over ten, on a small server far longer), and the round is built on
    /// the tick's thread with the game standing still: it is made ahead on the pool, once the next arena is known (the standings, the
    /// last minute of a timed rotation; <paramref name="to"/>: a map just proposed), and kept for the round (GroundStore).
    /// </summary>
    private void WarmNextRound(string? to = null)
    {
        if (!Options.SmoothTerrain) return;
        if (to is null && _agreed is not null) return;   // a voted map comes first
        if (to is null && !(CarriesOn && (MapTimed ? MapLeft < TimeSpan.FromMinutes(1) : Host.Over))) return;
        var next = NextOptions(to, again: false);
        string arena = next.Coop ?? next.Arena;
        if (arena.Equals(_warmArena, StringComparison.OrdinalIgnoreCase) || RoundPlan.Normalize(arena).Equals(RoundPlan.Normalize(Host.Arena), StringComparison.OrdinalIgnoreCase)) return;
        _warmArena = arena;
        var before = _warm;
        _warm = Task.Run(async () =>
        {
            if (before is not null) await before;   // one at a time
            try { MeleeHost.WarmGround(next); }
            catch (Exception ex) { Log?.Invoke($"the ground of {arena} could not be made ahead ({ex.Message})"); }   // the round's own build says why
        });
    }

    /// <summary>
    /// The next round on <paramref name="o"/> (<see cref="StartNextRound"/>; a control channel's map change, <see cref="ResetPlaylist"/>):
    /// false when it could not be built. <paramref name="fallback"/>: then the arena just played, and failing that no more rounds.
    /// <paramref name="midRound"/>: the round is cut short, so the drivers' first inputs on the new map are checked (<see cref="OldRoundInput"/>).
    /// <paramref name="again"/>: the same arena again (a timed rotation's round, its clock kept). <paramref name="announce"/>: a new
    /// map is told in chat with server commands on.
    /// </summary>
    private bool StartRound(ServerOptions o, bool fallback, bool midRound = false, bool again = false, bool announce = false)
    {
        var old = Host;
        MeleeHost? next = null;
        // the Christmas extras by the host's word as it is now; a successor (host migration) has nobody to ask and keeps the game's
        if (o.AskChristmas is { } ask) o = o with { ChristmasUnlocked = ask() };
        // the options carry the ground grid the last round played on (a successor's must play on the very grid, host migration); another
        // arena's round must not stand on it: the held m01 grid was handed to an m05 round, every machine driving m05 on m01's heights
        if (!string.Equals(o.Coop ?? o.Arena, old.Options.Coop ?? old.Options.Arena, StringComparison.OrdinalIgnoreCase)) o = o with { GroundHash = null };
        // its ground being made ahead right now: waited for rather than made twice
        if ((o.Coop ?? o.Arena).Equals(_warmArena, StringComparison.OrdinalIgnoreCase)) _warm?.Wait();
        _warmArena = null;
        _agreed = null;
        foreach (var attempt in fallback ? new[] { o, old.Options with { Seed = o.Seed } } : [o])
        {
            try { next = new MeleeHost(attempt); break; }
            catch (Exception ex)
            {
                Log?.Invoke($"round {Round + 2}: {attempt.Coop ?? attempt.Arena} could not be built ({ex.Message})");
            }
        }
        if (next is null)
        {
            if (fallback) { _roundsFailed = true; Log?.Invoke("no further round: the server ends"); }
            return false;
        }
        foreach (var s in _byPeer.Values) if (s.Browser is not null) CloseBrowser(s);
        ReleaseRaceChat();
        // a round changed before its end (a vote, a timed rotation): a join still fetching the old map is turned away, as
        // at a round's end, before its requests are served from the new map's files
        // (a player of this game still fetching the last change's ground or map is carried on with the seated, not turned away)
        var between = _waiting.Values.Where(w => _joined.ContainsKey(w.Peer.Id)).ToList();
        foreach (var w in between) _waiting.Remove(w.Peer.Id);
        foreach (var w in _waiting.Values.ToList()) Refuse(w, "the map changed: join again");
        var carried = _byPeer.Values.OrderBy(s => s.Slot).ToList();
        old.Log -= _hostLog;
        Host = next;
        next.Log += _hostLog;
        Round++;
        // a new round has the options' time limit again
        ExtensionAt = null;
        ExtensionMinutes = 0;
        if (Options.Observe) _feed = new();
        if (midRound) _carriedMidRound.UnionWith(carried.Select(s => ((NetPeer)s.Connection!).Id));
        OverAt = null;
        _skipPause = false;
        _sinceScores = 0;
        _byPeer.Clear();
        _previousMatchLeft = TimeSpan.MaxValue;
        bool changed = !RoundPlan.Normalize(next.Arena).Equals(RoundPlan.Normalize(old.Arena), StringComparison.OrdinalIgnoreCase);
        if (changed || !again) MapChanged();
        Log?.Invoke($"round {Round + 1}: {next.Arena}, {carried.Count + between.Count} players carry on");
        // a co-op campaign's next mission (or a vote's) waits for its carried players to load, then plays its briefing
        if (next.Mode is CoopMode coop && carried.Count + between.Count > 0)
        {
            var crew = carried.Select(s => ((NetPeer)s.Connection!).Id).Concat(between.Select(w => w.Peer.Id)).ToHashSet();
            coop.CarriedOver(() => [.. _waiting.Values.Where(w => crew.Contains(w.Peer.Id)).Select(w => w.Request.Name)]);
        }
        // a co-op game nobody is left in gathers its players in the lobby again
        if (next.Mode is CoopMode && carried.Count + between.Count == 0 && Options.Lobby) _lobbyOpen = true;
        // every seat is dealt before any accept is written (each accept names every seat's car), as the co-op lobby's start
        var seated = new List<(NetPeer Peer, Seat Seat)>();
        bool sameGround = next.Ground is { } ng && old.Ground is { } og && ng.Hash.AsSpan().SequenceEqual(og.Hash);
        var crossing = carried.Select(s =>
        {
            var peer = (NetPeer)s.Connection!;
            var j = _joined.GetValueOrDefault(peer.Id) ?? new JoinRequest(Protocol.Version, s.Name, s.Actor.CarFile, (byte)s.Actor.Team, []);
            // a sleigh or a Christmas weapon carried into a round that no longer has them: the default car
            if (old.Options.ChristmasOut && !next.Options.ChristmasOut && next.CheckJoin(j.Car, j.Config) is { } why)
            {
                Log?.Invoke($"{s.Name}: {why}: the default car");
                j = j with { Car = "", Config = [] };
                _joined[peer.Id] = j;
            }
            // the team it had (CTF may have dealt it one), not the one it first asked for
            return (Peer: peer, Join: j with { Team = (byte)s.Actor.Team, Paint = s.Actor.Car.Paint?.ToBytes() }, Seated: true);
        }).Concat(between.Select(w => (Peer: w.Peer, Join: w.Request, Seated: false))).ToList();
        foreach (var (peer, j, wasSeated) in crossing)
        {
            _msg.Clear();
            _msg.U8((byte)MsgType.NextRound);
            _msg.Str(next.Arena);
            peer.Send(_msg.Span, DeliveryMethod.ReliableOrdered);
            // a custom map's files, or the ground grid unless it is the round before's (a client that has it is seated after one round trip)
            if (!Offer(peer, j, sameGround && wasSeated))
            {
                var seat = SeatIn(peer, j);
                seat.CarriedAcceptAt = Now;
                seated.Add((peer, seat));
            }
        }
        foreach (var (peer, seat) in seated) SendAccept(peer, seat);
        if (_lobbyOpen)
        {
            // a co-op lobby's mission changed: its players choose and get ready again
            foreach (var m in _lobby) m.Ready = false;
            SendLobby();
        }
        else if (ServerCommands && changed && announce) Announce($"Now playing {next.MapLabel(next.Arena)}.");
        RoundStarted?.Invoke(next);
        return true;
    }

    /// <summary>
    /// An input on a connection carried out of a round cut short that cannot be the new round's: the client restarts its input
    /// clock at the new accept, but an input sent before it got there names a tick of the old round. One ahead of what the time
    /// since the accept allows (with the queue's slack), or acking a snapshot not sent yet, is dropped rather than queued (taken, it
    /// would also start a carried co-op mission's load wait as if the game had loaded).
    /// </summary>
    private bool OldRoundInput(Seat s, InputMessage m, double acceptedAt)
    {
        var rate = Host.Options.Rate;
        double limit = Math.Max(s.Inputs.LastReceived, (Now - acceptedAt) * 1.04 / rate.TickSeconds) + Protocol.MaxQueuedInputs(rate);
        if (m.Tick <= limit && m.SnapshotAck <= Host.Tick) return false;
        if (!s.LoggedOldRoundInput)
        {
            s.LoggedOldRoundInput = true;
            Log?.Invoke($"round {Round + 1}: ignored an input of the round before for {s.Name} (input {m.Tick}, snapshot {m.SnapshotAck}, tick {Host.Tick})");
        }
        return true;
    }

    private void Send()
    {
        var events = Host.TakeEvents();
        // the observation's console is a seated player's: nobody is seated while a co-op lobby is open
        if (Options.Observe && !_lobbyOpen && events.Count > 0) _feed.Observe(Host, events);
        float ts = Host.Session.TickSeconds;
        double ema = Math.Min(1, ts / 2.0);
        var carAt = events.Count > 0 ? Host.CarPositions() : null;
        foreach (var (_, s) in _byPeer)
        {
            // each client its own batch: the events within its range, its names by number once sent
            int sent = 0;
            var mine = events.Count > 0 ? Host.EventsFor(s, events, carAt!) : null;
            if (s.Browser is not null) mine?.RemoveAll(e => QuietDuringBrowse(s, e));
            if (mine is { Count: > 0 })
            {
                _msg.Clear();
                _msg.Names = s.Names;
                new EventBatch(Host.Tick, mine).Write(_msg, _sized);
                _msg.Names = null;
                ((NetPeer)s.Connection!).Send(_msg.Span, DeliveryMethod.ReliableOrdered);
                EventBytes += sent = _msg.Length;
            }
            s.EventRate += (sent / ts - s.EventRate) * ema;
        }
        if (events.OfType<GameOverEvent>().Any())
        {
            OverAt = Now;
            foreach (var w in _waiting.Values.ToList()) if (!KeepsForNext(w)) Refuse(w, "the melee is over");
            foreach (var i in _invites) Turn(i.Peer, "the melee is over");
            _invites.Clear();
        }
        long t0 = Stopwatch.GetTimestamp();
        SendSnapshots();
        SnapshotSeconds += Stopwatch.GetElapsedTime(t0).TotalSeconds;
        if (++_sinceScores >= (int)MathF.Round(1f / Host.Session.TickSeconds))
        {
            _sinceScores = 0;
            var board = Host.Scoreboard();
            foreach (var (_, s) in _byPeer)
            {
                _msg.Clear();
                board.Write(_msg, s.Board);
                ((NetPeer)s.Connection!).Send(_msg.Span, DeliveryMethod.ReliableOrdered);
                ScoreBytes += _msg.Length;
            }
        }
    }

    /// <summary>
    /// Each client's snapshot: against the snapshot it last acknowledged (<see cref="SnapshotEncoder"/>), with the cars
    /// far from it only every few ticks (<see cref="Interest"/>). The cars' and rounds' channels are taken once a tick.
    /// </summary>
    private void SendSnapshots()
    {
        var t = Host.CaptureTick();
        float ts = Host.Session.TickSeconds;
        var seats = _byPeer.Values.ToArray();
        if (_writers.Length < seats.Length) _writers = [.. _writers, .. Enumerable.Range(0, seats.Length - _writers.Length).Select(_ => new NetWriter(2048))];
        var budgets = new (int Max, int Budget)[seats.Length];
        for (int i = 0; i < seats.Length; i++)
        {
            var s = seats[i];
            // the budget: one datagram (the path's MTU), and with an upload limit this client's share of it less what its
            // events take (docs/multiplayer.md, "The snapshot budget")
            int max = ((NetPeer)s.Connection!).GetMaxSinglePacketSize(DeliveryMethod.Unreliable), budget = max;
            if (Options.UploadBytesPerSecond > 0)
            {
                double share = Options.UploadBytesPerSecond / (double)Math.Max(1, seats.Length) - s.EventRate - Protocol.ClientOverheadBytesPerSecond;
                budget = Math.Min(max, (int)(Math.Max(share, Protocol.MinSnapshotBytesPerSecond) * ts));
            }
            budgets[i] = (max, budget);
        }
        // each client's snapshot is its own work (its baseline, priorities and plans; the tick's capture is shared and
        // read only): written on as many threads as there are, then sent in order from this one
        var parts = new (int Head, int Cars, bool Full)[seats.Length];
        if (seats.Length >= 8) Parallel.For(0, seats.Length, i => { _writers[i].Clear(); parts[i] = Host.WriteSnapshot(_writers[i], seats[i], t, budgets[i].Budget); });
        else for (int i = 0; i < seats.Length; i++) { _writers[i].Clear(); parts[i] = Host.WriteSnapshot(_writers[i], seats[i], t, budgets[i].Budget); }
        for (int i = 0; i < seats.Length; i++)
        {
            var (head, cars, full) = parts[i];
            var msg = _writers[i];
            var peer = (NetPeer)seats[i].Connection!;
            int max = budgets[i].Max;
            HeadBytes += head;
            CarBytes += cars;
            RoundBytes += msg.Length - head - cars;
            // an unreliable datagram is at most the path's MTU: a bigger snapshot (its essential entries alone too many) goes in pieces
            if (msg.Length <= max) peer.Send(msg.Span, DeliveryMethod.Unreliable);
            else
            {
                foreach (var piece in SnapshotParts.Split(t.Tick, msg.ToArray(), max)) { peer.Send(piece, DeliveryMethod.Unreliable); SnapshotPieces++; }
                SplitSnapshots++;
            }
            SnapshotBytes += msg.Length;
            LastSnapshotSize = msg.Length;
            MaxSnapshotSize = Math.Max(MaxSnapshotSize, msg.Length);
            Snapshots++;
            if (full) FullSnapshots++;
        }
    }

    private NetWriter[] _writers = [];

    /// <summary>Runs the tick loop on its own thread until <see cref="Stop"/>.</summary>
    public void Start()
    {
        // the bots seated while the game was built (nobody was listening to the log yet)
        lock (_lock)
            foreach (var b in Host.Bots)
                Log?.Invoke($"bot: {b.Name} in slot {b.Slot}, {b.Player.CarFile}, team {b.Player.Team}, car {b.CarSerial}");
        _thread = new Thread(Run) { Name = "I76 melee server", IsBackground = true };
        _thread.Start();
    }

    private void Run()
    {
        var clock = Stopwatch.StartNew();
        double next = 0;
        while (!_stop)
        {
            double now = NetClock.Seconds(clock);
            if (now < next)
            {
                // between ticks: keep the network moving (acks, pings) without simulating
                try { lock (_lock) { _net.PollEvents(); Anet?.Update(); } }
                catch (Exception ex)
                {
                    // as a failed tick: on this thread an escaping exception ends the whole process
                    StopOn(ex, "network poll", "the server thread's network poll");
                    break;
                }
                Thread.Sleep(Math.Clamp((int)((next - now) / NetClock.Scale * 1000) - 1, 0, 5));
                continue;
            }
            // fell far behind (a debugger, a stall): start counting again rather than racing to catch up
            if (now - next > 0.5) next = now;
            var t0 = clock.Elapsed.TotalMilliseconds;
            try { Step(); }
            catch (Exception ex)
            {
                // a bug in the game: logged, and the server stops rather than run on in a broken state
                StopOn(ex, $"tick {Host.Tick}", $"the server's tick {Host.Tick}");
                break;
            }
            TickMs = clock.Elapsed.TotalMilliseconds - t0;
            Ticked?.Invoke(TickMs);
            Summarize(NetClock.Seconds(clock));
            next += Host.Session.TickSeconds;
        }
    }

    /// <summary>The server thread's last act on an error of its own: logged, reported, the players told.</summary>
    private void StopOn(Exception ex, string what, string where)
    {
        // read before the fault is seen: the listen host's game closes a faulted server (Stop) in the very next frame, and the log's
        // line, the crash report and the players' word must not be lost to that
        bool closing = _stop;
        Fault = ex;
        if (closing) return;
        Log?.Invoke($"{what} failed: {ex}");
        I76.Formats.Diagnostics.CrashLog.Report($"{where} failed; the server stopped", ex);
        TellStopped();
    }

    /// <summary>What the players hear when the server stops on an error and nobody takes the game over.</summary>
    public const string StoppedReason = "the server stopped on an error (its log says more)";

    /// <summary>
    /// The server stopped on an error: everyone is told at once, rather than waiting out the connection's timeout: handed to the
    /// successor when there is one, as when a host quits, else why the game ended.
    /// </summary>
    private void TellStopped()
    {
        try
        {
            var d = new NetDataWriter();
            d.Put(_mig is { Successor: not null } && !_lobbyOpen && !(Host.Over && !CarriesOn) ? I76.Net.HostMigration.HostLeavingReason : StoppedReason);
            lock (_lock)
            {
                // (the players first: the listing's own code may be what failed)
                _net.DisconnectAll(d.Data, 0, d.Length);
                _net.TriggerUpdate();
                Anet?.Dispose();
                Anet = null;
            }
        }
        catch (Exception) { }   // (on the way out already)
    }

    /// <summary>Seconds between the load lines in the log (players, the tick's time, the upload, the snapshots).</summary>
    public double SummarySeconds { get; set; } = 30;
    private double _sumAt = -1, _tickSum, _tickMax;
    private long _sumTicks, _sumBytes, _sumSnaps, _sumSnapBytes, _sumSplit;

    /// <summary>A line in the log every <see cref="SummarySeconds"/> while players are seated: what the server is costing.</summary>
    private void Summarize(double now)
    {
        _tickSum += TickMs;
        _tickMax = Math.Max(_tickMax, TickMs);
        _sumTicks++;
        if (_sumAt < 0) { (_sumAt, _sumBytes, _sumSnaps, _sumSnapBytes, _sumSplit) = (now, BytesSent, Snapshots, SnapshotBytes, SplitSnapshots); return; }
        if (now - _sumAt < SummarySeconds) return;
        double dt = now - _sumAt;
        long snaps = Snapshots - _sumSnaps;
        int players = Players;
        if (players > 0)
            Log?.Invoke(System.FormattableString.Invariant(
                $"load: {players} players, tick {_tickSum / _sumTicks:0.00} ms (max {_tickMax:0.0}) of {Host.Session.TickSeconds * 1000:0}, upload {(BytesSent - _sumBytes) * 8 / dt / 1e6:0.00} Mbit/s, snapshot {(SnapshotBytes - _sumSnapBytes) / (double)Math.Max(1, snaps):0} B, {SplitSnapshots - _sumSplit} in pieces"));
        (_sumAt, _sumBytes, _sumSnaps, _sumSnapBytes, _sumSplit, _tickSum, _tickMax, _sumTicks) = (now, BytesSent, Snapshots, SnapshotBytes, SplitSnapshots, 0, 0, 0);
    }

    public void Stop()
    {
        _stop = true;
        _thread?.Join(10000);   // a tick stalled by a loaded machine must not outlive the server it belongs to
        _thread = null;
    }

    /// <summary>Tells the clients and closes.</summary>
    public void Dispose()
    {
        Stop();
        _spectators?.Dispose();
        var w = new NetDataWriter();
        // a game that is over for good (a co-op mission's end; not a melee's pause before its next round) is not handed on
        w.Put(_lobbyOpen ? LobbyClosedText : _mig is not null && !(Host.Over && !CarriesOn) ? I76.Net.HostMigration.HostLeavingReason : "the server closed");
        lock (_lock)
        {
            Anet?.Dispose();
            Anet = null;
            _net.DisconnectAll(w.Data, 0, w.Length);
        }
        _net.Stop();
    }

    public void Chat(string text)
    {
        lock (_lock)
        {
            // in the lobby the server's word goes to the players there
            if (_lobbyOpen) { LobbySay("Server", text); return; }
            Host.Chat(null, text);
        }
    }

    /// <summary>
    /// Lists the game on these anet servers ("host[:port]", port 21157 by default) under I26's species, kept up to
    /// date once a second, and answers the hole punch for joiners they introduce. <paramref name="privateOverride"/>
    /// is our own address when an emulated NAT stands in front (tests).
    /// </summary>
    public void ListOn(IEnumerable<(string Host, int Port)> servers, AnetAddress? privateOverride = null)
    {
        bool nitro = new I76.Formats.Vfs.GameInstall(Options.Install).IsNitro;
        lock (_lock)
        {
            _anetServers = [.. servers];
            Anet?.Dispose();
            Anet = new AnetHost(new LiteNetAnetTransport(_net, _layer), _anetServers, () => Describe(nitro),
                (ep, d) => _net.SendUnconnectedMessage(d, ep), privateOverride: privateOverride)
            {
                MayAnswer = (ep, n) => PunchLimit.Allow(ep.Address, n) || Refused(),
            };
            Anet.Log += m => Log?.Invoke($"anet: {m}");
        }
    }

    /// <summary>The listing's line for the host's screens (null when not listed anywhere).</summary>
    public string? AnetStatus { get { lock (_lock) return Anet?.Status; } }

    private AnetGame Describe(bool nitro)
    {
        var i = Info();
        // the hidden rule too: a host behind a NAT does not answer the roster's direct query, so the listing is all a joiner knows
        var tag = new I26SessionTag(Protocol.Version, nitro, i.TeamPlay, i.InviteOnly, i.Over, i.Kind, i.Teams, i.Goal, i.Arena, i.CustomMap, i.MapShared, i.Locked, i.Hidden, i.Coop, i.Lobby);
        // an invite-only game takes joins: the host is asked about each
        return new AnetGame(i.Name, i.MaxPlayers, i.Players, !i.Over && i.Players < i.MaxPlayers, tag.Write());
    }

    /// <summary>Runs something on the game between ticks (the tests' hooks).</summary>
    public void Invoke(Action<MeleeHost> a) { lock (_lock) a(Host); }
    public T Invoke<T>(Func<MeleeHost, T> f) { lock (_lock) return f(Host); }

    /// <summary>What stopped the tick loop, if something went wrong (set before the players are told: <see cref="TellStopped"/>).</summary>
    public Exception? Fault { get => Volatile.Read(ref _fault); private set => Volatile.Write(ref _fault, value); }
    private Exception? _fault;

    /// <summary>The thread is still ticking.</summary>
    public bool Running => _thread?.IsAlive == true;
}
