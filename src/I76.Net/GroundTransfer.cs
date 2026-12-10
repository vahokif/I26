using System.Security.Cryptography;

namespace I76.Net;

/// <summary>
/// Server → client, before the seat (protocol 34; docs/multiplayer.md "The ground"): the game drives on Smooth Terrain's ground grid of
/// this hash (<see cref="I76.Formats.Assembly.GroundGrid"/>). A client that has it says <see cref="MsgType.GroundReady"/>; one that does
/// not asks for it (<see cref="GroundRequest"/>) and says ready once it has it whole and checked.
/// </summary>
public sealed record GroundOffer(byte[] Hash)
{
    public void Write(NetWriter w) { w.U8((byte)MsgType.GroundOffer); w.Bytes(Hash); }
    public static GroundOffer Read(ref NetReader r) => new(r.Bytes(32).ToArray());
}

/// <summary>Client → server: the offered grid's packed bytes from <see cref="Offset"/> on (what a download cut off already has).</summary>
public sealed record GroundRequest(byte[] Hash, uint Offset)
{
    public void Write(NetWriter w) { w.U8((byte)MsgType.GroundRequest); w.Bytes(Hash); w.VarU(Offset); }
    public static GroundRequest Read(ref NetReader r) => new(r.Bytes(32).ToArray(), r.VarU());

    /// <summary>The client has the grid (<see cref="MsgType.GroundReady"/>, the hash).</summary>
    public static void WriteReady(NetWriter w, byte[] hash) { w.U8((byte)MsgType.GroundReady); w.Bytes(hash); }
}

/// <summary>Server → client on the map channel: a piece of the packed grid, where it goes and the whole's size.</summary>
public readonly record struct GroundChunk(uint Offset, uint Total, ReadOnlyMemory<byte> Data)
{
    public static void Write(NetWriter w, uint offset, uint total, ReadOnlySpan<byte> data)
    {
        w.U8((byte)MsgType.GroundChunk);
        w.VarU(offset);
        w.VarU(total);
        w.BlobU16(data);
    }

    public static GroundChunk Read(ref NetReader r) => new(r.VarU(), r.VarU(), r.BlobU16());
}

/// <summary>
/// A grid being downloaded: the pieces in order into memory (a few MB), each checked against what came before (its place, the same
/// total, nothing past it); once whole, the packed bytes are checked off the caller's thread (they unpack, and the payload hashes to the
/// offer's hash) and kept (<see cref="I76.Formats.Assembly.GroundStore.KeepPacked"/>).
/// </summary>
public sealed class GroundDownload(byte[] hash)
{
    /// <summary>The most a packed grid may be (T02's is under 5 MB).</summary>
    public const int MaxBytes = 64 << 20;
    public byte[] Hash { get; } = hash;
    private byte[]? _data;
    public long Received { get; private set; }
    /// <summary>The packed grid's size, once the first piece said it (0 before).</summary>
    public long Total { get; private set; }
    /// <summary>The check of the whole, once every byte is here: null when it checks out, else why not.</summary>
    public Task<string?>? Check { get; private set; }

    /// <summary>Takes a piece; throws <see cref="WireException"/> for one that does not fit.</summary>
    public void Add(GroundChunk c)
    {
        if (Check is not null) return;
        if (c.Total == 0 || c.Total > MaxBytes || Total != 0 && c.Total != Total) throw new WireException($"a ground grid of {c.Total} bytes");
        Total = c.Total;
        _data ??= new byte[Total];
        if (c.Offset != Received) throw new WireException($"ground piece at {c.Offset}, expected {Received}");
        if (c.Offset + (long)c.Data.Length > Total) throw new WireException("ground piece past the end");
        c.Data.Span.CopyTo(_data.AsSpan((int)c.Offset));
        Received += c.Data.Length;
        if (Received == Total)
        {
            var data = _data;
            Check = Task.Run(() =>
            {
                var payload = I76.Formats.Assembly.GroundGrid.Unpack(data);
                if (payload is null) return "its bytes do not unpack";
                var got = SHA256.HashData(payload);
                if (!got.AsSpan().SequenceEqual(Hash)) return $"it hashes to {I76.Formats.Assembly.GroundHash.Short(got)}, not {I76.Formats.Assembly.GroundHash.Short(Hash)}";
                I76.Formats.Assembly.GroundStore.KeepPacked(Hash, data);
                return (string?)null;
            });
        }
    }
}
