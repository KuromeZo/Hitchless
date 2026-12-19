#if MODFIXES
using System;
using System.Reflection;
using HarmonyLib;

namespace PerfTweaks
{
    /// <summary>
    /// Warren.WorldEventAnimControl logs every hive-nest mob despawn with a native call-stack dump. The first dump lists all
    /// process modules (~90 ms freeze), later ones scan 32 KB of stack. It is diagnostics only (log line, no game effect),
    /// so it is skipped.
    /// </summary>
    internal static class WarrenDebug
    {
        public static void Install()
        {
            if (!Plugin.WarrenDebugOff.Value) return;
            var t = AccessTools.TypeByName("WorldEventAnimControl.HiveNestMobPatch");
            var m = t == null ? null : AccessTools.Method(t, "PreDeSpawn");
            if (m == null) return;
            try
            {
                Plugin.H.Patch(m, prefix: new HarmonyMethod(typeof(WarrenDebug).GetMethod(nameof(Skip), BindingFlags.Static | BindingFlags.NonPublic)));
                Plugin.L.LogInfo("Warren nest-mob despawn stack dump (debug log, ~90 ms freeze) turned off.");
            }
            catch (Exception e) { Plugin.L.LogWarning("Warren debug skip not installed: " + e.Message); }
        }

        static bool Skip() => false;
    }
}

#endif
