namespace I76.Game.Sim;

/// <summary>
/// A drawn car that moved further than any car goes: a jump (the build's place to a melee's spawn point at tick 0, a respawn, a
/// script's teleport), drawn where it lands rather than as a slide across the ground between, and no trail laid along the way.
/// </summary>
public static class DrawnJump
{
    /// <summary>Further than any car goes in a tick (m), at any sim rate (5 m at 100 m/s and the 20 Hz tick).</summary>
    public const float PerTick = 20f;

    /// <summary>Further than the drawn car goes in a frame (m; a frame's time is taken to a quarter second at most), as TyreDust's.</summary>
    public const float PerFrame = 25f;

    /// <summary>Whether a car's move over a tick is a jump.</summary>
    public static bool InTick(System.Numerics.Vector3 moved) => moved.LengthSquared() > PerTick * PerTick;

    /// <summary>
    /// The way a trail is laid along this frame, from where the drawn car was to where it is: none (from <paramref name="here"/>, 0 m)
    /// over a jump.
    /// </summary>
    public static (System.Numerics.Vector3 From, float Driven) Trail(System.Numerics.Vector3 was, System.Numerics.Vector3 here)
    {
        float d = (here - was).Length();
        return d > PerFrame ? (here, 0f) : (was, d);
    }
}
