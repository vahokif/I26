using Godot;

namespace I76.Game.Sim;

/// <summary>
/// A fire's own momentum (FireVolume): how far behind the car the gas that left it <c>seconds</c> ago now stands, beyond what the
/// car's steady way already leans the flames by. The gas left from <c>was</c>; the car is at <c>now</c>, having gone
/// <c>steady * seconds</c> by its steady way: the rest is the jolt, the throw or the turn the flames did not follow.
/// </summary>
public static class FireLag
{
    public static Vector3 Behind(Vector3 was, Vector3 now, Vector3 steady, float seconds, float most)
    {
        var d = was - now + steady * seconds;
        float l = d.Length();
        return l > most ? d * (most / l) : d;
    }
}
