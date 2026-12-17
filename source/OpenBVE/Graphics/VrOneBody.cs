// OpenBVE VR: the cab and the car body as one thing (DESIGN §17.17). The driver's car is two models in OpenBVE: the 3D
// cab (the interior section, Panel.animated) and the car body (the exterior section, which holds the passenger interior
// and, on most trains, a cab of its own for the outside view). In VR both are drawn (D17), and wherever the body's copy
// lies on the cab they z-fight. Here every triangle of the driver car's body that lies on the cab is taken out of a
// private copy of that body part (the train's files are not touched), so each surface is drawn once: the cab's.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LibRender2;
using LibRender2.Trains;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrOneBody
	{
		/// <summary>Two surfaces closer than this (and facing the same way) z-fight.</summary>
		internal const double Gap = 0.01;

		internal struct Tri
		{
			internal Vector3 A, B, C, N;
			internal double D, Area;
			internal bool TwoSided;
			/// <summary>Which part (name index), element, state, face, and which triangle of the face.</summary>
			internal int Part, Element, State, Face, Index;
		}

		/// <summary>Results of the last Apply, for the self-test and the log.</summary>
		internal static double RemovedArea, RemovedTriangles, PartsEmptied;
		/// <summary>Of those: the body's own copies of the cab's moving controls, and the operator figure (m²).</summary>
		internal static double ControlCopyArea, OperatorArea;

		/// <summary>Beyond a moving cab control's own size, how far round it the body's copies of it are taken out (metres):
		/// a car body's fixed copy of the brake handle can sit a few centimetres off the cab's (R32: 8 cm).</summary>
		internal const double ControlMargin = 0.12;

		/// <summary>The cab's parts that move with the power, brake or reverser handle (the cab draws them moving; the body's
		/// copies of them stay put, and show as a second handle or pieces left behind, DESIGN §17.24): their pivots in the
		/// car's frame and how far round each the body's copies go.</summary>
		internal static List<KeyValuePair<Vector3, double>> MovingControls(CarBase car, CarSection interior)
		{
			List<KeyValuePair<Vector3, double>> list = new List<KeyValuePair<Vector3, double>>();
			if (interior?.Groups == null) return list;
			VrWalk.Frame(car, out Vector3 c, out Vector3 d, out Vector3 u, out Vector3 s);
			int add = interior.CurrentAdditionalGroup + 1;
			for (int g = 0; g < interior.Groups.Length; g++)
			{
				if (g != 0 && g != add || interior.Groups[g]?.Elements == null) continue;
				foreach (AnimatedObject o in interior.Groups[g].Elements)
				{
					if (o?.internalObject == null || o.States == null) continue;
					if (!(VrCabHandle.ReadsHandle(o.RotateXFunction) || VrCabHandle.ReadsHandle(o.RotateYFunction) || VrCabHandle.ReadsHandle(o.RotateZFunction) ||
					      VrCabHandle.ReadsHandle(o.TranslateXFunction) || VrCabHandle.ReadsHandle(o.TranslateYFunction) || VrCabHandle.ReadsHandle(o.TranslateZFunction)))
					{
						continue;
					}
					double size = 0;
					foreach (ObjectState st in o.States)
					{
						if (st?.Prototype?.Mesh?.Vertices == null) continue;
						foreach (VertexTemplate v in st.Prototype.Mesh.Vertices) size = Math.Max(size, v.Coordinates.Norm());
					}
					if (size <= 0 || size > 0.6) continue; // not a handle-sized part
					Matrix4D m = o.internalObject.Rotate * o.internalObject.Translation;
					Vector3 w = VrCabTouch.ModelToWorld(m, Vector3.Zero) - c;
					list.Add(new KeyValuePair<Vector3, double>(new Vector3(Vector3.Dot(w, s), Vector3.Dot(w, u), Vector3.Dot(w, d)), size + ControlMargin));
				}
			}
			return list;
		}

		/// <summary>Is this a figure of the train operator (Driver.b3d, Motorman.b3d...): some trains stand one in the cab for
		/// the outside view. In VR you are the operator (DESIGN §17.24).</summary>
		internal static bool IsOperator(AnimatedObject o)
		{
			if (o?.StateFiles == null) return false;
			foreach (string f in o.StateFiles)
			{
				if (string.IsNullOrEmpty(f)) continue;
				string n = System.IO.Path.GetFileNameWithoutExtension(f.Replace('\\', '/')).ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", "");
				if (n == "driver" || n == "motorman" || n == "operator" || n == "trainoperator") return true;
			}
			return false;
		}

		/// <summary>Elements of a section in Gather's order (the always-shown group, then the additional group on show).</summary>
		private static List<AnimatedObject> Elements(CarSection section)
		{
			List<AnimatedObject> elements = new List<AnimatedObject>();
			int add = section.CurrentAdditionalGroup + 1;
			for (int g = 0; g < section.Groups.Length; g++)
			{
				if (g != 0 && g != add) continue;
				if (section.Groups[g]?.Elements == null) continue;
				elements.AddRange(section.Groups[g].Elements);
			}
			return elements;
		}

		/// <summary>Within one of the spheres round the cab's moving controls (all three corners)?</summary>
		private static bool NearControl(List<KeyValuePair<Vector3, double>> controls, Tri t) => NearControl(controls, t.A, t.B, t.C);

		private static bool NearControl(List<KeyValuePair<Vector3, double>> controls, Vector3 a, Vector3 b, Vector3 c)
		{
			foreach (var k in controls)
			{
				double r2 = k.Value * k.Value;
				if ((a - k.Key).NormSquared() < r2 && (b - k.Key).NormSquared() < r2 && (c - k.Key).NormSquared() < r2) return true;
			}
			return false;
		}

		/// <summary>A body part (element, state) no bigger than this across (metres) that reaches a moving control is a copy of
		/// the cab's controls, and goes whole; a bigger one (the body's cab shell) is left as it is, as cutting it round the
		/// control leaves a hole (DESIGN §17.24).</summary>
		internal const double ControlCopySize = 1.2;

		/// <summary>The body parts that are copies of the cab's moving controls: small, and wholly within reach of one somewhere.</summary>
		private static HashSet<(int, int)> ControlCopies(List<Tri> body, List<KeyValuePair<Vector3, double>> controls)
		{
			Dictionary<(int, int), Vector3> lo = new Dictionary<(int, int), Vector3>(), hi = new Dictionary<(int, int), Vector3>();
			HashSet<(int, int)> near = new HashSet<(int, int)>();
			foreach (Tri t in body)
			{
				var key = (t.Element, t.State);
				foreach (Vector3 p in new[] { t.A, t.B, t.C })
				{
					lo[key] = lo.TryGetValue(key, out Vector3 a) ? new Vector3(Math.Min(a.X, p.X), Math.Min(a.Y, p.Y), Math.Min(a.Z, p.Z)) : p;
					hi[key] = hi.TryGetValue(key, out Vector3 b) ? new Vector3(Math.Max(b.X, p.X), Math.Max(b.Y, p.Y), Math.Max(b.Z, p.Z)) : p;
				}
				if (!near.Contains(key) && NearControl(controls, t)) near.Add(key);
			}
			HashSet<(int, int)> copies = new HashSet<(int, int)>();
			foreach (var key in near)
			{
				if ((hi[key] - lo[key]).Norm() <= ControlCopySize) copies.Add(key);
			}
			return copies;
		}

		/// <summary>In the cab's box (with 30 cm round it)?</summary>
		private static bool InBox(Vector3 min, Vector3 max, Tri t)
		{
			Vector3 m = (t.A + t.B + t.C) / 3.0;
			return m.X > min.X - 0.3 && m.X < max.X + 0.3 && m.Y > min.Y - 0.3 && m.Y < max.Y + 0.3 && m.Z > min.Z - 0.3 && m.Z < max.Z + 0.3;
		}

		/// <summary>Self-test: what of the body's copies of the moving controls and the operator figure is still drawn (m²).</summary>
		internal static double CopiesLeft(TrainBase train, out string what)
		{
			what = "";
			CarBase car = train.Cars[train.DriverCar];
			if (!car.CarSections.TryGetValue(CarSectionType.Interior, out CarSection interior) || !car.CarSections.TryGetValue(CarSectionType.Exterior, out CarSection exterior))
			{
				return 0;
			}
			List<string> names = new List<string>();
			List<Tri> cabTris = Gather(car, interior, names, true);
			Bounds(cabTris, out Vector3 min, out Vector3 max);
			var controls = MovingControls(car, interior);
			List<AnimatedObject> elements = Elements(exterior);
			double left = 0;
			Dictionary<string, double> by = new Dictionary<string, double>();
			List<Tri> body = Gather(car, exterior, names, true);
			HashSet<(int, int)> copies = ControlCopies(body, controls);
			foreach (Tri t in body)
			{
				bool figure = IsOperator(elements[t.Element]) && InBox(min, max, t);
				if (!figure && !copies.Contains((t.Element, t.State))) continue;
				left += t.Area;
				by.TryGetValue(names[t.Part], out double a);
				by[names[t.Part]] = a + t.Area;
			}
			what = string.Join("; ", by.OrderByDescending(k => k.Value).Take(3).Select(k => k.Key + " " + k.Value.ToString("0.0000", CultureInfo.InvariantCulture) + " m²"));
			return left;
		}

		private static void Bounds(List<Tri> tris, out Vector3 min, out Vector3 max)
		{
			min = new Vector3(double.MaxValue, double.MaxValue, double.MaxValue);
			max = new Vector3(double.MinValue, double.MinValue, double.MinValue);
			foreach (Tri t in tris)
			{
				foreach (Vector3 p in new[] { t.A, t.B, t.C })
				{
					min = new Vector3(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y), Math.Min(min.Z, p.Z));
					max = new Vector3(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y), Math.Max(max.Z, p.Z));
				}
			}
		}
		internal static string Summary = "";

		/// <summary>Triangles of a car section in the car's frame (x right, y up, z forward). With allStates every state of every
		/// part, else only what shows now.</summary>
		internal static List<Tri> Gather(CarBase car, CarSection section, List<string> names, bool allStates)
		{
			List<Tri> result = new List<Tri>();
			if (section?.Groups == null || section.Groups.Length == 0) return result;
			VrWalk.Frame(car, out Vector3 c, out Vector3 d, out Vector3 u, out Vector3 s);
			int add = section.CurrentAdditionalGroup + 1;
			int element = -1;
			for (int g = 0; g < section.Groups.Length; g++)
			{
				if (g != 0 && g != add) continue;
				AnimatedObject[] elements = section.Groups[g]?.Elements;
				if (elements == null) continue;
				foreach (AnimatedObject o in elements)
				{
					element++;
					ObjectState shown = o?.internalObject;
					if (shown == null || o.States == null) continue;
					// placed as it is now; other states are placed the same way
					Matrix4D m = shown.Rotate * shown.Translation;
					for (int st = 0; st < o.States.Length; st++)
					{
						if (!allStates && st != o.CurrentState) continue;
						StaticObject proto = o.States[st]?.Prototype;
						if (proto?.Mesh?.Vertices == null || proto.Mesh.Faces == null) continue;
						string name = o.StateFiles != null && o.StateFiles.Length > 0 ? Short(o.StateFiles[Math.Min(o.StateFiles.Length - 1, st)]) : "?";
						int part = names.IndexOf(name);
						if (part < 0) { part = names.Count; names.Add(name); }
						VertexTemplate[] v = proto.Mesh.Vertices;
						Vector3[] local = new Vector3[v.Length];
						for (int i = 0; i < v.Length; i++)
						{
							Vector3 w = VrCabTouch.ModelToWorld(m, v[i].Coordinates) - c;
							local[i] = new Vector3(Vector3.Dot(w, s), Vector3.Dot(w, u), Vector3.Dot(w, d));
						}
						for (int f = 0; f < proto.Mesh.Faces.Length; f++)
						{
							MeshFace face = proto.Mesh.Faces[f];
							MeshFaceVertex[] fv = face.Vertices;
							if (fv == null || fv.Length < 3) continue;
							bool two = (face.Flags & FaceFlags.Face2Mask) != 0;
							int k = -1;
							foreach (int[] t in Triangles(face))
							{
								k++;
								if (fv[t[0]].Index >= local.Length || fv[t[1]].Index >= local.Length || fv[t[2]].Index >= local.Length) continue;
								Tri tri = new Tri { A = local[fv[t[0]].Index], B = local[fv[t[1]].Index], C = local[fv[t[2]].Index], Part = part, Element = element, State = st, Face = f, Index = k, TwoSided = two };
								Vector3 n = Vector3.Cross(tri.B - tri.A, tri.C - tri.A);
								double len = n.Norm();
								if (len < 1e-10) continue;
								tri.N = n / len;
								tri.D = Vector3.Dot(tri.N, tri.A);
								tri.Area = 0.5 * len;
								result.Add(tri);
							}
						}
					}
				}
			}
			return result;
		}

		/// <summary>The triangles of a face as index triples into its vertex list, in drawing order.</summary>
		internal static IEnumerable<int[]> Triangles(MeshFace face)
		{
			int n = face.Vertices.Length;
			switch (face.Flags & FaceFlags.FaceTypeMask)
			{
				case FaceFlags.Triangles:
					for (int i = 0; i + 2 < n; i += 3) yield return new[] { i, i + 1, i + 2 };
					break;
				case FaceFlags.TriangleStrip:
					for (int i = 0; i + 2 < n; i++) yield return (i & 1) == 0 ? new[] { i, i + 1, i + 2 } : new[] { i + 1, i, i + 2 };
					break;
				case FaceFlags.Quads:
					for (int i = 0; i + 3 < n; i += 4) { yield return new[] { i, i + 1, i + 2 }; yield return new[] { i, i + 2, i + 3 }; }
					break;
				case FaceFlags.QuadStrip:
					for (int i = 0; i + 3 < n; i += 2) { yield return new[] { i, i + 1, i + 3 }; yield return new[] { i, i + 3, i + 2 }; }
					break;
				default:
					for (int i = 1; i + 1 < n; i++) yield return new[] { 0, i, i + 1 };
					break;
			}
		}

		private static string Short(string file)
		{
			if (string.IsNullOrEmpty(file)) return "?";
			string f = file.Replace('\\', '/');
			int train = f.IndexOf("/Train/", StringComparison.OrdinalIgnoreCase);
			if (train >= 0)
			{
				int next = f.IndexOf('/', train + 7);
				if (next > 0) f = f.Substring(next + 1);
			}
			return f;
		}

		private const double Cell = 0.05;

		private static long Key(int x, int y, int z) => ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (long)(z & 0x1FFFFF);

		/// <summary>A grid over the triangles, by the cells their bounds touch (grown by the gap).</summary>
		private static Dictionary<long, List<int>> Grid(List<Tri> tris, double grow)
		{
			Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();
			for (int i = 0; i < tris.Count; i++)
			{
				Tri t = tris[i];
				int x0 = (int)Math.Floor((Math.Min(t.A.X, Math.Min(t.B.X, t.C.X)) - grow) / Cell), x1 = (int)Math.Floor((Math.Max(t.A.X, Math.Max(t.B.X, t.C.X)) + grow) / Cell);
				int y0 = (int)Math.Floor((Math.Min(t.A.Y, Math.Min(t.B.Y, t.C.Y)) - grow) / Cell), y1 = (int)Math.Floor((Math.Max(t.A.Y, Math.Max(t.B.Y, t.C.Y)) + grow) / Cell);
				int z0 = (int)Math.Floor((Math.Min(t.A.Z, Math.Min(t.B.Z, t.C.Z)) - grow) / Cell), z1 = (int)Math.Floor((Math.Max(t.A.Z, Math.Max(t.B.Z, t.C.Z)) + grow) / Cell);
				if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 20000) continue; // a huge triangle (a ground plane): skip
				for (int x = x0; x <= x1; x++)
				for (int y = y0; y <= y1; y++)
				for (int z = z0; z <= z1; z++)
				{
					long k = Key(x, y, z);
					if (!grid.TryGetValue(k, out List<int> list)) grid[k] = list = new List<int>();
					list.Add(i);
				}
			}
			return grid;
		}

		internal static bool Inside(Tri t, Vector3 p)
		{
			Vector3 v0 = t.B - t.A, v1 = t.C - t.A, v2 = p - t.A;
			double d00 = Vector3.Dot(v0, v0), d01 = Vector3.Dot(v0, v1), d11 = Vector3.Dot(v1, v1), d20 = Vector3.Dot(v2, v0), d21 = Vector3.Dot(v2, v1);
			double den = d00 * d11 - d01 * d01;
			if (Math.Abs(den) < 1e-18) return false;
			double l2 = (d11 * d20 - d01 * d21) / den, l3 = (d00 * d21 - d01 * d20) / den;
			return l2 >= -1e-4 && l3 >= -1e-4 && l2 + l3 <= 1 + 1e-4;
		}

		/// <summary>A set of surfaces (the cab's) to test against: what share of a triangle lies on them, within gap, parallel
		/// and seen from the same side (or opposite, with one of them two-sided, so both are drawn).</summary>
		private sealed class Surface
		{
			private readonly List<Tri> tris;
			private readonly Dictionary<long, List<int>> grid;
			private readonly double gap;

			internal Surface(List<Tri> tris, double gap)
			{
				this.tris = tris;
				this.gap = gap;
				grid = Grid(tris, gap);
			}

			internal double Cover(Vector3 a, Vector3 b, Vector3 c, Vector3 normal, bool twoSided)
			{
				double longest = Math.Max((b - a).Norm(), Math.Max((c - a).Norm(), (c - b).Norm()));
				int n = Math.Max(2, Math.Min(24, (int)Math.Ceiling(longest / 0.02)));
				int samples = 0, hits = 0;
				for (int p = 0; p <= n; p++)
				for (int q = 0; q <= n - p; q++)
				{
					double fp = (p + 0.33) / (n + 1), fq = (q + 0.33) / (n + 1);
					if (fp + fq > 1) continue;
					Vector3 x = a + (b - a) * fp + (c - a) * fq;
					samples++;
					if (!grid.TryGetValue(Key((int)Math.Floor(x.X / Cell), (int)Math.Floor(x.Y / Cell), (int)Math.Floor(x.Z / Cell)), out List<int> list)) continue;
					foreach (int j in list)
					{
						Tri o = tris[j];
						double facing = Vector3.Dot(o.N, normal);
						if (!(facing > 0.995 || (twoSided || o.TwoSided) && facing < -0.995)) continue;
						double off = Vector3.Dot(o.N, x) - o.D;
						if (Math.Abs(off) > gap) continue;
						if (!Inside(o, x - o.N * off)) continue;
						hits++;
						break;
					}
				}
				return samples == 0 ? 0 : (double)hits / samples;
			}
		}

		/// <summary>The pieces of a triangle (as barycentric corners) that don't lie on the surface: halved into four until each
		/// piece is wholly on it or off it, or 1 cm small.</summary>
		private static void Pieces(Surface cab, Tri t, Vector3 ba, Vector3 bb, Vector3 bc, int depth, List<Vector3[]> keep)
		{
			Vector3 At(Vector3 w) => t.A * w.X + t.B * w.Y + t.C * w.Z;
			Vector3 a = At(ba), b = At(bb), c = At(bc);
			double cover = cab.Cover(a, b, c, t.N, t.TwoSided);
			if (cover >= 0.98) return;
			if (Clear(cover, a, b, c))
			{
				keep.Add(new[] { ba, bb, bc });
				return;
			}
			double longest = Math.Max((b - a).Norm(), Math.Max((c - a).Norm(), (c - b).Norm()));
			if (depth >= 10 || longest < 0.01)
			{
				if (cover < 0.5) keep.Add(new[] { ba, bb, bc });
				return;
			}
			Vector3 ab = 0.5 * (ba + bb), bcm = 0.5 * (bb + bc), ca = 0.5 * (bc + ba);
			Pieces(cab, t, ba, ab, ca, depth + 1, keep);
			Pieces(cab, t, ab, bb, bcm, depth + 1, keep);
			Pieces(cab, t, ca, bcm, bc, depth + 1, keep);
			Pieces(cab, t, ab, bcm, ca, depth + 1, keep);
		}

		/// <summary>Is so little of this (piece of a) triangle on the cab that it stays whole? Under 2% of it, and under 10 cm²:
		/// a big floor triangle with a sliver under the cab is cut, not kept for being mostly clear.</summary>
		private static bool Clear(double cover, Vector3 a, Vector3 b, Vector3 c) =>
			cover <= 0.02 && cover * 0.5 * Vector3.Cross(b - a, c - a).Norm() < 0.001;

		/// <summary>A vertex part way between three (w = their weights): place, texture and colour.</summary>
		private static VertexTemplate Blend(VertexTemplate a, VertexTemplate b, VertexTemplate c, Vector3 w)
		{
			VertexTemplate v = a.Clone();
			v.Coordinates = a.Coordinates * w.X + b.Coordinates * w.Y + c.Coordinates * w.Z;
			v.TextureCoordinates = a.TextureCoordinates * w.X + b.TextureCoordinates * w.Y + c.TextureCoordinates * w.Z;
			if (v is ColoredVertex cv && a is ColoredVertex ca && b is ColoredVertex cb && c is ColoredVertex cc)
			{
				cv.Color = new OpenBveApi.Colors.Color128(
					(float)(ca.Color.R * w.X + cb.Color.R * w.Y + cc.Color.R * w.Z), (float)(ca.Color.G * w.X + cb.Color.G * w.Y + cc.Color.G * w.Z),
					(float)(ca.Color.B * w.X + cb.Color.B * w.Y + cc.Color.B * w.Z), (float)(ca.Color.A * w.X + cb.Color.A * w.Y + cc.Color.A * w.Z));
			}
			return v;
		}

		private static Vector3 BlendNormal(MeshFaceVertex a, MeshFaceVertex b, MeshFaceVertex c, Vector3 w)
		{
			Vector3 n = a.Normal * w.X + b.Normal * w.Y + c.Normal * w.Z;
			double len = n.Norm();
			return len > 1e-9 ? n / len : n;
		}

		/// <summary>The driver car whose body is to be made one with its cab at the next cab-view frame (Ensure runs before
		/// the cab view is set up when the game loads).</summary>
		internal static TrainBase Pending;

		/// <summary>Places the driver car's cab and body where they are now, then Apply.</summary>
		internal static void PlaceAndApply(TrainBase train)
		{
			bool was = CarBase.VrTrainVisible;
			try
			{
				CarBase.VrTrainVisible = true;
				CarBase car = train.Cars[train.DriverCar];
				if (car.Up.NormSquared() < 1e-6)
				{
					// At the end of loading no simulation step has run yet, and the car's up is still zero: the game places every
					// model flat until then. Take it from the track under the axles, as the first step will.
					Vector3 up = car.FrontAxle.Follower.WorldUp + car.RearAxle.Follower.WorldUp;
					car.Up = up.NormSquared() > 1e-6 ? Vector3.Normalize(up) : new Vector3(0, 1, 0);
				}
				car.UpdateObjects(0.0, true, false);
				Apply(train);
			}
			catch (Exception ex)
			{
				Pending = null;
				Program.FileSystem.AppendToLogFile("VR: one body: failed: " + ex.Message);
			}
			finally
			{
				CarBase.VrTrainVisible = was;
			}
		}

		/// <summary>Takes out of the driver car's body what lies on the cab (within 1 cm, facing the same way), in a private
		/// copy of each body part it touches: whole triangles, or the pieces of them that lie on it. Once per train, with
		/// the cab view on (both models placed).</summary>
		internal static void Apply(TrainBase train)
		{
			Pending = null;
			RemovedArea = 0;
			RemovedTriangles = 0;
			PartsEmptied = 0;
			ControlCopyArea = 0;
			OperatorArea = 0;
			Summary = "";
			CarBase car = train.Cars[train.DriverCar];
			if (!car.CarSections.TryGetValue(CarSectionType.Interior, out CarSection interior) || !car.CarSections.TryGetValue(CarSectionType.Exterior, out CarSection exterior))
			{
				return;
			}
			System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
			List<string> names = new List<string>();
			List<Tri> cabTris = Gather(car, interior, names, true);
			List<Tri> body = Gather(car, exterior, names, true);
			if (cabTris.Count == 0 || body.Count == 0)
			{
				// not placed yet: again on the first VR frame in the cab
				Pending = train;
				Program.FileSystem.AppendToLogFile("VR: one body: the cab (" + cabTris.Count + " triangles) or the car body (" + body.Count + ") isn't placed yet; again on the first frame in the cab.");
				return;
			}
			Surface cab = new Surface(cabTris, Gap);
			// the body's fixed copies of the cab's moving controls, and an operator figure standing in the cab: all of them goes
			var controls = MovingControls(car, interior);
			Bounds(cabTris, out Vector3 cabMin, out Vector3 cabMax);
			List<AnimatedObject> bodyElements = Elements(exterior);
			HashSet<(int, int)> copies = ControlCopies(body, controls);

			// what to do with each triangle that touches the cab: (element, state, face) -> triangle -> pieces to keep (none: all gone)
			Dictionary<(int, int, int), Dictionary<int, List<Vector3[]>>> change = new Dictionary<(int, int, int), Dictionary<int, List<Vector3[]>>>();
			Dictionary<int, double> byPart = new Dictionary<int, double>();
			int split = 0;
			Vector3 e1 = new Vector3(1, 0, 0), e2 = new Vector3(0, 1, 0), e3 = new Vector3(0, 0, 1);
			for (int i = 0; i < body.Count; i++)
			{
				Tri t = body[i];
				bool figure = IsOperator(bodyElements[t.Element]) && InBox(cabMin, cabMax, t);
				if (figure || copies.Contains((t.Element, t.State)))
				{
					var whole = (t.Element, t.State, t.Face);
					if (!change.TryGetValue(whole, out var wholeChange)) change[whole] = wholeChange = new Dictionary<int, List<Vector3[]>>();
					wholeChange[t.Index] = new List<Vector3[]>();
					RemovedArea += t.Area;
					RemovedTriangles++;
					if (figure) OperatorArea += t.Area; else ControlCopyArea += t.Area;
					byPart.TryGetValue(t.Part, out double was);
					byPart[t.Part] = was + t.Area;
					continue;
				}
				double cover = cab.Cover(t.A, t.B, t.C, t.N, t.TwoSided);
				if (cover <= 0.0 || Clear(cover, t.A, t.B, t.C)) continue;
				List<Vector3[]> keep = new List<Vector3[]>();
				if (cover < 0.98)
				{
					Pieces(cab, t, e1, e2, e3, 0, keep);
					if (keep.Count == 1 && keep[0][0] == e1 && keep[0][1] == e2 && keep[0][2] == e3) continue; // nothing on it after all
					split++;
				}
				double kept = 0;
				foreach (Vector3[] k in keep)
				{
					kept += 0.5 * Vector3.Cross(k[1] - k[0], k[2] - k[0]).Norm(); // in barycentric coordinates: the whole triangle is sqrt(3)/2
				}
				var key = (t.Element, t.State, t.Face);
				if (!change.TryGetValue(key, out var faceChange)) change[key] = faceChange = new Dictionary<int, List<Vector3[]>>();
				faceChange[t.Index] = keep;
				double gone = t.Area * (1 - kept / (0.5 * Math.Sqrt(3.0)));
				RemovedArea += gone;
				RemovedTriangles++;
				byPart.TryGetValue(t.Part, out double sum);
				byPart[t.Part] = sum + gone;
			}
			long measured = clock.ElapsedMilliseconds;
			if (change.Count == 0)
			{
				Vector3 Middle(List<Tri> l)
				{
					Vector3 m = Vector3.Zero;
					foreach (Tri t in l) m += (t.A + t.B + t.C) / 3.0;
					return l.Count > 0 ? m / l.Count : m;
				}
				Vector3 mc = Middle(cabTris), mb = Middle(body);
				Summary = "nothing of the car body lies on the cab.";
				Program.FileSystem.AppendToLogFile(string.Format(System.Globalization.CultureInfo.InvariantCulture,
					"VR: one body: {0} (cab {1} triangle(s) round {2:0.00},{3:0.00},{4:0.00}; body {5} round {6:0.00},{7:0.00},{8:0.00}, in the car)",
					Summary, cabTris.Count, mc.X, mc.Y, mc.Z, body.Count, mb.X, mb.Y, mb.Z));
				return;
			}

			// private copies with those triangles gone or cut
			List<AnimatedObject> elements = bodyElements;
			HashSet<StaticObject> done = new HashSet<StaticObject>();
			foreach (var group in change.GroupBy(k => (k.Key.Item1, k.Key.Item2)))
			{
				AnimatedObject o = elements[group.Key.Item1];
				StaticObject shared = o.States[group.Key.Item2].Prototype;
				if (done.Contains(shared)) continue; // a state repeating an object already done
				StaticObject own = (StaticObject)shared.Clone();
				own.Mesh.VAO = null;
				own.Mesh.BoundingBox = shared.Mesh.BoundingBox;
				List<VertexTemplate> vertices = new List<VertexTemplate>(own.Mesh.Vertices);
				List<MeshFace> faces = new List<MeshFace>();
				for (int f = 0; f < own.Mesh.Faces.Length; f++)
				{
					MeshFace face = own.Mesh.Faces[f];
					if (!change.TryGetValue((group.Key.Item1, group.Key.Item2, f), out var faceChange))
					{
						faces.Add(face);
						continue;
					}
					// what is left of the face, as plain triangles
					List<MeshFaceVertex> keep = new List<MeshFaceVertex>();
					int k = -1;
					foreach (int[] t in Triangles(face))
					{
						k++;
						MeshFaceVertex va = face.Vertices[t[0]], vb = face.Vertices[t[1]], vc = face.Vertices[t[2]];
						if (!faceChange.TryGetValue(k, out List<Vector3[]> pieces))
						{
							keep.Add(va); keep.Add(vb); keep.Add(vc);
							continue;
						}
						foreach (Vector3[] piece in pieces)
						{
							foreach (Vector3 w in piece)
							{
								MeshFaceVertex nv = va;
								nv.Index = vertices.Count;
								nv.Normal = BlendNormal(va, vb, vc, w);
								vertices.Add(Blend(vertices[va.Index], vertices[vb.Index], vertices[vc.Index], w));
								keep.Add(nv);
							}
						}
					}
					if (keep.Count == 0) continue;
					face.Vertices = keep.ToArray();
					face.Flags = (face.Flags & FaceFlags.Face2Mask) | FaceFlags.Triangles;
					faces.Add(face);
				}
				own.Mesh.Vertices = vertices.ToArray();
				own.Mesh.Faces = faces.ToArray();
				if (faces.Count == 0) PartsEmptied++;
				VAOExtensions.CreateOrUpdateVAO(own.Mesh, own.Dynamic, Program.Renderer.DefaultShader.VertexLayout, Program.Renderer);
				done.Add(own);
				// every state of this part that drew the shared copy draws ours
				foreach (ObjectState s in o.States)
				{
					if (s.Prototype == shared) s.Prototype = own;
				}
				if (o.internalObject.Prototype == shared)
				{
					// shown again with the new faces at the next update
					Program.CurrentHost.HideObject(o.internalObject);
					o.internalObject.Prototype = own;
				}
			}
			CultureInfo inv = CultureInfo.InvariantCulture;
			if (copies.Count > 0)
			{
				Program.FileSystem.AppendToLogFile("VR: one body: the body's copies of the cab's moving controls, taken out whole: " +
				                                   string.Join(", ", copies.Select(k => bodyElements[k.Item1]?.StateFiles != null && bodyElements[k.Item1].StateFiles.Length > k.Item2 ? Short(bodyElements[k.Item1].StateFiles[k.Item2]) : "?").Distinct()) + ".");
			}
			Summary = string.Format(inv, "took {0:0.00} m² of the car body that lay on the cab out of the driver's car ({1:0} triangle(s), {2} of them cut to the cab's edge; {3} part(s) left empty; " +
			                             "{5:0.000} m² of it the body's copies of {6} moving control(s), {7:0.000} m² an operator figure): {4}",
				RemovedArea, RemovedTriangles, split, PartsEmptied,
				string.Join("; ", byPart.OrderByDescending(k => k.Value).Take(5).Select(k => string.Format(inv, "{0} {1:0.00} m²", names[k.Key], k.Value))),
				ControlCopyArea, controls.Count, OperatorArea);
			Program.FileSystem.AppendToLogFile("VR: one body: " + Summary + " (" + measured + " ms to measure, " + (clock.ElapsedMilliseconds - measured) + " ms to cut)");
		}

		/// <summary>What of the body still lies on the cab as it shows now (m², same-facing within 1 cm), for the self-test.</summary>
		internal static double StillOn(TrainBase train, out string worst)
		{
			worst = "";
			CarBase car = train.Cars[train.DriverCar];
			if (!car.CarSections.TryGetValue(CarSectionType.Interior, out CarSection interior) || !car.CarSections.TryGetValue(CarSectionType.Exterior, out CarSection exterior))
			{
				return 0;
			}
			List<string> names = new List<string>();
			List<Tri> cabTris = Gather(car, interior, names, false), body = Gather(car, exterior, names, false);
			Surface cab = new Surface(cabTris, Gap);
			Dictionary<int, double> byPart = new Dictionary<int, double>();
			double total = 0;
			foreach (Tri t in body)
			{
				double on = cab.Cover(t.A, t.B, t.C, t.N, t.TwoSided);
				if (on <= 0) continue;
				double a = t.Area * on;
				total += a;
				byPart.TryGetValue(t.Part, out double sum);
				byPart[t.Part] = sum + a;
			}
			if (byPart.Count > 0)
			{
				var w = byPart.OrderByDescending(k => k.Value).First();
				worst = string.Format(CultureInfo.InvariantCulture, "{0} {1:0.000} m²", names[w.Key], w.Value);
				foreach (Tri t in body.Where(b => b.Part == w.Key).OrderByDescending(b => b.Area * cab.Cover(b.A, b.B, b.C, b.N, b.TwoSided)).Take(4))
				{
					Vector3 m = (t.A + t.B + t.C) / 3;
					worst += string.Format(CultureInfo.InvariantCulture, " [{0:0.000} m² at {1:0.00},{2:0.00},{3:0.00} facing {4:0.0},{5:0.0},{6:0.0} {7:0%} on{8}]",
						t.Area, m.X, m.Y, m.Z, t.N.X, t.N.Y, t.N.Z, cab.Cover(t.A, t.B, t.C, t.N, t.TwoSided), t.TwoSided ? ", two-sided" : "");
				}
			}
			return total;
		}
	}
}
