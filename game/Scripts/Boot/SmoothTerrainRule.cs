namespace I76.Game.Boot;

/// <summary>
/// The Smooth Terrain rule a mission is played by, which decides the modern look's terrain too (the smoothed one the cars drive on, or
/// the classic one over the grid they drive on; MissionBuilder.SmoothTerrain): a network game's host's (its join accept, the listen
/// host's own game too), a checkpoint's retry's or bookmark's (its snapshot's header), else the player's (--smooth-terrain /
/// --no-smooth-terrain, else Play Options'), from this mission start.
/// </summary>
public static class SmoothTerrainRule
{
    public static bool For(I76.Net.JoinAccept? accept, byte[]? retry, bool? option, Func<bool> setting)
    {
        if (accept is not null) return accept.SmoothTerrain;
        if (retry is not null)
            try { return I76.Sim.Save.SnapshotHeader.Read(retry).SmoothTerrain; }
            catch (I76.Sim.Save.SnapshotFormatException) { }   // (refused at its launch; the build goes on by the setting)
        return option ?? setting();
    }
}
