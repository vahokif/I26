using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace I76.Net;

/// <summary>The spectator feed's streams (docs/spectator-feed.md): what a data frame carries.</summary>
public enum SpectatorStream : byte
{
    /// <summary>The game as a spectator sees it: an <c>Observation</c> (the control channel's <c>@i26-observe</c>), whole or a delta.</summary>
    Observation = 1,
    /// <summary>The roster (the control channel's <c>@i26-control</c>, each driver's address cut to its <c>addressPrefix</c>), once a second.</summary>
    Roster = 2,
    /// <summary>The CB frames everyone hears since the last one (the control channel's <c>@i26-cb</c>).</summary>
    Cb = 3,
}

/// <summary>
/// The spectator feed's datagrams (docs/spectator-feed.md): LiteNetLib unconnected messages on the game's own UDP port, as
/// the session query and the hole punch are, starting <c>"I26F"</c> and a kind. A reader asks (<see cref="Kind.Subscribe"/>,
/// padded to <see cref="SubscribeSize"/>), the host answers with a cookie bound to the reader's address (<see cref="Kind.Challenge"/>,
/// smaller than the question), the reader gives it back (<see cref="Kind.Confirm"/>) and only then does the host stream to that
/// address; <see cref="Kind.Keepalive"/> keeps it going (and asks for a whole observation again), <see cref="Kind.Leave"/> ends it.
/// A frame bigger than a datagram goes in <see cref="FragmentBytes"/> pieces. Little endian throughout. Stock clients never send
/// these and a host that does not know them ignores them (not a session query); the game's protocol version is unchanged.
/// </summary>
public static class SpectatorWire
{
    public enum Kind : byte { Subscribe = 0, Challenge = 1, Confirm = 2, Keepalive = 3, Leave = 4, Data = 16 }

    /// <summary>The feed's own version, in the subscribe and the challenge: a host answers only its own.</summary>
    public const byte Version = 1;
    public static ReadOnlySpan<byte> Magic => "I26F"u8;
    public const int CookieBytes = 16;
    /// <summary>A subscribe is padded with zeros to this size: never smaller than the challenge it is answered with.</summary>
    public const int SubscribeSize = 32;
    public const int ChallengeSize = 4 + 1 + 1 + 4 + CookieBytes;
    public const int ConfirmSize = 4 + 1 + CookieBytes + 1;
    public const int KeepaliveSize = 4 + 1 + CookieBytes + 1;
    public const int LeaveSize = 4 + 1 + CookieBytes;
    public const int DataHeader = 4 + 1 + 1 + 1 + 4 + 2 + 2;
    /// <summary>The largest datagram the feed sends, LiteNetLib's one-byte header included: under any internet path's MTU.</summary>
    public const int MaxDatagram = 1200;
    /// <summary>A data datagram's share of a frame.</summary>
    public const int FragmentBytes = MaxDatagram - 1 - DataHeader;
    /// <summary>The most pieces a frame has (a reader drops a frame said to have more).</summary>
    public const int MaxFragments = 4096;

    /// <summary>The data frame's flags: an observation that needs no earlier frame, and the payload Brotli-compressed.</summary>
    [Flags] public enum DataFlags : byte { None = 0, Whole = 1, Brotli = 2 }
    /// <summary>The keepalive's flags: the reader lost an observation and wants a whole one.</summary>
    [Flags] public enum KeepaliveFlags : byte { None = 0, Baseline = 1 }
    /// <summary>A confirm's streams: bit (stream − 1) set for each wanted; 0 is all of them.</summary>
    public const byte AllStreams = 0b111;

    public static byte[] Subscribe(uint nonce)
    {
        var b = new byte[SubscribeSize];
        Head(b, Kind.Subscribe);
        b[5] = Version;
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(6), nonce);
        return b;
    }

    public static byte[] Challenge(uint nonce, ReadOnlySpan<byte> cookie)
    {
        var b = new byte[ChallengeSize];
        Head(b, Kind.Challenge);
        b[5] = Version;
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(6), nonce);
        cookie.CopyTo(b.AsSpan(10));
        return b;
    }

    public static byte[] Confirm(ReadOnlySpan<byte> cookie, byte streams) => WithCookie(Kind.Confirm, cookie, ConfirmSize, streams);
    public static byte[] Keepalive(ReadOnlySpan<byte> cookie, KeepaliveFlags flags) => WithCookie(Kind.Keepalive, cookie, KeepaliveSize, (byte)flags);
    public static byte[] Leave(ReadOnlySpan<byte> cookie) => WithCookie(Kind.Leave, cookie, LeaveSize, null);

    private static byte[] WithCookie(Kind kind, ReadOnlySpan<byte> cookie, int size, byte? last)
    {
        var b = new byte[size];
        Head(b, kind);
        cookie.CopyTo(b.AsSpan(5));
        if (last is { } l) b[5 + CookieBytes] = l;
        return b;
    }

    private static void Head(Span<byte> b, Kind kind)
    {
        Magic.CopyTo(b);
        b[4] = (byte)kind;
    }

    /// <summary>The datagram's kind if it is the feed's (its magic), else null.</summary>
    public static Kind? KindOf(ReadOnlySpan<byte> d) => d.Length >= 5 && d[..4].SequenceEqual(Magic) ? (Kind)d[4] : null;

    /// <summary>A subscribe: the reader's nonce; false if it is not one of this version, or shorter than <see cref="SubscribeSize"/>.</summary>
    public static bool TryReadSubscribe(ReadOnlySpan<byte> d, out uint nonce)
    {
        nonce = 0;
        if (d.Length < SubscribeSize || KindOf(d) != Kind.Subscribe || d[5] != Version) return false;
        nonce = BinaryPrimitives.ReadUInt32LittleEndian(d[6..]);
        return true;
    }

    public static bool TryReadChallenge(ReadOnlySpan<byte> d, out uint nonce, out byte[] cookie)
    {
        nonce = 0; cookie = [];
        if (d.Length != ChallengeSize || KindOf(d) != Kind.Challenge || d[5] != Version) return false;
        nonce = BinaryPrimitives.ReadUInt32LittleEndian(d[6..]);
        cookie = d.Slice(10, CookieBytes).ToArray();
        return true;
    }

    /// <summary>A confirm, keepalive or leave: its cookie and last byte (the streams, the flags; 0 for a leave).</summary>
    public static bool TryReadCookie(ReadOnlySpan<byte> d, Kind kind, out ReadOnlySpan<byte> cookie, out byte last)
    {
        cookie = default; last = 0;
        int size = kind switch { Kind.Confirm => ConfirmSize, Kind.Keepalive => KeepaliveSize, Kind.Leave => LeaveSize, _ => -1 };
        if (d.Length != size || KindOf(d) != kind) return false;
        cookie = d.Slice(5, CookieBytes);
        if (size > LeaveSize) last = d[5 + CookieBytes];
        return true;
    }

    /// <summary>One piece of a data frame: the stream, its flags, the frame's sequence number in its stream, the piece's index and the count.</summary>
    public readonly record struct DataHeaderFields(SpectatorStream Stream, DataFlags Flags, uint Seq, ushort Index, ushort Count);

    /// <summary>A frame's payload cut into datagrams (one at least, empty or not).</summary>
    public static List<byte[]> Fragments(SpectatorStream stream, DataFlags flags, uint seq, ReadOnlySpan<byte> payload)
    {
        int count = Math.Max(1, (payload.Length + FragmentBytes - 1) / FragmentBytes);
        if (count > MaxFragments) throw new ArgumentException($"a frame of {payload.Length} bytes is more than {MaxFragments} pieces");
        var pieces = new List<byte[]>(count);
        for (int i = 0; i < count; i++)
        {
            var part = payload.Slice(i * FragmentBytes, Math.Min(FragmentBytes, payload.Length - i * FragmentBytes));
            var b = new byte[DataHeader + part.Length];
            Head(b, Kind.Data);
            b[5] = (byte)stream;
            b[6] = (byte)flags;
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(7), seq);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(11), (ushort)i);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(13), (ushort)count);
            part.CopyTo(b.AsSpan(DataHeader));
            pieces.Add(b);
        }
        return pieces;
    }

    public static bool TryReadData(ReadOnlySpan<byte> d, out DataHeaderFields header, out ReadOnlySpan<byte> part)
    {
        header = default; part = default;
        if (d.Length < DataHeader || KindOf(d) != Kind.Data) return false;
        var stream = (SpectatorStream)d[5];
        if (stream is < SpectatorStream.Observation or > SpectatorStream.Cb) return false;
        header = new(stream, (DataFlags)d[6], BinaryPrimitives.ReadUInt32LittleEndian(d[7..]),
            BinaryPrimitives.ReadUInt16LittleEndian(d[11..]), BinaryPrimitives.ReadUInt16LittleEndian(d[13..]));
        if (header.Count is 0 or > MaxFragments || header.Index >= header.Count) return false;
        part = d[DataHeader..];
        return true;
    }

    /// <summary>
    /// The host's cookie for an address: the first <see cref="CookieBytes"/> of HMAC-SHA256 under the host's secret of the
    /// time window, the address (IPv4 as 4 bytes, an IPv4-mapped IPv6 address too) and the port. Nothing is kept per asker.
    /// </summary>
    public static byte[] Cookie(ReadOnlySpan<byte> secret, long window, IPEndPoint from)
    {
        var addr = Normal(from.Address).GetAddressBytes();
        Span<byte> input = stackalloc byte[8 + 16 + 2];
        BinaryPrimitives.WriteInt64LittleEndian(input, window);
        addr.CopyTo(input[8..]);
        BinaryPrimitives.WriteUInt16LittleEndian(input[(8 + addr.Length)..], (ushort)from.Port);
        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(secret, input[..(8 + addr.Length + 2)], mac);
        return mac[..CookieBytes].ToArray();
    }

    private static IPAddress Normal(IPAddress a) => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;

    /// <summary>
    /// What the feed says of a player's address: an IPv4 address with its last octet zeroed, as <c>a.b.c.0/24</c>; an IPv6 one
    /// cut to its first 48 bits, as <c>x:y:z::/48</c>. Never the address itself. Null without one.
    /// </summary>
    public static string? AddressPrefix(IPAddress? address)
    {
        if (address is null) return null;
        address = Normal(address);
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            b[3] = 0;
            return $"{new IPAddress(b)}/24";
        }
        Array.Clear(b, 6, b.Length - 6);
        return $"{new IPAddress(b)}/48";
    }

    /// <summary>
    /// A frame's payload as the host compresses it (Brotli, quality <paramref name="quality"/>). Safe inside the game's process, where the
    /// ground grid had to give Brotli up (docs/multiplayer.md "The ground"): what crashed is the one-shot decoder
    /// (BrotliDecoder.TryDecompress) on an engine that links the system's Brotli library, which takes the place of .NET's own decoder.
    /// The library the engine links has no encoder, and the released engine links none at all. The game never reads the feed; a reader in
    /// an engine must keep to the stream (<see cref="Decompress"/>).
    /// </summary>
    public static byte[] Compress(ReadOnlySpan<byte> data, int quality = 5)
    {
        var buffer = new byte[BrotliEncoder.GetMaxCompressedLength(data.Length)];
        if (!BrotliEncoder.TryCompress(data, buffer, out int written, quality, 22)) throw new InvalidOperationException("Brotli failed");
        return buffer[..written];
    }

    /// <summary>A frame's payload back; null when it does not decompress (or would be larger than <paramref name="limit"/>).</summary>
    public static byte[]? Decompress(byte[] data, int limit = 64 << 20)
    {
        try
        {
            using var input = new MemoryStream(data);
            using var brotli = new BrotliStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var chunk = new byte[16384];
            int n;
            while ((n = brotli.Read(chunk)) > 0)
            {
                if (output.Length + n > limit) return null;
                output.Write(chunk, 0, n);
            }
            return output.ToArray();
        }
        catch (InvalidDataException) { return null; }
        catch (IOException) { return null; }
        catch (InvalidOperationException) { return null; }   // how the Brotli decoder reports some corrupt input
    }
}
