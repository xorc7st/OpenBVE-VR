// OpenBVE VR: the operator display's pages for the lettered lines (DESIGN §17.54).
//
// The R142's route system runs the operator display of the other New Technology Trains too (VrTod), but it knows only its own
// lines, 1 to 6. A train with a list of its own (the R211A: vr.xml <ProgramRoute>) gets these pages over the R142's: the same
// screens with the same buttons in the same places, so the R142's touch zones fit them, and that train's lines and routes on
// them. Like VrSignDrawing it knows nothing of the game: words in, pixels out, off the game's own thread.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;

namespace OpenBve.Graphics
{
	/// <summary>What the page on show says.</summary>
	internal sealed class VrTodWords
	{
		/// <summary>0 the operating screen (only what goes into its boxes), 1 which line, 2 which route, 6 a route is being set.</summary>
		internal int Page;
		// the operating screen
		internal string Code = "", Previous = "", Next = "", Line = "";
		internal bool Diamond;
		internal string[] To = new string[0];
		internal int Feet = -1;
		// the line on the first page; the routes on the second (code, from, to, remark) and the one the yellow band is on
		internal string Pick = "";
		internal string[][] Rows = new string[0][];
		internal int Row;
		/// <summary>The strip maps are off: the button that turns them on says so.</summary>
		internal bool MapsOff;
		/// <summary>The button a finger is on.</summary>
		internal string Down = "";

		internal string Key => Page == 0
			? "0" + Code + "|" + Previous + "|" + Next + "|" + Line + (Diamond ? "x" : "") + "|" + string.Join("/", To) + "|" + Feet.ToString(CultureInfo.InvariantCulture)
			: Page.ToString(CultureInfo.InvariantCulture) + Pick + "|" + Row.ToString(CultureInfo.InvariantCulture) + (MapsOff ? "|off|" : "|") + Down;
	}

	internal static class VrTodDrawing
	{
		internal const int Width = 1024, Height = 790;

		/// <summary>A button on a page, where it is and where it leads (a screen of the display). A dead one is only drawn.</summary>
		internal sealed class Button
		{
			internal int Page, Goes;
			internal Rectangle At;
			internal string Name, Says;
			internal bool Live;
		}

		internal const string Up = "up", DownOne = "down", Accept = "accept", Operating = "operating", Maps = "maps", Set = "set", Modify = "modify", New = "new", Previous = "previous", Next = "next", Destination = "destination";

		private static Button Live(int page, string name, int x, int y, int w, int h, int goes, string says) => new Button { Page = page, Name = name, At = new Rectangle(x, y, w, h), Goes = goes, Says = says, Live = true };
		private static Button Dead(int page, string name, int x, int y, int w, int h, string says) => new Button { Page = page, Name = name, At = new Rectangle(x, y, w, h), Goes = page, Says = says };

		/// <summary>Where the R142 has them (its touch zones' middles are in these).</summary>
		internal static readonly Button[] Buttons = Make();

		private static Button[] Make()
		{
			List<Button> b = new List<Button>
			{
				// the operating screen: two of its boxes are buttons (the others lead to the R142's own screens)
				Live(0, Next, 346, 218, 294, 79, 0, ""), Live(0, Destination, 643, 218, 357, 156, 1, ""),
				Live(1, Up, 168, 242, 103, 83, 1, "UP"), Live(1, DownOne, 168, 457, 103, 82, 1, "DOWN"), Live(1, Accept, 292, 576, 439, 74, 2, "ACCEPT SELECTION"),
				Live(1, Maps, 853, 576, 135, 74, 1, "TURN|ELECTRONIC|STRIPMAPS"), Live(1, Operating, 50, 676, 135, 91, 0, "OPERATING|SCREEN"),
				Live(2, Set, 833, 227, 135, 74, 6, "ACCEPT|SELECTED|ROUTE"), Dead(2, Modify, 833, 347, 135, 74, "ACCEPT AND|MODIFY STOPPING|PATTERN"), Live(2, New, 833, 466, 135, 74, 1, "NEW ROUTE|PRE-|SELECTION"),
				Live(2, Maps, 833, 585, 135, 74, 2, "TURN|ELECTRONIC|STRIPMAPS"), Live(2, Up, 282, 565, 103, 83, 2, "UP"), Live(2, DownOne, 445, 565, 103, 83, 2, "DOWN"),
				Live(2, Operating, 50, 676, 135, 91, 0, "OPERATING|SCREEN"), Live(2, Previous, 833, 676, 135, 91, 1, "PREVIOUS|SCREEN"),
				Live(6, Operating, 50, 676, 135, 91, 0, "OPERATING|SCREEN"), Dead(6, Previous, 833, 676, 135, 91, "PREVIOUS|SCREEN"), Dead(1, Previous, 853, 676, 135, 91, "PREVIOUS|SCREEN")
			};
			foreach (int x in new[] { 41, 336, 463, 590, 717, 885 })
			{
				b.Add(Dead(1, Up + x, x, 242, 103, 83, "UP"));
				b.Add(Dead(1, DownOne + x, x, 457, 103, 82, "DOWN"));
			}
			foreach (int page in new[] { 1, 2, 6 })
			{
				b.Add(Dead(page, "trouble", 250, 676, 135, 91, "TROUBLE|SCREEN"));
				b.Add(Dead(page, "maintenance", 445, 676, 135, 91, "MAINTENANCE|SCREEN"));
			}
			return b.ToArray();
		}

		/// <summary>The button at a place of a page (pixels), or null.</summary>
		internal static Button At(int page, double x, double y) => Array.Find(Buttons, b => b.Page == page && b.Live && x >= b.At.Left && x <= b.At.Right && y >= b.At.Top && y <= b.At.Bottom);

		/// <summary>What our pages cover of the display, in pixels: on the operating screen the insides of its boxes, else everything but
		/// the date and the time, which go on being the R142's.</summary>
		internal static readonly Rectangle[] Boxes = { new Rectangle(541, 165, 80, 31), new Rectangle(20, 231, 318, 70), new Rectangle(20, 328, 318, 45), new Rectangle(349, 229, 288, 65), new Rectangle(647, 230, 350, 141) };
		internal static readonly Rectangle[] Whole = { new Rectangle(254, 0, 514, 72), new Rectangle(0, 72, Width, Height - 72) };

		private static readonly Color Yellow = Color.FromArgb(255, 204, 0), Edge = Color.FromArgb(0, 240, 110), Grey = Color.FromArgb(184, 184, 184), Band = Color.FromArgb(255, 217, 0);

		internal static int[] Draw(VrTodWords w)
		{
			using (Bitmap picture = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
			using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(picture))
			using (FontFamily family = new FontFamily("Arial"))
			{
				g.Clear(Color.Black);
				g.SmoothingMode = SmoothingMode.AntiAlias;
				g.TextRenderingHint = TextRenderingHint.AntiAlias;
				if (w.Page == 0) Insides(g, family, w);
				else
				{
					Frame(g, family, w);
					if (w.Page == 1) Lines(g, family, w);
					else if (w.Page == 2) Routes(g, family, w);
					else Wait(g, family);
					foreach (Button b in Buttons) if (b.Page == w.Page) Push(g, family, b, w);
				}
				return VrSignDrawing.Pixels(picture);
			}
		}

		// ---- the operating screen's boxes ----

		private static void Insides(System.Drawing.Graphics g, FontFamily family, VrTodWords w)
		{
			using (Font f = new Font(family, 25f, FontStyle.Regular, GraphicsUnit.Pixel))
			{
				if (w.Code.Length > 0) VrSignDrawing.Text(g, w.Code, f, Brushes.White, 546f, 166f, 72f, false);
				Name(g, f, w.Previous, Boxes[1]);
				Name(g, f, w.Next, Boxes[3]);
				if (w.Feet >= 0) Name(g, f, w.Feet.ToString(CultureInfo.InvariantCulture) + " FT", Boxes[2]);
				if (w.To.Length == 0) return;
				Rectangle box = Boxes[4];
				if (w.Line.Length > 0)
				{
					Color c = VrSignDrawing.LineColour(w.Line, out bool dark);
					using (SolidBrush paint = new SolidBrush(c)) VrSignDrawing.Disc(g, w.Line, w.Diamond, new RectangleF(box.X + 14f, box.Y + 41f, 60f, 60f), paint, dark ? Brushes.Black : Brushes.White);
					box = new Rectangle(box.X + 84, box.Y, box.Width - 84, box.Height);
				}
				Name(g, f, "TO " + string.Join(" ", w.To), box);
			}
		}

		/// <summary>A name in the middle of a box, in two lines when one is too short for it.</summary>
		private static void Name(System.Drawing.Graphics g, Font f, string name, Rectangle box)
		{
			if (name.Length == 0) return;
			float most = box.Width - 12f, high = f.Size * 1.16f;
			string[] lines = VrSignDrawing.Lines(name, t => g.MeasureString(t, f, 9999, StringFormat.GenericTypographic).Width <= most);
			float y = box.Y + 0.5f * (box.Height - high * lines.Length);
			for (int i = 0; i < lines.Length; i++) VrSignDrawing.Text(g, lines[i], f, Brushes.White, box.X + 0.5f * box.Width, y + i * high, most, true);
		}

		// ---- the other screens ----

		/// <summary>What they all have: the lines, the titles and the ten cars.</summary>
		private static void Frame(System.Drawing.Graphics g, FontFamily family, VrTodWords w)
		{
			using (Pen line = new Pen(Color.White, 3f), car = new Pen(Color.Yellow, 2.4f), thin = new Pen(Color.Black, 1f))
			using (SolidBrush cab = new SolidBrush(Color.FromArgb(120, 120, 120)))
			{
				g.DrawRectangle(line, 15.5f, 15.5f, 994f, 760f);
				g.DrawLine(line, 251.5f, 15f, 251.5f, 71f);
				g.DrawLine(line, 768.5f, 15f, 768.5f, 71f);
				g.DrawLine(line, 15f, 71.5f, 1010f, 71.5f);
				g.DrawLine(line, 15f, 180.5f, 1010f, 180.5f);
				g.DrawLine(line, 15f, 667.5f, 1010f, 667.5f);
				int[] cars = { 84, 170, 255, 340, 427, 515, 600, 687, 773, 859 };
				for (int i = 0; i < cars.Length; i++)
				{
					g.FillRectangle(Brushes.White, cars[i], 118, 81, 39);
					g.DrawRectangle(car, cars[i], 118, 81, 39);
					if (i != 0 && i != 4 && i != 5 && i != 9) continue;
					int x = i == 0 || i == 5 ? cars[i] + 2 : cars[i] + 67;
					for (int k = 0; k < 3; k++)
					{
						g.FillRectangle(cab, x, 121 + 11 * k, 12, 11);
						g.DrawRectangle(thin, x, 121 + 11 * k, 12, 11);
					}
				}
			}
			Title(g, family, w.Page == 1 ? "ROUTE PRE-SELECTION" : "ROUTE SELECTION", 510f, 28f, 25f);
			Title(g, family, "ROUTE AND DESTINATION SETUP", 511f, 63f, 21.5f);
		}

		/// <summary>A heading, on a line that stops for it.</summary>
		private static void Title(System.Drawing.Graphics g, FontFamily family, string text, float x, float y, float size, bool bold = false)
		{
			using (Font f = new Font(family, size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
			using (SolidBrush b = new SolidBrush(Yellow))
			{
				float wide = g.MeasureString(text, f, 9999, StringFormat.GenericTypographic).Width;
				g.FillRectangle(Brushes.Black, x - 0.5f * wide - 5f, y + 0.1f * size, wide + 10f, size);
				VrSignDrawing.Text(g, text, f, b, x, y, 9999f, true);
			}
		}

		private static void Lines(System.Drawing.Graphics g, FontFamily family, VrTodWords w)
		{
			using (Pen line = new Pen(Color.White, 3f), box = new Pen(Color.FromArgb(120, 120, 120), 3f))
			using (Font f = new Font(family, 70f, FontStyle.Regular, GraphicsUnit.Pixel))
			{
				g.DrawLine(line, 15f, 220.5f, 1010f, 220.5f);
				g.DrawLine(line, 303.5f, 220f, 303.5f, 559f);
				g.DrawLine(line, 15f, 559.5f, 1010f, 559.5f);
				foreach (int x in new[] { 41, 168, 336, 463, 590, 717, 885 })
				{
					g.FillRectangle(Brushes.White, x, 339, 103, 102);
					g.DrawRectangle(box, x, 339, 103, 102);
				}
				Title(g, family, "LINE", 155f, 191f, 38f);
				Title(g, family, "INTERVAL", 640f, 193f, 38f);
				if (w.Pick.Length > 0) VrSignDrawing.Text(g, w.Pick, f, Brushes.Black, 219.5f, 350f, 96f, true);
			}
		}

		/// <summary>How many routes the list shows at once.</summary>
		internal const int Lists = 11;

		private static void Routes(System.Drawing.Graphics g, FontFamily family, VrTodWords w)
		{
			using (Pen line = new Pen(Color.White, 3f), box = new Pen(Color.FromArgb(120, 120, 120), 2f), under = new Pen(Color.Black, 1.4f))
			using (Font f = new Font(family, 17.5f, FontStyle.Regular, GraphicsUnit.Pixel))
			using (SolidBrush band = new SolidBrush(Band))
			{
				g.DrawLine(line, 15f, 221.5f, 794f, 221.5f);
				g.DrawLine(line, 794.5f, 221f, 794.5f, 667f);
				g.FillRectangle(Brushes.White, 31, 254, 747, 292);
				g.DrawRectangle(box, 31, 254, 747, 292);
				float[] at = { 42f, 113f, 300f, 488f }, wide = { 66f, 180f, 182f, 284f };
				string[] heads = { "RT#", "ORIGIN", "DESTINATION", "COMMENTS" };
				for (int i = 0; i < 4; i++)
				{
					VrSignDrawing.Text(g, heads[i], f, Brushes.Black, at[i], 259f, wide[i], false);
					float m = g.MeasureString(heads[i], f, 9999, StringFormat.GenericTypographic).Width;
					g.DrawLine(under, at[i], 279f, at[i] + m, 279f);
				}
				int first = Math.Max(0, Math.Min(w.Row - Lists / 2, w.Rows.Length - Lists));
				for (int i = first; i < w.Rows.Length && i < first + Lists; i++)
				{
					float y = 285f + 23.4f * (i - first);
					if (i == w.Row) g.FillRectangle(band, 32f, y - 1f, 745f, 23f);
					for (int k = 0; k < 4; k++) VrSignDrawing.Text(g, w.Rows[i][k], f, Brushes.Black, at[k], y, wide[k], false);
				}
				// (there's more above or below)
				if (first > 0) g.FillPolygon(Brushes.Black, new[] { new PointF(760f, 275f), new PointF(768f, 263f), new PointF(776f, 275f) });
				if (first + Lists < w.Rows.Length) g.FillPolygon(Brushes.Black, new[] { new PointF(760f, 531f), new PointF(768f, 543f), new PointF(776f, 531f) });
			}
			Title(g, family, "AVAILABLE ROUTES", 403f, 204f, 30f);
		}

		private static void Wait(System.Drawing.Graphics g, FontFamily family)
		{
			Title(g, family, "WARNING MESSAGE", 511f, 161f, 33f);
			string[] lines = { "PLEASE WAIT", "ROUTE SETTING IN PROGRESS", "PRESSING OPERATING SCREEN BUTTON", "WILL CANCEL ROUTE SELECTION" };
			float[] y = { 276f, 356f, 436f, 476f };
			for (int i = 0; i < lines.Length; i++) Title(g, family, lines[i], 512f, y[i], 29f, true);
		}

		private static void Push(System.Drawing.Graphics g, FontFamily family, Button b, VrTodWords w)
		{
			if (b.Says.Length == 0) return;
			bool down = b.Live && w.Down == b.Name;
			string[] says = b.Says.Split('|');
			if (b.Name == Maps) says = new[] { says[0], says[1], says[2], w.MapsOff ? "ON" : "OFF" };
			Rectangle r = b.At;
			using (Pen edge = new Pen(b.Live ? Edge : Grey, 2.4f))
			using (SolidBrush grey = new SolidBrush(Grey))
			using (Font f = new Font(family, says.Length > 3 ? 15.5f : 16.5f, FontStyle.Regular, GraphicsUnit.Pixel))
			{
				Brush face = down ? Brushes.Black : Brushes.White, ink = down ? Brushes.White : Brushes.Black;
				float x = r.X + 0.5f * r.Width, high = says.Length > 3 ? 18f : 19f, y = r.Y + 0.5f * (r.Height - high * says.Length);
				bool up = b.Says == "UP", dn = b.Says == "DOWN";
				if (up || dn)
				{
					g.FillRectangle(grey, r);
					PointF[] t = up
						? new[] { new PointF(x, r.Top + 5f), new PointF(r.Right - 5f, r.Bottom - 4f), new PointF(r.Left + 5f, r.Bottom - 4f) }
						: new[] { new PointF(x, r.Bottom - 5f), new PointF(r.Right - 5f, r.Top + 4f), new PointF(r.Left + 5f, r.Top + 4f) };
					g.FillPolygon(face, t);
					g.DrawPolygon(edge, t);
					y = up ? r.Top + 49f : r.Top + 17f;
				}
				else g.FillRectangle(face, r);
				g.DrawRectangle(edge, r);
				for (int i = 0; i < says.Length; i++)
				{
					if (!b.Live) VrSignDrawing.Text(g, says[i], f, grey, x, y + i * high, r.Width - 8f, true);
					else VrSignDrawing.Text(g, says[i], f, ink, x, y + i * high, r.Width - 8f, true);
				}
			}
		}
	}
}
