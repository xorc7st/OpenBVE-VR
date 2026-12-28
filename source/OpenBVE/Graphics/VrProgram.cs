// OpenBVE VR: the New Technology Trains' programs (DESIGN §17.54): what their signs say, and where that comes from.
//
// These trains' signs show the program the crew sets on the operator display. On the R142As and the R211A they stayed dark: their
// own plugins, which light them, don't run here (the R142's does, for the display: VrTod), and they knew only what a key was pressed
// for. Now each kind of sign is one picture, drawn as the train goes (VrSignDrawing, VrLivePicture), and it shows, in this order:
//   - what the R142's route system has running, once it's set on the display (the R142As: lines 1 to 6);
//   - what was set on our own pages (VrTodDrawing), on a train with a list of its own (the R211A: the lettered lines);
//   - this route's own: its line and how it goes from the route file's name, its last stop. So the signs are right before anybody
//     sets anything. The next stop is the game's.
//
// vr.xml:
// <ProgramSign look part state>  signs to light: in every car, the parts whose files' names have `part` in them ("Side LED/").
//                                look: what's drawn on them (VrSignDrawing.Looks), by the plate's materials, parted by ";".
//                                state: which of the part's own pictures has the plate to use (0 if not given).
//   (`part` can have "*" in it: LEDs/Side/*/Lines/.) For signs made of layers, one picture on another (the R160A's, DESIGN §17.58):
//                                hide: the other layers, parts like `part` parted by ";", which are switched off; leave: which of
//                                those stay.
//                                rows, every: the look has rows, shown in turn, each for so many seconds (the plate shows all of
//                                its own picture; the R142A's and R211A's own parts move over theirs by themselves).
//                                only: just the plate's faces drawn with these pictures ("a.png;b.png") get it.
//                                own="1": the part keeps its own say on whether it shows (front signs: only the train's ends).
// <ProgramFront part control>    a front sign with a model for each line, called after it ("6x.b3d"): vrstate[control] picks one.
// <ProgramRoute line diamond from to by>  one of the train's own list of programs; to and by in capitals, in parts by "|".
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using LibRender2.Trains;
using OpenBveApi.Colors;
using OpenBveApi.FunctionScripting;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Trains;
using RouteManager2.Stations;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrProgram
	{
		/// <summary>A program: a line, where it goes, and how.</summary>
		internal sealed class Run
		{
			internal string Code = "", Line = "", From = "";
			internal bool Diamond;
			internal string[] To = new string[0], By = new string[0];
			internal string Says => (Line.Length > 0 ? (Diamond ? "<" + Line + ">" : Line) + " to " : "to ") + string.Join(" ", To) + (By.Length > 0 ? " (" + string.Join(", ", By) + ")" : "");
		}

		internal sealed class Sign
		{
			internal int Car;
			internal AnimatedObject Part;
			internal string[] Looks;
			/// <summary>It keeps its own say on whether it shows; only some of the plate's faces have our picture.</summary>
			internal bool Own, Some;
			/// <summary>Which of the part's states has our picture.</summary>
			internal int State;
			internal bool Shows => Part.CurrentState == State;
		}

		/// <summary>The train's own list (its kit's), this route's own program, and the one set on our pages (null: none).</summary>
		internal static readonly List<Run> List = new List<Run>();
		internal static Run Own, Set;
		/// <summary>The signs it lights, and the front signs that have a model for each line.</summary>
		internal static readonly List<Sign> Signs = new List<Sign>();
		internal static readonly List<AnimatedObject> Fronts = new List<AnimatedObject>();
		/// <summary>The layers of such signs that were switched off.</summary>
		internal static readonly List<AnimatedObject> Hidden = new List<AnimatedObject>();
		/// <summary>One picture for each kind of sign, by its look's name.</summary>
		internal static readonly Dictionary<string, VrLivePicture> Pictures = new Dictionary<string, VrLivePicture>();
		/// <summary>What the signs say now.</summary>
		internal static VrSignWords Words = new VrSignWords();
		/// <summary>The R142's route system has one running, and the signs follow it.</summary>
		internal static bool FromPlugin;
		/// <summary>The stations this train stops at (their numbers in the route), and their names as the signs write them.</summary>
		internal static int[] Stops = new int[0];
		private static string[] names = new string[0];

		private static TrainBase builtFor;
		private static double clock;
		private static int frontControl = -1;
		private static string[] frontFiles;

		internal static void Reset()
		{
			foreach (VrLivePicture p in Pictures.Values) p.Drop();
			Pictures.Clear();
			page?.Drop();
			boxes?.Drop();
			page = boxes = null;
			Pages = false;
			buttons.Clear();
			List.Clear();
			Signs.Clear();
			Fronts.Clear();
			Hidden.Clear();
			Own = Set = chosen = null;
			Words = new VrSignWords();
			FromPlugin = MapsOff = false;
			VrRouteSystem.Reset();
			Stops = new int[0];
			names = new string[0];
			builtFor = null;
			if (frontControl >= 0) VrVariables.State[frontControl] = 0.0;
			frontControl = -1;
			frontFiles = null;
			VrVariables.State[PageControl] = -1.0;
			down = "";
			screenWas = -1;
			loading = 0.0;
			pick = row = 0;
		}

		// ---- the kit ----

		private static IEnumerable<AnimatedObject> Showing(TrainBase train, int car, string within)
		{
			string[] pieces = within.Replace('\\', '/').Split('*');
			return VrRollsign.Parts(train, car).Where(o => o.StateFiles != null && o.StateFiles.Any(f => f != null && Has(f.Replace('\\', '/'), pieces)));
		}

		/// <summary>The pieces are in it, in that order.</summary>
		private static bool Has(string file, string[] pieces)
		{
			int at = 0;
			foreach (string p in pieces)
			{
				int found = file.IndexOf(p, at, StringComparison.OrdinalIgnoreCase);
				if (found < 0) return false;
				at = found + p.Length;
			}
			return true;
		}

		/// <summary>&lt;ProgramSign&gt;: the plates of one kind of sign get its picture.</summary>
		internal static void Configure(TrainBase train, XmlElement e)
		{
			string[] looks = e.GetAttribute("look").Split(';').Select(l => l.Trim()).ToArray();
			foreach (string l in looks) if (!VrSignDrawing.Looks.ContainsKey(l)) throw new ArgumentException("there's no look called " + l);
			string within = e.GetAttribute("part"), only = e.GetAttribute("only");
			int state = (int)VrCabKit.Num(e, "state", 0.0), found = 0, twice = 0, hidden = 0, rows = Math.Max(1, (int)VrCabKit.Num(e, "rows", 1.0));
			double every = VrCabKit.Num(e, "every", 2.0);
			bool own = e.GetAttribute("own") == "1";
			string[] Names(string of) => e.GetAttribute(of).Split(';').Select(n => n.Trim()).Where(n => n.Length > 0).ToArray();
			string[] hide = Names("hide"), leave = Names("leave");
			if (every < 0.1) throw new ArgumentException("every has to be 0.1 or more");
			Dictionary<StaticObject, StaticObject> made = new Dictionary<StaticObject, StaticObject>();
			for (int c = 0; c < train.Cars.Length; c++)
			{
				List<Vector3> at = new List<Vector3>();
				foreach (AnimatedObject o in Showing(train, c, within).ToArray())
				{
					ObjectState s = o.States[Math.Min(state, o.States.Length - 1)];
					StaticObject plate = s?.Prototype;
					if (plate?.Mesh?.Vertices == null || plate.Mesh.Vertices.Length == 0 || plate.Mesh.Materials == null) continue;
					ObjectType type = train.Cars[c].CarSections[CarSectionType.Exterior].Type;
					Vector3 middle = Vector3.Zero;
					foreach (VertexTemplate v in plate.Mesh.Vertices) middle += v.Coordinates / plate.Mesh.Vertices.Length;
					if (at.Any(p => (p - middle).Norm() < 0.01))
					{
						// the same sign a second time, in the same place (some of the R211A's cars): one is enough
						o.StateFunction = new FunctionScript(Program.CurrentHost, "0 - 1", true);
						o.Initialize(-1, type, false);
						twice++;
						continue;
					}
					at.Add(middle);
					if (!made.TryGetValue(plate, out StaticObject lit)) made[plate] = lit = Lit(plate, looks, only, rows);
					if (lit == null) continue; // (nothing on it is drawn with those pictures)
					if (own)
					{
						// (its other looks stay as they are, so its own function still picks among them: none, on a car in the middle)
						o.States = (ObjectState[])o.States.Clone();
						o.States[Math.Min(state, o.States.Length - 1)] = new ObjectState(lit, s.Translation);
					}
					else
					{
						o.StateFiles = new[] { o.StateFiles[Math.Min(state, o.StateFiles.Length - 1)] };
						o.States = new[] { new ObjectState(lit, s.Translation) };
					}
					if (!own) o.StateFunction = null;
					if (rows > 1)
					{
						o.TextureShiftXFunction = null;
						o.TextureShiftYFunction = new FunctionScript(Program.CurrentHost, string.Format(CultureInfo.InvariantCulture, "floor[mod[time / {0:0.0##}, {1}]] / {1}", every, rows), true);
						o.TextureShiftYDirection = new Vector2(0.0, 1.0);
					}
					// (a part whose picture moves over it is drawn as it comes: nothing about its picture is looked up beforehand)
					if (o.TextureShiftXFunction == null && o.TextureShiftYFunction == null) o.TextureShiftYFunction = new FunctionScript(Program.CurrentHost, "0", true);
					o.Initialize(0, type, false);
					Signs.Add(new Sign { Car = c, Part = o, Looks = looks, Own = own, State = own ? Math.Min(state, o.States.Length - 1) : 0, Some = only.Length > 0 });
					found++;
				}
				if (at.Count == 0) continue;
				foreach (AnimatedObject o in hide.SelectMany(h => Showing(train, c, h)).Distinct().Except(leave.SelectMany(l => Showing(train, c, l))).ToArray())
				{
					if (Signs.Exists(s => s.Part == o)) continue;
					o.StateFunction = new FunctionScript(Program.CurrentHost, "0 - 1", true);
					o.Initialize(-1, train.Cars[c].CarSections[CarSectionType.Exterior].Type, false);
					Hidden.Add(o);
					hidden++;
				}
			}
			// (none: another train with this cab, whose signs are other files)
			Log("program signs: " + (found == 0 ? "no car of this train has a part from " + within + "; left out." : found + " " + within + " part(s) show " + string.Join(" and ", looks) + (twice > 0 ? " (" + twice + " more in the same places are left out)" : "") + (hidden > 0 ? "; " + hidden + " layer(s) over them are switched off" : "") + "."));
		}

		/// <summary>The plate with our pictures on it instead of its own, lit from within. With `only`, just what is drawn with those
		/// pictures (null: nothing is); with rows, a row of the picture at a time.</summary>
		private static StaticObject Lit(StaticObject plate, string[] looks, string only, int rows)
		{
			StaticObject o = (StaticObject)plate.Clone();
			Func<ushort, bool> uses = VrCabLift.DrawnWith(o.Mesh, only) ?? (m => true);
			if (!o.Mesh.Materials.Where((m, i) => uses((ushort)i)).Any()) return null;
			if (rows > 1)
			{
				HashSet<int> ours = new HashSet<int>();
				foreach (MeshFace f in o.Mesh.Faces) if (uses(f.Material)) foreach (MeshFaceVertex v in f.Vertices) ours.Add(v.Index);
				foreach (int i in ours)
				{
					Vector2 uv = o.Mesh.Vertices[i].TextureCoordinates;
					o.Mesh.Vertices[i].TextureCoordinates = new Vector2(uv.X, uv.Y / rows);
				}
			}
			for (int m = 0; m < o.Mesh.Materials.Length; m++)
			{
				if (!uses((ushort)m)) continue;
				VrSignDrawing.Look look = VrSignDrawing.Looks[looks[Math.Min(m, looks.Length - 1)]];
				string name = looks[Math.Min(m, looks.Length - 1)];
				if (!Pictures.TryGetValue(name, out VrLivePicture p)) Pictures[name] = p = new VrLivePicture(name, look.Width, look.Height);
				o.Mesh.Materials[m].DaytimeTexture = p.Texture;
				o.Mesh.Materials[m].NighttimeTexture = null;
				o.Mesh.Materials[m].EmissiveColor = Color32.White;
				o.Mesh.Materials[m].Flags |= MaterialFlags.Emissive;
			}
			return o;
		}

		/// <summary>&lt;ProgramFront&gt;</summary>
		internal static void Front(TrainBase train, XmlElement e)
		{
			int control = (int)VrCabKit.Num(e, "control", -1.0);
			if (!VrCabKit.InRange(e, control)) return;
			for (int c = 0; c < train.Cars.Length; c++)
			{
				foreach (AnimatedObject o in Showing(train, c, e.GetAttribute("part")))
				{
					string[] files = o.StateFiles.Select(f => f == null ? "" : Path.GetFileNameWithoutExtension(f.Replace('\\', '/'))).ToArray(); // (a state can have no file)
					if (frontFiles != null && !files.SequenceEqual(frontFiles)) continue;
					frontFiles = files;
					o.StateFunction = new FunctionScript(Program.CurrentHost, "vrstate[" + control.ToString(CultureInfo.InvariantCulture) + "]", true);
					o.Initialize(0, train.Cars[c].CarSections[CarSectionType.Exterior].Type, false);
					Fronts.Add(o);
				}
			}
			if (Fronts.Count == 0)
			{
				Log("program signs: no car of this train has a front sign from " + e.GetAttribute("part") + "; left out.");
				return;
			}
			frontControl = control;
			VrVariables.State[control] = FrontFor(Words);
			Log("program signs: " + Fronts.Count + " front sign(s) with " + frontFiles.Length + " models.");
		}

		/// <summary>The front sign's model for this program: the line's, or the dark one.</summary>
		private static int FrontFor(VrSignWords w)
		{
			if (frontFiles == null) return 0;
			int at = w.Dark || w.Line.Length == 0 ? -1 : Array.FindIndex(frontFiles, f => string.Equals(f, w.Line + (w.Diamond ? "x" : ""), StringComparison.OrdinalIgnoreCase));
			if (at < 0) at = Array.FindIndex(frontFiles, f => string.Equals(f, "Blank", StringComparison.OrdinalIgnoreCase));
			return Math.Max(0, at);
		}
		/// <summary>The name of the model the front signs show ("6x"), for the self-test.</summary>
		internal static string FrontShows => frontFiles == null ? "" : frontFiles[Math.Max(0, Math.Min(frontFiles.Length - 1, (int)VrVariables.State[frontControl]))];

		/// <summary>&lt;ProgramRoute&gt;</summary>
		internal static void Route(XmlElement e)
		{
			string[] Parts(string name) => e.GetAttribute(name).Split('|').Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
			Run r = new Run { Line = e.GetAttribute("line").Trim(), Diamond = e.GetAttribute("diamond") == "1", From = e.GetAttribute("from").Trim(), To = Parts("to"), By = Parts("by") };
			if (r.Line.Length == 0 || r.To.Length == 0) throw new ArgumentException("a <ProgramRoute> needs a line and where it goes");
			r.Code = r.Line + (List.Count(l => l.Line == r.Line) + 1).ToString("000", CultureInfo.InvariantCulture);
			List.Add(r);
		}

		/// <summary>After the kit has been read. Once a train.</summary>
		internal static void Build(TrainBase train)
		{
			if (train == null || train == builtFor) return;
			builtFor = train;
			if (Signs.Count == 0 && Fronts.Count == 0) return;
			List<int> all = new List<int>(), real = new List<int>();
			for (int i = 0; i < Program.CurrentRoute.Stations.Length; i++)
			{
				RouteStation s = Program.CurrentRoute.Stations[i];
				if (s == null || s.Dummy || !s.StopsHere(train)) continue;
				all.Add(i);
				if (s.OpenLeftDoors || s.OpenRightDoors) real.Add(i); // (a signal to wait at or a yard track has no doors to open)
			}
			Stops = (real.Count > 0 ? real : all).ToArray();
			names = Stops.Select(i => VrSignDrawing.Name(Program.CurrentRoute.Stations[i].Name)).ToArray();
			Own = OfRoute(Path.GetFileNameWithoutExtension(Loading.CurrentRouteFile ?? ""), names, List);
			Log("program: this route's own is " + (Own.To.Length > 0 ? Own.Says : "none (nowhere to stop)") + ", " + Stops.Length + " stops; " + List.Count + " more in the train's list.");
			if (List.Count > 0 && VrTod.Configured && VrTod.From != null) MakePages(train);
			clock = 1.0;
		}

		// ---- this route's own ----

		private static readonly Regex AfterName = new Regex(@"\b(?:NYCTA|NYCT|MTA|IRT|BMT|IND)\b[\s\-]*([1-7A-GJLMNQRSWZ])(?=[\s\-\[\(<]|$)"), Bracketed = new Regex(@"([\(<])([1-7A-GJLMNQRSWZ])[\)>]"),
			First = new Regex(@"^([1-7A-GJLMNQRSWZ])(?=[\s\-\[\(<]|$)"), Express = new Regex(@"^\s*EXP(RESS)?\b", RegexOptions.IgnoreCase), Way = new Regex(@"\b(EXP|EXPRESS|LCL|LOCAL|VIA)\b");

		private static readonly Dictionary<string, string[]> Usual = new Dictionary<string, string[]>
		{
			{ "1", new[] { "7 AV LOCAL" } }, { "2", new[] { "7 AV EXPRESS" } }, { "3", new[] { "7 AV EXPRESS" } }, { "4", new[] { "LEXINGTON AV EXPRESS" } }, { "5", new[] { "LEXINGTON AV EXPRESS" } },
			{ "6", new[] { "LEXINGTON AV LOCAL", "PELHAM LOCAL" } }, { "7", new[] { "FLUSHING LOCAL" } }, { "S", new[] { "SHUTTLE" } }
		};

		/// <summary>A route's own program, from its file's name ("NYCT-A 207 St to Coney Island (8 Av EXP) (Via West End)") and its
		/// stops; in the words the list has for the same place, if it's there.</summary>
		internal static Run OfRoute(string name, string[] stops, List<Run> list)
		{
			Run r = new Run();
			if (stops.Length == 0) return r;
			Match m = AfterName.Match(name);
			if (m.Success) r.Line = m.Groups[1].Value;
			else if ((m = Bracketed.Match(name)).Success)
			{
				r.Line = m.Groups[2].Value;
				r.Diamond = m.Groups[1].Value == "<";
			}
			else if ((m = First.Match(name)).Success) r.Line = m.Groups[1].Value;
			else if (name.IndexOf("Shuttle", StringComparison.OrdinalIgnoreCase) >= 0) r.Line = "S";
			if (r.Line == "6" || r.Line == "7") r.Diamond |= Express.IsMatch(name.Substring(m.Index + m.Length));
			else if (r.Line == "F") r.Diamond |= name.IndexOf("Culver EXP", StringComparison.OrdinalIgnoreCase) >= 0;
			else r.Diamond = false;
			// how it goes: "(8 Av EXP)", or "[CI To 179 - Culver EXP - 6 Av LCL]"
			List<string> by = new List<string>();
			foreach (Match b in Regex.Matches(name, @"[\(\[]([^\)\]]*)[\)\]]"))
			{
				foreach (string piece in Regex.Split(b.Groups[1].Value, @"\s+-\s+"))
				{
					string p = Regex.Replace(piece.Trim(), @"\s+", " ").ToUpperInvariant();
					if (!Way.IsMatch(p) || p.IndexOf(' ') < 0 || p.Length > 24) continue;
					p = Regex.Replace(Regex.Replace(Regex.Replace(p, @"\bEXP\b", "EXPRESS"), @"\bLCL\b", "LOCAL"), @"\bBWAY\b", "BROADWAY");
					if (by.Count < 2 && !by.Contains(p)) by.Add(p);
				}
			}
			string last = stops[stops.Length - 1];
			HashSet<string> words = WordsIn(last);
			bool There(Run l) => WordsIn(string.Join(" ", l.To)).IsSubsetOf(words);
			Run same = list.Find(l => l.Line == r.Line && l.Diamond == r.Diamond && There(l)) ?? list.Find(l => l.Line == r.Line && There(l)), place = same ?? list.Find(There);
			r.Code = r.Line + "000";
			r.From = stops[0];
			r.To = place != null ? place.To : new[] { last.ToUpperInvariant() };
			r.By = by.Count > 0 ? by.ToArray() : same != null ? same.By : Usual.TryGetValue(r.Line, out string[] usual) ? usual : new string[0];
			return r;
		}

		private static HashSet<string> WordsIn(string name) => new HashSet<string>(name.ToUpperInvariant().Split(new[] { ' ', '-', '/' }, StringSplitOptions.RemoveEmptyEntries));

		// ---- where the train is ----

		/// <summary>The stop to announce (its place in Stops, -1: there are none) and whether the train stands there.</summary>
		private static int Next(TrainBase train, out bool here)
		{
			int at = train.Station >= 0 && train.StationState != TrainStopState.Completed ? Array.IndexOf(Stops, train.Station) : -1;
			here = at >= 0 && train.StationState == TrainStopState.Boarding;
			if (at >= 0) return at;
			int last = train.LastStation, next = Array.FindIndex(Stops, s => s > last);
			if (next >= 0 || Stops.Length == 0) return next;
			here = true; // it has done its last one
			return Stops.Length - 1;
		}

		private static VrSignWords Read(TrainBase train)
		{
			int minute = (int)Math.Floor(Program.CurrentRoute.SecondsSinceMidnight / 60.0) % 1440;
			VrSignWords w = new VrSignWords { Minute = minute < 0 ? minute + 1440 : minute };
			bool stops = false;
			FromPlugin = !Pages && VrTod.PluginSwapped && VrRouteSystem.Reads(train, w, out stops);
			if (stops) return w;
			if (!FromPlugin)
			{
				Run r = Set ?? Own;
				if (r == null || r.To.Length == 0) return w;
				w.Line = r.Line;
				w.Diamond = r.Diamond;
				w.To = r.To;
				w.By = r.By;
			}
			int next = Next(train, out bool here);
			if (next < 0) return w;
			w.Stop = names[next];
			w.Here = here;
			w.Last = next == Stops.Length - 1;
			w.Further = names.Skip(next + 1).ToArray();
			return w;
		}

		// ---- every frame ----

		internal static void Update(TrainBase train, double dt)
		{
			if (train == null || train != builtFor || Signs.Count == 0 && Fronts.Count == 0) return;
			clock += dt;
			if (clock >= 0.25)
			{
				clock = 0.0;
				Refresh(train);
			}
			bool did = false;
			foreach (VrLivePicture p in Pictures.Values) did |= p.Keep(!did);
			if (Pages) Display(train, dt, did);
		}

		/// <summary>Has the signs say what is so now.</summary>
		private static void Refresh(TrainBase train)
		{
			VrSignWords w = Read(train);
			if (w.KeyRun != Words.KeyRun) Log("signs: " + (w.Dark ? "dark" : new Run { Line = w.Line, Diamond = w.Diamond, To = w.To, By = w.By }.Says) + (FromPlugin ? ", from the display." : "."));
			Words = w;
			if (frontControl >= 0) VrVariables.State[frontControl] = FrontFor(w);
			foreach (KeyValuePair<string, VrLivePicture> p in Pictures)
			{
				VrSignDrawing.Look look = VrSignDrawing.Looks[p.Key];
				VrSignWords says = MapsOff && IsMap(p.Key) ? new VrSignWords() : w;
				p.Value.Ask(look.Key(says), () => look.Draw(says));
			}
		}

		// ---- our own pages on the operator display ----

		/// <summary>This train has them: a list of its own, and the R142's display.</summary>
		internal static bool Pages;
		/// <summary>The strip maps were turned off on them.</summary>
		internal static bool MapsOff;
		internal static bool IsMap(string look) => look.EndsWith("-map", StringComparison.Ordinal);
		/// <summary>How long a route takes to set (s).</summary>
		internal const double Setting = 8.0;
		/// <summary>vrstate[] that shows them: -1 not at all, 0 what goes in the operating screen's boxes, 1 a whole page.</summary>
		private const int PageControl = 226;

		/// <summary>Two pictures, so that neither place ever shows the other's: a whole page, and what goes in the boxes.</summary>
		private static VrLivePicture page, boxes;
		private static readonly Dictionary<TouchElement, VrTodDrawing.Button> buttons = new Dictionary<TouchElement, VrTodDrawing.Button>();
		/// <summary>The button a finger is on, and for how long.</summary>
		private static string down = "";
		private static double held;
		private static int screenWas = -1;
		/// <summary>The line and the route picked, the route being set and how long that still takes.</summary>
		private static int pick, row;
		private static Run chosen;
		private static double loading;
		private static double far, sinceWords;
		private static int feet;

		/// <summary>The lines to pick from: the list's, and this route's own first if it's another.</summary>
		internal static string[] Lines => List.Select(r => r.Line).Concat(new[] { Own.Line }).Where(l => l.Length > 0).Distinct().OrderBy(l => l, StringComparer.Ordinal).ToArray();
		/// <summary>A line's routes: this one's own first, if it's on that line (or on none).</summary>
		internal static Run[] Routes(string line) => (Own.To.Length > 0 && (Own.Line == line || Own.Line.Length == 0) ? new[] { Own } : new Run[0]).Concat(List.Where(r => r.Line == line)).ToArray();
		internal static string Picked => Lines[pick];

		private static CarSection Cab(TrainBase train) => train.Cars[train.DriverCar].CarSections.TryGetValue(CarSectionType.Interior, out CarSection cab) && cab.Groups != null ? cab : null;

		private static void MakePages(TrainBase train)
		{
			CarSection cab = Cab(train);
			if (cab == null) return;
			Vector3 corner = VrTod.From[0], across = VrTod.From[1] - corner, up = VrTod.From[2] - corner;
			// the R142's touch zones that lie on our buttons do what those do; the others of these screens do nothing
			Matrix4D back = Matrix4D.Invert(VrTod.Place);
			int ours = 0;
			foreach (int screen in new[] { 0, 1, 2, 6 })
			{
				if (screen + 1 >= cab.Groups.Length || cab.Groups[screen + 1]?.TouchElements == null) continue;
				List<TouchElement> zones = new List<TouchElement>();
				foreach (TouchElement z in cab.Groups[screen + 1].TouchElements)
				{
					Matrix4D m = z.Element.States[0].Translation * back;
					Vector3 p = new Vector3(m.Row3.X, m.Row3.Y, -m.Row3.Z) - corner;
					VrTodDrawing.Button b = VrTodDrawing.At(screen, Vector3.Dot(p, across) / across.NormSquared() * VrTodDrawing.Width, (1.0 - p.Y / up.Y) * VrTodDrawing.Height);
					if (b == null)
					{
						if (screen == 0 && z.JumpScreenIndex != 3) zones.Add(z); // the time's setup and the messages: the R142's own (not the stations' page: that's for its programs)
						continue;
					}
					TouchElement mine = new TouchElement(z.Element, b.Goes, z.SoundIndices, new int[0]);
					zones.Add(mine);
					buttons[mine] = b;
					ours++;
				}
				cab.Groups[screen + 1].TouchElements = zones.ToArray();
			}
			page = new VrLivePicture("tod", VrTodDrawing.Width, VrTodDrawing.Height);
			boxes = new VrLivePicture("tod-boxes", VrTodDrawing.Width, VrTodDrawing.Height);
			// between the R142's pages (up to 0.5 mm over the glass's back) and its glass (1 mm)
			StaticObject Sheet(System.Drawing.Rectangle[] areas, VrLivePicture shows)
			{
				StaticObject o = new StaticObject(Program.CurrentHost) { Dynamic = true };
				List<VertexTemplate> v = new List<VertexTemplate>();
				List<MeshFace> f = new List<MeshFace>();
				foreach (System.Drawing.Rectangle a in areas)
				{
					int n = v.Count;
					foreach (System.Drawing.Point c in new[] { new System.Drawing.Point(a.Left, a.Top), new System.Drawing.Point(a.Right, a.Top), new System.Drawing.Point(a.Right, a.Bottom), new System.Drawing.Point(a.Left, a.Bottom) })
					{
						double x = c.X / (double)VrTodDrawing.Width, y = c.Y / (double)VrTodDrawing.Height;
						v.Add(new Vertex(corner + across * x + up * (1.0 - y) + new Vector3(0.0, 0.0, -0.0007), new Vector2(x, y)));
					}
					MeshFace face = new MeshFace(new[] { n, n + 1, n + 2, n + 3 });
					face.Flags |= FaceFlags.Face2Mask;
					for (int i = 0; i < 4; i++) face.Vertices[i].Normal = new Vector3(0.0, 0.0, -1.0);
					f.Add(face);
				}
				o.Mesh.Vertices = v.ToArray();
				o.Mesh.Faces = f.ToArray();
				o.Mesh.Materials = new[] { new MeshMaterial { Color = Color32.White, EmissiveColor = Color32.White, Flags = MaterialFlags.Emissive, DaytimeTexture = shows.Texture } };
				LibRender2.VAOExtensions.CreateOrUpdateVAO(o.Mesh, true, Program.Renderer.DefaultShader.VertexLayout, Program.Renderer);
				return o;
			}
			AnimatedObject sheet = new AnimatedObject(Program.CurrentHost)
			{
				States = new[] { new ObjectState(Sheet(VrTodDrawing.Boxes, boxes), VrTod.Place), new ObjectState(Sheet(VrTodDrawing.Whole, page), VrTod.Place) }, CurrentState = 0, StateFiles = new[] { "vr-todpage", "vr-todpage" },
				StateFunction = new FunctionScript(Program.CurrentHost, "vrstate[" + PageControl.ToString(CultureInfo.InvariantCulture) + "]", true)
			};
			VrCabKit.AddTo(train, -1, new List<AnimatedObject> { sheet });
			Pages = true;
			Log("program: the display has our pages for the lines " + string.Join(" ", Lines) + " (" + ours + " buttons).");
		}

		/// <summary>A finger goes onto a touch zone of the display (VrCabTouch).</summary>
		internal static void Press(TouchElement zone)
		{
			if (!buttons.TryGetValue(zone, out VrTodDrawing.Button b)) return;
			down = b.Name;
			held = 0.0;
			sinceWords = 1.0;
			Move();
		}

		/// <summary>UP and DOWN: the next line (A, B, C), or the row above and below.</summary>
		private static void Move()
		{
			int by = down == VrTodDrawing.Up ? 1 : down == VrTodDrawing.DownOne ? -1 : 0;
			if (by == 0) return;
			sinceWords = 1.0;
			if (screenWas == 1) pick = (pick + by + Lines.Length) % Lines.Length;
			else if (screenWas == 2) row = Math.Max(0, Math.Min(Routes(Picked).Length - 1, row - by));
		}

		/// <summary>The finger comes off it: a tap, or slid off its edge.</summary>
		internal static void Lift(CarBase car, TouchElement zone, bool tap)
		{
			if (!buttons.TryGetValue(zone, out VrTodDrawing.Button b)) return;
			down = "";
			sinceWords = 1.0;
			if (!tap || car == null) return;
			// (as the R142's own buttons do, when the finger comes off)
			if (car.Sounds.Plugin.TryGetValue(0, out SoundManager.CarSound beep) && beep?.Buffer != null) beep.Play(car, false);
			if (b.Name == VrTodDrawing.Accept) row = 0;
			else if (b.Name == VrTodDrawing.Maps) { MapsOff = !MapsOff; clock = 1.0; }
			else if (b.Name == VrTodDrawing.Set)
			{
				Run[] routes = Routes(Picked);
				chosen = row < routes.Length ? routes[row] : null;
			}
		}

		/// <summary>A program is set at once (self-test).</summary>
		internal static void Choose(Run r)
		{
			Set = r == Own ? null : r;
			Log("program set: " + r.Code + ", " + r.Says + ".");
			clock = 1.0;
		}

		private static void Display(TrainBase train, double dt, bool busy)
		{
			CarSection cab = Cab(train);
			if (cab == null) return;
			int screen = cab.CurrentAdditionalGroup;
			if (screen != screenWas)
			{
				if (screen == 1 && screenWas == 0) pick = Math.Max(0, Array.IndexOf(Lines, (Set ?? Own).Line));
				loading = screen == 6 && chosen != null ? Setting : 0.0;
				if (screen != 6) chosen = null; // (left it before it was set: it isn't)
				down = "";
				screenWas = screen;
				sinceWords = 1.0;
			}
			if (loading > 0.0 && (loading -= dt) <= 0.0)
			{
				loading = 0.0;
				Choose(chosen);
				VrCabTouch.SwitchScreen(cab, 0);
				screen = screenWas = 0;
				chosen = null;
				sinceWords = 1.0;
			}
			if (down.Length > 0 && (held += dt) > 0.5)
			{
				held -= 0.18; // held on UP or DOWN, it goes on
				Move();
			}
			busy |= boxes.Keep(!busy);
			page.Keep(!busy);
			// (a page's picture comes a frame or two after the touch: until then the page before stays, or the R142's own below)
			bool ours = screen >= 0 && screen <= 2 || screen == 6, there = page.Shown != null && page.Shown[0] - '0' == screen;
			VrVariables.State[PageControl] = !ours ? -1.0 : screen == 0 ? boxes.Shown == null ? -1.0 : 0.0 : there || VrVariables.State[PageControl] == 1.0 ? 1.0 : -1.0;
			far += dt;
			if (!ours || (sinceWords += dt) < 0.1) return;
			sinceWords = 0.0;
			VrTodWords w = new VrTodWords { Page = screen, Down = screen == 0 ? "" : down };
			if (screen == 0)
			{
				Run r = Set ?? Own;
				int next = Next(train, out bool here);
				w.Code = r.Code;
				w.Line = r.Line;
				w.Diamond = r.Diamond;
				w.To = r.To;
				if (next >= 0)
				{
					w.Next = names[next];
					if (next > 0) w.Previous = names[next - 1];
					if (far > 0.4)
					{
						far = 0.0;
						double left = here ? 0.0 : Math.Max(0.0, Program.CurrentRoute.Stations[Stops[next]].GetStopPosition(train) - train.FrontCarTrackPosition) * 3.28084;
						int step = left > 1000.0 ? 50 : 10;
						feet = (int)Math.Round(left / step) * step;
					}
					w.Feet = feet;
				}
			}
			else if (screen == 1 || screen == 2)
			{
				w.Pick = Picked;
				w.MapsOff = MapsOff;
				if (screen == 2)
				{
					w.Rows = Routes(Picked).Select(r => new[] { r.Code, r.From, VrSignDrawing.Small(string.Join(" ", r.To)), r == Own ? "THIS ROUTE" : (r.Diamond ? "<" + r.Line + "> " : "") + string.Join(", ", r.By) }).ToArray();
					w.Row = row;
				}
			}
			VrLivePicture on = screen == 0 ? boxes : page;
			on.Ask(w.Key, () => VrTodDrawing.Draw(w));
			if (on.Drawing != null && on.Drawing != w.Key) sinceWords = 1.0; // (it was busy with the last one)
		}

		/// <summary>The name of our button on a touch zone, or null (self-test).</summary>
		internal static string ButtonOf(TouchElement zone) => buttons.TryGetValue(zone, out VrTodDrawing.Button b) ? b.Name : null;

		/// <summary>What the display shows of ours: the operating screen's boxes, or a whole page (self-test).</summary>
		internal static VrLivePicture Page => screenWas == 0 ? boxes : page;

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: " + what);
	}
}
