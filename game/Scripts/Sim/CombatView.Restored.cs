using Godot;
using I76.Formats.Bwd2;
using I76.Sim.Weapons;

namespace I76.Game.Sim;

/// <summary>
/// The port's restored cut weapons in the views (docs/hidden-content.md §6): the Devolver's fire pitched down and its cylinder's
/// reload clunk, and the cars the Unhappiness Delivery System set burning: the original's xflht1 bursts licking over the car
/// in the 1997 look, the wreck fire's flames and embers on it in the modern one. Purely visual.
/// </summary>
public partial class CombatView
{
    /// <summary>The Devolver's heavy shot: the 30mm's sample pitched down; the napalm's hiss a little lower than the hose's.</summary>
    public static float FirePitch(GizmoDef d) => RestoredWeapons.IsDevolver(d) ? 0.72f : RestoredWeapons.IsUds(d) ? 0.85f : 1f;

    /// <summary>The cylinder swung home: the gear lever's clunk, pitched down.</summary>
    private const string ClunkSound = "vshif1a.wav";

    private readonly Dictionary<Weapon, int> _cylinders = [];
    private readonly Dictionary<I76.Sim.Vehicles.Vehicle, (Node3D Fx, double Next)> _burning = [];
    private readonly List<I76.Sim.Vehicles.Vehicle> _burnGone = [];

    private void RestoredFrame(bool modern)
    {
        Cylinders();
        Burning(modern);
    }

    /// <summary>A Devolver whose cylinder was empty and is full again (its reload over) clunks, on its car.</summary>
    private void Cylinders()
    {
        foreach (var v in Combat.World.Vehicles)
        {
            if (v.Armory is not { } a) continue;
            foreach (var w in a.Weapons)
            {
                if (!RestoredWeapons.IsDevolver(w.Def)) continue;
                int n = Combat.CylinderRounds(w);
                if (_cylinders.TryGetValue(w, out int was) && was == 0 && n > 0) Clunk(v);
                _cylinders[w] = n;
            }
        }
    }

    private void Clunk(I76.Sim.Vehicles.Vehicle v)
    {
        if (Audio is null || Audio.Get(ClunkSound) is not { } s) return;
        var p = Voice3D.OneShot(s, ClunkSound, Audio.Limits(ClunkSound));
        p.BasePitch = 0.8f;
        if (CarOf?.Invoke(v) is { } car) car.AddChild(p);
        else { p.Position = G(v.Pos.ToVector3()); AddChild(p); }
        p.Start();
    }

    /// <summary>
    /// Each burning car (Combat.Burns, a network client's from the snapshot): in the 1997 look an xflht1 burst every 0.1 s at a
    /// point over its body, riding on it; in the modern look the wreck fire's tongues and embers on its body and a warm light,
    /// dying down over its last second.
    /// </summary>
    private void Burning(bool modern)
    {
        foreach (var b in Combat.Burns)
        {
            if (CarOf?.Invoke(b.Car) is not CarNode car || !car.IsInsideTree()) continue;
            if (!_burning.TryGetValue(b.Car, out var st) || !IsInstanceValid(st.Fx))
            {
                st = (CarBurnFx.Make(car), 0);
                car.AddChild(st.Fx);
            }
            float level = Mathf.Clamp(b.Left, 0f, 1f);
            ((CarBurnFx)st.Fx).Set(modern ? level : 0f);
            if (!modern && _t >= st.Next && Combat.Effects("xflht1.xdf") is { } e && Sprites?.Get(e) is { } look)
            {
                var box = car.BodyBounds;
                var at = box.Position + new Vector3(GD.Randf() * box.Size.X, box.Size.Y * (0.5f + 0.5f * GD.Randf()), GD.Randf() * box.Size.Z);
                Animate(look, default, car, Coords.ToGame(at));
                st.Next = _t + 0.1;
            }
            _burning[b.Car] = st;
        }
        _burnGone.Clear();
        foreach (var (v, st) in _burning)
            if (!Combat.Burns.Exists(b => b.Car == v))
            {
                if (IsInstanceValid(st.Fx)) ((CarBurnFx)st.Fx).Out();
                _burnGone.Add(v);
            }
        foreach (var v in _burnGone) _burning.Remove(v);
    }
}
