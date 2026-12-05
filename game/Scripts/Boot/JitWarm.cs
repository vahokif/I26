using System.Reflection;
using System.Runtime.CompilerServices;

namespace I76.Game.Boot;

/// <summary>
/// The game's own code compiled ahead of its first call, on worker threads (a mission loading under its briefing): the first run of
/// a view, the first tick of the simulation and the first frame of each effect were each tens to hundreds of milliseconds of the
/// JIT on the main thread, a stall of the movie. <see cref="RuntimeHelpers.PrepareMethod(RuntimeMethodHandle)"/> compiles a method
/// without running it (nor its type's static constructor); generic and abstract methods are left to their first call.
/// </summary>
public static class JitWarm
{
    private static int _done;

    /// <summary>I76_JIT_WARM=0: nothing compiled ahead (to measure what it saves, or what ReadyToRun code leaves to it).</summary>
    private static readonly bool Off = System.Environment.GetEnvironmentVariable("I76_JIT_WARM") == "0";

    /// <summary>
    /// <see cref="Prepare"/> of the game's, the simulation's and the formats' assemblies on a worker thread, once a run (a load behind the
    /// card as under a briefing: the first shot, hit and death of a mission were each 10-17 ms of the JIT on the main thread). <paramref name="what"/>
    /// names the load in the log line.
    /// </summary>
    public static void Start(string what) => System.Threading.Tasks.Task.Run(() =>
    {
        if (Off) return;
        // an export compiled ahead (I26ReadyToRun) runs this too: a method with ReadyToRun code is only bound to it here, cheaply, and
        // what crossgen2 left out (code it could not compile ahead) is compiled now rather than in the first shot's frame
        bool r2r = ReadyToRun(typeof(Main).Assembly);
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        long jit0 = System.Runtime.JitInfo.GetCompiledMethodCount();
        int n = Prepare(typeof(Main).Assembly, typeof(I76.Sim.Session.SimSession).Assembly, typeof(I76.Formats.Assembly.MissionWorld).Assembly);
        if (n > 0) Godot.GD.Print($"{what}: {n} methods prepared in {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms{(r2r ? " (ReadyToRun build)" : "")}, the JIT compiled {System.Runtime.JitInfo.GetCompiledMethodCount() - jit0} meanwhile");
    });

    /// <summary>Whether the assembly carries code compiled ahead (a ReadyToRun image); false where that cannot be told (loaded from memory).</summary>
    public static bool ReadyToRun(Assembly a)
    {
        try
        {
            if (string.IsNullOrEmpty(a.Location)) return false;
            using var s = System.IO.File.OpenRead(a.Location);
            using var pe = new System.Reflection.PortableExecutable.PEReader(s);
            return pe.PEHeaders.CorHeader is { ManagedNativeHeaderDirectory.Size: > 0 };
        }
        catch (System.Exception) { return false; }
    }

    /// <summary>Every method of these assemblies' types compiled, once a run (the second call does nothing); the count compiled.</summary>
    public static int Prepare(params Assembly[] assemblies)
    {
        if (System.Threading.Interlocked.Exchange(ref _done, 1) == 1) return 0;
        var methods = new List<RuntimeMethodHandle>();
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var asm in assemblies)
        {
            System.Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types.OfType<System.Type>().ToArray(); }
            foreach (var t in types)
            {
                if (t.ContainsGenericParameters) continue;
                MethodBase[] ms;
                try { ms = [.. t.GetMethods(all), .. t.GetConstructors(all)]; } catch { continue; }
                foreach (var m in ms)
                    if (!m.IsAbstract && !m.ContainsGenericParameters && m.GetMethodBody() is not null && m is not ConstructorInfo { IsStatic: true }) methods.Add(m.MethodHandle);
            }
        }
        int n = 0;
        System.Threading.Tasks.Parallel.ForEach(methods, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = System.Math.Max(1, System.Environment.ProcessorCount / 4) }, h =>
        {
            try { RuntimeHelpers.PrepareMethod(h); System.Threading.Interlocked.Increment(ref n); } catch { }
        });
        return n;
    }
}
