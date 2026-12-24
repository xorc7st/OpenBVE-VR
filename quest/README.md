# OpenBVE VR for standalone headsets (Quest)

Stage S1 of [docs/standalone-study.md](../docs/standalone-study.md): an Android app that rides through a route
**pack** baked on the PC. You sit in the cab as it was baked (its parts don't move, and the other cars aren't there);
there is no sound and no controls yet: the ride runs station to station by itself, so you can look at how the
scenery and the cab look and how fast they draw on the headset.

**Not tried on a headset yet.**

## What you need (installed 2026-12-21 on the build PC)

- .NET 11 SDK with the `android` workload (`dotnet workload install android`).
- JDK 17 in `%USERPROFILE%\Android\jdk17` and the Android SDK in `%USERPROFILE%\Android\Sdk` (platform-tools,
  a platform and build-tools). The project finds both there; elsewhere, pass `-p:JavaSdkDirectory=...` and
  `-p:AndroidSdkDirectory=...`.
- **The Khronos OpenXR loader for Android**, not in the repo: from the OpenXR-SDK-Source releases on GitHub, take
  `openxr_loader_for_android-<version>.aar`, open it as a zip, and copy `jni/arm64-v8a/libopenxr_loader.so` to
  `quest/lib/arm64-v8a/libopenxr_loader.so` (and its licence, Apache 2.0, as `quest/lib/LICENSE-openxr-loader.txt`).
  Without it the app builds but can't start OpenXR (its log says so). On the build PC: 1.1.65, in place since
  2026-12-21 (SHA-256 of the .aar `a298c326085b09181c85235fb04d37510939bd30938ed4322c093c09780e8643`).

## Build and install

```
dotnet build quest -c Release
adb install -r quest/bin/Release/net11.0-android/android-arm64/org.openbvevr.quest-Signed.apk
```

The headset must be in developer mode, connected by USB, with the PC allowed.

## A route pack

Bake one on the PC: start OpenBVE VR with the route and a train and `/vrbake=<file>.obvrpack` (no headset needed); it
writes the pack three seconds after the game has started, or when you close it before that. Its log says
`VR pack: baked ...` with how much of the cab it caught. Copy it to the headset:

```
adb push Lexington.obvrpack /sdcard/Android/data/org.openbvevr.quest/files/
```

The app takes the first `*.obvrpack` (by name) in that folder that it can read; with none, a board in front of you says so.

To check a pack on the PC first: `/vrpack=<file>.obvrpack` draws the route's static scenery from the pack, with the
pack's own visibility, as the headset does (with `/vrquestbudget=1` it is measured and pictured).

## What it logs

`adb logcat -s OpenBveVr`, and `log.txt` beside the pack: the runtime, the GPU, the swapchain, the pack on the GPU,
then every 10 s the frame rate, where the ride is, objects shown / drawn and draw calls.

## How it works

- `XrApp.cs`: EGL context (OpenGL ES 3), OpenXR instance (`XR_KHR_android_create_instance`, `XR_KHR_opengl_es_enable`,
  loader started with `xrInitializeLoaderKHR`), one swapchain of two layers, one framebuffer per image with both eyes
  attached (`GL_OVR_multiview2`; 4x multisampling resolved on tile when the GPU has
  `GL_OVR_multiview_multisampled_render_to_texture`), the frame loop.
- `PackRenderer.cs`: the pack's texture arrays and meshes on the GPU, OpenBVE's visibility rule along the track, a cull
  against both eyes' views, one instanced call per mesh per texture array. Lighting and fog as the PC's texture-array
  path, at the values the route had when baked.
- `Ride.cs`: runs along the track at up to 15 m/s, stops 15 s at each station, starts again after the last one. Your eye
  starts at the driver's eye as baked (height and offset above Rail 0); the cab's parts are stored in that eye's space,
  so they are drawn straight in the headset's space.
- Shared with the PC build: `source/OpenBveVr/OpenXr.cs` (OpenXR structures) and `source/VrPack/Pack.cs` (the pack).
