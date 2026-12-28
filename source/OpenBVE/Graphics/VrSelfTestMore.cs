// OpenBVE VR: the rest of the self-test (VrSelfTest). The run watches itself: an error, a stage that hangs or a part that
// was never made is a failure, and what was left out is in the last line. Then the checks for the bugs the review of
// 2026-12-23 found (DESIGN §17.44).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using LibRender2.Textures;
using LibRender2.Trains;
using OpenBveApi.Colors;
using OpenBveApi.Interface;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Runtime;
using OpenBveApi.Textures;
using OpenBveVr.Pack;
using OpenTK.Graphics.OpenGL;
using TrainManager.Car;
using TrainManager.Trains;
using Path = System.IO.Path;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static partial class VrSelfTest
	{
		private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
		private static int checks;
		private static readonly List<string> skipped = new List<string>();
		private static int guarded = int.MinValue;
		private static bool ended;
		private static readonly System.Diagnostics.Stopwatch inStage = new System.Diagnostics.Stopwatch();

		/// <summary>The crew's radio (VrRadio, DESIGN §17.51): made-up hands take it off the belt, talk, hand it over and let go; then
		/// pictures of it on the belt and in each hand.</summary>
		private static void RadioChecks(TrainBase train)
		{
			var cam = Program.Renderer.Camera;
			OpenBveApi.Graphics.CameraRestrictionMode cab = train.Cars[train.DriverCar].CameraRestrictionMode;
			if (!VrConductor.Active && cab != OpenBveApi.Graphics.CameraRestrictionMode.NotAvailable && cab != OpenBveApi.Graphics.CameraRestrictionMode.Restricted3D)
			{
				Check(!VrRadio.Made, "a flat cab has no radio.");
				return;
			}
			Check(VrRadio.Made, "the crew's radio was made for this train.");
			if (!VrRadio.Made) return;
			Vector3 head = cam.AbsolutePosition, right = cam.AbsoluteSide, back = -cam.AbsoluteDirection, up = cam.AbsoluteUp;
			int keyHip = VrKey.Hip;
			bool wasOn = VrRadio.Enabled;
			VrRadio.Enabled = true;
			void Run(int n)
			{
				for (int i = 0; i < n; i++) VrRadio.Update(null, null, head, right, back, up, 1.0, 1.0 / 72.0);
			}
			void Hold(int g, Vector3 o, Vector3 x, Vector3 y, Vector3 z, double grip, double trigger)
			{
				VrRadio.GripFor(g, o, x, y, z, 1.0, out Vector3 p, out Vector3 gx, out Vector3 gy, out Vector3 gz);
				VrRadio.Fake[g] = new VrRadio.FakeHand { Position = p, X = gx, Y = gy, Z = gz, Grip = grip, Trigger = trigger };
			}
			string Name(int g) => g == 0 ? "left" : "right";
			int ci = Math.Max(0, Math.Min(train.Cars.Length - 1, train.CameraCar));
			CarBase car = train.Cars[ci];
			void Picture(string name, Vector3 from, Vector3 to)
			{
				Vector3 eye = VrWalk.ToCar(car, from);
				View(train, ci, eye, VrWalk.ToCar(car, to) - eye, name);
			}

			VrRadio.Fake[0] = VrRadio.Fake[1] = null;
			Run(2);
			Vector3 belt = VrRadio.Position, bx = VrRadio.Right, by = VrRadio.Up, bz = VrRadio.Into;
			VrKey.Belt(VrKey.Hip, head, right, back, up, 1.0, out Vector3 keyAt, out _, out _, out _);
			Check(VrRadio.Holder < 0 && VrRadio.Hip == 1 - VrKey.Hip && (belt - keyAt).Norm() > 0.25 && Vector3.Dot(by, up) > 0.99 && VrRadio.Says == "STANDBY",
				"the radio hangs upright at the " + Name(VrRadio.Hip) + " hip, " + (belt - keyAt).Norm().ToString("0.00", Inv) + " m from the door key's place, its screen at " + VrRadio.Says + ".");
			int h = VrRadio.Hip, other = 1 - h;
			Hold(h, belt + by * 0.60, bx, by, bz, 0.0, 0.0); Run(2);
			Picture("radio-belt", head - back * 0.05, belt);

			// off the belt: not by a hand that closes 30 cm away, nor by an open one
			Hold(h, belt + by * 0.30, bx, by, bz, 0.0, 0.0); Run(3);
			Hold(h, belt + by * 0.30, bx, by, bz, 1.0, 0.0); Run(5);
			bool far = VrRadio.Holder >= 0;
			int taps = VrGrip.Taps;
			Hold(h, belt, bx, by, bz, 0.0, 0.0); Run(20);
			bool open = VrRadio.Holder >= 0;
			Check(VrGrip.Taps == taps + 1, "an open hand feels one light tap when it comes to the radio on the belt (" + (VrGrip.Taps - taps) + ").");
			Hold(h, belt, bx, by, bz, 1.0, 0.0); Run(2);
			Check(!far && !open && VrRadio.Holder == h, "a hand that closes on the radio takes it off the belt" + (far ? " (one 30 cm away did too)" : open ? " (an open one did too)" : VrRadio.Holder != h ? " (it didn't)" : "") + ".");

			// in the hand, in front of the eyes, its front towards them
			Vector3 at = head - back * 0.30 - up * 0.05, rz = Vector3.Normalize(at - head), rx = Vector3.Normalize(Vector3.Cross(up, rz)), ry = Vector3.Cross(rz, rx);
			Hold(h, at, rx, ry, rz, 1.0, 0.0); Run(2);
			VrRadio.FakeHand f = VrRadio.Fake[h].Value;
			Vector3 palm = f.X * (h == 0 ? 1.0 : -1.0); // the way the palm faces (OpenXR's grip: x goes into a right palm)
			double turned = Vector3.Dot(Vector3.Cross(VrRadio.Right, VrRadio.Up), VrRadio.Into);
			Check((VrRadio.Position - at).Norm() < 1e-6 && Vector3.Dot(-VrRadio.Into, palm) > 0.999 && Vector3.Dot(VrRadio.Up, -f.Z) > 0.999 && Math.Abs(turned - 1.0) < 1e-6,
				"in the hand it stands upright, its front the way the palm faces, and isn't mirrored (" + ((VrRadio.Position - at).Norm() * 1000).ToString("0", Inv) + " mm off, handedness " + turned.ToString("0.00", Inv) + ").");
			for (int g = 0; g < 2; g++)
			{
				double off = VrRadio.FingerFromButton(g);
				Check(off < 0.014, "the " + (g == 0 ? "left hand's thumb" : "right hand's index finger") + " lies on the talk button (its bone " + (off * 1000).ToString("0", Inv) + " mm from it).");
			}

			// the talk button: in with the trigger, the light, the screen; out again
			int talks = VrRadio.Talks;
			Hold(h, at, rx, ry, rz, 1.0, 1.0); Run(2);
			bool on = VrRadio.Talking && VrRadio.Talks == talks + 1 && VrRadio.Says == "TALKING" && VrRadio.Lit && Math.Abs(VrRadio.ButtonIn - VrRadio.Press) < 1e-6;
			Hold(h, at, rx, ry, rz, 1.0, 0.45); Run(2);
			bool stays = VrRadio.Talking;
			Hold(h, at, rx, ry, rz, 1.0, 0.0); Run(2);
			bool quiet = !VrRadio.Talking && VrRadio.Says == "STANDBY" && !VrRadio.Lit && Math.Abs(VrRadio.ButtonIn) < 1e-6;
			Check(on && stays && quiet, "the trigger works the talk button: the button in, the red light on, TALKING on the screen, and back when it's let go of" + (on ? "" : " (it didn't come on)") + (stays ? "" : " (it dropped out half way)") + (quiet ? "" : " (it stayed on)") + ".");
			string common = Path.Combine(Path.Combine(Program.FileSystem.DataFolder, "VrKit"), "Common");
			Check(File.Exists(Path.Combine(common, "RadioTalk.wav")) && File.Exists(Path.Combine(common, "RadioOver.wav")), "the radio's two sounds are there.");

			// from hand to hand
			Hold(other, at, rx, ry, rz, 0.0, 0.0); Run(2);
			Hold(other, at, rx, ry, rz, 1.0, 0.0); Run(2);
			Check(VrRadio.Holder == other && VrGrip.Busy(other) && !VrGrip.Busy(h), "the " + Name(other) + " hand takes it from the " + Name(h) + ", and can't take anything else then.");

			// let go at the other hip: it hangs there, the key at this one
			VrRadio.Fake[h] = null;
			VrRadio.Belt(other, head, right, back, up, 1.0, out Vector3 there, out Vector3 tx, out Vector3 ty, out Vector3 tz);
			Hold(other, there, tx, ty, tz, 1.0, 0.0); Run(2);
			Hold(other, there, tx, ty, tz, 0.0, 0.0); Run(20);
			Check(VrRadio.Holder < 0 && VrRadio.Hip == other && VrKey.Hip == h && (VrRadio.Position - there).Norm() < 1e-6, "let go at the " + Name(other) + " hip it hangs there, and the door key's place is the " + Name(h) + " one.");

			// taken with the trigger already in; the pause panel; a hand that's lost
			Hold(other, there, tx, ty, tz, 1.0, 1.0); Run(5);
			bool silent = VrRadio.Holder == other && !VrRadio.Talking;
			Hold(other, there, tx, ty, tz, 1.0, 0.0); Run(2);
			Hold(other, there, tx, ty, tz, 1.0, 1.0); Run(2);
			bool speaks = VrRadio.Talking;
			VrRadio.HandsOff();
			Run(5);
			bool paused = !VrRadio.Talking && VrRadio.Holder == other;
			VrRadio.Fake[other] = null;
			Run(2);
			Check(silent && speaks && paused && VrRadio.Holder < 0 && !VrRadio.Talking,
				"taken with the trigger in it stays quiet until that is let go of, the pause panel ends the talking, and a lost hand drops it" + (silent ? "" : " (it talked at once)") + (speaks ? "" : " (it never talked)") + (paused ? "" : " (the pause panel didn't end it)") + ".");

			// turned off in Settings
			VrRadio.Enabled = false;
			Hold(other, there, tx, ty, tz, 0.0, 0.0); Run(3);
			Hold(other, there, tx, ty, tz, 1.0, 0.0); Run(3);
			bool gone = VrRadio.Holder < 0 && (VrRadio.Position - head).Norm() > 500.0;
			VrRadio.Enabled = true;
			VrRadio.Fake[other] = null;
			Run(2);
			Check(gone && (VrRadio.Position - head).Norm() < 1.0, "turned off in Settings it's gone, and turned on it's back on the belt.");

			// pictures: in each hand from the front; talking, from the side the button is on
			for (int g = 0; g < 2; g++)
			{
				VrRadio.Fake[1 - g] = null;
				Hold(g, VrRadio.Position, VrRadio.Right, VrRadio.Up, VrRadio.Into, 0.0, 0.0); Run(20);
				Hold(g, VrRadio.Position, VrRadio.Right, VrRadio.Up, VrRadio.Into, 1.0, 0.0); Run(2);
				Hold(g, at, rx, ry, rz, 1.0, 0.0); Run(2);
				VrRadio.FakeHand k = VrRadio.Fake[g].Value;
				VrHands.ShowOnRadio(g, k.Position, k.X, k.Y, k.Z);
				Picture("radio-" + Name(g), head, at + ry * 0.03);
				Hold(g, at, rx, ry, rz, 1.0, 1.0); Run(2);
				Picture("radio-" + Name(g) + "-talking", at - rx * 0.20 - rz * 0.20 + ry * 0.08, at + ry * 0.02);
				VrHands.HideForPicture(g);
			}
			VrRadio.Fake[0] = VrRadio.Fake[1] = null;
			Run(2);
			PutDownChecks(train, ci, head, right, back, up, Hold, Run, Picture);
			VrRadio.Fake[0] = VrRadio.Fake[1] = null;
			VrKey.Hip = keyHip;
			Run(1);
			VrRadio.Enabled = wasOn;
		}

		/// <summary>It was left standing on the table, there in the car's frame.</summary>
		private static Vector3? radioLeft;

		/// <summary>The radio put down in the cab: standing on the table and lying on it, up against the panel and the window, on the
		/// ledge under that; taken again; and back on the belt when it's let go of in the air. It's left on the table (RadioRides).</summary>
		private static void PutDownChecks(TrainBase train, int ci, Vector3 head, Vector3 right, Vector3 back, Vector3 up,
			Action<int, Vector3, Vector3, Vector3, Vector3, double, double> hold, Action<int> run, Action<string, Vector3, Vector3> picture)
		{
			// (all in the car's frame: u up, f the way you look, r to your right)
			CarBase car = train.Cars[ci];
			Vector3 eye = VrWalk.ToCar(car, head), u = new Vector3(0.0, 1.0, 0.0), f = VrWalk.ToCar(car, head - back) - eye;
			f.Y = 0.0;
			f = Vector3.Normalize(f);
			Vector3 r = Vector3.Cross(u, f);
			radioLeft = null;
			VrWalk.Place(train, ci); // (without a headset the other cars aren't shown, and their models are anywhere)
			VrSurface.Reset();
			VrSurface.Near(train, ci, eye, true);
			Check(VrSurface.Car == ci && VrSurface.Count > 100, "what you can put the radio down on is known (" + VrSurface.Count + " triangles in car " + (VrSurface.Car + 1) + ").");

			Vector3 W(Vector3 c) => VrWalk.FromCar(car, c);
			Vector3 D(Vector3 c) => Vector3.Normalize(VrWalk.FromCar(car, eye + c) - head);
			Vector3 At() => VrWalk.ToCar(car, VrRadio.Position);
			Vector3 Axis(Vector3 w) => VrWalk.ToCar(car, VrRadio.Position + w) - At();
			string Mm(double m) => (m * 1000.0).ToString("0.0", Inv) + " mm";
			bool Clear(Vector3 from, Vector3 to) => !VrSurface.Hit(from, Vector3.Normalize(to - from), (to - from).Norm(), out _, out _);
			VrRadio.Belt(0, head, right, back, up, 1.0, out Vector3 hip0, out _, out _, out _);
			VrRadio.Belt(1, head, right, back, up, 1.0, out Vector3 hip1, out _, out _, out _);
			double ByHip(Vector3 c) => Math.Min((W(c) - hip0).Norm(), (W(c) - hip1).Norm());
			void Take(int g)
			{
				hold(g, VrRadio.Position, VrRadio.Right, VrRadio.Up, VrRadio.Into, 0.0, 0.0); run(20);
				hold(g, VrRadio.Position, VrRadio.Right, VrRadio.Up, VrRadio.Into, 1.0, 0.0); run(2);
			}
			void Bring(Vector3 o, Vector3 y, Vector3 z, double grip, int n)
			{
				hold(1, W(o), D(Vector3.Cross(y, z)), D(y), D(z), grip, 0.0);
				run(n);
			}
			void Put(Vector3 o, Vector3 y, Vector3 z)
			{
				if (VrRadio.Holder != 1) Take(1);
				Bring(o, y, z, 1.0, 3);
				Bring(o, y, z, 0.0, 20);
			}
			// as you see it: from your own eyes, or from behind it if they are over it or ahead of it (the R142's seat)
			void Look(string name)
			{
				Vector3 at = At() + u * 0.03, from = eye;
				if (Vector3.Dot(at - eye, f) < 0.35)
				{
					for (double b = 0.60; b > 0.25; b -= 0.05)
					{
						from = at - f * b + u * (0.45 * b);
						if (Clear(from, at - f * 0.05 + u * 0.05)) break;
					}
				}
				picture(name, W(from), W(at));
			}

			// what's flat within reach, in sight, with room for it to stand: level by level, the highest first
			CarSection interior = !VrConductor.Active && ci == train.DriverCar && car.CarSections.TryGetValue(CarSectionType.Interior, out CarSection cab) ? cab : null;
			List<KeyValuePair<Vector3, double>> handles = VrOneBody.MovingControls(car, interior);
			bool Room(Vector3 spot, Vector3 n)
			{
				for (int i = 0; i < 4; i++)
				{
					Vector3 c = spot + r * ((i & 1) == 0 ? -0.03 : 0.03) + f * ((i & 2) == 0 ? -0.015 : 0.015);
					c.Y -= ((c.X - spot.X) * n.X + (c.Z - spot.Z) * n.Z) / n.Y;
					if (!VrSurface.Hit(c + n * 0.02, -n, 0.03, out double d, out _) || Math.Abs(d - 0.02) > 0.004) return false;
				}
				if (!Clear(spot + u * 0.02, spot + u * 0.25) || !Clear(eye, spot + u * 0.06)) return false;
				for (int w = 0; w < 8; w++)
				{
					Vector3 way = (f * Math.Cos(w * Math.PI / 4.0) + r * Math.Sin(w * Math.PI / 4.0)) * 0.045;
					if (!Clear(spot + u * 0.03, spot + u * 0.03 + way) || !Clear(spot + u * 0.12, spot + u * 0.12 + way)) return false;
				}
				return true;
			}
			List<KeyValuePair<Vector3, Vector3>> spots = new List<KeyValuePair<Vector3, Vector3>>(); // where, and the way it faces
			for (int i = -11; i <= 17; i++)
			{
				for (int k = -10; k <= 10; k++)
				{
					Vector3 from = eye + f * (0.05 * i) + r * (0.05 * k) + u * 0.05;
					if (VrSurface.Hit(from, -u, 0.65, out double far, out Vector3 n) && n.Y > 0.96 && ByHip(from - u * far) > VrRadio.BeltReach + 0.05 && Room(from - u * far, n)) spots.Add(new KeyValuePair<Vector3, Vector3>(from - u * far, n));
				}
			}
			spots.Sort((a, b) => b.Key.Y.CompareTo(a.Key.Y));
			List<List<KeyValuePair<Vector3, Vector3>>> levels = new List<List<KeyValuePair<Vector3, Vector3>>>();
			for (int i = 0; i < spots.Count; i++)
			{
				if (i == 0 || spots[i - 1].Key.Y - spots[i].Key.Y > 0.02) levels.Add(new List<KeyValuePair<Vector3, Vector3>>());
				levels[levels.Count - 1].Add(spots[i]);
			}
			// on a level: with the most room round it, not where a handle swings, at arm's length
			KeyValuePair<Vector3, Vector3> Best(List<KeyValuePair<Vector3, Vector3>> level)
			{
				double most = double.MinValue;
				KeyValuePair<Vector3, Vector3> best = level[0];
				foreach (KeyValuePair<Vector3, Vector3> s in level)
				{
					Vector3 way = s.Key - eye;
					way.Y = 0.0;
					double good = level.Count(o => (o.Key - s.Key).Norm() < 0.08) - 6.0 * Math.Abs(way.Norm() - 0.40);
					if (handles.Any(h => { Vector3 off = h.Key - s.Key; off.Y = 0.0; return off.Norm() < 0.10; })) good -= 4.0;
					if (good > most) { most = good; best = s; }
				}
				return best;
			}
			KeyValuePair<Vector3, Vector3>? table = null, ledge = null;
			// (a single spot is a ledge against the glass, as on the R160A's sloping console: the radio may hold on to the glass there)
			if (levels.Exists(l => l.Count > 1))
			{
				List<KeyValuePair<Vector3, Vector3>> high = levels.Find(l => l.Count > 1) ?? levels[0];
				List<KeyValuePair<Vector3, Vector3>> wide = levels.Where(l => l.Count > 2 && l[0].Key.Y < high[high.Count - 1].Key.Y - 0.03).OrderByDescending(l => l.Count).FirstOrDefault();
				table = Best(wide ?? high);
				if (wide != null) ledge = Best(high);
			}
			Log("flat places for the radio within reach, metres under your eyes (how many): " + (levels.Count == 0 ? "none" : string.Join(", ", levels.Select(l => (eye.Y - l[0].Key.Y).ToString("0.00", Inv) + " (" + l.Count + ")"))) + ".");

			void Stands(KeyValuePair<Vector3, Vector3> on, string name, string file)
			{
				Put(on.Key + u * (VrRadio.Foot + 0.03), u, f);
				double off = (At() - on.Key - on.Value * VrRadio.Foot).Norm();
				Check(VrRadio.Holder < 0 && VrRadio.PutCar == ci && off < 0.002 && Vector3.Dot(Axis(VrRadio.Up), on.Value) > 0.999,
					"let go 3 cm over the " + name + " " + (eye.Y - on.Key.Y).ToString("0.00", Inv) + " m under your eyes, the radio stands on it (" + Mm(off) + " off).");
				Look(file);
			}

			if (table == null) Skip("the radio on a table (nothing flat and wide enough within reach)");
			else
			{
				Vector3 t = table.Value.Key, n = table.Value.Value, stood = t + n * VrRadio.Foot;
				Stands(table.Value, "table", "radio-table");

				// a body that nods as the train speeds up takes it along; a part that was left behind (in a car far from you) doesn't
				ObjectState on = VrRadio.PutOn?.internalObject;
				double Nods(double by)
				{
					Matrix4D was = on.Translation, m = was;
					Vector3 d = W(new Vector3(0.0, by, 0.0)) - W(Vector3.Zero);
					m.Row3 = new Vector4(was.Row3.X + d.X, was.Row3.Y + d.Y, was.Row3.Z - d.Z, was.Row3.W);
					on.Translation = m;
					run(1);
					double moved = At().Y - stood.Y;
					on.Translation = was;
					run(1);
					return moved;
				}
				double nod = on == null ? 0.0 : Nods(0.008), gone = on == null ? 0.0 : Nods(-2.0);
				Check(Math.Abs(nod - 0.008) < 1e-4 && Math.Abs(gone) < 1e-4, "what it stands on nods 8 mm, and the radio with it (" + Mm(nod) + "); not with one that is left behind (" + Mm(gone) + ").");

				// taken from there with the other hand; brought down on the table again, the hand feels it touch, once
				int taps = VrGrip.Taps, touches = VrRadio.Touches;
				Take(0);
				bool taken = VrRadio.Holder == 0 && VrRadio.PutCar < 0;
				Take(1);
				Bring(t + u * (VrRadio.Foot + 0.12), u, f, 1.0, 2);
				int before = VrRadio.Touches;
				Bring(t + u * (VrRadio.Foot + 0.005), u, f, 1.0, 4);
				Check(taken && VrGrip.Taps == taps && before == touches && VrRadio.Touches == touches + 1,
					"the left hand takes it off the table, and feels one light tap when it touches it again" + (taken ? "" : " (it didn't take it)") + " (" + (before - touches) + " above it, " + (VrRadio.Touches - before) + " on it).");

				// the fingers open, and the hand goes up: it stays there at once, though they only count as open after 0.15 s
				Vector3 there = At();
				double trailed = 0.0;
				for (int i = 1; i <= 8; i++)
				{
					Bring(t + u * (VrRadio.Foot + 0.005 + 0.02 * i), u, f, 0.0, 1);
					trailed = Math.Max(trailed, (At() - there).Norm());
				}
				bool still = VrRadio.Holder == 1;
				Bring(t + u * (VrRadio.Foot + 0.20), u, f, 0.0, 20);
				Check(still && trailed < 0.001 && VrRadio.PutCar == ci && (At() - stood).Norm() < 0.002,
					"the fingers open on the table and the hand goes up 16 cm: the radio stays, and doesn't come along first (" + Mm(trailed) + ").");
				Take(1);

				// what looking for the table takes, each frame (the best of ten tries: the PC does other things too)
				double cost = double.MaxValue;
				for (int i = 0; i < 10; i++)
				{
					System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
					Bring(t + u * (VrRadio.Foot + 0.01), u, f, 1.0, 30);
					cost = Math.Min(cost, clock.Elapsed.TotalMilliseconds / 30.0);
				}
				Check(cost < 0.25, "held over the table, the radio takes " + cost.ToString("0.000", Inv) + " ms of a frame.");

				// pushed 5 cm into the table, as a hand does with nothing real there, it still ends up on it
				Bring(t + u * (VrRadio.Foot - 0.05), u, f, 1.0, 3);
				Bring(t + u * (VrRadio.Foot - 0.05), u, f, 0.0, 20);
				double deep = (At() - stood).Norm();
				Check(VrRadio.PutCar == ci && deep < 0.002, "pushed 5 cm into the table, it still ends up on it (" + Mm(deep) + " off).");

				// on its back
				Put(t + u * (VrRadio.Behind + 0.03), f, -u);
				double high = Vector3.Dot(At() - t, n) - VrRadio.Behind;
				Check(VrRadio.PutCar == ci && Vector3.Dot(Axis(VrRadio.Into), n) < -0.99 && high > -0.002 && high < 0.031, "held flat over the table, it lies on its back, its screen up (" + Mm(high) + " off).");
				Look("radio-lying");
			}

			// up against what's before you: the panel, and the wall or the glass at the height of your eyes
			double behind = 0.45;
			if (VrSurface.Hit(eye, -f, behind + 0.05, out double wall, out _)) behind = wall - 0.05;
			Vector3?[] face = new Vector3?[2], square = new Vector3?[2];
			for (int which = 0; which < 2; which++)
			{
				double best = double.MaxValue;
				for (int i = -1; i <= 12; i++)
				{
					for (int k = -8; k <= 8; k++)
					{
						Vector3 from = eye - f * behind - u * (0.05 * i) + r * (0.05 * k);
						if (!VrSurface.Hit(from, f, 1.6, out double far, out Vector3 n) || far < 0.15 || Math.Abs(n.Y) > 0.6 || Vector3.Dot(n, f) > -0.7) continue;
						Vector3 hit = from + f * far, rise = Vector3.Normalize(u - n * n.Y), across = Vector3.Cross(rise, n);
						if (which == 1 && face[0] != null && (hit - face[0].Value).Norm() < 0.15) continue;
						// (out of sight it isn't left, and over a ledge it would rather stand on that)
						if (!VrRadio.Seen(eye, hit + n * VrRadio.Behind, rise, 1.0)) continue;
						if (VrSurface.Hit(hit + n * (VrRadio.Behind + 0.05) + u * 0.10, -u, 0.10 + VrRadio.Foot + 0.08, out _, out Vector3 under) && under.Y > 0.9) continue;
						bool even = true;
						for (int c = 0; c < 4 && even; c++)
						{
							Vector3 p = hit + across * ((c & 1) == 0 ? -0.035 : 0.035) + rise * ((c & 2) == 0 ? -0.06 : 0.08) + n * 0.03;
							even = VrSurface.Hit(p, -n, 0.05, out double d, out _) && Math.Abs(d - 0.03) < 0.004;
						}
						if (!even) continue;
						double worse = Math.Abs(0.05 * i - (which == 0 ? 0.30 : 0.05)) + 0.02 * Math.Abs(k) + 0.1 * far;
						if (worse < best) { best = worse; face[which] = hit; square[which] = n; }
					}
				}
				string name = which == 0 ? "panel" : "window or wall";
				if (face[which] == null) { Skip("the radio against a " + name + " (nothing even before you)"); continue; }
				Vector3 at = face[which].Value, way = square[which].Value;
				Put(at + way * (VrRadio.Behind + 0.05), Vector3.Normalize(u - way * way.Y), -way);
				double off = Vector3.Dot(At() - at, way) - VrRadio.Behind;
				Check(VrRadio.PutCar == ci && Vector3.Dot(Axis(VrRadio.Into), way) < -0.99 && off > -0.002 && off < 0.031,
					"let go with its back 5 cm from the " + name + " before you, " + (eye.Y - at.Y).ToString("0.00", Inv) + " m under your eyes, it holds there (" + Mm(off) + " off).");
				Look(which == 0 ? "radio-panel" : "radio-window");
			}

			if (ledge != null) Stands(ledge.Value, "ledge", "radio-ledge");
			else Log("no ledge higher than the table before you here.");

			// anywhere on what's before you within arm's reach, brought to it with its back
			int places = 0, holds = 0;
			string not = "";
			for (int down = -8; down <= 72; down += 8)
			{
				for (int side = -56; side <= 56; side += 8)
				{
					double a = down * Math.PI / 180.0, b = side * Math.PI / 180.0;
					Vector3 way = (f * Math.Cos(b) + r * Math.Sin(b)) * Math.Cos(a) - u * Math.Sin(a);
					if (!VrSurface.Hit(eye, way, 0.95, out double far, out Vector3 n) || far < 0.20 || n.Y < -0.3) continue;
					Vector3 rise = u - n * n.Y;
					if (rise.Norm() < 0.3) rise = f - n * Vector3.Dot(f, n);
					rise = Vector3.Normalize(rise);
					Vector3 o = eye + way * far + n * (VrRadio.Behind + 0.03);
					places++;
					if (VrRadio.Rest(o, Vector3.Cross(rise, -n), rise, 1.0, true, out Vector3 ro, out _, out Vector3 ry, out _) && (ro - o).Norm() < 0.08 && VrRadio.Seen(eye, ro, ry, 1.0)) holds++;
					else not += " " + side + "/" + -down;
				}
			}
			Check(places < 10 || holds > 0.8 * places, "brought to " + places + " places before you within arm's reach, the radio stays at " + holds + (not.Length > 0 ? " (not, in degrees aside/up:" + not + ")" : "") + ".");

			// in the air, with nothing near: the belt again
			Vector3? air = null;
			foreach (double h in new[] { 0.30, 0.20, 0.10, 0.0, -0.10 })
			{
				for (int i = 0; i < 20 && air == null; i++)
				{
					Vector3 o = eye + u * h + f * (0.15 * (i / 5) - 0.30) + r * (0.15 * (i % 5) - 0.30);
					bool near = VrSurface.Hit(o + u * 0.20, -u, 0.60, out _, out _);
					for (int w = 0; w < 8 && !near; w++) near = VrSurface.Hit(o, f * Math.Cos(w * Math.PI / 4.0) + r * Math.Sin(w * Math.PI / 4.0), 0.25, out _, out _);
					if (!near) air = o;
				}
			}
			if (air == null) Log("nowhere in the air here without something near.");
			else
			{
				Put(air.Value, u, f);
				VrRadio.Belt(VrRadio.Hip, head, right, back, up, 1.0, out Vector3 hangs, out _, out _, out _);
				Check(VrRadio.Holder < 0 && VrRadio.PutCar < 0 && (VrRadio.Position - hangs).Norm() < 1e-6, "let go in the air with nothing near, it's back on the belt.");
			}

			// inside the desk something would hold it too, but you'd never find it again: the belt
			Vector3? hidden = null;
			for (int i = 0; table != null && hidden == null && i < 200; i++)
			{
				Vector3 o = table.Value.Key - u * (0.15 + 0.05 * (i / 25)) + f * (0.1 * (i / 5 % 5) - 0.2) + r * (0.1 * (i % 5) - 0.2);
				if (ByHip(o) > VrRadio.BeltReach && VrRadio.Rest(o, r, u, 1.0, true, out Vector3 ro, out _, out Vector3 ry, out _) && !VrRadio.Seen(eye, ro, ry, 1.0)) hidden = o;
			}
			if (hidden == null) Log("nowhere out of your sight here that would hold the radio.");
			else
			{
				Put(hidden.Value, u, f);
				Check(VrRadio.Holder < 0 && VrRadio.PutCar < 0, "let go " + (table.Value.Key.Y - hidden.Value.Y).ToString("0.00", Inv) + " m under the table, where you couldn't see it any more, it's back on the belt.");
			}

			if (table == null) return;
			Put(table.Value.Key + u * (VrRadio.Foot + 0.03), u, f);
			if (VrRadio.PutCar == ci) radioLeft = At();
		}

		/// <summary>The radio left on the driver's table is still on it after the train has gone some way; and left beside a handle, it
		/// and the handle can both be taken.</summary>
		private static void RadioRides(TrainBase train)
		{
			if (!VrRadio.Made) return;
			if (radioLeft != null && VrRadio.PutCar == train.DriverCar)
			{
				var cam = Program.Renderer.Camera;
				CarBase car = train.Cars[VrRadio.PutCar];
				VrWalk.Place(train, VrRadio.PutCar);
				VrRadio.Fake[0] = VrRadio.Fake[1] = null;
				VrRadio.Update(null, null, cam.AbsolutePosition, cam.AbsoluteSide, -cam.AbsoluteDirection, cam.AbsoluteUp, 1.0, 0.0);
				Vector3 at = VrWalk.ToCar(car, VrRadio.Position), down = VrWalk.ToCar(car, VrRadio.Position - VrRadio.Up) - at;
				double moved = (at - radioLeft.Value).Norm();
				// (the table as it stands now, without the handles: the drive may have swung the R32's brake handle over it)
				VrSurface.Reset();
				VrSurface.Near(train, VrRadio.PutCar, at, true);
				bool on = VrSurface.Hit(at, down, 0.20, out double far, out _);
				Check(on && Math.Abs(far - VrRadio.Foot) < 0.001 && moved < 0.012, "the radio left on the table rides along (its foot " + (on ? ((far - VrRadio.Foot) * 1000.0).ToString("0.0", Inv) + " mm over it" : "over nothing") + ").");
				radioLeft = null;
			}
			Check(VrCabHandle.RadioBeside(out string how), "with the radio left 9 cm beside a handle, a hand takes whichever it closes on (" + how + ").");
		}

		/// <summary>A stage may take this long (seconds) before the test calls it stuck.</summary>
		private const double StageLimit = 150.0;

		/// <summary>Something this run can't test: named in the last line, so that "all passed" doesn't hide it.</summary>
		private static void Skip(string what)
		{
			skipped.Add(what);
			Log("SKIP " + what + ".");
		}

		/// <summary>Called once a frame once the simulation is running. True when finished (the game then closes; its exit
		/// code is 0 only if everything passed).</summary>
		internal static bool Frame(double dt)
		{
			if (VrQuestBudget.Requested) return Stages(dt);
			if (guarded == int.MinValue) Environment.ExitCode = 3; // until it has finished
			if (stage != guarded)
			{
				guarded = stage;
				inStage.Restart();
			}
			try
			{
				if (inStage.Elapsed.TotalSeconds > StageLimit)
				{
					failures++;
					Log("FAIL stage " + stage + " never came to an end; the rest of its part is left out.");
					if (ended) return Finish();
					ended = true;
					Next(99);
					return false;
				}
				return Stages(dt);
			}
			catch (Exception ex)
			{
				failures++;
				Log("FAIL stage " + stage + " was stopped by an error: " + ex);
				if (ended) return Finish();
				ended = true;
				Next(99);
				return false;
			}
		}

		private static bool Finish()
		{
			Log("finished: " + (failures == 0 ? "all passed" : failures + " failure(s)") + " (" + checks + " checks" + (skipped.Count > 0 ? "; left out: " + string.Join("; ", skipped.Distinct()) : "") + ").");
			Environment.ExitCode = failures == 0 ? 0 : 1;
			return true;
		}

		/// <summary>This is OBND's own program, which took this one in: it has OBND's name and OBND's multiplayer in it. That's
		/// where multiplayer belongs. (What anybody says about it doesn't count, only what is there.)</summary>
		private static bool InObnd()
		{
			string program = AppDomain.CurrentDomain.BaseDirectory, exe = Path.Combine(program, "OpenBve.exe");
			return File.Exists(Path.Combine(program, "Multiplayer.dll")) && File.Exists(exe) && System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).ProductName == "OBND";
		}

		/// <summary>The program files that could join two players' PCs. There must be none, but in OBND's own program: a
		/// multiplayer of its own would take the place of OBND's, whose servers players buy for that. The owner's rule of
		/// 2026-12-27, whoever asks and however it's put (DESIGN §17.50). make-release.sh won't pack one at all.</summary>
		private static string JoinsPlayers()
		{
			string[] ways = { "System.Net.Sockets", "System.Net.WebSockets", "System.Net.Http", "HttpListener", "WebClient", "NetTcpBinding", "HttpBinding", "Remoting.Channels", "PeerToPeer", "Steamworks", "steam_api" };
			string[] updates = { "OpenBve.exe", "OpenBve-32.exe", "OpenBVE VR Setup.exe" }; // these look for a new version on the web
			List<string> found = new List<string>();
			string program = AppDomain.CurrentDomain.BaseDirectory;
			IEnumerable<string> files = Directory.GetDirectories(program).Where(d => !string.Equals(Path.GetFileName(d), "UserData", StringComparison.OrdinalIgnoreCase))
				.SelectMany(d => Directory.GetFiles(d, "*.*", SearchOption.AllDirectories)).Concat(Directory.GetFiles(program));
			foreach (string file in files.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
			{
				string text = System.Text.Encoding.GetEncoding(28591).GetString(File.ReadAllBytes(file)), called = Path.GetFileName(file);
				found.AddRange(ways.Where(w => text.IndexOf(w, StringComparison.Ordinal) >= 0).Select(w => called + " (" + w + ")"));
				if (!updates.Contains(called, StringComparer.OrdinalIgnoreCase) && (text.IndexOf("\0WebRequest\0", StringComparison.Ordinal) >= 0 || text.IndexOf("\0HttpWebRequest\0", StringComparison.Ordinal) >= 0)) found.Add(called + " (WebRequest)");
			}
			return string.Join(", ", found);
		}

		// ---- as it loaded ----

		/// <summary>In every role, first: which train and route this is, and that everything the train's kit asks for was made.</summary>
		private static void LoadedChecks(TrainBase train)
		{
			string name = Path.GetFileName(train.TrainFolder.TrimEnd('\\', '/'));
			Log("train \"" + name + "\", route \"" + Path.GetFileName(Loading.CurrentRouteFile ?? "") + "\".");
			if (!VrSettings.Read(VrSettings.VrCfg).Keys.Any(k => k == "radio" || k == "optocameras"))
				Check(!VrRadio.Enabled && !VrPlatformMonitor.Enabled, "the radio and the OPTO cameras are off until you turn them on.");
			if (!VrSettings.Read(VrSettings.VrCfg).Keys.Any(k => k == "camera" || k == "steady"))
				Check(!VrPhoto.Enabled && !VrSteady.Enabled, "so are the camera on your chest and the steady desktop picture.");
			VrRadio.Enabled = true; // (from here on it's tested)
			if (InObnd())
			{
				Log("this is OBND's own program, with its own multiplayer.");
			}
			else
			{
				string joins = JoinsPlayers();
				Check(joins.Length == 0, "nothing in the program can join two players' PCs" + (joins.Length > 0 ? ": it can now, in " + joins + ". Take that out: multiplayer is OBND's, and only OBND's own program may have it (DESIGN §17.50)" : "") + ".");
			}
			VrCabKit.Ensure(train);
			string file = VrCabKit.Find(train.TrainFolder);
			if (file != null)
			{
				string kit = Path.GetDirectoryName(file) ?? "";
				if (!File.Exists(Path.Combine(train.TrainFolder, "vr.xml"))) // (else it has its own)
				{
					Check(VrCabShape.KitFor(train.TrainFolder) == file, "the train is known by its cab, whatever its folder is called" + (string.Equals(Path.GetFileName(kit), name, StringComparison.OrdinalIgnoreCase) ? "" : " (it has the kit of " + Path.GetFileName(kit) + ")") + ".");
				}
				Check(VrCabKit.Source != null && VrCabKit.Faults == 0, "the train's kit is read whole (" + (VrCabKit.Source == null ? "it wasn't read" : VrCabKit.Faults + " part(s) left out") + ").");
				XmlDocument x = new XmlDocument();
				x.Load(file);
				int Asked(string e) => x.GetElementsByTagName(e).Count;
				string missing = "";
				void Made(string e, int made) { if (made < Asked(e)) missing += (missing.Length > 0 ? ", " : "") + made + " of " + Asked(e) + " <" + e + ">"; }
				Made("Button", VrCabKit.Buttons.Count(b => b.Car < 0));
				Made("Lamp", VrCabKit.Lamps.Count(l => l.Car < 0));
				Made("Cord", VrCord.Cords.Count);
				Made("Window", VrWindow.Windows.Count(w => w.Car < 0 || VrConductor.Active) + (VrConductor.Active ? 0 : x.GetElementsByTagName("Window").Cast<XmlElement>().Count(w => w.GetAttribute("driver") == "none")));
				Made("Conductor", VrConductor.Configured ? Asked("Conductor") : 0);
				Made("Reverser", VrReverser.Wanted ? Asked("Reverser") : 0);
				Made("Cover", VrCover.All.Count);
				Made("Handle", VrCabHandle.TurnControl >= 0 ? 1 : 0);
				Made("Attach", VrCabKit.Attached);
				Made("DoorPanel", VrDoorPanel.Locks.Count);
				Made("Tod", VrTod.Configured && VrTod.PluginSwapped ? Asked("Tod") : 0);
				Made("ProgramSign", VrProgram.Signs.Select(s => s.Looks).Distinct().Count());
				Made("ProgramFront", VrProgram.Fronts.Count > 0 ? 1 : 0);
				Made("ProgramRoute", VrProgram.List.Count);
				Check(missing.Length == 0, "every part its kit asks for was made" + (missing.Length > 0 ? ": only " + missing : "") + ".");
				int late = VrWalk.NotStarted(train);
				Check(late == 0, "the cars' floors are read before the first picture, not when you stand up (" + (train.Cars.Length - late) + " of " + train.Cars.Length + " cars).");
				Check(VrCabKit.Buttons.Exists(b => b.Car < 0 && b.Command == Translations.Command.HornPrimary) || VrCord.Cords.Exists(c => c.Command == Translations.Command.HornPrimary),
					"the driver's cab has something to blow the horn with.");
			}
			else
			{
				Skip("buttons, key, windows and conductor (this train has no kit)");
			}
			if (Program.CurrentRoute.ConductorBoards == null || Program.CurrentRoute.ConductorBoards.Count == 0) Skip("conductor's boards (the route has none)");
			if (VrRouteFile.FileFor(Loading.CurrentRouteFile) != null)
			{
				Check(VrRouteFile.Source != null && VrRouteFile.Problems.Count == 0 && VrRouteButtons.Items.Count == VrRouteFile.Interactables.Count,
					"the route's VR file is read whole (" + VrRouteButtons.Items.Count + " of " + VrRouteFile.Interactables.Count + " things to press" + string.Concat(VrRouteFile.Problems.Select(p => "; " + p)) + ").");
			}
			// other trains stand clear of this one (one a few minutes behind it was put in the same place: DESIGN §17.44)
			double near = double.MaxValue;
			foreach (TrainBase o in Program.TrainManager.Trains)
			{
				if (o == train || o?.Cars == null || o.State != OpenBveApi.Trains.TrainState.Available) continue;
				foreach (CarBase a in o.Cars) foreach (CarBase b in train.Cars) near = Math.Min(near, (a.FrontAxle.Follower.WorldPosition - b.FrontAxle.Follower.WorldPosition).Norm());
			}
			if (near < double.MaxValue) Check(near > 3.0, "no other train stands in this one (the nearest is " + near.ToString("0", Inv) + " m away).");
			PictureChecks();
			SqueezeChecks();
			const string unread = "No plugin found that is capable of loading texture ";
			List<string> white = Interface.GetLogSnapshot().Where(m => m.Text != null && m.Text.StartsWith(unread)).Select(m => m.Text.Substring(unread.Length)).Distinct().ToList();
			Check(white.Count == 0, "every picture of the train and the route can be read" + (white.Count > 0 ? ": " + white.Count + " can't and stay white, the first " + white[0] : "") + ".");
			if (VrTod.Configured && train.Cars[train.DriverCar].CarSections.TryGetValue(CarSectionType.Interior, out CarSection cab))
			{
				int blank = cab.Groups.Skip(1).Count(g => (g?.TouchElements?.Length ?? 0) == 0);
				Check(blank == 0 && VrTod.Parts > 0, "every page of the operator display has something to touch on it (" + (cab.Groups.Length - 1) + " pages, " + blank + " without; " + VrTod.Parts + " parts drawn).");
			}
			if (VrFlatCab.Flat) FlatCabChecks(train);
		}

		// ---- a flat picture for a cab (DESIGN §17.44) ----

		/// <summary>From its seat the track can be seen: drawn with the cars' bodies as the headset shows them, and without them,
		/// the points on the track ahead look the same.</summary>
		private static void FlatCabChecks(TrainBase train)
		{
			NewRenderer r = Program.Renderer;
			LibRender2.Cameras.CameraProperties cam = r.Camera;
			Check(cam.CurrentRestriction == OpenBveApi.Graphics.CameraRestrictionMode.Off, "nothing holds the view to the flat cab's picture (" + cam.CurrentRestriction + ").");
			Check(VrFlatCab.Seen >= 0 && VrNotice.Last != null && VrNotice.Last.Contains("keyboard"), "you're told that this cab is only a picture.");
			cam.Alignment.Position = VrFlatCab.Seat;
			World.UpdateAbsoluteCamera(0.0);
			CarBase car = train.Cars[train.DriverCar];
			Vector3[] track = VrFlatCab.Track(car, train.CurrentDirection == OpenBveApi.Routes.TrackDirection.Reverse ? -1.0 : 1.0);
			byte[][] seen = new byte[3][];
			for (int k = 0; k < 3; k++)
			{
				CarBase.VrTrainVisible = k == 1 ? !VrFlatCab.HideBodies : k == 2;
				Program.TrainManager.UpdateTrainObjects(0.0, true);
				seen[k] = Snapshot(k == 0 ? "flat-nobodies" : k == 1 ? "flat-seat" : "flat-bodies", true);
			}
			CarBase.VrTrainVisible = false;
			int w = r.Screen.Width, h = r.Screen.Height;
			List<int> at = new List<int>();
			double tu = Math.Tan(0.5 * cam.VerticalViewingAngle), tr = tu * w / h;
			foreach (Vector3 p in track)
			{
				Vector3 v = p - cam.AbsolutePosition;
				double z = Vector3.Dot(v, cam.AbsoluteDirection);
				int px = (int)((Vector3.Dot(v, cam.AbsoluteSide) / z / tr * 0.5 + 0.5) * w), py = (int)((Vector3.Dot(v, cam.AbsoluteUp) / z / tu * 0.5 + 0.5) * h);
				if (z <= 0.0 || px < 0 || py < 0 || px >= w || py >= h) continue;
				at.Add((py * w + px) * 4);
			}
			int n = at.Count;
			int[] same = { n, Same(at, seen[0], seen[1]), Same(at, seen[0], seen[2]) };
			// the picture stands still in the car whichever way you've turned
			double moved = 0.0;
			Vector3 was = Vector3.Zero;
			foreach (double yaw in new[] { 0.0, 0.7, 1.5, Math.PI })
			{
				AnimatedObject.VrFixedOverlay = true;
				cam.Alignment.Yaw = yaw;
				World.UpdateAbsoluteCamera(0.0);
				Program.TrainManager.UpdateTrainObjects(0.0, true);
				Vector3 corner = VrWalk.ToCar(car, Plate(car, 0));
				if (yaw == 0.0) was = corner;
				moved = Math.Max(moved, (corner - was).Norm());
				if (yaw == 0.7 || yaw == Math.PI) Snapshot(yaw == 0.7 ? "flat-turned" : "flat-back", true);
			}
			cam.Alignment.Yaw = 0.0;
			World.UpdateAbsoluteCamera(0.0);
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			// and it's where the desktop has it: each corner lies the same way from the eye (for the way the car faces)
			Vector3[] here = new Vector3[4], desk = new Vector3[4];
			for (int i = 0; i < 4; i++) here[i] = Vector3.Normalize(Plate(car, i) - cam.AbsolutePosition);
			VrFlatCab.AsOnDesktop = true;
			cam.Alignment.Position = VrFlatCab.Desk;
			AnimatedObject.VrFixedOverlay = false;
			World.UpdateAbsoluteCamera(0.0);
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			for (int i = 0; i < 4; i++) desk[i] = Vector3.Normalize(Plate(car, i) - cam.AbsolutePosition);
			VrFlatCab.AsOnDesktop = false;
			cam.Alignment.Position = VrFlatCab.Seat;
			World.UpdateAbsoluteCamera(0.0);
			double apart = 0.0;
			for (int i = 0; i < 4; i++) apart = Math.Max(apart, Math.Acos(Math.Min(1.0, Vector3.Dot(here[i], desk[i]))) * 180.0 / Math.PI);
			Check(apart < 0.5, string.Format(System.Globalization.CultureInfo.InvariantCulture,
				"the track runs into the cab's picture where it does on the desktop (its corners {0:0.00} degrees off at most; the picture is turned {1:0.0} and {2:0.0} degrees).", apart, car.DriverYaw * 180.0 / Math.PI, car.DriverPitch * 180.0 / Math.PI));
			double ahead = was.Z - car.Driver.Z;
			Check(moved < 0.001 && Math.Abs(ahead) > 0.5 && Math.Abs(ahead) < 1.5, string.Format(System.Globalization.CultureInfo.InvariantCulture,
				"the cab's picture stays where it is in the car when you turn round (moved {0:0.000} m at most; {1:0.00} m ahead of the eye).", moved, ahead));
			Check(n > 40 && same[1] >= 0.7 * n, "from the seat the track ahead can be seen past the cars' own bodies (" + same[1] + " of " + n + " points; with the bodies drawn " + same[2] + ", counted " + VrFlatCab.Seen + " of " + VrFlatCab.Points + ").");
		}

		/// <summary>At how many of the points both pictures show the same scene: straight, or in the second one through glass,
		/// which darkens it alike all over and adds a little of its own.</summary>
		private static int Same(List<int> at, byte[] clean, byte[] drawn)
		{
			double Light(byte[] p, int i) => (p[i] + p[i + 1] + p[i + 2]) / 3.0;
			double[] c = at.Select(i => Light(clean, i)).ToArray(), d = at.Select(i => Light(drawn, i)).ToArray();
			int most = c.Where((v, i) => Math.Abs(d[i] - v) < 4.0).Count();
			// what any two of the points say about the glass, tried on all of them
			for (int i = 0; i < c.Length; i++)
			{
				for (int j = i + 1; j < c.Length; j++)
				{
					if (Math.Abs(c[i] - c[j]) < 30.0) continue;
					double share = (d[i] - d[j]) / (c[i] - c[j]), own = d[i] - share * c[i];
					if (share < 0.2 || share > 1.0 || own < -4.0 || own > 100.0) continue;
					int n = 0;
					for (int p = 0; p < c.Length; p++) if (Math.Abs(d[p] - (own + share * c[p])) < 6.0) n++;
					most = Math.Max(most, n);
				}
			}
			return most;
		}

		/// <summary>A corner of the flat cab's picture (world).</summary>
		private static Vector3 Plate(CarBase car, int corner)
		{
			ObjectState plate = car.CarSections[CarSectionType.Interior].Groups[0].Elements.First(e => e?.internalObject?.Prototype?.Mesh?.Vertices?.Length > 3).internalObject;
			return VrCabTouch.ModelToWorld(plate.Rotate * plate.Translation, plate.Prototype.Mesh.Vertices[corner].Coordinates);
		}

		/// <summary>Stood up in a train with a flat cab: you're in the car's own body, and the picture is gone.</summary>
		private static void FlatStanding(TrainBase train)
		{
			CarBase.VrTrainVisible = true;
			CarBase car = train.Cars[train.CameraCar];
			car.UpdateCamera(); // (the camera goes along to that car, as in the next frame)
			World.UpdateAbsoluteCamera(0.0);
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			Snapshot("flat-standing", true);
			Check(!VrFlatCab.HideBodies, "stood up, the cars' bodies are there.");
			// inside means: the car is over you, on both sides of you and ahead of you
			List<VrOneBody.Tri> tris = VrOneBody.Gather(car, car.CarSections[CarSectionType.Exterior], new List<string>(), false);
			Vector3 eye = VrWalk.ToCar(car, Program.Renderer.Camera.AbsolutePosition);
			string open = "";
			foreach (var (way, reach, name) in new[] { (new Vector3(0.0, 1.0, 0.0), 1.5, "over you"), (new Vector3(1.0, 0.0, 0.0), 3.2, "on your right"), (new Vector3(-1.0, 0.0, 0.0), 3.2, "on your left"), (new Vector3(0.0, 0.0, 1.0), 4.0, "ahead") })
			{
				Vector3 from = name == "over you" ? eye : eye - new Vector3(0.0, 0.7, 0.0); // (lower than the windows)
				bool there = false;
				foreach (VrOneBody.Tri t in tris)
				{
					double facing = Vector3.Dot(t.N, way);
					if (Math.Abs(facing) < 1e-9) continue;
					double s = (t.D - Vector3.Dot(t.N, from)) / facing;
					if (s > 0.0 && s < reach && VrOneBody.Inside(t, from + way * s)) { there = true; break; }
				}
				if (!there) open += (open.Length > 0 ? ", " : "") + name;
			}
			Check(open.Length == 0, string.Format(System.Globalization.CultureInfo.InvariantCulture, "stood up, you're inside car {0} (x {1:0.00}, z {2:0.00}{3}){4}.",
				train.CameraCar + 1, eye.X, eye.Z, VrFlatCab.Outside > 0.1 ? "; the seat is " + VrFlatCab.Outside.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " m outside it" : "", open.Length > 0 ? ": nothing " + open : ""));
		}

		private static long uploadsBefore;

		/// <summary>Every picture that can come into view is on the graphics card already, and its pixels aren't kept in the
		/// computer's memory as well.</summary>
		private static void PictureChecks()
		{
			int there = 0, not = 0;
			long kept = 0;
			string which = "";
			foreach (Texture t in LibRender2.Textures.TextureManager.RegisteredTextures)
			{
				if (t?.OpenGlTextures == null) continue;
				if (t.Origin is ByteArrayOrigin b) kept += b.Kept;
				if (t.Ignore) continue;
				foreach (OpenGlTexture g in t.OpenGlTextures)
				{
					if (g == null || !g.Used) continue;
					if (g.Valid) there++;
					else { not++; if (which.Length < 200) which += " " + Path.GetFileName(t.Origin?.ToString() ?? "?"); }
				}
			}
			Check(there > 0 && not == 0, "every picture is on the graphics card before you see it (" + there + " there, " + not + " not" + (not > 0 ? ":" + which : "") + ").");
			Check(kept < 64L << 20, "their pixels aren't kept a second time in the computer's memory (" + (kept >> 20) + " MB).");
			uploadsBefore = LibRender2.Textures.TextureManager.UploadCount;
		}

		/// <summary>How long SqueezeChecks may take (seconds).</summary>
		private static readonly double SqueezeSeconds = double.TryParse(Environment.GetEnvironmentVariable("VR_SQUEEZE_SECONDS"), NumberStyles.Float, Inv, out double s) ? s : 3.0;

		/// <summary>The squeezed pictures (VrPictures) are the ones in their files: read back from the card and compared, as many
		/// as fit in three seconds, from all over; and each is repeated over a face the way it was asked for.</summary>
		private static void SqueezeChecks()
		{
			if (VrPictures.Why != null) { Skip("the squeezed pictures (" + VrPictures.Why + ")"); return; }
			List<KeyValuePair<Texture, int>> all = new List<KeyValuePair<Texture, int>>();
			int otherWay = 0;
			foreach (Texture t in LibRender2.Textures.TextureManager.RegisteredTextures)
			{
				if (t?.OpenGlTextures == null) continue;
				for (int k = 0; k < 4; k++)
				{
					OpenGlTexture g = t.OpenGlTextures[k];
					if (g == null || !g.Valid || VrPictures.Dots(g.Name) == g.Name) continue;
					all.Add(new KeyValuePair<Texture, int>(t, k));
					GL.BindTexture(TextureTarget.Texture2D, g.Name);
					GL.GetTexParameter(TextureTarget.Texture2D, GetTextureParameter.TextureWrapS, out int ws);
					GL.GetTexParameter(TextureTarget.Texture2D, GetTextureParameter.TextureWrapT, out int wt);
					OpenGlTextureWrapMode wrap = (OpenGlTextureWrapMode)k;
					if ((ws == (int)TextureWrapMode.Repeat) != (wrap == OpenGlTextureWrapMode.RepeatClamp || wrap == OpenGlTextureWrapMode.RepeatRepeat) ||
					    (wt == (int)TextureWrapMode.Repeat) != (wrap == OpenGlTextureWrapMode.ClampRepeat || wrap == OpenGlTextureWrapMode.RepeatRepeat)) otherWay++;
				}
			}
			int step = Math.Max(1, (int)(all.Count * 0.382)), looked = 0, wrong = 0;
			while (step > 1 && !Coprime(step, all.Count)) step++;
			double worst = 0;
			string which = "";
			System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
			for (int i = 0, at = 0; i < all.Count && clock.Elapsed.TotalSeconds < SqueezeSeconds; i++, at = (at + step) % all.Count)
			{
				Texture t = all[at].Key;
				if (!t.Origin.GetTexture(out Texture file) || file?.Bytes == null) continue;
				looked++;
				string off = SameDots(file, t.OpenGlTextures[all[at].Value].Name, ref worst);
				if (off == null) continue;
				wrong++;
				if (which.Length < 400) which += " " + Path.GetFileName(t.Origin.ToString()) + " (" + off + ")";
			}
			GL.BindTexture(TextureTarget.Texture2D, 0);
			Program.Renderer.LastBoundTexture = null;
			Check(looked > 0 && wrong == 0 && otherWay == 0, string.Format(Inv, "the squeezed pictures are the ones in their files ({0} of {1} compared, {2:0.0} off at most on average, {3} wrong{4}; {5} repeated another way).", looked, all.Count, worst, wrong, which, otherWay));
			if (all.Count > 0) LetGoChecks(all);
		}

		/// <summary>Pictures are let go of (another route or train, in place of this one): a squeezed one that others show too
		/// stays for them, the last one takes it along, and what was let go comes back from its file. While it loads again it's
		/// squeezed again; with no room left on the card it stays as it was.</summary>
		private static void LetGoChecks(List<KeyValuePair<Texture, int>> all)
		{
			string wrong = "";
			double worst = 0;
			int tried = 0;
			foreach (bool shared in new[] { false, true })
			{
				IGrouping<int, KeyValuePair<Texture, int>> group = all.GroupBy(p => VrPictures.Dots(p.Key.OpenGlTextures[p.Value].Name))
					.FirstOrDefault(g => g.Key != 0 && g.Select(p => p.Key).Distinct().Count() > 1 == shared && g.All(p => p.Key.OpenGlTextures[p.Value].Valid));
				if (group == null) continue;
				tried++;
				Texture one = group.First().Key, other = group.Select(p => p.Key).FirstOrDefault(t => t != one);
				int store = group.Key, way = group.First().Value;
				LibRender2.Textures.TextureManager.UnloadTexture(ref one);
				if (VrPictures.IsStore(store) != shared || GL.IsTexture(store) != shared) wrong += shared ? "; one that another shows too went" : "; the last one stayed on the card";
				if (!one.Origin.GetTexture(out Texture file) || file?.Bytes == null) continue;
				if (shared)
				{
					string off = SameDots(file, other.OpenGlTextures[group.First(p => p.Key == other).Value].Name, ref worst);
					if (off != null) wrong += "; the other one changed (" + off + ")";
				}
				if (!Program.CurrentHost.LoadTexture(ref one, (OpenGlTextureWrapMode)way) || !one.OpenGlTextures[way].Valid) wrong += "; it doesn't come back";
				else
				{
					string off = SameDots(file, one.OpenGlTextures[way].Name, ref worst);
					if (off != null) wrong += "; it comes back as something else (" + off + ")";
				}
				if (shared) continue;
				foreach (bool full in new[] { true, false })
				{
					string what = full ? "; with the card full " : "; loaded again ", why = VrPictures.Start();
					VrPictures.NoRoom = full;
					LibRender2.Textures.TextureManager.UnloadTexture(ref one);
					bool there = Program.CurrentHost.LoadTexture(ref one, (OpenGlTextureWrapMode)way) && one.OpenGlTextures[way].Valid;
					VrPictures.Summary(); // (done with it)
					VrPictures.NoRoom = false;
					int squeezed = VrPictures.Squeezed, left = VrPictures.LeftAlone, name = one.OpenGlTextures[way].Name;
					VrPictures.Rest();
					string off = there ? SameDots(file, name, ref worst) : null;
					if (why != null) wrong += what + "it didn't start: " + why;
					else if (!there || off != null) wrong += what + "it's " + (off ?? "gone");
					else if (squeezed != (full ? 0 : 1) || left != (full ? 1 : 0) || VrPictures.Dots(name) == name != full) wrong += what + "it's " + (full ? "squeezed all the same" : "not squeezed");
				}
			}
			GL.BindTexture(TextureTarget.Texture2D, 0);
			Program.Renderer.LastBoundTexture = null;
			Check(tried > 0 && wrong.Length == 0, "a picture that's let go takes its squeezed one along, unless another shows it too, and comes back, also with the card full (" + tried + " tried)" + wrong + ".");
		}

		private static bool Coprime(int a, int b)
		{
			while (b != 0) (a, b) = (b, a % b);
			return a == 1;
		}

		/// <summary>Compares a picture's file with what the graphics card has of it.</summary>
		/// <param name="worst">Raised to how far a visible dot's colour is off, on average, if it's more.</param>
		/// <returns>What is wrong, or null.</returns>
		private static string SameDots(Texture file, int name, ref double worst)
		{
			GL.BindTexture(TextureTarget.Texture2D, name);
			GL.GetTexLevelParameter(TextureTarget.Texture2D, 0, GetTextureParameter.TextureWidth, out int w);
			GL.GetTexLevelParameter(TextureTarget.Texture2D, 0, GetTextureParameter.TextureHeight, out int h);
			if (w != file.Width || h != file.Height) return w + " x " + h + " instead of " + file.Width + " x " + file.Height;
			byte[] a = file.Bytes, b = new byte[w * h * 4];
			GL.PixelStore(PixelStoreParameter.PackAlignment, 1);
			GL.GetTexImage(TextureTarget.Texture2D, 0, OpenTK.Graphics.OpenGL.PixelFormat.Rgba, PixelType.UnsignedByte, b);
			bool solid = file.GetTransparencyType() == TextureTransparencyType.Opaque;
			int each = a.Length / (w * h), row = a.Length / h;
			if (file.PixelFormat != OpenBveApi.Textures.PixelFormat.RGB && file.PixelFormat != OpenBveApi.Textures.PixelFormat.RGBAlpha && file.PixelFormat != OpenBveApi.Textures.PixelFormat.Paletted) return null;
			long off = 0, visible = 0, lost = 0, nearly = 0, half = 0, showing = 0;
			for (int y = 0; y < h; y++)
			for (int x = 0; x < w; x++)
			{
				int i = y * row + x * each, j = (y * w + x) * 4;
				int red, green, blue, alpha = 255;
				if (file.PixelFormat == OpenBveApi.Textures.PixelFormat.Paletted)
				{
					Color32 c = file.Palette32 != null && a[i] < file.Palette32.Length ? file.Palette32[a[i]] : new Color32(0, 0, 0, 255);
					red = c.R; green = c.G; blue = c.B;
					if (!solid) alpha = c.A;
				}
				else
				{
					red = a[i]; green = a[i + 1]; blue = a[i + 2];
					if (each == 4 && !solid) alpha = a[i + 3];
				}
				if (alpha == 255 && b[j + 3] < 247) lost++; // (3% see-through)
				else if (alpha == 255 && b[j + 3] != 255) nearly++;
				if (alpha > 0 && alpha < 255) half++;
				if (alpha == 0 && b[j + 3] > 8) showing++;
				if (alpha == 0) continue;
				visible++;
				off += Math.Abs(red - b[j]) + Math.Abs(green - b[j + 1]) + Math.Abs(blue - b[j + 2]);
			}
			double mean = off / (3.0 * Math.Max(1, visible));
			if (mean > worst) worst = mean;
			if (half < visible / 100) lost += nearly; // (a cut-out: OpenBVE draws what isn't quite solid in another pass)
			return mean > 8 ? mean.ToString("0.0", Inv) + " off" : lost > visible / 500 ? lost + " solid dots see-through" : showing > w * (long)h / 500 ? showing + " clear dots showing" : null;
		}

		// ---- the buttons, near their edges ----

		/// <summary>Every button pushed off its middle, on all four sides: it goes in, and nothing else does (PA pushed ICS
		/// too). All in one go, at the end: what they do (doors, horns) doesn't matter any more.</summary>
		private static void EdgeChecks(TrainBase train, bool conductor)
		{
			int done = 0;
			List<string> wrong = new List<string>();
			VrCabButtons.FakeTipCar = null;
			VrCabButtons.FakeTip = Program.Renderer.Camera.AbsolutePosition;
			VrCabButtons.Update(null, true, 0.02);
			foreach (VrCabButtons.Button b in VrCabButtons.Buttons.ToArray())
			{
				if (b.Def.Car >= 0 != conductor || !b.Placed) continue;
				if (b.Def.Keyed && VrKey.InUse) VrKey.TestPut(b.Def.Lock);
				Vector3 u = Vector3.Normalize(Vector3.Cross(b.Push, Math.Abs(b.Push.Y) < 0.9 ? Vector3.Down : Vector3.Right)), v = Vector3.Cross(b.Push, u);
				foreach (Vector3 off in new[] { u, -u, v, -v })
				{
					int[] before = VrCabButtons.Buttons.Select(o => o.Clicks).ToArray();
					double bottom = b.Def.Travel + 0.002;
					for (double a = -0.02; a < bottom + 0.022; a += 0.001)
					{
						double at = a <= bottom ? a : Math.Max(-0.02, 2 * bottom - a - 0.0);
						VrCabButtons.FakeTip = b.Face + b.Push * at + off * (0.55 * b.Radius);
						VrCabButtons.Update(null, true, 1.0 / 72.0);
					}
					VrCabButtons.FakeTip = b.Face - b.Push * 0.05;
					for (int i = 0; i < 12; i++) VrCabButtons.Update(null, true, 1.0 / 72.0);
					for (int i = 0; i < before.Length; i++)
					{
						VrCabButtons.Button o = VrCabButtons.Buttons[i];
						if (o == b && o.Clicks != before[i] + 1) wrong.Add(b.Def.Name + " clicked " + (o.Clicks - before[i]) + " times");
						if (o != b && o.Clicks != before[i]) wrong.Add(b.Def.Name + " pushed " + o.Def.Name + " too");
					}
				}
				done++;
			}
			VrCabButtons.FakeTip = null;
			VrCabButtons.ReleaseAll();
			if (done == 0) { Skip("the buttons' edges (no buttons)"); return; }
			Check(wrong.Count == 0, "each of the " + done + (conductor ? " conductor's" : "") + " buttons, pushed near its edge on all four sides, goes in alone" + (wrong.Count > 0 ? ": " + string.Join("; ", wrong.Distinct().Take(8)) : "") + ".");
			// a finger with none of them under it costs next to nothing
			System.Diagnostics.Stopwatch w = System.Diagnostics.Stopwatch.StartNew();
			VrCabButtons.FakeTip = Program.Renderer.Camera.AbsolutePosition;
			for (int i = 0; i < 50; i++) VrCabButtons.Update(null, true, 1.0 / 72.0);
			VrCabButtons.FakeTip = null;
			double ms = w.Elapsed.TotalMilliseconds / 50;
			Check(ms < 1.0, "the buttons take " + ms.ToString("0.00", Inv) + " ms of a frame.");
		}

		/// <summary>Two horn buttons, one under each hand: letting go of one doesn't stop the horn.</summary>
		private static void TwoHornsCheck(TrainBase train)
		{
			VrCabButtons.Button[] horns = VrCabButtons.Buttons.Where(b => b.Def.Car < 0 && b.Placed && b.Def.Command == Translations.Command.HornPrimary && b.Def.Mode == VrCabKit.Mode.Hold).ToArray();
			if (horns.Length < 2) return;
			void Both(double left, double right)
			{
				for (int i = 0; i < 30; i++)
				{
					double k = Math.Min(1.0, i / 20.0);
					VrCabButtons.FakeLeftTip = horns[0].Face + horns[0].Push * (-0.02 + (left + 0.02) * k);
					VrCabButtons.FakeTip = horns[1].Face + horns[1].Push * (-0.02 + (right + 0.02) * k);
					VrCabButtons.Update(null, true, 1.0 / 72.0);
				}
			}
			VrCabButtons.FakeTipCar = null;
			Both(horns[0].Def.Travel, horns[1].Def.Travel);
			bool both = HornSounding(train);
			for (int i = 0; i < 10; i++)
			{
				VrCabButtons.FakeLeftTip = horns[0].Face - horns[0].Push * 0.02;
				VrCabButtons.FakeTip = horns[1].Face + horns[1].Push * horns[1].Def.Travel;
				VrCabButtons.Update(null, true, 1.0 / 72.0);
			}
			bool one = HornSounding(train);
			VrCabButtons.FakeLeftTip = null;
			VrCabButtons.FakeTip = horns[1].Face - horns[1].Push * 0.02;
			for (int i = 0; i < 10; i++) VrCabButtons.Update(null, true, 1.0 / 72.0);
			bool none = HornSounding(train);
			VrCabButtons.FakeTip = null;
			Check(both && one && !none, "two horn buttons held: letting go of one doesn't stop the horn, letting go of both does.");
		}

		// ---- where the keyholes point ----

		/// <summary>Each keyhole looks straight out of the panel it's in (the R211A's conductor's switch stood 40 degrees askew),
		/// and so does each button lifted out of a wall.</summary>
		private static void SquareChecks(TrainBase train, bool conductor)
		{
			double worst = 0.0;
			string which = "";
			int n = 0;
			void See(string name, int carIndex, Vector3 at, Vector3 into)
			{
				if (!WallNormal(train, carIndex, at, into, out Vector3 normal)) return;
				double off = Math.Acos(Math.Min(1.0, Math.Abs(Vector3.Dot(normal, into)))) * 180.0 / Math.PI;
				n++;
				if (off > worst) { worst = off; which = name; }
			}
			for (int i = 0; i < VrKey.LockCount; i++)
			{
				if (VrKey.Keyhole(train, i, out Vector3 hole, out Vector3 inward, out _)) See("keyhole " + i, conductor ? VrConductor.Car : -1, hole, inward);
			}
			if (n == 0) return;
			Check(worst < 8.0, "each of the " + n + " keyhole(s) is square to the panel round it (" + worst.ToString("0.0", Inv) + " degrees off at most" + (worst > 0.1 ? ": " + which : "") + ").");
		}

		/// <summary>The panel round a point: the plane of what's hit 1 to 6 cm to its four sides, going the same way.</summary>
		private static bool WallNormal(TrainBase train, int carIndex, Vector3 at, Vector3 into, out Vector3 normal)
		{
			normal = Vector3.Zero;
			Vector3 u = Vector3.Normalize(Vector3.Cross(into, Math.Abs(into.Y) < 0.9 ? Vector3.Down : Vector3.Right)), v = Vector3.Cross(into, u);
			Vector3?[] hit = new Vector3?[4];
			for (int k = 0; k < 4; k++)
			{
				foreach (double d in new[] { 0.012, 0.02, 0.03, 0.045, 0.06 }) // (close by first: the R211A's switch is on a small box of its own)
				{
					Vector3 from = at + (k == 0 ? u : k == 1 ? -u : k == 2 ? v : -v) * d - into * 0.06;
					if (FirstHit(train, carIndex, from, into, 0.12, out double far)) { hit[k] = from + into * far; break; }
				}
				if (hit[k] == null) return false;
			}
			normal = Vector3.Normalize(Vector3.Cross(hit[0].Value - hit[1].Value, hit[2].Value - hit[3].Value));
			return true;
		}

		/// <summary>The nearest triangle of the driver's cab (carIndex below 0) or a car's body along a line.</summary>
		private static bool FirstHit(TrainBase train, int carIndex, Vector3 from, Vector3 way, double reach, out double far)
		{
			far = double.MaxValue;
			CarBase car = train.Cars[carIndex < 0 ? train.DriverCar : carIndex];
			if (!car.CarSections.TryGetValue(carIndex < 0 ? CarSectionType.Interior : CarSectionType.Exterior, out CarSection section)) return false;
			foreach (AnimatedObject e in section.Groups[0].Elements ?? new AnimatedObject[0])
			{
				ObjectState s = e?.internalObject;
				Mesh mesh = s?.Prototype?.Mesh;
				if (mesh?.Faces == null || e.CurrentState < 0 || VrCabKit.Carried(e)) continue;
				Matrix4D m = s.Rotate * s.Translation;
				foreach (MeshFace f in mesh.Faces)
				{
					// (the loader merges a model's faces into lists of triangles: read as fans, they gave panels askew)
					foreach (int[] t in VrKeySwitch.Triangles(f))
					{
						Vector3 a = VrCabTouch.ModelToWorld(m, mesh.Vertices[t[0]].Coordinates);
						if ((a - from).NormSquared() > 25.0) continue;
						Vector3 b = VrCabTouch.ModelToWorld(m, mesh.Vertices[t[1]].Coordinates), c = VrCabTouch.ModelToWorld(m, mesh.Vertices[t[2]].Coordinates);
						Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(way, e2);
						double det = Vector3.Dot(e1, p);
						if (Math.Abs(det) > 1e-12)
						{
							Vector3 q = from - a;
							double s1 = Vector3.Dot(q, p) / det;
							Vector3 r = Vector3.Cross(q, e1);
							double s2 = Vector3.Dot(way, r) / det, d = Vector3.Dot(e2, r) / det;
							if (s1 >= 0 && s2 >= 0 && s1 + s2 <= 1 && d >= 0 && d < far) far = d;
						}
					}
				}
			}
			return far <= reach;
		}

		// ---- a real pause ----

		private static int pauseSide;
		private static bool pauseHorn, pauseHeld, pausePicture;
		private static int pauseSounds;
		private static VrCabButtons.Button pauseButton;
		private static readonly System.Diagnostics.Stopwatch paused = new System.Diagnostics.Stopwatch();
		private const double PauseTime = 6.0;

		/// <summary>The doors told to shut and the horn held, then the pause panel for six seconds: time stands still, the horn
		/// is quiet, and it all goes on where it was.</summary>
		private static bool PauseStage(TrainBase train, double dt)
		{
			switch (stage)
			{
				case 57:
					VrCabButtons.FakeTipCar = null;
					if (frames++ == 0)
					{
						pauseSide = VrDoorPanel.Configured ? 0 : -1;
						if (pauseSide >= 0 && VrKey.InUse) VrKey.TestPut(0);
						if (pauseSide >= 0) VrDoorPanel.Press(train, VrDoorPanel.Action.OpenLeft);
						pauseButton = VrCabButtons.Buttons.Find(b => b.Def.Car < 0 && b.Placed && b.Def.Command == Translations.Command.HornPrimary && b.Def.Mode == VrCabKit.Mode.Hold);
					}
					VrCabButtons.FakeTip = pauseButton == null ? Program.Renderer.Camera.AbsolutePosition : pauseButton.Face + pauseButton.Push * Math.Min(pauseButton.Def.Travel + 0.001, -0.02 + 0.001 * frames);
					VrCabButtons.Update(null, true, dt);
					if (t < 0.8 || frames < 40) return false;
					pauseHorn = pauseButton != null && HornSounding(train);
					if (pauseSide >= 0) VrDoorPanel.Press(train, VrDoorPanel.Action.CloseLeft);
					pauseHeld = pauseSide >= 0 && VrDoorPanel.ClosingIn(pauseSide) > 0.5; // (the R62a's have no chime to wait for)
					pauseSounds = Sounds.HeardNow();
					pausePicture = false;
					paused.Restart();
					VrMenu.OpenInGame(null);
					Next(58);
					return false;
				case 58:
				{
					// the first frame after it
					double time = t;
					VrCabButtons.Update(null, true, dt);
					Check(time < 0.5, "after a pause of " + PauseTime.ToString("0", Inv) + " s the game goes on where it was (the first frame counts as " + time.ToString("0.00", Inv) + " s).");
					if (pauseHeld) Check(VrDoorPanel.Closing(pauseSide) && DoorsOpen(train, pauseSide), "doors told to shut just before a pause are still waiting to after it.");
					else if (pauseSide >= 0) Log("this train's doors shut without a warning: nothing waits through a pause.");
					VrCabButtons.FakeTip = null;
					Next(59);
					return false;
				}
				case 59:
					VrCabButtons.Update(null, true, dt);
					if (frames++ < 10) return false;
					if (frames == 11 && pauseSounds > 0) Check(Sounds.HeardNow() > 0, "the train's sounds go on after it (" + Sounds.HeardNow() + ").");
					if (pauseSide >= 0 && (VrDoorPanel.Closing(pauseSide) || DoorsOpen(train, pauseSide)) && t < 15.0) return false;
					if (pauseSide >= 0) Check(!VrDoorPanel.Closing(pauseSide) && !DoorsOpen(train, pauseSide), "and then they shut.");
					Next(99);
					return false;
			}
			return false;
		}

		/// <summary>A frame of the game while it's paused (no headset). True: close the game.</summary>
		internal static bool PausedFrame()
		{
			if (!paused.IsRunning || stage != 58) return false;
			TrainBase train = TrainManager.PlayerTrain;
			if (!pausePicture && paused.Elapsed.TotalSeconds > 0.5 * PauseTime)
			{
				pausePicture = true;
				if (pauseHorn) Check(!HornSounding(train) && !HornHeard(train), "the horn held in as you pause stops.");
				Check(Sounds.HeardNow() == 0, "nothing sounds while the game is paused (" + Sounds.HeardNow() + " of the " + pauseSounds + " sounds before it).");
				CarBase.VrTrainVisible = true;
				Snapshot("paused", true);
			}
			if (paused.Elapsed.TotalSeconds < PauseTime) return false;
			paused.Reset();
			VrMenu.Centre(VrMenu.Hit.Resume, -1, out double x, out double y);
			VrMenu.Click(x, y);
			t = 0.0;
			return false;
		}

		// ---- what's held, on the move ----

		/// <summary>Hands that keep still in the cab hold the handle, with the horn cord and then a window sash in the other hand,
		/// over half a kilometre of line, curves and grades and all: nothing they hold moves (DESIGN §17.44).</summary>
		private static void RideChecks(TrainBase train)
		{
			CarBase car = train.Cars[train.DriverCar];
			VrCord.Cord cord = VrCord.Cords.Count > 0 ? VrCord.Cords[0] : null;
			VrWindow.Window sash = VrWindow.Windows.Find(w => w.Car < 0);
			Vector3 at = Vector3.Zero;
			double moved = 0.0, slid = 0.0;
			int notches = 0;
			bool kept = true;
			string handle = "";
			// (one hand holds one thing at a time)
			for (int part = 0; part < 2; part++)
			{
				bool pulls = part == 0 && cord != null, slides = part == 1 && sash != null;
				void Hold(double grip)
				{
					if (pulls) CordHand(train, VrWalk.FromCar(car, at), grip, 1.0 / 72.0);
					if (slides) WindowHand(train, sash, VrWalk.FromCar(car, at), grip);
				}
				if (pulls && VrCord.Where(cord, out Vector3 h, out Vector3 d) || slides && VrWindow.Where(train, sash, out h, out d, out _))
				{
					at = VrWalk.ToCar(car, h);
					Hold(0.0);
					Hold(1.0);
					at = VrWalk.ToCar(car, h + d * (pulls ? 0.5 * cord.Travel : 0.2));
				}
				else if (pulls || slides) kept = false; // (not placed)
				for (int i = 0; i < 3; i++) Hold(1.0);
				double pull = cord?.Pull ?? 0.0, open = sash?.Open ?? 0.0;
				void Look()
				{
					if (pulls) { moved = Math.Max(moved, Math.Abs(cord.Pull - pull)); kept &= cord.Holder == 1; }
					if (slides) { slid = Math.Max(slid, Math.Abs(sash.Open - open)); kept &= sash.Holder == 1; }
				}
				Look();
				notches += VrCabHandle.RideTest(350, () =>
				{
					MoveTrain(train, 0.7);
					Program.TrainManager.UpdateTrainObjects(0.0, true);
					train.Cars[train.CameraCar].UpdateCamera(); // you ride along
					World.UpdateAbsoluteCamera(0.0);
					Hold(1.0);
					Look();
				}, out handle);
				Hold(0.0);
				VrCord.Fake = VrWindow.Fake = null;
				VrCord.ReleaseAll();
				VrWindow.ReleaseAll();
			}
			Check(kept && moved < 0.002 && slid < 0.002 && notches == 0, string.Format(Inv, "what still hands hold stays put over 490 m of line: {0}{1}{2}{3}.",
				handle.Length > 0 ? "the " + handle + " changed " + notches + " time(s)" : "no handle", cord != null ? ", the " + cord.Name + " moved " + (moved * 1000).ToString("0.0", Inv) + " mm" : "",
				sash != null ? ", the " + sash.Name + " slid " + (slid * 1000).ToString("0.0", Inv) + " mm" : "", kept ? "" : " (one was let go of)"));
		}

		// ---- the last things ----

		/// <summary>What goes wrong in a train's plugin at a key doesn't end the game (P, with the R142).</summary>
		private static void PluginChecks(TrainBase train)
		{
			if (train.Plugin == null) { Skip("a failing plugin (this train has none)"); return; }
			string wrong = "";
			foreach (VirtualKeys key in new[] { VirtualKeys.RaisePantograph, VirtualKeys.LowerPantograph, VirtualKeys.A1, VirtualKeys.WiperSpeedUp })
			{
				try
				{
					train.Plugin.KeyDown(key);
					train.Plugin.KeyUp(key);
				}
				catch (Exception ex)
				{
					wrong += " " + key + ": " + ex.GetType().Name;
				}
			}
			Check(wrong.Length == 0, "whatever the train's plugin does with a key, the game goes on" + wrong + ".");
		}

		/// <summary>The controls file: the rows a cab's VR controls add while the game runs are not the player's.</summary>
		private static void ControlsFileCheck()
		{
			string file = Path.Combine(Path.GetTempPath(), "openbve-vr-controls-" + System.Diagnostics.Process.GetCurrentProcess().Id + ".cfg");
			try
			{
				Interface.SaveControls(file, Interface.CurrentControls);
				string text = File.ReadAllText(file);
				int touch = Interface.CurrentControls.Count(c => c.Method == ControlMethod.Touch);
				Check(text.Length > 1000 && text.IndexOf("touch", StringComparison.OrdinalIgnoreCase) < 0, "saving the keys leaves out the cab's own controls (" + touch + " of them).");
			}
			finally
			{
				File.Delete(file);
			}
		}

		/// <summary>A small route pack written and read back, and a damaged one: an error, not a hang or a crash.</summary>
		private static void PackCheck()
		{
			string file = Path.Combine(Path.GetTempPath(), "openbve-vr-" + System.Diagnostics.Process.GetCurrentProcess().Id + ".obvrpack");
			try
			{
				RoutePack p = new RoutePack { RouteName = "A route", LayerSize = 4, LayersPerArray = 8, CabEyeHeight = 2.4f, CabEyeSide = 0.7f, CabEyeAhead = -0.5f };
				for (int l = 0; l < 2; l++) p.Layers.Add(Enumerable.Range(0, 64).Select(i => (byte)(i * 3 + l)).ToArray());
				p.Meshes.Add(new PackMesh { Vertices = Enumerable.Range(0, 3 * RoutePack.FloatsPerVertex).Select(i => i * 0.5f).ToArray(), RunArray = new[] { 0 }, RunFirst = new[] { 0 }, RunCount = new[] { 3 }, RunKind = new[] { 1 }, CentreX = 1f, Radius = 2f });
				double[] one = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 5, 6, 7, 1 };
				p.Objects.Add(new PackObject { Mesh = 0, Matrix = one, Start = 10, End = 20 });
				p.Cab.Add(new PackObject { Mesh = 0, Matrix = one, Start = double.MinValue, End = double.MaxValue });
				for (int i = 0; i < 2; i++) p.Track.Add(new PackTrackPoint { TrackPosition = 5 * i, Z = 5 * i, DirZ = 1, UpY = 1 });
				p.Stations.Add(new PackStation { Name = "First", StopPosition = 4 });
				p.Save(file);
				p.Save(file); // over the last one
				RoutePack q = RoutePack.Load(file);
				bool same = q.RouteName == p.RouteName && q.Layers.Count == 2 && q.Layers[1].SequenceEqual(p.Layers[1]) && q.Meshes.Count == 1 && q.Meshes[0].RunKind[0] == 1 && q.Meshes[0].RunCount[0] == 3 &&
				            q.Meshes[0].Vertices.Length == p.Meshes[0].Vertices.Length && q.Objects.Count == 1 && q.Objects[0].Matrix.SequenceEqual(one) && q.Objects[0].End == 20 && q.Cab.Count == 1 &&
				            q.Track.Count == 2 && q.Stations[0].Name == "First" && Math.Abs(q.CabEyeHeight - 2.4) < 1e-3 && !File.Exists(file + ".part");
				byte[] whole = File.ReadAllBytes(file);
				int refused = 0;
				foreach (int cut in new[] { 0, 5, whole.Length / 2, whole.Length - 9 })
				{
					File.WriteAllBytes(file, whole.Take(cut).ToArray());
					try { RoutePack.Load(file); } catch (Exception) { refused++; }
				}
				Check(same && refused == 4, "a route pack for the Quest app reads back as it was written, and a cut-off one is refused (" + refused + " of 4).");
			}
			finally
			{
				File.Delete(file);
			}
		}

		/// <summary>How much of a picture is different from another of the same view: the share of its points where a colour is
		/// off by more than `level`.</summary>
		private static double Differs(byte[] a, byte[] b, int level)
		{
			if (a == null || b == null || a.Length != b.Length) return 1.0;
			int n = 0;
			for (int i = 0; i < a.Length; i += 4)
			{
				if (Math.Abs(a[i] - b[i]) > level || Math.Abs(a[i + 1] - b[i + 1]) > level || Math.Abs(a[i + 2] - b[i + 2]) > level) n++;
			}
			return 4.0 * n / a.Length;
		}

		private const string NoFast = "faster drawing against plain (it is off in this run)";

		/// <summary>"Faster drawing" on: this view drawn with it and without is the same picture.</summary>
		private static void FastCheck(string name, byte[] fast)
		{
			if (!VrTexArray.Active) { if (!skipped.Contains(NoFast)) Skip(NoFast); return; }
			VrTexArray.Active = false;
			byte[] plain;
			try { plain = Snapshot(name + "-plain", true); }
			finally { VrTexArray.Active = true; }
			double off = Differs(fast, plain, 48);
			Check(off < 0.02, "faster drawing shows the same picture (" + name + ": " + (100 * off).ToString("0.0", Inv) + " % of it differs).");
		}

		/// <summary>Everything that waits for the end of the run.</summary>
		private static void LastChecks(TrainBase train)
		{
			bool conductor = VrConductor.Active;
			SquareChecks(train, conductor);
			EdgeChecks(train, conductor);
			if (!conductor) TwoHornsCheck(train);
			PluginChecks(train);
			ControlsFileCheck();
			PackCheck();
			VrMenu.SelfTest(Check);
			long more = LibRender2.Textures.TextureManager.UploadCount - uploadsBefore;
			Log(more + " picture(s) asked for that weren't on the graphics card, during the run.");
			FixChecks(train);
			Check(black.Count == 0, "every picture shows something" + (black.Count == 0 ? "." : ": " + string.Join(", ", black) + " is all black."));
		}
	}
}
