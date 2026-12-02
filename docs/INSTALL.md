# Studio Soft Body 0.4.6 (prototype test build)

Soft, physically simulated breasts for **Koikatsu CharaStudio**. Hands, other
characters, Studio items and the other breast press, squeeze and dent the skin, and the
tissue keeps its volume. Her own bra and top dent along with the skin.

This is a **prototype test build**. New in 0.4.6: two soft-body characters press breast to
breast, both sides give and bulge around the contact, and the nipples no longer poke through
each other; another character's lips, open mouth, teeth and tongue touch the breasts with
their exact shape, and a mouth can gently suck the skin in (option); less work per frame
while nothing moves, and male or flat characters no longer cost anything. New in 0.4.5: penis accessories such as the SoS Cock
no longer go flat while the soft body is on, and they press her breasts, also after a
clothes change; loose Studio cocks such as Magic Johnson press her breasts too. New in 0.4.4: a new panel, in the same style as other
Studio plugins, with a slider and a box to type the exact value for every setting, Reset
buttons, help on hover, a see-through option and a button on Studio's left toolbar; her
forearms and upper arms press her breasts like her hands do; a character hidden with
Studio's eye no longer presses; a new Studio item is ready to touch about 2.5 times sooner.
New in 0.4.3: the DLL carries version and product
information, so antivirus scanners are less likely to flag it. New in 0.4.2: her own fingers touch the skin instead
of pushing the breast from about 1 cm away; another character's thumb fits its skin better;
the F9 panel no longer shows over Studio's loading screen. New in 0.4.1: it runs much faster, about 60 FPS at
Breast skin detail 1 where 0.4.0 gave about 40 (the per-vertex work now uses spare CPU
threads). New in 0.4.0: finer breast skin, so fingers leave rounded dents instead of
flat facets. Please report what looks wrong (see the end of this
file), especially together with other body, shader, overlay and clothing mods.

---

## Install

1. **Close CharaStudio.**
2. Unzip the archive into the **game folder**: the folder that contains `CharaStudio.exe`
   and the `BepInEx` folder. Overwrite if asked.
   - Careful with Windows "Extract All": it creates a new folder named after the zip
     by default. Remove that part of the path so `BepInEx` merges with the game's
     `BepInEx` folder.
3. Check: `<game>\BepInEx\plugins\StudioSoftBody\KoikatsuStudioSoftBody.dll` must exist.

That's all. There is nothing to run or configure.

### What the zip contains

| File | What it is |
|---|---|
| `BepInEx\plugins\StudioSoftBody\KoikatsuStudioSoftBody.dll` | The plugin. The prepared breast volume and the tested skin tuning are built into it. |
| `BepInEx\plugins\StudioSoftBody\README.md` | This file |

The plugin is a single DLL. It doesn't start any other program and doesn't need any
other files. Its settings are created with the tested values the first time Studio
starts.

### Updating from 0.3.7 or older

Unzip over the old version. You can then delete the folder
`BepInEx\plugins\StudioSoftBody\native-soft\`: its file is now inside the DLL. Your
settings and your saved skin tuning are kept.

### Uninstall

Delete:
- `BepInEx\plugins\StudioSoftBody\`
- `BepInEx\StudioSoftBody-data\` (created when the skin tuning is saved)
- `BepInEx\config\org.codex.koikatsu.studiosoftbody.cfg`

---

## Requirements

### Hard requirements (it will not work without these)

- **Koikatsu (KK) with CharaStudio.** It runs in Studio only, not in the main game or
  in Maker. It is built for Koikatsu, **not** Koikatsu Sunshine (KKS).
- **BepInEx 5.** Tested on 5.4.23.
- **KKAPI (ModdingAPI).** Tested on 1.46.1. Use that version or a newer one. If KKAPI is
  missing, BepInEx won't load the plugin and its log says a dependency is missing.
- **A female character with a supported uncensor body.** The breast volume was made on
  the BP Innie body. It also works on every body that has the same breast vertices,
  even when their numbering differs, which covers most uncensors:

  | Works | Bodies |
  |---|---|
  | ✅ Yes | All **BetterPenetration** female bodies: BP Innie, BP Roastie, BP Clit 2 and BP Profundis, in Game and Studio versions |
  | ✅ Yes | All **SAC** bodies: Innie, Innie2, Clit, Clit2, Puffy, Meaty, Meaty 2, Roastie 1–3, Gash, Gash 2, Slit, Kupaa |
  | ✅ Yes | Profundis, KK LO Pussy, Moderchan, Amputee |
  | ❌ No | The game's Default (censored) body, the Outlined Slit bodies, and the EV bodies (Gardevoir, Muscle) |

  For a body that isn't supported, the soft body doesn't start. She keeps her normal
  breasts and nothing breaks. Other uncensors not in this list work if their breast
  area is the standard one. Body shape sliders, breast size and skin colour don't
  matter. **UncensorSelector** must be installed for any uncensor body. BetterRepack
  already includes it.
- **Windows 64-bit and a reasonable CPU.** The simulation runs on the CPU (480
  substeps per second, two threads, one per breast). No GPU or CUDA is needed.

### Soft requirements (help, but not needed)

- **ConfigurationManager** (press F1 in game). Lets you change every setting live
  under "Studio Soft Body". Without it, edit the `.cfg` file with Studio closed.
- **A modpack such as BetterRepack.** It was developed and tested on Koikatsu
  BetterRepack RX22, which already includes BepInEx, KKAPI and ConfigurationManager.
- **Bone physics plugins** (for example BreastPhysicsController) can stay installed.
  In rest mode, when nothing touches the breasts, the soft body sleeps and the game's
  own breast physics, or your plugin's, are shown unchanged.

Not needed: Python, CUDA, Blender, VNGE.

---

## How to use

1. Open CharaStudio and load or create a scene with a female character.
2. Press **F9**, or click the soft-ball button on Studio's left toolbar, to show the
   Studio Soft Body panel. It starts closed every time Studio starts. Drag its title to
   move it and its edges to resize it; it only takes the mouse while the pointer is over it.
3. Select the character in Studio's workspace, then click **Enable selected**.
   - Enabling is always manual, and it is not saved in scenes or cards. After loading a
     scene, enable her again.
4. Touch her breasts with her own or another character's hands, another body, a penis,
   or a Studio item. Pose, drag or animate them into contact.
5. **Disable focused** or **Disable all** gives back the original meshes.

### The panel

- **Tabs:** Contact (what touches the breasts), Response, Weight, Bounce, Separation,
  Paint and Inspect.
- **Every number** has a slider and a box to type the exact value: press Enter or click
  elsewhere to apply it (it is kept inside the allowed range), Esc to cancel. **Reset**
  puts back the default.
- **Help:** hover a setting's name. **Show descriptions** (bottom, off by default) prints
  the help under every setting.
- **See-through** (bottom, 20 to 100%) lets the scene show through the panel.
- Settings apply at once and are kept. **Save to bank file** also writes the skin
  settings and painted map into the shared bank.

### Main settings (panel Contact tab, or F1 → Studio Soft Body → Solver)

| Setting | Default | Meaning |
|---|---|---|
| Simulate only on contact | on | Rest mode: it simulates only while something touches the breasts |
| Clothes follow the skin | on | Bra and top dent with the skin; off leaves clothes native |
| Breasts collide with each other | on | Left and right meet when pressed together |
| One-sided prop contacts | on | Items push only from outside, never drag the breast from inside |
| Characters as simple capsules | on | Cheap, fast collision for other characters |
| Prop grip under pressure | 0.1 | How much firmly pressed skin sticks to an item |
| Hands reach the breasts | on | Removes hand and arm bone-physics colliders (KK_Colliders) from her breast bones while she is enabled, so hands touch the skin instead of pushing the breast away |
| Substep rate | 480 | Higher is stiffer and more precise, and costs more CPU |
| Breast skin detail | 1 | 0 uses the body mesh as it is. 1 splits each breast triangle in four (about 4,750 more vertices). 2 splits it in sixteen: sharpest, but costs about 15 ms more per frame. Applies to characters enabled after the change |
| Her own arms touch her breasts | on | Her forearms and upper arms press her breasts like her hands do (arms squeezing them together, a forearm across or under them). Applies immediately |
| Smooth dents | on | Rounds the skin around a pressing hand instead of sharp facets. Applies immediately |
| Mouths | on | Another character's lips, open mouth, teeth and tongue touch the breasts with their exact shape; off: the head is one round shape. Applies immediately |
| Mouth suction on / strength | on / 0.5 | A mouth on the breast gently draws the skin in front of the lips into it. Applies immediately |

### Known limitations

- Breasts only, on the supported bodies (see the hard requirements).
- Clothes over the breasts follow the skin only within about 3.5 cm of it. Loose
  cloth further away keeps its native shape.
- Very hard presses on a tight bra can still show small specks of skin between cloth
  vertices.
- Male characters use a different body mesh, so they are not simulated. They still
  touch and press her.

---

## Reporting problems

Please include:
- `<game>\BepInEx\LogOutput.log` (from the session with the problem)
- A screenshot, and what was touching the breasts (hand, item, other character)
- Which uncensor or body the character uses, if you know
- Whether she was clothed, and which clothes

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
- Mouths: lips, teeth, tongue and the open mouth are captured as exact face triangles
  (`MouthPart`), skin behind the face plane is not pushed out of the mouth, and optional
  suction draws skin in front of the lips toward the cavity (pass 3b).
- Performance: sparse normals and publication (`C2SoftMeshSparse`), a settle skip once
  the tissue is back on its animated shape, and characters without breasts (male or flat)
  leave the global frame.