// OpenBVE VR: conductor mode (step 10b, DESIGN §17.13).
//
// OpenBve.exe /vr=1 /vrrole=conductor: the AI drives the train (it is the train operator, the T/O) and you are the
// conductor, standing at the door panel in the cab of car 5 (vr.xml <Conductor car="4">: on the R142 that is a reversed A
// car, its cab facing car 6). There:
//   - the panel works only with your key in its keyhole, turned (VrKey);
//   - you open and close the doors at stations; the AI no longer does (AI.SimpleHuman asks TakesDoors);
//   - once you have shut every door, you give the ready-to-go signal: two buzzes on the panel's BUZZER, short or long
//     (presses less than 1.5 s apart count as one signal; the user's 4th headset test: two short ones went unanswered
//     when only long ones counted). The T/O answers with two short buzzes and the train leaves. Any other number isn't
//     understood: the T/O doesn't answer. Without a signal, the T/O goes anyway
//     once the doors have been shut AutoGo seconds (as on the real subway: the indication lights are the T/O's cue; the
//     user's 3rd headset test, 2026-12-14, had the train wait for ever). Until then, the AI keeps the brakes on
//     (HoldsTrain). The BUZZER, like the whole panel, works only with the key turned;
//   - holding the left stick click takes you back to your post.
// The T/O is the AI here. In OBND's own multiplayer, once OBND takes this in (step 16), the T/O can be another player: set
// LocalOperator false, send SignalSent's signals to them, and call OperatorBuzz with theirs. The AI's hold is then not used:
// the T/O decides when to go. That is for OBND's program alone: no multiplayer is to be made here (DESIGN §17.50).
using System;
using System.Globalization;
using System.IO;
using System.Xml;
using LibRender2.Cameras;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Trains;
using SoundManager;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrConductor
	{
		/// <summary>/vrrole=conductor was given.</summary>
		internal static bool Requested;
		/// <summary>The train's vr.xml has a conductor's panel, and it was made.</summary>
		internal static bool Configured;
		/// <summary>The train's vr.xml has a &lt;Conductor&gt; (whether or not its panel could be made).</summary>
		internal static bool Wanted;
		internal static bool Active => Requested && Configured;

		/// <summary>The conductor's car (0-based) and whether it runs reversed (its panel is mirrored).</summary>
		internal static int Car = -1;
		internal static bool Mirrored;
		/// <summary>A door panel in the conductor's cab: a copy of one of the driver's (the first is the one you stand at),
		/// with its keyhole (the mouth, the direction into it and the lock's up, in the car's own coordinates).</summary>
		internal sealed class Post
		{
			internal string Name;
			internal string File;
			internal Vector3 Min, Max;
			internal AnimatedObject Part;
			internal VrCabKit.TwinPlace Twin;
			internal Vector3 Hole, In, Up = new Vector3(0, 1, 0);
			/// <summary>Into the panel, square to it: the key's way in unless its lock is turned round (keyin=).</summary>
			internal Vector3 Face;
			/// <summary>The modelled key switch's escutcheon side and rosette radius (lockplate=, lockdisc=; VrKeySwitch).</summary>
			internal double PlateSize = VrKeySwitch.DefaultPlate, DiscRadius = VrKeySwitch.DefaultDisc;
			/// <summary>Its vr.xml element while it waits for its panel to be in the cab (an &lt;Attach&gt;ed one).</summary>
			internal XmlElement Def;
		}
		private static string panelsOnto;
		private static int panelControls;
		private static string panelBuzzer;
		internal static readonly System.Collections.Generic.List<Post> Panels = new System.Collections.Generic.List<Post>();
		/// <summary>The first panel's twin place and part (the one you stand at).</summary>
		internal static VrCabKit.TwinPlace Twin => Panels.Count > 0 ? Panels[0].Twin : null;
		internal static AnimatedObject Panel => Panels.Count > 0 ? Panels[0].Part : null;

		/// <summary>The ready-to-go signal: the conductor gives this many buzzes (any length), the T/O answers with as many short ones.</summary>
		internal static int SignalCount = 2;
		/// <summary>The T/O is the AI (false: only for OBND's own multiplayer, see the top of this file).</summary>
		internal static bool LocalOperator = true;
		/// <summary>The conductor gave a signal: how many buzzes, and whether every one was long (for a remote T/O).</summary>
		internal static event Action<int, bool> SignalSent;

		private const double Standstill = 0.3 / 3.6;
		/// <summary>Faster than this (m/s) the train has left its stop, whatever was signalled.</summary>
		private const double UnderWay = 3.0;
		/// <summary>A buzz held at least this long (seconds) is a long one.</summary>
		internal const double LongBuzz = 0.6;
		/// <summary>The T/O's short buzzes, the gap between them, the pause before answering, and the gap that ends a signal.</summary>
		private const double ShortBuzz = 0.22, BuzzGap = 0.30, AnswerAfter = 0.8, GroupGap = 1.5;
		/// <summary>How far back from the panel the post is (metres).</summary>
		private const double PostDistance = 0.55;

		private static string keyModel;
		private static SoundBuffer buzzStart, buzzEnd;
		/// <summary>The buzzer's sound (vr.xml buzzer=, buzzerend=) and the panel button that is the buzzer (buzzerbutton=):
		/// also the AI conductor's (VrAiConductor), whose buzzes sound in your cab.</summary>
		internal static SoundBuffer BuzzStart => buzzStart;
		internal static SoundBuffer BuzzEnd => buzzEnd;
		internal static string BuzzerName => panelBuzzer ?? "BUZZER";

		/// <summary>Running; DoorsOpen at a station; Ready: doors shut, waiting for the conductor's signal; Signalled: the
		/// T/O is about to answer; Answering: the T/O's buzzes; Clear: answered, the train may go.</summary>
		internal enum Phase { Running, DoorsOpen, Ready, Signalled, Answering, Clear }
		internal static Phase State = Phase.Running;
		private static double timer;
		/// <summary>Seconds after the doors shut that the T/O goes without a signal; how long they've been shut.</summary>
		internal const double AutoGo = 6.0;
		private static double shutFor;
		/// <summary>The sides (left, right) whose doors have been opened at this stop.</summary>
		private static readonly bool[] served = new bool[2];
		private static int servedAt = -1, servedJump;
		private static int buzzLeft;
		private static bool buzzOn;
		private static SoundSource operatorSound, ownSound, cabSound;
		private static int presses, longPresses;
		private static bool pressing;
		private static double pressTime, sinceRelease = -1.0;
		private static bool postPending;
		private static double waitingFor;
		private static bool waitLogged;
		/// <summary>Frames left to check where the view landed after going to the post, and where it should be (car frame).</summary>
		private static int postCheck;
		private static double postX, postZ;

		// counts, for the log and the self-test
		internal static int Presses, OperatorBuzzes, ReadySignals, WrongSignals, Departures;

		internal static void Reset()
		{
			Configured = false;
			Wanted = false;
			Car = -1;
			Mirrored = false;
			cabLater.Clear();
			Panels.Clear();
			keyModel = null;
			buzzStart = buzzEnd = null;
			operatorSound = ownSound = cabSound = null;
			SignalCount = 2;
			State = Phase.Running;
			timer = 0.0;
			buzzLeft = 0;
			buzzOn = false;
			presses = longPresses = 0;
			pressing = false;
			pressTime = 0.0;
			sinceRelease = -1.0;
			postPending = false;
			served[0] = served[1] = false;
			servedAt = -1;
			Presses = OperatorBuzzes = ReadySignals = WrongSignals = Departures = WrongSides = 0;
			VrKey.Reset();
		}

		/// <summary>vr.xml &lt;Conductor&gt; (see VrCabKit): copies the panel into the conductor's car. Before any button is
		/// lifted out of the driver's panel.</summary>
		internal static void Configure(TrainBase train, XmlElement e, string kitFolder)
		{
			Wanted = true;
			int car = (int)VrCabKit.Num(e, "car", -1);
			if (car < 0 || car >= train.Cars.Length)
			{
				Program.FileSystem.AppendToLogFile("VR: vr.xml conductor car " + car + " isn't in this train (" + train.Cars.Length + " cars); no conductor's panel.");
				return;
			}
			Panels.Clear();
			string onto = e.GetAttribute("onto");
			int controls = (int)VrCabKit.Num(e, "controls", 100);
			string buzzer = e.HasAttribute("buzzerbutton") ? e.GetAttribute("buzzerbutton") : "BUZZER";
			// mirror="true|false": whether the copy must be turned round (the car runs reversed), when the car's own cab model
			// has too few corners near the panel to tell (a wall that is one big photo, as on the R142A; DESIGN §17.25)
			bool? mirror = null;
			if (e.HasAttribute("mirror")) mirror = string.Equals(e.GetAttribute("mirror"), "true", StringComparison.OrdinalIgnoreCase);
			// cab="a.b3d;b.b3d": the car's body has no cab inside (the R160A's): it gets the driver's, these parts of it, under the same
			// names, so that the rest here can name them (DESIGN §17.58)
			foreach (string part in e.GetAttribute("cab").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
			{
				if (VrCabButtons.FindPart(train, -1, part.Trim(), -1) == null) cabLater.Add(part.Trim()); // (one of the kit's own objects)
				else CopyCab(train, part.Trim(), car, mirror == true);
			}
			Post first = AddPanel(train, e, car, onto, controls, buzzer, mirror, e.HasAttribute("name") ? e.GetAttribute("name") : "conductor's panel");
			if (first == null)
			{
				return;
			}
			Car = car;
			Mirrored = first.Twin.Mirror;
			// more panels in the same cab (<Panel> inside <Conductor>): the other wall's, for platforms on that side. One
			// that is an <Attach>ed object (the R142's left panel) is copied once it's in the cab, before its buttons are
			// lifted out of it (Attached).
			panelsOnto = onto;
			panelControls = controls;
			panelBuzzer = buzzer;
			foreach (XmlNode n in e.ChildNodes)
			{
				if (n is XmlElement p && p.Name == "Panel")
				{
					if (VrCabButtons.FindPart(train, -1, p.GetAttribute("panel"), -1) != null)
					{
						AddPanel(train, p, car, onto, controls, buzzer, Mirrored, p.HasAttribute("name") ? p.GetAttribute("name") : "conductor's panel " + (Panels.Count + 1));
					}
					else
					{
						Panels.Add(new Post
						{
							Name = p.HasAttribute("name") ? p.GetAttribute("name") : "conductor's panel " + (Panels.Count + 1),
							File = p.GetAttribute("panel"), Min = VrCabKit.Vec(p, "min", Vector3.Zero), Max = VrCabKit.Vec(p, "max", Vector3.Zero), Def = p
						});
					}
				}
			}
			SignalCount = Math.Max(1, (int)VrCabKit.Num(e, "signal", 2));
			buzzStart = Sound(train, e.GetAttribute("buzzer"));
			buzzEnd = Sound(train, e.GetAttribute("buzzerend"));
			string key = e.HasAttribute("key") ? e.GetAttribute("key") : "Common/VaporKey.csv";
			string own = Path.Combine(kitFolder, key), shared = Path.Combine(Path.Combine(Program.FileSystem.DataFolder, "VrKit"), key);
			keyModel = File.Exists(own) ? own : shared;
			Configured = true;
			postPending = Requested;
			waitingFor = 0.0;
			waitLogged = false;
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR: conductor's cab in car {0}{1}: {2} door panel(s); T/O signal {3} buzz(es); conductor mode {4}.",
				car, Mirrored ? " (mirrored: it runs reversed)" : "", Panels.Count, SignalCount, Requested ? "on" : "off (/vrrole=conductor to use it)"));
		}

		/// <summary>Copies one of the driver's door panels (panel=, the part of it in min-max short of plate along face) into
		/// the conductor's car on its part `onto`, with its keyhole (keyhole=, in the driver's cab's coordinates).</summary>
		/// <summary>An object was attached to the driver's cab (vr.xml &lt;Attach&gt;): a conductor's panel waiting for it is
		/// copied now.</summary>
		internal static void Attached(TrainBase train, string file)
		{
			if (Car < 0) return;
			if (cabLater.Remove(file)) CopyCab(train, file, Car, Mirrored);
			for (int i = 0; i < Panels.Count; i++)
			{
				Post p = Panels[i];
				if (p.Part != null || p.Def == null || !string.Equals(Path.GetFileName(p.File.Replace('\\', '/')), Path.GetFileName(file.Replace('\\', '/')), StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				Post made = AddPanel(train, p.Def, Car, panelsOnto, panelControls, panelBuzzer, Mirrored, p.Name, i);
				if (made == null)
				{
					p.Def = null; // failed (logged): dropped below
				}
			}
		}

		/// <summary>After the kit's objects: panels that couldn't be made are dropped (their keyholes numbered again).</summary>
		internal static void DropUnmade()
		{
			int before = Panels.Count;
			Panels.RemoveAll(p => p.Part == null);
			for (int i = 0; i < Panels.Count; i++) Panels[i].Twin.Index = i;
			if (Panels.Count < before)
			{
				Program.FileSystem.AppendToLogFile("VR: " + (before - Panels.Count) + " conductor's panel(s) couldn't be made (their panel isn't in the cab).");
			}
			if (Configured)
			{
				Program.FileSystem.AppendToLogFile("VR: conductor's cab: " + Panels.Count + " door panel(s): " + string.Join(", ", Panels.ConvertAll(p => p.Name)) + ".");
			}
		}

		/// <summary>Parts of the driver's cab for a car with none, that the kit hasn't attached yet.</summary>
		private static readonly System.Collections.Generic.List<string> cabLater = new System.Collections.Generic.List<string>();

		private static void CopyCab(TrainBase train, string part, int car, bool turn)
		{
			AnimatedObject cab = VrCabLift.CopyCab(train, part, car, turn);
			if (cab != null) VrCabKit.AddTo(train, car, new System.Collections.Generic.List<AnimatedObject> { cab });
		}

		private static Post AddPanel(TrainBase train, XmlElement e, int car, string onto, int controls, string buzzer, bool? mirror, string name, int replace = -1)
		{
			string file = e.GetAttribute("panel");
			Vector3 min = VrCabKit.Vec(e, "min", Vector3.Zero), max = VrCabKit.Vec(e, "max", Vector3.Zero);
			Vector3 face = Vector3.Normalize(VrCabKit.Vec(e, "face", new Vector3(1, 0, 0)));
			double plate = VrCabKit.Num(e, "plate", double.MaxValue);
			Vector3 shift = VrCabKit.Vec(e, "shift", Vector3.Zero);
			VrCabLift.Copied copy = VrCabLift.Copy(train, file, min, max, face, plate, car, onto, name, mirror, shift, e.GetAttribute("only"));
			if (copy == null)
			{
				return null;
			}
			if (e.HasAttribute("clear"))
			{
				// the body's own panel, which the copy takes the place of
				Vector3 lo = VrCabKit.Vec(e, "clearmin", min), hi = VrCabKit.Vec(e, "clearmax", max);
				if (copy.Mirrored)
				{
					Vector3 l = lo;
					lo = new Vector3(-hi.X, lo.Y, -hi.Z);
					hi = new Vector3(-l.X, hi.Y, -l.Z);
				}
				VrCabLift.Remove(train, car, onto, lo, hi, e.GetAttribute("clear"), "car " + (car + 1) + "'s own " + name);
			}
			VrCabKit.AddTo(train, car, new System.Collections.Generic.List<AnimatedObject> { copy.Part });
			VrCabKit.TwinPlace twin = new VrCabKit.TwinPlace
			{
				Car = car,
				Mirror = copy.Mirrored,
				Shift = shift,
				From = copy.Part.StateFiles[0],
				ControlOffset = controls,
				Buzzer = buzzer,
				Index = replace >= 0 ? replace : Panels.Count
			};
			twin.Keyhole = twin.Flip(VrCabKit.Vec(e, "keyhole", Vector3.Zero));
			if (e.HasAttribute("middle")) twin.Middle = twin.Flip(VrCabKit.Vec(e, "middle", Vector3.Zero));
			// keyin=: which way the key goes in, where that isn't the panel's own direction (the R211A's lock is a box turned
			// 40 degrees round on it)
			Post post = new Post { Name = name, File = file, Min = min, Max = max, Part = copy.Part, Twin = twin, Hole = twin.Keyhole, In = twin.Turn(Vector3.Normalize(VrCabKit.Vec(e, "keyin", face))), Face = twin.Turn(face),
				PlateSize = VrCabKit.Num(e, "lockplate", VrKeySwitch.DefaultPlate), DiscRadius = VrCabKit.Num(e, "lockdisc", VrKeySwitch.DefaultDisc) };
			if (replace >= 0) Panels[replace] = post;
			else Panels.Add(post);
			return post;
		}

		private static SoundBuffer Sound(TrainBase train, string file)
		{
			if (string.IsNullOrEmpty(file)) return null;
			string path = Path.Combine(train.TrainFolder, file.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar));
			if (!File.Exists(path))
			{
				Program.FileSystem.AppendToLogFile("VR: conductor buzzer sound " + path + " not found.");
				return null;
			}
			return Program.Sounds.RegisterNow(path, 10.0);
		}

		/// <summary>Which panel the conductor gets a copy of is this vr.xml button or lamp (lifted from `from` at `at`) on? -1 none.</summary>
		internal static int PanelOf(string from, Vector3 at)
		{
			if (!Configured || string.IsNullOrEmpty(from)) return -1;
			string a = from.Replace('\\', '/').Trim();
			for (int i = 0; i < Panels.Count; i++)
			{
				Post p = Panels[i];
				if (string.Equals(a, p.File.Replace('\\', '/').Trim(), StringComparison.OrdinalIgnoreCase) &&
				    at.X >= p.Min.X && at.X <= p.Max.X && at.Y >= p.Min.Y && at.Y <= p.Max.Y && at.Z >= p.Min.Z && at.Z <= p.Max.Z)
				{
					return i;
				}
			}
			return -1;
		}

		/// <summary>After the twins: hangs the key on the conductor's belt (in conductor mode).</summary>
		internal static void Finish(TrainBase train)
		{
			if (Requested)
			{
				VrKey.Build(train, Car, keyModel);
			}
		}

		/// <summary>The keyhole this frame, in the world: its mouth, the direction into the panel and the lock's up. False
		/// until the conductor's car has been placed.</summary>
		internal static bool Keyhole(TrainBase train, out Vector3 hole, out Vector3 inward, out Vector3 up) => Keyhole(train, 0, out hole, out inward, out up);

		/// <summary>Panel i's keyhole this frame, in the world.</summary>
		internal static bool Keyhole(TrainBase train, int i, out Vector3 hole, out Vector3 inward, out Vector3 up)
		{
			hole = inward = up = Vector3.Zero;
			if (i < 0 || i >= Panels.Count) return false;
			Vector3 keyhole = Panels[i].Hole, keyIn = Panels[i].In, keyUp = Panels[i].Up;
			ObjectState s = Panels[i].Part?.internalObject;
			if (s == null || train == null || Car < 0 || Car >= train.Cars.Length)
			{
				return false;
			}
			Matrix4D m = s.Rotate * s.Translation;
			if (m.Row3.X == 0.0 && m.Row3.Y == 0.0 && m.Row3.Z == 0.0)
			{
				return false; // not placed yet
			}
			hole = VrCabTouch.ModelToWorld(m, keyhole);
			inward = Vector3.Normalize(VrCabTouch.ModelToWorld(m, keyhole + keyIn) - hole);
			Vector3 u = VrCabTouch.ModelToWorld(m, keyhole + keyUp) - hole;
			up = Vector3.Normalize(u - inward * Vector3.Dot(u, inward));
			return true;
		}

		/// <summary>The view is waiting to go to the post: the conductor's car must be kept updated meanwhile, as the post is
		/// found from its panel's place (only the cars near you are updated; car 5 isn't near the driver's seat you start
		/// in, so at the start the move never came: the user's 3rd headset test, 2026-12-14).</summary>
		internal static bool PostPending => Active && postPending;

		/// <summary>Go back to the post (the left stick click held, in conductor mode).</summary>
		internal static void RequestPost()
		{
			postPending = true;
			waitingFor = 0.0;
			waitLogged = false;
		}

		/// <summary>Once a frame. True if the view was moved to the post (the caller re-centres the headset).</summary>
		internal static bool Update(TrainBase train, CameraProperties camera, double playerScale, bool inGame, double dt)
		{
			if (!Active || train == null || train != TrainManager.PlayerTrain)
			{
				return false;
			}
			bool moved = false;
			HideCab(train);
			if (postCheck > 0 && camera != null)
			{
				// The view's anchor in a car without a cab of its own isn't quite where VrWalk measures from: once the camera
				// has moved, see where it really is and make up the difference (a few centimetres).
				postCheck--;
				Vector3 at = VrWalk.ToCar(train.Cars[Car], camera.AbsolutePosition);
				double ex = postX - at.X, ez = postZ - at.Z;
				if (Math.Abs(ex) > 0.002 || Math.Abs(ez) > 0.002)
				{
					camera.Alignment.Position.X += ex;
					camera.Alignment.Position.Z += ez;
					Log(string.Format(CultureInfo.InvariantCulture, "post: view {0:0.000} m off, put right.", Math.Sqrt(ex * ex + ez * ez)));
				}
				else
				{
					postCheck = 0;
				}
			}
			if (postPending && inGame && camera != null && GoToPost(train, camera, playerScale))
			{
				postPending = false;
				postCheck = 3;
				moved = true;
				waitingFor = 0.0;
			}
			else if (postPending)
			{
				// the view hasn't gone to the post: after a few seconds, say why once (the user's R211A run on the D,
				// 2026-12-16, left no trace of it)
				waitingFor += dt;
				if (waitingFor > 4.0 && !waitLogged)
				{
					waitLogged = true;
					string why = !inGame
						? "the view isn't the cab view (interface " + Program.Renderer.CurrentInterface + ", camera " + Program.Renderer.Camera.CurrentMode + ")"
						: !Keyhole(train, out _, out _, out _)
							? "the conductor's panel in car " + (Car + 1) + " isn't placed in the world yet (that car shows " + (Car >= 0 && Car < train.Cars.Length ? train.Cars[Car].CurrentCarSection.ToString() : "?") + ")"
							: "the post couldn't be found from the panel's keyhole";
					Log("can't go to the post yet: " + why + ".");
				}
			}
			Signals(train, dt);
			return moved;
		}

		/// <summary>The conductor has no use for the driver's cab: it isn't shown (the driver's car shows its body as the
		/// others do: VrCabKit leaves it whole in conductor mode), which also saves updating its hundreds of parts.</summary>
		private static void HideCab(TrainBase train)
		{
			CarBase driver = train.Cars[train.DriverCar];
			if (driver.CurrentCarSection == LibRender2.Trains.CarSectionType.Interior)
			{
				driver.ChangeCarSection(LibRender2.Trains.CarSectionType.NotVisible);
				Log("the driver's cab isn't shown (conductor mode): car " + (train.DriverCar + 1) + " shows its body.");
			}
		}

		private static bool GoToPost(TrainBase train, CameraProperties camera, double playerScale)
		{
			if (!Keyhole(train, out Vector3 hole, out _, out _) || !Facing(train, out Vector3 inward))
			{
				return false;
			}
			CarBase car = train.Cars[Car];
			Vector3 h = VrWalk.ToCar(car, hole), d = VrWalk.ToCar(car, hole + inward) - h;
			double len = Math.Sqrt(d.X * d.X + d.Z * d.Z);
			if (len < 1e-6) return false;
			double dx = d.X / len, dz = d.Z / len;
			postX = h.X - dx * PostDistance;
			postZ = h.Z - dz * PostDistance;
			VrWalk.StandAt(train, camera, Car, postX, postZ, Math.Atan2(dx, dz), playerScale);
			return true;
		}

		/// <summary>The way you look at the first panel, square to it (its lock can be turned round on it: the R211A's), in the
		/// world.</summary>
		internal static bool Facing(TrainBase train, out Vector3 into)
		{
			into = Vector3.Zero;
			if (!Keyhole(train, out Vector3 hole, out _, out _)) return false;
			ObjectState s = Panels[0].Part.internalObject;
			into = Vector3.Normalize(VrCabTouch.ModelToWorld(s.Rotate * s.Translation, Panels[0].Hole + Panels[0].Face) - hole);
			return true;
		}

		// ---- the signals ----

		/// <summary>The AI must not leave yet: the doors are shut at a station but the T/O and conductor haven't signalled.
		/// (Not when the game goes on without the headset: there's no conductor then, and the train stood there for ever;
		/// DESIGN §17.44.)</summary>
		internal static bool HoldsTrain(TrainBase train) =>
			TakesDoors(train) && LocalOperator && (State == Phase.DoorsOpen || State == Phase.Ready || State == Phase.Signalled || State == Phase.Answering);

		/// <summary>The doors are the conductor's: the AI leaves them alone.</summary>
		internal static bool TakesDoors(TrainBase train) => Active && !VrRenderer.Alone && train == TrainManager.PlayerTrain;

		/// <summary>The T/O is told to go. A stop whose platform side was never opened (the conductor opened the wrong side, or
		/// one side of two) isn't over for OpenBVE, whose AI would wait there for ever: end it. Nor is one with platforms on
		/// both sides that were opened one after the other (OpenBVE wants both open at once): that is a stop like any other.
		/// One short of the stop isn't that: the train moves up first.</summary>
		private static void Clear(TrainBase train)
		{
			State = Phase.Clear;
			if (!StillPending(train)) return;
			RouteManager2.Stations.RouteStation s = Program.CurrentRoute.Stations[train.Station];
			// (a terminal, a change of ends or a jump still has to happen)
			if (s.Type != OpenBveApi.Runtime.StationType.Normal && s.Type != OpenBveApi.Runtime.StationType.RequestStop) return;
			bool missed = PlatformSideShut(train);
			train.StationState = TrainStopState.Completed;
			if (!missed)
			{
				Log("both sides were opened at " + s.Name + ", one after the other: the stop is done.");
				return;
			}
			WrongSides++;
			Log("the platform side was never opened at " + s.Name + ": the T/O goes all the same.");
			VrNotice.Show("The doors on the platform side weren't opened.\nThe train goes on.", 5.0);
		}
		/// <summary>Stops left with the platform side shut (the log, the self-test).</summary>
		internal static int WrongSides;

		/// <summary>At the stop, but a side the station opens hasn't been opened yet.</summary>
		private static bool PlatformSideShut(TrainBase train)
		{
			if (!StillPending(train)) return false;
			RouteManager2.Stations.RouteStation s = Program.CurrentRoute.Stations[train.Station];
			return s.OpenLeftDoors && !served[0] || s.OpenRightDoors && !served[1];
		}

		/// <summary>One of the station's two platform sides has been opened, the other hasn't.</summary>
		private static bool OneSideLeft(TrainBase train)
		{
			RouteManager2.Stations.RouteStation s = Program.CurrentRoute.Stations[train.Station];
			return s.OpenLeftDoors && s.OpenRightDoors && served[0] != served[1];
		}

		/// <summary>At the stop, and for OpenBVE the doors haven't been opened there yet (the AI's own test, AI.SimpleHuman).</summary>
		private static bool StillPending(TrainBase train)
		{
			int st = train.Station;
			if (st < 0 || train.StationState != TrainStopState.Pending) return false;
			RouteManager2.Stations.RouteStation s = Program.CurrentRoute.Stations[st];
			if (!s.StopsHere(train) || !(s.OpenLeftDoors || s.OpenRightDoors)) return false;
			int k = s.GetStopIndex(train);
			return k >= 0 && train.StationDistanceToStopPoint < s.Stops[k].BackwardTolerance;
		}

		/// <summary>The panel's BUZZER (its twin in the conductor's cab), in or out. Only called with the key turned
		/// (VrCabButtons holds a keyed button up while the panel is off).</summary>
		internal static void Buzzer(TrainBase train, bool down)
		{
			if (!Active || train == null) return;
			if (down)
			{
				pressing = true;
				pressTime = 0.0;
				presses++;
				shutFor = 0.0; // the conductor is signalling: the T/O waits for it
				Presses++;
				if (buzzStart != null && (ownSound == null || !ownSound.IsPlaying()))
				{
					// The buzzer sounds in the T/O's cab; you hear a little of it through the train.
					ownSound = Program.Sounds.PlaySound(buzzStart, 1.0, 0.35, PanelSpot(train), train.Cars[Car], false);
				}
			}
			else if (pressing)
			{
				pressing = false;
				if (pressTime >= LongBuzz) longPresses++;
				sinceRelease = 0.0;
				StopOwn(train);
			}
		}

		/// <summary>The driver's cab's own BUZZER with no conductor to answer it: the train's buzzer, while it's held in. (Its
		/// OpenBVE command, the second horn, is silent on most of these trains, "stand clear" on the R142As and a horn on the
		/// R211A: DESIGN §17.44.)</summary>
		internal static void CabBuzzer(TrainBase train, Vector3 at, bool down)
		{
			if (train == null || buzzStart == null) return;
			CarBase cab = train.Cars[train.DriverCar];
			if (down)
			{
				if (cabSound == null || !cabSound.IsPlaying()) cabSound = Program.Sounds.PlaySound(buzzStart, 1.0, 1.0, at, cab, false);
				return;
			}
			if (cabSound != null && cabSound.IsPlaying())
			{
				Program.Sounds.StopSound(cabSound);
				if (buzzEnd != null) Program.Sounds.PlaySound(buzzEnd, 1.0, 1.0, at, cab, false);
			}
			cabSound = null;
		}
		/// <summary>That buzzer's sound while the button is held in (self-test).</summary>
		internal static SoundSource CabSound => cabSound;

		/// <summary>The T/O buzzes the conductor `count` short buzzes: the AI's answer, or a T/O's in OBND's own multiplayer.</summary>
		internal static void OperatorBuzz(int count)
		{
			if (!Active) return;
			buzzLeft = Math.Max(1, count);
			buzzOn = false;
			timer = 0.0;
			State = Phase.Answering;
		}

		private static void Signals(TrainBase train, double dt)
		{
			bool stopped = Math.Abs(train.CurrentSpeed) < Standstill;
			bool open = DoorsOpen(train);
			if (train.Station != servedAt || train.VrJumps != servedJump || Math.Abs(train.CurrentSpeed) > UnderWay)
			{
				servedAt = train.Station;
				servedJump = train.VrJumps;
				served[0] = served[1] = false;
			}
			if (stopped && open)
			{
				for (int side = 0; side < 2; side++)
				{
					served[side] |= Array.Exists(train.Cars, c => c.Doors != null && c.Doors.Length > side && c.Doors[side].AnticipatedOpen);
				}
			}
			if (pressing)
			{
				pressTime += dt;
			}
			if (Math.Abs(train.CurrentSpeed) > UnderWay && State != Phase.Running && State != Phase.Clear)
			{
				// it left all the same (without the headset the AI worked the doors, or somebody drove it by keyboard): the
				// next stop starts afresh, or the AI would hold the brakes on
				Log("the train is under way (" + State + ").");
				if (operatorSound != null) Program.Sounds.StopSound(operatorSound);
				operatorSound = null;
				buzzOn = false;
				State = Phase.Running;
			}
			// the conductor's buzzes: a signal ends 1.5 s after the last one let go
			if (presses > 0 && !pressing && sinceRelease >= 0.0)
			{
				sinceRelease += dt;
				if (sinceRelease > GroupGap)
				{
					Signalled(presses, longPresses, stopped, open);
					presses = longPresses = 0;
					sinceRelease = -1.0;
				}
			}
			switch (State)
			{
				case Phase.Running:
					if (open && stopped)
					{
						State = Phase.DoorsOpen;
						Log("doors open" + (train.Station >= 0 ? " at " + Program.CurrentRoute.Stations[train.Station].Name : "") + ".");
					}
					break;
				case Phase.DoorsOpen:
					if (!open)
					{
						State = Phase.Ready;
						shutFor = 0.0;
						if (PlatformSideShut(train))
						{
							// time to take the key across to the other panel: the T/O doesn't go by itself
							Log("doors shut, but the platform side hasn't been opened: the T/O goes only on the conductor's ready signal.");
							VrNotice.Show(OneSideLeft(train) ? "This station has platforms on both sides:\nopen the other side too." : "That wasn't the platform side:\nopen the doors on the other side.", 5.0);
						}
						else Log("doors shut: the T/O goes on the conductor's ready signal (" + SignalCount + " buzzes), or in " + AutoGo.ToString("0", CultureInfo.InvariantCulture) + " s.");
					}
					break;
				case Phase.Ready:
				case Phase.Signalled:
					if (open)
					{
						State = Phase.DoorsOpen;
					}
					else if (State == Phase.Signalled && LocalOperator && (timer -= dt) <= 0.0)
					{
						OperatorBuzz(SignalCount);
						Log("the T/O answers with " + SignalCount + " short buzzes.");
					}
					else if (State == Phase.Ready && LocalOperator && !PlatformSideShut(train) && (shutFor += dt) >= AutoGo)
					{
						Log("doors shut " + AutoGo.ToString("0", CultureInfo.InvariantCulture) + " s, no signal: the T/O goes.");
						Clear(train);
					}
					break;
				case Phase.Answering:
					timer -= dt;
					if (timer > 0.0) break;
					if (buzzOn)
					{
						if (operatorSound != null) Program.Sounds.StopSound(operatorSound);
						operatorSound = null;
						if (buzzEnd != null) Program.Sounds.PlaySound(buzzEnd, 1.0, 1.0, PanelSpot(train), train.Cars[Car], false);
						buzzOn = false;
						buzzLeft--;
						timer = BuzzGap;
						if (buzzLeft <= 0)
						{
							if (LocalOperator) Clear(train);
							else State = Phase.Running;
						}
					}
					else
					{
						if (buzzStart != null) operatorSound = Program.Sounds.PlaySound(buzzStart, 1.0, 1.0, PanelSpot(train), train.Cars[Car], false);
						buzzOn = true;
						OperatorBuzzes++;
						timer = ShortBuzz;
					}
					break;
				case Phase.Clear:
					if (open && stopped)
					{
						State = Phase.DoorsOpen;
					}
					else if (!stopped)
					{
						State = Phase.Running;
						Departures++;
						Log("the train is leaving.");
					}
					break;
			}
		}

		/// <summary>The conductor finished a signal: `count` buzzes, `longs` of them long.</summary>
		private static void Signalled(int count, int longs, bool stopped, bool open)
		{
			bool ready = count == SignalCount;
			SignalSent?.Invoke(count, longs == count);
			string what = count + " buzz(es), " + (longs == count ? "all long" : longs == 0 ? "short" : longs + " long");
			if (State == Phase.Ready && ready)
			{
				ReadySignals++;
				State = Phase.Signalled;
				timer = AnswerAfter;
				Log("the conductor gives the ready signal (" + what + ")" + (LocalOperator ? ": the T/O will answer." : ": sent to the T/O."));
			}
			else if (State == Phase.Ready)
			{
				WrongSignals++;
				Log("the conductor buzzes " + what + ": not the ready signal (" + SignalCount + " buzzes), the T/O doesn't answer.");
			}
			else
			{
				Log("the conductor buzzes " + what + (open ? " with the doors open" : !stopped ? " on the move" : "") + ": the T/O doesn't answer.");
			}
		}

		private static void StopOwn(TrainBase train)
		{
			if (ownSound != null && ownSound.IsPlaying())
			{
				Program.Sounds.StopSound(ownSound);
				if (buzzEnd != null) Program.Sounds.PlaySound(buzzEnd, 1.0, 0.35, PanelSpot(train), train.Cars[Car], false);
			}
			ownSound = null;
		}

		/// <summary>The keyhole in the conductor's car's frame (where the buzzer sounds); the car's middle if not placed.</summary>
		private static Vector3 PanelSpot(TrainBase train) =>
			Keyhole(train, out Vector3 hole, out _, out _) ? VrWalk.ToCar(train.Cars[Car], hole) : Vector3.Zero;

		/// <summary>Are any doors open (or told to open, or not yet fully shut)?</summary>
		internal static bool DoorsOpen(TrainBase train)
		{
			foreach (CarBase c in train.Cars)
			{
				if (c.Doors == null) continue;
				foreach (Door d in c.Doors)
				{
					if (d.AnticipatedOpen || d.State != 0.0) return true;
				}
			}
			return false;
		}

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: conductor: " + what);
	}
}
