using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Common;
using Il2CppInterop.Common.XrefScans;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace PerfTweaks
{
    [BepInPlugin(GUID, "Hitchless", Version)]
    public class Plugin : BasePlugin
    {
        public const string GUID = "KuromeZo.PerfTweaks";
        public const string Version = "0.13.0";
#if MODFIXES
        const string Edition = " (personal build with fixes for other mods)";
#else
        const string Edition = "";
#endif
        internal static ManualLogSource L;
        internal static Harmony H;

        // Voice
        internal static ConfigEntry<bool> VoiceSkipWhenDisabled;
        // HUD
        internal static ConfigEntry<int> HudEveryNFrames;
        internal static ConfigEntry<KeyCode> HudKey;
        // GC
        internal static ConfigEntry<float> GcAssistMs, GcSliceMs;
        internal static ConfigEntry<KeyCode> GcKey;
        internal static ConfigEntry<bool> ShowToggleMessages;
        internal static ConfigEntry<bool> PreferPCores, MathNoBox, TrampolineReuseOn;
        internal static ConfigEntry<bool> StateNoBox, FastNullChecks, ReplayItemsFix, NetSustainedLowLatency, EmpIdleLights, ClockNoBox, TransformNoBox, WrapperReuseOn, ReplayProjectileFix, WarrenDebugOff, ReplayAsyncWrite;
        internal static ConfigEntry<string> WrapperReuseTypes;
        internal static ConfigEntry<int> NetBatchMB;

        public override void Load()
        {
            L = Log;
            VoiceSkipWhenDisabled = Config.Bind("Voice", "IdleMicWhenVoiceChatDisabled", true,
                "If in-game voice chat is set to Disabled: stop the microphone capture pipeline (Dissonance) and its restarts after every long frame (each restart is a 20-55 ms hitch).");
            HudEveryNFrames = Config.Bind("HUD", "RenderEveryNFrames", 1,
                "Redraw the HUD layer every N frames (1 = vanilla). 2 halves the HUD cost (~1 ms/frame at 1440p); the HUD then updates at half the frame rate.");
            HudKey = Config.Bind("HUD", "CycleKey", KeyCode.None, "In-game key to cycle RenderEveryNFrames 1 -> 2 -> 3 -> 1 for A/B testing (not saved). None = no key.");
            GcAssistMs = Config.Bind("GC", "IncrementalAssistMsPerFrame", 0f,
                "Extra incremental GC work per frame, in ms (0 = off). Spreads the game's garbage collection over frames so it finishes before a long stop-the-world pause is needed. Try 0.5-1.");
            GcSliceMs = Config.Bind("GC", "IncrementalSliceMs", 0f,
                "Time Unity's incremental garbage collector may use per frame, in ms (0 = leave Unity's value; the log shows it). A bigger slice lets it finish its work in small steps instead of one long freeze. Try 4-6.");
            GcKey = Config.Bind("GC", "ToggleKey", KeyCode.None, "Developer key: toggle .NET GC batching off <-> 128 MB (not saved). Batching made pauses worse in tests; leave None.");
            NetBatchMB = Config.Bind("GC", "NetBatchMegabytes", 0,
                "Mods' .NET runtime: allow this many MB of allocations between young-generation collections (0 = runtime default, about one 10-20 ms collection per second in a heavy pack). Try 64-128.");
            NetSustainedLowLatency = Config.Bind("GC", "NetSustainedLowLatency", false,
                "Mods' .NET runtime: avoid blocking full collections while playing (GCLatencyMode.SustainedLowLatency).");
            StateNoBox = Config.Bind("GC", "StateReadsWithoutBoxing", true,
                "Mods that read network replicator State get it straight from the field instead of through a boxing il2cpp call. Removes game-heap garbage, so the game GC pauses come less often. Verified per type at runtime.");
            FastNullChecks = Config.Bind("GC", "FastUnityNullChecks", true,
                "Answer mods' Unity null checks (obj == null, obj != null, if (obj)) from the object's native pointer instead of a boxing il2cpp call. Removes a lot of game-heap garbage. Verified at runtime.");
#if MODFIXES
            ReplayItemsFix = Config.Bind("GC", "ReplayItemCheckRewrite", true,
                "GTFOReplay: check map items for changes with one state read instead of 5-8 (each read is game-heap garbage). Same result; verified at runtime.");
#endif
            ClockNoBox = Config.Bind("GC", "ClockReadsWithoutBoxing", true,
                "Mods' reads of the game clock (Clock.Time/Tick/TimeDouble, hundreds per frame) come straight from its field instead of through a boxing il2cpp call. Removes game-heap garbage. Verified at runtime.");
            TransformNoBox = Config.Bind("GC", "TransformReadsWithoutBoxing", true,
                "Mods' transform.position / transform.rotation reads use Unity's native call directly instead of a boxing il2cpp call (no game-heap garbage). Verified at runtime.");
            WrapperReuseOn = Config.Bind("GC", "ReuseWrappers", true,
                "When a mod reads a game object reference it read before (enemy.Locomotion, transform, ...), hand back the same wrapper instead of making a new one. Wrappers are what make the mods' .NET GC run every 1-2 s. Same object guaranteed (raw pointer compared); verified at runtime.");
            WrapperReuseTypes = Config.Bind("GC", "ReuseWrapperTypes", "Enemies.EnemyAgent,Enemies.EnemyAI,Enemies.EnemyLocomotion,Enemies.Dam_EnemyDamageBase,AgentTarget,Player.PlayerAgent,Enemies.PouncerBehaviour",
                "Game types whose reference fields get wrapper reuse (their game base classes are included).");
#if MODFIXES
            ReplayProjectileFix = Config.Bind("Mods", "ReplayProjectileErrorFix", true,
                "GTFOReplay: don't look up enemy projectiles it never recorded (each lookup throws and logs an error with a stack trace; hundreds per fight).");
#endif
#if MODFIXES
            WarrenDebugOff = Config.Bind("Mods", "WarrenNestDespawnDumpOff", true,
                "Warren.WorldEventAnimControl: skip the debug log with a native stack dump on every hive-nest mob despawn (the first one freezes the game ~90 ms).");
#endif
#if MODFIXES
            ReplayAsyncWrite = Config.Bind("Mods", "ReplayWritesDontBlock", true,
                "GTFOReplay: don't make the game wait for the previous replay disk write before each tick; queue writes in order in the background instead (a busy disk no longer freezes the game).");
#endif
            MathNoBox = Config.Bind("GC", "MathWithoutBoxing", true,
                "Mods' Unity math (Vector3/Vector2/Quaternion operators, Dot, magnitude, normalized, Lerp, Mathf.Clamp/Min/Max/Lerp/..., transform.forward/right/up) computed in C# instead of through a boxing il2cpp call. Every such call by a mod was game-heap garbage, so the game GC (a ~30 ms freeze) comes less often. Each method verified bit for bit at runtime.");
            TrampolineReuseOn = Config.Bind("GC", "ReuseWrappersInPatchedMethods", true,
                "When the game calls a method that any mod Harmony-patched, Il2CppInterop makes a new wrapper for the object and each argument on every call (hundreds per frame for per-object Updates). Reuse one wrapper per native object instead (same object guaranteed; main thread only).");
#if MODFIXES
            EmpIdleLights = Config.Bind("GC", "EmpIdleLights", true,
                "EOSExt.EMP: switch off a map light's EMP controller while no EMP is near it (hundreds of them run every frame and each makes game-heap garbage). It switches back on the moment an EMP reaches the light.");
#endif
            PreferPCores = Config.Bind("CPU", "PreferPerformanceCores", true,
                "Hybrid Intel CPUs (12th gen and newer, P-cores + E-cores): run the game on the performance cores only, like Task Manager -> Set affinity. Stops Windows from moving the game's main thread to a slow E-core (sudden FPS drops). Does nothing on other CPUs.");
            ShowToggleMessages = Config.Bind("General", "ShowToggleMessages", true, "Show a short on-screen message when a test key is pressed.");

            CpuCores.Apply();
            H = new Harmony(GUID);
            TrampolineReuse.Install();
            Voice.Install();
            Hud.Install();
            StateFix.Install();
            NullCheck.Install();
            ClockFix.Install();
            TransformFix.Install();
            WrapperReuse.Install();
            MathFix.Install();
            NetGc.Init();
            BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance.Finished += () =>
            {
#if MODFIXES
                ReplayItems.Install(); EmpIdle.Install(); TransformFix.InstallMtfo(); ReplayProjectiles.Install(); WarrenDebug.Install(); ReplayWriter.Install();
#endif
                TrampolineReuse.Refresh();
            };
            ClassInjector.RegisterTypeInIl2Cpp<TweaksBehaviour>();
            AddComponent<TweaksBehaviour>();
            L.LogInfo($"Hitchless {Version}{Edition} loaded. HUD every {HudEveryNFrames.Value} frame(s), GC assist {GcAssistMs.Value} ms, voice idle {VoiceSkipWhenDisabled.Value}. Keys: {HudKey.Value} HUD, {GcKey.Value} GC.");
        }

        /// <summary>
        /// Refuse to hook methods whose native code is shared with another method (compiler identical-code folding):
        /// the hook would also catch calls meant for the other method and break it.
        /// </summary>
        internal static unsafe bool SafeToPatch(MethodBase m)
        {
            try
            {
                var f = Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod(m);
                if (f == null) return false;
                var mi = (IntPtr)f.GetValue(null);
                if (mi == IntPtr.Zero) return false;
                var ptr = *(IntPtr*)mi;
                var owner = XrefScanMethodDb.TryResolvePointer(ptr);
                if (owner != null && owner != m && !(owner.DeclaringType == m.DeclaringType && owner.Name == m.Name))
                {
                    L.LogWarning($"Not patching {m.DeclaringType?.Name}.{m.Name}: its native code is shared with {owner.DeclaringType?.Name}.{owner.Name}.");
                    return false;
                }
                return true;
            }
            catch (Exception e) { L.LogWarning($"Safety check failed for {m.Name}: {e.Message}"); return false; }
        }

        static readonly System.Collections.Generic.HashSet<MethodBase> ForceManaged = new System.Collections.Generic.HashSet<MethodBase>();
        static bool _resolverAdded;

        /// <summary>
        /// Patch the MANAGED interop wrapper of a game method, so only mods' calls are redirected.
        /// By default Harmony (through Il2CppInterop) detours the game's native code instead: every call made by the game itself
        /// would then cross into .NET and create wrapper objects for its arguments. Our resolver runs after Il2CppInterop's
        /// and switches these specific methods back to Harmony's normal managed patcher.
        /// </summary>
        internal static bool ManagedPatch(MethodBase m, Type holder, string prefix, string postfix)
        {
            if (m == null) { L.LogWarning($"Target for {holder.Name}.{prefix} not found, feature off."); return false; }
            try
            {
                if (!_resolverAdded)
                {
                    HarmonyLib.Public.Patching.PatchManager.ResolvePatcher += (_, args) =>
                    {
                        if (ForceManaged.Contains(args.Original))
                            args.MethodPatcher = new HarmonyLib.Public.Patching.ManagedMethodPatcher(args.Original);
                    };
                    _resolverAdded = true;
                }
                if (Harmony.GetPatchInfo(m) != null) { L.LogWarning($"{m.DeclaringType?.Name}.{m.Name} is already patched by another mod, left alone."); return false; }
                ForceManaged.Add(m);
                const BindingFlags S = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
                H.Patch(m, prefix: new HarmonyMethod(holder.GetMethod(prefix, S)),
                    postfix: postfix == null ? null : new HarmonyMethod(holder.GetMethod(postfix, S)));
                var kind = HarmonyLib.Public.Patching.PatchManager.GetMethodPatcher(m)?.GetType().Name;
                if (kind != nameof(HarmonyLib.Public.Patching.ManagedMethodPatcher))
                {
                    H.Unpatch(m, HarmonyPatchType.All, H.Id);
                    L.LogWarning($"{m.DeclaringType?.Name}.{m.Name}: could not patch the managed side ({kind}), feature off.");
                    return false;
                }
                return true;
            }
            catch (Exception e) { L.LogError($"Patching {m.DeclaringType?.Name}.{m.Name} failed: {e.Message}"); return false; }
        }

        internal static bool Patch(MethodBase m, string prefix, Type holder)
        {
            if (m == null) { L.LogWarning($"Target for {holder.Name}.{prefix} not found, feature off."); return false; }
            if (!SafeToPatch(m)) return false;
            try
            {
                H.Patch(m, prefix: new HarmonyMethod(holder.GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic)));
                return true;
            }
            catch (Exception e) { L.LogError($"Patching {m.DeclaringType?.Name}.{m.Name} failed: {e.Message}"); return false; }
        }
    }

    /// <summary>Dissonance keeps capturing the mic and restarts the capture pipeline after every frame longer than ~0.17 s even when voice chat is off.</summary>
    internal static class Voice
    {
        static int _skippedRestarts;
        static float _nextCheck;
        static bool _disabled;

        public static void Install()
        {
            if (!Plugin.VoiceSkipWhenDisabled.Value) return;
            try { System.Reflection.Assembly.Load("DissonanceVoip"); } catch { }
            var t = AccessTools.TypeByName("Dissonance.Audio.Capture.CapturePipelineManager");
            if (t == null) { Plugin.L.LogWarning("Dissonance not found, voice tweak off."); return; }
            Plugin.Patch(t.GetMethod("RestartTransmissionPipeline"), nameof(RestartPrefix), typeof(Voice));
            Plugin.Patch(t.GetMethod("Update"), nameof(UpdatePrefix), typeof(Voice));
        }

        internal static bool VoiceDisabled()
        {
            float now = Time.realtimeSinceStartup;
            if (now < _nextCheck) return _disabled;
            _nextCheck = now + 1f;
            try
            {
                var vc = CellSettingsManager.SettingsData?.VoiceChat;
                _disabled = vc != null && vc.Mode != null && vc.Mode.Value == (int)CellSettingsData.VoiceChatMode.Disabled;
            }
            catch { _disabled = false; }
            return _disabled;
        }

        static bool RestartPrefix(string reason)
        {
            if (!VoiceDisabled()) return true;
            _skippedRestarts++;
            if (_skippedRestarts <= 3 || _skippedRestarts % 50 == 0)
                Plugin.L.LogInfo($"Voice chat is disabled: skipped mic pipeline restart #{_skippedRestarts} ({reason}).");
            return false;
        }

        // Update(bool muted, float deltaTime): reads and pre-processes the mic every frame
        static bool UpdatePrefix() => !VoiceDisabled();
    }

    /// <summary>UI_Core.RenderUI renders the whole HUD layer with its own camera every frame (~1.4-2 ms at 1440p).</summary>
    internal static class Hud
    {
        internal static int EveryN;

        public static void Install()
        {
            EveryN = Math.Max(1, Plugin.HudEveryNFrames.Value);
            Plugin.Patch(AccessTools.Method(typeof(UI_Core), nameof(UI_Core.RenderUI)), nameof(RenderPrefix), typeof(Hud));
        }

        static bool RenderPrefix() => EveryN <= 1 || Time.frameCount % EveryN == 0;
    }

    public class TweaksBehaviour : MonoBehaviour
    {
        public TweaksBehaviour(IntPtr ptr) : base(ptr) { }
        static float _gcMs;

        void Start()
        {
            DontDestroyOnLoad(gameObject);
            gameObject.hideFlags = HideFlags.HideAndDontSave;
            _gcMs = Plugin.GcAssistMs.Value;
            try
            {
                var gc = typeof(UnityEngine.Scripting.GarbageCollector);
                ulong slice = UnityEngine.Scripting.GarbageCollector.incrementalTimeSliceNanoseconds;
                string msg = $"Game GC: incremental={UnityEngine.Scripting.GarbageCollector.isIncremental}, slice {slice / 1e6:0.##} ms";
                if (Plugin.GcSliceMs.Value > 0)
                {
                    UnityEngine.Scripting.GarbageCollector.incrementalTimeSliceNanoseconds = (ulong)(Plugin.GcSliceMs.Value * 1_000_000);
                    msg += $" -> {UnityEngine.Scripting.GarbageCollector.incrementalTimeSliceNanoseconds / 1e6:0.##} ms";
                }
                Plugin.L.LogInfo(msg);
            }
            catch (Exception e) { Plugin.L.LogWarning("Game GC slice: " + e.Message); }
        }

        void Update()
        {
            if (Input.GetKeyDown(Plugin.HudKey.Value))
            {
                Hud.EveryN = Hud.EveryN >= 3 ? 1 : Hud.EveryN + 1;
                Toast.Say($"Hitchless: HUD every {Hud.EveryN} frame(s)");
            }
            if (Input.GetKeyDown(Plugin.GcKey.Value))
            {
                NetGc.BatchMB = NetGc.BatchMB > 0 ? 0 : 128;
                Toast.Say($"Hitchless: .NET GC batching {(NetGc.BatchMB > 0 ? NetGc.BatchMB + " MB" : "off")}");
                Plugin.L.LogMessage($".NET GC batching {(NetGc.BatchMB > 0 ? NetGc.BatchMB + " MB" : "off")} (key)");
            }
            NetGc.Tick();
#if MODFIXES
            EmpIdle.Tick();
#endif
            WrapperReuse.Tick();
            TrampolineReuse.Tick();
        }

        void LateUpdate()
        {
            if (_gcMs <= 0) return;
            try
            {
                if (UnityEngine.Scripting.GarbageCollector.isIncremental)
                    UnityEngine.Scripting.GarbageCollector.CollectIncremental((ulong)(_gcMs * 1_000_000));
            }
            catch (Exception e) { Plugin.L.LogWarning("GC assist failed, turning it off: " + e.Message); _gcMs = 0; }
        }

        void OnGUI() => Toast.Draw();

    }

    internal static class Toast
    {
        static string _msg;
        static float _until;

        public static void Say(string msg)
        {
            Plugin.L.LogMessage(msg);
            if (!Plugin.ShowToggleMessages.Value) return;
            _msg = msg;
            _until = Time.realtimeSinceStartup + 3f;
        }

        public static void Draw()
        {
            if (_msg == null || Time.realtimeSinceStartup > _until) return;
            GUI.Label(new Rect(20, 60, 600, 30), _msg);
        }
    }
}
