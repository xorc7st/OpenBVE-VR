// OpenBVE VR: the door panel key, the Vapor key (step 10b, DESIGN §17.13; the driver's since §17.17).
//
// The key (Data\VrKit\Common\VaporKey.csv, made in Blender by vr-dev\tools\vapor_key_blender.py from the user's photos of
// a real one, DESIGN §17.53) hangs on your belt, at either hip (it starts on the right): in conductor mode for the conductor's
// panel, else for the driver's door panels if the kit gives them keyholes (VrDoorPanel; one on each wall of the R142's
// cab, DESIGN §17.19).
//   - Grip near it with either hand to take it: you hold it as you hold a key, its bow pinched between the thumb pad
//     and the side of the bent index finger, the shank out along the thumb (VrHands.KeyPinch, measured off the hand
//     model; the left hand's a mirror image). Grip it with your other hand to pass it over. Let go anywhere but in a
//     keyhole and it clips back on the belt at the hip nearer your hand.
//   - Bring the tip to a panel's keyhole, pointing in and turned near square (any quarter turn, within 25 degrees): it
//     slides in (a click in the hand), at OFF.
//   - The switch has three positions, and the key snaps into them as you turn your wrist (a click at each), and stays
//     where you leave it (DESIGN §17.18, the user's list):
//       OFF (centre): the panel's buttons are dead; the only position the key goes in or comes out;
//       ON (a quarter turn clockwise, looking into the keyhole): the panel works the whole train's doors;
//       CREW (a quarter turn anticlockwise): single-door access, the panel works only its own car's doors, for the crew
//       getting on and off at terminals and layups.
//   - While you hold it in the lock your hand turns with it, fingers on the bow: thumb on whichever face of the bow
//     matches how your own hand is turned when you take hold (so the hand you see is the hand you have).
// The key is a part of the conductor's car's body (or the driver's cab); its matrix is written every frame after the
// train's own update.
using System;
using System.Globalization;
using System.IO;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveVr;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrKey
	{
		internal enum Where { Belt, Hand, Lock }

		internal static Where At = Where.Belt;
		/// <summary>The hand holding it (in the hand, or on it in the lock), or -1.</summary>
		internal static int Holder = -1;
		internal enum Switch { Off, On, Crew }

		/// <summary>How far it is turned in the lock (radians, plus anticlockwise looking in; a few degrees of give round the
		/// position it's in while held).</summary>
		internal static double Turn;
		/// <summary>The switch's position (in the lock; OFF anywhere else).</summary>
		internal static Switch Setting = Switch.Off;
		/// <summary>A panel is powered: ON or CREW (or no key could be loaded, so the panels work without one).</summary>
		internal static bool On => noKey || Setting != Switch.Off;
		/// <summary>CREW: the panel works only its own car's doors.</summary>
		internal static bool Crew => !noKey && Setting == Switch.Crew;
		/// <summary>The keyhole it's in (VrDoorPanel.Locks; the conductor's is 0), or -1.</summary>
		internal static int LockIndex = -1;
		/// <summary>The panel with keyhole `i` is powered: the key is in it, at ON or CREW.</summary>
		internal static bool OnAt(int i) => noKey || At == Where.Lock && LockIndex == i && Setting != Switch.Off;
		internal static bool CrewAt(int i) => !noKey && At == Where.Lock && LockIndex == i && Setting == Switch.Crew;
		/// <summary>The hip it hangs at, on the belt: 0 left, 1 right.</summary>
		internal static int Hip = 1;
		private static bool noKey;
		internal static int Inserts, Removals, Switches;
		/// <summary>One position of the switch from the next: the lock's three dots (RUN, ON, TERM on the R142's) are
		/// about 45 degrees apart, and the key points at them: OFF at the top one, ON the right one, CREW the left one
		/// (the user's 3rd headset test, 2026-12-14; it had been 90 degrees).</summary>
		internal const double Step = 45.0 * Math.PI / 180.0;
		/// <summary>The turn for ON: one step clockwise, looking into the keyhole. Turn is measured from the keyhole's
		/// up towards Cross(inward, up), which in OpenBVE's world (x right, y up, z forward) is to the left as you face the
		/// panel: anticlockwise. The self-test checks it against the camera's right.</summary>
		internal const double OnTurn = -Step;

		/// <summary>Self-test: a fake right hand (no headset).</summary>
		internal struct FakeHand
		{
			internal Vector3 Position, X, Y, Z;
			internal double Grip;
			/// <summary>When set, the hand is in this car's frame and rides with it, as a real one does (DESIGN §17.25).</summary>
			internal global::TrainManager.Car.CarBase Car;
		}
		internal static FakeHand? Fake;

		/// <summary>Past this from a position, the key snaps to the next one (radians: halfway, plus a little).</summary>
		private const double Snap = 25.0 * Math.PI / 180.0;
		/// <summary>How far the key gives round the position it's in while you turn (radians).</summary>
		private const double Give = 6.0 * Math.PI / 180.0;
		private const double SquareTolerance = 35.0 * Math.PI / 180.0, PointTolerance = 30.0 * Math.PI / 180.0;
		/// <summary>The tip must come this close to the keyhole's mouth to go in (metres).</summary>
		private const double InsertReach = 0.03;
		/// <summary>How deep the tip sits in the lock (metres): its 10.5 mm of straight square, less a little.</summary>
		private const double InsertDepth = 0.009;
		private const double GrabReach = 0.10, LetGoReach = 0.15, PullOut = 0.05;
		/// <summary>Where the thumb and finger pinch it, in the key's own coordinates (the bow's mid-plane; it is z -0.017 to
		/// -0.050 and x -0.026 to 0.029): over the ring hole at the back, so the thumb leaves the VAPOR diamond in sight.</summary>
		internal static readonly Vector3 HoldPoint = new Vector3(0.002, 0.0, -0.043);
		/// <summary>How far in front of the grip a closed hand holds things (metres, along the controller's pointing
		/// direction): the cords and window sashes use it (the key itself is pinched, VrHands.KeyPinchAt).</summary>
		internal const double HandReach = 0.035;

		private static AnimatedObject part;
		private static double baseAngle, lastRoll, wristTurn;
		private static int rollAxis;
		/// <summary>Where the hand took hold: how far out from the keyhole's mouth, along the lock, which rides with its car. So
		/// a train moving on, or running round a curve, doesn't read as a pull (DESIGN §17.25, §17.44).</summary>
		private static double grabOut;
		private static readonly VrGrip[] grips = { new VrGrip(), new VrGrip() };
		/// <summary>In the lock, each hand's thumb is on the key's +y face (1) or its -y face (-1); `choose`: pick it at the
		/// next frame, to match the real hand.</summary>
		private static readonly double[] thumbSide = { 1.0, 1.0 };
		private static readonly bool[] choose = new bool[2];

		/// <summary>The key is on the belt for a panel: the conductor's, or the driver's door panel.</summary>
		internal static bool InUse => VrConductor.Active || VrDoorPanel.KeyedForDriver;

		/// <summary>How many keyholes the key is for: the conductor's one, or the driver's door panels'.</summary>
		internal static int LockCount => VrConductor.Active ? VrConductor.Panels.Count : VrDoorPanel.Locks.Count;

		/// <summary>Keyhole `i` this frame, in the world.</summary>
		internal static bool Keyhole(TrainBase train, int i, out Vector3 hole, out Vector3 inward, out Vector3 up) =>
			VrConductor.Active ? VrConductor.Keyhole(train, i, out hole, out inward, out up) : VrDoorPanel.Keyhole(train, i, out hole, out inward, out up);

		/// <summary>The key's turn in the lock, as drawn (the modelled barrel turns with it: VrKeySwitch).</summary>
		internal static double LockAngle => baseAngle + Turn;

		internal static void Reset()
		{
			VrKeySwitch.Reset();
			part = null;
			At = Where.Belt;
			Holder = -1;
			Turn = 0.0;
			Setting = Switch.Off;
			noKey = false;
			Inserts = Removals = Switches = 0;
			grips[0].Clear();
			grips[1].Clear();
			choose[0] = choose[1] = false;
			thumbSide[0] = thumbSide[1] = 1.0;
			LockIndex = -1;
			Hip = VrComfort.LeftHanded ? 0 : 1;
			VrHands.OnKey(0, false);
			VrHands.OnKey(1, false);
		}

		/// <summary>Loads the key's model into the conductor's car.</summary>
		internal static void Build(TrainBase train, int car, string path)
		{
			if (string.IsNullOrEmpty(path) || !File.Exists(path) || !Program.CurrentHost.LoadObject(path, System.Text.Encoding.UTF8, out UnifiedObject loaded) || !(loaded is StaticObject model))
			{
				Program.FileSystem.AppendToLogFile("VR: the door key " + path + " could not be loaded; the panel works without it.");
				noKey = true;
				return;
			}
			part = new AnimatedObject(Program.CurrentHost) { States = new[] { new ObjectState(model) }, CurrentState = 0, StateFiles = new[] { "vr-key" } };
			VrCabKit.AddTo(train, car, new System.Collections.Generic.List<AnimatedObject> { part });
			Program.FileSystem.AppendToLogFile("VR: the door key " + Path.GetFileName(path) + " on the belt (" + (car < 0 ? "the driver's door panel" : "the conductor's panel in car " + car) + ").");
		}

		/// <summary>Once a frame, after the train's objects have moved. head*: the headset's position and its right and back
		/// directions in the world; up: the car's up.</summary>
		internal static void Update(VrInput input, VrHands.GripToWorld gripToWorld, Vector3 headPosition, Vector3 headRight, Vector3 headBack, Vector3 up, double playerScale, double dt = 0.0)
		{
			TrainBase train = TrainManager.PlayerTrain;
			if (Shown != null) { Shown(); return; }
			VrKeySwitch.Update(); // the barrel turns with the key (last frame's turn)
			if (!InUse || part?.internalObject == null || train == null)
			{
				return;
			}
			// the hands: where the fingers hold, the grip's axes, gripping or not (with a little hysteresis)
			bool[] valid = new bool[2], rising = new bool[2];
			Vector3[] hold = new Vector3[2], across = new Vector3[2], along = new Vector3[2], gx = new Vector3[2], gy = new Vector3[2], gz = new Vector3[2];
			double scale = Fake != null ? 1.0 : playerScale;
			for (int h = 0; h < 2; h++)
			{
				double grip;
				Vector3 p;
				if (Fake != null)
				{
					if (h == 0) continue;
					FakeHand f = Fake.Value;
					p = f.Position; gx[h] = f.X; gy[h] = f.Y; gz[h] = f.Z;
					if (f.Car != null)
					{
						p = VrWalk.FromCar(f.Car, f.Position);
						gx[h] = VrWalk.FromCar(f.Car, f.Position + f.X) - p;
						gy[h] = VrWalk.FromCar(f.Car, f.Position + f.Y) - p;
						gz[h] = VrWalk.FromCar(f.Car, f.Position + f.Z) - p;
					}
					grip = f.Grip;
				}
				else
				{
					VrHandState s = input != null && input.Ready ? input.Hand(h) : default(VrHandState);
					if (!s.PoseValid || gripToWorld == null) { grips[h].Clear(); continue; }
					gripToWorld(s.Px, s.Py, s.Pz, s.Qx, s.Qy, s.Qz, s.Qw, out p, out gx[h], out gy[h], out gz[h]);
					grip = s.Grip;
				}
				// where this hand's thumb and finger would pinch the key
				VrHands.KeyPinchAt(h, p, gx[h], gy[h], gz[h], scale, out hold[h], out across[h], out along[h]);
				valid[h] = true;
				grips[h].Update(grip, Fake != null ? 1.0 : dt);
				rising[h] = grips[h].Rising && !VrGrip.Busy(h);
			}
			// the keyhole it's in (in the lock)
			bool haveLock = Keyhole(train, Math.Max(0, LockIndex), out Vector3 hole, out Vector3 inward, out Vector3 lockUp);
			Vector3 x0 = lockUp, y0 = Vector3.Cross(inward, lockUp);

			Vector3 o = Vector3.Zero, kx = Vector3.Zero, ky = Vector3.Zero, kz = Vector3.Zero;
			switch (At)
			{
				case Where.Belt:
				{
					Belt(Hip, headPosition, headRight, headBack, up, playerScale, out o, out kx, out ky, out kz);
					Vector3 at = o + kx * HoldPoint.X + ky * HoldPoint.Y + kz * HoldPoint.Z;
					for (int h = 0; h < 2; h++)
					{
						double away = (hold[h] - at).Norm();
						if (valid[h]) grips[h].Feel(input, h, away, GrabReach);
						if (valid[h] && rising[h] && away < GrabReach)
						{
							At = Where.Hand;
							Holder = h;
							input?.Vibrate(h, 0.5f, 0.02);
							Log((h == 0 ? "left" : "right") + " hand takes the key off the belt (" + (Hip == 0 ? "left" : "right") + " hip).");
							break;
						}
					}
					break;
				}
				case Where.Hand:
				{
					int h = Holder;
					if (h < 0 || !valid[h] || !grips[h].Closed)
					{
						// let go: it clips on at the hip nearer the hand
						At = Where.Belt;
						Holder = -1;
						if (h >= 0 && valid[h])
						{
							Belt(0, headPosition, headRight, headBack, up, playerScale, out Vector3 l, out _, out _, out _);
							Belt(1, headPosition, headRight, headBack, up, playerScale, out Vector3 r, out _, out _, out _);
							Hip = (hold[h] - l).Norm() < (hold[h] - r).Norm() ? 0 : 1;
						}
						Log("key let go: back on the belt, " + (Hip == 0 ? "left" : "right") + " hip.");
						Belt(Hip, headPosition, headRight, headBack, up, playerScale, out o, out kx, out ky, out kz);
						break;
					}
					InHand(hold[h], across[h], along[h], out o, out kx, out ky, out kz);
					// the other hand takes it over
					int other = 1 - h;
					Vector3 heldAt = o + kx * HoldPoint.X + ky * HoldPoint.Y + kz * HoldPoint.Z;
					if (valid[other] && rising[other] && (hold[other] - heldAt).Norm() < GrabReach)
					{
						Holder = other;
						input?.Vibrate(other, 0.5f, 0.02);
						Log((other == 0 ? "left" : "right") + " hand takes the key from the " + (h == 0 ? "left" : "right") + ".");
						InHand(hold[other], across[other], along[other], out o, out kx, out ky, out kz);
						break;
					}
					for (int i = 0; i < LockCount; i++)
					{
						if (!Keyhole(train, i, out Vector3 mouth, out Vector3 into, out Vector3 lu)) continue;
						if ((o - mouth).Norm() >= InsertReach || Vector3.Dot(kz, into) <= Math.Cos(PointTolerance)) continue;
						Vector3 lx = lu, ly = Vector3.Cross(into, lu);
						double psi = Math.Atan2(Vector3.Dot(kx, ly), Vector3.Dot(kx, lx));
						// it goes in only at OFF, its pointed end at the top dot, as a real switch key does; so the
						// positions are always the lock's dots
						if (Math.Abs(psi) < SquareTolerance)
						{
							At = Where.Lock;
							LockIndex = i;
							hole = mouth; inward = into; lockUp = lu; x0 = lx; y0 = ly; haveLock = true;
							baseAngle = 0.0;
							Turn = 0.0;
							Setting = Switch.Off;
							Grab(h, hold[h], hole, gx[h], gy[h], inward, x0, y0);
							Inserts++;
							input?.Vibrate(h, 0.8f, 0.025);
							Clack(train, mouth);
							Log("key in the keyhole of the " + (VrConductor.Active ? VrConductor.Panels[i].Name : VrDoorPanel.Locks[i].Name) + ".");
							InLock(hole, inward, x0, y0, out o, out kx, out ky, out kz);
							break;
						}
					}
					break;
				}
				default: // in the lock
				{
					if (!haveLock)
					{
						Belt(Hip, headPosition, headRight, headBack, up, playerScale, out o, out kx, out ky, out kz);
						break;
					}
					int h = Holder;
					if (h >= 0 && (!valid[h] || !grips[h].Closed))
					{
						// let go: it stays in the position it's in
						Holder = -1;
						Turn = Detent() * Step;
						Log("key let go in the lock, at " + Setting.ToString().ToUpperInvariant() + ".");
					}
					else if (h >= 0)
					{
						// the wrist turns it; it snaps from one position to the next, with a little give round each
						// (followed frame by frame, so a turn of more than half a circle in one grip doesn't wrap round)
						// (not while the fingers open: the wrist that relaxed on the way took the key off ON, or out)
						bool opening = grips[h].Opening;
						int d = Detent();
						if (!opening)
						{
							double roll = Roll(h, gx[h], gy[h], inward, x0, y0);
							wristTurn = Math.Max(-Step - Give, Math.Min(Step + Give, wristTurn + Wrap(roll - lastRoll)));
							lastRoll = roll;
							double wrist = wristTurn;
							if (wrist - d * Step > Snap && d < 1) d++;
							else if (wrist - d * Step < -Snap && d > -1) d--;
							Turn = d * Step + Math.Max(-Give, Math.Min(Give, wrist - d * Step));
						}
						InLock(hole, inward, x0, y0, out o, out kx, out ky, out kz);
						Vector3 at = o + kx * HoldPoint.X + ky * HoldPoint.Y + kz * HoldPoint.Z;
						if (!opening && d == 0 && Vector3.Dot(hold[h] - hole, -inward) - grabOut > PullOut)
						{
							At = Where.Hand;
							Turn = 0.0;
							LockIndex = -1;
							Removals++;
							input?.Vibrate(h, 0.5f, 0.02);
							Log("key pulled out of the keyhole.");
							InHand(hold[h], across[h], along[h], out o, out kx, out ky, out kz);
						}
						else if ((hold[h] - at).Norm() > LetGoReach)
						{
							Holder = -1;
							Turn = d * Step;
						}
					}
					else
					{
						InLock(hole, inward, x0, y0, out o, out kx, out ky, out kz);
						Vector3 at = o + kx * HoldPoint.X + ky * HoldPoint.Y + kz * HoldPoint.Z;
						for (int g = 0; g < 2; g++)
						{
							if (valid[g] && rising[g] && (hold[g] - at).Norm() < GrabReach)
							{
								Grab(g, hold[g], hole, gx[g], gy[g], inward, x0, y0);
								input?.Vibrate(g, 0.4f, 0.015);
								break;
							}
						}
					}
					if (At == Where.Lock)
					{
						InLock(hole, inward, x0, y0, out o, out kx, out ky, out kz);
					}
					break;
				}
			}

			// the switch's position
			Switch now = At != Where.Lock ? Switch.Off : Detent() == 0 ? Switch.Off : Math.Sign(Detent()) == Math.Sign(OnTurn) ? Switch.On : Switch.Crew;
			if (now != Setting)
			{
				Setting = now;
				Switches++;
				if (Holder >= 0) input?.Vibrate(Holder, 0.9f, 0.03);
				Clack(train, hole);
				Log("key switch at " + Setting.ToString().ToUpperInvariant() + (Setting == Switch.On ? ": the door panel works the train's doors." : Setting == Switch.Crew ? ": the door panel works only its own car's doors." : ": the door panel is off."));
			}
			Place(o, kx, ky, kz);
			VrKeySwitch.Update(); // and the barrel with it, this frame (a snap to ON had it a frame behind)

			// the hands: pinching the key while they hold it; in the lock the hand turns with it
			for (int h = 0; h < 2; h++)
			{
				bool holding = Holder == h && (At == Where.Hand || At == Where.Lock);
				if (holding && At == Where.Lock)
				{
					if (choose[h] && valid[h])
					{
						// thumb on the face of the bow that turns the drawn hand most nearly as the real one is turned
						double best = double.MinValue;
						foreach (double side in new[] { 1.0, -1.0 })
						{
							VrHands.GripForKeyPinch(h, HoldAt, ky * side, kz, scale, out _, out Vector3 cx, out Vector3 cy, out Vector3 cz);
							double match = Vector3.Dot(cx, gx[h]) + Vector3.Dot(cy, gy[h]) + Vector3.Dot(cz, gz[h]);
							if (match > best) { best = match; thumbSide[h] = side; }
						}
						choose[h] = false;
					}
					VrHands.GripForKeyPinch(h, HoldAt, ky * thumbSide[h], kz, scale, out Vector3 hp, out Vector3 hx, out Vector3 hy, out Vector3 hz);
					VrHands.OnKey(h, true, hp, hx, hy, hz, scale);
				}
				else
				{
					VrHands.OnKey(h, holding);
				}
			}
		}

		/// <summary>The pause panel is coming up: a hand turning the key lets go of it, and it stays at the position it's in
		/// (the hand that pointed at Resume turned it off, or pulled it out; DESIGN §17.44).</summary>
		internal static void HandsOff()
		{
			if (At != Where.Lock || Holder < 0) return;
			Turn = Detent() * Step;
			Holder = -1;
		}

		private static OpenBveApi.Sounds.SoundHandle clack;
		private static bool clackLoaded;

		/// <summary>The lock's click (going in, and at each position), at the keyhole: the button click, deeper.</summary>
		private static void Clack(TrainBase train, Vector3 at)
		{
			if (!clackLoaded)
			{
				clackLoaded = true;
				clack = VrCabButtons.ClickSound("ButtonPress.wav");
			}
			if (clack == null || Program.Sounds == null) return;
			int c = VrConductor.Active ? VrConductor.Car : train.DriverCar;
			if (c < 0 || c >= train.Cars.Length) return;
			Program.Sounds.PlaySound(clack, 0.62, 0.7, VrWalk.ToCar(train.Cars[c], at), train.Cars[c], false);
		}

		/// <summary>Self-test: puts the key in keyhole `i`, at ON, let go.</summary>
		internal static void TestPut(int i)
		{
			if (i < 0) // back on the belt
			{
				At = Where.Belt;
				LockIndex = Holder = -1;
				Turn = 0.0;
				Setting = Switch.Off;
				return;
			}
			At = Where.Lock;
			LockIndex = i;
			Holder = -1;
			baseAngle = 0.0;
			Turn = OnTurn;
			Setting = Switch.On;
		}

		/// <summary>The position the key is in: -1, 0 (OFF) or 1, by steps.</summary>
		private static int Detent() => Math.Max(-1, Math.Min(1, (int)Math.Round(Turn / Step)));

		/// <summary>Hanging at a hip (0 left, 1 right): tip down, the bow's flat facing out to the side.</summary>
		internal static void Belt(int hip, Vector3 head, Vector3 right, Vector3 back, Vector3 up, double scale, out Vector3 o, out Vector3 x, out Vector3 y, out Vector3 z)
		{
			Vector3 f = -back - up * Vector3.Dot(-back, up);
			f = f.NormSquared() > 1e-9 ? Vector3.Normalize(f) : Vector3.Cross(right, up);
			Vector3 r = right - up * Vector3.Dot(right, up);
			r = r.NormSquared() > 1e-9 ? Vector3.Normalize(r) : Vector3.Cross(up, f);
			double side = hip == 0 ? -1.0 : 1.0;
			Vector3 at = head - up * (0.72 * scale) + r * (0.20 * scale * side) + f * (0.02 * scale);
			z = -up;
			y = r * side;
			x = Vector3.Cross(y, z);
			o = at - (x * HoldPoint.X + y * HoldPoint.Y + z * HoldPoint.Z);
		}

		/// <summary>Pinched between thumb and finger: the bow's flat across the pinch, the shank out along the thumb.</summary>
		private static void InHand(Vector3 hold, Vector3 across, Vector3 along, out Vector3 o, out Vector3 x, out Vector3 y, out Vector3 z)
		{
			y = Vector3.Normalize(across);
			z = along - y * Vector3.Dot(along, y);
			z = z.NormSquared() > 1e-9 ? Vector3.Normalize(z) : Vector3.Cross(y, new Vector3(0, 1, 0));
			x = Vector3.Cross(y, z);
			o = hold - (x * HoldPoint.X + y * HoldPoint.Y + z * HoldPoint.Z);
		}

		private static void InLock(Vector3 hole, Vector3 inward, Vector3 x0, Vector3 y0, out Vector3 o, out Vector3 x, out Vector3 y, out Vector3 z)
		{
			double a = baseAngle + Turn;
			z = inward;
			x = x0 * Math.Cos(a) + y0 * Math.Sin(a);
			y = Vector3.Cross(z, x);
			o = hole + inward * InsertDepth;
		}

		/// <summary>Takes hold of the key in the lock: its turn follows the wrist's roll from here.</summary>
		private static void Grab(int h, Vector3 position, Vector3 hole, Vector3 gx, Vector3 gy, Vector3 inward, Vector3 x0, Vector3 y0)
		{
			Holder = h;
			choose[h] = true;
			// roll measured on whichever of the grip's side axes lies flattest across the keyhole
			rollAxis = Math.Abs(Vector3.Dot(gx, inward)) <= Math.Abs(Vector3.Dot(gy, inward)) ? 0 : 1;
			lastRoll = Roll(h, gx, gy, inward, x0, y0);
			wristTurn = Turn;
			grabOut = Vector3.Dot(position - hole, -inward);
		}

		private static double Roll(int h, Vector3 gx, Vector3 gy, Vector3 inward, Vector3 x0, Vector3 y0)
		{
			Vector3 v = rollAxis == 0 ? gx : gy;
			v -= inward * Vector3.Dot(v, inward);
			return Math.Atan2(Vector3.Dot(v, y0), Vector3.Dot(v, x0));
		}

		private static double Wrap(double a)
		{
			while (a > Math.PI) a -= 2.0 * Math.PI;
			while (a < -Math.PI) a += 2.0 * Math.PI;
			return a;
		}

		/// <summary>Writes the key's matrix: model x, y, z go to the given world axes, its origin (the tip) to o. The
		/// objects' world has z mirrored (VrCabTouch.ModelToWorld), hence the flips.</summary>
		internal static void Place(Vector3 o, Vector3 x, Vector3 y, Vector3 z)
		{
			VrCabKit.Put(part, o, x, y, z);
			Position = o;
			Axis = z;
			HoldAt = o + x * HoldPoint.X + y * HoldPoint.Y + z * HoldPoint.Z;
		}

		/// <summary>Held up for a picture (self-test): this puts the key somewhere, in place of the frame's own work.</summary>
		internal static Action Shown;

		/// <summary>Its model (self-test).</summary>
		internal static StaticObject Model => part?.internalObject?.Prototype;

		/// <summary>The tip, the shank's direction and where the fingers hold it, as last drawn (self-test).</summary>
		internal static Vector3 Position, Axis, HoldAt;

		private static string Degrees(double a) => (a * 180.0 / Math.PI).ToString("0", CultureInfo.InvariantCulture) + " degrees";

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: " + what);
	}
}
