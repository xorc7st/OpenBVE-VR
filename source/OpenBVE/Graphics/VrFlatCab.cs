// OpenBVE VR: trains whose cab is only a flat picture (panel2.cfg; DESIGN §17.44). OpenBVE hangs that picture 1 m in front of
// the driver's eye, over everything else, and keeps the view on it. In the headset:
// - nothing holds the view: that held you back when you stood up, and threw you about when you walked on;
// - the picture shows from the driver's seat only: stood up, you're in the car's own 3D body;
// - that body is made to be looked at from outside. On some trains a wall stands where the windshield is, or a partition
//   between the seat and the front, and none of the track could be seen. There the bodies are left out while you're seated,
//   as on the desktop.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LibRender2.Cameras;
using LibRender2.Trains;
using OpenBveApi.Graphics;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Routes;
using OpenBveApi.Textures;
using OpenTK.Graphics.OpenGL;
using TrainManager.Car;
using TrainManager.Trains;
using PixelFormat = OpenTK.Graphics.OpenGL.PixelFormat;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrFlatCab
	{
		/// <summary>The camera's place in the driver's car with the picture straight ahead of it (zero for a 3D cab): along the
		/// car's own axes, and (Desk) as OpenBVE's desktop camera has it.</summary>
		internal static Vector3 Seat, Desk;
		/// <summary>The cars' own bodies are left out while you're seated.</summary>
		internal static bool NoBodies;
		internal static bool HideBodies => NoBodies && VrWalk.Seated;
		/// <summary>How many of the Points on the track ahead can be seen from the seat, past the bodies (-1: not looked at).</summary>
		internal static int Seen = -1;
		internal const int Points = 80;
		/// <summary>How far the seat is outside the car's body, lengthwise (metres; below 0: it's inside).</summary>
		internal static double Outside;
		/// <summary>With fewer than this the bodies go.</summary>
		internal const int Enough = 60;

		/// <summary>The view is level with the car and faces the way it does, as in the headset. OpenBVE's desktop camera is turned
		/// a little for a flat picture (DriverYaw, DriverPitch); here the picture is (CarBase.VrPlaceFlat).</summary>
		internal static bool Level => VrRenderer.HeadTracked || VrSelfTest.Requested && !AsOnDesktop;
		/// <summary>For the self-test: OpenBVE's own way for a moment, to compare.</summary>
		internal static bool AsOnDesktop;

		/// <summary>Is the cab a flat picture?</summary>
		internal static bool Flat => Program.Renderer.Camera.CurrentRestriction == CameraRestrictionMode.On || Program.Renderer.Camera.CurrentRestriction == CameraRestrictionMode.Off;

		/// <summary>The view is held to the picture (at the start, or after one of OpenBVE's own camera keys): no longer.</summary>
		internal static void Free(TrainBase train, CameraProperties camera)
		{
			camera.CurrentRestriction = CameraRestrictionMode.Off;
			if (train == null || !VrWalk.Seated) return;
			if (Seen < 0 || (camera.Alignment.Position - Seat).NormSquared() > 1e-12) // (or it's still where this put it)
			{
				Desk = camera.Alignment.Position;
				camera.Alignment.Position = Seat = AlongCar(train.Cars[train.DriverCar], Desk);
			}
			if (Seen >= 0) return;
			VrNotice.Show("This train's cab is only a flat picture.\nDrive it with the keyboard.", 8.0);
			try
			{
				Look(train);
			}
			catch (Exception ex)
			{
				Seen = 0;
				NoBodies = true;
				Program.FileSystem.AppendToLogFile("VR: flat cab: could not look past the car's body, so it's left out: " + ex.Message);
			}
		}

		/// <summary>OpenBVE moves the seat along its turned view (DriverYaw, DriverPitch), and hangs the picture along that too:
		/// the same place along the car's own axes, which the level view here has. (Taken as it was, the picture hung 0.7 degrees
		/// off the track on the R142 Jerome set and 0.9 on the R46; DESIGN §17.44.)</summary>
		private static Vector3 AlongCar(CarBase cab, Vector3 at)
		{
			Vector3 s = new Vector3(1.0, 0.0, 0.0), u = new Vector3(0.0, 1.0, 0.0), d = new Vector3(0.0, 0.0, 1.0);
			d.Rotate(u, cab.DriverYaw);
			s.Rotate(u, cab.DriverYaw);
			d.Rotate(s, -cab.DriverPitch);
			u.Rotate(s, -cab.DriverPitch);
			Vector3 way = s * at.X + u * at.Y + d * at.Z;
			if (TrainManager.PlayerTrain?.CurrentDirection == TrackDirection.Reverse) way = new Vector3(-way.X, way.Y, -way.Z); // (facing the car's back)
			return way;
		}

		/// <summary>How much of the track 20 to 150 m ahead the bodies hide from the seat.</summary>
		private static void Look(TrainBase train)
		{
			System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
			var cab = train.Cars[train.DriverCar];
			double ahead = train.CurrentDirection == TrackDirection.Reverse ? -1.0 : 1.0;
			Vector3 eye = VrWalk.FromCar(cab, cab.Driver + Seat);
			Vector3[] track = Track(cab, ahead);
			bool[] hidden = new bool[Points];
			Dictionary<Texture, Picture> pictures = new Dictionary<Texture, Picture>();
			Dictionary<string, int> by = new Dictionary<string, int>();
			for (int c = Math.Max(0, train.DriverCar - 2); c <= Math.Min(train.Cars.Length - 1, train.DriverCar + 2); c++)
			{
				var car = train.Cars[c]; // (one car can be several here: a truck, the body, another truck)
				if (!car.CarSections.TryGetValue(CarSectionType.Exterior, out CarSection body)) continue;
				VrWalk.Place(train, c);
				List<string> names = new List<string>();
				List<VrOneBody.Tri> tris = VrOneBody.Gather(car, body, names, false);
				List<AnimatedObject> parts = VrOneBody.Elements(body);
				Vector3 from = VrWalk.ToCar(car, eye);
				for (int p = 0; p < Points; p++)
				{
					if (hidden[p]) continue;
					Vector3 way = VrWalk.ToCar(car, track[p]) - from;
					foreach (VrOneBody.Tri t in tris)
					{
						double facing = Vector3.Dot(t.N, way);
						if (facing > -1e-9 && !(t.TwoSided && facing > 1e-9)) continue; // its back, which isn't drawn
						double s = (t.D - Vector3.Dot(t.N, from)) / facing;
						if (s <= 0.0 || s >= 1.0) continue;
						Vector3 at = from + way * s;
						if (!VrOneBody.Inside(t, at) || SeenThrough(parts[t.Element], t, at, pictures)) continue;
						hidden[p] = true;
						by.TryGetValue(names[t.Part], out int n);
						by[names[t.Part]] = n + 1;
						break;
					}
				}
			}
			Seen = hidden.Count(h => !h);
			// (a seat outside the car, ahead of its nose, on some of them: nothing hides the track, but you'd see your own train
			// from outside behind you)
			int over = VrRenderer.CarAt(train, eye);
			VrWalk.Start(train, over); // read already when you stand up
			Vector3 sits = VrWalk.ToCar(train.Cars[over], eye);
			Outside = Math.Max(sits.Z - VrWalk.End(train, over, true), -sits.Z - VrWalk.End(train, over, false));
			NoBodies = Seen < Enough || Outside > 0.1;
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture,
				"VR: this train's cab is a flat picture. From its seat {0} of {1} points on the track ahead can be seen past the cars' own bodies{2}{3}{4} ({5} ms).",
				Seen, Points, by.Count > 0 ? " (most in the way: " + by.OrderByDescending(k => k.Value).First().Key + ")" : "",
				Outside > 0.1 ? ", but it's " + Outside.ToString("0.0", CultureInfo.InvariantCulture) + " m outside the car" + (Seen < Enough ? "" : ", so they are left out while you're seated") : "",
				Seen < Enough ? ", so those are left out while you're seated" : "", clock.ElapsedMilliseconds));
		}

		/// <summary>Points at rail height 20 to 150 m ahead, across the track (in the world).</summary>
		internal static Vector3[] Track(CarBase cab, double ahead)
		{
			Vector3[] track = new Vector3[Points];
			for (int i = 0; i < Points; i++)
			{
				track[i] = VrWalk.FromCar(cab, new Vector3(-0.72 + 0.36 * (i % 5), 0.0, cab.Driver.Z + ahead * (20.0 + 130.0 * (i / 5) / (Points / 5 - 1))));
			}
			return track;
		}

		private sealed class Picture
		{
			internal int W, H;
			internal byte[] Rgba;
		}

		/// <summary>Is the part glass, or cut out, at this point of it?</summary>
		private static bool SeenThrough(AnimatedObject part, VrOneBody.Tri t, Vector3 at, Dictionary<Texture, Picture> pictures)
		{
			Mesh mesh = part.States[t.State].Prototype.Mesh;
			MeshFace face = mesh.Faces[t.Face];
			if (face.Material >= mesh.Materials.Length) return false;
			MeshMaterial m = mesh.Materials[face.Material];
			if (m.Color.A < 128 || m.BlendMode == MeshMaterialBlendMode.Additive) return true;
			if (m.DaytimeTexture == null) return false;
			if (!pictures.TryGetValue(m.DaytimeTexture, out Picture picture))
			{
				pictures[m.DaytimeTexture] = picture = Read(ref mesh.Materials[face.Material]);
			}
			if (picture == null) return false;
			int[] v = VrOneBody.Triangles(face).ElementAt(t.Index);
			Vector2 a = mesh.Vertices[face.Vertices[v[0]].Index].TextureCoordinates, b = mesh.Vertices[face.Vertices[v[1]].Index].TextureCoordinates, c = mesh.Vertices[face.Vertices[v[2]].Index].TextureCoordinates;
			// the point's share of each corner
			double all = Vector3.Dot(Vector3.Cross(t.B - t.A, t.C - t.A), t.N);
			double wb = Vector3.Dot(Vector3.Cross(at - t.A, t.C - t.A), t.N) / all, wc = Vector3.Dot(Vector3.Cross(t.B - t.A, at - t.A), t.N) / all, wa = 1.0 - wb - wc;
			double x = a.X * wa + b.X * wb + c.X * wc, y = a.Y * wa + b.Y * wb + c.Y * wc;
			int px = Math.Min(picture.W - 1, (int)((x - Math.Floor(x)) * picture.W)), py = Math.Min(picture.H - 1, (int)((y - Math.Floor(y)) * picture.H));
			return picture.Rgba[(py * picture.W + px) * 4 + 3] < 128;
		}

		/// <summary>A picture as it is on the graphics card, at most about 1024 pixels wide.</summary>
		private static Picture Read(ref MeshMaterial m)
		{
			if (!VrTexArray.Load(ref m)) return null;
			GL.BindTexture(TextureTarget.Texture2D, VrTexArray.GlName(m.DaytimeTexture));
			int w = 0, h = 0, level = 0;
			for (int l = 0; l < 6; l++)
			{
				GL.GetTexLevelParameter(TextureTarget.Texture2D, l, GetTextureParameter.TextureWidth, out int lw);
				GL.GetTexLevelParameter(TextureTarget.Texture2D, l, GetTextureParameter.TextureHeight, out int lh);
				if (lw <= 0 || lh <= 0) break; // no smaller copies
				w = lw;
				h = lh;
				level = l;
				if (w <= 1024 && h <= 1024) break;
			}
			Picture p = null;
			if (w > 0 && h > 0)
			{
				p = new Picture { W = w, H = h, Rgba = new byte[w * h * 4] };
				GL.PixelStore(PixelStoreParameter.PackAlignment, 4);
				GL.GetTexImage(TextureTarget.Texture2D, level, PixelFormat.Rgba, PixelType.UnsignedByte, p.Rgba);
			}
			GL.BindTexture(TextureTarget.Texture2D, 0);
			Program.Renderer.LastBoundTexture = null;
			return p;
		}
	}
}
