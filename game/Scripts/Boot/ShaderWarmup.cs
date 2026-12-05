using Godot;
using I76.Formats.Vfs;

namespace I76.Game.Boot;

/// <summary>
/// The renderer's pipelines made once, at the first start, under the boot screen's "PLEASE STAND BY". On an empty shader cache (a
/// new install, a driver update, another graphics card, a setting that changes how the 3D view is drawn) the first mission's first
/// frames compile some 250 render pipelines: 6-7 s of the loading card on a Radeon 890M (RADV), about 60 s of the processor's time
/// on worker threads, and the main menu's garage and the first frames of play stop for 1.5 s and 0.5 s more. Godot keeps what
/// it compiled (user://shader_cache, user://vulkan) and the driver keeps its own; what one mission compiles covers the others.
/// So at a start whose <see cref="Key"/> has not been warmed yet, Main builds the melee arena <see cref="Arena"/> behind the boot
/// screen, rehearses its effects as a mission's load does, lets it run for a moment in the cockpit and the chase view (firing,
/// driving) until no new pipeline is asked for, then drops it and goes on to the start-up movies and the menu. The key is written
/// when it is done; a warm-up that did not finish is not tried again for the same key, so a crash in it cannot repeat every start.
/// I76_SHADER_WARMUP=0 never warms, =1 always does (also under --screenshot, which otherwise never does).
/// </summary>
public static class ShaderWarmup
{
    private const string Path = "user://shader_warmup.cfg";
    /// <summary>The arena warmed in: a small melee map of the base game (its build is about a second once its terrain is cached).</summary>
    public const string Arena = "m01";

    private static string? Env => System.Environment.GetEnvironmentVariable("I76_SHADER_WARMUP");

    /// <summary>
    /// What the cached pipelines depend on: the engine and the game's shaders (<see cref="ShaderSum"/>: not the game's version, so an
    /// update that leaves them alone warms nothing; the materials made in code that one changes are made behind the loading card as
    /// before), the renderer, the graphics card and its driver (the
    /// driver's pipeline cache id changes with every driver build), the look, and the settings that change which shaders and render
    /// targets the 3D view is drawn with.
    /// </summary>
    public static string Key(bool look1997)
    {
        var s = I76.Game.Shell.ShellSettings.Load();
        string uuid = "";
        try { uuid = RenderingServer.GetRenderingDevice()?.GetDevicePipelineCacheUuid() ?? ""; } catch (System.Exception) { }
        var parts = new object[]
        {
            ShaderSum(), RenderingServer.GetCurrentRenderingMethod(), RenderingServer.GetCurrentRenderingDriverName(),
            RenderingServer.GetVideoAdapterName(), RenderingServer.GetVideoAdapterVendor(), RenderingServer.GetVideoAdapterApiVersion(),
            string.Join(".", OS.GetVideoAdapterDriverInfo()), uuid,
            look1997 ? "1997" : "modern", System.Convert.ToHexString(s.Graphics), s.SoftwareRenderer, s.PaletteGrade, s.CrashBlur, s.MotionBlur,
            s.Clouds, s.SmoothTerrain, s.Vegetation, s.CloudShadows, s.TyreDust, s.Dash3D, s.RenderScale, s.HdTextures, s.LampHalo,
        };
        return string.Join("|", parts);
    }

    /// <summary>The engine's build and a hash of the game's shader files (res://Shaders), or the game's version if they cannot be read.</summary>
    private static string ShaderSum()
    {
        try
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            foreach (var file in DirAccess.GetFilesAt("res://Shaders").Order(System.StringComparer.Ordinal))
            {
                var name = System.Text.Encoding.UTF8.GetBytes(file);
                sha.TransformBlock(name, 0, name.Length, null, 0);
                var bytes = Godot.FileAccess.GetFileAsBytes("res://Shaders/" + file);
                sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
            }
            sha.TransformFinalBlock([], 0, 0);
            return $"{Engine.GetVersionInfo()["string"]} {System.Convert.ToHexString(sha.Hash!)[..16]}";
        }
        catch (System.Exception) { return BuildInfo.Version; }
    }

    /// <summary>Whether this start warms the pipelines first: its key not warmed, and not tried and left unfinished.</summary>
    public static bool Due(bool look1997, bool capture)
    {
        if (Env == "0" || _t0 != 0) return false;   // (once a run)
        if (Env == "1") return true;
        if (capture) return false;
        var cfg = Read();
        string key = Key(look1997);
        return (string)cfg.GetValue("warmup", "done", "") != key && (string)cfg.GetValue("warmup", "tried", "") != key;
    }

    /// <summary>The arena's mission file in this install, or null (then no warm-up).</summary>
    public static string? ArenaIn(GameInstall install) => install.FindMission(Arena) is not null ? Arena : null;

    private static long _t0;
    private static string _key = "";

    /// <summary>The warm-up starts: noted as tried, so that one that never finishes is not started again for this key.</summary>
    public static void Begin(bool look1997)
    {
        _t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        _key = Key(look1997);
        var cfg = Read();
        cfg.SetValue("warmup", "tried", _key);
        cfg.Save(Path);
        GD.Print("shader warm-up: started (the pipelines for this graphics card, driver and settings are not made yet)");
    }

    /// <summary>The warm-up is over: its key written, and how long it took (seconds) logged and kept.</summary>
    public static void Done(int pipelines)
    {
        double s = (System.Diagnostics.Stopwatch.GetTimestamp() - _t0) / (double)System.Diagnostics.Stopwatch.Frequency;
        var cfg = Read();
        cfg.SetValue("warmup", "done", _key);
        cfg.SetValue("warmup", "seconds", System.Math.Round(s, 2));
        cfg.Save(Path);
        GD.Print($"shader warm-up: done in {s * 1000:0} ms, {pipelines} pipelines asked for");
    }

    /// <summary>The render pipelines asked for so far, of every kind (made, or found in the caches).</summary>
    public static long Pipelines() =>
        (long)RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.PipelineCompilationsCanvas)
        + (long)RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.PipelineCompilationsMesh)
        + (long)RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.PipelineCompilationsSurface)
        + (long)RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.PipelineCompilationsDraw)
        + (long)RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.PipelineCompilationsSpecialization);

    private static ConfigFile Read()
    {
        var cfg = new ConfigFile();
        cfg.Load(Path);
        return cfg;
    }
}
