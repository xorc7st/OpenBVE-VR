@echo off
rem OpenBVE VR: starts in the headset with the start menu (pick train, route, driver or conductor).
rem Build first (INSTALL.md), and start Quest Link before running this.
cd /d "%~dp0bin_release"
if not exist OpenBve.exe (
  echo OpenBve.exe not found in bin_release. Build the solution first: see INSTALL.md.
  pause
  exit /b 1
)
start "" OpenBve.exe /vr=1
