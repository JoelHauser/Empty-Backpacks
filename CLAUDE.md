# DynamicBackpacks -- working notes for Claude

Worn backpacks look as full as they are. Client only, one BepInEx plugin, GUID
`com.mybutthasarash.dynamicbackpacks`. Purely visual: no item, grid, weight or profile data
is changed. Read `docs/ARCHITECTURE.md` first: it holds the verified game facts, the chosen
approach and why.

## SPT 5.0 port (this branch, `spt-5.0`): LEAVING OFF

**2.0.0** (2026-12-23): ported to SPT 5.0 (EFT 1.3.5, IL2CPP), built against `H:\5PT`. Released on GitHub as
v2.0.0, not Latest (4.1's 1.0.0 stays Latest). 4.1 lives on `main`; fixes made here stay here unless Joel asks.
The first build crashed the game (below). The release build (DLL 1E03E89B) ran in `H:\5PT` 2026-12-23: the log
shows a pack shaped from its bundle and no errors. The rest of the checklist below is not confirmed by Joel yet.

Checked offline: build, SPTushonka analyzer, jitcheck (0 invalid), icallcheck (0 unresolved), ptrtrap (0),
the bundle reader against an independent decode (602 of 602 meshes identical), the shape harness on every
5.0 pack (only Dragon Egg and F4's known 2-3 mm; the sport bag's Body mesh can't deform, same on 4.1).
Of `Core/`, only `BundleReader.cs` is new; the rest is 4.1's 1.0.0.

What differs from 4.1, and why:
- **Dirty hook.** `Grid.SetLayout(IntVec2, ...)` is inlined into its callers on 1.3.5, so a patch there
  misses removals. Patched instead: `PlaceItem`, `RemoveItem`, `RemoveAll`, `Resize`, `ClampSize`.
- **`LootItem.Init` has two overloads.** The empty one shares its native body with ~10,700 methods:
  never patch it. The target is picked by its `Item` parameter.
- **`BackpackSkin.Data` reads as a boxed copy.** Write a whole new value back.
- **`MeshPins`.** UnloadUnusedAssets does not see references held by a plugin, so swapped-out vanilla
  meshes and our own copies carry DontUnloadUnusedAsset while they are needed.
- **Dictionaries are keyed by `.Pointer`,** and each value holds its object so the address can't be reused.
- **Worker threads touch managed data only.** Even hashing a `Mesh` there would end the process, so the
  dropped-pack worker returns an array and the main thread maps it to meshes.
- **Every 1.3.5 pack mesh ships without a CPU copy**, and the graphics card
  can't be read: `AsyncGPUReadback` is stripped, and `Mesh.GetVertexBuffer` returns a raw engine pointer
  wrapped as an IL2CPP object, so using it ended the game (3 crashes at the raid's character screen,
  2026-12-23). `SPTStudy\tools\ptrtrap.cs` finds that fault in a built plugin.
- **`Core/BundleReader.cs`** reads the mesh from the pack's own bundle file instead (path from
  `item.Template.Prefab.path`, or SPT's `BundleManager` for mods), on a worker thread; `Game/MeshFiles.cs`
  rebuilds it with setters the game has compiled in, one mesh per frame. All 47 vanilla pack items have every mesh in
  their own bundle. LZMA or type-tree-less mod bundles are refused: that pack stays vanilla with a log line.
- **Settled bot packs** are looked at every 8th frame; everything else every frame.
- UnityPy 1.25.3 needs `tools/unity6.py` for the 1.3.5 bundles; the export scripts import it. Reader check:
  `Harness --bundles <bundle folder> <out>`, then `tools/check_reader.py <bundle folder> <out>`.

First run, look in `BepInEx\LogOutput.log` for:
- `First pack shaped: ...` (once per session, verbose or not). It should end in `read from its bundle`.
- `... could not be applied` (a patch failed), `stays vanilla: ...` (a mesh failed).
- `BackpackGunSlot found: guns on packs follow the bag's shape` (its 5.0 build, 2.0.2, has every member we use).
Then check: worn pack empty/full, no blink on item moves, a pack dropped and picked up, armour/rig changed,
the inventory preview, and a second raid (the pins).

## State (4.1 history)

- **0.1.0** (2026-12-20): first in-game run (FIKA install, Attack 2). Empty vs full clearly
  different, per Joel's screenshots.
  - Joel: BackpackGunSlot's gun is not shown on an empty bag. The cause is not yet logged.
- **0.2.0** (2026-12-20): every pack (geometric bag mode, GPU read-back), variety, BackpackGunSlot
  gun follows the surface, Fika reasoning (no packets needed).
  - Harness: all checks pass.
  - Installed in H:\SPT4.1.X FIKA and H:\SPT4.1.X 2026-12-20 (DLL 367788bc = zip). Not run in game.
- **0.3.0** (2026-12-20): dropped and world-spawned packs (UV line-up with the worn model, baked
  shared meshes, face-down shift) and the debug pack camera.
  - Offline worn and dropped tests pass.
  - Installed in H:\SPT4.1.X FIKA 2026-12-20 (57a1551e = zip); H:\SPT4.1.X still has 0.2.0. Not run in game.
- **0.3.1** (2026-12-20), from Joel's 0.3.0 run:
  - **Pack blink on every item move.** The game reloads the pack model on every contents change
    (SlotView: `item.ChildrenChanged` -> `LoadItem`, an atomic old-to-new swap). We shaped the new
    model only in LateUpdate, so it showed a frame as the full vanilla mesh. Now it is shaped inside
    `BackpackSkin.Init`, carrying the old model's emptiness and variety, then eases to the new state.
  - **Grey clothing in the pack camera.** First person never draws your own sleeves and torso, so
    texture streaming keeps their smallest mip. While the camera is on it pins those textures to mip 0.
    This cause is a hypothesis.
  - Installed in H:\SPT4.1.X FIKA 2026-12-20 (deff737e = zip). Not run in game.
- **0.3.2** (2026-12-20):
  - The blink is VANILLA (Joel saw it with the mod disabled). On every contents change, SlotView
    reloads the pack model and the swap shows, for you and for co-op players watching you.
  - Game/ReloadPatches: skip `SlotView.CreateItemAsync` when the backpack slot already shows a
    model of that same item. It is patched there because `LoadItem` is one line Mono may inline.
    F12 General > No pack blink (default on).
  - The heartbeat counts skipped rebuilds.
  - Built. Not installed (game was running).
- **0.3.3** (2026-12-20): grey arm in the pack camera picture (Joel: also with shaping off).
  - In first person, PlayerBody.UpdatePlayerRenders turns on the first-person `Hands` model and sets
    the third-person body to shadows only. The camera drew everything, including the first-person
    arms, which came out grey.
  - It now hides `BodySkins[Hands]` and draws the third-person body.
  - F12 Debug > Pack camera shows: PackAndBody / PackOnly.
  - Installed in H:\SPT4.1.X FIKA 2026-12-20 (bc8ff1bb = zip). Not run in game.
- **0.3.3 confirmed in game 2026-12-20 (FIKA):** Joel says all fixes are in.
  - Log: 28-34 pack rebuilds skipped per 5 s, so no reload churn.
  - Dropped Attack 2 at emptiness 0.95; F4 Terminator detected "lying face down".
- **0.3.4** (2026-12-20): Sanitar medbag and belt bag.
  - These are the only packs dressed with a plain `Skin` (no `BackpackSkin`, no armour/rig variants;
    every bundle was surveyed), so they were never attached.
  - The backpack-slot `CreateAndParent` postfix now attaches plain-skin LODs, and a `Skin.Unskin`
    prefix detaches them.
  - Dropped packs: any skin, but only items with a `BackpackTemplate`.
  - A front-worn bag (belt bag) is found with the pelvis bone (+Y is the wearer's front; every
    back-worn pack has its bag on pelvis -Y) and gets a 13 cm belly surface, so the belt never moves.
  - Offline harness passes.
  - Built. Not installed.
- **0.3.5** (2026-12-20): fill demo and a sharper pack camera.
  - Fill demo (`Game/FillDemo`): F12 Debug > Fill demo key (default Home) and cycle length. Your
    pack cycles empty-full-empty, with a new random load (item sizes and spots on an imaginary 5x7
    grid) each cycle, fed through `Variety.Weights`. Drawn only; the real items are never touched.
  - Pack camera quality Normal/High/Ultra (512/1024/2048 px):
    - supersampled and shrunk through mipmaps (deferred has no MSAA)
    - uses the main camera's rendering path
    - optional fill light, enabled only during its own draw
  - Includes 0.3.4.
  - Installed in H:\SPT4.1.X FIKA 2026-12-20 (1f8b0593 = zip). Not run in game.
- **0.3.6** (2026-12-20): BackpackGunSlot's gun shows in the pack camera.
  - BGS hides your own gun in first person (`WornMount.HideGun`) and stops `Follow` while hidden.
  - Around the pack camera's draw only, `GunOnPackCompat.ShowForCamera` un-hides your mounts (not
    ones hidden for distance), calls BGS's `Follow` (with the shape correction) and restores each
    gun renderer's own flag; `HideAfterCamera` puts everything back.
  - Built. Not installed.
- **0.3.7** (2026-12-20): F12 trimmed at Joel's request.
  - Only General > Enabled and Inventory preview, plus the Debug section, remain.
  - Your/Bot backpacks, Dropped and world packs, No pack blink, Packs, all of Look and Update delay
    are now `Fixed<T>` at their old defaults (Settings.cs).
  - The settings-change mesh rebuild is gone with them.
  - 0.3.6 (gun in the pack camera) stays in, though Joel said never mind it.
  - Installed in H:\SPT4.1.X FIKA 2026-12-20 (cc081d13 = zip).
- **1.0.0 released on GitHub 2026-12-20** (v1.0.0, Latest; the zip holds the DLL only). Same code as
  0.3.7; the installs still hold the 0.3.7 DLL, which logs 0.3.7.
- MOD-PAGE.md: the Forge text, with Joel's three GIFs (images/) side by side.
  - The compatibility lines (WTT-CAG, BackpackGunSlot, Fika) are not yet confirmed in game.
- Read the "Added in 0.2.0" and "Added in 0.3.0" sections of docs/ARCHITECTURE.md.

## Commands (PowerShell, not Bash)

```
scripts\pack.ps1 -SPTPath H:\SPT4.1.X            # build + zip into dist\ (never deploys)
scripts\pack.ps1 -SPTPath H:\SPT4.1.X -Install   # also install; refuses while EFT/server run
scripts\test-offline.ps1 -SPTPath H:\SPT4.1.X    # export real meshes, run Core checks, render PNGs to .work\png
```

## Rules for this repo

- `src/DynamicBackpacks/Core` must stay Unity-free: `tests/Harness` compiles it for net8 and runs
  it on meshes exported from the bundles.
- Judge a look change from `.work\png` renders before going in game. Check side **and** back views.
- Never ease off locally around a bad triangle: it leaves fins and bumps (tried and reverted).
  Ease the whole shape instead (`Deformer.TryBuild`).
- Never modify a vanilla mesh or a shared asset. Copies only, refcounted in `DeformedMeshes`.
- Hot-reload ready: `HotReloadTeardown` restores every pack and destroys every copy.

## In-game test plan for 0.1.0

1. F12 > Dynamic Backpacks > Debug: turn on Show fullness. Equip a Pilgrim.
2. Force fullness Empty / Half / Full. Look in third person or the inventory preview, from the
   side and from behind.
3. Turn Force off, fill and empty the pack, and watch the readout and the shape follow.
4. Change armour and rig (the four mesh variants). The shape must not pop to vanilla.
5. Read BepInEx LogOutput.log with Verbose logging on: "Built ..." lines show build ms per mesh.
