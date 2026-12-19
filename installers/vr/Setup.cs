// OpenBVE VR Setup: installs OpenBVE VR for the current user (no admin), maps the train and route folders, and
// shows which of your trains are VR-ready. Built by installers/vr/make-release.sh with the .NET Framework's csc (C# 5).
//
//   Setup.exe              install (the "OpenBVE VR" folder next to it is what gets installed)
//   Setup.exe /folders     change the train and route folders of an installed copy (Start menu shortcut)
//   Setup.exe /uninstall   remove it
//   Setup.exe /launch      (installed copy; the OpenBVE VR shortcut) check GitHub for a newer release, offer it, then
//                          start the game in the headset. Offline or slow: starts the game straight away.
//   Setup.exe /update [/yes]  (installed copy) check for an update now; /yes installs it without asking
//   Setup.exe /silent /dir=FOLDER /trains=FOLDER /routes=FOLDER [/noshortcuts] [/latest]
//                          install with no window; writes setup.log in FOLDER; exit code 0 = done. /latest: if GitHub
//                          has a newer release, download it and let its Setup do the install
//   Setup.exe /handoff /dir= /trains= /routes= /desktop=0|1 /start=0|1
//                          (an older Setup downloaded this one) install straight away with what was chosen there
//
// A Setup run from a download first asks GitHub for the newest release; when that's newer than itself it offers to
// install that one instead (the default): it downloads it and hands over to its Setup (DESIGN §17.31).
//
// The game reads its folders from <install>\UserData\Settings\filesystem.cfg (OpenBVE's own file) and the headset's
// start menu from vrmenu.cfg next to it. Settings stay in the install folder, apart from a normal OpenBVE's.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.IO.Compression;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("OpenBVE VR Setup")]
[assembly: AssemblyProduct("OpenBVE VR")]
[assembly: AssemblyVersion("1.3.0.0")]

namespace OpenBveVrSetup
{
	internal static class Program
	{
		internal const string Product = "OpenBVE VR";
		internal const string Version = "1.3.0";
		internal const string R142 = "R142 Route System Update v1.0.1";

		[STAThread]
		private static int Main(string[] args)
		{
			Application.EnableVisualStyles();
			Application.SetCompatibleTextRenderingDefault(false);
			string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";
			string here = Path.GetDirectoryName(Application.ExecutablePath);
			if (mode == "/uninstall")
			{
				return Uninstall(here) ? 0 : 1;
			}
			if (mode == "/launch" || mode == "/update")
			{
				return Updater.Run(here, mode == "/launch", Array.IndexOf(args, "/yes") >= 0);
			}
			if (mode == "/silent")
			{
				return Silent(args, here);
			}
			if (mode == "/handoff")
			{
				string hp = Path.Combine(here, Product);
				if (!File.Exists(Path.Combine(hp, "OpenBve.exe"))) return 1;
				SetupForm f = new SetupForm(false, null, hp, true);
				f.HandOff(Arg(args, "/dir=", DefaultInstallFolder), Arg(args, "/trains=", ""), Arg(args, "/routes=", ""), Arg(args, "/desktop=", "1") != "0", Arg(args, "/start=", "0") == "1");
				Application.Run(f);
				return 0;
			}
			bool folders = mode == "/folders";
			string payload = Path.Combine(here, Product);
			if (!folders && !File.Exists(Path.Combine(payload, "OpenBve.exe")))
			{
				if (File.Exists(Path.Combine(here, "OpenBve.exe")))
				{
					folders = true; // run from an installed copy: just the folders
				}
				else
				{
					MessageBox.Show("Unzip the whole download first, then run Setup.exe from the unzipped folder.\n\n(The \"" + Product + "\" folder must be next to Setup.exe.)", Product + " Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
					return 1;
				}
			}
			Application.Run(new SetupForm(folders, folders ? here : null, payload));
			return 0;
		}

		/// <summary>The value of a /key=value argument, or the fallback.</summary>
		internal static string Arg(string[] args, string key, string fallback)
		{
			foreach (string a in args)
			{
				if (a.StartsWith(key, StringComparison.OrdinalIgnoreCase)) return a.Substring(key.Length).Trim('"');
			}
			return fallback;
		}

		private static int Silent(string[] args, string here)
		{
			if (Array.Exists(args, delegate(string a) { return a.Equals("/latest", StringComparison.OrdinalIgnoreCase); }))
			{
				// a newer release on GitHub: its own Setup installs it, silently, with the same arguments
				string latestLog = "";
				try
				{
					string tag, zip, notes;
					Releases.Latest(15000, out tag, out zip, out notes);
					Version latest = Releases.Parse(tag);
					if (latest != null && zip != null && latest > Releases.Parse(Version))
					{
						string setup = Releases.Fetch(zip, null, null);
						List<string> pass = new List<string>();
						foreach (string a in args) if (!a.Equals("/latest", StringComparison.OrdinalIgnoreCase)) pass.Add("\"" + a + "\"");
						Process p = Process.Start(new ProcessStartInfo(setup, string.Join(" ", pass.ToArray())) { WorkingDirectory = Path.GetDirectoryName(setup), UseShellExecute = false });
						p.WaitForExit();
						return p.ExitCode;
					}
					latestLog = "newest is " + (tag ?? "?") + ": installing this one (" + Version + ")";
				}
				catch (Exception ex)
				{
					latestLog = "couldn't check for a newer release (" + ex.Message + "): installing this one (" + Version + ")";
				}
				try { string d = Arg(args, "/dir=", DefaultInstallFolder); Directory.CreateDirectory(d); File.WriteAllText(Path.Combine(d, "setup-latest.log"), latestLog + "\r\n"); } catch { }
			}
			string dir = DefaultInstallFolder, trains = "", routes = "";
			bool shortcuts = true;
			foreach (string a in args)
			{
				string l = a.ToLowerInvariant();
				if (l.StartsWith("/dir=")) dir = a.Substring(5).Trim('"');
				else if (l.StartsWith("/trains=")) trains = a.Substring(8).Trim('"');
				else if (l.StartsWith("/routes=")) routes = a.Substring(8).Trim('"');
				else if (l == "/noshortcuts") shortcuts = false;
			}
			string log = "";
			int code = 0;
			try
			{
				string payload = Path.Combine(here, Product);
				if (!File.Exists(Path.Combine(payload, "OpenBve.exe"))) throw new Exception("no \"" + Product + "\" folder next to Setup.exe");
				if (!Directory.Exists(trains) || !Directory.Exists(routes)) throw new Exception("/trains= and /routes= must be folders that exist");
				SetupForm f = new SetupForm(false, null, payload);
				log = f.InstallTo(dir, trains, routes, shortcuts);
				int ready = 0;
				foreach (string[] t in Trains(trains, dir)) if (t[2] == "1") { ready++; log += "\r\nVR-ready: " + t[0] + " (" + t[1] + ")"; }
				log = "Installed to " + dir + ". " + ready + " VR-ready train(s).\r\n" + log;
			}
			catch (Exception ex)
			{
				log = "FAILED: " + ex.Message;
				code = 1;
			}
			try { Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "setup.log"), log + "\r\n"); } catch { }
			return code;
		}

		internal static string DefaultInstallFolder
		{
			get { return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"), Product); }
		}

		internal static string ShortcutFolder
		{
			get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Product); }
		}

		internal static string DesktopShortcut
		{
			get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Product + ".lnk"); }
		}

		private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenBVE VR";

		private static bool Uninstall(string installFolder)
		{
			if (!File.Exists(Path.Combine(installFolder, "OpenBve.exe")))
			{
				MessageBox.Show("Run this from the installed copy (Start menu: OpenBVE VR > Uninstall).", Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return false;
			}
			if (MessageBox.Show("Remove " + Product + " from\n" + installFolder + "\n\nYour trains and routes are not touched.", "Uninstall " + Product, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
			{
				return false;
			}
			try { if (Directory.Exists(ShortcutFolder)) Directory.Delete(ShortcutFolder, true); } catch { }
			try { if (File.Exists(DesktopShortcut)) File.Delete(DesktopShortcut); } catch { }
			try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
			// this program runs from the folder: delete it once we've quit
			string cmd = "/c timeout /t 2 /nobreak >nul & rmdir /s /q \"" + installFolder + "\"";
			Process.Start(new ProcessStartInfo("cmd.exe", cmd) { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
			MessageBox.Show(Product + " has been removed.", Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
			return true;
		}

		internal static void Register(string installFolder)
		{
			using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
			{
				if (k == null) return;
				string setup = Path.Combine(installFolder, "OpenBVE VR Setup.exe");
				k.SetValue("DisplayName", Product);
				k.SetValue("DisplayVersion", Version);
				k.SetValue("Publisher", "OpenBVE VR");
				k.SetValue("InstallLocation", installFolder);
				k.SetValue("DisplayIcon", Path.Combine(installFolder, "OpenBve.exe"));
				k.SetValue("UninstallString", "\"" + setup + "\" /uninstall");
				k.SetValue("URLInfoAbout", "https://github.com/xorc7st/OpenBVE-VR");
				k.SetValue("NoModify", 1, RegistryValueKind.DWord);
				k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
			}
		}

		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		private static extern bool DeleteFile(string name);

		/// <summary>Copies the game into the install folder (UserData is kept), unblocking each file.</summary>
		internal static void CopyGame(string payload, string target, Action<int, int> progress)
		{
			string[] files = Directory.GetFiles(payload, "*", SearchOption.AllDirectories);
			Directory.CreateDirectory(target);
			for (int i = 0; i < files.Length; i++)
			{
				string rel = files[i].Substring(payload.Length).TrimStart('\\');
				string to = Path.Combine(target, rel);
				Directory.CreateDirectory(Path.GetDirectoryName(to));
				File.Copy(files[i], to, true);
				Unblock(to);
				if (progress != null && i % 25 == 0) progress(i, files.Length);
			}
			File.WriteAllText(Path.Combine(target, "version.txt"), Version);
		}

		/// <summary>Throws if the game is running from this folder.</summary>
		internal static void NotRunning(string target)
		{
			foreach (Process p in Process.GetProcessesByName("OpenBve"))
			{
				try
				{
					if (string.Equals(Path.GetDirectoryName(p.MainModule.FileName), target.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
					{
						throw new Exception("OpenBVE VR is running from that folder. Close it first.");
					}
				}
				catch (System.ComponentModel.Win32Exception) { }
			}
		}

		internal static void Shortcuts(string target, bool desktop)
		{
			string game = Path.Combine(target, "OpenBve.exe");
			string setup = Path.Combine(target, "OpenBVE VR Setup.exe");
			Directory.CreateDirectory(ShortcutFolder);
			Shortcut(Path.Combine(ShortcutFolder, "OpenBVE VR.lnk"), setup, "/launch", target, "OpenBVE VR: checks for updates, then starts in the headset", game);
			Shortcut(Path.Combine(ShortcutFolder, "OpenBVE VR (desktop, no headset).lnk"), game, "", target, "OpenBVE as normal, on the desktop", game);
			Shortcut(Path.Combine(ShortcutFolder, "Train and Route Folders.lnk"), setup, "/folders", target, "Change where OpenBVE VR finds your trains and routes", setup);
			Shortcut(Path.Combine(ShortcutFolder, "Check for Updates.lnk"), setup, "/update", target, "Download the newest OpenBVE VR from GitHub", setup);
			Shortcut(Path.Combine(ShortcutFolder, "Uninstall OpenBVE VR.lnk"), setup, "/uninstall", target, "Remove OpenBVE VR", setup);
			if (desktop)
			{
				Shortcut(DesktopShortcut, setup, "/launch", target, "OpenBVE VR: checks for updates, then starts in the headset", game);
			}
		}

		/// <summary>Removes the "downloaded from the internet" mark, so .NET loads the game's plugins.</summary>
		internal static void Unblock(string file)
		{
			DeleteFile(file + ":Zone.Identifier");
		}

		internal static void Shortcut(string lnk, string target, string arguments, string workingFolder, string description, string icon)
		{
			Type t = Type.GetTypeFromProgID("WScript.Shell");
			object shell = Activator.CreateInstance(t);
			try
			{
				object s = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
				Type st = s.GetType();
				st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, s, new object[] { target });
				st.InvokeMember("Arguments", BindingFlags.SetProperty, null, s, new object[] { arguments });
				st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, s, new object[] { workingFolder });
				st.InvokeMember("Description", BindingFlags.SetProperty, null, s, new object[] { description });
				st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, s, new object[] { icon + ",0" });
				st.InvokeMember("Save", BindingFlags.InvokeMethod, null, s, null);
			}
			finally
			{
				Marshal.FinalReleaseComObject(shell);
			}
		}

		/// <summary>The OpenXR runtime the headset will use, or null if none is set.</summary>
		internal static string OpenXrRuntime()
		{
			try
			{
				using (RegistryKey k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Khronos\OpenXR\1"))
				{
					object v = k == null ? null : k.GetValue("ActiveRuntime");
					return v == null ? null : v.ToString();
				}
			}
			catch
			{
				return null;
			}
		}

		/// <summary>A friendly name for an OpenXR runtime's manifest file (Meta Quest Link, SteamVR, ...).</summary>
		internal static string RuntimeName(string manifest)
		{
			string f = Path.GetFileName(manifest).ToLowerInvariant();
			string full = manifest.ToLowerInvariant();
			if (f.Contains("oculus") || full.Contains("\\oculus\\")) return "Meta Quest Link";
			if (f.Contains("steamxr") || full.Contains("steamvr")) return "SteamVR";
			if (f.Contains("mixedreality")) return "Windows Mixed Reality";
			if (f.Contains("virtualdesktop") || full.Contains("virtual desktop")) return "Virtual Desktop (VDXR)";
			if (f.Contains("pimax")) return "Pimax";
			if (f.Contains("varjo")) return "Varjo";
			if (f.Contains("vive") || full.Contains("\\htc\\")) return "VIVE";
			if (f.Contains("pico")) return "PICO";
			return Path.GetFileName(manifest);
		}

		/// <summary>Reads key=value lines (keys lower case).</summary>
		internal static Dictionary<string, string> ReadCfg(string file)
		{
			Dictionary<string, string> d = new Dictionary<string, string>();
			if (!File.Exists(file)) return d;
			foreach (string line in File.ReadAllLines(file))
			{
				int e = line.IndexOf('=');
				if (e <= 0 || line.TrimStart().StartsWith(";")) continue;
				d[line.Substring(0, e).Trim().ToLowerInvariant()] = line.Substring(e + 1).Trim();
			}
			return d;
		}

		internal static string Expand(string v)
		{
			if (string.IsNullOrEmpty(v)) return v;
			return v.Replace("$[ApplicationData]", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))
				.Replace("$[Personal]", Environment.GetFolderPath(Environment.SpecialFolder.Personal))
				.Replace("$[CommonApplicationData]", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
		}

		/// <summary>Where this PC's OpenBVE keeps its trains and routes, best guess (empty if none found).</summary>
		internal static void GuessFolders(string installFolder, out string trains, out string routes)
		{
			trains = routes = "";
			List<string> cfgs = new List<string>();
			if (installFolder != null)
			{
				cfgs.Add(Path.Combine(installFolder, @"UserData\Settings\vrmenu.cfg"));
				cfgs.Add(Path.Combine(installFolder, @"UserData\Settings\filesystem.cfg"));
			}
			cfgs.Add(Path.Combine(DefaultInstallFolder, @"UserData\Settings\vrmenu.cfg"));
			string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
			cfgs.Add(Path.Combine(appData, @"OpenBve\Settings\filesystem.cfg"));
			foreach (string cfg in cfgs)
			{
				Dictionary<string, string> d = ReadCfg(cfg);
				string t, r;
				if (trains == "" && (d.TryGetValue("trainfolder", out t) || d.TryGetValue("initialtrain", out t) || d.TryGetValue("trainpackageinstall", out t)) && Directory.Exists(Expand(t))) trains = Expand(t);
				if (routes == "" && (d.TryGetValue("routefolder", out r) || d.TryGetValue("initialroute", out r)) && Directory.Exists(Expand(r))) routes = Expand(r);
			}
			string[] bases =
			{
				Path.Combine(appData, @"OpenBve\LegacyContent"),
				Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Personal), "OpenBVE"),
				Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "OpenBVE"),
				Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OpenBVE"),
			};
			foreach (string b in bases)
			{
				if (trains == "" && Directory.Exists(Path.Combine(b, "Train"))) trains = Path.Combine(b, "Train");
				if (routes == "" && Directory.Exists(Path.Combine(b, @"Railway\Route"))) routes = Path.Combine(b, @"Railway\Route");
			}
		}

		/// <summary>Writes the folders where the game reads them, and fits the R142's second door panel picture.</summary>
		internal static string SaveFolders(string installFolder, string trains, string routes)
		{
			string settings = Path.Combine(installFolder, @"UserData\Settings");
			Directory.CreateDirectory(settings);
			// OpenBVE only uses a settings folder it can write options.cfg in (1.5.0\options.cfg); otherwise it falls
			// back to %APPDATA%\OpenBve, where a normal OpenBVE keeps its own settings
			Directory.CreateDirectory(Path.Combine(settings, "1.5.0"));
			string railway = routes;
			if (string.Equals(Path.GetFileName(routes.TrimEnd('\\')), "Route", StringComparison.OrdinalIgnoreCase))
			{
				railway = Path.GetDirectoryName(routes.TrimEnd('\\'));
			}
			StringBuilder fs = new StringBuilder();
			fs.AppendLine("Version=2");
			fs.AppendLine(@"Data=$[AssemblyFolder]\Data");
			fs.AppendLine(@"Settings=$[AssemblyFolder]\UserData\Settings");
			fs.AppendLine("InitialRoute=" + routes);
			fs.AppendLine("InitialTrain=" + trains);
			fs.AppendLine("RoutePackageInstall=" + railway);
			fs.AppendLine("TrainPackageInstall=" + trains);
			fs.AppendLine(@"OtherPackageInstall=$[AssemblyFolder]\UserData\Other");
			fs.AppendLine(@"LoksimPackageInstall=$[AssemblyFolder]\UserData\Loksim");
			File.WriteAllText(Path.Combine(settings, "filesystem.cfg"), fs.ToString());

			// the start menu: keep the last train, route and role; set the folders
			string menu = Path.Combine(settings, "vrmenu.cfg");
			List<string> lines = new List<string>();
			lines.Add("; OpenBVE VR start menu: where the lists come from, and the last choices");
			lines.Add("trainFolder=" + trains);
			lines.Add("routeFolder=" + routes);
			Dictionary<string, string> old = ReadCfg(menu);
			string v;
			if (old.TryGetValue("train", out v) && v.StartsWith(trains, StringComparison.OrdinalIgnoreCase)) lines.Add("train=" + v);
			if (old.TryGetValue("route", out v) && v.StartsWith(routes, StringComparison.OrdinalIgnoreCase)) lines.Add("route=" + v);
			if (old.TryGetValue("role", out v)) lines.Add("role=" + v);
			File.WriteAllLines(menu, lines.ToArray());

			// the R142's left door panel is made from the train's own panel picture: copy it from the user's R142
			string note = "";
			string kit = Path.Combine(installFolder, @"Data\VrKit\" + R142);
			string mdc = Path.Combine(trains, R142 + @"\3D  cab\MDC.png");
			if (Directory.Exists(kit) && File.Exists(mdc))
			{
				File.Copy(mdc, Path.Combine(kit, "LeftDoorPanel.png"), true);
				note = "The R142's second door panel picture was copied from your R142.";
			}
			return note;
		}

		/// <summary>The trains in a folder, and how much of each works in VR.</summary>
		internal static List<string[]> Trains(string trainFolder, string installOrPayload)
		{
			List<string[]> list = new List<string[]>();
			if (string.IsNullOrEmpty(trainFolder) || !Directory.Exists(trainFolder)) return list;
			string kits = Path.Combine(installOrPayload, @"Data\VrKit");
			string[] dirs;
			try { dirs = Directory.GetDirectories(trainFolder); } catch { return list; }
			Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
			foreach (string d in dirs)
			{
				string name = Path.GetFileName(d);
				if (!File.Exists(Path.Combine(d, "train.dat")) && !File.Exists(Path.Combine(d, "train.xml"))) continue;
				string own = Path.Combine(d, "vr.xml"), kit = Path.Combine(Path.Combine(kits, name), "vr.xml");
				string xml = File.Exists(own) ? own : File.Exists(kit) ? kit : null;
				string what;
				if (xml == null)
				{
					what = "no kit: look around and walk only (if it has a 3D cab)";
				}
				else
				{
					string text = "";
					try { text = File.ReadAllText(xml); } catch { }
					what = text.Contains("<Conductor") ? "VR-ready, driver + conductor" : "VR-ready, driver";
				}
				list.Add(new[] { name, what, xml == null ? "0" : "1" });
			}
			list.Sort(delegate(string[] a, string[] b) { int c = b[2].CompareTo(a[2]); return c != 0 ? c : string.Compare(a[0], b[0], StringComparison.OrdinalIgnoreCase); });
			return list;
		}
	}

	/// <summary>The look of Setup's windows (DESIGN §17.31): a dark side bar with the steps, a light page, flat buttons.</summary>
	internal static class Look
	{
		internal static readonly Color Side = Color.FromArgb(22, 27, 36), SideText = Color.FromArgb(236, 240, 246), SideDim = Color.FromArgb(128, 140, 158);
		internal static readonly Color Accent = Color.FromArgb(40, 120, 235), AccentHover = Color.FromArgb(28, 100, 205);
		internal static readonly Color Page = Color.White, Text = Color.FromArgb(28, 32, 40), Dim = Color.FromArgb(96, 104, 118);
		internal static readonly Color Card = Color.FromArgb(242, 246, 251), CardLine = Color.FromArgb(214, 222, 234);
		internal static readonly Color Good = Color.FromArgb(24, 140, 80), Warn = Color.FromArgb(185, 115, 10), Bad = Color.FromArgb(185, 45, 45);

		internal static Button Primary(string text)
		{
			Button b = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = Accent, ForeColor = Color.White, Size = new Size(150, 40), Cursor = Cursors.Hand };
			b.FlatAppearance.BorderSize = 0;
			b.FlatAppearance.MouseOverBackColor = AccentHover;
			b.Font = new Font("Segoe UI Semibold", 10.5f);
			return b;
		}

		internal static Button Secondary(string text)
		{
			Button b = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = Page, ForeColor = Text, Size = new Size(110, 40), Cursor = Cursors.Hand };
			b.FlatAppearance.BorderColor = CardLine;
			b.FlatAppearance.MouseOverBackColor = Card;
			return b;
		}

		internal static Label Heading(string text, int y)
		{
			return new Label { Text = text, Font = new Font("Segoe UI Semibold", 18f), ForeColor = Text, AutoSize = true, Location = new Point(32, y) };
		}

		internal static Label Para(string text, int y, int height)
		{
			return new Label { Text = text, ForeColor = Dim, Location = new Point(34, y), Size = new Size(560, height) };
		}

		/// <summary>The side bar: the name, the version and the steps, the one you're on lit.</summary>
		internal static void PaintSide(Graphics g, Rectangle r, string version, string[] steps, int at)
		{
			g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
			g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
			using (SolidBrush back = new SolidBrush(Side)) g.FillRectangle(back, r);
			using (SolidBrush stripe = new SolidBrush(Accent)) g.FillRectangle(stripe, 0, 0, r.Width, 5);
			using (Font title = new Font("Segoe UI Semibold", 17f))
			using (Font small = new Font("Segoe UI", 9f))
			using (Font step = new Font("Segoe UI", 10.5f))
			using (SolidBrush text = new SolidBrush(SideText))
			using (SolidBrush dim = new SolidBrush(SideDim))
			{
				g.DrawString("OpenBVE VR", title, text, 22, 28);
				g.DrawString(version, small, dim, 25, 64);
				int y = 120;
				for (int i = 0; i < steps.Length; i++)
				{
					bool done = i < at, now = i == at;
					Rectangle dot = new Rectangle(24, y, 24, 24);
					using (SolidBrush b = new SolidBrush(now || done ? Accent : Color.FromArgb(48, 56, 70))) g.FillEllipse(b, dot);
					string mark = done ? "✓" : (i + 1).ToString();
					StringFormat c = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
					g.DrawString(mark, small, text, dot, c);
					g.DrawString(steps[i], step, now ? text : dim, 58, y + 1);
					y += 44;
				}
				g.DrawString("Your trains and routes are\nnever changed.", small, dim, 22, r.Height - 64);
			}
		}
	}

	/// <summary>Install, or (foldersOnly) change the folders of an installed copy. A wizard: Welcome (with the check for a
	/// newer version on GitHub), Trains and routes, Installing, Done. When GitHub has a newer version than this download,
	/// Setup installs that one instead: it downloads it and hands over to its own Setup (/handoff), unless you choose this
	/// download.</summary>
	internal sealed class SetupForm : Form
	{
		private readonly bool foldersOnly, handoff;
		private readonly string payload;
		private string installed;
		private readonly TextBox installBox = new TextBox(), trainBox = new TextBox(), routeBox = new TextBox();
		private readonly CheckBox desktop = new CheckBox(), launch = new CheckBox();
		private readonly ListView trains = new ListView();
		private readonly Label status = new Label(), xr = new Label(), trainCount = new Label(), doneText = new Label();
		private Label doneHeading;
		private readonly Button next, back, cancel;
		private readonly ProgressBar bar = new ProgressBar();
		private readonly Panel side = new Panel(), welcome = new Panel(), folders = new Panel(), installing = new Panel(), done = new Panel();
		private readonly Panel updateCard = new Panel();
		private readonly Label updateText = new Label();
		private readonly RadioButton useNewest = new RadioButton(), useThis = new RadioButton();
		private string[] steps;
		private int step;
		// GitHub's newest release, if newer than this download
		private Version newest;
		private string newestZip;

		internal SetupForm(bool foldersOnly, string installedFolder, string payload) : this(foldersOnly, installedFolder, payload, false) { }

		internal SetupForm(bool foldersOnly, string installedFolder, string payload, bool handoff)
		{
			this.foldersOnly = foldersOnly;
			this.handoff = handoff;
			this.payload = payload;
			installed = installedFolder;
			Text = foldersOnly ? "OpenBVE VR - Train and Route Folders" : "OpenBVE VR " + Program.Version + " Setup";
			Font = new Font("Segoe UI", 9.75f);
			FormBorderStyle = FormBorderStyle.FixedSingle;
			MaximizeBox = false;
			StartPosition = FormStartPosition.CenterScreen;
			BackColor = Look.Page;
			ForeColor = Look.Text;
			ClientSize = new Size(860, 600);
			try { Icon = Icon.ExtractAssociatedIcon(Path.Combine(foldersOnly ? installed : payload, "OpenBve.exe")); } catch { }
			steps = foldersOnly ? new[] { "Trains and routes", "Done" } : new[] { "Welcome", "Trains and routes", "Install", "Done" };

			side.SetBounds(0, 0, 230, ClientSize.Height);
			side.Paint += delegate(object s, PaintEventArgs e) { Look.PaintSide(e.Graphics, side.ClientRectangle, foldersOnly ? "Train and route folders" : "Version " + Program.Version, steps, step); };
			Controls.Add(side);
			foreach (Panel p in new[] { welcome, folders, installing, done })
			{
				p.SetBounds(230, 0, ClientSize.Width - 230, ClientSize.Height - 72);
				p.BackColor = Look.Page;
				p.Visible = false;
				Controls.Add(p);
			}
			// the bottom bar
			Panel line = new Panel { BackColor = Look.CardLine, Bounds = new Rectangle(230, ClientSize.Height - 72, ClientSize.Width - 230, 1) };
			Controls.Add(line);
			next = Look.Primary("Next");
			next.Location = new Point(ClientSize.Width - 32 - next.Width, ClientSize.Height - 56);
			next.Click += delegate { Next(); };
			back = Look.Secondary("Back");
			back.Location = new Point(next.Left - 12 - back.Width, next.Top);
			back.Click += delegate { ShowStep(step - 1); };
			cancel = Look.Secondary("Cancel");
			cancel.Location = new Point(262, next.Top);
			cancel.Click += delegate { Close(); };
			Controls.Add(next);
			Controls.Add(back);
			Controls.Add(cancel);
			AcceptButton = next;

			string guessTrains, guessRoutes;
			Program.GuessFolders(installed, out guessTrains, out guessRoutes);
			BuildWelcome();
			BuildFolders(guessTrains, guessRoutes);
			BuildInstalling();
			BuildDone();
			ListTrains();
			ShowStep(0);
			Shown += delegate { ActiveControl = next; }; // not the install folder's text, all selected
			if (!foldersOnly && !handoff) Shown += delegate { CheckForNewer(); };
		}

		/// <summary>The /handoff start: an older Setup downloaded this one and passes on what was chosen; install straight away.</summary>
		internal void HandOff(string dir, string trainFolder, string routeFolder, bool desktopShortcut, bool startAfter)
		{
			installBox.Text = dir;
			trainBox.Text = trainFolder;
			routeBox.Text = routeFolder;
			desktop.Checked = desktopShortcut;
			launch.Checked = startAfter;
			Shown += delegate { ShowStep(2); InstallHere(); };
		}

		// ---- the pages ----

		private void BuildWelcome()
		{
			welcome.Controls.Add(Look.Heading("Install OpenBVE VR " + Program.Version, 32));
			welcome.Controls.Add(Look.Para("Drive and conduct New York subway trains in VR, on OpenBVE. It installs for you only (no admin needed), and VR support for each train comes from kits inside the program.", 80, 44));
			updateCard.SetBounds(32, 140, 562, 126);
			updateCard.BackColor = Look.Card;
			updateCard.Paint += delegate(object s, PaintEventArgs e) { using (Pen p = new Pen(Look.CardLine)) e.Graphics.DrawRectangle(p, 0, 0, updateCard.Width - 1, updateCard.Height - 1); };
			updateText.SetBounds(16, 12, 530, 44);
			updateText.Text = "Checking GitHub for a newer version...";
			updateText.ForeColor = Look.Dim;
			updateCard.Controls.Add(updateText);
			useNewest.SetBounds(16, 60, 530, 26);
			useThis.SetBounds(16, 88, 530, 26);
			useNewest.Visible = useThis.Visible = false;
			updateCard.Controls.Add(useNewest);
			updateCard.Controls.Add(useThis);
			welcome.Controls.Add(updateCard);
			int y = 296;
			welcome.Controls.Add(new Label { Text = "Install to", AutoSize = true, Location = new Point(34, y), ForeColor = Look.Dim });
			FolderRow(welcome, installBox, Program.DefaultInstallFolder, y + 22, false, "Install to");
			desktop.Text = "Make a desktop shortcut";
			desktop.Checked = true;
			desktop.AutoSize = true;
			desktop.Location = new Point(34, y + 70);
			welcome.Controls.Add(desktop);
			string runtime = Program.OpenXrRuntime();
			xr.Text = runtime == null
				? "No headset runtime (OpenXR) is set yet. Start your headset's PC app (Meta Quest Link, SteamVR, Virtual Desktop...) and set it as the active OpenXR runtime in its settings."
				: "Headset runtime (OpenXR): " + Program.RuntimeName(runtime);
			xr.ForeColor = runtime == null ? Look.Bad : Look.Good;
			xr.SetBounds(34, y + 112, 560, 44);
			welcome.Controls.Add(xr);
		}

		private void BuildFolders(string guessTrains, string guessRoutes)
		{
			folders.Controls.Add(Look.Heading("Your trains and routes", 32));
			folders.Controls.Add(Look.Para("The headset's start menu lists these folders. Green trains are VR-ready.", 80, 24));
			folders.Controls.Add(new Label { Text = "Train folder", AutoSize = true, Location = new Point(34, 116), ForeColor = Look.Dim });
			FolderRow(folders, trainBox, guessTrains, 138, true, "Train folder");
			folders.Controls.Add(new Label { Text = "Route folder", AutoSize = true, Location = new Point(34, 180), ForeColor = Look.Dim });
			FolderRow(folders, routeBox, guessRoutes, 202, true, "Route folder");
			trainBox.TextChanged += delegate { ListTrains(); };
			trains.View = View.Details;
			trains.FullRowSelect = true;
			trains.BorderStyle = BorderStyle.FixedSingle;
			trains.HeaderStyle = ColumnHeaderStyle.Nonclickable;
			trains.Columns.Add("Train", 290);
			trains.Columns.Add("In VR", 250);
			trains.SetBounds(34, 250, 562, 208);
			folders.Controls.Add(trains);
			trainCount.SetBounds(34, 466, 562, 24);
			trainCount.ForeColor = Look.Dim;
			folders.Controls.Add(trainCount);
		}

		private void BuildInstalling()
		{
			installing.Controls.Add(Look.Heading("Installing", 32));
			status.SetBounds(34, 90, 562, 48);
			status.ForeColor = Look.Dim;
			installing.Controls.Add(status);
			bar.SetBounds(34, 146, 562, 14);
			installing.Controls.Add(bar);
		}

		private void BuildDone()
		{
			doneHeading = Look.Heading(foldersOnly ? "Saved" : "OpenBVE VR is installed", 32);
			doneHeading.ForeColor = Look.Good;
			done.Controls.Add(doneHeading);
			doneText.SetBounds(34, 84, 562, 200);
			doneText.ForeColor = Look.Dim;
			done.Controls.Add(doneText);
			launch.Text = "Start OpenBVE VR now";
			launch.Checked = !foldersOnly;
			launch.AutoSize = true;
			launch.Location = new Point(34, 300);
			done.Controls.Add(launch);
		}

		private void FolderRow(Panel page, TextBox box, string value, int y, bool existing, string what)
		{
			box.Text = value;
			box.SetBounds(34, y, 452, 28);
			page.Controls.Add(box);
			Button b = Look.Secondary("Browse...");
			b.SetBounds(494, y - 2, 102, 30);
			b.Click += delegate
			{
				using (FolderBrowserDialog d = new FolderBrowserDialog())
				{
					d.Description = what;
					d.ShowNewFolderButton = !existing;
					if (Directory.Exists(box.Text)) d.SelectedPath = box.Text;
					if (d.ShowDialog(this) == DialogResult.OK)
					{
						box.Text = existing ? d.SelectedPath : (string.Equals(Path.GetFileName(d.SelectedPath), Program.Product, StringComparison.OrdinalIgnoreCase) ? d.SelectedPath : Path.Combine(d.SelectedPath, Program.Product));
					}
				}
			};
			page.Controls.Add(b);
		}

		/// <summary>Shows step i (of the steps in the side bar).</summary>
		private void ShowStep(int i)
		{
			step = Math.Max(0, Math.Min(steps.Length - 1, i));
			Panel page = foldersOnly ? (step == 0 ? folders : done) : new[] { welcome, folders, installing, done }[step];
			foreach (Panel p in new[] { welcome, folders, installing, done }) p.Visible = p == page;
			bool last = step == steps.Length - 1;
			back.Visible = step > 0 && page != installing && !last;
			cancel.Visible = !last && page != installing;
			next.Visible = page != installing;
			next.Enabled = true;
			next.Text = last ? "Finish" : page == folders ? (foldersOnly ? "Save" : "Install") : "Next";
			side.Invalidate();
		}

		private void Next()
		{
			Panel page = foldersOnly ? (step == 0 ? folders : done) : new[] { welcome, folders, installing, done }[step];
			if (page == welcome)
			{
				if (!Path.IsPathRooted(installBox.Text.Trim()))
				{
					MessageBox.Show(this, "Choose a full install folder.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
					return;
				}
				ShowStep(step + 1);
			}
			else if (page == folders)
			{
				if (!Directory.Exists(trainBox.Text.Trim()) || !Directory.Exists(routeBox.Text.Trim()))
				{
					MessageBox.Show(this, "Choose a train folder and a route folder that exist.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
					return;
				}
				if (foldersOnly)
				{
					try
					{
						string note = Program.SaveFolders(installed, trainBox.Text.Trim(), routeBox.Text.Trim());
						doneText.Text = "The headset's start menu now lists the trains and routes in these folders." + (note == "" ? "" : "\n\n" + note);
						ShowStep(1);
					}
					catch (Exception ex)
					{
						MessageBox.Show(this, "That didn't work:\n\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
					}
					return;
				}
				ShowStep(step + 1);
				if (newest != null && newestZip != null && useNewest.Checked) GetNewest();
				else InstallHere();
			}
			else if (page == done)
			{
				if (launch.Checked && !foldersOnly)
				{
					try { Process.Start(new ProcessStartInfo(Path.Combine(installed, "OpenBve.exe"), "/vr=1") { WorkingDirectory = installed }); } catch { }
				}
				Close();
			}
		}

		// ---- a newer version on GitHub ----

		private void CheckForNewer()
		{
			System.Threading.Thread t = new System.Threading.Thread(delegate()
			{
				string tag = null, zip = null, notes, error = null;
				try { Releases.Latest(8000, out tag, out zip, out notes); }
				catch (Exception ex) { error = ex.Message; }
				try { BeginInvoke((Action)delegate { CheckDone(tag, zip, error); }); } catch { } // the window may be gone
			});
			t.IsBackground = true;
			t.Start();
		}

		private void CheckDone(string tag, string zip, string error)
		{
			Version latest = Releases.Parse(tag), mine = Releases.Parse(Program.Version);
			if (latest != null && zip != null && latest > mine)
			{
				newest = latest;
				newestZip = zip;
				updateText.Text = "OpenBVE VR " + latest + " is out. This download is " + Program.Version + ", so Setup will download and install " + latest + " instead.";
				updateText.ForeColor = Look.Text;
				useNewest.Text = "Install " + latest + ", the newest (recommended)";
				useThis.Text = "Install " + Program.Version + ", this download";
				useNewest.Checked = true;
				useNewest.Visible = useThis.Visible = true;
				next.Text = "Next";
			}
			else if (error != null)
			{
				updateText.Text = "Couldn't reach GitHub to check for a newer version, so this download (" + Program.Version + ") will be installed.\n" + error;
				updateText.ForeColor = Look.Warn;
				updateCard.Height = 70;
			}
			else
			{
				updateText.Text = "✓  " + Program.Version + " is the newest version.";
				updateText.ForeColor = Look.Good;
				updateCard.Height = 56;
				updateText.Height = 30;
			}
		}

		/// <summary>Downloads GitHub's newest release and starts its Setup with what was chosen here; this one then closes.</summary>
		private void GetNewest()
		{
			string url = newestZip, version = newest.ToString();
			status.Text = "Downloading OpenBVE VR " + version + " from GitHub...";
			bar.Style = ProgressBarStyle.Continuous;
			bar.Value = 0;
			string dir = installBox.Text.Trim(), t = trainBox.Text.Trim(), r = routeBox.Text.Trim();
			bool desk = desktop.Checked;
			System.Threading.Thread th = new System.Threading.Thread(delegate()
			{
				string setup = null, error = null;
				try
				{
					setup = Releases.Fetch(url, delegate(int pc) { BeginInvoke((Action)delegate { bar.Value = Math.Min(100, pc); }); },
						delegate { BeginInvoke((Action)delegate { status.Text = "Unpacking OpenBVE VR " + version + "..."; bar.Style = ProgressBarStyle.Marquee; }); });
				}
				catch (Exception ex) { error = ex.Message; }
				BeginInvoke((Action)delegate { NewestReady(setup, error, version, dir, t, r, desk); });
			});
			th.IsBackground = true;
			th.Start();
		}

		private void NewestReady(string setup, string error, string version, string dir, string t, string r, bool desk)
		{
			bar.Style = ProgressBarStyle.Continuous;
			if (setup == null)
			{
				if (MessageBox.Show(this, "OpenBVE VR " + version + " couldn't be downloaded:\n" + error + "\n\nInstall this download (" + Program.Version + ") instead?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
				{
					InstallHere();
				}
				else
				{
					ShowStep(1);
				}
				return;
			}
			try
			{
				Process.Start(new ProcessStartInfo(setup, Releases.HandOffArguments(dir, t, r, desk, true)) { WorkingDirectory = Path.GetDirectoryName(setup) });
				Close();
			}
			catch (Exception ex)
			{
				MessageBox.Show(this, "The newer Setup didn't start:\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
				ShowStep(1);
			}
		}

		// ---- installing this download ----

		private void ListTrains()
		{
			trains.BeginUpdate();
			trains.Items.Clear();
			List<string[]> list = Program.Trains(trainBox.Text.Trim(), foldersOnly ? installed : payload);
			int ready = 0;
			foreach (string[] t in list)
			{
				ListViewItem i = new ListViewItem(new[] { t[0], t[1] });
				if (t[2] == "1") { i.ForeColor = Look.Good; ready++; }
				else i.ForeColor = Color.Gray;
				trains.Items.Add(i);
			}
			trains.EndUpdate();
			trainCount.Text = Directory.Exists(trainBox.Text.Trim())
				? list.Count + " train(s) found, " + ready + " VR-ready."
				: "Choose the folder your OpenBVE trains are in.";
		}

		private void InstallHere()
		{
			ShowStep(foldersOnly ? 0 : 2);
			string t = trainBox.Text.Trim(), r = routeBox.Text.Trim();
			try
			{
				installed = installBox.Text.Trim();
				if (!Path.IsPathRooted(installed)) throw new Exception("Choose a full install folder.");
				Install(installed);
				string note = Program.SaveFolders(installed, t, r);
				doneText.Text = "Installed to " + installed + ".\n\nStart it from the Start menu" + (desktop.Checked ? " or the desktop" : "") +
				                ": OpenBVE VR. Start your headset's PC app (Quest Link, SteamVR...) first, then put the headset on: the start menu is in front of you." +
				                "\n\nIn the train, the menu button on the left controller pauses the game: settings, and back to the start menu to change the train or route." +
				                (note == "" ? "" : "\n\n" + note);
				ShowStep(3);
			}
			catch (Exception ex)
			{
				MessageBox.Show(this, "That didn't work:\n\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
				ShowStep(1);
			}
		}

		/// <summary>Silent install (no window shown).</summary>
		internal string InstallTo(string target, string trainFolder, string routeFolder, bool shortcuts)
		{
			makeShortcuts = shortcuts;
			desktop.Checked = shortcuts;
			installed = target;
			Install(target);
			return Program.SaveFolders(target, trainFolder, routeFolder);
		}

		private bool makeShortcuts = true;

		private void Install(string target)
		{
			Program.NotRunning(target);
			bar.Value = 0;
			status.Text = "Copying OpenBVE VR " + Program.Version + " to " + target + "...";
			Application.DoEvents();
			Program.CopyGame(payload, target, delegate(int i, int n) { bar.Maximum = n + 1; bar.Value = i; Application.DoEvents(); });
			// this program, for changing the folders, updating and uninstalling later
			string setup = Path.Combine(target, "OpenBVE VR Setup.exe");
			if (!string.Equals(Application.ExecutablePath, setup, StringComparison.OrdinalIgnoreCase))
			{
				File.Copy(Application.ExecutablePath, setup, true);
				Program.Unblock(setup);
			}
			if (makeShortcuts)
			{
				Program.Shortcuts(target, desktop.Checked);
				Program.Register(target);
			}
			bar.Value = bar.Maximum;
		}
	}

	/// <summary>The GitHub releases of xorc7st/OpenBVE-VR: the newest one, and fetching its zip. OPENBVEVR_FEED (a file or a
	/// URL with the same JSON as GitHub's releases/latest) stands in for GitHub, for testing.</summary>
	internal static class Releases
	{
		private const string Api = "https://api.github.com/repos/xorc7st/OpenBVE-VR/releases/latest";
		private const string Assets = "https://github.com/xorc7st/OpenBVE-VR/releases/download/";

		private static string Feed
		{
			get { string f = Environment.GetEnvironmentVariable("OPENBVEVR_FEED"); return string.IsNullOrEmpty(f) ? null : f; }
		}

		internal static Version Parse(string s)
		{
			if (s == null) return null;
			Match m = Regex.Match(s, @"(\d+)\.(\d+)(?:\.(\d+))?");
			if (!m.Success) return null;
			return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
		}

		internal static void Latest(int timeoutMs, out string tag, out string zip, out string notes)
		{
			string json;
			string feed = Feed;
			if (feed != null && File.Exists(feed))
			{
				json = File.ReadAllText(feed);
			}
			else
			{
				ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
				HttpWebRequest r = (HttpWebRequest)WebRequest.Create(feed ?? Api);
				r.UserAgent = "OpenBVE-VR-Updater";
				r.Accept = "application/vnd.github+json";
				r.Timeout = r.ReadWriteTimeout = timeoutMs;
				using (WebResponse w = r.GetResponse())
				using (StreamReader sr = new StreamReader(w.GetResponseStream(), Encoding.UTF8))
				{
					json = sr.ReadToEnd();
				}
			}
			Match t = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
			tag = t.Success ? t.Groups[1].Value : null;
			zip = null;
			foreach (Match a in Regex.Matches(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+)\""))
			{
				string u = a.Groups[1].Value.Replace("\\\\", "\\");
				if ((feed != null || u.StartsWith(Assets, StringComparison.Ordinal)) && Path.GetFileName(u).StartsWith("OpenBVE-VR-") && u.EndsWith(".zip")) { zip = u; break; }
			}
			Match b = Regex.Match(json, "\"body\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
			notes = b.Success ? b.Groups[1].Value.Replace("\\r", "").Replace("\\n", "\n").Replace("\\\"", "\"").Replace("\\\\", "\\") : "";
			if (notes.Length > 700) notes = notes.Substring(0, 700) + "...";
		}

		/// <summary>A new, empty folder for a download.</summary>
		internal static string Work()
		{
			string work = Path.Combine(Path.GetTempPath(), "OpenBVE-VR-update");
			if (Directory.Exists(work)) Directory.Delete(work, true);
			Directory.CreateDirectory(work);
			return work;
		}

		/// <summary>Downloads a file, telling how far it is (0-100).</summary>
		internal static void Download(string url, string file, Action<int> progress)
		{
			if (File.Exists(url))
			{
				File.Copy(url, file, true);
				if (progress != null) progress(100);
				return;
			}
			ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
			WebRequest r = WebRequest.Create(url);
			HttpWebRequest h = r as HttpWebRequest;
			if (h != null)
			{
				h.UserAgent = "OpenBVE-VR-Updater";
				h.Timeout = h.ReadWriteTimeout = 30000;
			}
			using (WebResponse w = r.GetResponse())
			using (Stream s = w.GetResponseStream())
			using (FileStream o = File.Create(file))
			{
				long total = w.ContentLength, got = 0;
				byte[] buffer = new byte[81920];
				int n, last = -1;
				while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
				{
					o.Write(buffer, 0, n);
					got += n;
					int pc = total > 0 ? (int)(got * 100 / total) : 0;
					if (pc != last && progress != null) { last = pc; progress(pc); }
				}
			}
		}

		/// <summary>Unzips a release; the folder with its Setup.exe and its "OpenBVE VR" folder.</summary>
		internal static string Unpack(string zip, string into)
		{
			ZipFile.ExtractToDirectory(zip, into);
			foreach (string d in Directory.GetDirectories(into, "*", SearchOption.AllDirectories))
			{
				if (File.Exists(Path.Combine(Path.Combine(d, Program.Product), "OpenBve.exe")) && File.Exists(Path.Combine(d, "Setup.exe"))) return d;
			}
			throw new Exception("the download isn't an OpenBVE VR release");
		}

		/// <summary>Downloads and unpacks a release: its Setup.exe.</summary>
		internal static string Fetch(string url, Action<int> progress, Action unpacking)
		{
			string work = Work();
			string zip = Path.Combine(work, Path.GetFileName(url));
			Download(url, zip, progress);
			if (unpacking != null) unpacking();
			return Path.Combine(Unpack(zip, Path.Combine(work, "unzipped")), "Setup.exe");
		}

		internal static string HandOffArguments(string dir, string trains, string routes, bool desktop, bool start)
		{
			return "/handoff \"/dir=" + dir + "\" \"/trains=" + trains + "\" \"/routes=" + routes + "\" /desktop=" + (desktop ? "1" : "0") + " /start=" + (start ? "1" : "0");
		}
	}

	/// <summary>Updates an installed copy from GitHub's newest release.</summary>
	internal static class Updater
	{
		internal static int Run(string here, bool launch, bool yes)
		{
			if (!File.Exists(Path.Combine(here, "OpenBve.exe")))
			{
				MessageBox.Show("Run this from the installed OpenBVE VR.", Program.Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return 1;
			}
			foreach (string old in Directory.GetFiles(here, "*.old"))
			{
				try { File.Delete(old); } catch { }
			}
			Version installed = Installed(here);
			Dictionary<string, string> cfg = Program.ReadCfg(Path.Combine(here, @"UserData\Settings\update.cfg"));
			bool check = !launch || !cfg.ContainsKey("check") || cfg["check"] != "0";
			string tag = null, zip = null, notes = null, error = null;
			if (check)
			{
				try { Releases.Latest(launch ? 4000 : 15000, out tag, out zip, out notes); }
				catch (Exception ex) { error = ex.Message; }
			}
			Version latest = Releases.Parse(tag);
			Log(here, "installed " + installed + ", latest " + (tag ?? "?") + (zip == null ? "" : " (" + zip + ")") + (error == null ? "" : ", check failed: " + error) + (check ? "" : ", check off (update.cfg)"));
			int code = 0;
			if (latest != null && zip != null && latest > installed)
			{
				string q = "OpenBVE VR " + latest + " is out (you have " + installed + ").\n\n" + (string.IsNullOrEmpty(notes) ? "" : notes + "\n\n") + "Update now? It takes a minute; your settings, trains and routes are kept.";
				if (yes || MessageBox.Show(q, "OpenBVE VR update", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
				{
					UpdateForm f = new UpdateForm(here, zip, latest.ToString(), !yes);
					Application.Run(f);
					code = f.Ok ? 0 : 1;
				}
			}
			else if (!launch && !yes)
			{
				MessageBox.Show(error != null ? "Couldn't reach GitHub to check for updates:\n" + error : "You have the newest OpenBVE VR (" + installed + ").", Program.Product, MessageBoxButtons.OK, error != null ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
			}
			if (launch)
			{
				Process.Start(new ProcessStartInfo(Path.Combine(here, "OpenBve.exe"), "/vr=1") { WorkingDirectory = here });
			}
			return code;
		}

		internal static void Log(string here, string line)
		{
			try { File.AppendAllText(Path.Combine(here, @"UserData\Settings\update.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + "\r\n"); } catch { }
		}

		internal static Version Installed(string here)
		{
			try { Version v = Releases.Parse(File.ReadAllText(Path.Combine(here, "version.txt"))); if (v != null) return v; } catch { }
			return new Version(0, 0, 0);
		}
	}

	/// <summary>The update's window: a header in the setup's colours, what's happening and a bar.</summary>
	internal sealed class UpdateForm : Form
	{
		private readonly string here, url, version;
		private readonly bool tell;
		private readonly Label label = new Label();
		private readonly ProgressBar bar = new ProgressBar();
		internal bool Ok;

		internal UpdateForm(string here, string url, string version, bool tell)
		{
			this.here = here;
			this.url = url;
			this.version = version;
			this.tell = tell;
			Text = "Updating OpenBVE VR";
			Font = new Font("Segoe UI", 9.75f);
			FormBorderStyle = FormBorderStyle.FixedSingle;
			MaximizeBox = MinimizeBox = false;
			ControlBox = false;
			StartPosition = FormStartPosition.CenterScreen;
			BackColor = Look.Page;
			ClientSize = new Size(500, 150);
			try { Icon = Icon.ExtractAssociatedIcon(Path.Combine(here, "OpenBve.exe")); } catch { }
			Panel head = new Panel { Bounds = new Rectangle(0, 0, 500, 52), BackColor = Look.Side };
			head.Paint += delegate(object s, PaintEventArgs e)
			{
				using (SolidBrush stripe = new SolidBrush(Look.Accent)) e.Graphics.FillRectangle(stripe, 0, 0, 500, 4);
				using (Font f = new Font("Segoe UI Semibold", 13f))
				using (SolidBrush b = new SolidBrush(Look.SideText)) e.Graphics.DrawString("OpenBVE VR " + version, f, b, 18, 14);
			};
			Controls.Add(head);
			label.Text = "Downloading OpenBVE VR " + version + "...";
			label.ForeColor = Look.Dim;
			label.SetBounds(20, 70, 460, 24);
			bar.SetBounds(20, 102, 460, 14);
			Controls.Add(label);
			Controls.Add(bar);
			Shown += delegate { Start(); };
		}

		private void Start()
		{
			System.Threading.Thread t = new System.Threading.Thread(delegate()
			{
				string setup = null, error = null;
				try
				{
					string work = Releases.Work();
					string zip = Path.Combine(work, Path.GetFileName(url));
					Releases.Download(url, zip, delegate(int pc) { BeginInvoke((Action)delegate { bar.Value = Math.Min(100, pc); }); });
					BeginInvoke((Action)delegate { label.Text = "Installing OpenBVE VR " + version + "..."; bar.Value = 0; });
					setup = Path.Combine(Releases.Unpack(zip, Path.Combine(work, "unzipped")), "Setup.exe");
				}
				catch (Exception ex) { error = ex.Message; }
				BeginInvoke((Action)delegate
				{
					if (error != null) { Fail(error); return; }
					try { Apply(setup); }
					catch (Exception ex) { Fail(ex.Message); }
				});
			});
			t.IsBackground = true;
			t.Start();
		}

		private void Apply(string setup)
		{
			string payload = Path.Combine(Path.GetDirectoryName(setup), Program.Product);
			Program.NotRunning(here);
			Program.CopyGame(payload, here, delegate(int i, int n) { bar.Maximum = n + 1; bar.Value = i; Application.DoEvents(); });
			File.WriteAllText(Path.Combine(here, "version.txt"), version);
			// this program is running: move it aside (Windows allows that) and put the new one in its place
			string me = Path.Combine(here, "OpenBVE VR Setup.exe");
			if (File.Exists(me))
			{
				string old = me + "." + DateTime.Now.Ticks + ".old";
				File.Move(me, old);
			}
			File.Copy(setup, me, true);
			Program.Unblock(me);
			// keep the folders; this also refreshes the R142's second door panel picture
			Dictionary<string, string> menu = Program.ReadCfg(Path.Combine(here, @"UserData\Settings\vrmenu.cfg"));
			string t, r;
			if (menu.TryGetValue("trainfolder", out t) && menu.TryGetValue("routefolder", out r) && Directory.Exists(t) && Directory.Exists(r))
			{
				Program.SaveFolders(here, t, r);
			}
			try { Directory.Delete(Path.Combine(Path.GetTempPath(), "OpenBVE-VR-update"), true); } catch { }
			Ok = true;
			Updater.Log(here, "updated to " + version);
			if (tell) MessageBox.Show(this, "OpenBVE VR is now " + version + ".", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
			Close();
		}

		private void Fail(string why)
		{
			Updater.Log(here, "update failed: " + why);
			MessageBox.Show(this, "The update didn't work, so nothing was changed that would stop the game from running:\n\n" + why + "\n\nYou can also download it from github.com/xorc7st/OpenBVE-VR/releases.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
			Close();
		}
	}
}
