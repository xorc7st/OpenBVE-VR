// OpenBVE VR Setup: installs OpenBVE VR for the current user (no admin), maps the train and route folders, and
// shows which of your trains are VR-ready. Built by installers/vr/make-release.sh with the .NET Framework's csc (C# 5).
//
//   Setup.exe              install (the "OpenBVE VR" folder next to it is what gets installed)
//   Setup.exe /folders     change the train and route folders of an installed copy (Start menu shortcut)
//   Setup.exe /uninstall [/yes]  remove it: only what is in files.txt (the release's own list of its files), the settings
//                          and Setup's own files; anything else in the folder is the player's and stays
//   Setup.exe /launch      (installed copy; the OpenBVE VR shortcut) check GitHub for a newer release, offer it, then
//                          start the game in the headset. Offline or slow: starts the game straight away.
//   Setup.exe /update [/yes]  (installed copy) check for an update now; /yes installs it without asking
//   Setup.exe /selftest FILE  checks its own parts and writes what it found to FILE (vr-dev/tools/test-setup.py)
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
using System.Xml;
using System.IO.Compression;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("OpenBVE VR Setup")]
[assembly: AssemblyProduct("OpenBVE VR")]
[assembly: AssemblyVersion("1.5.2.0")]

namespace OpenBveVrSetup
{
	internal static class Program
	{
		internal const string Product = "OpenBVE VR";
		internal const string Version = "1.5.2";
		internal const string R142 = "R142 Route System Update v1.0.1";
		private const string Busy = "OpenBVE VR's Setup is open and busy. Finish there first.";

		[STAThread]
		private static int Main(string[] args)
		{
			Application.EnableVisualStyles();
			Application.SetCompatibleTextRenderingDefault(false);
			string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";
			string here = Path.GetDirectoryName(Application.ExecutablePath);
			if (mode == "/selftest")
			{
				return SelfTest.Run(args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "setup-selftest.txt"));
			}
			if (mode == "/uninstall")
			{
				bool quiet = Array.IndexOf(args, "/yes") >= 0;
				using (OnlyOne one = new OnlyOne(10000))
				{
					if (one.Mine) return Uninstall(here, quiet) ? 0 : 1;
				}
				if (!quiet) MessageBox.Show(Busy, Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
				return 1;
			}
			if (mode == "/launch" || mode == "/update")
			{
				bool launching = mode == "/launch", noBoxes = Array.IndexOf(args, "/yes") >= 0;
				using (OnlyOne one = new OnlyOne(launching ? 0 : 10000))
				{
					if (one.Mine) return Updater.Run(here, launching, noBoxes);
				}
				if (launching && OnlyOne.Starting) return 0; // the shortcut clicked twice: the first one is starting the game
				if (!noBoxes) MessageBox.Show(Busy, Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
				return 1;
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
				Application.Run(f); // (one at a time only while it copies: its last page may stay open for as long as you like)
				return 0;
			}
			bool folders = mode == "/folders";
			string payload = Path.Combine(here, Product);
			if (!folders && !File.Exists(Path.Combine(payload, "OpenBve.exe")))
			{
				if (File.Exists(Path.Combine(here, "OpenBve.exe")) && Ours(here))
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

		/// <summary>One argument for another program's command line, in quotes; backslashes before the closing quote are doubled,
		/// or it would be read as part of the argument (a folder that ends in \).</summary>
		internal static string Quote(string s)
		{
			int n = 0;
			while (n < s.Length && s[s.Length - 1 - n] == '\\') n++;
			return "\"" + s + new string('\\', n) + "\"";
		}

		/// <summary>A folder as typed or pasted: without the quotes Explorer's "Copy as path" puts round it.</summary>
		internal static string Clean(string s)
		{
			return s.Trim().Trim('"').Trim();
		}

		/// <summary>What is wrong with an install folder, or null.</summary>
		internal static string BadFolder(string dir, string payload)
		{
			try
			{
				if (dir == "" || !Path.IsPathRooted(dir) || Path.GetPathRoot(dir).Length < 3) return "Choose a full install folder, for example " + DefaultInstallFolder + ".";
				if (payload != null && Same(dir, payload)) return "That is the unzipped download itself. Choose another folder to install to.";
				return null;
			}
			catch (Exception)
			{
				return "That isn't a folder name Windows can use. Choose the folder with Browse.";
			}
		}

		internal static bool Same(string a, string b)
		{
			return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>True for a folder with an OpenBVE VR in it, also one that is damaged (a virus scanner took Setup or the game)
		/// or was cut off half-way.</summary>
		internal static bool Ours(string dir)
		{
			if (Directory.Exists(Path.Combine(dir, @"Data\VrKit"))) return true; // (not by Setup being there: that one can be copied to any folder)
			try { return Array.IndexOf(File.ReadAllLines(Path.Combine(dir, "files.txt")), "OpenBve.exe") >= 0; } catch { return false; }
		}

		/// <summary>True when a folder already holds something and it isn't an OpenBVE VR: Setup must not copy into it.</summary>
		internal static bool HoldsOtherFiles(string dir)
		{
			if (!Directory.Exists(dir) || Ours(dir)) return false;
			bool named = string.Equals(Path.GetFileName(dir.TrimEnd('\\')), Product, StringComparison.OrdinalIgnoreCase);
			foreach (string f in Directory.GetFileSystemEntries(dir))
			{
				string n = Path.GetFileName(f);
				if (n == "setup.log" || n == "setup-latest.log" || n == "_new" || n == "_old" || n == SetupName) continue;
				// what an uninstall left there because it's the player's
				if (named && Directory.Exists(f) && Array.IndexOf(new[] { "userdata", "train", "railway" }, n.ToLowerInvariant()) >= 0) continue;
				return true;
			}
			return false;
		}

		/// <summary>Where it goes when this folder was chosen: there, or in a folder of its own in it if it has other files.</summary>
		internal static string FolderFor(string dir)
		{
			return HoldsOtherFiles(dir) ? Path.Combine(dir, Product) : dir;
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
						foreach (string a in args) if (!a.Equals("/latest", StringComparison.OrdinalIgnoreCase)) pass.Add(Quote(a));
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
				string bad = BadFolder(dir, payload);
				if (bad != null) throw new Exception("/dir=: " + bad);
				if (HoldsOtherFiles(dir)) throw new Exception("/dir= already holds other files: give an empty or a new folder");
				using (OnlyOne one = new OnlyOne(60000))
				{
					if (!one.Mine) throw new Exception("another OpenBVE VR Setup is busy");
					SetupForm f = new SetupForm(false, null, payload);
					log = f.InstallTo(dir, trains, routes, shortcuts);
				}
				int ready = 0;
				foreach (string[] t in Trains(trains, dir)) if (t[2] == "1") { ready++; log += "\r\nVR-ready: " + t[0] + " (" + t[1] + ")"; }
				log = "Installed to " + dir + ". " + ready + " VR-ready train(s).\r\n" + log;
			}
			catch (Exception ex)
			{
				log = "FAILED: " + Why(ex);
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
		internal const string SetupName = "OpenBVE VR Setup.exe";

		/// <summary>The reason an operation failed, in the words of what went wrong first (not "an exception was thrown by...").</summary>
		internal static string Why(Exception ex)
		{
			while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
			return ex.Message;
		}

		/// <summary>The folder OpenBVE VR is installed in, as Windows' list of programs has it, or null.</summary>
		internal static string InstalledFolder
		{
			get
			{
				try
				{
					using (RegistryKey k = Registry.CurrentUser.OpenSubKey(UninstallKey))
					{
						string d = k == null ? null : k.GetValue("InstallLocation") as string;
						return !string.IsNullOrEmpty(d) && Ours(d) ? d : null;
					}
				}
				catch
				{
					return null;
				}
			}
		}

		private static bool Uninstall(string folder, bool yes)
		{
			if (!Ours(folder))
			{
				if (!yes) MessageBox.Show("Run this from the installed copy (Start menu: OpenBVE VR > Uninstall).", Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return false;
			}
			if (!yes && MessageBox.Show("Remove " + Product + " from\n" + folder + "\n\nThe program and its settings go. Your trains, routes and anything else of yours stay, also if they are in that folder.", "Uninstall " + Product, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
			{
				return false;
			}
			try
			{
				NotRunning(folder);
				string used = InUse(folder);
				if (used != null) throw new Exception(used + " is in use. Close RouteViewer, ObjectViewer and the other programs in " + folder + " first, then uninstall again.");
			}
			catch (Exception ex)
			{
				if (!yes) MessageBox.Show(ex.Message, Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return false;
			}
			bool listed = InstalledFolder == null || Same(InstalledFolder, folder); // the shortcuts are this copy's
			if (listed)
			{
				try { if (Directory.Exists(ShortcutFolder)) Directory.Delete(ShortcutFolder, true); } catch { }
				try { if (File.Exists(DesktopShortcut)) File.Delete(DesktopShortcut); } catch { }
				try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
			}
			List<string> left = RemoveOurs(folder);
			if (!yes)
			{
				MessageBox.Show(Product + " has been removed." + (left.Count == 0 ? "" : "\n\nThese aren't part of it, so they are still in " + folder + ":\n" + string.Join("\n", left.GetRange(0, Math.Min(8, left.Count)).ToArray()) + (left.Count > 8 ? "\n..." : "")), Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
			}
			// this program runs from the folder: it goes once we've quit, and the folder too if nothing is left in it (rmdir
			// without /s removes only an empty folder)
			string me = Path.Combine(folder, SetupName);
			string cmd = "/c for /l %i in (1,1,60) do @if exist \"" + me + "\" (ping -n 2 127.0.0.1 >nul & del /q \"" + me + "\" 2>nul) else (rmdir \"" + folder + "\" 2>nul & exit)";
			Process.Start(new ProcessStartInfo("cmd.exe", cmd) { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
			return true;
		}

		/// <summary>Deletes what Setup and the game put in the install folder: the files in files.txt, the settings, Setup's own
		/// leftovers, and then the folders that leaves empty. Whatever else is there is the player's and stays (DESIGN §17.44:
		/// it used to delete the whole folder). Returns what is still there, but for this program.</summary>
		internal static List<string> RemoveOurs(string folder)
		{
			string root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
			List<string> ours = new List<string> { "version.txt", "setup.log", "setup-latest.log", @"Data\VrKit\" + R142 + @"\LeftDoorPanel.png" };
			string list = Path.Combine(folder, "files.txt");
			if (File.Exists(list))
			{
				ours.AddRange(File.ReadAllLines(list));
				ours.Add("files.txt");
			}
			foreach (string rel in ours)
			{
				if (rel.Trim() == "" || rel.IndexOfAny(Path.GetInvalidPathChars()) >= 0) continue;
				string f = Path.GetFullPath(Path.Combine(root, rel.Trim().Replace('/', '\\')));
				if (f.StartsWith(root, StringComparison.OrdinalIgnoreCase)) Delete(f);
			}
			foreach (string f in Directory.GetFiles(folder, SetupName + ".*"))
			{
				if (!string.Equals(Path.GetFileName(f), SetupName, StringComparison.OrdinalIgnoreCase)) Delete(f); // (".*" finds Setup itself too)
			}
			foreach (string d in new[] { "_new", "_old", @"UserData\Settings" }) DeleteFolder(Path.Combine(folder, d));
			DeleteEmpty(folder);
			List<string> left = new List<string>();
			foreach (string f in Directory.GetFileSystemEntries(folder))
			{
				if (!string.Equals(Path.GetFileName(f), SetupName, StringComparison.OrdinalIgnoreCase)) left.Add(Path.GetFileName(f));
			}
			return left;
		}

		/// <summary>A program or library of ours that is running or loaded (Windows doesn't let those be written to), or null.</summary>
		internal static string InUse(string folder)
		{
			List<string> list = new List<string>();
			try { list.AddRange(File.ReadAllLines(Path.Combine(folder, "files.txt"))); } catch { }
			string old = Path.Combine(folder, "_old"); // (the last update's: a program that was open then still runs from there)
			if (Directory.Exists(old)) foreach (string f in Directory.GetFiles(old, "*", SearchOption.AllDirectories)) list.Add(f.Substring(folder.TrimEnd('\\').Length + 1));
			foreach (string rel in list)
			{
				if (!rel.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !rel.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
				try
				{
					string f = Path.Combine(folder, rel);
					if (!File.Exists(f)) continue;
					using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
				}
				catch (IOException) { return rel; }
				catch (UnauthorizedAccessException) { } // read-only: that can be deleted
				catch (ArgumentException) { }
			}
			return null;
		}

		private static void Delete(string file)
		{
			try
			{
				if (!File.Exists(file)) return;
				File.SetAttributes(file, FileAttributes.Normal);
				File.Delete(file);
			}
			catch { }
		}

		/// <summary>Deletes a folder of our own and what's in it, as far as that goes.</summary>
		internal static void DeleteFolder(string folder)
		{
			if (!Directory.Exists(folder)) return;
			try { Directory.Delete(folder, true); return; } catch { }
			try { foreach (string f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) Delete(f); DeleteEmpty(folder); Directory.Delete(folder); } catch { }
		}

		private static void DeleteEmpty(string folder)
		{
			foreach (string d in Directory.GetDirectories(folder))
			{
				if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; // a link to somewhere else
				DeleteEmpty(d);
				try { if (Directory.GetFileSystemEntries(d).Length == 0) Directory.Delete(d); } catch { }
			}
		}

		internal static void Register(string installFolder)
		{
			using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
			{
				if (k == null) return;
				string setup = Path.Combine(installFolder, SetupName);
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

		/// <summary>After an update: the version in Windows' list of programs, if this is the copy listed there.</summary>
		internal static void RegisterVersion(string installFolder, string version)
		{
			try
			{
				if (InstalledFolder == null || !Same(InstalledFolder, installFolder)) return;
				using (RegistryKey k = Registry.CurrentUser.OpenSubKey(UninstallKey, true)) if (k != null) k.SetValue("DisplayVersion", version);
			}
			catch { }
		}

		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		private static extern bool DeleteFile(string name);

		/// <summary>Puts a release into the install folder (UserData is kept), all of it or nothing: first every file next to the
		/// old ones (_new), so a full disk or a bad download changes nothing; then the old files out of the way (_old) and the new
		/// ones in. If one can't be replaced they all go back. Cut off half-way (the power), the next start finishes it, or the
		/// way back (FinishCopy).</summary>
		internal static void CopyGame(string payload, string target, string version, Action<int, int> progress)
		{
			string fresh = Path.Combine(target, "_new"), old = Path.Combine(target, "_old");
			Directory.CreateDirectory(target);
			// one that was cut off comes first: _old may hold the only copy of a file. (If that doesn't go, this release has them all.)
			try { FinishCopy(target); } catch { }
			Delete(Path.Combine(fresh, ReadyMark)); // (before the files it speaks for)
			DeleteFolder(fresh);
			string[] files = Directory.GetFiles(payload, "*", SearchOption.AllDirectories);
			try
			{
				for (int i = 0; i < files.Length; i++)
				{
					string to = Path.Combine(fresh, files[i].Substring(payload.Length).TrimStart('\\'));
					Directory.CreateDirectory(Path.GetDirectoryName(to));
					File.Copy(files[i], to, true);
					File.SetAttributes(to, FileAttributes.Normal);
					Unblock(to);
					if (progress != null && i % 25 == 0) progress(i, files.Length);
				}
				// the release's own list says if any are missing
				string list = Path.Combine(fresh, "files.txt");
				if (File.Exists(list))
				{
					foreach (string rel in File.ReadAllLines(list))
					{
						if (rel.Trim() != "" && !File.Exists(Path.Combine(fresh, rel.Trim()))) throw new Exception("the download is incomplete (" + rel.Trim() + " is missing)");
					}
				}
				// nothing of an earlier update may be in _old when this one's old files go there: if this one had to be undone, it
				// would come back over the files of now. (A program that was open during that update can be renamed, not deleted.)
				Delete(Path.Combine(old, BackMark));
				DeleteFolder(old);
				if (Directory.Exists(old) && Directory.GetFiles(old, "*", SearchOption.AllDirectories).Length > 0) throw new Exception("Files of the last update are still in use. Close RouteViewer, ObjectViewer and the other OpenBVE programs, and try again.");
				// from here on it's finished, also after a power cut: the version, then the files there was nothing of before
				List<string> mark = new List<string> { version };
				foreach (string f in Directory.GetFiles(fresh, "*", SearchOption.AllDirectories))
				{
					string rel = f.Substring(fresh.Length + 1);
					if (!File.Exists(Path.Combine(target, rel))) mark.Add(rel);
					ToDisk(f);
				}
				File.WriteAllLines(Path.Combine(fresh, ReadyMark), mark.ToArray());
			}
			catch
			{
				DeleteFolder(fresh);
				throw;
			}
			MoveIn(target);
		}

		/// <summary>Waits until a file is on the disk itself: Windows writes it seconds later, and after a power cut in between it
		/// is there by name with nothing in it.</summary>
		private static void ToDisk(string file)
		{
			try { using (FileStream f = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read)) f.Flush(true); } catch { }
		}

		/// <summary>In _new once all of a release is there: from then on a copy that was cut off is finished, not undone.</summary>
		private const string ReadyMark = "_ready.txt";
		/// <summary>In _old while a copy that failed is undone (the version there was, then the files that came new): from then on
		/// it is undone, not finished.</summary>
		private const string BackMark = "_back.txt";
		/// <summary>In version.txt while the folder holds files of two versions: every check then offers the newest release, and
		/// the game isn't started.</summary>
		private const string MixedMark = "0.0.0";

		internal static bool IsMixed(string target)
		{
			return VersionText(target) == MixedMark;
		}

		private static string VersionText(string target)
		{
			try { return File.ReadAllText(Path.Combine(target, "version.txt")).Trim(); } catch { return ""; }
		}

		/// <summary>Finishes a copy that the power or a crash cut off, or the way back of one that failed. True: there was one.</summary>
		internal static bool FinishCopy(string target)
		{
			string back = Path.Combine(Path.Combine(target, "_old"), BackMark);
			if (File.Exists(back))
			{
				string stuck = MoveBack(target, File.ReadAllLines(back));
				if (stuck != null) throw new MixedException("an update that failed can't be undone yet", stuck);
				return true;
			}
			if (!File.Exists(Path.Combine(Path.Combine(target, "_new"), ReadyMark)))
			{
				DeleteFolder(Path.Combine(target, "_new"));
				DeleteFolder(Path.Combine(target, "_old")); // (files that were in use then)
				return false;
			}
			MoveIn(target);
			return true;
		}

		/// <summary>The way back: what was moved aside goes back, what only the new version has goes. Returns a file that can't be
		/// put right now, or null: all is as it was.</summary>
		private static string MoveBack(string target, string[] was)
		{
			string old = Path.Combine(target, "_old"), stuck = null;
			for (int i = 1; i < was.Length; i++)
			{
				string f = Path.Combine(target, was[i]);
				if (!Gone(f)) stuck = f;
				else try { if (Directory.GetFileSystemEntries(Path.GetDirectoryName(f)).Length == 0) Directory.Delete(Path.GetDirectoryName(f)); } catch { }
			}
			foreach (string f in Directory.Exists(old) ? Directory.GetFiles(old, "*", SearchOption.AllDirectories) : new string[0])
			{
				string rel = f.Substring(old.Length + 1), to = Path.Combine(target, rel);
				if (rel == BackMark) continue;
				try
				{
					Directory.CreateDirectory(Path.GetDirectoryName(to)); // (it may have gone with its last file, just above)
					if (Gone(to)) Move(f, to);
					else stuck = to;
				}
				catch { stuck = to; }
			}
			string version = Path.Combine(target, "version.txt");
			try
			{
				if (stuck != null) File.WriteAllText(version, MixedMark);
				else if (was[0] == "") Delete(version);
				else File.WriteAllText(version, was[0]);
			}
			catch { }
			if (stuck != null) return stuck;
			DeleteFolder(Path.Combine(target, "_new"));
			DeleteFolder(old);
			return null;
		}

		/// <summary>Deletes a file; a virus scanner that is just looking at it gets a moment. True: it's gone.</summary>
		private static bool Gone(string file)
		{
			for (int i = 0; ; i++)
			{
				Delete(file);
				if (!File.Exists(file)) return true;
				if (i >= 10) return false;
				System.Threading.Thread.Sleep(100);
			}
		}

		private static void MoveIn(string target)
		{
			string fresh = Path.Combine(target, "_new"), old = Path.Combine(target, "_old"), mark = Path.Combine(fresh, ReadyMark);
			string[] ready = File.ReadAllLines(mark);
			string version = ready[0].Trim();
			try
			{
				foreach (string f in Directory.GetFiles(fresh, "*", SearchOption.AllDirectories))
				{
					if (f == mark) continue;
					string rel = f.Substring(fresh.Length + 1), to = Path.Combine(target, rel), aside = Path.Combine(old, rel);
					Directory.CreateDirectory(Path.GetDirectoryName(to));
					if (File.Exists(to))
					{
						Directory.CreateDirectory(Path.GetDirectoryName(aside));
						if (File.Exists(aside)) Delete(aside);
						Move(to, aside);
					}
					Move(f, to);
				}
				// what the last release had and this one hasn't goes the same way (a plugin left behind would still be loaded)
				string was = Path.Combine(old, "files.txt"), now = Path.Combine(target, "files.txt"), root = Path.GetFullPath(target).TrimEnd('\\') + "\\";
				if (File.Exists(was) && File.Exists(now))
				{
					Dictionary<string, bool> have = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
					foreach (string s in File.ReadAllLines(now)) have[s.Trim()] = true;
					foreach (string s in File.ReadAllLines(was))
					{
						string rel = s.Trim();
						if (rel == "" || have.ContainsKey(rel) || rel.IndexOfAny(Path.GetInvalidPathChars()) >= 0) continue;
						string f = Path.GetFullPath(Path.Combine(root, rel)), aside = Path.Combine(old, rel);
						if (!f.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(f)) continue;
						Directory.CreateDirectory(Path.GetDirectoryName(aside));
						if (File.Exists(aside)) Delete(aside);
						Move(f, aside);
						try { if (Directory.GetFileSystemEntries(Path.GetDirectoryName(f)).Length == 0) Directory.Delete(Path.GetDirectoryName(f)); } catch { }
					}
				}
			}
			catch (Exception ex)
			{
				// all of them back as they were, also if that is cut off in its turn
				ready[0] = VersionText(target);
				try
				{
					Directory.CreateDirectory(old);
					File.WriteAllLines(Path.Combine(old, BackMark), ready);
				}
				catch { }
				Delete(mark);
				string stuck = MoveBack(target, ready);
				if (stuck != null) throw new MixedException(ex.Message, stuck);
				throw new Exception(ex.Message + "\n\nClose the other OpenBVE programs (RouteViewer, ObjectViewer, the editors) and try again.", ex);
			}
			File.WriteAllText(Path.Combine(target, "version.txt"), version);
			DeleteFolder(fresh);
			DeleteFolder(old); // one still in use by another program goes at the next start
		}

		/// <summary>A copy failed and couldn't be undone: the folder holds files of two versions.</summary>
		internal sealed class MixedException : Exception
		{
			internal MixedException(string why, string file) : base(why + " (" + file + ")") { }
		}

		/// <summary>Moves a file; a virus scanner that is just looking at it gets a moment.</summary>
		private static void Move(string from, string to)
		{
			for (int i = 0; ; i++)
			{
				try { File.Move(from, to); return; }
				catch (IOException) { if (i >= 10) throw; }
				catch (UnauthorizedAccessException) { if (i >= 10) throw; }
				System.Threading.Thread.Sleep(100);
			}
		}

		/// <summary>Puts a Setup.exe into the install folder, for the shortcuts; the one there may be running (this one), so it is
		/// moved aside, and comes back if the new one can't be put in its place.</summary>
		internal static void PutSetup(string from, string target)
		{
			string me = Path.Combine(target, SetupName), fresh = me + ".new", old = me + "." + DateTime.Now.Ticks + ".old";
			if (Same(from, me)) return;
			File.Copy(from, fresh, true);
			Unblock(fresh);
			bool moved = File.Exists(me);
			if (moved) Move(me, old);
			try
			{
				Move(fresh, me);
			}
			catch
			{
				if (moved && !File.Exists(me)) File.Move(old, me);
				throw;
			}
			Delete(old);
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
				catch (InvalidOperationException) { } // it has just quit
			}
		}

		[DllImport("user32.dll")]
		private static extern bool SetForegroundWindow(IntPtr window);

		[DllImport("user32.dll")]
		private static extern bool IsIconic(IntPtr window);

		[DllImport("user32.dll")]
		private static extern bool ShowWindow(IntPtr window, int command);

		/// <summary>True if the game is already open from this folder, with a window: that one is brought to the front.</summary>
		internal static bool AlreadyOpen(string target)
		{
			foreach (Process p in Process.GetProcessesByName("OpenBve"))
			{
				try
				{
					if (p.MainWindowHandle == IntPtr.Zero || !Same(Path.GetDirectoryName(p.MainModule.FileName), target)) continue;
					if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, 9); // SW_RESTORE
					SetForegroundWindow(p.MainWindowHandle);
					return true;
				}
				catch (System.ComponentModel.Win32Exception) { }
				catch (InvalidOperationException) { }
			}
			return false;
		}

		internal static void Shortcuts(string target, bool desktop)
		{
			string game = Path.Combine(target, "OpenBve.exe");
			string setup = Path.Combine(target, SetupName);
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

		// Windows' own shortcut object. (WScript.Shell, used before, can't write one with letters outside the PC's old code page
		// in its path, so nobody with a Cyrillic or Japanese user name could finish the install.)
		[ComImport, Guid("00021401-0000-0000-C000-000000000046")]
		private class ShellLink { }

		[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
		private interface IShellLinkW
		{
			void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int length, IntPtr findData, uint flags);
			void GetIDList(out IntPtr list);
			void SetIDList(IntPtr list);
			void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int length);
			void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
			void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder folder, int length);
			void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
			void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int length);
			void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
			void GetHotkey(out short key);
			void SetHotkey(short key);
			void GetShowCmd(out int show);
			void SetShowCmd(int show);
			void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int length, out int index);
			void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string file, int index);
			void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string file, uint reserved);
			void Resolve(IntPtr window, uint flags);
			void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
		}

		internal static void Shortcut(string lnk, string target, string arguments, string workingFolder, string description, string icon)
		{
			object link = new ShellLink();
			try
			{
				IShellLinkW l = (IShellLinkW)link;
				l.SetPath(target);
				l.SetArguments(arguments);
				l.SetWorkingDirectory(workingFolder);
				l.SetDescription(description);
				l.SetIconLocation(icon, 0);
				((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(lnk, true);
			}
			finally
			{
				Marshal.FinalReleaseComObject(link);
			}
		}

		/// <summary>The program a shortcut starts (the self-test).</summary>
		internal static string ShortcutTarget(string lnk)
		{
			object link = new ShellLink();
			try
			{
				((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(lnk, 0);
				StringBuilder s = new StringBuilder(1024);
				((IShellLinkW)link).GetPath(s, s.Capacity, IntPtr.Zero, 4);
				return s.ToString();
			}
			finally
			{
				Marshal.FinalReleaseComObject(link);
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
			if (InstalledFolder != null) cfgs.Add(Path.Combine(InstalledFolder, @"UserData\Settings\vrmenu.cfg"));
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
			// OpenBVE keeps the player's own choices in the same file (where packages go, the MSTS folder): those stay, and a
			// package folder only moves along if it was the train or route folder
			string cfg = Path.Combine(settings, "filesystem.cfg");
			List<string> file = new List<string>();
			if (File.Exists(cfg)) file.AddRange(File.ReadAllLines(cfg));
			string wasRoutes = Value(file, "InitialRoute"), wasTrains = Value(file, "InitialTrain");
			string railPackages = Value(file, "RoutePackageInstall"), trainPackages = Value(file, "TrainPackageInstall");
			if (Value(file, "Version") == null) SetValue(file, "Version", "2");
			SetValue(file, "Data", @"$[AssemblyFolder]\Data");
			SetValue(file, "Settings", @"$[AssemblyFolder]\UserData\Settings");
			SetValue(file, "InitialRoute", routes);
			SetValue(file, "InitialTrain", trains);
			if (railPackages == null || wasRoutes == null || SameText(railPackages, Railway(wasRoutes))) SetValue(file, "RoutePackageInstall", Railway(routes));
			if (trainPackages == null || wasTrains == null || SameText(trainPackages, wasTrains)) SetValue(file, "TrainPackageInstall", trains);
			if (Value(file, "OtherPackageInstall") == null) SetValue(file, "OtherPackageInstall", @"$[AssemblyFolder]\UserData\Other");
			if (Value(file, "LoksimPackageInstall") == null) SetValue(file, "LoksimPackageInstall", @"$[AssemblyFolder]\UserData\Loksim");
			File.WriteAllLines(cfg, file.ToArray(), new UTF8Encoding(true));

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

			return PanelPicture(installFolder, trains);
		}

		/// <summary>The R142's left door panel is made from the train's own panel picture: copies it from the player's R142.
		/// Returns a line for the player ("" when there is no R142). It's an extra: if it can't be copied, all else goes on.</summary>
		internal static string PanelPicture(string installFolder, string trains)
		{
			string kit = Path.Combine(installFolder, @"Data\VrKit\" + R142), to = Path.Combine(kit, "LeftDoorPanel.png");
			try
			{
				const string picture = @"3D  cab\MDC.png";
				string mdc = Path.Combine(Path.Combine(trains, R142), picture);
				if (!Directory.Exists(kit) || !Directory.Exists(trains)) return "";
				if (!File.Exists(mdc))
				{
					// an R142 in a folder of another name
					mdc = null;
					foreach (string d in Directory.GetDirectories(trains))
					{
						if (!File.Exists(Path.Combine(d, picture)) || KitFor(d, Path.GetDirectoryName(kit)) != Path.Combine(kit, "vr.xml")) continue;
						mdc = Path.Combine(d, picture);
						break;
					}
					if (mdc == null) return "";
				}
				if (File.Exists(to)) File.SetAttributes(to, FileAttributes.Normal);
				File.Copy(mdc, to, true);
				File.SetAttributes(to, FileAttributes.Normal); // a read-only one couldn't be replaced next time
				return "The R142's second door panel picture was copied from your R142.";
			}
			catch (Exception ex)
			{
				return "The R142's second door panel picture couldn't be copied (" + ex.Message + "), so that panel stays grey.";
			}
		}

		/// <summary>The folder route packages go in: the one above "Route".</summary>
		private static string Railway(string routes)
		{
			string r = routes.TrimEnd('\\');
			return string.Equals(Path.GetFileName(r), "Route", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(r) : routes;
		}

		private static bool SameText(string a, string b)
		{
			return string.Equals(Expand(a).TrimEnd('\\'), Expand(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>The value of a key in key=value lines, or null.</summary>
		internal static string Value(List<string> lines, string key)
		{
			foreach (string l in lines)
			{
				int e = l.IndexOf('=');
				if (e > 0 && string.Equals(l.Substring(0, e).Trim(), key, StringComparison.OrdinalIgnoreCase)) return l.Substring(e + 1).Trim();
			}
			return null;
		}

		internal static void SetValue(List<string> lines, string key, string value)
		{
			for (int i = 0; i < lines.Count; i++)
			{
				int e = lines[i].IndexOf('=');
				if (e <= 0 || !string.Equals(lines[i].Substring(0, e).Trim(), key, StringComparison.OrdinalIgnoreCase)) continue;
				lines[i] = key + "=" + value;
				return;
			}
			lines.Add(key + "=" + value);
		}

		private static readonly Dictionary<string, string> shapes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		/// <summary>The kit (vr.xml) for a train's folder: its own, or the one named after the folder, or the one made for the
		/// same cab, which the kit's Cab lines tell; null: none. The game has the same rule (VrCabKit.Find, VrCabShape;
		/// DESIGN §17.49).</summary>
		internal static string KitFor(string train, string kits)
		{
			string own = Path.Combine(train, "vr.xml"), named = Path.Combine(Path.Combine(kits, Path.GetFileName(train)), "vr.xml");
			if (File.Exists(own)) return own;
			if (File.Exists(named)) return named;
			if (!Directory.Exists(kits)) return null;
			foreach (string kit in Directory.GetDirectories(kits))
			{
				string xml = Path.Combine(kit, "vr.xml");
				try
				{
					if (!File.Exists(xml)) continue;
					XmlDocument d = new XmlDocument();
					d.Load(xml);
					XmlNodeList parts = d.SelectNodes("/VrCab/Cab");
					bool same = parts.Count > 0;
					foreach (XmlElement p in parts)
					{
						same = HasPart(Path.Combine(train, p.GetAttribute("part")), p.GetAttribute("shape"));
						if (!same) break;
					}
					if (same) return xml;
				}
				catch (Exception)
				{
					// a kit or a train that can't be read: not this one
				}
			}
			return null;
		}

		/// <summary>The train has that part: the file itself, or, if there's none of that name, one beside it.</summary>
		private static bool HasPart(string file, string shape)
		{
			if (File.Exists(file)) return Shape(file) == shape;
			string folder = Path.GetDirectoryName(file);
			if (!Directory.Exists(folder)) return false;
			foreach (string f in Directory.GetFiles(folder, "*" + Path.GetExtension(file))) if (Shape(f) == shape) return true;
			return false;
		}

		/// <summary>What a model file's lines come to without the pictures it loads, comments and the spaces round them.</summary>
		internal static string Shape(string file)
		{
			FileInfo info = new FileInfo(file);
			string key = info.FullName + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks, shape;
			if (shapes.TryGetValue(key, out shape)) return shape;
			Encoding bytes = Encoding.GetEncoding(28591);
			StringBuilder lines = new StringBuilder();
			foreach (string raw in bytes.GetString(File.ReadAllBytes(file)).Split('\n'))
			{
				string line = raw.Trim(' ', '\t', '\r');
				if (line.Length == 0 || line[0] == ';' || line.StartsWith("load", StringComparison.OrdinalIgnoreCase)) continue;
				lines.Append(line).Append('\n');
			}
			using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
			{
				shape = BitConverter.ToString(sha.ComputeHash(bytes.GetBytes(lines.ToString()))).Replace("-", "").Substring(0, 32).ToLowerInvariant();
			}
			shapes[key] = shape;
			return shape;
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
				string xml = KitFor(d, kits);
				string what;
				if (xml == null)
				{
					what = "no kit: walk, often drive by hand (3D cabs)";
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

	/// <summary>One Setup at a time works on this PC's install: two updaters would delete each other's files, and a shortcut
	/// clicked twice would start two games.</summary>
	internal sealed class OnlyOne : IDisposable
	{
		private readonly System.Threading.Mutex mutex = new System.Threading.Mutex(false, @"Local\OpenBVE VR Setup");
		internal readonly bool Mine;
		private const string StartingName = @"Local\OpenBVE VR starting";
		private static System.Threading.Mutex starting;

		/// <summary>This one is starting the game, until it ends or has something to ask or to download: another click on the
		/// shortcut has nothing to do then.</summary>
		internal static void NowStarting(bool yes)
		{
			if (starting != null) starting.Close();
			starting = yes ? new System.Threading.Mutex(false, StartingName) : null;
		}

		internal static bool Starting
		{
			get
			{
				System.Threading.Mutex m;
				if (!System.Threading.Mutex.TryOpenExisting(StartingName, out m)) return false;
				m.Close();
				return true;
			}
		}

		internal OnlyOne(int waitMs)
		{
			try { Mine = mutex.WaitOne(waitMs); }
			catch (System.Threading.AbandonedMutexException) { Mine = true; } // the last one was closed by force
		}

		public void Dispose()
		{
			if (Mine) mutex.ReleaseMutex();
			mutex.Close();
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

		/// <summary>Does something on a window's own thread, if that window is still there.</summary>
		internal static void Later(Form window, Action what)
		{
			try { window.BeginInvoke(what); } catch (InvalidOperationException) { }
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

		/// <summary>A window that opens in front of the others, also when this program has none open just then (Windows would put it
		/// behind them). The one that says it is starting goes once this one is there.</summary>
		internal static void InFront(Form f, Form starting)
		{
			f.TopMost = true;
			f.Shown += delegate
			{
				f.Activate();
				f.TopMost = false;
				if (starting != null) starting.Hide();
			};
		}

		/// <summary>How high a label must be to show all its text at the width it has.</summary>
		internal static int HeightOf(Label l)
		{
			return TextRenderer.MeasureText(l.Text, l.Font, new Size(l.Width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height; // (as a label draws it)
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
		private readonly Label status = new Label(), xr = new Label(), trainCount = new Label(), folderNote = new Label(), doneText = new Label();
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
			FormClosing += delegate(object s, FormClosingEventArgs e) { if (busy) e.Cancel = true; }; // not in the middle of copying
		}

		private bool busy;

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
			FolderRow(welcome, installBox, Program.InstalledFolder ?? Program.DefaultInstallFolder, y + 22, false, "Install to");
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
			trains.Columns.Add("Train", 240);
			trains.Columns.Add("In VR", 300);
			trains.SetBounds(34, 250, 562, 208);
			folders.Controls.Add(trains);
			trainCount.SetBounds(34, 466, 562, 24);
			trainCount.ForeColor = Look.Dim;
			folders.Controls.Add(trainCount);
			folderNote.SetBounds(34, 492, 562, 24);
			folders.Controls.Add(folderNote);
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

		/// <summary>The last page's text, as long as it is, with the tick box under it.</summary>
		private void SayDone(string text)
		{
			doneText.Text = text;
			doneText.Height = Math.Min(380, Look.HeightOf(doneText) + 4);
			launch.Top = doneText.Bottom + 16;
		}

		/// <summary>Every page the way it can look, one after the other (the self-test).</summary>
		internal IEnumerable<string> EachPage()
		{
			if (!foldersOnly)
			{
				ShowStep(0);
				yield return "the first page";
				CheckDone("v99.0.0", "x.zip", null);
				yield return "a newer one is out";
				CheckDone(null, null, "The remote name could not be resolved: 'api.github.com'. The connection was closed before anything came back.");
				yield return "GitHub can't be reached";
				CheckDone("v" + Program.Version, "x.zip", null);
				yield return "this is the newest";
			}
			SayDone("Installed to " + Program.DefaultInstallFolder + ".\n\nStart it from the Start menu or the desktop: OpenBVE VR. Start your headset's PC app (Quest Link, SteamVR...) first, then put the headset on: the start menu is in front of you.\n\nIn the train, the menu button on the left controller pauses the game.\n\nOne note.\n\nAnother note, about the shortcuts, which couldn't be made for a reason that takes a line or two to tell.");
			for (int i = 0; i < steps.Length; i++)
			{
				ShowStep(i);
				yield return steps[i];
			}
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
			folderNote.Text = !foldersOnly && newest != null && useNewest.Checked ? "OpenBVE VR " + newest + " will be downloaded and installed (Back to choose this download)." : "";
			side.Invalidate();
		}

		private void Next()
		{
			Panel page = foldersOnly ? (step == 0 ? folders : done) : new[] { welcome, folders, installing, done }[step];
			if (page == welcome)
			{
				string dir = Program.Clean(installBox.Text), bad = Program.BadFolder(dir, payload);
				if (bad != null)
				{
					MessageBox.Show(this, bad, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
					return;
				}
				if (Program.HoldsOtherFiles(dir))
				{
					installBox.Text = Program.FolderFor(dir);
					MessageBox.Show(this, "There are other files in " + dir + ", so OpenBVE VR goes into a folder of its own there:\n\n" + installBox.Text + "\n\nPress Next if that's right.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
					return;
				}
				installBox.Text = dir;
				ShowStep(step + 1);
			}
			else if (page == folders)
			{
				string t = Program.Clean(trainBox.Text), r = Program.Clean(routeBox.Text);
				if (!Directory.Exists(t) || !Directory.Exists(r))
				{
					MessageBox.Show(this, "Choose a train folder and a route folder that exist.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
					return;
				}
				if (foldersOnly)
				{
					try
					{
						Program.NotRunning(installed); // its start menu writes the folders it knows back
						string note = Program.SaveFolders(installed, t, r);
						SayDone("The headset's start menu now lists the trains and routes in these folders." + (note == "" ? "" : "\n\n" + note));
						ShowStep(1);
					}
					catch (Exception ex)
					{
						MessageBox.Show(this, "That didn't work:\n\n" + Program.Why(ex), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
					}
					return;
				}
				ShowStep(step + 1);
				if (newest != null && newestZip != null && useNewest.Checked) GetNewest();
				else InstallHere();
			}
			else if (page == done)
			{
				if (launch.Checked)
				{
					try
					{
						// (this program was in that folder already: it starts it as the shortcut does, and first puts right what needs it)
						if (foldersOnly) Process.Start(new ProcessStartInfo(Application.ExecutablePath, "/launch") { WorkingDirectory = installed });
						else Process.Start(new ProcessStartInfo(Path.Combine(installed, "OpenBve.exe"), "/vr=1") { WorkingDirectory = installed });
					}
					catch { }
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
				Look.Later(this, delegate { CheckDone(tag, zip, error); });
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
				if (step == 1) ShowStep(1); // already past the page that asks: this one says what will be installed
			}
			else if (error != null)
			{
				updateText.Text = "Couldn't reach GitHub to check for a newer version, so this download (" + Program.Version + ") will be installed.\n" + error;
				updateText.ForeColor = Look.Warn;
				updateText.Height = 72;
				updateCard.Height = 96;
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
			string dir = Program.Clean(installBox.Text), t = Program.Clean(trainBox.Text), r = Program.Clean(routeBox.Text);
			bool desk = desktop.Checked;
			System.Threading.Thread th = new System.Threading.Thread(delegate()
			{
				string setup = null, error = null;
				try
				{
					setup = Releases.Fetch(url, delegate(int pc)
						{
							if (IsDisposed) throw new OperationCanceledException(); // the window was closed
							Look.Later(this, delegate { bar.Value = Math.Min(100, pc); });
						},
						delegate { Look.Later(this, delegate { status.Text = "Unpacking OpenBVE VR " + version + "..."; bar.Style = ProgressBarStyle.Marquee; }); });
				}
				catch (Exception ex) { error = ex.Message; }
				Look.Later(this, delegate { NewestReady(setup, error, version, dir, t, r, desk); });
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
			List<string[]> list = Program.Trains(Program.Clean(trainBox.Text), foldersOnly ? installed : payload);
			int ready = 0;
			foreach (string[] t in list)
			{
				ListViewItem i = new ListViewItem(new[] { t[0], t[1] });
				if (t[2] == "1") { i.ForeColor = Look.Good; ready++; }
				else i.ForeColor = Color.Gray;
				trains.Items.Add(i);
			}
			trains.EndUpdate();
			trainCount.Text = Directory.Exists(Program.Clean(trainBox.Text))
				? list.Count + " train(s) found, " + ready + " VR-ready."
				: "Choose the folder your OpenBVE trains are in.";
		}

		private void InstallHere()
		{
			ShowStep(foldersOnly ? 0 : 2);
			string t = Program.Clean(trainBox.Text), r = Program.Clean(routeBox.Text);
			busy = true;
			try
			{
				installed = Program.Clean(installBox.Text);
				string bad = Program.BadFolder(installed, payload);
				if (bad != null) throw new Exception(bad);
				// (the first page asks this too, but an older Setup that handed over didn't: a normal OpenBVE would be overwritten)
				installed = Program.FolderFor(installed);
				installBox.Text = installed;
				if (!Directory.Exists(t) || !Directory.Exists(r)) throw new Exception("Choose a train folder and a route folder that exist.");
				string note;
				using (OnlyOne one = new OnlyOne(handoff ? 15000 : 5000)) // (handed over: the older Setup is just closing)
				{
					if (!one.Mine) throw new Exception("Another OpenBVE VR Setup is busy. Let it finish first.");
					note = InstallTo(installed, t, r, true);
				}
				SayDone("Installed to " + installed + ".\n\nStart it from the Start menu" + (desktop.Checked ? " or the desktop" : "") +
				                ": OpenBVE VR. Start your headset's PC app (Quest Link, SteamVR...) first, then put the headset on: the start menu is in front of you." +
				                "\n\nIn the train, the menu button on the left controller pauses the game: settings, and back to the start menu to change the train or route." +
				                (note == "" ? "" : "\n\n" + note));
				ShowStep(3);
			}
			catch (Exception ex)
			{
				MessageBox.Show(this, "That didn't work:\n\n" + Program.Why(ex), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
				ShowStep(1);
			}
			finally
			{
				busy = false;
			}
		}

		/// <summary>The install itself (the silent one shows no window). Returns what the player should know.</summary>
		internal string InstallTo(string target, string trainFolder, string routeFolder, bool shortcuts)
		{
			installed = target;
			Program.NotRunning(target);
			bar.Value = 0;
			status.Text = "Copying OpenBVE VR " + Program.Version + " to " + target + "...";
			Application.DoEvents();
			Program.CopyGame(payload, target, Program.Version, delegate(int i, int n) { bar.Maximum = n + 1; bar.Value = i; Application.DoEvents(); });
			// this program, for changing the folders, updating and uninstalling later
			Program.PutSetup(Application.ExecutablePath, target);
			string note = Program.SaveFolders(target, trainFolder, routeFolder);
			if (shortcuts)
			{
				Program.Register(target);
				try { Program.Shortcuts(target, desktop.Checked); }
				catch (Exception ex) { note = (note == "" ? "" : note + "\n\n") + "The shortcuts couldn't be made (" + Program.Why(ex) + "): start \"OpenBVE VR Setup.exe\" /launch in " + target + " instead."; }
			}
			bar.Value = bar.Maximum;
			return note;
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

		private const string WorkName = "OpenBVE-VR-update";

		/// <summary>A new, empty folder for a download, this program's own.</summary>
		internal static string Work()
		{
			string work = Path.Combine(Path.GetTempPath(), WorkName + "-" + Process.GetCurrentProcess().Id);
			if (Directory.Exists(work)) Directory.Delete(work, true);
			Directory.CreateDirectory(work);
			return work;
		}

		/// <summary>Downloads left behind by earlier Setups (110 MB each): a day later nobody works with them any more.</summary>
		internal static void CleanUp()
		{
			try
			{
				foreach (string d in Directory.GetDirectories(Path.GetTempPath(), WorkName + "*"))
				{
					if (DateTime.Now - Directory.GetLastWriteTime(d) > TimeSpan.FromDays(1)) Program.DeleteFolder(d);
				}
			}
			catch { }
		}

		/// <summary>Latest, but never longer than this in all (a name server that doesn't answer keeps a request for 15 s and
		/// more); the window that says it's starting stays alive meanwhile.</summary>
		internal static void Ask(int timeoutMs, out string tag, out string zip, out string notes, out string error)
		{
			string t = null, z = null, n = null, e = null;
			System.Threading.Thread w = new System.Threading.Thread(delegate()
			{
				try { Latest(timeoutMs, out t, out z, out n); }
				catch (Exception ex) { e = ex.Message; }
			});
			w.IsBackground = true;
			w.Start();
			Stopwatch s = Stopwatch.StartNew();
			while (!w.Join(30))
			{
				Application.DoEvents();
				if (s.ElapsedMilliseconds < timeoutMs) continue;
				tag = zip = notes = null;
				error = "no answer in " + timeoutMs / 1000 + " s";
				return;
			}
			tag = t;
			zip = z;
			notes = n;
			error = e;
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
			return "/handoff " + Program.Quote("/dir=" + dir) + " " + Program.Quote("/trains=" + trains) + " " + Program.Quote("/routes=" + routes) + " /desktop=" + (desktop ? "1" : "0") + " /start=" + (start ? "1" : "0");
		}
	}

	/// <summary>Updates an installed copy from GitHub's newest release.</summary>
	internal static class Updater
	{
		internal static int Run(string here, bool launch, bool yes)
		{
			string exe = Path.Combine(here, "OpenBve.exe");
			if (!Program.Ours(here))
			{
				if (!yes) MessageBox.Show("Run this from the installed OpenBVE VR.", Program.Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return 1;
			}
			if (launch && Program.AlreadyOpen(here))
			{
				// (on top: its window has just come to the front)
				if (!yes) MessageBox.Show("OpenBVE VR is already open. If it isn't in your headset, close its window and start it again.", Program.Product, MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, (MessageBoxOptions)0x40000);
				return 0;
			}
			if (launch) OnlyOne.NowStarting(true);
			foreach (string old in Directory.GetFiles(here, Program.SetupName + "*.old")) // (PutSetup's; another .old is the player's)
			{
				try { File.Delete(old); } catch { }
			}
			Releases.CleanUp();
			StartingForm starting = null;
			if (!yes)
			{
				starting = new StartingForm(launch ? "Starting OpenBVE VR..." : "Looking for a newer version...");
				starting.Show();
				starting.Refresh();
			}
			try
			{
				Program.NotRunning(here);
				if (Program.FinishCopy(here)) Log(here, "put right an update that was cut off: now " + Installed(here));
			}
			catch (Exception ex) { Log(here, "couldn't finish an update that was cut off: " + ex.Message); }
			Version installed = File.Exists(exe) ? Installed(here) : new Version(0, 0, 0); // 0.0.0: damaged, any release puts it right
			bool damaged = Wrong(here) != null;
			Dictionary<string, string> cfg = Program.ReadCfg(Path.Combine(here, @"UserData\Settings\update.cfg"));
			bool check = !launch || damaged || !cfg.ContainsKey("check") || cfg["check"] != "0";
			string tag = null, zip = null, notes = null, error = null;
			if (check) Releases.Ask(launch ? 4000 : 15000, out tag, out zip, out notes, out error);
			Version latest = Releases.Parse(tag);
			Log(here, "installed " + installed + ", latest " + (tag ?? "?") + (zip == null ? "" : " (" + zip + ")") + (error == null ? "" : ", check failed: " + error) + (check ? "" : ", check off (update.cfg)"));
			int code = 0;
			string skipFile = Path.Combine(here, @"UserData\Settings\update-skip.txt");
			bool skipped = false;
			try { skipped = launch && !damaged && latest != null && File.Exists(skipFile) && File.ReadAllText(skipFile).Trim() == latest.ToString(); } catch { }
			if (latest != null && zip != null && latest > installed && !skipped)
			{
				AskForm.Answer answer = AskForm.Answer.Update;
				OnlyOne.NowStarting(false);
				if (!yes)
				{
					using (AskForm ask = new AskForm(here, latest.ToString(), damaged ? null : installed.ToString(), notes, launch && !damaged))
					{
						Look.InFront(ask, starting);
						Application.Run(ask);
						answer = ask.Chosen;
					}
				}
				if (answer == AskForm.Answer.Skip)
				{
					try { File.WriteAllText(skipFile, latest.ToString()); } catch { }
				}
				if (answer == AskForm.Answer.Update)
				{
					UpdateForm f = new UpdateForm(here, zip, latest.ToString(), !yes && !launch, !yes);
					Look.InFront(f, starting);
					Application.Run(f);
					code = f.Ok ? 0 : 1;
				}
				if (launch) OnlyOne.NowStarting(true);
				if (starting != null && launch)
				{
					starting.Show();
					starting.Refresh();
				}
			}
			else if (!launch && !yes)
			{
				string news = error != null ? "Couldn't reach GitHub to check for updates:\n" + error : damaged ? "GitHub has no newer OpenBVE VR to offer just now." : "You have the newest OpenBVE VR (" + installed + ").";
				// (over the window that says it is looking: with none of its own open, Windows puts a new one behind the others)
				MessageBox.Show(starting, news + (damaged ? "\n\n" + Wrong(here) + PutRight : ""), Program.Product, MessageBoxButtons.OK, error != null || damaged ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
			}
			string wrong = Wrong(here);
			if (launch && wrong != null)
			{
				Log(here, "not started: " + wrong);
				OnlyOne.NowStarting(false);
				if (!yes) MessageBox.Show(starting, wrong + PutRight, Program.Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
				if (starting != null) starting.Dispose();
				return 1;
			}
			if (launch)
			{
				// an R142 that was added after installing
				if (!File.Exists(Path.Combine(here, @"Data\VrKit\" + Program.R142 + @"\LeftDoorPanel.png")))
				{
					string t;
					if (Program.ReadCfg(Path.Combine(here, @"UserData\Settings\vrmenu.cfg")).TryGetValue("trainfolder", out t)) Program.PanelPicture(here, t);
				}
				Process game = Process.Start(new ProcessStartInfo(Path.Combine(here, "OpenBve.exe"), "/vr=1") { WorkingDirectory = here });
				// until its window is there, another click on the shortcut does nothing (OnlyOne)
				Stopwatch s = Stopwatch.StartNew();
				try { while (!game.HasExited && !game.WaitForInputIdle(50) && s.ElapsedMilliseconds < 20000) Application.DoEvents(); } catch (InvalidOperationException) { }
			}
			if (starting != null) starting.Dispose();
			return code;
		}

		private const string PutRight = "\n\nRestart the PC and start this again, or download OpenBVE VR from github.com/xorc7st/OpenBVE-VR/releases and run its Setup: that puts it right, and your settings stay.";

		/// <summary>What is wrong with this copy, so that it can't be played, or null.</summary>
		internal static string Wrong(string here)
		{
			if (!File.Exists(Path.Combine(here, "OpenBve.exe"))) return "OpenBve.exe is missing (a virus scanner may have taken it away).";
			return Program.IsMixed(here) ? "An update stopped half-way and couldn't be undone, so the files here are of two versions." : null;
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

	/// <summary>"Starting OpenBVE VR..." and the like: something to see while GitHub is asked and the game starts.</summary>
	internal sealed class StartingForm : Form
	{
		internal StartingForm(string text)
		{
			FormBorderStyle = FormBorderStyle.None;
			StartPosition = FormStartPosition.CenterScreen;
			ShowInTaskbar = false;
			BackColor = Look.Side;
			Font = new Font("Segoe UI Semibold", 12f);
			ClientSize = new Size(320, 64);
			Controls.Add(new Panel { Bounds = new Rectangle(0, 0, 320, 4), BackColor = Look.Accent });
			Controls.Add(new Label { Text = text, ForeColor = Look.SideText, TextAlign = ContentAlignment.MiddleCenter, Bounds = new Rectangle(0, 4, 320, 60) });
		}
	}

	/// <summary>"A newer version is out": update now, not now, or skip this version. Started from the shortcut it doesn't wait
	/// for ever: the player may have the headset on already, so after a while the game starts as it is.</summary>
	internal sealed class AskForm : Form
	{
		internal enum Answer { NotNow, Update, Skip }
		internal Answer Chosen = Answer.NotNow;
		private int left;

		internal AskForm(string here, string version, string installed, string notes, bool hurry)
		{
			Text = "OpenBVE VR update";
			Font = new Font("Segoe UI", 9.75f);
			FormBorderStyle = FormBorderStyle.FixedSingle;
			MaximizeBox = MinimizeBox = false;
			StartPosition = FormStartPosition.CenterScreen;
			BackColor = Look.Page;
			ClientSize = new Size(560, 380);
			try { Icon = Icon.ExtractAssociatedIcon(Path.Combine(here, "OpenBve.exe")); } catch { }
			Panel head = new Panel { Bounds = new Rectangle(0, 0, 560, 52), BackColor = Look.Side };
			head.Controls.Add(new Label { Text = "OpenBVE VR " + version + " is out", ForeColor = Look.SideText, Font = new Font("Segoe UI Semibold", 13f), AutoSize = true, Location = new Point(18, 14) });
			Controls.Add(head);
			Controls.Add(new Label { Text = (installed != null ? "You have " + installed + "." : "Files are missing or mixed up in your copy; this puts it right.") + " It takes a minute; your settings, trains and routes are kept.", ForeColor = Look.Text, TextAlign = ContentAlignment.MiddleLeft, Bounds = new Rectangle(20, 56, 520, 38) });
			TextBox news = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Look.Card, BorderStyle = BorderStyle.FixedSingle, Bounds = new Rectangle(20, 96, 520, 190), Text = (notes ?? "").Replace("\n", "\r\n"), TabStop = false };
			Controls.Add(news);
			Label count = new Label { ForeColor = Look.Dim, Bounds = new Rectangle(20, 294, 520, 22) };
			Controls.Add(count);
			Button now = Look.Primary("Update now"), later = Look.Secondary("Not now"), skip = Look.Secondary("Skip this version");
			now.SetBounds(400, 328, 140, 36);
			later.SetBounds(280, 328, 108, 36);
			skip.SetBounds(20, 328, 150, 36);
			now.Click += delegate { Chosen = Answer.Update; Close(); };
			later.Click += delegate { Close(); };
			skip.Click += delegate { Chosen = Answer.Skip; Close(); };
			Controls.Add(now);
			Controls.Add(later);
			Controls.Add(skip);
			AcceptButton = now;
			CancelButton = later;
			Shown += delegate { ActiveControl = now; };
			if (!hurry) return;
			left = 25;
			count.Text = "The game starts without it in " + left + " s.";
			Timer tick = new Timer { Interval = 1000 };
			Point mouse = Cursor.Position;
			tick.Tick += delegate
			{
				left--;
				if (Cursor.Position != mouse) // somebody is at the PC, reading: once the mouse is still it starts afresh
				{
					mouse = Cursor.Position;
					left = 25;
				}
				if (left <= 0) Close();
				else count.Text = "The game starts without it in " + left + " s.";
			};
			FormClosed += delegate { tick.Dispose(); };
			tick.Start();
		}
	}

	/// <summary>The update's window: a header in the setup's colours, what's happening and a bar.</summary>
	internal sealed class UpdateForm : Form
	{
		private readonly string here, url, version;
		private readonly bool tell, tellFailure;
		private readonly Label label = new Label();
		private readonly ProgressBar bar = new ProgressBar();
		internal bool Ok;
		/// <summary>The update failed and couldn't be undone: the folder holds two versions' files.</summary>
		private bool mixed;
		private readonly Button cancel = Look.Secondary("Cancel");
		private volatile bool stop;

		internal UpdateForm(string here, string url, string version, bool tell, bool tellFailure)
		{
			this.here = here;
			this.url = url;
			this.version = version;
			this.tell = tell;
			this.tellFailure = tellFailure;
			Text = "Updating OpenBVE VR";
			Font = new Font("Segoe UI", 9.75f);
			FormBorderStyle = FormBorderStyle.FixedSingle;
			MaximizeBox = MinimizeBox = false;
			ControlBox = false;
			StartPosition = FormStartPosition.CenterScreen;
			BackColor = Look.Page;
			ClientSize = new Size(500, 182);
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
			cancel.SetBounds(370, 134, 110, 34);
			cancel.TabStop = false; // (the only button: Enter or the space bar pressed once more would call the update off)
			cancel.Click += delegate
			{
				stop = true; // (the download's thread ends at its next step)
				Updater.Log(here, "update called off");
				Close();
			};
			Controls.Add(label);
			Controls.Add(bar);
			Controls.Add(cancel);
			Shown += delegate { Start(); };
		}

		private void Start()
		{
			System.Threading.Thread t = new System.Threading.Thread(delegate()
			{
				string setup = null, error = null;
				try
				{
					Program.NotRunning(here); // before a minute of downloading, too
					string work = Releases.Work();
					string zip = Path.Combine(work, Path.GetFileName(url));
					Releases.Download(url, zip, delegate(int pc)
					{
						if (stop) throw new OperationCanceledException();
						Look.Later(this, delegate { bar.Value = Math.Min(100, pc); });
					});
					Look.Later(this, delegate { label.Text = "Unpacking OpenBVE VR " + version + "..."; bar.Value = 0; });
					setup = Path.Combine(Releases.Unpack(zip, Path.Combine(work, "unzipped")), "Setup.exe");
				}
				catch (Exception ex) { error = ex.Message; }
				Look.Later(this, delegate
				{
					if (stop) return;
					if (error != null) { Fail(error); return; }
					cancel.Enabled = false;
					label.Text = "Installing OpenBVE VR " + version + "...";
					try { Apply(setup); }
					catch (Program.MixedException ex) { mixed = true; Fail(ex.Message); }
					catch (Exception ex) { Fail(Program.Why(ex)); }
				});
			});
			t.IsBackground = true;
			t.Start();
		}

		private void Apply(string setup)
		{
			string payload = Path.Combine(Path.GetDirectoryName(setup), Program.Product);
			Program.NotRunning(here);
			Program.CopyGame(payload, here, version, delegate(int i, int n) { bar.Maximum = n + 1; bar.Value = i; Application.DoEvents(); });
			Ok = true; // the game itself is the new one from here on
			// this program is running: PutSetup moves it aside (Windows allows that) and puts the new one in its place
			try { Program.PutSetup(setup, here); }
			catch (Exception ex) { Updater.Log(here, "the game is " + version + ", but its Setup couldn't be replaced: " + ex.Message); }
			Program.RegisterVersion(here, version);
			string t;
			if (Program.ReadCfg(Path.Combine(here, @"UserData\Settings\vrmenu.cfg")).TryGetValue("trainfolder", out t)) Program.PanelPicture(here, t);
			Program.DeleteFolder(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(setup)))); // Work()\unzipped\OpenBVE-VR-x
			Updater.Log(here, "updated to " + version);
			if (tell) MessageBox.Show(this, "OpenBVE VR is now " + version + ".", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
			Close();
		}

		private void Fail(string why)
		{
			Updater.Log(here, "update failed: " + why);
			if (tellFailure)
			{
				MessageBox.Show(this, (mixed ? "The update stopped half-way, and some files couldn't be put back. Close every OpenBVE program and update again (Start menu: Check for Updates):\n\n"
					: "The update didn't work. Nothing was changed:\n\n") + why + "\n\nYou can also download it from github.com/xorc7st/OpenBVE-VR/releases.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
			}
			Close();
		}
	}

	/// <summary>Setup.exe /selftest FILE: checks of the parts that need no window, in a folder of its own under the temp folder.
	/// vr-dev/tools/test-setup.py runs it, and whole installs, updates and uninstalls of a small stand-in release.</summary>
	internal static class SelfTest
	{
		private static readonly StringBuilder log = new StringBuilder();
		private static int good, bad;

		private static void Check(bool ok, string what)
		{
			log.AppendLine((ok ? "ok    " : "WRONG ") + what);
			if (ok) good++; else bad++;
		}

		private static void Part(string name, Action checks)
		{
			try { checks(); }
			catch (Exception ex) { Check(false, name + ": " + ex); }
		}

		private static bool Throws(Action a)
		{
			try { a(); return false; } catch { return true; }
		}

		[DllImport("shell32.dll", SetLastError = true)]
		private static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string line, out int count);

		/// <summary>The texts in a window that don't fit: a label too low for its lines, or one that runs out of its page.</summary>
		private static void Cut(Control c, string page, List<string> found)
		{
			foreach (Control x in c.Controls)
			{
				Label l = x as Label;
				if (l != null && l.Text.Length > 0)
				{
					int high = l.AutoSize ? l.PreferredHeight : Look.HeightOf(l), wide = l.AutoSize ? l.PreferredWidth : l.Width;
					string s = page + ": " + (l.Text.Length > 40 ? l.Text.Substring(0, 40) + "..." : l.Text);
					if ((high > l.Height + 1 && !l.AutoSize || l.Top + Math.Max(high, l.Height) > c.ClientSize.Height || l.Left + wide > c.ClientSize.Width) && !found.Contains(s)) found.Add(s);
				}
				Button b = x as Button;
				if (b != null && TextRenderer.MeasureText(b.Text, b.Font).Width > b.Width - 6) found.Add(page + ": the button " + b.Text);
				Cut(x, page, found);
			}
		}

		private static string[] Split(string line)
		{
			int n;
			IntPtr p = CommandLineToArgvW("x.exe " + line, out n);
			string[] a = new string[n - 1];
			for (int i = 1; i < n; i++) a[i - 1] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(p, i * IntPtr.Size));
			return a;
		}

		private static void Put(string file, string text)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(file));
			File.WriteAllText(file, text);
		}

		private static string Text(string file)
		{
			return File.Exists(file) ? File.ReadAllText(file) : null;
		}

		/// <summary>A stand-in release: a few files with the version in them, and its list.</summary>
		private static string Release(string root, string version, params string[] more)
		{
			string p = Path.Combine(root, "release " + version);
			List<string> files = new List<string> { "OpenBve.exe", "OpenBveApi.dll", "TrainManager.dll", @"Plugins\Route.dll", @"Data\VrKit\" + Program.R142 + @"\vr.xml" };
			files.AddRange(more);
			foreach (string f in files) Put(Path.Combine(p, f), f + " " + version);
			File.WriteAllLines(Path.Combine(p, "files.txt"), files.ToArray());
			return p;
		}

		internal static int Run(string report)
		{
			string root = Path.Combine(Path.GetTempPath(), "openbvevr-setup-test-" + Process.GetCurrentProcess().Id);
			Program.DeleteFolder(root);
			Directory.CreateDirectory(root);
			Part("folders as typed", delegate
			{
				Check(Program.Clean("  \"D:\\Open BVE\\Train\" ") == @"D:\Open BVE\Train", "a folder pasted with quotes");
				Check(Program.BadFolder(@"D:\OpenBVE VR", null) == null, "a good install folder");
				foreach (string s in new[] { "", "C:foo", "OpenBVE", @"D:\a<b", "\"D:\\x\"", @"\x" }) Check(Program.BadFolder(s, null) != null, "a bad install folder is refused with words: " + s);
				Check(Program.BadFolder(root, root + "\\") != null, "the unzipped download itself is refused");
			});
			Part("arguments", delegate
			{
				foreach (string d in new[] { @"D:\VR", @"D:\VR\", @"D:\", @"C:\A & B\x y\", @"C:\100%\\" })
				{
					string[] a = Split(Releases.HandOffArguments(d, d, d, true, false));
					Check(a.Length == 6 && Program.Arg(a, "/dir=", null) == d && Program.Arg(a, "/trains=", null) == d && Program.Arg(a, "/routes=", null) == d && Program.Arg(a, "/start=", null) == "0", "handed over whole: " + d);
				}
			});
			Part("shortcuts", delegate
			{
				foreach (string name in new[] { "plain", "\u0418\u0432\u0430\u043d", "\u592a\u90ce", "\u0141ukasz", "Ren\u00e9", "a & b" })
				{
					string d = Path.Combine(root, name), target = Path.Combine(d, "OpenBve.exe"), lnk = Path.Combine(d, "OpenBVE VR.lnk");
					Put(target, "x");
					Program.Shortcut(lnk, target, "/launch", d, "a test", target);
					Check(string.Equals(Program.ShortcutTarget(lnk), target, StringComparison.OrdinalIgnoreCase), "a shortcut in a folder named " + name);
				}
			});
			Part("settings", delegate
			{
				string inst = Path.Combine(root, "settings"), cfg = Path.Combine(inst, @"UserData\Settings\filesystem.cfg");
				Program.SaveFolders(inst, @"D:\A\Train", @"D:\A\Railway\Route");
				List<string> l = new List<string>(File.ReadAllLines(cfg));
				Check(Program.Value(l, "InitialTrain") == @"D:\A\Train" && Program.Value(l, "RoutePackageInstall") == @"D:\A\Railway" && Program.Value(l, "Data") == @"$[AssemblyFolder]\Data", "a first filesystem.cfg");
				Program.SetValue(l, "OtherPackageInstall", @"E:\Other");
				Program.SetValue(l, "MSTSTrainset", @"E:\MSTS\Trains");
				Program.SetValue(l, "TrainPackageInstall", @"E:\My trains");
				File.WriteAllLines(cfg, l.ToArray());
				Put(Path.Combine(inst, @"UserData\Settings\vrmenu.cfg"), "trainFolder=D:\\A\\Train\r\nrole=conductor\r\n");
				Program.SaveFolders(inst, @"D:\B\Train", @"D:\B\Railway\Route");
				l = new List<string>(File.ReadAllLines(cfg));
				Check(Program.Value(l, "OtherPackageInstall") == @"E:\Other" && Program.Value(l, "MSTSTrainset") == @"E:\MSTS\Trains" && Program.Value(l, "TrainPackageInstall") == @"E:\My trains", "the player's own OpenBVE folders stay");
				Check(Program.Value(l, "InitialTrain") == @"D:\B\Train" && Program.Value(l, "RoutePackageInstall") == @"D:\B\Railway", "the folders that follow the choice move along");
				Check(Text(Path.Combine(inst, @"UserData\Settings\vrmenu.cfg")).Contains("role=conductor"), "the start menu's last role stays");
			});
			Part("install, update, uninstall", delegate
			{
				string inst = Path.Combine(root, "game"), exe = Path.Combine(inst, "OpenBve.exe"), dll = Path.Combine(inst, "TrainManager.dll");
				Program.CopyGame(Release(root, "1.0.0", "Old.dll"), inst, "1.0.0", null);
				Check(Text(exe) == "OpenBve.exe 1.0.0" && Text(Path.Combine(inst, "version.txt")) == "1.0.0" && !Directory.Exists(Path.Combine(inst, "_new")), "a new install");
				Put(Path.Combine(inst, "OpenBVE VR Setup.exe"), "setup 1");
				Put(Path.Combine(inst, @"UserData\Settings\vr.cfg"), "mine");
				string two = Release(root, "2.0.0", "New.dll");
				using (File.Open(dll, FileMode.Open, FileAccess.Read, FileShare.Read))
				{
					Check(Throws(delegate { Program.CopyGame(two, inst, "2.0.0", null); }), "an update with a file in use says so");
				}
				bool allOld = true;
				foreach (string f in new[] { "OpenBve.exe", "OpenBveApi.dll", "TrainManager.dll", "Old.dll", @"Plugins\Route.dll" }) allOld &= Text(Path.Combine(inst, f)) == f + " 1.0.0";
				Check(allOld && Text(Path.Combine(inst, "version.txt")) == "1.0.0" && !Directory.Exists(Path.Combine(inst, "_old")), "and leaves every old file as it was");
				Check(!File.Exists(Path.Combine(inst, "New.dll")) && !Directory.Exists(Path.Combine(inst, "_new")), "without what only the new version has");
				// the way back doesn't get through either: a file that just went in is held by another program
				Put(Path.Combine(inst, @"_old\TrainManager.dll"), "TrainManager.dll 1.0.0");
				File.WriteAllLines(Path.Combine(inst, @"_old\_back.txt"), new[] { "1.0.0", "New.dll", @"New folder\New2.dll" });
				Put(dll, "TrainManager.dll 2.0.0");
				Put(Path.Combine(inst, "New.dll"), "New.dll 2.0.0");
				Put(Path.Combine(inst, @"New folder\New2.dll"), "New2.dll 2.0.0");
				using (File.Open(dll, FileMode.Open, FileAccess.Read, FileShare.Read))
				{
					Check(Throws(delegate { Program.FinishCopy(inst); }) && Program.IsMixed(inst) && Updater.Installed(inst) == new Version(0, 0, 0), "a way back that is stuck counts as damaged, never as the new version");
				}
				Check(Program.FinishCopy(inst) && Text(dll) == "TrainManager.dll 1.0.0" && Text(Path.Combine(inst, "version.txt")) == "1.0.0" && !File.Exists(Path.Combine(inst, "New.dll")) && !Directory.Exists(Path.Combine(inst, "New folder")) && !Directory.Exists(Path.Combine(inst, "_old")), "and the next start brings it to its end");
				File.Delete(Path.Combine(two, "New.dll"));
				Check(Throws(delegate { Program.CopyGame(two, inst, "2.0.0", null); }) && Text(exe) == "OpenBve.exe 1.0.0", "an incomplete download changes nothing");
				Put(Path.Combine(two, "New.dll"), "New.dll 2.0.0");
				// the power goes in the middle of an update: some files are new, the rest still wait in _new
				Program.CopyGame(two, inst, "2.0.0", null);
				Directory.CreateDirectory(Path.Combine(inst, "_new"));
				File.Move(dll, Path.Combine(inst, @"_new\TrainManager.dll"));
				Put(dll, "TrainManager.dll 1.0.0");
				Put(Path.Combine(inst, @"_new\_ready.txt"), "2.0.0");
				Check(Program.FinishCopy(inst) && Text(dll) == "TrainManager.dll 2.0.0" && Text(exe) == "OpenBve.exe 2.0.0" && Text(Path.Combine(inst, "version.txt")) == "2.0.0", "an update cut off half-way is finished at the next start");
				Check(!Program.FinishCopy(inst), "and only once");
				Check(Text(Path.Combine(inst, @"UserData\Settings\vr.cfg")) == "mine", "the settings stay");
				Check(!File.Exists(Path.Combine(inst, "Old.dll")) && !Text(Path.Combine(inst, "files.txt")).Contains("Old.dll"), "a file only the older release had is gone");
				// a program that was open during that update still runs from _old
				string three = Release(root, "3.0.0"), aside = Path.Combine(inst, @"_old\TrainManager.dll");
				Put(aside, "TrainManager.dll 1.0.0");
				using (File.Open(aside, FileMode.Open, FileAccess.Read, FileShare.Read))
				{
					Check(Program.InUse(inst) == @"_old\TrainManager.dll", "a program of the last update that still runs is noticed before an uninstall");
					Check(Throws(delegate { Program.CopyGame(three, inst, "3.0.0", null); }) && Text(dll) == "TrainManager.dll 2.0.0" && Text(exe) == "OpenBve.exe 2.0.0" && Text(Path.Combine(inst, "version.txt")) == "2.0.0", "and stops the next update, which would have put its old files back");
				}
				Check(!Program.FinishCopy(inst) && !Directory.Exists(Path.Combine(inst, "_old")), "and goes at the next start, once it is closed");
				// the way back when a file's folder went with its last file
				Put(Path.Combine(inst, @"_old\Gone folder\A.dll"), "A.dll 2.0.0");
				Put(Path.Combine(inst, @"_old\_back.txt"), "2.0.0\r\nNot there.dll");
				Check(Program.FinishCopy(inst) && Text(Path.Combine(inst, @"Gone folder\A.dll")) == "A.dll 2.0.0" && Text(Path.Combine(inst, "version.txt")) == "2.0.0", "a file goes back into a folder that has gone");
				Program.DeleteFolder(Path.Combine(inst, "Gone folder"));
				// cut off, and then a Setup is run instead of the shortcut, from an incomplete download: the file in _old is the only one there is
				File.Delete(exe);
				Put(Path.Combine(inst, @"_old\OpenBve.exe"), "OpenBve.exe 2.0.0");
				Put(Path.Combine(inst, @"_old\_back.txt"), "2.0.0");
				File.Delete(Path.Combine(three, "OpenBveApi.dll"));
				Check(Throws(delegate { Program.CopyGame(three, inst, "3.0.0", null); }) && Text(exe) == "OpenBve.exe 2.0.0" && Text(Path.Combine(inst, "version.txt")) == "2.0.0", "an update that was cut off is finished before the next one begins");
				Put(Path.Combine(three, "OpenBveApi.dll"), "OpenBveApi.dll 3.0.0");
				// what only the last release had goes, and only that
				File.AppendAllText(Path.Combine(inst, "files.txt"), "..\\beside.txt\r\nPlugins\\Dropped.dll\r\nOnly there\\Dropped2.dll\r\n");
				Put(Path.Combine(root, "beside.txt"), "beside");
				Put(Path.Combine(inst, @"Plugins\Dropped.dll"), "Dropped.dll 2.0.0");
				Put(Path.Combine(inst, @"Plugins\Mine.dll"), "the player's");
				Put(Path.Combine(inst, @"Only there\Dropped2.dll"), "Dropped2.dll 2.0.0");
				using (File.Open(Path.Combine(inst, @"Plugins\Dropped.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
				{
					Check(Throws(delegate { Program.CopyGame(three, inst, "3.0.0", null); }) && Text(exe) == "OpenBve.exe 2.0.0" && Text(Path.Combine(inst, "New.dll")) == "New.dll 2.0.0" && Text(Path.Combine(inst, @"Plugins\Dropped.dll")) == "Dropped.dll 2.0.0" && Text(Path.Combine(inst, "files.txt")).Contains("Dropped2.dll"), "a dropped file that is in use: the update is undone, whole");
				}
				Program.CopyGame(three, inst, "3.0.0", null);
				Check(Text(exe) == "OpenBve.exe 3.0.0" && !File.Exists(Path.Combine(inst, "New.dll")) && !File.Exists(Path.Combine(inst, @"Plugins\Dropped.dll")) && !Directory.Exists(Path.Combine(inst, "Only there")) && !Directory.Exists(Path.Combine(inst, "_old")), "what this release hasn't any more goes with an update");
				Check(Text(Path.Combine(inst, @"Plugins\Mine.dll")) == "the player's" && Text(Path.Combine(root, "beside.txt")) == "beside", "but nothing of the player's, and nothing outside the folder");
				File.Delete(Path.Combine(inst, @"Plugins\Mine.dll"));
				string setup = Path.Combine(root, "Setup.exe");
				Put(setup, "setup 2");
				using (File.Open(Path.Combine(inst, "OpenBVE VR Setup.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
				{
					Check(Throws(delegate { Program.PutSetup(setup, inst); }) && Text(Path.Combine(inst, "OpenBVE VR Setup.exe")) == "setup 1", "a Setup that can't be replaced stays");
				}
				Program.PutSetup(setup, inst);
				Check(Text(Path.Combine(inst, "OpenBVE VR Setup.exe")) == "setup 2", "Setup replaces itself");
				// the R142's picture, read-only as some trains' files are
				string trains = Path.Combine(root, "Train"), mdc = Path.Combine(trains, Program.R142 + @"\3D  cab\MDC.png");
				Put(mdc, "picture");
				File.SetAttributes(mdc, FileAttributes.ReadOnly);
				string first = Program.PanelPicture(inst, trains), again = Program.PanelPicture(inst, trains);
				File.SetAttributes(mdc, FileAttributes.Normal);
				Check(first.Contains("was copied") && again.Contains("was copied"), "a read-only panel picture is copied, twice");
				// a train known by its cab: another folder name, other pictures, another car's number on the desk
				string kits = Path.Combine(inst, @"Data\VrKit"), r142 = Path.Combine(Path.Combine(kits, Program.R142), "vr.xml"), model = "[MeshBuilder]\r\nVertex 1,2,3\r\n[Texture]\r\nLoad ", yard = Path.Combine(trains, "R142 [Any Yard]");
				Put(Path.Combine(yard, "train.dat"), "x");
				Put(Path.Combine(yard, @"3D  cab\CabMain.b3d"), model + "wall.png\r\n");
				Put(Path.Combine(yard, @"3D  cab\239 St.b3d"), "; the desk\n" + model.Replace("3\r", "4\r") + "6311.PNG");
				Put(Path.Combine(yard, @"3D  cab\MDC.png"), "the yard's picture");
				Put(Path.Combine(root, "main.b3d"), model + "Wall 2.PNG");
				Put(Path.Combine(root, "desk.b3d"), model.Replace("3\r", "4\r") + "6841.PNG\r\n");
				string none = Program.KitFor(yard, kits); // (that kit has no Cab lines yet)
				Put(r142, "<VrCab version=\"1\">\r\n  <Cab part=\"3D  cab/CabMain.b3d\" shape=\"" + Program.Shape(Path.Combine(root, "main.b3d")) + "\" />\r\n  <Cab part=\"3D  cab/Jerome.b3d\" shape=\"" + Program.Shape(Path.Combine(root, "desk.b3d")) + "\" />\r\n  <Conductor car=\"4\" />\r\n</VrCab>");
				List<string[]> known = Program.Trains(trains, inst);
				Check(none == null && Program.KitFor(yard, kits) == r142 && known.Count == 1 && known[0][0] == "R142 [Any Yard]" && known[0][1].Contains("driver + conductor") && known[0][2] == "1", "a train in a folder of another name is known by its cab");
				File.Delete(mdc);
				Check(Program.PanelPicture(inst, trains).Contains("was copied") && Text(Path.Combine(Path.GetDirectoryName(r142), "LeftDoorPanel.png")) == "the yard's picture", "and its panel picture is copied");
				Put(Path.Combine(yard, @"3D  cab\CabMain.b3d"), model.Replace("1,2", "1,5") + "wall.png\r\n");
				Check(Program.KitFor(yard, kits) == null && Program.PanelPicture(inst, trains) == "" && Program.Trains(trains, inst)[0][2] == "0", "but another cab isn't taken for it");
				// the player's own things in the same folder
				Check(!Program.HoldsOtherFiles(inst) && !Program.HoldsOtherFiles(Path.Combine(root, "not there")) && Program.HoldsOtherFiles(trains), "Setup copies only into a new folder or its own");
				string moved = Path.Combine(root, "Downloads");
				Put(Path.Combine(moved, "OpenBVE VR Setup.exe"), "setup 2");
				Check(!Program.Ours(moved) && !Program.HoldsOtherFiles(moved), "a folder with only a copied Setup in it isn't an install");
				Put(Path.Combine(moved, "photo.png"), "the player's");
				Check(!Program.Ours(moved) && Program.HoldsOtherFiles(moved), "and with other files it isn't one to install to");
				string normal = Path.Combine(root, "OpenBVE"), damaged = Path.Combine(root, @"d\OpenBVE VR"), left1 = Path.Combine(root, @"l\OpenBVE VR");
				Put(Path.Combine(normal, "OpenBve.exe"), "the player's normal OpenBVE");
				Check(Program.FolderFor(normal) == Path.Combine(normal, "OpenBVE VR"), "next to a normal OpenBVE it gets a folder of its own");
				Put(Path.Combine(damaged, "files.txt"), "OpenBve.exe\r\nOpenBveApi.dll\r\n");
				Put(Path.Combine(damaged, "OpenBveApi.dll"), "x");
				Check(Program.FolderFor(damaged) == damaged, "an install that lost its Setup.exe is still ours");
				Put(Path.Combine(left1, @"UserData\Other\y.txt"), "the player's");
				Check(Program.FolderFor(left1) == left1, "and so is what an uninstall left of one");
				using (File.Open(dll, FileMode.Open, FileAccess.Read, FileShare.Read)) Check(Program.InUse(inst) == "TrainManager.dll", "a library in use is noticed before an uninstall");
				Check(Program.InUse(inst) == null, "and one that isn't isn't");
				string[] mine = { @"Train\X\train.dat", @"Railway\Route\mine.csv", @"UserData\Other\y.txt", "photo.png", @"Data\VrKit\My train\vr.xml" };
				foreach (string f in mine) Put(Path.Combine(inst, f), "the player's");
				Put(Path.Combine(root, "outside.txt"), "outside");
				File.AppendAllText(Path.Combine(inst, "files.txt"), "..\\outside.txt\r\n");
				List<string> left = Program.RemoveOurs(inst);
				bool kept = true;
				foreach (string f in mine) kept &= Text(Path.Combine(inst, f)) == "the player's";
				Check(kept, "uninstalling keeps the player's own trains, routes and files");
				Check(Text(Path.Combine(root, "outside.txt")) == "outside", "and never goes outside its folder");
				List<string> rest = new List<string>();
				foreach (string f in Directory.GetFiles(inst, "*", SearchOption.AllDirectories)) if (Array.IndexOf(mine, f.Substring(inst.Length + 1)) < 0) rest.Add(f.Substring(inst.Length + 1));
				Check(rest.Count == 1 && rest[0] == "OpenBVE VR Setup.exe", "and removes all of ours (left: " + string.Join(", ", rest.ToArray()) + ")");
				Check(left.Count == 5, "and says what is still there: " + string.Join(", ", left.ToArray()));
			});
			Part("the second click", delegate
			{
				OnlyOne.NowStarting(true);
				bool on = OnlyOne.Starting;
				OnlyOne.NowStarting(false);
				bool off = !OnlyOne.Starting;
				OnlyOne.NowStarting(true);
				Check(on && off && OnlyOne.Starting, "another click on the shortcut is told when there is a question open");
				OnlyOne.NowStarting(false);
			});
			Part("windows", delegate
			{
				List<string> cut = new List<string>();
				int pages = 0;
				foreach (bool folders in new[] { false, true })
				{
					using (SetupForm f = new SetupForm(folders, folders ? root : null, root))
					{
						foreach (string page in f.EachPage())
						{
							pages++;
							Cut(f, page, cut);
						}
					}
				}
				foreach (string have in new[] { "1.4.0", null })
				{
					using (AskForm f = new AskForm(root, "99.0.0", have, "news", false))
					{
						pages++;
						Cut(f, "a newer version is out", cut);
					}
				}
				Check(cut.Count == 0, "every text fits its place on " + pages + " pages" + (cut.Count == 0 ? "" : ": cut off: " + string.Join("; ", cut.ToArray())));
			});
			Program.DeleteFolder(root);
			log.AppendLine(bad == 0 ? "all " + good + " passed" : bad + " of " + (good + bad) + " WRONG");
			try { File.WriteAllText(report, log.ToString()); } catch { }
			return bad == 0 ? 0 : 1;
		}
	}
}
