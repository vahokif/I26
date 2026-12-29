using I76.Game.Shell;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// Menu Width ([port] menu_width, MenuWidthRow): Wide unless the file says 4:3, offered only with the widescreen menu pack, on
/// Display under HD Menu Art, never on the in-game pad. Without the engine.
/// </summary>
public class MenuWidthRowTests
{
    [Fact]
    public void WideUnlessTheFileSaysFourThree()
    {
        Assert.True(new ShellSettings().MenuWide);
        Assert.True(MenuWidthRow.FromFile(null));
        Assert.True(MenuWidthRow.FromFile("wide"));
        Assert.True(MenuWidthRow.FromFile("anything"));
        Assert.False(MenuWidthRow.FromFile("4:3"));
        Assert.False(MenuWidthRow.FromFile(" 4:3 "));
        Assert.Equal("4:3", MenuWidthRow.Word(false));
        Assert.True(MenuWidthRow.FromFile(MenuWidthRow.Word(true)));
    }

    [Fact]
    public void TheRowStepsBetweenTheTwoAndShowsOnlyWithThePack()
    {
        var s = new ShellSettings();
        Assert.Equal(["4:3", "Wide"], MenuWidthRow.Names);
        Assert.Equal(1, MenuWidthRow.Index(s));
        MenuWidthRow.Step(s);
        Assert.False(s.MenuWide);
        Assert.Equal(0, MenuWidthRow.Index(s));
        MenuWidthRow.Put(s, 1);
        Assert.True(s.MenuWide);
        Assert.False(MenuWidthRow.Offered(false));
        Assert.True(MenuWidthRow.Offered(true));
    }

    [Fact]
    public void ItSitsOnDisplayUnderHdMenuArtAndResetPutsWideBack()
    {
        var display = GraphicsPages.Rows[GraphicsPages.Display];
        Assert.Equal(Array.IndexOf(display, GraphicsRow.HdMenuArt) + 1, Array.IndexOf(display, GraphicsRow.MenuWidth));
        Assert.Contains(GraphicsRow.MenuWidth, GraphicsPages.PackRows);
        var s = new ShellSettings { MenuWide = false };
        GraphicsPages.Reset(s, GraphicsPages.Display);
        Assert.True(s.MenuWide);
        var t = new ShellSettings();
        GraphicsPages.Copy(GraphicsRow.MenuWidth, new ShellSettings { MenuWide = false }, t);
        Assert.False(t.MenuWide);
    }
}
