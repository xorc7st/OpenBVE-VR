// OpenBVE VR: platform CCTV monitors for one-person operation (OPTO, step 15, DESIGN §16, log §17.28).
//
// In driver mode you work the doors yourself from the cab's door panel, as an OPTO train operator does. An OPTO T/O
// can't see the length of the train from the cab, so at every station a pair of CCTV monitors hangs over the platform
// edge a few metres ahead of where the cab stops, facing the cab, and each shows a camera on the platform looking back
// along the train's side: the first the front half of the train, the second the back half. Here:
//   - at load, for every station the player's train stops at, on each side its doors open: two monitors (screens in
//     a dark housing on a hanger) and two cameras, placed from the route's own stop point and the train's length and
//     width (no route file is changed);
//   - a camera's picture is the game's own view from it (NewRenderer.RenderScene into a small texture of its own, the
//     way a headset eye is drawn), redrawn one camera at a time every few frames while you're near its monitors, so it
//     costs little: two pictures each, drawn and shown in turn, as a camera can't show the picture it's drawing;
//   - the monitors' screens are an ordinary object of the world whose texture is that picture;
//   - looking at the monitors (the head turned to within 12 degrees of them, for 0.4 s), or out of the cab window on
//     the platform side back along the train, counts as looking at the platform. The first CLOSE at a stop without a
//     look is logged, and nothing is stopped (as the zebra board: "keep logging it it might be used to penalize users
//     in the future").
// Driver mode only (the conductor watches the platform from the train). Off until it's turned on: Settings, "OPTO
// cameras" (vr.cfg optoCameras=; DESIGN §17.52).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using LibRender2;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Routes;
using OpenBveApi.Textures;
using OpenTK.Graphics.OpenGL;
using RouteManager2.Stations;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;
using Vector4 = OpenBveApi.Math.Vector4;
using PixelFormat = OpenTK.Graphics.OpenGL.PixelFormat;

namespace OpenBve.Graphics
{
	internal static class VrPlatformMonitor
	{
		/// <summary>The settings page's "OPTO cameras": off unless turned on (the owner's wish).</summary>
		internal static bool Enabled;
		/// <summary>A camera's picture (4:3).</summary>
		internal const int PictureWidth = 320, PictureHeight = 240;
		/// <summary>One camera is redrawn every this many headset frames (72 Hz: 12 pictures a second in all).</summary>
		internal static int RenderEvery = 6;
		/// <summary>Monitors this near your head are kept live (m); further, their pictures stand still.</summary>
		private const double LiveReach = 70.0, ShowReach = 400.0;
		/// <summary>Pictures are redrawn only below this speed (m/s; the T/O watches them at a stop), and only of monitors
		/// within this angle of where you look (none behind you).</summary>
		private const double LiveSpeed = 15.0 / 3.6, LiveCone = 75.0 * Math.PI / 180.0;
		private static readonly System.Diagnostics.Stopwatch renderClock = new System.Diagnostics.Stopwatch();
		private static double statsTime;
		private static int statsRenders;
		private const double LookCone = 12.0 * Math.PI / 180.0, LookTime = 0.4, LookReach = 40.0;
		/// <summary>The monitors stand this far ahead of the stop point, out from the car's side and up from its floor.</summary>
		private const double Ahead = 4.0, OutFromSide = 0.5, ScreenW = 0.40, ScreenH = 0.30, ScreenGap = 0.06;
		private const double CameraFov = 40.0 * Math.PI / 180.0;
		/// <summary>A NYC platform's top above the rail (level with the car's floor, m).</summary>
		private const double PlatformHeight = 1.06;

		internal sealed class Camera
		{
			internal Vector3 Position, Direction, Up;
			internal readonly int[] Pictures = new int[2];
			internal int Shown, Fbo, Depth;
			internal Texture Screen;
			internal int Renders;
		}

		internal sealed class Monitor
		{
			internal int Station, Side;
			/// <summary>The track whose platform they're for: only the ones of the track your train is on are there.</summary>
			internal int Rail;
			internal double TrackPosition;
			/// <summary>The middle of the pair of screens, the way they face (towards the cab) and their right.</summary>
			internal Vector3 Position, Facing, Right, Up;
			internal ObjectState State;
			internal bool Shown;
			internal readonly List<Camera> Cameras = new List<Camera>();
		}

		internal static readonly List<Monitor> Monitors = new List<Monitor>();
		internal static int Stations, Rendered, Looked, Missed;
		/// <summary>Stations the route's VR file turned the monitors off at.</summary>
		internal static int TurnedOff;
		/// <summary>This stop: the platform has been looked at; the monitors of the station stopped at (or none).</summary>
		internal static bool Seen;
		internal static int StopStation = -1;
		/// <summary>Self-test: a fake head (no headset).</summary>
		internal static Vector3? FakeHead, FakeLook;

		private static int frame, next;
		private static double looking;
		private static bool atStop, closeLogged;
		private static int stopAt = -1, jumps;
		private static int sideSign;

		internal static void Reset()
		{
			foreach (Monitor m in Monitors)
			{
				if (m.Shown && m.State != null) Program.Renderer.VisibleObjects.HideObject(m.State);
				foreach (Camera c in m.Cameras)
				{
					if (c.Fbo != 0) GL.DeleteFramebuffer(c.Fbo);
					if (c.Depth != 0) GL.DeleteRenderbuffer(c.Depth);
					if (c.Pictures[0] != 0) GL.DeleteTextures(2, c.Pictures);
				}
			}
			Monitors.Clear();
			Stations = Rendered = Looked = Missed = TurnedOff = 0;
			Seen = false;
			StopStation = -1;
			frame = next = 0;
			looking = 0.0;
			atStop = closeLogged = false;
			stopAt = -1;
		}

		/// <summary>At load: monitors and cameras for every station the train stops at (driver mode, VR or the self-test).</summary>
		internal static void Build(TrainBase train)
		{
			Reset();
			// built even when turned off: the settings page can turn them on in the train (DESIGN §17.31)
			if (VrConductor.Requested || train?.Cars == null || train.Cars.Length == 0) return;
			if (!VrRenderer.Requested && !VrSelfTest.Requested) return;
			RouteStation[] stations = Program.CurrentRoute?.Stations;
			if (stations == null) return;
			double length = 0.0;
			foreach (var car in train.Cars) length += car.Length;
			var front = train.Cars[0];
			double halfWidth = 0.5 * (front.Width > 0.5 ? front.Width : 2.7);
			// the cab's floor-to-eye: the driver's eye above the rail, less a seated eye (1.2 m) gives the floor
			double eye = train.Cars[train.DriverCar].Driver.Y > 1.0 ? train.Cars[train.DriverCar].Driver.Y : 2.3;
			string folder = Path.Combine(Path.GetTempPath(), "OpenBveVr");
			try
			{
				Directory.CreateDirectory(folder);
			}
			catch (Exception ex)
			{
				Log("platform monitors: none, there's nowhere to put their files: " + ex.Message);
				return;
			}
			for (int i = 0; i < stations.Length; i++)
			{
				RouteStation st = stations[i];
				if (st == null || st.Dummy || st.Stops == null || st.Stops.Length == 0 || !st.PlayerStops()) continue;
				if (VrRouteFile.MonitorsOff(i)) { TurnedOff++; continue; } // the route's VR file: monitors="off" (DESIGN §17.33)
				// one pair for each track the station has a stop on (a branch over a punch box's points can have its own)
				List<int> rails = new List<int>();
				foreach (StationStop p in st.Stops)
				{
					if (!rails.Contains(p.RailIndex) && Program.CurrentRoute.Tracks.ContainsKey(p.RailIndex)) rails.Add(p.RailIndex);
				}
				bool any = false;
				foreach (int rail in rails)
				{
					int n = st.GetStopIndex(train, rail);
					if (n < 0) continue;
					double stop = st.Stops[n].TrackPosition;
					for (int side = 0; side < 2; side++)
					{
						if (side == 0 ? !st.OpenLeftDoors : !st.OpenRightDoors) continue;
						Monitor m = null;
						try
						{
							m = Make(i, side, stop, rail, length, halfWidth, eye, folder);
						}
						catch (Exception ex)
						{
							Log("platform monitors: none at " + st.Name + ": " + ex.Message); // (a full disk, a file in use: DESIGN §17.44)
						}
						if (m == null) continue;
						Monitors.Add(m);
						any = true;
					}
				}
				if (any) Stations++;
			}
			Log(string.Format(CultureInfo.InvariantCulture, "platform monitors: {0} pair(s) at {1} station(s), {2} camera(s) ({3}x{4}, one redrawn every {5} frames, live within {6:0} m){7}.",
				Monitors.Count, Stations, Monitors.Count * 2, PictureWidth, PictureHeight, RenderEvery, LiveReach, TurnedOff > 0 ? "; " + TurnedOff + " station(s) turned off by the route's VR file" : ""));
		}

		private static TrackFollower At(int rail, double position)
		{
			TrackFollower f = new TrackFollower(Program.CurrentHost) { TrackIndex = rail, TrackPosition = position };
			f.UpdateAbsolute(position, true, false);
			return f;
		}

		private static Monitor Make(int station, int side, double stop, int rail, double length, double halfWidth, double eye, string folder)
		{
			double s = side == 0 ? -1.0 : 1.0; // the track's side vector points right
			TrackFollower f = At(rail, stop + Ahead);
			Vector3 dir = f.WorldDirection, up = f.WorldUp, right = f.WorldSide;
			Monitor m = new Monitor { Station = station, Side = side, Rail = rail, TrackPosition = stop + Ahead };
			// over the platform edge, the screens' middle a little above the cab's eye, facing back down the track to the
			// cab and turned in towards the track (the cab is beside them), tipped down a little
			m.Position = f.WorldPosition + right * (s * (halfWidth + OutFromSide)) + up * (eye + 0.45); // (centreUp)
			// turned in towards the track's middle (the cab is beside them, on the track): whichever way the turn goes in
			// this world, the one that brings the facing over to the middle
			double a = 22.0 * Math.PI / 180.0;
			Vector3 middle = right * -s;
			if (Vector3.Dot(Turn(-dir, up, a), middle) < 0.0) a = -a;
			Vector3 facing = Turn(-dir, up, a);
			// as you look at them from the cab (along the track), their right is the track's right
			Vector3 screenRight = Turn(right, up, a);
			// upright: they stand on a post on the platform, only a little above the cab's eye
			Vector3 screenUp = up;
			m.Facing = facing; m.Right = screenRight; m.Up = screenUp;
			double centreUp = eye + 0.45;

			// the cameras: on the platform side, over the platform, looking back along the train's side at door height;
			// the first beside the cab end, the second half way down the train
			for (int k = 0; k < 2; k++)
			{
				double from = stop - 1.0 - k * 0.5 * length;
				TrackFollower cf = At(rail, from);
				TrackFollower tf = At(rail, from - 0.30 * length);
				Vector3 pos = cf.WorldPosition + cf.WorldSide * (s * (halfWidth + 1.4)) + cf.WorldUp * (eye + 1.0);
				Vector3 target = tf.WorldPosition + tf.WorldSide * (s * halfWidth) + tf.WorldUp * (eye - 0.7);
				Vector3 d = Vector3.Normalize(target - pos);
				Vector3 u = cf.WorldUp - d * Vector3.Dot(cf.WorldUp, d);
				Camera c = new Camera { Position = pos, Direction = d, Up = Vector3.Normalize(u) };
				m.Cameras.Add(c);
			}

			string name = "platform-monitor-" + station.ToString(CultureInfo.InvariantCulture) + (side == 0 ? "l" : "r") + (rail == 0 ? "" : "-r" + rail.ToString(CultureInfo.InvariantCulture));
			string csv = Path.Combine(folder, name + ".csv");
			StringBuilder sb = new StringBuilder();
			sb.Append("; OpenBVE VR: a pair of platform CCTV monitors (VrPlatformMonitor). x right as you face the screens, y up, z out of them.\n");
			for (int k = 0; k < 2; k++)
			{
				string picture = name + "-" + k.ToString(CultureInfo.InvariantCulture) + ".png";
				WritePlaceholder(Path.Combine(folder, picture));
				double cx = (k == 0 ? -1.0 : 1.0) * 0.5 * (ScreenW + ScreenGap);
				// the housing: a box behind the screen, a bezel round it and a hood over it
				Box(sb, cx, 0.0, -0.10, ScreenW + 0.06, ScreenH + 0.06, 0.20, 34, 35, 38);
				Box(sb, cx, ScreenH * 0.5 + 0.035, 0.02, ScreenW + 0.08, 0.012, 0.14, 26, 27, 30);
				// the screen, lit from within; the picture's rows run bottom to top (an OpenGL picture)
				double x0 = cx - 0.5 * ScreenW, x1 = cx + 0.5 * ScreenW, y0 = -0.5 * ScreenH, y1 = 0.5 * ScreenH, z = 0.0015;
				sb.Append("CreateMeshBuilder\n");
				sb.AppendFormat(CultureInfo.InvariantCulture, "AddVertex,{0:0.####},{1:0.####},{2},0,0,1\nAddVertex,{3:0.####},{1:0.####},{2},0,0,1\nAddVertex,{3:0.####},{4:0.####},{2},0,0,1\nAddVertex,{0:0.####},{4:0.####},{2},0,0,1\n", x0, y0, z, x1, y1);
				sb.Append("AddFace2,0,1,2,3\n");
				sb.Append("SetColor,255,255,255\nSetEmissiveColor,255,255,255\n");
				sb.Append("LoadTexture,").Append(picture).Append('\n');
				sb.Append("SetTextureCoordinates,0,0,0\nSetTextureCoordinates,1,1,0\nSetTextureCoordinates,2,1,1\nSetTextureCoordinates,3,0,1\n");
			}
			// the stand: a bar behind the two, a post down to the platform (level with the car's floor) and its foot
			double floor = -(centreUp - PlatformHeight);
			Box(sb, 0.0, 0.0, -0.22, 2.0 * ScreenW + ScreenGap + 0.1, 0.06, 0.04, 40, 41, 44);
			Box(sb, 0.0, 0.5 * (floor - 0.5 * ScreenH), -0.22, 0.07, -floor - 0.5 * ScreenH, 0.07, 52, 54, 58);
			Box(sb, 0.0, floor + 0.01, -0.22, 0.36, 0.02, 0.36, 52, 54, 58);
			File.WriteAllText(csv, sb.ToString(), Encoding.UTF8);
			if (!Program.CurrentHost.LoadObject(csv, Encoding.UTF8, out UnifiedObject loaded) || !(loaded is StaticObject obj))
			{
				Log("platform monitors: couldn't load " + csv + ".");
				return null;
			}
			// the screens' textures: found by file name, then their OpenGL texture becomes the camera's picture
			if (obj.Mesh?.Materials != null)
			{
				foreach (var mat in obj.Mesh.Materials)
				{
					Texture t = mat.DaytimeTexture;
					if (t?.Origin is PathOrigin po)
					{
						string file = Path.GetFileName(po.Path);
						for (int k = 0; k < 2; k++)
						{
							if (string.Equals(file, name + "-" + k.ToString(CultureInfo.InvariantCulture) + ".png", StringComparison.OrdinalIgnoreCase)) m.Cameras[k].Screen = t;
						}
					}
				}
			}
			foreach (Camera c in m.Cameras)
			{
				MakeTarget(c);
			}
			m.State = new ObjectState(obj) { Translation = Place(m.Position, m.Right, m.Up, m.Facing) };
			VAOExtensions.CreateOrUpdateVAO(obj.Mesh, false, Program.Renderer.DefaultShader.VertexLayout, Program.Renderer);
			return m;
		}

		/// <summary>A camera's two pictures (one drawn while the other shows) and its depth.</summary>
		private static void MakeTarget(Camera c)
		{
			GL.GenTextures(2, c.Pictures);
			for (int i = 0; i < 2; i++)
			{
				GL.BindTexture(TextureTarget.Texture2D, c.Pictures[i]);
				GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, PictureWidth, PictureHeight, 0, PixelFormat.Bgra, PixelType.UnsignedByte, IntPtr.Zero);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
				GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
			}
			GL.BindTexture(TextureTarget.Texture2D, 0);
			c.Depth = GL.GenRenderbuffer();
			GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, c.Depth);
			GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.DepthComponent32f, PictureWidth, PictureHeight);
			GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);
			c.Fbo = GL.GenFramebuffer();
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, c.Fbo);
			GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, c.Depth);
			// both pictures start dark grey: a monitor with nothing on it yet
			for (int i = 0; i < 2; i++)
			{
				GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, c.Pictures[i], 0);
				GL.Viewport(0, 0, PictureWidth, PictureHeight);
				GL.ClearColor(0.06f, 0.07f, 0.08f, 1.0f);
				GL.Clear(ClearBufferMask.ColorBufferBit);
			}
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, FrameBufferObject.DefaultFramebuffer);
			Show(c);
		}

		/// <summary>Points the screen's texture at the camera's finished picture.</summary>
		private static void Show(Camera c)
		{
			if (c.Screen?.OpenGlTextures == null) return;
			foreach (OpenGlTexture t in c.Screen.OpenGlTextures)
			{
				t.Name = c.Pictures[c.Shown];
				t.Valid = true;
			}
			c.Screen.LastAccess = Environment.TickCount; // never unloaded as unused
		}

		/// <summary>Once a frame, before the eyes are drawn (renderer state as for an eye): the monitors near you shown, and one
		/// camera redrawn now and then. head: where you are.</summary>
		internal static void Update(NewRenderer r, Vector3 head, Vector3 look, double dt)
		{
			if (Monitors.Count == 0) return;
			if (FakeHead != null) { head = FakeHead.Value; look = FakeLook ?? look; }
			// shown within reach (an object of the world, drawn by the scenery pass)
			List<Camera> live = null;
			int rail = TrackRail(TrainManager.PlayerTrain);
			foreach (Monitor m in Monitors)
			{
				double d = (m.Position - head).Norm();
				bool show = Enabled && d < ShowReach && m.Rail == rail;
				if (show != m.Shown)
				{
					if (show) r.VisibleObjects.ShowObject(m.State, ObjectType.Dynamic);
					else r.VisibleObjects.HideObject(m.State);
					m.Shown = show;
				}
				if (d < LiveReach && m.Rail == rail && Live(m, head, look))
				{
					if (live == null) live = new List<Camera>();
					live.AddRange(m.Cameras);
				}
				foreach (Camera c in m.Cameras)
				{
					if (c.Screen != null) c.Screen.LastAccess = Environment.TickCount;
				}
			}
			if (!Enabled) return; // turned off on the settings page: no pictures, no look logged
			Procedure(head, look, dt);
			statsTime += dt;
			if (statsTime >= 10.0)
			{
				if (statsRenders > 0)
				{
					Log(string.Format(CultureInfo.InvariantCulture, "platform monitors: {0} picture(s) in {1:0} s, {2:0.00} ms each on the CPU.", statsRenders, statsTime, renderClock.Elapsed.TotalMilliseconds / statsRenders));
				}
				statsTime = 0.0;
				statsRenders = 0;
				renderClock.Reset();
			}
			if (live == null || VrPhoto.Drew) return; // (one extra picture a frame: the camera in your hand has had it)
			frame++;
			if (frame % Math.Max(1, RenderEvery) != 0) return;
			next = (next + 1) % live.Count;
			Render(r, live[next]);
		}

		/// <summary>A monitor whose pictures are worth redrawing: the train slow (or stopped) and the monitor in front of you.</summary>
		private static bool Live(Monitor m, Vector3 head, Vector3 look)
		{
			TrainBase train = TrainManager.PlayerTrain;
			if (FakeHead == null && train != null && Math.Abs(train.CurrentSpeed) > LiveSpeed) return false;
			Vector3 to = m.Position - head;
			double d = to.Norm();
			if (d < 0.5 || look.NormSquared() < 1e-6) return true;
			return Vector3.Dot(to / d, Vector3.Normalize(look)) > Math.Cos(LiveCone);
		}

		/// <summary>True while monitors are live near you: the whole train is drawn then (the cameras see all of it).</summary>
		internal static bool WholeTrain(Vector3 head)
		{
			if (!Enabled) return false; // (turned off, they still cost the frame rate at every station: DESIGN §17.44)
			TrainBase train = TrainManager.PlayerTrain;
			if (FakeHead == null && train != null && Math.Abs(train.CurrentSpeed) > LiveSpeed) return false; // no pictures are drawn then
			int rail = TrackRail(train);
			foreach (Monitor m in Monitors)
			{
				if (m.Rail == rail && (m.Position - head).Norm() < LiveReach) return true;
			}
			return false;
		}

		/// <summary>The game's side vector (right) for a view along dir with up up.</summary>
		internal static Vector3 SideOf(Vector3 dir, Vector3 up)
		{
			if (sideSign == 0)
			{
				var cam = Program.Renderer.Camera;
				sideSign = Vector3.Dot(Vector3.Cross(cam.AbsoluteDirection, cam.AbsoluteUp), cam.AbsoluteSide) >= 0.0 ? 1 : -1;
			}
			return Vector3.Normalize(Vector3.Cross(dir, up)) * sideSign;
		}

		/// <summary>Draws a camera's view into its spare picture, then shows that.</summary>
		internal static void Render(NewRenderer r, Camera c)
		{
			int back = 1 - c.Shown;
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, c.Fbo);
			GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, c.Pictures[back], 0);
			renderClock.Start();
			Draw(r, c.Fbo, PictureWidth, PictureHeight, CameraFov, c.Position, c.Direction, c.Up);
			renderClock.Stop();
			statsRenders++;
			Rendered++;
			c.Renders++;
			GL.BindTexture(TextureTarget.Texture2D, c.Pictures[back]);
			GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
			GL.BindTexture(TextureTarget.Texture2D, 0);
			c.Shown = back;
			Show(c);
		}

		/// <summary>The game's view from somewhere else, drawn into a framebuffer of this size the way a headset eye is: for these
		/// cameras, and the one in your hand (VrPhoto). fov: how high it sees (radians). Everything is as it was afterwards.</summary>
		internal static void Draw(NewRenderer r, int fbo, int w, int h, double fov, Vector3 from, Vector3 ahead, Vector3 upright)
		{
			LibRender2.Cameras.CameraProperties cam = r.Camera;
			Vector3 pos = cam.AbsolutePosition, dir = cam.AbsoluteDirection, up = cam.AbsoluteUp, side = cam.AbsoluteSide;
			Vector3 s = SideOf(ahead, upright);
			int width = r.Screen.Width, height = r.Screen.Height;
			double aspect = r.Screen.AspectRatio, vAngle = cam.VerticalViewingAngle, hAngle = cam.HorizontalViewingAngle;
			double tl = r.VrTanLeft, tr = r.VrTanRight, tu = r.VrTanUp, td = r.VrTanDown;
			double cl = r.VrCullLeft, cr = r.VrCullRight, cu = r.VrCullUp, cd = r.VrCullDown;
			bool cullSet = r.VrCullSet, eyeActive = r.VrEyeActive, reuse = r.VrReuseFaceLists, reversed = r.ReversedDepth, oneSpace = r.VrOneSpace;
			string[] stats = r.VrStatsLines;
			string notice = r.VrNoticeText;
			int fb = FrameBufferObject.DefaultFramebuffer;
			try
			{
				GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
				FrameBufferObject.DefaultFramebuffer = fbo;
				r.Screen.Width = w;
				r.Screen.Height = h;
				double tv = Math.Tan(0.5 * fov), th = tv * w / h;
				r.VrTanLeft = -th; r.VrTanRight = th; r.VrTanUp = tv; r.VrTanDown = -tv;
				cam.VerticalViewingAngle = fov;
				r.VrCullSet = false;
				r.VrEyeActive = true;
				r.VrReuseFaceLists = false;
				r.VrStatsLines = null;
				r.VrNoticeText = null;
				r.VrOneSpace = true;
				if (!reversed) GL.ClipControl(ClipOrigin.LowerLeft, ClipDepthMode.ZeroToOne);
				r.ReversedDepth = true;
				cam.SetEyePose(from, ahead, upright, s);
				LibRender2.Textures.TextureManager.VrHoldMoving = true;
				r.RenderScene(0.0, 0.0);
				// see-through things (lamp light cones, glass) leave the picture partly transparent, and the screen would
				// then show its dark housing through them: the picture is made opaque
				GL.ColorMask(false, false, false, true);
				GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
				GL.Clear(ClearBufferMask.ColorBufferBit);
				GL.ColorMask(true, true, true, true);
			}
			finally
			{
				LibRender2.Textures.TextureManager.VrHoldMoving = false;
				if (!reversed) GL.ClipControl(ClipOrigin.LowerLeft, ClipDepthMode.NegativeOneToOne);
				r.ReversedDepth = reversed;
				r.VrOneSpace = oneSpace;
				r.VrCullSet = cullSet;
				r.VrEyeActive = eyeActive;
				r.VrReuseFaceLists = reuse;
				r.VrStatsLines = stats;
				r.VrNoticeText = notice;
				r.VrTanLeft = tl; r.VrTanRight = tr; r.VrTanUp = tu; r.VrTanDown = td;
				// (the picture's narrow view was left behind in these: everything at the sides of the eyes blinked, DESIGN §17.44)
				r.VrCullLeft = cl; r.VrCullRight = cr; r.VrCullUp = cu; r.VrCullDown = cd;
				FrameBufferObject.DefaultFramebuffer = fb;
				GL.BindFramebuffer(FramebufferTarget.Framebuffer, fb);
				r.Screen.Width = width;
				r.Screen.Height = height;
				r.Screen.AspectRatio = aspect;
				cam.VerticalViewingAngle = vAngle;
				cam.HorizontalViewingAngle = hAngle;
				cam.SetEyePose(pos, dir, up, side);
				r.ResetOpenGlState();
			}
		}

		/// <summary>The station's monitors you're looking at, or out of the window back along the platform.</summary>
		private static void Procedure(Vector3 head, Vector3 look, double dt)
		{
			TrainBase train = TrainManager.PlayerTrain;
			if (train == null) return;
			bool stopped = train.Station >= 0 && Math.Abs(train.CurrentSpeed) < (atStop ? 2.0 : 0.3) / 3.6;
			if (stopped && (!atStop || train.Station != stopAt || train.VrJumps != jumps)) // (or jumped, standing still before and after)
			{
				stopAt = train.Station;
				jumps = train.VrJumps;
				Seen = false;
				closeLogged = false;
				looking = 0.0;
				StopStation = At(train.Station).Count > 0 ? train.Station : -1;
			}
			if (!stopped)
			{
				StopStation = -1;
			}
			atStop = stopped;
			if (StopStation < 0 || Seen || look.NormSquared() < 1e-6) return;
			look = Vector3.Normalize(look);
			bool now = false;
			string how = "";
			foreach (Monitor m in At(StopStation))
			{
				Vector3 to = m.Position - head;
				double d = to.Norm();
				if (d < LookReach && d > 0.1 && Math.Acos(Math.Max(-1.0, Math.Min(1.0, Vector3.Dot(to / d, look)))) < LookCone)
				{
					now = true;
					how = string.Format(CultureInfo.InvariantCulture, "the platform monitors are looked at ({0:0.0} m away).", d);
				}
				else
				{
					// leaning out of the cab window on that side, looking back along the train
					TrackFollower f = At(TrackRail(train), m.TrackPosition);
					double outward = Vector3.Dot(head - f.WorldPosition, f.WorldSide) * (m.Side == 0 ? -1.0 : 1.0);
					var car = train.Cars[0];
					double half = 0.5 * (car.Width > 0.5 ? car.Width : 2.7);
					if (outward > half - 0.05 && Vector3.Dot(look, -f.WorldDirection) > 0.85)
					{
						now = true;
						how = "the platform is looked at out of the cab window, back along the train.";
					}
				}
			}
			looking = now ? looking + dt : 0.0;
			if (looking >= LookTime)
			{
				Seen = true;
				Looked++;
				Log(how);
			}
		}

		private static int TrackRail(TrainBase train) => train?.Cars == null || train.Cars.Length == 0 ? 0 : train.Cars[0].FrontAxle.Follower.TrackIndex;

		/// <summary>A CLOSE was pressed (VrDoorPanel): logged once a stop if the platform hasn't been looked at.</summary>
		internal static void OnClose()
		{
			if (!Enabled || StopStation < 0 || Seen || closeLogged) return;
			closeLogged = true;
			Missed++;
			Log("the doors were closed without a look at the platform monitors.");
		}

		/// <summary>The monitors of a station, for the track the train is on.</summary>
		internal static List<Monitor> At(int station)
		{
			int rail = TrackRail(TrainManager.PlayerTrain);
			return Monitors.FindAll(m => m.Station == station && m.Rail == rail);
		}

		/// <summary>A camera's shown picture: its pixels (BGRA, bottom row first; self-test).</summary>
		internal static byte[] Pixels(Camera c)
		{
			byte[] p = new byte[PictureWidth * PictureHeight * 4];
			GL.BindTexture(TextureTarget.Texture2D, c.Pictures[c.Shown]);
			GL.GetTexImage(TextureTarget.Texture2D, 0, PixelFormat.Bgra, PixelType.UnsignedByte, p);
			GL.BindTexture(TextureTarget.Texture2D, 0);
			return p;
		}

		// ---- helpers ----

		private static void WritePlaceholder(string file)
		{
			if (File.Exists(file)) return;
			using (var b = new System.Drawing.Bitmap(4, 4))
			{
				using (var g = System.Drawing.Graphics.FromImage(b)) g.Clear(System.Drawing.Color.FromArgb(16, 18, 20));
				b.Save(file, System.Drawing.Imaging.ImageFormat.Png);
			}
		}

		/// <summary>A box centred at x, y, z, w wide, h high and d deep, in one colour.</summary>
		private static void Box(StringBuilder sb, double x, double y, double z, double w, double h, double d, int r, int g, int b)
		{
			sb.AppendFormat(CultureInfo.InvariantCulture, "CreateMeshBuilder\nCube,{0:0.####},{1:0.####},{2:0.####}\nTranslate,{3:0.####},{4:0.####},{5:0.####}\nSetColor,{6},{7},{8}\n",
				0.5 * w, 0.5 * h, 0.5 * d, x, y, z, r, g, b);
		}

		private static Vector3 Turn(Vector3 v, Vector3 k, double a) =>
			v * Math.Cos(a) + Vector3.Cross(k, v) * Math.Sin(a) + k * (Vector3.Dot(k, v) * (1.0 - Math.Cos(a)));

		/// <summary>Model x, y, z to the given world axes, its origin to o (the objects' world has z mirrored, as VrKey.Place).</summary>
		private static Matrix4D Place(Vector3 o, Vector3 x, Vector3 y, Vector3 z) =>
			new Matrix4D(
				new Vector4(x.X, x.Y, -x.Z, 0),
				new Vector4(y.X, y.Y, -y.Z, 0),
				new Vector4(-z.X, -z.Y, z.Z, 0),
				new Vector4(o.X, o.Y, -o.Z, 1));

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: " + what);
	}
}
