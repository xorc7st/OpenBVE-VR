// OpenBVE VR: the rest of the self-test (VrSelfTest). The run watches itself: an error, a stage that hangs or a part that
// was never made is a failure, and what was left out is in the last line. Then the checks for the bugs the review of
// 2026-12-23 found (DESIGN §17.44).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using LibRender2.Textures;
using LibRender2.Trains;
using OpenBveApi.Colors;
using OpenBveApi.Interface;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Runtime;
using OpenBveApi.Textures;
using OpenBveVr.Pack;
using OpenTK.Graphics.OpenGL;
using TrainManager.Car;
using TrainManager.Trains;
using Path = System.IO.Path;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static partial class VrSelfTest
	{
		private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
		private static int checks;
		private static readonly List<string> skipped = new List<string>();
		private static int guarded = int.MinValue;
		private static bool ended;
		private static readonly System.Diagnostics.Stopwatch inStage = new System.Diagnostics.Stopwatch();

		/// <summary>A stage may take this long (seconds) before the test calls it stuck.</summary>
		private const double StageLimit = 150.0;

		/// <summary>Something this run can't test: named in the last line, so that "all passed" doesn't hide it.</summary>
		private static void Skip(string what)
		{
			skipped.Add(what);
			Log("SKIP " + what + ".");
		}

		/// <summary>Called once a frame once the simulation is running. True when finished (the game then closes; its exit
		/// code is 0 only if everything passed).</summary>
		internal static bool Frame(double dt)
		{
			if (VrQuestBudget.Requested) return Stages(dt);
			if (guarded == int.MinValue) Environment.ExitCode = 3; // until it has finished
			if (stage != guarded)
			{
				guarded = stage;
				inStage.Restart();
			}
			try
			{
				if (inStage.Elapsed.TotalSeconds > StageLimit)
				{
					failures++;
					Log("FAIL stage " + stage + " never came to an end; the rest of its part is left out.");
					if (ended) return Finish();
					ended = true;
					Next(99);
					return false;
				}
				return Stages(dt);
			}
			catch (Exception ex)
			{
				failures++;
				Log("FAIL stage " + stage + " was stopped by an error: " + ex);
				if (ended) return Finish();
				ended = true;
				Next(99);
				return false;
			}
		}

		private static bool Finish()
		{
			Log("finished: " + (failures == 0 ? "all passed" : failures + " failure(s)") + " (" + checks + " checks" + (skipped.Count > 0 ? "; left out: " + string.Join("; ", skipped.Distinct()) : "") + ").");
			Environment.ExitCode = failures == 0 ? 0 : 1;
			return true;
		}

		// ---- as it loaded ----

		/// <summary>In every role, first: which train and route this is, and that everything the train's kit asks for was made.</summary>
		private static void LoadedChecks(TrainBase train)
		{
			string name = Path.GetFileName(train.TrainFolder.TrimEnd('\\', '/'));
			Log("train \"" + name + "\", route \"" + Path.GetFileName(Loading.CurrentRouteFile ?? "") + "\".");
			VrCabKit.Ensure(train);
			string file = Path.Combine(Path.Combine(Path.Combine(Program.FileSystem.DataFolder, "VrKit"), name), "vr.xml");
			if (File.Exists(file))
			{
				Check(VrCabKit.Source != null && VrCabKit.Faults == 0, "the train's kit is read whole (" + (VrCabKit.Source == null ? "it wasn't read" : VrCabKit.Faults + " part(s) left out") + ").");
				XmlDocument x = new XmlDocument();
				x.Load(file);
				int Asked(string e) => x.GetElementsByTagName(e).Count;
				string missing = "";
				void Made(string e, int made) { if (made < Asked(e)) missing += (missing.Length > 0 ? ", " : "") + made + " of " + Asked(e) + " <" + e + ">"; }
				Made("Button", VrCabKit.Buttons.Count(b => b.Car < 0));
				Made("Lamp", VrCabKit.Lamps.Count(l => l.Car < 0));
				Made("Cord", VrCord.Cords.Count);
				Made("Window", VrWindow.Windows.Count(w => w.Car < 0 || VrConductor.Active) + (VrConductor.Active ? 0 : x.GetElementsByTagName("Window").Cast<XmlElement>().Count(w => w.GetAttribute("driver") == "none")));
				Made("Conductor", VrConductor.Configured ? Asked("Conductor") : 0);
				Made("Reverser", VrReverser.Wanted ? Asked("Reverser") : 0);
				Made("DoorPanel", VrDoorPanel.Locks.Count);
				Made("Tod", VrTod.Configured && VrTod.PluginSwapped ? Asked("Tod") : 0);
				Check(missing.Length == 0, "every part its kit asks for was made" + (missing.Length > 0 ? ": only " + missing : "") + ".");
				int late = VrWalk.NotStarted(train);
				Check(late == 0, "the cars' floors are read before the first picture, not when you stand up (" + (train.Cars.Length - late) + " of " + train.Cars.Length + " cars).");
				Check(VrCabKit.Buttons.Exists(b => b.Car < 0 && b.Command == Translations.Command.HornPrimary) || VrCord.Cords.Exists(c => c.Command == Translations.Command.HornPrimary),
					"the driver's cab has something to blow the horn with.");
			}
			else
			{
				Skip("buttons, key, windows and conductor (this train has no kit)");
			}
			if (Program.CurrentRoute.ConductorBoards == null || Program.CurrentRoute.ConductorBoards.Count == 0) Skip("conductor's boards (the route has none)");
			if (VrRouteFile.FileFor(Loading.CurrentRouteFile) != null)
			{
				Check(VrRouteFile.Source != null && VrRouteFile.Problems.Count == 0 && VrRouteButtons.Items.Count == VrRouteFile.Interactables.Count,
					"the route's VR file is read whole (" + VrRouteButtons.Items.Count + " of " + VrRouteFile.Interactables.Count + " things to press" + string.Concat(VrRouteFile.Problems.Select(p => "; " + p)) + ").");
			}
			// other trains stand clear of this one (one a few minutes behind it was put in the same place: DESIGN §17.44)
			double near = double.MaxValue;
			foreach (TrainBase o in Program.TrainManager.Trains)
			{
				if (o == train || o?.Cars == null || o.State != OpenBveApi.Trains.TrainState.Available) continue;
				foreach (CarBase a in o.Cars) foreach (CarBase b in train.Cars) near = Math.Min(near, (a.FrontAxle.Follower.WorldPosition - b.FrontAxle.Follower.WorldPosition).Norm());
			}
			if (near < double.MaxValue) Check(near > 3.0, "no other train stands in this one (the nearest is " + near.ToString("0", Inv) + " m away).");
			PictureChecks();
			SqueezeChecks();
			const string unread = "No plugin found that is capable of loading texture ";
			List<string> white = Interface.GetLogSnapshot().Where(m => m.Text != null && m.Text.StartsWith(unread)).Select(m => m.Text.Substring(unread.Length)).Distinct().ToList();
			Check(white.Count == 0, "every picture of the train and the route can be read" + (white.Count > 0 ? ": " + white.Count + " can't and stay white, the first " + white[0] : "") + ".");
			if (VrTod.Configured && train.Cars[train.DriverCar].CarSections.TryGetValue(CarSectionType.Interior, out CarSection cab))
			{
				int blank = cab.Groups.Skip(1).Count(g => (g?.TouchElements?.Length ?? 0) == 0);
				Check(blank == 0 && VrTod.Parts > 0, "every page of the operator display has something to touch on it (" + (cab.Groups.Length - 1) + " pages, " + blank + " without; " + VrTod.Parts + " parts drawn).");
			}
			if (VrFlatCab.Flat) FlatCabChecks(train);
		}

		// ---- a flat picture for a cab (DESIGN §17.44) ----

		/// <summary>From its seat the track can be seen: drawn with the cars' bodies as the headset shows them, and without them,
		/// the points on the track ahead look the same.</summary>
		private static void FlatCabChecks(TrainBase train)
		{
			NewRenderer r = Program.Renderer;
			LibRender2.Cameras.CameraProperties cam = r.Camera;
			Check(cam.CurrentRestriction == OpenBveApi.Graphics.CameraRestrictionMode.Off, "nothing holds the view to the flat cab's picture (" + cam.CurrentRestriction + ").");
			Check(VrFlatCab.Seen >= 0 && VrNotice.Last != null && VrNotice.Last.Contains("keyboard"), "you're told that this cab is only a picture.");
			cam.Alignment.Position = VrFlatCab.Seat;
			World.UpdateAbsoluteCamera(0.0);
			CarBase car = train.Cars[train.DriverCar];
			Vector3[] track = VrFlatCab.Track(car, train.CurrentDirection == OpenBveApi.Routes.TrackDirection.Reverse ? -1.0 : 1.0);
			byte[][] seen = new byte[3][];
			for (int k = 0; k < 3; k++)
			{
				CarBase.VrTrainVisible = k == 1 ? !VrFlatCab.HideBodies : k == 2;
				Program.TrainManager.UpdateTrainObjects(0.0, true);
				seen[k] = Snapshot(k == 0 ? "flat-nobodies" : k == 1 ? "flat-seat" : "flat-bodies", true);
			}
			CarBase.VrTrainVisible = false;
			int w = r.Screen.Width, h = r.Screen.Height;
			List<int> at = new List<int>();
			double tu = Math.Tan(0.5 * cam.VerticalViewingAngle), tr = tu * w / h;
			foreach (Vector3 p in track)
			{
				Vector3 v = p - cam.AbsolutePosition;
				double z = Vector3.Dot(v, cam.AbsoluteDirection);
				int px = (int)((Vector3.Dot(v, cam.AbsoluteSide) / z / tr * 0.5 + 0.5) * w), py = (int)((Vector3.Dot(v, cam.AbsoluteUp) / z / tu * 0.5 + 0.5) * h);
				if (z <= 0.0 || px < 0 || py < 0 || px >= w || py >= h) continue;
				at.Add((py * w + px) * 4);
			}
			int n = at.Count;
			int[] same = { n, Same(at, seen[0], seen[1]), Same(at, seen[0], seen[2]) };
			// the picture stands still in the car whichever way you've turned
			double moved = 0.0;
			Vector3 was = Vector3.Zero;
			foreach (double yaw in new[] { 0.0, 0.7, 1.5, Math.PI })
			{
				AnimatedObject.VrFixedOverlay = true;
				cam.Alignment.Yaw = yaw;
				World.UpdateAbsoluteCamera(0.0);
				Program.TrainManager.UpdateTrainObjects(0.0, true);
				Vector3 corner = VrWalk.ToCar(car, Plate(car, 0));
				if (yaw == 0.0) was = corner;
				moved = Math.Max(moved, (corner - was).Norm());
				if (yaw == 0.7 || yaw == Math.PI) Snapshot(yaw == 0.7 ? "flat-turned" : "flat-back", true);
			}
			cam.Alignment.Yaw = 0.0;
			World.UpdateAbsoluteCamera(0.0);
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			// and it's where the desktop has it: each corner lies the same way from the eye (for the way the car faces)
			Vector3[] here = new Vector3[4], desk = new Vector3[4];
			for (int i = 0; i < 4; i++) here[i] = Vector3.Normalize(Plate(car, i) - cam.AbsolutePosition);
			VrFlatCab.AsOnDesktop = true;
			cam.Alignment.Position = VrFlatCab.Desk;
			AnimatedObject.VrFixedOverlay = false;
			World.UpdateAbsoluteCamera(0.0);
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			for (int i = 0; i < 4; i++) desk[i] = Vector3.Normalize(Plate(car, i) - cam.AbsolutePosition);
			VrFlatCab.AsOnDesktop = false;
			cam.Alignment.Position = VrFlatCab.Seat;
			World.UpdateAbsoluteCamera(0.0);
			double apart = 0.0;
			for (int i = 0; i < 4; i++) apart = Math.Max(apart, Math.Acos(Math.Min(1.0, Vector3.Dot(here[i], desk[i]))) * 180.0 / Math.PI);
			Check(apart < 0.5, string.Format(System.Globalization.CultureInfo.InvariantCulture,
				"the track runs into the cab's picture where it does on the desktop (its corners {0:0.00} degrees off at most; the picture is turned {1:0.0} and {2:0.0} degrees).", apart, car.DriverYaw * 180.0 / Math.PI, car.DriverPitch * 180.0 / Math.PI));
			double ahead = was.Z - car.Driver.Z;
			Check(moved < 0.001 && Math.Abs(ahead) > 0.5 && Math.Abs(ahead) < 1.5, string.Format(System.Globalization.CultureInfo.InvariantCulture,
				"the cab's picture stays where it is in the car when you turn round (moved {0:0.000} m at most; {1:0.00} m ahead of the eye).", moved, ahead));
			Check(n > 40 && same[1] >= 0.7 * n, "from the seat the track ahead can be seen past the cars' own bodies (" + same[1] + " of " + n + " points; with the bodies drawn " + same[2] + ", counted " + VrFlatCab.Seen + " of " + VrFlatCab.Points + ").");
		}

		/// <summary>At how many of the points both pictures show the same scene: straight, or in the second one through glass,
		/// which darkens it alike all over and adds a little of its own.</summary>
		private static int Same(List<int> at, byte[] clean, byte[] drawn)
		{
			double Light(byte[] p, int i) => (p[i] + p[i + 1] + p[i + 2]) / 3.0;
			double[] c = at.Select(i => Light(clean, i)).ToArray(), d = at.Select(i => Light(drawn, i)).ToArray();
			int most = c.Where((v, i) => Math.Abs(d[i] - v) < 4.0).Count();
			// what any two of the points say about the glass, tried on all of them
			for (int i = 0; i < c.Length; i++)
			{
				for (int j = i + 1; j < c.Length; j++)
				{
					if (Math.Abs(c[i] - c[j]) < 30.0) continue;
					double share = (d[i] - d[j]) / (c[i] - c[j]), own = d[i] - share * c[i];
					if (share < 0.2 || share > 1.0 || own < -4.0 || own > 100.0) continue;
					int n = 0;
					for (int p = 0; p < c.Length; p++) if (Math.Abs(d[p] - (own + share * c[p])) < 6.0) n++;
					most = Math.Max(most, n);
				}
			}
			return most;
		}

		/// <summary>A corner of the flat cab's picture (world).</summary>
		private static Vector3 Plate(CarBase car, int corner)
		{
			ObjectState plate = car.CarSections[CarSectionType.Interior].Groups[0].Elements.First(e => e?.internalObject?.Prototype?.Mesh?.Vertices?.Length > 3).internalObject;
			return VrCabTouch.ModelToWorld(plate.Rotate * plate.Translation, plate.Prototype.Mesh.Vertices[corner].Coordinates);
		}

		/// <summary>Stood up in a train with a flat cab: you're in the car's own body, and the picture is gone.</summary>
		private static void FlatStanding(TrainBase train)
		{
			CarBase.VrTrainVisible = true;
			CarBase car = train.Cars[train.CameraCar];
			car.UpdateCamera(); // (the camera goes along to that car, as in the next frame)
			World.UpdateAbsoluteCamera(0.0);
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			Snapshot("flat-standing", true);
			Check(!VrFlatCab.HideBodies, "stood up, the cars' bodies are there.");
			// inside means: the car is over you, on both sides of you and ahead of you
			List<VrOneBody.Tri> tris = VrOneBody.Gather(car, car.CarSections[CarSectionType.Exterior], new List<string>(), false);
			Vector3 eye = VrWalk.ToCar(car, Program.Renderer.Camera.AbsolutePosition);
			string open = "";
			foreach (var (way, reach, name) in new[] { (new Vector3(0.0, 1.0, 0.0), 1.5, "over you"), (new Vector3(1.0, 0.0, 0.0), 3.2, "on your right"), (new Vector3(-1.0, 0.0, 0.0), 3.2, "on your left"), (new Vector3(0.0, 0.0, 1.0), 4.0, "ahead") })
			{
				Vector3 from = name == "over you" ? eye : eye - new Vector3(0.0, 0.7, 0.0); // (lower than the windows)
				bool there = false;
				foreach (VrOneBody.Tri t in tris)
				{
					double facing = Vector3.Dot(t.N, way);
					if (Math.Abs(facing) < 1e-9) continue;
					double s = (t.D - Vector3.Dot(t.N, from)) / facing;
					if (s > 0.0 && s < reach && VrOneBody.Inside(t, from + way * s)) { there = true; break; }
				}
				if (!there) open += (open.Length > 0 ? ", " : "") + name;
			}
			Check(open.Length == 0, string.Format(System.Globalization.CultureInfo.InvariantCulture, "stood up, you're inside car {0} (x {1:0.00}, z {2:0.00}{3}){4}.",
				train.CameraCar + 1, eye.X, eye.Z, VrFlatCab.Outside > 0.1 ? "; the seat is " + VrFlatCab.Outside.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " m outside it" : "", open.Length > 0 ? ": nothing " + open : ""));
		}

		private static long uploadsBefore;

		/// <summary>Every picture that can come into view is on the graphics card already, and its pixels aren't kept in the
		/// computer's memory as well.</summary>
		private static void PictureChecks()
		{
			int there = 0, not = 0;
			long kept = 0;
			string which = "";
			foreach (Texture t in LibRender2.Textures.TextureManager.RegisteredTextures)
			{
				if (t?.OpenGlTextures == null) continue;
				if (t.Origin is ByteArrayOrigin b) kept += b.Kept;
				if (t.Ignore) continue;
				foreach (OpenGlTexture g in t.OpenGlTextures)
				{
					if (g == null || !g.Used) continue;
					if (g.Valid) there++;
					else { not++; if (which.Length < 200) which += " " + Path.GetFileName(t.Origin?.ToString() ?? "?"); }
				}
			}
			Check(there > 0 && not == 0, "every picture is on the graphics card before you see it (" + there + " there, " + not + " not" + (not > 0 ? ":" + which : "") + ").");
			Check(kept < 64L << 20, "their pixels aren't kept a second time in the computer's memory (" + (kept >> 20) + " MB).");
			uploadsBefore = LibRender2.Textures.TextureManager.UploadCount;
		}

		/// <summary>How long SqueezeChecks may take (seconds).</summary>
		private static readonly double SqueezeSeconds = double.TryParse(Environment.GetEnvironmentVariable("VR_SQUEEZE_SECONDS"), NumberStyles.Float, Inv, out double s) ? s : 3.0;

		/// <summary>The squeezed pictures (VrPictures) are the ones in their files: read back from the card and compared, as many
		/// as fit in three seconds, from all over; and each is repeated over a face the way it was asked for.</summary>
		private static void SqueezeChecks()
		{
			if (VrPictures.Why != null) { Skip("the squeezed pictures (" + VrPictures.Why + ")"); return; }
			List<KeyValuePair<Texture, int>> all = new List<KeyValuePair<Texture, int>>();
			int otherWay = 0;
			foreach (Texture t in LibRender2.Textures.TextureManager.RegisteredTextures)
			{
				if (t?.OpenGlTextures == null) continue;
				for (int k = 0; k < 4; k++)
				{
					OpenGlTexture g = t.OpenGlTextures[k];
					if (g == null || !g.Valid || VrPictures.Dots(g.Name) == g.Name) continue;
					all.Add(new KeyValuePair<Texture, int>(t, k));
					GL.BindTexture(TextureTarget.Texture2D, g.Name);
					GL.GetTexParameter(TextureTarget.Texture2D, GetTextureParameter.TextureWrapS, out int ws);
					GL.GetTexParameter(TextureTarget.Texture2D, GetTextureParameter.TextureWrapT, out int wt);
					OpenGlTextureWrapMode wrap = (OpenGlTextureWrapMode)k;
					if ((ws == (int)TextureWrapMode.Repeat) != (wrap == OpenGlTextureWrapMode.RepeatClamp || wrap == OpenGlTextureWrapMode.RepeatRepeat) ||
					    (wt == (int)TextureWrapMode.Repeat) != (wrap == OpenGlTextureWrapMode.ClampRepeat || wrap == OpenGlTextureWrapMode.RepeatRepeat)) otherWay++;
				}
			}
			int step = Math.Max(1, (int)(all.Count * 0.382)), looked = 0, wrong = 0;
			while (step > 1 && !Coprime(step, all.Count)) step++;
			double worst = 0;
			string which = "";
			System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
			for (int i = 0, at = 0; i < all.Count && clock.Elapsed.TotalSeconds < SqueezeSeconds; i++, at = (at + step) % all.Count)
			{
				Texture t = all[at].Key;
				if (!t.Origin.GetTexture(out Texture file) || file?.Bytes == null) continue;
				looked++;
				string off = SameDots(file, t.OpenGlTextures[all[at].Value].Name, ref worst);
				if (off == null) continue;
				wrong++;
				if (which.Length < 400) which += " " + Path.GetFileName(t.Origin.ToString()) + " (" + off + ")";
			}
			GL.BindTexture(TextureTarget.Texture2D, 0);
			Program.Renderer.LastBoundTexture = null;
			Check(looked > 0 && wrong == 0 && otherWay == 0, string.Format(Inv, "the squeezed pictures are the ones in their files ({0} of {1} compared, {2:0.0} off at most on average, {3} wrong{4}; {5} repeated another way).", looked, all.Count, worst, wrong, which, otherWay));
			if (all.Count > 0) LetGoChecks(all);
		}

		/// <summary>Pictures are let go of (another route or train, in place of this one): a squeezed one that others show too
		/// stays for them, the last one takes it along, and what was let go comes back from its file. While it loads again it's
		/// squeezed again; with no room left on the card it stays as it was.</summary>
		private static void LetGoChecks(List<KeyValuePair<Texture, int>> all)
		{
			string wrong = "";
			double worst = 0;
			int tried = 0;
			foreach (bool shared in new[] { false, true })
			{
				IGrouping<int, KeyValuePair<Texture, int>> group = all.GroupBy(p => VrPictures.Dots(p.Key.OpenGlTextures[p.Value].Name))
					.FirstOrDefault(g => g.Key != 0 && g.Select(p => p.Key).Distinct().Count() > 1 == shared && g.All(p => p.Key.OpenGlTextures[p.Value].Valid));
				if (group == null) continue;
				tried++;
				Texture one = group.First().Key, other = group.Select(p => p.Key).FirstOrDefault(t => t != one);
				int store = group.Key, way = group.First().Value;
				LibRender2.Textures.TextureManager.UnloadTexture(ref one);
				if (VrPictures.IsStore(store) != shared || GL.IsTexture(store) != shared) wrong += shared ? "; one that another shows too went" : "; the last one stayed on the card";
				if (!one.Origin.GetTexture(out Texture file) || file?.Bytes == null) continue;
				if (shared)
				{
					string off = SameDots(file, other.OpenGlTextures[group.First(p => p.Key == other).Value].Name, ref worst);
					if (off != null) wrong += "; the other one changed (" + off + ")";
				}
				if (!Program.CurrentHost.LoadTexture(ref one, (OpenGlTextureWrapMode)way) || !one.OpenGlTextures[way].Valid) wrong += "; it doesn't come back";
				else
				{
					string off = SameDots(file, one.OpenGlTextures[way].Name, ref worst);
					if (off != null) wrong += "; it comes back as something else (" + off + ")";
				}
				if (shared) continue;
				foreach (bool full in new[] { true, false })
				{
					string what = full ? "; with the card full " : "; loaded again ", why = VrPictures.Start();
					VrPictures.NoRoom = full;
					LibRender2.Textures.TextureManager.UnloadTexture(ref one);
					bool there = Program.CurrentHost.LoadTexture(ref one, (OpenGlTextureWrapMode)way) && one.OpenGlTextures[way].Valid;
					VrPictures.Summary(); // (done with it)
					VrPictures.NoRoom = false;
					int squeezed = VrPictures.Squeezed, left = VrPictures.LeftAlone, name = one.OpenGlTextures[way].Name;
					VrPictures.Rest();
					string off = there ? SameDots(file, name, ref worst) : null;
					if (why != null) wrong += what + "it didn't start: " + why;
					else if (!there || off != null) wrong += what + "it's " + (off ?? "gone");
					else if (squeezed != (full ? 0 : 1) || left != (full ? 1 : 0) || VrPictures.Dots(name) == name != full) wrong += what + "it's " + (full ? "squeezed all the same" : "not squeezed");
				}
			}
			GL.BindTexture(TextureTarget.Texture2D, 0);
			Program.Renderer.LastBoundTexture = null;
			Check(tried > 0 && wrong.Length == 0, "a picture that's let go takes its squeezed one along, unless another shows it too, and comes back, also with the card full (" + tried + " tried)" + wrong + ".");
		}

		private static bool Coprime(int a, int b)
		{
			while (b != 0) (a, b) = (b, a % b);
			return a == 1;
		}

		/// <summary>Compares a picture's file with what the graphics card has of it.</summary>
		/// <param name="worst">Raised to how far a visible dot's colour is off, on average, if it's more.</param>
		/// <returns>What is wrong, or null.</returns>
		private static string SameDots(Texture file, int name, ref double worst)
		{
			GL.BindTexture(TextureTarget.Texture2D, name);
			GL.GetTexLevelParameter(TextureTarget.Texture2D, 0, GetTextureParameter.TextureWidth, out int w);
			GL.GetTexLevelParameter(TextureTarget.Texture2D, 0, GetTextureParameter.TextureHeight, out int h);
			if (w != file.Width || h != file.Height) return w + " x " + h + " instead of " + file.Width + " x " + file.Height;
			byte[] a = file.Bytes, b = new byte[w * h * 4];
			GL.PixelStore(PixelStoreParameter.PackAlignment, 1);
			GL.GetTexImage(TextureTarget.Texture2D, 0, OpenTK.Graphics.OpenGL.PixelFormat.Rgba, PixelType.UnsignedByte, b);
			bool solid = file.GetTransparencyType() == TextureTransparencyType.Opaque;
			int each = a.Length / (w * h), row = a.Length / h;
			if (file.PixelFormat != OpenBveApi.Textures.PixelFormat.RGB && file.PixelFormat != OpenBveApi.Textures.PixelFormat.RGBAlpha && file.PixelFormat != OpenBveApi.Textures.PixelFormat.Paletted) return null;
			long off = 0, visible = 0, lost = 0, nearly = 0, half = 0, showing = 0;
			for (int y = 0; y < h; y++)
			for (int x = 0; x < w; x++)
			{
				int i = y * row + x * each, j = (y * w + x) * 4;
				int red, green, blue, alpha = 255;
				if (file.PixelFormat == OpenBveApi.Textures.PixelFormat.Paletted)
				{
					Color32 c = file.Palette32 != null && a[i] < file.Palette32.Length ? file.Palette32[a[i]] : new Color32(0, 0, 0, 255);
					red = c.R; green = c.G; blue = c.B;
					if (!solid) alpha = c.A;
				}
				else
				{
					red = a[i]; green = a[i + 1]; blue = a[i + 2];
					if (each == 4 && !solid) alpha = a[i + 3];
				}
				if (alpha == 255 && b[j + 3] < 247) lost++; // (3% see-through)
				else if (alpha == 255 && b[j + 3] != 255) nearly++;
				if (alpha > 0 && alpha < 255) half++;
				if (alpha == 0 && b[j + 3] > 8) showing++;
				if (alpha == 0) continue;
				visible++;
				off += Math.Abs(red - b[j]) + Math.Abs(green - b[j + 1]) + Math.Abs(blue - b[j + 2]);
			}
			double mean = off / (3.0 * Math.Max(1, visible));
			if (mean > worst) worst = mean;
			if (half < visible / 100) lost += nearly; // (a cut-out: OpenBVE draws what isn't quite solid in another pass)
			return mean > 8 ? mean.ToString("0.0", Inv) + " off" : lost > visible / 500 ? lost + " solid dots see-through" : showing > w * (long)h / 500 ? showing + " clear dots showing" : null;
		}

		// ---- the buttons, near their edges ----

		/// <summary>Every button pushed off its middle, on all four sides: it goes in, and nothing else does (PA pushed ICS
		/// too). All in one go, at the end: what they do (doors, horns) doesn't matter any more.</summary>
		private static void EdgeChecks(TrainBase train, bool conductor)
		{
			int done = 0;
			List<string> wrong = new List<string>();
			VrCabButtons.FakeTipCar = null;
			VrCabButtons.FakeTip = Program.Renderer.Camera.AbsolutePosition;
			VrCabButtons.Update(null, true, 0.02);
			foreach (VrCabButtons.Button b in VrCabButtons.Buttons.ToArray())
			{
				if (b.Def.Car >= 0 != conductor || !b.Placed) continue;
				if (b.Def.Keyed && VrKey.InUse) VrKey.TestPut(b.Def.Lock);
				Vector3 u = Vector3.Normalize(Vector3.Cross(b.Push, Math.Abs(b.Push.Y) < 0.9 ? Vector3.Down : Vector3.Right)), v = Vector3.Cross(b.Push, u);
				foreach (Vector3 off in new[] { u, -u, v, -v })
				{
					int[] before = VrCabButtons.Buttons.Select(o => o.Clicks).ToArray();
					double bottom = b.Def.Travel + 0.002;
					for (double a = -0.02; a < bottom + 0.022; a += 0.001)
					{
						double at = a <= bottom ? a : Math.Max(-0.02, 2 * bottom - a - 0.0);
						VrCabButtons.FakeTip = b.Face + b.Push * at + off * (0.55 * b.Radius);
						VrCabButtons.Update(null, true, 1.0 / 72.0);
					}
					VrCabButtons.FakeTip = b.Face - b.Push * 0.05;
					for (int i = 0; i < 12; i++) VrCabButtons.Update(null, true, 1.0 / 72.0);
					for (int i = 0; i < before.Length; i++)
					{
						VrCabButtons.Button o = VrCabButtons.Buttons[i];
						if (o == b && o.Clicks != before[i] + 1) wrong.Add(b.Def.Name + " clicked " + (o.Clicks - before[i]) + " times");
						if (o != b && o.Clicks != before[i]) wrong.Add(b.Def.Name + " pushed " + o.Def.Name + " too");
					}
				}
				done++;
			}
			VrCabButtons.FakeTip = null;
			VrCabButtons.ReleaseAll();
			if (done == 0) { Skip("the buttons' edges (no buttons)"); return; }
			Check(wrong.Count == 0, "each of the " + done + (conductor ? " conductor's" : "") + " buttons, pushed near its edge on all four sides, goes in alone" + (wrong.Count > 0 ? ": " + string.Join("; ", wrong.Distinct().Take(8)) : "") + ".");
			// a finger with none of them under it costs next to nothing
			System.Diagnostics.Stopwatch w = System.Diagnostics.Stopwatch.StartNew();
			VrCabButtons.FakeTip = Program.Renderer.Camera.AbsolutePosition;
			for (int i = 0; i < 50; i++) VrCabButtons.Update(null, true, 1.0 / 72.0);
			VrCabButtons.FakeTip = null;
			double ms = w.Elapsed.TotalMilliseconds / 50;
			Check(ms < 1.0, "the buttons take " + ms.ToString("0.00", Inv) + " ms of a frame.");
		}

		/// <summary>Two horn buttons, one under each hand: letting go of one doesn't stop the horn.</summary>
		private static void TwoHornsCheck(TrainBase train)
		{
			VrCabButtons.Button[] horns = VrCabButtons.Buttons.Where(b => b.Def.Car < 0 && b.Placed && b.Def.Command == Translations.Command.HornPrimary && b.Def.Mode == VrCabKit.Mode.Hold).ToArray();
			if (horns.Length < 2) return;
			void Both(double left, double right)
			{
				for (int i = 0; i < 30; i++)
				{
					double k = Math.Min(1.0, i / 20.0);
					VrCabButtons.FakeLeftTip = horns[0].Face + horns[0].Push * (-0.02 + (left + 0.02) * k);
					VrCabButtons.FakeTip = horns[1].Face + horns[1].Push * (-0.02 + (right + 0.02) * k);
					VrCabButtons.Update(null, true, 1.0 / 72.0);
				}
			}
			VrCabButtons.FakeTipCar = null;
			Both(horns[0].Def.Travel, horns[1].Def.Travel);
			bool both = HornSounding(train);
			for (int i = 0; i < 10; i++)
			{
				VrCabButtons.FakeLeftTip = horns[0].Face - horns[0].Push * 0.02;
				VrCabButtons.FakeTip = horns[1].Face + horns[1].Push * horns[1].Def.Travel;
				VrCabButtons.Update(null, true, 1.0 / 72.0);
			}
			bool one = HornSounding(train);
			VrCabButtons.FakeLeftTip = null;
			VrCabButtons.FakeTip = horns[1].Face - horns[1].Push * 0.02;
			for (int i = 0; i < 10; i++) VrCabButtons.Update(null, true, 1.0 / 72.0);
			bool none = HornSounding(train);
			VrCabButtons.FakeTip = null;
			Check(both && one && !none, "two horn buttons held: letting go of one doesn't stop the horn, letting go of both does.");
		}

		// ---- where the keyholes point ----

		/// <summary>Each keyhole looks straight out of the panel it's in (the R211A's conductor's switch stood 40 degrees askew),
		/// and so does each button lifted out of a wall.</summary>
		private static void SquareChecks(TrainBase train, bool conductor)
		{
			double worst = 0.0;
			string which = "";
			int n = 0;
			void See(string name, int carIndex, Vector3 at, Vector3 into)
			{
				if (!WallNormal(train, carIndex, at, into, out Vector3 normal)) return;
				double off = Math.Acos(Math.Min(1.0, Math.Abs(Vector3.Dot(normal, into)))) * 180.0 / Math.PI;
				n++;
				if (off > worst) { worst = off; which = name; }
			}
			for (int i = 0; i < VrKey.LockCount; i++)
			{
				if (VrKey.Keyhole(train, i, out Vector3 hole, out Vector3 inward, out _)) See("keyhole " + i, conductor ? VrConductor.Car : -1, hole, inward);
			}
			if (n == 0) return;
			Check(worst < 8.0, "each of the " + n + " keyhole(s) is square to the panel round it (" + worst.ToString("0.0", Inv) + " degrees off at most" + (worst > 0.1 ? ": " + which : "") + ").");
		}

		/// <summary>The panel round a point: the plane of what's hit 1 to 6 cm to its four sides, going the same way.</summary>
		private static bool WallNormal(TrainBase train, int carIndex, Vector3 at, Vector3 into, out Vector3 normal)
		{
			normal = Vector3.Zero;
			Vector3 u = Vector3.Normalize(Vector3.Cross(into, Math.Abs(into.Y) < 0.9 ? Vector3.Down : Vector3.Right)), v = Vector3.Cross(into, u);
			Vector3?[] hit = new Vector3?[4];
			for (int k = 0; k < 4; k++)
			{
				foreach (double d in new[] { 0.012, 0.02, 0.03, 0.045, 0.06 }) // (close by first: the R211A's switch is on a small box of its own)
				{
					Vector3 from = at + (k == 0 ? u : k == 1 ? -u : k == 2 ? v : -v) * d - into * 0.06;
					if (FirstHit(train, carIndex, from, into, 0.12, out double far)) { hit[k] = from + into * far; break; }
				}
				if (hit[k] == null) return false;
			}
			normal = Vector3.Normalize(Vector3.Cross(hit[0].Value - hit[1].Value, hit[2].Value - hit[3].Value));
			return true;
		}

		/// <summary>The nearest triangle of the driver's cab (carIndex below 0) or a car's body along a line.</summary>
		private static bool FirstHit(TrainBase train, int carIndex, Vector3 from, Vector3 way, double reach, out double far)
		{
			far = double.MaxValue;
			CarBase car = train.Cars[carIndex < 0 ? train.DriverCar : carIndex];
			if (!car.CarSections.TryGetValue(carIndex < 0 ? CarSectionType.Interior : CarSectionType.Exterior, out CarSection section)) return false;
			foreach (AnimatedObject e in section.Groups[0].Elements ?? new AnimatedObject[0])
			{
				ObjectState s = e?.internalObject;
				Mesh mesh = s?.Prototype?.Mesh;
				if (mesh?.Faces == null || e.CurrentState < 0) continue;
				Matrix4D m = s.Rotate * s.Translation;
				foreach (MeshFace f in mesh.Faces)
				{
					// (the loader merges a model's faces into lists of triangles: read as fans, they gave panels askew)
					foreach (int[] t in VrKeySwitch.Triangles(f))
					{
						Vector3 a = VrCabTouch.ModelToWorld(m, mesh.Vertices[t[0]].Coordinates);
						if ((a - from).NormSquared() > 25.0) continue;
						Vector3 b = VrCabTouch.ModelToWorld(m, mesh.Vertices[t[1]].Coordinates), c = VrCabTouch.ModelToWorld(m, mesh.Vertices[t[2]].Coordinates);
						Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(way, e2);
						double det = Vector3.Dot(e1, p);
						if (Math.Abs(det) > 1e-12)
						{
							Vector3 q = from - a;
							double s1 = Vector3.Dot(q, p) / det;
							Vector3 r = Vector3.Cross(q, e1);
							double s2 = Vector3.Dot(way, r) / det, d = Vector3.Dot(e2, r) / det;
							if (s1 >= 0 && s2 >= 0 && s1 + s2 <= 1 && d >= 0 && d < far) far = d;
						}
					}
				}
			}
			return far <= reach;
		}

		// ---- a real pause ----

		private static int pauseSide;
		private static bool pauseHorn, pauseHeld, pausePicture;
		private static int pauseSounds;
		private static VrCabButtons.Button pauseButton;
		private static readonly System.Diagnostics.Stopwatch paused = new System.Diagnostics.Stopwatch();
		private const double PauseTime = 6.0;

		/// <summary>The doors told to shut and the horn held, then the pause panel for six seconds: time stands still, the horn
		/// is quiet, and it all goes on where it was.</summary>
		private static bool PauseStage(TrainBase train, double dt)
		{
			switch (stage)
			{
				case 57:
					VrCabButtons.FakeTipCar = null;
					if (frames++ == 0)
					{
						pauseSide = VrDoorPanel.Configured ? 0 : -1;
						if (pauseSide >= 0 && VrKey.InUse) VrKey.TestPut(0);
						if (pauseSide >= 0) VrDoorPanel.Press(train, VrDoorPanel.Action.OpenLeft);
						pauseButton = VrCabButtons.Buttons.Find(b => b.Def.Car < 0 && b.Placed && b.Def.Command == Translations.Command.HornPrimary && b.Def.Mode == VrCabKit.Mode.Hold);
					}
					VrCabButtons.FakeTip = pauseButton == null ? Program.Renderer.Camera.AbsolutePosition : pauseButton.Face + pauseButton.Push * Math.Min(pauseButton.Def.Travel + 0.001, -0.02 + 0.001 * frames);
					VrCabButtons.Update(null, true, dt);
					if (t < 0.8 || frames < 40) return false;
					pauseHorn = pauseButton != null && HornSounding(train);
					if (pauseSide >= 0) VrDoorPanel.Press(train, VrDoorPanel.Action.CloseLeft);
					pauseHeld = pauseSide >= 0 && VrDoorPanel.ClosingIn(pauseSide) > 0.5; // (the R62a's have no chime to wait for)
					pauseSounds = Sounds.HeardNow();
					pausePicture = false;
					paused.Restart();
					VrMenu.OpenInGame(null);
					Next(58);
					return false;
				case 58:
				{
					// the first frame after it
					double time = t;
					VrCabButtons.Update(null, true, dt);
					Check(time < 0.5, "after a pause of " + PauseTime.ToString("0", Inv) + " s the game goes on where it was (the first frame counts as " + time.ToString("0.00", Inv) + " s).");
					if (pauseHeld) Check(VrDoorPanel.Closing(pauseSide) && DoorsOpen(train, pauseSide), "doors told to shut just before a pause are still waiting to after it.");
					else if (pauseSide >= 0) Log("this train's doors shut without a warning: nothing waits through a pause.");
					VrCabButtons.FakeTip = null;
					Next(59);
					return false;
				}
				case 59:
					VrCabButtons.Update(null, true, dt);
					if (frames++ < 10) return false;
					if (frames == 11 && pauseSounds > 0) Check(Sounds.HeardNow() > 0, "the train's sounds go on after it (" + Sounds.HeardNow() + ").");
					if (pauseSide >= 0 && (VrDoorPanel.Closing(pauseSide) || DoorsOpen(train, pauseSide)) && t < 15.0) return false;
					if (pauseSide >= 0) Check(!VrDoorPanel.Closing(pauseSide) && !DoorsOpen(train, pauseSide), "and then they shut.");
					Next(99);
					return false;
			}
			return false;
		}

		/// <summary>A frame of the game while it's paused (no headset). True: close the game.</summary>
		internal static bool PausedFrame()
		{
			if (!paused.IsRunning || stage != 58) return false;
			TrainBase train = TrainManager.PlayerTrain;
			if (!pausePicture && paused.Elapsed.TotalSeconds > 0.5 * PauseTime)
			{
				pausePicture = true;
				if (pauseHorn) Check(!HornSounding(train) && !HornHeard(train), "the horn held in as you pause stops.");
				Check(Sounds.HeardNow() == 0, "nothing sounds while the game is paused (" + Sounds.HeardNow() + " of the " + pauseSounds + " sounds before it).");
				CarBase.VrTrainVisible = true;
				Snapshot("paused", true);
			}
			if (paused.Elapsed.TotalSeconds < PauseTime) return false;
			paused.Reset();
			VrMenu.Centre(VrMenu.Hit.Resume, -1, out double x, out double y);
			VrMenu.Click(x, y);
			t = 0.0;
			return false;
		}

		// ---- what's held, on the move ----

		/// <summary>Hands that keep still in the cab hold the handle, with the horn cord and then a window sash in the other hand,
		/// over half a kilometre of line, curves and grades and all: nothing they hold moves (DESIGN §17.44).</summary>
		private static void RideChecks(TrainBase train)
		{
			CarBase car = train.Cars[train.DriverCar];
			VrCord.Cord cord = VrCord.Cords.Count > 0 ? VrCord.Cords[0] : null;
			VrWindow.Window sash = VrWindow.Windows.Find(w => w.Car < 0);
			Vector3 at = Vector3.Zero;
			double moved = 0.0, slid = 0.0;
			int notches = 0;
			bool kept = true;
			string handle = "";
			// (one hand holds one thing at a time)
			for (int part = 0; part < 2; part++)
			{
				bool pulls = part == 0 && cord != null, slides = part == 1 && sash != null;
				void Hold(double grip)
				{
					if (pulls) CordHand(train, VrWalk.FromCar(car, at), grip, 1.0 / 72.0);
					if (slides) WindowHand(train, sash, VrWalk.FromCar(car, at), grip);
				}
				if (pulls && VrCord.Where(cord, out Vector3 h, out Vector3 d) || slides && VrWindow.Where(train, sash, out h, out d, out _))
				{
					at = VrWalk.ToCar(car, h);
					Hold(0.0);
					Hold(1.0);
					at = VrWalk.ToCar(car, h + d * (pulls ? 0.5 * cord.Travel : 0.2));
				}
				else if (pulls || slides) kept = false; // (not placed)
				for (int i = 0; i < 3; i++) Hold(1.0);
				double pull = cord?.Pull ?? 0.0, open = sash?.Open ?? 0.0;
				void Look()
				{
					if (pulls) { moved = Math.Max(moved, Math.Abs(cord.Pull - pull)); kept &= cord.Holder == 1; }
					if (slides) { slid = Math.Max(slid, Math.Abs(sash.Open - open)); kept &= sash.Holder == 1; }
				}
				Look();
				notches += VrCabHandle.RideTest(350, () =>
				{
					MoveTrain(train, 0.7);
					Program.TrainManager.UpdateTrainObjects(0.0, true);
					train.Cars[train.CameraCar].UpdateCamera(); // you ride along
					World.UpdateAbsoluteCamera(0.0);
					Hold(1.0);
					Look();
				}, out handle);
				Hold(0.0);
				VrCord.Fake = VrWindow.Fake = null;
				VrCord.ReleaseAll();
				VrWindow.ReleaseAll();
			}
			Check(kept && moved < 0.002 && slid < 0.002 && notches == 0, string.Format(Inv, "what still hands hold stays put over 490 m of line: {0}{1}{2}{3}.",
				handle.Length > 0 ? "the " + handle + " changed " + notches + " time(s)" : "no handle", cord != null ? ", the " + cord.Name + " moved " + (moved * 1000).ToString("0.0", Inv) + " mm" : "",
				sash != null ? ", the " + sash.Name + " slid " + (slid * 1000).ToString("0.0", Inv) + " mm" : "", kept ? "" : " (one was let go of)"));
		}

		// ---- the last things ----

		/// <summary>What goes wrong in a train's plugin at a key doesn't end the game (P, with the R142).</summary>
		private static void PluginChecks(TrainBase train)
		{
			if (train.Plugin == null) { Skip("a failing plugin (this train has none)"); return; }
			string wrong = "";
			foreach (VirtualKeys key in new[] { VirtualKeys.RaisePantograph, VirtualKeys.LowerPantograph, VirtualKeys.A1, VirtualKeys.WiperSpeedUp })
			{
				try
				{
					train.Plugin.KeyDown(key);
					train.Plugin.KeyUp(key);
				}
				catch (Exception ex)
				{
					wrong += " " + key + ": " + ex.GetType().Name;
				}
			}
			Check(wrong.Length == 0, "whatever the train's plugin does with a key, the game goes on" + wrong + ".");
		}

		/// <summary>The controls file: the rows a cab's VR controls add while the game runs are not the player's.</summary>
		private static void ControlsFileCheck()
		{
			string file = Path.Combine(Path.GetTempPath(), "openbve-vr-controls-" + System.Diagnostics.Process.GetCurrentProcess().Id + ".cfg");
			try
			{
				Interface.SaveControls(file, Interface.CurrentControls);
				string text = File.ReadAllText(file);
				int touch = Interface.CurrentControls.Count(c => c.Method == ControlMethod.Touch);
				Check(text.Length > 1000 && text.IndexOf("touch", StringComparison.OrdinalIgnoreCase) < 0, "saving the keys leaves out the cab's own controls (" + touch + " of them).");
			}
			finally
			{
				File.Delete(file);
			}
		}

		/// <summary>A small route pack written and read back, and a damaged one: an error, not a hang or a crash.</summary>
		private static void PackCheck()
		{
			string file = Path.Combine(Path.GetTempPath(), "openbve-vr-" + System.Diagnostics.Process.GetCurrentProcess().Id + ".obvrpack");
			try
			{
				RoutePack p = new RoutePack { RouteName = "A route", LayerSize = 4, LayersPerArray = 8, CabEyeHeight = 2.4f, CabEyeSide = 0.7f, CabEyeAhead = -0.5f };
				for (int l = 0; l < 2; l++) p.Layers.Add(Enumerable.Range(0, 64).Select(i => (byte)(i * 3 + l)).ToArray());
				p.Meshes.Add(new PackMesh { Vertices = Enumerable.Range(0, 3 * RoutePack.FloatsPerVertex).Select(i => i * 0.5f).ToArray(), RunArray = new[] { 0 }, RunFirst = new[] { 0 }, RunCount = new[] { 3 }, RunKind = new[] { 1 }, CentreX = 1f, Radius = 2f });
				double[] one = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 5, 6, 7, 1 };
				p.Objects.Add(new PackObject { Mesh = 0, Matrix = one, Start = 10, End = 20 });
				p.Cab.Add(new PackObject { Mesh = 0, Matrix = one, Start = double.MinValue, End = double.MaxValue });
				for (int i = 0; i < 2; i++) p.Track.Add(new PackTrackPoint { TrackPosition = 5 * i, Z = 5 * i, DirZ = 1, UpY = 1 });
				p.Stations.Add(new PackStation { Name = "First", StopPosition = 4 });
				p.Save(file);
				p.Save(file); // over the last one
				RoutePack q = RoutePack.Load(file);
				bool same = q.RouteName == p.RouteName && q.Layers.Count == 2 && q.Layers[1].SequenceEqual(p.Layers[1]) && q.Meshes.Count == 1 && q.Meshes[0].RunKind[0] == 1 && q.Meshes[0].RunCount[0] == 3 &&
				            q.Meshes[0].Vertices.Length == p.Meshes[0].Vertices.Length && q.Objects.Count == 1 && q.Objects[0].Matrix.SequenceEqual(one) && q.Objects[0].End == 20 && q.Cab.Count == 1 &&
				            q.Track.Count == 2 && q.Stations[0].Name == "First" && Math.Abs(q.CabEyeHeight - 2.4) < 1e-3 && !File.Exists(file + ".part");
				byte[] whole = File.ReadAllBytes(file);
				int refused = 0;
				foreach (int cut in new[] { 0, 5, whole.Length / 2, whole.Length - 9 })
				{
					File.WriteAllBytes(file, whole.Take(cut).ToArray());
					try { RoutePack.Load(file); } catch (Exception) { refused++; }
				}
				Check(same && refused == 4, "a route pack for the Quest app reads back as it was written, and a cut-off one is refused (" + refused + " of 4).");
			}
			finally
			{
				File.Delete(file);
			}
		}

		/// <summary>How much of a picture is different from another of the same view: the share of its points where a colour is
		/// off by more than `level`.</summary>
		private static double Differs(byte[] a, byte[] b, int level)
		{
			if (a == null || b == null || a.Length != b.Length) return 1.0;
			int n = 0;
			for (int i = 0; i < a.Length; i += 4)
			{
				if (Math.Abs(a[i] - b[i]) > level || Math.Abs(a[i + 1] - b[i + 1]) > level || Math.Abs(a[i + 2] - b[i + 2]) > level) n++;
			}
			return 4.0 * n / a.Length;
		}

		private const string NoFast = "faster drawing against plain (it is off in this run)";

		/// <summary>"Faster drawing" on: this view drawn with it and without is the same picture.</summary>
		private static void FastCheck(string name, byte[] fast)
		{
			if (!VrTexArray.Active) { if (!skipped.Contains(NoFast)) Skip(NoFast); return; }
			VrTexArray.Active = false;
			byte[] plain;
			try { plain = Snapshot(name + "-plain", true); }
			finally { VrTexArray.Active = true; }
			double off = Differs(fast, plain, 48);
			Check(off < 0.02, "faster drawing shows the same picture (" + name + ": " + (100 * off).ToString("0.0", Inv) + " % of it differs).");
		}

		/// <summary>Everything that waits for the end of the run.</summary>
		private static void LastChecks(TrainBase train)
		{
			bool conductor = VrConductor.Active;
			SquareChecks(train, conductor);
			EdgeChecks(train, conductor);
			if (!conductor) TwoHornsCheck(train);
			PluginChecks(train);
			ControlsFileCheck();
			PackCheck();
			VrMenu.SelfTest(Check);
			long more = LibRender2.Textures.TextureManager.UploadCount - uploadsBefore;
			Log(more + " picture(s) asked for that weren't on the graphics card, during the run.");
			FixChecks(train);
			Check(black.Count == 0, "every picture shows something" + (black.Count == 0 ? "." : ": " + string.Join(", ", black) + " is all black."));
		}
	}
}
