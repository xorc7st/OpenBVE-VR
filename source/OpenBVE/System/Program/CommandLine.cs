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
						case "/vrproblem":
							// OpenBVE VR: what went wrong in the run before; the start menu in the headset says so (DESIGN §17.44)
							Graphics.VrMenu.Problem = value;
							break;
						case "/vrmenupreview":
							// OpenBVE VR: write the start menu's panel to a picture (FILE.png) and quit (no headset needed)
							if (value.EndsWith(".png", System.StringComparison.OrdinalIgnoreCase)) Graphics.VrMenu.PreviewFile = value;
							else Program.VrEarlyLog.Add("VR menu: /vrmenupreview needs a file name that ends in .png; no picture is written.");
							break;
						case "/vrselftest":
							// OpenBVE VR: run the hand-driving and touch self-test on the desktop, log it and quit; =2 only its last part,
							// the checks that need no waiting (about a minute).
							Graphics.VrSelfTest.Short = value == "2";
							Graphics.VrSelfTest.Requested = value.ToLowerInvariant() == "true" || value == "1" || Graphics.VrSelfTest.Short;
							break;
						case "/vrstress":
							// OpenBVE VR: the stress test on the pretend headset (VrStress, DESIGN-LOG §17.44).
							Graphics.VrStress.Configure(value);
							break;
						case "/vrquestbudget":
							// OpenBVE VR: the Quest budget run (docs/standalone-study.md §7, S0): draw calls and memory at a spread
							// of stations, then quit. It runs in the self-test's frame hook, so that is turned on too.
							Graphics.VrQuestBudget.Requested = value.ToLowerInvariant() == "true" || value == "1";
							if (Graphics.VrQuestBudget.Requested) Graphics.VrSelfTest.Requested = true;
							break;
						case "/vrmerge":
							// OpenBVE VR: merge the route's static objects block by block (docs/standalone-study.md §4)
							Graphics.VrStaticMerge.Requested = value.ToLowerInvariant() == "true" || value == "1";
							break;
						case "/vrsqueeze":
							// OpenBVE VR: 0 = the pictures go to the graphics card as they are, not squeezed 4 to 1 (DESIGN §17.46)
							LibRender2.Textures.VrPictures.Wanted = value != "0";
							break;
						case "/vrheap":
							// OpenBVE VR: a heap snapshot by type at the end of the Quest budget run (DESIGN §17.38)
							Graphics.VrQuestBudget.Heap = value.ToLowerInvariant() == "true" || value == "1";
							break;
						case "/vrcarcut":
							// OpenBVE VR: =0 lets the route's rain and beams of light into the car, to compare (DESIGN §17.44)
							Graphics.VrCarCut.On = value != "0";
							break;
						case "/vronce":
							// OpenBVE VR: =0 draws what only has a see-through picture twice, as OpenBVE does, to compare (DESIGN §17.44)
							Graphics.VrRenderer.DrawOnce = value != "0";
							break;
						case "/vrarraytrain":
							// OpenBVE VR: =0 leaves the player's train off the texture-array path (DESIGN §17.40)
							Graphics.VrTexArray.Train = value != "0";
							break;
						case "/vrseethrough":
							// OpenBVE VR: =0 leaves partly see-through faces off the texture-array path (DESIGN §17.40)
							Graphics.VrTexArray.SeeThrough = value != "0";
							break;
						case "/vrbake":
							// OpenBVE VR: write the route's baked pack for a standalone headset (DESIGN §17.40); uses the
							// texture-array path, which builds it. Only a pack's name: "1" made a file called 1, and a route's name would
							// have written over the route
							if (!value.EndsWith(".obvrpack", System.StringComparison.OrdinalIgnoreCase))
							{
								Program.VrEarlyLog.Add("VR pack: /vrbake needs a file name that ends in .obvrpack; nothing is baked.");
								break;
							}
							Graphics.VrTexArray.BakeFile = value;
							Graphics.VrSettings.TexArrayFromCommandLine = true;
							Graphics.VrTexArray.Requested = true;
							break;
						case "/vrpack":
							// OpenBVE VR: draw the static scenery from a pack file with the pack's own visibility (DESIGN §17.40)
							Graphics.VrTexArray.PackFile = value;
							Graphics.VrSettings.TexArrayFromCommandLine = true;
							Graphics.VrTexArray.Requested = true;
							break;
						case "/vrtexarray":
							// OpenBVE VR: draw the static scenery from texture arrays, one call per mesh (DESIGN §17.38).
							// 1 = 256 px layers; a number from 32 up is the layer size.
							Graphics.VrSettings.TexArrayFromCommandLine = true;
							if (NumberFormats.TryParseIntVb6(value, out int layerSize) && layerSize >= 32)
							{
								Graphics.VrTexArray.Requested = true;
								Graphics.VrTexArray.LayerSize = System.Math.Min(2048, layerSize);
							}
							else
							{
								Graphics.VrTexArray.Requested = value.ToLowerInvariant() == "true" || value == "1";
							}
							break;
						case "/vrviewdist":
							// OpenBVE VR: how far the headset draws scenery, in metres, for the budget run (the headset's own
							// "far scenery" setting, 350 m by default; OpenBVE's viewing distance is cut to it in VR)
							if (NumberFormats.TryParseIntVb6(value, out int viewDist) && viewDist >= 100)
							{
								Graphics.VrQuestBudget.FarScenery = viewDist;
							}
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
