// OpenBVE VR: /vrstress=basics (DESIGN §17.44). On the pretend headset, what a player does first, one thing at a time, and each
// measured: the view goes where the head goes and turns as it turns, the sticks turn you and walk you the right way, the pause
// panel hangs in front of you and a click lands where the laser points, re-centring puts you back, you stand on the floor and sit
// in the seat, a button clicks and buzzes, and the handle follows the hand. The desktop self-test plays its made-up hands further
// in; here everything comes through the headset's own calls.
using System;
using System.Collections.Generic;
using System.Linq;
using LibRender2.Screens;
using LibRender2.Trains;
using OpenBveApi.Math;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static partial class VrStress
	{
		private static int right, wrong;

		private static void Is(bool good, string text, params object[] numbers)
		{
			text = string.Format(Inv, text, numbers);
			if (good) { right++; Log("ok   " + text); }
			else Problem("basics " + ++wrong, text);
		}

		/// <summary>Where the eyes were drawn from in the car you're in, and which way they looked (x to its right, y up, z ahead).</summary>
		private static void Eye(out Vector3 at, out Vector3 look)
		{
			TrainBase train = TrainManager.PlayerTrain;
			CarBase car = train.Cars[train.CameraCar];
			at = VrWalk.ToCar(car, VrRenderer.LastEye);
			VrWalk.Frame(car, out _, out Vector3 d, out Vector3 u, out Vector3 s);
			Vector3 f = VrRenderer.EarsTurned.Z;
			look = new Vector3(Vector3.Dot(f, s), Vector3.Dot(f, u), Vector3.Dot(f, d));
		}

		/// <summary>How far to the right this looks (degrees).</summary>
		private static double Right(Vector3 look) => Math.Atan2(look.X, look.Z) * 180.0 / Math.PI;

		private static double Turned(Vector3 from, Vector3 to)
		{
			double a = Right(to) - Right(from);
			return a > 180.0 ? a - 360.0 : a <= -180.0 ? a + 360.0 : a;
		}

		/// <summary>This way along the floor of the room, turned `degrees` to the right.</summary>
		private static Vector3 RightOf(Vector3 f, double degrees)
		{
			double a = degrees * Math.PI / 180.0;
			return f * Math.Cos(a) + new Vector3(-f.Z, 0.0, f.X) * Math.Sin(a);
		}

		private static double OffMm(Vector3 a, Vector3 b) => 1000.0 * (a - b).Norm();

		private static IEnumerable<bool> Basics()
		{
			TrainBase train = TrainManager.PlayerTrain;
			double scale = VrRenderer.PlayerScale;
			Hand turn = hands[VrComfort.TurnHand], walk = hands[VrComfort.WalkHand];
			foreach (Hand h in hands) { h.Open(); h.At = Rest(h); }
			foreach (bool _ in Wait(1.0)) yield return true;
			if (!VrWalk.Seated) { Log("this is for the driver's seat: nothing done."); yield break; }

			// ---- the head ----
			Eye(out Vector3 seat, out Vector3 straight);
			Is(Math.Abs(Right(straight)) < 0.5 && Math.Abs(straight.Y) < 0.01, "in the seat you look straight ahead ({0:0.0} degrees aside, {1:0.00} up).", Right(straight), straight.Y);
			Vector3 home = head.P;
			Vector3 at, look;
			double worst = 0.0;
			foreach (Vector3 d in new[] { new Vector3(0.2, 0.0, 0.0), new Vector3(0.0, 0.12, 0.0), new Vector3(0.0, 0.0, -0.25), new Vector3(-0.15, -0.1, 0.1) })
			{
				head.P = home + d;
				foreach (bool _ in Wait(0.1)) yield return true;
				Eye(out at, out _);
				worst = Math.Max(worst, OffMm(at, seat + scale * new Vector3(d.X, d.Y, -d.Z)));
			}
			Is(worst < 3.0, "the view goes with the head: right, up, ahead ({0:0.0} mm off at most, at {1:0} % size).", worst, scale * 100.0);
			head.P = home;
			head.Q = Facing(new Vector3(-1.0, 0.0, 0.0));
			foreach (bool _ in Wait(0.1)) yield return true;
			Eye(out _, out Vector3 left);
			head.Q = Facing(new Vector3(0.0, 0.5, -Math.Sqrt(0.75)));
			foreach (bool _ in Wait(0.1)) yield return true;
			Eye(out _, out Vector3 up);
			Is(Math.Abs(Right(left) + 90.0) < 0.5 && Math.Abs(up.Y - 0.5) < 0.01, "and turns with it: looking left {0:0.0} degrees, looking up {1:0.0}.", -Right(left), Math.Asin(Math.Max(-1.0, Math.Min(1.0, up.Y))) * 180.0 / Math.PI);
			head.Q = new Quat { W = 1.0 };

			// ---- the stick that turns ----
			head.P = home + new Vector3(0.25, 0.0, 0.1);
			foreach (bool _ in Wait(0.1)) yield return true;
			Eye(out Vector3 was, out Vector3 before);
			double snap = VrRenderer.SnapTurnDegrees > 0.0 ? VrRenderer.SnapTurnDegrees : 30.0, snapWas = VrRenderer.SnapTurnDegrees;
			VrRenderer.SnapTurnDegrees = snap;
			turn.StickX = 1f;
			foreach (bool _ in Wait(0.15)) yield return true;
			turn.StickX = 0f;
			foreach (bool _ in Wait(0.1)) yield return true;
			Eye(out at, out look);
			Is(Math.Abs(Turned(before, look) - snap) < 0.3 && OffMm(at, was) < 3.0, "the stick to the right turns you {0:0.0} degrees to the right, about your own head ({1:0.0} mm).", Turned(before, look), OffMm(at, was));
			turn.StickX = -1f;
			foreach (bool _ in Wait(1.0)) yield return true;
			turn.StickX = 0f;
			foreach (bool _ in Wait(0.1)) yield return true;
			Eye(out at, out look);
			Is(Math.Abs(Turned(before, look)) < 0.3 && OffMm(at, was) < 3.0, "to the left and held there, once back ({0:0.0} degrees left over).", Turned(before, look));
			VrRenderer.SnapTurnDegrees = 0.0;
			turn.StickX = 1f;
			double start = now;
			foreach (bool _ in Wait(0.5)) yield return true;
			double held = now - start;
			turn.StickX = 0f;
			foreach (bool _ in Wait(0.1)) yield return true;
			Eye(out at, out look);
			Is(Math.Abs(Turned(before, look) - 90.0 * held) < 12.0 && OffMm(at, was) < 3.0, "turning smoothly: {0:0} degrees in {1:0.00} s, about your own head ({2:0.0} mm).", Turned(before, look), held, OffMm(at, was));
			VrRenderer.SnapTurnDegrees = snap;
			bool lefty = VrComfort.LeftHanded;
			VrComfort.LeftHanded = !lefty;
			Eye(out _, out before);
			walk.StickX = 1f; // now this one turns
			foreach (bool _ in Wait(0.15)) yield return true;
			walk.StickX = 0f;
			foreach (bool _ in Wait(0.1)) yield return true;
			Eye(out _, out look);
			Is(Math.Abs(Turned(before, look) - snap) < 0.3, "with the sticks swapped the other one turns you ({0:0.0} degrees).", Turned(before, look));
			VrComfort.LeftHanded = lefty;
			VrRenderer.SnapTurnDegrees = snapWas;

			// ---- the headset's own re-centre, in the seat ----
			head.P = home + new Vector3(0.2, -0.05, -0.15);
			head.Q = Facing(RightOf(new Vector3(0.0, 0.0, -1.0), -35.0));
			foreach (bool _ in Wait(0.1)) yield return true;
			pretendEvent(6);
			foreach (bool _ in Wait(0.4)) yield return true;
			Eye(out at, out look);
			Is(OffMm(at, seat) < 3.0 && Math.Abs(Right(look)) < 0.5, "re-centred in the seat, you're in the middle of it, looking straight ahead ({0:0.0} mm, {1:0.0} degrees off).", OffMm(at, seat), Right(look));
			home = head.P;
			Vector3 front = Turn(head.Q, new Vector3(0.0, 0.0, -1.0));
			head.P = home + RightOf(front, 90.0) * 0.1;
			foreach (bool _ in Wait(0.1)) yield return true;
			Eye(out at, out _);
			Is(OffMm(at, seat + new Vector3(0.1 * scale, 0.0, 0.0)) < 3.0, "and your new right is the car's right ({0:0.0} mm off).", OffMm(at, seat + new Vector3(0.1 * scale, 0.0, 0.0)));
			head.P = home;

			// ---- the pause panel and the lasers ----
			foreach (Hand h in hands) h.At = Rest(h);
			hands[0].Menu = true;
			foreach (bool _ in Wait(0.1)) yield return true;
			hands[0].Menu = false;
			foreach (bool _ in Wait(0.2)) yield return true;
			double clockWas = Program.CurrentRoute.SecondsSinceMidnight;
			foreach (bool _ in Wait(0.3)) yield return true;
			Is(VrMenu.InGameOpen && Program.CurrentRoute.SecondsSinceMidnight == clockWas, "the menu button brings the pause panel and stops the clock.");
			VrMenu.PanelPoint(900.0, 500.0, out Vector3 middle);
			Vector3 to = InRoom(middle) - head.P;
			double aside = Math.Atan2(Vector3.Dot(to, RightOf(front, 90.0)), Vector3.Dot(to, front)) * 180.0 / Math.PI;
			Is(Math.Abs(aside) < 1.0 && to.Norm() > 0.8 && to.Norm() < 4.0 && Math.Abs(to.Y) < 0.6, "it hangs {0:0.0} m in front of you ({1:0.0} degrees aside, {2:0.00} m below your eyes).", to.Norm(), aside, -to.Y);
			worst = 0.0;
			foreach (Hand h in hands)
			{
				foreach (double[] p in new[] { new[] { 40.0, 40.0 }, new[] { 1760.0, 40.0 }, new[] { 40.0, 960.0 }, new[] { 1760.0, 960.0 }, new[] { 900.0, 500.0 } })
				{
					VrMenu.PanelPoint(p[0], p[1], out Vector3 point);
					h.OwnAim = true;
					h.Aim = new Pose { P = h.At.P, Q = Facing(InRoom(point) - h.At.P) };
					foreach (bool _ in Wait(0.06)) yield return true;
					worst = Math.Max(worst, VrMenu.PointedAt(h.H, out double px, out double py) ? Math.Max(Math.Abs(px - p[0]), Math.Abs(py - p[1])) : 9999.0);
				}
			}
			Is(worst < 2.0, "both hands' lasers meet it where they point ({0:0.0} of its 1800 pixels off at most).", worst);
			foreach (bool _ in Click(hands[1], VrMenu.Hit.Settings)) yield return true;
			bool settings = VrMenu.Shown == VrMenu.Page.Settings;
			foreach (bool _ in Wait(0.7)) yield return true;
			foreach (bool _ in Click(hands[0], VrMenu.Hit.Done)) yield return true;
			bool done = VrMenu.Shown == VrMenu.Page.Pause;
			foreach (bool _ in Wait(0.7)) yield return true;
			foreach (bool _ in Click(hands[1], VrMenu.Hit.Resume)) yield return true;
			foreach (bool _ in Wait(0.2)) yield return true;
			Is(settings && done && !VrMenu.InGameOpen && Program.Renderer.CurrentInterface == InterfaceType.Normal, "Settings, Done and Resume do what they say{0}{1}{2}.", settings ? "" : " (not Settings)", done ? "" : " (not Done)", VrMenu.InGameOpen ? " (not Resume)" : "");
			foreach (Hand h in hands) { h.Open(); h.At = Rest(h); }

			// ---- a finger on a button ----
			foreach (bool _ in MeasureTips()) yield return true;
			VrCabButtons.Button b = VrCabButtons.Buttons.Where(x => x.Placed && Near(x.Face, 1.2)).OrderBy(x => (ToRoom(x.Face) - head.P).Norm()).FirstOrDefault();
			if (b != null)
			{
				Hand h = hands[1];
				pretendStats(stats, stats.Length);
				long buzzes = Read(Stat.Buzzes);
				int clicks = b.Clicks;
				foreach (bool _ in Move(h, 0.3, () => TipAt(h, b.Face - b.Push * 0.05, b.Push))) yield return true;
				foreach (bool _ in Move(h, 0.3, () => TipAt(h, b.Face + b.Push * (2.0 * Math.Max(0.002, b.Def.Travel)), b.Push))) yield return true;
				bool pressed = b.Holder == 1;
				foreach (bool _ in Move(h, 0.3, () => TipAt(h, b.Face - b.Push * 0.05, b.Push))) yield return true;
				foreach (bool _ in Wait(0.3)) yield return true;
				pretendStats(stats, stats.Length);
				Is(pressed && b.Clicks == clicks + 1 && b.Holder < 0 && Read(Stat.Buzzes) > buzzes, "a fingertip pushes {0}: {1} click, felt in the hand ({2} buzzes).", b.Def.Name, b.Clicks - clicks, Read(Stat.Buzzes) - buzzes);
				h.At = Rest(h);
			}

			// ---- something that takes seconds: the headset goes on meanwhile (DESIGN §17.54) ----
			bool beside = VrRenderer.Meanwhile(() => System.Threading.Thread.Sleep(1000));
			Is(beside && VrRenderer.MeanwhileFrames > 50, "while something takes a second the headset goes on showing you the cab ({0} pictures in {1:0.0} s).", VrRenderer.MeanwhileFrames, VrRenderer.MeanwhileTook);
			yield return true;
			// ---- Windows makes the game wait for the desktop window's picture: that window gets fewer, and the headset goes on (DESIGN §17.54) ----
			if (VrRenderer.MirrorEvery > 0)
			{
				long pictures = frames;
				int had = VrRenderer.WindowPictures;
				VrRenderer.WindowHolds = 33;
				foreach (bool _ in Wait(3.0)) yield return true;
				VrRenderer.WindowHolds = 0;
				double each = (frames - pictures) / 3.0;
				had = VrRenderer.WindowPictures - had;
				foreach (bool _ in Wait(1.0)) yield return true; // (it goes without for 0.8 s at most)
				int again = VrRenderer.WindowPictures;
				foreach (bool _ in Wait(1.0)) yield return true;
				again = VrRenderer.WindowPictures - again;
				Is(had > 2 && each > (VrSteady.Enabled ? 48.0 : 60.0), "a desktop window that holds the game up gets fewer pictures ({0} in 3 s) while the headset goes on ({1:0} a second).", had, each);
				Is(again > 0.7 * 72.0 / VrRenderer.MirrorEvery, "and all of them again once it doesn't ({0} in a second).", again);
			}
			// a route set on the R142's display by a finger: its announcements are read in, for seconds
			if (VrRouteSystem.PageNow(train) == 0 && !VrProgram.Pages && OnDisplay(train) != null && VrRouteSystem.Nearest(train, out int line, out int number))
			{
				Hand h = hands[1];
				IEnumerable<bool> Tap(int button)
				{
					TouchElement z = OnDisplay(train)[button];
					foreach (bool _ in Move(h, 0.15, () => TipOn(h, z, -0.05))) yield return true;
					foreach (bool _ in Move(h, 0.08, () => TipOn(h, z, 0.0))) yield return true;
					foreach (bool _ in Wait(0.05)) yield return true;
					foreach (bool _ in Move(h, 0.12, () => TipOn(h, z, -0.05))) yield return true;
					foreach (bool _ in Wait(0.35)) yield return true;
				}
				// (the buttons as its Panel.animated.xml has them: VrSelfTestPrograms)
				foreach (bool _ in Tap(1)) yield return true;
				for (int i = 0; i < line; i++) foreach (bool _ in Tap(1)) yield return true;
				foreach (bool _ in Tap(0)) yield return true;
				for (int i = 0; i < number; i++) foreach (bool _ in Tap(6)) yield return true;
				int row = VrRouteSystem.Arrow(train);
				Is(VrRouteSystem.PageNow(train) == 2 && VrRouteSystem.LineNow(train) == line && row == number, "a fingertip finds line {0}'s route {1} on the operator display (page {2}, line {3}, the arrow at {4}).", line, number, VrRouteSystem.PageNow(train), VrRouteSystem.LineNow(train), row);
				foreach (bool _ in Tap(0)) yield return true;
				Is(VrRouteSystem.Status(train) == "Loading" && VrRenderer.MeanwhileTook > 0.0 && VrRenderer.MeanwhileFrames > 40.0 * VrRenderer.MeanwhileTook, "accepted, it's read in ({0:0.0} s) while the headset goes on ({1} pictures).", VrRenderer.MeanwhileTook, VrRenderer.MeanwhileFrames);
				VrRouteSystem.Hasten(train, 0.5);
				foreach (bool _ in Wait(1.5)) yield return true;
				Is(VrRouteSystem.PageNow(train) == 0 && VrRouteSystem.ProgramStops(train).Length > 0, "and then it's set ({0} stops, {1}).", VrRouteSystem.ProgramStops(train).Length, VrRouteSystem.Status(train));
				// (its plugin writes two lines for each stop then, for 10 s)
				long drawn = frames;
				int notes = MessageManager.TextualMessages.Count, shown = VrRenderer.MessagesShown();
				foreach (bool _ in Wait(3.0)) yield return true;
				Is((frames - drawn) / 3.0 > (VrSteady.Enabled ? 55.0 : 66.0), "the headset keeps its pace after that, with the plugin's {0} note(s) for the desktop window, {1} on it ({2:0} pictures a second).", notes, shown, (frames - drawn) / 3.0);
				h.Open();
				h.At = Rest(h);
			}

			// ---- the handle: forward is power, back is brake (D18) ----
			int main = Enumerable.Range(0, VrCabHandle.HandleCount).FirstOrDefault(i => VrCabHandle.HoldAt(i, 1, scale, out _, out _, out _, out _, out _, out string n) && n == "handle");
			if (train.AI == null && VrCabHandle.HoldAt(main, 1, scale, out _, out _, out _, out _, out _, out string name) && name == "handle")
			{
				Hand h = hands[1];
				Pose Grip()
				{
					VrCabHandle.HoldAt(main, 1, scale, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z, out _, out _);
					return FromWorld(p, x, y, z);
				}
				foreach (bool _ in Move(h, 0.4, Grip)) yield return true;
				foreach (bool _ in Close(h, 1f, 0.1)) yield return true;
				foreach (bool _ in Wait(0.2)) yield return true;
				bool holds = VrCabHandle.Holds(1);
				if (VrCabHandle.ToTurn(1)) // (the R160A's: turned to the window first)
				{
					Pose across = TurnedAt(main, h);
					foreach (bool _ in Move(h, 0.4, () => across)) yield return true;
					holds &= !VrCabHandle.ToTurn(1);
				}
				int brake = train.Handles.Brake.Driver;
				Pose from = h.At;
				foreach (bool _ in Move(h, 0.5, () => new Pose { P = from.P + front * 0.6, Q = from.Q })) yield return true;
				int power = train.Handles.Power.Driver, brakeThen = train.Handles.Brake.Driver;
				foreach (bool _ in Move(h, 0.8, () => new Pose { P = from.P - front * 0.6, Q = from.Q })) yield return true;
				int powerBack = train.Handles.Power.Driver, brakeBack = train.Handles.Brake.Driver;
				Is(holds && power > 0 && brakeThen == 0 && powerBack == 0 && brakeBack > 0, "pushed ahead the handle gives power {0} (brake {1}), pulled back brake {2} (power {3}); it stood at brake {4}.", power, brakeThen, brakeBack, powerBack, brake);
				h.Grip = 0f;
				foreach (bool _ in Wait(0.5)) yield return true;
				Is(!VrCabHandle.Holds(1) && train.Handles.Brake.Driver == brakeBack, "let go, the brake stays where it is.");
				h.Open();
				h.At = Rest(h);
			}
			else Log("(no one-handle cab: the handles are the self-test's)");

			// ---- on your feet ----
			foreach (bool _ in MoveHead(0.4, home + new Vector3(0.0, StandingUp - Sitting, 0.0), head.Q)) yield return true;
			walk.StickClick = true;
			foreach (bool _ in Wait(0.8)) yield return true;
			walk.StickClick = false;
			VrWalk.Map m = null;
			for (double until = now + 6.0; now < until && (m = VrWalk.MapOf(train, train.CameraCar)) == null;) yield return true;
			foreach (bool _ in Wait(0.3)) yield return true;
			Eye(out at, out look);
			if (m == null) { Is(false, "no floor to stand on was found."); yield break; }
			double tall = VrWalk.StandingEyeHeight * scale;
			Is(!VrWalk.Seated && Math.Abs(at.Y - m.Floor - tall) < 0.01, "standing, your eyes are {0:0.00} m over the floor ({1:0.00} m expected).", at.Y - m.Floor, tall);
			// how far the floor goes on this way, and the way with the most of it
			double Room(double x, double z, double degrees)
			{
				double a = degrees * Math.PI / 180.0, d = 0.0;
				while (d < 3.0 && m.Free(x + Math.Sin(a) * d, z + Math.Cos(a) * d)) d += 0.05;
				return d - 0.05;
			}
			double Best(double x, double z) => Enumerable.Range(0, 24).Select(i => 15.0 * i).OrderByDescending(d => Room(x, z, d)).First();
			void Along(double degrees) => head.Q = Facing(RightOf(Turn(head.Q, new Vector3(0.0, 0.0, -1.0)), degrees - Right(look)));
			// (you stand up in the seat: out of it first, to the nearest place with some floor ahead of it)
			// (and not right at the floor's edge: a picture's step took you over it now and then, and there was "nowhere to walk" from there)
			bool Clear(double x, double z) => m.Free(x, z) && m.Free(x - 0.08, z) && m.Free(x + 0.08, z) && m.Free(x, z - 0.08) && m.Free(x, z + 0.08);
			Vector3 spot = at;
			double nearest = double.MaxValue;
			for (int edges = 0; edges < 2 && nearest == double.MaxValue; edges++)
			{
				for (double x = -1.5; x <= 1.5; x += 0.1)
				{
					for (double z = -3.0; z <= 3.0; z += 0.1)
					{
						double d = Math.Sqrt(x * x + z * z);
						if (d >= nearest || !(edges == 0 ? Clear(at.X + x, at.Z + z) : m.Free(at.X + x, at.Z + z)) || Room(at.X + x, at.Z + z, Best(at.X + x, at.Z + z)) < 0.7) continue;
						nearest = d;
						spot = at + new Vector3(x, 0.0, z);
					}
				}
			}
			if (nearest < double.MaxValue)
			{
				double toGo = nearest;
				for (double until = now + 5.0; now < until && (toGo > 0.05 || !m.Free(at.X, at.Z));) // (the last bit of the seat isn't floor)
				{
					Along(Math.Atan2(spot.X - at.X, spot.Z - at.Z) * 180.0 / Math.PI);
					walk.StickY = toGo > 0.3 ? 1f : 0.45f;
					yield return true;
					Eye(out at, out look);
					toGo = Math.Sqrt((spot.X - at.X) * (spot.X - at.X) + (spot.Z - at.Z) * (spot.Z - at.Z));
				}
				walk.StickY = 0f;
				foreach (bool _ in Wait(0.2)) yield return true;
				Eye(out at, out look);
				Is(toGo < 0.4, "the stick takes you out of the seat, {0:0.00} m to where there's floor ({1:0.00} m short of it).", nearest, toGo);
			}
			double way = Best(at.X, at.Z), room = Room(at.X, at.Z, way);
			double speed = VrRenderer.WalkSpeed, time = Math.Min(1.0, (room - 0.1) / speed);
			if (time < 0.15) Is(false, "there's nowhere to walk from the seat ({0:0.00} m at most).", room);
			else
			{
				Along(way);
				foreach (bool _ in Wait(0.1)) yield return true;
				Eye(out was, out look);
				double begun = now;
				walk.StickY = 1f;
				foreach (bool _ in Wait(time)) yield return true;
				walk.StickY = 0f;
				double took = now - begun;
				foreach (bool _ in Wait(0.2)) yield return true;
				Eye(out at, out _);
				Vector3 went = at - was;
				double off = Math.Atan2(went.X, went.Z) * 180.0 / Math.PI - Right(look), far = Math.Sqrt(went.X * went.X + went.Z * went.Z);
				off = Math.Abs(off) > 180.0 ? 360.0 - Math.Abs(off) : Math.Abs(off);
				Is(off < 4.0 && Math.Abs(far / took - speed) < 0.15 * speed && Math.Abs(went.Y) < 0.003, "pushed ahead, the stick walks you where you look ({0:0.0} degrees off) at {1:0.00} m/s ({2:0.00} set).", off, far / took, speed);
				walk.StickY = -1f;
				begun = now;
				foreach (bool _ in Wait(time)) yield return true;
				walk.StickY = 0f;
				double longer = Math.Abs(now - begun - took); // (it's whole pictures, each way: one more or less is 3 to 6 cm)
				foreach (bool _ in Wait(0.2)) yield return true;
				Eye(out at, out _);
				double astray = Math.Sqrt((at.X - was.X) * (at.X - was.X) + (at.Z - was.Z) * (at.Z - was.Z));
				Is(astray < 0.12 + speed * longer, "and pulled back, back again ({0:0.00} m off, {1:0} ms longer or shorter).", astray, 1000.0 * longer);
			}

			// ---- re-centred on your feet, and down in the seat again ----
			head.P += RightOf(Turn(head.Q, new Vector3(0.0, 0.0, -1.0)), 40.0) * 0.1;
			foreach (bool _ in Wait(0.1)) yield return true;
			Eye(out was, out _);
			pretendEvent(6);
			foreach (bool _ in Wait(0.4)) yield return true;
			Eye(out at, out look);
			Is(OffMm(new Vector3(at.X, 0.0, at.Z), new Vector3(was.X, 0.0, was.Z)) < 5.0 && Math.Abs(at.Y - m.Floor - tall) < 0.01, "re-centred on your feet, you stay where you stand ({0:0.0} mm), {1:0.00} m over the floor.", OffMm(new Vector3(at.X, 0.0, at.Z), new Vector3(was.X, 0.0, was.Z)), at.Y - m.Floor);
			foreach (bool _ in MoveHead(0.4, head.P + new Vector3(0.0, Sitting - StandingUp, 0.0), head.Q)) yield return true;
			walk.StickClick = true;
			foreach (bool _ in Wait(0.8)) yield return true;
			walk.StickClick = false;
			foreach (bool _ in Wait(0.3)) yield return true;
			Eye(out at, out look);
			Is(VrWalk.Seated && OffMm(at, seat) < 3.0 && Math.Abs(Right(look)) < 0.5, "sat down again, you're back in the seat, looking straight ahead ({0:0.0} mm, {1:0.0} degrees off).", OffMm(at, seat), Right(look));

			// ---- X and A: the doors ----
			bool mine = !VrConductor.Active && !VrAiConductor.HasDoors;
			for (int side = 0; side < 2; side++)
			{
				if (side == 0 && Environment.GetEnvironmentVariable("PRETEND_CONTROLLER") == "vive") continue; // (wands have one button each, and the left one pauses)
				bool Open() => train.Cars.Any(c => c.Doors[side].AnticipatedOpen || c.Doors[side].State > 0.0);
				bool openWas = Open();
				hands[side].Primary = true;
				foreach (bool _ in Wait(0.15)) yield return true;
				hands[side].Primary = false;
				foreach (bool _ in Wait(openWas ? 12.0 : 0.6)) yield return true;
				Is(Open() == (mine ? !openWas : openWas), "{0} {1} the {2} doors{3}.", side == 0 ? "X" : "A", Open() == openWas ? "leaves" : openWas ? "shuts" : "opens", side == 0 ? "left" : "right", mine ? "" : ", which are the conductor's");
				if (!mine || openWas) continue;
				foreach (bool _ in Wait(7.0)) yield return true; // (until they're open: before that OpenBVE opens them again)
				hands[side].Primary = true; // and shut again
				foreach (bool _ in Wait(0.15)) yield return true;
				hands[side].Primary = false;
				foreach (bool _ in Wait(12.0)) yield return true;
				Is(!Open(), "and pressed again, shuts them.");
			}
			Log("basics: " + right + " right, " + wrong + " wrong.");
		}
	}
}
