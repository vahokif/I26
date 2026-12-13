using I76.Formats.Bwd2;
using Xunit;

namespace I76.Formats.Tests;

/// <summary>A broken chunk's format error names its tag in full: a NUL in the tag cut the log line short.</summary>
public class Bwd2ChunkMessageTests
{
    [Fact]
    public void ABrokenChunkSaysItsTagInFull()
    {
        byte[] bad = [(byte)'B', (byte)'W', (byte)'D', (byte)'2', 12, 0, 0, 0, 0, 0, 0, 0, (byte)'P', (byte)'N', 0x19, 0, 0xff, 0xff, 0, 0];
        var ex = Assert.Throws<InvalidDataException>(() => new Bwd2File(bad));
        Assert.Equal("bad chunk 'PN\\x19\\x00' size 65535 at offset 12", ex.Message);
    }
}
