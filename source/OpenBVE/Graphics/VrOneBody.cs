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
		/// <summary>Self-test: what of the body went where the cab isn't (m²), and where most of it.</summary>
		internal static double HoleArea;
		internal static string HoleWhere = "";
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
		internal static List<AnimatedObject> Elements(CarSection section)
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
			var controls = VrFlatCab.Flat ? new List<KeyValuePair<Vector3, double>>() : MovingControls(car, interior);
			List<AnimatedObject> elements = Elements(exterior);
			double left = 0;
			Dictionary<string, double> by = new Dictionary<string, double>();
			List<Tri> body = Gather(car, exterior, names, true);
			HashSet<(int, int)> copies = ControlCopies(body, controls);
			foreach (Tri t in body)
			{
				bool figure = IsOperator(elements[t.Element]) && (InBox(min, max, t) || AtDriver(car, t));
				if (!figure && !copies.Contains((t.Element, t.State))) continue;
				left += t.Area;
				by.TryGetValue(names[t.Part], out double a);
				by[names[t.Part]] = a + t.Area;
			}
			what = string.Join("; ", by.OrderByDescending(k => k.Value).Take(3).Select(k => k.Key + " " + k.Value.ToString("0.0000", CultureInfo.InvariantCulture) + " m²"));
			return left;
		}

		/// <summary>Round the driver's eye point? (A flat picture for a cab has next to no box: the R46's figure stood round your
		/// head, and took 42 % of the view behind you.)</summary>
		private static bool AtDriver(CarBase car, Tri t) => ((t.A + t.B + t.C) / 3.0 - car.Driver).NormSquared() < 2.2 * 2.2;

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
					if (shown == null || o.States == null || VrCabKit.Carried(o)) continue;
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
			private readonly int[] seen;
			private int look;

			internal Surface(List<Tri> all, double gap)
			{
				// once each: every state of a sign or a lamp lies in the same place (the R142's cab has thousands of them)
				tris = new List<Tri>();
				HashSet<Place> had = new HashSet<Place>();
				foreach (Tri t in all)
				{
					if (had.Add(new Place(t))) tris.Add(t);
				}
				this.gap = gap;
				grid = Grid(tris, gap);
				seen = new int[tris.Count];
			}

			/// <summary>Does this point of a surface facing that way lie on it?</summary>
			internal bool On(Vector3 x, Vector3 normal, bool twoSided)
			{
				if (!grid.TryGetValue(Key((int)Math.Floor(x.X / Cell), (int)Math.Floor(x.Y / Cell), (int)Math.Floor(x.Z / Cell)), out List<int> list)) return false;
				foreach (int j in list)
				{
					Tri o = tris[j];
					if (!Along(o, normal, twoSided)) continue;
					double off = Vector3.Dot(o.N, x) - o.D;
					if (Math.Abs(off) > gap) continue;
					if (Inside(o, x - o.N * off)) return true;
				}
				return false;
			}

			/// <summary>Parallel, and seen from the same side (or one of the two from both)?</summary>
			private static bool Along(Tri o, Vector3 normal, bool twoSided)
			{
				double facing = Vector3.Dot(o.N, normal);
				return facing > 0.995 || (twoSided || o.TwoSided) && facing < -0.995;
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
					if (On(x, normal, twoSided)) hits++;
				}
				return samples == 0 ? 0 : (double)hits / samples;
			}

			/// <summary>The triangles of the surface that may cover some of this one.</summary>
			private List<Tri> Under(Tri t)
			{
				List<Tri> found = new List<Tri>();
				look++;
				double x0 = Math.Min(t.A.X, Math.Min(t.B.X, t.C.X)) - gap, x1 = Math.Max(t.A.X, Math.Max(t.B.X, t.C.X)) + gap;
				double y0 = Math.Min(t.A.Y, Math.Min(t.B.Y, t.C.Y)) - gap, y1 = Math.Max(t.A.Y, Math.Max(t.B.Y, t.C.Y)) + gap;
				double z0 = Math.Min(t.A.Z, Math.Min(t.B.Z, t.C.Z)) - gap, z1 = Math.Max(t.A.Z, Math.Max(t.B.Z, t.C.Z)) + gap;
				void Look(List<int> list)
				{
					foreach (int j in list)
					{
						if (seen[j] == look) continue;
						seen[j] = look;
						Tri o = tris[j];
						if (!Along(o, t.N, t.TwoSided)) continue;
						if (Math.Max(o.A.X, Math.Max(o.B.X, o.C.X)) < x0 || Math.Min(o.A.X, Math.Min(o.B.X, o.C.X)) > x1 ||
						    Math.Max(o.A.Y, Math.Max(o.B.Y, o.C.Y)) < y0 || Math.Min(o.A.Y, Math.Min(o.B.Y, o.C.Y)) > y1 ||
						    Math.Max(o.A.Z, Math.Max(o.B.Z, o.C.Z)) < z0 || Math.Min(o.A.Z, Math.Min(o.B.Z, o.C.Z)) > z1)
						{
							continue;
						}
						found.Add(o);
					}
				}
				int cx0 = (int)Math.Floor(x0 / Cell), cx1 = (int)Math.Floor(x1 / Cell), cy0 = (int)Math.Floor(y0 / Cell), cy1 = (int)Math.Floor(y1 / Cell);
				int cz0 = (int)Math.Floor(z0 / Cell), cz1 = (int)Math.Floor(z1 / Cell);
				if ((double)(cx1 - cx0 + 1) * (cy1 - cy0 + 1) * (cz1 - cz0 + 1) > grid.Count)
				{
					foreach (List<int> list in grid.Values) Look(list); // a big slanted one: fewer cells with something in them than it spans
					return found;
				}
				for (int x = cx0; x <= cx1; x++)
				for (int y = cy0; y <= cy1; y++)
				for (int z = cz0; z <= cz1; z++)
				{
					if (grid.TryGetValue(Key(x, y, z), out List<int> list)) Look(list);
				}
				return found;
			}

			/// <summary>What is left of a triangle when all of it that lies on the surface is cut away, along the surface's own edges
			/// (DESIGN §17.44; it was halved into ever smaller triangles, which left stair-step holes along the cab's edge). Null when
			/// nothing of it lies on the surface. left = the share of the triangle that stays.</summary>
			internal List<Corner[]> Cut(Tri t, out double left)
			{
				List<Vector3[]> under = new List<Vector3[]>();
				foreach (Tri o in Under(t))
				{
					// what lies on this one is bounded by five planes: its three sides, and the gap on both sides of it
					Vector3 off = new Vector3(Vector3.Dot(o.N, t.A) - o.D, Vector3.Dot(o.N, t.B) - o.D, Vector3.Dot(o.N, t.C) - o.D);
					under.Add(new[]
					{
						Side(o.A, o.B, o.C, o.N, t), Side(o.B, o.C, o.A, o.N, t), Side(o.C, o.A, o.B, o.N, t),
						new Vector3(gap - off.X, gap - off.Y, gap - off.Z), new Vector3(gap + off.X, gap + off.Y, gap + off.Z)
					});
				}
				List<List<Vector3>> pieces = new List<List<Vector3>>();
				bool cut = Cut(t, new List<Vector3> { new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(0, 0, 1) }, under, pieces);
				left = cut ? 0 : 1;
				if (!cut) return null;
				List<Corner[]> result = new List<Corner[]>();
				Vector3 At(Vector3 w) => t.A * w.X + t.B * w.Y + t.C * w.Z;
				List<KeyValuePair<Vector3, Vector3>> corners = new List<KeyValuePair<Vector3, Vector3>>();
				foreach (List<Vector3> piece in pieces)
				{
					foreach (Vector3 w in piece) corners.Add(new KeyValuePair<Vector3, Vector3>(w, At(w)));
				}
				bool join = pieces.Count <= 2000;
				List<KeyValuePair<double, Vector3>> between = new List<KeyValuePair<double, Vector3>>();
				foreach (List<Vector3> piece in pieces)
				{
					left += Share(piece);
					// a corner of another piece on this one's side is a corner of this one too: else dots show through between the two
					List<Vector3> round = new List<Vector3>();
					Vector3 middle = Vector3.Zero;
					for (int i = 0; i < piece.Count; i++)
					{
						Vector3 a = piece[i], b = piece[(i + 1) % piece.Count];
						round.Add(a);
						middle += a;
						if (!join || pieces.Count == 1) continue;
						Vector3 pa = At(a), way = At(b) - pa;
						double length = way.Norm();
						if (length < 1e-4) continue;
						way /= length;
						between.Clear();
						foreach (KeyValuePair<Vector3, Vector3> c in corners)
						{
							Vector3 q = c.Value - pa;
							double s = Vector3.Dot(q, way);
							if (s < 2e-5 || s > length - 2e-5 || (q - way * s).NormSquared() > 1e-10) continue;
							between.Add(new KeyValuePair<double, Vector3>(s, a + (b - a) * (s / length)));
						}
						between.Sort((p, q) => p.Key.CompareTo(q.Key));
						double last = 0;
						foreach (KeyValuePair<double, Vector3> c in between)
						{
							if (c.Key - last < 2e-5) continue;
							round.Add(c.Value);
							last = c.Key;
						}
					}
					middle /= piece.Count;
					if (round.Count == 3)
					{
						result.Add(new[] { new Corner(round[0]), new Corner(round[1]), new Corner(round[2]) });
					}
					else
					{
						for (int i = 0; i < round.Count; i++)
						{
							result.Add(new[] { new Corner(middle), new Corner(round[i]), new Corner(round[(i + 1) % round.Count]) });
						}
					}
					// tucked in behind the surface where it goes on from there
					Vector3 centre = At(middle);
					for (int i = 0; i < round.Count; i++)
					{
						Vector3 a = round[i], b = round[(i + 1) % round.Count];
						Vector3 pa = At(a), pb = At(b), way = pb - pa;
						double length = way.Norm();
						if (length < 1e-4) continue;
						Vector3 half = 0.5 * (pa + pb), away = Vector3.Cross(way / length, t.N);
						if (Vector3.Dot(away, centre - half) > 0) away = -away;
						if (!On(half + away * (0.5 * Tuck), t.N, t.TwoSided)) continue;
						Vector3 tucked = away * Tuck - t.N * Tuck;
						result.Add(new[] { new Corner(b), new Corner(a), new Corner(a, tucked) });
						result.Add(new[] { new Corner(b), new Corner(a, tucked), new Corner(b, tucked) });
					}
				}
				return result;
			}

			/// <summary>Cuts what lies on the surface out of one three-cornered piece: along every side of the surface's triangles
			/// under it, or, with many of those, its quarters first (cut by them all in turn, a big piece went into hundreds of
			/// thousands). False when nothing of it lies there; what is left goes into left.</summary>
			private static bool Cut(Tri t, List<Vector3> whole, List<Vector3[]> under, List<List<Vector3>> left)
			{
				List<Vector3[]> near = new List<Vector3[]>();
				foreach (Vector3[] planes in under)
				{
					bool apart = false, covers = true;
					foreach (Vector3 plane in planes)
					{
						double most = double.MinValue, least = double.MaxValue;
						foreach (Vector3 w in whole)
						{
							double d = Vector3.Dot(plane, w);
							most = Math.Max(most, d);
							least = Math.Min(least, d);
						}
						if (most <= Line) { apart = true; break; }
						if (least < -Line) covers = false;
					}
					if (apart) continue;
					if (covers) return true; // all of it is gone
					near.Add(planes);
				}
				if (near.Count == 0)
				{
					left.Add(whole);
					return false;
				}
				if (near.Count > 6 && Longest(whole, t) > 0.02)
				{
					Vector3 a = whole[0], b = whole[1], c = whole[2], ab = 0.5 * (a + b), bc = 0.5 * (b + c), ca = 0.5 * (c + a);
					int before = left.Count;
					bool any = Cut(t, new List<Vector3> { a, ab, ca }, near, left);
					any |= Cut(t, new List<Vector3> { ab, b, bc }, near, left);
					any |= Cut(t, new List<Vector3> { ca, bc, c }, near, left);
					any |= Cut(t, new List<Vector3> { ab, bc, ca }, near, left);
					if (any) return true;
					left.RemoveRange(before, left.Count - before);
					left.Add(whole);
					return false;
				}
				List<List<Vector3>> pieces = new List<List<Vector3>> { whole };
				bool cut = false;
				foreach (Vector3[] planes in near)
				{
					List<List<Vector3>> next = new List<List<Vector3>>();
					foreach (List<Vector3> piece in pieces)
					{
						List<Vector3> rest = piece;
						List<List<Vector3>> around = new List<List<Vector3>>();
						for (int k = 0; k < planes.Length && rest != null; k++)
						{
							Split(rest, planes[k], out List<Vector3> inside, out List<Vector3> outside);
							if (outside != null) around.Add(outside);
							rest = inside;
						}
						if (rest == null || Share(rest) * t.Area < 1e-9)
						{
							next.Add(piece);
							continue;
						}
						cut = true;
						foreach (List<Vector3> p in around)
						{
							if (Wide(p, t) > 5e-5) next.Add(p);
						}
					}
					pieces = next;
					if (pieces.Count == 0) break;
				}
				left.AddRange(pieces);
				return cut;
			}

			/// <summary>A side of a triangle of the surface as a plane straight up from it: how far inside it the three corners of the
			/// other triangle are (metres; in between it goes evenly). A hair more than the side: the surface's own triangles meet
			/// there, and nothing may be left between them.</summary>
			private static Vector3 Side(Vector3 a, Vector3 b, Vector3 third, Vector3 normal, Tri t)
			{
				const double Hair = 2e-5;
				Vector3 inward = Vector3.Cross(normal, b - a);
				double length = inward.Norm();
				if (length < 1e-9) return new Vector3(Hair, Hair, Hair);
				inward /= length;
				if (Vector3.Dot(inward, third - a) < 0) inward = -inward;
				return new Vector3(Vector3.Dot(inward, t.A - a) + Hair, Vector3.Dot(inward, t.B - a) + Hair, Vector3.Dot(inward, t.C - a) + Hair);
			}
		}

		/// <summary>How far a cut edge is tucked in behind the cab's surface (metres, across and deep): the cab and the car body
		/// are placed and rounded each on its own, and where two edges only meet, dots of what is behind show between them.</summary>
		private const double Tuck = 0.001;

		/// <summary>This near a plane (metres) is on it.</summary>
		private const double Line = 1e-6;

		/// <summary>Where a triangle is, to a hundredth of a millimetre: the same for its copies in other states.</summary>
		private struct Place : IEquatable<Place>
		{
			private readonly int ax, ay, az, bx, by, bz, cx, cy, cz;
			private readonly bool two;

			internal Place(Tri t)
			{
				int At(double v) => (int)Math.Round(Math.Max(-20000.0, Math.Min(20000.0, v)) * 1e5);
				ax = At(t.A.X); ay = At(t.A.Y); az = At(t.A.Z);
				bx = At(t.B.X); by = At(t.B.Y); bz = At(t.B.Z);
				cx = At(t.C.X); cy = At(t.C.Y); cz = At(t.C.Z);
				two = t.TwoSided;
			}

			public bool Equals(Place o) => ax == o.ax && ay == o.ay && az == o.az && bx == o.bx && by == o.by && bz == o.bz && cx == o.cx && cy == o.cy && cz == o.cz && two == o.two;

			public override bool Equals(object o) => o is Place p && Equals(p);

			public override int GetHashCode()
			{
				unchecked
				{
					int h = ax;
					h = h * 486187739 + ay; h = h * 486187739 + az; h = h * 486187739 + bx; h = h * 486187739 + by;
					h = h * 486187739 + bz; h = h * 486187739 + cx; h = h * 486187739 + cy; h = h * 486187739 + cz;
					return h ^ (h >> 15);
				}
			}
		}

		/// <summary>A corner of a piece of a cut triangle: its weights between the triangle's own corners, and how far off that it
		/// is (metres, in the car's frame; only what is tucked in).</summary>
		internal struct Corner
		{
			internal readonly Vector3 W, Off;

			internal Corner(Vector3 w)
			{
				W = w;
				Off = Vector3.Zero;
			}

			internal Corner(Vector3 w, Vector3 off)
			{
				W = w;
				Off = off;
			}
		}

		/// <summary>A convex piece (corners as weights) cut in two by a plane, given by its distance at the triangle's three
		/// corners: what is inside and what is outside, null for nothing.</summary>
		private static void Split(List<Vector3> piece, Vector3 plane, out List<Vector3> inside, out List<Vector3> outside)
		{
			double most = double.MinValue, least = double.MaxValue;
			foreach (Vector3 w in piece)
			{
				double d = Vector3.Dot(plane, w);
				most = Math.Max(most, d);
				least = Math.Min(least, d);
			}
			inside = least >= -Line ? piece : null;
			outside = inside == null && most <= Line ? piece : null;
			if (inside != null || outside != null) return;
			inside = new List<Vector3>();
			outside = new List<Vector3>();
			for (int i = 0; i < piece.Count; i++)
			{
				Vector3 a = piece[i], b = piece[(i + 1) % piece.Count];
				double da = Vector3.Dot(plane, a), db = Vector3.Dot(plane, b);
				if (da >= 0) inside.Add(a);
				if (da <= 0) outside.Add(a);
				if (da > 0 && db < 0 || da < 0 && db > 0)
				{
					Vector3 m = a + (b - a) * (da / (da - db));
					inside.Add(m);
					outside.Add(m);
				}
			}
		}

		/// <summary>How much of the triangle a piece is, 0 to 1.</summary>
		private static double Share(List<Vector3> piece)
		{
			double sum = 0;
			for (int i = 1; i + 1 < piece.Count; i++) sum += Vector3.Cross(piece[i] - piece[0], piece[i + 1] - piece[0]).X;
			return Math.Abs(sum);
		}

		/// <summary>A piece's longest side (metres).</summary>
		private static double Longest(List<Vector3> piece, Tri t)
		{
			double longest = 0;
			for (int i = 0; i < piece.Count; i++)
			{
				Vector3 w = piece[(i + 1) % piece.Count] - piece[i];
				longest = Math.Max(longest, (t.A * w.X + t.B * w.Y + t.C * w.Z).Norm());
			}
			return longest;
		}

		/// <summary>About how wide a piece is (metres): its area over its longest side.</summary>
		private static double Wide(List<Vector3> piece, Tri t)
		{
			double longest = Longest(piece, t);
			return longest < 1e-9 ? 0 : Share(piece) * t.Area / longest;
		}

		/// <summary>Self-test: how much of a triangle is gone where the cab isn't (m²), looked at every 4 mm.</summary>
		private static double Holes(Surface cab, Tri t, List<Corner[]> keep)
		{
			double longest = Math.Max((t.B - t.A).Norm(), Math.Max((t.C - t.A).Norm(), (t.C - t.B).Norm()));
			int n = Math.Max(3, Math.Min(300, (int)Math.Ceiling(longest / 0.004)));
			int samples = 0, holes = 0;
			Vector3 hair = (t.B - t.A) * (1e-4 / Math.Max(1e-6, (t.B - t.A).Norm())), hair2 = Vector3.Cross(t.N, hair);
			for (int p = 0; p <= n; p++)
			for (int q = 0; q <= n - p; q++)
			{
				double fp = (p + 0.33) / (n + 1), fq = (q + 0.33) / (n + 1);
				if (fp + fq > 1) continue;
				samples++;
				Vector3 x = t.A + (t.B - t.A) * fp + (t.C - t.A) * fq;
				if (cab.On(x, t.N, t.TwoSided)) continue;
				bool there = false;
				foreach (Corner[] k in keep)
				{
					if (k[1].Off != Vector3.Zero || k[2].Off != Vector3.Zero) continue;
					// weights of the corners B and C as flat coordinates
					double s0 = (k[1].W.Y - k[0].W.Y) * (fq - k[0].W.Z) - (k[1].W.Z - k[0].W.Z) * (fp - k[0].W.Y);
					double s1 = (k[2].W.Y - k[1].W.Y) * (fq - k[1].W.Z) - (k[2].W.Z - k[1].W.Z) * (fp - k[1].W.Y);
					double s2 = (k[0].W.Y - k[2].W.Y) * (fq - k[2].W.Z) - (k[0].W.Z - k[2].W.Z) * (fp - k[2].W.Y);
					if (s0 >= -1e-9 && s1 >= -1e-9 && s2 >= -1e-9 || s0 <= 1e-9 && s1 <= 1e-9 && s2 <= 1e-9) { there = true; break; }
				}
				// (a hair's breadth round the cut isn't a hole: a row of these points can lie just along it)
				if (!there && !cab.On(x + hair, t.N, t.TwoSided) && !cab.On(x - hair, t.N, t.TwoSided) && !cab.On(x + hair2, t.N, t.TwoSided) && !cab.On(x - hair2, t.N, t.TwoSided)) holes++;
			}
			return samples == 0 ? 0 : t.Area * holes / samples;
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
		/// <summary>How often it was tried for this train: one with no panel, or an MSTS one, never has both models, and was
		/// measured (and logged) at every frame for ever (DESIGN §17.44).</summary>
		private static TrainBase triedFor;
		private static int tries;
		private const int MostTries = 3;

		/// <summary>At the end of loading no simulation step has run yet, and a car's up is still zero: the game places every model
		/// flat until then. This takes it from the track under the axles, as the first step will.</summary>
		internal static void Upright(CarBase car)
		{
			if (car.Up.NormSquared() >= 1e-6) return;
			Vector3 up = car.FrontAxle.Follower.WorldUp + car.RearAxle.Follower.WorldUp;
			car.Up = up.NormSquared() > 1e-6 ? Vector3.Normalize(up) : new Vector3(0, 1, 0);
		}

		/// <summary>The body parts Apply cut: as the train has them, and without what lies on the cab.</summary>
		private static readonly List<(AnimatedObject Part, StaticObject Whole, StaticObject Cut)> swaps = new List<(AnimatedObject, StaticObject, StaticObject)>();
		/// <summary>Whether the cut parts are the ones that show now.</summary>
		private static bool cutShown;
		/// <summary>The body's surface before Apply (m², every state of every part), for the self-test.</summary>
		internal static double WholeArea;
		private static readonly Dictionary<string, double> wholeParts = new Dictionary<string, double>();

		/// <summary>The cut body only belongs with the cab, which fills what was cut. From outside (F2 to F4), and at the desktop
		/// without a headset, the cab isn't drawn and the train has to have its own front again (DESIGN §17.48).</summary>
		internal static void ShowCut(bool cut)
		{
			if (cut == cutShown) return;
			cutShown = cut;
			foreach ((AnimatedObject part, StaticObject whole, StaticObject without) in swaps)
			{
				StaticObject from = cut ? whole : without, to = cut ? without : whole;
				foreach (ObjectState s in part.States)
				{
					if (s.Prototype == from) s.Prototype = to;
				}
				ObjectState shown = part.internalObject;
				if (shown == null || shown.Prototype != from) continue;
				bool visible = Program.Renderer.VisibleObjects.Objects.ContainsKey(shown);
				if (visible) Program.CurrentHost.HideObject(shown);
				shown.Prototype = to;
				if (visible) Program.CurrentHost.ShowObject(shown, ObjectType.Dynamic);
			}
		}

		/// <summary>The driver car's body as it is now (m², every state of every part), for the self-test.</summary>
		internal static double BodyArea(TrainBase train)
		{
			CarBase car = train.Cars[train.DriverCar];
			return car.CarSections.TryGetValue(CarSectionType.Exterior, out CarSection exterior) ? Gather(car, exterior, new List<string>(), true).Sum(t => t.Area) : 0;
		}

		private static Dictionary<string, double> ByPart(List<Tri> tris, List<string> names) => tris.GroupBy(t => t.Part).ToDictionary(g => names[g.Key], g => g.Sum(t => t.Area));

		/// <summary>The parts of the body that aren't as large as before Apply, for the self-test (where the car stands
		/// rounds them a little: up to 0.002 m² of the R142's 15 m² of headlight glow).</summary>
		internal static string Differs(TrainBase train)
		{
			CarBase car = train.Cars[train.DriverCar];
			if (!car.CarSections.TryGetValue(CarSectionType.Exterior, out CarSection exterior)) return "";
			List<string> names = new List<string>();
			Dictionary<string, double> now = ByPart(Gather(car, exterior, names, true), names);
			return string.Join("; ", wholeParts.Keys.Union(now.Keys).Select(k =>
			{
				wholeParts.TryGetValue(k, out double before);
				now.TryGetValue(k, out double after);
				return new KeyValuePair<string, double>(k, after - before);
			}).Where(k => Math.Abs(k.Value) > 0.005).OrderByDescending(k => Math.Abs(k.Value)).Take(5).Select(k => string.Format(CultureInfo.InvariantCulture, "{0} {1:+0.0000;-0.0000} m²", k.Key, k.Value)));
		}

		/// <summary>Places the driver car's cab and body where they are now, then Apply.</summary>
		internal static void PlaceAndApply(TrainBase train)
		{
			bool was = CarBase.VrTrainVisible;
			try
			{
				CarBase.VrTrainVisible = true;
				CarBase car = train.Cars[train.DriverCar];
				Upright(car);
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
			swaps.Clear(); // (another train's)
			cutShown = false;
			RemovedArea = 0;
			RemovedTriangles = 0;
			PartsEmptied = 0;
			ControlCopyArea = 0;
			OperatorArea = 0;
			HoleArea = 0;
			HoleWhere = "";
			double mostHole = 0;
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
				// not placed yet: again on the first VR frames in the cab
				if (train != triedFor) tries = 0;
				triedFor = train;
				bool again = ++tries < MostTries;
				if (again) Pending = train;
				Program.FileSystem.AppendToLogFile("VR: one body: the cab (" + cabTris.Count + " triangles) or the car body (" + body.Count + ") isn't placed yet; " + (again ? "again on the next frame in the cab." : "left as they are."));
				return;
			}
			WholeArea = body.Sum(t => t.Area);
			wholeParts.Clear();
			foreach (KeyValuePair<string, double> part in ByPart(body, names)) wholeParts[part.Key] = part.Value;
			bool flat = VrFlatCab.Flat; // the "cab" is a picture 1 m ahead of the eye: nothing of the body lies on that
			Surface cab = new Surface(flat ? new List<Tri>() : cabTris, Gap);
			// the body's fixed copies of the cab's moving controls, and an operator figure standing in the cab: all of them goes
			var controls = flat ? new List<KeyValuePair<Vector3, double>>() : MovingControls(car, interior);
			Bounds(cabTris, out Vector3 cabMin, out Vector3 cabMax);
			List<AnimatedObject> bodyElements = Elements(exterior);
			HashSet<(int, int)> copies = ControlCopies(body, controls);

			// what to do with each triangle that touches the cab: (element, state, face) -> triangle -> pieces to keep (none: all gone)
			Dictionary<(int, int, int), Dictionary<int, List<Corner[]>>> change = new Dictionary<(int, int, int), Dictionary<int, List<Corner[]>>>();
			Dictionary<int, double> byPart = new Dictionary<int, double>();
			int split = 0, piecesKept = 0;
			Dictionary<Place, KeyValuePair<List<Corner[]>, double>> had = new Dictionary<Place, KeyValuePair<List<Corner[]>, double>>(); // (its other states' copies in the same place)
			for (int i = 0; i < body.Count; i++)
			{
				Tri t = body[i];
				bool figure = IsOperator(bodyElements[t.Element]) && (InBox(cabMin, cabMax, t) || AtDriver(car, t));
				if (figure || copies.Contains((t.Element, t.State)))
				{
					var whole = (t.Element, t.State, t.Face);
					if (!change.TryGetValue(whole, out var wholeChange)) change[whole] = wholeChange = new Dictionary<int, List<Corner[]>>();
					wholeChange[t.Index] = new List<Corner[]>();
					RemovedArea += t.Area;
					RemovedTriangles++;
					if (figure) OperatorArea += t.Area; else ControlCopyArea += t.Area;
					byPart.TryGetValue(t.Part, out double was);
					byPart[t.Part] = was + t.Area;
					continue;
				}
				Place place = new Place(t);
				bool first = !had.TryGetValue(place, out KeyValuePair<List<Corner[]>, double> known);
				if (first)
				{
					double cover = cab.Cover(t.A, t.B, t.C, t.N, t.TwoSided), stays = 1;
					known = new KeyValuePair<List<Corner[]>, double>(cover <= 0.0 || Clear(cover, t.A, t.B, t.C) ? null : cab.Cut(t, out stays), stays);
					had[place] = known;
				}
				List<Corner[]> keep = known.Key;
				double kept = known.Value;
				if (keep == null) continue; // nothing of it lies on the cab
				if (keep.Count > 0)
				{
					split++;
					piecesKept += keep.Count;
				}
				if (VrSelfTest.Requested && first)
				{
					double hole = Holes(cab, t, keep);
					HoleArea += hole;
					if (hole > mostHole)
					{
						mostHole = hole;
						Vector3 at = (t.A + t.B + t.C) / 3.0;
						HoleWhere = string.Format(CultureInfo.InvariantCulture, "{0} at {1:0.00},{2:0.00},{3:0.00}: {4:0.0} cm² of {5:0.0}", names[t.Part], at.X, at.Y, at.Z, hole * 1e4, t.Area * 1e4);
					}
				}
				var key = (t.Element, t.State, t.Face);
				if (!change.TryGetValue(key, out var faceChange)) change[key] = faceChange = new Dictionary<int, List<Corner[]>>();
				faceChange[t.Index] = keep;
				double gone = t.Area * (1 - kept);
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
			VrWalk.Frame(car, out Vector3 _, out Vector3 carAhead, out Vector3 carUp, out Vector3 carSide);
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
				// the car's directions in the model's own
				Matrix4D place = o.internalObject.Rotate * o.internalObject.Translation;
				Vector3 origin = VrCabTouch.ModelToWorld(place, Vector3.Zero);
				Vector3 InCar(Vector3 axis)
				{
					Vector3 way = VrCabTouch.ModelToWorld(place, axis) - origin;
					return new Vector3(Vector3.Dot(way, carSide), Vector3.Dot(way, carUp), Vector3.Dot(way, carAhead));
				}
				Vector3 modelX = InCar(new Vector3(1, 0, 0)), modelY = InCar(new Vector3(0, 1, 0)), modelZ = InCar(new Vector3(0, 0, 1));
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
						if (!faceChange.TryGetValue(k, out List<Corner[]> pieces))
						{
							keep.Add(va); keep.Add(vb); keep.Add(vc);
							continue;
						}
						foreach (Corner[] piece in pieces)
						{
							foreach (Corner corner in piece)
							{
								MeshFaceVertex nv = va;
								nv.Index = vertices.Count;
								nv.Normal = BlendNormal(va, vb, vc, corner.W);
								VertexTemplate v = Blend(vertices[va.Index], vertices[vb.Index], vertices[vc.Index], corner.W);
								v.Coordinates += new Vector3(Vector3.Dot(corner.Off, modelX), Vector3.Dot(corner.Off, modelY), Vector3.Dot(corner.Off, modelZ));
								vertices.Add(v);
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
				swaps.Add((o, shared, own));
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
			cutShown = true;
			CultureInfo inv = CultureInfo.InvariantCulture;
			if (copies.Count > 0)
			{
				Program.FileSystem.AppendToLogFile("VR: one body: the body's copies of the cab's moving controls, taken out whole: " +
				                                   string.Join(", ", copies.Select(k => bodyElements[k.Item1]?.StateFiles != null && bodyElements[k.Item1].StateFiles.Length > k.Item2 ? Short(bodyElements[k.Item1].StateFiles[k.Item2]) : "?").Distinct()) + ".");
			}
			Summary = string.Format(inv, "took {0:0.00} m² of the car body that lay on the cab out of the driver's car ({1:0} triangle(s), {2} of them cut to the cab's edge into {8} piece(s); {3} part(s) left empty; " +
			                             "{5:0.000} m² of it the body's copies of {6} moving control(s), {7:0.000} m² an operator figure): {4}",
				RemovedArea, RemovedTriangles, split, PartsEmptied,
				string.Join("; ", byPart.OrderByDescending(k => k.Value).Take(5).Select(k => string.Format(inv, "{0} {1:0.00} m²", names[k.Key], k.Value))),
				ControlCopyArea, controls.Count, OperatorArea, piecesKept);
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
