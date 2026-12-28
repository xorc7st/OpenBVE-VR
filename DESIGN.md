# OpenBVE VR — design and hand-off

**Start here if you (or your coding agent) are picking this project up.** This page is the short version: what the
project is, how it's put together, what's done, what's next, and the tricks learned the hard way. The full
step-by-step working log, with every decision and measurement, is [docs/DESIGN-LOG.md](docs/DESIGN-LOG.md). The code
refers to its sections as `DESIGN §n`.

Last updated 2026-12-28.

---

## 1. What it is

OpenBVE VR is [OpenBVE](https://github.com/leezer3/OpenBVE) (the open-source train simulator) played in a VR headset,
aimed at NYC Subway trains with 3D cabs. It is built and tested on a **Meta Quest 2 as a PC-VR headset** (Link, Air Link
or Virtual Desktop) through **OpenXR**, at a target of a **locked 72 fps**.

In the headset you:
- **drive with your hands**: grip the cab's handles. NTT cars have one combined handle; SMEE cars have a master
  controller plus a brake handle, used with both hands;
- **press real buttons** that move in and click, and **touch the TOD** (the cab screen) with your finger;
- **walk through the train**, sit down in the driver's seat and get up again;
- **work the doors** from 3D door panels with a **door key** on your belt;
- or play **conductor mode** (every train with a kit): the AI drives, and you stand at the conductor's post in the
  middle of the train. You work the doors, give
  the ready signal, lean out of the window and point at the zebra boards;
- or **driver + AI conductor** (log §17.34): you drive, and an AI conductor opens and closes the doors at stations and
  buzzes you twice when the train is ready; buzz back twice on the cab's BUZZER, then go;
- **change the signs**: wind the roll signs of an SMEE car by hand, or set a program on an NTT car's TOD;
- **take photos** with a camera that hangs on your chest, and give the desktop window a steady picture for videos;
- pick the train, the route and the mode from a **start menu inside the headset**.

Without a headset, or with `/vr` off, it is plain OpenBVE.

## 2. Ground rules (keep these)

These came from the project owner and shaped everything:

1. **Never edit a train's files.** Everything VR-specific about a train lives in a *kit*:
   `assets/VrKit/<exact train folder name>/vr.xml` (plus any models). The build copies it to `bin_release/Data/VrKit/`.
   A train author can also ship a `vr.xml` in the train's own folder, and that is used first (D22). A train in a folder of
   another name gets the kit made for the same cab (log §17.49).
2. **Never change a train's power and brake behaviour.** Example: the R68's `train.dat` says two handles. The VR layer
   maps its one physical handle onto the sim's notches; it does not "fix" the train (log §20).
3. **Keep changes to OpenBVE small and findable.** New code goes in `source/OpenBveVr/` (the OpenXR layer) and
   `source/OpenBVE/Graphics/Vr*.cs` (everything else). Mark every edit to an existing OpenBVE file with an
   `OpenBVE VR` comment (most have one; a few early hooks don't). The full list is `git diff` against the repo's first
   commit, which is upstream OpenBVE unchanged.
4. **The headset is optional.** If OpenXR isn't there or fails, the game carries on in the desktop window.
5. **Decisions D1–D22** are in the table at the top of the log (§0). Notable ones:
   - D18: NTT handle forward = power, back = brake.
   - D19/D20: deadman behaviour.
   - D21: hold the left stick click to sit or stand.
6. **Penalties stay log-only for now.** A missed zebra board is only logged; it may later count against the player.

## 3. How it's built

```
source/OpenBveVr/          OpenXR layer, knows nothing about trains
  OpenXr.cs                hand-written P/Invoke binding (64-bit), only what's needed
  VrSession.cs             instance, session, swapchains, frame loop, eye poses
  VrInput.cs               Touch controllers via OpenXR actions (grip/aim pose, buttons, sticks, haptics)
  GlbSkinnedMesh.cs        loads the hand model (.glb)
  native/openxr_loader.dll Khronos loader (Apache-2.0)

source/OpenBVE/Graphics/   the game side
  VrRenderer.cs            per-eye drawing, mirror, snap turn, walking speed and player size, settings (vr.cfg), stats
  VrHands.cs               hands posed from the controllers
  VrCabHandle.cs           finds the cab's handles by scanning its animations; driving by gripping them
  VrCabKit.cs              reads vr.xml (the per-train kit)
  VrCabShape.cs            knows a train by its cab, whatever its folder is called (the kits' <Cab> lines)
  VrCabButtons.cs          pushable buttons and their clicks
  VrCabLift.cs             lifts a button cap or lamp lens out of a big cab model so it can move
  VrCabTouch.cs, VrTod.cs  touching the TOD; the R142's TOD fitted onto other NTT trains
  VrDoorPanel.cs, VrKey.cs door panels, announcements and chimes; the door key (belt, hips, either hand)
  VrKeySwitch.cs           the modelled key switch put on every keyhole (the panels' own are mostly photos)
  VrRadio.cs               the crew's handheld radio (belt, either hand, put down in the cab, talk button, live screen);
                           nobody is on the air
  VrSurface.cs             the tables, ledges, panels and glass round the player's head, to put the radio down on
  VrRollsign.cs            the SMEE trains' roll signs, wound with the crew's crank: one box turns every car's
  VrFrontSign.cs           the R32s' front sign: a knob on the cab's dial
  VrProgram.cs             the NTT trains' programs: what their signs say, and the R211A's and R160A's own pages on the TOD
  VrRouteSystem.cs         the R142's route system plugin as it runs: read for the signs, and kept in step with a finger
  VrSignDrawing.cs, VrSignFont.cs, VrTodDrawing.cs, VrLivePicture.cs
                           draw those signs and pages from words, on another thread, onto the trains' own plates
  VrAcoustics.cs           what's outside the car, dull and quiet with it shut; tunnels that echo (OpenAL's EFX)
  VrPhoto.cs               the camera on your chest: live screen, photos into the player's Pictures
  VrSteady.cs              the desktop window's steady, level picture, bent out of the left eye's
  VrConductor.cs           conductor mode (AI drives; post in car 5; buzzer signals)
  VrCover.cs               paints something out of a cab's photo where the kit has a real one (the R160A's controller)
  VrWindow.cs, VrZebra.cs  side windows you pull down; pointing at the conductor's boards
  VrPlatformMonitor.cs     OPTO: platform CCTV monitors at every station, live pictures from platform cameras
  VrRouteFile.cs           a route's own VR file, <route>.vr.xml (docs/route-vr-xml.md): points, boards, stations
  VrRouteButtons.cs        punch boxes by the line: caps pushed by a fingertip, setting the points; signs; lamps
  VrCarDoors.cs            cars whose doors the train's files leave standing still borrow the movement of its others
  VrWalk.cs, VrOneBody.cs  walk maps per car; the cab and the car body joined into one space
  VrCord.cs                pull-cord horn (R32)
  VrGrip.cs                one rule for a hand closing on the key, the radio, a cord or a sash: one squeeze, one thing; the
                           light tap when an open hand comes to the key or the radio on the belt
  VrNotice.cs              a line of text in the headset for a few seconds: why what you did didn't work
  VrFlatCab.cs             trains whose cab is only a flat picture: it hangs still, in the cab, at the right place
  VrPreload.cs             every picture on the graphics card before the game starts; the memory that gives back
  VrGuard.cs               memory running out while loading, and crashes inside a driver: back to the start menu, with why
  VrTexArray.cs            "Faster drawing": the scenery from texture arrays (log §17.38, §17.40, §17.44)
  ../../OpenBveApi/Textures/VrSoftMap.cs
                           where a picture is really see-through: what shows only solid places of it is drawn once
  ../../LibRender2/Textures/VrPictures.cs
                           each picture on the graphics card once, squeezed 4 to 1 by the card itself while the game loads
  VrCarCut.cs              the route's rain and beams of light stay out of the car you're in (default.frag, uKeepOut)
  VrIntercom.cs            the PA and crew intercom: your microphone out of the train's speakers while a button is held
  VrReverser.cs            the newer trains' reverser arrow, made from the console's photo; turned by VrCabHandle
  VrMenu.cs                the start menu in the headset; its Settings page; the pause panel in the train (≡ button)
  VrComfort.cs             left-handed sticks, seat height, the vignette
  VrSettings.cs            every headset setting: vr.cfg (and update.cfg) read and written, the settings page's rows
  VrSelfTest*.cs           desktop self-test with fake hands (see §5)
  VrStress.cs, VrStressBasics.cs
                           the stress test, played on the pretend headset (see §5)

assets/VrKit/              per-train kits (vr.xml), shared parts (keys, radio, camera, buttons, click sounds)
assets/VrHands/            hand model (MIT)
vr-dev/tools/              the self-test, stress and Setup test scripts; Blender/Python tools: the keys, the radio, the
                           camera, the signs' letters, click sounds, panel_from_photo
vr-dev/pretend-headset/    a stand-in for the headset's software (its own openxr_loader.dll), for the stress test only
.claude/skills/            agent skill: make a clickable 3D panel from a picture
```

**Frame loop.** `GameWindow.OnRenderFrame` calls `VrRenderer.TryRenderFrame`, which:
1. waits for the headset;
2. updates input, hands, handles, buttons and walking;
3. draws OpenBVE's scene once per eye into the OpenXR swapchain;
4. mirrors the left eye to the window now and then.

The rest of OpenBVE (simulation, AI, plugins, sound) runs unchanged.

**Changes inside upstream OpenBVE** are listed in [Readme.md](Readme.md#what-vr-adds-to-openbve). The biggest are:
- `TrainManager/Car/CarBase.cs`: every car's body shows around the cab, far cars are cheaper, each car has its own
  doors, and partial close works;
- `NewRenderer.cs`: the cab is drawn in the same space as the scenery, not as an overlay;
- `GameWindow.cs`: the VR frame loop and the start menu.

## 4. Status

Latest release: **1.5.3** (2026-12-28, log §17.59): everything below.

| Area | State |
|---|---|
| Stereo, 72 fps, hands, handles (NTT + SMEE), TOD touch, buttons, door panels, walking/sitting | built and tested in the headset |
| Conductor mode, windows, zebra boards, the door key | built and tested in the headset |
| Start menu in the headset | tested once in the headset; works |
| Log §17.21: the menu laser uses the aim pose, two conductor's panels, partial close, conductor mode hides the driver's cab | tested in the headset (2026-12-15) |
| R32 cab clean-up (log §17.24): the car body's fixed copies of the controls and the operator figure taken out of your cab; the reverser key taken by the pinch | built and self-tested, **waiting for a headset retest** |
| Every major headset (log §17.23): bindings for Index, Vive, WMR, Reverb G2, Cosmos, Focus 3, Pico 4; Direct3D 11 hand-over for runtimes without OpenGL; canted-eye culling | built; both paths work on the Quest 2 (D3D 70.6 fps); **not tried on other headsets** |
| Conductor mode and two door panels on every train (log §17.25): R142A, Apex, R211A, the three R32s and the R62a; the R211A's built-in sash lifted out and pulled down; the key no longer pulls out by itself on a moving train | built and self-tested, **waiting for a headset retest** |
| A modelled key switch on every keyhole (log §17.26): escutcheon, rosette with the 3 positions, barrel that turns with the key | built and self-tested, **waiting for a headset retest** |
| OPTO platform CCTV monitors (log §17.28): a pair on a post at every station, live pictures from two platform cameras along the train; looking at them before CLOSE is logged. Off until turned on in Settings (log §17.52) | built and self-tested, **not tried in the headset** |
| Conductor mode now goes to the post on any train and route (log §17.28: the conductor's panel in a far car was left out as a small part) | fixed; **tried in the headset** (R142, (4) to Flatbush, 2026-12-18): at the post from the start |
| The car you're in is drawn in full however you got there, and end doors show in every car (log §17.29: the R142 conductor run, nothing in car 5 worked) | fixed; **tried in the headset** (2026-12-18): walked between cars 4 and 5, the conductor's OPEN, PARTIAL CLOSE and CLOSE work |
| Settings page and pause panel (log §17.31): ≡ (left controller) in the train pauses: Resume, Settings (every vr.cfg setting, also on the start menu), Back to the start menu (the game starts itself again at the menu), Quit | built and self-tested (the panel's clicks, settings saved); **not tried in the headset** (the panel drawn over the cab, the menu button, the restart) |
| Comfort settings, "Faster drawing", window sashes on the R32s, R62a and R211A, the R211A's walk-back, the pause panel no longer showing the loading page (log §17.41) | built and self-tested, **not tried in the headset** |
| Fixes from the 2026-12-23 headset runs (log §17.42): each door column works the cars on your own side of the panel, the R32 Phase II's end cars' doors, one door panel in the R211A's conductor's cab, no invisible wall in the R211A's cab or closed-in spot in the R32's, no picture wall in the R62a, the yellow reach board gone | built and self-tested, **not tried in the headset** |
| The PA on every train, driver's and conductor's cab, spoken into your own microphone; the newer trains' reverser arrow stands up and turns by hand (log §17.43) | built and self-tested with a made-up voice and made-up hands, **not tried in the headset or with a real microphone** |
| Setup picks the newest (log §17.31): a downloaded Setup checks GitHub and installs the newest release instead (it downloads it and hands over to its Setup); new wizard look | built; the hand-over tested silently (1.2.9 → a test 1.3.0 feed); the window looked at; works from the first release that has it |
| Route VR files and punch boxes (log §17.33): `<route>.vr.xml` read with the route (points by name, conductor's boards, stations without monitors, punch boxes); route buttons pushed by a fingertip set the points (refused with a train over them). The yellow reach board is gone (log §17.42) | built and self-tested on a test route (`vr-dev/routes/punchbox-test`), **not tried in the headset** |
| Driver + AI conductor (log §17.34): you drive, the AI conductor opens the doors at the stop, closes them at the departure time with the train's announcement, buzzes the ready signal; you answer on the cab's BUZZER; the driver's door buttons, X/A and the key are off; leaving early is logged only | built and self-tested (R142, R32 Phase I); **not tried in the headset** |
| Review, stress test and bug fixes (log §17.44): over 200 faults found by reviewers and by the tests, fixed in the start menu and loading, the headset going away and coming back, hands and handles, walking, doors and both conductor modes, the PA, route VR files, other trains, Faster drawing, memory and Setup | built, self-tested on every kit train and role, stress-tested on a pretend headset; **not tried in the headset** |
| Pictures squeezed 4 to 1 on the graphics card, each of them once (log §17.46): in play the R142 takes 4 GB of memory instead of 6.5, the R211A 5.3 instead of 8.7 | built and self-tested, measured on the pretend headset; **not tried in the headset** |
| The train whole from outside, with its front and cab (log §17.48) | built and self-tested, seen at the desktop, **not tried in the headset** |
| Trains known by their cab (log §17.49): the same train in a folder of another name has its kit, and R142 [Unionport Yard] the R142's | built and self-tested, **not tried in the headset** |
| The crew's handheld radio (log §17.51): on the belt in every 3D cab and at the conductor's post, held in either hand, put down on the table, a window ledge or against any panel, its talk button, light, sounds and live screen working; it sends nothing. Off until turned on in Settings (log §17.52) | built and self-tested, **not tried in the headset** |
| Roll signs wound by hand on the R32s and the R62a, the R32s' front sign knob, and the door key made after a real one (log §17.53) | built and self-tested, **not tried in the headset** |
| Programs on the R142As and the R211A: their signs light up and show the route, or what is set on the TOD; the R142As' TOD where you see and touch it (it was down in the console, behind a photo of one, in every release so far) (log §17.54) | built and self-tested, **not tried in the headset** |
| Tunnels echo, and what's outside the car is louder with a window open (log §17.55) | built and self-tested without a loudspeaker, **not listened to yet** |
| The camera on your chest and the steady desktop picture (log §17.56). Both off until turned on in Settings | built and self-tested, **not tried in the headset** |
| **The R160A's kit** (log §17.58): its painted controller made real (turn its grip to the window, then it moves), both door panels, windows, signs, the conductor's cab copied into car 5 | built and self-tested, **not tried in the headset** |
| Older batch (log §17.22): door groups (which column works which cars: now log §17.42), the T/O answers any two buzzes, full-screen crash fix, frame-rate cuts (scenery past 350 m, far cars' furniture, cheaper train update) | built and self-tested, **waiting for a headset retest** |

Trains with kits: R142 Route System Update v1.0.1 (the full set, including the conductor's panel), R142A (Pre-2020),
2025 Kawasaki R142A by Apex, Kawasaki R211A 2025, R160A Alstom FIND System, R32 Phase I/II (three folders), and the R62a
Lenox set. Kits are matched by the train's folder name, or else by its cab (log §17.49): R142 [Unionport Yard] has the R142's.

A test route of our own for route VR files: `vr-dev/routes/punchbox-test/` (a straight line, points P1 to a branch,
two stations, a punch box at the first stop; `Punchbox test.vr.xml`).

Test routes: copies of Lexington Ave (4), the A to Coney Island, the 6 (Pelham Bay) and the Franklin Ave Shuttle
with zebra boards at the conductor's window, named `… VR.csv`. Routes aren't in this repo; the board positions are in log §17.14 and §17.21.

**Known issues**
- The R32s' and the R62a's cabs have no left-hand window (a blank wall there), so nothing to pull down on that side.
- The R32's door panel isn't labelled in its photo: its buttons are read as the R62a's labelled panel (above the key
  CLOSE, below it OPEN, bottom row SIGNAL and a spare). Needs the owner's check.
- **Trains with only a flat cab picture** (8 of the 16 on the dev machine) can be looked at, walked through and, with the
  buttons on the controllers, have their doors and reverser worked, but not driven by hand: there is nothing to grip.
  **They aren't a priority** (the owner's word, 2026-12-24): test and improve the trains with a modelled cab.
- **On a route that runs the train the other way round** (`Options.ReverseDirection`) the train's kit is left out, with a
  line in the log: the kits' places are measured for a train that faces forward.
- **Two-handle trains with a hold brake** (none of the kit trains) have no way to set it from the headset.
- **A lever modelled upside down** (its grip under the pivot) would be gripped at the wrong end; no known train has one.
- **The conductor's post** is straight in front of the panel's keyhole, 0.6 m off, whatever stands there: on the R142
  that's in the middle of the driver's desk, with the communication panel 12 cm from your left eye (R211A 27 cm). Half a
  step back towards the window would be better; it needs a try in the headset first (`VrConductor.GoToPost`). The R142's
  driver sits as close to it: the train's own eye point is 5 cm from the panel's stalk.
- **Memory** is what runs out first (log §17.44, §17.46): in play the R32s and the R62a take 2.5 GB, the
  R142 4 (5.2 to load), the R211A 5.3 (7.2 to load); it was 4, 6.5 and 8.7 before the pictures were squeezed. With too little
  the load stops and the start menu says so. Most of what is left is the route and the trains themselves (with the R142 and the
  R211A 3.7 GB before the first picture is loaded).
- Zebra boards sit for one train's post: on the A copy the 8-car R32 stops with the board 2.7 m back, and the 4-car
  Phase II sets find none (they belong on the shuttle).

## 5. Working on it: build, test, look

**Build** (Windows, Visual Studio 2022 or its Build Tools, .NET Framework 4.8 targeting pack):
```
MSBuild.exe OpenBVE.sln -p:Configuration=Release "-p:Platform=Any CPU" -m -v:minimal -nologo
```
The output goes to `bin_release/`, and `assets/**` is copied to `bin_release/Data/`. Search the build output for
`error CS`.

**Self-test without a headset.** This is the most useful tool here. It runs the game on the desktop with fake hands,
grips the handles, presses every button, walks the train, works the doors and the key, and checks the zebra board:
```
OpenBve.exe /vrselftest=1 /route=<route.csv> /train=<train folder> [/vrrole=conductor]
```
It quits by itself (a few minutes). It writes:
- `VR self-test: ok …` / `FAIL …` lines to `log.txt` in OpenBVE's settings folder: `%APPDATA%\openBVE\Settings\`
  by default, or `bin_release/UserData/Settings/` when a `filesystem.cfg` points there (the original dev machine);
- pictures to `VrSelfTest/` in the same folder.

`vr-dev/tools/selftest.sh` wraps this. Run **one train at a time**. After any change, run at least the R142 in both
roles, plus one SMEE train (an R32). `vr-dev/tools/selftest-all.sh "<Train folder>" "<route.csv>"` runs every kit train
in every role (about 1.5 hours) and ends with a table. The test's last line names what the train and route left out.
`/vrselftest=2` runs only the last part, the checks that need no waiting (`VrSelfTestFixes.cs`): half a minute to a minute.

**Stress test without a headset** (log §17.44):
```
vr-dev/tools/stress.sh NAME hands:60:1 "<route.csv>" "<train folder>" [/vrrole=conductor]
```
It copies `bin_release` to the temp folder, puts the pretend headset in the copy, and lets made-up hands play. `basics`
does what a player does first and measures each thing; `hands` grabs, presses, turns, walks and pauses at random;
`headset` loses the headset in every way it can be lost; `menu` works the start menu; `load` raises the eye size and the
scenery until the frames are late; `long` and `trip` play on and watch what piles up; `crash` crashes as a driver would, to
see the start menu come back. The same seed does the same things.
`VR stress:` lines in the log say what went wrong (`PROBLEM`). `PRETEND_SHOTS="folder;3"` before the command saves what
both eyes got every 3 s; `PRETEND_HZ=0` with `load` lets the card run flat out: at 72 a second it slows its clock down, so
the milliseconds say nothing about what it could still take. **Never put the pretend headset's `openxr_loader.dll` in
`bin_release`:** the real headset would no longer be found.

**Setup's own test:** `python vr-dev/tools/test-setup.py <empty folder>` compiles `Setup.cs`, makes two small made-up
releases and installs, updates (with files in use, five at once, after a power cut) and uninstalls them. No internet used.

**Other switches:**
- `/vr=1`: use the headset.
- `/vrrole=conductor`: conductor mode.
- `/vrrole=aiconductor`: driver + AI conductor (you drive, the AI works the doors and signals you).
- `/vrmenu=1`: show the start menu even when a route and train are given.
- `/vrmenupreview=out.png`: draw the start menu to a picture and quit, to check its layout with no headset.
- `/vrmsaa=N`: anti-aliasing samples.
- `/vrmirror=N`: mirror every Nth frame to the window.
- `/vrstats=0|1`: the stats overlay.
- `/vrquestbudget=1`: the Quest budget run (docs/standalone-study.md §7): jumps to 12 stations, logs draw calls, a
  breakdown of what's drawn, the memory and a verdict (`VR quest budget:` lines, and `vrquestbudget.txt`), then quits.
  `vr-dev/tools/questbudget.sh` wraps it. With it: `/vrviewdist=N` (scenery drawn to N m) and `/vrmerge=1` (the
  per-block merge; worse than none, kept for the record, log §17.37), `/vrheap=1` (a heap snapshot by type at the end).
- `/vrtexarray=N` (layer size in px, 256 is the usual; `=0` turns it off): "Faster drawing" of the settings page for one
  run. The static scenery is drawn from texture arrays, one call per mesh, with cut-outs in the solid pass
  (`VrTexArray.cs`, headset view only, log §17.38). Halves the draw calls and the CPU time on Lexington; textures are
  softer at 256 px. Off by default until tested in the headset. The budget run saves each sampled view with it on and
  off (`VrSelfTest/qb-NN-arrays.png` / `-plain.png`).
  Since log §17.40 it also takes see-through faces (a second, blended pass; `/vrseethrough=0` leaves them out), the
  player's train (`/vrarraytrain=0` leaves it out), the cab pass, and emissive and unlit materials.
- `/vrcarcut=0`: lets a route's rain fall inside the car, as it did, to compare.
- `/vrsqueeze=0`: puts the pictures on the graphics card as they are, not squeezed (log §17.46), to compare. The self-test
  compares squeezed pictures with their files for 3 s; `VR_SQUEEZE_SECONDS=60` in the environment is enough for all of them.
- `/vronce=0`: draws every part that has a see-through picture twice, as OpenBVE does, to compare (see *Frame rate* below).
- `/vrbake=FILE.obvrpack`: writes the route pack for the standalone headset (texture layers, meshes, placed objects,
  Rail 0, stations, light and fog, the cab from the driver's seat; `source/VrPack/Pack.cs`, log §17.40). Uses the
  texture-array path; the pack is saved a few seconds in, once the cab has been seen.
- `/vrstress=what[:seconds[:seed]]`: the stress test (above).
- `/vrproblem=TEXT`: the start menu opens with this in red (the game starts itself again with it after a crash or a load
  that failed).
- `/vrpack=FILE.obvrpack`: draws the static scenery from a pack with the pack's own visibility, and the cab pass from
  the pack's cab, as the Quest app does; for checking a pack on the PC (with `/vrquestbudget=1` it is pictured).

**Reading a headset run.** The log (`log.txt` in the settings folder) gets these lines every 10 s:
- `VR stats (10 s): fps, missed frames, CPU/GPU ms, draw calls`;
- `VR average loop (ms): simulation, before eyes, wait for headset, left eye, right eye, mirror…`.

Every `VR:` line is an event: doors, the key, buttons, the conductor, boards. Ask the tester to play, then read the
log. At 72 Hz the budget is 13.9 ms.

**Making a release.** First set the new version in `installers/vr/Setup.cs` (`const string Version`) and commit it:
the game's own version label (start screen, About, crash logs) is read from there at build time (log §17.39). Build
Release from a clean clone (so nothing local slips in) with `-p:DebugType=none -p:DebugSymbols=false` (else every program
file carries the path it was built in, with your Windows user name; the script refuses those), then run
`installers/vr/make-release.sh VERSION <clone>/bin_release`. It packs `OpenBVE-VR-VERSION.zip` in `installers/vr/out/`:
`Setup.exe` (compiled from `installers/vr/Setup.cs` with the .NET Framework's `csc`, no extra tools), `README.txt` and
the game in `OpenBVE VR/`, without `.pdb`s, `UserData` or the R142's `LeftDoorPanel.png` (the installer copies that
from the user's own R142). The other kits' `LeftDoorPanel.png` photos (R32s, R62a, R211A) ship, by the owner's choice (DESIGN-LOG §17.27). Check it before publishing: unzip, `Setup.exe /silent /dir=… /trains=… /routes=…
/noshortcuts`, then `/vrselftest=1` from the installed folder. The installer writes OpenBVE's own `filesystem.cfg`
into the install's `UserData/Settings` (and makes `1.5.0/` there, or OpenBVE won't use that folder and falls back to
`%APPDATA%`), plus `vrmenu.cfg`, and removes the downloaded-file mark from every file it copies. Publish with
`gh release create vVERSION <zip> --latest`: installed copies update from it. The zip's `files.txt` (written by the script)
lists the release's own files: an update removes what the last one had and this one hasn't, and uninstalling removes those
and nothing else. Run `vr-dev/tools/test-setup.py` before a release. **Updates:** the shortcuts run
`OpenBVE VR Setup.exe /launch`, which reads `api.github.com/repos/xorc7st/OpenBVE-VR/releases/latest` (4 s limit),
compares its tag with the install's `version.txt`, and if newer downloads the release's `OpenBVE-VR-*.zip` asset,
lays the new game out whole next to the old one and swaps them file by file (UserData and files that aren't ours kept; one
that's stopped half-way is put back or finished at the next start), moves its own running exe aside to `*.old` (deleted next
run) and puts the new `Setup.exe` in its place. So every release must keep that zip name and layout, and a tag that reads as a
higher version. Test with `/update /yes` on an install whose `version.txt` says an older version. **A fresh download
of an older Setup** asks the same address when its window opens (8 s); if the newest is newer than itself it offers
that one (chosen by default), downloads and unpacks it to `%TEMP%\OpenBVE-VR-update-<process>`, and starts its `Setup.exe
/handoff "/dir=…" "/trains=…" "/routes=…" /desktop= /start=`, which installs straight away. `/silent … /latest` does the
same without windows. Test it offline with `OPENBVEVR_FEED=<a JSON file like GitHub's releases/latest>` whose
`browser_download_url` is a local zip.

## 6. Tricks and tips (learned the hard way)

**Rendering and OpenGL**
- OpenBVE's renderer **caches GL state**: the current shader (`Renderer.CurrentShader`), the last bound texture, the
  VAO and the uniforms (`Shader.cs` skips values that haven't changed). Anything that draws its own GL must **save
  and restore** the program, texture, VAO and buffer around it, or the next OpenBVE draw silently uses the wrong
  state. `VrMenu.Draw` shows how.
- Depth is reversed (1 near, 0 far, float depth, clip control 0..1) so distant scenery doesn't flicker. Keep that in
  mind for any new depth test.
- The cab is no longer a separate overlay pass. It shares the scenery's depth (D17), which is why the car body's own
  copy of the cab is **cut away where it overlaps the 3D cab** (`VrOneBody`). Otherwise you get z-fighting. From outside,
  and at the desktop without a headset, the uncut body shows (`VrOneBody.ShowCut`, log §17.48), or the train has no face.

**Frame rate**
- The cost is **animated objects, not triangles**. The R142 has about 2,000 animated parts per car (strip-map dots,
  signs, lights) at about 0.35 µs each. Only the car you're in, and the next one when you're near its end, keep their
  small parts (`CarBase.VrDetailReach`). Measure with `VR average loop`, not with guesses.
- Only cars within `NearCarReach` of you are updated (`CarBase.VrNearCar` / `VrCarReach`). **Anything that needs a
  far car's position must force an update.** Conductor mode does this until you reach the post
  (`VrConductor.PostPending`); without it you were never moved to car 5.
- Hiding many objects: use the batched hide in `ObjectLibrary` (one pass a frame), not one list scan per object.
- OpenBVE takes a part for see-through when its picture has one half-clear dot *anywhere*, and draws it twice: nearly all of
  a train, whose pictures are cut-out photos. `VrSoftMap` (made as a picture goes to the card) says what a part really
  shows of it, and only glass, shadows and glows stay among the see-through ones (log §17.44).
- A picture's name on the card can be a view of another picture's (`VrPictures`, log §17.46), squeezed and with a fixed size.
  **Never write into one that came from a file**: make a new one. Let go of pictures through `TextureManager.UnloadTexture`
  only, or the squeezed one behind it stays.

**Cabs and kits**
- **Lifted parts are found by name.** A button cap lifted out of a cab model becomes the part
  `"vr-lift:" + name + "#" + control`. Two panels with the same button names once shared caps, so the left panel's
  buttons were dead. The self-test check "every button has a place of its own" catches this.
- To make a flat, painted panel into a clickable 3D one, use `vr-dev/tools/panel_from_photo/` and the skill in
  `.claude/skills/panel-from-photo/`. The R142's left door panel was made this way from its `MDC.png`.
- **A cab that only paints its controls** (the R160A): make the real one (`vr-dev/tools/make_r160a.py`), put it there with
  `<Attach>`, and paint the flat one out with `<Cover>`. In an `.animated` file's function a minus straight after another
  sign (`* -0.07`) isn't read, and the part just stands still: write `0 - …`.
- `vr.xml` reference: the comment block at the top of `VrCabKit.cs` lists every element (Attach, Button, Lamp, Doors,
  DoorPanel, Conductor, Window, Tod, Cord, …). The R142's `vr.xml` is the most complete example. When a kit is made, or
  names another part of the cab, run `python vr-dev/tools/kit_cab.py "<Train folder>"`: it writes the `<Cab>` lines the train
  is known by, and the self-test checks them.
- The R142's own plugin (`BVEC_ATS.dll`) loads helper DLLs from its own folder. That needs
  `PluginAssemblyResolver.cs`, because OpenBVE's `Assembly.LoadFile` doesn't look there.
- Coordinates: OpenXR play space is x right, y up, **z back**. An OpenBVE car frame is x right, y up, **z forward**,
  with its origin midway between the axles. `VrWalk.ToCar` / `FromCar` convert.

**Doors**
- The R142's door animations use `leftdoors`/`rightdoors`, which normally mean *any* car's doors. Partial close and
  per-half doors need each car to follow **its own** doors (`CarBase.VrOwnDoors`).
- The CLOSE sequence on the R142 is the "stand clear" announcement, then the chime, then the doors, 6.8 s in all.
  Each kit names its own announcement file.

**Conductor mode and zebra boards**
- On the R142 the conductor's post is in car 5 (index 4, a reversed A car, so its panel is mirrored and its door sides
  are swapped), 77.42 m behind the train's front. Each kit names its post's car (`<Conductor car>`), and whether that
  car runs reversed (`mirror`) when its model can't tell. Pick the cab at the middle of the train: on the R62a, whose
  cars all have their cab at the front, that is car 6.
- A conductor's panel's columns split at its keyhole, or at `middle=` where the key switch sits over a column.
- Zebra boards are found by **file name**: a CSV/RW free object whose file contains `conductorsboard`,
  `conductor board` or `zebra`, placed on rail 0. Place the board's *middle* at the stop marker minus the post's
  distance back.
- The AI leaves 6 s after the doors shut even without the buzzer signal. Otherwise a tester who pulled the key could
  hold the train forever.
- When editing a CSV route: a line with no distance carries on at the previous line's distance. Make sure every
  inserted line is followed by one that starts with its own distance.

**Testing habits**
- Self-test after every change, one train at a time. Add a check for every bug fixed (see `VrSelfTest.cs` stages).
- Get the player's feedback before switching them into a mode or a test. Ask what felt wrong, then launch.
- The tester's hardware for the numbers above: RTX 3060 Ti, 16 GB RAM, Quest 2 over Link.

## 7. What's next

**First: a headset try of 1.5.3** (log §17.41 to §17.58; it was released without one, as 1.5.0 to 1.5.2 were). What only a headset can tell: a handle held while you turn the view, walk or the train takes a curve stays put and still feels right (its
notches and spring back are unchanged); the hand on a key looks like a hand; sounds come from where they are when you turn
round; the headset off for 3 s pauses, on again shows the pause panel; the R211A's horn buttons; the PA after the first stop
and on the move; the small notices that say why something was refused; the Franklin shuttle's rain stays outside. `VR stats`
in the log for the frame rate, with "Faster drawing" on and off. Since 1.5.1: the squeezed pictures (log §17.46). Signs,
the operator display's small text and glass should look as before. New in 1.5.2: point 14 below; in 1.5.3: point 15.

In rough order (log §17.1 has the full step table):
1. **Headset retest of the §17.22 batch**: door groups by column, the buzzer, full screen in the menu, frame rate
   looking down the El.
2. **Other headsets**: any headset a tester has besides the Quest 2 (log §17.23).
3. **Frame rate**, if it falls short in the headset: draw both eyes in one call (instanced stereo). (Memory, which gave way
   first, has room again since the pictures are squeezed, log §17.46.)
4. **Headset try of §17.34** (driver + AI conductor): the conductor's buzzes heard in the cab, answering on the BUZZER,
   the doors at each stop; the owner's word on what's guessed (no key for the driver, leaving early only logged).
5. **Headset retest of §17.25**: conductor mode and both door panels on each train; the R211A's window.
6. **Step 13**: TOD programs and B Division. The programs and the signs are built (log §17.54); the announcements of the
   lettered lines aren't: whose recordings is the owner's to say (log §17.41).
7. **Headset try of §17.31**: the pause panel over the cab (≡), each setting live, Back to the start menu and on to
   another train or route.
8. **Headset try of §17.41**: the comfort settings (sticks swapped, seat height, vignette), "Faster drawing" on and off
   over Link (frame rate and how soft the textures look), and the new window sashes on the R32s, the R62a and the R211A.
9. **Step 15**: OPTO (one-person operation): the platform monitors are built (log §17.28; *OPTO cameras* in Settings, off
   by default, and 5 to 7 ms a picture on the R142 with the pretend headset, §17.52); next, a headset try (the
   log's `platform monitors: n picture(s) in 10 s, x ms each` gives their cost) and the owner's word on the procedure.
10. **Headset try of §17.33**: push a punch box's caps from the cab window; is the window reach right. Then
   RouteBuilder Studio's routes with their own `.vr.xml`.
11. **Headset retest of §17.42**: the door buttons on both walls of the conductor's cab, the R32's first car, walking out
   of and back into the R211A's cab, the R62a's aisle.
12. **Headset try of §17.43**: the PA on each train with a real microphone (is it loud enough, does it echo from the
   headset's speakers), and the reverser arrow: is the trigger pinch easy to find next to the handle, is 20 degrees of
   wrist right for a position.
13. **Headset try of §17.51**: the radio (turn it on in Settings): is it easy to find on the belt by the light tap, does it lie right in each hand,
    can the screen be read, is the talk button where the finger is; does it stay where you put it (table, window ledge,
    panel), or does it hold on where you didn't mean it to.
14. **Headset try of §17.53 to §17.56**: the crank (is the fist right, does a third of a turn a reading feel right, is the
    hole easy to find), the knob on the R32s' dial, setting a program with a finger, how loud the echo and an open window
    are, the camera (does it hang out of the way, is the screen big enough, what does it cost in frames), and a video of the
    desktop window with the steady picture.
15. **Headset try of the R160A** (log §17.58): does the controller of ours feel right in the hand (turning its grip before it moves) and beside the arrow, are
    the door panels at the right depth, does anything show where the painted levers were.
16. **Step 16**: merge into OBND. Then the crew's radio gets OBND's radio behind it (channels on its screen, voices; log
    §17.51), in OBND's own program. **Step 17**: decide whether to go standalone on the Quest. The study is in
   [docs/standalone-study.md](docs/standalone-study.md) (log §17.36): possible, Quest 3 / 3S first, the engine ported to
   Android plus a PC-side route bake. S0 (the PC test, log §17.37) passed on paper. S0b (log §17.38) built texture
   arrays and cut-outs in the solid pass (`/vrtexarray=1`) and measured them: median 412 → 178 draw calls both eyes,
   most 556 → 286 (143 with multiview: PASS; 254 at 250 m). 2.0 of the 2.7 GiB live data is decoded texture pixels
   kept by `ByteArrayOrigin`. 2026-12-21 overnight (log §17.40): a route pack format and bake (`/vrbake`, `/vrpack`,
   `source/VrPack/`), and a Quest app (`quest/`) that builds to an APK and rides a pack in the cab; not run on a
   headset; the OpenXR loader for Android is in `quest/lib/` (gitignored). The texture-array path
   now also takes see-through faces, the train, the cab, emissive and unlit (Lexington 172/202 both eyes). Next: the
   APK on a Quest; `/vrtexarray=1` over Link; the owner's answers (headset, sideload or store, routes).

Open questions for the owner are in log §21 (SMEE brake positions, deadman type, TOD functions, B Division lines).
