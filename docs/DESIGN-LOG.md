> **This is the full working log**, written step by step while OpenBVE VR was built (2026-12-13 to 12-15), by the
> project owner and their coding agent. "You" is the project owner; "I" is the agent. Section numbers (§) are referred
> to from the code and from [DESIGN.md](../DESIGN.md), which is the short version to start from. Newest work is at the
> end of §17 (17.19 onward).

# OpenBVE VR — Design (v2)

Status: brainstorming, 2026-12-13. Nothing is built yet. Section 3 is what I found by reading the real
OpenBVE source and your R142; the rest is design built on it. **[verify]** = believed, not confirmed.
**[Q]** = needs your answer (all collected in §21).

## 0. Decisions so far

| # | Decision | Date |
|---|---|---|
| D1 | **PC-VR first** (Quest 2 as the headset over Link / Air Link / Virtual Desktop, via OpenXR). Standalone Quest port comes later, once everything works in game. | 12-13 |
| D2 | **Build on the latest upstream OpenBVE source** (`leezer3/OpenBVE`, cloned at commit `5de4eb4`, 2026-12-10, into `ref/openbve-src`). OBND merge comes after. | 12-13 |
| D3 | **TOD = Train Operator Display.** NTT = NYC cars after the R110A/B (all have a TOD). | 12-13 |
| D4 | **Hands, grabbing handles, pushable animated buttons, a door panel, working TODs.** We create the 3D objects and put them on 3D trains. | 12-13 |
| D5 | **Walk around the train. Hold a button to sit down** (at the driver's seat). | 12-13 |
| D6 | **Two kinds of cab: NTT (one combined handle) and SMEE (one or two handles; two-handed driving).** | 12-13 |
| D7 | **The R142's TOD is the basis for every TOD.** | 12-13 |
| D8 | **TOD programs are split by division: A Division (numbered lines) and B Division (lettered lines).** | 12-13 |
| D12 | **Permission granted** to reuse the R142's TOD parts, plugins and program tool. | 12-13 |
| D13 | **Sitting: hold the button once to sit, hold once again to stand** (toggle on a hold). | 12-13 |
| D15 | **On SMEE cabs the master controller (MC) is the power controller and the brake controller (BC) is the brake handle.** Cab labels read "MC" and "BC". **R32: MC on the left, BC on the right.** The handle scanner (§9) and `vr.xml` use these names. | 12-13 |
| D16 | **Hands are physical 3D hands that grip the handles** (fingers wrap around each handle's grip pose), not controllers or pointers (§8.0). | 12-13 |
| D17 | **The cab and the train are one walkable space**: you get up from the seat and walk back through the cars. The cab is no longer a separate overlay drawn on top (§10.1). | 12-13 |
| D18 | **NTT combined handle: forward = power, back = brake**, on every NTT train. The handle scanner (§9) maps it this way, whatever the cab model's animation suggests. | 12-14 |
| D19 | **The deadman is a floor pedal, not the handle.** Letting go of a one-handle cab's handle in power puts it back to neutral (coast); letting go in a brake notch or emergency leaves it there. The pedal needs its own VR input (later step). | 12-14 |
| D20 | **SMEE master controller: the deadman is built into it.** Letting go from P1, P2 or P3 springs it back to off (neutral). The brake handle and reverser stay where they are let go. | 12-14 |
| D21 | **Sit/stand button: hold the left thumbstick click (0.6 s).** A tap does nothing. Standing, the left stick walks the train (with walls); seated, it only nudges the seat position, as before. Chosen for now (Q4); easy to change. | 12-14 |
| D22 | **A train's vr.xml is looked for in its own folder first, then in our kit `Data\VrKit\<train folder>\`.** Our kits never put files in a train's folder. | 12-14 |
| D14 | **SMEE = Straight-air Motor Car Electro-pneumatic Emergency**: a braking-system type used across decades of NYC cars (the "not NTT" cars, e.g. R32/R42/R62A/R68). | 12-13 |
| D9 | Target a **locked 72 fps** in the headset (§4). | proposed |
| D10 | VR code is **one separate module** (`OpenBve.Vr`) so OBND can take it whole. | proposed |
| D11 | **Controllers first**, hand tracking later. | proposed |

## 1. Goal

Be a motorman in an NYC Subway cab, in VR:

- **Walk** through the train, **hold a button to sit** in the driver's seat.
- See and use your **hands**. **Grab** the handle(s) and move the train while gripping them: one hand on an NTT
  combined handle, or **both hands** on an SMEE cab's separate power and brake handles.
- **Push buttons** that visibly press in, including a **door panel**.
- **Touch the TOD**, which does real things (route, destination, announcements, door status, settings).
- Later: **OPTO** and more cab systems. Always smooth. Eventually part of OBND.

Only trains with a **3D cab**; a flat 2D panel has nothing to reach out and touch.

## 2. Words

- **NTT** = New Technology Train: R110A/B and later, with a TOD. The folder has an R142, R142A, R160B, R211A.
- **SMEE** = *Straight-air Motor Car Electro-pneumatic Emergency*, a braking-system type used across decades of
  NYC subway cars (your R32, R42, R46, R62A, R68 folders). The brake handle works the **straight-air** brake with an
  **electro-pneumatic emergency** feature, so it behaves differently from an NTT's electronic combined handle
  (notches, release, emergency position, no automatic brake-by-computer). **[Q1: how many brake positions and what
  does each do? I'd build it from the real handle: Release, Service range, Emergency.]**
- **A Division** = numbered lines (1–7 and the 42 St Shuttle). **B Division** = lettered lines (A–Z).
  A cars are narrower and shorter; B cars are wider and longer (affects walking space, §10).
- **TOD** = the cab screen. **OPTO** = one-person train operation.

## 3. What I found

### 3.1 In OpenBVE's source (latest, `ref/openbve-src`)

- **Licence:** new code is BSD-2 (permissive), older code was public domain. Modifying and sharing is fine.
  **OBND's own terms still need checking.**
- **Built with:** .NET Framework 4.8, **OpenTK 3.3.3**, OpenGL 3.3 core. **Visual Studio 2022 and the .NET
  Framework 4.8 targeting pack are already installed here**, so it should build on your machine **[verify]**.
- **Renderer** (`OpenBVE/Graphics/NewRenderer.cs`): one `RenderScene()` that draws
  1. the shadow pass (once),
  2. the **scenery** pass: background, then opaque faces, then alpha faces, near/far from the route,
  3. the **cab** pass: depth cleared, its own projection (far plane 50 m).
  It already counts `OpaqueDrawCalls` and `AlphaDrawCalls`, so we get draw-call numbers for free.
- **Projection is symmetric only** (`CreatePerspectiveFieldOfView`). VR eyes need asymmetric frustums from
  OpenXR, so we add an off-centre projection. Small and isolated.
- **Camera is position-relative**: setting `Camera.AbsolutePosition` re-runs object visibility
  (`UpdateVisibility`), which is expensive. Plan: set it **once per frame at the head centre**, and give each
  eye only a small view-matrix offset.
- **Interior camera is already free-moving** (`InteriorTopSpeed`) and can switch cars
  (`TargetCameraCar`, `CameraCarTransitionDuration`), so walking has a foundation.
- **Touch zones work like this** (`LibRender2/Trains/Panel/TouchElement.cs`, `OpenBVE/Graphics/Renderers/Touch.cs`):
  - A touch element is a small invisible 3D object with a **screen to jump to**, **sounds** and **control
    indices** (the key or command it triggers).
  - The mouse uses a GPU picking pass. Press = `TouchCheck`: it sets the control "pressed" and calls
    `Plugin.TouchEvent(group, command)`. Release / leave = `LeaveCheck`: it jumps screen and releases the control.
  - For VR we don't need the GPU pass: a **fingertip sphere vs the element's box** does the same job on the CPU,
    calling the same `TouchCheck` / `LeaveCheck` logic. **Zero change to how trains define touch zones.**
- **Function scripts** (`OpenBveApi/FunctionScripts/FunctionScript.cs`): a big switch of variable names
  (`doors`, `leftdoorstarget`, `brakenotch`, `reversernotch`, `pluginstate`, …). Adding `vrcontrol[n]` is a
  small, isolated addition (plus `FunctionScript.Notation.cs`).
- **Existing mouse touch can't drag a handle**: clicks nudge power/brake up or down one notch (cursor shows
  +/−). Grabbing and dragging is new work.
- **Handle type is in `train.dat`.** In your folder: R32 Phase I, R42, R62A, R68 use `Handle 0` = separate
  power and brake handles (SMEE-style). R46, R142A, R160B and R211A use `Handle 1` = one combined handle.

### 3.2 In your R142 (Route System Update v1.0.1, by Apex; TOD system by NYCT_Railer / eman)

- The TOD is **built on OpenBVE's own touch system**:
  - `Panel.animated.xml` has **7 screens** (groups) and **48 touch zones**, each defined as a 3D box
    (`Position`, `Size`), with `JumpScreen` (which page next) and `Command` / `CommandEntries`.
  - The commands are the **plugin keys `SECURITY_A1` … `SECURITY_P`** (A1, A2, B1, B2, C1, C2, D, E … P).
  - The pages are **texture atlases** (`TextureShiftX/Y`) picked by `pluginstate[10]`, `pluginstate[1]`,
    `pluginstate[21]` and so on, written by the plugin.
- The logic is in **managed (.NET Framework) plugins**: `RouteSystemManager.dll`, `ConsistSystemManager.dll`,
  `NYCTSDB.dll`, `BVEC_ATS.dll` (plus NAudio for announcements). **They use WinForms, NAudio and OpenTK**, so
  they will **not** run on the headset as they are; the standalone port would have to rewrite them (see §3.3).
- The **route programs are `.pdat` files** (encrypted XML, decoded in §3.3) with matching generated `.animated`
  files, in folders named per route (`Programs/239 St`, `Programs/Jerome`). The author states that modifying
  the program `.animated` files or `assembly.animated` is no longer supported.
- Features (from `train.txt`): **automated announcements** (stop tracking, transfers by time of day, route
  changes, manual PA with Right Ctrl, "Stand clear…" on Right Alt), **time-of-day-specific programs**,
  **route selection with a loading screen (30 s)**, **route preview on the interior signage**, simulated
  touch latency.
- **Only the R142 uses touch elements.** The R142A, R160B, R211A and the older trains have none. So every other
  TOD is work we do. You have the authors' permission to reuse the R142 TOD parts, plugins and tool (D12).

**What this means for the plan:** don't rebuild the TOD yet. First **make the R142's own TOD work in VR as it is**
(fingertip on a touch box = the same event the mouse produces). Then spread it to other trains (§12).

### 3.3 The R142 route system, decoded

Found by reading the .NET metadata and IL of `TrainManager.exe`, `RouteSystemManager.dll`,
`ConsistSystemManager.dll`, `NYCTSDB.dll` and `BVEC_ATS.dll` (copies in the scratch folder; **nothing was run**),
and by decrypting your own `.pdat` and `.tset` files, then decompiling them to C# with `ilspycmd` (installed
with your approval; output is in the scratchpad `decomp\` folder, not in the project). Where something is
marked **[verify]** it still needs a test.

**The tool is `TrainManager.exe`** (v0.3.1, WinForms), "NYCT Train Manager". Its main menu has *Route system*
and *Consist management* working; *Maintenance, Global localization, Operators, Performance monitoring and
Schedule* buttons exist but are not built. It is the program builder you meant.

**Three layers:**

| Layer | What it is |
|---|---|
| **Database** (`NYCTSDB.dll`) | Enums and data: `DivisionType {A, B}`, `TrainType {R110A…R211}`, `LineType` (1–7, A–Z), `BranchType`, `TerminalType`, `CyclesType`, `DayType`, `DirectionType`, and the A Division branch/station graph (`ADivision.Branches` with neighbour distances) |
| **Editors** (`RouteSystemManager.dll`, `ConsistSystemManager.dll`) | Program editor, station editor, program manager (add, edit, duplicate, **duplicate-and-invert**, remove, **export assets**), consist/car editor (wraps, ads, lighting, doors, trucks, stripmaps, cab), file watcher, migrator. Each train class has its own `RouteSystem`/`ConsistSystem` subclass (R110A…R211) |
| **Runtime** (`BVEC_ATS.dll`, an OpenBVE plugin) | A big BVEC-style ATS plugin with the route system built in: `ProgramFunctions` (load programs, **map stations, fuzzy-match station names** for stop tracking, route changes), `ScreenFunctions` (time/line/date), `SignageFunctions` (destination cycles), `SoundFunctions` + `AudioManager` (build **departure / arrival / transfer / service-bound** announcements, PA effect, manual override, microphone recorder), `SyncingFunctions`, doors with **power lock / brake-on-open interlocks** (`ats.cfg`: `doorpowerlock=1`, `doorapplybrake=1`) |

**How a program works:**
1. A **`.pdat` file** is AES-encrypted XML (`XmlSerializer` of `ProgramData`). **Key and IV are hard-coded in the
   assembly** (`Aes`, key = 32 ASCII bytes, IV = 16 ASCII bytes, CBC/PKCS7 confirmed by decrypting). So the
   format is readable and writable by us. **Consist files (`.tset`) use the same key.**
2. `ProgramData` fields: `Class` (R142…), `Consist` (239 St, Jerome, Westchester, Corona, Lenox, 207 St…),
   `ProgramCode`, `Line`, `Direction` (NB/SB), `Day` (AllTimes, Weekday, Midday, Evening, RushHour, LateNight,
   Weekend, AM, PM), `Terminal`, `PrimaryBranchInterval` and `SecondaryBranchInterval` (e.g. 7 Av Local,
   Broadway Local), `FirstCycleInterval` and `SecondCycleInterval` (destination sign cycles), `Designation`
   (Circle or Diamond bullet), `Comments`, `Path`, and a **`Stations` list**: per station, the branch and
   station (name, terminal type, service type Local/Express, **Location in metres along the branch**) plus
   `AnnouncementData` (`ServiceBounds`, `Announcer`, `TransferOption`).
3. **Program code**: line × 1000 + 2 × serial, and one number lower for southbound
   (`1N001` = 1002, `1S001` = 1001). `ProgramMetadataService` converts between display codes and numbers.
4. On save/export, **`TemplateRenderer` generates the `.animated` file** for the program from templates
   (placeholders `{Consist Name}`, `{Route Code}`, `{Index of Terminal}`, `{Primary Branch Interval}` etc.) that
   lay out the interior strip map, station signs, destination signs (side and front) and **LED displays**,
   and reads **`pluginstate[n]`** values for the live parts.
5. **At run time**, the plugin loads the `.pdat`s in the active consist's folder, the TOD's route-selection pages
   pick one (touch → `SECURITY_*` keys → plugin), the plugin writes `pluginstate`, and the generated
   `.animated` + `Panel.animated` pages react.

**The TOD, from the plugin's own code (`RouteSystem.cs`, decompiled with ilspycmd after you approved the install).**
The TOD is a small **state machine** in the plugin. Each on-screen control is a "custom indicator" with a panel
index. The plugin writes its value into `pluginstate[n]` (and a "pressed" flag into a second index), and the
touch zones send commands the plugin turns into actions.

| `pluginstate[n]` | Role |
|---|---|
| `1` | **Main selector**: the scrolling list (press flag `40`); up/down buttons |
| `2`–`7` | Six **alternate selectors** (press flags `41`–`46`), each with its own up/down |
| `10` | **Main screen** (which page; press flag `47`; up/down moves between pages) |
| `19` | Program designation (Circle/Diamond) |
| `20` / `22` / `23` | Selected **program** / selected **line** / **stop-state** indicator |
| `21` | System status |
| `24` / `25` | Next-stop distance / current-station stop indicator |
| `26` / `27` / `28` | Electronic displays / **automatic messages** / **route change** |
| `29` | **Time of day** (seconds) |
| `30`–`39` | **Syncer / "Enter"-style buttons** (press flags `48`–`57`): `30` main confirm, `31`/`32` station-sync alt, `33`–`39` shared |
| `60`/`61`/`62` | Day / month / year |
| `63` / `64` | Interior / exterior LED state |
| `65`–`67` | Pending / previous / last station indicators |
| `68` | Selected interval |
| `100 + k` | **Per-station active flag** for station *k* (strip-map lights) |

**TOD pages** (main screen state): `0` home / running, `1` **select line**, `2` **select program** (confirming
loads it and starts the 30 s loading cycle with a preview), `-1` **station sync / stop tracking** (pick the
station you are at; sync, status; toggle automatic messages), `-2` **set time and date**, `-3` **automatic
messages**. Up/down buttons move between pages (cycling modulo 4 on the positive side; the negative pages are
reached by stepping down) **[verify the exact order in the headset-free test]**.

**Touch latency is built into the plugin**: screen up/down presses take **3.0 s** to apply, the sync/confirm button
**1.0 s**, everything else is immediate. That is how the v1.0.1 "simulates real TOD latency" works. VR doesn't need
to add anything: it just sends the press.

**Touch is the same "press, then release" as the mouse**: a press sets the control down and calls
`Plugin.TouchEvent`; the plugin queues it with its delay.

**Survey of your 75 programs**: all R142; lines 1, 2, 3, 4, 5, 6; 239 St (46) and Jerome (29) consists; day
types AllTimes 52, RushHour 16, Weekend 4, LateNight 3; 71 Circle, 4 Diamond bullets; 23–38 stations each.

**What this means:**
- **A Division is built; B Division is not.** The tool's B Division model (`PropertiesBank.BDivision`) has a terminal
  list and line list but an **empty branch list**, and `NYCTSDB` has only `ADivision.Branches`. There are
  `…B` templates (`GetB3DTemplatesB`, `DestinationsB`, `LinesB`, `CyclesB`) but no B station graph. **To make B
  Division programs we first have to write the B Division branch/station database** (lettered lines, with
  their branches and station distances). That is a real data job.
- **Division is already a first-class concept** (`DivisionType`, `TrainType`), so D8 (programs by division) fits the
  existing design.
- **Our own tools can create and edit programs** with the known key: no dependence on the author's UI.
- **The plugin is not portable** (WinForms, NAudio, OpenTK). For the later standalone port we'd re-implement
  the runtime on top of the same `.pdat` data.

## 4. Frame rate

Quest 2 modes: 72, 90, 120 Hz **[verify: 60 Hz in some modes]**. Missing the display rate makes the runtime
repeat or reproject frames, which is what causes sickness. So the target is a **locked 72 fps (13.9 ms for both
eyes)**, 90 if cheap. That meets your 60 fps minimum. Fallback: Application SpaceWarp (36 fps + synthesized
frames), as a safety net.

## 5. Why PC first (D1) and keeping the port possible

| | PC-VR (now) | Standalone (later) |
|---|---|---|
| Hardware | RTX 3060 Ti, plenty | phone-class GPU, 6 GB shared |
| Plugins | Run | **Don't run** (R142's use WinForms/NAudio, so they'd be re-implemented on the same `.pdat` data, §3.3) |
| Routes | Whatever OpenBVE loads | Need heavy optimization |

Choices that keep the port open: `OpenBve.Vr` never calls OpenGL/OpenXR directly (§6); all interaction logic is
separate from the renderer; and we prefer **managed code** for any new train logic.

## 6. Architecture

```
 OpenBVE source (upstream, .NET 4.8, OpenTK 3.3.3)
   sim: TrainManager, RouteManager2, plugins        render: LibRender2, NewRenderer
        │ train state, commands                             ▲ per-eye view/projection, hands, UI
        ▼                                                   │
 ┌────────────────────────────── OpenBve.Vr  (new project) ──────────────────────────────┐
 │  Cab       finds handles & buttons in the loaded cab (§9); reads vr.xml (§11)           │
 │  Hands     poses → grab / poke / push; hand locks on handles; haptic requests (§8)      │
 │  Walk      body, floor, walls, car-to-car, sit/stand (§10)                              │
 │  Tod       touch-box fingertip tests, same TouchCheck/LeaveCheck as the mouse (§12)     │
 │  Systems   DoorPanel (§13), later Opto (§16)                                            │
 │  Commands  the ONLY writer to train/camera state                                        │
 └──────────▲───────────────────────────────────────────────────────────────▲──────────────┘
            │ poses, buttons                                                │
     OpenXR input (Silk.NET.OpenXR, net48-compatible [verify])      VR host (stereo swapchains)
```

- **Small footprint in OpenBVE**: a `VrHost` hook in the frame loop, off-centre projection, the `vrcontrol`
  variable, camera-parent overrides. Everything else lives in `OpenBve.Vr`.
- **One writer** (`Commands`) for train and camera state.
- **Works with a mouse too**: fake hands on the desktop for testing without the headset.

## 7. Rendering for VR

Per frame:
1. Take the head pose from OpenXR; compose it with the car's orientation to get the camera position/direction.
   Update `Camera.AbsolutePosition` **once** (visibility is computed once).
2. Shadow pass **once**.
3. For **each eye**: bind that eye's swapchain image, set that eye's view offset and **asymmetric** projection,
   run scenery pass then cab pass (the existing code, parameterized).
4. Draw hands and any UI on top; submit.

Must be **off in VR**: camera shake/sway/bob, motion blur, anything that moves the view independent of the head.
Frame-time overlay (CPU/GPU ms, `OpaqueDrawCalls` + `AlphaDrawCalls`, dropped frames) from the first spike.
Levers if needed: shorter draw distance, render scale, lower shadow cost, and (if the runtime offers it)
foveated rendering **[verify]**.

## 8. Hands and grabbing

**Quest 2 Touch controllers.** Grip = grab, index finger off the trigger = **pointing finger**.

| Control | How it works |
|---|---|
| **Handle** | Hold grip near it: hand locks to the handle; moving the hand moves the handle along its path; **tick at every notch**, firmer at the end stops and at emergency |
| **Button** | Pointing fingertip pushes it in (§11b); fires at the actuation point |
| **Switch / key / knob** | Grip then flip or turn; positions click |
| **Touch zone (TOD)** | Fingertip enters the box = press, leaves = release (§12) |

- **The virtual hand sticks to the handle**, not to your real hand, while gripped.
- **Release behaviour per handle**: stays or springs back (NTT combined handle: back to neutral from power, D19).
  The deadman is a floor pedal, not a handle.
- **Both hands** are independent. **Hand reach** works seated or standing.

### 8.0 Physical hands that grip the handles

You see **real 3D hands**, not controllers or floating pointers.

- **Hand model**: a rigged hand (palm, 3 joints per finger, thumb) in a low-poly version (a few thousand
  triangles) that fits the frame budget. Built in Blender with your connected Blender. Left and right.
- **Free hand**: finger curl follows your controller: grip button = fingers close, trigger = index curls,
  thumb up/down from the thumb-rest sensors. Index off the trigger = **pointing finger** (§9 buttons, TOD).
- **Gripping a handle**: when you press grip near a handle, the hand **snaps to that handle's grip pose**: fingers
  wrapped around the shaft or knob, thumb on top. Each handle model carries a **grip socket** (position,
  orientation, finger curl values) so the fingers land on the real handle shape. Different handles can have
  different poses: a mushroom MC knob, a BC lever, the reverser, a key.
- **While gripped**: the hand is **locked to the handle** and moves with it along its path (§9), so you always
  see a hand firmly on the handle even though your real hand moves freely. Squeezing harder than the grab
  threshold doesn't change anything; releasing the grip opens the fingers and releases the handle.
- **Both hands at once**: left hand on the MC, right on the BC (R32), each independent.
- **Nothing passes through**: a hand stopping at a panel or the cab wall stays visible at the surface; only the
  handle poses override it.
- **Authoring**: grip poses live in the VR kit objects (an empty named `grip.mc`, `grip.bc`, `grip.reverser`
  with finger-curl custom properties), exported next to the handle model. No code needed per train.
- **Cost**: two skinned meshes plus ~15 joints each; negligible against the scene.

### 8.1 Handles on both kinds of cab

| Cab | Handles | Hands |
|---|---|---|
| **NTT** (`Handle 1`) | One combined handle: **forward = power, back = brake** (D18, all NTT trains); let go in power = back to neutral; deadman = **floor pedal** (D19) | Right hand on it (left-handed option swaps); left hand free for the TOD, buttons and door panel |
| **SMEE** (`Handle 0`) | **Master controller (MC)** = the **power** controller, and **brake controller (BC)** = the **brake** handle (straight-air, with an electro-pneumatic **emergency** position); separate, plus reverser and deadman. Cab labels may read just "MC" and "BC" | Both hands drive: **R32 layout: MC on the left, BC on the right** (labelled that way in the cab; other SMEE cars to be checked per model). Both are held by grip; letting go of either follows its own rule |
| **SMEE, one handle** (R46 and R68) | **One combined handle** that does power and brake, still on the SMEE brake system (straight-air with electro-pneumatic emergency), plus reverser and deadman | One hand on the handle, the other free; same single-handle behaviour as an NTT but with SMEE brake positions |
| Reverser (both) | Key or handle: Forward / Neutral / Reverse | A short grab-and-turn with either hand |

How each is found is in §9. Which hand is which on a real SMEE cab, I'd confirm with you. **[Q2]**

## 9. Finding the handles automatically

A 3D cab already moves each handle from the train's state ("rotate by `brakenotch`"). We run that backwards:

1. Scan every animated cab object's function scripts.
2. Anything driven by `powernotch` / `brakenotch` / `reversernotch` (and the combined-handle value) is a handle.
3. **Sample** the animation across all notches to get its **path** (arc or line) and **each notch's position**.
4. When you grab it, project your hand onto the path → nearest notch → send it to the train via the same
   path the keyboard uses. The existing animation then moves the model, so what you see always matches the sim.

If a cab doesn't animate its handle this way (or at all), `vr.xml` (§11) can say where the handle is and
what it does, and we fix the model.

## 10. Walking and sitting (D5)

**You are in a car, not on the ground.** Position is relative to the car you're in, so the train's motion
doesn't push you around. This is how the real interior would feel.

- **Moving**: thumbstick walks (smooth), with a **snap-turn** option and a **comfort vignette** on by default.
  Your **real steps** add to it (room-scale), so you can lean and look around naturally.
- **Floor and walls**: each car needs a **walkable area**. First choice is to **derive it automatically** from
  the interior model (upward faces near floor height = floor; vertical faces = walls; a spatial grid keeps it
  cheap) **[verify on the R142]**. `vr.xml` can override it (`<WalkArea>`). Dimensions differ by division:
  A cars are narrower than B cars.
- **Car to car**: end doors are passable; the camera hands over to the next car using the existing
  car-transition code.
- **Don't let the head through walls**: if the head is pushed into geometry, the view fades instead of
  showing inside the wall.
- **Hold a button to sit** (D5, D13): hold it, a ring fills (~0.5 s), then you **glide to the driver's seat**
  (short fade, no hard teleport) and your tracking is **recentred** so your real seated head sits at the
  cab's eye point. **Hold once more to stand** (same button, same ring; a quick tap does nothing, so it can't
  fire by accident). **[Q4: for now the left thumbstick click, held 0.6 s (step 8, §17.10). Say if you want
  another button.]**
- While seated the driving controls are in reach; standing, they're reachable too if you step up.

### 10.1 Cab and train as one space (D17)

Today OpenBVE draws the driver's car **interior (3D cab) in its own pass**:
- it clears depth after the scenery and draws the cab on top, with a 50 m far plane;
- only the driver car's interior is drawn;
- the other cars appear only from outside.

That is why the cab works seated, but you can't walk out of it into the train. For walking:
- **Every car's interior is drawn in the scenery pass, with real depth**, so the cab, the cab door, the car
  interior and the next car line up as one model.
- The driver car's cab and its passenger interior come from the train's existing objects: the 3D cab, plus each car's
  interior / passenger-view object if it has one. Cars with no interior object get a simple shell from the VR kit.
- The near plane stays small (the cab is centimetres from your face), and the far plane is the scenery's.
  Depth precision is the risk to check here. Fix it with a reversed-Z depth buffer if it z-fights.
- Walking (§10) then moves the body inside this one space. Being seated just means being at the driver's eye point.
- This replaces the per-car camera switching OpenBVE uses for passenger views.
- Built in **step 8**. Seated driving (steps 4–7) works as now until then.
- **Driver position** comes from the cab (the camera eye point OpenBVE already uses for the driver's car).
  **Seat height** is a setting.

## 11. How a train declares its VR parts

Two pieces, both next to the train. **The train's own files stay unmodified by default**; VR parts are added
on top when the train loads, and you can still edit the train directly where you want.

### 11a. `vr.xml` (in the train folder, or in our kit `Data\VrKit\<train folder>\`, D22; as built: §17.11)

```xml
<VrCab version="1" division="A">          <!-- A or B: decides which programs the TOD lists (§14) -->
  <Handles type="Combined" release="Deadman" hand="Right" />   <!-- or type="Separate" (SMEE): <Mc side="Left"/> <Bc side="Right"/> (R32); each handle's side is where it sits in the cab, and the hand that grabs it is whichever hand reaches it -->

  <!-- Extra 3D parts added to the cab: our door panel, buttons, TOD bezel -->
  <Attach object="VrKit\DoorPanelLeft.animated"  position="0.62,1.10,-0.40" yaw="90" />
  <Attach object="VrKit\DoorPanelRight.animated" position="-0.62,1.10,-0.40" yaw="-90" />

  <!-- Pushable buttons: control index → what it does -->
  <Button control="0" action="DoorPanel.OpenLeft"  />
  <Button control="1" action="DoorPanel.CloseLeft" />
  <Button control="2" action="Command:Horn" />

  <WalkArea car="*" auto="true" />
</VrCab>
```

An `action` can be a **system input** (`DoorPanel.OpenLeft`), an **OpenBVE command**, or a **plugin key**
(`Security:A1`).

### 11b. New animation variables

| Variable | Meaning | Written by |
|---|---|---|
| `vrcontrol[n]` | Position of VR control *n*: a pushed-in depth 0–1, a switch position | your hand |
| `vrstate[n]` | Output of a VR system: a lamp, an indicator | the systems (§13) |

```
[Object]
States = DoorOpenLeft_button.b3d
TranslateZFunction = vrcontrol[0] * -0.006         ; 6 mm of travel
```

**Why not just use `pluginstate`?** The R142's own plugins already use those slots, so we'd collide.

**Pushable buttons** (D4):
1. A fingertip pushes the cap along its push direction, up to its travel.
2. The finger **stops at the bottom**; it doesn't pass through the panel.
3. At the actuation point (~60% of travel) it **fires once** with a haptic click.
4. It re-arms only after returning above ~30%. A shaky finger doesn't chatter.
5. Let go and it springs back; a **latching** button stays in until pressed again.
6. Only a **pointing fingertip moving into the front face** presses it. Palms, grips and side brushes don't.

## 12. The TOD (D7)

### Phase A: make the R142 TOD work in VR as it is
- Fingertip sphere vs each touch element's box (CPU) → same `TouchCheck` / `LeaveCheck` logic as the mouse →
  plugin gets `TouchEvent`, pages jump, sounds play.
- Add a small **press feel**: haptic click and a brief visual flash on the zone. The plugin's built-in
  touch latency (v1.0.1 simulates it) stays.
- Hands near the screen show a **fingertip dot**, a subtle highlight of the zone you're about to press.
- **No change to the R142's files.**

### Making the TOD readable in the headset (found in the step 2 test)
Small TOD text **isn't legible** in the Quest 2 (first test, 2026-12-13), even though the R142's TOD textures are
detailed: for example, the program list is 745 px wide. The limit is the headset. Quest 2 shows about 20 pixels per degree,
and the TOD screen is only a hand-span across. The TOD text is also resampled twice: once into the eye image, then
again by the headset's lens correction. Fixes, in order:
1. **TOD as its own layer.** Draw the TOD screen into its own texture at full resolution. Submit it to the headset
   as an OpenXR **quad layer** placed exactly on the screen in the cab. The compositor samples a quad layer
   once, straight onto the display, which is the standard way to get sharp text in VR. Depth: the quad
   is drawn on top, so hands in front of it are drawn into it or cut out.
2. **Sharper filtering on the TOD material**: a negative mip bias, or turn mipmaps off for the screen textures.
3. **Bigger text** on our own TOD pages (phase B/C); the R142's own pages are unchanged.
4. Lean-in: looking closely always helps; with (1) it should be readable from the seat.
Done with **step 7** (TOD touch), since both need the TOD's screen rectangle.

### Phase B: the TOD kit for other NTT trains (permission granted, D12)
Every NTT gets the same TOD **model, touch zones and plugin set**, positioned to fit its cab:
- A **TOD kit** (`VrKit\Tod\`): screen mesh with the page atlas, bezel, 48 touch zones, the same `SECURITY_*` map.
- A **placement per train** in `vr.xml` (`<Attach>`), measured to fit that cab's window and dash.
- **Shared plugin logic** (`BVEC_ATS.dll` with the route system, `RouteSystemManager`, `ConsistSystemManager`,
  `NYCTSDB`): the other NTT trains load the same plugin set, with their own `Class` (R142A, R160, R211…). The
  plugin already has per-class subclasses (R110A…R211). **Each class still needs its car numbers, stripmap and
  sign assets** (the R142's are under `Body\Signage`, `3D  cab\TOD`).
- Each train still decides what its own TOD looks like (bezel, buttons around the screen, any differences);
  the **pages and functions** are the R142's.

### Phase C: our own program tooling and (later) runtime
- **Now (easy, high value)**: since the `.pdat` format is decoded (§3.3), write **our own program
  reader/writer and a VR-friendly program builder**, including the **B Division** station database the original
  tool lacks.
- **Later**: for the standalone port, re-implement the runtime (route selection, stop tracking, announcements)
  on the same `.pdat` data, without WinForms/NAudio. Decide after A and B.

**"Real functions"**: what the R142 TOD does today (route selection with loading, route preview, destination
and next stop, display time setup, special automatic messages, announcement settings, manual PA, security
screens) is the baseline. New functions we want added are listed under **Q3**.

## 13. The door panel (D4)

OpenBVE already provides the door machinery (`OpenLeftDoors`, `OpenRightDoors`, `CloseDoors`,
`DoorInterlockState`, `DoorOpenMode`, `DoorCloseMode`). The panel is a thin layer:

- **Parts we build**: a panel body with **open/close buttons per side** (animated, pushable), **indicator lamps**
  (door-open, all-closed), a **key switch** if the real one has one. One kit per side of the cab.
- **Inputs** become commands through `vr.xml`. **Logic**: manual door mode so the automatic doors don't fight
  you; **interlock respected** (plugin or train can still refuse); **close** plays the chime + "Stand clear of the
  closing doors" before closing; **wrong-side** opening handled as OpenBVE does **[verify]**.
- **Outputs**: lamps via `vrstate[n]`; door state also feeds the TOD's car-by-car view where the plugin supports it.
- **Real layout:** Q5 answered for the R142 by the train's own photo, `3D  cab/YBYR.png` (the panel on the cab's right
  wall, modelled into `CabMain.b3d`). Its controls are:
  - top row: ZONE LIGHT, DOOR ENABLE, ZONE LIGHT (red lamps);
  - then PARTIAL CLOSE, SHUTTLE, PARTIAL CLOSE;
  - a key switch, with DEZONING beside it;
  - then OPEN, BUZZER, OPEN;
  - bottom row: CLOSE, LOCAL RECYCLE, CLOSE.

  Built in step 10 (§17.12). The other NTT classes still need theirs.

## 14. Programs by division (D8)

- **A Division** programs: numbered lines (1, 2, 3, 4, 5, 6, 7, and the 42 St Shuttle S).
- **B Division** programs: lettered lines (A, B, C, D, E, F, G, J, L, M, N, Q, R, W, Z, and the S shuttles).
- On disk today: `Programs\<consist>\…` (e.g. `239 St`, `Jerome`), all A Division R142. We keep that layout
  and add the division as a **field**: A Division classes (R110A, R142, R142A, R188) and B Division classes
  (R110B, R143, R160, R179, R211) each get their own program sets. (The tool's `DivisionType` already exists.)
- A train's `vr.xml` says `division="A"` or `"B"`; its **TOD only lists that division's programs**, so an R160
  never offers a 2 train program.
- **The tool is TrainManager.exe, and we can read its `.pdat` files** (§3.3). **Writing B Division programs needs
  a B Division branch/station database, which the tool doesn't have** (its B branch list is empty). Work:
  1. B Division lines and branches (A, B, C, D, E, F, G, J, L, M, N, Q, R, W, Z, S shuttles);
  2. their stations with distances;
  3. B Division sign assets (`LinesB`, `CyclesB`, `DestinationsB` templates exist);
  4. our own program builder that writes `.pdat` with the known key.
  **[Q7: which lettered lines first?]**

## 15. Making the 3D objects and putting them on trains

You already have **Blender connected** (an MCP server is available), which fits this well.

1. **Build a "VR kit"** in Blender: the door panel and buttons (cap / pressed / lit variants), TOD bezel,
   handle grips, reverser key, lamps, a seat marker. Units in metres, same scale as the trains.
2. **Export to B3D/CSV** (OpenBVE's native object format) with a small Blender export script (vertices,
   faces, UVs, textures, colours). Animation stays in `.animated` files, written by a generator from a short
   description (kit part + motion).
3. **A "train patcher" tool** places kit parts on a train: it shows the cab, you choose where the panel goes
   (or I measure from the train), it writes the `vr.xml` `<Attach>` lines and any `.animated` it needs.
   **Originals are not changed**: VR files go beside them; a backup is not even necessary.
4. **A viewer** to check parts before wearing the headset: RouteViewer/ObjectViewer already ships in the
   source tree (`ObjectViewer`).
5. **Per-train work**: measuring each cab (R142, R142A, R160B, R211A first; R32/R42/R46/R62A/R68 for SMEE).
   This is the bulk of the effort.

## 16. OPTO (later)

Mostly the door panel (§13), the TOD (§12) and the platform view. The platform monitors are **route-side**, not
train-side: they need "camera here, monitor there". RouteBuilder Studio could place them. They render
into small low-rate textures (e.g. 256×256 at 15 Hz). Needs your description of the real procedure.

## 17. Build order

| Phase | What | Done when |
|---|---|---|
| **0. Spike** | Build upstream OpenBVE locally; add OpenXR stereo; head tracking in the R142 cab; frame-time overlay | You sit in the R142 cab at a locked 72 fps, with numbers |
| **1. Hands + handles** | Controller hands, the §9 handle scanner, NTT combined handle with deadman; then SMEE two-handed on an R42 or R62A | You drive the R142 and an SMEE train by gripping handles |
| **2. R142 TOD in VR** | §12 Phase A: fingertip vs touch boxes | You use the R142's real TOD with your finger |
| **3. Walking + sitting** | §10: walk, doors between cars, hold-to-sit | Walk the length of the train, sit, stand |
| **4. Pushable buttons + `vr.xml`** | §11 buttons, `vrcontrol`, the Attach loader | A button presses in and runs a command |
| **5. Door panel** | §13 on the R142 | Open and close doors from the panel, with lamps and chime |
| **6. TOD kit on other NTTs** | §12 Phase B on the R160B, R211A, R142A; A/B programs (§14) | Their TODs work like the R142's |
| **7. Comfort + polish** | Settings menu in VR, left-handed mode, seat height, comfort options | An hour in the cab without feeling off |
| **8. OPTO** | §16 | One-person station stop, start to finish |
| **9. OBND merge** | Port the module, new variables, `vr.xml` | OBND builds with it |
| **10. Standalone Quest** | Decide with profiling | go / no-go |

### 17.1 The steps in order (what we'd do, one after another)

| Step | Work | Output you can check | Needs from you |
|---|---|---|---|
| **1. Project setup** | Fork upstream OpenBVE into `OpenBVE VR\openbve-vr`, build it with Visual Studio 2022, run the R142 on a route normally | OpenBVE runs from our build | nothing |
| **2. OpenXR stereo spike** | Add OpenXR (own P/Invoke binding, see §17.3), per-eye projection and view, one visibility pass per frame, shadow pass once, sway/blur off; frame-time overlay | You see the R142 cab in the Quest 2, head-tracked, with ms and draw-call numbers | headset on, Link/Air Link running |
| **3. Performance gate** | Measure on your real routes; set VR draw distance and render scale to hold 72 fps | A "locked 72" yes or no, with numbers | tell me your usual routes |
| **4. Hands** | Hand model in Blender, finger curl from the controller, free hands in the cab, pointing finger | You see and move your hands | nothing |
| **5. Handle scanner + combined handle** | §9 scanner, grip pose snap, deadman, notch haptics on the R142 (NTT, one handle) | You drive the R142 by gripping the handle | answered: forward = power, back = brake (D18) |
| **6. SMEE handles** | R32 two-handed (MC left, BC right), then R46 and R68 one-handle mapping | You drive an R32 with both hands | SMEE brake positions, deadman type |
| **7. R142 TOD touch** | Fingertip vs touch boxes, same `TouchCheck`/`LeaveCheck` path, press feel | You use the R142's real TOD with your finger | nothing |
| **8. Walking and sitting** | Car-relative body, floor/walls from the interior, car-to-car, hold-once-to-sit and hold-once-to-stand | Walk the train, sit, stand | sit/stand button |
| **9. `vr.xml` + pushable buttons** | `vr.xml` reader, `vrcontrol`, button physics, first buttons (horn, lights) | Buttons press in and act | nothing |
| **10. Door panel** | Make the R142's own modelled panel pushable (lifted out of its cab model), wire door logic and lamps | Open/close doors from the cab | real panel layout/photo (found in the train: `YBYR.png`) |
| **10b. Conductor mode** (asked 2026-12-14) | AI drives; you stand at the panel in car 5 with the key, work the doors, give the ready signal (2 long; T/O answers 2 short); cab windows by hand, lean out, point at zebra boards | A station stop as conductor, start to finish | answered: car 5, signal before each departure, key on the belt |
| **11. Other NTT trains** | TOD kit and door panel for R142A, R211A (R160B dropped: no 3D cab) | Same TOD and panel on each | built 2026-12-14, see §17.15; awaiting headset test |
| **12. SMEE kit** | Grip poses and any buttons for R32/R42/R46/R62A/R68 (only the R32s and R62a Lenox have 3D cabs) | SMEE trains fully usable | built 2026-12-14, see §17.16; awaiting headset test |
| **12a. After the first full headset test** (2026-12-14) | Cab and body made one (no z-fighting), only nearby cars drawn plus view culling, driver's door key | 72 fps; no flicker; key needed | built 2026-12-14, see §17.17; the cut missed at launch, fixed in §17.18 |
| **12b. After the second headset test** (2026-12-14) | The cut at launch, a new Blender key, the thumb-and-finger pinch, three key positions (OFF/ON/CREW) | No flicker; a key that looks and holds like one | built 2026-12-14, see §17.18; z-fighting confirmed gone in the headset |
| **12c. After the third headset test** (2026-12-14) | Turning with the right stick, a door panel on the other wall (from a photo, by a reusable tool and skill), the key at either hip and in either hand with a grip that matches the hand, a click on every button, no freeze on screen taps | Doors worked from either side; 72 fps through screen taps | built 2026-12-14, see §17.19; awaiting headset retest |
| **13. Programs and B Division** | Own `.pdat` reader/writer, A/B program split, B Division station database, program builder | B Division programs on the TOD | which lettered lines first, station distances |
| **14. Comfort and settings** | In-VR settings menu, left-handed mode, seat height, vignette, snap turn | An hour without feeling off | testing |
| **15. OPTO** | Platform monitors, ready indications, procedure | One-person station stop | your OPTO procedure |
| **16. OBND merge** | Move the module into OBND | OBND builds with it | OBND source and permission |
| **17. Standalone Quest decision** | Profile and decide | go / no-go | — |

Each step ends with something working that you can test before the next starts. Steps 4–7 and 8–10 can be reordered if you want to see
the TOD or walking sooner.

### 17.2 Step 1 done (2026-12-13): our build of OpenBVE

- **Working copy**: `OpenBVE VR\openbve-vr`, a git clone of upstream at `5de4eb4` on a new branch **`vr`**. Remotes:
  `upstream` = github.com/leezer3/OpenBVE, `local-ref` = `ref\openbve-src`. (Shallow history; deepen with
  `git fetch --unshallow upstream` before the first rebase.) Nothing committed yet.
- **Builds** with the installed **Visual Studio Build Tools 2022** (MSBuild 17.14): NuGet restore with
  `-t:restore -p:RestorePackagesConfig=true`, then `OpenBVE.sln`, Release / Any CPU. 0 errors. Output goes to `bin_release\`.
- **Separate settings**: `bin_release\UserData\Settings\filesystem.cfg` (template in `vr-dev\filesystem.cfg`) makes
  our build portable: its settings and logs stay in `bin_release\UserData\Settings`. It reads routes from
  `Desktop\OpenBVE\Railway` and trains from `Desktop\OpenBVE\Train`, and **doesn't touch your normal OpenBVE settings** in AppData.
- **Runs** the R142 Route System Update on *2023 IRT Lexington Avenue (4) Woodlawn To Crown Heights*: route,
  panel, sounds, train plugin load; simulation starts.
- **Fix #1 (in our code)**: the R142's `BVEC_ATS.dll` **failed to load in upstream OpenBVE**, and in your installed
  OpenBVE too (same error in its log at 21:30 today): *could not load RouteSystemManager*. OpenBVE loads train
  plugins with `Assembly.LoadFile`, which doesn't look in the train folder for the plugin's own helper DLLs. New
  `TrainManager/SafetySystems/Plugin/PluginAssemblyResolver.cs` searches the plugin's folder, so **the R142's TOD system
  now loads**. A good candidate to send upstream as well.
- **Numbers to watch for VR** (desktop, not VR yet): the process uses **~5.3 GB of memory** with this route and train.
  Loading spends **~18–20 s decoding 1,694 textures**. Fine on your 16 GB PC for now, but memory and load time are
  the first things to look at for the standalone port.
- The route and train both log their own content warnings (missing objects, missing textures, a missing
  `motor8.wav`). Those come from the content files, not from our build.

### 17.3 Step 2 (2026-12-13): OpenXR stereo

**How to run it.** Start Quest Link or Air Link, then run
`bin_release\OpenBve.exe /vr=1` (add `/route=` and `/train=` to skip the menu). Options:
`/vrmsaa=0|2|4|8` (default 4), `/vrstats=0` to hide the frame-time lines, and `/vrmirror=N` to refresh the desktop
window every Nth frame (default 3; 0 = never). Without `/vr=1`, or with no headset
connected, the game runs exactly as before.

**What was built**

- **Binding: plain P/Invoke instead of Silk.NET.** New project `source\OpenBveVr` binds only the ~25 OpenXR calls we
  use, with struct layouts copied from the Khronos header. This avoids Silk.NET's dependency chain on .NET Framework 4.8.
  The official Khronos **OpenXR loader 1.1.65 (x64)** ships as `openxr_loader.dll` (Apache-2.0, licence copied
  beside it). It finds whatever runtime is active; on your PC that's Meta's (`oculus_openxr_64.json`).
- **`VrSession`** (in `OpenBveVr`) handles:
  - the instance, the headset and the OpenGL requirement check;
  - a session on OpenBVE's own GL context (`wglGetCurrentDC` and `wglGetCurrentContext`);
  - a LOCAL (seated) space and one sRGB swapchain per eye at the runtime's recommended size;
  - 4× MSAA per eye, resolved into the swapchain;
  - the session state machine, `xrWaitFrame`/`xrBeginFrame`/`xrEndFrame`, and a GPU timer query.
- **`VrRenderer`** (in OpenBVE) runs once per frame:
  - OpenBVE places the camera at the driver's eye as usual, and visibility runs once from there.
  - Each eye then gets that pose plus your head pose, measured from the seat position. The seat position is taken
    on the first frame, and again when you hold the Oculus button to re-centre.
  - It calls `RenderScene` per eye with an off-centre projection built from the eye's four angles.
  - It copies the left eye to the window, cropped to its shape, then draws the HUD on the window.
- **Changes inside OpenBVE (small)**:
  - `Camera.SetEyePose` moves the camera without starting a new visibility pass.
  - `FrameBufferObject.DefaultFramebuffer`: the shadow and touch passes return to the eye's framebuffer, not the window.
  - `LookAllAround` keeps scenery behind you loaded, since OpenBVE normally drops what the camera isn't facing.
  - Per eye: no motion blur, no mouse touch-picking pass, and the HUD goes on the desktop only.
  - In VR, OpenBVE's head sway and any pitch or roll it adds to the view are off. Your real head does that. Key turning (yaw) still works.
  - VSync is off while the headset runs, because `xrWaitFrame` paces the game at 72 Hz.
- **Frame times**:
  - Three lines in the headset and on the mirror: fps against Hz, missed frames, CPU ms, GPU ms, budget, and draw calls.
  - Every 10 s, a `VR stats` line in `bin_release\UserData\Settings\log.txt`.

**Not done yet / known limits (later steps)**

- Shadows are drawn once per eye. Drawing them once per frame is an optimisation for step 3.
- Touching the TOD with the mouse doesn't work while in VR. Touch comes back with the fingertip in step 7.
- A window with anti-aliasing turned on can't show the mirror (logged). The headset view is unaffected.
- Menus (Esc) are drawn flat in each eye: readable, but not a proper VR panel yet (step 14).
- No controllers yet (step 4).

**First headset test (2026-12-13, Quest 2 on Link, R142 on the 4 line, standing at a station)**

- Runtime: Oculus 1.210.0, OpenGL 4.6 on the RTX 3060 Ti (runtime wants 4.0–4.6).
- Eyes are **2080×2096**, set by the Oculus app's render resolution, so the image is already supersampled. 4× MSAA, sRGB.
- **Cab is the right size** and the handle is where the hand expects it. **Looking behind works.** Leaning works
  with **no double image**.
- **Small TOD text isn't legible**: see §12, "Making the TOD readable".
- **Walking through the train** is wanted next to seated driving: see D17 and §10.1.
- **Speed**:

  | | fps (72 Hz) | missed frames / 10 s | CPU per frame | GPU per frame |
  |---|---|---|---|---|
  | Average | 61–71 (one window 46) | 4–201 | 7 ms (max 117) | 4 ms (max 107) |
  | Best 10 s | 71.4 | 4 | 6.9 ms | 4.0 ms |

  - Draw calls are 796 for both eyes.
  - The average is half the 13.9 ms budget. Misses come from **single long frames (29–343 ms)** that fade as you look around,
    which fits textures being uploaded the first time they're seen. You also had other programs running.
  - **Step 3** will make it hold 72: preload textures, look for any per-frame work in the plugin, and look at GC.

**Headset test checklist**

1. The cab is the right size: the handle sits where your hand expects it, and the windows aren't tiny or huge.
2. Turn your head right round and look behind: the cab and tunnel are there (`LookAllAround`).
3. Lean towards the TOD: it gets closer (position tracking), and both eyes agree (no double image).
4. Drive off: no tilting of the horizon from OpenBVE itself.
5. Read the frame-time lines: fps at 72 and "missed 0" are the target. Then send me the `VR stats` lines from the log.

### 17.4 Step 3 (2026-12-13/14): locked 72 fps

**Result: locked.** On the R142, 4 line, driving station to station for about 5 minutes:

- Most 10-second windows ran at **71.7–71.9 fps of 72, with 0–2 missed frames**.
- Time per frame: CPU about 8 ms (both eyes about 7.7 ms), GPU about 4.6 ms, so **3.5–4 ms spare** each frame.
- Draw calls 800–1,120 for both eyes.
- **Before** these fixes: 46–71 fps, up to 232 missed frames per 10 s, and Meta's ASW locked the game to 36 fps at times.
- You reported that it **felt smoother**.

**How the frame time was found.**
- The VR log now shows each slow frame part by part: simulation, game work before the eyes, waiting for the
  headset, left eye, right eye, mirror, sounds, game work after, texture loading, and memory clean-ups (GC).
- Every 10 s it also logs the average loop. What the first breakdown showed:
  - The simulation and the R142 plugin cost **0.3 ms**, and there were **no GC pauses**.
  - Each frame was **just over budget**, not stalled: two eyes at about 9 ms, mirror and swap at 2–3 ms, other work at 2 ms.
  - Missing a frame by a little makes the headset wait a whole extra frame.

**Fixes (all VR-only; the desktop game is unchanged)**

| Fix | Effect |
|---|---|
| Load all textures at start in VR (same as OpenBVE's *Load in advance* option) | No texture loading while driving (was the first suspect). (It loaded nothing, as it turned out: fixed in §17.44) |
| Second eye reuses the first eye's visible-face lists and alpha sort (eyes are 6 cm apart) | Right eye about 0.7 ms cheaper than the left |
| Desktop mirror refreshed every 3rd frame (`/vrmirror=N`, 0 = off) | Mirror plus swap went from 2–3 ms to 0.9 ms average |
| `GCSettings.LatencyMode = SustainedLowLatency` while the headset runs | Guards against long blocking GCs |
| `UnloadUnusedTextures` ignored while the headset runs | No texture unload/reload churn |

**Left over (rare, about one every 1–2 minutes):**
- Single 40–60 ms frames where the **left eye** takes 34–54 ms. Some of these line up with about 30 ms of **texture loading**: textures registered after
  load (objects appearing later) are still uploaded on first sight. Others look like first-draw mesh (VAO) uploads.
- Fix later: keep a list of textures and meshes about to come into view, and upload them a few per frame using the spare time.
- Also some single 28 ms frames where the **runtime** made us wait (our work under 10 ms). These come from Link or the compositor, not the game.

**Budget for later steps.** About 3.5 ms spare per frame. Hands (step 4) are cheap. Walking through the whole train
(D17, step 8) adds every car's interior. That is where single-pass stereo (draw both eyes in one pass, roughly halving
the CPU cost of the eyes) becomes worth doing.

### 17.5 Step 4 (2026-12-14): hands

**Result: you said the hands look good.**

**Hand model.**
- The hand is the WebXR Input Profiles **generic-hand** (`right.glb`, MIT licence, © 2019 Amazon), from
  github.com/immersive-web/webxr-input-profiles. It is in `assets/VrHands`, with its licence, and is copied to `Data/VrHands`.
- It is a skinned mesh: 1,360 vertices, 2,314 triangles, and the 25 OpenXR hand joints, so the same skeleton suits
  Quest hand tracking later (D11).
- The left hand is the right hand mirrored.
- Rejected: the first code-built hand (looked crude), and a Sketchfab "Low Poly Hand" (CC-BY 4.0, 786 triangles, no skeleton:
  frozen in one pose).
- The model's axes already match the OpenXR grip pose (fingers −y, palm −x, thumb −z). An offset of (−12, 0, −15) mm puts the
  handle inside the fist.

**Fingers follow the controller.**
- Grip closes the middle, ring and little fingers.
- The trigger curls the index finger; lifting off the trigger points it.
- The thumb lies on the controller face while it touches; off the face, it lifts to a thumbs-up.
- Each finger bends at its three joints (fist values 1.6 / 1.1 / 0.8 rad). These were chosen with a skinned drawing so a fist wraps
  around a 4 cm handle.
- The GPU does the skinning, 4 weights per vertex. One draw call per hand, after the cab's solid faces and before its glass.

**Controllers.**
- The OpenXR action set "cab" for the Touch profile reads:
  - grip pose, grip, trigger and trigger touch;
  - thumb touch (thumb rest, stick, A/B/X/Y);
  - A/X, B/Y, stick, stick click, menu and vibration.
- Vibration is ready for the handle notches in step 5.

**Player size and moving with the controllers** (you asked: the train should feel bigger, and you have no spare keys to move the camera).

| Control | Does |
|---|---|
| Left stick | Walk, relative to where you look. Uses OpenBVE's own camera-move commands, so cab limits apply |
| Right stick up / down | Raise or lower the view |
| Left stick click | Back to the driver's seat |
| Hold Y + right stick | Player size: up = train bigger. Shown live in the headset; saved as `playerSize` in `UserData/Settings/vr.cfg` |
| Hold Y + left stick | Walking speed (default 1.25 m/s, 0.2–4). Saved as `walkSpeed` |

- Player size scales eye spacing, head movement and hand reach. The train itself is never changed. It starts at 90%.
  **You chose 82%** (the train looks 22% bigger).
- Walking speed: you said it needed adjusting, so it is now set in the headset like player size.
- With the drawing fixes, the hands hold 72 fps: 71.0–71.8 fps in every 10-second window.

**Performance (first run with hands).**
- 50–68 fps in places, against 72 before. Hand drawing cost about 1 ms per eye, and the slow frames were mostly the runtime waiting
  (10–15 ms) while our work was under budget.
- Fixes: no per-frame allocations in posing and drawing, and no GL state queries.
- The process used 4 GB, against about 0.8 GB before. The 10-second log now has a `VR memory:` line to find out why.
  **To check on the next run.**

### 17.6 Step 5 (2026-12-14): driving with your hand on the handle

**Status: done and tested in the headset (2026-12-14).** You confirmed that driving with the handle works, including letting go
and grabbing again while moving, and that the reverser and doors work.

**Finding the handle** (`VrCabHandle.cs`, §9).
- Every animated object in the driver car's 3D cab is scored. A handle rotates or slides with `powerNotch`,
  `brakeNotch`, `brakeNotchLinear` or `emergencyBrake` and has a visible mesh. The best match wins.
- On the R142 the winner is `MCplate.b3d`: it tilts 0.1 rad a notch, forward for power, and twists for emergency.
  `MC.b3d` is an empty file, so it is skipped.
- The grip point is the middle of the top 3 cm of the handle, 2 cm below its top.

**Driving.**
- Squeeze grip within 12 cm of the grip point (scaled by player size): the hand locks onto the handle, fist closed round
  the shaft and turned the way your real hand was. It then rides on the handle as the cab animation moves it.
- Positions run emergency, B5 … B1, [hold,] coast, P1 … P3.
- Moving your hand **forward steps toward power, back toward brake (D18)**, measured along the driver car, not the
  model. That way it also holds on cabs whose model swings the other way.
- **3 cm of hand travel a notch.** The model's handle moves only about 5 mm a notch, too little to aim with a real hand.
  Hysteresis stops a notch flickering at a boundary.
- Each position is sent the way OpenBVE's single-handle axis control sends it (`EmergencyBrake.Apply/Release`,
  `Brake.ApplyState`, `Power.ApplyState`, `HoldBrake.ApplyState`). Power and brake behave exactly as from the keyboard,
  and no train file changes.
- **Vibration:** a short tick each notch, a firmer one at coast, full power and emergency.
- **Letting go (D19):** in power, the handle goes back to neutral (coast). In a brake notch or emergency, it stays.
  The deadman is a floor pedal, not the handle; giving the pedal a VR control is a later step.
- Either hand can hold the handle. Grabbing with the other hand hands it over without the deadman.
- The stats line shows the handle position. The log has a line when you take hold of or let go of the handle.

**First headset tests (you).**
- The first grip stood the hand upright above the handle. The R142 handle has a **T-bar on top** (7.6 cm across, 2 cm
  thick), so the hand now closes overhand round it, palm down, and turns with the handle. Grip point = centre of the top 2.5 cm.
  The bar runs along the longer way of the top.
- A bug in the hand frame mirrored it: OpenBVE's world is left-handed, so the grip's y is x × z there.
- **Regrabbing stopped at P1, then jumped to P3.** Real cause: hand movement was measured in the world, so once the train
  moved, its own travel (about 14 cm a frame at 10 m/s) counted as the hand pushing forward. Hand movement is now measured from the
  handle's pivot, which rides with the train. Also made steadier: the grip lets go below 0.20 and only after 0.15 s open
  (the Touch grip sensor dips when you push).
- "Forward" now comes from the cab view's direction, not the handle's axis, because the R142 handle twists a quarter
  turn in emergency.
- Each notch change is logged.

**Reverser and doors** (the R142 cab model has neither as something to touch). Each control gets its own entry in OpenBVE's
control list and is pressed like a key, so the train and its plugin see keyboard input (`VrCabControls.cs`).

| Control | Does |
|---|---|
| Stick of the hand **on the handle**: flick forward / back | Reverser one step forward / back (it sits on the master controller). That stick doesn't move the camera while you hold the handle |
| **X** | Left doors open / close |
| **A** | Right doors open / close |

You confirmed that doors, the hand position and the reverser work.

**Not yet:** two-handle SMEE cabs (step 6), pushable door panels, and per-train grip sockets (§8.0).

### 17.7 Step 6 (2026-12-14): SMEE cabs

**Status: done and tested in the headset (2026-12-14)** on the R32 Phase II, A line. You confirmed that the master controller,
brake handle, reverser key and hand positions all work.

**Which SMEE trains have a 3D cab.**

| Train | Cab | Handles in OpenBVE | By hand? |
|---|---|---|---|
| R32 Phase I, R32 Phase II (both sets), R62a Lenox | 3D (`Panel.ANIMATED`) | twin (`Handle 0`) | yes |
| R46, R68, R42, R62A Westchester | 2D panel only (`panel2.cfg`) | R46 single, rest twin | no: only 3D cabs are supported |

**SMEE controls are rotary.** On the R32 and R62a cabs:
- the master controller arm turns 0.525 rad per power notch;
- the brake handle turns −0.3 rad per notch (`BrakeNotchLinear / BrakeNotchesLinear × −1.8`), and −2 rad in emergency;
- the reverser key turns 0.5 rad a step (0.3 on the R62a).

All three turn about the model's upright (Y) axis. The master controller also tips up when the reverser is in neutral.

**Scanner, now for every role** (`VrCabHandle.cs`). Each animated cab object is examined:
- **Role**, from what its rotation reads:
  - power and brake = combined handle;
  - `powerNotch` only = master controller;
  - `brakeNotch*` or `emergencyBrake` only = brake handle;
  - `reverserNotch` only = reverser.
- **Motion:**
  - a combined handle that tilts about X is *pushed* (D18, 3 cm a notch);
  - everything else is *turned*.
- **Grip point:**
  - push handles: the top bar;
  - turn handles: the end of the arm (the part within 5 cm of the farthest point from the axis). The fist closes along the arm.
- **Best object per role:** the one that reads the most handle values, then the one with the longest arm. On the R32 this picks
  `mastercontroller.b3d` over its base and `rvkey.b3d` over its shaft.
- **Train type:**
  - a one-handle train uses only the combined handle;
  - a two-handle train uses the separate ones.

**Turning.**
- At load, the scanner runs the handle's own rotation function at every position: it sets the train's handle values for a
  moment, then puts them straight back. This gives the angle the cab shows at each notch.
- When you grab, those angles become grip directions about the pivot, measured in the cab, so it works on curves.
- Swinging your hand round the pivot moves through them, with the same hysteresis as the push lever. The hand rides on the arm.

**Positions sent** (OpenBVE's handle calls):
- master controller: off, P1 … P3;
- brake handle: release, B1 … B5, emergency (air brake: release, lap, service, emergency);
- reverser: reverse, neutral, forward.

**Letting go (D20):** the master controller has the deadman built in. Letting go in P1, P2 or P3 springs it back to off.
The brake handle and reverser stay where you leave them.

Both hands can hold handles at once (R32: left on the master controller, right on the brake). The stick of a hand on the
combined handle or master controller works the reverser, as on the R142.

### 17.8 Step 7 (2026-12-14): R142 TOD touch

**Status: built, waiting for the headset test** (R142 on the 4 line).

**How OpenBVE's touch zones work.**
- Each `<Touch>` in `Panel.animated.xml` is a small invisible box, built by `PanelAnimatedXmlParser.CreateTouchElement`.
  The R142 has 48 zones, mostly about 3 × 2.5 cm and 1 cm deep.
- Each zone belongs to one TOD screen (a group in the cab) and carries a jump-to screen, sounds and commands
  (`SECURITY_*`, which the TOD plugin reads).
- The mouse presses a zone on mouse down (`Touch.TouchCheck`: the plugin's `TouchEvent`, commands pressed) and lets go on
  mouse up (`Touch.LeaveCheck`: jump to the screen, play the sounds, commands released).

**Fingertip touch** (`VrCabTouch.cs`).
- **Fingertip position.** The index fingertip is taken from the drawn hand (`VrHands.IndexTip`). It only touches while the
  finger is pointing: index finger off the trigger, hand not on a handle.
- **In a zone.** Each zone of the screen on show is taken into the fingertip's frame. The fingertip counts as in a zone
  when it is inside the box, grown by 2 mm round the edges and 8 mm in depth.
  - Where zones overlap, the zone whose middle is nearest wins.
  - To let go, the fingertip must come 5 mm farther out, so a shaky finger doesn't press twice.
- **Pushing in = mouse down.** Same calls as `TouchCheck`, plus a click in the controller.
- **Taking it out = mouse up.** Same calls as `LeaveCheck`: the screen changes and the touch sound plays, with a lighter click.
  - **Pulled back out on your side of the screen = a tap.** That includes leaving through an edge, as long as the finger
    is clear of the surface. The zones are thin boxes that don't lean with the TOD, and the TOD sits below eye level,
    so a finger pulling back towards your eye usually leaves through the top edge first. (The self-test found this.)
  - **Slid off along the surface = cancelled.** The commands are released without changing screen, like a real touch screen.
  - **Pushed on through the screen = still touching.**
- **The touch point** is the end of the index finger's skin, not the tip joint, which sits 11 mm back inside the pad.
- **After a press.** A finger can't press again until it has been out of every zone. After a screen change, the finger is
  usually over a zone of the new screen already.
- **No change to the R142's files.** The TOD plugin's own touch delay stays.

**Sharper text** (first fix from §12).
- With `/vr=1`, every texture loads with trilinear mipmaps, 16× anisotropic filtering and a −0.5 mip bias
  (`TextureManager.VrAnisotropy` / `VrLodBias`). This applies whatever the quality options say.
- Your options were `BilinearMipmapped`, which picks the nearest texel and turns anisotropic filtering off. That is the worst
  case for small, slanted TOD text.
- The saved options don't change.
- If the text is still too soft, the next fix is the OpenXR quad layer for the TOD screen (§12 fix 1).

### 17.9 Self-test without the headset (2026-12-14)

`OpenBve.exe /vrselftest=1 /route=… /train=…` loads the train on the desktop (no `/vr`), runs the checks and writes
`VR self-test:` lines to `UserData\Settings\log.txt`, then quits (`VrSelfTest.cs`). It checks:
- **Hands:** the touch point is on the hand model's index fingertip, and a posed pointing hand carries it through.
- **Every handle the scanner finds:**
  - every position, sent with OpenBVE's handle calls, reads back as itself;
  - the cab matrix split round the driving rotation rebuilds the drawn matrix;
  - the grip angles step one way;
  - a hand swung to the grip of position *i* reads as *i*;
  - on push handles, 3 cm and 6 cm of hand travel read as 1 and 2 notches.
- **TOD:**
  - every zone on every screen is hit at its middle, and at its middle no other zone is nearer;
  - a fake fingertip presses a zone, slides off (cancelled, no screen change), presses again, then pulls back
    towards the eye a few millimetres a frame (a tap: the screen changes to the zone's jump screen).

**Results, 2026-12-14: everything passes on every train with a 3D cab.**

| Train | Handles found | Result |
|---|---|---|
| R142 (Route System Update) | combined push handle, 10 positions | all pass; TOD: 48 zones on 7 screens all hit; press, cancel and tap all work |
| R142A by Apex, R142A (Pre-2020), R211A | combined push handle, 10 positions | all pass (no TOD touch zones on these: TOD kit is phase B) |
| R32 Phase II (both sets), R32 Phase I | MC 4 positions, BC 7 (B1–B5 + emergency), reverser 3 | all pass, matrix split 0.000 mm |
| R62a Lenox | MC 4, BC 10 (B1–B8 + emergency), reverser 3 (±0.3 rad) | all pass |

**Found and fixed by the self-test:**
- the tap rule (see 17.8);
- the touch point, moved from the tip joint to the finger's end.

**Noticed:** the **R142A by Apex** doesn't quit after the test. The test finishes, but the game is still running minutes
later, every time. The other trains quit normally. It's probably that train's plugin; to check whether it also hangs on a
normal quit.

### 17.10 Step 8 (2026-12-14): walking and sitting

Built and self-tested on the desktop; **not yet tried in the headset**.

**One space (D17, §10.1).** While you're in the cab view in VR, every car is drawn, not just the cab:
- The cab and all the car bodies are drawn with one shared depth buffer: the cab pass no longer clears depth.
- Near plane 2.5 cm (the cab's), far plane the scenery's.
- To keep depth precise over that range, the headset's eye buffers use a **32-bit float depth buffer with reversed Z**
  (`GL.ClipControl` zero-to-one, depth test `Gequal`, projection converted).
- The car bodies come from each car's own exterior objects, which on these trains hold the whole passenger interior
  (seats, poles, ceiling, end doors). `CarBase.VrTrainVisible` asks every car to show its exterior while you're
  in the cab view. Off VR nothing changes.
- Pictures from the self-test show the cab door window looking into the cab, the car interior and the end doors,
  all lined up and with no z-fighting.

**Walk map** (`VrWalk.cs`). Each car gets a 4 cm grid over its floor plan, read from its loaded models. Nothing in the
train's files changes.
- **Floor:** the height with the most upward-facing area, between 0.5 and 2 m above the rail. Results: R142 1.12 m,
  R142A 1.08 m, R32 1.16 m, R62a 0.94 m.
- **Blocked:** anything between 30 cm and 1.75 m above the floor (seats, partitions, poles, walls), then grown by a
  15 cm body radius.
- **Doors:** the cab door and end doors are closed in the models. A thin wall (up to 16 cm) on the centre line, with
  room on both sides and wall continuing either side of a 76 cm doorway, is opened as a door. A pole has no wall
  beside it, so it stays blocked.
- **Gangway:** past a car's end, only an 80 cm wide gangway, and only where there's a next car.
- **Timing:** reading a car's models takes 5–12 ms on the game thread, one car per frame. The rest (about 0.1–0.2 s)
  runs in the background. Until a map is ready you can't walk in that car (it's ready a moment after you stand up).

**Walking.**
- **Left stick**, standing, relative to where your head faces, at your walking speed (Y + stick, as before).
  Seated, it still nudges the seat position with no walls, as in step 2, for lining up with the cab.
- You **slide along walls** and **step round poles and seat corners**: the step is turned up to 83° to whichever side
  you were already going round, so you don't jitter between sides.
- Starting inside a blocked spot (the driver's seat is at the console) you can move freely until you're clear.
- Real steps in your play space aren't stopped.
- **Car to car:** in the middle of the gap between two cars the camera moves to the next car (OpenBVE's camera car),
  with the offset re-based so your position doesn't jump.
- Right stick up/down still raises or lowers the view.

**Sitting and standing** (D5, D13; Q4):
- **Hold the left thumbstick click for 0.6 s.** The controller hums while you hold, then clicks.
- **A tap does nothing.** It used to send you back to the driver's seat; that's gone.
- **Standing:** stand up for real first, then hold. The view is lifted so your eyes are 1.62 m over this car's floor
  (times player size).
- **Sitting:** sit down for real first, then hold. You go back to the driver's car and seat, and tracking re-centres
  on your seated head.

**Self-test** (added to `/vrselftest`, §17.9):
- saves each of the first two cars' walk maps as pictures (`walkmap-car0/1.png`);
- stands up in the cab, steps to the centre line and walks back along the train with a fake stick, through the cab
  door, the end doors and two cars;
- sits down again and checks you're back in the driver's car;
- takes a picture from car 2 (`walk-car2.png`).

| Train | Result |
|---|---|
| R142 (Route System Update) | all pass; steps round the first centre pole, cab → car 1 → car 2 in 20.6 s at 1.5 m/s |
| R142A (Pre-2020) | all pass |
| R62a Lenox | all pass |
| R32 Phase II (A line) | all pass; the cab is a corner booth, you walk out of it from the seat |

**Found and fixed by the self-test:**
- a centre pole was being opened as a "door" (now a door needs wall beside it);
- the R32's slanted end bulkhead hid the wall beside its end door;
- a rounding error looked one cell beside the doorway;
- the camera flipped back and forth between cars in the gap (now it hands over at the middle).

**To check in the headset:**
- the frame rate with every car drawn (D17 noted single-pass stereo may be needed);
- whether walking feels right at your speed;
- the 0.6 s hold;
- whether the cab and car bodies z-fight anywhere up close;
- on the R32: you can walk out of the cab booth through its wall, but not back in. Sit (hold) to get back to the
  seat.

### 17.11 Step 9 (2026-12-14): vr.xml and pushable buttons

Built and self-tested on the desktop; **not yet tried in the headset**.

**Where vr.xml lives** (D22). OpenBVE VR looks first for `vr.xml` in the train's own folder, for when a train author
ships one. Then it looks in our kit, `Data\VrKit\<train folder name>\vr.xml` (in the repo: `assets\VrKit`). Our kits
never touch the train's folder.

| Kit | What it has |
|---|---|
| R142 Route System Update v1.0.1 | both horn buttons; a kit lights button between them |
| R142A (Pre-2020) | both horn buttons |
| 2025 Kawasaki R142A by Apex | both horn buttons |
| `Common` | the lights button (bezel, cap, lit cap; `LightsButton.animated`, control 2) |

**What vr.xml can say now** (`VrCabKit.cs`; §11a updated to match):
- `<VrCab division="A">`.
- `<Attach object=… position=… yaw=… pitch=…>`: a kit part added to the cab's always-shown parts, in the cab's own
  coordinates.
- `<Button>` takes these attributes:
  - `control`: n, for `vrcontrol[n]` / `vrstate[n]`;
  - `object`: the cab part that is the cap, named by its file, so a button can be an existing part of the train's cab;
  - `push`: the direction the cap moves when pushed;
  - `travel`: how far it goes in;
  - `action`: `Command:<OpenBVE command>` or `Security:<key>`;
  - `mode`: `hold` (held while in: a horn) or `press` (a short press at the click: a switch);
  - `latch`;
  - `move="false"` (the part already moves by its own animation);
  - `lamp`: `headlights`, `latched` or `pressed`.
- `<WalkArea>` and `<Handles>` aren't read yet: walk maps are automatic (step 8) and handles are found by the scanner.

**Engine changes** (no train file changes):
- The new animation variables `vrcontrol[n]` and `vrstate[n]` (§11b) work in all three programs (game, Object Viewer,
  Route Viewer).
- Animated objects now remember which files their states came from, so a kit can name a cab part like `3D  cab/HornR.b3d`.

**Button physics** (`VrCabButtons.cs`, the six rules in §11b):
- A pointing fingertip pressing on the front face, within the cap's round face, engages it; a gripping hand doesn't.
- The cap follows the finger in, up to its travel. Past that the drawn hand is held back, so the finger stops at the
  bottom.
- It clicks at 60% (haptic click and the action) and re-arms below 30%.
- It springs back when let go.
- The face is measured only while the button is at rest, and kept relative to the car. A cap that moves by its own
  animation (the R142's right horn moves in when the horn sounds) therefore doesn't move away from the finger and click
  again.

**The first buttons:**
- **Horn:** the two yellow mushroom buttons marked HORN on the R142, R142A and R142A by Apex consoles. These are the
  trains' own parts. Holding either one in holds OpenBVE's horn command, as holding the key would; letting go releases it.
- **Lights:** a kit button on the R142 console. It presses OpenBVE's `Headlights` command (on/off) and its cap lights
  while the headlights are on.
  - **None of these trains' lamps use OpenBVE's headlight switch.** Their lights follow the reverser or the plugin, so
    for now the button only changes OpenBVE's state (and what the plugin is told) and its own lamp.
  - Say which real cab control it should be, or whether to drop it. The door panel (step 10) is where most kit buttons go.

**Self-test** (added to `/vrselftest`). For every button, with a fake fingertip:
- pushes it in 4 mm past the bottom: one click, `vrcontrol` = 1, hand held back 4 mm, horn command held / headlights
  toggled;
- wiggles round the click point: no second click;
- pulls back out: let go, horn released, cap back out;
- comes in from the side: doesn't press;
- (lights) presses again to put the headlights back.

It also takes a picture of the console (`buttons.png`).

| Train | Result |
|---|---|
| R142 (Route System Update) | horn ×2 and lights: all pass |
| R142A (Pre-2020) | horn ×2: all pass |
| R142A by Apex | horn ×2: all pass (and this time it quit normally) |
| R32 Phase II | no vr.xml: buttons skipped; everything else passes |

**Found and fixed by the self-test:**
- buttons whose caps move by their own animation clicked several times per push (now the face is measured at rest);
- two bugs in the test itself (finger steps tied to frame time, and a counter not reset).

**To check in the headset:**
- whether pushing the horn with a fingertip feels right (3.5 mm travel, the click at 60%);
- whether the finger stop at the bottom looks right;
- the lights button's place on the console.

### 17.12 Step 10 (2026-12-14): the R142 door panel

Built and self-tested on the desktop; **not yet tried in the headset**.

**The panel was already there.** The R142 has its door panel modelled on the cab's right wall, beside the driver. It is
part of `3D  cab/CabMain.b3d`, textured with a photo of the real panel (`3D  cab/YBYR.png`; layout in §13). Each push
button is a chrome rim with a recessed cap; each lamp is a red lens. All of it is in one big object, so nothing could be
pushed. Instead of building a new panel in Blender, step 10 makes the train's own panel work. It looks exactly as the
train author made it.

**Lifting parts out of a cab model** (`VrCabLift.cs`, new vr.xml attributes `from`, `at`, `radius`):
- vr.xml names a spot on a cab part. Every triangle within `radius` of the line through `at` (along `push`) is copied
  into a new part of its own, with the same textures. The original triangles are folded to nothing.
- This is in memory only: the train's files are never touched.
- The object loader keeps the first copy of each file it loads and hands out clones of it later. So before cutting,
  the cab part is given a copy of its own; otherwise every later load of the R142 would be missing its caps.
- A button is cut into two parts:
  - the **cap** (its face), which moves in;
  - the **sleeve** (the 0.5 mm wall round it), which is stretched so the wall follows the cap down and no gap opens.
- A **lamp** (`<Lamp>`) is cut into one part with two states, following `vrstate[n]`:
  - off: drawn at 55% brightness. The photo was taken with the lamps looking lit.
  - on: full brightness whatever the cab's light, plus an additive glow of the lamp's colour.
  - In the test picture an off lamp is red 69 and a lit one 255.
- Each button cut is 30 cap triangles plus a 64-triangle sleeve; each lamp is 124 triangles.

**Door logic** (`VrDoorPanel.cs`, vr.xml `<Doors manual warning closedelay>`, actions `Door:OpenLeft|CloseLeft|OpenRight|CloseRight`):
- **Manual doors:** the doors no longer open or shut by themselves at stations, so they don't fight the panel. (The R142
  was already manual.) The keyboard door keys still work.
- **OPEN** works only at a standstill (under 0.3 km/h) and when the doors aren't locked. OpenBVE's interlock (the plugin
  or the route) can still refuse it; refusals are logged. OPEN during a close warning stops that close.
- **CLOSE** plays the train's own `Sounds/Door Warning.wav`, then shuts that side 3.5 s later.
  - That file is really FLAC, 3.5 s long, and none of the train's configs use it. It is the chime and "stand clear".
  - The doors' own closing sound then plays as usual.
- **Lamps:**
  - ZONE LIGHT: that side's doors aren't fully shut;
  - DOOR ENABLE: doors may be opened now (standstill, not locked);
  - `closing`, a close under way, is also available as a lamp.
- The R142's plugin (BVEC_ATS, `doorpowerlock` / `doorapplybrake`) still cuts power and holds the brakes while doors are
  open, as before.

**R142 kit** (`assets\VrKit\R142 Route System Update v1.0.1\vr.xml`). Looking at the panel, the left column works
the left-side doors and the right column the right-side doors.

| Panel control | What it does |
|---|---|
| OPEN / CLOSE (left column) | left doors |
| OPEN / CLOSE (right column) | right doors |
| BUZZER | held: the train's buzzer (OpenBVE's secondary horn: `BuzzerStart/End.wav`) |
| PARTIAL CLOSE ×2, SHUTTLE, DEZONING, LOCAL RECYCLE | push and click, but do nothing yet: the sim has no door zones, shuttle or recycle |
| ZONE LIGHT ×2, DOOR ENABLE | lamps, as above |
| key switch | not interactive yet: the panel acts as if keyed on |

**Self-test** (added to `/vrselftest`). Every panel button gets the same push, wiggle, let-go and side-brush checks as
step 9. Then for the doors:
- **OPEN:** DOOR ENABLE is lit; that side opens; its ZONE LIGHT lights; the other side stays shut.
- **CLOSE:** the warning starts (sound playing) and the doors stay open during it. Then they're told to shut, they shut,
  and the ZONE LIGHT goes out.
- It also takes a picture of the panel from a step in front (`doorpanel.png`). The left CLOSE is held in and the left
  doors are open.

| Train | Result |
|---|---|
| R142 (Route System Update) | all 132 checks pass. The left doors were already open at the start station, so the right side tested a real open. |
| R142A (Pre-2020) | no door panel in its kit yet: all pass |
| R32 Phase II | no vr.xml: all pass |

**To check in the headset:**
- whether the panel is in easy reach from the seat, or needs a step;
- whether 4 mm of travel feels right on these small caps;
- whether the left/right column mapping matches the real R142, and whether the warning then the close is the right
  order and timing;
- whether the lit lamps read clearly.

### 17.13 Step 10b (2026-12-14): conductor mode

Built and self-tested on the desktop; **not yet tried in the headset**. Asked for after step 10:
- the AI drives (it is the train operator, T/O); you are the conductor;
- you stand at the door panel in **car 5** (your choice of car 5 or 6);
- **before each departure** you give the ready signal, **two long buzzes**, and the T/O answers with **two short
  buzzes** (your correction, 2026-12-14; the first build had the T/O buzz first);
- you switch the panel on with the **key**, which starts **on your belt**. The key is from your photos: a flat paddle
  with a hole, a round shank and a square tip turned 45°.

**Starting it:** `OpenBve.exe /vr=1 /vrrole=conductor` (with `/route=` and `/train=`, or pick them in the menu).
`/vrrole=conductor` also turns the AI driver on, the same AI as `/ai=1`. On a train whose vr.xml has no `<Conductor>`,
the log says so and the AI simply drives.

**Car 5's panel.** The R142's car 5 (`1196A`, car index 4) is an A car running reversed. Its cab faces car 6. Its cab
(`3D  cab/Cab.b3d`, the same in every A car) carries the door panel only as a flat painted plate. Its coordinates match
the driver's `CabMain.b3d` panel exactly. So:
- the raised parts of the driver's panel are **copied** into car 5's body, onto that plate:
  - 2630 triangles: rims, caps, lamps, the key switch;
  - the plate itself is left out, so the two don't fight;
  - in memory only, as always: the train's files are untouched.
- The car runs reversed, so the copy is turned round with it (x and z mirrored). That is a half turn, not a mirror
  image, so the labels still read the right way.
- The copy follows the cab's own sway animation.
- Every button and lamp of the driver's panel gets a **twin** on the copy:
  - lifted the same way as in step 10;
  - controls numbered +100;
  - names prefixed "conductor".
- **Door sides swap** in a reversed car. The panel's sides are the cab's sides, and car 5's cab faces backwards, so its
  "left" column works the train's right-side doors. The zone lamps swap the same way.
- vr.xml: one new element, `<Conductor car panel onto min max face plate keyhole buzzerbutton signal controls buzzer buzzerend key>`
  (documented in `VrCabKit.cs`).

**Your post.** You start standing 55 cm in front of the panel, facing it, at standing eye height. Holding the left
stick click takes you back there, instead of to the driver's seat. You can still walk the train.
- The camera anchor in a car without a cab view of its own is a few centimetres off where the walk code measures from.
  It was 14 cm off here. So after moving, the view checks where it actually landed and puts itself right.
- In VR the "look-ahead" cab camera turn is switched off for the conductor. It turns the view towards the track ahead of
  the *first* car, which from car 5 would only swing the world round on every curve. The driver's view is unchanged.

**The key** (`VrKey.cs`; model `Data\VrKit\Common\VaporKey.csv`, made by `vr-dev\tools\make_vapor_key.py`):

| Do | What happens |
|---|---|
| Grip near your right hip | You take the key off the belt |
| Let go anywhere but the keyhole | It goes back on the belt |
| Bring the tip to the keyhole, pointing in, square to it within 25° (any quarter turn) | It slides in, with a click in the hand |
| Twist your wrist a quarter turn, either way | Past 80°: click, panel **on**. Back under 10°: off (since §17.18: three positions, OFF / ON clockwise / CREW anticlockwise) |
| Let go while it's in the lock | It stays, snapped to straight or a quarter turn |
| Grip it, turn back straight, pull | It comes out |

With the panel off, its buttons still push and click but do nothing, and its lamps stay dark. The driver's own panel
(step 10) needs no key, as before.

**Buzzer signals** (`VrConductor.cs`), at each station:
1. You open the doors from the panel. The AI no longer opens or closes doors in conductor mode.
2. You close them: the warning plays, then they shut. The train now waits for you.
3. You give the ready signal: **two long buzzes** on the panel's BUZZER. A buzz held 0.6 s or more is long; presses less
   than 1.5 s apart count as one signal. Like every button on the panel, the BUZZER works **only with the key turned**.
4. The T/O answers with **two short buzzes**, using the train's own `BuzzerStart/End.wav` in car 5's cab, and the AI
   leaves.
5. Any other signal (short buzzes, the wrong count, or buzzing with the doors open) isn't the ready signal: the T/O
   doesn't answer and the train stays.

Until the T/O has answered, the AI keeps the brakes on and power off. Your own buzzer also sounds the train's buzzer at
the front (the secondary horn), as on the driver's panel.

**OBND later (step 16).** The T/O is behind a small hook, so a remote player can take the AI's place without changing
the rest:
- `LocalOperator = false` turns off the AI's hold;
- `SignalSent` gives out each signal the conductor gives (how many buzzes, and whether all were long);
- `OperatorBuzz(n)` plays the remote T/O's buzzes.

No networking is written, and none is to be made here (§17.50).

**Self-test** (`/vrselftest=1 /vrrole=conductor`; it runs only the conductor checks, because the AI has the handle):
- the panel is copied, mirrored, with 10 buttons and 3 lamps;
- you're placed at the post;
- with the key on the belt, CLOSE does nothing and the lamps are dark;
- a fake hand takes the key, brings it to the keyhole and turns it: the panel comes on and the lamps light;
- CLOSE shuts the open side after the warning;
- with the key not turned, the BUZZER doesn't buzz;
- once the doors are shut, the T/O doesn't buzz first: the train waits for the conductor;
- two short buzzes aren't the ready signal: no answer, the train still waits;
- two long buzzes: the T/O answers two short, and the AI leaves the station;
- the key turns back, comes out, and returns to the belt.

Pictures: `conductor-post.png`, `conductor-key-hand.png`, `conductor-key.png`, `conductor-key-close.png`.

| Run | Result |
|---|---|
| R142, conductor mode | all pass (38 checks with §17.14's windows and board) |
| R142, normal (driver) | all 132 pass, as in step 10. The conductor's twins are skipped there. |
| R142A (Pre-2020), R32 Phase II | all pass |
| R32 with `/vrrole=conductor` | no conductor's panel in its kit: reported, not tested |

**To check in the headset:**
- whether the key hangs where your hand finds it (right hip, about 72 cm below your eyes and 20 cm out);
- whether it sits right in the hand. It is held about 3.5 cm ahead of the grip, its flat facing sideways;
- whether inserting at 25° tolerance and turning by wrist roll feel natural;
- whether the post is a comfortable distance from the panel;
- whether 0.6 s for a long buzz and 1.5 s grouping suit you.

**Open questions:**
- should the train wait for ever for the ready signal (as now), or should the T/O prompt after a while?

### 17.14 Step 10b, part 2 (2026-12-14): cab windows, leaning out, zebra boards

Asked after the first conductor build: "pull up or down the windows and poke their head out, and acknowledge the zebra
boards". Built and self-tested on the desktop; **not yet tried in the headset**.

**What the R142 has.** Both cab side walls (`CabWall1.png` right, `CabWall2.png` left) have the window opening painted
see-through (alpha 0), so both are already open holes.
- The right one has a drop sash, `3D  cab/Window.b3d`. `Panel.animated` lowers it 0.665 m (0.35 × 1.9) by the plugin's
  state 102, and in the self-test it starts **down**.
- The left one has no sash.
- Car 5's cab (`Cab.b3d` in the body) has both openings, but no sash at all.

**Windows** (`VrWindow.cs`, vr.xml `<Window part travel control conductor>`):
- In VR the windows are yours:
  - the driver's own sash is taken over: its height now follows your hand, not the plugin key, and it **starts where the
    train had it** (down);
  - a mirror image of it goes in the left-hand opening;
  - with conductor mode, both again in car 5's cab, turned round with the car.
- Grip the sash's top bar and move your hand: it follows, from shut to 0.665 m down, and stays where you let go.
- You feel a tick every 5 cm and a firmer one at each end. It lets go if your hand strays 25 cm sideways.

**Leaning out.** The headset is never stopped, and every car's outside is drawn in VR (D17). So with a window down you
simply lean through the opening and see along the train and the platform (self-test pictures `lean-out.png`,
`conductor-lean-out.png`). Nothing stops your head going through a *shut* window: there's no glass in the model.

**Zebra boards** (the conductor's indication board):
- **On the route.** The CSV/RW route parser now notes every free object whose file name says it is one
  (`conductorsboard`, `conductor board`, `zebra`): its middle and which way it faces (`CurrentRoute.ConductorBoards`,
  `RouteManager2/ConductorBoard.cs`). The A route (207 St–Coney Island) has 135. The nearest sits 80 m back from the
  cab, 2 m off the track, high up, facing the train: where a conductor stands. Lexington has none.
  **VR copies of the two test routes (2026-12-14)**, made with RouteBuilder Studio; the originals are untouched:
  `Railway\Route\2023 IRT Lexington Avenue (4) Woodlawn To Crown Heights VR.csv` (28 boards,
  `Lexington\JayJay\conductorsboard.b3d`) and `NYCT-A 207 St to Coney Island (8 Av EXP) (Via West End) VR.csv`
  (33 more, `8thAve\conductorsboard.b3d`). Each new board's middle is 77.42 m behind the stop marker, beside the
  R142's car-5 conductor window (car 4 from 0: centre 70.33 m back + the post 7.09 m behind that), on the side the
  doors open, 3.6–3.7 m up over the platform edge. Checked in the conductor self-test: at Woodlawn the conductor's eye
  is at track 112.58 m, the board's middle at 112.58 m. The A route keeps its own boards about 91 m back (car 5 of its
  10 x 60 ft trains); Atlantic Av and Stillwell Av had none on the train's track and got one each. The nearest board to
  you when stopped is the one that counts, so both kinds of train work.
  RouteBuilder Studio can name its boards the same way, or add to the list directly.
- **Acknowledging** (`VrZebra.cs`): point at the board with your index finger out (the hand open, finger off the
  trigger). It counts when the line from your eye through your fingertip passes within 8° of the board for a quarter of
  a second, within 25 m. You get a firm click in that hand.
- At a stop with a board within 25 m, if the doors open before it's pointed at, the log says so. Nothing is blocked:
  **decided 2026-12-14, keep it log-only**. The record (`VrZebra.Missed` / `Acknowledged`) may later count against the
  player (a score or penalty, e.g. in OBND).
- It works in either role.

**Self-test** (both roles; stages 80–87):
- each window in that role's cab is gripped, pulled past the bottom (it stops at 0.665 m), let go (it stays down), and
  later pushed back up (it shuts);
- a picture through the open window, and one leaning 28 cm out looking back along the train;
- a test board 2.2 m outside the window: pointing 20° off doesn't count, pointing at it does.

| Run | Result |
|---|---|
| R142 conductor | all pass (38 checks) |
| R142 driver | all pass (142 checks) |
| R142A | all pass (no windows in its kit yet) |
| R32 on the A route | all pass; 135 boards found |

**To check in the headset:**
- whether the top bar is where your hand goes to pull, and whether the sash follows smoothly;
- whether leaning out feels right: a draught of outside sound would help, not built yet;
- whether pointing at the board is easy.

### 17.15 Step 11 (2026-12-14): the R142's TOD and the door panel on the other NTT trains

**Decided:** the other NTTs get the **R142's own TOD system** (its pages, touch zones and plugin), not one of ours.
The **R160B is dropped** for now: it has only a 2D panel (and the R160 Tony Mod no 3D cab at all). The **R211A**
takes its place.

**What the trains have** (looked at, nothing run):

| Train | TOD in the cab | Door panel | Own plugin |
|---|---|---|---|
| R142A (Pre-2020) | photo (`3Dcab/PanelTOD.png`, lit by `PanelTODON.png`) | photo on the right wall (`WallR.png`) under a thin plate with only the key switch modelled | none |
| R142A by Apex | the same photo | the same photo, nothing modelled | OS_ATS (`OS_Ats1.dll`) |
| R211A | middle of three screens: a photo of an operating screen (`New cab/Cab.b3d`, `ScreenMid.png`) | a box on the right wall whose face is a photo (`YourStuff.png`), in two planes: the top half faces into the cab, the bottom half is turned towards the driver | OS_ATS |

**How it works** (`VrTod.cs`, `<Tod>` in vr.xml; all in memory, nothing in any train folder is written):
- **Pages:** the TOD section of the R142's `Panel.animated` (from its "TOD OPERATION" heading to the end, 1859 parts,
  including the program's `Assembly.animated`) is written to `UserData\Settings\VrTod\` with its paths pointing back
  into the R142's folder, loaded, and attached to the cab.
- **Fitting:** `from` = the R142's screen corners, `to` = this cab's (bottom-left; bottom-right; top-left). Everything
  is moved, turned and stretched corner to corner (unstretched through the screen), then lifted 2 mm towards the driver.
- **Touch zones:** the R142's `Panel.animated.xml` (48 zones on 7 screens) made the way OpenBVE's panel parser makes
  them, in the cab's screens 1..7, moved the same way. Their GPU buffers are made at once (the desktop's mouse-picking
  pass draws them; without that it crashed). The R142's touch sounds are left out (their numbers are the R142's sound.cfg).
- **Plugin:** with `plugin=`, the R142's `BVEC_ATS.dll` is loaded **from the R142's folder, with that folder as its train
  folder**, in place of the train's own ats.cfg plugin (in `Loading.cs`, before the train's own). So it finds its
  programs, train sets and announcements where they are and writes its `error.log` there, as when the R142 runs, and
  never into the other train's folder. **Only in VR** (`/vr` or `/vrselftest`); on the desktop the trains keep their own.
  The plugin picks its class from its folder's name, so it runs as an **R142**: the programs are the R142's
  (lines 1–6). On the **R211A** (B Division) that is wrong until B Division programs exist (§3.3).
- A side effect: the **R142A by Apex no longer hangs on quitting** in VR (it was its OS_ATS, which doesn't run now).

**Door panel on a painted wall** (`VrCabLift.Paint`): where `<Button from at>` finds no modelled triangles within the
radius, the wall triangle the push line meets gives the picture: a disc with that texture and mapping, 4 mm proud of
the wall with a short wall of its own (the sleeve, which stretches as it's pushed in; travel 3 mm), or for a lamp a lens
1.2 mm proud, lit as before. The button positions came from the photo (`WallR.png`, `YourStuff.png`) mapped through
the cab model; each button pushes along its own plane's normal. The R211A's warning is its own `STAND CLEAR.wav`.
Its positions are in the cab model's own frame (`New cab/cab.b3d`, which the panel places at z + 9.2).

The lifter now always makes drawing buffers for a part it copied to work on, even when nothing ends up taken out of it
(without that, the R211A's first try crashed in the renderer).

The self-test's door checks start from shut doors: a route can start with doors open at its first station (the A
route at 207 St does, on the right), so they are shut first, the train's own way, and that is logged.

**Windows:** `<Window other=...>` uses the cab's own sash on the other side (the Apex has both) instead of a mirror image.
The R142As' sashes drop 0.56 m (0.35 × 1.6).

**Self-test results:**

| Run | Result |
|---|---|
| R142A (Pre-2020), Lexington | all pass: TOD 48 zones on 7 screens hit, press/cancel/tap; door panel (open, close with warning, lamps); 2 windows |
| R142A by Apex, Lexington | all pass (134 checks); quits normally now |
| R211A, A route | TOD and door panel all pass (105 checks); **walking fails**: stops 1 m before the end of car 0 (its cars are 15.54 m in `extensions.cfg` but the body is longer, so the cars overlap). Not part of step 11 |
| R142 driver / conductor, R32 (regression) | all pass (142 / 38 / 21 checks) |

Pictures: `tod.png`, `tod-in-cab.png`, `doorpanel.png` in `UserData\Settings\VrSelfTest\`.

**Not done yet:**
- the R211A's windows;
- conductor mode on the R142As (needs their car-5 plate measured);
- B Division programs, so the R211A's TOD lists its own lines.

**To check in the headset:** that the TOD reads well where it sits on each cab, that tapping it feels the same as on
the R142, and that the painted door buttons feel like buttons.

**TOD sounds (2026-12-14, your request "pull the sounds from the R142 and make it work with all tod").** The TOD plugin
plays two kinds of sound through OpenBVE, by number from the train's `sound.cfg` `[ATS]` list: **0** the selection beep
on every key, and **1–18** the Special Automatic Messages. (Station announcements it plays itself, from the R142's folder,
so they already worked.) The other trains have no such list, so on them the messages were silent. Now:
- where the R142's plugin is brought in (`<Tod plugin>`), the R142's whole `[ATS]` list is loaded in place of the train's own;
- the beep (`beep="Sounds/TOD/SelectionBeep.flac"`): the R142's own `sound.cfg` has that line commented out, so the R142 had
  no beep either. In VR every TOD has it now, the R142 included (`<TodSounds beep>` in its kit). Only in memory.
- Self-test: the 18 messages and the beep are there, and a tap on the TOD plays the beep, on all four TOD trains.

### 17.16 Step 12 (2026-12-14): the SMEE cabs' controls

**Which trains.** Only the three R32 sets (1989-1994 and 1994-1996 Phase II, 2007-2010 Phase I) and the R62a Lenox set have
3D cabs; the R42, R46, R62A Westchester and R68 have 2D panels only and stay out (§17.7). Their handles were already done in
step 6.

**What was there to use** (found in the cab models and their pictures):

| Cab | Horn | Panel |
|---|---|---|
| R32 (all three) | a **pull cord** hanging from a valve over the windscreen (`HornCord.png`) | left wall, a photo (`ControlPanel.png`): BUZZER, RESET, CAB LIGHT and ENERGY CONS. toggles, MAIN LIGHT ON/OFF, HVAC ON/OFF; also a WIPER knob and the Luminator sign dial |
| R62a Lenox | a **modelled button** on the desk top (`Horn.png`) | left wall, a photo on a face turned towards the driver (`ControlPanel1.png`): BUZZER, RESET, AIR COMFORT ON/OFF, MAIN LIGHTING ON/OFF, END DOOR LIGHT / ENRCON / CAB LIGHT toggles, WIPER knob |

**Built:**
- **Pull cord** (`VrCord.cs`, `<Cord from texture travel action>`): what of the cab model is drawn with the cord's picture is
  lifted out as its own part (`VrCabLift.CutTexture`). Take hold of its lowest 3 cm with the grip and pull it down (up to
  35 mm): the horn blows while it is more than half way down (and stops below a third), and the cord springs back up when you
  let go. A hand on a handle can't take it too.
- **Horn button** (R62a): lifted out of the desk like the R142's, pushed down.
- **Panel buttons** (painted caps, step 11's way): BUZZER signals the conductor (the train's buzzer, held while pushed);
  RESET, MAIN LIGHT/LIGHTING ON/OFF, HVAC / AIR COMFORT ON/OFF push in but do nothing yet (the sim has no such controls).
  The toggles, wiper and Luminator dial are left as they are.
- **Grip poses:** the reverser key is now pinched between thumb and index; the master controller and brake handle are held
  in the fist as before.
- Fixes found on the way: models brought into a cab with `[include]` now carry their file name (the R32 cab is one), so a
  kit can name them; and my model reader now applies B3D `Translate`/`Rotate`/`Scale` (the R32 cab moves its meshes).

**Self-test results** (new: the panel buttons, the cord pulled to its stop with the horn blowing, let go and springing back
with the horn stopping, and each handle's grip; pictures `panel.png`, `horncord.png`):

| Run | Result |
|---|---|
| R32 1989-1994, 1994-1996, Phase I (A route) | all pass (72 checks each) |
| R62a Lenox (Lexington) | all pass (78 checks) |
| R142, R142A Pre-2020 (regression) | all pass (144 / 137) |

**To check in the headset:** whether the cord's handle is where your hand reaches for it and the pull feels right (35 mm);
whether the pinch on the reverser key looks right; whether the panels' caps feel like buttons.

### 17.17 After the first full headset test (2026-12-14): one body, 72 fps, the driver's door key

Your test on the R142 (Lexington): the mechanics worked, but (1) the cab and the car body were two things and fought
where they meet (z-fighting in the cab, "nauseating"); (2) the frame rate fell well below 72 (the log: about 25 fps,
every frame missed, about 21 ms CPU and 15 ms GPU a frame, about 5,900 draw calls); (3) the doors opened without the
Vapor key. Conductor mode was not tested.

**One body (`VrOneBody.cs`).** In VR the car body (its exterior model, shown so you can walk the train) is drawn round the
cab, and train makers build both to meet: the R142's body has its own copy of the cab (`Body/3D cab/Cab.b3d`) on top of
the 3D cab (`3D cab/CabMain.b3d`), 74 m² of it within 3 mm. Two surfaces that close in one depth buffer flicker. When
the cab is loaded, every body triangle is measured against the cab's surfaces (a 5 cm grid; samples every 2 cm; a sample
counts when a cab surface lies within 1 cm and faces the same way, or either way if one is two-sided). A body triangle
fully on the cab is dropped, one partly on it is cut into pieces down to 1 cm and only the uncovered pieces kept. The
change is to this run's copies in memory (each car's body gets its own), never to the train's files. The cab wins
because it's the one with the detail and the controls. On the R142: 596 m² of body taken (40,955 triangles, 155 cut;
whole parts that were only the hidden cab copy are left empty), about 3 s at loading, and the self-test's check finds
0.005 m² of the body still on the cab (passes below 0.05 m²).

**72 fps.** Two causes, both fixed:
- every car's body was drawn, all ten, in both eyes, though most were behind walls: now only your car and two either side
  (`VrRenderer.NearCars`; all of them while your head is out of a window, where you can see down the train);
- nothing was left out for being outside the view: now each object's bounding sphere is tested against the union of both
  eyes' views before the eyes are drawn (`NewRenderer.VrCull`).
- On the R142 at the driver's seat (desktop picture size, both eyes): 5,844 draw calls → 654, CPU 22–30 ms → about 3 ms,
  GPU 16–24 ms → about 1–1.5 ms, the train's own update 7.5–8.9 ms → about 2.8 ms. Walking in the first car: 1,122 calls,
  about 4.5 ms CPU. The headset's pictures are bigger, so its GPU time is more; this leaves room for it.
- The cab kit (and so the one-body cut) now loads at the end of loading, not on the first VR frame, so there is no pause
  in the headset.

**The view no longer swings on curves.** OpenBVE starts a 3D cab in "look ahead" mode, which turns the view into curves.
In VR your head is the view, so that turn is taken out in driver mode too (it was only taken out for the conductor).

**The driver's door key.** vr.xml `<Doors keyhole="x,y,z" keypart="..." keyin="..." key="...">` puts a keyhole on the
driver's door panel: the Vapor key (§17.13's) hangs on your belt in driver mode too, and the panel's buttons within 20 cm
of the keyhole (`keyreach`) do nothing until it's in and turned a quarter turn. Kits: R142 (the panel's own key switch),
R142A Pre-2020 and the Apex R142A (the modelled key switch on the panel plate), R211A (the key switch box on the photo
panel; reach 30 cm, the panel is taller). The SMEE cabs have no door panel. Conductor mode is as before (its own key).

A triangle stays whole only if under 2% of it *and* under 10 cm² lies on the cab: the R62a's passenger floor is one 17 m²
triangle with a sliver under the cab floor, which the 2% rule alone left in place.

**Self-test results** (new checks: body still on the cab under 0.05 m²; the key: OPEN dead without it, off the belt, into
the keyhole, a quarter turn, then the panel's buttons as before; perf with everything drawn and as now; pictures
`doorpanel-key.png`, `cab-back-nocull.png`):

| Train (route) | Result | Body left on the cab | At the driver's seat now (both eyes, 960×600) |
|---|---|---|---|
| R142 (Lexington) | all pass | 0.005 m² | 654 draw calls, 2.9 ms CPU, 1.7 ms GPU (was 5,848, 17 ms, 13 ms) |
| R142A Pre-2020 (Lexington) | all pass | 0.006 m² | 628 calls, 2.2 ms CPU, 2.0 ms GPU (was 4,902) |
| Apex R142A (Lexington) | all pass | 0.011 m² | 662 calls, 2.3 ms CPU, 2.0 ms GPU (was 5,256) |
| R211A (A route) | 1 fail: walking back (known, §17.15: its cars overlap) | 0.038 m² | 550 calls, 1.5 ms CPU |
| R32 1989-1994, 1994-1996, Phase I (A route) | all pass | 0.003–0.009 m² | 536–548 calls, 1.0–1.3 ms CPU |
| R62a Lenox (Lexington) | all pass (after the 10 cm² rule) | 0.000 m² | 826 calls, 2.4 ms CPU |

**To check in the headset:** the frame rate (the log's frame-time line; aim: no missed frames), any flicker left where the
cab meets the body, the key on your belt and in the panel, the view no longer turning on curves, and conductor mode.

### 17.18 Second headset test (2026-12-14): the z-fighting fix at launch, a new key, the pinch, three positions

Your test: the z-fighting was still there; the key model was "hideous"; the key should be held between the pointing
finger and the thumb, like a key; and the switch has three positions it snaps into and stays in (your list: OFF/neutral
in the centre, the only position the key goes in or out; ON, the panel works the doors; CREW, single-door access).

**Why the cut missed at launch.** It ran at the end of loading, before the first simulation step, when the car's "up" is
still zero: the game places every model flat until then, and the cut saw no triangles at all ("nothing of the car body
lies on the cab"). The self-test loaded the kit later, after its first frames, so it passed. Now the car's up is taken
from the track under the axles first (as the first step does), the cut retries on the first VR frame if it still sees
nothing, and the self-test loads the kit at the same moment as a real launch (so it would have caught this). R142: 596 m²
cut at load, 0.004 m² left.

**Your run's frame rate** (before this fix): most 10-second windows 71.x fps (0–5 frames missed); dips to 53–68 fps,
two of them when the headset paused the session (taken off, or the Quest menu). CPU about 7 ms, GPU about 3.7 ms a
frame on average; the slow frames are ones that run up against the 13.9 ms budget (5–7 ms before the eyes, about 5 ms an
eye), not one cause. Draw calls 800–1,200 in the headset.

**The key** (`vr-dev/tools/vapor_key_blender.py` builds it in Blender 5.3, saves `vr-dev/blender/VaporKey.blend` and
writes `Data/VrKit/Common/VaporKey.csv`; previews `vr-dev/blender/VaporKey*.png`). From your photo of the WESI-CODE key:
a flat bow 51 × 28 × 3.5 mm, square with rounded corners at one end and a blunt point at the other, a hole near the
top, "WESI-CODE" raised on both faces (reading the right way round in the game, whose space is mirrored from Blender's);
a round collar full width into the bow, rounded at its foot, with a ring and a groove; a short neck; and a square
socket with a diamond hole. 2,200 triangles. The bow moved 3 mm closer to the tip (shorter collar, as the photo).

**The pinch** (`VrHands.KeyPinch`, `KeyPinchAt`, `GripForKeyPinch`). The hand's thumb used to have only "on the
controller" and "thumbs up". For the key, the index is bent (0.85), the other fingers tucked in, and the thumb's four
angles are found by a small search on the hand model when it loads: its pad 19 mm from the side of the bent index's
middle bone (a finger, the 3.5 mm bow and a thumb). The key goes between them: its flat across the pinch, its shank
out along the thumb. While it's in the lock and you hold it, your hand is drawn on the key and turns with it. Self-test
picture `key-in-hand-close.png`.

**Three positions** (`VrKey.Switch`). The key snaps as you turn your wrist (a click each, a few degrees of give round each
position) and stays where you leave it:

| Position | Turn, looking into the keyhole | The panel |
|---|---|---|
| OFF | centre | dead; the only position the key goes in or comes out |
| ON | a quarter turn clockwise | works the whole train's doors |
| CREW | a quarter turn anticlockwise | works only its own car's doors (your pick: single-door access for the crew at terminals and layups) |

The self-test checks: ON is clockwise by the game's own camera; a small turn stays at OFF; past halfway it snaps to CREW;
at CREW the left OPEN opens only the cab car's left doors; let go, it stays; turned on round through OFF, it snaps to
ON (the wrist is followed frame by frame, so a turn of more than half a circle in one grip doesn't wrap round).

### 17.19 Third headset test (2026-12-14): turning, the other side's panel, the key in either hand, clicks, screen taps

Your test: z-fighting gone, the key's three positions worked. Asked for: turning your head with the right stick's
left/right; a door panel on the other side of the cab, for platforms on that side; a skill that makes a 3D panel with
clickable buttons from any panel's picture; the key held as your own hand would hold it, at either side, with either
hand, from either hip; a click on every button press; and any other fixes.

**Turning** (`VrRenderer.TurnView`). The right stick's left/right turns the view about your head: a 30-degree snap per
push (a tick in the hand), released to re-arm. `snapTurn=` in `UserData\Settings\vr.cfg` sets the step; 0 makes it a
smooth turn (90 degrees a second). It moves the seat's turn (refYaw) and the seat point, so your head stays where it
is in the cab; hands, the key and the belt all follow. Holding the master controller, that hand's stick still works the
reverser, as before. Re-centring (sitting down, conductor's post) starts straight again.

**The other side's door panel.** The R142's cab has the door panel on its left wall too, but only as a photo
(`3D  cab/MDC.png`) on a flat box. A 3D one is built from that photo by `vr-dev/tools/panel_from_photo/build.py`
(spec `specs/R142-left-door-panel.json`) into the kit (`LeftDoorPanel.csv` + the photo), 4 mm in front of the box:
chrome bezel tubes with the caps sunk in them, textured from the photo; lamp lenses; the lock barrel; screws. It lines
up with the right-hand panel (every item within 4 mm of the same height). In vr.xml it's an `<Attach>`, its `<Button>`
and `<Lamp>` lines lifted from it as from any cab part, and a new `<DoorPanel keyhole= keypart= keyin=>`: the cab now
has several keyholes (`VrDoorPanel.Locks`). A keyed button belongs to the nearest keyhole on its part
(`ButtonDef.Lock`), and works only with the key turned in that keyhole (`VrKey.OnAt`). Same layout as the right
panel: looking at it, the left column works the left doors. The R142A, Apex and R211A have no left panel yet.

**The skill** (`~/.claude/skills/panel-from-photo/SKILL.md`): the steps to make such a panel from any picture:
`find_texture.py` finds where a picture sits in a cab model (its frame and scale), `grid.py` grids the photo to read
the items' pixels, the spec, `build.py --overlay` to check the picks, `build.py` for the model and the vr.xml lines,
and the self-test's pictures to check it reads the right way round. Its pitfalls are the ones met here: the side a
photo reads from is up x right in a cab model; a cap must be the deepest thing inside its cut (hence the bezel tubes);
models stretch photos (build with one scale and fill the plate).

**The key, either hand, either hip** (`VrKey`). It starts on the right hip. Grip it with either hand; grip it with the
other hand to pass it over; let go away from a keyhole and it clips on at the hip nearer your hand. Each hand pinches
it its own way (the left a mirror image). In a lock, the hand drawn on the key puts its thumb on whichever face of the
bow turns the drawn hand nearest to how your real hand is turned when you take hold, so a right hand on the right
wall looks like your right hand, and the same on the left.

**Clicks.** Every button clicks as it goes in, and a lighter click as it springs back, from where it is in the cab:
`Data/VrKit/Common/ButtonPress.wav` and `ButtonRelease.wav`, synthesised by `vr-dev/tools/make_button_clicks.py`
(no recordings to licence). The pitch varies a little each press. The key clacks (the press, deeper) going in and at
each position.

**Screen taps froze the game** (found in your log). Tapping a cab screen to change it ran the game's own
`ChangeCarSection(forceChange)` (as its mouse code does), which hides and re-shows every object of the cab and sets up
every state of each again: 250 ms frames, managed memory 2.8 to 4.7 GB in ten seconds, and once a 2.9-second stall. In
VR a screen change now hides the old screen's objects and shows the new one's (`VrCabTouch.SwitchScreen`): 0.5 ms, no
garbage collections (logged as "screen 0 to 3 in 0.52 ms").

**Your run's frame rate** (before these fixes): after the first two minutes (the Link connection settling: frames
waiting a whole extra refresh on the headset), mostly 71.x fps; the dips were the screen taps above.

**After trying it (same day)**: the left panel's buttons didn't work. Each lifted cap was a part named
"vr-lift:" + the button's name, and buttons find their cap by that name: the left panel's "left OPEN", "SHUTTLE" ...
found the right panel's caps, so they answered on the other wall (the log showed a right-panel press firing both). Caps
are now named with their control number too (`VrCabLift.LiftName`), and the self-test checks no two buttons share a
place. The key's positions now match the lock's three dots (RUN, ON, TERM, 45 degrees apart; `VrKey.Step`): OFF at
the top dot, ON the right one, CREW the left one; it goes in only at OFF, pointing at the top dot. CLOSE now plays
"Stand clear of the closing doors, please" (the train's own recording: vr.xml `<Doors announce=>`, Charlie's
`Programs/Sounds/Misc/Charlie/DoorsClosing.flac` on the R142, `Sounds/Stand Clear.wav` on the R142A and Apex), then the
chime, then closes. In conductor mode the T/O now goes once the doors have been shut 6 s (`VrConductor.AutoGo`) even
without the two-long-buzz signal (the signal still sends it at once; buzzing holds it): the train had waited for ever
when the key was out and the buzzer dead. Walking speed tops out at 2 m/s (it had been raised to 5 by mistake, with
Y + left stick); the saved setting was put back to 1.25.

**Self-test**: all eight trains and conductor mode pass, but the R211A's known walk-back. New checks: the second
panel's keyhole and keyed buttons; the key turned back to OFF and out of the first panel, carried over, into the
second, ON there (the first off); its left OPEN opens the left doors; every one of its buttons pushed, clicked and
checked like the right panel's (pictures `doorpanel2-close.png`, `doorpanel2-wide.png`).

## 18. Testing without the headset

- **Mouse-and-keyboard fake hands** drive the same code, so I can test and you can try things without the headset on.
- **Unit tests**: handle scanner on the real cabs, notch math, press/release points, walk-area derivation,
  touch-box tests, door panel logic.
- **A fixed-camera frame-time capture** you can rerun after every change.

## 19. Risks

| Risk | Handling |
|---|---|
| Frame rate | Phase 0 measures first; draw distance and render-scale options |
| Other NTT classes need their own car data and sign assets | Per-class asset work (§12 Phase B); plugin already has per-class subclasses |
| B Division has no station database in the tool | Write our own B Division data + program builder (§14) |
| Walk area can't be derived from a cab | `vr.xml` `<WalkArea>` |
| Accidental button presses | Pointing-finger-only rules (§11b) |
| Sickness | Head pose 1:1; sway/bob off; comfort vignette; car-relative position |
| Per-train effort | Kit + patcher; start with four trains |
| Upstream OpenBVE moves on | Keep our changes small and in one module; rebase regularly |

## 20. Facts on your machine

- **PC**: RTX 3060 Ti, 16 GB RAM, Meta Virtual Monitor driver installed. Visual Studio 2022 and .NET Framework
  4.8 targeting pack present.
- **Trains** in `Desktop\OpenBVE\Train`: R32 Phase I/II (3 copies), R42, R46, R62A, R68 (SMEE;
  `Handle 0` = two handles for R32/R42/R62A, **R46 and R68 = one handle** per you. **Your R68's `train.dat`
  says `Handle 0` (two handles) though the real car has one, so the train file doesn't match the real cab.**
  **Decision (your call): train files stay exactly as they are**, so the R68 keeps `Handle 0` and every
  power and brake setting as it was. The VR layer presents the R68's one physical handle and maps it onto the sim's
  separate power and brake notches (one hand, both axes), declared in `vr.xml`; nothing in the train changes.), R142 (+ Route System Update, Jerome set), R142A (2), R160 Siemens (2), R211A.
  Only the **R142 Route System Update** uses touch zones.
- **Source**: `ref/openbve-src` (shallow clone, commit `5de4eb4`, 2026-12-10). **OBND source not on this machine.**

## 21. Open questions

1. **SMEE brake handle**: how many positions, and what does each do (release, service range, emergency)? Which
   of your SMEE trains has the most accurate cab model?
2. **SMEE deadman**: is it a handle, a pedal or a switch? (Hand placement is settled: R32 has MC on the left, BC
   on the right. Do the R42 and R62A match? R46 and R68 have one handle, so it doesn't apply.)
3. **TOD functions**: besides the R142's existing screens, what must be added? (Door status by car, faults,
   trip info, brightness, etc.)
4. **Sit button**: which button toggles sit/stand? (My suggestion: left thumbstick click.)
5. **Door panel layout** of each NTT class (photo or list).
6. **OBND source and permission** to change it? If not, we build on upstream and port.
7. **B Division**: which lettered lines first, and do you have the source for station distances (or do we
   measure them from your routes)?
8. **Which train first**: I'd start the spike on the **R142 Route System Update** (has a TOD) and use the
   **R62A or R42** for the two-handed SMEE test.

### 17.20 The start menu in the headset (2026-12-14)

Asked for after the 3rd headset test: a menu that asks for the train, the route and driver or conductor, in the
headset. `OpenBve.exe /vr=1` with no `/route` or `/train` (or with `/vrmenu=1`; `bin_release\Start OpenBVE VR.bat`
does it) starts the headset before anything loads and shows a panel 1.5 m in front of you (`VrMenu`):
- three columns: the trains (VR-ready ones first, tagged "VR", or "VR + conductor" when the kit has a conductor's
  panel), the routes (.csv and .rw of the route folder and its subfolders), and Driver / Conductor (Conductor only for a
  train with a conductor's panel), with Start and Quit;
- point with either controller (a laser from the fist) and pull the trigger to choose; the stick scrolls the list
  you point at, or the arrows; either grip puts the panel back in front of you;
- Start loads the game; the panel then shows what is loading with a bar, until the cab appears (the same session goes
  on into the game). With no headset, the desktop's own menu comes up instead.
The last choices and the folders are kept in `UserData\Settings\vrmenu.cfg` (also written by a command-line start, so
the menu opens on the last train and route). The panel is drawn with System.Drawing and shown as a textured quad with a
small shader of the menu's own; GL state the game's renderer caches is put back each frame. `/vrmenupreview=file.png`
writes the panel's picture and quits (to check the layout without a headset).

### 17.21 After the menu's first run (2026-12-14): the laser, two conductor's panels, half-train doors, frame rate

Asked for after starting conductor mode from the menu (R142, Lexington):
- **The menu's laser** now uses the controller's aim pose (OpenXR `/input/aim/pose`: the pointing ray the Quest's
  own menus use) instead of the grip pose turned by a guess; the guess stays as a fall-back when no aim pose comes.
- **Two conductor's panels.** `<Conductor>` in vr.xml takes `<Panel>` children: the R142's right panel (from CabMain)
  and its left panel (LeftDoorPanel.csv, an `<Attach>`ed object, copied once it is in the cab, before its buttons are
  lifted out). Each panel works the doors on its own wall's side of the train. The key turns in either panel's
  keyhole (one key, one panel at a time).
- **Each column works the cars on its side of you.** Facing a panel, its left column (OPEN, CLOSE, PARTIAL) works the
  cars to your left, its right column the cars to your right. In the R142, facing the right wall, that means the right
  column works the cars toward the front. The conductor's own car opens with either column and shuts with whichever
  CLOSE comes last. CLOSE plays the announcement and warning for its half only; zone lamps light per half
  (`zone:side:half:car`). In driver mode the panels work as before: left column for the left doors.
- **PARTIAL CLOSE** (controls 15/16, 55/56 on the R142) shuts one leaf of each doorway it reaches. The train still
  counts its doors as open. OPEN opens the leaf again, and CLOSE shuts the rest. The game finds a car's leaves by
  trying its door animations with the doors open and shut, and moves the "plus" leaf at the train's own door speed.
  For this, each car's door animation now follows that car's own doors (`CarBase.VrOwnDoors`): the R142's
  `leftdoors`/`rightdoors` otherwise mean "any car's".
- **Conductor mode doesn't draw the driver's cab**; the front car shows its body like the others, and every car is
  shown (you look down the train from the post).
- **Frame rate.** The R142 spends most of a frame updating its cars' animated parts: about 2,000 a car (strip-map
  dots, signs, lights), about 0.35 µs each, so ~7 ms for 10 cars on the main thread. Now only the car you are in has
  them, plus the next one when you are within 6 m of that end. The others keep their body, doors, windows, and
  anything that moves or shows outside (door lights, numbers). Hiding many parts at once is also cheaper: the renderer
  takes them out of its lists in one pass a frame instead of four list scans each. At the post the train update went
  from about 10.4 ms to 5.5 ms (13,400 parts down to 5,700), and drawing both eyes takes about 3 ms of CPU. From the
  driver's seat: 3.2 ms, 4,300 parts.
- Self-test: both panels made, no cab drawn, zone lamps per half, PARTIAL CLOSE for the cars behind (one leaf in each
  car behind, none ahead), OPEN after it, CLOSE behind then CLOSE ahead (the far half shuts, then all). All pass on
  the R142 (driver and conductor), R142A, Apex R142A, R62a and R32 (A line).
- Conductor's boards on the VR route copies (checked 2026-12-15): the self-test now checks, at the first stop, the
  route's own board (until then it only pointed at a test board it put up itself). On Lexington VR (Woodlawn) and the A
  VR (207 St) the board is 0.0 m along the car from the conductor's eye. It is 1.4 m out and 1.4–1.5 m up: it hangs
  over the platform edge at roof height, above the gap at car 5's cab end. The board is found at the stop, and pointing
  at it counts. The test now keys the panel on the open doors' wall (the A starts with right-side doors).

### 17.22 After the first full headset run (2026-12-15): fixed door groups, the buzzer, the full-screen crash, frame rate

From a 20-minute conductor run on Lexington VR (R142):
- **Door groups are fixed, not "your left/right".** The owner: "the left most buttons open cars 1-5 and the right most
  buttons open cars 6-10". Each panel works the doors on its own wall's side of the train. On either panel, its left
  column (as you face it) works cars 1–5 (up to and including the conductor's car 5), and its right column works
  cars 6–10. This replaces §17.21's "the cars on your side of you". `TwinPlace.Doors` takes the column from the button's
  place across the panel; `VrDoorPanel.InScope` is `i <= car` for the left column and `i > car` for the right. The
  conductor's car no longer opens from both columns.
- **The T/O answers any two buzzes.** In the headset two short buzzes were taken as "not the signal" (the rule wanted
  long ones), so the T/O never buzzed back and left on the 6 s auto-go. Now two buzzes of any length, less than 1.5 s
  apart, once all doors are shut, are the ready signal; one buzz isn't.
- **Full-screen crash in the menu.** Going full screen before the loading screen was set up popped an empty matrix
  stack (`BaseRenderer.PopMatrix`); an empty stack is now left alone.
- **Frame rate.** The headset dropped to 36–45 fps at about 3,000 draw calls (head out, looking down the El) and held
  72 at about 900. The cuts, measured head out looking to the front at Woodlawn (desktop 960×600, both eyes):
  - Uniforms that haven't changed since the last face aren't sent again (model-view, texture matrix, material colours,
    shininess, flags, opacity): both eyes 9.9 ms → about 11.4–12.4 ms without, in one A/B run.
  - Scenery wholly farther than 350 m isn't drawn in the headset (`vr.cfg` `farScenery=`, 0 = the game's viewing
    distance). Route faces drawn: 1,858 → 1,399; down an El, hundreds of tie and trestle blocks 300–600 m off were a
    draw call each per eye. Draw calls 3,044 → 2,800.
  - Far cars lose their furniture: seats, poles and partitions (`VrDetail` 3: inside the body, smaller than most of the
    car) are left out of cars two or more away from you; floor, ceiling and walls stay, so a far car still looks like a
    car through its windows. Small parts (signs, strip maps) stay as before (only the car you're in and the next one).
  - The train update: of the R142's ~18,500 parts a frame, ~13,000 were looked at every frame only to be left out
    again. Each car now keeps its list of parts to update per detail level and redoes it only when its detail changes.
    Parts switched off (a sign or light in a state not shown: 4,800 of the 5,400 updated) in cars you're not in check
    their state every 8th frame, in turn. Train update 4.5–5.3 ms → 3.3–3.6 ms.
  - A still texture already on the card isn't looked up again for each draw (`BaseRenderer.TextureReady`; it only
    marks it used, as the texture manager does). Too small to see in the noise.
  - Tried and dropped: Intermediate transparency instead of Smooth (no change: the ties are solid; the cost is that
    every route object is its own mesh, so faces can't be instanced), and skipping still parts' matrices (only one
    R142 part has no functions).
  Measurements were noisy (OBS, Chrome and Discord running): the same view varied ~20% between runs.
- **What's left for frame rate**: drawing is CPU-bound at ~1.8 µs a draw, done twice (once per eye). The two big
  levers are drawing both eyes in one call (instanced stereo) and merging the route's static objects by texture within
  a block. Both are larger changes.
- Self-test: all pass on Lexington VR and A VR (conductor), and the R142, R142A, Apex R142A and R62a (Lexington) and
  R32 (A) as drivers.

### 17.23 Every major headset (2026-12-15)

The owner: "i wanna add compatibility with all major vr headsets". The VR layer was already plain OpenXR, but it bound
only Meta Touch controllers and needed a runtime that takes OpenGL. Now:
- **Controllers.** `VrInput` suggests bindings for Meta Touch, Valve Index, HTC Vive wands, Windows Mixed Reality,
  Samsung Odyssey, HP Reverb G2, Vive Cosmos, Vive Focus 3, Pico 4 and the core simple controller. The controller
  extensions (`XR_EXT_hp_mixed_reality_controller`, `XR_EXT_samsung_odyssey_controller`,
  `XR_HTC_vive_cosmos_controller_interaction`, `XR_HTC_vive_focus3_controller_interaction`,
  `XR_BD_controller_interaction`) are enabled when the runtime has them. A profile the runtime refuses is logged and
  skipped; it fails only when none are taken. The game's actions are the same everywhere; controllers without A/B/X/Y
  use the menu button (Vive: left menu = Y, right menu = A) or trackpad click (WMR: trackpad click = A/X, menu = Y),
  and Vive's trackpad is the stick.
- **Graphics.** Runtimes that don't take OpenGL (Windows Mixed Reality's own, Virtual Desktop's VDXR) get the eyes
  through Direct3D 11 (`D3D11Bridge`): a D3D11 device on the adapter the runtime names (by LUID), one D3D texture per
  eye shared with OpenGL (`WGL_NV_DX_interop2`), a flipped blit into it (OpenGL rows run bottom-up), then
  `CopyResource` into the swapchain image. The eyes are drawn in plain RGBA8 and the swapchain is `_SRGB`, so the
  bytes are read as sRGB, as with OpenGL. `vr.cfg graphics=auto|opengl|d3d11` (`/vrgraphics=` for one run) picks; auto
  takes OpenGL when offered. The self-test checks the bridge without a headset (a red-top, blue-bottom picture must
  reach Direct3D's first row as red); it passes on the RTX 3060 Ti.
- **Canted displays** (Pimax): the view used to leave out what neither eye sees is the left eye's, widened by the
  right eye's four corner rays turned into the left eye's frame (before, the two FOVs were combined as if parallel).
- **Frame rate** follows the runtime (xrWaitFrame); the menu's stick timing now uses the headset's frame period
  instead of 1/72 s. The log names the headset (`xrGetSystemProperties`), the runtime and how the eyes are handed over.
- Docs: INSTALL.md has a headset/runtime table, per-runtime setup, a button table per controller and troubleshooting;
  the installer names the active runtime (Meta Quest Link, SteamVR, WMR, VDXR, ...) and its text is no longer
  Quest-only. INSTALL.md's conductor text was brought up to date with §17.22 (fixed door groups, two buzzes).
- **Tried on the Quest 2 (2026-12-15):** both paths start, show the game and take the Touch controllers (5 controller
  types bound; both hands on `oculus/touch_controller`). OpenGL: 71.3 fps at 72 Hz, GPU 3.3 ms. Direct3D 11
  (`/vrgraphics=d3d11`): 70.6 fps, GPU 11.1 ms. The hand-over costs GPU time, since the interop lock waits for OpenGL
  to finish, so auto keeps OpenGL wherever the runtime offers it. Key, keyhole, horn and snap turn worked on the D3D path.
- **Not tested on other headsets yet** (only a Quest 2 here). Hand tracking is not supported.

### 17.24 R32 cab clean-up and the reverser key (2026-12-15)

The owner, after driving the 2007-2010 R32 Phase I on the A: "there are two break handles in the cab, the 2d train
operator is in the cab ... the master controller leaves some pieces when the reverser is set to forward. also i want
to be able to move the reverser from the reverser key."
- **Two brake handles, master controller pieces.** The car body (`Cars/3460 D.animated`) has a cab of its own for the
  outside view: a fixed brake handle at x 1.10 (the 3D cab's moving one is at 1.18) and an `mc.b3d` with the master
  controller handle and key built in at one position. One-body (§17.17) only takes out body surfaces that lie on the
  cab's, so those copies stayed. Now a body part under 1.2 m across that lies wholly within reach of a 3D-cab part
  moving with the power, brake or reverser handle (`VrOneBody.MovingControls`: the part's size + 12 cm round its
  pivot) is a copy of the cab's controls and is taken out whole (R32 Phase I: mc.b3d, bc.b3d, brakehandle.b3d,
  indicator.b3d; R32 Phase II and R62a: MCBlock.b3d, bc.b3d; the NTT trains: none). A first try cut only the triangles
  near the handles, and the owner saw a void where the body's brake stand had been sliced open; bigger parts (the
  body's cab shell) are never cut by this.
- **The operator figure.** The body stands a train operator in the cab (`Driver.b3d`, a flat picture, with a 3D
  `Ace/Ace.b3d` in the same part, picked by `pluginstate[100]`; the R62a has `Driver/Driver.b3d` on `pluginstate[102]`).
  In VR you are the operator: a body part with a state file named Driver, Motorman, Operator or TrainOperator is taken
  out of the driver's car where it lies in the cab (R32 Phase I: 5.37 m²). Other cars keep theirs.
- **The reverser key.** It was taken by the palm within 12 cm of the key's tip, and the palm is behind the fingers, so
  reaching for the key with the fingertips didn't take it (the run's log shows only the master controller taken and
  the reverser flicked with the stick). Now a key is taken by the pinch (thumb and finger, `VrHands.KeyPinchAt`)
  anywhere along it within 5 cm, ahead of the master controller beside it; it turns with the pinch, and the hand is
  drawn pinching the key's bow as it holds the door key: of the four ways (thumb on top or underneath, the hand past
  the key's end or over it), the one nearest the real hand at the grab (the owner saw it drawn backwards when it was
  always thumb on top, past the end). A missed grip near a handle is logged with the distance. The
  stick flick while holding the master controller still works.
- Self-test: "the car body's copies of the moving controls and any operator figure are gone from the cab" (0 m² left),
  "a left hand pinching the reverser key half way along / by its bow takes the reverser", and "a left hand turned
  thumb up/down, past the key's end/over the key is drawn turned the same way". All trains and conductor mode pass,
  but the R211A's known walk-back.

### 17.25 Conductor mode and door panels on every train (2026-12-15)

The owner: "add the conductor capabilities to all other trains and make sure their panels work and windows work
properly." Until now only the R142 had conductor mode, and only the R142 and R142A had door panels.
- **R142A (Pre-2020) and the Apex R142A.** A second (left-wall) door panel, lifted from the cab's own photo
  (`3Dcab/3Dcab.b3d`, CabWall5.png at x -1.1934), with its own keyhole (`<DoorPanel>`); its PARTIAL CLOSE buttons now
  do the partial close (they did nothing). Conductor mode in car 5 (index 4), which runs reversed. The car body's cab
  wall there is one big quad, so the copy couldn't tell by itself that the car is turned: a new `mirror="true|false"`
  on `<Conductor>` says so. The left panel's box first held only two triangles of the wall; it now spans the wall's
  photo face. The conductor's BUZZER twin no longer fires the train's command too: on the R142A that command is its
  "stand clear" recording, so the conductor's signal played it.
- **R211A.** A left door panel built from the photo on the box at the cab's front left corner (CBTC_Box_And_MDC.png,
  bent and turned back towards the cab) by panel_from_photo (spec `specs/R211A-left-door-panel.json`), 5 mm in front
  of it. Conductor mode in car 5. **Windows:** the right-hand sash is a 3D frame built into the cab's wall, so
  `<Window min max>` now lifts what's inside a box out of the part (`VrCabLift.CutBox`) and that becomes the sash
  (0.42 m travel). The left window is only a see-through photo on the leaning wall, narrower (0.41 m against 0.50) and
  0.33 m further forward, so no copy of the sash fits it, and car 5's cab has both windows painted:
  `other="none"` and `conductor="none"` leave those as they are (no glass, so you lean out all the same).
- **R32 (all three sets).** The right panel is a photo on the cab's right wall beside the side window
  (CabWallWindow1.png at x 1.42); caps and lamp are made where they're painted. The left one goes in the car's front
  left corner over the corner seat (blank wall in the model), built from the same photo (spec
  `specs/R32-left-door-panel.json`; the photo is stretched 8% on the wall, so it's resampled first). The buttons aren't
  labelled: read as the R62a's labelled panel, above the key is CLOSE, below it OPEN, the bottom row SIGNAL (buzzer to
  the T/O) and a spare. No door chime (`closedelay="0"`). Conductor mode: car 5 of 8 (3718 A) on Phase I, car 3 of 4
  (3832 A / 3921 A) on Phase II; the car's own cab model carries the same right-wall photo, so the "copy" is that
  wall again.
- **R62a.** The right panel is the train's own, painted on the narrow slanted strip in the cab's back right corner
  (BackPanel.png). The left one is where a full cab has it, on the car's left wall behind the front window, built
  from the full cab's photo (WallSide1.png, used only by FullCab.b3d, which no car loads; spec
  `specs/R62a-left-door-panel.json`). Labelled ZONE LIGHTs, ZONE SWITCH, OPEN, CLOSE, BUZZER. No chime. Conductor in
  car 5 of 10 (1904 B).
- **Two bugs found on the way.** (1) The door key remembered where the hand took hold of it in the world, so once the
  train moved, a lock facing along the train (the R211A's corner box) read the move as a pull and the key came out by
  itself; the grip is now kept relative to the keyhole, which rides with its car. (2) The self-test's fake finger and
  fake hand were fixed in the world while a stopped train shuffles 0.8 mm along the track each frame; on a panel
  facing along the train the button saw the finger move ±0.7 mm (failing the "held back 4 mm" check). Real hands ride
  with the car; the test's now do too (`VrCabButtons.FakeTipCar`, `VrKey.FakeHand.Car`).
- **R62a post and columns.** The post is in car 6 (1903 B): every R62a car has its cab at its front, so car 6's is
  the one between cars 5 and 6, the middle of the train (car 5's was 14 m off the boards). Its key switches sit over
  the right-hand column, so splitting the columns at the keyhole put both on one side; `middle=` on `<Conductor>` and
  `<Panel>` gives the line between the columns.
- **The 6 and the Franklin Ave Shuttle.** VR copies of both routes, with zebra boards at the conductor's window, were
  made in RouteBuilder in their own session (the 6 for the R142A's post in car 5, 77.42 m back; the shuttle for the
  4-car R32's in car 3's front cab, 37.9 m back). On the 6 the starter past Pelham Bay Park (6199 m) was red when the
  conductor gave the ready signal, so the AI crept up to it at 0.2 km/h: (1) a board's stop now ends only over 2 km/h
  (the creep at the 0.3 km/h line started a fresh stop every frame, so a board was "acknowledged" 5 times); (2) the
  test's departure check names the signal ahead and waits up to 5 minutes for a red one to clear.
- Self-test: a kit with a `<Conductor>` whose panel couldn't be made now fails ("the kit's conductor's panel was
  made"); the first R142A run had copied nothing and still passed. Door checks that only fit the R142's panel (chime
  before closing, ZONE LIGHTs, PARTIAL CLOSE) run only where the kit has them, and the CREW check uses the OPEN on
  the panel the key is in.

### 17.26 A modelled key switch on every keyhole (2026-12-16)

The owner, with the R32's cab wall photo (the door panel's key switch painted on): "make a 3d keyhole for it, do the
same for the other ones that dont already have one." No door panel had a real one: most are photos on the wall, and
the panels made by panel_from_photo had a photo-textured disc. So the key went into a flat picture.
- `VrKeySwitch.cs` makes one at load on every keyhole you'll use (the driver's door panels, or in conductor mode the
  conductor's): a square escutcheon on the wall over the painted switch, with four screws; a chrome rosette with the
  three positions marked (OFF at the top, ON and CREW a step, 45 degrees, either side, as `VrKey.Step`); and in the
  middle a barrel with a square keyway turned 45 degrees for the Vapor key's square tip. The barrel turns with the key.
  It is a CSV the game writes to the temp folder and loads, placed in the panel part's own coordinates, so it rides
  with the panel (and is mirrored with it on a reversed car's copy).
- The wall is found by looking along the keyhole into the panel's own model (4 cm either way), as kits put the
  keyhole anywhere from on the wall to 7 mm out. The keyhole's mouth moves out onto the barrel's face, 9 mm out of
  the wall, so the key goes into the barrel and the log says how far the wall was.
- **Faced with the panel's photo** (the owner: "make it use the texture of the existing door panel aswell"): the
  wall triangle behind the keyhole gives the photo and its coordinates, and each point of the switch takes the
  photo's colour of the wall point under it. So the painted plate, its marks and the barrel come out raised, where
  they are painted; the drawn screws and position dots are left off then. The model's CSV names the photo by a path
  relative to its own folder (OpenBVE's CSV takes no rooted path). The wall search walks the merged triangle lists
  and strips OpenBVE makes of a model at load (a fan over them found a button's bezel, not the left panel's plate),
  and every part of the panel's file, and takes the nearest photo-faced surface.
- Sizes per keyhole: `lockplate=` (the escutcheon's side; 0 for none) and `lockdisc=` (the rosette's radius) on
  `<Doors>`, `<DoorPanel>`, `<Conductor>` and its `<Panel>`; 55 mm and 21 mm by default, 60 mm plates on the R32s.
- panel_from_photo no longer models the keyhole (only with `"model": true`); the left panels of the R142, R211A, R32s
  and R62a were rebuilt without it.
- Self-test: "every keyhole has a modelled key switch (n of n)", "each key switch is faced with its door panel's own
  photo" and "the switch's barrel turns with the key". The barrel is turned again after the key moves, as a snap to ON
  had it a frame behind. All trains pass in both modes but the known two (the R211A's walk-back, the R32 Phase I's
  board on the A); every keyhole carries its own panel's photo (YBYR, CabWall5, YourStuff, CabWallWindow1,
  BackPanel and the built LeftDoorPanel photos).

### 17.27 Release 1.1.0 (2026-12-16)

The owner: "commit and release latest build". Everything from §17.22 to §17.26 went into one commit and release
1.1.0 (tag v1.1.0), built from a clean clone with `make-release.sh`, so installed copies update to it.
- **Panel photos.** The left door panels made from photos for the R32s, R62a and R211A (`LeftDoorPanel.png` in their
  kits) are cut from those trains' own cab photos. Asked whether to keep them out as the R142's is, the owner chose to
  ship them as they are, so they are in the repo and the zip. The R142's stays out; the installer still copies it from
  the user's own R142.
- Checked before publishing: the zip installed with `Setup.exe /silent ... /noshortcuts` (version.txt 1.1.0, the
  R142's photo copied in), then the driver self-test from the installed folder with the R32 Phase I on the A: all passed, both key switches faced with their photos.

### 17.28 OPTO: platform CCTV monitors; the conductor's post at the start (2026-12-18)

The owner: "ok we need to start cooking up something hard. think of things we still need to add to the program and do
it". Picked: step 15 (OPTO), the conductor-post bug from the R211A run on the D, and a look at the R211A walk-back.
- **OPTO.** In driver mode you already work the doors yourself from the cab's door panel, as a one-person (OPTO) T/O
  does; what was missing is the platform view. `VrPlatformMonitor.cs`: at load, for every station the player's train
  stops at, on each side its doors open, a pair of CCTV monitors on a post at the platform edge, 4 m ahead of the stop
  point and 0.5 m out from the car's side, the screens' middle 0.45 m above the cab's eye, turned 22 degrees in towards
  the track. Each screen shows a platform camera looking back along the train's side at door height: the first from
  beside the cab end (the front half of the train), the second from half way down (the back half). Placed from the
  route's own stop point and the train's length and width; no route file is changed, so every route gets them.
- **The pictures** are the game's own view from each camera: `NewRenderer.RenderScene` into a 320x240 texture of its
  own, with the same settings as a headset eye (one space, reversed depth, culled to the camera's view), redrawn one
  camera at a time every 6th frame while the train is under 15 km/h, the monitors within 70 m and in front of you.
  Each camera has two pictures (one drawn while the other shows), as a screen can't show the picture being drawn
  into. The screen is an ordinary world object (a CSV written to the temp folder) whose texture's OpenGL name is the
  camera's picture. See-through things (lamp light cones) left the picture partly transparent, so the screen showed
  its black housing through them: the picture's alpha is set to 1 after it's drawn. The game logs every 10 s how many
  pictures it drew and their CPU time each (`VR: platform monitors: n picture(s) in 10 s, x ms each`).
- **The procedure** (log only, like the zebra board): looking at the monitors (within 12 degrees, 40 m, for 0.4 s)
  or leaning out of the cab window on the platform side looking back along the train counts as looking at the
  platform; the first CLOSE at a stop without a look is logged ("the doors were closed without a look at the platform
  monitors"). On the R142 the left front of the cab is solid: left-side monitors are seen by leaning out of the side
  window, as a real OPTO T/O does; right-side ones are in view from the seat through the front window.
- `vr.cfg`: `platformMonitors=false` turns them off. Driver mode only.
- **The conductor's post at the start** (the R211A on the D, from the menu: the view stayed in the driver's seat).
  Since the frame-rate cuts of §17.22, cars far from you leave out their small parts, and the conductor's panel copy in
  car 5 is small: left out, it was never placed in the world, so the post (found from its keyhole) was never found.
  The self-test showed every car in full, so it didn't catch it. Now parts the kit adds (`VrCabKit.AddTo`: panel
  copies, key switches, lifted buttons) are never left out, the conductor self-test draws the cars as the headset does
  each frame (`VrRenderer.NearCars` from where the view is), and if the view still can't go to the post after 4 s the
  log says why ("can't go to the post yet: ...").
- **The R211A walk-back** stays: its cars are 15.54 m apart in its own config but about 18.3 m long as modelled, so
  neighbouring bodies overlap by nearly 3 m and the end doors land inside the next car. Fixing it would mean changing
  the train's car spacing.
- **A crash on quitting** (seen after a self-test had passed): the sound thread can still be loading a sound as the
  game quits and unloads its plugins, and `Host.LoadSound` read the plugin list after it was gone. It now takes its own
  copy of the list and fails quietly without one (a small upstream change, marked). Self-test: "a sound loaded while
  the plugins are unloaded (the game quitting) fails quietly, no crash".
- Self-test: "every station the train stops at has platform monitors", "platform camera 1/2 draws a picture" (the
  picture's contrast), "a CLOSE without a look at the platform monitors is logged", "looking at the platform monitors
  for a moment counts", with pictures monitor-camera-0/1, monitor-from-seat, monitor-from-window, monitor-close. The
  self-test now keeps the scenery all round from the start, as the headset does (the cameras look back along the
  train). Runs: the R142 on Lexington (driver): all passed, 28 stations
  with monitors; the R32 Phase II (1989-1994) on the shuttle VR copy (driver): all passed, 5 stations, the pair in
  plain view from the seat through the front window; the R211A on the D (conductor): at the post (its one failure: the
  D has no zebra boards for it), and with the fix taken out the same run fails "never got to the post" and logs
  "the conductor's panel in car 5 isn't placed in the world yet (that car shows NotVisible)"; the R142 on Lexington VR
  (conductor): all passed, no crash on quitting. Not re-run after this batch: the other trains' driver tests.

### 17.29 Conductor mode on the R142: the far car's panels, buttons and end doors (2026-12-18)

The owner, in the headset (installed 1.1.0, the R142 on the (4) to Flatbush, conductor): "When going into conductor
mode, it doesnt spawn you in the 5th car, and when moving towards the 5th car, doors between other cars arnt being
rendered. when in the 5th car, none of the interactable objects are able to be used."
- **Not at the post at the start**: the bug fixed in §17.28 (the conductor's panel copy in a far car was left out as a
  small part, so the post was never found); 1.1.0 didn't have that fix.
- **Nothing in car 5 worked.** The view stayed seated in the driver's car, and seated, the left stick moves the view
  with no walls (it's for lining up with the cab): the owner moved about 80 m back that way, and the camera's car stayed
  car 0. The cars drawn in full detail (§17.22) went by the camera's car, so car 4, five cars from it, kept its
  panels, buttons and keyhole left out, and with them unplaced nothing could be pressed or keyed. Now the car drawn
  in full is the one the head is in (`VrRenderer.CarAt`, whichever way you got there), and parts the kit adds are never
  left out (§17.28).
- **The end doors vanished.** The far-car cut (§17.22) took any part inside the body narrower than the car for
  furniture, and the end doors are just that; through the end-door windows you look down the train and saw holes.
  A tall part (over 1.4 m) at either end of the body is now never left out (`CarBase.LeaveOut`, a marked change).
- Self-test (conductor): "the head in car n with the camera's car still the driver's ...: car n is drawn in full",
  "the end doors of car n (k car(s) away) are drawn". Runs: the R142 on the (4) to Flatbush (conductor): all passed, at
  the post in car 4, car 9's end doors drawn (8 tall parts at its ends, none left out); the R142 on Lexington (driver):
  all passed, the same frame cost from the seat (648 draw calls) as before.

### 17.30 Release 1.2.0 (2026-12-18)

The owner tried §17.28-29 in the headset (the R142 on the (4) to Flatbush, conductor, the dev build): the view
started at the post in car 4; walking between cars 4 and 5 and the conductor's right OPEN, PARTIAL CLOSE and CLOSE
all worked. Then: "push the release". §17.28 and §17.29 went into one commit and release 1.2.0 (tag v1.2.0), built
from a clean clone with `make-release.sh`, so installed copies update to it. The platform monitors (driver mode)
haven't been tried in the headset yet.

### 17.31 Settings in the headset, a pause panel with Back to the start menu, and Setup picks the newest (2026-12-19)

The owner: "when you download a previous version, instead of just installing that version first, it can see if theres
a new build and then install that one instead. as well as having a new ui. i want to have a settings button in the vr
mode, to be able to change any paramiters from there as well as having a back to menu button while in the train, then
being able to change trains or routes."
- **Settings** (`VrSettings.cs`): every headset setting in one list, which is both what `vr.cfg` holds and the rows of
  a Settings page on the panel: player size, walking speed, turning (smooth or 15/30/45/90°), scenery distance,
  platform monitors, frame times, the desktop window's picture rate, anti-aliasing and headset graphics (both from the
  next start), and Setup's "check for updates" (`update.cfg`). Each row has < and >; each change is saved at once.
  The start menu has a Settings button. New keys: `stats`, `mirror`, `msaa` (the command line still wins for its
  run). **Bug fixed on the way:** saving wrote only five keys, so changing the player size in the headset dropped
  `platformMonitors=false`; saving now writes them all and keeps lines it doesn't know. The platform monitors are
  now built even when off, so turning them on in the train works.
- **Pause panel**: the left controller's ≡ button (unused until now; on Vive wands it's also the Y-button job) pauses
  the game (OpenBVE's own pause) and draws the panel over the cab, dimmed, in each eye after the scene
  (`VrMenu.DrawOverEye`, its own matrices with -1..1 depth, the game's GL state put back). While it's up the hands
  don't work the cab. Resume (or ≡ again), Settings, Back to the start menu, Quit; the last two need a second pull
  within 4 s.
- **Back to the start menu**: OpenBVE can't unload a route and train and load another in the same run, so the game
  starts itself again with `/vr=1 /vrmenu=1 /vrwaitpid=<its id>` (plus `/vrgraphics`, `/vrmsaa`, `/vrmirror`,
  `/vrstats`, window size, if given) and quits. The new run waits (up to 30 s) for the old one to close before it
  opens the headset. The start menu shows the last train, route and mode chosen, ready to change.
- **Setup** (`installers/vr/Setup.cs`): a new look, a wizard with a dark side bar listing the steps (Welcome, Trains and
  routes, Install, Done) and flat buttons; the update window matches. When its window opens, a downloaded Setup asks
  GitHub for the newest release (8 s). If that is newer than itself, the Welcome page says so and offers it, chosen
  by default (or "this download"). Install then downloads and unpacks it and starts its Setup with `/handoff` and
  what was chosen, which installs at once. If the download fails it offers this download instead. `/silent … /latest`
  does the same without windows. `OPENBVEVR_FEED` stands in for GitHub in tests. This works from the first release
  that has it: a 1.2.0 Setup downloaded later still installs 1.2.0, then the shortcut's update check brings it up to
  date.
- Also: `/vrmenupreview` writes the -settings and -pause pages too, and no longer hangs after writing (a background
  thread kept the process open; `Environment.Exit`).
- Self-test (every run): "every setting on the settings page steps both ways and stays in range", "saving the
  settings keeps every one ... and a line it doesn't know", "the menu button's pause panel pauses the game",
  "Settings from the pause panel: the player size's > makes it 95%, Done goes back", "Back to the start menu asks
  twice, then starts the game again at the menu" (noted, not started), "Resume closes the panel and the game goes
  on". It puts `vr.cfg` back afterwards.
- Runs: the R142 on Lexington (driver): all passed. Setup: a 1.2.9 Setup given a feed with a 1.3.0 zip, `/silent
  /latest`: 1.3.0 was installed by 1.3.0's own Setup (`version.txt` 1.3.0). The new window was looked at with a 1.4.0
  feed (the offer shown). The windowed hand-over wasn't run end to end: it would replace the Start menu shortcuts.
  Not yet tried in the headset: the panel over the cab, the ≡ button, the restart.

### 17.32 Release 1.3.0 (2026-12-19)

The owner: "release it". §17.31 committed (4867a50) and released as 1.3.0 (tag v1.3.0) from a clean clone. Checked
before publishing: the zip installed with `/silent ... /latest` against the real GitHub (newest was 1.2.0, so it kept
1.3.0), then the R142 driver self-test from the installed copy: all passed. The pause panel, the settings page and
Back to the start menu are still to be tried in the headset.

### 17.33 A route's own VR file, punch boxes and the yellow reach board (2026-12-20)

RouteBuilder Studio is getting VR tools for route builders: punch boxes by the line whose buttons set the points, and
a yellow board in the cab to reach the far ones. The two sides meet in a file beside the route, `<route>.vr.xml`; its
format is written down once, in [route-vr-xml.md](route-vr-xml.md) (format 1, the same file in both projects).

- **Reading it** (`VrRouteFile`): only in VR or the self-test. The file with the route's name and `.vr.xml` (any case)
  is read in `Loading.cs` after `Game.Reset` and before the route itself, so the CSV parser knows which models to
  note: every `Track.FreeObj` whose file is one the VR file names in `object=` (relative to the Object folder, matched
  on the end of the path, any case) has its placement kept in `CurrentRoute.VrPlacedObjects` (its origin and its x, y,
  z axes after its own yaw/pitch/roll and the rail's frame; `FreeObj.Watch`). After the route has loaded:
  - `<Points>` are found among `CurrentRoute.Switches` by name; when two share a name, the nearest to `position` on
    the right toe rail with the right `branch` wins;
  - `<ConductorBoard>`s go into the boards found by file name (§17.14), and any of those within 2 m of one is dropped
    as the same. Its place is its middle, so it's worked out from the numbers; its model, if found, gives only the way
    it faces (a model's origin is seldom its middle);
  - `<Station monitors="off">`: no platform monitors there (`VrPlatformMonitor.Build` skips it, and says how many);
  - anything wrong (unknown points, a missing rail, a station whose name differs) is logged `VR: route VR file: ...`.
- **Placing**: an interactable sits on its own model where the route put it (the placement of that file nearest the
  file's numbers, within 5 m), so it lines up on curves. Without one, from the numbers: a track follower on that rail
  at `position`, then `x` along its right and `y` along its up (with its cant), turned by `yaw`.
- **Buttons** (`VrRouteButtons`): each button gets a round cap (20 sides, its label in dark letters on its face,
  a lit copy for `lamp`), made at load as a world object like the platform monitors. `x, y, z` is the cap's face at
  rest; its body runs 30 mm back along `push` into the box and it goes 8 mm in. The cab buttons' rules (§11b): a
  pointing fingertip, or the reach board's far end, must come in through the face; the cap follows it, fires once at
  60%, re-arms below 30%, springs back (latching: stays 40% in until pushed again). A click in that hand (on contact
  and on firing; the board's holder for the board) and the cab buttons' click sounds at the cap. The hand stops at the
  cap's bottom. Buttons are looked at only with a tip within 4 m of their box; caps are drawn within 250 m.
- **What a press does**: first every `<SetPoints>` is checked; if any can't be done the whole press does nothing, and
  a sign says why: a car of any train over the points (its span ± 0.5 m covers the switch's position and it's on one
  of its rails), `FixedRoute`, no such points, no such way. Otherwise each switch is turned (`Toggle()`) until
  `CurrentlySetTrack` is the rail wanted (normal: the toe rail; reverse: `branch`, else the other rail), and each
  `<Message>` shows. Log lines: `VR: points P1 set from rail 0 to rail 1 (reverse).`, `VR: the press does nothing:
  ...`, `VR: message: ...`.
- **Signs**: a message (or why a press did nothing) shows on a dark blue board with a yellow edge 0.32 m above the
  box's top button, turned to you, for 5 s; it's also put through OpenBVE's own messages.
- **Lamps**: lit while everything the button sets is set that way (a lamp on a button that sets nothing: while it's
  latched in).
- **The yellow reach board** (`VrReachBoard`): 1 m long, its far end 0.9 m past the fist (route-vr-xml.md's 0.9 m),
  10 cm wide, black handle and black tip. It hangs on the wall under the driver's side window, just behind the driver
  (handle 45 cm below the eye, 30 cm back); in conductor mode on the panel's pillar, 40 cm under the keyhole (first
  tries hung it over the R142 conductor's window and behind the driver's seat; the pictures showed it). A rising grip within 15 cm of its handle takes it (not with the
  hand holding the key); it points out past the thumb (the grip pose's -z). Let go and it's back on its hook. Its far
  end presses route buttons, not the cab's. A kit may say where it hangs: `<ReachBoard position="x,y,z" yaw="deg"
  conductor="x,y,z" conductoryaw="deg" />`, its handle's place in the driver's car and in the conductor's car (the
  car's frame), the board hanging down from it flat against a side wall, turned by yaw (documented in
  `VrCabKit.cs`).
- **Upstream changes** (all marked): `RouteManager2/VrPlacedObject.cs` (new), two lists on `CurrentRoute`,
  `Switch.AvailableTracks` (the rails a switch can be set to, read-only), the CSV parser's free objects
  (`FreeObject.cs`, `ObjectLoader.cs`, `CsvRwRouteParser.cs`), `Loading.cs` (two calls), `Game.Reset`.
- **Test route** `vr-dev/routes/punchbox-test/` (ours, not a real line): a straight Rail 0, 25 m blocks; Rail 1 leaves
  it to the right at 500 m through points P1 (`Track.Switch 0;1;0;;P1`); Test Station (stop at 400 m) with a punch box
  on a post 2.4 m right at 399.5 m, its two holes facing the track; a zebra board at 320 m; Far Station (1355 m) on
  Rail 0. `Punchbox test.vr.xml`: P1; the board, listed with its model (so it must be counted once); Far Station's
  monitors off; PB 1 with button 1 (P1 reverse, a message, a lamp) and button 2 (P1 normal, a message, a lamp).
- **Self-test** (stages 200–205, when the route has a VR file with buttons, driver mode): the file reads without
  problems; every `<Points>` found; every interactable placed, on its own model, the numbers within 50 mm of the
  model's placement; every cap made; the listed boards in and none twice (the test route's board is also found by its
  file name, and is dropped as the same); a fake fingertip pushes button 1 (P1 goes
  reverse, its lamp lit, button 2's dark, its message up); button 2 sets P1 back; the reach board, held by a fake hand,
  pushes button 1; the train is moved onto the points and button 2 does nothing (and the sign says why); the train is
  moved on past the points and every car is on Rail 1. Every run: the board hangs within 1.2 m of your eye, in both
  modes; stations the VR file turns off have no monitors. Pictures: `punchbox`, `punchbox-set`, `reach-board`,
  `reach-board-hook` (`conductor-reach-board-hook`), `after-points`.
- **Fixed on the way**: a listed board with `object=` was put at its model's origin (3 m below the middle on the test
  board), so the board found by file name wasn't dropped and it counted twice; now the middle comes from the numbers.
  A self-test race: the key check after the platform-monitor pictures could come before the fake hand had let go (the
  pictures make one slow frame), and failed once; it now waits for the hand to let go (up to 2 s).
- **Runs** (one at a time): the R142 on the test route, driver: all passed (290 ok); the R142 on Lexington (4) VR,
  conductor: all passed (63 ok; the board hangs 0.69 m from your eye at the post in car 4); the R142 on Lexington (4)
  VR, driver (no VR file there, so no route stages): all passed (268 ok). Then a route saved by RouteBuilder Studio
  itself (its own CSV and `.vr.xml`: a stop at 400 m, home signal H1 just past it with a made punch box, a siding
  leaving at 500 m through `Track.Switch 0;1;;;P1`, made zebra boards, the far station's monitors off), the R142,
  driver: all passed; the box on RouteBuilder's model 0 mm out, both buttons, the board, the refusal and the run onto
  the siding as above. route-vr-xml.md then got what this reader does (cap faces, labels, board middles, `object=`
  matching, a refused press, the board's 0.8 m over a hand, `<ReachBoard>`), the same in both projects.
- **Not tried in the headset**: pressing a real cap with a finger, taking the board off its hook and how it sits in
  the hand, reaching a far box with it, the looks of the caps, labels and signs, the clicks.
### 17.34 Driver + AI conductor (2026-12-20)

The owner: "add a driver + ai conductor mode". Conductor mode turned round: you drive, the AI is the conductor
(`VrAiConductor.cs`). `/vrrole=aiconductor`, or **Driver + AI conductor** in the start menu (between Driver and
Conductor; offered for trains whose kit has a `<Conductor>`; `vrmenu.cfg role=aiconductor`).

- **The doors are the conductor's.** The driver's door-panel buttons (any `Door:` action in the driver's cab, and any
  `Command:DoorsLeft/Right`) do nothing and log `VR: AI conductor: <button>: the doors are the conductor's`; the
  controllers' X/A door buttons are off; the Vapor key isn't on your belt (`VrDoorPanel.KeyedForDriver` is false), so
  the panel's other buttons work without it.
- **At a stop**: stopped (< 0.3 km/h) at a station the train stops at, with doors to open, within the stop's
  backward/forward tolerances and not yet boarded (`StationState` Pending): 1.5 s later (their look at the zebra
  board) the conductor opens the platform side(s) through `VrDoorPanel.Press`, so OpenBVE counts the arrival as usual.
  Short of or past the stop (within 60 m): logged once, doors stay shut. Doors already open while stopped at a
  station (OpenBVE opens them at the start station and on a jump) are taken over.
- **Closing**: at OpenBVE's departure time for the stop (`StationDepartureTime`: the timetable, at least the stop's
  dwell; one left over from an earlier stop means the stop's dwell, at least 15 s, from opening), never sooner than
  5 s after opening, as the panel's CLOSE does it: the train's "stand clear" announcement, the chime, then the doors.
  At a terminal the doors stay open.
- **The ready signal**: 1.2 s after the last door is shut, `<Conductor signal=>` (2) long buzzes (0.9 s on, 0.45 s
  off) in your cab, with the train's own buzzer sound (`buzzer=`/`buzzerend=`, the same as in conductor mode).
- **Your answer**: on the cab's BUZZER, the driver's button named as the conductor's `buzzerbutton=` or with BUZZER in
  its name, or SIGNAL (R142 family: BUZZER on both door panels; R32: BUZZER and the door panel's SIGNAL; R62a: BUZZER
  and SIGNAL BUZZER). Its own command (the secondary horn) isn't sent in this mode; it buzzes quietly in the cab.
  The same number of buzzes, any length, under 1.5 s apart, is the answer (`the T/O answers with 2 buzzes: the train
  may go`); anything else is logged and the conductor waits. Buzzes while theirs are sounding don't count.
- **Leaving early** (moving before the answer, or with doors open) isn't stopped: logged (`the train leaves without
  the conductor's signal`, `the train moves with doors open`) and counted (`Violations`), like the zebra-board misses
  (ground rule 6).
- **Upstream changes**: `CommandLine.cs` (`/vrrole=aiconductor`), `Program.cs` (the menu remembers the role).
- **Self-test** (stages 170-177, with `/vrrole=aiconductor`; the cab's own checks are a plain driver run's): mode on,
  no AI, no key on the belt, a buzzer found; the driver's door button does nothing; the conductor has the start
  station's doors; with the dwell cut short they close and the signal comes (2 buzzes); one buzz isn't the answer, two
  are; nothing counted against you; a jump to the next station with the doors shut there: they open after 1.5 s on
  the platform's side and OpenBVE counts the stop (Boarding).
- **Runs** (2026-12-20, branch `ai-conductor` in its own worktree, built from 2720361): R142 on Lexington VR
  (aiconductor): all passed (Woodlawn taken over, Moshulu Parkway opened 1.9 s after the stop); R32 Phase I on the A
  VR copy (aiconductor): all passed (207th Street, Dyckman Street 1.6 s); R142 driver and R142 conductor: all passed.
  Start menu drawn with `/vrmenupreview`: the three buttons and the text fit.
  Merged into main's checkout the same day beside §17.33 (both added to the self-test, VrRenderer and the docs):
  R142 aiconductor, driver and conductor, R32 Phase I aiconductor and the punch-box test route all passed.
- **Guessed, for the owner**: the driver needs no key in this mode; the cab's BUZZER answers without it; leaving
  without the signal is only logged; the conductor's buzzes are long and yours may be any length.
- **Not tried in the headset**: the buzzes heard in the cab, answering by hand, a whole run with real stops.

### 17.35 Release 1.4.0 (2026-12-20)

The owner: "commit and release". §17.33 and §17.34 committed together (7e70dff, they share the self-test, VrRenderer
and the docs) and released as 1.4.0 (tag v1.4.0, f1963ab) from a clean clone (its `packages` folder copied from the
main checkout, since a clean clone has no NuGet packages). Checked before publishing: the zip installed with `/silent
... /noshortcuts /latest` against the real GitHub (newest was 1.3.0, so it kept 1.4.0; `version.txt` 1.4.0, 8
VR-ready trains), then the R142 driver + AI conductor self-test on Lexington from the installed copy: all passed.
The AI conductor, the punch boxes and the reach board are still to be tried in the headset.

### 17.36 Standalone Quest study (2026-12-20)

The owner: "study how standalone can become a thing". Study written up in [standalone-study.md](standalone-study.md);
no code changed. Findings: the stack is possible (.NET for Android + OpenGL ES 3.2 + OpenXR; StereoKit ships C# apps on
Quest this way). Nearly all VR code carries over. What doesn't: the OpenTK 3 window, `System.Drawing` texture
decoding, WinForms menus, the Win32 GL binding, and the R142's plugins. The real gap is speed and memory: 800–1,120
draw calls and ~5.3 GB today, against Meta's < 200 draw calls and 5.75 GiB on the Quest 3 (< 100 and 4.4 GiB on the
Quest 2, whose OS feature updates end by March 2027). Recommendation: port the engine and add a PC-side bake (merge
per texture per block, ASTC atlases, per-block visibility). Do step 13 portable so it becomes the headset's R142
runtime. First gate S0 runs on the PC: merged Lexington under ~200 draw calls and ~3.5 GB, or stop.

### 17.37 Standalone S0: the Quest budget run on the PC (2026-12-20)

The owner: "Start S0". Results in [standalone-study.md §7.1](standalone-study.md).
- **New run** `/vrquestbudget=1` (`VrQuestBudget.cs`, inside the self-test's frame hook, which it turns on): loads
  textures in advance as in the headset, jumps the train to up to 12 stations, calls `VrSelfTest.Perf` (both eyes, one
  space, near cars, culling) and logs a breakdown of the last eye's faces. It then logs memory (live managed data
  after a full GC, sound buffers through OpenAL, textures as RGBA and as ASTC 6x6, mesh buffers) and the gate.
  `/vrviewdist=N` sets the VR far-scenery cut (`NewRenderer.VrFar`); OpenBVE's own viewing distance makes no difference
  in VR. Script: `vr-dev/tools/questbudget.sh`.
- **Per-block merge** `/vrmerge=1` (`VrStaticMerge.cs`): joins static objects with the same visibility range, baking
  each one's rotation and position in, solid faces only, one triangle face per material. On Lexington: 23,393 objects
  (134,665 faces) became 5,978 (65,627 faces) in 5.4 s. **It made things worse**: 1,918 median draw calls against 412,
  and 6.9 GiB of live data against 2.7, because it undid the instancing OpenBVE already does for repeated objects.
  Kept, off by default.
- **Upstream changes** (marked `OpenBVE VR`): `VisibleObjectLibrary.IsSolidStaticFace` and `IsCutoutFace` (wrappers
  around its face classification), `Sounds.LoadedBufferBytes`, the texture load-in-advance condition and the merge
  hook in `GameWindow`.
- **Numbers** (Lexington, R142): today 412 median / 556 most draw calls both eyes. Projected with texture arrays:
  226 / 318; plus cut-outs in the solid pass: 92 / 204; plus scenery to 250 m: 82 / 172 (PASS). Most of the route's
  see-through faces are cut-outs (68 of 72 at Woodlawn). Memory estimate 3.49 GiB with ASTC textures (gate 3.5),
  dominated by 2.7 GiB of live managed data; not decoded pixels, which are released after upload (wrong: they weren't,
  and were most of it, §17.38; since §17.44 they are).
- **Next (S0b)**: build texture arrays and the cut-out pass for real and rerun; profile the managed heap by type.


### 17.38 Standalone S0b: texture arrays measured, and the heap by type (2026-12-21)

The owner: "Start S0b". Results in [standalone-study.md §7.2](standalone-study.md).
- **`/vrtexarray=1`** (`VrTexArray.cs`, or `=N` for the layer size, default 256 px). Built after `InitializeVisibility`
  (only then does each face have its place in its mesh's buffer, `IboStartIndex`, which the path uses to know a face;
  built before it, nothing matched). For every static object without animation or texture shift: per mesh, one
  vertex buffer of its eligible faces as triangles (two-sided faces twice, reversed), each vertex with its colour,
  its material colour and its layer, plus wrap flags (clamping done in the shader). Eligible: normal blending, no
  glow, not emissive or unlit, no night texture, solid or cut-out. Textures are read back with `glGetTexImage`
  (missing ones loaded first), box-filtered to the layer size and put in `GL_TEXTURE_2D_ARRAY` layers (layer 0 white
  for untextured faces). The shader (in the C# file) does the default shader's lighting and fog, not shadows (off in
  VR by default; the build log says if they're on).
- **Per frame**, after the VR cull, `VrTexArray.Take` moves the faces of objects on the path out of the solid and
  see-through lists and groups their objects by mesh and day/night blend; `Draw` runs after the solid pass: one
  instanced call per mesh per 256 copies (own uniform buffer at binding 2). The second eye reuses the groups. The
  calls are added to `OpaqueDrawCalls`, so the self-test and the stats count them.
- **Measured** (Lexington, R142, both eyes): median 412 → 178, most 556 → 286 (Grand Central); at 250 m 168 / 254.
  CPU for both eyes 1.6 → 0.8 ms. Gate: FAIL without multiview, PASS with (143). What's left is mostly the train and
  cab, and 66 truly see-through faces at Grand Central.
- **Pictures**: with the path on, the budget run draws each sampled view twice, on and off
  (`VrSelfTest.Snapshot`, now internal). They match apart from softer 256 px textures and slightly heavier thin
  gratings.
- **`/vrheap=1`** (`VrHeapReport.cs`): at the end of the budget run, walks everything reachable from the game's own
  static fields, sizes it by type and says which field holds the big number arrays. 2.71 of 2.76 GiB reached in 2 s.
  **2.05 GiB is decoded texture pixels in `ByteArrayOrigin.TextureBytes`** (§17.37 said they were released: not
  these). Then `ObjectState` 268 MiB (395,331), `LibRenderVertex[]` 146 MiB, `MeshFaceVertex[]` 122 MiB, `Vertex`
  77 MiB. The Quest estimate drops to about 1.5 GiB for a bake without those pixels.
- Also: `VrStaticMerge.Triangulate` made internal for reuse; `questbudget.sh` prints the texture-array line and waits
  up to 900 s.
- **Self-test** (R142 driver, Lexington): all passed with the path off and with `/vrtexarray=1`
  (`vr-dev/selftest-out/s0b-r142-*.log`). Not run: conductor role and an R32.
- **Not done**: the path isn't tried in a headset yet (off by default). Freeing the `ByteArrayOrigin` pixels after
  upload on the PC would save ~2 GiB of RAM there too; not tried (they may be used to reload textures).

### 17.39 Version label: the OpenBVE VR release, no user name (2026-12-21)

The owner sent a picture of the start screen's "v1.7.2610.153-(name) 64-bit": "change these numbers to the current
openbve vr build and remove my name". The label is `AssemblyInformationalVersion`, which `AssemblyInfo.tt` makes on
every build from the date plus `Environment.UserName`. Now (`OpenBVE VR` comments in the template): the shown version
is read from `const string Version` in `installers/vr/Setup.cs` (1.4.0 now), so it reads "v1.4.0 64-bit"; failing
that, the date-based number without a name. The assembly and file versions stay OpenBVE's own 1.7.x, because
OpenBVE's "check for updates" compares the assembly version with upstream's, and 1.4.0 would offer upstream as
"newer". Also fixed: on a commit with an exact tag (ours are `v1.4.0`), the tag went into `AssemblyVersion`, which
doesn't compile; a tag that isn't a plain version is now ignored. Release steps in DESIGN.md now set `Setup.cs`'s
version before the build (`make-release.sh` sets it only after).

### 17.40 Standalone S1/S3 begun: route packs, a Quest app, and more on the texture-array path (2026-12-21)

The owner, overnight: "do the other steps we need to go through with standalone. just ultra cook on this", then
approved installing the Android tools (and accepting the SDK licences). Nothing is committed; nothing tried on a headset.

- **Overnight self-tests** (path off, then `/vrtexarray=1`; the same either way): R142 conductor, R32 Phase I driver
  and R32 Phase II on the S route passed. **R32 conductor** fails one check both ways: "this stop's conductor's board is
  at the window: -2.70 m along" (limit 2.0 m); not from tonight's work, left for the owner. **R62a [Lenox]** driver
  fails two kit checks both ways ("the cab and the car body are one: 14.866 m²", "the car body's copies of the moving
  controls ... 2.8065 m² left"): the kit's, known.
- **Self-test fix**: "button lights: pushed again, headlights back to 0" failed in runs where frames were slow (the
  screen asleep: 8 min instead of 2.5). The press moves the button by frames, the check waited by time; it now waits
  for both (`VrSelfTest.cs` case 55).
- **Route pack** (`source/VrPack/Pack.cs`, shared as source by the game and the Quest app; `*.obvrpack`, gitignored):
  magic `OBVRPACK`, a version (2), then a Deflate body: texture layers (RGBA, layer size, layers per array), meshes
  (24 floats a vertex: position, normal, uv, colour, material colour, layer/repeat/flags, emission; runs per texture
  array, solid/cut-out first then see-through; a bounding sphere), placed objects (mesh, row matrix, OpenBVE's
  visibility start and end), Rail 0 every 5 m (position, direction, up), station stops, light and fog at the start,
  the viewing distances, and the cab (below). `PackVisibility` gives OpenBVE's rule with objects sorted by start.
  An old pack gets "pack version 1, this build reads 2".
- **`/vrbake=FILE`**: the texture-array build writes the pack (route file name, size and SHA-1, "baked by"). The cab is
  captured once the cab pass has run 120 frames from the driver's seat: its parts on the path, as matrices into the
  driver's eye space (x right, y up, -z forward: the headset's), and the eye's height, side offset and lead over Rail
  0. Before saving, `Compact` drops the meshes and layers nothing uses (the train's, apart from the cab). Lexington
  with the R142: 688 layers, 566 meshes, 23,393 objects, 4 cab parts, 50,631 track points, 30 stations, 60.9 MiB,
  2.5 s to write; the eye 2.40 m above Rail 0 and 0.73 m right of it. A check program (reads the pack, checks every
  index and run, compares `PackVisibility` with a plain scan at every station) found no problems. **Open**: 29 of
  the R142 cab's faces aren't on the path (night textures and the like) and so aren't in the pack; on the PC they
  are drawn the normal way, so a picture can't show whether the headset will miss anything (the cab's left
  window post, perhaps).
- **`/vrpack=FILE`**: draws the scenery from a pack with its own visibility and a sphere/frustum cull (and the cab
  pass from the pack's cab, if it has one), as the Quest app will. Lexington: the same draw calls as in-memory arrays
  (median 178, most 286), pictures 0.00% different from in-memory arrays and 0–1.2% from plain OpenBVE (256 px
  textures; thin gratings heavier) (`vr-dev/selftest-out/qb-lex-pack-pics/cmp-*.png`).
- **More on the texture-array path** (`VrTexArray.cs`):
  - see-through faces: a second pass, blended, no depth writes, meshes far to near and their copies far to near;
    material alpha is a vertex attribute now (`/vrseethrough=0` leaves them out);
  - the player's train: every state of every car section's and bogie's meshes are candidates; a state is drawn on the
    path when it has no per-vertex matrices and no texture shift (`/vrarraytrain=0` leaves it out);
  - the cab pass (`NewRenderer`: `Take` and `Draw` with `cab: true` after the overlay's solid faces);
  - emissive and unlit materials (flags and the emissive colour per vertex; the shader does default.vert/.frag's
    sums). Before this, 32,826 of the R142's faces on Lexington stayed on the normal path for this alone;
  - not train parts with more than 8 states (sign rolls, number displays): the R142's added 32,740 meshes and 290 MiB
    of vertices for 4 fewer calls.
- **Measured** with see-through, train, cab, emissive and unlit on the path, both eyes, median / most (was):
  Lexington R142 172/202 (178/286); 6 R62a 290/638 (340/648; Pelham Bay Park, a terminal full of animated objects
  and the other train); A R32 224/472 (246/578; 42nd Street). With multiview, Lexington is about 86/101: PASS; the 6
  and A still fail at a few stations. `/vrpack` on Lexington: 182/212 (the pack's cab plus the leftover cab faces).
  Self-tests with the path: R142 driver (Lexington) and R32 driver (A) all passed.
- **Quest app** (`quest/`, stage S1; `quest/README.md`): .NET 11 Android (`net11.0-android`, arm64, min API 29, target
  32 as Horizon OS wants), no Java code of ours. EGL pbuffer context (GLES 3, needs `GL_OVR_multiview2`), OpenXR with
  `XR_KHR_android_create_instance` and `XR_KHR_opengl_es_enable`, one two-layer swapchain, a framebuffer per image
  with both eyes (4x MSAA resolved on tile when the GPU has it). `PackRenderer` draws a pack: OpenBVE's visibility,
  a two-eye cull, instanced calls per mesh per texture array (256 copies a call), the solid pass then the blended one,
  the cab's parts straight in the headset's space; light and fog as baked. `Ride` runs station to station (15 m/s,
  1 m/s², 15 s stops) from the baked eye. Logs to logcat (`OpenBveVr`) and `log.txt`. `dotnet build -c Release` gives
  a signed APK. The OpenXR loader: the owner said yes in the morning ("Yes, download it"); the Khronos
  `openxr_loader_for_android-1.1.65.aar` (4.2 MB, OpenXR-SDK-Source releases) gave `jni/arm64-v8a/libopenxr_loader.so`
  (arm64, built for Android 24), now in `quest/lib/` (gitignored) with its licence; the APK (7.7 MB, compressed) carries it.
- **Android tools** (in `%USERPROFILE%\Android`, not AppData): JDK 17, SDK platform-tools, platform 37, build-tools 37;
  the .NET `android` workload.

### 17.41 The pause panel's loading page, comfort settings, faster drawing, the R211A's walk-back, window sashes (2026-12-22)

The owner: "do all these and fix the menu button, it shows the loading screen instead of the menu. but the buttons are
still there and function." ("These": the list of what the program still needs.)

- **The pause panel showed the loading page.** `VrMenu.loadingText` was set when a run started from the start menu and
  never cleared, and the panel draws the loading page whenever it's set; its buttons were still live underneath. Every
  self-test starts from the command line, so none saw it. Cleared when the start menu finishes and when the panel opens;
  the self-test now pretends a start from the menu before it opens the panel.
- **Comfort settings** (`VrComfort.cs`, settings page and `vr.cfg`):
  - *Sticks* (`sticks`): right walks, left turns; the size and speed button is then B, and the key starts on the left hip.
    With B held, A doesn't open doors;
  - *Seat height* (`seatHeight`): seated, up to 30 cm above or below the train's own driver's eye; live;
  - *Vignette* (`vignette`): dark edges, light or strong, only while a stick walks or smoothly turns you. Drawn per eye,
    round where that eye looks ahead, under the pause panel.
  The settings page is two columns of seven now.
- **Faster drawing** (`fastDrawing`, off): the texture-array path of §17.38 and §17.40 as a setting, 256 or 512 px
  layers, from the next start. VR only; `/vrtexarray` on the command line wins.
- **R211A: walking back works.** Its cars are declared 15.54 m long with 2.9 m between, but modelled about 18.4 m, so the
  walk map's floor ended 60 cm short of the end door. A car's walking space now takes half the gap to its neighbour when
  that gap is over 1.2 m (`VrWalk.End`).
- **Windows that were only painted now pull down.** `<Window photo size frame pane sill>`: `VrCabLift.MakeSash` finds the
  wall triangle showing the photo and makes a 14 mm sash from the train's own picture at run time (nothing of the
  creators' is shipped); the painted frame (`cut`; the top bar if not given) is cut out of the wall (`CutPicture`), or an
  open window would still show one. The rest of the cut wall comes back as a part of its own: a part's faces are listed
  for drawing when it's first shown, so a face added later never appears (the whole wall vanished at first; the check
  only looked for the bar, the picture showed it). On the three R32s and the R62a (right side; the left is a blank wall) and the R211A (left, and the conductor's
  right). `Window.Down` lets a sash slide along a leaning wall. The self-test pulls each down and pushes it up, checks
  that nothing is left in the opening and no more of the wall went than was cut, and saves `windowN-shut.png` and `windowN-down.png`.
- **The R211A driver's right window never really opened** (seen in the new pictures). The car body has a cab wall of its
  own (`Body/New cab/Cab.b3d`) whose window is 25 cm further forward, with an interior panel (`NewInt/INTA.b3d`) and the
  shell (`Ext/ShellA.b3d`) to match: they covered the back half of the driver's window, and a painted sash stayed up
  behind the real one. `<Window body bodymin bodymax>` opens those parts behind it in the driver's car
  (`VrCabLift.OpenWall`), in memory. Leaning out now looks straight down the train.
- **The conductor's reach board on the R211A hung 9.5 m from the post** (self-test, conductor run): its place was worked
  out in the panel part's own coordinates, and only the R211A's cab part has a `position` (9.2 m). It takes that now.
- **B Division on the TOD: not started; it waits for the owner.** The R142's TOD pages are painted pictures, one set per
  numbered line (program lists, station lists, bullets), and its announcements are recordings for lines 1 to 6. A lettered
  line needs its own set of both, so: which line first, and whose announcements.
- **Quest app:** no headset was attached, so it still hasn't run on one.
- **Self-tests** (one train at a time): driver on the R142 (faster drawing on), R142A, Apex R142A, R211A, R62a and the
  three R32s; conductor on the R142, R62a and R211A; the AI conductor on the R142: all passed. The 4-car R32 Phase II as
  conductor passes on the Franklin shuttle; on the A it finds no board at its window, as before (it doesn't belong there).
  The conductor runs' reach-board picture had no train in it: the test's own view, fixed (`View` shows the train).

### 17.42 After the second headset run of the day: door columns, the R32's end cars, the board out, two walls (2026-12-23)

The owner, after driving and conducting the R211A and looking at the R32 and the R62a, with three pictures: "opening
doors on the train still doesnt corralate to the side its on, if i press the left doors button it opens the right, vise
versa. on the r32 the 1st car doors dont open. i dont like the yellow board model, i dont want to include it into the
latest build. there are also some issues with the door panel on the r211, there is also an invisible wall in the cab of
the r211, aswell as the r62 has a wall in the middle of the train."

- **Each column works the cars on its side of you** (conductor mode). §17.22 fixed the left column to cars 1–5 on either
  wall. That's your left on the train's right wall, but on the left wall the front of the train is to your right, so
  there the left buttons opened the doors on your right (the run's log: "right OPEN" opened cars 6–10, on the left wall).
  `TwinPlace.Doors` now turns the columns round with the wall: from the R142's or R211A's car 5, left is cars 1–5 on the
  right wall and cars 6–10 on the left wall. Zone lights and PARTIAL CLOSE follow.
- **The conductor's own car goes with the part its doors are in** (`VrDoorPanel.Front`). A reversed car has its cab at its
  back end (cars 1–5 and 6–10, as before); the R62a's car 6 and the R32s' middle cars have it at their front end, so
  their own doors are behind you: 1–5 and 6–10 on the R62a (was 1–6 and 7–10), 1–2 and 3–4 on a 4-car R32 (was 1–3 and 4).
- **The R32 Phase II's first and last cars' doors open** (`VrCarDoors.cs`). Both sets' end cars ("D", "L") list the four
  door leaves without the line that moves them. In memory, a car none of whose doors move takes the movement from
  another car of the train with the same leaf, facing the same way. The train's files stay as they are.
- **The yellow reach board is out**: `VrReachBoard.cs`, the kit's `<ReachBoard>` and its tests. A punch box has to be
  within an arm of the cab window (0.75 m) now.
- **One door panel in the R211A's conductor's cab.** Car 5's body has an older cab model than the driver's: on its right
  wall the panel is 18 cm further forward, 10% narrower and only a photo. The working copy went where the driver's cab
  has it, so two panels stood side by side with a grey side plate between them, the copy over the edge of the window.
  `<Conductor shift only clear clearmin clearmax>`: the copy goes on the body's own panel's place (matched by the photo's
  corners), plate and all, and the body's own is taken out. The self-test had passed all along: its pictures showed the
  two panels and nobody had looked closely enough; it now checks that what's cleared is gone.
- **No invisible wall in the R211A's cab.** The car's listed length (15.54 m) stops 1.4 m short of its body, and §17.41
  made up for that only where there's a next car: the whole front cab lay outside the walk map. Stood up in it you could
  walk out, but not back in. An end with no next car is now as long as the car's other one (`VrWalk.End`).
- **The R211A's car 5 floor is 1.06 m, not 0.90 m**: the conductor stood 16 cm too low. The walk map took the biggest flat
  level for the floor; car 5 alone has no shadow layer drawn on its floor, and the shell's underside came out bigger. It
  takes the highest of the big levels now.
- **No wall in the R62a.** The driver's cab model has a flat picture of the car's own inside (`Interior.png`), 1.5 m long,
  in the aisle behind the driver: made for the seated desktop view. `<Remove part texture>` takes it out in memory. Faces
  folded away don't count in the walk map any more either (`VrWalk.AddFace`).
- **No trap in a closed cab** (found by the new walking check, not reported). The R32's cab is a closed booth, and in front
  of the driver there was a sliver of "free" floor a few centimetres wide: from a blocked spot (the seat) you may walk
  anywhere until you're clear, so stepping on the sliver held you in the booth. The walk map now blocks a closed-off bit
  too small to stand in, and gives a closed cab big enough to stand in a doorway through its thinnest wall
  (`VrWalk.CloseOrOpen`): the R32's empty cab at a car's other end. The booth with the seat, on the R32 and the R62a, has
  no clear floor left round the seat: you walk out of it, and holding the left stick takes you back. The same step
  opens the way from the R211A's car 5 to its car 6, through two cab ends that bulge.
- **The green round the window in the owner's picture is the station.** Ditmars Blvd's canopy beams and columns are plain
  green; the same view with the window open shows them (R211A, conductor, N line).
- **The R62a's first car's floor is 1.10 m, not 0.94 m**: the same mix-up as the R211A's car 5.
- **Poles don't hold you any more** (found by the self-test's walk on the R32). Going round a pole, each sidestep still
  leaned at least 7 degrees forward, so a short step (a gentle push on the stick, or a high frame rate) could stop dead
  at the edge of the pole; on the R32 about a third of the replayed walks did. `VrWalk.Around` steps straight sideways
  when that opens the way within 24 cm. Pushing into a flat wall still leaves you where you are.
- **A car's floor is read where the car is now** (`VrWalk.Place`; found by the AI conductor's run, after it jumps to the
  next station). Cars you're not near aren't moved every frame, or without their seats and small parts, to save time;
  the walk maps read their models all the same. Standing up once the train had moved, a far car's walls and seats could
  be in the wrong place, or missing: more invisible walls. All of a car's models are put in place just before.
- **Your own settings don't fail the self-test**: the platform monitors were off in the owner's `vr.cfg`, and two checks
  failed on every driver run. The test turns them on for itself and puts the setting back.
- **Self-tests** (one train at a time, faster drawing on as in the owner's settings, off for the R142 driver), all on the
  last build: driver on the R142, R142A, Apex R142A, R211A, R62a and the three R32s; conductor on the R142, R62a, R211A
  (A line) and the 4-car R32 (Franklin shuttle); the AI conductor on the R142: all passed. An earlier build as conductor
  on the R211A on the N had one failure that's the route's: Ditmars Blvd has no conductor's board (the first is at 30th
  Avenue). New checks: every door button on both
  walls against the cars it opens; every car's doors move on their own side; what a kit removes is gone; one floor
  height through the train; no closed-off floor; round the poles at any speed; from both cabs down the car and back; every car's walls and seats on its map.
  Not tried in the headset yet.

### 17.43 The PA into your own microphone, and the reverser arrow (2026-12-23)

The owner: "is it possible to add an intercom feature into the game where you press the intercom button in the cab and
speak into the mic and the sound is projected across the train"; "there should be some type of panel that has a way to
communicate with passengers on every train. i also want to add the interactive reverser on the ntt trains. the reverser
looks like an arrow usually around the master controller".

**The PA** (`VrIntercom.cs`)
- `action="Intercom:PA"` or `Intercom:IC` on a kit's `<Button>`: while it's held in, the microphone is open and the voice
  comes out of the train. PA: two ceiling speakers in every car, the nearest six playing (a car of sound either side of
  you is all you can hear). IC: the crew's cabs only, your own quietly.
- The microphone is OpenAL's own capture (no new library), 40 ms of buffer; bits are dropped if it ever falls 200 ms
  behind. It is opened by the button and shut on release, by the pause panel, and on leaving; nothing is stored or sent.
- It sounds like a PA: 300 to 3400 Hz, a soft and a loud voice brought to the same level, a little overdrive, and the
  quiet of the room (or the speakers' own echo) held down.
- Which microphone: the headset's own if Windows lists one, else Windows' default; `microphone=` and `paVolume=` in
  `vr.cfg`, both on the settings page (now 16 rows). No microphone, or one Windows won't open: an orange message says so.
- Where: each train's own panel, driver's and conductor's cab, no door key needed (`ButtonDef.Talk` is never `Keyed`).
  R142, both R142As, R211A: the communications panel's PA and ICS, which light green while held, and the desk's PTT.
  R62a: PA and IC on the door panel. R32s: the PA button over the door panel.
- New on `<Button>`: `shape="square"`, `color=` with `lamp=` (the cap itself lights), `conductor=` and `conductorat=` (the
  twin is cut from another part of the conductor's car).

**The reverser arrow** (`VrReverser.cs`, `VrCabLift.MakeArrow`)
- On all four newer trains the arrow is only part of the console's photo (the R142 adds a flat strip of it standing up,
  taken out by the kit). `<Reverser>` makes one that stands 13 mm up, its top the photo's own arrow, turning about the
  photo's pivot with the train's reverser; the painted one is covered with a clean piece of the same console, and the
  labels' dots it hid are put back (`mark`).
- The photos are taken at an angle and stretched, so an arrow cut out along its painted edge came out skewed and
  pointed off its labels. The kit gives its true shape in millimetres (`shape`) next to the painted corners (`arrow`).
- By hand: fingertips at the arrow, index trigger, then twist the wrist (about 17 degrees a position) or slide the hand
  round (20 mm). It stays where you let go. The grip still takes the master controller, whose handling is unchanged; a
  fist closed on the handle, trigger first or grip first, takes the handle.

**Found on the way**
- The R142's model draws its communications panel twice, 3.9 mm apart, and the lit PA cap stood exactly behind the front
  one: the check on its lamp passed, the picture showed nothing. A painted button now stands on the frontmost copy
  (`PaintedLayers`), and the check reads the lit colour out of the picture. Its photo is dark too, so a lit cap adds an
  even light of its own instead of its picture's.
- **You could stand 16 cm too low in an R62a car, now and then.** Its floor lies on the edge between two of the 2 cm steps
  the walk map sorts heights into; rounding shared its area out between them, and once in a while neither half was big
  enough to beat the car's underside. Steps next to each other count as one level now, at its average height
  (`VrWalk.FloorOf`).

**Self-tests** use a made-up 1 kHz voice, never the real microphone. New checks: every kit has a PA in both cabs; held,
the right line is open, every speaker plays, inside the right cars, in step, at a sensible level; let go, all shut; the
lit cap is seen; the narrow band and the levelling; the choice of microphone; the real one opens (it isn't started) and the
game's own sound goes on; both settings saved; a floor is found at any height; the arrow points at its labels in each
position, both hands pinch, twist, slide and let go, a fist takes the handle.

**Results**, one train at a time, all on the last build (248): driver on the R142, R142A, Apex R142A, R211A, R62a and the
three R32s; the AI conductor on the R142; conductor on the R142, R142A, Apex R142A, R211A, R62a and both R32 Phase IIs:
all passed. Conductor on the R32 Phase I on the A line: one failure that's the route's (its board stands 15 m from an
8-car train's conductor). One run (R32 Phase II, 1994-1996, conductor) froze and was closed by the NVIDIA driver ("unable
to communicate with the display driver"); it passed twice when repeated, and Windows' records have this card timing out
several times since December 2025.
Not tried in the headset, nor with a real voice: how loud it is, whether it echoes from the headset's open speakers, and
whether the pinch is easy to find next to the handle are for the headset try.

### 17.44 Review, stress test and bug fixes (2026-12-23 and 24)

Asked for: agents go through the whole program and grade it 1-10, a stress test that finds its breaking point, and the
bugs found fixed. Not tried in a real headset. The reviewers' full findings, the second round's verdicts and a patch of
the state before this work are in `OpenBVE VR/review-2026-12-23/` (outside the repository).

**How it was done.** Reviewers read one part each and graded it; others tried to disprove what they found (of 54 findings
double-checked 50 were real, 4 partly, none wrong); the rest was checked against the code before it was changed. After the
fixes fresh reviewers went over every fix and looked for new trouble: 44 more, fixed too apart from the few listed at the
end; a third reading of all that had changed since brought three small ones in the game and eleven in Setup (two serious, both rare). What the reviewers can't see came from the game itself: the self-test (which now watches itself and has a check for
nearly every bug below) and the stress test, played on a pretend headset.

**The reviewers' grades** (1 to 10, from reading only; the second column before their last 44 findings were fixed):

| Part | before | after |
|---|---|---|
| Setup and updates | 5 | 7.8 |
| Start menu, loading, settings | 6 | 8 |
| Hands and handles; walking and the view | 6.5 | 8 |
| Doors, conductor, PA | 7 | 8 |
| Kits; trains without one | 7; 4.5 | 8 |
| Drawing, speed, long sessions | 6.5 | 7.5 |
| Route files, points, monitors | 6 | 7.5 |
| Changes to OpenBVE itself, packs, Quest app | 6 | 7 |
| The tests | 5.5 | 6.5 |

**Overall, with the stress and self-tests counted: 6 before, 8 now.** What a 9 or 10 needs: a try in a real headset, the
Quest app run on a Quest, pictures compressed on the card (memory), kits on routes that run the train backwards, Setup on a
clean PC.

**The breaking point.** On the PC it is built on (RTX 3060 Ti with 8 GB, Ryzen 5 3600, 16 GB of RAM), on the pretend headset
at a Quest 2's own size (2080 x 2096 for each eye, 4x anti-aliasing, 72 Hz). Quest Link's own share of the card is not in it.

| Pushed | Holds 72 a second | What gives way |
|---|---|---|
| Picture size | up to the biggest tried, 3376 x 3400 for each eye (2.6 times a Quest 2's) | nothing: flat out the card makes 180 to 190 pictures a second with the R142 and 200 to 207 with the R211A, at every size |
| Scenery | to 1,000 m, at every station tried | nothing |
| The heaviest view, your head out of the window along ten cars | yes as the conductor, both ways, on the R142 and the R211A; as the R142's driver looking ahead | the R142's driver looking back along all ten cars: 64. Flat out the R211A's conductor gets 108 to 117 (82 before parts were drawn once, see below) |
| Platform monitors on (the whole train drawn at a station) | yes at every station from the seat (the processor 3 ms, 11 to 13 when a camera's picture is drawn) | |
| Other trains on the line | 16 | the load: 4.5 minutes instead of 1 (OpenBVE runs each to its place first) |
| Processor | one core of the six | two cores with the monitors on: 56 to 60 |
| Memory of the card | with 4 GB of the 8 taken by another program: 69 to 72 | with 5 GB taken: 66 to 69, and frames of a tenth of a second |
| **Memory** | the R142, one of the two heaviest, loads and plays with 7.5 GB to have | with 7 GB **the load** stops, and the start menu says why. Before, it took up to 10.3 GB, and ended without a word |
| Hours and distance | the R142 at the Lexington line's 28 stations twice and at a third of them again, with the pause panel opened, sitting down, getting up and the session started anew in between: 6.8 GB after each round, and the same number of pictures, shapes and threads. Whole trips as the conductor, at 20 times the speed: the R142 down the Lexington line (28 stops, 159 minutes of the timetable, 6.2 GB at the end) and the R211A along the whole A line (32 stops, 155 minutes, 46 km, 8.3 GB): 72 a second, 9 of 66,973 pictures late | nothing: nothing piles up |
| The headset itself (off, asleep, cable out, runtime gone, calls that fail) | comes back by itself every time | |

**What was fixed** (the bugs a player could meet; every one has its reason in a code comment that names this section)

*Start, menu, loading.* Closing the desktop window or Quit in the headset left OpenBve.exe running; one folder the game may
not read, a quoted path in vrmenu.cfg, a missing train folder or a route without stations ended the game at the start; a
load that failed, or a crash, dropped you at the desktop: the game now starts itself again at the start menu, which says
why. The loading page stood still for about 26 s at the end (longest now 0.1 to 4 s), and its bar began at half and fell back. Choosing a graphics interface the
headset's software doesn't take locked you out of VR. One-run switches were saved in vr.cfg; a failed save wasn't shown; a
number too big in it ended the game at that setting's arrow. Started without a headset, the desktop menu didn't say so.
Memory that ran out while loading, or a crash inside the graphics driver, ended the game without a word: `VrGuard` watches
from its own thread, stops such a load before it's too late, and brings the start menu back with the reason.
The pause panel couldn't be opened on an Index (now: a hard press on the left trackpad). Resume did nothing after a pause made at the desk.

*The headset coming and going.* One failed `xrBeginFrame` or a dropped Link lost the headset for good: it is looked for
again and picked up. Taken off for 3 s, the game pauses, and lets go of whatever was held (the horn, a door command, the
PA's microphone). The first picture after it was found again still had the desktop's eye point, 10 cm ahead of the neck: it left a conductor, who
stands turned to the side, 14 cm off the post each time. Pausing is silent now: every sound, a held horn too, went on. Nothing gets the length of a pause as one
frame any more (the T/O left at once, doors shut, the view jumped).

*Hands and handles.* A held handle was thrown by turning the view, walking, sitting down or a curve: it is measured in the
cab now, and a hand kept still changes no notch however the train or the view turns (the notches, the spring back and which
way is power are as they were). One lost frame of tracking dropped the handle, the key flew back to the belt; a second hand
took it away. On the R32 Phase II and R62a the reverser hand could set power by itself. The hand on a key was a mirror
image. Held cords and window sashes crept on grades. One rule (`VrGrip`) for what a closing hand takes.

*Walking and the view.* The stick took you out through a wall or a closed door; re-centring while standing moved your eyes
by 45 cm; what you hear didn't turn with your head; on canted headsets straight ahead was off by a display's angle; the fog
of BVE5 routes and the driver's cab during a pause were missing; the stats and notices showed double. A JPEG that starts
with its colour profile was refused by OpenBVE's picture loader: the back wall, the ceiling and the electric panel of the
R142's conductor's cab stayed white. The car body was cut away under the cab in steps (`VrOneBody`), which left slivers of
daylight in the rubber of the R142's front window: it's cut along the cab's own edge now, and a check looks for holes. In a
tunnel the first second after loading or a jump showed blue sky. On the Franklin shuttle it rained inside the car: such a
route hangs see-through sheets of rain across the track and the train runs through them. What the route draws see-through is
left out inside your car and the next ones now (`VrCarCut`, `uKeepOut` in default.frag; `/vrcarcut=0` to compare).

*Doors, conductor, PA.* The side away from the platform opened and shut left the train standing for good; a waiting CLOSE,
half-open doors and the last stop's sides were carried over a jump; with the AI conductor a jump or an early start left the
doors open for ever; X and A opened doors at speed and without the key; a refusal said nothing in the headset
(`VrNotice` now does). The PA was silent after the first stop and off pitch on the move, a push on PA slid to ICS; the
microphone stayed open when the headset went away. The R211A had no horn, the BUZZER was silent or wrong on five trains.

*Route.* After a punch box the game crashed at the next station it passed; a jump on a branch did nothing and lost every
station after it, or put the train on the wrong track, split it, or left the sky and fog standing still; jumped back between two
stations closer together than the train is long, it was at none (half-shut doors stayed so); monitors stood only
at the first track; a platform camera's narrow view made things at the sides of your eyes blink 12 times a second; button
caps and boards on raised track hung too high; a wrong number in a route or kit file was silent or took everything away.

*Speed and memory.* All pictures go to the graphics card before the start (OpenBVE's "load in advance" loaded nothing) and
their decoded copies are let go. OpenBVE sent each shape to the card once for every place it stands on the route (29,886
places for 1,779 shapes on the A): once each now. What the loading leaves behind goes back to Windows after every step and
not only at the end (`VrPreload.Thin`): the most it takes for a moment is 7.4 GB instead of 10.3 with the R142 and 10.1 instead of 13.4 with the R211A, and both load about 5 s sooner. In play the R142 on Lexington takes 6.5 to 6.9 GB (10.8 before), the R211A on the A 8.5 to 9.5 (15.2), the R62a 4 (6.3), an R32 on the shuttle 2.3. Other trains near you cost 2 to 3 ms a frame instead
of about 15. With your head out of the window nearly all of the ten cars was drawn twice for each eye: OpenBVE takes a part
for see-through when its picture has one half-clear dot anywhere, and draws those twice. What a part really shows of its
picture is looked up now (`VrSoftMap`, made as the picture goes to the card): only solid places, or on a train a plain
cut-out, and it's drawn once, with the solid parts. Pictures taken both ways differ in less than half a percent of their
dots (`/vronce=0` to compare). Faster drawing: glass stays glass, changing pictures change, flat panels and small writing are readable, and
running out of card memory falls back. A TOD tap froze the view for half a second (now under 10 ms). The first time you
stood up, the floors of ten cars were read one a frame, up to 72 ms each on the R142: now before the first picture. The
headset's log lines no longer hold up frames.

*Other trains.* The eight without a kit, only a flat picture of a cab (`VrFlatCab`): the picture now hangs still in the cab
at the right place and size instead of turning with you, the moved seats and standing up work, the Jerome set's cab door
opens, headlight beams don't count as body. A second train no longer starts inside yours; scripted trains appear and vanish
when they should. P with the R142 ended the game. A 32-bit train plugin was lost after a 10-minute pause.

*Setup.* Uninstalling deleted everything in its folder, your own trains too: it now removes its own files only
(`files.txt`). A stopped update left a mix: the new version is laid out whole next to the old one, then swapped, and put
back or finished if anything goes wrong; a file the new version no longer has goes too (a plugin left behind would still be
loaded). Names outside the PC's code page, quoted and slash-ended folders, two starts at once, an old copy found again, a
skipped version, a dead network, a Setup copied to another folder. Its own test: 60 checks, plus 20 in `test-setup.py`.

*The Quest app and packs* got the same care by reading and building only: no Quest was there to run it.

**Self-tests** on the last build, 13 runs, one train at a time: 3,108 checks, all passed, and their 651 pictures looked at.

| Train | Role | Route | Checks |
|---|---|---|---|
| R142 | driver | Lexington (the 4) | 393 |
| R142 | conductor | the 4 to New Lots | 142 |
| R142 | driver + AI conductor | the 4 to New Lots | 101 |
| R142A by Apex | driver | Lexington (the 4) | 386 |
| R142A (Pre-2020) | driver + AI conductor | punch-box test route | 111 |
| R211A | driver, "Faster drawing" on | the A | 386 |
| R211A | conductor | the A | 145 |
| R62a | driver | the 6 | 301 |
| R62a | conductor | the 4 to New Lots | 127 |
| R32 Phase II 1989-94 | driver | the A | 292 |
| R32 Phase II 1989-94 | conductor | Franklin shuttle | 125 |
| R32 Phase II 1994-96 | driver | punch-box test route | 307 |
| R32 Phase I | driver | the A | 292 |

The other trains' conductors and the R142 with "Faster drawing" ran on the builds before it, with one known failure: on the A
the boards hang for one length of train, 2.7 m from the 8-car R32's conductor. A power cut in the middle of the last runs did
no harm: every changed file was checked for it.

**Left as it is**
- Trains with only a flat cab picture can't be driven by hand from the headset (nothing to grip). The owner's word: flat
  cabs aren't a priority in a 3D world. What was fixed for them stays; nothing more is tested or done for them.
- A kit is left out on a route that runs the train the other way round; two-handle trains with a hold brake have no way to
  set it; a lever modelled upside down would be gripped at the wrong end (no known train has either).
- OpenBVE's own shadows are drawn on the desktop only.
- Loading the R142's TOD takes 13 s; pictures aren't compressed on the card (that would save the most memory).
- An installed 1.3.0 or 1.4.0 applies the next update with its own old Setup: the new care starts with the one after.
- The self-test looks at a TOD zone with the zone's own numbers, not at where the screen's picture shows the button.

### 17.45 Release 1.5.0 (2026-12-24)

The owner: "once your finished testing commit and publish add every bug fix and update. bump the release number aswell
as a lot of updates will be done". §17.36 to §17.41 were committed before (d9f4864), §17.42 to §17.44 together (2e74725:
they share the self-test and most files). Released as 1.5.0 (tag v1.5.0, d47f322) from a clean clone with the main
checkout's `packages` folder copied in. Checked before publishing: the zip (996 files, 24.6 MB: no settings, logs,
creator's pictures or names in it), Setup's own 60 checks, a silent install (8 VR-ready trains, its files equal to the
zip's), the R142's self-test from that installed copy (393 checks, all passed), and an installed 1.3.0 that updated
itself to this very zip and kept its settings. The stress script run from the repository found nothing wrong with the
game, but on a fresh copy its log went to `%APPDATA%/UserData` (OpenBVE only takes a copy's own settings folder when
there is a `1.5.0` folder in it): fixed. After an 11-minute pause the R211A went on at 72 a second with its 32-bit
plugin alive.
**Not tried in a real headset**; the release notes say so.

### 17.46 Pictures at a quarter of the size, and each once (2026-12-24)

The owner: "Compress the pictures". §17.44 had found that memory gives way first, and that the pictures take most of it.

**What was there.** Every picture on the card, listed after loading with its size and a sum over its dots: the R142 on the
Lexington line had 1,202 of them taking 2,721 MB, the R211A on the A 1,659 and 2,787 MB. A fifth to a quarter was the same
dots over again: the cars have copies of each other's files, and a picture that is repeated over one face and not over
another was there twice. The driver keeps much of it in the PC's own memory as well, which is where it ran out.

**What is done** (`LibRender2/Textures/VrPictures.cs`; a few marked places in `TextureManager.cs`)
- *Each picture once.* One with the same dots as one that is there already (128 bits from all its bytes, its size and its
  kind) is shown from that: a view of it (`glTextureView`), with its own way of repeating. A second way of repeating the
  same picture no longer reads its file again either.
- *A quarter of the size.* The others become BC7: 16 bytes for each 4 x 4 dots, which the card draws from directly. **The
  card makes it itself**, in a compute shader: each block as one line of colours, then, where that isn't close enough, as
  two lines (the best four of the 64 ways to split a block) or with the see-through part on its own; the ends of the lines
  are improved by least squares. BC1/BC3 (the earlier plan) show steps in smooth colours. The driver can make BC7 too, but on
  twelve pictures it took 10.5 s instead of 0.15, came out 2.7 dB less clean (its BC3 12 dB), and made nearly every solid
  dot very slightly see-through, which OpenBVE draws in another pass.
- *Only what comes out clean.* The card adds up how far off each picture is, over the dots that show; under 34 dB it stays
  as it was: 8 of the R142's 763, small and noisy ones. Clear dots stay clear, solid dots in a cut-out stay solid (OpenBVE
  draws the solid and the half-clear dots in separate passes), and blocks of one colour come out exactly (black glows stay
  black). In pictures that are half see-through all over, like the R211A's signs, some solid dots are 1 or 2 of 255 off.
- *Nobody waits for it.* The next picture is read from the disk while the card works on the last one. What comes up during
  the ride goes to the card as before: squeezing a large picture takes as long as a few frames.
- *"Faster drawing"* keeps its layers squeezed as well, and pictures with the same dots share a layer (the R142: 562 layers
  taking 47 MB instead of 732 taking 244).
- When the card has no room left halfway, the picture stays as it was.
- It tries itself out on a small test picture first. A card without OpenGL 4.3, or one that makes something else of the test
  picture, gets the pictures as they were, and the log says why. `/vrsqueeze=0` does the same, to compare, or for a card whose
  pictures look wrong after all; it stays when the game starts itself again at the menu.

**What went wrong on the way**
- The first shader took 7 s for the R142's pictures. Tables looked up inside loops end up in the card's slow memory; written
  out by hand, four dots at a time, it takes 1.5 s, and 2.8 with everything around it.
- Text on the R142's operator display came out at 28 dB in the game and at 52 on the test bench: the object files make the
  white around the letters see-through, and the bench read the plain files. A clear dot keeps the colour of its neighbour, and
  the shader worked as hard on that as on the letters. Now what doesn't show hardly counts, and blocks can also be stored
  with more steps for the colour than for the see-through part: 35 to 38 dB, no clear dot shows.

**Measured** on the pretend headset with the owner's settings ("Faster drawing" on), before and after:

| | R211A, the A | R142, the 4 | R62a, the 4 | R32 Phase II, the A |
|---|---|---|---|---|
| the game's own memory, in play | 8.7 → **5.3 GB** | 6.5 → **4.0 GB** | 4.0 → **2.3 GB** | 4.1 → **2.4 GB** |
| the most while loading | 10.2 → 7.2 GB | 7.1 → 5.2 GB | 4.4 → 2.6 GB | 4.8 → 3.2 GB |
| pictures on the card | 2,795 → 553 MB | 2,739 → 601 MB | 1,227 → 235 MB | 990 → 207 MB |
| the game's share of the card | 5.6 → 2.0 GB | 4.1 → 1.6 GB | 2.4 → 1.1 GB | 2.3 → 1.1 GB |
| loading | 76 → 79 to 83 s | 50 → 53 s | 25 → 29 s | 30 → 34 s |
| frame rate, processor, card | 72 a second both ways, the same times | the same | the same | the same |

The first second of play has the same hitch (0.4 s) with and without. The R211A had filled an 8 GB card to 7.2 GB, before the
headset's own software; that is 3.7 now. "Faster drawing" at its sharper setting (512 px) takes 231 MB for the R142's
layers, less than the plain one did before, and holds 72 a second as well; it loads 12 s longer.

**Checked**
- On a test bench, all 2,259 pictures of the four trains and both lines: half of them come out at 49 dB or better, which the
  eye can't tell from the file's; the smaller copies the card draws from a distance are as clean, and none shifts in
  colour that you could see.
- New in the self-test: squeezed pictures are read back from the card and compared with their files (all of them with
  `VR_SQUEEZE_SECONDS=60`: 6,005 on five runs, none wrong), and repeat the right way; one that is let go takes its squeezed one
  along unless another shows it too, comes back, and stays as it was when the card is full.
- The same build with and without squeezing, 74 shots of the R142 and 68 of the R211A dot by dot: 0.7 and 0.5 of 255 off on
  average. What differs more is the ads in the R211A, which change by themselves, and where the test's walker stood.
- Self-tests on the last build, seven runs, one train at a time: 2,309 checks, all passed (R32 Phase II 1994-96, R62a, R211A
  and R142 as driver, the R142's conductor; the R211A and the R142 once more with `/vrsqueeze=0`).

**Not tried in the headset.** There everything should look as it did; a sign or a screen that doesn't is worth a picture.

### 17.47 Release 1.5.1 (2026-12-24)

The owner: "Publish 1.5.1". It is 1.5.0 with §17.46 (2f1c0d9), and with what a last reading of that turned up:
`/vrsqueeze=0`, the way out for a card whose pictures look wrong after all, was lost at *Back to the start menu*. The game
starts itself again there and hands on only the switches on a list; it is on the list now, the self-test checks it, and
INSTALL.md's Troubleshooting says how to use it.

Released as 1.5.1 (tag v1.5.1, 4d17ba1) from a clean clone, as 1.5.0 was (§17.45). Checked before publishing: the zip
(996 files, 24.6 MB: no settings, logs, creator's pictures or names in it), Setup's own 60 checks, a silent install (8
VR-ready trains, its files equal to the zip's), an installed 1.5.0 and an installed 1.3.0 that updated themselves to
this very zip and kept their settings, and self-tests from that installed copy with its own settings, one train at a
time: the R142, both R142As, the R32 Phase II of 1989-94 and the R32 Phase I (1,764 checks, all passed; the other three
trains had passed on the build before, §17.46). The four of them that hadn't been looked at with squeezed pictures look
as they did in the runs before 1.5.0. The two R142As have the most pictures of all: 3.6 and 3.9 GB of them, 0.8 now.
After publishing: GitHub's checksum of the zip is the tested one's, and what an installed copy asks GitHub for gives
1.5.1.
**Not tried in a real headset**, and only on an NVIDIA card; the release notes say so.

### 17.48 The train has its face again from outside (2026-12-26)

The owner's picture: the R142 [Unionport Yard] on the Franklin Avenue shuttle, played at the desktop with no headset, seen
from outside. No front, no cab, spikes on the roof, the headlights in the air. The cause was §17.17: what of the driver
car's body lies on the 3D cab is cut out of it (here 1,033 m² of 1,667, all its states together), and it stayed cut in
every view, also where the cab isn't drawn. Every train with a cab of its own in its body had it, in 1.5.1 and before.

- **No headset: nothing is cut** (`VrCabKit.Ensure`). The two are never drawn together there. If a headset turns up after
  all, the cut is made at its first frame in the cab.
- **With a headset** both shapes of each cut part are kept, and `VrOneBody.ShowCut` puts the whole one back for any view
  from outside, and the cut one in the cab.
- New in the self-test: the front from outside, cut and whole (`outside-cut.png`, `outside-whole.png`); no part may be
  smaller than in the train's files, and back in the cab the body is cut as before.

Self-tests on that route: this train (89 checks) and the R142 Route System Update (398). All passed but one, on both: "made-up
hands drive it" is still at 25.4 km/h 40 s after B5. 1.5.1 gives the same numbers there, so it isn't this change; not looked
into. **Not tried in the headset**, and not released.

### 17.49 A train known by its cab (2026-12-27)

The R142 [Unionport Yard], the owner's train of the Franklin shuttle, was the last of their trains with a modelled cab and no
kit: no buttons, door panel, key, PA or conductor. Its cab is the R142 Route System Update's, model for model. Only the folder
is called something else, and a kit was picked by that name. So a player who had renamed a train's folder had no kit either.

- **The cab decides now.** A kit lists the train's own parts it works on (`<Cab part= shape= />`). A train whose folder has no
  kit of its name gets the one whose parts it has, all of them. A part's shape is what its lines come to without the pictures it
  loads, so a cab painted another way counts as the same. The folder's own `vr.xml` and its name still come first.
- **The same part under another name.** The R142's desk carries its car's number, so there is a file for each yard: the kit's
  train has `Jerome.b3d`, this one `239 St.b3d`. With the kit alone the PA buttons and the reverser's arrow would have been
  missing, as they would on the kit's own train set to the other yard. The kit is now read with the name the train uses.
- The start menu, Setup's list, the R142's second panel picture and the TOD of the other new trains (which comes out of the
  R142's folder) go by the same rule.
- `vr-dev/tools/kit_cab.py` writes the lines, for a new kit or a changed one.

Of the 17 trains here each of the eight with a kit is known by its cab as well, the Unionport Yard gets the R142's, and the
other eight none.

Tested: the Unionport Yard R142 with its new kit (49 buttons, 12 lamps, both door panels, the conductor's panel in car 5) as
driver and as conductor, the eight kit trains, the start menu (it lists the Unionport as VR + conductor), Setup's own checks (63,
three of them new), and the TOD of the R142A (Pre-2020) with no other R142 in the Train folder: it comes out of the Unionport's
then, with its 48 touch zones. Everything passes but what 1.5.1 has as well: "made-up hands drive it" on the Franklin shuttle's
route (§17.48). The brakes stay as they are: the owner's word.

### 17.50 No multiplayer here (2026-12-27)

The owner's decision: this program gets no multiplayer of its own. OBND has one, and players buy its servers; a second one
here would compete with it, whatever the reason given for it. It isn't left to a note. The self-test and `make-release.sh`
look through the program files for anything that can join two PCs (network sockets, web servers and clients, Steam), and the
release script through the source as well: such a build fails its test and isn't packed. Only OpenBVE's own look for a new
version may use the web, and Setup's. There was nothing of the kind in the 120 program files.

**OBND's own program is the exception.** OBND means to fork this project and take it into theirs, and there multiplayer
belongs. The self-test knows it by what is there, not by what anybody says: `OpenBve.exe` carries OBND's name and OBND's
`Multiplayer.dll` lies beside it. The hooks for a player in the T/O's place (`LocalOperator`, `SignalSent`, `OperatorBuzz` in
`VrConductor.cs`, step 16) stay for that. The release script packs none at all: OBND has a setup of its own.

Tried five ways on a copy of the program. As it is, it passes. With a library in it that uses network sockets, with one that
only calls itself `Multiplayer.dll`, and with OBND's name on the program but not its multiplayer, the test fails and names the
file. With OBND's name and its `Multiplayer.dll` both there, it says this is OBND's own program and goes on.

It is no lock on somebody's own copy: the source is public, and who changes the program can change its tests. It keeps
multiplayer out of this project and what it releases.

### 17.51 The crew's radio (2026-12-27)

The owner wants a handheld radio, later with a screen and real transmissions: OBND has a radio, and this one is to work
with it once this project is in OBND's program. So the thing itself is made now, and the talking waits (§17.50).

- **On the belt**, at the hip the door key isn't at, in every train with a 3D cab and at the conductor's post. Either hand
  grips it there, or out of the other hand. It stands upright in the fist with its front the way the palm faces, so you
  see the screen when you look at your palm. Let go of it at a hip and it hangs there again; the key, if it hung there,
  changes to the other one.
- **The trigger is its talk button**, where the right hand's index finger lies, or the left hand's thumb: the button goes
  in, the red light comes on, the screen says TALKING, and letting go gives the open channel's hiss. Taken with the
  trigger already in, it stays quiet until that is let go of; the pause panel ends the talking.
- **You find it by feel**: an open, empty hand that comes within reach of it gets one light tap (`VrGrip.Feel`), and the
  door key on the belt does the same now. The test's picture of the belt showed why that's needed: at the R142's own seat
  the eye is 20 cm over the console, so both your hips are inside it, and none of 15 lines from the eye to the radio got
  through. In the R32 you see it at the hip.
- **Put it down anywhere in the cab** (the owner's wish: on the table, on the window over the TOD, anywhere on the panel).
  Let go of it away from your hips and it stays on what's near (`VrRadio.Rest`): on its foot if it's held upright over
  something flat within 25 cm; with its back against a panel, a wall or the glass within 10 cm, its top the way you held
  it and straight up if it nearly was; else lying on its back. Of all these it takes the one it has to move and turn least
  for. A hand goes through a table, so a radio let go of 5 cm inside one still ends up on it. The hand feels one light tap
  when it touches, and from there it stays the moment the fingers open: they only count as open after 0.15 s (§17.44), and
  the hand would have taken it along. It belongs to that car and rides along, on the very part it stands on (`PutOn`): the
  bodies of the R142, the R142A and the R211A nod as they speed up and brake, up to 9 mm at the conductor's post. Either
  hand takes it again, also right beside the controller, where the hand takes whichever is nearer (`VrRadio.Nearer`; a
  handle takes hold from 12 cm away).
  Let go of in the air, within 25 cm of a hip (where the R62a's seat is), or where you couldn't see it any more (inside
  the desk), it's back on the belt.
- **What there is to put it on** comes out of the train's own models (`VrSurface`), so it's there in every cab without a
  line in a kit: the triangles within 2.5 m of the head, not those of parts that go somewhere (doors, handles, sashes,
  fans) nor those that are only light. Leaving out all parts with a movement in the train's files left nothing at the
  R142's conductor's post: every piece of its bodies nods by a hair as the train speeds up. They're read on another
  thread, once a hand has the radio and again after every 1.25 m, into the memory of the time before last (it made
  megabytes of garbage each time), and found by a 5 cm grid: held over a table it takes under a hundredth of
  a millisecond of a frame. (With a 10 cm one it was 0.26 ms beside a finely modelled part of the R32 Phase I.)
- **The screen is live**, drawn by `VrRadio.Draw`: the clock, a battery, STANDBY or TALKING, and NOBODY ON THE AIR,
  because nobody is. Nothing is sent and the microphone stays shut.
- Settings has it as *Radio* (`radio=` in `vr.cfg`), off until it's turned on (§17.52).

**What waits for OBND.** `VrRadio.Holder` and `Talking` say what the player does with it; a screen of channels goes in
`Draw`, and MENU and the two arrows are on the case for it. OBND's own radio has named channels, a primary and a monitored
one, a push-to-talk key and an emergency request; its sounds and pictures are OBND's and weren't copied.

**The model is our own** (`vr-dev/tools/make_radio.py`: 1,348 triangles, one picture, no maker's name; its two sounds are
made there too). The owner had found a free one on CGTrader, but its licence (royalty free, no AI) doesn't let the files
stand open in a public repository. If its author allows that, `Radio.csv` can be swapped for it: the origin is the middle
of the grip, x to the right, y up, z into it, in metres.

**The hold** was found by laying the hand's model round the radio's: each finger's bends turned until its skin touches the
case, for the place in the palm where most of it touches and none of it is inside, the talking finger on the button. The
left hand isn't the right one's mirror image here, since the button is on one side only: it holds the radio 15 mm lower,
so that its thumb reaches. The right hand then went 12 mm down, or its index finger would lie on a corner of the screen.

**Tested** at the desktop with made-up hands, as driver and at the conductor's post. It hangs at the hip the key isn't at. An
open hand, or one that closes 30 cm away, doesn't take it. In the hand it stands upright, its front out of the palm, and
isn't mirrored; each hand's talking finger lies on the button. The button, the light and the screen go with the trigger. It
goes from hand to hand, and hangs at the hip where it's let go of. A lost hand drops it, and Settings takes it away and
brings it back. Put down, in places the test looks for in each cab (in sight, with room for it): it stands on the table and
on the ledge under the window, square to them; it lies on its back; it holds against the panel and against the window; let go
of 5 cm inside the table it's on it; in the air, or inside the desk where you couldn't see it any more, it goes to the belt.
Brought to every place before you within arm's reach, 8 degrees apart, it stays at 1,570 of 1,627 over all runs, about 96 in
100; the others are edges and corners. When the part it stands on nods 8 mm, it goes along. Fingers that open on the table
and go up 16 cm at once don't take it along. The hand feels one tap as it touches the table and none before. Left on the
table it's still on it after made-up hands have driven the train a way, and 9 cm beside a handle each is taken by the hand
that closes on it. Pictures: `radio-belt`, `radio-left`, `radio-right`, both talking, `radio-table`, `radio-lying`,
`radio-panel`, `radio-window`, `radio-ledge`. The stress test's hands take it, talk and let go too. All 13 runs pass, nine
trains as driver and four as conductor, 4,102 checks, and two minutes of busy hands on the pretend headset show no fault.
**Not tried in the headset.**

**Settings** had room for 16 rows and the radio is the 17th: two columns of nine now, and the self-test checks that each
row has a place of its own.

**The self-test's own faults.** Three checks failed now and then with nothing wrong in the game. A stage's clock started
with the length of the frame before, so a step could be over before its button was in (the PA, the conductor's board): it
starts at the stage's own first frame now. The PA's sound check runs in real time and failed when the PC was busy with
something else for a moment: it notices that, and starts again. And the four-car R32's conductor has no zebra board
beside the train on the A line, where they hang at the middle of a ten-car one: that isn't a failure any more.

### 17.52 The radio and the OPTO cameras are off by default (2026-12-27)

The owner's wish. Settings → *Radio* puts the crew's radio on your belt (§17.51), and *OPTO cameras*, which was called
*Platform monitors*, puts the CCTV screens at the stations (§17.28); each works at once, in the train too.

The cameras' line in `vr.cfg` has a new name, `optoCameras=`. Saving writes every setting, so whoever had changed anything
up to 1.5.1 has `platformMonitors=true` in that file without having asked for it, and would have kept them. The old line
isn't read any more and goes at the next saving. The monitors also read the file a second time by themselves; that's gone.

The self-test checks that both are off when `vr.cfg` says nothing about them, that the old line doesn't turn the cameras on,
and that both stay on once they're turned on. It and the stress test turn on what they try, the cameras in the stress test
for the first time.

**Tested**: the R32 as driver and as conductor and both stress runs again, all passed. In the R142's stress run each camera
picture took 5 to 7 ms of a frame's 13.9, about ten times a second: one more reason to leave them off. **Not tried in the
headset.**

### 17.53 Roll signs wound by hand, and the door key made after a real one (2026-12-27)

The owner's wish: change the older trains' roll signs by hand, as the crew does. No menu does it: you go to the passenger
car with the key, wind one sign, and every car's sign follows.

- **The key** is the crews' crank: a quarter-inch six-sided bar bent twice, with a loose steel sleeve for the hand, after the
  owner's photo of a real one (`make_signkey.py`; the photo was only measured). It hangs at the front of your belt while you
  stand. Its end goes into a hole of the sign box by the window, one on each side of every car (`VrRollsign`).
- **The hold** is the owner's correction. The first one had the fingertips along the sleeve. Now it's the closed fist of the
  power handle, but from in front: the thumb nearest you, the wrist turned to the right, and the left hand's to the left.
- **Winding**: a third of a turn is one reading, clockwise for the next one, with a click and a tap at each. The roll stops at
  its first and last reading. Let go and it settles on the nearest one, the key still in the hole; the other hand can take
  over or pull it out.
- **What there is**: the R32s' and the R62a's north and south destinations and their route sign, 16 to 43 readings each,
  on the trains' own rolls; the places come from the kit (`<RollSign>`). The R62a's front sign is a roll too: its lock is
  beside the end door, inside. The R32s' front sign is flip dots, set by a **knob on the cab's Luminator dial**
  (`<FrontSign>`, `VrFrontSign`): put your hand round it, grip, turn your wrist. Both ends of the train show what it points
  at.
- One R32 Phase I car has an older route roll with other readings: the kit says which of them goes with which.

**The door key** is made anew after the owner's two photos of real ones (`vapor_key_blender.py`; `make_vapor_key.py`, which
§17.13 names, is gone): the bow with its sunk diamond and VAPOR raised in it, the stamped box, the ring hole, the collar and
the square end, in worn steel. The keyholes' switches take the 3/8 inch square now, and the thumb pinches the key further
back, so that the diamond stays in sight.

**Found on the way**: the first press of a button, and the first buzz, were silent: a sound was only read from the disk when
it was first played. They're read as the train loads now (`Sounds.RegisterNow`). And read over by a second pair of eyes: pulled
out of its hole on a moving train, the key took the drawn hand off into the distance (where it had been was kept as a place in the
world), and a hand that let go of the crank, the knob or the door key was drawn there for one frame more (`VrHands.BackToOwn`).

**Tested** with made-up hands on the four older trains, as driver and as conductor: the key is taken by either hand, only when
it closes on it; wound 1.3 turns the sign goes on 4 readings with 4 clicks, and back; it stops at the roll's end and comes back at
once; every car shows the reading, and both ends the front sign's 40 places. Pictures of the key, the crank and the knob in both
hands. The stress test's hands wind signs too. **Not tried in the headset.**

### 17.54 Programs on the New Technology Trains (2026-12-27)

The other half of the wish. Their signs were dark: each train's own plugin lights them, and those don't run here (the R142's
does, for the operator display: §17.15).

- **The signs light up**, inside and out, on both R142As and the R211A: side signs, front signs, the ceiling signs, and the
  R211A's strip maps over the doors. Each kind is one picture, drawn as the train goes by our own code
  (`VrSignDrawing`, `VrSignFont`: dots of our own; no picture of a train's maker is copied) and put on the train's own plates.
  Another thread draws them; the game only hands one a frame to the graphics card (`VrLivePicture`).
- **They say this route from the start**: its line and how it goes from the route file's name, its last stop, and the next stop
  as you go. So they are right before anybody sets anything.
- **Set another program on the operator display**, with your finger: DESTINATION, the line, the route, ACCEPT. On the R142As
  the display is the R142's own route system, and the signs show what it has running (lines 1 to 6). That system doesn't know
  the lettered lines, so the R211A has pages of ours over it: the same screens with the same buttons, and a list of 46 programs of its
  own in the kit, from the A to the Z (`<ProgramRoute>`, `VrTodDrawing`).
- **The display goes with your finger.** The page changed at once, but the plugin behind it 3 seconds later, and the page's
  picture up to 2: whoever pressed the next button sooner pressed it on the page before (`VrRouteSystem`).
- **Two buttons ended the game**, or stopped it behind a message box on the desktop, while no program was set. They do
  nothing then. An error in a touch the plugin kept for later drops that touch, and the game goes on
  (`Plugin.VrGoesOn`).
- **Setting a route stopped the picture** for three to four seconds: the plugin reads in every stop's announcements. In a headset
  that is an hourglass or a black room. That one update of the plugin runs on a thread of its own now, and the headset is given its
  last picture again and again, where it was, with a line that says so (`Plugin.VrBeside`, `VrRenderer.Meanwhile`,
  `VrSession.ShowAgain`).

**What reading it over found** (by a second pair of eyes, each looked up in the plugin's code; each has its check in the self-test now):

- The buttons under the finger could belong to another page than the one you saw, for good: after a finger slid off a button's edge,
  after "not in service" and "cancel route", and after OPERATING SCREEN on the routes' page, which stayed on "please wait". They
  come to the plugin's page a quarter of a second later now, whatever parted them (`Together`).
- A program whose first stop is still ahead put a message box on the desktop, once a frame, and so did an arrow pressed off
  either end of the list of stops (`Somewhere`, `Fits`).
- Its list has far more routes than it has programs. One it hasn't got threw you out to another page: you stay on the list now, and are
  told (`Accepted`). ACCEPT AND MODIFY goes on to the stops, as its name says.
- Our signs took a program only once the plugin had found the train's place in it, which on most routes it never does, and
  dropped it at the first stop with another name. They take its line and where it goes at once, and the next stop from the game until the
  plugin knows it (`Reads`).

**What the tests for all that found:**

- **The R142As never showed the display's pages.** Their cab's model hangs 7 cm higher than its own file says
  (`Position = 0,0.07,0`), and the corners in the two kits were the file's: since §17.15 the pages and their buttons were down in the
  console, and what you saw was the photo of a display behind them. No check looked at the glass: they asked the plugin which page
  it was on. Now a picture of each page is held against the operating screen's.
- **OPERATING SCREEN on "please wait"**, which is there to call the route off, ended the game: the plugin called it off, and in the
  same breath asked the program it no longer had how its signs go (`CalledOff`).
- **A tap could be lost with your head over the display**, which is where the R142s' own driver's place puts it. Which side of the glass
  is the front went by the head, so a finger pulled straight out of it had slid off, or was still on it. Where the touch zones lie says it
  now (`VrTod.Glass`), and the finger is measured square to the glass, not to the upright boxes. It showed when the test's finger
  came square to the glass, as a hand does, and no longer from the driver's head.
- The Apex R142A writes its own stop and distance on the photo, up to 2.7 mm out of it, and the pages are 2 mm out: half of the digits
  came through. They are 4 mm out there, and a check looks for anything else that does.
- **For ten seconds after a route was read in, the headset fell to 40 pictures a second.** The plugin puts 59 notes of two lines each
  among the game's own messages, and OpenBVE draws every letter of them with four draw calls, on each of the desktop window's
  pictures: the headset waited for those. While the headset is on, that window gets 250 letters of messages at most
  (`VrRenderer.MessagesShown`). And whatever else makes the game wait for the window, it gets fewer pictures then, down to about one
  a second, until it takes them at once again (`ShowWindow`; a line in the log says that it happened).
- **An OPTO camera's picture moved the R211A's adverts on**, which are moving pictures: 4 ms each time, for something nobody can
  see on a platform's screen. 24 to 47 of every 720 pictures in the headset came too late. The adverts hold still in such a picture now
  (`TextureManager.VrHoldMoving`), and it's 0 to 17.
- (For whoever picks a program for a test: the plugin follows one only if it goes this route's way, from this stop or one of the
  next four. Any other still gives the signs its line and where it goes, with the game's next stop.)

**Tested**: every sign of each train has its picture and says where the route goes; a finger sets another line and route, and
calls one off; the signs, the display and the plugin agree, on every page; the buttons. On the pretend headset a fingertip sets a route
on the R142's display while the headset goes on, and the stress test's hands press whatever is on the displays now.
**Not tried in the headset.**

### 17.55 Tunnels echo, and a window open lets the noise in (2026-12-27)

The owner's pick from the list of ideas. Everything used to be as loud and as clear with the window shut as with your head
out of it, and a tunnel sounded like open country (`VrAcoustics`, hooked in where `Sounds.Update.cs` sets each sound).

- **Shut in, or not.** What is outside your car (wheels, motors, compressor, other trains, stations) comes in quieter and
  without its high notes while the car is shut. Pull a window down, open the doors or put your head out, and it's loud and
  clear, by how far it's open. What's in the car with you stays as it is: buttons, buzzers, announcements, the PA.
- **An echo where the place has one.** Once in every ten metres of line, on a thread of their own, rays go up and to both
  sides from your ears against the route's own objects: a roof with two walls echoes, a platform's roof a little, open track
  not. It's faint in a shut car and strong through an open window. It is OpenAL's own reverb; a sound card without it
  still has the rest. What the route doesn't have doesn't echo: a tunnel that is only a black background is open country.
- **The horn echoes too**, and with its echo is as loud as it was: at full strength both together went over the top.
- **Up to 32 sounds at once** in VR instead of OpenBVE's 16 (`AtOnce`): with a window open more of the train is heard, and
  the seventeenth sound used to be dropped.
- Settings → *Tunnel echo* (`echo=`), on.
- **Two faults found by the test.** The echo never came on: OpenTK's own way to it only works with OpenTK's own
  sound device, and the game opens its device itself, so its functions are loaded by hand now. And the first blow of the horn came half a second late: a horn
  was read from the disk when it was first blown.
- **Two more found by reading the code over.** The search for walls went by an object's range along the track, which only
  says which block it was put in: a tunnel or a station in one piece echoed only near that block, and on a route with
  quad-tree visibility (its objects have no range) nothing echoed at all. And what a camera outside the train found was
  kept for the cab: after looking at the train from beyond the tunnel's wall that whole stop had no echo.

How much was tried on the game's own `OpenAL32.dll` without a loudspeaker, with the wheels of the R211A and the R32: a
shut car is 3 dB quieter than before and 8 dB in the high notes, an open window about as loud as before, and in a tunnel
half a dB louder.

**Tested**: every known tunnel and platform of both test routes against a list made by hand; the sounds outside go down with the
window up and come back with it down; the horn, the voice and the buttons keep their loudness; the setting. **Not listened
to by anybody yet**, and not tried in the headset. Some of the tunnel walls of the test routes aren't found on the dev machine, and there only the stations echo:
the Lexington's between its stations are missing (`Tracks and Tunnel New 2020`), and the A's from 207th to 145th Street were
unpacked one folder too deep (`Object/IND 8th Avenue/IND 8th Avenue`). Tried with that folder where the route looks for it, 207th
Street has its tunnel, and it echoes: 0.20 in a shut car, 0.60 through an open window.

### 17.56 A camera in your hand, and a steady desktop picture (2026-12-27)

The other pick: something to show people.

- **The camera** (`VrPhoto`, our own model by `make_camera.py`) hangs on your chest once it's turned on in Settings
  (`camera=`, off). Close either hand on it: a fist round the grip, the lens the way your knuckles point. Its screen shows
  what the lens sees, a new picture every third frame. The trigger takes a photo: the button goes down, the shutter clicks,
  the screen holds the picture for a second, and it's in your Pictures, in the folder `OpenBVE VR`, 1920 x 1080 and smooth.
  Held on its side it takes an upright one. Let go of it and it's back on your chest.
- The photo is drawn between two frames, comes back from the graphics card a few frames later and is written on a thread of its
  own. It's a file on your own PC, nothing is sent. A test's photos go to the test's folder.
- **The steady desktop picture** (`VrSteady`, Settings → *Desktop picture*, `steady=`, off) is for recording the desktop window.
  That window shows your left eye, with every nod and tremble. Steady, a camera of its own looks into the eye's picture: where
  you look, a moment later, smoothly and level with the car's floor. It never leaves what the eye saw, so a quick turn brings it along
  faster. Nothing is drawn twice.
- The settings page has two columns of ten now, for 20 rows: it's full.

**Tested** with made-up hands: off, it's nowhere; an open hand and one that closes 30 cm away don't take it; from hand to hand,
not mirrored, the lens the way the knuckles point; one photo for one pull of the trigger, none if the hand took it with the
trigger in or after the pause panel. The photo, the one on its side, the one upside down and the picture on its screen are held
against the same view drawn the ordinary way (the photo with the scenery as far as the game has it, not only as far as the
headset draws). The steady picture: a head that trembles a degree moves it 0.12, it's level
with a head that leans 25, and a picture bent level is the scene drawn level. The stress test's hands take photos too,
and every other run of it has the steady picture on. **Not tried in the headset.**

**A fault the first pictures showed**: the camera's own screen had its picture upside down, and the test had passed it: it had
looked at the picture's data and not at what you see on the screen. It looks at the screen now.

**The whole round** with all four sections in: 13 runs, nine trains as driver and four as conductor, 4,853 checks, all passed. A
minute of made-up hands on the pretend headset with the R142, the R32 as conductor and the R211A, and its basics with the R142,
show no fault, at 72 pictures a second.

### 17.57 Release 1.5.2 (2026-12-27)

The owner: "commit publish release". It is everything since 1.5.1, §17.48 to §17.56 (066d94b).

Released as 1.5.2 (tag v1.5.2, 66199a7) from a clean clone, as 1.5.1 was (§17.47). Checked before publishing: the zip
(1,015 files, 26.8 MB: no settings, logs, creator's pictures or names in it), Setup's own 63 checks, a silent install (9
VR-ready trains, its files equal to the zip's), an installed 1.5.1, 1.5.0 and 1.3.0 that updated themselves to this very
zip and kept their settings, and self-tests from that installed copy with its own settings, one train at a time: the R142 as driver
and as conductor, the R211A and the R32 Phase II of 1989-94 (1,566 checks, all passed). The same source had passed on every
train and role that noon (§17.56).
After publishing: GitHub's checksum of the zip is the tested one's, and what an installed copy asks GitHub for gives
1.5.2.
**Not tried in a real headset**, and the release notes say so. Nobody has listened to the new sound yet either.

### 17.58 The R160A gets its kit (2026-12-28)

The owner downloaded a new train, "R160A Alstom FIND System", and asked for a VR train of it. It is the tenth folder with a kit
(`assets/VrKit/R160A Alstom FIND System/`), a B Division train with one handle, as the R211A. Untouched it already ran; its
cab was one model with photos on it, and nothing in it moved but the right-hand window and the lamps.

- **The master controller is ours.** The cab only has it painted, on the console from above and on the wall from the side, and
  pulled back to EMERGENCY. `vr-dev/tools/make_r160a.py` makes a real one (black grip on a chrome stem, drawn from nothing), the kit
  attaches it, and the hand takes it as it takes the others. Its angles put the stem at the photo's own marks along the slot. Its
  shaft is 20 cm down and not 10: this cab has a flat plate where the real console falls away behind, and at EMERGENCY the
  grip would have gone into it (it clears it by 3 mm now).
  **Its grip has to be turned first** (`<Handle turn="40">`, `VrCabHandle.TurnControl`). It lies fore and aft, as in the photo. At
  first the hand lay over it from the side in every notch; the owner: "it should be facing the window not be twisted to the
  wrong side ... your supposed to turn the handle then it's able to be moved". So that's how it works, as on the real one: take it, turn it to the
  left until it stands across and your hand faces the front window (it clicks), and only then does it move. A hand laid
  along the grip turns until it faces the window (60 degrees at most); one that faces it already turns 25 more. Pushed before
  that, it buzzes and says why. Turned, it stays so until it's let go; then it lies back and the lever does what it did before (out of
  power to coast, a brake stays). The hand on it is drawn palm down, facing the window, in every notch. The lever turns about its own
  stem in its first rotation (vrstate[40]) and tilts in its second. New checks: how it lies and stands and how both hands are turned
  in all ten notches, and both hands pushing it in vain, turning it and driving with it.
  For a train's own bar that runs fore and aft and doesn't turn, the arm comes from the driver's side and a little from behind.
  The check for the other trains' hands found the same fault on the older R142A: that cab's own animation turns the grip fore and
  aft in emergency, and the hand on it went round to the side with it. In a hand the grip stays across now (`HoldAcross`); it
  lies back in emergency once it's let go. The two R142s have the same animation and get the same (the test never saw theirs turn).
  The reverser's arrow is so near that a right hand pinching it has its palm 5 cm from the lever's grip (19 on the R142), which
  counted as a hand on the lever. Now it's the arrow when the pinch is clearly nearer to that than the palm to the grip, and a check
  holds a hand on the lever in all ten notches to see that it never takes the arrow.
- **`<Cover>`** (`VrCover`) paints something out of a cab's photo, with other pieces of the same photo: the faces that show
  that piece are cut round it (`VrCabLift.PaintOver`) and get a picture of their own, made at load from the train's own file and
  kept in the temporary folder. Each piece is shaded to meet what's round it (the difference along its edges, spread
  over it like a stretched skin), so there's no seam. Both painted levers are gone that way. No picture of the train's is shipped.
- **The conductor's cab**: car 5's body has none inside, only a partition. `<Conductor cab="…">` gives it the driver's,
  turned round, under the same names, and both door panels work on that. A handhold on the outside of that car's corner stuck
  into it, across the right door panel: `<Remove car="4" …>` takes it out (`car=` is new).
- **Both door panels, HORN and BUZZER on the console, PA and ICS, the reverser arrow, the TOD**: made as on the R211A. This cab
  shows its left panel flat on one face, so its buttons come straight out of the photo and it needs no model. The arrow's
  console is two sheets, one just over the other: `top="1"` takes the upper one.
- **The windows** come down along the leaning walls (`slide=`). The right one is in the train's cab twice, one in the other: the
  second would have stayed behind, so it's switched off. The left one was first made from the wall's photo, as the R211A's (the very
  same photo), and came out 15 cm too far out, on the wall's outer skin, with a gap all round and the photographer's own
  reflection in the pane. But this cab has it modelled, frame, rubber and clear pane, as part of the wall: it's lifted out by its
  box now. Look for that first.
- **The signs** are layers here: a plate for the line, one for the text, one for each station, on top of each other, 50 to a
  car. One of each sign's plates gets our picture and the others are switched off (`hide=`, `leave=`). Four new looks after the train's own:
  amber lamps in the windows, red ones under the ceiling, the ring and letter on the front, and the FIND strip map with its slanting
  station names. The window and ceiling signs show several lines in turn (`rows=`, `every=`).
- **Behind you**, left of the cab's door, this cab has a plain black block, never seen from a desktop seat. It has a steel panel
  of ours over it.

`kit_cab.py` also wrote the R32s' roll signs into their `<Cab>` lines, which §17.53 had left out.

**Tested** (nobody has tried it in a headset yet): the R160A driving, 455 checks, and as conductor, 212, all passed; with the
pretend headset the basics and a minute of busy hands, no problems. Every other train with a kit passed too, driving, and the R142,
the R211A, an R32 and the R62a as conductor; the last change (`HoldAcross`) was tested on the three trains it touches.

### 17.59 Release 1.5.3 (2026-12-28)

The owner: "release it". It is everything since 1.5.2, §17.58 (aeab02d).

Released as 1.5.3 (tag v1.5.3, 3c899c1) from a clean clone, as 1.5.2 was (§17.57). Checked before publishing: the zip
(1,021 files, 27.4 MB: no settings, logs, creator's pictures or names in it), Setup's own 63 checks, a silent install (10
VR-ready trains, its files equal to the zip's), an installed 1.5.2, 1.5.1 and 1.3.0 that updated themselves to this very
zip and kept their settings, and self-tests from that installed copy, one train at a time: the R160A as driver and as
conductor, the R142 and the R142A (Pre-2020) (1,650 checks, all passed).
After publishing: GitHub's checksum of the zip is the tested one's, and an installed copy that asks GitHub gets 1.5.3.
**Not tried in a real headset**, and the release notes say so.
