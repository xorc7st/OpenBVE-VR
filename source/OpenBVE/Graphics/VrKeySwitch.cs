// OpenBVE VR: a modelled key switch on every door panel's keyhole (DESIGN §17.26).
//
// Most cabs' door panels are photos: the key switch is painted on, flat, and the door key went into the flat wall. The
// owner: "make a 3d keyhole for it, do the same for the other ones". Each keyhole (the driver's door panels' and the
// conductor's) now gets the same small model, made here at load in the panel's own coordinates:
//   - a square escutcheon plate on the wall, over the painted switch (vr.xml lockplate=, its side in metres; 0: none);
//   - a chrome rosette (lockdisc=, its radius) with the switch's three positions marked on it: OFF at the top, a step
//     (45 degrees) either side for ON and CREW (VrKey.Step);
//   - the barrel in the middle with a square keyway for the Vapor key's square end (3/8 inch, DESIGN §17.53), turned 45
//     degrees. The barrel turns with the key.
// The wall is found by looking along the keyhole into the panel's own model; the keyhole's mouth moves out onto the
// barrel's face, so the key goes into the barrel. The faces carry the panel's own photo, projected straight out from the
// wall triangle behind the keyhole (the owner: "make it use the texture of the existing door panel aswell"), so the
// switch looks like the painted one, raised; the drawn screws and position marks are left off then (the photo has them).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using LibRender2.Trains;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrKeySwitch
	{
		internal const double DefaultPlate = 0.055, DefaultDisc = 0.021;
		/// <summary>Plate, rosette and barrel: each this far out from the one behind it (metres).</summary>
		private const double PlateT = 0.003, DiscT = 0.003, BarrelT = 0.003;
		/// <summary>Keyway: from the middle to a corner. The key's own square is 6.5 mm there, 4.8 mm to its sides.</summary>
		internal const double BarrelR = 0.0085, Keyway = 0.0070;
		private const double KeywayDepth = 0.0085;
		/// <summary>How far out of the wall the barrel's face (the keyhole's mouth) is.</summary>
		internal const double Proud = PlateT + DiscT + BarrelT;

		private sealed class Made
		{
			internal AnimatedObject Barrel;
			internal Matrix4D PanelT;
			internal Vector3 Wall, In, Right, Up;
			internal bool Conductor;
			internal int Index;
			internal double Angle;
		}

		private static readonly List<Made> made = new List<Made>();
		internal static int Count => made.Count;
		/// <summary>How many carry the panel's photo.</summary>
		internal static int Textured;
		/// <summary>Self-test: how far each mouth was moved out from where the kit put it (metres).</summary>
		internal static readonly List<double> Moved = new List<double>();

		/// <summary>Self-test: the drawn turn of keyhole i's barrel (NaN: it has no switch).</summary>
		internal static double BarrelAngle(int i)
		{
			Made m = made.Find(x => x.Index == i && x.Conductor == VrConductor.Active);
			return m?.Angle ?? double.NaN;
		}

		internal static void Reset()
		{
			made.Clear();
			Moved.Clear();
			Textured = 0;
		}

		/// <summary>After the kit: a switch on each keyhole you'll use (the conductor's in conductor mode, else the driver's).</summary>
		internal static void Build(TrainBase train)
		{
			Reset();
			if (VrConductor.Requested)
			{
				for (int i = 0; i < VrConductor.Panels.Count; i++)
				{
					VrConductor.Post p = VrConductor.Panels[i];
					if (p.Part == null) continue;
					Vector3 hole = p.Hole;
					if (Make(train, VrConductor.Car, p.Part, ref hole, p.In, p.Up, p.PlateSize, p.DiscRadius, true, i, p.Name))
					{
						p.Hole = hole;
						if (p.Twin != null) p.Twin.Keyhole = hole;
					}
				}
			}
			else if (VrDoorPanel.KeyedForDriver)
			{
				for (int i = 0; i < VrDoorPanel.Locks.Count; i++)
				{
					VrDoorPanel.Lock k = VrDoorPanel.Locks[i];
					AnimatedObject part = VrCabButtons.FindPart(train, -1, k.Part, -1);
					if (part == null) continue;
					Vector3 hole = k.At;
					if (Make(train, -1, part, ref hole, k.In, k.Up, k.PlateSize, k.DiscRadius, false, i, k.Name)) k.At = hole;
				}
			}
		}

		private static bool Make(TrainBase train, int car, AnimatedObject panel, ref Vector3 hole, Vector3 inward, Vector3 up, double plate, double disc, bool conductor, int index, string name)
		{
			if (panel.States == null || panel.States.Length == 0) return false;
			ObjectState state = panel.States[Math.Max(0, Math.Min(panel.States.Length - 1, panel.CurrentState))];
			inward = Vector3.Normalize(inward);
			up = up - inward * Vector3.Dot(up, inward);
			if (up.NormSquared() < 1e-9) up = Math.Abs(inward.Y) < 0.9 ? new Vector3(0, 1, 0) : new Vector3(0, 0, 1);
			up = Vector3.Normalize(up - inward * Vector3.Dot(up, inward));
			Vector3 right = Vector3.Cross(up, -inward); // looking at the panel (towards inward), x right, y up, z at you

			// the wall: the panel's surface just behind the keyhole (looked for from 4 cm out to 4 cm in)
			string folder = Path.Combine(Path.GetTempPath(), "OpenBveVr");
			Directory.CreateDirectory(folder);
			Vector3 wall = hole;
			Photo photo = null;
			// the panel's model may be in several parts (the buttons and lamps lifted out of it are parts of the same file):
			// the nearest photo-faced surface behind the keyhole in any of them, else the nearest surface
			Mesh mesh = null;
			double t = double.MaxValue;
			int face = -1, ia = -1, ib = -1, ic = -1;
			bool textured = false;
			List<AnimatedObject> same = SameFile(train, car, panel);
			foreach (AnimatedObject o in same)
			{
				ObjectState os = o.States[Math.Max(0, Math.Min(o.States.Length - 1, o.CurrentState))];
				Mesh m = os.Prototype?.Mesh;
				if (!WallBehind(m, hole, inward, out double s, out int f, out int a, out int b, out int c)) continue;
				bool tex = m.Materials[m.Faces[f].Material].DaytimeTexture != null;
				if (textured && !tex || (textured == tex && s >= t)) continue;
				mesh = m; t = s; face = f; ia = a; ib = b; ic = c; textured = tex;
			}
			if (mesh != null)
			{
				wall = hole + inward * t;
				string texture = (mesh.Materials[mesh.Faces[face].Material].DaytimeTexture?.Origin as OpenBveApi.Textures.PathOrigin)?.Path;
				string relative = Relative(folder, texture);
				if (relative != null)
				{
					photo = new Photo(relative, wall, right, up,
						mesh.Vertices[ia].Coordinates, mesh.Vertices[ib].Coordinates, mesh.Vertices[ic].Coordinates,
						mesh.Vertices[ia].TextureCoordinates, mesh.Vertices[ib].TextureCoordinates, mesh.Vertices[ic].TextureCoordinates);
				}
			}
			string tag = (conductor ? "c" : "d") + index.ToString(CultureInfo.InvariantCulture);
			string bodyFile = Path.Combine(folder, "keyswitch-body-" + tag + ".csv");
			string barrelFile = Path.Combine(folder, "keyswitch-barrel-" + tag + ".csv");
			File.WriteAllText(bodyFile, Body(plate, disc, photo));
			File.WriteAllText(barrelFile, Barrel(photo));
			AnimatedObject body = Load(bodyFile, "vr-keyswitch:" + name), barrel = Load(barrelFile, "vr-keybarrel:" + name);
			if (body == null || barrel == null) return false;
			Matrix4D place = Place(wall, right, up, -inward, 0.0, inward);
			body.States[0].Translation = place * state.Translation;
			barrel.States[0].Translation = place * state.Translation;
			VrCabKit.AddTo(train, car, new List<AnimatedObject> { body, barrel });
			made.Add(new Made { Barrel = barrel, PanelT = state.Translation, Wall = wall, In = inward, Right = right, Up = up, Conductor = conductor, Index = index });
			Vector3 mouth = wall - inward * Proud;
			Moved.Add((mouth - hole).Norm());
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture,
				"VR: key switch on the {0}: the wall is {1:0.0} mm behind the kit's keyhole; the keyhole's mouth is now the barrel's face, {2:0.0} mm out of the wall; {3}.",
				name, Vector3.Dot(wall - hole, inward) * 1000.0, Proud * 1000.0, photo != null ? "faced with the panel's photo, " + Path.GetFileName(photo.Texture) : "plain (no photo behind it)"));
			if (photo != null) Textured++;
			hole = mouth;
			return true;
		}

		/// <summary>The parts of the cab (car -1) or car made from the same file as `panel` (itself first).</summary>
		private static List<AnimatedObject> SameFile(TrainBase train, int car, AnimatedObject panel)
		{
			List<AnimatedObject> parts = new List<AnimatedObject> { panel };
			string want = Path.GetFileName(((panel.StateFiles != null && panel.StateFiles.Length > 0 ? panel.StateFiles[0] : null) ?? "").Replace('/', '\\'));
			if (want.Length == 0 || car >= train.Cars.Length ||
			    !train.Cars[car < 0 ? train.DriverCar : car].CarSections.TryGetValue(car < 0 ? CarSectionType.Interior : CarSectionType.Exterior, out CarSection cab) ||
			    cab.Groups == null || cab.Groups.Length == 0 || cab.Groups[0]?.Elements == null)
			{
				return parts;
			}
			foreach (AnimatedObject o in cab.Groups[0].Elements)
			{
				if (o == null || o == panel || o.States == null || o.States.Length == 0 || o.StateFiles == null) continue;
				foreach (string f in o.StateFiles)
				{
					if (f != null && string.Equals(Path.GetFileName(f.Replace('/', '\\')), want, StringComparison.OrdinalIgnoreCase)) { parts.Add(o); break; }
				}
			}
			return parts;
		}

		/// <summary>The texture's path from the model's folder (OpenBVE's CSV takes no rooted texture path), or null.</summary>
		private static string Relative(string folder, string texture)
		{
			if (string.IsNullOrEmpty(texture) || !File.Exists(texture) || texture.IndexOf(',') >= 0) return null;
			string from = Path.GetFullPath(folder).TrimEnd('\\', '/'), to = Path.GetFullPath(texture);
			if (!string.Equals(Path.GetPathRoot(from), Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase)) return null;
			string[] f = from.Split('\\', '/'), t = to.Split('\\', '/');
			int same = 0;
			while (same < f.Length && same < t.Length - 1 && string.Equals(f[same], t[same], StringComparison.OrdinalIgnoreCase)) same++;
			StringBuilder sb = new StringBuilder();
			for (int i = same; i < f.Length; i++) sb.Append("..\\");
			sb.Append(string.Join("\\", t, same, t.Length - same));
			return sb.ToString();
		}

		/// <summary>Once a frame, after the key: the barrel turns with the key in it.</summary>
		internal static void Update()
		{
			foreach (Made m in made)
			{
				bool inIt = VrKey.At == VrKey.Where.Lock && VrKey.LockIndex == m.Index && m.Conductor == VrConductor.Active;
				double a = inIt ? VrKey.LockAngle : 0.0;
				m.Angle = a;
				m.Barrel.States[0].Translation = Place(m.Wall, m.Right, m.Up, -m.In, a, m.In) * m.PanelT;
			}
		}

		/// <summary>The model's local frame (x right, y up, z out of the wall) to the panel's coordinates, turned `turn`
		/// about the keyhole (right-handed about `axis`, as the key turns), in OpenBVE's mirrored-z matrix form.</summary>
		private static Matrix4D Place(Vector3 o, Vector3 x, Vector3 y, Vector3 z, double turn, Vector3 axis)
		{
			if (turn != 0.0)
			{
				x = Turn(x, axis, turn);
				y = Turn(y, axis, turn);
			}
			return new Matrix4D(
				new Vector4(x.X, x.Y, -x.Z, 0),
				new Vector4(y.X, y.Y, -y.Z, 0),
				new Vector4(-z.X, -z.Y, z.Z, 0),
				new Vector4(o.X, o.Y, -o.Z, 1));
		}

		private static Vector3 Turn(Vector3 v, Vector3 k, double a) =>
			v * Math.Cos(a) + Vector3.Cross(k, v) * Math.Sin(a) + k * (Vector3.Dot(k, v) * (1.0 - Math.Cos(a)));

		/// <summary>The nearest surface of the panel's model along the keyhole's line, within 4 cm either way.</summary>
		private static bool WallBehind(Mesh mesh, Vector3 hole, Vector3 dir, out double best, out int face, out int ia, out int ib, out int ic)
		{
			best = double.MaxValue;
			face = ia = ib = ic = -1;
			if (mesh?.Faces == null || mesh.Vertices == null) return false;
			Vector3 from = hole - dir * 0.04;
			for (int fi = 0; fi < mesh.Faces.Length; fi++)
			{
				foreach (int[] tri in Triangles(mesh.Faces[fi]))
				{
					Vector3 a = mesh.Vertices[tri[0]].Coordinates, b = mesh.Vertices[tri[1]].Coordinates, c = mesh.Vertices[tri[2]].Coordinates;
					if (Hit(from, dir, a, b, c, out double s) && s <= 0.08 && s - 0.04 < best)
					{
						best = s - 0.04;
						face = fi; ia = tri[0]; ib = tri[1]; ic = tri[2];
					}
				}
			}
			return best != double.MaxValue;
		}

		/// <summary>A face's triangles (vertex indices): OpenBVE merges a model's faces into triangle lists and strips at
		/// load. Triangles folded away (a button lifted out of the model) are skipped.</summary>
		internal static IEnumerable<int[]> Triangles(MeshFace f)
		{
			MeshFaceVertex[] v = f.Vertices;
			if (v == null || v.Length < 3) yield break;
			switch (f.Flags & FaceFlags.FaceTypeMask)
			{
				case FaceFlags.Triangles:
					for (int t = 0; t + 2 < v.Length; t += 3) yield return new[] { v[t].Index, v[t + 1].Index, v[t + 2].Index };
					break;
				case FaceFlags.Quads:
					for (int q = 0; q + 3 < v.Length; q += 4)
					{
						yield return new[] { v[q].Index, v[q + 1].Index, v[q + 2].Index };
						yield return new[] { v[q].Index, v[q + 2].Index, v[q + 3].Index };
					}
					break;
				case FaceFlags.TriangleStrip:
					for (int k = 0; k + 2 < v.Length; k++) yield return new[] { v[k].Index, v[k + 1].Index, v[k + 2].Index };
					break;
				case FaceFlags.QuadStrip:
					for (int k = 0; k + 3 < v.Length; k += 2)
					{
						yield return new[] { v[k].Index, v[k + 1].Index, v[k + 3].Index };
						yield return new[] { v[k].Index, v[k + 3].Index, v[k + 2].Index };
					}
					break;
				default:
					for (int k = 1; k + 1 < v.Length; k++) yield return new[] { v[0].Index, v[k].Index, v[k + 1].Index };
					break;
			}
		}

		/// <summary>The panel's photo on the wall triangle behind the keyhole, carried onto the switch: a point of the
		/// model (x right, y up from the keyhole on the wall) gets the photo's coordinates of the wall point under it.</summary>
		private sealed class Photo
		{
			internal readonly string Texture;
			private readonly Vector3 wall, right, up, a, e1, e2;
			private readonly Vector2 ua, du1, du2;
			private readonly double g11, g12, g22, det;

			internal Photo(string texture, Vector3 wall, Vector3 right, Vector3 up, Vector3 a, Vector3 b, Vector3 c, Vector2 ua, Vector2 ub, Vector2 uc)
			{
				Texture = texture;
				this.wall = wall; this.right = right; this.up = up; this.a = a;
				e1 = b - a; e2 = c - a;
				this.ua = ua; du1 = ub - ua; du2 = uc - ua;
				g11 = Vector3.Dot(e1, e1); g12 = Vector3.Dot(e1, e2); g22 = Vector3.Dot(e2, e2);
				det = g11 * g22 - g12 * g12;
			}

			internal Vector2 At(double x, double y)
			{
				Vector3 p = wall + right * x + up * y - a;
				double d1 = Vector3.Dot(p, e1), d2 = Vector3.Dot(p, e2);
				double s = (d1 * g22 - d2 * g12) / det, t = (d2 * g11 - d1 * g12) / det;
				return new Vector2(ua.X + du1.X * s + du2.X * t, ua.Y + du1.Y * s + du2.Y * t);
			}
		}

		private static bool Hit(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out double t)
		{
			t = 0.0;
			Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(d, e2);
			double det = Vector3.Dot(e1, p);
			if (Math.Abs(det) < 1e-12) return false;
			double inv = 1.0 / det;
			Vector3 s = o - a;
			double u = Vector3.Dot(s, p) * inv;
			if (u < 0.0 || u > 1.0) return false;
			Vector3 q = Vector3.Cross(s, e1);
			double v = Vector3.Dot(d, q) * inv;
			if (v < 0.0 || u + v > 1.0) return false;
			t = Vector3.Dot(e2, q) * inv;
			return t >= 0.0;
		}

		private static AnimatedObject Load(string path, string name)
		{
			if (!Program.CurrentHost.LoadObject(path, Encoding.UTF8, out UnifiedObject loaded) || !(loaded is StaticObject s)) return null;
			return new AnimatedObject(Program.CurrentHost) { States = new[] { new ObjectState(s) }, CurrentState = 0, StateFiles = new[] { name } };
		}

		// ---- the model (CSV, x right, y up, z out of the wall; metres) ----

		private sealed class Csv
		{
			private readonly StringBuilder sb = new StringBuilder();
			internal Photo Photo;
			/// <summary>A mesh: faced with the panel's photo where there is one (and `photo`), else in plain r, g, b.</summary>
			internal void Mesh(List<Vector3> v, List<Vector3> n, List<int[]> faces, int r, int g, int b, bool photo = true)
			{
				sb.Append("CreateMeshBuilder\n");
				for (int i = 0; i < v.Count; i++)
				{
					sb.AppendFormat(CultureInfo.InvariantCulture, "AddVertex,{0:0.#####},{1:0.#####},{2:0.#####},{3:0.###},{4:0.###},{5:0.###}\n", v[i].X, v[i].Y, v[i].Z, n[i].X, n[i].Y, n[i].Z);
				}
				foreach (int[] f in faces)
				{
					sb.Append("AddFace");
					foreach (int i in f) sb.Append(',').Append(i.ToString(CultureInfo.InvariantCulture));
					sb.Append('\n');
				}
				if (photo && Photo != null)
				{
					sb.Append("LoadTexture,").Append(Photo.Texture).Append('\n');
					for (int i = 0; i < v.Count; i++)
					{
						Vector2 uv = Photo.At(v[i].X, v[i].Y);
						sb.AppendFormat(CultureInfo.InvariantCulture, "SetTextureCoordinates,{0},{1:0.######},{2:0.######}\n", i, uv.X, uv.Y);
					}
					// the sides a little darker than the faces, as the photo's light falls on the faces
					bool face = n.TrueForAll(x => x.Z > 0.9);
					int k = face ? 255 : 205;
					sb.AppendFormat(CultureInfo.InvariantCulture, "SetColor,{0},{0},{0}\n", k);
				}
				else
				{
					sb.AppendFormat(CultureInfo.InvariantCulture, "SetColor,{0},{1},{2}\n", r, g, b);
				}
			}
			public override string ToString() => sb.ToString();
		}

		private const int Seg = 32;

		/// <summary>A flat ring (or disc, r0 = 0) at height z, facing out.</summary>
		private static void Ring(Csv csv, double r0, double r1, double z, int r, int g, int b)
		{
			var v = new List<Vector3>(); var n = new List<Vector3>(); var f = new List<int[]>();
			for (int k = 0; k < Seg; k++)
			{
				double a = 2 * Math.PI * k / Seg;
				v.Add(new Vector3(r1 * Math.Cos(a), r1 * Math.Sin(a), z)); n.Add(new Vector3(0, 0, 1));
				v.Add(new Vector3(r0 * Math.Cos(a), r0 * Math.Sin(a), z)); n.Add(new Vector3(0, 0, 1));
			}
			for (int k = 0; k < Seg; k++)
			{
				int a = 2 * k, b2 = 2 * ((k + 1) % Seg);
				f.Add(r0 > 0 ? new[] { a, b2, b2 + 1, a + 1 } : new[] { a, b2, a + 1 });
			}
			csv.Mesh(v, n, f, r, g, b);
		}

		/// <summary>A tube's outside, radius rad, from z0 to z1.</summary>
		private static void Tube(Csv csv, double rad, double z0, double z1, int r, int g, int b)
		{
			var v = new List<Vector3>(); var n = new List<Vector3>(); var f = new List<int[]>();
			for (int k = 0; k < Seg; k++)
			{
				double a = 2 * Math.PI * k / Seg;
				Vector3 d = new Vector3(Math.Cos(a), Math.Sin(a), 0);
				v.Add(new Vector3(rad * d.X, rad * d.Y, z0)); n.Add(d);
				v.Add(new Vector3(rad * d.X, rad * d.Y, z1)); n.Add(d);
			}
			for (int k = 0; k < Seg; k++)
			{
				int a = 2 * k, b2 = 2 * ((k + 1) % Seg);
				f.Add(new[] { a, b2, b2 + 1, a + 1 });
			}
			csv.Mesh(v, n, f, r, g, b);
		}

		private static string Body(double plate, double disc, Photo photo)
		{
			Csv csv = new Csv { Photo = photo };
			if (plate > 0.0)
			{
				// the escutcheon: a square plate on the wall (its back a little into the wall, so no gap shows on a bent one)
				double h = plate / 2, z0 = -0.002, z1 = PlateT;
				var v = new List<Vector3> { new Vector3(-h, -h, z1), new Vector3(h, -h, z1), new Vector3(h, h, z1), new Vector3(-h, h, z1) };
				var n = new List<Vector3> { new Vector3(0, 0, 1), new Vector3(0, 0, 1), new Vector3(0, 0, 1), new Vector3(0, 0, 1) };
				csv.Mesh(v, n, new List<int[]> { new[] { 0, 1, 2, 3 } }, 168, 170, 174);
				v = new List<Vector3>(); n = new List<Vector3>(); var f = new List<int[]>();
				Vector3[] c = { new Vector3(-h, -h, 0), new Vector3(h, -h, 0), new Vector3(h, h, 0), new Vector3(-h, h, 0) };
				for (int i = 0; i < 4; i++)
				{
					Vector3 a = c[i], b = c[(i + 1) % 4], out_ = Vector3.Normalize((a + b) * 0.5);
					int k = v.Count;
					v.Add(new Vector3(a.X, a.Y, z0)); v.Add(new Vector3(b.X, b.Y, z0)); v.Add(new Vector3(b.X, b.Y, z1)); v.Add(new Vector3(a.X, a.Y, z1));
					for (int j = 0; j < 4; j++) n.Add(out_);
					f.Add(new[] { k, k + 1, k + 2, k + 3 });
				}
				csv.Mesh(v, n, f, 140, 142, 146);
				// four screws in its corners (the photo has its own)
				if (photo == null)
				{
					foreach (Vector3 s in c)
					{
						Screw(csv, s.X * 0.8, s.Y * 0.8, z1);
					}
				}
			}
			// the rosette, with the three positions: OFF at the top, ON and CREW a step either side
			double zr = PlateT + DiscT;
			Tube(csv, disc, -0.002, zr, 186, 188, 192);
			Ring(csv, BarrelR, disc, zr, 214, 216, 220);
			for (int i = -1; i <= 1 && photo == null; i++)
			{
				double a = Math.PI / 2 + i * VrKey.Step, rr = (disc + BarrelR) / 2;
				Dot(csv, rr * Math.Cos(a), rr * Math.Sin(a), zr, i == 0 ? 0.0016 : 0.0013);
			}
			return csv.ToString();
		}

		private static void Dot(Csv csv, double x, double y, double z, double r)
		{
			var v = new List<Vector3>(); var n = new List<Vector3>(); var f = new List<int[]>();
			int seg = 12;
			v.Add(new Vector3(x, y, z + 0.0002)); n.Add(new Vector3(0, 0, 1));
			for (int k = 0; k < seg; k++)
			{
				double a = 2 * Math.PI * k / seg;
				v.Add(new Vector3(x + r * Math.Cos(a), y + r * Math.Sin(a), z + 0.0002)); n.Add(new Vector3(0, 0, 1));
			}
			for (int k = 0; k < seg; k++) f.Add(new[] { 0, 1 + k, 1 + (k + 1) % seg });
			csv.Mesh(v, n, f, 30, 30, 32);
		}

		private static void Screw(Csv csv, double x, double y, double z)
		{
			var v = new List<Vector3>(); var n = new List<Vector3>(); var f = new List<int[]>();
			int seg = 12; double r = 0.0022, h = 0.0008;
			v.Add(new Vector3(x, y, z + h)); n.Add(new Vector3(0, 0, 1));
			for (int k = 0; k < seg; k++)
			{
				double a = 2 * Math.PI * k / seg;
				v.Add(new Vector3(x + r * Math.Cos(a), y + r * Math.Sin(a), z)); n.Add(Vector3.Normalize(new Vector3(Math.Cos(a), Math.Sin(a), 1.5)));
			}
			for (int k = 0; k < seg; k++) f.Add(new[] { 0, 1 + k, 1 + (k + 1) % seg });
			csv.Mesh(v, n, f, 120, 122, 126);
		}

		/// <summary>The barrel: a short chrome cylinder, its face with a square keyway (a diamond, the Vapor key's square
		/// tip turned 45 degrees), going in to the back.</summary>
		private static string Barrel(Photo photo)
		{
			Csv csv = new Csv { Photo = photo };
			double z0 = PlateT + DiscT - 0.001, z1 = Proud;
			Tube(csv, BarrelR, z0, z1, 196, 198, 204);
			// the face: from the circle in to the diamond |x| + |y| = Keyway, sampled at the same angles
			var v = new List<Vector3>(); var n = new List<Vector3>(); var f = new List<int[]>();
			for (int k = 0; k < Seg; k++)
			{
				double a = 2 * Math.PI * k / Seg, c = Math.Cos(a), s = Math.Sin(a), d = Keyway / (Math.Abs(c) + Math.Abs(s));
				v.Add(new Vector3(BarrelR * c, BarrelR * s, z1)); n.Add(new Vector3(0, 0, 1));
				v.Add(new Vector3(d * c, d * s, z1)); n.Add(new Vector3(0, 0, 1));
			}
			for (int k = 0; k < Seg; k++)
			{
				int a = 2 * k, b = 2 * ((k + 1) % Seg);
				f.Add(new[] { a, b, b + 1, a + 1 });
			}
			csv.Mesh(v, n, f, 226, 228, 232);
			// the keyway's walls and bottom, dark
			Vector3[] q = { new Vector3(Keyway, 0, 0), new Vector3(0, Keyway, 0), new Vector3(-Keyway, 0, 0), new Vector3(0, -Keyway, 0) };
			v = new List<Vector3>(); n = new List<Vector3>(); f = new List<int[]>();
			double zb = z1 - KeywayDepth;
			for (int i = 0; i < 4; i++)
			{
				Vector3 a = q[i], b = q[(i + 1) % 4], inwardN = Vector3.Normalize(-(a + b));
				int k = v.Count;
				v.Add(new Vector3(a.X, a.Y, z1)); v.Add(new Vector3(a.X, a.Y, zb)); v.Add(new Vector3(b.X, b.Y, zb)); v.Add(new Vector3(b.X, b.Y, z1));
				for (int j = 0; j < 4; j++) n.Add(inwardN);
				f.Add(new[] { k, k + 1, k + 2, k + 3 });
			}
			int bot = v.Count;
			for (int i = 0; i < 4; i++) { v.Add(new Vector3(q[i].X, q[i].Y, zb)); n.Add(new Vector3(0, 0, 1)); }
			f.Add(new[] { bot, bot + 1, bot + 2, bot + 3 });
			csv.Mesh(v, n, f, 22, 22, 24, false);
			return csv.ToString();
		}
	}
}
