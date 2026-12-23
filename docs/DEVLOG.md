# Studio Soft Body 0.3.0

Replaces the external Python/CUDA worker with an in-process solver.

- `C2FastSoftSolver.cs`: XPBD soft body (no Unity dependency). Goal springs to the
  animated pose, edge and volume constraints, relative gravity, contacts.
- `C2FastSoftBackend.cs`: `IC2DeformationBackend` on a background thread; converts
  the host collision snapshot to spheres/capsules/triangles; reads live material.
- `tests/FastSolverHarness.cs`: offline check on the real bank.

Build: see the README (since 0.3.8, `StudioSoftBody.csproj`).
Config section `[Solver]`: engine toggle, substep rate, friction, contact margin,
volume preservation, parallel solve.

## 0.3.6: one-sided prop contacts

A Studio item (distance-grid prop) now pushes the breast only from outside. A prop that is
inside the tissue, placed there or pushed through the skin, is ignored where it is inside,
so moving it no longer drags the breast from within. Hands (spheres/capsules) and bodies
(meshes) are unchanged.

Per node and prop the solver keeps a contact history (`C2FastSoftSolver.Collide`):
- Skin contact from outside starts shallow (props sweep through the substeps) and does
  not push the skin outward. It can spread to neighbouring skin and to the first layer of
  interior nodes next to touched skin.
- Inside: a new contact deeper than 6 mm plus this substep's motion, an interior node
  reached with no touched skin next to it, or a node whose touching neighbours mostly
  have the prop inside. A contact that began from outside is never released while it
  lasts, so pressing from outside never turns into "inside".
- The marks clear when the node is 3 mm outside the prop.
- Rendered skin (`ProjectSkin`) follows its solver node: no push where the node has the
  prop inside, and never strongly outward.

Switch: config `[Solver] One-sided prop contacts` (default on; read at startup), `C2FastSoftSolver.OneSided`. Tests: `tests/InsideHarness.cs`
(dildo placed inside or pushed in, then moved), plus the existing harnesses; results in
`tests/onesided-results.txt`.

### 0.3.6: pushing without going in

User priority: as close as possible to "a prop can never penetrate". Two causes of props
going into the breast under a firm push, both present in 0.3.5:
- Skin slid round a moving prop: friction only damped each node's own tangential motion.
  Now friction is measured against the prop's surface motion (sweep pose at the start and end
  of each substep), and its strength grows with how hard the tissue is pressed: contact
  friction (.35) up to 15 mm from the animated shape, full grip (`[Solver] Prop grip under
  pressure`, default 1) from 45 mm. Deeply pressed skin is carried by the prop.
- The deviation clamp (2 x surface deformation, 93.5 mm for the user) pulled pressed skin
  back through the prop. Nodes a collider pressed in the last contact pass now have a 30 cm
  safety cap instead (`C2FastSoftSolver.PressedDeviation`); the rest keep the normal limit.
Test: `tests/PushHarness.cs` (dildo pushed 8/12/16 cm from the middle, below, above and at
the nipple, slow and in 0.4 s; user's live settings). Results: `tests/push-results.txt`.

### 0.3.6 rev 3: friction instead of glue

Rev 2's grip removed a fixed share of the slip relative to the prop every substep, so even
grip 0 (contact friction .35) acted like glue (8 substeps a frame), and the setting was only
read at startup. Rev 3 uses position-based Coulomb friction for Studio items: the tangential
slip relative to the prop surface this substep is cancelled up to mu x the push the prop gave
the node this substep (`Region.PushAcc`). mu rises from the contact friction to
`PropGrip x 2` as the node is pressed 15 -> 45 mm from its animated shape. Setting
`[Solver] Prop grip under pressure` (0..1, default .25) applies immediately.
Rub test (pressed 4 cm, slid 8 cm): skin dragged 30 / 36 / 66 / 79.5 mm at grip 0 / .25 / .5 / 1
(0.3.5: 4 mm, but pushes went through). 16 cm pushes are held at every grip value.

### 0.3.6 rev 4: inspection wireframe follows the body

The overlay drew the solver nodes where the body was when the step was solved (1-3 frames
earlier), so the wireframe and pins trailed the body in fast motion; the skin never did
(it is applied as an offset on the current pose). The debug frame now carries the reference
nodes it was solved against (`ReferenceNodes`); `IC2DebugFramePresenter.PresentDebugNodes`
binds this frame's captured pose to nodes on the main thread and draws
current reference + (solved - reference). Falls back to the raw nodes if the capture does not
match the bank. Display only.

### 0.3.6 rev 5: rest mode (simulate only on contact)

Config `[Solver] Simulate only on contact` (default on, applies live; `C2FastSoftBackend.ContactOnly`).
- Deformation only (solver `C2FastSoftParams.DeformationOnly`): no relative gravity, no absolute
  (world) damping, and node velocities keep their offset from the animated motion across frames,
  so the body's own movement causes no sag, lag or jiggle; the tissue follows the animated (native,
  incl. bone-physics plugins) shape except where pressed. Offline: 6 cm 2.5 Hz bounce 0.0 mm
  (was 16.7), contacts unchanged.
- Sleep (`C2SoftMeshContact`): when every backend reports `IC2RestState.Resting` (no contacts,
  every node within 0.5 mm and 1 cm/s of the animated shape) and no collider is within 3 cm of
  the breast spheres for 30 frames, the host restores the native skin, clears submissions
  (generation bump) and stops capturing, exporting collisions and simulating.
- Wake: every 2nd frame while asleep a probe exports colliders only in the two breast spheres
  (from the last capture, carried by the nearest cf_j_bust01_L/R or cf_j_spine03 bone) plus 3 cm;
  any sphere/capsule, prop, surface or other-character vertex within 3 cm wakes it, and the solver
  restarts from the current animated shape (no pop).
- Self contact is own hands/fingers only (the existing own-hand colliders); own arms/thighs are
  not colliders.

### 0.3.6 rev 6: other characters as bone capsules, primitive candidates

User: contact with another character lagged/stuttered the soft body (Studio fps fine). Live: the
male's skinned mesh gave 11,006 triangles in the collision box; worker 15.4 ms/frame at rest,
main thread ~12 ms (character bake/export ~3.4 ms). Offline (tests/MeshPerfHarness.cs): a dense
body mesh touching costs 13.5 ms per step (candidate search grows with tessellation).
- `C2BoneCapsules` (main thread): every other character becomes capsules along its bones,
  measured once by CPU-skinning its body/face/penis/testicle meshes (radius = 55th percentile of
  the skin distance per bone segment; torso = two side-by-side capsules per spine segment;
  head and testicles spheres; penis chain cm_J_dan1xx_00, shown only while o_dankon is visible).
  Re-measured when the body mesh changes. Config `[Solver] Characters as simple capsules`
  (default on, live). The exporter then skips character mesh capture and the backend ignores
  deforming meshes.
- Solver: per frame, each node keeps the spheres/capsules within 4 cm (`PreparePrimitiveCandidates`);
  contact passes test only those. 40 capsules touching: 3.0 ms per step vs 2.35 ms with nothing.
- Mesh candidates per node capped at the 12 nearest triangles (`MaxCandidates`).

### 0.3.6 rev 7: left and right breast collide (where pressed)

Live (paizuri pose, user's scene): the breasts overlapped each other up to 30 mm (native animation
28-30 mm), hiding the shaft; the shaft capsules themselves held (0 mm inside, tissue pushed 17 mm).
Solver now keeps the two breasts apart: once per frame each region gets the other's outer faces
at frame start (grid, 6 nearest per skin node within 2 cm, `PreparePartner`); in contact passes a
skin node inside the other breast resolves half its frame-start overlap (both sides -> they meet),
at most 0.3 mm per pass (eases in). Only within 8 cm of a sphere/capsule/prop/mesh contact
(`MarkNearExternal`): the native cleavage overlap at rest (~9 mm) is left as is, so waking does
not pop and rest mode still settles. Not counted as contact. Config `[Solver] Breasts collide with
each other` (default on, live). Squeeze test (tests/SqueezeHarness.cs): contact-induced overlap
14 mm -> native-only residual; +1.5 ms per step offline while active.


### 0.3.6 rev 8b: capsules sweep and grip like props (lifting from below)

(Rev 8, a kinematic whole-breast "carry" offset, was rolled back: the user found it strange. Kept
as C2FastSoftSolver.cs.rev8-carry.bak for reference only.)

Cause of the shaft sinking into the underside (tests/ShaftLiftHarness.cs): capsule contacts had no
friction against the capsule's own motion, so the tissue in front of a rounded end slid off round
it and parted (nodes ended on the shaft's sides at their old height); a 6 cm push left a 59 mm
pocket and lifted nothing. Stiffer tissue or more substeps did not change that.

Now capsules sweep from last frame's pose through the substeps (each matched to last frame's by
radius and nearest end points, `MatchCapsules`; the near list changes between frames) and use the
props' Coulomb friction against their surface motion (`CapsuleFriction`, mu from the contact
friction up to `Prop grip under pressure`). Skin an advancing end presses rides on it, the tissue
above is carried and compressed, the breast's top rises. Local physics only; no new setting.

Offline (2 cm shaft from below, 3/6/9 cm): pocket 28/59/94 -> 22/36/46 mm, underside around the
shaft rises 2/1/-4 -> 8/24/44 mm, tissue above the tip carried up instead of parted; released,
settles to 0.1 mm in 1 s. Hand-like capsule pressed 2 cm and slid 8 cm: nipple dragged 6 -> 24 mm
(grip 0.10). All other harnesses identical to rev 7 (Fast ALL PASS, Deform, Lift, Inside, Push);
squeeze gap 29.9 -> 28.2 mm; 40 capsules 3.45 ms/step.

### 0.3.6 rev 9: the breasts' own overlap is taken out (Gentle breast separation works)

The Contact tab's "Gentle breast separation" (toggle, Near-contact spacing, Separation strength)
was not read by the fast solver at all; rev 7's contact separation (F1 Solver "Breasts collide
with each other") acted only within 8 cm of a collider. Live, Kashima's animated shapes overlap
12.7 mm at the cleavage (26 + 22 skin nodes), solved 10.3 mm. Pushing the two goals apart every
step everywhere only reached 9.8 mm and jittered (0.03 m/s).

Now (`PrepareNativeSeparation` / `NativeSeparation`, once per frame before the regions solve):
every node of one breast inside the other's animated shape gets its target moved out along the
other surface's normal by half the overlap plus half the spacing (times strength / 0.5, capped at
1), two passes (the second against the other breast's corrected shape); nodes merely close are
left alone. The corrected shape is also the rest shape for edges and volumes (goals alone lose to
the stiff tissue: 0.0 mm moved). Reused while the animated shapes move under 0.5 mm. Panel wired:
toggle (with F1 "Breasts collide"), spacing -> SeparationGap, strength -> SeparationStrength.

Offline (bank rest pose, overlap 14.3 mm): rest 2.4 mm (1 node per side), steady; squeeze 9.7 ->
0 mm. Step cost unchanged with a still pose (cached). Fast harness: with separation off ALL PASS;
on, "settled deviation" is the constant 9 mm separation (by design). Others unchanged.
Rest mode: a breast held apart deviates from its animated shape, so while the animated shapes
overlap the soft body stays awake (the breasts touching each other counts as self-contact).

### 0.3.6 rev 10: clothes follow the skin

Her own clothes (tops, bras, anything in her clothing slots) used to keep their native shape while the
skin underneath was dented or squeezed, so hands sank into the fabric. Now:

- When the body first shows a deformation, each garment vertex near the breasts is tied to its 4 nearest
  body skin vertices (native pose, inverse-distance weights). Cloth within 1.5 cm of the skin follows fully;
  the share fades to zero at 3.5 cm, so loose cloth and the far side of a garment stay native.
- On every new body display, the garment vertex takes the same world offset, converted to its own bind
  space, and is written to a private copy of the garment mesh. Copies of a seam vertex move together, and
  normals turn with their faces, so dents shade as dents.
- Garments return to native whenever the body does (rest mode, reset, deformation off). A garment that is
  swapped or reloaded is released and bound again.
- Config `[Solver] Clothes follow the skin` (default on), applies immediately.
- `C2GarmentFollow.cs`. Her own clothes never act as colliders on her breasts, so there is no feedback.

### 0.3.6 rev 10b: cloth keeps its clearance

Live on Kashima the bra sits 0.3-1 mm above the skin, and blending 4 skin neighbours lagged a pressed bulge
by a few mm: 225 bra vertices went under the skin (7 at rest). Each followed garment vertex now keeps at least
its native clearance (+0.6 mm) above the displayed skin, measured against the weighted planes of its skin
neighbours, and the neighbour blend favours the nearest (1/(d^2 + 2 mm^2)).

## 0.3.7: other uncensor bodies

The bank was prepared on BP Innie (9,048 vertices) and was refused on every other body.
Most uncensors (all BP and SAC variants, Profundis, KK LO, Moderchan, Amputee: 28 of the
34 female bodies in RX22) carry the same 1,722 breast vertices at the same bind positions,
only numbered differently. `C2BodyRemap.cs` moves every bank source index (node
attachments and render rows) to the vertex at the same bind position (0.1 mm). All seam
duplicates get the render row. The skin profile stays keyed to the bank's own source.
- Reference positions: `breast-source-reference.txt` (exported from BP Innie Studio),
  embedded in the DLL by the build.
- Host: the old `vertexCount==9048` filter is replaced by a check, once per body mesh,
  that all reference vertices are present. Other bodies stay native ("unsupported body").
- Not covered: Default (censored), Outlined Slit 1–3, EV Gardevoir/Muscle. Their meshes
  are stored in another frame.
- Test: `tests/RemapHarness.cs` on exported meshes. Nodes and skin displacement are
  identical to the Innie source (0 m error) on Roastie, Profundis, Moderchan, Amputee,
  LO and Innie2.

## 0.3.8: one self-contained DLL, no external processes

Review feedback: the plugin must not start PowerShell or Python, and data files should
ship inside the DLL.

- Removed the legacy external worker (`C2NativeSoftClient.cs`, `C2QueuedNativeBackend.cs`,
  `C2JointNativeGroup.cs`) and its settings ("Python executable", "Detailed worker
  trace", "Fast in-process solver"). The in-process solver is the only solver.
- Removed the "Edit mesh / bake (Blender)" button, which started an author-only
  PowerShell script. The plugin no longer starts any process.
- The prepared bank (`assets/isotropic10-native-bank.bin`) and the tested skin tuning
  (`assets/default.materials.json`) are embedded resources. The bank is read from memory
  and checked with the same SHA-256 checksum. A custom bank saved as
  `BepInEx/StudioSoftBody-data/skin-authoring/active.c2bank` still replaces it, and a
  saved `active.materials.json` still replaces the default tuning.
- The tested settings are now the code defaults (chest dent 0.9, separation gap 5 mm and
  strength 1, whole-breast freedom 0.95, prop grip 0.1, surface deformation 8 cm,
  inspection overlays off), so the release no longer ships a `.cfg`.
- The PowerShell build, install and package scripts were replaced by
  `StudioSoftBody.csproj`.
- Removed the optional hooks into a private Studio companion tool (looked up by
  reflection): the "Hold Companion pose" toggle, the "Freeze character pose" setting,
  and the check that refused to enable while an old version of that tool was loaded.

## 0.3.9: hands reach the breasts

With KK_Colliders installed, the game's breast bones (`DynamicBone_Ver02` rooted at
`cf_d_bust01_L/R`) carry colliders on both hands, forearms and upper arms (plus a floor
collider). They pushed the breast bones away before a hand reached the skin, so the soft
body never saw the contact. Studio items have no such collider, so they already reached
the skin and were handled by the soft body.

- `C2BustColliderFilter.cs`: while a character is enabled, every frame it takes colliders
  attached to hand, finger, forearm or arm bones (hers or another character's) off her
  breast bones' collider lists. Other colliders (floor, body) stay. Everything removed is
  put back when she is disabled or the setting is turned off. It re-applies if another
  plugin rebuilds the lists.
- Setting: `[Solver] Hands reach the breasts` (default on).

## 0.3.10: hands and fingers never sink into the breast

Live finding (a male hand gripping a breast): the finger capsules matched the fingers (the
distal phalanx of a male hand is only 4–6 mm from its bone), and the female skin was
almost entirely outside them (deepest vertex 2.3 mm inside). Yet 321 hand vertices were
under her skin, up to 31 mm deep. The skin had closed over the fingers: once a finger got
past a node, the contact pushed that node radially, which is outward over the finger, and
the tissue wrapped the finger and held it buried.

`tests/FingerHarness.cs` reproduces it offline: four finger chains (radii 8.5 / 6.5 / 5 mm)
press the front of the left breast, slow, fast, placed deep in one frame, pressed then
slid, and at 45 degrees. It counts finger axis points that skin covers (a ray from the
axis back toward the approach side hits the skin) and skin vertices inside a finger.
Before, at 30 mm, all five scenarios buried fingers (up to 18 of 60 points covered,
11 mm deep, skin up to 5.7 mm inside a finger).

Three changes, all limited to hand-sized capsules (radius up to 12 mm; larger capsules,
such as a shaft or an arm, press as before, and the squeeze and shaft-lift harnesses give
identical numbers):

- One-sided node contact (`C2FastSoftSolver.Collide`): a node whose capsule axis lies
  deeper than itself (cosine with the tissue's outward direction above 0.25) is moved
  inward along that direction until it leaves the capsule, never outward over it. The
  outward direction comes from the animated shape (`AnimOutward`). The deformed shape's
  normals fold inside a deep dent and made it worse.
- Face contact (`CollideFaces`): surface triangles that bridge over a finger between two
  nodes (the capsule's axis deeper than the face) are moved inward, shared among the
  corners by barycentric weight. Thin fingertips (5 mm) could slip between nodes 6–9 mm
  apart.
- Skin projection (`ProjectSkinOnCapsules`, after the transfer to the visible mesh): a skin
  vertex inside a finger, or lying over one within 6 mm, is moved to just under it.

After: 15 mm and 30 mm presses pass in all five scenarios (0 covered, 0 mm inside). At
45 mm the only covered point is 2–3 cm behind the pinned chest wall, a finger posed into
the ribcage, which no breast tissue can avoid.

## 0.3.11: no slowdown when fingers touch

In Studio the simulation slowed down while fingers touched the breast (a dildo did
not). `FingerHarness` now times the physics per frame (one thread, both breasts):

| Case | ms per frame |
|---|---|
| hand just off the skin (solver awake) | 7.1 |
| fingers pressing, 0.3.9 contact rules | 7.0 |
| fingers pressing, 0.3.10 | 38 |
| fingers pressing, 0.3.11 | 8–11 |

The 0.3.10 face pass tested every face within the 4 cm node reach against every finger
capsule (15 per hand), with an exact segment–triangle test, in all three contact passes
of all eight substeps. Now:

- Per frame, a face–capsule pair is kept only if the face's bounding sphere comes within
  the capsule's radius plus its travel this frame plus 4 mm.
- Per pass, the same bounding-sphere test runs before the exact test.
- The face pass runs once per substep, in the main contact pass, not in all three.

All finger scenarios still pass at 15 and 30 mm. With the face pass off entirely (7 ms),
a hand placed deep in one frame left one finger point covered, so it stays. Squeeze and
shaft-lift results are unchanged.

## 0.3.12: a pressing hand holds still

With 0.3.11 a hand pressing deep made the breast twitch: the dent formed, but the
surface jumped around while the hand was still. `FingerHarness` now measures this over
the last 40 frames of the hold: the largest skin vertex move per frame, and how many
moves exceed 0.5 mm. A still hand on a settled breast should give almost nothing.

0.3.11 moved skin vertices by 76–155 mm in single frames of the hold. 0.3.12, largest
move per frame over all five scenarios:

| Press depth | 0.3.12 |
|---|---|
| 10 mm | 0.07 mm |
| 20 mm | 0.19 mm |
| 30 mm | 0.57 mm |

The causes:

- A node that a finger had passed was flipped to the finger's inner side in one jump,
  up to two finger radii (about 17 mm), past its neighbours. That turned elements inside
  out, and they pushed back. The one-sided push is now continuous: a node is moved to the
  nearest point of the finger's surface on its inner side, at most 0.5 mm per contact
  pass beyond the plain outward push. A node now goes round a finger over a few substeps.
  1 mm per pass already twitched (up to 16 mm per frame at 30 mm).
- The surface face pass from 0.3.10 moved the corners of faces that crossed a finger.
  Faces kept going in and out of contact from one substep to the next, which was the rest
  of the twitching. It was softened in every way tried (skip corner hits, a 1.5 mm dead
  band, a partial push) and still jumped by 5–20 mm per frame. With the gradual node push
  it is no longer needed: up to 30 mm deep no finger point is covered and no skin vertex
  is inside a finger, in all five scenarios, without it. It is off. Physics time is back
  to 7–8 ms per frame.

Deeper presses (35 and 40 mm in the harness) put the outermost fingers past the pinned
chest wall, where the breast is thin at the side. That pose has no physical answer, and
some skin stays over those finger points with either rule. Squeeze and shaft-lift results
are identical to the old solver.

## 0.4.0 (prototype): breast skin detail

Testers pointed out that a pressing hand leaves a few flat facets: the body mesh's breast
triangles are about 1 cm across and a finger is 8–17 mm thick, so a dent spans one or two
triangles. The solver (nodes about 6 mm apart) was not the limit; the visible mesh was.

**Subdivision once, when a character is enabled** (`src/C2BreastSubdivision.cs`). Every
face of the simulated breast skin is split in four (setting *Breast skin detail* 1, the
default) or sixteen (2). New vertices are edge midpoints, so UVs, vertex colours, bone
weights and shape deltas are interpolated exactly as the GPU already interpolated them
across the face: at rest the body looks the same, and clothes made for its topology fit
as before. Faces next to the refined area are split in two, so there are no T-junctions.
The plugin already carried a dormant path for refined render clones
(`C2RefinedRenderLayout`, `C2RefinedRenderMesh`, the native-pose compensation of the new
rows and the crack checks in `C2RefinementValidation`); 0.4.0 is the first factory that
produces a layout for it. Any failure leaves the body's own mesh, and the soft body runs.

Per frame, the new rows take the barycentric blend of their corners' deformation, then the
fingers push every new row on its own, so the skin can follow a finger's round shape.

**Smooth dents** (`src/C2SkinSmooth.cs`). Each skin row is pushed by its own amount (the
tissue under it, out of a finger, or under a finger it lies over), so neighbours disagree
and the dent shows spikes. Rows in contact and two rings around them have their
displacement relaxed toward their neighbours' mean three times, with the fingers and props
pushing them out again after each pass. Seam copies are welded, so seams never open. It
works with or without subdivision.

`tests/SubdivHarness.cs`, BP Innie body, the FingerHarness hand pressed 20 mm:

| Skin | Vertices | Skin vertices resting on a finger | Mean crease near the hand | Extra time per frame |
|---|---|---|---|---|
| body mesh | 9,048 | 445 | 21.7° | 0 |
| body mesh, smoothed | 9,048 | 435 | 11.5° | 0.9 ms |
| detail 1, smoothed | 13,802 | 1,676 | 11.3° | 4.4 ms |
| detail 2, smoothed | 32,400 | 6,597 | 8.3° | 18 ms |

Building the detail-1 layout takes about 50 ms plus 120 ms of crack validation, once per
body mesh. Finger, squeeze and shaft-lift results are unchanged.

Xukmi's tessellation shaders (KKShadersPlus, MIT): `SkinPlusTess` tessellates by edge
length and camera distance, scaled by a `_TessTex` mask, and places the new points with
Phong smoothing from the vertex normals; there is no displacement map. It works on top of
the subdivided mesh and smooths it further. The skin shaders read vertex colours (nipple
mask, overlay UVs), which midpoint subdivision preserves exactly.

**In Studio** (Kashima, `xukmi/SkinPlusReflect`, one hand pressing): the
body clone becomes 13,802 vertices in 197 ms, with no cracks, seams or shading change, and
0 rejected solver frames. Switching her body to `xukmi/SkinPlusTessReflect` (Material
Editor's copy) while simulated keeps everything running; disabling restores the
9,048-vertex mesh with her chosen shader. Main-thread cost per frame for her body:

| | Host total | Capture | Consume | Publish (incl. normals) | Normals |
|---|---|---|---|---|---|
| detail 0, no smoothing | 9.6 ms | 3.3 | 1.3 | 2.2 | 2.1 |
| detail 1, first build | 23.4 ms | 6.2 | 5.5 | 8.0 | 6.4 |
| detail 1, optimized | 19.6 ms | 6.7 | 3.5 | 5.5 | 4.0 |

The optimizations are all exact or bounded:
- Consume: a row whose world position came back unchanged has zero bind motion, whatever
  its skin map, so refined rows use the zero fast path too (their maps are checked at
  capture).
- The appended rows' native-pose compensation is second order. It is re-uploaded only
  when a row moves more than 0.02 mm from the displayed one (about 1 frame in 4), and its
  two buffers alternate instead of being allocated each pose.
- Normals: a face with three unmoved corners has bit-identical positions, so its cached
  baseline term is reused; only faces near the contact are recomputed.
- Bounds skip rows with zero displacement.

The solver thread costs 12 ms per frame at detail 0 and about 20 ms at detail 1 with
smoothing; it runs beside the game, not on its main thread.

## 0.4.1: faster breast skin detail

Testers saw 60 FPS drop to about 40 at Breast skin detail 1. Measured on the same scene
(one character, a hand pressing the breast, 12-thread CPU):

| Build | Host per frame | FPS at detail 1 |
|---|---|---|
| 0.4.0 release | 19.6 ms | ~42 |
| scalar skinning, solver broad phase | 14.5 ms | 42.6 |
| single-pass refined baseline, scalar normal faces | 11.9 ms | 47.4 |
| host rows split across worker threads | 8.9 ms | 56.7 |
| also normals and publish rows threaded | 7.5 ms | 61.4 |

- Solver: finger contacts first test a box around all finger capsules, and stop early
  once a pass changes nothing. Level 1 smoothing went from 5.0 to 2.0 ms per step.
- Host skinning, consume and publish use plain float math instead of Matrix4x4/Vector3
  temporaries, which Unity 5.6 Mono copies on every operation.
- The refined baseline is built in one pass per appended row.
- `C2HostParallel` splits the per-row loops (skinning, refined baseline, consume,
  publish, displayed positions, final normals) across up to 3 worker threads. Every
  row reads shared inputs and writes only its own slots, so results match the serial
  loop exactly; the lowest failing row still gives the same rejection message.
  CPUs with fewer than 5 threads keep the serial loop.

## 0.4.2: own fingers touch the skin

Testers saw a girl's own fingers move her breast without touching it, from about a
centimetre away (Kashima scene, right hand over a very large breast).

- Her own hand is sent to the solver as invisible capsule colliders with measured skin
  radii. The collider snapshot adds every collider's contact offset to its radius, which
  is right for Studio items, but Unity's default offset is 1 cm. Fingertips of 3.4 mm
  reached the solver as 13.4 mm, the palm 9.3 mm as 19.3 mm, so the skin was held about
  1 cm off every finger. It also lifted fingertips over the 12 mm one-sided finger
  limit, so they pressed as plain round capsules. The "Show contact shapes" view drew the
  measured radius and looked right. Own-hand proxies now add no contact offset.
  Measured after the fix: solver radii 3.1-9.3 mm, skin next to the hand moved 6 mm on
  average instead of 42 mm.
- Other characters' thumbs: the thumb base was one capsule from the thick ball of the
  thumb to the slim knuckle (14.5 mm on a male hand). It is now two halves, each
  measured from its own skin.
- The F9 panel waits for Studio to finish loading, so a panel left open no longer shows
  over the loading screen.

## 0.4.3: DLL version info

Some testers' antivirus flagged the DLL. The released zips and DLLs scored 0 on
VirusTotal, so this was a local heuristic. The DLL had no version resource (0.0.0.0, no
product, company or description), which machine-learning scanners treat as suspicious for
an unsigned DLL. `src/AssemblyInfo.cs` now sets title, description, product, company,
copyright and the assembly/file version from `SBPlugin.Version`. No behaviour change.

## 0.4.4: new panel, her arms, hidden characters, faster prop grids

Wild test pass in Studio (Kashima, large breasts; yuri; Studio spheres), logged in
`softbody-video/sbtest-log.txt`; test scene `SoftBodyTest_arms_hand_ball.png`.

- Her own arms touch her breasts: forearms and upper arms below the shoulder (from 35% of
  the upper arm, `C2BoneCapsules.OwnShoulderSkip`) are measured from arm-weighted skin and
  sent as capsules like another character's. Config `[Solver] Her own arms touch her
  breasts` (default on, applies immediately). Arms down with hands together under the
  chest: 10.1 mm press over 5.6k vertices with it on, 0.4 mm off. T-pose: nothing.
- Hidden characters no longer press. Studio's workspace eye clears `visibleAll` but leaves
  the character active, and the capsule list only skipped inactive ones: a hidden man's
  hand still dented her breast by 96 mm. Hidden characters are now skipped.
- Prop distance grids build 1.5-2.8x faster (exact same grid, `tests/SdfBench.cs` with
  `REF=1` compares cell by cell). A new prop, or one at a new size, is skipped until its
  grid exists; pushed into the breast meanwhile, it ends up "inside" and goes through.
  A Studio sphere took 3.1 s in game before, 1.2 s now. Faces are bucketed in a coarse
  grid and searched ring by ring, stopping when no unvisited face can be nearer. A 3D
  flood of the inside/outside sign was tried and rejected: on the vibrator mesh (open,
  overlapping parts) it disagreed with the winding number at 476 cells.

Seen and left as is:

- A hand enabled or shown already 4 cm or more inside the breast is swallowed (skin closes
  over the back of the hand); at 1.5 cm it presses correctly, and pulling it out and back
  in recovers. Only fingers (radius up to 12 mm) use the one-sided rule. Making every
  capsule one-sided halved the shaft-lift rise at 9 cm and raised settling speed 60x in
  the squeeze harness, so the limit stays. `FingerHarness` now takes `PALM=1` (a 16.5 mm
  palm) and `ONESIDEDR`; at 30 mm the palm is never covered with either limit.
- Contact state is per prop slot and grid; identical props share a grid. Checked offline
  (a twin prop taking an inside prop's slot, an inside prop changing slot): no carry-over,
  because state clears where a prop's bounds leave and a placed prop is re-classified.
- Enabling is not saved with scenes (documented), and reloading a scene while enabled
  disables cleanly.

### The panel, rebuilt like other Studio plugins

`SBPanel.cs` was a hand-built uGUI canvas with bare sliders. It is now an immediate-mode
window in KKAPI's skin (`IMGUIUtils.SolidBackgroundGuiSkin`, `DragResizeEatWindow`,
`DrawTooltip`), the same look and handling as most Studio plugins.

- Starts closed in every Studio session (the old saved `[Interface] Show panel` is no
  longer read). Shown by F9 or a new button on Studio's left toolbar (`CustomToolbarButtons`; its
  replacement overloads are not in KKAPI 1.46). The two stay in step.
- Moves by its title, resizes by its edges, opens left of Studio's workspace list.
  It takes the pointer only over itself (`SBInputGuard` already blocks Studio's camera,
  shortcuts and uGUI there) and the keyboard only while one of its number boxes is typed in.
- Every number: slider, a box for the exact value (Enter or clicking away applies and
  clamps; Esc cancels; a comma works as the decimal point), its unit, and Reset to the
  default. Hovering a name shows its help; "Show descriptions" prints it under each
  setting (config `[Interface] Show descriptions`, off by default, kept between sessions). The slider compares against the clamped value, so a value outside its range
  (from the config file) is never rewritten just by drawing it.
- New Contact tab: the `[Solver]` switches that used to need ConfigurationManager (contact
  only, her own arms, hands reach, simple capsules, breast collision, clothes follow,
  smooth dents), prop grip and skin detail. Switches read ON / OFF.
- Tabs: Contact, Response, Weight, Bounce (was Spring), Separation (was in Contact),
  Paint, Inspect. Brush radius is in centimetres.
- See-through: `[Interface] Panel opacity` (0.2 to 1, slider at the bottom of the panel)
  fades the backgrounds of the window and its controls; text stays solid.

## 0.4.5: penis accessories and loose Studio cocks

Tester reports (CanisWolfred): the "Magic Johnson" Studio item and the [ante] SoS Cock
(Soft) crotch accessory. Reproduced in Studio with Kashima and Boyfriend-Kun Large; probes
in `softbody-video/johnson.py`, output in `johnson-report.txt`.

- SoS Cock flattened while the soft body was on. `C2.MeasuredCharacter` volumes
  (`C2CharacterGeometry.CreateVolume`) and `C2.CharacterContact` capsules
  (`C2Environment.AddCharacterPart`) were parented under the other character's bones,
  including the accessory's DynamicBone chain (`base`, `shaft_1..4`, `balls*`). DynamicBone
  takes every child under its root as a chain particle, so the extra children collapsed the
  chain. Both are now unparented scene objects (same names, `HideAndDontSave`, layer 2)
  that copy their bone's position, rotation and lossy scale when enabled.
- The attached SoS cock did not push her breasts. With "Other characters as simple
  capsules" on (default), other characters are `C2BoneCapsules`, built from known bone
  names: body, face and the `cm_J_dan` penis. Penis accessories have their own rig. Any
  skinned mesh in an accessory slot under `a_n_kokan`, `a_n_dan` or `a_n_ana` now gets a
  capsule per skinned bone and its nearest skinned parent, plus a sphere on each end bone,
  measured from its mesh like the body and placed from the live bones every frame, so
  they follow its DynamicBone sway. SoS Cock Soft: 12 capsules (shaft to glans, balls).
  Pressed 3 cm into the shaft: 6 skin vertices more than 2 mm inside its capsules
  (deepest 2.7 mm) with the soft body on; 90 (deepest 9.7 mm, balls) off.
- With capsules off, `C2CharacterContactMeshes` skipped every accessory (`ca_slot`) and
  every mesh not weighted to `cf_j_`/`cm_j_` bones. Crotch accessories are now captured
  too. Its baked skinned meshes were also placed with `localToWorldMatrix`, scaling them
  twice (Unity 5.6 `BakeMesh` already includes the renderer scale); they now use
  position and rotation only. Body renderers have unit scale, so they are unchanged.
- A clothes change rebuilds accessories with new bones, and the capsules were only
  re-measured when the body mesh changed, so the cock stopped pressing until the soft
  body was re-enabled. The capsule rescan (every 2 s) now also compares the crotch
  accessory renderers and meshes. The attach points are found once per character.
- Loose Studio cocks (Magic Johnson, the SoS Studio item) did not press. A skinned item is
  rebaked every frame while it moves, and its prop distance grid is keyed to that exact
  vertex array, so the grid was always still building. Skinned Studio items within 6 m now
  get the same rig capsules as a penis accessory (up to 4 meshes, 24 capsules each);
  an item without a rig is measured once and costs nothing after.
- Magic Johnson's own collision proxy was 80x too large (the renderer scale was applied
  on top of `BakeMesh`), and re-assigning the same `Mesh` to a `MeshCollider` that had
  been queried left it empty every other rebake. The skin proxy is scaled by the inverse
  renderer scale and rebakes alternate between two meshes.

## 0.4.6: breast to breast, mouths, less work per frame

- Two soft-body characters pressed breast to breast either sank into each other or
  flattened with a gap. Other characters' busts were 3.2 cm bone capsules (a real breast
  is about 8 cm), and two soft bodies never saw each other's skin. Each soft body now
  exports its displayed breast skin (simulated rows, nipples flattened to the middle of
  their base ring) after `SealFrame` (`SBPlugin.ExchangeBreastSurfaces`); the others get
  it as `PeerVertices`/`PeerTriangles`, and their bust capsules are dropped
  (`C2BoneCapsules.SoftPeers`).
- `C2FastSoftSolver.PreparePeerSeparation`: per surface node, the nearest peer vertex
  (grid, 1.5 cm cells, ring early exit) and its incident triangles give an overlap. A
  per-node `PeerCorr` grows by 25% of the overlap while inside, gives back 5% only past a
  3 mm band, and fades when unseen; the normal is smoothed (30%). Earlier tries that moved
  targets (exchange of animated shapes, then displayed shapes) phased or looked flat.
- Pass 3c holds pressed surface nodes (|PeerCorr| >= 0.5 mm) on the plane at their target
  plus `PeerCorr` along the peer normal; targets and rest shape stay their own, so the
  tissue keeps its volume and bulges. About 300 held nodes per breast, 2 to 3 ms per frame.
- The nipples fenced (each pushed past the other) and the contact pumped: flattened peer
  nipples, the slow give-back and dead band, and the normal smoothing fixed both.
- Mouths: lips and the open mouth are captured as exact face triangles
  (`MouthPart`), skin behind the face plane is not pushed out of the mouth, and optional
  suction draws skin in front of the lips toward the cavity (pass 3b).
- Performance: sparse normals and publication (`C2SoftMeshSparse`), a settle skip once
  the tissue is back on its animated shape, and characters without breasts (male or flat)
  leave the global frame.

## 0.4.7: steady contact between two characters, firm nipples, ghost contact

- **Clipping and flicker between two soft characters.** The overlap was measured at each
  node's target, but pressed tissue slides sideways, so skin could be inside while its
  target was outside. `PreparePeerSeparationCore` now measures at the skin itself and sets
  the contact plane anew each frame from there: `PeerRelax` of the overlap ahead of the
  skin, or `PeerRelease` of the clearance behind it. In folds the side already touched wins
  unless the other is clearly nearer (`PeerSwitch`), held skin at the open rim is let go
  slowly (`PeerRimGive`), and directions are blended from vertex normals. Offline on a
  captured scene at 40 FPS: points inside 322 -> 9, deepest 16 -> 2 mm, skin flicker
  (worst 1%) 1.42 -> 0.05 mm, same CPU time.
- The displayed skins are also kept apart (`ProjectOnPeer`, `PeerShowGap`): the finer skin
  could pass inside between the coarse nodes, and two skins in the same place flicker.
- **Same speed at any FPS.** The shares were per frame. They now belong to 1/45 s
  (`PeerReferenceRate`); a longer frame takes them once, since more would overshoot.
- **Ghost contact.** One node hooked by a hand that had left was enough to pull the whole
  breast after it. Tissue dragged too far out of the breast's animated shape now slips off
  and stays free until it is back (`MarkLetGo`). Pressing, squeezing, pinching, lifting and
  twisting stay inside that reach.
  With "Simulate only on contact" off, the shape is the one the breast hangs in by itself:
  each node's sag is learned slowly while nothing touches the breast (`LearnHang`). A fixed
  longer reach of 15 cm, tried first, still left a node hooked 13 cm out.
- **Firm nipples** (`C2FastSoftBackend.FirmNipples`). The nipple moves and turns with the
  areola as one piece, keeps part of a push straight in and little of a sideways one, and
  follows suction nearly all the way. `FlattenOnPeer` presses it flat on another
  character's breast; its push direction turns gradually, as a switch made it jump.
- **Her own two breasts.** The animated shapes are no longer moved out of their overlap,
  which was recomputed from a swaying pose and shook the whole breast. Nodes may stay as
  deep as in the animated pose; only a further squeeze is taken back. With two simulated
  characters the option is off unless turned on there, after a warning.
- **Mouths.** Suction seals on a circle and draws the skin in along the mouth's axis,
  narrowing as it goes, at the same rate as 0.4.6. The mouth tilts with the jaw. The face is
  simplified without joining the lips, and skin enters only through the opening, not
  through cheeks or chin.
- **Other characters' shapes.** Each breast is a sphere fitted to its skin, and the torso
  capsules follow its flat cross-section instead of sitting at the spine.
- **Less garbage.** The packed poses with breast skin detail come from a pool, and a nipple
  warning that was logged every frame is gone.
- **Panel.** "Simulate only on contact" is shown on the tabs it affects and greys out what
  has no effect in it.
- **Removed.** 16 settings that nothing read any more: "Bone travel", "Bone angle", the
  seven "Skin areas", "Recovery softness", "Chest maximum dent", "Soft tissue strength",
  "Firm tissue strength", "Squash softness", "Volume retention" and "Wobble damping". The
  saved skin tuning keeps its format, so older files still load.

## 0.4.8: KKShapeEditor

Tester report (Nastro): with KKShapeEditor 2.0.8, repeated "Blend shape index out of range" in
`CaptureBlend`, and "delta length mismatch" warnings after changing the breast skin detail.

- KKShapeEditor keeps its layers as `kkse_` blend shapes on the mesh its renderer shows. When
  that mesh changes it adopts the new one and strips its shapes from the old one. It adopted
  our display clone and stripped our source mesh. Without skin detail that source is also
  where the shapes were read from; with skin detail the layers did not fit the finer mesh.
- `C2ShapeEditorCompat` keeps it on the original mesh while a clone is shown (body or
  garment). A changed layer weight, also from Timeline or a driver, goes straight to the
  renderer. For sculpting, face selection, subdividing and restoring, the original is shown
  and the soft body pauses; it takes the edited mesh again 0.4 s after the last change.
- `CaptureBlend` reads the shapes from our own clone, so no other plugin can remove them.
- The supported-body check is repeated when a mesh is subdivided in place.

## 0.4.9: settings per character, small breasts, shading

- **Normals** (`C2SurfaceNormals`, tester report by Acezen). The turn of the skin was measured
  on the bind shape, which the bust and nipple bones stretch unevenly: the skin turned about
  40 degrees at most, the shading up to 176. It is now measured on the posed body. All copies
  of a point along a UV seam share one turn and show identical positions and normals, so
  tessellation opens nothing. On the underside of the breast the game's own normals are wrong
  (typically 38 degrees on one body); where skin moves, they are put right.
- **Edge of the simulated skin** (`C2SkinEdge`). The rim was held still and the skin past it
  only followed the bones, so a breast moving up left a ledge. A band of about 2 cm inside and
  4.5 cm outside takes the shape of least bending. Its weights are computed once.
- **Folds** (`SmoothSkin` in the solver). Nothing resisted bending. Each skin node may stand
  off the mean of its near and wide ring of neighbours only as far as in the animated shape,
  plus 5% of their distance. All nodes are looked at every fourth substep, folded ones in
  between. Part of "Smooth dents". Dragging the breast upward by hand holds a bit less than
  before (about 20 mm of a 40 mm move instead of 26).
- **Skin let go** (`EaseBack`) returns at a limited speed, plus the speed of the hand, instead
  of snapping back up to 4 cm in one frame.
- **Small breasts** (`C2VolumeFit`, `assets/small-breast-volume.bin`: 12 mm, 1,004 nodes).
  The first volume was built on very large breasts. On small ones its inner nodes sit too
  deep, cells turn inside out, and it costs as much as on large ones. Used under 1.1 l per
  breast, back above 1.25 l. Spring x3, elasticity x2 (x0.3 in contact), deformation limits
  scaled, suction matched to the large volume. Offline: 25 to 35% less physics time, volume
  kept in a deep palm press 80 -> 93% and 74 -> 87% on two bodies. Worse: creases under four
  fingers over the nipple.
- **Settings per character** (`SBSettings`, `SBScene`). The solver's settings were statics and
  shared fields. Each frame now carries a fixed snapshot: the character's own values over the
  global ones. Global is the BepInEx config; the copy in `active.materials.json` is only read
  once, to move older settings over. Own values and maps are saved by KKAPI in the scene.
  Offline: a character comes out bit-identical alone or next to one with other settings, and
  with shared settings hand, pinch, suction and bounce are identical to the build before.
- **Panel.** Still immediate GUI, with its own look (`SBPanelStyle`). It follows the selection
  in the workspace. "Breasts collide with each other" and "Gentle breast separation" were two
  switches for one thing and are merged.
- **API** (`SoftBodyApi`): `GetSetting`, `SetSetting` (character or null for global) and
  `UseGlobalSettings`.

## 0.4.10: IsvratEverythingJellyPhysic

- That plugin shows a working copy of the body and clothes (`<mesh>_SbOwn`) and writes its
  jiggle into it. We took that copy as the rest shape, so a character switched on while it
  moved kept up to 0.75 mm of it, and the supported-body check failed outright while its
  breast group dented her ("No supported breasts on this body", remembered per mesh).
  `C2JellyCompat.Source` hands over the game's mesh (its `SbSoft._originals` record) for the
  body, the garments and the check, and that mesh is put back on release.
- Layering (switch *Jelly jiggle underneath*, Harmony patches on that plugin): it is not
  paused on a held character. Each write it makes to a renderer we show is recorded as a
  displacement from its base vertices instead (`ApplyVerticesNormalsTangents`), and when it
  measures her (`BeginCapture`) it is shown the game's mesh. `C2JellyLayer` adds the
  displacement after our display is final, fading as 1/(1+(d/2 mm)^2) with our own skin
  movement d, so a hand keeps what it holds. Refined rows take it from their source face.
- Its breast group reads as off (`SbGroupSettings.Active`) for a held character: its own poll
  turns its breast physics off and on, the saved `Enabled` stays. Its breast contact is masked
  as well. In Studio with a hand on her and her body bobbing 4 cm at 2 Hz: up to 21 mm of its
  jiggle shown on free skin, 2.5 mm under the hand; our deepest press 137 mm with the layer,
  141 mm without.

## 0.4.11: nipple hardness

Report: under a finger the nipple flattened and squashed, the tip crumpled into small folds,
even at its softest. Cause: the nipple is not in the solve (the volume's points are 12 mm
apart; it rides on breast tissue). Its 255 vertices (`Nipple 1: 255 source vertices firm`)
were each pushed out of the finger on their own (`ProjectSkinOnCapsules`, along the breast's
normal), then `FirmNipples` kept 60% of each vertex's own push and at least 30% of its
height, vertex by vertex: neighbours ended at different heights (the folds).

- **One piece** (`C2NippleShape`). The nipple is still rebuilt from its areola as before, then
  meets fingers, bodies, spheres and items as one shape with three numbers: compression
  (shorter and a little wider), bend from its base (only a push high on it bends it; one at
  its base shifts it), and a shift of its base. What it cannot take itself sinks it into the
  breast or slides it with the areola: `SinkNipples` moves the nipple and the skin around it,
  fully to its base ring, fading out over 1.2 ring radii (at least 1 cm). Of the solve's own
  per-vertex shape only a pull outward is kept (suction, as before).
- **"Nipple hardness"** per character (Feel tab, NIPPLES; config "Skin response"), 0 to 1,
  default 0.5. Most height lost: 40% at 0, 25% at 0.5, 10% at 1 (0.4.10: 70%). Share of a
  push taken by compression 0.7 to 0.25, the rest sinks. Bend at most 52 to 29 degrees.
  Studio's Nipple Stiffness (the erect shape) is unchanged and independent.
- `tests/NippleHarness.cs` (results `tests/nipple-results.txt`): a 255-vertex nipple pressed by
  a 7 mm finger, down, with the tip, off-centre and from the side, 1 to 8 mm deep. Pressed
  from above, the largest fold was up to 2.6 mm before and is at most 0.23 mm now; skin left
  inside the finger up to 6.6 mm before, none now (the side case of the old way is only
  roughly emulated).
- Not covered: lips and room meshes (triangle colliders) do not press the nipple as one piece
  (suction still stretches it). No grip yet (Step 3). The breast under a hard nipple is dented
  by moving the skin after the solve; the solver itself does not feel the nipple (Step 2).

## 0.4.11: collision switches, detailed fingers, lifts, rib cage, inspection

- **Collision switches** per character, with a global value (panel Contact tab, COLLIDE WITH;
  config section "Collisions"): Body, Hands, Environment, all on by default.
  - Body: other characters' bone capsules except hands and fingers (torso, arms, legs, head,
    penis, a partner's breasts), their faces and mouths (suction too), other soft characters'
    breast skin, her own arms.
  - Hands: other characters' palm and finger capsules, her own hand primitives.
  - Environment: Studio items (rigid props, skinned items' rig capsules) and scenery.
  - Capsules are filtered where they are made (`C2BoneCapsules.Update`, each tagged body,
    hand or finger by its bone); the snapshot's shapes in `BuildColliders`, by their
    provenance (own hand, own finger, other character, fingers, everything else environment).
- **Detailed fingers** (Hands and items, off by default, per character).
  - First try (finger triangles of the body mesh as colliders) failed in Studio: capsules
    gone, no finger triangles in the solver (log: 0 face/skin triangles most frames), fingers
    sank in. Even when captured, triangles would hold poorly: a finger is thinner than the
    12 mm node spacing, and a node pushed past its middle leaves through the far side.
  - Second try (`C2FingerFit`, capsules fitted to slices of the finger skin) never switched
    on in Studio: the male body has 101 bones and 100 bind poses, and the fit skinned the
    vertices itself. Dropped: the user wants the finger's own vertices, not capsules.
  - Now (`C2FingerMesh`): each finger segment (3 per finger) is a solid of the finger's own
    mesh triangles, read once from the posed body (BakeMesh, so any rig works), kept in its
    finger joint's frame and moved rigidly with it; open rims (knuckles, finger base) are
    capped so the winding number tells inside from outside. Each segment is a distance grid
    (6 mm pad, 1.2 mm cells), built on a worker thread. Not for soft-body characters.
  - First version fitted only the drawn skin to them (the tissue kept the finger capsules).
    Studio test: it worked, but the user wants no capsules, and the real fingers to pinch the
    nipple (to pull it in a later update). Now the segments replace the finger capsules in the
    solver itself: added as solids (`C2FastColliders.AddSdf(..., hand: true)`, swept from last
    frame's pose like props); a finger's capsules are left out once all its segments are built
    (palms keep theirs). The drawn skin (ProjectSkin) and the nipple (NippleProbe) already meet
    every solid, so a thumb and finger on both sides of the nipple squeeze it.
  - Hand solids behave like the finger capsules, not like props: no inside/outside history
    (a finger is always outside the tissue), and a node a finger would push outward over itself
    goes through to its inner side instead, a little per pass (`ExitAlong`, as OneSidedPush).
    Grip as for capsules and props (the shared friction path).
  - Fine contact sheet (`C2FingerSkin`): the user asked for contact far beyond the capsules,
    the best possible even if heavy. The visible skin within 2.5 cm of a finger segment is
    solved as its own sheet on the tissue's result, at the drawn mesh's resolution (2.5 mm rows
    at Breast skin detail 2), 24 passes per frame of: bending (displacement relaxed toward the
    neighbours'), stretch (edges keep their length on the tissue, so the dent pulls the skin
    around into a funnel), volume (half of what the fingers push in comes up as a ring around
    them, fading over 1.2 cm), contact with the real finger shapes (never outward over a
    finger) and grip: a row in contact remembers where on the finger it is and follows it until
    the pull exceeds mu times how hard it is pressed (mu = Item grip x 2, at least 0.6), then
    slips and holds again there. Its edge is pinned to the tissue's result; seams are welded.
    It runs after the dent smoothing, before the nipples (which still meet the fingers through
    NippleProbe). The fine sheet's state (its own displacement, its holds) carries over frames.
  - `tests/FingerSkinHarness.cs` (flat skin, 2.5 mm rows; finger segment 8 mm radius; the
    tissue left flat so all of it is the sheet's): nothing left inside the finger at 2, 5 and
    8 mm presses; dent = press + margin; bulge 0.4 / 1.05 / 1.5 mm about 2.5 cm out; dragged
    6 mm across, the skin it held follows 2.6 mm (it holds, then slips); about 4 ms per frame
    for 1,584 rows.
  - First Studio numbers (Ran, two hands near, Skin detail 0): 24 steps/s; solve 25 ms, fine sheet
    12.7 ms for 1,204 rows (the game's Mono runs it several times slower than the harness).
    Substeps follow the step's length (480 per second), so the sheet's cost feeds back into the
    solve. And at Skin detail 0 the skin's triangles are as wide as a finger: nothing finer can
    show. Changes: 12 passes; a row is not tested against the fingers again until it has moved as
    far as the room it had; the sheet ends 2.5 cm from the contact along the skin (nothing for a
    hovering hand); only its own edges are visited. The harness's new whole-hand case (12
    segments, 5 mm) also showed the ring rising 8 to 16 mm between fingers: it took the whole
    volume instead of its share. It now takes its share, at most 4 mm or 30% of the dent.
  - Inspection shows the segments' mesh edges in green.
  - Replaced (`C2FingerSkin` rewritten, not tested in Studio yet): the user wants it good on the
    plain body mesh. A hand captured in Studio (pressed 3 cm deep, `softbody-video/hand_dump.py`)
    showed the drawn skin as one smooth curve under all the fingers, nothing between them: the
    tissue's nodes are as far apart as a finger is wide, and the sheet only ever pushed down.
    Filling the gaps inside the old sheet worked but rows flipped between two places under a
    still hand. Now each row's height along the breast's outward direction is found directly: it
    rises 35% of its pressed depth (at most 8 mm, fading from 9 to 24 mm from the contact) until
    it meets the finger, or goes in until clear of it. Edges are checked too (`Uncover`), or
    rows on both sides of a finger close over it on 1 cm triangles. Heights are eased over
    frames, also after the finger leaves. Rows that rose are kept out of the palm's capsules.
    The sheet's own stretch and grip are gone; grip is the tissue's, as for capsules.
  - `tests/HandReplayHarness.cs` on that capture: body mesh 521 rows 1.0 ms, x4 1,403 rows
    3.0 ms; still hand: nothing moves; hand sliding 0.3 mm per frame over frozen tissue: p99
    1.3 mm, at most 4 mm per frame. The index and little finger are covered a little more than before.
  - Studio test of the above (Skin detail 0): fingers feel like touching; 34 to 42 steps/s (23 to
    25 before), fine skin 3.7 ms for 527 rows. But its edges were serrated: 1 cm triangles cannot
    follow a finger's wall. `EvenOut`: the pressed shape (offset from the animated skin) is evened
    out in rounds, each followed by letting the skin down, softly, where that lifted it over what
    the fingers allow (`LetDown`). Rows end a little inside the fingers, unseen. On the capture:
    folds over 40 degrees between neighbouring faces 89 -> 26 (15 unpressed).
  - Speed (user: smooth, but slow, and lagging with both breasts touched). Studio log at Skin
    detail x4: one breast 24 steps/s, both 17 (solve 33 ms, skin finish 24 ms of which fine
    skin 17). The finish is paid twice: a longer step needs more substeps, and past 50 ms per
    step the simulation runs in slow motion. `tests/SpeedHarness.cs` runs a captured two-hand pose
    in the game's own Mono (`tests/mono/MonoHost.cs`, `sh tests/speed.sh`); its times match Studio's.
    All changes below leave its checksums (positions, every frame) unchanged:
    - fine skin: rows look for fingers three segments at a time, by plain comparisons (that scan
      was half its time: Math.Max is a real call in this Mono), and its loops are spread over up to
      four threads (`C2WorkerPool`; helpers spin .3 ms between loops, waking one costs 0.2 ms);
    - skin against fingers and capsules after the solve: the same;
    - solve: each node tests only the solids it can meet this frame (`SdfNear`), not all 30.
    Mono, ms: fine skin 3.9 -> 1.3 (body mesh), 11.7 -> 3.3 (x4); solve at 24 substeps 39 -> 34.
    Tried and dropped: raw pointers (no gain), double instead of float locals (2 ms, other
    results), skipping contact tests by each node's room (2 ms, other results). What is left of the
    solve is spread evenly: contacts 10, edges 6, volumes 6, folds 4 ms.
  - Lifted breast went up only where the hand was, the underside hung in an S (user's drawing). Cause:
    tissue equally firm all through, so the base at the chest held back all that was not touched; the
    pull to the animated shape had no part in it. `LooseBase` (setting "Loose at the chest", 0..1,
    default .7): edges are down to 1 - .9 x it of their firmness at the chest, whole again half way to
    the tip. In "Always" only while touched; off for the small volume. From half loose on sharp folds are
    also taken out harder (`LooseBend`). 0 gives the old result bit for bit.
    One lift says little: the fingers slip at other moments, the same setting gave 57 and 71 mm. Mean of
    10 (`sh tests/liftset.sh`), hand up 12 cm, lowest part: 44 mm before, 49 at .7, 59 at 1; folds over
    35 degrees on the upper skin 24 -> 3. Item grip .5 with 1 gave 70 (not changed: strength).
    Price: an item rubbed 8 cm up drags the skin 65 mm instead of 38; at 1 an item inside moved sideways
    can keep the breast with it. Firmer outer tissue and firmer skin: the hand slips off, dropped.
  - That was not it (user: the whole breast must go up with the hand; a "pyramid" under it). Captured the
    user's real pose (`softbody-video/lift_dump.py`, hanging breast lifted 15 cm) and replay it in
    `tests/CarryHarness.cs`. Two causes:
    - The pyramid was belly skin, not breast: `C2SkinEdge` blends the rim into the body by least bending,
      and carried the steep slope of a high lift 7 cm out into the belly. A point now goes at most ~12 mm
      (`Most`, soft) from where breast or body would have it; small movements are as before.
    - Nothing kept the breast's whole shape: `HoldTogether` draws tissue more than 4 cm away from where the
      breast, moved as one body (BulkFrame, weighted to its outer part), would have it; not the root,
      which stretches, and not what something presses (an 8 cm push from the front sank into the skin else).
      Driven by contact only: untouched, nothing moves.
    Setting "Loose at the chest" became "Lift as one piece" (0..1, default 1; LooseBase = .7 x it).
    Not solved: a scene loaded with the hand already lifted starts with the hand inside the breast.
  - "Lift as one piece" moved (user): 0 is now what 1 was, the default; 1 is twice as strong (pull x2, starts at
    2 cm instead of 4, base fully loose). New keys (`one_piece_more`), so a 1 saved by the test build is not taken as twice.
  - Skin detail (user): Body mesh is the default, x2 and x4 to choose from, x16 gone. New keys (`skin_parts`, config
    "Breast skin split"); a scene's own x4 or x16 is read as x4. x2 cuts whole strips of the body's quads straight
    across, from chest to nipple (`C2BreastSubdivision.Strips`), then turns each quad's old diagonal (`Straighten`):
    +1,899 vertices (x4 +4,754), no cracks over UV seams, same surface at rest. Split over the diagonals instead, finger
    ridges came out as teeth. Fine skin, Mono: body mesh 1.3 ms, x2 2.6, x4 3.4; after it 0.7 / 1.3 / 1.9.
    `tests/HalveHarness.cs`. Dents of fingers that point at the nipple gain less, the new lines run around it.
  - Rib cage (user: hands and items pressed small breasts 4 cm into the chest). Nothing but a few pinned points stood
    behind the tissue, and fingers push skin inward as far as they go. `C2RibCage`: a thin plate through the body skin
    round each breast (three rings, not the breast itself), i.e. the chest as it would be without it, laid anew when
    that skin changes shape (1 ms; 0.02 ms otherwise). After the contacts, tissue goes back to at most 6 mm under it
    (`HoldOffRibs`), with friction, or skin pinched between hand and ribs trembles; the drawn skin to 3 mm, softly
    (`Hold`). Skin that lies lower by itself is measured from there. Both volumes. The user's pose (`ribs_dump.py`,
    `CarryHarness` with the small volume): 35 mm past the ribs -> 3; over 48 hand places 47 -> 3, trembling ones 4 -> 2.
    Large lifts and untouched breasts unchanged. A hand posed deeper than the ribs now disappears into the chest.
    Tried: fitting through the breast's own triangles (spikes at the nipple); leaving out a finger's inward push for
    tissue on the ribs (trembled more); damping it there (no gain).
  - Mouth suction "not working" (user): Mouth shapes was off for the scene, which also stops suction; the pull itself is
    the same as in 0.4.10 (`MouthHarness`). The panel now says so as a warning, with a button that turns it on.
  - Inspection: the face mesh was missing because her own finger shapes used up the outline budget (2772 of 2800 lines).
    Faces are drawn first, those shapes not at all; no boxes around fingers drawn with their real mesh.
  - Inspection: "Hide what is behind" (user; off by default). The lines are depth tested, each pulled 10 mm toward the
    camera (finger and face meshes 3 mm), or the solved mesh is hidden by the skin it lies under (median 1 mm).
  - Dead code removed, about 1,600 lines: what was left of a walking controller, camera checks and old contact queries
    (`C2Environment`), a joint two-character layout, unused bank functions. Same checksums.
## 0.4.12: cloth wall, paint, capsules, speed

- Speed and volume:
  - Stutter of ~115 ms every ten seconds or so: a thread waiting for a `Monitor` in the game's Mono can sleep 100 ms
    although it was let go at once. `C2HostParallel` now uses `C2WorkerPool`, which spins and wakes helpers by events;
    the backend's lock became `C2BriefLock`. Per-frame getters of `C2MaterialProfile` take no lock.
  - The drawn skin is finished on its own thread while the next step is solved (`C2FastSoftBackend.Draw`, `SkinJob`).
    A step covers the time since the last one, so waiting for the skin also made the next solve longer. Not overlapped:
    inspection, and breasts of two characters that meet (they read the peer grid, which a step rebuilds).
    Same results bit for bit, in order: `sh tests/overlap.sh` runs the whole backend both ways in the game's Mono.
    Studio, steps/s: x4 + fingers 37 -> 59, body mesh + fingers 60 -> 75, x4 52 -> 60; now one per frame. The x4 frame
    rate is lower for it (66 -> 61, with fingers 72 -> 59): every frame shows a new result (normals 2.4 ms).
  - Softness no longer softens the volume (`KeepVolume`): at .35 a held breast lost 11% of its volume, now 6%, and
    bulges instead. Lifts the same or a little higher, suction within 1 mm. False gives the 0.4.11 checksums.
  - Tried and dropped: more substeps. 960 a second hold a little better (mean lift 56 -> 72 of 120 mm) for twice the
    time, but some poses tremble (1.7 mm a frame at 720, 5.8 at 1440; 0.01 at 480). One lift of ten trembles by chance
    with any setting: compare at least 40 (`tests/liftset.sh` now also prints volume and squashed tets).
- Paint mode rewritten (user: never used it properly):
  - The map is shown as colours on the skin: a second `SkinnedMeshRenderer` on the same bones with only the breast
    triangles (`C2MaterialBrush`, rows from `C2SoftMeshPaint`). No inspection, so steps still overlap. Costs 4 of 106 FPS.
  - The brush works on the undeformed pose, on the large volume's points (`C2PaintMap`), also for small breasts. Through:
    a column along the skin's normal, without the far side's skin. Mirror: nearest point across the middle of both.
  - Camera: only a press on the breast is the brush's (`SBInputGuard` has its own owner for camera and wheel).
  - Undo keeps whole maps per stroke. Paint goes off when the volume is rebuilt (Skin detail, focus on another character).
- Collision shapes (`C2BoneCapsules`): palms, torso and feet are flat capsules (a box with round edges), arms, fingers and
  shoulders have their own thickness at each end, all fitted to the skin. Capsules tab with changes per character
  (`SBCapsuleEdits`, kept by character name in `StudioSoftBody-data/capsules`) and a drawing in the scene (`SBCapsuleGizmo`).
- "Dent spread" (`C2DentSpread`) and "Nipple pull" (was fixed at what is now 1; default .3).
- Clothes (`C2GarmentFollow`, `C2ClothWall`), faked for the picture; the physics, the paint and other followers keep the real skin:
  - Only the top, the bra and accessories on the chest's own bones follow. Gloves were tied too (741 points of one pair)
    and stretched from hand to breast. Cloth carried by arm or leg bones is left out, and so is skin on arms and legs.
  - Skin is held under the cloth as it lies now: from each skin point backwards along its normal to the cloth. Pushes are
    spread over the skin around (`Sheet`), seams pushed as one. Each side of a seam on its own tore the skin by 11 mm.
    What was already through at rest is left alone. 5 to 8 ms a frame in Mono.
  - Double-sided cloth: the two sides cancelled out in the normals, which then pointed anywhere each frame (flicker).
  - At most 12 pieces were followed, hidden ones included: a dress of many pieces left the half-open bra behind. Now 64.
- Dead code removed, about 190 lines: values kept for nobody, an old transfer of the bank, unused overloads. Same results
  bit for bit (`tests/OverlapHarness`, `tests/WallHarness`).
- For later: detailed fingers of female characters; Gravity 0 and 2 look almost the same.

## 0.4.13: butt and thighs

- Slap waves, wider dents, Firmness/Shape hold/Settling (user: dent spread on the thighs much stronger than the breasts', Firmness and
  Shape hold weak, Settling too strong even at .1, a slap must send waves, stronger on the butt). New `C2LowerWaves`: the volume's
  surface as a stretched sheet, `depth'' = c^2 * spread - w^2 * depth - damping`, a press holds it at least as deep as its dent. Drawn only,
  the solver never sees it. Width of the dip = c / w ("Dent spread", `butt_spread` .6, `thighs_spread` .7; wider with Firmness), w from Shape hold.
  - A slap: dent growing over .2 m/s, then stopping: a wide patch is thrown back (`Slap`, `ThighSlap`), under the hand when it lets go.
    By depth gained, not speed, and once per slap (`given`): else 30 fps got half and 144 fps double. Strength: "Jiggle from touch" (now to 3).
  - Settling is settling^1.5 of critical damping now (`Zeta`), from .01; neighbour rubbing `Together` 10 -> 5 plus an elastic pull that damps
    nothing. Weak damping lets neighbours drift out of step and crumple the skin: `C2LowerJiggle.Hold` limits it to 45% strain.
  - Firmness to 16, Shape hold to 6; both make it jiggle less too (`Softness`, 1 at the defaults).
  - Little damping also left flesh trembling under a still hand (1.26 mm): `Under` and `Quiet` calm it only there.
  - Numbers (`SLAP=1`, `FPS=`, `TRACE=1` with tests/lower.sh): hand 25 mm in, mean inward at 5-7 / 7-9 cm: butt .2 / .2 -> 3.1 / 1.5 mm, thigh
    1.0 / .5 -> 3.8 / 1.2. After a slap: butt 12.7 / 10.8 / 13.5 mm at 30 / 60 / 144 fps, thigh 5.7 / 6.3 / 5.8, over in about a second (before: 0.1).
    Four fingers 30 mm: shakes .06 mm (was .25). Breasts bit for bit the same. At 36 mm deep one row shakes 1.8 mm.
  - In Studio too (`softbody-video/butt/block_final.py`, a cube item, 2 m/s, 40 mm, both sides at once, `BLOCK=1` is the same offline): both sides 23 to 30 mm in,
    then up to 10 mm out, over 1 mm for .5 to .7 s at 28 FPS; the skin shows 2 to 3 frames after the cube. No plugin errors.
- Thigh jiggle reach (user: the jiggle died too high up, nothing to see from the middle of the thigh down). New slider
  "Jiggle reach" (`SB.ThighsReach`, `thighs_reach`, default .6; 0 is the short one it was). Three things ended it early:
  the height fade in `C2LowerJiggle`, the 12 cm fade toward skin that keeps still (`C2LowerBody.Rim`, now 4.5 cm over the
  knee at full reach), and the volume itself, pinned below 64 cm. The volume is longer now: `butt/build2.py 20 .4 v20m .55 .65`
  (it was .60 .72), then `pack.py v20m`; the old asset is `butt/lower-body-volume-v20.bin`. 7% more cells, no more collapsed
  cells than before in almost every pose; .53 .64 was worse in a deep squat. The mesh tool is in `softbody-video/meshvenv`.
  Her Timeline scene, most movement in mm by height (knee 52 cm, fold under the cheek 88), 4 cm bands from 52 cm:
  reach 0: 0 0 0 0 2 4 8 9 9; .6: 0 0 4 10 12 11 10 9 10; 1: 2 3 13 14 13 11 10 10 10.
- Speed, her Timeline scene playing, butt and thighs on: 25 -> 30 to 32 FPS (off: 38 to 41 -> 42 to 44). Same results bit for bit, compared in
  Studio (normals, clothes, cloth wall); `C2SoftMeshContact.Spread = false` is the old way, for comparing.
  - The cloth wall had taken in the butt and thigh rows (12,338 points instead of 2,078): the clothes step 17 -> 8.5 ms.
  - Clothes and face sums of the normals over the host's threads. The normals only gained .5 ms of 4.6.
  - The skin's vertices were sent twice a frame with clothes on; now once, by `LayerJiggle`.
  - What is left with butt and thighs on (ms a frame): clothes 8.5, normals 4.4, capture 3, refined skin 2.
- Still open: pantyhose, skirts and other clothes over the butt and thighs do not follow, the skin comes out through them.

- **Spikes and cracks in the skin of butt and thighs.** Causes: every skin row followed one flat volume triangle (1-2 cm), so
  jiggle, dents and waves showed its edges as cracks; the last step of a frame was a push of every row on its own, so pressed
  skin ended in spikes; and with only one of Butt/Thighs on, the push stopped at a hard border on the fold.
  Now a row follows an average over the skin within 25 mm (`C2SkinSmooth.Blend`), smoothing is the last step
  (`Settle`, wider for dents over 30 mm), single points that stand out are relaxed also in motion without contact (`Limit`),
  and a part that is off fades over 16 cm (`Takes`). The skin may now lie some mm inside what presses it.
  `ROUGH=1` in `tests/lower.sh` (`THRUST=mm`) measures it. Butt only, Firmness 16, Shape hold 6, hips 75 mm in: a point stands
  out 20.3 -> 1.6 mm, edges a frame folded over 25 degrees 319 -> 13; block slap 5.2 -> 0.45 mm, 9 -> 0. A step with hips
  pressed in takes about 37 ms instead of 28 in the test. Seen in Studio: the user finds it good, but slow (below).

- **Speed with hips pressed in** (user's MMD Director scene: 4 characters, butt on, up to 3500 contacts, 1920x1080).
  - Solver thread: at most 12 substeps a frame (a slow frame asked for more substeps, which made the next one slower),
    each side's springs and volumes in two halves (`C2SoftHalves`), the long smoothing in one calculated step instead of
    about 100 passes (`C2SkinSmooth.Spread`), waves, jiggle and tissue rows threaded. Butt and thighs 60 -> 29 ms a step.
  - Then the main thread was the limit (20 ms a frame). `C2ReadySkin`: the backend's skin thread also turns its result into
    bind-pose movement and builds the skin's normals, from the pose the result was made for; the main thread picks them up.
    Retained displays keep their normals; the refined baseline and the shown rows are threaded. 18.5 -> 12-14 ms a frame.
    `C2SoftMeshContact.ReadyOn = false` is the old way. Against it the normals are off by .02-.2 degrees (middle) and
    about 1-5 for the 99th percentile; single rows in the folds (hip crease, between the legs) by 40 and more, where the old
    way too jumps as much from one frame to the next.
  - In the scene: 16 results a second (first version without cracks) -> 25 -> 30; frames 25 -> 30-33 a second, also with
    Thighs on. A result is shown two frames after its pose, about 5% of frames repeat one. Breasts bit-identical (overlap.sh).
  - What stands out most in motion (up to 5-7 mm at height .91) is no spike: skin in the fold between the legs is
    stretched about six times, evenly.
  - Pool sizes, spinning, fewer substeps and a coarser normal detail changed nothing worth having (tried live).
  - What is left on the main thread: clothes 6, capture 3, collisions 2, mesh uploads 1.6. Moving the clothes to the
    skin thread too could give about 4 ms, but then the solver (29 ms) is the limit, so it has to be split first.
- Butt and thighs, touches faster (2026-12-16): `C2LowerBody` draws the skin of a step (pushes, waves, `Settle`) on its own
  thread while the next step is solved, from a copy of the solve (`Job.State`, `Refs`, `Shift`, `Kick`). `Overlap = false`: one
  after the other. Bit-identical both ways (`PIPE=1 sh tests/lower.sh 0`), breasts too (overlap.sh).
  - Walking scene, a hand item pressing and rubbing on each thigh: 29.5 new skins a second at 36 FPS -> 34.8 at 34.8 FPS: no frame
    repeats a skin. A new skin costs the main thread about 1.5 ms more a frame, hence the FPS. More threads made it worse
    (32.7 FPS), so with `Overlap` the halves have no helper and the skin only one.
  - Spikes: an object put down inside the flesh can meet the skin only, with no solver contact; then `Settle` did not run and
    single points stood out (pole 60 mm in: 9.6 mm, now .12). It runs now whenever the skin was pushed.
  - Objects that do not give way (`LIMIT=1`, also `PLACED=1` / `POP=1`), front of the thigh (148 mm thick), pushed in by 30 / 60 / 100 mm,
    skin still inside by: ball 20 cm 5 / 26 / 44, block 20 cm 11 / 26 / 47, ball 10 cm 8 / 37 / gone through. Pole 4 cm 5 at 15 mm, swallowed from
    30; board edge 2 cm from 15; ball 3 cm from 10-15. The skin gives 55-65 mm at most. No spike (under 1.3 mm offline, 2.5 walking in the
    game), no shaking, back in .26 s. Faster than 2 m/s it clips more (block 20 mm in: 7 -> 13 mm at 3 m/s). An object that appears more than
    about 5 mm inside is not pushed out at all (one-sided contact). 35 FPS walking into a 20 cm block 120 mm deep.
  - A rigid item parented straight under a bone of hers is not a collider (the environment skips her own branch); skinned ones were.

## Butt and thighs dent under a hand (2026-12-17)

Report: a hand only pushed the thigh/butt away, no dent. Causes found offline (PROFILE=mm, PALM=1 in tests/LowerHarness.cs): the lower tissue's points are 3 cm apart, so fingers slipped between them (tissue moved 0.5-7 mm under a hand 25 mm in); the drawn skin is placed from the tissue each frame, so a finger deeper than its own thickness no longer met it; the smoothing then made one wide bowl. In the game the side of the palm pressed (capsules 16-21 mm, two-sided, never pushing the drawn skin).
- C2FastSoftSolver.FingerReach/FingerSink/HandMax (lower solver only, breasts 0: bit-identical): a hand capsule (up to 22 mm, palm included) is a paddle 12 mm wider to each side for the tissue, only inward, stopping 5 mm short of its underside.
- C2LowerBody: with a hand touching, the skin is settled with props only, then the hand's shape is pressed in (C2SkinSmooth.Relief, 5 passes, only near the hand). SdfWhich: solids push 0 all / 1 props / 2 hands.
- User settings (firmness .25, hold .5, spread 0), palm 20 mm in: butt 18->21 mm under it, 5 cm away 7.5->5.7; thigh 14 (clipping 6) -> 17, 5 cm away 8->5. Two fingers: skin inside 6.0->1.9 mm; hands on thighs 7.9->6.1. Stand-out 0.3->0.55 / 0.54->1.0 mm, folds as before. Same speed. PIPE 0 differ.
- Game (hand posed through the thigh above the knee): the leg was carved and pinched, skin up to 97 mm off. The "got past, to the inner side" rule with the palm counted as hand cut through. Now PressMost (3 cm from the animated place, tissue) and ReliefMost (12 mm, drawn shape): a deeper hand clips. Palm 60 mm in: skin moves at most 46 mm (butt) / 39 mm (thigh), without the cap 59 / 51.

## Squeeze: flesh gives round a hand (2026-12-17)

A touching hand only dented the butt and thighs as deep as it was posed (3–12 mm in the game), so the dent read as a wide shallow bowl. New per-part slider **Squeeze** (cm; butt 1.2, thighs 0.8, 0–3): skin round a touching hand piece (round, at most HandMax thick, at most 10 cm long: not rods or items) rises along its outward direction, none under the hand, full from 6 mm to its surface, gone at 3 cm, measured on the untouched skin. The lift is evened as vectors over 12 rings (scalar blur or the nodes' own outward directions left creases up to 175°), then Relief puts rows back under the fingers.
- Palm 20 mm in, butt: 2.6 cm off the palm 9.5 mm in → 2.8 mm (the bowl becomes a dent with flesh up round it); four fingers 10 mm in: a 3 mm rise beside them.
- ROUGH at default: two fingers 32° (17° off), hands on thighs 17° (15°); block slap, thrusting, landing unchanged. At 3 cm two fingers creases (112°), at 2 cm 42°.
- About 2–5 ms more skin work a pressed step, 0–2 ms between skins with the overlap. PIPE 0 frames differ; breasts bit-identical.
- Game feedback: flesh reached out to the hand like a magnet (Squeeze 3, hand at her side), and pressed skin sank so far the clothes stood off it ("jelly"). Now the squeeze only gives back what the press took, a soft min with the depth under the untouched skin (`soft`), never above it: a hand 4 mm off or 3 mm in moves skin out at most 0.3 mm (the jiggle's own). And `Sink`: on contact the drawn skin goes at most 1.5 cm under `soft`, easing from 8 mm, by shortening each row's whole move (shortening along the nodes' outward directions creased to 46°). Palm 45 mm in: ~15 mm instead of ~40. ROUGH default: two fingers 23°, hands on thighs 26°, thrusting 17°; at 3 cm hands 43°. PIPE 0 differ, breasts identical.

## Slider pass after game testing (2026-12-17)

Game feedback: Jiggle 0 did not stop it and 3 looked like 1; Speed and Ripple did nothing; Firmness barely changed; Shape hold 0.5 puffed the flesh up like a balloon when touched, more with Jiggle from touch at max; dents a wide bowl instead of a local dent (sketch: flat skin, a small dent round the finger).
- **Local dent** (`Localize`, `C2SkinSmooth.Fade`): on contact, rows within 3 mm of a capsule (distance, any capsule) or that an item would push once 3 mm deeper are the touch; the rest keep the tissue's move less the farther they are over the skin (Dijkstra over the weld groups), none from 2 cm + Dent spread x 4 cm on, then 8 membrane passes between the touch and the untouched skin. Runs last, after Relief (Relief's 5 rings spread the palm's dent again when it ran first). Palm 20 mm in, thigh: 3.4 cm off the centre 6.8 → 0 mm (spread 0), 1.4 cm wider per 0.4 spread. It also takes away the sway the 2 cm tissue gives the whole part while touched, which no jiggle slider steers (likely the "jiggle at 0").
- **Jiggle**: the swing's soft cap (Farthest 35 mm) now grows with sqrt(Jiggle); at 3 the neighbour strain limit still holds it (butt 26 → 35 mm on the landing).
- **Ripple**: the bottom swings up to 60% slower than the top (was 30%): butt 27.6 → 19.3 mm, thighs 1.0 → 2.5 s.
- **Firmness**: softness goes with (4/Firmness)^0.6 (was 0.35): 16 gives butt 14 mm instead of 21.
- **Balloon**: the thigh swing's inward cut (Squeeze/Inward along the core) applied only inward, so any back-and-forth swing averaged outward; now both ways alike.
- ROUGH defaults: all ≤ 25°, 0 edges over 25°. Spread 0 is steeper on purpose: thrusting 49°, hands on thighs 51°. PIPE 0 differ, breasts identical.
- Game video (thigh, Shape hold 0.5, a second character's forearm touching on and off): the thigh swelled 3–6 mm all round from hip to knee right after each touch ended, and the jiggle stopped while touched. Live probe: during contact the mean outward offset was ~0 (Localize), between contacts +3–6.5 mm at .55–.80 m: the tissue springing back unfaded. And the jiggle's dent (tissue − pose, everywhere) was large all over with a weak shape hold, so the under-hand damping held the whole part still and Jiggle from touch kicked all of it. Now: after a touch the fade keeps using the last touched rows (`nearKept`) until nothing is marked; the jiggle's dent counts only near a capsule or item box (`NearTouch`, 1 at it, 0 from 4 cm). Release test (thigh, hold .5, touch 3): skin 6–25 cm off moves at most 2.3 mm instead of 6.2. A resting hand no longer damps the landing jiggle (thigh 15.6 mm, as untouched; was 14.2 with 5 turns instead of 9). ROUGH unchanged, slap waves unchanged, PIPE 0 differ, breasts identical.

## Back to the peak build, then the breasts' own dent on the butt and thighs (2026-12-18)
- Game feedback: the hand-dent work after the best build so far did not work: go back to that build, then make the butt and thighs use the same deformation as the breasts. The installed plugin was restored to that build, and the source rolled back to match it (same DLL size to the byte; settings, panel, solver, lower body, jiggle and smoothing as they were). Squeeze, Relief, Localize, Sink, near-touch and the slider changes of 12-17 are gone.
- Same test on both: tests/dent.sh "0 3" presses one 8 mm fingertip 2/5/10 mm into a breast; LowerHarness `TIP=1 PROFILE=10` does the same on the butt and thigh. Breast at 10 mm, sink by distance from the finger 0-3/9-12/16-20/20-25/30-40 mm: 9.1 4.4 3.2 2.0 0.6. Peak butt: 5.1 4.5 3.4 2.5 0.7, with the finger 5.3 mm inside the skin: the lower body's settling after a touch (C2SkinSmooth.Settle) smooths after its last push, so the skin went back into the finger (the breasts' Smooth dents ends with the push).
- Now, in the breasts' order: push, the breasts' Dent spread (C2DentSpread, by the parts' Dent spread slider), Smooth dents, ... settling, then Smooth dents once more (`EndPushed` 6 passes) so the skin ends out of the fingers. As the breasts' detailed fingers on a coarse mesh (C2FingerSkin.SinkMax), rows may stay up to `EndInside` 2 mm in a finger (net 0.8 mm past the skin margin) so the skin closes over a pit instead of creasing.
- Butt at 10 mm: 6.8 6.7 5.6 4.5 3.8 3.2 2.4 1.5 0.7, finger 0.8 mm in: the rim matches the breast. ROUGH: thrusting, landing unchanged; block 36 deg (was 23), two fingers 25 mm deep 45 deg (17, the finger then 5.4 mm through), four fingers 25 mm into each thigh 81 deg, 3 edges a frame over 25 deg (9 deg, the fingers 7.9 mm through): the grooves and the flesh between fingers now show. Jiggle without touch unchanged (the new steps only run with something touching), slaps alike (butt block held 25 mm: 21.3 mm in at the middle, was 20.4), PIPE 0 differ, breasts identical. About 3-5 ms more a step while touched.

## Clothes over the butt and thighs: the breasts' garment follow and cloth wall (2026-12-18)
- Game feedback: the skin must not clip through the clothes; copy the breast solution and test it on the butt and thighs. The breasts have two parts: cloth near them follows the skin (C2GarmentFollow) and the drawn skin is held under the cloth (C2ClothWall). Both left the lower body out on purpose: garment binding looked only around breast skin, cloth on leg bones (pantyhose, shorts) was never bound, thigh skin was no candidate, and the wall dropped every butt/thigh row ("five times as many points").
- Now: binding also looks around Buttocks/Thigh skin; there only arm, hand and skirt bones are left out (cloth whose nearest skin is breast keeps the old limb rule). The wall's sheet takes the butt/thigh rows some bound cloth lies on, rebuilt when the bound cloth changes.
- Offline (LowerHarness `CLOTH=1`): tight cloth 1.5 mm over hips, butt and upper thighs, following the skin as FollowRows does, then the breasts' wall; landing, palm 25 mm into the butt, slap. Cloth not following (the game until now): skin through the cloth up to 29.5 mm landing, 17.5 mm slap, hundreds of points a frame. Following, cloth points as dense as the skin: 0. Cloth points 2 cm apart (`CELL=20`): 2.0 mm at about 1 point a frame; 3 cm: 1.1-2.9 mm, 0.4-4 points; the wall takes those in. Wall cost over 8.6k rows: about 6 ms a frame with 2 cm cloth, 12.5 ms with cloth as dense as the skin (Pose files every cloth face) - main thread, only while the cloth moves. Not yet seen in the game.
- Game test: touch helped a little, the jiggle still clipped through her stockings everywhere. Live probe (Kashima, read only): the cloth is updated every frame, but her stockings were not among the garments at all: OwnGarment took only the clothes slots top and bra (and accessories on chest bones). Her stockings are the pantyhose slot (o_panst_00_a, 2674 points), the panties the shorts slot. Now bottom, shorts, pantyhose and socks are followed too, and accessories rigged to waist, hips, butt or thigh bones.
- FPS in the game: 50 -> 15 with the leg clothes. Live timers (Kashima, read only), ms a frame: follow 15.4, shade 7.7, wall skin 2.9, wall hold 11.0, wall pose 3.0, spread 1.5 (frame 61.5). Bound: about 20000 cloth points over 12 meshes (shorts, two ribbons 3.2k each, pantyhose, bra...), wall sheet 12984 rows (was 3809).
  - Each garment's wall walked every sheet row (12 x 13k a frame): now only the rows it covers at rest and their neighbours (`covered`). Offline results the same.
  - Tighten (cloth pulled tight over narrow dents) is serial, 4-13 ms for 20k points (LowerHarness `TIGHTEN=1`); an early stop never stopped (smooth cloth keeps moving). Now it runs only for garments with points over the breasts (`OnBreasts`); over the butt and thighs it would sink cloth into every jiggle bulge anyway. Breast garments unchanged.
  - Shading took each point's bone map again: it now reuses the follow's map from the same frame (same values).
  - Sheet.SetReach (per-point search depth) added; offline it saved nothing, unused.
  - Measured after these: frame 48.1 ms (21 FPS): follow 7.5, shade 6.3, wall 16.5 (skin 2.8, hold 8.5, pose 3.7, spread 1.5). The wall was taken off the butt and thighs: the sheet is the breasts only again, as before 12-18; leg clothes still follow the skin (offline: coarse cloth then lets skin through 1-3 mm at a few points in a strong jiggle).
  - Without the leg wall: frame 37.0 ms (about 27 FPS): follow 7.5, shade 6.4, wall 5.4 (breasts only).
  - Shading summed each face into its three vertices on one thread (about 25k faces): now faces on many threads, then each shading head sums its own faces in face order (Heads/HeadStart/HeadFaces), so the same bits as before. The weld copy back runs on many threads too.
  - Threaded shading measured: frame 33.2 ms (about 30 FPS): follow 7.9, shade 4.2.
  - New way for clothes off the breasts (`FollowDirect`, `DirectFollow`): the clothes and the body share a mesh space and bones, so each cloth point takes its skin's own soft offset (mesh space) with no bone maps, keeps off the skin as it sat at rest (mesh space), and turns its normal the way its skin's normal turned (no faces). `PrepareDirect` checks each garment once in the current pose: bone map against the nearest skin point's (under 3 %), its rest place (under 2 mm), bone weights by bone name (difference under .3). Under 90 % of points in the same space: the full way as before. Points whose bones differ take the full way for their offset.
  - The breast wall now poses only clothes over the breasts (the leg clothes were posed and searched for nothing).
  - Not measured yet in the game (Studio was in another scene); probe softbody-video/butt/direct_probe.py.
  - In the game the first `FollowDirect` was refused by every garment (frame 36.1 ms, follow 7.8, shade 4.3: no gain). The clothes are on the body's own bones, but each mesh is saved in another place (about 1 m off; shorts and ribbons also a quarter turn). `SkinSpace`: ToSkin = body bind^-1 * garment bind, the same for every used bone (checked to .5 mm; live 0.00 mm). Body shape offsets (BlendOffset) now count in the rest gap.
  - Points whose bone weights differ from their skin's by .2 or more, or which land over 1 mm or 3 % off, keep the old sums exactly (world gap, inverse). Live, new against old (fit_probe3.py): fast points pantyhose 81 %, ribbons 81-86 %, bra bottom 72 %, shorts 48-65 %, op_a 0 %; apart .1 mm typical, .75 mm at worst (99.9 %).
  - Shading, new against old (shade_probe.py): the old turned normals up to 25-53 deg (99 %) on narrow straps that moved about 1 mm; the skin under them turned 2-9 deg, and so do the clothes now.
  - Measured with `SkinSpace` working (every leg piece on the fast way): frame 31.3 ms, shade 4.3 -> 1.7, but follow still 7.2. Tighten is 0.8 of it (bra only); the rest was Unity's Vector3/Matrix4x4 temporaries, which this Mono copies on every operation.
  - `C2ClothMath`: the same per-point loops in plain numbers, the gap against the skin summed in the same pass, bone maps from flat arrays, the weld by a ready table (HeadOf) instead of clearing and filling heads each frame. In the game's Mono (`sh tests/cloth.sh`, 13000 points, one thread): follow 17.2 -> 4.7 ms, weld and turn 4.2 -> 1.0, full way 15.8 -> 5.5; apart under .0002 mm. Used for the bra too (FollowRows, BackRows, and its face shading).
  - Plain loops measured in the game: frame 28.4 ms (35-37 FPS): follow 7.2 -> 3.1, shade 1.7 -> .9. The host's whole work is 14.0 ms a frame (followers 9.2, capture 2.7, setters 1.6, collisions .7; softbody-video/butt/phases_probe.py); the other 12.5 ms are the game's.
  - Breast wall: the ray test no longer copies a 60 byte face for every test, the grid of faces is filled in one pass (each face's cells kept, then counted and placed) and over several threads when one garment is worn. `sh tests/wall.sh` (real skin and cloth, the game's Mono): pose 1.4 -> .75 ms, hold 3.2 -> 1.8; results apart .0004 mm at most (rounding). Grid cells of 10 and 20 mm were no better than 15.
  - WayRows in plain numbers; following is handed over from about 100 points a thread (a handover costs .0005 ms), so the small garments use every thread.
  - Fast wall measured in the game: frame 23.9 ms (42 FPS), host 11.0 ms a frame: followers 6.7 (follow 2.75, shade .76, wall 2.2: skin .45, hold 1.10, pose .39, spread .27), capture 2.75, collisions .68. All of 12-18: 61.5 -> 23.9 ms with her leg clothes on (50 FPS before they followed).

## Skin through the stockings on the back of the thighs (2026-12-18)

- Cause: the stocking lies .4 mm over the skin and its faces are 41-55 mm wide there. It follows the skin at its own points only, so a bulge between the corners cut through the flat face. With no soft motion nothing came out.
- `C2ClothCover` (from `C2GarmentFollow.CoverSkin`, both ways of following): each skin point under a face at rest is tied to its place on that face; where it would come nearer than at rest, the face's corners go out along their normals, just far enough (at most 20 mm). Outward only. `HoldBetween = false` switches it off. Every skin point counts, also skin that never moves.
- Cloth that slid over .5 mm sideways off its place gets a little more room (`SlipPart`, at most 1.2 mm): under 1 % of the points.
- Hips: a cloth point on leg bones counts as on a limb only as far as the skin under it is not. Before, 54 stocking points at the hips followed at part strength.
- `C2LowerVolume.Carry` closes gaps in the soft skin (`Gaps`): at the front of the left hip two patches of 2 and 7 places lay nearest to fixed points of the volume, were not carried and stood still while the skin round them moved 10 mm. The jiggle's own fade still treats them as still, so the jiggle is as it was.
- Over the knee (`Below`, .75 m in the bind pose) the skin nearest to fixed points is carried too, and what touching does fades out over `KneeEdge` = 5 cm (`C2LowerBody.Ease`). Before, a hand there pushed the last soft skin 20 mm away beside skin that cannot move: a torn step. Price: a hand pressed in the last centimetres over the knee sinks up to 8 mm into the skin.
- `ROUGH=1 ONLY=7,8 sh tests/lower.sh 0` (a hand behind each knee): edges folded over 25 deg 34 / 48 -> 19 / 23 a frame. The other cases (hips, slaps, landing) and the breasts are unchanged; a hand on both thighs within 2 deg.
- In the game (walking scene, fix off / on in the same run, 30 pairs a stage, butt/hold_test7.py + hold_look2.py), stocking: jiggle 3.0: 24 of 30 frames with skin out, 252 points -> 0. A hand pressing over the knee, jiggle 1.23: 20 frames, 226 points -> 0. Both at once: 28 frames, 284 points, 2.66 mm -> 3 frames, 1 point each, .32 mm. "Off" here switches off `HoldBetween` only, the skin changes are in both.
- Not changed: one skin point at the crotch comes through the shorts (o_shorts_0) in some frames, with and without; bra_top_b cuts the skin with no soft motion as well.
- Cost: following 2.41 -> 2.75 ms, frame 23.2 -> 23.6 ms (42 FPS).
- Tests: `sh tests/cover.sh`, then `python butt/cover_check.py` in softbody-video. Its copied data has points at the crotch that are up to 11 mm off from the drawn ones; only the game counts there.

## Dead code out of the DLL (2026-12-18)

- Found with a Mono.Cecil check over the built DLL: every method and field not reached from Unity's messages, the Harmony patches or `SoftBodyApi`. A release build now has none. 785 lines fewer in `src`.
- `C2SoftMeshContact`: the one-body path (`Apply`, `Publish`, `RefreshDisplayedNormals`, the breast spheres and the sleep/wake probe round them). Both characters have gone through `C2SoftMeshContactGlobal` since 0.4.11, so nothing called it. With it went the old whole-plugin sleep of *Only when touched*: what rests today is the solver (`breastsRest`, `C2LowerBody.SkipIdle`), the skin is still read every frame.
- `C2FastSoftSolver.CollideFaces` and its helpers (`CapsuleFaces`, always off: faces popping in and out of contact made the surface twitch).
- Notes and counters nobody read: the collision snapshot's lists and coverage texts, the notes of `C2Environment`, `C2CharacterGeometry`, `C2CharacterContactMeshes` and `C2BoneCapsules` (some were put together every frame).
- What only the tests use is inside `#if TESTVER`: in the Test Ver and in `tests/*.sh` (`-define:TESTVER`), not in the released DLL.
- The on/off switches used for comparing in Studio stay; they cost a few bytes. `Parallel` and `OneSided` are user settings.
- The older harnesses compile again: `C2SoftHalves` asks `C2LowerBody` how many threads are free, `tests/HarnessStubs.cs` now answers.
- Checked, code before against after: every `tests/*.sh` and the older harnesses give the same results (checksums equal, only times differ), the overlap checksums also built without `TESTVER`. In the walking scene: 23.7 ms a frame (was 23.6), stocking 322 points out -> 0 while jiggling. Two characters, inspection, pause/step, off and on (softbody-video/butt/two_bodies.py): the same as the build before.
- Found there, in the build before too, not fixed: with a second character .2 m in front (the bodies inside each other) the solver gives 7 frames and then none for as long as she stays (14 s watched), the skin held as it was (124 mm out). At .3 m and 1.5 m it runs. Cause not looked for yet.

## Spikes in the groin, garbage and big rooms (2026-12-21)

- **Spikes when the inner thigh is touched:** at the edge of the butt's and thighs' volume a skin row's nearest node can face the cut side, so the skin was carried out over the fingers. Rows now use the skin's own direction in this pose (`C2SkinNormals`), and the hold fades at the front edge (`C2LowerBody.TopEdge`). 31 copied places: neighbours apart 24.7 -> 3.5 mm on average, torn edges 52.8 -> 1.1, faces turned over 40.2 -> 0. With the hand 30-40 mm deeper than in the scene steps of 9-18 mm remain.
- **Butt and thigh step:** smoothing, waves and the capsule search use vectors and only the rows that are pushed (`C2SkinLanes`). 22.2 -> about 14 ms a step in the tests; `VEC=0 tests/lower.sh` runs the plain loops, at most .06 mm apart. The nine fast motions (`ROUGH=1`) come out the same.
- **Half-second freezes:** one garbage collection stops Studio for 650 ms (1.7 GB heap), and the plugin made 8.9 MB of garbage a second. Bone names, paths and status texts are kept, the face copy, packed bones and small arrays are reused, and items' meshes are read every 30 captures. `Array.Sort` on floats boxes every comparison in this Mono: `C2DentSpread` sorts by itself. `tests/mono/MonoAlloc.cs` names who allocates.
- A snapshot's face buffers go back once every step made from it has its result (`C2NativeCollisionSnapshot.Release`), never while something is inspected.
- **"Inspection" is on by default** and made the solver copy every step, and kept a still pose from ever resting, even with nothing shown. Now it only counts while something is shown or paused. Breast solver, still pose: 9.9 -> 1.4 ms CPU a step.
- **Rooms and floors:** a mesh over 1.5 m is passed over in blocks of 16 triangles (`C2ColliderBuilder.Extent`). A room of 128,000 triangles: 15 -> .1-.2 ms. `tests/rooms.sh` compares with looking at every triangle.
- Breasts against the build before: the same while she sways, at most .13 mm apart with hands on them.

## The main thread, not the processor (2026-12-21)

- Live in the bar scene (Kashima, butt and thighs on, skin of 20,331 points): 40 FPS and 31 % CPU with soft body on, 158 FPS and 16 % off. The build before had already cut the CPU, but not the time of a frame: our `LateUpdate` was 16.9 of 24 ms, all on Studio's main thread. No collection in 40 s, longest frame 165 ms.
- Where it went: skin held under the clothes 7.1 ms (it had moved to one thread with the vector loops), skirt 3.6, uploads of the skin 2 (about .9 each for vertices and normals, on a mesh of its own as well: that is Unity's own cost), clothes following 1, capture and collisions 1.1.
- **The wall runs beside the main thread** (`HoldSkin`, `EndWall`): a thread of its own with two helpers. Meanwhile the main thread sends the normals and lays the skirt; `LayerJiggle` waits for it before the skin's vertices go out, so nothing is a frame late. Another plugin's jiggle on the skin: the old order. `C2WorkerPool.Begin/Join`; while it waits, the main thread takes pieces of the work itself.
- The rays of `HoldFast` are split over threads: the same numbers to the last bit (`tests/wall.sh`), 3.4 -> 2.2 ms there.
- **A skirt and what is near it** (`C2SkirtTouch.Look`): every point was measured against all 44 capsules of her arms, 1.2 ms a frame. Each has a box now: .59 -> .075 ms in the test, 1,500 random cases with the same contacts.
- A skirt no longer sees the skin as the clothes push it in (the breasts only).
- New timers in the parts list: `lastSkin`, `skirt`, `wWait`.

## A skirt lies on the ground (2026-12-22)

- The skirt met hands, bodies and small items, but no surfaces: it hung through floors, seats and walls. `C2SkirtGround` takes the triangles the breasts meet too, so everything around her that they know. The rule "no rooms for the skirt" is gone (`Room`, `PropAcross`, `propsFrom`, `small`): since big meshes are passed over in blocks they cost .1-.2 ms.
- The breasts are pushed out of the nearest triangle whatever the depth. That isn't enough for cloth (thin floors, walls from behind). Each free point has up to three planes a frame, only of what it is in front of. One that went through a triangle keeps that plane until it is out. Where nobody knows the side (put on, moved far, a room has just come): the surface that carries her there, straight up, else the first between her leg and the point.
- Tried and dropped: lifting the cloth from below bit by bit (caught under her shins); letting the ground rise under her while she puts it on (folds in the floor). Kept: putting it on again once the ground is known, if any point is over 3 cm deep.
- `tests/ground.sh <scene> [out] floor=0 box=... wall=... tilt=... up=...`, picture with `softbody-video/butt/ground_look.py`. Kneeling on the floor: 0 points under it at rest (was up to 398 of about 820, 30 cm). Bench 2-7, box beside her 12-15, all at most 3.5 cm in and hidden by it. Slopes, dresses, the layered skirt, a stool: 0-12. One frame of a pose switch may still show some.
- In the game's Mono: .2 ms a frame on a plain floor, .4 with 7 cm tiles, 1.5 with 2 cm tiles, nothing without ground. It still comes to a full stop.
- Meshes of more than 3,000 points are read again less often (a hundredth of their points in captures): the copies of a map were megabytes of garbage.
- Dance, layered skirt and breasts: the same numbers as the build before.

## Ready for 0.4.13: measuring code out of the DLL (2026-12-23)

- The timers and counters used for the speed work are out of the released DLL. `Clock`, `Lap` and `Took` are partial methods with a body only in `src/C2Timing.cs` (`TESTVER`), so a release build has neither them nor the calls. Gone altogether: the allocation profiler, every `PerformanceJson`, `SoftBodyApi.Performance()` (nothing used it) and the notes of `C2Environment` and the collision snapshot.
- The "Soft body timing" line goes to the session log only, no longer to BepInEx's.
- Help texts that were out of date: clothes do follow the butt and thighs, and the collision switches count for the skirt too.
- `tests/game.sh` finds the game (`KK_GAME_ROOT`, or `tests/local.sh`, which git ignores) and builds the Mono host for the other scripts. Each script has a snapshot file of its own, so they can run side by side.
- Checked against the build before: `overlap.sh` (same checksums), `lower.sh`, `rooms.sh` (0 of 240 wrong), `wall.sh`, `cloth.sh`, `pass.sh`, `cover.sh`, the dance, the layered skirt and the ground cases give the same results. The release DLL has no unused method, field or type.

## Switches, a tutorial, and Detailed fingers locked (2026-12-23)

- **Detailed fingers is locked off** for 0.4.13, to be reworked next. Its field has the range 0 to 0 (`SBField.Locked`), so the panel, a scene, a character or the config file cannot set it; the config entry goes back to false by itself. The panel shows it grey with a note. The code stays, and the test programs still run it by putting the value in directly. To bring it back: the range 0 to 1 in `SBSettings.cs`, the normal `Config.Bind` in `SBPlugin.cs`, the plain `Switch` in `DrawContact`, and the hint on the Capsules tab that it replaces the finger capsules.
- **Soft breasts** (`SB.Breasts`, config "Breasts / Soft"): off, `Process` skips the solve (`LeaveBreasts`) and `Draw` copies the pose, so they are what the game and other plugins make them. Also off then: their skin detail, the collision capture round them, the wall of the clothes, the bust collider filter, and our hold on the jelly plugin's breast physics. Another soft character still meets their skin. No restart when it is switched.
- New part of `tests/lower.sh`: breasts off, a finger 4 cm in moves the skin 0.0000 mm, on again 19.9 mm, off again 0; the butt under a hand is the same to the last bit with and without the breasts.
- **Skirts lie on her** is off by default. Configs that already have the entry keep their value.
- **Tutorial** (`SBPanelTour.cs`): six steps in a card at the foot of the panel; each turns to its tab and frames what it is about. Shown once per `TourOf` (config "Interface / Tutorial seen"), so a later version gets a new one by changing that constant and the steps. The Test Ver doesn't open it by itself.
- `overlap.sh` gives the same checksums as before.

## Inspection shows all of it (2026-12-23)

- It drew only the breast volume, only while the breasts were on, and stopped at 2,800 lines of contact shapes: one other character's meshes (with "Characters as simple capsules" off) used them up before the rest came.
- `C2Inspection.cs` puts together what is drawn, once a frame after the skirt: the points of the breasts and of the butt and thighs (`C2DeformationDebugFrame`: how far each is off the pose, put on the pose of now), the skirt's cloth, their pins, and the contact shapes by the solvers' own rules (`C2ColliderBuilder.Counts`). With Contact shapes on, `C2BoneCapsules` also lists capsules too far away to matter (`Parts` 0, drawn pale); no solver reads those.
- `C2DeformationOverlay.cs` draws meshes as Unity meshes of lines, every edge once and without a limit; a mesh over 1.5 m only where it is near her. "Hide what is behind" shrinks the drawing a little towards the camera instead of moving every point.
- Pause and One step hold the skirt too (`C2SkirtCloth.Carry`: it goes along with her hips as it hangs).
- The Global tab shows every active character, a character's tab only that one.
- An inspected step may run beside the main thread and rest like any other: looking changes nothing (`tests/lower.sh`: the skin is the same to the last bit for all seven mixes of the switches). The cyan points are the volume's: under a hand 1 cm in they move as far as the skin (8.9 and 8.7 mm); deeper, thin fingers slip between them and the skin's own contact makes the rest of the dent.
- `tests/skirt.sh pause`: 40 paused frames of a dance slide the skirt 0.0001 mm on her. `overlap.sh`, `rooms.sh`, `dent.sh`, `wall.sh`, `cover.sh`, `pass.sh`, `cloth.sh` and the skirt give the same results as before.
