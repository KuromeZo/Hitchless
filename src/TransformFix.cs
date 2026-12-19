using System;
using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace PerfTweaks
{
    /// <summary>
    /// For mods, transform.position / transform.rotation go through il2cpp_runtime_invoke, which boxes the Vector3/Quaternion
    /// on the game heap (garbage on every read). Unity itself implements them as native "_Injected" calls that write into a
    /// caller's struct; calling those directly gives the same value with no garbage. Destroyed objects still go to the original
    /// (so mods get the usual exception). Verified against the original at runtime first.
    /// Also: MTFO's bioscan "FixNullRefSpam" prefix runs for every bioscan every frame and builds 2-6 wrappers each time
    /// (gameObject, transform per axis). Same check here with no wrappers.
    /// </summary>
    internal static unsafe class TransformFix
    {
        const int VerifyCalls = 2000;
        static delegate* unmanaged<IntPtr, Vector3*, void> _getPos;
        static delegate* unmanaged<IntPtr, Quaternion*, void> _getRot;
        static delegate* unmanaged<IntPtr, IntPtr> _getTransform;
        static int _vPos, _vRot, _vBio;
        static bool _okPos, _okRot, _okBio, _badPos, _badRot, _badBio;

        public static void Install()
        {
            if (!Plugin.TransformNoBox.Value) return;
            try
            {
                _getPos = (delegate* unmanaged<IntPtr, Vector3*, void>)IL2CPP.il2cpp_resolve_icall("UnityEngine.Transform::get_position_Injected");
                _getRot = (delegate* unmanaged<IntPtr, Quaternion*, void>)IL2CPP.il2cpp_resolve_icall("UnityEngine.Transform::get_rotation_Injected");
                _getTransform = (delegate* unmanaged<IntPtr, IntPtr>)IL2CPP.il2cpp_resolve_icall("UnityEngine.Component::get_transform");
                const BindingFlags S = BindingFlags.Static | BindingFlags.NonPublic;
                var me = typeof(TransformFix);
                if (_getPos != null) Plugin.ManagedPatch(AccessTools.PropertyGetter(typeof(Transform), "position"), me, nameof(PosPre), nameof(PosPost));
                if (_getRot != null) Plugin.ManagedPatch(AccessTools.PropertyGetter(typeof(Transform), "rotation"), me, nameof(RotPre), nameof(RotPost));
                Plugin.L.LogInfo($"Transform position/rotation reads without boxing: {(_getPos != null ? "pos " : "")}{(_getRot != null ? "rot" : "")} (verifying first).");
            }
            catch (Exception e) { Plugin.L.LogWarning("Transform fix not installed: " + e.Message); }
        }

#if MODFIXES
        /// <summary>Called after all plugins loaded: MTFO bioscan prefix.</summary>
        public static void InstallMtfo()
        {
            if (!Plugin.TransformNoBox.Value || _getTransform == null || _getPos == null) return;
            var t = AccessTools.TypeByName("MTFO.CustomCP.Patches.FixNullRefSpam");
            if (t == null) return;
            try
            {
                var m = AccessTools.Method(t, "Prefix");
                if (m == null || m.ReturnType != typeof(bool) || m.GetParameters().Length != 1) throw new Exception("MTFO FixNullRefSpam changed");
                const BindingFlags S = BindingFlags.Static | BindingFlags.NonPublic;
                Plugin.H.Patch(m, prefix: new HarmonyMethod(typeof(TransformFix).GetMethod(nameof(BioPre), S)),
                    postfix: new HarmonyMethod(typeof(TransformFix).GetMethod(nameof(BioPost), S)));
                Plugin.L.LogInfo("MTFO bioscan check rewritten without wrappers (verifying first).");
            }
            catch (Exception e) { Plugin.L.LogWarning("MTFO bioscan fix not installed: " + e.Message); }
        }

#endif
        static bool Alive(UnityEngine.Object o)
        {
            try { return !ReferenceEquals(o, null) && o.m_CachedPtr != IntPtr.Zero; } catch { return false; }
        }

        static bool TryPos(Transform t, out Vector3 v)
        {
            v = default;
            if (!Alive(t)) return false;
            Vector3 r; _getPos(t.Pointer, &r); v = r; return true;
        }

        internal static bool RotationAvailable => _getRot != null;
        internal static bool TryRotation(Transform t, out Quaternion q) { q = default; return _getRot != null && TryRot(t, out q); }

        static bool TryRot(Transform t, out Quaternion q)
        {
            q = default;
            if (!Alive(t)) return false;
            Quaternion r; _getRot(t.Pointer, &r); q = r; return true;
        }

        static bool PosPre(Transform __instance, ref Vector3 __result)
        {
            if (!_okPos) return true;
            if (!TryPos(__instance, out var v)) return true;
            __result = v; return false;
        }
        static void PosPost(Transform __instance, Vector3 __result)
        {
            if (_okPos || _badPos || !TryPos(__instance, out var v)) return;
            if (!v.x.Equals(__result.x) || !v.y.Equals(__result.y) || !v.z.Equals(__result.z)) { _badPos = true; Plugin.L.LogWarning("Transform.position fix disagreed: off."); return; }
            if (++_vPos >= VerifyCalls) { _okPos = true; Plugin.L.LogInfo("Transform.position: verified, now read without boxing."); }
        }

        static bool RotPre(Transform __instance, ref Quaternion __result)
        {
            if (!_okRot) return true;
            if (!TryRot(__instance, out var q)) return true;
            __result = q; return false;
        }
        static void RotPost(Transform __instance, Quaternion __result)
        {
            if (_okRot || _badRot || !TryRot(__instance, out var q)) return;
            if (!q.x.Equals(__result.x) || !q.y.Equals(__result.y) || !q.z.Equals(__result.z) || !q.w.Equals(__result.w)) { _badRot = true; Plugin.L.LogWarning("Transform.rotation fix disagreed: off."); return; }
            if (++_vRot >= VerifyCalls) { _okRot = true; Plugin.L.LogInfo("Transform.rotation: verified, now read without boxing."); }
        }

#if MODFIXES
        // MTFO: skip bioscan Update when the scan was parked far away (x, y, z all > 9000).
        static bool BioRun(Component c, out bool run)
        {
            run = true;
            if (!Alive(c)) return false;
            IntPtr tr = _getTransform(c.Pointer);
            if (tr == IntPtr.Zero) return false;
            Vector3 p; _getPos(tr, &p);
            run = !(p.x > 9000f && p.y > 9000f && p.z > 9000f);
            return true;
        }

        static bool BioPre(Component __0, ref bool __result)
        {
            if (!_okBio) return true;
            if (!BioRun(__0, out var run)) return true;
            __result = run; return false;
        }
        static void BioPost(Component __0, bool __result)
        {
            if (_okBio || _badBio || !BioRun(__0, out var run)) return;
            if (run != __result) { _badBio = true; Plugin.L.LogWarning("MTFO bioscan fix disagreed: off."); return; }
            if (++_vBio >= 500) { _okBio = true; Plugin.L.LogInfo("MTFO bioscan check: verified, now without wrappers."); }
        }
#endif
    }
}
