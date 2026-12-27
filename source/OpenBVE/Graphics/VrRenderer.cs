// OpenBVE VR: draws OpenBVE's scene once per eye into the headset, and mirrors the left eye to the window.
// Started with OpenBve.exe /vr=1. Without a headset (or if anything fails) the game carries on as normal.
using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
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
		/// <summary>How many of the game's messages go on the desktop window's picture: the first ones, 250 letters or so. Each letter is
		/// four draw calls. The R142's plugin writes two lines for each of a route's 28 stops when it has read one in, for 10 s: that made
		/// the window's picture 15,000 draw calls dearer, and the headset fell to 40 pictures a second for as long (DESIGN §17.54).
		/// Without a headset: all of them.</summary>
		internal static int MessagesShown()
		{
			int all = MessageManager.TextualMessages.Count, letters = 0;
			if (!HeadTracked) return all;
			for (int i = 0; i < all; i++)
			{
				letters += (MessageManager.TextualMessages[i].MessageToDisplay as string)?.Length ?? 0;
				if (i > 0 && letters > 250) return i;
			}
			return all;
		}

		/// <summary>The desktop window takes its picture without waiting for its monitor, in no time. But whatever makes the game wait for
		/// it all the same (the graphics card behind with it, or Windows) makes the headset wait too. So it gets fewer pictures then, until
		/// it takes them at once again (DESIGN §17.54). When it got the last one, and how long it goes without (ms); how often it made the
		/// game wait since the last line in the log, and how long in all (ms).</summary>
		private static long windowGot;
		private static double windowRest, windowHeld;
		private static int windowWaits;
		/// <summary>(the stress test) It makes the game wait this long now (ms); and how many pictures it got.</summary>
		internal static int WindowHolds, WindowPictures;

		/// <summary>The desktop window may have a picture now.</summary>
		internal static bool WindowTakes => windowRest <= 0.0 || MsSince(windowGot) >= windowRest;

		/// <summary>Gives the desktop window the picture that's ready for it.</summary>
		internal static void ShowWindow(OpenTK.GameWindow window)
		{
			long handed = Ticks;
			window.SwapBuffers();
			if (WindowHolds > 0) System.Threading.Thread.Sleep(WindowHolds);
			double held = MsSince(handed);
			windowGot = Ticks;
			WindowPictures++;
			if (held < 4.0)
			{
				windowRest = 0.0;
				return;
			}
			windowRest = Math.Min(VrSteady.Enabled ? 100.0 : 800.0, Math.Max(50.0, windowRest * 2.0)); // (somebody may be recording the steady one)
			windowWaits++;
			windowHeld += held;
		}

		private static VrSession session;
		private static bool startTried;
		private static bool wasRunning;
		private static bool mirror = true;
		private static bool menuWasDown;

		/// <summary>True while the headset is driving the camera.</summary>
		internal static bool HeadTracked => session != null && session.IsRunning || VrSelfTest.AsInHeadset;

		/// <summary>VR was asked for, but the game goes on without a headset (there was none, it went away, or it's off and you
		/// play on at the desktop): nobody is there to be the conductor (DESIGN §17.44).</summary>
		internal static bool Alone => Requested && startTried && (session == null || pausedOff && Program.Renderer.CurrentInterface == LibRender2.Screens.InterfaceType.Normal);

		// Head position and turn that count as "sitting in the driver's seat".
		private static bool haveReference;
		/// <summary>The view was just put somewhere, and is re-centred there before this frame is drawn.</summary>
		internal static bool Recentring => !haveReference;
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
			// a stall (loading, a breakpoint) isn't something a hand, a stick or a timer should do in one step
			realTimeElapsed = Math.Min(realTimeElapsed, LongestStep);
			Heard = false;
			// The train's bodies show with the cab only while the headset draws the cab view (set again below).
			global::TrainManager.Car.CarBase.VrTrainVisible = false;
			OpenBveApi.Objects.AnimatedObject.VrFixedOverlay = false;
			VrRouteSystem.Follow(TrainManager.PlayerTrain, realTimeElapsed);
			VrProgram.Update(TrainManager.PlayerTrain, realTimeElapsed); // the newer trains' signs and display pages, with a headset or without (DESIGN §17.54)
			if (!Requested)
			{
				return false;
			}
			VrOneBody.ShowCut(session != null && CabView()); // the train whole again for any view from outside (DESIGN §17.48)
			if (!startTried)
			{
				startTried = true;
				Start();
			}
			if (session == null)
			{
				TryAgain();
			}
			if (VrStress.What != null)
			{
				VrStress.Frame(); // the stress test's made-up head and hands for this frame (DESIGN §17.44)
			}
			if (session == null)
			{
				CrewOnly(realTimeElapsed);
				return false;
			}
			if (VrMenu.Used)
			{
				VrMenu.Finished(); // the game's own frames from here
			}
			session.PollEvents();
			if (session.Ended)
			{
				lookAgain = session.Lost;
				LetGo();
				Stop(lookAgain ? "the headset went away" : "quit from the headset's own menu");
				if (!lookAgain)
				{
					MainLoop.Quit = QuitMode.QuitProgram; // the player closed the game there, as with the pause panel's Quit
					return false;
				}
				// nobody can see the track now, so the game waits; the Pause key plays on without the headset (the window says so)
				if (!VrMenu.InGameOpen && Program.Renderer.CurrentInterface == LibRender2.Screens.InterfaceType.Normal) VrMenu.OpenInGame(null);
				nextLook = statsClock.Elapsed.TotalSeconds + LookEvery;
				playedOn = false;
				pausedOff = true; // (played on without it, a headset that's found again but lies on the table doesn't stop the game once more)
				Log("VR: looking for the headset every " + LookEvery.ToString("0", CultureInfo.InvariantCulture) + " s; the game waits, and goes back into it when it's there (the Pause key plays on without it, looking once a minute).");
				return false;
			}
			if (session.IsRunning != wasRunning)
			{
				OnRunningChanged(session.IsRunning);
			}
			if (!session.IsRunning)
			{
				NotShown(realTimeElapsed);
				CrewOnly(realTimeElapsed);
				return false;
			}
			if (frameStart != 0)
			{
				frameParts[PartBefore] = MsSince(frameStart) - frameParts[PartWorld] - frameParts[PartTrain];
			}
			SettleSky(TrainManager.PlayerTrain);
			bool shouldRender = session.BeginFrame();
			frameParts[PartWait] = session.WaitMs;
			if (!shouldRender)
			{
				// The headset is not showing us right now (menu open, headset off): submit nothing. The hands are gone too
				// (VrInput), so what they held and pressed is let go.
				session.EndFrame(false);
				NotShown(realTimeElapsed);
				if (haveReference && !VrMenu.InGameOpen)
				{
					FrameBase(Program.Renderer.Camera);
					WorkCab(realTimeElapsed);
				}
				else CrewOnly(realTimeElapsed);
				return false;
			}
			try
			{
				DrawFrame(timeElapsed, realTimeElapsed);
				badFrames = 0;
			}
			catch (Exception ex) when (++badFrames < MostBadFrames)
			{
				// one frame that goes wrong isn't worth the whole trip: it's dropped, and the log says why
				if (badFrames == 1 && statsClock.Elapsed.TotalSeconds - badLogged > 5.0)
				{
					badLogged = statsClock.Elapsed.TotalSeconds;
					Log("VR: a frame was dropped after an error: " + ex);
				}
				DroppedFrames++;
				session?.DropFrame();
			}
			return true;
		}

		/// <summary>Does something that takes seconds, and the headset goes on showing its last picture meanwhile, where it was: left without one,
		/// it shows an hourglass or a black room (DESIGN §17.54). The game's clock stands still for it. False: no headset is on; nothing was done.</summary>
		internal static bool Meanwhile(Action work)
		{
			MeanwhileFrames = 0;
			MeanwhileTook = 0.0;
			if (session == null || !session.IsRunning || !shown || pausedOff) return false;
			System.Runtime.ExceptionServices.ExceptionDispatchInfo error = null;
			System.Threading.Thread beside = new System.Threading.Thread(() =>
			{
				try
				{
					work();
				}
				catch (Exception e)
				{
					error = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e);
				}
			}) { IsBackground = true, Name = "VR: beside the game" };
			long start = Ticks;
			int frames = 0;
			beside.Start();
			while (!beside.Join(0))
			{
				if (session.ShowAgain()) frames++;
				else beside.Join(10);
			}
			double ms = MsSince(start);
			MeanwhileFrames = frames;
			MeanwhileTook = ms / 1000.0;
			if (ms > 100.0) Log(string.Format(CultureInfo.InvariantCulture, "VR: something took {0:0} ms beside the game; the headset had {1} frames meanwhile.", ms, frames));
			OpenBveApi.CPreciseTimer.GetElapsedTime();
			frameStart = 0; // (not a slow frame)
			VrStress.Stood(ms / 1000.0);
			error?.Throw();
			return true;
		}

		/// <summary>For the stress test: how long the last one took (s), and the headset's frames in it.</summary>
		internal static double MeanwhileTook;
		internal static int MeanwhileFrames;

		private static int skyJumps = -1, skyFrames;

		/// <summary>At the start and after a jump the sky of that place is there at once. The game fades to it for most of a
		/// second, and in a tunnel that was a second of blue sky all round (DESIGN §17.44).</summary>
		internal static void SettleSky(global::TrainManager.Trains.TrainBase train)
		{
			if (train == null) return;
			if (train.VrJumps != skyJumps)
			{
				skyJumps = train.VrJumps;
				skyFrames = 5; // the view gets there, and passes the change of sky, in the next frame or two
			}
			if (skyFrames == 0) return;
			skyFrames--;
			if (Program.CurrentRoute.TargetBackground == null || Program.CurrentRoute.TargetBackground == Program.CurrentRoute.CurrentBackground) return;
			Program.CurrentRoute.CurrentBackground = Program.CurrentRoute.TargetBackground;
			Program.CurrentRoute.TargetBackground = null;
		}

		/// <summary>Frames in a row that went wrong; so many (about 3 s) and the error stops the game after all, with
		/// OpenBVE's crash report.</summary>
		private static int badFrames;
		private const int MostBadFrames = 200;
		/// <summary>The longest time one frame counts for (seconds).</summary>
		private const double LongestStep = 0.25;
		private static double badLogged = -10.0;
		/// <summary>Frames dropped after an error, this run (the stress test).</summary>
		internal static int DroppedFrames;

		// the headset went away (a cable, Quest Link): it's looked for this often (seconds); seldom once you play on at the
		// desktop, as each look holds the picture up
		private const double LookEvery = 5.0, LookWhilePlaying = 60.0;
		private static bool lookAgain, playedOn;

		/// <summary>What the desktop window says under "Pause" while the headset is gone or off (empty otherwise).</summary>
		internal static string GoneText => lookAgain && session == null ? "The headset is gone. The game looks for it, and goes back into it when it's there.  Pause key: play on without it." :
			pausedOff && session != null ? "The headset is off. The game waits for you to put it back on.  Pause key: play on without it." : "";
		private static double nextLook;
		/// <summary>Look for the headset now (the stress test: it doesn't wait a minute).</summary>
		internal static void LookNow() => nextLook = 0.0;

		// the headset off your head: the game waits
		private const double OffFor = 3.0;
		private static bool shown, pausedOff;
		private static double offFor;

		/// <summary>The headset shows nothing: it's off your head, or asleep. After a moment the game pauses (nobody sees the
		/// track, and the train ran on). The desktop's Pause key plays on without it, and it isn't paused for this again until the
		/// headset has been back (DESIGN §17.44).</summary>
		private static void NotShown(double realTimeElapsed)
		{
			if (!shown) return; // (not on yet since the game started)
			if (Program.Renderer.CurrentInterface != LibRender2.Screens.InterfaceType.Normal)
			{
				pausedOff = true;
				return;
			}
			if (pausedOff)
			{
				VrMenu.InGameUpdate(); // un-paused at the desktop: the panel goes too
				return;
			}
			if ((offFor += Math.Min(realTimeElapsed, LongestStep)) < OffFor) return;
			pausedOff = true;
			VrMenu.OpenInGame(session);
			Log("VR: the headset is off: the game waits (the Pause key plays on without it).");
		}

		/// <summary>The headset shows nothing and the game plays on at the desktop: what needs no hands goes on, the doors told to
		/// shut after their chime, and the game's own conductor (who had the doors, and never opened them; DESIGN §17.44).</summary>
		private static void CrewOnly(double realTimeElapsed)
		{
			if (Program.Renderer.CurrentInterface != LibRender2.Screens.InterfaceType.Normal || TrainManager.PlayerTrain == null) return;
			VrDoorPanel.Update(TrainManager.PlayerTrain, realTimeElapsed);
			VrAiConductor.Update(TrainManager.PlayerTrain, realTimeElapsed);
		}

		/// <summary>After the headset went away: now and then, see if it's back, and start a new session.</summary>
		private static void TryAgain()
		{
			if (!lookAgain) return;
			bool playing = Program.Renderer.CurrentInterface == LibRender2.Screens.InterfaceType.Normal;
			if (playing != playedOn)
			{
				playedOn = playing;
				nextLook = statsClock.Elapsed.TotalSeconds + (playing ? LookWhilePlaying : 0.0); // paused again: it may well be back
			}
			if (statsClock.Elapsed.TotalSeconds < nextLook)
			{
				return;
			}
			Start(true);
			nextLook = statsClock.Elapsed.TotalSeconds + (playing ? LookWhilePlaying : LookEvery);
			if (session != null)
			{
				lookAgain = false;
				Log("VR: the headset is back.");
				if (VrMenu.InGameOpen) VrMenu.NewSession(session);
			}
		}

		/// <summary>The start menu's headset went away by itself: looks for it until it's back (null: `closed` said so first).</summary>
		internal static VrSession FindAgain(Func<bool> closed)
		{
			Stop("the headset went away");
			Log("VR: looking for the headset every " + LookEvery.ToString("0", CultureInfo.InvariantCulture) + " s; the start menu goes back into it when it's there.");
			while (session == null)
			{
				for (double until = statsClock.Elapsed.TotalSeconds + LookEvery; statsClock.Elapsed.TotalSeconds < until;)
				{
					if (closed()) return null;
					System.Threading.Thread.Sleep(20);
				}
				Start(true);
			}
			Log("VR: the headset is back.");
			return session;
		}

		/// <summary>The headset stops showing the game: there are no hands any more, so what they held and pressed is let go.</summary>
		internal static void LetGo()
		{
			if (haveReference && !VrMenu.InGameOpen && session?.Input != null)
			{
				session.Input.Clear();
				FrameBase(Program.Renderer.Camera);
				WorkCab(0.0);
			}
			VrCord.ReleaseAll(); // (no time goes by here for a pulled cord to spring back: its horn went on)
			VrIntercom.Close(); // (nobody is there to see a talk button let go: the train went on hearing the room)
		}

		/// <summary>The driver's eye point this frame, before the head's own movement: the base for the head and hands.</summary>
		private static void FrameBase(CameraProperties camera)
		{
			frameBasePosition = camera.AbsolutePosition;
			frameBaseDirection = camera.AbsoluteDirection;
			frameBaseUp = camera.AbsoluteUp;
			frameBaseSide = camera.AbsoluteSide;
		}

		/// <summary>The hands in the cab: posed once per frame from the controllers (each eye's cab pass draws them), and
		/// everything they hold, press and turn.</summary>
		private static void WorkCab(double realTimeElapsed)
		{
			CameraProperties camera = Program.Renderer.Camera;
			Vector3 headUp = frameBaseUp;
			VrCabHandle.Update(session.Input, gripToWorld, PlayerScale, InCab(), realTimeElapsed);
			VrHands.Update(session.Input, realTimeElapsed, gripToWorld, headUp, frameBaseDirection, PlayerScale);
			VrCabTouch.Update(session.Input, PlayerScale, InCab(), realTimeElapsed);
			VrCabButtons.Update(session.Input, InCab(), realTimeElapsed);
			// Cab side windows pulled down by hand, and pointing at the conductor's board (step 10b).
			VrWindow.Update(session.Input, gripToWorld, realTimeElapsed);
			VrCord.Update(session.Input, gripToWorld, realTimeElapsed); // pull cords (step 12)
			HeadInWorld(out Vector3 eyeNow, out _, out _);
			VrZebra.Update(session.Input, eyeNow, realTimeElapsed);
			// the route's punch boxes, pressed by a fingertip (DESIGN §17.33)
			VrRouteButtons.Update(session.Input, eyeNow, realTimeElapsed);
			// the crew's clocks stop with the game's (paused from the keyboard, or its Esc menu)
			double crewTime = Program.Renderer.CurrentInterface == LibRender2.Screens.InterfaceType.Normal ? realTimeElapsed : 0.0;
			if (crewTime > 0.0) VrAiConductor.Update(TrainManager.PlayerTrain, crewTime); // driver + AI conductor: the doors and the ready signal
			if (VrConductor.Active)
			{
				// Conductor mode (step 10b): the key on the belt or in the lock, the buzzer signals, and the view to the post
				// when asked (at the start, and the left stick click held).
				HeadInWorld(out Vector3 keyHead, out Vector3 keyRight, out Vector3 keyBack);
				VrKey.Update(session.Input, gripToWorld, keyHead, keyRight, keyBack, headUp, PlayerScale, realTimeElapsed);
				if (VrConductor.Update(TrainManager.PlayerTrain, camera, PlayerScale, InCab(), crewTime))
				{
					haveReference = false;
				}
			}
			else if (VrDoorPanel.KeyedForDriver)
			{
				// The driver's door key (§17.17): on the belt, or in the door panel's keyhole.
				HeadInWorld(out Vector3 keyHead, out Vector3 keyRight, out Vector3 keyBack);
				VrKey.Update(session.Input, gripToWorld, keyHead, keyRight, keyBack, headUp, PlayerScale, realTimeElapsed);
			}
			// the front sign's knob, the roll signs' key (DESIGN §17.53) and the crew's radio, on the belt or in a hand (DESIGN
			// §17.51); after the door key: one squeeze takes one thing
			HeadInWorld(out Vector3 beltHead, out Vector3 beltRight, out Vector3 beltBack);
			VrFrontSign.Update(session.Input, gripToWorld, PlayerScale, realTimeElapsed);
			VrRollsign.Update(session.Input, gripToWorld, beltHead, beltRight, beltBack, headUp, PlayerScale, realTimeElapsed);
			VrRadio.Update(session.Input, gripToWorld, beltHead, beltRight, beltBack, headUp, PlayerScale, realTimeElapsed);
			VrPhoto.Update(session.Input, gripToWorld, beltHead, beltRight, beltBack, headUp, PlayerScale, realTimeElapsed); // the camera on your chest (DESIGN §17.56)
			VrHands.Shift(0, VrCabButtons.HandStop[0] + VrRouteButtons.HandStop[0]);
			VrHands.Shift(1, VrCabButtons.HandStop[1] + VrRouteButtons.HandStop[1]);
			HandleControllerCamera(realTimeElapsed);
		}

		/// <summary>One frame with the headset showing the game: the hands, both eyes, and the desktop window now and then.</summary>
		private static void DrawFrame(double timeElapsed, double realTimeElapsed)
		{
			cpuTimer.Restart();
			shown = true;
			pausedOff = false;
			offFor = 0.0;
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

			// Back after the headset was off: the cab is where it was in the room, with any turn of the stick (it used to go wherever
			// you happened to look while putting the headset on). Only if you've sat down somewhere else do you get your seat there.
			Head(out Vector3 headNow, out _, out _, out _, out _);
			if (cameBack && haveReference && (headNow - headWas).Norm() > MovedAway) session.RecenterRequested = true;
			cameBack = false;
			headWas = headNow;
			if (session.RecenterRequested || !haveReference)
			{
				Recenter();
				session.RecenterRequested = false;
			}

			FrameBase(camera);
			HeadInWorld(out LastEye, out Vector3 eyeSide, out Vector3 eyeBack);
			Listen(LastEye, eyeSide, eyeBack);
			StandingPlace(camera);
			// The left controller's menu button: the pause panel (DESIGN §17.31). While it's up the game is paused, and the
			// hands don't work the cab: they point at the panel.
			bool menuDown = session.Input != null && session.Input.Ready && session.Input.Hand(0).Menu;
			if (menuDown && !menuWasDown)
			{
				if (VrMenu.InGameOpen) VrMenu.CloseInGame();
				else VrMenu.OpenInGame(session);
			}
			else if (!VrMenu.InGameOpen && VrMenu.Stopped(renderer.CurrentInterface))
			{
				VrMenu.OpenInGame(session); // paused from the keyboard, or its Esc menu is up: the headset says so, and can go on
			}
			menuWasDown = menuDown;
			VrMenu.InGameUpdate();
			VrIntercom.Watch(); // the pause panel shuts a PA button that was held (DESIGN §17.43)
			bool panelUp = VrMenu.InGameOpen;
			VrComfort.Moving = false;
			if (panelUp)
			{
				VrCabHandle.ForgetHands(); // where the hands go while they work the panel moves nothing in the cab
			}
			else
			{
				WorkCab(realTimeElapsed);
			}
			VrComfort.Update(realTimeElapsed);
			VrNotice.Update(realTimeElapsed);
			renderer.VrNoticeText = VrNotice.Text;

			// The desktop window only needs a picture now and then; refreshing it every frame costs headset time. (The steady one,
			// for videos, every other frame at least: DESIGN §17.56.)
			mirrorCounter++;
			bool steady = VrSteady.Enabled && MirrorEvery > 0;
			bool mirrorThisFrame = MirrorEvery > 0 && mirrorCounter % (steady ? Math.Min(MirrorEvery, 2) : MirrorEvery) == 0 && WindowTakes;
			overlayTime += realTimeElapsed;

			int drawCalls = 0;
			bool drawn = true;
			session.BeginGpuTimer();
			// One space (D17): every car's body (with its interior) shows with the cab, and the two share one depth buffer,
			// reversed and floating-point, so the cab's 2.5 cm near plane leaves the far scenery sharp. (Paused too: the cab
			// stays there behind the pause panel.)
			bool oneSpace = CabView();
			if (oneSpace && VrOneBody.Pending != null && VrOneBody.Pending == TrainManager.PlayerTrain)
			{
				VrOneBody.PlaceAndApply(VrOneBody.Pending);
				VrWalk.StartAll(TrainManager.PlayerTrain);
			}
			// (not from the seat behind a flat picture, where the bodies hide the track: VrFlatCab)
			global::TrainManager.Car.CarBase.VrTrainVisible = oneSpace && !VrFlatCab.HideBodies;
			OpenBveApi.Objects.AnimatedObject.VrFixedOverlay = oneSpace;
			global::TrainManager.Car.CarBase.VrOwnDoors = true; // each car's doors show its own state (half-train doors)
			NearCars(oneSpace, LastEye);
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
				// the camera in your hand (DESIGN §17.56) and the platform CCTV monitors (OPTO, DESIGN §17.28): one picture now and
				// then, before the eyes
				HeadInWorld(out Vector3 monitorHead, out _, out Vector3 monitorBack);
				VrPhoto.Draw(renderer, monitorHead, -monitorBack, realTimeElapsed);
				VrPlatformMonitor.Update(renderer, monitorHead, -monitorBack, realTimeElapsed);
				for (int eye = 0; eye < 2; eye++)
				{
					long eyeStart = Ticks;
					int framebuffer = session.BindEye(eye);
					if (framebuffer < 0)
					{
						drawn = false; // the headset's software gave no picture to draw in: this frame is let go empty
						break;
					}
					FrameBufferObject.DefaultFramebuffer = framebuffer;
					renderer.Screen.Width = session.EyeWidth(eye);
					renderer.Screen.Height = session.EyeHeight(eye);
					session.GetEyeFov(eye, out renderer.VrTanLeft, out renderer.VrTanRight, out renderer.VrTanUp, out renderer.VrTanDown);
					camera.VerticalViewingAngle = Math.Atan(renderer.VrTanUp) - Math.Atan(renderer.VrTanDown);
					AheadInEye(eye, out double sx, out _, out double sz);
					renderer.VrStatsAhead = sz < -0.2 ? sx / -sz : 0.0;
					renderer.VrEyeActive = true;
					renderer.VrReuseFaceLists = eye == 1;
					PlaceEye(eye, camera, headPosition, headDirection, headUp, headSide);
					if (steady && eye == 0)
					{
						VrSteady.Follow(camera.AbsoluteDirection, camera.AbsoluteUp, camera.AbsoluteSide, renderer.VrTanLeft, renderer.VrTanRight, renderer.VrTanUp, renderer.VrTanDown,
							-monitorBack, headSide, headUp, headDirection, windowWidth / (double)windowHeight, realTimeElapsed);
					}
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
					int copy = steady && eye == 0 && mirrorThisFrame ? VrSteady.Copy(session.EyeWidth(eye), session.EyeHeight(eye)) : 0;
					session.ReleaseEye(eye, eye == 0 && mirror && mirrorThisFrame && copy == 0 ? windowWidth : 0, windowHeight, copy);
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
			session.EndFrame(drawn);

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
				if (steady && drawn) VrSteady.Draw(0, windowWidth, windowHeight); // (over the HUD: a clean picture)
				ShowWindow(renderer.GameWindow);
			}
			frameParts[PartMirror] = MsSince(mirrorStart);

			UpdateStats(cpuMs, drawCalls);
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

		/// <summary>Ends the headset's session and starts a new one with this many MSAA samples (the stress test).</summary>
		internal static void StartAgain(int msaa)
		{
			if (session != null) Stop("starting again");
			RequestedMsaa = msaa;
			Start();
		}

		/// <summary>What OpenBVE's own desktop menu says when VR was asked for and there's no headset (it said nothing: the
		/// reason was in the log only). Empty with a headset, or without /vr.</summary>
		internal static string[] NoHeadset = { };

		/// <param name="quiet">Looking for a headset that went away: only a success is worth the log's lines.</param>
		private static void Start(bool quiet = false)
		{
			System.Collections.Generic.List<string> kept = quiet ? new System.Collections.Generic.List<string>() : null;
			string last = "";
			void Log(string line)
			{
				last = line;
				if (kept == null) VrRenderer.Log(line);
				else kept.Add(line);
			}
			VrSession.GetCurrentContext(out IntPtr hdc, out IntPtr hglrc);
			if (!settingsLoaded)
			{
				LoadSettings();
			}
			string graphics = string.IsNullOrEmpty(GraphicsOverride) ? Graphics : GraphicsOverride;
			Log("VR: starting (MSAA " + RequestedMsaa + ", player size " + (PlayerScale * 100).ToString("0", CultureInfo.InvariantCulture) + "%, graphics " + graphics + ")");
			session = VrSession.Create(hdc, hglrc, RequestedMsaa, Log, graphics);
			NoHeadset = new string[] { };
			if (session == null)
			{
				NoHeadset = new[] { "No headset found, so this is the game on the desktop.", "To play in VR: connect the headset, start its PC app", "(Meta Quest Link, SteamVR, Virtual Desktop, ...), then start again.",
					last.Contains("no headset found") ? "" : "(" + (last.StartsWith("VR: ") ? last.Substring(4) : last) + ")" };
				Log("VR: carrying on without the headset.");
				return;
			}
			if (kept != null)
			{
				foreach (string line in kept) VrRenderer.Log(line);
				kept = null; // and from here on straight to the log
			}
			if (!quiet && Interface.CurrentOptions.ShadowResolution != OpenBveApi.Interface.ShadowMapResolution.Off)
			{
				Log("VR: OpenBVE's shadows (Options) aren't drawn in the headset.");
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
			if (!running)
			{
				LetGo();
			}
			if (running)
			{
				cameBack = true;
				Log("VR: headset is showing the game.");
				// xrWaitFrame paces the game to the headset; the monitor must not hold it back.
				renderer.GameWindow.VSync = VSyncMode.Off;
				renderer.LookAllAround = true;
				// This frame's view was still the desktop's, with its eyes 10 cm ahead of the neck and its look ahead. Taken for the
				// headset's, it put a conductor (who stands turned to the side) 14 cm off the post each time the headset was lost and
				// found again: DESIGN §17.44.
				World.UpdateAbsoluteCamera(0.0);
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
				renderer.VrNoticeText = null;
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
			VrCabHandle.ForgetHands(); // the play space may have moved under the hands
			Head(out Vector3 head, out double qx, out double qy, out double qz, out double qw);
			refX = head.X;
			refY = head.Y;
			refZ = head.Z;
			refYaw = YawOf(qx, qy, qz, qw);
			StickTurn = 0.0;
			// Standing somewhere in the train (not just put at a post or in the seat): you stay there, at standing height, and
			// only what's straight ahead is new. (It used to put your eyes at the seat's point of the car: as much too low as
			// you had stood up, and as far aside as you had stepped; DESIGN §17.44.)
			if (haveReference && !VrWalk.Seated && placeKnown && CabView() && TrainManager.PlayerTrain.CameraCar == placeCar)
			{
				global::TrainManager.Trains.TrainBase train = TrainManager.PlayerTrain;
				Vector3 at = place;
				VrWalk.Map m = VrWalk.MapOf(train, placeCar);
				if (m != null) at.Y = m.Floor + VrWalk.StandingEyeHeight * PlayerScale;
				Vector3 off = ToPlayDirection(VrWalk.FromCar(train.Cars[placeCar], at) - Program.Renderer.Camera.AbsolutePosition) * (1.0 / PlayerScale);
				refX -= off.X;
				refY -= off.Y;
				refZ -= off.Z;
				Log("VR: re-centred where you stand.");
				return;
			}
			if (VrWalk.Seated) refY -= VrComfort.SeatHeight / PlayerScale; // sit this much above the train's own eye point
			haveReference = true;
			Log("VR: seat position set (head at " + head.Y.ToString("0.00", CultureInfo.InvariantCulture) + " m in the play space).");
		}

		// the head in the play space in the last frame drawn, and whether the session has come back since
		private static Vector3 headWas;
		private static bool cameBack;
		private const double MovedAway = 0.7;

		// where the head was in the train the last time it was drawn (the car's frame)
		private static Vector3 place;
		private static int placeCar;
		/// <summary>The stress test: the same.</summary>
		internal static Vector3 LastPlace => place;
		private static bool placeKnown;

		private static void StandingPlace(CameraProperties camera)
		{
			global::TrainManager.Trains.TrainBase train = TrainManager.PlayerTrain;
			placeKnown = train?.Cars != null && CabView() && train.CameraCar >= 0 && train.CameraCar < train.Cars.Length;
			if (!placeKnown) return;
			placeCar = train.CameraCar;
			place = VrWalk.ToCar(train.Cars[placeCar], LastEye);
		}

		/// <summary>The head this frame, in the play space: between the eyes, and turned half-way between them (a wide
		/// headset's two displays each look a little outward, so one eye's own ahead isn't the head's: DESIGN §17.23).</summary>
		private static void Head(out Vector3 at, out double qx, out double qy, out double qz, out double qw)
		{
			session.GetEyePose(0, out double lx, out double ly, out double lz, out double ax, out double ay, out double az, out double aw);
			session.GetEyePose(1, out double rx, out double ry, out double rz, out double bx, out double by, out double bz, out double bw);
			at = new Vector3(0.5 * (lx + rx), 0.5 * (ly + ry), 0.5 * (lz + rz));
			HalfWay(ax, ay, az, aw, bx, by, bz, bw, out qx, out qy, out qz, out qw);
		}

		/// <summary>The turn half-way between two (quaternions).</summary>
		internal static void HalfWay(double ax, double ay, double az, double aw, double bx, double by, double bz, double bw, out double qx, out double qy, out double qz, out double qw)
		{
			double s = ax * bx + ay * by + az * bz + aw * bw < 0.0 ? -1.0 : 1.0; // q and -q are the same turn
			qx = ax + s * bx;
			qy = ay + s * by;
			qz = az + s * bz;
			qw = aw + s * bw;
			double n = Math.Sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
			if (n < 1e-9)
			{
				qx = ax; qy = ay; qz = az; qw = aw;
				return;
			}
			qx /= n; qy /= n; qz /= n; qw /= n;
		}

		/// <summary>Which way a turn looks along the floor (radians, plus: to the left).</summary>
		private static double YawOf(double qx, double qy, double qz, double qw)
		{
			Rotate(qx, qy, qz, qw, 0.0, 0.0, -1.0, out double fx, out _, out double fz);
			return Math.Atan2(-fx, -fz);
		}

		// ---- what you hear (Sounds.UpdateInverseModel) ----

		/// <summary>True while the headset draws the game: the sounds are heard from the head as it is turned now, not as
		/// the driver's eye point looks (DESIGN §17.44).</summary>
		internal static bool Heard;
		/// <summary>The view is from in a car (the cab, or the seats behind it), not from outside.</summary>
		internal static bool InCar => CabView();
		internal static Vector3 EarAt;
		internal static OpenBveApi.Math.Orientation3 EarsTurned;

		/// <summary>The ears: turned with the head. Their place is the driver's eye point (many cab sounds sit exactly
		/// there, and a head a hand's breadth beside one would hear it from one side only), moving along once the head is
		/// well away from it.</summary>
		private static void Listen(Vector3 eye, Vector3 side, Vector3 back)
		{
			Vector3 off = eye - frameBasePosition;
			double far = off.Norm();
			EarAt = far <= EarsStay ? frameBasePosition : frameBasePosition + off * ((far - EarsStay) / far);
			EarsTurned = new OpenBveApi.Math.Orientation3(side, Vector3.Cross(-back, side), -back);
			Heard = true;
		}
		private const double EarsStay = 0.3;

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
			// (a snap; a smooth turn is a little every frame, and a line of the log takes a millisecond)
			if (Math.Abs(angle) > 0.08) Log(string.Format(CultureInfo.InvariantCulture, "VR: view turned {0} {1:0} degrees (with the stick: {2:0} degrees in all).", angle > 0 ? "right" : "left", Math.Abs(angle) * 180 / Math.PI, StickTurn * 180 / Math.PI));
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

		/// <summary>Self-test (no headset): a made-up view for made-up hands. The seat's place in the play space and its turn,
		/// the player's size, and the camera as it is now.</summary>
		internal static VrHands.GripToWorld TestView(double x, double y, double z, double yaw, double scale)
		{
			refX = x;
			refY = y;
			refZ = z;
			refYaw = yaw;
			PlayerScale = scale;
			FrameBase(Program.Renderer.Camera);
			return gripToWorld;
		}

		// ---- for the stress test (VrStress, DESIGN §17.44) ----

		/// <summary>The last frame: milliseconds of processor and graphics card, and draw calls.</summary>
		internal static double LastCpuMs, LastGpuMs;
		internal static int LastDrawCalls;
		/// <summary>Where the head was drawn from, in the world.</summary>
		internal static Vector3 LastEye;

		/// <summary>A place in the play space (metres, x right, y up, z back), in the world: PlayPoseToWorld from where the
		/// camera is now.</summary>
		internal static Vector3 FromPlay(Vector3 p)
		{
			CameraProperties c = Program.Renderer.Camera;
			PlayPoseToWorld(p.X, p.Y, p.Z, 0.0, 0.0, 0.0, 1.0, c.AbsolutePosition, c.AbsoluteDirection, c.AbsoluteUp, c.AbsoluteSide, out Vector3 world, out _, out _, out _);
			return world;
		}

		/// <summary>The other way: a place in the world, in the play space.</summary>
		internal static Vector3 ToPlay(Vector3 world)
		{
			return new Vector3(refX, refY, refZ) + ToPlayDirection(world - Program.Renderer.Camera.AbsolutePosition) * (1.0 / PlayerScale);
		}

		internal static Vector3 ToPlayDirection(Vector3 d)
		{
			CameraProperties camera = Program.Renderer.Camera;
			double ex = Vector3.Dot(d, camera.AbsoluteSide), ey = Vector3.Dot(d, camera.AbsoluteUp), ez = -Vector3.Dot(d, camera.AbsoluteDirection);
			double c = Math.Cos(refYaw), s = Math.Sin(refYaw);
			return new Vector3(ex * c + ez * s, ey, ez * c - ex * s);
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
		/// <summary>/vronce=0: parts that only have a see-through picture are drawn twice, as OpenBVE does (VrSoftMap).</summary>
		internal static bool DrawOnce = true;
		internal const double DetailEnd = 6.0;

		/// <summary>Your head is outside the car (leaning out of a window).</summary>
		internal static bool HeadOut;

		internal static void NearCars(bool oneSpace, Vector3 head)
		{
			global::TrainManager.Trains.TrainBase train = TrainManager.PlayerTrain;
			if (!oneSpace || train?.Cars == null || train.CameraCar < 0 || train.CameraCar >= train.Cars.Length)
			{
				global::TrainManager.Car.CarBase.VrNearCar = -1;
				global::TrainManager.Car.CarBase.VrHeadOut = HeadOut = false;
				return;
			}
			// the car your head is in, not the camera's car: seated, the stick moves the view with no walls and the camera's
			// car stays the driver's, so the far car you'd moved to lost its panels, buttons and end doors (DESIGN §17.29)
			int near = CarAt(train, head);
			global::TrainManager.Car.CarBase car = train.Cars[near];
			Vector3 local = VrWalk.ToCar(car, head);
			double half = 0.5 * (car.Width > 0.5 ? car.Width : 2.7);
			bool headOut = HeadOut = Math.Abs(local.X) > half - 0.05;
			// (the camera held out of a window sees what a head there would: the whole train, DESIGN §17.56)
			headOut |= VrPhoto.Holder >= 0 && Math.Abs(VrWalk.ToCar(car, VrPhoto.LensAt).X) > half - 0.05;
			bool trucks = VrWalk.HasTrucks(train); // each car is three: a truck, the body, another truck
			global::TrainManager.Car.CarBase.VrNearCar = near;
			global::TrainManager.Car.CarBase.VrHeadOut = headOut;
			global::TrainManager.Car.CarBase.VrCarReach = headOut || VrConductor.Active || VrPlatformMonitor.WholeTrain(head) ? int.MaxValue : trucks ? CarsNear(train, near) : NearCarReach;
			global::TrainManager.Car.CarBase.VrDetailReach = trucks ? DetailReach + 2 : DetailReach;
			double length = car.Length > 1.0 ? car.Length : 20.0;
			double front = trucks ? VrWalk.End(train, near, true) : 0.5 * length, back = trucks ? VrWalk.End(train, near, false) : 0.5 * length;
			global::TrainManager.Car.CarBase.VrDetailExtra = local.Z > front - DetailEnd ? VrWalk.Next(train, near, -1) : local.Z < -back + DetailEnd ? VrWalk.Next(train, near, 1) : -1;
		}

		/// <summary>As many of a train's short "cars" either side as make up two real ones.</summary>
		private static int CarsNear(global::TrainManager.Trains.TrainBase train, int near)
		{
			int reach = 0;
			double ahead = 0.0, behind = 0.0;
			do
			{
				reach++;
				ahead += near - reach >= 0 ? Math.Max(1.0, train.Cars[near - reach].Length) : TwoCars;
				behind += near + reach < train.Cars.Length ? Math.Max(1.0, train.Cars[near + reach].Length) : TwoCars;
			}
			while (ahead < TwoCars || behind < TwoCars);
			return reach;
		}
		private const double TwoCars = 40.0;

		/// <summary>The car whose body the point is in (along the train), or the nearest one; the camera's car if none
		/// is near.</summary>
		internal static int CarAt(global::TrainManager.Trains.TrainBase train, Vector3 point)
		{
			int best = train.CameraCar;
			double bestPast = double.MaxValue;
			bool trucks = VrWalk.HasTrucks(train);
			for (int i = 0; i < train.Cars.Length; i++)
			{
				if (trucks && VrWalk.Truck(train, i)) continue; // (only a truck: the car you're in is the body over it)
				global::TrainManager.Car.CarBase c = train.Cars[i];
				Vector3 local = VrWalk.ToCar(c, point);
				double past = Math.Abs(local.Z) - (trucks ? VrWalk.End(train, i, local.Z > 0.0) : 0.5 * (c.Length > 1.0 ? c.Length : 20.0));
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
			if (camera.CurrentRestriction == OpenBveApi.Graphics.CameraRestrictionMode.On && CabView()) VrFlatCab.Free(TrainManager.PlayerTrain, camera);
		}

		private static bool InCab() => Program.Renderer.CurrentInterface == LibRender2.Screens.InterfaceType.Normal && CabView();

		/// <summary>The view is the cab's (not an outside one), paused or not.</summary>
		private static bool CabView()
		{
			CameraProperties camera = Program.Renderer.Camera;
			return camera.CurrentMode == OpenBveApi.Runtime.CameraViewMode.Interior || camera.CurrentMode == OpenBveApi.Runtime.CameraViewMode.InteriorLookAhead;
		}

		/// <summary>The headset (between the eyes) in the world, with its right and back directions.</summary>
		private static void HeadInWorld(out Vector3 position, out Vector3 right, out Vector3 back)
		{
			Head(out Vector3 p, out double qx, out double qy, out double qz, out double qw);
			PlayPoseToWorld(p.X, p.Y, p.Z, qx, qy, qz, qw, frameBasePosition, frameBaseDirection, frameBaseUp, frameBaseSide,
				out position, out right, out _, out back);
		}

		private static void HandleControllerCamera(double dt)
		{
			VrInput input = session.Input;
			CameraProperties camera = Program.Renderer.Camera;
			if (input == null || !input.Ready || !InCab())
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
			HeadInWorld(out Vector3 headWorld, out _, out Vector3 headBack);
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
			if (train != null) VrWalk.Update(train, camera, headWorld);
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
				Head(out _, out double qx, out double qy, out double qz, out double qw);
				double headLeftYaw = YawOf(qx, qy, qz, qw) - refYaw;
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

		/// <summary>The memory this process has taken, asked of Windows itself: .NET's Process reads every process on the PC for it
		/// (7 ms, in the middle of a ride), and Environment.WorkingSet starts again from 0 at 4 GB (DESIGN §17.44).</summary>
		internal static double ProcessMegabytes()
		{
			MemoryCounters m = new MemoryCounters { Size = (uint)Marshal.SizeOf(typeof(MemoryCounters)) };
			return K32GetProcessMemoryInfo(GetCurrentProcess(), ref m, m.Size) ? m.Private.ToUInt64() / 1048576.0 : 0.0;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct MemoryCounters // PROCESS_MEMORY_COUNTERS_EX
		{
			internal uint Size, PageFaults;
			internal UIntPtr PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool, Pagefile, PeakPagefile, Private;
		}

		[DllImport("kernel32.dll")] private static extern bool K32GetProcessMemoryInfo(IntPtr process, ref MemoryCounters counters, uint size);
		[DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();

		private static void UpdateStats(double cpuMs, int drawCalls)
		{
			LastCpuMs = cpuMs;
			LastGpuMs = session.GpuMs;
			LastDrawCalls = drawCalls;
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
					GC.GetTotalMemory(false) / 1048576.0, ProcessMegabytes(), GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)));
				if (slowNotLogged > 0)
				{
					Log("VR: " + slowNotLogged + " more slow frames in those 10 s (not listed).");
				}
				if (windowWaits > 0)
				{
					Log(string.Format(CultureInfo.InvariantCulture, "VR: the desktop window made the game wait {0} time(s), {1:0} ms in all; it gets fewer pictures while it does.", windowWaits, windowHeld));
					windowWaits = 0;
					windowHeld = 0.0;
				}
				slowLogged = 0;
				slowNotLogged = 0;
				logStats = new Stats();
				logWindowStart = now;
			}
		}
	}
}
