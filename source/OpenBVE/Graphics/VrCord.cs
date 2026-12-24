// OpenBVE VR: pull cords (step 12). The R32's horn is a cord hanging from a valve over the windscreen: you take hold
// of its handle and pull it down, and the horn blows for as long as it's down; let go and it springs back up.
// vr.xml <Cord control name from texture travel action />: the cord is what of the cab part `from` is drawn with the
// picture `texture`, lifted out as a part of its own (VrCabLift.CutTexture) that moves down vrstate[control] metres.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;
using OpenBveApi.FunctionScripting;
using OpenBveApi.Interface;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveVr;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrCord
	{
		internal sealed class Cord
		{
			internal string Name;
			internal AnimatedObject Part;
			internal int Control;
			internal double Travel;
			/// <summary>How far down it is now (metres, 0 = hanging free).</summary>
			internal double Pull;
			/// <summary>The middle of its lowest 3 cm, where the hand takes it, in the part's coordinates.</summary>
			internal Vector3 Handle;
			internal Translations.Command Command;
			internal int Holder = -1;
			/// <summary>Where the hand was when it took hold, in the car's frame: it rides with the train, so a hill or a curve
			/// doesn't pull (DESIGN §17.44).</summary>
			internal Vector3 GrabAt;
			internal double GrabPull;
			/// <summary>The command is held down (pulled past half way; it lets up below a third).</summary>
			internal bool On;
			internal int Pulls;
		}

		internal static readonly List<Cord> Cords = new List<Cord>();

		/// <summary>Self-test: a fake right hand (no headset), in the driver's car's frame.</summary>
		internal static VrKey.FakeHand? Fake;

		private const double GrabReach = 0.08, LetGoReach = 0.2, SpringBack = 0.6;
		private static readonly VrGrip[] grips = { new VrGrip(), new VrGrip() };

		internal static void Reset()
		{
			ReleaseAll();
			Cords.Clear();
			grips[0].Clear();
			grips[1].Clear();
		}

		internal static void Configure(TrainBase train, XmlElement e)
		{
			string name = e.HasAttribute("name") ? e.GetAttribute("name") : "cord";
			int control = (int)VrCabKit.Num(e, "control", 40);
			if (!VrCabKit.InRange(e, control)) return;
			Translations.Command command = Translations.Command.None;
			string action = e.GetAttribute("action");
			if (action.StartsWith("Command:", StringComparison.OrdinalIgnoreCase))
			{
				string wanted = action.Substring(8);
				foreach (Translations.Command c in Enum.GetValues(typeof(Translations.Command)))
				{
					if (string.Equals(c.ToString(), wanted, StringComparison.OrdinalIgnoreCase)) command = c;
				}
			}
			AnimatedObject part = VrCabLift.CutTexture(train, -1, e.GetAttribute("from"), e.GetAttribute("texture"), name);
			if (part == null) return;
			VrCabKit.AddTo(train, -1, new List<AnimatedObject> { part });
			part.TranslateZFunction = new FunctionScript(Program.CurrentHost, "vrstate[" + control.ToString(CultureInfo.InvariantCulture) + "]", true);
			part.TranslateZDirection = new Vector3(0.0, -1.0, 0.0);
			VrVariables.State[control] = 0.0;
			// the handle: the middle of what lies in its lowest 3 cm
			StaticObject s = part.States[0].Prototype;
			double lowest = double.MaxValue;
			foreach (VertexTemplate v in s.Mesh.Vertices) lowest = Math.Min(lowest, v.Coordinates.Y);
			Vector3 sum = Vector3.Zero;
			int n = 0;
			foreach (VertexTemplate v in s.Mesh.Vertices)
			{
				if (v.Coordinates.Y > lowest + 0.03) continue;
				sum += v.Coordinates;
				n++;
			}
			Cord cord = new Cord
			{
				Name = name, Part = part, Control = control, Travel = VrCabKit.Num(e, "travel", 0.035), Command = command,
				Handle = n > 0 ? sum / n : Vector3.Zero
			};
			Cords.Add(cord);
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR: {0}: a pull cord, handle at {1}, {2:0} mm of pull, {3} while it's down.",
				name, cord.Handle, cord.Travel * 1000, command == Translations.Command.None ? "does nothing" : command.ToString()));
		}

		/// <summary>Where a cord's handle is now in the world (pulled as it is), and which way is down. False until placed.</summary>
		internal static bool Where(Cord c, out Vector3 handle, out Vector3 down)
		{
			handle = down = Vector3.Zero;
			ObjectState s = c.Part?.internalObject;
			if (s == null) return false;
			Matrix4D m = s.Rotate * s.Translation;
			if (m.Row3.X == 0.0 && m.Row3.Y == 0.0 && m.Row3.Z == 0.0) return false;
			handle = VrCabTouch.ModelToWorld(m, c.Handle);
			down = Vector3.Normalize(VrCabTouch.ModelToWorld(m, c.Handle - new Vector3(0, 1, 0)) - handle);
			return true;
		}

		/// <summary>Once a frame, after the train's objects have moved.</summary>
		internal static void Update(VrInput input, VrHands.GripToWorld gripToWorld, double dt)
		{
			TrainBase train = TrainManager.PlayerTrain;
			if (Cords.Count == 0 || train == null) return;
			global::TrainManager.Car.CarBase car = train.Cars[train.DriverCar];
			bool[] valid = new bool[2], rising = new bool[2];
			Vector3[] hold = new Vector3[2];
			for (int h = 0; h < 2; h++)
			{
				double grip;
				if (Fake != null)
				{
					if (h == 0) continue;
					hold[h] = VrWalk.FromCar(car, Fake.Value.Position - Fake.Value.Z * VrKey.HandReach);
					grip = Fake.Value.Grip;
				}
				else
				{
					VrHandState s = input != null && input.Ready ? input.Hand(h) : default(VrHandState);
					if (!s.PoseValid || gripToWorld == null) { grips[h].Clear(); continue; }
					gripToWorld(s.Px, s.Py, s.Pz, s.Qx, s.Qy, s.Qz, s.Qw, out hold[h], out _, out _, out Vector3 gz);
					hold[h] -= gz * VrKey.HandReach;
					grip = s.Grip;
				}
				valid[h] = true;
				grips[h].Update(grip, Fake != null ? 1.0 : dt);
				rising[h] = grips[h].Rising;
			}
			foreach (Cord c in Cords)
			{
				if (!Where(c, out Vector3 handle, out Vector3 down)) continue;
				int h = c.Holder;
				if (h >= 0)
				{
					double want = c.GrabPull + Vector3.Dot(hold[h] - VrWalk.FromCar(car, c.GrabAt), down);
					double pull = Math.Max(0.0, Math.Min(c.Travel, want));
					Vector3 off = hold[h] - handle;
					Vector3 across = off - down * Vector3.Dot(off, down);
					if (!valid[h] || !grips[h].Closed || across.Norm() > LetGoReach || want - pull > LetGoReach)
					{
						c.Holder = -1;
						Log(c.Name + " let go.");
					}
					else if (!grips[h].Opening) // (the fingers are letting go: no farther)
					{
						if ((pull >= c.Travel) != (c.Pull >= c.Travel) && pull >= c.Travel) input?.Vibrate(h, 0.6f, 0.02);
						c.Pull = pull;
					}
				}
				if (c.Holder < 0)
				{
					// it springs back up
					c.Pull = Math.Max(0.0, c.Pull - SpringBack * dt);
					for (int g = 0; g < 2; g++)
					{
						if (!valid[g] || !rising[g] || (hold[g] - handle).Norm() > GrabReach) continue;
						if (VrGrip.Busy(g)) continue;
						c.Holder = g;
						c.GrabAt = VrWalk.ToCar(car, hold[g]);
						c.GrabPull = c.Pull;
						input?.Vibrate(g, 0.4f, 0.015);
						Log((g == 0 ? "left" : "right") + " hand takes hold of the " + c.Name + ".");
						break;
					}
				}
				VrVariables.State[c.Control] = c.Pull;
				bool on = c.On ? c.Pull > c.Travel / 3.0 : c.Pull > c.Travel / 2.0;
				if (on != c.On)
				{
					c.On = on;
					if (on) c.Pulls++;
					if (c.Command != Translations.Command.None) VrCabControls.Set(c.Command, on);
					Log(c.Name + (on ? " pulled: " : " let up: ") + c.Command + (on ? " on." : " off."));
				}
			}
		}

		/// <summary>Lets go of every cord (leaving the cab, the self-test); a held command lets up.</summary>
		internal static void ReleaseAll()
		{
			foreach (Cord c in Cords)
			{
				c.Holder = -1;
				c.Pull = 0.0;
				VrVariables.State[c.Control] = 0.0;
				if (c.On && c.Command != Translations.Command.None) VrCabControls.Set(c.Command, false);
				c.On = false;
			}
		}

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: " + what);
	}
}
