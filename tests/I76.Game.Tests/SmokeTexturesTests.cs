using I76.Game.Sim;
using Xunit;

namespace I76.Game.Tests;

/// <summary>The smoke layer's textures after a change of the 3D view's size: the composite still reads the old ones (SmokeLayer.Retired).</summary>
public class SmokeTexturesTests
{
    [Fact]
    public void AReplacedTextureStaysUntilItsReplacementIsTaken()
    {
        var r = new RetiredUntil<string>();
        r.Add(2, "first");
        Assert.Empty(r.Due(1));        // the frame that replaced it, and every one until the main thread looks
        r.Add(3, "second");            // the size changed again before it did
        Assert.Empty(r.Due(1));
        Assert.Equal(["first"], r.Due(2));
        Assert.Empty(r.Due(2));        // once
        Assert.Equal(["second"], r.Due(5));
        Assert.Equal(0, r.Count);
    }

    [Fact]
    public void TheLayerFreesTheCompositesTexturesOnlyWhenTheyAreDue()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "game", "Scripts"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        string text = File.ReadAllText(Path.Combine(dir!, "game", "Scripts", "Sim", "SmokeLayer.cs"));
        Assert.DoesNotContain("FreeRid(_t0Rd)", text);
        Assert.DoesNotContain("FreeRid(_t1Rd)", text);
        Assert.Contains("Retired.Add(_version + 1, (_t0Rd, _t1Rd))", text);
        int take = text.IndexOf("private void TakeTextures()", StringComparison.Ordinal);
        Assert.True(text.IndexOf("_t1.TextureRdRid = _rid1", take, StringComparison.Ordinal) < text.IndexOf("_taken = version", take, StringComparison.Ordinal));
    }
}
