using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Utils;

namespace PerfTweaks
{
    /// <summary>
    /// When a mod Harmony-patches a game method, Il2CppInterop puts a native -> managed trampoline in front of it. On EVERY
    /// call by the game the trampoline makes a brand new wrapper object for __instance and for each object argument
    /// (finalizer + GC handle each), even if the mod's patch then does nothing. A per-object Update patched by any mod
    /// is ~100 new wrappers per frame: the biggest single source of the mods' .NET garbage collections.
    /// Here the trampoline's "new T(ptr)" is replaced with a cache lookup: the same native object gets the same wrapper.
    /// That is safe: the cached wrapper holds a GC handle, so the native object can't be freed and its address can't be
    /// reused by another object while it is cached; the cache is dropped every 30 s. Main thread only.
    /// </summary>
    internal static class TrampolineReuse
    {
        internal static int MainThread;
        internal static bool On;
        internal static long Hits, Made;
        static readonly HashSet<MethodBase> Rewritten = new HashSet<MethodBase>();
        static readonly List<Action> Clears = new List<Action>();
        static float _nextClear, _nextLog;
        static int _sites;

        static void Nop() { }

        public static void Install()
        {
            if (!Plugin.TrampolineReuseOn.Value) return;
            MainThread = Thread.CurrentThread.ManagedThreadId;
            try
            {
                var t = AccessTools.TypeByName("Il2CppInterop.HarmonySupport.Il2CppDetourMethodPatcher");
                var gen = t == null ? null : AccessTools.Method(t, "GenerateNativeToManagedTrampoline");
                if (gen == null) { Plugin.L.LogWarning("Trampoline wrapper reuse: Il2CppInterop trampoline generator not found (different Il2CppInterop version), off."); return; }
                Plugin.H.Patch(gen, postfix: new HarmonyMethod(typeof(TrampolineReuse).GetMethod(nameof(GenPostfix), BindingFlags.Static | BindingFlags.NonPublic)));
                On = true;
                Plugin.L.LogInfo("Trampoline wrapper reuse installed (patches of mods loaded after this one get it automatically).");
            }
            catch (Exception e) { Plugin.L.LogWarning("Trampoline wrapper reuse not installed: " + e.Message); }
        }

        /// <summary>After all plugins loaded: regenerate the trampolines of game methods that were patched before us.</summary>
        public static void Refresh()
        {
            if (!On) return;
            var sw = Stopwatch.StartNew();
            int n = 0, failed = 0;
            var nop = new HarmonyMethod(typeof(TrampolineReuse).GetMethod(nameof(Nop), BindingFlags.Static | BindingFlags.NonPublic));
            foreach (var m in new List<MethodBase>(Harmony.GetAllPatchedMethods()))
            {
                if (Rewritten.Contains(m)) continue;
                var kind = HarmonyLib.Public.Patching.PatchManager.GetMethodPatcher(m)?.GetType().Name;
                if (kind != "Il2CppDetourMethodPatcher") continue;
                try { Plugin.H.Patch(m, postfix: nop); n++; }
                catch (Exception e) { failed++; Plugin.L.LogDebug($"Trampoline refresh {m.DeclaringType?.Name}.{m.Name}: {e.Message}"); }
            }
            Plugin.L.LogInfo($"Trampoline wrapper reuse: {Rewritten.Count} patched game methods now reuse wrappers ({_sites} wrapper sites; refreshed {n}, failed {failed}, {sw.ElapsedMilliseconds} ms).");
        }

        static void GenPostfix(object __instance, DynamicMethodDefinition __result)
        {
            try
            {
                var original = (__instance as HarmonyLib.Public.Patching.MethodPatcher)?.Original;
                var def = __result?.Definition;
                if (def == null) return;
                int here = 0;
                foreach (var ins in def.Body.Instructions)
                {
                    if (ins.OpCode != OpCodes.Newobj || !(ins.Operand is MethodReference mr)) continue;
                    if (mr.Name != ".ctor" || mr.Parameters.Count != 1 || mr.Parameters[0].ParameterType.FullName != "System.IntPtr") continue;
                    Type type;
                    try { type = mr.DeclaringType.ResolveReflection(); } catch { continue; }
                    if (type == null || !typeof(Il2CppObjectBase).IsAssignableFrom(type) || type.IsAbstract || type.ContainsGenericParameters) continue;
                    var get = typeof(Cache<>).MakeGenericType(type).GetMethod(nameof(Cache<Il2CppObjectBase>.Get), BindingFlags.Static | BindingFlags.Public);
                    ins.OpCode = OpCodes.Call;
                    ins.Operand = def.Module.ImportReference(get);
                    here++;
                }
                if (here > 0) { _sites += here; if (original != null) Rewritten.Add(original); }
            }
            catch (Exception e) { Plugin.L.LogWarning("Trampoline wrapper reuse: rewrite failed: " + e.Message); }
        }

        internal static void Register(Action clear) { lock (Clears) Clears.Add(clear); }

        public static void Tick()
        {
            if (!On) return;
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now >= _nextClear) { _nextClear = now + 30f; lock (Clears) foreach (var c in Clears) c(); }
            if (now >= _nextLog) { _nextLog = now + 120f; if (Made + Hits > 0) Plugin.L.LogInfo($"Trampoline wrapper reuse: {Hits} wrappers saved, {Made} made."); }
        }

        public static class Cache<T> where T : Il2CppObjectBase
        {
            static readonly Dictionary<IntPtr, T> D = new Dictionary<IntPtr, T>();
            static readonly Func<IntPtr, T> New;

            static Cache()
            {
                var p = Expression.Parameter(typeof(IntPtr));
                New = Expression.Lambda<Func<IntPtr, T>>(Expression.New(typeof(T).GetConstructor(new[] { typeof(IntPtr) }), p), p).Compile();
                Register(() => D.Clear());
            }

            public static T Get(IntPtr ptr)
            {
                if (!On || Thread.CurrentThread.ManagedThreadId != MainThread) return New(ptr);
                T w;
                try
                {
                    if (D.TryGetValue(ptr, out w) && w.Pointer == ptr) { Hits++; return w; }
                }
                catch { D.Remove(ptr); }
                w = New(ptr);
                Made++;
                if (D.Count >= 16384) D.Clear();
                D[ptr] = w;
                return w;
            }
        }
    }
}
