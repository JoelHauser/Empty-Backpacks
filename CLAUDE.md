# DynamicBackpacks -- working notes for Claude

Worn backpacks look as full as they are. Client only, one BepInEx plugin, GUID
`com.mybutthasarash.dynamicbackpacks`. Purely visual: no item, grid, weight or profile data
is changed. Read `docs/ARCHITECTURE.md` first: it holds the verified game facts, the chosen
approach and why.

## State

0.1.0 (2026-12-20): Phase 1 proof of concept.
- Builds against H:\SPT4.1.X with no warnings. The zip in `dist\` holds the DLL only.
- Offline harness passes on 36 mesh variants of 9 packs.
- **Installed in H:\SPT4.1.X FIKA 2026-12-20 (DLL 72094148 = the zip). Never run in game.**
- Default scope is the Pilgrim only.
- Pushed to github.com/JoelHauser/Empty-Backpacks `main` (d3860ab). No release yet.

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
