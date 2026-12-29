using Godot;
using I76.Formats.Shell;

namespace I76.Game.Assets;

/// <summary>
/// The HD packs found at start (HdPackDiscovery: the user folder, then beside the program; a folder one level too deep, inside the
/// folder Extract All made, or the archive left as a zip, each used where it is), scanned once and logged in one line. The menu art
/// (HdAssets), its widescreen sides (WideMenus) and the world, car and cockpit textures (HdTextures) read their packs from here.
/// </summary>
public static class HdPacks
{
    /// <summary>The layouts looked for: the menu art, its optional widescreen sides, and the texture packs' tex-world and tex-world-Nx folders, largest first.</summary>
    public static readonly string[] Names = [HdPackDiscovery.Menu, HdPackDiscovery.MenuWide, I76.Formats.Imaging.HdTexture.Folder, .. I76.Formats.Imaging.HdTexture.Sizes.Select(I76.Formats.Imaging.HdTexture.FolderOf)];

    private static HdPackDiscovery? _found;
    private static readonly object Gate = new();

    public static HdPackDiscovery Found
    {
        get
        {
            if (_found is { } f) return f;
            lock (Gate)
            {
                if (_found is not null) return _found;
                var t = System.Diagnostics.Stopwatch.StartNew();
                var user = ProjectSettings.GlobalizePath("user://");
                var exe = I76.Formats.Installers.ExtractionPlaces.AppFolder(OS.GetExecutablePath());
                var d = HdPackDiscovery.Scan(user, exe, Names);
                GD.Print($"HD packs: {d.Summary()} [{t.Elapsed.TotalMilliseconds:0} ms]");
                return _found = d;
            }
        }
    }
}
