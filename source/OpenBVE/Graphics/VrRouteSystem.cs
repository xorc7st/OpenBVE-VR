// OpenBVE VR: the route system of "R142 Route System Update" (its plugin BVEC_ATS.dll, by E-man-25) while it runs in the game
// (DESIGN §17.54). It has no way to ask it anything, so its parts are found by their names; another version of it, whose parts
// are called something else, is left alone (a line in the log).
//   - Reads: the program it has set, for the signs (VrProgram).
//   - Touched: the display changes its page at once, but the plugin followed a touch 3 s later (1 s for what accepts something):
//     whoever pressed the next button sooner pressed it on the page before. In VR it follows at once.
//   - Follow: and its picture with it. The display's parts look at the plugin every half a second, the page's own picture every
//     two: until then you saw the page before, with the new page's buttons on it. Now they look as soon as there's something new.
//   - Together: and what can be touched goes with what is seen. They parted when a finger slid off the glass after the plugin had
//     heard it, and when it wouldn't do what was asked ("train not in service", "cancel route", "operating screen" on the routes'
//     page: it stayed on "please wait" for good), and never met again.
//   - Accepted: a route of its list that it hasn't got (it lists far more than it has), or not at this hour, threw you out to
//     another page. Now you stay on the list, and are told. And ACCEPT AND MODIFY goes on to the stops, as it did from the keyboard.
//   - Beside: a route takes seconds to set (it reads every stop's announcements in), and everything stood still, the headset's
//     picture too. The headset goes on meanwhile.
//   - CalledOff: OPERATING SCREEN on "please wait" calls the route off. The plugin did, and right after asked the program it no longer
//     had how its signs go: that ended the game.
//   - Fits: two buttons of the stations' page while no program is set. One ended the game, the other put a message box on the
//     desktop, which held the game until somebody clicked it. They do nothing then. And the arrow stays on the list: a stop off
//     either end of it was a message box again, one every frame.
//   - Somewhere: so was a program whose first stop is still ahead (it asks how far it is from the stop it's at).
//   - Stuck: what goes wrong in a touch that the plugin kept for later comes out of the train's update, and ended the game. Now
//     that touch is dropped, and the game goes on.
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using LibRender2.Trains;
using OpenBveApi.Interface;
using OpenBveApi.Objects;
using OpenBveApi.Runtime;
using OpenBveApi.Trains;
using TrainManager.Trains;

namespace OpenBve.Graphics
{
	internal static class VrRouteSystem
	{
		/// <summary>The plugin's page follows this long after the touch (s): after what the same touch accepts, which comes at once.</summary>
		private const double PageAfter = 0.2;

		private static bool lost;
		private static readonly Dictionary<(Type, string), MemberInfo> members = new Dictionary<(Type, string), MemberInfo>();

		internal static void Reset()
		{
			lost = accepting = Held = false;
			followed = null;
			route = null;
			watch = apart = 0.0;
			global::TrainManager.SafetySystems.Plugin.VrGoesOn = Stuck;
			global::TrainManager.SafetySystems.Plugin.VrBeside = Beside;
		}

		private static MemberInfo Member(object of, string name)
		{
			Type type = of.GetType();
			if (!members.TryGetValue((type, name), out MemberInfo m))
			{
				const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
				for (Type t = type; t != null && m == null; t = t.BaseType) m = (MemberInfo)t.GetField(name, any) ?? t.GetProperty(name, any);
				members[(type, name)] = m ?? throw new MissingMemberException(type.FullName, name);
			}
			return m;
		}

		/// <summary>A field or property of something in the plugin.</summary>
		private static object Look(object of, string name)
		{
			if (of == null) return null;
			MemberInfo m = Member(of, name);
			return m is FieldInfo f ? f.GetValue(of) : ((PropertyInfo)m).GetValue(of, null);
		}

		/// <summary>Puts one of its counters (a page, a line, a row) where it should be.</summary>
		private static void Put(object of, string name, int at) => ((FieldInfo)Member(Look(of, name), "CurrentState")).SetValue(Look(of, name), at);
		private static int At(object of, string name) => (int)Look(Look(of, name), "CurrentState");

		/// <summary>The route system of this train's plugin; null if it's another plugin.</summary>
		private static object Of(TrainBase train) => lost || train?.Plugin == null || train.Plugin.GetType().Name != "NetPlugin" ? null : Within(Look(train.Plugin, "BaseApi"));
		private static object Within(object api) => api == null || api.GetType().Assembly.GetName().Name != "BVEC_ATS" ? null : Look(Look(api, "Train"), "RouteSystem");

		private static void Lose(Exception e)
		{
			lost = true;
			Program.FileSystem.AppendToLogFile("VR: program: the display's plugin can't be read (" + e.Message + "); the signs show this route's own.");
		}

		/// <summary>What one of its lists' entries is called ("Pelham Bay Park").</summary>
		private static string Called(object of)
		{
			string name = of.ToString();
			return of.GetType().GetField(name)?.GetCustomAttribute<DescriptionAttribute>()?.Description ?? name;
		}

		/// <summary>The program it has set, for the signs. False: none. `stops`: it knows where in it the train is, too. (It doesn't while it
		/// sets it, when the program's first stop has gone by already, and from the first one that this route calls something else.)</summary>
		internal static bool Reads(TrainBase train, VrSignWords w, out bool stops)
		{
			stops = false;
			try
			{
				object program = Look(Of(train), "Program"), data = Look(program, "ActiveProgram");
				if (data == null)
				{
					if (program == null || At(program, "StopStateIndicator") != NotInService) return false;
					w.To = new[] { "NOT IN SERVICE" }; // the first row of every line's list
					return stops = true;
				}
				IList stations = (IList)Look(data, "Stations");
				string Name(int i) => i >= 0 && i < stations.Count ? VrSignDrawing.Name((string)Look(Look(stations[i], "Station"), "Name")) : "";
				bool arriving = (bool)Look(program, "isArriving");
				int next = (int)Look(program, "PendingStationIndex"), last = (int)Look(program, "LastStationStopIndex");
				string to = Called(Look(data, "Terminal"));
				if (to == "N/A") to = Name(last);
				if (to.Length == 0) return false;
				w.Line = Called(Look(data, "Line"));
				w.Diamond = (string)Look(data, "Designation") != "Circle";
				w.To = new[] { to.ToUpperInvariant() };
				w.By = new[] { Look(data, "FirstCycleInterval"), Look(data, "SecondCycleInterval") }.Where(c => c.ToString() != "None").Select(c => Called(c).ToUpperInvariant()).Distinct().ToArray();
				stops = Look(program, "Status").ToString() == "Active";
				if (!stops) return true;
				w.Stop = Name(next);
				w.Here = arriving;
				w.Last = next == last;
				return true;
			}
			catch (Exception e)
			{
				Lose(e);
				return false;
			}
		}

		/// <summary>May this touch go to the plugin?</summary>
		internal static bool Fits(TrainBase train, Translations.Command command)
		{
			try
			{
				object system = Of(train);
				if (system == null || Page(system) != -1) return true;
				object sync = Look(system, "Syncer"), data = Look(Look(system, "Program"), "ActiveProgram");
				bool Is(object of, string name) => command.Equals(Look(of, name));
				bool skips = Is(Look(sync, "AltSyncer2"), "Command");
				if (data == null) return !skips && !Is(Look(sync, "MainSyncer"), "Command");
				object arrow = Look(Look(system, "Screen"), "MainSelector");
				int at = (int)Look(arrow, "CurrentState"), last = ((IList)Look(data, "Stations")).Count - 1;
				return !(Is(arrow, "CommandUp") && at >= last || Is(arrow, "CommandDown") && at <= 0 || (at < 0 || at > last) && (skips || Is(Look(sync, "AltSyncer"), "Command")));
			}
			catch (Exception e)
			{
				Lose(e);
				return true;
			}
		}

		/// <summary>The plugin whose display is followed, its route system (null: it's another plugin), what it last showed, and how long after
		/// a touch all of that is watched, not only its page (s).</summary>
		private static global::TrainManager.SafetySystems.Plugin followed;
		private static object route;
		private static readonly int[] shown = new int[64];
		private static double watch;
		/// <summary>Where it says which page is on (its Panel.animated: pluginstate[10]).</summary>
		private const int PageShown = 10;
		/// <summary>Its page "please wait"; and what it calls a train that isn't in service (StationStatusType).</summary>
		private const int PleaseWait = 3, NotInService = 5;

		/// <summary>Once a frame, after the train's parts have moved.</summary>
		internal static void Follow(TrainBase train, double dt)
		{
			var plugin = train?.Plugin;
			if (plugin?.Panel == null) return;
			if (plugin != followed)
			{
				followed = plugin;
				accepting = false;
				try
				{
					route = Of(train);
					if (route != null) Somewhere();
				}
				catch (Exception e)
				{
					route = null;
					Lose(e);
				}
			}
			if (route == null || plugin.Panel.Length < shown.Length || !train.Cars[train.DriverCar].CarSections.TryGetValue(CarSectionType.Interior, out CarSection cab)) return;
			if (accepting) Accepted();
			Together(cab, plugin.Panel[PageShown], dt);
			if (watch <= 0.0 && plugin.Panel[PageShown] == shown[PageShown]) return;
			watch -= dt;
			bool other = false;
			for (int i = 0; i < shown.Length; i++)
			{
				if (plugin.Panel[i] == shown[i]) continue;
				shown[i] = plugin.Panel[i];
				other = true;
			}
			if (!other) return;
			foreach (var group in cab.Groups)
			{
				if (group.Elements == null) continue;
				foreach (AnimatedObject part in group.Elements) if (part != null && part.SecondsSinceLastUpdate < part.RefreshRate) part.SecondsSinceLastUpdate = part.RefreshRate;
			}
		}

		/// <summary>Until the train has passed a program's first stop the plugin has none it's at, and asks that one how far away it is. So
		/// it gets one, at the start of the line, which it takes for the stop before.</summary>
		private static void Somewhere()
		{
			object program = Look(route, "Program");
			FieldInfo stop = (FieldInfo)Member(program, "CurrStationStop");
			if (stop.GetValue(program) == null) stop.SetValue(program, Activator.CreateInstance(stop.FieldType));
		}

		/// <summary>(self-test) It turns the display's screens itself, without the plugin.</summary>
		internal static bool Held;
		private static double apart;

		/// <summary>The screen whose buttons go with a page of the plugin's. (Under pages of our own it's only asked for the time's setup and
		/// the messages.)</summary>
		private static int ScreenOf(int page, int screen) => VrProgram.Pages && page > -2 ? screen == 4 || screen == 5 ? 0 : screen : page == PleaseWait ? 6 : page < 0 ? 2 - page : page;

		/// <summary>No finger is on the display, the plugin has nothing left to do, and its page isn't the one whose buttons are there: they
		/// come.</summary>
		private static void Together(CarSection cab, int page, double dt)
		{
			int screen = cab.CurrentAdditionalGroup;
			if (Held || VrCabTouch.Touching(0) || VrCabTouch.Touching(1) || page != PleaseWait && ScreenOf(page, screen) == screen)
			{
				apart = 0.0;
				return;
			}
			if ((apart += dt) < 0.25) return;
			apart = 0.0;
			try
			{
				if (((IList)Look(route, "PendingTouches")).Count > 0) return;
				page = Page(route); // (what it shows is a frame behind)
				if (page < -3 || page > PleaseWait || page == PleaseWait && !(bool)Look(Look(Look(route, "Signage"), "LoadingCycle"), "TimerActive"))
				{
					Put(Look(route, "Screen"), "MainScreen", page = 0); // there's nothing to wait for
				}
			}
			catch (Exception e)
			{
				route = null;
				Lose(e);
				return;
			}
			int to = ScreenOf(page, screen);
			if (to != screen && to + 1 < cab.Groups.Length) VrCabTouch.SwitchScreen(cab, to);
		}

		/// <summary>ACCEPT was pressed on a line's list of routes, and on which row.</summary>
		private static bool accepting;
		private static int asked;

		/// <summary>What became of it.</summary>
		private static void Accepted()
		{
			try
			{
				IList waiting = (IList)Look(route, "PendingTouches");
				object accept = Look(Look(Look(route, "Syncer"), "MainSyncer"), "Command"), program = Look(route, "Program"), screen = Look(route, "Screen");
				foreach (object touch in waiting) if (Look(touch, "Command").Equals(accept)) return; // it hasn't got to it
				accepting = false;
				if (asked == 0 || asked == -1 || Look(program, "ActiveProgram") != null) return; // (not in service, cancel route; or it's set)
				waiting.Clear(); // the page it was to go on to
				Put(program, "SelectedProgram", 0);
				Put(screen, "MainScreen", 2);
				Put(screen, "MainSelector", asked);
				((FieldInfo)Member(screen, "QueuedScreen")).SetValue(screen, 0);
				VrNotice.Show("The train hasn't got this program, or not at this hour.\nPick another one.", 5.0);
			}
			catch (Exception e)
			{
				accepting = false;
				Lose(e);
			}
		}

		/// <summary>Before each of the plugin's updates. The one that reads a route in goes on beside the game, while the headset goes on.</summary>
		private static bool Beside(IRuntime api, ElapseData data)
		{
			if (route == null) return false;
			CalledOff();
			return accepting && asked > 0 && VrRenderer.Meanwhile(() => api.Elapse(data));
		}

		/// <summary>It was setting a program, and is on its operating screen or has none any more: that's called off here, before it looks.</summary>
		private static void CalledOff()
		{
			try
			{
				object signage = Look(route, "Signage"), cycle = Look(signage, "LoadingCycle"), program = Look(route, "Program");
				if (!(bool)Look(cycle, "TimerActive") || Page(route) != 0 && Look(program, "ActiveProgram") != null) return;
				((FieldInfo)Member(cycle, "TimerActive")).SetValue(cycle, false);
				((FieldInfo)Member(cycle, "TimeElapsed")).SetValue(cycle, 0.0);
				((FieldInfo)Member(signage, "LoadingCycle")).SetValue(signage, cycle); // (it's a value: that was a copy)
				program.GetType().GetMethod("ResetProgram", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Invoke(program, null);
			}
			catch (Exception e)
			{
				route = null;
				Lose(e);
			}
		}

		/// <summary>The plugin was told of a touch: what it keeps for later comes now, and its page right after.</summary>
		internal static void Touched(TrainBase train)
		{
			watch = 1.0;
			try
			{
				object system = Of(train);
				if (system == null) return;
				object screen = Look(system, "Screen"), page = Look(screen, "MainScreen"), up = Look(page, "CommandUp"), down = Look(page, "CommandDown"), accept = Look(Look(Look(system, "Syncer"), "MainSyncer"), "Command");
				bool accepts = false, modifies = false;
				foreach (object touch in (IList)Look(system, "PendingTouches"))
				{
					object command = Look(touch, "Command");
					((FieldInfo)Member(touch, "Delay")).SetValue(touch, command.Equals(up) || command.Equals(down) ? PageAfter : 0.0);
					accepts |= command.Equals(accept);
					modifies |= command.Equals(down);
				}
				if (!accepts || Page(system) != 2) return;
				accepting = true;
				asked = At(screen, "MainSelector");
				((FieldInfo)Member(screen, "QueuedScreen")).SetValue(screen, modifies && asked > 0 ? -1 : 0);
				if (asked > 0) VrNotice.Show("One moment: the program is being loaded.", 1.5);
			}
			catch (Exception e)
			{
				Lose(e);
			}
		}

		/// <summary>An error came out of a plugin's update. A touch it had kept for later: that is dropped, and the game may go on.</summary>
		private static bool Stuck(object api, Exception error)
		{
			try
			{
				if (error.StackTrace == null || !error.StackTrace.Contains("ExecuteTouch")) return false;
				IList waiting = (IList)Look(Within(api), "PendingTouches");
				for (int i = (waiting?.Count ?? 0) - 1; i >= 0; i--) // (as it goes through them)
				{
					if ((double)Look(waiting[i], "Elapsed") < (double)Look(waiting[i], "Delay")) continue;
					waiting.RemoveAt(i);
					return true;
				}
			}
			catch (Exception e)
			{
				Lose(e);
			}
			return false;
		}

		// ---- for the self-test ----

		private static int Page(object system) => (int)Look(Look(Look(system, "Screen"), "MainScreen"), "CurrentState");
		/// <summary>The page the plugin is on: 0 to 3 to the right of the operating screen, -1 to -3 to the left; null: another plugin.</summary>
		internal static int? PageNow(TrainBase train) => Of(train) is object system ? Page(system) : (int?)null;
		/// <summary>The touches it still keeps for later.</summary>
		internal static int Waiting(TrainBase train) => ((IList)Look(Of(train), "PendingTouches"))?.Count ?? 0;
		/// <summary>The command of its "accept" button.</summary>
		internal static Translations.Command Accept(TrainBase train) => (Translations.Command)Look(Look(Look(Of(train), "Syncer"), "MainSyncer"), "Command");
		private static string[] Stops(object program) => ((IList)Look(program, "Stations")).Cast<object>().Select(s => VrSignDrawing.Name((string)Look(Look(s, "Station"), "Name"))).ToArray();
		/// <summary>A program that can be set at any time of day, with the fewest taps: its line's number and its own in that line. `rank`: first the
		/// one this gives the least for its stops (less than none: it won't do). False: it has none.</summary>
		internal static bool Nearest(TrainBase train, out int line, out int number, Func<string[], int> rank = null)
		{
			line = number = 0;
			int best = int.MaxValue;
			foreach (object p in (IList)Look(Look(Of(train), "Program"), "LoadedPrograms"))
			{
				int code = (int)Look(p, "ProgramCode"), l = code / 1000, n = code % 1000;
				if (Look(p, "Day").ToString() != "AllTimes" || l < 1 || l > 9 || n < 1) continue;
				int its = rank?.Invoke(Stops(p)) ?? 0;
				if (its < 0 || 1000 * its + 10 * l + n >= best) continue;
				best = 1000 * its + 10 * l + n;
				line = l;
				number = n;
			}
			return line > 0;
		}
		/// <summary>The first row of a line's list that it has no program for.</summary>
		internal static int Missing(TrainBase train, int line)
		{
			HashSet<int> has = new HashSet<int>();
			foreach (object p in (IList)Look(Look(Of(train), "Program"), "LoadedPrograms")) has.Add((int)Look(p, "ProgramCode"));
			int row = 1;
			while (has.Contains(1000 * line + row)) row++;
			return row;
		}
		/// <summary>The row the arrow is on, on a page with a list; and puts it on another.</summary>
		internal static int Arrow(TrainBase train) => At(Look(Of(train), "Screen"), "MainSelector");
		internal static void PutArrow(TrainBase train, int row) => Put(Look(Of(train), "Screen"), "MainSelector", row);
		/// <summary>The line whose routes are listed.</summary>
		internal static int LineNow(TrainBase train) => At(Look(Of(train), "Program"), "SelectedLine");
		/// <summary>The stops of the program that's set (none: none is), whether one of them is to be skipped, and how the plugin gets on with it:
		/// Loading, Active or Inactive.</summary>
		internal static string[] ProgramStops(TrainBase train) => Look(Look(Of(train), "Program"), "ActiveProgram") is object data ? Stops(data) : new string[0];
		internal static bool Skipped(TrainBase train, int row) => (bool)Look(((IList)Look(Look(Of(train), "Program"), "StationsList"))[row], "Active");
		internal static string Status(TrainBase train) => Look(Look(Of(train), "Program"), "Status").ToString();
		internal static void PutStatus(TrainBase train, string name)
		{
			object program = Look(Of(train), "Program");
			PropertyInfo status = (PropertyInfo)Member(program, "Status");
			status.SetValue(program, Enum.Parse(status.PropertyType, name), null);
		}
		/// <summary>It has a stop to measure from.</summary>
		internal static bool Measures(TrainBase train) => Look(Look(Of(train), "Program"), "CurrStationStop") != null;
		/// <summary>A program is being set (it takes 30 s): all but this many seconds of that are over. False: none is.</summary>
		internal static bool Hasten(TrainBase train, double left)
		{
			object system = Of(train), cycle = Look(Look(system, "Signage"), "LoadingCycle");
			if (cycle == null || Look(Look(system, "Program"), "Status").ToString() != "Loading" || !(bool)Look(cycle, "TimerActive")) return false;
			((FieldInfo)Member(cycle, "TimeElapsed")).SetValue(cycle, 30.0 - left);
			object signage = Look(system, "Signage");
			((FieldInfo)Member(signage, "LoadingCycle")).SetValue(signage, cycle); // (it's a value: that was a copy)
			return true;
		}
	}
}
