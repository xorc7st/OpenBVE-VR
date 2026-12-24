// OpenBVE VR: a route's VR file, <route>.vr.xml (docs/route-vr-xml.md, DESIGN §17.33).
//
// RouteBuilder Studio writes a small XML file beside a route listing what on the route a player touches or must look
// at: the points (switches) the route has, conductor's (zebra) boards, which stations want no platform monitors, and
// "interactables" (punch boxes) with buttons that set points and show messages. Here:
//   - Read: before the route is parsed (the loading thread), when VR or the self-test is on. It also tells the route
//     parser which free object files to note the placement of (CurrentRoute.VrWatchedObjects), so a punch box's buttons
//     can sit exactly on its model.
//   - AfterRoute: once the route is in: each <Points> found among the route's switches, the boards added to the ones
//     found by file name (any of those within 2 m of a listed one dropped), station names checked.
//   - PlaceOf: where an interactable is in the world: its model's own placement when the route has it, else worked out
//     from rail, position, x, y and yaw the way Track.FreeObj does.
// Without a headset (and no /vrselftest) nothing is read: plain OpenBVE stays plain.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using OpenBveApi.Math;
using OpenBveApi.Routes;
using OpenBveApi.World;
using RouteManager2;
using RouteManager2.Tracks;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrRouteFile
	{
		/// <summary>A place on the route, as Track.FreeObj gives one (docs/route-vr-xml.md, "Places").</summary>
		internal sealed class Place
		{
			internal double Position;
			internal int Rail;
			internal double X, Y, Yaw;
			/// <summary>The model the route puts there (VrPlacedObject.Key), or empty.</summary>
			internal string Object = "";
		}

		internal sealed class PointsDef
		{
			internal string Name = "";
			internal double Position;
			internal int Rail, Branch = -1;
			internal bool Trailing;
			/// <summary>The route's switch these are, or Guid.Empty if none was found.</summary>
			internal Guid Switch = Guid.Empty;
		}

		internal enum ActionKind { SetPoints, Message }

		internal sealed class ActionDef
		{
			internal ActionKind Kind;
			internal string Name = "", Text = "";
			internal bool Reverse;
		}

		internal sealed class ButtonDef
		{
			internal string Id = "", Label = "";
			internal Vector3 At;
			internal double Size = 0.04;
			internal Vector3 Push = new Vector3(0, 0, 1);
			internal int R = 0xF4, G = 0xF1, B = 0xE8;
			internal bool Latching, Lamp;
			internal readonly List<ActionDef> Actions = new List<ActionDef>();
		}

		internal sealed class InteractableDef
		{
			internal string Id = "", Name = "", Kind = "";
			internal Place At;
			internal readonly List<ButtonDef> Buttons = new List<ButtonDef>();
		}

		/// <summary>The file read for this route, or null.</summary>
		internal static string Source;
		internal static int Version;
		internal static readonly List<PointsDef> Points = new List<PointsDef>();
		internal static readonly List<Place> Boards = new List<Place>();
		internal static readonly List<InteractableDef> Interactables = new List<InteractableDef>();
		private static readonly Dictionary<int, string> stationMonitors = new Dictionary<int, string>();
		private static readonly Dictionary<int, string> stationNames = new Dictionary<int, string>();
		/// <summary>After AfterRoute: boards added from the file, and boards found by file name dropped as the same board.</summary>
		internal static int BoardsAdded, BoardsDropped, PointsFound;
		/// <summary>Problems found reading or applying the file (also in the log).</summary>
		internal static readonly List<string> Problems = new List<string>();

		internal static void Reset()
		{
			Source = null;
			Version = 0;
			Points.Clear();
			Boards.Clear();
			Interactables.Clear();
			stationMonitors.Clear();
			stationNames.Clear();
			Problems.Clear();
			BoardsAdded = BoardsDropped = PointsFound = 0;
		}

		/// <summary>The VR file for a route file: same folder and name, ".vr.xml" for the extension (any case), or null.</summary>
		internal static string FileFor(string routeFile)
		{
			if (string.IsNullOrEmpty(routeFile)) return null;
			try
			{
				string folder = Path.GetDirectoryName(routeFile);
				if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;
				string want = Path.GetFileNameWithoutExtension(routeFile) + ".vr.xml";
				foreach (string f in Directory.GetFiles(folder, "*.xml"))
				{
					if (string.Equals(Path.GetFileName(f), want, StringComparison.OrdinalIgnoreCase)) return f;
				}
			}
			catch (Exception ex)
			{
				Log("couldn't look for the route's VR file: " + ex.Message);
			}
			return null;
		}

		/// <summary>The loading thread, after Game.Reset and before the route is parsed.</summary>
		internal static void Read(string routeFile)
		{
			Reset();
			if (!VrRenderer.Requested && !VrSelfTest.Requested) return;
			string file = FileFor(routeFile);
			if (file == null) return;
			try
			{
				XmlDocument doc = new XmlDocument();
				doc.Load(file);
				XmlElement root = doc.DocumentElement;
				if (root == null || root.Name != "VrRoute")
				{
					Problem(Path.GetFileName(file) + " isn't a VR route file (no <VrRoute>); not used.");
					return;
				}
				Version = (int)Num(root, "version", 1);
				if (Version > 1) Log(Path.GetFileName(file) + " is format " + Version + "; this game reads format 1 and skips what it doesn't know.");
				Source = file;
				foreach (XmlNode node in root.ChildNodes)
				{
					if (!(node is XmlElement e)) continue;
					switch (e.Name)
					{
						case "Points":
							Points.Add(new PointsDef
							{
								Name = e.GetAttribute("name"), Position = Num(e, "position", double.NaN), Rail = (int)Num(e, "rail", 0),
								Branch = (int)Num(e, "branch", -1), Trailing = Bool(e, "trailing", false)
							});
							break;
						case "ConductorBoard":
							Boards.Add(PlaceFrom(e));
							break;
						case "Station":
						{
							int i = (int)Num(e, "index", -1);
							if (i < 0) { Problem("a <Station> without an index; skipped."); break; }
							if (e.HasAttribute("monitors")) stationMonitors[i] = e.GetAttribute("monitors").Trim().ToLowerInvariant();
							if (e.HasAttribute("name")) stationNames[i] = e.GetAttribute("name");
							break;
						}
						case "Interactable":
							Interactables.Add(ReadInteractable(e));
							break;
						default:
							Log(Path.GetFileName(file) + ": <" + e.Name + "> isn't known to this game; skipped.");
							break;
					}
				}
			}
			catch (Exception ex)
			{
				Problem("couldn't read " + Path.GetFileName(file) + ": " + ex.Message);
				Interactables.Clear();
				Boards.Clear();
				Points.Clear();
				return;
			}
			// the models whose placements the parser should note
			HashSet<string> watched = Program.CurrentRoute.VrWatchedObjects ?? (Program.CurrentRoute.VrWatchedObjects = new HashSet<string>());
			watched.Clear();
			foreach (InteractableDef i in Interactables)
			{
				if (i.At.Object.Length > 0) watched.Add(i.At.Object);
			}
			foreach (Place b in Boards)
			{
				if (b.Object.Length > 0) watched.Add(b.Object);
			}
			int buttons = 0;
			foreach (InteractableDef i in Interactables) buttons += i.Buttons.Count;
			Log(string.Format(CultureInfo.InvariantCulture, "route VR file {0} (format {1}): {2} points, {3} conductor's board(s), {4} interactable(s) with {5} button(s), {6} station setting(s).",
				Path.GetFileName(file), Version, Points.Count, Boards.Count, Interactables.Count, buttons, stationMonitors.Count));
		}

		private static InteractableDef ReadInteractable(XmlElement e)
		{
			InteractableDef d = new InteractableDef { Id = e.GetAttribute("id"), Name = e.GetAttribute("name"), Kind = e.GetAttribute("kind"), At = PlaceFrom(e) };
			if (d.Name.Length == 0) d.Name = d.Id.Length > 0 ? d.Id : "a punch box";
			foreach (XmlNode n in e.ChildNodes)
			{
				if (!(n is XmlElement b)) continue;
				if (b.Name != "Button")
				{
					Log("interactable " + d.Name + ": <" + b.Name + "> isn't known to this game; skipped.");
					continue;
				}
				ButtonDef bd = new ButtonDef
				{
					Id = b.GetAttribute("id"), Label = b.GetAttribute("label"),
					At = new Vector3(Num(b, "x", 0.0), Num(b, "y", 0.0), Num(b, "z", 0.0)),
					Size = Math.Max(0.01, Num(b, "size", 0.04)),
					Push = VrCabKit.Vec(b, "push", Vector3.Zero),
					Latching = Bool(b, "latching", false), Lamp = Bool(b, "lamp", false)
				};
				if (bd.Push.NormSquared() < 1e-9)
				{
					if (b.GetAttribute("push").Trim().Length > 0) Problem("button " + bd.Label + " of " + d.Name + ": push=\"" + b.GetAttribute("push") + "\" isn't a direction (three numbers with commas between); 0,0,1 is used.");
					bd.Push = new Vector3(0, 0, 1);
				}
				bd.Push = Vector3.Normalize(bd.Push);
				if (Colour(b.GetAttribute("colour"), out int r, out int g, out int bl)) { bd.R = r; bd.G = g; bd.B = bl; }
				foreach (XmlNode an in b.ChildNodes)
				{
					if (!(an is XmlElement a)) continue;
					switch (a.Name)
					{
						case "SetPoints":
							bd.Actions.Add(new ActionDef { Kind = ActionKind.SetPoints, Name = a.GetAttribute("name"), Reverse = Bool(a, "reverse", false) });
							break;
						case "Message":
							bd.Actions.Add(new ActionDef { Kind = ActionKind.Message, Text = a.GetAttribute("text") });
							break;
						default:
							Log("button " + bd.Label + " of " + d.Name + ": <" + a.Name + "> isn't known to this game; skipped.");
							break;
					}
				}
				d.Buttons.Add(bd);
			}
			return d;
		}

		/// <summary>The loading thread, once the route is in (its switches and boards made).</summary>
		internal static void AfterRoute()
		{
			if (Source == null) return;
			CurrentRoute route = Program.CurrentRoute;
			// points
			foreach (PointsDef p in Points)
			{
				p.Switch = FindSwitch(p.Name, p);
				if (p.Switch == Guid.Empty)
				{
					Problem("points " + p.Name + " (" + Metres(p.Position) + ", rail " + p.Rail + ") aren't a switch of this route.");
					continue;
				}
				PointsFound++;
				// a branch the switch hasn't got: every press for "reverse" was refused, and nothing said why
				Switch s = route.Switches[p.Switch];
				if (p.Branch >= 0 && (p.Branch == s.ToeRail || Array.IndexOf(s.AvailableTracks ?? new int[0], p.Branch) < 0))
				{
					Problem("points " + p.Name + " don't lead to rail " + p.Branch + ": the switch's own branch is used.");
					p.Branch = -1;
				}
			}
			for (int i = 0; i < Points.Count; i++)
			{
				if (Points[i].Switch != Guid.Empty && Points.FindIndex(q => q.Switch != Guid.Empty && string.Equals(q.Name, Points[i].Name, StringComparison.OrdinalIgnoreCase)) < i)
				{
					Problem("two <Points> are called " + Points[i].Name + ": buttons set the first one listed.");
				}
			}
			// every SetPoints names points the route has
			foreach (InteractableDef i in Interactables)
			{
				foreach (ButtonDef b in i.Buttons)
				{
					foreach (ActionDef a in b.Actions)
					{
						if (a.Kind == ActionKind.SetPoints && FindSwitch(a.Name, null) == Guid.Empty) Problem("button " + b.Label + " of " + i.Name + " sets points " + a.Name + ", which this route hasn't got.");
					}
				}
			}
			// conductor's boards: the listed ones, in place of any found by file name within 2 m
			if (route.ConductorBoards == null) route.ConductorBoards = new List<ConductorBoard>();
			foreach (Place b in Boards)
			{
				// a board's place is its middle (route-vr-xml.md), which a model's own placement (its origin) isn't: the numbers
				// say where; its model, when found, only says which way it faces
				Place middle = new Place { Position = b.Position, Rail = b.Rail, X = b.X, Y = b.Y, Yaw = b.Yaw };
				if (!PlaceOf(middle, out Vector3 o, out _, out _, out Vector3 z, out _))
				{
					if (double.IsNaN(b.Position)) Problem("a <ConductorBoard> without a position is left out.");
					continue;
				}
				if (b.Object.Length > 0 && Find(b, out _, out _, out _, out _, out VrPlacedObject model) && model != null)
				{
					z = model.Z;
					o.Y -= model.Height; // (one that stands on the ground is that much lower than its numbers say, as its model is)
				}
				int before = route.ConductorBoards.Count;
				route.ConductorBoards.RemoveAll(c => (c.Position - o).Norm() < 2.0);
				BoardsDropped += before - route.ConductorBoards.Count;
				route.ConductorBoards.Add(new ConductorBoard { Position = o, Facing = z, TrackPosition = b.Position, Rail = b.Rail, File = Path.GetFileName(Source) });
				BoardsAdded++;
			}
			// station names
			foreach (KeyValuePair<int, string> s in stationNames)
			{
				if (route.Stations == null || s.Key >= route.Stations.Length) Problem("station " + s.Key + " (" + s.Value + ") isn't on this route.");
				else if (!string.Equals(route.Stations[s.Key].Name?.Trim(), s.Value.Trim(), StringComparison.OrdinalIgnoreCase))
					Problem("station " + s.Key + " is " + route.Stations[s.Key].Name + " on this route, not " + s.Value + " as the VR file says.");
			}
			Log(string.Format(CultureInfo.InvariantCulture, "route VR file applied: {0} of {1} points found, {2} board(s) added ({3} found by file name dropped as the same), {4} station(s) without platform monitors, {5} model placement(s) noted.",
				PointsFound, Points.Count, BoardsAdded, BoardsDropped, OffCount, route.VrPlacedObjects?.Count ?? 0));
		}

		private static int OffCount
		{
			get
			{
				int n = 0;
				foreach (string v in stationMonitors.Values) if (v == "off") n++;
				return n;
			}
		}

		/// <summary>The station wants no platform monitors (monitors="off").</summary>
		internal static bool MonitorsOff(int station) => stationMonitors.TryGetValue(station, out string v) && v == "off";

		/// <summary>The route's switch called `name`: if two or more are, the one nearest `hint`'s place on its rail and branch.</summary>
		internal static Guid FindSwitch(string name, PointsDef hint)
		{
			Dictionary<Guid, Switch> switches = Program.CurrentRoute?.Switches;
			if (switches == null || string.IsNullOrEmpty(name)) return Guid.Empty;
			if (hint == null)
			{
				// a SetPoints: the <Points> of that name, if listed, says which
				foreach (PointsDef p in Points)
				{
					if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && p.Switch != Guid.Empty) return p.Switch;
				}
			}
			Guid best = Guid.Empty;
			double bestScore = double.MaxValue;
			double block = Program.CurrentRoute.BlockLength > 0 ? Program.CurrentRoute.BlockLength : 25.0;
			foreach (KeyValuePair<Guid, Switch> kv in switches)
			{
				Switch s = kv.Value;
				if (!string.Equals(s.Name?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
				double score = 0.0;
				if (hint != null)
				{
					if (!double.IsNaN(hint.Position)) score += Math.Abs(s.TrackPosition - hint.Position);
					if (s.ToeRail != hint.Rail) score += 10000.0;
					if (hint.Branch >= 0 && Array.IndexOf(s.AvailableTracks ?? new int[0], hint.Branch) < 0) score += 10000.0;
					// the switch sits at the start of its block; the file may give the place within it
					if (!double.IsNaN(hint.Position) && Math.Abs(s.TrackPosition - hint.Position) > block + 1.0) score += 1000.0;
				}
				if (score < bestScore)
				{
					bestScore = score;
					best = kv.Key;
				}
			}
			return best;
		}

		/// <summary>The rail points set this way are set to: reverse the branch (the one that isn't the toe rail), normal the
		/// toe rail. -1 if it can't be told.</summary>
		internal static int RailFor(Switch s, bool reverse, PointsDef hint)
		{
			if (!reverse) return s.ToeRail;
			if (hint != null && hint.Branch >= 0) return hint.Branch;
			if (s.AvailableTracks == null) return -1;
			foreach (int t in s.AvailableTracks)
			{
				if (t != s.ToeRail) return t;
			}
			return -1;
		}

		internal static PointsDef PointsNamed(string name)
		{
			foreach (PointsDef p in Points)
			{
				if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p;
			}
			return null;
		}

		/// <summary>Where a place is in the world: its origin and its own x (right), y (up) and z (forward). fromObject: taken
		/// from the route's own placement of its model (the one with that file nearest the worked-out place, within 5 m).</summary>
		internal static bool PlaceOf(Place p, out Vector3 o, out Vector3 x, out Vector3 y, out Vector3 z, out bool fromObject)
		{
			bool found = Find(p, out o, out x, out y, out z, out VrPlacedObject model);
			fromObject = model != null;
			return found;
		}

		/// <summary>As PlaceOf, with the route's own placement of its model (null: worked out from the numbers).</summary>
		private static bool Find(Place p, out Vector3 o, out Vector3 x, out Vector3 y, out Vector3 z, out VrPlacedObject model)
		{
			o = x = y = z = Vector3.Zero;
			model = null;
			CurrentRoute route = Program.CurrentRoute;
			if (route?.Tracks == null || double.IsNaN(p.Position)) return false;
			int rail = p.Rail < 0 ? 0 : p.Rail;
			if (!route.Tracks.ContainsKey(rail) || route.Tracks[rail].Elements == null || route.Tracks[rail].Elements.Length == 0)
			{
				Problem("rail " + p.Rail + " isn't on this route (at " + Metres(p.Position) + ").");
				return false;
			}
			TrackFollower f = new TrackFollower(Program.CurrentHost) { TrackIndex = rail, TrackPosition = p.Position };
			f.UpdateAbsolute(p.Position, true, false);
			Vector3 dir = f.WorldDirection, up = f.WorldUp, side = f.WorldSide;
			if (p.Rail < 0)
			{
				// ground-aligned (Track.FreeObj -1): level
				dir = Vector3.Normalize(new Vector3(dir.X, 0.0, dir.Z));
				up = new Vector3(0, 1, 0);
				side = Vector3.Normalize(new Vector3(dir.Z, 0.0, -dir.X));
			}
			Transformation baseT = new Transformation(dir, up, side);
			Transformation own = new Transformation(p.Yaw * Math.PI / 180.0, 0.0, 0.0);
			Vector3 Axis(Vector3 a)
			{
				Vector3 v = new Vector3(a);
				v.Rotate(own);
				v.Rotate(baseT);
				return v;
			}
			o = f.WorldPosition + side * p.X + up * p.Y;
			x = Axis(new Vector3(1, 0, 0));
			y = Axis(new Vector3(0, 1, 0));
			z = Axis(new Vector3(0, 0, 1));
			if (p.Object.Length > 0 && route.VrPlacedObjects != null)
			{
				VrPlacedObject best = null;
				double bestD = 5.0;
				foreach (VrPlacedObject v in route.VrPlacedObjects)
				{
					if (v.File != p.Object) continue;
					// (one placed against the ground on a route with Track.Height is that much lower than its numbers say: DESIGN §17.44)
					double d = Math.Min((v.Position - o).Norm(), (v.Position + new Vector3(0.0, v.Height, 0.0) - o).Norm());
					if (d < bestD) { bestD = d; best = v; }
				}
				if (best != null)
				{
					o = best.Position; x = best.X; y = best.Y; z = best.Z;
					model = best;
				}
			}
			return true;
		}

		private static Place PlaceFrom(XmlElement e) => new Place
		{
			Position = Num(e, "position", double.NaN), Rail = (int)Num(e, "rail", 0), X = Num(e, "x", 0.0), Y = Num(e, "y", 0.0), Yaw = Num(e, "yaw", 0.0),
			Object = VrPlacedObject.Key(e.GetAttribute("object"))
		};

		internal static double Num(XmlElement e, string name, double fallback)
		{
			string s = e.GetAttribute(name).Trim();
			if (s.Length == 0) return fallback;
			if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && !double.IsNaN(v) && !double.IsInfinity(v)) return v;
			Problem("<" + e.Name + "> " + name + "=\"" + s + "\" isn't a number (numbers have a decimal point).");
			return fallback;
		}

		private static bool Bool(XmlElement e, string name, bool fallback)
		{
			string s = e.GetAttribute(name).Trim();
			if (s.Length == 0) return fallback;
			bool yes = string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
			if (!yes && !string.Equals(s, "false", StringComparison.OrdinalIgnoreCase)) Problem("<" + e.Name + "> " + name + "=\"" + s + "\" isn't true or false.");
			return yes;
		}

		private static bool Colour(string s, out int r, out int g, out int b)
		{
			r = g = b = 0;
			s = (s ?? "").Trim().TrimStart('#');
			if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v)) return false;
			r = (v >> 16) & 255; g = (v >> 8) & 255; b = v & 255;
			return true;
		}

		private static string Metres(double v) => double.IsNaN(v) ? "no position" : v.ToString("0.#", CultureInfo.InvariantCulture) + " m";

		private static void Problem(string what)
		{
			Problems.Add(what);
			Log("route VR file: " + what);
		}

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: " + what);
	}
}
