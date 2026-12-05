using I76.Formats.Bwd2;
using I76.Formats.Vfs;

namespace I76.Sim.Weapons;

/// <summary>The driver's hand-held weapon, one for both arms (the hand slot; 0 the original's .45).</summary>
public enum HandKind { Pistol = 0, SawedOff = 1, Ingram = 2, M79 = 3, Molotov = 4 }

/// <summary>
/// A hand-held weapon of the PARTS CATALOG (docs/hidden-content.md §6): its key (the variant's hand slot and the gizmo's file),
/// its catalogue name, its picture in the blueprint bank 0x3a (item × 4 + damage state) and the command line's name.
/// </summary>
public sealed record HandWeapon(HandKind Kind, string Key, string Name, int Icon, string Cli);

/// <summary>
/// The hand-held weapons the cockpit's side windows fire (the port's, behind Hidden Weapons &amp; Cars; docs/deviations.md): the
/// original's .45 and the four the PARTS CATALOG lists as "Call !" (the Sawed-Off Shotgun, the Ingram 11, the M79 Grenade
/// Launcher, the Molotov Slingshot), which the game never finished. They take the .45's place on both arms: raised to a side window,
/// the fire key works them, aimed at the car abeam. Each is built in code as the .45 is, class 1 with the arm's channel as its tier
/// (the shot animation's arm), unlimited ammunition. For WEAPON RESTRICTIONS they are class 1, tier <see cref="HandKind"/>
/// (the 1997 plate table keeps class 1's tiers for hand weapons; the .45's own .gdf is 1/0).
/// </summary>
public static class HandWeapons
{
    public const int Class = 1;

    public static readonly HandWeapon[] All =
    [
        new(HandKind.Pistol, "handgn", ".45 Caliber Pistol", 1, "pistol"),
        new(HandKind.SawedOff, "hsawoff", "Sawed-Off Shotgun", 0, "sawedoff"),
        new(HandKind.Ingram, "hingram", "Ingram 11", 2, "ingram"),
        new(HandKind.M79, "hm79", "M79 Grenade Launcher", 3, "m79"),
        new(HandKind.Molotov, "hmolotov", "Molotov Slingshot", 4, "molotov"),
    ];

    public static HandWeapon Of(HandKind k) => All[(int)k];

    /// <summary>The hand slot's key as a variant stores it ("" or an unknown key: the .45).</summary>
    public static HandKind ByKey(string? key) =>
        All.FirstOrDefault(h => h.Key.Equals(key ?? "", StringComparison.OrdinalIgnoreCase))?.Kind ?? HandKind.Pistol;

    /// <summary>A gizmo built here for a hand-held (the .45 too), by its file.</summary>
    public static HandWeapon? OfDef(GizmoDef d) => d.Class == Class ? All.FirstOrDefault(h => h.Key == d.File) : null;

    public static bool IsMolotov(GizmoDef d) => d.Class == Class && d.File == "hmolotov";
    public static bool IsShotgun(GizmoDef d) => d.Class == Class && d.File == "hsawoff";
    /// <summary>A lobbed hand-held (the M79 and the Molotov): its elevation is solved for the target abeam as the EZK Mortar's.</summary>
    public static bool Lobbed(GizmoDef d) => d.Class == Class && d.File is "hm79" or "hmolotov";

    /// <summary>
    /// Whether a shot plays the arm's shot strip, which holds the arm (and its trigger) for 0.3 s: every hand-held but the Ingram,
    /// whose 10 shots a second it would cut to three. The Ingram's arm stays raised and ready; the cockpit shakes it while it fires.
    /// </summary>
    public static bool HoldsArm(GizmoDef d) => !(d.Class == Class && d.File == "hingram");

    /// <summary>The .45's and the bullets' impacts (the code's .45: the fourth effect slot never written, xbulb1 twice).</summary>
    private static OrdnanceDef Bullet(float speed) =>
        new(0x12, speed, 0f, 4, 0xf0, ["xbulg1.xdf", "xbulc1.xdf", "xbulb1.xdf", ""], ["wmgr2.wav", "wmgr1.wav", "hssr1.wav", "hssr2.wav"]);

    /// <summary>The bullets' packet value above a third of health (the .45 rule's 5 points on the ballistic channel; <see cref="Combat.RoundPacket"/>).</summary>
    public static int HitValue(HandKind k) => k switch { HandKind.SawedOff => 4, HandKind.Ingram => 2, _ => 5 };

    /// <summary>
    /// The M79's grenade's splash (damage, radius): it bursts as the HE Mortar's round (xgren1) but not with that effect's 95 within
    /// 25 m, which would reach the window it was fired from. Null for any other weapon (the effect's own).
    /// </summary>
    public static (float Damage, float Radius)? SplashOf(GizmoDef d) => d.Class == Class && d.File == "hm79" ? (30f, 6f) : null;

    /// <summary>The Sawed-Off's pellets a shot: the centre one and a ring of eight, <see cref="PelletCone"/> degrees out.</summary>
    public const int Pellets = 9;
    public const float PelletCone = 3.5f;

    /// <summary>The Molotov's fire patch: drops (a centre and four 1.2 m out), how long it burns, each drop's packet a tick.</summary>
    public const int PatchDrops = 5;
    public const float PatchLife = 8f, PatchSpacing = 1.2f;
    public const int PatchDamage = 4;

    /// <summary>
    /// The patch's drops' ordnance: the Fire-Dropper's (kind 0x11, fire channel, xfire1.wav on a car in it), so they burn as its
    /// drops do and the views draw them as fire.
    /// </summary>
    public static readonly OrdnanceDef PatchOrdnance = new(0x11, 0f, 1f, 4, 0, ["null", "null", "null", "null"], ["null", "xfire1.wav", "null", "null"]);

    /// <summary>A round's ordnance for its kind: a Molotov's drops (kind 0x11) burn with <see cref="PatchOrdnance"/>, any other round its weapon's.</summary>
    public static OrdnanceDef? OrdnanceOf(GizmoDef d, uint kind) => kind == 0x11 && IsMolotov(d) ? PatchOrdnance : d.Ordnance;

    /// <summary>
    /// The definition for <paramref name="kind"/> on crew channel <paramref name="channel"/> (1 right, 2 left). The .45 is the
    /// original's (<see cref="Armory.HandgunDef"/>). <paramref name="vfs"/> lends the M79 and the Molotov the HE Mortar's shell
    /// to draw in flight (none without it).
    /// </summary>
    public static GizmoDef Def(HandKind kind, int channel, AssetVfs? vfs = null)
    {
        var shell = vfs?.TryRead("ggrenade.gdf") is { } g && GizmoDef.Read("ggrenade", g) is { } he ? he.OrdnanceGeometry : [];
        uint ch = (uint)channel;
        const uint unlimited = 0x0fffffff;
        return kind switch
        {
            // a short-range cone: nine pellets a shot, once a second, gone after 0.35 s (about 40 m); the 30mm cannon's boom, lowered
            HandKind.SawedOff => new GizmoDef("hsawoff", "Sawed-Off Shotgun", Class, ch, (uint)HitValue(kind), 45, 0, 0.35f, 0, 1f, 1, 120f, 0x12, unlimited, 0f,
                "", "whcan.wav", 0, [], [], Bullet(120f), []) { PlateOn = "3sp_empty_on", PlateOff = "3sp_empty_off", SoundPitch = 0.75f },
            // rapid fire, light rounds, a wide spread; the .30 cal's rattle, raised
            HandKind.Ingram => new GizmoDef("hingram", "Ingram 11", Class, ch, (uint)HitValue(kind), 45, 0, 1.5f, 0, 10f, 1, 120f, 0x12, unlimited, 1.5f,
                "", "wlmgun.wav", 1, [], [], Bullet(120f), []) { PlateOn = "3sp_empty_on", PlateOff = "3sp_empty_off", SoundPitch = 1.35f },
            // a lobbed HE grenade (the HE Mortar's round and burst), every two seconds; its launch thump, raised
            HandKind.M79 => new GizmoDef("hm79", "M79 Grenade Launcher", Class, ch, 20, 45, 0, 4f, 0, 0.5f, 1, 40f, 4, unlimited, 0.05f,
                "", "wgl.wav", 0, [], [], new OrdnanceDef(4, 40f, 4f, 2, 0, ["xgren1.xdf", "xgren1.xdf", "xgren1.xdf", "xgren1.xdf"], ["xemt2.wav", "xemt1.wav", "xemt1.wav", "null"]), shell)
                { PlateOn = "3sp_empty_on", PlateOff = "3sp_empty_off", SoundPitch = 1.25f },
            // a lobbed bottle that bursts into a fire patch where it lands (Combat.MolotovBurst); the Fire-Dropper's whoosh, raised
            HandKind.Molotov => new GizmoDef("hmolotov", "Molotov Slingshot", Class, ch, 10, 45, 0, 4f, 0, 0.5f, 1, 30f, 4, unlimited, 0.05f,
                "", "dfire.wav", 0, [], [], new OrdnanceDef(4, 30f, 4f, 4, 0, ["", "", "", ""], ["vvcre2.wav", "vvcre2.wav", "vvcre2.wav", "null"]), shell)
                { PlateOn = "3sp_empty_on", PlateOff = "3sp_empty_off", SoundPitch = 1.5f },
            _ => Armory.HandgunDef(channel),
        };
    }

    /// <summary>The restriction pair a hand-held stands for (class 1, its kind); the .45 is the driver's and never restricted.</summary>
    public static (int Class, int Tier) Key(HandKind k) => (Class, (int)k);
}
