using OpenBveApi;
using OpenBveApi.Math;

namespace OpenBve
{
	/// <summary>Contains methods used to parse command-line arguments</summary>
	internal class CommandLine
	{
		/// <summary>Parses any command-line arguments passed to the main program</summary>
		/// <param name="Arguments">A string array of arguments</param>
		internal static LaunchParameters ParseArguments(string[] Arguments)
		{
			LaunchParameters Result = new LaunchParameters();
			if (Arguments.Length == 0)
			{
				return Result;
			}
			for (int i = 0; i < Arguments.Length; i++)
			{
				int equals = Arguments[i].IndexOf('=');
				if (equals >= 0)
				{
					string key = Arguments[i].Substring(0, equals).Trim(new char[] { }).ToLowerInvariant();
					string value = Arguments[i].Substring(equals + 1).Trim(new char[] { });
					switch (key)
					{
						case "/route":
							Result.RouteFile = value;
							Result.RouteEncoding = TextEncoding.GetSystemEncodingFromFile(Result.RouteFile);
							break;
						case "/train":
							Result.TrainFolder = value;
							Result.TrainEncoding = TextEncoding.GetSystemEncodingFromFile(Result.TrainFolder, "train.txt");
							break;
						case "/station":
							Result.InitialStation = value;
							break;
						case "/time":
							Time.TryParseTime(value, out Result.StartTime);
							break;
						case "/ai":
							if (value.ToLowerInvariant() == "true" || value.ToLowerInvariant() == "1")
							{
								Result.AIDriver = true;
							}
							break;
						case "/fullscreen":
							if (value.ToLowerInvariant() == "true" || value.ToLowerInvariant() == "1")
							{
								Result.FullScreen = true;
							}
							break;
						case "/width":
							NumberFormats.TryParseIntVb6(value, out Result.Width);
							break;
						case "/height":
							NumberFormats.TryParseIntVb6(value, out Result.Height);
							break;
						case "/vr":
							// OpenBVE VR: draw into the headset (OpenXR). Falls back to the desktop if there is none.
							Graphics.VrRenderer.Requested = value.ToLowerInvariant() == "true" || value == "1";
							// Sharper textures in the headset (the TOD's small text): trilinear + 16x anisotropic + a small mip bias.
							LibRender2.Textures.TextureManager.VrAnisotropy = Graphics.VrRenderer.Requested ? 16 : 0;
							break;
						case "/vrrole":
							// OpenBVE VR: conductor = the AI drives and you work the doors from car 5 (step 10b, DESIGN §17.13)
							if (value.ToLowerInvariant() == "conductor")
							{
								Graphics.VrConductor.Requested = true;
								Result.AIDriver = true;
							}
							// aiconductor = you drive and the AI is the conductor: it works the doors and buzzes you (DESIGN-LOG §17.34)
							else if (value.ToLowerInvariant() == "aiconductor")
							{
								Graphics.VrAiConductor.Requested = true;
							}
							break;
						case "/vrgraphics":
							// OpenBVE VR: how the eyes reach the runtime: auto, opengl or d3d11 (DESIGN §17.23); overrides vr.cfg
							Graphics.VrRenderer.GraphicsOverride = value;
							break;
						case "/vrmenu":
							// OpenBVE VR: the start menu in the headset even with /route and /train (DESIGN §17.20)
							Graphics.VrMenu.Pending = value.ToLowerInvariant() == "true" || value == "1";
							break;
						case "/vrmenupreview":
							// OpenBVE VR: write the start menu's panel to a picture and quit (no headset needed)
							Graphics.VrMenu.PreviewFile = value;
							break;
						case "/vrselftest":
							// OpenBVE VR: run the hand-driving and touch self-test on the desktop, log it and quit.
							Graphics.VrSelfTest.Requested = value.ToLowerInvariant() == "true" || value == "1";
							break;
						case "/vrmsaa":
							if (NumberFormats.TryParseIntVb6(value, out int vrMsaa))
							{
								Graphics.VrRenderer.RequestedMsaa = vrMsaa;
								Graphics.VrSettings.MsaaFromCommandLine = true;
							}
							break;
						case "/vrmirror":
							if (NumberFormats.TryParseIntVb6(value, out int vrMirror) && vrMirror >= 0)
							{
								Graphics.VrRenderer.MirrorEvery = vrMirror;
								Graphics.VrSettings.MirrorFromCommandLine = true;
							}
							break;
						case "/vrstats":
							Graphics.VrRenderer.ShowStats = !(value.ToLowerInvariant() == "false" || value == "0");
							Graphics.VrSettings.StatsFromCommandLine = true;
							break;
						case "/vrwaitpid":
							// OpenBVE VR: "back to the start menu" starts a new game and quits; the new one waits here for the old
							// one to close its headset session first (DESIGN §17.31)
							if (NumberFormats.TryParseIntVb6(value, out int waitPid))
							{
								try { System.Diagnostics.Process.GetProcessById(waitPid).WaitForExit(30000); }
								catch (System.ArgumentException) { } // already gone
							}
							break;
						case "/glmenu":
							if (value.ToLowerInvariant() == "true" || value.ToLowerInvariant() == "1")
							{
								Result.ExperimentalGLMenu = true;
							}
							break;
					}
				}
			}
			return Result;
		}
	}
}
