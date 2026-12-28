// OpenBVE VR: the self-test's checks of the New Technology Trains' signs and programs (VrProgram, DESIGN §17.54): every sign has
// its picture and says where this route goes, and a finger sets another program on the operator display.
using System;
using System.Collections.Generic;
using System.Linq;
using LibRender2.Trains;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Trains;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static partial class VrSelfTest
	{
		/// <summary>Lets the signs and the display's page be drawn: at most three seconds.</summary>
		private static bool Settled(TrainBase train, Func<bool> done = null)
		{
			for (int i = 0; i < 300; i++)
			{
				VrProgram.Update(train, i == 0 ? 0.3 : 0.05);
				bool ready = VrProgram.Pictures.All(p => p.Value.Drawing == null && p.Value.Shown == VrSignDrawing.Looks[p.Key].Key(VrProgram.MapsOff && VrProgram.IsMap(p.Key) ? new VrSignWords() : VrProgram.Words));
				if (i > 0 && ready && (done == null || done())) return true;
				System.Threading.Thread.Sleep(10);
			}
			return false;
		}

		/// <summary>What a program says, in one line.</summary>
		private static string Says(VrSignWords w) => (w.Diamond ? "<" + w.Line + ">" : w.Line) + " to " + string.Join(" ", w.To) + ", " + string.Join(", ", w.By) + ", next " + w.Stop + (w.Here ? " (here)" : "") + (w.Last ? " (last)" : "");

		private static void ProgramChecks(TrainBase train)
		{
			if (VrProgram.Signs.Count == 0)
			{
				Check(VrProgram.Pictures.Count == 0 && VrProgram.Fronts.Count == 0 && !VrProgram.Pages, "this train has no program signs of ours.");
				return;
			}
			RouteNames();
			// every car has each kind, the front ones both ends
			bool settled = Settled(train);
			for (int c = 0; c < train.Cars.Length; c++) VrWalk.Place(train, c);
			string few = "";
			foreach (IGrouping<string, VrProgram.Sign> kind in VrProgram.Signs.GroupBy(s => string.Join(" and ", s.Looks)))
			{
				int cars = kind.Where(s => !s.Own || s.Shows).Select(s => s.Car).Distinct().Count(), want = kind.Key.Contains("front") ? 2 : train.Cars.Length;
				if (cars != want) few += " " + kind.Key + " in " + cars + " of " + want + " cars;";
			}
			if (VrProgram.Fronts.Count > 0 && VrProgram.Fronts.Count != 2) few += " " + VrProgram.Fronts.Count + " front signs;";
			Check(few.Length == 0, "every car has its program signs (" + VrProgram.Signs.Count + " in all" + (VrProgram.Fronts.Count > 0 ? ", " + VrProgram.Fronts.Count + " front ones besides" : "") + ")" + (few.Length > 0 ? ":" + few.TrimEnd(';') + " instead" : "") + ".");
			// (the R160A's are layers, one on another: DESIGN §17.58)
			if (VrProgram.Hidden.Count > 0)
			{
				int shown = VrProgram.Hidden.Count(o => o.CurrentState >= 0);
				Check(shown == 0, "the train's own layers over the signs are off (" + (VrProgram.Hidden.Count - shown) + " of " + VrProgram.Hidden.Count + ").");
			}

			string wrong = "";
			foreach (VrProgram.Sign s in VrProgram.Signs)
			{
				if (s.Own && !s.Shows) continue;
				ObjectState o = s.Part.internalObject;
				if (s.Some) // (a frame round it keeps its own picture)
				{
					if (wrong.Length == 0 && (!s.Shows || !o.Prototype.Mesh.Materials.Any(m => m.DaytimeTexture == VrProgram.Pictures[s.Looks[0]].Texture))) wrong = "car " + (s.Car + 1) + "'s " + s.Looks[0] + " isn't on its plate";
					continue;
				}
				for (int m = 0; m < o.Prototype.Mesh.Materials.Length && wrong.Length == 0; m++)
				{
					VrLivePicture p = VrProgram.Pictures[s.Looks[Math.Min(m, s.Looks.Length - 1)]];
					if (!s.Shows || o.Prototype.Mesh.Materials[m].DaytimeTexture != p.Texture || o.Prototype.Mesh.Materials[m].NighttimeTexture != null) wrong = "car " + (s.Car + 1) + "'s " + p.Name + " shows something else";
				}
			}
			string[] dark = VrProgram.Pictures.Where(p => p.Value.Times == 0 || p.Value.Light < 2.0).Select(p => p.Key).ToArray();
			Check(settled && wrong.Length == 0 && dark.Length == 0, "the signs are drawn and lit (" + string.Join(", ", VrProgram.Pictures.Values.Select(p => p.Name + ": " + p.Took.ToString("0", Inv) + " ms to draw, " + p.Handed.ToString("0.0", Inv) + " to hand over, brightness " + p.Light.ToString("0", Inv))) + ")" +
				(settled ? "" : ", but not all in 3 s") + (wrong.Length > 0 ? "; " + wrong : "") + (dark.Length > 0 ? "; dark: " + string.Join(", ", dark) : "") + ".");

			// they say where this route goes, and which stop is next: wherever the train is
			int[] stops = VrProgram.Stops;
			string last = VrSignDrawing.Name(Program.CurrentRoute.Stations[stops[stops.Length - 1]].Name);
			VrSignWords w = VrProgram.Words;
			Check(w.Line == VrProgram.Own.Line && w.Line.Length > 0 && w.To.Length > 0 && string.Join(" ", w.To).Split(' ', '-').All(t => last.ToUpperInvariant().Split(' ', '-').Contains(t)) && w.By.Length > 0,
				"before a program is set the signs have this route's own: " + Says(w) + " (its last stop is " + last + ").");
			int station = train.Station, before = train.LastStation;
			TrainStopState state = train.StationState;
			string off = "";
			void At(int s, int l, TrainStopState st, int want, bool here)
			{
				train.Station = s;
				train.LastStation = l;
				train.StationState = st;
				VrProgram.Update(train, 0.3);
				VrSignWords now = VrProgram.Words;
				string name = VrSignDrawing.Name(Program.CurrentRoute.Stations[stops[want]].Name);
				if (off.Length == 0 && (now.Stop != name || now.Here != here || now.Last != (want == stops.Length - 1) || now.Further.Length != stops.Length - 1 - want)) off = "next " + now.Stop + (now.Here ? " (here)" : "") + " and " + now.Further.Length + " more, not " + name + (here ? " (here)" : "");
			}
			int n = stops.Length;
			At(stops[0], stops[0], TrainStopState.Boarding, 0, true);
			At(stops[0], stops[0], TrainStopState.Completed, 1, false);
			At(-1, stops[0], TrainStopState.Completed, 1, false);
			At(stops[1], stops[0], TrainStopState.Pending, 1, false);
			At(stops[1], stops[1], TrainStopState.Boarding, 1, true);
			At(-1, stops[n - 2], TrainStopState.Completed, n - 1, false);
			At(stops[n - 1], stops[n - 1], TrainStopState.Boarding, n - 1, true);
			At(-1, stops[n - 1], TrainStopState.Completed, n - 1, true);
			Check(off.Length == 0, "they name the next stop from the first station to the last of " + n + (off.Length > 0 ? ", but not always: " + off : "") + ".");
			// on the way, for the pictures
			At(-1, stops[Math.Min(2, n - 2)], TrainStopState.Completed, Math.Min(3, n - 1), false);
			Settled(train);
			if (VrProgram.Fronts.Count > 0)
			{
				for (int c = 0; c < train.Cars.Length; c++) VrWalk.Place(train, c);
				string want = VrProgram.Words.Line + (VrProgram.Words.Diamond ? "x" : "");
				Check(VrProgram.FrontShows == want && VrProgram.Fronts.All(o => o.CurrentState >= 0 && o.StateFiles[o.CurrentState].Replace('\\', '/').EndsWith("/" + want + ".b3d", StringComparison.OrdinalIgnoreCase)), "the front signs show the " + want + " (" + VrProgram.FrontShows + ").");
			}
			SignPictures(train, "");
			train.Station = station;
			train.LastStation = before;
			train.StationState = state;
			Settled(train);
		}

		/// <summary>A picture of each kind of sign, straight on: in the second car, the front one at the head of the train.</summary>
		private static void SignPictures(TrainBase train, string after)
		{
			foreach (IGrouping<string, VrProgram.Sign> kind in VrProgram.Signs.GroupBy(s => string.Join(" and ", s.Looks)))
			{
				VrProgram.Sign sign = kind.FirstOrDefault(s => s.Car == (kind.Key.Contains("front") ? 0 : 1)) ?? kind.First();
				if (!Plate(sign.Part, sign.State, out Vector3 middle, out Vector3 facing, out double size)) continue;
				// which way it's read from: inside the car from its middle, outside from away
				bool outside = kind.Key.Contains("side") && !kind.Key.Contains("inside") || kind.Key.Contains("front");
				Vector3 from = new Vector3(0.0, 1.6, 0.0) - middle;
				if (Vector3.Dot(facing, from) < 0.0 != outside) facing = -1.0 * facing;
				double away = Math.Max(0.35, size * 0.9);
				View(train, sign.Car, middle + facing * away, -1.0 * facing, "program-" + kind.Key.Split(' ')[0] + after);
				if (after.Length == 0 && outside) View(train, sign.Car, middle + facing * 3.2 + new Vector3(0.0, -0.5, kind.Key.Contains("front") ? 0.0 : 1.2), -1.0 * (facing * 3.2 + new Vector3(0.0, -0.5, kind.Key.Contains("front") ? 0.0 : 1.2)), "program-" + kind.Key.Split(' ')[0] + "-far");
			}
			if (VrProgram.Fronts.Count == 0) return;
			CarBase lead = train.Cars[0];
			Vector3 ahead = new Vector3(0.6, 2.4, lead.Length * 0.5 + 3.0);
			View(train, 0, ahead, new Vector3(-0.12, 0.02, -1.0), "program-front" + after);
		}

		/// <summary>One of a part's plates, in its car: what lies within 1.5 m of its first corner (a model has several, in one face).</summary>
		private static bool Plate(AnimatedObject part, int state, out Vector3 middle, out Vector3 facing, out double size)
		{
			ObjectState s = part.States[state];
			middle = facing = Vector3.Zero;
			size = 0.0;
			if (s.Prototype.Mesh.Faces.Length == 0) return false;
			Vector3 shift = new Vector3(s.Translation.Row3.X, s.Translation.Row3.Y, -s.Translation.Row3.Z);
			// (the one with our picture: the R160A's map has a frame of its own round it, and is 1.6 m wide)
			MeshFace face = s.Prototype.Mesh.Faces.FirstOrDefault(x => VrProgram.Pictures.Values.Any(p => s.Prototype.Mesh.Materials[x.Material].DaytimeTexture == p.Texture));
			if (face.Vertices == null) face = s.Prototype.Mesh.Faces[0];
			Vector3[] all = face.Vertices.Select(v => s.Prototype.Mesh.Vertices[v.Index].Coordinates + shift).ToArray(), c = all.Where(p => (p - all[0]).Norm() < 1.5).ToArray();
			if (c.Select(p => new Vector3(Math.Round(p.X, 3), Math.Round(p.Y, 3), Math.Round(p.Z, 3))).Distinct().Count() < 3) c = all.Where(p => (p - all[0]).Norm() < 1.8).ToArray();
			Vector3 low = c[0], high = c[0];
			foreach (Vector3 p in c)
			{
				low = new Vector3(Math.Min(low.X, p.X), Math.Min(low.Y, p.Y), Math.Min(low.Z, p.Z));
				high = new Vector3(Math.Max(high.X, p.X), Math.Max(high.Y, p.Y), Math.Max(high.Z, p.Z));
			}
			middle = 0.5 * (low + high);
			size = (high - low).Norm();
			// the way it faces: square to its two longest sides from the first corner
			foreach (Vector3 p in c)
			{
				foreach (Vector3 q in c)
				{
					Vector3 n = Vector3.Cross(p - c[0], q - c[0]);
					if (n.Norm() > facing.Norm()) facing = n;
				}
			}
			if (facing.Norm() < 1e-6) return false;
			facing = Vector3.Normalize(facing);
			return true;
		}

		/// <summary>The line and the way it goes, from the names route files have.</summary>
		private static void RouteNames()
		{
			string[] stops = { "Far Rockaway", "Inwood-207 St" };
			string bad = "";
			void Is(string file, string line, bool diamond, string by)
			{
				VrProgram.Run r = VrProgram.OfRoute(file, stops, new List<VrProgram.Run>());
				string got = string.Join("|", r.By);
				if (bad.Length == 0 && (r.Line != line || r.Diamond != diamond || by != null && got != by)) bad = file + " is read as " + r.Says;
			}
			Is("NYCT-A 207 St to Coney Island (8 Av EXP) (Via West End)", "A", false, "8 AV EXPRESS|VIA WEST END");
			Is("2023 IRT Lexington Avenue (4) Woodlawn To Crown Heights", "4", false, "LEXINGTON AV EXPRESS");
			Is("(4) (LCL)Manhattan(EXP)Brooklyn(EXP) New Lots", "4", false, "LEXINGTON AV EXPRESS");
			Is("1989-1996 NYCTA BMT S [Franklin Avenue TO Prospect Park] (Autumn Rain)", "S", false, "SHUTTLE");
			Is("42nd Street Shuttle", "S", false, "SHUTTLE");
			Is("F [CI To 179 - Culver EXP - 6 Av LCL - Queens EXP]", "F", true, "CULVER EXPRESS|6 AV LOCAL");
			Is("IRT-1-to-South-Ferry - Multiplayer", "1", false, "7 AV LOCAL");
			Is("NYCT 11 Railroad", "", false, "");
			Is("NYCT 5 Dyre-Avenue-To-Flatbush-Avenue - No Fog", "5", false, null);
			Is("NYCT M From Metropolitan Ave to 205 Street", "M", false, "");
			Is("NYCT- N (Astoria to CI ) (Rush Hour)", "N", false, "");
			Is("NYCT- Q 3[7av to CI] - 2006 [v8.592]", "Q", false, "");
			Is("NYCT-6 Exp Pelham Bay to Brooklyn Bridge SMEE [v1.0]", "6", true, null);
			Is("NYCT-6 LCL Pelham Bay to Brooklyn Bridge", "6", false, null);
			Is("NYCT-D-205-to-Coney-Island2020OBND", "D", false, "");
			Is("NYCT-M (Essex St) (Nassau St LCL)", "M", false, "NASSAU ST LOCAL");
			Is("NYCT-Q (57 St-7av to Brighton Beach - via Bway Exp - Brighton EXP)(day)", "Q", false, "VIA BROADWAY EXPRESS|BRIGHTON EXPRESS");
			Is("Alder Valley Line", "", false, "");
			Is("207_yard", "", false, "");
			Is("Testing", "", false, "");
			// in the words the train's own list has for the same place
			List<VrProgram.Run> list = new List<VrProgram.Run> { new VrProgram.Run { Line = "A", To = new[] { "FAR ROCKAWAY" } }, new VrProgram.Run { Line = "A", To = new[] { "INWOOD", "207 ST" }, By = new[] { "8 AV EXPRESS", "FULTON ST EXPRESS" } } };
			VrProgram.Run own = VrProgram.OfRoute("NYCT-A [Far Rockaway to 207 St]", stops, list);
			if (bad.Length == 0 && (string.Join("|", own.To) != "INWOOD|207 ST" || own.By.Length != 2)) bad = "the list's words aren't used: " + own.Says;
			Check(bad.Length == 0, "a route's line and the way it goes are read from its file's name" + (bad.Length > 0 ? ", but not here: " + bad : "") + ".");
		}

		// ---- a program set on the operator display, by a finger ----

		private static IEnumerator<double> programScript;
		private static double programWait;

		/// <summary>Once a frame; true when it's done.</summary>
		private static bool ProgramStage(TrainBase train, double dt)
		{
			if (programScript == null)
			{
				programScript = (VrProgram.Pages ? OurPages(train) : TheirPages(train)).GetEnumerator();
				programWait = 0.0;
			}
			if ((programWait -= dt) > 0.0) return false;
			if (programScript.MoveNext())
			{
				programWait = programScript.Current;
				return false;
			}
			programScript = null;
			VrCabTouch.FakeTip = null;
			return true;
		}

		private static CarSection CabOf(TrainBase train) => train.Cars[train.DriverCar].CarSections[CarSectionType.Interior];
		private static TouchElement[] ZonesOn(TrainBase train) => CabOf(train).Groups[Screen(train) + 1].TouchElements;

		/// <summary>A tap on a zone of the screen on show: in from the front, a moment on it, and out again.</summary>
		private static IEnumerable<double> Tap(TouchElement z, double hold = 0.12, double after = 0.25)
		{
			Vector3 c = Centre(z), front = FrontOf(z);
			VrCabTouch.FakeTip = front;
			yield return 0.08;
			VrCabTouch.FakeTip = c;
			yield return hold;
			for (int i = 1; i <= 6; i++)
			{
				VrCabTouch.FakeTip = c + (front - c) * (i / 6.0);
				yield return 0.015;
			}
			yield return after;
		}

		/// <summary>The zone on the screen on show that lies on this button of ours.</summary>
		private static TouchElement ZoneOf(TrainBase train, string name) => Array.Find(ZonesOn(train), z => VrProgram.ButtonOf(z) == name);

		/// <summary>The display's glass, in its car: its middle and the way it faces. False: this train has no such display.</summary>
		internal static bool Glass(TrainBase train, out Vector3 middle, out Vector3 facing)
		{
			middle = facing = Vector3.Zero;
			var car = train.Cars[train.DriverCar];
			if (!car.CarSections.TryGetValue(CarSectionType.Interior, out CarSection cab) || cab.Groups == null || !VrTod.Glass(car, cab, out middle, out facing)) return false;
			if (VrTod.Configured) middle = VrTod.Middle;
			return true;
		}

		/// <summary>How far the cab's own parts stand out through the display's pages, and the one that does (the Apex R142A's distance to the next
		/// stop did, by 0.7 mm). Any state of them, whatever it shows now.</summary>
		private static double ThroughPages(TrainBase train, out string part)
		{
			part = null;
			double most = 0.0;
			Vector3 o = VrCabTouch.ModelToWorld(VrTod.Place, VrTod.From[0]), x = VrCabTouch.ModelToWorld(VrTod.Place, VrTod.From[1]) - o, y = VrCabTouch.ModelToWorld(VrTod.Place, VrTod.From[2]) - o;
			foreach (AnimatedObject e in CabOf(train).Groups[0].Elements)
			{
				if (e?.States == null || VrTod.Pages.Contains(e)) continue;
				for (int s = 0; s < e.States.Length; s++)
				{
					Mesh mesh = e.States[s]?.Prototype?.Mesh;
					if (mesh?.Faces == null) continue;
					foreach (MeshFace f in mesh.Faces)
					{
						foreach (MeshFaceVertex v in f.Vertices)
						{
							Vector3 p = VrCabTouch.ModelToWorld(e.States[s].Translation, mesh.Vertices[v.Index].Coordinates) - o;
							double a = Vector3.Dot(p, x) / x.NormSquared(), b = Vector3.Dot(p, y) / y.NormSquared(), out_ = Vector3.Dot(p, VrTod.Facing);
							if (a < 0.03 || a > 0.97 || b < 0.03 || b > 0.97 || out_ <= most || out_ > 0.02) continue;
							most = out_;
							part = e.StateFiles != null && s < e.StateFiles.Length && e.StateFiles[s] != null ? System.IO.Path.GetFileName(e.StateFiles[s]) : "a part of the kit";
						}
					}
				}
			}
			return most;
		}

		private static byte[] DisplayPicture(TrainBase train, string name)
		{
			Glass(train, out Vector3 middle, out Vector3 facing);
			return View(train, train.DriverCar, middle + facing * (VrProgram.Pages ? 0.17 : 0.30), -1.0 * facing, name);
		}

		/// <summary>The picture of the page on the R142's display: the part that has one for each of its seven pages.</summary>
		private static AnimatedObject PagePicture(TrainBase train) => CabOf(train).Groups.Where(g => g.Elements != null).SelectMany(g => g.Elements).FirstOrDefault(e => e != null && e.States.Length == 7 && e.RefreshRate == 2.0);

		/// <summary>The train with its own list: another line and one of its routes, called off once, then set.</summary>
		private static IEnumerable<double> OurPages(TrainBase train)
		{
			VrCabTouch.SwitchScreen(CabOf(train), 0);
			yield return 0.6;
			VrProgram.Run own = VrProgram.Own;
			Check(VrProgram.Page?.Shown != null && VrProgram.Page.Shown.StartsWith("0" + own.Code + "|", StringComparison.Ordinal) && VrProgram.Page.Shown.Contains(VrProgram.Words.Stop), "the operating screen has this route's program in its boxes (" + VrProgram.Page?.Shown + "; " + VrProgram.Page?.Took.ToString("0", Inv) + " ms to draw, " + VrProgram.Page?.Handed.ToString("0.0", Inv) + " to hand over).");
			byte[] home = DisplayPicture(train, "tod-page0");
			for (int round = 0; round < 2; round++)
			{
				string what = round == 0 ? "called off" : "set";
				foreach (double d in Tap(ZoneOf(train, VrTodDrawing.Destination))) yield return d;
				if (Screen(train) != 1) { Check(false, "DESTINATION opens the page for the line (screen " + Screen(train) + ")."); yield break; }
				string first = VrProgram.Picked;
				for (int i = 0; i < 3; i++) foreach (double d in Tap(ZoneOf(train, VrTodDrawing.Up))) yield return d;
				foreach (double d in Tap(ZoneOf(train, VrTodDrawing.DownOne))) yield return d;
				string[] lines = VrProgram.Lines;
				string picked = VrProgram.Picked;
				if (round == 0)
				{
					Check((own.Line.Length == 0 || first == own.Line) && picked == lines[(Array.IndexOf(lines, first) + 2) % lines.Length], "it starts at this route's line, and UP and DOWN go through the lines " + string.Join(" ", lines) + " (" + first + ", then three up and one down: " + picked + ").");
					double other = Differs(home, DisplayPicture(train, "tod-page1"), 40);
					Check(other > 0.03, "and it's what you see on the glass (" + (100.0 * other).ToString("0", Inv) + " % of the picture is another than the operating screen's).");
					// the strip maps, off and on again
					VrLivePicture map = VrProgram.Pictures.Where(p => VrProgram.IsMap(p.Key)).Select(p => p.Value).FirstOrDefault();
					if (map != null)
					{
						Settled(train);
						double lit = map.Light;
						foreach (double d in Tap(ZoneOf(train, VrTodDrawing.Maps))) yield return d;
						Settled(train);
						double less = map.Light;
						bool said = VrProgram.MapsOff;
						foreach (double d in Tap(ZoneOf(train, VrTodDrawing.Maps))) yield return d;
						Settled(train);
						Check(said && !VrProgram.MapsOff && less < 0.5 * lit && Math.Abs(map.Light - lit) < 0.2 * lit, "the button for the strip maps turns them off and on (brightness " + lit.ToString("0", Inv) + ", " + less.ToString("0", Inv) + ", " + map.Light.ToString("0", Inv) + ").");
					}
				}
				foreach (double d in Tap(ZoneOf(train, VrTodDrawing.Accept))) yield return d;
				if (Screen(train) != 2) { Check(false, "ACCEPT SELECTION opens the line's routes (screen " + Screen(train) + ")."); yield break; }
				VrProgram.Run[] routes = VrProgram.Routes(picked);
				foreach (double d in Tap(ZoneOf(train, VrTodDrawing.DownOne))) yield return d;
				if (round == 0) DisplayPicture(train, "tod-page2");
				VrProgram.Run want = routes[Math.Min(1, routes.Length - 1)];
				foreach (double d in Tap(ZoneOf(train, VrTodDrawing.Set))) yield return d;
				bool waits = Screen(train) == 6;
				if (round == 0)
				{
					DisplayPicture(train, "tod-page6");
					yield return 1.0;
					waits &= Screen(train) == 6;
					foreach (double d in Tap(ZoneOf(train, VrTodDrawing.Operating))) yield return d;
					bool back = Screen(train) == 0;
					yield return VrProgram.Setting;
					Check(waits && back && VrProgram.Set == null && VrProgram.Words.Line == own.Line, "OPERATING SCREEN while a route is being set calls it off (screen " + Screen(train) + ", the signs: " + Says(VrProgram.Words) + ").");
					continue;
				}
				yield return VrProgram.Setting + 0.3;
				Settled(train);
				VrSignWords w = VrProgram.Words;
				Check(waits && Screen(train) == 0 && VrProgram.Set == want && w.Line == want.Line && w.Diamond == want.Diamond && w.To.SequenceEqual(want.To) && w.By.SequenceEqual(want.By) && VrProgram.Page.Shown.StartsWith("0" + want.Code + "|", StringComparison.Ordinal),
					"the program picked on the display is " + what + ": " + want.Says + ", and the signs follow: " + Says(w) + ".");
				DisplayPicture(train, "tod-page0-set");
				SignPictures(train, "-set");
			}
			VrProgram.Choose(own);
			Settled(train);
			Check(VrProgram.Set == null && VrProgram.Words.Line == own.Line, "and back to this route's own.");
		}

		/// <summary>The R142's own pages, in its own cab and on another train's display (lines 1 to 6): its route system runs the program, and our
		/// signs follow. Nearly everything here went wrong once.</summary>
		private static IEnumerable<double> TheirPages(TrainBase train)
		{
			if (VrTod.Configured && !VrTod.PluginSwapped) yield break;
			if (VrRouteSystem.PageNow(train) == null) { Check(false, "the display's plugin is the R142's route system."); yield break; }
			// (as its Panel.animated.xml has them)
			const int NextStop = 0, Destination = 1, TimeSetup = 2, Messages = 3, // the operating screen
				AcceptLine = 0, LineUp = 1, LineDown = 2,
				AcceptRoute = 0, AcceptAndModify = 1, RouteDown = 6, RouteUp = 7,
				AcceptStation = 0, StationUp = 1, StationDown = 2, SkipStation = 3;
			int[] operating = { -1, 3, 5, 7, 0, 5, 0 }; // OPERATING SCREEN, on each screen
			bool signs = VrProgram.Signs.Count > 0;
			string Now() => " (page " + VrRouteSystem.PageNow(train) + ", screen " + Screen(train) + (VrRouteSystem.Waiting(train) > 0 ? ", " + VrRouteSystem.Waiting(train) + " touches kept" : "") + ").";
			// the plugin is on this page, and the buttons under the finger are that page's
			bool On(int page) => VrRouteSystem.PageNow(train) == page && Screen(train) == (page == 3 ? 6 : page < 0 ? 2 - page : page) && VrRouteSystem.Waiting(train) == 0;
			IEnumerable<double> Press(int button) => Tap(ZonesOn(train)[button]);
			IEnumerable<double> Home()
			{
				for (int i = 0; i < 4 && Screen(train) > 0; i++)
				{
					foreach (double d in Press(operating[Screen(train)])) yield return d;
					yield return 0.4;
				}
			}
			IEnumerable<double> Arrow(int row, int more, int less)
			{
				for (int i = 0; i < 40 && VrRouteSystem.Arrow(train) != row; i++) foreach (double d in Tap(ZonesOn(train)[VrRouteSystem.Arrow(train) < row ? more : less], 0.06, 0.03)) yield return d;
			}
			// a line's list of routes, the arrow on one of them
			IEnumerable<double> Routes(int ofLine, int row)
			{
				foreach (double d in Press(Destination)) yield return d;
				yield return 0.2;
				foreach (double d in Arrow(ofLine, LineUp, LineDown)) yield return d;
				foreach (double d in Press(AcceptLine)) yield return d;
				yield return 0.2;
				foreach (double d in Arrow(row, RouteDown, RouteUp)) yield return d;
			}
			// what the signs say (a train whose own signs the plugin runs: what they would)
			VrSignWords Told()
			{
				if (signs) { Settled(train); return VrProgram.Words; }
				VrSignWords says = new VrSignWords();
				return VrRouteSystem.Reads(train, says, out bool _) ? says : null;
			}
			bool Own(VrSignWords says) => signs ? !VrProgram.FromPlugin && says.Line == VrProgram.Own.Line && says.To.SequenceEqual(VrProgram.Own.To) : says == null;

			// the picture and the buttons: the test turned the screens by itself until now
			yield return 0.6;
			int start = VrRouteSystem.PageNow(train).Value;
			bool met = On(start);
			VrCabTouch.SwitchScreen(CabOf(train), start == -3 ? 1 : 5);
			yield return 0.6;
			Check(met && On(start), "the buttons under the finger come to the page the display shows, whatever parted them" + Now());
			foreach (double d in Home()) yield return d;
			Check(On(0), "OPERATING SCREEN goes to the operating screen" + Now());
			byte[] home = DisplayPicture(train, "tod-home");
			if (VrTod.Configured)
			{
				double through = ThroughPages(train, out string part);
				Check(part == null, "nothing of the cab's own comes through the display's pages" + (part == null ? "" : ": " + part + " does, by " + (1000.0 * through).ToString("0.0", Inv) + " mm") + ".");
			}
			// what you see on the glass is another page than that one (the R142As had theirs in the console, and showed a photo of this one)
			double Other(string name) => 100.0 * Differs(home, DisplayPicture(train, name), 40);

			// the stations' page, and its buttons that ended the game or stopped it with a message box while no program was set
			foreach (double d in Press(NextStop)) yield return d;
			yield return 0.2;
			Check(On(-1), "the R142's route system turns its page with the display's, half a second after the touch" + Now());
			AnimatedObject picture = PagePicture(train);
			Check(picture != null && picture.CurrentState == 2, "and so does its picture, not up to two seconds later (" + (picture == null ? "not found" : "picture " + (picture.CurrentState - 3)) + ").");
			double stationsSeen = Other("tod-stations");
			foreach (double d in Press(SkipStation)) yield return d;
			bool still = On(-1);
			foreach (double d in Press(AcceptStation)) yield return d;
			yield return 1.0;
			Check(still && On(0), "with no program set there's no stop to skip or accept: back to the operating screen, and nothing else" + Now());
			// the same touch behind our back: the error comes later, out of the train's update
			foreach (double d in Press(NextStop)) yield return d;
			yield return 0.2;
			train.Plugin.TouchEvent(4, VrRouteSystem.Accept(train));
			int kept = VrRouteSystem.Waiting(train);
			VrRouteSystem.Touched(train);
			yield return 0.5;
			Check(kept == 1 && On(-1), "an error in a touch that the plugin kept for later drops that touch, and the game goes on (" + kept + " kept)" + Now());
			foreach (double d in Home()) yield return d;

			// a finger that slides off a button after the plugin has heard it
			TouchElement z = ZonesOn(train)[Destination];
			VrCabTouch.FakeTip = FrontOf(z);
			yield return 0.08;
			VrCabTouch.FakeTip = Centre(z);
			yield return 0.12;
			VrCabTouch.FakeTip = SideOf(z);
			yield return 0.05;
			VrCabTouch.FakeTip = null;
			yield return 0.7;
			Check(On(1), "a finger that slides off a button leaves no other page's buttons under the picture" + Now());
			foreach (double d in Home()) yield return d;
			foreach (double d in Press(TimeSetup)) yield return d;
			yield return 0.3;
			bool clock = On(-2);
			foreach (double d in Home()) yield return d;
			clock &= On(0);
			foreach (double d in Press(Messages)) yield return d;
			yield return 0.3;
			bool messages = On(-3);
			foreach (double d in Home()) yield return d;
			Check(clock && messages && On(0), "the time's setup and the messages open, and shut again" + (clock ? "" : " (not the time's)") + (messages ? "" : " (not the messages)") + Now());

			// the routes' page: there and back; the first rows of every line; one of its rows that the plugin has nothing for
			// (a program that the plugin can follow goes this route's way, from this stop or from one of the next four: it looks no further. Best is
			// one of those four: it has no stop behind the train then, DESIGN §17.54)
			string[] here = Program.CurrentRoute.Stations.Select(s => VrSignDrawing.Name(s.Name)).ToArray();
			string Bare(string name) => new string(name.ToLowerInvariant().Where(c => "aeiou".IndexOf(c) < 0).ToArray()); // (this route's Moshulu is its Mosholu)
			string[] bare = here.Select(Bare).ToArray();
			int at = Math.Max(0, Array.FindLastIndex(Program.CurrentRoute.Stations, s => s.DefaultTrackPosition <= train.FrontCarTrackPosition)), startsAt = -1;
			int From(string[] n) => n.Length > 1 && Array.IndexOf(bare, Bare(n[0]), at) is int i && i >= 0 && i < at + 5 && Array.IndexOf(bare, Bare(n[1]), i + 1) > 0 ? i : -1;
			bool follows = VrRouteSystem.Nearest(train, out int line, out int number, n => From(n) < 0 ? -1 : From(n) > at ? 0 : 1);
			if (!follows && !VrRouteSystem.Nearest(train, out line, out number)) { Skip("a program set on the R142's display (it has none for any time of day)"); yield break; }
			if (!follows) Skip("a program the R142's plugin can follow on this route (it has none that goes this way from here)");
			foreach (double d in Routes(line, 0)) yield return d;
			bool list = On(2);
			foreach (double d in Home()) yield return d;
			yield return 0.4;
			Check(list && On(0), "OPERATING SCREEN on a line's list of routes goes there, and not to \"please wait\" for good" + (list ? "" : " (it wasn't on the list)") + Now());
			foreach (double d in Routes(line, 0)) yield return d;
			foreach (double d in Press(AcceptRoute)) yield return d;
			yield return 0.5;
			VrSignWords w = Told();
			Check(On(0) && w != null && string.IsNullOrEmpty(w.Line) && w.To.Length == 1 && w.To[0] == "NOT IN SERVICE", "\"not in service\", the first row of every line, is what the signs say: " + (w == null ? "nothing" : Says(w)) + Now());
			if (signs) SignPictures(train, "-nis");
			foreach (double d in Routes(line, -1)) yield return d;
			foreach (double d in Press(AcceptRoute)) yield return d;
			yield return 0.5;
			w = Told();
			Check(On(0) && Own(w), "\"cancel route\", above it, gives them back this route's own: " + (w == null ? "nothing from the plugin" : Says(w)) + Now());
			int missing = VrRouteSystem.Missing(train, line), told = VrNotice.Count;
			foreach (double d in Routes(line, 0)) yield return d;
			VrRouteSystem.PutArrow(train, missing);
			foreach (double d in Press(AcceptRoute)) yield return d;
			yield return 0.6;
			Check(On(2) && VrRouteSystem.Arrow(train) == missing && VrRouteSystem.ProgramStops(train).Length == 0 && VrNotice.Count > told && VrNotice.Last.Contains("another one"),
				"a route the plugin hasn't got (line " + line + ", its number " + missing + ") leaves you on the list, and you're told (arrow at " + VrRouteSystem.Arrow(train) + ")" + Now());
			foreach (double d in Home()) yield return d;
			yield return 0.4;

			// a program: called off while it's being set, then set
			foreach (double d in Routes(line, number)) yield return d;
			double routesSeen = Other("tod-routes");
			foreach (double d in Press(AcceptRoute)) yield return d;
			yield return 0.6;
			bool waits = On(3) && VrRouteSystem.Status(train) == "Loading";
			double waitSeen = Other("tod-setting");
			Check(Math.Min(stationsSeen, Math.Min(routesSeen, waitSeen)) > 3.0, string.Format(Inv, "and each page is what you see on the glass ({0:0} % of the picture is another than the operating screen's with the stops, {1:0} % with the routes, {2:0} % while one is being set).", stationsSeen, routesSeen, waitSeen));
			foreach (double d in Press(operating[6])) yield return d;
			yield return 0.6;
			Check(waits && On(0) && VrRouteSystem.ProgramStops(train).Length == 0, "while a route is being set the display has its \"please wait\", and OPERATING SCREEN there calls it off" + (waits ? "" : " (it wasn't there)") + Now());
			foreach (double d in Routes(line, number)) yield return d;
			foreach (double d in Press(AcceptAndModify)) yield return d;
			yield return 0.6;
			waits = On(3);
			bool setting = VrRouteSystem.Hasten(train, 0.5);
			for (int i = 0; i < 20 && VrRouteSystem.PageNow(train) == 3; i++) yield return 0.25;
			yield return 0.6;
			string[] its = VrRouteSystem.ProgramStops(train);
			startsAt = From(its);
			Check(waits && setting && On(-1) && its.Length > 1 && (!follows || VrRouteSystem.Status(train) == "Active") && VrRouteSystem.Measures(train),
				"ACCEPT AND MODIFY sets line " + line + "'s program " + number + ", " + its.FirstOrDefault() + " to " + its.LastOrDefault() + (startsAt > at ? ", whose first stop is still ahead" : "") + ", and goes on to its stops (" + VrRouteSystem.Status(train) + ")" + Now());
			if (its.Length < 2 || !On(-1)) yield break;

			// its stops: the arrow stays on the list (off it there was a message box, once a frame), and one can be skipped
			VrRouteSystem.PutArrow(train, 0);
			foreach (double d in Press(StationUp)) yield return d;
			int top = VrRouteSystem.Arrow(train);
			foreach (double d in Press(StationDown)) yield return d;
			int second = VrRouteSystem.Arrow(train);
			foreach (double d in Press(SkipStation)) yield return d;
			bool skips = VrRouteSystem.Skipped(train, 1);
			DisplayPicture(train, "tod-stops");
			foreach (double d in Press(SkipStation)) yield return d;
			skips &= !VrRouteSystem.Skipped(train, 1);
			VrRouteSystem.PutArrow(train, its.Length - 1);
			foreach (double d in Press(StationDown)) yield return d;
			int bottom = VrRouteSystem.Arrow(train);
			VrRouteSystem.PutArrow(train, its.Length + 2);
			foreach (double d in Press(SkipStation)) yield return d;
			bool none = !VrRouteSystem.Skipped(train, its.Length + 2);
			VrRouteSystem.PutArrow(train, 0);
			Check(top == 0 && second == 1 && bottom == its.Length - 1 && none, "the arrow stays on its list of " + its.Length + " stops (" + top + ", " + second + ", " + bottom + ")" + (none ? "" : ", but one off the list was skipped") + ".");
			Check(skips, "one of them is skipped with its button, and pressed again it isn't.");
			foreach (double d in Press(AcceptStation)) yield return d;
			yield return 0.4;
			w = Told();
			Check(On(0) && w != null && w.Line.Length > 0 && w.To.Length > 0 && (signs ? VrProgram.FromPlugin : true) && (startsAt > at ? w.Stop == its[0] : w.Stop.Length > 0 || !signs && !follows), "the program is what the signs say: " + (w == null ? "nothing" : Says(w)) + Now());
			DisplayPicture(train, "tod-set");
			if (!signs) yield break;
			// the plugin gives up on where the train is (this route calls a stop something else): its line stays, the next stop is the game's
			VrRouteSystem.PutStatus(train, "Inactive");
			VrProgram.Update(train, 0.3);
			VrSignWords given = VrProgram.Words;
			VrRouteSystem.PutStatus(train, "Active");
			VrProgram.Update(train, 0.3);
			Check(VrProgram.FromPlugin && given.Line == w.Line && given.To.SequenceEqual(w.To) && here.Contains(given.Stop), "and they keep it where the plugin loses track of the stops: " + Says(given) + ".");
			Settled(train);
			SignPictures(train, "-set");
		}
	}
}
