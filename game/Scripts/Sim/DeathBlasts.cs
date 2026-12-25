using V3 = System.Numerics.Vector3;

namespace I76.Game.Sim;

/// <summary>
/// The modern look's drawing of a dying car's small blasts (x1_cars1). The original rolls some twenty-five of them through the ten
/// seconds of every death, each drawn as a fireball: a wreck that kept exploding. Here a car's death is its own explosion and at
/// most <see cref="Fireballs"/> more fireball soon after; the rest are not drawn. The blasts carry no car: the view names the dead car a
/// blast stands on (its wreck may by then be far from where it died, and a death known only by its place lost the wreck: every
/// later blast was drawn, a wreck popping for its ten seconds); a blast with no car named is matched to the latest death near it. Drawing only: the blasts' damage is the original's.
/// </summary>
public sealed class DeathBlasts
{
    /// <summary>The small blasts drawn as fireballs after the car's own explosion, and for how long after it, s.</summary>
    public const int Fireballs = 1;
    public const double FireballSeconds = 2.0;
    /// <summary>A blast within this of where the dying car was last known is that car's, game units; a death is forgotten after its ten seconds and some.</summary>
    public const float Near = 80f;
    public const double Forget = 15;

    private sealed class Death
    {
        public double At;
        public V3 Pos;
        public int Drawn;
        public object? Car;
    }

    private readonly List<Death> _deaths = [];

    /// <summary>A car (<paramref name="car"/>, where the view knows which) goes up at <paramref name="at"/>.</summary>
    public void Start(double now, V3 at, object? car = null)
    {
        _deaths.RemoveAll(d => now - d.At > Forget);
        if (car is not null) _deaths.RemoveAll(d => d.Car == car);
        _deaths.Add(new Death { At = now, Pos = at, Car = car });
    }

    /// <summary>Whether a small blast at <paramref name="at"/> is drawn: no dying car known near it (it is something else's), or one of that car's few.</summary>
    /// <remarks><paramref name="car"/>: the dead car the blast stands on, where the view finds one: the blast is that car's wherever it is and however long ago it died.</remarks>
    public bool Drawn(double now, V3 at, object? car = null)
    {
        Death? death = null;
        if (car is not null)
        {
            foreach (var d in _deaths) if (d.Car == car) death = d;
            // (a dead car whose own explosion was not seen, or was matched by its place alone: its death from now)
            if (death is null)
            {
                foreach (var d in _deaths)
                    if (d.Car is null && now - d.At <= Forget && V3.Distance(d.Pos, at) < Near && (death is null || d.At > death.At)) death = d;
                if (death is null) _deaths.Add(death = new Death { At = now, Pos = at });
                death.Car = car;
            }
        }
        else
            foreach (var d in _deaths)
                if (now - d.At <= Forget && V3.Distance(d.Pos, at) < Near && (death is null || d.At > death.At)) death = d;
        if (death is null) return true;
        death.Pos = at;
        if (death.Drawn >= Fireballs || now - death.At > FireballSeconds) return false;
        death.Drawn++;
        return true;
    }
}
