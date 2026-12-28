# OpenBVE VR

**Drive and conduct NYC Subway trains in virtual reality.** OpenBVE VR is
[OpenBVE](https://github.com/leezer3/OpenBVE), the open-source train simulator, with a VR layer added. Put on a
headset and you stand in the 3D cab with your own hands. It uses standard OpenXR, so it is meant for every major PC-VR
headset: Meta Quest and Rift, Valve Index, HTC Vive, Windows Mixed Reality and Reverb G2, Pico, Pimax and others
(made on a Meta Quest 2 over Link; the list is in [INSTALL.md](INSTALL.md)).

- **Drive with your hands.** Grip the real handles in the cab: one hand on an NTT combined handle (R142, R142A,
  R211A, and the R160A, whose handle you turn before it moves), both hands on an SMEE car's master controller and brake (R32, R62a).
- **Press real buttons** that move in and click, and **touch the TOD** screen with your fingertip.
- **Walk the train.** Get up from the seat, walk back through the cars, and hold a button to sit down again.
- **Work the doors** from 3D door panels with a door key you take off your belt, with the "stand clear of the closing
  doors" announcement and chime.
- **Conductor mode.** The AI drives. You stand at the conductor's post in car 5, open and close the doors (each
  half of the train, or a partial close), signal the operator with the buzzer, pull the window down, lean out, and
  point at the zebra boards.
- **Driver + AI conductor.** You drive; an AI conductor opens and closes the doors at each stop and buzzes you twice
  when the train is ready. Buzz back twice on the cab's BUZZER, then go.
- **Talk to your passengers.** Hold the cab's PA button in and speak: your own voice comes out of the ceiling speakers
  of every car. The microphone is on only while you hold it.
- **Change the signs.** Wind the roll signs of the R32s and the R62a by hand with the crew's crank, or set a program on
  the TOD of the newer trains: every car's signs follow.
- **Hear where you are.** Tunnels echo, and the train is louder with the window open.
- **Take pictures.** A camera on your chest puts photos in your Pictures folder, and a steady desktop picture makes your
  videos watchable. Off until you turn them on in Settings.
- **A start menu inside the headset** to pick the train, the route and driver, driver + AI conductor, or conductor.
- **The headset's own frame rate** (72 fps on a Quest 2), on a mid-range PC (RTX 3060 Ti).

Without a headset it's still the normal OpenBVE.

> **Status:** early and "semi working". Tested by one person on a Quest 2, with the trains listed in
> [INSTALL.md](INSTALL.md); other headsets are supported but not tested yet. Expect rough edges.

## Get started

- **[Download the latest release](https://github.com/xorc7st/OpenBVE-VR/releases/latest)**: unzip, run `Setup.exe`,
  choose your train and route folders.
- **[INSTALL.md](INSTALL.md)**: the installer, building it yourself, set up the headset, play, the controls, settings and troubleshooting.
- **[DESIGN.md](DESIGN.md)**: for developers and coding agents picking up the work: how it's built, what's done,
  what's next, and tips learned the hard way.
- **[docs/DESIGN-LOG.md](docs/DESIGN-LOG.md)**: the full step-by-step build log with every decision.

## What VR adds to OpenBVE

The first commit in this repo is upstream OpenBVE exactly as cloned (`leezer3/OpenBVE` at `5de4eb4`, 2026-12-10).
Everything after it is the VR work, so `git diff <first commit>` shows every change. Most edits to upstream files carry
an `OpenBVE VR` comment, so `grep -rn "OpenBVE VR" source` finds them.

### New code

| Where | What |
|---|---|
| `source/OpenBveVr/` | A new project that talks to the headset through **OpenXR**: the session and the per-eye frames (`VrSession`), the controllers of every major headset (`VrInput`), the Direct3D 11 hand-over for runtimes without OpenGL (`D3D11Bridge`), a small hand-written OpenXR binding (`OpenXr`), the hand model loader (`GlbSkinnedMesh`) and the Khronos OpenXR loader DLL |
| `source/OpenBVE/Graphics/VrRenderer.cs` | Draws the scene once per eye into the headset; mirror, snap turn, walking speed, player size, settings, performance stats |
| `VrHands.cs` | Your hands, posed from the controllers |
| `VrCabHandle.cs` | Finds a cab's handles by scanning its animations, and lets you drive by gripping them (NTT and SMEE) |
| `VrCabKit.cs`, `VrCabShape.cs` | Reads a train's `vr.xml` kit, which describes its VR parts without touching the train's files; knows a train by its cab, whatever its folder is called |
| `VrCabButtons.cs`, `VrCabLift.cs` | Pushable buttons and lamps, including ones lifted out of a single big cab model |
| `VrCabTouch.cs`, `VrTod.cs` | Touching the TOD; the R142's TOD fitted onto other NTT trains |
| `VrDoorPanel.cs`, `VrKey.cs` | Door panels with announcements and chimes; the door key (belt, either hip, either hand, OFF/ON/CREW) |
| `VrConductor.cs`, `VrWindow.cs`, `VrZebra.cs` | Conductor mode; side windows you pull down; acknowledging zebra boards |
| `VrAiConductor.cs` | Driver + AI conductor: the AI works the doors at stations and gives you the ready signal |
| `VrWalk.cs`, `VrOneBody.cs` | Walking through the train with walls; the cab and car body made one space (no z-fighting) |
| `VrCord.cs` | The R32's pull-cord horn |
| `VrIntercom.cs` | The PA and the crew's intercom: your microphone out of the train's speakers while a button is held in |
| `VrRadio.cs`, `VrSurface.cs` | The crew's handheld radio on your belt: either hand, talk button, live screen, and it stays where you put it down in the cab. Off until you turn it on in Settings; it sends nothing yet |
| `VrRollsign.cs`, `VrFrontSign.cs` | The R32s' and the R62a's roll signs, wound by hand with the crew's crank; the knob on the R32s' front sign dial |
| `VrProgram.cs`, `VrRouteSystem.cs`, `VrTodDrawing.cs` | The newer trains' programs: set on the TOD, shown on every sign |
| `VrSignDrawing.cs`, `VrSignFont.cs`, `VrLivePicture.cs` | Draws those signs as the train goes, on another thread |
| `VrAcoustics.cs` | Tunnels that echo; what's outside the car is dull with the windows shut and louder with one open |
| `VrPhoto.cs`, `VrSteady.cs` | The camera on your chest; the desktop window's steady, level picture for videos |
| `VrReverser.cs` | The newer trains' reverser arrow, made from their own console photo so it stands up and turns by hand |
| `VrRouteFile.cs`, `VrRouteButtons.cs` | A route's own VR file (`<route>.vr.xml`, see [docs/route-vr-xml.md](docs/route-vr-xml.md)): named points, conductor's boards, stations without monitors, and punch boxes whose buttons set the points |
| `VrMenu.cs`, `VrSettings.cs`, `VrComfort.cs` | The start menu in the headset, its Settings page and the pause panel; sticks swapped, seat height, dark edges while you move |
| `VrKeySwitch.cs`, `VrCarDoors.cs` | A modelled key switch on every keyhole; cars whose doors the train's files leave standing still borrow the movement of its others |
| `VrPlatformMonitor.cs` | Platform camera monitors at every station (OPTO), with live pictures. Off until you turn them on in Settings |
| `VrGrip.cs`, `VrNotice.cs` | One rule for what a closing hand takes, and the tap it feels at the belt; a line of text in the headset that says why something was refused |
| `VrFlatCab.cs` | Trains whose cab is only a flat picture: it hangs still, in the cab, at the right place |
| `VrPreload.cs`, `VrGuard.cs` | Every picture on the graphics card before the start; memory that runs out, or a crash in a driver, ends at the start menu with the reason |
| `VrTexArray.cs`, `OpenBveApi/Textures/VrSoftMap.cs` | "Faster drawing"; where a picture is really see-through, so that most of a train is drawn once and not twice |
| `LibRender2/Textures/VrPictures.cs` | Each picture on the graphics card once, squeezed 4 to 1 by the card itself while the game loads |
| `VrCarCut.cs` | The route's rain and beams of light stay out of the car you're in |
| `VrSelfTest*.cs` | An automatic test that plays the train on the desktop with fake hands (`/vrselftest=1`) |
| `VrStress.cs`, `VrStressBasics.cs`, `vr-dev/pretend-headset/` | A stress test, played on a stand-in for the headset's software (`vr-dev/tools/stress.sh`) |
| `source/VrPack/`, `quest/` | The start of a standalone Quest app and the route packs it draws; it builds, but hasn't run on a headset yet |
| `OpenBveApi/FunctionScripts/VrVariables.cs` | Animation variables so VR buttons, levers and doors move a train's models |
| `RouteManager2/ConductorBoard.cs` | The zebra boards a route places |
| `RouteManager2/VrPlacedObject.cs` | Where the route put the models its VR file names (punch boxes, boards) |
| `TrainManager/SafetySystems/Plugin/PluginAssemblyResolver.cs` | Lets a train plugin load the helper DLLs next to it (the R142 needs it) |

### Changes inside OpenBVE's existing files

| Area | File | Change |
|---|---|---|
| Start-up | `OpenBVE/System/Program.cs`, `Program/CommandLine.cs` | `/vr`, `/vrrole`, `/vrselftest`, `/vrmenu`, `/vrmenupreview`, `/vrgraphics`, `/vrmsaa`, `/vrmirror`, `/vrstats`; the headset menu instead of the desktop one |
| Main loop | `OpenBVE/System/GameWindow.cs` | Hands each frame to the VR renderer; start menu and loading bar in the headset; frame timing |
| Rendering | `OpenBVE/Graphics/NewRenderer.cs` | The cab shares the scenery's depth instead of being an overlay; per-eye view; hands drawn |
| | `LibRender2/BaseRenderer.cs` | Reversed float depth, so distant scenery doesn't flicker; each shape sent to the graphics card once, not once for every place it stands |
| | `LibRender2/Shaders/Shader.cs`, `assets/Shaders/default.frag` | Skips sending uniforms that haven't changed; the box the route's rain is kept out of |
| | `LibRender2/Textures/TextureManager.cs` | Mipmaps and anisotropic filtering in VR (sharper TOD text); every picture loaded in advance, and handed to `VrPictures` to share and squeeze |
| | `OpenBveApi/Textures/Textures*.cs` | A picture's decoded copy is let go once it's on the graphics card, and read from its file again if needed |
| | `LibRender2/Objects/ObjectLibrary.cs` | Hides many objects in one pass; parts that show nothing half see-through are drawn once |
| | `Plugins/Texture.BmpGifJpegPngTiff/Plugin.cs` | JPEGs that start with a colour profile load too |
| Sound | `OpenBVE/Audio/Sounds.cs`, `Sounds.Update.cs` | Sounds stand still while the game is paused; heard from your head as it's turned; each goes through `VrAcoustics`; a button's sound is read before its first press |
| Stations and jumps | `TrainManager/Train/TrainBase.TrainMovement.cs`, `Station.cs`, `RouteManager2/Stations/RouteStation.cs`, `Route.CsvRw/CsvRwRouteParser.ApplyRouteData.cs` | Stations work from a branch track; a jump puts the train, the points and the sky on the right track |
| Other trains | `TrainManager/Train/TrainBase.Physics.cs` | A train that follows yours no longer starts inside it |
| Train plugins | `TrainManager/SafetySystems/Plugin/NetPlugin.cs`, `Plugin.cs`, `ProxyPlugin.cs` | An error over a key or the horn, or a helper program that has died, no longer ends the game |
| Crashes | `OpenBVE/System/Functions/CrashHandler.cs` | The report is written first; in the headset, back to the start menu |
| Trains | `TrainManager/Car/CarBase.cs` | Every car's body shows around the cab; far cars drop their small parts; each car follows its own doors; partial close |
| AI | `OpenBVE/Game/AI/AI.SimpleHuman.cs` | In conductor mode the AI leaves the doors to you and waits for your signal (or 6 s) |
| Animation | `FunctionScripts.cs`, `OpenBveApi/FunctionScripts/FunctionScript.cs`, `Instructions.cs` | VR variables for animated objects; per-car doors |
| | `AnimatedObject.cs`, `Plugins/Object.Animated/Plugin.Parser.cs` | Remember which file each cab part came from, so a kit can name it |
| Routes | `Plugins/Route.CsvRw/…ObjectLoader.cs`, `Structures/Route/FreeObject.cs`, `RouteManager2/CurrentRoute.cs` | Notice zebra boards in a route by their file name; note where the route puts the models its VR file names |
| | `RouteManager2/Tracks/Switch.cs` | The rails a set of points can be set to, readable (`AvailableTracks`), so a punch box sets them the way asked |
| | `OpenBVE/System/Loading.cs` | Read the route's VR file before the route, apply it after |
| Small hooks | `LibRender2/Camera/Camera.cs`, `openGL/FrameBufferObject.cs`, `Shadows/*.cs` | Move the camera to each eye without redoing visibility; shadow and picking passes return to the eye's framebuffer, not the window |
| | `OpenBVE/Game/World.cs` | In VR your real head does the tilting: the view no longer pitches and rolls with the car |
| | `OpenBVE/System/Loading.cs`, `TrainManager/SafetySystems/Plugin/Plugin.Functions.cs` | The R142's TOD plugin on other NTT trains; plugins find their helper DLLs |
| | `OpenBVE/Game/Game.cs`, `Route.CsvRw/CsvRwRouteParser.cs` | Reset the zebra board list (and the VR file's model places) per route |
| | `ObjectViewer/…`, `RouteViewer/…` | Keep the two viewer tools building with the new animation variables |
| Build | `OpenBVE.sln`, `OpenBve.csproj`, `TrainManager.csproj`, `OpenBveApi.csproj`, `RouteManager2.csproj` | The new project and files; `assets/**` copied into `Data/` |

### Content

| Where | What |
|---|---|
| `assets/VrKit/<train>/vr.xml` | Per-train VR kits (R142, R142A ×2, R211A, R160A, R32 ×3, R62a): handles, buttons, lamps, door panels, key, windows, conductor's panel, TOD |
| `assets/VrKit/Common/` | The door key, the roll signs' crank, the radio and the camera, pushable light buttons, click sounds (all made for this project) |
| `assets/VrHands/` | The hand model (WebXR generic hand, MIT) |
| `vr-dev/tools/` | The test scripts; Blender and Python tools: the key, the radio, click sounds, `panel_from_photo` (turns a panel picture into a clickable 3D panel) |
| `.claude/skills/panel-from-photo/` | The same panel tool as a skill for coding agents |

No train files are changed, and none are included.

## Credits and licences

- OpenBVE: its authors and contributors, see [Readme.OpenBVE.md](Readme.OpenBVE.md) and `licenses/`.
- OpenXR loader: Khronos Group, Apache-2.0 (`source/OpenBveVr/native/openxr_loader.LICENSE.txt`).
- Hand model: WebXR Input Profiles generic hand, MIT (`assets/VrHands/LICENSE.md`).
- Trains and routes are by their own authors and are not part of this repo. The kits only describe where the VR parts
  are on them.
