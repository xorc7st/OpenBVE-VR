// OpenBVE VR: every headset setting in one place (DESIGN §17.31): what vr.cfg holds, read and written here, and the rows
// of the settings page (VrMenu), from the start menu and from the pause panel in the train.
//
// vr.cfg (UserData\Settings) keeps the VR settings; update.cfg next to it keeps the installer's "check for updates when
// starting". The command line (/vrstats, /vrmirror, /vrmsaa, /vrgraphics) still wins for its own run, as before.
// Saving writes every known key and keeps any line it doesn't know (an older copy only wrote five keys, so changing the
// player size dropped platformMonitors=).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace OpenBve.Graphics
{
	internal static class VrSettings
	{
		/// <summary>One row of the settings page.</summary>
		internal sealed class Setting
		{
			internal string Name, Note;
			internal Func<string> Value;
			/// <summary>One step down (-1) or up (+1).</summary>
			internal Action<int> Step;
		}

		internal static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

		/// <summary>Set by the command line: that run keeps its own value and the settings page shows it. It isn't saved, unless
		/// it's changed on that page (which clears this).</summary>
		internal static bool StatsFromCommandLine, MirrorFromCommandLine, MsaaFromCommandLine, TexArrayFromCommandLine;

		/// <summary>The faster drawing path (VrTexArray, DESIGN §17.41): 0 off, else its texture layers' size (256 or 512 px).
		/// From the next start.</summary>
		internal static int FastDrawing;
		private static readonly int[] FastSteps = { 0, 256, 512 };
		private static readonly string[] VignetteNames = { "Off", "Light", "Strong" };

		/// <summary>Check GitHub for a newer release when the shortcut starts the game (update.cfg check=).</summary>
		internal static bool UpdateCheck = true;

		internal static string VrCfg => Path.Combine(Program.FileSystem.SettingsFolder, "vr.cfg");
		private static string UpdateCfg => Path.Combine(Program.FileSystem.SettingsFolder, "update.cfg");

		private static readonly int[] MirrorSteps = { 0, 1, 2, 3, 4, 6 };
		private static readonly int[] MsaaSteps = { 0, 2, 4, 8 };
		private static readonly double[] TurnSteps = { 0, 15, 30, 45, 90 };
		private static readonly string[] GraphicsSteps = { "auto", "opengl", "d3d11" };

		/// <summary>The rows of the settings page, in order.</summary>
		internal static readonly List<Setting> All = new List<Setting>
		{
			new Setting
			{
				Name = "Player size", Note = "smaller: the train looks bigger",
				Value = () => (VrRenderer.PlayerScale * 100).ToString("0", Inv) + "%",
				Step = d => VrRenderer.PlayerScale = Clamp(Math.Round(VrRenderer.PlayerScale * 20 + d) / 20, VrRenderer.MinPlayerScale, VrRenderer.MaxPlayerScale)
			},
			new Setting
			{
				Name = "Walking speed", Note = "top speed, with the stick",
				Value = () => VrRenderer.WalkSpeed.ToString("0.0", Inv) + " m/s",
				Step = d => VrRenderer.WalkSpeed = Clamp(Math.Round(VrRenderer.WalkSpeed * 10 + d) / 10, VrRenderer.MinWalkSpeed, VrRenderer.MaxWalkSpeed)
			},
			new Setting
			{
				Name = "Turning", Note = "with the other stick",
				Value = () => VrRenderer.SnapTurnDegrees <= 0 ? "Smooth" : VrRenderer.SnapTurnDegrees.ToString("0", Inv) + "° a push",
				Step = d => VrRenderer.SnapTurnDegrees = TurnSteps[Next(Array.IndexOf(TurnSteps, Nearest(TurnSteps, VrRenderer.SnapTurnDegrees)), d, TurnSteps.Length)]
			},
			new Setting
			{
				Name = "Sticks", Note = "which hand's stick walks",
				Value = () => VrComfort.LeftHanded ? "Right walks" : "Left walks",
				Step = d => VrComfort.LeftHanded = !VrComfort.LeftHanded
			},
			new Setting
			{
				Name = "Seat height", Note = "seated, from the train's own",
				Value = () => Math.Abs(VrComfort.SeatHeight) < 0.005 ? "The train's" : (VrComfort.SeatHeight * 100).ToString("+0;-0", Inv) + " cm",
				Step = d => VrRenderer.SetSeatHeight(Clamp(Math.Round(VrComfort.SeatHeight * 50 + d) / 50, VrComfort.MinSeatHeight, VrComfort.MaxSeatHeight))
			},
			new Setting
			{
				Name = "Vignette", Note = "dark edges while a stick moves you",
				Value = () => VignetteNames[VrComfort.Vignette],
				Step = d => VrComfort.Vignette = Next(VrComfort.Vignette, d, VignetteNames.Length)
			},
			new Setting
			{
				Name = "Faster drawing", Note = "softer textures; from the next start",
				Value = () => FastDrawing <= 0 ? "Off" : FastDrawing <= 256 ? "On" : "On, sharper",
				Step = d => FastDrawing = FastSteps[Next(Array.IndexOf(FastSteps, NearestInt(FastSteps, FastDrawing)), d, FastSteps.Length)]
			},
			new Setting
			{
				Name = "Scenery distance", Note = "nearer: smoother frame rate",
				Value = () => VrRenderer.FarScenery <= 0 ? "Game's own" : VrRenderer.FarScenery.ToString("0", Inv) + " m",
				Step = d =>
				{
					// 100 to 2000 m in 50s, then the game's own viewing distance
					double f = VrRenderer.FarScenery <= 0 ? 2050 : VrRenderer.FarScenery;
					f = Math.Round(f / 50 + d) * 50;
					VrRenderer.FarScenery = f > 2000 ? 0.0 : Math.Max(100.0, f);
				}
			},
			new Setting
			{
				Name = "OPTO cameras", Note = "CCTV screens at stations (driver)",
				Value = () => VrPlatformMonitor.Enabled ? "On" : "Off",
				Step = d => VrPlatformMonitor.Enabled = !VrPlatformMonitor.Enabled
			},
			new Setting
			{
				Name = "Radio", Note = "on your belt; nobody is on the air yet",
				Value = () => VrRadio.Enabled ? "On" : "Off",
				Step = d => VrRadio.Enabled = !VrRadio.Enabled
			},
			new Setting
			{
				Name = "Camera", Note = "on your chest; photos go to your Pictures",
				Value = () => VrPhoto.Enabled ? "On" : "Off",
				Step = d => VrPhoto.Enabled = !VrPhoto.Enabled
			},
			new Setting
			{
				Name = "Microphone", Note = "for the PA; on only while you hold it",
				Value = () => VrIntercom.MicrophoneText,
				Step = VrIntercom.StepMicrophone
			},
			new Setting
			{
				Name = "PA volume", Note = "your voice in the train's speakers",
				Value = () => (VrIntercom.Volume * 100).ToString("0", Inv) + "%",
				Step = d => VrIntercom.Volume = Clamp(Math.Round(VrIntercom.Volume * 10 + d) / 10, 0.0, VrIntercom.MaxVolume)
			},
			new Setting
			{
				Name = "Tunnel echo", Note = "and the train louder with a window open",
				Value = () => VrAcoustics.Enabled ? "On" : "Off",
				Step = d => VrAcoustics.Enabled = !VrAcoustics.Enabled
			},
			new Setting
			{
				Name = "Frame times", Note = "shown in the headset",
				Value = () => VrRenderer.ShowStats ? "On" : "Off",
				Step = d => { StatsFromCommandLine = false; VrRenderer.ShowStats = !VrRenderer.ShowStats; }
			},
			new Setting
			{
				Name = "Desktop window", Note = "how often it shows the left eye",
				Value = () => VrRenderer.MirrorEvery <= 0 ? "Off" : VrRenderer.MirrorEvery == 1 ? "Every frame" : "Every " + VrRenderer.MirrorEvery + " frames",
				Step = d => { MirrorFromCommandLine = false; VrRenderer.MirrorEvery = MirrorSteps[Next(Array.IndexOf(MirrorSteps, NearestInt(MirrorSteps, VrRenderer.MirrorEvery)), d, MirrorSteps.Length)]; }
			},
			new Setting
			{
				Name = "Desktop picture", Note = "steady: level and smooth, for videos",
				Value = () => VrSteady.Enabled ? "Steady" : "As you see it",
				Step = d => VrSteady.Enabled = !VrSteady.Enabled
			},
			new Setting
			{
				Name = "Anti-aliasing", Note = "smoother edges; from the next start",
				Value = () => VrRenderer.RequestedMsaa <= 0 ? "Off" : VrRenderer.RequestedMsaa + "x",
				Step = d => { MsaaFromCommandLine = false; VrRenderer.RequestedMsaa = MsaaSteps[Next(Array.IndexOf(MsaaSteps, NearestInt(MsaaSteps, VrRenderer.RequestedMsaa)), d, MsaaSteps.Length)]; }
			},
			new Setting
			{
				Name = "Headset graphics", Note = "OpenGL or D3D; from the next start",
				Value = () => VrRenderer.Graphics == "opengl" ? "OpenGL" : VrRenderer.Graphics == "d3d11" ? "Direct3D 11" : "Automatic",
				Step = d => VrRenderer.Graphics = GraphicsSteps[Next(Math.Max(0, Array.IndexOf(GraphicsSteps, VrRenderer.Graphics)), d, GraphicsSteps.Length)]
			},
			new Setting
			{
				Name = "Check for updates", Note = "when the shortcut starts the game",
				Value = () => UpdateCheck ? "On" : "Off",
				Step = d => UpdateCheck = !UpdateCheck
			},
		};

		private static double Clamp(double v, double min, double max) => Math.Max(min, Math.Min(max, v));
		private static int Next(int i, int d, int n) => Math.Max(0, Math.Min(n - 1, (i < 0 ? 0 : i) + d));

		private static double Nearest(double[] steps, double v)
		{
			double best = steps[0];
			foreach (double s in steps) if (Math.Abs(s - v) < Math.Abs(best - v)) best = s;
			return best;
		}

		private static int NearestInt(int[] steps, int v)
		{
			int best = steps[0];
			foreach (int s in steps) if (Math.Abs((long)s - v) < Math.Abs((long)best - v)) best = s;
			return best;
		}

		// ---- vr.cfg ----

		/// <summary>Reads vr.cfg and update.cfg into the settings (the command line's values are kept).</summary>
		internal static void Load()
		{
			try
			{
				foreach (KeyValuePair<string, string> kv in Read(VrCfg))
				{
					string v = kv.Value.ToLowerInvariant();
					bool number = double.TryParse(kv.Value, NumberStyles.Float, Inv, out double value) && !double.IsNaN(value);
					switch (kv.Key)
					{
						case "graphics":
							if (v == "auto" || v == "opengl" || v == "d3d11") VrRenderer.Graphics = v;
							break;
						case "playersize":
							if (number) VrRenderer.PlayerScale = Clamp(value, VrRenderer.MinPlayerScale, VrRenderer.MaxPlayerScale);
							break;
						case "walkspeed":
							if (number) VrRenderer.WalkSpeed = Clamp(value, VrRenderer.MinWalkSpeed, VrRenderer.MaxWalkSpeed);
							break;
						case "snapturn":
							if (number) VrRenderer.SnapTurnDegrees = Clamp(value, 0.0, 90.0);
							break;
						case "sticks":
							VrComfort.LeftHanded = v == "right";
							break;
						case "seatheight":
							if (number) VrRenderer.SetSeatHeight(Clamp(value, VrComfort.MinSeatHeight, VrComfort.MaxSeatHeight));
							break;
						case "vignette":
							if (number) VrComfort.Vignette = (int)Clamp(value, 0, VignetteNames.Length - 1);
							break;
						case "fastdrawing":
							if (number) FastDrawing = value <= 0 ? 0 : NearestInt(FastSteps, Math.Max(256, (int)value));
							break;
						case "farscenery":
							if (number) VrRenderer.FarScenery = value <= 0.0 ? 0.0 : Clamp(value, 100.0, 100000.0);
							break;
						case "optocameras":
							VrPlatformMonitor.Enabled = Yes(v);
							break;
						case "radio":
							VrRadio.Enabled = Yes(v);
							break;
						case "camera":
							VrPhoto.Enabled = Yes(v);
							break;
						case "microphone":
							VrIntercom.Microphone = v == "auto" ? "" : kv.Value;
							break;
						case "pavolume":
							if (number) VrIntercom.Volume = Clamp(value, 0.0, VrIntercom.MaxVolume);
							break;
						case "echo":
							VrAcoustics.Enabled = Yes(v);
							break;
						case "stats":
							if (!StatsFromCommandLine) VrRenderer.ShowStats = Yes(v);
							break;
						case "mirror":
							if (number && !MirrorFromCommandLine && value >= 0) VrRenderer.MirrorEvery = (int)Clamp(value, 0, 1000);
							break;
						case "steady":
							VrSteady.Enabled = Yes(v);
							break;
						case "msaa":
							if (number && !MsaaFromCommandLine && value >= 0) VrRenderer.RequestedMsaa = (int)Clamp(value, 0, 32);
							break;
					}
				}
				Dictionary<string, string> update = Read(UpdateCfg);
				UpdateCheck = !update.TryGetValue("check", out string c) || c.Trim() != "0";
			}
			catch (Exception ex)
			{
				Program.FileSystem.AppendToLogFile("VR: could not read vr.cfg: " + ex.Message);
			}
		}

		/// <summary>The OPTO cameras' line up to 1.5.1, when they were on by default. It isn't read any more: it was written as true with
		/// any other setting, so it doesn't say that somebody wanted them (DESIGN §17.52).</summary>
		private const string Gone = "platformmonitors";

		/// <summary>Why the last Save couldn't write vr.cfg (empty: it could); the settings page says so.</summary>
		internal static string SaveFailed = "";

		/// <summary>Writes every setting to vr.cfg (and update.cfg), keeping lines it doesn't know.</summary>
		internal static void Save()
		{
			try
			{
				Dictionary<string, string> known = new Dictionary<string, string>
				{
					{ "playersize", "playerSize=" + VrRenderer.PlayerScale.ToString("0.000", Inv) },
					{ "walkspeed", "walkSpeed=" + VrRenderer.WalkSpeed.ToString("0.00", Inv) },
					{ "snapturn", "; right stick left/right turns the view: degrees a push (0 = smooth)\r\nsnapTurn=" + VrRenderer.SnapTurnDegrees.ToString("0", Inv) },
					{ "sticks", "; the stick that walks: left or right\r\nsticks=" + (VrComfort.LeftHanded ? "right" : "left") },
					{ "seatheight", "; seated, your eyes this far above the train's own driver's eye (metres)\r\nseatHeight=" + VrComfort.SeatHeight.ToString("0.00", Inv) },
					{ "vignette", "; dark edges while a stick moves you: 0 off, 1 light, 2 strong\r\nvignette=" + VrComfort.Vignette.ToString(Inv) },
					{ "fastdrawing", "; draw the scenery from texture arrays, faster but softer: 0 off, else 256 or 512 pixels; from the next start\r\nfastDrawing=" + FastDrawing.ToString(Inv) },
					{ "farscenery", "; scenery farther than this (metres) isn't drawn in the headset, for frame rate (0 = the game's viewing distance)\r\nfarScenery=" + VrRenderer.FarScenery.ToString("0", Inv) },
					{ "optocameras", "; OPTO: CCTV screens at stations with the platform cameras' pictures (driver mode)\r\noptoCameras=" + (VrPlatformMonitor.Enabled ? "true" : "false") },
					{ "radio", "; the crew's radio on your belt\r\nradio=" + (VrRadio.Enabled ? "true" : "false") },
					{ "camera", "; the camera on your chest: its photos go to your Pictures, in the folder OpenBVE VR\r\ncamera=" + (VrPhoto.Enabled ? "true" : "false") },
					{ "microphone", "; the PA's microphone: auto, off, or (part of) a recording device's name\r\nmicrophone=" + (VrIntercom.Microphone.Length == 0 ? "auto" : VrIntercom.Microphone) },
					{ "pavolume", "; how loud your voice is in the train's speakers, 0 to 2\r\npaVolume=" + VrIntercom.Volume.ToString("0.0", Inv) },
					{ "echo", "; tunnels echo, and what's outside the car is louder with a window open\r\necho=" + (VrAcoustics.Enabled ? "true" : "false") },
					{ "stats", "; frame times in the headset\r\nstats=" + (VrRenderer.ShowStats ? "true" : "false") },
					{ "mirror", "; the desktop window shows the left eye every this many frames (0 = never)\r\nmirror=" + VrRenderer.MirrorEvery.ToString(Inv) },
					{ "steady", "; the desktop window's picture is level and smooth, for videos\r\nsteady=" + (VrSteady.Enabled ? "true" : "false") },
					{ "msaa", "; anti-aliasing samples per eye (0, 2, 4 or 8), from the next start\r\nmsaa=" + VrRenderer.RequestedMsaa.ToString(Inv) },
					{ "graphics", "; how the eyes reach the headset's runtime: auto, opengl or d3d11\r\ngraphics=" + VrRenderer.Graphics },
				};
				// one run's own (/vrstats, /vrmirror, /vrmsaa): the file keeps what it has
				if (StatsFromCommandLine) known.Remove("stats");
				if (MirrorFromCommandLine) known.Remove("mirror");
				if (MsaaFromCommandLine) known.Remove("msaa");
				List<string> lines = new List<string> { "; OpenBVE VR settings (the settings page in the headset changes these)" };
				foreach (string v in known.Values) lines.Add(v);
				if (File.Exists(VrCfg))
				{
					foreach (string line in File.ReadAllLines(VrCfg))
					{
						int eq = line.IndexOf('=');
						if (eq <= 0 || line.TrimStart().StartsWith(";")) continue;
						string key = line.Substring(0, eq).Trim().ToLowerInvariant();
						if (!known.ContainsKey(key) && key != Gone) lines.Add(line);
					}
				}
				File.WriteAllText(VrCfg, string.Join("\r\n", lines) + "\r\n");
				File.WriteAllText(UpdateCfg, "; OpenBVE VR: check GitHub for a newer release when the shortcut starts the game (1 = yes, 0 = no)\r\ncheck=" + (UpdateCheck ? "1" : "0") + "\r\n");
				SaveFailed = "";
			}
			catch (Exception ex)
			{
				SaveFailed = ex.Message;
				Program.FileSystem.AppendToLogFile("VR: could not save vr.cfg: " + ex.Message);
			}
		}

		private static bool Yes(string v) => !(v == "false" || v == "0" || v == "off" || v == "no");

		internal static Dictionary<string, string> Read(string file)
		{
			Dictionary<string, string> d = new Dictionary<string, string>();
			if (!File.Exists(file)) return d;
			foreach (string line in File.ReadAllLines(file))
			{
				int eq = line.IndexOf('=');
				if (eq <= 0 || line.TrimStart().StartsWith(";")) continue;
				d[line.Substring(0, eq).Trim().ToLowerInvariant()] = line.Substring(eq + 1).Trim();
			}
			return d;
		}
	}
}
