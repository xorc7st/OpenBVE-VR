// OpenBVE VR Setup: installs OpenBVE VR for the current user (no admin), maps the train and route folders, and
// shows which of your trains are VR-ready. Built by installers/vr/make-release.sh with the .NET Framework's csc (C# 5).
//
//   Setup.exe              install (the "OpenBVE VR" folder next to it is what gets installed)
//   Setup.exe /folders     change the train and route folders of an installed copy (Start menu shortcut)
//   Setup.exe /uninstall   remove it
//   Setup.exe /launch      (installed copy; the OpenBVE VR shortcut) check GitHub for a newer release, offer it, then
//                          start the game in the headset. Offline or slow: starts the game straight away.
//   Setup.exe /update [/yes]  (installed copy) check for an update now; /yes installs it without asking
//   Setup.exe /silent /dir=FOLDER /trains=FOLDER /routes=FOLDER [/noshortcuts]
//                          install with no window; writes setup.log in FOLDER; exit code 0 = done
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
[assembly: AssemblyVersion("1.2.0.0")]

namespace OpenBveVrSetup
{
	internal static class Program
	{
		internal const string Product = "OpenBVE VR";
		internal const string Version = "1.2.0";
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

		private static int Silent(string[] args, string here)
		{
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

	internal sealed class SetupForm : Form
	{
		private readonly bool foldersOnly;
		private readonly string payload;
		private string installed;
		private readonly TextBox installBox = new TextBox(), trainBox = new TextBox(), routeBox = new TextBox();
		private readonly CheckBox desktop = new CheckBox(), launch = new CheckBox();
		private readonly ListView trains = new ListView();
		private readonly Label status = new Label(), xr = new Label();
		private readonly Button go = new Button();
		private readonly ProgressBar bar = new ProgressBar();

		internal SetupForm(bool foldersOnly, string installedFolder, string payload)
		{
			this.foldersOnly = foldersOnly;
			this.payload = payload;
			installed = installedFolder;
			Text = foldersOnly ? "OpenBVE VR - Train and Route Folders" : "OpenBVE VR " + Program.Version + " Setup";
			Font = new Font("Segoe UI", 9.5f);
			FormBorderStyle = FormBorderStyle.FixedDialog;
			MaximizeBox = false;
			StartPosition = FormStartPosition.CenterScreen;
			ClientSize = new Size(720, foldersOnly ? 560 : 640);
			try { Icon = Icon.ExtractAssociatedIcon(Path.Combine(foldersOnly ? installed : payload, "OpenBve.exe")); } catch { }

			int y = 16;
			Label title = new Label { Text = foldersOnly ? "Where are your trains and routes?" : "Install OpenBVE VR", Font = new Font("Segoe UI", 15f, FontStyle.Bold), AutoSize = true, Location = new Point(16, y) };
			Controls.Add(title);
			y += 40;
			Label intro = new Label
			{
				Text = foldersOnly
					? "The headset's start menu lists the trains and routes in these folders. Your trains and routes are never changed."
					: "Installs for you only (no admin needed). Your trains and routes are never changed; VR support comes from kits inside the program.",
				Location = new Point(16, y), Size = new Size(690, 40)
			};
			Controls.Add(intro);
			y += 44;

			string guessTrains, guessRoutes;
			Program.GuessFolders(installed, out guessTrains, out guessRoutes);

			if (!foldersOnly)
			{
				y = Row("Install to:", installBox, Program.DefaultInstallFolder, y, false);
			}
			y = Row("Train folder:", trainBox, guessTrains, y, true);
			y = Row("Route folder:", routeBox, guessRoutes, y, true);
			trainBox.TextChanged += delegate { ListTrains(); };

			Label tl = new Label { Text = "Your trains:", AutoSize = true, Location = new Point(16, y + 4) };
			Controls.Add(tl);
			y += 26;
			trains.View = View.Details;
			trains.FullRowSelect = true;
			trains.HeaderStyle = ColumnHeaderStyle.Nonclickable;
			trains.Columns.Add("Train", 330);
			trains.Columns.Add("In VR", 330);
			trains.Location = new Point(16, y);
			trains.Size = new Size(688, 210);
			Controls.Add(trains);
			y += 218;

			string runtime = Program.OpenXrRuntime();
			xr.Text = runtime == null
				? "No OpenXR runtime is set. Start your headset's PC app (Meta Quest Link, SteamVR, Virtual Desktop...) and set it as the active OpenXR runtime in its settings."
				: "Headset runtime (OpenXR): " + Program.RuntimeName(runtime);
			xr.ForeColor = runtime == null ? Color.DarkRed : Color.DimGray;
			xr.Location = new Point(16, y);
			xr.Size = new Size(690, 36);
			Controls.Add(xr);
			y += 40;

			if (!foldersOnly)
			{
				desktop.Text = "Desktop shortcut";
				desktop.Checked = true;
				desktop.AutoSize = true;
				desktop.Location = new Point(16, y);
				Controls.Add(desktop);
				y += 26;
			}
			launch.Text = "Start OpenBVE VR when done";
			launch.AutoSize = true;
			launch.Location = new Point(16, y);
			Controls.Add(launch);
			y += 30;

			bar.Location = new Point(16, y);
			bar.Size = new Size(540, 22);
			bar.Visible = false;
			Controls.Add(bar);
			status.Location = new Point(16, y + 26);
			status.Size = new Size(540, 40);
			Controls.Add(status);
			go.Text = foldersOnly ? "Save" : "Install";
			go.Size = new Size(140, 36);
			go.Location = new Point(564, y);
			go.Click += delegate { Go(); };
			Controls.Add(go);
			AcceptButton = go;
			ListTrains();
		}

		private int Row(string label, TextBox box, string value, int y, bool folderPicker)
		{
			Controls.Add(new Label { Text = label, AutoSize = true, Location = new Point(16, y + 4) });
			box.Text = value;
			box.Location = new Point(120, y);
			box.Size = new Size(490, 26);
			Controls.Add(box);
			Button b = new Button { Text = "Browse...", Location = new Point(618, y - 1), Size = new Size(86, 28) };
			b.Click += delegate
			{
				using (FolderBrowserDialog d = new FolderBrowserDialog())
				{
					d.Description = label.TrimEnd(':');
					d.ShowNewFolderButton = !folderPicker;
					if (Directory.Exists(box.Text)) d.SelectedPath = box.Text;
					if (d.ShowDialog(this) == DialogResult.OK)
					{
						box.Text = folderPicker ? d.SelectedPath : (string.Equals(Path.GetFileName(d.SelectedPath), Program.Product, StringComparison.OrdinalIgnoreCase) ? d.SelectedPath : Path.Combine(d.SelectedPath, Program.Product));
					}
				}
			};
			Controls.Add(b);
			return y + 36;
		}

		private void ListTrains()
		{
			trains.BeginUpdate();
			trains.Items.Clear();
			List<string[]> list = Program.Trains(trainBox.Text.Trim(), foldersOnly ? installed : payload);
			int ready = 0;
			foreach (string[] t in list)
			{
				ListViewItem i = new ListViewItem(new[] { t[0], t[1] });
				if (t[2] == "1") { i.ForeColor = Color.DarkGreen; ready++; }
				else i.ForeColor = Color.Gray;
				trains.Items.Add(i);
			}
			trains.EndUpdate();
			status.Text = Directory.Exists(trainBox.Text.Trim())
				? list.Count + " train(s) found, " + ready + " VR-ready."
				: "Choose the folder your OpenBVE trains are in.";
		}

		private void Go()
		{
			string t = trainBox.Text.Trim(), r = routeBox.Text.Trim();
			if (!Directory.Exists(t) || !Directory.Exists(r))
			{
				MessageBox.Show(this, "Choose a train folder and a route folder that exist.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return;
			}
			go.Enabled = false;
			try
			{
				if (!foldersOnly)
				{
					installed = installBox.Text.Trim();
					if (!Path.IsPathRooted(installed))
					{
						throw new Exception("Choose a full install folder.");
					}
					Install(installed);
				}
				string note = Program.SaveFolders(installed, t, r);
				status.Text = (foldersOnly ? "Saved. " : "Installed to " + installed + ". ") + note;
				if (launch.Checked)
				{
					Process.Start(new ProcessStartInfo(Path.Combine(installed, "OpenBve.exe"), "/vr=1") { WorkingDirectory = installed });
				}
				MessageBox.Show(this, (foldersOnly ? "Folders saved." : "OpenBVE VR is installed.\n\nStart it from the Start menu or the desktop: OpenBVE VR. Start your headset's PC app (Quest Link, SteamVR...) first, then put the headset on: the start menu is in front of you.") + (note == "" ? "" : "\n\n" + note), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
				Close();
			}
			catch (Exception ex)
			{
				go.Enabled = true;
				bar.Visible = false;
				MessageBox.Show(this, "That didn't work:\n\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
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
			bar.Visible = true;
			bar.Value = 0;
			status.Text = "Copying...";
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

	/// <summary>Updates from the GitHub releases of xorc7st/OpenBVE-VR: the newest release's OpenBVE-VR-*.zip.</summary>
	internal static class Updater
	{
		private const string Api = "https://api.github.com/repos/xorc7st/OpenBVE-VR/releases/latest";
		private const string Assets = "https://github.com/xorc7st/OpenBVE-VR/releases/download/";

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
			bool check = !launch || !Program.ReadCfg(Path.Combine(here, @"UserData\Settings\update.cfg")).ContainsKey("check") || Program.ReadCfg(Path.Combine(here, @"UserData\Settings\update.cfg"))["check"] != "0";
			string tag = null, zip = null, notes = null, error = null;
			if (check)
			{
				try { Latest(launch ? 4000 : 15000, out tag, out zip, out notes); }
				catch (Exception ex) { error = ex.Message; }
			}
			Version latest = Parse(tag);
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
			try { Version v = Parse(File.ReadAllText(Path.Combine(here, "version.txt"))); if (v != null) return v; } catch { }
			return new Version(0, 0, 0);
		}

		private static Version Parse(string s)
		{
			if (s == null) return null;
			Match m = Regex.Match(s, @"(\d+)\.(\d+)(?:\.(\d+))?");
			if (!m.Success) return null;
			return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
		}

		private static void Latest(int timeoutMs, out string tag, out string zip, out string notes)
		{
			ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
			HttpWebRequest r = (HttpWebRequest)WebRequest.Create(Api);
			r.UserAgent = "OpenBVE-VR-Updater";
			r.Accept = "application/vnd.github+json";
			r.Timeout = r.ReadWriteTimeout = timeoutMs;
			string json;
			using (WebResponse w = r.GetResponse())
			using (StreamReader sr = new StreamReader(w.GetResponseStream(), Encoding.UTF8))
			{
				json = sr.ReadToEnd();
			}
			Match t = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
			tag = t.Success ? t.Groups[1].Value : null;
			zip = null;
			foreach (Match a in Regex.Matches(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+)\""))
			{
				string u = a.Groups[1].Value;
				if (u.StartsWith(Assets, StringComparison.Ordinal) && Path.GetFileName(u).StartsWith("OpenBVE-VR-") && u.EndsWith(".zip")) { zip = u; break; }
			}
			Match b = Regex.Match(json, "\"body\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
			notes = b.Success ? b.Groups[1].Value.Replace("\\r", "").Replace("\\n", "\n").Replace("\\\"", "\"").Replace("\\\\", "\\") : "";
			if (notes.Length > 700) notes = notes.Substring(0, 700) + "...";
		}
	}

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
			Font = new Font("Segoe UI", 9.5f);
			FormBorderStyle = FormBorderStyle.FixedDialog;
			MaximizeBox = MinimizeBox = false;
			ControlBox = false;
			StartPosition = FormStartPosition.CenterScreen;
			ClientSize = new Size(460, 100);
			try { Icon = Icon.ExtractAssociatedIcon(Path.Combine(here, "OpenBve.exe")); } catch { }
			label.Text = "Downloading OpenBVE VR " + version + "...";
			label.Location = new Point(16, 16);
			label.Size = new Size(428, 24);
			bar.Location = new Point(16, 50);
			bar.Size = new Size(428, 24);
			Controls.Add(label);
			Controls.Add(bar);
			Shown += delegate { Start(); };
		}

		private void Start()
		{
			string work = Path.Combine(Path.GetTempPath(), "OpenBVE-VR-update");
			string zip = Path.Combine(work, Path.GetFileName(url));
			try
			{
				if (Directory.Exists(work)) Directory.Delete(work, true);
				Directory.CreateDirectory(work);
				ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
				WebClient c = new WebClient();
				c.Headers[HttpRequestHeader.UserAgent] = "OpenBVE-VR-Updater";
				c.DownloadProgressChanged += delegate(object s, DownloadProgressChangedEventArgs e) { bar.Value = Math.Min(100, e.ProgressPercentage); };
				c.DownloadFileCompleted += delegate(object s, System.ComponentModel.AsyncCompletedEventArgs e)
				{
					c.Dispose();
					if (e.Error != null) { Fail(e.Error.Message); return; }
					try { Apply(work, zip); }
					catch (Exception ex) { Fail(ex.Message); }
				};
				c.DownloadFileAsync(new Uri(url), zip);
			}
			catch (Exception ex)
			{
				Fail(ex.Message);
			}
		}

		private void Apply(string work, string zip)
		{
			label.Text = "Installing OpenBVE VR " + version + "...";
			bar.Value = 0;
			Application.DoEvents();
			string unz = Path.Combine(work, "unzipped");
			ZipFile.ExtractToDirectory(zip, unz);
			string payload = null, setup = null;
			foreach (string d in Directory.GetDirectories(unz, "*", SearchOption.AllDirectories))
			{
				if (File.Exists(Path.Combine(Path.Combine(d, Program.Product), "OpenBve.exe")) && File.Exists(Path.Combine(d, "Setup.exe")))
				{
					payload = Path.Combine(d, Program.Product);
					setup = Path.Combine(d, "Setup.exe");
					break;
				}
			}
			if (payload == null) throw new Exception("the download isn't an OpenBVE VR release");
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
			try { Directory.Delete(work, true); } catch { }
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
