using Godot;
using I76.Formats.Festive;

namespace I76.Game.Sim;

/// <summary>
/// The Christmas sleigh's reindeer (docs/hidden-content.md §7): each body and leg a node of its own at its joint, trotting as the sleigh
/// moves and galloping as it hurries, and the leader's nose alight. The picture's alone: the simulation has wheels under the sleigh. The team is
/// seen from the driver's seat too (it is no part of the cockpit); a wreck has none.
/// </summary>
public partial class CarNode
{
    private sealed record TeamNode(MeshInstance3D Node, int Deer, int Leg, Vector3 At);
    private readonly List<TeamNode> _team = [];
    private Node3D? _nose;
    private float _gait, _stride;

    /// <summary>The team's parts by the model's: a mesh about each one's joint.</summary>
    public static List<(int Deer, int Leg, Mesh Mesh, System.Numerics.Vector3 At)> TeamMeshes(Assets.MeshBuilder meshes, I76.Formats.Assembly.AssembledModel m)
    {
        var o = new List<(int, int, Mesh, System.Numerics.Vector3)>();
        if (!m.Runners) return o;
        foreach (var part in m.Parts)
            if (Christmas.TeamPart(part.NodeName) is var (deer, leg) && meshes.Build(m, wheels: false, include: p => ReferenceEquals(p, part), origin: part.ToModel.T) is { } mesh)
                o.Add((deer, leg, mesh, part.ToModel.T));
        return o;
    }

    public void AddTeam(IReadOnlyList<(int Deer, int Leg, Mesh Mesh, System.Numerics.Vector3 At)> team)
    {
        if (team.Count == 0) return;
        foreach (var (deer, leg, mesh, at) in team)
        {
            var n = new MeshInstance3D { Mesh = mesh, Name = $"Team{deer}_{leg}", Position = Coords.ToGodot(at) };
            AddChild(n);
            _team.Add(new TeamNode(n, deer, leg, n.Position));
        }
        // the nose's glow: a bright red ball just over the painted one and, in the modern look, its light on what is near
        var lead = _team.FirstOrDefault(t => t is { Deer: 0, Leg: < 0 });
        if (lead is null) return;
        _nose = new Node3D { Name = "Nose", Position = Coords.ToGodot(Christmas.Nose) - lead.At };
        _nose.AddChild(new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.066f, Height = 0.132f, RadialSegments = 12, Rings = 6 }, MaterialOverride = NoseGlow, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
        _nose.AddChild(new OmniLight3D { Name = "Light", LightColor = new Color(1f, 0.12f, 0.06f), LightEnergy = 1.1f, OmniRange = 2.6f, ShadowEnabled = false, Position = new Vector3(0, 0.05f, -0.16f), DistanceFadeEnabled = true, DistanceFadeBegin = 60, DistanceFadeLength = 20 });
        lead.Node.AddChild(_nose);
    }

    private static readonly StandardMaterial3D NoseGlow = new()
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(1f, 0.10f, 0.06f), EmissionEnabled = true, Emission = new Color(1f, 0.06f, 0.03f), EmissionEnergyMultiplier = 2.2f,
    };

    /// <summary>Moves the team: <paramref name="speed"/> m/s along the nose, signed; flying (Reindeer Dust) it gallops on the air however slow.</summary>
    private void TrotTeam(float speed, float dt, bool flying)
    {
        if (_team.Count == 0) return;
        if (flying) speed = MathF.Max(speed, 15f);
        bool shown = !Wrecked;
        // the legs take their stride up to a gallop's cadence; faster than that only the ground goes by quicker
        float pace = MathF.Abs(speed), gallop = Mathf.Clamp((pace - 9f) / 6f, 0f, 1f);
        _stride = Mathf.Lerp(_stride, pace < 0.3f ? 0f : Mathf.Clamp(0.22f + pace * 0.035f, 0f, 0.62f), 1f - MathF.Exp(-dt * 8f));
        _gait = (_gait + MathF.Sign(speed) * Mathf.Clamp(pace / 1.9f, 0f, 2.9f) * dt) % 1f;
        foreach (var t in _team)
        {
            t.Node.Visible = shown;
            if (!shown || t.Deer < 0) continue;
            float phase = _gait + t.Deer * 0.29f;
            if (t.Leg < 0)
            {
                float bob = MathF.Sin(Mathf.Tau * phase * (gallop > 0.5f ? 1f : 2f)) * _stride * Mathf.Lerp(0.035f, 0.10f, gallop);
                t.Node.Position = t.At + new Vector3(0, bob, 0);
                t.Node.Rotation = new Vector3(MathF.Cos(Mathf.Tau * phase) * _stride * 0.10f * gallop, 0, 0);
                continue;
            }
            // a trot moves the diagonal pairs together; a gallop the front pair, then the back one
            float trot = t.Leg is 0 or 3 ? 0f : 0.5f, run = t.Leg < 2 ? t.Leg * 0.10f : 0.5f + (t.Leg - 2) * 0.10f;
            float a = Mathf.Tau * (phase + Mathf.Lerp(trot, run, gallop));
            t.Node.Rotation = new Vector3(MathF.Sin(a) * _stride, 0, 0);
            t.Node.Position = t.At + new Vector3(0, MathF.Max(0, MathF.Cos(a)) * _stride * 0.12f, 0);
        }
        if (_nose?.GetNodeOrNull<OmniLight3D>("Light") is { } l) l.Visible = shown && Modern;
    }
}
