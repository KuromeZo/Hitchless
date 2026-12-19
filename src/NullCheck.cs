using System;
using System.Reflection;
using HarmonyLib;
using UObject = UnityEngine.Object;

namespace PerfTweaks
{
    /// <summary>
    /// Every "unityObject == null" / "!= null" / "if (unityObject)" in a mod goes through Il2CppInterop as an il2cpp_runtime_invoke,
    /// which boxes the bool result on the game heap: garbage on every null check. Mods do thousands per frame,
    /// so this feeds the game's stop-the-world GC. Here the common cases are answered from the object's native pointer
    /// (same rule Unity uses: a live object has a non-zero m_CachedPtr); anything unusual (destroyed objects) still asks the game.
    /// Verified at runtime: the first calls run the original and compare; one mismatch turns this off.
    /// </summary>
    internal static class NullCheck
    {
        const int VerifyCalls = 2000;
        static int _verified;
        static bool _broken, _ready;

        public static void Install()
        {
            if (!Plugin.FastNullChecks.Value) return;
            var t = typeof(UObject);
            var two = new[] { t, t };
            const BindingFlags sf = BindingFlags.Static | BindingFlags.Public;
            int ok = 0;
            ok += Plugin.ManagedPatch(t.GetMethod("op_Equality", sf, null, two, null), typeof(NullCheck), nameof(EqPre), nameof(EqPost)) ? 1 : 0;
            ok += Plugin.ManagedPatch(t.GetMethod("op_Inequality", sf, null, two, null), typeof(NullCheck), nameof(NePre), nameof(NePost)) ? 1 : 0;
            ok += Plugin.ManagedPatch(t.GetMethod("op_Implicit", sf, null, new[] { t }, null), typeof(NullCheck), nameof(BoolPre), nameof(BoolPost)) ? 1 : 0;
            Plugin.L.LogInfo($"Fast Unity null checks: {ok}/3 operators hooked (mods' calls only), verifying on the first {VerifyCalls} calls.");
        }

        static bool IsNull(UObject o) => ReferenceEquals(o, null) || o.Pointer == IntPtr.Zero;

        /// <summary>1 = equal, 0 = different, -1 = let the game decide.</summary>
        static int Equal(UObject x, UObject y)
        {
            try
            {
                bool xn = IsNull(x), yn = IsNull(y);
                if (xn && yn) return 1;
                if (yn) return x.m_CachedPtr != IntPtr.Zero ? 0 : -1;
                if (xn) return y.m_CachedPtr != IntPtr.Zero ? 0 : -1;
                if (x.Pointer == y.Pointer) return 1;
                return x.m_CachedPtr != IntPtr.Zero && y.m_CachedPtr != IntPtr.Zero && x.m_CachedPtr != y.m_CachedPtr ? 0 : -1;
            }
            catch { return -1; }
        }

        static bool EqPre(UObject x, UObject y, ref bool __result)
        {
            if (!_ready) return true;
            int r = Equal(x, y);
            if (r < 0) return true;
            __result = r == 1;
            return false;
        }

        static bool NePre(UObject x, UObject y, ref bool __result)
        {
            if (!_ready) return true;
            int r = Equal(x, y);
            if (r < 0) return true;
            __result = r == 0;
            return false;
        }

        static bool BoolPre(UObject exists, ref bool __result)
        {
            if (!_ready) return true;
            int r = Equal(exists, null);
            if (r < 0) return true;
            __result = r == 0;
            return false;
        }

        static void EqPost(UObject x, UObject y, bool __result) { if (!_ready && !_broken) Check(Equal(x, y), __result); }
        static void NePost(UObject x, UObject y, bool __result) { if (!_ready && !_broken) Check(Equal(x, y), !__result); }
        static void BoolPost(UObject exists, bool __result) { if (!_ready && !_broken) Check(Equal(exists, null), !__result); }

        static void Check(int r, bool expectedEqual)
        {
            if (r < 0) return;
            if ((r == 1) != expectedEqual)
            {
                _broken = true;
                Plugin.L.LogWarning("Fast Unity null check disagreed with the game once: turned off.");
                return;
            }
            if (++_verified >= VerifyCalls)
            {
                _ready = true;
                Plugin.L.LogInfo($"Fast Unity null checks verified on {VerifyCalls} calls, now active.");
            }
        }

    }
}
