// OpenBVE VR: driving with your hands on the cab's handles (steps 5-6, DESIGN §8-9).
//
// The handle scanner looks through the 3D cab's animated objects for the ones the train's handles move:
//   combined handle (power and brake: NTT, R46/R68-style)   - reads powerNotch and brakeNotch*/emergencyBrake
//   power handle / master controller (SMEE)                  - reads powerNotch
//   brake handle / brake controller (SMEE)                   - reads brakeNotch*/emergencyBrake
//   reverser (SMEE key)                                      - reads reverserNotch
// Gripping near one locks that hand onto it. Two ways of moving it:
//   push - a lever that tilts fore and aft: hand travel forward/back steps the notches
//          (D18: forward = power on a combined handle), 3 cm a notch.
//   turn - a rotary handle (turns about an upright axis, like the SMEE controllers): swing the hand round the
//          handle's pivot. The cab's own animation is sampled at every position, so the hand follows the model.
// The newer trains' reverser is a small arrow beside the handle (VrReverser): a knob, pinched with the index trigger and
// twisted, or slid round (DESIGN §17.43).
// Each position is sent with the same handle calls OpenBVE's own controls use, so the train's power and brake behave
// exactly as from the keyboard and no train file changes. The cab animation then moves the handle and the hand rides on it.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using LibRender2.Trains;
using OpenBveApi.FunctionScripting;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveVr;
using TrainManager.Handles;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrCabHandle
	{
		/// <summary>Hand travel per notch on a push lever (metres). The R142's handle moves only millimetres per notch,
		/// far too little to aim with a real hand, so notches are spaced out in hand travel instead.</summary>
		internal static double NotchSpacing = 0.03;
		/// <summary>How close (metres, before player size) the hand must be to a handle's grip to take it.</summary>
		private const double GrabReach = 0.12;
		/// <summary>A separate reverser key (SMEE) is taken by the pinch between thumb and finger, anywhere along the key
		/// within this (metres, before player size); it wins over the master controller beside it (DESIGN §17.24).</summary>
		private const double KeyReach = 0.05;
		/// <summary>The newer trains' reverser arrow: how near the pinch must be to it (metres, before player size); a pull of
		/// the trigger with the palm this near another handle's grip is a hand closing on that one, not a pinch; and how long
		/// the trigger is in before it counts, as a hand closing on the handle can pull it first.</summary>
		private const double KnobReach = 0.04, KnobPalm = 0.06, PinchWait = 0.08;
		/// <summary>But on the R160A the arrow is so close to the handle that a palm pinching it is right beside the handle's grip: with
		/// the pinch this much nearer to the arrow than the palm to the grip, it's the arrow all the same (DESIGN §17.58).</summary>
		private const double KnobOn = 0.4;
		/// <summary>One position of the arrow: this much twist of the wrist (radians), or this far round with the hand (metres).</summary>
		private const double KnobTwist = 0.30, KnobSlide = 0.020;
		private const float GripOn = 0.60f, GripOff = 0.20f;
		/// <summary>The grip must stay open this long (seconds) before the hand lets go: the Touch grip sensor dips for
		/// a moment when you push the controller.</summary>
		private const double LetGoDelay = VrGrip.OpenFor;
		/// <summary>Further than this from the handle it holds (metres, before player size), the hand has let go of it: you
		/// walked away, or turned the view right round.</summary>
		private const double ArmReach = 0.9;
		/// <summary>Letting go of a combined handle in power puts it back to neutral (D19; the NTT deadman is a floor pedal).
		/// Letting go of an SMEE master controller in P1-P3 springs it back to off: its deadman is built in (D20).
		/// Brake handles and the reverser stay where they are let go.</summary>
		internal static bool ReturnToNeutral = true;

		/// <summary>vr.xml's &lt;Handle turn="n"/&gt;: the grip of this train's handle lies fore and aft until a hand has turned it across,
		/// to face the front window; only then does it move, and let go it lies back (the real one's deadman). vrstate[n] is how far
		/// it's turned, 0 to 1. -1: this train's doesn't turn (DESIGN §17.58).</summary>
		internal static int TurnControl = -1;
		/// <summary>How far the hand has to turn it (degrees): as far as it still points away from the window, but at least and at most
		/// this; and how far to the side a hand on the lying grip is drawn.</summary>
		private const double TurnLeast = 25.0, TurnMost = 60.0, LieLeast = 20.0, LieUsual = 45.0;

		private enum Role { Combined, Power, Brake, Reverser }
		private enum Motion { Push, Turn }

		private sealed class CabHandle
		{
			internal Role Role;
			internal Motion Motion;
			internal AnimatedObject Object;
			internal int Axis;              // driving rotation: 0 = X, 1 = Y, 2 = Z
			internal Vector3 GripLocal;     // where the fist closes, in the handle model's coordinates
			internal Vector3 BarLocal;      // the fist's axis runs along this, in the model's coordinates
			internal double Reach;          // grip distance from the turning axis (turn handles)
			internal double[] Angle;        // the driving rotation at every position (sampled from the cab animation)
			internal double[] WorldAngle;   // the grip's angle about the axis at every position, measured in the cab
			internal int Count;
			internal int Position;
			internal int Holder = -1;
			// while held
			internal double Travel;         // push: metres of hand travel; turn: radians swung (plus the grab angle)
			internal Vector3 InCar;         // turn: the point of the hand that works it, in the car's frame; only the hand's own movement moves it
			internal int Direction = 1;     // push: +1 if hand forward = higher position
			internal double KeyAcross = 1;  // reverser key: thumb on top (+1) or underneath (-1), chosen at the grab
			internal double KeyAlong = 1;   // reverser key: hand past the bow (+1) or over the key towards its pivot (-1)
			// the reverser arrow
			internal bool Knob;
			internal Vector3 TailLocal, PinchLocal, FingersLocal; // its tail; where it's pinched; how the fingers point then
			internal double SlideSense = 1;                       // -1: pinched behind its pivot
			// a grip that has to be turned first
			internal bool Turns => Role == Role.Combined && TurnControl >= 0;
			internal bool Free => !Turns || Turned >= 1.0;
			internal double Turned, Shown;                        // by the hand; as it's drawn (0 lying, 1 across)
			internal double Need = LieUsual, Lie = LieUsual;      // degrees the hand has to turn; degrees off the window it's drawn at first
			internal double Pushed;                               // how far it was pushed before it was free (metres)
			internal bool Told;
			// a cab whose own animation turns the grip fore and aft in emergency (the R142s, the older R142A): which rotation, and what it does
			internal int LieAxis = -1;
			internal AnimationScript LieFunction;
			internal string Name => Role == Role.Combined ? "handle" : Role == Role.Power ? "master controller" : Role == Role.Brake ? "brake handle" : "reverser";
		}

		private static TrainBase scannedTrain;
		private static readonly List<CabHandle> handles = new List<CabHandle>();
		private static bool scanFailedLogged;
		private static readonly CabHandle[] holding = new CabHandle[2];
		private static readonly bool[] gripWasDown = new bool[2];
		private static readonly double[] openFor = new double[2];
		/// <summary>The index triggers: how long each is in, whether this pull has been used, and whether it holds the arrow.</summary>
		private static readonly double[] pulledFor = new double[2];
		private static readonly bool[] pullUsed = new bool[2], byTrigger = new bool[2];

		/// <summary>A hand in the world: the palm's place, and how it's turned (its grip's axes).</summary>
		private struct Pose { internal Vector3 P, X, Y, Z; }

		/// <summary>The controllers as they were last frame. What a hand does to a handle is how far it moved since then, with
		/// both frames' poses seen through THIS frame's view. So a train going round a curve, the view turned or moved with a
		/// stick, a new player size, sitting down or a pause moves no handle: only the hand itself does (DESIGN §17.44).</summary>
		private static readonly VrHandState[] before = new VrHandState[2];
		private static readonly bool[] beforeKnown = new bool[2];
		private static readonly Pose[] now = new Pose[2], was = new Pose[2];
		/// <summary>A handle this hand still has its fist round, though the other hand took it over: it has it back when that
		/// one opens.</summary>
		private static readonly CabHandle[] under = new CabHandle[2];

		/// <summary>The hands weren't looked at for a while (the pause panel, another view): where they were is no measure.</summary>
		internal static void ForgetHands() => beforeKnown[0] = beforeKnown[1] = false;

		/// <summary>True while this hand's thumbstick works the reverser (it holds the combined handle or master controller),
		/// so the camera code leaves that stick alone.</summary>
		internal static bool UsesStick(int hand) => holding[hand] != null && (holding[hand].Role == Role.Combined || holding[hand].Role == Role.Power);

		/// <summary>Text for the stats line.</summary>
		internal static string StatusText
		{
			get
			{
				if (handles.Count == 0) return "no handles";
				TrainBase t = TrainManager.PlayerTrain;
				StringBuilder b = new StringBuilder();
				foreach (CabHandle c in handles)
				{
					if (b.Length > 0) b.Append("  ");
					b.Append(c.Holder >= 0 ? "[" : "").Append(PositionName(t, c, c.Position)).Append(c.Holder >= 0 ? "]" : "");
				}
				return b.ToString();
			}
		}

		/// <summary>Called once a frame, before the hands are posed.</summary>
		internal static void Update(VrInput input, VrHands.GripToWorld gripToWorld, double playerScale, bool inCab, double dt)
		{
			VrHands.ClearLock(0);
			VrHands.ClearLock(1);
			TrainBase train = TrainManager.PlayerTrain;
			if (!inCab || train == null || input == null || !input.Ready)
			{
				LetGoAll();
				ShowTurn(10.0);
				ReleaseButtons();
				ForgetHands();
				return;
			}
			if (train != scannedTrain || handles.Count == 0 && !scanFailedLogged || handles.Exists(c => !IsShown(c.Object)))
			{
				LetGoAll();
				Scan(train);
			}

			Vector3 forward = CarForward(train);
			foreach (CabHandle c in handles)
			{
				if (c.Holder < 0) c.Position = CurrentPosition(train, c);
			}

			for (int h = 0; h < 2; h++)
			{
				VrHandState s = input.Hand(h);
				if (s.PoseValid)
				{
					gripToWorld(s.Px, s.Py, s.Pz, s.Qx, s.Qy, s.Qz, s.Qw, out now[h].P, out now[h].X, out now[h].Y, out now[h].Z);
					VrHandState b = beforeKnown[h] ? before[h] : s;
					gripToWorld(b.Px, b.Py, b.Pz, b.Qx, b.Qy, b.Qz, b.Qw, out was[h].P, out was[h].X, out was[h].Y, out was[h].Z);
				}
				before[h] = s;
				beforeKnown[h] = s.PoseValid;
			}
			for (int h = 0; h < 2; h++)
			{
				Work(train, input, h, input.Hand(h), forward, playerScale, dt);
			}
			ShowTurn(dt);

			// Doors: X opens/closes the left side, A the right side (OpenBVE's door keys). Not with a conductor on the train,
			// you or the AI: the doors are theirs, from the panel (VrConductor, VrAiConductor).
			VrHandState leftHand = input.Hand(0), rightHand = input.Hand(1);
			bool ownDoors = !VrAiConductor.HasDoors && !VrConductor.Active;
			SetDoorButton(train, input, 0, OpenBveApi.Interface.Translations.Command.DoorsLeft, ownDoors && leftHand.PoseValid && leftHand.Primary && !leftHand.Secondary);
			SetDoorButton(train, input, 1, OpenBveApi.Interface.Translations.Command.DoorsRight, ownDoors && rightHand.PoseValid && rightHand.Primary && !(VrComfort.LeftHanded && rightHand.Secondary));
		}

		/// <summary>One hand's frame: takes a handle, moves it, lets it go. Its pose in the world, this frame's and the last
		/// one's, is in `now` and `was`. (The self-test plays made-up hands through it: no input.)</summary>
		private static void Work(TrainBase train, VrInput input, int h, VrHandState s, Vector3 forward, double playerScale, double dt)
		{
			if (!s.PoseValid)
			{
				// The hand is gone: the headset lost it (VrInput bridges a moment), or shows its own menu. It lets go, and a
				// fist that comes back closed takes hold again.
				Open(h, playerScale);
				gripWasDown[h] = pullUsed[h] = false;
				openFor[h] = pulledFor[h] = 0.0;
				under[h] = null;
				return;
			}
			bool down;
			if (!gripWasDown[h])
			{
				down = s.Grip > GripOn;
				openFor[h] = 0.0;
			}
			else if (s.Grip > GripOff)
			{
				down = true;
				openFor[h] = 0.0;
			}
			else
			{
				openFor[h] += dt;
				down = openFor[h] < LetGoDelay;
			}
			bool pressed = down && !gripWasDown[h];
			gripWasDown[h] = down;
			if (!down) under[h] = null;
			// where the thumb and finger meet: a reverser key is taken and turned there, not at the palm
			Vector3 p = now[h].P, hx = now[h].X, hy = now[h].Y, hz = now[h].Z;
			VrHands.KeyPinchAt(h, p, hx, hy, hz, playerScale, out Vector3 pinch, out _, out Vector3 fingers);
			if (s.Trigger > GripOn) pulledFor[h] += dt;
			else if (s.Trigger < GripOff) { pulledFor[h] = 0.0; pullUsed[h] = false; }
			if (holding[h] != null && (byTrigger[h] ? s.Trigger < GripOff : !down))
			{
				Open(h, playerScale);
				return;
			}
			if (pressed && !VrGrip.Busy(h))
			{
				CabHandle best = Nearest(p, pinch, playerScale, out string miss);
				// (the radio, left beside it, may be nearer; a reverser is measured from the fingertips)
				if (best != null && VrRadio.Nearer(h, p, hx, playerScale, best.Role == Role.Reverser ? KeyDistance(best, pinch) : (p - ModelToWorld(CurrentMatrix(best), best.GripLocal)).Norm())) best = null;
				if (best != null)
				{
					int other = best.Holder;
					if (other >= 0)
					{
						LetGo(other, false); // this hand takes over; the handle stays put
						if (best.Role != Role.Reverser) under[other] = best;
					}
					byTrigger[h] = false;
					Grab(h, best, HandPoint(best, p, pinch));
					if (best.Knob) TakeKnob(best, pinch, fingers);
					if (best.Role == Role.Reverser) ChooseKeyHold(best, h, playerScale, hx, hy, hz);
					input?.Vibrate(h, 0.25f, 0.02);
				}
				else if (miss != null)
				{
					Log("VR: " + (h == 0 ? "left" : "right") + " grip " + miss + ".");
				}
			}
			if (holding[h] != null)
			{
				pullUsed[h] = true;
			}
			else if (!pullUsed[h] && pulledFor[h] >= PinchWait)
			{
				// the index trigger pinches the reverser arrow
				pullUsed[h] = true;
				CabHandle knob = VrGrip.Busy(h) ? null : Pinched(p, pinch, playerScale);
				if (knob != null)
				{
					if (knob.Holder >= 0) LetGo(knob.Holder, false);
					byTrigger[h] = true;
					Grab(h, knob, pinch);
					TakeKnob(knob, pinch, fingers);
					ChooseKeyHold(knob, h, playerScale, hx, hy, hz);
					input?.Vibrate(h, 0.25f, 0.02);
				}
			}
			CabHandle held = holding[h];
			if (held == null)
			{
				return;
			}
			Matrix4D m = CurrentMatrix(held);
			Vector3 at = HandPoint(held, p, pinch);
			if ((at - ModelToWorld(m, held.Knob ? held.PinchLocal : held.GripLocal)).Norm() > ArmReach * playerScale)
			{
				Log("VR: the " + (h == 0 ? "left" : "right") + " hand is too far from the " + held.Name + " to hold it.");
				LetGo(h, true);
				return;
			}
			VrHands.KeyPinchAt(h, was[h].P, was[h].X, was[h].Y, was[h].Z, playerScale, out Vector3 pinchWas, out _, out _);
			Vector3 moved = at - HandPoint(held, was[h].P, pinchWas);
			if (!held.Free) TurnGrip(train, input, held, h, forward, moved, playerScale);
			double index = !held.Free ? held.Position : held.Motion == Motion.Push ? PushIndex(held, moved, forward) : held.Knob ? KnobIndex(held, m, was[h], now[h], moved, playerScale) : TurnIndex(held, train.Cars[train.DriverCar], moved);
			int target = held.Position;
			if (index > held.Position + 0.6) target = (int)Math.Floor(index + 0.4);
			else if (index < held.Position - 0.6) target = (int)Math.Ceiling(index - 0.4);
			target = Math.Max(0, Math.Min(held.Count - 1, target));
			if (target != held.Position)
			{
				held.Position = target;
				Apply(train, held, target);
				Log("VR: " + held.Name + " " + PositionName(train, held, target) + ".");
				bool hardStop = target == 0 || target == held.Count - 1 || held.Role == Role.Combined && target == NeutralIndex(train) ||
				                held.Role == Role.Reverser;
				input?.Vibrate(h, hardStop ? 0.75f : 0.35f, hardStop ? 0.04 : 0.015);
			}

			// The hand rides on the handle: overhand, palm down on it, the fist closed round its bar or arm.
			// Grip space: x = palm-out axis, z = the fist's axis (thumb towards -z); the left hand is the right
			// mirrored in x. OpenBVE's world is left-handed, so y = x cross z keeps the controllers' handedness.
			Overhand(held, m, h, forward, out Vector3 gx, out Vector3 gy, out Vector3 gz);
			if (held.Role == Role.Reverser)
			{
				// a separate reverser (the SMEE key) is pinched by its bow, as the door key is: thumb on top of the flat
				// key, the finger under it, the key running from the pinch to its pivot
				KeyHold(held, m, h, playerScale, out Vector3 kp, out Vector3 kx, out Vector3 ky, out Vector3 kz);
				VrHands.SetLock(h, kp, kx, ky, kz, PoseFor(held));
			}
			else
			{
				VrHands.SetLock(h, ModelToWorld(m, held.GripLocal), gx, gy, gz, PoseFor(held));
			}

			if (UsesStick(h) && input != null)
			{
				// The reverser sits on the master controller: flick this hand's stick forward or back.
				UpdateReverser(input, h, s.StickY);
			}
		}

		/// <summary>The hand turns the grip of a handle that has to be turned before it moves: the twist of the hand about the upright.</summary>
		private static void TurnGrip(TrainBase train, VrInput input, CabHandle c, int h, Vector3 forward, Vector3 moved, double scale)
		{
			Vector3 up = train.Cars[train.DriverCar].Up, side = Vector3.Cross(up, forward) * FarSide(c, CurrentMatrix(c));
			c.Turned = Math.Max(0.0, c.Turned + Twist(up, was[h], now[h]) * Vector3.Dot(up, Vector3.Cross(side, forward)) * 180.0 / Math.PI / c.Need);
			c.Pushed += Vector3.Dot(moved, forward);
			if (c.Turned >= 1.0)
			{
				c.Turned = 1.0;
				input?.Vibrate(h, 0.75f, 0.03);
				if (!clackLoaded)
				{
					clackLoaded = true;
					clack = VrCabButtons.ClickSound("ButtonPress.wav");
				}
				if (clack != null) Program.Sounds?.PlaySound(clack, 0.7, 0.6, VrWalk.ToCar(train.Cars[train.DriverCar], ModelToWorld(CurrentMatrix(c), c.GripLocal)), train.Cars[train.DriverCar], false);
				Log("VR: " + (h == 0 ? "left" : "right") + " hand has turned the " + c.Name + " to face the window: it moves now.");
			}
			else if (!c.Told && Math.Abs(c.Pushed) > 0.06 * scale && c.Turned < 0.7)
			{
				c.Told = true;
				VrCabControls.Refused(input, h, "Turn the handle to the " + (FarSide(c, CurrentMatrix(c)) > 0.0 ? "left" : "right") + " first,\nthen push or pull it.");
			}
		}

		private static OpenBveApi.Sounds.SoundHandle clack;
		private static bool clackLoaded;

		/// <summary>The grip as it's drawn follows the hand, and lies back when nobody has it.</summary>
		private static void ShowTurn(double dt)
		{
			foreach (CabHandle c in handles)
			{
				if (!c.Turns) continue;
				if (c.Holder < 0) c.Turned = 0.0;
				double most = dt / (c.Holder < 0 ? 0.18 : 0.06);
				c.Shown += Math.Max(-most, Math.Min(most, c.Turned - c.Shown));
				VrVariables.State[TurnControl] = c.Shown;
			}
		}

		/// <summary>The grip's axes with the palm down on the handle.</summary>
		private static void Overhand(CabHandle c, Matrix4D m, int h, Vector3 forward, out Vector3 gx, out Vector3 gy, out Vector3 gz)
		{
			if (c.Turns)
			{
				Facing(c, m, h, forward, c.Lie * (1.0 - c.Shown), out gx, out gy, out gz);
				return;
			}
			Vector3 up = Vector3.Normalize(DirectionToWorld(m, new Vector3(0, 1, 0)));
			Vector3 bar = Vector3.Normalize(DirectionToWorld(m, c.BarLocal));
			if (c.LieAxis >= 0)
			{
				// (its grip is across, or on its way there: HoldAcross)
				bar = Vector3.Cross(TrainManager.PlayerTrain.Cars[TrainManager.PlayerTrain.DriverCar].Up, forward);
				up = Vector3.Normalize(up - bar * Vector3.Dot(up, bar));
			}
			gx = h == 1 ? up : -up;
			gz = h == 1 ? bar : -bar;
			gy = Vector3.Cross(gx, gz);
			// a bar that runs fore and aft (the R160A's, DESIGN §17.58): the arm comes from the driver's side of it
			bool along = Math.Abs(Vector3.Dot(bar, forward)) > 0.7;
			if (Vector3.Dot(gy, along ? Vector3.Cross(up, forward) * FarSide(c, m) : forward) > 0)
			{
				// fingers (-y) over the far side of the bar, away from the driver
				gz = -gz;
				gy = -gy;
			}
			if (along)
			{
				// and from behind too, as far as a wrist lets it
				Vector3 ahead = Vector3.Normalize(forward - up * Vector3.Dot(forward, up));
				gy = Vector3.Normalize(gy - gx * Vector3.Dot(gy, gx) - ahead * 0.6);
				gz = Vector3.Cross(gy, gx);
			}
		}

		/// <summary>The grip's axes with the palm down and the fingers this many degrees off the front window, towards the far side.</summary>
		private static void Facing(CabHandle c, Matrix4D m, int h, Vector3 forward, double degrees, out Vector3 gx, out Vector3 gy, out Vector3 gz)
		{
			TrainBase train = TrainManager.PlayerTrain;
			Vector3 up = train.Cars[train.DriverCar].Up, side = Vector3.Cross(up, forward) * FarSide(c, m);
			double a = degrees * Math.PI / 180.0;
			gx = h == 1 ? up : -up;
			gy = -(forward * Math.Cos(a) + side * Math.Sin(a));
			gz = Vector3.Cross(gy, gx);
		}

		/// <summary>Which side of a handle is away from the driver's seat: 1 its right (the handle is on the driver's right), -1 its left.</summary>
		private static double FarSide(CabHandle c, Matrix4D m)
		{
			TrainBase train = TrainManager.PlayerTrain;
			if (train == null || train.DriverCar < 0 || train.DriverCar >= train.Cars.Length) return 1.0;
			CarBase car = train.Cars[train.DriverCar];
			return VrWalk.ToCar(car, ModelToWorld(m, c.GripLocal)).X >= car.Driver.X ? 1.0 : -1.0;
		}

		/// <summary>Self-test: where a handle stands in each of its positions (a push lever's angles aren't kept). Null: it can't be told.</summary>
		private static Matrix4D[] Stands(TrainBase train, CabHandle c)
		{
			double[] kept = c.Angle;
			if (kept == null && !SampleAngles(train, c)) { c.Angle = null; return null; }
			SplitMatrix(c, out Matrix4D before, out Matrix4D after);
			Matrix4D[] all = Array.ConvertAll(c.Angle, a => before * RotationMatrix(c.Object, c.Axis, a) * after);
			c.Angle = kept;
			return all;
		}

		/// <summary>Self-test: in every position of a push lever, a hand on it faces the front window (on a bar that runs fore and
		/// aft its arm is on the driver's side), and is a real hand, not a mirrored one. Returns the failures.</summary>
		internal static int HandsTest(TrainBase train, Action<string> log)
		{
			int failures = 0;
			Vector3 forward = CarForward(train), seat = VrWalk.FromCar(train.Cars[train.DriverCar], train.Cars[train.DriverCar].Driver);
			foreach (CabHandle c in handles)
			{
				if (c.Motion != Motion.Push) continue;
				if (c.Turns) { failures += FacingTest(train, c, forward, log); continue; }
				int start = CurrentPosition(train, c);
				bool lies = false;
				if (c.LieAxis >= 0)
				{
					// (in emergency, where it lies back when nobody has it)
					Apply(train, c, 0);
					PoseCab(train);
					lies = Math.Abs(Vector3.Dot(Vector3.Normalize(DirectionToWorld(CurrentMatrix(c), c.BarLocal)), forward)) > 0.7;
				}
				HoldAcross(c, true);
				PoseCab(train);
				Matrix4D[] stands = Stands(train, c);
				HoldAcross(c, false);
				if (c.LieAxis >= 0)
				{
					Apply(train, c, start);
					PoseCab(train);
				}
				if (stands == null) { failures++; log("FAIL the " + c.Name + " stands somewhere in each of its positions."); continue; }
				double least = double.MaxValue, turned = 0.0;
				for (int h = 0; h < 2; h++)
				{
					Vector3 first = Vector3.Zero;
					for (int i = 0; i < c.Count; i++)
					{
						Matrix4D m = stands[i];
						Overhand(c, m, h, forward, out Vector3 x, out Vector3 y, out Vector3 z);
						Vector3 to = seat - ModelToWorld(m, c.GripLocal);
						to.Y = 0.0;
						bool along = Math.Abs(Vector3.Dot(Vector3.Normalize(DirectionToWorld(m, c.BarLocal)), forward)) > 0.7;
						least = Math.Min(least, along ? Vector3.Dot(y, Vector3.Normalize(to)) : -Vector3.Dot(y, forward));
						if ((Vector3.Cross(x, z) - y).Norm() > 1e-3 || Math.Abs(y.Norm() - 1.0) > 1e-3) least = -1.0;
						if (i == 0) first = y;
						turned = Math.Max(turned, Math.Acos(Math.Max(-1.0, Math.Min(1.0, Vector3.Dot(first, y)))));
					}
				}
				bool ok = least > (c.BarLocal.Z > 0.5 ? 0.3 : 0.8) && turned < 1.4; // (it tilts with the lever: 26 degrees on the R142)
				if (!ok) failures++;
				log((ok ? "ok   " : "FAIL ") + string.Format(CultureInfo.InvariantCulture, "a hand on the {0} " + (c.BarLocal.Z > 0.5 ? "reaches it from the driver's side" : "faces the front window") + " in all {1} positions ({2:0} degrees off at the most, tilting {3:0} with it)" + (lies ? "; let go in emergency, its grip lies back." : "."),
					c.Name, c.Count, Math.Acos(Math.Max(-1.0, Math.Min(1.0, least))) * 180.0 / Math.PI, turned * 180.0 / Math.PI));
			}
			return failures;
		}

		/// <summary>Self-test: a handle that has to be turned: lying, it runs fore and aft; turned, it stands across in every position and
		/// both hands on it face the front window, palm down.</summary>
		private static int FacingTest(TrainBase train, CabHandle c, Vector3 forward, Action<string> log)
		{
			Vector3 up = train.Cars[train.DriverCar].Up;
			double lies = 0.0, across = 0.0, off = 0.0;
			bool real = true;
			double Off(Vector3 a, Vector3 b) => Math.Acos(Math.Max(-1.0, Math.Min(1.0, Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b))))) * 180.0 / Math.PI;
			for (int turned = 0; turned <= 1; turned++)
			{
				PoseTurn(train, c, turned);
				Matrix4D[] stands = Stands(train, c);
				if (stands == null) { log("FAIL the " + c.Name + " stands somewhere in each of its positions."); return 1; }
				foreach (Matrix4D m in stands)
				{
					Vector3 bar = DirectionToWorld(m, c.BarLocal), near = Vector3.Cross(up, forward) * -FarSide(c, m); // (its front end comes round to the driver)
					bar -= up * Vector3.Dot(bar, up);
					if (turned == 0) { lies = Math.Max(lies, Off(bar, forward)); continue; }
					across = Math.Max(across, Off(bar, near));
					for (int h = 0; h < 2; h++)
					{
						Overhand(c, m, h, forward, out Vector3 x, out Vector3 y, out Vector3 z);
						off = Math.Max(off, Math.Max(Off(-y, forward), Off(h == 1 ? x : -x, up)));
						real &= (Vector3.Cross(x, z) - y).Norm() < 1e-3;
					}
				}
			}
			PoseTurn(train, c, 0.0);
			bool ok = lies < 3.0 && across < 3.0 && off < 3.0 && real;
			log((ok ? "ok   " : "FAIL ") + string.Format(CultureInfo.InvariantCulture, "the {0} lies fore and aft until it's turned; turned, it stands across and both hands on it face the front window in all {1} positions ({2:0}, {3:0} and {4:0} degrees off).",
				c.Name, c.Count, lies, across, off));
			return ok ? 0 : 1;
		}

		/// <summary>Self-test: the grip drawn turned this far, 0 to 1.</summary>
		private static void PoseTurn(TrainBase train, CabHandle c, double turned)
		{
			if (!c.Turns) return;
			c.Turned = c.Shown = turned;
			c.Lie = LieUsual;
			VrVariables.State[TurnControl] = turned;
			PoseCab(train);
		}

		/// <summary>Self-test: a made-up hand that has hold of a handle turns it to face the window, if it's one that has to be.</summary>
		private static void TurnFirst(CabHandle c, VrHandState[] hand, int h, Action frame)
		{
			if (c.Free) return;
			for (int i = 1; i <= 16; i++)
			{
				Facing(c, CurrentMatrix(c), h, CarForward(TrainManager.PlayerTrain), LieUsual - 4.0 * i, out Vector3 x, out Vector3 y, out Vector3 z);
				VrStress.Into(ref hand[h], VrRenderer.FromPlay(new Vector3(hand[h].Px, hand[h].Py, hand[h].Pz)), x, y, z);
				frame();
			}
		}

		// ---- for the stress test (VrStress) ----

		internal static int HandleCount => handles.Count;

		/// <summary>This hand is on a handle that it has to turn before it moves.</summary>
		internal static bool ToTurn(int h) => holding[h] != null && !holding[h].Free;

		/// <summary>How a hand on handle i is turned once it has turned it: a little past the window, as a wrist would.</summary>
		internal static void TurnedAt(int i, int h, out Vector3 x, out Vector3 y, out Vector3 z) =>
			Facing(handles[i], CurrentMatrix(handles[i]), h, CarForward(TrainManager.PlayerTrain), -12.0, out x, out y, out z);

		/// <summary>The grip pose (world) of a hand that takes handle i.</summary>
		internal static bool HoldAt(int i, int h, double scale, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z, out bool pinched, out string name)
		{
			p = x = y = z = Vector3.Zero;
			pinched = false;
			name = "";
			TrainBase train = TrainManager.PlayerTrain;
			if (i < 0 || i >= handles.Count || train == null) return false;
			CabHandle c = handles[i];
			Matrix4D m = CurrentMatrix(c);
			name = c.Name;
			pinched = c.Role == Role.Reverser;
			if (pinched)
			{
				if (c.Knob && c.FingersLocal.NormSquared() < 0.5) c.FingersLocal = -VrReverser.Arrow.Normal;
				KeyHold(c, m, h, scale, out p, out x, out y, out z);
				return true;
			}
			p = ModelToWorld(m, c.GripLocal);
			Overhand(c, m, h, CarForward(train), out x, out y, out z);
			return true;
		}

		// ---- the newer trains' reverser arrow ----

		/// <summary>The arrow, if a pull of the trigger here pinches it (null: not near it, or the hand is on another handle).</summary>
		private static CabHandle Pinched(Vector3 palm, Vector3 pinch, double scale)
		{
			CabHandle knob = handles.Find(c => c.Knob);
			double far = knob == null ? double.MaxValue : KeyDistance(knob, pinch);
			if (far > KnobReach * scale) return null;
			return handles.Exists(c =>
			{
				if (c.Knob) return false;
				double off = (palm - ModelToWorld(CurrentMatrix(c), c.GripLocal)).Norm();
				return off < KnobPalm * scale && far > KnobOn * off;
			}) ? null : knob;
		}

		/// <summary>The hand closes on the arrow: from here it's how far the hand twists or moves that counts.</summary>
		private static void TakeKnob(CabHandle c, Vector3 pinch, Vector3 fingers)
		{
			Matrix4D m = CurrentMatrix(c);
			c.Travel = c.Position;
			c.SlideSense = Vector3.Dot(pinch - ModelToWorld(m, Vector3.Zero), DirectionToWorld(m, c.GripLocal)) < -0.010 * c.GripLocal.Norm() ? -1.0 : 1.0;
			// the drawn fingers point down at the console, leaning the way the real ones do (up to 50 degrees)
			Vector3 into = -VrReverser.Arrow.Normal;
			Vector3 lean = new Vector3(Vector3.Dot(fingers, DirectionToWorld(m, new Vector3(1, 0, 0))), Vector3.Dot(fingers, DirectionToWorld(m, new Vector3(0, 1, 0))), Vector3.Dot(fingers, DirectionToWorld(m, new Vector3(0, 0, 1))));
			lean -= into * Vector3.Dot(lean, into) + c.BarLocal * Vector3.Dot(lean, c.BarLocal);
			double most = Math.Sin(50.0 * Math.PI / 180.0), size = lean.Norm();
			if (size > most) lean *= most / size;
			c.FingersLocal = into * Math.Sqrt(1.0 - lean.NormSquared()) + lean;
		}

		/// <summary>The position the hand has turned the arrow to: the twist of the hand about its axis, and how far the pinch
		/// went round.</summary>
		private static double KnobIndex(CabHandle c, Matrix4D m, Pose from, Pose to, Vector3 moved, double scale)
		{
			// turning about this, the same way round as the cab's animation: forward is positive
			Vector3 axis = Vector3.Normalize(DirectionToWorld(m, c.Object.RotateYDirection));
			double twist = Twist(axis, from, to);
			Vector3 round = Vector3.Normalize(Vector3.Cross(axis, DirectionToWorld(m, c.GripLocal)));
			double slide = Vector3.Dot(moved, round) * c.SlideSense;
			c.Travel = Math.Max(0.0, Math.Min(c.Count - 1, c.Travel + twist / KnobTwist + slide / (KnobSlide * scale)));
			return c.Travel;
		}

		/// <summary>How far a hand turned about this axis between two poses (radians).</summary>
		private static double Twist(Vector3 axis, Pose from, Pose to)
		{
			double sin = 0.0, cos = 0.0;
			void Add(Vector3 v, Vector3 w)
			{
				Vector3 a = v - axis * Vector3.Dot(v, axis), b = w - axis * Vector3.Dot(w, axis);
				cos += Vector3.Dot(a, b);
				sin += Vector3.Dot(axis, Vector3.Cross(a, b));
			}
			Add(from.X, to.X); Add(from.Y, to.Y); Add(from.Z, to.Z);
			return Math.Atan2(sin, cos);
		}

		/// <summary>The handle a grip here takes: a reverser key when the pinch is on it (anywhere along it), else the nearest
		/// grip within reach of the palm. When none, what was nearest and how far, for the log (null if nothing was near).</summary>
		private static CabHandle Nearest(Vector3 palm, Vector3 pinch, double scale, out string miss)
		{
			miss = null;
			foreach (CabHandle c in handles)
			{
				if (c.Role == Role.Reverser && !c.Knob && KeyDistance(c, pinch) < KeyReach * scale) return c;
			}
			CabHandle best = null, near = null;
			double bestDistance = GrabReach * scale, nearDistance = 0, nearReach = 0, nearExcess = double.MaxValue;
			foreach (CabHandle c in handles)
			{
				if (c.Knob) continue; // the arrow: only when the palm is on no other handle
				double d = (palm - ModelToWorld(CurrentMatrix(c), c.GripLocal)).Norm();
				if (d < bestDistance)
				{
					bestDistance = d;
					best = c;
				}
				// for the log: the handle the hand came nearest to taking (a key measured from the pinch)
				bool key = c.Role == Role.Reverser;
				double dm = key ? KeyDistance(c, pinch) : d, reach = (key ? KeyReach : GrabReach) * scale;
				if (dm - reach < nearExcess)
				{
					nearExcess = dm - reach;
					near = c;
					nearDistance = dm;
					nearReach = reach;
				}
			}
			if (best == null) best = Pinched(palm, pinch, scale);
			if (best == null && near != null && nearExcess < 0.25 * scale)
			{
				miss = string.Format(CultureInfo.InvariantCulture, "missed: the {0} was {1:0.000} m away (takes {2:0.000} m)",
					near.Role == Role.Reverser ? "reverser key (from the pinch)" : near.Name, nearDistance, nearReach);
			}
			return best;
		}

		/// <summary>A reverser key: from the pinch point to the nearest point of the key, its pivot to its bow.</summary>
		private static double KeyDistance(CabHandle c, Vector3 pinch)
		{
			Matrix4D m = CurrentMatrix(c);
			Vector3 a = ModelToWorld(m, c.TailLocal), b = ModelToWorld(m, c.GripLocal); // (a key's tail is its pivot, 0)
			Vector3 ab = b - a;
			double t = ab.NormSquared() > 1e-12 ? Math.Max(0.0, Math.Min(1.0, Vector3.Dot(pinch - a, ab) / ab.NormSquared())) : 0.0;
			return (pinch - (a + t * ab)).Norm();
		}

		/// <summary>The point of the hand that works this handle: the pinch for a reverser key, else the palm.</summary>
		private static Vector3 HandPoint(CabHandle c, Vector3 palm, Vector3 pinch) => c.Role == Role.Reverser ? pinch : palm;

		/// <summary>The grip pose that pinches a reverser key by its bow, the way chosen at the grab.</summary>
		private static void KeyHold(CabHandle c, Matrix4D m, int h, double scale, out Vector3 p, out Vector3 gx, out Vector3 gy, out Vector3 gz)
		{
			KeyHold(c, m, h, scale, c.KeyAcross, c.KeyAlong, out p, out gx, out gy, out gz);
		}

		private static void KeyHold(CabHandle c, Matrix4D m, int h, double scale, double across, double along, out Vector3 p, out Vector3 gx, out Vector3 gy, out Vector3 gz)
		{
			if (c.Knob)
			{
				// the arrow, pinched across: thumb one side, finger the other
				VrHands.GripForKeyPinch(h, ModelToWorld(m, c.PinchLocal), Vector3.Normalize(DirectionToWorld(m, c.BarLocal)) * across, DirectionToWorld(m, c.FingersLocal), scale, out p, out gx, out gy, out gz);
				return;
			}
			Vector3 up = Vector3.Normalize(DirectionToWorld(m, new Vector3(0, 1, 0)));
			Vector3 toPivot = -Vector3.Normalize(DirectionToWorld(m, c.BarLocal));
			VrHands.GripForKeyPinch(h, ModelToWorld(m, c.GripLocal), up * across, toPivot * along, scale, out p, out gx, out gy, out gz);
		}

		/// <summary>Of the four ways to pinch a reverser key (thumb on top or underneath; the hand past the bow or over the
		/// key), the one nearest how the real hand is turned as it takes it, as the door key does (DESIGN §17.24).</summary>
		private static void ChooseKeyHold(CabHandle c, int h, double scale, Vector3 hx, Vector3 hy, Vector3 hz)
		{
			Matrix4D m = CurrentMatrix(c);
			double best = double.MinValue;
			foreach (double across in new[] { 1.0, -1.0 })
			{
				foreach (double along in c.Knob ? new[] { 1.0 } : new[] { 1.0, -1.0 })
				{
					KeyHold(c, m, h, scale, across, along, out _, out Vector3 cx, out Vector3 cy, out Vector3 cz);
					double match = Vector3.Dot(cx, hx) + Vector3.Dot(cy, hy) + Vector3.Dot(cz, hz);
					if (match > best)
					{
						best = match;
						c.KeyAcross = across;
						c.KeyAlong = along;
					}
				}
			}
			if (!c.Knob) Log("VR: the hand pinches the reverser key with the thumb " + (c.KeyAcross > 0 ? "on top" : "underneath") + ", " + (c.KeyAlong > 0 ? "past the key's end" : "over the key") + ".");
		}

		// ---- moving a held handle ----

		/// <summary>Push lever: how far forward or back the hand itself has moved (metres, the world as the hand sees it).</summary>
		private static double PushIndex(CabHandle c, Vector3 moved, Vector3 forward)
		{
			c.Travel = Math.Max(0.0, Math.Min((c.Count - 1) * NotchSpacing, c.Travel + c.Direction * Vector3.Dot(moved, forward)));
			return c.Travel / NotchSpacing;
		}

		/// <summary>Turn handle: the hand's own swing about the handle's axis, matched against the sampled position angles.
		/// The hand's place is kept in the car's frame and moved only by the hand, so a view that jumps, or a handle that
		/// drops when the reverser moves (the R32's and R62a's master controller), isn't a swing (DESIGN §17.44).</summary>
		private static double TurnIndex(CabHandle c, global::TrainManager.Car.CarBase car, Vector3 moved)
		{
			Vector3 from = VrWalk.FromCar(car, c.InCar), to = from + moved;
			double d = HandAngle(c, to) - HandAngle(c, from);
			while (d > Math.PI) d -= 2 * Math.PI;
			while (d < -Math.PI) d += 2 * Math.PI;
			c.InCar = VrWalk.ToCar(car, to);
			c.Travel += d;
			// The sampled angles run one way; find where the swung angle falls between them.
			double[] s = c.WorldAngle;
			bool rising = s[s.Length - 1] >= s[0];
			double v = rising ? c.Travel : -c.Travel;
			double lo = rising ? s[0] : -s[0], hi = rising ? s[s.Length - 1] : -s[s.Length - 1];
			v = Math.Max(lo, Math.Min(hi, v));
			c.Travel = rising ? v : -v;
			for (int i = 0; i < s.Length - 1; i++)
			{
				double a0 = rising ? s[i] : -s[i], a1 = rising ? s[i + 1] : -s[i + 1];
				if (v <= a1 || i == s.Length - 2)
				{
					return a1 > a0 ? i + Math.Max(0.0, Math.Min(1.0, (v - a0) / (a1 - a0))) : i;
				}
			}
			return 0;
		}

		/// <summary>The hand's angle about a turn handle's axis, in the frame the sampled angles use.</summary>
		private static double HandAngle(CabHandle c, Vector3 hand)
		{
			TurnFrame(c, out Vector3 centre, out Vector3 axis, out Vector3 b1);
			Vector3 v = hand - centre;
			Vector3 b2 = Vector3.Cross(axis, b1);
			return Math.Atan2(Vector3.Dot(v, b2), Vector3.Dot(v, b1));
		}

		private static void Grab(int h, CabHandle c, Vector3 hand)
		{
			holding[h] = c;
			c.Holder = h;
			HoldAcross(c, true);
			under[h] = null;
			was[h] = now[h]; // it counts from here
			if (!c.Free)
			{
				// how far the hand points away from the window: a hand laid along the grip turns till it faces it, one that faces it
				// already turns it a little further
				TrainBase own = TrainManager.PlayerTrain;
				Vector3 ahead = CarForward(own), side = Vector3.Cross(own.Cars[own.DriverCar].Up, ahead) * FarSide(c, CurrentMatrix(c));
				double off = Math.Atan2(-Vector3.Dot(now[h].Y, side), -Vector3.Dot(now[h].Y, ahead)) * 180.0 / Math.PI;
				c.Need = Math.Max(TurnLeast, Math.Min(TurnMost, off - 5.0));
				c.Lie = Math.Max(LieLeast, Math.Min(TurnMost, off));
				c.Turned = c.Pushed = 0.0;
				c.Told = false;
			}
			if (c.Motion == Motion.Push)
			{
				c.Travel = c.Position * NotchSpacing;
			}
			else
			{
				SampleWorldAngles(c);
				TrainBase train = TrainManager.PlayerTrain;
				c.InCar = VrWalk.ToCar(train.Cars[train.DriverCar], hand);
				c.Travel = c.WorldAngle[c.Position];
			}
			Log("VR: " + (h == 0 ? "left" : "right") + " hand on the " + c.Name + " at " + PositionName(TrainManager.PlayerTrain, c, c.Position) + ".");
		}

		/// <summary>The hand opens, or is gone. The other hand, if it still has its fist round the same handle, has it back;
		/// else the handle is let go, and springs back if it's one that does (DESIGN §17.44).</summary>
		private static void Open(int h, double scale)
		{
			CabHandle c = holding[h];
			int o = 1 - h;
			if (c != null && under[o] == c && holding[o] == null && gripWasDown[o] && !VrGrip.Busy(o) &&
			    (now[o].P - ModelToWorld(CurrentMatrix(c), c.GripLocal)).Norm() < (GrabReach + 0.06) * scale)
			{
				LetGo(h, false);
				byTrigger[o] = false;
				Grab(o, c, now[o].P);
				return;
			}
			LetGo(h, true);
		}

		/// <summary>In a hand the grip stays across, whatever notch it's in: a cab that turns it fore and aft in emergency does so once
		/// it's let go. (It twisted the hand on it round to the side; DESIGN §17.58.)</summary>
		private static void HoldAcross(CabHandle c, bool held)
		{
			if (c.LieAxis < 0) return;
			AnimationScript f = held ? new FunctionScript(Program.CurrentHost, "0", true) : c.LieFunction;
			if (c.LieAxis == 0) c.Object.RotateXFunction = f;
			else if (c.LieAxis == 1) c.Object.RotateYFunction = f;
			else c.Object.RotateZFunction = f;
		}

		private static void LetGo(int h, bool letGo)
		{
			CabHandle c = holding[h];
			if (c == null)
			{
				return;
			}
			holding[h] = null;
			c.Holder = -1;
			HoldAcross(c, false);
			if (reverserFlick[h] != 0)
			{
				reverserFlick[h] = 0;
				VrCabControls.Set(OpenBveApi.Interface.Translations.Command.ReverserForward, false);
				VrCabControls.Set(OpenBveApi.Interface.Translations.Command.ReverserBackward, false);
			}
			TrainBase train = TrainManager.PlayerTrain;
			string what = "";
			// where the train has it now: the keyboard may have braked since the hand last moved it (played on without the
			// headset), and springing back from the power it was left at let that brake go
			if (letGo && train != null) c.Position = CurrentPosition(train, c);
			if (letGo && ReturnToNeutral && train != null && train.AI == null && c.Role == Role.Combined && c.Position > NeutralIndex(train))
			{
				c.Position = NeutralIndex(train);
				Apply(train, c, c.Position);
				what = " (back to coast)";
			}
			else if (letGo && ReturnToNeutral && train != null && train.AI == null && c.Role == Role.Power && c.Position > 0)
			{
				// SMEE master controller: the deadman is built into it, and letting go from P1-P3 springs it back to off (D20).
				c.Position = 0;
				Apply(train, c, 0);
				what = " (deadman: back to off)";
			}
			Log("VR: " + (h == 0 ? "left" : "right") + " hand off the " + c.Name + " at " + PositionName(train, c, c.Position) + what + ".");
		}

		/// <summary>This hand is on a handle (so a cord or window can't take it too).</summary>
		internal static bool Holds(int hand) => hand >= 0 && hand < 2 && holding[hand] != null;
		/// <summary>How the hand closes on it: a separate reverser (the SMEE key) is pinched, everything else gripped.</summary>
		private static double[] PoseFor(CabHandle c) => c.Role == Role.Reverser ? VrHands.KeyPinch : VrHands.Fist;

		private static void LetGoAll()
		{
			LetGo(0, false);
			LetGo(1, false);
			under[0] = under[1] = null;
		}

		// ---- reverser stick and doors ----
		private static readonly int[] reverserFlick = new int[2];   // +1 forward held, -1 back held, 0 stick centred
		private static readonly bool[] doorHeld = new bool[2];

		private static void UpdateReverser(VrInput input, int h, float stickY)
		{
			int flick = reverserFlick[h];
			if (stickY > 0.7f) flick = 1;
			else if (stickY < -0.7f) flick = -1;
			else if (Math.Abs(stickY) < 0.3f) flick = 0;
			if (flick == reverserFlick[h])
			{
				return;
			}
			reverserFlick[h] = flick;
			VrCabControls.Set(OpenBveApi.Interface.Translations.Command.ReverserForward, flick == 1);
			VrCabControls.Set(OpenBveApi.Interface.Translations.Command.ReverserBackward, flick == -1);
			if (flick != 0)
			{
				input.Vibrate(h, 0.5f, 0.03);
				TrainBase t = TrainManager.PlayerTrain;
				Log("VR: reverser " + (flick > 0 ? "forward" : "back") + " (was " + (t == null ? "?" : t.Handles.Reverser.Driver.ToString(CultureInfo.InvariantCulture)) + ").");
			}
		}

		private static void SetDoorButton(TrainBase train, VrInput input, int h, OpenBveApi.Interface.Translations.Command command, bool down)
		{
			if (down == doorHeld[h])
			{
				return;
			}
			doorHeld[h] = down;
			if (down && !VrDoorPanel.ByButton(train, h, out string why))
			{
				VrCabControls.Refused(input, h, why);
				return;
			}
			VrCabControls.Set(command, down);
			if (down)
			{
				input.Vibrate(h, 0.3f, 0.02);
				Log("VR: " + (h == 0 ? "left" : "right") + " door button.");
			}
		}

		private static void ReleaseButtons()
		{
			reverserFlick[0] = reverserFlick[1] = 0;
			doorHeld[0] = doorHeld[1] = false;
			VrCabControls.ReleaseAll();
		}

		// ---- positions ----
		// combined: 0 = emergency, brake notches from full service down, [hold,] neutral, power notches
		// power:    0 = off ... full power
		// brake:    0 = release ... full service, then emergency (air brake: release, lap, service, emergency)
		// reverser: 0 = reverse, 1 = neutral, 2 = forward

		// (the notches the driver has: some trains have more, for the safety systems alone)
		private static int BrakeNotches(TrainBase t) => t.Handles.Brake.MaximumDriverNotch;
		private static int HoldSlots(TrainBase t) => t.Handles.HasHoldBrake ? 1 : 0;
		private static int NeutralIndex(TrainBase t) => 1 + BrakeNotches(t) + HoldSlots(t);

		private static int PositionCount(TrainBase t, Role r)
		{
			switch (r)
			{
				case Role.Combined: return NeutralIndex(t) + 1 + t.Handles.Power.MaximumDriverNotch;
				case Role.Power: return t.Handles.Power.MaximumDriverNotch + 1;
				case Role.Brake: return (t.Handles.Brake is AirBrakeHandle ? 3 : BrakeNotches(t) + 1) + 1;
				default: return 3;
			}
		}

		private static int CurrentPosition(TrainBase t, CabHandle c)
		{
			CabHandles hd = t.Handles;
			switch (c.Role)
			{
				case Role.Combined:
					if (hd.EmergencyBrake.Driver) return 0;
					if (hd.Brake.Driver > 0) return 1 + BrakeNotches(t) - hd.Brake.Driver;
					if (hd.HasHoldBrake && hd.HoldBrake.Driver) return NeutralIndex(t) - 1;
					return NeutralIndex(t) + hd.Power.Driver;
				case Role.Power:
					return hd.Power.Driver;
				case Role.Brake:
					return hd.EmergencyBrake.Driver ? c.Count - 1 : Math.Min(c.Count - 2, hd.Brake.Driver);
				default:
					return Math.Max(0, Math.Min(2, hd.Reverser.Driver + 1));
			}
		}

		private static string PositionName(TrainBase t, CabHandle c, int i)
		{
			if (t == null) return "?";
			switch (c.Role)
			{
				case Role.Combined:
					int n = NeutralIndex(t);
					if (i == 0) return "emergency";
					if (i == n) return "coast";
					if (i > n) return "P" + (i - n);
					if (t.Handles.HasHoldBrake && i == n - 1) return "hold";
					return "B" + (1 + BrakeNotches(t) - i);
				case Role.Power:
					return i == 0 ? "off" : "P" + i;
				case Role.Brake:
					if (i == c.Count - 1) return "emergency";
					if (t.Handles.Brake is AirBrakeHandle) return i == 0 ? "release" : i == 1 ? "lap" : "service";
					return i == 0 ? "release" : "B" + i;
				default:
					return i == 0 ? "reverse" : i == 1 ? "neutral" : "forward";
			}
		}

		/// <summary>Sets the train's handle the way OpenBVE's own controls do.</summary>
		private static void Apply(TrainBase t, CabHandle c, int i)
		{
			if (t.AI != null)
			{
				return; // the AI driver has the handles
			}
			CabHandles hd = t.Handles;
			switch (c.Role)
			{
				case Role.Combined:
					int n = NeutralIndex(t);
					if (i == 0)
					{
						hd.Power.ApplyState(0, false);
						hd.EmergencyBrake.Apply();
						return;
					}
					hd.EmergencyBrake.Release();
					hd.Brake.ApplyState(i < n - HoldSlots(t) ? 1 + BrakeNotches(t) - i : 0, false);
					hd.Power.ApplyState(i > n ? i - n : 0, false);
					if (hd.HasHoldBrake)
					{
						hd.HoldBrake.ApplyState(i == n - 1);
					}
					return;
				case Role.Power:
					hd.Power.ApplyState(i, false);
					return;
				case Role.Brake:
					if (i == c.Count - 1)
					{
						hd.EmergencyBrake.Apply();
						return;
					}
					hd.EmergencyBrake.Release();
					if (hd.Brake is AirBrakeHandle)
					{
						hd.Brake.ApplyState((AirBrakeHandleState)i);
					}
					else
					{
						hd.Brake.ApplyState(i, false);
					}
					return;
				default:
					hd.Reverser.ApplyState(i - 1, false);
					return;
			}
		}

		/// <summary>Puts the train's handle state at a position for a moment, only to sample the cab animation.</summary>
		private static void FakePosition(TrainBase t, CabHandle c, int i)
		{
			CabHandles hd = t.Handles;
			switch (c.Role)
			{
				case Role.Combined:
					int n = NeutralIndex(t);
					hd.EmergencyBrake.Driver = i == 0;
					hd.Brake.Driver = i > 0 && i < n - HoldSlots(t) ? 1 + BrakeNotches(t) - i : 0;
					hd.Power.Driver = i > n ? i - n : 0;
					if (hd.HasHoldBrake && hd.HoldBrake != null) hd.HoldBrake.Driver = i == n - 1;
					return;
				case Role.Power:
					hd.Power.Driver = i;
					return;
				case Role.Brake:
					hd.EmergencyBrake.Driver = i == c.Count - 1;
					hd.Brake.Driver = Math.Min(i, c.Count - 2);
					return;
				default:
					hd.Reverser.Driver = i - 1;
					return;
			}
		}

		// ---- self-test (desktop, /vrselftest=1) ----

		/// <summary>Scans the cab and checks every handle without a headset: each position sent and read back, and the
		/// hand geometry (a hand at the grip of position i must read as position i). Returns the number of failures.</summary>
		internal static int SelfTest(Action<string> log)
		{
			int failures = 0;
			TrainBase train = TrainManager.PlayerTrain;
			if (train == null)
			{
				log("no train");
				return 1;
			}
			LetGoAll();
			scanFailedLogged = false;
			Scan(train);
			log(handles.Count + " handle(s) found on a " + train.Handles.HandleType + " train.");
			bool drives = handles.Exists(c => c.Role == Role.Combined) || handles.Exists(c => c.Role == Role.Power) && handles.Exists(c => c.Role == Role.Brake);
			if (VrCabKit.Source != null)
			{
				if (!drives) failures++;
				log((drives ? "ok   " : "FAIL ") + "a hand can take what drives this train (" + string.Join(", ", handles.ConvertAll(c => c.Name)) + ").");
			}
			Vector3 forward = CarForward(train);
			foreach (CabHandle c in handles)
			{
				int start = CurrentPosition(train, c);
				// 1. Every position sent reads back as itself.
				for (int i = 0; i < c.Count; i++)
				{
					Apply(train, c, i);
					int back = CurrentPosition(train, c);
					if (back != i)
					{
						failures++;
						log("FAIL " + c.Name + ": sent " + PositionName(train, c, i) + ", read back " + PositionName(train, c, back) + ".");
					}
				}
				Apply(train, c, start);
				c.Position = start;
				Matrix4D m = CurrentMatrix(c);
				if (c.Knob)
				{
					failures += KnobTest(train, c, forward, log);
					continue;
				}
				if (c.Motion == Motion.Push)
				{
					// 2. Hand travel: k notches' worth forward reads k notches up.
					c.Travel = start * NotchSpacing;
					for (int k = 1; k <= 2 && start + k < c.Count; k++)
					{
						double index = PushIndex(c, forward * NotchSpacing, forward);
						bool ok = Math.Abs(index - (start + k)) < 0.01;
						if (!ok) failures++;
						log((ok ? "ok   " : "FAIL ") + c.Name + ": hand " + k * NotchSpacing * 100 + " cm forward reads " + index.ToString("0.00", CultureInfo.InvariantCulture) +
						    " (want " + (start + k) + ").");
					}
					continue;
				}
				// 2. The split of the cab matrix round the driving rotation rebuilds the matrix the cab draws.
				SplitMatrix(c, out Matrix4D before, out Matrix4D after);
				double shown = ShownAngle(c.Object, c.Axis);
				Vector3 drawn = ModelToWorld(m, c.GripLocal);
				Vector3 rebuilt = ModelToWorld(before * RotationMatrix(c.Object, c.Axis, shown) * after, c.GripLocal);
				double error = (drawn - rebuilt).Norm();
				bool splitOk = error < 0.001;
				if (!splitOk) failures++;
				log((splitOk ? "ok   " : "FAIL ") + c.Name + ": matrix split off by " + (error * 1000).ToString("0.000", CultureInfo.InvariantCulture) + " mm.");
				// 3. The grip angles step one way.
				SampleWorldAngles(c);
				log("     " + c.Name + " grip angles: " + string.Join(" ", Array.ConvertAll(c.WorldAngle, a => a.ToString("0.000", CultureInfo.InvariantCulture))));
				bool rising = c.WorldAngle[c.Count - 1] > c.WorldAngle[0];
				for (int i = 1; i < c.Count; i++)
				{
					double step = (c.WorldAngle[i] - c.WorldAngle[i - 1]) * (rising ? 1 : -1);
					if (step < 0.01)
					{
						failures++;
						log("FAIL " + c.Name + ": " + PositionName(train, c, i - 1) + " to " + PositionName(train, c, i) + " is only " + step.ToString("0.000", CultureInfo.InvariantCulture) + " rad.");
					}
				}
				// 4. A hand swung from the grip at the start position to the grip at position i reads as i.
				TurnFrame(c, out Vector3 centre, out Vector3 axis, out Vector3 _);
				Vector3 Grip(double angle) => ModelToWorld(before * RotationMatrix(c.Object, c.Axis, angle) * after, c.GripLocal);
				for (int i = 0; i < c.Count; i++)
				{
					global::TrainManager.Car.CarBase car = train.Cars[train.DriverCar];
					Vector3 from = Grip(c.Angle[start]);
					c.InCar = VrWalk.ToCar(car, from);
					c.Travel = c.WorldAngle[start];
					double index = start;
					for (int step = 1; step <= 20; step++)
					{
						Vector3 to = Grip(c.Angle[start] + (c.Angle[i] - c.Angle[start]) * step / 20.0);
						index = TurnIndex(c, car, to - from);
						from = to;
					}
					bool ok = Math.Abs(index - i) < 0.05;
					if (!ok) failures++;
					log((ok ? "ok   " : "FAIL ") + c.Name + ": hand at the " + PositionName(train, c, i) + " grip reads " + index.ToString("0.00", CultureInfo.InvariantCulture) + " (want " + i + ").");
				}
				// 5. How the hand closes on it.
				bool pinch = PoseFor(c) == VrHands.KeyPinch;
				if (pinch != (c.Role == Role.Reverser)) failures++;
				log((pinch == (c.Role == Role.Reverser) ? "ok   " : "FAIL ") + c.Name + ": held " + (pinch ? "pinched between thumb and index (a key)." : "in the fist."));
				// 6. The hand's reach from the pivot (sanity: tens of centimetres at most).
				log("     " + c.Name + ": pivot to grip " + ((Grip(c.Angle[start]) - centre) - Vector3.Dot(Grip(c.Angle[start]) - centre, axis) * axis).Norm().ToString("0.000", CultureInfo.InvariantCulture) + " m.");
				if (c.Role == Role.Reverser)
				{
					// 7. A key is taken by the pinch anywhere along it, ahead of the master controller beside it (DESIGN §17.24):
					// a hand posed as it holds the door key, pinching the middle of the key and then its bow.
					foreach (double along in new[] { 0.5, 1.0 })
					{
						Vector3 at = ModelToWorld(m, c.GripLocal * along);
						Vector3 up = Vector3.Normalize(DirectionToWorld(m, new Vector3(0, 1, 0)));
						VrHands.GripForKeyPinch(0, at, up, -Vector3.Normalize(DirectionToWorld(m, c.BarLocal)), 1.0, out Vector3 palm, out Vector3 hx, out Vector3 hy, out Vector3 hz);
						VrHands.KeyPinchAt(0, palm, hx, hy, hz, 1.0, out Vector3 pinchAt, out _, out _);
						CabHandle got = Nearest(palm, pinchAt, 1.0, out _);
						if (along >= 1.0)
						{
							// 8. The drawn hand is turned as the real one: each of the four ways, held that way, is chosen
							foreach (double a1 in new[] { 1.0, -1.0 })
							{
								foreach (double a2 in new[] { 1.0, -1.0 })
								{
									KeyHold(c, m, 0, 1.0, a1, a2, out _, out Vector3 rx, out Vector3 ry, out Vector3 rz);
									ChooseKeyHold(c, 0, 1.0, rx, ry, rz);
									bool same = c.KeyAcross == a1 && c.KeyAlong == a2;
									if (!same) failures++;
									log((same ? "ok   " : "FAIL ") + "a left hand turned thumb " + (a1 > 0 ? "up" : "down") + (a2 > 0 ? ", past the key's end" : ", over the key") + " is drawn turned the same way.");
								}
							}
						}
						bool ok = got == c;
						if (!ok) failures++;
						log((ok ? "ok   " : "FAIL ") + "a left hand pinching the reverser key " + (along < 1.0 ? "half way along" : "by its bow") + " takes " + (got == null ? "nothing" : "the " + got.Name) + ".");
					}
				}
			}
			return failures;
		}

		/// <summary>Made-up controllers through Update itself, and the headset's own view of them: only the hand's own movement
		/// moves what it holds (DESIGN §17.44). Returns the number of failures.</summary>
		internal static int HandTest(Action<string> log)
		{
			TrainBase train = TrainManager.PlayerTrain;
			if (train == null) return 0;
			LetGoAll();
			Scan(train);
			if (handles.Count == 0) return 0;
			int failures = 0;
			void Check(bool ok, string what)
			{
				if (!ok) failures++;
				log((ok ? "ok   " : "FAIL ") + what);
			}
			CultureInfo inv = CultureInfo.InvariantCulture;
			double scaleWas = VrRenderer.PlayerScale;
			VrInput input = VrInput.MadeUp();
			long time = 1000000000;
			double step = 1.0 / 72.0;
			VrHands.GripToWorld view = null;
			double scale = 1.0;
			void View(double x, double z, double yaw, double size)
			{
				view = VrRenderer.TestView(x, 0.0, z, yaw, size);
				scale = size;
			}
			VrHandState[] hand = new VrHandState[2];
			void Frames(int n)
			{
				for (int i = 0; i < n; i++)
				{
					time += (long)(step * 1e9);
					input.Take(0, hand[0], time);
					input.Take(1, hand[1], time);
					Update(input, view, scale, true, step);
				}
			}
			void Away() // both hands open, out of reach
			{
				hand[0] = hand[1] = default(VrHandState);
				Frames((int)(0.5 / step));
			}
			string Name(CabHandle c) => PositionName(train, c, c.Position);
			try
			{
				foreach (CabHandle c in handles.ToArray())
				{
					if (c.Knob) continue; // (KnobTest)
					int start = CurrentPosition(train, c);
					int rest = c.Role == Role.Combined ? NeutralIndex(train) : c.Role == Role.Reverser ? 1 : c.Role == Role.Brake ? Math.Min(2, c.Count - 1) : 0;
					int h = c.Role == Role.Brake ? 1 : 0;
					Vector3 forward = CarForward(train), side = Vector3.Cross(train.Cars[train.DriverCar].Up, forward);
					bool key = c.Role == Role.Reverser;
					void Hold(int g, Vector3 off) // a closed hand on it, this far off the middle of its grip
					{
						HoldAt(handles.IndexOf(c), g, scale, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z, out _, out _);
						VrStress.Into(ref hand[g], p + off, x, y, z);
						hand[g].Grip = 1f;
					}
					View(0.1, 0.2, 0.3, 1.0);
					Away();
					Apply(train, c, rest);
					PoseCab(train);
					Frames(1);
					if (c.Turns)
					{
						// it's locked until it's turned: by a hand laid along it, and by one that faces the window already
						foreach (int g in new[] { 1, 0 })
						{
							foreach (double lie in new[] { 45.0, 0.0 })
							{
								Vector3 grip = ModelToWorld(CurrentMatrix(c), c.GripLocal);
								void Turned(double degrees, double ahead)
								{
									Facing(c, CurrentMatrix(c), g, forward, degrees, out Vector3 x, out Vector3 y, out Vector3 z);
									VrStress.Into(ref hand[g], grip + forward * ahead, x, y, z);
									hand[g].Grip = 1f;
								}
								double Along() => Math.Abs(Vector3.Dot(Vector3.Normalize(DirectionToWorld(CurrentMatrix(c), c.BarLocal)), forward));
								Turned(lie, 0.0);
								Frames(3);
								bool has = holding[g] == c, told = false;
								for (int i = 1; i <= 10; i++) { Turned(lie, 0.012 * i); Frames(1); }
								bool stays = c.Position == rest && !c.Free;
								told = c.Told;
								Turned(lie, 0.0);
								Frames(1);
								double by = 0.0;
								while (by < 90.0 && !c.Free) { by += 2.0; Turned(lie - by, 0.0); Frames(1); }
								Frames(6);
								PoseCab(train);
								double across = Along();
								for (int i = 1; i <= 10; i++) { Turned(lie - by, 0.0101 * i); Frames(1); }
								int went = c.Position;
								Away();
								PoseCab(train);
								int back = CurrentPosition(train, c);
								Check(has && stays && told && by >= TurnLeast && by <= 46.0 && across < 0.05 && went == rest + 3 && back == rest && Along() > 0.95 && c.Shown == 0.0,
									string.Format(inv, "a {0} hand {1} pushes the {2} in vain (it says why), turns it {3:0} degrees to the window, and then it goes to {4}; let go, it's at {5} and lies back.", g == 1 ? "right" : "left",
										lie > 0.0 ? "laid along the grip" : "facing the window", c.Name, by, PositionName(train, c, went), PositionName(train, c, back)));
								Apply(train, c, rest);
								PoseCab(train);
							}
						}
					}
					Vector3 beside = key ? Vector3.Zero : side * 0.05 - forward * 0.03;
					Hold(h, beside);
					Frames(3);
					bool took = holding[h] == c && c.Position == rest;
					Check(took, "a " + (h == 0 ? "left" : "right") + " hand 6 cm off the middle of the " + c.Name + " takes it, and it stays at " + PositionName(train, c, rest) + " (" + Name(c) + ").");
					if (!took) { Apply(train, c, start); continue; }
					TurnFirst(c, hand, h, () => Frames(1));
					// the view turned, moved, and the player's size changed: the hand hasn't moved, so neither does the handle
					string worst = "";
					foreach (double[] v in new[] { new[] { 0.1, 0.2, 0.3 + 0.52, 1.0 }, new[] { 0.1, 0.2, 0.3 - 0.52, 1.0 }, new[] { 0.1, 0.3, 0.3, 1.0 }, new[] { 0.0, 0.2, 0.3, 1.0 }, new[] { 0.1, 0.2, 0.3, 0.6 }, new[] { 0.1, 0.2, 0.3, 1.5 }, new[] { 0.1, 0.2, 0.3, 1.0 } })
					{
						View(v[0], v[1], v[2], v[3]);
						Frames(2);
						if (holding[h] != c) { worst = " (it let go)"; break; }
						if (c.Position != rest) { worst = string.Format(inv, " (it went to {0} with the view at {1:0.0}, {2:0.0} m, {3:0} degrees, size {4:0.0})", Name(c), v[0], v[1], v[2] * 180 / Math.PI, v[3]); break; }
					}
					Check(worst == "", "turning the view, moving the seat and changing the player's size with a hand on the " + c.Name + " leaves it where it is" + worst + ".");
					// a pause in which the hand goes somewhere else and comes back 9 cm off
					VrHandState held = hand[h];
					ForgetHands();
					Hold(h, beside + forward * 0.09);
					Frames(2);
					Check(holding[h] == c && c.Position == rest, "after a pause, a hand 9 cm further on hasn't moved the " + c.Name + " (" + Name(c) + ").");
					hand[h] = held;
					ForgetHands();
					Frames(2);
					// the hand itself does move it: to the next position up, along the grip's own way
					int goal = Math.Min(c.Count - 1, rest + (c.Motion == Motion.Push ? 3 : 1));
					Vector3 from = VrRenderer.FromPlay(new Vector3(held.Px, held.Py, held.Pz));
					Vector3 GripAt(int i)
					{
						if (c.Motion == Motion.Push) return ModelToWorld(CurrentMatrix(c), c.GripLocal) + forward * (c.Direction * (i - c.Position) * NotchSpacing);
						SplitMatrix(c, out Matrix4D m0, out Matrix4D m1);
						return ModelToWorld(m0 * RotationMatrix(c.Object, c.Axis, c.Angle[i]) * m1, c.GripLocal);
					}
					Vector3 way = GripAt(goal) - GripAt(rest);
					Vector3[] arc = new Vector3[13];
					for (int i = 0; i <= 12; i++) arc[i] = c.Motion == Motion.Push ? way * (i / 12.0) : ArcPoint(c, rest, goal, i / 12.0) - ArcPoint(c, rest, goal, 0.0);
					for (int i = 1; i <= 12; i++)
					{
						Vector3 p = VrRenderer.ToPlay(from + arc[i]);
						hand[h].Px = p.X; hand[h].Py = p.Y; hand[h].Pz = p.Z;
						Frames(1);
					}
					Check(c.Position == goal, "moved from " + PositionName(train, c, rest) + " to " + PositionName(train, c, goal) + " by hand, the " + c.Name + " goes along (" + Name(c) + ").");
					// out of the headset's sight for a moment, and for longer
					bool springs = c.Role == Role.Combined || c.Role == Role.Power;
					int at = c.Position;
					hand[h].PoseValid = false;
					Frames(10);
					Check(holding[h] == c && c.Position == at, "a hand out of the headset's sight for 0.14 s keeps hold of the " + c.Name + " (" + Name(c) + ").");
					Frames((int)(0.4 / step));
					int now0 = CurrentPosition(train, c);
					Check(holding[h] == null && now0 == (springs ? Spring(train, c) : at), "gone for half a second, it lets go of the " + c.Name + (springs ? ", which springs back" : ", which stays") + " (" + PositionName(train, c, now0) + ").");
					Hold(h, beside);
					Frames(3);
					Check(holding[h] == c, "back with its fist still closed, it has hold of the " + c.Name + " again.");
					if (!key)
					{
						// two hands: the second takes over, and gives it back
						int o = 1 - h;
						Apply(train, c, goal);
						c.Position = goal;
						c.Travel = c.Motion == Motion.Push ? goal * NotchSpacing : c.WorldAngle[goal];
						Hold(o, side * -0.04);
						Frames(3);
						bool second = holding[o] == c && holding[h] == null;
						hand[o].Grip = 0f;
						Frames((int)(0.3 / step));
						Check(second && holding[h] == c && c.Position == goal, "with both hands on the " + c.Name + ", the one that took it over opens and the other still has it, at " + PositionName(train, c, goal) + " (" + Name(c) + ").");
						hand[o] = default(VrHandState);
						// walking off with it
						View(0.1, 0.2 + 1.5, 0.3, 1.0);
						Frames(3);
						now0 = CurrentPosition(train, c);
						Check(holding[h] == null && now0 == (springs ? Spring(train, c) : goal), "1.5 m away from the " + c.Name + ", the hand has let go of it (" + PositionName(train, c, now0) + ").");
						View(0.1, 0.2, 0.3, 1.0);
					}
					Away();
					Apply(train, c, start);
					PoseCab(train);
				}
				// the reverser moved while a hand is on the master controller at off (on the R32 and the R62a its handle drops)
				CabHandle power = handles.Find(c => c.Role == Role.Power), reverser = handles.Find(c => c.Role == Role.Reverser);
				if (power != null && reverser != null)
				{
					int start = CurrentPosition(train, reverser), worst = 0;
					Vector3 forward = CarForward(train), side = Vector3.Cross(train.Cars[train.DriverCar].Up, forward);
					foreach (Vector3 off in new[] { Vector3.Zero, side * -0.05 - forward * 0.05, side * 0.05 + forward * 0.05, side * -0.07, side * 0.07 })
					{
						Away();
						Apply(train, reverser, 1);
						Apply(train, power, 0);
						PoseCab(train);
						HoldAt(handles.IndexOf(power), 0, 1.0, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z, out _, out _);
						VrStress.Into(ref hand[0], p + off, x, y, z);
						hand[0].Grip = 1f;
						Frames(3);
						if (holding[0] != power) continue;
						foreach (int r in new[] { 2, 1, 0, 1 })
						{
							Apply(train, reverser, r);
							PoseCab(train);
							Frames(3);
							worst = Math.Max(worst, CurrentPosition(train, power));
						}
					}
					Check(worst == 0, "moving the reverser with a hand on the master controller at off leaves it at off (" + PositionName(train, power, worst) + ").");
					Away();
					Apply(train, reverser, start);
					PoseCab(train);
				}
				// one squeeze takes one thing: the hand with the door key isn't put on a handle too
				CabHandle any = handles.Find(c => !c.Knob && c.Role != Role.Reverser);
				if (any != null && VrKey.InUse)
				{
					Away();
					VrKey.Where at = VrKey.At;
					int holder = VrKey.Holder;
					VrKey.At = VrKey.Where.Hand;
					VrKey.Holder = 1;
					HoldAt(handles.IndexOf(any), 1, 1.0, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z, out _, out _);
					VrStress.Into(ref hand[1], p, x, y, z);
					hand[1].Grip = hand[1].Trigger = 1f;
					Frames(20);
					Check(holding[1] == null, "a hand that has the door key doesn't take the " + any.Name + " as well.");
					VrKey.At = at;
					VrKey.Holder = holder;
				}
			}
			finally
			{
				Away();
				LetGoAll();
				ForgetHands();
				VrHands.ClearLock(0);
				VrHands.ClearLock(1);
				Array.Clear(gripWasDown, 0, 2);
				VrRenderer.TestView(0.0, 0.0, 0.0, 0.0, scaleWas);
			}
			return failures;
		}

		/// <summary>A made-up hand that keeps still in the cab holds the main handle while the train is moved on `steps` times:
		/// how often what it holds changed (DESIGN §17.44). `name`: the handle, or empty if there's none.</summary>
		internal static int RideTest(int steps, Action move, out string name)
		{
			TrainBase train = TrainManager.PlayerTrain;
			LetGoAll();
			Scan(train);
			CabHandle c = handles.Find(x => x.Role == Role.Combined) ?? handles.Find(x => x.Role == Role.Power && !x.Knob);
			name = c?.Name ?? "";
			int changes = 0;
			if (c == null)
			{
				for (int i = 0; i < steps; i++) move();
				return 0;
			}
			VrInput input = VrInput.MadeUp();
			VrHandState hand = default(VrHandState);
			double scaleWas = VrRenderer.PlayerScale;
			long time = 2000000000;
			int start = CurrentPosition(train, c), rest = c.Role == Role.Combined ? NeutralIndex(train) : 0;
			void Frame()
			{
				time += 13888889;
				input.Take(0, hand, time);
				input.Take(1, default(VrHandState), time);
				Update(input, VrRenderer.TestView(0.1, 0.0, 0.2, 0.3, 1.0), 1.0, true, 1.0 / 72.0);
			}
			try
			{
				ForgetHands();
				Apply(train, c, rest);
				PoseCab(train);
				for (int i = 0; i < 40; i++) Frame();
				HoldAt(handles.IndexOf(c), 0, 1.0, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z, out _, out _);
				VrStress.Into(ref hand, p + 0.05 * Vector3.Cross(train.Cars[train.DriverCar].Up, CarForward(train)), x, y, z);
				hand.Grip = 1f;
				for (int i = 0; i < 3; i++) Frame();
				if (c.Turns)
				{
					VrHandState[] one = { hand };
					TurnFirst(c, one, 0, () => { hand = one[0]; Frame(); });
					if (!c.Free) { name += " (not turned)"; changes++; }
				}
				int last = c.Position;
				if (holding[0] != c) { name += " (not taken hold of)"; changes++; }
				for (int i = 0; i < steps; i++)
				{
					move();
					Frame();
					if (c.Position != last) { changes++; last = c.Position; }
				}
				if (holding[0] != c) { name += " (let go of)"; changes++; }
			}
			finally
			{
				hand = default(VrHandState);
				for (int i = 0; i < 40; i++) Frame();
				LetGoAll();
				ForgetHands();
				VrHands.ClearLock(0);
				Array.Clear(gripWasDown, 0, 2);
				Apply(train, c, start);
				VrRenderer.TestView(0.0, 0.0, 0.0, 0.0, scaleWas);
			}
			return changes;
		}

		/// <summary>Self-test: is there a handle in this cab to drive by?</summary>
		internal static bool CanDrive(TrainBase train)
		{
			LetGoAll();
			Scan(train);
			return handles.Exists(c => c.Role == Role.Combined || c.Role == Role.Power);
		}

		/// <summary>Self-test: made-up hands drive the train, as somebody in the cab would: the brakes off, power, the brakes on
		/// again, each handle moved along its own way by a hand that rides with the train. `go` moves the game on by that much
		/// time. Returns the fastest it went (m/s); `last`: how fast it still went at the end, `after`: that many seconds of
		/// braking (DESIGN §17.44).</summary>
		internal static double DriveTest(Action<double> go, out double last, out double after, out string how)
		{
			TrainBase train = TrainManager.PlayerTrain;
			LetGoAll();
			Scan(train);
			CabHandle power = handles.Find(c => c.Role == Role.Combined) ?? handles.Find(c => c.Role == Role.Power);
			CabHandle brake = power.Role == Role.Combined ? power : handles.Find(c => c.Role == Role.Brake), reverser = handles.Find(c => c.Role == Role.Reverser);
			int off = power.Role == Role.Combined ? NeutralIndex(train) : 0, full = power.Role == Role.Combined ? 1 : brake == null ? 0 : Math.Max(0, brake.Count - 2);
			int released = power.Role == Role.Combined ? off : 0;
			int right = 1, left = brake == power ? 1 : 0;
			VrInput input = VrInput.MadeUp();
			VrHandState[] hand = new VrHandState[2];
			double scaleWas = VrRenderer.PlayerScale, fastest = 0.0, step = 1.0 / 72.0;
			long time = 3000000000;
			string lost = "";
			void Frame(double dt)
			{
				go(dt);
				time += (long)(dt * 1e9);
				input.Take(0, hand[0], time);
				input.Take(1, hand[1], time);
				Update(input, VrRenderer.TestView(0.1, 0.0, 0.2, 0.3, 1.0), 1.0, true, dt);
				fastest = Math.Max(fastest, Math.Abs(train.CurrentSpeed));
			}
			void Take(CabHandle c, int h)
			{
				HoldAt(handles.IndexOf(c), h, 1.0, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z, out _, out _);
				VrStress.Into(ref hand[h], p, x, y, z);
				for (int i = 0; i < 3; i++) Frame(step);
				hand[h].Grip = 1f;
				for (int i = 0; i < 3; i++) Frame(step);
				if (holding[h] != c) lost += " the " + c.Name + " wasn't taken hold of;";
				else TurnFirst(c, hand, h, () => Frame(step));
			}
			void Move(CabHandle c, int h, int goal)
			{
				int from = c.Position, n = Math.Max(12, 8 * Math.Abs(goal - from));
				Vector3 ahead = CarForward(train);
				Vector3[] way = new Vector3[n + 1];
				for (int i = 0; i <= n; i++)
				{
					way[i] = VrRenderer.ToPlayDirection(c.Motion == Motion.Push ? ahead * (c.Direction * (goal - from) * NotchSpacing * i / n) : ArcPoint(c, from, goal, (double)i / n) - ArcPoint(c, from, goal, 0.0));
				}
				for (int i = 1; i <= n; i++)
				{
					hand[h].Px += way[i].X - way[i - 1].X;
					hand[h].Py += way[i].Y - way[i - 1].Y;
					hand[h].Pz += way[i].Z - way[i - 1].Z;
					Frame(step);
				}
				if (holding[h] != c || c.Position != goal) lost += " the " + c.Name + " went to " + PositionName(train, c, c.Position) + ", not " + PositionName(train, c, goal) + ";";
			}
			int[] start = handles.ConvertAll(c => CurrentPosition(train, c)).ToArray();
			try
			{
				ForgetHands();
				if (brake != null && brake != power) Apply(train, brake, full);
				Apply(train, power, power == brake ? full : off);
				if (reverser != null) Apply(train, reverser, 2);
				else train.Handles.Reverser.ApplyState(1, false);
				PoseCab(train);
				for (int i = 0; i < 40; i++) Frame(step);
				Take(power, right);
				if (brake != null)
				{
					if (brake != power) Take(brake, left);
					Move(brake, left, released);
				}
				for (int i = 0; i < 200; i++) Frame(0.05); // the air out of the brakes
				Move(power, right, power.Count - 1);
				how = PositionName(train, power, power.Position);
				double ran = 0.0;
				for (; ran < 15.0 && Math.Abs(train.CurrentSpeed) < 4.0; ran += 0.05) Frame(0.05);
				how += " for " + ran.ToString("0", CultureInfo.InvariantCulture) + " s, then ";
				if (brake != power) Move(power, right, off);
				if (brake != null) Move(brake, left, full);
				how += PositionName(train, brake ?? power, (brake ?? power).Position) + lost;
				for (after = 0.0; after < 40.0 && Math.Abs(train.CurrentSpeed) > 0.05; after += 0.05) Frame(0.05);
				last = Math.Abs(train.CurrentSpeed);
				if (lost.Length > 0) fastest = 0.0;
			}
			finally
			{
				hand[0] = hand[1] = default(VrHandState);
				for (int i = 0; i < 40; i++) Frame(step);
				LetGoAll();
				ForgetHands();
				VrHands.ClearLock(0);
				VrHands.ClearLock(1);
				Array.Clear(gripWasDown, 0, 2);
				for (int i = 0; i < start.Length && i < handles.Count; i++) Apply(train, handles[i], start[i]);
				VrRenderer.TestView(0.0, 0.0, 0.0, 0.0, scaleWas);
			}
			return fastest;
		}

		/// <summary>The radio stands 9 cm beside a handle: a made-up hand that closes on the handle takes that, and one that closes on
		/// the radio leaves the handle alone, though it's within its reach.</summary>
		internal static bool RadioBeside(out string how)
		{
			TrainBase train = TrainManager.PlayerTrain;
			LetGoAll();
			Scan(train);
			CabHandle c = handles.Find(x => x.Role == Role.Combined) ?? handles.Find(x => x.Role == Role.Power) ?? handles.Find(x => x.Role == Role.Brake);
			how = "no handle here";
			if (c == null) return true;
			CarBase car = train.Cars[train.DriverCar];
			VrInput input = VrInput.MadeUp();
			VrHandState hand = default(VrHandState);
			double scaleWas = VrRenderer.PlayerScale;
			long time = 3000000000;
			int start = CurrentPosition(train, c);
			void Frames(int n, float grip)
			{
				hand.Grip = grip;
				for (int i = 0; i < n; i++)
				{
					time += 14000000;
					input.Take(0, default(VrHandState), time);
					input.Take(1, hand, time);
					Update(input, VrRenderer.TestView(0.1, 0.0, 0.2, 0.3, 1.0), 1.0, true, 0.014);
				}
			}
			bool Takes(Vector3 p, Vector3 x, Vector3 y, Vector3 z)
			{
				VrRenderer.TestView(0.1, 0.0, 0.2, 0.3, 1.0);
				VrStress.Into(ref hand, p, x, y, z);
				Frames(3, 0f);
				Frames(3, 1f);
				bool took = holding[1] == c;
				Frames(20, 0f);
				return took;
			}
			try
			{
				ForgetHands();
				Vector3 grip = ModelToWorld(CurrentMatrix(c), c.GripLocal), at = VrWalk.ToCar(car, grip) - new Vector3(0.09, 0.0, 0.0), o = VrWalk.FromCar(car, at);
				VrRadio.PutAt(train.DriverCar, at);
				HoldAt(handles.IndexOf(c), 1, 1.0, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z, out _, out _);
				bool handle = Takes(p, x, y, z);
				Vector3 side = VrWalk.FromCar(car, at + new Vector3(1.0, 0.0, 0.0)) - o, up = VrWalk.FromCar(car, at + new Vector3(0.0, 1.0, 0.0)) - o;
				VrRadio.GripFor(1, o, side, up, Vector3.Cross(side, up), 1.0, out p, out x, out y, out z);
				double far = (p - grip).Norm();
				bool wrong = Takes(p, x, y, z);
				VrRadio.PutCar = -1;
				bool alone = Takes(p, x, y, z);
				how = string.Format(CultureInfo.InvariantCulture, "the {0}: {1} on it, {2} on the radio, {3:0} mm from the handle's grip; {4} there without the radio", c.Name,
					handle ? "taken" : "not taken", wrong ? "taken too" : "left alone", far * 1000.0, alone ? "taken" : "not taken either");
				return handle && !wrong;
			}
			finally
			{
				VrRadio.PutCar = -1;
				LetGoAll();
				ForgetHands();
				VrHands.ClearLock(0);
				VrHands.ClearLock(1);
				Array.Clear(gripWasDown, 0, 2);
				Apply(train, c, start);
				VrRenderer.TestView(0.0, 0.0, 0.0, 0.0, scaleWas);
			}
		}

		/// <summary>A made-up hand has the handle at full power (`letGo` false: only `without` is done meanwhile, as when the
		/// headset is off and you play on at the keyboard); then the hand is gone. How far the brake was let off by that.</summary>
		internal static int KeyboardTest(out string how)
		{
			TrainBase train = TrainManager.PlayerTrain;
			LetGoAll();
			Scan(train);
			CabHandle c = handles.Find(x => x.Role == Role.Combined) ?? handles.Find(x => x.Role == Role.Power);
			int power = train.Handles.Power.Driver, brake = train.Handles.Brake.Driver, was = c.Position;
			try
			{
				train.Handles.Brake.ApplyState(0, false);
				train.Handles.Power.ApplyState(train.Handles.Power.MaximumDriverNotch, false);
				c.Position = CurrentPosition(train, c);
				holding[1] = c;
				c.Holder = 1;
				// the keyboard: power off, full brake
				train.Handles.Power.ApplyState(0, false);
				train.Handles.Brake.ApplyState(train.Handles.Brake.MaximumDriverNotch, false);
				int on = train.Handles.Brake.Driver;
				LetGo(1, true);
				how = c.Name + ": brake " + on + " put on, " + train.Handles.Brake.Driver + " after the hand let go, power " + train.Handles.Power.Driver;
				return Math.Abs(on - train.Handles.Brake.Driver) + train.Handles.Power.Driver;
			}
			finally
			{
				holding[1] = null;
				c.Holder = -1;
				train.Handles.Brake.ApplyState(brake, false);
				train.Handles.Power.ApplyState(power, false);
				c.Position = was;
			}
		}

		/// <summary>Where a let-go handle goes that springs back.</summary>
		private static int Spring(TrainBase train, CabHandle c) => c.Role == Role.Combined ? Math.Min(c.Position, NeutralIndex(train)) : 0;

		/// <summary>A point of the way a turn handle's grip goes between two positions (0 to 1).</summary>
		private static Vector3 ArcPoint(CabHandle c, int from, int to, double k)
		{
			SplitMatrix(c, out Matrix4D m0, out Matrix4D m1);
			return ModelToWorld(m0 * RotationMatrix(c.Object, c.Axis, c.Angle[from] + (c.Angle[to] - c.Angle[from]) * k) * m1, c.GripLocal);
		}

		/// <summary>Self-test: the cab's parts put where the handles' new positions have them.</summary>
		private static void PoseCab(TrainBase train)
		{
			for (int i = 0; i < 20; i++) train.Cars[train.DriverCar].UpdateObjects(0.25, true, true);
		}

		/// <summary>The arrow's own checks: it's made after the first scan of the cab, with the train's vr.xml.</summary>
		internal static int ReverserTest(Action<string> log)
		{
			TrainBase train = TrainManager.PlayerTrain;
			if (!VrReverser.Wanted || train == null) return 0;
			LetGoAll();
			Scan(train);
			CabHandle knob = handles.Find(c => c.Knob);
			log((knob != null ? "ok   " : "FAIL ") + "this train's reverser arrow is made and can be taken by hand.");
			return knob == null ? 1 : KnobTest(train, knob, CarForward(train), log);
		}

		/// <summary>Self-test: a hand drawn pinching the arrow as it stands now, for a picture.</summary>
		internal static bool ShowPinch(int h)
		{
			CabHandle knob = handles.Find(c => c.Knob);
			if (knob == null) return false;
			KeyHold(knob, CurrentMatrix(knob), h, 1.0, out Vector3 p, out Vector3 gx, out Vector3 gy, out Vector3 gz);
			VrHands.OnKey(h, true, p, gx, gy, gz);
			return VrHands.ShowHeldForPicture(h);
		}

		/// <summary>Self-test: the master controller put in its first position (full brake), at rest or in its last (full power), as
		/// `where` is -1, 0 or 1; and a hand drawn on it as it stands now (a hand of -1: none). False: this cab has none.</summary>
		/// (`turned`: how far a grip that has to be turned is.)
		internal static bool ShowOnMain(TrainBase train, int where, int h, out Vector3 grip, double turned = 1.0)
		{
			grip = Vector3.Zero;
			CabHandle c = handles.Find(x => x.Role == Role.Combined) ?? handles.Find(x => x.Role == Role.Power);
			if (c == null) return false;
			if (h < 0) Apply(train, c, where < 0 ? 0 : where > 0 ? c.Count - 1 : c.Role == Role.Combined ? NeutralIndex(train) : 0);
			if (h < 0) PoseTurn(train, c, turned);
			if (h < 0) HoldAcross(c, turned > 0.0);
			Matrix4D m = CurrentMatrix(c);
			grip = ModelToWorld(m, c.GripLocal);
			if (h < 0) return true;
			Overhand(c, m, h, CarForward(train), out Vector3 x1, out Vector3 y1, out Vector3 z1);
			return VrHands.ShowFist(h, grip, x1, y1, z1);
		}

		/// <summary>The reverser arrow: it points where the console's labels say in each position, and made-up hands work it
		/// through the same code the real ones do.</summary>
		private static int KnobTest(TrainBase train, CabHandle c, Vector3 forward, Action<string> log)
		{
			int failures = 0;
			CultureInfo inv = CultureInfo.InvariantCulture;
			void Check(bool ok, string what)
			{
				if (!ok) failures++;
				log((ok ? "ok   " : "FAIL ") + "reverser arrow: " + what);
			}
			VrCabLift.Arrow arrow = VrReverser.Arrow;
			int start = CurrentPosition(train, c);
			// where it points in each position, against the label the kit gives for forward (reverse is as far the other way)
			Vector3 tip = arrow.Tip - arrow.Normal * Vector3.Dot(arrow.Tip, arrow.Normal);
			Vector3 Drawn(double angle) => Vector3.Normalize(ModelToWorld(RotationMatrix(c.Object, c.Axis, angle), tip));
			double Off(Vector3 a, Vector3 b) => Math.Acos(Math.Max(-1.0, Math.Min(1.0, Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b))))) * 180.0 / Math.PI;
			Vector3 rest = Vector3.Normalize(tip), mirrored = rest * (2.0 * Vector3.Dot(rest, arrow.Forward)) - arrow.Forward;
			double f = Off(Drawn(c.Angle[2]), arrow.Forward), n = Off(Drawn(c.Angle[1]), rest), r = Off(Drawn(c.Angle[0]), mirrored);
			Check(f < 0.5 && n < 0.5 && r < 0.5 && arrow.Turn > 0.1, string.Format(inv, "points at FORWARD, NEUTRAL and REVERSE in those positions ({0:0.0}, {1:0.0} and {2:0.0} degrees off; {3:0} degrees apart).", f, n, r, arrow.Turn * 180 / Math.PI));

			// a hand pinching it, fingers down, leaning back towards the driver as an arm does
			Matrix4D m = CurrentMatrix(c);
			CabHandle main = handles.Find(o => !o.Knob);
			foreach (int h in new[] { 0, 1 })
			{
				Apply(train, c, 1);
				c.Position = 1;
				LetGoAll();
				Array.Clear(gripWasDown, 0, 2); Array.Clear(pulledFor, 0, 2); Array.Clear(pullUsed, 0, 2);
				bool placed = false;
				void Hand(Vector3 p, Vector3 hx, Vector3 hy, Vector3 hz)
				{
					Pose to = new Pose { P = p, X = hx, Y = hy, Z = hz };
					was[h] = placed ? now[h] : to;
					now[h] = to;
					placed = true;
				}
				Vector3 axis = Vector3.Normalize(DirectionToWorld(m, c.Object.RotateYDirection)), up = Vector3.Normalize(DirectionToWorld(m, arrow.Normal));
				Vector3 at = ModelToWorld(m, c.PinchLocal), across = Vector3.Normalize(DirectionToWorld(m, c.BarLocal));
				Vector3 Spin(Vector3 v, double a) => v * Math.Cos(a) + Vector3.Cross(axis, v) * Math.Sin(a) + axis * (Vector3.Dot(axis, v) * (1.0 - Math.Cos(a)));
				void Play(double twist, Vector3 moved, float trigger, float grip, double seconds)
				{
					VrHands.GripForKeyPinch(h, at + moved, Spin(across, twist), Spin(-up * 0.85 + forward * 0.5, twist), 1.0, out Vector3 p, out Vector3 hx, out Vector3 hy, out Vector3 hz);
					VrHandState s = new VrHandState { PoseValid = true, Trigger = trigger, Grip = grip };
					for (double t = 0.0; t < seconds; t += 0.011) { Hand(p, hx, hy, hz); Work(train, null, h, s, forward, 1.0, 0.011); }
				}
				int Reverser() => train.Handles.Reverser.Driver;
				string hand = h == 0 ? "a left hand's " : "a right hand's ";
				Play(0, Vector3.Zero, 0f, 0f, 0.05);
				Play(0, Vector3.Zero, 1f, 0f, 0.15);
				bool took = holding[h] == c;
				string where = "";
				if (main != null)
				{
					VrHands.GripForKeyPinch(h, at, across, -up * 0.85 + forward * 0.5, 1.0, out Vector3 palm, out _, out _, out _);
					where = string.Format(inv, " (its palm {0:0} mm from the {1}'s grip)", 1000 * (palm - ModelToWorld(CurrentMatrix(main), main.GripLocal)).Norm(), main.Name);
				}
				Check(took, hand + "pinch with the trigger takes it" + where + ".");
				if (!took) continue;
				for (int i = 1; i <= 10; i++) Play(0.035 * i, Vector3.Zero, 1f, 0f, 0.011);
				int twisted = Reverser();
				for (int i = 9; i >= -10; i--) Play(0.035 * i, Vector3.Zero, 1f, 0f, 0.011);
				int untwisted = Reverser();
				Check(twisted == 1 && untwisted == -1, hand + "twist of 20 degrees one way puts it in forward, and the other way in reverse (" + twisted + ", " + untwisted + ").");
				Play(-0.35, Vector3.Zero, 0f, 0f, 0.05);
				Check(holding[h] == null && Reverser() == -1, "let go, it stays in reverse.");
				// slid round, not twisted: 45 mm the way forward is
				Vector3 round = Vector3.Normalize(Vector3.Cross(axis, DirectionToWorld(m, c.GripLocal)));
				Play(0, Vector3.Zero, 0f, 0f, 0.05);
				Play(0, Vector3.Zero, 1f, 0f, 0.15);
				for (int i = 1; i <= 15; i++) Play(0, round * (0.003 * i), 1f, 0f, 0.011);
				Check(Reverser() == 1, hand + "slide of 45 mm round goes from reverse to forward (" + Reverser() + ").");
				Play(0, Vector3.Zero, 0f, 0f, 0.05);
				if (main != null)
				{
					// a hand on the handle, in any of its positions: its own pinch is never so near the arrow that it would take that,
					// though it closes 2 cm beside the grip
					double nearest = double.MaxValue;
					int nearestAt = 0;
					Matrix4D[] stands = Stands(train, main) ?? new Matrix4D[0];
					for (int i = 0; i < stands.Length; i++)
					{
						Matrix4D mm = stands[i];
						for (int turned = 0; turned <= (main.Turns ? 1 : 0); turned++) // (one that has to be turned: lying and turned)
						{
							main.Shown = turned;
							Overhand(main, mm, h, forward, out Vector3 ox, out Vector3 oy, out Vector3 oz);
							VrHands.KeyPinchAt(h, ModelToWorld(mm, main.GripLocal), ox, oy, oz, 1.0, out Vector3 own, out _, out _);
							double away = KeyDistance(c, own);
							if (away < nearest) { nearest = away; nearestAt = i; }
						}
					}
					main.Shown = 0.0;
					Check(stands.Length > 1 && nearest > KnobOn * 0.02 + 0.002, hand + string.Format(inv, "own pinch, with the hand on the {0}, stays off the arrow in all {1} positions ({2:0} mm at the nearest, position {3}).", main.Name, main.Count, 1000 * nearest, nearestAt));
					// a fist on the handle, trigger and all, is still a fist on the handle; whichever closes first
					foreach (bool triggerFirst in new[] { false, true })
					{
						Vector3 grip = ModelToWorld(CurrentMatrix(main), main.GripLocal);
						VrHandState s = new VrHandState { PoseValid = true };
						void Fist(float trigger, float g, double seconds)
						{
							s.Trigger = trigger; s.Grip = g;
							for (double t = 0.0; t < seconds; t += 0.011) { Hand(grip, h == 1 ? up : -up, Vector3.Cross(h == 1 ? up : -up, across), across); Work(train, null, h, s, forward, 1.0, 0.011); }
						}
						Fist(0f, 0f, 0.3);
						Fist(triggerFirst ? 1f : 0f, triggerFirst ? 0f : 1f, 0.12);
						Fist(1f, 1f, 0.05);
						Check(holding[h] == main, hand + "fist on the " + main.Name + ", " + (triggerFirst ? "trigger" : "grip") + " first, takes the " + main.Name + " (" + (holding[h]?.Name ?? "nothing") + ").");
						LetGo(h, false);
						Array.Clear(gripWasDown, 0, 2);
					}
				}
			}
			LetGoAll();
			VrHands.ClearLock(0);
			VrHands.ClearLock(1);
			Array.Clear(gripWasDown, 0, 2);
			Apply(train, c, start);
			c.Position = start;
			return failures;
		}

		// ---- the scanner ----

		private static void Scan(TrainBase train)
		{
			scannedTrain = train;
			handles.Clear();
			if (train.DriverCar < 0 || train.DriverCar >= train.Cars.Length ||
			    !train.Cars[train.DriverCar].CarSections.TryGetValue(CarSectionType.Interior, out CarSection cab) || cab.Groups == null)
			{
				LogScanFailure("this train has no 3D cab");
				return;
			}
			// The best candidate for each role.
			Dictionary<Role, CabHandle> best = new Dictionary<Role, CabHandle>();
			Dictionary<Role, double> bestScore = new Dictionary<Role, double>();
			foreach (ElementsGroup group in cab.Groups)
			{
				if (group?.Elements == null) continue;
				foreach (AnimatedObject element in group.Elements)
				{
					CabHandle c = Examine(train, element, out double score);
					if (c != null && (!bestScore.TryGetValue(c.Role, out double s) || score > s))
					{
						best[c.Role] = c;
						bestScore[c.Role] = score;
					}
				}
			}
			if (VrReverser.Part != null && IsShown(VrReverser.Part))
			{
				// the arrow made for a train that only has it painted on (its angles are read at the tip)
				VrCabLift.Arrow a = VrReverser.Arrow;
				best[Role.Reverser] = new CabHandle { Role = Role.Reverser, Motion = Motion.Turn, Knob = true, Object = a.Part, Axis = 1, GripLocal = a.Tip, TailLocal = a.Tail, PinchLocal = a.Middle, BarLocal = a.Across, FingersLocal = -a.Normal, Reach = a.Tip.Norm() };
			}
			// A combined handle on the cab wins over separate ones; on a two-handle cab, separate ones win.
			bool single = train.Handles.HandleType == HandleType.SingleHandle;
			foreach (Role r in new[] { Role.Combined, Role.Power, Role.Brake, Role.Reverser })
			{
				if (!best.TryGetValue(r, out CabHandle c)) continue;
				if (r == Role.Combined && !single && (best.ContainsKey(Role.Power) || best.ContainsKey(Role.Brake))) continue;
				if ((r == Role.Power || r == Role.Brake) && single) continue;
				c.Count = PositionCount(train, r);
				c.Position = CurrentPosition(train, c);
				if (c.Motion == Motion.Turn && !SampleAngles(train, c))
				{
					Log("VR: the " + c.Name + "'s animation could not be read; it can't be driven by hand.");
					continue;
				}
				handles.Add(c);
				Log(string.Format(CultureInfo.InvariantCulture, "VR: {0} found in the cab: {1}, {2} positions, grip {3:0.000}, {4:0.000}, {5:0.000}{6}.",
					c.Name, c.Motion == Motion.Push ? "push fore and aft" : "turn about its " + "XYZ"[c.Axis] + " axis", c.Count,
					c.GripLocal.X, c.GripLocal.Y, c.GripLocal.Z,
					c.Motion == Motion.Turn ? string.Format(CultureInfo.InvariantCulture, ", reach {0:0.000} m, angles {1}", c.Reach,
						string.Join(" ", Array.ConvertAll(c.Angle, a => a.ToString("0.00", CultureInfo.InvariantCulture)))) : ""));
			}
			if (handles.Count == 0)
			{
				LogScanFailure("no cab object moves with the power, brake or reverser handle");
				return;
			}
			scanFailedLogged = false;
		}

		/// <summary>Is this cab object a handle? Gives its role, how it moves and where to hold it.</summary>
		private static CabHandle Examine(TrainBase train, AnimatedObject o, out double score)
		{
			score = 0;
			if (o?.States == null || o.CurrentState < 0 || o.CurrentState >= o.States.Length || o == VrReverser.Part) return null;
			StaticObject mesh = o.States[o.CurrentState].Prototype;
			if (mesh?.Mesh?.Vertices == null || mesh.Mesh.Vertices.Length < 8) return null;
			AnimationScript[] rotate = { o.RotateXFunction, o.RotateYFunction, o.RotateZFunction };
			// The driving rotation: the first that reads a power/brake handle, else one that reads the reverser.
			int axis = -1;
			Role role = Role.Reverser;
			int reads = 0;
			for (int k = 0; k < 3; k++)
			{
				Role? r = RoleOf(rotate[k]);
				if (r == null) continue;
				reads++;
				if (axis < 0 || role == Role.Reverser && r.Value != Role.Reverser)
				{
					axis = k;
					role = r.Value;
				}
			}
			if (axis < 0) return null; // only slides: not handled yet
			CabHandle c = new CabHandle { Role = role, Object = o, Axis = axis };
			// Combined handles that tilt fore and aft (the NTT handle) are pushed; anything turning about an upright
			// axis, or a separate lever, is turned.
			// (the R160A's first turns about itself, so its tilt is its second rotation, about X all the same)
			for (int k = 0; k < 3; k++)
			{
				if (k == axis || !OnlyEmergency(rotate[k])) continue;
				c.LieAxis = k;
				c.LieFunction = rotate[k];
			}
			c.Motion = role == Role.Combined && (axis == 0 || axis == 1 && Math.Abs(o.RotateYDirection.X) > 0.9) ? Motion.Push : Motion.Turn;
			VertexTemplate[] v = mesh.Mesh.Vertices;
			if (c.Motion == Motion.Push)
			{
				// Grip point: the middle of the top 2.5 cm (the knob or T-bar the hand closes round).
				double top = double.MinValue;
				foreach (VertexTemplate t in v) top = Math.Max(top, t.Coordinates.Y);
				double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, minZ = double.MaxValue, maxZ = double.MinValue;
				foreach (VertexTemplate t in v)
				{
					Vector3 p = t.Coordinates;
					if (p.Y > top - 0.025)
					{
						minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
						minY = Math.Min(minY, p.Y);
						minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z);
					}
				}
				c.GripLocal = new Vector3((minX + maxX) / 2, (minY + top) / 2, (minZ + maxZ) / 2);
				c.BarLocal = maxZ - minZ > 1.3 * (maxX - minX) ? new Vector3(0, 0, 1) : new Vector3(1, 0, 0);
				score = reads * 1e6 + Math.Min(9999, v.Length);
				return c;
			}
			// Turn handle: the hand holds the end of the arm, the part farthest from the turning axis.
			Vector3 ax = Vector3.Normalize(axis == 0 ? o.RotateXDirection : axis == 1 ? o.RotateYDirection : o.RotateZDirection);
			double reach = 0;
			foreach (VertexTemplate t in v) reach = Math.Max(reach, Radial(t.Coordinates, ax).Norm());
			if (reach < 0.03) return null; // a knob or shaft with nothing to swing
			Vector3 sum = Vector3.Zero;
			int n = 0;
			foreach (VertexTemplate t in v)
			{
				if (Radial(t.Coordinates, ax).Norm() > reach - 0.05)
				{
					sum += t.Coordinates;
					n++;
				}
			}
			c.GripLocal = sum / n;
			c.Reach = Radial(c.GripLocal, ax).Norm();
			c.BarLocal = Vector3.Normalize(Radial(c.GripLocal, ax));
			score = reads * 1e6 + reach * 1e4 + Math.Min(9999, v.Length) * 1e-4;
			return c;
		}

		private static Vector3 Radial(Vector3 p, Vector3 axis) => p - Vector3.Dot(p, axis) * axis;

		/// <summary>Does this animation read the power, brake or reverser handle (a cab part that moves with them)?</summary>
		internal static bool ReadsHandle(AnimationScript script) => RoleOf(script) != null;

		/// <summary>Does this animation read whether the handle is in emergency, and nothing else of it?</summary>
		private static bool OnlyEmergency(AnimationScript script)
		{
			if (!(script is FunctionScript f) || f.InstructionSet == null) return false;
			bool emergency = false;
			foreach (Instructions i in f.InstructionSet)
			{
				if (i == Instructions.EmergencyBrake) emergency = true;
				else if (i == Instructions.PowerNotch || i == Instructions.BrakeNotch || i == Instructions.BrakeNotchLinear || i == Instructions.ReverserNotch) return false;
			}
			return emergency;
		}

		private static Role? RoleOf(AnimationScript script)
		{
			if (!(script is FunctionScript f) || f.InstructionSet == null) return null;
			bool power = false, brake = false, reverser = false;
			foreach (Instructions i in f.InstructionSet)
			{
				switch (i)
				{
					case Instructions.PowerNotch: power = true; break;
					case Instructions.BrakeNotch:
					case Instructions.BrakeNotchLinear:
					case Instructions.EmergencyBrake: brake = true; break;
					case Instructions.ReverserNotch: reverser = true; break;
				}
			}
			if (power && brake) return Role.Combined;
			if (power) return Role.Power;
			if (brake) return Role.Brake;
			if (reverser) return Role.Reverser;
			return null;
		}

		/// <summary>Runs the handle's driving animation at every position (with the train's handle state set for a moment
		/// and put back straight after) to learn the angle the cab shows for each.</summary>
		private static bool SampleAngles(TrainBase t, CabHandle c)
		{
			AnimationScript f = Rotation(c.Object, c.Axis);
			CabHandles hd = t.Handles;
			int power = hd.Power.Driver, brake = hd.Brake.Driver, reverser = hd.Reverser.Driver;
			bool eb = hd.EmergencyBrake.Driver, hold = hd.HasHoldBrake && hd.HoldBrake != null && hd.HoldBrake.Driver;
			double last = f.LastResult;
			c.Angle = new double[c.Count];
			try
			{
				for (int i = 0; i < c.Count; i++)
				{
					FakePosition(t, c, i);
					c.Angle[i] = f.ExecuteScript(t, t.DriverCar, Vector3.Zero, 0.0, c.Object.SectionIndex, true, 0.0, c.Object.CurrentState);
					// one that moves smoothly (value + delta * speed) creeps there from where it was: until it stands still
					for (int k = 0; k < 400; k++)
					{
						double was = c.Angle[i];
						c.Angle[i] = f.ExecuteScript(t, t.DriverCar, Vector3.Zero, 0.0, c.Object.SectionIndex, true, 0.05, c.Object.CurrentState);
						if (Math.Abs(c.Angle[i] - was) < 1e-6) break;
					}
				}
			}
			catch (Exception ex)
			{
				Log("VR: sampling the " + c.Name + " failed: " + ex.Message);
				return false;
			}
			finally
			{
				hd.Power.Driver = power;
				hd.Brake.Driver = brake;
				hd.Reverser.Driver = reverser;
				hd.EmergencyBrake.Driver = eb;
				if (hd.HasHoldBrake && hd.HoldBrake != null) hd.HoldBrake.Driver = hold;
				f.LastResult = last;
			}
			// Something to turn: the positions must not all show the same angle.
			double min = double.MaxValue, max = double.MinValue;
			foreach (double a in c.Angle) { min = Math.Min(min, a); max = Math.Max(max, a); }
			return max - min > 0.05;
		}

		private static AnimationScript Rotation(AnimatedObject o, int axis) => axis == 0 ? o.RotateXFunction : axis == 1 ? o.RotateYFunction : o.RotateZFunction;
		private static Damping RotationDamping(AnimatedObject o, int axis) => axis == 0 ? o.RotateXDamping : axis == 1 ? o.RotateYDamping : o.RotateZDamping;
		private static Vector3 RotationDirection(AnimatedObject o, int axis) => axis == 0 ? o.RotateXDirection : axis == 1 ? o.RotateYDirection : o.RotateZDirection;

		private static bool IsShown(AnimatedObject o) => o.CurrentState >= 0 && o.internalObject?.Prototype != null;

		private static void LogScanFailure(string why)
		{
			if (!scanFailedLogged)
			{
				scanFailedLogged = true;
				Log("VR: hand driving off: " + why + ".");
			}
		}

		// ---- coordinates ----
		// The renderer works with z flipped: a model point p goes to the screen world as flip(flip(p) * M).

		private static Matrix4D CurrentMatrix(CabHandle c) => c.Object.internalObject.Rotate * c.Object.internalObject.Translation;

		/// <summary>One rotation exactly as AnimatedObject.Update builds it.</summary>
		private static Matrix4D RotationMatrix(AnimatedObject o, int axis, double angle)
		{
			Vector3 d = RotationDirection(o, axis);
			return Matrix4D.CreateFromAxisAngle(new Vector3(d.X, d.Y, -d.Z), 2.0 * Math.PI - angle);
		}

		/// <summary>The angle a rotation shows right now (after its damping).</summary>
		private static double ShownAngle(AnimatedObject o, int axis)
		{
			Damping d = RotationDamping(o, axis);
			return d != null ? d.CurrentAngle : Rotation(o, axis).LastResult;
		}

		/// <summary>Splits the handle's current matrix round its driving rotation: M = before * R(angle) * after, where
		/// "after" includes the later rotations and the object's placement.</summary>
		private static void SplitMatrix(CabHandle c, out Matrix4D before, out Matrix4D after)
		{
			AnimatedObject o = c.Object;
			before = Matrix4D.Identity;
			Matrix4D later = Matrix4D.Identity, all = Matrix4D.Identity;
			for (int k = 0; k < 3; k++)
			{
				if (Rotation(o, k) == null) continue;
				Matrix4D r = RotationMatrix(o, k, ShownAngle(o, k));
				all *= r;
				if (k < c.Axis) before *= r;
				else if (k > c.Axis) later *= r;
			}
			// placement = all^-1 * M; after = later * placement
			after = later * (Matrix4D.Invert(all) * CurrentMatrix(c));
		}

		/// <summary>Turn handle frame: the pivot and axis in the world, and the zero direction (towards the grip at position 0).</summary>
		private static void TurnFrame(CabHandle c, out Vector3 centre, out Vector3 axis, out Vector3 zero)
		{
			SplitMatrix(c, out Matrix4D before, out Matrix4D after);
			centre = ModelToWorld(after, Vector3.Zero);
			axis = Vector3.Normalize(DirectionToWorld(after, RotationDirection(c.Object, c.Axis)));
			Vector3 g0 = ModelToWorld(before * RotationMatrix(c.Object, c.Axis, c.Angle[0]) * after, c.GripLocal) - centre;
			g0 -= Vector3.Dot(g0, axis) * axis;
			zero = g0.NormSquared() > 1e-10 ? Vector3.Normalize(g0) : Vector3.Normalize(Vector3.Cross(axis, new Vector3(1, 0, 0)));
		}

		/// <summary>The grip's angle about the axis at every position, in the world frame HandAngle uses (unwrapped).</summary>
		private static void SampleWorldAngles(CabHandle c)
		{
			SplitMatrix(c, out Matrix4D before, out Matrix4D after);
			TurnFrame(c, out Vector3 centre, out Vector3 axis, out Vector3 b1);
			Vector3 b2 = Vector3.Cross(axis, b1);
			if (c.WorldAngle == null || c.WorldAngle.Length != c.Count) c.WorldAngle = new double[c.Count];
			double previous = 0;
			for (int i = 0; i < c.Count; i++)
			{
				Vector3 g = ModelToWorld(before * RotationMatrix(c.Object, c.Axis, c.Angle[i]) * after, c.GripLocal) - centre;
				double a = Math.Atan2(Vector3.Dot(g, b2), Vector3.Dot(g, b1));
				if (i > 0)
				{
					while (a - previous > Math.PI) a -= 2 * Math.PI;
					while (a - previous < -Math.PI) a += 2 * Math.PI;
				}
				c.WorldAngle[i] = a;
				previous = a;
			}
		}

		private static Vector3 ModelToWorld(Matrix4D m, Vector3 p)
		{
			double x = p.X, y = p.Y, z = -p.Z;
			return new Vector3(
				x * m.Row0.X + y * m.Row1.X + z * m.Row2.X + m.Row3.X,
				x * m.Row0.Y + y * m.Row1.Y + z * m.Row2.Y + m.Row3.Y,
				-(x * m.Row0.Z + y * m.Row1.Z + z * m.Row2.Z + m.Row3.Z));
		}

		private static Vector3 DirectionToWorld(Matrix4D m, Vector3 d)
		{
			double x = d.X, y = d.Y, z = -d.Z;
			return new Vector3(
				x * m.Row0.X + y * m.Row1.X + z * m.Row2.X,
				x * m.Row0.Y + y * m.Row1.Y + z * m.Row2.Y,
				-(x * m.Row0.Z + y * m.Row1.Z + z * m.Row2.Z));
		}

		/// <summary>The direction the cab faces: along the driver's car, pointing ahead.</summary>
		private static Vector3 CarForward(TrainBase train)
		{
			var car = train.Cars[train.DriverCar];
			Vector3 f = car.FrontAxle.Follower.WorldPosition - car.RearAxle.Follower.WorldPosition;
			// Which way along the car: the way the cab view faces (OpenBVE's camera, before the headset's turn).
			Vector3 view = Program.Renderer.Camera.AbsoluteDirection;
			if (f.NormSquared() < 1e-6)
			{
				f = view;
			}
			f = Vector3.Normalize(f);
			return Vector3.Dot(f, view) < 0 ? -f : f;
		}

		private static void Log(string message)
		{
			Program.FileSystem.AppendToLogFile(message);
		}
	}
}
