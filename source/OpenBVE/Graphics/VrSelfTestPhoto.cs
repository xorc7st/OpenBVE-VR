// OpenBVE VR: the self-test's part for the camera in your hand and the steady desktop picture (VrPhoto, VrSteady, DESIGN §17.56).
// Made-up hands take the camera off the chest, pass it over, shoot and let go; the photo it saves and the picture on its screen
// are held against the same view drawn the ordinary way, so one that's mirrored, upside down or from somewhere else is found out.
using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using OpenBveApi.Graphics;
using OpenBveApi.Math;
using OpenTK.Graphics.OpenGL;
using TrainManager.Car;
using TrainManager.Trains;
using GlPixelFormat = OpenTK.Graphics.OpenGL.PixelFormat;
using Path = System.IO.Path;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static partial class VrSelfTest
	{
		/// <summary>A picture (rows from the bottom up, four bytes a pixel) and how high it sees: half its height at 1 m.</summary>
		private sealed class Seen
		{
			private readonly byte[] p;
			internal readonly int W, H;
			internal readonly double Tan;

			internal Seen(byte[] pixels, int w, int h, double tan)
			{
				p = pixels;
				W = w;
				H = h;
				Tan = tan;
			}

			/// <summary>How bright it is there (tangents to the right and up), over a patch of about a degree.</summary>
			internal double At(double x, double y)
			{
				double perTan = 0.5 * H / Tan;
				int cx = (int)(0.5 * W + x * perTan), cy = (int)(0.5 * H + y * perTan), n = Math.Max(1, (int)(0.010 * perTan));
				double sum = 0.0;
				int count = 0;
				for (int j = Math.Max(0, cy - n); j <= Math.Min(H - 1, cy + n); j++)
				{
					for (int i = Math.Max(0, cx - n); i <= Math.Min(W - 1, cx + n); i++)
					{
						int a = (j * W + i) * 4;
						sum += 0.2 * p[a] + 0.6 * p[a + 1] + 0.2 * p[a + 2]; // (red and blue alike: some are RGB, some BGR)
						count++;
					}
				}
				return count == 0 ? 0.0 : sum / count;
			}
		}

		/// <summary>How far two pictures that look the same way from the same place are apart: the mean difference of their brightness, and
		/// that with the second one mirrored and upside down.</summary>
		private static double Apart(Seen a, Seen b, out double mirrored, out double upsideDown, out double contrast)
		{
			double wide = 0.92 * Math.Min(a.Tan * a.W / a.H, b.Tan * b.W / b.H), high = 0.92 * Math.Min(a.Tan, b.Tan);
			double same = 0.0, sum = 0.0, sum2 = 0.0;
			mirrored = upsideDown = 0.0;
			const int across = 48, up = 30;
			for (int j = 0; j < up; j++)
			{
				for (int i = 0; i < across; i++)
				{
					double x = ((i + 0.5) / across * 2.0 - 1.0) * wide, y = ((j + 0.5) / up * 2.0 - 1.0) * high, l = a.At(x, y);
					same += Math.Abs(l - b.At(x, y));
					mirrored += Math.Abs(l - b.At(-x, y));
					upsideDown += Math.Abs(l - b.At(x, -y));
					sum += l;
					sum2 += l * l;
				}
			}
			const double n = across * up;
			mirrored /= n;
			upsideDown /= n;
			contrast = Math.Sqrt(Math.Max(0.0, sum2 / n - sum / n * (sum / n)));
			return same / n;
		}

		/// <summary>The same picture: much nearer to it the right way round than mirrored or upside down, and not one flat colour.</summary>
		private static bool Same(Seen a, Seen b, out string how)
		{
			double same = Apart(a, b, out double mirrored, out double upsideDown, out double contrast);
			how = string.Format(Inv, "{0:0.0} apart, {1:0.0} if mirrored, {2:0.0} if upside down, contrast {3:0}", same, mirrored, upsideDown, contrast);
			// (the R160A's view ahead looks much the same upside down: bright on the left, dark on the right, all the way up)
			return contrast > 6.0 && same < 0.45 * mirrored && same < 0.6 * upsideDown;
		}

		/// <summary>Where the last View's camera really was, in the world.</summary>
		private static Vector3 viewedFrom;

		private static Seen ReadPicture(string file, double tan)
		{
			using (var b = new System.Drawing.Bitmap(file))
			{
				byte[] p = new byte[b.Width * b.Height * 4];
				BitmapData data = b.LockBits(new System.Drawing.Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
				for (int y = 0; y < b.Height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, p, (b.Height - 1 - y) * b.Width * 4, b.Width * 4);
				b.UnlockBits(data);
				return new Seen(p, b.Width, b.Height, tan);
			}
		}

		/// <summary>The camera (VrPhoto): on the chest, in either hand, its screen, its photos.</summary>
		private static void PhotoChecks(TrainBase train)
		{
			CameraRestrictionMode cab = train.Cars[train.DriverCar].CameraRestrictionMode;
			if (!VrConductor.Active && cab != CameraRestrictionMode.NotAvailable && cab != CameraRestrictionMode.Restricted3D)
			{
				Check(!VrPhoto.Made, "a flat cab has no camera.");
				return;
			}
			Check(VrPhoto.Made, "the camera was made for this train.");
			if (!VrPhoto.Made) return;
			NewRenderer r = Program.Renderer;
			var cam = r.Camera;
			int ci = Math.Max(0, Math.Min(train.Cars.Length - 1, train.CameraCar));
			CarBase car = train.Cars[ci];
			Vector3 zero = VrWalk.FromCar(car, Vector3.Zero), up = Vector3.Normalize(VrWalk.FromCar(car, new Vector3(0.0, 1.0, 0.0)) - zero);
			Vector3 head = cam.AbsolutePosition, look = cam.AbsoluteDirection - up * Vector3.Dot(cam.AbsoluteDirection, up);
			look = Vector3.Normalize(look);
			Vector3 right = Vector3.Cross(up, look), back = -1.0 * look;
			bool wasOn = VrPhoto.Enabled;
			double windowTan = Math.Tan(0.5 * cam.VerticalViewingAngle);
			int ww = r.Screen.Width, wh = r.Screen.Height;
			void Run(int n)
			{
				for (int i = 0; i < n; i++) VrPhoto.Update(null, null, head, right, back, up, 1.0, 1.0 / 72.0);
			}
			void Hold(int g, Vector3 o, Vector3 y, Vector3 z, double grip, double trigger)
			{
				VrPhoto.GripFor(g, o, y, z, 1.0, out Vector3 p, out Vector3 gx, out Vector3 gy, out Vector3 gz);
				VrPhoto.Fake[g] = new VrRadio.FakeHand { Position = p, X = gx, Y = gy, Z = gz, Grip = grip, Trigger = trigger };
			}
			// the train's objects as a frame in the headset has them, and one frame of the camera's own drawing
			void DrawIts(double dt)
			{
				CarBase.VrTrainVisible = true;
				CarBase.VrNearCar = -1;
				Program.TrainManager.UpdateTrainObjects(0.0, true);
				VrPhoto.Again();
				VrPhoto.Draw(r, head, look, dt);
			}
			byte[] Picture(string name, Vector3 from, Vector3 to)
			{
				Vector3 eye = VrWalk.ToCar(car, from);
				return View(train, ci, eye, VrWalk.ToCar(car, to) - eye, name);
			}
			string Name(int g) => g == 0 ? "left" : "right";
			double lensTan = Math.Tan(0.5 * VrPhoto.Fov);
			// its screen as you see it, from straight behind it (or nearly: the view's camera lands a millimetre or two off): cut out
			// of the view
			Seen OnScreen(string name)
			{
				byte[] p = Picture(name, VrPhoto.ScreenAt - VrPhoto.Ahead * 0.15, VrPhoto.ScreenAt);
				Vector3 to = VrPhoto.ScreenAt - viewedFrom;
				double perMetre = 0.5 * wh / (windowTan * Vector3.Dot(to, VrPhoto.Ahead));
				int hw = (int)(0.5 * VrPhoto.ScreenWide * perMetre), hh = (int)(0.5 * VrPhoto.ScreenHigh * perMetre);
				int left = (int)Math.Round(0.5 * ww + Vector3.Dot(to, VrPhoto.Right) * perMetre) - hw, low = (int)Math.Round(0.5 * wh + Vector3.Dot(to, VrPhoto.Up) * perMetre) - hh;
				byte[] cut = new byte[4 * hw * hh * 4];
				for (int j = 0; j < 2 * hh; j++) Array.Copy(p, ((low + j) * ww + left) * 4, cut, j * 2 * hw * 4, 2 * hw * 4);
				return new Seen(cut, 2 * hw, 2 * hh, lensTan);
			}

			// turned off, as it comes: nowhere to be seen
			VrPhoto.Enabled = false;
			VrPhoto.Fake[0] = VrPhoto.Fake[1] = null;
			Run(2);
			bool away = (VrPhoto.Position - head).Norm() > 500.0;
			VrPhoto.Enabled = true;
			Run(2);
			Vector3 chest = VrPhoto.Position - head;
			Check(away && VrPhoto.Holder < 0 && Vector3.Dot(chest, up) < -0.3 && chest.Norm() < 0.6 && Vector3.Dot(VrPhoto.Ahead, look) > 0.99,
				"the camera hangs on your chest once it's turned on, " + (100.0 * chest.Norm()).ToString("0", Inv) + " cm from your eyes" + (away ? "" : " (and before that as well)") + ".");
			Vector3 at0 = VrPhoto.Position, y0 = VrPhoto.Up, z0 = VrPhoto.Ahead;
			Hold(1, at0 + right * 0.5, y0, z0, 0.0, 0.0);
			Run(2);
			Picture("photo-chest", head, at0 + up * 0.09);

			// off the chest: not by a hand that closes 30 cm away, nor by an open one
			Hold(1, at0 + right * 0.30, y0, z0, 1.0, 0.0);
			Run(5);
			bool far = VrPhoto.Holder >= 0;
			Hold(1, at0, y0, z0, 0.0, 0.0);
			Run(20);
			bool open = VrPhoto.Holder >= 0;
			Hold(1, at0, y0, z0, 1.0, 0.0);
			Run(2);
			Check(!far && !open && VrPhoto.Holder == 1 && VrGrip.Busy(1) && !VrGrip.Busy(0), "a hand that closes on the camera takes it off your chest" + (far ? " (one 30 cm away did too)" : open ? " (an open one did too)" : VrPhoto.Holder != 1 ? " (it didn't)" : "") + ".");

			// in front of the eyes, looking a little down: it goes where the hand does, and isn't mirrored
			Vector3 ahead = Vector3.Normalize(look - up * 0.18), top = Vector3.Normalize(up - ahead * Vector3.Dot(up, ahead)), place = head + look * 0.36 - up * 0.13;
			for (int g = 1; g >= 0; g--)
			{
				if (g == 0)
				{
					// from hand to hand
					Hold(0, place, top, ahead, 0.0, 0.0);
					Run(2);
					Hold(0, place, top, ahead, 1.0, 0.0);
					Run(2);
					Check(VrPhoto.Holder == 0 && VrGrip.Busy(0) && !VrGrip.Busy(1), "the left hand takes it from the right.");
					VrPhoto.Fake[1] = null;
				}
				Hold(g, place, top, ahead, 1.0, 0.0);
				Run(2);
				VrRadio.FakeHand f = VrPhoto.Fake[g].Value;
				double turned = Vector3.Dot(Vector3.Cross(VrPhoto.Up, VrPhoto.Ahead), VrPhoto.Right);
				Vector3 knuckles = -1.0 * f.Y;
				Check((VrPhoto.Position - place).Norm() < 1e-6 && Vector3.Dot(VrPhoto.Ahead, ahead) > 0.9999 && Vector3.Dot(VrPhoto.Up, top) > 0.9999 && Math.Abs(turned - 1.0) < 1e-6 && Vector3.Dot(knuckles, ahead) > 0.9,
					"in the " + Name(g) + " hand it looks the way the knuckles point (" + (Math.Acos(Math.Min(1.0, Vector3.Dot(knuckles, ahead))) * 180.0 / Math.PI).ToString("0", Inv) + " degrees off) and isn't mirrored (" + turned.ToString("0.00", Inv) + ").");
				for (int i = 0; i < 4; i++) DrawIts(1.0 / 72.0); // (its screen is on in the pictures)
				VrHands.ShowHolding(g, VrHands.CameraHold, f.Position, f.X, f.Y, f.Z);
				Picture("photo-" + Name(g), head, place + top * 0.05);
				Picture("photo-" + Name(g) + "-front", place + ahead * 0.34 + right * (g == 0 ? -0.16 : 0.16) + up * 0.10, place + top * 0.04);
				VrHands.HideForPicture(g);
			}

			// what the lens sees, on its screen and in a photo, against the same view drawn the ordinary way
			string folder = VrPhoto.Folder;
			Check(folder.StartsWith(Program.FileSystem.SettingsFolder, StringComparison.OrdinalIgnoreCase), "a test's photos stay in the test's own folder (" + Path.GetFileName(folder) + ").");
			if (Directory.Exists(folder)) foreach (string old in Directory.GetFiles(folder, "OpenBVE VR *.png")) File.Delete(old);
			Hold(0, place, top, ahead, 1.0, 0.0);
			Run(2);
			Vector3 lens = VrPhoto.LensAt;
			long ticks = System.Diagnostics.Stopwatch.GetTimestamp();
			int drew = 0;
			for (int i = 0; i < 12; i++)
			{
				VrPhoto.Draw(r, head, look, 1.0 / 72.0);
				if (VrPhoto.Drew) drew++;
			}
			GL.Finish();
			double each = (System.Diagnostics.Stopwatch.GetTimestamp() - ticks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / Math.Max(1, drew);
			Seen screenNow = OnScreen("photo-screen");
			Check(drew >= 2 && drew <= 6, "its screen gets a new picture every few frames (" + drew + " in 12, " + each.ToString("0.0", Inv) + " ms each).");
			int taken = VrPhoto.Taken, saved = VrPhoto.Saved;
			Hold(0, place, top, ahead, 1.0, 1.0);
			Run(2);
			bool goesIn = Math.Abs(VrPhoto.ButtonIn - VrPhoto.Press) < 1e-6;
			string first = Wait(DrawIts);
			Hold(0, place, top, ahead, 1.0, 1.0);
			Run(10); // held in: one photo, not a stream of them
			bool one = VrPhoto.Taken == taken + 1;
			Hold(0, place, top, ahead, 1.0, 0.0);
			Run(2);
			Check(goesIn && one && Math.Abs(VrPhoto.ButtonIn) < 1e-6 && VrPhoto.Saved == saved + 1 && first.Length > 0,
				"the trigger pushes the button and takes one photo" + (goesIn ? "" : " (the button doesn't go in)") + (one ? "" : " (" + (VrPhoto.Taken - taken) + " taken)") + (first.Length > 0 ? ", saved as " + Path.GetFileName(first) : " (none was saved)") + ".");
			Seen shownNow = OnScreen("photo-screen-after"); // (it shows the photo for a moment)

			// held on its side, and upside down
			string side = "", over = "";
			for (int k = 0; k < 2; k++)
			{
				Vector3 y = k == 0 ? Vector3.Normalize(right - ahead * Vector3.Dot(right, ahead)) : -1.0 * top;
				Vector3 o = lens - (y * 0.0970 + ahead * 0.0262 + Vector3.Cross(y, ahead) * 0.0225); // the lens where it was
				Hold(0, o, y, ahead, 1.0, 0.0);
				Run(2);
				Hold(0, o, y, ahead, 1.0, 1.0);
				Run(2);
				if ((VrPhoto.LensAt - lens).Norm() > 1e-4) Log("(the lens is " + (1000.0 * (VrPhoto.LensAt - lens).Norm()).ToString("0", Inv) + " mm from where it was)");
				string file = Wait(DrawIts);
				if (k == 0) side = file; else over = file;
				Hold(0, o, y, ahead, 1.0, 0.0);
				Run(2);
			}

			// the ordinary view from there, without the camera
			VrPhoto.Enabled = false;
			Run(1);
			Seen plain = new Seen(Picture("photo-plain", lens, lens + ahead), ww, wh, windowTan);
			VrPhoto.Enabled = true;
			string how;
			if (first.Length > 0)
			{
				Seen photo = ReadPicture(first, lensTan);
				bool same = Same(photo, plain, out how);
				Check(same && photo.W == VrPhoto.PhotoW && photo.H == VrPhoto.PhotoH, "the photo (" + photo.W + " x " + photo.H + ") shows what's in front of the lens, the right way round (" + how + ").");
				File.Copy(first, Path.Combine(Path.Combine(Program.FileSystem.SettingsFolder, "VrSelfTest"), "photo-taken.png"), true);
			}
			Check(Same(screenNow, plain, out how), "so does its screen before it, as your eye has it (" + how + ").");
			Check(Same(shownNow, plain, out how), "and the photo is on its screen for a moment after (" + how + ").");
			if (side.Length > 0)
			{
				Seen photo = ReadPicture(side, lensTan * VrPhoto.PhotoW / VrPhoto.PhotoH);
				bool same = Same(photo, plain, out how);
				Check(same && photo.W == VrPhoto.PhotoH && photo.H == VrPhoto.PhotoW, "one taken with the camera on its side is upright (" + photo.W + " x " + photo.H + "; " + how + ").");
				File.Copy(side, Path.Combine(Path.Combine(Program.FileSystem.SettingsFolder, "VrSelfTest"), "photo-taken-side.png"), true);
			}
			else Check(false, "a photo with the camera on its side is saved.");
			if (over.Length > 0) Check(Same(ReadPicture(over, lensTan), plain, out how), "and so is one with it upside down (" + how + ").");
			else Check(false, "a photo with the camera upside down is saved.");

			// let go: back on the chest; taken with the trigger already in; the pause panel; a hand that's lost
			Hold(0, place, top, ahead, 0.0, 0.0);
			Run(20);
			bool home = VrPhoto.Holder < 0 && (VrPhoto.Position - at0).Norm() < 1e-6;
			taken = VrPhoto.Taken;
			Hold(0, at0, y0, z0, 1.0, 1.0);
			Run(5);
			bool quiet = VrPhoto.Holder == 0 && VrPhoto.Taken == taken;
			VrPhoto.HandsOff();
			Run(5);
			bool still = VrPhoto.Holder == 0 && VrPhoto.Taken == taken;
			VrPhoto.Fake[0] = null;
			Run(2);
			Check(home && quiet && still && VrPhoto.Holder < 0, "let go of it's back on your chest, and a hand that takes it with the trigger in takes no photo" + (home ? "" : " (it isn't back)") + (quiet ? "" : " (it took one)") + (still ? "" : " (it took one after the pause panel)") + ".");
			VrPhoto.Enabled = wasOn;
			Run(2);
			VrPhoto.Fake[0] = VrPhoto.Fake[1] = null;
		}

		/// <summary>Frames until the photo that was asked for is saved; its file ("" if it isn't in ten seconds).</summary>
		private static string Wait(Action<double> frame)
		{
			int saved = VrPhoto.Saved;
			var clock = System.Diagnostics.Stopwatch.StartNew();
			do
			{
				frame(1.0 / 72.0);
				Thread.Sleep(5);
			} while (VrPhoto.Busy && clock.Elapsed.TotalSeconds < 10.0);
			return VrPhoto.Saved > saved && File.Exists(VrPhoto.LastFile) ? VrPhoto.LastFile : "";
		}

		/// <summary>The steady desktop picture (VrSteady): made-up heads that tremble, turn and lean; then a picture of it.</summary>
		private static void SteadyChecks(TrainBase train)
		{
			Vector3 x = new Vector3(1.0, 0.0, 0.0), y = new Vector3(0.0, 1.0, 0.0), z = new Vector3(0.0, 0.0, 1.0);
			// a head turned right by yaw, up by pitch and leaning by roll (degrees), and its eye: the left one of a Quest 2 (tangents)
			void Look(double yaw, double pitch, double roll, out Vector3 a, out Vector3 u, out Vector3 s)
			{
				double t1 = yaw * Math.PI / 180.0, t2 = pitch * Math.PI / 180.0, t3 = roll * Math.PI / 180.0;
				a = new Vector3(Math.Sin(t1) * Math.Cos(t2), Math.Sin(t2), Math.Cos(t1) * Math.Cos(t2));
				Vector3 level = Vector3.Normalize(Vector3.Cross(y, a)), over = Vector3.Cross(a, level);
				s = level * Math.Cos(t3) - over * Math.Sin(t3);
				u = Vector3.Cross(a, s);
			}
			const double left = -1.28, right = 0.93, top = 0.97, bottom = -1.19, dt = 1.0 / 72.0, aspect = 16.0 / 9.0;
			void Frame(double yaw, double pitch, double roll)
			{
				Look(yaw, pitch, roll, out Vector3 a, out Vector3 u, out Vector3 s);
				VrSteady.Follow(a, u, s, left, right, top, bottom, a, x, y, z, aspect, dt);
			}
			bool InsideEye()
			{
				for (int c = 0; c < 4; c++)
				{
					if (!VrSteady.InEye((c & 1) == 0 ? -1.0 : 1.0, (c & 2) == 0 ? -1.0 : 1.0, out double u, out double v) || !(u >= 0.0 && u <= 1.0 && v >= 0.0 && v <= 1.0)) return false;
				}
				return true;
			}
			double Yaw() => Math.Atan2(VrSteady.Ahead.X, VrSteady.Ahead.Z) * 180.0 / Math.PI;

			// a tremble: a degree to and fro, three times a second
			VrSteady.Reset();
			double lo = 1e9, hi = -1e9;
			for (int i = 0; i < 360; i++)
			{
				Frame(Math.Sin(2.0 * Math.PI * 3.0 * i * dt), 0.0, 0.0);
				if (i < 180) continue;
				lo = Math.Min(lo, Yaw());
				hi = Math.Max(hi, Yaw());
			}
			Check(0.5 * (hi - lo) < 0.2, string.Format(Inv, "a head that trembles a degree to and fro moves the steady picture {0:0.00} degrees.", 0.5 * (hi - lo)));

			// a quick turn: a quarter in half a second; then still
			VrSteady.Reset();
			double behind = 0.0;
			bool inside = true;
			for (int i = 0; i < 144; i++)
			{
				double yaw = 90.0 * Math.Min(1.0, i * dt / 0.5);
				Frame(yaw, 0.0, 0.0);
				inside &= InsideEye();
				behind = Math.Max(behind, yaw - Yaw());
			}
			Check(inside && behind > 2.0 && Math.Abs(Yaw() - 90.0) < 1.0, string.Format(Inv, "turn quickly and it comes after you ({0:0} degrees behind at most, {1:0.0} left after a second and a half), and never shows more than the eye saw{2}.", behind, 90.0 - Yaw(), inside ? "" : " (it does)"));

			// leaning, and looking up, down and round about: level, no wider than the eye, and always a picture
			VrSteady.Reset();
			for (int i = 0; i < 144; i++) Frame(20.0, -10.0, 25.0);
			double lean = Math.Asin(Math.Max(-1.0, Math.Min(1.0, VrSteady.Right.Y))) * 180.0 / Math.PI;
			bool wide = VrSteady.Wide > 0.35 && InsideEye();
			bool whole = true;
			var random = new Random(5);
			for (int i = 0; i < 2000; i++)
			{
				if (i % 200 == 0) VrSteady.Reset();
				Frame(random.NextDouble() * 360.0, random.NextDouble() * 178.0 - 89.0, random.NextDouble() * 120.0 - 60.0);
				double square = Vector3.Dot(VrSteady.Right, VrSteady.Up) + Vector3.Dot(VrSteady.Right, VrSteady.Ahead);
				whole &= Math.Abs(VrSteady.Right.NormSquared() - 1.0) < 1e-6 && Math.Abs(square) < 1e-6 && VrSteady.Wide > 0.05 && InsideEye();
			}
			Check(Math.Abs(lean) < 0.2 && wide && whole, string.Format(Inv, "with your head leaning 25 degrees it stays level ({0:0.0}), {1:0} degrees wide, and wherever you look it has a picture{2}.",
				lean, 2.0 * Math.Atan(VrSteady.Wide) * 180.0 / Math.PI, whole ? "" : " (not always)"));

			// the picture itself: an eye that leans 15 degrees, bent level, against the scene drawn level from the start
			NewRenderer r = Program.Renderer;
			var cam = r.Camera;
			int ci = Math.Max(0, Math.Min(train.Cars.Length - 1, train.CameraCar));
			CarBase car = train.Cars[ci];
			Vector3 zero = VrWalk.FromCar(car, Vector3.Zero);
			Vector3 Axis(Vector3 v) => Vector3.Normalize(VrWalk.FromCar(car, v) - zero);
			Vector3 cx = Axis(x), cy = Axis(y), cz = Axis(z), from = cam.AbsolutePosition;
			Vector3 World3(Vector3 v) => cx * v.X + cy * v.Y + cz * v.Z;
			Vector3 dir = VrWalk.ToCar(car, from + cam.AbsoluteDirection) - VrWalk.ToCar(car, from);
			double yaw0 = Math.Atan2(dir.X, dir.Z) * 180.0 / Math.PI;
			const int eyeSize = 1024, w = 640, h = 360;
			const double eyeTan = 1.1;
			CarBase.VrTrainVisible = true;
			CarBase.VrNearCar = -1;
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			int eyeFbo = Target(0, eyeSize, eyeSize), flat = Target(0, w, h);
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
			byte[] Read(int fbo, int width, int height)
			{
				byte[] p = new byte[width * height * 4];
				GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, fbo);
				GL.ReadPixels(0, 0, width, height, GlPixelFormat.Bgra, PixelType.UnsignedByte, p);
				GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
				return p;
			}
			Look(yaw0 + 6.0, -8.0, 15.0, out Vector3 ea, out Vector3 eu, out Vector3 es);
			Look(yaw0, -5.0, 0.0, out Vector3 ha, out _, out _);
			VrPlatformMonitor.Draw(r, eyeFbo, eyeSize, eyeSize, 2.0 * Math.Atan(eyeTan), from, World3(ea), World3(eu));
			byte[] raw = Read(eyeFbo, eyeSize, eyeSize);
			int copy = VrSteady.Copy(eyeSize, eyeSize);
			GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, eyeFbo);
			GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, copy);
			GL.BlitFramebuffer(0, 0, eyeSize, eyeSize, 0, 0, eyeSize, eyeSize, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
			VrSteady.Reset();
			VrSteady.Follow(World3(ea), World3(eu), World3(es), -eyeTan, eyeTan, eyeTan, -eyeTan, World3(ha), cx, cy, cz, w / (double)h, dt);
			bool drawn = copy != 0 && VrSteady.Draw(flat, w, h);
			byte[] steady = Read(flat, w, h);
			VrPlatformMonitor.Draw(r, flat, w, h, 2.0 * Math.Atan(VrSteady.High), from, World3(VrSteady.Ahead), World3(VrSteady.Up));
			byte[] straight = Read(flat, w, h);
			GL.DeleteFramebuffer(eyeFbo);
			GL.DeleteFramebuffer(flat);
			ErrorCode error = GL.GetError();
			if (error != ErrorCode.NoError) Log("(the graphics card says " + error + ")");
			SavePicture("steady-eye", raw, eyeSize, eyeSize);
			SavePicture("steady-picture", steady, w, h);
			bool same = Same(new Seen(steady, w, h, VrSteady.High), new Seen(straight, w, h, VrSteady.High), out string how);
			Check(drawn && same, "the desktop's steady picture is the eye's, level: as if it had been drawn that way (" + how + ").");
			VrSteady.Reset();
			World.UpdateAbsoluteCamera(0.0);
		}
	}
}
