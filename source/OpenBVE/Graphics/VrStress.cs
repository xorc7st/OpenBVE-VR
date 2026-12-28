// OpenBVE VR: the stress test (DESIGN §17.44). It plays the game on the pretend headset (vr-dev/pretend-headset, in a COPY
// of the game's folder), as hard as it will go, and checks every frame:
//   OpenBve.exe /vr=1 /vrstress=hands:60:1 /route=... /train=...        (what : seconds : seed)
//   hands    two made-up hands and a head do everything a player can, at random (the seed plays the same run again)
//   headset  what a headset does at bad moments: taken off, its own menu, stopped, re-centred, failed calls, gone
//   load     (seed 2: without the eye sizes) more and more to draw, until the frames come late
//   basics   what a player does first, one thing at a time, each measured (VrStressBasics.cs); not at random
//   crash    crashes on purpose: seed 1 and 2 as a graphics driver would, on a thread of its own and in a call the game made; 3 as
//            the game itself would. It is to come back at the start menu, which says so. 4 as a driver while the game closes: gone
//   long     every station twice over, sitting, standing, pausing; what has piled up by the second time
//   trip     the whole line with time running fast (the third number is how many times as fast, not a seed); in conductor
//            mode the stops are worked by a made-up conductor
//   menu     (without /route and /train) the start menu clicked at random; how it ends is the seed: 0 Start straight away,
//            1 Quit, 2 the window's X, 3 the headset gone and back, then Start, 4 closed from the headset's own menu, 5 Start
//            after all the clicking
// It writes "VR stress:" lines to log.txt, PROBLEM for anything wrong, and closes the game when it's done (exit code 1 if
// anything was). vr-dev/tools/stress.sh makes the copy and runs it.
// No sound is played and the microphone is never opened.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using LibRender2.Screens;
using LibRender2.Trains;
using OpenBveApi.Interface;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenTK.Graphics.OpenGL;
using RouteManager2.Stations;
using TrainManager.Car;
using TrainManager.Trains;
using Control = OpenBveApi.Interface.Control;
using StationType = OpenBveApi.Runtime.StationType;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static partial class VrStress
	{
		/// <summary>/vrstress=what[:seconds[:seed]] was given (null: off).</summary>
		internal static string What;
		private static double seconds = 60.0;
		private static int seed = 1;

		/// <summary>Reads /vrstress's value.</summary>
		internal static void Configure(string value)
		{
			string[] p = value.Split(':');
			What = p[0].ToLowerInvariant();
			if (p.Length > 1) double.TryParse(p[1], NumberStyles.Float, Inv, out seconds);
			if (p.Length > 2) int.TryParse(p[2], NumberStyles.Integer, Inv, out seed);
			VrIntercom.Fake = true; // a tone, not your microphone
		}

		// ---- the pretend headset's own calls ----
		[DllImport("openxr_loader", CallingConvention = CallingConvention.StdCall)] private static extern int pretendHead(double[] pose, int valid);
		[DllImport("openxr_loader", CallingConvention = CallingConvention.StdCall)] private static extern int pretendHand(int hand, double[] poses, float[] values, int flags);
		[DllImport("openxr_loader", CallingConvention = CallingConvention.StdCall)] private static extern int pretendEvent(int what);
		[DllImport("openxr_loader", CallingConvention = CallingConvention.StdCall)] private static extern int pretendFail([MarshalAs(UnmanagedType.LPStr)] string call, int result, int count);
		[DllImport("openxr_loader", CallingConvention = CallingConvention.StdCall)] private static extern int pretendStats(long[] numbers, int n);
		[DllImport("openxr_loader", CallingConvention = CallingConvention.StdCall)] private static extern int pretendSize(int width, int height);
		[DllImport("openxr_loader", CallingConvention = CallingConvention.StdCall)] private static extern int pretendOrigin(double[] pose);
		private enum Stat { Waited, Drawn, Empty, Late, RulesBroken, Buzzes, Things, State }
		private static readonly long[] stats = new long[8];
		private static long Read(Stat s) => stats[(int)s];

		// ---- the run ----
		private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
		private static readonly Stopwatch clock = new Stopwatch();
		private static Random random;
		private static IEnumerator<bool> script;
		private static double now, dt, last, excused = 5.0;
		/// <summary>Time goes by a 72nd of a second a frame, whatever the clock says.</summary>
		private static bool steady;
		private static Random headDice;
		private static long frames;
		private static bool finished;
		private static readonly Dictionary<string, int> problems = new Dictionary<string, int>(), done = new Dictionary<string, int>();
		private static readonly List<KeyValuePair<double, string>> slow = new List<KeyValuePair<double, string>>();

		private static double R(double from, double to) => from + random.NextDouble() * (to - from);
		private static bool Chance(double p) => random.NextDouble() < p;
		private static void With(Random dice, Action what)
		{
			Random was = random;
			random = dice;
			try { what(); }
			finally { random = was; }
		}
		private static void Log(string text) => Program.FileSystem.AppendToLogFile("VR stress: " + string.Format(Inv, "{0:0.0} s: ", now) + text);
		private static void Did(string what) { done.TryGetValue(what, out int n); done[what] = n + 1; }

		private static void Problem(string kind, string text)
		{
			problems.TryGetValue(kind, out int n);
			problems[kind] = n + 1;
			if (n < 4) Log("PROBLEM (" + kind + "): " + text + " [left: " + hands[0].Doing + "; right: " + hands[1].Doing + "]");
		}

		/// <summary>The game stood still this long (s) while the headset went on (VrRenderer.Meanwhile): not a slow frame.</summary>
		internal static void Stood(double seconds) => last += seconds;

		/// <summary>Called at the top of every headset frame, before the headset is asked where anything is.</summary>
		internal static void Frame()
		{
			if (finished) return;
			if (script == null)
			{
				random = new Random(seed);
				headDice = new Random(seed + 1000);
				foreach (Hand h in hands)
				{
					h.Dice = new Random(seed + 2000 + h.H);
					h.ThumbDice = new Random(seed + 3000 + h.H);
				}
				steady = !new[] { "headset", "load", "long", "trip", "menu", "basics" }.Contains(What);
				Program.Sounds.GlobalMute = true;
				VrMenu.DryRun = true; // "back to the start menu" and "quit" are pressed too
				VrRadio.Enabled = VrPlatformMonitor.Enabled = VrPhoto.Enabled = true; // (off until a player turns them on)
				VrSteady.Enabled = seed % 2 == 0; // (either way of filling the desktop window)
				clock.Start();
				Log(What + " for " + seconds.ToString("0", Inv) + " s, seed " + seed + (VrSteady.Enabled ? ", the desktop picture steady" : "") + ".");
				switch (What)
				{
					case "headset": script = Headset().GetEnumerator(); break;
					case "load": script = Load().GetEnumerator(); break;
					case "basics": script = Basics().GetEnumerator(); break;
					case "long": script = Long().GetEnumerator(); break;
					case "trip": script = Trip().GetEnumerator(); break;
					case "menu": script = StartMenu().GetEnumerator(); break;
					case "crash": script = Crash().GetEnumerator(); break;
					default: script = Hands().GetEnumerator(); break;
				}
			}
			VrCabButtons.Follow(TrainManager.PlayerTrain);
			double real = clock.Elapsed.TotalSeconds, frameTime = real - last;
			last = real;
			if (steady)
			{
				dt = 1.0 / 72.0;
				now += dt;
			}
			else
			{
				now = real;
				dt = Math.Max(1e-4, Math.Min(0.25, frameTime));
			}
			frames++;
			try
			{
				pretendOrigin(origin);
				if (frames > 10) Watch(frameTime);
				if (!script.MoveNext()) { Finish(); return; }
				foreach (Hand h in hands)
				{
					Next(ref h.Act, h, h.Dice);
					Next(ref h.Thumb, null, h.ThumbDice);
				}
				Next(ref headAct, null, headDice);
				Send();
			}
			catch (EntryPointNotFoundException)
			{
				Log("this needs the pretend headset (vr-dev/pretend-headset), not a real one.");
				finished = true;
			}
		}

		/// <summary>One step further with what a hand, a thumb or the head is doing. Each throws dice of its own, so what one does
		/// doesn't change what the others will, and a seed plays (nearly) the same run again.</summary>
		private static void Next(ref IEnumerator<bool> act, Hand h, Random dice)
		{
			if (act == null) return;
			Random was = random;
			random = dice;
			bool more;
			try { more = act.MoveNext(); }
			finally { random = was; }
			if (more) return;
			act = null;
			if (h != null) h.Doing = "nothing";
		}

		private static void Finish()
		{
			finished = true;
			Log("did: " + (done.Count == 0 ? "nothing" : string.Join(", ", done.OrderByDescending(d => d.Value).Select(d => d.Value + "x " + d.Key))) + ".");
			foreach (KeyValuePair<double, string> s in slow.OrderByDescending(s => s.Key).Take(8)) Log(string.Format(Inv, "slow frame: {0:0} ms, {1}", s.Key * 1000, s.Value));
			Log(string.Format(Inv, "watched the view for {0} frames seated and {1} standing.", watched[0], watched[1]));
			Log("memory: " + Memory());
			Log(VrPreload.OnTheCard() + ".");
			foreach (KeyValuePair<string, int> p in problems) Log("PROBLEM total: " + p.Value + "x " + p.Key);
			Log(string.Format(Inv, "finished: {0} seed {1}, {2} frames, {3} problem(s) of {4} kind(s).", What, seed, frames, problems.Values.Sum(), problems.Count));
			Environment.ExitCode = problems.Count > 0 ? 1 : 0;
			MainLoop.Quit = QuitMode.QuitProgram;
		}

		private static string Memory()
		{
			using (Process p = Process.GetCurrentProcess())
			{
				return string.Format(Inv, "managed {0:0} MB, process {1:0} MB, {2} handles, {3} threads, OpenGL {4} textures {5} buffers {6} vertex arrays, {7} things on the headset",
					GC.GetTotalMemory(false) / 1048576.0, p.PrivateMemorySize64 / 1048576.0, p.HandleCount, p.Threads.Count, Count(GL.IsTexture), Count(GL.IsBuffer), Count(GL.IsVertexArray), Read(Stat.Things));
			}
		}

		/// <summary>How many OpenGL names of a kind are alive (they are handed out from 1 up).</summary>
		private static int Count(Func<int, bool> isOne)
		{
			int n = 0;
			for (int i = 1, since = 0; since < 100000; i++, since++)
			{
				if (isOne(i)) { n++; since = 0; }
			}
			return n;
		}

		// ---- what is checked every frame ----

		private static long rulesBroken, drawnAt;
		private static int dropped;
		private static double lastDrawn;
		private static bool pausedLast;

		private static void Watch(double frameTime)
		{
			pretendStats(stats, stats.Length);
			if (What != "load")
			{
				ErrorCode e;
				for (int i = 0; i < 8 && (e = GL.GetError()) != ErrorCode.NoError; i++) Problem("OpenGL", "OpenGL error " + e);
			}
			if (VrRenderer.DroppedFrames > dropped)
			{
				Problem("error", (VrRenderer.DroppedFrames - dropped) + " frame(s) dropped after an error in the game (its text is in the log)");
				dropped = VrRenderer.DroppedFrames;
			}
			if (frameTime > 0.25 && now > excused && (steady || What == "long" || What == "trip" || What == "basics")) Problem("slow frame", string.Format(Inv, "the picture stood still for {0:0.00} s", frameTime));
			if (Read(Stat.RulesBroken) > rulesBroken)
			{
				Problem("headset rules", (Read(Stat.RulesBroken) - rulesBroken) + " rule(s) of the headset's software broken (pretend-headset.log says which)");
				rulesBroken = Read(Stat.RulesBroken);
			}
			if (Read(Stat.Drawn) != drawnAt || Read(Stat.State) != 5 || noPictureExpected) { drawnAt = Read(Stat.Drawn); lastDrawn = now; }
			else if (now - lastDrawn > 1.0) { Problem("no picture", "the headset is on and has had no picture for a second"); lastDrawn = now; }
			if (frameTime > 0.040) slow.Add(new KeyValuePair<double, string>(frameTime, string.Format(Inv, "at {0:0.0} s, left {1}, right {2}", now, hands[0].Doing, hands[1].Doing)));

			TrainBase train = TrainManager.PlayerTrain;
			Vector3 eye = Program.Renderer.Camera.AbsolutePosition;
			if (!Finite(eye) || !Finite(Program.Renderer.Camera.AbsoluteDirection))
			{
				Problem("view", "the view isn't anywhere: " + eye);
				return;
			}
			for (int h = 0; h < 2; h++)
			{
				List<string> held = Holding(h);
				if (held.Count > 1) Problem("one hand, two things", (h == 0 ? "left" : "right") + " hand holds " + string.Join(" and ", held));
				if (held.Count > 0 && !hands[h].On && now - hands[h].LostAt > 0.5) Problem("held by nothing", "a controller that is off still holds " + held[0]);
			}
			bool paused = Program.Renderer.CurrentInterface == InterfaceType.Pause;
			if (!paused && !pausedLast)
			{
				ViewMoves(train, frameTime);
				Standing(train);
			}
			else viewKnown = false;
			pausedLast = paused;
		}

		private static bool viewKnown, viewSeated;
		private static int viewCar, spaceMoved;
		private static Vector3 viewAt, viewHead;
		private static double viewScale;
		private static readonly double[] originWas = new double[7];
		private static readonly int[] watched = new int[2];

		/// <summary>In its car the view moves with the head and with the stick, and with nothing else: a jump of its own makes people sick.
		/// (Stood up, sat down or in another car it starts afresh; re-centred it goes to its place, where the head is then.)</summary>
		private static void ViewMoves(TrainBase train, double frameTime)
		{
			if (train == null || !VrRenderer.HeadTracked) { viewKnown = false; return; } // (the desktop's view is worked out another way)
			for (int i = 0; i < 7; i++) if (origin[i] != originWas[i]) { originWas[i] = origin[i]; spaceMoved = 5; } // (the test and the game can be a frame apart)
			int ci = train.CameraCar;
			Vector3 at = VrWalk.ToCar(train.Cars[ci], FromRoom(head.P)), place = VrWalk.AnchorOffset(train, ci) + Program.Renderer.Camera.Alignment.Position;
			double scale = VrRenderer.PlayerScale;
			if (spaceMoved > 0) { spaceMoved--; viewKnown = false; }
			if (VrRenderer.Recentring) viewKnown = false; // (the player asked for it: back to the post, stood up, sat down)
			if (viewKnown && viewCar == ci && viewSeated == VrWalk.Seated && viewScale == scale && (at - place).Norm() > 0.06)
			{
				watched[VrWalk.Seated ? 0 : 1]++;
				Vector3 d = at - viewAt;
				if (Math.Abs(train.CurrentSpeed) > 0.1) d.Z = 0.0; // (one frame's way, more or less)
				double own = (head.P - viewHead).Norm() * scale + (VrWalk.Seated ? 0.0 : VrRenderer.WalkSpeed * Math.Min(frameTime, 0.1));
				if (d.Norm() > own * 1.2 + 0.08) Problem("view jumped", string.Format(Inv, "{0} in car {1}, the view went {2:0.00} m sideways, {3:0.00} m up and {4:0.00} m ahead in one frame, the head and the stick only {5:0.00} m", VrWalk.Seated ? "seated" : "standing", ci, d.X, d.Y, d.Z, own));
			}
			viewKnown = true;
			viewCar = ci;
			viewSeated = VrWalk.Seated;
			viewScale = scale;
			viewAt = at;
			viewHead = head.P;
		}

		private static bool Finite(Vector3 v) => !(double.IsNaN(v.X) || double.IsNaN(v.Y) || double.IsNaN(v.Z) || double.IsInfinity(v.X) || double.IsInfinity(v.Y) || double.IsInfinity(v.Z));

		private static bool wasFree;
		private static Vector3 headWas;
		private static int carWas = -1;

		/// <summary>Standing: the head is over the floor of the car it's in, and the stick doesn't walk it into anything.</summary>
		private static void Standing(TrainBase train)
		{
			if (VrWalk.Seated || train == null) { carWas = -1; heightKnown = false; return; }
			int ci = train.CameraCar;
			VrWalk.Map m = VrWalk.MapOf(train, ci);
			if (m == null) { carWas = -1; heightKnown = false; return; }
			Vector3 at = VrWalk.ToCar(train.Cars[ci], FromRoom(head.P));
			double over = at.Y - m.Floor;
			if (Math.Abs(at.X) > 4.5 || Math.Abs(at.Z) > m.FrontEnd + 4.0) Problem("out of the train", string.Format(Inv, "standing in car {0} at x {1:0.00}, z {2:0.00}: outside it", ci, at.X, at.Z));
			// the eye goes up and down with the head and with nothing else, or is put at standing height (stood up, at the post, re-centred)
			double scale = VrRenderer.PlayerScale, off = over - head.P.Y * scale;
			if (!heightKnown || heightScale != scale || Math.Abs(over - VrWalk.StandingEyeHeight * scale) < 0.03)
			{
				heightKnown = true;
				heightOff = off;
				heightScale = scale;
				heightBad = 0;
			}
			else if (Math.Abs(off - heightOff) < 0.35) heightBad = 0;
			else if (++heightBad == 10) // (while the play space moves, the test and the game can be a frame apart)
			{
				Problem("height", string.Format(Inv, "the eye is {0:0.00} m over the floor of car {1}, {2:0.00} m expected", over, ci, over - off + heightOff));
				heightOff = off;
			}
			bool free = m.Free(at.X, at.Z);
			// only when the head itself hasn't moved is it the stick that walked
			if (carWas == ci && wasFree && !free && (head.P - headWas).Norm() < 1e-6 && Math.Abs(hands[VrComfort.WalkHand].StickX) + Math.Abs(hands[VrComfort.WalkHand].StickY) > 0.2)
			{
				Problem("walked into something", string.Format(Inv, "car {0}, x {1:0.00}, z {2:0.00}", ci, at.X, at.Z));
			}
			wasFree = free;
			carWas = ci;
			headWas = head.P;
		}

		private static List<string> Holding(int h)
		{
			List<string> l = new List<string>();
			if (VrCabHandle.Holds(h)) l.Add("a handle");
			if (VrKey.Holder == h) l.Add("the key");
			if (VrRadio.Holder == h) l.Add("the radio");
			if (VrPhoto.Holder == h) l.Add("the camera");
			if (VrRollsign.Holder == h) l.Add("the signs' key");
			if (VrFrontSign.Holder == h) l.Add("the front sign's knob");
			l.AddRange(VrWindow.Windows.Where(w => w.Holder == h).Select(w => w.Name));
			l.AddRange(VrCord.Cords.Where(c => c.Holder == h).Select(c => c.Name));
			return l;
		}

		/// <summary>After both hands have been open and away for a moment: nothing may still be held, pressed or sounding.</summary>
		private static void NothingHeld(string when)
		{
			for (int h = 0; h < 2; h++) foreach (string s in Holding(h)) Problem("still held", when + ", the " + (h == 0 ? "left" : "right") + " hand is open and away and still holds " + s);
			foreach (VrCabButtons.Button b in VrCabButtons.Buttons)
			{
				if (b.Holder >= 0 || b.CommandDown || b.Depth > 0.05 && !b.Latched) Problem("still pressed", when + ", " + b.Def.Name + " is still in (" + b.Depth.ToString("0.00", Inv) + (b.CommandDown ? ", its command held" : "") + ")");
			}
			foreach (VrRouteButtons.Button b in VrRouteButtons.Items.SelectMany(i => i.Buttons)) if (b.Holder >= 0) Problem("still pressed", when + ", a punch box button is still in");
			if (VrIntercom.On != VrIntercom.Line.None) Problem("still talking", when + ", the " + VrIntercom.On + " is still on");
			if (VrRadio.Talking) Problem("still talking", when + ", the radio's talk button is still in");
			foreach (Control c in Interface.CurrentControls)
			{
				if (c.Method == ControlMethod.Touch && c.Option == 0x5652 && (c.DigitalState == DigitalControlState.Pressed || c.DigitalState == DigitalControlState.PressedAcknowledged))
				{
					Problem("command stuck", when + ", " + c.Command + " is still held down");
				}
			}
		}

		// ---- made-up hands and a head, in the room (metres: x right, y up, z back) ----
		// (the play space is somewhere in it: its origin goes to where the head is when the player re-centres)

		private static readonly double[] origin = { 0, 0, 0, 0, 0, 0, 1 };
		private static Vector3 OriginAt => new Vector3(origin[0], origin[1], origin[2]);
		private static Vector3 InRoom(Vector3 play) => OriginAt + Turn(new Quat { X = origin[3], Y = origin[4], Z = origin[5], W = origin[6] }, play);
		private static Vector3 ToRoom(Vector3 world) => InRoom(VrRenderer.ToPlay(world));
		private static Vector3 ToRoomDirection(Vector3 d) => InRoom(VrRenderer.ToPlayDirection(d)) - OriginAt;
		private static Vector3 FromRoom(Vector3 p) => VrRenderer.FromPlay(Turn(new Quat { X = -origin[3], Y = -origin[4], Z = -origin[5], W = origin[6] }, p - OriginAt));

		private struct Quat { internal double X, Y, Z, W; }
		private struct Pose { internal Vector3 P; internal Quat Q; }

		private sealed class Hand
		{
			internal int H;
			internal Pose At, Aim;
			internal bool OwnAim;
			internal float Grip, Trigger, StickX, StickY;
			internal bool On = true, Tracked = true, Curled, ThumbTouch, Primary, Secondary, StickClick, Menu;
			internal double LostAt;
			internal IEnumerator<bool> Act, Thumb;
			internal Random Dice, ThumbDice;
			internal string Doing = "nothing";
			/// <summary>The index fingertip in the grip's own frame, pointing.</summary>
			internal Vector3 Tip = new Vector3(0.0, -0.11, -0.03);

			internal void Open()
			{
				Grip = Trigger = StickX = StickY = 0f;
				Tracked = On = true;
				Curled = ThumbTouch = Primary = Secondary = StickClick = Menu = OwnAim = false;
			}
		}

		private static readonly Hand[] hands = { new Hand { H = 0 }, new Hand { H = 1 } };
		private static Pose head = new Pose { P = new Vector3(0.0, 1.15, 0.0), Q = new Quat { W = 1.0 } };
		private static IEnumerator<bool> headAct;
		private static bool headLost, headTurnOnly, noPictureExpected;
		private const double Sitting = 1.15, StandingUp = 1.62;
		private static bool heightKnown;           // standing: the eye over the car's floor, less the head's own height in the room
		private static double heightOff, heightScale;
		private static int heightBad;

		private static Quat Axes(Vector3 x, Vector3 y, Vector3 z)
		{
			double t = x.X + y.Y + z.Z;
			Quat q;
			if (t > 0.0)
			{
				double s = 2.0 * Math.Sqrt(t + 1.0);
				q = new Quat { W = 0.25 * s, X = (y.Z - z.Y) / s, Y = (z.X - x.Z) / s, Z = (x.Y - y.X) / s };
			}
			else if (x.X > y.Y && x.X > z.Z)
			{
				double s = 2.0 * Math.Sqrt(1.0 + x.X - y.Y - z.Z);
				q = new Quat { W = (y.Z - z.Y) / s, X = 0.25 * s, Y = (y.X + x.Y) / s, Z = (z.X + x.Z) / s };
			}
			else if (y.Y > z.Z)
			{
				double s = 2.0 * Math.Sqrt(1.0 + y.Y - x.X - z.Z);
				q = new Quat { W = (z.X - x.Z) / s, X = (y.X + x.Y) / s, Y = 0.25 * s, Z = (z.Y + y.Z) / s };
			}
			else
			{
				double s = 2.0 * Math.Sqrt(1.0 + z.Z - x.X - y.Y);
				q = new Quat { W = (x.Y - y.X) / s, X = (z.X + x.Z) / s, Y = (z.Y + y.Z) / s, Z = 0.25 * s };
			}
			return Unit(q);
		}

		private static Quat Unit(Quat q)
		{
			double n = Math.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
			return n < 1e-9 ? new Quat { W = 1.0 } : new Quat { X = q.X / n, Y = q.Y / n, Z = q.Z / n, W = q.W / n };
		}

		private static Vector3 Turn(Quat q, Vector3 v)
		{
			Vector3 u = new Vector3(q.X, q.Y, q.Z), t = 2.0 * Vector3.Cross(u, v);
			return v + q.W * t + Vector3.Cross(u, t);
		}

		private static Pose Blend(Pose a, Pose b, double k)
		{
			double s = a.Q.X * b.Q.X + a.Q.Y * b.Q.Y + a.Q.Z * b.Q.Z + a.Q.W * b.Q.W < 0.0 ? -1.0 : 1.0;
			return new Pose
			{
				P = a.P + (b.P - a.P) * k,
				Q = Unit(new Quat { X = a.Q.X * (1 - k) + s * b.Q.X * k, Y = a.Q.Y * (1 - k) + s * b.Q.Y * k, Z = a.Q.Z * (1 - k) + s * b.Q.Z * k, W = a.Q.W * (1 - k) + s * b.Q.W * k })
			};
		}

		/// <summary>A pose that faces this way (its -z), level.</summary>
		private static Quat Facing(Vector3 d)
		{
			Vector3 z = -Vector3.Normalize(d), up = Math.Abs(z.Y) > 0.98 ? new Vector3(0, 0, 1) : new Vector3(0, 1, 0);
			Vector3 x = Vector3.Normalize(Vector3.Cross(up, z));
			return Axes(x, Vector3.Cross(z, x), z);
		}

		private static Quat Random(double most) => Unit(new Quat { X = R(-most, most), Y = R(-most, most), Z = R(-most, most), W = 1.0 });

		private static void Send()
		{
			double[] p = { head.P.X, head.P.Y, head.P.Z, head.Q.X, head.Q.Y, head.Q.Z, head.Q.W };
			pretendHead(p, headLost ? 0 : headTurnOnly ? 2 : 1);
			foreach (Hand h in hands)
			{
				Pose aim = h.OwnAim ? h.Aim : h.At;
				double[] q = { h.At.P.X, h.At.P.Y, h.At.P.Z, h.At.Q.X, h.At.Q.Y, h.At.Q.Z, h.At.Q.W, aim.P.X, aim.P.Y, aim.P.Z, aim.Q.X, aim.Q.Y, aim.Q.Z, aim.Q.W };
				if (h.On && h.Tracked) h.LostAt = now;
				pretendHand(h.H, q, new[] { h.Grip, h.Trigger, h.StickX, h.StickY },
					(h.On ? 1 : 0) | (h.Tracked ? 6 : 0) | (h.Curled || h.Trigger > 0f ? 8 : 0) | (h.ThumbTouch ? 16 : 0) | (h.Primary ? 32 : 0) | (h.Secondary ? 64 : 0) | (h.StickClick ? 128 : 0) | (h.Menu ? 256 : 0));
			}
		}

		// ---- moving a hand ----

		private static IEnumerable<bool> Wait(double s)
		{
			for (double until = now + s; now < until;) yield return true;
		}

		private static IEnumerable<bool> Move(Hand h, double time, Func<Pose> to)
		{
			double left = time;
			do
			{
				h.At = Blend(h.At, to(), left <= dt ? 1.0 : dt / left);
				left -= dt;
				yield return true;
			} while (left > 0.0);
		}

		private static IEnumerable<bool> Close(Hand h, float to, double time)
		{
			float from = h.Grip;
			for (double t = 0.0; t < time; t += dt) { h.Grip = (float)(from + (to - from) * t / time); yield return true; }
			h.Grip = to;
			yield return true;
		}

		/// <summary>The grip pose that puts a pointing fingertip here, pointing this way (world).</summary>
		private static Pose TipAt(Hand h, Vector3 tip, Vector3 push)
		{
			Vector3 y = -Vector3.Normalize(ToRoomDirection(push));
			Vector3 up = Math.Abs(y.Y) > 0.9 ? new Vector3(0, 0, -1) : new Vector3(0, 1, 0);
			Vector3 x = Vector3.Normalize(up - y * Vector3.Dot(up, y));
			if (h.H == 0) x = -x;
			Vector3 z = Vector3.Cross(x, y);
			return new Pose { P = ToRoom(tip) - (x * h.Tip.X + y * h.Tip.Y + z * h.Tip.Z), Q = Axes(x, y, z) };
		}

		private static Pose FromWorld(Vector3 p, Vector3 x, Vector3 y, Vector3 z) =>
			new Pose { P = ToRoom(p), Q = Axes(Vector3.Normalize(ToRoomDirection(x)), Vector3.Normalize(ToRoomDirection(y)), Vector3.Normalize(ToRoomDirection(z))) };

		/// <summary>Self-test: puts this place and turn in the world into a controller's state, as the headset would give it.</summary>
		internal static void Into(ref OpenBveVr.VrHandState s, Vector3 p, Vector3 x, Vector3 y, Vector3 z)
		{
			Pose at = FromWorld(p, x, y, z);
			s.PoseValid = true;
			s.Px = at.P.X; s.Py = at.P.Y; s.Pz = at.P.Z;
			s.Qx = at.Q.X; s.Qy = at.Q.Y; s.Qz = at.Q.Z; s.Qw = at.Q.W;
		}

		private static Pose Rest(Hand h) => new Pose
		{
			P = head.P + Turn(Yaw(), new Vector3(h.H == 0 ? -0.30 : 0.30, -0.35, -0.45)),
			Q = Yaw()
		};

		private static Quat Yaw()
		{
			Vector3 f = Turn(head.Q, new Vector3(0, 0, -1));
			f.Y = 0.0;
			return f.NormSquared() < 1e-6 ? new Quat { W = 1.0 } : Facing(f);
		}

		/// <summary>Where the fingertips are on the hands as drawn, pointing: measured, so a press lands where it's meant to.</summary>
		private static IEnumerable<bool> MeasureTips()
		{
			foreach (Hand h in hands) { h.Open(); h.At = Rest(h); }
			foreach (bool _ in Wait(0.8)) yield return true;
			foreach (Hand h in hands)
			{
				if (!VrHands.IndexTip(h.H, out Vector3 tip, out bool pointing)) { Problem("hands", "the " + (h.H == 0 ? "left" : "right") + " hand isn't drawn"); continue; }
				if (!pointing) Problem("hands", "an open hand isn't pointing");
				Vector3 d = ToRoom(tip) - h.At.P;
				Vector3 t = new Vector3(Vector3.Dot(d, Turn(h.At.Q, new Vector3(1, 0, 0))), Vector3.Dot(d, Turn(h.At.Q, new Vector3(0, 1, 0))), Vector3.Dot(d, Turn(h.At.Q, new Vector3(0, 0, 1))));
				Log(string.Format(Inv, "{0} fingertip at {1:0.000}, {2:0.000}, {3:0.000} in the grip.", h.H == 0 ? "left" : "right", t.X, t.Y, t.Z));
				if (t.Norm() < 0.25) h.Tip = t;
			}
		}

		// ---- what a hand can do ----

		private static bool Near(Vector3 world, double reach) => (ToRoom(world) - head.P).Norm() < reach;

		private static IEnumerable<bool> Press(Hand h, string name, double travel, Func<KeyValuePair<Vector3, Vector3>> where)
		{
			h.Doing = "pressing " + name;
			Did("press");
			int times = Chance(0.2) ? random.Next(2, 7) : 1;
			double deep = travel * R(0.4, 3.0), aside = Chance(0.2) ? R(0.0, 0.02) : 0.0, back = Chance(0.1) ? R(0.0, 0.01) : 0.05;
			Pose At(double along)
			{
				KeyValuePair<Vector3, Vector3> w = where();
				Pose p = TipAt(h, w.Key + w.Value * along, w.Value);
				p.P.Y += aside;
				return p;
			}
			foreach (bool _ in Move(h, R(0.08, 0.5), () => At(-0.06))) yield return true;
			for (int i = 0; i < times; i++)
			{
				foreach (bool _ in Move(h, R(0.0, 0.25), () => At(deep))) yield return true;
				foreach (bool _ in Move(h, Chance(0.15) ? R(0.5, 3.0) : R(0.0, 0.4), () => At(deep))) yield return true;
				foreach (bool _ in Move(h, R(0.0, 0.25), () => At(-back))) yield return true;
			}
		}

		private static IEnumerable<bool> Lever(Hand h, int i)
		{
			if (!VrCabHandle.HoldAt(i, h.H, VrRenderer.PlayerScale, out _, out _, out _, out _, out bool pinched, out string name)) yield break;
			h.Doing = "on the " + name;
			Did(name);
			Pose At()
			{
				VrCabHandle.HoldAt(i, h.H, VrRenderer.PlayerScale, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z, out bool _, out string _);
				return FromWorld(p, x, y, z);
			}
			foreach (bool _ in Move(h, R(0.1, 0.5), At)) yield return true;
			bool byTrigger = pinched && Chance(0.5);
			if (byTrigger) { h.Trigger = 1f; foreach (bool _ in Wait(0.12)) yield return true; }
			else foreach (bool _ in Close(h, 1f, R(0.0, 0.2))) yield return true;
			if (VrCabHandle.ToTurn(h.H) && !Chance(0.15)) // (one that has to be turned first; now and then it's forgotten)
			{
				Pose across = TurnedAt(i, h);
				foreach (bool _ in Move(h, R(0.1, 0.5), () => across)) yield return true;
			}
			Pose from = h.At;
			int moves = random.Next(1, 7);
			for (int m = 0; m < moves; m++)
			{
				Vector3 d = new Vector3(R(-0.12, 0.12), R(-0.08, 0.08), R(-0.35, 0.35));
				Quat t = pinched ? Multiply(from.Q, Random(0.6)) : from.Q;
				Pose to = new Pose { P = from.P + Turn(Yaw(), d), Q = t };
				foreach (bool _ in Move(h, R(0.03, 0.6), () => to)) yield return true;
				if (Chance(0.2)) { h.StickY = Chance(0.5) ? 1f : -1f; foreach (bool _ in Wait(R(0.05, 0.3))) yield return true; h.StickY = 0f; }
				if (Chance(0.05)) { h.Tracked = false; foreach (bool _ in Wait(R(0.02, 0.6))) yield return true; h.Tracked = true; }
				if (Chance(0.3)) foreach (bool _ in Wait(R(0.0, 1.0))) yield return true;
			}
			h.Trigger = 0f;
			foreach (bool _ in Close(h, 0f, Chance(0.5) ? 0.0 : R(0.0, 0.3))) yield return true;
		}

		/// <summary>Where this hand is, turned as it is when it has turned handle i to the window.</summary>
		private static Pose TurnedAt(int i, Hand h)
		{
			VrCabHandle.TurnedAt(i, h.H, out Vector3 x, out Vector3 y, out Vector3 z);
			return new Pose { P = h.At.P, Q = FromWorld(Vector3.Zero, x, y, z).Q };
		}

		private static Quat Multiply(Quat a, Quat b) => Unit(new Quat
		{
			W = a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z,
			X = a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
			Y = a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
			Z = a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W
		});

		/// <summary>The key: off the belt, into a keyhole, turned one way and the other, left there or pulled out.</summary>
		private static IEnumerable<bool> Key(Hand h)
		{
			h.Doing = "on the key";
			Did("key");
			TrainBase train = TrainManager.PlayerTrain;
			Pose Pinch(Vector3 at, Vector3 across, Vector3 along)
			{
				VrHands.GripForKeyPinch(h.H, at, across, along, VrRenderer.PlayerScale, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z);
				return FromWorld(p, x, y, z);
			}
			Vector3 Side(Vector3 along)
			{
				Vector3 c = Vector3.Cross(along, Math.Abs(along.Y) > 0.9 ? new Vector3(1, 0, 0) : new Vector3(0, 1, 0));
				return Vector3.Normalize(c);
			}
			foreach (bool _ in Move(h, R(0.1, 0.6), () => Pinch(VrKey.HoldAt, Side(VrKey.Axis), VrKey.Axis))) yield return true;
			foreach (bool _ in Close(h, 1f, R(0.0, 0.15))) yield return true;
			if (VrKey.Holder != h.H) { h.Grip = 0f; yield break; }
			if (VrKey.At == VrKey.Where.Hand && VrKey.LockCount > 0)
			{
				int i = random.Next(VrKey.LockCount);
				double turned = 0.0;
				Pose InLock(double back)
				{
					if (!VrKey.Keyhole(train, i, out Vector3 hole, out Vector3 into, out Vector3 up)) return h.At;
					Vector3 y0 = Vector3.Cross(into, up);
					Vector3 x = up * Math.Cos(turned) + y0 * Math.Sin(turned), y = Vector3.Cross(into, x), hp = VrKey.HoldPoint;
					return Pinch(hole - into * back + x * hp.X + y * hp.Y + into * hp.Z, y, into);
				}
				if (!VrKey.Keyhole(train, i, out Vector3 mouth, out _, out _) || !Near(mouth, 1.7))
				{
					foreach (bool _ in Wander(h, 1.0)) yield return true;
					h.Grip = 0f;
					yield break;
				}
				foreach (bool _ in Move(h, R(0.2, 0.8), () => InLock(0.10))) yield return true;
				foreach (bool _ in Move(h, R(0.05, 0.4), () => InLock(0.0))) yield return true;
				for (int k = random.Next(0, 5); k > 0; k--)
				{
					double from = turned, to = R(-1.7, 1.7), time = R(0.05, 0.5), start = now;
					while (now - start < time)
					{
						turned = from + (to - from) * (now - start) / time;
						h.At = InLock(0.0);
						yield return true;
					}
					if (Chance(0.3)) foreach (bool _ in Move(h, R(0.0, 1.0), () => InLock(0.0))) yield return true;
				}
				if (Chance(0.3)) foreach (bool _ in Move(h, R(0.05, 0.4), () => InLock(0.2))) yield return true;
			}
			h.Grip = 0f;
			foreach (bool _ in Move(h, R(0.1, 0.4), () => Rest(h))) yield return true;
		}

		/// <summary>The buttons under a finger on the operator display; null: there's no such display here.</summary>
		private static TouchElement[] OnDisplay(TrainBase train)
		{
			if (train == null || VrConductor.Active || !train.Cars[train.DriverCar].CarSections.TryGetValue(CarSectionType.Interior, out CarSection cab) || cab.Groups == null) return null;
			int g = cab.CurrentAdditionalGroup + 1;
			TouchElement[] z = g >= 0 && g < cab.Groups.Length ? cab.Groups[g].TouchElements : null;
			return z != null && z.Length > 0 && z.All(t => t.Element?.internalObject != null) ? z : null;
		}

		/// <summary>The hand with its fingertip on one of them, so far in (metres; negative: out in front of it).</summary>
		private static Pose TipOn(Hand h, TouchElement z, double along, bool edge = false)
		{
			Vector3 at = edge ? VrSelfTest.SideOf(z) : VrSelfTest.Centre(z), into = Vector3.Normalize(VrSelfTest.Centre(z) - VrSelfTest.FrontOf(z));
			return TipAt(h, at + into * along, into);
		}

		/// <summary>The operator display: one button of it after another, tapped, held, or slid off.</summary>
		private static IEnumerable<bool> Display(Hand h)
		{
			h.Doing = "on the display";
			Did("display");
			for (int k = random.Next(2, 12); k > 0; k--)
			{
				TouchElement[] on = OnDisplay(TrainManager.PlayerTrain);
				if (on == null) yield break;
				TouchElement z = on[random.Next(on.Length)];
				double deep = R(-0.002, 0.006);
				foreach (bool _ in Move(h, R(0.05, 0.3), () => TipOn(h, z, -0.05))) yield return true;
				foreach (bool _ in Move(h, R(0.0, 0.15), () => TipOn(h, z, deep))) yield return true;
				Did("tap on the display");
				if (Chance(0.2)) foreach (bool _ in Move(h, R(0.0, 1.0), () => TipOn(h, z, 0.0))) yield return true;
				if (Chance(0.1)) foreach (bool _ in Move(h, R(0.0, 0.1), () => TipOn(h, z, 0.0, true))) yield return true;
				foreach (bool _ in Move(h, R(0.03, 0.2), () => TipOn(h, z, -0.05))) yield return true;
			}
		}

		/// <summary>The radio: off the belt or out of the other hand, talked into while it's waved about, let go anywhere.</summary>
		private static IEnumerable<bool> Radio(Hand h)
		{
			h.Doing = "on the radio";
			Did("radio");
			Pose OnIt()
			{
				VrRadio.GripFor(h.H, VrRadio.Position, VrRadio.Right, VrRadio.Up, VrRadio.Into, VrRenderer.PlayerScale, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z);
				return FromWorld(p, x, y, z);
			}
			foreach (bool _ in Move(h, R(0.1, 0.6), OnIt)) yield return true;
			if (Chance(0.1)) h.Trigger = 1f;
			foreach (bool _ in Close(h, 1f, R(0.0, 0.15))) yield return true;
			if (VrRadio.Holder != h.H) { h.Grip = h.Trigger = 0f; yield break; }
			for (int k = random.Next(1, 6); k > 0; k--)
			{
				h.Trigger = Chance(0.7) ? 1f : (float)random.NextDouble();
				Pose to = new Pose { P = head.P + new Vector3(R(-0.4, 0.4), R(-0.7, 0.1), R(-0.6, -0.1)), Q = Random(1.0) };
				foreach (bool _ in Move(h, R(0.03, 0.7), () => to)) yield return true;
				if (Chance(0.7)) h.Trigger = 0f;
				if (Chance(0.05)) { h.Tracked = false; foreach (bool _ in Wait(R(0.02, 0.6))) yield return true; h.Tracked = true; }
				if (Chance(0.5)) foreach (bool _ in Wait(R(0.0, 0.4))) yield return true;
			}
			if (Chance(0.7)) h.Trigger = 0f;
			h.Grip = 0f;
			foreach (bool _ in Move(h, R(0.1, 0.4), () => Rest(h))) yield return true;
			h.Trigger = 0f;
		}

		/// <summary>The camera: off the chest or out of the other hand, waved about, a few photos, let go anywhere.</summary>
		private static IEnumerable<bool> Photo(Hand h)
		{
			h.Doing = "on the camera";
			Did("camera");
			try { if (VrPhoto.LastFile.Length > 0) System.IO.File.Delete(VrPhoto.LastFile); } // (the last one is enough to look at)
			catch (System.IO.IOException) { }
			Pose OnIt()
			{
				VrPhoto.GripFor(h.H, VrPhoto.Position, VrPhoto.Up, VrPhoto.Ahead, VrRenderer.PlayerScale, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z);
				return FromWorld(p, x, y, z);
			}
			foreach (bool _ in Move(h, R(0.1, 0.6), OnIt)) yield return true;
			if (Chance(0.1)) h.Trigger = 1f;
			foreach (bool _ in Close(h, 1f, R(0.0, 0.15))) yield return true;
			if (VrPhoto.Holder != h.H) { h.Grip = h.Trigger = 0f; yield break; }
			h.Trigger = 0f;
			for (int k = random.Next(1, 6); k > 0; k--)
			{
				Pose to = new Pose { P = head.P + new Vector3(R(-0.5, 0.5), R(-0.6, 0.2), R(-0.6, -0.1)), Q = Random(1.0) };
				foreach (bool _ in Move(h, R(0.03, 0.7), () => to)) yield return true;
				if (Chance(0.6)) h.Trigger = Chance(0.8) ? 1f : (float)random.NextDouble();
				foreach (bool _ in Wait(R(0.0, 0.8))) yield return true;
				if (Chance(0.9)) h.Trigger = 0f;
				if (Chance(0.05)) { h.Tracked = false; foreach (bool _ in Wait(R(0.02, 0.6))) yield return true; h.Tracked = true; }
			}
			if (Chance(0.7)) h.Trigger = 0f;
			h.Grip = 0f;
			foreach (bool _ in Move(h, R(0.1, 0.4), () => Rest(h))) yield return true;
			h.Trigger = 0f;
		}

		/// <summary>The roll signs' key: off the belt or out of a hole, into one that's near and wound; pulled out, left there, or
		/// waved about.</summary>
		private static IEnumerable<bool> SignKey(Hand h)
		{
			h.Doing = "on the signs' key";
			Did("signs' key");
			TrainBase train = TrainManager.PlayerTrain;
			double scale = VrRenderer.PlayerScale;
			Pose OnIt()
			{
				VrRollsign.GripFor(h.H, VrRollsign.Position, VrRollsign.Up, VrRollsign.Into, scale, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z);
				return FromWorld(p, x, y, z);
			}
			foreach (bool _ in Move(h, R(0.1, 0.6), OnIt)) yield return true;
			foreach (bool _ in Close(h, 1f, R(0.0, 0.15))) yield return true;
			if (VrRollsign.Holder != h.H) { h.Grip = 0f; yield break; }
			int car = VrRollsign.At == VrRollsign.Where.Hole ? VrRollsign.Car : train.CameraCar;
			VrRollsign.Sign sign = VrRollsign.At == VrRollsign.Where.Hole ? VrRollsign.In : VrRollsign.Signs[random.Next(VrRollsign.Signs.Count)];
			bool other = VrRollsign.At == VrRollsign.Where.Hole ? VrRollsign.Other : Chance(0.5);
			double angle = VrRollsign.At == VrRollsign.Where.Hole ? VrRollsign.Crank : R(-3.0, 3.0);
			Pose AtHole(double away)
			{
				if (!VrRollsign.Hole(train, car, sign, other, out Vector3 hole, out Vector3 inward, out Vector3 up)) return h.At;
				VrRollsign.AtWall(h.H, VrRollsign.SleeveAt(hole, inward, up, angle) - inward * away, inward, up, scale, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z);
				return FromWorld(p, x, y, z);
			}
			if (VrRollsign.Hole(train, car, sign, other, out Vector3 mouth, out _, out _) && Near(mouth, 1.7))
			{
				Did("winding");
				foreach (bool _ in Move(h, R(0.1, 0.8), () => AtHole(0.10))) yield return true;
				foreach (bool _ in Move(h, R(0.05, 0.4), () => AtHole(0.0))) yield return true;
				for (int k = random.Next(1, 6); k > 0; k--)
				{
					double from = angle, to = angle + R(-20.0, 20.0), time = R(0.2, 3.0), start = now;
					while (now - start < time)
					{
						angle = from + (to - from) * (now - start) / time;
						h.At = AtHole(0.0);
						yield return true;
					}
					if (Chance(0.05)) { h.Tracked = false; foreach (bool _ in Wait(R(0.02, 0.6))) yield return true; h.Tracked = true; }
					if (Chance(0.3)) foreach (bool _ in Wait(R(0.0, 1.0))) yield return true;
				}
				if (Chance(0.5)) foreach (bool _ in Move(h, R(0.05, 0.4), () => AtHole(0.2))) yield return true;
			}
			else
			{
				for (int k = random.Next(1, 4); k > 0; k--)
				{
					Pose to = new Pose { P = head.P + new Vector3(R(-0.5, 0.5), R(-0.7, 0.3), R(-0.6, -0.1)), Q = Random(1.0) };
					foreach (bool _ in Move(h, R(0.03, 0.7), () => to)) yield return true;
				}
			}
			h.Grip = 0f;
			foreach (bool _ in Move(h, R(0.1, 0.4), () => Rest(h))) yield return true;
		}

		/// <summary>The front sign's knob: gripped, and turned with the wrist.</summary>
		private static IEnumerable<bool> Knob(Hand h)
		{
			h.Doing = "on the front sign's knob";
			Did("front sign");
			TrainBase train = TrainManager.PlayerTrain;
			double wrist = R(1.5, 4.0);
			Pose OnIt()
			{
				if (!VrFrontSign.Dial(train, out Vector3 at, out Vector3 inward, out Vector3 up)) return h.At;
				VrFrontSign.OnKnob(h.H, at - inward * VrFrontSign.Height, inward, up, wrist, VrRenderer.PlayerScale, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z);
				return FromWorld(p, x, y, z);
			}
			foreach (bool _ in Move(h, R(0.1, 0.6), OnIt)) yield return true;
			for (int k = random.Next(1, 4); k > 0; k--)
			{
				foreach (bool _ in Close(h, 1f, R(0.0, 0.15))) yield return true;
				double from = wrist, to = wrist + R(-3.0, 3.0), time = R(0.05, 0.8), start = now;
				while (now - start < time)
				{
					wrist = from + (to - from) * (now - start) / time;
					h.At = OnIt();
					yield return true;
				}
				foreach (bool _ in Close(h, 0f, R(0.0, 0.15))) yield return true;
			}
			h.Grip = 0f;
			foreach (bool _ in Move(h, R(0.1, 0.4), () => Rest(h))) yield return true;
		}

		/// <summary>A window's top bar or a cord's handle: taken, and pulled about.</summary>
		private static IEnumerable<bool> Pull(Hand h, string name, Func<Vector3> handle, Func<Vector3> down, double travel)
		{
			h.Doing = "on the " + name;
			Did(name);
			Pose At(double pulled)
			{
				Quat q = Yaw();
				Vector3 z = Turn(q, new Vector3(0, 0, 1)); // the fist's middle is HandReach along -z
				return new Pose { P = ToRoom(handle()) + ToRoomDirection(down()) * pulled / VrRenderer.PlayerScale + z * (VrKey.HandReach / VrRenderer.PlayerScale), Q = q };
			}
			foreach (bool _ in Move(h, R(0.1, 0.5), () => At(0.0))) yield return true;
			foreach (bool _ in Close(h, 1f, R(0.0, 0.15))) yield return true;
			Vector3 start = h.At.P;
			for (int k = random.Next(1, 5); k > 0; k--)
			{
				Vector3 to = start + ToRoomDirection(down()) * R(-1.0, 1.5) * travel + new Vector3(R(-0.05, 0.05), 0.0, R(-0.05, 0.05));
				foreach (bool _ in Move(h, R(0.05, 0.6), () => new Pose { P = to, Q = h.At.Q })) yield return true;
				if (Chance(0.4)) foreach (bool _ in Wait(R(0.0, 2.0))) yield return true;
			}
			h.Grip = 0f;
			yield return true;
		}

		private static IEnumerable<bool> Wander(Hand h, double time)
		{
			h.Doing = "waving";
			Did("wave");
			for (double until = now + time; now < until;)
			{
				Pose to = new Pose { P = head.P + new Vector3(R(-0.8, 0.8), R(-0.9, 0.5), R(-0.8, 0.6)), Q = Random(1.0) };
				if (Chance(0.3)) h.Grip = (float)random.NextDouble();
				if (Chance(0.3)) h.Trigger = (float)random.NextDouble();
				h.Curled = Chance(0.5);
				h.ThumbTouch = Chance(0.5);
				if (Chance(0.05)) h.Tracked = !h.Tracked;
				if (Chance(0.02)) { h.On = false; foreach (bool _ in Wait(R(0.1, 2.0))) yield return true; h.On = true; }
				foreach (bool _ in Move(h, R(0.0, 0.4), () => to)) yield return true;
			}
			h.Open();
			yield return true;
		}

		private static IEnumerable<bool> PointAtBoard(Hand h, Vector3 board)
		{
			h.Doing = "pointing at a board";
			Did("point at a board");
			Vector3 d = board - FromRoom(head.P);
			d = Vector3.Normalize(d);
			foreach (bool _ in Move(h, R(0.1, 0.4), () => TipAt(h, FromRoom(head.P) + d * (0.55 * VrRenderer.PlayerScale), d))) yield return true;
			foreach (bool _ in Wait(R(0.1, 1.2))) yield return true;
		}

		private static IEnumerable<bool> Button(Hand h, Action<bool> set, double time, string name)
		{
			h.Doing = name;
			Did(name);
			set(true);
			foreach (bool _ in Wait(time)) yield return true;
			set(false);
			yield return true;
		}

		/// <summary>The menu button: the pause panel, anything on it clicked at random, and back.</summary>
		private static IEnumerable<bool> PausePanel(Hand left)
		{
			left.Doing = "in the pause panel";
			Did("pause panel");
			left.Menu = true;
			foreach (bool _ in Wait(R(0.03, 0.2))) yield return true;
			left.Menu = false;
			for (double until = now + R(0.3, 5.0); now < until && VrMenu.InGameOpen;)
			{
				Hand h = Chance(0.7) ? left : hands[1];
				double px = R(0, 1800), py = R(0, 1000);
				if (Chance(0.8))
				{
					VrMenu.Hit[] at = VrMenu.Shown == VrMenu.Page.Pause ? new[] { VrMenu.Hit.Settings, VrMenu.Hit.ToMenu, VrMenu.Hit.Settings } : new[] { VrMenu.Hit.Less, VrMenu.Hit.More, VrMenu.Hit.More, VrMenu.Hit.Less, VrMenu.Hit.Less, VrMenu.Hit.Done };
					VrMenu.Centre(at[random.Next(at.Length)], random.Next(VrSettings.All.Count), out px, out py);
				}
				VrMenu.PanelPoint(px, py, out Vector3 point);
				h.OwnAim = true;
				h.Aim = new Pose { P = h.At.P, Q = Facing(InRoom(point) - h.At.P) };
				foreach (bool _ in Wait(R(0.02, 0.2))) yield return true;
				h.Trigger = 1f;
				Did("panel click");
				foreach (bool _ in Wait(R(0.02, 0.15))) yield return true;
				h.Trigger = 0f;
				if (Chance(0.05)) { h.Grip = 1f; foreach (bool _ in Wait(0.1)) yield return true; h.Grip = 0f; }
				foreach (bool _ in Wait(R(0.03, 0.2))) yield return true;
			}
			foreach (Hand h in hands) { h.OwnAim = false; h.Trigger = 0f; }
			while (VrMenu.InGameOpen)
			{
				left.Menu = true;
				foreach (bool _ in Wait(0.05)) yield return true;
				left.Menu = false;
				foreach (bool _ in Wait(0.1)) yield return true;
			}
		}

		/// <summary>One stick, pushed about for a while.</summary>
		private static IEnumerable<bool> Stick(Hand h)
		{
			Did(h.H == 0 ? "left stick" : "right stick");
			double a = R(0.0, 2.0 * Math.PI), size = R(0.2, 1.0);
			h.StickX = (float)(Math.Cos(a) * size);
			h.StickY = (float)(Math.Sin(a) * size);
			foreach (bool _ in Wait(Chance(0.3) ? R(1.0, 4.0) : R(0.05, 0.8))) yield return true;
			h.StickX = h.StickY = 0f;
			yield return true;
		}

		/// <summary>The stick click held: sit down or stand up (for real first, as told; now and then the wrong way round).</summary>
		private static IEnumerable<bool> SitOrStand(Hand h)
		{
			Did("sit or stand");
			h.StickX = h.StickY = 0f;
			bool up = VrWalk.Seated || VrConductor.Active;
			if (Chance(0.85)) foreach (bool _ in MoveHead(0.4, new Vector3(head.P.X, up ? StandingUp : Sitting, head.P.Z), head.Q)) yield return true;
			h.StickClick = true;
			foreach (bool _ in Wait(R(0.65, 1.2))) yield return true;
			h.StickClick = false;
			foreach (bool _ in Wait(0.2)) yield return true;
		}

		private static IEnumerable<bool> MoveHead(double time, Vector3 to, Quat q)
		{
			double left = time;
			do
			{
				head = Blend(head, new Pose { P = to, Q = q }, left <= dt ? 1.0 : dt / left);
				left -= dt;
				yield return true;
			} while (left > 0.0);
		}

		private static double headHome = Sitting;

		private static IEnumerable<bool> LookAbout()
		{
			while (true)
			{
				headHome = VrWalk.Seated ? Sitting : StandingUp;
				bool far = Chance(0.05);
				Vector3 to = new Vector3(R(-0.3, 0.3) * (far ? 4.0 : 1.0), headHome + (Chance(0.05) ? -0.6 : R(-0.08, 0.05)), R(-0.3, 0.3) * (far ? 4.0 : 1.0));
				double yaw = Chance(0.1) ? R(-Math.PI, Math.PI) : R(-1.6, 1.6), pitch = R(-0.8, 0.5);
				Quat q = Facing(new Vector3(-Math.Sin(yaw) * Math.Cos(pitch), Math.Sin(pitch), -Math.Cos(yaw) * Math.Cos(pitch)));
				foreach (bool _ in MoveHead(R(0.1, 1.5), to, q)) yield return true;
				if (Chance(0.5)) foreach (bool _ in Wait(R(0.0, 2.0))) yield return true;
				if (Chance(0.02)) { headLost = true; foreach (bool _ in Wait(R(0.05, 1.0))) yield return true; headLost = false; }
			}
		}

		private static void Give(Hand h)
		{
			TrainBase train = TrainManager.PlayerTrain;
			h.Open();
			double p = random.NextDouble();
			if (p < 0.08 && OnDisplay(train) is TouchElement[] zones && Near(VrSelfTest.Centre(zones[0]), 1.7)) { h.Act = Display(h).GetEnumerator(); return; }
			if (p < 0.40)
			{
				List<VrCabButtons.Button> near = VrCabButtons.Buttons.Where(b => b.Placed && Near(b.Face, 1.7)).ToList();
				if (near.Count > 0)
				{
					VrCabButtons.Button b = near[random.Next(near.Count)];
					h.Act = Press(h, b.Def.Name, Math.Max(0.002, b.Def.Travel), () => new KeyValuePair<Vector3, Vector3>(b.Face, b.Push)).GetEnumerator();
					return;
				}
			}
			if (p < 0.60 && VrCabHandle.HandleCount > 0)
			{
				int i = random.Next(VrCabHandle.HandleCount);
				if (VrCabHandle.HoldAt(i, h.H, VrRenderer.PlayerScale, out Vector3 at, out _, out _, out _, out _, out _) && Near(at, 1.7))
				{
					h.Act = Lever(h, i).GetEnumerator();
					return;
				}
			}
			if (p < 0.72 && VrKey.InUse) { h.Act = Key(h).GetEnumerator(); return; }
			if (p < 0.80)
			{
				foreach (VrWindow.Window w in VrWindow.Windows.OrderBy(w => random.Next()))
				{
					if (!VrWindow.Where(train, w, out Vector3 at, out _, out _) || !Near(at, 1.7)) continue;
					h.Act = Pull(h, "window", () => { VrWindow.Where(train, w, out Vector3 a, out _, out _); return a; }, () => { VrWindow.Where(train, w, out _, out Vector3 d, out _); return d; }, w.Travel).GetEnumerator();
					return;
				}
				foreach (VrCord.Cord c in VrCord.Cords.OrderBy(c => random.Next()))
				{
					if (!VrCord.Where(c, out Vector3 at, out _) || !Near(at, 1.7)) continue;
					h.Act = Pull(h, "cord", () => { VrCord.Where(c, out Vector3 a, out _); return a; }, () => { VrCord.Where(c, out _, out Vector3 d); return d; }, c.Travel).GetEnumerator();
					return;
				}
			}
			if (p < 0.83)
			{
				VrRouteButtons.Button b = VrRouteButtons.Items.SelectMany(i => i.Buttons).FirstOrDefault(x => Near(x.Face, 2.5));
				if (b != null) { h.Act = Press(h, "a punch box", VrRouteButtons.Travel, () => new KeyValuePair<Vector3, Vector3>(b.Face, b.Push)).GetEnumerator(); return; }
			}
			if (p < 0.86 && VrZebra.Boards != null)
			{
				ConductorBoardNear(out Vector3? board);
				if (board != null) { h.Act = PointAtBoard(h, board.Value).GetEnumerator(); return; }
			}
			if (p < 0.88) { h.Act = Button(h, on => h.Primary = on, R(0.03, 0.8), "door button").GetEnumerator(); return; }
			if (p < 0.89) { h.Act = Button(h, on => h.Secondary = on, R(0.03, 1.5), "Y or B").GetEnumerator(); return; }
			if (p < 0.92 && VrRadio.Made && VrRadio.Enabled) { h.Act = Radio(h).GetEnumerator(); return; }
			if (p < 0.95 && VrPhoto.Made && VrPhoto.Enabled) { h.Act = Photo(h).GetEnumerator(); return; }
			if (p < 0.98 && VrRollsign.Made && !VrWalk.Seated) { h.Act = SignKey(h).GetEnumerator(); return; }
			if (p < 0.98 && VrFrontSign.Made && VrFrontSign.Dial(train, out Vector3 dial, out _, out _) && Near(dial, 1.7)) { h.Act = Knob(h).GetEnumerator(); return; }
			h.Act = Wander(h, R(0.3, 2.0)).GetEnumerator();
		}

		private static void ConductorBoardNear(out Vector3? at)
		{
			at = null;
			Vector3 eye = FromRoom(head.P);
			double best = 25.0;
			foreach (var b in VrZebra.Boards)
			{
				double d = (b.Position - eye).Norm();
				if (d < best) { best = d; at = b.Position; }
			}
		}

		/// <summary>Both hands open and away, wherever they were; then nothing may still be held.</summary>
		private static IEnumerable<bool> LetGo(string when)
		{
			foreach (Hand h in hands) { h.Act = h.Thumb = null; h.Open(); h.Doing = "away"; }
			if (VrMenu.InGameOpen)
			{
				hands[0].Menu = true;
				foreach (bool _ in Wait(0.1)) yield return true;
				hands[0].Menu = false;
			}
			for (double until = now + 1.2; now < until;)
			{
				foreach (Hand h in hands)
				{
					Pose to = Rest(h);
					to.P += Turn(Yaw(), new Vector3(0.0, 0.1, 0.55)); // behind you: clear of everything
					h.At = Blend(h.At, to, 0.2);
				}
				yield return true;
			}
			NothingHeld(when);
		}

		private static IEnumerable<bool> Hands()
		{
			foreach (bool _ in MeasureTips()) yield return true;
			headAct = LookAbout().GetEnumerator();
			double nextRest = now + 10.0, nextEvent = now + 15.0;
			while (now < seconds)
			{
				bool panel = VrMenu.InGameOpen;
				// (thrown every frame, whether or not they can be used: or else how long a hand was busy changed the whole run)
				bool[] stick = { Chance(dt * 0.35), Chance(dt * 0.35) };
				bool sit = Chance(dt * 0.05), pause = Chance(dt * 0.05);
				foreach (Hand h in hands)
				{
					if (h.Act == null && !panel) With(h.Dice, () => Give(h));
					if (h.Thumb == null && !panel && stick[h.H]) h.Thumb = Stick(h).GetEnumerator();
				}
				if (!panel && sit) hands[VrComfort.WalkHand].Thumb = SitOrStand(hands[VrComfort.WalkHand]).GetEnumerator();
				if (!panel && pause) { hands[1].Act = null; hands[1].Open(); hands[0].Act = PausePanel(hands[0]).GetEnumerator(); hands[1].Doing = "in the pause panel"; }
				if (now > nextEvent)
				{
					nextEvent = now + R(8.0, 25.0);
					int e = random.Next(4);
					Did("headset event");
					Log(new[] { "the headset is re-centred", "the headset comes off for a moment", "the headset's own menu opens for a moment", "the headset is taken off and put on in one frame" }[e]);
					if (e == 0) pretendEvent(6);
					else
					{
						pretendEvent(e == 2 ? 2 : 0);
						if (e != 3) foreach (bool _ in Wait(R(0.2, 1.5))) yield return true;
						pretendEvent(e == 2 ? 3 : 1);
					}
				}
				if (now > nextRest)
				{
					foreach (bool _ in LetGo("at " + now.ToString("0.0", Inv) + " s")) yield return true;
					nextRest = now + R(8.0, 14.0);
				}
				yield return true;
			}
			foreach (bool _ in LetGo("at the end")) yield return true;
			Log(string.Format(Inv, "clicks {0}, window grabs {1}, key in a lock {2}x and out {3}x, talked {4}x, panel at {5}.",
				VrCabButtons.Buttons.Sum(b => b.Clicks), VrWindow.Grabs, VrKey.Inserts, VrKey.Removals, VrIntercom.Calls, VrMenu.Shown));
		}

		// ---- the headset at bad moments ----

		private static Vector3 roomWas;

		/// <summary>Do this, wait, then see that the picture is back (or, when it can't be, that the game goes on).</summary>
		private static IEnumerable<bool> Trouble(string name, Action what, double wait, bool comesBack = true, bool seatStays = false)
		{
			TrainBase train = TrainManager.PlayerTrain;
			Vector3 was = VrRenderer.LastPlace; // (in its car, when it was last drawn: the train may run on without a picture)
			Vector3 mark = new Vector3(0.6, 1.0, -0.8); // a place in your room
			if (VrRenderer.HeadTracked) roomWas = VrWalk.ToCar(train.Cars[train.CameraCar], FromRoom(mark)); // (else as the headset last had it)
			int car = train.CameraCar;
			pretendStats(stats, stats.Length);
			long before = Read(Stat.Drawn);
			Log("--- " + name);
			Did(name);
			noPictureExpected = !comesBack;
			what();
			foreach (bool _ in Wait(wait)) yield return true;
			pretendStats(stats, stats.Length);
			long after = Read(Stat.Drawn);
			foreach (bool _ in Wait(0.5)) yield return true;
			pretendStats(stats, stats.Length);
			bool back = Read(Stat.Drawn) > after + 5;
			Vector3 at = VrRenderer.LastPlace;
			bool paused = Program.Renderer.CurrentInterface == InterfaceType.Pause;
			Log(string.Format(Inv, "{0}: {1} picture(s) during, {2} after; the eye moved {3:0.00} m{4}{5}.", name, after - before, back ? "pictures" : "NO pictures", (at - was).Norm(), car == train.CameraCar ? "" : " to another car", paused ? "; paused" : ""));
			if (comesBack && !back) Problem("headset lost", "after \"" + name + "\" the headset gets no more pictures");
			double slid = (VrWalk.ToCar(train.Cars[train.CameraCar], FromRoom(mark)) - roomWas).Norm();
			if (seatStays && slid > 0.02) Problem("seat moved", string.Format(Inv, "\"{0}\" moved the cab {1:0.00} m in the room", name, slid));
			// re-centring moves you on purpose, but never out of the seat or through a wall
			if ((at - was).Norm() > 0.25) Problem("view jumped", string.Format(Inv, "\"{0}\" moved the eye {1:0.00} m ({2})", name, (at - was).Norm(), VrWalk.Seated ? "sitting" : "standing"));
			if (paused && VrMenu.InGameOpen && back)
			{
				hands[0].Menu = true;
				foreach (bool _ in Wait(0.1)) yield return true;
				hands[0].Menu = false;
				foreach (bool _ in Wait(0.2)) yield return true;
				if (Program.Renderer.CurrentInterface == InterfaceType.Pause) Problem("stuck paused", "after \"" + name + "\" the menu button doesn't let the game go on");
			}
			noPictureExpected = false;
		}

		/// <summary>Taken off for a few seconds: the game waits by itself, the menu button lets it go on once it's back; and played on
		/// at the desktop meanwhile, it isn't stopped again.</summary>
		private static IEnumerable<bool> OffForLong()
		{
			bool Paused() => Program.Renderer.CurrentInterface == InterfaceType.Pause;
			foreach (bool played in new[] { false, true })
			{
				string name = "taken off for " + (played ? "ten seconds, played on at the desktop" : "five seconds");
				Log("--- " + name);
				Did(name);
				noPictureExpected = true;
				pretendEvent(0);
				foreach (bool _ in Wait(1.5)) yield return true;
				if (Paused()) Problem("paused too soon", "the headset off for 1.5 s, and the game waits already");
				foreach (bool _ in Wait(3.5)) yield return true;
				if (!Paused()) Problem("not paused", "the headset off for five seconds, and the train runs on");
				if (played)
				{
					Program.Renderer.CurrentInterface = InterfaceType.Normal; // as the Pause key does
					double at = Program.CurrentRoute.SecondsSinceMidnight;
					foreach (bool _ in Wait(5.0)) yield return true;
					if (Paused() || Program.CurrentRoute.SecondsSinceMidnight - at < 3.0) Problem("stopped again", "played on at the desktop without the headset, the game was stopped again");
					if (!VrRenderer.Alone) Problem("not alone", "played on without the headset, the doors still wait for a conductor who isn't there");
				}
				pretendEvent(1);
				foreach (bool _ in Wait(0.7)) yield return true;
				if (VrMenu.InGameOpen == played) Problem("panel", "back in the headset " + (played ? "after playing on, the pause panel is still up" : "the pause panel isn't there"));
				if (!played)
				{
					hands[0].Menu = true;
					foreach (bool _ in Wait(0.1)) yield return true;
					hands[0].Menu = false;
					foreach (bool _ in Wait(0.2)) yield return true;
				}
				if (Paused() || VrMenu.InGameOpen) Problem("stuck paused", "after \"" + name + "\" the game doesn't go on");
				noPictureExpected = false;
				Log(name + ": done.");
			}
		}

		/// <summary>The cable falls out with the headset on, and the player goes on at the desktop. It's found again, but it lies on the
		/// table: the game isn't stopped for that. Put on, the picture is there (DESIGN §17.44).</summary>
		private static IEnumerable<bool> FoundNotWorn()
		{
			bool Paused() => Program.Renderer.CurrentInterface == InterfaceType.Pause;
			const string name = "the cable out, played on at the desktop, in again with the headset off";
			Log("--- " + name);
			Did(name);
			noPictureExpected = true;
			pretendEvent(10);
			foreach (bool _ in Wait(2.0)) yield return true;
			if (!Paused()) Problem("not paused", "the headset gone for two seconds, and the train runs on");
			Program.Renderer.CurrentInterface = InterfaceType.Normal; // as the Pause key does
			foreach (bool _ in Wait(1.0)) yield return true;
			pretendEvent(13);
			pretendEvent(12);
			VrRenderer.LookNow();
			double at = Program.CurrentRoute.SecondsSinceMidnight;
			foreach (bool _ in Wait(8.0)) yield return true;
			if (Paused() || Program.CurrentRoute.SecondsSinceMidnight - at < 4.0) Problem("stopped again", "played on at the desktop, the game was stopped by a headset that nobody wears");
			if (!VrRenderer.Alone) Problem("not alone", "the headset found but not worn, the doors wait for a conductor who isn't there");
			pretendStats(stats, stats.Length);
			long before = Read(Stat.Drawn);
			pretendEvent(1);
			foreach (bool _ in Wait(1.5)) yield return true;
			pretendStats(stats, stats.Length);
			bool back = Read(Stat.Drawn) > before + 20;
			if (!back) Problem("headset lost", "after \"" + name + "\" and put on, the headset gets no pictures");
			if (Paused() || VrMenu.InGameOpen) Problem("panel", "back in the headset after playing on, the pause panel is up");
			noPictureExpected = false;
			Log(name + ": done, " + (back ? "pictures" : "NO pictures") + ".");
		}

		private static IEnumerable<bool> Headset()
		{
			foreach (bool _ in MeasureTips()) yield return true;
			Func<IEnumerable<bool>>[] all =
			{
				() => Trouble("taken off for a second", () => pretendEvent(0), 1.0, false), () => Trouble("put back on", () => pretendEvent(1), 0.3),
				() => OffForLong(),
				() => Trouble("its own menu opens", () => pretendEvent(2), 1.0), () => Trouble("its own menu closes", () => pretendEvent(3), 0.3),
				() => Trouble("re-centred", () => pretendEvent(6), 0.3),
				() => Trouble("only the head's turn is known", () => headTurnOnly = true, 0.5), () => Trouble("its place is known again", () => headTurnOnly = false, 0.3),
				() => Trouble("the headset can't see where it is", () => headLost = true, 0.5, false), () => Trouble("it can again", () => headLost = false, 0.3),
				() => Trouble("other controllers", () => pretendEvent(11), 0.3),
				// (put back on, looking to the side; then after sitting down somewhere else: DESIGN §17.44)
				() => Trouble("the session is stopped", () => pretendEvent(4), 1.5, false),
				() => Trouble("the session is offered again, looking to the side", () => { head.Q = new Quat { Y = Math.Sin(0.4), W = Math.Cos(0.4) }; pretendEvent(5); }, 1.5, true, true),
				() => Trouble("looking ahead", () => head.Q = new Quat { W = 1.0 }, 0.3, true, true),
				() => Trouble("the session is stopped once more", () => pretendEvent(4), 1.0, false),
				() => Trouble("the session is offered again, 1.2 m away", () => { head.P += new Vector3(1.2, 0.0, 0.0); pretendEvent(5); }, 1.5),
				() => Trouble("re-centred back where it was", () => { head.P -= new Vector3(1.2, 0.0, 0.0); pretendEvent(6); }, 0.5),
				() => Trouble("xrWaitFrame fails once", () => pretendFail("xrWaitFrame", -2, 1), 0.5),
				() => Trouble("xrBeginFrame fails once", () => pretendFail("xrBeginFrame", -2, 1), 0.5),
				() => Trouble("xrLocateViews fails once", () => pretendFail("xrLocateViews", -2, 1), 0.5),
				() => Trouble("xrSyncActions fails for a while", () => pretendFail("xrSyncActions", -2, 40), 1.0),
				() => Trouble("xrLocateSpace fails for a while", () => pretendFail("xrLocateSpace", -2, 400), 1.0),
				() => Trouble("xrAcquireSwapchainImage fails once", () => pretendFail("xrAcquireSwapchainImage", -2, 1), 0.5),
				() => Trouble("xrAcquireSwapchainImage fails for a while", () => pretendFail("xrAcquireSwapchainImage", -2, 60), 1.5),
				() => Trouble("xrWaitSwapchainImage times out", () => pretendFail("xrWaitSwapchainImage", 1, 3), 0.7),
				() => Trouble("xrReleaseSwapchainImage fails once", () => pretendFail("xrReleaseSwapchainImage", -2, 1), 0.5),
				() => Trouble("xrEndFrame fails once", () => pretendFail("xrEndFrame", -2, 1), 0.5),
				() => Trouble("xrEndFrame fails for a while", () => pretendFail("xrEndFrame", -2, 60), 1.5),
				() => Trouble("xrWaitFrame fails for half a second", () => pretendFail("xrWaitFrame", -2, 30), 1.5),
				() => Trouble("the cable is out", () => pretendEvent(10), 7.0, false), () => Trouble("the cable is in again", () => pretendEvent(12), 6.0),
				() => Trouble("the session is lost, and can be had again", () => pretendEvent(7), 6.5),
				() => Trouble("nothing but errors", () => pretendFail("xrWaitFrame", -2, 100000), 3.0, false), () => Trouble("no more errors", () => pretendEvent(12), 6.0),
				() => FoundNotWorn()
			};
			for (int round = 0; round < 2; round++)
			{
				Log(round == 0 ? "sitting" : "standing, walked away from the seat");
				if (round == 1)
				{
					foreach (bool _ in SitOrStand(hands[VrComfort.WalkHand])) yield return true;
					hands[VrComfort.WalkHand].StickY = -1f;
					foreach (bool _ in Wait(1.5)) yield return true;
					hands[VrComfort.WalkHand].StickY = 0f;
				}
				foreach (Func<IEnumerable<bool>> t in all) foreach (bool _ in t()) yield return true;
			}
			foreach (bool _ in HeldButtons()) yield return true;
			foreach (bool _ in MeasureHeld()) yield return true;
			foreach (string end in new[] { "the headset says its session is lost", "its software says it is going", "the player quits from its menu", "its software dies without a word" })
			{
				int e = end.Contains("lost") ? 7 : end.Contains("going") ? 9 : end.Contains("quits") ? 8 : 10;
				if (What == "headset" && seed % 4 != e % 4) continue; // one end a run: the seed picks it
				double at = now;
				long framesAt = frames;
				Log("--- " + end);
				Did(end);
				pretendEvent(e);
				foreach (bool _ in Wait(4.0)) yield return true;
				Log(string.Format(Inv, "{0}: the game goes on ({1} frames in {2:0.0} s), headset running {3}.", end, frames - framesAt, now - at, VrRenderer.HeadTracked));
			}
		}

		/// <summary>A button held in when the headset comes off, its menu opens or the controller drops out must not stay in.</summary>
		private static IEnumerable<bool> HeldButtons()
		{
			if (!VrWalk.Seated && !VrConductor.Active) foreach (bool _ in SitOrStand(hands[VrComfort.WalkHand])) yield return true;
			Hand h = hands[1];
			foreach (VrCabButtons.Button b in VrCabButtons.Buttons.Where(b => b.Placed && Near(b.Face, 1.7)).Take(20).ToList())
			{
				foreach (int how in new[] { 0, 1, 2 })
				{
					h.Open();
					double deep = 2.0 * Math.Max(0.002, b.Def.Travel);
					foreach (bool _ in Move(h, 0.25, () => TipAt(h, b.Face - b.Push * 0.05, b.Push))) yield return true;
					foreach (bool _ in Move(h, 0.25, () => TipAt(h, b.Face + b.Push * deep, b.Push))) yield return true;
					if (b.Holder != 1) { Problem("can't press", "the fingertip on " + b.Def.Name + " doesn't press it"); break; }
					string way = how == 0 ? "the headset comes off" : how == 1 ? "the headset's own menu opens" : "the controller drops out";
					if (how == 0) pretendEvent(0); else if (how == 1) pretendEvent(2); else h.On = false;
					Did("button held while " + way);
					foreach (bool _ in Wait(how == 2 ? 0.6 : 0.4)) yield return true; // (a hand lost for less than 0.3 s goes on holding, and the PA has a tail)
					if (b.Holder >= 0 || b.CommandDown || b.Depth > 0.05 && !b.Latched) Problem("held by nothing", b.Def.Name + " held in, " + way + ": it stays in" + (b.CommandDown ? ", its command held down" : ""));
					if (VrIntercom.On != VrIntercom.Line.None) Problem("held by nothing", b.Def.Name + " held in, " + way + ": the " + VrIntercom.On + " stays on");
					h.At = Rest(h);
					h.On = true;
					if (how == 0) pretendEvent(1); else if (how == 1) pretendEvent(3);
					foreach (bool _ in Wait(0.15)) yield return true;
				}
			}
			foreach (bool _ in LetGo("after the buttons")) yield return true;
		}

		/// <summary>A handle held when the pause panel opens, the headset comes off or the controller drops out must not move
		/// by itself.</summary>
		private static IEnumerable<bool> MeasureHeld()
		{
			if (TrainManager.PlayerTrain.AI != null || VrCabHandle.HandleCount == 0) yield break;
			if (!VrWalk.Seated) foreach (bool _ in SitOrStand(hands[VrComfort.WalkHand])) yield return true;
			foreach (bool _ in Wait(0.5)) yield return true;
			for (int i = 0; i < VrCabHandle.HandleCount; i++)
			{
				foreach (int how in new[] { 0, 1, 2 })
				{
					Hand h = hands[1];
					int n = i;
					if (!VrCabHandle.HoldAt(n, 1, VrRenderer.PlayerScale, out _, out _, out _, out _, out bool pinched, out string name)) continue;
					h.Open();
					foreach (bool _ in Move(h, 0.4, () =>
					{
						VrCabHandle.HoldAt(n, 1, VrRenderer.PlayerScale, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z, out _, out _);
						return FromWorld(p, x, y, z);
					})) yield return true;
					foreach (bool _ in Close(h, 1f, 0.1)) yield return true;
					foreach (bool _ in Wait(0.2)) yield return true;
					if (!VrCabHandle.Holds(1)) { Problem("handle", "the hand at the " + name + " can't take it" + (pinched ? " (pinched)" : "")); h.Open(); continue; }
					if (VrCabHandle.ToTurn(1))
					{
						Pose across = TurnedAt(n, h);
						foreach (bool _ in Move(h, 0.3, () => across)) yield return true;
						if (VrCabHandle.ToTurn(1)) Problem("handle", "the hand on the " + name + " can't turn it to the window");
					}
					string was = VrCabHandle.StatusText.Replace("[", "").Replace("]", "");
					string way = how == 0 ? "the pause panel opens and the hand lets go to point" : how == 1 ? "the headset comes off and the hand lets go" : "the controller drops out";
					if (how == 0) { hands[0].Menu = true; foreach (bool _ in Wait(0.1)) yield return true; hands[0].Menu = false; }
					else if (how == 1) pretendEvent(0);
					else h.On = false;
					Pose there = h.At;
					there.P += Turn(Yaw(), new Vector3(0.05, 0.25, -0.35));
					foreach (bool _ in Move(h, 0.4, () => there)) yield return true;
					h.Grip = 0f;
					foreach (bool _ in Wait(0.4)) yield return true;
					if (how == 0) { hands[0].Menu = true; foreach (bool _ in Wait(0.1)) yield return true; hands[0].Menu = false; }
					else if (how == 1) pretendEvent(1);
					else h.On = true;
					foreach (bool _ in Wait(0.6)) yield return true;
					string isNow = VrCabHandle.StatusText.Replace("[", "").Replace("]", "");
					Log("the " + name + " held, " + way + ": " + was + " -> " + isNow);
					// (a master controller let go in power springs back: its deadman)
					if (was != isNow && !was.Contains("P")) Problem("moved by itself", "the " + name + " held, " + way + ": " + was + " became " + isNow);
					h.Open();
					foreach (bool _ in LetGo("after the " + name)) yield return true;
				}
			}
		}

		// ---- the start menu ----

		/// <summary>Points at something on the panel (or this place on it) and pulls the trigger, as often as `pulls`.</summary>
		private static IEnumerable<bool> Click(Hand h, VrMenu.Hit what, int index = -1, int pulls = 1)
		{
			if (!VrMenu.Centre(what, index, out double px, out double py)) yield break;
			foreach (bool _ in ClickAt(h, px, py, pulls)) yield return true;
		}

		private static IEnumerable<bool> ClickAt(Hand h, double px, double py, int pulls)
		{
			VrMenu.PanelPoint(px, py, out Vector3 point);
			h.OwnAim = true;
			h.Aim = new Pose { P = h.At.P, Q = Facing(InRoom(point) - h.At.P) };
			foreach (bool _ in Wait(R(0.04, 0.15))) yield return true;
			for (int i = 0; i < pulls; i++)
			{
				h.Trigger = 1f;
				foreach (bool _ in Wait(R(0.03, 0.12))) yield return true;
				h.Trigger = 0f;
				foreach (bool _ in Wait(R(0.04, 0.15))) yield return true;
			}
		}

		private static IEnumerable<bool> StartMenu()
		{
			foreach (Hand h in hands) h.At = Rest(h);
			foreach (bool _ in Wait(1.0)) yield return true;
			VrMenu.Hit[] onStart = { VrMenu.Hit.Train, VrMenu.Hit.Route, VrMenu.Hit.TrainUp, VrMenu.Hit.TrainDown, VrMenu.Hit.RouteUp, VrMenu.Hit.RouteDown, VrMenu.Hit.Driver, VrMenu.Hit.Conductor, VrMenu.Hit.AiConductor, VrMenu.Hit.Settings };
			VrMenu.Hit[] onSettings = { VrMenu.Hit.Less, VrMenu.Hit.More, VrMenu.Hit.More, VrMenu.Hit.Less, VrMenu.Hit.Done };
			if (seed == 3)
			{
				Log("the headset goes away for 7 s.");
				noPictureExpected = true;
				pretendEvent(10);
				foreach (bool _ in Wait(7.0)) yield return true;
				pretendEvent(12);
				foreach (bool _ in Wait(6.0)) yield return true;
				noPictureExpected = false;
				pretendStats(stats, stats.Length);
				long was = Read(Stat.Drawn);
				foreach (bool _ in Wait(0.5)) yield return true;
				pretendStats(stats, stats.Length);
				if (Read(Stat.Drawn) < was + 5) Problem("headset lost", "the start menu isn't back in the headset");
				else Log("the start menu is back in the headset.");
			}
			if (seed != 0)
			{
				for (double until = now + seconds; now < until;)
				{
					Hand h = hands[random.Next(2)];
					bool settings = VrMenu.Shown == VrMenu.Page.Settings;
					VrMenu.Hit[] all = settings ? onSettings : onStart;
					VrMenu.Hit what = all[random.Next(all.Length)];
					Did("click " + what);
					// (a double pull on Done must not press Quit, which lies under it)
					foreach (bool _ in Click(h, what, random.Next(settings ? VrSettings.All.Count : 20), Chance(0.3) ? 2 : 1)) yield return true;
					if (Chance(0.1)) foreach (bool _ in ClickAt(h, R(-200, 2000), R(-200, 900), 1)) yield return true; // somewhere: a row, or beside it
				}
				while (VrMenu.Shown == VrMenu.Page.Settings) foreach (bool _ in Click(hands[1], VrMenu.Hit.Done)) yield return true;
				foreach (bool _ in Wait(0.7)) yield return true;
			}
			Log("clicked: " + string.Join(", ", done.OrderByDescending(d => d.Value).Select(d => d.Value + "x " + d.Key)) + ".");
			switch (seed)
			{
				case 1:
					Log("now Quit.");
					foreach (bool _ in Click(hands[1], VrMenu.Hit.Quit)) yield return true;
					break;
				case 2:
					Log("now the window's X.");
					Program.Renderer.GameWindow.Close();
					break;
				case 4:
					Log("now closed from the headset's own menu.");
					pretendEvent(8);
					break;
				default:
					Log("now Start.");
					noPictureExpected = true; // (it loads: how long the page stood still is in the log)
					foreach (bool _ in Click(hands[1], VrMenu.Hit.Start)) yield return true;
					break;
			}
			double asked = now;
			while (TrainManager.PlayerTrain?.Cars == null || VrMenu.Used)
			{
				if (now - asked > 5.0) { Problem("menu", "that did nothing: the start menu is still there"); yield break; }
				yield return true;
			}
			noPictureExpected = false;
			Log("in the train.");
			foreach (bool _ in Wait(5.0)) yield return true;
		}

		// ---- more and more to draw ----

		private static IEnumerable<bool> Crash()
		{
			foreach (bool _ in Wait(seconds)) yield return true;
			Log("crashing now, on purpose.");
			VrGuard.TestCrash(seed);
			foreach (bool _ in Wait(20.0)) yield return true;
			Problem("still here", "20 s after the crash the game goes on.");
		}

		private static IEnumerable<bool> Load()
		{
			TrainBase train = TrainManager.PlayerTrain;
			foreach (Hand h in hands) h.At = Rest(h);
			int[] spots = { train.Station >= 0 ? train.Station : 0, Program.CurrentRoute.Stations.Length / 2, Program.CurrentRoute.Stations.Length - 2 };
			double far = VrRenderer.FarScenery;
			int msaa = VrRenderer.RequestedMsaa;
			foreach (int s in spots.Distinct().Where(s => s >= 0 && s < Program.CurrentRoute.Stations.Length))
			{
				train.Jump(s, 0);
				foreach (bool _ in Wait(2.5)) yield return true;
				string where = Program.CurrentRoute.Stations[s].Name;
				foreach (bool _ in Measured(where + ": as you have it")) yield return true;
				VrRenderer.FarScenery = 1000.0;
				foreach (bool _ in Measured(where + ": scenery to 1,000 m")) yield return true;
				VrRenderer.FarScenery = far;
			}
			// the heaviest view there is: the head out of a window, the whole train and the platform in sight
			CarBase car = train.Cars[train.CameraCar];
			Pose was = head;
			Vector3 eye = VrWalk.ToCar(car, Program.Renderer.Camera.AbsolutePosition);
			foreach (int way in new[] { 1, -1 })
			{
				VrWalk.Frame(car, out Vector3 _, out Vector3 along, out Vector3 _, out Vector3 _);
				Vector3 outside = new Vector3((eye.X < 0.0 ? -1.0 : 1.0) * (0.5 * car.Width + 0.2), eye.Y, eye.Z);
				head = new Pose { P = ToRoom(VrWalk.FromCar(car, outside)), Q = Facing(ToRoomDirection(along * way)) };
				foreach (bool _ in Measured("head out of the window, looking " + (way > 0 ? "ahead" : "back"))) yield return true;
				WhatsDrawn();
			}
			head = was;
			if (seed == 2) yield break; // (the short one)
			foreach (int[] size in new[] { new[] { 1440, 1584 }, new[] { 1832, 1920 }, new[] { 2080, 2096 }, new[] { 2448, 2468 }, new[] { 2912, 2936 }, new[] { 3376, 3400 } })
			{
				foreach (int m in new[] { 4, 2 })
				{
					pretendSize(size[0], size[1]);
					VrRenderer.StartAgain(m);
					foreach (bool _ in Wait(1.0)) yield return true;
					foreach (bool _ in Measured(size[0] + " x " + size[1] + ", MSAA " + m)) yield return true;
					if (m == 4 && lastGpu < 9.0) break;
				}
				if (lastGpu > 16.0) { Log("stopping there: the card can't make 60 a second any more."); break; }
			}
			VrRenderer.RequestedMsaa = msaa;
		}

		private static double lastGpu;

		/// <summary>What an eye's picture is made of: where the parts belong, and how small they look (a part of less than a
		/// couple of pixels costs as much as a big one).</summary>
		private static void WhatsDrawn()
		{
			TrainBase train = TrainManager.PlayerTrain;
			Dictionary<ObjectState, string> of = new Dictionary<ObjectState, string>();
			void Add(LibRender2.Trains.CarSection s, string what)
			{
				if (s?.Groups == null) return;
				foreach (LibRender2.Trains.ElementsGroup g in s.Groups)
				{
					if (g?.Elements == null) continue;
					foreach (AnimatedObject o in g.Elements) if (o?.internalObject != null) of[o.internalObject] = what;
				}
			}
			for (int i = 0; i < train.Cars.Length; i++)
			{
				CarBase c = train.Cars[i];
				int away = Math.Abs(i - train.CameraCar);
				string far = away == 0 ? "of this car" : away < 3 ? "1 or 2 cars away" : "3 or more cars away";
				foreach (var s in c.CarSections) Add(s.Value, (s.Key == LibRender2.Trains.CarSectionType.Exterior ? "bodies " : "cab ") + far);
				foreach (LibRender2.Trains.CarSection s in c.FrontBogie.CarSections.Concat(c.RearBogie.CarSections)) Add(s, "trucks " + far);
				object couplers = c.Coupler?.GetType().GetField("CarSections", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(c.Coupler);
				if (couplers is LibRender2.Trains.CarSection[] k) foreach (LibRender2.Trains.CarSection s in k) Add(s, "couplers " + far);
			}
			Dictionary<string, double[]> rows = new Dictionary<string, double[]>();
			Dictionary<Mesh, double> radius = new Dictionary<Mesh, double>();
			HashSet<ObjectState> fast = new HashSet<ObjectState>(VrTexArray.Active ? VrTexArray.TakenFaces.Select(f => f.Object) : new ObjectState[0]);
			HashSet<ObjectState> counted = new HashSet<ObjectState>();
			HashSet<MeshFace> taken = new HashSet<MeshFace>();
			Vector3 eye = Program.Renderer.Camera.AbsolutePosition;
			foreach (LibRender2.Objects.FaceState f in Program.Renderer.VrDrawnFaces())
			{
				if (f?.Object?.Prototype?.Mesh?.Vertices == null) continue;
				Mesh mesh = f.Object.Prototype.Mesh;
				if (!radius.TryGetValue(mesh, out double r))
				{
					Vector3 lo = new Vector3(1e9, 1e9, 1e9), hi = -lo;
					foreach (VertexTemplate v in mesh.Vertices)
					{
						lo = new Vector3(Math.Min(lo.X, v.Coordinates.X), Math.Min(lo.Y, v.Coordinates.Y), Math.Min(lo.Z, v.Coordinates.Z));
						hi = new Vector3(Math.Max(hi.X, v.Coordinates.X), Math.Max(hi.Y, v.Coordinates.Y), Math.Max(hi.Z, v.Coordinates.Z));
					}
					radius[mesh] = r = 0.5 * (hi - lo).Norm();
				}
				Matrix4D m = f.Object.ModelMatrix;
				double away = (new Vector3(m.Row3.X, m.Row3.Y, -m.Row3.Z) - eye).Norm();
				double pixels = 2.0 * r / Math.Max(0.1, away) * 1000.0; // (a Quest 2's: 2,096 for about 2.1 of tangent)
				string what = of.TryGetValue(f.Object, out string known) ? known : "route";
				if (!rows.TryGetValue(what, out double[] row)) rows[what] = row = new double[6];
				bool first = counted.Add(f.Object);
				row[0]++;
				row[1] += f.Face.Vertices.Length;
				if (fast.Contains(f.Object)) row[2]++;
				if (first) row[3]++;
				if (first && pixels < 3.0) row[4]++;
				if (first && pixels < 8.0) row[5]++;
			}
			foreach (var row in rows.OrderByDescending(x => x.Value[0]))
			{
				Log(string.Format(Inv, "drawn: {0}: {1:0} faces ({2:0} of them of parts on the faster path), {3:0} corners, {4:0} parts, {5:0} of them under 3 pixels, {6:0} under 8.",
					row.Key, row.Value[0], row.Value[2], row.Value[1], row.Value[3], row.Value[4], row.Value[5]));
			}
		}

		private static IEnumerable<bool> Measured(string name)
		{
			foreach (bool _ in Wait(0.7)) yield return true;
			List<double> gpu = new List<double>(), cpu = new List<double>(), frame = new List<double>();
			double[] steps = new double[NewRenderer.VrStepNames.Length];
			for (double until = now + 3.0; now < until;)
			{
				for (int i = 0; i < steps.Length; i++) steps[i] += Program.Renderer.VrSteps[i];
				if (VrRenderer.LastGpuMs > 0) gpu.Add(VrRenderer.LastGpuMs);
				cpu.Add(VrRenderer.LastCpuMs);
				frame.Add(dt * 1000.0);
				yield return true;
			}
			double At(List<double> l, double p) { if (l.Count == 0) return 0.0; l.Sort(); return l[Math.Min(l.Count - 1, (int)(l.Count * p))]; }
			lastGpu = At(gpu, 0.5);
			Log(string.Format(Inv, "load: {0}: {1:0.0} fps; card {2:0.0} ms (worst 1%: {3:0.0}), processor {4:0.0} ms (worst 1%: {5:0.0}), {6} draw calls.", name, 1000.0 / Math.Max(0.1, frame.Average()), lastGpu, At(gpu, 0.99), At(cpu, 0.5), At(cpu, 0.99), VrRenderer.LastDrawCalls));
			Log("load: both eyes' drawing: " + string.Join(", ", NewRenderer.VrStepNames.Select((n, i) => n + " " + (steps[i] / Math.Max(1, cpu.Count)).ToString("0.00", Inv))) + " ms.");
		}

		// ---- a long session ----

		private static IEnumerable<bool> Long()
		{
			foreach (bool _ in MeasureTips()) yield return true;
			TrainBase train = TrainManager.PlayerTrain;
			List<int> stations = Enumerable.Range(0, Program.CurrentRoute.Stations.Length).Where(i => Program.CurrentRoute.Stations[i].PlayerStops()).ToList();
			double each = Math.Max(0.6, seconds / Math.Max(1, 2 * stations.Count) - 0.4);
			int msaa = VrRenderer.RequestedMsaa;
			string graphics = VrRenderer.Graphics;
			int[] first = null;
			double longestJump = 0.0;
			for (int round = 1; round <= 3; round++)
			{
				if (round == 3) stations = stations.Take(Math.Max(2, stations.Count / 3)).ToList();
				int k = 0;
				foreach (int s in stations)
				{
					Did("station");
					double jump = clock.Elapsed.TotalSeconds, from = train.FrontCarTrackPosition;
					train.Jump(s, 0);
					jump = clock.Elapsed.TotalSeconds - jump;
					double far = Math.Abs(train.FrontCarTrackPosition - from) / 1000.0;
					if (jump > 1.0 + 0.15 * far) Problem("slow jump", string.Format(Inv, "the jump to {0}, {1:0.0} km, took {2:0.00} s", Program.CurrentRoute.Stations[s].Name, far, jump)); // (OpenBVE moves the train there metre by metre)
					longestJump = Math.Max(longestJump, jump);
					excused = clock.Elapsed.TotalSeconds + 1.5; // (from here, not from this frame's beginning: a round's cleaning up may be in it)
					foreach (bool _ in Wait(each)) yield return true;
					k++;
					if (k % 4 == 1) foreach (bool _ in SitOrStand(hands[VrComfort.WalkHand])) yield return true;
					if (k % 4 == 2) foreach (bool _ in PausePanel(hands[0])) yield return true;
					if (k % 4 == 3) { hands[VrComfort.WalkHand].StickY = 1f; foreach (bool _ in Wait(0.7)) yield return true; hands[VrComfort.WalkHand].StickY = 0f; }
					if (k % 8 == 0) { Did("session started again"); VrRenderer.StartAgain(VrRenderer.RequestedMsaa); excused = now + 1.5; foreach (bool _ in Wait(0.5)) yield return true; }
				}
				// (the hands change settings in the pause panel on their way: 8x anti-aliasing and Direct3D take 400 MB more, and that's
				// nothing left lying about)
				VrRenderer.Graphics = graphics;
				VrRenderer.StartAgain(msaa);
				excused = now + 1.5;
				foreach (bool _ in Wait(0.5)) yield return true;
				GC.Collect();
				GC.WaitForPendingFinalizers();
				GC.Collect();
				Log("round " + round + ", " + stations.Count + " stations: " + Memory() + ", " + SoundsNow() + " sounds, " + Program.Renderer.DynamicObjectStates.Count + " moving objects, the longest jump " + longestJump.ToString("0.00", Inv) + " s.");
				// the second time round the same stations, nothing may be left lying about that wasn't after the first
				int[] have = { Count(GL.IsTexture), Count(GL.IsBuffer), Count(GL.IsVertexArray), Program.Sounds.GetNumberOfPlayingSources(), Program.Renderer.DynamicObjectStates.Count, (int)VrRenderer.ProcessMegabytes() };
				excused = clock.Elapsed.TotalSeconds + 1.5; // (cleaning up and counting took a while)
				if (round == 1) first = have;
				if (round != 2) continue;
				string[] what = { "OpenGL textures", "OpenGL buffers", "OpenGL vertex arrays", "sounds playing", "moving objects", "MB of memory" };
				int[] most = { 6, 6, 6, 8, 12, 150 };
				for (int i = 0; i < have.Length; i++)
				{
					if (have[i] - first[i] > most[i]) Problem("piles up", "after the second time round there are " + have[i] + " " + what[i] + ", " + first[i] + " after the first");
				}
			}
		}

		private static string SoundsNow() => Program.Sounds.GetNumberOfPlayingSources().ToString(Inv);

		// ---- the whole line ----

		private static IEnumerable<bool> Trip()
		{
			TrainBase train = TrainManager.PlayerTrain;
			foreach (Hand h in hands) h.At = Rest(h);
			int factor = Math.Max(1, seed);
			double begun = Program.CurrentRoute.SecondsSinceMidnight, stillSince = begun, longest = 0.0;
			int lastStation = -1, stops = 0;
			string longestAt = "";
			bool moved = false;
			double act = 0.0;
			int buzz = 0;
			MainLoop.TimeFactor = factor;
			while (now < seconds)
			{
				double game = Program.CurrentRoute.SecondsSinceMidnight;
				bool stopped = Math.Abs(train.CurrentSpeed) < 0.05;
				bool open = VrConductor.DoorsOpen(train);
				if (!stopped)
				{
					if (open) Problem("doors open on the move", string.Format(Inv, "{0:0.0} km/h with doors open, near {1}", train.CurrentSpeed * 3.6, Name(train.Station)));
					stillSince = game;
					if (Math.Abs(train.CurrentSpeed) > 1.0) moved = true; // (not the touch it rolls back on a grade when the brakes come off)
				}
				else if (game - stillSince > longest)
				{
					longest = game - stillSince;
					longestAt = Name(train.Station >= 0 ? train.Station : train.LastStation) + " (" + (VrConductor.Active ? VrConductor.State.ToString() : "driver") + ", doors " + (open ? "open" : "shut") + ")";
				}
				if (train.Station >= 0 && train.Station != lastStation && stopped)
				{
					lastStation = train.Station;
					stops++;
					Did("station stop");
					Log(string.Format(Inv, "stop {0}: {1}, {2:0} min into the trip.", stops, Name(train.Station), (game - begun) / 60.0));
				}
				if (VrConductor.Active) act -= dt;
				if (VrConductor.Active && act <= 0.0 && stopped && train.Station >= 0)
				{
					RouteStation st = Program.CurrentRoute.Stations[train.Station];
					switch (VrConductor.State)
					{
						case VrConductor.Phase.Running:
						case VrConductor.Phase.Clear:
							if (!open && moved && (st.OpenLeftDoors || st.OpenRightDoors))
							{
								if (st.OpenLeftDoors) VrDoorPanel.Press(train, VrDoorPanel.Action.OpenLeft);
								if (st.OpenRightDoors) VrDoorPanel.Press(train, VrDoorPanel.Action.OpenRight);
								moved = false;
								act = 1.0;
							}
							break;
						case VrConductor.Phase.DoorsOpen:
							if (open && game >= train.StationDepartureTime && st.Type != StationType.Terminal)
							{
								VrDoorPanel.Press(train, VrDoorPanel.Action.CloseLeft);
								VrDoorPanel.Press(train, VrDoorPanel.Action.CloseRight);
								act = 1.0;
							}
							buzz = 0;
							break;
						case VrConductor.Phase.Ready:
							if (buzz < 2 * VrConductor.SignalCount)
							{
								VrConductor.Buzzer(train, buzz % 2 == 0);
								buzz++;
								act = 0.25;
							}
							break;
					}
				}
				if (train.Station >= 0 && Program.CurrentRoute.Stations[train.Station].Type == StationType.Terminal && stopped && stops > 1)
				{
					Log("the end of the line: " + Name(train.Station) + ".");
					break;
				}
				if (game - stillSince > 900.0)
				{
					Problem("stuck", string.Format(Inv, "the train has stood for 15 minutes at {0}; section speed limit {1:0} km/h, next signal {2}, doors {3}, AI {4}", longestAt, train.CurrentSectionLimit * 3.6, train.CurrentSectionIndex, open ? "open" : "shut", train.AI == null ? "off" : "on"));
					break;
				}
				yield return true;
			}
			MainLoop.TimeFactor = 1;
			Log(string.Format(Inv, "trip: {0} stop(s) in {1:0} minutes of the timetable; longest stand {2:0} s at {3}; score messages aside, the train is at {4:0} m.", stops, (Program.CurrentRoute.SecondsSinceMidnight - begun) / 60.0, longest, longestAt, train.Cars[train.DriverCar].FrontAxle.Follower.TrackPosition));
		}

		private static string Name(int station) => station >= 0 && station < Program.CurrentRoute.Stations.Length ? Program.CurrentRoute.Stations[station].Name : "no station";
	}
}
