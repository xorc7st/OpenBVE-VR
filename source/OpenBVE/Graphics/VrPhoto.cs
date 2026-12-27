// OpenBVE VR: a camera in your hand, for photos of the game to show people (DESIGN §17.56).
//
// Our own model (Data\VrKit\Common\Camera*.csv, made by vr-dev\tools\make_camera.py): a small camera on a grip, with a screen on
// its back. Turned on in Settings (off until then, like the radio), it hangs on your chest.
//   - Grip near it with either hand to take it: a fist round the grip, as on the power handle, and the lens looks the way your
//     knuckles do. Grip it with the other hand to pass it over. Let go of it and it's back on your chest.
//   - While you hold it, its screen shows what the lens sees: a small picture of its own, drawn every few frames.
//   - The trigger takes a photo: the button goes down, the shutter clicks, the screen holds the picture for a moment, and it's
//     saved, 1920 x 1080, in your Pictures, in the folder "OpenBVE VR". A photo taken with the camera on its side is upright.
// The photo is drawn once, big and smooth, between two frames; it comes back from the graphics card a few frames later and is
// written on a thread of its own, so the game doesn't stand still for it. It's a file on your own PC: nothing is sent anywhere.
// The self-test's and the stress test's go into their own folder, never into the player's Pictures.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using LibRender2;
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
	internal static class VrPhoto
	{
		/// <summary>The settings page's "Camera": off unless turned on.</summary>
		internal static bool Enabled;
		/// <summary>The hand that has it (0 left, 1 right), or -1: it's on your chest.</summary>
		internal static int Holder = -1;
		/// <summary>How often a hand took it, and how many photos were taken and saved (self-test, stress test).</summary>
		internal static int Takes, Taken, Saved;
		/// <summary>There is one on this train.</summary>
		internal static bool Made;
		/// <summary>A picture of its own was drawn this frame: the platform monitors leave theirs for the next.</summary>
		internal static bool Drew;
		/// <summary>Self-test and pictures: made-up hands, left and right (no headset), in the world.</summary>
		internal static readonly VrRadio.FakeHand?[] Fake = new VrRadio.FakeHand?[2];

		internal const int PhotoW = 1920, PhotoH = 1080, ScreenW = 384, ScreenH = 216;
		/// <summary>How high the lens sees (radians): about 86 degrees across, a wide one, for a small cab.</summary>
		internal const double Fov = 55.0 * Math.PI / 180.0;
		private const int Samples = 4;
		private const double GrabReach = 0.11;
		/// <summary>The part a hand can take, from the grip's foot to the top of the body (make_camera.py; metres).</summary>
		private const double Low = -0.05, High = 0.12;
		/// <summary>In the camera's own coordinates: just before the lens, and the middle of the screen (make_camera.py).</summary>
		private static readonly Vector3 Lens = new Vector3(0.0225, 0.0970, 0.0262), Back = new Vector3(0.0, 0.0930, -0.0133);
		/// <summary>How far the button goes in.</summary>
		internal const double Press = 0.0018;
		/// <summary>The screen's size (make_camera.py).</summary>
		internal const double ScreenWide = 0.0880, ScreenHigh = 0.0495;
		private const double ShootOn = 0.55, ShootOff = 0.35;
		/// <summary>The screen's picture is redrawn every so many frames, and holds a photo this long (s).</summary>
		private const int DrawEvery = 3;
		private const double ShowsFor = 1.2;

		private const int Body = 0, Button = 1, Glass = 2;
		private static readonly string[] files = { "Camera", "CameraButton", "CameraScreen" };
		private static readonly AnimatedObject[] parts = new AnimatedObject[files.Length];
		private static TrainBase builtFor;
		private static readonly VrGrip[] grips = { new VrGrip(), new VrGrip() };
		/// <summary>The trigger has been let go of since this hand took the camera; it's in now; a photo is to be taken.</summary>
		private static bool armed, pressed, wanted;

		// this frame's hands: there, the grip pose, the trigger
		private static readonly bool[] valid = new bool[2];
		private static readonly Vector3[] hp = new Vector3[2], hx = new Vector3[2], hy = new Vector3[2], hz = new Vector3[2];
		private static readonly double[] pull = new double[2];

		/// <summary>Where it is, as last drawn: its origin (the middle of the grip) and its axes (right, up, the way it looks).</summary>
		internal static Vector3 Position, Right, Up, Ahead;
		private static double drawnScale = 1.0;
		/// <summary>The car's up, for a photo that stands upright.</summary>
		private static Vector3 upright = new Vector3(0.0, 1.0, 0.0);

		internal static bool Is(AnimatedObject o) => o != null && Array.IndexOf(parts, o) >= 0;

		internal static void Reset()
		{
			if (screen?.OpenGlTextures != null)
			{
				foreach (OpenGlTexture t in screen.OpenGlTextures) if (pictures[0] != 0 && Array.IndexOf(pictures, t.Name) >= 0) { t.Name = 0; t.Valid = false; }
			}
			if (pictures[0] != 0)
			{
				GL.DeleteTextures(2, pictures);
				GL.DeleteFramebuffer(screenFbo);
				GL.DeleteRenderbuffer(screenDepth);
			}
			pictures[0] = pictures[1] = screenFbo = screenDepth = 0;
			Array.Clear(parts, 0, parts.Length);
			screen = null;
			Made = false;
			builtFor = null;
			Takes = Taken = Saved = 0;
			shows = 0.0;
			grips[0].Clear();
			grips[1].Clear();
			LetGo();
		}

		private static void LetGo()
		{
			Holder = -1;
			armed = pressed = wanted = false;
			VrHands.Holding(0, VrHands.CameraHold, false);
			VrHands.Holding(1, VrHands.CameraHold, false);
		}

		/// <summary>Hangs it on the chest of this train's driver, or of its conductor in conductor mode. Once a train.</summary>
		internal static void Build(TrainBase train)
		{
			if (train == null || train == builtFor) return;
			Reset();
			builtFor = train;
			int car = VrConductor.Active ? VrConductor.Car : -1;
			CameraRestrictionMode cab = train.Cars[train.DriverCar].CameraRestrictionMode;
			if (car < 0 && cab != CameraRestrictionMode.NotAvailable && cab != CameraRestrictionMode.Restricted3D) return; // (a flat picture of a cab: no hands in it)
			string folder = Path.Combine(Path.Combine(Program.FileSystem.DataFolder, "VrKit"), "Common");
			for (int i = 0; i < files.Length; i++)
			{
				string path = Path.Combine(folder, files[i] + ".csv");
				if (!File.Exists(path) || !Program.CurrentHost.LoadObject(path, System.Text.Encoding.UTF8, out UnifiedObject loaded) || !(loaded is StaticObject model))
				{
					Log("no camera: " + path + " could not be loaded.");
					Array.Clear(parts, 0, parts.Length);
					return;
				}
				parts[i] = new AnimatedObject(Program.CurrentHost) { States = new[] { new ObjectState(model) }, CurrentState = 0, StateFiles = new[] { "vr-camera" } };
			}
			VrCabKit.AddTo(train, car, new List<AnimatedObject>(parts));
			Made = parts[Body].internalObject != null;
			if (!Made)
			{
				Array.Clear(parts, 0, parts.Length);
				return;
			}
			foreach (MeshMaterial m in parts[Glass].States[0].Prototype.Mesh.Materials) if (m.DaytimeTexture != null) screen = m.DaytimeTexture;
			Log("the camera is on your chest" + (Enabled ? "." : " (turned off in Settings)."));
		}

		/// <summary>Once a frame, after the train's objects have moved and after everything else a hand can take. head*: the headset's
		/// position and its right and back directions in the world; up: the car's up.</summary>
		internal static void Update(VrInput input, VrHands.GripToWorld gripToWorld, Vector3 head, Vector3 headRight, Vector3 headBack, Vector3 up, double scale, double dt)
		{
			TrainBase train = TrainManager.PlayerTrain;
			Build(train);
			if (!Made || train == null) return;
			upright = up;
			if (!Enabled)
			{
				if (Holder >= 0) LetGo();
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
					VrRadio.FakeHand f = Fake[h].GetValueOrDefault();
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
			if (Holder >= 0 && (!valid[Holder] || !grips[Holder].Closed))
			{
				LetGo();
				Log("camera let go: back on your chest.");
			}
			Vector3 o, x, y, z;
			if (Holder >= 0) InHand(Holder, hp[Holder], hx[Holder], hy[Holder], hz[Holder], scale, out o, out x, out y, out z);
			else Chest(head, headRight, headBack, up, scale, out o, out x, out y, out z);
			for (int h = 0; h < 2; h++)
			{
				if (!valid[h] || h == Holder) continue;
				double away = Away(h, o, y, scale);
				if (Holder < 0) grips[h].Feel(input, h, away, GrabReach);
				if (!grips[h].Rising || VrGrip.Busy(h) || away >= GrabReach) continue;
				Log((h == 0 ? "left" : "right") + " hand takes the camera " + (Holder >= 0 ? "from the other." : "off your chest."));
				LetGo();
				Holder = h;
				Takes++;
				frame = DrawEvery - 1; // (its screen comes on at once)
				input?.Vibrate(h, 0.5f, 0.02);
				InHand(h, hp[h], hx[h], hy[h], hz[h], scale, out o, out x, out y, out z);
				break;
			}
			if (Holder >= 0)
			{
				if (pull[Holder] < ShootOff) armed = true;
				bool now = armed && pull[Holder] > (pressed ? ShootOff : ShootOn);
				if (now && !pressed && !Busy)
				{
					wanted = true;
					Taken++;
					input?.Vibrate(Holder, 0.6f, 0.015);
					Click(train, o);
				}
				pressed = now;
			}
			Place(o, x, y, z, scale);
			VrHands.Holding(0, VrHands.CameraHold, Holder == 0);
			VrHands.Holding(1, VrHands.CameraHold, Holder == 1);
		}

		/// <summary>The pause panel is coming up: the trigger works that now. The camera stays in the hand.</summary>
		internal static void HandsOff() => armed = pressed = wanted = false;

		private static SoundHandle click;
		private static bool clickLoaded;

		private static void Click(TrainBase train, Vector3 at)
		{
			if (!clickLoaded)
			{
				clickLoaded = true;
				click = VrCabButtons.ClickSound("CameraShutter.wav");
			}
			int c = VrConductor.Active ? VrConductor.Car : train.DriverCar;
			if (click == null || Program.Sounds == null || c < 0 || c >= train.Cars.Length) return;
			Program.Sounds.PlaySound(click, 1.0, 0.6, VrWalk.ToCar(train.Cars[c], at), train.Cars[c], false);
		}

		// ---- where it is ----

		private static double Away(int h, Vector3 o, Vector3 y, double scale)
		{
			Vector3 fist = VrHands.InGrip(h, VrHands.CameraHold.At, hp[h], hx[h], hy[h], hz[h], scale) - o;
			double along = Math.Max(Low * scale, Math.Min(High * scale, Vector3.Dot(fist, y)));
			return (fist - y * along).Norm();
		}

		/// <summary>In a hand, from its grip pose: the grip through the fist, the body over the thumb, the lens the way the knuckles
		/// point (the left hand is the right one's mirror image, but not the camera).</summary>
		internal static void InHand(int h, Vector3 p, Vector3 gx, Vector3 gy, Vector3 gz, double scale, out Vector3 o, out Vector3 x, out Vector3 y, out Vector3 z)
		{
			double m = h == 0 ? -1.0 : 1.0;
			Vector3 a = VrHands.CrankAlong;
			y = -Vector3.Normalize(gx * (m * a.X) + gy * a.Y + gz * a.Z);
			z = Vector3.Normalize(-gy - y * Vector3.Dot(-gy, y));
			x = Vector3.Cross(y, z);
			o = VrHands.InGrip(h, VrHands.CameraHold.At, p, gx, gy, gz, scale);
		}

		/// <summary>The other way: the grip pose that holds a camera here, looking there (made-up hands).</summary>
		internal static void GripFor(int h, Vector3 o, Vector3 y, Vector3 z, double scale, out Vector3 p, out Vector3 gx, out Vector3 gy, out Vector3 gz)
		{
			double m = h == 0 ? -1.0 : 1.0;
			Vector3 a = VrHands.CrankAlong, top = new Vector3(-m * a.X, -a.Y, -a.Z), knuckles = new Vector3(0.0, -1.0, 0.0);
			VrHands.AxesFrom(top, Vector3.Normalize(knuckles - top * Vector3.Dot(knuckles, top)), y, z, out gx, out gy, out gz);
			p = o - VrHands.InGrip(h, VrHands.CameraHold.At, Vector3.Zero, gx, gy, gz, scale);
		}

		/// <summary>Hanging on your chest, looking ahead.</summary>
		internal static void Chest(Vector3 head, Vector3 right, Vector3 back, Vector3 up, double scale, out Vector3 o, out Vector3 x, out Vector3 y, out Vector3 z)
		{
			Vector3 f = -back - up * Vector3.Dot(-back, up);
			f = f.NormSquared() > 1e-9 ? Vector3.Normalize(f) : Vector3.Normalize(Vector3.Cross(right, up));
			o = head - up * (0.42 * scale) + f * (0.12 * scale);
			y = up;
			z = f;
			x = Vector3.Cross(y, z);
		}

		/// <summary>Writes the parts' matrices (as VrKey.Place: the objects' world has z mirrored).</summary>
		private static void Place(Vector3 o, Vector3 x, Vector3 y, Vector3 z, double scale)
		{
			Position = o;
			Right = x;
			Up = y;
			Ahead = z;
			drawnScale = scale;
			Vector3 sx = x * scale, sy = y * scale, sz = z * scale;
			for (int i = 0; i < parts.Length; i++)
			{
				Vector3 at = i == Button && pressed ? o - sy * Press : o;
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

		/// <summary>A point of the camera's own, in the world, as it was last drawn.</summary>
		internal static Vector3 PointOf(Vector3 own) => Position + (Right * own.X + Up * own.Y + Ahead * own.Z) * drawnScale;
		internal static Vector3 LensAt => PointOf(Lens);
		internal static Vector3 ScreenAt => PointOf(Back);

		// ---- its pictures ----

		/// <summary>The screen part's picture, and our two that it shows instead (one is drawn while the other shows).</summary>
		private static Texture screen;
		private static readonly int[] pictures = new int[2];
		private static int screenFbo, screenDepth, showing, frame;
		private static double shows;
		/// <summary>What the screen's pictures cost: a line in the log every ten seconds they were drawn in.</summary>
		private static readonly System.Diagnostics.Stopwatch cost = new System.Diagnostics.Stopwatch();
		private static int drawn;
		private static double drawnFor, photoTook;

		/// <summary>Once a frame, before the eyes are drawn (renderer state as for an eye): the photo that was asked for, or else the
		/// screen's picture now and then. head, look: where you are, and which way you look.</summary>
		internal static void Draw(NewRenderer r, Vector3 head, Vector3 look, double dt)
		{
			Drew = false;
			Collect();
			if (screen != null) screen.LastAccess = Environment.TickCount; // never unloaded as unused
			if (!Made || !Enabled || Holder < 0) return;
			drawnFor += dt;
			if (drawnFor >= 10.0)
			{
				if (drawn > 0) Log(string.Format(CultureInfo.InvariantCulture, "the camera's screen: {0} picture(s) in {1:0} s, {2:0.00} ms each on the CPU.", drawn, drawnFor, cost.Elapsed.TotalMilliseconds / drawn));
				drawnFor = 0.0;
				drawn = 0;
				cost.Reset();
			}
			if (wanted)
			{
				wanted = false;
				Drew = true;
				var took = System.Diagnostics.Stopwatch.StartNew();
				Shoot(r);
				photoTook = took.Elapsed.TotalMilliseconds;
				return;
			}
			if (shows > 0.0)
			{
				shows -= dt;
				return;
			}
			if (++frame < DrawEvery) return;
			Vector3 to = ScreenAt - head;
			double far = to.Norm();
			if (far > 1e-3 && (Vector3.Dot(to, Ahead) < 0.1 * far || Vector3.Dot(to, look) < 0.4 * far)) return; // (its back, or out of sight)
			frame = 0;
			Drew = true;
			drawn++;
			cost.Start();
			Live(r);
			cost.Stop();
		}

		/// <summary>The screen shows what the lens sees now.</summary>
		private static void Live(NewRenderer r)
		{
			if (!MakeScreen()) return;
			int back = 1 - showing;
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, screenFbo);
			GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, pictures[back], 0);
			VrPlatformMonitor.Draw(r, screenFbo, ScreenW, ScreenH, Fov, LensAt, Ahead, Up);
			Show(back);
		}

		private static bool MakeScreen()
		{
			if (pictures[0] != 0) return true;
			if (screen == null) return false;
			GL.GenTextures(2, pictures);
			foreach (int p in pictures)
			{
				GL.BindTexture(TextureTarget.Texture2D, p);
				GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, ScreenW, ScreenH, 0, GlPixelFormat.Bgra, PixelType.UnsignedByte, IntPtr.Zero);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
				GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
			}
			GL.BindTexture(TextureTarget.Texture2D, 0);
			screenDepth = GL.GenRenderbuffer();
			GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, screenDepth);
			GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.DepthComponent32f, ScreenW, ScreenH);
			GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);
			screenFbo = GL.GenFramebuffer();
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, screenFbo);
			GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, screenDepth);
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, FrameBufferObject.DefaultFramebuffer);
			Program.Renderer.LastBoundTexture = null;
			return true;
		}

		/// <summary>The screen part shows this one of our two pictures.</summary>
		private static void Show(int which)
		{
			GL.BindTexture(TextureTarget.Texture2D, pictures[which]);
			GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
			GL.BindTexture(TextureTarget.Texture2D, 0);
			Program.Renderer.LastBoundTexture = null;
			showing = which;
			if (screen?.OpenGlTextures == null) return;
			foreach (OpenGlTexture t in screen.OpenGlTextures)
			{
				t.Name = pictures[which];
				t.Valid = true;
			}
		}

		// ---- a photo ----

		private static int coming, waited;
		private static IntPtr fence;
		private static RotateFlipType turn;
		private static byte[] rows;
		private static Thread writer;
		/// <summary>What the writing thread has to say: the file's name, or what went wrong.</summary>
		private static volatile string written, failed;
		/// <summary>The last photo's file (self-test).</summary>
		internal static string LastFile = "";

		/// <summary>The last photo is still on its way.</summary>
		internal static bool Busy => wanted || coming != 0 || writer != null;

		/// <summary>Where the photos go: "OpenBVE VR" in your Pictures. A test's stay in its own folder.</summary>
		internal static string Folder
		{
			get
			{
				if (VrSelfTest.Requested || VrStress.What != null) return Path.Combine(Path.Combine(Program.FileSystem.SettingsFolder, "VrSelfTest"), "Photos");
				string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
				return Path.Combine(pictures.Length > 0 ? pictures : Program.FileSystem.SettingsFolder, "OpenBVE VR");
			}
		}

		/// <summary>Draws the photo, starts it on its way back from the card, and puts it on the screen.</summary>
		private static void Shoot(NewRenderer r)
		{
			int fbo = 0, colour = 0, depth = 0, flat = 0, flatFbo = 0;
			double far = r.VrFar;
			try
			{
				int samples = Math.Min(Samples, GL.GetInteger(GetPName.MaxSamples));
				if (!Target(samples, out fbo, out colour, out depth))
				{
					Delete(ref fbo, ref colour, ref depth);
					if (!Target(0, out fbo, out colour, out depth)) throw new InvalidOperationException("the graphics card has no room for it");
				}
				// (held on its side, the photo is turned upright; one of the floor or the ceiling has no upright)
				double roll = Math.Abs(Vector3.Dot(Ahead, upright)) > 0.8 ? 0.0 : Math.Atan2(Vector3.Dot(Right, upright), Vector3.Dot(Up, upright)) * 180.0 / Math.PI;
				turn = Math.Abs(roll) < 45.0 ? RotateFlipType.RotateNoneFlipNone : Math.Abs(roll) > 135.0 ? RotateFlipType.Rotate180FlipNone : roll < 0.0 ? RotateFlipType.Rotate90FlipNone : RotateFlipType.Rotate270FlipNone;
				r.VrFar = 0.0; // (the scenery as far as the game has it, not only as far as the headset draws it)
				VrPlatformMonitor.Draw(r, fbo, PhotoW, PhotoH, Fov, LensAt, Ahead, Up);

				flat = GL.GenTexture();
				GL.BindTexture(TextureTarget.Texture2D, flat);
				GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, PhotoW, PhotoH, 0, GlPixelFormat.Bgra, PixelType.UnsignedByte, IntPtr.Zero);
				flatFbo = GL.GenFramebuffer();
				GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, fbo);
				GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, flatFbo);
				GL.FramebufferTexture2D(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, flat, 0);
				GL.Disable(EnableCap.ScissorTest);
				GL.BlitFramebuffer(0, 0, PhotoW, PhotoH, 0, 0, PhotoW, PhotoH, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);

				coming = GL.GenBuffer();
				waited = 0;
				GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, flatFbo);
				GL.BindBuffer(BufferTarget.PixelPackBuffer, coming);
				GL.BufferData(BufferTarget.PixelPackBuffer, PhotoW * PhotoH * 4, IntPtr.Zero, BufferUsageHint.StreamRead);
				GL.PixelStore(PixelStoreParameter.PackAlignment, 4);
				GL.ReadPixels(0, 0, PhotoW, PhotoH, GlPixelFormat.Bgra, PixelType.UnsignedByte, IntPtr.Zero);
				GL.BindBuffer(BufferTarget.PixelPackBuffer, 0);
				fence = GL.FenceSync(SyncCondition.SyncGpuCommandsComplete, WaitSyncFlags.None);

				if (MakeScreen())
				{
					// a quarter of its size first, so that what's fine in it doesn't flicker on the little screen
					int back = 1 - showing;
					GL.BindTexture(TextureTarget.Texture2D, flat);
					GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
					GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, flatFbo);
					GL.FramebufferTexture2D(FramebufferTarget.ReadFramebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, flat, 2);
					GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, screenFbo);
					GL.FramebufferTexture2D(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, pictures[back], 0);
					GL.BlitFramebuffer(0, 0, PhotoW / 4, PhotoH / 4, 0, 0, ScreenW, ScreenH, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Linear);
					Show(back);
					shows = ShowsFor;
				}
				GL.Flush();
			}
			catch (Exception ex)
			{
				Log("the photo went wrong: " + ex.Message);
				VrNotice.Show("The photo couldn't be taken:\n" + ex.Message + ".");
			}
			finally
			{
				r.VrFar = far;
				if (flat != 0) GL.DeleteTexture(flat);
				if (flatFbo != 0) GL.DeleteFramebuffer(flatFbo);
				Delete(ref fbo, ref colour, ref depth);
				GL.BindFramebuffer(FramebufferTarget.Framebuffer, FrameBufferObject.DefaultFramebuffer);
				GL.BindTexture(TextureTarget.Texture2D, 0);
				Program.Renderer.LastBoundTexture = null;
			}
		}

		/// <summary>Something of a photo's size to draw in. False: the card doesn't give it.</summary>
		private static bool Target(int samples, out int fbo, out int colour, out int depth)
		{
			colour = GL.GenRenderbuffer();
			GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, colour);
			GL.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, samples, RenderbufferStorage.Rgba8, PhotoW, PhotoH);
			depth = GL.GenRenderbuffer();
			GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, depth);
			GL.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, samples, RenderbufferStorage.DepthComponent32f, PhotoW, PhotoH);
			GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);
			fbo = GL.GenFramebuffer();
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
			GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, colour);
			GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, depth);
			return GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer) == FramebufferErrorCode.FramebufferComplete;
		}

		private static void Delete(ref int fbo, ref int colour, ref int depth)
		{
			if (fbo != 0) GL.DeleteFramebuffer(fbo);
			if (colour != 0) GL.DeleteRenderbuffer(colour);
			if (depth != 0) GL.DeleteRenderbuffer(depth);
			fbo = colour = depth = 0;
		}

		/// <summary>A photo that has come back from the card goes to the thread that writes it; one that's written is told.</summary>
		internal static void Collect()
		{
			if (coming != 0)
			{
				WaitSyncStatus s = GL.ClientWaitSync(fence, ClientWaitSyncFlags.None, 0L);
				if (s != WaitSyncStatus.AlreadySignaled && s != WaitSyncStatus.ConditionSatisfied && ++waited < 100) return;
				if (rows == null) rows = new byte[PhotoW * PhotoH * 4];
				GL.BindBuffer(BufferTarget.PixelPackBuffer, coming);
				IntPtr from = GL.MapBuffer(BufferTarget.PixelPackBuffer, BufferAccess.ReadOnly);
				bool there = from != IntPtr.Zero;
				if (there) Marshal.Copy(from, rows, 0, rows.Length);
				GL.UnmapBuffer(BufferTarget.PixelPackBuffer);
				GL.BindBuffer(BufferTarget.PixelPackBuffer, 0);
				GL.DeleteBuffer(coming);
				GL.DeleteSync(fence);
				coming = 0;
				if (!there)
				{
					VrNotice.Show("The photo couldn't be read back from the graphics card.");
					return;
				}
				string folder = Folder;
				RotateFlipType t = turn;
				writer = new Thread(() => Write(folder, t)) { Name = "VR photo" };
				writer.Start(); // (not in the background: the game waits for it as it closes, a fraction of a second)
			}
			if (writer == null || writer.IsAlive) return;
			writer = null;
			if (written != null)
			{
				Saved++;
				LastFile = written;
				Log("photo " + Saved + " saved: " + Path.GetFileName(written) + " (drawn in " + photoTook.ToString("0.0", CultureInfo.InvariantCulture) + " ms).");
				if (Saved == 1) VrNotice.Show("Photo saved in your Pictures,\nin the folder OpenBVE VR.");
			}
			else VrNotice.Show("The photo couldn't be saved:\n" + failed);
			written = failed = null;
		}

		/// <summary>On its own thread: the card's rows (from the bottom up) into a PNG.</summary>
		private static void Write(string folder, RotateFlipType t)
		{
			try
			{
				using (Bitmap b = new Bitmap(PhotoW, PhotoH, GdiPixelFormat.Format24bppRgb))
				{
					BitmapData data = b.LockBits(new Rectangle(0, 0, PhotoW, PhotoH), ImageLockMode.WriteOnly, GdiPixelFormat.Format24bppRgb);
					byte[] line = new byte[PhotoW * 3];
					for (int y = 0; y < PhotoH; y++)
					{
						for (int x = 0, a = (PhotoH - 1 - y) * PhotoW * 4, c = 0; x < PhotoW; x++, a += 4, c += 3)
						{
							line[c] = rows[a];
							line[c + 1] = rows[a + 1];
							line[c + 2] = rows[a + 2];
						}
						Marshal.Copy(line, 0, data.Scan0 + y * data.Stride, line.Length);
					}
					b.UnlockBits(data);
					if (t != RotateFlipType.RotateNoneFlipNone) b.RotateFlip(t);
					Directory.CreateDirectory(folder);
					string name = "OpenBVE VR " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture), path = Path.Combine(folder, name + ".png");
					for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, name + " (" + i.ToString(CultureInfo.InvariantCulture) + ").png");
					using (MemoryStream png = new MemoryStream())
					{
						b.Save(png, ImageFormat.Png);
						File.WriteAllBytes(path, png.ToArray());
					}
					written = path;
				}
			}
			catch (Exception ex)
			{
				failed = ex.Message;
			}
		}

		// ---- for the self-test ----

		/// <summary>Puts it back where it was last drawn: the train's own update has moved it with the car.</summary>
		internal static void Again()
		{
			if (Made) Place(Position, Right, Up, Ahead, drawnScale);
		}

		/// <summary>How far the button is in (metres).</summary>
		internal static double ButtonIn
		{
			get
			{
				Vector4 b = parts[Button].internalObject.Translation.Row3, c = parts[Body].internalObject.Translation.Row3;
				return Vector3.Dot(new Vector3(c.X - b.X, c.Y - b.Y, b.Z - c.Z), Up);
			}
		}

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: " + what);
	}
}
