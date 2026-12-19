#if MODFIXES
using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace PerfTweaks
{
    /// <summary>
    /// GTFOReplay (Vanilla.dll) records enemy projectiles only when they are fired through ProjectileManager.DoFireTargeting,
    /// but on every projectile hit/destroy it asks for the recorded one without checking. Projectiles from other sources
    /// (e.g. modded enemies, hallucinations) then throw ReplayDynamicDoesNotExist, and every throw is caught by
    /// Il2CppInterop and written to the log with a stack trace: hundreds of errors in a fight, each costing time on the main thread.
    /// Here the same lookup is skipped when the replay has no such projectile (exactly the case that throws); otherwise unchanged.
    /// </summary>
    internal static class ReplayProjectiles
    {
        static Func<int, bool> _has;
        static long _skipped;

        public static void Install()
        {
            if (!Plugin.ReplayProjectileFix.Value) return;
            var patches = AccessTools.TypeByName("Vanilla.Enemy.rEnemyProjectile+EnemyProjectilePatches");
            var proj = AccessTools.TypeByName("Vanilla.Enemy.rEnemyProjectile");
            var replay = AccessTools.TypeByName("ReplayRecorder.Replay");
            if (patches == null || proj == null || replay == null) return; // replay not installed
            try
            {
                MethodInfo has = null;
                foreach (var m in replay.GetMethods(BindingFlags.Static | BindingFlags.Public))
                    if (m.Name == "Has" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(int)) has = m;
                if (has == null) throw new Exception("Replay.Has<T>(int) not found");
                _has = (Func<int, bool>)has.MakeGenericMethod(proj).CreateDelegate(typeof(Func<int, bool>));
                var pre = new HarmonyMethod(typeof(ReplayProjectiles).GetMethod(nameof(Pre), BindingFlags.Static | BindingFlags.NonPublic));
                int n = 0;
                foreach (var name in new[] { "OnCollision", "OnDestroy" })
                {
                    var m = AccessTools.Method(patches, name);
                    if (m == null) continue;
                    Plugin.H.Patch(m, prefix: pre);
                    n++;
                }
                Plugin.L.LogInfo($"Replay projectile error spam fix installed ({n}/2).");
            }
            catch (Exception e) { Plugin.L.LogWarning("Replay projectile fix not installed: " + e.Message); }
        }

        // __0 = the game's ProjectileBase
        static bool Pre(Component __0)
        {
            try
            {
                if (ReferenceEquals(__0, null)) return true;
                if (_has(__0.gameObject.GetInstanceID())) return true;
                if (++_skipped % 500 == 1) Plugin.L.LogInfo($"Replay: skipped {_skipped} lookups of projectiles it never recorded (would have thrown).");
                return false;
            }
            catch { return true; }
        }
    }
}

#endif
