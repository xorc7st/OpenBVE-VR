// OpenBVE VR: the self-test's checks of the signs changed by hand (VrRollsign, VrFrontSign, DESIGN §17.53): made-up hands take
// the key, wind a sign and set the front one, and every car has to show what they set.
using System;
using System.Linq;
using LibRender2.Trains;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Textures;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static partial class VrSelfTest
	{
		private static void SignChecks(TrainBase train)
		{
			if (VrRollsign.Signs.Count == 0)
			{
				Check(!VrRollsign.Made && VrFrontSign.Parts.Count == 0, "this train has no roll signs, and no key for them.");
				return;
			}
			var cam = Program.Renderer.Camera;
			int ci = Math.Max(0, Math.Min(train.Cars.Length - 1, train.CameraCar));
			CarBase car = train.Cars[ci];
			bool seated = VrWalk.Seated;
			double[] before = VrRollsign.Signs.Select(s => s.At).ToArray();
			Vector3 head = cam.AbsolutePosition, right = cam.AbsoluteSide, back = -cam.AbsoluteDirection, up = cam.AbsoluteUp;
			void Run(int n)
			{
				for (int i = 0; i < n; i++) VrRollsign.Update(null, null, head, right, back, up, 1.0, 1.0 / 72.0);
			}
			void Fist(int g, Vector3 p, Vector3 x, Vector3 y, Vector3 z, double grip) => VrRollsign.Fake[g] = new VrRollsign.FakeHand { Position = p, X = x, Y = y, Z = z, Grip = grip };
			// a hand that has, or would have, the key here
			void Hold(int g, Vector3 o, Vector3 y, Vector3 z, double grip)
			{
				VrRollsign.GripFor(g, o, y, z, 1.0, out Vector3 p, out Vector3 gx, out Vector3 gy, out Vector3 gz);
				Fist(g, p, gx, gy, gz, grip);
			}
			void Picture(string name, Vector3 from, Vector3 to)
			{
				Vector3 eye = VrWalk.ToCar(car, from);
				View(train, ci, eye, VrWalk.ToCar(car, to) - eye, name);
			}
			string Name(int g) => g == 0 ? "left" : "right";
			string Reading(VrRollsign.Sign s) => (s.Reading + 1) + " of " + s.Readings.Length + ", " + s.Readings[s.Reading];

			// every car has every sign, and shows what it's wound to
			for (int c = 0; c < train.Cars.Length; c++) VrWalk.Place(train, c);
			string Wrong(VrRollsign.Sign sign)
			{
				for (int c = 0; c < train.Cars.Length; c++) VrWalk.Place(train, c);
				foreach (VrRollsign.Strip s in sign.Strips)
				{
					double at = s.Same != null ? s.Middles[s.Same[sign.Reading]] : s.Middles[sign.Reading], want = (at - s.Middles[s.Start]) / s.Size;
					want -= Math.Floor(want);
					for (int c = 0; c < s.Parts.Length; c++)
					{
						if (s.Parts[c] == null) continue;
						ObjectState o = s.Parts[c].internalObject;
						double got = s.Across ? o.TextureTranslation.Row3.X : o.TextureTranslation.Row3.Y, off = Math.Abs(got - want);
						if (Math.Min(off, 1.0 - off) > 1e-4) return "car " + (c + 1) + "'s is " + (off * s.Size).ToString("0", Inv) + " pixels off";
						if (!o.VrSlides || o.Prototype.Mesh.Materials.Any(m => m.WrapMode != OpenGlTextureWrapMode.RepeatRepeat)) return "car " + (c + 1) + "'s picture doesn't move";
					}
				}
				return "";
			}
			foreach (VrRollsign.Sign sign in VrRollsign.Signs)
			{
				int[] none = Enumerable.Range(0, train.Cars.Length).Where(c => sign.Strips.All(s => s.Parts[c] == null)).ToArray();
				string wrong = "";
				foreach (int k in new[] { sign.Readings.Length - 1, sign.Readings.Length / 2, 0 })
				{
					VrRollsign.Set(sign, k);
					if (wrong.Length == 0) wrong = Wrong(sign);
				}
				Check(none.Length == 0 && wrong.Length == 0, "every car's " + sign.Name + " sign shows the reading it's wound to" + (none.Length > 0 ? " (car " + (none[0] + 1) + " has none)" : wrong.Length > 0 ? " (" + wrong + ")" : "") + ".");
			}

			// the holes: each on the face of a wall
			string bad = "";
			foreach (VrRollsign.Sign sign in VrRollsign.Signs)
			{
				for (int side = 0; side < 2; side++)
				{
					double t = side == 1 ? -1.0 : 1.0;
					Vector3 at = new Vector3(t * sign.Hole.X, sign.Hole.Y, t * sign.Hole.Z), way = new Vector3(t * sign.Inward.X, sign.Inward.Y, t * sign.Inward.Z);
					if (!VrRollsign.Hole(train, ci, sign, side == 1, out Vector3 h, out Vector3 inw, out _)) { bad += " " + sign.Name + " (car has none)"; continue; }
					double apart = (VrWalk.ToCar(car, h) - at).Norm() + (VrWalk.ToCar(car, h + inw) - at - way).Norm();
					VrSurface.Reset();
					VrSurface.Near(train, ci, at - way * 0.3, true);
					bool hit = VrSurface.Hit(at - way * 0.2, way, 0.4, out double far, out Vector3 normal);
					// (a train has its cab on one side only: the wall behind it can be another car's part)
					if (apart > 0.002 || !hit || Math.Abs(far - 0.2) > 0.01 || Math.Abs(Vector3.Dot(normal, way)) < 0.95)
					{
						bad += " " + sign.Name + (side == 1 ? "'s other side" : "") + " (" + (apart > 0.002 ? "the car's part is " + (apart * 100).ToString("0.0", Inv) + " cm away" : !hit ? "no wall" : "the wall is " + ((far - 0.2) * 100).ToString("0.0", Inv) + " cm behind it") + ")";
					}
				}
			}
			Check(bad.Length == 0, "the key's holes are on the walls of car " + (ci + 1) + ", on both sides" + (bad.Length > 0 ? ", but not:" + bad : "") + ".");

			Check(VrRollsign.Made, "the key for the signs was made.");
			if (!VrRollsign.Made)
			{
				Restore(before);
				return;
			}
			VrRollsign.Fake[0] = null;
			Hold(1, head - up * 5.0, right, -up, 0.0); // (a hand well away: the key stays where Update puts it, for the pictures too)
			VrWalk.Seated = true;
			Run(2);
			bool away = (VrRollsign.Position - head).Norm() > 500.0;
			VrWalk.Seated = false;
			Run(2);
			Vector3 belt = VrRollsign.Sleeve;
			VrKey.Belt(VrKey.Hip, head, right, back, up, 1.0, out Vector3 doorKey, out _, out _, out _);
			VrRadio.Belt(1 - VrKey.Hip, head, right, back, up, 1.0, out Vector3 radio, out _, out _, out _);
			double near = Math.Min((belt - doorKey).Norm(), (belt - radio).Norm());
			Check(away && VrRollsign.At == VrRollsign.Where.Belt && near > 0.15, "the signs' key is on the belt while you stand, " + near.ToString("0.00", Inv) + " m from the next thing there, and out of the way in the seat.");
			Picture("sign-key-belt", head - back * 0.05, belt);

			// in front of the sign box, as a person stands there
			VrRollsign.Sign first = VrRollsign.Signs[0];
			VrRollsign.Hole(train, ci, first, false, out Vector3 hole, out Vector3 inward, out Vector3 boxUp);
			Vector3 rightHere = Vector3.Cross(boxUp, inward);
			head = hole - inward * 0.60 + boxUp * 0.05;
			back = -inward;
			right = rightHere;
			up = boxUp;
			Picture("sign-box", head - inward * 0.25, hole - boxUp * 0.15 + rightHere * 0.10);

			for (int g = 1; g >= 0; g--)
			{
				int other = 1 - g;
				VrRollsign.Set(first, first.Readings.Length / 2);
				VrRollsign.Fake[other] = null;
				// off the belt: a hand that closes beside it, an open one on it, and then a closing one
				Run(2);
				Vector3 o = VrRollsign.Position, y = VrRollsign.Up, z = VrRollsign.Into;
				Hold(g, o + up * 0.25, y, z, 0.0); Run(3);
				Hold(g, o + up * 0.25, y, z, 1.0); Run(3);
				bool far = VrRollsign.Holder >= 0;
				Hold(g, o, y, z, 0.0); Run(20);
				bool open = VrRollsign.Holder >= 0;
				Hold(g, o, y, z, 1.0); Run(2);
				Check(!far && !open && VrRollsign.Holder == g && VrGrip.Busy(g) && !VrGrip.Busy(other), "the " + Name(g) + " hand takes the signs' key off the belt when it closes on it, and only then.");

				// in the hand: the sleeve in the fist, not mirrored
				Vector3 seen = head + inward * 0.35 - boxUp * 0.10, kz = Vector3.Normalize(inward + boxUp * 0.3), ky = Vector3.Normalize(rightHere * (g == 0 ? -1.0 : 1.0) - kz * Vector3.Dot(rightHere * (g == 0 ? -1.0 : 1.0), kz));
				Hold(g, seen, ky, kz, 1.0); Run(3);
				VrRollsign.FakeHand f = VrRollsign.Fake[g].Value;
				double turned = Vector3.Dot(Vector3.Cross(VrRollsign.Right, VrRollsign.Up), VrRollsign.Into), hand = Vector3.Dot(Vector3.Cross(f.X, f.Y), f.Z);
				double off = (VrHands.InGrip(g, VrHands.CrankHold.At, f.Position, f.X, f.Y, f.Z, 1.0) - VrRollsign.Sleeve).Norm();
				Check((VrRollsign.Position - seen).Norm() < 1e-6 && off < 1e-6 && Math.Abs(turned - 1.0) < 1e-6 && Math.Abs(hand + 1.0) < 1e-6, "in the " + Name(g) + " hand its sleeve is in the fist, and neither is mirrored.");
				VrHands.ShowHolding(g, VrHands.CrankHold, f.Position, f.X, f.Y, f.Z);
				Picture("sign-key-" + Name(g), head, VrRollsign.Sleeve);
				VrHands.HideForPicture(g);

				// into the hole, at a slant; the drawn hand goes to the sleeve
				int ins = VrRollsign.Inserts;
				Vector3 slant = Vector3.Normalize(inward + rightHere * 0.45 + boxUp * 0.3), sy = Vector3.Normalize(-boxUp - slant * Vector3.Dot(-boxUp, slant));
				Hold(g, hole - slant * (VrRollsign.Tip + 0.06), sy, slant, 1.0); Run(3);
				bool early = VrRollsign.At == VrRollsign.Where.Hole;
				Hold(g, hole - slant * VrRollsign.Tip, sy, slant, 1.0); Run(2);
				Check(!early && VrRollsign.At == VrRollsign.Where.Hole && VrRollsign.In == first && VrRollsign.Car == ci && !VrRollsign.Other && VrRollsign.Inserts == ins + 1 && VrRollsign.Holder == g,
					"brought to the hole it goes in, and not 6 cm before it.");
				Vector3 q = VrHands.InGrip(g, VrHands.CrankHold.At, VrRollsign.Fake[g].Value.Position, VrRollsign.Fake[g].Value.X, VrRollsign.Fake[g].Value.Y, VrRollsign.Fake[g].Value.Z, 1.0) - hole;
				double angle = Math.Atan2(Vector3.Dot(q, rightHere), Vector3.Dot(q, boxUp));
				void Wind(double turn, int steps)
				{
					for (int i = 0; i < steps; i++)
					{
						angle += turn / steps;
						VrRollsign.AtWall(g, VrRollsign.SleeveAt(hole, inward, boxUp, angle), inward, boxUp, 1.0, out Vector3 p, out Vector3 x, out Vector3 fy, out Vector3 fz);
						Fist(g, p, x, fy, fz, 1.0);
						Run(1);
					}
				}
				Wind(0.0, 30);
				bool held = VrHands.ShowHolding(g, VrHands.CrankHold); // (where the hand on the crank is drawn now)
				Vector3 sleeve = VrRollsign.Sleeve;
				Picture("sign-wind-" + Name(g), head + boxUp * 0.12 - rightHere * 0.05, sleeve);
				Picture("sign-wind-" + Name(g) + "-side", sleeve + rightHere * (g == 0 ? -0.38 : 0.38) + boxUp * 0.16 - inward * 0.10, sleeve);
				VrHands.HideForPicture(g);
				Check(held, "the hand on the crank is drawn there.");

				// wound: a third of a turn a reading, both ways, with a click at each
				double was = first.At;
				int clicks = VrRollsign.Clicks;
				Wind(4.0 * VrRollsign.PerReading, 80);
				double on = first.At - was;
				int ticks = VrRollsign.Clicks - clicks;
				string wrong = Wrong(first);
				Wind(-3.0 * VrRollsign.PerReading, 60);
				double back1 = first.At - was;
				Check(Math.Abs(on - 4.0) < 0.35 && ticks >= 3 && ticks <= 5 && Math.Abs(back1 - 1.0) < 0.35, "wound " + (4.0 / 3.0).ToString("0.0", Inv) + " turns clockwise the sign goes on " + on.ToString("0.0", Inv) + " readings with " + ticks + " clicks, and back again the other way (" + back1.ToString("0.0", Inv) + ").");

				// an end of the roll: it stops there, however far the hand goes on, and comes back with it at once
				int last = first.Readings.Length - 1, stops = VrRollsign.Stops;
				VrRollsign.Set(first, last - 0.4);
				Wind(3.0 * VrRollsign.PerReading, 60);
				bool at = first.At == last && VrRollsign.Stops == stops + 1;
				Wind(-1.0 * VrRollsign.PerReading, 20);
				double less = last - first.At;
				Check(at && less > 0.6 && less < 1.4, "at the end of the roll it stops" + (at ? "" : " (it didn't: " + first.At.ToString("0.00", Inv) + " of " + last + ", " + (VrRollsign.Stops - stops) + " stops)") + ", and wound back it comes back at once (" + less.ToString("0.0", Inv) + " readings for a third of a turn).");

				// let go between two readings; taken again; the other hand; pulled out; let go in the air
				VrRollsign.Set(first, 5.3);
				VrRollsign.FakeHand here = VrRollsign.Fake[g].Value;
				Fist(g, here.Position, here.X, here.Y, here.Z, 0.0); Run(60);
				bool settled = VrRollsign.At == VrRollsign.Where.Hole && VrRollsign.Holder < 0 && first.At == 5.0 && Wrong(first).Length == 0;
				VrRollsign.AtWall(other, VrRollsign.Sleeve, inward, boxUp, 1.0, out Vector3 op, out Vector3 ox, out Vector3 oy, out Vector3 oz);
				VrRollsign.Fake[g] = null;
				Fist(other, op, ox, oy, oz, 0.0); Run(20);
				Fist(other, op, ox, oy, oz, 1.0); Run(2);
				bool again = VrRollsign.Holder == other && VrRollsign.At == VrRollsign.Where.Hole;
				Fist(other, op - inward * 0.12, ox, oy, oz, 1.0); Run(2);
				bool pulled = VrRollsign.Holder == other && VrRollsign.At == VrRollsign.Where.Hand;
				Fist(other, op - inward * 0.12, ox, oy, oz, 0.0); Run(20);
				bool home = VrRollsign.Holder < 0 && VrRollsign.At == VrRollsign.Where.Belt && first.At == 5.0;
				Check(settled && again && pulled && home, "let go, the sign settles on the nearest reading and the key stays in; the other hand takes it and pulls it out; let go in the air it's back on the belt" +
					(settled ? "" : " (it didn't settle: " + first.At.ToString("0.00", Inv) + ")") + (again ? "" : " (not taken again)") + (pulled ? "" : " (not pulled out)") + (home ? "" : " (not back on the belt)") + ".");
				Check(wrong.Length == 0, "after winding, every car shows " + Reading(first) + (wrong.Length > 0 ? " (" + wrong + ")" : "") + ".");
				VrRollsign.Fake[other] = null;
				Hold(g, head - up * 5.0, right, -up, 0.0); Run(2);
			}

			// left in the hole: it stays while you're near, and is back on the belt when you walk off
			{
				VrRollsign.AtWall(1, VrRollsign.SleeveAt(hole, inward, boxUp, 0.5), inward, boxUp, 1.0, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z);
				VrRollsign.Fake[0] = null;
				Hold(1, VrRollsign.Position, VrRollsign.Up, VrRollsign.Into, 0.0); Run(20);
				Hold(1, VrRollsign.Position, VrRollsign.Up, VrRollsign.Into, 1.0); Run(2);
				Hold(1, hole - inward * VrRollsign.Tip, -boxUp, inward, 1.0); Run(3);
				Fist(1, p, x, y, z, 0.0); Run(30);
				bool stays = VrRollsign.At == VrRollsign.Where.Hole && VrRollsign.Holder < 0;
				Vector3 there = head;
				head -= inward * 0.9 + rightHere * 1.5; Run(3);
				stays &= VrRollsign.At == VrRollsign.Where.Hole;
				head += rightHere * 5.5; Run(3);
				bool gone = VrRollsign.At == VrRollsign.Where.Belt;
				head = there; Run(1);
				Check(stays && gone, "let go of in the hole the key stays there while you're near, and is on your belt again when you've walked away" + (stays ? "" : " (it didn't stay)") + (gone ? "" : " (it was left behind)") + ".");
			}

			// pulled out while the train runs: the drawn hand goes along with the real one, and isn't left behind
			{
				Hold(1, VrRollsign.Position, VrRollsign.Up, VrRollsign.Into, 0.0); Run(20);
				Hold(1, VrRollsign.Position, VrRollsign.Up, VrRollsign.Into, 1.0); Run(2);
				Hold(1, hole - inward * VrRollsign.Tip, -boxUp, inward, 1.0); Run(3);
				VrRollsign.AtWall(1, VrRollsign.Sleeve, inward, boxUp, 1.0, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z);
				Fist(1, p, x, y, z, 1.0); Run(30);
				bool wound = VrRollsign.At == VrRollsign.Where.Hole && VrRollsign.Holder == 1;
				Vector3 along = rightHere * 0.35; // (90 km/h, 72 pictures a second)
				double most = 0.0;
				int drawn = 0;
				for (int i = 0; i < 12; i++)
				{
					Vector3 now = p - inward * 0.12 + along * i;
					Fist(1, now, x, y, z, 1.0);
					Run(1);
					if (!(VrHands.FixedAt(1) is Vector3 at)) continue;
					drawn++;
					most = Math.Max(most, (at - now).Norm());
				}
				Check(wound && VrRollsign.At == VrRollsign.Where.Hand && drawn > 3 && most < 0.2, "pulled out on a moving train, the key's hand is drawn where the real one is, " + (most * 100).ToString("0", Inv) + " cm off at most while it goes back there (" + drawn + " frames).");
				Fist(1, p, x, y, z, 0.0); Run(20);
			}

			// pictures: the box and the window from outside, at another reading than the train came with
			foreach (VrRollsign.Sign sign in VrRollsign.Signs) VrRollsign.Set(sign, Math.Min(sign.Readings.Length - 1, sign.Name == "front" ? 5 : 2));
			Hold(1, head - up * 5.0, right, -up, 0.0); Run(1);
			Picture("sign-box-after", head - inward * 0.25, hole - boxUp * 0.15 + rightHere * 0.10);
			Picture("sign-outside", hole + inward * 2.6 - boxUp * 0.2 + rightHere * 0.15, hole - boxUp * 0.25 + rightHere * 0.15);
			VrRollsign.Sign front = VrRollsign.Signs.Find(s => s.Name == "front");
			if (front != null && VrRollsign.Hole(train, ci, front, false, out Vector3 fh, out Vector3 fi, out Vector3 fu)) Picture("sign-front-lock", fh - fi * 0.9 + fu * 0.3, fh + fu * 0.2);
			FrontSignChecks(train);
			Vector3 ahead = new Vector3(0.0, 2.4, Program.Renderer.Camera.Alignment.Position.Z);
			CarBase lead = train.Cars[0];
			ahead.Z = lead.Length * 0.5;
			View(train, 0, ahead + new Vector3(-0.7, 0.2, 2.8), new Vector3(0.35, -0.02, -1.0), "sign-front");

			VrRollsign.Fake[0] = VrRollsign.Fake[1] = null;
			Restore(before);
			VrWalk.Seated = seated;
			VrRollsign.HandsOff();
			head = cam.AbsolutePosition; right = cam.AbsoluteSide; back = -cam.AbsoluteDirection; up = cam.AbsoluteUp;
			Run(2);
		}

		/// <summary>The door key by itself (DESIGN §17.53): its picture is on it, its square end fits the keyway, and two pictures of it
		/// held up in front of the driver's eyes.</summary>
		private static void KeyLook(TrainBase train)
		{
			StaticObject model = VrKey.Model;
			if (model?.Mesh == null) return; // (a train without a door panel has no key)
			double end = 0.0;
			foreach (VertexTemplate v in model.Mesh.Vertices) if (v.Coordinates.Z > -0.009) end = Math.Max(end, Math.Sqrt(v.Coordinates.X * v.Coordinates.X + v.Coordinates.Y * v.Coordinates.Y));
			bool textured = false;
			for (int i = 0; i < model.Mesh.Materials.Length; i++) textured |= model.Mesh.Materials[i].DaytimeTexture != null && Program.CurrentHost.LoadTexture(ref model.Mesh.Materials[i].DaytimeTexture, OpenGlTextureWrapMode.ClampClamp);
			Check(new[] { VrCabButtons.ClickSound("ButtonPress.wav"), VrCabButtons.ClickSound("SignTick.wav"), VrConductor.BuzzStart }.OfType<SoundManager.SoundBuffer>().All(b => b.Loaded == SoundManager.SoundBufferState.Loaded),
				"the cab's own sounds are read in before a button is pressed.");
			Check(textured && end > 0.8 * VrKeySwitch.Keyway && end < VrKeySwitch.Keyway, "the door key has its picture, and its square end fits the keyway (" + (end * 1000).ToString("0.0", Inv) + " mm to a corner, the keyway " + (VrKeySwitch.Keyway * 1000).ToString("0.0", Inv) + ").");
			var cam = Program.Renderer.Camera;
			Vector3 d = cam.AbsoluteDirection, r = cam.AbsoluteSide, u = cam.AbsoluteUp, middle = cam.AbsolutePosition + d * 0.45 + r * 0.05;
			for (int side = 0; side < 2; side++)
			{
				// the shank up and to the left; the VAPOR side towards you, then the other
				Vector3 y = side == 0 ? -d : d, z = Vector3.Normalize(u * 0.8 - r * 0.6), x = Vector3.Cross(y, z);
				VrKey.Shown = () => VrKey.Place(middle + z * 0.030, x, y, z);
				CloseUp(train, side == 0 ? "key-look" : "key-look-back", middle, d, 0.17, 0.0, train.DriverCar);
				if (side != 0) continue;
				VrHands.GripForKeyPinch(1, VrKey.HoldAt, y, z, 1.0, out Vector3 p, out Vector3 gx, out Vector3 gy, out Vector3 gz);
				VrHands.OnKey(1, true, p, gx, gy, gz);
				if (VrHands.ShowHeldForPicture(1)) CloseUp(train, "key-look-hand", middle, d, 0.30, 0.0, train.DriverCar);
				VrHands.HideForPicture(1);
				VrHands.OnKey(1, false);
			}
			VrKey.Shown = null;
		}

		private static void Restore(double[] at)
		{
			for (int i = 0; i < at.Length; i++) VrRollsign.Set(VrRollsign.Signs[i], at[i]);
		}

		/// <summary>The R32's front sign: a hand turns the knob, and both ends of the train show its place.</summary>
		private static void FrontSignChecks(TrainBase train)
		{
			if (VrFrontSign.Parts.Count == 0) return;
			int start = VrFrontSign.Place, n = VrFrontSign.Places.Length;
			string Shown()
			{
				for (int c = 0; c < train.Cars.Length; c++) VrWalk.Place(train, c);
				string want = "/" + VrFrontSign.Places[VrFrontSign.Place] + ".b3d";
				string[] wrong = VrFrontSign.Parts.Where(o => o.CurrentState < 0 || !o.StateFiles[o.CurrentState].EndsWith(want, StringComparison.OrdinalIgnoreCase)).Select(o => o.CurrentState < 0 ? "nothing" : o.StateFiles[o.CurrentState]).ToArray();
				return wrong.Length == 0 ? "" : "one shows " + wrong[0];
			}
			string off = "";
			for (int i = 0; i < n && off.Length == 0; i++)
			{
				VrFrontSign.Set(i);
				off = Shown();
				if (off.Length > 0) off = " (at " + VrFrontSign.Places[i] + " " + off + ")";
			}
			// at both ends of the train, facing out
			double[] ends = VrFrontSign.Parts.Select(o => (double)o.States[0].Prototype.Mesh.Vertices[0].Coordinates.Z).ToArray();
			Check(off.Length == 0 && VrFrontSign.Parts.Count == 2 && ends[0] * ends[1] < 0.0, "both ends of the train show each of the front sign's " + n + " places" + off + (VrFrontSign.Parts.Count != 2 ? " (" + VrFrontSign.Parts.Count + " signs)" : ends[0] * ends[1] >= 0.0 ? " (both signs face the same way)" : "") + ".");
			VrFrontSign.Set(start);
			if (VrConductor.Active) { VrFrontSign.Set(Array.IndexOf(VrFrontSign.Places, "A")); return; }
			Check(VrFrontSign.Made && VrFrontSign.Dial(train, out _, out _, out _), "the front sign's knob is on the cab's dial.");
			if (!VrFrontSign.Made || !VrFrontSign.Dial(train, out Vector3 at, out Vector3 inward, out Vector3 up)) return;
			Vector3 face = at - inward * VrFrontSign.Height;
			void Run(int k)
			{
				for (int i = 0; i < k; i++) VrFrontSign.Update(null, null, 1.0, 1.0 / 72.0);
			}
			void Hand(double wrist, double grip, double away)
			{
				VrFrontSign.OnKnob(1, face - inward * away, inward, up, wrist, 1.0, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z);
				VrFrontSign.Fake = new VrRollsign.FakeHand { Position = p, X = x, Y = y, Z = z, Grip = grip };
			}
			double step = 2.0 * Math.PI / n, turn = Math.PI * 0.9;
			void Turn(double by, int steps)
			{
				for (int i = 0; i < steps; i++) { turn += by / steps; Hand(turn, 1.0, 0.0); Run(1); }
			}
			Hand(turn, 1.0, 0.2); Run(3);
			bool far = VrFrontSign.Holder >= 0;
			Hand(turn, 0.0, 0.0); Run(20);
			bool open = VrFrontSign.Holder >= 0;
			Hand(turn, 1.0, 0.0); Run(2);
			Check(!far && !open && VrFrontSign.Holder == 1 && VrGrip.Busy(1), "a hand that closes round the knob has it.");
			int clicks = VrFrontSign.Clicks;
			Turn(5.0 * step, 40);
			bool on = VrFrontSign.Place == (start + 5) % n && VrFrontSign.Clicks == clicks + 5;
			string onSign = Shown();
			Run(30);
			VrHands.ShowHolding(1, VrHands.KnobHold);
			int ci = train.DriverCar;
			CarBase car = train.Cars[ci];
			Vector3 side = Vector3.Cross(up, inward);
			void Picture(string name, Vector3 from, Vector3 to)
			{
				Vector3 eye = VrWalk.ToCar(car, from);
				View(train, ci, eye, VrWalk.ToCar(car, to) - eye, name);
			}
			Picture("sign-knob-hand", face - inward * 0.42 + up * 0.10 - side * 0.10, face);
			Picture("sign-knob-hand-side", face - inward * 0.10 + up * 0.12 - side * 0.36, face);
			VrHands.HideForPicture(1);
			Turn(-(start + 5.0 + 3.0) * step, 160);
			bool round = VrFrontSign.Place == n - 3;
			Hand(turn, 0.0, 0.0); Run(20);
			bool free = VrFrontSign.Holder < 0;
			Check(on && onSign.Length == 0 && round && free, "it goes from place to place with the wrist, with a click at each, and all the way round" + (on ? "" : " (5 places' turn made it " + VrFrontSign.Places[VrFrontSign.Place] + ")") + (onSign.Length > 0 ? " (" + onSign + ")" : "") + (round ? "" : " (not round past the top: at " + VrFrontSign.Place + ")") + (free ? "" : " (it doesn't let go)") + ".");
			VrFrontSign.Fake = null;
			VrFrontSign.Set(Array.IndexOf(VrFrontSign.Places, "A")); // (for the picture of the front)
			Picture("sign-knob", face - inward * 0.40 + up * 0.05, face - up * 0.02);
			Run(1);
		}
	}
}
