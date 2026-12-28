// OpenBVE VR: lifting a button's cap or a lamp's lens out of a cab model (step 10, DESIGN §13).
//
// Many cabs model their panel buttons as part of one big cab object (the R142's door panel is in CabMain.b3d), so there
// is no part to push. vr.xml can name a spot on such a part instead (<Button from=... at=...>, <Lamp from=... at=...>):
// every triangle of the part that lies within `radius` of the line through `at` along `push` is copied into a new part of
// its own, with the same textures, and the original triangles are folded to nothing (in memory only: the train's files
// are never touched). The new part looks exactly as before and can now move or light up.
//
// A button is split in two: the cap (the triangles at the very bottom of the cut, its face) and the sleeve (the rest: the
// short wall round the cap). The cap moves in; the sleeve is stretched so the wall follows it down and no gap opens.
//
// Copy (step 10b, conductor mode): the triangles of a cab part inside a box are copied into another car's body, onto a
// part of it that has the same flat picture (the R142's B cars carry the door panel only as a painted plate). The copy is
// mirrored as that car is when it runs reversed, and moves with the part it sits on (its sway).
using System;
using System.Collections.Generic;
using System.Globalization;
using LibRender2;
using LibRender2.Trains;
using OpenBveApi.Colors;
using OpenBveApi.FunctionScripting;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.World;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrCabLift
	{
		/// <summary>How far along the push direction from `at` the cut reaches, either way (metres).</summary>
		private const double Reach = 0.02;
		/// <summary>Triangles this close to the deepest point of the cut are the cap.</summary>
		private const double CapTolerance = 0.0002;
		/// <summary>A lamp that is off is drawn this much darker than its photo (which was taken lit, or flash-lit).</summary>
		private const double LampOff = 0.55;
		/// <summary>How far in front of a lit lamp its glow layer floats (metres), so the two don't fight in the depth test.</summary>
		private const double GlowLift = 0.0003;
		/// <summary>Two copies of a painted panel closer than this are one panel (metres).</summary>
		private const double PaintedLayers = 0.008;

		internal sealed class Lifted
		{
			internal AnimatedObject Cap, Sleeve;
			/// <summary>How deep the sleeve's wall is, front to back, along the push direction (metres).</summary>
			internal double SleeveDepth;
			internal int CapTriangles, SleeveTriangles;
		}

		private struct Triangle
		{
			internal MeshFaceVertex A, B, C;
			internal ushort Material;
			internal FaceFlags Face2;
		}

		/// <summary>Meshes we folded triangles out of, whose buffers must be rebuilt (with whether they are dynamic).</summary>
		private static readonly Dictionary<Mesh, bool> changed = new Dictionary<Mesh, bool>();
		/// <summary>Cab parts' own copies, made before the first cut (see Cut).</summary>
		private static readonly HashSet<StaticObject> privateCopies = new HashSet<StaticObject>();

		/// <summary>A lifted cap's part name: the button's name and its control number, as two panels can have buttons
		/// of the same name (the R142's two door panels), and buttons find their cap by it.</summary>
		private static string LiftName(string name, int control) => "vr-lift:" + name + "#" + control.ToString(CultureInfo.InvariantCulture);

		/// <summary>Cuts a button (cap + sleeve) or, with a lit colour, a lamp (one part, unlit and lit states that follow
		/// vrstate[control]) out of the cab part named by file (car -1: the driver's cab; else that car's body, a part made by
		/// Copy, say). Null if there was nothing there.</summary>
		internal static Lifted Cut(TrainBase train, int car, string file, Vector3 at, Vector3 push, double radius, string name, Color24? lit, int control, bool square = false, Color24? glow = null)
		{
			AnimatedObject source = VrCabButtons.FindPart(train, car, file, -1);
			if (source?.States == null || source.States.Length == 0)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": no cab part " + file + " to lift it from.");
				return null;
			}
			ObjectState sourceState = source.States[Math.Max(0, Math.Min(source.States.Length - 1, source.CurrentState))];
			if (sourceState.Prototype?.Mesh?.Faces == null || sourceState.Prototype.Mesh.Vertices == null)
			{
				return null;
			}
			OwnCopy(source, sourceState);
			Mesh mesh = sourceState.Prototype.Mesh;
			push = Vector3.Normalize(push);
			List<Triangle> found = Collect(mesh, v => Inside(mesh, v, at, push, radius), true);
			if (found.Count == 0)
			{
				// Nothing modelled there: a panel painted on a flat wall (the R142A's). Make the cap from the picture.
				Lifted painted = Paint(source, sourceState, mesh, at, push, radius, lit, control, name, square, glow);
				if (painted != null)
				{
					return painted;
				}
				Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR: {0}: nothing of {1} within {2:0.0} mm of {3}; not lifted.", name, file, radius * 1000, at));
				return null;
			}
			changed[mesh] = sourceState.Prototype.Dynamic;

			// cap and sleeve: the cap is what lies at the bottom of the cut
			double deepest = double.MinValue, front = double.MaxValue;
			foreach (Triangle t in found)
			{
				deepest = Math.Max(deepest, Math.Max(Along(mesh, t.A, at, push), Math.Max(Along(mesh, t.B, at, push), Along(mesh, t.C, at, push))));
			}
			List<Triangle> cap = new List<Triangle>(), sleeve = new List<Triangle>();
			foreach (Triangle t in found)
			{
				bool bottom = Along(mesh, t.A, at, push) >= deepest - CapTolerance && Along(mesh, t.B, at, push) >= deepest - CapTolerance && Along(mesh, t.C, at, push) >= deepest - CapTolerance;
				if (lit != null || bottom)
				{
					cap.Add(t);
				}
				else
				{
					sleeve.Add(t);
					front = Math.Min(front, Math.Min(Along(mesh, t.A, at, push), Math.Min(Along(mesh, t.B, at, push), Along(mesh, t.C, at, push))));
				}
			}
			Lifted result = new Lifted { CapTriangles = cap.Count, SleeveTriangles = sleeve.Count, SleeveDepth = sleeve.Count > 0 ? deepest - front : 0.0 };
			StaticObject unlit = Build(mesh, cap, lit, false, push);
			if (lit != null)
			{
				result.Cap = Derive(source,
					new[] { new ObjectState(unlit) { Translation = sourceState.Translation }, new ObjectState(Build(mesh, cap, lit, true, push)) { Translation = sourceState.Translation } },
					new FunctionScript(Program.CurrentHost, "vrstate[" + control.ToString(CultureInfo.InvariantCulture) + "]", true), LiftName(name, control));
			}
			else
			{
				result.Cap = ButtonCap(source, sourceState, mesh, cap, glow, push, control, name);
				if (sleeve.Count > 0)
				{
					result.Sleeve = Derive(source, new[] { new ObjectState(Build(mesh, sleeve, null, false, push)) { Translation = sourceState.Translation } }, null, LiftName(name, control) + "/sleeve");
				}
			}
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR: lifted {0} out of {1}: {2} triangle(s){3}.", name, file, cap.Count,
				sleeve.Count > 0 ? " + a " + sleeve.Count + "-triangle sleeve " + (result.SleeveDepth * 1000).ToString("0.0", CultureInfo.InvariantCulture) + " mm deep" : lit != null ? " (a lamp)" : ""));
			return result;
		}

		/// <summary>The object loader keeps the first copy of every file it loads and hands out clones of it later: fold
		/// triangles out of that and every later load of the train would lose them too. So the part gets a copy of its own
		/// first. (Faces already on show keep drawing: they draw from the part's current prototype.)</summary>
		private static void OwnCopy(AnimatedObject source, ObjectState sourceState)
		{
			if (privateCopies.Contains(sourceState.Prototype)) return;
			StaticObject shared = sourceState.Prototype;
			StaticObject own = (StaticObject)shared.Clone();
			own.Mesh.VAO = null;
			own.Mesh.BoundingBox = shared.Mesh.BoundingBox;
			foreach (ObjectState s in source.States)
			{
				if (s.Prototype == shared) s.Prototype = own;
			}
			if (source.internalObject != null && source.internalObject.Prototype == shared) source.internalObject.Prototype = own;
			privateCopies.Add(own);
			changed[own.Mesh] = own.Dynamic; // its drawing buffers are made in Rebuild, even if nothing ends up lifted out of it
		}

		/// <summary>Lifts everything of the cab part `file` drawn with the picture `texture` (its file name, any folder) out as a
		/// part of its own, with the source's animation and position: a pull cord, say (VrCord). Null if nothing uses it.</summary>
		internal static AnimatedObject CutTexture(TrainBase train, int car, string file, string texture, string name)
		{
			AnimatedObject source = VrCabButtons.FindPart(train, car, file, -1);
			if (source?.States == null || source.States.Length == 0)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": no cab part " + file + " to lift it from.");
				return null;
			}
			ObjectState sourceState = source.States[Math.Max(0, Math.Min(source.States.Length - 1, source.CurrentState))];
			if (sourceState.Prototype?.Mesh?.Faces == null || sourceState.Prototype.Mesh.Vertices == null) return null;
			OwnCopy(source, sourceState);
			Mesh mesh = sourceState.Prototype.Mesh;
			bool[] uses = new bool[mesh.Materials.Length];
			for (int i = 0; i < uses.Length; i++)
			{
				string path = (mesh.Materials[i].DaytimeTexture?.Origin as OpenBveApi.Textures.PathOrigin)?.Path;
				uses[i] = path != null && string.Equals(System.IO.Path.GetFileName(path), texture, StringComparison.OrdinalIgnoreCase);
			}
			List<Triangle> found = Collect(mesh, v => true, true, m => m < uses.Length && uses[m]);
			if (found.Count == 0)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": nothing of " + file + " is drawn with " + texture + "; not lifted.");
				return null;
			}
			changed[mesh] = sourceState.Prototype.Dynamic;
			StaticObject part = Build(mesh, found, null, false, new Vector3(0, 0, 1));
			Program.FileSystem.AppendToLogFile("VR: lifted " + name + " out of " + file + ": " + found.Count + " triangle(s) drawn with " + texture + ".");
			return Derive(source, new[] { new ObjectState(part) { Translation = sourceState.Translation } }, null, "vr-lift:" + name);
		}

		/// <summary>Lifts everything of the cab part `file` lying wholly inside the box min..max (the part's own coordinates;
		/// only what's drawn with `texture`, if given) out as a part of its own, with the source's animation and position: a
		/// window sash built into the cab's wall (VrWindow, DESIGN §17.25). Null if nothing is inside.</summary>
		internal static AnimatedObject CutBox(TrainBase train, int car, string file, Vector3 min, Vector3 max, string texture, string name)
		{
			AnimatedObject source = VrCabButtons.FindPart(train, car, file, -1);
			if (source?.States == null || source.States.Length == 0)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": no cab part " + file + " to lift it from.");
				return null;
			}
			ObjectState sourceState = source.States[Math.Max(0, Math.Min(source.States.Length - 1, source.CurrentState))];
			if (sourceState.Prototype?.Mesh?.Faces == null || sourceState.Prototype.Mesh.Vertices == null) return null;
			OwnCopy(source, sourceState);
			Mesh mesh = sourceState.Prototype.Mesh;
			Func<ushort, bool> usesMaterial = null;
			if (!string.IsNullOrEmpty(texture))
			{
				bool[] uses = new bool[mesh.Materials.Length];
				for (int i = 0; i < uses.Length; i++)
				{
					string path = (mesh.Materials[i].DaytimeTexture?.Origin as OpenBveApi.Textures.PathOrigin)?.Path;
					uses[i] = path != null && string.Equals(System.IO.Path.GetFileName(path), texture, StringComparison.OrdinalIgnoreCase);
				}
				usesMaterial = m => m < uses.Length && uses[m];
			}
			List<Triangle> found = Collect(mesh, v =>
			{
				Vector3 c = mesh.Vertices[v.Index].Coordinates;
				return c.X >= min.X && c.X <= max.X && c.Y >= min.Y && c.Y <= max.Y && c.Z >= min.Z && c.Z <= max.Z;
			}, true, usesMaterial);
			if (found.Count == 0)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": nothing of " + file + " inside its box; not lifted.");
				return null;
			}
			changed[mesh] = sourceState.Prototype.Dynamic;
			StaticObject part = Build(mesh, found, null, false, new Vector3(0, 0, 1));
			Program.FileSystem.AppendToLogFile("VR: lifted " + name + " out of " + file + ": " + found.Count + " triangle(s) inside its box.");
			return Derive(source, new[] { new ObjectState(part) { Translation = sourceState.Translation } }, null, "vr-lift:" + name);
		}

		/// <summary>A window sash made from the cab's own photo of it (DESIGN §17.41).</summary>
		internal sealed class Sash
		{
			internal AnimatedObject Part;
			/// <summary>The middle of its top bar on the inside, the way down along the wall, and the way out (the part's coordinates).</summary>
			internal Vector3 Handle, Down, Outward;
			/// <summary>From shut to its bottom edge on the sill (metres).</summary>
			internal double Travel;
			/// <summary>Wall triangles still showing the painted top bar behind the sash (0: it's cut away, and an open window is open).</summary>
			internal int BarLeft;
			/// <summary>The cab's wall round the window, less what was cut, and whether no more than that went.</summary>
			internal AnimatedObject Wall;
			internal bool WallKept;
		}

		private const double SashGap = 0.003, SashThick = 0.014;

		/// <summary>A flat bit of a part that shows a photo: from the photo's pixels to places in the part, and to its texture.</summary>
		private sealed class OnPhoto
		{
			internal Triangle Wall;
			internal Vector3 Normal;
			private Vector2 ua, ub, uc;
			private Vector3 pa, e1, e2;
			private double u0, v0;
			private double[] size;

			/// <summary>The triangle showing that pixel that scores best (by its normal, length 1, its area and where on it the
			/// pixel is; 0 or less: not that one). Null if none.</summary>
			internal static OnPhoto Find(Mesh mesh, string photo, double[] size, double x, double y, Func<Vector3, double, Vector3, double> score)
			{
				double mu = x / size[0], mv = y / size[1], best = 0.0;
				OnPhoto found = null;
				foreach (Triangle t in Collect(mesh, v => true, false))
				{
					string path = (mesh.Materials[t.Material].DaytimeTexture?.Origin as OpenBveApi.Textures.PathOrigin)?.Path;
					if (path == null || !string.Equals(System.IO.Path.GetFileName(path), photo, StringComparison.OrdinalIgnoreCase)) continue;
					Vector2 a = mesh.Vertices[t.A.Index].TextureCoordinates, b = mesh.Vertices[t.B.Index].TextureCoordinates, c = mesh.Vertices[t.C.Index].TextureCoordinates;
					Vector3 p = mesh.Vertices[t.A.Index].Coordinates, q = mesh.Vertices[t.B.Index].Coordinates - p, w = mesh.Vertices[t.C.Index].Coordinates - p, n = Vector3.Cross(q, w);
					double area = n.Norm();
					if (area < 1e-12) continue;
					// the picture repeats: which copy of it this triangle shows
					for (int i = (int)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X)) - mu); i <= Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X)) - mu); i++)
					{
						for (int j = (int)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - mv); j <= Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y)) - mv); j++)
						{
							if (!InPicture(a, b, c, mu + i, mv + j, out double s, out double r) || s < -1e-6 || r < -1e-6 || s + r > 1.000001) continue;
							double good = score(n / area, area, p + q * s + w * r);
							if (good <= best) continue;
							best = good;
							found = new OnPhoto { Wall = t, Normal = n / area, ua = a, ub = b, uc = c, pa = p, e1 = q, e2 = w, u0 = i, v0 = j, size = size };
						}
					}
				}
				return found;
			}

			internal Vector2 Uv(double x, double y) => new Vector2(x / size[0] + u0, y / size[1] + v0);

			internal Vector3 At(double x, double y)
			{
				Vector2 uv = Uv(x, y);
				InPicture(ua, ub, uc, uv.X, uv.Y, out double s, out double r);
				return pa + e1 * s + e2 * r;
			}
		}

		/// <summary>A reverser's arrow made from the console's photo of it (VrReverser). Its own coordinates: the pivot at 0,
		/// as it stands in neutral.</summary>
		internal sealed class Arrow
		{
			internal AnimatedObject Part, Cover;
			/// <summary>Out of the console; where its tip and tail are and where it's pinched; across it.</summary>
			internal Vector3 Normal, Tip, Tail, Middle, Across;
			/// <summary>Where the console's label for forward is from the pivot (a direction).</summary>
			internal Vector3 Forward;
			/// <summary>One position's turn (radians).</summary>
			internal double Turn;
		}

		private const double ArrowBevel = 0.0018, CoverLift = 0.0008;

		/// <summary>Makes a reverser's arrow that turns out of one only painted on a level console: `shape` raised `rise`
		/// (metres from the pivot, towards the tip and to the right of that, tip first), its top the photo's own arrow
		/// (`outline`, the same corners), turning about `pivot` with the train's reverser; and a cover over the painted one,
		/// showing the console `clean` pixels away, with the marks that were under it put back (`mark`, seven numbers each: a copy of
		/// another, from x, y, half its width and height, to x, y; 1, or -1 to turn it left for right). The rest are pixels of the photo, which is taken
		/// at an angle and stretched, so the painted outline isn't the arrow's shape. Null if that photo isn't there.</summary>
		internal static Arrow MakeArrow(TrainBase train, string file, string photo, double[] size, double[] pivot, double[] shape, double[] outline, double[] neutral, double[] forward, double[] cover, double[] clean, double[] mark, double rise, bool upper = false)
		{
			AnimatedObject source = VrCabButtons.FindPart(train, -1, file, -1);
			ObjectState sourceState = source?.States != null && source.States.Length > 0 ? source.States[Math.Max(0, Math.Min(source.States.Length - 1, source.CurrentState))] : null;
			Mesh mesh = sourceState?.Prototype?.Mesh;
			// (a console top: of the faces with that pixel, the most level, or the uppermost of the level ones: the R160A's
			// console is two sheets, the lower one never seen)
			OnPhoto there = mesh?.Faces == null || mesh.Vertices == null ? null : OnPhoto.Find(mesh, photo, size, pivot[0], pivot[1], (normal, area, at) => upper ? (Math.Abs(normal.Y) > 0.5 ? 100.0 + at.Y : 0.0) : Math.Abs(normal.Y) - 0.5);
			if (there == null || source.RotateXFunction != null || source.RotateYFunction != null || source.RotateZFunction != null)
			{
				Program.FileSystem.AppendToLogFile("VR: reverser: " + (mesh == null ? "no cab part " + file : there == null ? photo + " isn't level on " + file + " there" : file + " turns by itself") + "; not made.");
				return null;
			}
			Vector3 n = there.Normal.Y < 0.0 ? -there.Normal : there.Normal, centre = there.At(pivot[0], pivot[1]);
			Vector3 From(double x, double y) => there.At(x, y) - centre;
			double Between(Vector3 a, Vector3 b) => Math.Atan2(Vector3.Dot(n, Vector3.Cross(a, b)), Vector3.Dot(a, b));
			Vector3 rest = Vector3.Normalize(From(neutral[0], neutral[1])), ahead = Vector3.Normalize(From(forward[0], forward[1])), right = Vector3.Cross(n, rest);
			double turn = Between(rest, ahead);
			int count = outline.Length / 2;
			double mx = 0.0, my = 0.0;
			Vector3 middle = Vector3.Zero;
			Vector3 Place(int k) => rest * shape[2 * (k % count)] + right * shape[2 * (k % count) + 1];
			for (int k = 0; k < count; k++) { mx += outline[2 * k] / count; my += outline[2 * k + 1] / count; middle += Place(k) / count; }

			// a corner of the outline, drawn in towards the middle by `inset` of the way, `up` off the console, with the picture
			// from `shown` of the way in
			List<VertexTemplate> vertices = new List<VertexTemplate>();
			List<Triangle> triangles = new List<Triangle>();
			int Corner(int k, double inset, double up, double shown)
			{
				double x = outline[2 * (k % count)], y = outline[2 * (k % count) + 1];
				Vector3 at = Place(k);
				vertices.Add(new Vertex(at + (middle - at) * inset + n * up, there.Uv(x + (mx - x) * shown, y + (my - y) * shown)));
				return vertices.Count - 1;
			}
			void Face(Vector3 normal, params int[] v)
			{
				for (int k = 1; k + 1 < v.Length; k++)
				{
					triangles.Add(new Triangle { A = new MeshFaceVertex(v[0], normal), B = new MeshFaceVertex(v[k], normal), C = new MeshFaceVertex(v[k + 1], normal), Material = 0, Face2 = FaceFlags.Face2Mask });
				}
			}
			const double inTop = 0.14, inEdge = 0.10, inFoot = 0.22;
			int[] top = new int[count];
			for (int k = 0; k < count; k++) top[k] = Corner(k, inTop, rise, inTop);
			Face(n, top);
			for (int k = 0; k < count; k++)
			{
				Vector3 a = Place(k), b = Place(k + 1);
				Vector3 side = Vector3.Normalize(Vector3.Cross(b - a, n));
				if (Vector3.Dot(side, a - middle) < 0.0) side = -side;
				Face(Vector3.Normalize(side + n), Corner(k, inTop, rise, inTop), Corner(k + 1, inTop, rise, inTop), Corner(k + 1, 0.0, rise - ArrowBevel, inEdge), Corner(k, 0.0, rise - ArrowBevel, inEdge));
				Face(side, Corner(k, 0.0, rise - ArrowBevel, inEdge), Corner(k + 1, 0.0, rise - ArrowBevel, inEdge), Corner(k + 1, 0.0, 0.0, inFoot), Corner(k, 0.0, 0.0, inFoot));
			}
			MeshMaterial[] material = { mesh.Materials[there.Wall.Material] };
			Mesh arrowMesh = new Mesh { Vertices = vertices.ToArray(), Faces = new MeshFace[0], Materials = material };
			// the console over the painted one
			List<VertexTemplate> flat = new List<VertexTemplate>();
			List<Triangle> patch = new List<Triangle>();
			double cx = 0.0, cy = 0.0;
			int edge = cover.Length / 2;
			for (int k = 0; k < edge; k++) { cx += cover[2 * k] / edge; cy += cover[2 * k + 1] / edge; }
			void Lay(double x, double y) => flat.Add(new Vertex(there.At(x, y) + n * CoverLift, there.Uv(x + clean[0], y + clean[1])));
			Lay(cx, cy);
			for (int k = 0; k < edge; k++) Lay(cover[2 * k], cover[2 * k + 1]);
			for (int k = 0; k < edge; k++) patch.Add(new Triangle { A = new MeshFaceVertex(0, n), B = new MeshFaceVertex(1 + k, n), C = new MeshFaceVertex(1 + (k + 1) % edge, n), Material = 0, Face2 = FaceFlags.Face2Mask });
			for (int m = 0; m + 7 <= mark.Length; m += 7)
			{
				double hw = mark[m + 2], hh = mark[m + 3], turned = mark[m + 6] < 0.0 ? -1.0 : 1.0;
				int first = flat.Count;
				foreach (var c in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
				{
					flat.Add(new Vertex(there.At(mark[m + 4] + c.Item1 * hw, mark[m + 5] + c.Item2 * hh) + n * (1.4 * CoverLift), there.Uv(mark[m] + turned * c.Item1 * hw, mark[m + 1] + c.Item2 * hh)));
				}
				patch.Add(new Triangle { A = new MeshFaceVertex(first, n), B = new MeshFaceVertex(first + 1, n), C = new MeshFaceVertex(first + 2, n), Material = 0, Face2 = FaceFlags.Face2Mask });
				patch.Add(new Triangle { A = new MeshFaceVertex(first, n), B = new MeshFaceVertex(first + 2, n), C = new MeshFaceVertex(first + 3, n), Material = 0, Face2 = FaceFlags.Face2Mask });
			}
			Mesh coverMesh = new Mesh { Vertices = flat.ToArray(), Faces = new MeshFace[0], Materials = material };

			double far = 0.0;
			for (int k = 1; k < count; k++) far = Math.Max(far, -shape[2 * k]);
			Vector3 tip = Place(0), tail = rest * -far;
			AnimatedObject part = Derive(source, new[] { new ObjectState(Build(arrowMesh, triangles, null, false, Vector3.Zero)) { Translation = Matrix4D.CreateTranslation(centre.X, centre.Y, -centre.Z) * sourceState.Translation } }, null, "vr-reverser");
			// the train's reverser turns it: -1, 0, 1 times one position's turn, the way forward is
			part.RotateYDirection = turn < 0.0 ? -n : n;
			part.RotateYFunction = new FunctionScript(Program.CurrentHost, "reverserNotch * " + Math.Abs(turn).ToString("0.0000", CultureInfo.InvariantCulture), true);
			part.RotateYDamping = new Damping(25.0, 0.8);
			Arrow made = new Arrow
			{
				Part = part,
				Cover = Derive(source, new[] { new ObjectState(Build(coverMesh, patch, null, false, Vector3.Zero)) { Translation = sourceState.Translation } }, null, "vr-reverser/cover"),
				Normal = n, Tip = tip + n * (0.6 * rise), Tail = tail + n * (0.6 * rise), Middle = middle + n * (0.7 * rise), Across = right, Forward = ahead, Turn = Math.Abs(turn)
			};
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR: made the reverser's arrow from {0}: {1:0} mm long, {2:0} mm high, {3:0} degrees a position, at {4}.",
				photo, 1000.0 * (tip - tail).Norm(), 1000.0 * rise, Math.Abs(turn) * 180.0 / Math.PI, centre));
			return made;
		}

		/// <summary>Makes a sash that can move out of one that's only painted on the cab's wall: a frame 14 mm thick just
		/// inside the wall, both faces carrying the wall's own picture of it (with the picture's see-through pane, so its
		/// corners and latches stay), its edges the frame's colours. The places are pixels of the photo (left, top, right,
		/// bottom): `frame` round the outside of the sash, `pane` round its opening, `sill` the line its bottom edge comes
		/// down to; `cut` what the wall itself loses (null: the top bar). The wall may lean. Null if that photo isn't on the part there.</summary>
		internal static Sash MakeSash(TrainBase train, int car, string file, string photo, double[] size, double[] frame, double[] pane, double sill, double[] cut, string name)
		{
			AnimatedObject source = VrCabButtons.FindPart(train, car, file, -1);
			ObjectState sourceState = source?.States != null && source.States.Length > 0 ? source.States[Math.Max(0, Math.Min(source.States.Length - 1, source.CurrentState))] : null;
			Mesh mesh = sourceState?.Prototype?.Mesh;
			if (mesh?.Faces == null || mesh.Vertices == null)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": no part " + file + (car < 0 ? " in the driver's cab" : " in car " + car) + "; not made.");
				return null;
			}
			// the wall triangle the pane's middle is painted on (the biggest, if the photo is used more than once)
			OnPhoto there = OnPhoto.Find(mesh, photo, size, 0.5 * (pane[0] + pane[2]), 0.5 * (pane[1] + pane[3]), (normal, area, at) => area);
			if (there == null)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": " + photo + " isn't on " + file + " there; not made.");
				return null;
			}
			Triangle wall = there.Wall;
			Vector2 Uv(double x, double y) => there.Uv(x, y);
			Vector3 At(double x, double y) => there.At(x, y);
			Vector3 inward = there.Normal;
			if (inward.X * At(0.5 * (pane[0] + pane[2]), 0.5 * (pane[1] + pane[3])).X > 0.0) inward = -inward; // towards the car's middle
			double midX = 0.5 * (frame[0] + frame[2]);
			Vector3 fall = At(midX, frame[3]) - At(midX, frame[1]);
			if (fall.Y > 0.0)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": " + photo + " is upside down there; not made.");
				return null;
			}
			List<VertexTemplate> vertices = new List<VertexTemplate>();
			List<Triangle> triangles = new List<Triangle>();
			void Quad(Vector3 normal, params (double X, double Y, double Px, double Py, double Lift)[] corner)
			{
				int first = vertices.Count;
				foreach (var c in corner) vertices.Add(new Vertex(At(c.X, c.Y) + inward * c.Lift, Uv(c.Px, c.Py)));
				MeshFaceVertex V(int k) => new MeshFaceVertex(first + k, normal);
				triangles.Add(new Triangle { A = V(0), B = V(1), C = V(2), Material = 0, Face2 = FaceFlags.Face2Mask });
				triangles.Add(new Triangle { A = V(0), B = V(2), C = V(3), Material = 0, Face2 = FaceFlags.Face2Mask });
			}
			const double back = SashGap, front = SashGap + SashThick;
			double fl = frame[0], ft = frame[1], fr = frame[2], fb = frame[3];
			Quad(inward, (fl, ft, fl, ft, front), (fr, ft, fr, ft, front), (fr, fb, fr, fb, front), (fl, fb, fl, fb, front));
			Quad(-inward, (fl, ft, fl, ft, back), (fr, ft, fr, ft, back), (fr, fb, fr, fb, back), (fl, fb, fl, fb, back));
			// the edges round the outside and round the opening, in the picture's colours just inside the frame there
			Vector3 downward = Vector3.Normalize(fall), across = Vector3.Normalize(At(fr, ft) - At(fl, ft));
			void Edge(double x1, double y1, double x2, double y2, double dx, double dy, Vector3 normal) =>
				Quad(normal, (x1, y1, x1 + dx, y1 + dy, front), (x2, y2, x2 + dx, y2 + dy, front), (x2, y2, x2 + 2 * dx, y2 + 2 * dy, back), (x1, y1, x1 + 2 * dx, y1 + 2 * dy, back));
			double px = Math.Max(2.0, size[0] / 256.0), py = Math.Max(2.0, size[1] / 512.0);
			Edge(fl, ft, fr, ft, 0, py, -downward);
			Edge(fl, fb, fr, fb, 0, -py, downward);
			Edge(fl, ft, fl, fb, px, 0, -across);
			Edge(fr, ft, fr, fb, -px, 0, across);
			// round the opening, but not across its rounded corners (a tenth of it each way)
			double cx = 0.1 * (pane[2] - pane[0]), cy = 0.1 * (pane[3] - pane[1]);
			Edge(pane[0] + cx, pane[1], pane[2] - cx, pane[1], 0, -py, downward);
			Edge(pane[0] + cx, pane[3], pane[2] - cx, pane[3], 0, py, -downward);
			Edge(pane[0], pane[1] + cy, pane[0], pane[3] - cy, -px, 0, across);
			Edge(pane[2], pane[1] + cy, pane[2], pane[3] - cy, px, 0, -across);
			// the painted top bar goes from the wall itself, or an open window would still have it, latches and all. What's
			// left of those faces is a part of its own: a face added to a part already on show is never drawn
			int wallMaterial = wall.Material;
			OwnCopy(source, sourceState);
			Mesh cutMesh = sourceState.Prototype.Mesh;
			if (cut == null) cut = new[] { pane[0], ft, pane[2], pane[1] };
			Mesh wallMesh = new Mesh { Vertices = new VertexTemplate[0], Faces = new MeshFace[0], Materials = cutMesh.Materials };
			List<Triangle> wallLeft = new List<Triangle>();
			// the picture's area the wall shows, and how many layers of it there are behind the bar
			double Shown()
			{
				double sum = 0.0;
				foreach (Mesh m in new[] { cutMesh, wallMesh })
				{
					foreach (Triangle t in m == cutMesh ? Collect(m, v => true, false, k => k == wallMaterial) : wallLeft)
					{
						Vector2 p = m.Vertices[t.A.Index].TextureCoordinates, q = m.Vertices[t.B.Index].TextureCoordinates - p, w = m.Vertices[t.C.Index].TextureCoordinates - p;
						sum += 0.5 * Math.Abs(q.X * w.Y - q.Y * w.X);
					}
				}
				return sum;
			}
			double shownBefore = Shown();
			int layers = Math.Max(1, Showing(midX, 0.5 * (ft + pane[1])));
			wallMesh = CutPicture(cutMesh, wallMaterial, Uv(cut[0], cut[1]), Uv(cut[2], cut[3]), out wallLeft);
			double lost = shownBefore - Shown(), asked = (cut[2] - cut[0]) * (cut[3] - cut[1]) / (size[0] * size[1]);
			changed[cutMesh] = sourceState.Prototype.Dynamic;
			int Showing(double x, double y)
			{
				Vector2 uv = Uv(x, y);
				int n = 0;
				foreach (Mesh m in new[] { cutMesh, wallMesh })
				{
					foreach (Triangle t in m == cutMesh ? Collect(m, v => true, false, k => k == wallMaterial) : wallLeft)
					{
						if (InPicture(m.Vertices[t.A.Index].TextureCoordinates, m.Vertices[t.B.Index].TextureCoordinates, m.Vertices[t.C.Index].TextureCoordinates, uv.X, uv.Y, out double s, out double r)
							&& s >= 0.0 && r >= 0.0 && s + r <= 1.0) n++;
					}
				}
				return n;
			}
			Mesh sashMesh = new Mesh { Vertices = vertices.ToArray(), Faces = new MeshFace[0], Materials = new[] { mesh.Materials[wall.Material] } };
			Sash made = new Sash
			{
				Part = Derive(source, new[] { new ObjectState(Build(sashMesh, triangles, null, false, Vector3.Zero)) { Translation = sourceState.Translation } }, null, "vr-sash:" + name),
				Handle = At(midX, 0.5 * (ft + pane[1])) + inward * front,
				Down = downward,
				Outward = -inward,
				Travel = (At(midX, sill) - At(midX, fb)).Norm(),
				BarLeft = Showing(midX, 0.5 * (ft + pane[1])),
				WallKept = lost > 0.0 && lost < asked * layers * 1.02,
				Wall = wallLeft.Count == 0 ? null : Derive(source, new[] { new ObjectState(Build(wallMesh, wallLeft, null, false, Vector3.Zero)) { Translation = sourceState.Translation } }, null, "vr-wall:" + name)
			};
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR: made the {0} from {1}: {2:0.00} m wide, {3:0.00} m tall, comes down {4:0.00} m.",
				name, photo, (At(fr, ft) - At(fl, ft)).Norm(), fall.Norm(), made.Travel));
			return made;
		}

		/// <summary>The point (u, v) of the picture in a triangle's own terms: a + s (b - a) + t (c - a). False if the
		/// triangle shows no area of it.</summary>
		private struct Corner
		{
			internal Vector3 At, Normal;
			internal Vector2 Uv;
			/// <summary>Where it is in the plane the cutting is done in: its place in the picture, or along and up the wall.</summary>
			internal Vector2 Key;
		}

		/// <summary>Cuts the rectangle lo..hi of its picture out of a mesh's faces of one material (see CutFaces).</summary>
		private static Mesh CutPicture(Mesh mesh, int material, Vector2 lo, Vector2 hi, out List<Triangle> left) =>
			CutFaces(mesh, m => m == material, v => v.TextureCoordinates, x => true, lo, hi, out left);

		/// <summary>Cuts the rectangle lo..hi (of what `key` gives) out of a mesh's faces: each face with a triangle under it is
		/// folded away. Returns what lies round the rectangle, as triangles of a mesh of their own.</summary>
		private static Mesh CutFaces(Mesh mesh, Func<int, bool> uses, Func<VertexTemplate, Vector2> key, Func<double, bool> depth, Vector2 lo, Vector2 hi, out List<Triangle> left)
		{
			List<VertexTemplate> vertices = new List<VertexTemplate>();
			left = new List<Triangle>();
			foreach (MeshFace face in mesh.Faces)
			{
				MeshFaceVertex[] whole = face.Vertices;
				if (whole == null || whole.Length < 3 || !uses(face.Material)) continue;
				List<Triangle> triangles = Collect(new Mesh { Vertices = mesh.Vertices, Faces = new[] { face }, Materials = mesh.Materials }, v => true, false);
				if (!triangles.Exists(t => Under(mesh, t, key, depth, lo, hi))) continue;
				foreach (Triangle t in triangles)
				{
					List<Corner> all = Corners(mesh, t, key);
					if (!Under(mesh, t, key, depth, lo, hi)) { Put(all, vertices, t, left); continue; }
					Put(Clip(all, 0, lo.X, true), vertices, t, left);
					Put(Clip(all, 0, hi.X, false), vertices, t, left);
					List<Corner> between = Clip(Clip(all, 0, lo.X, false), 0, hi.X, true);
					Put(Clip(between, 1, lo.Y, true), vertices, t, left);
					Put(Clip(between, 1, hi.Y, false), vertices, t, left);
				}
				for (int k = 1; k < whole.Length; k++) whole[k].Index = whole[0].Index;
			}
			return new Mesh { Vertices = vertices.ToArray(), Faces = new MeshFace[0], Materials = mesh.Materials };
		}

		private static List<Corner> Corners(Mesh mesh, Triangle t, Func<VertexTemplate, Vector2> key)
		{
			Corner Of(MeshFaceVertex v) => new Corner { At = mesh.Vertices[v.Index].Coordinates, Uv = mesh.Vertices[v.Index].TextureCoordinates, Normal = v.Normal, Key = key(mesh.Vertices[v.Index]) };
			return new List<Corner> { Of(t.A), Of(t.B), Of(t.C) };
		}

		/// <summary>Whether part of a triangle lies in the rectangle, at a depth (x) that counts.</summary>
		private static bool Under(Mesh mesh, Triangle t, Func<VertexTemplate, Vector2> key, Func<double, bool> depth, Vector2 lo, Vector2 hi)
		{
			List<Corner> piece = Clip(Clip(Clip(Clip(Corners(mesh, t, key), 0, lo.X, false), 0, hi.X, true), 1, lo.Y, false), 1, hi.Y, true);
			if (piece.Count < 3) return false;
			double x = 0.0;
			foreach (Corner c in piece) x += c.At.X;
			return depth(x / piece.Count);
		}

		/// <summary>Opens a box min..max (the part's own coordinates) in a side wall of car `car`'s body: a body with a cab wall
		/// of its own, a little off the driver's cab's, shows through that cab's window (the R211A, DESIGN §17.41). What's left
		/// of the faces it cuts comes back as a part of its own (null: nothing was there), and `still` says how many triangles
		/// are left inside the box.</summary>
		internal static AnimatedObject OpenWall(TrainBase train, int car, string file, Vector3 min, Vector3 max, string name, out int still)
		{
			still = 0;
			AnimatedObject source = VrCabButtons.FindPart(train, car, file, -1);
			ObjectState sourceState = source?.States != null && source.States.Length > 0 ? source.States[Math.Max(0, Math.Min(source.States.Length - 1, source.CurrentState))] : null;
			if (sourceState?.Prototype?.Mesh?.Faces == null || sourceState.Prototype.Mesh.Vertices == null)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": no part " + file + " in car " + car + " to open.");
				return null;
			}
			OwnCopy(source, sourceState);
			Mesh mesh = sourceState.Prototype.Mesh;
			Vector2 Key(VertexTemplate v) => new Vector2(v.Coordinates.Z, v.Coordinates.Y);
			bool Depth(double x) => x >= min.X && x <= max.X;
			Vector2 lo = new Vector2(min.Z, min.Y), hi = new Vector2(max.Z, max.Y);
			int before = Collect(mesh, v => true, false).FindAll(t => Under(mesh, t, Key, Depth, lo, hi)).Count;
			Mesh wall = CutFaces(mesh, m => true, Key, Depth, lo, hi, out List<Triangle> left);
			changed[mesh] = sourceState.Prototype.Dynamic;
			still = Collect(mesh, v => true, false).FindAll(t => Under(mesh, t, Key, Depth, lo, hi)).Count + left.FindAll(t => Under(wall, t, Key, Depth, lo, hi)).Count;
			Program.FileSystem.AppendToLogFile("VR: " + name + ": opened " + file + " of car " + car + " behind it (" + before + " triangle(s) cut, " + still + " left in the way).");
			return left.Count == 0 ? null : Derive(source, new[] { new ObjectState(Build(wall, left, null, false, Vector3.Zero)) { Translation = sourceState.Translation } }, null, "vr-wall:" + name);
		}

		/// <summary>The file of the picture `photo` on the driver's cab's part `file`. Null: that part doesn't show it.</summary>
		internal static string PhotoOf(TrainBase train, string file, string photo)
		{
			AnimatedObject source = VrCabButtons.FindPart(train, -1, file, -1);
			Mesh mesh = source?.States != null && source.States.Length > 0 ? source.States[Math.Max(0, Math.Min(source.States.Length - 1, source.CurrentState))].Prototype?.Mesh : null;
			Func<ushort, bool> shows = mesh?.Materials == null || photo.Length == 0 ? null : DrawnWith(mesh, photo);
			for (int m = 0; shows != null && m < mesh.Materials.Length; m++)
			{
				if (shows((ushort)m)) return (mesh.Materials[m].DaytimeTexture.Origin as OpenBveApi.Textures.PathOrigin)?.Path;
			}
			return null;
		}

		/// <summary>Has the driver's cab's part `file` show `instead` where it shows the piece `rect` (left, top, right, bottom, in
		/// pixels) of its picture `photo` (VrCover): the triangles with some of it are cut round it. What's left of them, and the
		/// piece with its new picture, come back as a part of their own (a face added to a part already on show is never drawn).
		/// Null: nothing shows it. `left`: triangles that still do.</summary>
		internal static AnimatedObject PaintOver(TrainBase train, string file, string photo, double[] size, double[] rect, OpenBveApi.Textures.Texture instead, string name, out int painted, out int left)
		{
			painted = left = 0;
			AnimatedObject source = VrCabButtons.FindPart(train, -1, file, -1);
			ObjectState state = source?.States != null && source.States.Length > 0 ? source.States[Math.Max(0, Math.Min(source.States.Length - 1, source.CurrentState))] : null;
			if (state?.Prototype?.Mesh?.Faces == null || state.Prototype.Mesh.Vertices == null) return null;
			OwnCopy(source, state);
			Mesh mesh = state.Prototype.Mesh;
			Func<ushort, bool> shows = DrawnWith(mesh, photo);
			int materials = mesh.Materials.Length;
			Vector2 lo = new Vector2(rect[0] / size[0], rect[1] / size[1]), hi = new Vector2(rect[2] / size[0], rect[3] / size[1]);
			Vector2 Key(VertexTemplate v) => v.TextureCoordinates;
			// the picture repeats: the copies of the piece a triangle shows
			List<Vector2> Copies(Triangle t)
			{
				Vector2 a = mesh.Vertices[t.A.Index].TextureCoordinates, b = mesh.Vertices[t.B.Index].TextureCoordinates, c = mesh.Vertices[t.C.Index].TextureCoordinates;
				List<Vector2> found = new List<Vector2>();
				for (int i = (int)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X)) - hi.X); i <= Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X)) - lo.X); i++)
				{
					for (int j = (int)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - hi.Y); j <= Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y)) - lo.Y); j++)
					{
						Vector2 by = new Vector2(i, j);
						if (Under(mesh, t, Key, x => true, lo + by, hi + by)) found.Add(by);
					}
				}
				return found;
			}
			List<VertexTemplate> vertices = new List<VertexTemplate>();
			List<Triangle> made = new List<Triangle>();
			foreach (MeshFace face in mesh.Faces)
			{
				MeshFaceVertex[] v = face.Vertices;
				if (v == null || v.Length < 3 || !shows(face.Material)) continue;
				// (a list of triangles is cut one by one, or a whole wall would go into the new part, buttons and all)
				bool list = (face.Flags & FaceFlags.FaceTypeMask) == FaceFlags.Triangles;
				for (int first = 0; first + 2 < (list ? v.Length : 3); first += 3)
				{
					MeshFace one = new MeshFace { Vertices = list ? new[] { v[first], v[first + 1], v[first + 2] } : v, Material = face.Material, Flags = face.Flags };
					List<Triangle> triangles = Collect(new Mesh { Vertices = mesh.Vertices, Faces = new[] { one }, Materials = mesh.Materials }, x => true, false);
					if (!triangles.Exists(t => Copies(t).Count > 0)) continue;
					foreach (Triangle t in triangles)
					{
						List<List<Corner>> rest = new List<List<Corner>> { Corners(mesh, t, Key) };
						List<Vector2> copies = Copies(t);
						if (copies.Count > 0) painted++;
						foreach (Vector2 by in copies)
						{
							List<List<Corner>> next = new List<List<Corner>>();
							void Keep(List<Corner> piece) { if (piece.Count >= 3) next.Add(piece); }
							foreach (List<Corner> piece in rest)
							{
								Keep(Clip(piece, 0, lo.X + by.X, true));
								Keep(Clip(piece, 0, hi.X + by.X, false));
								List<Corner> between = Clip(Clip(piece, 0, lo.X + by.X, false), 0, hi.X + by.X, true);
								Keep(Clip(between, 1, lo.Y + by.Y, true));
								Keep(Clip(between, 1, hi.Y + by.Y, false));
								List<Corner> inside = Clip(Clip(between, 1, lo.Y + by.Y, false), 1, hi.Y + by.Y, true);
								if (inside.Count < 3) continue;
								Triangle like = t;
								like.Material = (ushort)(t.Material + materials);
								Put(inside.ConvertAll(c => new Corner { At = c.At, Normal = c.Normal, Uv = new Vector2((c.Uv.X - lo.X - by.X) / (hi.X - lo.X), (c.Uv.Y - lo.Y - by.Y) / (hi.Y - lo.Y)) }), vertices, like, made);
							}
							rest = next;
						}
						foreach (List<Corner> piece in rest) Put(piece, vertices, t, made);
					}
					if (list) v[first + 1].Index = v[first + 2].Index = v[first].Index;
					else for (int k = 1; k < v.Length; k++) v[k].Index = v[0].Index;
				}
			}
			foreach (Triangle t in Collect(mesh, v => true, false, shows)) left += Copies(t).Count;
			if (painted == 0) return null;
			changed[mesh] = state.Prototype.Dynamic;
			MeshMaterial[] with = new MeshMaterial[2 * materials];
			for (int m = 0; m < materials; m++)
			{
				with[m] = with[materials + m] = mesh.Materials[m];
				if (!shows((ushort)m)) continue;
				with[materials + m].DaytimeTexture = instead;
				with[materials + m].NighttimeTexture = null;
				with[materials + m].WrapMode = OpenBveApi.Textures.OpenGlTextureWrapMode.ClampClamp;
			}
			Mesh pieces = new Mesh { Vertices = vertices.ToArray(), Faces = new MeshFace[0], Materials = with };
			return Derive(source, new[] { new ObjectState(Build(pieces, made, null, false, Vector3.Zero)) { Translation = state.Translation } }, null, "vr-cover:" + name);
		}

		/// <summary>The part of a polygon on one side of a line (axis 0 or 1 of its corners' keys).</summary>
		private static List<Corner> Clip(List<Corner> polygon, int axis, double at, bool below)
		{
			List<Corner> kept = new List<Corner>();
			double Side(Corner c) => (below ? 1.0 : -1.0) * (at - (axis == 0 ? c.Key.X : c.Key.Y));
			for (int i = 0; i < polygon.Count; i++)
			{
				Corner a = polygon[i], b = polygon[(i + 1) % polygon.Count];
				double da = Side(a), db = Side(b);
				if (da >= 0.0) kept.Add(a);
				if (da > 0.0 && db < 0.0 || da < 0.0 && db > 0.0)
				{
					double k = da / (da - db);
					kept.Add(new Corner { At = a.At + (b.At - a.At) * k, Uv = a.Uv + (b.Uv - a.Uv) * k, Key = a.Key + (b.Key - a.Key) * k, Normal = a.Normal });
				}
			}
			// only a line or a point left: nothing
			double area = 0.0;
			for (int i = 0; i < kept.Count; i++)
			{
				Vector2 p = kept[i].Key, q = kept[(i + 1) % kept.Count].Key;
				area += p.X * q.Y - q.X * p.Y;
			}
			return Math.Abs(area) < 1e-9 ? new List<Corner>() : kept;
		}

		private static void Put(List<Corner> polygon, List<VertexTemplate> vertices, Triangle like, List<Triangle> into)
		{
			for (int k = 1; k + 1 < polygon.Count; k++)
			{
				MeshFaceVertex Add(Corner c)
				{
					vertices.Add(new Vertex(c.At, c.Uv));
					return new MeshFaceVertex(vertices.Count - 1, c.Normal);
				}
				into.Add(new Triangle { A = Add(polygon[0]), B = Add(polygon[k]), C = Add(polygon[k + 1]), Material = like.Material, Face2 = like.Face2 });
			}
		}

		private static bool InPicture(Vector2 a, Vector2 b, Vector2 c, double u, double v, out double s, out double t)
		{
			double x1 = b.X - a.X, y1 = b.Y - a.Y, x2 = c.X - a.X, y2 = c.Y - a.Y, det = x1 * y2 - x2 * y1;
			s = t = 0.0;
			if (Math.Abs(det) < 1e-12) return false;
			s = ((u - a.X) * y2 - x2 * (v - a.Y)) / det;
			t = (x1 * (v - a.Y) - (u - a.X) * y1) / det;
			return true;
		}

		/// <summary>How far a painted button's cap stands out of the wall (it can't be pushed further in than this).</summary>
		internal const double PaintedProud = 0.004;
		private const double PaintedLampProud = 0.0012;
		private const int PaintedSides = 24;

		/// <summary>A button or lamp painted on a flat part: the triangle the push line through `at` meets gives the picture.
		/// A disc of `radius` with that picture (the same texture, the same mapping) is made standing a few millimetres
		/// proud of the wall, with a short wall of its own round it (the sleeve, which stretches as it goes in); a lamp is the
		/// disc alone, just proud, lit as Cut lights a lens. The wall's own picture stays where it is behind it.</summary>
		private static Lifted Paint(AnimatedObject source, ObjectState sourceState, Mesh mesh, Vector3 at, Vector3 push, double radius, Color24? lit, int control, string name, bool square, Color24? glow)
		{
			List<Triangle> all = Collect(mesh, v => true, false);
			double best = double.MaxValue;
			Triangle hit = default(Triangle);
			Vector3 point = Vector3.Zero;
			bool any = false;
			List<(double S, Triangle T, Vector3 P)> met = new List<(double S, Triangle T, Vector3 P)>();
			foreach (Triangle t in all)
			{
				Vector3 a = mesh.Vertices[t.A.Index].Coordinates, b = mesh.Vertices[t.B.Index].Coordinates, c = mesh.Vertices[t.C.Index].Coordinates;
				Vector3 n = Vector3.Cross(b - a, c - a);
				double d = Vector3.Dot(n, push);
				if (Math.Abs(d) < 1e-12) continue;
				double s = Vector3.Dot(n, a - at) / d;
				if (Math.Abs(s) > Reach) continue;
				Vector3 p = at + push * s;
				if (!Barycentric(a, b, c, p, out double l1, out double l2, out double l3) || Math.Min(l1, Math.Min(l2, l3)) < -1e-6) continue;
				met.Add((s, t, p));
				if (Math.Abs(s) >= Math.Abs(best)) continue;
				best = s;
				hit = t;
				point = p;
				any = true;
			}
			// the same picture drawn twice, one a few millimetres in front of the other (the R142's communications panel):
			// the front one, or the cap stands behind it (DESIGN §17.43)
			double nearest = best;
			int picture = hit.Material;
			foreach (var m in met)
			{
				if (m.S >= best || m.S < nearest - PaintedLayers || mesh.Materials[m.T.Material].DaytimeTexture != mesh.Materials[picture].DaytimeTexture) continue;
				best = m.S;
				hit = m.T;
				point = m.P;
			}
			if (!any)
			{
				return null;
			}
			Vector3 ta = mesh.Vertices[hit.A.Index].Coordinates, tb = mesh.Vertices[hit.B.Index].Coordinates, tc = mesh.Vertices[hit.C.Index].Coordinates;
			Vector2 ua = mesh.Vertices[hit.A.Index].TextureCoordinates, ub = mesh.Vertices[hit.B.Index].TextureCoordinates, uc = mesh.Vertices[hit.C.Index].TextureCoordinates;
			Vector2 Uv(Vector3 p)
			{
				Barycentric(ta, tb, tc, p, out double l1, out double l2, out double l3);
				return new Vector2(l1 * ua.X + l2 * ub.X + l3 * uc.X, l1 * ua.Y + l2 * ub.Y + l3 * uc.Y);
			}
			Vector3 e1 = Vector3.Normalize(Vector3.Cross(push, Math.Abs(push.Y) < 0.9 ? new Vector3(0, 1, 0) : new Vector3(1, 0, 0)));
			Vector3 e2 = Vector3.Cross(push, e1);
			double proud = lit != null ? PaintedLampProud : PaintedProud;
			// vertices: 0 the middle, 1..n the rim at the front, n+1..2n the rim at the wall (all on the wall's plane, moved out)
			List<VertexTemplate> vertices = new List<VertexTemplate>();
			Vector3 front = point - push * proud;
			vertices.Add(new Vertex(front, Uv(point)));
			Vector3 Rim(int k)
			{
				double angle = 2.0 * Math.PI * k / PaintedSides, x = Math.Cos(angle), y = Math.Sin(angle);
				double r = square ? radius / Math.Max(Math.Abs(x), Math.Abs(y)) : radius; // (every eighth way round is a corner)
				return point + r * (x * e1 + y * e2);
			}
			for (int k = 0; k < PaintedSides; k++) vertices.Add(new Vertex(Rim(k) - push * proud, Uv(Rim(k))));
			for (int k = 0; k < PaintedSides; k++) vertices.Add(new Vertex(Rim(k), Uv(Rim(k))));
			Mesh paintedMesh = new Mesh { Vertices = vertices.ToArray(), Faces = new MeshFace[0], Materials = new[] { mesh.Materials[hit.Material] } };
			Vector3 outward = -push;
			List<Triangle> cap = new List<Triangle>(), sleeve = new List<Triangle>();
			for (int k = 0; k < PaintedSides; k++)
			{
				int r0 = 1 + k, r1 = 1 + (k + 1) % PaintedSides, w0 = 1 + PaintedSides + k, w1 = 1 + PaintedSides + (k + 1) % PaintedSides;
				cap.Add(new Triangle { A = new MeshFaceVertex(0, outward), B = new MeshFaceVertex(r0, outward), C = new MeshFaceVertex(r1, outward), Material = 0, Face2 = FaceFlags.Face2Mask });
				Vector3 side = Vector3.Normalize(vertices[r0].Coordinates - front);
				sleeve.Add(new Triangle { A = new MeshFaceVertex(r0, side), B = new MeshFaceVertex(w0, side), C = new MeshFaceVertex(w1, side), Material = 0, Face2 = FaceFlags.Face2Mask });
				sleeve.Add(new Triangle { A = new MeshFaceVertex(r0, side), B = new MeshFaceVertex(w1, side), C = new MeshFaceVertex(r1, side), Material = 0, Face2 = FaceFlags.Face2Mask });
			}
			Lifted result = new Lifted { CapTriangles = cap.Count };
			if (lit != null)
			{
				result.Cap = Derive(source,
					new[] { new ObjectState(Build(paintedMesh, cap, lit, false, push)) { Translation = sourceState.Translation }, new ObjectState(Build(paintedMesh, cap, lit, true, push)) { Translation = sourceState.Translation } },
					new FunctionScript(Program.CurrentHost, "vrstate[" + control.ToString(CultureInfo.InvariantCulture) + "]", true), LiftName(name, control));
			}
			else
			{
				result.Cap = ButtonCap(source, sourceState, paintedMesh, cap, glow, push, control, name);
				result.Sleeve = Derive(source, new[] { new ObjectState(Build(paintedMesh, sleeve, null, false, push)) { Translation = sourceState.Translation } }, null, LiftName(name, control) + "/sleeve");
				result.SleeveTriangles = sleeve.Count;
				result.SleeveDepth = proud;
			}
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR: {0}: painted on the wall ({1:0.0} mm from {2}), made a {3} {4:0.0} mm proud of it.",
				name, Math.Abs(best) * 1000, at, lit != null ? "lens" : "cap", proud * 1000));
			return result;
		}

		/// <summary>A button's cap; with a colour, one that lights up in it while vrstate[control] is on (its lamp=).</summary>
		private static AnimatedObject ButtonCap(AnimatedObject source, ObjectState sourceState, Mesh mesh, List<Triangle> cap, Color24? glow, Vector3 push, int control, string name)
		{
			ObjectState dark = new ObjectState(Build(mesh, cap, null, false, push)) { Translation = sourceState.Translation };
			if (glow == null) return Derive(source, new[] { dark }, null, LiftName(name, control));
			return Derive(source, new[] { dark, new ObjectState(Build(mesh, cap, glow, true, push, true)) { Translation = sourceState.Translation } },
				new FunctionScript(Program.CurrentHost, "vrstate[" + control.ToString(CultureInfo.InvariantCulture) + "]", true), LiftName(name, control));
		}

		private static bool Barycentric(Vector3 a, Vector3 b, Vector3 c, Vector3 p, out double l1, out double l2, out double l3)
		{
			Vector3 v0 = b - a, v1 = c - a, v2 = p - a;
			double d00 = Vector3.Dot(v0, v0), d01 = Vector3.Dot(v0, v1), d11 = Vector3.Dot(v1, v1), d20 = Vector3.Dot(v2, v0), d21 = Vector3.Dot(v2, v1);
			double den = d00 * d11 - d01 * d01;
			if (Math.Abs(den) < 1e-18)
			{
				l1 = l2 = l3 = 0;
				return false;
			}
			l2 = (d11 * d20 - d01 * d21) / den;
			l3 = (d00 * d21 - d01 * d20) / den;
			l1 = 1.0 - l2 - l3;
			return true;
		}

		/// <summary>A new part with the source's animation (its sway, say) but the given states.</summary>
		private static AnimatedObject Derive(AnimatedObject source, ObjectState[] states, FunctionScript stateFunction, string file)
		{
			AnimatedObject o = source.Clone();
			o.States = states;
			o.StateFunction = stateFunction;
			o.CurrentState = 0;
			o.StateFiles = new[] { file };
			o.internalObject = null;
			return o;
		}

		internal sealed class Copied
		{
			internal AnimatedObject Part;
			/// <summary>The car runs reversed: the copy (and everything on it) is mirrored, x and z.</summary>
			internal bool Mirrored;
			internal int Triangles;
		}

		/// <summary>Copies what of the driver's cab part `file` lies inside the box (min-max, its own coordinates) into car
		/// `car`'s body, onto its part `onto` (same coordinates, mirrored if the car is reversed), as a new part named
		/// "vr-copy:" + name. Leaves out the flat plate itself: triangles wholly at or behind `plate` along `face` (the
		/// panel's push direction), which the target part already has. Null if something is missing.</summary>
		/// <param name="known">Mirrored or not, if already known (another panel copied onto the same part).</param>
		/// <param name="shift">Moved by this (the source's coordinates): the body's cab has it a little elsewhere.</param>
		/// <param name="only">Only what's drawn with these pictures ("a.png;b.png"); empty: everything in the box.</param>
		internal static Copied Copy(TrainBase train, string file, Vector3 min, Vector3 max, Vector3 face, double plate, int car, string onto, string name, bool? known = null, Vector3 shift = default(Vector3), string only = null)
		{
			AnimatedObject source = VrCabButtons.FindPart(train, -1, file, -1);
			AnimatedObject target = car >= 0 && car < train.Cars.Length ? VrCabButtons.FindPart(train, car, onto, -1) : null;
			StaticObject from = source?.States != null && source.States.Length > 0 ? source.States[Math.Max(0, Math.Min(source.States.Length - 1, source.CurrentState))].Prototype : null;
			ObjectState targetState = target?.States != null && target.States.Length > 0 ? target.States[0] : null;
			if (from?.Mesh?.Faces == null || targetState?.Prototype?.Mesh?.Vertices == null)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": " + (from == null ? "no cab part " + file : "no part " + onto + " in car " + car) + " to copy the panel " + (from == null ? "from" : "onto") + ".");
				return null;
			}
			Mesh mesh = from.Mesh;
			bool InBox(MeshFaceVertex v)
			{
				if (v.Index < 0 || v.Index >= mesh.Vertices.Length) return false;
				Vector3 c = mesh.Vertices[v.Index].Coordinates;
				return c.X >= min.X && c.X <= max.X && c.Y >= min.Y && c.Y <= max.Y && c.Z >= min.Z && c.Z <= max.Z;
			}
			List<Triangle> found = Collect(mesh, InBox, false, DrawnWith(mesh, only));
			double Depth(MeshFaceVertex v) => Vector3.Dot(mesh.Vertices[v.Index].Coordinates, face);
			found.RemoveAll(t => Depth(t.A) >= plate && Depth(t.B) >= plate && Depth(t.C) >= plate);
			if (found.Count == 0)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": nothing of " + file + " inside the box; not copied.");
				return null;
			}
			// Which way round is the target part? Count its corners near the box, as it is and mirrored.
			int straight = 0, mirrored = 0;
			const double near = 0.02;
			foreach (VertexTemplate t in targetState.Prototype.Mesh.Vertices)
			{
				Vector3 c = t.Coordinates;
				if (c.Y < min.Y - near || c.Y > max.Y + near) continue;
				if (c.X >= min.X - near && c.X <= max.X + near && c.Z >= min.Z - near && c.Z <= max.Z + near) straight++;
				if (-c.X >= min.X - near && -c.X <= max.X + near && -c.Z >= min.Z - near && -c.Z <= max.Z + near) mirrored++;
			}
			if (known.HasValue)
			{
				straight = known.Value ? 0 : 1;
				mirrored = known.Value ? 1 : 0;
			}
			else if (straight == 0 && mirrored == 0)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": " + onto + " in car " + car + " has nothing where the panel goes; not copied.");
				return null;
			}
			StaticObject copy = Build(mesh, found, null, false, Vector3.Zero);
			if (shift.X != 0.0 || shift.Y != 0.0 || shift.Z != 0.0)
			{
				for (int i = 0; i < copy.Mesh.Vertices.Length; i++) copy.Mesh.Vertices[i].Coordinates += shift;
			}
			bool mirror = mirrored > straight;
			if (mirror)
			{
				copy.ApplyScale(-1.0, 1.0, -1.0);
			}
			privateCopies.Add(copy); // ours already: Cut needn't copy it again
			AnimatedObject part = Derive(target, new[] { new ObjectState(copy) { Translation = targetState.Translation } }, null, "vr-copy:" + name);
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR: copied {0} ({1} triangle(s) of {2}) onto {3} in car {4}{5}.",
				name, found.Count, file, onto, car, mirror ? ", mirrored (the car runs reversed)" : ""));
			return new Copied { Part = part, Mirrored = mirror, Triangles = found.Count };
		}

		/// <summary>Which of a mesh's materials are drawn with one of these pictures ("a.png;b.png", any folder). Null (any)
		/// when none are named.</summary>
		internal static Func<ushort, bool> DrawnWith(Mesh mesh, string textures)
		{
			if (string.IsNullOrEmpty(textures)) return null;
			string[] names = textures.Split(';');
			bool[] uses = new bool[mesh.Materials.Length];
			for (int i = 0; i < uses.Length; i++)
			{
				string path = (mesh.Materials[i].DaytimeTexture?.Origin as OpenBveApi.Textures.PathOrigin)?.Path;
				uses[i] = path != null && Array.Exists(names, n => string.Equals(System.IO.Path.GetFileName(path), n.Trim(), StringComparison.OrdinalIgnoreCase));
			}
			return m => m < uses.Length && uses[m];
		}

		/// <summary>What Remove took out, for the self-test: the part, where, what with, and how much.</summary>
		internal sealed class Removal
		{
			internal AnimatedObject Part;
			internal int Car, Triangles;
			internal Vector3 Min, Max;
			internal string Textures, Name;
		}

		internal static readonly List<Removal> Removals = new List<Removal>();

		/// <summary>Takes out of a part (car -1: the driver's cab; else that car's body) everything drawn with `textures`
		/// lying wholly inside the box min..max (the part's own coordinates; null: anywhere): folded to nothing in memory, so
		/// it's neither drawn nor in your way (DESIGN §17.42). The number of triangles.</summary>
		internal static int Remove(TrainBase train, int car, string file, Vector3? min, Vector3? max, string textures, string name)
		{
			AnimatedObject source = VrCabButtons.FindPart(train, car, file, -1);
			ObjectState state = source?.States != null && source.States.Length > 0 ? source.States[Math.Max(0, Math.Min(source.States.Length - 1, source.CurrentState))] : null;
			if (state?.Prototype?.Mesh?.Faces == null || state.Prototype.Mesh.Vertices == null)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": no part " + file + " to take it out of.");
				return 0;
			}
			OwnCopy(source, state);
			Mesh mesh = state.Prototype.Mesh;
			Vector3 lo = min ?? new Vector3(double.MinValue, double.MinValue, double.MinValue), hi = max ?? new Vector3(double.MaxValue, double.MaxValue, double.MaxValue);
			int n = Collect(mesh, v => In(mesh, v, lo, hi), true, DrawnWith(mesh, textures)).Count;
			if (n > 0) changed[mesh] = state.Prototype.Dynamic;
			Removals.Add(new Removal { Part = source, Car = car, Triangles = n, Min = lo, Max = hi, Textures = textures, Name = name });
			Program.FileSystem.AppendToLogFile("VR: " + name + ": " + (n > 0 ? "taken out of " + file + " (" + n + " triangle(s))." : "nothing of " + file + " is drawn with " + textures + " there; nothing taken out."));
			return n;
		}

		private static bool In(Mesh mesh, MeshFaceVertex v, Vector3 lo, Vector3 hi)
		{
			if (v.Index < 0 || v.Index >= mesh.Vertices.Length) return false;
			Vector3 c = mesh.Vertices[v.Index].Coordinates;
			return c.X >= lo.X && c.X <= hi.X && c.Y >= lo.Y && c.Y <= hi.Y && c.Z >= lo.Z && c.Z <= hi.Z;
		}

		/// <summary>Self-test: how many triangles a removal left behind.</summary>
		internal static int Left(Removal r)
		{
			Mesh mesh = r.Part.States[Math.Max(0, Math.Min(r.Part.States.Length - 1, r.Part.CurrentState))].Prototype.Mesh;
			return Collect(mesh, v => In(mesh, v, r.Min, r.Max), false, DrawnWith(mesh, r.Textures)).Count;
		}

		/// <summary>Every triangle of the mesh whose three corners pass `inside`. Triangle lists go one triangle at a time
		/// (the optimiser merges a whole material's triangles into one face); other shapes only as a whole. With fold, the
		/// triangles taken are folded to nothing in the mesh.</summary>
		/// <summary>A copy of a whole driver's cab part (a window's sash, step 10b): reflected left for right if `reflect`, and
		/// put in car `car` (-1: the driver's cab) on its part `onto`, turned round if `turn` (a reversed car). The copy has
		/// the animation of the part it goes on (onto's sway; in the driver's cab the source's own). Null if not found.</summary>
		internal static AnimatedObject CopyWhole(TrainBase train, string file, int car, string onto, bool reflect, bool turn, string name)
		{
			AnimatedObject source = VrCabButtons.FindPart(train, -1, file, -1);
			StaticObject from = source?.States != null && source.States.Length > 0 ? source.States[Math.Max(0, Math.Min(source.States.Length - 1, source.CurrentState))].Prototype : null;
			AnimatedObject target = car < 0 ? source : car < train.Cars.Length ? VrCabButtons.FindPart(train, car, onto, -1) : null;
			ObjectState targetState = target?.States != null && target.States.Length > 0 ? target.States[0] : null;
			if (from?.Mesh?.Faces == null || targetState == null)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": " + (from == null ? "no cab part " + file : "no part " + onto + " in car " + car) + "; not made.");
				return null;
			}
			List<Triangle> found = Collect(from.Mesh, v => v.Index >= 0 && v.Index < from.Mesh.Vertices.Length, false);
			StaticObject copy = Build(from.Mesh, found, null, false, Vector3.Zero);
			if (reflect)
			{
				copy.ApplyScale(-1.0, 1.0, 1.0); // a mirror image: the faces are turned round to match
			}
			if (turn)
			{
				copy.ApplyScale(-1.0, 1.0, -1.0);
			}
			privateCopies.Add(copy);
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR: made {0} ({1} triangle(s) of {2}{3}){4}.", name, found.Count, file,
				reflect ? ", mirrored left for right" : "", car < 0 ? " in the driver's cab" : " in car " + car + (turn ? ", turned round (the car runs reversed)" : "")));
			return Derive(target, new[] { new ObjectState(copy) { Translation = targetState.Translation } }, null, "vr-copy:" + name);
		}

		/// <summary>Puts the driver's cab's part `file` into car `car` as well, where that car's own cab would be (turned round if
		/// `turn`: a reversed car), under the same name: a body with no cab of its own (the R160A's, VrConductor, DESIGN §17.58).
		/// Only as it stands: a part that moves has to stay behind. Null if it isn't there.</summary>
		internal static AnimatedObject CopyCab(TrainBase train, string file, int car, bool turn)
		{
			AnimatedObject source = VrCabButtons.FindPart(train, -1, file, -1);
			ObjectState state = source?.States != null && source.States.Length > 0 ? source.States[Math.Max(0, Math.Min(source.States.Length - 1, source.CurrentState))] : null;
			StaticObject from = state?.Prototype;
			if (from?.Mesh?.Faces == null || from.Mesh.Vertices == null || car < 0 || car >= train.Cars.Length)
			{
				Program.FileSystem.AppendToLogFile("VR: conductor's cab: no cab part " + file + " to put into car " + (car + 1) + ".");
				return null;
			}
			List<Triangle> found = Collect(from.Mesh, v => v.Index >= 0 && v.Index < from.Mesh.Vertices.Length, false);
			StaticObject copy = Build(from.Mesh, found, null, false, Vector3.Zero);
			Matrix4D place = state.Translation;
			if (turn)
			{
				copy.ApplyScale(-1.0, 1.0, -1.0);
				place = Matrix4D.CreateTranslation(-place.Row3.X, place.Row3.Y, -place.Row3.Z);
			}
			privateCopies.Add(copy);
			Program.FileSystem.AppendToLogFile("VR: conductor's cab: car " + (car + 1) + " has " + file + " too (" + found.Count + " triangle(s))" + (turn ? ", turned round (the car runs reversed)." : "."));
			return Derive(source, new[] { new ObjectState(copy) { Translation = place } }, null, file);
		}

		private static List<Triangle> Collect(Mesh mesh, Func<MeshFaceVertex, bool> inside, bool fold, Func<ushort, bool> usesMaterial = null)
		{
			List<Triangle> found = new List<Triangle>();
			for (int f = 0; f < mesh.Faces.Length; f++)
			{
				MeshFaceVertex[] v = mesh.Faces[f].Vertices;
				if (v == null || v.Length < 3 || usesMaterial != null && !usesMaterial(mesh.Faces[f].Material))
				{
					continue;
				}
				FaceFlags type = mesh.Faces[f].Flags & FaceFlags.FaceTypeMask;
				FaceFlags face2 = mesh.Faces[f].Flags & FaceFlags.Face2Mask;
				ushort material = mesh.Faces[f].Material;
				if (type == FaceFlags.Triangles)
				{
					for (int t = 0; t + 2 < v.Length; t += 3)
					{
						if (v[t].Index == v[t + 1].Index && v[t].Index == v[t + 2].Index)
						{
							continue; // folded already
						}
						if (inside(v[t]) && inside(v[t + 1]) && inside(v[t + 2]))
						{
							found.Add(new Triangle { A = v[t], B = v[t + 1], C = v[t + 2], Material = material, Face2 = face2 });
							if (fold)
							{
								v[t + 1].Index = v[t].Index;
								v[t + 2].Index = v[t].Index;
							}
						}
					}
					continue;
				}
				bool all = true;
				for (int k = 0; k < v.Length && all; k++)
				{
					all = inside(v[k]);
				}
				if (!all)
				{
					continue;
				}
				switch (type)
				{
					case FaceFlags.Quads:
						for (int q = 0; q + 3 < v.Length; q += 4)
						{
							found.Add(new Triangle { A = v[q], B = v[q + 1], C = v[q + 2], Material = material, Face2 = face2 });
							found.Add(new Triangle { A = v[q], B = v[q + 2], C = v[q + 3], Material = material, Face2 = face2 });
						}
						break;
					case FaceFlags.TriangleStrip:
						for (int k = 0; k + 2 < v.Length; k++)
						{
							bool even = k % 2 == 0;
							found.Add(new Triangle { A = v[k], B = even ? v[k + 1] : v[k + 2], C = even ? v[k + 2] : v[k + 1], Material = material, Face2 = face2 });
						}
						break;
					case FaceFlags.QuadStrip:
						for (int k = 0; k + 3 < v.Length; k += 2)
						{
							found.Add(new Triangle { A = v[k], B = v[k + 1], C = v[k + 3], Material = material, Face2 = face2 });
							found.Add(new Triangle { A = v[k], B = v[k + 3], C = v[k + 2], Material = material, Face2 = face2 });
						}
						break;
					default: // a polygon: a fan
						for (int k = 1; k + 1 < v.Length; k++)
						{
							found.Add(new Triangle { A = v[0], B = v[k], C = v[k + 1], Material = material, Face2 = face2 });
						}
						break;
				}
				if (fold)
				{
					for (int k = 1; k < v.Length; k++)
					{
						v[k].Index = v[0].Index;
					}
				}
			}
			return found;
		}

		/// <summary>Rebuilds the drawing buffers of the meshes triangles were folded out of. Called once vr.xml is loaded.</summary>
		internal static void Rebuild()
		{
			foreach (KeyValuePair<Mesh, bool> m in changed)
			{
				VAOExtensions.CreateOrUpdateVAO(m.Key, m.Value, Program.Renderer.DefaultShader.VertexLayout, Program.Renderer);
			}
			changed.Clear();
		}

		private static double Along(Mesh mesh, MeshFaceVertex v, Vector3 at, Vector3 push) => Vector3.Dot(mesh.Vertices[v.Index].Coordinates - at, push);

		private static bool Inside(Mesh mesh, MeshFaceVertex v, Vector3 at, Vector3 push, double radius)
		{
			if (v.Index < 0 || v.Index >= mesh.Vertices.Length)
			{
				return false;
			}
			Vector3 rel = mesh.Vertices[v.Index].Coordinates - at;
			double a = Vector3.Dot(rel, push);
			return Math.Abs(a) <= Reach && (rel - push * a).Norm() <= radius;
		}

		/// <summary>A new object holding copies of the triangles, one face per material and sidedness. For a lamp (a
		/// colour given): off, it is drawn darker; on, at full brightness whatever the cab's light, with a glow of that
		/// colour added on top (a second, additive copy floating just in front, against push).</summary>
		private static StaticObject Build(Mesh source, List<Triangle> triangles, Color24? lamp, bool on, Vector3 push, bool even = false)
		{
			StaticObject o = new StaticObject(Program.CurrentHost) { Dynamic = true };
			List<VertexTemplate> vertices = new List<VertexTemplate>(triangles.Count * 3);
			Dictionary<int, List<MeshFaceVertex>> faces = new Dictionary<int, List<MeshFaceVertex>>();
			int materials = source.Materials.Length;
			for (int layer = 0; layer < (lamp != null && on ? 2 : 1); layer++)
			{
				Vector3 lift = layer == 0 ? Vector3.Zero : -push * GlowLift;
				foreach (Triangle t in triangles)
				{
					// keys: material (glow layer: + the material count), times 2, + 1 if two-sided
					int key = (t.Material + layer * materials) * 2 + (t.Face2 != 0 ? 1 : 0);
					if (!faces.TryGetValue(key, out List<MeshFaceVertex> list))
					{
						faces[key] = list = new List<MeshFaceVertex>();
					}
					foreach (MeshFaceVertex v in new[] { t.A, t.B, t.C })
					{
						VertexTemplate from = source.Vertices[v.Index];
						list.Add(new MeshFaceVertex(vertices.Count, v.Normal));
						vertices.Add(new Vertex(from.Coordinates + lift, from.TextureCoordinates));
					}
				}
			}
			o.Mesh.Vertices = vertices.ToArray();
			o.Mesh.Faces = new MeshFace[faces.Count];
			int i = 0;
			foreach (KeyValuePair<int, List<MeshFaceVertex>> f in faces)
			{
				o.Mesh.Faces[i].Vertices = f.Value.ToArray();
				o.Mesh.Faces[i].Material = (ushort)(f.Key / 2);
				o.Mesh.Faces[i].Flags = FaceFlags.Triangles | ((f.Key & 1) != 0 ? FaceFlags.Face2Mask : 0);
				i++;
			}
			o.Mesh.Materials = new MeshMaterial[lamp != null && on ? 2 * materials : materials];
			for (int m = 0; m < materials; m++)
			{
				MeshMaterial material = source.Materials[m];
				if (lamp != null && !on)
				{
					Color32 c = material.Color;
					material.Color = new Color32((byte)(c.R * LampOff), (byte)(c.G * LampOff), (byte)(c.B * LampOff), c.A);
				}
				else if (lamp != null)
				{
					material.Flags |= MaterialFlags.Emissive | MaterialFlags.DisableLighting;
					material.EmissiveColor = lamp.Value;
					MeshMaterial glow = material;
					glow.Color = lamp.Value;
					glow.BlendMode = MeshMaterialBlendMode.Additive;
					if (even)
					{
						// a button's cap: light of its own over its picture, however dark that is (the R142's PA)
						glow.DaytimeTexture = null;
						glow.NighttimeTexture = null;
						glow.Color = new Color32((byte)(lamp.Value.R / 2), (byte)(lamp.Value.G / 2), (byte)(lamp.Value.B / 2), 255);
					}
					o.Mesh.Materials[materials + m] = glow;
				}
				o.Mesh.Materials[m] = material;
			}
			return o;
		}
	}
}
