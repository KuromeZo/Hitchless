#if MODFIXES
using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace PerfTweaks
{
    /// <summary>
    /// EOSExt.EMP puts an EMPController on every map light (~450 in a big level). Each one runs Update every frame,
    /// reads Clock.Time (a boxing il2cpp call = game-heap garbage) and finds nothing to do while no EMP is near.
    /// This turns a light's controller off while the light is fully idle (no EMP touching it, light on, not flickering)
    /// and turns it back on the moment an EMP reaches it (AddAffectedBy / ForceState) or a once-a-second check sees work.
    /// Idle = exactly the state in which the original Update does nothing.
    /// </summary>
    internal static class EmpIdle
    {
        static Type _lightHandler;
        static Func<object, object> _handlerOf;
        static Func<object, bool> _isIdle;
        static readonly Dictionary<object, MonoBehaviour> Sleeping = new Dictionary<object, MonoBehaviour>(ReferenceEqualityComparer.Instance);
        static bool _on;
        static float _nextSweep;
        static long _slept, _woken;

        public static void Install()
        {
            if (!Plugin.EmpIdleLights.Value) return;
            var ctl = AccessTools.TypeByName("EOSExt.EMP.Impl.EMPController");
            var hnd = AccessTools.TypeByName("EOSExt.EMP.Impl.EMPHandler");
            _lightHandler = AccessTools.TypeByName("EOSExt.EMP.Impl.Handlers.EMPLightHandler");
            if (ctl == null || hnd == null || _lightHandler == null) return; // EMP mod not installed
            try
            {
                var o = Expression.Parameter(typeof(object), "o");

                var hField = AccessTools.Field(ctl, "<Handler>k__BackingField") ?? throw new Exception("EMPController.Handler");
                _handlerOf = Expression.Lambda<Func<object, object>>(
                    Expression.Convert(Expression.Field(Expression.Convert(o, ctl), hField), typeof(object)), o).Compile();

                var h = Expression.Convert(o, hnd);
                var destroyed = AccessTools.Field(hnd, "_destroyed") ?? throw new Exception("_destroyed");
                var affected = AccessTools.Field(hnd, "<AffectedBy>k__BackingField") ?? throw new Exception("AffectedBy");
                var state = AccessTools.Field(hnd, "<State>k__BackingField") ?? throw new Exception("State");
                var dev = AccessTools.Field(hnd, "_deviceState") ?? throw new Exception("_deviceState");
                var body = Expression.AndAlso(Expression.Not(Expression.Field(h, destroyed)),
                    Expression.AndAlso(Expression.Equal(Expression.Property(Expression.Field(h, affected), "Count"), Expression.Constant(0)),
                    Expression.AndAlso(Expression.Equal(Expression.Convert(Expression.Field(h, state), typeof(int)), Expression.Constant(0)),
                                       Expression.Equal(Expression.Convert(Expression.Field(h, dev), typeof(int)), Expression.Constant(0)))));
                _isIdle = Expression.Lambda<Func<object, bool>>(body, o).Compile();

                // The light handler's OnTick must still be the empty base call; anything else means a new EMP version.
                var onTick = AccessTools.Method(_lightHandler, "OnTick");
                if (onTick == null || onTick.GetMethodBody()?.GetILAsByteArray()?.Length > 12)
                    throw new Exception("EMPLightHandler.OnTick changed");

                var me = typeof(EmpIdle);
                const BindingFlags S = BindingFlags.Static | BindingFlags.NonPublic;
                Plugin.H.Patch(AccessTools.Method(ctl, "Update"), prefix: new HarmonyMethod(me.GetMethod(nameof(UpdatePre), S)));
                Plugin.H.Patch(AccessTools.Method(hnd, "AddAffectedBy"), postfix: new HarmonyMethod(me.GetMethod(nameof(Wake), S)));
                Plugin.H.Patch(AccessTools.Method(hnd, "ForceState"), postfix: new HarmonyMethod(me.GetMethod(nameof(Wake), S)));
                Plugin.H.Patch(AccessTools.Method(hnd, "OnDespawn"), prefix: new HarmonyMethod(me.GetMethod(nameof(Forget), S)));
                _on = true;
                Plugin.L.LogInfo("EMP idle lights installed: light EMP controllers sleep while no EMP is near.");
            }
            catch (Exception e) { Plugin.L.LogWarning("EMP idle lights not installed: " + e.Message); }
        }

        static bool UpdatePre(object __instance)
        {
            if (!_on) return true;
            try
            {
                var h = _handlerOf(__instance);
                if (h == null || h.GetType() != _lightHandler || !_isIdle(h)) return true;
                var c = (MonoBehaviour)__instance;
                c.enabled = false;
                Sleeping[h] = c;
                _slept++;
                return false;
            }
            catch (Exception e) { Fail(e); return true; }
        }

        static void Wake(object __instance)
        {
            if (Sleeping.Count == 0 || !Sleeping.Remove(__instance, out var c)) return;
            Enable(c);
        }

        static void Forget(object __instance) => Sleeping.Remove(__instance);

        static void Enable(MonoBehaviour c)
        {
            try { c.enabled = true; _woken++; } catch { /* object already destroyed */ }
        }

        /// <summary>Once a second: wake any sleeping controller whose handler has work (safety net).</summary>
        public static void Tick()
        {
            if (!_on || Sleeping.Count == 0) return;
            float now = Time.realtimeSinceStartup;
            if (now < _nextSweep) return;
            if (now > _nextLog) { _nextLog = now + 120f; Plugin.L.LogInfo(Stats); }
            _nextSweep = now + 1f;
            List<object> wake = null;
            try
            {
                foreach (var kv in Sleeping)
                    if (!_isIdle(kv.Key)) (wake ??= new List<object>()).Add(kv.Key);
                if (wake == null) return;
                foreach (var h in wake) { var c = Sleeping[h]; Sleeping.Remove(h); Enable(c); }
            }
            catch (Exception e) { Fail(e); }
        }

        static float _nextLog;
        public static string Stats => _on ? $"EMP lights asleep {Sleeping.Count}, slept {_slept}, woken {_woken}" : "EMP idle off";

        static void Fail(Exception e)
        {
            Plugin.L.LogError("EMP idle lights failed, waking all and turning off: " + e);
            _on = false;
            foreach (var c in Sleeping.Values) Enable(c);
            Sleeping.Clear();
        }
    }
}

#endif
