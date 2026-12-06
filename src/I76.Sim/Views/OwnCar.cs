namespace I76.Sim.Views;

/// <summary>
/// Whether the player's own car is drawn. The original's object pass skips it while the camera is in the cockpit or is the
/// hood view (F6), whose eye stands inside the body's bounds on a long car; a script camera sees it from outside whatever
/// the player's view. Presentation only.
/// </summary>
public static class OwnCar
{
    public static bool Drawn(bool cockpit, bool hoodView, bool scriptCamera) => scriptCamera || !(cockpit || hoodView);

    /// <summary>
    /// The Dobbs Pipe (the port's restored cut special) shows in the driver's mouth in the cockpit view alone (<paramref name="cockpitEye"/>:
    /// the cockpit camera is the one drawing) with the 3D dash (<paramref name="dash3D"/>; the 2D dash, F1's other mode, has none), not
    /// through the binoculars, and only while the special is <paramref name="fitted"/> and whole; the chase views, the hood view, a
    /// script's camera and the weapon camera have other eyes.
    /// </summary>
    public static bool PipeShown(bool cockpitEye, bool dash3D, bool binoculars, bool fitted) => cockpitEye && dash3D && !binoculars && fitted;
}
