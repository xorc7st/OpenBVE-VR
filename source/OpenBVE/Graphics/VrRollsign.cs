// OpenBVE VR: the older trains' roll signs, wound by hand (DESIGN §17.53).
//
// The signs in these trains' windows are printed rolls. The crew changes them in the passenger car: the key, a bar bent into
// a crank with a loose steel sleeve for the hand (Data\VrKit\Common\SignKey.csv, vr-dev\tools\make_signkey.py), goes into a
// hole of the sign box by the window and winds the roll round. One box does for the whole train: every car's sign turns with
// it (the owner's wish).
//   - The key hangs at the front of your belt while you stand. Close a hand on it to take it: the sleeve goes through your
//     fist and the key's end comes out past your little finger. The other hand can take it over. Let go of it in the air and
//     it's back on the belt.
//   - Bring its end to a hole and it goes in. Your fist lies on the sleeve then as on the power handle, palm down, but from
//     in front: the thumb nearest you, the wrist to the right (the left hand's to the left). Wind it round: a third of a turn
//     a reading, clockwise for the next ones, with a click and a tap at each. The roll stops at its first and last reading.
//   - Let go and the roll settles on the nearest reading; the key stays in the hole. Take hold of it again, or pull it out.
//
// vr.xml, one element for each picture on a roll:
// <RollSign name control part size first step last middles start readings hole inward across state also same>
//   name      the sign it's on (north, south, route ...). Another one with the same name has the same sign's readings in
//             another picture, which follows: `same` says for each of the sign's readings which of this picture's shows it.
//   control   n: vrstate[n] is how far the picture is moved, of its height.
//   part      the signs' own files ("a.b3d;b.b3d"), in every car.
//   size      the picture's height in pixels (across="true": its width, for a roll that goes sideways).
//   first, step, last   the middle of the first reading in the picture, from each to the next, and of the last one if that's
//             elsewhere; or `middles`, all of them.
//   start     the reading (from 0) that the train's own files leave on show.
//   readings  what they say, in the roll's order: "Astoria Blvd|Bedford Pk Blvd|...".
//   hole, inward   where the key goes in, and which way, in the car's coordinates. There's one on the other side of the car
//             too, where the car turned round would have it.
//   state, also   the state to show of parts that have several (the R62a's front sign: lit), and of the parts that go with
//             them (its glass).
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
using OpenBveApi.Textures;
using OpenBveVr;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrRollsign
	{
		/// <summary>One picture of a sign, and the parts of the cars that show it.</summary>
		internal sealed class Strip
		{
			internal int Control, Start;
			internal double Size;
			internal double[] Middles;
			internal int[] Same;
			internal bool Across;
			/// <summary>The part in each car (null: that car has none).</summary>
			internal AnimatedObject[] Parts;
		}

		/// <summary>A sign that's wound: its readings, its pictures and its holes.</summary>
		internal sealed class Sign
		{
			internal string Name;
			internal string[] Readings;
			internal readonly List<Strip> Strips = new List<Strip>();
			internal Vector3 Hole, Inward;
			/// <summary>The reading on show (from 0); between two of them while it's wound.</summary>
			internal double At;
			internal int Reading => Math.Max(0, Math.Min(Readings.Length - 1, (int)Math.Round(At)));
		}

		internal static readonly List<Sign> Signs = new List<Sign>();

		internal enum Where { Belt, Hand, Hole }
		internal static Where At = Where.Belt;
		/// <summary>The hand that has the key (0 left, 1 right), or -1.</summary>
		internal static int Holder = -1;
		/// <summary>There is a key for this train's signs.</summary>
		internal static bool Made;
		/// <summary>In a hole: the car, the sign, and whether it's the hole on the car's other side.</summary>
		internal static int Car = -1;
		internal static Sign In;
		internal static bool Other;
		/// <summary>The crank's angle in the hole: from straight up, clockwise as you face the box (radians).</summary>
		internal static double Crank;
		/// <summary>For the self-test and the stress test: how often it was taken, put in, clicked on, and stopped at an end.</summary>
		internal static int Takes, Inserts, Clicks, Stops;

		/// <summary>Self-test and stress test: made-up hands, left and right (no headset), in the world.</summary>
		internal struct FakeHand
		{
			internal Vector3 Position, X, Y, Z;
			internal double Grip;
		}
		internal static readonly FakeHand?[] Fake = new FakeHand?[2];

		/// <summary>The key's own sizes (make_signkey.py): its arm; from the box's front to the middle of the sleeve; how far its end
		/// goes in.</summary>
		internal const double Arm = 0.050, Out = 0.10045, Tip = 0.012;
		/// <summary>One reading's turn of the crank.</summary>
		internal const double PerReading = 2.0 * Math.PI / 3.0;
		internal const double GrabReach = 0.10;
		/// <summary>Its end goes into a hole within this of it (metres), pointing in within this.</summary>
		private const double HoleReach = 0.035, HoleTurn = 55.0 * Math.PI / 180.0;
		/// <summary>Pulled this much further out than where the hand took it, it comes out; this far from the sleeve, the hand has lost
		/// it; and this far from you it's back on your belt.</summary>
		private const double PullOut = 0.09, Lost = 0.25, Left = 3.0;
		/// <summary>Nearer the hole's middle than this, a hand's place says nothing about the angle.</summary>
		private const double Middle = 0.015;
		/// <summary>In the hole the wrist is this much lower than level with the sleeve.</summary>
		private const double Low = 22.0 * Math.PI / 180.0;

		private static AnimatedObject part;
		private static TrainBase builtFor;
		private static readonly VrGrip[] grips = { new VrGrip(), new VrGrip() };
		private static double lastAngle, grabOut;
		private static bool haveAngle, stopped, toldTake, toldWind;
		/// <summary>How far each hand's drawing has gone from the controller to the sleeve in the hole (0 to 1), and where that was: from
		/// the controller, so that it goes along with the train when the key has come out.</summary>
		private static readonly double[] onSleeve = new double[2];
		private static readonly Vector3[] wallP = new Vector3[2], wallX = new Vector3[2], wallY = new Vector3[2], wallZ = new Vector3[2];

		// this frame's hands: there, the grip pose, where the sleeve's middle is in the fist
		private static readonly bool[] valid = new bool[2];
		private static readonly Vector3[] hp = new Vector3[2], hx = new Vector3[2], hy = new Vector3[2], hz = new Vector3[2], fist = new Vector3[2];

		/// <summary>Where it is, as last drawn: its origin (on the shank, at the box's front) and its axes; and the middle of its
		/// sleeve.</summary>
		internal static Vector3 Position, Right, Up, Into;
		internal static Vector3 Sleeve => Position - Up * Arm - Into * Out;

		internal static bool Is(AnimatedObject o) => o != null && o == part;

		internal static void Reset()
		{
			foreach (Sign sign in Signs) foreach (Strip s in sign.Strips) VrVariables.State[s.Control] = 0.0;
			Signs.Clear();
			part = null;
			builtFor = null;
			Made = false;
			Takes = Inserts = Clicks = Stops = 0;
			At = Where.Belt;
			Car = Holder = -1;
			In = null;
			for (int h = 0; h < 2; h++)
			{
				grips[h].Clear();
				onSleeve[h] = 0.0;
				VrHands.Holding(h, VrHands.CrankHold, false);
			}
		}

		// ---- the signs ----

		/// <summary>vr.xml &lt;RollSign&gt;.</summary>
		internal static void Configure(TrainBase train, XmlElement e)
		{
			string name = e.GetAttribute("name");
			int control = (int)VrCabKit.Num(e, "control", -1.0);
			if (!VrCabKit.InRange(e, control)) return;
			Sign sign = Signs.Find(o => o.Name == name);
			bool first = sign == null;
			if (first) sign = new Sign { Name = name, Readings = e.GetAttribute("readings").Split('|'), Hole = VrCabKit.Vec(e, "hole", Vector3.Zero), Inward = Vector3.Normalize(VrCabKit.Vec(e, "inward", new Vector3(-1.0, 0.0, 0.0))) };
			Strip strip = new Strip { Control = control, Start = (int)VrCabKit.Num(e, "start", 0.0), Size = VrCabKit.Num(e, "size", 0.0), Across = e.GetAttribute("across") == "true", Middles = Numbers(e.GetAttribute("middles")) };
			if (strip.Middles.Length == 0)
			{
				strip.Middles = new double[sign.Readings.Length];
				for (int i = 0; i < strip.Middles.Length; i++) strip.Middles[i] = VrCabKit.Num(e, "first", 0.0) + i * VrCabKit.Num(e, "step", 0.0);
				strip.Middles[strip.Middles.Length - 1] = VrCabKit.Num(e, "last", strip.Middles[strip.Middles.Length - 1]);
			}
			if (e.HasAttribute("same")) strip.Same = Numbers(e.GetAttribute("same")).Select(v => (int)v).ToArray();
			if (strip.Size <= 0.0 || strip.Start < 0 || strip.Start >= strip.Middles.Length || (strip.Same?.Length ?? strip.Middles.Length) != sign.Readings.Length || strip.Same != null && strip.Same.Any(i => i < 0 || i >= strip.Middles.Length))
			{
				throw new InvalidDataException("its readings and their places in the picture don't match");
			}
			string[] files = e.GetAttribute("part").Split(';'), also = e.GetAttribute("also").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
			int state = (int)VrCabKit.Num(e, "state", 0.0), found = 0;
			strip.Parts = new AnimatedObject[train.Cars.Length];
			FunctionScript shift = new FunctionScript(Program.CurrentHost, "vrstate[" + control.ToString(CultureInfo.InvariantCulture) + "]", true);
			for (int c = 0; c < train.Cars.Length; c++)
			{
				foreach (AnimatedObject o in Parts(train, c))
				{
					bool goes = Shows(o, also);
					if (!goes && !Shows(o, files)) continue;
					if (o.States.Length > 1)
					{
						o.StateFunction = null; // (the train's plugin would set it, which doesn't run here)
						o.Initialize(Math.Min(state, o.States.Length - 1), train.Cars[c].CarSections[CarSectionType.Exterior].Type, false);
					}
					if (goes) continue;
					o.TextureShiftXFunction = strip.Across ? shift.Clone() : null;
					o.TextureShiftYFunction = strip.Across ? null : shift.Clone();
					o.TextureShiftXDirection = new Vector2(1.0, 0.0);
					o.TextureShiftYDirection = new Vector2(0.0, 1.0);
					o.internalObject.VrSlides = true;
					foreach (ObjectState s in o.States)
					{
						MeshMaterial[] materials = s.Prototype?.Mesh?.Materials;
						// (the picture goes round: one turn past its end is its beginning again)
						for (int i = 0; materials != null && i < materials.Length; i++) materials[i].WrapMode = OpenGlTextureWrapMode.RepeatRepeat;
					}
					strip.Parts[c] = o;
					found++;
				}
			}
			if (found == 0)
			{
				Log("sign '" + name + "': no car of this train shows " + e.GetAttribute("part") + "; left out.");
				return;
			}
			sign.Strips.Add(strip);
			if (first)
			{
				sign.At = strip.Start;
				Signs.Add(sign);
			}
			Show(sign);
			Log("sign '" + name + "' in " + found + " car(s): " + sign.Readings.Length + " readings, at " + (sign.Reading + 1) + ", " + sign.Readings[sign.Reading] + ".");
		}

		private static double[] Numbers(string list) => list.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();

		internal static IEnumerable<AnimatedObject> Parts(TrainBase train, int car)
		{
			if (!train.Cars[car].CarSections.TryGetValue(CarSectionType.Exterior, out CarSection body) || body.Groups == null) yield break;
			foreach (ElementsGroup g in body.Groups) foreach (AnimatedObject o in g?.Elements ?? new AnimatedObject[0]) if (o?.States != null && o.States.Length > 0) yield return o;
		}

		/// <summary>One of its states is one of these files.</summary>
		private static bool Shows(AnimatedObject o, string[] files) => o.StateFiles != null && o.StateFiles.Any(s => files.Any(f => string.Equals(s.Replace('\\', '/').Split('/').Last().Trim(), f.Trim(), StringComparison.OrdinalIgnoreCase)));

		/// <summary>Moves the sign's pictures, in every car, to where it's wound.</summary>
		private static void Show(Sign sign)
		{
			foreach (Strip s in sign.Strips)
			{
				double middle;
				if (s.Same != null) middle = s.Middles[s.Same[sign.Reading]];
				else
				{
					int k = Math.Max(0, Math.Min(s.Middles.Length - 1, (int)Math.Floor(sign.At)));
					middle = s.Middles[k] + (k + 1 < s.Middles.Length ? (sign.At - k) * (s.Middles[k + 1] - s.Middles[k]) : 0.0);
				}
				VrVariables.State[s.Control] = (middle - s.Middles[s.Start]) / s.Size;
			}
		}

		/// <summary>(self-test) Winds a sign to a reading at once.</summary>
		internal static void Set(Sign sign, double at)
		{
			sign.At = at;
			Show(sign);
		}

		// ---- the key ----

		/// <summary>Puts the key on the belt of this train's driver, or of its conductor in conductor mode, if it has signs to wind.
		/// Once a train.</summary>
		internal static void Build(TrainBase train)
		{
			if (train == null || train == builtFor || Signs.Count == 0) return;
			builtFor = train;
			string path = Path.Combine(Path.Combine(Path.Combine(Program.FileSystem.DataFolder, "VrKit"), "Common"), "SignKey.csv");
			if (!File.Exists(path) || !Program.CurrentHost.LoadObject(path, System.Text.Encoding.UTF8, out UnifiedObject loaded) || !(loaded is StaticObject model))
			{
				Log("no key for the signs: " + path + " could not be loaded.");
				return;
			}
			part = new AnimatedObject(Program.CurrentHost) { States = new[] { new ObjectState(model) }, CurrentState = 0, StateFiles = new[] { "vr-signkey" } };
			VrCabKit.AddTo(train, VrConductor.Active ? VrConductor.Car : -1, new List<AnimatedObject> { part });
			Made = part.internalObject != null;
			if (!Made) part = null;
			else Log("the key for the roll signs is on the belt.");
		}

		/// <summary>A sign's hole in a car this frame, in the world: its mouth, the way in, and up. False if that car has no such sign, or
		/// hasn't been placed.</summary>
		internal static bool Hole(TrainBase train, int car, Sign sign, bool other, out Vector3 hole, out Vector3 inward, out Vector3 up)
		{
			hole = inward = up = Vector3.Zero;
			if (train == null || sign == null || car < 0 || car >= train.Cars.Length) return false;
			ObjectState s = null;
			foreach (Strip strip in sign.Strips) s = s ?? strip.Parts[car]?.internalObject;
			if (s == null) return false;
			Matrix4D m = s.Rotate * s.Translation;
			if (m.Row3.X == 0.0 && m.Row3.Y == 0.0 && m.Row3.Z == 0.0) return false; // not placed yet
			double t = other ? -1.0 : 1.0;
			Vector3 at = new Vector3(t * sign.Hole.X, sign.Hole.Y, t * sign.Hole.Z);
			hole = VrCabTouch.ModelToWorld(m, at);
			inward = Vector3.Normalize(VrCabTouch.ModelToWorld(m, at + new Vector3(t * sign.Inward.X, sign.Inward.Y, t * sign.Inward.Z)) - hole);
			Vector3 u = VrCabTouch.ModelToWorld(m, at + new Vector3(0.0, 1.0, 0.0)) - hole;
			up = Vector3.Normalize(u - inward * Vector3.Dot(u, inward));
			return true;
		}

		/// <summary>Once a frame, after the train's objects have moved and after the door key. head*: the headset's position and its
		/// right and back directions in the world; carUp: the car's up.</summary>
		internal static void Update(VrInput input, VrHands.GripToWorld gripToWorld, Vector3 head, Vector3 headRight, Vector3 headBack, Vector3 carUp, double scale, double dt)
		{
			TrainBase train = TrainManager.PlayerTrain;
			if (!Made || train == null) return;
			bool madeUp = Fake[0] != null || Fake[1] != null;
			for (int h = 0; h < 2; h++)
			{
				double grip;
				if (madeUp)
				{
					valid[h] = Fake[h] != null;
					FakeHand f = Fake[h].GetValueOrDefault();
					hp[h] = f.Position; hx[h] = f.X; hy[h] = f.Y; hz[h] = f.Z;
					grip = f.Grip;
				}
				else
				{
					VrHandState s = input != null && input.Ready ? input.Hand(h) : default(VrHandState);
					valid[h] = s.PoseValid && gripToWorld != null;
					if (valid[h]) gripToWorld(s.Px, s.Py, s.Pz, s.Qx, s.Qy, s.Qz, s.Qw, out hp[h], out hx[h], out hy[h], out hz[h]);
					grip = s.Grip;
				}
				if (valid[h])
				{
					grips[h].Update(grip, dt);
					fist[h] = VrHands.InGrip(h, VrHands.CrankHold.At, hp[h], hx[h], hy[h], hz[h], scale);
				}
				else grips[h].Clear();
			}

			int near = Math.Max(0, Math.Min(train.Cars.Length - 1, CarBase.VrNearCar >= 0 ? CarBase.VrNearCar : train.CameraCar));
			Vector3 hole = Vector3.Zero, inward = Vector3.Zero, up = Vector3.Zero, o, x, y, z;
			if (At == Where.Hole && (!Hole(train, Car, In, Other, out hole, out inward, out up) || Holder < 0 && (hole - head).Norm() > Left)) ToBelt("left behind");

			if (Holder >= 0 && (!valid[Holder] || !grips[Holder].Closed))
			{
				if (At == Where.Hand) ToBelt("let go");
				else LetGo();
			}
			if (At == Where.Hole)
			{
				if (Holder >= 0) Turned(input, hole, inward, up);
				if (Holder < 0) Settle(dt);
				InHole(hole, inward, up, out o, out x, out y, out z);
				if (Holder >= 0 && Vector3.Dot(fist[Holder] - hole, -inward) - grabOut > PullOut && !grips[Holder].Opening)
				{
					At = Where.Hand;
					input?.Vibrate(Holder, 0.5f, 0.02);
					Log("the sign key is pulled out; sign '" + In.Name + "' at " + (In.Reading + 1) + ", " + In.Readings[In.Reading] + ".");
					Set(In, In.Reading);
					In = null;
					Car = -1;
					InHand(Holder, hp[Holder], hx[Holder], hy[Holder], hz[Holder], scale, out o, out x, out y, out z);
				}
			}
			else if (At == Where.Hand)
			{
				InHand(Holder, hp[Holder], hx[Holder], hy[Holder], hz[Holder], scale, out o, out x, out y, out z);
				if (!grips[Holder].Opening && FindHole(train, near, head, o + z * Tip, z, out hole, out inward, out up))
				{
					At = Where.Hole;
					Inserts++;
					stopped = false;
					Vector3 r = fist[Holder] - hole;
					r -= inward * Vector3.Dot(r, inward);
					if (r.Norm() < Middle) r = -y; // (the hand is right on the hole's axis: as the key hangs in the fist)
					Crank = Math.Atan2(Vector3.Dot(r, Vector3.Cross(up, inward)), Vector3.Dot(r, up));
					Grab(Holder, hole, inward, up);
					input?.Vibrate(Holder, 0.8f, 0.025);
					Click(train, 0.7, 0.8);
					InHole(hole, inward, up, out o, out x, out y, out z);
					Log("the sign key is in the hole of sign '" + In.Name + "' (car " + (Car + 1) + ", " + (Other ? "the car's other side" : "the car's own side") + "), at " + (In.Reading + 1) + ", " + In.Readings[In.Reading] + ".");
					if (!toldWind)
					{
						toldWind = true;
						VrNotice.Show("Wind it round: clockwise for the next sign.\nEvery car's sign turns with it.", 7.0);
					}
				}
			}
			else if (VrWalk.Seated)
			{
				Place(head - carUp * 1000.0, headRight, carUp, -headBack); // out of the way: there's nothing to wind from the seat
				Hands(scale, dt);
				return;
			}
			else Belt(head, headRight, carUp, scale, out o, out x, out y, out z);

			// a hand that closes on the sleeve
			Vector3 sleeve = o - y * Arm - z * Out;
			for (int h = 0; h < 2; h++)
			{
				if (!valid[h] || h == Holder) continue;
				double away = (fist[h] - sleeve).Norm();
				if (At == Where.Belt) grips[h].Feel(input, h, away, GrabReach);
				if (!grips[h].Rising || VrGrip.Busy(h) || away >= GrabReach) continue;
				input?.Vibrate(h, 0.5f, 0.02);
				if (At == Where.Hole) Grab(h, hole, inward, up);
				else
				{
					Log((h == 0 ? "left" : "right") + " hand takes the sign key " + (At == Where.Hand ? "from the other." : "off the belt."));
					Takes++;
					Holder = h;
					At = Where.Hand;
					InHand(h, hp[h], hx[h], hy[h], hz[h], scale, out o, out x, out y, out z);
					if (!toldTake)
					{
						toldTake = true;
						VrNotice.Show("The key for the roll signs. Its end goes into a hole\nof the sign box, by a side window in the car.", 7.0);
					}
				}
				break;
			}
			Place(o, x, y, z);

			// the hands: on the sleeve as they really are, or in the hole as a hand would wind it
			if (At == Where.Hole && Holder >= 0)
			{
				AtWall(Holder, Sleeve, inward, up, scale, out wallP[Holder], out wallX[Holder], out wallY[Holder], out wallZ[Holder]);
				wallP[Holder] -= hp[Holder];
			}
			Hands(scale, dt);
		}

		private static void Hands(double scale, double dt)
		{
			for (int h = 0; h < 2; h++)
			{
				bool mine = Holder == h;
				onSleeve[h] += ((mine && At == Where.Hole ? 1.0 : 0.0) - onSleeve[h]) * (1.0 - Math.Exp(-Math.Max(0.0, dt) / 0.06));
				if (mine && valid[h] && onSleeve[h] > 0.01)
				{
					VrHands.Between(hp[h], hx[h], hy[h], hz[h], hp[h] + wallP[h], wallX[h], wallY[h], wallZ[h], onSleeve[h], out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z);
					VrHands.Holding(h, VrHands.CrankHold, true, p, x, y, z, scale);
				}
				else VrHands.Holding(h, VrHands.CrankHold, mine);
				if (!mine) onSleeve[h] = 0.0;
			}
		}

		/// <summary>The hole that the key's end is at, in the cars round you.</summary>
		private static bool FindHole(TrainBase train, int near, Vector3 head, Vector3 end, Vector3 way, out Vector3 hole, out Vector3 inward, out Vector3 up)
		{
			for (int c = Math.Max(0, near - 1); c <= Math.Min(train.Cars.Length - 1, near + 1); c++)
			{
				foreach (Sign sign in Signs)
				{
					for (int side = 0; side < 2; side++)
					{
						if (!Hole(train, c, sign, side == 1, out hole, out inward, out up) || (hole - head).Norm() > 1.6 || Vector3.Dot(way, inward) < Math.Cos(HoleTurn)) continue;
						// (your hand goes through the wall: past the hole still counts)
						Vector3 d = end - hole;
						double deep = Vector3.Dot(d, inward);
						if (deep < -0.015 || deep > 0.10 || (d - inward * deep).Norm() > HoleReach) continue;
						Car = c;
						In = sign;
						Other = side == 1;
						return true;
					}
				}
			}
			hole = inward = up = Vector3.Zero;
			return false;
		}

		/// <summary>A hand closes on the sleeve in the hole (or brings the key there): what it does from here winds the roll.</summary>
		private static void Grab(int h, Vector3 hole, Vector3 inward, Vector3 up)
		{
			Holder = h;
			grabOut = Math.Min(Vector3.Dot(fist[h] - hole, -inward), Out + 0.02);
			haveAngle = Angle(h, hole, inward, up, out lastAngle);
		}

		/// <summary>Where a hand is round the hole, clockwise from straight up; false in the middle, where it can't be told.</summary>
		private static bool Angle(int h, Vector3 hole, Vector3 inward, Vector3 up, out double angle)
		{
			Vector3 r = fist[h] - hole;
			double u = Vector3.Dot(r, up), v = Vector3.Dot(r, Vector3.Cross(up, inward));
			angle = Math.Atan2(v, u);
			return u * u + v * v > Middle * Middle;
		}

		/// <summary>The hand on the sleeve winds the roll; or lets go of it, if it's too far away to be holding it.</summary>
		private static void Turned(VrInput input, Vector3 hole, Vector3 inward, Vector3 up)
		{
			InHole(hole, inward, up, out Vector3 o, out _, out Vector3 y, out Vector3 z);
			if ((fist[Holder] - (o - y * Arm - z * Out)).Norm() > Lost) { LetGo(); return; }
			if (grips[Holder].Opening || !Angle(Holder, hole, inward, up, out double angle)) { haveAngle = false; return; }
			double by = haveAngle ? Wrap(angle - lastAngle) : 0.0;
			haveAngle = true;
			lastAngle = angle;
			// It goes the way the hand goes, a little faster or slower while the sleeve isn't where the hand is (taken a little beside
			// it, or wound on against an end of the roll): so it never turns by itself, and never against the hand.
			double off = Wrap(angle - by - Crank), most = 0.35 * Math.Abs(by);
			bool ends = Wind(input, by + Math.Max(-most, Math.Min(most, off)));
			if (ends && !stopped)
			{
				stopped = true;
				Stops++;
				input?.Vibrate(Holder, 1.0f, 0.04);
				Click(TrainManager.PlayerTrain, 0.55, 0.9);
			}
			else if (!ends && by != 0.0) stopped = false;
		}

		/// <summary>Turns the crank by this much, and the roll with it: a click at every reading that comes to the middle. True: it's at
		/// the end of the roll, and would have gone on.</summary>
		private static bool Wind(VrInput input, double by)
		{
			double was = In.At, to = was + by / PerReading, end = In.Readings.Length - 1;
			bool ends = to > end || to < 0.0;
			to = Math.Max(0.0, Math.Min(end, to));
			Crank = Wrap(Crank + (to - was) * PerReading);
			In.At = to;
			Show(In);
			if (Math.Floor(to + 1e-9) > Math.Floor(was + 1e-9) || Math.Ceiling(to - 1e-9) < Math.Ceiling(was - 1e-9))
			{
				Clicks++;
				if (Holder >= 0) input?.Vibrate(Holder, 0.35f, 0.012);
				Click(TrainManager.PlayerTrain, 1.0, 0.6);
			}
			return ends;
		}

		/// <summary>Nobody holds it: the roll runs on, or back, to the nearest reading.</summary>
		private static void Settle(double dt)
		{
			double to = In.Reading - In.At, step = 5.0 * Math.Max(0.0, dt);
			if (to == 0.0) return;
			if (Math.Abs(to) <= step)
			{
				Wind(null, to * PerReading);
				Set(In, In.Reading);
			}
			else Wind(null, Math.Sign(to) * step * PerReading);
		}

		private static void LetGo()
		{
			Log("the sign key is let go of in the hole; sign '" + In.Name + "' at " + (In.Reading + 1) + ", " + In.Readings[In.Reading] + ".");
			Holder = -1;
		}

		private static void ToBelt(string why)
		{
			if (In != null) Set(In, In.Reading);
			In = null;
			Car = Holder = -1;
			At = Where.Belt;
			Log("the sign key is back on the belt (" + why + ").");
		}

		/// <summary>The pause panel is coming up: a hand that's winding lets go, and the roll is at the nearest reading.</summary>
		internal static void HandsOff()
		{
			if (At != Where.Hole) return;
			Holder = -1;
			Set(In, In.Reading);
		}

		private static SoundHandle tick;
		private static bool tickLoaded;

		/// <summary>The roll's click, at the sign box.</summary>
		private static void Click(TrainBase train, double pitch, double volume)
		{
			if (!tickLoaded)
			{
				tickLoaded = true;
				tick = VrCabButtons.ClickSound("SignTick.wav");
			}
			if (tick == null || Program.Sounds == null || train == null || Car < 0 || Car >= train.Cars.Length) return;
			double t = Other ? -1.0 : 1.0;
			Program.Sounds.PlaySound(tick, pitch, volume, new Vector3(t * In.Hole.X, In.Hole.Y, t * In.Hole.Z), train.Cars[Car], false);
		}

		// ---- where it is ----

		/// <summary>In a hand, from its grip pose: the sleeve through the fist, the shank out past the little finger, on the side of the
		/// back of the hand.</summary>
		internal static void InHand(int h, Vector3 p, Vector3 gx, Vector3 gy, Vector3 gz, double scale, out Vector3 o, out Vector3 x, out Vector3 y, out Vector3 z)
		{
			double m = h == 0 ? -1.0 : 1.0;
			Vector3 d = VrHands.CrankAlong;
			z = Vector3.Normalize(gx * (m * d.X) + gy * d.Y + gz * d.Z);
			y = gx * m;
			y = Vector3.Normalize(y - z * Vector3.Dot(y, z));
			x = Vector3.Cross(y, z);
			o = VrHands.InGrip(h, VrHands.CrankHold.At, p, gx, gy, gz, scale) + y * Arm + z * Out;
		}

		private static void InHole(Vector3 hole, Vector3 inward, Vector3 up, out Vector3 o, out Vector3 x, out Vector3 y, out Vector3 z)
		{
			z = inward;
			y = -(up * Math.Cos(Crank) + Vector3.Cross(up, inward) * Math.Sin(Crank));
			x = Vector3.Cross(y, z);
			o = hole;
		}

		/// <summary>On the belt, in front: the sleeve up, the shank hanging down.</summary>
		internal static void Belt(Vector3 head, Vector3 right, Vector3 up, double scale, out Vector3 o, out Vector3 x, out Vector3 y, out Vector3 z)
		{
			Vector3 r = right - up * Vector3.Dot(right, up);
			r = r.NormSquared() > 1e-9 ? Vector3.Normalize(r) : Vector3.Cross(up, new Vector3(0.0, 0.0, 1.0));
			Vector3 f = Vector3.Cross(r, up);
			z = -up;
			y = r;
			x = Vector3.Cross(y, z);
			o = head - up * (0.72 * scale) + f * (0.16 * scale) + y * Arm + z * Out;
		}

		/// <summary>The grip pose of a hand on a sleeve here, the way a hand winds it: palm down, the thumb nearest you, the wrist out to
		/// its own side and a little lower.</summary>
		internal static void AtWall(int h, Vector3 sleeve, Vector3 inward, Vector3 up, double scale, out Vector3 p, out Vector3 gx, out Vector3 gy, out Vector3 gz)
		{
			// along the sleeve, and to the wrist
			double m = h == 0 ? -1.0 : 1.0;
			Vector3 d = VrHands.CrankAlong, along = new Vector3(m * d.X, d.Y, d.Z), wrist = Vector3.Normalize(new Vector3(0.0, 1.0, 0.0) - along * along.Y);
			VrHands.AxesFrom(along, wrist, inward, Vector3.Cross(up, inward) * (m * Math.Cos(Low)) - up * Math.Sin(Low), out gx, out gy, out gz);
			p = sleeve - VrHands.InGrip(h, VrHands.CrankHold.At, Vector3.Zero, gx, gy, gz, scale);
		}

		/// <summary>The other way round from InHand: the grip pose of a hand that has the key here (self-test, stress test).</summary>
		internal static void GripFor(int h, Vector3 o, Vector3 y, Vector3 z, double scale, out Vector3 p, out Vector3 gx, out Vector3 gy, out Vector3 gz)
		{
			double m = h == 0 ? -1.0 : 1.0;
			Vector3 d = VrHands.CrankAlong, along = new Vector3(m * d.X, d.Y, d.Z), back = new Vector3(m, 0.0, 0.0);
			VrHands.AxesFrom(along, Vector3.Normalize(back - along * Vector3.Dot(back, along)), z, y, out gx, out gy, out gz);
			p = o - y * Arm - z * Out - VrHands.InGrip(h, VrHands.CrankHold.At, Vector3.Zero, gx, gy, gz, scale);
		}

		/// <summary>Where the sleeve's middle is with the key in this hole, turned so far (radians, from straight up, clockwise).</summary>
		internal static Vector3 SleeveAt(Vector3 hole, Vector3 inward, Vector3 up, double crank) => hole + (up * Math.Cos(crank) + Vector3.Cross(up, inward) * Math.Sin(crank)) * Arm - inward * Out;

		private static double Wrap(double a)
		{
			while (a > Math.PI) a -= 2.0 * Math.PI;
			while (a < -Math.PI) a += 2.0 * Math.PI;
			return a;
		}

		/// <summary>Writes the key's matrix (as VrKey.Place: the objects' world has z mirrored).</summary>
		private static void Place(Vector3 o, Vector3 x, Vector3 y, Vector3 z)
		{
			Position = o;
			Right = x;
			Up = y;
			Into = z;
			VrCabKit.Put(part, o, x, y, z);
		}

		/// <summary>(self-test) Puts it back where it was last drawn: the train's own update has moved it with the car.</summary>
		internal static void Again()
		{
			if (Made) Place(Position, Right, Up, Into);
		}

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: " + what);
	}
}
