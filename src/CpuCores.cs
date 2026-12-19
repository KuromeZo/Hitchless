using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PerfTweaks
{
    /// <summary>
    /// On hybrid Intel CPUs (P-cores + E-cores) keep the game on the performance cores.
    /// Windows sometimes moves GTFO's main thread to an E-core, which shows up as sudden FPS drops.
    /// Same as Task Manager -> Details -> Set affinity, done automatically every launch.
    /// </summary>
    internal static class CpuCores
    {
        const int RelationProcessorCore = 0;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref uint length);

        internal static void Apply()
        {
            if (!Plugin.PreferPCores.Value) return;
            try
            {
                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
                uint len = 0;
                GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref len);
                if (len == 0) { Plugin.L.LogWarning("CPU cores: no processor info."); return; }
                IntPtr buf = Marshal.AllocHGlobal((int)len);
                try
                {
                    if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buf, ref len))
                    { Plugin.L.LogWarning($"CPU cores: query failed ({Marshal.GetLastWin32Error()})."); return; }
                    // SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX: Relationship(4) Size(4) PROCESSOR_RELATIONSHIP:
                    //   Flags(1) EfficiencyClass(1) Reserved(20) GroupCount(2) GROUP_AFFINITY[]: Mask(8) Group(2) Reserved(6)
                    ulong[] maskByClass = new ulong[256];
                    int maxClass = 0, minClass = 255, cores = 0;
                    bool multiGroup = false;
                    long off = 0;
                    while (off < len)
                    {
                        IntPtr p = buf + (int)off;
                        int size = Marshal.ReadInt32(p, 4);
                        if (size <= 0) break;
                        int eff = Marshal.ReadByte(p, 9);
                        int groupCount = Marshal.ReadInt16(p, 30);
                        for (int g = 0; g < groupCount; g++)
                        {
                            ulong mask = (ulong)Marshal.ReadInt64(p, 32 + g * 16);
                            int group = Marshal.ReadInt16(p, 40 + g * 16);
                            if (group != 0) { multiGroup = true; continue; }
                            maskByClass[eff] |= mask;
                        }
                        cores++;
                        if (eff > maxClass) maxClass = eff;
                        if (eff < minClass) minClass = eff;
                        off += size;
                    }
                    if (multiGroup) { Plugin.L.LogInfo("CPU cores: more than 64 logical CPUs, leaving affinity alone."); return; }
                    if (maxClass == minClass) { Plugin.L.LogInfo($"CPU cores: {cores} cores, all the same type, nothing to do."); return; }
                    ulong pMask = maskByClass[maxClass];
                    if (pMask == 0) return;
                    var proc = Process.GetCurrentProcess();
                    ulong before = (ulong)(long)proc.ProcessorAffinity;
                    ulong target = pMask & before;
                    if (target == 0) target = pMask;
                    if (target == before) { Plugin.L.LogInfo($"CPU cores: already on performance cores (0x{before:X})."); return; }
                    proc.ProcessorAffinity = (IntPtr)(long)target;
                    Plugin.L.LogInfo($"CPU cores: hybrid CPU, game kept on performance cores: affinity 0x{before:X} -> 0x{target:X} ({BitCount(target)} logical CPUs; efficiency cores 0x{(before & ~target):X} left for other programs).");
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch (Exception e) { Plugin.L.LogWarning("CPU cores: " + e.Message); }
        }

        static int BitCount(ulong v) { int c = 0; while (v != 0) { v &= v - 1; c++; } return c; }
    }
}
