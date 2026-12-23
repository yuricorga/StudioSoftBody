# Studio Soft Body

Soft **butt, thighs and breasts**, and **skirts that hang like real cloth**, for **Koikatsu
CharaStudio** (BepInEx plugin).

Hands, mouths, other characters and Studio items press, squeeze and dent the skin. The tissue
keeps its volume and jiggles, skirts lie on her instead of floating around her legs, and her
other clothes move along with the skin. You choose which parts are simulated.

> **Status: prototype test build (0.4.13).** The history of every version is in
> [docs/DEVLOG.md](docs/DEVLOG.md). Bug reports with screenshots and `BepInEx\LogOutput.log` are
> very welcome, especially with other body, shader and clothing mods.

## New in 0.4.13

- **Soft butt.** Hands and items press into it, it jiggles when she moves or lands, and a slap
  sends a wave through it.
- **Soft thighs.** The same for the thighs: strongest at the top, fading out before the knee.
- **Skirts as cloth.** Skirts and dresses lie on her skin, on the ground and on furniture, and
  hands, arms, bodies and items push them. Long skirts, layered skirts and one-piece dresses too.
- **Much less CPU** for the breast physics: about a third of 0.4.12 in tests while she moves.
- A short **tutorial** in Studio, and an on/off switch for every part.

Butt, thighs and skirts start switched off, because they cost extra CPU. Turn on **Soft butt** and
**Soft thighs** at the top of their tabs, and **Skirts lie on her** on the Look tab.

## What it does

**Butt and thighs**

- **Dent** under hands, other bodies and Studio items, and go back to their shape.
- **Jiggle** when she walks, turns, lands or is slapped.
- **A tab each,** with sliders for firmness, jiggle, speed, ripple and how far down the thighs it goes.
- **Shorts, stockings and other clothes** there move with the skin.

**Skirts and dresses**

- **Lie on her** hips and thighs and fall between her legs, when she stands, walks, squats, sits
  or dances.
- **Rest on the ground,** on furniture and against walls. A long skirt spreads out when she kneels.
- **Hands, arms, bodies and items** push them.
- **Layered skirts** keep the petticoat under the top layer, also when both are one mesh.

**Breasts**

- **Hands** press, grab, pinch, lift and twist them: her own hands and arms, or another
  character's.
- **Two soft characters** press breast to breast, and both sides dent.
- **Mouths** touch with their real shape, following the expression, and can suck the skin in.
- **Firm nipples** press, bend and sink as one piece, as firm as you set them, and stretch
  when sucked.
- **The rib cage** stops hands and items from pushing a breast into the chest.
- **Studio items, penises and penis accessories** press and lift, also between the breasts.
- **Tops, bras and chest accessories** follow the skin. The breasts do not come out through them.
- **Paint** parts of the breast softer or firmer, with the colours shown on the skin.
- **Small breasts** use a lighter volume made for their size.
- **Finer breast skin** for round dents; overlays, shaders and Material Editor still apply.
- **They sleep** when nothing touches them, and the game's own breast physics, or those of a
  bone-physics plugin, are shown unchanged. Set *Simulate* to *Always* for weight, sway and
  bounce as well (costs more CPU).

**For all of it**

- **Choose what is simulated:** breasts, butt, thighs and skirts each have their own switch.
- **Settings per character,** saved with the scene. What you don't change on a character
  follows the global settings.
- **Collision shapes** of every character can be shown and edited, and *Inspection* draws what is
  simulated and what it can touch.

## Support

Studio Soft Body is free and open source, and every release stays free. If you want to
help keep it going, you can support it on Patreon: <https://www.patreon.com/cw/u43607795>

## Download and install

Get `StudioSoftBody-<version>-prototype.zip` from the
[latest release](https://github.com/yuricorga/StudioSoftBody/releases/latest), close
CharaStudio, and unzip it into the game folder, the one that contains `CharaStudio.exe` and `BepInEx`.

Full player instructions are in [docs/INSTALL.md](docs/INSTALL.md): install, requirements,
supported bodies, usage and troubleshooting. In short:

| Needed | Helpful |
|---|---|
| Koikatsu (KK, not KKS) with CharaStudio | ConfigurationManager (F1 settings) |
| BepInEx 5 (tested 5.4.23) | A modpack such as BetterRepack |
| KKAPI (tested 1.46.1) | |
| A supported female body: all BP and SAC uncensors, Profundis, KK LO, Moderchan | |

In Studio, press **F9**, select the character, and turn on **Soft body** in the panel.

The panel opens with **F9** or the soft-ball button on Studio's left toolbar; it starts
closed every time Studio starts, except the first time, when a short tutorial opens it
(Tools > Show tutorial shows it again). At its top you choose whose settings you change: Global, or
one character (selecting a character in the workspace does the same). Its tabs are Breasts,
Butt, Thighs, Contact, Look, Paint, Capsules and Tools. Hover a setting for help, or click **?** to read the help
under each one. The panel and the main settings are explained in
[docs/INSTALL.md](docs/INSTALL.md#how-to-use).

## How it works

- **Two layers.** The game's breast bones still do the large swing. On top of them, each
  breast is a tetrahedral volume (1,873 nodes for both breasts, 1,004 for small ones) solved with **XPBD**:
  goal springs to the animated pose, edge and volume constraints, friction contacts, and
  a fixed 480 Hz substep. It runs on two CPU threads, one per breast, inside the game,
  with about one frame of latency. The inner loops use the vector instructions of the game's
  own Mono (`src/C2Vectors.cs`, `src/C2SoftLanes.cs`), and a pose that holds still stops
  being solved.
- **Butt and thighs.** One more volume beside the breasts, with its own thread
  (`src/C2LowerBody.cs`). Hands dent it like the breasts; the jiggle swings the flesh on top of
  her pose (`src/C2LowerJiggle.cs`), and a slap sends waves over it (`src/C2LowerWaves.cs`). Its
  skin is split finer, because the game's triangles there are 2 to 3 cm wide.
- **Skirts.** The hanging part of a skirt or dress is simulated as cloth (`src/C2SkirtCloth.cs`)
  against her drawn skin, hands, items and the surfaces around her (`src/C2SkirtTouch.cs`,
  `src/C2SkirtGround.cs`). Of several layers, the one that goes all round her is simulated and
  the others ride on it (`src/C2SkirtRide.cs`); layers sewn into one mesh are told apart first
  (`src/C2SkirtLayers.cs`). A skirt that ends up on the wrong side of a leg is put on again.
- **Contacts.** Other characters are simple shapes along their bones (capsules, flat boxes
  with round edges for palms, torso and feet, and a ball fitted to each breast), measured once
  from their skin. Penis accessories and skinned
  Studio items get capsules along their own bones. Other Studio items are distance grids,
  and they push only from outside: an item inside the breast never drags it from within.
  Her two breasts collide with each other where something presses them together; with two
  simulated characters this turns off by itself (it can be turned back on). Tissue dragged
  too far out of the breast's own shape slips off, so a hand that left can't keep pulling it.
- **Mouths.** Another character's face and lips are captured as triangles near the breasts,
  so skin can enter an open mouth, but not through the cheeks or chin. Suction seals on a
  circle at the lips and draws the skin in along the mouth's axis. Teeth and tongue do not
  touch.
- **Two soft characters.** Each one gets the other's breast skin as it is displayed and
  holds its own skin outside it. A share of the overlap is taken out per frame, by time, so
  the contact is equally fast at any frame rate from 45 FPS up.
- **Nipples** are firmer than the breast: they move and turn with the areola as one piece,
  flatten when pressed and stretch when sucked.
- **Hands and fingers.** Fingers and thumbs (capsules up to 12 mm in radius) are one-sided:
  tissue that a finger gets past goes inward under it, never outward over it, so skin
  can't close over a hand. That tissue is carried round the finger gradually, at most
  0.5 mm per contact pass, so the dent forms smoothly and holds still. After the transfer
  to the visible mesh, any skin vertex inside a finger, or lying just over one, is moved
  under it. Hand and arm colliders
  from bone-physics mods (KK_Colliders) are taken off her breast bones while she is
  enabled, so hands touch the skin instead of pushing the whole breast away
  (`src/C2BustColliderFilter.cs`).
- **Rendering.** The body mesh is cloned per character, and solved node motion is
  carried to the skin vertices through fixed barycentric frame bindings. The top, the
  bra and accessories worn on the chest are bound to the nearest skin vertices within 3.5 cm
  and follow them (`src/C2GarmentFollow.cs`). The drawn skin is then held under that cloth, so
  a breast does not come out through it (`src/C2ClothWall.cs`). This is for the picture only:
  the simulation does not feel the cloth.
- **Breast skin detail.** The body mesh is too coarse on the breasts for a
  finger dent, which shows as flat facets. The cloned mesh can split each breast
  triangle in two or four (*Skin detail* x2, x4; off by default).
  New vertices are exact midpoints, so UVs, vertex colours, skin weights and blend shapes
  stay unchanged and every shader, overlay and Material Editor setting still applies.
  The ring at the edge is bisected, so there are no cracks
  (`src/C2BreastSubdivision.cs`). *Smooth dents* then relaxes the skin around a contact
  for three passes and pushes it back out of the fingers, which rounds the crease
  (`src/C2SkinSmooth.cs`).
- **Small breasts.** The first volume was prepared on very large breasts and fits small
  ones badly. Breasts under about 1.1 litres each are measured when a character starts and
  get a second, lighter volume. Only its skin nodes are bound to the skin; the chest wall
  and the inner nodes are laid between them (`src/C2VolumeFit.cs`).
- **Edge and shading.** Movement fades out over a band around the simulated skin, so no
  ledge shows there (`src/C2SkinEdge.cs`). Each vertex keeps the game's normal and turns it
  as the posed surface turned; both sides of a UV seam always match
  (`src/C2SurfaceNormals.cs`).
- **Settings.** The BepInEx config holds the global settings. A character's own ones are
  kept in the scene file and laid over them; each solver step gets one fixed set
  (`src/SBSettings.cs`, `src/SBScene.cs`).
- **Bodies.** The volume ("bank") was prepared on the BP Innie body. Other uncensor
  bodies carry the same breast vertices in the same bind positions, numbered
  differently. The plugin remaps them by position when a character is enabled
  (`src/C2BodyRemap.cs`).
- **Rest mode.** With *Simulate: Only when touched* (the default), nothing is captured or
  simulated until something comes near the breasts, and then they only deform. With *Always* they are
  simulated all the time, with weight, sway and bounce.

The development log with measurements and design decisions is in
[docs/DEVLOG.md](docs/DEVLOG.md).

## Building

Requirements: Windows and a Koikatsu install with BepInEx and KKAPI. Game and mod
assemblies are referenced from your install and are not part of this repository.

Open `StudioSoftBody.csproj` in Visual Studio, or build it with the MSBuild that ships
with Windows (.NET Framework 4):

```
C:\Windows\Microsoft.NET\Framework\v4.0.30319\MSBuild.exe StudioSoftBody.csproj /p:GameRoot="C:\Games\Koikatsu"
```

The output is `bin\KoikatsuStudioSoftBody.dll`, a single file with the bank, the
default skin tuning and the body reference embedded. You can set the `KK_GAME_ROOT`
environment variable instead of passing `GameRoot`. Add `/t:Install` to copy the DLL
into `<GameRoot>\BepInEx\plugins\StudioSoftBody` (close CharaStudio first).

A release zip is just that DLL in `BepInEx\plugins\StudioSoftBody\`, with
`docs/INSTALL.md` next to it as `README.md`.

The plugin starts no other process (no PowerShell, Python or other programs). The only
files it uses are its BepInEx config, its saved skin tuning, paint maps, capsule changes and an optional custom bank in
`BepInEx\StudioSoftBody-data\`, and the log of the last session, which it writes to
`BepInEx\StudioSoftBody-logs\latest-session.log`.

## Repository layout

| Path | Contents |
|---|---|
| `src/` | Plugin source (C# 5, .NET 3.5 profile of the game) |
| `src/SBPlugin.cs` | Plugin entry, global settings |
| `src/SBPanel*.cs` | F9 / toolbar panel: contents, rows, look, tutorial |
| `src/SBSettings.cs`, `SBScene.cs` | Settings per character, and saving them in the scene |
| `src/C2FastSoftSolver.cs`, `C2FastSoftBackend.cs` | XPBD solver and its background thread |
| `src/C2SoftMeshContact*.cs` | Mesh leases, capture, publication to the skin |
| `src/C2HostParallel.cs` | Splits the per-vertex host loops across worker threads |
| `src/C2PreparedNativeBank.cs`, `C2BodyRemap.cs` | Bank loading and remapping to other bodies |
| `src/C2BreastSubdivision.cs`, `C2SkinSmooth.cs` | Finer breast skin and smooth dents |
| `src/C2VolumeFit.cs` | Lays the small volume into a breast |
| `src/C2SkinEdge.cs`, `C2SurfaceNormals.cs` | Skin around the simulated area, shading of the moved skin |
| `src/C2GarmentFollow.cs`, `C2Cloth*.cs` | Clothes following the skin, and the skin held under them |
| `src/C2Lower*.cs` | Butt and thighs: volume, solver, jiggle, slap waves |
| `src/C2Skirt*.cs` | Skirts as cloth: layers, contacts, ground |
| `src/C2Vectors.cs`, `C2SoftLanes.cs`, `C2SkinLanes.cs` | The same loops with vector instructions |
| `src/C2WorkerPool.cs` | Helper threads that sleep between jobs |
| `src/C2Timing.cs` | Timers for development, only in the test version |
| `src/C2MaterialBrush.cs`, `C2PaintMap.cs`, `C2SoftMeshPaint.cs` | Paint mode |
| `src/C2Inspection.cs`, `C2DeformationOverlay.cs` | Inspection: what is simulated and what it can touch, and drawing it |
| `src/SBCapsuleEdits.cs`, `SBCapsuleGizmo.cs` | Changes to the collision shapes, and drawing them |
| `src/SBBuild.cs` | Name and ids of the build; `/p:TestVer=true` makes one that loads next to the released plugin |
| `src/C2NativeCollisionSnapshot.cs`, `C2BoneCapsules.cs`, `C2CharacterContactMeshes.cs`, `C2FastSdf.cs` | Contact world: items, other characters, mouths |
| `src/C2BustColliderFilter.cs` | Takes hand and arm bone-physics colliders off her breast bones while enabled |
| `src/C2ShapeEditorCompat.cs` | Keeps KKShapeEditor on the original mesh while the soft body shows its own |
| `src/C2JellyCompat.cs` | Starts from the game's mesh, not IsvratEverythingJellyPhysic's working copy; collects its jiggle |
| `src/C2JellyLayer.cs` | Adds IsvratEverythingJellyPhysic's jiggle under the soft body's deformation |
| `src/breast-source-reference.txt` | Bind positions of the bank's source vertices (embedded in the DLL) |
| `assets/isotropic10-native-bank.bin` | Prepared breast volume, a checksummed binary data file (embedded in the DLL) |
| `assets/small-breast-volume.bin` | The lighter volume for small breasts, in the same format |
| `assets/lower-body-volume.bin` | The volume for the butt and thighs |
| `assets/Mono.Simd.dll`, `lib/simd/` | Types that let the game's Mono use vector instructions, and their source (embedded in the DLL) |
| `assets/default.materials.json` | Tested skin tuning (embedded in the DLL) |
| `StudioSoftBody.csproj` | Build project |
| `tests/` | Offline harnesses that run the solver and the cloth without Studio |
| `docs/` | Player instructions and the development log |

The bank is data, not code: node rest positions, tetrahedra, chest pins, material
values, and how nodes and skin vertices bind to the body mesh, read by
`src/C2PreparedNativeBank.cs`. "native" in some names is historical.

## Tests

The `tests/` harnesses are small console programs. Compile one together with
`tests/HarnessStubs.cs` and the `src/` files it uses, then run it on
`assets/isotropic10-native-bank.bin`. For example, the body remap check (from a
Command Prompt in the repository folder):

```
C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe /nologo /langversion:5 /nowarn:675 /out:tests\RemapHarness.exe /reference:"C:\Games\Koikatsu\CharaStudio_Data\Managed\UnityEngine.dll" /resource:src\breast-source-reference.txt,StudioSoftBody.breast-source-reference.txt tests\RemapHarness.cs tests\HarnessStubs.cs src\C2PreparedNativeBank.cs src\C2BodyRemap.cs src\C2VolumeFit.cs
tests\RemapHarness.exe assets\isotropic10-native-bank.bin <innie.mesh> <other.mesh>...
```

The hand check, `tests/FingerHarness.cs`, presses a four-finger hand into the breast
(slowly, fast, placed deep in one frame, pressed then slid, and at 45 degrees) and fails
if skin covers any finger or any skin vertex sits inside one. It also reports the physics
time per frame, and how much the skin still moves while the hand holds still (a settled
dent should not twitch). Compile it with `tests\HarnessStubs.cs`,
`src\C2PreparedNativeBank.cs`, `src\C2BodyRemap.cs`, `src\C2VolumeFit.cs`, `src\C2FastSoftSolver.cs` and
`src\C2FastSdf.cs` (same options as above), then run:

```
tests\FingerHarness.exe assets\isotropic10-native-bank.bin <innie.mesh> [depth_m=0.03]
```

The `tests/*.sh` scripts (Git Bash) build and run the newer ones, most of them in the game's own
Mono. Set `KK_GAME_ROOT` first. Some need poses and clothes copied from Studio, which are not
included here.

The `.mesh` files are a body's bind vertices and triangles exported from the game
(two int32 counts, then floats and int32 indices); none are included here.

## Compatibility notes

- Studio only. It doesn't run in the main game or in Maker.
- Turning the soft body on is per character and is not saved in scenes or cards. A
  character's own settings are saved in the scene.
- Bone-physics plugins can stay installed; with *Simulate: Only when touched*, the soft
  body replaces them only while something touches the breasts.
- KKShapeEditor (tested 2.0.8): layer weights change live on the soft body. While you sculpt,
  select faces or subdivide, the soft body pauses, and it returns with the new shape.
- IsvratEverythingJellyPhysic (tested 1.1.0): with **Jelly jiggle underneath** on (Tools tab,
  OTHER PLUGINS; on by default), it keeps jiggling a character while the soft body is on for
  her, and the soft body's deformation goes on top. Her breasts are the soft body's alone: its
  breast physics turns off for her and comes back when the soft body lets her go (its saved
  Breasts setting is not changed). Where the skin is pressed, its jiggle fades out.
  With the switch off, it pauses on her (breasts, butt, thighs, arms) until the soft body lets
  her go. Characters without the soft body keep its jiggle either way and still touch hers.
- Male characters are not simulated, but they touch and press her.
- Not supported yet: the Default (censored) body, the Outlined Slit bodies and the EV
  bodies.

## Known limitations

- Fast movement between two characters can still clip briefly.
- Nipples sliding directly over each other can still jump slightly.
- Very fast slides over the breast can still make small spots of skin jump.
- Four fingers pressed over the nipple of a small breast can crease the skin.
- Clothes follow the skin only within 3.5 cm of it; gloves and sleeves don't.
- In very fast moves a little of a skirt's lower layer can show, and after a pose switch a skirt can
  need a frame or two to fall into place.
- Butt and thighs: in strong jiggles, skin can show through clothes at a few points.
- Two characters standing inside each other can make the soft body stop updating until they move apart.
- Very hard presses on a tight top or bra can still show small spots of skin.
- A bra can come through a top worn over it.
- Detailed fingers (real finger shapes) is under maintenance and can't be turned on in 0.4.13.
- Gravity (with *Simulate: Always*) makes almost no visible difference.

## License

[MIT](LICENSE). Koikatsu, BepInEx, KKAPI and the uncensor bodies belong to their
respective authors; none of their files are included here. The prepared breast bank
contains numbers derived from the body mesh it was built on.
