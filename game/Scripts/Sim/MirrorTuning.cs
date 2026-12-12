namespace I76.Game.Sim;

/// <summary>
/// The side mirrors' fixed choices: what Graphic Detail's Side Mirrors row does not ask. Each has a hook for a capture or a
/// comparison (docs/dev-hooks.md); the values here are what the row draws.
/// </summary>
public static class MirrorTuning
{
    /// <summary>Each door mirror from its own camera beside the cab (OwnCamera), not a band of one wide rear render.</summary>
    public const SideMirrorRender Render = SideMirrorRender.Own;
    /// <summary>The rear mirror every second frame as the original draws it, the door mirrors in turn on those frames.</summary>
    public const MirrorRate Rate = MirrorRate.Alternate;
    public const int Haze = MirrorHazeRow.Default;
    public const int Aa = MirrorAaRow.Default;
    /// <summary>The rear mirror's corners as its art has them.</summary>
    public const int Round = MirrorRound.DefaultRadius;
    public const int GlassRound = Sim.GlassRound.DefaultShare;
    public const int RimOut = Sim.GlassRound.DefaultRimOut;
    public const bool HeadTurned = false, FaceProud = false, FaceTurned = true;
    public const int TiltLeft = MirrorAim.DefaultTiltLeft, TiltRight = MirrorAim.DefaultTiltRight;
    public const MirrorFit.Kind Fit = MirrorFit.Default;
    public const int FitWidth = MirrorFit.DefaultWidth, FitSlant = MirrorFit.DefaultSlant, FitFar = MirrorFit.DefaultFar, FitRound = MirrorFit.DefaultRound;
    public const float FitBorder = MirrorFit.DefaultBorder;
    public const int FaceOverLeft = DoorFace.DefaultOverLeft, FaceOverRight = DoorFace.DefaultOverRight;
    public const int Fov = (int)MirrorBands.DefaultFov;
    public const int Share = 100;
    public const int Angle = (int)MirrorBands.DefaultYaw;
    public const int Drop = (int)(MirrorBands.DefaultDrop * 100);
    public const int Overlap = (int)MirrorBands.DefaultOverlap;
}
