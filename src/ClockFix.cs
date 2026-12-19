using System;
using System.Reflection;
using HarmonyLib;

namespace PerfTweaks
{
    /// <summary>
    /// Clock.Time / Clock.Tick / Clock.TimeDouble are the game's clock, read by almost every mod many times a frame
    /// (EOSExt.EMP alone ~500 times). For mods each read is an il2cpp_runtime_invoke whose float result is boxed on the
    /// game heap = garbage. They are auto-properties, so the same value sits in a static backing field that can be read
    /// without boxing. Verified against the original getter at runtime before it takes over; one mismatch turns it off.
    /// Only mods' calls are affected (the game's own native code never goes through these wrappers).
    /// </summary>
    internal static class ClockFix
    {
        const int VerifyCalls = 2000;

        sealed class Slot
        {
            public string Name;
            public Func<object> Field;
            public int Verified;
            public bool Active, Broken;
        }

        static Slot _time, _tick, _double;

        public static void Install()
        {
            if (!Plugin.ClockNoBox.Value) return;
            Type clock = null;
            try { clock = Assembly.Load("Utils-ASM").GetType("Clock"); } catch { }
            clock ??= AccessTools.TypeByName("Clock");
            if (clock == null) { Plugin.L.LogWarning("Clock type not found, clock fix off."); return; }
            _time = Hook(clock, "Time", nameof(PreF), nameof(PostF), out _fTime);
            _tick = Hook(clock, "Tick", nameof(PreU), nameof(PostU), out _fTick);
            _double = Hook(clock, "TimeDouble", nameof(PreD), nameof(PostD), out _fDouble);
        }

        static Slot Hook<T>(Type clock, string prop, string pre, string post, out Func<T> typed)
        {
            typed = null;
            try
            {
                var getter = AccessTools.PropertyGetter(clock, prop);
                var field = AccessTools.PropertyGetter(clock, "_" + prop + "_k__BackingField");
                if (getter == null || field == null) { Plugin.L.LogWarning($"Clock.{prop}: backing field not found, left as is."); return null; }
                var f = (Func<T>)field.CreateDelegate(typeof(Func<T>));
                var slot = new Slot { Name = prop, Field = () => f() };
                typed = f;
                if (!Plugin.ManagedPatch(getter, typeof(ClockFix), pre, post)) return null;
                Plugin.L.LogInfo($"Clock.{prop} read without boxing (verifying first).");
                return slot;
            }
            catch (Exception e) { Plugin.L.LogWarning($"Clock.{prop} fix not installed: {e.Message}"); return null; }
        }

        // Fast paths: typed field delegates, no boxing on the hot path.
        static Func<float> _fTime;
        static Func<uint> _fTick;
        static Func<double> _fDouble;

        static bool PreF(ref float __result) { var s = _time; if (s == null || !s.Active) return true; __result = _fTime(); return false; }
        static void PostF(float __result) { var s = _time; if (s != null && !s.Active && !s.Broken) Check(s, __result.Equals(_fTime())); }
        static bool PreU(ref uint __result) { var s = _tick; if (s == null || !s.Active) return true; __result = _fTick(); return false; }
        static void PostU(uint __result) { var s = _tick; if (s != null && !s.Active && !s.Broken) Check(s, __result == _fTick()); }
        static bool PreD(ref double __result) { var s = _double; if (s == null || !s.Active) return true; __result = _fDouble(); return false; }
        static void PostD(double __result) { var s = _double; if (s != null && !s.Active && !s.Broken) Check(s, __result.Equals(_fDouble())); }

        static void Check(Slot s, bool same)
        {
            if (!same)
            {
                s.Broken = true;
                Plugin.L.LogWarning($"Clock.{s.Name}: getter and backing field differ, fix stays off for it.");
                return;
            }
            if (++s.Verified >= VerifyCalls)
            {
                s.Active = true;
                Plugin.L.LogInfo($"Clock.{s.Name}: {VerifyCalls} reads matched, now read without boxing.");
            }
        }
    }
}
