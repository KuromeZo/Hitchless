using System;
using System.Runtime;

namespace PerfTweaks
{
    /// <summary>
    /// The mods' own .NET runtime collects its young generation about once a second in a modded GTFO, and each of those
    /// is a 10-20 ms hitch. "Batching" lets the runtime allocate up to N MB before collecting (a no-GC region that is
    /// re-opened after every collection), so the same work happens in far fewer, separate pauses.
    /// </summary>
    internal static class NetGc
    {
        internal static int BatchMB;
        static int _fails;

        public static void Init()
        {
            BatchMB = Math.Max(0, Plugin.NetBatchMB.Value);
            if (Plugin.NetSustainedLowLatency.Value)
            {
                try { GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency; } catch { }
            }
        }

        public static void Tick()
        {
            try
            {
                bool inRegion = GCSettings.LatencyMode == GCLatencyMode.NoGCRegion;
                if (BatchMB <= 0)
                {
                    if (inRegion) { try { GC.EndNoGCRegion(); } catch { } }
                    return;
                }
                if (inRegion) return;
                if (!GC.TryStartNoGCRegion((long)BatchMB * 1024 * 1024, true) && ++_fails > 20)
                {
                    Plugin.L.LogWarning(".NET GC batching could not get its memory budget repeatedly: turned off.");
                    BatchMB = 0;
                }
            }
            catch (ArgumentOutOfRangeException)
            {
                BatchMB /= 2;
                Plugin.L.LogWarning($".NET GC batching budget too large for this runtime, trying {BatchMB} MB.");
            }
            catch (InvalidOperationException)
            {
                // a region is still marked active (e.g. it ran out and the runtime has not reset the mode yet): close it, retry next frame
                try { GC.EndNoGCRegion(); } catch { }
                if (++_fails > 200) { Plugin.L.LogWarning(".NET GC batching keeps colliding with an open region: turned off."); BatchMB = 0; }
            }
            catch (Exception e)
            {
                Plugin.L.LogWarning(".NET GC batching failed, turned off: " + e.Message);
                BatchMB = 0;
            }
        }
    }
}
