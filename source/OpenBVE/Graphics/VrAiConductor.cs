// OpenBVE VR: driver + AI conductor mode (DESIGN-LOG §17.34).
//
// OpenBve.exe /vr=1 /vrrole=aiconductor (or "Driver + AI conductor" in the start menu): you drive, as in driver mode,
// and the AI is the conductor in the middle of the train. Conductor mode turned round (VrConductor: there the AI is the
// T/O and you work the doors):
//   - the doors are the conductor's: the driver's door panel buttons and the controllers' X/A door buttons do nothing,
//     and the Vapor key isn't on your belt (you have no doors to unlock);
//   - at a station, once the train is stopped within the stop's tolerances, the conductor opens the doors on the
//     platform side(s) (BerthDelay seconds later: they look at their zebra board first). Stopped short or past the stop,
//     they don't open: move up to the stop;
//   - doors already open when you're stopped at a station (OpenBVE opens them at the start station and on a jump) are
//     taken over as if the conductor had opened them;
//   - when the station's departure time comes (OpenBVE's own: the timetable, at least the stop's dwell; never sooner
//     than MinDwell after opening), they close
//     the doors as on the panel: the train's "stand clear" announcement, its chime, then the doors (VrDoorPanel's CLOSE);
//     at a terminal the doors stay open;
//   - once every door is shut they give the ready signal: two long buzzes in your cab (vr.xml <Conductor signal=>,
//     the train's own buzzer sound from buzzer= / buzzerend=);
//   - you answer on the cab's BUZZER (the button with the conductor's buzzerbutton= name, or one called BUZZER or
//     SIGNAL): as many buzzes, short or long, less than 1.5 s apart. Then you have the signal and may go;
//   - leaving without it (or with doors open) isn't stopped, only logged and counted (Violations), as the zebra-board
//     misses are: the record may later be used to score the run. A station the train doesn't stop at, or no doors to
//     open, is left alone.
// Needs a kit with a <Conductor> (its signal and buzzer sound); other trains: plain driver mode.
using System;
using System.Globalization;
using SoundManager;
using TrainManager.Car;
using TrainManager.Trains;
using OpenBveApi.Runtime;
using OpenBveApi.Trains;
using RouteManager2.Stations;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrAiConductor
	{
		/// <summary>/vrrole=aiconductor was given (or the menu's Driver + AI conductor).</summary>
		internal static bool Requested;
		/// <summary>On: asked for, you drive, and the train's kit has a conductor (its signal and buzzer).</summary>
		internal static bool Active => Requested && VrConductor.Configured && !VrConductor.Requested;

		/// <summary>Seconds stopped at the stop before the conductor opens (their look at the zebra board).</summary>
		internal const double BerthDelay = 1.5;
		/// <summary>Seconds after the last door shuts before the ready signal.</summary>
		private const double SignalAfter = 1.2;
		/// <summary>The conductor's long buzzes and the gap between them; the gap that ends your answer.</summary>
		internal const double LongOn = 0.9, LongGap = 0.45, GroupGap = 1.5;
		private const double Standstill = 0.3 / 3.6;

		/// <summary>Running between stations; Berthed: stopped at the stop, about to open; DoorsOpen: boarding; Closing:
		/// CLOSE given, the doors shutting; Shut: all shut, the signal about to come; Signalling: the conductor's buzzes;
		/// Waiting: for your answer; Clear: answered, go when you like; Terminal: the end of the line, doors stay open.</summary>
		internal enum Phase { Running, Berthed, DoorsOpen, Closing, Shut, Signalling, Waiting, Clear, Terminal }
		internal static Phase State = Phase.Running;
		private static double timer;
		private static int buzzLeft;
		private static bool buzzOn;
		private static SoundSource conductorSound, ownSound;
		private static int presses;
		private static bool pressing;
		private static double sinceRelease = -1.0;
		private static int station = -1;
		/// <summary>The train's jumps when last looked at: after one, even back to the same station, the stop is a new one.</summary>
		private static int jumps;
		private static bool offStopLogged;
		private static bool leftOpen, rightOpen;
		/// <summary>When the doors opened (seconds since midnight); the shortest stop with doors open (seconds).</summary>
		private static double openedAt;
		internal const double MinDwell = 5.0;

		// counts, for the log and the self-test
		internal static int Opens, TakenOver, Closes, ConductorBuzzes, DriverBuzzes, Answers, Departures, Violations;

		internal static void Reset()
		{
			State = Phase.Running;
			timer = 0.0;
			buzzLeft = 0;
			buzzOn = false;
			conductorSound = ownSound = null;
			presses = 0;
			pressing = false;
			sinceRelease = -1.0;
			station = -1;
			offStopLogged = false;
			leftOpen = rightOpen = false;
			Opens = TakenOver = Closes = ConductorBuzzes = DriverBuzzes = Answers = Departures = Violations = 0;
		}

		/// <summary>After the kit has loaded: say what this mode does on this train.</summary>
		internal static void Loaded()
		{
			if (!Requested) return;
			Log(Active
				? "on: you drive, the AI conductor works the doors (car " + (VrConductor.Car + 1) + ") and gives " + VrConductor.SignalCount + " long buzzes when ready; answer with " +
				  VrConductor.SignalCount + " on the cab's BUZZER."
				: "asked for, but this train's vr.xml has no <Conductor>: plain driver mode (your own doors).");
		}

		/// <summary>Is this driver's-cab button the buzzer to the conductor?</summary>
		internal static bool IsBuzzer(VrCabKit.ButtonDef d)
		{
			if (!Active || d == null || d.Car >= 0) return false;
			string n = (d.Name ?? "").Trim();
			return string.Equals(n, VrConductor.BuzzerName, StringComparison.OrdinalIgnoreCase) || n.IndexOf("BUZZER", StringComparison.OrdinalIgnoreCase) >= 0 ||
			       string.Equals(n, "SIGNAL", StringComparison.OrdinalIgnoreCase);
		}

		internal const string TheirDoors = "The conductor works the doors";
		/// <summary>Stopped this near a station's stop (metres), you've come to it; further away you're only waiting on the way in.</summary>
		private const double NearStop = 60.0;

		/// <summary>The conductor has the doors: always, but where the route gives no stop for the track the train stands on (a
		/// platform reached over a punch box's points). Nobody can tell there which side it is on, so you open them yourself,
		/// and the conductor takes them from then on (DESIGN §17.44).</summary>
		internal static bool HasDoors => Active && !NoStopHere(TrainManager.PlayerTrain);

		private static bool NoStopHere(TrainBase train)
		{
			if (train == null || State != Phase.Running || Math.Abs(train.CurrentSpeed) >= Standstill || train.StationState != TrainStopState.Pending) return false;
			int st = train.Station;
			if (st < 0 || st >= Program.CurrentRoute.Stations.Length) return false;
			RouteStation s = Program.CurrentRoute.Stations[st];
			return s != null && !s.Dummy && s.StopsHere(train) && (s.OpenLeftDoors || s.OpenRightDoors) && s.GetStopIndex(train) < 0 &&
			       train.StationDistanceToStopPoint < NearStop; // (not at a red signal on the way in; a platform further along is fine)
		}

		/// <summary>The doors are the conductor's: a driver's door button does nothing (logged once a press).</summary>
		internal static bool BlocksDriverDoors(string what)
		{
			if (!HasDoors) return false;
			Log(what + ": the doors are the conductor's (driver + AI conductor mode).");
			return true;
		}

		/// <summary>The cab's BUZZER, in or out.</summary>
		internal static void DriverBuzzer(TrainBase train, bool down)
		{
			if (!Active || train == null) return;
			CarBase cab = train.Cars[train.DriverCar];
			if (down)
			{
				pressing = true;
				presses++;
				DriverBuzzes++;
				SoundBuffer b = VrConductor.BuzzStart;
				// it sounds at the conductor's end; you hear a little of it in the cab
				if (b != null && (ownSound == null || !ownSound.IsPlaying())) ownSound = Program.Sounds.PlaySound(b, 1.0, 0.35, cab.Driver, cab, false);
			}
			else if (pressing)
			{
				pressing = false;
				sinceRelease = 0.0;
				if (ownSound != null && ownSound.IsPlaying())
				{
					Program.Sounds.StopSound(ownSound);
					if (VrConductor.BuzzEnd != null) Program.Sounds.PlaySound(VrConductor.BuzzEnd, 1.0, 0.35, cab.Driver, cab, false);
				}
				ownSound = null;
			}
		}

		/// <summary>Once a frame (the VR frame, or the self-test's).</summary>
		internal static void Update(TrainBase train, double dt)
		{
			if (!Active || train == null || train != TrainManager.PlayerTrain || train.AI != null) return;
			bool stopped = Math.Abs(train.CurrentSpeed) < Standstill;
			bool open = VrConductor.DoorsOpen(train);

			// your answer: a group of buzzes ends 1.5 s after the last let go
			if (presses > 0 && !pressing && sinceRelease >= 0.0 && (sinceRelease += dt) > GroupGap)
			{
				Answered(presses);
				presses = 0;
				sinceRelease = -1.0;
			}

			// jumped (OpenBVE's menu), to another station or back to this one: start afresh there. The doors still open, the train
			// late, and jumped back to the same station, they stayed open for as long as it had been late (DESIGN §17.44)
			bool jumped = train.VrJumps != jumps;
			jumps = train.VrJumps;
			if ((jumped || station >= 0 && train.Station >= 0 && train.Station != station) && State != Phase.Running)
			{
				StopBuzz(train);
				State = Phase.Running;
			}

			// the doors told to open again after they were closed (OpenBVE's own "somebody in the way", or the keyboard): shut them
			// once more, and signal again (they stayed open for good; DESIGN §17.44). Not while the chime of a CLOSE still goes:
			// they're open until it has.
			if (stopped && (State == Phase.Closing || State == Phase.Shut || State == Phase.Signalling || State == Phase.Waiting || State == Phase.Clear) &&
			    !VrDoorPanel.Closing(0) && !VrDoorPanel.Closing(1) && Reopened(train))
			{
				StopBuzz(train);
				leftOpen = SideOpen(train, 0);
				rightOpen = SideOpen(train, 1);
				openedAt = Program.CurrentRoute.SecondsSinceMidnight;
				State = Phase.DoorsOpen;
				Log("the doors are open again (" + Sides() + ").");
			}

			if (!stopped && State == Phase.Berthed) State = Phase.Running; // moved up before the doors opened: no departure

			// moving off before the signal
			if (!stopped && State != Phase.Running && State != Phase.Clear)
			{
				Violations++;
				Log(open ? "the train moves with doors open (" + State + ")." : "the train leaves without the conductor's signal (" + State + ").");
				StopBuzz(train);
				State = Phase.Running;
				if (open)
				{
					// nobody else can shut them: the driver's door buttons are off in this mode (DESIGN §17.44)
					if (SideOpen(train, 0)) VrDoorPanel.Press(train, VrDoorPanel.Action.CloseLeft);
					if (SideOpen(train, 1)) VrDoorPanel.Press(train, VrDoorPanel.Action.CloseRight);
					VrNotice.Show("The doors are open!\nWait for the conductor's two buzzes.");
				}
			}

			switch (State)
			{
				case Phase.Running:
					if (stopped && open && train.Station >= 0)
					{
						// doors open already (OpenBVE opens them at the start station, and on a jump): the conductor takes them
						station = train.Station;
						leftOpen = SideOpen(train, 0);
						rightOpen = SideOpen(train, 1);
						if (AtStop(train, out int here))
						{
							// the platform's side too, if only the other is open
							RouteStation at = Program.CurrentRoute.Stations[here];
							if (at.OpenLeftDoors && !leftOpen) VrDoorPanel.Press(train, VrDoorPanel.Action.OpenLeft);
							if (at.OpenRightDoors && !rightOpen) VrDoorPanel.Press(train, VrDoorPanel.Action.OpenRight);
							leftOpen |= at.OpenLeftDoors;
							rightOpen |= at.OpenRightDoors;
						}
						State = Phase.DoorsOpen;
						openedAt = Program.CurrentRoute.SecondsSinceMidnight;
						TakenOver++;
						Log("doors open at " + Program.CurrentRoute.Stations[station].Name + " already (" + Sides() + "): the conductor has them.");
					}
					else if (stopped && AtStop(train, out int st))
					{
						RouteStation s = Program.CurrentRoute.Stations[st];
						station = st;
						leftOpen = s.OpenLeftDoors;
						rightOpen = s.OpenRightDoors;
						State = Phase.Berthed;
						timer = BerthDelay;
					}
					else if (!stopped)
					{
						offStopLogged = false;
					}
					break;
				case Phase.Berthed:
					if ((timer -= dt) > 0.0) break;
					if (leftOpen) VrDoorPanel.Press(train, VrDoorPanel.Action.OpenLeft);
					if (rightOpen) VrDoorPanel.Press(train, VrDoorPanel.Action.OpenRight);
					Opens++;
					State = Phase.DoorsOpen;
					openedAt = Program.CurrentRoute.SecondsSinceMidnight;
					Log("doors open at " + Program.CurrentRoute.Stations[station].Name + " (" + Sides() + ").");
					break;
				case Phase.DoorsOpen:
					if (Program.CurrentRoute.Stations[station].Type == StationType.Terminal)
					{
						State = Phase.Terminal;
						Log("the end of the line: the doors stay open.");
						break;
					}
					if (!open)
					{
						// the train's doors are shut already (they close by themselves on this train, or never opened)
						State = Phase.Shut;
						timer = SignalAfter;
						break;
					}
					if (Program.CurrentRoute.SecondsSinceMidnight >= CloseAt(train))
					{
						if (leftOpen) VrDoorPanel.Press(train, VrDoorPanel.Action.CloseLeft);
						if (rightOpen) VrDoorPanel.Press(train, VrDoorPanel.Action.CloseRight);
						Closes++;
						State = Phase.Closing;
						Log("time to go: the doors close (" + Sides() + ").");
					}
					break;
				case Phase.Closing:
					if (!open)
					{
						State = Phase.Shut;
						timer = SignalAfter;
					}
					break;
				case Phase.Shut:
					if (open)
					{
						State = Phase.Closing; // reopened (a door held, or the other side still shutting)
						break;
					}
					if ((timer -= dt) > 0.0) break;
					State = Phase.Signalling;
					buzzLeft = Math.Max(1, VrConductor.SignalCount);
					buzzOn = false;
					timer = 0.0;
					Log("doors shut: the conductor gives the ready signal (" + buzzLeft + " long buzzes).");
					break;
				case Phase.Signalling:
					if ((timer -= dt) > 0.0) break;
					if (buzzOn)
					{
						StopBuzz(train);
						buzzLeft--;
						timer = LongGap;
						if (buzzLeft <= 0)
						{
							State = Phase.Waiting;
							presses = 0; // what you buzzed during theirs doesn't count
							sinceRelease = -1.0;
							Log("waiting for the T/O's answer (" + VrConductor.SignalCount + " buzzes on the cab's BUZZER).");
						}
					}
					else
					{
						CarBase cab = train.Cars[train.DriverCar];
						if (VrConductor.BuzzStart != null) conductorSound = Program.Sounds.PlaySound(VrConductor.BuzzStart, 1.0, 1.0, cab.Driver, cab, false);
						buzzOn = true;
						ConductorBuzzes++;
						timer = LongOn;
					}
					break;
				case Phase.Terminal:
					if (!open) State = Phase.Running; // closed by hand (keyboard): free to go
					break;
				case Phase.Clear:
					if (!stopped)
					{
						State = Phase.Running;
						Departures++;
						Log("the train leaves " + (station >= 0 ? Program.CurrentRoute.Stations[station].Name : "the station") + ".");
					}
					else if (open)
					{
						State = Phase.DoorsOpen; // opened again by hand (keyboard)
					}
					break;
			}
		}

		/// <summary>When the doors close: OpenBVE's departure time for the stop (set when the doors opened: the timetable,
		/// at least the stop's dwell), never before MinDwell; one left from an earlier stop (doors taken over at the start)
		/// means the dwell from when they opened.</summary>
		private static double CloseAt(TrainBase train)
		{
			double due = train.StationDepartureTime;
			if (due < openedAt - 1.0) due = openedAt + Math.Max(Program.CurrentRoute.Stations[station].StopTime, 15.0);
			return Math.Max(due, openedAt + MinDwell);
		}

		private static bool Reopened(TrainBase train)
		{
			foreach (CarBase c in train.Cars)
			{
				if (c.Doors != null && Array.Exists(c.Doors, d => d.AnticipatedOpen)) return true;
			}
			return false;
		}

		private static bool SideOpen(TrainBase train, int side)
		{
			foreach (CarBase c in train.Cars)
			{
				if (c.Doors != null && c.Doors.Length > side && (c.Doors[side].AnticipatedOpen || c.Doors[side].State != 0.0)) return true;
			}
			return false;
		}

		/// <summary>You finished a group of `count` buzzes.</summary>
		private static void Answered(int count)
		{
			if (State == Phase.Waiting && count == VrConductor.SignalCount)
			{
				Answers++;
				State = Phase.Clear;
				Log("the T/O answers with " + count + " buzzes: the train may go.");
			}
			else
			{
				Log("you buzz " + count + " time(s)" + (State == Phase.Waiting ? ": not the answer (" + VrConductor.SignalCount + "), the conductor waits." : " (" + State + "): the conductor doesn't take it as an answer."));
			}
		}

		/// <summary>Stopped at a station the train stops at, within the stop's tolerances, with doors to open and not
		/// boarded yet. Off the stop: logged once.</summary>
		private static bool AtStop(TrainBase train, out int st)
		{
			st = train.Station;
			if (st < 0 || st >= Program.CurrentRoute.Stations.Length || train.StationState != TrainStopState.Pending) return false;
			RouteStation s = Program.CurrentRoute.Stations[st];
			if (s == null || s.Dummy || !s.StopsHere(train) || !(s.OpenLeftDoors || s.OpenRightDoors)) return false;
			int k = s.GetStopIndex(train);
			if (k < 0)
			{
				// this track has no stop of this station (HasDoors): say so once
				if (!offStopLogged && train.StationDistanceToStopPoint < NearStop)
				{
					offStopLogged = true;
					Log("stopped at " + s.Name + " on rail " + train.FrontCarTrackIndex + ", which has no stop of this station (Track.RailStop): the doors are the driver's.");
					VrNotice.Show("The route has no stop on this track:\nopen the doors yourself here.", 6.0);
				}
				return false;
			}
			double d = train.StationDistanceToStopPoint, back = s.Stops[k].BackwardTolerance, forward = s.Stops[k].ForwardTolerance;
			if (d < back && -d < forward) return true;
			if (!offStopLogged && Math.Abs(d) < NearStop)
			{
				offStopLogged = true;
				Log(string.Format(CultureInfo.InvariantCulture, "stopped {0:0.0} m {1} the stop at {2}: the conductor won't open the doors; move up to the stop.",
					Math.Abs(d), d > 0 ? "short of" : "past", s.Name));
				VrNotice.Show(string.Format(CultureInfo.InvariantCulture, d > 0 ? "{0:0} m short of the stop: move up,\nthen the conductor opens the doors" : "{0:0} m past the stop:\nthe conductor keeps the doors shut", Math.Max(1.0, Math.Abs(d))), 6.0);
			}
			return false;
		}

		private static void StopBuzz(TrainBase train)
		{
			if (conductorSound != null && conductorSound.IsPlaying())
			{
				Program.Sounds.StopSound(conductorSound);
				CarBase cab = train.Cars[train.DriverCar];
				if (VrConductor.BuzzEnd != null) Program.Sounds.PlaySound(VrConductor.BuzzEnd, 1.0, 1.0, cab.Driver, cab, false);
			}
			conductorSound = null;
			buzzOn = false;
		}

		private static string Sides() => leftOpen && rightOpen ? "both sides" : leftOpen ? "left side" : "right side";

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: AI conductor: " + what);
	}
}
