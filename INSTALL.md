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

- **Windows 10 or 11, 64-bit**, with a graphics card that runs PC-VR and **16 GB of RAM**. On the PC it is built on (an
  RTX 3060 Ti with 8 GB, a Ryzen 5 3600, 16 GB of RAM) the R142, the R211A, the R62a and the R32s hold a Quest 2's 72 fps
  at its full resolution with a lot to spare, also with your head out of the window; only the R142's driver looking back
  along all ten cars gets 64. That was measured without the headset's own share of the card (DESIGN-LOG §17.44).
  **Memory runs out first:** the R32s and the R62a take 2.5 GB, the R142 4 (5 while it loads), the R160A 5 and the R211A 5.5
  (7 while it loads), on top of Windows, the headset's software and whatever else is open. When there isn't enough, the game goes back to
  its start menu and says so: close other programs, or pick another train.
- **If it stutters** (≡, then Settings): turn the headset's resolution down first (in its own app), then *Anti-aliasing*
  to 2x, then *Scenery distance*; on a PC with few processor cores leave *OPTO cameras* off.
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
  NYC Subway trains. The game knows them by their folder's name, or else by their cab, so the same train in a folder of
  another name works too:

  | Train folder | Cab type | Driving |
  |---|---|---|
  | `R142 Route System Update v1.0.1`, `R142 [Unionport Yard]` | NTT | one handle, turning reverser, TOD touch screen |
  | `R142A (Pre-2020)` | NTT | one handle, turning reverser, TOD touch screen |
  | `2025 Kawasaki R142A by Apex` | NTT | one handle, turning reverser, TOD touch screen |
  | `Kawasaki R211A 2025` | NTT | one handle, turning reverser, TOD touch screen |
  | `R160A Alstom FIND System` | NTT | one handle, turning reverser, TOD touch screen |
  | `1989-1994 R32 Phase II`, `1994-1996 R32 Phase II`, `2007-2010 R32 Phase I` | SMEE | two handles, reverser key, horn cord |
  | `1994 - 2001  R62a [Lenox Set]` | SMEE | two handles, reverser key |

  All of them have working cab buttons, a door panel for each side with its key, a PA (and a crew intercom, but for the
  R32s), windows that open, and a conductor's cab (conductor mode, or driving with an AI conductor). On the SMEE trains you
  wind the roll signs by hand; the NTT trains' signs show the program you set on the TOD.

  Any other train with a **3D cab** loads in VR too: you can look around, walk the train, and usually drive it by hand
  (the game finds the levers that move with the power, the brake and the reverser). Its buttons, door panel and TOD
  need a kit (see [DESIGN.md](DESIGN.md) for how to make one); X and A work the doors. In a train whose cab is only a
  **flat picture** (the start menu says "flat panel") you can sit behind the picture and walk through the cars, but you
  drive with the keyboard.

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
| ≡ menu (left) | left trackpad, pressed hard | left Menu | left Menu | left Menu |

On Vive wands and Windows MR the left Menu button pauses, so there's no Y: change your size and walking speed on the
Settings page. Vive wands have no X either: open the left doors on the cab's door panel, with the key.

| Do this | To |
|---|---|
| **Grip** near a handle | take hold of it; push and pull to drive (NTT: forward = power, back = brake). The R160A's lies lengthwise: turn it to the left first, until your hand faces the front window, then it moves |
| **Index finger off the trigger** | point; push buttons and touch the TOD with your fingertip |
| **Grip** at your hip | take the door key; turn it in a door panel's keyhole (OFF / ON / CREW) |
| **Grip** at your other hip | take the radio (once you've turned it on in Settings), with either hand; you see its screen when you look at your palm. The **trigger** is its talk button |
| **Let go of the radio** near something in the cab | it stays there: standing on the table or a window ledge, or with its back against a panel, a wall or the glass. Anywhere else it goes back on your belt |
| **Grip** at the front of your belt (R32s, R62a; standing) | take the roll signs' key: put its end in a sign box by a window and wind |
| **Grip** the knob on the sign dial (R32s, by the right door panel) and turn your wrist | set the front sign |
| **Grip** at your chest | take the camera (once you've turned it on in Settings). The **trigger** takes a photo |
| **Grip** with your fingertips on the reverser key (SMEE: R32, R62a) | pinch it; swing it to forward / neutral / reverse (or, holding the master controller, flick that hand's stick forward or back) |
| **Index trigger** with your fingertips on the reverser arrow (R142, R142As, R211A, R160A) | pinch it; twist your wrist, or slide your hand round, to forward / neutral / reverse; let go and it stays |
| **Hold a PA or PTT button in** with your fingertip | talk to the passengers: your voice comes out of every car's speakers while it's in (IC / ICS: only the crew's cabs) |
| **Left stick** | walk (standing up) |
| **Hold left stick click (0.6 s)** | sit in the driver's seat / stand up |
| **Right stick left / right** | snap turn (30°) |
| **Right stick up / down** | raise or lower your view |
| **Hold Y + right stick** | player size (how big the train feels); saved |
| **Hold Y + left stick** | walking speed; saved |
| **Grip a side window's top bar** and pull down | open it; lean out (every kit train has one on the right; the R142 family, the R211A and the R160A on the left too) |
| **Point at the zebra board** (conductor) | acknowledge it at a stop |
| **X / A** | open or shut the left / right doors on any train you drive yourself, without the door key: only standing still, or to shut open ones; not with a conductor on the train |
| **≡ menu button** (left controller), or the **Pause** key on the keyboard | pause: Resume, Settings, Back to the start menu (pick another train or route), Quit. The train is silent until you go on. Take the headset off for 3 seconds and the game pauses by itself |

**Left-handed:** Settings → Sticks → *Right walks* swaps the two sticks: the right one walks, its click held sits and
stands, and B held changes size and speed; the left one turns and raises. The door key starts on your left hip and
the radio on your right one; let go of one at the other hip and they change places. Your hands work everything the same
either way.

**Finding the key and the radio:** reach for your real hip. Your open hand feels a light tap when it's there, so you don't
have to look: in some cabs (the R142s) the console hides them while you sit.

**Conductor mode:** you start at the conductor's post in the middle of the train (car 5; car 6 on the R62a, car 3 on the
R32 Phase II) with the key on your belt. Turn the key to ON in a door panel, and use OPEN / CLOSE. Each panel works the
doors on its own side of the train, and each column the cars on that side of you as you face the panel: left buttons the
cars to your left, right buttons the cars to your right. PARTIAL CLOSE shuts one leaf of each doorway. Give the ready
signal with two buzzes on the BUZZER once all doors are shut (on the R32s, whose buttons have no words on them, it is in
the bottom row of the panel); the train operator buzzes back and leaves (or leaves 6 s after the doors shut). Two buzzes only count with every door shut and your panel's key at ON.

**The horn and the buzzer:** the horn is on the desk (two buttons on the NTT trains, one on the R62a); on the R32s you
pull the cord. The BUZZER on a panel is the crew's own signal between the driver's cab and the conductor's.

**Punch boxes**, on routes that have them, choose your way at a junction: stop with the cab window beside the box, pull the
window down and push your line's button with a fingertip. A box has to be within 75 cm of the window, and it refuses while a
train stands on the points.

**The PA** is on every kit train, for the driver and in the conductor's cab, and needs no door key:

| Train | Where |
|---|---|
| R142, R142As, R211A, R160A | the communications panel on the wall ahead: green **PA** (second from the top) and **ICS** (third); they light up while you talk. The **PTT** buttons on the desk do the same as PA |
| R62a | the top of the right door panel: **PA** (black) and **IC** (white) |
| R32s | the **PA** button over the right door panel |

The microphone is on only while a button is held in; nothing is recorded or sent anywhere, and only you hear it. It uses
the headset's own microphone if Windows has it (Quest Link does), else Windows' default one; Settings → *Microphone*
picks another, or Off, and *PA volume* sets how loud you are. With open headset speakers you may hear a slight echo:
headphones stop it. If Windows asks, or you hear nothing, allow desktop apps to use the microphone (Windows Settings →
Privacy & security → Microphone).

**The radio** is off until you turn it on: Settings → *Radio*. Then a crew's handheld radio is on your belt in every train
with a 3D cab. Its talk button, red light, screen and sounds work, but nobody is on the air: it sends nothing, and your
microphone stays off.

**Put it down wherever you want it:** hold it there and let go. Upright over something flat (the table, the ledge under the
window) it stands; with its back to the control panel, a wall or the window it holds there; flat, it lies on its back. A
light tap says that it touches. It rides along, and you take it again by gripping it. To put it back on your belt, let go
of it at your hip, or in the air. Left it at the other end of the train? Settings → *Radio* off and on brings it back.

**Roll signs (R32s, R62a):** stand up and go to a sign box by a window in the passenger car. Take the key from the front of
your belt, bring its end to the hole and wind: clockwise for the next reading, one click each. Every car's sign turns with
it. There are three boxes: north, south and the route. The R62a's front sign is wound at the panel beside the end door,
inside, on the side away from the cab; the R32s' has a knob on the sign dial in the cab, by the right door panel.

**Programs (R142, R142As, R211A, R160A):** the R142As', the R211A's and the R160A's signs show your route from the start, the R142's once you set
a program. To set one, on the TOD: **DESTINATION**, **UP** or **DOWN** to the line, **ACCEPT**; then **UP** or **DOWN** to the
route and **ACCEPT** again. PLEASE WAIT stays up for half a minute on the R142s (8 seconds on the R211A and the R160A), and OPERATING SCREEN
calls it off. The R142s know the lines 1 to 6, the R211A and the R160A the lettered ones.

**The camera** is off until you turn it on: Settings → *Camera*. Then it hangs on your chest. Grip it with either hand and it
looks where your knuckles point; its screen shows what it sees. The trigger takes a photo, 1920 x 1080, and puts it in your
Pictures, in the folder **OpenBVE VR**. Turn it on its side for an upright one. Let go of it and it's back on your chest.

**Recording a video:** Settings → *Desktop picture* → *Steady* makes the desktop window's picture smooth and level, so that a
recording of that window doesn't shake with your head. It costs next to nothing.

**OPTO cameras:** alone on the train, you can't see its doors from the cab. Settings → *OPTO cameras* puts a pair of CCTV
screens at every station, with live pictures of the platform along your train. They're off until you turn them on.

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
| `optoCameras` | OPTO: CCTV screens at stations with the platform cameras' pictures (driver mode) | false |
| `radio` | the crew's radio on your belt | false |
| `camera` | the camera on your chest; its photos go to your Pictures, in the folder `OpenBVE VR` | false |
| `microphone` | the PA's microphone: `auto`, `off`, or (part of) a recording device's name | auto |
| `paVolume` | how loud your voice is in the train's speakers, 0 to 2 | 1.0 |
| `echo` | tunnels echo, and what's outside the car is louder with a window open | true |
| `stats` | frame times shown in the headset | true |
| `mirror` | the desktop window shows the left eye every Nth frame (0 = never) | 3 |
| `steady` | the desktop window's picture is level and smooth, for videos (every other frame at least) | false |
| `msaa` | anti-aliasing samples per eye: 0, 2, 4 or 8 (from the next start) | 4 |
| `graphics` | how the picture reaches the headset's runtime: `auto` (OpenGL if it takes it, else Direct3D 11), `opengl` or `d3d11` | auto |

"Check for updates" on the settings page is `check=` in `update.cfg` next to it (the installed copy's shortcut checks
GitHub when it starts the game).

**Back to the start menu** (≡ in the train) starts the game again at the start menu and closes this run; the new run
waits for the old one to close the headset session first (`/vrwaitpid`).

Command-line extras (each wins over `vr.cfg` for that run): `/vrgraphics=auto|opengl|d3d11`, `/vrmsaa=N`
(anti-aliasing samples), `/vrstats=0` (hide the frame-time numbers), `/vrmirror=N` (copy the view to the desktop
window every Nth frame; 0 = never), `/vrsqueeze=0` (pictures at their full size on the graphics card; see Troubleshooting).

OpenBVE's own shadows (Options → Shadows) are drawn in the desktop game only, not in the headset.

## Troubleshooting

- **The game opens on the desktop, not in the headset.** The headset's app isn't running or isn't the active OpenXR
  runtime (step 4). The menu says so at the top; start the app, then the game again. The log has more: `log.txt` in the
  settings folder, lines starting `VR:`.
- **"takes neither OpenGL nor Direct3D 11", or "can't share OpenGL with Direct3D".** Make SteamVR the OpenXR runtime
  (it takes OpenGL), or update the graphics driver.
- **A button does nothing on your controller.** The log's `hand profile:` lines name the profile in use; if it is
  `simple_controller`, the runtime didn't take this controller's bindings (the line before says so). On SteamVR you
  can rebind under **Settings → Controllers → Manage Controller Bindings**.
- **Choppy or juddering.** Look in the log for `VR stats (10 s)` lines: fps and missed frames. Lower `/vrmsaa`, turn off
  Air Link's high bitrate, or close other GPU-heavy programs. Conductor mode draws the whole train, so it is the
  heaviest.
- **Signs, small texts or glass look wrong.** The graphics card squeezes the pictures to a quarter of their size while the
  game loads. To play without that, press Win+R and enter
  `"%LOCALAPPDATA%\Programs\OpenBVE VR\OpenBve.exe" /vr=1 /vrsqueeze=0` (or the folder you installed it in). It takes a lot
  more memory. If that puts it right, please open an issue and say which graphics card you have.
- **A train's buttons don't work.** Its cab has to be one of those in the table above. Another version of the train can have
  a cab with other measurements, and the buttons are cut out of the cab to the millimetre. The log says
  `no vr.xml for this train` then.
- **"This train's cab is only a flat picture."** It has no 3D cab to work by hand: drive it with the keyboard.
- **A train or route doesn't load.** The game goes back to the start menu and says what was wrong; the log has more.
- **The R142's left door panel is grey.** Its picture comes from the R142's own files. With an installed copy: start it
  once from the OpenBVE VR shortcut, or press Save in *Train and Route Folders* (Start menu). With your own build: do step 2.
- **Check everything without the headset:** `bin_release\OpenBve.exe /vrselftest=1 "/route=…" "/train=…"` runs an
  automatic test on the desktop and writes `VR self-test: ok/FAIL` lines to the log.
