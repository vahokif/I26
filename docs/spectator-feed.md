# The spectator feed

A running network game can be watched by another program (a spectator web page, a recorder, a commentator's overlay) through
the game's own UDP port: no player seat, no command, nothing a player sees changes. The program asks the port, gives back
the host's cookie, and is sent the game as a spectator sees it, the roster and the CB everyone hears, in the JSON of
i26-server's control channel (docs/server-control.md), until it stops asking. Both kinds of host serve it: i26-server and a
game hosted from the game's host form (the listen host). It is off by default: the host turns it on.

The game's own traffic is untouched: no message of the game, snapshot or simulation rule changes, the protocol version is
the same (32), a stock client never sends the feed's datagrams and a host without the feed ignores them (they are not a
session query). Nothing is sent until a reader asks.

## Who can read it, and turning it off

**Anyone who can send a UDP datagram to the game's port, and receive the answer, can read the feed.** That is:

- every car's position, motion, damage and loadout, the shots and hits, the scores, the clock and, in co-op, the mission's
  objectives (the observation, `@i26-observe`);
- the in-game console as a seated player sees it, chat included (the observation's `feed`);
- the roster: each player's name, car, team, score, and the **prefix** of the address they play from: an IPv4 address with
  its last number zeroed (`203.0.113.0/24`), an IPv6 address cut to its first 48 bits (`2001:db8:abcd::/48`). The prefix
  says roughly which provider and area a player is on, never the address itself, which the feed never carries;
- every **CB voice** frame that everyone in the game hears (a free-for-all's and co-op's; never a team's), as the Opus
  packets the players sent.

A host whose port can be reached from the internet (a forwarded port, a server) can be read from anywhere; a host behind a
NAT that is listed on an anet server can be read by anyone who can see the listing, through the same hole punch a player
joins with ("Behind a NAT", below). Players are not told in the game, which is why it is off unless the host turns it on.

To turn it on:

| Host | How |
|---|---|
| i26-server | `--spectator-feed` |
| Listen host | shell.cfg `[port] spectator_feed = true` (no menu row), or `--spectator-feed` for one run (`--no-spectator-feed` turns it off for one run) |

Off, the port answers none of it: a subscribe gets no answer, as from a host that has never heard of the feed. A host
migration's successor serves it only when the game it takes over did (it is in the game's options) and its own player's
setting is on too.

## Options

| Option (`ServerOptions`) | i26-server | Default | What |
|---|---|---|---|
| `SpectatorFeed` | `--spectator-feed` | off | The feed on the game's port. |
| `SpectatorReaders` | `--spectator-readers N` | 4 | Readers at once (1–64); a reader past them is not taken and not told. |
| `SpectatorBytesPerSecond` | `--spectator-rate KIB` | 256 KiB/s | The most sent to one reader; a frame that would go over is left out for it. |

The first reader turns the observation on (`NetMeleeServer.StartObserving`, without the control channel's CB copy): what
only the host keeps for the reports (a driver's kills and deaths, hits, shots, distances, the effects and contacts, the
arrivals, the console's copy) is counted from then on, and stays on for the rest of the server's life, through the rounds
after. Until a reader comes nothing of it is kept.

## The wire

The feed's datagrams are LiteNetLib unconnected messages on the game's socket, as the session query (`I76Q`, docs/multiplayer.md
"Finding games") and the hole punch (`I26P`) are. On the wire each is **one byte `0x09`** (LiteNetLib's header of an
unconnected message) followed by the feed's own bytes below; a reader written without LiteNetLib sends that byte in front
and takes it off what it gets. Integers are little endian. `src/I76.Net/SpectatorWire.cs` builds and reads them all.

Every message starts with the magic `"I26F"` (4 ASCII bytes) and a kind byte:

| Kind | Way | Bytes after the magic | Size (without `0x09`) |
|---|---|---|---|
| 0 Subscribe | reader → host | kind, version (1), nonce (u32, the reader's pick), zeros to 32 bytes | 32 (at least) |
| 1 Challenge | host → reader | kind, version (1), the subscribe's nonce (u32), cookie (16 bytes) | 26 |
| 2 Confirm | reader → host | kind, cookie (16), streams (u8: bit 0 observation, bit 1 roster, bit 2 CB; 0 all) | 22 |
| 3 Keepalive | reader → host | kind, cookie (16), flags (u8: bit 0 a whole observation wanted) | 22 |
| 4 Leave | reader → host | kind, cookie (16) | 21 |
| 16 Data | host → reader | kind, stream (u8), flags (u8), seq (u32), piece index (u16), piece count (u16), the piece | 15 + piece |

A message of another length or version is ignored, and so is a subscribe sent as LiteNetLib's broadcast message.

### The handshake

1. The reader sends **Subscribe** with a nonce, again every 0.5 s until answered.
2. The host answers **Challenge**: the nonce, and a cookie bound to the address and port the subscribe came from. The host
   keeps nothing for it. The reader takes a challenge only from the address it asked, and only with its nonce.
3. The reader sends **Confirm** with the cookie, again every 0.5 s until the first data comes. If the cookie is the one the
   host would give that address and port (in this window or the one before), and there is room under the readers' limit,
   the reader is taken: its first frames are a whole observation and the roster.
4. The reader sends **Keepalive** at least every 10 s (the .NET client: every 2 s), with bit 0 set when it wants a whole
   observation again. The host drops a reader it has not heard from for 10 s; **Leave** drops it at once. A keepalive or
   leave counts only from the reader's address with its cookie.

The cookie is the first 16 bytes of HMAC-SHA256, under a random 32-byte secret the host makes when it starts, of: the
window (i64, the host's seconds since it started over 30, rounded down), the address (4 bytes for IPv4, an IPv4-mapped
IPv6 address taken as IPv4; 16 for IPv6) and the port (u16). It is good in its window and the next, 30 to 60 s; a reader
confirms at once, and a reader the host has taken keeps its cookie for its keepalives.

### Why the port cannot be used to flood someone else

A datagram's source address can be forged, so a host must not send much to an address that has not shown it can receive:

- To an address that has not given the cookie back, the only answer is the challenge, 26 bytes to a subscribe of at least
  32: never more bytes, nor more datagrams, than it was sent. A shorter subscribe is not answered at all.
- The cookie only reaches the real owner of the address, so a forger cannot confirm for a victim: the stream starts only for
  an address that received the challenge.
- At most 64 challenges a second go out in all; the readers are capped (4), each at its rate (256 KiB/s), and a reader that
  stops answering is dropped after 10 s.
- LiteNetLib's broadcast messages are never answered.

### Data frames

A frame is one JSON document (UTF-8), compressed with **Brotli** (RFC 7932) when flag bit 1 is set (the host always sets it),
then cut into pieces of at most 1184 bytes, so that no datagram is more than 1200 bytes with its header byte (under any
internet path's MTU, unfragmented by IP). Every piece of a frame carries the frame's stream, flags, seq and the piece count;
the pieces join in index order. A frame is at most 4096 pieces; the host does not send one over 1 MiB compressed.

| Stream | What | How often | JSON |
|---|---|---|---|
| 1 Observation | the game as a spectator sees it | 10 a second; once a second while nobody plays (no seat, no bot) | an `Observation`, as `@i26-observe` (docs/server-control.md), whole or a delta (below), without `resources` |
| 2 Roster | the drivers and the round | once a second, and at once to a new reader | an `ObservedRoster`, as `@i26-control`, with `addressPrefix` in place of `ip` (players and `recentJoins`) |
| 3 CB | the CB frames everyone hears since the last frame | with the observation's rounds, when there are any | an array of `ObservedCbFrame`, as `@i26-cb` |

Flags: bit 0 **whole** (an observation that needs no earlier frame; roster and CB frames are always whole), bit 1 **Brotli**.
JSON names are camelCase; an absent field is unknown, as on the control channel. The C# records are public in
`src/I76.Server` (`Observation.cs`, `ObservationEffects.cs`, `Roster.cs`, `NetMeleeServer.Voice.cs`); deserialize with
`RosterCapture.FeedJson` (System.Text.Json's web defaults).

**Seq** counts a stream's frames from 1, one more for each frame the host makes, whoever it goes to. An observation delta
is against the frame of the seq before it (`ObservationPipe`: the models, effects and contacts it adds, `delta.effectsFrom`
and `delta.contactsFrom`, the scenery when it changed), so a reader applies them in order with none missing. A host that
leaves a frame out for a reader (its rate) leaves a gap the reader sees. A new round, a new arena or a failed sample makes
the next observation whole for everyone.

### Reassembly and loss

What the .NET client does, and any reader should:

- Keep a frame's pieces by (stream, seq) until all have come, in any order; drop a frame not complete in 2 s, a piece of
  another count, or one already had.
- Observation: take a whole frame newer than the last one taken. Take a delta only if its seq is the last taken plus one.
  After a gap, or a delta with nothing under it, drop deltas and ask for a whole one (a keepalive with bit 0, every 0.5 s
  until one comes; the host sends one at most every 0.5 s to a reader). Frames that overtake each other on the way count as
  a loss: rare, and the whole frame that follows costs one round.
- Roster and CB: take each as it comes; a CB gap is voice lost, as on the game's own relay.
- Nothing heard for 10 s: subscribe again from the start.

## Behind a NAT

Players reach a home host through the anet server's introduction and the hole punch (docs/multiplayer.md "The hole punch").
A reader can do the same: the host's side of the punch answers whoever the server introduces, player or not. The reader
logs in to the server that lists the game from its own socket (I26's species, as a joiner), sends INDIRECT_JOIN for the
listed session and probes the host's public and private addresses with `I26P` joiner probes carrying the session's karma
(from the listing); the server tells the host (REQUEST_OPEN), whose probes open its NAT toward the reader; the first address
that answers is where the reader subscribes. `SpectatorFeedClient.ConnectVia` does all of it with the game's own
`AnetJoiner`. Nothing changed on the host for it: its punch already answers any introduced peer, and once the stream flows
it, and the reader's keepalives, keep both NATs' mappings open past the host's 10 s of probes. The limits are a player's:
a symmetric NAT on either side that hands out ports at random is not punched (no relay). A host on a forwarded port, or on
the open internet, answers a direct subscribe.

## Reading it from .NET

`SpectatorFeedClient` (src/I76.Net) is a reader any program can use:

```csharp
using var reader = new SpectatorFeedClient();
var pipe = new ObservationPipe();
reader.Received += frame =>
{
    switch (frame.Stream)
    {
        case SpectatorStream.Observation:
            var sample = pipe.Decode(JsonSerializer.Deserialize<Observation>(frame.Json, RosterCapture.FeedJson)!);
            break;
        case SpectatorStream.Roster: /* ObservedRoster */ break;
        case SpectatorStream.Cb: /* ObservedCbFrame[] */ break;
    }
};
reader.Connect("192.0.2.10", 7676);           // or reader.ConnectVia(server, 21157, listing.Session)
while (running) { reader.Poll(); Thread.Sleep(10); }
reader.Leave();
```

It hands out the observation frames in order with none missing, so `ObservationPipe.Decode` gives whole samples. `Streams`
picks the streams; `State`, `Failure` and the counters say how it goes.

## Measured

i26-server on m01 with two bots and two to five headless players (`--bots`), one reader over the loopback, 40 to 55 s each:

| | Per frame | Per second to one reader |
|---|---|---|
| Observation, 6–7 cars | 17–35 KB of JSON; 3.3–5.8 KB with Brotli (quality 5); Deflate 6–7 % larger | 10 frames |
| Roster | 11–14 KB of JSON; 1.8–1.9 KB with Brotli | 1 frame |
| All of it | | 46–50 KiB/s (3 to 4 datagrams a frame on average) |

A delta is about as large as a whole observation (each car is sent whole every time; the models, effects and contacts are
what a delta leaves out). The server's mean tick stayed within its noise with a reader (1.6–1.7 ms against 2.2 ms without,
of 50). The first sample of a game, which turns the observation on and reads the car files, holds the game's lock for one
tick: 27 ms in one run, about 1 s in another on a loaded machine (the control channel's first sample costs the same).

## Tests

`tests/I76.Net.Tests/SpectatorFeedTests.cs`: the address prefixes (IPv4, IPv4-mapped, IPv6); the challenge never larger
than the subscribe, the cookie bound to address, port and window; a frame's pieces under a datagram and back in any order;
the reader against a bare socket for a host (shuffled pieces, a lost delta, the whole one asked for); the handshake as raw
bytes on a running server (nothing streamed without the cookie, a cookie from another address taken by nobody, a short
subscribe unanswered, then the stream and the observation turned on); a reader silent too long dropped; the readers' limit;
a whole observation then deltas that `ObservationPipe` decodes; a lost observation followed by a whole one asked for; the
roster with `addressPrefix` and no `ip` (and the control channel's roster unchanged); the CB frames everyone hears; the feed
off (no answer, the session query still answered); a listen host's server, built as the game builds it, serving the feed
and, with its setting off, not. `tests/I76.Net.Tests/Anet/SpectatorFeedPunchTests.cs`: a host behind an emulated NAT,
listed on the fake anet server, read by a reader behind another through the punch (and not directly), for longer than the
host's probes last.
