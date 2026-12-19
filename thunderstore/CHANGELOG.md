## 0.13.0
- Removed all fixes that patched other mods (GTFOReplay, EOSExt EMP, MTFO, Warren). Hitchless now only changes the game/interop layer.

## 0.12.0 (first public beta)
- Renamed from PerfTweaks to Hitchless.
- Reuse interop wrappers in the trampolines of mod-patched game methods.
- More built-in types for wrapper reuse (damage, pickups, resource containers, weak locks/doors, inventory, backpack).
- Unity math without boxing (Vector3/Vector2/Quaternion/Mathf, transform axes), verified per method.
- Keep the game on performance cores on Intel hybrid CPUs.
- HUD redraw default back to every frame (set RenderEveryNFrames = 2 for extra FPS).
