#if MODFIXES
using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using AIGraph;
using HarmonyLib;
using LevelGeneration;
using UnityEngine;

namespace PerfTweaks
{
    /// <summary>
    /// GTFOReplay (Vanilla.dll) checks every pickup item on the map ~20 times a second (rItem.IsDirty). Each check reads the item's
    /// network State 5-8 times, and every read boxes the whole state struct on the game heap. This rewrite reads it once,
    /// remembers the item's dimension while the item does not move, and compares exactly like the original.
    /// Verified at runtime against the original before it takes over; one mismatch turns it off.
    /// </summary>
    internal static class ReplayItems
    {
        const int VerifyCalls = 3000;
        static int _verified;
        static bool _broken, _ready;

        static AccessTools.FieldRef<object, LG_PickupItem_Sync> _item;
        static AccessTools.FieldRef<object, byte> _dim;
        static AccessTools.FieldRef<object, Vector3> _pos;
        static AccessTools.FieldRef<object, Quaternion> _rot;
        static AccessTools.FieldRef<object, bool> _onGround, _linked;
        static AccessTools.FieldRef<object, ushort> _serial;
        static MethodInfo _serialGetter;

        sealed class Cache { public bool Valid; public byte Node, Dim; public Vector3 Pos; public bool HasSerial; public ushort Serial; public long SerialAt; }
        static readonly ConditionalWeakTable<object, Cache> Caches = new ConditionalWeakTable<object, Cache>();

        [ThreadStatic] static int _mine;   // our answer during verification: 0/1, -1 none

        public static void Install()
        {
            if (!Plugin.ReplayItemsFix.Value) return;
            var t = AccessTools.TypeByName("Vanilla.StaticItems.rItem");
            if (t == null) return; // replay not installed
            try
            {
                _item = AccessTools.FieldRefAccess<LG_PickupItem_Sync>(t, "item");
                _dim = AccessTools.FieldRefAccess<byte>(t, "_dimensionIndex");
                _pos = AccessTools.FieldRefAccess<Vector3>(t, "_position");
                _rot = AccessTools.FieldRefAccess<Quaternion>(t, "_rotation");
                _onGround = AccessTools.FieldRefAccess<bool>(t, "_onGround");
                _linked = AccessTools.FieldRefAccess<bool>(t, "_linkedToMachine");
                _serial = AccessTools.FieldRefAccess<ushort>(t, "_serialNumber");
                _serialGetter = AccessTools.PropertyGetter(t, "serialNumber");
                var target = AccessTools.PropertyGetter(t, "IsDirty");
                if (_serialGetter == null || target == null) throw new Exception("rItem layout changed");
                Plugin.H.Patch(target,
                    prefix: new HarmonyMethod(typeof(ReplayItems).GetMethod(nameof(Pre), BindingFlags.Static | BindingFlags.NonPublic)),
                    postfix: new HarmonyMethod(typeof(ReplayItems).GetMethod(nameof(Post), BindingFlags.Static | BindingFlags.NonPublic)));
                Plugin.L.LogInfo("Replay item check rewrite installed (verifying first).");
            }
            catch (Exception e) { Plugin.L.LogWarning("Replay item fix not installed: " + e.Message); }
        }

        static int Compute(object inst)
        {
            var item = _item(inst);
            if (ReferenceEquals(item, null)) return -1;
            var st = item.m_stateReplicator.State;          // the only boxing read
            var pl = st.placement;
            var c = Caches.GetOrCreateValue(inst);
            byte node = pl.node.courseNodeIDPlusOne;
            Vector3 p = pl.position;
            byte dim;
            if (c.Valid && c.Node == node && c.Pos.x == p.x && c.Pos.y == p.y && c.Pos.z == p.z) dim = c.Dim;
            else
            {
                if (pl.node.TryGet(out AIG_CourseNode cn)) dim = (byte)cn.m_dimension.DimensionIndex;
                else dim = (byte)Dimension.GetDimensionFromPos(p).DimensionIndex;
                c.Valid = true; c.Node = node; c.Pos = p; c.Dim = dim;
            }
            bool onGround = (int)st.status != 0 ? pl.droppedOnFloor : true;

            Vector3 q = _pos(inst);
            float dx = p.x - q.x, dy = p.y - q.y, dz = p.z - q.z;
            bool samePos = dx * dx + dy * dy + dz * dz < 9.99999944E-11f;          // Unity Vector3 ==
            Quaternion a = pl.rotation, b = _rot(inst);
            bool sameRot = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w > 0.999999f; // Unity Quaternion ==
            if (!(dim == _dim(inst) && samePos && sameRot && onGround == _onGround(inst) && pl.linkedToMachine == _linked(inst))) return 1;

            long now = Stopwatch.GetTimestamp();
            if (!c.HasSerial || (c.Serial == ushort.MaxValue && now - c.SerialAt > Stopwatch.Frequency * 5))
            {
                c.Serial = (ushort)_serialGetter.Invoke(inst, null);
                c.HasSerial = true;
                c.SerialAt = now;
            }
            return c.Serial != _serial(inst) ? 1 : 0;
        }

        static bool Pre(object __instance, ref bool __result)
        {
            if (_broken) return true;
            int r;
            try { r = Compute(__instance); } catch { r = -1; }
            if (!_ready) { _mine = r; return true; }
            if (r < 0) return true;
            __result = r == 1;
            return false;
        }

        static void Post(bool __result)
        {
            if (_ready || _broken) return;
            int r = _mine; _mine = -1;
            if (r < 0) return;
            if ((r == 1) != __result)
            {
                // the original may see a serial number that changed after we cached it; only a position/state mismatch counts
                _broken = true;
                Plugin.L.LogWarning("Replay item check rewrite disagreed with the original once: turned off.");
                return;
            }
            if (++_verified >= VerifyCalls) { _ready = true; Plugin.L.LogInfo($"Replay item check rewrite verified on {VerifyCalls} calls, now active."); }
        }
    }
}

#endif
