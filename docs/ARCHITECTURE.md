# Dynamic Backpacks: research and architecture

Target: SPT 4.1.x (EFT 0.16.9, Unity 2022.3.43f1), compiled against `H:\SPT4.1.X`. Everything
below was checked against that install's `Assembly-CSharp.dll` and item bundles. Nothing is
assumed from older versions.

## 1. What the game does (verified)

### Worn packs
- A pack bundle holds two prefabs: `DressPrefab` (worn) and `LootPrefab` (dropped).
- The worn model is a `SkinDress` with one `BackpackSkin` per LOD (`_lods`). `SkinDress.Init(PlayerBody)`
  calls `BackpackSkin.Init(Skeleton, PlayerBody)` for each LOD. That is the single path for every
  body: your player, bots, bodies, and the character preview on the inventory screens.
- `BackpackSkin : CustomSkin<BackpackSkinData>`. `Skin` (`Diz.Skinning.Skin`) holds the
  `SkinnedMeshRenderer`, `_bonePaths` and `_rootBonePath`. Bundles leave the renderer's bones empty,
  and `Skin.Init(skeleton)` binds them to the wearer's skeleton by path.
- `BackpackSkinData` is a **struct** of four meshes: `Body`, `Armor`, `Vest`, `ArmorVest`.
  `BackpackSkin.Init` binds the ArmorVest and TacticalVest slots and writes
  `SkinnedMeshRenderer.sharedMesh = Data.<variant>` whenever either changes. Assigning
  `sharedMesh` directly would therefore be overwritten. The data is per instance.
- `BackpackSkin.Unskin()` (declared there) runs when the model is put away.
- Reaching the item: `PlayerBody.SlotViews[EquipmentSlot.Backpack].ContainedItem.Value`.

### Pack meshes (all 41 vanilla pack bundles surveyed, `docs/vanilla-pack-survey.csv`)
- None has blend shapes. All are CPU-readable and have one sub-mesh.
- Worn meshes `*_Body_lod0/1` and variants `*_AR_`, `*_CR_`, `*_CR_AR_` are 1.2k to 15k vertices,
  skinned to about 10 bones: Spine1-3, Collarbones, Upperarms, Neck, Pelvis and a dedicated
  **`Base HumanBackpack`** bone.
- **The bag is on the Backpack bone; the harness is on the spine.** In 41 of 43 worn meshes, 43-90%
  of vertices are mainly on the Backpack bone. Shoulder straps, hip belts and the back panel's contact
  surface are on Spine1-3. This gives a free and reliable flexible/rigid mask.
- Most meshes are Z-up, with +Y pointing away from the wearer. The back panel is at y ≈ 0.04-0.10 and
  the outer face at y ≈ 0.28-0.56. The **6SH118** and **Vertx Ready Pack** are authored in another
  orientation, so axes must come from the skeleton, not be assumed.
- **Sanitar medbag** and **Tactical sling** have nothing on the Backpack bone (sling bags), so the
  generic system leaves them vanilla. **Drawbridge** did not parse offline and is untested.
- Dropped packs are separate static meshes (`*_Drop_lod0/1`, `MeshFilter` + `MeshRenderer`), with
  separate low-poly `*_SHADOW` caster meshes and a `*_COLLIDER`.

### Inventory
- `CompoundItem.Grids` is a `Grid[]`. `Grid.Layout` (`IReadOnlyList<bool>`, size width x height) is
  the game's own occupancy map. `Grid.SetLayout(IntVec2, LocationInGrid, bool, bool)` writes it
  for every add and remove (rotation included), and grows stretching grids. `Grid.ClampSize`
  shrinks them.
- `SetLayout` also runs during the game's own "lift, test, put back" checks (`Grid` lines ~690-767).
  It is harmless for an observer: the occupancy ends unchanged.
- `ItemController.AddItemEvent` / `RemoveItemEvent` exist per owner (player, corpse, loot).
  They were not used, because the grid funnel catches every route: UI, bots, network, other mods.

## 2. Approaches considered

| Approach | Verdict |
|---|---|
| Scale the Backpack bone | Rejected: uniform scale, and it moves straps and attachment points. |
| Rewrite vertices every frame (CPU) | Rejected: per-frame cost per pack, and GC pressure. |
| Swap between pre-made meshes | Possible fallback for dropped packs. It has no smooth motion and costs memory per level. |
| Custom shader | Rejected: it replaces the game's materials and breaks other graphics mods. |
| **Runtime blend shape on a shared copy** | **Chosen.** |

**The chosen approach:**
- Each vanilla mesh gets one copy with an added "empty" blend shape. Every instance shares that copy
  and sets only its own `SetBlendShapeWeight`. The game's own GPU skinning applies it, and
  animation, LODs, lighting, shadows and materials are untouched.
- A full pack sits at weight 0. Unity skips zero-weight shapes, so a full pack costs nothing.
- To swap meshes, `BackpackSkin.Data` is replaced on the instance with the copies. The game's
  armour/rig binding keeps working and now chooses between copies. Restoring puts the original
  struct back, so the vanilla mesh is never modified.

## 3. Architecture

```
Core/            pure C#, no Unity: runs in game and in tests/Harness on exported meshes
  V3, M3           small vector / matrix types
  MeshInput        mesh data the deformer reads (positions, normals, tangents, weights, bind poses, bone names)
  PackFrame        bag axes + size from the skeleton: up = spine, back = perpendicular to the
                   collarbones toward the bag, measured with percentiles
  DeformProfile    parameters (min depth, base keep, padding, sag, narrow, folds, rigid part size, intensity)
  Islands          welded connected components; RigidFit = best rotation (Horn's quaternion)
  Deformer         builds the empty shape (2 frames: 50% and 100% empty)
Game/            Unity / EFT side
  Patches          BackpackSkin.Init (attach), BackpackSkin.Unskin (detach), Grid.SetLayout +
                   Grid.ClampSize (mark the parent pack dirty). All four are observers.
  Fullness         occupied / total cells over Grid.Layout of every grid of the pack
  DeformedMeshes   one copy per vanilla mesh: shape computed on a worker thread, blend shape
                   added on the main thread, refcounted, swept when unused or when the vanilla
                   mesh unloads
  WornPack         one BackpackSkin instance: swaps Data, eases its weight
  PackTracker      registry, debounce, per-kind switches, per-frame ease
Settings, Plugin (F12, debug readout, hot-reload teardown)
```

### The deformation (Core/Deformer)
In the bag's own frame (u right, v up, w away from the wearer, measured from the back panel):

- **Depth.** `w' = panel + D·(s·t + (1-s)·P·(1-e^(-t/P)))`, where t is the normalised depth and P the
  padding layer.
  - Its derivative is always positive, so no part of the bag can pass through another.
  - The layer next to the back panel keeps its shape.
  - The slope s is chosen so the outer face keeps `MinDepth` at the top and `MinDepth + BaseKeep`
    at the base. Things settle at the bottom and the base panel holds its shape.
- **Sag.** The outer, upper part drops, in proportion to height times depth.
- **Narrow.** The outer part pulls in toward the centre line.
- **Folds.** Shallow horizontal creases that only push inward. They fade at the top and bottom
  seams and are strongest at the outer face.
- **Sag and folds grow with emptiness².** A half-full pack keeps its shape and only slims.
- **Harness.** Each vertex follows the field in proportion to its weight on the Backpack bone, so
  the harness does not move. This is checked to be exactly 0 mm.
- **Hardware.** Separate parts under 7 cm (buckles, zipper pulls, clips) move as rigid bodies:
  the best rotation plus translation matching the field, so they are never squashed.
- **Normals and tangents** come from the field's Jacobian (the cofactor matrix), not from
  recomputing. UV and normal seams stay seamless.
- **Safety.**
  - If any non-sliver triangle would turn over, the whole shape is rebuilt with gentler folds, then
    lower intensity, and finally given up (vanilla).
  - Local easing was tried and rejected: it leaves bumps.
  - Unreadable meshes, missing bones and failed builds all leave the pack vanilla.

### Fullness and updates
- `fullness = occupied cells / total cells` over all of the pack's grids.
- Shown: `min + (1 - min)·fullness`. The blend weight is `100·(1 - shown)`.
- The grid patches mark the pack dirty. After `Update delay` (0.15 s) with no further change, the
  pack is measured once. A burst of moves is therefore one update.
- The weight eases toward its target (exponential, ~95% after `Transition`).
- It snaps on attach and on settings changes, so bots don't visibly morph when they spawn.
- The pack item is re-read from the slot once a second, for pooled models.

## 3b. Added in 0.2.0

### Every pack
- **Packs without a Backpack bone** (all WTT-CAG packs, vanilla Tactical sling and Sanitar medbag)
  are skinned to the whole body skeleton, with the bag on Spine2/3. `PackFrame.TryMeasureAny`
  handles them geometrically:
  - The bag is torso-skinned geometry more than 4 cm behind the spine line (vanilla back panels
    sit at 5-7 cm). The field never moves anything in front of the panel, so straps stay.
  - If the bag's centre is more than 35 degrees off the back direction, it is squeezed toward the
    body instead.
- **Meshes with no CPU copy** (all WTT-CAG packs) go through `GpuMeshCopy`:
  - Every vertex stream and the index buffer are read back from the GPU once, asynchronously.
  - They are rebuilt byte for byte into a readable mesh with the same layout, sub-meshes, bind
    poses and bounds.
  - The copy is checked against the original's bounds and bone weights before use.
  - Not yet seen working in game.
- Slivers under 25 mm2 no longer force a bag to ease off (high-poly modded packs are full of them).
- The harness covers vanilla, sling and WTT-CAG meshes. The Drawbridge bundle does not parse
  offline (UnityPy), so it is untested.

### Variety (Core/Variety.cs)
- Each copy carries six single-frame variation shapes besides "empty": SlackLeft, SlackRight,
  SlackTop, BulgeLow, LumpsA, LumpsB.
- Per pack, their weights come from the contents. `Fullness` lists each item's centre and cells per grid:
  - Contents to one side slacken the other side.
  - Big items (4+ cells) make the bag lumpy and the base fuller.
  - A stable FNV hash of the pack's item id nudges every weight, so identical loadouts still differ.
- Variety is strongest half full; a full pack keeps its vanilla silhouette.
- The weights are cached per pack and recomputed only when the contents change.
- Safety: the worst mixes (every variation at full, on top of each emptiness) are flip-tested.
  Variety, not the empty look, is what eases off.

### Fika
- Fika gives each client every other player's full profile and replays their inventory operations
  as real game operations (`FikaClient.HandleInventoryPacket` -> `CreateOperationFromDescriptor`,
  read 2026-12-20 at 32d65f7).
- So `Grid.SetLayout` fires on every client, and each one measures the pack itself. Variety uses
  only synced data (item ids, grid positions) and no randomness, so every client sees the same bag.
- No packets are needed, but every player needs the mod.
- Not tested: `H:\SPT4.1.X FIKA` does not actually contain Fika.

### BackpackGunSlot (Compat/GunOnPackCompat.cs)
- Gun on pack picks its tie points from vanilla vertex positions and moves the gun with bones only.
- A postfix on `Mount.Follow` adds the blend shapes' displacement at those points
  (`Deformer.DeltaAt`, which matches the mesh to under 0.5 mm on bag vertices, as checked in the
  harness) and turns the gun with the line between them.
- It is a soft dependency, resolved by name; a missing name logs one warning and the compat stays off.
- The verbose heartbeat prints each mount's own status line.

## 3c. Added in 0.3.0

### Dropped and world-spawned packs (Game/DroppedPacks.cs)
- A pack's prefab root is a `DressItem` with `LootPrefab` ("Loot") and `DressPrefab` ("Skin")
  children; `EnableLoot` switches between them. So a pack lying in the world still holds its
  inactive worn model, even if nobody ever wore it.
- All dropped meshes (LOD0/1 and the SHADOW casters) sit untransformed under "Loot" and share
  one space. The collider is never changed.
- **Orientation from texture coordinates.** Worn and dropped models share a texture, so matching UVs
  gives point pairs, and a trimmed Horn fit gives worn ≈ R * dropped + T (`Core/Registration`).
  - Shape-only matching (24 axis rotations plus ICP, `tools/register.py`) was tried first and
    rejected: it could not tell back from front on half the packs.
  - Fit error is 0-56 mm, because dropped models are modelled stuffed, but the orientation is clear.
- `PackFrame.TryForDropped` keeps the worn axes and back panel and re-measures size.
  `Deformer.TryBuildDropped`: every vertex is bag, and the panel side never moves.
- **Baked meshes.** Static meshes cannot blend, so states are baked into mesh copies:
  - Emptiness is quantized to 1/40 and variety weights to 1/10.
  - Copies are shared by every dropped pack in the same state, and refcounted; unused copies are
    destroyed after 10 s.
  - The state snaps, with no easing.
- **Lying face down** (Back pointing down): the bake shifts the whole bag by the outer face's
  collapse, so the front stays on the ground.
- Meshes without a CPU copy go through `GpuMeshCopy` (the bone-weight check is skipped for static meshes).
- BackpackGunSlot's loose-pack gun re-measures when the mesh changes, so it should sit on the
  baked surface without help. Unverified.
- Harness: `Harness --dropped <worn dir> <drop dir> <out>`. All 8 tested pass (6 vanilla, 2 WTT-CAG).

### Debug pack camera (Game/PackCamera.cs)
- F12 Debug > Pack camera / view / size: a corner view of your own pack.
- Its camera renders into a texture only while switched on.
- Your body's renderers are shown to that camera only, even if first person hides them, and are put
  back after it draws.

## 4. Status against the roadmap (0.1.0)

| Item | State |
|---|---|
| Phase 1: rendering + inventory systems identified | Done (above) |
| Phase 1: fullness calculation | Done, `Grid.Layout` |
| Phase 1: convincing empty/full on one pack | Done offline for the Pilgrim; **not yet seen in game** |
| Phase 1: debug control | F12 Debug > Force fullness, Show fullness |
| Phase 2: events, interpolation, profiles, lifecycle, F12 | Mostly in. Per-pack profile *files* are not yet loaded; one generic profile drives every pack, tuned by F12 Look |
| Phase 3+: per-pack tuning, dropped packs, distance LOD, compartments, modded packs (GPU readback), profile tool, Fika | Not started |

Default scope is **Pilgrim only**, per the roadmap's "one backpack first" rule.
`Packs = AllPacks` turns on the generic system for every pack, and is marked experimental.

## 5. Known limits and open questions
- **Texture compression.** Empty side panels compress to ~40% along the depth, so their texture
  compresses too (harness edge ratio p1 ≈ 0.4). The folds hide some of it. Whether it reads as
  wrong in game is the first thing to check.
- **Lid pockets** (Pilgrim, 6SH118) flatten with the main bag. Per-compartment profiles (phase 5)
  are the fix.
- **Dropped packs** use different meshes with no bones, so they need their own frame (phase 4).
- **Hidden information.** A bot's pack shows its fullness from a distance. Discrete steps for
  others are planned with the distance work (phase 4).
- **Performance.** First use of a pack type builds 8 meshes, on a worker thread at 1-20 ms each.
  Per-frame cost is only packs still easing. Nothing has been measured in game yet: baseline and
  comparison are still to do.
