// OpenBVE VR: a train known by its cab, whatever its folder is called (DESIGN §17.49).
//
// A kit (Data\VrKit\<train folder>\vr.xml) works on certain parts of its train's cab, at places measured on them. The same
// parts are the same cab, so the same kit fits. The kit lists them (vr-dev\tools\kit_cab.py writes these lines):
//
//   <Cab part="3D  cab/CabMain.b3d" shape="50e63e92..." />
//
//   part    the file, from the train's folder.
//   shape   what its lines come to without the pictures it loads, so a cab painted another way is still the same cab.
//
// Setup shows which trains are ready, and has the same rule (installers\vr\Setup.cs, KitFor).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using LibRender2.Trains;
using OpenBveApi.Objects;
using TrainManager.Car;
using TrainManager.Trains;

namespace OpenBve.Graphics
{
	internal static class VrCabShape
	{
		private sealed class Kit
		{
			internal string File;
			/// <summary>Its cab's parts (from the train's folder) and their shapes.</summary>
			internal readonly List<KeyValuePair<string, string>> Parts = new List<KeyValuePair<string, string>>();
		}

		private static List<Kit> kits;
		private static readonly Dictionary<string, string> shapes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		/// <summary>The kit made for the cab this train has, or null.</summary>
		internal static string KitFor(string trainFolder)
		{
			try
			{
				if (kits == null) kits = Read(Path.Combine(Program.FileSystem.DataFolder, "VrKit"));
				return kits.Find(k => k.Parts.Count > 0 && k.Parts.TrueForAll(p => Has(Path.Combine(trainFolder, p.Key), p.Value)))?.File;
			}
			catch (Exception ex)
			{
				Program.FileSystem.AppendToLogFile("VR: the cab in " + trainFolder + " couldn't be compared with the kits: " + ex.Message);
				return null;
			}
		}

		private static List<Kit> Read(string folder)
		{
			List<Kit> all = new List<Kit>();
			if (!Directory.Exists(folder)) return all;
			foreach (string dir in Directory.GetDirectories(folder))
			{
				Kit kit = new Kit { File = Path.Combine(dir, "vr.xml") };
				if (!File.Exists(kit.File)) continue;
				try
				{
					XmlDocument doc = new XmlDocument();
					doc.Load(kit.File);
					foreach (XmlElement e in Cabs(doc)) kit.Parts.Add(new KeyValuePair<string, string>(e.GetAttribute("part"), e.GetAttribute("shape")));
					all.Add(kit);
				}
				catch (Exception ex)
				{
					Program.FileSystem.AppendToLogFile("VR: " + kit.File + " couldn't be read: " + ex.Message); // (a damaged one: the others still count)
				}
			}
			return all;
		}

		private static List<XmlElement> Cabs(XmlDocument doc) => doc.DocumentElement == null ? new List<XmlElement>() :
			doc.DocumentElement.ChildNodes.OfType<XmlElement>().Where(e => e.Name == "Cab" && e.GetAttribute("part").Length > 0).ToList();

		/// <summary>The train has that part: the file itself, or, if there's none of that name, one beside it.</summary>
		private static bool Has(string file, string shape)
		{
			if (File.Exists(file)) return Of(file) == shape;
			string folder = Path.GetDirectoryName(file) ?? "";
			return Directory.Exists(folder) && Directory.GetFiles(folder, "*" + Path.GetExtension(file)).Any(f => Of(f) == shape);
		}

		/// <summary>A model file's shape: its lines without the pictures it loads, comments and the spaces round them.</summary>
		internal static string Of(string file)
		{
			FileInfo info = new FileInfo(file);
			string key = info.FullName + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;
			if (shapes.TryGetValue(key, out string shape)) return shape;
			Encoding bytes = Encoding.GetEncoding(28591); // each byte a character, whatever the file is written in
			StringBuilder lines = new StringBuilder((int)info.Length);
			foreach (string raw in bytes.GetString(File.ReadAllBytes(file)).Split('\n'))
			{
				string line = raw.Trim(' ', '\t', '\r');
				if (line.Length == 0 || line[0] == ';' || line.StartsWith("load", StringComparison.OrdinalIgnoreCase)) continue;
				lines.Append(line).Append('\n');
			}
			using (SHA256 sha = SHA256.Create())
			{
				shape = BitConverter.ToString(sha.ComputeHash(bytes.GetBytes(lines.ToString()))).Replace("-", "").Substring(0, 32).ToLowerInvariant();
			}
			shapes[key] = shape;
			return shape;
		}

		/// <summary>A part this train uses under another name than the kit's own train: the kit is read with that name. The
		/// R142's desk has its car's number on it, so there is a file for each yard (Jerome.b3d, 239 St.b3d); with the other
		/// one the PA buttons and the reverser's arrow were missing. Nothing is written.</summary>
		internal static void Rename(TrainBase train, XmlDocument doc)
		{
			try
			{
				HashSet<string> used = null;
				foreach (XmlElement cab in Cabs(doc))
				{
					string part = cab.GetAttribute("part"), own = Path.GetFullPath(Path.Combine(train.TrainFolder, part));
					if (used == null) used = Used(train);
					if (used.Contains(own)) continue;
					string there = used.FirstOrDefault(f => string.Equals(Path.GetDirectoryName(f), Path.GetDirectoryName(own), StringComparison.OrdinalIgnoreCase) && File.Exists(f) && Of(f) == cab.GetAttribute("shape"));
					if (there == null) continue;
					string name = Path.GetFileName(there), plain = "/" + part.Replace('\\', '/');
					int lines = 0;
					foreach (XmlElement e in doc.DocumentElement.SelectNodes(".//*[not(self::Cab)]"))
					{
						foreach (XmlAttribute a in e.Attributes)
						{
							string renamed = string.Join(";", a.Value.Split(';').Select(v => v.Trim().Length > 0 && plain.EndsWith("/" + v.Trim().Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)
								? v.Substring(0, v.LastIndexOfAny(new[] { '/', '\\' }) + 1) + name : v));
							if (renamed == a.Value) continue;
							a.Value = renamed;
							lines++;
						}
					}
					Program.FileSystem.AppendToLogFile("VR: this train's cab has " + name + " for the kit's " + Path.GetFileName(part) + ", the same part (" + lines + " line(s) of the kit).");
				}
			}
			catch (Exception ex)
			{
				Program.FileSystem.AppendToLogFile("VR: the train's parts couldn't be compared with its kit's: " + ex.Message);
			}
		}

		/// <summary>Every model file the train's cab and cars are made of.</summary>
		private static HashSet<string> Used(TrainBase train)
		{
			HashSet<string> files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (CarBase car in train.Cars)
			{
				foreach (CarSection section in car.CarSections.Values)
				{
					if (section?.Groups == null) continue;
					foreach (ElementsGroup group in section.Groups)
					{
						if (group?.Elements == null) continue;
						foreach (AnimatedObject o in group.Elements)
						{
							if (o?.StateFiles == null) continue;
							foreach (string f in o.StateFiles)
							{
								if (!string.IsNullOrEmpty(f) && Path.IsPathRooted(f)) files.Add(Path.GetFullPath(f));
							}
						}
					}
				}
			}
			return files;
		}
	}
}
