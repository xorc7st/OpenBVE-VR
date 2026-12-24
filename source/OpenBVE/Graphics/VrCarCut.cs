using System;
using System.Collections.Generic;
using LibRender2.Objects;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	/// <summary>The route stays out of the car you're in (DESIGN §17.44). A rainy route hangs see-through sheets of rain right across the
	/// track, one every 5 m, and the train runs through them. OpenBVE paints the cab over the world, so there nobody saw it; in the
	/// headset it rained inside the car. The beam of a platform's lamp reached in through the wall in the same way. Where such a
	/// thing reaches into your car or the next ones, the shader leaves out the part that's inside (default.frag, uKeepOut).</summary>
	internal static class VrCarCut
	{
		/// <summary>/vrcarcut=0 draws it all as before, to compare.</summary>
		internal static bool On = true;
		/// <summary>How many of the route's see-through faces reached into a car in the last picture. With none, all is drawn the ordinary way.</summary>
		internal static int Reaching;

		// the box: as wide as the car and a little more, from just under the floor to above the ceiling (that's 2.1 to 2.3 m up)
		private const double Skin = 0.05, UnderFloor = 0.1, Headroom = 2.5;

		private struct Box
		{
			internal Vector3 At, Side, Up, Ahead; // its middle, and the way from there to three of its sides (world)
		}
		private static readonly Box[] boxes = new Box[3]; // your car, and the ones at its ends: you see into them through the end doors
		private static readonly Matrix4D[] eyeToBox = new Matrix4D[3];
		private static int cars;

		/// <summary>Faces that follow one another in the order they're drawn in, all cut or all whole.</summary>
		private sealed class Row
		{
			internal bool Cut;
			internal readonly List<FaceState> Faces = new List<FaceState>();
		}
		private static readonly List<Row> rows = new List<Row>(); // (kept from frame to frame, as the renderer's own lists are)
		private static int used;

		private static readonly HashSet<ObjectState> route = new HashSet<ObjectState>();
		private static int still = -1, moving = -1;
		private static readonly Dictionary<Mesh, Vector3[]> sizes = new Dictionary<Mesh, Vector3[]>();
		private static readonly Dictionary<ObjectState, bool> reaches = new Dictionary<ObjectState, bool>();

		/// <summary>Once a picture, for both eyes: which of the see-through faces are the route's and reach into a car.</summary>
		internal static void Sort(List<FaceState> alpha, TrainBase train)
		{
			for (int i = 0; i < used; i++) rows[i].Faces.Clear();
			used = 0;
			Reaching = 0;
			if (!On || alpha == null || train == null || train.CameraCar < 0 || train.CameraCar >= train.Cars.Length) return;
			FindCars(train);
			if (cars == 0) return;
			FindRoute();
			reaches.Clear();
			foreach (FaceState f in alpha)
			{
				if (Reaches(f.Object)) Reaching++;
			}
			if (Reaching == 0) return;
			Row row = null;
			foreach (FaceState f in alpha)
			{
				bool cut = Reaches(f.Object);
				if (row == null || row.Cut != cut)
				{
					if (used == rows.Count) rows.Add(new Row());
					row = rows[used++];
					row.Cut = cut;
				}
				row.Faces.Add(f);
			}
		}

		/// <summary>Draws the see-through faces: RenderAlphaFaces, with the inside of the cars left out of those that reach in.</summary>
		internal static void Draw(NewRenderer r, List<FaceState> alpha, bool cutouts = false, bool blend = false)
		{
			if (!r.VrEyeActive || Reaching == 0)
			{
				r.RenderAlphaFaces(alpha, cutouts, blend);
				return;
			}
			for (int i = 0; i < cars; i++)
			{
				Box b = boxes[i];
				eyeToBox[i] = Matrix4D.Invert(new Matrix4D(
					ToEye(r, b.Side, 0.0), ToEye(r, b.Up, 0.0), ToEye(r, b.Ahead, 0.0), ToEye(r, b.At - r.Camera.AbsolutePosition, 1.0)));
			}
			for (int i = 0; i < used; i++)
			{
				r.DefaultShader.SetKeepOut(eyeToBox, rows[i].Cut ? cars : 0);
				r.RenderAlphaFaces(rows[i].Faces, cutouts, blend);
			}
			r.DefaultShader.SetKeepOut(eyeToBox, 0);
		}

		/// <summary>From the world, seen from the eye's place, to the eye's space (OpenBVE's matrices work on z-flipped coordinates).</summary>
		private static Vector4 ToEye(NewRenderer r, Vector3 v, double w)
		{
			Matrix4D m = r.CurrentViewMatrix;
			return new Vector4(
				v.X * m.Row0.X + v.Y * m.Row1.X - v.Z * m.Row2.X + w * m.Row3.X,
				v.X * m.Row0.Y + v.Y * m.Row1.Y - v.Z * m.Row2.Y + w * m.Row3.Y,
				v.X * m.Row0.Z + v.Y * m.Row1.Z - v.Z * m.Row2.Z + w * m.Row3.Z, w);
		}

		private static void FindCars(TrainBase train)
		{
			cars = 0;
			AddCar(train, train.CameraCar);
			for (int step = -1; step <= 1; step += 2)
			{
				int c = train.CameraCar + step;
				while (c >= 0 && c < train.Cars.Length && VrWalk.Truck(train, c)) c += step;
				AddCar(train, c);
			}
		}

		private static void AddCar(TrainBase train, int index)
		{
			if (index < 0 || index >= train.Cars.Length || cars == boxes.Length || VrWalk.Truck(train, index)) return;
			CarBase car = train.Cars[index];
			VrWalk.Frame(car, out Vector3 centre, out Vector3 ahead, out Vector3 up, out Vector3 side);
			if (up.NormSquared() < 0.5) return; // (before the first step of the simulation a car has no up)
			double front = VrWalk.End(train, index, true), back = VrWalk.End(train, index, false);
			double wide = 0.5 * (car.Width > 0.5 ? car.Width : 2.7) + Skin, high = 0.5 * (Headroom + UnderFloor);
			boxes[cars++] = new Box
			{
				At = centre + up * (VrWalk.KnownFloor(train, index) - UnderFloor + high) + ahead * (0.5 * (front - back)),
				Side = side * wide, Up = up * high, Ahead = ahead * (0.5 * (front + back))
			};
		}

		/// <summary>The route's own objects, still and moving: the train's glass, your hands and the panels aren't to be cut.</summary>
		private static void FindRoute()
		{
			int s = Program.Renderer.StaticObjectStates.Count, m = ObjectManager.AnimatedWorldObjectsUsed;
			if (s == still && m == moving) return;
			still = s;
			moving = m;
			route.Clear();
			sizes.Clear();
			route.UnionWith(Program.Renderer.StaticObjectStates);
			for (int i = 0; i < m; i++)
			{
				ObjectState state = ObjectManager.AnimatedWorldObjects[i]?.Object?.internalObject;
				if (state != null) route.Add(state);
			}
		}

		/// <summary>Self-test: a made-up thing of the route's.</summary>
		internal static void TestAdd(ObjectState state)
		{
			FindRoute();
			if (state != null) route.Add(state);
			else still = -1; // (as it was: the list is made anew)
		}

		private static bool Reaches(ObjectState state)
		{
			Mesh mesh = state?.Prototype?.Mesh;
			if (mesh?.Vertices == null || mesh.Vertices.Length == 0) return false;
			if (reaches.TryGetValue(state, out bool known)) return known;
			bool yes = route.Contains(state) && InACar(state, mesh);
			reaches[state] = yes;
			return yes;
		}

		/// <summary>Can the box round an object touch a car's? (Too often yes does no harm: what's outside is drawn anyway.)</summary>
		private static bool InACar(ObjectState state, Mesh mesh)
		{
			if (!sizes.TryGetValue(mesh, out Vector3[] size))
			{
				Vector3 lo = mesh.Vertices[0].Coordinates, hi = lo;
				foreach (VertexTemplate v in mesh.Vertices)
				{
					lo = new Vector3(Math.Min(lo.X, v.Coordinates.X), Math.Min(lo.Y, v.Coordinates.Y), Math.Min(lo.Z, v.Coordinates.Z));
					hi = new Vector3(Math.Max(hi.X, v.Coordinates.X), Math.Max(hi.Y, v.Coordinates.Y), Math.Max(hi.Z, v.Coordinates.Z));
				}
				sizes[mesh] = size = new[] { 0.5 * (lo + hi), 0.5 * (hi - lo) };
			}
			Matrix4D m = state.ModelMatrix;
			Vector3 at = Place(m, size[0], 1.0);
			Vector3 x = Place(m, new Vector3(size[1].X, 0.0, 0.0), 0.0), y = Place(m, new Vector3(0.0, size[1].Y, 0.0), 0.0), z = Place(m, new Vector3(0.0, 0.0, size[1].Z), 0.0);
			bool Along(Vector3 off, Vector3 half) => Math.Abs(Vector3.Dot(off, half)) <=
				half.NormSquared() + Math.Abs(Vector3.Dot(x, half)) + Math.Abs(Vector3.Dot(y, half)) + Math.Abs(Vector3.Dot(z, half));
			for (int i = 0; i < cars; i++)
			{
				Vector3 off = at - boxes[i].At;
				if (Along(off, boxes[i].Side) && Along(off, boxes[i].Ahead) && Along(off, boxes[i].Up)) return true;
			}
			return false;
		}

		/// <summary>A model's point (w = 1) or way (w = 0) in the world.</summary>
		private static Vector3 Place(Matrix4D m, Vector3 v, double w) => new Vector3(
			v.X * m.Row0.X + v.Y * m.Row1.X - v.Z * m.Row2.X + w * m.Row3.X,
			v.X * m.Row0.Y + v.Y * m.Row1.Y - v.Z * m.Row2.Y + w * m.Row3.Y,
			-(v.X * m.Row0.Z + v.Y * m.Row1.Z - v.Z * m.Row2.Z + w * m.Row3.Z));
	}
}
