// OpenBVE VR: walking through the train (step 8, DESIGN §10, D5, D13, D17).
//
// Each car gets a walk map: a 4 cm grid over its floor plan, in the car's own frame (x across to the right, z along the car
// towards the front, origin at the middle between the axles). A cell is blocked where the car's own models (its body,
// which holds the passenger interior, and on the driver's car the 3D cab) have anything between knee and head height
// above the floor: seats, partitions, poles, walls. Then every blocked cell is grown by the body's radius, so the map
// says where the middle of the body may be. Nothing in the train's files changes; the map is read from what's loaded.
using System;
using System.Collections.Generic;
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
				Map m = Begin(train, car, out List<Vector3> tris, out System.Diagnostics.Stopwatch clock);
				bool carAhead = car > 0, carBehind = car < train.Cars.Length - 1;
				maps[car] = System.Threading.Tasks.Task.Run(() => Finish(m, tris, car, carAhead, carBehind, clock));
			}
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
		/// 2.8 m apart), so where the gap to the next car is longer than any real one, half the gap belongs to each car.</summary>
		internal static double End(TrainBase train, int car, bool front)
		{
			double half = 0.5 * train.Cars[car].Length;
			int next = front ? car - 1 : car + 1;
			if (next < 0 || next >= train.Cars.Length) return half;
			Frame(train.Cars[car], out Vector3 a, out _, out _, out _);
			Frame(train.Cars[next], out Vector3 b, out _, out _, out _);
			double gap = (b - a).Norm() - half - 0.5 * train.Cars[next].Length;
			return gap > LongestGap && gap < 2.0 * half ? half + 0.5 * gap : half;
		}
		private const double LongestGap = 1.2;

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
			camera.Alignment.Position = Vector3.Zero;
			camera.Alignment.Yaw = 0.0;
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
			Start(t, ci); // the rest follow, one a frame (Update)
			// The floor height comes with the map; until it's there (a moment), use the usual subway floor height.
			Map m = MapOf(t, ci);
			Vector3 head = ToCar(t.Cars[ci], headWorld);
			guessedFloorCar = m == null ? ci : -1;
			double lift = (m != null ? m.Floor : GuessedFloor) + StandingEyeHeight * playerScale - head.Y;
			camera.Alignment.Position.Y += lift;
			Program.FileSystem.AppendToLogFile(string.Format(System.Globalization.CultureInfo.InvariantCulture,
				"VR: stood up in car {0} (view {1:+0.00;-0.00} m, eye {2:0.00} m over the floor).", ci, lift, StandingEyeHeight * playerScale));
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
		internal static void Update(TrainBase t, LibRender2.Cameras.CameraProperties camera)
		{
			if (Seated) return;
			// Read one more car's models a frame, nearest first, so no frame pays for them all.
			if (maps != null && mapsTrain == t)
			{
				for (int r = 1; r < t.Cars.Length; r++)
				{
					int a = t.CameraCar - r, b = t.CameraCar + r;
					if (a >= 0 && maps[a] == null) { Start(t, a); break; }
					if (b < t.Cars.Length && maps[b] == null) { Start(t, b); break; }
				}
			}
			if (guessedFloorCar < 0 || guessedFloorCar >= t.Cars.Length) return;
			Map m = MapOf(t, guessedFloorCar);
			if (m == null) return;
			camera.Alignment.Position.Y += m.Floor - GuessedFloor;
			Program.FileSystem.AppendToLogFile(string.Format(System.Globalization.CultureInfo.InvariantCulture,
				"VR: car {0}'s floor is at {1:0.00} m; standing view moved {2:+0.00;-0.00} m.", guessedFloorCar, m.Floor, m.Floor - GuessedFloor));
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
			// Stay in free space; slide along what's in the way. Standing somewhere blocked (the driver's seat is at the
			// console), any move is allowed until the body is clear.
			if (m.Free(head.X, head.Z) && !Clear(m, head.X, head.Z, mx, mz))
			{
				// Step round it: the same step turned a little to either side (round a pole or a seat's corner) ...
				bool found = false;
				// Try the side you're already on first, so you don't swap sides at a pole every frame.
				double prefer = lastTurn != 0.0 ? Math.Sign(lastTurn) : 1.0;
				lastTurn = 0.0;
				foreach (double t0 in SideSteps)
				{
					double turn = t0 * prefer;
					double c = Math.Cos(turn), sn = Math.Sin(turn);
					double tx = mx * c + mz * sn, tz = -mx * sn + mz * c;
					if (Clear(m, head.X, head.Z, tx, tz))
					{
						mx = tx;
						mz = tz;
						found = true;
						lastTurn = turn;
						break;
					}
				}
				// ... or slide along it (a wall).
				if (!found)
				{
					if (m.Free(head.X + mx, head.Z)) mz = 0;
					else if (m.Free(head.X, head.Z + mz)) mx = 0;
					else mx = mz = 0;
				}
			}
			camera.Alignment.Position.X += mx;
			camera.Alignment.Position.Z += mz;
			// Into the next car through the end door.
			// Hand over in the middle of the gap between the cars: once you're further past this car's end than you are
			// short of the next car's end (plus 5 cm, so it doesn't flip back and forth).
			Vector3 moved = FromCar(car, new Vector3(head.X + mx, head.Y, head.Z + mz));
			int next = -1;
			if (head.Z + mz > m.FrontEnd && ci > 0)
			{
				double past = head.Z + mz - m.FrontEnd;
				double shortOf = -End(t, ci - 1, false) - ToCar(t.Cars[ci - 1], moved).Z;
				if (past > shortOf + 0.05) next = ci - 1;
			}
			else if (head.Z + mz < -m.BackEnd && ci < t.Cars.Length - 1)
			{
				double past = -m.BackEnd - (head.Z + mz);
				double shortOf = ToCar(t.Cars[ci + 1], moved).Z - End(t, ci + 1, true);
				if (past > shortOf + 0.05) next = ci + 1;
			}
			if (next >= 0)
			{
				Vector3 eyeBase = FromCar(car, AnchorOffset(t, ci) + camera.Alignment.Position);
				camera.Alignment.Position = ToCar(t.Cars[next], eyeBase) - AnchorOffset(t, next);
				t.CameraCar = next;
				Program.FileSystem.AppendToLogFile("VR: walked into car " + next + ".");
			}
		}

		private static readonly double[] SideSteps = { 0.6, -0.6, 1.1, -1.1, 1.45, -1.45 };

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

		// ---- building a map ----

		/// <summary>Game thread: the car's triangles, in its own frame.</summary>
		private static Map Begin(TrainBase train, int carIndex, out List<Vector3> tris, out System.Diagnostics.Stopwatch clock)
		{
			CarBase car = train.Cars[carIndex];
			clock = System.Diagnostics.Stopwatch.StartNew();
			Map m = Open(train, carIndex);
			tris = new List<Vector3>();
			Frame(car, out Vector3 c, out Vector3 d, out Vector3 u, out Vector3 s);
			if (car.CarSections.TryGetValue(CarSectionType.Exterior, out CarSection exterior)) Collect(exterior, c, d, u, s, tris);
			if (car.CarSections.TryGetValue(CarSectionType.Interior, out CarSection interior)) Collect(interior, c, d, u, s, tris);
			m.Triangles = tris.Count / 3;
			m.ReadMilliseconds = clock.ElapsedMilliseconds;
			return m;
		}

		/// <summary>Background: the floor, what blocks, the doors and the body's radius.</summary>
		private static Map Finish(Map m, List<Vector3> tris, int carIndex, bool carAhead, bool carBehind, System.Diagnostics.Stopwatch clock)
		{

			// The floor: the level with the most upward-facing area inside the body, between 0.5 and 2 m above the rail.
			Dictionary<int, double> area = new Dictionary<int, double>();
			for (int i = 0; i < tris.Count; i += 3)
			{
				Vector3 a = tris[i], b = tris[i + 1], e = tris[i + 2];
				Vector3 n = Vector3.Cross(b - a, e - a);
				double len = n.Norm();
				if (len < 1e-9 || Math.Abs(n.Y) < 0.95 * len) continue;
				double y = (a.Y + b.Y + e.Y) / 3;
				if (y < 0.5 || y > 2.0 || Math.Abs(a.X) > m.HalfWidth || a.Z > m.FrontEnd || a.Z < -m.BackEnd) continue;
				int bin = (int)Math.Round(y / 0.02);
				area.TryGetValue(bin, out double sum);
				area[bin] = sum + 0.5 * len;
			}
			double best = 0;
			m.Floor = 1.1;
			foreach (KeyValuePair<int, double> kv in area)
			{
				if (kv.Value > best)
				{
					best = kv.Value;
					m.Floor = kv.Key * 0.02;
				}
			}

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
			// sides, within a door's width of the centre line, is a door you can go through.
			int maxWall = (int)Math.Ceiling(0.16 / Cell), room = (int)Math.Ceiling(0.30 / Cell);
			for (int i = 0; i < m.Nx; i++)
			{
				double x = m.MinX + (i + 0.5) * Cell;
				if (Math.Abs(x) > DoorHalfWidth) continue;
				for (int k = room; k < m.Nz - room; k++)
				{
					if (m.Cells[k * m.Nx + i] != 1 || m.Cells[(k - 1) * m.Nx + i] != 0) continue;
					int end = k;
					while (end < m.Nz && m.Cells[end * m.Nx + i] == 1 && end - k <= maxWall) end++;
					if (end - k > maxWall || end + room > m.Nz) continue;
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
			int free = 0;
			foreach (byte b in m.Cells) if (b == 0) free++;
			logLines.Enqueue(string.Format(System.Globalization.CultureInfo.InvariantCulture,
				"VR: walk map for car {0}: {1} triangles, floor {2:0.00} m, {3:0.0} m² free to stand in, {4} door columns opened ({5} ms on the game thread, {6} ms in all).",
				carIndex, m.Triangles, m.Floor, free * Cell * Cell, m.Doors, m.ReadMilliseconds, clock.ElapsedMilliseconds));
			return m;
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
					if (proto?.Mesh?.Vertices == null || proto.Mesh.Faces == null) continue;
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
