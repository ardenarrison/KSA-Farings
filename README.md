# Procedural Fairings for Kitten Space Agency

Kerbal-style procedural fairings for KSA (tested against KSA v2026.12.7.6067 with StarMap 0.5.4).
You place a fairing base under your payload, then shape the fairing section by section in the
vehicle editor. The shell is drawn, weighed and included in the aerodynamics. It jettisons
on a sequence (stage), from a button, or automatically above an altitude you choose.

## Install

Requirements: KSA, the StarMap mod loader, and the .NET 10 SDK plus Python 3 (both only needed to build).

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1
```

The script generates the meshes, builds the DLL, copies `mod/ProceduralFairings` to
`Documents/My Games/Kitten Space Agency/mods/ProceduralFairings`, and enables the mod in that folder's
`manifest.toml`. Start the game **through StarMap**, because without it the plugin DLL does not load.

To remove the mod, run `install.ps1 -Uninstall`.

## Use

1. In the vehicle editor, open **Structural** or **Cargo** and place **ProceduralFairings_Base1W**
   (1 m), **ProceduralFairings_Base2W** (2 m) or **ProceduralFairings_Base3W** (3 m). The scale gizmo works too, because the fairing scales
   with the base.
2. **Build the shell with the mouse.** A new base has no shell. As soon as you place it on the
   vehicle, build mode starts:
   - Move the mouse up and down to set the height of the next section, and toward or away from
     the center line to set its width. A green outline and a live preview follow the mouse.
   - Left-click to add that section. Widths close to the previous section or to the base snap
     to it, so straight walls are easy.
   - Move the mouse close to the center line and the outline turns orange. Clicking then closes
     the nose and ends build mode.
   - **Backspace** removes the last section. **Enter** or **Esc** stops building and keeps what
     you have (an open-topped fairing).
   - The whole build is one undo step. Use **Rebuild with mouse** in the window to redo it.
   Attach the payload to the base before or after building.
3. Select the base. The **Procedural Fairing** window opens:
   - **Profile canvas**: drag the blue points to reshape the fairing. The bottom point stays on the base.
   - **Points**: type exact heights and radii. Use **+** to insert a point above a row and **x** to delete one.
   - **Generate shape**: build a full profile from base radius, body radius, flare length (for a
     bulbous fairing wider than the base), body length and nose (tangent ogive, elliptical, cone,
     power 1/2, or open). Then press **Apply generated shape**.
   - **Fairing options**:
     - **Petals**: 2, 3, 4, 6, 8 or 12.
     - **Skin density** (kg/m²): sets the mass.
     - **Jettison in sequence**: the sequence/stage number that releases the fairing.
     - **Auto-jettison above (km)**: releases the fairing automatically above that altitude.
     - **Cutaway view**: hides half the petals in the editor so you can see the payload.
4. In flight, a **Fairings** window lists each attached fairing and has a **Jettison** button.

Profile edits support the editor's undo and redo. The shape, petals, density, sequence,
auto-jettison altitude and jettisoned state are all saved with the vehicle and in game saves.

## How it works

| Concern | Approach |
|---|---|
| Mesh | KSA uploads all meshes into one GPU buffer at load time, so the mod cannot create meshes at runtime. `tools/gen_assets.py` bakes 201 small "ring wedge" meshes instead. Each is a 15° slice of a unit truncated cone, with top/bottom radius ratios from 0 to 1 in steps of 0.005. At runtime each profile section uses 24 wedges, each placed and stretched by a matrix. A section that widens upward is drawn as a flipped narrowing section. Radius error at section joints is under 2 mm per metre of radius. |
| Look | Uses the stock `CoreFairingA` material, with UVs pointing at a white panel area of its texture atlas. The base ring reuses the stock petal-base meshes. |
| Rendering | Harmony postfix on `PartTree.UpdateRenderData` / `ComposeRenderData` adds the wedge instances to the stock part renderer. They get the same lighting, shadows and reflections as other parts. |
| Mass | The module implements KSA's `IInertMass`: thin-shell mass and inertia = skin area × areal density, scaled with the part. After jettison the mass is zero. |
| Aerodynamics | KSA builds a vehicle's aero body from colliders. A prefix on `AeroMeshSource.Gather` adds one convex hull per section (a solid frustum), so the fairing shields its payload and has its own drag. The hulls are removed on jettison. |
| Saving | A `ProceduralFairing` element is registered in the game's `PartInstance` XML overrides before the save serializers are built, from StarMap's *before main* hook. |
| Staging | The module implements `ISequenced`, so it fires with whichever sequence number you assign. |

## Layout

```
mod/ProceduralFairings/      the installable mod (mod.toml, XML, Meshes/, ProceduralFairings.dll)
src/ProceduralFairings/      C# plugin source (StarMap + Harmony)
tools/gen_assets.py          generates the ring-wedge GLB and ProceduralFairingsRings.xml
install.ps1                  build + install / uninstall
```

To build only: `python tools/gen_assets.py` and then `dotnet build src/ProceduralFairings -c Release`.
If the game or StarMap is installed somewhere else, pass `-p:KSADir=...` and `-p:StarMapDir=...`.

## Known limitations

- **Petals are visual debris.** A jettisoned petal swings open on its hinge, drifts away for 6 seconds
  and then disappears. It does not become a physics object or collide with anything.
- **Collision.** The shell has no physics collider (the base does). Parts cannot rest on the shell.
- **Sequence list label.** In the staging list the fairing shows the generic "--" code, not its own icon.
  Set its number in the fairing window; it still fires with that sequence.
- **Cutaway side.** Cutaway always hides the same half (−Z side). Rotate the camera if the payload is hidden.
- **Interstage use.** The profile is open-topped only if the last point has a radius above 0. The mod
  does not attach the fairing to a second base.
- The mod patches internal game methods, so a KSA update can break a patch. Failures are logged as
  `[ProceduralFairings] patch '...' failed` in `My Games/Kitten Space Agency/logs`. The rest of the mod
  keeps running.

## License

Copyright 2026 Arden Arrison. Licensed under the [Apache License, Version 2.0](LICENSE); see also
[NOTICE](NOTICE). This covers everything in this repository: source code, scripts, the generated
meshes and XML, and the release builds.
