using I76.Sim.Missions;

namespace I76.Net.Hud;

/// <summary>The modern HUD's eight melee team colours and four CTF flag colours, in sRGB.</summary>
public static class HudTeamColours
{
    private static readonly (float R, float G, float B)[] Melee = [
        (.66f, .68f, .72f),
        (.86f, .52f, .62f),
        (.92f, .22f, .24f),
        (1f, .84f, .22f),
        (.25f, .85f, .82f),
        (.74f, .52f, .86f),
        (.72f, .48f, .26f),
        (.50f, .50f, .56f)];
    private static readonly (float R, float G, float B)[] Ctf = [
        (1f, .15f, .15f),
        (.2f, .9f, .2f),
        (.7f, .3f, 1f),
        (.62f, .62f, .66f)];

    private static readonly string[] MeleeHex = Array.ConvertAll(Melee, ToHex);
    private static readonly string[] CtfHex = Array.ConvertAll(Ctf, ToHex);

    private static string ToHex((float R, float G, float B) rgb)
    {
        static int Channel(float value) => (int)(value * 255 + 0.5f);
        return $"#{Channel(rgb.R):x2}{Channel(rgb.G):x2}{Channel(rgb.B):x2}";
    }

    public static string? Hex(MeleeKind kind, int team)
    {
        var palette = kind == MeleeKind.Ctf ? CtfHex : MeleeHex;
        return team > 0 && team <= palette.Length ? palette[team - 1] : null;
    }

    public static (float R, float G, float B)? For(MeleeKind kind, int team)
    {
        var palette = kind == MeleeKind.Ctf ? Ctf : Melee;
        return team > 0 && team <= palette.Length ? palette[team - 1] : null;
    }
}
