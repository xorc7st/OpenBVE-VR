// OpenBVE VR: draws OpenBVE's scene once per eye into the headset, and mirrors the left eye to the window.
// Started with OpenBve.exe /vr=1. Without a headset (or if anything fails) the game carries on as normal.
using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using LibRender2;
using LibRender2.Cameras;
using LibRender2.Viewports;
using OpenBveApi.Math;
using OpenBveVr;
using OpenTK.Graphics.OpenGL;
using Vector3 = OpenBveApi.Math.Vector3;
using VSyncMode = OpenTK.VSyncMode;

namespace OpenBve.Graphics
{
	internal static class VrRenderer
	{
		/// <summary>Set by /vr=1 on the command line.</summary>
		internal static bool Requested;
		/// <summary>MSAA samples per eye, from /vrmsaa= (default 4, 0 = off).</summary>
		internal static int RequestedMsaa = 4;
		/// <summary>How the eyes reach the runtime (vr.cfg graphics=): auto (OpenGL when the runtime takes it, else
		/// Direct3D 11), opengl or d3d11 (DESIGN §17.23).</summary>
		internal static string Graphics = "auto";
		/// <summary>/vrgraphics= on the command line: overrides vr.cfg for this run.</summary>
		internal static string GraphicsOverride;
		/// <summary>Show frame times in the headset, from /vrstats= (default on).</summary>
		internal static bool ShowStats = true;
		/// <summary>Refresh the desktop window every Nth headset frame, from /vrmirror= (default 3, i.e. 24 fps; 0 = never).</summary>
		internal static int MirrorEvery = 3;
		/// <summary>Scenery wholly farther than this (metres) isn't drawn in the headset (vr.cfg farScenery=; 0: the game's
		/// viewing distance).</summary>
		internal static double FarScenery = 350.0;
		private static int mirrorCounter;
		private static double overlayTime;

		private static VrSession session;
		private static bool startTried;
		private static bool wasRunning;
		private static bool mirror = true;
		private static bool menuWasDown;

		/// <summary>True while the headset is driving the camera.</summary>
		internal static bool HeadTracked => session != null && session.IsRunning;

		// Head position and turn that count as "sitting in the driver's seat".
		private static bool haveReference;
		private static double refX, refY, refZ, refYaw;

		// Frame statistics
		private static readonly Stopwatch cpuTimer = new Stopwatch();
		private static readonly Stopwatch statsClock = Stopwatch.StartNew();
		private static double screenWindowStart, logWindowStart;
		private static Stats screenStats, logStats;

		private struct Stats
		{
			internal int Frames, Missed, DrawCalls;
			internal double CpuSum, CpuMax, GpuSum, GpuMax, IntervalMax;
			internal void Add(double cpu, double gpu, double interval, double period, int drawCalls)
			{
				Frames++;
				CpuSum += cpu; CpuMax = Math.Max(CpuMax, cpu);
				if (gpu >= 0) { GpuSum += gpu; GpuMax = Math.Max(GpuMax, gpu); }
				IntervalMax = Math.Max(IntervalMax, interval);
				if (period > 0 && interval > period * 1.5) Missed++;
				DrawCalls = drawCalls;
			}
		}

		private static void Log(string message)
		{
			Program.FileSystem.AppendToLogFile(message);
		}

		// Slow-frame breakdown: one record per trip round the game loop (render start to next render start).
		private static readonly Stopwatch loopClock = Stopwatch.StartNew();
		private static long frameStart;
		// Parts of one loop, in ms: simulation (OnUpdateFrame), game work before the eyes (animated objects, camera,
		// train objects), waiting for the headset, each eye, mirror + swap, sounds, game work after (input, logs), other.
		// "before eyes" leaves out the two biggest pieces of it, shown on their own: the route's animated objects and the
		// train's objects.
		private const int PartSimulation = 0, PartBefore = 1, PartWait = 2, PartEye0 = 3, PartEye1 = 4, PartMirror = 5, PartSound = 6, PartAfter = 7, PartWorld = 8, PartTrain = 9, PartCount = 10;
		private static readonly string[] partNames = { "simulation", "before eyes", "wait for headset", "left eye", "right eye", "mirror+swap", "sounds", "after (input, logs)", "route objects", "train objects" };
		private static readonly double[] frameParts = new double[PartCount];
		private static readonly double[] windowParts = new double[PartCount];
		private static double windowOther;
		private static int windowLoops;
		private static long frameUploadMs;
		private static readonly int[] frameGc = new int[3];
		private static int slowLogged, slowNotLogged;
		private static GCLatencyMode previousLatencyMode;

		/// <summary>A timestamp for measuring parts of the frame.</summary>
		internal static long Ticks => loopClock.ElapsedTicks;

		private static double MsSince(long ticks) => (loopClock.ElapsedTicks - ticks) * 1000.0 / Stopwatch.Frequency;

		/// <summary>Adds the simulation update time (OnUpdateFrame) to the current loop's breakdown.</summary>
		internal static void AddUpdateTime(long start)
		{
			if (wasRunning) frameParts[PartSimulation] += MsSince(start);
		}

		/// <summary>Adds the route's animated objects' update (before the eyes) to the current loop's breakdown.</summary>
		internal static void AddWorldTime(long start)
		{
			if (wasRunning) frameParts[PartWorld] += MsSince(start);
		}

		/// <summary>Adds the train objects' update (before the eyes) to the current loop's breakdown.</summary>
		internal static void AddTrainTime(long start)
		{
			if (wasRunning) frameParts[PartTrain] += MsSince(start);
		}

		/// <summary>Adds Sounds.Update time to the current loop's breakdown.</summary>
		internal static void AddSoundTime(long start)
		{
			if (wasRunning) frameParts[PartSound] += MsSince(start);
		}

		/// <summary>Adds the time from after the eyes to the end of OnRenderFrame (sounds counted separately).</summary>
		internal static void AddAfterTime(long start)
		{
			if (wasRunning) frameParts[PartAfter] += MsSince(start) - frameParts[PartSound];
		}

		/// <summary>Call at the top of OnRenderFrame: closes the previous loop's record, logs it if slow, opens a new one.</summary>
		internal static void BeginLoop()
		{
			if (session == null || !wasRunning)
			{
				frameStart = 0;
				return;
			}
			long now = loopClock.ElapsedTicks;
			if (frameStart != 0)
			{
				double total = (now - frameStart) * 1000.0 / Stopwatch.Frequency;
				double other = total;
				for (int i = 0; i < PartCount; i++)
				{
					other -= frameParts[i];
					windowParts[i] += frameParts[i];
				}
				windowOther += other;
				windowLoops++;
				double period = session.DisplayPeriodMs;
				if (period > 0 && total > period * 1.5)
				{
					if (slowLogged < 20)
					{
						slowLogged++;
						System.Text.StringBuilder b = new System.Text.StringBuilder();
						b.AppendFormat(CultureInfo.InvariantCulture, "VR slow frame {0:0.0} ms:", total);
						for (int i = 0; i < PartCount; i++)
						{
							b.AppendFormat(CultureInfo.InvariantCulture, " {0} {1:0.0},", partNames[i], frameParts[i]);
						}
						b.AppendFormat(CultureInfo.InvariantCulture, " other {0:0.0} | texture loading {1} ms | GC gen0/1/2 +{2}/+{3}/+{4}",
							other, LibRender2.Textures.TextureManager.UploadMs - frameUploadMs,
							GC.CollectionCount(0) - frameGc[0], GC.CollectionCount(1) - frameGc[1], GC.CollectionCount(2) - frameGc[2]);
						Log(b.ToString());
					}
					else
					{
						slowNotLogged++;
					}
				}
			}
			frameStart = now;
			Array.Clear(frameParts, 0, PartCount);
			frameUploadMs = LibRender2.Textures.TextureManager.UploadMs;
			for (int i = 0; i < 3; i++)
			{
				frameGc[i] = GC.CollectionCount(i);
			}
		}

		/// <summary>The average loop, part by part, over the stats window.</summary>
		private static string WindowBreakdown()
		{
			if (windowLoops == 0)
			{
				return "";
			}
			System.Text.StringBuilder b = new System.Text.StringBuilder("VR average loop (ms):");
			for (int i = 0; i < PartCount; i++)
			{
				b.AppendFormat(CultureInfo.InvariantCulture, " {0} {1:0.00},", partNames[i], windowParts[i] / windowLoops);
			}
			b.AppendFormat(CultureInfo.InvariantCulture, " other {0:0.00}", windowOther / windowLoops);
			Array.Clear(windowParts, 0, PartCount);
			windowOther = 0;
			windowLoops = 0;
			return b.ToString();
		}

		/// <summary>Draws one frame in the headset, if VR is on and the headset is ready.</summary>
		/// <returns>False when the caller should draw the normal desktop frame instead.</returns>
		internal static bool TryRenderFrame(double timeElapsed, double realTimeElapsed)
		{
			// The train's bodies show with the cab only while the headset draws the cab view (set again below).
			global::TrainManager.Car.CarBase.VrTrainVisible = false;
			if (!Requested)
			{
				return false;
			}
			if (!startTried)
			{
				startTried = true;
				Start();
			}
			if (session == null)
			{
				return false;
			}
			if (VrMenu.Used)
			{
				VrMenu.Finished(); // the game's own frames from here
			}
			session.PollEvents();
			if (session.Ended)
			{
				Stop("the headset ended the VR session");
				return false;
			}
			if (session.IsRunning != wasRunning)
			{
				OnRunningChanged(session.IsRunning);
			}
			if (!session.IsRunning)
			{
				return false;
			}
			if (frameStart != 0)
			{
				frameParts[PartBefore] = MsSince(frameStart) - frameParts[PartWorld] - frameParts[PartTrain];
			}
			bool shouldRender = session.BeginFrame();
			frameParts[PartWait] = session.WaitMs;
			if (!shouldRender)
			{
				// The headset is not showing us right now (menu open, headset off): submit nothing.
				session.EndFrame(false);
				return false;
			}

			cpuTimer.Restart();
			NewRenderer renderer = Program.Renderer;
			CameraProperties camera = renderer.Camera;
			PlainCabView(camera);
			Vector3 headPosition = camera.AbsolutePosition;
			Vector3 headDirection = camera.AbsoluteDirection;
			Vector3 headUp = camera.AbsoluteUp;
			Vector3 headSide = camera.AbsoluteSide;
			int windowWidth = renderer.Screen.Width, windowHeight = renderer.Screen.Height;
			double windowAspect = renderer.Screen.AspectRatio;
			double verticalAngle = camera.VerticalViewingAngle, horizontalAngle = camera.HorizontalViewingAngle;

			if (session.RecenterRequested || !haveReference)
			{
				Recenter();
				session.RecenterRequested = false;
			}

			// Hands: posed once per frame from the controllers, drawn in each eye by the cab pass.
			frameBasePosition = headPosition;
			frameBaseDirection = headDirection;
			frameBaseUp = headUp;
			frameBaseSide = headSide;
			// The left controller's menu button: the pause panel (DESIGN §17.31). While it's up the game is paused, and the
			// hands don't work the cab: they point at the panel.
			bool menuDown = session.Input != null && session.Input.Ready && session.Input.Hand(0).Menu;
			if (menuDown && !menuWasDown)
			{
				if (VrMenu.InGameOpen) VrMenu.CloseInGame();
				else VrMenu.OpenInGame(session);
			}
			menuWasDown = menuDown;
			VrMenu.InGameUpdate();
			bool panelUp = VrMenu.InGameOpen;
			VrComfort.Moving = false;
			if (!panelUp)
			{
			VrCabHandle.Update(session.Input, gripToWorld, PlayerScale, InCab(), realTimeElapsed);
			VrHands.Update(session.Input, realTimeElapsed, gripToWorld, headUp, headDirection, PlayerScale);
			VrCabTouch.Update(session.Input, PlayerScale, InCab(), realTimeElapsed);
			VrCabButtons.Update(session.Input, InCab(), realTimeElapsed);
			// Cab side windows pulled down by hand, and pointing at the conductor's board (step 10b).
			VrWindow.Update(session.Input, gripToWorld);
			VrCord.Update(session.Input, gripToWorld, realTimeElapsed); // pull cords (step 12)
			HeadInWorld(out Vector3 eyeNow, out _, out _);
			VrZebra.Update(session.Input, eyeNow, realTimeElapsed);
			// the yellow reach board, and the route's punch boxes pressed by a fingertip or the board (DESIGN §17.33)
			VrReachBoard.Update(session.Input, gripToWorld, realTimeElapsed);
			VrRouteButtons.Update(session.Input, eyeNow, realTimeElapsed);
			VrAiConductor.Update(TrainManager.PlayerTrain, realTimeElapsed); // driver + AI conductor: the doors and the ready signal
			if (VrConductor.Active)
			{
				// Conductor mode (step 10b): the key on the belt or in the lock, the buzzer signals, and the view to the post
				// when asked (at the start, and the left stick click held).
				HeadInWorld(out Vector3 keyHead, out Vector3 keyRight, out Vector3 keyBack);
				VrKey.Update(session.Input, gripToWorld, keyHead, keyRight, keyBack, headUp, PlayerScale);
				if (VrConductor.Update(TrainManager.PlayerTrain, camera, PlayerScale, InCab(), realTimeElapsed))
				{
					haveReference = false;
				}
			}
			else if (VrDoorPanel.KeyedForDriver)
			{
				// The driver's door key (§17.17): on the belt, or in the door panel's keyhole.
				HeadInWorld(out Vector3 keyHead, out Vector3 keyRight, out Vector3 keyBack);
				VrKey.Update(session.Input, gripToWorld, keyHead, keyRight, keyBack, headUp, PlayerScale);
			}
			VrHands.Shift(0, VrCabButtons.HandStop[0] + VrRouteButtons.HandStop[0]);
			VrHands.Shift(1, VrCabButtons.HandStop[1] + VrRouteButtons.HandStop[1]);
			HandleControllerCamera(realTimeElapsed);
			}
			VrComfort.Update(realTimeElapsed);

			// The desktop window only needs a picture now and then; refreshing it every frame costs headset time.
			mirrorCounter++;
			bool mirrorThisFrame = MirrorEvery > 0 && mirrorCounter % MirrorEvery == 0;
			overlayTime += realTimeElapsed;

			int drawCalls = 0;
			session.BeginGpuTimer();
			// One space (D17): every car's body (with its interior) shows with the cab, and the two share one depth buffer,
			// reversed and floating-point, so the cab's 2.5 cm near plane leaves the far scenery sharp.
			bool oneSpace = InCab();
			if (oneSpace && VrOneBody.Pending != null && VrOneBody.Pending == TrainManager.PlayerTrain)
			{
				VrOneBody.PlaceAndApply(VrOneBody.Pending);
			}
			global::TrainManager.Car.CarBase.VrTrainVisible = oneSpace;
			global::TrainManager.Car.CarBase.VrOwnDoors = true; // each car's doors show its own state (half-train doors)
			NearCars(oneSpace, headPosition);
			// The view both eyes see, for leaving out what neither can (NewRenderer.VrCull): the left eye's view widened to
			// take in the right eye's, which on canted displays (Pimax) points a little outward (DESIGN §17.23).
			EyesCull(out renderer.VrCullLeft, out renderer.VrCullRight, out renderer.VrCullUp, out renderer.VrCullDown);
			renderer.VrCullSet = true;
			renderer.VrFar = FarScenery;
			GL.ClipControl(ClipOrigin.LowerLeft, ClipDepthMode.ZeroToOne);
			renderer.ReversedDepth = true;
			renderer.VrOneSpace = oneSpace;
			try
			{
				// the platform CCTV monitors (OPTO, DESIGN §17.28): one camera's picture now and then, before the eyes
				HeadInWorld(out Vector3 monitorHead, out _, out Vector3 monitorBack);
				VrPlatformMonitor.Update(renderer, monitorHead, -monitorBack, realTimeElapsed);
				for (int eye = 0; eye < 2; eye++)
				{
					long eyeStart = Ticks;
					FrameBufferObject.DefaultFramebuffer = session.BindEye(eye);
					renderer.Screen.Width = session.EyeWidth(eye);
					renderer.Screen.Height = session.EyeHeight(eye);
					session.GetEyeFov(eye, out renderer.VrTanLeft, out renderer.VrTanRight, out renderer.VrTanUp, out renderer.VrTanDown);
					camera.VerticalViewingAngle = Math.Atan(renderer.VrTanUp) - Math.Atan(renderer.VrTanDown);
					renderer.VrEyeActive = true;
					renderer.VrReuseFaceLists = eye == 1;
					PlaceEye(eye, camera, headPosition, headDirection, headUp, headSide);
					// Time moves on once per frame, not once per eye (particles, background fades).
					renderer.RenderScene(eye == 0 ? timeElapsed : 0.0, eye == 0 ? realTimeElapsed : 0.0);
					drawCalls += renderer.OpaqueDrawCalls + renderer.AlphaDrawCalls;
					if (VrComfort.Amount > 0.0)
					{
						GL.BindFramebuffer(FramebufferTarget.Framebuffer, FrameBufferObject.DefaultFramebuffer);
						GL.Viewport(0, 0, session.EyeWidth(eye), session.EyeHeight(eye));
						AheadInEye(eye, out double ax, out double ay, out double az);
						VrComfort.Draw(renderer.VrTanLeft, renderer.VrTanRight, renderer.VrTanUp, renderer.VrTanDown, ax, ay, az);
					}
					if (panelUp)
					{
						GL.BindFramebuffer(FramebufferTarget.Framebuffer, FrameBufferObject.DefaultFramebuffer);
						GL.Viewport(0, 0, session.EyeWidth(eye), session.EyeHeight(eye));
						VrMenu.DrawOverEye(eye);
					}
					renderer.VrEyeActive = false;
					FrameBufferObject.DefaultFramebuffer = 0;
					session.ReleaseEye(eye, eye == 0 && mirror && mirrorThisFrame ? windowWidth : 0, windowHeight);
					frameParts[eye == 0 ? PartEye0 : PartEye1] = MsSince(eyeStart);
				}
			}
			finally
			{
				GL.ClipControl(ClipOrigin.LowerLeft, ClipDepthMode.NegativeOneToOne);
				renderer.ReversedDepth = false;
				renderer.VrOneSpace = false;
				renderer.VrCullSet = false;
				renderer.ResetOpenGlState();
				renderer.VrEyeActive = false;
				renderer.VrReuseFaceLists = false;
				FrameBufferObject.DefaultFramebuffer = 0;
				camera.SetEyePose(headPosition, headDirection, headUp, headSide);
				renderer.Screen.Width = windowWidth;
				renderer.Screen.Height = windowHeight;
				renderer.Screen.AspectRatio = windowAspect;
				camera.VerticalViewingAngle = verticalAngle;
				camera.HorizontalViewingAngle = horizontalAngle;
			}
			session.EndGpuTimer();
			double cpuMs = cpuTimer.Elapsed.TotalMilliseconds;
			long mirrorStart = Ticks;
			session.EndFrame(true);

			// Desktop window: the left eye is already copied in; add the HUD and show it without waiting for the monitor.
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
			GL.Viewport(0, 0, windowWidth, windowHeight);
			if (mirrorThisFrame)
			{
				if (!mirror)
				{
					GL.ClearColor(0.1f, 0.1f, 0.1f, 1.0f);
					GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
				}
				// The HUD's message timers get all the time since the last mirror frame.
				renderer.RenderDesktopOverlays(overlayTime);
				overlayTime = 0.0;
				renderer.GameWindow.SwapBuffers();
			}
			frameParts[PartMirror] = MsSince(mirrorStart);

			UpdateStats(cpuMs, drawCalls);
			return true;
		}

		/// <summary>The start menu (VrMenu) starts the headset before anything loads; the game then goes on with the same
		/// session. Null if there's no headset.</summary>
		internal static VrSession StartForMenu()
		{
			if (!Requested) return null;
			if (!startTried)
			{
				startTried = true;
				Start();
			}
			return session;
		}

		private static void Start()
		{
			VrSession.GetCurrentContext(out IntPtr hdc, out IntPtr hglrc);
			if (!settingsLoaded)
			{
				LoadSettings();
			}
			string graphics = string.IsNullOrEmpty(GraphicsOverride) ? Graphics : GraphicsOverride;
			Log("VR: starting (MSAA " + RequestedMsaa + ", player size " + (PlayerScale * 100).ToString("0", CultureInfo.InvariantCulture) + "%, graphics " + graphics + ")");
			session = VrSession.Create(hdc, hglrc, RequestedMsaa, Log, graphics);
			if (session == null)
			{
				Log("VR: carrying on without the headset.");
				return;
			}
			// A window with anti-aliasing cannot take a straight copy of an eye, so the mirror is left off there.
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
			if (GL.GetInteger(GetPName.SampleBuffers) > 0)
			{
				mirror = false;
				Log("VR: the window uses anti-aliasing, so it will not mirror the headset. Set anti-aliasing to off in Options to see the mirror.");
			}
		}

		private static void OnRunningChanged(bool running)
		{
			wasRunning = running;
			NewRenderer renderer = Program.Renderer;
			if (running)
			{
				Log("VR: headset is showing the game.");
				// xrWaitFrame paces the game to the headset; the monitor must not hold it back.
				renderer.GameWindow.VSync = VSyncMode.Off;
				renderer.LookAllAround = true;
				haveReference = false;
				// Avoid long blocking garbage collections while in the headset (background GC still runs).
				previousLatencyMode = GCSettings.LatencyMode;
				GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
				frameStart = 0;
			}
			else
			{
				Log("VR: headset stopped; back to the desktop view.");
				renderer.GameWindow.VSync = Interface.CurrentOptions.VerticalSynchronization ? VSyncMode.On : VSyncMode.Off;
				renderer.LookAllAround = false;
				renderer.VrStatsLines = null;
				GCSettings.LatencyMode = previousLatencyMode;
				frameStart = 0;
				renderer.UpdateViewport(ViewportChangeMode.NoChange);
			}
			renderer.UpdateViewingDistances(Program.CurrentRoute.CurrentBackground.BackgroundImageDistance);
		}

		private static void Stop(string reason)
		{
			Log("VR: stopping, " + reason + ".");
			if (wasRunning)
			{
				OnRunningChanged(false);
			}
			VrHands.Dispose();
			session.Dispose();
			session = null;
		}

		/// <summary>Shuts VR down when the game closes. Call on the render thread.</summary>
		internal static void Shutdown()
		{
			if (session != null)
			{
				VrHands.Dispose();
				session.Dispose();
				session = null;
			}
		}

		/// <summary>Takes where the head is now as the driver's seat position, facing forward.</summary>
		private static void Recenter()
		{
			session.GetEyePose(0, out double lx, out double ly, out double lz, out double qx, out double qy, out double qz, out double qw);
			session.GetEyePose(1, out double rx, out double ry, out double rz, out _, out _, out _, out _);
			refX = 0.5 * (lx + rx);
			refY = 0.5 * (ly + ry);
			refZ = 0.5 * (lz + rz);
			Rotate(qx, qy, qz, qw, 0.0, 0.0, -1.0, out double fx, out _, out double fz);
			refYaw = Math.Atan2(-fx, -fz);
			if (VrWalk.Seated) refY -= VrComfort.SeatHeight / PlayerScale; // sit this much above the train's own eye point
			haveReference = true;
			StickTurn = 0.0;
			Log("VR: seat position set (head at " + (0.5 * (ly + ry)).ToString("0.00", CultureInfo.InvariantCulture) + " m in the play space).");
		}

		/// <summary>Seat height changed on the settings page: seated, the view moves with it straight away.</summary>
		internal static void SetSeatHeight(double metres)
		{
			if (VrWalk.Seated && haveReference) refY -= (metres - VrComfort.SeatHeight) / PlayerScale;
			VrComfort.SeatHeight = metres;
		}

		/// <summary>The head's straight ahead (between the two eyes' own) in one eye's frame.</summary>
		private static void AheadInEye(int eye, out double x, out double y, out double z)
		{
			double sx = 0, sy = 0, sz = 0;
			for (int e = 0; e < 2; e++)
			{
				session.GetEyePose(e, out _, out _, out _, out double qx, out double qy, out double qz, out double qw);
				Rotate(qx, qy, qz, qw, 0.0, 0.0, -1.0, out double fx, out double fy, out double fz);
				sx += fx; sy += fy; sz += fz;
			}
			double n = Math.Sqrt(sx * sx + sy * sy + sz * sz);
			session.GetEyePose(eye, out _, out _, out _, out double ex, out double ey, out double ez, out double ew);
			Rotate(-ex, -ey, -ez, ew, sx / n, sy / n, sz / n, out x, out y, out z);
		}

		/// <summary>Turns the view by `angle` radians (plus: to the right) about the head where it is now: the seat's turn
		/// (refYaw) moves on, and the seat position moves so the head stays where it is in the cab.</summary>
		internal static void TurnView(double angle)
		{
			if (session == null) return;
			session.GetEyePose(0, out double lx, out _, out double lz, out _, out _, out _, out _);
			session.GetEyePose(1, out double rx, out _, out double rz, out _, out _, out _, out _);
			double hx = 0.5 * (lx + rx), hz = 0.5 * (lz + rz);
			// the head from the seat, in the seat's own frame (as PlayPoseToWorld)
			double c = Math.Cos(refYaw), s = Math.Sin(refYaw);
			double dx = hx - refX, dz = hz - refZ;
			double ex = dx * c - dz * s, ez = dx * s + dz * c;
			// refYaw is the play space's yaw that counts as straight ahead (plus: to the left); turning the view right
			// means the same head direction now looks further right, so straight ahead moves left.
			refYaw += angle;
			c = Math.Cos(refYaw);
			s = Math.Sin(refYaw);
			refX = hx - (ex * c + ez * s);
			refZ = hz - (-ex * s + ez * c);
			StickTurn += angle;
			if (Math.Abs(angle) > 0.02) Log(string.Format(CultureInfo.InvariantCulture, "VR: view turned {0} {1:0} degrees (with the stick: {2:0} degrees in all).", angle > 0 ? "right" : "left", Math.Abs(angle) * 180 / Math.PI, StickTurn * 180 / Math.PI));
		}

		/// <summary>The field of view, as edge tangents in the left eye's frame, that holds both eyes' views: the right eye's
		/// four corner rays, turned into the left eye's frame, widen the left eye's own.</summary>
		private static void EyesCull(out double left, out double right, out double up, out double down)
		{
			session.GetEyeFov(0, out left, out right, out up, out down);
			session.GetEyeFov(1, out double l1, out double r1, out double u1, out double d1);
			session.GetEyePose(0, out _, out _, out _, out double ax, out double ay, out double az, out double aw);
			session.GetEyePose(1, out _, out _, out _, out double bx, out double by, out double bz, out double bw);
			// q = conj(a) * b: the right eye's turn seen from the left eye
			double qw = aw * bw + ax * bx + ay * by + az * bz;
			double qx = aw * bx - ax * bw - ay * bz + az * by;
			double qy = aw * by + ax * bz - ay * bw - az * bx;
			double qz = aw * bz - ax * by + ay * bx - az * bw;
			foreach (double tx in new[] { l1, r1 })
			{
				foreach (double ty in new[] { d1, u1 })
				{
					Rotate(qx, qy, qz, qw, tx, ty, -1.0, out double x, out double y, out double z);
					if (-z < 0.05)
					{
						// beyond 87 degrees from the left eye's axis: don't leave out anything on that side
						if (x < 0) left = -20.0; else right = 20.0;
						if (y < 0) down = -20.0; else up = 20.0;
						continue;
					}
					left = Math.Min(left, x / -z);
					right = Math.Max(right, x / -z);
					down = Math.Min(down, y / -z);
					up = Math.Max(up, y / -z);
				}
			}
		}

		/// <summary>Moves the camera to one eye: the head pose from the headset, measured from the seat position, on top of OpenBVE's driver eye point.</summary>
		private static void PlaceEye(int eye, CameraProperties camera, Vector3 basePosition, Vector3 baseDirection, Vector3 baseUp, Vector3 baseSide)
		{
			session.GetEyePose(eye, out double px, out double py, out double pz, out double qx, out double qy, out double qz, out double qw);
			PlayPoseToWorld(px, py, pz, qx, qy, qz, qw, basePosition, baseDirection, baseUp, baseSide, out Vector3 position, out Vector3 x, out Vector3 y, out Vector3 z);
			// The OpenXR view looks down its -z.
			camera.SetEyePose(position, -z, y, x);
		}

		/// <summary>Maps a pose in the play space into the cab: measured from the seat position, turned by the seat's yaw,
		/// on top of OpenBVE's driver eye point. Gives the world position and the pose's own x, y and z axes in the world.</summary>
		private static void PlayPoseToWorld(double px, double py, double pz, double qx, double qy, double qz, double qw,
			Vector3 basePosition, Vector3 baseDirection, Vector3 baseUp, Vector3 baseSide,
			out Vector3 position, out Vector3 axisX, out Vector3 axisY, out Vector3 axisZ)
		{
			// Undo the seat turn: rotate about the vertical by -refYaw.
			double c = Math.Cos(refYaw), s = Math.Sin(refYaw);
			double dx = px - refX, dy = py - refY, dz = pz - refZ;
			double ex = dx * c - dz * s;
			double ez = dx * s + dz * c;
			// q' = yaw(-refYaw) * q
			double hs = -Math.Sin(0.5 * refYaw), hc = Math.Cos(0.5 * refYaw);
			double ax = hc * qx + hs * qz;
			double ay = hc * qy + hs * qw;
			double az = hc * qz - hs * qx;
			double aw = hc * qw - hs * qy;

			Rotate(ax, ay, az, aw, 1.0, 0.0, 0.0, out double xx, out double xy, out double xz);
			Rotate(ax, ay, az, aw, 0.0, 1.0, 0.0, out double yx, out double yy, out double yz);
			Rotate(ax, ay, az, aw, 0.0, 0.0, 1.0, out double zx, out double zy, out double zz);

			// OpenXR is x right, y up, z back; OpenBVE's camera axes are side (right), up and direction (forward).
			// Player size scales every movement from the seat, eye spacing included, so a smaller player sees a bigger train.
			position = basePosition + ToWorld(ex, dy, ez, baseDirection, baseUp, baseSide) * PlayerScale;
			axisX = ToWorld(xx, xy, xz, baseDirection, baseUp, baseSide);
			axisY = ToWorld(yx, yy, yz, baseDirection, baseUp, baseSide);
			axisZ = ToWorld(zx, zy, zz, baseDirection, baseUp, baseSide);
		}

		// ---- Player size and moving the camera with the controllers ----

		/// <summary>Player size: 1 = real size. Below 1 the player is smaller, so the train looks bigger. Saved in vr.cfg.</summary>
		internal static double PlayerScale = 0.90;
		internal const double MinPlayerScale = 0.50, MaxPlayerScale = 1.50;
		/// <summary>Top walking speed with the left stick, m/s. Saved in vr.cfg.</summary>
		internal static double WalkSpeed = 1.25;
		/// <summary>Walking speed limits (m/s). Up to 5 before the 3rd headset test (2026-12-14): it had been turned to 5
		/// by mistake and felt far too fast. 2 is a brisk walk.</summary>
		internal const double MinWalkSpeed = 0.2, MaxWalkSpeed = 2.0;
		/// <summary>Turning with the right stick (left/right): a snap of this many degrees each push, or with 0 a smooth turn
		/// (SmoothTurnSpeed). Saved in vr.cfg as snapTurn.</summary>
		internal static double SnapTurnDegrees = 30.0;
		private const double SmoothTurnSpeed = 90.0 * Math.PI / 180.0;
		private static bool turnArmed = true;
		/// <summary>How far the view has been turned with the stick (radians, plus to the right), since the seat was last set.</summary>
		internal static double StickTurn;
		private static bool sizeChanging, cameraMoving, settingsLoaded, sitHoldDone;
		private static double sitHold;
		private const double SitHoldTime = 0.6;
		private static double sizeShownUntil;

		// the settings themselves are read and written by VrSettings (DESIGN §17.31)
		private static void LoadSettings()
		{
			settingsLoaded = true;
			VrSettings.Load();
		}

		/// <summary>vr.cfg, before anything that needs it (once).</summary>
		internal static void EnsureSettings()
		{
			if (!settingsLoaded) LoadSettings();
		}

		internal static void SaveSettings() => VrSettings.Save();

		private static double Deadzone(float v)
		{
			double a = Math.Abs(v);
			if (a < 0.15)
			{
				return 0.0;
			}
			// Rescale past the dead zone and square it, for fine control near the centre.
			double t = (a - 0.15) / 0.85;
			return Math.Sign(v) * t * t;
		}

		/// <summary>Thumbsticks move the camera the same way OpenBVE's camera keys do:
		/// left stick walks (relative to where you look), right stick up/down raises and lowers,
		/// left stick click goes back to the driver's seat, and holding Y while moving the right stick changes player size.</summary>
		/// <summary>True while driving from the cab (not in a menu, not an outside view).</summary>
		/// <summary>Cars shown with the cab: the one you're in and two either side; all of them while your head is out of a
		/// window, and always in conductor mode (you look down the train from the cab's window). Only the one you're in has
		/// its insides' small parts (strip maps, signs, lights: a couple of thousand on an R142 car, the train update's
		/// biggest cost), and the next one while you're within DetailEnd of that end (you see into it through the end
		/// doors); the rest show their bodies (DESIGN §17.21).</summary>
		internal const int NearCarReach = 2, DetailReach = 0;
		internal const double DetailEnd = 6.0;

		internal static void NearCars(bool oneSpace, Vector3 head)
		{
			global::TrainManager.Trains.TrainBase train = TrainManager.PlayerTrain;
			if (!oneSpace || train?.Cars == null || train.CameraCar < 0 || train.CameraCar >= train.Cars.Length)
			{
				global::TrainManager.Car.CarBase.VrNearCar = -1;
				return;
			}
			// the car your head is in, not the camera's car: seated, the stick moves the view with no walls and the camera's
			// car stays the driver's, so the far car you'd moved to lost its panels, buttons and end doors (DESIGN §17.29)
			int near = CarAt(train, head);
			global::TrainManager.Car.CarBase car = train.Cars[near];
			Vector3 local = VrWalk.ToCar(car, head);
			double half = 0.5 * (car.Width > 0.5 ? car.Width : 2.7);
			bool headOut = Math.Abs(local.X) > half - 0.05;
			global::TrainManager.Car.CarBase.VrNearCar = near;
			global::TrainManager.Car.CarBase.VrCarReach = headOut || VrConductor.Active || VrPlatformMonitor.WholeTrain(head) ? int.MaxValue : NearCarReach;
			global::TrainManager.Car.CarBase.VrDetailReach = DetailReach;
			double length = car.Length > 1.0 ? car.Length : 20.0;
			int next = local.Z > 0.5 * length - DetailEnd ? near - 1 : local.Z < -0.5 * length + DetailEnd ? near + 1 : -1;
			global::TrainManager.Car.CarBase.VrDetailExtra = next >= 0 && next < train.Cars.Length ? next : -1;
		}

		/// <summary>The car whose body the point is in (along the train), or the nearest one; the camera's car if none
		/// is near.</summary>
		internal static int CarAt(global::TrainManager.Trains.TrainBase train, Vector3 point)
		{
			int best = train.CameraCar;
			double bestPast = double.MaxValue;
			for (int i = 0; i < train.Cars.Length; i++)
			{
				global::TrainManager.Car.CarBase c = train.Cars[i];
				Vector3 local = VrWalk.ToCar(c, point);
				double past = Math.Abs(local.Z) - 0.5 * (c.Length > 1.0 ? c.Length : 20.0);
				if (past < bestPast)
				{
					bestPast = past;
					best = i;
				}
			}
			return bestPast < 5.0 ? best : train.CameraCar;
		}

		/// <summary>OpenBVE starts a 3D cab in its look-ahead view, which turns the camera towards the track ahead and smooths
		/// the turns. In VR your head does the looking: that turning swings the whole world round you on every curve. So VR
		/// uses the plain cab view.</summary>
		internal static void PlainCabView(CameraProperties camera)
		{
			if (camera.CurrentMode == OpenBveApi.Runtime.CameraViewMode.InteriorLookAhead)
			{
				camera.CurrentMode = OpenBveApi.Runtime.CameraViewMode.Interior;
			}
		}

		private static bool InCab()
		{
			CameraProperties camera = Program.Renderer.Camera;
			return Program.Renderer.CurrentInterface == LibRender2.Screens.InterfaceType.Normal &&
			       (camera.CurrentMode == OpenBveApi.Runtime.CameraViewMode.Interior || camera.CurrentMode == OpenBveApi.Runtime.CameraViewMode.InteriorLookAhead);
		}

		/// <summary>The headset (between the eyes) in the world, with its right and back directions.</summary>
		private static void HeadInWorld(out Vector3 position, out Vector3 right, out Vector3 back)
		{
			session.GetEyePose(0, out double lx, out double ly, out double lz, out double qx, out double qy, out double qz, out double qw);
			session.GetEyePose(1, out double rx, out double ry, out double rz, out _, out _, out _, out _);
			PlayPoseToWorld(0.5 * (lx + rx), 0.5 * (ly + ry), 0.5 * (lz + rz), qx, qy, qz, qw, frameBasePosition, frameBaseDirection, frameBaseUp, frameBaseSide,
				out position, out right, out _, out back);
		}

		private static void HandleControllerCamera(double dt)
		{
			VrInput input = session.Input;
			CameraProperties camera = Program.Renderer.Camera;
			bool inGame = Program.Renderer.CurrentInterface == LibRender2.Screens.InterfaceType.Normal &&
			              (camera.CurrentMode == OpenBveApi.Runtime.CameraViewMode.Interior || camera.CurrentMode == OpenBveApi.Runtime.CameraViewMode.InteriorLookAhead);
			if (input == null || !input.Ready || !inGame)
			{
				StopCameraMove(camera);
				return;
			}
			// `left` is the hand whose stick walks, `right` the one whose stick turns: the other way round for the
			// left-handed (VrComfort)
			int walkHand = VrComfort.WalkHand, turnHand = VrComfort.TurnHand;
			VrHandState left = input.Hand(walkHand), right = input.Hand(turnHand);

			// Settings while Y is held: right stick up/down = player size (up = train bigger),
			// left stick up/down = walking speed.
			if (left.Secondary)
			{
				StopCameraMove(camera);
				double step = Math.Min(dt, 0.1);
				double ry = Deadzone(right.StickY);
				if (ry != 0.0)
				{
					PlayerScale = Math.Max(MinPlayerScale, Math.Min(MaxPlayerScale, PlayerScale * Math.Exp(-ry * 0.35 * step)));
					sizeChanging = true;
				}
				double ly = Deadzone(left.StickY);
				if (ly != 0.0)
				{
					WalkSpeed = Math.Max(MinWalkSpeed, Math.Min(MaxWalkSpeed, WalkSpeed * Math.Exp(ly * 0.8 * step)));
					sizeChanging = true;
				}
				sizeShownUntil = statsClock.Elapsed.TotalSeconds + 2.0;
				return;
			}
			if (sizeChanging)
			{
				sizeChanging = false;
				SaveSettings();
				Log("VR: player size " + (PlayerScale * 100).ToString("0", CultureInfo.InvariantCulture) + "%, walking speed " + WalkSpeed.ToString("0.00", CultureInfo.InvariantCulture) + " m/s.");
			}

			// Head position and facing in the world (between the eyes).
			session.GetEyePose(0, out double elx, out double ely, out double elz, out double eqx, out double eqy, out double eqz, out double eqw);
			session.GetEyePose(1, out double erx, out double ery, out double erz, out _, out _, out _, out _);
			PlayPoseToWorld(0.5 * (elx + erx), 0.5 * (ely + ery), 0.5 * (elz + erz), eqx, eqy, eqz, eqw, frameBasePosition, frameBaseDirection, frameBaseUp, frameBaseSide,
				out Vector3 headWorld, out _, out _, out Vector3 headBack);
			global::TrainManager.Trains.TrainBase train = TrainManager.PlayerTrain;

			// Hold the left stick click to sit down (in the driver's seat) or stand up (D5, D13). A tap does nothing.
			// While held the controller hums; when it fills (0.6 s) it clicks and you sit or stand.
			if (left.StickClick && train != null)
			{
				sitHold += dt;
				if (!sitHoldDone)
				{
					input.Vibrate(walkHand, 0.12f + 0.25f * (float)Math.Min(1.0, sitHold / SitHoldTime), 0.02);
					if (sitHold >= SitHoldTime)
					{
						sitHoldDone = true;
						input.Vibrate(walkHand, 0.9f, 0.06);
						if (VrConductor.Active)
						{
							// Conductor mode: back to the post at the door panel (standing).
							VrConductor.RequestPost();
						}
						else if (VrWalk.Seated)
						{
							// Stand up for real, then hold: the view goes to standing height over the floor.
							VrWalk.Stand(train, camera, headWorld, PlayerScale);
						}
						else
						{
							// Sit down for real, then hold: back to the driver's seat, re-centred on your seated head.
							VrWalk.Sit(train, camera);
							haveReference = false;
						}
					}
				}
			}
			else
			{
				sitHold = 0.0;
				sitHoldDone = false;
			}

			// Right stick left/right: turn the view (a snap each push, or smooth), about your head.
			float turnStick = VrCabHandle.UsesStick(turnHand) ? 0f : right.StickX;
			if (SnapTurnDegrees > 0.0)
			{
				if (turnArmed && Math.Abs(turnStick) > 0.7)
				{
					turnArmed = false;
					TurnView(Math.Sign(turnStick) * SnapTurnDegrees * Math.PI / 180.0);
					input.Vibrate(turnHand, 0.3f, 0.015);
				}
				else if (Math.Abs(turnStick) < 0.35)
				{
					turnArmed = true;
				}
			}
			else
			{
				double t = Deadzone(turnStick);
				if (t != 0.0)
				{
					TurnView(t * SmoothTurnSpeed * Math.Min(dt, 0.1));
					VrComfort.Moving = true;
				}
			}
			double sx = Deadzone(left.StickX), sy = Deadzone(left.StickY), up = Deadzone(right.StickY);
			// The stick of the hand on the cab handle works the reverser instead (VrCabHandle).
			if (VrCabHandle.UsesStick(walkHand)) sx = sy = 0.0;
			if (VrCabHandle.UsesStick(turnHand)) up = 0.0;
			if (sx != 0.0 || sy != 0.0 || up != 0.0) VrComfort.Moving = true;
			if (train != null) VrWalk.Update(train, camera);
			// Standing: the left stick walks through the train (VrWalk keeps you out of seats and walls). Seated: it doesn't.
			if (train != null && !VrWalk.Seated && (sx != 0.0 || sy != 0.0))
			{
				VrWalk.Walk(train, camera, headWorld, -headBack, sx, sy, WalkSpeed, dt);
			}
			bool seatNudge = VrWalk.Seated && (sx != 0.0 || sy != 0.0);
			if (up == 0.0 && !seatNudge)
			{
				StopCameraMove(camera);
				return;
			}
			double walk = WalkSpeed / CameraProperties.InteriorTopSpeed;
			if (seatNudge)
			{
				// Seated: the left stick nudges the seat position as before (no walls; it's for lining up with the cab).
				session.GetEyePose(0, out _, out _, out _, out double qx, out double qy, out double qz, out double qw);
				Rotate(qx, qy, qz, qw, 0.0, 0.0, -1.0, out double fx, out _, out double fz);
				double headLeftYaw = Math.Atan2(-fx, -fz) - refYaw;
				double h = -headLeftYaw + camera.Alignment.Yaw;
				camera.Move(OpenBveApi.Interface.Translations.Command.CameraMoveRight, (sy * Math.Sin(h) + sx * Math.Cos(h)) * walk);
				camera.Move(OpenBveApi.Interface.Translations.Command.CameraMoveForward, (sy * Math.Cos(h) - sx * Math.Sin(h)) * walk);
			}
			else
			{
				camera.Move(OpenBveApi.Interface.Translations.Command.CameraMoveRight, 0.0);
				camera.Move(OpenBveApi.Interface.Translations.Command.CameraMoveForward, 0.0);
			}
			// Right stick up/down: raise or lower the view (seat height when seated).
			camera.Move(OpenBveApi.Interface.Translations.Command.CameraMoveUp, up * 0.6 * walk);
			cameraMoving = true;
		}

		private static void StopCameraMove(CameraProperties camera)
		{
			if (!cameraMoving)
			{
				return;
			}
			camera.AlignmentDirection.Position = new Vector3(0.0, 0.0, 0.0);
			cameraMoving = false;
		}

		// The driver eye point for this frame, before any eye offset: the base for the hands.
		private static Vector3 frameBasePosition, frameBaseDirection, frameBaseUp, frameBaseSide;
		private static readonly VrHands.GripToWorld gripToWorld = GripPoseToWorld;

		private static void GripPoseToWorld(double px, double py, double pz, double qx, double qy, double qz, double qw,
			out Vector3 position, out Vector3 axisX, out Vector3 axisY, out Vector3 axisZ)
		{
			PlayPoseToWorld(px, py, pz, qx, qy, qz, qw, frameBasePosition, frameBaseDirection, frameBaseUp, frameBaseSide,
				out position, out axisX, out axisY, out axisZ);
		}

		private static Vector3 ToWorld(double x, double y, double z, Vector3 direction, Vector3 up, Vector3 side)
		{
			return side * x + up * y - direction * z;
		}

		/// <summary>Rotates the vector (vx, vy, vz) by the unit quaternion (x, y, z, w).</summary>
		private static void Rotate(double x, double y, double z, double w, double vx, double vy, double vz, out double rx, out double ry, out double rz)
		{
			// v' = v + 2w(q x v) + 2 q x (q x v)
			double tx = 2.0 * (y * vz - z * vy);
			double ty = 2.0 * (z * vx - x * vz);
			double tz = 2.0 * (x * vy - y * vx);
			rx = vx + w * tx + (y * tz - z * ty);
			ry = vy + w * ty + (z * tx - x * tz);
			rz = vz + w * tz + (x * ty - y * tx);
		}

		private static void UpdateStats(double cpuMs, int drawCalls)
		{
			double now = statsClock.Elapsed.TotalSeconds;
			screenStats.Add(cpuMs, session.GpuMs, session.FrameIntervalMs, session.DisplayPeriodMs, drawCalls);
			logStats.Add(cpuMs, session.GpuMs, session.FrameIntervalMs, session.DisplayPeriodMs, drawCalls);
			double hz = session.DisplayPeriodMs > 0 ? 1000.0 / session.DisplayPeriodMs : 0;

			if (now < sizeShownUntil)
			{
				string upper = VrComfort.LeftHanded ? "B" : "Y", walking = VrComfort.LeftHanded ? "right" : "left", turning = VrComfort.LeftHanded ? "left" : "right";
				// While the size is being changed, show it straight away (the normal lines refresh once a second).
				Program.Renderer.VrStatsLines = new[]
				{
					string.Format(CultureInfo.InvariantCulture, "player size {0:0}%   (train looks {1:0}%)   {2} + {3} stick", PlayerScale * 100.0, 100.0 / PlayerScale, upper, turning),
					string.Format(CultureInfo.InvariantCulture, "walking speed {0:0.00} m/s   {1} + {2} stick", WalkSpeed, upper, walking)
				};
			}
			else if (now - screenWindowStart >= 1.0)
			{
				double fps = screenStats.Frames / (now - screenWindowStart);
				Program.Renderer.VrStatsLines = ShowStats ? new[]
				{
					string.Format(CultureInfo.InvariantCulture, "{0:0} fps of {1:0} Hz   missed {2}", fps, hz, screenStats.Missed),
					string.Format(CultureInfo.InvariantCulture, "CPU {0:0.0} ms   GPU {1:0.0} ms   budget {2:0.0} ms", screenStats.CpuSum / screenStats.Frames, screenStats.GpuSum / screenStats.Frames, session.DisplayPeriodMs),
					string.Format(CultureInfo.InvariantCulture, "draw calls {0} (both eyes)   hands {1}   {2}   touch {3}   buttons {4}", screenStats.DrawCalls, VrHands.StatusText, VrCabHandle.StatusText, VrCabTouch.StatusText, VrCabButtons.StatusText)
				} : null;
				screenStats = new Stats();
				screenWindowStart = now;
			}
			if (now - logWindowStart >= 10.0)
			{
				double fps = logStats.Frames / (now - logWindowStart);
				Log(string.Format(CultureInfo.InvariantCulture,
					"VR stats (10 s): {0:0.0} fps at {1:0} Hz, missed {2} of {3}, CPU avg {4:0.0} / max {5:0.0} ms, GPU avg {6:0.0} / max {7:0.0} ms, worst frame {8:0.0} ms, draw calls {9}",
					fps, hz, logStats.Missed, logStats.Frames, logStats.CpuSum / logStats.Frames, logStats.CpuMax, logStats.GpuSum / logStats.Frames, logStats.GpuMax, logStats.IntervalMax, logStats.DrawCalls));
				string breakdown = WindowBreakdown();
				if (breakdown.Length > 0)
				{
					Log(breakdown);
				}
				Log(string.Format(CultureInfo.InvariantCulture, "VR memory: managed {0:0} MB, process {1:0} MB, GC gen0/1/2 so far {2}/{3}/{4}",
					GC.GetTotalMemory(false) / 1048576.0, Environment.WorkingSet / 1048576.0, GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)));
				if (slowNotLogged > 0)
				{
					Log("VR: " + slowNotLogged + " more slow frames in those 10 s (not listed).");
				}
				slowLogged = 0;
				slowNotLogged = 0;
				logStats = new Stats();
				logWindowStart = now;
			}
		}
	}
}
