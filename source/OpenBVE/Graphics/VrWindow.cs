// OpenBVE VR: cab side windows you pull down and push up by hand (step 10b, DESIGN §17.14).
//
// vr.xml <Window part travel control conductor>: `part` is the driver's cab's drop sash (on the R142, 3D  cab/Window.b3d,
// the right-hand window, which the train moves by its plugin's state 102). In VR the windows are ours:
//   - the driver's cab's own sash, taken over (its height now follows vrstate[control]);
//   - a mirror image of it in the cab's left-hand window opening (the R142's left cab wall has the opening painted
//     see-through, but no sash);
//   - with a conductor's panel (vr.xml <Conductor>, VrConductor): both again in the conductor's car's cab, on part
//     `conductor` (turned round if that car runs reversed).
// A sash that's only painted on the cab's wall (the R32s, the R62a, the R211A's left side; DESIGN §17.41) is made from that
// photo: <Window part photo size frame pane sill control driver conductor>, in the photo's pixels (VrCabLift.MakeSash). The
// conductor's cab gets its own from its own wall (conductor= that cab's part).
//
// Grip the sash's top bar and move your hand down or up: the sash follows, up to `travel` metres down, and stays where you
// let go. A tick in the hand every 5 cm and a firmer one at each end. With a window down you can lean out of it: the
// headset is never stopped, and the car's outside is drawn in VR (D17), so you see along the train.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;
using LibRender2.Trains;
using OpenBveApi.FunctionScripting;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveVr;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrWindow
	{
		internal sealed class Window
		{
			internal string Name;
			/// <summary>-1: the driver's cab; else that car (the conductor's).</summary>
			internal int Car;
			internal AnimatedObject Part;
			/// <summary>vrstate[Control] is how far down it is (metres).</summary>
			internal int Control;
			internal double Travel;
			/// <summary>How far down it is now (metres, 0 = shut).</summary>
			internal double Open;
			/// <summary>The middle of the sash's top bar, on its inside face, and its outward side, in the part's coordinates
			/// (shut).</summary>
			internal Vector3 Handle, Outward;
			/// <summary>The way it slides (straight down, or along a leaning wall), in the part's coordinates.</summary>
			internal Vector3 Down = new Vector3(0.0, -1.0, 0.0);
			/// <summary>The hand holding it, or -1; and where the hand (in the car's frame, so that a hill doesn't move the sash:
			/// DESIGN §17.44) and the sash were when it took hold.</summary>
			internal int Holder = -1;
			internal Vector3 GrabAt;
			internal double GrabOpen;
			internal int LastTick;
			/// <summary>Wall triangles still showing a painted top bar behind a sash made from the photo (0 when all is well).</summary>
			internal int BarLeft;
			/// <summary>No more of that wall is gone than was cut out of it.</summary>
			internal bool WallKept = true;
			/// <summary>Which side of the train it is on (0 left, 1 right), worked out once placed; -1 until then.</summary>
			internal int Side = -1;
		}

		internal static readonly List<Window> Windows = new List<Window>();
		internal static int Grabs;
		/// <summary>Sashes the train has a second time in the same place, switched off.</summary>
		internal static int Doubles;

		/// <summary>Self-test: a fake right hand (no headset).</summary>
		internal static VrKey.FakeHand? Fake;

		private const double GrabReach = 0.09, LetGoReach = 0.25, Tick = 0.05;
		private static readonly VrGrip[] grips = { new VrGrip(), new VrGrip() };

		internal static void Reset()
		{
			Windows.Clear();
			Grabs = 0;
			Doubles = 0;
			grips[0].Clear();
			grips[1].Clear();
		}

		/// <summary>vr.xml &lt;Window&gt;. After &lt;Conductor&gt; (it needs to know the conductor's car).</summary>
		internal static void Configure(TrainBase train, XmlElement e)
		{
			string file = e.GetAttribute("part");
			double travel = VrCabKit.Num(e, "travel", 0.6);
			int control = (int)VrCabKit.Num(e, "control", 30);
			if (!VrCabKit.InRange(e, control, 3)) return;
			if (e.HasAttribute("photo"))
			{
				ConfigurePhoto(train, e, file, control);
				return;
			}
			string which = e.HasAttribute("name") ? " (" + e.GetAttribute("name") + ")" : "";
			bool boxed = e.HasAttribute("min") && e.HasAttribute("max");
			Vector3 boxMin = VrCabKit.Vec(e, "min", Vector3.Zero), boxMax = VrCabKit.Vec(e, "max", Vector3.Zero);
			if (boxed)
			{
				// the sash is built into a wall (the R211A's): lift what's inside the box out as a part of its own, which
				// then stands for it here (its copies are made from it)
				AnimatedObject lifted = VrCabLift.CutBox(train, -1, file, boxMin, boxMax,
					e.HasAttribute("texture") ? e.GetAttribute("texture") : null, "driver's cab window sash" + which);
				if (lifted == null) return;
				VrCabKit.AddTo(train, -1, new List<AnimatedObject> { lifted });
				file = lifted.StateFiles[0];
			}
			AnimatedObject own = VrCabButtons.FindPart(train, -1, file, -1);
			if (own?.States == null || own.States.Length == 0)
			{
				Program.FileSystem.AppendToLogFile("VR: window " + file + " isn't in the driver's cab; no windows.");
				return;
			}
			// slide="x,y,z": it comes down along a leaning wall, by the train's own functions for x and y, which make way for the hand
			Vector3 slide = VrCabKit.Vec(e, "slide", new Vector3(0.0, -1.0, 0.0));
			if (e.HasAttribute("slide")) own.TranslateXFunction = own.TranslateYFunction = null;
			Twice(train, own, file);
			// the driver's cab's own sash: where the train had it, from its own animation
			double was = 0.0;
			if (own.TranslateZFunction != null)
			{
				was = Math.Max(0.0, Math.Min(travel, own.TranslateZFunction.LastResult * own.TranslateZDirection.Norm()));
			}
			Add(train, own, -1, control, travel, was, "driver's cab window" + which, slide);
			if (e.HasAttribute("body"))
			{
				// the car body has walls of its own behind this window: open them too (DESIGN §17.41)
				foreach (string part in e.GetAttribute("body").Split(';'))
				{
					AnimatedObject wall = VrCabLift.OpenWall(train, train.DriverCar, part.Trim(), VrCabKit.Vec(e, "bodymin", boxMin), VrCabKit.Vec(e, "bodymax", boxMax), "driver's cab window", out int still);
					if (wall != null) VrCabKit.AddTo(train, train.DriverCar, new List<AnimatedObject> { wall });
					if (Windows.Count > 0) Windows[Windows.Count - 1].BarLeft += still;
				}
			}
			// the other side: the cab's own sash there (other=), or a mirror image of this one
			// other="none": the other side's opening is only a see-through photo of a different window, which no copy of this
			// sash fits (the R211A's); likewise conductor="none" (DESIGN §17.25)
			bool noOther = string.Equals(e.GetAttribute("other"), "none", StringComparison.OrdinalIgnoreCase);
			bool noConductor = string.Equals(e.GetAttribute("conductor"), "none", StringComparison.OrdinalIgnoreCase);
			AnimatedObject other = e.HasAttribute("other") && !noOther ? VrCabButtons.FindPart(train, -1, e.GetAttribute("other"), -1) : null;
			if (other?.States != null && other.States.Length > 0)
			{
				double otherWas = other.TranslateZFunction == null ? 0.0 : Math.Max(0.0, Math.Min(travel, other.TranslateZFunction.LastResult * other.TranslateZDirection.Norm()));
				Add(train, other, -1, control + 1, travel, otherWas, "driver's cab window (other side)");
			}
			else if (!noOther)
			{
				if (e.HasAttribute("other")) Program.FileSystem.AppendToLogFile("VR: window " + e.GetAttribute("other") + " isn't in the driver's cab; mirroring " + file + " instead.");
				Add(train, VrCabLift.CopyWhole(train, file, -1, null, true, false, "driver's cab window (other side)"), -1, control + 1, travel, 0.0, "driver's cab window (other side)", new Vector3(-slide.X, slide.Y, slide.Z));
			}
			if (VrConductor.Configured && !noConductor)
			{
				string onto = e.HasAttribute("conductor") ? e.GetAttribute("conductor") : file;
				int car = VrConductor.Car;
				if (boxed)
				{
					// that car's cab has the same sash built into its wall: take it out (the copies below replace it). A
					// reversed car's models were turned round at load, so the box is too.
					Vector3 lo = VrConductor.Mirrored ? new Vector3(-boxMax.X, boxMin.Y, -boxMax.Z) : boxMin;
					Vector3 hi = VrConductor.Mirrored ? new Vector3(-boxMin.X, boxMax.Y, -boxMin.Z) : boxMax;
					VrCabLift.CutBox(train, car, onto, lo, hi, e.HasAttribute("texture") ? e.GetAttribute("texture") : null, "conductor's cab's own window sash");
				}
				List<AnimatedObject> parts = new List<AnimatedObject>();
				AnimatedObject a = VrCabLift.CopyWhole(train, file, car, onto, false, VrConductor.Mirrored, "conductor's cab window" + which);
				AnimatedObject b = noOther ? null : VrCabLift.CopyWhole(train, file, car, onto, true, VrConductor.Mirrored, "conductor's cab window (other side)");
				double turned = VrConductor.Mirrored ? -1.0 : 1.0;
				if (a != null) parts.Add(a);
				if (b != null) parts.Add(b);
				VrCabKit.AddTo(train, car, parts);
				Add(train, a, car, control + 2, travel, 0.0, "conductor's cab window" + which, new Vector3(turned * slide.X, slide.Y, turned * slide.Z));
				Add(train, b, car, control + 3, travel, 0.0, "conductor's cab window (other side)", new Vector3(-turned * slide.X, slide.Y, turned * slide.Z));
			}
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR: {0} window(s) to pull down by hand ({1:0.00} m travel); the driver's own was {2:0.00} m down.",
				Windows.Count, travel, was));
		}

		/// <summary>A sash painted on the wall, made to move (VrCabLift.MakeSash): the driver's cab's (unless driver="none") and,
		/// with a conductor's panel, that car's (on its part conductor=).</summary>
		private static void ConfigurePhoto(TrainBase train, XmlElement e, string file, int control)
		{
			double[] size = Numbers(e, "size", 2), frame = Numbers(e, "frame", 4), pane = Numbers(e, "pane", 4), cut = Numbers(e, "cut", 4), sill = Numbers(e, "sill", 1);
			if (size == null || frame == null || pane == null || sill == null)
			{
				Program.FileSystem.AppendToLogFile("VR: vr.xml <Window photo> needs size, frame, pane and sill; ignored.");
				return;
			}
			string photo = e.GetAttribute("photo"), which = e.HasAttribute("name") ? " (" + e.GetAttribute("name") + ")" : "";
			if (!string.Equals(e.GetAttribute("driver"), "none", StringComparison.OrdinalIgnoreCase))
			{
				AddSash(train, -1, file, photo, size, frame, pane, sill[0], cut, control, "driver's cab window" + which);
			}
			if (VrConductor.Configured && e.HasAttribute("conductor") && !string.Equals(e.GetAttribute("conductor"), "none", StringComparison.OrdinalIgnoreCase))
			{
				AddSash(train, VrConductor.Car, e.GetAttribute("conductor"), photo, size, frame, pane, sill[0], cut, control + 2, "conductor's cab window" + which);
			}
		}

		private static void AddSash(TrainBase train, int car, string file, string photo, double[] size, double[] frame, double[] pane, double sill, double[] cut, int control, string name)
		{
			VrCabLift.Sash s = VrCabLift.MakeSash(train, car, file, photo, size, frame, pane, sill, cut, name);
			if (s == null) return;
			VrCabKit.AddTo(train, car, new List<AnimatedObject> { s.Part });
			if (s.Wall != null) VrCabKit.AddTo(train, car, new List<AnimatedObject> { s.Wall });
			s.Part.TranslateZFunction = new FunctionScript(Program.CurrentHost, "vrstate[" + control.ToString(CultureInfo.InvariantCulture) + "]", true);
			s.Part.TranslateZDirection = s.Down;
			VrVariables.State[control] = 0.0;
			Windows.Add(new Window { Name = name, Car = car, Part = s.Part, Control = control, Travel = s.Travel, Handle = s.Handle, Outward = s.Outward, Down = s.Down, BarLeft = s.BarLeft, WallKept = s.WallKept });
		}

		private static double[] Numbers(XmlElement e, string name, int count)
		{
			string[] parts = e.GetAttribute(name).Split(',');
			if (parts.Length != count) return null;
			double[] n = new double[count];
			for (int i = 0; i < count; i++)
			{
				if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i])) return null;
			}
			return n;
		}

		/// <summary>The same sash listed twice in the cab, one in the other (the R160A's): the second would stay behind when you pull
		/// the first one down, so it's switched off.</summary>
		private static void Twice(TrainBase train, AnimatedObject own, string file)
		{
			if (!train.Cars[train.DriverCar].CarSections.TryGetValue(CarSectionType.Interior, out CarSection cab) || cab.Groups == null || cab.Groups.Length == 0 || own.StateFiles == null || own.StateFiles.Length == 0) return;
			foreach (AnimatedObject o in cab.Groups[0].Elements)
			{
				if (o == null || o == own || o.States == null || o.States.Length == 0 || o.StateFiles == null || o.StateFiles.Length == 0 || !string.Equals(o.StateFiles[0], own.StateFiles[0], StringComparison.OrdinalIgnoreCase)) continue;
				Vector3 apart = new Vector3(o.States[0].Translation.Row3.X - own.States[0].Translation.Row3.X, o.States[0].Translation.Row3.Y - own.States[0].Translation.Row3.Y, o.States[0].Translation.Row3.Z - own.States[0].Translation.Row3.Z);
				if (apart.Norm() > 0.001) continue;
				o.StateFunction = new FunctionScript(Program.CurrentHost, "0 - 1", true);
				o.Initialize(-1, cab.Type, false);
				Doubles++;
				Program.FileSystem.AppendToLogFile("VR: window " + file + " is in the cab twice, in the same place: one is enough.");
			}
		}

		private static void Add(TrainBase train, AnimatedObject part, int car, int control, double travel, double open, string name, Vector3? slide = null)
		{
			if (part == null) return;
			Vector3 down = Vector3.Normalize(slide ?? new Vector3(0.0, -1.0, 0.0));
			if (part.StateFiles == null || part.StateFiles.Length == 0 || !part.StateFiles[0].StartsWith("vr-copy:", StringComparison.Ordinal))
			{
				// the train's own part: added already, only its animation changes
			}
			else if (car < 0)
			{
				VrCabKit.AddTo(train, -1, new List<AnimatedObject> { part });
			}
			part.TranslateZFunction = new FunctionScript(Program.CurrentHost, "vrstate[" + control.ToString(CultureInfo.InvariantCulture) + "]", true);
			part.TranslateZDirection = down;
			VrVariables.State[control] = open;
			// its top bar's middle, on the inside (the face nearer the car's middle)
			StaticObject s = part.States[0].Prototype;
			if (s?.Mesh?.Vertices == null || s.Mesh.Vertices.Length == 0)
			{
				Program.FileSystem.AppendToLogFile("VR: the " + name + " has no model; left out.");
				return;
			}
			Vector3 lo = s.Mesh.Vertices[0].Coordinates, hi = lo;
			foreach (VertexTemplate v in s.Mesh.Vertices)
			{
				Vector3 c = v.Coordinates;
				lo = new Vector3(Math.Min(lo.X, c.X), Math.Min(lo.Y, c.Y), Math.Min(lo.Z, c.Z));
				hi = new Vector3(Math.Max(hi.X, c.X), Math.Max(hi.Y, c.Y), Math.Max(hi.Z, c.Z));
			}
			bool outsideIsPlus = Math.Abs(hi.X) > Math.Abs(lo.X);
			Windows.Add(new Window
			{
				Name = name,
				Car = car,
				Part = part,
				Control = control,
				Travel = travel,
				Open = open,
				Handle = new Vector3(outsideIsPlus ? lo.X : hi.X, hi.Y - 0.025, 0.5 * (lo.Z + hi.Z)),
				Outward = new Vector3(outsideIsPlus ? 1.0 : -1.0, 0.0, 0.0),
				Down = down
			});
		}

		/// <summary>Where a window's top bar is now in the world, which way is down and which way is out. False until placed.</summary>
		internal static bool Where(TrainBase train, Window w, out Vector3 handle, out Vector3 down, out Vector3 outward)
		{
			handle = down = outward = Vector3.Zero;
			ObjectState s = w.Part?.internalObject;
			if (s == null) return false;
			Matrix4D m = s.Rotate * s.Translation;
			if (m.Row3.X == 0.0 && m.Row3.Y == 0.0 && m.Row3.Z == 0.0) return false;
			handle = VrCabTouch.ModelToWorld(m, w.Handle);
			down = Vector3.Normalize(VrCabTouch.ModelToWorld(m, w.Handle + w.Down) - handle);
			outward = Vector3.Normalize(VrCabTouch.ModelToWorld(m, w.Handle + w.Outward) - handle);
			if (w.Side < 0 && train != null)
			{
				int car = w.Car < 0 ? train.DriverCar : w.Car;
				w.Side = VrWalk.ToCar(train.Cars[car], handle + outward).X > VrWalk.ToCar(train.Cars[car], handle).X ? 1 : 0;
				w.Name += w.Side == 1 ? ", the train's right" : ", the train's left";
			}
			return true;
		}

		/// <summary>Once a frame, after the train's objects have moved.</summary>
		/// <summary>Self-test: the fake hand is given in this car's frame (it rides with the train), or the world if -1.</summary>
		internal static int FakeCar = -1;

		internal static void Update(VrInput input, VrHands.GripToWorld gripToWorld, double dt = 0.0)
		{
			TrainBase train = TrainManager.PlayerTrain;
			if (Windows.Count == 0 || train == null) return;
			bool[] valid = new bool[2], rising = new bool[2];
			Vector3[] hold = new Vector3[2];
			for (int h = 0; h < 2; h++)
			{
				double grip;
				if (Fake != null)
				{
					if (h == 0) continue;
					hold[h] = Fake.Value.Position - Fake.Value.Z * VrKey.HandReach;
					if (FakeCar >= 0 && FakeCar < train.Cars.Length) hold[h] = VrWalk.FromCar(train.Cars[FakeCar], hold[h]);
					grip = Fake.Value.Grip;
				}
				else
				{
					VrHandState s = input != null && input.Ready ? input.Hand(h) : default(VrHandState);
					if (!s.PoseValid || gripToWorld == null) { grips[h].Clear(); continue; }
					gripToWorld(s.Px, s.Py, s.Pz, s.Qx, s.Qy, s.Qz, s.Qw, out hold[h], out _, out _, out Vector3 gz);
					hold[h] -= gz * VrKey.HandReach;
					grip = s.Grip;
				}
				valid[h] = true;
				grips[h].Update(grip, Fake != null ? 1.0 : dt);
				rising[h] = grips[h].Rising;
			}
			foreach (Window w in Windows)
			{
				int at = w.Car < 0 ? train.DriverCar : w.Car;
				if (at >= train.Cars.Length)
				{
					w.Holder = -1; // that car isn't in your train any more (uncoupled): it stopped the game
					continue;
				}
				global::TrainManager.Car.CarBase car = train.Cars[at];
				if (!Where(train, w, out Vector3 handle, out Vector3 down, out _)) continue;
				int h = w.Holder;
				if (h >= 0)
				{
					// where the hand wants it, and how far the hand has strayed from the sash (sideways, or past an end)
					double want = w.GrabOpen + Vector3.Dot(hold[h] - VrWalk.FromCar(car, w.GrabAt), down);
					double open = Math.Max(0.0, Math.Min(w.Travel, want));
					Vector3 off = hold[h] - handle;
					Vector3 across = off - down * Vector3.Dot(off, down);
					if (!valid[h] || !grips[h].Closed || across.Norm() > LetGoReach || Math.Abs(want - open) > LetGoReach)
					{
						w.Holder = -1;
						Log(w.Name + " let go, " + (w.Open * 100).ToString("0", CultureInfo.InvariantCulture) + " cm down.");
						continue;
					}
					if (grips[h].Opening) continue; // (the fingers are letting go)
					int tick = (int)Math.Floor(open / Tick);
					bool end = (open <= 0.0 || open >= w.Travel) && open != w.Open;
					if (end) input?.Vibrate(h, 0.7f, 0.025);
					else if (tick != w.LastTick) input?.Vibrate(h, 0.25f, 0.01);
					w.LastTick = tick;
					w.Open = open;
					VrVariables.State[w.Control] = open;
					continue;
				}
				for (int g = 0; g < 2; g++)
				{
					if (!valid[g] || !rising[g] || (hold[g] - handle).Norm() > GrabReach) continue;
					if (VrGrip.Busy(g)) continue;
					w.Holder = g;
					w.GrabAt = VrWalk.ToCar(car, hold[g]);
					w.GrabOpen = w.Open;
					w.LastTick = (int)Math.Floor(w.Open / Tick);
					Grabs++;
					input?.Vibrate(g, 0.4f, 0.015);
					Log((g == 0 ? "left" : "right") + " hand takes hold of the " + w.Name + ".");
					break;
				}
			}
		}

		/// <summary>Lets go of every window (leaving the game, the self-test).</summary>
		internal static void ReleaseAll()
		{
			foreach (Window w in Windows) w.Holder = -1;
		}

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: " + what);
	}
}
