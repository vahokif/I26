using Godot;

namespace I76.Game.Sim;

/// <summary>A burning car's modern flames (the wreck fire's tongues and embers over its body) and their light; freed once out.</summary>
public partial class CarBurnFx : Node3D
{
    private GpuParticles3D _flames = null!, _embers = null!;
    private OmniLight3D _light = null!;
    private double _t;
    private float _level;
    private bool _out;

    public static CarBurnFx Make(CarNode car)
    {
        WreckFire.Shared.Init();
        var b = car.BodyBounds;
        var fx = new CarBurnFx { Name = "NapalmBurn", Position = b.GetCenter() + Vector3.Up * (b.Size.Y * 0.2f) };
        var box = new Vector3(Mathf.Clamp(b.Size.X, 1f, 4f) * 0.3f, 0.15f, Mathf.Clamp(b.Size.Z, 2f, 12f) * 0.3f);
        fx._flames = fx.Emitter(WreckFire.Shared.FlameProc, WreckFire.Shared.FlameMesh, 22, 0.7, box);
        fx._embers = fx.Emitter(WreckFire.Shared.EmberProc, WreckFire.Shared.EmberMesh, 10, 1.4, box);
        fx._light = new OmniLight3D { LightColor = new Color(1f, 0.45f, 0.18f), OmniRange = 7f, OmniAttenuation = 1.4f, ShadowEnabled = false, Position = Vector3.Up * 0.5f };
        fx.AddChild(fx._light);
        return fx;
    }

    private GpuParticles3D Emitter(ParticleProcessMaterial proc, Mesh mesh, int amount, double life, Vector3 box)
    {
        var own = (ParticleProcessMaterial)proc.Duplicate();
        own.EmissionBoxExtents = box;
        var p = new GpuParticles3D
        {
            ProcessMaterial = own, DrawPass1 = mesh, Amount = amount, Lifetime = life, LocalCoords = false,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, VisibilityAabb = new Aabb(new Vector3(-8, -3, -8), new Vector3(16, 20, 16)), Emitting = false,
        };
        GC.KeepAlive(own);   // held past the call that hands it over (see MeshArrays)
        AddChild(p);
        return p;
    }

    /// <summary>How strongly it burns (0: not drawn, the 1997 look's or out).</summary>
    public void Set(float level) { _level = level; _out = false; }

    /// <summary>The burn is over: it dies down and is freed when the last flame has gone.</summary>
    public void Out() { _level = 0; _out = true; _t = 0; }

    public override void _Process(double delta)
    {
        _t += delta;
        _flames.Emitting = _level > 0.02f;
        _flames.AmountRatio = Mathf.Max(_level, 0.2f);
        _flames.SetInstanceShaderParameter("level", _level);
        _embers.Emitting = _level > 0.15f;
        float flick = 0.75f + 0.15f * Mathf.Sin((float)Time.GetTicksMsec() * 0.013f) + 0.1f * Mathf.Sin((float)Time.GetTicksMsec() * 0.0071f);
        _light.LightEnergy = 2.4f * _level * flick;
        _light.Visible = _level > 0.02f;
        if (_out && _t > _embers.Lifetime + 0.2) QueueFree();
    }
}
