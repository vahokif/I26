using System.Runtime.CompilerServices;

namespace I76.Game.Tests;

/// <summary>The suite tests the rebuilt fire and smoke's rules: Fire &amp; Smoke is at Rebuilt for every test (what Original draws is tested by its own functions, FireSmokeOriginalTests).</summary>
internal static class FireSmokeOn
{
    [ModuleInitializer]
    internal static void Init() => I76.Game.Sim.FireSmoke.Setting = true;
}
