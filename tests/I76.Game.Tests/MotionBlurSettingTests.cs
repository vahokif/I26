using I76.Game.Shell;
using Xunit;

namespace I76.Game.Tests;

/// <summary>Graphic Detail's Motion Blur: off for a new player and for a settings file without [port] motion_blur.</summary>
public class MotionBlurSettingTests
{
    [Fact]
    public void ANewPlayerHasItOff() => Assert.False(new ShellSettings().MotionBlur);

    [Fact]
    public void AFileWithoutTheKeyHasItOff() => Assert.False(I76.Sim.Views.MotionBlurRules.From(null));

    [Fact]
    public void AFileThatTurnedItOffKeepsItOff() => Assert.False(I76.Sim.Views.MotionBlurRules.From(false));

    [Fact]
    public void AFileThatTurnedItOnKeepsItOn() => Assert.True(I76.Sim.Views.MotionBlurRules.From(true));

    /// <summary>
    /// A readback still waiting when its receiver is freed ends an exported game (the engine looks whether the object still exists only in a
    /// debug build): whoever asks for one has them all answered, by a read that waits, before it frees anything.
    /// </summary>
    [Fact]
    public void NoReadbackIsLeftWaitingWhenItsReceiverGoes()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "game", "Scripts"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        var users = Directory.EnumerateFiles(Path.Combine(dir!, "game", "Scripts"), "*.cs", SearchOption.AllDirectories)
            .Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f))).Where(f => f.Text.Contains("GetDataAsync(")).ToList();
        Assert.Equal("MotionBlur.cs", Assert.Single(users).Name);   // another one needs the same care
        string text = users[0].Text;
        int release = text.IndexOf("private static void Release()", StringComparison.Ordinal), drain = text.IndexOf("Drain(rd);", release, StringComparison.Ordinal),
            free = text.IndexOf("FreeRid(", release, StringComparison.Ordinal);
        Assert.True(release >= 0 && drain > release && drain < free);
        Assert.Contains("rd.BufferGetData(", text[text.IndexOf("void Drain(", StringComparison.Ordinal)..release]);
        Assert.Contains("CallOnRenderThread(Callable.From(Release))", text);
    }
}
