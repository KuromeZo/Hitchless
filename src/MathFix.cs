using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace PerfTweaks
{
    /// <summary>
    /// Unity's math (Vector3 + - * /, Dot, magnitude, Quaternion * Vector3, Mathf.Clamp, Lerp, ...) is plain C# in Unity.
    /// In the game it is compiled to native code, but for MODS each call goes through il2cpp_runtime_invoke, and the
    /// returned float/Vector3/Quaternion is BOXED on the game heap: every vector operation a mod does is game-heap garbage.
    /// With dozens of mods doing math every frame for every enemy, this is a large part of what makes the game's garbage
    /// collector stop the game (~30 ms) every 10-15 s. Here the managed wrappers get the same formulas in C# (from Unity's
    /// reference source, field by field), so mods' math makes no garbage. The game's own native code is not touched.
    /// Each method is compared bit for bit with the original on its first calls and only then takes over; one difference
    /// switches that method off for the session.
    /// </summary>
    internal static partial class MathFix
    {
        const int VerifyCalls = 1000;
        static readonly bool[] On = new bool[Count];
        static readonly bool[] Bad = new bool[Count];
        static readonly int[] Ver = new int[Count];
        static readonly string[] Names = new string[Count];
        static int _installed, _active;

        // Transform.forward / right / up = rotation * axis (Unity reference source).
        const int TF = 0, TR = 1, TU = 2;
        static readonly bool[] TOn = new bool[3], TBad = new bool[3];
        static readonly int[] TVer = new int[3];

        public static void Install()
        {
            if (!Plugin.MathNoBox.Value) return;
            for (int i = 0; i < Targets.Length; i++)
            {
                var (type, name, kind, args, pre, post) = Targets[i];
                Names[i] = type.Name + "." + name;
                MethodBase m = kind == 'm' ? AccessTools.Method(type, name, args) : AccessTools.PropertyGetter(type, name);
                if (m == null) { Bad[i] = true; Plugin.L.LogDebug($"Math: {Names[i]} not found, skipped."); continue; }
                if (Plugin.ManagedPatch(m, typeof(MathFix), pre, post)) _installed++;
                else Bad[i] = true;
            }
            int t = 0;
            if (TransformFix.RotationAvailable)
            {
                if (Plugin.ManagedPatch(AccessTools.PropertyGetter(typeof(Transform), "forward"), typeof(MathFix), nameof(FwdPre), nameof(FwdPost))) t++;
                if (Plugin.ManagedPatch(AccessTools.PropertyGetter(typeof(Transform), "right"), typeof(MathFix), nameof(RightPre), nameof(RightPost))) t++;
                if (Plugin.ManagedPatch(AccessTools.PropertyGetter(typeof(Transform), "up"), typeof(MathFix), nameof(UpPre), nameof(UpPost))) t++;
            }
            _installed += t;
            Plugin.L.LogInfo($"Unity math without boxing: {_installed} methods hooked (each verified on its first {VerifyCalls} calls).");
        }

        static void Check(int i, bool same)
        {
            if (!same)
            {
                Bad[i] = true;
                Plugin.L.LogWarning($"Math: {Names[i]} gave a different result than Unity, left as is.");
                return;
            }
            if (++Ver[i] >= VerifyCalls && !On[i]) { On[i] = true; Activated(Names[i]); }
        }

        static void Activated(string name)
        {
            int n = System.Threading.Interlocked.Increment(ref _active);
            Plugin.L.LogDebug($"Math: {name} verified.");
            if (n == 1 || n % 10 == 0 || n == _installed) Plugin.L.LogInfo($"Unity math without boxing: {n}/{_installed} verified and active.");
        }

        // ---- exact comparisons (bit for bit; NaN equals NaN) ----
        static bool Same(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b) || (float.IsNaN(a) && float.IsNaN(b));
        static bool Same(int a, int b) => a == b;
        static bool Same(bool a, bool b) => a == b;
        static bool Same(Vector3 a, Vector3 b) => Same(a.x, b.x) && Same(a.y, b.y) && Same(a.z, b.z);
        static bool Same(Vector2 a, Vector2 b) => Same(a.x, b.x) && Same(a.y, b.y);
        static bool Same(Quaternion a, Quaternion b) => Same(a.x, b.x) && Same(a.y, b.y) && Same(a.z, b.z) && Same(a.w, b.w);

        // ---- Unity reference formulas, no interop calls inside ----
        const float kEpsilon = 1E-05f;
        static Vector3 V(float x, float y, float z) { Vector3 r = default; r.x = x; r.y = y; r.z = z; return r; }
        static Vector2 V2(float x, float y) { Vector2 r = default; r.x = x; r.y = y; return r; }
        static float Clamp01(float v) { if (v < 0f) return 0f; if (v > 1f) return 1f; return v; }
        static float Min(float a, float b) => a < b ? a : b;
        static float Max(float a, float b) => a > b ? a : b;
        static float Mag3(Vector3 v) => (float)Math.Sqrt(v.x * v.x + v.y * v.y + v.z * v.z);
        static Vector3 Norm3(Vector3 v)
        {
            float mag = Mag3(v);
            if (mag > kEpsilon) return V(v.x / mag, v.y / mag, v.z / mag);
            return V(0f, 0f, 0f);
        }
        static bool Eq3(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dy = a.y - b.y, dz = a.z - b.z;
            float sq = dx * dx + dy * dy + dz * dz;
            return sq < kEpsilon * kEpsilon;
        }
        static Quaternion QMul(Quaternion l, Quaternion r)
        {
            Quaternion q = default;
            q.x = l.w * r.x + l.x * r.w + l.y * r.z - l.z * r.y;
            q.y = l.w * r.y + l.y * r.w + l.z * r.x - l.x * r.z;
            q.z = l.w * r.z + l.z * r.w + l.x * r.y - l.y * r.x;
            q.w = l.w * r.w - l.x * r.x - l.y * r.y - l.z * r.z;
            return q;
        }
        static Vector3 QRot(Quaternion rotation, Vector3 point)
        {
            float x = rotation.x * 2f, y = rotation.y * 2f, z = rotation.z * 2f;
            float xx = rotation.x * x, yy = rotation.y * y, zz = rotation.z * z;
            float xy = rotation.x * y, xz = rotation.x * z, yz = rotation.y * z;
            float wx = rotation.w * x, wy = rotation.w * y, wz = rotation.w * z;
            Vector3 res = default;
            res.x = (1f - (yy + zz)) * point.x + (xy - wz) * point.y + (xz + wy) * point.z;
            res.y = (xy + wz) * point.x + (1f - (xx + zz)) * point.y + (yz - wx) * point.z;
            res.z = (xz - wy) * point.x + (yz + wx) * point.y + (1f - (xx + yy)) * point.z;
            return res;
        }

        // ---- Transform axes ----
        static bool TPre(int k, Transform t, Vector3 axis, ref Vector3 result)
        {
            if (!TOn[k] || !TransformFix.TryRotation(t, out var q)) return true;
            result = QRot(q, axis); return false;
        }
        static void TPost(int k, Transform t, Vector3 axis, Vector3 result)
        {
            if (TOn[k] || TBad[k] || !TransformFix.TryRotation(t, out var q)) return;
            if (!Same(QRot(q, axis), result)) { TBad[k] = true; Plugin.L.LogWarning($"Math: Transform axis {k} differed, left as is."); return; }
            if (++TVer[k] >= VerifyCalls && !TOn[k]) { TOn[k] = true; Activated(k == TF ? "Transform.forward" : k == TR ? "Transform.right" : "Transform.up"); }
        }
        static readonly Vector3 AxF = V(0f, 0f, 1f), AxR = V(1f, 0f, 0f), AxU = V(0f, 1f, 0f);
        static bool FwdPre(Transform __instance, ref Vector3 __result) => TPre(TF, __instance, AxF, ref __result);
        static void FwdPost(Transform __instance, Vector3 __result) => TPost(TF, __instance, AxF, __result);
        static bool RightPre(Transform __instance, ref Vector3 __result) => TPre(TR, __instance, AxR, ref __result);
        static void RightPost(Transform __instance, Vector3 __result) => TPost(TR, __instance, AxR, __result);
        static bool UpPre(Transform __instance, ref Vector3 __result) => TPre(TU, __instance, AxU, ref __result);
        static void UpPost(Transform __instance, Vector3 __result) => TPost(TU, __instance, AxU, __result);
    }
}
