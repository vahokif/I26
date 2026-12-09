using Godot;

namespace I76.Game.Sim;

/// <summary>
/// I76_SMOKE_AUDIT=1: a line for every smoke laid somewhere its source is not. The smokes that lay puffs along a path (a rocket's trail,
/// a damaged car's stream) say when one frame's path is longer than its source can go in a frame (a jump: the puffs are strung
/// along it); every world-space particle system (wreck flames and embers, fire drops, tyre dust, bursts) says when it moved further than
/// that in a frame while it had particles, and every rebase of the origin is listed with the world-space systems then alive.
/// </summary>
public partial class SmokeAudit : Node
{
    public static readonly bool On = System.Environment.GetEnvironmentVariable("I76_SMOKE_AUDIT") == "1";

    /// <summary>Metres a source may move in a frame before its smoke's path is a jump.</summary>
    public const float Jump = 40f;

    public static void Log(string what) => GD.Print($"smoke audit: frame {Engine.GetProcessFrames()} {what}");

    public required Func<System.Numerics.Vector3> Origin { get; init; }
    private readonly Dictionary<GpuParticles3D, System.Numerics.Vector3> _last = [];
    private readonly List<GpuParticles3D> _gone = [];
    private System.Numerics.Vector3 _origin;

    public override void _Ready()
    {
        ProcessPriority = 2000;   // after the views have placed their emitters
        ProcessMode = ProcessModeEnum.Always;
        _origin = Origin();
        GetTree().NodeAdded += Added;
    }

    public override void _ExitTree() => GetTree().NodeAdded -= Added;

    private void Added(Node n) { if (n is GpuParticles3D { LocalCoords: false } p) _last[p] = new(float.NaN); }

    private static string F(System.Numerics.Vector3 v) => FormattableString.Invariant($"{v.X:0.0},{v.Y:0.0},{v.Z:0.0}");

    public override void _Process(double delta)
    {
        var o = Origin();
        if (o != _origin)
        {
            int alive = 0;
            foreach (var p in _last.Keys) if (IsInstanceValid(p) && p.IsInsideTree() && p.Visible) alive++;
            Log($"origin rebased {F(_origin)} -> {F(o)}; {alive} world-space particle systems alive");
            _origin = o;
        }
        _gone.Clear();
        foreach (var (p, was) in _last)
        {
            if (!IsInstanceValid(p) || !p.IsInsideTree()) { _gone.Add(p); continue; }
            var g = Coords.ToGame(p.GlobalPosition) + o;
            if (!float.IsNaN(was.X) && System.Numerics.Vector3.Distance(g, was) > Jump && p.Visible && p.IsVisibleInTree())
                Log($"particles {p.GetPath()} moved {System.Numerics.Vector3.Distance(g, was):0} m in a frame ({F(was)} -> {F(g)}), emitting {p.Emitting}");
            _last[p] = g;
        }
        foreach (var p in _gone) _last.Remove(p);
        _last.TrimExcess();
    }
}
