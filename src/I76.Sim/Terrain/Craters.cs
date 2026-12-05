using I76.Sim.Save;

namespace I76.Sim.Terrain;

/// <summary>
/// One crater in the ground (the port's Craterizer, docs/deviations.md): a bowl <see cref="Depth"/> deep at (X, Z) whose lip, a
/// rim <see cref="Rim"/> high, lies <see cref="Radius"/> out; the rim falls to the ground again at <see cref="Craters.Outer"/>
/// times the radius. <see cref="Serial"/> counts the craters a mission made, from 1.
/// </summary>
public readonly record struct Crater(float X, float Z, float Radius, float Depth, float Rim, int Serial)
{
    /// <summary>How far from the centre the crater changes the ground (the rim's foot).</summary>
    public float Reach => Radius * Craters.Outer;
}

/// <summary>
/// The craters a mission's ground carries: stamps added on top of the finished surface (the original's heightfield, or Smooth
/// Terrain's drawn ground) by every height and normal query of the simulation (<see cref="TerrainGround"/>), so the cars, the AI,
/// the rounds and the physics all meet them. A crater is smaller than a height sample (5 m), so the samples are never edited.
/// Stamps that overlap add up, held between <see cref="Lowest"/> and <see cref="Highest"/> (a second crater in a first deepens it
/// to a limit and a rim inside a bowl fills it in part). At most <see cref="Max"/> are kept a mission; a new one past that takes the
/// oldest one's place. Plain float arithmetic and a square root: the same bits on every machine.
/// <para>The stamps are replaced, never changed in place, so the drawing reads them from other threads.</para>
/// </summary>
public sealed class Craters : I76.Formats.Assembly.IGroundStamps
{
    /// <summary>The most craters kept; the oldest gives way.</summary>
    public const int Max = 24;
    /// <summary>The rim's foot, in radii.</summary>
    public const float Outer = 1.5f;
    /// <summary>The deepest and highest the stamps together move the ground, metres.</summary>
    public const float Lowest = -2.4f, Highest = 0.5f;

    private Crater[] _stamps = [];

    /// <summary>The craters, oldest first.</summary>
    public IReadOnlyList<Crater> Stamps => _stamps;
    public int Count => _stamps.Length;
    /// <summary>How many craters the mission has made (the next one's serial is this + 1).</summary>
    public int Made { get; private set; }
    /// <summary>Moves on with every change (the drawing redraws what changed).</summary>
    public int Version { get; private set; }

    /// <summary>Adds a crater; past <see cref="Max"/> the oldest goes. Returns it.</summary>
    public Crater Add(float x, float z, float radius, float depth, float rim)
    {
        var c = new Crater(x, z, radius, depth, rim, ++Made);
        var next = _stamps.Length < Max ? new Crater[_stamps.Length + 1] : new Crater[Max];
        int skip = _stamps.Length < Max ? 0 : 1;
        Array.Copy(_stamps, skip, next, 0, _stamps.Length - skip);
        next[^1] = c;
        _stamps = next;
        Version++;
        return c;
    }

    public void Clear()
    {
        if (_stamps.Length == 0 && Made == 0) return;
        _stamps = []; Made = 0; Version++;
    }

    /// <summary>Whether (x, z) lies inside a crater's lip (a little past it: the blast leaves it bare).</summary>
    public bool Bare(double x, double z)
    {
        float fx = (float)x, fz = (float)z;
        foreach (var c in _stamps)
        {
            float dx = fx - c.X, dz = fz - c.Z, r = c.Radius * 1.1f;
            if (dx * dx + dz * dz < r * r) return true;
        }
        return false;
    }

    /// <summary>The craters' height at (x, z), metres (0 off them).</summary>
    public float Height(double x, double z) => Offset(x, z, out float h, out _, out _) ? h : 0;

    /// <summary>
    /// The craters' height <paramref name="dh"/> at (x, z) and its slope (dh/dx, dh/dz); false where no crater reaches (all
    /// three 0).
    /// </summary>
    public bool Offset(double x, double z, out float dh, out float gx, out float gz)
    {
        dh = gx = gz = 0;
        var stamps = _stamps;
        if (stamps.Length == 0) return false;
        float fx = (float)x, fz = (float)z;
        bool any = false;
        foreach (var c in stamps)
        {
            float dx = fx - c.X, dz = fz - c.Z, reach = c.Radius * Outer;
            if (dx > reach || dx < -reach || dz > reach || dz < -reach) continue;
            float r2 = c.Radius * c.Radius, s = (dx * dx + dz * dz) / r2;
            if (s >= Outer * Outer) continue;
            Profile(c, s, out float h, out float dhds);
            dh += h;
            gx += dhds * 2 * dx / r2;
            gz += dhds * 2 * dz / r2;
            any = true;
        }
        if (!any) return false;
        if (dh < Lowest) { dh = Lowest; gx = gz = 0; }
        else if (dh > Highest) { dh = Highest; gx = gz = 0; }
        return true;
    }

    /// <summary>
    /// One crater's height at s = (distance / radius)², and its derivative by s. Inside the lip a bowl, 0.5·s·(3 − s²) of the way
    /// from the floor up to the rim (round at the bottom, level at the lip); outside it the rim falls away smoothly to nothing at
    /// <see cref="Outer"/> radii.
    /// </summary>
    public static void Profile(in Crater c, float s, out float h, out float dhds)
    {
        if (s < 1)
        {
            float span = c.Depth + c.Rim;
            h = -c.Depth + span * 0.5f * s * (3 - s * s);
            dhds = span * 1.5f * (1 - s * s);
            return;
        }
        const float width = Outer * Outer - 1;
        float u = (s - 1) / width;
        if (u >= 1) { h = 0; dhds = 0; return; }
        h = c.Rim * (1 - u * u * (3 - 2 * u));
        dhds = -c.Rim * 6 * u * (1 - u) / width;
    }

    /// <summary>A normal turned by the craters' slope (gx, gz): the ground's gradient and the craters' add.</summary>
    public static System.Numerics.Vector3 Tilt(System.Numerics.Vector3 n, float gx, float gz)
    {
        float ny = n.Y > 1e-4f ? n.Y : 1e-4f;
        float x = n.X / ny - gx, z = n.Z / ny - gz;
        float inv = 1f / MathF.Sqrt(x * x + z * z + 1);
        return new System.Numerics.Vector3(x * inv, inv, z * inv);
    }

    internal static void AuditFields(SaveAudit a) =>
        a.For<Craters>().Saved(nameof(_stamps), nameof(Made)).Derived("moves on with each change and load (the drawing redraws)", nameof(Version));

    internal void Save(SaveWriter w)
    {
        w.Int(Made);
        w.VarU((ulong)_stamps.Length);
        foreach (var c in _stamps) { w.F32(c.X); w.F32(c.Z); w.F32(c.Radius); w.F32(c.Depth); w.F32(c.Rim); w.Int(c.Serial); }
    }

    internal void Load(SaveReader r)
    {
        Made = r.Int();
        var s = new Crater[r.Count()];
        for (int i = 0; i < s.Length; i++) s[i] = new Crater(r.F32(), r.F32(), r.F32(), r.F32(), r.F32(), r.Int());
        _stamps = s;
        Version++;
    }
}
