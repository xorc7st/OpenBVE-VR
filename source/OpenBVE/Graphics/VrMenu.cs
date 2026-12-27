// OpenBVE VR: the start menu in the headset (DESIGN §17.20).
//
// OpenBve.exe /vr=1 with no /route or /train (or with /vrmenu=1): before anything loads, the headset shows a panel in
// front of you with the trains, the routes and driver or conductor. Point at it with either controller (a laser from
// the hand) and pull the trigger to choose; the thumbstick scrolls the list you point at; Start loads the game (the panel
// then says what is loading, with a bar, until the cab appears); Quit closes the game. Either grip puts the panel back in
// front of you. Your last choices (and the folders the lists come from) are kept in UserData\Settings\vrmenu.cfg.
//
// The panel is a picture drawn with System.Drawing (crisp text, redrawn only when something changes) and shown as one
// textured quad in each eye, with a small shader of its own; the game's renderer isn't set up yet. GL state the game's
// renderer caches (the program, texture, vertex array) is put back after each frame.
//
// The lists: trains are the folders of the train folder with a train.dat or train.xml (marked VR when the game has a
// kit for them, Data\VrKit\<folder>); routes are the .csv and .rw files of the route folder and its subfolders.
// Conductor mode needs a kit with a conductor's panel (<Conductor> in its vr.xml): on other trains it can't be picked.
//
// The same panel has two more pages (DESIGN §17.31): Settings (every vr.cfg setting, VrSettings; from the start page and
// from the pause page) and Pause: in the train, the left controller's menu button pauses the game and shows the panel
// over the dimmed cab, with Resume, Settings, Back to the start menu (to pick another train or route: the game starts
// itself again at this menu and quits) and Quit. The menu button again, or Resume, goes back to the train.
//
// When a route or train doesn't load, or a run stops with an error, the game comes back to this menu, in the headset, and
// the start page says why (/vrproblem, DESIGN §17.44); it used to drop you at the desktop's menu, under the headset.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Threading;
using OpenBveVr;
using GameWindow = OpenTK.GameWindow;
using OpenTK.Graphics.OpenGL;
using GdiPixelFormat = System.Drawing.Imaging.PixelFormat;
using GlPixelFormat = OpenTK.Graphics.OpenGL.PixelFormat;

namespace OpenBve.Graphics
{
	internal static class VrMenu
	{
		/// <summary>Set at start-up when /vr=1 is given without a route or a train (or with /vrmenu=1).</summary>
		internal static bool Pending;
		/// <summary>The menu ran: the headset session is already up, and the loading screen goes to the headset too.</summary>
		internal static bool Used;
		/// <summary>/vrmenupreview=file: write the panel's picture there and quit (to check the layout without a headset).</summary>
		internal static string PreviewFile;

		private sealed class Entry
		{
			internal string Name, Path;
			internal bool Kit, Conductor, Flat;
		}

		private static readonly List<Entry> trains = new List<Entry>(), routes = new List<Entry>();
		private static int train = -1, route = -1, trainTop, routeTop;
		private static bool conductor, aiConductor;
		private static string trainFolder = "", routeFolder = "";

		// the panel: a picture W x H pixels, PanelWidth x PanelHeight metres
		private const int W = 1800, H = 1000;
		private const double PanelWidth = 1.8, PanelHeight = 1.0, PanelDistance = 1.5;
		private const int Rows = 14, RowHeight = 52, ListTop = 160;
		private static readonly Rectangle TrainList = new Rectangle(40, ListTop, 556, Rows * RowHeight);
		private static readonly Rectangle RouteList = new Rectangle(680, ListTop, 636, Rows * RowHeight);
		private static readonly Rectangle DriverButton = new Rectangle(1400, 160, 360, 80);
		private static readonly Rectangle AiConductorButton = new Rectangle(1400, 260, 360, 80);
		private static readonly Rectangle ConductorButton = new Rectangle(1400, 360, 360, 80);
		private static readonly Rectangle StartButton = new Rectangle(1400, 770, 360, 110);
		private static readonly Rectangle QuitButton = new Rectangle(1400, 900, 360, 60);
		private static readonly Rectangle SettingsButton = new Rectangle(1400, 660, 360, 80);
		// the settings page: a row per setting, with a step down and a step up
		// two columns
		private const int SetTop = 106, SetRow = 77, SetRows = 10, SetWide = 850;
		private static readonly Rectangle DoneButton = new Rectangle(1400, 880, 360, 90);
		// the pause page
		private static readonly Rectangle ResumeButton = new Rectangle(550, 250, 700, 130);
		private static readonly Rectangle PauseSettingsButton = new Rectangle(550, 410, 700, 100);
		private static readonly Rectangle ToMenuButton = new Rectangle(550, 540, 700, 120);
		private static readonly Rectangle QuitGameButton = new Rectangle(550, 690, 700, 90);

		internal enum Hit { None, Train, Route, TrainUp, TrainDown, RouteUp, RouteDown, Driver, Conductor, AiConductor, Start, Quit, Settings, Less, More, Done, Resume, ToMenu, QuitGame }

		internal enum Page { Start, Settings, Pause }
		/// <summary>The page shown; the settings page goes back to the one it was opened from.</summary>
		internal static Page Shown = Page.Start;
		private static Page settingsFrom = Page.Start;

		/// <summary>True while the pause panel is up in the train (the game is paused).</summary>
		internal static bool InGameOpen;
		private static bool pausedByUs;
		/// <summary>Back to the start menu and Quit need a second click within ConfirmTime (no leaving a run by a slip).</summary>
		private static Hit confirming = Hit.None;
		private static readonly Stopwatch confirmClock = new Stopwatch();
		private const double ConfirmTime = 4.0;
		/// <summary>Self-test: Back to the start menu only notes that it would start the game again.</summary>
		internal static bool DryRun;
		internal static string RestartedWith;

		private static VrSession session;
		private static Bitmap picture;
		private static bool dirty = true;
		private static int texture, program, vao, vbo;
		private static int uMvp, uColor, uTextured;
		private static bool placed;
		// the panel's middle, its right and its facing (towards you), in the play space (x right, y up, z back)
		private static double[] centre = new double[3], right = new double[3], facing = new double[3];
		private static readonly bool[] armed = { true, true }, gripArmed = { true, true };
		private static int activeHand = 1;
		private static Hit hover = Hit.None;
		private static int hoverIndex = -1;
		private static double scrollWait;
		private static string loadingText = "", loadingNote = "";
		private static double loadingAt;
		private static readonly Stopwatch loadingClock = new Stopwatch();
		private static int thread;
		/// <summary>A page's first moments: another pull in the same place does nothing yet. (A double pull on Done landed on
		/// Quit, which lies under it on the start page.)</summary>
		private static readonly Stopwatch pageClock = new Stopwatch();
		private const double PageSettles = 0.5;

		/// <summary>What went wrong before this menu came up, or with what the command line asked for: the start page says it.</summary>
		internal static string Problem = "";

		private static string SettingsPath => Path.Combine(Program.FileSystem.SettingsFolder, "vrmenu.cfg");

		private static void Log(string message) => Program.FileSystem.AppendToLogFile("VR menu: " + message);

		// ---- start-up ----

		/// <summary>Shows the menu until you start or quit. True: a train and a route are chosen (MainLoop.currentResult is
		/// set); false with quit: close the game; false without: no headset, carry on with the desktop's own menu.</summary>
		internal static bool Run(GameWindow window, Action pumpEvents, out bool quit)
		{
			quit = false;
			LoadChoices();
			ListTrains();
			ListRoutes();
			session = VrRenderer.StartForMenu();
			if (session == null)
			{
				Log("no headset: the desktop menu instead.");
				if (Problem.Length > 0) Program.ShowMessageBox(Problem, "OpenBVE VR");
				return false;
			}
			bool Closed()
			{
				pumpEvents();
				if (VrStress.What == "menu") VrStress.Frame(); // the stress test's hands on this menu
				// (the window's X only says so in Loading.Cancel while nothing has loaded yet: GameWindow.OnClosing)
				return window.IsExiting || !window.Exists || Loading.Cancel || MainLoop.Quit != QuitMode.ContinueGame;
			}
			Used = true;
			thread = Thread.CurrentThread.ManagedThreadId;
			window.VSync = OpenTK.VSyncMode.Off;
			Log(trains.Count + " train(s) in " + trainFolder + ", " + routes.Count + " route(s) in " + routeFolder + ".");
			if (Problem.Length > 0) Log("it says: " + Problem);
			bool start = false;
			int frame = 0;
			while (true)
			{
				if (Closed())
				{
					quit = true;
					break;
				}
				session.PollEvents();
				if (session.Ended)
				{
					// gone by itself (a cable, Quest Link): it's looked for until it's back or the window is closed
					session = session.Lost ? VrRenderer.FindAgain(Closed) : null;
					if (session == null)
					{
						quit = true;
						break;
					}
					placed = false;
					dirty = true;
					continue;
				}
				if (!session.IsRunning)
				{
					Thread.Sleep(10);
					continue;
				}
				if (!session.BeginFrame())
				{
					session.EndFrame(false);
					continue;
				}
				Hit clicked = Interact(out int index);
				if (Shown == Page.Start && clicked == Hit.Start && train >= 0 && route >= 0)
				{
					start = true;
				}
				else if (Shown == Page.Start && clicked == Hit.Quit)
				{
					quit = true;
				}
				session.EndFrame(Draw(window, ++frame % 3 == 0 && VrRenderer.WindowTakes, -1.0));
				if (start || quit) break;
			}
			if (!start)
			{
				Log("quit.");
				return false;
			}
			Entry t = trains[train], r = routes[route];
			SaveChoices();
			MainLoop.currentResult.RouteFile = r.Path;
			MainLoop.currentResult.RouteEncoding = OpenBveApi.TextEncoding.GetSystemEncodingFromFile(r.Path);
			MainLoop.currentResult.TrainFolder = t.Path;
			MainLoop.currentResult.TrainEncoding = OpenBveApi.TextEncoding.GetSystemEncodingFromFile(t.Path, "train.txt");
			bool asConductor = conductor && t.Conductor;
			VrConductor.Requested = asConductor;
			VrAiConductor.Requested = aiConductor && !asConductor && t.Conductor; // driver + AI conductor (DESIGN-LOG §17.34)
			MainLoop.currentResult.AIDriver = asConductor;
			Game.InitialAIDriver = asConductor;
			loadingText = t.Name + "  on  " + r.Name;
			loadingNote = unsaved.Length > 0 ? "The menu can't keep these choices for next time: " + unsaved : "The cab appears when it's ready.";
			Problem = "";
			dirty = true;
			Log("start: " + t.Name + " on " + r.Name + ", " + (asConductor ? "conductor" : VrAiConductor.Requested ? "driver + AI conductor" : "driver") + ".");
			return true;
		}

		/// <summary>One headset frame while the game loads: the panel says what is loading, with a bar.</summary>
		internal static void LoadingFrame(GameWindow window, double progress)
		{
			if (!Used || session == null) return;
			if (loadingClock.IsRunning) MostBack = Math.Max(MostBack, loadingAt - progress);
			loadingAt = progress;
			if (loadingClock.IsRunning) LongestStill = Math.Max(LongestStill, loadingClock.Elapsed.TotalSeconds);
			loadingClock.Restart();
			session.PollEvents();
			if (session.Ended || !session.IsRunning) return;
			if (!session.BeginFrame())
			{
				session.EndFrame(false);
				return;
			}
			session.EndFrame(Draw(window, false, Math.Max(0.0, Math.Min(1.0, progress))));
		}

		/// <summary>The route and the train are read; what's left is done in the game's own thread, a step at a time.</summary>
		internal static void Preparing()
		{
			loadingNote = "Almost there: getting the cab ready.";
			dirty = true;
			StillLoading(LoadedShare);
		}

		/// <summary>The longest the loading page has stood still in one go (seconds).</summary>
		internal static double LongestStill;
		/// <summary>The most its bar has gone back in one step (of 1).</summary>
		internal static double MostBack;
		/// <summary>How far along the bar is when the route and the train have been read.</summary>
		internal const double LoadedShare = 0.7;

		/// <summary>A picture for the headset now and then from inside a long step of the loading: the last steps took 26 s,
		/// and it stood still all that time (DESIGN §17.44). At most ten a second. `done`: where the bar is now (below 0: where
		/// it was).</summary>
		internal static void StillLoading(double done = -1.0)
		{
			if (done >= 0.0) loadingAt = done;
			VrPreload.Thin();
			if (!Used || session == null || loadingClock.Elapsed.TotalSeconds < 0.1 || Thread.CurrentThread.ManagedThreadId != thread) return;
			LoadingFrame(Program.Renderer.GameWindow, loadingAt);
		}

		/// <summary>The game's first frame in the headset: let the menu's GL things go.</summary>
		internal static void Finished()
		{
			if (!Used) return;
			if (texture != 0) GL.DeleteTexture(texture);
			if (vbo != 0) GL.DeleteBuffer(vbo);
			if (vao != 0) GL.DeleteVertexArray(vao);
			if (program != 0) GL.DeleteProgram(program);
			texture = vbo = vao = program = 0;
			picture?.Dispose();
			picture = null;
			Used = false;
			if (loadingClock.IsRunning)
			{
				Log(string.Format(CultureInfo.InvariantCulture, "loaded; the loading page never stood still for more than {0:0.0} s{1}.", Math.Max(LongestStill, loadingClock.Elapsed.TotalSeconds),
					MostBack > 0.01 ? string.Format(CultureInfo.InvariantCulture, "; WRONG: its bar went back by {0:0} %", 100.0 * MostBack) : ""));
				loadingClock.Reset();
			}
			loadingText = ""; // or the pause panel would draw the loading page (§17.41)
		}

		/// <summary>Self-test: what choosing Start leaves behind (it starts from the command line, with no menu).</summary>
		internal static void PretendStarted()
		{
			loadingText = "a train  on  a route";
			Used = true;
		}
		/// <summary>True while the panel would draw the loading page.</summary>
		internal static bool LoadingShown => loadingText.Length > 0;

		// ---- the pause panel in the train (DESIGN §17.31) ----

		/// <summary>The menu button: pauses the game and puts the pause page in front of you (session null: the self-test).</summary>
		internal static void OpenInGame(VrSession inGame)
		{
			session = inGame;
			InGameOpen = true;
			Shown = Page.Pause;
			confirming = Hit.None;
			loadingText = "";
			placed = false;
			dirty = true;
			for (int h = 0; h < 2; h++) armed[h] = false; // a trigger already held doesn't click
			VrCabControls.HandsOff(TrainManager.PlayerTrain); // before the game stops: a horn held in would sound right through it
			// (paused from the keyboard already, or by the desktop's own menu: Resume ends that too)
			LibRender2.Screens.InterfaceType now = Program.Renderer.CurrentInterface;
			pausedByUs = now == LibRender2.Screens.InterfaceType.Normal || Stopped(now);
			if (now == LibRender2.Screens.InterfaceType.Normal) Program.Renderer.CurrentInterface = LibRender2.Screens.InterfaceType.Pause;
			Log("paused.");
		}

		/// <summary>The headset came back while the panel was up: it shows in the new session, in front of you.</summary>
		internal static void NewSession(VrSession back)
		{
			session = back;
			placed = false;
			dirty = true;
			for (int h = 0; h < 2; h++) armed[h] = false;
		}

		/// <summary>Back to the train: the game goes on.</summary>
		internal static void CloseInGame()
		{
			if (!InGameOpen) return;
			InGameOpen = false;
			Shown = Page.Start;
			confirming = Hit.None;
			if (pausedByUs && Stopped(Program.Renderer.CurrentInterface))
			{
				if (Program.Renderer.CurrentInterface == LibRender2.Screens.InterfaceType.SwitchChangeMap) Game.SwitchChangeDialog.Close(null, null); // (may lead back to the menu)
				if (Program.Renderer.CurrentInterface == LibRender2.Screens.InterfaceType.Menu) Game.Menu.Reset();
				Program.Renderer.CurrentInterface = LibRender2.Screens.InterfaceType.Normal;
			}
			pausedByUs = false;
			Log("resumed.");
		}

		/// <summary>The game stands still at the desktop: its Pause key, its Esc menu or its map of the switches (which showed
		/// nothing in the headset, and Resume didn't end them; DESIGN §17.44).</summary>
		internal static bool Stopped(LibRender2.Screens.InterfaceType now) => now == LibRender2.Screens.InterfaceType.Pause ||
			now == LibRender2.Screens.InterfaceType.Menu || now == LibRender2.Screens.InterfaceType.SwitchChangeMap;

		/// <summary>One headset frame with the pause panel up: the controllers point and choose.</summary>
		internal static void InGameUpdate()
		{
			if (!InGameOpen) return;
			// un-paused from the keyboard (the desktop's own pause key): the panel goes too
			if (pausedByUs && Program.Renderer.CurrentInterface == LibRender2.Screens.InterfaceType.Normal)
			{
				InGameOpen = false;
				Shown = Page.Start;
				pausedByUs = false;
				return;
			}
			if (confirming != Hit.None && confirmClock.Elapsed.TotalSeconds > ConfirmTime)
			{
				confirming = Hit.None;
				dirty = true;
			}
			Hit clicked = Interact(out int index);
			InGameClick(clicked, index);
		}

		/// <summary>What a click on the pause page does (Choose has already done the settings page's).</summary>
		internal static void InGameClick(Hit clicked, int index)
		{
			switch (clicked)
			{
				case Hit.Resume:
					CloseInGame();
					break;
				case Hit.ToMenu:
				case Hit.QuitGame:
					if (confirming != clicked)
					{
						confirming = clicked;
						confirmClock.Restart();
						pageClock.Restart(); // (a double pull isn't a yes)
						dirty = true;
						break;
					}
					confirming = Hit.None;
					if (clicked == Hit.ToMenu) RestartToMenu();
					else
					{
						Log("quit from the pause panel.");
						if (!DryRun) MainLoop.Quit = QuitMode.QuitProgram;
					}
					break;
			}
		}

		/// <summary>A click as a hand would make it (the self-test): what's at that point, chosen.</summary>
		internal static Hit Click(double px, double py)
		{
			Hit at = HitTest(px, py, out int i);
			Choose(at, i);
			if (InGameOpen) InGameClick(at, i);
			return at;
		}

		/// <summary>The arguments the game starts itself again with for the start menu: the headset, the menu, wait for
		/// this game to close; plus the ones that set up the headset or the window (not the train, route or role).</summary>
		internal static string RestartArguments()
		{
			List<string> args = new List<string> { "/vr=1", "/vrmenu=1", "/vrwaitpid=" + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) };
			List<string> keep = new List<string> { "/filesystem", "/vrgraphics", "/vrsqueeze", "/fullscreen", "/width", "/height" };
			// (not one that was changed on the settings page since: the new value is in vr.cfg)
			if (VrSettings.MsaaFromCommandLine) keep.Add("/vrmsaa");
			if (VrSettings.MirrorFromCommandLine) keep.Add("/vrmirror");
			if (VrSettings.StatsFromCommandLine) keep.Add("/vrstats");
			string[] all = Environment.GetCommandLineArgs();
			for (int i = 1; i < all.Length; i++)
			{
				int eq = all[i].IndexOf('=');
				if (eq > 0 && keep.Contains(all[i].Substring(0, eq).Trim().ToLowerInvariant())) args.Add("\"" + all[i] + "\"");
			}
			return string.Join(" ", args);
		}

		/// <summary>OpenBVE says some errors in a message box on the desktop. In the headset nobody sees one, and it holds the
		/// game up under it (the start menu says it instead: RestartAfter); a self-test would wait for ever.</summary>
		internal static bool NoBoxes => VrRenderer.Requested || VrSelfTest.Requested;

		/// <summary>After a load or a run that went wrong: the arguments the game starts itself again with. In the headset
		/// that's the start menu, which says what went wrong; else what OpenBVE does (`desktop`).</summary>
		internal static string RestartAfter(string problem, string desktop)
		{
			if (VrSelfTest.Requested || VrStress.What != null && VrStress.What != "menu" && VrStress.What != "crash") return null; // a test ends here
			if (!VrRenderer.Requested) return desktop;
			// (all its lines, as one: "The selected route is corrupt:" says nothing without the next)
			string said = string.Join(" ", (problem ?? "").Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).Replace("\"", "'").TrimEnd('\\');
			if (said.Length > 260) said = said.Substring(0, 260) + "...";
			Log("back to the start menu: " + said);
			return RestartArguments() + " \"/vrproblem=" + said + "\"";
		}

		/// <summary>An error nobody caught ends the game (CrashHandler): in the headset, back to the start menu, which says so;
		/// the box on the desktop held a dead game up under it. A test just ends. On the desktop this comes back.</summary>
		internal static void Crashed(string message)
		{
			if (!NoBoxes) return;
			try
			{
				// (not out of the start menu itself: that would go round and round)
				string args = Loading.CurrentRouteFile == null ? null : RestartAfter("The game stopped with an error: " + message + ". A report is in " + Program.FileSystem.SettingsFolder, null);
				if (args != null && VrGuard.MayStartAgain()) StartAgain(args);
			}
			catch (Exception ex)
			{
				Log("could not start the game again: " + ex.Message);
			}
			Process.GetCurrentProcess().Kill(); // (closing down the usual way can wait for ever on the thread that broke)
		}

		internal static void StartAgain(string args)
		{
			string exe = Process.GetCurrentProcess().MainModule.FileName;
			Process.Start(new ProcessStartInfo(exe, (Program.FileSystem.RestartArguments + " " + args).Trim()) { WorkingDirectory = Path.GetDirectoryName(exe) ?? "", UseShellExecute = false });
		}

		/// <summary>Back to the start menu: start the game again at the menu (it waits for this one to close its headset
		/// session), then quit this one. The menu keeps this run's train, route and mode as the choices.</summary>
		private static void RestartToMenu()
		{
			string args = RestartArguments();
			RestartedWith = args;
			Log("back to the start menu: starting the game again with " + args + ".");
			if (DryRun) return;
			try
			{
				StartAgain(args);
				MainLoop.Quit = QuitMode.QuitProgram;
			}
			catch (Exception ex)
			{
				Log("could not start the game again: " + ex.Message);
			}
		}

		/// <summary>The pause panel drawn over the game's picture in the eye just drawn (its framebuffer bound): the
		/// cab dimmed, then the panel, what's pointed at and the lasers, nearer than anything.</summary>
		internal static void DrawOverEye(int eye)
		{
			if (!InGameOpen || session == null) return;
			int oldProgram = GL.GetInteger(GetPName.CurrentProgram);
			int oldTexture = GL.GetInteger(GetPName.TextureBinding2D);
			int oldActive = GL.GetInteger(GetPName.ActiveTexture);
			int oldVao = GL.GetInteger(GetPName.VertexArrayBinding);
			int oldBuffer = GL.GetInteger(GetPName.ArrayBufferBinding);
			int oldDepthFunc = GL.GetInteger(GetPName.DepthFunc);
			bool oldDepthMask = GL.GetBoolean(GetPName.DepthWritemask);
			int oldSrc = GL.GetInteger(GetPName.BlendSrcRgb), oldDst = GL.GetInteger(GetPName.BlendDstRgb);
			int oldSrcA = GL.GetInteger(GetPName.BlendSrcAlpha), oldDstA = GL.GetInteger(GetPName.BlendDstAlpha);
			float oldClearDepth = GL.GetFloat(GetPName.DepthClearValue);
			bool oldBlend = GL.IsEnabled(EnableCap.Blend), oldDepth = GL.IsEnabled(EnableCap.DepthTest), oldCull = GL.IsEnabled(EnableCap.CullFace);
			try
			{
				Setup();
				if (dirty)
				{
					Redraw();
					Upload();
					dirty = false;
				}
				// the game's eyes use 0..1 depth (reversed); the panel's own matrices are OpenGL's usual -1..1
				GL.ClipControl(ClipOrigin.LowerLeft, ClipDepthMode.NegativeOneToOne);
				GL.UseProgram(program);
				GL.BindVertexArray(vao);
				GL.ActiveTexture(TextureUnit.Texture0);
				GL.Disable(EnableCap.CullFace);
				GL.Enable(EnableCap.Blend);
				GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.OneMinusSrcAlpha, BlendingFactorSrc.One, BlendingFactorDest.OneMinusSrcAlpha);
				// the cab, dimmed: a dark sheet over the whole eye
				GL.Disable(EnableCap.DepthTest);
				double[] identity = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
				Quad(identity, Model(new[] { -1.0, -1.0, 0.0 }, new[] { 2.0, 0, 0 }, new[] { 0, 2.0, 0 }), false, 0.02f, 0.03f, 0.05f, 0.72f);
				GL.Enable(EnableCap.DepthTest);
				GL.DepthFunc(DepthFunction.Lequal);
				GL.DepthMask(true);
				GL.ClearDepth(1.0);
				GL.Clear(ClearBufferMask.DepthBufferBit);
				session.GetEyePose(eye, out double ex, out double ey, out double ez, out double qx, out double qy, out double qz, out double qw);
				session.GetEyeFov(eye, out double tl, out double tr, out double tu, out double td);
				double[] viewProj = Multiply(Projection(tl, tr, tu, td, 0.05, 100.0), View(ex, ey, ez, qx, qy, qz, qw));
				PanelInEye(viewProj, ex, ey, ez, -1.0, session.Input);
			}
			finally
			{
				GL.ClipControl(ClipOrigin.LowerLeft, ClipDepthMode.ZeroToOne);
				GL.UseProgram(oldProgram);
				GL.ActiveTexture((TextureUnit)oldActive);
				GL.BindTexture(TextureTarget.Texture2D, oldTexture);
				GL.BindVertexArray(oldVao);
				GL.BindBuffer(BufferTarget.ArrayBuffer, oldBuffer);
				GL.DepthFunc((DepthFunction)oldDepthFunc);
				GL.DepthMask(oldDepthMask);
				GL.BlendFuncSeparate((BlendingFactorSrc)oldSrc, (BlendingFactorDest)oldDst, (BlendingFactorSrc)oldSrcA, (BlendingFactorDest)oldDstA);
				GL.ClearDepth(oldClearDepth);
				if (oldBlend) GL.Enable(EnableCap.Blend); else GL.Disable(EnableCap.Blend);
				if (oldDepth) GL.Enable(EnableCap.DepthTest); else GL.Disable(EnableCap.DepthTest);
				if (oldCull) GL.Enable(EnableCap.CullFace); else GL.Disable(EnableCap.CullFace);
			}
		}

		/// <summary>The panel's picture as it would be drawn now (the self-test saves it).</summary>
		internal static Bitmap Picture()
		{
			Redraw();
			return picture;
		}

		// ---- the lists and the choices ----

		private static void LoadChoices()
		{
			string lastTrain = "", lastRoute = "", role = "";
			try
			{
				if (File.Exists(SettingsPath))
				{
					foreach (string line in File.ReadAllLines(SettingsPath))
					{
						int eq = line.IndexOf('=');
						if (eq <= 0 || line.TrimStart().StartsWith(";")) continue;
						string key = line.Substring(0, eq).Trim().ToLowerInvariant(), value = line.Substring(eq + 1).Trim().Trim('"');
						switch (key)
						{
							case "trainfolder": trainFolder = value; break;
							case "routefolder": routeFolder = value; break;
							case "train": lastTrain = value; break;
							case "route": lastRoute = value; break;
							case "role": role = value; break;
						}
					}
				}
			}
			catch (Exception ex)
			{
				Log("could not read vrmenu.cfg: " + ex.Message);
			}
			if (givenTrain.Length > 0)
			{
				lastTrain = givenTrain;
				trainFolder = Path.GetDirectoryName(givenTrain.TrimEnd('\\', '/')) ?? "";
			}
			if (givenRoute.Length > 0)
			{
				lastRoute = givenRoute;
				routeFolder = FolderOfRoute(givenRoute);
			}
			if (VrConductor.Requested) role = "conductor";
			else if (VrAiConductor.Requested) role = "aiconductor";
			// (kept as you wrote them: a folder on a drive that isn't plugged in today is still yours tomorrow)
			savedTrainFolder = trainFolder;
			savedRouteFolder = routeFolder;
			gone = "";
			if (trainFolder.Length > 0 && !Directory.Exists(trainFolder)) gone = "Your train folder isn't there: " + trainFolder + ".  ";
			if (routeFolder.Length > 0 && !Directory.Exists(routeFolder)) gone += "Your route folder isn't there: " + routeFolder + ".";
			if (gone.Length > 0) Log(gone + " (" + SettingsPath + ")");
			// folders not set: the ones of the last /train and /route, or OpenBVE's own
			if (string.IsNullOrEmpty(trainFolder) || !Directory.Exists(trainFolder))
			{
				trainFolder = !string.IsNullOrEmpty(lastTrain) && Directory.Exists(lastTrain) ? Path.GetDirectoryName(lastTrain.TrimEnd('\\', '/')) : Program.FileSystem.InitialTrainFolder;
			}
			if (string.IsNullOrEmpty(routeFolder) || !Directory.Exists(routeFolder))
			{
				routeFolder = !string.IsNullOrEmpty(lastRoute) && File.Exists(lastRoute) ? Path.GetDirectoryName(lastRoute) : Program.FileSystem.InitialRouteFolder;
			}
			chosenTrain = lastTrain;
			chosenRoute = lastRoute;
			conductor = string.Equals(role, "conductor", StringComparison.OrdinalIgnoreCase);
			aiConductor = string.Equals(role, "aiconductor", StringComparison.OrdinalIgnoreCase);
		}

		private static string chosenTrain = "", chosenRoute = "";
		private static string savedTrainFolder = "", savedRouteFolder = "", gone = "", givenTrain = "", givenRoute = "";

		/// <summary>A train or a route on the command line without the other one (none given, or it isn't there): the menu
		/// opens with it picked, and says what's missing.</summary>
		internal static void Given(string trainPath, string routePath, string missing)
		{
			givenTrain = trainPath ?? "";
			givenRoute = routePath ?? "";
			if (missing.Length > 0) Problem = missing;
		}

		/// <summary>Remembers a game started from the command line (/train, /route, /vrrole: driver, conductor or aiconductor), for the menu next time.</summary>
		internal static void RememberCommandLine(string trainPath, string routePath, string role)
		{
			if (string.IsNullOrEmpty(trainPath) || string.IsNullOrEmpty(routePath)) return;
			try
			{
				LoadChoices();
				savedTrainFolder = trainFolder = Path.GetDirectoryName(trainPath.TrimEnd('\\', '/')) ?? "";
				savedRouteFolder = routeFolder = FolderOfRoute(routePath);
				chosenTrain = trainPath;
				chosenRoute = routePath;
				conductor = role == "conductor";
				aiConductor = role == "aiconductor";
				Write();
			}
			catch (Exception ex)
			{
				Log("could not remember the train and route: " + ex.Message);
			}
		}

		/// <summary>The route folder for a route file: its own folder, or its parent if it's in a subfolder of a
		/// "Route" folder (OpenBVE's usual layout).</summary>
		private static string FolderOfRoute(string routePath)
		{
			string folder = Path.GetDirectoryName(routePath);
			string parent = Path.GetDirectoryName(folder ?? "");
			if (!string.IsNullOrEmpty(parent) && string.Equals(Path.GetFileName(parent), "Route", StringComparison.OrdinalIgnoreCase)) return parent;
			return folder ?? "";
		}

		private static void SaveChoices()
		{
			chosenTrain = train >= 0 ? trains[train].Path : chosenTrain;
			chosenRoute = route >= 0 ? routes[route].Path : chosenRoute;
			Write();
		}

		private static string unsaved = ""; // why the last choices couldn't be written
		private static void Write()
		{
			unsaved = "";
			try
			{
				File.WriteAllText(SettingsPath,
					"; OpenBVE VR start menu: where the lists come from, and the last choices\r\n" +
					"trainFolder=" + (savedTrainFolder.Length > 0 ? savedTrainFolder : trainFolder) + "\r\nrouteFolder=" + (savedRouteFolder.Length > 0 ? savedRouteFolder : routeFolder) + "\r\ntrain=" + chosenTrain + "\r\nroute=" + chosenRoute +
					"\r\nrole=" + (conductor ? "conductor" : aiConductor ? "aiconductor" : "driver") + "\r\n");
			}
			catch (Exception ex)
			{
				unsaved = ex.Message;
				Log("could not save vrmenu.cfg: " + ex.Message);
			}
		}

		/// <summary>What's in a folder, or nothing if Windows won't say (a folder that isn't yours: one of those stopped the
		/// game before the menu came up, every time).</summary>
		private static string[] Listed(Func<string, string[]> list, string folder)
		{
			try
			{
				return list(folder);
			}
			catch (Exception ex)
			{
				Log("left out " + folder + ": " + ex.Message);
				return new string[0];
			}
		}

		private static void ListTrains()
		{
			trains.Clear();
			if (string.IsNullOrEmpty(trainFolder) || !Directory.Exists(trainFolder)) return;
			foreach (string dir in Listed(Directory.GetDirectories, trainFolder))
			{
				if (!File.Exists(Path.Combine(dir, "train.dat")) && !File.Exists(Path.Combine(dir, "train.xml"))) continue;
				string name = Path.GetFileName(dir);
				string xml = VrCabKit.Find(dir);
				bool hasKit = xml != null;
				bool hasConductor = false;
				try
				{
					hasConductor = hasKit && File.ReadAllText(xml).Contains("<Conductor");
				}
				catch
				{
					// leave it off
				}
				trains.Add(new Entry { Name = name, Path = dir, Kit = hasKit, Conductor = hasConductor, Flat = !hasKit && FlatCab(dir) });
			}
			// trains made for VR first, then by name
			trains.Sort((a, b) => a.Kit != b.Kit ? (a.Kit ? -1 : 1) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
			train = trains.FindIndex(e => SamePath(e.Path, chosenTrain));
			if (train < 0 && trains.Count > 0) train = 0;
			trainTop = Math.Max(0, Math.Min(train - Rows / 2, trains.Count - Rows));
		}

		/// <summary>A cab that's only a flat picture (panel2.cfg, panel.cfg)? There are no handles in it to take.</summary>
		private static bool FlatCab(string dir)
		{
			foreach (string file in new[] { "train.xml", "panel.xml", "panel.animated", "panel.animated.xml" })
			{
				if (File.Exists(Path.Combine(dir, file))) return false;
			}
			return true;
		}

		private static void ListRoutes()
		{
			routes.Clear();
			if (string.IsNullOrEmpty(routeFolder) || !Directory.Exists(routeFolder)) return;
			AddRoutes(routeFolder, "");
			foreach (string dir in Listed(Directory.GetDirectories, routeFolder))
			{
				AddRoutes(dir, Path.GetFileName(dir) + " / ");
			}
			routes.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
			route = routes.FindIndex(e => SamePath(e.Path, chosenRoute));
			if (route < 0 && routes.Count > 0) route = 0;
			routeTop = Math.Max(0, Math.Min(route - Rows / 2, routes.Count - Rows));
		}

		private static void AddRoutes(string folder, string prefix)
		{
			foreach (string file in Listed(Directory.GetFiles, folder))
			{
				string ext = Path.GetExtension(file).ToLowerInvariant();
				if (ext != ".csv" && ext != ".rw") continue;
				routes.Add(new Entry { Name = prefix + Path.GetFileNameWithoutExtension(file), Path = file });
			}
		}

		private static bool SamePath(string a, string b)
		{
			try
			{
				return !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
				       string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
			}
			catch (Exception)
			{
				return false; // not a path at all (vrmenu.cfg can be written by hand)
			}
		}

		// ---- pointing and choosing ----

		/// <summary>Reads the controllers: where each points on the panel, the trigger, the stick, the grip. Returns what
		/// was clicked this frame.</summary>
		private static Hit Interact(out int index)
		{
			index = -1;
			VrInput input = session.Input;
			session.GetEyePose(0, out double lx, out double ly, out double lz, out double ax, out double ay, out double az, out double aw);
			session.GetEyePose(1, out double rx, out double ry, out double rz, out double bx, out double by, out double bz, out double bw);
			VrRenderer.HalfWay(ax, ay, az, aw, bx, by, bz, bw, out double qx, out double qy, out double qz, out double qw); // (some headsets' displays point outward)
			double[] head = { 0.5 * (lx + rx), 0.5 * (ly + ry), 0.5 * (lz + rz) };
			if (!placed)
			{
				Place(head, qx, qy, qz, qw);
			}
			hover = Hit.None;
			hoverIndex = -1;
			if (input == null || !input.Ready) return Hit.None;
			Hit clicked = Hit.None;
			double dt = session.DisplayPeriodMs > 1.0 ? Math.Min(0.05, session.DisplayPeriodMs / 1000.0) : 1.0 / 72.0;
			for (int h = 0; h < 2; h++)
			{
				VrHandState s = input.Hand(h);
				if (!s.PoseValid) continue;
				// either grip: the panel back in front of you
				if (s.Grip > 0.8 && gripArmed[h])
				{
					gripArmed[h] = false;
					Place(head, qx, qy, qz, qw);
				}
				else if (s.Grip < 0.4)
				{
					gripArmed[h] = true;
				}
				if (s.Trigger > 0.75 && armed[h]) activeHand = h;
				if (!Ray(s, out double[] o, out double[] d, out double px, out double py)) continue;
				if (h != activeHand && !(s.Trigger > 0.75)) continue;
				Hit at = HitTest(px, py, out int i);
				hover = at;
				hoverIndex = i;
				// the trigger chooses (once each pull)
				if (s.Trigger > 0.75 && armed[h])
				{
					armed[h] = false;
					if (pageClock.IsRunning && pageClock.Elapsed.TotalSeconds < PageSettles) continue;
					clicked = at;
					index = i;
					input.Vibrate(h, 0.5f, 0.02);
					Choose(at, i);
				}
				// the stick scrolls the list pointed at
				double sy = Math.Abs(s.StickY) > 0.5 ? s.StickY : 0.0;
				if (sy != 0.0)
				{
					scrollWait -= dt;
					if (scrollWait <= 0.0)
					{
						scrollWait = 0.12;
						int step = sy > 0 ? -1 : 1;
						if (at == Hit.Train || at == Hit.TrainUp || at == Hit.TrainDown) Scroll(ref trainTop, trains.Count, step);
						else if (at == Hit.Route || at == Hit.RouteUp || at == Hit.RouteDown) Scroll(ref routeTop, routes.Count, step);
					}
				}
				else
				{
					scrollWait = 0.0;
				}
			}
			for (int h = 0; h < 2; h++)
			{
				if (input.Hand(h).Trigger < 0.4) armed[h] = true;
			}
			return clicked;
		}

		private static void Choose(Hit at, int i)
		{
			switch (at)
			{
				case Hit.Train:
					train = i;
					if (!trains[i].Conductor) conductor = aiConductor = false;
					break;
				case Hit.Route:
					route = i;
					break;
				case Hit.TrainUp: Scroll(ref trainTop, trains.Count, -Rows + 1); break;
				case Hit.TrainDown: Scroll(ref trainTop, trains.Count, Rows - 1); break;
				case Hit.RouteUp: Scroll(ref routeTop, routes.Count, -Rows + 1); break;
				case Hit.RouteDown: Scroll(ref routeTop, routes.Count, Rows - 1); break;
				case Hit.Driver:
					conductor = aiConductor = false;
					break;
				case Hit.Conductor:
					if (train >= 0 && trains[train].Conductor) { conductor = true; aiConductor = false; }
					break;
				case Hit.AiConductor:
					if (train >= 0 && trains[train].Conductor) { aiConductor = true; conductor = false; }
					break;
				case Hit.Settings:
					settingsFrom = Shown;
					Shown = Page.Settings;
					pageClock.Restart();
					Log("settings.");
					break;
				case Hit.Done:
					Shown = settingsFrom;
					pageClock.Restart();
					break;
				case Hit.Less:
				case Hit.More:
					if (i < 0 || i >= VrSettings.All.Count) return;
					VrSettings.Setting setting = VrSettings.All[i];
					setting.Step(at == Hit.More ? 1 : -1);
					VrSettings.Save();
					Log("setting: " + setting.Name + " " + setting.Value() + ".");
					break;
				default:
					return;
			}
			dirty = true;
		}

		private static void Scroll(ref int top, int count, int step)
		{
			int was = top;
			top = Math.Max(0, Math.Min(Math.Max(0, count - Rows), top + step));
			if (top != was) dirty = true;
		}

		internal static Hit HitTest(double px, double py, out int index)
		{
			index = -1;
			int x = (int)px, y = (int)py;
			if (Shown == Page.Settings)
			{
				for (int i = 0; i < VrSettings.All.Count; i++)
				{
					if (Inside(LessButton(i), x, y)) { index = i; return Hit.Less; }
					if (Inside(MoreButton(i), x, y)) { index = i; return Hit.More; }
				}
				return Inside(DoneButton, x, y) ? Hit.Done : Hit.None;
			}
			if (Shown == Page.Pause)
			{
				if (Inside(ResumeButton, x, y)) return Hit.Resume;
				if (Inside(PauseSettingsButton, x, y)) return Hit.Settings;
				if (Inside(ToMenuButton, x, y)) return Hit.ToMenu;
				if (Inside(QuitGameButton, x, y)) return Hit.QuitGame;
				return Hit.None;
			}
			if (Inside(SettingsButton, x, y)) return Hit.Settings;
			if (Inside(TrainList, x, y))
			{
				int i = trainTop + (y - TrainList.Top) / RowHeight;
				if (i < trains.Count) { index = i; return Hit.Train; }
				return Hit.None;
			}
			if (Inside(RouteList, x, y))
			{
				int i = routeTop + (y - RouteList.Top) / RowHeight;
				if (i < routes.Count) { index = i; return Hit.Route; }
				return Hit.None;
			}
			if (Inside(UpArrow(TrainList), x, y)) return Hit.TrainUp;
			if (Inside(DownArrow(TrainList), x, y)) return Hit.TrainDown;
			if (Inside(UpArrow(RouteList), x, y)) return Hit.RouteUp;
			if (Inside(DownArrow(RouteList), x, y)) return Hit.RouteDown;
			if (Inside(DriverButton, x, y)) return Hit.Driver;
			if (Inside(ConductorButton, x, y)) return Hit.Conductor;
			if (Inside(AiConductorButton, x, y)) return Hit.AiConductor;
			if (Inside(StartButton, x, y)) return Hit.Start;
			if (Inside(QuitButton, x, y)) return Hit.Quit;
			return Hit.None;
		}

		private static bool Inside(Rectangle r, int x, int y) => x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;
		private static Rectangle UpArrow(Rectangle list) => new Rectangle(list.Right + 6, list.Top, 38, 60);
		private static Rectangle DownArrow(Rectangle list) => new Rectangle(list.Right + 6, list.Bottom - 60, 38, 60);
		private static Rectangle SettingRow(int i) => new Rectangle(SetLeft(i), SetTop + i % SetRows * SetRow, SetWide, SetRow - 10);
		private static int SetLeft(int i) => i < SetRows ? 40 : W - 40 - SetWide;
		/// <summary>Self-test: each setting has a place of its own on the page (two columns of SetRows).</summary>
		internal static bool SettingsFit => VrSettings.All.Count <= 2 * SetRows && SettingRow(SetRows - 1).Bottom < DoneButton.Top;
		private static Rectangle LessButton(int i) => new Rectangle(SetLeft(i) + 390, SetTop + i % SetRows * SetRow + 9, 90, SetRow - 28);
		private static Rectangle ValueBox(int i) => new Rectangle(SetLeft(i) + 488, SetTop + i % SetRows * SetRow + 9, 256, SetRow - 28);
		private static Rectangle MoreButton(int i) => new Rectangle(SetLeft(i) + 752, SetTop + i % SetRows * SetRow + 9, 90, SetRow - 28);

		/// <summary>The middle of a button (picture pixels), for the self-test's clicks.</summary>
		internal static bool Centre(Hit what, int index, out double px, out double py)
		{
			Rectangle r;
			switch (what)
			{
				case Hit.Less: r = LessButton(index); break;
				case Hit.More: r = MoreButton(index); break;
				case Hit.Done: r = DoneButton; break;
				case Hit.Resume: r = ResumeButton; break;
				case Hit.Settings: r = Shown == Page.Pause ? PauseSettingsButton : SettingsButton; break;
				case Hit.ToMenu: r = ToMenuButton; break;
				case Hit.QuitGame: r = QuitGameButton; break;
				case Hit.Start: r = StartButton; break;
				case Hit.Quit: r = QuitButton; break;
				case Hit.Driver: r = DriverButton; break;
				case Hit.Conductor: r = ConductorButton; break;
				case Hit.AiConductor: r = AiConductorButton; break;
				case Hit.TrainUp: r = UpArrow(TrainList); break;
				case Hit.TrainDown: r = DownArrow(TrainList); break;
				case Hit.RouteUp: r = UpArrow(RouteList); break;
				case Hit.RouteDown: r = DownArrow(RouteList); break;
				case Hit.Train when index >= trainTop && index < Math.Min(trains.Count, trainTop + Rows): r = new Rectangle(TrainList.Left, TrainList.Top + (index - trainTop) * RowHeight, TrainList.Width, RowHeight); break;
				case Hit.Route when index >= routeTop && index < Math.Min(routes.Count, routeTop + Rows): r = new Rectangle(RouteList.Left, RouteList.Top + (index - routeTop) * RowHeight, RouteList.Width, RowHeight); break;
				default: px = py = -1; return false;
			}
			px = r.Left + r.Width / 2.0;
			py = r.Top + r.Height / 2.0;
			return true;
		}

		/// <summary>The self-test: the lists and the last choices, from folders made for it (one of them may not be read), with
		/// paths in quotes and with nonsense; and each button is where a click on it is taken (DESIGN §17.44).</summary>
		internal static void SelfTest(Action<bool, string> check)
		{
			var keep = (trainFolder, routeFolder, savedTrainFolder, savedRouteFolder, chosenTrain, chosenRoute);
			var keep2 = (gone, givenTrain, givenRoute, conductor, aiConductor, Shown);
			string root = Path.Combine(Path.GetTempPath(), "openbve-vr-menu-" + Process.GetCurrentProcess().Id);
			string trainsAt = Path.Combine(root, "Train"), routesAt = Path.Combine(root, "Route"), shut = Path.Combine(routesAt, "Not yours");
			string was = File.Exists(SettingsPath) ? File.ReadAllText(SettingsPath) : null;
			var rule = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
			void Shut(bool on)
			{
				var rights = Directory.GetAccessControl(shut);
				if (on) rights.AddAccessRule(rule); else rights.RemoveAccessRule(rule);
				Directory.SetAccessControl(shut, rights);
			}
			try
			{
				givenTrain = givenRoute = "";
				string a = Path.Combine(trainsAt, "A train"), second = Path.Combine(Path.Combine(routesAt, "Sub"), "Second.csv");
				foreach (string d in new[] { a, Path.Combine(trainsAt, "Not a train"), Path.GetDirectoryName(second), shut }) Directory.CreateDirectory(d);
				File.WriteAllText(Path.Combine(a, "train.dat"), "OPENBVE");
				File.WriteAllText(Path.Combine(routesAt, "First.csv"), "");
				File.WriteAllText(second, "");
				Shut(true);
				string wrong = "";
				void Try(string what, string text, Func<bool> right)
				{
					try
					{
						File.WriteAllText(SettingsPath, text);
						trainFolder = routeFolder = "";
						LoadChoices();
						ListTrains();
						ListRoutes();
						if (!right()) wrong += " " + what + " (" + trains.Count + " trains, " + routes.Count + " routes, " + train + ", " + route + ");";
					}
					catch (Exception ex)
					{
						wrong += " " + what + ": " + ex.GetType().Name + ";";
					}
				}
				string folders = "trainFolder=\"" + trainsAt + "\"\r\nrouteFolder=" + routesAt + "\r\n";
				Try("quotes and a folder that may not be read", folders + "train=\"" + a + "\\\"\r\nroute=\"" + second.ToUpperInvariant() + "\"\r\n", () => trains.Count == 1 && train == 0 && routes.Count == 2 && route == 1);
				Try("nonsense for a path", folders + "train=C:\\a|b<c>\"d?\r\nroute=::::*\r\n=\r\n\0\0\0", () => trains.Count == 1 && train == 0 && routes.Count == 2 && route == 0);
				Try("folders that aren't there", "trainFolder=Q:\\nowhere\r\nrouteFolder=C:\\nowhere|at all\r\ntrain=" + a + "\r\nroute=" + second, () => trains.Count == 1 && train == 0 && routes.Count == 1 && route == 0);
				check(wrong.Length == 0, "the start menu's lists and last choices take a folder that may not be read, quotes, nonsense and folders that are gone" + (wrong.Length > 0 ? ":" + wrong : "") + ".");
				int n = 0;
				string off = "";
				foreach (Page page in new[] { Page.Start, Page.Settings, Page.Pause })
				{
					Shown = page;
					foreach (Hit h in Enum.GetValues(typeof(Hit)))
					{
						bool own = page == Page.Start ? h != Hit.None && h < Hit.Less : page == Page.Settings ? h == Hit.Less || h == Hit.More || h == Hit.Done : h >= Hit.Resume || h == Hit.Settings;
						if (!own) continue;
						for (int i = 0; i < (h == Hit.Less || h == Hit.More ? VrSettings.All.Count : 1); i++)
						{
							if (!Centre(h, i, out double px, out double py)) { if (h != Hit.Train && h != Hit.Route) off += " " + h; continue; }
							n++;
							if (HitTest(px, py, out _) != h || px < 0 || py < 0 || px >= W || py >= H) off += " " + h + (h == Hit.Less || h == Hit.More ? " " + VrSettings.All[i].Name : "");
						}
					}
				}
				check(off.Length == 0, "each of the panel's " + n + " buttons is where a click on it is taken" + (off.Length > 0 ? ", but not" + off : "") + ".");
				string problem = Problem;
				Shown = Page.Start;
				gone = Problem = "";
				bool Red()
				{
					Color c = Picture().GetPixel(42, 962);
					return c.R > 60 && c.G < 50;
				}
				bool quiet = !Red();
				Problem = "The route could not be loaded.";
				check(quiet && Red(), "back at the start menu, what went wrong is on the panel, in red.");
				Problem = problem;
			}
			finally
			{
				try { Shut(false); Directory.Delete(root, true); } catch (Exception ex) { Log("could not take away " + root + ": " + ex.Message); }
				if (was != null) File.WriteAllText(SettingsPath, was); else File.Delete(SettingsPath);
				(trainFolder, routeFolder, savedTrainFolder, savedRouteFolder, chosenTrain, chosenRoute) = keep;
				(gone, givenTrain, givenRoute, conductor, aiConductor, Shown) = keep2;
				trains.Clear();
				routes.Clear();
				train = route = -1;
				trainTop = routeTop = 0;
			}
		}

		/// <summary>Where a point of the panel's picture is in the play space (the stress test points at it).</summary>
		internal static void PanelPoint(double px, double py, out OpenBveApi.Math.Vector3 point)
		{
			double u = (px / W - 0.5) * PanelWidth, v = (0.5 - py / H) * PanelHeight;
			point = new OpenBveApi.Math.Vector3(centre[0] + right[0] * u, centre[1] + v, centre[2] + right[2] * u);
		}

		/// <summary>Where this hand's laser meets the panel now (picture pixels), if it does: for the stress test.</summary>
		internal static bool PointedAt(int h, out double px, out double py)
		{
			px = py = -1;
			VrInput input = session?.Input;
			return input != null && input.Ready && Ray(input.Hand(h), out _, out _, out px, out py);
		}

		/// <summary>The rectangle (picture pixels) of what's pointed at, for the highlight.</summary>
		private static Rectangle HoverRect()
		{
			switch (hover)
			{
				case Hit.Train: return new Rectangle(TrainList.Left, TrainList.Top + (hoverIndex - trainTop) * RowHeight, TrainList.Width, RowHeight);
				case Hit.Route: return new Rectangle(RouteList.Left, RouteList.Top + (hoverIndex - routeTop) * RowHeight, RouteList.Width, RowHeight);
				case Hit.TrainUp: return UpArrow(TrainList);
				case Hit.TrainDown: return DownArrow(TrainList);
				case Hit.RouteUp: return UpArrow(RouteList);
				case Hit.RouteDown: return DownArrow(RouteList);
				case Hit.Driver: return DriverButton;
				case Hit.Conductor: return ConductorButton;
				case Hit.AiConductor: return AiConductorButton;
				case Hit.Start: return StartButton;
				case Hit.Quit: return QuitButton;
				case Hit.Settings: return Shown == Page.Pause ? PauseSettingsButton : SettingsButton;
				case Hit.Less: return LessButton(hoverIndex);
				case Hit.More: return MoreButton(hoverIndex);
				case Hit.Done: return DoneButton;
				case Hit.Resume: return ResumeButton;
				case Hit.ToMenu: return ToMenuButton;
				case Hit.QuitGame: return QuitGameButton;
				default: return Rectangle.Empty;
			}
		}

		/// <summary>Puts the panel PanelDistance in front of the head, level, facing it.</summary>
		private static void Place(double[] head, double qx, double qy, double qz, double qw)
		{
			Rotate(qx, qy, qz, qw, 0, 0, -1, out double fx, out _, out double fz);
			double len = Math.Sqrt(fx * fx + fz * fz);
			if (len < 1e-6) { fx = 0; fz = -1; len = 1; }
			fx /= len; fz /= len;
			centre = new[] { head[0] + fx * PanelDistance, head[1] - 0.15, head[2] + fz * PanelDistance };
			facing = new[] { -fx, 0.0, -fz };
			right = new[] { -fz, 0.0, fx }; // forward (fx, fz) turned a quarter to the right (x right, z back)
			placed = true;
		}

		/// <summary>The hand's laser: from the controller, straight ahead of the fist; where it meets the panel (picture
		/// pixels), if it does.</summary>
		private static bool Ray(VrHandState s, out double[] origin, out double[] dir, out double px, out double py)
		{
			double dx, dy, dz;
			if (s.AimValid)
			{
				// the runtime's pointing pose: the ray Meta's own menus use (the grip's own forward runs along the
				// handle, tipped well down from where you point)
				origin = new[] { s.Ax, s.Ay, s.Az };
				Rotate(s.AQx, s.AQy, s.AQz, s.AQw, 0, 0, -1, out dx, out dy, out dz);
			}
			else
			{
				origin = new[] { s.Px, s.Py, s.Pz };
				Rotate(s.Qx, s.Qy, s.Qz, s.Qw, 0, -0.64, -0.77, out dx, out dy, out dz);
			}
			dir = new[] { dx, dy, dz };
			px = py = -1;
			double denom = dx * facing[0] + dy * facing[1] + dz * facing[2];
			if (denom > -1e-6) return false; // pointing away from the panel's face
			double t = ((centre[0] - origin[0]) * facing[0] + (centre[1] - origin[1]) * facing[1] + (centre[2] - origin[2]) * facing[2]) / denom;
			if (t <= 0) return false;
			double hx = origin[0] + dx * t - centre[0], hy = origin[1] + dy * t - centre[1], hz = origin[2] + dz * t - centre[2];
			double u = (hx * right[0] + hz * right[2]) / PanelWidth + 0.5;
			double v = 0.5 - hy / PanelHeight;
			if (u < 0 || u > 1 || v < 0 || v > 1) return false;
			px = u * W;
			py = v * H;
			return true;
		}

		// ---- the picture ----

		private static readonly Color Back = Color.FromArgb(255, 24, 28, 36), Panel = Color.FromArgb(255, 36, 42, 54), Line = Color.FromArgb(255, 70, 80, 98);
		private static readonly Color Text = Color.FromArgb(255, 232, 236, 242), Dim = Color.FromArgb(255, 140, 150, 166), Accent = Color.FromArgb(255, 70, 150, 255);
		private static readonly Color Go = Color.FromArgb(255, 40, 160, 90), Stop = Color.FromArgb(255, 150, 60, 60), Warn = Color.FromArgb(255, 255, 130, 110);

		private static void Redraw()
		{
			if (picture == null) picture = new Bitmap(W, H, GdiPixelFormat.Format32bppArgb);
			using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(picture))
			{
				g.SmoothingMode = SmoothingMode.AntiAlias;
				g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
				g.Clear(Back);
				using (Font title = new Font("Segoe UI", 34, FontStyle.Bold, GraphicsUnit.Pixel))
				using (Font head = new Font("Segoe UI", 28, FontStyle.Bold, GraphicsUnit.Pixel))
				using (Font row = new Font("Segoe UI", 24, FontStyle.Regular, GraphicsUnit.Pixel))
				using (Font small = new Font("Segoe UI", 19, FontStyle.Regular, GraphicsUnit.Pixel))
				using (Font big = new Font("Segoe UI", 44, FontStyle.Bold, GraphicsUnit.Pixel))
				{
					if (loadingText.Length > 0)
					{
						Centred(g, "Loading", title, Dim, new Rectangle(0, 330, W, 60));
						Centred(g, loadingText, head, Text, new Rectangle(60, 400, W - 120, 60));
						Centred(g, loadingNote, small, Dim, new Rectangle(0, 600, W, 40));
						return;
					}
					if (Shown == Page.Settings)
					{
						DrawSettings(g, title, head, row, small);
						return;
					}
					if (Shown == Page.Pause)
					{
						DrawPause(g, title, head, row, small, big);
						return;
					}
					g.DrawString("OpenBVE VR", title, Brush(Text), 40, 34);
					g.DrawString("Point with a controller and pull the trigger to choose.  Stick: scroll.  Grip: panel in front of you.", small, Brush(Dim), 330, 46);
					g.DrawString("Train", head, Brush(Text), TrainList.Left, 112);
					g.DrawString("Route", head, Brush(Text), RouteList.Left, 112);
					g.DrawString("Mode", head, Brush(Text), DriverButton.Left, 112);
					DrawList(g, trains, TrainList, trainTop, train, row, small, true);
					DrawList(g, routes, RouteList, routeTop, route, row, small, false);
					Folder(g, trainFolder, TrainList, small);
					Folder(g, routeFolder, RouteList, small);
					string wrong = (Problem + "  " + gone).Trim();
					if (wrong.Length > 0)
					{
						// what went wrong last time, or a folder that isn't there
						Rectangle box = new Rectangle(34, 934, 1326, 58);
						Fill(g, box, Color.FromArgb(255, 78, 32, 32), 8);
						g.DrawString(wrong, small, Brush(Color.White), new RectangleF(box.Left + 12, box.Top + 4, box.Width - 24, box.Height - 4), new StringFormat { Trimming = StringTrimming.EllipsisCharacter });
					}

					bool canConductor = train >= 0 && trains[train].Conductor;
					Button(g, DriverButton, "Driver", head, !conductor && !aiConductor, true);
					Button(g, AiConductorButton, "Driver + AI conductor", head, aiConductor, canConductor);
					Button(g, ConductorButton, "Conductor", head, conductor, canConductor);
					string about = conductor
						? "You work the doors from the conductor's cab in the middle of the train. The AI drives."
						: aiConductor
							? "You drive. The AI conductor works the doors and buzzes you twice when ready: buzz back twice on the cab's BUZZER, then go."
							: "You drive from the cab: the handle, the doors, the horn.";
					if (!canConductor && train >= 0) about += "\r\n\r\nThe conductor modes: this train has no conductor's panel yet.";
					if (train >= 0 && trains[train].Flat) about = "This train's cab is only a flat picture: you need the keyboard to drive it.\r\n\r\nTo drive by hand, pick a train marked VR.";
					else if (train >= 0 && !trains[train].Kit) about += "\r\n\r\nThis train has no VR kit: its handles should work by hand, its cab's buttons won't.";
					g.DrawString(about, small, Brush(Dim), new RectangleF(DriverButton.Left, 460, DriverButton.Width, 190));
					Button(g, SettingsButton, "Settings", head, false, true);

					bool ready = train >= 0 && route >= 0;
					Fill(g, StartButton, ready ? Go : Line, 14);
					Centred(g, "Start", big, ready ? Color.White : Dim, StartButton);
					Fill(g, QuitButton, Panel, 10);
					g.DrawPath(new Pen(Stop, 2), Round(QuitButton, 10));
					Centred(g, "Quit", head, Dim, QuitButton);
				}
			}
		}

		private static void DrawSettings(System.Drawing.Graphics g, Font title, Font head, Font row, Font small)
		{
			g.DrawString("Settings", title, Brush(Text), 40, 34);
			g.DrawString("Point and pull the trigger on  <  or  >  to change a setting. Each change is saved straight away.", small, Brush(Dim), 260, 46);
			for (int i = 0; i < VrSettings.All.Count; i++)
			{
				VrSettings.Setting st = VrSettings.All[i];
				Rectangle r = SettingRow(i);
				Fill(g, r, i % SetRows % 2 == 0 ? Panel : Color.FromArgb(255, 30, 35, 46), 10);
				g.DrawString(st.Name, head, Brush(Text), r.Left + 20, r.Top + 3);
				g.DrawString(st.Note, small, Brush(Dim), r.Left + 20, r.Top + 38);
				Rectangle less = LessButton(i), more = MoreButton(i), value = ValueBox(i);
				Fill(g, less, Line, 10);
				Fill(g, more, Line, 10);
				Centred(g, "<", head, Text, less);
				Centred(g, ">", head, Text, more);
				Fill(g, value, Back, 10);
				Centred(g, st.Value(), head, Color.White, value);
			}
			g.DrawString((VrSettings.SaveFailed.Length > 0 ? "Not saved, so gone the next time: " + VrSettings.VrCfg + ": " + VrSettings.SaveFailed : "Saved in " + VrSettings.VrCfg + ".") +
			             "\r\nFaster drawing, anti-aliasing and headset graphics take effect the next time the game starts.", small, Brush(VrSettings.SaveFailed.Length > 0 ? Warn : Dim),
				new RectangleF(40, DoneButton.Top + 6, 1330, 84));
			Fill(g, DoneButton, Accent, 14);
			Centred(g, "Done", head, Color.White, DoneButton);
		}

		private static void DrawPause(System.Drawing.Graphics g, Font title, Font head, Font row, Font small, Font big)
		{
			Centred(g, "Paused", big, Text, new Rectangle(0, 50, W, 70));
			string trainName = MainLoop.currentResult.TrainFolder ?? chosenTrain, routeName = MainLoop.currentResult.RouteFile ?? chosenRoute;
			string run = Path.GetFileName((trainName ?? "").TrimEnd('\\', '/')) + "  on  " + Path.GetFileNameWithoutExtension(routeName ?? "") + "   ·   " +
			             (VrConductor.Active || VrConductor.Requested ? "conductor" : VrAiConductor.Requested ? "driver + AI conductor" : "driver");
			Centred(g, run, row, Dim, new Rectangle(60, 140, W - 120, 50));
			Fill(g, ResumeButton, Go, 16);
			Centred(g, "Resume", big, Color.White, ResumeButton);
			Button(g, PauseSettingsButton, "Settings", head, false, true);
			bool sure = confirming == Hit.ToMenu;
			Fill(g, ToMenuButton, sure ? Color.FromArgb(255, 170, 120, 30) : Panel, 14);
			if (!sure) g.DrawPath(new Pen(Line, 2), Round(ToMenuButton, 14));
			Centred(g, sure ? "Pull again to leave this run" : "Back to the start menu", head, sure ? Color.White : Text, new Rectangle(ToMenuButton.Left, ToMenuButton.Top + 12, ToMenuButton.Width, 56));
			Centred(g, sure ? "the game starts again at the start menu" : "to pick another train or route", small, sure ? Color.White : Dim, new Rectangle(ToMenuButton.Left, ToMenuButton.Top + 66, ToMenuButton.Width, 40));
			bool sureQuit = confirming == Hit.QuitGame;
			Fill(g, QuitGameButton, sureQuit ? Stop : Panel, 12);
			if (!sureQuit) g.DrawPath(new Pen(Stop, 2), Round(QuitGameButton, 12));
			Centred(g, sureQuit ? "Pull again to quit" : "Quit the game", head, sureQuit ? Color.White : Dim, QuitGameButton);
			Centred(g, "Menu button (left controller): back to the train.   Grip: the panel in front of you.", small, Dim, new Rectangle(0, 860, W, 40));
		}

		private static void DrawList(System.Drawing.Graphics g, List<Entry> list, Rectangle box, int top, int chosen, Font font, Font small, bool tags)
		{
			Fill(g, new Rectangle(box.Left - 6, box.Top - 6, box.Width + 12, box.Height + 12), Panel, 10);
			if (list.Count == 0)
			{
				g.DrawString("(nothing found: set the folder in " + SettingsPath + ")", small, Brush(Dim), new RectangleF(box.Left + 10, box.Top + 10, box.Width - 20, 200));
			}
			StringFormat clip = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center };
			for (int r = 0; r < Rows && top + r < list.Count; r++)
			{
				Entry e = list[top + r];
				Rectangle cell = new Rectangle(box.Left, box.Top + r * RowHeight, box.Width, RowHeight);
				if (top + r == chosen) Fill(g, Rectangle.Inflate(cell, -2, -3), Accent, 8);
				int tagWidth = 0;
				if (tags && (e.Kit || e.Conductor || e.Flat))
				{
					string tag = e.Conductor ? "VR + conductor" : e.Kit ? "VR" : "flat panel";
					SizeF sz = g.MeasureString(tag, small);
					tagWidth = (int)sz.Width + 16;
					Rectangle t = new Rectangle(cell.Right - tagWidth - 6, cell.Top + 12, tagWidth, RowHeight - 24);
					Fill(g, t, top + r == chosen ? Color.FromArgb(255, 30, 90, 190) : Line, 6);
					Centred(g, tag, small, Text, t);
					tagWidth += 10;
				}
				g.DrawString(e.Name, font, Brush(top + r == chosen ? Color.White : Text), new RectangleF(cell.Left + 12, cell.Top, cell.Width - 24 - tagWidth, cell.Height), clip);
			}
			// the arrows and where in the list you are
			Rectangle up = UpArrow(box), down = DownArrow(box);
			bool more = list.Count > Rows;
			Arrow(g, up, true, more && top > 0);
			Arrow(g, down, false, more && top + Rows < list.Count);
			if (more)
			{
				int trackTop = up.Bottom + 6, trackHeight = down.Top - 6 - trackTop;
				int barHeight = Math.Max(30, trackHeight * Rows / list.Count);
				int barTop = trackTop + (trackHeight - barHeight) * top / Math.Max(1, list.Count - Rows);
				Fill(g, new Rectangle(up.Left + 12, barTop, up.Width - 24, barHeight), Line, 6);
			}
		}

		private static void Folder(System.Drawing.Graphics g, string folder, Rectangle box, Font small)
		{
			StringFormat clip = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisPath };
			g.DrawString(folder ?? "", small, Brush(Dim), new RectangleF(box.Left, box.Bottom + 14, box.Width + 44, 30), clip);
		}

		private static void Button(System.Drawing.Graphics g, Rectangle r, string label, Font font, bool on, bool enabled)
		{
			Fill(g, r, on ? Accent : Panel, 12);
			if (!on) g.DrawPath(new Pen(Line, 2), Round(r, 12));
			Centred(g, label, font, enabled ? (on ? Color.White : Text) : Line, r);
		}

		private static void Arrow(System.Drawing.Graphics g, Rectangle r, bool up, bool enabled)
		{
			Fill(g, r, Panel, 8);
			int cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2;
			Point[] tri = up
				? new[] { new Point(cx - 12, cy + 7), new Point(cx + 12, cy + 7), new Point(cx, cy - 9) }
				: new[] { new Point(cx - 12, cy - 7), new Point(cx + 12, cy - 7), new Point(cx, cy + 9) };
			g.FillPolygon(Brush(enabled ? Text : Line), tri);
		}

		private static void Fill(System.Drawing.Graphics g, Rectangle r, Color c, int radius)
		{
			using (GraphicsPath p = Round(r, radius)) g.FillPath(Brush(c), p);
		}

		private static GraphicsPath Round(Rectangle r, int radius)
		{
			GraphicsPath p = new GraphicsPath();
			int d = radius * 2;
			p.AddArc(r.Left, r.Top, d, d, 180, 90);
			p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
			p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
			p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
			p.CloseFigure();
			return p;
		}

		private static void Centred(System.Drawing.Graphics g, string s, Font f, Color c, Rectangle r)
		{
			StringFormat fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
			g.DrawString(s, f, Brush(c), r, fmt);
		}

		private static readonly Dictionary<int, SolidBrush> brushes = new Dictionary<int, SolidBrush>();

		private static SolidBrush Brush(Color c)
		{
			if (!brushes.TryGetValue(c.ToArgb(), out SolidBrush b))
			{
				b = new SolidBrush(c);
				brushes[c.ToArgb()] = b;
			}
			return b;
		}

		/// <summary>/vrmenupreview: the panel's picture to a file, as the menu would first show it.</summary>
		internal static void WritePreview()
		{
			LoadChoices();
			ListTrains();
			ListRoutes();
			hover = Hit.None;
			foreach (Page page in new[] { Page.Start, Page.Settings, Page.Pause })
			{
				Shown = page;
				Redraw();
				string file = page == Page.Start ? PreviewFile : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(PreviewFile)) ?? "", Path.GetFileNameWithoutExtension(PreviewFile) + "-" + page.ToString().ToLowerInvariant() + ".png");
				picture.Save(file, System.Drawing.Imaging.ImageFormat.Png);
			}
			Shown = Page.Start;
			Log("preview written to " + PreviewFile + " and its -settings and -pause pages (" + trains.Count + " train(s), " + routes.Count + " route(s)).");
		}

		// ---- drawing in the headset ----

		/// <summary>Both eyes of the panel. False: the headset's software gave no picture to draw in.</summary>
		private static bool Draw(GameWindow window, bool mirror, double loading)
		{
			bool drawn = true;
			// what the game's renderer may have bound, to put back
			int oldProgram = GL.GetInteger(GetPName.CurrentProgram);
			int oldTexture = GL.GetInteger(GetPName.TextureBinding2D);
			int oldVao = GL.GetInteger(GetPName.VertexArrayBinding);
			int oldBuffer = GL.GetInteger(GetPName.ArrayBufferBinding);
			bool oldBlend = GL.IsEnabled(EnableCap.Blend), oldDepth = GL.IsEnabled(EnableCap.DepthTest), oldCull = GL.IsEnabled(EnableCap.CullFace);
			try
			{
				Setup();
				if (dirty)
				{
					Redraw();
					Upload();
					dirty = false;
				}
				GL.UseProgram(program);
				GL.BindVertexArray(vao);
				GL.ActiveTexture(TextureUnit.Texture0);
				GL.Disable(EnableCap.CullFace);
				GL.Enable(EnableCap.DepthTest);
				GL.DepthFunc(DepthFunction.Lequal);
				GL.DepthMask(true);
				GL.Enable(EnableCap.Blend);
				GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
				VrInput input = session.Input;
				for (int eye = 0; eye < 2; eye++)
				{
					if (session.BindEye(eye) < 0)
					{
						drawn = false;
						break;
					}
					GL.ClearColor(0.05f, 0.06f, 0.08f, 1f);
					GL.ClearDepth(1.0);
					GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
					session.GetEyePose(eye, out double ex, out double ey, out double ez, out double qx, out double qy, out double qz, out double qw);
					session.GetEyeFov(eye, out double tl, out double tr, out double tu, out double td);
					double[] viewProj = Multiply(Projection(tl, tr, tu, td, 0.05, 100.0), View(ex, ey, ez, qx, qy, qz, qw));
					// the floor: a dim square under you, so the room isn't a void
					Quad(viewProj, Model(new[] { -3.0, -1.6, 3.0 }, new[] { 6.0, 0, 0 }, new[] { 0, 0, -6.0 }), false, 0.10f, 0.12f, 0.15f, 1f);
					PanelInEye(viewProj, ex, ey, ez, loading, input);
					session.ReleaseEye(eye, eye == 0 && mirror ? window.Width : 0, window.Height);
				}
			}
			finally
			{
				GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
				GL.UseProgram(oldProgram);
				GL.BindTexture(TextureTarget.Texture2D, oldTexture);
				GL.BindVertexArray(oldVao);
				GL.BindBuffer(BufferTarget.ArrayBuffer, oldBuffer);
				if (oldBlend) GL.Enable(EnableCap.Blend); else GL.Disable(EnableCap.Blend);
				if (oldDepth) GL.Enable(EnableCap.DepthTest); else GL.Disable(EnableCap.DepthTest);
				if (oldCull) GL.Enable(EnableCap.CullFace); else GL.Disable(EnableCap.CullFace);
				GL.Viewport(0, 0, window.Width, window.Height);
			}
			if (mirror) VrRenderer.ShowWindow(window);
			return drawn;
		}

		/// <summary>The panel, what's pointed at and the lasers, in the eye being drawn (the menu's GL things bound).</summary>
		private static void PanelInEye(double[] viewProj, double ex, double ey, double ez, double loading, VrInput input)
		{
			// the panel
			double[] corner = { centre[0] - right[0] * PanelWidth / 2, centre[1] - PanelHeight / 2, centre[2] - right[2] * PanelWidth / 2 };
			double[] across = { right[0] * PanelWidth, 0, right[2] * PanelWidth }, upward = { 0, PanelHeight, 0 };
			GL.BindTexture(TextureTarget.Texture2D, texture);
			Quad(viewProj, Model(corner, across, upward), true, 1f, 1f, 1f, 1f);
			if (loading >= 0.0)
			{
				// the bar
				Overlay(viewProj, new Rectangle(300, 500, W - 600, 40), 0.25f, 0.28f, 0.34f, 1f, 0.001);
				Overlay(viewProj, new Rectangle(300, 500, (int)((W - 600) * loading), 40), 0.27f, 0.59f, 1f, 1f, 0.002);
			}
			else
			{
				Rectangle hr = HoverRect();
				if (hr != Rectangle.Empty) Overlay(viewProj, hr, 1f, 1f, 1f, 0.16f, 0.002);
				// the lasers
				for (int h = 0; input != null && input.Ready && h < 2; h++)
				{
					VrHandState s = input.Hand(h);
					if (!s.PoseValid) continue;
					bool hits = Ray(s, out double[] o, out double[] d, out double px, out double py);
					double length = 2.5;
					if (hits)
					{
						double t = ((centre[0] - o[0]) * facing[0] + (centre[1] - o[1]) * facing[1] + (centre[2] - o[2]) * facing[2]) /
						           (d[0] * facing[0] + d[1] * facing[1] + d[2] * facing[2]);
						length = t;
					}
					bool active = h == activeHand;
					Laser(viewProj, o, d, length, ex, ey, ez, active ? 0.35f : 0.6f, active ? 0.75f : 0.6f, 1f, active ? 0.85f : 0.35f);
					if (hits && active)
					{
						// a dot where it lands
						double[] at = { o[0] + d[0] * length + facing[0] * 0.003, o[1] + d[1] * length + facing[1] * 0.003, o[2] + d[2] * length + facing[2] * 0.003 };
						double dot = 0.014;
						Quad(viewProj, Model(new[] { at[0] - right[0] * dot / 2, at[1] - dot / 2, at[2] - right[2] * dot / 2 }, new[] { right[0] * dot, 0, right[2] * dot }, new[] { 0, dot, 0 }),
							false, 1f, 1f, 1f, 1f);
					}
				}
			}
		}

		private static void Setup()
		{
			if (program != 0) return;
			const string vs = "#version 330 core\nlayout(location=0) in vec2 corner;\nuniform mat4 mvp;\nout vec2 uv;\n" +
			                  "void main(){ uv = vec2(corner.x, 1.0 - corner.y); gl_Position = mvp * vec4(corner, 0.0, 1.0); }\n";
			const string fs = "#version 330 core\nin vec2 uv;\nuniform sampler2D picture;\nuniform vec4 color;\nuniform int textured;\nout vec4 fragColor;\n" +
			                  "void main(){ fragColor = textured != 0 ? texture(picture, uv) * color : color; }\n";
			program = GL.CreateProgram();
			int v = Compile(ShaderType.VertexShader, vs), f = Compile(ShaderType.FragmentShader, fs);
			GL.AttachShader(program, v);
			GL.AttachShader(program, f);
			GL.LinkProgram(program);
			GL.GetProgram(program, GetProgramParameterName.LinkStatus, out int linked);
			if (linked == 0) Log("shader link failed: " + GL.GetProgramInfoLog(program));
			GL.DeleteShader(v);
			GL.DeleteShader(f);
			uMvp = GL.GetUniformLocation(program, "mvp");
			uColor = GL.GetUniformLocation(program, "color");
			uTextured = GL.GetUniformLocation(program, "textured");
			GL.UseProgram(program);
			GL.Uniform1(GL.GetUniformLocation(program, "picture"), 0);
			// a unit square: two triangles
			float[] square = { 0, 0, 1, 0, 1, 1, 0, 0, 1, 1, 0, 1 };
			vao = GL.GenVertexArray();
			vbo = GL.GenBuffer();
			GL.BindVertexArray(vao);
			GL.BindBuffer(BufferTarget.ArrayBuffer, vbo);
			GL.BufferData(BufferTarget.ArrayBuffer, square.Length * sizeof(float), square, BufferUsageHint.StaticDraw);
			GL.EnableVertexAttribArray(0);
			GL.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, 2 * sizeof(float), 0);
			texture = GL.GenTexture();
			GL.BindTexture(TextureTarget.Texture2D, texture);
			GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
			GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
			GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
			GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
			GL.TexParameter(TextureTarget.Texture2D, (TextureParameterName)0x84FE, 8.0f); // anisotropic filtering
		}

		private static int Compile(ShaderType type, string source)
		{
			int s = GL.CreateShader(type);
			GL.ShaderSource(s, source);
			GL.CompileShader(s);
			GL.GetShader(s, ShaderParameter.CompileStatus, out int ok);
			if (ok == 0) Log(type + " compile failed: " + GL.GetShaderInfoLog(s));
			return s;
		}

		private static void Upload()
		{
			System.Drawing.Imaging.BitmapData data = picture.LockBits(new Rectangle(0, 0, W, H), System.Drawing.Imaging.ImageLockMode.ReadOnly, GdiPixelFormat.Format32bppArgb);
			try
			{
				GL.BindTexture(TextureTarget.Texture2D, texture);
				GL.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
				GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, W, H, 0, GlPixelFormat.Bgra, PixelType.UnsignedByte, data.Scan0);
				GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
			}
			finally
			{
				picture.UnlockBits(data);
			}
		}

		/// <summary>A unit square drawn with model matrix `model` (row-major) through `viewProj`.</summary>
		private static void Quad(double[] viewProj, double[] model, bool textured, float r, float g, float b, float a)
		{
			double[] m = Multiply(viewProj, model);
			float[] f = new float[16];
			for (int i = 0; i < 16; i++) f[i] = (float)m[i];
			GL.UniformMatrix4(uMvp, 1, true, f);
			GL.Uniform4(uColor, r, g, b, a);
			GL.Uniform1(uTextured, textured ? 1 : 0);
			GL.DrawArrays(PrimitiveType.Triangles, 0, 6);
		}

		/// <summary>A flat colour over part of the panel (picture pixels), lifted `lift` metres off it.</summary>
		private static void Overlay(double[] viewProj, Rectangle r, float red, float green, float blue, float alpha, double lift)
		{
			double u0 = r.Left / (double)W - 0.5, u1 = r.Right / (double)W - 0.5;
			double v0 = 0.5 - r.Bottom / (double)H, v1 = 0.5 - r.Top / (double)H; // up from the middle
			double[] corner =
			{
				centre[0] + right[0] * u0 * PanelWidth + facing[0] * lift,
				centre[1] + v0 * PanelHeight,
				centre[2] + right[2] * u0 * PanelWidth + facing[2] * lift
			};
			Quad(viewProj, Model(corner, new[] { right[0] * (u1 - u0) * PanelWidth, 0, right[2] * (u1 - u0) * PanelWidth }, new[] { 0, (v1 - v0) * PanelHeight, 0 }),
				false, red, green, blue, alpha);
		}

		/// <summary>A thin strip from the hand along the ray, turned to face the eye.</summary>
		private static void Laser(double[] viewProj, double[] o, double[] d, double length, double ex, double ey, double ez, float r, float g, float b, float a)
		{
			double[] toEye = { ex - o[0], ey - o[1], ez - o[2] };
			double[] side = Cross(d, toEye);
			double n = Math.Sqrt(side[0] * side[0] + side[1] * side[1] + side[2] * side[2]);
			if (n < 1e-9) return;
			double w = 0.0025;
			for (int i = 0; i < 3; i++) side[i] *= w / n;
			double[] corner = { o[0] - side[0] / 2, o[1] - side[1] / 2, o[2] - side[2] / 2 };
			Quad(viewProj, Model(corner, new[] { d[0] * length, d[1] * length, d[2] * length }, side), false, r, g, b, a);
		}

		// ---- small matrix helpers (row-major 4x4, the play space: x right, y up, z back) ----

		/// <summary>The matrix taking the unit square's (x, y) to corner + x * across + y * upward.</summary>
		private static double[] Model(double[] corner, double[] across, double[] upward)
		{
			return new[]
			{
				across[0], upward[0], 0, corner[0],
				across[1], upward[1], 0, corner[1],
				across[2], upward[2], 0, corner[2],
				0, 0, 0, 1
			};
		}

		private static double[] View(double px, double py, double pz, double qx, double qy, double qz, double qw)
		{
			// the eye's axes in the play space; the view is their transpose, then minus the position
			Rotate(qx, qy, qz, qw, 1, 0, 0, out double xx, out double xy, out double xz);
			Rotate(qx, qy, qz, qw, 0, 1, 0, out double yx, out double yy, out double yz);
			Rotate(qx, qy, qz, qw, 0, 0, 1, out double zx, out double zy, out double zz);
			return new[]
			{
				xx, xy, xz, -(xx * px + xy * py + xz * pz),
				yx, yy, yz, -(yx * px + yy * py + yz * pz),
				zx, zy, zz, -(zx * px + zy * py + zz * pz),
				0, 0, 0, 1
			};
		}

		private static double[] Projection(double tanLeft, double tanRight, double tanUp, double tanDown, double near, double far)
		{
			double w = tanRight - tanLeft, h = tanUp - tanDown;
			return new[]
			{
				2 / w, 0, (tanRight + tanLeft) / w, 0,
				0, 2 / h, (tanUp + tanDown) / h, 0,
				0, 0, -(far + near) / (far - near), -2 * far * near / (far - near),
				0, 0, -1, 0
			};
		}

		private static double[] Multiply(double[] a, double[] b)
		{
			double[] m = new double[16];
			for (int r = 0; r < 4; r++)
			for (int c = 0; c < 4; c++)
			{
				double s = 0;
				for (int k = 0; k < 4; k++) s += a[r * 4 + k] * b[k * 4 + c];
				m[r * 4 + c] = s;
			}
			return m;
		}

		private static double[] Cross(double[] a, double[] b) => new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };

		private static void Rotate(double x, double y, double z, double w, double vx, double vy, double vz, out double rx, out double ry, out double rz)
		{
			double tx = 2.0 * (y * vz - z * vy);
			double ty = 2.0 * (z * vx - x * vz);
			double tz = 2.0 * (x * vy - y * vx);
			rx = vx + w * tx + (y * tz - z * ty);
			ry = vy + w * ty + (z * tx - x * tz);
			rz = vz + w * tz + (x * ty - y * tx);
		}
	}
}
