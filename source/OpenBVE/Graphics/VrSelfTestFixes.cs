// OpenBVE VR: checks for the bugs that the review and the stress test of 2026-12-23 found (DESIGN §17.44): the ones that need
// no waiting. They run in one go at the end of the self-test and let the game's time go on by themselves.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using LibRender2.Trains;
using OpenBveApi.FunctionScripting;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Runtime;
using OpenBveApi.Trains;
using OpenTK.Audio.OpenAL;
using RouteManager2;
using RouteManager2.Stations;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static partial class VrSelfTest
	{
		private const double AFrame = 1.0 / 72.0;

		private static void FixChecks(TrainBase train)
		{
			StopChecks(train);
			PlaySpaceCheck(train);
			StickChecks(train);
			if (train.AI == null && !VrAiConductor.Active) DriveCheck(train);
			int first = DoorStop(train, 0), second = first < 0 ? -1 : DoorStop(train, first + 1);
			if (second >= 0)
			{
				JumpChecks(train, first, second);
				BoardChecks();
				if (VrConductor.Active) WrongSideChecks(train, first);
				if (VrConductor.Active) BothSidesChecks(train, first);
				if (VrAiConductor.Active) PullAwayChecks(train, first, second);
				if (!VrConductor.Active) MonitorRailChecks(train, first);
			}
			else Skip("jumps between stations (the route has no two with doors to open)");
			PointsChecks(train);
			LampChecks(train);
			KeyStaysCheck(train);
			HandleStaysCheck(train);
			ShorterTrainCheck(train);
			SlideCheck();
			SkyCheck(train);
			RainCheck(train);
			string noMemory = VrGuard.Words(new Exception("x", new OutOfMemoryException()));
			Check(VrGuard.Armed && noMemory.Contains("enough memory") && noMemory.Length < 250, "a crash in a driver or memory running out would be said on the start menu: \"" + noMemory + "\".");
			PaChecks(train);
			DesktopPauseChecks();
			NotesCheck();
			ScreenPageCheck(train);
			OtherTrainCheck(train);
			SortCheck();
			OnceChecks(train);
		}

		/// <summary>What only has a see-through picture is drawn once, among the solid parts (VrSoftMap): the train looks as it did,
		/// from inside and outside.</summary>
		private static void OnceChecks(TrainBase train)
		{
			if (!VrRenderer.DrawOnce || VrFlatCab.Flat) { Skip("parts drawn once instead of twice"); return; }
			int ci = train.DriverCar;
			CarBase car = train.Cars[ci];
			double floor = VrWalk.KnownFloor(train, ci), side = 0.5 * (car.Width > 0.5 ? car.Width : 2.7);
			VrWalk.Map map = VrWalk.Wait(train, ci);
			double middle = 0.5 * (map.FrontEnd - map.BackEnd), back = train.CurrentDirection == OpenBveApi.Routes.TrackDirection.Reverse ? 1.0 : -1.0;
			var views = new[]
			{
				new { Name = "once-inside", At = new Vector3(0.0, floor + 1.6, middle), Look = new Vector3(0.0, -0.05, back) },
				new { Name = "once-across", At = new Vector3(-0.6, floor + 1.6, middle), Look = new Vector3(1.0, -0.1, 0.4) },
				new { Name = "once-head-out", At = new Vector3(-side - 0.25, floor + 1.6, 0.8 * map.FrontEnd), Look = new Vector3(0.08, -0.04, back) },
				new { Name = "once-beside", At = new Vector3(side + 5.0, floor + 1.4, middle), Look = new Vector3(-1.0, -0.05, 0.3) },
				new { Name = "once-far", At = new Vector3(side + 6.0, floor + 2.0, map.FrontEnd + 4.0), Look = new Vector3(-0.35, -0.05, back) }
			};
			foreach (var v in views)
			{
				var (reach, near, headOut) = (CarBase.VrCarReach, CarBase.VrNearCar, CarBase.VrHeadOut);
				byte[] once, twice;
				try
				{
					CarBase.VrCarReach = int.MaxValue;
					CarBase.VrNearCar = ci;
					CarBase.VrHeadOut = Math.Abs(v.At.X) > side;
					once = View(train, ci, v.At, v.Look, v.Name);
					Program.Renderer.VrTwice = true;
					twice = View(train, ci, v.At, v.Look, v.Name + "-twice");
				}
				finally
				{
					Program.Renderer.VrTwice = false;
					(CarBase.VrCarReach, CarBase.VrNearCar, CarBase.VrHeadOut) = (reach, near, headOut);
				}
				double off = Differs(once, twice, 48);
				Check(off < 0.01, "parts drawn once instead of twice show the same picture (" + v.Name + ": " + (100.0 * off).ToString("0.00", Inv) + " % of it differs).");
			}
		}

		/// <summary>The headset puts only what's in view in its drawing order: that has to be the order all of it is drawn in.</summary>
		private static void SortCheck()
		{
			var visible = Program.Renderer.VisibleObjects;
			List<LibRender2.Objects.FaceState> all = visible.GetSortedPolygons(), some = visible.AlphaFaces.Where((f, i) => i % 3 != 1).ToList();
			HashSet<LibRender2.Objects.FaceState> its = new HashSet<LibRender2.Objects.FaceState>(some);
			Check(visible.GetSortedPolygons(some).SequenceEqual(all.Where(its.Contains)), "the see-through parts in view are drawn in the order they'd have among all of them (" + some.Count + " of " + all.Count + ").");
		}

		/// <summary>The next station, from this one on, where the train stops on the main track and opens its doors.</summary>
		private static int DoorStop(TrainBase train, int from)
		{
			for (int i = from; i < Program.CurrentRoute.Stations.Length; i++)
			{
				RouteStation s = Program.CurrentRoute.Stations[i];
				if (!s.Dummy && s.StopsHere(train) && (s.OpenLeftDoors || s.OpenRightDoors) && s.GetStopIndex(train, 0) >= 0 && s.Type == StationType.Normal) return i;
			}
			return -1;
		}

		/// <summary>This much of the game's time goes by for the doors, the door panels and the conductors.</summary>
		private static void Pass(TrainBase train, double seconds)
		{
			for (double s = 0.0; s < seconds; s += 0.05)
			{
				Program.CurrentRoute.SecondsSinceMidnight += 0.05;
				train.UpdateDoors(0.05);
				VrDoorPanel.Update(train, 0.05);
				VrConductor.Update(train, null, 1.0, true, 0.05);
				VrAiConductor.Update(train, 0.05);
			}
		}

		private static void Speed(TrainBase train, double speed)
		{
			train.CurrentSpeed = speed;
			foreach (CarBase c in train.Cars) c.CurrentSpeed = speed;
		}

		/// <summary>For a check on the desktop: the view follows the headset's rules (VrRenderer.HeadTracked).</summary>
		internal static bool AsInHeadset;

		/// <summary>The train put at a station's stop, on the main track, its doors shut or as a jump has them.</summary>
		private static void PutAt(TrainBase train, int station, bool shut)
		{
			Speed(train, 0.0);
			train.Jump(station, 0);
			train.StationDistanceToStopPoint = 0.0; // (as the train's own next step has it)
			if (shut)
			{
				train.CloseDoors(true, true);
				foreach (CarBase c in train.Cars) foreach (Door d in c.Doors) d.State = 0.0;
			}
			// the cab and the view come along, as in the frame after a jump (keyholes are where the cab's parts are), and the
			// cars lie as the track does here (measured in a car that still leaned the last place's way, a hand was 22 cm off)
			foreach (CarBase c in train.Cars) c.UpdateTopplingCantAndSpring(0.0);
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			train.Cars[train.CameraCar].UpdateCamera();
			World.UpdateAbsoluteCamera(0.0);
		}

		private static VrDoorPanel.Action Opening(int side) => side == 0 ? VrDoorPanel.Action.OpenLeft : VrDoorPanel.Action.OpenRight;
		private static VrDoorPanel.Action Shutting(int side) => side == 0 ? VrDoorPanel.Action.CloseLeft : VrDoorPanel.Action.CloseRight;

		// ---- the route ----

		/// <summary>A station with a stop on each of two tracks: the train's own track's, whichever comes first; and on a track
		/// with none the game still knows where the station is (it stopped with an error over a punch box's points).</summary>
		private static void StopChecks(TrainBase train)
		{
			StationStop On(int rail, double at) => new StationStop { RailIndex = rail, TrackPosition = at, ForwardTolerance = 5.0, BackwardTolerance = 5.0 };
			string wrong = "";
			foreach (StationStop[] stops in new[] { new[] { On(0, 100.0), On(1, 110.0) }, new[] { On(1, 110.0), On(0, 100.0) } })
			{
				RouteStation s = new RouteStation { Stops = stops };
				for (int rail = 0; rail < 2; rail++)
				{
					int i = s.GetStopIndex(train, rail);
					if (i < 0 || stops[i].RailIndex != rail) wrong += " rail " + rail + ": stop " + i + ";";
				}
				if (s.GetStopIndex(train, 2) != -1) wrong += " a stop on a track without one;";
			}
			double at0 = double.NaN;
			// (this length of train's, not the last one in the file)
			StationStop mine = On(99, 120.0), others = On(99, 40.0);
			mine.Cars = train.NumberOfCars;
			others.Cars = train.NumberOfCars + 2;
			try { at0 = new RouteStation { Stops = new[] { mine, others } }.GetStopPosition(train); }
			catch (Exception ex) { wrong += " " + ex.GetType().Name + " on a track without a stop;"; }
			Check(wrong.Length == 0 && at0 == 120.0, "a station with stops on two tracks gives each track its own" + wrong + ", and one with none on yours is still " + at0.ToString("0", Inv) + " m along.");
		}

		/// <summary>After a jump every wheel is on the main track, and what the last station left waiting is over: a CLOSE whose
		/// chime was still going doesn't shut the doors here, and a door held partly shut opens again.</summary>
		private static void JumpChecks(TrainBase train, int first, int second)
		{
			int from = train.FrontCarTrackIndex;
			PutAt(train, first, false);
			int astray = 0;
			foreach (CarBase c in train.Cars)
			{
				foreach (int rail in new[] { c.FrontAxle.Follower.TrackIndex, c.RearAxle.Follower.TrackIndex, c.FrontBogie.FrontAxle.Follower.TrackIndex, c.RearBogie.RearAxle.Follower.TrackIndex, c.BeaconReceiver.TrackIndex })
				{
					if (rail != 0) astray++;
				}
			}
			Check(astray == 0 && train.StationState == TrainStopState.Pending && train.Station == first,
				"jumped from rail " + from + " to " + Program.CurrentRoute.Stations[first].Name + ": every wheel is on the main track (" + astray + " not), the station counts (" + train.StationState + ").");
			if (VrAiConductor.Active || !VrDoorPanel.Configured) return; // (its own doors: stage 177)
			Pass(train, 5.0);
			int side = DoorsOpen(train, 0) ? 0 : 1;
			VrDoorPanel.Press(train, Shutting(side));
			bool waiting = VrDoorPanel.Closing(side);
			PutAt(train, second, false);
			Pass(train, 25.0);
			RouteStation there = Program.CurrentRoute.Stations[second];
			Check((!there.OpenLeftDoors || DoorsOpen(train, 0)) && (!there.OpenRightDoors || DoorsOpen(train, 1)),
				"a CLOSE pressed just before a jump " + (waiting ? "(its chime still going) " : "") + "leaves the doors at the next station open.");
			side = there.OpenLeftDoors ? 0 : 1;
			VrDoorPanel.Press(train, Shutting(side));
			PutAt(train, second, false);
			Pass(train, 25.0);
			Check(DoorsOpen(train, side), "and so does one pressed just before a jump back to the same station.");
			VrDoorPanel.Press(train, side == 0 ? VrDoorPanel.Action.PartialLeft : VrDoorPanel.Action.PartialRight);
			Pass(train, 1.0);
			int partly = train.Cars.Count(c => c.VrLeaf[side] >= 0.0);
			if (partly == 0) return; // (a train whose doors' leaves can't be told apart)
			PutAt(train, first, false);
			Check(train.Station == first, "jumped back to " + Program.CurrentRoute.Stations[first].Name + ", the train is at that station (" + train.Station + "), however close the next one is.");
			Pass(train, 12.0);
			int still = train.Cars.Count(c => c.VrLeaf[0] >= 0.0 || c.VrLeaf[1] >= 0.0);
			Check(still == 0, "doors partly shut in " + partly + " car(s) before a jump are whole again after it (" + still + " still held).");
		}

		/// <summary>Points set to the branch: a jump past them has the whole train on the main track, the camera's own follower too (left
		/// on the branch, it missed every change of sky, light and fog from there on). And jumped to where it stands across them,
		/// the points lie the way it stands: its last cars ran off along the branch when it left.</summary>
		private static void PointsChecks(TrainBase train)
		{
			var switches = Program.CurrentRoute.Switches;
			if (switches == null || switches.Count == 0) { Skip("jumps past points (the route has none)"); return; }
			double length = train.Cars.Sum(c => c.Length);
			// facing points of the main track, a station to jump to before them and one past them
			RouteManager2.Tracks.Switch points = switches.Values.Where(p => p.ToeRail == 0 && p.AvailableTracks.Any(r => r != 0)).OrderBy(p => p.TrackPosition).FirstOrDefault();
			if (points == null) { Skip("jumps past points (none of the main track's)"); return; }
			RouteStation[] stations = Program.CurrentRoute.Stations;
			double At(int i) { int n = stations[i].GetStopIndex(train, 0); return n < 0 ? double.NaN : stations[i].Stops[n].TrackPosition; }
			int[] all = Enumerable.Range(0, stations.Length).Where(i => !double.IsNaN(At(i)) && stations[i].Stops[stations[i].GetStopIndex(train, 0)].RailIndex == 0).ToArray();
			int before = Array.FindLast(all, i => At(i) < points.TrackPosition - 5.0), past = Array.Find(all, i => At(i) > points.TrackPosition + length + 5.0);
			if (all.Length < 2 || At(before) >= points.TrackPosition || At(past) <= points.TrackPosition + length) { Skip("jumps past points (no station on each side of any)"); return; }
			int branch = points.AvailableTracks.First(r => r != 0);
			void Set(int rail) { for (int i = 0; i < points.AvailableTracks.Length && points.CurrentlySetTrack != rail; i++) points.Toggle(); }
			int Off() => train.Cars.Sum(c => (c.FrontAxle.Follower.TrackIndex == 0 ? 0 : 1) + (c.RearAxle.Follower.TrackIndex == 0 ? 0 : 1));
			PutAt(train, before, true);
			Set(branch);
			PutAt(train, past, true);
			int camera = Program.Renderer.CameraTrackFollower.TrackIndex, astray = Off();
			Check(camera == 0 && astray == 0 && points.CurrentlySetTrack == branch, "jumped from " + stations[before].Name + " past points " + points.Name + ", set to rail " + branch + ", to " + stations[past].Name +
				": the camera is on rail " + camera + ", " + astray + " wheel(s) astray, the points as they were.");
			// across the points: this station's stop put 60 m past them for a moment
			StationStop[] keep = stations[past].Stops;
			try
			{
				stations[past].Stops = keep.Select(s => { if (s.RailIndex == 0) s.TrackPosition = points.TrackPosition + 60.0; return s; }).ToArray();
				PutAt(train, before, true);
				Set(branch);
				PutAt(train, past, true);
				int set = points.CurrentlySetTrack, wrong = Off();
				for (double m = 0.0; m < length; m += 2.0) MoveTrain(train, 2.0);
				Check(set == 0 && wrong == 0 && Off() == 0, "jumped to where it stands across points set to rail " + branch + ", they lie for the main track (" + set + "), and all of the train follows its front along it (" + wrong + ", " + Off() + " wheel(s) astray).");
			}
			finally
			{
				stations[past].Stops = keep;
				Set(0);
				PutAt(train, before, true);
			}
		}

		/// <summary>A station with a stop on another track too has platform monitors at both, each on its own track.</summary>
		private static void MonitorRailChecks(TrainBase train, int station)
		{
			RouteStation s = Program.CurrentRoute.Stations[station];
			int other = Program.CurrentRoute.Tracks.Keys.Where(k => k > 0).DefaultIfEmpty(0).First();
			if (other == 0 || VrRouteFile.MonitorsOff(station) || VrPlatformMonitor.At(station).Count == 0) { Skip("platform monitors on a second track (the route has one track, or the station none)"); return; }
			StationStop[] keep = s.Stops;
			int sides = VrPlatformMonitor.At(station).Count;
			try
			{
				StationStop second = keep[s.GetStopIndex(train, 0)];
				second.RailIndex = other;
				s.Stops = keep.Concat(new[] { second }).ToArray();
				VrPlatformMonitor.Build(train);
				var here = VrPlatformMonitor.Monitors.FindAll(m => m.Station == station);
				int own = here.Count(m => m.Rail == 0), theirs = here.Count(m => m.Rail == other);
				double apart = own > 0 && theirs > 0 ? (here.First(m => m.Rail == 0).Position - here.First(m => m.Rail == other).Position).Norm() : 0.0;
				Check(own == sides && theirs == sides && apart > 1.0 && VrPlatformMonitor.At(station).TrueForAll(m => m.Rail == 0), "a second stop at " + s.Name + " on rail " + other + " gets platform monitors of its own (" + own + " and " + theirs + ", " + apart.ToString("0.0", Inv) + " m apart).");
			}
			finally
			{
				s.Stops = keep;
				VrPlatformMonitor.Build(train);
			}
		}

		/// <summary>Two conductor's boards: pointing at the one that isn't this stop's counts once (it buzzed and was logged every
		/// frame), and this stop's own still counts after it.</summary>
		private static void BoardChecks()
		{
			List<ConductorBoard> keep = Program.CurrentRoute.ConductorBoards;
			Vector3 eye = Program.Renderer.Camera.AbsolutePosition;
			ConductorBoard own = new ConductorBoard { Position = eye + new Vector3(4.0, 0.0, 0.0), File = "own" }, other = new ConductorBoard { Position = eye + new Vector3(0.0, 0.0, 9.0), File = "other" };
			try
			{
				Program.CurrentRoute.ConductorBoards = new List<ConductorBoard> { other, own };
				VrZebra.Reset();
				void Point(ConductorBoard b)
				{
					VrZebra.Fake = new VrZebra.FakePoint { Eye = eye, Tip = eye + Vector3.Normalize(b.Position - eye) * 0.6 };
					for (int i = 0; i < 60; i++) VrZebra.Update(null, eye, AFrame);
				}
				Point(other);
				int one = VrZebra.Acknowledged;
				bool early = VrZebra.Seen;
				Point(own);
				Check(one == 1 && !early && VrZebra.Acknowledged == 2 && VrZebra.Seen, "another stop's board pointed at counts once (" + one + ") and isn't this stop's; this stop's own then is (" + VrZebra.Acknowledged + ").");
				TrainManager.PlayerTrain.VrJumps++; // jumped back to the same station: a new stop
				VrZebra.Fake = new VrZebra.FakePoint { Eye = eye, Tip = eye + new Vector3(0.0, 0.6, 0.0) };
				VrZebra.Update(null, eye, AFrame);
				bool again = !VrZebra.Seen && VrZebra.Expected == own;
				TrainManager.PlayerTrain.VrJumps--;
				Check(again, "after a jump back to the same station its board is to be pointed at again.");
			}
			finally
			{
				Program.CurrentRoute.ConductorBoards = keep;
				VrZebra.Fake = null;
				VrZebra.Reset();
			}
		}

		/// <summary>Rain that a route hangs across the track isn't in the car: a made-up sheet right through it, looked at from the
		/// inside and from beside the car, with the cut and without it.</summary>
		private static void RainCheck(TrainBase train)
		{
			int ci = train.DriverCar;
			CarBase car = train.Cars[ci];
			double floor = VrWalk.KnownFloor(train, ci), side = 0.5 * (car.Width > 0.5 ? car.Width : 2.7) + 2.0;
			Vector3 origin = VrWalk.FromCar(car, Vector3.Zero);
			Vertex Corner(double x, double y) => new Vertex(VrWalk.FromCar(car, new Vector3(x, floor + y, -1.5)) - origin);
			StaticObject sheet = new StaticObject(Program.CurrentHost) { Dynamic = true };
			sheet.Mesh.Vertices = new VertexTemplate[] { Corner(-5.0, -1.0), Corner(5.0, -1.0), Corner(5.0, 5.0), Corner(-5.0, 5.0) };
			sheet.Mesh.Faces = new[] { new MeshFace(new[] { 0, 1, 2, 3 }) };
			sheet.Mesh.Faces[0].Flags |= FaceFlags.Face2Mask;
			sheet.Mesh.Materials = new[]
			{
				new MeshMaterial { Color = new OpenBveApi.Colors.Color32(255, 0, 255, 200), EmissiveColor = new OpenBveApi.Colors.Color32(255, 0, 255, 255), Flags = MaterialFlags.Emissive }
			};
			for (int i = 0; i < 4; i++) sheet.Mesh.Faces[0].Vertices[i].Normal = new Vector3(0.0, 1.0, 0.0);
			LibRender2.VAOExtensions.CreateOrUpdateVAO(sheet.Mesh, true, Program.Renderer.DefaultShader.VertexLayout, Program.Renderer);
			ObjectState state = new ObjectState(sheet) { Translation = Matrix4D.CreateTranslation(origin.X, origin.Y, -origin.Z) };
			bool was = VrCarCut.On;
			int wide = Program.Renderer.Screen.Width;
			// (from inside only the middle of the picture, down the car: at its sides the sheet shows through windows and open doors)
			int Seen(bool cut, double x, string name)
			{
				VrCarCut.On = cut;
				byte[] p = View(train, ci, new Vector3(x, floor + 1.55, 1.5), new Vector3(0.0, 0.0, -1.0), name);
				bool inside = Math.Abs(x) < 1.0;
				int n = 0;
				for (int i = 0; i + 3 < p.Length; i += 4)
				{
					int column = i / 4 % wide;
					if (inside && (column < 0.35 * wide || column > 0.65 * wide)) continue;
					if (p[i] > 130 && p[i + 1] < 100 && p[i + 2] > 130) n++;
				}
				return n;
			}
			try
			{
				VrCarCut.TestAdd(state);
				Program.Renderer.VisibleObjects.ShowObject(state, ObjectType.Dynamic);
				int before = Seen(false, 0.25, "rain-before"), now = Seen(true, 0.25, "rain-inside"), reaching = VrCarCut.Reaching;
				int outBefore = Seen(false, side, "rain-beside-before"), outNow = Seen(true, side, "rain-beside");
				Check(before > 20000 && now < before / 20 && reaching > 0 && outNow >= 0.8 * outBefore,
					"it doesn't rain inside the car: of a sheet hung through it " + now + " pixels show down the car (" + before + " without the cut), and " + outNow + " of " + outBefore + " from beside the car.");
			}
			finally
			{
				Program.Renderer.VisibleObjects.HideObject(state);
				VrCarCut.On = was;
				VrCarCut.TestAdd(null);
			}
		}

		/// <summary>The sky after a jump is that of the place at once; on the way it fades as always.</summary>
		private static void SkyCheck(TrainBase train)
		{
			var now = Program.CurrentRoute.CurrentBackground;
			var to = Program.CurrentRoute.TargetBackground;
			var other = new OpenBveApi.Routes.StaticBackground(null, 6, false);
			try
			{
				Program.CurrentRoute.TargetBackground = null;
				for (int i = 0; i < 6; i++) VrRenderer.SettleSky(train);
				Program.CurrentRoute.TargetBackground = other;
				VrRenderer.SettleSky(train);
				bool fades = Program.CurrentRoute.TargetBackground == other && Program.CurrentRoute.CurrentBackground == now;
				train.VrJumps++;
				VrRenderer.SettleSky(train);
				train.VrJumps--;
				Check(fades && Program.CurrentRoute.CurrentBackground == other && Program.CurrentRoute.TargetBackground == null,
					"after a jump the sky is the new place's at once" + (fades ? "" : " (but it no longer fades on the way)") + ".");
			}
			finally
			{
				Program.CurrentRoute.CurrentBackground = now;
				Program.CurrentRoute.TargetBackground = to;
			}
		}

		// ---- the conductors ----

		/// <summary>You're the conductor and open the side away from the platform: the T/O doesn't go off by itself after it, but
		/// does on your signal (OpenBVE's driver waited there for ever).</summary>
		private static void WrongSideChecks(TrainBase train, int station)
		{
			RouteStation s = Program.CurrentRoute.Stations[station];
			if (s.OpenLeftDoors && s.OpenRightDoors) return;
			int wrong = s.OpenLeftDoors ? 1 : 0, before = VrConductor.WrongSides;
			PutAt(train, station, true);
			Pass(train, 1.0);
			VrDoorPanel.Press(train, Opening(wrong), VrConductor.Car);
			Pass(train, 4.0);
			bool opened = VrConductor.State == VrConductor.Phase.DoorsOpen;
			VrDoorPanel.Press(train, Shutting(wrong), VrConductor.Car);
			Pass(train, 25.0 + VrConductor.AutoGo);
			bool waits = VrConductor.State == VrConductor.Phase.Ready && VrConductor.HoldsTrain(train);
			for (int i = 0; i < VrConductor.SignalCount; i++)
			{
				VrConductor.Buzzer(train, true);
				Pass(train, 0.2);
				VrConductor.Buzzer(train, false);
				Pass(train, 0.2);
			}
			Pass(train, 6.0);
			Check(opened && waits && VrConductor.State == VrConductor.Phase.Clear && VrConductor.WrongSides == before + 1 && train.StationState == TrainStopState.Completed,
				"the side away from the platform opened and shut: the T/O waits for you (" + waits + "), and goes on your signal (" + VrConductor.State + ", " + train.StationState + ").");
		}

		/// <summary>Platforms on both sides, opened one after the other with the key carried across: you're told to open the other side
		/// too, the T/O waits for it, then goes by itself; and nothing of it is held against you.</summary>
		private static void BothSidesChecks(TrainBase train, int station)
		{
			RouteStation s = Program.CurrentRoute.Stations[station];
			bool left = s.OpenLeftDoors, right = s.OpenRightDoors;
			int before = VrConductor.WrongSides;
			try
			{
				s.OpenLeftDoors = s.OpenRightDoors = true;
				PutAt(train, station, true);
				Pass(train, 1.0);
				void Side(int side)
				{
					VrDoorPanel.Press(train, Opening(side), VrConductor.Car);
					Pass(train, 4.0);
					VrDoorPanel.Press(train, Shutting(side), VrConductor.Car);
					for (double w = 0.0; w < 30.0 && VrConductor.State == VrConductor.Phase.DoorsOpen; w += 0.5) Pass(train, 0.5);
				}
				Side(0);
				bool told = VrNotice.Last != null && VrNotice.Last.Contains("both sides");
				Pass(train, VrConductor.AutoGo + 5.0);
				bool waits = VrConductor.State == VrConductor.Phase.Ready && VrConductor.HoldsTrain(train);
				Side(1);
				Pass(train, VrConductor.AutoGo + 2.0);
				Check(told && waits && VrConductor.State == VrConductor.Phase.Clear && VrConductor.WrongSides == before,
					"platforms on both sides: with one side served you're told of the other (" + told + ") and the T/O waits (" + waits + "); with both served it goes by itself (" + VrConductor.State + "), none of it a wrong side (" + (VrConductor.WrongSides - before) + ").");
			}
			finally
			{
				s.OpenLeftDoors = left;
				s.OpenRightDoors = right;
			}
		}

		/// <summary>You drive and the conductor is the game's: what it does when you go too early, stop short, or stand where the
		/// route has no stop.</summary>
		private static void PullAwayChecks(TrainBase train, int first, int second)
		{
			// off with the doors open: it shuts them, and says so
			PutAt(train, first, false);
			Pass(train, 3.0);
			int before = VrAiConductor.Violations;
			bool had = VrAiConductor.State == VrAiConductor.Phase.DoorsOpen;
			Speed(train, 2.0);
			VrAiConductor.Update(train, 0.05);
			bool told = VrNotice.Last != null && VrNotice.Last.Contains("doors are open");
			Pass(train, 25.0);
			Check(had && VrAiConductor.Violations == before + 1 && told && !DoorsOpen(train, 0) && !DoorsOpen(train, 1),
				"pulling away with the doors open is held against you once, you're told, and the conductor shuts them (" + (VrAiConductor.Violations - before) + ", told: " + told + ").");
			// moving up a little before it has opened them isn't
			PutAt(train, second, true);
			Pass(train, 0.2);
			bool berthed = VrAiConductor.State == VrAiConductor.Phase.Berthed;
			Speed(train, 1.0);
			VrAiConductor.Update(train, 0.05);
			Check(berthed && VrAiConductor.Violations == before + 1, "moving up before the conductor has opened the doors isn't leaving (" + VrAiConductor.State + ").");
			// short of the stop
			Speed(train, 0.0);
			RouteStation s = Program.CurrentRoute.Stations[second];
			int stop = s.GetStopIndex(train), opens = VrAiConductor.Opens;
			train.StationDistanceToStopPoint = s.Stops[stop].BackwardTolerance + 2.0;
			Pass(train, 4.0);
			Check(VrAiConductor.Opens == opens && VrNotice.Last != null && VrNotice.Last.Contains("short of the stop"), "stopped short, the conductor keeps the doors shut and tells you to move up.");
			// on a track where the route has no stop of this station, the doors are yours
			StationStop[] stops = s.Stops;
			try
			{
				bool theirs = VrAiConductor.BlocksDriverDoors("the self-test");
				s.Stops = stops.Select(x => { x.RailIndex = 99; return x; }).ToArray();
				// (held at a red signal on the way in, nothing is said about it yet)
				double at = train.StationDistanceToStopPoint;
				VrNotice.Show("nothing yet", 1.0);
				train.StationDistanceToStopPoint = 150.0;
				Pass(train, 2.0);
				bool quiet = VrNotice.Last == "nothing yet";
				train.StationDistanceToStopPoint = at;
				bool yours = !VrAiConductor.BlocksDriverDoors("the self-test");
				Check(theirs && yours && quiet, "the doors are the conductor's (" + theirs + "), but yours on a track where the route has no stop (" + yours + "), and 150 m before it that isn't talked about (" + quiet + ").");
				train.StationDistanceToStopPoint = -150.0;
				yours = !VrAiConductor.BlocksDriverDoors("the self-test");
				Check(yours, "and so they are at a platform 150 m further along than the main track's.");
				train.StationDistanceToStopPoint = at;
			}
			finally
			{
				s.Stops = stops;
			}
			// ten minutes late, the doors open, and jumped back to this same station: a stop like any other
			PutAt(train, second, false);
			double clock = Program.CurrentRoute.SecondsSinceMidnight;
			Program.CurrentRoute.SecondsSinceMidnight += 600.0;
			Pass(train, 3.0);
			bool late = VrAiConductor.State == VrAiConductor.Phase.DoorsOpen;
			PutAt(train, second, false);
			Program.CurrentRoute.SecondsSinceMidnight = clock; // (a jump sets it to the station's time, if the route gives one)
			double dwell = Math.Max(s.StopTime, 15.0);
			train.StationDepartureTime = Program.CurrentRoute.SecondsSinceMidnight + dwell; // (the train's own next step sets it)
			Pass(train, 2.0);
			bool open = VrAiConductor.State == VrAiConductor.Phase.DoorsOpen;
			Pass(train, dwell + 25.0);
			Check(late && open && !DoorsOpen(train, 0) && !DoorsOpen(train, 1), "ten minutes late and jumped back to the same station, the conductor shuts the doors after the usual " + dwell.ToString("0", Inv) + " s (" + VrAiConductor.State + ").");
		}

		// ---- the cab ----

		/// <summary>A place in the room is the same place in the cab: right is right, up is up, ahead is ahead.</summary>
		private static void PlaySpaceCheck(TrainBase train)
		{
			var cam = Program.Renderer.Camera;
			double scale = VrRenderer.PlayerScale, yawWas = cam.Alignment.Yaw;
			CarBase car = train.Cars[train.CameraCar];
			cam.Alignment.Yaw = 0.4; // turned a little, as after a snap turn
			AsInHeadset = true; // (the desktop's view also looks ahead along the track, and down a grade)
			car.UpdateCamera();
			World.UpdateAbsoluteCamera(0.0);
			VrRenderer.TestView(0.0, 0.0, 0.0, 0.0, 1.0);
			Vector3 at = VrWalk.ToCar(car, VrRenderer.FromPlay(new Vector3(0.3, 0.2, -0.5))) - VrWalk.ToCar(car, cam.AbsolutePosition);
			double yaw = cam.Alignment.Yaw, c = Math.Cos(yaw), s = Math.Sin(yaw);
			Vector3 want = new Vector3(0.3 * c + 0.5 * s, 0.2, 0.5 * c - 0.3 * s);
			Vector3 back = VrRenderer.ToPlay(VrRenderer.FromPlay(new Vector3(0.3, 0.2, -0.5))) - new Vector3(0.3, 0.2, -0.5);
			VrRenderer.TestView(0.0, 0.0, 0.0, 0.0, scale);
			cam.Alignment.Yaw = yawWas;
			AsInHeadset = false;
			World.UpdateAbsoluteCamera(0.0);
			Check((at - want).Norm() < 0.03 && back.Norm() < 1e-5, string.Format(Inv, "a hand 30 cm to the right, 20 cm up and 50 cm ahead of you is there in the cab, turned as you are ({0:0.00}, {1:0.00}, {2:0.00}; {3:0} mm off).",
				at.X, at.Y, at.Z, 1000.0 * (at - want).Norm()));
		}

		/// <summary>Wherever in a car you are, on a seat or against a door even, no way you push the stick takes you out through
		/// its side.</summary>
		private static void StickChecks(TrainBase train)
		{
			int walks = 0, cars = 0;
			string outside = "";
			for (int c = 0; c < train.Cars.Length && cars < 3; c++)
			{
				if (VrWalk.Truck(train, c)) continue;
				cars++;
				int n = VrWalk.StaysIn(train, c, 2.5, 0.02, out string where);
				walks += n;
				if (where.Length > 0) outside += " car " + (c + 1) + ": " + where + ";";
			}
			Check(outside.Length == 0 && walks > 1000, "pushing the stick any way from anywhere in a car never takes you out through its side (" + walks + " walks)" + outside + ".");
		}

		/// <summary>Made-up hands drive the train: brakes off, power on, and the brakes again.</summary>
		private static void DriveCheck(TrainBase train)
		{
			if (!VrCabHandle.CanDrive(train)) { Skip("driving by hand (no handles in this cab)"); return; }
			// (its last cars hang before the start of the track, and hold it: the R211A's 186 m on the Franklin shuttle)
			if (train.FrontCarTrackPosition - train.Cars.Sum(c => c.Length) < Program.CurrentRoute.Tracks[0].Elements[0].StartingTrackPosition - 1.0) { Skip("driving by hand (the train is longer than the way here from the route's start)"); return; }
			Speed(train, 0.0);
			train.CloseDoors(true, true);
			VrKey.Fake = null;
			double left = 0.0;
			CarBase cab = train.Cars[train.DriverCar];
			void Go(double dt)
			{
				Program.CurrentRoute.SecondsSinceMidnight += dt;
				Program.TrainManager.UpdateTrains(dt);
				VrDoorPanel.Update(train, dt);
				if ((left += dt) >= 1.0) { left = 0.0; Program.CurrentRoute.UpdateAllSections(); }
				train.Cars[train.CameraCar].UpdateCamera(); // you ride along
				World.UpdateAbsoluteCamera(0.0);
				cab.UpdateObjects(dt, true, true);
			}
			for (int i = 0; i < 160; i++) Go(0.05); // the doors shut
			double fastest = VrCabHandle.DriveTest(Go, out double last, out double after, out string how);
			Check(fastest > 1.0 && last < 0.1, string.Format(Inv, "made-up hands drive it: {0}. {1:0.0} km/h at the most, {2:0.0} km/h {3:0} s after braking.", how, fastest * 3.6, last * 3.6, after));
			RadioRides(train);
		}

		/// <summary>A door panel's lamps are lit by its own keyhole's key, and dark without.</summary>
		private static void LampChecks(TrainBase train)
		{
			if (!VrKey.InUse || !VrCabKit.Lamps.Exists(l => l.Lock >= 0)) return;
			Speed(train, 0.0); // ("door enable" is dark on the move)
			foreach (CarBase c in train.Cars) foreach (Door d in c.Doors) { d.AnticipatedOpen = true; d.State = 1.0; }
			int lit = 0, wrong = 0;
			for (int i = 0; i <= VrKey.LockCount; i++)
			{
				VrKey.TestPut(i < VrKey.LockCount ? i : -1);
				VrCabButtons.Update(null, true, 0.0);
				foreach (VrCabKit.LampDef l in VrCabKit.Lamps)
				{
					if (l.Lock < 0 || VrVariables.State[l.Control] == 0.0) continue;
					if (l.Lock == i) lit++; else wrong++;
				}
			}
			train.CloseDoors(true, true);
			Check(lit > 0 && wrong == 0, "with the doors open, a panel's lamps are lit with the key in it (" + lit + ") and dark without (" + wrong + " lit).");
		}

		/// <summary>A hand still turning the key as the game pauses lets go of it, and the key stays at the position it was at.</summary>
		private static void KeyStaysCheck(TrainBase train)
		{
			if (!VrKey.InUse || !VrKey.Keyhole(train, 0, out Vector3 hole, out Vector3 inward, out Vector3 up)) return;
			var cam = Program.Renderer.Camera;
			void Frame() => VrKey.Update(null, null, cam.AbsolutePosition, cam.AbsoluteSide, -cam.AbsoluteDirection, cam.AbsoluteUp, 1.0, AFrame);
			VrCabControls.HandsOff(train);
			VrKey.TestPut(0);
			HandOnLock(hole, inward, up, VrKey.OnTurn, 0.0, 0.0);
			Frame();
			HandOnLock(hole, inward, up, VrKey.OnTurn, 0.0, 1.0);
			string busy = VrCabHandle.Holds(1) ? "a cab handle" : VrGrip.Busy(1) ? "a cord, a window, a key or the radio" : "nothing";
			Frame();
			bool held = VrKey.Holder == 1;
			if (!held) Log("the hand didn't take the key in the lock: it had " + busy + ", the keyhole at " + hole + ".");
			HandOnLock(hole, inward, up, VrKey.OnTurn * 0.85, 0.0, 1.0); // (a little back, as a wrist does)
			Frame();
			VrCabControls.HandsOff(train);
			bool free = VrKey.Holder < 0;
			for (int i = 1; i <= 20; i++)
			{
				HandOnLock(hole, inward, up, VrKey.OnTurn * (0.85 - 0.1 * i), 0.0, 1.0); // the hand goes away, closed still
				Frame();
			}
			Check(held && free && VrKey.Holder < 0 && VrKey.Setting == VrKey.Switch.On && Math.Abs(VrKey.Turn - VrKey.OnTurn) < 1e-6, "paused with a hand on the door key, the key stays at ON (" + VrKey.Setting + ", " + (VrKey.Turn * 180.0 / Math.PI).ToString("0", Inv) + " degrees; held: " + held + ", let go: " + free + ").");
			VrKey.Fake = null;
			VrKey.TestPut(-1);
		}

		/// <summary>The headset off with a hand on the handle at power, and the keyboard brakes: the hand gone, the brake stays on.</summary>
		private static void HandleStaysCheck(TrainBase train)
		{
			if (train.AI != null || !VrCabHandle.CanDrive(train)) return;
			int off = VrCabHandle.KeyboardTest(out string how);
			Check(off == 0, "a hand that lets go after the keyboard braked doesn't let the brake off (" + how + ").");
		}

		/// <summary>Cars uncoupled from the train take their windows and panels with them: it stopped the game.</summary>
		private static void ShorterTrainCheck(TrainBase train)
		{
			if (!VrConductor.Active || VrConductor.Car < 1) return;
			CarBase[] all = train.Cars;
			string what = "";
			try
			{
				train.Cars = all.Take(1).ToArray();
				VrWindow.Fake = new VrKey.FakeHand { Position = Program.Renderer.Camera.AbsolutePosition, X = Vector3.Right, Y = Vector3.Down, Z = Vector3.Forward, Grip = 1.0 };
				VrWindow.Update(null, null, AFrame);
			}
			catch (Exception ex)
			{
				what = " " + ex.GetType().Name;
			}
			finally
			{
				train.Cars = all;
				VrWindow.Fake = null;
			}
			Check(what.Length == 0, "with the conductor's car uncoupled the windows leave the game running" + what + ".");
		}

		/// <summary>A train's plugin that writes dozens of notes at once (the R142's, when it has read a route in): only the first few go on
		/// the desktop window's picture while the headset is on. Its rate fell for as long as they stood there.</summary>
		private static void NotesCheck()
		{
			const string note = "Mapped Station: Somewhere at position 1234.56 meters\nProgram Station: Somewhere Absolute Location: 1234.56 meters";
			var list = MessageManager.TextualMessages;
			int were = list.Count;
			for (int i = 0; i < 28; i++)
			{
				MessageManager.AddMessage(note, RouteManager2.MessageManager.MessageDependency.Plugin, OpenBveApi.GameMode.Expert, OpenBveApi.Colors.MessageColor.Orange, 10.0, null);
			}
			MessageManager.UpdateMessages(0.0); // (their words come with it)
			int written = list.Count, desktop = VrRenderer.MessagesShown();
			AsInHeadset = true;
			int headset = VrRenderer.MessagesShown();
			AsInHeadset = false;
			list.RemoveAll(m => m.MessageToDisplay as string == note);
			Check(written >= 28 && desktop == written && headset >= 1 && headset <= were + 3 && list.Count <= were,
				"a train's plugin that writes " + written + " notes at once gets " + headset + " of them on the desktop window while the headset is on (" + desktop + " without it).");
		}

		/// <summary>The game stopped at the desktop, by its Pause key or its Esc menu: the headset's panel comes up over it, and Resume ends
		/// that too (it stayed behind the menu for ever).</summary>
		private static void DesktopPauseChecks()
		{
			string wrong = "";
			foreach (LibRender2.Screens.InterfaceType how in new[] { LibRender2.Screens.InterfaceType.Normal, LibRender2.Screens.InterfaceType.Pause, LibRender2.Screens.InterfaceType.Menu })
			{
				if (how == LibRender2.Screens.InterfaceType.Menu) Game.Menu.PushMenu(LibRender2.Menu.MenuType.Top);
				else Program.Renderer.CurrentInterface = how;
				if (Program.Renderer.CurrentInterface != how) wrong += " " + how + " didn't come up;";
				VrMenu.OpenInGame(null);
				if (how == LibRender2.Screens.InterfaceType.Normal && Program.Renderer.CurrentInterface != LibRender2.Screens.InterfaceType.Pause) wrong += " the panel didn't stop the game;";
				VrMenu.CloseInGame();
				if (Program.Renderer.CurrentInterface != LibRender2.Screens.InterfaceType.Normal) wrong += " " + how + " stays after Resume;";
				Program.Renderer.CurrentInterface = LibRender2.Screens.InterfaceType.Normal;
			}
			Check(wrong.Length == 0, "Resume on the pause panel ends a pause made at the desktop too, its Pause key and its Esc menu" + (wrong.Length > 0 ? ":" + wrong : "") + ".");
		}

		/// <summary>A finger that slides from one talk button to the next has one line open at a time, the one it's on.</summary>
		private static void SlideCheck()
		{
			VrCabButtons.FakeTipCar = null;
			VrCabButtons.FakeTip = Program.Renderer.Camera.AbsolutePosition;
			VrCabButtons.Update(null, true, AFrame);
			List<VrCabButtons.Button> talk = VrCabButtons.Buttons.FindAll(b => b.Def.Car >= 0 == VrConductor.Active && b.Placed && b.Def.Talk != VrIntercom.Line.None);
			VrCabButtons.Button one = null, two = null;
			foreach (var a in talk)
			{
				foreach (var b in talk)
				{
					if (one == null && a.Def.Talk != b.Def.Talk && (a.Face - b.Face).Norm() < 0.06 && Vector3.Dot(a.Push, b.Push) > 0.95) { one = a; two = b; }
				}
			}
			if (one != null)
			{
				int most = 0, wrong = 0;
				void To(Vector3 tip)
				{
					VrCabButtons.FakeTip = tip;
					VrCabButtons.Update(null, true, AFrame);
					List<VrCabButtons.Button> held = VrCabButtons.Buttons.FindAll(b => b.Holder >= 0 && b.Def.Talk != VrIntercom.Line.None);
					most = Math.Max(most, held.Count);
					if (held.Count == 1 && VrIntercom.On != held[0].Def.Talk && VrIntercom.On != VrIntercom.Line.None) wrong++;
				}
				for (double d = -0.02; d < one.Def.Travel; d += 0.001) To(one.Face + one.Push * d);
				bool first = VrIntercom.On == one.Def.Talk;
				// (a finger comes a few millimetres out over the edge between them: a button takes only one that comes in through its face)
				for (int i = 0; i <= 40; i++)
				{
					double along = i / 40.0, over = Math.Max(0.0, 1.0 - Math.Abs(along - 0.5) * 5.0);
					To(one.Face + (two.Face - one.Face) * along + one.Push * (one.Def.Travel - (one.Def.Travel + 0.003) * Math.Min(1.0, 2.0 * over)));
				}
				for (int i = 0; i < 10; i++) To(two.Face + two.Push * two.Def.Travel);
				bool second = VrIntercom.On == two.Def.Talk;
				Check(first && second && most == 1 && wrong == 0, "a finger sliding from " + one.Def.Name + " to " + two.Def.Name + " has one line open at a time (" + one.Def.Talk + ": " + first + ", " + two.Def.Talk + ": " + second + ", at most " + most + " held, " + wrong + " mixed up).");
			}
			VrCabButtons.FakeTip = null;
			VrCabButtons.ReleaseAll();
		}

		/// <summary>The PA after somebody else's sound went wrong, at full volume, at 70 km/h; and a microphone that's gone.</summary>
		private static void PaChecks(TrainBase train)
		{
			if (!VrCabKit.Buttons.Exists(b => b.Talk != VrIntercom.Line.None)) return;
			double volume = VrIntercom.Volume;
			AL.GetListener(ALListener3f.Velocity, out float vx, out float vy, out float vz);
			bool opened;
			double behind, heldUp;
			ALError error;
			int tries = 0;
			again:
			tries++;
			heldUp = 0.0;
			try
			{
				AL.Source(987654321, ALSourcef.Gain, 1f); // no such source: an error is left waiting
				VrIntercom.Volume = VrIntercom.MaxVolume;
				VrIntercom.RanDry = VrIntercom.LeftOut = 0;
				VrIntercom.Hold(VrIntercom.Line.PA);
				VrIntercom.Update(train, AFrame);
				opened = VrIntercom.On == VrIntercom.Line.PA && VrIntercom.SpeakerCount > 0;
				AL.Listener(ALListener3f.Velocity, 0f, 0f, 20f);
				Stopwatch clock = Stopwatch.StartNew();
				for (double was = 0.0; was < 1.5;)
				{
					double asleep = clock.Elapsed.TotalSeconds;
					System.Threading.Thread.Sleep(10);
					double now = clock.Elapsed.TotalSeconds;
					heldUp = Math.Max(heldUp, now - asleep - 0.010); // (the PC was busy with something else: not the PA's doing)
					VrIntercom.Hold(VrIntercom.Line.PA);
					VrIntercom.Update(train, now - was);
					was = now;
				}
				error = AL.GetError();
				VrIntercom.Playing(out behind);
			}
			finally
			{
				AL.Listener(ALListener3f.Velocity, vx, vy, vz);
				VrIntercom.Volume = volume;
				VrIntercom.Close();
			}
			if (heldUp > 0.030 && tries < 5)
			{
				Log("the PC held the sound test up by " + (1000 * heldUp).ToString("0", Inv) + " ms: once more.");
				goto again;
			}
			Check(opened && error == ALError.NoError && behind < 0.25 && VrIntercom.RanDry + VrIntercom.LeftOut <= VrIntercom.MostSpeakers, string.Format(Inv,
				"the PA opens after another sound's error, and at 72 km/h at full volume it keeps up ({0}, {1:0} ms behind, {2} gap(s), {3} piece(s) left out, {4}).", opened ? "open" : "shut", 1000 * behind, VrIntercom.RanDry, VrIntercom.LeftOut, error));
			// no microphone: a sign says so (it just stayed silent)
			string microphone = VrIntercom.Microphone;
			bool said = false;
			try
			{
				VrIntercom.ForReal = true;
				VrIntercom.Fake = false;
				VrIntercom.Microphone = "off";
				VrNotice.Show("nothing yet", 1.0);
				for (int i = 0; i < 300 && !said; i++)
				{
					VrIntercom.Hold(VrIntercom.Line.PA);
					VrIntercom.Update(train, AFrame);
					said = VrNotice.Last != null && VrNotice.Last.Contains("microphone is off");
					System.Threading.Thread.Sleep(10);
				}
			}
			finally
			{
				VrIntercom.Close();
				VrIntercom.ForReal = false;
				VrIntercom.Microphone = microphone;
				VrIntercom.Fake = true;
			}
			Check(said, "with the microphone off in Settings, the PA button says so (" + (VrNotice.Last ?? "") + ").");
			bool early = false, late = false;
			VrIntercom.Gone(1, 0.1);
			for (int i = 0; i < 19; i++) early |= VrIntercom.Gone(0, 0.1);
			for (int i = 0; i < 4; i++) late |= VrIntercom.Gone(0, 0.1);
			Check(!early && late && !VrIntercom.Gone(1, 0.1), "a microphone that gives nothing at all for two seconds counts as gone, not before.");
		}

		/// <summary>Another page of the operator display: every button was looked for again, and the picture stood still for half
		/// a second.</summary>
		private static void ScreenPageCheck(TrainBase train)
		{
			if (VrConductor.Active || VrCabButtons.Buttons.Count == 0 || !train.Cars[train.DriverCar].CarSections.TryGetValue(CarSectionType.Interior, out CarSection cab) || cab.Groups.Length < 3) return;
			int was = cab.CurrentAdditionalGroup;
			double worst = 0.0;
			VrCabButtons.FakeTip = Program.Renderer.Camera.AbsolutePosition;
			VrCabButtons.Update(null, true, AFrame);
			for (int g = 0; g < cab.Groups.Length - 1; g++)
			{
				cab.CurrentAdditionalGroup = g;
				Stopwatch clock = Stopwatch.StartNew();
				VrCabButtons.Update(null, true, AFrame);
				worst = Math.Max(worst, clock.Elapsed.TotalMilliseconds);
			}
			cab.CurrentAdditionalGroup = was;
			VrCabButtons.FakeTip = null;
			VrCabButtons.Update(null, true, AFrame);
			Check(worst < 10.0, "another page on the operator display doesn't hold the picture up (" + (cab.Groups.Length - 1) + " pages, " + worst.ToString("0.0", Inv) + " ms at most).");
		}

		/// <summary>Another train that leaves the game leaves nothing of itself behind in the picture.</summary>
		private static void OtherTrainCheck(TrainBase train)
		{
			TrainBase other = Program.TrainManager.Trains.OfType<TrainBase>().FirstOrDefault(o => o != train && o.State == TrainState.Available && o.Cars.Length > 0);
			if (other == null) return;
			HashSet<ObjectState> its = new HashSet<ObjectState>();
			foreach (CarBase c in other.Cars)
			{
				foreach (CarSection s in c.CarSections.Values)
				{
					foreach (ElementsGroup g in s.Groups)
					{
						foreach (AnimatedObject e in g?.Elements ?? new AnimatedObject[0]) if (e?.internalObject != null) its.Add(e.internalObject);
					}
				}
			}
			NewRenderer r = Program.Renderer;
			var cam = r.Camera;
			Vector3 pos = cam.AbsolutePosition;
			int Left()
			{
				r.VisibleObjects.Purge();
				return r.VisibleObjects.Objects.Keys.Count(its.Contains) + r.VisibleObjects.OpaqueFaces.Count(f => its.Contains(f.Object)) + r.VisibleObjects.AlphaFaces.Count(f => its.Contains(f.Object));
			}
			cam.AbsolutePosition = other.Cars[0].FrontAxle.Follower.WorldPosition + new Vector3(0.0, 3.0, 0.0); // beside it
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			int there = Left();
			other.Dispose();
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			int after = Left();
			cam.AbsolutePosition = pos;
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			if (there == 0) { Log("the other train isn't drawn even from beside it: nothing to look for."); return; }
			Check(after == 0, "another train taken out of the game leaves nothing behind in the picture (" + there + " parts and faces before, " + after + " after).");
		}
	}
}
