// OpenBVE VR: pointing at the conductor's indication board (the "zebra board") (step 10b, DESIGN §17.14).
//
// When the train stops at a station, the conductor looks for the black-and-white striped board on the platform wall
// opposite the conductor's window and points at it: that shows the train is berthed right before the doors are opened.
// The route parser notes every board the route places (CurrentRoute.ConductorBoards: CSV/RW free objects whose file is
// a conductorsboard / conductor board / zebra; RouteManager2.ConductorBoard). Here:
//   - point at a board with your index finger out (the hand open, finger off the trigger): when the line from your eye
//     through your fingertip passes within 8 degrees of the board, for a quarter of a second, it counts. A firm click in
//     that hand.
//   - At a stop with a board within 25 m of you, the first time the doors open without the board pointed at, the log
//     says so (nothing is stopped: the doors still open).
// Works in either role (the T/O's cab can be at a board too). Routes without boards: nothing happens.
using System;
using System.Collections.Generic;
using System.Globalization;
using OpenBveApi.Math;
using OpenBveVr;
using RouteManager2;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrZebra
	{
		/// <summary>Boards pointed at, stops where the doors opened first, and whether this stop's board has been.</summary>
		internal static int Acknowledged, Missed;
		internal static bool Seen;
		/// <summary>This stop's board (the nearest within reach when the train stopped), or null.</summary>
		internal static ConductorBoard Expected;

		/// <summary>Self-test: a fake pointing hand (no headset): the eye and the fingertip.</summary>
		internal struct FakePoint
		{
			internal Vector3 Eye, Tip;
		}
		internal static FakePoint? Fake;

		private const double Reach = 25.0, Aim = 8.0 * Math.PI / 180.0, HoldTime = 0.25;
		private static readonly double[] aiming = new double[2];
		private static ConductorBoard lastAcknowledged;
		private static bool atStop, doorsWere;
		private static int stopAt = -1, jumps;

		internal static void Reset()
		{
			Acknowledged = Missed = 0;
			Seen = false;
			Expected = null;
			lastAcknowledged = null;
			atStop = doorsWere = false;
			stopAt = -1;
			aiming[0] = aiming[1] = 0.0;
		}

		/// <summary>The boards the route has.</summary>
		internal static List<ConductorBoard> Boards => Program.CurrentRoute?.ConductorBoards;

		/// <summary>Once a frame. eye: the headset's position in the world.</summary>
		internal static void Update(VrInput input, Vector3 eye, double dt)
		{
			TrainBase train = TrainManager.PlayerTrain;
			List<ConductorBoard> boards = Boards;
			if (train == null || boards == null || boards.Count == 0) return;
			Vector3 from = Fake?.Eye ?? eye;

			// a stop begins: which board is this one's?
			// a stop lasts until the train is really moving again (over 2 km/h, or off the station): a train creeping at
			// about 0.3 km/h (the AI easing up to a red starter) used to start a fresh stop every frame (DESIGN §17.25)
			bool stopped = train.Station >= 0 && Math.Abs(train.CurrentSpeed) < (atStop ? 2.0 : 0.3) / 3.6;
			if (stopped && (!atStop || train.Station != stopAt || train.VrJumps != jumps)) // (or jumped, standing still before and after)
			{
				stopAt = train.Station;
				jumps = train.VrJumps;
				Seen = false;
				Expected = Nearest(boards, from, Reach);
				if (Expected != null)
				{
					Log(string.Format(CultureInfo.InvariantCulture, "stopped with a conductor's board {0:0.0} m away ({1}).", (Expected.Position - from).Norm(), System.IO.Path.GetFileName(Expected.File)));
				}
			}
			else if (!stopped)
			{
				Expected = null; // the last stop's board isn't this one's
			}
			atStop = stopped; // OpenBVE VR
			bool doors = DoorsOpen(train);
			if (atStop && doors && !doorsWere && Expected != null && !Seen)
			{
				Missed++;
				Log("the doors opened before the conductor's board was pointed at.");
			}
			doorsWere = doors;

			// pointing
			for (int h = 0; h < 2; h++)
			{
				Vector3 tip;
				bool pointing;
				if (Fake != null)
				{
					if (h == 0) continue;
					tip = Fake.Value.Tip;
					pointing = true;
				}
				else if (!VrHands.IndexTip(h, out tip, out pointing))
				{
					aiming[h] = 0.0;
					continue;
				}
				ConductorBoard target = pointing ? AimedAt(boards, from, tip) : null;
				if (target == null)
				{
					aiming[h] = 0.0;
					continue;
				}
				aiming[h] += dt;
				// (once a board: one that isn't this stop's own was counted, buzzed and logged at every frame; DESIGN §17.44)
				if (aiming[h] >= HoldTime && (target != lastAcknowledged || target == Expected && !Seen))
				{
					lastAcknowledged = target;
					Acknowledged++;
					if (target == Expected || Expected == null) Seen = true;
					input?.Vibrate(h, 0.9f, 0.04);
					Log(string.Format(CultureInfo.InvariantCulture, "the conductor's board is pointed at ({0} hand, {1:0.0} m away).", h == 0 ? "left" : "right", (target.Position - from).Norm()));
				}
			}
		}

		/// <summary>The board (within reach) that the line from the eye through the fingertip passes nearest, within 8 degrees.</summary>
		internal static ConductorBoard AimedAt(List<ConductorBoard> boards, Vector3 eye, Vector3 tip)
		{
			Vector3 ray = tip - eye;
			if (ray.NormSquared() < 1e-6) return null;
			ray = Vector3.Normalize(ray);
			ConductorBoard best = null;
			double bestAngle = Aim;
			foreach (ConductorBoard b in boards)
			{
				Vector3 to = b.Position - eye;
				double d = to.Norm();
				if (d > Reach || d < 0.05) continue;
				double angle = Math.Acos(Math.Max(-1.0, Math.Min(1.0, Vector3.Dot(ray, to / d))));
				if (angle < bestAngle)
				{
					bestAngle = angle;
					best = b;
				}
			}
			return best;
		}

		private static ConductorBoard Nearest(List<ConductorBoard> boards, Vector3 at, double reach)
		{
			ConductorBoard best = null;
			double bestD = reach;
			foreach (ConductorBoard b in boards)
			{
				double d = (b.Position - at).Norm();
				if (d < bestD)
				{
					bestD = d;
					best = b;
				}
			}
			return best;
		}

		private static bool DoorsOpen(TrainBase train)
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

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: " + what);
	}
}
