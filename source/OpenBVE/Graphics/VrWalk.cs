// OpenBVE VR: walking through the train (step 8, DESIGN §10, D5, D13, D17).
//
// Each car gets a walk map: a 4 cm grid over its floor plan, in the car's own frame (x across to the right, z along the car
// towards the front, origin at the middle between the axles). A cell is blocked where the car's own models (its body,
// which holds the passenger interior, and on the driver's car the 3D cab) have anything between knee and head height
// above the floor: seats, partitions, poles, walls. Then every blocked cell is grown by the body's radius, so the map
// says where the middle of the body may be. Nothing in the train's files changes; the map is read from what's loaded.
using System;
using System.Collections.Generic;
using System.Linq;
using LibRender2.Trains;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrWalk
	{
		private const double Cell = 0.04;
		/// <summary>The body's radius (metres, real size): how close the middle of you can come to a seat or wall.</summary>
		internal static double BodyRadius = 0.15;
		/// <summary>What blocks: anything from this high above the floor ...</summary>
		private const double KneeHeight = 0.30;
		/// <summary>... up to this high.</summary>
		private const double HeadHeight = 1.75;
		/// <summary>Half the width of the gangway between cars (through the end doors).</summary>
		private const double GangwayHalfWidth = 0.40;
		/// <summary>Half the width of a door through a thin wall on the centre line (cab door, end doors).</summary>
		private const double DoorHalfWidth = 0.38;

		internal sealed class Map
		{
			internal double MinX, MinZ;
			internal int Nx, Nz;
			internal byte[] Cells;   // 0 = free, 1 = something there, 2 = too close to something, 3 = outside the car
			internal double Floor;   // car frame, metres above the rail
			/// <summary>How far the car reaches from its middle (End), and half its width.</summary>
			internal double FrontEnd, BackEnd, HalfWidth;
			internal int Triangles;
			internal int Doors;      // door columns opened through thin walls
			/// <summary>Closed-off bits of floor: too small to stand in (blocked), given a doorway, left closed (CloseOrOpen).</summary>
			internal int Slivers, Booths, Shut;
			internal long ReadMilliseconds;

			internal int Index(double x, double z)
			{
				int i = (int)Math.Floor((x - MinX) / Cell), k = (int)Math.Floor((z - MinZ) / Cell);
				return i < 0 || k < 0 || i >= Nx || k >= Nz ? -1 : k * Nx + i;
			}

			internal bool Free(double x, double z)
			{
				int c = Index(x, z);
				return c >= 0 && Cells[c] == 0;
			}

			/// <summary>The free spot nearest to (x, z), within `reach` metres of it. False if there's none.</summary>
			internal bool Nearest(double x, double z, double reach, out double nx, out double nz)
			{
				nx = x;
				nz = z;
				double best = reach * reach;
				bool found = false;
				for (int k = 0; k < Nz; k++)
				{
					for (int i = 0; i < Nx; i++)
					{
						if (Cells[k * Nx + i] != 0) continue;
						double cx = MinX + (i + 0.5) * Cell, cz = MinZ + (k + 0.5) * Cell, d = (cx - x) * (cx - x) + (cz - z) * (cz - z);
						if (d >= best) continue;
						best = d;
						nx = cx;
						nz = cz;
						found = true;
					}
				}
				return found;
			}
		}

		private static TrainBase mapsTrain;
		private static System.Threading.Tasks.Task<Map>[] maps;
		private static readonly System.Collections.Concurrent.ConcurrentQueue<string> logLines = new System.Collections.Concurrent.ConcurrentQueue<string>();

		/// <summary>A car's walk map, or null while it is still being worked out (in the background; about 0.1 s).</summary>
		internal static Map MapOf(TrainBase train, int car)
		{
			Start(train, car);
			while (logLines.TryDequeue(out string line)) Program.FileSystem.AppendToLogFile(line);
			System.Threading.Tasks.Task<Map> task = maps[car];
			if (task.IsFaulted)
			{
				Program.FileSystem.AppendToLogFile("VR: walk map for car " + car + " failed: " + task.Exception?.GetBaseException().Message);
				maps[car] = System.Threading.Tasks.Task.FromResult(Open(train, car));
				return maps[car].Result;
			}
			return task.IsCompleted ? task.Result : null;
		}

		/// <summary>How high a car's floor is above the rails (metres): from its map, or a usual one's while that isn't there.</summary>
		internal static double KnownFloor(TrainBase train, int car)
		{
			if (train != mapsTrain || maps == null || car < 0 || car >= maps.Length) return GuessedFloor;
			System.Threading.Tasks.Task<Map> task = maps[car];
			return task != null && task.IsCompleted && !task.IsFaulted ? task.Result.Floor : GuessedFloor;
		}

		/// <summary>Starts working out a car's walk map, if it isn't already. Reads the car's models here (on the game
		/// thread); the rest runs in the background.</summary>
		internal static void Start(TrainBase train, int car)
		{
			if (train != mapsTrain || maps == null || maps.Length != train.Cars.Length)
			{
				mapsTrain = train;
				maps = new System.Threading.Tasks.Task<Map>[train.Cars.Length];
			}
			if (maps[car] == null)
			{
				Map m;
				List<Vector3> tris;
				System.Diagnostics.Stopwatch clock;
				try
				{
					m = Begin(train, car, out tris, out clock);
				}
				catch (Exception ex)
				{
					maps[car] = System.Threading.Tasks.Task.FromException<Map>(ex); // (MapOf says so: you can walk anywhere in this car)
					return;
				}
				bool carAhead = Next(train, car, -1) >= 0, carBehind = Next(train, car, 1) >= 0;
				maps[car] = System.Threading.Tasks.Task.Run(() => Finish(m, tris, car, carAhead, carBehind, clock));
			}
		}

		/// <summary>Every car's walk map, on the first frame, before there is a picture: read one car a frame when you first stood
		/// up, that was ten late frames in a row on the R142 (DESIGN §17.44).</summary>
		internal static void StartAll(TrainBase train)
		{
			for (int c = 0; c < train.Cars.Length; c++)
			{
				if (!Truck(train, c)) Start(train, c);
			}
		}

		/// <summary>Cars you can walk in whose map isn't being made yet (self-test).</summary>
		internal static int NotStarted(TrainBase train)
		{
			int n = 0;
			for (int c = 0; c < train.Cars.Length; c++)
			{
				if (!Truck(train, c) && (train != mapsTrain || maps == null || maps.Length != train.Cars.Length || maps[c] == null)) n++;
			}
			return n;
		}

		/// <summary>Waits for a car's walk map (self-test only).</summary>
		internal static Map Wait(TrainBase train, int car)
		{
			Start(train, car);
			maps[car].Wait();
			return MapOf(train, car);
		}

		internal static void Forget()
		{
			maps = null;
			mapsTrain = null;
		}

		/// <summary>How far a car reaches from its middle, forwards or backwards (metres): half its length. Some trains give
		/// a car much shorter than its body and make it up with long couplers (the R211A: 15.54 m cars with 18.4 m bodies,
		/// 2.8 m apart), so where the gap to the next car is longer than any real one, half the gap belongs to each car. At
		/// the train's own ends there is no next car to tell: that end is as long as the car's other one (the R211A's whole
		/// front cab was outside the map, a wall you couldn't walk back in through: DESIGN §17.42).</summary>
		internal static double End(TrainBase train, int car, bool front)
		{
			double half = 0.5 * train.Cars[car].Length;
			if (HasTrucks(train)) return BodyEnd(train, car, front, half);
			int next = front ? car - 1 : car + 1;
			if (next < 0 || next >= train.Cars.Length)
			{
				int other = front ? car + 1 : car - 1;
				return other < 0 || other >= train.Cars.Length ? half : End(train, car, !front);
			}
			Frame(train.Cars[car], out Vector3 a, out _, out _, out _);
			Frame(train.Cars[next], out Vector3 b, out _, out _, out _);
			double gap = (b - a).Norm() - half - 0.5 * train.Cars[next].Length;
			return gap > LongestGap && gap < 2.0 * half ? half + 0.5 * gap : half;
		}
		private const double LongestGap = 1.2;

		// ---- trains whose cars are several "cars" each: a truck, the body, another truck (DESIGN §17.44) ----

		private static TrainBase looked;
		private static bool[] truck = new bool[0];
		private static double[] fronts, backs;
		private static bool hasTrucks;

		/// <summary>Are some of the train's cars only trucks? Six of the eight flat-panel trains tried are made so. You can't
		/// stand in those, and the bodies between them reach well past their own "length".</summary>
		internal static bool HasTrucks(TrainBase train)
		{
			if (train == looked && truck.Length == train.Cars.Length) return hasTrucks;
			looked = train;
			int n = train.Cars.Length;
			truck = new bool[n];
			fronts = new double[n];
			backs = new double[n];
			int[] height = new int[n]; // 0: nothing to see, 1: no higher than a truck, 2: a car
			for (int i = 0; i < n; i++)
			{
				if (!train.Cars[i].CarSections.TryGetValue(CarSectionType.Exterior, out CarSection body) || body.Groups == null) continue;
				foreach (ElementsGroup g in body.Groups)
				{
					if (g?.Elements == null || height[i] == 2) continue;
					foreach (AnimatedObject o in g.Elements)
					{
						if (o?.States == null || height[i] == 2) continue;
						foreach (ObjectState st in o.States)
						{
							if (st?.Prototype?.Mesh?.Vertices == null || height[i] == 2) continue;
							foreach (VertexTemplate v in st.Prototype.Mesh.Vertices)
							{
								height[i] = v.Coordinates.Y + st.Translation.Row3.Y > 2.0 ? 2 : 1;
								if (height[i] == 2) break;
							}
						}
					}
				}
			}
			bool bodies = Array.IndexOf(height, 2) >= 0;
			for (int i = 0; i < n; i++) truck[i] = bodies && height[i] == 1;
			hasTrucks = Array.IndexOf(truck, true) >= 0;
			return hasTrucks;
		}

		internal static bool Truck(TrainBase train, int car) => HasTrucks(train) && truck[car];

		/// <summary>The next car that way (-1: towards the front, 1: towards the back) that isn't only a truck, or -1.</summary>
		internal static int Next(TrainBase train, int car, int way)
		{
			for (int i = car + way; i >= 0 && i < train.Cars.Length; i += way)
			{
				if (!Truck(train, i)) return i;
			}
			return -1;
		}

		/// <summary>End, for those trains: as far as the body's side walls go, at most half-way to the next body. (Not as far as its
		/// models go: headlight beams are parts of the body too, and reach up to 47 m ahead of it.)</summary>
		private static double BodyEnd(TrainBase train, int car, bool front, double half)
		{
			if (fronts[car] == 0.0)
			{
				fronts[car] = backs[car] = half;
				if (!truck[car] && train.Cars[car].CarSections.TryGetValue(CarSectionType.Exterior, out CarSection body))
				{
					Place(train, car);
					List<AnimatedObject> parts = VrOneBody.Elements(body);
					const double bin = 0.1;
					const int middle = 300;
					double[] wall = new double[2 * middle]; // m² of side wall in every 10 cm of the car
					foreach (VrOneBody.Tri t in VrOneBody.Gather(train.Cars[car], body, new List<string>(), false))
					{
						// upright, by the car's edge, at a person's height
						if (Math.Abs(t.N.X) < 0.8 || Math.Abs(t.A.X + t.B.X + t.C.X) < 3.3) continue;
						if (Math.Max(t.A.Y, Math.Max(t.B.Y, t.C.Y)) < 1.3 || Math.Min(t.A.Y, Math.Min(t.B.Y, t.C.Y)) > 3.2) continue;
						Mesh mesh = parts[t.Element].States[t.State].Prototype.Mesh;
						MeshMaterial made = mesh.Materials[mesh.Faces[t.Face].Material];
						if (made.BlendMode == MeshMaterialBlendMode.Additive || made.Color.A < 128) continue; // light, or next to nothing
						double z0 = Math.Min(t.A.Z, Math.Min(t.B.Z, t.C.Z)), z1 = Math.Max(t.A.Z, Math.Max(t.B.Z, t.C.Z));
						int k0 = Math.Max(0, middle + (int)Math.Floor(z0 / bin)), k1 = Math.Min(2 * middle - 1, middle + (int)Math.Floor(z1 / bin));
						for (int k = k0; k <= k1; k++) wall[k] += t.Area / (k1 - k0 + 1);
					}
					// (half a metre with a square metre of it: a sticker or a sign isn't a wall)
					bool Wall(int k, int inwards)
					{
						double sum = 0.0;
						for (int n = 0; n < 5; n++) sum += k + n * inwards >= 0 && k + n * inwards < wall.Length ? wall[k + n * inwards] : 0.0;
						return wall[k] > 0.02 && sum >= 1.0;
					}
					int last = wall.Length - 1, first = 0;
					while (last > middle && !Wall(last, -1)) last--;
					while (first < middle && !Wall(first, 1)) first++;
					// (where there are walls, they say it, not the length the train's file gives: the R142A HQ's is 3.5 m longer than its
					// body, and there was floor to walk on ahead of its nose)
					if (last > middle) fronts[car] = (last + 1 - middle) * bin;
					if (first < middle) backs[car] = (middle - first) * bin;
				}
			}
			double reach = front ? fronts[car] : backs[car];
			int next = Next(train, car, front ? -1 : 1);
			if (next < 0) return reach;
			Frame(train.Cars[car], out Vector3 a, out _, out _, out _);
			Frame(train.Cars[next], out Vector3 b, out _, out _, out _);
			return Math.Min(reach, 0.5 * (b - a).Norm());
		}

		/// <summary>The view goes on from another car, at the same place in the world: the camera's own place is measured in that
		/// car from here on. On a curve the two don't point the same way: it keeps looking where it did (DESIGN §17.44).</summary>
		private static void HandOver(TrainBase t, LibRender2.Cameras.CameraProperties camera, int from, int to)
		{
			camera.Alignment.Position = ToCar(t.Cars[to], FromCar(t.Cars[from], AnchorOffset(t, from) + camera.Alignment.Position)) - AnchorOffset(t, to);
			Frame(t.Cars[from], out _, out Vector3 d, out _, out _);
			Frame(t.Cars[to], out _, out Vector3 nd, out _, out Vector3 ns);
			camera.Alignment.Yaw += Math.Atan2(Vector3.Dot(d, ns), Vector3.Dot(d, nd));
			t.CameraCar = to;
		}

		/// <summary>A map with nothing in it but the car's sides (if reading the models failed).</summary>
		private static Map Open(TrainBase train, int carIndex)
		{
			CarBase car = train.Cars[carIndex];
			Map m = new Map { FrontEnd = End(train, carIndex, true), BackEnd = End(train, carIndex, false), HalfWidth = 0.5 * (car.Width > 0.5 ? car.Width : 2.7), Floor = 1.1 };
			m.MinX = -m.HalfWidth - 0.2;
			m.MinZ = -m.BackEnd - 0.8;
			m.Nx = (int)Math.Ceiling(2 * (m.HalfWidth + 0.2) / Cell);
			m.Nz = (int)Math.Ceiling((m.FrontEnd + m.BackEnd + 1.6) / Cell);
			m.Cells = new byte[m.Nx * m.Nz];
			return m;
		}

		// ---- walking, sitting and standing ----

		/// <summary>Seated in the driver's seat (D13): the sticks don't walk. Standing: the left stick walks.</summary>
		internal static bool Seated = true;
		/// <summary>Standing eye height above the car floor at full player size (metres).</summary>
		internal static double StandingEyeHeight = 1.62;

		/// <summary>The point in a car the camera's offset is measured from (OpenBVE's camera anchor): the car's own
		/// driver position if it has a cab or passenger view, else the driver's car's.</summary>
		internal static Vector3 AnchorOffset(TrainBase t, int car) => t.Cars[car].HasInteriorView ? t.Cars[car].Driver : t.Cars[t.DriverCar].Driver;

		/// <summary>Sit down: back to the driver's car and its eye point. The caller re-centres the headset there.</summary>
		internal static void Sit(TrainBase t, LibRender2.Cameras.CameraProperties camera)
		{
			Seated = true;
			guessedFloorCar = -1;
			t.CameraCar = t.DriverCar;
			camera.Alignment.Position = VrFlatCab.Seat; // (zero, but where a flat picture wants the view elsewhere)
			camera.Alignment.Yaw = t.CurrentDirection == OpenBveApi.Routes.TrackDirection.Reverse ? Math.PI : 0.0; // as OpenBVE starts there
			camera.Alignment.Pitch = 0.0;
			camera.AlignmentDirection.Position = Vector3.Zero;
			camera.AlignmentSpeed.Position = Vector3.Zero;
			Program.FileSystem.AppendToLogFile("VR: sat down in the driver's seat.");
		}

		/// <summary>Stand up: walking on, and the view lifted so the head is at standing eye height over this car's floor
		/// (stand up for real first; the headset's own height changes still count from here).</summary>
		internal static void Stand(TrainBase t, LibRender2.Cameras.CameraProperties camera, Vector3 headWorld, double playerScale)
		{
			Seated = false;
			int ci = t.CameraCar;
			if (Truck(t, ci))
			{
				// the driver's "car" is only the truck under the cab: you stand on the floor of the body over it
				int body = VrRenderer.CarAt(t, headWorld);
				if (body != ci) HandOver(t, camera, ci, body);
				ci = body;
			}
			Start(t, ci); // the rest follow, one a frame (Update)
			// The floor height comes with the map; until it's there (a moment), use the usual subway floor height.
			Map m = MapOf(t, ci);
			Vector3 head = ToCar(t.Cars[ci], headWorld);
			guessedFloorCar = m == null ? ci : -1;
			double lift = (m != null ? m.Floor : GuessedFloor) + StandingEyeHeight * playerScale - head.Y;
			camera.Alignment.Position.Y += lift;
			Program.FileSystem.AppendToLogFile(string.Format(System.Globalization.CultureInfo.InvariantCulture,
				"VR: stood up in car {0} (view {1:+0.00;-0.00} m, eye {2:0.00} m over the floor).", ci, lift, StandingEyeHeight * playerScale));
			if (m != null) IntoCar(camera, m, head);
		}

		/// <summary>On some trains with a flat picture for a cab, the driver's eye is outside the car's body: the desktop draws no
		/// body there, so it never showed (the R142A HQ's is 1.4 m ahead of its front). Stood up, you're at the nearest place
		/// inside (DESIGN §17.44).</summary>
		private static void IntoCar(LibRender2.Cameras.CameraProperties camera, Map m, Vector3 head)
		{
			if (!VrFlatCab.Flat) return;
			int c = m.Index(head.X, head.Z);
			if (c >= 0 && m.Cells[c] != 3 || !m.Nearest(head.X, head.Z, 5.0, out double x, out double z)) return;
			camera.Alignment.Position.X += x - head.X;
			camera.Alignment.Position.Z += z - head.Z;
			Program.FileSystem.AppendToLogFile(string.Format(System.Globalization.CultureInfo.InvariantCulture,
				"VR: the driver's eye is outside the car's body here, so you stand {0:0.0} m from it, inside.", Math.Sqrt((x - head.X) * (x - head.X) + (z - head.Z) * (z - head.Z))));
		}

		private const double GuessedFloor = 1.1;
		private static int guessedFloorCar = -1;

		/// <summary>Stand at a spot in a car (the conductor's post, step 10b): x and z in the car's frame, facing `yaw`
		/// (radians from the car's forward, + towards its x side), the eye at standing height over its floor. The caller
		/// re-centres the headset there.</summary>
		internal static void StandAt(TrainBase t, LibRender2.Cameras.CameraProperties camera, int car, double x, double z, double yaw, double playerScale)
		{
			Seated = false;
			Start(t, car);
			Map m = MapOf(t, car);
			guessedFloorCar = m == null ? car : -1;
			double eye = (m != null ? m.Floor : GuessedFloor) + StandingEyeHeight * playerScale;
			t.CameraCar = car;
			camera.Alignment.Position = new Vector3(x, eye, z) - AnchorOffset(t, car);
			camera.Alignment.Yaw = yaw;
			camera.Alignment.Pitch = 0.0;
			camera.AlignmentDirection.Position = Vector3.Zero;
			camera.AlignmentSpeed.Position = Vector3.Zero;
			Program.FileSystem.AppendToLogFile(string.Format(System.Globalization.CultureInfo.InvariantCulture,
				"VR: standing at the post in car {0} (x {1:0.00}, z {2:0.00}, facing {3:0} degrees){4}.", car, x, z, yaw * 180.0 / Math.PI,
				m == null ? "" : m.Free(x, z) ? "" : " - the walk map has that spot blocked"));
		}

		/// <summary>Every frame while standing: once the map of the car you stood up in is there, puts the view at the right
		/// height over its floor (standing used a guess until then).</summary>
		internal static void Update(TrainBase t, LibRender2.Cameras.CameraProperties camera, Vector3 headWorld)
		{
			if (Seated) return;
			// Read one more car's models a frame, nearest first, so no frame pays for them all.
			if (maps != null && mapsTrain == t && maps.Length == t.Cars.Length) // (coupling or uncoupling changes the train's length)
			{
				for (int r = 1; r < t.Cars.Length; r++)
				{
					int a = t.CameraCar - r, b = t.CameraCar + r;
					if (a >= 0 && maps[a] == null && !Truck(t, a)) { Start(t, a); break; }
					if (b < t.Cars.Length && maps[b] == null && !Truck(t, b)) { Start(t, b); break; }
				}
			}
			if (guessedFloorCar < 0 || guessedFloorCar >= t.Cars.Length) return;
			Map m = MapOf(t, guessedFloorCar);
			if (m == null) return;
			camera.Alignment.Position.Y += m.Floor - GuessedFloor;
			Program.FileSystem.AppendToLogFile(string.Format(System.Globalization.CultureInfo.InvariantCulture,
				"VR: car {0}'s floor is at {1:0.00} m; standing view moved {2:+0.00;-0.00} m.", guessedFloorCar, m.Floor, m.Floor - GuessedFloor));
			if (guessedFloorCar == t.CameraCar) IntoCar(camera, m, ToCar(t.Cars[guessedFloorCar], headWorld));
			guessedFloorCar = -1;
		}

		/// <summary>Walks with the stick (x = right, y = forward, -1..1) relative to where the head faces, at the given speed
		/// (m/s). The body stays out of seats, walls and poles (sliding along them), and goes through the end doors into the
		/// next car. Real steps in the play space aren't stopped.</summary>
		internal static void Walk(TrainBase t, LibRender2.Cameras.CameraProperties camera, Vector3 headWorld, Vector3 headForwardWorld,
			double sx, double sy, double speed, double dt)
		{
			if (Seated || sx == 0.0 && sy == 0.0)
			{
				return;
			}
			int ci = t.CameraCar;
			CarBase car = t.Cars[ci];
			Map m = MapOf(t, ci);
			if (m == null)
			{
				return; // still being worked out (only just stood up)
			}
			Frame(car, out _, out Vector3 d, out Vector3 u, out Vector3 side);
			Vector3 head = ToCar(car, headWorld);
			double fx = Vector3.Dot(headForwardWorld, side), fz = Vector3.Dot(headForwardWorld, d);
			double fl = Math.Sqrt(fx * fx + fz * fz);
			if (fl < 1e-6)
			{
				fx = 0; fz = 1;
			}
			else
			{
				fx /= fl; fz /= fl;
			}
			double step = Math.Min(dt, 0.1) * speed;
			double mx = (fx * sy + fz * sx) * step, mz = (fz * sy - fx * sx) * step;
			Around(m, head.X, head.Z, ref mx, ref mz, ref lastTurn);
			camera.Alignment.Position.X += mx;
			camera.Alignment.Position.Z += mz;
			// Into the next car through the end door.
			// Hand over in the middle of the gap between the cars: once you're further past this car's end than you are
			// short of the next car's end (plus 5 cm, so it doesn't flip back and forth).
			Vector3 moved = FromCar(car, new Vector3(head.X + mx, head.Y, head.Z + mz));
			int next = -1, ahead = Next(t, ci, -1), behind = Next(t, ci, 1);
			if (head.Z + mz > m.FrontEnd && ahead >= 0)
			{
				double past = head.Z + mz - m.FrontEnd;
				double shortOf = -End(t, ahead, false) - ToCar(t.Cars[ahead], moved).Z;
				if (past > shortOf + 0.05) next = ahead;
			}
			else if (head.Z + mz < -m.BackEnd && behind >= 0)
			{
				double past = -m.BackEnd - (head.Z + mz);
				double shortOf = ToCar(t.Cars[behind], moved).Z - End(t, behind, true);
				if (past > shortOf + 0.05) next = behind;
			}
			if (next >= 0)
			{
				double overFloor = AnchorOffset(t, ci).Y + camera.Alignment.Position.Y - m.Floor;
				HandOver(t, camera, ci, next);
				Map to = MapOf(t, next);
				if (to != null) camera.Alignment.Position.Y = to.Floor + overFloor - AnchorOffset(t, next).Y; // on the next car's floor
				Program.FileSystem.AppendToLogFile("VR: walked into car " + next + ".");
			}
		}

		private static readonly double[] SideSteps = { 0.6, -0.6, 1.1, -1.1, 1.45, -1.45 };

		/// <summary>Stay in free space; slide along what's in the way. Standing somewhere blocked (the driver's seat is at the
		/// console), any move is allowed until the body is clear. turn: which way round the last thing you're going.</summary>
		private static void Around(Map m, double x, double z, ref double mx, ref double mz, ref double turn)
		{
			if (!m.Free(x, z))
			{
				// ... but not out of the car: only back in from there. (Seats along a wall, and the panels by the doors, are
				// "blocked"; from one of those the stick walked you out through the train's side: DESIGN §17.44.)
				int into = m.Index(x + mx, z + mz);
				if (into < 0 || m.Cells[into] == 3)
				{
					if (Math.Abs(x + mx) >= Math.Abs(x)) mx = 0.0;
					if (Math.Abs(z + mz) >= Math.Abs(z)) mz = 0.0;
				}
				return;
			}
			if (Clear(m, x, z, mx, mz)) return;
			// Step round it: the same step turned a little to either side (round a pole or a seat's corner).
			// Try the side you're already on first, so you don't swap sides at a pole every frame.
			double prefer = turn != 0.0 ? Math.Sign(turn) : 1.0;
			turn = 0.0;
			foreach (double t0 in SideSteps)
			{
				double t = t0 * prefer;
				double c = Math.Cos(t), sn = Math.Sin(t);
				double tx = mx * c + mz * sn, tz = -mx * sn + mz * c;
				if (!Clear(m, x, z, tx, tz)) continue;
				mx = tx;
				mz = tz;
				turn = t;
				return;
			}
			// Straight sideways, when that opens the way within 24 cm. Every turn above still leans forward, so a short step (a
			// gentle push, or a high frame rate) could stop dead at the edge of a pole (DESIGN §17.42). Along a flat wall it
			// opens nothing, and you stay where you are.
			double step = Math.Sqrt(mx * mx + mz * mz);
			for (int way = 0; way < 2 && step > 1e-9; way++)
			{
				double s = way == 0 ? prefer : -prefer, ux = mz / step * s, uz = -mx / step * s;
				for (int n = 1; n <= 6; n++)
				{
					double px = x + ux * n * Cell, pz = z + uz * n * Cell;
					if (!m.Free(px, pz)) break;
					if (!Clear(m, px, pz, mx, mz)) continue;
					mx = ux * step;
					mz = uz * step;
					turn = s * Math.PI / 2.0;
					return;
				}
			}
			// ... or slide along it (a wall).
			if (m.Free(x + mx, z)) mz = 0;
			else if (m.Free(x, z + mz)) mx = 0;
			else mx = mz = 0;
		}

		/// <summary>Self-test: walks straight back through the car from (x, z), this far a step. How far it gets.</summary>
		internal static double WalkBack(Map m, double x, double z, double to, double step)
		{
			double turn = 0.0;
			for (int n = (int)(1.5 * (z - to) / step); n > 0 && z > to; n--)
			{
				double mx = 0.0, mz = -step;
				Around(m, x, z, ref mx, ref mz, ref turn);
				x += mx;
				z += mz;
			}
			return z;
		}

		/// <summary>Self-test: from places all over a car, also those on a seat or against a wall, the stick pushed each of eight
		/// ways this far. How many walks, and where the first ones left the car through its side ("": none did).</summary>
		internal static int StaysIn(TrainBase train, int car, double metres, double step, out string where)
		{
			Map m = Wait(train, car);
			bool ahead = Next(train, car, -1) >= 0, behind = Next(train, car, 1) >= 0;
			int walks = 0, left = 0;
			where = "";
			for (int c = 0; c < m.Cells.Length; c++)
			{
				int i = c % m.Nx, k = c / m.Nx;
				if (i % 3 != 0 || k % 5 != 0 || m.Cells[c] == 3) continue;
				double x0 = m.MinX + (i + 0.5) * Cell, z0 = m.MinZ + (k + 0.5) * Cell;
				for (int way = 0; way < 8; way++)
				{
					double x = x0, z = z0, turn = 0.0;
					walks++;
					for (double gone = 0.0; gone < metres; gone += step)
					{
						double mx = step * Math.Sin(way * Math.PI / 4.0), mz = step * Math.Cos(way * Math.PI / 4.0);
						Around(m, x, z, ref mx, ref mz, ref turn);
						x += mx;
						z += mz;
						if (ahead && z > m.FrontEnd || behind && z < -m.BackEnd) break; // on into the next car
						int at = m.Index(x, z);
						if (at >= 0 && m.Cells[at] != 3) continue;
						if (left++ < 3) where += string.Format(System.Globalization.CultureInfo.InvariantCulture, " from {0:0.00}, {1:0.00} to {2:0.00}, {3:0.00}", x0, z0, x, z);
						break;
					}
				}
			}
			if (left > 3) where += " and " + (left - 3) + " more";
			return walks;
		}

		/// <summary>Is the step free, and a little way beyond it (so a step round an obstacle doesn't walk into its edge)?</summary>
		private static double lastTurn;

		private static bool Clear(Map m, double x, double z, double mx, double mz)
		{
			double len = Math.Sqrt(mx * mx + mz * mz);
			if (len < 1e-9) return true;
			double ax = mx / len * 0.08, az = mz / len * 0.08;
			return m.Free(x + mx, z + mz) && m.Free(x + mx + ax, z + mz + az);
		}

		// ---- the car's frame ----

		/// <summary>The car's frame, as the train's objects use it: the middle between the axles, its direction (front axle
		/// minus rear), up and side (up cross direction).</summary>
		internal static void Frame(CarBase car, out Vector3 centre, out Vector3 direction, out Vector3 up, out Vector3 side)
		{
			direction = car.FrontAxle.Follower.WorldPosition - car.RearAxle.Follower.WorldPosition;
			direction = direction.NormSquared() > 1e-9 ? Vector3.Normalize(direction) : new Vector3(0, 0, 1);
			up = new Vector3(car.Up);
			side = Vector3.Cross(up, direction);
			centre = 0.5 * (car.FrontAxle.Follower.WorldPosition + car.RearAxle.Follower.WorldPosition);
		}

		internal static Vector3 ToCar(CarBase car, Vector3 world)
		{
			Frame(car, out Vector3 c, out Vector3 d, out Vector3 u, out Vector3 s);
			Vector3 r = world - c;
			return new Vector3(Vector3.Dot(r, s), Vector3.Dot(r, u), Vector3.Dot(r, d));
		}

		internal static Vector3 FromCar(CarBase car, Vector3 local)
		{
			Frame(car, out Vector3 c, out Vector3 d, out Vector3 u, out Vector3 s);
			return c + s * local.X + u * local.Y + d * local.Z;
		}

		/// <summary>Self-test: can you walk from near (x0, z0) (the nearest free spot within `near` metres) to that end of the
		/// car (sign: 1 the front, -1 the back)? False with why.</summary>
		internal static bool Reaches(Map m, double x0, double z0, double near, int sign, out string why)
		{
			int start = m.Nearest(x0, z0, near, out double sx, out double sz) ? m.Index(sx, sz) : -1;
			if (start < 0) { why = "nowhere to stand within " + near.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " m"; return false; }
			bool[] seen = new bool[m.Cells.Length];
			Queue<int> todo = new Queue<int>();
			seen[start] = true;
			todo.Enqueue(start);
			double furthest = double.MinValue, goal = (sign > 0 ? m.FrontEnd : m.BackEnd) - 1.0;
			while (todo.Count > 0)
			{
				int c = todo.Dequeue(), i = c % m.Nx, k = c / m.Nx;
				furthest = Math.Max(furthest, sign * (m.MinZ + (k + 0.5) * Cell));
				if (furthest >= goal) { why = ""; return true; }
				if (i > 0 && !seen[c - 1] && m.Cells[c - 1] == 0) { seen[c - 1] = true; todo.Enqueue(c - 1); }
				if (i < m.Nx - 1 && !seen[c + 1] && m.Cells[c + 1] == 0) { seen[c + 1] = true; todo.Enqueue(c + 1); }
				if (k > 0 && !seen[c - m.Nx] && m.Cells[c - m.Nx] == 0) { seen[c - m.Nx] = true; todo.Enqueue(c - m.Nx); }
				if (k < m.Nz - 1 && !seen[c + m.Nx] && m.Cells[c + m.Nx] == 0) { seen[c + m.Nx] = true; todo.Enqueue(c + m.Nx); }
			}
			why = "only as far as z " + (sign * furthest).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
			return false;
		}

		// ---- building a map ----

		/// <summary>Game thread: the car's triangles, in its own frame.</summary>
		private static Map Begin(TrainBase train, int carIndex, out List<Vector3> tris, out System.Diagnostics.Stopwatch clock)
		{
			CarBase car = train.Cars[carIndex];
			clock = System.Diagnostics.Stopwatch.StartNew();
			Place(train, carIndex);
			Map m = Open(train, carIndex);
			tris = new List<Vector3>();
			Frame(car, out Vector3 c, out Vector3 d, out Vector3 u, out Vector3 s);
			if (car.CarSections.TryGetValue(CarSectionType.Exterior, out CarSection exterior)) Collect(exterior, c, d, u, s, tris);
			// (a flat picture for a cab, hanging 1 m in front of the driver's eye, is nothing to walk into)
			if (!VrFlatCab.Flat && car.CarSections.TryGetValue(CarSectionType.Interior, out CarSection interior)) Collect(interior, c, d, u, s, tris);
			m.Triangles = tris.Count / 3;
			m.ReadMilliseconds = clock.ElapsedMilliseconds;
			return m;
		}

		/// <summary>Puts all of a car's models where the car is now. A car you're not near isn't moved, or without its seats
		/// and small parts (CarBase.VrNearCar), so its models can be where it was a while ago: read like that, its walls
		/// and seats came out in the wrong place or not at all (DESIGN §17.42). The next frame shows it as before.</summary>
		internal static void Place(TrainBase train, int carIndex)
		{
			bool visible = CarBase.VrTrainVisible;
			int near = CarBase.VrNearCar;
			try
			{
				CarBase.VrTrainVisible = true;
				CarBase.VrNearCar = carIndex;
				VrOneBody.Upright(train.Cars[carIndex]);
				train.Cars[carIndex].UpdateObjects(0.0, true, false);
			}
			finally
			{
				CarBase.VrTrainVisible = visible;
				CarBase.VrNearCar = near;
			}
		}

		/// <summary>The share of the floor inside the car you can stand on (self-test).</summary>
		internal static double FreeShare(Map m)
		{
			int free = 0, inside = 0;
			foreach (byte b in m.Cells)
			{
				if (b == 3) continue;
				inside++;
				if (b == 0) free++;
			}
			return inside == 0 ? 1.0 : (double)free / inside;
		}

		/// <summary>The floor's height, from the flat faces' heights and areas: the highest of the big levels (big: at least half
		/// as big as the biggest). The biggest alone isn't always it: the R211A's fifth car has no shadows drawn on its floor,
		/// as its others do, and the shell's underside, 16 cm lower, came out bigger (DESIGN §17.42). A level is what lies
		/// within 2 cm steps next to each other: the R62a's floor sits on the edge between two, rounding shared it out between
		/// them, and now and then the underside won again (§17.43). 1.1 if there is none.</summary>
		internal static double FloorOf(List<(double Y, double Area)> flat)
		{
			const double step = 0.02;
			Dictionary<int, (double Area, double Moment)> steps = new Dictionary<int, (double Area, double Moment)>();
			foreach ((double y, double a) in flat)
			{
				int bin = (int)Math.Round(y / step);
				steps.TryGetValue(bin, out var had);
				steps[bin] = (had.Area + a, had.Moment + a * y);
			}
			(double Area, double Moment) Level(int bin)
			{
				double a = 0.0, m = 0.0;
				for (int k = bin - 1; k <= bin + 1; k++)
				{
					if (!steps.TryGetValue(k, out var s)) continue;
					a += s.Area;
					m += s.Moment;
				}
				return (a, m);
			}
			double best = 0.0;
			foreach (int bin in steps.Keys) best = Math.Max(best, Level(bin).Area);
			int top = int.MinValue;
			foreach (int bin in steps.Keys)
			{
				if (bin > top && Level(bin).Area >= 0.5 * best) top = bin;
			}
			if (top == int.MinValue || best <= 0.0) return 1.1;
			var floor = Level(top);
			return floor.Moment / floor.Area;
		}

		/// <summary>Background: the floor, what blocks, the doors and the body's radius.</summary>
		private static Map Finish(Map m, List<Vector3> tris, int carIndex, bool carAhead, bool carBehind, System.Diagnostics.Stopwatch clock)
		{

			// The floor: among the flat faces inside the body, between 0.5 and 2 m above the rail.
			List<(double Y, double Area)> flat = new List<(double Y, double Area)>();
			for (int i = 0; i < tris.Count; i += 3)
			{
				Vector3 a = tris[i], b = tris[i + 1], e = tris[i + 2];
				Vector3 n = Vector3.Cross(b - a, e - a);
				double len = n.Norm();
				if (len < 1e-9 || Math.Abs(n.Y) < 0.95 * len) continue;
				double y = (a.Y + b.Y + e.Y) / 3;
				if (y < 0.5 || y > 2.0) continue;
				// as much of it as lies in the car (its bounds' share): asking for one corner alone left out a floor whose first corner
				// is a hair outside the walls, and the next level down was it (three trains, up to 40 cm; DESIGN §17.44)
				double x0 = Math.Min(a.X, Math.Min(b.X, e.X)), x1 = Math.Max(a.X, Math.Max(b.X, e.X)), z0 = Math.Min(a.Z, Math.Min(b.Z, e.Z)), z1 = Math.Max(a.Z, Math.Max(b.Z, e.Z));
				double across = Math.Min(x1, m.HalfWidth) - Math.Max(x0, -m.HalfWidth), along = Math.Min(z1, m.FrontEnd) - Math.Max(z0, -m.BackEnd);
				if (across <= 0.0 || along <= 0.0) continue;
				flat.Add((y, 0.5 * len * across / (x1 - x0) * along / (z1 - z0)));
			}
			m.Floor = FloorOf(flat);

			// Mark everything between knee and head height.
			double lo = m.Floor + KneeHeight, hi = m.Floor + HeadHeight, step = Cell * 0.7;
			for (int i = 0; i < tris.Count; i += 3)
			{
				Vector3 a = tris[i], b = tris[i + 1], e = tris[i + 2];
				if (Math.Max(a.Y, Math.Max(b.Y, e.Y)) < lo || Math.Min(a.Y, Math.Min(b.Y, e.Y)) > hi) continue;
				double longest = Math.Max((b - a).Norm(), Math.Max((e - a).Norm(), (e - b).Norm()));
				int n = Math.Max(1, (int)Math.Ceiling(longest / step));
				for (int p = 0; p <= n; p++)
				{
					for (int q = 0; q <= n - p; q++)
					{
						double fp = (double)p / n, fq = (double)q / n;
						double y = a.Y + (b.Y - a.Y) * fp + (e.Y - a.Y) * fq;
						if (y < lo || y > hi) continue;
						int cell = m.Index(a.X + (b.X - a.X) * fp + (e.X - a.X) * fq, a.Z + (b.Z - a.Z) * fp + (e.Z - a.Z) * fq);
						if (cell >= 0) m.Cells[cell] = 1;
					}
				}
			}

			// Doors on the centre line (the cab door, the end doors) are closed in the models: a thin wall with room on both
			// sides, within a door's width of the centre line, is a door you can go through. The wall can be two skins with a
			// space between them (the R142 Jerome set's cab: its door stayed shut, and the way out went through the wall beside
			// it; DESIGN §17.44).
			int maxWall = (int)Math.Ceiling(0.16 / Cell), maxHollow = (int)Math.Ceiling(0.28 / Cell), room = (int)Math.Ceiling(0.30 / Cell);
			for (int i = 0; i < m.Nx; i++)
			{
				double x = m.MinX + (i + 0.5) * Cell;
				if (Math.Abs(x) > DoorHalfWidth) continue;
				for (int k = room; k < m.Nz - room; k++)
				{
					if (m.Cells[k * m.Nx + i] != 1 || m.Cells[(k - 1) * m.Nx + i] != 0) continue;
					int end = k, solid = 0;
					for (int j = k; j < m.Nz && j - k < maxHollow; j++)
					{
						if (m.Cells[j * m.Nx + i] != 1) continue;
						solid++;
						end = j + 1;
					}
					if (solid > maxWall || end + room > m.Nz) continue;
					bool before = true, after = true;
					for (int j = 1; j <= room; j++)
					{
						before &= m.Cells[(k - j) * m.Nx + i] == 0;
						after &= m.Cells[(end - 1 + j) * m.Nx + i] == 0;
					}
					if (!before || !after) continue;
					// A door, not a pole: the wall carries on past the doorway on both sides.
					int slant = (int)Math.Ceiling(0.12 / Cell);
					if (!WallAt(m, -DoorHalfWidth - 0.3, -DoorHalfWidth, k - 1 - slant, end + slant) || !WallAt(m, DoorHalfWidth, DoorHalfWidth + 0.3, k - 1 - slant, end + slant)) continue;
					for (int j = k; j < end; j++) m.Cells[j * m.Nx + i] = 0;
					m.Doors++;
				}
			}

			// Outside the car: past the side walls, and past the ends except through the gangway to a neighbouring car.
			for (int k = 0; k < m.Nz; k++)
			{
				double z = m.MinZ + (k + 0.5) * Cell;
				for (int i = 0; i < m.Nx; i++)
				{
					double x = m.MinX + (i + 0.5) * Cell;
					bool outside = Math.Abs(x) > m.HalfWidth;
					if (z > m.FrontEnd) outside |= !carAhead || Math.Abs(x) > GangwayHalfWidth;
					if (z < -m.BackEnd) outside |= !carBehind || Math.Abs(x) > GangwayHalfWidth;
					if (outside) m.Cells[k * m.Nx + i] = 3;
				}
			}

			// Grow everything by the body's radius.
			int r = (int)Math.Ceiling(BodyRadius / Cell);
			byte[] grown = (byte[])m.Cells.Clone();
			for (int k = 0; k < m.Nz; k++)
			{
				for (int i = 0; i < m.Nx; i++)
				{
					if (m.Cells[k * m.Nx + i] == 0) continue;
					for (int dk = -r; dk <= r; dk++)
					{
						for (int di = -r; di <= r; di++)
						{
							if (di * di + dk * dk > r * r) continue;
							int ii = i + di, kk = k + dk;
							if (ii < 0 || kk < 0 || ii >= m.Nx || kk >= m.Nz) continue;
							int cc = kk * m.Nx + ii;
							if (grown[cc] == 0) grown[cc] = 2;
						}
					}
				}
			}
			m.Cells = grown;
			CloseOrOpen(m);
			int free = 0;
			foreach (byte b in m.Cells) if (b == 0) free++;
			logLines.Enqueue(string.Format(System.Globalization.CultureInfo.InvariantCulture,
				"VR: walk map for car {0}: {1} triangles, floor {2:0.00} m, {3:0.0} m² free to stand in, {4} door columns opened, {7} closed cab(s) given a doorway, {8} sliver(s) blocked{9} ({5} ms on the game thread, {6} ms in all).",
				carIndex, m.Triangles, m.Floor, free * Cell * Cell, m.Doors, m.ReadMilliseconds, clock.ElapsedMilliseconds,
				m.Booths, m.Slivers, m.Shut > 0 ? ", " + m.Shut + " part(s) closed off" : ""));
			return m;
		}

		/// <summary>No free floor is cut off from the rest of the car (DESIGN §17.42). A walk starts in free space or, from a
		/// blocked spot (the driver's seat), goes anywhere until it's clear: a sliver of free floor inside a closed cab held
		/// you there. Too small to stand in, it's blocked too; a cab big enough gets a doorway through its thinnest wall.</summary>
		private static void CloseOrOpen(Map m)
		{
			int[] part = new int[m.Cells.Length]; // 0: not seen (or not free), else the part's number
			List<List<int>> parts = new List<List<int>>();
			for (int s = 0; s < m.Cells.Length; s++)
			{
				if (m.Cells[s] != 0 || part[s] != 0) continue;
				List<int> cells = new List<int> { s };
				parts.Add(cells);
				part[s] = parts.Count;
				for (int n = 0; n < cells.Count; n++)
				{
					int c = cells[n], i = c % m.Nx;
					void Next(int o)
					{
						if (o < 0 || o >= m.Cells.Length || m.Cells[o] != 0 || part[o] != 0) return;
						part[o] = parts.Count;
						cells.Add(o);
					}
					if (i > 0) Next(c - 1);
					if (i < m.Nx - 1) Next(c + 1);
					Next(c - m.Nx);
					Next(c + m.Nx);
				}
			}
			if (parts.Count < 2) return;
			parts.Sort((a, b) => b.Count.CompareTo(a.Count));
			int main = part[parts[0][0]], tooSmall = (int)(0.15 / (Cell * Cell)), half = (int)((DoorHalfWidth - BodyRadius) / Cell);
			foreach (List<int> cells in parts)
			{
				int id = part[cells[0]];
				if (id == main) continue;
				if (cells.Count < tooSmall)
				{
					foreach (int c in cells) { m.Cells[c] = 2; part[c] = 0; }
					m.Slivers++;
					continue;
				}
				// the shortest way straight across, on every row and column, to the rest of the car: through a wall up to 30 cm
				// thick, or 60 cm for the gangway past the car's end (the R211A's cab ends bulge)
				bool gangway = cells.Exists(c => { double z = m.MinZ + (c / m.Nx + 0.5) * Cell; return z > m.FrontEnd || z < -m.BackEnd; });
				int reach = (int)Math.Ceiling((2.0 * BodyRadius + (gangway ? 0.60 : 0.30)) / Cell);
				int bestGap = int.MaxValue, bestDir = 0;
				var gaps = new Dictionary<int, int>[4]; // direction: row or column -> how far across
				var from = new Dictionary<int, int>[4];
				int[] di = { 1, -1, 0, 0 }, dk = { 0, 0, 1, -1 };
				for (int d = 0; d < 4; d++)
				{
					gaps[d] = new Dictionary<int, int>();
					from[d] = new Dictionary<int, int>();
					foreach (int c in cells)
					{
						int i = c % m.Nx, k = c / m.Nx, line = d < 2 ? k : i;
						for (int g = 1; g <= reach; g++)
						{
							int ii = i + di[d] * g, kk = k + dk[d] * g;
							if (ii < 0 || kk < 0 || ii >= m.Nx || kk >= m.Nz) break;
							int o = kk * m.Nx + ii;
							if (m.Cells[o] == 3 || part[o] == id) break;
							if (part[o] != main) continue;
							if (!gaps[d].TryGetValue(line, out int was) || g < was) { gaps[d][line] = g; from[d][line] = c; }
							if (g < bestGap) { bestGap = g; bestDir = d; }
							break;
						}
					}
				}
				if (bestGap == int.MaxValue) { m.Shut++; continue; }
				// a cab right across the car has its door in the middle, whatever part of the wall is thinnest
				for (int d = 2; d < 4; d++)
				{
					var centre = gaps[d].Where(g => Math.Abs(m.MinX + (g.Key + 0.5) * Cell) <= DoorHalfWidth).ToDictionary(g => g.Key, g => g.Value);
					if (centre.Count < half) continue;
					gaps[d] = centre;
					bestDir = d;
					bestGap = centre.Values.Min();
					break;
				}
				// a doorway in the middle of the longest stretch about that thin
				int start = 0, length = 0;
				foreach (int line in gaps[bestDir].Keys)
				{
					if (gaps[bestDir].TryGetValue(line - 1, out int prev) && prev <= bestGap + 2) continue;
					int n = 0;
					while (gaps[bestDir].TryGetValue(line + n, out int g) && g <= bestGap + 2) n++;
					if (n > length) { start = line; length = n; }
				}
				int middle = start + length / 2;
				for (int line = Math.Max(start, middle - half); line <= Math.Min(start + length - 1, middle + half); line++)
				{
					int c = from[bestDir][line], g = gaps[bestDir][line];
					for (int j = 1; j < g; j++)
					{
						int o = c + j * (di[bestDir] + dk[bestDir] * m.Nx);
						m.Cells[o] = 0;
						part[o] = main;
					}
				}
				foreach (int c in cells) part[c] = main;
				m.Booths++;
			}
		}

		/// <summary>Is something there between x0 and x1, anywhere between rows k0 and k1 (inclusive)?</summary>
		private static bool WallAt(Map m, double x0, double x1, int k0, int k1)
		{
			int i0 = Math.Max(0, (int)Math.Floor((x0 - m.MinX) / Cell)), i1 = Math.Min(m.Nx - 1, (int)Math.Floor((x1 - m.MinX) / Cell));
			for (int k = Math.Max(0, k0); k <= Math.Min(m.Nz - 1, k1); k++)
			{
				for (int i = i0; i <= i1; i++)
				{
					if (m.Cells[k * m.Nx + i] == 1) return true;
				}
			}
			return false;
		}

		private static void Collect(CarSection section, Vector3 c, Vector3 d, Vector3 u, Vector3 s, List<Vector3> tris)
		{
			if (section.Groups == null || section.Groups.Length == 0) return;
			int add = section.CurrentAdditionalGroup + 1;
			for (int g = 0; g < section.Groups.Length; g++)
			{
				if (g != 0 && g != add) continue;
				AnimatedObject[] elements = section.Groups[g]?.Elements;
				if (elements == null) continue;
				foreach (AnimatedObject o in elements)
				{
					ObjectState state = o?.internalObject;
					StaticObject proto = state?.Prototype;
					if (proto?.Mesh?.Vertices == null || proto.Mesh.Faces == null || VrCabKit.Carried(o)) continue;
					Matrix4D m = state.Rotate * state.Translation;
					VertexTemplate[] v = proto.Mesh.Vertices;
					Vector3[] local = new Vector3[v.Length];
					for (int i = 0; i < v.Length; i++)
					{
						Vector3 w = VrCabTouch.ModelToWorld(m, v[i].Coordinates) - c;
						local[i] = new Vector3(Vector3.Dot(w, s), Vector3.Dot(w, u), Vector3.Dot(w, d));
					}
					foreach (MeshFace f in proto.Mesh.Faces)
					{
						AddFace(f, local, tris);
					}
				}
			}
		}

		private static void AddFace(MeshFace f, Vector3[] v, List<Vector3> tris)
		{
			MeshFaceVertex[] fv = f.Vertices;
			if (fv == null || fv.Length < 3) return;
			void Tri(int a, int b, int e)
			{
				if (fv[a].Index >= v.Length || fv[b].Index >= v.Length || fv[e].Index >= v.Length) return;
				if (fv[a].Index == fv[b].Index && fv[a].Index == fv[e].Index) return; // folded to nothing (VrCabLift): not there
				tris.Add(v[fv[a].Index]); tris.Add(v[fv[b].Index]); tris.Add(v[fv[e].Index]);
			}
			switch (f.Flags & FaceFlags.FaceTypeMask)
			{
				case FaceFlags.Triangles:
					for (int i = 0; i + 2 < fv.Length; i += 3) Tri(i, i + 1, i + 2);
					break;
				case FaceFlags.TriangleStrip:
					for (int i = 0; i + 2 < fv.Length; i++) Tri(i, i + 1, i + 2);
					break;
				case FaceFlags.Quads:
					for (int i = 0; i + 3 < fv.Length; i += 4) { Tri(i, i + 1, i + 2); Tri(i, i + 2, i + 3); }
					break;
				case FaceFlags.QuadStrip:
					for (int i = 0; i + 3 < fv.Length; i += 2) { Tri(i, i + 1, i + 3); Tri(i, i + 3, i + 2); }
					break;
				default:
					for (int i = 1; i + 1 < fv.Length; i++) Tri(0, i, i + 1);
					break;
			}
		}

		/// <summary>Self-test: saves a car's walk map as a picture (white = free, black = something there, grey = too close,
		/// dark red = outside the car; the front of the car at the top).</summary>
		internal static void SaveMap(Map m, string file, Vector3? mark = null)
		{
			int scale = 3;
			using (var bitmap = new System.Drawing.Bitmap(m.Nx * scale, m.Nz * scale))
			{
				for (int k = 0; k < m.Nz; k++)
				{
					for (int i = 0; i < m.Nx; i++)
					{
						byte b = m.Cells[k * m.Nx + i];
						System.Drawing.Color col = b == 0 ? System.Drawing.Color.White : b == 1 ? System.Drawing.Color.Black : b == 2 ? System.Drawing.Color.Silver : System.Drawing.Color.DarkRed;
						for (int py = 0; py < scale; py++)
						for (int px = 0; px < scale; px++)
							bitmap.SetPixel(i * scale + px, (m.Nz - 1 - k) * scale + py, col);
					}
				}
				if (mark != null)
				{
					int c = m.Index(mark.Value.X, mark.Value.Z);
					if (c >= 0)
					{
						int i = c % m.Nx, k = c / m.Nx;
						for (int py = -4; py <= 4; py++)
						for (int px = -4; px <= 4; px++)
						{
							int x = i * scale + px, y = (m.Nz - 1 - k) * scale + py;
							if (x >= 0 && y >= 0 && x < bitmap.Width && y < bitmap.Height) bitmap.SetPixel(x, y, System.Drawing.Color.Blue);
						}
					}
				}
				bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
			}
		}
	}
}
