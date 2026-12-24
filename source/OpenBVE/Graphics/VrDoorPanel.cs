// OpenBVE VR: the door panel's logic (step 10, DESIGN §13, D4).
//
// The panel buttons (vr.xml <Button action="Door:OpenLeft"> ...) come here. A thin layer on OpenBVE's own doors:
//   - with <Doors manual="true">, the train's doors no longer open and close by themselves at stations, so they don't
//     fight the panel (the keyboard door keys still work);
//   - OPEN works only at a standstill (the panel's DOOR ENABLE lamp) and OpenBVE's interlock (the plugin or the route) can
//     still refuse it;
//   - CLOSE plays the announcement ("Stand clear of the closing doors, please": vr.xml announce=, the train's own
//     recording), then the warning (the chime), and closes that side when it ends; OPEN on that side before then
//     stops the close;
//   - lamps: doorsleft / doorsright (that side's doors aren't all shut), doorenable (doors may be opened now),
//     closing (a close is under way);
//   - with <Doors keyhole="x,y,z" keypart="..." key="..."> the panel works only with the door key (the Vapor key) in
//     its keyhole and turned, as on the real train: the key hangs on your belt (VrKey), and the panel's buttons within
//     keyreach of the keyhole are dead without it. Driver mode only; the conductor has a panel of their own;
//   - in the conductor's cab (conductor mode) each panel works the doors on its own side of the train, and each of its two
//     columns the cars on that side of you as you face it: on the right wall the left column is the front of the train
//     (cars 1-5 on the R142) and the right column the back (6-10); on the left wall, where the front of the train is to
//     your right, the other way round (DESIGN §17.42). The key at CREW works the conductor's car only;
//   - PARTIAL CLOSE (Door:PartialLeft / PartialRight) shuts one leaf of every doorway it reaches; OPEN opens them again,
//     CLOSE shuts the rest. Each car's doors show their own state (CarBase.VrOwnDoors), so half a train open shows.
using System;
using System.Globalization;
using System.IO;
using System.Xml;
using OpenBveApi.Runtime;
using SoundManager;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrDoorPanel
	{
		internal enum Action { None, OpenLeft, CloseLeft, OpenRight, CloseRight, PartialLeft, PartialRight }

		/// <summary>Below this the train is at a standstill and doors may open (m/s; 0.3 km/h).</summary>
		private const double Standstill = 0.3 / 3.6;

		private static bool manual;
		/// <summary>The train whose doors were set to manual, and how it had them.</summary>
		private static TrainBase manualTrain;
		private static DoorMode wasOpenMode, wasCloseMode;
		/// <summary>The station at the last update: a jump to another forgets the closes that were waiting.</summary>
		private static int station = -1, jumps;
		private static double closeDelay = 3.5;
		private static SoundBuffer warning, announce;
		private static SoundSource warningSource, announceSource;
		/// <summary>Seconds until the chime, after the announcement (negative: none to come); where it sounds.</summary>
		private static double chimeIn = -1.0;
		private static CarBase chimeCar;
		private static Vector3 chimeAt;
		/// <summary>A CLOSE under way: its side (0 left, 1 right), the cars it's for (the panel's car, its half and the key at
		/// CREW: see InScope) and the seconds until the doors move.</summary>
		private sealed class Pending
		{
			internal int Side, Car, Half;
			internal bool Crew;
			internal double In;
		}
		private static readonly System.Collections.Generic.List<Pending> pending = new System.Collections.Generic.List<Pending>();
		/// <summary>Partial close: per car and side, one leaf of each doorway is held shut.</summary>
		private static bool[,] held;

		internal static int Opens, Closes, Refused, Partials;
		internal static bool Configured;

		/// <summary>A door panel's keyhole: on the panel of &lt;Doors keyhole=...&gt; (the first) or of a &lt;DoorPanel&gt;
		/// (more panels in the driver's cab, e.g. the one on the other wall, for platforms on that side: DESIGN §17.19).
		/// Its buttons within Reach of it work only with the key in it and turned.</summary>
		internal sealed class Lock
		{
			internal string Name = "door panel";
			/// <summary>The cab part it's on, and the keyhole's mouth, the direction into it and the lock's up, in that
			/// part's own coordinates.</summary>
			internal string Part = "";
			internal Vector3 At, In = new Vector3(1, 0, 0), Up = new Vector3(0, 1, 0);
			internal double Reach = 0.2;
			internal AnimatedObject Panel;
			/// <summary>The modelled key switch's escutcheon side and rosette radius (vr.xml lockplate=, lockdisc=; VrKeySwitch).</summary>
			internal double PlateSize = VrKeySwitch.DefaultPlate, DiscRadius = VrKeySwitch.DefaultDisc;
		}

		internal static readonly System.Collections.Generic.List<Lock> Locks = new System.Collections.Generic.List<Lock>();
		/// <summary>The panel has a keyhole (vr.xml keyhole=): the door key is needed.</summary>
		internal static bool HasKeyhole => Locks.Count > 0;
		/// <summary>The key is on your belt for this panel: it has a keyhole and you're the driver.</summary>
		internal static bool KeyedForDriver => HasKeyhole && !VrConductor.Requested && !VrAiConductor.Requested;
		internal static string KeyModel = "";

		internal static bool Closing(int side) => pending.Exists(p => p.Side == side);
		/// <summary>How long until that side's doors told to shut do (0: none are waiting).</summary>
		internal static double ClosingIn(int side)
		{
			double left = 0.0;
			foreach (Pending p in pending)
			{
				if (p.Side == side) left = System.Math.Max(left, p.In);
			}
			return left;
		}
		/// <summary>CLOSE waits (a chime, an announcement, a delay) before the doors shut; not on a train with none (the R32's).</summary>
		internal static bool Warns => closeDelay > 0.0 || warning != null || announce != null;
		internal static bool WarningPlaying => warningSource != null && warningSource.IsPlaying();

		/// <summary>Which keyed panel this driver's-cab button (lifted from `from` at `at`) is on: its keyhole's number, or -1.</summary>
		internal static int OnKeyedPanel(string from, Vector3 at)
		{
			if (!KeyedForDriver || string.IsNullOrEmpty(from)) return -1;
			string f = from.Replace('\\', '/').Trim();
			int best = -1;
			double bestD = double.MaxValue;
			for (int i = 0; i < Locks.Count; i++)
			{
				double dist = (at - Locks[i].At).Norm();
				if (string.Equals(f, Locks[i].Part.Replace('\\', '/').Trim(), StringComparison.OrdinalIgnoreCase) && dist <= Locks[i].Reach && dist < bestD)
				{
					best = i;
					bestD = dist;
				}
			}
			return best;
		}

		/// <summary>A driver's keyhole this frame, in the world: its mouth, the direction into the panel and the lock's up.
		/// False until the cab has been placed.</summary>
		internal static bool Keyhole(TrainBase train, int index, out Vector3 hole, out Vector3 inward, out Vector3 up)
		{
			hole = inward = up = Vector3.Zero;
			if (index < 0 || index >= Locks.Count || train == null) return false;
			Lock k = Locks[index];
			if (k.Panel == null) k.Panel = VrCabButtons.FindPart(train, -1, k.Part, -1);
			ObjectState s = k.Panel?.internalObject;
			if (s == null) return false;
			Matrix4D m = s.Rotate * s.Translation;
			if (m.Row3.X == 0.0 && m.Row3.Y == 0.0 && m.Row3.Z == 0.0) return false; // not placed yet
			hole = VrCabTouch.ModelToWorld(m, k.At);
			inward = Vector3.Normalize(VrCabTouch.ModelToWorld(m, k.At + k.In) - hole);
			Vector3 u = VrCabTouch.ModelToWorld(m, k.At + k.Up) - hole;
			up = Vector3.Normalize(u - inward * Vector3.Dot(u, inward));
			return true;
		}

		/// <summary>vr.xml keyhole=, keypart=, keyin=, keyreach= (on &lt;Doors&gt; or &lt;DoorPanel&gt;): one more keyhole.</summary>
		private static void AddLock(XmlElement e, string name)
		{
			Locks.Add(new Lock
			{
				Name = name,
				At = VrCabKit.Vec(e, "keyhole", Vector3.Zero),
				In = Vector3.Normalize(VrCabKit.Vec(e, "keyin", new Vector3(1, 0, 0))),
				Part = e.GetAttribute("keypart"),
				Reach = VrCabKit.Num(e, "keyreach", 0.2),
				PlateSize = VrCabKit.Num(e, "lockplate", VrKeySwitch.DefaultPlate),
				DiscRadius = VrCabKit.Num(e, "lockdisc", VrKeySwitch.DefaultDisc)
			});
		}

		/// <summary>vr.xml &lt;DoorPanel name="..." keyhole="x,y,z" keypart="..." keyin="x,y,z" keyreach="0.2" /&gt;: another
		/// door panel in the driver's cab, with its own keyhole (after &lt;Doors&gt;, which has the first).</summary>
		internal static void ConfigurePanel(XmlElement e)
		{
			if (!e.HasAttribute("keyhole") || !e.HasAttribute("keypart"))
			{
				Program.FileSystem.AppendToLogFile("VR: vr.xml <DoorPanel> needs keyhole= and keypart=; ignored.");
				return;
			}
			AddLock(e, e.HasAttribute("name") ? e.GetAttribute("name") : "door panel " + (Locks.Count + 1));
			Program.FileSystem.AppendToLogFile("VR: another door panel with a keyhole: " + Locks[Locks.Count - 1].Name + " (on " + Locks[Locks.Count - 1].Part + ").");
		}

		/// <summary>Forgets the last train's panel.</summary>
		internal static void Reset()
		{
			Configured = false;
			Locks.Clear();
			KeyModel = "";
			if (manual && manualTrain != null)
			{
				manualTrain.Specs.DoorOpenMode = wasOpenMode; // no panel (its vr.xml went wrong): the doors work as the train has them
				manualTrain.Specs.DoorCloseMode = wasCloseMode;
			}
			manualTrain = null;
			station = -1;
			manual = false;
			closeDelay = 3.5;
			warning = null;
			warningSource = null;
			announce = null;
			announceSource = null;
			chimeIn = -1.0;
			chimeCar = null;
			pending.Clear();
			held = null;
			Opens = Closes = Refused = Partials = 0;
		}

		/// <summary>vr.xml &lt;Doors manual="true" warning="Sounds/..." closedelay="3.5" /&gt;; the warning's path is from the
		/// train's folder.</summary>
		internal static void Configure(TrainBase train, XmlElement e, string kitFolder)
		{
			Configured = true;
			if (e.HasAttribute("keyhole"))
			{
				Locks.Clear();
				AddLock(e, e.HasAttribute("name") ? e.GetAttribute("name") : "door panel");
				string key = e.HasAttribute("key") ? e.GetAttribute("key") : "Common/VaporKey.csv";
				string own = Path.Combine(kitFolder, key), shared = Path.Combine(Path.Combine(Program.FileSystem.DataFolder, "VrKit"), key);
				KeyModel = File.Exists(own) ? own : shared;
			}
			manual = !string.Equals(e.GetAttribute("manual"), "false", StringComparison.OrdinalIgnoreCase);
			if (double.TryParse(e.GetAttribute("closedelay"), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d >= 0.0)
			{
				closeDelay = d;
			}
			warning = TrainSound(train, e.GetAttribute("warning"), "door warning sound", "doors will close without it");
			announce = TrainSound(train, e.GetAttribute("announce"), "doors closing announcement", "CLOSE goes straight to the chime");
			if (manual)
			{
				Program.FileSystem.AppendToLogFile("VR: doors: manual from the panel (were open " + train.Specs.DoorOpenMode + ", close " + train.Specs.DoorCloseMode + ").");
				manualTrain = train;
				wasOpenMode = train.Specs.DoorOpenMode;
				wasCloseMode = train.Specs.DoorCloseMode;
				train.Specs.DoorOpenMode = DoorMode.Manual;
				train.Specs.DoorCloseMode = DoorMode.Manual;
			}
		}

		/// <summary>A sound of the train's own (a path from its folder), or null.</summary>
		private static SoundBuffer TrainSound(TrainBase train, string sound, string what, string without)
		{
			if (string.IsNullOrEmpty(sound)) return null;
			string path = Path.Combine(train.TrainFolder, sound.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar));
			if (File.Exists(path)) return Program.Sounds.RegisterBuffer(path, 10.0);
			Program.FileSystem.AppendToLogFile("VR: " + what + " " + path + " not found; " + without + ".");
			return null;
		}

		/// <summary>The same control for the other side of the train (a panel in a car that runs reversed).</summary>
		internal static Action Swap(Action a)
		{
			switch (a)
			{
				case Action.OpenLeft: return Action.OpenRight;
				case Action.OpenRight: return Action.OpenLeft;
				case Action.CloseLeft: return Action.CloseRight;
				case Action.CloseRight: return Action.CloseLeft;
				case Action.PartialLeft: return Action.PartialRight;
				case Action.PartialRight: return Action.PartialLeft;
				default: return a;
			}
		}

		/// <summary>The same kind of control (open, close, partial) for side 0 (left) or 1 (right).</summary>
		internal static Action OnSide(Action a, int side)
		{
			switch (a)
			{
				case Action.OpenLeft: case Action.OpenRight: return side == 0 ? Action.OpenLeft : Action.OpenRight;
				case Action.CloseLeft: case Action.CloseRight: return side == 0 ? Action.CloseLeft : Action.CloseRight;
				case Action.PartialLeft: case Action.PartialRight: return side == 0 ? Action.PartialLeft : Action.PartialRight;
				default: return a;
			}
		}

		/// <summary>The same lamp for the other side (doorsleft / doorsright); any other kind as it is.</summary>
		internal static string Swap(string light) => light == "doorsleft" ? "doorsright" : light == "doorsright" ? "doorsleft" : light;

		/// <summary>Is car i in the front part of the train, seen from the conductor's cab in `car`? The conductor's own car
		/// goes with the part its doors are in: a car that runs reversed has its cab at its back end, its doors ahead of you
		/// (the R142's car 5: 1-5 and 6-10); any other has its cab at its front end, its doors behind you (the R62a's car 6:
		/// also 1-5 and 6-10).</summary>
		internal static bool Front(int i, int car) => VrConductor.Mirrored ? i <= car : i < car;

		/// <summary>Does a button reach car i? The key at CREW: the panel's car only. A conductor's half: 1 the front part of
		/// the train, -1 the back part (Front). Else the whole train.</summary>
		internal static bool InScope(int i, int car, int half, bool crew)
		{
			if (crew) return i == car;
			if (half == 0) return true;
			return Front(i, car) == half > 0;
		}

		/// <summary>Has that side been told to open (and not yet to close), in the cars a button reaches?</summary>
		private static bool AnyOpen(TrainBase train, int side, int car, int half, bool crew)
		{
			for (int i = 0; i < train.Cars.Length; i++)
			{
				if (InScope(i, car, half, crew) && CarDoorOpen(train, i, side)) return true;
			}
			return false;
		}

		/// <summary>The cars a CLOSE or PARTIAL CLOSE works: those it reaches.</summary>
		private static bool Shuts(TrainBase train, int i, int side, int car, int half, bool crew) => InScope(i, car, half, crew);

		private static string Describe(TrainBase train, int side, int car, int half, bool crew)
		{
			string s = side == 0 ? "left" : "right";
			if (crew) return s + " (car " + (car + 1) + " only, the key at CREW)";
			int front = VrConductor.Mirrored ? car + 1 : car;
			if (half > 0) return s + " (cars 1-" + front + ", ahead)";
			if (half < 0) return s + " (cars " + (front + 1) + "-" + train.Cars.Length + ", behind)";
			return s;
		}

		private static bool Held(int i, int side) => held != null && i < held.GetLength(0) && held[i, side];

		/// <param name="car">The car the panel is in (-1: the driver's): where the warning sounds.</param>
		/// <param name="at">Where in that car (its frame), if known; else its driver's position.</param>
		/// <param name="crew">The panel's key is at CREW: single-door access, only the panel's own car's doors.</param>
		/// <param name="half">A conductor's half-train button: 1 the front part of the train, -1 the back part (Front); 0 all.</param>
		/// <returns>Why it was refused, in words for the player; null if it wasn't.</returns>
		internal static string Press(TrainBase train, Action action, int car = -1, OpenBveApi.Math.Vector3? at = null, bool crew = false, int half = 0)
		{
			if (train == null || action == Action.None)
			{
				return null;
			}
			int side = action == Action.OpenLeft || action == Action.CloseLeft || action == Action.PartialLeft ? 0 : 1;
			int panelCar = car >= 0 && car < train.Cars.Length ? car : train.DriverCar;
			bool whole = !crew && half == 0;
			string name = Describe(train, side, panelCar, half, crew);
			if (held == null || held.GetLength(0) != train.Cars.Length) held = new bool[train.Cars.Length, 2];
			bool open = action == Action.OpenLeft || action == Action.OpenRight;
			bool partial = action == Action.PartialLeft || action == Action.PartialRight;
			if (open)
			{
				if (!Enabled(train))
				{
					Refused++;
					Program.FileSystem.AppendToLogFile("VR: doors: " + name + " OPEN refused: " + (Math.Abs(train.CurrentSpeed) >= Standstill ? "the train is moving" : "doors locked (" + train.SafetySystems.DoorInterlockState + ")") + ".");
					return Math.Abs(train.CurrentSpeed) >= Standstill ? NotMoving : "The train has its doors locked";
				}
				int stopped = pending.RemoveAll(p => p.Side == side && (crew ? p.Crew && p.Car == panelCar : p.Half == half || p.Half == 0 || half == 0));
				if (stopped > 0)
				{
					Program.FileSystem.AppendToLogFile("VR: doors: " + name + " OPEN stops the close.");
					if (!Closing(0) && !Closing(1))
					{
						if (warningSource != null) Program.Sounds.StopSound(warningSource);
						if (announceSource != null) Program.Sounds.StopSound(announceSource);
						warningSource = null;
						announceSource = null;
						chimeIn = -1.0;
					}
					return null;
				}
				int reopened = 0;
				for (int i = 0; i < train.Cars.Length; i++)
				{
					if (InScope(i, panelCar, half, crew) && Held(i, side))
					{
						held[i, side] = false; // the leaves open again (Update)
						reopened++;
					}
				}
				if (reopened > 0)
				{
					Program.FileSystem.AppendToLogFile("VR: doors: " + name + " OPEN: the partly closed doors open again (" + reopened + " car(s)).");
				}
				bool allOpen = true;
				for (int i = 0; i < train.Cars.Length; i++)
				{
					if (InScope(i, panelCar, half, crew) && !CarDoorOpen(train, i, side)) allOpen = false;
				}
				if (allOpen)
				{
					return null;
				}
				if (train.Specs.DoorOpenMode == DoorMode.Automatic)
				{
					Program.FileSystem.AppendToLogFile("VR: doors: " + name + " OPEN ignored: this train's doors open by themselves.");
					return "This train's doors open by themselves";
				}
				if (whole) train.OpenDoors(side == 0, side == 1);
				else
				{
					for (int i = 0; i < train.Cars.Length; i++)
					{
						if (InScope(i, panelCar, half, crew)) train.Cars[i].OpenDoors(side == 0, side == 1);
					}
				}
				if (AnyOpen(train, side, panelCar, half, crew))
				{
					Opens++;
					Program.FileSystem.AppendToLogFile("VR: doors: " + name + " doors open.");
				}
				else
				{
					Refused++;
					Program.FileSystem.AppendToLogFile("VR: doors: " + name + " OPEN refused by the interlock (" + train.SafetySystems.DoorInterlockState + ").");
					return "The train has the doors on this side locked";
				}
				return null;
			}
			if (partial)
			{
				int cars = 0;
				for (int i = 0; i < train.Cars.Length; i++)
				{
					CarBase c = train.Cars[i];
					if (!Shuts(train, i, side, panelCar, half, crew) || Held(i, side) || !CarDoorOpen(train, i, side) || c.Doors[side].State <= 0.05)
					{
						continue;
					}
					if (FindLeaves(train, i, side) == 0)
					{
						continue;
					}
					held[i, side] = true;
					if (c.VrLeaf[side] < 0.0) c.VrLeaf[side] = c.Doors[side].State;
					cars++;
				}
				if (cars > 0)
				{
					Partials++;
					CarBase where = train.Cars[panelCar];
					if (where.Doors != null && where.Doors.Length > side) where.Doors[side].CloseSound.Play(where.Specs.DoorClosePitch, 1.0, where, false);
				}
				Program.FileSystem.AppendToLogFile("VR: doors: " + name + " PARTIAL CLOSE: " + (cars > 0 ? "one leaf of each doorway shut in " + cars + " car(s)." : "no open doors to shut."));
				return null;
			}
			if (!AnyOpen(train, side, panelCar, half, crew) || pending.Exists(p => p.Side == side && p.Half == half && p.Crew == crew))
			{
				return null; // shut, or already closing
			}
			if (train.Specs.DoorCloseMode == DoorMode.Automatic)
			{
				Program.FileSystem.AppendToLogFile("VR: doors: " + name + " CLOSE ignored: this train's doors close by themselves.");
				return "This train's doors close by themselves";
			}
			if (!VrConductor.Active && !VrAiConductor.Active) VrPlatformMonitor.OnClose(); // the OPTO T/O looks at the platform first (log only)
			CarBase from = train.Cars[panelCar];
			Vector3 place = at ?? from.Driver;
			bool talking = announceSource != null && announceSource.IsPlaying() || chimeIn >= 0.0;
			double first = 0.0;
			if (announce != null && !talking && !WarningPlaying)
			{
				// "Stand clear of the closing doors, please", then the chime
				first = announce.Duration + 0.3;
				announceSource = Program.Sounds.PlaySound(announce, 1.0, 1.0, place, from, false);
				chimeIn = first;
				chimeCar = from;
				chimeAt = place;
			}
			else if (talking)
			{
				first = Math.Max(0.0, chimeIn); // an announcement is under way: close with it
			}
			else if (warning != null && !WarningPlaying)
			{
				warningSource = Program.Sounds.PlaySound(warning, 1.0, 1.0, place, from, false);
			}
			pending.Add(new Pending { Side = side, Car = panelCar, Half = half, Crew = crew, In = first + closeDelay });
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR: doors: {0} CLOSE: {1}warning, closing in {2:0.0} s.", name, first > 0.0 ? "announcement, " : "", first + closeDelay));
			return null;
		}

		private const string NotMoving = "Doors: not while the train is moving";

		/// <summary>At another station (a jump): what was closing at the last one isn't this one's (DESIGN §17.44).</summary>
		private static void Forget(TrainBase train)
		{
			if (train.Station < 0) return;
			if (station >= 0 && (train.Station != station || train.VrJumps != jumps) && (pending.Count > 0 || held != null))
			{
				if (pending.Count > 0) Program.FileSystem.AppendToLogFile("VR: doors: " + (train.Station != station ? "at another station" : "a jump back to this station") + ": the CLOSE that was waiting is forgotten.");
				pending.Clear();
				held = null; // (Update moves the leaves back to their doors)
				chimeIn = -1.0;
				if (warningSource != null) Program.Sounds.StopSound(warningSource);
				if (announceSource != null) Program.Sounds.StopSound(announceSource);
				warningSource = announceSource = null;
			}
			station = train.Station;
			jumps = train.VrJumps;
		}

		/// <summary>Called once a frame: closes what's due, and moves the partial-close leaves.</summary>
		internal static void Update(TrainBase train, double dt)
		{
			if (train == null)
			{
				return;
			}
			Forget(train);
			if (chimeIn >= 0.0)
			{
				chimeIn -= dt;
				if (chimeIn < 0.0)
				{
					chimeIn = -1.0;
					if (warning != null && !WarningPlaying && pending.Count > 0 && chimeCar != null)
					{
						warningSource = Program.Sounds.PlaySound(warning, 1.0, 1.0, chimeAt, chimeCar, false);
					}
				}
			}
			for (int k = pending.Count - 1; k >= 0; k--)
			{
				Pending p = pending[k];
				if (!AnyOpen(train, p.Side, p.Car, p.Half, p.Crew))
				{
					pending.RemoveAt(k); // shut some other way meanwhile
					continue;
				}
				p.In -= dt;
				if (p.In > 0.0)
				{
					continue;
				}
				pending.RemoveAt(k);
				if (!p.Crew && p.Half == 0)
				{
					train.CloseDoors(p.Side == 0, p.Side == 1);
				}
				else
				{
					for (int i = 0; i < train.Cars.Length; i++)
					{
						if (Shuts(train, i, p.Side, p.Car, p.Half, p.Crew)) CloseCar(train, i, p.Side);
					}
				}
				Closes++;
				Program.FileSystem.AppendToLogFile("VR: doors: " + Describe(train, p.Side, p.Car, p.Half, p.Crew) + " doors closing.");
			}
			MoveLeaves(train, dt);
		}

		/// <summary>The partial-close leaves: shut while held, else back with the rest of their doorway's doors; once the
		/// doors are shut, or the leaves are back with them, they follow the doors again.</summary>
		private static void MoveLeaves(TrainBase train, double dt)
		{
			for (int i = 0; i < train.Cars.Length; i++)
			{
				CarBase c = train.Cars[i];
				for (int side = 0; side < 2; side++)
				{
					if (c.VrLeaf[side] < 0.0 || c.Doors == null || c.Doors.Length <= side)
					{
						continue;
					}
					double door = c.Doors[side].State;
					bool h = Held(i, side);
					if (h && !c.Doors[side].AnticipatedOpen && door <= 0.0)
					{
						held[i, side] = false; // the whole doorway is shut now
						c.VrLeaf[side] = -1.0;
						continue;
					}
					double target = h ? 0.0 : door, v = c.VrLeaf[side];
					double rate = h ? c.Specs.DoorCloseFrequency : c.Specs.DoorOpenFrequency;
					if (rate <= 0.0) rate = 0.8;
					c.VrLeafOpening[side] = target > v;
					v = target > v ? Math.Min(target, v + rate * dt) : Math.Max(target, v - rate * dt);
					if (!h && Math.Abs(v - door) < 0.002)
					{
						c.VrLeaf[side] = -1.0;
						continue;
					}
					c.VrLeaf[side] = v;
				}
			}
		}

		/// <summary>One leaf of each doorway on that side of car i: the parts its side's doors move (a translation that
		/// changes as they open), the ones that move one way (the "plus" leaves). Found once per car. The count.</summary>
		internal static int FindLeaves(TrainBase train, int i, int side)
		{
			CarBase c = train.Cars[i];
			if (c.VrLeaves == null)
			{
				c.VrLeaves = new[] { new System.Collections.Generic.HashSet<AnimatedObject>(), new System.Collections.Generic.HashSet<AnimatedObject>() };
				if (c.CarSections.TryGetValue(LibRender2.Trains.CarSectionType.Exterior, out LibRender2.Trains.CarSection body))
				{
					double track = c.FrontAxle.Follower.TrackPosition - c.FrontAxle.Position;
					foreach (LibRender2.Trains.ElementsGroup g in body.Groups)
					{
						if (g?.Elements == null) continue;
						foreach (AnimatedObject e in g.Elements)
						{
							for (int s = 0; s < 2; s++)
							{
								double by = Moved(train, i, e, s, 1.0, true, track, false) - Moved(train, i, e, s, 0.0, false, track, false);
								// one that moves on a little each time (the R32's: value + delta * speed) has to be run until it's there
								if (Math.Abs(by) < 0.05 && VrCarDoors.ByDoors(e)) by = Moved(train, i, e, s, 1.0, true, track, true) - Moved(train, i, e, s, 0.0, false, track, true);
								if (by > 0.05) c.VrLeaves[s].Add(e);
							}
						}
					}
				}
				Program.FileSystem.AppendToLogFile("VR: doors: car " + (i + 1) + ": " + c.VrLeaves[0].Count + " left and " + c.VrLeaves[1].Count + " right door leaf part(s) for partial close.");
			}
			return c.VrLeaves[side].Count;
		}

		/// <summary>How far this part is moved (along x or z) with that side's doors at `state`.</summary>
		private static double Moved(TrainBase train, int i, AnimatedObject e, int side, double state, bool opening, double track, bool run)
		{
			double sum = 0.0;
			foreach (OpenBveApi.FunctionScripting.FunctionScript f in new[] { e.TranslateXFunction as OpenBveApi.FunctionScripting.FunctionScript, e.TranslateZFunction as OpenBveApi.FunctionScripting.FunctionScript })
			{
				if (f == null) continue;
				double keep = f.LastResult;
				CarBase.VrLeafSide = side;
				CarBase.VrLeafValue = state;
				CarBase.VrLeafOpen = opening;
				try
				{
					double to = f.ExecuteScript(train, i, Vector3.Zero, track, 0, true, 0.0, e.CurrentState);
					for (int k = 0; run && k < 12; k++) to = f.ExecuteScript(train, i, Vector3.Zero, track, 0, true, 0.5, e.CurrentState);
					sum += to;
				}
				catch
				{
					// a function this can't run on its own: not a leaf
				}
				finally
				{
					CarBase.VrLeafSide = -1;
					f.LastResult = keep;
				}
			}
			return sum;
		}

		/// <summary>doorsleft, doorsright, doorenable, closing: 1 lit, 0 dark; -1 if the kind isn't a door lamp.</summary>
		internal static double Lamp(TrainBase train, string kind)
		{
			switch (kind)
			{
				case "doorsleft":
					return AnyNotShut(train, true) ? 1.0 : 0.0;
				case "doorsright":
					return AnyNotShut(train, false) ? 1.0 : 0.0;
				case "doorenable":
					return Enabled(train) ? 1.0 : 0.0;
				case "closing":
					return Closing(0) || Closing(1) ? 1.0 : 0.0;
				default:
					if (kind.StartsWith("zone:", StringComparison.Ordinal))
					{
						// zone:side:half:car (a conductor's panel): that half's doors on that side aren't all shut
						string[] f = kind.Split(':');
						if (f.Length == 4 && int.TryParse(f[1], out int side) && int.TryParse(f[2], out int half) && int.TryParse(f[3], out int car))
						{
							for (int i = 0; i < train.Cars.Length; i++)
							{
								if (InScope(i, car, half, false) && train.Cars[i].Doors != null && train.Cars[i].Doors.Length > side && (train.Cars[i].Doors[side].State > 0.0 || train.Cars[i].Doors[side].AnticipatedOpen)) return 1.0;
							}
							return 0.0;
						}
					}
					return -1.0;
			}
		}

		/// <summary>The controllers' own door buttons (X and A): may they work this side's doors now? At a stand; or to shut
		/// doors that are open. As on the train, whose doors don't open under way (DESIGN §17.44).</summary>
		internal static bool ByButton(TrainBase train, int side, out string why)
		{
			why = NotMoving;
			return Math.Abs(train.CurrentSpeed) < Standstill || AnyNotShut(train, side == 0);
		}

		private static bool Enabled(TrainBase train) => Math.Abs(train.CurrentSpeed) < Standstill && train.SafetySystems.DoorInterlockState != DoorInterlockStates.Locked;


		/// <summary>Shuts one car's doors on one side, as the train's CloseDoors does for every car (the key at CREW).</summary>
		private static void CloseCar(TrainBase train, int index, int side)
		{
			CarBase car = train.Cars[index];
			DoorInterlockStates s = train.SafetySystems.DoorInterlockState;
			if (car.Doors == null || car.Doors.Length <= side || !car.Doors[side].AnticipatedOpen) return;
			if (s != DoorInterlockStates.Unlocked && s != (side == 0 ? DoorInterlockStates.Left : DoorInterlockStates.Right)) return;
			car.Doors[side].AnticipatedOpen = false;
			car.Doors[side].CloseSound.Play(car.Specs.DoorClosePitch, 1.0, car, false);
		}

		/// <summary>Is a door of this car on this side open or moving? (self-test)</summary>
		internal static bool CarDoorOpen(TrainBase train, int index, int side) =>
			train.Cars[index].Doors != null && train.Cars[index].Doors.Length > side && train.Cars[index].Doors[side].AnticipatedOpen;

		/// <summary>Is any door on that side not fully shut (open, or still moving)?</summary>
		private static bool AnyNotShut(TrainBase train, bool left)
		{
			TrainDoorState s = train.GetDoorsState(left, !left);
			return s != TrainDoorState.None && (s & TrainDoorState.AllClosed) == 0;
		}
	}
}
