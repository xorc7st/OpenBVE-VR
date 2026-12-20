// OpenBVE VR: pushable cab buttons (step 9, DESIGN §11b, D4).
//
// A button is a cab part (named in vr.xml) that a pointing index fingertip pushes in along its push direction:
//   1. the finger must come in through the front face (from in front of it, within its round face): palms, grips and
//      side brushes don't press it;
//   2. the cap follows the finger in, up to its travel; the drawn hand then stops at the bottom instead of going through;
//   3. at 60% of the travel it clicks once (haptic), and fires its action;
//   4. it re-arms only once the finger is back above 30%, so a shaky finger doesn't chatter;
//   5. let go and it springs back; a latching one stays part-way in until clicked again.
// The cap's depth (0-1) goes to vrcontrol[n] for the train's own animation, and the cap part itself is moved unless it
// already moves by its own animation (move="false").
// A button can also sit in another car's body (the conductor's door panel, step 10b): it is found and placed in that car.
// A keyed one (that panel's) still pushes and clicks with the key off, but does nothing and its lamps stay dark.
using System;
using System.Collections.Generic;
using System.Globalization;
using LibRender2.Trains;
using OpenBveApi.FunctionScripting;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveVr;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrCabButtons
	{
		private const double Fire = 0.6, Rearm = 0.3;
		/// <summary>Round the face's edge, a fingertip still counts as on it (metres).</summary>
		private const double EdgeIn = 0.006, EdgeOut = 0.015;
		private const double LatchedDepth = 0.4, PressTime = 0.12, SpringTime = 0.025;

		internal sealed class Button
		{
			internal VrCabKit.ButtonDef Def;
			internal AnimatedObject Part;
			internal int PartGroup = int.MinValue;
			// the cap in its own coordinates
			internal Vector3 Centre;
			internal double FaceOffset, Radius;
			internal bool HaveShape;
			// this frame, in the world
			internal Vector3 Face, Push;
			internal bool Placed;
			// the face at rest, in its car's frame
			internal Vector3 LocalFace, LocalPush;
			internal bool HaveLocal;
			// state
			internal int Holder = -1;
			internal double FingerDepth, Depth;
			internal bool Armed = true, Latched, CommandDown;
			internal double PressLeft;
			internal int Clicks;
			internal readonly double[] PrevA = { -1, -1 };
			// moving the part
			internal Matrix4D Written, Rest;
			internal bool HaveWritten;
			// a lifted cap's wall (VrCabLift), stretched to follow the cap in
			internal AnimatedObject Sleeve;
			internal Matrix4D SleeveWritten, SleeveRest;
			internal bool HaveSleeveWritten;
		}

		internal static readonly List<Button> Buttons = new List<Button>();
		private static TrainBase builtFor;
		private static int clicks;

		/// <summary>Self-test only: overrides the right hand's fingertip (pointing).</summary>
		internal static Vector3? FakeTip;
		/// <summary>Self-test only: when set, FakeTip is in this car's frame and follows it, as a real hand does (the
		/// camera, and so the hands, ride with the car; a stopped train shuffles a little each frame: DESIGN §17.25).</summary>
		internal static CarBase FakeTipCar;
		/// <summary>How far each hand was pushed back this frame so it stops at a button's bottom (world, metres).</summary>
		internal static readonly Vector3[] HandStop = new Vector3[2];

		internal static string StatusText => clicks.ToString(CultureInfo.InvariantCulture) + (Buttons.Exists(b => b.Holder >= 0) ? " [pushing]" : "");

		/// <summary>Called once a frame, after the hands are posed.</summary>
		internal static void Update(VrInput input, bool inCab, double dt)
		{
			TrainBase train = TrainManager.PlayerTrain;
			HandStop[0] = HandStop[1] = Vector3.Zero;
			if (train == null || !VrCabKit.Ensure(train))
			{
				return;
			}
			if (builtFor != train)
			{
				Build(train);
			}
			VrDoorPanel.Update(train, dt);
			CarSection cab = train.Cars[train.DriverCar].CarSections.TryGetValue(CarSectionType.Interior, out CarSection c) ? c : null;
			int add = cab != null ? cab.CurrentAdditionalGroup + 1 : -1;
			bool live = inCab && (input != null && input.Ready || FakeTip != null);
			Vector3[] tips = new Vector3[2];
			bool[] pointing = new bool[2];
			for (int h = 0; h < 2; h++)
			{
				bool shown = VrHands.IndexTip(h, out tips[h], out pointing[h]);
				if (FakeTip != null)
				{
					shown = pointing[h] = h == 1;
					tips[h] = FakeTipCar != null ? VrWalk.FromCar(FakeTipCar, FakeTip.Value) : FakeTip.Value;
				}
				pointing[h] &= shown && live;
			}
			foreach (Button b in Buttons)
			{
				Place(train, b, add);
				Step(train, b, tips, pointing, input, dt);
				Output(train, b);
				MovePart(b);
			}
			foreach (VrCabKit.LampDef l in VrCabKit.Lamps)
			{
				VrVariables.State[l.Control] = l.Keyed && !VrKey.On ? 0.0 : Math.Max(0.0, LampValue(train, l.Light, null));
			}
		}

		/// <summary>Lets go of everything (leaving the cab, a new train).</summary>
		internal static void ReleaseAll()
		{
			foreach (Button b in Buttons)
			{
				b.Holder = -1;
				if (b.CommandDown && b.Def.Command != OpenBveApi.Interface.Translations.Command.None) VrCabControls.Set(b.Def.Command, false);
				if (b.CommandDown && b.Def.Signal) VrConductor.Buzzer(TrainManager.PlayerTrain, false);
				if (b.CommandDown && VrAiConductor.IsBuzzer(b.Def)) VrAiConductor.DriverBuzzer(TrainManager.PlayerTrain, false);
				b.CommandDown = false;
			}
		}

		private static void Build(TrainBase train)
		{
			ReleaseAll();
			Buttons.Clear();
			builtFor = train;
			foreach (VrCabKit.ButtonDef d in VrCabKit.Buttons)
			{
				Buttons.Add(new Button { Def = d });
			}
		}

		/// <summary>Finds the button's part (again, if the cab shows another screen group) and where it is this frame.</summary>
		private static void Place(TrainBase train, Button b, int add)
		{
			if (b.Def.Car >= 0) add = -1; // a car body: only its always-shown group
			if (b.PartGroup != add)
			{
				b.PartGroup = add;
				AnimatedObject part = FindPart(train, b.Def.Car, b.Def.Object, add);
				if (part != b.Part)
				{
					b.Part = part;
					b.HaveShape = false;
					b.HaveLocal = false;
					b.HaveWritten = false;
					if (part == null) Program.FileSystem.AppendToLogFile("VR: button " + b.Def.Name + ": no cab part " + b.Def.Object + " on show.");
				}
				b.Sleeve = b.Def.Lifted ? FindPart(train, b.Def.Car, b.Def.Object + "/sleeve", add) : null;
				b.HaveSleeveWritten = false;
			}
			b.Placed = false;
			ObjectState s = b.Part?.internalObject;
			if (s?.Prototype?.Mesh?.Vertices == null || b.Part.CurrentState < 0)
			{
				return;
			}
			if (!b.HaveShape)
			{
				Shape(b, s.Prototype.Mesh.Vertices);
			}
			// The matrix the game wrote this frame (or, if it didn't update the part, the one before our push).
			Matrix4D translation = s.Translation;
			if (b.HaveWritten && translation == b.Written) translation = b.Rest;
			b.Rest = translation;
			CarBase car = train.Cars[b.Def.Car >= 0 && b.Def.Car < train.Cars.Length ? b.Def.Car : train.DriverCar];
			// Where the face is, measured only while the button is at rest: a cap that moves in by its own animation
			// (vrcontrol, or the horn's) would otherwise move away from the finger pushing it. Kept relative to the car,
			// which the cab is fixed to, so it follows the train.
			if (!b.HaveLocal || b.Holder < 0 && b.Depth < 0.01 && !b.CommandDown)
			{
				Matrix4D m = s.Rotate * translation;
				Vector3 centre = VrCabTouch.ModelToWorld(m, b.Centre);
				Vector3 ahead = VrCabTouch.ModelToWorld(m, b.Centre + b.Def.Push);
				Vector3 push = Vector3.Normalize(ahead - centre);
				b.LocalFace = VrWalk.ToCar(car, centre - push * b.FaceOffset);
				b.LocalPush = VrWalk.ToCar(car, centre - push * b.FaceOffset + push) - b.LocalFace;
				b.HaveLocal = true;
			}
			b.Face = VrWalk.FromCar(car, b.LocalFace);
			b.Push = Vector3.Normalize(VrWalk.FromCar(car, b.LocalFace + b.LocalPush) - b.Face);
			b.Placed = true;
		}

		private static void Shape(Button b, VertexTemplate[] v)
		{
			Vector3 min = new Vector3(double.MaxValue, double.MaxValue, double.MaxValue), max = -min;
			foreach (VertexTemplate t in v)
			{
				min = new Vector3(Math.Min(min.X, t.Coordinates.X), Math.Min(min.Y, t.Coordinates.Y), Math.Min(min.Z, t.Coordinates.Z));
				max = new Vector3(Math.Max(max.X, t.Coordinates.X), Math.Max(max.Y, t.Coordinates.Y), Math.Max(max.Z, t.Coordinates.Z));
			}
			b.Centre = 0.5 * (min + max);
			double face = 0.0, radius = 0.0;
			foreach (VertexTemplate t in v)
			{
				Vector3 r = t.Coordinates - b.Centre;
				double along = Vector3.Dot(r, b.Def.Push);
				face = Math.Max(face, -along);
				radius = Math.Max(radius, (r - b.Def.Push * along).Norm());
			}
			b.FaceOffset = face;
			b.Radius = radius;
			b.HaveShape = true;
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture,
				"VR: button {0} (control {1}): cap {2:0.0} mm across, face {3:0.0} mm out from its middle, travel {4:0.0} mm.",
				b.Def.Name, b.Def.Control, 2000 * radius, 1000 * face, 1000 * b.Def.Travel));
		}

		private static void Step(TrainBase train, Button b, Vector3[] tips, bool[] pointing, VrInput input, double dt)
		{
			for (int h = 0; h < 2; h++)
			{
				if (!b.Placed || !pointing[h])
				{
					if (b.Holder == h) b.Holder = -1;
					b.PrevA[h] = -1;
					continue;
				}
				Vector3 rel = tips[h] - b.Face;
				double a = Vector3.Dot(rel, b.Push);
				double r = (rel - b.Push * a).Norm();
				if (b.Holder == h)
				{
					if (a < -0.002 || r > b.Radius + EdgeOut || a > b.Def.Travel + 0.05)
					{
						b.Holder = -1;
					}
				}
				else if (b.Holder < 0 && b.PrevA[h] < 0 && a >= 0 && a < b.Def.Travel + 0.03 && r <= b.Radius + EdgeIn)
				{
					// came in through the front face
					b.Holder = h;
					input?.Vibrate(h, 0.15f, 0.01);
				}
				b.PrevA[h] = a;
				if (b.Holder == h)
				{
					b.FingerDepth = a / b.Def.Travel;
					if (a > b.Def.Travel) HandStop[h] = -b.Push * (a - b.Def.Travel);
				}
			}
			if (b.Holder < 0) b.FingerDepth = 0.0;

			// click and re-arm
			if (b.Holder >= 0 && b.Armed && b.FingerDepth >= Fire)
			{
				b.Armed = false;
				b.Clicks++;
				clicks++;
				input?.Vibrate(b.Holder, 0.75f, 0.018);
				Click(train, b, true);
				if (b.Def.Latch) b.Latched = !b.Latched;
				if (b.Def.Mode == VrCabKit.Mode.Press || b.Def.Latch)
				{
					b.PressLeft = PressTime;
				}
				bool dead = b.Def.Keyed && !VrKey.OnAt(b.Def.Lock);
				Program.FileSystem.AppendToLogFile("VR: " + (b.Holder == 0 ? "left" : "right") + " finger pushes " + b.Def.Name + (b.Def.Latch ? (b.Latched ? " (latched in)" : " (released)") : "") +
				                                   (dead ? " (the panel is off: no key)" : "") + ".");
				// driver + AI conductor: the doors are the conductor's, the driver's panel doesn't work them
				bool theirs = b.Def.Car < 0 && b.Def.Door != VrDoorPanel.Action.None && VrAiConductor.BlocksDriverDoors(b.Def.Name);
				if (!dead && !theirs) VrDoorPanel.Press(train, b.Def.Door, b.Def.Car, b.HaveLocal ? b.LocalFace : (Vector3?)null, b.Def.Keyed && VrKey.CrewAt(b.Def.Lock), b.Def.Half);
			}
			if (b.FingerDepth <= Rearm)
			{
				if (!b.Armed) Click(train, b, false); // springs back
				b.Armed = true;
			}

			// the command
			bool down;
			if (b.Def.Mode == VrCabKit.Mode.Hold && !b.Def.Latch)
			{
				down = !b.Armed && b.Holder >= 0;
			}
			else if (b.Def.Mode == VrCabKit.Mode.Hold)
			{
				down = b.Latched; // a maintained switch
			}
			else
			{
				down = b.PressLeft > 0.0;
			}
			b.PressLeft = Math.Max(0.0, b.PressLeft - dt);
			if (b.Def.Keyed && !VrKey.OnAt(b.Def.Lock)) down = false;
			if (down != b.CommandDown)
			{
				// The conductor's BUZZER only signals the T/O (VrConductor sounds it): the driver's button's command is the
				// train's own secondary horn, which on the R142A is its "stand clear" recording (DESIGN §17.25).
				// Driver + AI conductor: the cab's BUZZER answers the conductor (VrAiConductor sounds it), and door commands are
				// the conductor's.
				bool toConductor = VrAiConductor.IsBuzzer(b.Def);
				bool doorCommand = b.Def.Car < 0 && VrAiConductor.Active && (b.Def.Command == OpenBveApi.Interface.Translations.Command.DoorsLeft || b.Def.Command == OpenBveApi.Interface.Translations.Command.DoorsRight);
				if (b.Def.Command != OpenBveApi.Interface.Translations.Command.None && !b.Def.Signal && !toConductor && !doorCommand) VrCabControls.Set(b.Def.Command, down);
				if (b.Def.Signal) VrConductor.Buzzer(train, down);
				if (toConductor) VrAiConductor.DriverBuzzer(train, down);
				b.CommandDown = down;
			}

			// the cap: follows the finger in, springs back out
			double rest = b.Latched ? LatchedDepth : 0.0;
			double target = b.Holder >= 0 ? Math.Max(rest, Math.Min(1.0, Math.Max(0.0, b.FingerDepth))) : rest;
			b.Depth = target >= b.Depth ? target : b.Depth + (target - b.Depth) * (1.0 - Math.Exp(-Math.Min(dt, 0.1) / SpringTime));
		}

		private static OpenBveApi.Sounds.SoundHandle pressSound, releaseSound;
		private static bool clickLoaded;

		/// <summary>Every button clicks as it goes in (and a lighter click as it springs back), where it is in the cab:
		/// Data\VrKit\Common\ButtonPress.wav and ButtonRelease.wav (vr-dev\tools\make_button_clicks.py).</summary>
		internal static void Click(TrainBase train, Button b, bool press)
		{
			if (!clickLoaded)
			{
				clickLoaded = true;
				pressSound = ClickSound("ButtonPress.wav");
				releaseSound = ClickSound("ButtonRelease.wav");
			}
			OpenBveApi.Sounds.SoundHandle sound = press ? pressSound : releaseSound;
			if (sound == null || train == null || Program.Sounds == null) return;
			CarBase car = train.Cars[b.Def.Car >= 0 && b.Def.Car < train.Cars.Length ? b.Def.Car : train.DriverCar];
			// a little different each time, as a real one is
			double pitch = 0.94 + 0.12 * ((b.Clicks * 7919 + b.Def.Control * 104729) % 100) / 100.0;
			Program.Sounds.PlaySound(sound, pitch, press ? 0.55 : 0.35, b.HaveLocal ? b.LocalFace : car.Driver, car, false);
		}

		/// <summary>A click (the key's detents use them too).</summary>
		internal static OpenBveApi.Sounds.SoundHandle ClickSound(string file)
		{
			string path = System.IO.Path.Combine(System.IO.Path.Combine(System.IO.Path.Combine(Program.FileSystem.DataFolder, "VrKit"), "Common"), file);
			if (!System.IO.File.Exists(path))
			{
				Program.FileSystem.AppendToLogFile("VR: button click sound " + path + " not found.");
				return null;
			}
			return Program.Sounds.RegisterBuffer(path, 5.0);
		}

		private static void Output(TrainBase train, Button b)
		{
			VrVariables.Control[b.Def.Control] = b.Depth;
			double lamp = LampValue(train, b.Def.Lamp, b);
			if (lamp >= 0.0)
			{
				VrVariables.State[b.Def.Control] = lamp;
			}
		}

		/// <summary>What a lamp shows: 1 lit, 0 dark, -1 no such lamp.</summary>
		private static double LampValue(TrainBase train, string kind, Button b)
		{
			switch (kind)
			{
				case "headlights":
					return train.SafetySystems.Headlights != null && train.SafetySystems.Headlights.CurrentState > 0 ? 1.0 : 0.0;
				case "latched":
					return b != null && b.Latched ? 1.0 : 0.0;
				case "pressed":
					return b != null && b.CommandDown ? 1.0 : 0.0;
				default:
					return string.IsNullOrEmpty(kind) ? -1.0 : VrDoorPanel.Lamp(train, kind);
			}
		}

		private static void MovePart(Button b)
		{
			ObjectState s = b.Part?.internalObject;
			if (!b.Placed || s == null || !b.Def.Move)
			{
				b.HaveWritten = false;
				return;
			}
			Vector3 o = b.Push * (b.Depth * b.Def.Travel);
			s.Translation = b.Rest * Matrix4D.CreateTranslation(o.X, o.Y, -o.Z);
			b.Written = s.Translation;
			b.HaveWritten = true;
			ObjectState sleeve = b.Sleeve?.internalObject;
			if (sleeve != null && b.Def.SleeveDepth > 1e-5)
			{
				// The wall runs from the cap's face (at rest) back out to its front edge: stretch it along the push so its
				// bottom stays on the cap. Same world space as above (z mirrored), the stretch applied after the part's own.
				Matrix4D rest = sleeve.Translation;
				if (b.HaveSleeveWritten && rest == b.SleeveWritten) rest = b.SleeveRest;
				b.SleeveRest = rest;
				double w = b.Def.SleeveDepth, k = (w + b.Depth * b.Def.Travel) / w;
				Vector3 front = b.Face - b.Push * w;
				sleeve.Translation = rest * Stretch(new Vector3(b.Push.X, b.Push.Y, -b.Push.Z), new Vector3(front.X, front.Y, -front.Z), k);
				b.SleeveWritten = sleeve.Translation;
				b.HaveSleeveWritten = true;
			}
		}

		/// <summary>Stretches space by k along unit n, keeping the plane through f still (row vectors: p' = p M).</summary>
		private static Matrix4D Stretch(Vector3 n, Vector3 f, double k)
		{
			double e = k - 1.0, nf = Vector3.Dot(n, f) * e;
			return new Matrix4D(
				new Vector4(1 + e * n.X * n.X, e * n.X * n.Y, e * n.X * n.Z, 0),
				new Vector4(e * n.Y * n.X, 1 + e * n.Y * n.Y, e * n.Y * n.Z, 0),
				new Vector4(e * n.Z * n.X, e * n.Z * n.Y, 1 + e * n.Z * n.Z, 0),
				new Vector4(-nf * n.X, -nf * n.Y, -nf * n.Z, 1));
		}

		/// <summary>The part named by file in the driver's cab (car -1: its always-shown group or the screen group on show)
		/// or in that car's body (its always-shown group).</summary>
		internal static AnimatedObject FindPart(TrainBase train, int car, string file, int add)
		{
			if (car >= train.Cars.Length || !train.Cars[car < 0 ? train.DriverCar : car].CarSections.TryGetValue(car < 0 ? CarSectionType.Interior : CarSectionType.Exterior, out CarSection cab) ||
			    cab.Groups == null || cab.Groups.Length == 0)
			{
				return null;
			}
			string want = (file ?? "").Replace('\\', '/').ToLowerInvariant().Trim();
			for (int pass = 0; pass < 2; pass++)
			{
				int g = pass == 0 ? 0 : add;
				if (g < 0 || g >= cab.Groups.Length || cab.Groups[g]?.Elements == null || pass == 1 && g == 0) continue;
				foreach (AnimatedObject o in cab.Groups[g].Elements)
				{
					if (o?.StateFiles == null) continue;
					foreach (string f in o.StateFiles)
					{
						string have = (f ?? "").Replace('\\', '/').ToLowerInvariant();
						if (have == want || have.EndsWith("/" + want, StringComparison.Ordinal)) return o;
					}
				}
			}
			return null;
		}
	}
}
