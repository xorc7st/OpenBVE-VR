// OpenBVE VR: a train's VR description, vr.xml (step 9, DESIGN §11a).
//
// vr.xml says what a train's cab has for VR on top of its own files: extra parts to attach to the cab (<Attach>) and the
// pushable buttons (<Button>). It is looked for first in the train's own folder (a train author can ship one), then in our
// kit, Data\VrKit\<train folder name>\vr.xml, so nothing in the train's folder has to change. A train in a folder of another
// name gets the kit made for the same cab (<Cab part shape>, VrCabShape, DESIGN §17.49).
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
//            Intercom:PA | Intercom:IC: a talk button, with mode="hold": your microphone while it's held in, out of every
//            car's speakers (PA) or the other cabs' (IC); never needs the door key (VrIntercom, DESIGN §17.43).
//   mode     hold: the command is held while the button is in (a horn); press: a short press when it clicks (a switch).
//   latch    true: it stays in after a click, until clicked again.
//   move     false: the part already moves by its own animation, so don't move it as well.
//   lamp     headlights | latched | pressed | doorsleft | doorsright | doorenable | closing: what lights its lamp
//            (vrstate[n]).
//   from, at, radius  (instead of object) the cap is part of a bigger cab part, file `from`: lift out what lies within
//            `radius` (metres) of the line through `at` (the part's own coordinates) along `push` (see VrCabLift).
//   shape    square: a painted cap made there is a square, `radius` from its middle to its sides.
//   color    (with from and lamp) the cap itself lights up in this colour while its lamp is on.
//   conductor, conductorat  (a talk button) the same button on the conductor's car's own cab: that body's part, and the
//            place on it if it isn't `at` (as if the car ran forward).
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
//   the parts' own coordinates, the same for the cab and those parts). slide="x,y,z": the way it comes down, along a wall
//   that leans, instead of straight down.
// <Window part photo size frame pane sill control conductor driver name>: a window only painted on the wall (DESIGN §17.41):
//   a sash is made from the wall's picture `photo`; frame, pane, sill and cut (what the wall loses; the top bar if
//   not given) are pixels of it (`size` wide and high). The
//   conductor's is vrstate[control + 2]; driver="none": only the conductor's.
// <Tod source plugin beep from to lift screen>: the R142's TOD (its pages, touch zones, route system plugin and its
//   sounds) fitted onto this cab's TOD picture (step 11, VrTod). <TodSounds beep>: the R142's own TOD beep.
// <Cord control name from texture travel action>: a pull cord (the SMEE horn): what of the cab part `from` is drawn with
//   the picture `texture`, pulled down by hand up to `travel`; `action` (Command:...) is held while it's past half way,
//   and it springs back up when let go (step 12, VrCord).
// <Reverser part photo size pivot shape arrow neutral forward cover clean mark rise>: the arrow of the newer trains'
//   reverser, only painted on the console, made into one that stands up and turns by hand (VrReverser, DESIGN §17.43).
//   `shape` is its outline in millimetres from what it turns about, tip first, then round by its right: towards the tip,
//   to the right. `rise` its height (metres). The rest are pixels of the picture `photo` (`size` wide and high): `pivot`
//   what it turns about, `arrow` the painted top's corners (as in shape), `neutral` and `forward` where the tip points in
//   those positions (reverse is as far the other way), `cover` the outline painted over so the flat arrow is gone, with
//   the picture's `clean` (right, down) pixels away, `mark` the labels' dots the painted arrow hides, copied from
//   others, seven numbers each: from x, y, half its width, height, to x, y, and 1 (or -1: turned left for right). top="1":
//   the console is two sheets, and the upper one is meant.
// <Handle turn>: the grip of the train's one handle lies fore and aft, and has to be turned across by hand, to face the front
//   window, before it moves; vrstate[turn] is how far it's turned, 0 to 1 (VrCabHandle, DESIGN §17.58).
// <Cover part photo size rect patches name>: something only painted on the cab's photo, painted out of it with other pieces of
//   the same photo: where the kit has a real one, such as the R160A's master controller (VrCover, DESIGN §17.58).
// <RollSign>, <FrontSign>: the older trains' roll signs and front sign, changed by hand (VrRollsign, VrFrontSign,
//   DESIGN §17.53).
// <ProgramSign>, <ProgramFront>, <ProgramRoute>: the newer trains' signs, and a train's own list of programs (VrProgram,
//   DESIGN §17.54).
// <Remove part texture car>: what of the cab part `part` (with car="n": of that car's body, 0 the first) is drawn with the picture `texture` isn't drawn (nor in your way):
//   scenery made only for the seated desktop view, such as the R62a's painted picture of its own interior, which stands
//   1.5 m long in the aisle behind the driver (DESIGN §17.42).
// <Conductor> and its <Panel>s also take: shift="x,y,z", where the car body's own cab has that panel a little elsewhere
//   than the driver's cab (added to every place on it, in the driver's cab's coordinates); only="a.png;b.png", the
//   pictures to copy (else everything in the box); clear="a.png;b.png" with clearmin, clearmax: what of the body's own
//   panel (its part `onto`, in that file's coordinates) the copy takes the place of (DESIGN §17.42). And cab="a;b": the car's
//   body has no cab inside: it gets these parts of the driver's, under the same names (DESIGN §17.58).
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
			/// <summary>A talk button: the line it opens while held in (VrIntercom).</summary>
			internal VrIntercom.Line Talk;
			/// <summary>A conductor's door button: the cars it works, 1 the front part of the train, -1 the back part, 0 the
			/// whole train; its own car goes with the part its doors are in, seen from the panel (VrDoorPanel.Front).</summary>
			internal int Half;
			/// <summary>Lifted out of a bigger part: its stretched wall, and how deep that is (0 if none).</summary>
			internal bool Lifted;
			internal double SleeveDepth;
		}

		internal sealed class LampDef
		{
			internal int Car = -1;
			/// <summary>It's on a door panel with this keyhole (VrKey.OnAt): dark while the panel is off. -1: none.</summary>
			internal int Lock = -1;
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
			VrCarDoors.Lend(train); // cars whose doors the train's files leave standing still (DESIGN §17.42)
			global::TrainManager.Car.CarBase.VrOwnDoors = true; // each car's doors show its own state (half-train doors, partial close)
			bool loaded = LoadKit(train);
			VrPlatformMonitor.Build(train); // platform CCTV monitors at every station, driver mode (DESIGN §17.28)
			VrRouteButtons.Build(train); // the route's punch boxes (its VR file, DESIGN §17.33)
			// One body (§17.17): what of the driver car's body lies on the cab comes out of it, for every train; after the
			// kit, so the parts it lifts out of the cab (windows, buttons) count as the cab. Both have to be in place, so it
			// waits for the cab view if that isn't on yet.
			if (VrConductor.Active)
			{
				// conductor mode: the driver's cab isn't shown (VrConductor.HideCab), so car 1 keeps its whole body
			}
			else if (VrRenderer.Alone && !VrSelfTest.Requested)
			{
				// no headset: the cab and the body are never drawn together, so the train stays as its files have it, as in
				// OpenBVE itself (DESIGN §17.48). Should a headset turn up after all, it's done at its first frame in the cab.
				VrOneBody.Pending = train;
				Program.FileSystem.AppendToLogFile("VR: one body: no headset, so the train is left whole.");
			}
			else if (train.Cars[train.DriverCar].CurrentCarSection == LibRender2.Trains.CarSectionType.Interior)
			{
				VrOneBody.PlaceAndApply(train);
			}
			else
			{
				VrOneBody.Pending = train;
			}
			if (VrOneBody.Pending == null) VrWalk.StartAll(train);
			if (!VrRenderer.Alone || VrSelfTest.Requested)
			{
				VrRadio.Build(train); // the crew's radio, on the belt (DESIGN §17.51)
				VrRollsign.Build(train); // and the key for the roll signs (DESIGN §17.53)
				VrPhoto.Build(train); // and the camera on your chest (DESIGN §17.56)
			}
			VrProgram.Build(train); // what the newer trains' signs say (DESIGN §17.54)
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
			VrCabLift.Removals.Clear();
			VrCord.Reset();
			VrReverser.Reset();
			VrCover.Reset();
			VrCabHandle.TurnControl = -1;
			VrIntercom.Close();
			VrRadio.Reset();
			VrRollsign.Reset();
			VrFrontSign.Reset();
			VrPhoto.Reset();
			VrProgram.Reset();
			Source = null;
			Division = "";
			Attached = 0;
			Faults = 0;
			string file = Find(train.TrainFolder);
			if (file == null)
			{
				Program.FileSystem.AppendToLogFile("VR: no vr.xml for this train (looked in its folder and in Data\\VrKit).");
				NoConductor();
				return false;
			}
			if (train.CurrentDirection == OpenBveApi.Routes.TrackDirection.Reverse)
			{
				// OpenBVE turns the train round for such a route: the panels hung 14 m away, at the car's other end (DESIGN §17.44)
				Program.FileSystem.AppendToLogFile("VR: this route runs the other way round (Options.ReverseDirection): the train's VR kit is left out.");
				VrNotice.Show("This route turns the train round:\nits door panel and buttons don't work by hand.", 8.0);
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
				// nothing of it is left half made: no panel that takes the doors from the train, no conductor's post without
				// buttons (DESIGN §17.44)
				Program.FileSystem.AppendToLogFile("VR: vr.xml " + file + " could not be read: " + ex.Message);
				Buttons.Clear();
				Lamps.Clear();
				VrDoorPanel.Reset();
				VrConductor.Reset();
				VrAiConductor.Reset();
				VrWindow.Reset();
				VrCord.Reset();
				VrReverser.Reset();
				VrCover.Reset();
				VrCabHandle.TurnControl = -1;
				VrTod.Reset();
				VrRollsign.Reset();
				VrFrontSign.Reset();
				VrProgram.Reset();
				VrCabLift.Rebuild();
				NoConductor();
				VrNotice.Show("This train's VR controls couldn't be loaded:\nits vr.xml is damaged. Run Setup again.", 12.0);
				return false;
			}
			NoConductor();
			if (Faults > 0) VrNotice.Show(Faults + (Faults == 1 ? " part" : " parts") + " of this train's VR controls couldn't be loaded.\nRun Setup again if something is missing.", 10.0);
			if (Buttons.Exists(b => b.Talk != VrIntercom.Line.None)) VrIntercom.Prepare(); // the microphone, ready but not running
			// the clicks: read in now, so that the first press of a button is heard
			string common = Path.Combine(Path.Combine(Program.FileSystem.DataFolder, "VrKit"), "Common");
			if (Program.Sounds != null && Directory.Exists(common)) foreach (string wav in Directory.GetFiles(common, "*.wav")) VrCabButtons.ClickSound(Path.GetFileName(wav));
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR: loaded {0}: division {1}, {2} part(s) attached, {3} button(s), {4} lamp(s){5}{6}.",
				file, Division.Length > 0 ? Division : "-", Attached, Buttons.Count, Lamps.Count, VrDoorPanel.Configured ? ", a door panel" : "",
				VrConductor.Configured ? ", a conductor's panel in car " + VrConductor.Car : ""));
			return true;
		}

		/// <summary>Elements of the vr.xml that went wrong and were left out (the log says which).</summary>
		internal static int Faults;

		/// <summary>One element of the vr.xml: if it goes wrong (a mistyped number, a file that can't be written), it's left
		/// out and the rest still loads.</summary>
		private static void Try(XmlElement e, Action load, Action undo = null)
		{
			try
			{
				load();
			}
			catch (Exception ex)
			{
				Faults++;
				string name = e == null ? "" : e.GetAttribute("name");
				Program.FileSystem.AppendToLogFile("VR: vr.xml " + (e == null ? "the key switches" : "<" + e.Name + (name.Length > 0 ? " name=\"" + name + "\"" : "") + ">") + " left out: " + ex.GetType().Name + ": " + ex.Message);
				undo?.Invoke();
			}
		}

		/// <summary>/vrrole=conductor on a train with no conductor's panel: say so (the AI still drives).</summary>
		private static void NoConductor()
		{
			if (VrConductor.Requested && !VrConductor.Configured)
			{
				Program.FileSystem.AppendToLogFile("VR: conductor mode asked for, but this train's vr.xml has no <Conductor> panel: the AI drives and the doors are its own.");
				VrNotice.Show("This train has no conductor's panel:\nthe computer drives and works the doors.", 8.0);
			}
			VrAiConductor.Loaded(); // driver + AI conductor: on, or why not
		}

		/// <summary>The vr.xml for a train's folder: its own, or our kit named after that folder, or the kit made for the same
		/// cab (VrCabShape). Null: none.</summary>
		internal static string Find(string folder)
		{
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
			return File.Exists(kit) ? kit : VrCabShape.KitFor(folder);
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
			VrCabShape.Rename(train, doc);
			Division = root.GetAttribute("division").Trim().ToUpperInvariant();
			string folder = Path.GetDirectoryName(file) ?? "";
			// The conductor's panel is copied first, before buttons are lifted (folded) out of the driver's panel; the door
			// panel too, so its keyhole is known when the buttons round it are read.
			foreach (XmlNode node in root.ChildNodes)
			{
				if (node is XmlElement c && c.Name == "Conductor")
				{
					Try(c, () => VrConductor.Configure(train, c, folder), VrConductor.Reset);
				}
				if (node is XmlElement d && d.Name == "Doors")
				{
					Try(d, () => VrDoorPanel.Configure(train, d, folder), VrDoorPanel.Reset);
				}
				if (node is XmlElement p && p.Name == "DoorPanel")
				{
					Try(p, () => VrDoorPanel.ConfigurePanel(p));
				}
			}
			List<XmlElement> twins = new List<XmlElement>(), windows = new List<XmlElement>(), talk = new List<XmlElement>();
			foreach (XmlNode node in root.ChildNodes)
			{
				if (node is XmlElement e)
				{
					Try(e, () => Element(train, e, folder, twins, windows, talk), e.Name == "Tod" ? VrTod.Reset : (Action)null);
				}
			}
			if (VrConductor.Configured)
			{
				VrConductor.DropUnmade();
				foreach (XmlElement e in twins)
				{
					Try(e, () =>
					{
						int panel = VrConductor.PanelOf(e.GetAttribute("from"), Vec(e, "at", Vector3.Zero));
						if (panel < 0) return; // its panel couldn't be made
						VrCabKit.TwinPlace place = VrConductor.Panels[panel].Twin;
						if (e.Name == "Button") ParseButton(train, e, place);
						else ParseLamp(train, e, place);
					});
				}
				// talk buttons away from the door panels: the conductor's car's own cab has the same panel
				foreach (XmlElement e in talk)
				{
					TwinPlace first = VrConductor.Twin;
					if (first == null) break;
					Try(e, () => ParseButton(train, e, new TwinPlace
					{
						Car = first.Car, Mirror = first.Mirror, From = e.GetAttribute("conductor"), ControlOffset = first.ControlOffset, Buzzer = first.Buzzer,
						Shift = Vec(e, "conductorat", Vec(e, "at", Vector3.Zero)) - Vec(e, "at", Vector3.Zero)
					}));
				}
				VrConductor.Finish(train);
			}
			if (VrDoorPanel.KeyedForDriver)
			{
				VrKey.Build(train, -1, VrDoorPanel.KeyModel); // the driver's door key, on the belt
			}
			Try(null, () => VrKeySwitch.Build(train)); // a modelled key switch on each keyhole (DESIGN §17.26)
			foreach (XmlElement e in windows)
			{
				Try(e, () => VrWindow.Configure(train, e));
			}
		}

		/// <summary>One element of the vr.xml, in the order they stand in it.</summary>
		private static void Element(TrainBase train, XmlElement e, string folder, List<XmlElement> twins, List<XmlElement> windows, List<XmlElement> talk)
		{
			switch (e.Name)
			{
				case "Attach":
					Attach(train, Path.Combine(folder, e.GetAttribute("object")), Vec(e, "position", Vector3.Zero), Num(e, "yaw", 0.0), Num(e, "pitch", 0.0));
					VrConductor.Attached(train, e.GetAttribute("object"));
					break;
				case "Button":
					ParseButton(train, e, null);
					if (e.HasAttribute("conductor")) talk.Add(e);
					else if (VrConductor.PanelOf(e.GetAttribute("from"), Vec(e, "at", Vector3.Zero)) >= 0) twins.Add(e);
					break;
				case "Lamp":
					ParseLamp(train, e, null);
					if (VrConductor.PanelOf(e.GetAttribute("from"), Vec(e, "at", Vector3.Zero)) >= 0) twins.Add(e);
					break;
				case "Cab":
					break; // what the kit is known by (VrCabShape)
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
				case "Reverser":
					VrReverser.Configure(train, e);
					break;
				case "Cover":
					VrCover.Configure(train, e);
					break;
				case "Handle":
					int turn = (int)Num(e, "turn", -1);
					if (!InRange(e, turn)) break;
					VrCabHandle.TurnControl = turn;
					OpenBveApi.FunctionScripting.VrVariables.State[turn] = 0.0;
					break;
				case "Remove":
					int of = (int)Num(e, "car", -1);
					VrCabLift.Remove(train, of, e.GetAttribute("part"), null, null, e.GetAttribute("texture"), (of < 0 ? "the cab's " : "car " + (of + 1) + "'s ") + e.GetAttribute("texture"));
					break;
				case "RollSign":
					VrRollsign.Configure(train, e);
					break;
				case "FrontSign":
					VrFrontSign.Configure(train, e);
					break;
				case "ProgramSign":
					VrProgram.Configure(train, e);
					break;
				case "ProgramFront":
					VrProgram.Front(train, e);
					break;
				case "ProgramRoute":
					VrProgram.Route(e);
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
			/// <summary>How far the panel sits in the car's body from where it is in the driver's cab (vr.xml shift=).</summary>
			internal Vector3 Shift;
			/// <summary>A place on the driver's panel, on the copy; and a direction.</summary>
			internal Vector3 Flip(Vector3 v) => Turn(v + Shift);
			internal Vector3 Turn(Vector3 v) => Mirror ? new Vector3(-v.X, v.Y, -v.Z) : v;
			/// <summary>A door button or lamp on this panel: which side's doors (the wall it's on: 0 left, 1 right) and which
			/// cars: those on the button's own side of you as you face the panel (1 the front part of the train, -1 the back
			/// part; 0 a middle button), from its place in the car (after Flip). On the right wall the front of the train is
			/// to your left, on the left wall to your right. (The left column was the front cars on either wall until the
			/// user's headset run of 2026-12-23: "if i press the left doors button it opens the right, vise versa";
			/// DESIGN §17.42.)</summary>
			/// <summary>The line between the panel's two columns, where the key switch isn't on it (the R62a's sits over
			/// the right-hand column; DESIGN §17.25). Null: the keyhole.</summary>
			internal Vector3? Middle;

			internal void Doors(Vector3 at, Vector3 push, out int side, out int half)
			{
				side = push.X > 0.0 ? 1 : 0;
				// facing the panel (looking along push, up +y), your right is up x push
				Vector3 right = new Vector3(push.Z, 0.0, -push.X);
				double across = Vector3.Dot(at - (Middle ?? Keyhole), right);
				int column = across < -0.015 ? -1 : across > 0.015 ? 1 : 0; // the left one, the right one
				half = side == 1 ? -column : column;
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
			if (!Does(e.GetAttribute("action"), out b.Command, out b.Door, out b.Talk))
			{
				Program.FileSystem.AppendToLogFile("VR: vr.xml button action '" + e.GetAttribute("action") + "' isn't known; skipped.");
				return;
			}
			if (string.IsNullOrEmpty(b.Name)) b.Name = b.Talk != VrIntercom.Line.None ? b.Talk.ToString() : b.Door != VrDoorPanel.Action.None ? b.Door.ToString() : b.Command.ToString();
			string from = e.GetAttribute("from");
			Vector3 at = Vec(e, "at", Vector3.Zero);
			if (twin != null)
			{
				b.Signal = string.Equals(b.Name, twin.Buzzer, StringComparison.OrdinalIgnoreCase);
				b.Name = "conductor " + b.Name;
				b.Car = twin.Car;
				b.Keyed = b.Talk == VrIntercom.Line.None; // you can talk without the door key
				b.Push = twin.Turn(b.Push);
				at = twin.Flip(at);
				from = twin.From;
				b.Lock = twin.Index;
				if (b.Door != VrDoorPanel.Action.None)
				{
					// the conductor's panels: each works its own side of the train, the wall it's on; each column the cars on
					// that side of you (Doors)
					twin.Doors(at, b.Push, out int side, out int half);
					b.Door = VrDoorPanel.OnSide(b.Door, side);
					b.Half = half;
				}
				b.Lamp = twin.Mirror ? VrDoorPanel.Swap(b.Lamp) : b.Lamp;
			}
			if (twin == null && b.Talk == VrIntercom.Line.None)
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
				VrCabLift.Lifted lifted = VrCabLift.Cut(train, b.Car, from, at, b.Push, Num(e, "radius", 0.012), b.Name, null, b.Control,
					string.Equals(e.GetAttribute("shape"), "square", StringComparison.OrdinalIgnoreCase), e.HasAttribute("color") && b.Lamp.Length > 0 ? Colour(e, Vector3.Zero) : (OpenBveApi.Colors.Color24?)null);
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
			OpenBveApi.Colors.Color24 color = Colour(e, new Vector3(255, 60, 40));
			string from = e.GetAttribute("from");
			Vector3 at = Vec(e, "at", Vector3.Zero), push = Vector3.Normalize(Vec(e, "push", new Vector3(0, 0, 1)));
			if (twin != null)
			{
				l.Name = "conductor " + l.Name;
				l.Car = twin.Car;
				l.Lock = twin.Index;
				at = twin.Flip(at);
				push = twin.Turn(push);
				from = twin.From;
				if (l.Light == "doorsleft" || l.Light == "doorsright")
				{
					// that half's doors on the panel's side aren't all shut
					twin.Doors(at, push, out int side, out int half);
					l.Light = "zone:" + side + ":" + half + ":" + twin.Car;
				}
				else if (twin.Mirror) l.Light = VrDoorPanel.Swap(l.Light);
			}
			else if (l.Light == "doorenable" || l.Light == "closing")
			{
				// the driver's door panels are dead without the key, and their DOOR ENABLE lamps dark; the ones that say doors
				// are open show that always
				l.Lock = VrDoorPanel.OnKeyedPanel(from, at);
			}
			VrCabLift.Lifted lens = VrCabLift.Cut(train, l.Car, from, at, push, Num(e, "radius", 0.014), l.Name, color, l.Control);
			if (lens == null)
			{
				return;
			}
			AddTo(train, l.Car, new List<AnimatedObject> { lens.Cap });
			Lamps.Add(l);
		}

		private static OpenBveApi.Colors.Color24 Colour(XmlElement e, Vector3 fallback)
		{
			Vector3 c = Vec(e, "color", fallback);
			return new OpenBveApi.Colors.Color24((byte)Math.Max(0, Math.Min(255, c.X)), (byte)Math.Max(0, Math.Min(255, c.Y)), (byte)Math.Max(0, Math.Min(255, c.Z)));
		}

		/// <summary>Command:Name (an OpenBVE command), Security:Key (a plugin key, e.g. A1), Door:OpenLeft ... (the door
		/// panel), Intercom:PA or IC (a talk button) or None.</summary>
		private static bool Does(string action, out Translations.Command command, out VrDoorPanel.Action door, out VrIntercom.Line talk)
		{
			command = Translations.Command.None;
			talk = VrIntercom.Line.None;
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
			if (string.Equals(kind, "Intercom", StringComparison.OrdinalIgnoreCase))
			{
				return Enum.TryParse(name, true, out talk) && talk != VrIntercom.Line.None;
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

		/// <summary>The crew's own things, which hang on the belt or the chest or go about in a hand: added to a car, but no part of
		/// it.</summary>
		internal static bool Carried(AnimatedObject o) => VrRadio.Is(o) || VrRollsign.Is(o) || VrPhoto.Is(o);

		/// <summary>A model placed with its origin and its axes here (a part's own coordinates to these; objects have z mirrored:
		/// VrCabTouch.ModelToWorld).</summary>
		internal static Matrix4D Matrix(Vector3 o, Vector3 x, Vector3 y, Vector3 z) => new Matrix4D(
			new Vector4(x.X, x.Y, -x.Z, 0),
			new Vector4(y.X, y.Y, -y.Z, 0),
			new Vector4(-z.X, -z.Y, z.Z, 0),
			new Vector4(o.X, o.Y, -o.Z, 1));

		/// <summary>Puts a part here in the world, for this frame.</summary>
		internal static void Put(AnimatedObject part, Vector3 o, Vector3 x, Vector3 y, Vector3 z)
		{
			ObjectState s = part.internalObject;
			s.Rotate = Matrix4D.Identity;
			s.Scale = Matrix4D.Identity;
			s.Translation = Matrix(o, x, y, z);
		}

		/// <summary>Are these control numbers (vrstate[n], and `more` after it) there to use? Logged if not.</summary>
		internal static bool InRange(XmlElement e, int control, int more = 0)
		{
			if (control >= 0 && control + more < OpenBveApi.FunctionScripting.VrVariables.State.Length) return true;
			Faults++;
			Program.FileSystem.AppendToLogFile("VR: vr.xml <" + e.Name + "> control " + control + (more > 0 ? " to " + (control + more) : "") + " is out of range (0-255); skipped.");
			return false;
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
