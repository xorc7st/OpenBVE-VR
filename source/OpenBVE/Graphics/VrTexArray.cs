// OpenBVE VR: draws the route's static scenery from texture arrays, one draw call per mesh (and per 256 copies) instead of
// one per texture in the mesh, with the cut-out faces (fences, grilles, signs: texels fully clear or fully solid) drawn in
// the same call with an alpha test (docs/standalone-study.md §7, stage S0b). OpenBve.exe /vrtexarray=1 (or =N for the
// layer size in pixels, default 256). Only in the headset view; off by default: plain OpenBVE stays plain.
//
// At load, every static object that the instanced path could draw (no animation, no texture shift) gets a second vertex
// buffer per mesh holding its eligible faces as triangles, each vertex carrying its material colour and its texture's
// layer. The textures are read back from OpenGL (their pixels are freed after upload), scaled to one square size and
// copied into GL_TEXTURE_2D_ARRAY layers. Partly see-through faces (glass) are drawn after the solid ones, blended, the
// meshes far to near (DESIGN §17.40; /vrseethrough=0 leaves them out). Faces that need anything else (glow, emissive, no
// lighting, night textures, additive blending) keep the normal path.
// The same data makes the route pack for a standalone headset (/vrbake, /vrpack; source/VrPack/Pack.cs).
// Not drawn by this path: shadows on the scenery (VR runs without them by default; see Log for the state at build).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using LibRender2.Objects;
using OpenBveApi.Colors;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Textures;
using OpenBveApi.World;
using OpenBveVr.Pack;
using OpenTK.Graphics.OpenGL;
using PixelFormat = OpenTK.Graphics.OpenGL.PixelFormat;

namespace OpenBve.Graphics
{
	internal static class VrTexArray
	{
		/// <summary>/vrtexarray was given.</summary>
		internal static bool Requested;
		/// <summary>The size of every layer in pixels (square).</summary>
		internal static int LayerSize = 256;
		/// <summary>Built and working.</summary>
		internal static bool Active;
		/// <summary>/vrbake=FILE: write the pack (docs/standalone-study.md §7, S3).</summary>
		internal static string BakeFile;
		/// <summary>Partly see-through faces (glass: material alpha below 255, or soft texture alpha) go on this path too, in a
		/// second, blended pass, sorted by mesh far to near (DESIGN §17.40). /vrseethrough=0 leaves them on the normal path.</summary>
		internal static bool SeeThrough = true;
		/// <summary>The player's train's parts (car bodies, bogies, the cars' insides) go on this path too, each drawn with
		/// its matrix of the frame; animated textures and vertex-animated meshes keep the normal path (DESIGN §17.40).
		/// /vrarraytrain=0 leaves the train out.</summary>
		internal static bool Train = true;
		internal static int TrainMeshes;
		/// <summary>The most states a train part may have and still go on the path.</summary>
		private const int MaxTrainStates = 8;
		/// <summary>The meshes of the train's parts (not placed objects: they move).</summary>
		private static readonly HashSet<Mesh> trainMeshes = new HashSet<Mesh>();
		internal static int SeeThroughTaken;
		/// <summary>/vrpack=FILE: draw the static scenery from this pack file, with the pack's own visibility, as the
		/// headset will (the route's own copies of the same objects are left out).</summary>
		internal static string PackFile;
		/// <summary>The pack built from the route at load (layers and vertices only kept when baking).</summary>
		internal static RoutePack Built;
		private static ArrayMesh[] packMeshes;
		private static RoutePack drawnPack;
		private static PackVisibility packVisibility;
		private static readonly List<int> shown = new List<int>();
		private static readonly Dictionary<int, List<Matrix4D>> packBatches = new Dictionary<int, List<Matrix4D>>();
		/// <summary>Pack mode: objects shown by the pack's visibility, and those left after the view cull (last eye).</summary>
		internal static int PackShown, PackDrawn;

		/// <summary>Results of the build, for the log and the budget run.</summary>
		internal static int Layers, Arrays, MeshesBuilt, FacesTaken, FacesLeft, ObjectsEligible;
		internal static long ArrayBytes, VertexBytes;
		/// <summary>Faces left on the normal path, by reason: glow, blend mode, emissive/unlit/cross-fade/no alpha, night texture, partly see-through,
		/// texture not loaded, writing too small for a layer, changes while you play.</summary>
		internal static readonly int[] LeftWhy = new int[8];
		/// <summary>Scenery faces with glass in their picture: drawn twice, their solid part and then the rest blended.</summary>
		internal static int GlassTaken;
		/// <summary>Draw calls by this path in the last eye.</summary>
		internal static int LastDrawCalls;

		private const int MaxInstances = 256;
		private const int Floats = RoutePack.FloatsPerVertex; // pos 3, normal 3, uv 2, colour 4, material 4, layer/wrap/flags 4, emission 4

		private sealed class ArrayMesh
		{
			internal int Vao, Vbo;
			/// <summary>Per texture array used: first vertex and vertex count.</summary>
			internal int[] Array, First, Count;
			/// <summary>Per run: 0 solid and cut-outs, 1 blended (see-through).</summary>
			internal int[] Kind;
			/// <summary>The faces drawn by this path, by their place in the mesh's buffer.</summary>
			internal HashSet<int> Faces = new HashSet<int>();
			/// <summary>Bounding sphere in model coordinates: centre x, y, z (as stored), radius.</summary>
			internal float[] Sphere;
		}

		private static readonly Dictionary<Mesh, ArrayMesh> meshes = new Dictionary<Mesh, ArrayMesh>();
		private static readonly HashSet<ObjectState> eligible = new HashSet<ObjectState>();
		/// <summary>Every static object state at the build (for the counts).</summary>
		private static readonly HashSet<ObjectState> eligibleAny = new HashSet<ObjectState>();
		private static readonly List<int> arrayNames = new List<int>();
		/// <summary>Squeezed 4 to 1, as the other pictures (VrPictures, DESIGN §17.46).</summary>
		internal static bool LayersSqueezed;
		/// <summary>The first picture there was with the same dots (the cars have copies of each other's): they share a layer.</summary>
		private static readonly Dictionary<int, Texture> firsts = new Dictionary<int, Texture>();
		private static int program, ubo;
		private static int uProjection, uTex, uIsLight, uLightPos, uLightAmbient, uLightDiffuse, uLightSpecular, uLightModel,
			uBrightness, uIsFog, uFogStart, uFogEnd, uFogColor, uFogDensity, uFogIsLinear, uHalfTexel, uBlend;

		// this frame's batches (the second eye reuses them)
		// (the world pass's, and the cab pass's: the cab is drawn in a pass of its own, DESIGN §17.40)
		private static readonly Dictionary<ArrayMesh, Dictionary<byte, List<ObjectState>>> worldBatches = new Dictionary<ArrayMesh, Dictionary<byte, List<ObjectState>>>();
		private static readonly Dictionary<ArrayMesh, Dictionary<byte, List<ObjectState>>> cabBatches = new Dictionary<ArrayMesh, Dictionary<byte, List<ObjectState>>>();
		private static Dictionary<ArrayMesh, Dictionary<byte, List<ObjectState>>> batches = worldBatches;
		private static readonly Dictionary<ObjectState, bool> seen = new Dictionary<ObjectState, bool>();
		/// <summary>The faces this path took from the last frame's lists (for the budget run's counts).</summary>
		internal static readonly List<FaceState> TakenFaces = new List<FaceState>();
		private static readonly float[] matrixData = new float[MaxInstances * 16];

		internal static void Build(NewRenderer r, Action<string> log)
		{
			Stopwatch sw = Stopwatch.StartNew();
			try
			{
				if (!MakeProgram(log)) return;
				// 1. the objects and meshes the path can draw
				Dictionary<Mesh, List<ObjectState>> byMesh = new Dictionary<Mesh, List<ObjectState>>();
				foreach (ObjectState s in r.StaticObjectStates)
				{
					if (s != null) eligibleAny.Add(s);
					Mesh mesh = s?.Prototype?.Mesh;
					if (mesh == null || mesh.Faces == null || mesh.Faces.Length == 0) continue;
					if (s.Matricies != null && s.Matricies.Length > 0) continue;
					if (s.TextureTranslation != Matrix4D.Identity) continue;
					if (!byMesh.TryGetValue(mesh, out List<ObjectState> list)) byMesh.Add(mesh, list = new List<ObjectState>());
					list.Add(s);
				}

				// 1b. the train's parts: every state of every animated object of every car and bogie
				Dictionary<Mesh, ObjectState> trainParts = new Dictionary<Mesh, ObjectState>();
				bool bake = BakeFile != null;
				if (Train && TrainManager.PlayerTrain != null)
				{
					foreach (var car in TrainManager.PlayerTrain.Cars)
					{
						List<LibRender2.Trains.CarSection> sections = new List<LibRender2.Trains.CarSection>(car.CarSections.Values);
						sections.AddRange(car.FrontBogie.CarSections);
						sections.AddRange(car.RearBogie.CarSections);
						foreach (var section in sections)
						{
							if (section?.Groups == null) continue;
							foreach (var group in section.Groups)
							{
								if (group?.Elements == null) continue;
								foreach (AnimatedObject ao in group.Elements)
								{
									// a part with many states (sign rolls, number displays) stays on the normal path: it would add
									// thousands of meshes for a call or two (the R142 on Lexington: 32,740 meshes, 290 MiB)
									// (a bake takes each of them as it is now: the headset has no other path)
									if (ao?.States == null || ao.States.Length > MaxTrainStates && !bake) continue;
									// these change their shape, their colour or their picture while you play: this path has a copy of its own
									if ((ao.LEDFunction != null || ao.ColorFunction != null || ao.isTimeTableObject) && !bake) continue;
									foreach (ObjectState st in ao.States.Length > MaxTrainStates ? new[] { ao.internalObject } : ao.States)
									{
										Mesh mesh = st?.Prototype?.Mesh;
										if (mesh == null || mesh.Faces == null || mesh.Faces.Length == 0 || byMesh.ContainsKey(mesh) || trainParts.ContainsKey(mesh)) continue;
										trainParts.Add(mesh, st);
									}
								}
							}
						}
					}
				}
				List<KeyValuePair<Mesh, ObjectState>> candidates = new List<KeyValuePair<Mesh, ObjectState>>();
				foreach (var e in byMesh) candidates.Add(new KeyValuePair<Mesh, ObjectState>(e.Key, e.Value[0]));
				foreach (var e in trainParts) candidates.Add(e);

				// 2. the faces of each mesh the path can draw, and the textures they use
				Dictionary<Texture, int> layerOf = new Dictionary<Texture, int>();
				List<Texture> textures = new List<Texture>();
				Dictionary<Mesh, List<int>> facesOf = new Dictionary<Mesh, List<int>>();
				HashSet<MeshFace> blended = new HashSet<MeshFace>(), glass = new HashSet<MeshFace>();
				Dictionary<Texture, byte[]> scaledOf = new Dictionary<Texture, byte[]>(); // read back early, for their see-through parts
				Dictionary<Texture, float[]> softOf = new Dictionary<Texture, float[]>();
				firsts.Clear();
				while (GL.GetError() != ErrorCode.NoError) { }
				foreach (KeyValuePair<Mesh, ObjectState> e in candidates)
				{
					VrMenu.StillLoading();
					Mesh mesh = e.Key;
					if (Array.Exists(mesh.Vertices, v => v is AnimatedVertex)) continue;
					bool train = trainParts.ContainsKey(mesh);
					// (the faces get their place in the buffer when it's made: a train's parts have none yet, and all of a part's
					// faces were noted as the first one's, so the others were drawn on both paths)
					if (mesh.VAO == null) LibRender2.VAOExtensions.CreateOrUpdateVAO(mesh, true, r.DefaultShader.VertexLayout, r);
					List<int> take = new List<int>();
					for (int i = 0; i < mesh.Faces.Length; i++)
					{
						MeshFace f = mesh.Faces[i];
						if (f.Vertices == null || f.Vertices.Length < 3 || f.Material >= mesh.Materials.Length) { FacesLeft++; continue; }
						MeshMaterial m = mesh.Materials[f.Material];
						int why = m.GlowAttenuationData != 0 ? 0
							: m.BlendMode != MeshMaterialBlendMode.Normal ? 1
							: (m.Flags & (MaterialFlags.CrossFadeTexture | MaterialFlags.DisableTextureAlpha)) != 0 ? 2
							: m.NighttimeTexture != null && m.NighttimeTexture != m.DaytimeTexture && !(bake && m.DaytimeTexture != null) ? 3
							: !SeeThrough && !(r.VisibleObjects.IsSolidStaticFace(e.Value, f) || r.VisibleObjects.IsCutoutFace(e.Value, f)) ? 4
							: m.DaytimeTexture != null && m.DaytimeTexture.MultipleFrames && !bake ? 7
							: m.DaytimeTexture != null && GlName(m.DaytimeTexture) == 0 && !Load(ref mesh.Materials[f.Material]) ? 5
							: m.DaytimeTexture != null && !bake && Blurry(mesh, f, m.DaytimeTexture, train) ? 6
							: -1;
						if (why < 0 && r.VisibleObjects.IsCutoutFace(e.Value, f) && Glass(mesh, f, Soft(m.DaytimeTexture, scaledOf, softOf)))
						{
							// not a cut-out but glass (or a shadow, a light's cone): as a cut-out it's solid or gone
							if (train && !bake || !SeeThrough) why = 4;
							else { glass.Add(f); GlassTaken++; }
						}
						if (why >= 0) { FacesLeft++; LeftWhy[why]++; continue; }
						if (SeeThrough && !(r.VisibleObjects.IsSolidStaticFace(e.Value, f) || r.VisibleObjects.IsCutoutFace(e.Value, f)))
						{
							blended.Add(f);
							SeeThroughTaken++;
						}
						if (m.DaytimeTexture != null && !layerOf.ContainsKey(First(m.DaytimeTexture)))
						{
							layerOf.Add(First(m.DaytimeTexture), -1);
							textures.Add(First(m.DaytimeTexture));
						}
						take.Add(i);
					}
					if (take.Count > 0)
					{
						facesOf.Add(mesh, take);
						if (byMesh.TryGetValue(mesh, out List<ObjectState> placed)) ObjectsEligible += placed.Count;
						else { trainMeshes.Add(mesh); TrainMeshes++; }
					}
				}

				// 3. the texture layers (into the pack): layer 0 is plain white (faces without a texture)
				GL.GetInteger(GetPName.MaxArrayTextureLayers, out int maxLayers);
				maxLayers = Math.Max(16, Math.Min(maxLayers, 2048));
				int total = textures.Count + 1;
				RoutePack pack = new RoutePack { LayerSize = LayerSize, LayersPerArray = maxLayers };
				Built = pack;
				int lastActiveUnit;
				GL.GetInteger(GetPName.ActiveTexture, out lastActiveUnit);
				GL.ActiveTexture(TextureUnit.Texture0);
				for (int l = 0; l < total; l++)
				{
					if (l > 0 && scaledOf.TryGetValue(textures[l - 1], out byte[] already))
					{
						layerOf[textures[l - 1]] = l;
						pack.Layers.Add(already);
						continue;
					}
					byte[] scaled = new byte[LayerSize * LayerSize * 4];
					if (l == 0)
					{
						for (int k = 0; k < scaled.Length; k++) scaled[k] = 255;
					}
					else
					{
						Texture t = textures[l - 1];
						layerOf[t] = l;
						ReadScaled(GlName(t), scaled, null);
						VrMenu.StillLoading(0.83 + 0.05 * l / total); // (a picture for the headset now and then: it was still for 6 s)
					}
					pack.Layers.Add(scaled);
				}
				GL.BindTexture(TextureTarget.Texture2D, 0);
				r.LastBoundTexture = null;
				Arrays = (total + maxLayers - 1) / maxLayers;
				Layers = total;

				// 4. one mesh per model (into the pack), the triangles sorted by texture array
				List<MeshFaceVertex> tri = new List<MeshFaceVertex>();
				Dictionary<Mesh, int> indexOf = new Dictionary<Mesh, int>();
				Dictionary<Mesh, HashSet<int>> takenOf = new Dictionary<Mesh, HashSet<int>>();
				foreach (KeyValuePair<Mesh, List<int>> e in facesOf)
				{
					VrMenu.StillLoading();
					Mesh mesh = e.Key;
					List<float>[] perArray = new List<float>[Arrays * 2]; // per array and kind (solid, blended)
					HashSet<int> taken = new HashSet<int>();
					foreach (int i in e.Value)
					{
						MeshFace f = mesh.Faces[i];
						MeshMaterial m = mesh.Materials[f.Material];
						int layer = m.DaytimeTexture == null ? 0 : layerOf[First(m.DaytimeTexture)];
						bool glassy = glass.Contains(f);
						int arr = layer / maxLayers * 2 + (blended.Contains(f) ? 1 : 0);
						List<float> d = perArray[arr] ?? (perArray[arr] = new List<float>());
						// glass is in both runs: its solid part (the frame round it), and all of it blended
						List<float> d2 = glassy ? perArray[arr + 1] ?? (perArray[arr + 1] = new List<float>()) : null;
						tri.Clear();
						VrStaticMerge.Triangulate(f, tri, v => v);
						OpenGlTextureWrapMode wrap = m.WrapMode ?? WrapFromUvs(mesh, f);
						float repS = (wrap & OpenGlTextureWrapMode.RepeatClamp) != 0 ? 1 : 0;
						float repT = (wrap & OpenGlTextureWrapMode.ClampRepeat) != 0 ? 1 : 0;
						bool two = (f.Flags & FaceFlags.Face2Mask) != 0;
						for (int k = 0; k + 2 < tri.Count; k += 3)
						{
							for (int j = 0; j < 3; j++) Put(d, mesh, tri[k + j], m, layer % maxLayers, repS, repT, glassy);
							// (the back with the face's own normal: OpenBVE lights both sides with it, and turned round a canopy's underside went dark)
							if (two) for (int j = 2; j >= 0; j--) Put(d, mesh, tri[k + j], m, layer % maxLayers, repS, repT, glassy);
							if (!glassy) continue;
							for (int j = 0; j < 3; j++) Put(d2, mesh, tri[k + j], m, layer % maxLayers, repS, repT, false);
							if (two) for (int j = 2; j >= 0; j--) Put(d2, mesh, tri[k + j], m, layer % maxLayers, repS, repT, false);
						}
						taken.Add(f.IboStartIndex);
						FacesTaken++;
					}
					List<int> ar = new List<int>(), first = new List<int>(), cnt = new List<int>(), kinds = new List<int>();
					List<float> all = new List<float>();
					for (int kind = 0; kind < 2; kind++)
					{
						for (int a = 0; a < Arrays; a++)
						{
							List<float> run = perArray[a * 2 + kind];
							if (run == null || run.Count == 0) continue;
							ar.Add(a); first.Add(all.Count / Floats); cnt.Add(run.Count / Floats); kinds.Add(kind);
							all.AddRange(run);
						}
					}
					PackMesh pm = new PackMesh { Vertices = all.ToArray(), RunArray = ar.ToArray(), RunFirst = first.ToArray(), RunCount = cnt.ToArray(), RunKind = kinds.ToArray() };
					Sphere(pm);
					indexOf.Add(mesh, pack.Meshes.Count);
					takenOf.Add(mesh, taken);
					pack.Meshes.Add(pm);
				}

				// 5. the placed objects, the track and the stations (into the pack)
				foreach (KeyValuePair<Mesh, List<ObjectState>> e in byMesh)
				{
					if (!indexOf.TryGetValue(e.Key, out int mi)) continue;
					foreach (ObjectState s in e.Value)
					{
						Matrix4D mm = s.ModelMatrix;
						// (a route with quad-tree visibility gives its objects no range: always there, and left out by the view alone)
						bool ranged = s.StartingDistance <= s.EndingDistance;
						pack.Objects.Add(new PackObject { Mesh = mi, Matrix = Rows(mm), Start = ranged ? s.StartingDistance : double.MinValue, End = ranged ? s.EndingDistance : double.MaxValue });
					}
				}
				AddTrackAndStations(r, pack);

				// 6. on the graphics card: from this pack, or (/vrpack) from a pack file
				RoutePack drawn = pack;
				if (PackFile != null)
				{
					drawn = RoutePack.Load(PackFile);
					log(string.Format(CultureInfo.InvariantCulture, "VR pack: loaded {0}: {1} layers, {2} meshes, {3} objects, {4} track points, {5} stations; baked by {6}.",
						PackFile, drawn.Layers.Count, drawn.Meshes.Count, drawn.Objects.Count, drawn.Track.Count, drawn.Stations.Count, drawn.BakedBy));
					if (drawn.LayerSize != 0) LayerSize = drawn.LayerSize;
				}
				Upload(drawn);
				packMeshes = new ArrayMesh[drawn.Meshes.Count];
				for (int i = 0; i < drawn.Meshes.Count; i++)
				{
					VrMenu.StillLoading(0.89 + 0.02 * i / drawn.Meshes.Count);
					packMeshes[i] = UploadMesh(drawn.Meshes[i]);
				}
				foreach (KeyValuePair<Mesh, int> e in indexOf)
				{
					// with a pack file, the train keeps the normal path: the pack doesn't place it
					if (PackFile != null && trainMeshes.Contains(e.Key)) continue;
					// the route's own meshes: which faces this path takes (and, without a pack file, how they're drawn)
					ArrayMesh am = PackFile == null ? packMeshes[e.Value] : new ArrayMesh();
					am.Faces = takenOf[e.Key];
					meshes.Add(e.Key, am);
					MeshesBuilt++;
				}
				if (PackFile != null)
				{
					drawnPack = drawn;
					packVisibility = new PackVisibility(drawn);
				}
				if (BakeFile != null)
				{
					pack.RouteName = Path.GetFileName(Program.CurrentRoute.Information.RouteFile ?? "");
					try
					{
						FileInfo fi = new FileInfo(Program.CurrentRoute.Information.RouteFile);
						pack.RouteFileSize = fi.Length;
						using (var sha = System.Security.Cryptography.SHA1.Create()) pack.RouteHash = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(fi.FullName))).Replace("-", "");
					}
					catch { }
					pack.BakedBy = "OpenBVE VR " + System.Windows.Forms.Application.ProductVersion;
					Color24 la = r.Lighting.OptionAmbientColor, ld = r.Lighting.OptionDiffuseColor;
					pack.Ambient = new[] { la.R / 255f, la.G / 255f, la.B / 255f };
					pack.Diffuse = new[] { ld.R / 255f, ld.G / 255f, ld.B / 255f };
					Vector3 lp = r.Lighting.OptionLightPosition;
					pack.LightDirection = new[] { lp.X, lp.Y, lp.Z };
					Vector4 lm = r.Lighting.LightModel;
					pack.LightModel = new[] { (float)lm.X, (float)lm.Y, (float)lm.Z, (float)lm.W };
					pack.LightingAmount = r.Lighting.OptionLightingResultingAmount;
					pack.FogEnabled = r.Fog.Enabled; pack.FogLinear = r.Fog.IsLinear; pack.FogStart = r.Fog.Start; pack.FogEnd = r.Fog.End; pack.FogDensity = r.Fog.Density;
					pack.FogColor = new[] { r.Fog.Color.R / 255f, r.Fog.Color.G / 255f, r.Fog.Color.B / 255f };
					pack.AheadDistance = Interface.CurrentOptions.ViewingDistance;
					pack.BehindDistance = Interface.CurrentOptions.ViewingDistance;
					// saved once the cab has been seen from the driver's seat (CaptureCab), or without it after a while
					bakeLog = log;
					bakePending = pack;
					meshIndex = new Dictionary<ArrayMesh, int>();
					foreach (KeyValuePair<Mesh, int> e in indexOf)
					{
						if (meshes.TryGetValue(e.Key, out ArrayMesh am)) meshIndex[am] = e.Value;
					}
				}
				if (BakeFile == null)
				{
					// not kept: the pixels and vertices are on the graphics card now
					pack.Layers.Clear();
					foreach (PackMesh pm in pack.Meshes) pm.Vertices = null;
				}
				if (drawn != pack)
				{
					drawn.Layers.Clear();
					foreach (PackMesh pm in drawn.Meshes) pm.Vertices = null;
				}

				r.lastVAO = -1;
				foreach (KeyValuePair<Mesh, List<ObjectState>> e in byMesh)
				{
					if (!meshes.ContainsKey(e.Key)) continue;
					foreach (ObjectState s in e.Value) eligible.Add(s);
				}

				ubo = GL.GenBuffer();
				GL.BindBuffer(BufferTarget.UniformBuffer, ubo);
				GL.BufferData(BufferTarget.UniformBuffer, new IntPtr(MaxInstances * 64), IntPtr.Zero, BufferUsageHint.DynamicDraw);
				GL.BindBuffer(BufferTarget.UniformBuffer, 0);
				GL.ActiveTexture((TextureUnit)lastActiveUnit);
				ErrorCode err = GL.GetError();
				if (err != ErrorCode.NoError) throw new OutOfMemoryException("the graphics card said " + err);
				Active = MeshesBuilt > 0;
				log(string.Format(CultureInfo.InvariantCulture,
					"VR texture arrays: {0} layers of {1} px in {2} array(s) ({3:0} MiB), {4} meshes ({5:0} MiB vertices), {6} objects, {7} faces taken (" + SeeThroughTaken + " of them see-through, blended; " + GlassTaken + " with glass; " + TrainMeshes + " meshes of the train), {8} left ({12}), shadows {9}, {10:0.0} s, GL {11}",
					Layers, LayerSize, Arrays, ArrayBytes / 1048576.0, MeshesBuilt, VertexBytes / 1048576.0, ObjectsEligible, FacesTaken, FacesLeft,
					r.ShadowsEnabled ? "on (not drawn on this path)" : "off", sw.Elapsed.TotalSeconds, err,
					string.Format(CultureInfo.InvariantCulture, "glow {0}, blend {1}, cross-fade or texture alpha off {2}, night texture {3}, see-through {4}, texture not loaded {5}, small writing {6}, changes {7}", LeftWhy[0], LeftWhy[1], LeftWhy[2], LeftWhy[3], LeftWhy[4], LeftWhy[5], LeftWhy[6], LeftWhy[7])));
			}
			catch (Exception ex)
			{
				Forget(r);
				log("VR texture arrays: failed, everything is drawn the normal way: " + ex.Message);
				Trouble = ex is OutOfMemoryException ? "Faster drawing stays off this time:\nthe graphics card hasn't enough memory for it." : "Faster drawing stays off this time:\nit couldn't be made (see the log).";
			}
		}

		/// <summary>Why it's off though it was asked for, to tell the player once the game runs; or null.</summary>
		internal static string Trouble;

		/// <summary>Lets go of all that was made: the scenery and the train are drawn the normal way.</summary>
		private static void Forget(NewRenderer r)
		{
			Active = false;
			HashSet<ArrayMesh> made = new HashSet<ArrayMesh>(meshes.Values);
			if (packMeshes != null) made.UnionWith(packMeshes);
			foreach (ArrayMesh am in made)
			{
				if (am == null) continue;
				if (am.Vao != 0) GL.DeleteVertexArray(am.Vao);
				if (am.Vbo != 0) GL.DeleteBuffer(am.Vbo);
			}
			foreach (int name in arrayNames) GL.DeleteTexture(name);
			arrayNames.Clear();
			meshes.Clear();
			trainMeshes.Clear();
			eligible.Clear();
			packMeshes = null;
			drawnPack = null;
			bakePending = null;
			Built = null;
			GL.BindVertexArray(0);
			GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
			GL.ActiveTexture(TextureUnit.Texture0);
			GL.BindTexture(TextureTarget.Texture2D, 0);
			r.lastVAO = -1;
			r.LastBoundTexture = null;
			while (GL.GetError() != ErrorCode.NoError) { }
		}

		private static Texture First(Texture t)
		{
			int dots = LibRender2.Textures.VrPictures.Dots(GlName(t));
			if (dots == 0) return t;
			if (!firsts.TryGetValue(dots, out Texture first)) firsts.Add(dots, first = t);
			return first;
		}

		/// <summary>A picture's soft parts are counted in this many squares each way.</summary>
		private const int SoftSquares = 64;

		/// <summary>Where a picture is half see-through, as glass is: the share of each of its 64 x 64 squares, or null when it's
		/// nowhere. The thin soft edge of a cut-out doesn't count: its neighbours are clear or solid.</summary>
		private static float[] Soft(Texture t, Dictionary<Texture, byte[]> scaledOf, Dictionary<Texture, float[]> softOf)
		{
			if (t == null || t.Transparency != TextureTransparencyType.Alpha) return null;
			t = First(t);
			if (softOf.TryGetValue(t, out float[] soft)) return soft;
			byte[] scaled = new byte[LayerSize * LayerSize * 4];
			soft = new float[SoftSquares * SoftSquares];
			ReadScaled(GlName(t), scaled, soft);
			Program.Renderer.LastBoundTexture = null;
			scaledOf[t] = scaled;
			bool any = false;
			foreach (float share in soft) any |= share > 0f;
			softOf[t] = any ? soft : null;
			VrMenu.StillLoading();
			return softOf[t];
		}

		/// <summary>Is the part of the picture this face shows glass (more than 3 % of it)?</summary>
		private static bool Glass(Mesh mesh, MeshFace f, float[] soft)
		{
			if (soft == null) return false;
			Part(mesh, f, out Vector2 min, out Vector2 max, out _);
			int x0 = 0, y0 = 0, x1 = SoftSquares - 1, y1 = SoftSquares - 1;
			if (min.X > -0.001 && max.X < 1.001)
			{
				x0 = Math.Max(0, Math.Min(x1, (int)(min.X * SoftSquares)));
				x1 = Math.Max(x0, Math.Min(x1, (int)Math.Ceiling(max.X * SoftSquares) - 1));
			}
			if (min.Y > -0.001 && max.Y < 1.001)
			{
				y0 = Math.Max(0, Math.Min(y1, (int)(min.Y * SoftSquares)));
				y1 = Math.Max(y0, Math.Min(y1, (int)Math.Ceiling(max.Y * SoftSquares) - 1));
			}
			double sum = 0;
			for (int y = y0; y <= y1; y++)
			for (int x = x0; x <= x1; x++) sum += soft[y * SoftSquares + x];
			return sum > 0.03 * (x1 - x0 + 1) * (y1 - y0 + 1);
		}

		/// <summary>The part of its picture a face shows, and how big the face is (its longest side, metres).</summary>
		private static void Part(Mesh mesh, MeshFace f, out Vector2 min, out Vector2 max, out double size)
		{
			min = new Vector2(double.MaxValue, double.MaxValue);
			max = new Vector2(double.MinValue, double.MinValue);
			Vector3 lo = new Vector3(double.MaxValue, double.MaxValue, double.MaxValue), hi = new Vector3(double.MinValue, double.MinValue, double.MinValue);
			foreach (MeshFaceVertex fv in f.Vertices)
			{
				VertexTemplate v = mesh.Vertices[fv.Index];
				min = new Vector2(Math.Min(min.X, v.TextureCoordinates.X), Math.Min(min.Y, v.TextureCoordinates.Y));
				max = new Vector2(Math.Max(max.X, v.TextureCoordinates.X), Math.Max(max.Y, v.TextureCoordinates.Y));
				lo = new Vector3(Math.Min(lo.X, v.Coordinates.X), Math.Min(lo.Y, v.Coordinates.Y), Math.Min(lo.Z, v.Coordinates.Z));
				hi = new Vector3(Math.Max(hi.X, v.Coordinates.X), Math.Max(hi.Y, v.Coordinates.Y), Math.Max(hi.Z, v.Coordinates.Z));
			}
			size = Math.Max(hi.X - lo.X, Math.Max(hi.Y - lo.Y, hi.Z - lo.Z));
		}

		/// <summary>Would this face lose its writing in a layer? The cab's and the train's faces with a large picture (gauges, labels,
		/// numbers, seen from near), and small things of the scenery that show less than 400 dots a metre of it (signs, plates).</summary>
		private static bool Blurry(Mesh mesh, MeshFace f, Texture t, bool train)
		{
			if (Math.Max(t.Width, t.Height) <= 2 * LayerSize) return false;
			if (train) return true;
			Part(mesh, f, out Vector2 min, out Vector2 max, out double size);
			return size > 0.01 && size < 2.0 && Math.Max(max.X - min.X, max.Y - min.Y) * LayerSize < 400.0 * size;
		}

		private static double[] Rows(Matrix4D m)
		{
			return new[]
			{
				m.Row0.X, m.Row0.Y, m.Row0.Z, m.Row0.W, m.Row1.X, m.Row1.Y, m.Row1.Z, m.Row1.W,
				m.Row2.X, m.Row2.Y, m.Row2.Z, m.Row2.W, m.Row3.X, m.Row3.Y, m.Row3.Z, m.Row3.W
			};
		}

		private static Matrix4D FromRows(double[] a)
		{
			return new Matrix4D(new Vector4(a[0], a[1], a[2], a[3]), new Vector4(a[4], a[5], a[6], a[7]), new Vector4(a[8], a[9], a[10], a[11]), new Vector4(a[12], a[13], a[14], a[15]));
		}

		/// <summary>The bounding sphere of a pack mesh, in its own coordinates (z as stored).</summary>
		private static void Sphere(PackMesh pm)
		{
			float[] v = pm.Vertices;
			if (v.Length == 0) return;
			float lx = float.MaxValue, ly = float.MaxValue, lz = float.MaxValue, hx = float.MinValue, hy = float.MinValue, hz = float.MinValue;
			for (int i = 0; i < v.Length; i += Floats)
			{
				lx = Math.Min(lx, v[i]); ly = Math.Min(ly, v[i + 1]); lz = Math.Min(lz, v[i + 2]);
				hx = Math.Max(hx, v[i]); hy = Math.Max(hy, v[i + 1]); hz = Math.Max(hz, v[i + 2]);
			}
			pm.CentreX = 0.5f * (lx + hx); pm.CentreY = 0.5f * (ly + hy); pm.CentreZ = 0.5f * (lz + hz);
			pm.Radius = 0.5f * (float)Math.Sqrt((hx - lx) * (hx - lx) + (hy - ly) * (hy - ly) + (hz - lz) * (hz - lz));
		}

		/// <summary>Rail 0 every 5 m, and the stations' stop positions.</summary>
		private static void AddTrackAndStations(NewRenderer r, RoutePack pack)
		{
			try
			{
				var track = Program.CurrentRoute.Tracks[0];
				// (not the number of elements times the block: a route with curves has five a block, and the ride went on for hours)
				double length = track.Elements[track.Elements.Length - 1].StartingTrackPosition + Program.CurrentRoute.BlockLength;
				OpenBveApi.Routes.TrackFollower f = new OpenBveApi.Routes.TrackFollower(Program.CurrentHost) { TrackIndex = 0 };
				for (double d = 0; d <= length; d += 5.0)
				{
					f.UpdateAbsolute(d, true, false);
					pack.Track.Add(new PackTrackPoint
					{
						TrackPosition = d, X = f.WorldPosition.X, Y = f.WorldPosition.Y, Z = f.WorldPosition.Z,
						DirX = f.WorldDirection.X, DirY = f.WorldDirection.Y, DirZ = f.WorldDirection.Z,
						UpX = f.WorldUp.X, UpY = f.WorldUp.Y, UpZ = f.WorldUp.Z
					});
				}
				foreach (var st in Program.CurrentRoute.Stations)
				{
					double stop;
					try { stop = st.GetStopPosition(TrainManager.PlayerTrain); } catch { stop = st.DefaultTrackPosition; }
					pack.Stations.Add(new PackStation { Name = st.Name, StopPosition = stop });
				}
			}
			catch (Exception)
			{
			}
		}

		/// <summary>The texture arrays, from a pack's layers: squeezed when the card can, else as they are.</summary>
		private static void Upload(RoutePack pack)
		{
			LayersSqueezed = LibRender2.Textures.VrPictures.On && pack.LayerSize % 4 == 0;
			if (LayersSqueezed)
			{
				try
				{
					UploadLayers(pack);
					return;
				}
				catch (InvalidOperationException e)
				{
					Program.FileSystem.AppendToLogFile("VR texture arrays: not squeezed: " + e.Message);
				}
				foreach (int name in arrayNames) GL.DeleteTexture(name);
				arrayNames.Clear();
				ArrayBytes = 0;
				LayersSqueezed = false;
			}
			UploadLayers(pack);
		}

		private static void UploadLayers(RoutePack pack)
		{
			int per = Math.Max(1, pack.LayersPerArray);
			GL.GetInteger(GetPName.MaxArrayTextureLayers, out int maxLayers);
			if (per > maxLayers) throw new InvalidOperationException("pack has " + per + " layers per array, this GPU takes " + maxLayers);
			int total = pack.Layers.Count;
			Arrays = (total + per - 1) / per;
			Layers = total;
			int size = pack.LayerSize;
			int levels = 1 + (int)Math.Floor(Math.Log(size, 2));
			int one = 0; // (each layer comes by here to be squeezed)
			if (LayersSqueezed)
			{
				one = GL.GenTexture();
				GL.BindTexture(TextureTarget.Texture2D, one);
				GL.TexStorage2D(TextureTarget2d.Texture2D, levels, SizedInternalFormat.Rgba8, size, size);
			}
			GL.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
			for (int a = 0; a < Arrays; a++)
			{
				int count = Math.Min(per, total - a * per);
				int name = GL.GenTexture();
				arrayNames.Add(name);
				GL.BindTexture(TextureTarget.Texture2DArray, name);
				GL.TexStorage3D(TextureTarget3d.Texture2DArray, levels, LayersSqueezed ? (SizedInternalFormat)LibRender2.Textures.VrPictures.Bc7 : SizedInternalFormat.Rgba8, size, size, count);
				ErrorCode err = GL.GetError();
				if (err != ErrorCode.NoError || PretendNoRoom)
				{
					if (one != 0) GL.DeleteTexture(one);
					throw new OutOfMemoryException("no room for " + count + " layers of " + size + " px (" + err + ")");
				}
				for (int l = 0; l < count; l++)
				{
					if (LayersSqueezed)
					{
						GL.BindTexture(TextureTarget.Texture2D, one);
						GL.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, size, size, PixelFormat.Rgba, PixelType.UnsignedByte, pack.Layers[a * per + l]);
						GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
						bool fine = LibRender2.Textures.VrPictures.Layer(one, size, levels, name, l);
						if (fine && l % 32 != 0 && l + 1 < count) continue;
						if (!fine || GL.GetError() != ErrorCode.NoError)
						{
							GL.DeleteTexture(one);
							throw new InvalidOperationException("the graphics card reported an error at layer " + (a * per + l));
						}
						VrMenu.StillLoading();
						continue;
					}
					GL.TexSubImage3D(TextureTarget.Texture2DArray, 0, 0, 0, l, size, size, 1, PixelFormat.Rgba, PixelType.UnsignedByte, pack.Layers[a * per + l]);
				}
				GL.BindTexture(TextureTarget.Texture2DArray, name);
				if (!LayersSqueezed) GL.GenerateMipmap(GenerateMipmapTarget.Texture2DArray);
				GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
				GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
				GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
				GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
				if (LibRender2.Textures.TextureManager.VrAnisotropy > 0)
				{
					// as every other picture in VR (TextureManager): without it platforms and track ahead of you were a smear
					GL.TexParameter(TextureTarget.Texture2DArray, (TextureParameterName)ExtTextureFilterAnisotropic.TextureMaxAnisotropyExt, LibRender2.Textures.TextureManager.VrAnisotropy);
					GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureLodBias, LibRender2.Textures.TextureManager.VrLodBias);
				}
				ArrayBytes += (long)size * size * (LayersSqueezed ? 1 : 4) * count * 4 / 3;
			}
			if (one != 0) GL.DeleteTexture(one);
			GL.BindTexture(TextureTarget.Texture2D, 0);
			GL.BindTexture(TextureTarget.Texture2DArray, 0);
		}

		/// <summary>Self-test: as if the graphics card had no room left.</summary>
		internal static bool PretendNoRoom;

		private static ArrayMesh UploadMesh(PackMesh pm)
		{
			ArrayMesh am = new ArrayMesh { Array = pm.RunArray, First = pm.RunFirst, Count = pm.RunCount, Kind = pm.RunKind };
			am.Vao = GL.GenVertexArray();
			am.Vbo = GL.GenBuffer();
			GL.BindVertexArray(am.Vao);
			GL.BindBuffer(BufferTarget.ArrayBuffer, am.Vbo);
			GL.BufferData(BufferTarget.ArrayBuffer, new IntPtr(pm.Vertices.Length * 4), pm.Vertices, BufferUsageHint.StaticDraw);
			VertexBytes += pm.Vertices.Length * 4L;
			int stride = Floats * 4;
			int[] sizes = { 3, 3, 2, 4, 4, 4, 4 };
			int offset = 0;
			for (int loc = 0; loc < sizes.Length; loc++)
			{
				GL.EnableVertexAttribArray(loc);
				GL.VertexAttribPointer(loc, sizes[loc], VertexAttribPointerType.Float, false, stride, offset);
				offset += sizes[loc] * 4;
			}
			GL.BindVertexArray(0);
			GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
			am.Sphere = new[] { pm.CentreX, pm.CentreY, pm.CentreZ, pm.Radius };
			return am;
		}

		private static void Put(List<float> d, Mesh mesh, MeshFaceVertex fv, MeshMaterial m, int layer, float repS, float repT, bool solidPart)
		{
			VertexTemplate v = mesh.Vertices[fv.Index];
			Color128 c = (v as ColoredVertex)?.Color ?? Color128.White;
			d.Add((float)v.Coordinates.X); d.Add((float)v.Coordinates.Y); d.Add((float)v.Coordinates.Z);
			d.Add((float)fv.Normal.X); d.Add((float)fv.Normal.Y); d.Add((float)fv.Normal.Z);
			d.Add((float)v.TextureCoordinates.X); d.Add((float)v.TextureCoordinates.Y);
			d.Add(c.R); d.Add(c.G); d.Add(c.B); d.Add(c.A);
			Color32 mc = m.Color;
			d.Add(mc.R / 255f); d.Add(mc.G / 255f); d.Add(mc.B / 255f); d.Add(mc.A / 255f);
			// flags as OpenBVE's material flags: 1 emissive, 4 unlit; and 256: only its solid part here (glass)
			d.Add(layer); d.Add(repS); d.Add(repT); d.Add((float)((int)m.Flags & ((int)MaterialFlags.Emissive | (int)MaterialFlags.DisableLighting)) + (solidPart ? 256 : 0));
			Color24 e = (m.Flags & MaterialFlags.Emissive) != 0 ? (Color24)m.EmissiveColor : Color24.Black;
			d.Add(e.R / 255f); d.Add(e.G / 255f); d.Add(e.B / 255f); d.Add(0);
		}

		/// <summary>OpenBVE's own rule when a material leaves the wrap mode open: repeat along an axis whose UVs leave 0..1.</summary>
		private static OpenGlTextureWrapMode WrapFromUvs(Mesh mesh, MeshFace f)
		{
			bool s = false, t = false;
			foreach (MeshFaceVertex fv in f.Vertices)
			{
				Vector2 uv = mesh.Vertices[fv.Index].TextureCoordinates;
				if (uv.X < 0 || uv.X > 1) s = true;
				if (uv.Y < 0 || uv.Y > 1) t = true;
			}
			return s ? (t ? OpenGlTextureWrapMode.RepeatRepeat : OpenGlTextureWrapMode.RepeatClamp) : (t ? OpenGlTextureWrapMode.ClampRepeat : OpenGlTextureWrapMode.ClampClamp);
		}

		/// <summary>Loads a material's texture into OpenGL, as the normal draw would the first time it's seen.</summary>
		internal static bool Load(ref MeshMaterial m)
		{
			OpenGlTextureWrapMode wrap = m.WrapMode ?? OpenGlTextureWrapMode.RepeatRepeat;
			Program.CurrentHost.LoadTexture(ref m.DaytimeTexture, wrap);
			return GlName(m.DaytimeTexture) != 0;
		}

		internal static int GlName(Texture t)
		{
			for (int w = 3; w >= 0; w--)
			{
				OpenGlTexture g = t.OpenGlTextures[w];
				if (g != null && g.Valid && g.Name != 0) return g.Name;
			}
			return 0;
		}

		/// <summary>Reads a texture back from OpenGL and scales it (bilinear, from the nearest mip level at least as big) to the layer size.</summary>
		/// <param name="soft">Filled in with where it's half see-through (see Soft), or null.</param>
		private static void ReadScaled(int name, byte[] into, float[] soft)
		{
			GL.BindTexture(TextureTarget.Texture2D, name);
			GL.GetTexLevelParameter(TextureTarget.Texture2D, 0, GetTextureParameter.TextureWidth, out int w);
			GL.GetTexLevelParameter(TextureTarget.Texture2D, 0, GetTextureParameter.TextureHeight, out int h);
			if (w <= 0 || h <= 0) { for (int k = 0; k < into.Length; k++) into[k] = 255; return; }
			byte[] src = new byte[w * h * 4];
			GL.PixelStore(PixelStoreParameter.PackAlignment, 1);
			GL.GetTexImage(TextureTarget.Texture2D, 0, PixelFormat.Rgba, PixelType.UnsignedByte, src);
			GL.GetTexLevelParameter(TextureTarget.Texture2D, 0, GetTextureParameter.TextureInternalFormat, out int format);
			if (format == (int)PixelInternalFormat.R8)
			{
				// a grey picture is kept as red alone, and only its drawing makes that grey: read back, it's red
				for (int k = 0; k < src.Length; k += 4) src[k + 1] = src[k + 2] = src[k];
			}
			if (soft != null)
			{
				for (int y = 0; y < h; y++)
				{
					int row = y * SoftSquares / h * SoftSquares;
					for (int x = 0; x < w; x++)
					{
						int p = (y * w + x) * 4 + 3, a = src[p];
						if (a < 8 || a > 247) continue;
						if (x + 1 < w && Math.Abs(src[p + 4] - a) > 16 || y + 1 < h && Math.Abs(src[p + w * 4] - a) > 16) continue;
						soft[row + x * SoftSquares / w]++;
					}
				}
				float each = (float)SoftSquares * SoftSquares / ((float)w * h);
				for (int k = 0; k < soft.Length; k++) soft[k] = Math.Min(1f, soft[k] * each);
			}
			int n = LayerSize;
			// box filter when shrinking a lot, bilinear otherwise
			for (int y = 0; y < n; y++)
			{
				double y0 = (double)y * h / n, y1 = (double)(y + 1) * h / n;
				for (int x = 0; x < n; x++)
				{
					double x0 = (double)x * w / n, x1 = (double)(x + 1) * w / n;
					int ix0 = (int)x0, iy0 = (int)y0, ix1 = Math.Max(ix0 + 1, (int)Math.Ceiling(x1)), iy1 = Math.Max(iy0 + 1, (int)Math.Ceiling(y1));
					ix1 = Math.Min(ix1, w); iy1 = Math.Min(iy1, h);
					int o = (y * n + x) * 4;
					if (ix1 - ix0 <= 1 && iy1 - iy0 <= 1)
					{
						// magnifying: bilinear
						double fx = (x + 0.5) * w / n - 0.5, fy = (y + 0.5) * h / n - 0.5;
						int ax = Math.Max(0, Math.Min(w - 1, (int)Math.Floor(fx))), ay = Math.Max(0, Math.Min(h - 1, (int)Math.Floor(fy)));
						int bx = Math.Min(w - 1, ax + 1), by = Math.Min(h - 1, ay + 1);
						double tx = Math.Max(0, Math.Min(1, fx - ax)), ty = Math.Max(0, Math.Min(1, fy - ay));
						for (int c = 0; c < 4; c++)
						{
							double top = src[(ay * w + ax) * 4 + c] * (1 - tx) + src[(ay * w + bx) * 4 + c] * tx;
							double bot = src[(by * w + ax) * 4 + c] * (1 - tx) + src[(by * w + bx) * 4 + c] * tx;
							into[o + c] = (byte)Math.Round(top * (1 - ty) + bot * ty);
						}
					}
					else
					{
						int sr = 0, sg = 0, sb = 0, sa = 0, cnt = 0;
						for (int yy = iy0; yy < iy1; yy++)
						for (int xx = ix0; xx < ix1; xx++)
						{
							int p = (yy * w + xx) * 4;
							sr += src[p]; sg += src[p + 1]; sb += src[p + 2]; sa += src[p + 3]; cnt++;
						}
						into[o] = (byte)(sr / cnt); into[o + 1] = (byte)(sg / cnt); into[o + 2] = (byte)(sb / cnt); into[o + 3] = (byte)(sa / cnt);
					}
				}
			}
		}

		// The same lighting and fog as default.vert / default.frag for a lit, non-emissive face without shadows; the
		// material colour comes per vertex, the texture from an array layer, and cut-outs are discarded below half alpha.
		private const string VertexSource = @"#version 410 core
layout(location = 0) in vec3 iPosition;
layout(location = 1) in vec3 iNormal;
layout(location = 2) in vec2 iUv;
layout(location = 3) in vec4 iColor;
layout(location = 4) in vec4 iMaterial;
layout(location = 5) in vec4 iLayer;
layout(location = 6) in vec4 iEmission;
uniform mat4 uProjection;
layout (std140) uniform uInstances { mat4 instances[256]; };
uniform bool uIsLight;
uniform vec3 uLightPos;
uniform vec3 uLightAmbient;
uniform vec3 uLightDiffuse;
uniform vec3 uLightSpecular;
uniform vec4 uLightModel;
out vec4 oViewPos;
out vec2 oUv;
out vec4 oColor;
out vec4 oLight;
flat out vec4 oLayer;
out float oOpacity;
void main()
{
	mat4 mv = instances[gl_InstanceID];
	oOpacity = iMaterial.a;
	oViewPos = mv * vec4(iPosition.x, iPosition.y, -iPosition.z, 1.0);
	gl_Position = uProjection * oViewPos;
	vec3 n = mat3(transpose(inverse(mv))) * vec3(iNormal.x, iNormal.y, -iNormal.z);
	float l2 = dot(n, n);
	n = l2 < 1e-10 ? vec3(0.0, 1.0, 0.0) : n * inversesqrt(l2);
	int flags = int(iLayer.w + 0.5);
	if (uIsLight && (flags & 4) == 0)
	{
		float nDotVP = max(0.0, dot(n, uLightPos));
		float nDotHV = max(0.0, dot(n, normalize(oViewPos.xyz + uLightPos)));
		float pf = nDotVP == 0.0 ? 0.0 : nDotHV;
		// as default.vert: an emissive material adds its emission (and its colour times the light model)
		vec4 scene = (flags & 1) != 0 ? vec4(iEmission.rgb, 1.0) + iMaterial * uLightModel : uLightModel;
		vec4 c = scene + vec4(uLightAmbient, 1.0) * iMaterial + vec4(uLightDiffuse, 1.0) * nDotVP * iMaterial + vec4(uLightSpecular, 1.0) * pf * iMaterial;
		oLight = clamp(c, 0.0, 1.0);
	}
	else
	{
		oLight = iMaterial;
	}
	oUv = iUv;
	oColor = iColor;
	oLayer = iLayer;
}";

		private const string FragmentSource = @"#version 410 core
in vec4 oViewPos;
in vec2 oUv;
in vec4 oColor;
in vec4 oLight;
flat in vec4 oLayer;
in float oOpacity;
uniform bool uBlend;
uniform sampler2DArray uTex;
uniform float uHalfTexel;
uniform float uBrightness;
uniform bool uIsFog;
uniform float uFogStart;
uniform float uFogEnd;
uniform vec3 uFogColor;
uniform float uFogDensity;
uniform bool uFogIsLinear;
out vec4 fragColor;
void main()
{
	vec2 uv = oUv;
	if (oLayer.y < 0.5) uv.x = clamp(uv.x, uHalfTexel, 1.0 - uHalfTexel);
	if (oLayer.z < 0.5) uv.y = clamp(uv.y, uHalfTexel, 1.0 - uHalfTexel);
	vec4 c = vec4(oColor.rgb, 1.0) * texture(uTex, vec3(uv, oLayer.x));
	c.a *= oOpacity;
	// as default.frag: emissive and unlit materials take the light whole and no day/night brightness
	int flags = int(oLayer.w + 0.5);
	bool plain = (flags & 5) == 0;
	if (plain) c.a *= oLight.a; else c *= oLight;
	if (uBlend)
	{
		if (c.a < 0.004) discard;
	}
	else
	{
		if (c.a < (flags >= 256 ? 0.99 : 0.5)) discard; // (256: glass, whose rest is blended afterwards)
		c.a = 1.0;
	}
	if (plain) c.rgb *= uBrightness * oLight.rgb;
	float f = 1.0;
	if (uIsFog)
	{
		f = uFogIsLinear ? clamp((uFogEnd - length(oViewPos)) / (uFogEnd - uFogStart), 0.0, 1.0)
			: exp(-pow(uFogDensity / gl_FragCoord.w, 2.0));
	}
	fragColor = vec4(mix(uFogColor, c.rgb, f), c.a);
}";

		private static bool MakeProgram(Action<string> log)
		{
			int vs = Compile(ShaderType.VertexShader, "vertex", VertexSource, log);
			int fs = Compile(ShaderType.FragmentShader, "fragment", FragmentSource, log);
			if (vs == 0 || fs == 0) return false;
			program = GL.CreateProgram();
			GL.AttachShader(program, vs);
			GL.AttachShader(program, fs);
			GL.BindFragDataLocation(program, 0, "fragColor");
			GL.LinkProgram(program);
			GL.DeleteShader(vs);
			GL.DeleteShader(fs);
			GL.GetProgram(program, GetProgramParameterName.LinkStatus, out int ok);
			if (ok == 0)
			{
				log("VR texture arrays: shader link failed: " + GL.GetProgramInfoLog(program));
				return false;
			}
			int block = GL.GetUniformBlockIndex(program, "uInstances");
			GL.UniformBlockBinding(program, block, 2);
			int U(string n) => GL.GetUniformLocation(program, n);
			uProjection = U("uProjection"); uTex = U("uTex"); uIsLight = U("uIsLight"); uLightPos = U("uLightPos");
			uLightAmbient = U("uLightAmbient"); uLightDiffuse = U("uLightDiffuse"); uLightSpecular = U("uLightSpecular");
			uLightModel = U("uLightModel"); uBrightness = U("uBrightness"); uIsFog = U("uIsFog"); uFogStart = U("uFogStart");
			uFogEnd = U("uFogEnd"); uFogColor = U("uFogColor"); uFogDensity = U("uFogDensity"); uFogIsLinear = U("uFogIsLinear");
			uHalfTexel = U("uHalfTexel");
			uBlend = U("uBlend");
			return true;
		}

		private static int Compile(ShaderType type, string what, string source, Action<string> log)
		{
			int s = GL.CreateShader(type);
			GL.ShaderSource(s, source);
			GL.CompileShader(s);
			GL.GetShader(s, ShaderParameter.CompileStatus, out int ok);
			if (ok == 0)
			{
				log("VR texture arrays: " + what + " shader: " + GL.GetShaderInfoLog(s));
				GL.DeleteShader(s);
				return 0;
			}
			return s;
		}

		/// <summary>Takes out of the frame's face lists the faces this path draws, and groups their objects by mesh.</summary>
		/// <summary>Faces of the last frame left on the normal path: no object, face not taken, object not static (its mesh is
		/// on this path), object not static (mesh not on it), static but its mesh not built.</summary>
		internal static readonly int[] KeptWhy = new int[5];

		/// <summary>Takes this frame's faces of one pass: the world's (first), then the cab's (cab = true).</summary>
		internal static void Take(ref List<FaceState> opaque, ref List<FaceState> alpha, bool cab = false)
		{
			batches = cab ? cabBatches : worldBatches;
			if (!cab)
			{
				Array.Clear(KeptWhy, 0, KeptWhy.Length);
				TakenFaces.Clear();
			}
			// (the lists stay and are only emptied: made anew they were 60 to 250 kB of garbage a frame, DESIGN §17.44)
			foreach (var b in batches.Values)
			{
				foreach (var l in b.Values) l.Clear();
			}
			seen.Clear();
			int k = cab ? 2 : 0;
			opaque = Filter(opaque, keptLists[k]);
			alpha = Filter(alpha, keptLists[k + 1]);
			// pack mode with a baked cab: the pack's cab is drawn for the parts on the path (see Draw); what's left
			// (night textures and the like) stays on the normal path here, though the headset has no copy of it
			if (!cab && drawnPack != null) TakeFromPack(Program.Renderer);
		}

		private static RoutePack bakePending;
		private static Action<string> bakeLog;
		private static Dictionary<ArrayMesh, int> meshIndex;

		/// <summary>The cab as it stands, from the car's own list of parts (not from what was drawn: that's only what was in view, and not
		/// what the kit has cut), in the space of the driver's eye.</summary>
		private static string CaptureCab()
		{
			RoutePack pack = bakePending;
			var train = TrainManager.PlayerTrain;
			var car = train.Cars[train.DriverCar];
			VrWalk.Frame(car, out Vector3 centre, out Vector3 dir, out Vector3 up, out Vector3 side);
			Vector3 eye = VrWalk.FromCar(car, car.Driver);
			// the frame in the model matrices' world (z flipped)
			double ox = eye.X, oy = eye.Y, oz = -eye.Z;
			double rx = side.X, ry = side.Y, rz = -side.Z, ux = up.X, uy = up.Y, uz = -up.Z, fx = dir.X, fy = dir.Y, fz = -dir.Z;
			Matrix4D w2l = new Matrix4D(
				new Vector4(rx, ux, -fx, 0), new Vector4(ry, uy, -fy, 0), new Vector4(rz, uz, -fz, 0),
				new Vector4(-(ox * rx + oy * ry + oz * rz), -(ox * ux + oy * uy + oz * uz), ox * fx + oy * fy + oz * fz, 1));
			int parts = 0, triangles = 0, left = 0;
			if (car.CarSections.TryGetValue(LibRender2.Trains.CarSectionType.Interior, out LibRender2.Trains.CarSection section))
			{
				for (int g = 0; g < section.Groups.Length; g++)
				{
					if (g != 0 && g != section.CurrentAdditionalGroup + 1 || section.Groups[g]?.Elements == null) continue;
					foreach (AnimatedObject ao in section.Groups[g].Elements)
					{
						ObjectState s = ao?.internalObject;
						Mesh mesh = s?.Prototype?.Mesh;
						if (mesh?.Faces == null || mesh.Faces.Length == 0 || ao.CurrentState < 0) continue;
						int all = 0;
						List<MeshFaceVertex> tri = new List<MeshFaceVertex>();
						foreach (MeshFace f in mesh.Faces)
						{
							tri.Clear();
							VrStaticMerge.Triangulate(f, tri, v => v);
							all += tri.Count / 3 * ((f.Flags & FaceFlags.Face2Mask) != 0 ? 2 : 1);
						}
						if (!meshes.TryGetValue(mesh, out ArrayMesh am) || !meshIndex.TryGetValue(am, out int mi)) { left += all; continue; }
						pack.Cab.Add(new PackObject { Mesh = mi, Matrix = Rows(s.ModelMatrix * w2l), Start = double.MinValue, End = double.MaxValue });
						int taken = 0;
						foreach (int c in pack.Meshes[mi].RunCount) taken += c / 3;
						parts++;
						triangles += taken;
						left += Math.Max(0, all - taken);
					}
				}
			}
			// the eye above Rail 0, and how far it is behind (below 0) the train's front, which is what stops at a station
			double at = car.FrontAxle.Follower.TrackPosition - car.FrontAxle.Position + car.Driver.Z;
			PackTrackPoint t = pack.TrackAt(at);
			Vector3 d = eye - new Vector3(t.X, t.Y, t.Z);
			Vector3 tu = new Vector3(t.UpX, t.UpY, t.UpZ), tf = new Vector3(t.DirX, t.DirY, t.DirZ);
			Vector3 ts = Vector3.Cross(tu, tf);
			pack.CabEyeHeight = Vector3.Dot(d, tu);
			pack.CabEyeSide = Vector3.Dot(d, ts);
			pack.CabEyeAhead = at - train.FrontCarTrackPosition;
			return string.Format(CultureInfo.InvariantCulture, "cab: {0} parts, {1} triangles, {2} left out ({3:0} % captured){7}; eye {4:0.00} m above Rail 0, {5:0.00} m to its right, {6:0.00} m from the train's front",
				parts, triangles, left, 100.0 * triangles / Math.Max(1, triangles + left), pack.CabEyeHeight, pack.CabEyeSide, pack.CabEyeAhead,
				triangles < 9 * left ? ": MOST OF THE CAB IS MISSING" : "");
		}

		/// <summary>The light, the fog and the sky as they are now: none of them is set yet while the route loads, and baked then
		/// the headset had a black sky and no fog.</summary>
		private static void Weather(RoutePack pack)
		{
			NewRenderer r = Program.Renderer;
			pack.LightingAmount = r.Lighting.OptionLightingResultingAmount;
			var fog = Program.CurrentRoute.CurrentFog;
			var background = Program.CurrentRoute.CurrentBackground;
			pack.FogEnabled = fog.Start < fog.End && background != null && fog.Start < background.BackgroundImageDistance;
			pack.FogStart = fog.Start; pack.FogEnd = fog.End; pack.FogDensity = fog.Density; pack.FogLinear = fog.IsLinear;
			pack.FogColor = new[] { fog.Color.R / 255f, fog.Color.G / 255f, fog.Color.B / 255f };
			if (pack.FogEnabled) return;
			// no fog: what's behind it all is the sky, the upper half of the background's picture
			pack.FogColor = new[] { 0.67f, 0.67f, 0.67f };
			Texture sky = (background as OpenBveApi.Routes.StaticBackground)?.Texture;
			if (sky == null || GlName(sky) == 0) return;
			byte[] scaled = new byte[LayerSize * LayerSize * 4];
			ReadScaled(GlName(sky), scaled, null);
			r.LastBoundTexture = null;
			double[] sum = new double[3];
			int half = scaled.Length / 2;
			for (int i = 0; i < half; i += 4) for (int c = 0; c < 3; c++) sum[c] += scaled[i + c];
			for (int c = 0; c < 3; c++) pack.FogColor[c] = (float)(sum[c] / (half / 4) / 255.0);
		}

		private static double bakeAge;

		/// <summary>A bake: once the game has run for a few seconds (the cab's needles have settled) the pack is written; also when the
		/// game closes before that. It needs no headset.</summary>
		internal static void BakeTick(double dt, bool closing = false)
		{
			if (bakePending == null) return;
			bakeAge += Math.Min(dt, 0.1);
			if (!closing && bakeAge < 3.0) return;
			string note;
			try
			{
				note = CaptureCab();
				Weather(bakePending);
			}
			catch (Exception ex)
			{
				note = "cab not captured: " + ex.Message;
			}
			SaveBake(note);
		}

		private static void SaveBake(string note)
		{
			RoutePack pack = bakePending;
			bakePending = null;
			try
			{
				Stopwatch save = Stopwatch.StartNew();
				string compact = pack.Compact();
				pack.Save(BakeFile);
				bakeLog(string.Format(CultureInfo.InvariantCulture, "VR pack: baked {0}: {1:0.0} MiB, {2} layers, {3} meshes, {4} objects, {5} cab parts, {6} track points, {7} stations, {8:0.0} s; {9}.",
					BakeFile, new FileInfo(BakeFile).Length / 1048576.0, pack.Layers.Count, pack.Meshes.Count, pack.Objects.Count, pack.Cab.Count, pack.Track.Count, pack.Stations.Count, save.Elapsed.TotalSeconds, note + "; " + compact));
			}
			catch (Exception ex)
			{
				bakeLog("VR pack: bake failed: " + ex.Message);
			}
			pack.Layers.Clear();
			foreach (PackMesh pm in pack.Meshes) pm.Vertices = null;
		}

		/// <summary>Pack mode: the objects the pack's own visibility shows at the camera's track position, less those
		/// outside the view (the same sphere test as NewRenderer.VrInView), grouped by mesh.</summary>
		private static void TakeFromPack(NewRenderer r)
		{
			foreach (var l in packBatches.Values) l.Clear();
			shown.Clear();
			drawnPack.AheadDistance = r.Camera.ForwardViewingDistance;
			drawnPack.BehindDistance = r.Camera.BackwardViewingDistance;
			double p = r.CameraTrackFollower.TrackPosition + r.Camera.Alignment.Position.Z;
			packVisibility.Shown(p, shown);
			PackShown = shown.Count;
			PackDrawn = 0;
			Vector3 cam = r.Camera.AbsolutePosition;
			foreach (int oi in shown)
			{
				PackObject o = drawnPack.Objects[oi];
				ArrayMesh am = packMeshes[o.Mesh];
				double[] m = o.Matrix;
				float[] sp = am.Sphere;
				double x = sp[0], y = sp[1], z = -sp[2];
				Vector3 c = new Vector3(
					x * m[0] + y * m[4] + z * m[8] + m[12],
					x * m[1] + y * m[5] + z * m[9] + m[13],
					-(x * m[2] + y * m[6] + z * m[10] + m[14])) - cam;
				double scale = Math.Max(Math.Sqrt(m[0] * m[0] + m[1] * m[1] + m[2] * m[2]), Math.Max(Math.Sqrt(m[4] * m[4] + m[5] * m[5] + m[6] * m[6]), Math.Sqrt(m[8] * m[8] + m[9] * m[9] + m[10] * m[10])));
				double rad = sp[3] * scale + 0.1;
				if (r.VrFar > 0.0 && c.Norm() - rad > r.VrFar) continue;
				double cx = Vector3.Dot(c, r.Camera.AbsoluteSide), cy = Vector3.Dot(c, r.Camera.AbsoluteUp), cz = Vector3.Dot(c, r.Camera.AbsoluteDirection);
				if (cz <= -rad) continue;
				if (!In(cx, cz, r.VrCullRight, rad) || !In(-cx, cz, -r.VrCullLeft, rad) || !In(cy, cz, r.VrCullUp, rad) || !In(-cy, cz, -r.VrCullDown, rad)) continue;
				if (!packBatches.TryGetValue(o.Mesh, out List<Matrix4D> list)) packBatches.Add(o.Mesh, list = new List<Matrix4D>());
				list.Add(FromRows(m));
				PackDrawn++;
			}
		}

		private static bool In(double along, double cz, double tan, double r)
		{
			return along - cz * tan <= r * Math.Sqrt(1 + tan * tan);
		}

		private static readonly List<FaceState>[] keptLists = { new List<FaceState>(), new List<FaceState>(), new List<FaceState>(), new List<FaceState>() };

		private static List<FaceState> Filter(List<FaceState> faces, List<FaceState> kept)
		{
			kept.Clear();
			foreach (FaceState f in faces)
			{
				ObjectState s = f.Object;
				if (s == null || !seen.TryGetValue(s, out bool ok))
				{
					ok = s != null && s.Prototype?.Mesh != null && meshes.ContainsKey(s.Prototype.Mesh)
						&& (eligible.Contains(s) || trainMeshes.Contains(s.Prototype.Mesh) && (s.Matricies == null || s.Matricies.Length == 0) && s.TextureTranslation == Matrix4D.Identity);
					if (s != null)
					{
						seen.Add(s, ok);
						if (ok)
						{
							ArrayMesh am = meshes[s.Prototype.Mesh];
							if (!batches.TryGetValue(am, out var byBlend)) batches.Add(am, byBlend = new Dictionary<byte, List<ObjectState>>());
							if (!byBlend.TryGetValue(s.DaytimeNighttimeBlend, out var list)) byBlend.Add(s.DaytimeNighttimeBlend, list = new List<ObjectState>());
							list.Add(s);
						}
					}
				}
				if (ok && meshes[s.Prototype.Mesh].Faces.Contains(f.Face.IboStartIndex)) TakenFaces.Add(f);
				else
				{
					kept.Add(f);
					if (s == null) KeptWhy[0]++;
					else if (ok) KeptWhy[1]++;
					else if (!eligibleAny.Contains(s)) KeptWhy[s.Prototype?.Mesh != null && meshes.ContainsKey(s.Prototype.Mesh) ? 2 : 3]++;
					else KeptWhy[4]++;
				}
			}
			return kept;
		}

		/// <summary>Draws this frame's batches (after the solid pass, before the see-through ones). Returns the draw calls.</summary>
		internal static int Draw(NewRenderer r, bool cab = false)
		{
			if (!cab) LastDrawCalls = 0;
			int before = LastDrawCalls;
			batches = cab ? cabBatches : worldBatches;
			bool packCab = cab && drawnPack != null && drawnPack.Cab.Count > 0;
			bool fromPack = !cab && drawnPack != null;
			if (!packCab && (fromPack ? packBatches.Count == 0 : batches.Count == 0)) return 0;
			r.DefaultShader.Deactivate();
			GL.UseProgram(program);
			SetMatrix(uProjection, r.CurrentProjectionMatrix);
			GL.Uniform1(uTex, 0);
			GL.Uniform1(uHalfTexel, 0.5f / LayerSize);
			GL.Uniform1(uIsLight, r.OptionLighting ? 1 : 0);
			Vector3 lp = r.TransformedLightPosition;
			lp.Normalize();
			GL.Uniform3(uLightPos, (float)lp.X, (float)lp.Y, (float)lp.Z);
			Color24 la = r.Lighting.OptionAmbientColor, ld = r.Lighting.OptionDiffuseColor, ls = r.Lighting.OptionSpecularColor;
			GL.Uniform3(uLightAmbient, la.R / 255f, la.G / 255f, la.B / 255f);
			GL.Uniform3(uLightDiffuse, ld.R / 255f, ld.G / 255f, ld.B / 255f);
			GL.Uniform3(uLightSpecular, ls.R / 255f, ls.G / 255f, ls.B / 255f);
			Vector4 lm = r.Lighting.LightModel;
			GL.Uniform4(uLightModel, (float)lm.X, (float)lm.Y, (float)lm.Z, (float)lm.W);
			GL.Uniform1(uIsFog, r.Fog.Enabled ? 1 : 0);
			GL.Uniform1(uFogStart, r.Fog.Start);
			GL.Uniform1(uFogEnd, r.Fog.End);
			GL.Uniform3(uFogColor, r.Fog.Color.R / 255f, r.Fog.Color.G / 255f, r.Fog.Color.B / 255f);
			GL.Uniform1(uFogDensity, r.Fog.Density);
			GL.Uniform1(uFogIsLinear, r.Fog.IsLinear ? 1 : 0);

			GL.Enable(EnableCap.DepthTest);
			if (r.OptionBackFaceCulling) GL.Enable(EnableCap.CullFace); else GL.Disable(EnableCap.CullFace);
			GL.ActiveTexture(TextureUnit.Texture0);
			boundArray = -1;
			view = r.Camera.TranslationMatrix * r.CurrentViewMatrix;
			Vector3 cam = r.Camera.AbsolutePosition;
			camGl = new Vector3(cam.X, cam.Y, -cam.Z);
			// the draw list: (mesh, brightness, copies)
			drawList.Clear();
			if (packCab)
			{
				// the baked cab, placed at the driver's eye in the driver's car as it is now
				var train = TrainManager.PlayerTrain;
				VrWalk.Frame(train.Cars[train.DriverCar], out Vector3 centre, out Vector3 dir, out Vector3 up, out Vector3 side);
				Vector3 eye = r.Camera.AbsolutePosition;
				Matrix4D l2w = new Matrix4D(new Vector4(side.X, side.Y, -side.Z, 0), new Vector4(up.X, up.Y, -up.Z, 0), new Vector4(-dir.X, -dir.Y, dir.Z, 0), new Vector4(eye.X, eye.Y, -eye.Z, 1));
				Dictionary<int, List<Matrix4D>> byMesh = new Dictionary<int, List<Matrix4D>>();
				foreach (PackObject o in drawnPack.Cab)
				{
					if (!byMesh.TryGetValue(o.Mesh, out List<Matrix4D> l)) byMesh.Add(o.Mesh, l = new List<Matrix4D>());
					l.Add(FromRows(o.Matrix) * l2w);
				}
				foreach (var b in byMesh) drawList.Add(new DrawItem { Mesh = packMeshes[b.Key], Brightness = 1f, Matrices = b.Value });
			}
			else if (fromPack)
			{
				// pack mode: no day/night blend per object (static scenery has none to speak of)
				float bf = Math.Min(1f, 1.0f - r.Lighting.OptionLightingResultingAmount);
				foreach (var b in packBatches)
				{
					if (b.Value.Count > 0) drawList.Add(new DrawItem { Mesh = packMeshes[b.Key], Brightness = 1.0f - 0.7f * bf, Matrices = b.Value });
				}
			}
			else
			{
				int n = 0;
				foreach (var b in batches)
				{
					foreach (var bl in b.Value)
					{
						if (bl.Value.Count == 0) continue;
						float blendFactor = 1f / 255f * bl.Key + 1.0f - r.Lighting.OptionLightingResultingAmount;
						if (blendFactor > 1f) blendFactor = 1f;
						if (n == matrixLists.Count) matrixLists.Add(new List<Matrix4D>());
						List<Matrix4D> list = matrixLists[n++];
						list.Clear();
						foreach (ObjectState st in bl.Value) list.Add(st.ModelMatrix);
						drawList.Add(new DrawItem { Mesh = b.Key, Brightness = 1.0f - 0.7f * blendFactor, Matrices = list });
					}
				}
			}
			// 1. solid and cut-out runs
			GL.DepthMask(true);
			GL.Disable(EnableCap.Blend);
			GL.Uniform1(uBlend, 0);
			foreach (DrawItem d in drawList) DrawRuns(d, 0);
			// 2. see-through runs, blended without writing depth: meshes far to near, their copies far to near
			blendList.Clear();
			foreach (DrawItem d in drawList)
			{
				if (d.Mesh.Kind == null || System.Array.IndexOf(d.Mesh.Kind, 1) < 0) continue;
				double far = 0;
				d.Matrices.Sort(FarFirst);
				if (d.Matrices.Count > 0) far = Distance2(d.Matrices[0]);
				blendList.Add(new KeyValuePair<double, DrawItem>(far, d));
			}
			if (blendList.Count > 0)
			{
				blendList.Sort((a, b) => b.Key.CompareTo(a.Key));
				GL.Enable(EnableCap.Blend);
				GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
				GL.DepthMask(false);
				GL.Uniform1(uBlend, 1);
				foreach (var e in blendList) DrawRuns(e.Value, 1);
				GL.DepthMask(true);
				GL.Disable(EnableCap.Blend);
			}
			GL.BindVertexArray(0);
			GL.BindTexture(TextureTarget.Texture2DArray, 0);
			GL.BindBuffer(BufferTarget.UniformBuffer, 0);
			GL.UseProgram(0);
			r.lastVAO = -1;
			r.LastBoundTexture = null;
			r.DefaultShader.Activate();
			return LastDrawCalls - before;
		}

		private struct DrawItem
		{
			internal ArrayMesh Mesh;
			internal float Brightness;
			internal List<Matrix4D> Matrices;
		}

		private static readonly List<DrawItem> drawList = new List<DrawItem>();
		private static readonly List<KeyValuePair<double, DrawItem>> blendList = new List<KeyValuePair<double, DrawItem>>();
		private static readonly List<List<Matrix4D>> matrixLists = new List<List<Matrix4D>>();
		private static int boundArray;
		private static Matrix4D view;
		private static Vector3 camGl;
		private static readonly Comparison<Matrix4D> FarFirst = (a, b) => Distance2(b).CompareTo(Distance2(a));

		/// <summary>Squared distance from the camera to a copy's origin (both in the z-flipped world of the model matrices).</summary>
		private static double Distance2(Matrix4D m)
		{
			double x = m.Row3.X - camGl.X, y = m.Row3.Y - camGl.Y, z = m.Row3.Z - camGl.Z;
			return x * x + y * y + z * z;
		}

		/// <summary>Draws one item's runs of one kind (0 solid and cut-outs, 1 see-through), 256 copies a call.</summary>
		private static void DrawRuns(DrawItem d, int kind)
		{
			ArrayMesh am = d.Mesh;
			bool any = false;
			for (int k = 0; k < am.Array.Length; k++) if ((am.Kind == null ? 0 : am.Kind[k]) == kind) any = true;
			if (!any) return;
			GL.BindVertexArray(am.Vao);
			GL.Uniform1(uBrightness, d.Brightness);
			List<Matrix4D> inst = d.Matrices;
			for (int start = 0; start < inst.Count; start += MaxInstances)
			{
				int count = Math.Min(MaxInstances, inst.Count - start);
				for (int i = 0; i < count; i++) PackMatrix(inst[start + i] * view, i * 16);
				GL.BindBuffer(BufferTarget.UniformBuffer, ubo);
				GL.BufferSubData(BufferTarget.UniformBuffer, IntPtr.Zero, new IntPtr(count * 64), matrixData);
				GL.BindBufferBase(BufferRangeTarget.UniformBuffer, 2, ubo);
				for (int k = 0; k < am.Array.Length; k++)
				{
					if ((am.Kind == null ? 0 : am.Kind[k]) != kind) continue;
					int name = arrayNames[am.Array[k]];
					if (name != boundArray) { GL.BindTexture(TextureTarget.Texture2DArray, name); boundArray = name; }
					GL.DrawArraysInstanced(PrimitiveType.Triangles, am.First[k], am.Count[k], count);
					LastDrawCalls++;
				}
			}
		}

		private static void PackMatrix(Matrix4D m, int o)
		{
			matrixData[o] = (float)m.Row0.X; matrixData[o + 1] = (float)m.Row0.Y; matrixData[o + 2] = (float)m.Row0.Z; matrixData[o + 3] = (float)m.Row0.W;
			matrixData[o + 4] = (float)m.Row1.X; matrixData[o + 5] = (float)m.Row1.Y; matrixData[o + 6] = (float)m.Row1.Z; matrixData[o + 7] = (float)m.Row1.W;
			matrixData[o + 8] = (float)m.Row2.X; matrixData[o + 9] = (float)m.Row2.Y; matrixData[o + 10] = (float)m.Row2.Z; matrixData[o + 11] = (float)m.Row2.W;
			matrixData[o + 12] = (float)m.Row3.X; matrixData[o + 13] = (float)m.Row3.Y; matrixData[o + 14] = (float)m.Row3.Z; matrixData[o + 15] = (float)m.Row3.W;
		}

		private static void SetMatrix(int loc, Matrix4D m)
		{
			float[] a = new float[16];
			Array.Copy(PackOne(m), a, 16);
			GL.UniformMatrix4(loc, 1, false, a);
		}

		private static float[] PackOne(Matrix4D m)
		{
			return new[]
			{
				(float)m.Row0.X, (float)m.Row0.Y, (float)m.Row0.Z, (float)m.Row0.W,
				(float)m.Row1.X, (float)m.Row1.Y, (float)m.Row1.Z, (float)m.Row1.W,
				(float)m.Row2.X, (float)m.Row2.Y, (float)m.Row2.Z, (float)m.Row2.W,
				(float)m.Row3.X, (float)m.Row3.Y, (float)m.Row3.Z, (float)m.Row3.W,
			};
		}
	}
}
