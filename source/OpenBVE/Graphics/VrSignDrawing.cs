// OpenBVE VR: draws the New Technology Trains' signs (DESIGN §17.54): what they say comes from the train's program
// (VrProgram), how they look from the pictures the trains' makers gave them, which this follows in size and layout, so the
// signs' own objects can show it. Nothing here knows the game: it takes words and gives pixels, off the game's own thread.
//
// The letters are dots of our own (VrSignFont.cs). A picture is an array of pixels, top row first, four bytes each: blue,
// green, red, alpha.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;

namespace OpenBve.Graphics
{
	/// <summary>What a train's program has its signs say.</summary>
	internal sealed class VrSignWords
	{
		private static readonly string[] None = new string[0];
		/// <summary>The line ("6", "A"), empty when the train isn't on one; and whether it's a diamond.</summary>
		internal string Line = "";
		internal bool Diamond;
		/// <summary>Where it goes, in one line or two; how it gets there (up to two: "8 AV EXPRESS"). None: the signs are dark.</summary>
		internal string[] To = None, By = None;
		/// <summary>The next stop, or the one it's at (Here), and whether that's the last one.</summary>
		internal string Stop = "";
		internal bool Here, Last;
		/// <summary>The stops after that, up to the last one.</summary>
		internal string[] Further = None;
		/// <summary>The minute of the day.</summary>
		internal int Minute;

		internal bool Dark => To.Length == 0;
		private string Run => Line + (Diamond ? "x" : "") + ">" + string.Join("/", To) + ">";
		internal string KeyRun => Run + string.Join("/", By);
		internal string KeyStop => Run + Stop + (Here ? "!" : "") + (Last ? "." : "") + Minute.ToString(CultureInfo.InvariantCulture);
		internal string KeyMap => KeyRun + Stop + (Here ? "!" : "") + (Last ? "." : "") + string.Join("/", Further);
	}

	internal static class VrSignDrawing
	{
		/// <summary>One kind of sign: its picture's size, what the picture depends on (it's drawn again when that changes), and how
		/// to draw it.</summary>
		internal sealed class Look
		{
			internal int Width, Height;
			internal Func<VrSignWords, string> Key;
			internal Func<VrSignWords, int[]> Draw;
		}

		/// <summary>By the names the kits give them (vr.xml &lt;ProgramSign look="..."&gt;).</summary>
		internal static readonly Dictionary<string, Look> Looks = new Dictionary<string, Look>
		{
			{ "r142a-inside", new Look { Width = 1044, Height = 444, Key = w => w.KeyStop, Draw = RedInside } },
			{ "r142a-side", new Look { Width = 1210, Height = 576, Key = w => w.KeyRun, Draw = YellowSide } },
			{ "r211-inside", new Look { Width = 878, Height = 640, Key = w => w.KeyStop, Draw = WhiteInside } },
			{ "r211-side", new Look { Width = 628, Height = 1440, Key = w => w.KeyRun, Draw = ColourSide } },
			{ "r211-front", new Look { Width = 578, Height = 194, Key = w => w.KeyRun, Draw = FrontText } },
			{ "r211-bullet", new Look { Width = 512, Height = 512, Key = w => w.Dark ? "" : w.Line + (w.Diamond ? "x" : ""), Draw = FrontBullet } },
			{ "r211-map", new Look { Width = 2166, Height = 390, Key = w => w.KeyMap, Draw = StripMap } },
			{ "r160-inside", new Look { Width = 1024, Height = 5 * 80, Key = w => w.KeyStop, Draw = LampsInside } },
			{ "r160-side", new Look { Width = 1024, Height = 3 * 174, Key = w => w.KeyRun, Draw = LampsSide } },
			{ "r160-front", new Look { Width = 512, Height = 396, Key = w => w.Dark ? "" : w.Line + (w.Diamond ? "x" : ""), Draw = LampsFront } },
			{ "r160-map", new Look { Width = 2048, Height = 315, Key = w => w.KeyMap, Draw = LampsMap } }
		};

		// ---- the words ----

		/// <summary>A station's or street's name the way the signs write it: "207th Street" is 207 St, "Kingsbridge Road" is
		/// Kingsbridge Rd. (The routes' makers write them each their own way.)</summary>
		internal static string Name(string name)
		{
			if (string.IsNullOrEmpty(name)) return "";
			int bracket = name.IndexOf('(');
			if (bracket > 0) name = name.Substring(0, bracket);
			name = name.Replace('\u2013', '-').Replace('\u2014', '-').Replace('_', ' ').Replace(".", ". ").Trim();
			List<string> words = new List<string>();
			foreach (string w in name.Replace(" - ", "-").Replace(" -", "-").Replace("- ", "-").Replace("-", " - ").Replace("/", " / ").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
			{
				string bare = w.TrimEnd('.', ','), low = bare.ToLowerInvariant();
				int digits = 0;
				while (digits < low.Length && low[digits] >= '0' && low[digits] <= '9') digits++;
				string rest = low.Substring(digits);
				if (digits > 0 && (rest == "st" || rest == "nd" || rest == "rd" || rest == "th")) words.Add(low.Substring(0, digits));
				else if (digits > 0 && (rest == "ave" || rest == "av")) { words.Add(low.Substring(0, digits)); words.Add("Av"); }
				else words.Add(Shorts.TryGetValue(low, out string s) ? s : bare);
			}
			return string.Join(" ", words).Replace(" - ", "-").Replace(" / ", "/");
		}

		private static readonly Dictionary<string, string> Shorts = new Dictionary<string, string>
		{
			{ "street", "St" }, { "streets", "Sts" }, { "avenue", "Av" }, { "avenues", "Avs" }, { "ave", "Av" }, { "road", "Rd" }, { "boulevard", "Blvd" }, { "parkway", "Pkwy" },
			{ "place", "Pl" }, { "highway", "Hwy" }, { "square", "Sq" }, { "saint", "St" }
		};

		/// <summary>Words to shorten when a line doesn't fit its sign, in turn.</summary>
		private static readonly string[][] Tighter =
		{
			new[] { "EXPRESS", "EXP" }, new[] { "LOCAL", "LCL" }, new[] { "CENTER", "CTR" }, new[] { "JUNCTION", "JCT" }, new[] { "HEIGHTS", "HTS" }, new[] { "TERMINAL", "TERM" }, new[] { "BOULEVARD", "BLVD" },
			new[] { "BROOKLYN", "BKLYN" }, new[] { "BROADWAY", "BWAY" }, new[] { "LEXINGTON", "LEX" }, new[] { "EASTERN", "E" }, new[] { "PARKWAY", "PKWY" }, new[] { "BEACH", "BCH" }, new[] { "PARK", "PK" }, new[] { "BLVD", "BL" },
			new[] { "ISLAND", "ISL" }, new[] { "GRAND", "GR" }, new[] { "CENTRAL", "CTRL" }, new[] { "TO ", "" }, new[] { "-", " " }
		};

		/// <summary>The line, or a shorter way to write it that fits; cut off when nothing does.</summary>
		private static string Fit(string text, Func<string, bool> fits)
		{
			if (fits(text)) return text;
			foreach (string[] t in Tighter)
			{
				string shorter = t[0] == "TO " ? (text.StartsWith(t[0]) ? text.Substring(3) : text) : Whole(text, t[0], t[1]);
				if (shorter == text) continue;
				text = shorter;
				if (fits(text)) return text;
			}
			while (text.Length > 1 && !fits(text)) text = text.Substring(0, text.Length - 1).TrimEnd(' ', '-', '/');
			return text;
		}

		/// <summary>Replaces a word, not a piece of one.</summary>
		private static string Whole(string text, string word, string by)
		{
			if (word == "-") return text.Replace(word, by);
			for (int at = text.IndexOf(word, StringComparison.Ordinal); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.Ordinal))
			{
				bool starts = at == 0 || !char.IsLetterOrDigit(text[at - 1]), ends = at + word.Length == text.Length || !char.IsLetterOrDigit(text[at + word.Length]);
				if (starts && ends) text = text.Substring(0, at) + by + text.Substring(at + word.Length);
			}
			return text;
		}

		private static readonly HashSet<string> Follows = new HashSet<string> { "ST", "STS", "AV", "AVS", "RD", "SQ", "PL", "BLVD", "BL", "PKWY", "HWY", "PARK", "PK" };

		/// <summary>A name in one line if it fits (and it needn't be two), else in two, parted where that reads best: at a dash, or
		/// between words, but not a number from its street.</summary>
		internal static string[] Lines(string name, Func<string, bool> fits, bool two = false)
		{
			name = name.ToUpperInvariant();
			if (!two && fits(name)) return new[] { name };
			int best = -1;
			double least = double.MaxValue;
			for (int i = 1; i < name.Length - 1; i++)
			{
				if (name[i] != '-' && name[i] != ' ' && name[i] != '/') continue;
				string a = name.Substring(0, i), b = name.Substring(i + 1);
				double cost = Math.Max(a.Length, b.Length) + (fits(a) ? 0.0 : 10.0) + (fits(b) ? 0.0 : 10.0);
				if (name[i] != ' ') cost -= 3.0;
				else if (Follows.Contains(b.Split(' ', '-', '/')[0])) cost += 6.0;
				if (cost < least) { least = cost; best = i; }
			}
			if (best < 0) return new[] { Fit(name, fits) };
			return new[] { Fit(name.Substring(0, best).Trim(), fits), Fit(name.Substring(best + 1).Trim(), fits) };
		}

		private static string Clock(int minute, bool wide)
		{
			int hour = minute / 60 % 24, twelve = hour % 12 == 0 ? 12 : hour % 12;
			return twelve.ToString(wide ? "00" : "0", CultureInfo.InvariantCulture) + ":" + (minute % 60).ToString("00", CultureInfo.InvariantCulture) + (wide ? " " : "") + (hour < 12 ? "AM" : "PM");
		}

		// ---- letters of dots ----

		private struct Dot
		{
			internal double X, Y, Rx, Ry;
			internal Color C;
		}

		/// <summary>The R211A's zeros have a stroke through them.</summary>
		private const char Slashed = '\u00D8';

		/// <summary>A row of a sign: dots that are lit, and the glow round them.</summary>
		private sealed class Board
		{
			private const int Coarse = 4;
			internal readonly int W, H;
			private readonly int gw, gh;
			private readonly List<Dot> dots = new List<Dot>();
			private float[][] glow = new float[3][];

			internal Board(int w, int h)
			{
				W = w;
				H = h;
				gw = w / Coarse + 2;
				gh = h / Coarse + 2;
				for (int k = 0; k < 3; k++) glow[k] = new float[gw * gh];
			}

			internal void Light(double x, double y, double rx, double ry, Color c, Color shine, double much)
			{
				dots.Add(new Dot { X = x, Y = y, Rx = rx, Ry = ry, C = c });
				int gx = Math.Max(0, Math.Min(gw - 1, (int)(x / Coarse))), gy = Math.Max(0, Math.Min(gh - 1, (int)(y / Coarse)));
				float f = (float)(much / 255.0);
				glow[0][gy * gw + gx] += shine.B * f;
				glow[1][gy * gw + gx] += shine.G * f;
				glow[2][gy * gw + gx] += shine.R * f;
			}

			private static void Soften(ref float[] a, int w, int h, int reach)
			{
				float[] b = new float[a.Length];
				float part = 1.0f / (2 * reach + 1);
				for (int pass = 0; pass < 2; pass++)
				{
					for (int y = 0; y < h; y++)
					{
						float sum = 0;
						for (int x = -reach; x < w; x++)
						{
							if (x + reach < w) sum += a[y * w + x + reach];
							if (x - reach - 1 >= 0) sum -= a[y * w + x - reach - 1];
							if (x >= 0) b[y * w + x] = sum * part;
						}
					}
					for (int x = 0; x < w; x++)
					{
						float sum = 0;
						for (int y = -reach; y < h; y++)
						{
							if (y + reach < h) sum += b[(y + reach) * w + x];
							if (y - reach - 1 >= 0) sum -= b[(y - reach - 1) * w + x];
							if (y >= 0) a[y * w + x] = sum * part;
						}
					}
				}
			}

			/// <summary>Draws it into a picture, its top row at `top`.</summary>
			internal void Into(int[] px, int top, Color ground, int reach)
			{
				for (int k = 0; k < 3; k++) Soften(ref glow[k], gw, gh, reach);
				float[] b = glow[0], g = glow[1], r = glow[2];
				for (int y = 0; y < H; y++)
				{
					float v = Math.Max(0f, (y - 0.5f * Coarse) / Coarse);
					int y0 = Math.Min(gh - 2, (int)v);
					v = Math.Min(1f, v - y0);
					int at = (top + y) * W;
					for (int x = 0; x < W; x++)
					{
						float u = Math.Max(0f, (x - 0.5f * Coarse) / Coarse);
						int x0 = Math.Min(gw - 2, (int)u);
						u = Math.Min(1f, u - x0);
						int i = y0 * gw + x0;
						float w00 = (1 - u) * (1 - v), w10 = u * (1 - v), w01 = (1 - u) * v, w11 = u * v;
						int cb = (int)(255f * (b[i] * w00 + b[i + 1] * w10 + b[i + gw] * w01 + b[i + gw + 1] * w11)) + ground.B;
						int cg = (int)(255f * (g[i] * w00 + g[i + 1] * w10 + g[i + gw] * w01 + g[i + gw + 1] * w11)) + ground.G;
						int cr = (int)(255f * (r[i] * w00 + r[i + 1] * w10 + r[i + gw] * w01 + r[i + gw + 1] * w11)) + ground.R;
						px[at + x] = -16777216 | Math.Min(255, cr) << 16 | Math.Min(255, cg) << 8 | Math.Min(255, cb);
					}
				}
				foreach (Dot d in dots)
				{
					int x0 = Math.Max(0, (int)Math.Floor(d.X - d.Rx - 1)), x1 = Math.Min(W - 1, (int)Math.Ceiling(d.X + d.Rx + 1));
					int y0 = Math.Max(0, (int)Math.Floor(d.Y - d.Ry - 1)), y1 = Math.Min(H - 1, (int)Math.Ceiling(d.Y + d.Ry + 1));
					double mean = 0.5 * (d.Rx + d.Ry);
					for (int y = y0; y <= y1; y++)
					{
						double dy = (y + 0.5 - d.Y) / d.Ry;
						for (int x = x0; x <= x1; x++)
						{
							double dx = (x + 0.5 - d.X) / d.Rx, a = Math.Max(0.0, Math.Min(1.0, 0.5 + (1.0 - Math.Sqrt(dx * dx + dy * dy)) * mean));
							if (a <= 0.0) continue;
							int i = (top + y) * W + x, p = px[i], pr = p >> 16 & 255, pg = p >> 8 & 255, pb = p & 255;
							px[i] = -16777216 | (int)(pr + (d.C.R - pr) * a) << 16 | (int)(pg + (d.C.G - pg) * a) << 8 | (int)(pb + (d.C.B - pb) * a);
						}
					}
				}
			}
		}

		private const int Gap = 2;

		/// <summary>How many dots wide a line is.</summary>
		private static int Wide(string text, int space)
		{
			int w = 0;
			foreach (char c in text) w += (c == ' ' ? space : VrSignFont.Letters.TryGetValue(c, out string l) ? l[0] == '1' ? 10 : l[0] - '0' : 0) + Gap;
			return Math.Max(0, w - Gap);
		}

		/// <summary>The lit dots of a line, `high` (12 to 16) rows of them: gives each one's column and row.</summary>
		private static void Lay(string text, int high, int space, Action<int, int> lit)
		{
			int at = 0;
			foreach (char c in text)
			{
				if (c == ' ') { at += space + Gap; continue; }
				if (!VrSignFont.Letters.TryGetValue(c, out string letter)) continue;
				string[] p = letter.Split(';');
				int width = int.Parse(p[0], CultureInfo.InvariantCulture);
				int[] twice = p[1].Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).Take(high - 12).ToArray();
				int row = 0;
				for (int k = 0; k < 12; k++)
				{
					int bits = int.Parse(p[2].Substring(3 * k, 3), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
					for (int n = 1 + twice.Count(t => t == k); n > 0; n--, row++)
					{
						for (int x = 0; x < width; x++) if ((bits >> 11 - x & 1) != 0) lit(at + x, row);
					}
				}
				at += width + Gap;
			}
		}

		/// <summary>A line of text, its middle at x (or, left: its left edge), its top at y.</summary>
		private static void Write(Board b, string text, double x, bool left, double y, double px, double py, int high, int space, Color c, Color shine, double much, double fill = 0.36)
		{
			double x0 = left ? x : x - 0.5 * Wide(text, space) * px;
			Lay(text, high, space, (i, j) => b.Light(x0 + (i + 0.5) * px, y + (j + 0.5) * py, fill * px, fill * py, c, shine, much));
		}

		// ---- the R142A's ----

		private static readonly Color Red = Color.FromArgb(255, 30, 88), RedShine = Color.FromArgb(225, 16, 26), Green = Color.FromArgb(70, 232, 96), GreenShine = Color.FromArgb(10, 170, 40);

		/// <summary>In the car, by the ceiling: a red text at a time, the line in front of it. Four rows, shown in turn.</summary>
		private static int[] RedInside(VrSignWords w)
		{
			const int wide = 1044, row = 111, space = 5;
			const double pitch = 5.0, left = 122.0, right = 1044.0, top = 13.0;
			bool Fits(string s) => Wide(s, space) * pitch <= right - left - 12.0;
			int[] px = new int[wide * row * 4];
			string[] rows = new string[4];
			if (w.Line.Length == 0 && !w.Dark) for (int i = 0; i < 4; i++) rows[i] = i % 2 == 0 ? string.Join(" ", w.To) : "";
			else if (!w.Dark)
			{
				string[] stop = Lines(w.Stop, Fits);
				rows[0] = Fit("TO " + string.Join("-", w.To), Fits);
				rows[1] = w.Stop.Length == 0 ? rows[0] : w.Here ? "THIS IS" : "THE NEXT STOP IS";
				rows[2] = w.Stop.Length == 0 ? "" : stop[0];
				rows[3] = stop.Length > 1 ? stop[1] : Clock(w.Minute, false);
				if (w.Here && w.Last) { rows[0] = "THE LAST STOP"; }
			}
			bool green = w.Line == "4" || w.Line == "5" || w.Line == "6";
			for (int i = 0; i < 4; i++)
			{
				Board b = new Board(wide, row);
				if (!w.Dark && w.Line.Length > 0) Write(b, (w.Diamond ? "<" : "(") + w.Line + (w.Diamond ? ">" : ")"), 5.0, true, top, pitch, pitch, 16, space, green ? Green : Red, green ? GreenShine : RedShine, 1.15, 0.40);
				if (!string.IsNullOrEmpty(rows[i])) Write(b, rows[i], w.Line.Length > 0 ? 0.5 * (left + right) : 0.5 * wide, false, top, pitch, pitch, 16, space, Red, RedShine, 1.15, 0.40);
				b.Into(px, i * row, Color.FromArgb(17, 17, 17), 1);
			}
			return px;
		}

		/// <summary>The letters of the outside sign as strokes, on a grid of four by six from the top left: lines parted by a
		/// space, points by a comma ("06" is the left, the bottom).</summary>
		private static readonly Dictionary<char, string> Strokes = new Dictionary<char, string>
		{
			{ 'A', "06,01,10,30,41,46 03,43" }, { 'B', "00,30,41,42,33,03 33,44,45,36,06,00" }, { 'C', "41,30,10,01,05,16,36,45" }, { 'D', "00,30,41,45,36,06,00" }, { 'E', "40,00,06,46 03,33" }, { 'F', "40,00,06 03,33" },
			{ 'G', "41,30,10,01,05,16,36,45,43,23" }, { 'H', "00,06 40,46 03,43" }, { 'I', "20,26" }, { 'J', "40,45,36,16,05" }, { 'K', "00,06 40,03 13,46" }, { 'L', "00,06,46" }, { 'M', "06,00,23,40,46" }, { 'N', "06,00,46,40" },
			{ 'O', "10,30,41,45,36,16,05,01,10,30" }, { 'P', "06,00,30,41,42,33,03" }, { 'Q', "10,30,41,45,36,16,05,01,10,30 24,46" }, { 'R', "06,00,30,41,42,33,03 23,46" }, { 'S', "41,30,10,01,02,13,33,44,45,36,16,05" }, { 'T', "00,40 20,26" },
			{ 'U', "00,05,16,36,45,40" }, { 'V', "00,04,26,44,40" }, { 'W', "00,06,23,46,40" }, { 'X', "00,46 40,06" }, { 'Y', "00,23,40 23,26" }, { 'Z', "00,40,06,46" },
			{ '0', "10,30,41,45,36,16,05,01,10,30" }, { '1', "11,20,26" }, { '2', "01,10,30,41,42,33,13,04,06,46" }, { '3', "01,10,30,41,42,33,44,45,36,16,05 23,33" }, { '4', "30,04,44 30,36" }, { '5', "40,00,02,32,43,45,36,16,05" },
			{ '6', "41,30,10,01,05,16,36,45,44,33,03" }, { '7', "00,40,41,26" }, { '8', "10,30,41,42,33,13,02,01,10,30 33,44,45,36,16,05,04,13" }, { '9', "05,16,36,45,41,30,10,01,02,13,43" }, { '-', "13,33" }, { '\'', "20,21" }, { '/', "40,06" },
			{ '&', "46,01,10,21,04,05,16,26,44" }
		};

		private static void Stroke(System.Drawing.Graphics g, char c, RectangleF box, float thick, Brush lit)
		{
			if (!Strokes.TryGetValue(c, out string s)) return;
			using (Pen pen = new Pen(lit, thick) { LineJoin = LineJoin.Round, StartCap = LineCap.Flat, EndCap = LineCap.Flat })
			{
				RectangleF m = RectangleF.Inflate(box, -0.5f * thick, -0.5f * thick);
				foreach (string line in s.Split(' '))
				{
					PointF[] p = line.Split(',').Select(q => new PointF(m.X + (q[0] - '0') * m.Width / 4f, m.Y + (q[1] - '0') * m.Height / 6f)).ToArray();
					bool[] round = new bool[p.Length];
					string[] at = line.Split(',');
					for (int i = 0; i + 1 < p.Length; i++) round[i] = Corner(at[i], at[i + 1]);
					using (GraphicsPath path = new GraphicsPath())
					{
						// a stroke that ends at the letter's edge goes on to it (the strokes' middles are half a stroke inside it); one
						// that ends round a corner goes on a little, straight up or down
						if (round[0]) path.AddLine(new PointF(p[0].X, p[0].Y + (p[1].Y < p[0].Y ? 0.45f : -0.45f) * thick), p[0]);
						else Reach(p, 0, 1, m, 0.5f * thick);
						if (!round[p.Length - 2]) Reach(p, p.Length - 1, p.Length - 2, m, 0.5f * thick);
						for (int i = 0; i + 1 < p.Length; i++)
						{
							if (!round[i]) { path.AddLine(p[i], p[i + 1]); continue; }
							// round the corner: the outer one of the two is where the letter's side is
							bool first = at[i][0] == '0' || at[i][0] == '4';
							PointF side = first ? p[i] : p[i + 1], end = first ? p[i + 1] : p[i], corner = new PointF(side.X, end.Y);
							PointF c1 = new PointF(p[i].X + 0.62f * (corner.X - p[i].X), p[i].Y + 0.62f * (corner.Y - p[i].Y)), c2 = new PointF(p[i + 1].X + 0.62f * (corner.X - p[i + 1].X), p[i + 1].Y + 0.62f * (corner.Y - p[i + 1].Y));
							path.AddBezier(p[i], c1, c2, p[i + 1]);
						}
						if (round[p.Length - 2]) path.AddLine(p[p.Length - 1], new PointF(p[p.Length - 1].X, p[p.Length - 1].Y + (p[p.Length - 2].Y < p[p.Length - 1].Y ? 0.45f : -0.45f) * thick));
						g.DrawPath(pen, path);
					}
				}
			}
		}

		/// <summary>Whether a piece of a stroke is a letter's round corner: one step across, one down, from its side.</summary>
		private static bool Corner(string a, string b) => Math.Abs(a[0] - b[0]) == 1 && Math.Abs(a[1] - b[1]) == 1 && (a[0] == '0' || a[0] == '4' || b[0] == '0' || b[0] == '4');

		private static void Reach(PointF[] p, int end, int next, RectangleF m, float by)
		{
			float dx = p[end].X - p[next].X, dy = p[end].Y - p[next].Y, l = (float)Math.Sqrt(dx * dx + dy * dy);
			bool edge = p[end].X <= m.Left + 0.01f || p[end].X >= m.Right - 0.01f || p[end].Y <= m.Top + 0.01f || p[end].Y >= m.Bottom - 0.01f;
			if (edge && l > 0f) p[end] = new PointF(p[end].X + dx / l * by, p[end].Y + dy / l * by);
		}

		/// <summary>One figure of the outside sign: a pane of glass, olive, and its yellow pieces with the seams between them.</summary>
		private static void Pane(System.Drawing.Graphics g, RectangleF r, char c, RectangleF letter, float thick, float seam)
		{
			using (GraphicsPath path = new GraphicsPath())
			{
				path.AddRectangle(r);
				using (PathGradientBrush glass = new PathGradientBrush(path) { CenterColor = Color.FromArgb(77, 91, 1), SurroundColors = new[] { Color.FromArgb(72, 62, 6) }, FocusScales = new PointF(0.72f, 0.82f) }) g.FillRectangle(glass, r);
			}
			if (c == ' ') return;
			using (LinearGradientBrush lit = new LinearGradientBrush(RectangleF.Inflate(letter, 1f, 1f), Color.FromArgb(255, 255, 82), Color.FromArgb(255, 226, 78), 62f)) Stroke(g, c, letter, thick, lit);
			using (Pen line = new Pen(Color.FromArgb(200, 77, 86, 4), seam))
			{
				float w = letter.Width, h = letter.Height, x = letter.X, y = letter.Y;
				foreach (float f in new[] { 0.155f, 0.25f, 0.375f, 0.54f, 0.67f, 0.835f }) g.DrawLine(line, x, y + f * h, x + w, y + f * h);
				foreach (float f in new[] { 0.24f, 0.385f, 0.62f, 0.765f }) g.DrawLine(line, x + f * w, y, x + f * w, y + h);
				foreach (float f in new[] { 0f, 0.375f, 0.67f })
				{
					float y0 = y + f * h, y1 = y + (f + 0.25f) * h;
					g.DrawLine(line, x, y0, x + 0.24f * w, y1);
					g.DrawLine(line, x + 0.24f * w, y0, x, y1);
					g.DrawLine(line, x + 0.765f * w, y0, x + w, y1);
					g.DrawLine(line, x + w, y0, x + 0.765f * w, y1);
				}
			}
		}

		/// <summary>In the window, for the platform: the line and twenty letters, yellow. Three rows, shown in turn.</summary>
		private static int[] YellowSide(VrSignWords w)
		{
			const int wide = 1210, row = 192, cells = 20;
			const float s = 1210f / 2019f;
			using (Bitmap picture = new Bitmap(wide, 3 * row, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
			using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(picture))
			{
				g.Clear(Color.Black);
				g.SmoothingMode = SmoothingMode.AntiAlias;
				string[] rows = { "", "", "" };
				bool Fits(string t) => t.Length <= cells;
				if (!w.Dark)
				{
					rows[0] = Fit((w.Line.Length > 0 ? "TO " : "") + string.Join("-", w.To), Fits);
					rows[1] = w.By.Length > 0 ? Fit(w.By[0], Fits) : rows[0];
					rows[2] = w.By.Length > 1 ? Fit(w.By[1], Fits) : rows[1];
				}
				for (int i = 0; i < 3; i++)
				{
					float y = i * row;
					Pane(g, new RectangleF(98f * s, y + 28f * s, 156f * s, 259f * s), w.Line.Length > 0 && !w.Dark ? w.Line[0] : ' ', new RectangleF(102f * s, y + 39f * s, 150f * s, 240f * s), 37f * s, 1.3f);
					int start = (cells - rows[i].Length) / 2;
					for (int c = 0; c < cells; c++)
					{
						float x = (282f + c * 80.9f) * s;
						char letter = c >= start && c < start + rows[i].Length ? rows[i][c - start] : ' ';
						Pane(g, new RectangleF(x, y + 98f * s, 70f * s, 120f * s), letter, new RectangleF(x + 6f * s, y + 109f * s, 60f * s, 99f * s), 14.5f * s, 0.7f);
					}
				}
				return Pixels(picture);
			}
		}

		// ---- the R211A's ----

		private static readonly Color White = Color.FromArgb(255, 240, 255), Pink = Color.FromArgb(196, 160, 190), Pale = Color.FromArgb(232, 238, 255), PaleShine = Color.FromArgb(150, 156, 178);

		/// <summary>A line's colour, its glow, and whether its letter is dark.</summary>
		internal static Color LineColour(string line, out bool dark)
		{
			dark = false;
			switch (line)
			{
				case "A": case "C": case "E": return Color.FromArgb(0, 24, 255);
				case "B": case "D": case "F": case "M": return Color.FromArgb(255, 52, 0);
				case "G": return Color.FromArgb(0, 176, 72);
				case "J": case "Z": return Color.FromArgb(176, 74, 0);
				case "N": case "Q": case "R": case "W": dark = true; return Color.FromArgb(240, 212, 0);
				case "1": case "2": case "3": return Color.FromArgb(232, 24, 24);
				case "4": case "5": case "6": return Color.FromArgb(0, 160, 40);
				case "7": return Color.FromArgb(176, 20, 180);
				default: return Color.FromArgb(128, 130, 134);
			}
		}

		/// <summary>The line's disc (or diamond) in dots, `across` by `down` of them, its letter left out of it or lit in it.</summary>
		private static void Bullet(Board b, VrSignWords w, double x, double y, double px, double py, int across, int down, bool[,] letter, Color lit, Color shine, double much)
		{
			Color c = LineColour(w.Line, out bool dark), edge = Color.FromArgb(Math.Min(255, c.R + 60), Math.Min(255, c.G + 60), Math.Min(255, c.B + 60));
			for (int j = 0; j < down; j++)
			{
				for (int i = 0; i < across; i++)
				{
					double u = (i + 0.5 - 0.5 * across) / (0.5 * across), v = (j + 0.5 - 0.5 * down) / (0.5 * down);
					bool inside = w.Diamond ? Math.Abs(u) + Math.Abs(v) <= 1.02 : u * u + v * v <= 1.03;
					if (!inside) continue;
					double cx = x + (i + 0.5) * px, cy = y + (j + 0.5) * py;
					if (letter[i, j])
					{
						if (!dark) b.Light(cx, cy, 0.42 * px, 0.40 * py, lit, shine, much);
					}
					else
					{
						b.Light(cx, cy, 0.46 * px, 0.44 * py, edge, c, 0.0);
						b.Light(cx, cy, 0.34 * px, 0.32 * py, c, c, 1.6 * much);
					}
				}
			}
		}

		/// <summary>The line's letter in the disc's dots.</summary>
		private static bool[,] Large(string line, int across, int down, float size)
		{
			bool[,] on = new bool[across, down];
			using (Bitmap m = new Bitmap(across, down, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
			using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(m))
			using (GraphicsPath path = new GraphicsPath())
			using (FontFamily family = new FontFamily("Arial"))
			{
				g.Clear(Color.Black);
				g.SmoothingMode = SmoothingMode.AntiAlias;
				path.AddString(line, family, (int)FontStyle.Bold, size, new PointF(0f, 0f), StringFormat.GenericTypographic);
				RectangleF r = path.GetBounds();
				using (Matrix move = new Matrix()) { move.Translate(0.5f * across - r.X - 0.5f * r.Width, 0.5f * down - r.Y - 0.5f * r.Height); path.Transform(move); }
				g.FillPath(Brushes.White, path);
				for (int j = 0; j < down; j++) for (int i = 0; i < across; i++) on[i, j] = m.GetPixel(i, j).R > 118;
			}
			return on;
		}

		/// <summary>In the car: five rows, shown in turn.</summary>
		private static int[] WhiteInside(VrSignWords w)
		{
			const int wide = 878, row = 128, space = 3;
			const double px = 5.25, py = 6.1, left = 112.0;
			int[] into = new int[wide * row * 5];
			string[] rows = { "", "", "", "", "" };
			bool Fits(string s) => Wide(s, space) * px <= wide - left - 14.0;
			if (!w.Dark)
			{
				string[] to = w.To.Length > 1 ? new[] { Fit("TO " + w.To[0], Fits), Fit(w.To[1], Fits) } : new[] { Fit("TO " + w.To[0], Fits), w.By.Length > 0 ? Fit(w.By[0], Fits) : "" };
				string[] stop = Lines(w.Stop, Fits);
				rows[0] = to[0];
				rows[1] = to[1].Length > 0 ? to[1] : to[0];
				rows[2] = w.Stop.Length == 0 ? to[0] : w.Here ? w.Last ? "THE LAST STOP" : "THIS IS" : "THE NEXT STOP IS";
				rows[3] = w.Stop.Length == 0 ? rows[1] : stop[0];
				rows[4] = stop.Length > 1 ? stop[1] : Clock(w.Minute, true);
			}
			bool[,] letter = w.Dark ? null : Large(w.Line, 18, 16, w.Diamond ? 12f : 15.5f);
			for (int i = 0; i < 5; i++)
			{
				Board b = new Board(wide, row);
				if (!w.Dark)
				{
					if (w.Line.Length > 0) Bullet(b, w, 5.0, 14.0, px, py, 18, 16, letter, White, Color.FromArgb(170, 170, 230), 0.60);
					Write(b, rows[i].Replace('0', Slashed), 0.5 * (left + wide), false, 15.0, px, py, 15, space, White, Pink, 3.4, 0.42);
				}
				b.Into(into, i * row, Color.Black, 2);
			}
			return into;
		}

		/// <summary>In the window, for the platform: the line and two lines of text. Six rows, shown in turn.</summary>
		private static int[] ColourSide(VrSignWords w)
		{
			const int wide = 628, row = 240, space = 2;
			const double s = 1.5, p = 3.1 * s, left = 140.0 * s;
			int[] into = new int[wide * row * 6];
			bool Fits(string t) => Wide(t, space) * p <= wide - left - 6.0;
			string[][] pages = new string[3][];
			if (!w.Dark)
			{
				pages[0] = w.To.Length > 1 ? new[] { Fit(w.To[0], Fits), Fit(w.To[1], Fits) } : Lines(w.To[0], Fits);
				for (int k = 1; k < 3; k++) pages[k] = w.By.Length >= k ? Lines(w.By[k - 1], Fits, w.By[k - 1].Length > 9) : k > 1 && w.By.Length > 0 ? pages[1] : pages[0];
			}
			bool[,] letter = w.Dark ? null : Large(w.Line, 32, 32, w.Diamond ? 22f : 26f);
			for (int i = 0; i < 6; i++)
			{
				if (i > 2 || w.Dark && i > 0)
				{
					// the same three again
					if (i > 2) Array.Copy(into, (i - 3) * row * wide, into, i * row * wide, row * wide);
					else Array.Copy(into, 0, into, i * row * wide, row * wide);
					continue;
				}
				Board b = new Board(wide, row);
				if (!w.Dark)
				{
					if (w.Line.Length > 0) Bullet(b, w, 7.0 * s, 7.0 * s, 3.93 * s, 4.56 * s, 32, 32, letter, White, Color.FromArgb(150, 150, 230), 0.45);
					string[] t = pages[i];
					double y = t.Length > 1 ? 38.0 * s : 60.0 * s, middle = 0.5 * (left + wide);
					Write(b, t[0].Replace('0', Slashed), middle, false, y, p, p, 12, space, Pale, PaleShine, 1.7, 0.40);
					if (t.Length > 1) Write(b, t[1].Replace('0', Slashed), middle, false, y + 14.2 * p, p, p, 12, space, Pale, PaleShine, 1.7, 0.40);
				}
				b.Into(into, i * row, Color.Black, 3);
			}
			return into;
		}

		/// <summary>On the front, beside the line's own disc: where it goes, in two lines.</summary>
		private static int[] FrontText(VrSignWords w)
		{
			const int wide = 578, high = 194, space = 2;
			const double p = 6.2;
			int[] into = new int[wide * high];
			bool Fits(string t) => Wide(t, space) * p <= wide - 4.0;
			Board b = new Board(wide, high);
			if (!w.Dark)
			{
				string[] t = w.To.Length > 1 ? new[] { Fit(w.To[0], Fits), Fit(w.To[1], Fits) } : Lines(w.To[0], Fits);
				Write(b, t[0].Replace('0', Slashed), 0.5 * wide, false, t.Length > 1 ? 13.0 : 55.0, p, p, 12, space, Pale, PaleShine, 3.4, 0.40);
				if (t.Length > 1) Write(b, t[1].Replace('0', Slashed), 0.5 * wide, false, 106.0, p, p, 12, space, Pale, PaleShine, 3.4, 0.40);
			}
			b.Into(into, 0, Color.Black, 4);
			return into;
		}

		/// <summary>On the front: the line's disc, or its diamond, lit.</summary>
		private static int[] FrontBullet(VrSignWords w)
		{
			const int size = 512, across = 64;
			int[] into = new int[size * size];
			Board b = new Board(size, size);
			if (!w.Dark && w.Line.Length > 0) Bullet(b, w, 0.0, 0.0, 8.0, 8.0, across, across, Large(w.Line, across, across, w.Diamond ? 42f : 52f), White, Color.FromArgb(150, 150, 230), 0.45);
			b.Into(into, 0, Color.Black, 3);
			return into;
		}

		// ---- the R160A's: single lamps, amber and red (DESIGN §17.58) ----

		private static readonly Color Amber = Color.FromArgb(255, 226, 74), AmberShine = Color.FromArgb(230, 96, 0), Lamp = Color.FromArgb(255, 74, 96), LampShine = Color.FromArgb(214, 0, 26), Fire = Color.FromArgb(255, 58, 44), FireShine = Color.FromArgb(190, 8, 4);

		/// <summary>The line's letter filling a field of dots, as the big ones of these signs do.</summary>
		private static bool[,] Tall(string line, int across, int down)
		{
			bool[,] on = new bool[across, down];
			if (line.Length == 0) return on;
			const int fine = 8;
			using (Bitmap m = new Bitmap(across * fine, down * fine, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
			using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(m))
			using (GraphicsPath path = new GraphicsPath())
			using (FontFamily family = new FontFamily("Arial"))
			{
				g.Clear(Color.Black);
				path.AddString(line, family, (int)FontStyle.Bold, 100f, new PointF(0f, 0f), StringFormat.GenericTypographic);
				RectangleF r = path.GetBounds();
				float sy = down * fine / r.Height, sx = Math.Min(across * fine / r.Width, 1.15f * sy); // (a 1 or an I isn't drawn out to the whole width)
				using (Matrix move = new Matrix(sx, 0f, 0f, sy, 0.5f * across * fine - sx * (r.X + 0.5f * r.Width), -sy * r.Y)) path.Transform(move);
				g.FillPath(Brushes.White, path);
				for (int j = 0; j < down; j++)
				{
					for (int i = 0; i < across; i++)
					{
						int n = 0;
						for (int y = 1; y < fine; y += 2) for (int x = 1; x < fine; x += 2) if (m.GetPixel(i * fine + x, j * fine + y).R > 127) n++;
						on[i, j] = n >= 8;
					}
				}
			}
			return on;
		}

		/// <summary>In the car, under the ceiling at both ends: the line in amber, the text in red. Five rows, shown in turn.</summary>
		private static int[] LampsInside(VrSignWords w)
		{
			const int wide = 1024, row = 80, space = 4;
			const double pitch = 4.35, left = 92.0, top = 5.0;
			int[] into = new int[wide * row * 5];
			string[] rows = { "", "", "", "", "" };
			bool Fits(string s) => Wide(s, space) * pitch <= wide - left - 8.0;
			if (!w.Dark)
			{
				string to = Fit("TO " + string.Join("-", w.To), Fits);
				string[] stop = Lines(w.Stop, Fits);
				if (w.Stop.Length == 0) for (int i = 0; i < 5; i++) rows[i] = i == 0 ? Clock(w.Minute, false) : to;
				else if (w.Here) rows = new[] { "THIS IS", stop[0], stop[stop.Length - 1], w.Last ? "THE LAST STOP" : "THIS IS", stop[0] };
				else rows = new[] { Clock(w.Minute, false), to, "THE NEXT STOP IS", stop[0], stop[stop.Length - 1] };
			}
			for (int i = 0; i < 5; i++)
			{
				Board b = new Board(wide, row);
				if (!w.Dark)
				{
					if (w.Line.Length > 0) Write(b, (w.Diamond ? "<" : "(") + w.Line + (w.Diamond ? ">" : ")"), 3.0, true, top, pitch, pitch, 16, 3, Amber, AmberShine, 0.80, 0.40);
					Write(b, rows[i], 0.5 * (left + wide), false, top, pitch, pitch, 16, space, Lamp, LampShine, 0.80, 0.40);
				}
				b.Into(into, i * row, Color.Black, 1);
			}
			return into;
		}

		/// <summary>In the window, for the platform: the line, large, and a line of text, all amber. Three rows, shown in turn: how it goes,
		/// and where.</summary>
		private static int[] LampsSide(VrSignWords w)
		{
			const int wide = 1024, row = 174, space = 4;
			const double pitch = 5.75, left = 122.0, big = 7.65;
			int[] into = new int[wide * row * 3];
			bool Fits(string t) => Wide(t, space) * pitch <= wide - left - 10.0;
			string[] rows = { "", "", "" };
			if (!w.Dark)
			{
				rows[2] = Fit(string.Join("-", w.To), Fits);
				for (int k = 0; k < 2; k++) rows[k] = w.By.Length > k ? Fit(w.By[k], Fits) : w.By.Length > 0 ? rows[0] : rows[2];
			}
			bool[,] letter = w.Dark ? null : Tall(w.Line, 12, 20);
			for (int i = 0; i < 3; i++)
			{
				Board b = new Board(wide, row);
				if (!w.Dark)
				{
					for (int y = 0; y < 20; y++) for (int x = 0; x < 12; x++) if (letter[x, y]) b.Light(16.0 + (x + 0.5) * big, 11.0 + (y + 0.5) * big, 0.36 * big, 0.36 * big, Amber, AmberShine, 1.7);
					Write(b, rows[i], 0.5 * (left + wide), false, 53.0, pitch, pitch, 12, space, Amber, AmberShine, 1.3, 0.40);
				}
				b.Into(into, i * row, Color.Black, 2);
			}
			return into;
		}

		/// <summary>On the front: the line's letter in a ring (or a diamond) of lamps, all red.</summary>
		private static int[] LampsFront(VrSignWords w)
		{
			const int wide = 512, high = 396, across = 16, down = 26;
			const double pitch = 7.45, cx = 256.0, cy = 199.0;
			int[] into = new int[wide * high];
			Board b = new Board(wide, high);
			if (!w.Dark && w.Line.Length > 0)
			{
				bool[,] letter = Tall(w.Line, across, down);
				double k = w.Diamond ? 0.86 : 1.0;
				for (int y = 0; y < down; y++) for (int x = 0; x < across; x++) if (letter[x, y]) b.Light(cx + (x + 0.5 - 0.5 * across) * pitch * k, cy + (y + 0.5 - 0.5 * down) * pitch * k, 0.33 * pitch, 0.33 * pitch, Fire, FireShine, 1.5);
				for (int ring = 0; ring < 3; ring++)
				{
					double r = 162.0 + 7.6 * ring;
					int n = 104;
					for (int i = 0; i < n; i++)
					{
						double a = 2.0 * Math.PI * (i + 0.5 * (ring % 2)) / n, dx = Math.Sin(a), dy = -Math.Cos(a);
						if (w.Diamond) { double side = 1.07 / (Math.Abs(dx) + Math.Abs(dy)); dx *= side; dy *= side; }
						b.Light(cx + r * dx, cy + r * dy, 2.5, 2.5, Fire, FireShine, 1.1);
					}
				}
			}
			b.Into(into, 0, Color.FromArgb(30, 30, 31), 3);
			return into;
		}

		/// <summary>The strip map over the doors: on the left a small screen with the line, then the next ten stops on slanting strips
		/// of lamps, the last ones of the line, and its end.</summary>
		private static int[] LampsMap(VrSignWords w)
		{
			const float s = 2048f / 2073f;
			using (Bitmap picture = new Bitmap(2048, 315, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
			using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(picture))
			{
				g.Clear(Color.Black);
				g.SmoothingMode = SmoothingMode.AntiAlias;
				g.TextRenderingHint = TextRenderingHint.AntiAlias;
				g.ScaleTransform(s, s);
				// the strips: the middle of each one's lower end; they go up to the right, 204 across and 204 up
				float[] strips = { 417f, 508f, 593f, 677f, 762f, 847f, 932f, 1017f, 1102f, 1187f, 1324f, 1408f, 1493f, 1578f, 1662f, 1828f };
				using (Pen glass = new Pen(Color.FromArgb(11, 11, 11), 44f)) foreach (float x in strips) g.DrawLine(glass, x, 259f, x + 204f, 55f);
				if (w.Dark) return Pixels(picture);
				Color colour = LineColour(w.Line, out bool dark);
				using (FontFamily family = new FontFamily("Arial"))
				using (Font large = new Font(family, 28f, FontStyle.Regular, GraphicsUnit.Pixel), small = new Font(family, 17f, FontStyle.Regular, GraphicsUnit.Pixel), what = new Font(family, 25f, FontStyle.Bold, GraphicsUnit.Pixel))
				using (SolidBrush paint = new SolidBrush(colour), white = new SolidBrush(Color.FromArgb(226, 226, 244)), red = new SolidBrush(Color.FromArgb(255, 16, 44)), dim = new SolidBrush(Color.FromArgb(150, 150, 200)))
				{
					Text(g, w.By.Length > 0 ? Small(w.By[0]) : Small(string.Join("-", w.To)), large, white, 69f, 74f, 232f, false);
					Text(g, "to " + string.Join("-", w.To.Select(Small)), small, white, 69f, 111f, 232f, false);
					if (w.By.Length > 1) Text(g, Small(w.By[1]), small, white, 69f, 131f, 232f, false);
					if (w.Line.Length > 0) Disc(g, w.Line, w.Diamond, new RectangleF(207f, 156f, 86f, 86f), paint, dark ? Brushes.Black : white);
					// the first strip is where you're going, or are: a red frame, and what it is written beside it
					if (w.Stop.Length > 0)
					{
						GraphicsState was = g.Save();
						g.TranslateTransform(443f, 164f);
						g.RotateTransform(-45f);
						string says = w.Here ? w.Last ? "Last Stop" : "This Stop" : w.Last ? "Last Stop" : "Next Stop";
						SizeF m = g.MeasureString(says, what, 9999, StringFormat.GenericTypographic);
						g.ScaleTransform(1.35f, 1.35f);
						g.DrawString(says, what, red, -0.5f * m.Width, -0.62f * m.Height, StringFormat.GenericTypographic);
						g.Restore(was);
						using (Pen frame = new Pen(Color.FromArgb(255, 16, 44), 6f) { LineJoin = LineJoin.Miter }) g.DrawPolygon(frame, new[] { new PointF(605f, 34f), new PointF(642f, 71f), new PointF(433f, 280f), new PointF(396f, 243f) });
						string[] all = new[] { w.Stop }.Concat(w.Further).ToArray();
						bool far = all.Length > 10;
						for (int i = 0; i < Math.Min(10, all.Length); i++) Strip(g, all[i], strips[i]);
						if (far)
						{
							string[] rest = all.Skip(10).ToArray(), before = rest.Take(rest.Length - 1).ToArray();
							before = before.Skip(Math.Max(0, before.Length - 5)).ToArray();
							for (int i = 0; i < before.Length; i++) Strip(g, before[i], strips[10 + i]);
							Strip(g, rest[rest.Length - 1], strips[15]);
							GraphicsState there = g.Save();
							g.TranslateTransform(1331f, 184f);
							g.RotateTransform(-45f);
							SizeF f = g.MeasureString("Further Stops", what, 9999, StringFormat.GenericTypographic);
							g.DrawString("Further Stops", what, dim, -0.5f * f.Width, -0.5f * f.Height, StringFormat.GenericTypographic);
							g.Restore(there);
						}
					}
				}
				return Pixels(picture);
			}
		}

		/// <summary>A station's name in amber lamps, up along a strip: written small in a field of dots, a hinted font's own ones.</summary>
		private static void Strip(System.Drawing.Graphics g, string name, float x)
		{
			const int high = 14;
			int wide;
			bool[,] on;
			using (Font f = new Font("Tahoma", 12f, FontStyle.Regular, GraphicsUnit.Pixel))
			using (Bitmap m = new Bitmap(320, high + 4, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
			using (System.Drawing.Graphics d = System.Drawing.Graphics.FromImage(m))
			{
				d.Clear(Color.Black);
				d.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
				d.DrawString(name, f, Brushes.White, 0f, 0f, StringFormat.GenericTypographic);
				wide = 0;
				on = new bool[m.Width, m.Height];
				for (int j = 0; j < m.Height; j++) for (int i = 0; i < m.Width; i++) if (m.GetPixel(i, j).R > 127) { on[i, j] = true; wide = Math.Max(wide, i + 1); }
			}
			if (wide == 0) return;
			const float pitch = 2.45f, room = 268f;
			float across = Math.Min(pitch, room / wide);
			GraphicsState was = g.Save();
			g.TranslateTransform(x, 259f);
			g.RotateTransform(-45f);
			using (SolidBrush shine = new SolidBrush(Color.FromArgb(70, 230, 96, 0)), lit = new SolidBrush(Color.FromArgb(255, 184, 44)))
			{
				for (int pass = 0; pass < 2; pass++)
				{
					float grow = pass == 0 ? 1.7f : 0f;
					for (int j = 0; j < on.GetLength(1); j++) for (int i = 0; i < wide; i++) if (on[i, j]) g.FillEllipse(pass == 0 ? shine : lit, 10f + i * across - grow, (j - 7.5f) * pitch - grow, across + 0.3f + 2f * grow, pitch + 0.3f + 2f * grow);
				}
			}
			g.Restore(was);
		}

		/// <summary>Capitals written small: "8 AV EXPRESS" is 8 Av Express.</summary>
		internal static string Small(string capitals) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(capitals.ToLowerInvariant());

		/// <summary>The strip map over the doors: the next stop, those after it, and the last one.</summary>
		private static int[] StripMap(VrSignWords w)
		{
			const float s = 1.5f, y = 186f;
			using (Bitmap picture = new Bitmap(2166, 390, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
			using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(picture))
			{
				g.Clear(Color.Black);
				if (w.Dark) return Pixels(picture);
				g.SmoothingMode = SmoothingMode.AntiAlias;
				g.TextRenderingHint = TextRenderingHint.AntiAlias;
				g.ScaleTransform(s, s);
				Color colour = LineColour(w.Line, out bool dark);
				if (!dark) colour = Color.FromArgb(colour.R * 13 / 16, Math.Min(255, colour.G * 13 / 16 + 40), colour.B * 13 / 16);
				using (SolidBrush paint = new SolidBrush(colour))
				using (Pen line = new Pen(colour, 13f), arm = new Pen(colour, 26f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
				using (FontFamily family = new FontFamily("Arial"))
				using (Font large = new Font(family, 25f, FontStyle.Regular, GraphicsUnit.Pixel), small = new Font(family, 17f, FontStyle.Regular, GraphicsUnit.Pixel), stop = new Font(family, 17f, FontStyle.Bold, GraphicsUnit.Pixel), label = new Font(family, 19f, FontStyle.Bold, GraphicsUnit.Pixel))
				{
					Disc(g, w.Line, w.Diamond, new RectangleF(24f, 14f, 94f, 94f), paint, dark ? Brushes.Black : Brushes.White);
					float ty = 116f;
					foreach (string by in w.By) { Text(g, Small(by), large, Brushes.White, 11f, ty, 258f, false); ty += 28f; }
					Text(g, "to " + string.Join("-", w.To.Select(Small)), small, Brushes.White, 13f, ty + 4f, 256f, false);
					string[] further = w.Further;
					bool ends = w.Last || further.Length == 0;
					if (!ends)
					{
						g.DrawLine(line, 285f, y, 1294f, y);
						string[] middle = further.Take(further.Length - 1).ToArray();
						float[] places = { 419f, 480f, 541f, 602f, 662f, 723f, 796f, 856f, 918f, 1014f, 1075f, 1136f, 1197f };
						bool more = middle.Length > places.Length;
						for (int i = 0; i < places.Length; i++)
						{
							int k = more && i >= 9 ? middle.Length - (places.Length - i) : i;
							if (k >= middle.Length) break;
							g.FillEllipse(Brushes.Black, places[i] - 6f, y - 6f, 12f, 12f);
							Along(g, middle[k], stop, Brushes.White, places[i] + 3f, y - 13f, 225f);
						}
						if (more)
						{
							g.FillRectangle(Brushes.Black, 955f, y - 8f, 32f, 16f);
							for (int k = 0; k < 3; k++) g.FillEllipse(paint, 961f + 8f * k, y - 3f, 6f, 6f);
						}
						Arm(g, further[further.Length - 1], "LAST STOP", 1294f, y, arm, paint, dark, family, label);
					}
					if (w.Stop.Length > 0) Arm(g, w.Stop, w.Here ? w.Last ? "LAST STOP" : "THIS STOP" : ends ? "LAST STOP" : "NEXT STOP", 285f, y, arm, paint, dark, family, label);
				}
				return Pixels(picture);
			}
		}

		/// <summary>One end of the line: a slanting bar with the station's name on it, and what it is along its side.</summary>
		private static void Arm(System.Drawing.Graphics g, string name, string what, float x, float y, Pen arm, Brush paint, bool dark, FontFamily family, Font label)
		{
			GraphicsState was = g.Save();
			g.TranslateTransform(x, y);
			g.RotateTransform(-44f);
			g.DrawLine(arm, 0f, 0f, 190f, 0f);
			g.FillEllipse(Brushes.Black, -8f, -8f, 16f, 16f);
			float size = 18f;
			SizeF m;
			while (true)
			{
				using (Font f = new Font(family, size, FontStyle.Bold, GraphicsUnit.Pixel))
				{
					m = g.MeasureString(name, f, 9999, StringFormat.GenericTypographic);
					if (m.Width <= 180f || size <= 9f)
					{
						g.DrawString(name, f, dark ? Brushes.Black : Brushes.White, 14f, -0.5f * m.Height, StringFormat.GenericTypographic);
						break;
					}
				}
				size -= 1f;
			}
			m = g.MeasureString(what, label, 9999, StringFormat.GenericTypographic);
			g.DrawString(what, label, paint, 14f, -14f - m.Height, StringFormat.GenericTypographic);
			g.Restore(was);
		}

		private static void Along(System.Drawing.Graphics g, string text, Font f, Brush b, float x, float y, float most)
		{
			GraphicsState was = g.Save();
			g.TranslateTransform(x, y);
			g.RotateTransform(-45f);
			SizeF m = g.MeasureString(text, f, 9999, StringFormat.GenericTypographic);
			if (m.Width > most) g.ScaleTransform(most / m.Width, 1f);
			g.DrawString(text, f, b, 0f, -0.5f * m.Height, StringFormat.GenericTypographic);
			g.Restore(was);
		}

		/// <summary>A line of text no wider than `most`: squeezed if it would be.</summary>
		internal static void Text(System.Drawing.Graphics g, string text, Font f, Brush b, float x, float y, float most, bool middle)
		{
			SizeF m = g.MeasureString(text, f, 9999, StringFormat.GenericTypographic);
			float squeeze = m.Width > most ? most / m.Width : 1f;
			GraphicsState was = g.Save();
			g.TranslateTransform(middle ? x - 0.5f * m.Width * squeeze : x, y);
			g.ScaleTransform(squeeze, 1f);
			g.DrawString(text, f, b, 0f, 0f, StringFormat.GenericTypographic);
			g.Restore(was);
		}

		/// <summary>A line's disc, or its diamond, with its letter.</summary>
		internal static void Disc(System.Drawing.Graphics g, string line, bool diamond, RectangleF r, Brush paint, Brush letter)
		{
			float cx = r.X + 0.5f * r.Width, cy = r.Y + 0.5f * r.Height;
			if (diamond) g.FillPolygon(paint, new[] { new PointF(cx, r.Top - 0.08f * r.Height), new PointF(r.Right + 0.08f * r.Width, cy), new PointF(cx, r.Bottom + 0.08f * r.Height), new PointF(r.Left - 0.08f * r.Width, cy) });
			else g.FillEllipse(paint, r);
			using (GraphicsPath path = new GraphicsPath())
			using (FontFamily family = new FontFamily("Arial"))
			{
				path.AddString(line, family, (int)FontStyle.Bold, (diamond ? 0.68f : 0.82f) * r.Height, new PointF(0f, 0f), StringFormat.GenericTypographic);
				RectangleF b = path.GetBounds();
				using (Matrix move = new Matrix()) { move.Translate(cx - b.X - 0.5f * b.Width, cy - b.Y - 0.5f * b.Height); path.Transform(move); }
				g.FillPath(letter, path);
			}
		}

		internal static int[] Pixels(Bitmap b)
		{
			int[] px = new int[b.Width * b.Height];
			System.Drawing.Imaging.BitmapData d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
			System.Runtime.InteropServices.Marshal.Copy(d.Scan0, px, 0, px.Length);
			b.UnlockBits(d);
			return px;
		}
	}
}
