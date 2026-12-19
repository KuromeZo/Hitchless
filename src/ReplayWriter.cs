#if MODFIXES
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;

namespace PerfTweaks
{
    /// <summary>
    /// GTFOReplay writes each tick (10-20 per second) to disk on a background task, but before starting the next write
    /// it waits on the main thread for the previous one to finish (SnapshotInstance.Tick: writeTask.Wait()).
    /// When the disk is busy (screen recording, antivirus, Windows flushing) the game freezes for as long as the disk stalls.
    /// Here the writes are queued one after another on the background instead (same order, same bytes), and a fresh buffer is
    /// used while the old one is still being written. If more than ~10 s of ticks pile up, the original wait comes back.
    /// Before the replay closes the file, all queued writes are finished.
    /// </summary>
    internal static class ReplayWriter
    {
        const int MaxQueued = 200;
        static Task _last, _prev;
        static int _started, _done, _startedAtTickStart;
        static long _avoidedWaits, _freshBuffers;
        static double _maxAvoidedMs;
        static Type _bufferType;
        static FieldInfo _bufferField;
        static bool _on;
        static float _nextLog;

        public static void Install()
        {
            if (!Plugin.ReplayAsyncWrite.Value) return;
            var inst = AccessTools.TypeByName("ReplayRecorder.Snapshot.SnapshotInstance");
            _bufferType = AccessTools.TypeByName("ReplayRecorder.ByteBuffer");
            if (inst == null || _bufferType == null) return;
            try
            {
                var tick = AccessTools.Method(inst, "Tick");
                var dispose = AccessTools.Method(inst, "Dispose");
                var bf = AccessTools.Field(inst, "buffer");
                if (tick == null || dispose == null || bf == null || bf.FieldType != _bufferType || _bufferType.GetConstructor(Type.EmptyTypes) == null)
                    throw new Exception("SnapshotInstance layout changed");
                _bufferField = bf;
                const BindingFlags S = BindingFlags.Static | BindingFlags.NonPublic;
                var me = typeof(ReplayWriter);
                Plugin.H.Patch(tick,
                    prefix: new HarmonyMethod(me.GetMethod(nameof(TickPre), S)),
                    postfix: new HarmonyMethod(me.GetMethod(nameof(TickPost), S)),
                    transpiler: new HarmonyMethod(me.GetMethod(nameof(Transpile), S)));
                Plugin.H.Patch(dispose, prefix: new HarmonyMethod(me.GetMethod(nameof(DrainAll), S)));
                if (!_on) throw new Exception("Tick code did not match, nothing changed");
                Plugin.L.LogInfo("Replay disk writes no longer block the game (queued in the background).");
            }
            catch (Exception e) { Plugin.L.LogWarning("Replay background write not installed: " + e.Message); }
        }

        static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> code)
        {
            var wait = AccessTools.Method(typeof(Task), nameof(Task.Wait), Type.EmptyTypes);
            var run = AccessTools.Method(typeof(Task), nameof(Task.Run), new[] { typeof(Action) });
            var list = new List<CodeInstruction>(code);
            int w = 0, r = 0;
            foreach (var c in list)
            {
                if ((c.opcode == OpCodes.Callvirt || c.opcode == OpCodes.Call) && c.operand is MethodInfo m)
                {
                    if (m == wait) w++;
                    else if (m == run) r++;
                }
            }
            if (w != 1 || r != 1) return list; // unexpected shape: leave the method exactly as it was
            foreach (var c in list)
            {
                if (c.operand is MethodInfo m && m == wait) { c.opcode = OpCodes.Call; c.operand = AccessTools.Method(typeof(ReplayWriter), nameof(WaitShim)); }
                else if (c.operand is MethodInfo m2 && m2 == run) { c.opcode = OpCodes.Call; c.operand = AccessTools.Method(typeof(ReplayWriter), nameof(RunShim)); }
            }
            _on = true;
            return list;
        }

        static int Queued => Volatile.Read(ref _started) - Volatile.Read(ref _done);

        // replaces writeTask.Wait()
        static void WaitShim(Task t)
        {
            if (t == null) return;
            if (t.IsCompleted) { t.Wait(); return; }
            if (Queued >= MaxQueued) { t.Wait(); return; } // disk far behind: back to the original behaviour
            _avoidedWaits++;
        }

        // replaces Task.Run(write) : chain after the previous write so the file order stays the same
        static Task RunShim(Action a)
        {
            Interlocked.Increment(ref _started);
            Action body = () => { try { a(); } finally { Interlocked.Increment(ref _done); } };
            var prev = _last;
            var t = (prev == null || prev.IsCompleted) ? Task.Run(body) : prev.ContinueWith(_ => body(), TaskScheduler.Default);
            _prev = prev;
            _last = t;
            return t;
        }

        static readonly Stopwatch _tickSw = new Stopwatch();
        static long _slowTicks; static double _slowMax;

        static void TickPre() { _startedAtTickStart = _started; _tickSw.Restart(); }

        static void TickPost(object __instance)
        {
            if (!_on) return;
            double ms = _tickSw.Elapsed.TotalMilliseconds;
            if (ms > 8) { _slowTicks++; if (ms > _slowMax) _slowMax = ms; if (_slowTicks <= 20 || ms > 50) Plugin.L.LogInfo($"Replay: slow tick {ms:F1} ms (not disk: writes are queued; {Queued} queued)."); }
            try
            {
                // A write was started this tick and the buffers were swapped: the buffer the next tick will fill is the one the
                // previous write task holds. If that write is still running, give the next tick a fresh buffer instead.
                if (_started != _startedAtTickStart && _prev != null && !_prev.IsCompleted)
                {
                    _bufferField.SetValue(__instance, Activator.CreateInstance(_bufferType));
                    _freshBuffers++;
                }
                float now = UnityEngine.Time.realtimeSinceStartup;
                if (now > _nextLog)
                {
                    _nextLog = now + 120f;
                    Plugin.L.LogInfo($"Replay: {_avoidedWaits} disk waits avoided, {_freshBuffers} extra buffers, {Queued} writes queued now; ticks > 8 ms: {_slowTicks} (max {_slowMax:F1} ms).");
                }
            }
            catch (Exception e) { Plugin.L.LogWarning("Replay background write: " + e.Message); }
        }

        // before the replay closes its file: let queued writes finish
        static void DrainAll()
        {
            try
            {
                var t = _last;
                if (t != null && !t.IsCompleted)
                {
                    var sw = Stopwatch.StartNew();
                    t.Wait(TimeSpan.FromSeconds(10));
                    Plugin.L.LogInfo($"Replay closing: waited {sw.ElapsedMilliseconds} ms for queued writes.");
                }
            }
            catch { }
            _last = _prev = null;
        }
    }
}

#endif
