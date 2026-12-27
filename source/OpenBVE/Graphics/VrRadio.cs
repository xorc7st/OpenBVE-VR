// OpenBVE VR: the crew's handheld radio (DESIGN §17.51).
//
// Our own model (Data\VrKit\Common\Radio*.csv, made by vr-dev\tools\make_radio.py): the body, the talk button, the light and
// the screen. Turned on in Settings (it's off until then, DESIGN §17.52), it hangs on your belt at the hip the door key isn't
// at, in every 3D cab and at the conductor's post.
//   - Grip near it with either hand to take it. It stands upright in the fist, its front the way your palm faces: you look at
//     it as you look at your palm. Grip it with the other hand to pass it over.
//   - Let go of it near something in the cab and it stays there (Rest, VrSurface): on its foot on the table or a window ledge, on
//     its back, or with its back against a panel or the glass, wherever you had it. A light tap says that it touches.
//   - Let go anywhere else and it clips back on the belt, at the hip nearer your hand (the key, if it hangs there, goes to the
//     other one).
//   - The trigger is the talk button, under the right hand's index finger or the left hand's thumb: it goes in, the red light
//     comes on and the screen says TALKING. Let go of it and you hear the open channel's hiss, cut off.
//   - The screen is a live picture (Draw): the clock, and what the radio is doing.
// Nothing is sent and the microphone stays shut: nobody is on the air. Talking to other crews is for OBND's own radio, in
// OBND's own program (DESIGN §17.50): no network code belongs here. Holder and Talking say what the player does with it, and
// Draw is where a screen of channels would go.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using OpenBveApi.Graphics;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Sounds;
using OpenBveApi.Textures;
using OpenBveVr;
using OpenTK.Graphics.OpenGL;
using TrainManager.Car;
using TrainManager.Trains;
using GdiPixelFormat = System.Drawing.Imaging.PixelFormat;
using GlPixelFormat = OpenTK.Graphics.OpenGL.PixelFormat;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrRadio
	{
		/// <summary>The settings page's "Radio": off unless turned on (the owner's wish).</summary>
		internal static bool Enabled;
		/// <summary>The hand that has it (0 left, 1 right), or -1: it's on the belt, or where it was put down.</summary>
		internal static int Holder = -1;
		/// <summary>The car it was put down in, or -1.</summary>
		internal static int PutCar = -1;
		/// <summary>The talk button is held in.</summary>
		internal static bool Talking;
		/// <summary>How often a hand took it, and how often somebody talked (self-test, stress test).</summary>
		internal static int Takes, Talks;
		/// <summary>The hip it hangs at: the one the door key isn't at (0 left, 1 right).</summary>
		internal static int Hip => 1 - VrKey.Hip;
		/// <summary>There is one on this train.</summary>
		internal static bool Made;

		/// <summary>Self-test and pictures: made-up hands, left and right (no headset), in the world.</summary>
		internal struct FakeHand
		{
			internal Vector3 Position, X, Y, Z;
			internal double Grip, Trigger;
		}
		internal static readonly FakeHand?[] Fake = new FakeHand?[2];

		private const double GrabReach = 0.11;
		/// <summary>Let go of this near a hip, it goes on the belt whatever else is there: the seat, for one (metres).</summary>
		internal const double BeltReach = 0.25;
		/// <summary>How far it falls onto a table or a ledge, and how far from it a panel may be.</summary>
		private const double Drop = 0.25, Stick = 0.10;
		/// <summary>From its origin to its foot, and to the clip on its back (make_radio.py).</summary>
		internal const double Foot = 0.058, Behind = 0.0224;
		/// <summary>The part a hand can take, along the body (metres from the model's origin).</summary>
		private const double Low = -0.05, High = 0.07;
		/// <summary>The trigger talks past this, until it's back under the other (0 to 1).</summary>
		private const double TalkOn = 0.55, TalkOff = 0.35;
		/// <summary>How far the talk button goes in (make_radio.py's PRESS), and how deep the lit light is sunk while it's dark.</summary>
		internal const double Press = 0.0016;
		private const double Sunk = 0.012;

		private const int Body = 0, Button = 1, Light = 2, Glass = 3;
		private static readonly string[] files = { "Radio", "RadioTalk", "RadioLight", "RadioScreen" };
		private static readonly AnimatedObject[] parts = new AnimatedObject[files.Length];
		private static TrainBase builtFor;
		private static readonly VrGrip[] grips = { new VrGrip(), new VrGrip() };
		/// <summary>The trigger has been let go of since this hand took the radio: only then does it talk.</summary>
		private static bool armed;

		// this frame's hands: there, the grip pose, the trigger
		private static readonly bool[] valid = new bool[2];
		private static readonly Vector3[] hp = new Vector3[2], hx = new Vector3[2], hy = new Vector3[2], hz = new Vector3[2];
		private static readonly double[] pull = new double[2];

		/// <summary>Where it is, as last drawn: its origin and its axes (right, up, into it) in the world.</summary>
		internal static Vector3 Position, Right, Up, Into;
		private static double drawnScale = 1.0;

		/// <summary>Where it was put down, in that car's frame: its origin, its right and its up; the size it had, and what its origin
		/// moves by when that changes (your size: the radio's with it), or it would float or sink.</summary>
		private static Vector3 putO, putX, putY, putOff;
		private static double putScale = 1.0;
		/// <summary>The part of the train it was put on, and where on it (in the part's own coordinates): every part of some trains'
		/// bodies nods a little as they speed up, up to 9 mm at the conductor's post, and the radio nods with it.</summary>
		internal static AnimatedObject PutOn;
		private static Vector3 putOnAt;
		/// <summary>Where the hand had it while its fingers were closed, the same way (they count as open after 0.15 s, and a hand that
		/// lets go is on its way back by then).</summary>
		private static int heldCar = -1;
		private static Vector3 heldO, heldX, heldY;
		/// <summary>It has touched something, and the hand has felt it.</summary>
		private static bool touching;

		internal static bool Is(AnimatedObject o) => o != null && Array.IndexOf(parts, o) >= 0;

		internal static void Reset()
		{
			if (screen?.OpenGlTextures != null)
			{
				foreach (OpenGlTexture t in screen.OpenGlTextures) if (picture != 0 && t.Name == picture) { t.Name = 0; t.Valid = false; }
			}
			if (picture != 0) GL.DeleteTexture(picture);
			picture = 0;
			drawn = -1;
			screen = null;
			Array.Clear(parts, 0, parts.Length);
			Made = false;
			builtFor = null;
			Takes = Talks = 0;
			grips[0].Clear();
			grips[1].Clear();
			LetGo();
			PutCar = heldCar = -1;
			PutOn = null;
			VrSurface.Reset();
		}

		private static void LetGo()
		{
			Holder = -1;
			Talking = armed = false;
			VrHands.OnRadio(0, false);
			VrHands.OnRadio(1, false);
		}

		/// <summary>Puts it on the belt of this train's driver, or of its conductor in conductor mode. Once a train.</summary>
		internal static void Build(TrainBase train)
		{
			if (train == null || train == builtFor) return;
			Reset();
			builtFor = train;
			int car = VrConductor.Active ? VrConductor.Car : -1;
			CameraRestrictionMode cab = train.Cars[train.DriverCar].CameraRestrictionMode;
			if (car < 0 && cab != CameraRestrictionMode.NotAvailable && cab != CameraRestrictionMode.Restricted3D)
			{
				Log("no radio: this train's cab is a flat picture.");
				return;
			}
			string folder = Path.Combine(Path.Combine(Program.FileSystem.DataFolder, "VrKit"), "Common");
			for (int i = 0; i < files.Length; i++)
			{
				string path = Path.Combine(folder, files[i] + ".csv");
				if (!File.Exists(path) || !Program.CurrentHost.LoadObject(path, System.Text.Encoding.UTF8, out UnifiedObject loaded) || !(loaded is StaticObject model))
				{
					Log("no radio: " + path + " could not be loaded.");
					Array.Clear(parts, 0, parts.Length);
					return;
				}
				parts[i] = new AnimatedObject(Program.CurrentHost) { States = new[] { new ObjectState(model) }, CurrentState = 0, StateFiles = new[] { "vr-radio" } };
			}
			VrCabKit.AddTo(train, car, new List<AnimatedObject>(parts));
			Made = parts[Body].internalObject != null;
			if (!Made)
			{
				Array.Clear(parts, 0, parts.Length);
				return;
			}
			foreach (MeshMaterial m in parts[Glass].States[0].Prototype.Mesh.Materials) if (m.DaytimeTexture != null) screen = m.DaytimeTexture;
			Log("the radio is on the belt, " + (Hip == 0 ? "left" : "right") + " hip" + (Enabled ? "." : " (turned off in Settings)."));
		}

		/// <summary>Once a frame, after the train's objects have moved and after the door key. head*: the headset's position and its
		/// right and back directions in the world; up: the car's up.</summary>
		internal static void Update(VrInput input, VrHands.GripToWorld gripToWorld, Vector3 head, Vector3 headRight, Vector3 headBack, Vector3 up, double scale, double dt)
		{
			TrainBase train = TrainManager.PlayerTrain;
			Build(train);
			if (!Made || train == null) return;
			if (!Enabled)
			{
				if (Holder >= 0) LetGo();
				PutCar = -1;
				Screen();
				Place(head - up * 1000.0, headRight, up, -headBack, scale); // out of the way
				return;
			}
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
					pull[h] = f.Trigger;
				}
				else
				{
					VrHandState s = input != null && input.Ready ? input.Hand(h) : default(VrHandState);
					valid[h] = s.PoseValid && gripToWorld != null;
					if (valid[h]) gripToWorld(s.Px, s.Py, s.Pz, s.Qx, s.Qy, s.Qz, s.Qw, out hp[h], out hx[h], out hy[h], out hz[h]);
					grip = s.Grip;
					pull[h] = s.Trigger;
				}
				if (valid[h]) grips[h].Update(grip, dt);
				else grips[h].Clear();
			}

			int car = Math.Max(0, Math.Min(train.Cars.Length - 1, CarBase.VrNearCar >= 0 ? CarBase.VrNearCar : train.CameraCar)); // the head's
			Vector3 eye = VrWalk.ToCar(train.Cars[car], head);
			if (Holder >= 0) VrSurface.Near(train, car, eye);
			if (Holder >= 0 && (!valid[Holder] || !grips[Holder].Closed))
			{
				bool stays = false;
				if (valid[Holder])
				{
					// at a hip: it clips on there, and the key hangs at the other. Else on what's near; else at the nearer hip
					Belt(0, head, headRight, headBack, up, scale, out Vector3 l, out _, out _, out _);
					Belt(1, head, headRight, headBack, up, scale, out Vector3 r, out _, out _, out _);
					Vector3 was = heldCar == car ? VrWalk.FromCar(train.Cars[car], heldO) : hp[Holder];
					double left = (was - l).Norm(), right = (was - r).Norm();
					if (Math.Min(left, right) > BeltReach)
					{
						VrSurface.Near(train, car, eye, true);
						stays = PutDown(train, eye, scale);
					}
					if (!stays) VrKey.Hip = left < right ? 1 : 0;
				}
				Talk(train, false);
				LetGo();
				if (!stays) Log("radio let go: back on the belt, " + (Hip == 0 ? "left" : "right") + " hip.");
			}
			Vector3 o, x, y, z;
			if (PutCar >= train.Cars.Length) PutCar = -1;
			if (Holder >= 0 && touching && heldCar == car && grips[Holder].Opening)
			{
				// the fingers open where it touches something: it doesn't come along with the hand any more
				FromCar(train.Cars[car], heldO, heldX, heldY, out o, out x, out y, out z);
			}
			else if (Holder >= 0) InHand(Holder, hp[Holder], hx[Holder], hy[Holder], hz[Holder], scale, out o, out x, out y, out z);
			else if (PutCar >= 0) WherePut(train, scale, out o, out x, out y, out z);
			else Belt(Hip, head, headRight, headBack, up, scale, out o, out x, out y, out z);
			for (int h = 0; h < 2; h++)
			{
				if (!valid[h] || h == Holder) continue;
				double away = Away(h, o, y, scale);
				if (Holder < 0 && PutCar < 0) grips[h].Feel(input, h, away, GrabReach);
				if (!grips[h].Rising || VrGrip.Busy(h) || away >= GrabReach) continue;
				Log((h == 0 ? "left" : "right") + " hand takes the radio " + (Holder >= 0 ? "from the other." : PutCar >= 0 ? "from where it was put." : "off the belt."));
				Talk(train, false);
				Holder = h;
				PutCar = -1;
				touching = true; // (whatever it stood on)
				armed = false;
				Takes++;
				input?.Vibrate(h, 0.5f, 0.02);
				InHand(h, hp[h], hx[h], hy[h], hz[h], scale, out o, out x, out y, out z);
				break;
			}
			Position = o;
			if (Holder >= 0 && !grips[Holder].Opening)
			{
				heldCar = car;
				heldO = VrWalk.ToCar(train.Cars[car], o);
				heldX = VrWalk.ToCar(train.Cars[car], o + x) - heldO;
				heldY = VrWalk.ToCar(train.Cars[car], o + y) - heldO;
				Touch(input, scale);
			}
			if (Holder >= 0)
			{
				if (pull[Holder] < TalkOff) armed = true;
				bool talk = armed && pull[Holder] > (Talking ? TalkOff : TalkOn);
				if (talk != Talking) input?.Vibrate(Holder, talk ? 0.6f : 0.3f, 0.015);
				Talk(train, talk);
			}
			Screen();
			Place(o, x, y, z, scale);
			VrHands.OnRadio(0, Holder == 0);
			VrHands.OnRadio(1, Holder == 1);
		}

		/// <summary>The pause panel is coming up: the trigger works that now, so the talk button is let go of. The radio stays in the
		/// hand.</summary>
		internal static void HandsOff()
		{
			if (Talking) Talk(TrainManager.PlayerTrain, false);
			armed = false;
		}

		/// <summary>The talk button in or out: its sound, at the radio.</summary>
		private static void Talk(TrainBase train, bool on)
		{
			if (on == Talking) return;
			Talking = on;
			if (on) Talks++;
			if (!soundsLoaded)
			{
				soundsLoaded = true;
				blip = VrCabButtons.ClickSound("RadioTalk.wav");
				hiss = VrCabButtons.ClickSound("RadioOver.wav");
			}
			SoundHandle sound = on ? blip : hiss;
			int c = VrConductor.Active ? VrConductor.Car : train == null ? -1 : train.DriverCar;
			if (sound == null || Program.Sounds == null || c < 0 || c >= train.Cars.Length) return;
			Program.Sounds.PlaySound(sound, 1.0, 0.6, VrWalk.ToCar(train.Cars[c], Position), train.Cars[c], false);
		}

		private static SoundHandle blip, hiss;
		private static bool soundsLoaded;

		// ---- put down in the cab ----

		/// <summary>Let go of away from the hips: it stays on the nearest table, ledge or panel. False if there's none, or if you
		/// couldn't see it there (eye: in the car's frame): inside the desk you'd never find it again.</summary>
		private static bool PutDown(TrainBase train, Vector3 eye, double scale)
		{
			if (heldCar < 0 || heldCar != VrSurface.Car || !Rest(heldO, heldX, heldY, scale, true, out Vector3 o, out Vector3 x, out Vector3 y, out string how) || !Seen(eye, o, y, scale)) return false;
			PutCar = heldCar;
			putO = o;
			putX = x;
			putY = y;
			Vector3 under = how == "stands there" ? -y : Vector3.Cross(x, y);
			putOff = under * (how == "stands there" ? -Foot : -Behind);
			putScale = scale;
			PutOn = VrSurface.Hit(o, under, 0.09 * scale, out _, out _) ? VrSurface.HitPart : null;
			if (PutOn != null) putOnAt = OnPart(PutOn, VrWalk.FromCar(train.Cars[PutCar], o));
			Log(string.Format(CultureInfo.InvariantCulture, "radio put down: it {0}, {1:0.0} cm from where the hand had it (car {2}, {3:0.00} {4:0.00} {5:0.00}).", how, (o - heldO).Norm() * 100.0, PutCar + 1, o.X, o.Y, o.Z));
			if (!tockLoaded)
			{
				tockLoaded = true;
				tock = VrCabButtons.ClickSound("ButtonPress.wav");
			}
			if (tock != null) Program.Sounds?.PlaySound(tock, 0.5, 0.45, o, train.Cars[PutCar], false);
			return true;
		}

		private static SoundHandle tock;
		private static bool tockLoaded;

		/// <summary>Whether the eye sees anything of a radio here (its middle, its top or its aerial).</summary>
		internal static bool Seen(Vector3 eye, Vector3 o, Vector3 y, double s)
		{
			foreach (double h in new[] { 0.0, 0.06, 0.14 })
			{
				Vector3 to = o + y * (h * s) - eye;
				double far = to.Norm();
				if (far < 0.05 || !VrSurface.Hit(eye, to * (1.0 / far), far - 0.01, out _, out _)) return true;
			}
			return false;
		}

		/// <summary>Put down in the cab, it's nearer this hand (its grip pose) than a handle that is `far` away: the hand takes the
		/// radio, or one left beside the controller could never be picked up again.</summary>
		internal static bool Nearer(int h, Vector3 p, Vector3 x, double scale, double far)
		{
			TrainBase train = TrainManager.PlayerTrain;
			if (!Made || !Enabled || train == null || PutCar < 0 || PutCar >= train.Cars.Length) return false;
			WherePut(train, scale, out Vector3 o, out _, out Vector3 y, out _);
			return Away(h, p, x, o, y, scale) < Math.Min(far, GrabReach);
		}

		private static void WherePut(TrainBase train, double scale, out Vector3 o, out Vector3 x, out Vector3 y, out Vector3 z)
		{
			FromCar(train.Cars[PutCar], putO + putOff * (scale - putScale), putX, putY, out o, out x, out y, out z);
			if (PutOn?.internalObject == null) return;
			ObjectState s = PutOn.internalObject;
			Vector3 nod = VrCabTouch.ModelToWorld(s.Rotate * s.Translation, putOnAt) - VrWalk.FromCar(train.Cars[PutCar], putO);
			if (nod.NormSquared() < 0.03 * 0.03) o += nod; // (more: a part that isn't moved along now, in a car far from you)
		}

		/// <summary>A place in the world, in a part's own coordinates (VrCabTouch.ModelToWorld, the other way).</summary>
		private static Vector3 OnPart(AnimatedObject part, Vector3 w)
		{
			Matrix4D m = part.internalObject.Rotate * part.internalObject.Translation;
			Vector3 o = VrCabTouch.ModelToWorld(m, Vector3.Zero), r = Vector3.Zero;
			Vector3 ex = VrCabTouch.ModelToWorld(m, new Vector3(1.0, 0.0, 0.0)) - o, ey = VrCabTouch.ModelToWorld(m, new Vector3(0.0, 1.0, 0.0)) - o, ez = VrCabTouch.ModelToWorld(m, new Vector3(0.0, 0.0, 1.0)) - o;
			w -= o;
			r.X = Vector3.Dot(w, ex) / ex.NormSquared();
			r.Y = Vector3.Dot(w, ey) / ey.NormSquared();
			r.Z = Vector3.Dot(w, ez) / ez.NormSquared();
			return r;
		}

		private static void FromCar(CarBase car, Vector3 at, Vector3 right, Vector3 top, out Vector3 o, out Vector3 x, out Vector3 y, out Vector3 z)
		{
			o = VrWalk.FromCar(car, at);
			x = Vector3.Normalize(VrWalk.FromCar(car, at + right) - o);
			y = Vector3.Normalize(VrWalk.FromCar(car, at + top) - o);
			z = Vector3.Cross(x, y);
		}

		/// <summary>In the hand it has come up against the table or a panel: a light tap, as a real one would give.</summary>
		private static void Touch(VrInput input, double scale)
		{
			double off = heldCar == VrSurface.Car && Rest(heldO, heldX, heldY, scale, false, out Vector3 o, out _, out _, out _) ? (o - heldO).Norm() : 1.0;
			if (off > 0.05) touching = false;
			if (touching || off > 0.015) return;
			touching = true;
			Touches++;
			input?.Vibrate(Holder, 0.3f, 0.012);
		}

		/// <summary>How often a hand felt it touch something (self-test).</summary>
		internal static int Touches;

		/// <summary>(self-test) Put down here, in this car's frame, upright and facing the back of the train.</summary>
		internal static void PutAt(int car, Vector3 o)
		{
			LetGo();
			PutCar = car;
			putO = o;
			putX = new Vector3(1.0, 0.0, 0.0);
			putY = new Vector3(0.0, 1.0, 0.0);
			putOff = Vector3.Zero;
			PutOn = null;
		}

		/// <summary>Where it stays when it's let go of here (all in the car's frame): on its foot on something flat under it, or with its
		/// back against what is behind it, or beside it, before it or under it. The one it has to move and turn least for. `all`:
		/// look round it as well (a window ledge is narrow), not only straight down and back.</summary>
		internal static bool Rest(Vector3 o, Vector3 x, Vector3 y, double s, bool all, out Vector3 ro, out Vector3 rx, out Vector3 ry, out string how)
		{
			Vector3 z = Vector3.Cross(x, y), up = new Vector3(0.0, 1.0, 0.0);
			double best = double.MaxValue;
			Vector3 bo = o, bx = x, by = y;
			string said = null;
			void Offer(Vector3 no, Vector3 ny, Vector3 nz, string name, double more = 0.0)
			{
				Vector3 nx = Vector3.Cross(ny, nz);
				double turned = Math.Acos(Math.Max(-1.0, Math.Min(1.0, 0.5 * (Vector3.Dot(x, nx) + Vector3.Dot(y, ny) + Vector3.Dot(z, nz) - 1.0))));
				double cost = (no - o).Norm() + 0.05 * turned + more;
				if (cost >= best) return;
				best = cost;
				bo = no;
				bx = nx;
				by = ny;
				said = name;
			}

			// upright over something flat: it stands. (Looked for from 10 cm over its middle: a hand goes through a table.)
			for (int i = 0; y.Y > 0.6 && i < (all ? 17 : 1); i++)
			{
				double r = i == 0 ? 0.0 : i < 9 ? 0.03 : 0.06, a = i * Math.PI / 4.0;
				Vector3 from = o + new Vector3(r * Math.Cos(a), 0.10, r * Math.Sin(a));
				if (!VrSurface.Hit(from, -up, 0.10 + Foot * s + Drop, out double far, out Vector3 n) || n.Y < 0.94) continue;
				Vector3 at = from - up * far, nz = Vector3.Normalize(z - n * Vector3.Dot(z, n)), nx = Vector3.Cross(n, nz), aside = Vector3.Zero;
				for (int c = 0; all && c < 4; c++)
				{
					// not half in the glass behind it, or in what it stands beside: right against it
					Vector3 way = c == 0 ? nz : c == 1 ? -nz : c == 2 ? nx : -nx;
					double half = (c == 0 ? Behind : c == 1 ? 0.0184 : 0.035) * s, room = half;
					foreach (double h in new[] { 0.01, 0.05, 0.10 }) if (VrSurface.Hit(at + n * (h * s), way, half, out double d, out _)) room = Math.Min(room, d);
					aside -= way * (half - room);
				}
				at += aside;
				int under = 0;
				for (int c = 0; c < 4; c++)
				{
					Vector3 corner = at + nx * ((c & 1) == 0 ? -0.022 * s : 0.022 * s) + nz * ((c & 2) == 0 ? -0.011 * s : 0.011 * s);
					if (VrSurface.Hit(corner + n * 0.02, -n, 0.026, out double deep, out _) && deep > 0.014) under++;
				}
				if (under >= 2) Offer(at + n * (Foot * s), n, nz, "stands there", r); // (it falls straight down if it can)
			}

			// its back against something
			for (int i = 0; i < 5; i++)
			{
				if (!all && i > 0 && i < 4) continue;
				Vector3 way = i == 0 ? z : i == 1 ? -z : i == 2 ? x : i == 3 ? -x : -up;
				double half = i == 0 ? Behind : i == 1 ? 0.0184 : i < 4 ? 0.035 : Math.Abs(x.Y) * 0.033 + Math.Abs(y.Y) * Foot + Math.Abs(z.Y) * Behind;
				if (!VrSurface.Hit(o - way * 0.10, way, 0.10 + half * s + (i == 4 ? Drop : Stick), out double far, out Vector3 n)) continue;
				if (n.Y < (i == 4 ? 0.5 : -0.3)) continue; // (not on a ceiling, and it doesn't fall along a wall)
				Vector3 at = o + way * (far - 0.10), rise = up - n * n.Y; // (rise: uphill on it)
				double steep = rise.Norm();
				// its top stays the way it was, straight up if it nearly was
				Vector3 ny = y - n * Vector3.Dot(y, n);
				if (ny.Norm() < 0.3) ny = steep > 0.3 ? rise : (z - n * Vector3.Dot(z, n)) * (Vector3.Dot(y, n) < 0.0 ? -1.0 : 1.0);
				ny = Vector3.Normalize(ny);
				if (steep > 0.3 && Vector3.Dot(ny, rise) > 0.9 * steep) ny = rise * (1.0 / steep);
				Vector3 nx = Vector3.Cross(ny, -n), mid = o - n * Vector3.Dot(o - at, n);
				// not over an edge, and on top of what sticks out a little there
				int under = 0;
				double proud = 0.0;
				for (int k = 0; k < 8; k++)
				{
					Vector3 p = mid + nx * ((k & 1) == 0 ? -0.024 * s : 0.024 * s) + ny * ((0.04 * (k >> 1) - 0.05) * s);
					if (!VrSurface.Hit(p + n * 0.045, -n, 0.06, out double deep, out _)) continue;
					under++;
					if (0.045 - deep > proud && 0.045 - deep < 0.03) proud = 0.045 - deep;
				}
				if (under >= 4) Offer(mid + n * (Behind * s + proud), ny, -n, n.Y > 0.5 ? "lies there" : "holds there by its back");
			}
			ro = bo;
			rx = bx;
			ry = by;
			how = said;
			return said != null;
		}

		/// <summary>How far this hand's palm is from the part of the body a hand can take.</summary>
		private static double Away(int h, Vector3 o, Vector3 y, double scale) => Away(h, hp[h], hx[h], o, y, scale);

		private static double Away(int h, Vector3 p, Vector3 x, Vector3 o, Vector3 y, double scale)
		{
			Vector3 palm = p + x * ((h == 0 ? 0.02 : -0.02) * scale) - o;
			double along = Math.Max(Low * scale, Math.Min(High * scale, Vector3.Dot(palm, y)));
			return (palm - y * along).Norm();
		}

		/// <summary>In a hand, from its grip pose: upright in the fist, its front away from the palm (the left hand's the right one's
		/// mirror image, but not the radio: so its right side is at the wrist in one and at the fingers in the other).</summary>
		internal static void InHand(int h, Vector3 p, Vector3 gx, Vector3 gy, Vector3 gz, double scale, out Vector3 o, out Vector3 x, out Vector3 y, out Vector3 z)
		{
			double m = h == 0 ? -1.0 : 1.0;
			Vector3 at = VrHands.RadioHolds[h].At;
			x = gy * m;
			y = -gz;
			z = gx * m;
			o = p + (gx * (m * at.X) + gy * at.Y + gz * at.Z) * scale;
		}

		/// <summary>The other way: the grip pose that holds a radio standing here (made-up hands).</summary>
		internal static void GripFor(int h, Vector3 o, Vector3 x, Vector3 y, Vector3 z, double scale, out Vector3 p, out Vector3 gx, out Vector3 gy, out Vector3 gz)
		{
			double m = h == 0 ? -1.0 : 1.0;
			Vector3 at = VrHands.RadioHolds[h].At;
			gx = z * m;
			gy = x * m;
			gz = -y;
			p = o - (gx * (m * at.X) + gy * at.Y + gz * at.Z) * scale;
		}

		/// <summary>Hanging at a hip (0 left, 1 right): upright, its front out to the side.</summary>
		internal static void Belt(int hip, Vector3 head, Vector3 right, Vector3 back, Vector3 up, double scale, out Vector3 o, out Vector3 x, out Vector3 y, out Vector3 z)
		{
			Vector3 f = -back - up * Vector3.Dot(-back, up);
			f = f.NormSquared() > 1e-9 ? Vector3.Normalize(f) : Vector3.Cross(right, up);
			Vector3 r = right - up * Vector3.Dot(right, up);
			r = r.NormSquared() > 1e-9 ? Vector3.Normalize(r) : Vector3.Cross(up, f);
			double side = hip == 0 ? -1.0 : 1.0;
			o = head - up * (0.72 * scale) + r * (0.20 * scale * side) + f * (0.02 * scale);
			y = up;
			z = r * -side;
			x = Vector3.Cross(y, z);
		}

		/// <summary>Writes the four parts' matrices (as VrKey.Place: the objects' world has z mirrored).</summary>
		private static void Place(Vector3 o, Vector3 x, Vector3 y, Vector3 z, double scale)
		{
			Position = o;
			Right = x;
			Up = y;
			Into = z;
			drawnScale = scale;
			Vector3 sx = x * scale, sy = y * scale, sz = z * scale;
			for (int i = 0; i < parts.Length; i++)
			{
				// the button goes in while you talk; the light's lit half comes up out of the case
				Vector3 at = i == Button && Talking ? o + sx * Press : i == Light && !Talking ? o + sz * Sunk : o;
				ObjectState s = parts[i].internalObject;
				s.Rotate = Matrix4D.Identity;
				s.Scale = Matrix4D.Identity;
				s.Translation = new Matrix4D(
					new Vector4(sx.X, sx.Y, -sx.Z, 0),
					new Vector4(sy.X, sy.Y, -sy.Z, 0),
					new Vector4(-sz.X, -sz.Y, sz.Z, 0),
					new Vector4(at.X, at.Y, -at.Z, 1));
			}
		}

		// ---- for the self-test ----

		/// <summary>Puts it back where it was last drawn: the train's own update has moved it with the car.</summary>
		internal static void Again()
		{
			if (Made) Place(Position, Right, Up, Into, drawnScale);
		}

		private static Vector3 PartAt(int i)
		{
			Vector4 r = parts[i].internalObject.Translation.Row3;
			return new Vector3(r.X, r.Y, -r.Z);
		}

		/// <summary>How far the talk button is in (metres), whether the lit light is out of the case, and what the screen says.</summary>
		internal static double ButtonIn => Vector3.Dot(PartAt(Button) - PartAt(Body), Right);
		internal static bool Lit => Math.Abs(Vector3.Dot(PartAt(Light) - PartAt(Body), Into)) < 1e-6;
		internal static string Says => picture == 0 ? "nothing" : (drawn & 1) == 1 ? "TALKING" : "STANDBY";

		/// <summary>The talk button's face in the radio's own coordinates, and half its length (make_radio.py's TALK).</summary>
		private static readonly Vector3 TalkFace = new Vector3(-0.0364, 0.029, 0.0);
		private const double TalkHalf = 0.011;

		/// <summary>How far the middle of the finger that talks is from the talk button (metres), a hand round the radio.</summary>
		internal static double FingerFromButton(int h)
		{
			double m = h == 0 ? -1.0 : 1.0, best = double.MaxValue;
			Vector3 at = VrHands.RadioHolds[h].At;
			for (int i = -1; i <= 1; i++)
			{
				// as InHand, the other way: from the radio's coordinates to a right hand's grip frame (the left one's mirrored)
				best = Math.Min(best, VrHands.TalkFingerFrom(h, new Vector3(at.X + TalkFace.Z, at.Y + m * TalkFace.X, at.Z - (TalkFace.Y + i * TalkHalf))));
			}
			return best;
		}

		// ---- the screen ----

		private const int ScreenW = 424, ScreenH = 336;
		/// <summary>The screen part's picture, and ours that it shows instead (OpenGL's number; 0: not made yet).</summary>
		private static Texture screen;
		private static int picture;
		/// <summary>What is on it: the minute of the day and whether you're talking.</summary>
		private static int drawn = -1;

		/// <summary>Redraws the screen when there is something new to say, and keeps it on the part.</summary>
		private static void Screen()
		{
			if (screen?.OpenGlTextures == null) return;
			int minute = (int)Math.Floor(Program.CurrentRoute.SecondsSinceMidnight / 60.0) % 1440;
			if (minute < 0) minute += 1440;
			int now = 2 * minute + (Talking ? 1 : 0);
			if (now != drawn)
			{
				drawn = now;
				using (Bitmap b = Draw(minute, Talking)) Upload(b);
			}
			foreach (OpenGlTexture t in screen.OpenGlTextures)
			{
				t.Name = picture;
				t.Valid = true;
			}
			screen.LastAccess = Environment.TickCount; // never unloaded as unused
		}

		/// <summary>What the screen says.</summary>
		internal static Bitmap Draw(int minute, bool talking)
		{
			Bitmap b = new Bitmap(ScreenW, ScreenH, GdiPixelFormat.Format32bppArgb);
			using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(b))
			using (Font small = new Font("Arial", 34, FontStyle.Bold, GraphicsUnit.Pixel))
			using (Font clock = new Font("Arial", 44, FontStyle.Bold, GraphicsUnit.Pixel))
			using (Font big = new Font("Arial", 74, FontStyle.Bold, GraphicsUnit.Pixel))
			using (SolidBrush ink = new SolidBrush(Color.FromArgb(150, 235, 200)), red = new SolidBrush(Color.FromArgb(196, 30, 22)), white = new SolidBrush(Color.White))
			using (Pen line = new Pen(Color.FromArgb(60, 110, 92), 3))
			using (StringFormat middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
			{
				g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
				g.Clear(Color.FromArgb(9, 20, 17));
				int hour = minute / 60;
				g.DrawString((hour % 12 == 0 ? 12 : hour % 12).ToString(CultureInfo.InvariantCulture) + ":" + (minute % 60).ToString("00", CultureInfo.InvariantCulture) + (hour < 12 ? " AM" : " PM"), clock, ink, 10, 12);
				g.DrawRectangle(line, ScreenW - 84, 22, 58, 28); // a full battery
				g.FillRectangle(ink, ScreenW - 78, 28, 47, 17);
				g.FillRectangle(ink, ScreenW - 24, 30, 6, 13);
				g.DrawLine(line, 0, 76, ScreenW, 76);
				if (talking) g.FillRectangle(red, 0, 78, ScreenW, 172);
				g.DrawString(talking ? "TALKING" : "STANDBY", big, talking ? white : ink, new RectangleF(0, 84, ScreenW, 166), middle);
				g.DrawString("NOBODY ON THE AIR", small, ink, new RectangleF(0, 254, ScreenW, 78), middle);
			}
			return b;
		}

		private static void Upload(Bitmap b)
		{
			if (picture == 0)
			{
				picture = GL.GenTexture();
				GL.BindTexture(TextureTarget.Texture2D, picture);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
				GL.TexParameter(TextureTarget.Texture2D, (TextureParameterName)0x84FE, 8.0f); // anisotropic filtering
			}
			System.Drawing.Imaging.BitmapData data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, GdiPixelFormat.Format32bppArgb);
			try
			{
				GL.BindTexture(TextureTarget.Texture2D, picture);
				GL.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
				GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, b.Width, b.Height, 0, GlPixelFormat.Bgra, PixelType.UnsignedByte, data.Scan0);
				GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
			}
			finally
			{
				b.UnlockBits(data);
			}
			GL.BindTexture(TextureTarget.Texture2D, 0);
			Program.Renderer.LastBoundTexture = null;
		}

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: " + what);
	}
}
