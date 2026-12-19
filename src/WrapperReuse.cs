using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace PerfTweaks
{
    /// <summary>
    /// Every time a mod reads a game object reference (enemy.Locomotion, ai.m_target, component.transform ...),
    /// Il2CppInterop creates a brand-new wrapper object: a finalizer + an il2cpp GC handle each. Mods do that ~1000x/frame,
    /// which is what keeps the mods' .NET GC running every second or two.
    /// Here the raw pointer is read first (no allocation) and, if it is the same game object as last time for that
    /// owner, the wrapper made last time is handed back. Different pointer -> normal path. So the answer always refers to
    /// exactly the object the original would return. Only mods' calls are affected. Verified at runtime first.
    /// </summary>
    internal static unsafe class WrapperReuse
    {
        internal const int VerifyHits = 300;
        internal static int MainThread;
        internal static long Hits, Misses;
        internal static readonly List<IClearable> All = new List<IClearable>();
        static float _nextClear, _nextLog;
        static readonly HashSet<Type> Done = new HashSet<Type>();

        internal interface IClearable { void Clear(); int Count { get; } }

        internal sealed class Slot<T> : IClearable where T : Il2CppObjectBase
        {
            public string Name;
            public int Offset = -1;                                  // field getter: field offset
            public delegate* unmanaged<IntPtr, IntPtr> Icall;        // or: native getter
            public readonly Dictionary<IntPtr, T> Cache = new Dictionary<IntPtr, T>();
            public int Verified;
            public bool Active, Broken;
            public void Clear() => Cache.Clear();
            public int Count => Cache.Count;
        }

        public static void Install()
        {
            if (!Plugin.WrapperReuseOn.Value) return;
            MainThread = Thread.CurrentThread.ManagedThreadId;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int n = 0;

            // Native getters that always return the same object for a live owner.
            n += Icall<Transform>(typeof(Component), "transform", "UnityEngine.Component::get_transform") ? 1 : 0;
            n += Icall<GameObject>(typeof(Component), "gameObject", "UnityEngine.Component::get_gameObject") ? 1 : 0;
            n += Icall<Transform>(typeof(GameObject), "transform", "UnityEngine.GameObject::get_transform") ? 1 : 0;

            // Reference fields of the game types mods read most (found with PerfScope's wrapper census).
            var names = new System.Collections.Generic.List<string>(Plugin.WrapperReuseTypes.Value.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries));
            foreach (var extra in BuiltIn) if (!names.Contains(extra)) names.Add(extra);
            foreach (var tn in names)
            {
                var t = FindType(tn);
                if (t == null) { Plugin.L.LogInfo($"Wrapper reuse: type {tn} not found, skipped."); continue; }
                // the type and its game base classes (e.g. EnemyLocomotion -> StateMachine<ES_Base>, EnemyAgent -> Agent)
                for (var b = t; b != null && b != typeof(Il2CppObjectBase); b = b.BaseType)
                {
                    var an = b.Assembly.GetName().Name ?? "";
                    if (an.StartsWith("UnityEngine") || an.StartsWith("Il2Cpp")) break;
                    if (Done.Add(b)) n += Fields(b);
                }
            }
            Plugin.L.LogInfo($"Wrapper reuse: {n} getters patched ({sw.ElapsedMilliseconds} ms), verifying first.");
        }

        // Always included (found with the wrapper census): replay/mods read these every tick.
        static readonly string[] BuiltIn = { "Dam_EnemyDamageBase", "LG_PickupItem_Sync", "LG_ResourceContainer_Sync", "LG_WeakLock", "LG_WeakDoor", "LG_WeakResourceContainer", "PlayerInventoryBase", "PlayerBackpack" };

        static Type FindType(string name)
        {
            var t = AccessTools.TypeByName(name);
            if (t != null) return t;
            string shortName = name.Contains('.') ? name.Substring(name.LastIndexOf('.') + 1) : name;
            foreach (var ns in new[] { "", "Enemies.", "LevelGeneration.", "Player.", "Agents.", "Gear.", "SNetwork." })
                if ((t = AccessTools.TypeByName(ns + shortName)) != null) return t;
            return null;
        }

        static bool Icall<T>(Type owner, string prop, string icall) where T : Il2CppObjectBase
        {
            try
            {
                var p = (delegate* unmanaged<IntPtr, IntPtr>)IL2CPP.il2cpp_resolve_icall(icall);
                if (p == null) return false;
                var slot = new Slot<T> { Name = owner.Name + "." + prop, Icall = p };
                return Hook(AccessTools.PropertyGetter(owner, prop), slot);
            }
            catch (Exception e) { Plugin.L.LogWarning($"Wrapper reuse {owner.Name}.{prop}: {e.Message}"); return false; }
        }

        static int Fields(Type t)
        {
            int n = 0;
            const BindingFlags inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
            foreach (var p in t.GetProperties(inst))
            {
                try
                {
                    var g = p.GetGetMethod();
                    if (g == null || !typeof(Il2CppObjectBase).IsAssignableFrom(p.PropertyType) || p.PropertyType.ContainsGenericParameters) continue;
                    var fi = t.GetField("NativeFieldInfoPtr_" + p.Name, BindingFlags.Static | BindingFlags.NonPublic);
                    if (fi == null) continue; // not a field accessor
                    var info = (IntPtr)fi.GetValue(null);
                    if (info == IntPtr.Zero) continue;
                    int off = (int)IL2CPP.il2cpp_field_get_offset(info);
                    if (off <= 0) continue;
                    var slotType = typeof(Slot<>).MakeGenericType(p.PropertyType);
                    var slot = Activator.CreateInstance(slotType);
                    slotType.GetField("Name").SetValue(slot, t.Name + "." + p.Name);
                    slotType.GetField("Offset").SetValue(slot, off);
                    var hook = typeof(WrapperReuse).GetMethod(nameof(Hook), BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(p.PropertyType);
                    if ((bool)hook.Invoke(null, new object[] { g, slot })) n++;
                }
                catch (Exception e) { Plugin.L.LogWarning($"Wrapper reuse {t.Name}.{p.Name}: {e.Message}"); }
            }
            return n;
        }

        static bool Hook<T>(MethodInfo getter, Slot<T> slot) where T : Il2CppObjectBase
        {
            if (getter == null) return false;
            var holder = typeof(Reuse<>).MakeGenericType(typeof(T));
            holder.GetMethod("Register", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { getter, slot });
            if (!Plugin.ManagedPatch(getter, holder, "Prefix", "Postfix")) return false;
            All.Add(slot);
            return true;
        }

        /// <summary>Called every frame: drop all remembered wrappers every 30 s so dead objects are released.</summary>
        public static void Tick()
        {
            if (All.Count == 0) return;
            float now = Time.realtimeSinceStartup;
            if (now > _nextLog)
            {
                _nextLog = now + 120f;
                long h = Hits, m = Misses;
                Plugin.L.LogInfo($"Wrapper reuse: {h} wrappers saved, {m} made, {All.Sum(s => s.Count)} remembered.");
            }
            if (now < _nextClear) return;
            _nextClear = now + 30f;
            foreach (var s in All) s.Clear();
        }
    }

    internal static unsafe class Reuse<T> where T : Il2CppObjectBase
    {
        static readonly Dictionary<MethodBase, WrapperReuse.Slot<T>> Slots = new Dictionary<MethodBase, WrapperReuse.Slot<T>>();

        static void Register(MethodBase m, WrapperReuse.Slot<T> slot) => Slots[m] = slot;

        /// <summary>Raw pointer the original getter would wrap; false = can't tell, use the original.</summary>
        static bool Raw(WrapperReuse.Slot<T> s, Il2CppObjectBase owner, out IntPtr self, out IntPtr raw)
        {
            self = raw = IntPtr.Zero;
            if (ReferenceEquals(owner, null)) return false;
            self = owner.Pointer;
            if (s.Offset > 0) { raw = *(IntPtr*)(self + s.Offset); return true; }
            // native getter: only for a live Unity object (a destroyed one must throw as usual)
            if (owner is UnityEngine.Object uo && uo.m_CachedPtr == IntPtr.Zero) return false;
            raw = s.Icall(self);
            return true;
        }

        static bool Prefix(Il2CppObjectBase __instance, MethodBase __originalMethod, ref T __result, out IntPtr __state)
        {
            __state = IntPtr.Zero;
            if (Thread.CurrentThread.ManagedThreadId != WrapperReuse.MainThread) return true;
            if (!Slots.TryGetValue(__originalMethod, out var s) || s.Broken) return true;
            try
            {
                if (!Raw(s, __instance, out var self, out var raw)) return true;
                __state = self;
                if (!s.Active) return true; // verifying: let the original run, compare in Postfix
                if (raw == IntPtr.Zero && s.Offset > 0) { __state = IntPtr.Zero; __result = null; return false; }
                if (s.Cache.TryGetValue(self, out var w) && w.Pointer == raw)
                {
                    WrapperReuse.Hits++;
                    __state = IntPtr.Zero;
                    __result = w;
                    return false;
                }
                return true;
            }
            catch { __state = IntPtr.Zero; return true; }
        }

        static void Postfix(Il2CppObjectBase __instance, MethodBase __originalMethod, T __result, IntPtr __state)
        {
            if (__state == IntPtr.Zero || !Slots.TryGetValue(__originalMethod, out var s) || s.Broken) return;
            try
            {
                if (!s.Active)
                {
                    if (!Raw(s, __instance, out _, out var raw)) return;
                    IntPtr real = ReferenceEquals(__result, null) ? IntPtr.Zero : __result.Pointer;
                    if (real != raw)
                    {
                        s.Broken = true;
                        Plugin.L.LogWarning($"Wrapper reuse {s.Name}: raw pointer differs from the getter's result, off for it.");
                        return;
                    }
                    if (++s.Verified >= WrapperReuse.VerifyHits) s.Active = true;
                }
                if (!ReferenceEquals(__result, null))
                {
                    WrapperReuse.Misses++;
                    s.Cache[__state] = __result;
                }
            }
            catch { }
        }
    }
}
