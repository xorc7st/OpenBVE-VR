// OpenBVE VR: the yellow reach board (DESIGN §17.33, docs/route-vr-xml.md "Reaching").
//
// A punch box by the line can stand further from the cab window than an arm reaches. Every cab has a yellow board, 1 m
// long (its far end 0.9 m past your fist, as route-vr-xml.md counts it), hanging on the wall by the driver's side
// window, under it (in conductor mode, under the conductor's panel):
//   - grip near its handle with either hand to take it; you hold it like a bat, the board out past your thumb (the grip
//     pose's -z);
//   - while you hold it, its far end presses the route's buttons (VrRouteButtons) just as a fingertip does. It doesn't
//     press the cab's own buttons;
//   - let go and it goes back on its hook.
// A kit's vr.xml may say where it hangs: <ReachBoard position="x,y,z" yaw="deg" conductor="x,y,z" conductoryaw="deg" />,
// the place of its handle in the driver's car (or the conductor's car), the board hanging down from it flat against a
// side wall (yaw turns it about the car's up).
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using LibRender2;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveVr;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrReachBoard
	{
		/// <summary>The board's length, how far its handle end runs back past the fist, its width and thickness (m); how near
		/// the handle a gripping hand takes it.</summary>
		internal const double Length = 1.0, Handle = 0.10, Width = 0.10, Thickness = 0.012, GrabReach = 0.15;
		private const double GripOn = 0.6, GripOff = 0.35;

		/// <summary>Who holds it: -1 on its hook, 0 left hand, 1 right hand, 2 the self-test's fake hand.</summary>
		internal static int Holder = -1;
		/// <summary>The car it hangs in, and where in that car (its handle; the way the board hangs; its width).</summary>
		internal static int Car = -1;
		internal static Vector3 HangAt, HangAlong = new Vector3(0, -1, 0), HangWidth = new Vector3(0, 0, 1);
		internal static bool Built;
		/// <summary>Where it was last put (world): the fist, the way it points, its far end.</summary>
		internal static Vector3 Grip, Along, Tip;
		internal static int Grabs;
		/// <summary>From the kit, if it says (else null).</summary>
		internal static string HangFrom = "";

		/// <summary>Self-test: a fake hand holding it (world).</summary>
		internal struct FakeHold
		{
			internal Vector3 Grip, Along, Width;
		}
		internal static FakeHold? Fake;

		private static Vector3? kitPosition, kitConductor;
		private static double kitYaw, kitConductorYaw;
		private static ObjectState state;
		private static bool shown;
		private static TrainBase builtFor;
		private static readonly bool[] gripping = new bool[2];

		/// <summary>Before a train's kit is read.</summary>
		internal static void ResetKit()
		{
			kitPosition = kitConductor = null;
			kitYaw = kitConductorYaw = 0.0;
		}

		/// <summary>vr.xml &lt;ReachBoard&gt;.</summary>
		internal static void Configure(XmlElement e)
		{
			if (e.HasAttribute("position")) kitPosition = VrCabKit.Vec(e, "position", Vector3.Zero);
			if (e.HasAttribute("conductor")) kitConductor = VrCabKit.Vec(e, "conductor", Vector3.Zero);
			kitYaw = VrRouteFile.Num(e, "yaw", 0.0) * Math.PI / 180.0;
			kitConductorYaw = VrRouteFile.Num(e, "conductoryaw", 0.0) * Math.PI / 180.0;
		}

		internal static void Reset()
		{
			if (shown && state != null) Program.Renderer.VisibleObjects.HideObject(state);
			shown = false;
			Built = false;
			Holder = -1;
			Car = -1;
			Grabs = 0;
			gripping[0] = gripping[1] = false;
			builtFor = null;
		}

		/// <summary>At load (the GL thread, after the kit): the board on its hook in this train's cab, or at the conductor's post.</summary>
		internal static void Build(TrainBase train)
		{
			if (train == builtFor && Built) return;
			Reset();
			builtFor = train;
			if (train?.Cars == null || train.Cars.Length == 0) return;
			if (VrConductor.Active && VrConductor.Car >= 0 && VrConductor.Car < train.Cars.Length)
			{
				Car = VrConductor.Car;
				CarBase c = train.Cars[Car];
				if (kitConductor != null)
				{
					HangAt = kitConductor.Value;
					HangAlong = new Vector3(0, -1, 0);
					HangWidth = new Vector3(Math.Sin(kitConductorYaw), 0.0, Math.Cos(kitConductorYaw));
					HangFrom = "the kit's place in the conductor's car";
				}
				else if (VrConductor.Panels.Count > 0)
				{
					// on the conductor's panel's pillar, under the panel: beside it are the door and the window, which it mustn't hide
					VrConductor.Post p = VrConductor.Panels[0];
					Vector3 up = Vector3.Normalize(p.Up), into = Vector3.Normalize(p.In);
					// its width along the wall
					Vector3 along = Vector3.Normalize(Vector3.Cross(up, into));
					HangAt = p.Hole - up * 0.40 - into * 0.03;
					// the hole is in the panel part's own coordinates: a cab placed by its `position` (the R211A's, 9.2 m along
					// the car) puts it elsewhere in the car (DESIGN §17.41)
					if (p.Part?.States != null && p.Part.States.Length > 0) HangAt = VrCabTouch.ModelToWorld(p.Part.States[0].Translation, HangAt);
					HangAlong = -up;
					HangWidth = along;
					HangFrom = "the conductor's pillar, under the panel";
				}
				else
				{
					double half = c.Width > 0.5 ? 0.5 * c.Width : 1.35;
					HangAt = new Vector3(half - 0.10, 2.2, 0.0);
					HangFrom = "the conductor's car's right wall";
				}
			}
			else
			{
				Car = train.DriverCar;
				CarBase c = train.Cars[Car];
				if (kitPosition != null)
				{
					HangAt = kitPosition.Value;
					HangAlong = new Vector3(0, -1, 0);
					HangWidth = new Vector3(Math.Sin(kitYaw), 0.0, Math.Cos(kitYaw));
					HangFrom = "the kit's place";
				}
				else
				{
					// on the wall under the driver's side window, just behind the driver, its handle at about chest height
					Vector3 d = c.Driver;
					double s = d.X < -0.05 ? -1.0 : 1.0;
					double half = c.Width > 0.5 ? 0.5 * c.Width : 1.35;
					HangAt = new Vector3(s * (half - 0.10), d.Y - 0.45, d.Z - 0.30);
					HangAlong = new Vector3(0, -1, 0);
					HangWidth = new Vector3(0, 0, 1);
					HangFrom = "the driver's " + (s > 0 ? "right" : "left") + " wall";
				}
			}
			state = Load();
			Built = state != null;
			Log(string.Format(CultureInfo.InvariantCulture, "the yellow reach board hangs in car {0} on {1}, its handle at {2:0.00}, {3:0.00}, {4:0.00}{5}.",
				Car, HangFrom, HangAt.X, HangAt.Y, HangAt.Z, Built ? "" : " (its model couldn't be loaded: no board)"));
		}

		private static ObjectState Load()
		{
			string folder = Path.Combine(Path.GetTempPath(), "OpenBveVr");
			Directory.CreateDirectory(folder);
			string file = Path.Combine(folder, "reach-board.csv");
			StringBuilder sb = new StringBuilder();
			sb.Append("; OpenBVE VR: the yellow reach board (VrReachBoard). Origin at the fist, z along the board to its far end, x across it.\n");
			double w = 0.5 * Width, t = 0.5 * Thickness;
			// the handle: black, round the fist (from the near end, 0.12 m)
			double z0 = -Handle, z1 = -Handle + 0.12, z2 = Length - Handle - 0.03, z3 = Length - Handle;
			Box(sb, 0.0, 0.0, 0.5 * (z0 + z1), 0.6 * w, t * 1.6, 0.5 * (z1 - z0), "28,28,30");
			// the board: yellow
			Box(sb, 0.0, 0.0, 0.5 * (z1 + z2), w, t, 0.5 * (z2 - z1), "250,206,22");
			// a black band at the far end, the end that presses
			Box(sb, 0.0, 0.0, 0.5 * (z2 + z3), w * 1.02, t * 1.15, 0.5 * (z3 - z2), "20,20,20");
			File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
			if (!Program.CurrentHost.LoadObject(file, Encoding.UTF8, out UnifiedObject loaded) || !(loaded is StaticObject obj)) return null;
			VAOExtensions.CreateOrUpdateVAO(obj.Mesh, false, Program.Renderer.DefaultShader.VertexLayout, Program.Renderer);
			return new ObjectState(obj);
		}

		private static void Box(StringBuilder sb, double x, double y, double z, double hx, double hy, double hz, string rgb)
		{
			sb.AppendFormat(CultureInfo.InvariantCulture, "CreateMeshBuilder\nCube,{0:0.####},{1:0.####},{2:0.####}\nTranslate,{3:0.####},{4:0.####},{5:0.####}\nSetColor,{6}\n", hx, hy, hz, x, y, z, rgb);
		}

		/// <summary>Once a frame, after the hands are posed.</summary>
		internal static void Update(VrInput input, VrHands.GripToWorld gripToWorld, double dt)
		{
			TrainBase train = TrainManager.PlayerTrain;
			if (!Built || train == null || train != builtFor || Car < 0 || Car >= train.Cars.Length) return;
			CarBase car = train.Cars[Car];
			Vector3 o = VrWalk.FromCar(car, HangAt);
			Vector3 along = Vector3.Normalize(VrWalk.FromCar(car, HangAt + HangAlong) - o);
			Vector3 width = Vector3.Normalize(VrWalk.FromCar(car, HangAt + HangWidth) - o);
			if (Fake != null)
			{
				if (Holder != 2) { Holder = 2; Grabs++; Log("the self-test's hand takes the reach board."); }
				o = Fake.Value.Grip;
				along = Vector3.Normalize(Fake.Value.Along);
				width = Vector3.Normalize(Fake.Value.Width);
			}
			else
			{
				if (Holder == 2) { Holder = -1; Log("the reach board is back on its hook."); }
				Vector3[] p = new Vector3[2], gz = new Vector3[2], gy = new Vector3[2];
				bool[] valid = new bool[2], rising = new bool[2];
				for (int h = 0; h < 2; h++)
				{
					VrHandState s = input != null && input.Ready ? input.Hand(h) : default(VrHandState);
					if (!s.PoseValid || gripToWorld == null) { gripping[h] = false; continue; }
					gripToWorld(s.Px, s.Py, s.Pz, s.Qx, s.Qy, s.Qz, s.Qw, out p[h], out _, out gy[h], out gz[h]);
					valid[h] = true;
					bool was = gripping[h];
					gripping[h] = was ? s.Grip > GripOff : s.Grip > GripOn;
					rising[h] = gripping[h] && !was;
				}
				if (Holder < 0)
				{
					for (int h = 0; h < 2; h++)
					{
						if (!valid[h] || !rising[h] || VrKey.Holder == h || (p[h] - o).Norm() >= GrabReach) continue;
						Holder = h;
						Grabs++;
						input?.Vibrate(h, 0.5f, 0.02);
						Log((h == 0 ? "left" : "right") + " hand takes the reach board.");
						break;
					}
				}
				else if (!valid[Holder] || !gripping[Holder])
				{
					Log("the reach board is let go: back on its hook.");
					Holder = -1;
				}
				if (Holder >= 0)
				{
					o = p[Holder];
					along = Vector3.Normalize(-gz[Holder]);
					width = Vector3.Normalize(gy[Holder]);
				}
			}
			Grip = o;
			Along = along;
			Tip = o + along * (Length - Handle);
			Vector3 flat = Vector3.Normalize(Vector3.Cross(along, width));
			state.Translation = VrRouteButtons.Place(o, width, flat, along);
			if (!shown)
			{
				Program.Renderer.VisibleObjects.ShowObject(state, ObjectType.Dynamic);
				shown = true;
			}
		}

		/// <summary>The far end, when the board is in a hand (it presses the route's buttons then).</summary>
		internal static bool TipNow(out Vector3 tip)
		{
			tip = Tip;
			return Built && Holder >= 0;
		}

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: " + what);
	}
}
