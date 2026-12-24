using Godot;
using I76.Game.Sim;

namespace I76.Game.World;

/// <summary>
/// Falling snow on the maps whose ground is snow (<see cref="I76.Formats.Festive.Christmas.IsSnowGround"/>) while the Christmas extras are out for this player
/// (docs/hidden-content.md §7), in single player's missions too. The picture's alone. One mesh of quads the shaders place
/// (snowfall.gdshader, snowfall_1997.gdshader) from the eye's place in the world, so the flakes stand in the falling air: the car drives
/// through them, and the floating origin's shifts do not move them. Nothing is worked out on the processor but a few numbers a frame.
/// </summary>
public partial class Snowfall : MultiMeshInstance3D
{
    public required Func<System.Numerics.Vector3> Origin { get; init; }
    public required Func<bool> Modern { get; init; }
    /// <summary>The structures that may stand over the eye.</summary>
    public I76.Sim.Collision.StaticWorld? Statics { get; init; }
    /// <summary>The mission's light, 0.25 at night to 1 by day.</summary>
    public float SceneLight { get; init; } = 1f;

    private const float Near = 26f, Far = 72f;
    /// <summary>The flakes: the modern look's, with the tyre dust (the particles' own setting) off, and the 1997 look's.</summary>
    private const int Full = 16000, Few = 5000, Old = 2600;
    /// <summary>The air's speed, metres a second, in Godot's axes: a light wind and the fall.</summary>
    private static readonly Vector3 Air = new(0.9f, -1.35f, 0.5f);

    private ShaderMaterial _modern = null!, _old = null!;
    private Double3 _was;
    private Vector3 _speed;
    private double _clock, _roofDue;
    private float _cover;
    private bool _covered, _started;

    private readonly record struct Double3(double X, double Y, double Z);

    public override void _Ready()
    {
        ProcessPriority = 900;      // after the cameras are placed for the frame
        CastShadow = ShadowCastingSetting.Off;
        var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseCustomData = true, Mesh = new QuadMesh { Size = Vector2.One }, InstanceCount = Full };
        var rng = new RandomNumberGenerator { Seed = 1224 };
        // 12 floats of transform and 4 of the flake's own, all in one go
        var data = new float[Full * 16];
        for (int i = 0; i < Full; i++)
        {
            data[i * 16] = data[i * 16 + 5] = data[i * 16 + 10] = 1;
            for (int k = 0; k < 4; k++) data[i * 16 + 12 + k] = rng.Randf();
        }
        mm.Buffer = data;
        Multimesh = mm;
        CustomAabb = new Aabb(new Vector3(-1e5f, -1e5f, -1e5f), new Vector3(2e5f, 2e5f, 2e5f));
        _modern = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/snowfall.gdshader") };
        _old = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/snowfall_1997.gdshader") };
        foreach (var m in new[] { _modern, _old }) { m.SetShaderParameter("box", new Vector2(Near, Far)); m.SetShaderParameter("scene_light", SceneLight); }
        _modern.SetShaderParameter("air", Air);
        GD.Print($"snowfall: {Full} flakes, light {SceneLight:0.00}");
    }

    public override void _Process(double delta)
    {
        if (GetViewport()?.GetCamera3D() is not { } cam) return;
        bool modern = Modern();
        var mat = modern ? _modern : _old;
        if (MaterialOverride != mat) MaterialOverride = mat;
        int n = !modern ? Old : TyreDust.Enabled ? Full : Few;
        if (Multimesh.VisibleInstanceCount != n) Multimesh.VisibleInstanceCount = n;

        // the eye in the world: the origin's own numbers with the camera's, in doubles, so that a shift of one into the other changes nothing
        var o = Origin();
        var p = cam.GlobalPosition;
        var at = new Double3(p.X + (double)o.X, p.Y + (double)o.Y, p.Z - (double)o.Z);
        var step = new Vector3((float)(at.X - _was.X), (float)(at.Y - _was.Y), (float)(at.Z - _was.Z));
        _was = at;
        // its speed past the flakes; a cut to another camera is no speed
        if (delta > 1e-5) _speed = !_started || step.Length() > 120 * delta + 1 ? Vector3.Zero : _speed.Lerp(step / (float)delta, 0.5f);
        _started = true;
        if (!GetTree().Paused) _clock += delta;
        if ((_roofDue -= delta) <= 0) { _roofDue = 0.2; _covered = Roofed(at); }
        _cover = Mathf.MoveToward(_cover, _covered ? 1 : 0, (float)delta * 4);

        static float Mod(double a, double b) => (float)(a - Math.Floor(a / b) * b);
        Vector3 In(double b) => new(Mod(at.X, b), Mod(at.Y, b), Mod(at.Z, b));
        mat.SetShaderParameter("eye", p);
        mat.SetShaderParameter("eye_near", In(Near));
        mat.SetShaderParameter("blown", Air * (float)_clock);
        mat.SetShaderParameter("clock", (float)_clock);
        mat.SetShaderParameter("cover", _cover);
        float height = Mathf.Max(1, GetViewport().GetVisibleRect().Size.Y);
        // the 1997 look's flake is a pixel of the original's 480 lines
        mat.SetShaderParameter("pixel", 2 * Mathf.Tan(Mathf.DegToRad(cam.Fov) / 2) / (modern ? height : Mathf.Min(height, 480f)));
        if (!modern) return;
        mat.SetShaderParameter("eye_far", In(Far));
        mat.SetShaderParameter("eye_speed", _speed);
    }

    /// <summary>Whether a structure (a bridge, a tunnel, a gas station's canopy) is over the eye, within 25 m.</summary>
    private bool Roofed(Double3 eye)
    {
        if (Statics is null) return false;
        var p = new System.Numerics.Vector3((float)eye.X, (float)eye.Y, (float)-eye.Z);
        var up = new System.Numerics.Vector3(0, 25, 0);
        foreach (var s in Statics.Objects)
        {
            float dx = s.Centre.X - p.X, dz = s.Centre.Z - p.Z;
            if (s.Destroyed || s.Polys.Count == 0 || dx * dx + dz * dz > s.Radius * s.Radius) continue;
            if (I76.Sim.Collision.StaticWorld.RayMesh(s.Polys, p, up, 1f) is { Hit: not null, T: <= 1f }) return true;
        }
        return false;
    }
}
