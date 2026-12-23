# Installing OpenBVE VR

## The quick way: download it

1. Download **`OpenBVE-VR-<version>.zip`** from the [latest release](https://github.com/xorc7st/OpenBVE-VR/releases/latest)
   and **unzip the whole thing** (don't run it from inside the zip).
2. Run **`Setup.exe`**. It isn't signed, so Windows may say "Windows protected your PC": click **More info → Run anyway**.
3. Choose your OpenBVE **Train folder** and **Route folder** (it finds them itself if it can). The list shows which of
   your trains are VR-ready.
4. Click **Install**. It installs for you only (no admin), into `%LOCALAPPDATA%\Programs\OpenBVE VR`, with Start menu
   and desktop shortcuts. It also copies the R142's second door panel picture from your own R142 (step 2 below).
5. Set up the headset ([step 4](#4-set-up-the-headset)) and play ([step 5](#5-play)).

**Updates come from GitHub by themselves.** The **OpenBVE VR** shortcut checks this repo's latest release first (it
gives up after 4 s, so offline it just starts the game). If there's a newer one it asks, downloads it, installs it over
the old one (keeping your settings and folders) and starts the game. **Start menu → OpenBVE VR → Check for Updates**
checks on demand. To stop the check at start-up, put `check=0` in `UserData\Settings\update.cfg` in the install folder.

Later: **Start menu → OpenBVE VR → Train and Route Folders** changes the folders; **Uninstall OpenBVE VR** (or
Windows Settings → Apps) removes it. Your trains and routes are never touched. The installed copy keeps its settings
and log in its own `UserData\Settings` folder, apart from a normal OpenBVE's.

For a script: `Setup.exe /silent /dir=FOLDER /trains=FOLDER /routes=FOLDER [/noshortcuts]` (writes `setup.log`).

## Building it from source

This takes about 15 minutes the first time. Building yourself needs Visual Studio's tools and Git (below); the
download doesn't.

## What you need

- **Windows 10 or 11, 64-bit**, with a graphics card that runs PC-VR. It was built on an RTX 3060 Ti with 16 GB RAM;
  slower cards may not hold the headset's frame rate (72 fps on a Quest 2, 90 on most others).
- **A PC-VR headset with OpenXR**, and its controllers (hand tracking isn't supported yet). It is made and tested on a
  **Meta Quest 2** over **Quest Link**. It talks only standard OpenXR, so the other major headsets should work too;
  these haven't been tested yet:

  | Headset | Runtime to make active (step 4) | Controllers |
  |---|---|---|
  | Meta Quest 1/2/3/3S/Pro, Rift S | Meta Quest Link (cable or Air Link), Virtual Desktop, or SteamVR | Touch |
  | Valve Index, Bigscreen Beyond | SteamVR | Index (Knuckles) |
  | HTC Vive, Vive Pro | SteamVR | Vive wands |
  | HTC Vive Cosmos, Focus 3, XR Elite | VIVE's PC app or SteamVR | Cosmos / Focus 3 |
  | HP Reverb G2, Samsung Odyssey, other Windows Mixed Reality | Windows Mixed Reality, or SteamVR | WMR / Reverb G2 / Odyssey |
  | Pico 4, Pico Neo 3 | PICO Connect / Streaming Assistant (SteamVR), or Virtual Desktop | Pico (shows as Touch on SteamVR) |
  | Pimax, Varjo | Pimax / Varjo's runtime, or SteamVR | the headset's own, or Index |

  Runtimes that don't take OpenGL (Windows Mixed Reality's own, Virtual Desktop's VDXR) get the picture through
  Direct3D 11 instead; that needs a driver that shares OpenGL with Direct3D (NVIDIA, AMD and Intel do).
- **Visual Studio 2022** (Community is fine) or the free **Build Tools for Visual Studio 2022**, with the
  **.NET desktop build tools** workload and the **.NET Framework 4.8 targeting pack**.
- **Git**, to download the source.
- **OpenBVE trains and routes.** None are included: they belong to their authors. The VR kits are made for these
  NYC Subway trains, and a kit is picked by the train's **exact folder name**:

  | Train folder | Cab type | What works |
  |---|---|---|
  | `R142 Route System Update v1.0.1` | NTT | everything: handle, TOD, buttons, both door panels, key, conductor mode |
  | `R142A (Pre-2020)` | NTT | handle, TOD, buttons, door panel, key |
  | `2025 Kawasaki R142A by Apex` | NTT | handle, TOD, buttons, door panel, key |
  | `Kawasaki R211A 2025` | NTT | handle, TOD, buttons, door panel, key |
  | `1989-1994 R32 Phase II`, `1994-1996 R32 Phase II`, `2007-2010 R32 Phase I` | SMEE | two-handed driving, horn cord, buttons |
  | `1994 - 2001  R62a [Lenox Set]` | SMEE | handles, buttons |

  Any other train with a **3D cab** still loads in VR: you can look around, walk the train and use your hands. But its
  handles and buttons only work if it has a kit (see [DESIGN.md](DESIGN.md) for how to make one). Trains with only a
  2D panel have nothing to touch.

## 1. Get the source and build it

Open PowerShell in the folder where you want the source:

```powershell
git clone https://github.com/xorc7st/OpenBVE-VR.git
```
```powershell
cd OpenBVE-VR
```

Download the NuGet packages OpenBVE uses (the first time only; it needs the internet). Use the MSBuild that came
with Visual Studio; this is its default path for the Build Tools:

```powershell
& "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe" OpenBVE.sln -t:Restore -p:RestorePackagesConfig=true -v:minimal -nologo
```

Then build it:

```powershell
& "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe" OpenBVE.sln -p:Configuration=Release "-p:Platform=Any CPU" -m -v:minimal -nologo
```

With Visual Studio Community, the path has `Community` in place of `BuildTools`. Or open `OpenBVE.sln` in Visual
Studio, pick **Release**, and use **Build → Build Solution**.

The game ends up in **`bin_release\`** (`OpenBve.exe`), with the VR kits in `bin_release\Data\VrKit\`.

## 2. One file to copy (R142 only)

The R142's second door panel (on the left wall) is made from the R142's own panel picture. That picture belongs to the
train's creator, so it isn't in this repo. Copy it from your own copy of the train (change the first path to where your
trains are):

```powershell
Copy-Item "C:\path\to\OpenBVE\Train\R142 Route System Update v1.0.1\3D  cab\MDC.png" "bin_release\Data\VrKit\R142 Route System Update v1.0.1\LeftDoorPanel.png"
```

Without it the left panel still works, but it is blank grey.

## 3. Tell the start menu where your trains and routes are

OpenBVE keeps its settings and its log in **`%APPDATA%\openBVE\Settings\`** (paste that into Explorer's address bar).
If you've set OpenBVE up with a `filesystem.cfg` that moves them, they're wherever that points, often
`bin_release\UserData\Settings\`. Below, "the settings folder" means that folder. Run the game once first if it
doesn't exist yet.

Create `vrmenu.cfg` in the settings folder with your two folders (change the paths):

```
trainFolder=C:\path\to\OpenBVE\Train
routeFolder=C:\path\to\OpenBVE\Railway\Route
```

The menu remembers your last train, route and mode in this file from then on. If you skip this step, it uses
OpenBVE's own default folders.

## 4. Set up the headset

Start the headset's PC app and make it the **active OpenXR runtime** (only one can be):

- **Meta Quest / Rift (Link or Air Link):** in the Meta Quest Link app, **Settings → General → OpenXR Runtime → Set
  Meta Quest Link as active**.
- **SteamVR (Index, Vive, Pico, Bigscreen, and any headset through SteamVR):** in SteamVR, **Settings → OpenXR →
  Set SteamVR as OpenXR runtime** (on older versions: Settings → Developer).
- **Virtual Desktop (Quest, Pico):** in the Virtual Desktop Streamer, choose **OpenXR runtime: VDXR** (or let it use
  SteamVR).
- **Windows Mixed Reality (Reverb G2, Odyssey…):** the Mixed Reality Portal sets its runtime itself. Windows 11 24H2
  removed WMR; there, use SteamVR with the "Windows Mixed Reality for SteamVR" add-on.
- **Pimax, Varjo, VIVE:** their own PC app's OpenXR setting, or SteamVR.

The log (`VR:` lines) says which runtime and headset it found, and which controller profile each hand uses.

## 5. Play

Double-click **`Start OpenBVE VR.bat`** in the repo folder, or run `bin_release\OpenBve.exe /vr=1`, then put the
headset on.

- **The start menu** appears in front of you. Point with either controller and pull the trigger to choose a
  **train**, a **route**, and **Driver**, **Driver + AI conductor** or **Conductor** (the last two are only offered
  for trains with a conductor's panel). Then press **Start**. The thumbstick scrolls a list; the grip brings the panel back in front of you.
- To skip the menu, give the route and train on the command line:
  `OpenBve.exe /vr=1 "/route=C:\…\route.csv" "/train=C:\…\TrainFolder"`, and add `/vrrole=conductor` for conductor
  mode or `/vrrole=aiconductor` for driver + AI conductor.

### Controls

Shown with Touch's names. On other controllers the same jobs are on these buttons:

| Touch | Index | Vive wands | Windows MR | Reverb G2, Cosmos, Focus 3, Pico |
|---|---|---|---|---|
| Grip | Grip (squeeze) | Grip | Grip | Grip |
| Trigger | Trigger | Trigger | Trigger | Trigger |
| Stick / stick click | Stick / stick click | Trackpad / trackpad click | Stick / stick click | Stick / stick click |
| A / X (lower button) | A | right Menu | Trackpad click | A / X |
| Y (upper button) | left B | left Menu | Menu | Y |
| ≡ menu (left) | left system/menu | left Menu | left Menu | left Menu |

| Do this | To |
|---|---|
| **Grip** near a handle | take hold of it; push and pull to drive (NTT: forward = power, back = brake) |
| **Index finger off the trigger** | point; push buttons and touch the TOD with your fingertip |
| **Grip** at your hip | take the door key; turn it in a door panel's keyhole (OFF / ON / CREW) |
| **Grip** with your fingertips on the reverser key (SMEE: R32, R62a) | pinch it; swing it to forward / neutral / reverse (or, holding the master controller, flick that hand's stick forward or back) |
| **Left stick** | walk (standing up) |
| **Hold left stick click (0.6 s)** | sit in the driver's seat / stand up |
| **Right stick left / right** | snap turn (30°) |
| **Right stick up / down** | raise or lower your view |
| **Hold Y + right stick** | player size (how big the train feels); saved |
| **Hold Y + left stick** | walking speed; saved |
| **Grip a side window's top bar** and pull down | open it; lean out (every kit train has one on the right; the R142 family and the R211A on the left too) |
| **Point at the zebra board** (conductor) | acknowledge it at a stop |
| **≡ menu button** (left controller) | pause: Resume, Settings, Back to the start menu (pick another train or route), Quit |

**Left-handed:** Settings → Sticks → *Right walks* swaps the two sticks: the right one walks, its click held sits and
stands, and B held changes size and speed; the left one turns and raises. The door key starts on your left hip. Your hands
work everything the same either way.

**Conductor mode:** you start at the conductor's post in car 5 with the key on your belt. Turn the key to ON in a door
panel, and use OPEN / CLOSE. Each panel works the doors on its own side of the train; on either panel the left column
works cars 1–5 and the right column cars 6–10. PARTIAL CLOSE shuts one leaf of each doorway. Give the ready signal with
two buzzes on the BUZZER once all doors are shut; the train operator buzzes back and leaves (or leaves 6 s after the
doors shut).

**Driver + AI conductor:** you drive; the doors are the conductor's (the cab's door buttons, X and A do nothing, and
there's no key on your belt). Stop within the platform's stop marker: the conductor opens the doors about 1.5 s later.
At the departure time they play the "stand clear" announcement and close the doors, then give **two long buzzes** in
your cab. Answer with **two buzzes on the cab's BUZZER** (short or long), then go. Stopped short of or past the stop,
the doors stay shut; move up. Leaving without the signal isn't stopped, only written to the log.

### Settings

The easiest way: the **Settings** button on the start menu, or **≡ → Settings** in the train. Each change is saved
straight away. They live in `vr.cfg` in the settings folder:

| Key | What | Default |
|---|---|---|
| `playerSize` | your size relative to the train (smaller = train feels bigger) | 0.90 |
| `walkSpeed` | walking speed, m/s (0.2–2) | 1.25 |
| `snapTurn` | degrees per snap turn; 0 = smooth turning | 30 |
| `sticks` | the stick that walks: `left` or `right` | left |
| `seatHeight` | seated, your eyes this far above the train's own driver's eye, m (-0.30 to 0.30) | 0 |
| `vignette` | dark edges while a stick moves or smoothly turns you: 0 off, 1 light, 2 strong | 0 |
| `fastDrawing` | the faster drawing path: 0 off, or its texture size, 256 or 512 px (softer textures, about half the drawing calls; from the next start) | 0 |
| `farScenery` | how far scenery is drawn, m (0 = OpenBVE's own distance) | 350 |
| `platformMonitors` | OPTO platform CCTV monitors at stations (driver mode) | true |
| `stats` | frame times shown in the headset | true |
| `mirror` | the desktop window shows the left eye every Nth frame (0 = never) | 3 |
| `msaa` | anti-aliasing samples per eye: 0, 2, 4 or 8 (from the next start) | 4 |
| `graphics` | how the picture reaches the headset's runtime: `auto` (OpenGL if it takes it, else Direct3D 11), `opengl` or `d3d11` | auto |

"Check for updates" on the settings page is `check=` in `update.cfg` next to it (the installed copy's shortcut checks
GitHub when it starts the game).

**Back to the start menu** (≡ in the train) starts the game again at the start menu and closes this run; the new run
waits for the old one to close the headset session first (`/vrwaitpid`).

Command-line extras (each wins over `vr.cfg` for that run): `/vrgraphics=auto|opengl|d3d11`, `/vrmsaa=N`
(anti-aliasing samples), `/vrstats=0` (hide the frame-time numbers), `/vrmirror=N` (copy the view to the desktop
window every Nth frame; 0 = never).

## Troubleshooting

- **The game opens on the desktop, not in the headset.** The headset's app isn't running or isn't the active OpenXR
  runtime (step 4). The log says why: `log.txt` in the settings folder, lines starting `VR:`.
- **"takes neither OpenGL nor Direct3D 11", or "can't share OpenGL with Direct3D".** Make SteamVR the OpenXR runtime
  (it takes OpenGL), or update the graphics driver.
- **A button does nothing on your controller.** The log's `hand profile:` lines name the profile in use; if it is
  `simple_controller`, the runtime didn't take this controller's bindings (the line before says so). On SteamVR you
  can rebind under **Settings → Controllers → Manage Controller Bindings**.
- **Choppy or juddering.** Look in the log for `VR stats (10 s)` lines: fps and missed frames. Lower `/vrmsaa`, turn off
  Air Link's high bitrate, or close other GPU-heavy programs. Conductor mode draws the whole train, so it is the
  heaviest.
- **A train's handles or buttons don't work.** Its folder name must match a kit folder in `bin_release\Data\VrKit\`
  exactly, spaces included.
- **The R142's left door panel is grey.** Do step 2.
- **Check everything without the headset:** `bin_release\OpenBve.exe /vrselftest=1 "/route=…" "/train=…"` runs an
  automatic test on the desktop and writes `VR self-test: ok/FAIL` lines to the log.
