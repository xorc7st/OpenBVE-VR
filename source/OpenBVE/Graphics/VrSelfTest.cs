// OpenBVE VR: a self-test of hand driving and TOD touch that runs on the desktop, without a headset.
// OpenBve.exe /vrselftest=1 /route=... /train=...  - waits for the cab, runs the checks, writes them to the log
// ("VR self-test:" lines) and quits. Nothing is saved.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using OpenTK.Graphics.OpenGL;
using LibRender2.Trains;
using TrainManager.Car;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static partial class VrSelfTest
	{
		internal static bool Requested;
		/// <summary>/vrselftest=2: only the checks that need no waiting (VrSelfTestFixes.cs).</summary>
		internal static bool Short;
		private static bool kitLoaded;
		private static bool beeped;

		private static bool Beeping(TrainBase train)
		{
			return train.Cars[train.DriverCar].Sounds.Plugin.TryGetValue(0, out var s) && s.Buffer != null && s.IsPlaying;
		}
		private static int stage;
		private static double t;
		private static int failures;
		private static TouchElement zone;
		private static int screenBefore, pressesBefore, screenIndex;
		private static Vector3 centre, far;

		/// <summary>Puts the fake fingertip at this world point, held in the cab's car so it moves with it as a hand does.</summary>
		/// <summary>The modelled key switches (DESIGN §17.26): one on every keyhole, and the barrel of the one the key is in
		/// turned with it.</summary>
		private static void KeySwitchChecks()
		{
			Check(VrKeySwitch.Count == VrKey.LockCount, "every keyhole has a modelled key switch (" + VrKeySwitch.Count + " of " + VrKey.LockCount + ").");
			Check(VrKeySwitch.Textured == VrKeySwitch.Count, "each key switch is faced with its door panel's own photo (" + VrKeySwitch.Textured + " of " + VrKeySwitch.Count + ").");
			double a = VrKeySwitch.BarrelAngle(Math.Max(0, VrKey.LockIndex));
			Check(!double.IsNaN(a) && Math.Abs(a - VrKey.LockAngle) < 0.1 && Math.Abs(a) > 0.5,
				"the switch's barrel turns with the key (" + (a * 180 / Math.PI).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " degrees, the key " +
				(VrKey.LockAngle * 180 / Math.PI).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + ").");
		}

		/// <summary>The platform CCTV monitors (OPTO, DESIGN §17.28): at every station; the start station's cameras draw a
		/// picture with the platform and the train in it; looking at the monitors counts, a CLOSE without a look is logged.</summary>
		private static void MonitorChecks(TrainBase train)
		{
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			int stops = 0, off = 0;
			for (int si = 0; si < Program.CurrentRoute.Stations.Length; si++)
			{
				var st = Program.CurrentRoute.Stations[si];
				if (st != null && !st.Dummy && st.Stops != null && st.PlayerStops() && (st.OpenLeftDoors || st.OpenRightDoors) &&
				    st.Stops.Any(p => Program.CurrentRoute.Tracks.ContainsKey(p.RailIndex) && st.GetStopIndex(train, p.RailIndex) >= 0))
				{
					// the route's VR file can turn a station's monitors off (DESIGN §17.33)
					if (VrRouteFile.MonitorsOff(si)) off++;
					else stops++;
				}
			}
			if (off > 0)
			{
				Check(VrPlatformMonitor.TurnedOff == off && VrPlatformMonitor.Monitors.TrueForAll(mon => !VrRouteFile.MonitorsOff(mon.Station)),
					"no platform monitors at the " + off + " station(s) the route's VR file turns them off at (" + VrPlatformMonitor.TurnedOff + " left out).");
			}
			Check(VrPlatformMonitor.Stations == stops && stops > 0, "every station the train stops at has platform monitors (" + VrPlatformMonitor.Stations + " of " + stops + ", " + VrPlatformMonitor.Monitors.Count + " pair(s)).");
			if (VrPlatformMonitor.Monitors.Count == 0) return;
			bool monitorsOn = VrPlatformMonitor.Enabled;
			VrPlatformMonitor.Enabled = true; // they may be turned off in the player's own settings
			NewRenderer r = Program.Renderer;
			var cam = r.Camera;
			Vector3 eye = cam.AbsolutePosition;
			List<VrPlatformMonitor.Monitor> here = train.Station >= 0 ? VrPlatformMonitor.At(train.Station) : new List<VrPlatformMonitor.Monitor>();
			if (here.Count == 0) here = VrPlatformMonitor.Monitors.OrderBy(x => (x.Position - eye).Norm()).Take(1).ToList();
			VrPlatformMonitor.Monitor m = here.OrderBy(x => (x.Position - eye).Norm()).First();
			Vector3 local = VrWalk.ToCar(train.Cars[train.DriverCar], m.Position) - train.Cars[train.DriverCar].Driver;
			Log(string.Format(inv, "the start station's monitors ({0}, {1} side): {2:0.0} m from the driver's eye, {3:0.00} m ahead, {4:0.00} m out, {5:0.00} m up.",
				Program.CurrentRoute.Stations[m.Station].Name, m.Side == 0 ? "left" : "right", (m.Position - eye).Norm(), local.Z, local.X, local.Y));
			// the whole train is drawn while the monitors are live
			global::TrainManager.Car.CarBase.VrTrainVisible = true;
			global::TrainManager.Car.CarBase.VrNearCar = -1;
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			VrPlatformMonitor.Update(r, eye, cam.AbsoluteDirection, 0.0); // shown
			// (each camera draws with its own edges of the picture, and gives the headset's back: what you saw at the sides was gone)
			var edges = (r.VrCullLeft, r.VrCullRight, r.VrCullUp, r.VrCullDown);
			(r.VrCullLeft, r.VrCullRight, r.VrCullUp, r.VrCullDown) = (-1.31, 1.32, 1.33, -1.34);
			for (int k = 0; k < m.Cameras.Count; k++)
			{
				VrPlatformMonitor.Camera c = m.Cameras[k];
				VrPlatformMonitor.Render(r, c);
				if (k == 0) Check((r.VrCullLeft, r.VrCullRight, r.VrCullUp, r.VrCullDown).Equals((-1.31, 1.32, 1.33, -1.34)), "a platform camera's picture leaves the headset's own view as it was.");
				byte[] p = VrPlatformMonitor.Pixels(c);
				double sum = 0.0, sum2 = 0.0;
				int n = p.Length / 4;
				for (int i = 0; i < n; i++)
				{
					double l = 0.114 * p[4 * i] + 0.587 * p[4 * i + 1] + 0.299 * p[4 * i + 2];
					sum += l;
					sum2 += l * l;
				}
				double mean = sum / n, sd = Math.Sqrt(Math.Max(0.0, sum2 / n - mean * mean));
				SavePicture("monitor-camera-" + k, p, VrPlatformMonitor.PictureWidth, VrPlatformMonitor.PictureHeight);
				Check(sd > 12.0, string.Format(inv, "platform camera {0} draws a picture (mean {1:0}, contrast {2:0}).", k + 1, mean, sd));
			}
			// (a train's moving adverts went on a picture for each of them: milliseconds, for something nobody can see on that screen)
			long asked = LibRender2.Textures.TextureManager.UploadCount, took = LibRender2.Textures.TextureManager.UploadMs;
			if (m.Cameras.Count > 0) VrPlatformMonitor.Render(r, m.Cameras[0]);
			asked = LibRender2.Textures.TextureManager.UploadCount - asked;
			took = LibRender2.Textures.TextureManager.UploadMs - took;
			Check(asked == 0, "a platform camera's next picture puts nothing on the graphics card that's there already (" + asked + " asked for, " + took + " ms).");
			(r.VrCullLeft, r.VrCullRight, r.VrCullUp, r.VrCullDown) = edges;
			// pictures: the monitors from the driver's seat, from the cab's side window on the platform's side, and close up
			LibRender2.Cameras.CameraAlignment was = cam.Alignment;
			var dc = train.Cars[train.DriverCar];
			double halfW = 0.5 * (dc.Width > 0.5 ? dc.Width : 2.7);
			for (int v = 0; v < 2; v++)
			{
				// the window: leaning out of the cab's side window on the platform's side, standing (as an OPTO T/O does)
				Vector3 offset = v == 0 ? Vector3.Zero : new Vector3((m.Side == 0 ? -1.0 : 1.0) * (halfW + 0.12) - dc.Driver.X, 0.35, -0.4);
				Vector3 rel = local - offset;
				cam.Alignment = new LibRender2.Cameras.CameraAlignment(offset, Math.Atan2(rel.X, rel.Z), Math.Atan2(rel.Y, Math.Sqrt(rel.X * rel.X + rel.Z * rel.Z)), 0.0, 0.0, cam.Alignment.Zoom);
				World.UpdateAbsoluteCamera(0.0);
				Program.TrainManager.UpdateTrainObjects(0.0, true);
				Snapshot(v == 0 ? "monitor-from-seat" : "monitor-from-window", true);
			}
			cam.Alignment = was;
			World.UpdateAbsoluteCamera(0.0);
			Vector3 pos = cam.AbsolutePosition, dir = cam.AbsoluteDirection, up = cam.AbsoluteUp, side = cam.AbsoluteSide;
			Vector3 near = m.Position + m.Facing * 1.1;
			cam.SetEyePose(near, -m.Facing, m.Up, VrPlatformMonitor.SideOf(-m.Facing, m.Up));
			Snapshot("monitor-close", true);
			cam.SetEyePose(pos, dir, up, side);
			World.UpdateAbsoluteCamera(0.0);
			// the procedure: a CLOSE without a look is logged; looking at the monitors counts
			VrPlatformMonitor.FakeHead = eye;
			VrPlatformMonitor.FakeLook = -(m.Position - eye); // looking away
			for (int i = 0; i < 4; i++) VrPlatformMonitor.Update(r, eye, cam.AbsoluteDirection, 0.25);
			int missed = VrPlatformMonitor.Missed;
			VrPlatformMonitor.OnClose();
			Check(VrPlatformMonitor.StopStation >= 0 && VrPlatformMonitor.Missed == missed + 1 && !VrPlatformMonitor.Seen, "a CLOSE without a look at the platform monitors is logged (" + (VrPlatformMonitor.Missed - missed) + ").");
			VrPlatformMonitor.FakeLook = m.Position - eye;
			for (int i = 0; i < 4; i++) VrPlatformMonitor.Update(r, eye, cam.AbsoluteDirection, 0.15);
			Check(VrPlatformMonitor.Seen, "looking at the platform monitors for a moment counts as looking at the platform.");
			VrPlatformMonitor.FakeHead = null;
			VrPlatformMonitor.FakeLook = null;
			VrPlatformMonitor.Enabled = monitorsOn;
		}

		/// <summary>Seated, the stick moves the view with no walls and the camera's car stays the driver's: the owner moved
		/// to the conductor's car that way, and it stayed a far car, its panels and buttons left out (DESIGN §17.29). The
		/// car drawn in full is the one the head is in.</summary>
		private static void NearCarCheck(TrainBase train)
		{
			int far = VrConductor.Car, keep = train.CameraCar;
			Vector3 head = VrWalk.FromCar(train.Cars[far], new Vector3(0.0, 1.7, 0.0));
			train.CameraCar = train.DriverCar;
			VrRenderer.NearCars(true, head);
			int near = CarBase.VrNearCar;
			train.CameraCar = keep;
			VrRenderer.NearCars(true, Program.Renderer.Camera.AbsolutePosition);
			Check(near == far, "the head in car " + far + " with the camera's car still the driver's (seated, moved with the stick): car " + near + " is drawn in full.");
		}

		/// <summary>The end doors (tall parts at either end of a car's body) are never left out of a far car: through the
		/// end-door windows you see down the train (the owner's R142 run, DESIGN §17.29).</summary>
		private static void EndDoorCheck(TrainBase train)
		{
			int near = CarBase.VrNearCar < 0 ? train.CameraCar : CarBase.VrNearCar, far = -1;
			for (int i = 0; i < train.Cars.Length; i++)
			{
				if (i != train.DriverCar && (far < 0 || Math.Abs(i - near) > Math.Abs(far - near))) far = i;
			}
			if (far < 0 || !train.Cars[far].CarSections.TryGetValue(CarSectionType.Exterior, out CarSection body) || body.Groups == null || body.Groups.Length == 0)
			{
				Log("no far car body to look at the end doors of.");
				return;
			}
			CarBase car = train.Cars[far];
			double carHalf = 0.5 * (car.Length > 1.0 ? car.Length : 18.0);
			int doors = 0, hidden = 0, leftOut = 0;
			foreach (AnimatedObject e in body.Groups[0].Elements ?? new AnimatedObject[0])
			{
				if (e?.States == null) continue;
				if (e.VrDetailHidden) leftOut++;
				ObjectState st = e.States.FirstOrDefault(o => o?.Prototype?.Mesh?.Vertices != null && o.Prototype.Mesh.Vertices.Length > 0);
				if (st == null) continue;
				double minY = double.MaxValue, maxY = double.MinValue, minZ = double.MaxValue, maxZ = double.MinValue;
				foreach (VertexTemplate v in st.Prototype.Mesh.Vertices)
				{
					double y = v.Coordinates.Y + st.Translation.Row3.Y, z = v.Coordinates.Z - st.Translation.Row3.Z; // (kept the other way round, as in CarBase.LeaveOut)
					minY = Math.Min(minY, y); maxY = Math.Max(maxY, y); minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
				}
				if (maxY - minY > 1.4 && (maxZ > carHalf - 1.0 || minZ < -carHalf + 1.0) && maxZ - minZ < 0.6 * carHalf)
				{
					doors++;
					if (e.VrDetailHidden) hidden++;
				}
			}
			if (doors == 0) Skip("the end doors of a far car (this train's bodies have no tall parts at their ends)");
			else Check(hidden == 0, "the end doors of car " + far + " (" + Math.Abs(far - near) + " car(s) away) are drawn: " + doors + " tall part(s) at its ends, " + hidden + " left out (" + leftOut + " part(s) left out in all).");
		}

		/// <summary>The sound thread can still be loading a sound as the game quits and its plugins are unloaded: that once
		/// crashed the game after a self-test had finished (DESIGN §17.28). A load then just fails.</summary>
		/// <summary>The settings (DESIGN §17.31): every row steps and stays in its range; saving keeps every setting (it
		/// used to drop platformMonitors= when the player size changed) and lines it doesn't know. vr.cfg and update.cfg
		/// are put back afterwards.</summary>
		private static void SettingsChecks()
		{
			string folder = Program.FileSystem.SettingsFolder;
			string vrCfg = System.IO.Path.Combine(folder, "vr.cfg"), updateCfg = System.IO.Path.Combine(folder, "update.cfg");
			string keepVr = System.IO.File.Exists(vrCfg) ? System.IO.File.ReadAllText(vrCfg) : null;
			string keepUpdate = System.IO.File.Exists(updateCfg) ? System.IO.File.ReadAllText(updateCfg) : null;
			var snap = (VrRenderer.PlayerScale, VrRenderer.WalkSpeed, VrRenderer.SnapTurnDegrees, VrRenderer.FarScenery, VrPlatformMonitor.Enabled,
				VrRenderer.ShowStats, VrRenderer.MirrorEvery, VrRenderer.RequestedMsaa, VrRenderer.Graphics, VrSettings.UpdateCheck);
			var snap2 = (VrComfort.LeftHanded, VrComfort.SeatHeight, VrComfort.Vignette, VrSettings.FastDrawing, VrIntercom.Microphone, VrIntercom.Volume);
			var offFirst = (VrRadio.Enabled, VrPhoto.Enabled, VrSteady.Enabled);
			try
			{
				bool inRange = true;
				var seen = new List<string>();
				bool Fits() => VrRenderer.PlayerScale >= VrRenderer.MinPlayerScale - 1e-9 && VrRenderer.PlayerScale <= VrRenderer.MaxPlayerScale + 1e-9 &&
				               VrRenderer.WalkSpeed >= VrRenderer.MinWalkSpeed - 1e-9 && VrRenderer.WalkSpeed <= VrRenderer.MaxWalkSpeed + 1e-9 &&
				               VrRenderer.SnapTurnDegrees >= 0 && VrRenderer.SnapTurnDegrees <= 90 && (VrRenderer.FarScenery == 0 || VrRenderer.FarScenery >= 100) &&
				               VrRenderer.MirrorEvery >= 0 && VrRenderer.RequestedMsaa >= 0 && VrComfort.SeatHeight >= VrComfort.MinSeatHeight - 1e-9 && VrComfort.SeatHeight <= VrComfort.MaxSeatHeight + 1e-9 &&
				               VrIntercom.Volume >= 0.0 && VrIntercom.Volume <= VrIntercom.MaxVolume + 1e-9;
				foreach (VrSettings.Setting st in VrSettings.All)
				{
					var values = new HashSet<string> { st.Value() };
					bool fits = true;
					for (int i = 0; i < 40; i++) { st.Step(1); values.Add(st.Value()); fits &= Fits(); }
					for (int i = 0; i < 80; i++) { st.Step(-1); values.Add(st.Value()); fits &= Fits(); }
					if (values.Count < 2 || values.Any(string.IsNullOrEmpty) || !fits) inRange = false;
					seen.Add(st.Name + " " + values.Count + (fits ? "" : " OUT OF RANGE"));
				}
				Check(VrMenu.SettingsFit, "the settings page has a place for each of its " + VrSettings.All.Count + " settings.");
				Check(inRange && VrSettings.All.Count >= 14, "every setting on the settings page steps both ways and stays in range (" + string.Join(", ", seen) + ").");

				System.IO.File.WriteAllText(vrCfg, "playerSize=0.9\r\nplatformMonitors=true\r\nsomethingElse=42\r\n");
				VrPlatformMonitor.Enabled = false;
				VrSettings.Load();
				bool old = VrPlatformMonitor.Enabled;
				VrPlatformMonitor.Enabled = VrRadio.Enabled = VrPhoto.Enabled = VrSteady.Enabled = true;
				VrRenderer.PlayerScale = 0.85;
				VrSettings.UpdateCheck = false;
				VrComfort.LeftHanded = true;
				VrComfort.Vignette = 2;
				VrRenderer.SetSeatHeight(0.08);
				VrSettings.FastDrawing = 512;
				VrIntercom.Microphone = "Some microphone";
				VrIntercom.Volume = 1.4;
				VrSettings.Save();
				VrIntercom.Microphone = "";
				VrIntercom.Volume = 1.0;
				VrComfort.LeftHanded = false;
				VrComfort.Vignette = 0;
				VrRenderer.SetSeatHeight(0.0);
				VrSettings.FastDrawing = 0;
				VrPlatformMonitor.Enabled = VrRadio.Enabled = VrPhoto.Enabled = VrSteady.Enabled = false;
				VrRenderer.PlayerScale = 1.0;
				VrSettings.UpdateCheck = true;
				VrSettings.Load();
				string text = System.IO.File.ReadAllText(vrCfg);
				Check(VrPlatformMonitor.Enabled && VrRadio.Enabled && VrPhoto.Enabled && VrSteady.Enabled && Math.Abs(VrRenderer.PlayerScale - 0.85) < 1e-6 && !VrSettings.UpdateCheck && text.Contains("somethingElse=42"),
					"saving the settings keeps every one (OPTO cameras, radio, camera and steady desktop picture on, player size, no update check) and a line it doesn't know.");
				Check(!old && !text.Contains("platformMonitors"), "the platformMonitors=true that 1.5.1 wrote with any other setting doesn't turn the OPTO cameras on, and goes" + (old ? " (it does)." : "."));
				Check(VrComfort.LeftHanded && VrComfort.WalkHand == 1 && VrComfort.TurnHand == 0 && VrComfort.Vignette == 2 && Math.Abs(VrComfort.SeatHeight - 0.08) < 1e-6 && VrSettings.FastDrawing == 512,
					"the comfort settings are kept too: right stick walks, strong vignette, seat 8 cm up, faster drawing at 512.");
				Check(VrIntercom.Microphone == "Some microphone" && Math.Abs(VrIntercom.Volume - 1.4) < 1e-6, "so are the PA's microphone and volume.");
				{
					// what one run was started with (/vrmsaa=) isn't written down, and a file that can't be written is said
					bool given = VrSettings.MsaaFromCommandLine;
					string msaa = System.IO.File.ReadAllLines(vrCfg).First(l => l.StartsWith("msaa="));
					VrSettings.MsaaFromCommandLine = true;
					VrRenderer.RequestedMsaa = VrRenderer.RequestedMsaa == 8 ? 2 : 8;
					VrSettings.Save();
					bool kept = System.IO.File.ReadAllLines(vrCfg).Contains(msaa);
					VrSettings.MsaaFromCommandLine = given;
					string before = VrSettings.SaveFailed, during;
					System.IO.File.SetAttributes(vrCfg, System.IO.FileAttributes.ReadOnly);
					try
					{
						VrSettings.Save();
						during = VrSettings.SaveFailed;
					}
					finally
					{
						System.IO.File.SetAttributes(vrCfg, System.IO.FileAttributes.Normal);
					}
					VrSettings.Save();
					Check(kept && before == "" && during.Length > 0 && VrSettings.SaveFailed == "", "a run's own anti-aliasing isn't written down (" + msaa + " kept: " + kept + "), and settings that can't be saved say so (" + during + ").");
				}
				VrIntercom.Volume = 1.0;
				VignetteCheck();
				IntercomChecks();
				{
					// the floor's height, wherever it lies between the steps it's sorted into (the R62a, DESIGN §17.43)
					double off = 0.0;
					for (int mm = 0; mm < 45; mm++)
					{
						double h = 1.09 + 0.001 * mm;
						off = Math.Max(off, Math.Abs(h - VrWalk.FloorOf(new List<(double, double)> { (h - 0.0001, 17.0), (h + 0.0001, 18.0), (h - 0.16, 40.0), (h + 0.45, 8.0), (h + 0.03, 0.5) })));
					}
					Check(off < 0.01, "a car's floor is found at any height, over a bigger underside 16 cm lower (" + (1000.0 * off).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " mm off at most).");
				}
				{
					// a damaged vr.cfg: the arrow at such an "anti-aliasing" ended the game at the start menu (DESIGN §17.44)
					System.IO.File.WriteAllText(vrCfg, "playerSize=NaN\r\nwalkSpeed=Infinity\r\nsnapTurn=1e400\r\nmsaa=99999999999999999999\r\nmirror=1e30\r\nfastDrawing=1e30\r\nfarScenery=1e300\r\nseatHeight=-1e99\r\nvignette=77\r\npaVolume=NaN\r\n");
					string wrong = "";
					try
					{
						VrSettings.Load();
						if (!Fits()) wrong = "out of range";
						foreach (VrSettings.Setting st in VrSettings.All) { st.Step(1); st.Step(-1); }
						if (!Fits()) wrong += " out of range after a step";
					}
					catch (Exception ex)
					{
						wrong = ex.Message;
					}
					Check(wrong == "", "a damaged vr.cfg leaves every setting in its range, and its arrows work" + (wrong == "" ? "." : ": " + wrong));
				}
			}
			finally
			{
				(VrRenderer.PlayerScale, VrRenderer.WalkSpeed, VrRenderer.SnapTurnDegrees, VrRenderer.FarScenery, VrPlatformMonitor.Enabled,
					VrRenderer.ShowStats, VrRenderer.MirrorEvery, VrRenderer.RequestedMsaa, VrRenderer.Graphics, VrSettings.UpdateCheck) = snap;
				VrRenderer.SetSeatHeight(snap2.Item2);
				(VrComfort.LeftHanded, _, VrComfort.Vignette, VrSettings.FastDrawing, VrIntercom.Microphone, VrIntercom.Volume) = snap2;
				(VrRadio.Enabled, VrPhoto.Enabled, VrSteady.Enabled) = offFirst;
				if (keepVr != null) System.IO.File.WriteAllText(vrCfg, keepVr); else System.IO.File.Delete(vrCfg);
				if (keepUpdate != null) System.IO.File.WriteAllText(updateCfg, keepUpdate); else System.IO.File.Delete(updateCfg);
			}
		}

		/// <summary>The comfort vignette (DESIGN §17.41), drawn over a white picture: the middle stays white, the corners go
		/// black, it fades in while a stick moves you and out again after, and never comes in when it's off.</summary>
		private static void VignetteCheck()
		{
			const int size = 64;
			int oldRead = GL.GetInteger(GetPName.ReadFramebufferBinding), oldDraw = GL.GetInteger(GetPName.DrawFramebufferBinding);
			int[] view = new int[4];
			GL.GetInteger(GetPName.Viewport, view);
			float[] oldClear = new float[4];
			GL.GetFloat(GetPName.ColorClearValue, oldClear);
			int fbo = GL.GenFramebuffer(), buffer = GL.GenRenderbuffer();
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
			GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, buffer);
			GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Rgba8, size, size);
			GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, buffer);
			GL.Viewport(0, 0, size, size);
			byte[] middle = new byte[4], corner = new byte[4], after = new byte[4];
			void Shot(byte[] mid, byte[] edge)
			{
				GL.ClearColor(1f, 1f, 1f, 1f);
				GL.Clear(ClearBufferMask.ColorBufferBit);
				VrComfort.Draw(-1.1, 1.1, 1.1, -1.1, 0.0, 0.0, -1.0);
				if (mid != null) GL.ReadPixels(size / 2, size / 2, 1, 1, PixelFormat.Rgba, PixelType.UnsignedByte, mid);
				GL.ReadPixels(1, 1, 1, 1, PixelFormat.Rgba, PixelType.UnsignedByte, edge);
			}
			VrComfort.Vignette = 1;
			VrComfort.Moving = true;
			for (int i = 0; i < 20; i++) VrComfort.Update(1.0 / 72.0);
			double full = VrComfort.Amount;
			Shot(middle, corner);
			VrComfort.Moving = false;
			for (int i = 0; i < 40; i++) VrComfort.Update(1.0 / 72.0);
			double gone = VrComfort.Amount;
			Shot(null, after);
			VrComfort.Vignette = 0;
			VrComfort.Moving = true;
			VrComfort.Update(0.1);
			double off = VrComfort.Amount;
			VrComfort.Moving = false;
			VrComfort.Amount = 0.0;
			GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, oldRead);
			GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, oldDraw);
			GL.DeleteFramebuffer(fbo);
			GL.DeleteRenderbuffer(buffer);
			GL.Viewport(view[0], view[1], view[2], view[3]);
			GL.ClearColor(oldClear[0], oldClear[1], oldClear[2], oldClear[3]);
			Check(full == 1.0 && middle[0] > 250 && corner[0] < 5 && gone == 0.0 && after[0] > 250 && off == 0.0,
				string.Format(CultureInfo.InvariantCulture, "the comfort vignette darkens only the edges, only while a stick moves you (middle {0}, corner {1}, corner after {2}).", middle[0], corner[0], after[0]));
		}

		/// <summary>The pause panel (DESIGN §17.31), clicked as a hand would: it pauses the game; Settings and Done; a
		/// setting changed from it; Back to the start menu needs two clicks and then starts the game again at the menu
		/// (here only noted, not started); Resume un-pauses.</summary>
		private static void PauseChecks()
		{
			string folder = Program.FileSystem.SettingsFolder;
			string vrCfg = System.IO.Path.Combine(folder, "vr.cfg"), updateCfg = System.IO.Path.Combine(folder, "update.cfg");
			string keepVr = System.IO.File.Exists(vrCfg) ? System.IO.File.ReadAllText(vrCfg) : null;
			string keepUpdate = System.IO.File.Exists(updateCfg) ? System.IO.File.ReadAllText(updateCfg) : null;
			double size = VrRenderer.PlayerScale;
			VrMenu.DryRun = true;
			VrMenu.RestartedWith = null;
			try
			{
				VrMenu.PretendStarted();
				bool loadingFirst = VrMenu.LoadingShown;
				VrMenu.Finished();
				Check(loadingFirst && !VrMenu.LoadingShown, "a run started from the start menu leaves no loading page for the pause panel to draw.");
				VrMenu.OpenInGame(null);
				Check(VrMenu.InGameOpen && VrMenu.Shown == VrMenu.Page.Pause && Program.Renderer.CurrentInterface == LibRender2.Screens.InterfaceType.Pause,
					"the menu button's pause panel pauses the game.");
				using (var shot = new System.Drawing.Bitmap(VrMenu.Picture())) SavePanel("pause-panel", shot);
				VrMenu.Centre(VrMenu.Hit.Settings, -1, out double x, out double y);
				VrMenu.Click(x, y);
				bool settingsShown = VrMenu.Shown == VrMenu.Page.Settings;
				VrRenderer.PlayerScale = 0.90;
				VrMenu.Centre(VrMenu.Hit.More, 0, out x, out y);
				VrMenu.Click(x, y);
				bool bigger = Math.Abs(VrRenderer.PlayerScale - 0.95) < 1e-6;
				using (var shot = new System.Drawing.Bitmap(VrMenu.Picture())) SavePanel("settings-panel", shot);
				VrMenu.Centre(VrMenu.Hit.Done, -1, out x, out y);
				VrMenu.Click(x, y);
				Check(settingsShown && bigger && VrMenu.Shown == VrMenu.Page.Pause, "Settings from the pause panel: the player size's > makes it 95%, Done goes back.");
				VrMenu.Centre(VrMenu.Hit.ToMenu, -1, out x, out y);
				VrMenu.Click(x, y);
				bool waited = VrMenu.RestartedWith == null;
				VrMenu.Click(x, y);
				string a = VrMenu.RestartedWith ?? "";
				Check(waited && a.Contains("/vr=1") && a.Contains("/vrmenu=1") && a.Contains("/vrwaitpid=") && !a.Contains("/route") && !a.Contains("/train") && !a.Contains("/vrselftest"),
					"Back to the start menu asks twice, then starts the game again at the menu: " + a);
				Check(a.Contains("/vrsqueeze=0") == !LibRender2.Textures.VrPictures.Wanted, "Pictures that were asked for as they are (/vrsqueeze=0) stay so when the game starts again at the menu.");
				VrMenu.Centre(VrMenu.Hit.Resume, -1, out x, out y);
				VrMenu.Click(x, y);
				Check(!VrMenu.InGameOpen && Program.Renderer.CurrentInterface == LibRender2.Screens.InterfaceType.Normal, "Resume closes the panel and the game goes on.");
				// paused with the keyboard first: the panel's Resume ends that pause too (it left the game standing still)
				Program.Renderer.CurrentInterface = LibRender2.Screens.InterfaceType.Pause;
				VrMenu.OpenInGame(null);
				bool panel = VrMenu.InGameOpen;
				VrMenu.Centre(VrMenu.Hit.Resume, -1, out x, out y);
				VrMenu.Click(x, y);
				Check(panel && !VrMenu.InGameOpen && Program.Renderer.CurrentInterface == LibRender2.Screens.InterfaceType.Normal, "paused from the keyboard, the panel opens too, and its Resume ends the pause (" + Program.Renderer.CurrentInterface + ").");
			}
			finally
			{
				VrMenu.CloseInGame();
				VrMenu.DryRun = false;
				VrRenderer.PlayerScale = size;
				if (keepVr != null) System.IO.File.WriteAllText(vrCfg, keepVr); else System.IO.File.Delete(vrCfg);
				if (keepUpdate != null) System.IO.File.WriteAllText(updateCfg, keepUpdate); else System.IO.File.Delete(updateCfg);
			}
		}

		private static void SavePanel(string name, System.Drawing.Bitmap bitmap)
		{
			string folder = System.IO.Path.Combine(Program.FileSystem.SettingsFolder, "VrSelfTest");
			System.IO.Directory.CreateDirectory(folder);
			bitmap.Save(System.IO.Path.Combine(folder, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
		}

		private static void QuitSoundCheck()
		{
			var keep = Program.CurrentHost.Plugins;
			bool ok = true;
			try
			{
				Program.CurrentHost.Plugins = null;
				ok = !Program.CurrentHost.LoadSound(System.IO.Path.Combine(Program.FileSystem.DataFolder, "VrKit"), out _);
			}
			catch (Exception)
			{
				ok = false;
			}
			finally
			{
				Program.CurrentHost.Plugins = keep;
			}
			Check(ok, "a sound loaded while the plugins are unloaded (the game quitting) fails quietly, no crash.");
		}

		private static void SavePicture(string name, byte[] bgraBottomUp, int w, int h)
		{
			using (var bitmap = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
			{
				var data = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
				for (int y = 0; y < h; y++)
				{
					System.Runtime.InteropServices.Marshal.Copy(bgraBottomUp, (h - 1 - y) * w * 4, data.Scan0 + y * data.Stride, w * 4);
				}
				bitmap.UnlockBits(data);
				string folder = System.IO.Path.Combine(Program.FileSystem.SettingsFolder, "VrSelfTest");
				System.IO.Directory.CreateDirectory(folder);
				bitmap.Save(System.IO.Path.Combine(folder, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
			}
			Log("picture " + name + " saved (" + w + "x" + h + ").");
		}

		private static bool RedAhead(TrainBase train)
		{
			int i = train.CurrentSectionIndex + 1;
			var sections = Program.CurrentRoute.Sections;
			if (i < 0 || i >= sections.Length) return false;
			var s = sections[i];
			return s.CurrentAspect >= 0 && s.CurrentAspect < s.Aspects.Length && s.Aspects[s.CurrentAspect].Speed == 0.0;
		}

		/// <summary>What the signal ahead shows, for a train that won't leave: a red starter isn't the kit's fault.</summary>
		private static string SignalAhead(TrainBase train)
		{
			int i = train.CurrentSectionIndex + 1;
			var sections = Program.CurrentRoute.Sections;
			if (i < 0 || i >= sections.Length) return "no signal ahead";
			var s = sections[i];
			double speed = s.CurrentAspect >= 0 && s.CurrentAspect < s.Aspects.Length ? s.Aspects[s.CurrentAspect].Speed : double.NaN;
			return "signal ahead at " + s.TrackPosition.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " m shows aspect " + s.CurrentAspect +
				(speed == 0.0 ? " (red)" : "") + ", section limit " + (train.CurrentSectionLimit * 3.6).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " km/h";
		}

		private static void TipInCar(VrCabButtons.Button on, Vector3 world)
		{
			var train = TrainManager.PlayerTrain;
			var car = train.Cars[train.DriverCar];
			if (on != null && on.Def.Car >= 0 && on.Def.Car < train.Cars.Length) car = train.Cars[on.Def.Car];
			VrCabButtons.FakeTipCar = car;
			VrCabButtons.FakeTip = VrWalk.ToCar(car, world);
		}

		private static void Log(string message)
		{
			Program.FileSystem.AppendToLogFile("VR self-test: " + message);
			if (message.StartsWith("perf from", StringComparison.Ordinal))
			{
				// also kept apart: a run that restarts the game (conductor mode) starts the log afresh
				try { System.IO.File.AppendAllText(System.IO.Path.Combine(Program.FileSystem.SettingsFolder, "vrperf.txt"), DateTime.Now.ToString("HH:mm:ss") + "  " + message + Environment.NewLine); } catch { }
			}
		}

		private static void Check(bool ok, string what)
		{
			checks++;
			if (!ok) failures++;
			Log((ok ? "ok   " : "FAIL ") + what);
		}

		/// <summary>One frame's part of the test (Frame, in VrSelfTestMore.cs, watches it). True when finished.</summary>
		private static bool Stages(double dt)
		{
			// (the time the last stage took to look and to save its pictures isn't waiting time: it was, and now and then a
			// check came before the button it waits for was out)
			if (fresh) fresh = false;
			else t += dt;
			TrainBase train = TrainManager.PlayerTrain;
			VrRenderer.PlainCabView(Program.Renderer.Camera);
			// /vrquestbudget=1: only the Quest budget run (docs/standalone-study.md §7, S0)
			if (VrQuestBudget.Requested)
			{
				return VrQuestBudget.Frame(dt, Log);
			}
			switch (stage)
			{
				case 0:
					Log("start: " + (train == null ? "no train" : train.Cars.Length + " cars, driver car " + train.DriverCar) + ", camera " + Program.Renderer.Camera.CurrentMode + ".");
					LoadedChecks(train);
					// as in the headset: the scenery is kept all round, behind the cab too (the platform cameras look back
					// along the train, DESIGN §17.28)
					Program.Renderer.LookAllAround = true;
					Program.Renderer.UpdateViewingDistances(Program.CurrentRoute.CurrentBackground.BackgroundImageDistance);
					try
					{
						failures += VrHands.SelfTest(Log);
						if (VrConductor.Requested)
						{
							Log("conductor mode: the AI has the handle, so the handle test is skipped.");
						}
						else
						{
							failures += VrCabHandle.SelfTest(Log);
						}
					}
					catch (Exception ex)
					{
						failures++;
						Log("FAIL handle test threw " + ex);
					}
					{
						// other headsets (DESIGN §17.23): the eyes go to Direct3D-only runtimes through this bridge
						string bridge = OpenBveVr.VrSession.TestDirect3DBridge(Log);
						Check(bridge == null, "the Direct3D 11 bridge (for runtimes without OpenGL) hands over an eye the right way up" + (bridge == null ? "." : ": " + bridge));
					}
					// /vrrole=conductor: only the conductor's tests (the AI drives; the driver's tests are for a normal run)
					// /vrrole=aiconductor: the AI conductor's tests (DESIGN-LOG §17.34; the cab's own are a plain driver run's)
					Next(Short ? 1 : VrAiConductor.Requested ? 170 : VrConductor.Requested ? 60 : 1);
					return false;
				case 1:
					// the train's vr.xml first: a <Tod> kit adds touch zones (step 11); give them a moment to be placed
					if (!kitLoaded)
					{
						kitLoaded = true;
						VrCabKit.Ensure(train);
						t = 0.0;
					}
					if (t < 0.3)
					{
						break;
					}
					if (Short)
					{
						FixChecks(train);
						return Finish();
					}
					if (VrReverser.Wanted && !VrConductor.Requested)
					{
						failures += VrCabHandle.ReverserTest(Log);
						ArrowPictures(train);
						HandlePictures(train); // (VrReverser: the trains with one handle)
					}
					if (!VrConductor.Requested && !VrAiConductor.Requested)
					{
						failures += VrCabHandle.HandsTest(train, Log);
						failures += VrCabHandle.HandTest(Log); // made-up controllers through the headset's own path (DESIGN §17.44)
						RadioChecks(train);
						PhotoChecks(train);
						SteadyChecks(train);
						SignChecks(train);
						KeyLook(train);
						ProgramChecks(train);
						SoundRoute();
					}
					if (VrTod.Configured)
					{
						Log("TOD kit: " + VrTod.Zones + " zones on " + VrTod.Screens + " screens, " + VrTod.Parts + " page parts, from " + VrTod.Source +
						    (VrTod.PluginSwapped ? "; its plugin runs." : "; its plugin is NOT running."));
						Check(VrTod.PluginSwapped, "the TOD's own plugin runs in place of the train's.");
					}
					{
						// the TOD's sounds (the R142's): the selection beep (0) and, where its plugin was brought in, its messages (1-18)
						var sounds = train.Cars[train.DriverCar].Sounds.Plugin;
						bool Has(int i) => sounds.TryGetValue(i, out var s) && s.Buffer != null;
						if (VrTod.PluginSwapped)
						{
							int n = 0;
							for (int i = 1; i <= 18; i++) if (Has(i)) n++;
							Check(n == 18, "the R142's 18 Special Automatic Messages are this train's plugin sounds 1-18 (" + n + " there).");
						}
						if (VrTod.Configured || VrTod.SoundsLoaded > 0)
						{
							Check(Has(0), "the TOD's selection beep is plugin sound 0.");
						}
					}
					if (!PickZone(train))
					{
						Next(20);
						return false;
					}
					VrCabTouch.FakeTip = far;
					VrRouteSystem.Held = true; // (up to stage 10 the test turns the screens itself)
					Next(2);
					break;
				case 2:
					// fingertip away from the screen
					if (t > 0.2)
					{
						pressesBefore = VrCabTouch.Presses;
						VrCabTouch.FakeTip = centre;
						Next(3);
					}
					break;
				case 3:
					// fingertip on the zone
					if (t > 0.3)
					{
						Check(VrCabTouch.Touching(1) && VrCabTouch.Presses == pressesBefore + 1, "fingertip in the zone presses it (presses " + (VrCabTouch.Presses - pressesBefore) + ").");
						VrCabTouch.FakeTip = SideOf(zone);
						Next(4);
					}
					break;
				case 4:
					// slid off past an edge: cancelled, no screen change
					if (t > 0.2)
					{
						Check(!VrCabTouch.Touching(1) && Screen(train) == screenBefore, "sliding off the edge cancels (screen " + Screen(train) + ", was " + screenBefore + ").");
						VrCabTouch.FakeTip = far;
						Next(5);
					}
					break;
				case 5:
					if (t > 0.2)
					{
						VrCabTouch.FakeTip = centre;
						Next(6);
					}
					break;
				case 6:
					if (t > 0.3)
					{
						Check(VrCabTouch.Touching(1), "pressed again.");
						beeped = false;
						Next(7);
					}
					break;
				case 7:
					// pulled back out from the glass, a few millimetres a frame: a tap, the screen changes
					VrCabTouch.FakeTip = centre + (FrontOf(zone) - centre) * Math.Min(1.0, t / 0.25);
					beeped |= Beeping(train);
					if (t > 0.4)
					{
						Check(!VrCabTouch.Touching(1) && Screen(train) == zone.JumpScreenIndex,
							"pulling the finger back out taps: screen " + Screen(train) + " (want " + zone.JumpScreenIndex + ", was " + screenBefore + ").");
						Next(8);
					}
					break;
				case 8:
					beeped |= Beeping(train);
					if (t > 1.5)
					{
						if (train.Cars[train.DriverCar].Sounds.Plugin.TryGetValue(0, out var beep) && beep.Buffer != null)
						{
							Check(beeped, "the tap beeps (the TOD plugin plays its selection beep, sound 0).");
						}
						Log("1.5 s later the screen is " + Screen(train) + " (the TOD plugin may move it on).");
						screenIndex = 0;
						Next(10);
					}
					break;
				case 10:
					// every screen in turn: its zones must be where the fingertip test finds them
					if (!train.Cars[train.DriverCar].CarSections.TryGetValue(CarSectionType.Interior, out CarSection cab) || screenIndex >= cab.Groups.Length)
					{
						if (VrTod.Configured && cab != null)
						{
							// pictures of the fitted TOD: the operating screen, and the route selection screen
							int was = cab.CurrentAdditionalGroup;
							cab.CurrentAdditionalGroup = 0;
							if (VrProgram.Pages) Settled(train, () => VrProgram.Page.Shown != null && VrProgram.Page.Shown[0] == '0');
							View(train, train.DriverCar, VrTod.Middle + VrTod.Facing * 0.35, -1.0 * VrTod.Facing, "tod");
							View(train, train.DriverCar, VrTod.Middle + VrTod.Facing * 0.9 + new Vector3(-0.35, 0.25, 0), VrTod.Middle - (VrTod.Middle + VrTod.Facing * 0.9 + new Vector3(-0.35, 0.25, 0)), "tod-in-cab");
							cab.CurrentAdditionalGroup = was;
						}
						VrRouteSystem.Held = false;
						Next(VrProgram.Signs.Count > 0 && VrTod.Configured || VrRouteSystem.PageNow(train) != null ? 11 : 20);
						break;
					}
					if (t < 0.15)
					{
						if (cab.CurrentAdditionalGroup != screenIndex - 1)
						{
							cab.CurrentAdditionalGroup = screenIndex - 1;
							train.Cars[train.DriverCar].ChangeCarSection(CarSectionType.Interior, false, true);
						}
						break;
					}
					TouchElement[] zones = cab.Groups[screenIndex].TouchElements;
					if (zones != null && zones.Length > 0)
					{
						int hit = 0;
						foreach (TouchElement z in zones)
						{
							if (VrCabTouch.Inside(z, Centre(z), 0) >= 0) hit++;
						}
						Check(hit == zones.Length, "screen " + (screenIndex - 1) + ": " + hit + " of " + zones.Length + " zones hit at their middle.");
					}
					screenIndex++;
					t = 0;
					break;
				case 11:
					if (ProgramStage(train, dt)) Next(20); // a program set by a finger, and the signs that follow (DESIGN §17.54)
					break;
				case 20:
					// Pictures of the one-space view (D17): the cab and the car bodies together, as the headset draws them.
					VrCabTouch.FakeTip = null;
					// (a flat cab's picture and the bodies it leaves out are for the seat; the pictures from elsewhere are as if you stood there)
					if (VrFlatCab.Flat) VrWalk.Seated = shot >= Shots.Length || !Shots[shot].Centre && Shots[shot].Forward == 0.0;
					global::TrainManager.Car.CarBase.VrTrainVisible = !VrFlatCab.HideBodies;
					if (shot >= Shots.Length)
					{
						Program.Renderer.Camera.Alignment = new LibRender2.Cameras.CameraAlignment();
						if (!VrFlatCab.Flat) Around(train, train.DriverCar, VrWalk.AnchorOffset(train, train.DriverCar), "around-seat");
						Outside(train);
						Next(30);
						break;
					}
					Vector3 driver = train.Cars[train.DriverCar].Driver;
					var view = Shots[shot];
					Program.Renderer.Camera.Alignment = new LibRender2.Cameras.CameraAlignment
					{
						Position = VrFlatCab.Flat && VrWalk.Seated ? VrFlatCab.Seat : new Vector3(view.Centre ? -driver.X : 0.0, 0.0, view.Forward),
						Yaw = view.Yaw,
						Pitch = view.Pitch
					};
					shotFrames++;
					// a few frames as well as the time: after a slow frame (the timing below) the next one jumps on
					if (t > 0.4 && shotFrames > 5)
					{
						shotFrames = 0;
						if (shot == 0)
						{
							double still = VrOneBody.StillOn(train, out string worst);
							Log("one body: " + VrOneBody.Summary);
							Check(still < 0.05, string.Format(System.Globalization.CultureInfo.InvariantCulture,
								"the cab and the car body are one: {0:0.000} m² of the body still lies on the cab{1}.", still, worst.Length > 0 ? " (most: " + worst + ")" : ""));
							// DESIGN §17.44: cut along the cab's own edge, not in steps that leave holes (they showed as slivers of daylight in the R142's window rubber)
							Check(VrOneBody.HoleArea < 1e-4, string.Format(System.Globalization.CultureInfo.InvariantCulture,
								"the car body is cut exactly along the cab's edge: {0:0.00} cm² of it is gone where the cab isn't{1}.", VrOneBody.HoleArea * 1e4, VrOneBody.HoleWhere.Length > 0 ? " (most: " + VrOneBody.HoleWhere + ")" : ""));
							// DESIGN §17.24: no second brake handle, no master controller pieces left behind, no operator in your cab
							double copies = VrOneBody.CopiesLeft(train, out string copiesWhat);
							Check(copies < 1e-6, string.Format(System.Globalization.CultureInfo.InvariantCulture,
								"the car body's copies of the moving controls and any operator figure are gone from the cab: {0:0.0000} m² left{1}.", copies, copiesWhat.Length > 0 ? " (" + copiesWhat + ")" : ""));
						}
						if (shot == 1 || shot == 3)
						{
							string where = shot == 1 ? "the driver's seat" : "the first car";
							// as before: every car, nothing left out
							global::TrainManager.Car.CarBase.VrNearCar = -1;
							Program.Renderer.VrNoCull = true;
							Perf(train, where + ", all drawn");
							Program.Renderer.VrNoCull = false;
							VrRenderer.NearCars(true, Program.Renderer.Camera.AbsolutePosition);
							Perf(train, where);
							global::TrainManager.Car.CarBase.VrNearCar = -1;
							for (int c = 0; c < train.Cars.Length; c++) train.Cars[c].UpdateObjects(0.0, true, false);
						}
						byte[] picture = Snapshot(view.Name, view.OneSpace);
						if (view.OneSpace) FastCheck(view.Name, picture);
						if (view.Name == "cab-back")
						{
							Program.Renderer.VrNoCull = true;
							Snapshot("cab-back-nocull", true);
							Program.Renderer.VrNoCull = false;
						}
						shot++;
						t = 0;
					}
					return false;
				case 30:
					// walk maps of the first two cars, as pictures
					global::TrainManager.Car.CarBase.VrTrainVisible = true;
					if (t > 0.3)
					{
						string folder = System.IO.Path.Combine(Program.FileSystem.SettingsFolder, "VrSelfTest");
						System.IO.Directory.CreateDirectory(folder);
						for (int c = 0; c < Math.Min(2, train.Cars.Length); c++)
						{
							if (VrWalk.Truck(train, c)) continue;
							VrWalk.Map map = VrWalk.Wait(train, c);
							Vector3 eye = train.Cars[train.DriverCar].Driver;
							VrWalk.SaveMap(map, System.IO.Path.Combine(folder, "walkmap-car" + c + ".png"), c == train.DriverCar ? eye : (Vector3?)null);
							Log("walk map car " + c + ": " + map.Nx + "x" + map.Nz + " cells, floor " + map.Floor.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) +
							    ", driver's eye " + (c == train.DriverCar ? (map.Free(eye.X, eye.Z) ? "free" : "blocked") : "-") + ".");
						}
						Next(40);
					}
					return false;
				case 40:
					// Walking: stand up, step across to the aisle, walk back through the cab door and two cars.
					global::TrainManager.Car.CarBase.VrTrainVisible = true;
					if (t < 0.2) return false;
					VrWalk.Seated = true;
					VrWalk.Stand(train, Program.Renderer.Camera, Program.Renderer.Camera.AbsolutePosition, 1.0);
					walkLog = 0;
					Check(!VrWalk.Truck(train, train.CameraCar), "standing up, you stand in a car's body (car " + (train.CameraCar + 1) + ").");
					int second = VrWalk.Next(train, train.CameraCar, 1), third = second < 0 ? -1 : VrWalk.Next(train, second, 1);
					walkTo = third >= 0 ? third : second;
					if (VrFlatCab.Flat) FlatStanding(train);
					Next(41);
					return false;
				case 41:
				case 42:
				{
					global::TrainManager.Car.CarBase.VrTrainVisible = true;
					var cam = Program.Renderer.Camera;
					int carNow = train.CameraCar;
					Vector3 head = VrWalk.ToCar(train.Cars[carNow], cam.AbsolutePosition);
					VrWalk.Map map = VrWalk.Wait(train, carNow);
					Vector3 forward = VrWalk.FromCar(train.Cars[carNow], new Vector3(0, 0, 1)) - VrWalk.FromCar(train.Cars[carNow], Vector3.Zero);
					double sx = 0, sy = 0;
					if (stage == 41)
					{
						// to the centre line
						if (Math.Abs(head.X) > 0.05) sx = head.X > 0 ? -1 : 1;
						else if (walkTo < 0) { Skip("walking on into the next car (there is none)"); Next(43); }
						else Next(42);
					}
					else
					{
						sy = -1; // walk backwards along the car (facing the front)
						// back to the aisle only when well off it (round a pole the walker steps aside by itself)
						if (head.X > 0.35) sx = -0.5;
						if (head.X < -0.35) sx = 0.5;
					}
					VrWalk.Update(train, cam, cam.AbsolutePosition); // (reads the next cars' maps, as in the headset)
					VrWalk.Walk(train, cam, cam.AbsolutePosition, forward, sx, sy, 1.5, dt);
					walkLog += dt;
					if (walkLog > 1.0)
					{
						walkLog = 0;
						Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "walking: car {0}, at x {1:0.00} z {2:0.00} ({3}).", carNow, head.X, head.Z,
							map.Free(head.X, head.Z) ? "free" : "blocked"));
					}
					if (stage == 42 && train.CameraCar >= walkTo)
					{
						train.Cars[train.CameraCar].UpdateCamera(); // (the camera goes along to the new car, as in the next frame)
						World.UpdateAbsoluteCamera(0.0);
						double over = VrWalk.ToCar(train.Cars[train.CameraCar], cam.AbsolutePosition).Y - VrWalk.Wait(train, train.CameraCar).Floor;
						Check(Math.Abs(over - VrWalk.StandingEyeHeight) < 0.03, "walked from the cab back into car " + train.CameraCar + " in " + t.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) +
						      " s, the eye still " + over.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " m over the floor.");
						Snapshot("walk-car" + train.CameraCar, true);
						Next(43);
					}
					else if (stage == 42 && t > 40)
					{
						Check(false, "walking back stopped in car " + carNow + " at z " + head.Z.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ".");
						Snapshot("walk-stuck", true);
						Next(43);
					}
					return false;
				}
				case 43:
					VrWalk.Sit(train, Program.Renderer.Camera);
					Check(train.CameraCar == train.DriverCar && (Program.Renderer.Camera.Alignment.Position - VrFlatCab.Seat).Norm() < 1e-9 && Math.Abs(Program.Renderer.Camera.Alignment.Yaw) < 1e-9,
						"sitting down goes back to the driver's seat" + (VrFlatCab.Seat == Vector3.Zero ? "." : string.Format(System.Globalization.CultureInfo.InvariantCulture, " ({0:0.00}, {1:0.00} from the eye point the train names).", VrFlatCab.Seat.X, VrFlatCab.Seat.Y)));
					global::TrainManager.Car.CarBase.VrTrainVisible = false;
					buttonIndex = -1;
					Next(VrDoorPanel.KeyedForDriver ? 44 : 50);
					return false;
				case 44:
				case 45:
				case 46:
				case 47:
				case 48:
				case 49:
					return DriverKeyStage(train, dt);
				case 140:
				case 141:
				case 142:
				case 143:
					return SecondPanelStage(train, dt);
				case 50:
				case 51:
				case 52:
				case 53:
				case 54:
				case 55:
				case 56:
					return ButtonStage(train, dt);
				case 60:
				case 61:
				case 62:
				case 63:
				case 64:
				case 65:
				case 66:
				case 67:
				case 68:
				case 69:
				case 70:
				case 71:
				case 72:
				case 73:
				case 74:
				case 75:
				case 150:
				case 151:
				case 152:
				case 153:
				case 154:
				case 160:
				case 161:
					return ConductorStage(train, dt);
				case 76:
				case 77:
				case 78:
				case 79:
					return CordStage(train, dt);
				case 170:
				case 171:
				case 172:
				case 173:
				case 174:
				case 175:
				case 176:
				case 177:
					return AiConductorStage(train, dt);
				case 80:
				case 81:
				case 82:
				case 83:
				case 84:
				case 85:
				case 86:
				case 87:
					return WindowStage(train, dt);
				case 200:
				case 201:
				case 202:
				case 203:
				case 204:
				case 205:
					return RouteStage(train, dt);
				case 210:
				case 211:
					return DoorsMoveStage(train, dt);
				case 57:
				case 58:
				case 59:
					return PauseStage(train, dt);
				default:
					VrCabTouch.FakeTip = null;
					if (!trainChecked)
					{
						trainChecked = true;
						RemovalCheck();
						WalkMapChecks(train);
						DoorLeafCheck(train);
					}
					if (!doorsMoved && !VrConductor.Requested && Math.Abs(train.CurrentSpeed) < 0.1)
					{
						doorsMoved = true;
						Next(210);
						return false;
					}
					// the route's punch boxes, points and boards (its VR file), when it has any (driver mode)
					if (!routeTested && VrRouteFile.Source != null && VrRouteButtons.Items.Count > 0 && !VrConductor.Requested)
					{
						routeTested = true;
						Next(200);
						return false;
					}
					if (!pausedOnce && !ended && !VrConductor.Requested)
					{
						pausedOnce = true;
						Next(57);
						return false;
					}
					if (!lastDone && !ended)
					{
						lastDone = true; // (once, whatever happens in them)
						if (!VrConductor.Requested) RideChecks(train);
						LastChecks(train);
					}
					ended = true;
					SettingsChecks();
					PauseChecks();
					QuitSoundCheck();
					return Finish();
			}
			// the touch code runs in the VR frame; without a headset, run it here
			VrCabTouch.Update(null, 1.0, true, dt);
			return false;
		}

		private static int shot, shotFrames;
		private static double walkLog;
		private static int walkTo;
		private static int buttonIndex, clicksBefore, headlightsBefore;
		private static SoundManager.SoundSource buzz;
		private static VrCabButtons.Button button;
		private static int frames;

		/// <summary>Where the pictures are taken from: metres forward of the driver's eye (negative = back into the car),
		/// on the car's centre line or at the driver's seat, yaw and pitch in radians.</summary>
		private static readonly (string Name, bool Centre, double Forward, double Yaw, double Pitch, bool OneSpace)[] Shots =
		{
			("cab-forward-desktop", false, 0.0, 0.0, -0.15, false),
			("cab-forward", false, 0.0, 0.0, -0.15, true),
			("cab-back", false, 0.0, Math.PI, 0.0, true),
			("cab-left", false, 0.0, -0.5 * Math.PI, -0.1, true),
			("cab-right", false, 0.0, 0.5 * Math.PI, -0.1, true),
			("car-forward", true, -4.0, 0.0, 0.0, true),
			("car-back", true, -3.0, Math.PI, 0.0, true),
			("car-side", true, -6.0, 0.5 * Math.PI, -0.1, true),
			("car-end", true, -11.0, Math.PI, 0.0, true),
		};

		/// <summary>Times the one-space view drawn as the headset draws it (two eyes, the second reusing the first's face lists),
		/// and the train's per-frame object update, and logs them with the draw calls and faces. Desktop resolution, so the
		/// GPU time is low, but the CPU time and the draw calls are the headset's.</summary>
		internal static void Perf(TrainBase train, string where)
		{
			PerfInner(train, where);
		}

		/// <summary>The last Perf's numbers (both eyes, a frame's average), for the Quest budget run (VrQuestBudget).</summary>
		internal static int LastDrawCalls, LastSolidFaces, LastSeeThroughFaces;
		internal static double LastCpuMs, LastGpuMs;

		private static void PerfInner(TrainBase train, string where)
		{
			NewRenderer r = Program.Renderer;
			int w = r.Screen.Width, h = r.Screen.Height;
			double tu = Math.Tan(0.5 * r.Camera.VerticalViewingAngle), tr = tu * w / h;
			const int Frames = 30;
			long ticks = 0, gpuNs = 0, updateTicks = 0, worldTicks = 0;
			int calls = 0, opaque, alpha, overlayOpaque, overlayAlpha;
			Dictionary<int, int> byOwner = new Dictionary<int, int>();
			int query = OpenTK.Graphics.OpenGL.GL.GenQuery();
			try
			{
				r.VrTanLeft = -tr; r.VrTanRight = tr; r.VrTanUp = tu; r.VrTanDown = -tu;
				r.VrEyeActive = true;
				r.ReversedDepth = true;
				r.VrOneSpace = true;
				OpenTK.Graphics.OpenGL.GL.ClipControl(OpenTK.Graphics.OpenGL.ClipOrigin.LowerLeft, OpenTK.Graphics.OpenGL.ClipDepthMode.ZeroToOne);
				OnCanvas(w, h);
				for (int i = -3; i < Frames; i++)
				{
					long w0 = System.Diagnostics.Stopwatch.GetTimestamp();
					ObjectManager.UpdateAnimatedWorldObjects(1.0 / 72.0, false);
					long u0 = System.Diagnostics.Stopwatch.GetTimestamp();
					for (int c = 0; c < train.Cars.Length; c++) train.Cars[c].UpdateObjects(1.0 / 72.0, false, true);
					long u1 = System.Diagnostics.Stopwatch.GetTimestamp();
					if (i >= 0) worldTicks += u0 - w0;
					OpenTK.Graphics.OpenGL.GL.Finish();
					if (i >= 0) OpenTK.Graphics.OpenGL.GL.BeginQuery(OpenTK.Graphics.OpenGL.QueryTarget.TimeElapsed, query);
					long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
					for (int eye = 0; eye < 2; eye++)
					{
						r.VrReuseFaceLists = eye == 1;
						r.RenderScene(0.0, 0.0);
						if (i >= 0) calls += r.OpaqueDrawCalls + r.AlphaDrawCalls;
					}
					long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
					if (i >= 0)
					{
						OpenTK.Graphics.OpenGL.GL.EndQuery(OpenTK.Graphics.OpenGL.QueryTarget.TimeElapsed);
						OpenTK.Graphics.OpenGL.GL.GetQueryObject(query, OpenTK.Graphics.OpenGL.GetQueryObjectParam.QueryResult, out long ns);
						gpuNs += ns;
						ticks += t1 - t0;
						updateTicks += u1 - u0;
					}
				}
				// whose faces they are: each car's body and cab, the rest is the route
				Dictionary<ObjectState, int> owner = new Dictionary<ObjectState, int>();
				for (int c = 0; c < train.Cars.Length; c++)
				{
					foreach (var section in train.Cars[c].CarSections)
					{
						foreach (var group in section.Value.Groups)
						{
							if (group?.Elements == null) continue;
							foreach (AnimatedObject e in group.Elements)
							{
								if (e?.internalObject != null) owner[e.internalObject] = section.Key == CarSectionType.Interior ? 1000 + c : c;
							}
						}
					}
				}
				byOwner.Clear();
				lock (r.VisibleObjects.LockObject)
				{
					foreach (var list in new[] { r.VisibleObjects.OpaqueFaces, r.VisibleObjects.AlphaFaces, r.VisibleObjects.OverlayOpaqueFaces, r.VisibleObjects.OverlayAlphaFaces })
					{
						foreach (var face in list)
						{
							int who = face.Object != null && owner.TryGetValue(face.Object, out int o) ? o : -1;
							byOwner.TryGetValue(who, out int n);
							byOwner[who] = n + 1;
						}
					}
					opaque = r.VisibleObjects.OpaqueFaces.Count;
					alpha = r.VisibleObjects.AlphaFaces.Count;
					overlayOpaque = r.VisibleObjects.OverlayOpaqueFaces.Count;
					overlayAlpha = r.VisibleObjects.OverlayAlphaFaces.Count;
				}
			}
			finally
			{
				OffCanvas();
				OpenTK.Graphics.OpenGL.GL.ClipControl(OpenTK.Graphics.OpenGL.ClipOrigin.LowerLeft, OpenTK.Graphics.OpenGL.ClipDepthMode.NegativeOneToOne);
				r.VrEyeActive = false;
				r.ReversedDepth = false;
				r.VrOneSpace = false;
				r.VrReuseFaceLists = false;
				r.ResetOpenGlState();
				r.UpdateViewport(LibRender2.Viewports.ViewportChangeMode.NoChange);
				OpenTK.Graphics.OpenGL.GL.DeleteQuery(query);
			}
			double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
			LastDrawCalls = calls / Frames;
			LastCpuMs = ticks * ms / Frames;
			LastGpuMs = gpuNs / 1e6 / Frames;
			LastSolidFaces = opaque;
			LastSeeThroughFaces = alpha;
			Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
				"perf from {0}: {11} cars shown, both eyes {1:0.00} ms CPU, {2:0.00} ms GPU (at {3}x{4}), {5} draw calls; train update {6:0.00} ms, route objects {12:0.00} ms; faces: world {7} solid + {8} see-through, cab pass {9} + {10}.",
				where, ticks * ms / Frames, gpuNs / 1e6 / Frames, w, h, calls / Frames, updateTicks * ms / Frames, opaque, alpha, overlayOpaque, overlayAlpha,
				train.Cars.Count(c => global::TrainManager.Car.CarBase.VrNearCar < 0 || Math.Abs(c.Index - global::TrainManager.Car.CarBase.VrNearCar) <= global::TrainManager.Car.CarBase.VrCarReach), worldTicks * ms / Frames)
				+ (r.VrNoCull ? "" : " Left out as outside the view: " + r.VrCulledFaces + " of " + (r.VrCulledFaces + r.VrKeptFaces) + " faces.")
				+ " By whom: " + string.Join(", ", byOwner.OrderBy(k => k.Key).Select(k => (k.Key < 0 ? "route" : k.Key >= 1000 ? "cab " + (k.Key - 1000) : "car " + k.Key) + " " + k.Value)));
		}

		// What the pictures and the timings are drawn on: a canvas of the test's own, as big as the window, drawn and read the way
		// an eye in the headset is. (It was the window itself, and a window Windows doesn't show, with the screen asleep say,
		// isn't drawn: a run could have nothing but black pictures and pass. DESIGN §17.44.)
		private static int canvas, canvasRead, canvasWidth, canvasHeight;
		/// <summary>Pictures with nothing on them at all.</summary>
		private static readonly List<string> black = new List<string>();

		private static int Target(int samples, int w, int h)
		{
			int fbo = GL.GenFramebuffer(), color = GL.GenRenderbuffer(), depth = GL.GenRenderbuffer();
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
			GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, color);
			GL.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, samples, RenderbufferStorage.Rgba8, w, h);
			GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, color);
			GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, depth);
			GL.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, samples, RenderbufferStorage.Depth32fStencil8, w, h);
			GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, depth);
			GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);
			return fbo;
		}

		/// <summary>From here to OffCanvas the game draws on the canvas.</summary>
		private static void OnCanvas(int w, int h)
		{
			if (canvas == 0 || w != canvasWidth || h != canvasHeight)
			{
				canvas = Target(4, w, h);
				canvasRead = Target(0, w, h);
				canvasWidth = w;
				canvasHeight = h;
			}
			LibRender2.FrameBufferObject.DefaultFramebuffer = canvas;
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, canvas);
		}

		private static void OffCanvas()
		{
			LibRender2.FrameBufferObject.DefaultFramebuffer = 0;
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
		}

		/// <summary>What is on the canvas (BGRA, from the bottom up).</summary>
		private static byte[] ReadCanvas(int w, int h)
		{
			byte[] pixels = new byte[w * h * 4];
			GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, canvas);
			GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, canvasRead);
			GL.BlitFramebuffer(0, 0, w, h, 0, 0, w, h, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
			GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, canvasRead);
			GL.ReadPixels(0, 0, w, h, PixelFormat.Bgra, PixelType.UnsignedByte, pixels);
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
			return pixels;
		}

		/// <summary>Draws one frame the way a VR eye is drawn (or the desktop way) and saves it.</summary>
		internal static byte[] Snapshot(string name, bool oneSpace)
		{
			NewRenderer r = Program.Renderer;
			int w = r.Screen.Width, h = r.Screen.Height;
			double tu = Math.Tan(0.5 * r.Camera.VerticalViewingAngle), tr = tu * w / h;
			try
			{
				if (oneSpace && VrFlatCab.Flat && !AnimatedObject.VrFixedOverlay)
				{
					AnimatedObject.VrFixedOverlay = true; // (off again every frame without a headset)
					Program.TrainManager.UpdateTrainObjects(0.0, true);
				}
				if (oneSpace)
				{
					r.VrTanLeft = -tr; r.VrTanRight = tr; r.VrTanUp = tu; r.VrTanDown = -tu;
					r.VrEyeActive = true;
					r.ReversedDepth = true;
					r.VrOneSpace = true;
					OpenTK.Graphics.OpenGL.GL.ClipControl(OpenTK.Graphics.OpenGL.ClipOrigin.LowerLeft, OpenTK.Graphics.OpenGL.ClipDepthMode.ZeroToOne);
				}
				OnCanvas(w, h);
				r.RenderScene(0.0, 0.0);
				if (VrHands.AnyVisible) VrHands.Draw(r); // a hand shown for a picture (the key in the hand)
			}
			finally
			{
				OffCanvas();
				OpenTK.Graphics.OpenGL.GL.ClipControl(OpenTK.Graphics.OpenGL.ClipOrigin.LowerLeft, OpenTK.Graphics.OpenGL.ClipDepthMode.NegativeOneToOne);
				r.VrEyeActive = false;
				r.ReversedDepth = false;
				r.VrOneSpace = false;
				r.ResetOpenGlState();
				r.UpdateViewport(LibRender2.Viewports.ViewportChangeMode.NoChange);
			}
			byte[] pixels = ReadCanvas(w, h);
			bool nothing = true;
			for (int i = 0; i < pixels.Length && nothing; i += 4) nothing = pixels[i] < 4 && pixels[i + 1] < 4 && pixels[i + 2] < 4;
			if (nothing) black.Add(name);
			using (var bitmap = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
			{
				var data = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
				for (int y = 0; y < h; y++)
				{
					System.Runtime.InteropServices.Marshal.Copy(pixels, (h - 1 - y) * w * 4, data.Scan0 + y * data.Stride, w * 4);
				}
				bitmap.UnlockBits(data);
				string folder = System.IO.Path.Combine(Program.FileSystem.SettingsFolder, "VrSelfTest");
				System.IO.Directory.CreateDirectory(folder);
				string file = System.IO.Path.Combine(folder, name + ".png");
				bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
				Log("picture " + name + " saved (" + w + "x" + h + ", camera at " + Program.Renderer.Camera.AbsolutePosition + " looking " + Program.Renderer.Camera.AbsoluteDirection + ", yaw " + Program.Renderer.Camera.Alignment.Yaw.ToString("0.00") + ", mode " + Program.Renderer.Camera.CurrentMode + " " + Program.Renderer.Camera.CurrentRestriction + ").");
			}
			return pixels;
		}

		/// <summary>Pushes every vr.xml button with a fake fingertip: in through the face past the click, a wiggle round the
		/// click point (no chatter), back out (lets go), then a brush in from the side (doesn't press).</summary>
		private static bool ButtonStage(TrainBase train, double dt)
		{
			VrCabButtons.Update(null, true, dt);
			frames++;
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			switch (stage)
			{
				case 50:
					// next button: first a frame with the finger well away, so the button is placed
					{ VrCabButtons.FakeTipCar = null; VrCabButtons.FakeTip = Program.Renderer.Camera.AbsolutePosition; }
					if (t == 0.0 || t < 0.1) return false;
					buttonIndex++;
					if (buttonIndex == 0)
					{
						Log(VrCabKit.Source == null ? "no vr.xml for this train: buttons not tested." : "vr.xml " + VrCabKit.Source + ": " + VrCabButtons.Buttons.Count + " button(s).");
						// every button where its own cap is: two in one place means one took another's cap (2026-12-14: the
						// R142's left panel used the right panel's caps of the same name, and answered on the other wall)
						int together = 0;
						foreach (VrCabButtons.Button a in VrCabButtons.Buttons)
						{
							foreach (VrCabButtons.Button c in VrCabButtons.Buttons)
							{
								if (ReferenceEquals(a, c) || !a.Placed || !c.Placed || a.Def.Control >= c.Def.Control) continue;
								if ((a.Face - c.Face).Norm() < 0.01)
								{
									together++;
									Log("buttons " + a.Def.Name + " (control " + a.Def.Control + ") and " + c.Def.Name + " (control " + c.Def.Control + ") are in the same place.");
								}
							}
						}
						if (VrCabKit.Source != null) Check(VrCabButtons.Buttons.Exists(x => x.Def.Car < 0 && x.Def.Talk == VrIntercom.Line.PA), "the cab has a PA button.");
						Check(together == 0, "every button has a place of its own (" + together + " pair(s) together).");
						// the door buttons' checks start from shut doors: a route can start with them open at its first station
						if (DoorsOpen(train, 0) || DoorsOpen(train, 1))
						{
							Log("doors open at the start (" + (DoorsOpen(train, 0) ? "left" : "") + (DoorsOpen(train, 0) && DoorsOpen(train, 1) ? " and " : "") + (DoorsOpen(train, 1) ? "right" : "") + "): shut first, the train's own way.");
							train.CloseDoors(true, true);
						}
					}
					while (buttonIndex < VrCabButtons.Buttons.Count && VrCabButtons.Buttons[buttonIndex].Def.Car >= 0)
					{
						buttonIndex++; // the conductor's panel: tested in conductor mode
					}
					if (buttonIndex >= VrCabButtons.Buttons.Count)
					{
						VrCabButtons.FakeTip = null; VrCabButtons.FakeTipCar = null;
						if (VrCabButtons.Buttons.Count > 0) ConsolePicture(train);
						if (VrCabButtons.Buttons.Exists(x => x.Def.Lifted && x.Def.Door == VrDoorPanel.Action.None && x.Def.Car < 0)) PanelPicture(train, "panel");
						Next(VrCord.Cords.Count > 0 ? 76 : 80);
						return false;
					}
					button = VrCabButtons.Buttons[buttonIndex];
					if (button.Def.Keyed && VrKey.LockIndex != button.Def.Lock && VrKey.InUse) VrKey.TestPut(button.Def.Lock); // its own panel's keyhole, at ON
					if (!button.Placed)
					{
						Check(false, "button " + button.Def.Name + ": its cab part " + button.Def.Object + " wasn't found.");
						Next(50);
						return false;
					}
					clicksBefore = button.Clicks;
					buzz = null;
					headlightsBefore = train.SafetySystems.Headlights?.CurrentState ?? -1;
					TipInCar(button, button.Face - button.Push * 0.03);
					Next(51);
					return false;
				case 51:
				{
					// in, half a millimetre a frame, to 4 mm past the bottom
					double a = -0.03 + frames * 0.0005;
					a = Math.Min(a, button.Def.Travel + 0.004);
					TipInCar(button, button.Face + button.Push * a);
					if (VrCabButtons.CabBuzzer(button.Def) && VrConductor.CabSound != null && Sounds.Heard(VrConductor.CabSound)) buzz = VrConductor.CabSound; // (some are over before the finger is at the bottom)
					if (a >= button.Def.Travel + 0.004 && frames > (button.Def.Travel + 0.034) / 0.0005 + 20)
					{
						Check(button.Clicks == clicksBefore + 1, "button " + button.Def.Name + ": pushed in, clicked " + (button.Clicks - clicksBefore) + " time(s).");
						Check(Math.Abs(OpenBveApi.FunctionScripting.VrVariables.Control[button.Def.Control] - 1.0) < 1e-6, "button " + button.Def.Name + ": vrcontrol[" + button.Def.Control + "] = " + OpenBveApi.FunctionScripting.VrVariables.Control[button.Def.Control].ToString("0.00", inv) + " at the bottom.");
						double stop = VrCabButtons.HandStop[1].Norm();
						Check(Math.Abs(stop - 0.004) < 0.0005, "button " + button.Def.Name + ": hand held back " + (stop * 1000).ToString("0.0", inv) + " mm at the bottom (finger 4 mm past it).");
						if (button.Def.Command == OpenBveApi.Interface.Translations.Command.HornPrimary)
						{
							Check(HornSounding(train) && HornHeard(train), "button " + button.Def.Name + ": the horn sounds while it's held in.");
						}
						if (VrCabButtons.CabBuzzer(button.Def))
						{
							// its OpenBVE command is the second horn: silent on most of these trains, "stand clear" or a horn on others
							var horns = train.Cars[train.DriverCar].Horns;
							bool second = horns.Length > 1 && horns[1] != null && Sounds.Heard(horns[1].Source);
							Check(buzz != null && !second, "button " + button.Def.Name + ": the train's buzzer is heard, " + (second ? "and its second horn too." : "not its second horn."));
						}
						if (button.Def.Command == OpenBveApi.Interface.Translations.Command.Headlights)
						{
							int now = train.SafetySystems.Headlights?.CurrentState ?? -1;
							Check(now != headlightsBefore, "button " + button.Def.Name + ": headlights went from " + headlightsBefore + " to " + now + ".");
						}
						DoorPushed(train);
						clicksBefore = button.Clicks;
						Next(52);
					}
					return false;
				}
				case 52:
				{
					// wiggle round the click point: 60% +/- 25% of the travel... but above the re-arm point
					double depth = 0.55 + 0.1 * Math.Sin(t * 40.0);
					TipInCar(button, button.Face + button.Push * (depth * button.Def.Travel));
					if (t > 0.6)
					{
						Check(button.Clicks == clicksBefore, "button " + button.Def.Name + ": a shaky finger round the click point doesn't click again.");
						if (button.Def.Talk != VrIntercom.Line.None) Talking(train, button);
						Next(53);
					}
					return false;
				}
				case 53:
					TipInCar(button, button.Face - button.Push * 0.03);
					if (t > 0.6)
					{
						Check(button.Holder < 0 && !button.CommandDown, "button " + button.Def.Name + ": finger out, let go.");
						if (button.Def.Talk != VrIntercom.Line.None) Silent(button);
						Check(button.Depth < 0.02 || button.Latched, "button " + button.Def.Name + ": sprang back out (depth " + button.Depth.ToString("0.00", inv) + ").");
						if (button.Def.Command == OpenBveApi.Interface.Translations.Command.HornPrimary)
						{
							Check(!HornSounding(train) && !HornBlares(train), "button " + button.Def.Name + ": the horn stops when it's let go.");
						}
						if (buzz != null) Check(!Sounds.Heard(buzz), "button " + button.Def.Name + ": the buzzer stops when it's let go.");
						clicksBefore = button.Clicks;
						Next(54);
					}
					return false;
				case 54:
				{
					// brush in from the side, halfway down the travel
					Vector3 side = Vector3.Normalize(Vector3.Cross(button.Push, Math.Abs(button.Push.Y) < 0.9 ? Vector3.Down : Vector3.Right));
					double r = Math.Max(0.0, button.Radius + 0.03 - frames * 0.0005);
					TipInCar(button, button.Face + button.Push * (0.5 * button.Def.Travel) + side * r);
					if (r <= 0.0)
					{
						Check(button.Clicks == clicksBefore && button.Holder < 0, "button " + button.Def.Name + ": a finger coming in from the side doesn't press it.");
						if (button.Def.Command == OpenBveApi.Interface.Translations.Command.Headlights)
						{
							Next(55); // press it again, to leave the lights as they were
						}
						else if (button.Def.Door == VrDoorPanel.Action.CloseLeft || button.Def.Door == VrDoorPanel.Action.CloseRight)
						{
							Next(56); // see the doors shut
						}
						else
						{
							Next(50);
						}
					}
					return false;
				}
				case 56:
				{
					// after a CLOSE: the warning runs out, the doors are told to shut, then they do and the zone lamp goes out
					TipInCar(button, button.Face - button.Push * 0.03);
					int side = button.Def.Door == VrDoorPanel.Action.CloseLeft ? 0 : 1;
					double lamp = LampState(side == 0 ? "doorsleft" : "doorsright", false, button.Def.Lock);
					// (-1: the kit has no ZONE LIGHT, as the R32's panel hasn't)
					if (!VrDoorPanel.Closing(side) && !DoorsOpen(train, side) && lamp <= 0.0 || t > 15.0)
					{
						Check(!VrDoorPanel.Closing(side) && !DoorsOpen(train, side), "doors: " + (side == 0 ? "left" : "right") + " side shut after the warning (" + VrDoorPanel.Closes + " close(s) so far).");
						if (lamp >= 0.0) Check(lamp == 0.0, "doors: " + (side == 0 ? "left" : "right") + " ZONE LIGHT out once they're shut (" + lamp.ToString("0", inv) + ", " + t.ToString("0.0", inv) + " s after).");
						Next(50);
					}
					return false;
				}
				case 55:
				{
					double a = Math.Min(-0.03 + frames * 0.001, button.Def.Travel);
					TipInCar(button, a < button.Def.Travel - 1e-9 || t < 0.9 ? button.Face + button.Push * a : button.Face - button.Push * 0.03);
					// the finger moves 1 mm a frame: on a slow window (the screen asleep) it needs more than 1.3 s to get to the
					// bottom and back out, so wait for the frames too (DESIGN §17.40)
					if (t > 1.3 && frames * 0.001 - 0.03 > button.Def.Travel + 0.005)
					{
						Check((train.SafetySystems.Headlights?.CurrentState ?? -1) == headlightsBefore, "button " + button.Def.Name + ": pushed again, headlights back to " + headlightsBefore + ".");
						Next(50);
					}
					return false;
				}
			}
			return false;
		}

		/// <summary>At the bottom of a door panel button's push: did the doors do as told, and the lamps follow?</summary>
		private static void DoorPushed(TrainBase train)
		{
			VrDoorPanel.Action d = button.Def.Door;
			if (d == VrDoorPanel.Action.None || d == VrDoorPanel.Action.PartialLeft || d == VrDoorPanel.Action.PartialRight)
			{
				return; // partial close: tested in conductor mode (stage 150)
			}
			int side = d == VrDoorPanel.Action.OpenLeft || d == VrDoorPanel.Action.CloseLeft ? 0 : 1;
			string name = side == 0 ? "left" : "right";
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			if (d == VrDoorPanel.Action.OpenLeft || d == VrDoorPanel.Action.OpenRight)
			{
				Check(LampState("doorenable", false, button.Def.Lock) == 1.0, "doors: DOOR ENABLE lit at a standstill (speed " + (train.CurrentSpeed * 3.6).ToString("0.0", inv) + " km/h, interlock " + train.SafetySystems.DoorInterlockState + ").");
				Check(DoorsOpen(train, side), "doors: " + name + " OPEN opens the " + name + " doors (" + VrDoorPanel.Opens + " open(s), " + VrDoorPanel.Refused + " refused).");
				if (LampState(side == 0 ? "doorsleft" : "doorsright", false, button.Def.Lock) >= 0.0) Check(LampState(side == 0 ? "doorsleft" : "doorsright", false, button.Def.Lock) == 1.0, "doors: " + name + " ZONE LIGHT lit while they're open.");
				Check(!DoorsOpen(train, 1 - side), "doors: the " + (side == 0 ? "right" : "left") + " side stayed shut.");
			}
			else
			{
				if (VrDoorPanel.Warns)
				{
					Check(VrDoorPanel.Closing(side), "doors: " + name + " CLOSE starts the warning before they shut (warning sound " + (VrDoorPanel.WarningPlaying ? "playing" : "not playing") + ").");
					Check(DoorsOpen(train, side), "doors: " + name + " doors still open during the warning.");
				}
				else Check(!VrDoorPanel.Closing(side), "doors: " + name + " CLOSE shuts them straight away (this train has no chime).");
				if (side == 0)
				{
					DoorPanelPicture(train);
				}
			}
		}

		/// <summary>A lamp's state, or -1 if there's none. panel: the one with the key in it (the other's lamps are dark).</summary>
		private static double LampState(string light, bool conductor = false, int panel = -1)
		{
			foreach (VrCabKit.LampDef l in VrCabKit.Lamps)
			{
				if (l.Light == light && (l.Car >= 0) == conductor && (panel < 0 || l.Lock < 0 || l.Lock == panel)) return OpenBveApi.FunctionScripting.VrVariables.State[l.Control];
			}
			return -1.0;
		}

		// ---- conductor mode (step 10b) ----

		private static int pushPhase, openSide, buzzPresses;
		/// <summary>Conductor mode: the panel whose keyhole the key goes in (the one on the open doors' wall).</summary>
		private static int keyPanel;
		private static double pushT, pushWait;
		private static VrKey.FakeHand hand;
		private static int stageStep;

		/// <summary>A conductor's button: the one on the panel the key goes in, if that panel has one.</summary>
		private static VrCabButtons.Button Twin(Func<VrCabKit.ButtonDef, bool> which) =>
			VrCabButtons.Buttons.Find(b => b.Def.Car >= 0 && b.Def.Lock == keyPanel && which(b.Def)) ?? VrCabButtons.Buttons.Find(b => b.Def.Car >= 0 && which(b.Def));

		/// <summary>Pushes a button with the fake fingertip: in past its bottom, held (`hold` seconds from the start of the
		/// push), out. True when done.</summary>
		private static bool Push(VrCabButtons.Button b, double dt, double hold = 0.3)
		{
			pushT += dt;
			double a;
			switch (pushPhase)
			{
				case 0:
					a = -0.02;
					if (pushT > 0.08) { pushPhase = 1; pushT = 0; }
					break;
				case 1:
					a = Math.Min(-0.02 + pushT * 0.15, b.Def.Travel + 0.002);
					if (a >= b.Def.Travel + 0.002 && pushT > hold) { pushPhase = 2; pushT = 0; }
					break;
				default:
					a = -0.02;
					if (pushT > 0.15)
					{
						pushPhase = 0;
						pushT = 0;
						TipInCar(b, b.Face + b.Push * a);
						return true;
					}
					break;
			}
			TipInCar(b, b.Face + b.Push * a);
			return false;
		}

		private static int tapsBefore;

		/// <summary>A fake right hand whose thumb and finger pinch at `at`, a key held there pointing along `forward`, its bow's
		/// flat across `side` (the grip pose comes from the hand model's pinch, VrHands.GripForKeyPinch).</summary>
		private static void HandAt(Vector3 at, Vector3 forward, Vector3 side, double grip)
		{
			VrHands.GripForKeyPinch(1, at, side, forward, 1.0, out Vector3 p, out Vector3 gx, out Vector3 gy, out Vector3 gz);
			// held in the car the eye is in, so it rides with the train as a real hand does
			var train = TrainManager.PlayerTrain;
			var car = train.Cars[Math.Max(0, Math.Min(train.Cars.Length - 1, train.CameraCar))];
			Vector3 lp = VrWalk.ToCar(car, p);
			hand = new VrKey.FakeHand { Position = lp, X = VrWalk.ToCar(car, p + gx) - lp, Y = VrWalk.ToCar(car, p + gy) - lp, Z = VrWalk.ToCar(car, p + gz) - lp, Grip = grip, Car = car };
			VrKey.Fake = hand;
		}

		/// <summary>The hand holding the key square to the keyhole, turned by `angle` (radians), the tip `out` metres short of
		/// the mouth.</summary>
		private static void HandOnLock(Vector3 hole, Vector3 inward, Vector3 up, double angle, double outBy, double grip)
		{
			Vector3 y0 = Vector3.Cross(inward, up);
			Vector3 side = y0 * Math.Cos(angle) - up * Math.Sin(angle);
			Vector3 kx = up * Math.Cos(angle) + y0 * Math.Sin(angle), ky = Vector3.Cross(inward, kx);
			Vector3 tip = hole - inward * outBy;
			Vector3 hold = tip + kx * VrKey.HoldPoint.X + ky * VrKey.HoldPoint.Y + inward * VrKey.HoldPoint.Z;
			HandAt(hold, inward, ky, grip);
		}

		/// <summary>A picture of the keyhole from close by: `back` metres out from it and `aside` to the side, looking at it.</summary>
		private static void CloseUp(TrainBase train, string name, Vector3 hole, Vector3 inward, double back, double aside, int carIndex = -1)
		{
			if (carIndex < 0) carIndex = VrConductor.Car;
			var cam = Program.Renderer.Camera;
			LibRender2.Cameras.CameraAlignment was = cam.Alignment;
			global::TrainManager.Car.CarBase car = train.Cars[carIndex];
			Vector3 h = VrWalk.ToCar(car, hole), d = VrWalk.ToCar(car, hole + inward) - h;
			Vector3 sideways = Vector3.Normalize(new Vector3(d.Z, 0, -d.X));
			Vector3 eye = h - d * back + sideways * aside + new Vector3(0, 0.04, 0);
			Vector3 look = h - eye;
			double yaw = Math.Atan2(look.X, look.Z), pitch = Math.Atan2(look.Y, Math.Sqrt(look.X * look.X + look.Z * look.Z));
			cam.Alignment = new LibRender2.Cameras.CameraAlignment(eye - VrWalk.AnchorOffset(train, carIndex), yaw, pitch, 0.0, 0.0, cam.Alignment.Zoom);
			World.UpdateAbsoluteCamera(0.0);
			// as VrConductor does at the post: put right the camera anchor's few centimetres
			Vector3 landed = VrWalk.ToCar(car, cam.AbsolutePosition);
			cam.Alignment.Position.X += eye.X - landed.X;
			cam.Alignment.Position.Z += eye.Z - landed.Z;
			World.UpdateAbsoluteCamera(0.0);
			double off = Math.Acos(Math.Max(-1.0, Math.Min(1.0, Vector3.Dot(Vector3.Normalize(cam.AbsoluteDirection), Vector3.Normalize(hole - cam.AbsolutePosition)))));
			Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}: the keyhole is {1:0.0} degrees off the middle of the picture.", name, off * 180 / Math.PI));
			global::TrainManager.Car.CarBase.VrTrainVisible = true; // (the R62a's left panel hangs on the car body's wall, not the cab's)
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			VrCabButtons.Update(null, true, 0.0);
			VrKey.Update(null, null, cam.AbsolutePosition, cam.AbsoluteSide, -cam.AbsoluteDirection, cam.AbsoluteUp, 1.0);
			Snapshot(name, true);
			cam.Alignment = was;
			World.UpdateAbsoluteCamera(0.0);
		}

		/// <summary>The driver's door key (§17.17): the panel is dead without it; off the belt, into the keyhole, a quarter turn,
		/// and it works (the button stage then pushes its buttons).</summary>
		private static bool DriverKeyStage(TrainBase train, double dt)
		{
			var cam = Program.Renderer.Camera;
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			VrKey.Update(null, null, cam.AbsolutePosition, cam.AbsoluteSide, -cam.AbsoluteDirection, cam.AbsoluteUp, 1.0);
			VrCabButtons.Update(null, true, dt);
			if (VrCabButtons.FakeTip == null) { VrCabButtons.FakeTipCar = null; VrCabButtons.FakeTip = cam.AbsolutePosition; }
			bool lockFound = VrDoorPanel.Keyhole(train, 0, out Vector3 hole, out Vector3 inward, out Vector3 up);
			frames++;
			switch (stage)
			{
				case 44:
				{
					if (frames == 1)
					{
						if (DoorsOpen(train, 0) || DoorsOpen(train, 1)) train.CloseDoors(true, true);
						int keyed = VrCabButtons.Buttons.FindAll(b => b.Def.Car < 0 && b.Def.Keyed).Count;
						Check(keyed > 0 && lockFound, "the door panel has a keyhole" + (lockFound ? string.Format(inv, " ({0:0.00} m from the eye)", (hole - cam.AbsolutePosition).Norm()) : " (not found)") + " and " + keyed + " button(s) that need the key.");
						Check(VrKey.At == VrKey.Where.Belt && !VrKey.On, "the door key starts on the belt, the panel off.");
						if (!lockFound) { Next(50); return false; }
					}
					if (t < 0.6) return false; // the doors shut
					button = VrCabButtons.Buttons.Find(b => b.Def.Car < 0 && b.Def.Door == VrDoorPanel.Action.OpenLeft);
					if (button == null || !button.Placed) { Check(false, "no left OPEN button."); Next(50); return false; }
					if (Push(button, dt))
					{
						Check(!DoorsOpen(train, 0), "without the key, the driver's left OPEN does nothing (doors " + (DoorsOpen(train, 0) ? "open" : "shut") + ").");
						tapsBefore = VrGrip.Taps;
						Next(45);
					}
					return false;
				}
				case 45:
					// take the key off the belt
					{ VrCabButtons.FakeTipCar = null; VrCabButtons.FakeTip = cam.AbsolutePosition; }
					HandAt(VrKey.HoldAt, cam.AbsoluteDirection, cam.AbsoluteSide, t < 0.1 ? 0.0 : 1.0);
					if (t > 0.3)
					{
						Check(VrGrip.Taps == tapsBefore + 1, "an open hand feels one light tap when it comes to the door key on the belt (" + (VrGrip.Taps - tapsBefore) + ").");
						Check(VrKey.At == VrKey.Where.Hand && VrKey.Holder == 1, "gripping at the hip takes the door key (" + VrKey.At + ").");
						Next(46);
					}
					return false;
				case 46:
					// to the keyhole, square, from 10 cm out
					HandOnLock(hole, inward, up, 0.0, Math.Max(0.0, 0.10 - t * 0.1), 1.0);
					if (VrKey.At == VrKey.Where.Lock || t > 1.5)
					{
						Check(VrKey.At == VrKey.Where.Lock, "the key slides into the door panel's keyhole (" + VrKey.At + ", tip " + ((VrKey.Position - hole).Norm() * 1000).ToString("0", inv) + " mm from the mouth).");
						Next(47);
					}
					return false;
				case 47:
				{
					// anticlockwise, a step and a bit: it snaps to CREW (a fifth of the way in the first 20 frames, however slow they are)
					if (frames <= 20) t = 0.01 * frames;
					double turned = -VrKey.OnTurn * Math.Min(1.0, t) * 100.0 / 90.0;
					HandOnLock(hole, inward, up, turned, 0.0, 1.0);
					if (frames == 1)
					{
						// ON is clockwise looking in: the game's camera puts "right" for a view along d at (d.Z, 0, -d.X)
						Vector3 y0 = Vector3.Cross(inward, up), atOn = up * Math.Cos(VrKey.OnTurn) + y0 * Math.Sin(VrKey.OnTurn);
						Vector3 right = Vector3.Normalize(new Vector3(inward.Z, 0.0, -inward.X));
						Check(Vector3.Dot(atOn, right) > 0.5, "ON is a step clockwise, looking into the keyhole (the key's top goes to the right).");
					}
					if (frames == 20)
					{
						Check(VrKey.Setting == VrKey.Switch.Off && Math.Abs(VrKey.Turn) < 0.11, string.Format(inv, "a little turn (wrist {0:0} degrees) stays at OFF, the key giving {1:0} degrees.", turned * 180 / Math.PI, VrKey.Turn * 180 / Math.PI));
					}
					if (t > 1.3)
					{
						Check(VrKey.Setting == VrKey.Switch.Crew && Math.Abs(VrKey.Turn + VrKey.OnTurn) < 0.11 && VrKey.On, string.Format(inv, "turned anticlockwise past halfway, it snaps to CREW ({0:0} degrees) and the panel is on.", VrKey.Turn * 180 / Math.PI));
						// the hand on the key in the lock, drawn as the headset would
						if (VrHands.ShowHeldForPicture(1))
						{
							PanelPicture(train, "key-in-hand");
							CloseUp(train, "key-in-hand-close", hole, inward, 0.22, 0.10, train.DriverCar);
							CloseUp(train, "key-in-hand-side", hole, inward, 0.06, 0.22, train.DriverCar);
							VrHands.HideForPicture(1);
						}
						else Check(false, "the hand on the key in the lock has no pose to draw.");
						// an OPEN on the panel the key is in (on the R32 that's the right wall's, which has no left OPEN)
						button = VrCabButtons.Buttons.Find(b => b.Def.Car < 0 && b.Def.Door == VrDoorPanel.Action.OpenLeft && Math.Max(0, b.Def.Lock) == Math.Max(0, VrKey.LockIndex))
						         ?? VrCabButtons.Buttons.Find(b => b.Def.Car < 0 && b.Def.Door == VrDoorPanel.Action.OpenRight && Math.Max(0, b.Def.Lock) == Math.Max(0, VrKey.LockIndex));
						Next(49);
					}
					return false;
				}
				case 49:
				{
					// at CREW, OPEN opens only the cab car's doors; then shut them, and turn on round to ON (through OFF)
					if (stageStep == 0)
					{
						HandOnLock(hole, inward, up, -VrKey.OnTurn, 0.0, 0.0); // let go: it stays at CREW
						if (Push(button, dt))
						{
							int open = 0, crewSide = button.Def.Door == VrDoorPanel.Action.OpenRight ? 1 : 0;
							for (int i = 0; i < train.Cars.Length; i++) if (VrDoorPanel.CarDoorOpen(train, i, crewSide)) open++;
							Check(VrDoorPanel.CarDoorOpen(train, train.DriverCar, crewSide) && open == 1, "at CREW, the " + (crewSide == 0 ? "left" : "right") + " OPEN opens only the cab car's " + (crewSide == 0 ? "left" : "right") + " doors (" + open + " car(s) open).");
							Check(VrKey.Setting == VrKey.Switch.Crew && VrKey.Holder < 0, "let go, the key stays at CREW.");
							train.CloseDoors(true, true);
							stageStep = 1;
							t = 0.0;
						}
						return false;
					}
					if (t < 1.5) return false; // the doors shut
					double from = -VrKey.OnTurn, to = VrKey.OnTurn;
					double turned = from + (to - from) * Math.Min(1.0, (t - 1.5) / 1.5) * 1.05;
					HandOnLock(hole, inward, up, turned, 0.0, 1.0);
					if (t > 3.3)
					{
						Check(VrKey.Setting == VrKey.Switch.On && Math.Abs(VrKey.Turn - VrKey.OnTurn) < 0.11 && VrKey.Switches >= 3,
							string.Format(inv, "turned clockwise round through OFF, it snaps to ON ({0:0} degrees; {1} clicks so far).", VrKey.Turn * 180 / Math.PI, VrKey.Switches));
						KeySwitchChecks();
						MonitorChecks(train);
						stageStep = 0;
						Next(48);
					}
					return false;
				}
				default: // 48
					HandOnLock(hole, inward, up, VrKey.OnTurn, 0.0, 0.0);
					// (a slow frame before this, as the monitor pictures make, can take t past 0.3 before the hand has let go)
					if (t < 0.3 || (VrKey.Holder >= 0 && t < 2.0)) return false;
					Check(VrKey.At == VrKey.Where.Lock && VrKey.Holder < 0 && VrKey.On, "let go, the key stays in, turned, the door panel on.");
					VrKey.Fake = null;
					PanelPicture(train, "doorpanel-key");
					buttonIndex = -1;
					Next(VrDoorPanel.Locks.Count > 1 ? 140 : 50);
					return false;
			}
		}

		/// <summary>The second door panel (the other wall, §17.19): the key turned back to OFF and pulled out of the first
		/// panel, carried over, into this one's keyhole, turned ON; this panel's left OPEN opens the left doors and the first
		/// panel is off.</summary>
		private static bool SecondPanelStage(TrainBase train, double dt)
		{
			var cam = Program.Renderer.Camera;
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			VrKey.Update(null, null, cam.AbsolutePosition, cam.AbsoluteSide, -cam.AbsoluteDirection, cam.AbsoluteUp, 1.0);
			VrCabButtons.Update(null, true, dt);
			if (VrCabButtons.FakeTip == null) { VrCabButtons.FakeTipCar = null; VrCabButtons.FakeTip = cam.AbsolutePosition; }
			VrDoorPanel.Keyhole(train, 0, out Vector3 hole0, out Vector3 inward0, out Vector3 up0);
			bool found = VrDoorPanel.Keyhole(train, 1, out Vector3 hole1, out Vector3 inward1, out Vector3 up1);
			frames++;
			switch (stage)
			{
				case 140:
				{
					if (frames == 1)
					{
						int keyed = VrCabButtons.Buttons.FindAll(b => b.Def.Car < 0 && b.Def.Keyed && b.Def.Lock == 1).Count;
						Check(found && keyed > 0, string.Format(inv, "a second door panel, {0}: its keyhole {1} and {2} button(s) on it that need the key.",
							VrDoorPanel.Locks[1].Name, found ? string.Format(inv, "{0:0.00} m from the first", (hole1 - hole0).Norm()) : "not found", keyed));
						if (!found) { VrKey.Fake = null; Next(50); return false; }
					}
					// back to OFF, then out
					double angle = VrKey.OnTurn * (1.0 - Math.Min(1.0, Math.Max(0.0, t - 0.2) / 0.8));
					double outBy = t > 1.2 ? (t - 1.2) * 0.12 : 0.0;
					HandOnLock(hole0, inward0, up0, angle, outBy, 1.0);
					if (t > 1.9)
					{
						Check(VrKey.At == VrKey.Where.Hand && VrKey.LockIndex < 0, "turned back to OFF, the key comes out of the first panel (" + VrKey.At + ").");
						Next(141);
					}
					return false;
				}
				case 141:
				{
					// carried over to the other wall, and in
					double outBy = Math.Max(0.0, 0.06 - t * 0.06);
					HandOnLock(hole1, inward1, up1, 0.0, outBy, 1.0);
					if (VrKey.At == VrKey.Where.Lock || t > 2.0)
					{
						Check(VrKey.At == VrKey.Where.Lock && VrKey.LockIndex == 1, "the key goes into the second panel's keyhole (" + VrKey.At + ", keyhole " + VrKey.LockIndex + ").");
						Next(142);
					}
					return false;
				}
				case 142:
				{
					HandOnLock(hole1, inward1, up1, VrKey.OnTurn * Math.Min(1.0, t) * 100.0 / 90.0, 0.0, 1.0);
					if (t > 1.3)
					{
						Check(VrKey.OnAt(1) && !VrKey.OnAt(0), "turned ON there: the second panel is on, the first off.");
						button = VrCabButtons.Buttons.Find(b => b.Def.Car < 0 && b.Def.Lock == 1 && b.Def.Keyed && b.Def.Door == VrDoorPanel.Action.OpenLeft);
						if (button == null) { Check(false, "the second panel has no left OPEN."); VrKey.Fake = null; Next(50); return false; }
						Next(143);
					}
					return false;
				}
				default: // 143
				{
					HandOnLock(hole1, inward1, up1, VrKey.OnTurn, 0.0, 0.0); // let go
					if (VrHands.ShowHeldForPicture(1)) VrHands.HideForPicture(1);
					if (Push(button, dt))
					{
						Check(DoorsOpen(train, 0), "the second panel's left OPEN opens the left doors (" + (DoorsOpen(train, 0) ? "open" : "shut") + ").");
						VrKey.Fake = null;
						CloseUp(train, "doorpanel2-close", hole1, inward1, 0.30, 0.0, train.DriverCar);
						CloseUp(train, "doorpanel2-wide", hole1, inward1, 0.85, -0.25, train.DriverCar);
						train.CloseDoors(true, true);
						VrKey.TestPut(0); // back in the first panel, at ON, for the button checks
						buttonIndex = -1;
						Next(50);
					}
					return false;
				}
			}
		}

		private static List<VrCabButtons.Button> talkButtons = new List<VrCabButtons.Button>();

		/// <summary>A talk button is held in: the line is open, the (made-up) voice comes out of speakers in the right cars, in
		/// step, and the cap lights up if it can (DESIGN §17.43).</summary>
		private static void Talking(TrainBase train, VrCabButtons.Button b)
		{
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			int playing = VrIntercom.Playing(out double behind);
			bool inside = VrIntercom.InsideCars(out string where, out int cars);
			bool sound = VrIntercom.SpeakerCount > 0 && playing == VrIntercom.SpeakerCount && cars >= Math.Min(2, train.Cars.Length) && inside;
			Check(VrIntercom.On == b.Def.Talk && sound && VrIntercom.Level > 0.15 && VrIntercom.Level < 0.75 && behind < 0.25,
				string.Format(inv, "button {0} held: the {1} line is open, {2} of {3} speakers playing in {4}, level {5:0.00}, {6:0} ms behind.", b.Def.Name, VrIntercom.On, playing, VrIntercom.SpeakerCount, where, VrIntercom.Level, 1000 * behind));
			if (b.Def.Lamp == "pressed") Check(OpenBveApi.FunctionScripting.VrVariables.State[b.Def.Control] == 1.0, "button " + b.Def.Name + " lights up while you talk.");
			if (Math.Abs(b.Push.Y) < 0.7)
			{
				// (its lit cap needs a frame to be drawn)
				Program.TrainManager.UpdateTrainObjects(0.0, true);
				CloseUp(train, (b.Def.Car >= 0 ? "conductor-" : "") + "talk-" + b.Def.Talk.ToString().ToLowerInvariant(), b.Face, b.Push, 0.40, 0.0, b.Def.Car >= 0 ? b.Def.Car : train.DriverCar);
				if (b.Def.Lamp == "pressed")
				{
					// seen in the picture, not only switched on (the R142's stood behind its own panel)
					Vector3 c = Middle((b.Def.Car >= 0 ? "conductor-" : "") + "talk-" + b.Def.Talk.ToString().ToLowerInvariant());
					Check(c.Y > 150.0 && c.Y > 1.2 * c.X, string.Format(inv, "button {0}: its lit cap is seen in the picture (red {1:0}, green {2:0}, blue {3:0}).", b.Def.Name, c.X, c.Y, c.Z));
				}
			}
		}

		/// <summary>The average colour (0-255) of the middle of a picture just taken.</summary>
		private static Vector3 Middle(string name)
		{
			string file = System.IO.Path.Combine(System.IO.Path.Combine(Program.FileSystem.SettingsFolder, "VrSelfTest"), name + ".png");
			if (!System.IO.File.Exists(file)) return Vector3.Zero;
			using (System.Drawing.Bitmap p = new System.Drawing.Bitmap(file))
			{
				Vector3 sum = Vector3.Zero;
				for (int y = -2; y <= 2; y++)
				{
					for (int x = -2; x <= 2; x++)
					{
						System.Drawing.Color c = p.GetPixel(p.Width / 2 + x, p.Height / 2 + y);
						sum += new Vector3(c.R, c.G, c.B) / 25.0;
					}
				}
				return sum;
			}
		}

		private static void Silent(VrCabButtons.Button b)
		{
			Check(VrIntercom.On == VrIntercom.Line.None && VrIntercom.SpeakerCount == 0, "button " + b.Def.Name + " let go: the line is shut, the speakers gone.");
		}

		/// <summary>The PA's sound and choice of microphone, without a microphone.</summary>
		private static void IntercomChecks()
		{
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			double mid = VrIntercom.ToneThrough(1000.0, 0.1), low = VrIntercom.ToneThrough(80.0, 0.1), high = VrIntercom.ToneThrough(8000.0, 0.1);
			double soft = VrIntercom.ToneThrough(1000.0, 0.05), loud = VrIntercom.ToneThrough(1000.0, 0.8), room = VrIntercom.ToneThrough(1000.0, 0.0008);
			Check(mid > 0.2 && low < 0.35 * mid && high < 0.35 * mid, string.Format(inv, "the PA's sound is a narrow band: 80 Hz {0:0.00}, 1 kHz {1:0.00}, 8 kHz {2:0.00}.", low, mid, high));
			Check(soft / loud > 0.6 && soft / loud < 1.6 && room < 0.02, string.Format(inv, "a soft voice and a loud one come out alike ({0:0.00}, {1:0.00}), the quiet of the room doesn't ({2:0.000}).", soft, loud, room));
			OpenTK.ContextHandle before = OpenTK.Audio.OpenAL.Alc.GetCurrentContext();
			string wrong = VrIntercom.TryOpening(out bool none);
			if (none) Log("this computer has no microphone: opening one isn't tried.");
			else Check(wrong == null, "the real microphone opens as the PA wants it (not started: nothing recorded)" + (wrong == null ? "." : ": " + wrong));
			Check(before != OpenTK.ContextHandle.Zero && OpenTK.Audio.OpenAL.Alc.GetCurrentContext() == before, "looking for microphones leaves the game's own sound alone.");
			const string link = "Headset Microphone (Oculus Virtual Audio Device)", desk = "Microphone (USB Audio)";
			List<string> both = new List<string> { desk, link }, one = new List<string> { desk };
			Check(VrIntercom.Choose(both, "", desk) == link && VrIntercom.Choose(one, "", desk) == desk && VrIntercom.Choose(both, "USB", link) == desk && VrIntercom.Choose(both, "off", desk) == null && VrIntercom.Choose(new List<string>(), "", null) == null,
				"the microphone: the headset's own first, else Windows' default; the one you name; none when it's off.");
			Check(VrIntercom.Loudness(1.0, true, false) > VrIntercom.Loudness(6.0, true, false) && VrIntercom.Loudness(6.0, true, false) > VrIntercom.Loudness(6.0, false, false) || VrIntercom.Volume == 0.0,
				"a speaker is louder nearer, and in your own car.");
		}

		/// <summary>The master controller in full brake, at rest and in full power, with a hand on it, from the driver's side.</summary>
		private static void HandlePictures(TrainBase train)
		{
			var car = train.Cars[train.DriverCar];
			int power = train.Handles.Power.Driver, brake = train.Handles.Brake.Driver;
			bool emergency = train.Handles.EmergencyBrake.Driver;
			// (a grip that has to be turned first: also as it lies, and with a hand that has just closed on it)
			for (int i = VrCabHandle.TurnControl >= 0 ? -3 : -1; i <= 1; i++)
			{
				int where = i < -1 ? 0 : i;
				double turned = i < -1 ? 0.0 : 1.0;
				if (!VrCabHandle.ShowOnMain(train, where, -1, out Vector3 grip, turned)) return;
				for (int k = 0; k < 24; k++) Program.TrainManager.UpdateTrainObjects(0.05, true); // (it swings over)
				if (i > -3 && !VrCabHandle.ShowOnMain(train, where, 1, out grip)) break;
				Vector3 at = VrWalk.ToCar(car, grip), eye = at + new Vector3(-0.26, 0.26, -0.24);
				View(train, train.DriverCar, eye, at - new Vector3(0.0, 0.05, 0.0) - eye, i == -3 ? "handle-lying" : i == -2 ? "handle-taken" : i < 0 ? "handle-brake" : i == 0 ? "handle-rest" : "handle-power");
				if (i != 0) continue;
				eye = at + new Vector3(-0.42, 0.44, -0.50); // and as the driver sees it
				View(train, train.DriverCar, eye, at - eye, "handle-driver");
			}
			VrHands.HideForPicture(1);
			VrCabHandle.ShowOnMain(train, 0, -1, out _, 0.0);
			train.Handles.Power.ApplyState(power, false);
			train.Handles.Brake.ApplyState(brake, false);
			if (emergency) train.Handles.EmergencyBrake.Apply();
			else train.Handles.EmergencyBrake.Release();
			for (int k = 0; k < 24; k++) Program.TrainManager.UpdateTrainObjects(0.05, true);
		}

		/// <summary>The reverser's arrow in its three positions, from the driver's side, and a hand on it.</summary>
		private static void ArrowPictures(TrainBase train)
		{
			if (VrReverser.Part == null) return;
			var cam = Program.Renderer.Camera;
			LibRender2.Cameras.CameraAlignment was = cam.Alignment;
			int reverser = train.Handles.Reverser.Driver;
			var part = VrReverser.Part.internalObject;
			var car = train.Cars[train.DriverCar];
			Vector3 at = VrWalk.ToCar(car, VrCabTouch.ModelToWorld(part.Rotate * part.Translation, Vector3.Zero));
			for (int i = -1; i <= 2; i++)
			{
				bool hand = i == 2; // the last: in forward, held
				if (!hand) train.Handles.Reverser.ApplyState(i, false);
				Vector3 eye = at + (hand ? new Vector3(-0.16, 0.24, -0.22) : new Vector3(0.0, 0.20, -0.12));
				for (int k = 0; k < 12; k++) Program.TrainManager.UpdateTrainObjects(0.05, true); // (it swings over)
				if (hand && !VrCabHandle.ShowPinch(1)) continue;
				View(train, train.DriverCar, eye, at - eye, hand ? "reverser-hand" : i < 0 ? "reverser-reverse" : i == 0 ? "reverser-neutral" : "reverser-forward");
			}
			VrHands.HideForPicture(1);
			VrHands.OnKey(1, false);
			train.Handles.Reverser.ApplyState(reverser, false);
			cam.Alignment = was;
			World.UpdateAbsoluteCamera(0.0);
		}

		private static bool ConductorStage(TrainBase train, double dt)
		{
			global::TrainManager.Car.CarBase.VrTrainVisible = true;
			var cam = Program.Renderer.Camera;
			// which cars are drawn, and in how much detail, as the headset has it each frame (from where the view is: at the
			// start the driver's seat, far from the conductor's car; DESIGN §17.28)
			VrRenderer.NearCars(true, cam.AbsolutePosition);
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			VrKey.Update(null, null, cam.AbsolutePosition, cam.AbsoluteSide, -cam.AbsoluteDirection, cam.AbsoluteUp, 1.0);
			bool placed = VrConductor.Update(train, cam, 1.0, true, dt);
			VrCabButtons.Update(null, true, dt);
			if (VrCabButtons.FakeTip == null) { VrCabButtons.FakeTipCar = null; VrCabButtons.FakeTip = cam.AbsolutePosition; }
			bool lockFound = VrConductor.Keyhole(train, Math.Min(keyPanel, Math.Max(0, VrConductor.Panels.Count - 1)), out Vector3 hole, out Vector3 inward, out Vector3 up);
			frames++;
			switch (stage)
			{
				case 60:
					if (frames == 1)
					{
						// as in the headset: no look-ahead turn (World.cs turns it off for the conductor in VR)
						Program.Renderer.Camera.CurrentMode = OpenBveApi.Runtime.CameraViewMode.Interior;
						int twins = VrCabButtons.Buttons.FindAll(b => b.Def.Car >= 0).Count, twinLamps = VrCabKit.Lamps.FindAll(l => l.Car >= 0).Count;
						if (!VrConductor.Configured)
						{
							// a kit with a <Conductor> whose panel couldn't be made is a failure (DESIGN §17.25: the R142A's
							// first try copied nothing and still "passed")
							Check(!VrConductor.Wanted, "the kit's conductor's panel was made (see the log's \"VR: conductor's\" lines).");
							Log("this train's vr.xml has no conductor's panel: conductor mode can't be tested on it.");
							Next(99);
							return false;
						}
						Check(VrConductor.Active, "conductor mode on: panel in car " + VrConductor.Car + (VrConductor.Mirrored ? " (mirrored)" : "") + ", " + twins + " button(s), " + twinLamps + " lamp(s) there.");
						Check(train.AI != null, "the AI drives the train.");
						if (!VrConductor.Active) { Next(99); return false; }
					}
					if (placed)
					{
						Check(train.CameraCar == VrConductor.Car && !VrWalk.Seated, "standing at the post in car " + train.CameraCar + ".");
						NearCarCheck(train);
						Next(61);
					}
					else if (t > 5.0)
					{
						Check(false, "never got to the post (keyhole " + (lockFound ? "found" : "not found") + ").");
						Next(99);
					}
					return false;
				case 61:
					if (t < 0.6) return false;
					EndDoorCheck(train);
					conductorPost = VrWalk.ToCar(train.Cars[VrConductor.Car], cam.AbsolutePosition);
					Snapshot("conductor-post", true);
					RadioChecks(train);
					PhotoChecks(train);
					SignChecks(train);
					ProgramChecks(train);
					Around(train, VrConductor.Car, conductorPost, "around-post");
					// what a frame costs at the post: every car shown (you look down the train), the near ones in full
					VrRenderer.NearCars(true, cam.AbsolutePosition);
					Perf(train, "the conductor's post");
					// the route's own board at this stop: is it at the conductor's window, and does pointing at it count?
					if (VrZebra.Boards != null && VrZebra.Boards.Count > 0)
					{
						Vector3 eyeW = cam.AbsolutePosition;
						VrZebra.Reset();
						VrZebra.Update(null, eyeW, 0.0);
						RouteManager2.ConductorBoard here = VrZebra.Expected;
						if (here == null)
						{
							// (the A's hang at the middle of a ten-car train: 20 m past the end of the R32's four cars)
							if (VrZebra.Boards.Exists(b => b.TrackPosition < train.FrontCarTrackPosition && b.TrackPosition > train.RearCarTrackPosition))
								Check(false, "a conductor's board hangs beside the train at this stop, but none within 25 m of the conductor's window.");
							else Skip("the route's conductor's boards (none beside these " + train.Cars.Length + " cars: they're for a longer train)");
						}
						else
						{
							var carB = train.Cars[VrConductor.Car];
							Vector3 eyeC = VrWalk.ToCar(carB, eyeW), boardC = VrWalk.ToCar(carB, here.Position);
							double along = boardC.Z - eyeC.Z;
							Check(Math.Abs(along) < 2.0, string.Format(inv, "this stop's conductor's board is at the window: {0:0.00} m along the car from your eye, {1:0.00} m out, {2:0.00} m up ({3}).", along, Math.Abs(boardC.X) - Math.Abs(eyeC.X), boardC.Y - eyeC.Y, System.IO.Path.GetFileName(here.File)));
							View(train, VrConductor.Car, eyeC, boardC - eyeC, "conductor-board");
							Vector3 outC = new Vector3(Math.Sign(boardC.X) * 1.45, eyeC.Y, eyeC.Z); // head out of the window
							View(train, VrConductor.Car, outC, boardC - outC, "conductor-board-leaning-out");
							// what a frame costs where the conductor looks: head out of the window down the train either way, and across
							Vector3 frontC = VrWalk.ToCar(carB, train.Cars[0].FrontAxle.Follower.WorldPosition);
							double ahead = Math.Sign(frontC.Z - eyeC.Z);
							PerfView(train, VrConductor.Car, outC, new Vector3(0.05 * Math.Sign(boardC.X), -0.05, ahead), "head out, looking to the front");
							PerfView(train, VrConductor.Car, outC, new Vector3(0.05 * Math.Sign(boardC.X), -0.05, -ahead), "head out, looking to the back");
							PerfView(train, VrConductor.Car, eyeC, new Vector3(Math.Sign(boardC.X), -0.1, 0.0), "the post, looking across");
							Vector3 platC = new Vector3(Math.Sign(boardC.X) * 6.0, eyeC.Y, eyeC.Z + 5.0); // on the platform, a little along
							View(train, VrConductor.Car, platC, new Vector3(eyeC.X, eyeC.Y + 0.5, eyeC.Z) - platC, "conductor-board-from-platform");
							VrZebra.Fake = new VrZebra.FakePoint { Eye = eyeW, Tip = eyeW + Vector3.Normalize(here.Position - eyeW) * 0.6 };
							for (int k = 0; k < 20; k++) VrZebra.Update(null, eyeW, 0.02);
							Check(VrZebra.Seen && VrZebra.Acknowledged == 1, "pointing at this stop's own board acknowledges it (" + VrZebra.Acknowledged + ").");
							VrZebra.Fake = null;
							VrZebra.Reset();
						}
					}
					{
						var carC = train.Cars[VrConductor.Car];
						Vector3 at = VrWalk.ToCar(carC, cam.AbsolutePosition), want = cam.Alignment.Position + VrWalk.AnchorOffset(train, VrConductor.Car);
						Vector3 dir = VrWalk.ToCar(carC, cam.AbsolutePosition + cam.AbsoluteDirection) - at;
						Vector3 hc = VrWalk.ToCar(carC, hole);
						Log(string.Format(inv, "camera at {0:0.000}, {1:0.000}, {2:0.000} in car {3} (asked {4:0.000}, {5:0.000}, {6:0.000}); looking {7:0.00}, {8:0.00}, {9:0.00}; keyhole at {10:0.000}, {11:0.000}, {12:0.000}; anchor {13}; car driver {14}.",
							at.X, at.Y, at.Z, VrConductor.Car, want.X, want.Y, want.Z, dir.X, dir.Y, dir.Z, hc.X, hc.Y, hc.Z, VrWalk.AnchorOffset(train, VrConductor.Car), carC.Driver));
					}
					{
						// facing the panel: square to it, and the camera there is what you see (it looked 60 degrees past it on the R211A)
						bool known = VrConductor.Facing(train, out Vector3 into);
						Vector3 look = cam.AbsoluteDirection;
						double off = known ? Math.Abs(Math.Atan2(look.X * into.Z - look.Z * into.X, look.X * into.X + look.Z * into.Z)) * 180.0 / Math.PI : 180.0;
						Check(off < 3.0, "at the post you face the panel (" + off.ToString("0.0", inv) + " degrees off).");
					}
					Check(lockFound, "keyhole found" + (lockFound ? string.Format(inv, ", {0:0.00} m in front of the eye", (hole - cam.AbsolutePosition).Norm()) : "") + ".");
					Check(VrKey.At == VrKey.Where.Belt && !VrKey.On, "the key starts on the belt, the panel off.");
					Check(LampState("doorenable", true) == 0.0, "the conductor's DOOR ENABLE is dark with the panel off.");
					openSide = DoorsOpen(train, 0) ? 0 : DoorsOpen(train, 1) ? 1 : -1;
					{
						// the key goes in the panel on the open doors' wall (the left doors' when none are open)
						VrDoorPanel.Action closeOpen = openSide == 1 ? VrDoorPanel.Action.CloseRight : VrDoorPanel.Action.CloseLeft;
						var onWall = VrCabButtons.Buttons.Find(b => b.Def.Car >= 0 && b.Def.Door == closeOpen);
						keyPanel = onWall != null ? Math.Max(0, onWall.Def.Lock) : 0;
					}
					Log("doors open at the start: " + (openSide == 0 ? "left" : openSide == 1 ? "right" : "none") + "; conductor state " + VrConductor.State + "; the key goes in " + (keyPanel < VrConductor.Panels.Count ? VrConductor.Panels[keyPanel].Name : "panel " + keyPanel) + ".");
					// the conductor talks to the passengers: no key needed (it's still on the belt)
					talkButtons = VrCabButtons.Buttons.FindAll(b => b.Def.Car >= 0 && b.Def.Talk != VrIntercom.Line.None);
					Check(talkButtons.Exists(b => b.Def.Talk == VrIntercom.Line.PA), "the conductor's cab has a PA button (" + talkButtons.Count + " talk button(s)).");
					Next(160);
					return false;
				case 160:
					if (talkButtons.Count == 0) { Next(62); return false; }
					button = talkButtons[0];
					if (!button.Placed && t < 2.0) return false;
					if (!button.Placed)
					{
						Check(false, button.Def.Name + " never placed.");
						talkButtons.RemoveAt(0);
						return false;
					}
					if (frames == 1) Log(string.Format(inv, "{0}: {1:0.00} m from the eye at the post.", button.Def.Name, (button.Face - cam.AbsolutePosition).Norm()));
					// (by frames too: the one after a round of pictures can take a second by itself)
					TipInCar(button, button.Face + button.Push * Math.Min(-0.02 + Math.Min(t * 0.15, frames * 0.003), button.Def.Travel + 0.002));
					if (t > 1.0 && frames > 40)
					{
						Talking(train, button);
						Next(161);
					}
					return false;
				case 161:
					TipInCar(button, button.Face - button.Push * 0.03);
					if (t > 0.5 && frames > 20)
					{
						Silent(button);
						talkButtons.RemoveAt(0);
						Next(160);
					}
					return false;
				case 62:
				{
					// the panel off: CLOSE (or OPEN) does nothing
					int side = openSide >= 0 ? openSide : 0;
					VrDoorPanel.Action want = openSide >= 0 ? (side == 0 ? VrDoorPanel.Action.CloseLeft : VrDoorPanel.Action.CloseRight) : VrDoorPanel.Action.OpenLeft;
					button = Twin(d => d.Door == want);
					if (button == null || !button.Placed) { Check(false, "no conductor's " + want + " button placed."); Next(99); return false; }
					if (Push(button, dt))
					{
						Check(!VrDoorPanel.Closing(0) && !VrDoorPanel.Closing(1) && DoorsOpen(train, side) == (openSide >= 0), "with the panel off, the conductor's " + button.Def.Name + " (" + want + ") does nothing.");
						Next(75);
					}
					return false;
				}
				case 75:
					// the panel off: the BUZZER doesn't buzz either
					button = Twin(d => d.Signal);
					if (button == null) { Check(false, "no conductor's buzzer."); Next(99); return false; }
					if (Push(button, dt, 1.0))
					{
						Check(VrConductor.Presses == 0, "with the key not turned, the conductor's BUZZER doesn't buzz (" + VrConductor.Presses + " buzz(es)).");
						tapsBefore = VrGrip.Taps;
						Next(63);
					}
					return false;
				case 63:
					// take the key off the belt
					HandAt(VrKey.HoldAt, cam.AbsoluteDirection, cam.AbsoluteSide, t < 0.1 ? 0.0 : 1.0);
					if (t > 0.3)
					{
						Check(VrGrip.Taps == tapsBefore + 1, "an open hand feels one light tap when it comes to the key on the belt (" + (VrGrip.Taps - tapsBefore) + ").");
						Check(VrKey.At == VrKey.Where.Hand && VrKey.Holder == 1, "gripping at the hip takes the key (" + VrKey.At + ").");
						Next(64);
					}
					return false;
				case 64:
					// bring it to the keyhole, square, from 10 cm out
					if (!lockFound) { Check(false, "no keyhole."); Next(99); return false; }
					HandOnLock(hole, inward, up, 0.0, Math.Max(0.0, 0.10 - t * 0.1), 1.0);
					if (frames == 20 && VrKey.At == VrKey.Where.Hand)
					{
						CloseUp(train, "conductor-key-hand", hole, inward, 0.30, 0.12);
					}
					if (VrKey.At == VrKey.Where.Lock || t > 1.5)
					{
						Check(VrKey.At == VrKey.Where.Lock && VrKey.Inserts == 1, "the key slides into the keyhole (" + VrKey.At + ", tip " + ((VrKey.Position - hole).Norm() * 1000).ToString("0", inv) + " mm from the mouth).");
						Next(65);
					}
					return false;
				case 65:
					// a quarter turn of the wrist
					HandOnLock(hole, inward, up, VrKey.OnTurn * Math.Min(1.0, t) * 100.0 / 90.0, 0.0, 1.0);
					if (VrKey.Setting == VrKey.Switch.On || t > 2.0)
					{
						Check(VrKey.Setting == VrKey.Switch.On, "turning the key a quarter turn clockwise switches the panel on (turned " + (VrKey.Turn * 180 / Math.PI).ToString("0", inv) + " degrees).");
						KeySwitchChecks();
						DoorSideChecks(train);
						Next(66);
					}
					return false;
				case 66:
					HandOnLock(hole, inward, up, VrKey.OnTurn, 0.0, 0.0);
					if (t < 0.3) return false;
					Check(VrKey.At == VrKey.Where.Lock && VrKey.Holder < 0 && VrKey.On, "let go, the key stays in, turned, the panel on.");
					VrKey.Fake = null;
					Snapshot("conductor-key", true);
					CloseUp(train, "conductor-key-close", hole, inward, 0.22, 0.10);
					Check(LampState("doorenable", true, keyPanel) == 1.0, "the conductor's DOOR ENABLE lights with the panel on.");
					Check(VrConductor.Panels.Count == 2, "the conductor's cab has a door panel on each wall (" + string.Join(", ", VrConductor.Panels.ConvertAll(p => p.Name)) + ").");
					Check(train.Cars[train.DriverCar].CurrentCarSection != CarSectionType.Interior, "the driver's cab isn't shown in conductor mode (" + train.Cars[train.DriverCar].CurrentCarSection + ").");
					if (openSide >= 0 && VrCabKit.Lamps.Exists(l => l.Car >= 0 && l.Light.StartsWith("zone:", StringComparison.Ordinal))) // (the R32's panel has none)
					{
						int lit = VrCabKit.Lamps.FindAll(l => l.Car >= 0 && l.Light.StartsWith("zone:" + openSide + ":") && OpenBveApi.FunctionScripting.VrVariables.State[l.Control] == 1.0).Count;
						Check(lit >= 2, "the conductor's zone lamps for the open " + (openSide == 0 ? "left" : "right") + " side are lit (" + lit + ").");
					}
					Next(openSide >= 0 ? 68 : 67);
					return false;
				case 67:
					// no doors open at the start: open the left ones first
					button = Twin(d => d.Door == VrDoorPanel.Action.OpenLeft);
					if (Push(button, dt))
					{
						openSide = DoorsOpen(train, 0) ? 0 : -1;
						Check(openSide == 0, "the conductor opens the left doors (" + button.Def.Name + ").");
						Next(openSide == 0 ? 68 : 99);
					}
					return false;
				case 68:
				{
					// PARTIAL CLOSE on the keyed panel's column for the cars behind: one leaf of each doorway there
					VrDoorPanel.Action want = openSide == 0 ? VrDoorPanel.Action.PartialLeft : VrDoorPanel.Action.PartialRight;
					button = VrCabButtons.Buttons.Find(b => b.Def.Car >= 0 && b.Def.Lock == VrKey.LockIndex && b.Def.Door == want && b.Def.Half < 0);
					if (button == null)
					{
						// a panel with no PARTIAL CLOSE at all (the R32's) skips it; one that has it elsewhere is a failure
						bool any = VrCabButtons.Buttons.Exists(b => b.Def.Car >= 0 && (b.Def.Door == VrDoorPanel.Action.PartialLeft || b.Def.Door == VrDoorPanel.Action.PartialRight));
						if (any) Check(false, "no conductor's " + want + " for the cars behind on the panel with the key.");
						else Log("this train's door panels have no PARTIAL CLOSE.");
						Next(152);
						return false;
					}
					if (Push(button, dt))
					{
						Next(150);
					}
					return false;
				}
				case 150:
				{
					// the leaves close at the train's own door speed (the R142's take about 3 s)
					bool moving = false;
					for (int i = 0; i < train.Cars.Length; i++) if (!VrDoorPanel.Front(i, VrConductor.Car) && train.Cars[i].VrLeaf[openSide] > 0.01) moving = true;
					if (t < 0.5 || moving && t < 10.0) return false;
					int behind = 0, ahead = 0, leaves = 0;
					for (int i = 0; i < train.Cars.Length; i++)
					{
						var c = train.Cars[i];
						bool shutLeaf = c.VrLeaf[openSide] >= 0.0 && c.VrLeaf[openSide] <= 0.01 && c.Doors[openSide].State > 0.9;
						if (!VrDoorPanel.Front(i, VrConductor.Car) && shutLeaf) behind++;
						if (VrDoorPanel.Front(i, VrConductor.Car) && c.VrLeaf[openSide] >= 0.0) ahead++;
						if (c.VrLeaves != null) leaves = Math.Max(leaves, c.VrLeaves[openSide].Count);
					}
					int wantBehind = 0;
					for (int i = 0; i < train.Cars.Length; i++) if (!VrDoorPanel.Front(i, VrConductor.Car)) wantBehind++;
					Check(behind == wantBehind && ahead == 0 && leaves > 0, string.Format(inv, "PARTIAL CLOSE for the cars behind shuts one leaf of each doorway in {0} car(s) (want {1}) in {4:0.0} s, none ahead ({2}); {3} leaf part(s) a car.", behind, wantBehind, ahead, leaves, t));
					Check(DoorsOpen(train, openSide), "the doors are still open (only one leaf shut).");
					View(train, VrConductor.Car + 1, new Vector3(openSide == 0 ? -5.0 : 5.0, 2.0, 0.0), new Vector3(openSide == 0 ? 1.0 : -1.0, -0.12, 0.0), "partial-close");
					Next(151);
					return false;
				}
				case 151:
				{
					// OPEN on the same column opens those leaves again
					VrDoorPanel.Action want = openSide == 0 ? VrDoorPanel.Action.OpenLeft : VrDoorPanel.Action.OpenRight;
					button = VrCabButtons.Buttons.Find(b => b.Def.Car >= 0 && b.Def.Lock == VrKey.LockIndex && b.Def.Door == want && b.Def.Half < 0);
					if (pushWait == 0.0)
					{
						if (button == null || Push(button, dt)) pushWait = 0.001;
						return false;
					}
					pushWait += dt;
					if (pushWait < 3.0) return false;
					pushWait = 0.0;
					int still = 0;
					for (int i = 0; i < train.Cars.Length; i++) if (train.Cars[i].VrLeaf[openSide] >= 0.0) still++;
					Check(still == 0, "OPEN opens the partly closed doors again (" + still + " car(s) still with a leaf held).");
					Next(152);
					return false;
				}
				case 152:
				{
					// CLOSE the cars behind (the keyed panel's column that way): those close, the cars ahead stay open
					VrDoorPanel.Action want = openSide == 0 ? VrDoorPanel.Action.CloseLeft : VrDoorPanel.Action.CloseRight;
					button = VrCabButtons.Buttons.Find(b => b.Def.Car >= 0 && b.Def.Lock == VrKey.LockIndex && b.Def.Door == want && b.Def.Half < 0);
					if (button == null) { Check(false, "no conductor's " + want + " for the cars behind."); Next(99); return false; }
					if (pushWait == 0.0)
					{
						if (Push(button, dt))
						{
							pushWait = 0.001;
							if (VrDoorPanel.Warns) Check(VrDoorPanel.Closing(openSide), "the conductor's " + button.Def.Name + " closes the doors of the cars behind (warning first).");
						}
						return false;
					}
					pushWait += dt;
					if (VrDoorPanel.Closing(openSide) && pushWait < 15.0) return false;
					pushWait = 0.0;
					int shutBehind = 0, openAhead = 0, front = 0;
					for (int i = 0; i < train.Cars.Length; i++)
					{
						bool f = VrDoorPanel.Front(i, VrConductor.Car);
						if (f) front++;
						if (!f && !VrDoorPanel.CarDoorOpen(train, i, openSide)) shutBehind++;
						if (f && VrDoorPanel.CarDoorOpen(train, i, openSide)) openAhead++;
					}
					Check(shutBehind == train.Cars.Length - front && openAhead == front,
						"cars " + (front + 1) + "-" + train.Cars.Length + " shut (" + shutBehind + "), cars 1-" + front + " stay open (" + openAhead + ").");
					Next(153);
					return false;
				}
				case 153:
				{
					// the other column: the cars ahead
					VrDoorPanel.Action want = openSide == 0 ? VrDoorPanel.Action.CloseLeft : VrDoorPanel.Action.CloseRight;
					button = VrCabButtons.Buttons.Find(b => b.Def.Car >= 0 && b.Def.Lock == VrKey.LockIndex && b.Def.Door == want && b.Def.Half > 0);
					if (button == null) { Check(false, "no conductor's " + want + " for the cars ahead."); Next(99); return false; }
					if (Push(button, dt))
					{
						if (VrDoorPanel.Warns) Check(VrDoorPanel.Closing(openSide), "the conductor's " + button.Def.Name + " closes the doors of the cars ahead.");
						else
						{
							// no chime: they shut at once (the T/O's ready signal, next, needs them all shut)
							int stillOpen = 0;
							for (int i = 0; i < train.Cars.Length; i++) if (VrDoorPanel.Front(i, VrConductor.Car) && VrDoorPanel.CarDoorOpen(train, i, openSide)) stillOpen++;
							Log("the conductor's " + button.Def.Name + ": " + stillOpen + " car(s) ahead still opening or open right after (no chime on this train).");
						}
						Next(69);
					}
					return false;
				}
				case 69:
					// doors shut: the train waits for the conductor's signal; the T/O doesn't buzz first
					if (VrConductor.State == VrConductor.Phase.Ready || t > 15.0)
					{
						Check(!DoorsOpen(train, openSide), "doors shut.");
						int openCars = 0;
						for (int i = 0; i < train.Cars.Length; i++) if (VrDoorPanel.CarDoorOpen(train, i, openSide)) openCars++;
						Check(openCars == 0, "every car's doors shut (" + openCars + " still open).");
						Check(VrConductor.State == VrConductor.Phase.Ready && VrConductor.OperatorBuzzes == 0,
							"the T/O waits for the conductor's signal (" + VrConductor.State + ", " + VrConductor.OperatorBuzzes + " buzz(es) from the T/O, " + t.ToString("0.0", inv) + " s after the close).");
						button = Twin(d => d.Signal);
						if (button == null) { Check(false, "no conductor's buzzer."); Next(99); return false; }
						buzzPresses = 0;
						pushWait = 0.0;
						Next(70);
					}
					return false;
				case 70:
					// a wrong signal: one buzz
					if (buzzPresses < VrConductor.SignalCount - 1)
					{
						if (Push(button, dt, 0.25)) buzzPresses++;
						return false;
					}
					pushWait += dt;
					if (pushWait > 2.5)
					{
						pushWait = 0.0;
						Check(VrConductor.WrongSignals == 1 && VrConductor.OperatorBuzzes == 0, "one buzz isn't the ready signal: the T/O doesn't answer (" + VrConductor.WrongSignals + " wrong, " + VrConductor.OperatorBuzzes + " T/O buzz(es)).");
						Check(VrConductor.State == VrConductor.Phase.Ready && VrConductor.HoldsTrain(train) && Math.Abs(train.CurrentSpeed) < 0.1, "the train still waits.");
						buzzPresses = 0;
						Next(71);
					}
					return false;
				case 71:
					// the ready signal: two buzzes (short ones, as in the 4th headset test); the T/O answers two short, then the train may go
					if (buzzPresses < VrConductor.SignalCount)
					{
						if (Push(button, dt, 0.25)) buzzPresses++;
						return false;
					}
					if (VrConductor.State == VrConductor.Phase.Clear || VrConductor.State == VrConductor.Phase.Running || t > 10.0)
					{
						Check(VrConductor.ReadySignals == 1, "two short buzzes are the ready signal.");
						Check(VrConductor.OperatorBuzzes == VrConductor.SignalCount && !VrConductor.HoldsTrain(train),
							"the T/O answers with " + VrConductor.OperatorBuzzes + " short buzz(es): the train may go (" + VrConductor.State + ").");
						Next(72);
					}
					return false;
				case 72:
					// the AI leaves (once the timetable lets it)
					if (t > 5.0 && Math.Abs(train.CurrentSpeed) < 0.1 && train.Station >= 0 && train.StationDepartureTime > Program.CurrentRoute.SecondsSinceMidnight + 1.0 && pushWait == 0.0)
					{
						pushWait = 1.0;
						Log("the timetable has the train leave in " + (train.StationDepartureTime - Program.CurrentRoute.SecondsSinceMidnight).ToString("0", inv) + " s: moving the clock on.");
						Program.CurrentRoute.SecondsSinceMidnight = train.StationDepartureTime + 1.0;
					}
					// a red starter holds the AI (the route's train ahead): wait for it, up to 5 minutes (DESIGN §17.25)
					if (Math.Abs(train.CurrentSpeed) > 0.5 || t > 90.0 && (!RedAhead(train) || t > 300.0))
					{
						pushWait = 0.0;
						Check(Math.Abs(train.CurrentSpeed) > 0.5, "the AI leaves the station (" + (train.CurrentSpeed * 3.6).ToString("0.0", inv) + " km/h, " + t.ToString("0", inv) + " s after the answer; station state " + train.StationState + "; " + SignalAhead(train) + ").");
						Next(73);
					}
					return false;
				case 73:
				{
					// turn the key back and take it out: grip it in the lock, turn back, pull
					if (frames == 1)
					{
						HandOnLock(hole, inward, up, VrKey.OnTurn, 0.0, 0.0);
						return false;
					}
					double angle = VrKey.OnTurn * (1.0 - Math.Min(1.0, Math.Max(0.0, t - 0.2) / 0.8));
					double pull = Math.Max(0.0, t - 1.2) * 0.1;
					HandOnLock(hole, inward, up, angle, pull, t < 2.2 ? 1.0 : 0.0);
					if (t >= 1.15 && t - dt < 1.15)
					{
						Check(!VrKey.On && VrKey.At == VrKey.Where.Lock, "turned back straight: the panel is off (" + (VrKey.Turn * 180 / Math.PI).ToString("0", inv) + " degrees).");
					}
					if (t >= 2.0 && t - dt < 2.0)
					{
						Check(VrKey.At == VrKey.Where.Hand && VrKey.Removals == 1, "pulled straight back, the key comes out (" + VrKey.At + ").");
					}
					if (t > 2.5)
					{
						Check(VrKey.At == VrKey.Where.Belt, "let go, the key goes back on the belt.");
						Check(LampState("doorenable", true) == 0.0, "the conductor's lamps are dark again.");
						VrKey.Fake = null;
						Next(80);
					}
					return false;
				}
			}
			return false;
		}

		private static bool DoorsOpen(TrainBase train, int side)
		{
			foreach (global::TrainManager.Car.CarBase car in train.Cars)
			{
				if (car.Doors.Length > side && car.Doors[side].AnticipatedOpen) return true;
			}
			return false;
		}

		/// <summary>A picture of the door panel, from a step in front of it (the left CLOSE held in, the left doors open).</summary>
		private static void DoorPanelPicture(TrainBase train) => PanelPicture(train, "doorpanel");

		/// <summary>A picture of the buttons lifted out of a wall panel (pushed sideways), from a step in front of them,
		/// looking the way they push.</summary>
		private static void PanelPicture(TrainBase train, string name, int lockIndex = 0)
		{
			var cam = Program.Renderer.Camera;
			LibRender2.Cameras.CameraAlignment was = cam.Alignment;
			global::TrainManager.Car.CarBase car = train.Cars[train.DriverCar];
			Vector3 middle = Vector3.Zero, push = Vector3.Zero;
			int n = 0;
			foreach (VrCabButtons.Button b in VrCabButtons.Buttons)
			{
				if (!b.Def.Lifted || !b.Placed || b.Def.Car >= 0) continue;
				if (VrDoorPanel.Locks.Count > 1 && b.Def.Keyed && b.Def.Lock != lockIndex) continue; // another wall's panel
				Vector3 p = VrWalk.ToCar(car, b.Face + b.Push) - VrWalk.ToCar(car, b.Face);
				if (Math.Abs(p.Y) > 0.7) continue; // a button on a desk top
				middle += VrWalk.ToCar(car, b.Face);
				push += p;
				n++;
			}
			if (n == 0) return;
			middle /= n;
			push = Vector3.Normalize(new Vector3(push.X, 0.0, push.Z));
			Vector3 eye = middle - push * 0.55 + new Vector3(0.0, 0.05, 0.0) - car.Driver;
			cam.Alignment = new LibRender2.Cameras.CameraAlignment(eye, Math.Atan2(push.X, push.Z), -0.12, 0.0, 0.0, cam.Alignment.Zoom);
			World.UpdateAbsoluteCamera(0.0);
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			VrCabButtons.Update(null, true, 0.0);
			// the key is put in place after the train's update, as each VR frame does
			if (VrKey.InUse) VrKey.Update(null, null, cam.AbsolutePosition, cam.AbsoluteSide, -cam.AbsoluteDirection, cam.AbsoluteUp, 1.0);
			Snapshot(name, true);
			cam.Alignment = was;
			World.UpdateAbsoluteCamera(0.0);
		}

		/// <summary>Is the horn command held, as a key would hold it? (Logs whether the horn sound is playing too.)</summary>
		private static bool HornSounding(TrainBase train)
		{
			bool held = false;
			foreach (OpenBveApi.Interface.Control c in Interface.CurrentControls)
			{
				if (c.Command == OpenBveApi.Interface.Translations.Command.HornPrimary && c.Method == OpenBveApi.Interface.ControlMethod.Touch &&
				    (c.DigitalState == OpenBveApi.Interface.DigitalControlState.Pressed || c.DigitalState == OpenBveApi.Interface.DigitalControlState.PressedAcknowledged))
				{
					held = true;
				}
			}
			var horn = train.Cars[train.DriverCar].Horns;
			Log("  (horn command " + (held ? "held" : "not held") + "; horn " + (HornHeard(train) ? "heard" : "not heard") + (HornBlares(train) ? ", its loop" : "") + ")");
			return held;
		}

		/// <summary>The horn comes out of the speakers now.</summary>
		private static bool HornHeard(TrainBase train)
		{
			var horn = train.Cars[train.DriverCar].Horns;
			return horn.Length > 0 && horn[0] != null && Sounds.Heard(horn[0].Source);
		}

		/// <summary>And would go on for ever (not the end of a blow, or a sound that plays out).</summary>
		private static bool HornBlares(TrainBase train) => HornHeard(train) && train.Cars[train.DriverCar].Horns[0].Source.Looped;

		/// <summary>A picture looking down at the last console button (not one lifted out of a panel).</summary>
		private static void ConsolePicture(TrainBase train)
		{
			VrCabButtons.Button b = VrCabButtons.Buttons.FindLast(x => !x.Def.Lifted && !x.Def.Keyed && x.Def.Car < 0 && x.Placed) ?? VrCabButtons.Buttons.FindLast(x => x.Def.Car < 0 && x.Placed);
			if (b == null) return;
			var cam = Program.Renderer.Camera;
			LibRender2.Cameras.CameraAlignment was = cam.Alignment;
			Vector3 at = VrWalk.ToCar(train.Cars[train.DriverCar], b.Face);
			Vector3 eye = at + new Vector3(0.0, 0.22, -0.28) - train.Cars[train.DriverCar].Driver;
			cam.Alignment = new LibRender2.Cameras.CameraAlignment(eye, 0.0, -0.66, 0.0, 0.0, cam.Alignment.Zoom);
			World.UpdateAbsoluteCamera(0.0);
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			VrCabButtons.Update(null, true, 0.0);
			Snapshot("buttons", true);
			cam.Alignment = was;
			World.UpdateAbsoluteCamera(0.0);
		}

		// ---- pull cords (step 12) ----

		private static Vector3 cordStart;

		/// <summary>A fake right hand gripping (or not) at `at` (world, this frame); then the cords' frame runs.</summary>
		private static void CordHand(TrainBase train, Vector3 at, double grip, double dt)
		{
			VrCord.Fake = new VrKey.FakeHand { Position = VrWalk.ToCar(train.Cars[train.DriverCar], at), X = new Vector3(1, 0, 0), Y = new Vector3(0, 1, 0), Z = new Vector3(0, 0, 0), Grip = grip };
			VrCord.Update(null, null, dt);
		}

		private static bool cordBlew, cordGone;

		/// <summary>The first cord: taken hold of, pulled down past where it stops (the horn blows), let go (it springs back
		/// and the horn stops).</summary>
		private static bool CordStage(TrainBase train, double dt)
		{
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			VrCord.Cord c = VrCord.Cords[0];
			bool placed = VrCord.Where(c, out Vector3 handle, out Vector3 down);
			switch (stage)
			{
				case 76:
					if (!placed) { if (t > 1.0) { Check(false, c.Name + " never placed."); Next(80); } return false; }
					CordHand(train, handle, t < 0.1 ? 0.0 : 1.0, dt);
					if (t > 0.25)
					{
						Check(c.Holder == 1, "gripping its handle takes hold of the " + c.Name + ".");
						cordStart = VrWalk.ToCar(train.Cars[train.DriverCar], handle);
						Next(77);
					}
					return false;
				case 77:
					// down, a little past where it stops
					CordHand(train, VrWalk.FromCar(train.Cars[train.DriverCar], cordStart) + down * Math.Min(c.Travel + 0.02, t * 0.15), 1.0, dt);
					if (t > 0.6)
					{
						double moved = Vector3.Dot(handle - VrWalk.FromCar(train.Cars[train.DriverCar], cordStart), down);
						Check(Math.Abs(c.Pull - c.Travel) < 0.001 && Math.Abs(moved - c.Travel) < 0.003,
							string.Format(inv, "pulled down, the {0} stops at {1:0.000} m (travel {2:0.000}); its handle moved {3:0.000} m.", c.Name, c.Pull, c.Travel, moved));
						if (c.Command == OpenBveApi.Interface.Translations.Command.HornPrimary)
						{
							Check(HornSounding(train) && HornHeard(train), "the horn blows while the " + c.Name + " is pulled down.");
						}
						// a picture of it pulled down, from the driver's seat side, a little below it
						Vector3 at = VrWalk.ToCar(train.Cars[train.DriverCar], handle);
						Vector3 eye = at + new Vector3(-0.35, -0.10, -0.45);
						View(train, train.DriverCar, eye, at + new Vector3(0, 0.12, 0) - eye, "horncord");
						Next(78);
					}
					return false;
				case 78:
					// let go: it springs back up
					CordHand(train, VrWalk.FromCar(train.Cars[train.DriverCar], cordStart) + down * c.Travel, 0.0, dt);
					if (t > 0.3)
					{
						Check(c.Holder < 0 && c.Pull < 1e-6, string.Format(inv, "let go, the {0} springs back up ({1:0.000} m down).", c.Name, c.Pull));
						if (c.Command == OpenBveApi.Interface.Translations.Command.HornPrimary)
						{
							Check(!HornSounding(train) && !HornBlares(train), "the horn stops once it's back up.");
						}
						Check(c.Pulls == 1, "one pull, one blow (" + c.Pulls + ").");
						VrCord.Fake = null;
						VrCord.ReleaseAll();
						Next(c.Command == OpenBveApi.Interface.Translations.Command.HornPrimary ? 79 : 80);
					}
					return false;
				case 79:
					// pulled once more, and the headset goes away: no hand to let go, and no time for the cord to spring back
					if (t < 0.8)
					{
						CordHand(train, VrWalk.FromCar(train.Cars[train.DriverCar], cordStart) + down * Math.Min(c.Travel + 0.02, Math.Max(0.0, t - 0.3) * 0.3), t < 0.1 ? 0.0 : 1.0, dt);
						cordBlew = HornSounding(train);
						cordGone = false;
						return false;
					}
					if (!cordGone)
					{
						VrCord.Fake = null;
						VrRenderer.LetGo();
						cordGone = true;
					}
					if (t > 1.1)
					{
						Check(cordBlew && !HornSounding(train) && !HornBlares(train), "the headset goes away with the " + c.Name + " pulled: the horn stops (it blew: " + cordBlew + ").");
						Next(80);
					}
					return false;
			}
			return false;
		}

		// ---- cab side windows, leaning out, the conductor's board (step 10b) ----

		private static List<VrWindow.Window> testWindows;
		private static int windowIndex;
		private static Vector3 windowStart;
		private static double windowOpenAtGrab;
		private static RouteManager2.ConductorBoard testBoard;

		/// <summary>A fake right hand gripping (or not) at `at` (world, this frame), pointing forward; then the windows'
		/// frame runs. The hand is handed over in the window's car's frame, so it rides with the train.</summary>
		private static void WindowHand(TrainBase train, VrWindow.Window w, Vector3 at, double grip)
		{
			int ci = w.Car < 0 ? train.DriverCar : w.Car;
			Vector3 local = VrWalk.ToCar(train.Cars[ci], at);
			VrWindow.FakeCar = ci;
			VrWindow.Fake = new VrKey.FakeHand { Position = local, X = new Vector3(1, 0, 0), Y = new Vector3(0, 1, 0), Z = new Vector3(0, 0, 0), Grip = grip };
			VrWindow.Update(null, null);
		}

		/// <summary>A window from inside the cab, a little back from it.</summary>
		private static void WindowPicture(TrainBase train, VrWindow.Window w, Vector3 handle, Vector3 down, Vector3 outward, string how)
		{
			int ci = w.Car < 0 ? train.DriverCar : w.Car;
			Vector3 middle = VrWalk.ToCar(train.Cars[ci], handle + down * (0.25 - w.Open));
			Vector3 eye = VrWalk.ToCar(train.Cars[ci], handle + down * (0.12 - w.Open) - outward * 0.85);
			View(train, ci, eye, middle - eye, "window" + windowIndex + "-" + how);
		}

		private static bool WindowStage(TrainBase train, double dt)
		{
			global::TrainManager.Car.CarBase.VrTrainVisible = true;
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			bool conductor = VrConductor.Active;
			frames++;
			VrWindow.Window w = testWindows != null && windowIndex < testWindows.Count ? testWindows[windowIndex] : null;
			Vector3 handle = Vector3.Zero, down = Vector3.Zero, outward = Vector3.Zero;
			bool placed = w != null && VrWindow.Where(train, w, out handle, out down, out outward);
			switch (stage)
			{
				case 80:
					testWindows = VrWindow.Windows.FindAll(x => conductor ? x.Car == VrConductor.Car : x.Car < 0);
					windowIndex = 0;
					Log((conductor ? "conductor's cab: " : "driver's cab: ") + testWindows.Count + " window(s) to pull down" + (VrCabKit.Source == null ? " (no vr.xml)" : "") + "; the route has " +
					    (Program.CurrentRoute.ConductorBoards?.Count ?? 0) + " conductor's board(s).");
					{
						// where the route's nearest boards are, in the camera car's frame (x right, z forward)
						var boards = Program.CurrentRoute.ConductorBoards;
						var near = boards == null ? new List<RouteManager2.ConductorBoard>() : boards.FindAll(b => (b.Position - Program.Renderer.Camera.AbsolutePosition).Norm() < 400.0);
						near.Sort((a, b) => (a.Position - Program.Renderer.Camera.AbsolutePosition).Norm().CompareTo((b.Position - Program.Renderer.Camera.AbsolutePosition).Norm()));
						for (int i = 0; i < Math.Min(3, near.Count); i++)
						{
							Vector3 p = VrWalk.ToCar(train.Cars[train.CameraCar], near[i].Position), f = VrWalk.ToCar(train.Cars[train.CameraCar], near[i].Position + near[i].Facing) - p;
							Log(string.Format(inv, "board {0}: x {1:0.00} y {2:0.00} z {3:0.0} in car {4}, facing x {5:0.0}; {6}.", i, p.X, p.Y, p.Z, train.CameraCar, f.X, near[i].File));
						}
					}
					if (testWindows.Count == 0) { Next(99); return false; }
					SoundStart(train);
					Next(81);
					return false;
				case 81:
					// grab the top bar
					if (!placed) { if (t > 1.0) { Check(false, "window " + w.Name + " never placed."); Next(99); } return false; }
					if (frames == 1)
					{
						WindowPicture(train, w, handle, down, outward, "shut");
						Check(w.WallKept, "the wall round the window is still there, only the painted frame cut out.");
						Check(w.BarLeft == 0, "nothing of the wall behind is left in the window (" + w.BarLeft + " triangle(s)).");
					}
					WindowHand(train, w, handle, t < 0.1 ? 0.0 : 1.0);
					if (t > (windowIndex == 0 && SoundComing ? 3.0 : 0.25))
					{
						Check(w.Holder == 1, "gripping the top bar takes hold of the " + w.Name + ".");
						windowStart = Local(train, w, handle);
						windowOpenAtGrab = w.Open;
						if (windowIndex == 0) SoundShut();
						Next(82);
					}
					return false;
				case 82:
					// pull it down, further than it goes
					WindowHand(train, w, InWorld(train, w, windowStart) + down * Math.Min(0.9, t * 0.6), 1.0);
					if (t > 1.7)
					{
						double moved = Vector3.Dot(handle - InWorld(train, w, windowStart), down);
						Check(Math.Abs(w.Open - w.Travel) < 0.001 && Math.Abs(moved - (w.Travel - windowOpenAtGrab)) < 0.01,
							string.Format(inv, "pulled down, it stops at the bottom: {0:0.000} m down (travel {1:0.000}), the sash moved {2:0.000} m (it started {3:0.000} m down).", w.Open, w.Travel, moved, windowOpenAtGrab));
						Next(83);
					}
					return false;
				case 83:
					WindowHand(train, w, handle, 0.0);
					if (t > 0.2)
					{
						Check(w.Holder < 0 && Math.Abs(w.Open - w.Travel) < 0.001, "let go, it stays down.");
						SoundDown(w);
						WindowPicture(train, w, handle, down, outward, "down");
						windowIndex++;
						Next(windowIndex < testWindows.Count ? 81 : 84);
					}
					return false;
				case 84:
				{
					// lean out of the window on the platform side: a picture looking back along the train
					VrAcoustics.Enabled = false;
					VrWindow.Fake = null;
					VrWindow.FakeCar = -1;
					int side = train.Station >= 0 && Program.CurrentRoute.Stations[train.Station].OpenRightDoors && !Program.CurrentRoute.Stations[train.Station].OpenLeftDoors ? 1 : 0;
					VrWindow.Window lean = testWindows.Find(x => x.Side == side) ?? testWindows[0];
					if (!VrWindow.Where(train, lean, out Vector3 hd, out Vector3 dn, out Vector3 ow)) { SoundOff(); Next(85); return false; }
					int ci = lean.Car < 0 ? train.DriverCar : lean.Car;
					var car = train.Cars[ci];
					// the opening's middle: 40 cm below where the top bar is when shut (it is down now, by Open)
					Vector3 opening = hd + dn * (0.40 - lean.Open);
					Vector3 inCar = VrWalk.ToCar(car, opening), outC = VrWalk.ToCar(car, opening + ow) - inCar;
					Vector3 inside = inCar - outC * 0.55 + new Vector3(0, 0.05, 0);
					View(train, ci, inside, inCar - inside, conductor ? "conductor-window-down" : "window-down");
					Vector3 head = inCar + outC * 0.28 + new Vector3(0, 0.02, 0);
					double sideX = head.X;
					View(train, ci, head, new Vector3(-outC.X * 0.12, -0.03, -1.0), conductor ? "conductor-lean-out" : "lean-out");
					Check(Math.Abs(sideX) > car.Width * 0.5 - 0.02, string.Format(inv, "leaning out of the {0}: the head is {1:0.00} m from the car's middle (the car is {2:0.00} m wide).", lean.Name, Math.Abs(sideX), car.Width));
					Next(85);
					return false;
				}
				case 85:
				{
					// the conductor's board: point at one (a test board outside the window if the route has none here)
					var cam = Program.Renderer.Camera;
					Vector3 eye = cam.AbsolutePosition;
					if (frames == 1)
					{
						VrWindow.Window lean = testWindows[0];
						VrWindow.Where(train, lean, out Vector3 hd, out Vector3 dn, out Vector3 ow);
						testBoard = new RouteManager2.ConductorBoard { Position = hd + dn * (0.4 - lean.Open) + ow * 2.2 + new Vector3(0, 0.3, 0), Facing = -ow, File = "(self-test board)" };
						Program.CurrentRoute.ConductorBoards.Add(testBoard);
						VrZebra.Reset();
					}
					Vector3 to = Vector3.Normalize(testBoard.Position - eye);
					Vector3 across = Vector3.Normalize(Vector3.Cross(to, cam.AbsoluteUp));
					// first aimed 20 degrees off, then at it
					bool onIt = t - dt >= 0.5;
					Vector3 dir = onIt ? to : Vector3.Normalize(to * Math.Cos(0.35) + across * Math.Sin(0.35));
					VrZebra.Fake = new VrZebra.FakePoint { Eye = eye, Tip = eye + dir * 0.6 };
					VrZebra.Update(null, eye, dt);
					if (t >= 0.45 && t - dt < 0.45)
					{
						Check(VrZebra.Acknowledged == 0, "pointing 20 degrees off the conductor's board doesn't count.");
					}
					if (t > 1.0)
					{
						Check(VrZebra.Acknowledged == 1, "pointing at the conductor's board acknowledges it (" + VrZebra.Acknowledged + ").");
						Program.CurrentRoute.ConductorBoards.Remove(testBoard);
						VrZebra.Fake = null;
						SoundOff();
						windowIndex = 0;
						Next(86);
					}
					return false;
				}
				case 86:
					// push the window back up
					if (!placed) { Next(99); return false; }
					if (frames == 1) windowStart = Local(train, w, handle);
					WindowHand(train, w, t < 0.1 ? handle : InWorld(train, w, windowStart) - down * Math.Min(0.9, (t - 0.1) * 0.6), t < 0.1 ? 0.0 : 1.0);
					if (t > 1.8)
					{
						Check(w.Open < 0.001, "pushed up, the " + w.Name + " shuts (" + (w.Open * 1000).ToString("0", inv) + " mm down).");
						Next(87);
					}
					return false;
				case 87:
					WindowHand(train, w, handle, 0.0);
					if (t > 0.2)
					{
						VrWindow.Fake = null;
						VrWindow.FakeCar = -1;
						VrWindow.ReleaseAll();
						Next(99);
					}
					return false;
			}
			return false;
		}

		private static Vector3 Local(TrainBase train, VrWindow.Window w, Vector3 world) => VrWalk.ToCar(train.Cars[w.Car < 0 ? train.DriverCar : w.Car], world);
		private static Vector3 InWorld(TrainBase train, VrWindow.Window w, Vector3 local) => VrWalk.FromCar(train.Cars[w.Car < 0 ? train.DriverCar : w.Car], local);

		/// <summary>A picture from `eye` looking along `look` (both in car `ci`'s frame).</summary>
		/// <summary>Perf (as Perf) with the camera at `eye` looking `look`, in car ci's frame; the camera put back after.</summary>
		private static void PerfView(TrainBase train, int ci, Vector3 eye, Vector3 look, string where)
		{
			var cam = Program.Renderer.Camera;
			LibRender2.Cameras.CameraAlignment was = cam.Alignment;
			int wasCar = train.CameraCar;
			train.CameraCar = ci;
			var car = train.Cars[ci];
			double yaw = Math.Atan2(look.X, look.Z), pitch = Math.Atan2(look.Y, Math.Sqrt(look.X * look.X + look.Z * look.Z));
			cam.Alignment = new LibRender2.Cameras.CameraAlignment(eye - VrWalk.AnchorOffset(train, ci), yaw, pitch, 0.0, 0.0, cam.Alignment.Zoom);
			World.UpdateAbsoluteCamera(0.0);
			Vector3 landed = VrWalk.ToCar(car, cam.AbsolutePosition);
			cam.Alignment.Position.X += eye.X - landed.X;
			cam.Alignment.Position.Z += eye.Z - landed.Z;
			World.UpdateAbsoluteCamera(0.0);
			VrRenderer.NearCars(true, cam.AbsolutePosition);
			Perf(train, where);
			Snapshot("perf-" + where.Replace(' ', '-').Replace(",", "").Replace("'", ""), true);
			cam.Alignment = was;
			train.CameraCar = wasCar;
			World.UpdateAbsoluteCamera(0.0);
		}

		/// <summary>Eight pictures all the way round from one place: a hole in a cab doesn't show in a picture aimed at something
		/// (DESIGN §17.44).</summary>
		private static void Around(TrainBase train, int ci, Vector3 eye, string name)
		{
			for (int i = 0; i < 8; i++)
			{
				double a = i * Math.PI / 4.0;
				View(train, ci, eye, new Vector3(Math.Sin(a), -0.1, Math.Cos(a)), name + "-" + (i * 45).ToString("000", CultureInfo.InvariantCulture));
			}
		}

		/// <summary>The train's front from outside (F2): whole, though the cab's view needs the body cut (DESIGN §17.48: the R142
		/// had no face there). Two pictures: outside-cut as it was, outside-whole as it has to be.</summary>
		private static void Outside(TrainBase train)
		{
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			var cam = Program.Renderer.Camera;
			var car = train.Cars[train.DriverCar];
			var mode = cam.CurrentMode;
			var restriction = cam.CurrentRestriction;
			CarSectionType[] sections = train.Cars.Select(c => c.CurrentCarSection).ToArray();
			global::TrainManager.Car.CarBase.VrTrainVisible = false;
			foreach (var c in train.Cars) c.ChangeCarSection(CarSectionType.Exterior);
			cam.CurrentMode = OpenBveApi.Runtime.CameraViewMode.Exterior;
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			Vector3 front = VrWalk.FromCar(car, new Vector3(0.0, 1.9, car.Driver.Z)), eye = VrWalk.FromCar(car, new Vector3(2.4, 3.0, car.Driver.Z + 6.5));
			Vector3 look = Vector3.Normalize(front - eye), up = car.Up;
			Vector3 side = VrPlatformMonitor.SideOf(look, up);
			cam.SetEyePose(eye, look, Vector3.Normalize(Vector3.Cross(look, side)), side);
			double cut = VrOneBody.BodyArea(train);
			Snapshot("outside-cut", false);
			VrOneBody.ShowCut(false);
			double whole = VrOneBody.BodyArea(train);
			Snapshot("outside-whole", false);
			string differs = VrOneBody.Differs(train);
			Check(whole > 0 && differs.Length == 0, string.Format(inv, "from outside the train is whole: {0:0.00} m² of body, {1:0.00} in its files ({2:0.00} with what lies on the cab cut away). {3}", whole, VrOneBody.WholeArea, cut, differs));
			VrOneBody.ShowCut(true);
			for (int c = 0; c < train.Cars.Length; c++) train.Cars[c].ChangeCarSection(sections[c]);
			cam.CurrentMode = mode;
			cam.CurrentRestriction = restriction;
			World.UpdateAbsoluteCamera(0.0);
			global::TrainManager.Car.CarBase.VrTrainVisible = true;
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			double back = VrOneBody.BodyArea(train);
			Check(Math.Abs(back - cut) < 1e-3, string.Format(inv, "back in the cab the body is cut again: {0:0.00} m², {1:0.00} before.", back, cut));
		}

		private static byte[] View(TrainBase train, int ci, Vector3 eye, Vector3 look, string name)
		{
			var cam = Program.Renderer.Camera;
			LibRender2.Cameras.CameraAlignment was = cam.Alignment;
			int wasCar = train.CameraCar;
			Program.Renderer.Camera.CurrentMode = OpenBveApi.Runtime.CameraViewMode.Interior;
			train.CameraCar = ci;
			global::TrainManager.Car.CarBase.VrTrainVisible = true; // off again every frame without a headset
			var car = train.Cars[ci];
			double yaw = Math.Atan2(look.X, look.Z), pitch = Math.Atan2(look.Y, Math.Sqrt(look.X * look.X + look.Z * look.Z));
			cam.Alignment = new LibRender2.Cameras.CameraAlignment(eye - VrWalk.AnchorOffset(train, ci), yaw, pitch, 0.0, 0.0, cam.Alignment.Zoom);
			World.UpdateAbsoluteCamera(0.0);
			Vector3 landed = VrWalk.ToCar(car, cam.AbsolutePosition);
			cam.Alignment.Position.X += eye.X - landed.X;
			cam.Alignment.Position.Z += eye.Z - landed.Z;
			World.UpdateAbsoluteCamera(0.0);
			viewedFrom = cam.AbsolutePosition;
			Program.TrainManager.UpdateTrainObjects(0.0, true);
			VrCabButtons.Update(null, true, 0.0);
			if (VrRadio.Fake[0] != null || VrRadio.Fake[1] != null) VrRadio.Again();
			if (VrPhoto.Fake[0] != null || VrPhoto.Fake[1] != null) VrPhoto.Again();
			if (VrRollsign.Fake[0] != null || VrRollsign.Fake[1] != null) VrRollsign.Again();
			byte[] pixels = Snapshot(name, true);
			cam.Alignment = was;
			train.CameraCar = wasCar;
			World.UpdateAbsoluteCamera(0.0);
			return pixels;
		}

		private static bool routeTested, trainChecked, doorsMoved, pausedOnce, lastDone;
		private static VrRouteButtons.Button routeReverse, routeNormal;
		private static RouteManager2.Tracks.Switch routePoints;
		private static int routeBranch, routePressesBefore, routeRefusedBefore, routePhase;
		private static double routeT, routeMoved;

		private static double doorsMovedAt;

		/// <summary>Every car's doors move, those on its left with the left doors and those on its right with the right (the
		/// R32 Phase II's end cars stood still in the train's own files, DESIGN §17.42).</summary>
		private static void DoorLeafCheck(TrainBase train)
		{
			int cars = 0, wrong = 0;
			string first = "";
			for (int i = 0; i < train.Cars.Length; i++)
			{
				if (VrWalk.Truck(train, i)) continue;
				bool both = true;
				for (int side = 0; side < 2; side++)
				{
					int n = VrDoorPanel.FindLeaves(train, i, side), misplaced = 0;
					foreach (AnimatedObject e in train.Cars[i].VrLeaves[side])
					{
						if ((side == 0 ? -1 : 1) * MiddleX(e) < 0.3) misplaced++;
					}
					if (n == 0 || misplaced > 0)
					{
						both = false;
						if (first.Length == 0) first = " car " + (i + 1) + "'s " + (side == 0 ? "left" : "right") + " doors: " + n + " leaf part(s), " + misplaced + " of them not on that side";
					}
				}
				if (both) cars++; else wrong++;
			}
			Check(wrong == 0, "every car's doors move, left ones on its left and right ones on its right (" + cars + " of " + (cars + wrong) + " cars" + (first.Length > 0 ? ";" + first : "") + ").");
		}

		/// <summary>The middle of a body part across the car (m).</summary>
		private static double MiddleX(AnimatedObject e)
		{
			ObjectState s = e.States != null && e.States.Length > 0 ? e.States[0] : null;
			if (s?.Prototype?.Mesh?.Vertices == null || s.Prototype.Mesh.Vertices.Length == 0) return 0.0;
			double lo = double.MaxValue, hi = double.MinValue;
			foreach (var v in s.Prototype.Mesh.Vertices)
			{
				lo = Math.Min(lo, v.Coordinates.X);
				hi = Math.Max(hi, v.Coordinates.X);
			}
			return 0.5 * (lo + hi) + s.Translation.Row3.X;
		}

		/// <summary>Driver mode, at the end: opens the doors on one side and sees every car's leaves really go.</summary>
		private static bool DoorsMoveStage(TrainBase train, double dt)
		{
			global::TrainManager.Car.CarBase.VrTrainVisible = true;
			global::TrainManager.Car.CarBase.VrNearCar = -1; // every car is updated
			int side = stage == 210 ? 0 : 1;
			if (frames++ == 0)
			{
				foreach (var c in train.Cars) c.OpenDoors(side == 0, side == 1);
				doorsMovedAt = t;
			}
			if (t - doorsMovedAt < 5.0) return false;
			int open = 0, bodies = 0;
			for (int i = 0; i < train.Cars.Length; i++)
			{
				if (VrWalk.Truck(train, i)) continue;
				bodies++;
				double most = 0.0;
				foreach (AnimatedObject e in train.Cars[i].VrLeaves[side])
				{
					foreach (var f in new[] { e.TranslateXFunction, e.TranslateZFunction }) if (f != null) most = Math.Max(most, Math.Abs(f.LastResult));
				}
				if (most > 0.3) open++;
			}
			string name = side == 0 ? "left" : "right";
			Check(open == bodies, "with the " + name + " doors opened, the leaves slide open in every car (" + open + " of " + bodies + ").");
			double x = side == 0 ? -1.0 : 1.0;
			View(train, 0, new Vector3(4.5 * x, 2.2, 0.0), new Vector3(-x, -0.1, 0.0), "car1-" + name + "-doors-open");
			foreach (var c in train.Cars) c.Doors[side].AnticipatedOpen = false;
			Next(side == 0 ? 211 : 99);
			return false;
		}

		/// <summary>What the kit takes out of the train's models is gone (the body's own copy of a panel, a painted backdrop).</summary>
		private static void RemovalCheck()
		{
			foreach (VrCabLift.Removal r in VrCabLift.Removals)
			{
				int left = VrCabLift.Left(r);
				Check(r.Triangles > 0 && left == 0, r.Name + " is out (" + r.Triangles + " triangle(s) taken out, " + left + " left).");
			}
			// and what's painted out of a photo isn't shown anywhere any more (VrCover)
			foreach (VrCover.Made c in VrCover.All) Check(c.Painted > 0 && c.Left == 0 && System.IO.File.Exists(c.Picture), c.Name + " is painted out of " + c.Photo + " (" + c.Painted + " triangle(s), " + c.Left + " still show it).");
		}

		/// <summary>Every car's floor is at the same height, and the driver's cab is part of where you can walk: from by the
		/// driver's seat back to the car's other end (DESIGN §17.42: the R211A's).</summary>
		private static void WalkMapChecks(TrainBase train)
		{
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			double lo = double.MaxValue, hi = double.MinValue;
			int low = 0, high = 0;
			List<int> cars = new List<int>();
			for (int c = 0; c < train.Cars.Length; c++) if (!VrWalk.Truck(train, c)) cars.Add(c);
			foreach (int c in cars)
			{
				double f = VrWalk.Wait(train, c).Floor;
				if (f < lo) { lo = f; low = c; }
				if (f > hi) { hi = f; high = c; }
			}
			Check(lo > 1.0 && hi < 1.3, "the floors are where a subway car's are (" + lo.ToString("0.00", inv) + " to " + hi.ToString("0.00", inv) + " m over the rails).");
			Check(hi - lo < 0.05, "you stand at the same height in every car: floors from " + lo.ToString("0.00", inv) + " m (car " + (low + 1) + ") to " + hi.ToString("0.00", inv) + " m (car " + (high + 1) + ").");
			double emptiest = 0.0;
			foreach (int c in cars) emptiest = Math.Max(emptiest, VrWalk.FreeShare(VrWalk.Wait(train, c)));
			Check(emptiest < 0.7, "every car's walls and seats are on its floor map (at most " + (100.0 * emptiest).ToString("0", inv) + "% of a car's floor is free).");
			string shut = "";
			foreach (int c in cars)
			{
				if (VrWalk.Wait(train, c).Shut > 0) shut += " car " + (c + 1);
			}
			Check(shut.Length == 0, "no floor you could be standing on is closed off from the rest of its car" + (shut.Length == 0 ? "." : ":" + shut + "."));
			// round the poles at any speed: 2 mm to 15 mm a frame, from a few places across the aisle
			int walks = 0;
			string held = "";
			foreach (int c in cars)
			{
				VrWalk.Map w = VrWalk.Wait(train, c);
				double from = 0.6 * w.FrontEnd, to = -0.6 * w.BackEnd;
				foreach (double x in new[] { -0.1, 0.0, 0.04, 0.1 })
				{
					if (!w.Free(x, from)) continue;
					foreach (double step in new[] { 0.002, 0.005, 0.015 })
					{
						walks++;
						double z = VrWalk.WalkBack(w, x, from, to, step);
						if (z > to && held.Length < 120) held += string.Format(inv, " car {0} at z {1:0.00} ({2:0} mm a step)", c + 1, z, step * 1000);
					}
				}
			}
			Check(held.Length == 0 && walks > 0, "a gentle push on the stick takes you round the poles in every car (" + walks + " walks)" + (held.Length == 0 ? "." : ": held up in" + held + "."));
			int cab = train.DriverCar;
			Vector3 eye = train.Cars[cab].Driver;
			if (VrWalk.Truck(train, cab))
			{
				// (the driver's "car" is only the truck under the cab's body)
				cab = VrWalk.Next(train, cab, 1);
				eye = VrWalk.ToCar(train.Cars[cab], VrWalk.FromCar(train.Cars[train.DriverCar], eye));
			}
			VrWalk.Map m = VrWalk.Wait(train, cab);
			bool walk = VrWalk.Reaches(m, eye.X, eye.Z, VrFlatCab.Flat ? 5.0 : 1.0, -1, out string why); // (a flat cab's seat can be outside the car: VrWalk.IntoCar)
			Check(walk, "you can walk from the driver's cab down the car and back" + (walk ? "." : ": " + why + "."));
			if (VrConductor.Active)
			{
				VrWalk.Map own = VrWalk.Wait(train, VrConductor.Car);
				Vector3 at = conductorPost;
				VrWalk.SaveMap(own, System.IO.Path.Combine(System.IO.Path.Combine(Program.FileSystem.SettingsFolder, "VrSelfTest"), "walkmap-conductor.png"), at);
				bool front = at.Z < 0.0; // the other end of the car
				bool ok = VrWalk.Reaches(own, at.X, at.Z, 0.8, front ? 1 : -1, out string stuck);
				Check(ok, "you can walk from the conductor's post down the car and back" + (ok ? "." : ": " + stuck + "."));
			}
		}

		/// <summary>Where you stand at the conductor's post (its car's frame).</summary>
		private static Vector3 conductorPost;

		/// <summary>Every door button on the conductor's panels works the cars on its own side of you as you face the panel,
		/// and the doors on that panel's wall ("if i press the left doors button it opens the right", 2026-12-23).</summary>
		private static void DoorSideChecks(TrainBase train)
		{
			CarBase own = train.Cars[VrConductor.Car];
			for (int p = 0; p < VrConductor.Panels.Count; p++)
			{
				string name = VrConductor.Panels[p].Name;
				if (!VrConductor.Keyhole(train, p, out Vector3 hole, out Vector3 inward, out _)) { Check(false, name + ": its keyhole is placed."); continue; }
				Vector3 h = VrWalk.ToCar(own, hole), into = VrWalk.ToCar(own, hole + inward) - h;
				Vector3 right = Vector3.Normalize(new Vector3(into.Z, 0.0, -into.X)); // up x into: your right, facing it
				int wall = into.X > 0.0 ? 1 : 0, buttons = 0, wrong = 0;
				string first = "";
				var doors = VrCabButtons.Buttons.FindAll(b => b.Def.Car >= 0 && b.Def.Lock == p && b.Def.Door != VrDoorPanel.Action.None && b.Def.Half != 0 && b.HaveLocal);
				foreach (var b in doors)
				{
					// its pair (the same kind of button) is the other column
					var other = doors.Find(o => o != b && o.Def.Door == b.Def.Door && o.Def.Half != b.Def.Half);
					if (other == null) continue;
					buttons++;
					bool rightColumn = Vector3.Dot(b.LocalFace - other.LocalFace, right) > 0.0;
					bool leftDoors = b.Def.Door == VrDoorPanel.Action.OpenLeft || b.Def.Door == VrDoorPanel.Action.CloseLeft || b.Def.Door == VrDoorPanel.Action.PartialLeft;
					bool bad = leftDoors != (wall == 0);
					for (int i = 0; i < train.Cars.Length; i++)
					{
						// is the middle of that car along to your right?
						double z = VrWalk.ToCar(own, VrWalk.FromCar(train.Cars[i], Vector3.Zero)).Z - h.Z;
						bool toRight = z * Math.Sign(right.Z) > 0.0;
						if (VrDoorPanel.InScope(i, VrConductor.Car, b.Def.Half, false) != (toRight == rightColumn)) bad = true;
					}
					if (bad)
					{
						wrong++;
						if (first.Length == 0) first = " " + b.Def.Name + " (" + b.Def.Door + ", " + (rightColumn ? "right" : "left") + " column)";
					}
				}
				Check(buttons >= 4 && wrong == 0, name + ", on the " + (wall == 0 ? "left" : "right") + " wall: every door button works the cars on its own side of you, and that wall's doors (" + (buttons - wrong) + " of " + buttons + (first.Length > 0 ? ";" + first : "") + ").");
			}
		}

		/// <summary>The route's VR file: what was read, the punch box's buttons pushed by a fingertip,
		/// a press refused with the train over the points, and the train taking the points it set (DESIGN §17.33).</summary>
		private static bool RouteStage(TrainBase train, double dt)
		{
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			var cam = Program.Renderer.Camera;
			VrRouteButtons.Update(null, cam.AbsolutePosition, dt);
			switch (stage)
			{
				case 200:
				{
					Check(VrRouteFile.Problems.Count == 0, "the route's VR file " + System.IO.Path.GetFileName(VrRouteFile.Source) + " reads without problems" +
					                                       (VrRouteFile.Problems.Count == 0 ? "." : ": " + string.Join("; ", VrRouteFile.Problems)));
					Check(VrRouteFile.Points.Count > 0 && VrRouteFile.PointsFound == VrRouteFile.Points.Count,
						"every <Points> is a switch of the route (" + VrRouteFile.PointsFound + " of " + VrRouteFile.Points.Count + ").");
					Check(VrRouteButtons.Items.Count == VrRouteFile.Interactables.Count, "every interactable is placed (" + VrRouteButtons.Items.Count + " of " + VrRouteFile.Interactables.Count + ").");
					int caps = 0, buttons = 0, onModel = 0, wantModel = 0;
					double worst = 0.0;
					foreach (var it in VrRouteButtons.Items)
					{
						foreach (var b in it.Buttons) { buttons++; if (b.Dark != null && (!b.Def.Lamp || b.Lit != null)) caps++; }
						if (it.Def.At.Object.Length > 0)
						{
							wantModel++;
							if (it.FromObject) onModel++;
							// the file's numbers alone put it where the route put its model (RouteBuilder writes both)
							var bare = new VrRouteFile.Place { Position = it.Def.At.Position, Rail = it.Def.At.Rail, X = it.Def.At.X, Y = it.Def.At.Y, Yaw = it.Def.At.Yaw };
							if (it.FromObject && VrRouteFile.PlaceOf(bare, out Vector3 o2, out Vector3 x2, out _, out _, out _))
							{
								worst = Math.Max(worst, (o2 - it.O).Norm());
								worst = Math.Max(worst, (x2 - it.X).Norm());
							}
						}
					}
					Check(caps == buttons && buttons > 0, "every route button has its cap (" + caps + " of " + buttons + ").");
					Check(onModel == wantModel, "every interactable sits on its own model on the route (" + onModel + " of " + wantModel + ").");
					if (onModel > 0) Check(worst < 0.05, "the VR file's place numbers agree with where the route put the model (" + (1000 * worst).ToString("0", inv) + " mm apart at most).");
					// conductor's boards: the listed ones in, any found by file name at the same place out
					var boards = Program.CurrentRoute.ConductorBoards;
					int close = 0;
					for (int i = 0; i < boards.Count; i++)
						for (int j = i + 1; j < boards.Count; j++)
							if ((boards[i].Position - boards[j].Position).Norm() < 2.0) close++;
					if (VrRouteFile.Boards.Count > 0)
					{
						Check(VrRouteFile.BoardsAdded == VrRouteFile.Boards.Count && close == 0,
							"the VR file's " + VrRouteFile.Boards.Count + " conductor's board(s) are in, none twice (" + VrRouteFile.BoardsDropped + " found by file name dropped as the same; " + boards.Count + " in all).");
						// a listed board whose model the route places, and which is found by its file name, is the same board
						int same = 0;
						foreach (var b in VrRouteFile.Boards)
							if (b.Object.Length > 0 && RouteManager2.ConductorBoard.IsBoardFile(b.Object) && Program.CurrentRoute.VrPlacedObjects.Exists(v => v.File == b.Object && Math.Abs(v.TrackPosition - b.Position) < 30.0)) same++;
						if (same > 0) Check(VrRouteFile.BoardsDropped >= same, "the " + same + " listed board(s) the route also places by file name are counted once (" + VrRouteFile.BoardsDropped + " dropped).");
					}
					// the first button that sets points reverse, and one that sets the same points back
					routeReverse = routeNormal = null;
					foreach (var it in VrRouteButtons.Items)
						foreach (var b in it.Buttons)
							foreach (var a in b.Def.Actions)
								if (a.Kind == VrRouteFile.ActionKind.SetPoints && a.Reverse && routeReverse == null) routeReverse = b;
					if (routeReverse == null) { Log("no button sets points reverse: the press tests are skipped."); Next(99); return false; }
					string pointsName = routeReverse.Def.Actions.Find(a => a.Kind == VrRouteFile.ActionKind.SetPoints && a.Reverse).Name;
					foreach (var it in VrRouteButtons.Items)
						foreach (var b in it.Buttons)
							if (routeNormal == null && b.Def.Actions.Exists(a => a.Kind == VrRouteFile.ActionKind.SetPoints && !a.Reverse && string.Equals(a.Name, pointsName, StringComparison.OrdinalIgnoreCase))) routeNormal = b;
					Guid g = VrRouteFile.FindSwitch(pointsName, null);
					routePoints = g != Guid.Empty ? Program.CurrentRoute.Switches[g] : null;
					if (routePoints == null) { Check(false, "points " + pointsName + " found."); Next(99); return false; }
					routeBranch = VrRouteFile.RailFor(routePoints, true, VrRouteFile.PointsNamed(pointsName));
					Log("points " + pointsName + " at " + routePoints.TrackPosition.ToString("0", inv) + " m, rail " + routePoints.ToeRail + ", branch rail " + routeBranch + ", set to rail " + routePoints.CurrentlySetTrack + "; pushing button " + routeReverse.Def.Label + " of " + routeReverse.Owner.Def.Name + ".");
					// how far it is out of the cab window
					var dc = train.Cars[train.DriverCar];
					Vector3 local = VrWalk.ToCar(dc, routeReverse.Face);
					double half = dc.Width > 0.5 ? 0.5 * dc.Width : 1.35;
					Log("button " + routeReverse.Def.Label + " is " + (Math.Abs(local.X) - half).ToString("0.00", inv) + " m out from the cab's side (a hand reaches 0.75 m out of the window), " +
					    local.Y.ToString("0.00", inv) + " m up, " + (local.Z - dc.Driver.Z).ToString("0.00", inv) + " m ahead of the driver's eye.");
					View(train, train.DriverCar, OutOfWindow(dc, local), local - OutOfWindow(dc, local), "punchbox");
					routePressesBefore = routeReverse.Presses;
					routePhase = 0; routeT = 0.0;
					Next(201);
					return false;
				}
				case 201:
					if (RoutePush(routeReverse, dt))
					{
						VrRouteButtons.FakeTip = null;
						Check(routeReverse.Presses == routePressesBefore + 1, "a fingertip pushed in through button " + routeReverse.Def.Label + "'s face fires it once (" + (routeReverse.Presses - routePressesBefore) + ").");
						Check(routePoints.CurrentlySetTrack == routeBranch, "it sets points " + routePoints.Name + " reverse (to rail " + routePoints.CurrentlySetTrack + ").");
						if (routeReverse.Def.Lamp) Check(routeReverse.LampOn, "button " + routeReverse.Def.Label + "'s lamp is lit while its route is set.");
						if (routeNormal != null && routeNormal.Def.Lamp) Check(!routeNormal.LampOn, "button " + routeNormal.Def.Label + "'s lamp is dark (its route isn't set).");
						bool hasMessage = routeReverse.Def.Actions.Exists(a => a.Kind == VrRouteFile.ActionKind.Message);
						if (hasMessage) Check(VrRouteButtons.SignShown && VrRouteButtons.LastSign.Length > 0, "its message shows over the box (\"" + VrRouteButtons.LastSign + "\").");
						{
							var dc = train.Cars[train.DriverCar];
							Vector3 at = VrWalk.ToCar(dc, routeReverse.Face), eye = OutOfWindow(dc, at);
							View(train, train.DriverCar, eye, at - eye, "punchbox-set");
						}
						if (routeNormal != null) { routePressesBefore = routeNormal.Presses; Next(202); }
						else Next(203);
					}
					return false;
				case 202:
					if (RoutePush(routeNormal, dt))
					{
						VrRouteButtons.FakeTip = null;
						Check(routeNormal.Presses == routePressesBefore + 1 && routePoints.CurrentlySetTrack == routePoints.ToeRail,
							"button " + routeNormal.Def.Label + " sets points " + routePoints.Name + " back to normal (rail " + routePoints.CurrentlySetTrack + ").");
						if (routeNormal.Def.Lamp) Check(routeNormal.LampOn && !routeReverse.LampOn, "now its lamp is lit and button " + routeReverse.Def.Label + "'s is dark.");
						routePressesBefore = routeReverse.Presses;
						Next(203);
					}
					return false;
				case 203:
					if (RoutePush(routeReverse, dt))
					{
						VrRouteButtons.FakeTip = null;
						Check(routePoints.CurrentlySetTrack == routeBranch, "points " + routePoints.Name + " are reverse again (rail " + routePoints.CurrentlySetTrack + ").");
						routeRefusedBefore = VrRouteButtons.Refused;
						routeMoved = 0.0;
						Next(204);
					}
					return false;
				case 204:
					// on to the points: until a car stands over them, then the other button can't move them
					if (Math.Abs(train.Cars[0].FrontAxle.Follower.TrackPosition - routePoints.TrackPosition) > 0.0 && train.Cars[0].FrontAxle.Follower.TrackPosition < routePoints.TrackPosition + 25.0)
					{
						MoveTrain(train, 2.0);
						return false;
					}
					if (routeNormal == null) { Next(205); return false; }
					if (RoutePush(routeNormal, dt))
					{
						VrRouteButtons.FakeTip = null;
						Check(VrRouteButtons.Refused == routeRefusedBefore + 1 && routePoints.CurrentlySetTrack == routeBranch,
							"with the train over points " + routePoints.Name + ", button " + routeNormal.Def.Label + " does nothing (" + VrRouteButtons.LastRefusal + "; still rail " + routePoints.CurrentlySetTrack + ").");
						Check(VrRouteButtons.LastSign.StartsWith("Not set", StringComparison.Ordinal), "the sign over the box says why (\"" + VrRouteButtons.LastSign + "\").");
						Next(205);
					}
					return false;
				case 205:
				{
					// on past the points: every car takes the rail they were set to
					double rearMost = double.MaxValue;
					foreach (var c in train.Cars) rearMost = Math.Min(rearMost, Math.Min(c.RearAxle.Follower.TrackPosition, c.FrontAxle.Follower.TrackPosition));
					if (rearMost < routePoints.TrackPosition + 30.0)
					{
						MoveTrain(train, 2.0);
						return false;
					}
					int on = 0;
					var tracks = new System.Text.StringBuilder();
					foreach (var c in train.Cars)
					{
						if (c.FrontAxle.Follower.TrackIndex == routeBranch && c.RearAxle.Follower.TrackIndex == routeBranch) on++;
						tracks.Append(c.FrontAxle.Follower.TrackIndex).Append(' ');
					}
					var front = train.Cars[0].FrontAxle.Follower;
					Log("after the points: front axle at " + front.TrackPosition.ToString("0", inv) + " m on rail " + front.TrackIndex + ", world " + front.WorldPosition + "; cars' rails: " + tracks.ToString().Trim() + ".");
					Check(on == train.Cars.Length, "the train runs onto rail " + routeBranch + " through points " + routePoints.Name + " set reverse (" + on + " of " + train.Cars.Length + " cars on it).");
					{
						var dc = train.Cars[train.DriverCar];
						View(train, train.DriverCar, dc.Driver, new Vector3(0, -0.1, 1), "after-points");
					}
					Next(99);
					return false;
				}
			}
			return false;
		}

		/// <summary>A head leaning out of the driver's side window, towards something outside (car frame).</summary>
		private static Vector3 OutOfWindow(CarBase dc, Vector3 toward)
		{
			double half = dc.Width > 0.5 ? 0.5 * dc.Width : 1.35;
			double s = toward.X < 0 ? -1.0 : 1.0;
			return new Vector3(s * (half + 0.22), dc.Driver.Y + 0.05, dc.Driver.Z - 0.45);
		}

		/// <summary>A fake fingertip in through the button's face past the click, held, then out.</summary>
		private static bool RoutePush(VrRouteButtons.Button b, double dt)
		{
			routeT += dt;
			double a;
			switch (routePhase)
			{
				case 0:
					a = -0.02;
					if (routeT > 0.08) { routePhase = 1; routeT = 0; }
					break;
				case 1:
					a = Math.Min(-0.02 + routeT * 0.15, VrRouteButtons.Travel + 0.002);
					if (a >= VrRouteButtons.Travel + 0.002 && routeT > 0.3) { routePhase = 2; routeT = 0; }
					break;
				default:
					a = -0.02;
					if (routeT > 0.15) { routePhase = 0; routeT = 0; VrRouteButtons.FakeTip = b.Face + b.Push * a; return true; }
					break;
			}
			VrRouteButtons.FakeTip = b.Face + b.Push * a;
			return false;
		}

		/// <summary>Moves the whole train on along the track (its axles' events fire, so it takes points as set).</summary>
		private static void MoveTrain(TrainBase train, double by)
		{
			foreach (var c in train.Cars)
			{
				c.Move(by);
				// (leaning as the track there does, as the game sees to in every step; without it a car's own axes went askew)
				c.UpdateTopplingCantAndSpring(0.0);
				c.FrontBogie.UpdateTopplingCantAndSpring();
				c.RearBogie.UpdateTopplingCantAndSpring();
			}
			routeMoved += by;
		}

		// ---- driver + AI conductor (DESIGN-LOG §17.34) ----

		private static VrCabButtons.Button aiDoor, aiBuzzer;
		private static int aiPushes, aiStation, aiOpensBefore;
		private static bool aiOpenAtStart;
		private static double aiOpenedT;

		/// <summary>You drive, the AI is the conductor: the driver's door buttons do nothing and no key is on the belt; at the
		/// start station the conductor opens the doors, closes them when it's time, buzzes the ready signal, takes one buzz as
		/// no answer and the right number as the answer.</summary>
		private static bool AiConductorStage(TrainBase train, double dt)
		{
			var cam = Program.Renderer.Camera;
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			VrCabButtons.Update(null, true, dt);
			if (VrCabButtons.FakeTip == null) { VrCabButtons.FakeTipCar = null; VrCabButtons.FakeTip = cam.AbsolutePosition; }
			if (stage >= 172) VrAiConductor.Update(train, dt); // not before: the driver's door button is pushed first
			frames++;
			bool anyOpen = DoorsOpen(train, 0) || DoorsOpen(train, 1);
			switch (stage)
			{
				case 170:
					if (frames == 1)
					{
						if (!VrConductor.Configured)
						{
							Log("this train's vr.xml has no conductor: driver + AI conductor can't be tested on it.");
							Next(99);
							return false;
						}
						Check(VrAiConductor.Active, "driver + AI conductor on (the conductor in car " + (VrConductor.Car + 1) + ", signal " + VrConductor.SignalCount + " buzzes).");
						Check(train.AI == null, "you drive: no AI on the handle.");
						Check(!VrKey.InUse, "no door key on your belt (the doors are the conductor's).");
						aiBuzzer = VrCabButtons.Buttons.Find(b => VrAiConductor.IsBuzzer(b.Def));
						// a door button of the driver's: CLOSE on an open side (OpenBVE opens the doors at the start station), else OPEN
						aiOpenAtStart = anyOpen;
						int openSideNow = DoorsOpen(train, 0) ? 0 : 1;
						VrDoorPanel.Action want = anyOpen ? (openSideNow == 0 ? VrDoorPanel.Action.CloseLeft : VrDoorPanel.Action.CloseRight) : VrDoorPanel.Action.OpenLeft;
						aiDoor = VrCabButtons.Buttons.Find(b => b.Def.Car < 0 && b.Def.Door == want);
						Check(aiBuzzer != null, "the cab has a buzzer to answer the conductor" + (aiBuzzer != null ? " (" + aiBuzzer.Def.Name + ")." : "."));
						Log("the doors start " + (anyOpen ? "open (OpenBVE opens them at the start station)" : "shut") + ".");
					}
					if (t > 0.3) Next(aiDoor != null && aiDoor.Placed ? 171 : 172);
					return false;
				case 171:
					if (Push(aiDoor, dt))
					{
						Check(anyOpen == aiOpenAtStart && VrDoorPanel.Opens == 0 && !VrDoorPanel.Closing(0) && !VrDoorPanel.Closing(1),
							"the driver's " + aiDoor.Def.Name + " (" + aiDoor.Def.Door + ") does nothing: the doors are the conductor's.");
						Next(172);
					}
					return false;
				case 172:
					if (VrAiConductor.State == VrAiConductor.Phase.DoorsOpen && anyOpen && t > 0.5)
					{
						RouteManager2.Stations.RouteStation st = Program.CurrentRoute.Stations[train.Station];
						bool sides = (!st.OpenLeftDoors || DoorsOpen(train, 0)) && (!st.OpenRightDoors || DoorsOpen(train, 1));
						Check(sides && VrAiConductor.Opens + VrAiConductor.TakenOver == 1, string.Format(inv, "the conductor has the doors at {0} ({1}; the platform's side(s) open: {2}).",
							st.Name, VrAiConductor.TakenOver == 1 ? "open from the start, taken over" : "opened " + t.ToString("0.0", inv) + " s after the stop", sides));
						// hurry the dwell: time to go in 2 s
						train.StationDepartureTime = Program.CurrentRoute.SecondsSinceMidnight + 2.0;
						Next(173);
					}
					else if (t > 20.0)
					{
						Check(false, "the conductor opens the doors at the start station (state " + VrAiConductor.State + ", station " + train.Station + ", " + train.StationState +
						             string.Format(inv, ", {0:0.00} m from the stop", train.StationDistanceToStopPoint) + ").");
						Next(99);
					}
					return false;
				case 173:
					if (VrAiConductor.State == VrAiConductor.Phase.Waiting)
					{
						Check(VrAiConductor.Closes == 1 && !anyOpen, "the conductor closes the doors when it's time (" + VrDoorPanel.Closes + " close(s) on the panel).");
						Check(VrAiConductor.ConductorBuzzes == VrConductor.SignalCount, "then gives the ready signal: " + VrAiConductor.ConductorBuzzes + " long buzz(es).");
						Check(VrConductor.BuzzStart != null, "the buzzer has the train's own sound.");
						Next(177);
					}
					else if (t > 45.0)
					{
						Check(false, "the doors close and the conductor signals (state " + VrAiConductor.State + ", doors " + (anyOpen ? "open" : "shut") + ").");
						Next(99);
					}
					return false;
				case 177:
					// jumped to this same station while it waits: the doors open again, and it shuts them and signals once more
					// (they stayed open for good: DESIGN §17.44)
					if (frames == 1)
					{
						aiOpenedT = -1.0;
						train.Jump(train.Station, 0);
						return false;
					}
					if (VrAiConductor.State == VrAiConductor.Phase.DoorsOpen && aiOpenedT < 0.0)
					{
						aiOpenedT = t;
						train.StationDepartureTime = Program.CurrentRoute.SecondsSinceMidnight + 2.0;
					}
					if (VrAiConductor.State == VrAiConductor.Phase.Waiting && aiOpenedT >= 0.0 || t > 60.0)
					{
						Check(aiOpenedT >= 0.0 && VrAiConductor.State == VrAiConductor.Phase.Waiting && !anyOpen && VrAiConductor.Closes == 2 && VrAiConductor.ConductorBuzzes == 2 * VrConductor.SignalCount,
							string.Format(inv, "jumped to the same station, its doors open again, and it shuts them and signals once more ({0}, doors {1}, shut {2} times, {3} buzzes, {4:0} s).",
								VrAiConductor.State, anyOpen ? "open" : "shut", VrAiConductor.Closes, VrAiConductor.ConductorBuzzes, t));
						Next(aiBuzzer != null && aiBuzzer.Placed ? 174 : 99);
					}
					return false;
				case 174:
					// one buzz isn't the answer
					if (aiPushes < 1)
					{
						if (Push(aiBuzzer, dt)) aiPushes++;
						return false;
					}
					if (t > 3.0)
					{
						Check(VrAiConductor.State == VrAiConductor.Phase.Waiting && VrAiConductor.DriverBuzzes == 1, "one buzz isn't the answer: the conductor still waits (" + VrAiConductor.State + ").");
						aiPushes = 0;
						Next(175);
					}
					return false;
				case 175:
					// the answer: as many buzzes as the signal
					if (aiPushes < VrConductor.SignalCount)
					{
						if (Push(aiBuzzer, dt)) aiPushes++;
						return false;
					}
					if (VrAiConductor.State == VrAiConductor.Phase.Clear || t > 6.0)
					{
						Check(VrAiConductor.State == VrAiConductor.Phase.Clear && VrAiConductor.Answers == 1,
							"buzzing back " + VrConductor.SignalCount + " times answers: the train may go (" + VrAiConductor.State + ", " + VrAiConductor.DriverBuzzes + " buzzes in all).");
						Check(VrAiConductor.Violations == 0, "nothing logged against the driver (" + VrAiConductor.Violations + ").");
						Next(176);
					}
					return false;
				case 176:
					// an arrival: jump to the next station the train stops at and shut the doors the jump opens, so the train
					// stands at the stop with its doors shut, as when you've just stopped there
					if (frames == 1)
					{
						aiStation = -1;
						for (int i = train.Station + 1; i < Program.CurrentRoute.Stations.Length && aiStation < 0; i++)
						{
							RouteManager2.Stations.RouteStation s = Program.CurrentRoute.Stations[i];
							if (!s.Dummy && s.StopsHere(train) && (s.OpenLeftDoors || s.OpenRightDoors) && s.GetStopIndex(train) >= 0 && s.Type == OpenBveApi.Runtime.StationType.Normal) aiStation = i;
						}
						if (aiStation < 0) { Log("no next station to arrive at."); Next(99); return false; }
						train.Jump(aiStation, 0);
						train.CloseDoors(true, true);
						aiOpensBefore = VrAiConductor.Opens;
						aiOpenedT = -1.0;
						return false;
					}
					if (VrAiConductor.State == VrAiConductor.Phase.DoorsOpen && aiOpenedT < 0.0) aiOpenedT = t;
					if (aiOpenedT >= 0.0 && (train.StationState == OpenBveApi.Trains.TrainStopState.Boarding || t > aiOpenedT + 6.0))
					{
						RouteManager2.Stations.RouteStation st = Program.CurrentRoute.Stations[aiStation];
						bool sides = (!st.OpenLeftDoors || DoorsOpen(train, 0)) && (!st.OpenRightDoors || DoorsOpen(train, 1));
						Check(VrAiConductor.Opens == aiOpensBefore + 1 && sides && aiOpenedT >= VrAiConductor.BerthDelay,
							string.Format(inv, "arriving at {0} with the doors shut, the conductor opens them {1:0.0} s after the stop, on the platform's side(s): {2}.", st.Name, aiOpenedT, sides));
						Check(train.StationState == OpenBveApi.Trains.TrainStopState.Boarding, "OpenBVE counts it as the stop (" + train.StationState + ").");
						Next(99);
					}
					else if (t > 15.0)
					{
						Check(false, "the conductor opens the doors on arriving (state " + VrAiConductor.State + ", station " + train.Station + ", " + train.StationState +
						             string.Format(inv, ", {0:0.00} m from the stop", train.StationDistanceToStopPoint) + ").");
						Next(99);
					}
					return false;
				default:
					Next(99);
					return false;
			}
		}

		private static void Next(int s)
		{
			stage = s;
			t = 0;
			frames = 0;
			fresh = true;
		}

		/// <summary>The stage has only just begun: its first frame.</summary>
		private static bool fresh;

		private static int Screen(TrainBase train) =>
			train.Cars[train.DriverCar].CarSections.TryGetValue(CarSectionType.Interior, out CarSection cab) ? cab.CurrentAdditionalGroup : -99;

		/// <summary>Checks every zone on the screen on show, then picks one that jumps to another screen.</summary>
		private static bool PickZone(TrainBase train)
		{
			if (train == null || !train.Cars[train.DriverCar].CarSections.TryGetValue(CarSectionType.Interior, out CarSection cab) || cab.Groups == null)
			{
				Skip("touch (no cab)");
				return false;
			}
			int add = cab.CurrentAdditionalGroup + 1;
			TouchElement[] zones = add >= 0 && add < cab.Groups.Length ? cab.Groups[add].TouchElements : null;
			int total = 0;
			foreach (ElementsGroup g in cab.Groups) total += g?.TouchElements?.Length ?? 0;
			Log("cab has " + cab.Groups.Length + " screens/groups, " + total + " touch zones; screen on show " + cab.CurrentAdditionalGroup + " has " + (zones?.Length ?? 0) + ".");
			if (zones == null || zones.Length == 0)
			{
				Skip("touch (nothing on this cab's screens to press)");
				return false;
			}
			screenBefore = cab.CurrentAdditionalGroup;
			int hit = 0, own = 0;
			foreach (TouchElement z in zones)
			{
				Vector3 c = Centre(z);
				if (VrCabTouch.Inside(z, c, 0) >= 0) hit++;
				// at its own middle, no other zone is nearer
				TouchElement best = null;
				double bestDistance = double.MaxValue;
				foreach (TouchElement other in zones)
				{
					double d = VrCabTouch.Inside(other, c, 0);
					if (d >= 0 && d < bestDistance) { bestDistance = d; best = other; }
				}
				if (best == z) own++;
				if (zone == null && z.JumpScreenIndex != screenBefore) zone = z;
			}
			Check(hit == zones.Length, hit + " of " + zones.Length + " zones hit at their middle.");
			Check(own == zones.Length, own + " of " + zones.Length + " zones are the nearest at their own middle.");
			Vector3 first = Centre(zones[0]);
			Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "zone 0 middle at {0:0.000}, {1:0.000}, {2:0.000}; camera at {3:0.000}, {4:0.000}, {5:0.000}.",
				first.X, first.Y, first.Z, Program.Renderer.Camera.AbsolutePosition.X, Program.Renderer.Camera.AbsolutePosition.Y, Program.Renderer.Camera.AbsolutePosition.Z));
			if (zone == null)
			{
				Skip("a press on the cab's screen (none on the one on show leads to another)");
				return false;
			}
			centre = Centre(zone);
			far = centre + (Program.Renderer.Camera.AbsolutePosition - centre) * 0.5;
			Log("pressing zone " + Array.IndexOf(zones, zone) + " (jumps to screen " + zone.JumpScreenIndex + ").");
			return true;
		}

		private static Matrix4D M(TouchElement z) => z.Element.internalObject.Rotate * z.Element.internalObject.Translation;
		internal static Vector3 Centre(TouchElement z) => VrCabTouch.ModelToWorld(M(z), Vector3.Zero);

		/// <summary>A point just past the zone's widest edge, level with the screen.</summary>
		internal static Vector3 SideOf(TouchElement z)
		{
			VertexTemplate[] v = z.Element.internalObject.Prototype.Mesh.Vertices;
			double sx = 0;
			foreach (VertexTemplate p in v) sx = Math.Max(sx, Math.Abs(p.Coordinates.X));
			return VrCabTouch.ModelToWorld(M(z), new Vector3(sx + 0.02, 0, 0));
		}

		/// <summary>A point 6 cm out from the zone, square to the glass. (It was towards the driver's head. That's over the display on the R142s: the
		/// finger came down along the glass, over the buttons above.)</summary>
		internal static Vector3 FrontOf(TouchElement z)
		{
			TrainBase train = TrainManager.PlayerTrain;
			var car = train.Cars[train.DriverCar];
			return Glass(train, out _, out Vector3 facing) ? VrWalk.FromCar(car, VrWalk.ToCar(car, Centre(z)) + 0.06 * facing)
				: Centre(z) + 0.06 * Vector3.Normalize(Program.Renderer.Camera.AbsolutePosition - Centre(z));
		}
	}
}
