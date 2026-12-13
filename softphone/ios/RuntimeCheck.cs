using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Tracing;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// What the runtime runs our code with, as the app sees it on the phone (PLAN.md's question
/// "what does the interpreter end up running"). On <c>net11.0-ios</c> CoreCLR runs ReadyToRun
/// code where the build precompiled a method and the interpreter for everything else; there's no
/// JIT on iOS, so each method the runtime "compiles" at run time is one it interprets. A listener
/// on the runtime's own events names each of them, with the thread that first ran it, and counts
/// the ReadyToRun methods first used; <see cref="Readings"/> logs both every 10 s.
/// </summary>
/// <remarks>
/// Needs <c>EventSourceSupport</c> on in the project (it's off by default on iOS). A method made
/// at run time (a <see cref="DynamicMethod"/>) can only be interpreted, so one is run at start as
/// a check that the events come at all: without it, an empty list would prove nothing.
/// NativeAOT precompiles everything and has no interpreter, so there's nothing to list there.
/// </remarks>
public static class RuntimeCheck
{
    private const string LibSystem = "/usr/lib/libSystem.dylib";

    [DllImport(LibSystem)]
    private static extern int pthread_threadid_np(IntPtr thread, out ulong id);

    [DllImport(LibSystem)]
    private static extern uint qos_class_self();

    private static readonly ConcurrentDictionary<ulong, string> s_threads = new();
    private static Listener? s_listener;
    private static long s_lastJitCount;

    /// <summary>
    /// The runtime the build chose (the <c>SoftphoneRuntime</c> build property), as a constant: an
    /// assembly attribute would do, but the iOS trimmer removes them.
    /// </summary>
#if SOFTPHONE_NATIVEAOT
    private const string s_built = "nativeaot";
#else
    private const string s_built = "coreclr";
#endif

    /// <summary>
    /// NativeAOT. Taken from the build, since what NativeAOT says of dynamic code follows the
    /// build's DynamicCodeSupport, which the iOS SDK leaves on.
    /// </summary>
    private static bool IsNativeAot => s_built == "nativeaot";

    /// <summary>CoreCLR or NativeAOT, for the screen.</summary>
    public static string Short => IsNativeAot ? "NativeAOT" : "CoreCLR";

    /// <summary>The runtime the build chose and what the runtime itself says.</summary>
    public static string Describe()
    {
        string detected = IsNativeAot ? "NativeAOT"
            : RuntimeFeature.IsDynamicCodeCompiled ? "CoreCLR with a JIT"
            : "CoreCLR, ReadyToRun and the interpreter";
        return $"runtime: {detected} (built as {s_built}), {RuntimeInformation.FrameworkDescription}, " +
            $"dynamic code {(RuntimeFeature.IsDynamicCodeSupported ? "supported" : "not supported")}";
    }

    /// <summary>Starts listening, and runs the check that the events come.</summary>
    public static void Start()
    {
        s_lastJitCount = JitInfo.GetCompiledMethodCount();
        AppLog.Write($"runtime: {s_lastJitCount} methods compiled at run time so far (JitInfo), before the listener");
        if (IsNativeAot || !RuntimeFeature.IsDynamicCodeSupported)
        {
            AppLog.Write("runtime: everything is precompiled (no interpreter), so there are no interpreted methods to list");
            return;
        }
        Listener listener;
        try
        {
            s_listener = listener = new Listener();
        }
        catch (Exception ex)
        {
            AppLog.Write($"runtime: can't listen for interpreted methods ({ex.GetType().Name}: {ex.Message})");
            return;
        }
        var check = new Thread(() =>
        {
            Thread.Sleep(2000);
            NoteThread("runtime check");
            long before = JitInfo.GetCompiledMethodCount();
            int seen = listener.Compiled;
            int result = RunDynamicMethod();
            Thread.Sleep(1000);
            int saw = listener.Compiled - seen;
            AppLog.Write($"runtime check: a method made at run time ran ({result}); the listener saw {saw} compiled, " +
                $"JitInfo {JitInfo.GetCompiledMethodCount() - before}{(saw == 0 ? ": no events, so the lists of interpreted methods can't be trusted" : "")}");
        }) { IsBackground = true, Name = "runtime check" };
        check.Start();
    }

    // x => x + 1, made at run time: the interpreter has to run it.
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only called when dynamic code is supported.")]
    private static int RunDynamicMethod()
    {
        try
        {
            var method = new DynamicMethod("RuntimeCheckProbe", typeof(int), [typeof(int)], typeof(RuntimeCheck).Module);
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ret);
            return ((Func<int, int>)method.CreateDelegate(typeof(Func<int, int>)))(41);
        }
        catch (Exception ex)
        {
            AppLog.Write($"runtime check: couldn't make a method ({ex.GetType().Name}: {ex.Message})");
            return -1;
        }
    }

    /// <summary>
    /// Names the current thread for the lists (thread pool threads are named from
    /// <see cref="ThreadCpu"/>'s samples), and logs the quality of service iOS gave it.
    /// </summary>
    public static void NoteThread(string name)
    {
        if (!OperatingSystem.IsIOS()) return;
        try
        {
            if (pthread_threadid_np(IntPtr.Zero, out var id) == 0) s_threads[id] = name;
            AppLog.Detail($"runtime: thread \"{name}\" runs at quality of service {Qos(qos_class_self())}");
        }
        catch (Exception ex)
        {
            AppLog.Detail($"runtime: can't note thread \"{name}\" ({ex.GetType().Name})");
        }
    }

    internal static string Qos(uint qos) => qos switch
    {
        0x21 => "user-interactive",
        0x19 => "user-initiated",
        0x15 => "default",
        0x11 => "utility",
        0x09 => "background",
        0x00 => "unspecified",
        _ => $"0x{qos:x}",
    };

    private static string ThreadName(long osThreadId)
    {
        ulong id = (ulong)osThreadId;
        if (s_threads.TryGetValue(id, out var name)) return name;
        if (ThreadCpu.Names.TryGetValue(id, out name)) return name;
        return $"thread {id}";
    }

    /// <summary>
    /// What the runtime compiled for the interpreter, and the ReadyToRun methods first used, since
    /// the last call; null if nothing happened. Called by <see cref="Readings"/> every 10 s.
    /// </summary>
    public static string? Flush()
    {
        long jit = JitInfo.GetCompiledMethodCount();
        long jitNew = jit - s_lastJitCount;
        s_lastJitCount = jit;
        var l = s_listener;
        if (l == null) return jitNew > 0 ? $"runtime: {jitNew} methods compiled at run time (JitInfo)" : null;

        var compiled = new List<(string Thread, string Method, string Note)>();
        while (l.Pending.TryDequeue(out var c)) compiled.Add(c);
        var precompiledHot = new List<string>();
        while (l.HotPrecompiled.TryDequeue(out var h)) precompiledHot.Add(h);
        int r2r = Interlocked.Exchange(ref l.PrecompiledSinceFlush, 0);
        if (compiled.Count == 0 && r2r == 0 && jitNew == 0) return null;

        var text = new System.Text.StringBuilder();
        text.Append($"runtime: {compiled.Count} methods compiled for the interpreter (JitInfo {jitNew}), {r2r} ReadyToRun methods first used");
        if (compiled.Count > 0)
        {
            text.Append("; by thread: ").Append(string.Join(", ", compiled.GroupBy(c => c.Thread).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}")));
            const int Listed = 60;
            text.Append("; interpreted: ").Append(string.Join("; ", compiled.Take(Listed).Select(c => $"{c.Method}{c.Note} [{c.Thread}]")));
            if (compiled.Count > Listed)
                text.Append($"; and {compiled.Count - Listed} more, by namespace: ").Append(string.Join(", ", compiled.Skip(Listed)
                    .GroupBy(c => Namespace(c.Method)).OrderByDescending(g => g.Count()).Take(15).Select(g => $"{g.Key} {g.Count()}")));
        }
        if (precompiledHot.Count > 0) text.Append("; precompiled hot path methods: ").Append(string.Join(", ", precompiledHot));
        return text.ToString();
    }

    private static string Namespace(string method)
    {
        int paren = method.IndexOf('(');
        string name = paren > 0 ? method[..paren] : method;
        int dot = name.LastIndexOf('.');
        int typeDot = dot > 0 ? name.LastIndexOf('.', dot - 1) : -1;
        return typeDot > 0 ? name[..typeDot] : name;
    }

    // The runtime's events (provider Microsoft-Windows-DotNETRuntime): with the JIT keyword,
    // MethodJittingStarted for each method compiled at run time (the interpreter's, on iOS) and
    // MethodLoadVerbose once it's done, whose flags say if ReadyToRun code was there and turned
    // down; with the compilation diagnostic keyword, R2RGetEntryPoint for each precompiled
    // method as it's first used.
    private sealed class Listener : EventListener
    {
        private const long JitKeyword = 0x10, CompilationDiagnosticKeyword = 0x2000000000;
        private const int ReadyToRunRejected = 0x40;

        public readonly ConcurrentQueue<(string Thread, string Method, string Note)> Pending = new();
        public readonly ConcurrentQueue<string> HotPrecompiled = new();
        public int PrecompiledSinceFlush;
        private int _compiled;

        public int Compiled => Volatile.Read(ref _compiled);

        protected override void OnEventSourceCreated(EventSource source)
        {
            // Called from the base constructor too, before this class's fields are set.
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
                EnableEvents(source, EventLevel.Verbose, (EventKeywords)(JitKeyword | CompilationDiagnosticKeyword));
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            try
            {
                switch (e.EventName)
                {
                    case "MethodJittingStarted_V1":
                    case "MethodJittingStarted":
                        Interlocked.Increment(ref _compiled);
                        if (Pending.Count < 5000) Pending.Enqueue((ThreadName(e.OSThreadId), Name(e), ""));
                        break;
                    case "MethodLoadVerbose_V1":
                    case "MethodLoadVerbose_V2":
                        if (Get(e, "MethodFlags") is uint flags && (flags & ReadyToRunRejected) != 0 && Pending.Count < 5000)
                            Pending.Enqueue((ThreadName(e.OSThreadId), Name(e), " (its ReadyToRun code turned down)"));
                        break;
                    case "R2RGetEntryPoint":
                        Interlocked.Increment(ref PrecompiledSinceFlush);
                        string ns = Get(e, "MethodNamespace") as string ?? "";
                        if (IsHot(ns) && HotPrecompiled.Count < 200) HotPrecompiled.Enqueue($"{Short(ns)}.{Get(e, "MethodName")}");
                        break;
                }
            }
            catch
            {
                // A diagnostic: never let it throw into the runtime's dispatcher.
            }
        }

        private static bool IsHot(string ns) =>
            ns.Contains("G722", StringComparison.Ordinal) || ns.Contains("Resampler", StringComparison.Ordinal) ||
            ns.Contains("JitterBuffer", StringComparison.Ordinal) || ns.Contains("AesEngine", StringComparison.Ordinal) ||
            ns.Contains("Sha1Digest", StringComparison.Ordinal) || ns.Contains("HMac", StringComparison.Ordinal) ||
            ns.Contains("Srtp", StringComparison.Ordinal) || ns.Contains("CallAudio", StringComparison.Ordinal) ||
            ns.Contains("AudioIO", StringComparison.Ordinal) || ns.Contains("PlayPath", StringComparison.Ordinal) ||
            ns.StartsWith("Concentus", StringComparison.Ordinal) || ns.Contains("OpusAudio", StringComparison.Ordinal);

        private static string Short(string ns)
        {
            int dot = ns.LastIndexOf('.');
            return dot >= 0 ? ns[(dot + 1)..] : ns;
        }

        private static string Name(EventWrittenEventArgs e) =>
            $"{Get(e, "MethodNamespace")}.{Get(e, "MethodName")}{Signature(Get(e, "MethodSignature") as string)}";

        // "instance void  (class System.String,int32)" → "(String,int32)".
        private static string Signature(string? sig)
        {
            if (string.IsNullOrEmpty(sig)) return "";
            int open = sig.IndexOf('(');
            if (open < 0) return "";
            var args = sig[(open + 1)..].TrimEnd(')').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(a => Short(a.Replace("class ", "").Replace("valuetype ", "")));
            return $"({string.Join(",", args)})";
        }

        private static object? Get(EventWrittenEventArgs e, string name)
        {
            int i = e.PayloadNames?.IndexOf(name) ?? -1;
            return i >= 0 && e.Payload != null && i < e.Payload.Count ? e.Payload[i] : null;
        }
    }
}
