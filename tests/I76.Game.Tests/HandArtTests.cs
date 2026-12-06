using I76.Formats.Assembly;
using I76.Formats.Imaging;
using I76.Formats.Vfs;
using I76.Game.Sim;
using I76.Sim.Weapons;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// The hand-held weapons' arm frames (HandArt), made from the install's .45 strips: every frame's gun is found, and each hand-held
/// takes its place. With I76_HAND_ART_OUT set, the frames are written there as PPM pictures to look at.
/// </summary>
public class HandArtTests
{
    private static string? InstallDir =>
        Environment.GetEnvironmentVariable("I76_INSTALL") is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    private static HandArt.Img? Load(TextureResolver res, string stem)
    {
        if (res.Load(stem + ".M16") is not { } t) return null;
        return new HandArt.Img(t.Width, t.Height, TextureReader.ToRgba(t, null));
    }

    [Fact]
    public void EveryFrameOfEveryStripHasItsGunFoundAndReplaced()
    {
        if (InstallDir is null) return;
        var vfs = new AssetVfs(new GameInstall(InstallDir));
        var res = new TextureResolver(vfs);
        var outDir = Environment.GetEnvironmentVariable("I76_HAND_ART_OUT");
        HandArt.Img?[] Of(char side, int v) => [.. Enumerable.Range(1, 6).Select(i => Load(res, $"zh{side}45{v}{i:00}"))
            .Concat(Enumerable.Range(1, 3).Select(i => Load(res, $"zs{side}45{v}{i:00}")))];
        for (int v = 1; v <= 5; v++)
            foreach (var side in new[] { 'r', 'l' })
            {
                var frames = Of(side, v);
                var others = Enumerable.Range(1, 5).Where(o => o != v).Select(o => Of(side, o)).ToList();
                Assert.All(frames, f => Assert.NotNull(f));
                for (int i = 0; i < frames.Length; i++)
                {
                    var pose = HandArt.FindGun(frames[i]!, [.. others.Select(o => o[i]!)]);
                    Assert.NotNull(pose);
                    if (outDir is not null && v == 1) File.AppendAllText(Path.Combine(outDir, "poses.txt"), $"{side}{i}: grip {pose!.Grip} dir {pose.Dir} extent {pose.Extent:0.0} width {pose.Width:0.0} centre {pose.Centre}\n");
                }
                var (poses, length) = HandArt.Poses(frames, others);
                foreach (var kind in HandWeapons.All.Select(h => h.Kind).Where(k => k != HandKind.Pistol))
                {
                    float fit = HandArt.Fit(frames, poses, kind, length, side == 'l');
                    if (outDir is not null) File.AppendAllText(Path.Combine(outDir, "fits.txt"), $"{kind} {side}{v}: {fit:0.000} by frame "
                        + string.Join(" ", Enumerable.Range(0, frames.Length).Select(i => HandArt.Fit([.. frames.Select((f, j) => j == i ? f : null)], poses, kind, length, side == 'l').ToString("0.00"))) + "\n");
                    Assert.InRange(fit, 0.4f, 1f);
                }
                foreach (var kind in HandWeapons.All.Select(h => h.Kind).Where(k => k != HandKind.Pistol))
                    foreach (bool retro in new[] { true, false })
                    {
                        var made = HandArt.Strip(frames, kind, side == 'l', retro, others);
                        for (int i = 0; i < made.Length; i++)
                        {
                            Assert.Equal(frames[i]!.W, made[i]!.W);
                            Assert.NotEqual(frames[i]!.Px, made[i]!.Px);
                            if (outDir is not null && (v == 1 || v == 5)) Ppm(Path.Combine(outDir, $"{kind}_{side}{v}_{(retro ? "97" : "mod")}_{i}.ppm"), made[i]!);
                        }
                    }
            }
    }

    private static void Ppm(string path, HandArt.Img f)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var o = File.Create(path);
        o.Write(System.Text.Encoding.ASCII.GetBytes($"P6 {f.W} {f.H} 255\n"));
        for (int k = 0; k < f.W * f.H; k++)
            o.Write(f.Px[k * 4 + 3] < 128 ? [(byte)255, (byte)0, (byte)255] : [f.Px[k * 4], f.Px[k * 4 + 1], f.Px[k * 4 + 2]]);
    }
}
