// OpenBVE VR: the self-test's checks of what is heard from outside the car (VrAcoustics, DESIGN §17.55).
using System;
using System.Collections.Generic;
using System.Linq;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Routes;
using OpenBveApi.Sounds;
using RouteManager2.Stations;
using SoundManager;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static partial class VrSelfTest
	{
		private static SoundSource soundWheels, soundInside, soundHorn;
		private static double soundOpen;
		private static bool soundPlays;
		private static int soundNumber;

		private static string SoundNow => string.Format(VrSettings.Inv, "open {0:0.00}, closed in {1:0.00}, echo {2:0.00}", VrAcoustics.Open, VrAcoustics.Closed, VrAcoustics.Echo);

		/// <summary>Three very quiet sounds in the car your ears are in, to be looked at while its window comes down: its wheels, one
		/// from inside it, and the horn. The place counts as a tunnel meanwhile: where the test's trains stand nothing echoes.</summary>
		private static void SoundStart(TrainBase train)
		{
			CarBase car = train.Cars[train.CameraCar];
			// (the game plays only so many sounds at once, the loudest ones: these are quieter than any of the train's)
			soundNumber = Interface.CurrentOptions.SoundNumber;
			Interface.CurrentOptions.SoundNumber = 255;
			Vector3 ear = VrWalk.ToCar(car, Program.Renderer.Camera.AbsolutePosition);
			SoundSource Play(SoundHandle b) => b == null ? null : Program.Sounds.PlaySound(b, 1.0, 0.02, ear, car, true);
			soundWheels = Play(train.Cars.Where(c => c.Run?.Sounds != null).SelectMany(c => c.Run.Sounds.Values).FirstOrDefault(s => s?.Buffer != null)?.Buffer);
			soundInside = Play(car.Doors.Select(d => d.OpenSound?.Buffer).FirstOrDefault(b => b != null));
			soundHorn = Play(train.Cars.Where(c => c.Horns != null).SelectMany(c => c.Horns).Select(h => h?.LoopSound).FirstOrDefault(b => b != null));
			soundPlays = false;
			VrAcoustics.Pretend = 1.0;
		}

		/// <summary>The wheels aren't heard yet: their file is still being read.</summary>
		private static bool SoundComing => soundWheels?.State == SoundSourceState.PlayPending && VrAcoustics.Works;

		/// <summary>The window is still shut.</summary>
		private static void SoundShut()
		{
			soundOpen = VrAcoustics.Open;
			soundPlays = VrAcoustics.Works && soundWheels?.State == SoundSourceState.Playing;
			// (the game brings a sound library with it that can: without its echo there's no sound device at all, or it wasn't found)
			bool device = OpenTK.Audio.OpenAL.Alc.GetCurrentContext() != OpenTK.ContextHandle.Zero;
			if (device) Check(VrAcoustics.Works, "the game's sound library echoes and takes the high notes out.");
			if (!soundPlays)
			{
				Skip("the sound from outside: " + (soundWheels == null ? "this train has no wheel sounds" : VrAcoustics.Works ? "it isn't playing (" + soundWheels.State + ")" : device ? "no echo" : "no sound device") + ".");
				return;
			}
			Check(SoundRight(), "the wheels come into the car through its walls, " + SoundLevels() + " (" + SoundNow + ").");
			if (soundInside?.State == SoundSourceState.Playing)
				Check(VrAcoustics.Clear(soundInside) < 0.0 && VrAcoustics.Loudness(soundInside) == 1.0 && VrAcoustics.Reach(soundInside) == 1.0, "a sound inside the car (a door) stays as it was.");
			if (soundHorn?.State == SoundSourceState.Playing)
				Check(VrAcoustics.Clear(soundHorn) == 1.0 && VrAcoustics.Loudness(soundHorn) >= 0.79, "the horn comes in clear, and as loud with its echo as it was (itself " + SoundHorn() + ").");
			SoundEchoes(VrAcoustics.Open < 0.05 ? "a little into a shut car" : "into a car that's partly open");
		}

		private static string SoundHorn() => VrAcoustics.Loudness(soundHorn).ToString("0 %", VrSettings.Inv);

		/// <summary>In a tunnel the sound card itself has the echo that a car as open as this lets in.</summary>
		private static void SoundEchoes(string where) =>
			Check(Math.Abs(VrAcoustics.CardEcho() - (VrAcoustics.EchoShut + (VrAcoustics.EchoOpen - VrAcoustics.EchoShut) * VrAcoustics.Open)) < 0.02,
				"a tunnel echoes " + where + " (the sound card's echo " + VrAcoustics.CardEcho().ToString("0.00", VrSettings.Inv) + "; " + SoundNow + ").");

		private static bool SoundRight() =>
			Math.Abs(VrAcoustics.Clear(soundWheels) - (VrAcoustics.ClearShut + (1.0 - VrAcoustics.ClearShut) * VrAcoustics.Open)) < 0.03 &&
			Math.Abs(VrAcoustics.Loudness(soundWheels) - (VrAcoustics.LoudShut + (VrAcoustics.LoudOpen - VrAcoustics.LoudShut) * VrAcoustics.Open)) < 0.001;

		private static string SoundLevels() => string.Format(VrSettings.Inv, "{0:0} % as loud, {1:0} % of the high notes", 100.0 * VrAcoustics.Loudness(soundWheels), 100.0 * VrAcoustics.Clear(soundWheels));

		/// <summary>The window has come down.</summary>
		private static void SoundDown(VrWindow.Window w)
		{
			if (!soundPlays) return;
			Check((VrAcoustics.Open > soundOpen + 0.2 || VrAcoustics.Open > 0.9) && SoundRight(),
				string.Format(VrSettings.Inv, "with the {0} down the wheels are louder and clearer: {1} ({2}; before, open {3:0.00}).", w.Name, SoundLevels(), SoundNow, soundOpen));
			if (VrAcoustics.Open < 0.9) return;
			Log("sounds playing at once, with three of the test's own: " + Program.Sounds.GetNumberOfPlayingSources() + ".");
			SoundEchoes("loudly through an open window");
			if (soundHorn?.State == SoundSourceState.Playing) Check(Math.Abs(VrAcoustics.Loudness(soundHorn) - 0.8) < 0.03, "the horn itself is quieter then (" + SoundHorn() + "): its echo makes up for it.");
		}

		/// <summary>"Tunnel echo" was switched off a moment ago.</summary>
		private static void SoundOff()
		{
			if (soundPlays)
				Check(VrAcoustics.Clear(soundWheels) == 1.0 && VrAcoustics.Loudness(soundWheels) == 1.0 && VrAcoustics.CardEcho() < 0.01, "with \"Tunnel echo\" off everything sounds as it did before (" + SoundLevels() + ").");
			VrAcoustics.Enabled = true;
			VrAcoustics.Pretend = -1.0;
			if (soundNumber > 0) Interface.CurrentOptions.SoundNumber = soundNumber;
			soundNumber = 0;
			foreach (SoundSource s in new[] { soundWheels, soundInside, soundHorn }) if (s != null) Program.Sounds.StopSound(s);
			soundWheels = soundInside = soundHorn = null;
			soundPlays = false;
		}

		/// <summary>Stations of the two routes the self-tests run on that are known to be in the open, or in a tunnel. (Not the A's from
		/// 207th to 145th Street: those are in a tunnel too, but the route's files for their walls aren't on this PC, and what
		/// isn't there doesn't echo.)</summary>
		private static readonly string[] openAir =
		{
			"Woodlawn", "Moshulu", "Bedford", "Kingsbridge", "Fordham", "183rd", "Burnside", "176th", "Mt.Eden", "170th", "167th", "161st",
			"Fort Hamilton", "50th", "55th", "62nd", "71st", "79th", "18th", "20th", "Bay ", "25th", "Stillwell"
		}, inTunnels =
		{
			"125th", "59", "7th", "47th", "42nd", "34th", "West 4th", "Broadway-L", "Grand", "Atlantic", "36th",
			"149th", "138th", "86th", "14th", "Brooklyn", "Fulton", "Wall", "Bowling", "Borough", "Nevins", "Franklin", "Nostrand", "Kingston", "Crown"
		};

		/// <summary>A tunnel in one piece, 200 metres long and placed by its far end, closes you in along its whole length; on a route that
		/// gives its objects no range (quad-tree visibility) too; but not where the line comes past the same spot again much later.</summary>
		private static void SoundTunnel()
		{
			StaticObject tube = new StaticObject(Program.CurrentHost);
			Vertex V(double x, double y, double z) => new Vertex(x, y, z);
			tube.Mesh.Vertices = new VertexTemplate[] { V(-3.0, 0.0, -200.0), V(-3.0, 5.0, -200.0), V(3.0, 5.0, -200.0), V(3.0, 0.0, -200.0), V(-3.0, 0.0, 0.0), V(-3.0, 5.0, 0.0), V(3.0, 5.0, 0.0), V(3.0, 0.0, 0.0) };
			tube.Mesh.Faces = new[] { new MeshFace(new[] { 0, 4, 5, 1 }), new MeshFace(new[] { 1, 5, 6, 2 }), new MeshFace(new[] { 2, 6, 7, 3 }), new MeshFace(new[] { 3, 7, 4, 0 }) };
			double At(float from, float to, double track)
			{
				ObjectState s = new ObjectState(tube, Matrix4D.CreateTranslation(0.0, 0.0, -150.0)) { StartingDistance = from, EndingDistance = to };
				return VrAcoustics.Measure(new[] { s }, new Vector3(0.0, 2.6, 0.0), track, new Vector3(0.0, 0.0, 1.0))[0];
			}
			double inIt = At(1150.0f, 1175.0f, 1000.0), unranged = At(float.MaxValue, float.MinValue, 1000.0), again = At(1150.0f, 1175.0f, 5000.0);
			Check(inIt > 0.95 && unranged > 0.95 && again < 0.01,
				string.Format(VrSettings.Inv, "a tunnel in one piece echoes 150 m before the block it was put in ({0:0.00}), without a range as well ({1:0.00}), and not on another pass of the line ({2:0.00}).", inIt, unranged, again));
		}

		/// <summary>What an outside camera hears of the walls round it isn't taken for the cab's, nor the other way round.</summary>
		private static void SoundFromOutside()
		{
			var cam = Program.Renderer.Camera;
			OpenBveApi.Runtime.CameraViewMode mode = cam.CurrentMode;
			double here = Program.Renderer.CameraTrackFollower.TrackPosition;
			double[] Look(bool inCar, Vector3 ear)
			{
				for (int i = 0; i < 600 && VrAcoustics.Seen(here, inCar) == null; i++)
				{
					VrAcoustics.Update(ear, 0.0);
					System.Threading.Thread.Sleep(5);
				}
				return VrAcoustics.Seen(here, inCar);
			}
			double[] cab = Look(true, cam.AbsolutePosition), before = VrAcoustics.Seen(here, false), outside;
			try
			{
				cam.CurrentMode = OpenBveApi.Runtime.CameraViewMode.Exterior;
				outside = Look(false, cam.AbsolutePosition + new Vector3(0.0, 500.0, 0.0));
			}
			finally
			{
				cam.CurrentMode = mode;
			}
			Check(cab != null && before == null && outside != null && outside[0] < 0.01 && ReferenceEquals(VrAcoustics.Seen(here, true), cab),
				"an outside camera high up looks for walls of its own (closed in " + (outside == null ? "?" : outside[0].ToString("0.00", VrSettings.Inv)) + "), and the cab keeps what it found (" + (cab == null ? "?" : cab[0].ToString("0.00", VrSettings.Inv)) + ").");
		}

		/// <summary>Which stations, and which places between them, are closed in.</summary>
		private static void SoundRoute()
		{
			SoundTunnel();
			SoundFromOutside();
			ObjectState[] all = VrAcoustics.All;
			TrackFollower f = new TrackFollower(Program.CurrentHost);
			List<string> table = new List<string>(), wrong = new List<string>();
			double longest = 0.0, before = double.NaN;
			int known = 0, shut = 0, open = 0;
			double[] At(double track)
			{
				f.UpdateAbsolute(track, true, false);
				double[] m = VrAcoustics.Measure(all, f.WorldPosition + f.WorldUp * 2.6, track, f.WorldDirection);
				longest = Math.Max(longest, m[2]);
				if (m[0] > 0.6) shut++;
				else if (m[0] < 0.3) open++;
				return m;
			}
			foreach (RouteStation s in Program.CurrentRoute.Stations)
			{
				if (s.Stops == null || s.Stops.Length == 0) continue;
				double at = s.Stops[0].TrackPosition - 40.0;
				double[] m = At(at);
				table.Add(string.Format(VrSettings.Inv, "{0} {1:0.00}/{2:0.0} m", s.Name, m[0], m[1]) + (double.IsNaN(before) ? "" : string.Format(VrSettings.Inv, " (halfway before it {0:0.00})", At((before + at) / 2.0)[0])));
				before = at;
				bool sky = openAir.Any(n => s.Name.StartsWith(n, StringComparison.Ordinal)), tube = inTunnels.Any(n => s.Name.StartsWith(n, StringComparison.Ordinal));
				if (sky == tube) continue;
				known++;
				if (sky ? m[0] > 0.55 : m[0] < 0.6) wrong.Add(s.Name);
			}
			Log("how closed in this route's stations are, and how far off their walls: " + string.Join("; ", table) + ".");
			if (known > 0) Check(wrong.Count == 0, "the " + known + " stations known to be in the open or in a tunnel sound like it" + (wrong.Count > 0 ? ", but not " + string.Join(", ", wrong) : "") + ".");
			Log(string.Format(VrSettings.Inv, "{0} places closed in, {1} open; looking at one took {2:0.0} ms at most here, {3:0.0} ms at most on its own thread ({4} looks).", shut, open, longest, VrAcoustics.Longest, VrAcoustics.Looks));
		}
	}
}
