---
name: panel-from-photo
description: Turn a picture of a cab panel into a 3D panel with working, clickable buttons, lamps and a keyhole for OpenBVE VR (the openbve-vr project). Use when the user gives a photo of a panel to build, asks for a panel or its buttons to be made 3D or clickable, wants a door panel on the other side of a cab, or a train's cab has a panel only painted flat (a texture on a wall or box) that should work in VR.
---

# Panel from a photo (OpenBVE VR)

Builds, from one picture of a panel, a CSV model (the photo on a plate, chrome bezels with caps textured from the
photo, lamp lenses, screw heads; the game models the key switch itself) and the vr.xml lines that make each item work in the headset. The
game lifts each cap and lens out of the model at load, so they move, click, light and need the door key exactly like
the train's own modelled panels. docs/DESIGN-LOG.md §17.19 has the background.

Project: this repository's root (below: `REPO`).
Tools: `REPO\vr-dev\tools\panel_from_photo\` (grid.py, build.py, find_texture.py, b3dmesh.py); specs in its `specs\`.
Worked example: `specs\R142-left-door-panel.json` (the R142's left-wall door panel, from the cab's `MDC.png`).

## Rules

- Never edit anything in a train's folder. Everything new goes in the kit: `REPO\assets\VrKit\<train folder name>\`
  (the build copies `assets` to `bin_release\Data`). build.py copies the photo there itself.
- Never run a train's EXEs or DLLs outside the game.
- Don't commit unless the user asks.

## 1. Find the photo and where it goes

- **A panel the cab already shows flat**: find the texture (look through the cab's folder; open likely PNGs), then
  ```
  python find_texture.py "<train>\<cab part>.b3d" <texture.png> <W> <H>
  ```
  For each face that shows it, this prints the photo's top-left corner in the model, its right and down directions,
  its size, which way it faces (up x right: towards the cab), and mm per pixel across and down. Different numbers
  across and down mean the model stretches the photo. Build with one scale (keep buttons round): take the across one,
  and let the plate fill the rest with `fill` (below).
- **A photo the user supplies**: ask, or decide with them, where it goes: which wall, how high (door panels' keyholes
  are about 1.5 m above the cab floor), and its real size. Get the scale from something of known size: NYCT
  pushbutton caps are about 22-25 mm across, and the R142 door panel is 0.211 m wide. Put it in front of an empty,
  flat part of the wall; use find_texture.py or b3dmesh.py on the cab part to find the wall's plane (x for a side wall).
- Note the cab part's file (the `from=` of the train's other buttons, e.g. `3D  cab/CabMain.b3d`) and the coordinates
  of a matching panel if there is one (its `<Button at=...>` lines in the kit's vr.xml). A second panel should line
  up with the first: same heights, same layout.

## 2. Read the items off the photo

```
python grid.py <photo> <out.png> --crop x0,y0,x1,y1 --step 20 --scale 1.6
```
draws a labelled pixel grid over (part of) the photo. Look at the pictures and read each item's centre and radius in
photo pixels (x right, y down from the top-left). Work in crops of 2-3 rows at a time at scale 1.5-2: centre
accuracy of 2-3 px is plenty. Per item:
- **button**: the cap's centre and radius (`r_px`: the cap itself, inside the chrome), the bezel's outer radius
  (`bezel_px`).
- **lamp**: centre and radius of the lens.
- **keyhole**: the slot's centre (`px`, where the key goes in). The game puts its modelled key switch there
  (VrKeySwitch, DESIGN §17.26); give the vr.xml line `lockplate=` (the painted plate's side in metres) if the painted
  switch is bigger than 55 mm. `plate_px`/`disc_px`/`disc_r_px` are only used with `"model": true` (the old flat disc).
- **screw**: centre and radius (optional; it adds a lot of the look).
Read the labels too: they name the items (`name`) and say what each does (`action`).

## 3. Write the spec

Copy `specs\R142-left-door-panel.json` and change it. The full format is the docstring at the top of build.py.
- `frame`: `anchor_px` (a photo pixel, e.g. the keyhole) lands at `anchor` (model coordinates, the plate's front
  face); `right` is the photo's +x in the model, `up` its up. Facing is up x right (or give `normal`).
  `mm_per_px` is one scale for both directions.
- `plate`: the box's front face in metres from the anchor (`left`, `right`, `bottom`, `top`, as you look at it) and
  `depth` back to the wall. Cover whatever painted panel is already there, so it doesn't show round the edges. Set
  `crop_px` to the part of the photo that is panel (leave out the photo's own edges and background) and
  `fill: "auto"` to paint the rest of the plate the panel's colour. Sit the plate 2-4 mm in front of the old surface
  (no flicker), never in the same plane.
- `items`: in the order the game should test them. Each `OPEN` is followed by its own side's `CLOSE` (the self-test
  expects the doors shut again before the next OPEN); lamps first, the keyhole before its buttons.
- `control` numbers must not clash with the kit's others (read its vr.xml): the R142 uses 0-2, 10-22, 30, 50-62,
  conductor 100+. Buttons and lamps take separate ranges.
- Actions: `Door:OpenLeft`, `Door:CloseLeft`, `Door:OpenRight`, `Door:CloseRight`, `Command:<OpenBVE command>`
  (e.g. `Command:HornSecondary` with `"mode": "hold"` for a buzzer), `Security:<plugin key>`, or `None` (it moves and
  clicks but does nothing).
- Lamps: `light` = `doorsleft`, `doorsright`, `doorenable`, `headlights` (see VrCabButtons.LampValue for the rest),
  `color` = its lit colour.
- Layout of a door panel, as the kit's comments say: looking at it, the left column works the left-side doors.

Check the picks before building:
```
python build.py specs\<name>.json --overlay <out.png> --overlay-only
```
and look at the picture: every circle on its item, the keyhole's cross on the slot.

## 4. Build it and put it in the kit

```
python build.py specs\<name>.json
```
writes `<out>.csv`, copies the photo next to it, and writes `<out>.csv.vr.xml`: an `<Attach>`, a `<Lamp>` or
`<Button>` per item, and a `<DoorPanel>` for a keyhole. Paste those lines into the kit's vr.xml, after the train's
own panel lines and before `<Conductor>`, with a comment saying what it is and how it was made. The `<Attach>` must
come before the buttons that are lifted from it. `<DoorPanel>` gives the cab another keyhole: buttons within its
`keyreach` (0.2 m) need the door key turned in that keyhole. The key works in whichever panel it's in, and only that one.

## 5. Check it in the game

Build (from REPO):
```
"/c/Program Files (x86)/Microsoft Visual Studio/2022/BuildTools/MSBuild/Current/Bin/MSBuild.exe" OpenBVE.sln -p:Configuration=Release "-p:Platform=Any CPU" -m -v:minimal -nologo
```
then run the self-test from `REPO\bin_release` (Git Bash):
```
MSYS_NO_PATHCONV=1 timeout 600 ./OpenBve.exe /vrselftest=1 "/route=<route.csv>" "/train=<train folder>"
```
In `UserData\Settings\log.txt`, look for:
- `lifted <name> out of <out>.csv: 32 triangle(s)` for each button and `(a lamp)` for each lamp; `0 triangle(s) + a
  sleeve` means the cap wasn't found as the deepest thing inside its radius (see below);
- `another door panel with a keyhole`, and the self-test's "second door panel" checks;
- `finished: all passed`.
Look at the pictures in `UserData\Settings\VrSelfTest\` (`doorpanel2-close.png`, `doorpanel2-wide.png` for a second
door panel; `panel.png`, `doorpanel.png`): **the photo's writing must read the right way round** and the panel must
sit flush on the wall, at the height of its twin. Text backwards means `right` is the wrong way: negate it (and swap
`left`/`right` of the plate).

## Pitfalls (met building the R142's left panel)

- **Mirrored text**: in the cab models the side a photo reads correctly from is up x right. On the R142's left wall
  that makes the photo's right +z; on the right wall, -z.
- **Caps not lifting**: the game's lifter takes as the cap the triangles at the bottom of the cut (deepest along the
  push direction within `radius`). So a cap must not have its own wall inside that radius. build.py makes a bezel
  tube (`r_px * 1.07` and out) with a flat cap sunk inside it. Keep `radius` (r * 1.03) under the tube's inner
  radius.
- **Stretched photos**: models often stretch the photo; find_texture.py's two mm/px numbers show it. Build with one
  scale and fill the plate.
- **Textures wrap**: models often map v from -1 to 0. find_texture.py allows for it (v 0 is the photo's top).
- **One wall, two panels**: a test picture whose camera is placed from the average of all panels' buttons lands
  behind a wall. PanelPicture takes a keyhole number for that.
