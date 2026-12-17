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

		/// <summary>Cuts a button (cap + sleeve) or, with a lit colour, a lamp (one part, unlit and lit states that follow
		/// vrstate[control]) out of the cab part named by file. Null if there was nothing there.</summary>
		/// <param name="car">-1: the driver's cab; else that car's body (a part made by Copy, say).</param>
		/// <summary>A lifted cap's part name: the button's name and its control number, as two panels can have buttons
		/// of the same name (the R142's two door panels), and buttons find their cap by it.</summary>
		private static string LiftName(string name, int control) => "vr-lift:" + name + "#" + control.ToString(CultureInfo.InvariantCulture);

		internal static Lifted Cut(TrainBase train, int car, string file, Vector3 at, Vector3 push, double radius, string name, Color24? lit, int control)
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
				Lifted painted = Paint(source, sourceState, mesh, at, push, radius, lit, control, name);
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
				result.Cap = Derive(source, new[] { new ObjectState(unlit) { Translation = sourceState.Translation } }, null, LiftName(name, control));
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

		/// <summary>How far a painted button's cap stands out of the wall (it can't be pushed further in than this).</summary>
		internal const double PaintedProud = 0.004;
		private const double PaintedLampProud = 0.0012;
		private const int PaintedSides = 24;

		/// <summary>A button or lamp painted on a flat part: the triangle the push line through `at` meets gives the picture.
		/// A disc of `radius` with that picture (the same texture, the same mapping) is made standing a few millimetres
		/// proud of the wall, with a short wall of its own round it (the sleeve, which stretches as it goes in); a lamp is the
		/// disc alone, just proud, lit as Cut lights a lens. The wall's own picture stays where it is behind it.</summary>
		private static Lifted Paint(AnimatedObject source, ObjectState sourceState, Mesh mesh, Vector3 at, Vector3 push, double radius, Color24? lit, int control, string name)
		{
			List<Triangle> all = Collect(mesh, v => true, false);
			double best = double.MaxValue;
			Triangle hit = default(Triangle);
			Vector3 point = Vector3.Zero;
			bool any = false;
			foreach (Triangle t in all)
			{
				Vector3 a = mesh.Vertices[t.A.Index].Coordinates, b = mesh.Vertices[t.B.Index].Coordinates, c = mesh.Vertices[t.C.Index].Coordinates;
				Vector3 n = Vector3.Cross(b - a, c - a);
				double d = Vector3.Dot(n, push);
				if (Math.Abs(d) < 1e-12) continue;
				double s = Vector3.Dot(n, a - at) / d;
				if (Math.Abs(s) > Reach || Math.Abs(s) >= Math.Abs(best)) continue;
				Vector3 p = at + push * s;
				if (!Barycentric(a, b, c, p, out double l1, out double l2, out double l3) || Math.Min(l1, Math.Min(l2, l3)) < -1e-6) continue;
				best = s;
				hit = t;
				point = p;
				any = true;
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
			for (int k = 0; k < PaintedSides; k++)
			{
				double angle = 2.0 * Math.PI * k / PaintedSides;
				Vector3 onWall = point + radius * (Math.Cos(angle) * e1 + Math.Sin(angle) * e2);
				vertices.Add(new Vertex(onWall - push * proud, Uv(onWall)));
			}
			for (int k = 0; k < PaintedSides; k++)
			{
				double angle = 2.0 * Math.PI * k / PaintedSides;
				Vector3 onWall = point + radius * (Math.Cos(angle) * e1 + Math.Sin(angle) * e2);
				vertices.Add(new Vertex(onWall, Uv(onWall)));
			}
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
				result.Cap = Derive(source, new[] { new ObjectState(Build(paintedMesh, cap, null, false, push)) { Translation = sourceState.Translation } }, null, LiftName(name, control));
				result.Sleeve = Derive(source, new[] { new ObjectState(Build(paintedMesh, sleeve, null, false, push)) { Translation = sourceState.Translation } }, null, LiftName(name, control) + "/sleeve");
				result.SleeveTriangles = sleeve.Count;
				result.SleeveDepth = proud;
			}
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR: {0}: painted on the wall ({1:0.0} mm from {2}), made a {3} {4:0.0} mm proud of it.",
				name, Math.Abs(best) * 1000, at, lit != null ? "lens" : "cap", proud * 1000));
			return result;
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
		internal static Copied Copy(TrainBase train, string file, Vector3 min, Vector3 max, Vector3 face, double plate, int car, string onto, string name, bool? known = null)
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
			List<Triangle> found = Collect(mesh, InBox, false);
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
		private static StaticObject Build(Mesh source, List<Triangle> triangles, Color24? lamp, bool on, Vector3 push)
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
					o.Mesh.Materials[materials + m] = glow;
				}
				o.Mesh.Materials[m] = material;
			}
			return o;
		}
	}
}
