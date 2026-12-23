# Studio Soft Body 0.4.13 (prototype test build)

Soft, physically simulated breasts, butt and thighs for **Koikatsu CharaStudio**, and skirts
that hang like cloth. Hands, other characters and Studio items press, squeeze and dent the
skin, and the tissue keeps its volume. Her own clothes move along with it.

This is a **prototype test build**. Please report what looks wrong (see the end of this
file), especially together with other body, shader, overlay and clothing mods.

### New in 0.4.13

- **Soft butt and soft thighs** (new Butt and Thighs tabs, off by default): hands and items
  press into them, and they jiggle when she moves or is slapped. Shorts, stockings and
  other clothes there move with the skin.
- **Skirts lie on her** (Look tab, off by default): skirts and dresses hang like cloth. They
  rest on her hips and thighs, on the ground and on furniture, and hands, arms, bodies and
  items push them. Layered skirts, long skirts and one-piece dresses too.
- **A short tutorial** shows the panel and what is new. It opens by itself the first time Studio
  starts with this version. You can skip it, and see it again with Tools > Show tutorial.
- **Choose what is simulated:** breasts, butt and thighs each have their own switch, at the top
  of their own tab. What is off costs almost nothing.
- **Much less CPU:** in tests the breast physics needs about a third of what 0.4.12 did while
  she moves, and almost nothing in a completely still pose (animation and breathing off).
  Keeping clothes on the skin costs much less too.
- **Fewer freezes:** the plugin leaves much less memory for the game to clean up, which could
  stop Studio for half a second.
- Big rooms and floors that touch her no longer slow the simulation down.
- The soft body now follows poses that other plugins add late in the frame (tested with an
  animation plugin that moves the bones itself).
- Fixed: some clothes never followed the skin because their files name bones the game doesn't
  have (some thigh-highs and parts of sailor tops).
- The **Feel** tab is now called **Breasts**.
- **Detailed fingers** is under maintenance: it is off and can't be turned on in this version. It
  comes back in a later update.

### New in 0.4.12

- **Tops and bras hold the breasts in:** the skin no longer comes out through them, and the
  cloth pulls tighter between fingers. Accessories worn on the chest like clothing follow too.
- **Only tops, bras and chest accessories follow the breasts now.** Gloves, sleeves and other
  clothes don't.
- **Paint** is new: colours on the skin, brushes for Softer, Firmer, Smooth, Erase and Set
  value, mirror, undo, presets and saved maps, and the camera still moves while you paint.
- **Capsules tab:** see and change the shapes a character touches the breasts with. Palms,
  torso and feet are flat boxes now and fit the body better.
- **Dent spread** and **Nipple pull** (Feel tab): how far the skin around a press or around a
  pushed nipple goes in with it.
- **Faster physics,** most of all with Detailed fingers or x4 skin, and soft breasts keep their
  volume better when held.
- Fixed: a short freeze about every ten seconds, gloves stretching into spikes near the
  breasts, double-sided tops flickering, and clothes that stayed behind on outfits with many
  pieces (such as a half-open bra).

Older versions: <https://github.com/yuricorga/StudioSoftBody/releases>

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
- `BepInEx\StudioSoftBody-logs\` (log of the last session)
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
  body and nothing breaks. Other uncensors not in this list work if their breast
  area is the standard one. Body shape sliders, breast size and skin colour don't
  matter. **UncensorSelector** must be installed for any uncensor body. BetterRepack
  already includes it.
- **Windows 64-bit and a reasonable CPU.** The simulation runs on the CPU, on several threads,
  and on more of them with the butt and thighs on. No CUDA is needed.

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
   Studio Soft Body panel. Except for the tutorial, it starts closed every time. Drag its title to
   move it and its edges to resize it; it only takes the mouse while the pointer is over it.
3. Select the character in Studio's workspace, then turn on **Soft body** in the panel.
   Two characters can be on at once.
   - This is always manual, and it is not saved in scenes or cards. After loading a scene,
     turn it on again. The character's own settings are saved in the scene.
4. Touch the breasts with the character's own or another character's hands, another body, a
   penis, or a Studio item. Pose, drag or animate them into contact.
   - For the butt and thighs, first turn on **Soft butt** or **Soft thighs** on their tabs.
   - For skirts, turn on **Skirts lie on her** on the Look tab.
   - If you only want the butt, thighs or skirts, turn off **Soft breasts** on the Breasts tab.
5. Turn **Soft body** off to give back the original mesh. Global → **•••** → **Turn all off**
   does it for everyone.

### Settings per character

- The top of the panel shows **Global** and the characters. What is highlighted is what you
  change. Selecting a character in the workspace switches to it.
- On a character, only the settings you change become its own; the rest follows Global. An own
  setting has a coloured mark, and its arrow puts it back to the global value.
- On Global, the arrow puts a setting back to its default.
- **•••** on a character: use global for all, make these global, or copy from another
  character.

### The panel

- **Breasts:** on or off, only when touched or always, softness, movement and weight.
- **Butt** and **Thighs:** on or off, how firm they are, and how they jiggle.
- **Contact:** what can touch the soft skin and the skirt, hands, items, mouth suction, left and
  right breast; on Global also what counts
  for the whole scene (mouth shapes, characters as simple shapes).
- **Look:** skin detail, smooth dents, clothes, skirts, small breast volume.
- **Paint:** make parts of the breast softer or firmer than the Elasticity slider, for one
  character or (on Global) the map shared by everyone without their own. The breast is coloured:
  blue softer, red firmer. Hold the left button on it to paint with Softer, Firmer, Smooth, Erase
  or Set value; Ctrl + wheel changes the size, Shift + wheel the strength, Alt swaps Softer and
  Firmer, Ctrl+Z / Ctrl+Y undo and redo (all
  these keys can be changed in the mod settings, under Paint keys). Beside the breast, and with the right and middle button,
  the mouse still moves the camera. There are presets, and your own maps can be saved by name
  (`BepInEx/StudioSoftBody-data/paint-maps`). Damping can be painted too while "Simulate only on
  contact" is off.
- **Capsules:** the shapes a character touches the breasts with. Show them, choose one, and
  move, thicken, flatten or switch it off. Changes are kept for that character in every scene;
  sets can be saved by name and loaded on others.
- **Tools:** the tutorial, panel background, inspection, the shared map's file, and status.
  Inspection pauses the soft body or moves it one step at a time, and draws what it works with:
  the simulated parts (cyan: breasts, butt and thighs; blue: skirt), the points that hold them
  (yellow), and what they can touch (pink: hands and bodies, pale while too far away; green: items
  and rooms; red: mouths). On the Global tab it shows every character with the soft body on, on a
  character's tab only that one. The cyan net is the physics, not the skin: under a deep press it
  can lie above the dent.
- **Every number** has a slider and a box to type the exact value: press Enter or click
  elsewhere to apply it, Esc to cancel.
- **Help:** hover a setting, or click **?** at the top to show the help under every setting.

### Main settings

| Setting | Default | Meaning |
|---|---|---|
| Soft breasts | on | The breasts are soft. Off: they keep the shape and movement the game and other plugins give them, and cost almost nothing; butt, thighs and skirts can still be on |
| Simulate | Only when touched | The breasts are simulated only while something touches them, and then they only deform. Always: also weight, sway and bounce (costs more) |
| Nipple hardness | 0.5 | How firm the nipples are under a finger. 0: they flatten to about 60% of their height. 1: they hardly flatten and press into the breast instead |
| Lift as one piece | 0 | How strongly a lifted or pulled breast comes along whole. 0 is the normal lift, 1 is twice as strong. Not for the small breast volume |
| Dent spread | 0.5 | How far the skin around a press is pulled in with it. 0: a sharp mark where the finger touches. Higher: a soft dip around every finger |
| Nipple pull | 0.3 | How much of the skin around a nipple goes in with it when it is pushed. 1 is as before 0.4.12 |
| Soft butt / Soft thighs | off | They dent when touched and jiggle when she moves. They share one simulation beside the breasts, and cost more CPU |
| Firmness, Shape hold (Butt, Thighs) | 4, 2 | How firm the flesh is to the touch, and how strongly it goes back to its shape. Higher also jiggles less |
| Jiggle, Speed, Settling, Ripple | 1 (Jiggle) | How far they swing, how fast, how soon it stops, and how much the motion runs through as a wave. Jiggle 0 turns it off |
| Jiggle reach (Thighs) | 0.6 | How far down the thighs the jiggle goes. It always fades out before the knee |
| Jiggle from touch | 0.6 | How much a press, a slap or a hand letting go sets them swinging |
| Body / Hand / Environment collisions | on | What touches this character's soft skin and skirt: other bodies and her own arms; hands and fingers; Studio items, the ground and scenery |
| Detailed fingers | off | Under maintenance: can't be turned on in this version |
| Clothes follow the skin | on | The top, the bra and accessories worn on the chest move with the skin and stay over it. So do clothes over the butt and thighs while those are soft. Off leaves them native |
| Skirts lie on her | off | Skirts hang like cloth. Off: the game's own skirt. Needs Clothes follow the skin. A skirt posed by hand (FK) is left alone |
| Press against each other | on | Left and right breast meet instead of overlapping. Paused while two characters are on, because it costs performance and can make the breasts shake; the panel lets you use it anyway |
| Item grip | 0.1 | How much firmly pressed skin sticks to an item |
| Hands reach the breasts | on | Removes hand and arm bone-physics colliders (KK_Colliders) from the breast bones while the soft body is on, so hands touch the skin instead of pushing the breast away |
| Own arms touch | on | The character's forearms and upper arms press the breasts like the hands do |
| Mouth suction / strength | on / 0.5 | A mouth on the breast gently draws the skin in front of the lips into it |
| Skin detail | Body mesh | Body mesh uses it as it is. x2 and x4 split each breast triangle in two or four: sharper finger edges, at more cost |
| Smooth dents | on | Rounds the skin around a pressing hand, and keeps pressed or lifted skin from folding into sharp ridges |
| Small breast volume | on | Breasts under about 1.1 litres each use the lighter volume |
| Mouth shapes (Global) | on | Another character's lips and open mouth touch with their real shape (teeth and tongue do not touch); off: the head is one round shape |
| Characters as simple shapes (Global) | on | Cheap, fast collision for other characters |

The global settings are also in F1 → Studio Soft Body. Only there or in the `.cfg` file;
restart Studio after changing them:

| Setting | Default | Meaning |
|---|---|---|
| Substep rate | 480 | Physics steps per second. Higher is stiffer and more precise, and costs more CPU |
| One-sided prop contacts | on | Items push only from outside, never drag the breast from inside |
| Breast contact push speed | 0.25 | How fast two characters' breasts push each other out (0.05 to 0.45). 0.4 already makes them bounce |
| Breast contact release speed | 0.4 | How fast the dent is given back when they move apart (0.05 to 1) |

### Known limitations

- Breasts, butt and thighs only, on the supported bodies (see the hard requirements).
- Clothes follow the skin only within about 3.5 cm of it. Loose cloth further away keeps its
  native shape. Skirts are the exception. Gloves and sleeves don't follow.
- Skirts: in very fast moves a little of the layer below can show for a moment, and after a pose
  switch the skirt can need a frame or two to fall into place. Studio pauses briefly when a
  skirt goes on, up to about 0.4 s for layered ones.
- Butt and thighs: skin can show through at a few points in strong jiggles, and a hand or
  item pushed in very deep leaves steep edges.
- Very hard presses on a tight top or bra can still show small spots of skin.
- A bra can come through a top worn over it.
- Clothes that follow the skin cost some FPS, more with several layers, and so do soft butt and
  thighs.
- Two characters standing inside each other (about 20 cm apart) can make the soft body stop
  updating until they move apart.
- Gravity (with Simulate: Always) makes almost no visible difference.
- Fast movement between two characters can still clip briefly.
- Very fast slides over the breast can still make small spots of skin jump.
- Four fingers pressed over the nipple of a small breast can crease the skin.
- Small wrinkles can show in strong bounces with very soft settings.
- Nipples sliding directly over each other can still jump slightly.
- Male characters use a different body mesh, so they are not simulated. They still
  touch and press her.

---

## Reporting problems

Please include:
- `<game>\BepInEx\LogOutput.log` (from the session with the problem)
- A screenshot, and what was touching her (hand, item, other character)
- Which uncensor or body the character uses, if you know
- Whether she was clothed, and the names of the clothes (for skirts especially)
