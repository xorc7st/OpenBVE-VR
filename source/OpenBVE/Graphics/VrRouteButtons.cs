// OpenBVE VR: buttons on the route: punch boxes (DESIGN §17.33, docs/route-vr-xml.md).
//
// A route's VR file (VrRouteFile) lists "interactables": things beside the line with buttons, such as the punch box by a
// home signal where the T/O asks for a route. The route draws the box itself (an ordinary free object, with holes or
// rings where the buttons go); here, at load, each button gets a cap of its own, an object of the world, and in play:
//   - a pointing fingertip pushes a cap in along its push direction by the cab buttons' rules (VrCabButtons, DESIGN
//     §11b): it must come in through the front face, the cap follows it in, it fires once at 60% of the travel (a click in the hand), re-arms below 30%, springs back (or, a
//     latching one, stays in until pushed again). Only buttons within a few metres of a fingertip are looked at;
//   - firing does what the button lists: <SetPoints> moves points (the route's Track.Switch, turned with Toggle() until
//     it's set the way asked), <Message> shows a sign over the box (and in the log). If any of its points can't be set
//     (a train stands over them, they're a fixed route, or the route hasn't got them) the whole press does nothing and
//     the sign says why;
//   - a button with lamp="true" lights while everything it sets is set that way.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Text;
using LibRender2;
using OpenBveApi.Colors;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveVr;
using RouteManager2.Tracks;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;
using Vector4 = OpenBveApi.Math.Vector4;

namespace OpenBve.Graphics
{
	internal static class VrRouteButtons
	{
		private const double Fire = 0.6, Rearm = 0.3;
		private const double EdgeIn = 0.006, EdgeOut = 0.015;
		/// <summary>How far a cap goes in, and how deep its body runs back from its face (the file gives the face at rest).</summary>
		internal const double Travel = 0.008, BodyDepth = 0.03;
		private const double LatchedDepth = 0.4, SpringTime = 0.025;
		/// <summary>Buttons are looked at only with a fingertip this near their box; caps are drawn within ShowReach of you.</summary>
		private const double CheckReach = 4.0, ShowReach = 250.0, SignTime = 5.0;

		internal sealed class Interactable
		{
			internal VrRouteFile.InteractableDef Def;
			internal Vector3 O, X, Y, Z;
			internal bool FromObject;
			internal readonly List<Button> Buttons = new List<Button>();
			/// <summary>Where its sign shows: over its highest button.</summary>
			internal Vector3 SignAt;
			/// <summary>How far its furthest button is from its origin (a panel on a long model).</summary>
			internal double Reach;
		}

		internal sealed class Button
		{
			internal VrRouteFile.ButtonDef Def;
			internal Interactable Owner;
			/// <summary>The cap's front face at rest, the way it's pushed in, and its own right and up (world).</summary>
			internal Vector3 Face, Push, Right, Up;
			internal ObjectState Dark, Lit;
			internal bool DarkShown, LitShown;
			internal int Holder = -1;
			internal double FingerDepth, Depth;
			internal bool Armed = true, Latched, LampOn;
			internal readonly double[] PrevA = { -1, -1 };
			/// <summary>Fired; refused.</summary>
			internal int Presses, Refusals;
			internal int SetCount;
		}

		internal static readonly List<Interactable> Items = new List<Interactable>();
		/// <summary>How far each hand was pushed back this frame so it stops at a cap's bottom (world, metres).</summary>
		internal static readonly Vector3[] HandStop = new Vector3[2];
		/// <summary>Self-test only: a pointing right fingertip (world).</summary>
		internal static Vector3? FakeTip;
		/// <summary>Totals: presses fired, refused, points moved.</summary>
		internal static int Presses, Refused, PointsMoved;
		/// <summary>The last sign shown (a message or why a press did nothing), and whether it's up.</summary>
		internal static string LastSign = "";
		internal static bool SignShown => sign != null && signLeft > 0.0;
		/// <summary>The press refused for a train over the points (the self-test reads it).</summary>
		internal static string LastRefusal = "";

		private sealed class Sign
		{
			internal ObjectState State;
			internal bool Shown;
		}
		private static readonly Dictionary<string, Sign> signs = new Dictionary<string, Sign>();
		private static Sign sign;
		private static double signLeft;
		private static Vector3 signAt;
		private static string folder;
		private static int made;
		private static TrainBase builtFor;

		internal static void Reset()
		{
			NewRenderer r = Program.Renderer;
			foreach (Interactable i in Items)
			{
				foreach (Button b in i.Buttons)
				{
					if (b.DarkShown && b.Dark != null) r.VisibleObjects.HideObject(b.Dark);
					if (b.LitShown && b.Lit != null) r.VisibleObjects.HideObject(b.Lit);
				}
			}
			foreach (Sign s in signs.Values)
			{
				if (s != null && s.Shown) r.VisibleObjects.HideObject(s.State);
			}
			Items.Clear();
			signs.Clear();
			sign = null;
			signLeft = 0.0;
			Presses = Refused = PointsMoved = 0;
			LastSign = LastRefusal = "";
			FakeTip = null;
			builtFor = null;
			HandStop[0] = HandStop[1] = Vector3.Zero;
		}

		/// <summary>At load (the GL thread, with the train): a cap for every button of every interactable the route's VR file has.</summary>
		internal static void Build(TrainBase train)
		{
			if (builtFor == train && train != null) return;
			Reset();
			builtFor = train;
			if (VrRouteFile.Interactables.Count == 0) return;
			folder = Path.Combine(Path.GetTempPath(), "OpenBveVr");
			try
			{
				Directory.CreateDirectory(folder);
			}
			catch (Exception ex)
			{
				Log("route buttons: there's nowhere to put their files, so they have no caps: " + ex.Message);
			}
			int caps = 0, fromObjects = 0;
			foreach (VrRouteFile.InteractableDef d in VrRouteFile.Interactables)
			{
				if (!VrRouteFile.PlaceOf(d.At, out Vector3 o, out Vector3 x, out Vector3 y, out Vector3 z, out bool fromObject))
				{
					Log("interactable " + d.Name + " couldn't be placed; its buttons are left out.");
					continue;
				}
				Interactable it = new Interactable { Def = d, O = o, X = x, Y = y, Z = z, FromObject = fromObject };
				if (fromObject) fromObjects++;
				else if (d.At.Object.Length > 0) Log("interactable " + d.Name + ": its model " + d.At.Object + " wasn't found on the route near its place; placed from the file's numbers.");
				double top = double.MinValue;
				Button highest = null;
				foreach (VrRouteFile.ButtonDef bd in d.Buttons)
				{
					Button b = new Button { Def = bd, Owner = it };
					b.Face = o + x * bd.At.X + y * bd.At.Y + z * bd.At.Z;
					b.Push = Vector3.Normalize(x * bd.Push.X + y * bd.Push.Y + z * bd.Push.Z);
					// the cap's own up: the box's up, square to the push (else the box's forward)
					Vector3 up = y - b.Push * Vector3.Dot(y, b.Push);
					if (up.NormSquared() < 1e-6) up = z - b.Push * Vector3.Dot(z, b.Push);
					b.Up = Vector3.Normalize(up);
					// as you look in along the push, its right (in this world right = Cross(up, the way you look))
					b.Right = Vector3.Normalize(Vector3.Cross(b.Up, b.Push));
					if (MakeCaps(b)) caps++;
					it.Buttons.Add(b);
					it.Reach = Math.Max(it.Reach, (b.Face - o).Norm());
					if (bd.At.Y > top)
					{
						top = bd.At.Y;
						highest = b;
					}
				}
				it.SignAt = o + y * ((top > double.MinValue ? top : 1.5) + 0.32);
				if (it.Reach > CheckReach) it.SignAt = highest.Face + y * 0.32; // (its origin is far from its buttons)
				Items.Add(it);
			}
			// the signs its buttons can show, made now: the first press of each stopped the picture for a moment
			foreach (Interactable it in Items)
			{
				foreach (Button b in it.Buttons)
				{
					foreach (VrRouteFile.ActionDef a in b.Def.Actions)
					{
						string text = a.Kind == VrRouteFile.ActionKind.Message ? a.Text : TrainOver(a.Name);
						if (!string.IsNullOrEmpty(text) && !signs.ContainsKey(text)) signs[text] = MakeSign(text);
					}
				}
			}
			Log(string.Format(CultureInfo.InvariantCulture, "route buttons: {0} interactable(s), {1} cap(s) made, {2} placed on their own model.", Items.Count, caps, fromObjects));
		}

		/// <summary>The cap, dark and lit: a round cap (its front at z 0 in its own frame, z out of it) with its label.</summary>
		private static bool MakeCaps(Button b)
		{
			try
			{
				string label = LabelPicture(b.Def.Label);
				b.Dark = LoadCap(b, label, false);
				b.Lit = b.Def.Lamp ? LoadCap(b, label, true) : null;
			}
			catch (Exception ex)
			{
				Log("route buttons: button " + b.Def.Label + " of " + b.Owner.Def.Name + " has no cap (it still works): " + ex.Message); // (a full disk, a file in use: DESIGN §17.44)
			}
			return b.Dark != null;
		}

		/// <summary>The sign for points that can't be moved with a train on them.</summary>
		private static string TrainOver(string points) => "Not set: a train is over points " + points;

		private static ObjectState LoadCap(Button b, string labelPicture, bool lit)
		{
			const int n = 20;
			double r = 0.5 * b.Def.Size;
			StringBuilder sb = new StringBuilder();
			sb.Append("; OpenBVE VR: a route button's cap (VrRouteButtons). x right, y up, z out of its face.\n");
			int cr = b.Def.R, cg = b.Def.G, cb = b.Def.B;
			string colour = lit ? Rgb(cr, cg, cb) : Rgb(cr * 78 / 100, cg * 78 / 100, cb * 78 / 100);
			string glow = lit ? Rgb(Math.Min(255, cr / 2 + 140), Math.Min(255, cg / 2 + 120), Math.Min(255, cb / 2 + 60)) : null;
			// the front
			sb.Append("CreateMeshBuilder\n");
			for (int i = 0; i < n; i++)
			{
				double a = 2.0 * Math.PI * i / n;
				sb.AppendFormat(CultureInfo.InvariantCulture, "AddVertex,{0:0.#####},{1:0.#####},0,0,0,1\n", r * Math.Cos(a), r * Math.Sin(a));
			}
			sb.Append("AddFace2");
			for (int i = 0; i < n; i++) sb.Append(',').Append(i.ToString(CultureInfo.InvariantCulture));
			sb.Append('\n').Append("SetColor,").Append(colour).Append('\n');
			if (glow != null) sb.Append("SetEmissiveColor,").Append(glow).Append('\n');
			// the side, back into the box
			sb.Append("CreateMeshBuilder\n");
			for (int i = 0; i < n; i++)
			{
				double a = 2.0 * Math.PI * i / n, c = Math.Cos(a), s = Math.Sin(a);
				sb.AppendFormat(CultureInfo.InvariantCulture, "AddVertex,{0:0.#####},{1:0.#####},0,{2:0.###},{3:0.###},0\n", r * c, r * s, c, s);
				sb.AppendFormat(CultureInfo.InvariantCulture, "AddVertex,{0:0.#####},{1:0.#####},{2:0.#####},{3:0.###},{4:0.###},0\n", r * c, r * s, -BodyDepth, c, s);
			}
			for (int i = 0; i < n; i++)
			{
				int a0 = 2 * i, a1 = 2 * ((i + 1) % n);
				sb.AppendFormat(CultureInfo.InvariantCulture, "AddFace2,{0},{1},{2},{3}\n", a0, a1, a1 + 1, a0 + 1);
			}
			sb.Append("SetColor,").Append(lit ? colour : Rgb(cr * 60 / 100, cg * 60 / 100, cb * 60 / 100)).Append('\n');
			if (glow != null) sb.Append("SetEmissiveColor,").Append(glow).Append('\n');
			// the label on its face
			if (labelPicture != null)
			{
				double h = r * 0.72, z = 0.0008;
				sb.Append("CreateMeshBuilder\n");
				sb.AppendFormat(CultureInfo.InvariantCulture, "AddVertex,{0:0.#####},{0:0.#####},{1},0,0,1\nAddVertex,{2:0.#####},{0:0.#####},{1},0,0,1\nAddVertex,{2:0.#####},{2:0.#####},{1},0,0,1\nAddVertex,{0:0.#####},{2:0.#####},{1},0,0,1\n", -h, z, h);
				sb.Append("AddFace2,0,1,2,3\nSetColor,255,255,255\n");
				if (lit) sb.Append("SetEmissiveColor,255,255,255\n");
				sb.Append("LoadTexture,").Append(labelPicture).Append('\n');
				// a picture file's top row is v 0
				sb.Append("SetTextureCoordinates,0,0,1\nSetTextureCoordinates,1,1,1\nSetTextureCoordinates,2,1,0\nSetTextureCoordinates,3,0,0\n");
			}
			string file = Path.Combine(folder, "route-button-" + (made++).ToString(CultureInfo.InvariantCulture) + (lit ? "-lit" : "") + ".csv");
			File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
			if (!Program.CurrentHost.LoadObject(file, Encoding.UTF8, out UnifiedObject loaded) || !(loaded is StaticObject obj))
			{
				Log("route buttons: couldn't load " + file + ".");
				return null;
			}
			VAOExtensions.CreateOrUpdateVAO(obj.Mesh, false, Program.Renderer.DefaultShader.VertexLayout, Program.Renderer);
			return new ObjectState(obj) { Translation = Place(b.Face, b.Right, b.Up, -b.Push) };
		}

		/// <summary>The label as a picture (dark letters on nothing), or null for none.</summary>
		private static string LabelPicture(string label)
		{
			label = (label ?? "").Trim();
			if (label.Length == 0) return null;
			string name = "route-label-" + Hex(label) + ".png";
			string file = Path.Combine(folder, name);
			if (File.Exists(file)) return name;
			try
			{
				using (Bitmap bmp = new Bitmap(128, 128, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
				using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
				{
					g.Clear(Color.Transparent);
					g.SmoothingMode = SmoothingMode.AntiAlias;
					g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
					float size = label.Length <= 2 ? 72f : label.Length <= 4 ? 44f : 26f;
					using (Font f = new Font("Arial", size, FontStyle.Bold, GraphicsUnit.Pixel))
					using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
					using (SolidBrush ink = new SolidBrush(Color.FromArgb(255, 24, 24, 26)))
					{
						g.DrawString(label, f, ink, new RectangleF(0, 0, 128, 128), sf);
					}
					bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
				}
			}
			catch (Exception ex)
			{
				Log("route buttons: couldn't draw the label " + label + ": " + ex.Message);
				return null;
			}
			return name;
		}

		/// <summary>Once a frame, after the hands are placed. head: the headset's position.</summary>
		internal static void Update(VrInput input, Vector3 head, double dt)
		{
			HandStop[0] = HandStop[1] = Vector3.Zero;
			if (Items.Count == 0) return;
			NewRenderer r = Program.Renderer;
			// what can press: the two index fingertips (pointing)
			Vector3[] tips = new Vector3[2];
			bool[] live = new bool[2];
			for (int h = 0; h < 2; h++)
			{
				bool shown = VrHands.IndexTip(h, out tips[h], out bool pointing);
				live[h] = shown && pointing && input != null && input.Ready;
			}
			if (FakeTip != null)
			{
				live[0] = false;
				live[1] = true;
				tips[1] = FakeTip.Value;
			}
			foreach (Interactable it in Items)
			{
				bool show = (it.O - head).Norm() < ShowReach;
				bool near = false;
				for (int h = 0; h < 2; h++)
				{
					if (live[h] && (tips[h] - it.O).Norm() < CheckReach + it.Reach) near = true;
				}
				foreach (Button b in it.Buttons)
				{
					if (near) Step(b, tips, live, input, dt);
					else Let(b, dt);
					b.LampOn = b.Def.Lamp && LampWanted(b);
					ObjectState want = b.LampOn && b.Lit != null ? b.Lit : b.Dark;
					Show(r, b.Dark, ref b.DarkShown, show && want == b.Dark);
					if (b.Lit != null) Show(r, b.Lit, ref b.LitShown, show && want == b.Lit);
					Matrix4D m = Place(b.Face + b.Push * (b.Depth * Travel), b.Right, b.Up, -b.Push);
					if (b.Dark != null) b.Dark.Translation = m;
					if (b.Lit != null) b.Lit.Translation = m;
				}
			}
			// the sign over the box: turned to you, gone after a few seconds
			if (sign != null)
			{
				signLeft -= dt;
				bool up = signLeft > 0.0;
				Show(r, sign.State, ref sign.Shown, up);
				if (up)
				{
					Vector3 toYou = head - signAt;
					toYou = new Vector3(toYou.X, 0.0, toYou.Z);
					if (toYou.NormSquared() < 1e-6) toYou = new Vector3(0, 0, -1);
					toYou = Vector3.Normalize(toYou);
					Vector3 u = new Vector3(0, 1, 0);
					sign.State.Translation = Place(signAt, Vector3.Normalize(Vector3.Cross(u, -toYou)), u, toYou);
				}
			}
		}

		private static void Show(NewRenderer r, ObjectState s, ref bool shown, bool want)
		{
			if (s == null || shown == want) return;
			if (want) r.VisibleObjects.ShowObject(s, ObjectType.Dynamic);
			else r.VisibleObjects.HideObject(s);
			shown = want;
		}

		/// <summary>No fingertip near: let go and spring back.</summary>
		private static void Let(Button b, double dt)
		{
			b.Holder = -1;
			b.FingerDepth = 0.0;
			for (int h = 0; h < 2; h++) b.PrevA[h] = -1;
			if (!b.Armed) b.Armed = true;
			double rest = b.Latched ? LatchedDepth : 0.0;
			b.Depth += (rest - b.Depth) * (1.0 - Math.Exp(-Math.Min(dt, 0.1) / SpringTime));
		}

		private static void Step(Button b, Vector3[] tips, bool[] live, VrInput input, double dt)
		{
			double radius = 0.5 * b.Def.Size;
			for (int h = 0; h < 2; h++)
			{
				if (!live[h])
				{
					if (b.Holder == h) b.Holder = -1;
					b.PrevA[h] = -1;
					continue;
				}
				Vector3 rel = tips[h] - b.Face;
				double a = Vector3.Dot(rel, b.Push);
				double rr = (rel - b.Push * a).Norm();
				if (b.Holder == h)
				{
					if (a < -0.002 || rr > radius + EdgeOut || a > Travel + 0.05) b.Holder = -1;
				}
				else if (b.Holder < 0 && b.PrevA[h] < 0 && a >= 0 && a < Travel + 0.03 && rr <= radius + EdgeIn)
				{
					// came in through the front face
					b.Holder = h;
					Buzz(input, h, 0.15f, 0.01);
				}
				b.PrevA[h] = a;
				if (b.Holder == h)
				{
					b.FingerDepth = a / Travel;
					if (a > Travel) HandStop[h] = -b.Push * (a - Travel);
				}
			}
			if (b.Holder < 0) b.FingerDepth = 0.0;
			if (b.Holder >= 0 && b.Armed && b.FingerDepth >= Fire)
			{
				b.Armed = false;
				Buzz(input, b.Holder, 0.75f, 0.018);
				Click(b, true);
				if (b.Def.Latching) b.Latched = !b.Latched;
				Fired(b, b.Holder);
			}
			if (b.FingerDepth <= Rearm)
			{
				if (!b.Armed) Click(b, false);
				b.Armed = true;
			}
			double rest = b.Latched ? LatchedDepth : 0.0;
			double target = b.Holder >= 0 ? Math.Max(rest, Math.Min(1.0, Math.Max(0.0, b.FingerDepth))) : rest;
			b.Depth = target >= b.Depth ? target : b.Depth + (target - b.Depth) * (1.0 - Math.Exp(-Math.Min(dt, 0.1) / SpringTime));
		}

		private static void Buzz(VrInput input, int h, float strength, double seconds)
		{
			if (h >= 0 && h < 2) input?.Vibrate(h, strength, seconds);
		}

		/// <summary>A button fired: set its points (all or none), then show its messages.</summary>
		private static void Fired(Button b, int by)
		{
			string who = by == 0 ? "left finger" : "right finger";
			b.Presses++;
			Presses++;
			Log(who + " pushes " + (b.Def.Label.Length > 0 ? "button " + b.Def.Label : "a button") + " of " + b.Owner.Def.Name + (b.Def.Latching ? (b.Latched ? " (latched in)" : " (released)") : "") + ".");
			// first see that every SetPoints can be done
			var moves = new List<KeyValuePair<Switch, int>>();
			string refusal = null, detail = null;
			foreach (VrRouteFile.ActionDef a in b.Def.Actions)
			{
				if (a.Kind != VrRouteFile.ActionKind.SetPoints) continue;
				VrRouteFile.PointsDef hint = VrRouteFile.PointsNamed(a.Name);
				Guid g = VrRouteFile.FindSwitch(a.Name, null);
				if (g == Guid.Empty || !Program.CurrentRoute.Switches.TryGetValue(g, out Switch s))
				{
					refusal = "Not set: no points " + a.Name + " on this route";
					detail = "points " + a.Name + " aren't on this route";
					break;
				}
				int want = VrRouteFile.RailFor(s, a.Reverse, hint);
				if (want < 0 || Array.IndexOf(s.AvailableTracks ?? new int[0], want) < 0)
				{
					refusal = "Not set: points " + a.Name + " can't go that way";
					detail = "points " + a.Name + " have no " + (a.Reverse ? "reverse" : "normal") + " way";
					break;
				}
				if (s.CurrentlySetTrack != want && s.FixedRoute)
				{
					refusal = "Not set: points " + a.Name + " are fixed";
					detail = "points " + a.Name + " are a fixed route";
					break;
				}
				if (s.CurrentlySetTrack != want && Occupied(s, out string train))
				{
					refusal = TrainOver(a.Name);
					detail = train + " stands over points " + a.Name + " (" + s.TrackPosition.ToString("0", CultureInfo.InvariantCulture) + " m)";
					break;
				}
				moves.Add(new KeyValuePair<Switch, int>(s, want));
			}
			if (refusal != null)
			{
				b.Refusals++;
				Refused++;
				LastRefusal = detail;
				Log("the press does nothing: " + detail + ".");
				ShowSign(b.Owner, refusal);
				return;
			}
			foreach (KeyValuePair<Switch, int> m in moves)
			{
				Switch s = m.Key;
				if (s.CurrentlySetTrack == m.Value) continue;
				int was = s.CurrentlySetTrack;
				for (int i = 0; i < 4 && s.CurrentlySetTrack != m.Value; i++) s.Toggle();
				PointsMoved++;
				b.SetCount++;
				Log("points " + s.Name + " set from rail " + was + " to rail " + s.CurrentlySetTrack + (s.CurrentlySetTrack == s.ToeRail ? " (normal)." : " (reverse)."));
			}
			foreach (VrRouteFile.ActionDef a in b.Def.Actions)
			{
				if (a.Kind != VrRouteFile.ActionKind.Message || string.IsNullOrEmpty(a.Text)) continue;
				Log("message: " + a.Text);
				ShowSign(b.Owner, a.Text);
				try { MessageManager.AddMessage(a.Text, RouteManager2.MessageManager.MessageDependency.None, OpenBveApi.GameMode.Expert, MessageColor.White, SignTime, null); } catch { }
			}
		}

		/// <summary>Everything the button sets is set that way (a button that sets nothing: while latched in).</summary>
		private static bool LampWanted(Button b)
		{
			int sets = 0;
			foreach (VrRouteFile.ActionDef a in b.Def.Actions)
			{
				if (a.Kind != VrRouteFile.ActionKind.SetPoints) continue;
				sets++;
				Guid g = VrRouteFile.FindSwitch(a.Name, null);
				if (g == Guid.Empty || !Program.CurrentRoute.Switches.TryGetValue(g, out Switch s)) return false;
				if (s.CurrentlySetTrack != VrRouteFile.RailFor(s, a.Reverse, VrRouteFile.PointsNamed(a.Name))) return false;
			}
			return sets > 0 || b.Latched;
		}

		/// <summary>A car of any train stands over the points (on one of their rails).</summary>
		internal static bool Occupied(Switch s, out string who)
		{
			who = "";
			int[] rails = s.AvailableTracks ?? new int[0];
			foreach (TrainBase t in Program.TrainManager.Trains)
			{
				if (t == null || t.State != OpenBveApi.Trains.TrainState.Available || t.Cars == null) continue;
				for (int c = 0; c < t.Cars.Length; c++)
				{
					CarBase car = t.Cars[c];
					int track = car.FrontAxle.Follower.TrackIndex;
					if (track != s.ToeRail && Array.IndexOf(rails, track) < 0 && car.RearAxle.Follower.TrackIndex != s.ToeRail && Array.IndexOf(rails, car.RearAxle.Follower.TrackIndex) < 0) continue;
					double front = car.FrontAxle.Follower.TrackPosition, rear = car.RearAxle.Follower.TrackPosition;
					double middle = 0.5 * (front + rear), half = 0.5 * Math.Max(car.Length, Math.Abs(front - rear)) + 0.5;
					if (s.TrackPosition >= middle - half && s.TrackPosition <= middle + half)
					{
						who = (t == TrainManager.PlayerTrain ? "your train" : "a train") + " (car " + c + ")";
						return true;
					}
				}
			}
			return false;
		}

		private static void ShowSign(Interactable it, string text)
		{
			LastSign = text;
			if (!signs.TryGetValue(text, out Sign s))
			{
				s = MakeSign(text);
				signs[text] = s;
			}
			if (s == null) return;
			if (sign != null && sign != s && sign.Shown)
			{
				Program.Renderer.VisibleObjects.HideObject(sign.State);
				sign.Shown = false;
			}
			sign = s;
			signLeft = SignTime;
			signAt = it.SignAt;
		}

		/// <summary>A sign: the text, white on dark blue, on a board 0.64 m by 0.16 m (x right, y up, z out of its face).</summary>
		private static Sign MakeSign(string text)
		{
			try
			{
				string picture = "route-sign-" + Hex(text) + ".png";
				using (Bitmap bmp = new Bitmap(512, 128, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
				using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
				{
					g.Clear(Color.FromArgb(255, 18, 32, 66));
					g.SmoothingMode = SmoothingMode.AntiAlias;
					g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
					using (Pen edge = new Pen(Color.FromArgb(255, 245, 200, 40), 6f)) g.DrawRectangle(edge, 3, 3, 505, 121);
					float size = 40f;
					using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
					{
						Font f = new Font("Arial", size, FontStyle.Bold, GraphicsUnit.Pixel);
						while (size > 16f && g.MeasureString(text, f, 480).Height > 112f)
						{
							f.Dispose();
							size -= 3f;
							f = new Font("Arial", size, FontStyle.Bold, GraphicsUnit.Pixel);
						}
						using (SolidBrush ink = new SolidBrush(Color.White)) g.DrawString(text, f, ink, new RectangleF(16, 8, 480, 112), sf);
						f.Dispose();
					}
					bmp.Save(Path.Combine(folder, picture), System.Drawing.Imaging.ImageFormat.Png);
				}
				const double w = 0.32, h = 0.08;
				StringBuilder sb = new StringBuilder();
				sb.Append("; OpenBVE VR: a sign over a punch box (VrRouteButtons).\nCreateMeshBuilder\n");
				sb.AppendFormat(CultureInfo.InvariantCulture, "AddVertex,{0},{1},0,0,0,1\nAddVertex,{2},{1},0,0,0,1\nAddVertex,{2},{3},0,0,0,1\nAddVertex,{0},{3},0,0,0,1\n", -w, -h, w, h);
				sb.Append("AddFace2,0,1,2,3\nSetColor,255,255,255\nSetEmissiveColor,255,255,255\nLoadTexture,").Append(picture).Append('\n');
				sb.Append("SetTextureCoordinates,0,0,1\nSetTextureCoordinates,1,1,1\nSetTextureCoordinates,2,1,0\nSetTextureCoordinates,3,0,0\n");
				string file = Path.Combine(folder, "route-sign-" + Hex(text) + ".csv");
				File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
				if (!Program.CurrentHost.LoadObject(file, Encoding.UTF8, out UnifiedObject loaded) || !(loaded is StaticObject obj)) return null;
				VAOExtensions.CreateOrUpdateVAO(obj.Mesh, false, Program.Renderer.DefaultShader.VertexLayout, Program.Renderer);
				return new Sign { State = new ObjectState(obj) };
			}
			catch (Exception ex)
			{
				Log("route buttons: couldn't make a sign: " + ex.Message);
				return null;
			}
		}

		private static OpenBveApi.Sounds.SoundHandle pressSound, releaseSound;
		private static bool clickLoaded;

		/// <summary>The cab buttons' clicks, where the cap is.</summary>
		private static void Click(Button b, bool press)
		{
			if (!clickLoaded)
			{
				clickLoaded = true;
				pressSound = ClickSound("ButtonPress.wav");
				releaseSound = ClickSound("ButtonRelease.wav");
			}
			OpenBveApi.Sounds.SoundHandle sound = press ? pressSound : releaseSound;
			if (sound == null || Program.Sounds == null) return;
			Program.Sounds.PlaySound(sound, 1.0, press ? 0.6 : 0.4, b.Face, null, false);
		}

		private static OpenBveApi.Sounds.SoundHandle ClickSound(string name)
		{
			string file = Path.Combine(Path.Combine(Path.Combine(Program.FileSystem.DataFolder, "VrKit"), "Common"), name);
			if (!File.Exists(file)) return null;
			return Program.Sounds.RegisterBuffer(file, 25.0);
		}

		/// <summary>Model x, y, z to the given world axes, its origin to o (the objects' world has z mirrored, as VrKey.Place).</summary>
		internal static Matrix4D Place(Vector3 o, Vector3 x, Vector3 y, Vector3 z) =>
			new Matrix4D(
				new Vector4(x.X, x.Y, -x.Z, 0),
				new Vector4(y.X, y.Y, -y.Z, 0),
				new Vector4(-z.X, -z.Y, z.Z, 0),
				new Vector4(o.X, o.Y, -o.Z, 1));

		private static string Rgb(int r, int g, int b) => Math.Max(0, Math.Min(255, r)) + "," + Math.Max(0, Math.Min(255, g)) + "," + Math.Max(0, Math.Min(255, b));

		private static string Hex(string s)
		{
			uint h = 2166136261;
			foreach (char c in s) h = (h ^ c) * 16777619;
			return h.ToString("x8", CultureInfo.InvariantCulture);
		}

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: " + what);
	}
}
