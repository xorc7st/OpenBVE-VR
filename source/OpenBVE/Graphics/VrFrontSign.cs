// OpenBVE VR: the R32's front sign, set by hand (DESIGN §17.53).
//
// The sign on the ends of these trains is a board of flip dots that shows one letter or number. The box that sets it (the
// Luminator) is on the cab's wall by the right-hand door panel, its dial only painted on. It gets a real knob here
// (Data\VrKit\Common\SignKnob.csv, vr-dev\tools\make_signkey.py): put your hand round it, grip, and turn your wrist. It
// clicks from place to place, as many as there are round the dial, and both ends of the train show what its white line points at.
//
// vr.xml:
// <FrontSign name control part folder places start dial onto push>
//   control  n: vrstate[n] is the picture on show.
//   part     the sign in the cars that have one: the folder its files are in, as their files name it ("FlipDot/").
//   folder   that folder, from the train's own: there's a model for every place (S.b3d).
//   places   what the dial says, from the top and clockwise: "BLANK|A|B|...".
//   start    the one it's at when the train starts.
//   dial, onto, push   the middle of the painted dial, on the cab part `onto`, and the way into the wall.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using LibRender2.Trains;
using OpenBveApi.FunctionScripting;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Sounds;
using OpenBveVr;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrFrontSign
	{
		/// <summary>What the dial says, clockwise from the top; and which it's at.</summary>
		internal static string[] Places = new string[0];
		internal static int Place;
		internal static int Control = -1;
		/// <summary>The sign in each car that has one.</summary>
		internal static readonly List<AnimatedObject> Parts = new List<AnimatedObject>();
		/// <summary>The hand on the knob, or -1.</summary>
		internal static int Holder = -1;
		/// <summary>Clicks from place to place (self-test, stress test).</summary>
		internal static int Clicks;
		internal static bool Made => knob != null;

		/// <summary>Self-test and stress test: a made-up right hand, in the world.</summary>
		internal static VrRollsign.FakeHand? Fake;

		/// <summary>The knob's height over the dial (make_signkey.py), and how near a hand has to be to take it.</summary>
		internal const double Height = 0.0247;
		private const double GrabReach = 0.07, Lost = 0.16;
		private static double Step => 2.0 * Math.PI / Places.Length;

		private static AnimatedObject knob, onto;
		private static string ontoFile;
		private static Vector3 dial, push;
		/// <summary>The picture for each place (the sign parts' states).</summary>
		private static int[] picture;
		private static readonly VrGrip[] grips = { new VrGrip(), new VrGrip() };
		/// <summary>The wrist's turn from the place the knob is at (radians, clockwise); the last one read; and which way the drawn hand's
		/// wrist is, from straight up.</summary>
		private static double turn, last, wrist;
		private static int axis;
		private static double easing;

		internal static void Reset()
		{
			if (Control >= 0) VrVariables.State[Control] = 0.0;
			Control = Holder = -1;
			Places = new string[0];
			Parts.Clear();
			knob = onto = null;
			Clicks = 0;
			for (int h = 0; h < 2; h++)
			{
				grips[h].Clear();
				VrHands.Holding(h, VrHands.KnobHold, false);
			}
		}

		internal static void Configure(TrainBase train, XmlElement e)
		{
			int control = (int)VrCabKit.Num(e, "control", -1.0);
			if (!VrCabKit.InRange(e, control)) return;
			string[] places = e.GetAttribute("places").Split('|');
			string within = e.GetAttribute("part").Replace('\\', '/'), folder = Path.Combine(train.TrainFolder, e.GetAttribute("folder"));
			List<AnimatedObject> signs = new List<AnimatedObject>();
			List<ObjectType> types = new List<ObjectType>();
			for (int c = 0; c < train.Cars.Length; c++)
			{
				foreach (AnimatedObject o in VrRollsign.Parts(train, c))
				{
					if (o.StateFiles == null || !o.StateFiles.Any(f => f.Replace('\\', '/').IndexOf(within, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
					signs.Add(o);
					types.Add(train.Cars[c].CarSections[CarSectionType.Exterior].Type);
				}
			}
			if (signs.Count == 0)
			{
				Log("front sign: no car of this train has one (" + e.GetAttribute("part") + "); left out.");
				return;
			}
			// a model for each thing it can say, from the train's own files
			string[] names = places.Distinct().ToArray();
			StaticObject[] models = new StaticObject[names.Length];
			for (int i = 0; i < names.Length; i++)
			{
				string path = Path.Combine(folder, names[i] + ".b3d");
				if (!File.Exists(path) || !Program.CurrentHost.LoadObject(path, System.Text.Encoding.UTF8, out UnifiedObject loaded) || !(loaded is StaticObject model)) throw new FileNotFoundException("the front sign's " + names[i] + ".b3d");
				models[i] = model;
			}
			// (in a car that runs backwards the train's own models were turned round as they were loaded)
			StaticObject[] round = models.Select(m => (StaticObject)m.Clone()).ToArray();
			foreach (StaticObject m in round) m.ApplyScale(-1.0, 1.0, -1.0);
			Places = places;
			Control = control;
			Place = Math.Max(0, Math.Min(places.Length - 1, (int)VrCabKit.Num(e, "start", 0.0)));
			picture = places.Select(p => Array.IndexOf(names, p)).ToArray();
			VrVariables.State[control] = picture[Place];
			for (int i = 0; i < signs.Count; i++)
			{
				AnimatedObject o = signs[i];
				Matrix4D at = o.States[0].Translation;
				bool backwards = End(o.States[0].Prototype) * End(models[0]) < 0.0;
				o.States = (backwards ? round : models).Select(m => new ObjectState(m, at)).ToArray();
				o.StateFiles = names.Select(n => within + n + ".b3d").ToArray();
				o.StateFunction = new FunctionScript(Program.CurrentHost, "vrstate[" + control.ToString(CultureInfo.InvariantCulture) + "]", true);
				o.Initialize(picture[Place], types[i], false);
				Parts.Add(o);
			}
			dial = VrCabKit.Vec(e, "dial", Vector3.Zero);
			push = Vector3.Normalize(VrCabKit.Vec(e, "push", new Vector3(1.0, 0.0, 0.0)));
			ontoFile = e.GetAttribute("onto");
			string file = Path.Combine(Path.Combine(Path.Combine(Program.FileSystem.DataFolder, "VrKit"), "Common"), "SignKnob.csv");
			if (!VrConductor.Active && File.Exists(file) && Program.CurrentHost.LoadObject(file, System.Text.Encoding.UTF8, out UnifiedObject made) && made is StaticObject body)
			{
				knob = new AnimatedObject(Program.CurrentHost) { States = new[] { new ObjectState(body) }, CurrentState = 0, StateFiles = new[] { "vr-signknob" } };
				Point(0.0);
				VrCabKit.AddTo(train, -1, new List<AnimatedObject> { knob });
				if (knob.internalObject == null) knob = null;
			}
			Log("front sign in " + signs.Count + " car(s): " + names.Length + " pictures, " + places.Length + " places on the dial, at " + places[Place] + (knob != null ? "; the knob is on the cab's dial." : "."));
		}

		/// <summary>Which end of the car a sign's model is at: over 0 its front, under 0 its rear.</summary>
		private static double End(StaticObject model) => model?.Mesh?.Vertices == null || model.Mesh.Vertices.Length == 0 ? 0.0 : model.Mesh.Vertices[0].Coordinates.Z;

		/// <summary>Sets the sign to a place of the dial.</summary>
		internal static void Set(int place)
		{
			Place = (place % Places.Length + Places.Length) % Places.Length;
			VrVariables.State[Control] = picture[Place];
			if (knob != null) Point(0.0);
		}

		/// <summary>The knob's white line at the place it's at, and this much further clockwise (radians): where it is in the cab, so
		/// the cab carries it along.</summary>
		private static void Point(double more)
		{
			double a = Place * Step + more;
			Vector3 up = new Vector3(0.0, 1.0, 0.0), y = up * Math.Cos(a) + Vector3.Cross(up, push) * Math.Sin(a);
			knob.States[0].Translation = VrCabKit.Matrix(dial, Vector3.Cross(y, push), y, push);
		}

		/// <summary>The dial this frame, in the world: its middle, the way into the wall, and up.</summary>
		internal static bool Dial(TrainBase train, out Vector3 at, out Vector3 inward, out Vector3 up)
		{
			at = inward = up = Vector3.Zero;
			if (onto == null) onto = VrCabButtons.FindPart(train, -1, ontoFile, -1);
			ObjectState s = onto?.internalObject;
			if (s == null) return false;
			Matrix4D m = s.Rotate * s.Translation;
			if (m.Row3.X == 0.0 && m.Row3.Y == 0.0 && m.Row3.Z == 0.0) return false; // not placed yet
			at = VrCabTouch.ModelToWorld(m, dial);
			inward = Vector3.Normalize(VrCabTouch.ModelToWorld(m, dial + push) - at);
			Vector3 u = VrCabTouch.ModelToWorld(m, dial + new Vector3(0.0, 1.0, 0.0)) - at;
			up = Vector3.Normalize(u - inward * Vector3.Dot(u, inward));
			return true;
		}

		/// <summary>Once a frame, in the driver's cab, after the train's objects have moved.</summary>
		internal static void Update(VrInput input, VrHands.GripToWorld gripToWorld, double scale, double dt)
		{
			TrainBase train = TrainManager.PlayerTrain;
			if (knob == null || train == null || !Dial(train, out Vector3 at, out Vector3 inward, out Vector3 up)) return;
			Vector3 face = at - inward * Height, right = Vector3.Cross(up, inward);
			for (int h = 0; h < 2; h++)
			{
				Vector3 p = Vector3.Zero, x = Vector3.Zero, y = Vector3.Zero, z = Vector3.Zero;
				double grip;
				bool there;
				if (Fake != null)
				{
					there = h == 1;
					VrRollsign.FakeHand f = Fake.Value;
					p = f.Position; x = f.X; y = f.Y; z = f.Z;
					grip = f.Grip;
				}
				else
				{
					VrHandState s = input != null && input.Ready ? input.Hand(h) : default(VrHandState);
					there = s.PoseValid && gripToWorld != null;
					if (there) gripToWorld(s.Px, s.Py, s.Pz, s.Qx, s.Qy, s.Qz, s.Qw, out p, out x, out y, out z);
					grip = s.Grip;
				}
				if (there) grips[h].Update(grip, dt);
				else grips[h].Clear();
				Vector3 fingers = there ? VrHands.InGrip(h, VrHands.KnobHold.At, p, x, y, z, scale) : Vector3.Zero;
				if (Holder == h && (!there || !grips[h].Closed || (fingers - face).Norm() > Lost))
				{
					Holder = -1;
					Point(0.0);
					Log("front sign set to " + Places[Place] + ".");
				}
				else if (Holder < 0 && there && grips[h].Rising && !VrGrip.Busy(h) && (fingers - face).Norm() < GrabReach)
				{
					Holder = h;
					turn = easing = 0.0;
					axis = Math.Abs(Vector3.Dot(x, inward)) <= Math.Abs(Vector3.Dot(y, inward)) ? 0 : 1;
					last = Roll(axis == 0 ? x : y, up, right);
					wrist = Math.Abs(Vector3.Dot(y, inward)) < 0.93 ? Roll(y, up, right) : Math.PI; // (fingers straight at the wall: the arm comes from below)
					input?.Vibrate(h, 0.5f, 0.02);
				}
				if (Holder != h)
				{
					VrHands.Holding(h, VrHands.KnobHold, false);
					continue;
				}
				if (!grips[h].Opening)
				{
					double roll = Roll(axis == 0 ? x : y, up, right), by = roll - last;
					last = roll;
					by = by > Math.PI ? by - 2.0 * Math.PI : by < -Math.PI ? by + 2.0 * Math.PI : by;
					turn += by;
					wrist += by;
				}
				while (Math.Abs(turn) > 0.6 * Step)
				{
					int way = Math.Sign(turn);
					turn -= way * Step;
					Set(Place + way);
					Clicks++;
					input?.Vibrate(h, 0.35f, 0.012);
					Click(train);
				}
				Point(Math.Max(-0.3 * Step, Math.Min(0.3 * Step, turn)));
				easing += (1.0 - easing) * (1.0 - Math.Exp(-Math.Max(0.0, dt) / 0.06));
				OnKnob(h, face, inward, up, wrist, scale, out Vector3 q, out Vector3 qx, out Vector3 qy, out Vector3 qz);
				VrHands.Between(p, x, y, z, q, qx, qy, qz, easing, out q, out qx, out qy, out qz);
				VrHands.Holding(h, VrHands.KnobHold, true, q, qx, qy, qz, scale);
			}
		}

		/// <summary>The grip pose of a hand with its fingers round the knob, its wrist this far round from straight up (radians,
		/// clockwise).</summary>
		internal static void OnKnob(int h, Vector3 face, Vector3 inward, Vector3 up, double wrist, double scale, out Vector3 p, out Vector3 gx, out Vector3 gy, out Vector3 gz)
		{
			double m = h == 0 ? -1.0 : 1.0;
			Vector3 d = VrHands.KnobInto, into = new Vector3(m * d.X, d.Y, d.Z), arm = Vector3.Normalize(new Vector3(0.0, 1.0, 0.0) - into * into.Y);
			VrHands.AxesFrom(into, arm, inward, up * Math.Cos(wrist) + Vector3.Cross(up, inward) * Math.Sin(wrist), out gx, out gy, out gz);
			p = face - VrHands.InGrip(h, VrHands.KnobHold.At, Vector3.Zero, gx, gy, gz, scale);
		}

		private static double Roll(Vector3 v, Vector3 up, Vector3 right) => Math.Atan2(Vector3.Dot(v, right), Vector3.Dot(v, up));

		/// <summary>The pause panel is coming up: the hand lets go.</summary>
		internal static void HandsOff()
		{
			if (Holder < 0) return;
			Holder = -1;
			Point(0.0);
		}

		private static SoundHandle tick;
		private static bool tickLoaded;

		private static void Click(TrainBase train)
		{
			if (!tickLoaded)
			{
				tickLoaded = true;
				tick = VrCabButtons.ClickSound("SignTick.wav");
			}
			if (tick != null) Program.Sounds?.PlaySound(tick, 1.15, 0.6, dial, train.Cars[train.DriverCar], false);
		}

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: " + what);
	}
}
