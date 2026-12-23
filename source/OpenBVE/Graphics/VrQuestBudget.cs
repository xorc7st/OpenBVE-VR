// OpenBVE VR: the Quest budget run (docs/standalone-study.md §7, stage S0). No headset needed.
//   OpenBve.exe /vrquestbudget=1 /route=... /train=... [/vrmerge=1] [/vrviewdist=metres]
// Runs inside the desktop self-test's frame hook: jumps the train to a spread of stations, draws the view from the
// driver's seat the way the headset does (both eyes, one space, near cars only, view culling) and logs the draw calls
// and the memory, then a verdict against the S0 gate. Writes "VR quest budget:" lines to log.txt and a summary to
// vrquestbudget.txt in the settings folder, then quits.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using LibRender2.Textures;
using RouteManager2.Stations;
using OpenBveApi.Textures;
using TrainManager.Trains;

namespace OpenBve.Graphics
{
	internal static class VrQuestBudget
	{
		/// <summary>/vrquestbudget=1 was given.</summary>
		internal static bool Requested;

		/// <summary>/vrviewdist: how far scenery is drawn (the headset's far scenery cut), 0 for the renderer's own.</summary>
		internal static double FarScenery;

		/// <summary>/vrheap=1: a heap snapshot by type at the end of the run (VrHeapReport).</summary>
		internal static bool Heap;

		/// <summary>The gate (docs/standalone-study.md §7, S0): draw calls for both eyes, and memory in GiB.</summary>
		internal const int GateDrawCalls = 200;
		internal const double GateMemoryGiB = 3.5;

		/// <summary>How many stations to sample at most (spread along the route).</summary>
		private const int MaxSamples = 12;

		private static int stage, sample, frames;
		private static double t;
		private static List<int> stations;
		private static readonly List<int> calls = new List<int>();
		private static readonly List<string> lines = new List<string>();
		private static long peakPrivate;
		private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

		internal static bool Frame(double dt, Action<string> selfTestLog)
		{
			TrainBase train = TrainManager.PlayerTrain;
			t += dt;
			frames++;
			switch (stage)
			{
				case 0:
					// as the headset: the scenery all round, the train's VR kit (one body, near cars)
					Program.Renderer.LookAllAround = true;
					Program.Renderer.UpdateViewingDistances(Program.CurrentRoute.CurrentBackground.BackgroundImageDistance);
					VrCabKit.Ensure(train);
					if (FarScenery > 0) Program.Renderer.VrFar = FarScenery;
					stations = PickStations(train);
					Log(string.Format(Inv, "start: merge {0}, scenery drawn to {1:0} m (viewing distance {2:0} m), {3} cars, {4} stations to sample of {5}.",
						VrStaticMerge.Requested ? "on (" + VrStaticMerge.ObjectsBefore + " static objects became " + VrStaticMerge.ObjectsAfter + ")" : "off",
						Program.Renderer.VrFar, Interface.CurrentOptions.ViewingDistance, train.Cars.Length, stations.Count, Program.CurrentRoute.Stations.Length));
					Log("memory at start: " + MemoryText());
					stage = 1;
					sample = 0;
					t = 0;
					frames = 0;
					return false;
				case 1:
					if (sample >= stations.Count)
					{
						stage = 3;
						return false;
					}
					train.Jump(stations[sample], 0);
					stage = 2;
					t = 0;
					frames = 0;
					return false;
				case 2:
					// let the jump land and the visibility thread catch up
					if (t < 2.0 || frames < 20) return false;
					VrRenderer.NearCars(true, Program.Renderer.Camera.AbsolutePosition);
					VrSelfTest.Perf(train, "station " + Program.CurrentRoute.Stations[stations[sample]].Name);
					Breakdown();
					global::TrainManager.Car.CarBase.VrNearCar = -1;
					calls.Add(VrSelfTest.LastDrawCalls);
					peakPrivate = Math.Max(peakPrivate, Process.GetCurrentProcess().PrivateMemorySize64);
					Log(string.Format(Inv, "{0} ({1:0} m): {2} draw calls both eyes, {3} solid + {4} see-through faces, CPU {5:0.00} ms.",
						Program.CurrentRoute.Stations[stations[sample]].Name, train.Cars[train.DriverCar].FrontAxle.Follower.TrackPosition,
						VrSelfTest.LastDrawCalls, VrSelfTest.LastSolidFaces, VrSelfTest.LastSeeThroughFaces, VrSelfTest.LastCpuMs));
					if (VrTexArray.Active)
					{
						int[] k = VrTexArray.KeptWhy;
						Log(string.Format(Inv, "  texture arrays: {0} faces taken, {1} calls on the path; left on the normal path: face not taken {2}, not a static object {3} + {4}, static but mesh not built {5}.",
							VrTexArray.TakenFaces.Count, VrTexArray.LastDrawCalls, k[1], k[2], k[3], k[4]));
						if (VrTexArray.PackFile != null)
						{
							Log(string.Format(Inv, "  pack: {0} objects shown by the pack's visibility, {1} drawn after the view cull.", VrTexArray.PackShown, VrTexArray.PackDrawn));
						}
					}
					if (VrTexArray.Active)
					{
						// the same view drawn both ways, to look for differences (VrSelfTest folder in the settings)
						string at = "qb-" + sample.ToString("00", Inv);
						VrSelfTest.Snapshot(at + "-arrays", true);
						VrTexArray.Active = false;
						VrSelfTest.Snapshot(at + "-plain", true);
						VrTexArray.Active = true;
					}
					sample++;
					stage = 1;
					return false;
				default:
					Summary();
					return true;
			}
		}

		/// <summary>What the last eye drew: the route's static faces (how many distinct meshes, mesh faces and textures)
		/// and the rest (train, animated scenery). Each distinct static mesh face is about one instanced draw call; each of
		/// the rest is one call. Distinct textures is the floor that merging by texture (atlases or arrays) could reach.</summary>
		private static void Breakdown()
		{
			NewRenderer r = Program.Renderer;
			if (staticSet == null) staticSet = new HashSet<OpenBveApi.Objects.ObjectState>(r.StaticObjectStates);
			HashSet<OpenBveApi.Objects.Mesh> meshes = new HashSet<OpenBveApi.Objects.Mesh>();
			HashSet<long> meshFaces = new HashSet<long>();
			HashSet<Texture> staticTex = new HashSet<Texture>(), otherTex = new HashSet<Texture>(), allTex = new HashSet<Texture>();
			Dictionary<OpenBveApi.Objects.Mesh, int> ids = new Dictionary<OpenBveApi.Objects.Mesh, int>();
			int staticFaces = 0, otherFaces = 0, alphaStatic = 0, alphaOther = 0, cutStatic = 0, cutOther = 0;
			HashSet<OpenBveApi.Objects.Mesh> solidStaticMeshes = new HashSet<OpenBveApi.Objects.Mesh>(), solidOtherMeshes = new HashSet<OpenBveApi.Objects.Mesh>();
			HashSet<OpenBveApi.Objects.Mesh> cutMeshesStatic = new HashSet<OpenBveApi.Objects.Mesh>(), cutMeshesOther = new HashSet<OpenBveApi.Objects.Mesh>();
			foreach (LibRender2.Objects.FaceState f in r.VrDrawnFaces())
			{
				var mesh = f.Object?.Prototype?.Mesh;
				if (mesh == null) continue;
				Texture tex = f.Face.Material < mesh.Materials.Length ? mesh.Materials[f.Face.Material].DaytimeTexture : null;
				if (tex != null) allTex.Add(tex);
				if (staticSet.Contains(f.Object))
				{
					staticFaces++;
					meshes.Add(mesh);
					if (!ids.TryGetValue(mesh, out int id)) { id = ids.Count; ids.Add(mesh, id); }
					meshFaces.Add(((long)id << 32) | (uint)f.Face.IboStartIndex);
					if (tex != null) staticTex.Add(tex);
					if (r.VisibleObjects.IsSolidStaticFace(f.Object, f.Face)) solidStaticMeshes.Add(mesh);
					else if (r.VisibleObjects.IsCutoutFace(f.Object, f.Face)) { cutStatic++; cutMeshesStatic.Add(mesh); }
					else alphaStatic++;
				}
				else
				{
					otherFaces++;
					if (tex != null) otherTex.Add(tex);
					if (r.VisibleObjects.IsSolidStaticFace(f.Object, f.Face)) solidOtherMeshes.Add(mesh);
					else if (r.VisibleObjects.IsCutoutFace(f.Object, f.Face)) { cutOther++; cutMeshesOther.Add(mesh); }
					else alphaOther++;
				}
			}
			// with texture arrays (every solid material of a mesh in one face): one call per solid mesh (instanced for the
			// route's repeated ones), see-through faces still one each (they are sorted)
			int projected = solidStaticMeshes.Count + alphaStatic + cutStatic + solidOtherMeshes.Count + alphaOther + cutOther;
			projectedCalls.Add(projected);
			// and with the cut-outs drawn in the solid pass with an alpha test: one call per mesh that has any
			HashSet<OpenBveApi.Objects.Mesh> sm = new HashSet<OpenBveApi.Objects.Mesh>(solidStaticMeshes); sm.UnionWith(cutMeshesStatic);
			HashSet<OpenBveApi.Objects.Mesh> om = new HashSet<OpenBveApi.Objects.Mesh>(solidOtherMeshes); om.UnionWith(cutMeshesOther);
			int projectedCut = sm.Count + alphaStatic + om.Count + alphaOther;
			projectedCutCalls.Add(projectedCut);
			Log(string.Format(Inv, "  one eye drew: route {0} faces ({1} see-through) from {2} meshes, {3} distinct mesh faces, {4} textures; train and animated {5} faces, {6} textures; {7} textures in all.",
				staticFaces, alphaStatic, meshes.Count, meshFaces.Count, staticTex.Count, otherFaces, otherTex.Count, allTex.Count)
				+ string.Format(Inv, " With texture arrays: about {0} calls for this eye ({1} route meshes + {2} route see-through, {3} of them cut-outs + {4} train meshes + {5} train see-through, {6} cut-outs); cut-outs in the solid pass too: {7}.",
				projected, solidStaticMeshes.Count, alphaStatic + cutStatic, cutStatic, solidOtherMeshes.Count, alphaOther + cutOther, cutOther, projectedCut));
		}

		private static readonly List<int> projectedCalls = new List<int>(), projectedCutCalls = new List<int>();

		private static HashSet<OpenBveApi.Objects.ObjectState> staticSet;

		/// <summary>Up to MaxSamples stations the train stops at, spread evenly along the route.</summary>
		private static List<int> PickStations(TrainBase train)
		{
			List<int> stops = new List<int>();
			for (int i = 0; i < Program.CurrentRoute.Stations.Length; i++)
			{
				RouteStation s = Program.CurrentRoute.Stations[i];
				if (s != null && !s.Dummy && s.PlayerStops() && s.GetStopIndex(train) >= 0) stops.Add(i);
			}
			if (stops.Count <= MaxSamples) return stops;
			List<int> picked = new List<int>();
			for (int k = 0; k < MaxSamples; k++)
			{
				int i = stops[(int)Math.Round(k * (stops.Count - 1) / (double)(MaxSamples - 1))];
				if (!picked.Contains(i)) picked.Add(i);
			}
			return picked;
		}

		/// <summary>The textures in video memory now: as decoded (RGBA with mipmaps) and as ASTC 6x6 would be.</summary>
		private static void TextureBytes(out long rgba, out long astc, out int count)
		{
			rgba = 0;
			astc = 0;
			count = 0;
			Texture[] all = TextureManager.RegisteredTextures;
			int n = Math.Min(all?.Length ?? 0, Program.Renderer.TextureManager.RegisteredTexturesCount);
			for (int i = 0; i < n; i++)
			{
				Texture tex = all[i];
				if (tex?.OpenGlTextures == null || !tex.OpenGlTextures.Any(g => g != null && g.Valid)) continue;
				long px = (long)tex.Width * tex.Height;
				count++;
				rgba += px * 4 * 4 / 3;
				// ASTC 6x6: 16 bytes per 36 pixels (3.56 bits a pixel), mipmaps a third more
				astc += (long)Math.Ceiling(tex.Width / 6.0) * (long)Math.Ceiling(tex.Height / 6.0) * 16 * 4 / 3;
			}
		}

		/// <summary>The static meshes' vertex and index buffers: one 48-byte vertex and one 4-byte index per face vertex.</summary>
		private static long MeshBytes()
		{
			HashSet<OpenBveApi.Objects.StaticObject> seen = new HashSet<OpenBveApi.Objects.StaticObject>();
			long bytes = 0;
			foreach (var s in Program.Renderer.StaticObjectStates)
			{
				if (s?.Prototype?.Mesh == null || !seen.Add(s.Prototype)) continue;
				foreach (var f in s.Prototype.Mesh.Faces) bytes += f.Vertices.Length * (48L + 4L);
			}
			return bytes;
		}

		private static string MemoryText()
		{
			Process p = Process.GetCurrentProcess();
			p.Refresh();
			return string.Format(Inv, "private {0:0.00} GiB, working set {1:0.00} GiB, managed {2:0.00} GiB",
				p.PrivateMemorySize64 / Gib, p.WorkingSet64 / Gib, GC.GetTotalMemory(false) / Gib);
		}

		private const double Gib = 1024.0 * 1024.0 * 1024.0;

		private static void Summary()
		{
			Process p = Process.GetCurrentProcess();
			p.Refresh();
			peakPrivate = Math.Max(peakPrivate, p.PrivateMemorySize64);
			TextureBytes(out long rgba, out long astc, out int textures);
			long mesh = MeshBytes();
			long sound = Program.Sounds.LoadedBufferBytes(out int sounds);
			// what the game itself holds, without garbage: the PC's private bytes also count the graphics driver's own
			// copies of every texture and buffer, which a Quest (one shared memory) doesn't make
			long live = GC.GetTotalMemory(true);
			// On the Quest the app's memory is roughly: the live managed data, the sounds, the textures and the mesh
			// buffers, plus the runtime, the native libraries and the compositor's share (about half a GiB).
			const double Overhead = 0.5;
			double questNow = (live + sound + rgba + mesh) / Gib + Overhead;
			double questAstc = (live + sound + astc + mesh) / Gib + Overhead;
			int median = calls.Count == 0 ? 0 : calls.OrderBy(x => x).ElementAt(calls.Count / 2);
			int max = calls.Count == 0 ? 0 : calls.Max();
			Log(string.Format(Inv, "draw calls, both eyes drawn one after the other: median {0}, most {1} (one pass for both eyes, multiview: about {2} and {3}).",
				median, max, median / 2, max / 2));
			Log(string.Format(Inv, "memory: process peak {0:0.00} GiB private (with the driver's copies); live managed data {1:0.00} GiB; {2} sounds {3:0.00} GiB; {4} textures {5:0.00} GiB as RGBA, {6:0.00} GiB as ASTC 6x6; static meshes {7:0.00} GiB.",
				peakPrivate / Gib, live / Gib, sounds, sound / Gib, textures, rgba / Gib, astc / Gib, mesh / Gib));
			Log(string.Format(Inv, "Quest memory estimate (live data + sounds + textures + meshes + {2:0.0} GiB runtime): {0:0.00} GiB as now, {1:0.00} GiB with ASTC textures.", questNow, questAstc, Overhead));
			int pMax = projectedCalls.Count == 0 ? 0 : projectedCalls.Max();
			int pMedian = projectedCalls.Count == 0 ? 0 : projectedCalls.OrderBy(x => x).ElementAt(projectedCalls.Count / 2);
			Log(string.Format(Inv, "with texture arrays (projected): one eye median {0}, most {1}; both eyes one after the other {2} and {3}; multiview {0} and {1}.",
				pMedian, pMax, 2 * pMedian, 2 * pMax));
			int cMax = projectedCutCalls.Count == 0 ? 0 : projectedCutCalls.Max();
			int cMedian = projectedCutCalls.Count == 0 ? 0 : projectedCutCalls.OrderBy(x => x).ElementAt(projectedCutCalls.Count / 2);
			Log(string.Format(Inv, "with texture arrays and cut-outs in the solid pass (projected): one eye median {0}, most {1}; both eyes one after the other {2} and {3}.",
				cMedian, cMax, 2 * cMedian, 2 * cMax));
			Log(string.Format(Inv, "gate (S0) with texture arrays and cut-outs: draw calls {0} (most {1} both eyes, need {2} or fewer; {3} with multiview).",
				2 * cMax <= GateDrawCalls ? "PASS" : "FAIL", 2 * cMax, GateDrawCalls, cMax <= GateDrawCalls ? "PASS" : "FAIL"));
			bool callsOk = max <= GateDrawCalls, memOk = questAstc <= GateMemoryGiB;
			Log(string.Format(Inv, "gate (S0) with texture arrays: draw calls {0} (most {1} both eyes, need {2} or fewer; {3} with multiview).",
				2 * pMax <= GateDrawCalls ? "PASS" : "FAIL", 2 * pMax, GateDrawCalls, pMax <= GateDrawCalls ? "PASS" : "FAIL"));
			Log(string.Format(Inv, "gate (S0): draw calls {0} (most {1}, need {2} or fewer), memory {3} ({4:0.00} GiB with ASTC, need {5:0.0} or less).",
				callsOk ? "PASS" : "FAIL", max, GateDrawCalls, memOk ? "PASS" : "FAIL", questAstc, GateMemoryGiB));
			if (VrTexArray.Active)
			{
				Log(string.Format(Inv, "measured with texture arrays and cut-outs in the solid pass ({0} px layers, {1} on this path in the last eye): both eyes median {2}, most {3} (multiview about {4} and {5}): {6}.",
					VrTexArray.LayerSize, VrTexArray.LastDrawCalls, median, max, median / 2, max / 2, callsOk ? "PASS" : (max / 2 <= GateDrawCalls ? "PASS with multiview" : "FAIL")));
			}
			if (Heap)
			{
				try
				{
					foreach (string l in VrHeapReport.Run(m => { }))
					{
						Log(l);
					}
				}
				catch (Exception ex)
				{
					Log("heap by type: failed: " + ex.Message);
				}
			}
			try { File.WriteAllLines(Path.Combine(Program.FileSystem.SettingsFolder, "vrquestbudget.txt"), lines); } catch { }
		}

		private static void Log(string message)
		{
			lines.Add(DateTime.Now.ToString("HH:mm:ss", Inv) + "  " + message);
			Program.FileSystem.AppendToLogFile("VR quest budget: " + message);
		}
	}
}
