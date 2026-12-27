// OpenBVE VR: the surfaces round the player's head in a car, to put something down on: the crew's radio (DESIGN §17.51).
//
// They come out of the train's own models, as they stand in the car: the table, the window ledges, the panels, the glass. Not
// what moves (handles, buttons, doors, sashes: a radio on one would be left in the air), nor light (additive pictures).
// A car has up to a hundred thousand triangles, so they're read on another thread, once a hand has the radio, and again when
// it takes it somewhere else. Walking through the train with it that's every metre or so, so what is read goes where the time
// before last was: megabytes of garbage each time would cost frames.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using LibRender2.Trains;
using OpenBveApi.FunctionScripting;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrSurface
	{
		/// <summary>How far round the head they're read, and the grid they're found by (metres). A coarser one is slow at a finely
		/// modelled handle: thousands of triangles in one cell.</summary>
		private const double Round = 2.5, Cell = 0.05;
		/// <summary>The grid's cells each way from the head's, and along one side.</summary>
		private const int Edge = (int)(Round / Cell), Side = 2 * Edge + 1;

		private struct Tri
		{
			internal Vector3 A, E1, E2;
			/// <summary>The part it belongs to, in Place.Parts.</summary>
			internal int Part;
		}

		/// <summary>What was read: the triangles round Middle, and for each cell of the grid a chain of those that go through it.</summary>
		private sealed class Place
		{
			internal TrainBase Train;
			internal int Car;
			internal Vector3 Middle;
			internal readonly List<AnimatedObject> Parts = new List<AnimatedObject>();
			internal readonly List<KeyValuePair<Matrix4D, Mesh>> Models = new List<KeyValuePair<Matrix4D, Mesh>>();
			internal Tri[] Tris = new Tri[4096];
			internal int Count;
			/// <summary>By cell: the number of its first link, from 1; 0 is none. A link is a triangle and the number of the next link.</summary>
			internal int[] First, Of = new int[16384], Next = new int[16384];
			internal int Links;
			internal Vector3[] Corners = new Vector3[1024];
			/// <summary>Milliseconds: to pick the models, in a frame of the game, and to read them, on the other thread.</summary>
			internal double Picked, Took;
		}

		private static Place known, spare;
		private static Task<Place> reading;
		/// <summary>When the last reading began (Environment.TickCount), and the car the log last told of.</summary>
		private static int tried, told = -1;

		/// <summary>The car they're in, or -1; and how many triangles.</summary>
		internal static int Car => known?.Car ?? -1;
		internal static int Count => known?.Count ?? 0;

		internal static void Reset()
		{
			known = spare = null; // (one that's being read is left to itself)
			reading = null;
			HitPart = null;
			told = -1;
		}

		/// <summary>Once a frame while a hand has the radio, with the head's car and its place in that car's frame: reads what's round
		/// it, unless that's known. `wait`: until it's read.</summary>
		internal static void Near(TrainBase train, int car, Vector3 head, bool wait = false)
		{
			if (reading != null && (reading.IsCompleted || wait)) Take();
			bool empty = known != null && known.Count == 0;
			if (reading != null || known != null && !empty && known.Train == train && known.Car == car && (known.Middle - head).Norm() < 0.5 * Round) return;
			if (empty && !wait && unchecked(Environment.TickCount - tried) < 1000) return; // (nothing was there a moment ago)
			tried = Environment.TickCount;
			reading = Start(train, car, head);
			if (wait) Take();
		}

		private static void Take()
		{
			Task<Place> done = reading;
			reading = null;
			try
			{
				Place now = done.Result;
				spare = known;
				known = now;
				if (known.Car != told) Log(string.Format(CultureInfo.InvariantCulture, "{0} triangles to put the radio down on in car {1}: {2:0.0} ms of a frame to pick the models, {3:0} ms on another thread to read them.", known.Count, known.Car + 1, known.Picked, known.Took));
				told = known.Car;
			}
			catch (AggregateException e)
			{
				known = new Place { Car = -1 };
				if (told != -2) Log("the surfaces round the player couldn't be read: " + e.InnerException?.Message);
				told = -2;
			}
		}

		/// <summary>What there is to read is picked here, where the train is still; the other thread only looks at the models.</summary>
		private static Task<Place> Start(TrainBase train, int carIndex, Vector3 head)
		{
			System.Diagnostics.Stopwatch picking = System.Diagnostics.Stopwatch.StartNew();
			Place p = spare ?? new Place();
			spare = null;
			p.Train = train;
			p.Car = carIndex;
			p.Middle = head;
			p.Parts.Clear();
			p.Models.Clear();
			p.Count = p.Links = 0;
			CarBase car = train.Cars[carIndex];
			// (the driver's cab isn't there in conductor mode)
			if (carIndex == train.DriverCar && !VrConductor.Active) Pick(p, car, CarSectionType.Interior);
			Pick(p, car, CarSectionType.Exterior);
			VrWalk.Frame(car, out Vector3 c, out Vector3 d, out Vector3 u, out Vector3 s);
			p.Picked = picking.Elapsed.TotalMilliseconds;
			return Task.Run(() =>
			{
				System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
				if (p.First == null) p.First = new int[Side * Side * Side];
				else Array.Clear(p.First, 0, p.First.Length);
				for (int i = 0; i < p.Models.Count; i++) Read(p, i, p.Models[i].Key, p.Models[i].Value, c, d, u, s);
				p.Models.Clear();
				p.Took = clock.Elapsed.TotalMilliseconds;
				return p;
			});
		}

		private static void Pick(Place p, CarBase car, CarSectionType type)
		{
			if (!car.CarSections.TryGetValue(type, out CarSection section) || section.Groups == null) return;
			foreach (AnimatedObject o in VrOneBody.Elements(section))
			{
				ObjectState shown = o?.internalObject;
				if (shown?.Prototype?.Mesh?.Faces == null || shown.Prototype.Mesh.Vertices == null || o.CurrentState < 0 || Moves(o) || VrCabKit.Carried(o)) continue;
				p.Models.Add(new KeyValuePair<Matrix4D, Mesh>(shown.Rotate * shown.Translation, shown.Prototype.Mesh));
				p.Parts.Add(o);
			}
		}

		/// <summary>It goes somewhere else, by itself or in your hand: a door, a handle, a sash, a fan, the key. Not what only nods a
		/// little as the train speeds up: every part of the R142's cars does.</summary>
		private static bool Moves(AnimatedObject o)
		{
			if (Goes(o.TranslateXFunction) || Goes(o.TranslateYFunction) || Goes(o.TranslateZFunction) || Goes(o.RotateXFunction) || Goes(o.RotateYFunction) ||
			    Goes(o.RotateZFunction) || Goes(o.ScaleXFunction) || Goes(o.ScaleYFunction) || Goes(o.ScaleZFunction) || o.TrackFollowerFunction != null) return true;
			foreach (var w in VrWindow.Windows) if (w.Part == o) return true;
			if (o.StateFiles != null)
			{
				foreach (string f in o.StateFiles) if (f != null && f.StartsWith("vr-", StringComparison.Ordinal)) return true;
			}
			return false;
		}

		private static bool Goes(AnimationScript script)
		{
			if (script == null) return false;
			if (!(script is FunctionScript f) || f.InstructionSet == null) return true; // (one in C#: who knows)
			foreach (Instructions i in f.InstructionSet)
			{
				switch (i)
				{
					case Instructions.TimeSecondsSinceMidnight:
					case Instructions.SafetyPluginState:
					case Instructions.WiperPosition:
					case Instructions.BillboardX:
					case Instructions.BillboardY:
					case Instructions.VrControl:
					case Instructions.VrState:
						return true;
				}
			}
			return VrCabHandle.ReadsHandle(f) || VrCarDoors.ByDoors(f);
		}

		private static void Read(Place p, int part, Matrix4D m, Mesh mesh, Vector3 c, Vector3 d, Vector3 u, Vector3 s)
		{
			int count = mesh.Vertices.Length;
			if (p.Corners.Length < count) p.Corners = new Vector3[Math.Max(count, 2 * p.Corners.Length)];
			Vector3 low = new Vector3(1e9, 1e9, 1e9), high = -low;
			for (int i = 0; i < count; i++)
			{
				Vector3 w = VrCabTouch.ModelToWorld(m, mesh.Vertices[i].Coordinates) - c;
				w = new Vector3(Vector3.Dot(w, s), Vector3.Dot(w, u), Vector3.Dot(w, d)) - p.Middle;
				p.Corners[i] = w;
				low = new Vector3(Math.Min(low.X, w.X), Math.Min(low.Y, w.Y), Math.Min(low.Z, w.Z));
				high = new Vector3(Math.Max(high.X, w.X), Math.Max(high.Y, w.Y), Math.Max(high.Z, w.Z));
			}
			// (most of a car is further away)
			if (At(high.X) < -Edge || At(low.X) > Edge || At(high.Y) < -Edge || At(low.Y) > Edge || At(high.Z) < -Edge || At(low.Z) > Edge) return;
			foreach (MeshFace f in mesh.Faces)
			{
				MeshFaceVertex[] v = f.Vertices;
				if (v == null || v.Length < 3) continue;
				if (mesh.Materials != null && f.Material < mesh.Materials.Length)
				{
					MeshMaterial made = mesh.Materials[f.Material];
					if (made.BlendMode == MeshMaterialBlendMode.Additive || made.Color.A < 8) continue;
				}
				// (as VrOneBody.Triangles, without an array for each; which way round they are doesn't matter here)
				switch (f.Flags & FaceFlags.FaceTypeMask)
				{
					case FaceFlags.Triangles:
						for (int i = 0; i + 2 < v.Length; i += 3) Put(p, part, count, v[i].Index, v[i + 1].Index, v[i + 2].Index);
						break;
					case FaceFlags.TriangleStrip:
						for (int i = 0; i + 2 < v.Length; i++) Put(p, part, count, v[i].Index, v[i + 1].Index, v[i + 2].Index);
						break;
					case FaceFlags.Quads:
						for (int i = 0; i + 3 < v.Length; i += 4)
						{
							Put(p, part, count, v[i].Index, v[i + 1].Index, v[i + 2].Index);
							Put(p, part, count, v[i].Index, v[i + 2].Index, v[i + 3].Index);
						}
						break;
					case FaceFlags.QuadStrip:
						for (int i = 0; i + 3 < v.Length; i += 2)
						{
							Put(p, part, count, v[i].Index, v[i + 1].Index, v[i + 3].Index);
							Put(p, part, count, v[i].Index, v[i + 3].Index, v[i + 2].Index);
						}
						break;
					default:
						for (int i = 1; i + 1 < v.Length; i++) Put(p, part, count, v[0].Index, v[i].Index, v[i + 1].Index);
						break;
				}
			}
		}

		/// <summary>One triangle, into every cell it goes through.</summary>
		private static void Put(Place p, int part, int count, int ia, int ib, int ic)
		{
			if (ia >= count || ib >= count || ic >= count) return;
			Vector3 a = p.Corners[ia], b = p.Corners[ib], e = p.Corners[ic];
			int x0 = Math.Max(-Edge, At(Math.Min(a.X, Math.Min(b.X, e.X)))), x1 = Math.Min(Edge, At(Math.Max(a.X, Math.Max(b.X, e.X))));
			int y0 = Math.Max(-Edge, At(Math.Min(a.Y, Math.Min(b.Y, e.Y)))), y1 = Math.Min(Edge, At(Math.Max(a.Y, Math.Max(b.Y, e.Y))));
			int z0 = Math.Max(-Edge, At(Math.Min(a.Z, Math.Min(b.Z, e.Z)))), z1 = Math.Min(Edge, At(Math.Max(a.Z, Math.Max(b.Z, e.Z))));
			if (x0 > x1 || y0 > y1 || z0 > z1) return;
			Vector3 flat = Vector3.Cross(b - a, e - a);
			double size = flat.Norm();
			if (size < 1e-12) return; // folded to nothing
			flat *= 1.0 / size;
			// (a big slanting one goes through few of the cells round it: those whose middle is this near its plane)
			double near = 0.5 * Cell * (Math.Abs(flat.X) + Math.Abs(flat.Y) + Math.Abs(flat.Z)) + 1e-6, plane = Vector3.Dot(flat, a);
			if (p.Count == p.Tris.Length) Array.Resize(ref p.Tris, 2 * p.Count);
			p.Tris[p.Count] = new Tri { A = a, E1 = b - a, E2 = e - a, Part = part };
			for (int x = x0; x <= x1; x++)
				for (int y = y0; y <= y1; y++)
				{
					double sofar = (flat.X * (x + 0.5) + flat.Y * (y + 0.5)) * Cell - plane;
					for (int z = z0; z <= z1; z++)
					{
						if (Math.Abs(sofar + flat.Z * (z + 0.5) * Cell) > near) continue;
						if (p.Links == p.Next.Length)
						{
							Array.Resize(ref p.Next, 2 * p.Links);
							Array.Resize(ref p.Of, 2 * p.Links);
						}
						int cell = Index(x, y, z);
						p.Of[p.Links] = p.Count;
						p.Next[p.Links] = p.First[cell];
						p.First[cell] = ++p.Links;
					}
				}
			p.Count++;
		}

		private static int At(double x) => (int)Math.Floor(x / Cell);

		private static int Index(int x, int y, int z) => ((x + Edge) * Side + y + Edge) * Side + z + Edge;

		/// <summary>The nearest surface along a line in the car's frame, no further than `reach`: how far it is, and the way it faces
		/// (towards where the line comes from). HitPart: the part of the train it met.</summary>
		internal static bool Hit(Vector3 from, Vector3 way, double reach, out double far, out Vector3 normal)
		{
			far = reach;
			normal = Vector3.Zero;
			Place p = known;
			if (p?.First == null) return false;
			from -= p.Middle;
			Vector3 to = from + way * reach;
			int x0 = Math.Max(-Edge, At(Math.Min(from.X, to.X))), x1 = Math.Min(Edge, At(Math.Max(from.X, to.X)));
			int y0 = Math.Max(-Edge, At(Math.Min(from.Y, to.Y))), y1 = Math.Min(Edge, At(Math.Max(from.Y, to.Y)));
			int z0 = Math.Max(-Edge, At(Math.Min(from.Z, to.Z))), z1 = Math.Min(Edge, At(Math.Max(from.Z, to.Z)));
			int met = -1;
			for (int x = x0; x <= x1; x++)
				for (int y = y0; y <= y1; y++)
					for (int z = z0; z <= z1; z++)
					{
						for (int link = p.First[Index(x, y, z)]; link != 0; link = p.Next[link - 1])
						{
							int i = p.Of[link - 1];
							ref Tri t = ref p.Tris[i];
							Vector3 q = Vector3.Cross(way, t.E2);
							double det = Vector3.Dot(t.E1, q);
							if (Math.Abs(det) < 1e-12) continue;
							Vector3 w = from - t.A;
							double s1 = Vector3.Dot(w, q) / det;
							if (s1 < -1e-6 || s1 > 1.000001) continue;
							Vector3 r = Vector3.Cross(w, t.E1);
							double s2 = Vector3.Dot(way, r) / det;
							if (s2 < -1e-6 || s1 + s2 > 1.000001) continue;
							double k = Vector3.Dot(t.E2, r) / det;
							if (k < 0.0 || k >= far) continue;
							far = k;
							met = i;
						}
					}
			if (met < 0) return false;
			normal = Vector3.Normalize(Vector3.Cross(p.Tris[met].E1, p.Tris[met].E2));
			if (Vector3.Dot(normal, way) > 0.0) normal = -normal;
			HitPart = p.Parts[p.Tris[met].Part];
			return true;
		}

		internal static AnimatedObject HitPart;

		private static void Log(string text) => Program.FileSystem.AppendToLogFile("VR: " + text);
	}
}
