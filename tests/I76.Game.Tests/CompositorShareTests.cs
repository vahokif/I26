using I76.Game.Sim;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// A camera's compositor is shared (CompositorShare): an effect is added to or taken out of the list the camera has, the others
/// kept in their order. Without the engine.
/// </summary>
public class CompositorShareTests
{
    [Fact]
    public void AnEffectIsAddedOnceBesideTheOthers()
    {
        var list = new List<string> { "smoke" };
        Assert.True(CompositorShare.Edit(list, "heat", true));
        Assert.False(CompositorShare.Edit(list, "heat", true));
        Assert.Equal(["smoke", "heat"], list);
    }

    [Fact]
    public void TakingOneEffectOutKeepsTheOthers()
    {
        var list = new List<string> { "smoke", "heat", "blur" };
        Assert.True(CompositorShare.Edit(list, "heat", false));
        Assert.False(CompositorShare.Edit(list, "heat", false));
        Assert.Equal(["smoke", "blur"], list);
    }
}
