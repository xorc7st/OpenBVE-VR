OpenBVE VR
==========

Drive and conduct NYC Subway trains in VR, on any major PC-VR headset through OpenXR: Meta Quest and Rift, Valve Index,
HTC Vive, Windows Mixed Reality / Reverb G2, Pico, Pimax, Varjo. Made and tested on a Meta Quest 2 over Quest Link.

INSTALL
1. Unzip this whole folder (don't run it from inside the zip).
2. Run Setup.exe. Windows may say "Windows protected your PC" because it isn't signed:
   click "More info", then "Run anyway".
3. Choose your OpenBVE Train folder and Route folder (it guesses them if it can).
   The list shows which of your trains are VR-ready.
4. Click Install. You get Start menu and desktop shortcuts: OpenBVE VR.

PLAY
- Start your headset's PC app and make it the active OpenXR runtime:
  Meta Quest: Meta Quest Link app > Settings > General > OpenXR Runtime > Set Meta Quest Link as active.
  SteamVR (Index, Vive, Pico, and any headset through SteamVR): SteamVR > Settings > OpenXR > Set SteamVR as OpenXR runtime.
  Virtual Desktop: in the Streamer, OpenXR runtime: VDXR.  Windows Mixed Reality: the Mixed Reality Portal does it.
- Start "OpenBVE VR" and put the headset on. Pick a train, a route, Driver or Conductor, and Start.
- In the train, the menu button on the left controller pauses: Resume, Settings, Back to the start menu (to change
  the train or the route), Quit. Settings is on the start menu too.

UPDATES
- Setup.exe itself checks GitHub first: if a newer version is out than the one you downloaded, it downloads and
  installs that one instead (you can choose this download instead).
- The OpenBVE VR shortcut checks GitHub for a newer version first and offers to install it. With nobody at the PC to
  answer, the game starts as it is after 25 seconds; offline it just starts.
- Start menu > OpenBVE VR > Check for Updates checks on demand.

LATER
- Start menu > OpenBVE VR > Train and Route Folders: change where your trains and routes are.
- Start menu > OpenBVE VR > Uninstall OpenBVE VR (or Windows Settings > Apps): removes the program and its settings.
  Anything else in its folder (trains, routes, packages you added) stays.

Trains and routes are not included: they belong to their authors. Your train files are never changed.
VR-ready trains (in a folder of any name: they are known by their cab):
  R142 Route System Update v1.0.1     (driver + conductor)
  R142 [Unionport Yard]               (driver + conductor)
  R142A (Pre-2020)                    (driver + conductor)
  2025 Kawasaki R142A by Apex         (driver + conductor)
  Kawasaki R211A 2025                 (driver + conductor)
  R160A Alstom FIND System            (driver + conductor)
  1989-1994 R32 Phase II              (driver, two-handed + conductor)
  1994-1996 R32 Phase II              (driver, two-handed + conductor)
  2007-2010 R32 Phase I               (driver, two-handed + conductor)
  1994 - 2001  R62a [Lenox Set]       (driver, two-handed + conductor)
Other trains with a 3D cab load too: look around, walk, and usually drive them by hand; their buttons aren't hooked up.
A train whose cab is only a flat picture ("flat panel" in the start menu) is driven with the keyboard.

Controls, settings and troubleshooting: https://github.com/xorc7st/OpenBVE-VR/blob/main/INSTALL.md
