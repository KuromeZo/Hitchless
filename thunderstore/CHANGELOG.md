## 0.12.0
- Reuse interop wrappers in the trampolines of mod-patched game methods (about half of the remaining wrappers gone).
- More built-in types for wrapper reuse (damage, pickups, resource containers, weak locks/doors, inventory, backpack).

## 0.11.0
- Unity math without boxing (Vector3/Vector2/Quaternion/Mathf, transform axes), verified per method.
- Keep the game on performance cores on Intel hybrid CPUs.
- Optional incremental GC slice setting.
- Test keys default to None.
