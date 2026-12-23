using Godot;
using I76.Formats.Festive;
using I76.Sim.Weapons;

namespace I76.Game.Sim;

/// <summary>The Christmas weapons in the views (docs/hidden-content.md §7): the wrappings of the presents lying about, the snowball's flakes, and the bursts of both.</summary>
public partial class CombatView
{
    private ChristmasFx? _xmas;
    private System.Numerics.Vector3 _xmasOrigin, _snowDir;
    private Mesh?[]? _gifts;

    private ChristmasFx Xmas
    {
        get
        {
            if (_xmas is not null) return _xmas;
            _xmasOrigin = Origin();
            AddChild(_xmas = new ChristmasFx { Name = "Christmas", GroundAt = DrawnY, SceneLight = SceneLight, Modern = IsModern });
            return _xmas;
        }
    }

    /// <summary>A present's box, its wrapping by the round's number in a network game (so every player sees the same), else by turns; null for any other round.</summary>
    private Mesh? GiftOf(Round r)
    {
        if (!Christmas.IsPresent(r.Def)) return null;
        _gifts ??= [.. Enumerable.Range(1, Christmas.Gifts).Select(n => ModelMesh($"JYGIFT{n}", new System.Numerics.Vector3(0, r.Def.OrdnanceGeometry is [var g, ..] ? g.Transform.Translation[1] : 0, 0)))];
        if (!_wrapping.TryGetValue(r, out int w)) _wrapping.Add(r, w = (r.NetId != 0 ? r.NetId : _nextGift++) % Christmas.Gifts);
        return _gifts[w];
    }

    private readonly Dictionary<Round, int> _wrapping = [];
    private int _nextGift;

    private Mesh? ModelMesh(string name, System.Numerics.Vector3 at)
    {
        if (Builder?.Assembler?.Geo(name) is not { } geo || Builder.Meshes is not { } meshes) return null;
        var model = new I76.Formats.Assembly.AssembledModel { Definition = name, Kind = "sdf" };
        model.Parts.Add(new I76.Formats.Assembly.ModelPart(name, geo, I76.Formats.Assembly.Affine.Identity with { T = at }));
        return meshes.Build(model);
    }

    /// <summary>A snowball in flight sheds a few flakes; true when the round is one (it leaves no tracer or trail of smoke).</summary>
    private bool SnowballFrame(Round r, Vector3 head)
    {
        if (!Christmas.IsSnowball(r.Def)) return false;
        if (GD.Randf() < 0.6f) Xmas.Shed(head);
        return true;
    }

    private void ChristmasBurst(Explosion x)
    {
        var at = G(x.At);
        if (x.Effect.File.Equals(Christmas.SnowPuff, StringComparison.OrdinalIgnoreCase)) { Xmas.Puff(at, Coords.ToGodot(_snowDir)); return; }
        Xmas.Burst(at);
        // under the paper, a small bang, as it throws the car as a mine does: the mine's own sprites at half size in the 1997 look, a flash in the modern
        if (!IsModern && Combat.Effects("xmine1.xdf") is { } e && Sprites?.Get(e) is { } look) Animate(look with { Size = look.Size * 0.5f }, x.At);
        else Flash(x.At + new System.Numerics.Vector3(0, 0.3f, 0), 1.6f, 0.12);
    }

    private void ChristmasFrame(bool modern)
    {
        if (_wrapping.Count > 0)
            foreach (var r in _wrapping.Keys.Where(r => !Combat.Rounds.Contains(r) && !Combat.PredictedRounds.Contains(r)).ToList()) _wrapping.Remove(r);
        if (_xmas is null) return;
        _xmas.Modern = modern;
        var o = Origin();
        if (o != _xmasOrigin) _xmas.Shift(Coords.ToGodot(_xmasOrigin - o));
        _xmasOrigin = o;
    }
}
