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
		private const float GripOn = 0.60f, GripOff = 0.20f;
		/// <summary>The grip must stay open this long (seconds) before the hand lets go: the Touch grip sensor dips for
		/// a moment when you push the controller.</summary>
		private const double LetGoDelay = 0.15;
		/// <summary>Letting go of a combined handle in power puts it back to neutral (D19; the NTT deadman is a floor pedal).
		/// Letting go of an SMEE master controller in P1-P3 springs it back to off: its deadman is built in (D20).
		/// Brake handles and the reverser stay where they are let go.</summary>
		internal static bool ReturnToNeutral = true;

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
			internal Vector3 LastHand;      // push: hand position measured from the pivot
			internal double LastHandAngle;  // turn: hand angle about the axis
			internal int Direction = 1;     // push: +1 if hand forward = higher position
			internal double KeyAcross = 1;  // reverser key: thumb on top (+1) or underneath (-1), chosen at the grab
			internal double KeyAlong = 1;   // reverser key: hand past the bow (+1) or over the key towards its pivot (-1)
			internal string Name => Role == Role.Combined ? "handle" : Role == Role.Power ? "master controller" : Role == Role.Brake ? "brake handle" : "reverser";
		}

		private static TrainBase scannedTrain;
		private static readonly List<CabHandle> handles = new List<CabHandle>();
		private static bool scanFailedLogged;
		private static readonly CabHandle[] holding = new CabHandle[2];
		private static readonly bool[] gripWasDown = new bool[2];
		private static readonly double[] openFor = new double[2];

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
				ReleaseButtons();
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
				bool down;
				if (!gripWasDown[h])
				{
					down = s.PoseValid && s.Grip > GripOn;
					openFor[h] = 0.0;
				}
				else if (s.PoseValid && s.Grip > GripOff)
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
				if (!s.PoseValid)
				{
					LetGo(h, true);
					continue;
				}
				gripToWorld(s.Px, s.Py, s.Pz, s.Qx, s.Qy, s.Qz, s.Qw, out Vector3 p, out Vector3 hx, out Vector3 hy, out Vector3 hz);
				// where the thumb and finger meet: a reverser key is taken and turned there, not at the palm
				VrHands.KeyPinchAt(h, p, hx, hy, hz, playerScale, out Vector3 pinch, out _, out _);
				if (holding[h] != null && !down)
				{
					LetGo(h, true);
					continue;
				}
				if (pressed && holding[h] == null)
				{
					CabHandle best = Nearest(p, pinch, playerScale, out string miss);
					if (best != null)
					{
						if (best.Holder >= 0) LetGo(best.Holder, false); // the other hand takes over; the handle stays put
						Grab(h, best, HandPoint(best, p, pinch), forward);
						if (best.Role == Role.Reverser) ChooseKeyHold(best, h, playerScale, hx, hy, hz);
						input.Vibrate(h, 0.25f, 0.02);
					}
					else if (miss != null)
					{
						Log("VR: " + (h == 0 ? "left" : "right") + " grip " + miss + ".");
					}
				}
				CabHandle held = holding[h];
				if (held == null)
				{
					continue;
				}
				Matrix4D m = CurrentMatrix(held);
				Vector3 hp = HandPoint(held, p, pinch);
				double index = held.Motion == Motion.Push ? PushIndex(held, m, hp, forward) : TurnIndex(held, m, hp);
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
					input.Vibrate(h, hardStop ? 0.75f : 0.35f, hardStop ? 0.04 : 0.015);
				}

				// The hand rides on the handle: overhand, palm down on it, the fist closed round its bar or arm.
				// Grip space: x = palm-out axis, z = the fist's axis (thumb towards -z); the left hand is the right
				// mirrored in x. OpenBVE's world is left-handed, so y = x cross z keeps the controllers' handedness.
				Vector3 up = Vector3.Normalize(DirectionToWorld(m, new Vector3(0, 1, 0)));
				Vector3 bar = Vector3.Normalize(DirectionToWorld(m, held.BarLocal));
				Vector3 gx = h == 1 ? up : -up;
				Vector3 gz = h == 1 ? bar : -bar;
				Vector3 gy = Vector3.Cross(gx, gz);
				if (Vector3.Dot(gy, forward) > 0)
				{
					// fingers (-y) over the far side of the bar, away from the driver
					gz = -gz;
					gy = -gy;
				}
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

				if (UsesStick(h))
				{
					// The reverser sits on the master controller: flick this hand's stick forward or back.
					UpdateReverser(input, h, s.StickY);
				}
			}

			// Doors: X opens/closes the left side, A the right side (OpenBVE's door keys). Not with an AI conductor: the
			// doors are theirs (VrAiConductor).
			VrHandState leftHand = input.Hand(0), rightHand = input.Hand(1);
			bool ownDoors = !VrAiConductor.Active;
			SetDoorButton(input, 0, OpenBveApi.Interface.Translations.Command.DoorsLeft, ownDoors && leftHand.PoseValid && leftHand.Primary && !leftHand.Secondary);
			SetDoorButton(input, 1, OpenBveApi.Interface.Translations.Command.DoorsRight, ownDoors && rightHand.PoseValid && rightHand.Primary && !(VrComfort.LeftHanded && rightHand.Secondary));
		}

		/// <summary>The handle a grip here takes: a reverser key when the pinch is on it (anywhere along it), else the nearest
		/// grip within reach of the palm. When none, what was nearest and how far, for the log (null if nothing was near).</summary>
		private static CabHandle Nearest(Vector3 palm, Vector3 pinch, double scale, out string miss)
		{
			miss = null;
			foreach (CabHandle c in handles)
			{
				if (c.Role == Role.Reverser && KeyDistance(c, pinch) < KeyReach * scale) return c;
			}
			CabHandle best = null, near = null;
			double bestDistance = GrabReach * scale, nearDistance = 0, nearReach = 0, nearExcess = double.MaxValue;
			foreach (CabHandle c in handles)
			{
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
			Vector3 a = ModelToWorld(m, Vector3.Zero), b = ModelToWorld(m, c.GripLocal);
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
				foreach (double along in new[] { 1.0, -1.0 })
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
			Log("VR: the hand pinches the reverser key with the thumb " + (c.KeyAcross > 0 ? "on top" : "underneath") + ", " + (c.KeyAlong > 0 ? "past the key's end" : "over the key") + ".");
		}

		// ---- moving a held handle ----

		/// <summary>Push lever: forward/back hand travel, measured from the handle's pivot (which rides with the train;
		/// measured in the world, the train's own motion would read as the hand pushing).</summary>
		private static double PushIndex(CabHandle c, Matrix4D m, Vector3 hand, Vector3 forward)
		{
			Vector3 fromPivot = hand - ModelToWorld(m, Vector3.Zero);
			c.Travel += c.Direction * Vector3.Dot(fromPivot - c.LastHand, forward);
			c.LastHand = fromPivot;
			c.Travel = Math.Max(0.0, Math.Min((c.Count - 1) * NotchSpacing, c.Travel));
			return c.Travel / NotchSpacing;
		}

		/// <summary>Turn handle: the hand's swing about the handle's axis, matched against the sampled position angles.</summary>
		private static double TurnIndex(CabHandle c, Matrix4D m, Vector3 hand)
		{
			double a = HandAngle(c, hand);
			double d = a - c.LastHandAngle;
			while (d > Math.PI) d -= 2 * Math.PI;
			while (d < -Math.PI) d += 2 * Math.PI;
			c.LastHandAngle = a;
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

		private static void Grab(int h, CabHandle c, Vector3 hand, Vector3 forward)
		{
			holding[h] = c;
			c.Holder = h;
			Matrix4D m = CurrentMatrix(c);
			if (c.Motion == Motion.Push)
			{
				c.LastHand = hand - ModelToWorld(m, Vector3.Zero);
				c.Travel = c.Position * NotchSpacing;
			}
			else
			{
				SampleWorldAngles(c);
				c.LastHandAngle = HandAngle(c, hand);
				c.Travel = c.WorldAngle[c.Position];
			}
			Log("VR: " + (h == 0 ? "left" : "right") + " hand on the " + c.Name + " at " + PositionName(TrainManager.PlayerTrain, c, c.Position) + ".");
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
			if (reverserFlick[h] != 0)
			{
				reverserFlick[h] = 0;
				VrCabControls.Set(OpenBveApi.Interface.Translations.Command.ReverserForward, false);
				VrCabControls.Set(OpenBveApi.Interface.Translations.Command.ReverserBackward, false);
			}
			TrainBase train = TrainManager.PlayerTrain;
			string what = "";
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

		private static void SetDoorButton(VrInput input, int h, OpenBveApi.Interface.Translations.Command command, bool down)
		{
			if (down == doorHeld[h])
			{
				return;
			}
			doorHeld[h] = down;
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

		private static int BrakeNotches(TrainBase t) => t.Handles.Brake.MaximumNotch;
		private static int HoldSlots(TrainBase t) => t.Handles.HasHoldBrake ? 1 : 0;
		private static int NeutralIndex(TrainBase t) => 1 + BrakeNotches(t) + HoldSlots(t);

		private static int PositionCount(TrainBase t, Role r)
		{
			switch (r)
			{
				case Role.Combined: return NeutralIndex(t) + 1 + t.Handles.Power.MaximumNotch;
				case Role.Power: return t.Handles.Power.MaximumNotch + 1;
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
				if (c.Motion == Motion.Push)
				{
					// 2. Hand travel: k notches' worth forward reads k notches up.
					Vector3 pivot = ModelToWorld(m, Vector3.Zero);
					Vector3 hand = ModelToWorld(m, c.GripLocal);
					c.LastHand = hand - pivot;
					c.Travel = start * NotchSpacing;
					for (int k = 1; k <= 2 && start + k < c.Count; k++)
					{
						double index = PushIndex(c, m, hand + forward * (k * NotchSpacing), forward);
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
					c.LastHandAngle = HandAngle(c, Grip(c.Angle[start]));
					c.Travel = c.WorldAngle[start];
					double index = start;
					for (int step = 1; step <= 20; step++)
					{
						double a = c.Angle[start] + (c.Angle[i] - c.Angle[start]) * step / 20.0;
						index = TurnIndex(c, m, Grip(a));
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
			if (o?.States == null || o.CurrentState < 0 || o.CurrentState >= o.States.Length) return null;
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
			c.Motion = role == Role.Combined && axis == 0 ? Motion.Push : Motion.Turn;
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
