// OpenBVE VR: the R142's TOD on other NTT trains (step 11, DESIGN §17.15).
//
// The R142 (Route System Update v1.0.1) has a working TOD: screen pages drawn by its Panel.animated from plugin states,
// 48 touch zones on 7 screens in its Panel.animated.xml, and the route system in its plugin (BVEC_ATS with
// RouteSystemManager, ConsistSystemManager and NYCTSDB). The other NTT trains (R142A, R211A) only have a picture of a
// TOD. A <Tod> element in a train's vr.xml puts the R142's TOD on that picture, all in memory:
//
//   <Tod source="..\R142 Route System Update v1.0.1" plugin="BVEC_ATS.dll"
//        from="bl; br; tl" to="bl; br; tl" lift="0.002" screen="0" />
//
//   source  the R142's folder, relative to this train's folder (or else any train there with the R142's cab). Nothing in
//           it or in this train's folder is written by us.
//   plugin  run this plugin (from `source`, with `source` as its train folder) in place of this train's own ats.cfg
//           plugin: it is the TOD's brain, and it reads its programs, train sets and announcements from `source`.
//   from    the R142's TOD screen corners (bottom-left; bottom-right; top-left), its cab's coordinates.
//   to      the same three corners of this cab's TOD screen. Everything of the R142's TOD is moved, turned and stretched
//           from one to the other.
//   lift    how far in front of this cab's screen picture it sits (metres).
//   screen  the screen shown at the start (0: the operating screen).
//
// The R142's TOD section of Panel.animated (from its "TOD OPERATION" heading to the end) is written to
// UserData\Settings\VrTod\ with its paths pointing back into `source`, loaded as an animated object and attached to this
// cab. Its touch zones are made the way OpenBVE's panel parser makes them, in the same screens (the cab's groups 1..7).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using LibRender2.Trains;
using OpenBveApi.Colors;
using OpenBveApi.Interface;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrTod
	{
		/// <summary>The TOD is on this train (vr.xml had a &lt;Tod&gt; and it loaded).</summary>
		internal static bool Configured;
		/// <summary>The R142's TOD system plugin runs in place of the train's own.</summary>
		internal static bool PluginSwapped;
		internal static string Source;
		internal static int Parts, Zones, Screens;
		/// <summary>This cab's TOD screen (file coordinates): its middle, and the way it faces (towards the driver).</summary>
		internal static Vector3 Middle, Facing;
		/// <summary>The R142 → this cab move (the renderer's flipped-z coordinates, like a part's state translation).</summary>
		internal static Matrix4D Place = Matrix4D.Identity;
		/// <summary>The R142's screen's corners (bottom left, bottom right, top left), its cab's coordinates: what Place moves here.</summary>
		internal static Vector3[] From;
		/// <summary>The pages' own parts, as they were put in this cab.</summary>
		internal static readonly List<AnimatedObject> Pages = new List<AnimatedObject>();

		internal static void Reset()
		{
			Configured = false;
			From = null;
			Pages.Clear();
			glassOf = null;
			Source = null;
			Parts = Zones = Screens = 0;
			Place = Matrix4D.Identity;
		}

		private static bool Wanted => VrRenderer.Requested || VrSelfTest.Requested;

		/// <summary>Called while loading, before the train's own plugin: if this train's vr.xml has
		/// &lt;Tod plugin=...&gt;, run that plugin instead. True if it did.</summary>
		internal static bool LoadPlugin(TrainBase train)
		{
			PluginSwapped = false;
			if (!Wanted || train == null || !train.IsPlayerTrain)
			{
				return false;
			}
			XmlElement e;
			try
			{
				string file = VrCabKit.Find(train.TrainFolder);
				if (file == null) return false;
				XmlDocument doc = new XmlDocument();
				doc.Load(file);
				e = doc.DocumentElement?.SelectSingleNode("Tod") as XmlElement;
				// the R142 itself (the TOD's own train): only its selection beep, which its sound.cfg leaves out
				if (doc.DocumentElement?.SelectSingleNode("TodSounds") is XmlElement own && !string.IsNullOrEmpty(train.TrainFolder))
				{
					LoadSounds(train, train.TrainFolder, false, own.GetAttribute("beep"));
				}
			}
			catch (Exception ex)
			{
				Program.FileSystem.AppendToLogFile("VR: TOD: vr.xml could not be read for the plugin: " + ex.Message);
				return false;
			}
			if (e == null || !e.HasAttribute("plugin"))
			{
				return false;
			}
			string folder = SourceFolder(train, e);
			string dll = folder == null ? null : Path.Combine(folder, e.GetAttribute("plugin"));
			if (dll == null || !File.Exists(dll))
			{
				Program.FileSystem.AppendToLogFile("VR: TOD: the plugin " + (dll ?? e.GetAttribute("plugin")) + " isn't there; this train keeps its own.");
				return false;
			}
			Program.FileSystem.AppendToLogFile("VR: TOD: running " + dll + " (with its own folder as the train folder) in place of this train's own plugin.");
			try
			{
				PluginSwapped = train.LoadPlugin(dll, folder);
			}
			catch (Exception ex)
			{
				// (a damaged copy of it, or another version: it stopped the whole route from loading, DESIGN §17.44)
				Program.FileSystem.AppendToLogFile("VR: TOD: that plugin went wrong: " + ex.Message);
				train.Plugin = null;
				PluginSwapped = false;
			}
			if (!PluginSwapped)
			{
				Program.FileSystem.AppendToLogFile("VR: TOD: that plugin didn't load; this train keeps its own.");
				return false;
			}
			try
			{
				// the plugin asks for its sounds by number: give it the numbers of its own train, not this one's
				LoadSounds(train, folder, true, e.GetAttribute("beep"));
			}
			catch (Exception ex)
			{
				Program.FileSystem.AppendToLogFile("VR: TOD: its sounds couldn't be read: " + ex.Message);
			}
			return true;
		}

		/// <summary>The sound numbers the TOD's plugin plays (0 the selection beep on every key, 1-18 the Special Automatic
		/// Messages), from its own train: with `list`, every [ATS] line of that train's sound.cfg, in place of this train's own;
		/// and `beep` (a file in that train's folder) as number 0 when nothing has it. Nothing is written anywhere.</summary>
		internal static int SoundsLoaded;
		private static void LoadSounds(TrainBase train, string folder, bool list, string beep)
		{
			SoundsLoaded = 0;
			var car = train.Cars[train.DriverCar];
			Vector3 panel = new Vector3(car.Driver.X, car.Driver.Y, car.Driver.Z + 1.0);
			void Put(int index, string file)
			{
				if (!File.Exists(file))
				{
					Program.FileSystem.AppendToLogFile("VR: TOD: sound " + index + " (" + file + ") isn't there.");
					return;
				}
				car.Sounds.Plugin[index] = new SoundManager.CarSound(Program.CurrentHost, file, 2.0, panel);
				SoundsLoaded++;
			}
			string cfg = Path.Combine(folder, "sound.cfg");
			if (list && File.Exists(cfg))
			{
				car.Sounds.Plugin.Clear();
				bool ats = false;
				foreach (string raw in File.ReadAllLines(cfg))
				{
					string line = raw.Trim();
					int comment = line.IndexOf(';');
					if (comment >= 0) line = line.Substring(0, comment).Trim();
					if (line.Length == 0) continue;
					if (line.StartsWith("["))
					{
						ats = string.Equals(line, "[ats]", StringComparison.OrdinalIgnoreCase);
						continue;
					}
					int eq = line.IndexOf('=');
					if (!ats || eq < 0 || !int.TryParse(line.Substring(0, eq).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) || index < 0) continue;
					Put(index, Path.Combine(folder, line.Substring(eq + 1).Trim()));
				}
			}
			if (!string.IsNullOrEmpty(beep) && (!car.Sounds.Plugin.TryGetValue(0, out var had) || had?.Buffer == null))
			{
				Put(0, Path.Combine(folder, beep));
			}
			Program.FileSystem.AppendToLogFile("VR: TOD: " + SoundsLoaded + " plugin sound(s) from " + folder + (list ? " (its sound.cfg [ATS] list" : " (") + (string.IsNullOrEmpty(beep) ? ")." : (list ? ", " : "") + "the selection beep " + beep + ")."));
		}

		private static string SourceFolder(TrainBase train, XmlElement e)
		{
			string source = e.GetAttribute("source");
			if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(train.TrainFolder))
			{
				return null;
			}
			string folder = Path.GetFullPath(Path.Combine(train.TrainFolder, source.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar)));
			if (Directory.Exists(folder)) return folder;
			// that train in a folder of another name: the one with its cab (DESIGN §17.49)
			string beside = Path.GetDirectoryName(folder), kit = Path.GetFileName(folder);
			if (!Directory.Exists(beside)) return null;
			foreach (string dir in Directory.GetDirectories(beside))
			{
				string its = VrCabShape.KitFor(dir);
				if (its != null && string.Equals(Path.GetFileName(Path.GetDirectoryName(its)), kit, StringComparison.OrdinalIgnoreCase)) return dir;
			}
			return null;
		}

		/// <summary>vr.xml &lt;Tod&gt;: attach the R142's TOD pages and touch zones to this cab.</summary>
		internal static void Configure(TrainBase train, XmlElement e)
		{
			Reset();
			string folder = SourceFolder(train, e);
			if (folder == null)
			{
				Program.FileSystem.AppendToLogFile("VR: TOD: source folder " + e.GetAttribute("source") + " not found; no TOD.");
				return;
			}
			if (!Corners(e, "from", out Vector3[] from) || !Corners(e, "to", out Vector3[] to))
			{
				Program.FileSystem.AppendToLogFile("VR: TOD: from= and to= need three corners each (bottom-left; bottom-right; top-left); no TOD.");
				return;
			}
			if (!train.Cars[train.DriverCar].CarSections.TryGetValue(CarSectionType.Interior, out CarSection cab) || cab.Groups == null || cab.Groups.Length == 0)
			{
				Program.FileSystem.AppendToLogFile("VR: TOD: this train has no cab to put it in.");
				return;
			}
			Source = folder;
			double lift = VrCabKit.Num(e, "lift", 0.002);
			Place = Fit(from, to, lift);
			From = from;
			Parts = AttachPages(train, folder, e.HasAttribute("panel") ? e.GetAttribute("panel") : "Panel.animated");
			Zones = MakeZones(cab, folder, e.HasAttribute("touch") ? e.GetAttribute("touch") : "Panel.animated.xml");
			int screen = (int)VrCabKit.Num(e, "screen", 0);
			if (screen + 1 < cab.Groups.Length)
			{
				cab.CurrentAdditionalGroup = screen;
			}
			Configured = Parts > 0 || Zones > 0;
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture,
				"VR: TOD from {0}: {1} page part(s), {2} touch zone(s) on {3} screen(s), screen middle {4:0.000},{5:0.000},{6:0.000}; {7}.",
				folder, Parts, Zones, Screens, Middle.X, Middle.Y, Middle.Z,
				PluginSwapped ? "its plugin runs" : "its plugin is NOT running (the pages stay blank)"));
		}

		private static CarSection glassOf;
		private static int glassZones;
		private static bool glass;
		private static Vector3 glassMiddle, glassFacing;

		/// <summary>The glass that a cab's touch zones lie on, in its car's coordinates: the middle of them all, and the way it faces, out to you.
		/// Where the zones are says so, on any train. False: there are too few to tell, or they aren't on one glass.</summary>
		internal static bool Glass(CarBase car, CarSection cab, out Vector3 middle, out Vector3 facing)
		{
			int zones = 0;
			foreach (ElementsGroup g in cab.Groups) zones += g?.TouchElements?.Length ?? 0;
			if (cab != glassOf || zones != glassZones)
			{
				glassOf = cab;
				glassZones = zones;
				glass = false;
				List<Vector3> on = new List<Vector3>(zones);
				foreach (ElementsGroup g in cab.Groups)
				{
					foreach (TouchElement z in g?.TouchElements ?? Array.Empty<TouchElement>())
					{
						if (z?.Element?.States != null && z.Element.States.Length > 0) on.Add(VrCabTouch.ModelToWorld(z.Element.States[0].Translation, Vector3.Zero));
					}
				}
				if (on.Count > 2)
				{
					Vector3 lo = on[0], hi = on[0], furthest = Vector3.Zero, square = Vector3.Zero;
					foreach (Vector3 p in on)
					{
						lo = new Vector3(Math.Min(lo.X, p.X), Math.Min(lo.Y, p.Y), Math.Min(lo.Z, p.Z));
						hi = new Vector3(Math.Max(hi.X, p.X), Math.Max(hi.Y, p.Y), Math.Max(hi.Z, p.Z));
						if ((p - on[0]).NormSquared() > furthest.NormSquared()) furthest = p - on[0];
					}
					foreach (Vector3 p in on)
					{
						Vector3 n = Vector3.Cross(furthest, p - on[0]);
						if (n.NormSquared() > square.NormSquared()) square = n;
					}
					if (square.NormSquared() > 1e-10)
					{
						square = Vector3.Normalize(square);
						// up and back, as a display in a desk does; one that stands sideways faces the driver
						double front = square.Y - square.Z;
						if (Math.Abs(front) < 0.2) front = Vector3.Dot(square, car.Driver - on[0]);
						glassFacing = front < 0.0 ? -1.0 * square : square;
						glassMiddle = 0.5 * (lo + hi);
						glass = on.TrueForAll(p => Math.Abs(Vector3.Dot(p - on[0], glassFacing)) < 0.02);
					}
				}
			}
			middle = glassMiddle;
			facing = glassFacing;
			return glass;
		}

		private static bool Corners(XmlElement e, string name, out Vector3[] corners)
		{
			corners = new Vector3[3];
			string[] p = e.GetAttribute(name).Split(';');
			if (p.Length != 3) return false;
			for (int i = 0; i < 3; i++)
			{
				string[] c = p[i].Split(',');
				if (c.Length != 3) return false;
				double[] v = new double[3];
				for (int j = 0; j < 3; j++)
				{
					if (!double.TryParse(c[j].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v[j])) return false;
				}
				corners[i] = new Vector3(v[0], v[1], v[2]);
			}
			return true;
		}

		/// <summary>The move from one screen to the other: corner to corner along the screen's width and height, unstretched
		/// through it, then `lift` towards the viewer. Made in file coordinates, returned in the renderer's flipped z.</summary>
		private static Matrix4D Fit(Vector3[] from, Vector3[] to, double lift)
		{
			Vector3 fx = from[1] - from[0], fy = from[2] - from[0], fn = Vector3.Normalize(Vector3.Cross(fy, fx));
			Vector3 tx = to[1] - to[0], ty = to[2] - to[0], tn = Vector3.Normalize(Vector3.Cross(ty, tx));
			// p = from0 + a fx + b fy + c fn  ->  p' = to0 + a tx + b ty + c tn (+ lift tn)
			// Solve for (a, b, c) with the inverse of [fx fy fn] (columns).
			double[,] s = { { fx.X, fy.X, fn.X }, { fx.Y, fy.Y, fn.Y }, { fx.Z, fy.Z, fn.Z } };
			double[,] si = Invert3(s);
			double[,] t = { { tx.X, ty.X, tn.X }, { tx.Y, ty.Y, tn.Y }, { tx.Z, ty.Z, tn.Z } };
			double[,] a = new double[3, 3]; // p' = A p + b
			for (int i = 0; i < 3; i++)
			for (int j = 0; j < 3; j++)
			{
				double sum = 0;
				for (int k = 0; k < 3; k++) sum += t[i, k] * si[k, j];
				a[i, j] = sum;
			}
			Vector3 o = to[0] + lift * tn;
			double[] f0 = { from[0].X, from[0].Y, from[0].Z };
			double[] b = { o.X, o.Y, o.Z };
			for (int i = 0; i < 3; i++)
			for (int j = 0; j < 3; j++)
				b[i] -= a[i, j] * f0[j];
			Middle = (to[1] + to[2]) * 0.5 + lift * tn;
			Facing = tn;
			// Flipped z: A' = F A F, b' = F b; row vectors: M[i][j] = A'[j][i], M[3][j] = b'[j].
			double[] fz = { 1, 1, -1 };
			double[] m = new double[16];
			for (int i = 0; i < 3; i++)
			{
				for (int j = 0; j < 3; j++) m[i * 4 + j] = fz[j] * a[j, i] * fz[i];
				m[i * 4 + 3] = 0;
			}
			for (int j = 0; j < 3; j++) m[12 + j] = fz[j] * b[j];
			m[15] = 1;
			return new Matrix4D(m);
		}

		private static double[,] Invert3(double[,] m)
		{
			double det = m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0]) + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);
			double d = 1.0 / det;
			return new[,]
			{
				{ (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) * d, (m[0, 2] * m[2, 1] - m[0, 1] * m[2, 2]) * d, (m[0, 1] * m[1, 2] - m[0, 2] * m[1, 1]) * d },
				{ (m[1, 2] * m[2, 0] - m[1, 0] * m[2, 2]) * d, (m[0, 0] * m[2, 2] - m[0, 2] * m[2, 0]) * d, (m[0, 2] * m[1, 0] - m[0, 0] * m[1, 2]) * d },
				{ (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]) * d, (m[0, 1] * m[2, 0] - m[0, 0] * m[2, 1]) * d, (m[0, 0] * m[1, 1] - m[0, 1] * m[1, 0]) * d }
			};
		}

		/// <summary>The TOD section of the source's panel, rewritten to point into the source folder, loaded and attached.</summary>
		private static int AttachPages(TrainBase train, string folder, string panel)
		{
			string panelFile = Path.Combine(folder, panel);
			if (!File.Exists(panelFile))
			{
				Program.FileSystem.AppendToLogFile("VR: TOD: " + panelFile + " not found; no pages.");
				return 0;
			}
			string[] lines = File.ReadAllLines(panelFile, OpenBveApi.TextEncoding.GetSystemEncodingFromFile(panelFile));
			int start = Array.FindIndex(lines, l => l.IndexOf("TOD OPERATION", StringComparison.OrdinalIgnoreCase) >= 0);
			if (start < 0)
			{
				Program.FileSystem.AppendToLogFile("VR: TOD: no \"TOD OPERATION\" section in " + panelFile + "; no pages.");
				return 0;
			}
			string outFolder = Path.Combine(Program.FileSystem.SettingsFolder, "VrTod");
			Directory.CreateDirectory(outFolder);
			StringBuilder text = new StringBuilder();
			// The first line tells the animated-file reader whose folder the paths in it are from (Object.Animated's
			// Plugin.Parser.cs). They used to be written anew to point there from here, which no path can do when the trains are
			// on another drive: the screen stayed blank (DESIGN §17.44).
			text.AppendLine("; OpenBVE VR folder=" + folder);
			text.AppendLine("; Made by OpenBVE VR from " + panelFile + " (its TOD section; the paths are its folder's). Rewritten on every load.");
			for (int i = start; i < lines.Length; i++) text.AppendLine(lines[i]);
			string name = new DirectoryInfo(folder).Name;
			string outFile = Path.Combine(outFolder, name + " TOD.animated");
			File.WriteAllText(outFile, text.ToString(), new UTF8Encoding(false));
			if (!Program.CurrentHost.LoadObject(outFile, Encoding.UTF8, out UnifiedObject loaded) || !(loaded is AnimatedObjectCollection collection))
			{
				Program.FileSystem.AppendToLogFile("VR: TOD: " + outFile + " didn't load as an animated object; no pages.");
				return 0;
			}
			List<AnimatedObject> parts = new List<AnimatedObject>();
			foreach (AnimatedObject o in collection.Objects)
			{
				if (o == null) continue;
				AnimatedObject c = o.Clone();
				foreach (ObjectState state in c.States)
				{
					state.Translation *= Place;
				}
				parts.Add(c);
			}
			VrCabKit.AddTo(train, -1, parts);
			Pages.AddRange(parts);
			return parts.Count;
		}

		/// <summary>The source's touch zones (Panel.animated.xml), made as OpenBVE's panel parser makes them, moved by Place.</summary>
		private static int MakeZones(CarSection cab, string folder, string touch)
		{
			string file = Path.Combine(folder, touch);
			if (!File.Exists(file))
			{
				Program.FileSystem.AppendToLogFile("VR: TOD: " + file + " not found; no touch zones.");
				return 0;
			}
			XmlDocument doc = new XmlDocument();
			doc.Load(file);
			XmlNodeList groups = doc.SelectNodes("/openBVE/PanelAnimated/Group");
			if (groups == null) return 0;
			int made = 0;
			foreach (XmlNode g in groups)
			{
				if (!int.TryParse(g.SelectSingleNode("Number")?.InnerText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 0)
				{
					continue;
				}
				if (n + 1 >= cab.Groups.Length)
				{
					int was = cab.Groups.Length;
					Array.Resize(ref cab.Groups, n + 2);
					for (int i = was; i < cab.Groups.Length; i++) cab.Groups[i] = new ElementsGroup();
				}
				Screens = Math.Max(Screens, n + 1);
				XmlNodeList zones = g.SelectNodes("Touch");
				if (zones == null) continue;
				foreach (XmlNode z in zones)
				{
					Vector3 position = Vec(z, "Position"), size = Vec(z, "Size");
					int jump = n;
					if (int.TryParse(z.SelectSingleNode("JumpScreen")?.InnerText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int j)) jump = j;
					List<Translations.Command> commands = new List<Translations.Command>();
					List<int> options = new List<int>();
					if (Command(z.SelectSingleNode("Command")?.InnerText, out Translations.Command c))
					{
						commands.Add(c);
						options.Add(0);
					}
					XmlNodeList entries = z.SelectNodes("CommandEntries/Entry");
					if (entries != null)
					{
						foreach (XmlNode entry in entries)
						{
							if (!Command(entry.SelectSingleNode("Name")?.InnerText, out Translations.Command ec)) continue;
							int.TryParse(entry.SelectSingleNode("Option")?.InnerText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int option);
							commands.Add(ec);
							options.Add(option);
						}
					}
					AddZone(cab.Groups[n + 1], position, size, jump, commands, options);
					made++;
				}
			}
			return made;
		}

		private static Vector3 Vec(XmlNode node, string name)
		{
			string[] p = (node.SelectSingleNode(name)?.InnerText ?? "").Split(',');
			if (p.Length != 3) return Vector3.Zero;
			double.TryParse(p[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double x);
			double.TryParse(p[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double y);
			double.TryParse(p[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double z);
			return new Vector3(x, y, z);
		}

		private static bool Command(string name, out Translations.Command command)
		{
			command = Translations.Command.None;
			if (string.IsNullOrWhiteSpace(name)) return false;
			name = name.Trim();
			foreach (KeyValuePair<Translations.Command, Translations.CommandInfo> info in Translations.CommandInfos)
			{
				if (string.Equals(info.Value.Name, name, StringComparison.OrdinalIgnoreCase))
				{
					command = info.Key;
					return true;
				}
			}
			return Enum.TryParse(name.Replace("_", ""), true, out command);
		}

		/// <summary>As PanelAnimatedXmlParser.CreateTouchElement: an invisible box with its controls, then moved by Place.
		/// (The R142's touch sounds are left out: their numbers are the R142's sound.cfg, not this train's.)</summary>
		private static void AddZone(ElementsGroup group, Vector3 position, Vector3 size, int jump, List<Translations.Command> commands, List<int> options)
		{
			StaticObject box = new StaticObject(Program.CurrentHost);
			box.Mesh.Vertices = new VertexTemplate[]
			{
				new Vertex(size.X, size.Y, -size.Z), new Vertex(size.X, -size.Y, -size.Z), new Vertex(-size.X, -size.Y, -size.Z), new Vertex(-size.X, size.Y, -size.Z),
				new Vertex(size.X, size.Y, size.Z), new Vertex(size.X, -size.Y, size.Z), new Vertex(-size.X, -size.Y, size.Z), new Vertex(-size.X, size.Y, size.Z)
			};
			box.Mesh.Faces = new[]
			{
				new MeshFace(new[] { 0, 1, 2, 0, 2, 3 }), new MeshFace(new[] { 0, 4, 5, 0, 5, 1 }), new MeshFace(new[] { 0, 3, 7, 0, 7, 4 }),
				new MeshFace(new[] { 6, 5, 4, 6, 4, 7 }), new MeshFace(new[] { 6, 7, 3, 6, 3, 2 }), new MeshFace(new[] { 6, 2, 1, 6, 1, 5 })
			};
			for (int i = 0; i < box.Mesh.Faces.Length; i++) box.Mesh.Faces[i].Flags |= FaceFlags.Triangles;
			box.Mesh.Materials = new MeshMaterial[1];
			box.Mesh.Materials[0].Flags = 0;
			box.Mesh.Materials[0].Color = Color32.White;
			box.Mesh.Materials[0].TransparentColor = Color24.Blue;
			box.Dynamic = true;
			int m = Interface.CurrentControls.Length;
			Array.Resize(ref Interface.CurrentControls, m + commands.Count);
			int[] indices = new int[commands.Count];
			for (int i = 0; i < commands.Count; i++)
			{
				Interface.CurrentControls[m + i].Command = commands[i];
				Interface.CurrentControls[m + i].Method = ControlMethod.Touch;
				Interface.CurrentControls[m + i].Option = options[i];
				indices[i] = m + i;
			}
			TouchElement zone = new TouchElement(new AnimatedObject(Program.CurrentHost, box), jump, Array.Empty<int>(), indices);
			zone.Element.States[0].Translation = Matrix4D.CreateTranslation(position.X, position.Y, -position.Z) * Place;
			Program.CurrentHost.CreateDynamicObject(ref zone.Element.internalObject);
			// made after the renderer set up its buffers: the desktop's mouse picking pass draws these boxes
			LibRender2.VAOExtensions.CreateOrUpdateVAO(box.Mesh, true, Program.Renderer.DefaultShader.VertexLayout, Program.Renderer);
			int n = group.TouchElements.Length;
			Array.Resize(ref group.TouchElements, n + 1);
			group.TouchElements[n] = zone;
		}
	}
}
