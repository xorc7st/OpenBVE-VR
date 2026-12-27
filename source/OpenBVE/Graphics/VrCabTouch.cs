// OpenBVE VR: touching the cab's touch zones (the R142 TOD) with your index fingertip (step 7, DESIGN §12).
//
// A cab's touch zones are small boxes (Panel.animated.xml <Touch>) placed over the TOD screen. With the mouse, OpenBVE
// presses a zone on mouse down (Touch.TouchCheck: the plugin's TouchEvent, the zone's commands) and lets go on mouse up
// (Touch.LeaveCheck: jump to the zone's screen, play its sounds, release the commands). Here the fingertip does the same:
// pushing it into a zone is the mouse down, taking it out is the mouse up. Nothing in the train's files changes.
using System;
using LibRender2.Trains;
using OpenBveApi.Interface;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveVr;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrCabTouch
	{
		/// <summary>How far past a zone's box the fingertip still counts as in it (metres): a little round the edges,
		/// more in depth, because the zones are only a centimetre deep and a fingertip is about that wide.</summary>
		private const double EdgeIn = 0.002, DepthIn = 0.008;
		/// <summary>The fingertip must be this much farther out to let go, so a shaky finger doesn't press twice.</summary>
		private const double LeaveExtra = 0.005;

		private static readonly TouchElement[] pressed = new TouchElement[2];
		private static readonly int[] pressedGroup = new int[2];
		/// <summary>A hand can press only after its fingertip has been out of every zone: after a press changes the
		/// screen, the finger is often already over a zone of the new screen.</summary>
		private static readonly bool[] armed = { true, true };
		private static int presses;
		/// <summary>The way the glass faces that this cab's zones lie on (in the world), if they lie on one.</summary>
		private static Vector3? outward;

		/// <summary>Self-test only: a right-hand fingertip to use instead of the drawn hand (pointing).</summary>
		internal static Vector3? FakeTip;
		internal static int Presses => presses;
		internal static bool Touching(int hand) => pressed[hand] != null;

		internal static string StatusText => presses.ToString(System.Globalization.CultureInfo.InvariantCulture) +
		                                     (pressed[0] != null || pressed[1] != null ? " [touching]" : "");

		/// <summary>Called once a frame, after the hands are posed.</summary>
		internal static void Update(VrInput input, double playerScale, bool inCab, double dt)
		{
			TrainBase train = TrainManager.PlayerTrain;
			CarBase car = train != null && train.DriverCar >= 0 && train.DriverCar < train.Cars.Length ? train.Cars[train.DriverCar] : null;
			CarSection cab = null;
			int add = -1;
			TouchElement[] zones = null;
			if (inCab && car != null && (input != null && input.Ready || FakeTip != null) && car.CarSections.TryGetValue(CarSectionType.Interior, out cab) && cab.Groups != null)
			{
				add = cab.CurrentAdditionalGroup + 1;
				if (add >= 0 && add < cab.Groups.Length)
				{
					zones = cab.Groups[add].TouchElements;
				}
			}
			outward = zones != null && VrTod.Glass(car, cab, out _, out Vector3 facing) ? VrWalk.FromCar(car, facing) - VrWalk.FromCar(car, Vector3.Zero) : (Vector3?)null;
			for (int h = 0; h < 2; h++)
			{
				bool shown = VrHands.IndexTip(h, out Vector3 tip, out bool pointing);
				if (FakeTip != null)
				{
					shown = pointing = h == 1;
					tip = FakeTip.Value;
				}
				if (zones == null || !shown || !pointing)
				{
					if (pressed[h] != null) Lift(h, car, cab, false, input);
					armed[h] = true;
					continue;
				}
				if (pressed[h] != null)
				{
					// Still on it? (A screen change since the press ends it without jumping again.)
					if (pressedGroup[h] != add)
					{
						Lift(h, car, cab, false, input);
					}
					else
					{
						// Out the front = a tap (the screen changes); off an edge = cancelled, as on a real touch screen;
						// pushed on through the screen = still touching.
						Place place = Locate(pressed[h], tip, LeaveExtra, out _);
						if (place == Place.Front) Lift(h, car, cab, true, input);
						else if (place == Place.Outside) Lift(h, car, cab, false, input);
					}
					continue;
				}
				// The zone the fingertip is in, if any (the nearest middle wins where they overlap).
				TouchElement best = null;
				double bestDistance = double.MaxValue;
				foreach (TouchElement z in zones)
				{
					double d = Inside(z, tip, 0.0);
					if (d >= 0 && d < bestDistance)
					{
						bestDistance = d;
						best = z;
					}
				}
				if (best == null)
				{
					armed[h] = true;
					continue;
				}
				if (!armed[h] || pressed[1 - h] == best)
				{
					continue;
				}
				Press(h, best, add, train, input);
			}
		}

		private enum Place { Outside, Inside, Front, Behind }
		private static readonly double[] halfScratch = new double[3], atScratch = new double[3], nScratch = new double[3];

		/// <summary>Is the point in the zone's box (grown by the margins plus extra)? Gives how far from the middle it is
		/// (in box sizes, 0 = the middle) or -1 if outside.</summary>
		internal static double Inside(TouchElement zone, Vector3 point, double extra)
		{
			return Locate(zone, point, extra, out double distance) == Place.Inside ? distance : -1;
		}

		/// <summary>Where the point is against the zone: on it, out in front of the glass, out behind (pushed through the screen), or out
		/// past an edge.</summary>
		private static Place Locate(TouchElement zone, Vector3 point, double extra, out double distance)
		{
			distance = -1;
			ObjectState o = zone.Element?.internalObject;
			VertexTemplate[] v = o?.Prototype?.Mesh?.Vertices;
			if (v == null || v.Length == 0)
			{
				return Place.Outside;
			}
			Matrix4D inverse = Matrix4D.Invert(o.Rotate * o.Translation);
			Vector3 local = ModelToWorld(inverse, point); // world -> zone (same flip as model -> world)
			// The box's half-sizes; the thinnest way is its depth.
			double sx = 0, sy = 0, sz = 0;
			foreach (VertexTemplate t in v)
			{
				sx = Math.Max(sx, Math.Abs(t.Coordinates.X));
				sy = Math.Max(sy, Math.Abs(t.Coordinates.Y));
				sz = Math.Max(sz, Math.Abs(t.Coordinates.Z));
			}
			int depth = sz <= sx && sz <= sy ? 2 : sy <= sx ? 1 : 0;
			double[] half = halfScratch, at = atScratch, n = nScratch;
			half[0] = sx; half[1] = sy; half[2] = sz;
			double away;
			if (outward != null)
			{
				// How far out of the glass, and over which place of it. (The boxes stand upright and the glass leans. And which side is the front
				// went by the driver's head: on the R142s that's over the display and ahead of it, and a finger pulled straight out of the
				// glass had slid off it, or was still on it: DESIGN §17.54.)
				Vector3 front = Vector3.Normalize(ModelToWorld(inverse, point + outward.Value) - local);
				away = Vector3.Dot(local, front);
				local -= away * front;
			}
			else
			{
				// no telling the glass: the head's side of the box is its front
				Vector3 head = ModelToWorld(inverse, Program.Renderer.Camera.AbsolutePosition);
				away = depth == 0 ? local.X * Math.Sign(head.X) : depth == 1 ? local.Y * Math.Sign(head.Y) : local.Z * Math.Sign(head.Z);
			}
			at[0] = local.X; at[1] = local.Y; at[2] = local.Z;
			at[depth] = away;
			for (int k = 0; k < 3; k++)
			{
				n[k] = Math.Abs(at[k]) / (half[k] + (k == depth ? DepthIn : EdgeIn) + extra);
			}
			int a = (depth + 1) % 3, b = (depth + 2) % 3;
			bool sideOut = n[a] > 1 || n[b] > 1;
			if (!sideOut && n[depth] <= 1)
			{
				distance = n[0] * n[0] + n[1] * n[1] + n[2] * n[2];
				return Place.Inside;
			}
			// A finger pulling back at a slant often leaves over an edge first: in front of the glass and clear of it, that is still a
			// tap. Only a finger sliding along the glass has slid off.
			if (away > 0.0 && n[depth] >= 0.4)
			{
				return Place.Front;
			}
			return !sideOut ? Place.Behind : Place.Outside;
		}

		/// <summary>The fingertip goes in: as Touch.TouchCheck does on mouse down.</summary>
		private static void Press(int h, TouchElement zone, int add, TrainBase train, VrInput input)
		{
			pressed[h] = zone;
			pressedGroup[h] = add;
			armed[h] = false;
			presses++;
			foreach (int index in zone.ControlIndices)
			{
				if (index < 0 || index >= Interface.CurrentControls.Length) continue;
				if (Interface.CurrentControls[index].DigitalState != DigitalControlState.Pressed && train.Plugin != null && VrRouteSystem.Fits(train, Interface.CurrentControls[index].Command))
				{
					train.Plugin.TouchEvent(add, Interface.CurrentControls[index].Command);
				}
				Interface.CurrentControls[index].AnalogState = 1.0;
				Interface.CurrentControls[index].DigitalState = DigitalControlState.Pressed;
				MainLoop.AddControlRepeat(index);
			}
			if (zone.ControlIndices.Length > 0) VrRouteSystem.Touched(train);
			VrProgram.Press(zone); // (a button of our own pages: DESIGN §17.54)
			input?.Vibrate(h, 0.45f, 0.02);
			// screens numbered as the cab's CurrentAdditionalGroup (-1 = the cab's own group)
			Program.FileSystem.AppendToLogFile("VR: " + (h == 0 ? "left" : "right") + " finger touches screen " + (add - 1) + " zone " +
			                                   Array.IndexOf(train.Cars[train.DriverCar].CarSections[CarSectionType.Interior].Groups[add].TouchElements, zone) +
			                                   " (goes to screen " + zone.JumpScreenIndex + ").");
		}

		/// <summary>The fingertip comes out: as Touch.LeaveCheck does on mouse up. jump = false only lets the zone's
		/// commands go (the screen changed some other way, or the hand went away).</summary>
		private static void Lift(int h, CarBase car, CarSection cab, bool jump, VrInput input)
		{
			TouchElement zone = pressed[h];
			pressed[h] = null;
			if (zone == null)
			{
				return;
			}
			VrProgram.Lift(car, zone, jump);
			if (jump && car != null && cab != null)
			{
				SwitchScreen(cab, zone.JumpScreenIndex);
				foreach (int index in zone.SoundIndices)
				{
					if (car.Sounds.Touch.ContainsKey(index))
					{
						car.Sounds.Touch[index].Play(car, false);
					}
				}
				input?.Vibrate(h, 0.2f, 0.012);
			}
			foreach (int index in zone.ControlIndices)
			{
				if (index < 0 || index >= Interface.CurrentControls.Length) continue;
				Interface.CurrentControls[index].AnalogState = 0.0;
				Interface.CurrentControls[index].DigitalState = DigitalControlState.Released;
				MainLoop.RemoveControlRepeat(index);
			}
		}

		/// <summary>Goes to another screen of the cab (its additional group): hides the old screen's objects and shows the
		/// new one's. The game's own touch code (Touch.cs) does it with ChangeCarSection(forceChange), which hides and shows
		/// every object of the cab and sets up every state of every one again: in the headset that was a quarter-second
		/// freeze and gigabytes of garbage each tap (2026-12-14 log: 250 ms frames, managed memory 2.8 to 4.7 GB).</summary>
		internal static void SwitchScreen(CarSection cab, int screen)
		{
			int was = cab.CurrentAdditionalGroup + 1;
			cab.CurrentAdditionalGroup = screen;
			int now = screen + 1;
			if (now == was) return;
			long start = System.Diagnostics.Stopwatch.GetTimestamp();
			int gc = GC.CollectionCount(0);
			if (was > 0 && was < cab.Groups.Length) ShowGroup(cab, cab.Groups[was], false);
			if (now > 0 && now < cab.Groups.Length) ShowGroup(cab, cab.Groups[now], true);
			double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
			Program.FileSystem.AppendToLogFile(string.Format(System.Globalization.CultureInfo.InvariantCulture, "VR: screen {0} to {1} in {2:0.00} ms ({3} collection(s)).", was - 1, now - 1, ms, GC.CollectionCount(0) - gc));
		}

		private static void ShowGroup(CarSection cab, LibRender2.Trains.ElementsGroup group, bool show)
		{
			if (group.Elements != null)
			{
				foreach (AnimatedObject o in group.Elements)
				{
					if (o?.internalObject == null) continue;
					if (show) Program.CurrentHost.ShowObject(o.internalObject, cab.Type);
					else Program.CurrentHost.HideObject(o.internalObject);
				}
			}
			if (group.Keyframes?.Objects != null)
			{
				foreach (ObjectState o in group.Keyframes.Objects)
				{
					if (o == null) continue;
					if (show) Program.CurrentHost.ShowObject(o, cab.Type);
					else Program.CurrentHost.HideObject(o);
				}
			}
		}

		// The renderer works with z flipped: a model point p goes to the world as flip(flip(p) * M).
		internal static Vector3 ModelToWorld(Matrix4D m, Vector3 p)
		{
			double x = p.X, y = p.Y, z = -p.Z;
			return new Vector3(
				x * m.Row0.X + y * m.Row1.X + z * m.Row2.X + m.Row3.X,
				x * m.Row0.Y + y * m.Row1.Y + z * m.Row2.Y + m.Row3.Y,
				-(x * m.Row0.Z + y * m.Row1.Z + z * m.Row2.Z + m.Row3.Z));
		}
	}
}
