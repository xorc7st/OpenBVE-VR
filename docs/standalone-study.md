# Standalone Quest: how it could become a thing (study, 2026-12-20)

This is the study for build step 17 ("Standalone Quest decision", DESIGN-LOG §17.1). It reads the code as it is at
v1.4.0 (`d7563e3`) and today's Quest platform facts. Nothing here is built yet. **[verify]** marks a claim that needs
a test on a real headset or toolchain before we rely on it.

## 1. The short answer

**Yes, it's possible, and the code port is the smaller half of the job.** The engine is C#, the VR layer is plain
OpenXR, and .NET runs on Quest. StereoKit, a C# OpenXR engine, ships standalone Quest apps through .NET for Android,
so the stack is proven. Two things are much bigger than the port:

1. **Speed and memory.** Today's game uses about 10× the draw calls and more memory than a Quest app is allowed
   (§3). Routes have to be pre-baked into a mobile-friendly form.
2. **The R142's plugins.** The TOD, announcements and route system run in Windows-only plugins (WinForms, NAudio).
   They have to be rewritten in portable C# on the same `.pdat` data. Step 13 already plans that rewrite.

**Target the Quest 3 / 3S first and treat the Quest 2 as a stretch.** The Quest 2 gets its last OS feature update
(v2.13) between January and March 2027 and security patches until December 2027. It also has a lower memory limit
(4.4 GiB against 5.75 GiB) and about half the draw-call budget of the Quest 3.

## 2. What carries over and what doesn't

Counted in `source/` (files that use each API):

| Part | Today | On Quest (Android) | Size of the job |
|---|---|---|---|
| Simulation, AI, route and train parsers (`TrainManager`, `RouteManager2`, `Plugins/Route.*`, `Object.*`) | .NET Framework 4.8 | Retarget to `net10.0-android` (SDK-style projects). Mostly plain C#. | **M**: project-file work plus fixes |
| All VR interaction (`OpenBVE/Graphics/Vr*.cs`, ~19k lines with `OpenBveVr`) | C#, no Windows calls except below | Carries over: hands, handles, buttons, walking, door panels, conductor mode, menu, punch boxes | **S** |
| OpenXR binding (`OpenBveVr/OpenXr.cs`) | Own P/Invoke, `XR_KHR_opengl_enable` with a Win32 context | Add `XR_KHR_opengl_es_enable` (EGL) and the Android loader init (`xrInitializeLoaderKHR` with the Activity). Same call pattern. | **S** |
| `D3D11Bridge.cs` | Windows only | Not needed | none |
| Window and GL context (`GameWindow`, OpenTK 3.3.3: 10 files in OpenBVE) | OpenTK 3, desktop only | Android Activity + EGL. Either our own small P/Invoke (as we did for OpenXR) or Silk.NET 2.23 (Jan 2026; OpenGLES, Android windowing, OpenXR packages) | **M** |
| Renderer (`LibRender2`, 23 files on `OpenTK.Graphics.OpenGL`) | OpenGL 3.3 core; our VR shaders say `#version 410 core` | OpenGL ES 3.2: shader headers, precision qualifiers, and these calls: `ClipControl` (10 uses; GLES needs `GL_EXT_clip_control` **[verify]** on Quest), `GL.Begin`/`PushMatrix`/`LoadMatrix` (old immediate-mode paths, drop), `PolygonMode` (debug wireframe, drop), `GetTexImage` (readback, replace). `ReadBuffer`/`DrawBuffers` exist in GLES 3. | **M** |
| Texture decoding (`System.Drawing.Bitmap` in OpenBveApi, the BMP/GIF/JPEG/PNG/TIFF and TGA plugins, text overlay, fonts) | GDI+, Windows only on modern .NET | Swap for a managed decoder (StbImageSharp or similar), and ship baked ASTC textures (§4) | **M** |
| Sound (`SoundManager`, OpenAL through OpenTK) | OpenAL Soft on Windows | OpenAL Soft builds for Android. Bundle it and map the library name **[verify]** | **S** |
| Desktop menus and dialogs (WinForms: 31 files in OpenBVE, 4 in OpenBveApi) | WinForms | Not ported. The headset start menu (`VrMenu.cs`) already covers picking a route and train | **S** (cut them out) |
| Plugin loading (`Assembly.LoadFile` in `Hosts.Plugins.cs`, `Plugin.Functions.cs`, `InputDevice.cs`) | Loads DLLs from folders | Reference our own parsers statically. Loading other people's train plugins from the SD card: Mono on Android may allow it, but we shouldn't count on it **[verify]** | **S** |
| Train safety plugins (R142's `RouteSystemManager.dll`, `ConsistSystemManager.dll`, `NYCTSDB.dll`, `BVEC_ATS.dll`; any Win32 ATS DLLs) | Run on Windows | **Don't run** (WinForms, NAudio, OpenTK, or native Win32). Rewrite the R142 runtime in portable C# (§5). Native Win32 plugins never run. | **L** |
| C# animation scripts (`CSAnimationScript.cs`, CS-Script) | Compiled at run time | Run-time compiling is doubtful on Android **[verify]**. Rare in our content, so skip or pre-compile. | **S** |
| Installer, auto-update, Setup wizard | Windows | Replaced by an APK: sideload, SideQuest, or the Horizon Store later | **S** |

## 3. The numbers that decide it

Measured on the PC (log §17.2, §17.4, §17.22) against Meta's published Quest budgets:

| | PC today (R142, Lexington) | Quest 3 / 3S | Quest 2 |
|---|---|---|---|
| Memory | **~5.3 GB** for the process | 5.75 GiB app limit | 4.4 GiB app limit |
| Textures | 1,694 decoded at load, all loaded in advance in VR | must be compressed (ASTC) | same, tighter |
| Draw calls | **800–1,120** for both eyes | < 200 recommended | < 100 recommended |
| Load time | ~18–20 s decoding textures on a desktop CPU | several times slower CPU | slower still |
| Frame | CPU ~8 ms, GPU ~4.6 ms at 72 Hz on an RTX 3060 Ti | 13.9 ms at 72 Hz, mobile GPU | same budget, weaker chip |

**What this means:** the port could start up on a Quest 3 as it is, but it wouldn't hold 72 fps or stay inside
memory on a full NYC route. The gap is roughly 5–10× in draw calls. Code tweaks alone won't close it. Merging
geometry and baking the content will.

## 4. How to close the gap

In order of how much each one buys:

1. **Bake routes on the PC.** Write a "bake" step (in this repo, or as a RouteBuilder Studio export) that turns a
   CSV route plus its objects into a Quest pack:
   - static objects merged **per texture atlas per block** (log §17.22 already lists "merge the route's static
     objects by texture within a block" as the next desktop frame-rate fix, so this work helps the PC version too);
   - textures packed into atlases and compressed to ASTC;
   - visibility lists per block, so the headset skips the work `UpdateVisibility` does today;
   - trains baked the same way: car bodies and the one-body cab (`VrOneBody`) merged per material.
   The headset then loads a pack instead of parsing hundreds of CSV/B3D/X files. That also fixes the load time.
   The Bve2Roblox converter already does a similar job (route → merged meshes), and its parsing code can be reused
   as a reference.
2. **Multiview stereo** (`GL_OVR_multiview2`): both eyes drawn in one pass. This halves the eye cost on the CPU.
   It's the same as the "instanced stereo" item in DESIGN.md §7 item 3.
3. **Fixed foveated rendering** (`XR_FB_foveation`) and a render scale setting: cheap GPU savings.
4. **Shorter draw distance, far cars as simple boxes** (far cars are already cheaper, `CarBase.cs`), shadows off
   or baked.
5. **Load on demand**: stream blocks ahead of the train instead of loading everything at start (the PC version
   loads everything in advance to avoid hitches; a pack makes streaming cheap).

## 5. The R142 runtime (TOD, announcements, route system)

On the PC the R142's own plugins drive the TOD pages (`pluginstate[...]`), stop tracking and announcements. On the
headset they can't load. The plan already in the log (§3.3, §12 Phase C, step 13) covers this:
- our own `.pdat` reader (the key is known, §3.3);
- a portable C# runtime: route selection, stop tracking, TOD page state into the same `pluginstate` slots, and
  announcements played through our sound layer instead of NAudio;
- it's also the base for B Division programs.

**Do step 13 portable from the start** (no WinForms, NAudio or Windows calls), and it becomes the standalone
runtime too. Trains without plugins (the SMEE cars) run as they are.

## 6. Ways to do it

| Option | What | For | Against |
|---|---|---|---|
| **A. Port the engine** | Same codebase on `net10.0-android`, EGL + GLES 3.2 + OpenXR ES | Everything built in VR so far (19k lines) carries over; one codebase for PC and Quest | Needs the bake (§4) to be fast enough |
| B. Rebuild in Unity or Godot | New app, reuse the C# parsers | Mature Quest tooling, profilers, store pipeline | Rewrites all VR work; Unity's IL2CPP and Godot's C# on Android both limit reflection-heavy code; two codebases |
| C. Stay PC-VR, improve wireless | Air Link / Virtual Desktop as now | No work | Not standalone |

**Recommendation: A, plus the bake.** The VR interaction code is the project's real value, and A keeps all of it.
Every bake-side speed-up (merging, atlases, multiview) also makes the PC version faster, so the work isn't lost if
the Quest gate fails.

## 7. Plan with go/no-go gates

| Stage | Work | Gate (done when) |
|---|---|---|
| **S0. Measure on the PC** (no headset) | Add a "Quest budget" mode to the PC build: count draw calls and memory with a Quest-like draw distance; prototype per-block merging on Lexington | Merged Lexington under ~200 draw calls for both eyes and under ~3.5 GB. If not, stop here. **Done 2026-12-20, §7.1:** the per-block merge failed; texture arrays + cut-outs pass on paper. |
| **S0b. Texture arrays on the PC** | Texture arrays, colour per vertex, cut-outs drawn in the solid pass with an alpha test; heap profile of the managed data | Measured (not projected) under 200 draw calls both eyes on Lexington, or under 200 with multiview. **Done 2026-12-21, §7.2:** median 178, most 286 both eyes (143 with multiview: PASS). |
| **S1. Hello cab on Quest** | Android project, EGL, OpenXR ES binding, one baked R142 cab, hands from the controllers | Cab in the headset at 72 fps, sideloaded APK. **Built 2026-12-21, §7.3** (`quest/`): the APK builds and rides a baked pack with its cab; no hands yet; **not run on a headset**. |
| **S2. Engine on Android** | Retarget the sim and parsers, GLES shader path, texture decoder swap, OpenAL Soft, the headset start menu | A baked route drives start to finish, sound working |
| **S3. Bake pipeline** | Pack format, bake tool on the PC, copying packs to the headset over USB (`Android/data/<app>/files`) | Your usual routes baked and holding 72 fps on a Quest 3. **Pack format and bake done 2026-12-21, §7.3** (`/vrbake`, `/vrpack`, `source/VrPack`); textures still RGBA, not ASTC. |
| **S4. R142 runtime** | Step 13 done portable (§5) | The R142 TOD and announcements working on the headset |
| **S5. Quest 2 and sharing** | Lower settings preset for the Quest 2; signed APK on GitHub releases next to the PC zip | Runs on a Quest 2; testers can sideload it |

S0 can start now on the PC, and its merging work is already on the desktop to-do list. S1 is the first point that
needs a headset in developer mode, plus the Android workload for Visual Studio (or the .NET Android SDK) and Meta
Quest Developer Hub.

### 7.1 S0 result (2026-12-20): passes on paper, with two renderer changes

Run with `vr-dev/tools/questbudget.sh` (`/vrquestbudget=1`, log §17.37) on Lexington with the R142: 12 stations from
Woodlawn to Utica Avenue, the view from the driver's seat as the headset draws it (one space, near cars, view culling,
scenery to 350 m). Draw calls are for both eyes, drawn one after the other; "multiview" means one pass for both.

| | Median | Most | Gate (200, both eyes) |
|---|---|---|---|
| Today | 412 | 556 | FAIL (278 with multiview: still FAIL) |
| Per-block merge (`/vrmerge=1`) | 1,918 | 2,192 | FAIL, and the memory grew 2.6× |
| Projected: texture arrays | 226 | 318 | FAIL (159 with multiview: PASS) |
| Projected: texture arrays + cut-outs in the solid pass | 92 | 204 | just over (102 with multiview: PASS) |
| Same, scenery to 250 m | 82 | 172 | PASS |

**The per-block merge was the wrong lever.** OpenBVE already draws every copy of a repeated object (rails, sleepers,
walls, columns) in one instanced call. Merging baked each copy into its block's mesh, which lost the instancing and
copied the vertices thousands of times. The code stays in (`VrStaticMerge.cs`, off by default) as the record.

**What a draw call costs here is one material of one mesh.** At Woodlawn one eye draws 1,235 route faces, but they come
from only 28 meshes; those meshes have 166 material faces between them, using 75 textures. So:
1. **Texture arrays**: put a mesh's textures into GL texture arrays (each layer keeps its own wrap mode, unlike an
   atlas), with the material's colour per vertex. Every mesh is then one call, instanced as now. Works on the Quest
   (GLES 3.0 has texture arrays).
2. **Cut-outs in the solid pass**: most "see-through" route faces are cut-outs (fences, signs, grilles: every pixel
   fully clear or fully solid; 68 of 72 at Woodlawn, 94 of 104 at 183rd Street). Drawn with an alpha test in the solid
   pass, they need no sorting and join their mesh's one call. The few truly see-through faces (glass) stay sorted.
3. **Multiview** (both eyes in one pass), or a 250 m scenery cut, gives the margin.

The projections count what the renderer would draw. They are not yet measured with the changes built. **[verify]**
with the real thing.

**Memory: 3.5 GiB estimated, right at the line.** Textures are 2.33 GiB decoded and would be 0.26 GiB as ASTC 6x6;
sounds 0.01 GiB; mesh buffers 0.03 GiB. The big part is **2.7 GiB of live managed data** (after a full GC), and the
decoded pixels are not it: they are let go after upload. It's the route's and train's parsed data, which a baked pack
would mostly not need (S0b's heap snapshot, §7.2, corrects this: 2.05 GiB of it is decoded pixels after all). The Windows process shows 7.7–8.3 GiB private, but that includes the graphics driver's own
copies of every texture, which a Quest (one shared memory) doesn't make. The estimate allows 0.5 GiB for the runtime.
It is within the Quest 3's 5.75 GiB and the Quest 2's 4.4 GiB, but rough.

**Verdict: go on, to S0b, still on the PC.**
- **S0b**: build texture arrays and the cut-out pass into the PC renderer and measure them for real with the same run.
  They also speed up the PC version (fewer draw calls in the headset over Link).
- Profile the 2.7 GiB of managed data (a heap snapshot by type), to know what a baked pack must leave out.
- If S0b measures under 200 both eyes (or under 200 with multiview planned), go to S1 on a headset.

### 7.2 S0b result (2026-12-21)

Built for real, behind `/vrtexarray=1` (`VrTexArray.cs`, PC renderer, headset view only): at load, every static object
the instanced path could draw gets a second vertex buffer per mesh with its faces as triangles; each vertex carries its
material colour and its texture's layer. The textures are read back from OpenGL, scaled to 256 px squares and put in
one `GL_TEXTURE_2D_ARRAY` (663 layers, 221 MiB). Cut-outs are drawn in the same call with an alpha test. Of 2,414
static faces on Lexington, 2,373 went on the path; 24 are emissive or unlit and 17 truly see-through. Build time 3 s.

Lexington, R142, both eyes, measured with the same run (`vr-dev/selftest-out/qb-lex-texarray*.log`):

| | Median | Most | Gate (200, both eyes) |
|---|---|---|---|
| Today | 412 | 556 | FAIL |
| Projected in S0: arrays + cut-outs | 92 | 204 | |
| **Measured: arrays + cut-outs** | **178** | **286** | FAIL; **143 with multiview: PASS** |
| Measured, scenery to 250 m | 168 | 254 | FAIL; 127 with multiview: PASS |

- CPU time for both eyes halved (1.6 → 0.8 ms at Woodlawn).
- The measured figure is above the projection because the projection counted the train as already merged. What is left
  per eye at the worst station (Grand Central, 143): ~22 calls for the whole route on the path, the rest the train
  and cab (animated objects, one call per material) and 66 truly see-through route faces drawn one by one. The
  train is the next lever: in a bake, its static parts would go through the same path, and its animated parts are
  few meshes.
- **Looks:** the same view drawn both ways matches in lighting, colours, fog and cut-outs (`VrSelfTest/qb-NN-arrays.png`
  against `-plain.png`). Textures are softer at 256 px, and thin gratings come out a little heavier (the alpha test on
  scaled-down texels). On the Quest the layers would be ASTC at a size per texture group, not one size.
- **Verdict: S0b passes with multiview**, which the Quest has (`GL_OVR_multiview2`) and which S1 should use from the
  start. Without multiview it doesn't, until the train is on the path too.

**The heap** (`/vrheap=1`, a walk from the game's static fields, 2.71 of 2.76 GiB reached):
- **2.05 GiB is decoded texture pixels**, kept by `ByteArrayOrigin.TextureBytes` (textures made from decoded pixels
  keep them after upload). S0's note that the pixels are released was wrong for these. A baked pack has none of this:
  its textures go straight to the GPU as ASTC.
- Then `ObjectState` 268 MiB (395,331 placed objects, each with several 4×4 double matrices), `LibRenderVertex[]`
  146 MiB (the CPU copy of every mesh's vertex buffer), `MeshFaceVertex[]` 122 MiB, `Vertex` 77 MiB. Track elements
  7 MiB, function scripts 7 MiB.
- So the Quest estimate falls from 3.5 to about **1.5 GiB** (0.7 GiB live data without the pixels, 0.27 GiB ASTC
  textures, 0.5 GiB runtime), well inside both headsets. A bake should store placed objects compactly (float
  matrices or position + rotation) and not keep CPU copies of the vertex buffers.

**Next:** S1, with the owner's answers to the questions in §8 (headset, sideload or store, routes). On the PC, `/vrtexarray=1` can be
tried in the headset over Link now; it is off by default until that is done.

### 7.3 S1 and S3 begun (2026-12-21): a pack format, a bake, and a Quest app that builds

Full detail in DESIGN-LOG §17.40.
- **Pack** (`source/VrPack/Pack.cs`): everything the headset needs to draw a route's scenery and the cab, with no
  OpenBVE parsing on the headset: texture layers, meshes as ready vertex buffers, placed objects with OpenBVE's
  visibility range, Rail 0 every 5 m, station stops, light and fog, the cab in the driver's eye space. Lexington with
  the R142: 61 MiB. Not yet: ASTC textures (RGBA now; the headset needs `astcenc` or the GPU's own compressor at bake
  time), sounds, signals, animated objects, other trains, the train's moving parts, light and fog changes along the
  route.
- **The PC draws from a pack** (`/vrpack`) exactly as from its own in-memory arrays (0.00% different), so the bake can
  be checked on the PC before it goes to the headset.
- **The draw-call lever that was left** was the train and the cab: with them on the texture-array path, Lexington's
  busiest station falls from 286 to 202 both eyes (about 101 with multiview, the Quest's way), the A from 578 to 472.
  What remains over 200 is a few stations with many animated objects or the other train in view (Pelham Bay Park on
  the 6, 636; 42nd Street on the A, 472): next, the same instancing for animated objects whose states don't change
  shape.
- **Quest app** (`quest/`): builds to a 7 MB APK that rides a pack station to station in the cab, both eyes in one pass
  (multiview). Not run on a headset. The OpenXR loader for Android (Khronos 1.1.65, Apache 2.0) is in now. Next:
  install over USB (`adb install`), `adb push` a pack to the app's folder, and look.
- **Still open for S1**: controller hands, a way to pick the pack, frame timing on the headset (the 72 fps gate), and
  the owner's questions below.

## 8. Risks and open questions

- **Content rights.** Routes and trains belong to their authors. A standalone build should bake the files the user
  already has, on their PC, and never bundle third-party content in the APK. The R142 TOD permission (D12) covers
  reuse, not redistribution on another platform. Check with the authors before sharing R142 packs.
- **Store listing.** The Horizon Store needs the app to pass Meta's checks (72 fps minimum, VRC). Sideloading needs
  developer mode. Start with sideloading.
- **GLES gaps** in our renderer (clip control, depth precision for long El views) **[verify]**.
- **Dynamic loading** of route/object parsers and train plugins on .NET Android **[verify]**; plan for static
  references.
- **Quest 2 lifetime**: feature updates end in March 2027 and security patches in December 2027. Existing apps keep
  working, but new OS features won't reach it.
- **Owner questions:** which headset do you want first (Quest 3 / 3S, or must the Quest 2 work)? Are sideloaded
  builds enough, or is the store a goal? Which routes must be in the first pack?

## Sources

- Meta, memory limits per headset: https://developers.meta.com/vr/essentials/memory-ram
- Meta, Quest 3 vs Quest 2 comparison (draw calls, 72 Hz): https://developers.meta.com/vr/resources/device-optimization-comparison/
- Meta, OpenXR on Android (mobile): https://developers.meta.com/vr/documentation/native/android/mobile-openxr
- StereoKit (C# OpenXR, Quest via .NET Android): https://stereokit.net/Pages/Guides/Getting-Started.html
- Silk.NET OpenGLES 2.23.0 (Jan 2026): https://www.nuget.org/packages/Silk.NET.OpenGLES
- Quest 2 / Quest Pro final OS update: https://9to5google.com/2026/11/02/the-meta-quest-2-and-quest-pro-are-receiving-their-last-os-updates-soon-heres-what-you-need-to-know/
