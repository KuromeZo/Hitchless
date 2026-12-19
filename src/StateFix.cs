using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using SNetwork;

namespace PerfTweaks
{
    /// <summary>
    /// Mods (for example the replay recorder) read SNet_StateReplicator.State many times per frame. Through Il2CppInterop
    /// that getter is an il2cpp_runtime_invoke, which boxes the whole state struct on the game heap on every call:
    /// pure garbage that brings the game's stop-the-world GC sooner. The getter returns the m_currentState field,
    /// so this reads the field directly instead (no allocation). Managed callers only: the game's own native code is untouched.
    /// Each replicator type is checked first: for its first calls the original runs and its result is compared with the field;
    /// a single mismatch turns the shortcut off for that type.
    /// </summary>
    internal static class StateFix
    {
        internal const int VerifyCalls = 30;

        static IEnumerable<Type> SafeTypes(Assembly a)
        {
            try { return a.GetTypes(); }
            catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null); }
            catch { return Array.Empty<Type>(); }
        }

        static void Collect(Type t, HashSet<Type> into, Type open)
        {
            if (t == null) return;
            if (t.IsArray) { Collect(t.GetElementType(), into, open); return; }
            if (!t.IsGenericType || t.ContainsGenericParameters) return;
            if (t.GetGenericTypeDefinition() == open) into.Add(t);
            foreach (var a in t.GetGenericArguments()) Collect(a, into, open);
        }

        public static void Install()
        {
            if (!Plugin.StateNoBox.Value) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var open = typeof(SNet_StateReplicator<,>);
            var found = new HashSet<Type>();
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var n = asm.GetName().Name ?? "";
                if (!(n.EndsWith("-ASM") || n.EndsWith("_ASM"))) continue;
                foreach (var t in SafeTypes(asm))
                {
                    try
                    {
                        foreach (var f in t.GetFields(all)) Collect(f.FieldType, found, open);
                        foreach (var p in t.GetProperties(all)) Collect(p.PropertyType, found, open);
                    }
                    catch { }
                }
            }
            int ok = 0;
            foreach (var t in found)
            {
                var args = t.GetGenericArguments();
                // only value-type states without managed references (shared generic code or GC refs would make the shortcut unsafe)
                if (!args.All(a => a.IsValueType)) continue;
                var holder = typeof(StateFix<,>).MakeGenericType(args);
                if ((bool)holder.GetMethod("Eligible", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null) == false) continue;
                var getter = t.GetProperty("State")?.GetGetMethod();
                if (getter == null) continue;
                if (Plugin.ManagedPatch(getter, holder, "Prefix", "Postfix")) ok++;
            }
            Plugin.L.LogInfo($"State reads without boxing: {ok} of {found.Count} replicator types ({sw.ElapsedMilliseconds} ms).");
        }
    }

    internal static class StateFix<S, I> where S : new() where I : new()
    {
        static int _verified;
        static bool _broken;
        internal static long Skipped;

        static bool Eligible() => !RuntimeHelpers.IsReferenceOrContainsReferences<S>();

        static bool Prefix(SNet_StateReplicator<S, I> __instance, ref S __result)
        {
            if (_broken || _verified < StateFix.VerifyCalls) return true;
            __result = __instance.m_currentState;
            Skipped++;
            return false;
        }

        static void Postfix(SNet_StateReplicator<S, I> __instance, S __result)
        {
            if (_broken || _verified >= StateFix.VerifyCalls) return;
            try
            {
                S field = __instance.m_currentState;
                if (Same(ref field, ref __result))
                {
                    if (++_verified == StateFix.VerifyCalls)
                        Plugin.L.LogInfo($"State shortcut verified for {typeof(S).Name}, now active.");
                }
                else
                {
                    _broken = true;
                    Plugin.L.LogWarning($"State of {typeof(S).Name} differs from its field: shortcut stays off for this type.");
                }
            }
            catch (Exception e)
            {
                _broken = true;
                Plugin.L.LogWarning($"State check for {typeof(S).Name} failed, shortcut off: {e.Message}");
            }
        }

        static bool Same(ref S a, ref S b)
        {
            int size = Unsafe.SizeOf<S>();
            ref byte pa = ref Unsafe.As<S, byte>(ref a);
            ref byte pb = ref Unsafe.As<S, byte>(ref b);
            for (int i = 0; i < size; i++)
                if (Unsafe.Add(ref pa, i) != Unsafe.Add(ref pb, i)) return false;
            return true;
        }
    }
}
