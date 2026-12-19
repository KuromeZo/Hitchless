# Hitchless

> **BETA.** Tested on one PC (i5-14400F, RTX 4070 SUPER) with large modpacks (Nadir, Sanctum). It should work anywhere, but it has not been tested with every mod. If something breaks, **turn Hitchless off first** (disable it in your mod manager). If the problem goes away, report it here, not to the other mod's author. Please attach your `BepInEx/LogOutput.log`.
>
> Hitchless is a fan-made mod. It is not affiliated with 10 Chambers or with the authors of the mods it fixes.

**Client-side anti-stutter mod for modded GTFO.** It removes most of the short freezes ("hitches") that heavy modpacks cause, even on strong PCs. It does not change gameplay, weapons, enemies or the network protocol. Only you need it, and it works in any lobby, as host or client, with any modpack.

## Why modded GTFO stutters

GTFO is a Unity IL2CPP game. Mods are written in C# and talk to the game through a translation layer called Il2CppInterop. Many small things a mod does through that layer leave garbage behind in memory: reading a position, adding two vectors, checking whether an object still exists, or reading a timer.

- A big modpack creates **thousands of these garbage objects every frame**.
- From time to time the **garbage collector** has to clean all of it up. While it runs, the game freezes for 20–40 ms. That is the "micro-stutter" you feel, even at a high average FPS.
- Some mods also have specific slow spots, such as a 90 ms debug dump or waiting for the disk on the main thread.

Hitchless removes most of that garbage at the source and fixes the slow spots it knows about.

## Results

These were measured on a host in a heavy modpack, at 2560x1440 with ~100 enemies:

| | Before | After |
|---|---|---|
| Interop objects created per frame | ~4000 | ~230 |
| Mods' garbage collections | 1.3 per second | ~0.5 per second, each ~2 ms instead of 7–14 ms |
| Game garbage collection | every ~8 s | every ~25 s |
| Frames longer than 33 ms (2 min of play) | ~19 | 2–6 |
| Average FPS | 84 | 95–107 |

Your numbers will differ. Packs with more scripted mods gain the most.

## What it does

Every fix can be turned on or off in the config. You can use your mod manager's **Config editor** or open `BepInEx/config/KuromeZo.PerfTweaks.cfg`.

### Safety first
- Every replacement is **compared with the original result** on its first calls, bit for bit, 300–3000 calls per fix. It takes over only if every call matched. If any call differs, that fix **switches itself off** for the session and writes a warning to the log.
- Fixes for specific mods only apply if that mod is installed, and only if its code looks as expected.
- If another mod already patches the same method in an incompatible way, Hitchless leaves that method alone.

### CPU
- **PreferPerformanceCores** (on): on Intel 12th–14th gen CPUs with P-cores and E-cores, Windows sometimes moves the game's main thread onto a slow E-core. You see that as sudden drops from ~100 to ~40 FPS. This keeps the game on the fast P-cores, the same as "Set affinity" in Task Manager, but automatic. On other CPUs it does nothing.

### Less garbage (fewer GC freezes)
| Setting | What it does |
|---|---|
| `MathWithoutBoxing` | Mods' Unity math (Vector3/Vector2/Quaternion operators, Distance, Lerp, Mathf.Clamp/Min/Max..., transform.forward/right/up) is computed directly in C# instead of through a slow, garbage-making call. |
| `FastUnityNullChecks` | `obj == null` and `if (obj)` in mods are answered from the object's native pointer. |
| `TransformReadsWithoutBoxing` | `transform.position` and `transform.rotation` are read through Unity's native call. |
| `ClockReadsWithoutBoxing` | `Clock.Time` and `Clock.Tick` are read from their field. |
| `StateReadsWithoutBoxing` | Network state reads (`State` of replicators) are read from their field. This is checked per type. |
| `ReuseWrappers` | When a mod reads the same game object again (enemy, transform...), it gets the same C# object instead of a new one. |
| `ReuseWrappersInPatchedMethods` | Every game method that any mod patches used to wrap its arguments in new objects on every call. Those objects are now reused. |

### Fixes for specific mods
| Setting | Mod | What it does |
|---|---|---|
| `ReplayWritesDontBlock` | GTFOReplay | The game no longer waits for the previous replay write to finish. Writes are queued in order in the background. This helps a lot when the disk is busy, for example while recording video. |
| `ReplayItemCheckRewrite` | GTFOReplay | Checks items for changes with 1 state read instead of 5–8. |
| `ReplayProjectileErrorFix` | GTFOReplay | Stops hundreds of errors per fight about projectiles it never recorded. |
| `EmpIdleLights` | EOSExt.EMP | Pauses a light's EMP controller while no EMP is near it. A level can have hundreds of them, and each one ran every frame. |
| `WarrenNestDespawnDumpOff` | Warren.WorldEventAnimControl | Skips a debug dump on hive-nest despawn that froze the game for ~90 ms. |
| (always on) | MTFO | Rewrites its per-frame bioscan check so it no longer creates garbage. |

### Other
- **IdleMicWhenVoiceChatDisabled** (on): if in-game voice chat is set to *Disabled*, the voice-chat microphone pipeline stops running every frame. It also stops restarting after each long frame, and every restart was a 20–55 ms hitch.
- **HUD RenderEveryNFrames** (1 = normal): set it to 2 to redraw the HUD every second frame, which saves ~1 ms per frame at 1440p. Most people can't see the difference.

## Tips for smooth frames (no mod needed)
- **Turn on XMP/EXPO in your BIOS.** Many PCs ship with RAM running at a slow default speed. Modded GTFO depends heavily on CPU and memory speed.
- **G-Sync/FreeSync monitor:** turn it on in the driver, set VSync On in the driver and Off in the game, and cap FPS in the driver a few frames below your refresh rate.
- **Without VRR:** set a cap that divides your refresh rate evenly (for example 90 on a 180 Hz monitor) for perfectly even frames.

## Compatibility
- GTFO with BepInEx 6 (BepInExPack_GTFO). Client-side only.
- Works with or without GTFOReplay, EOSExt, Warren, MTFO and the other mods mentioned above.
- The log lists every fix that was installed and verified. Search for `Hitchless` in `LogOutput.log`.

## Feedback and source
Source code, issues and suggestions: see the GitHub link on this page. If a fix logs "differed" or "left as is", or anything looks wrong, please open an issue and attach your `LogOutput.log`.

## Building from source
Requires the .NET 6+ SDK and any GTFO mod-manager profile with BepInEx installed (used only for compile-time references):

```
cd src
dotnet build -c Release -p:BepInExDir="<path to profile>/BepInEx"
```

The output is `Hitchless.dll`. `tools/gen_mathfix.py` regenerates `MathFix.Generated.cs`.

## License
MIT
