// OpenBVE VR: a train's VR description, vr.xml (step 9, DESIGN §11a).
//
// vr.xml says what a train's cab has for VR on top of its own files: extra parts to attach to the cab (<Attach>) and the
// pushable buttons (<Button>). It is looked for first in the train's own folder (a train author can ship one), then in our
// kit, Data\VrKit\<train folder name>\vr.xml, so nothing in the train's folder has to change.
//
//   <VrCab version="1" division="A">
//     <Attach object="LightsButton.animated" position="0.876,1.955,6.98" yaw="0" />
//     <Button control="0" object="3D  cab/HornR.b3d" action="Command:HornPrimary" mode="hold" push="0,-1,0" travel="0.0035" move="false" />
//     <Button control="1" object="LightsButtonCap.csv" action="Command:Headlights" mode="press" push="0,-1,0" travel="0.004" lamp="headlights" />
//   </VrCab>
//
// <Attach>: object is relative to the vr.xml folder; position (metres, the cab's coordinates, as in panel.animated) and
// yaw/pitch (degrees) place it.
// <Button>:
//   control  n: the button's pushed-in depth goes to vrcontrol[n]; its lamp, if any, to vrstate[n].
//   object   the cab part that is the button's cap, by its file (the end of the path as written in the animated file).
//   push     the direction the cap moves when pushed, in the part's own coordinates (x right, y up, z forward).
//   travel   how far it goes in (metres).
//   action   Command:<OpenBVE command> (HornPrimary, Headlights, DoorsLeft ...) or Security:<key> (A1, B2 ...).
//   mode     hold: the command is held while the button is in (a horn); press: a short press when it clicks (a switch).
//   latch    true: it stays in after a click, until clicked again.
//   move     false: the part already moves by its own animation, so don't move it as well.
//   lamp     headlights | latched | pressed | doorsleft | doorsright | doorenable | closing: what lights its lamp
//            (vrstate[n]).
//   from, at, radius  (instead of object) the cap is part of a bigger cab part, file `from`: lift out what lies within
//            `radius` (metres) of the line through `at` (the part's own coordinates) along `push` (see VrCabLift).
// Actions also: Door:OpenLeft | CloseLeft | OpenRight | CloseRight | PartialLeft | PartialRight (the door panel,
// VrDoorPanel; partial: one leaf of each doorway shut), None (pushes, clicks,
// does nothing: a switch with no use in the sim yet).
// <Lamp control from at radius push light color name>: a lamp lens lifted out of a cab part the same way; it glows
//   `color` (r,g,b 0-255) while its light (any lamp= kind above) is on.
// <Doors manual warning closedelay>: the door panel (VrDoorPanel).
// <Conductor car panel onto min max face plate keyhole buzzer buzzerend signal controls buzzerbutton key>: conductor
//   mode (/vrrole=conductor, step 10b, VrConductor): the door panel's raised parts (what of cab part `panel` lies in the
//   box min-max, short of the flat plate at `plate` along `face`) are copied into car `car`'s body onto its part `onto`
//   (a painted copy of the same plate), mirrored if that car runs reversed. Every <Button>/<Lamp> lifted from `panel`
//   inside that box gets a twin there (control + `controls`, door sides swapped if mirrored), which works only while
//   the key is turned in `keyhole` (VrKey); the twin of the button named `buzzerbutton` is the conductor's buzzer.
// <Window part other travel control conductor>: the cab's side windows, pulled down and up by hand (VrWindow): the driver's
//   cab's drop sash `part`, on the other side the cab's own sash `other` or else a mirror image of `part`, and (with a <Conductor>) both again in the conductor's
//   car on its part `conductor`; vrstate[control .. control+3] is how far down each is (metres, up to `travel`).
//   body ("a; b"), bodymin, bodymax: the car body's parts with walls behind the window, and the box to open in them (in
//   the parts' own coordinates, the same for the cab and those parts).
// <Window part photo size frame pane sill control conductor driver name>: a window only painted on the wall (DESIGN §17.41):
//   a sash is made from the wall's picture `photo`; frame, pane, sill and cut (what the wall loses; the top bar if
//   not given) are pixels of it (`size` wide and high). The
//   conductor's is vrstate[control + 2]; driver="none": only the conductor's.
// <Tod source plugin beep from to lift screen>: the R142's TOD (its pages, touch zones, route system plugin and its
//   sounds) fitted onto this cab's TOD picture (step 11, VrTod). <TodSounds beep>: the R142's own TOD beep.
// <Cord control name from texture travel action>: a pull cord (the SMEE horn): what of the cab part `from` is drawn with
//   the picture `texture`, pulled down by hand up to `travel`; `action` (Command:...) is held while it's past half way,
//   and it springs back up when let go (step 12, VrCord).
// <ReachBoard position yaw conductor conductoryaw>: where the yellow reach board's handle hangs, in the driver's car
//   (position) and in the conductor's car (conductor), the board hanging down flat against a side wall, turned by
//   yaw degrees about the car's up (VrReachBoard, DESIGN §17.33). Without it: under the driver's side window, just
//   behind the driver, and under the conductor's panel.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using LibRender2.Trains;
using OpenBveApi.Interface;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrCabKit
	{
		internal enum Mode { Hold, Press }

		internal sealed class ButtonDef
		{
			/// <summary>-1: in the driver's cab; else in that car's body (the conductor's panel).</summary>
			internal int Car = -1;
			/// <summary>Works only while the door key is turned on in its panel's keyhole (VrKey.OnAt(Lock)).</summary>
			internal bool Keyed;
			/// <summary>That keyhole's number (VrDoorPanel.Locks; the conductor's panel has one, 0).</summary>
			internal int Lock;
			/// <summary>The conductor's buzzer: its presses go to VrConductor.</summary>
			internal bool Signal;
			internal int Control;
			internal string Object;
			internal Vector3 Push = new Vector3(0, 0, 1);
			internal double Travel = 0.004;
			internal Translations.Command Command;
			internal Mode Mode = Mode.Press;
			internal bool Latch;
			internal bool Move = true;
			internal string Lamp;
			internal string Name;
			internal VrDoorPanel.Action Door;
			/// <summary>A conductor's door button: the cars it works, 1 those ahead of its car (towards the train's front),
			/// -1 those behind, 0 the whole train; its car goes with either (DESIGN §17.21).</summary>
			internal int Half;
			/// <summary>Lifted out of a bigger part: its stretched wall, and how deep that is (0 if none).</summary>
			internal bool Lifted;
			internal double SleeveDepth;
		}

		internal sealed class LampDef
		{
			internal int Car = -1;
			internal bool Keyed;
			internal int Control;
			internal string Light;
			internal string Name;
		}

		internal static readonly List<ButtonDef> Buttons = new List<ButtonDef>();
		internal static readonly List<LampDef> Lamps = new List<LampDef>();
		/// <summary>A or B (DESIGN §14); empty if vr.xml doesn't say.</summary>
		internal static string Division = "";
		/// <summary>The vr.xml in use, or null if this train has none.</summary>
		internal static string Source;
		internal static int Attached;

		private static TrainBase loadedFor;

		/// <summary>Loads the train's vr.xml once (and attaches its parts). False if the train has none.</summary>
		internal static bool Ensure(TrainBase train)
		{
			if (train == null)
			{
				return false;
			}
			if (train == loadedFor)
			{
				return Source != null;
			}
			loadedFor = train;
			global::TrainManager.Car.CarBase.VrOwnDoors = true; // each car's doors show its own state (half-train doors, partial close)
			bool loaded = LoadKit(train);
			VrPlatformMonitor.Build(train); // platform CCTV monitors at every station, driver mode (DESIGN §17.28)
			VrRouteButtons.Build(train); // the route's punch boxes (its VR file, DESIGN §17.33)
			VrReachBoard.Build(train); // the yellow reach board in the cab, or at the conductor's post
			// One body (§17.17): what of the driver car's body lies on the cab comes out of it, for every train; after the
			// kit, so the parts it lifts out of the cab (windows, buttons) count as the cab. Both have to be in place, so it
			// waits for the cab view if that isn't on yet.
			if (VrConductor.Requested)
			{
				// conductor mode: the driver's cab isn't shown (VrConductor.HideCab), so car 1 keeps its whole body
			}
			else if (train.Cars[train.DriverCar].CurrentCarSection == LibRender2.Trains.CarSectionType.Interior)
			{
				VrOneBody.PlaceAndApply(train);
			}
			else
			{
				VrOneBody.Pending = train;
			}
			return loaded;
		}

		private static bool LoadKit(TrainBase train)
		{
			Buttons.Clear();
			Lamps.Clear();
			VrDoorPanel.Reset();
			VrConductor.Reset();
			VrAiConductor.Reset();
			VrWindow.Reset();
			VrZebra.Reset();
			VrTod.Reset();
			VrCord.Reset();
			VrReachBoard.ResetKit();
			Source = null;
			Division = "";
			Attached = 0;
			string file = Find(train);
			if (file == null)
			{
				Program.FileSystem.AppendToLogFile("VR: no vr.xml for this train (looked in its folder and in Data\\VrKit).");
				NoConductor();
				return false;
			}
			try
			{
				Load(train, file);
				Source = file;
				VrCabLift.Rebuild();
			}
			catch (Exception ex)
			{
				Program.FileSystem.AppendToLogFile("VR: vr.xml " + file + " could not be read: " + ex.Message);
				Buttons.Clear();
				Lamps.Clear();
				VrCabLift.Rebuild();
				return false;
			}
			NoConductor();
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR: loaded {0}: division {1}, {2} part(s) attached, {3} button(s), {4} lamp(s){5}{6}.",
				file, Division.Length > 0 ? Division : "-", Attached, Buttons.Count, Lamps.Count, VrDoorPanel.Configured ? ", a door panel" : "",
				VrConductor.Configured ? ", a conductor's panel in car " + VrConductor.Car : ""));
			return true;
		}

		/// <summary>/vrrole=conductor on a train with no conductor's panel: say so (the AI still drives).</summary>
		private static void NoConductor()
		{
			if (VrConductor.Requested && !VrConductor.Configured)
			{
				Program.FileSystem.AppendToLogFile("VR: conductor mode asked for, but this train's vr.xml has no <Conductor> panel: the AI drives and the doors are its own.");
			}
			VrAiConductor.Loaded(); // driver + AI conductor: on, or why not
		}

		internal static string Find(TrainBase train)
		{
			string folder = train.TrainFolder;
			if (string.IsNullOrEmpty(folder))
			{
				return null;
			}
			string own = Path.Combine(folder, "vr.xml");
			if (File.Exists(own))
			{
				return own;
			}
			string name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
			string kit = Path.Combine(Path.Combine(Path.Combine(Program.FileSystem.DataFolder, "VrKit"), name), "vr.xml");
			return File.Exists(kit) ? kit : null;
		}

		private static void Load(TrainBase train, string file)
		{
			XmlDocument doc = new XmlDocument();
			doc.Load(file);
			XmlElement root = doc.DocumentElement;
			if (root == null || root.Name != "VrCab")
			{
				throw new InvalidDataException("the root element must be <VrCab>");
			}
			Division = root.GetAttribute("division").Trim().ToUpperInvariant();
			string folder = Path.GetDirectoryName(file) ?? "";
			// The conductor's panel is copied first, before buttons are lifted (folded) out of the driver's panel; the door
			// panel too, so its keyhole is known when the buttons round it are read.
			foreach (XmlNode node in root.ChildNodes)
			{
				if (node is XmlElement c && c.Name == "Conductor")
				{
					VrConductor.Configure(train, c, folder);
				}
				if (node is XmlElement d && d.Name == "Doors")
				{
					VrDoorPanel.Configure(train, d, folder);
				}
				if (node is XmlElement p && p.Name == "DoorPanel")
				{
					VrDoorPanel.ConfigurePanel(p);
				}
			}
			List<XmlElement> twins = new List<XmlElement>(), windows = new List<XmlElement>();
			foreach (XmlNode node in root.ChildNodes)
			{
				if (!(node is XmlElement e))
				{
					continue;
				}
				switch (e.Name)
				{
					case "Attach":
						Attach(train, Path.Combine(folder, e.GetAttribute("object")), Vec(e, "position", Vector3.Zero), Num(e, "yaw", 0.0), Num(e, "pitch", 0.0));
						VrConductor.Attached(train, e.GetAttribute("object"));
						break;
					case "Button":
						ParseButton(train, e, null);
						if (VrConductor.PanelOf(e.GetAttribute("from"), Vec(e, "at", Vector3.Zero)) >= 0) twins.Add(e);
						break;
					case "Lamp":
						ParseLamp(train, e, null);
						if (VrConductor.PanelOf(e.GetAttribute("from"), Vec(e, "at", Vector3.Zero)) >= 0) twins.Add(e);
						break;
					case "Doors":
					case "DoorPanel":
						break; // done above
					case "Conductor":
						break; // done above
					case "Window":
						windows.Add(e); // after the conductor's twins
						break;
					case "Cord":
						VrCord.Configure(train, e);
						break;
					case "ReachBoard":
						VrReachBoard.Configure(e); // where the yellow reach board hangs (DESIGN §17.33)
						break;
					case "TodSounds":
						break; // read with the plugin (VrTod.LoadPlugin), before the cab is built
					case "Tod":
						VrTod.Configure(train, e);
						break;
					default:
						Program.FileSystem.AppendToLogFile("VR: vr.xml element <" + e.Name + "> isn't used yet; ignored.");
						break;
				}
			}
			if (VrConductor.Configured)
			{
				VrConductor.DropUnmade();
				foreach (XmlElement e in twins)
				{
					int panel = VrConductor.PanelOf(e.GetAttribute("from"), Vec(e, "at", Vector3.Zero));
					if (panel < 0) continue; // its panel couldn't be made
					VrCabKit.TwinPlace place = VrConductor.Panels[panel].Twin;
					if (e.Name == "Button") ParseButton(train, e, place);
					else ParseLamp(train, e, place);
				}
				VrConductor.Finish(train);
			}
			if (VrDoorPanel.KeyedForDriver)
			{
				VrKey.Build(train, -1, VrDoorPanel.KeyModel); // the driver's door key, on the belt
			}
			VrKeySwitch.Build(train); // a modelled key switch on each keyhole (DESIGN §17.26)
			foreach (XmlElement e in windows)
			{
				VrWindow.Configure(train, e);
			}
		}

		/// <summary>Where a door panel button or lamp's twin goes (conductor mode): its car, mirrored or not, the copied panel
		/// part it is lifted from, what its control number is moved on by, and the buzzer button's name.</summary>
		internal sealed class TwinPlace
		{
			internal int Car;
			internal bool Mirror;
			internal string From;
			internal int ControlOffset;
			internal string Buzzer;
			/// <summary>Which conductor's panel (its keyhole's number) and its keyhole in the car's own coordinates.</summary>
			internal int Index;
			internal Vector3 Keyhole;
			internal Vector3 Flip(Vector3 v) => Mirror ? new Vector3(-v.X, v.Y, -v.Z) : v;
			/// <summary>A door button or lamp on this panel: which side's doors (the wall it's on: 0 left, 1 right) and which
			/// cars (its column as you face the panel, on either wall: the left one 1, the front of the train up to and with
			/// the conductor's car; the right one -1, the cars behind it; 0 the middle one), from its place in the car
			/// (after Flip). The user's 4th headset test: "the left most buttons open cars 1-5 and the right most buttons
			/// open cars 6-10".</summary>
			/// <summary>The line between the panel's two columns, where the key switch isn't on it (the R62a's sits over
			/// the right-hand column; DESIGN §17.25). Null: the keyhole.</summary>
			internal Vector3? Middle;

			internal void Doors(Vector3 at, Vector3 push, out int side, out int half)
			{
				side = push.X > 0.0 ? 1 : 0;
				// facing the panel (looking along push, up +y), your right is up x push
				Vector3 right = new Vector3(push.Z, 0.0, -push.X);
				double across = Vector3.Dot(at - (Middle ?? Keyhole), right);
				half = across < -0.015 ? 1 : across > 0.015 ? -1 : 0;
			}
		}

		private static void ParseButton(TrainBase train, XmlElement e, TwinPlace twin)
		{
			ButtonDef b = new ButtonDef
			{
				Control = (int)Num(e, "control", Buttons.Count) + (twin?.ControlOffset ?? 0),
				Object = e.GetAttribute("object"),
				Push = Vector3.Normalize(Vec(e, "push", new Vector3(0, 0, 1))),
				Travel = Num(e, "travel", 0.004),
				Mode = string.Equals(e.GetAttribute("mode"), "hold", StringComparison.OrdinalIgnoreCase) ? Mode.Hold : Mode.Press,
				Latch = string.Equals(e.GetAttribute("latch"), "true", StringComparison.OrdinalIgnoreCase),
				Move = !string.Equals(e.GetAttribute("move"), "false", StringComparison.OrdinalIgnoreCase),
				Lamp = e.GetAttribute("lamp").ToLowerInvariant(),
				Name = e.GetAttribute("name")
			};
			if (b.Control < 0 || b.Control >= OpenBveApi.FunctionScripting.VrVariables.Control.Length)
			{
				Program.FileSystem.AppendToLogFile("VR: vr.xml button control " + b.Control + " is out of range (0-255); skipped.");
				return;
			}
			if (!Action(e.GetAttribute("action"), out b.Command, out b.Door))
			{
				Program.FileSystem.AppendToLogFile("VR: vr.xml button action '" + e.GetAttribute("action") + "' isn't known; skipped.");
				return;
			}
			if (string.IsNullOrEmpty(b.Name)) b.Name = b.Door != VrDoorPanel.Action.None ? b.Door.ToString() : b.Command.ToString();
			string from = e.GetAttribute("from");
			Vector3 at = Vec(e, "at", Vector3.Zero);
			if (twin != null)
			{
				b.Signal = string.Equals(b.Name, twin.Buzzer, StringComparison.OrdinalIgnoreCase);
				b.Name = "conductor " + b.Name;
				b.Car = twin.Car;
				b.Keyed = true;
				b.Push = twin.Flip(b.Push);
				at = twin.Flip(at);
				from = twin.From;
				b.Lock = twin.Index;
				if (b.Door != VrDoorPanel.Action.None)
				{
					// the conductor's panels: each works its own side of the train, the wall it's on; its left column cars
					// 1 to the conductor's, its right column the cars behind (Doors)
					twin.Doors(at, b.Push, out int side, out int half);
					b.Door = VrDoorPanel.OnSide(b.Door, side);
					b.Half = half;
				}
				b.Lamp = twin.Mirror ? VrDoorPanel.Swap(b.Lamp) : b.Lamp;
			}
			if (twin == null)
			{
				int lockNumber = VrDoorPanel.OnKeyedPanel(from, at);
				if (lockNumber >= 0)
				{
					b.Keyed = true; // a driver's door panel: dead until the door key is turned in its keyhole
					b.Lock = lockNumber;
				}
			}
			if (e.HasAttribute("from"))
			{
				VrCabLift.Lifted lifted = VrCabLift.Cut(train, b.Car, from, at, b.Push, Num(e, "radius", 0.012), b.Name, null, b.Control);
				if (lifted == null)
				{
					return;
				}
				AddTo(train, b.Car, lifted.Sleeve == null ? new List<AnimatedObject> { lifted.Cap } : new List<AnimatedObject> { lifted.Cap, lifted.Sleeve });
				b.Object = lifted.Cap.StateFiles[0];
				b.Lifted = true;
				b.SleeveDepth = lifted.SleeveDepth;
				b.Move = true;
			}
			Buttons.Add(b);
		}

		private static void ParseLamp(TrainBase train, XmlElement e, TwinPlace twin)
		{
			LampDef l = new LampDef
			{
				Control = (int)Num(e, "control", 200 + Lamps.Count) + (twin?.ControlOffset ?? 0),
				Light = e.GetAttribute("light").ToLowerInvariant(),
				Name = e.HasAttribute("name") ? e.GetAttribute("name") : "lamp " + Lamps.Count
			};
			if (l.Control < 0 || l.Control >= OpenBveApi.FunctionScripting.VrVariables.State.Length)
			{
				Program.FileSystem.AppendToLogFile("VR: vr.xml lamp control " + l.Control + " is out of range (0-255); skipped.");
				return;
			}
			Vector3 c = Vec(e, "color", new Vector3(255, 60, 40));
			OpenBveApi.Colors.Color24 color = new OpenBveApi.Colors.Color24((byte)Math.Max(0, Math.Min(255, c.X)), (byte)Math.Max(0, Math.Min(255, c.Y)), (byte)Math.Max(0, Math.Min(255, c.Z)));
			string from = e.GetAttribute("from");
			Vector3 at = Vec(e, "at", Vector3.Zero), push = Vector3.Normalize(Vec(e, "push", new Vector3(0, 0, 1)));
			if (twin != null)
			{
				l.Name = "conductor " + l.Name;
				l.Car = twin.Car;
				l.Keyed = true;
				at = twin.Flip(at);
				push = twin.Flip(push);
				from = twin.From;
				if (l.Light == "doorsleft" || l.Light == "doorsright")
				{
					// that half's doors on the panel's side aren't all shut
					twin.Doors(at, push, out int side, out int half);
					l.Light = "zone:" + side + ":" + half + ":" + twin.Car;
				}
				else if (twin.Mirror) l.Light = VrDoorPanel.Swap(l.Light);
			}
			VrCabLift.Lifted lens = VrCabLift.Cut(train, l.Car, from, at, push, Num(e, "radius", 0.014), l.Name, color, l.Control);
			if (lens == null)
			{
				return;
			}
			AddTo(train, l.Car, new List<AnimatedObject> { lens.Cap });
			Lamps.Add(l);
		}

		/// <summary>Command:Name (an OpenBVE command), Security:Key (a plugin key, e.g. A1), Door:OpenLeft ... (the door
		/// panel) or None.</summary>
		private static bool Action(string action, out Translations.Command command, out VrDoorPanel.Action door)
		{
			command = Translations.Command.None;
			door = VrDoorPanel.Action.None;
			if (string.IsNullOrEmpty(action))
			{
				return false;
			}
			if (string.Equals(action.Trim(), "None", StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
			int colon = action.IndexOf(':');
			string kind = colon < 0 ? "Command" : action.Substring(0, colon).Trim();
			string name = colon < 0 ? action.Trim() : action.Substring(colon + 1).Trim();
			if (string.Equals(kind, "Door", StringComparison.OrdinalIgnoreCase))
			{
				return Enum.TryParse(name, true, out door) && door != VrDoorPanel.Action.None;
			}
			if (string.Equals(kind, "Security", StringComparison.OrdinalIgnoreCase))
			{
				name = "Security" + name;
			}
			else if (!string.Equals(kind, "Command", StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}
			return Enum.TryParse(name, true, out command) && command != Translations.Command.None;
		}

		/// <summary>Adds an object to the driver's cab (its always-shown group), placed in the cab's coordinates.</summary>
		private static void Attach(TrainBase train, string path, Vector3 position, double yawDegrees, double pitchDegrees)
		{
			if (!train.Cars[train.DriverCar].CarSections.TryGetValue(CarSectionType.Interior, out CarSection cab) || cab.Groups == null || cab.Groups.Length == 0)
			{
				Program.FileSystem.AppendToLogFile("VR: no cab to attach " + path + " to.");
				return;
			}
			if (!File.Exists(path) || !Program.CurrentHost.LoadObject(path, System.Text.Encoding.UTF8, out UnifiedObject loaded))
			{
				Program.FileSystem.AppendToLogFile("VR: could not load " + path + " to attach.");
				return;
			}
			List<AnimatedObject> parts = new List<AnimatedObject>();
			if (loaded is AnimatedObjectCollection collection)
			{
				foreach (AnimatedObject o in collection.Objects)
				{
					if (o != null) parts.Add(o.Clone());
				}
			}
			else if (loaded is StaticObject s)
			{
				parts.Add(new AnimatedObject(Program.CurrentHost) { States = new[] { new ObjectState(s) }, CurrentState = 0, StateFiles = new[] { path } });
			}
			else
			{
				Program.FileSystem.AppendToLogFile("VR: " + path + " is not a static or animated object; not attached.");
				return;
			}
			// Placement: after the part's own animation (its state translation), turn it and move it into place. The same
			// mirrored-z convention as the animated file parser (Translation = CreateTranslation(x, y, -z)).
			Matrix4D place = Matrix4D.Identity;
			if (pitchDegrees != 0.0) place *= Matrix4D.CreateFromAxisAngle(new Vector3(1, 0, 0), -pitchDegrees * Math.PI / 180.0);
			if (yawDegrees != 0.0) place *= Matrix4D.CreateFromAxisAngle(new Vector3(0, 1, 0), -yawDegrees * Math.PI / 180.0);
			place *= Matrix4D.CreateTranslation(position.X, position.Y, -position.Z);
			foreach (AnimatedObject o in parts)
			{
				foreach (ObjectState state in o.States)
				{
					state.Translation *= place;
				}
			}
			AddTo(train, -1, parts);
			Attached += parts.Count;
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR: attached {0} ({1} part(s)) to the cab at {2}.", Path.GetFileName(path), parts.Count, position));
		}

		/// <summary>Adds parts (already placed) to the driver's cab (car -1) or that car's body, in its always-shown group.</summary>
		internal static void AddTo(TrainBase train, int car, List<AnimatedObject> parts)
		{
			if (car >= train.Cars.Length || !train.Cars[car < 0 ? train.DriverCar : car].CarSections.TryGetValue(car < 0 ? CarSectionType.Interior : CarSectionType.Exterior, out CarSection cab) ||
			    cab.Groups == null || cab.Groups.Length == 0)
			{
				return;
			}
			ElementsGroup group = cab.Groups[0];
			int first = group.Elements?.Length ?? 0;
			AnimatedObject[] elements = new AnimatedObject[first + parts.Count];
			if (first > 0) Array.Copy(group.Elements, elements, first);
			for (int i = 0; i < parts.Count; i++)
			{
				AnimatedObject o = parts[i];
				o.IsPartOfTrain = true;
				// never left out of a far car as a small part (CarBase.LeaveOut): the conductor's panel copy in car 5 is
				// small, and left out it was never placed, so the view never went to the post (the user's R211A run,
				// 2026-12-16; DESIGN §17.28)
				o.VrDetail = 2;
				Program.CurrentHost.CreateDynamicObject(ref o.internalObject);
				o.Initialize(o.StateFunction == null ? 0 : Math.Max(0, o.CurrentState), cab.Type, false);
				elements[first + i] = o;
			}
			group.Elements = elements;
		}

		internal static double Num(XmlElement e, string name, double fallback)
		{
			string s = e.GetAttribute(name);
			return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;
		}

		internal static Vector3 Vec(XmlElement e, string name, Vector3 fallback)
		{
			string[] p = e.GetAttribute(name).Split(',');
			if (p.Length != 3) return fallback;
			double[] v = new double[3];
			for (int i = 0; i < 3; i++)
			{
				if (!double.TryParse(p[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v[i])) return fallback;
			}
			return new Vector3(v[0], v[1], v[2]);
		}
	}
}
