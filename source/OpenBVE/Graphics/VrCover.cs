// OpenBVE VR: takes something painted out of a cab's photo (DESIGN §17.58).
//
// The R160A's master controller is only painted: on the console's photo seen from above, and on the wall's seen from the side. The
// kit puts a real one there (an <Attach>), so the painted ones have to go. vr.xml:
//
// <Cover part photo size rect patches name>
//   part     the cab part that shows the photo; photo: the picture's file name; size: its width and height in pixels.
//   rect     what's painted anew: left, top, right, bottom, in the photo's pixels.
//   patches  what goes there: "left,top,right,bottom,fromleft,fromtop,fromright,frombottom" each, parted by ";": a piece of the
//            rect and the piece of the same photo it's made from (turned over if its right is left of its left, stretched if it's
//            smaller). The first ones go first: a later one only fills what they leave. Each is shaded to meet what's already
//            round it, but not along the edges named after a last comma ("lb": left and bottom), where the photo still shows some
//            of what is to go.
//
// At load, the faces that show that piece of the photo are cut round it (VrCabLift.PaintOver) and get a picture of its own, made
// from the train's own photo and kept in the temporary folder. Nothing of a train's files is changed or shipped.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using OpenBveApi.Objects;
using OpenBveApi.Textures;
using PixelFormat = System.Drawing.Imaging.PixelFormat;
using TrainManager.Trains;

namespace OpenBve.Graphics
{
	internal static class VrCover
	{
		/// <summary>One that was made (the self-test looks at them).</summary>
		internal sealed class Made
		{
			internal string Name, File, Photo, Picture;
			internal double[] Size, Rect;
			/// <summary>How many triangles of it were painted over, and how many still show that piece of the photo.</summary>
			internal int Painted, Left;
		}

		internal static readonly List<Made> All = new List<Made>();
		/// <summary>How many the kit has (made or not).</summary>
		internal static int Wanted;

		internal static void Reset()
		{
			All.Clear();
			Wanted = 0;
		}

		private sealed class Patch
		{
			internal int X0, Y0, X1, Y1;
			internal double U0, V0, U1, V1;
			internal string Loose = "";
		}

		internal static void Configure(TrainBase train, XmlElement e)
		{
			Wanted++;
			string name = e.HasAttribute("name") ? e.GetAttribute("name") : "cover", photo = e.GetAttribute("photo"), file = e.GetAttribute("part");
			double[] size = Numbers(e.GetAttribute("size")), rect = Numbers(e.GetAttribute("rect"));
			List<Patch> patches = new List<Patch>();
			foreach (string p in e.GetAttribute("patches").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
			{
				string[] parts = p.Split(',');
				double[] n = Numbers(string.Join(",", parts.Take(8)));
				if (n.Length != 8 || parts.Length > 9) throw new ArgumentException("a patch is eight numbers: " + p.Trim());
				patches.Add(new Patch { X0 = (int)n[0], Y0 = (int)n[1], X1 = (int)n[2], Y1 = (int)n[3], U0 = n[4], V0 = n[5], U1 = n[6], V1 = n[7], Loose = parts.Length > 8 ? parts[8].Trim().ToLowerInvariant() : "" });
			}
			if (size.Length != 2 || rect.Length != 4 || patches.Count == 0 || rect[0] < 0 || rect[1] < 0 || rect[2] > size[0] || rect[3] > size[1] || rect[2] - rect[0] < 4 || rect[3] - rect[1] < 4)
			{
				throw new ArgumentException("it needs size, rect (inside it) and patches");
			}
			if (patches.Exists(p => p.X0 < rect[0] || p.Y0 < rect[1] || p.X1 > rect[2] || p.Y1 > rect[3] || p.X1 <= p.X0 || p.Y1 <= p.Y0)) throw new ArgumentException("a patch lies outside the rect");
			string path = VrCabLift.PhotoOf(train, file, photo);
			if (path == null)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": " + photo + " isn't on the cab part " + file + "; not painted over.");
				return;
			}
			string picture = Paint(path, size, Array.ConvertAll(rect, r => (int)r), patches);
			if (picture == null)
			{
				Program.FileSystem.AppendToLogFile("VR: " + name + ": " + photo + " isn't " + size[0] + " by " + size[1] + " pixels: another picture than this was made for; not painted over.");
				return;
			}
			Program.CurrentHost.RegisterTexture(picture, TextureParameters.NoChange, out OpenBveApi.Textures.Texture texture);
			AnimatedObject part = VrCabLift.PaintOver(train, file, photo, size, rect, texture, name, out int painted, out int left);
			if (part != null) VrCabKit.AddTo(train, -1, new List<AnimatedObject> { part });
			All.Add(new Made { Name = name, File = file, Photo = photo, Picture = picture, Size = size, Rect = rect, Painted = painted, Left = left });
			Program.FileSystem.AppendToLogFile("VR: " + name + ": painted over on " + photo + " (" + painted + " triangle(s), " + left + " left).");
		}

		private static double[] Numbers(string text)
		{
			List<double> n = new List<double>();
			foreach (string s in text.Split(','))
			{
				if (!double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return new double[0];
				n.Add(v);
			}
			return n.ToArray();
		}

		private const int Version = 1;

		/// <summary>The rect's new picture, as a file. It's made once (some tenths of a second: the photos are large) and found again
		/// the next time. Null: the photo has another size.</summary>
		private static string Paint(string path, double[] size, int[] rect, List<Patch> patches)
		{
			FileInfo info = new FileInfo(path);
			string all = Version + "|" + path.ToLowerInvariant() + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks + "|" + string.Join(",", rect) + "|" + string.Join(";", patches.Select(p => string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4},{5},{6},{7},{8}", p.X0, p.Y0, p.X1, p.Y1, p.U0, p.V0, p.U1, p.V1, p.Loose)));
			string code;
			using (MD5 md = MD5.Create()) code = BitConverter.ToString(md.ComputeHash(Encoding.UTF8.GetBytes(all))).Replace("-", "").ToLowerInvariant();
			string folder = Path.Combine(Path.GetTempPath(), "OpenBveVr"), file = Path.Combine(folder, "cover-" + code + ".png");
			if (File.Exists(file)) return file;
			Directory.CreateDirectory(folder);
			using (Bitmap photo = new Bitmap(path))
			{
				if (photo.Width != (int)size[0] || photo.Height != (int)size[1]) return null;
				using (Bitmap made = Patched(photo, rect, patches))
				{
					// (another game may be making the same one: a whole file appears, or none)
					string part = Path.Combine(folder, "cover-" + Guid.NewGuid().ToString("N") + ".part");
					made.Save(part, ImageFormat.Png);
					try { File.Move(part, file); }
					catch (IOException) { File.Delete(part); }
				}
			}
			return file;
		}

		/// <summary>A piece of the photo as numbers, three to a pixel (blue, green, red).</summary>
		private sealed class Piece
		{
			internal int X, Y, W, H;
			internal float[] C;
			internal float At(int x, int y, int k) => C[3 * (Math.Max(0, Math.Min(H - 1, y - Y)) * W + Math.Max(0, Math.Min(W - 1, x - X))) + k];
		}

		private static Piece Read(Bitmap photo, int x0, int y0, int x1, int y1)
		{
			x0 = Math.Max(0, x0);
			y0 = Math.Max(0, y0);
			x1 = Math.Min(photo.Width, x1);
			y1 = Math.Min(photo.Height, y1);
			Piece p = new Piece { X = x0, Y = y0, W = Math.Max(1, x1 - x0), H = Math.Max(1, y1 - y0) };
			BitmapData d = photo.LockBits(new Rectangle(p.X, p.Y, p.W, p.H), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
			byte[] row = new byte[3 * p.W];
			p.C = new float[3 * p.W * p.H];
			for (int y = 0; y < p.H; y++)
			{
				System.Runtime.InteropServices.Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), row, 0, row.Length);
				for (int i = 0; i < row.Length; i++) p.C[3 * y * p.W + i] = row[i];
			}
			photo.UnlockBits(d);
			return p;
		}

		private const int Cell = 6, Rim = 3;

		private static Bitmap Patched(Bitmap photo, int[] rect, List<Patch> patches)
		{
			int x0 = rect[0], y0 = rect[1], w = rect[2] - x0, h = rect[3] - y0;
			Piece now = Read(photo, x0 - Rim, y0 - Rim, rect[2] + Rim, rect[3] + Rim); // the rect and a rim round it
			bool[] done = new bool[now.W * now.H];
			for (int y = 0; y < now.H; y++) for (int x = 0; x < now.W; x++) done[y * now.W + x] = x + now.X < x0 || y + now.Y < y0 || x + now.X >= rect[2] || y + now.Y >= rect[3];
			bool Done(int x, int y) => x >= now.X && y >= now.Y && x < now.X + now.W && y < now.Y + now.H && done[(y - now.Y) * now.W + x - now.X];
			foreach (Patch p in patches)
			{
				int pw = p.X1 - p.X0, ph = p.Y1 - p.Y0;
				Piece from = Read(photo, (int)Math.Min(p.U0, p.U1) - 1, (int)Math.Min(p.V0, p.V1) - 1, (int)Math.Max(p.U0, p.U1) + 2, (int)Math.Max(p.V0, p.V1) + 2);
				float[] made = new float[3 * pw * ph];
				for (int y = 0; y < ph; y++)
				{
					double v = p.V0 + (y + 0.5) / ph * (p.V1 - p.V0) - 0.5;
					int v0 = (int)Math.Floor(v);
					float fv = (float)(v - v0);
					for (int x = 0; x < pw; x++)
					{
						double u = p.U0 + (x + 0.5) / pw * (p.U1 - p.U0) - 0.5;
						int u0 = (int)Math.Floor(u);
						float fu = (float)(u - u0);
						for (int k = 0; k < 3; k++)
						{
							made[3 * (y * pw + x) + k] = (from.At(u0, v0, k) * (1 - fu) + from.At(u0 + 1, v0, k) * fu) * (1 - fv) + (from.At(u0, v0 + 1, k) * (1 - fu) + from.At(u0 + 1, v0 + 1, k) * fu) * fv;
						}
					}
				}
				Shade(now, Done, p, made, pw, ph);
				for (int y = 0; y < ph; y++)
				{
					for (int x = 0; x < pw; x++)
					{
						int at = (y + p.Y0 - now.Y) * now.W + x + p.X0 - now.X;
						if (done[at]) continue;
						for (int k = 0; k < 3; k++) now.C[3 * at + k] = Math.Max(0f, Math.Min(255f, made[3 * (y * pw + x) + k]));
						done[at] = true;
					}
				}
			}
			Bitmap b = new Bitmap(w, h, PixelFormat.Format24bppRgb);
			BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
			byte[] line = new byte[3 * w];
			for (int y = 0; y < h; y++)
			{
				for (int x = 0; x < w; x++) for (int k = 0; k < 3; k++) line[3 * x + k] = (byte)(now.At(x + x0, y + y0, k) + 0.5f);
				System.Runtime.InteropServices.Marshal.Copy(line, 0, new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), line.Length);
			}
			b.UnlockBits(d);
			return b;
		}

		/// <summary>Shades a patch so that it meets what's round it: how much it differs along its edges, spread evenly over it (as a
		/// stretched skin would lie), in cells of a few pixels. An edge with nothing beside it yet, or a loose one, has no say.</summary>
		private static void Shade(Piece now, Func<int, int, bool> done, Patch p, float[] made, int pw, int ph)
		{
			int gw = (pw + Cell - 1) / Cell, gh = (ph + Cell - 1) / Cell, w = gw + 2, h = gh + 2;
			float[][] skin = { new float[w * h], new float[w * h], new float[w * h] };
			bool[] held = new bool[w * h];
			void Edge(char side, int count, int cells, Func<int, (int X, int Y)> at, int dx, int dy, Func<int, int> cell)
			{
				if (p.Loose.IndexOf(side) >= 0) return;
				float[] differs = new float[3 * count];
				bool[] says = new bool[count];
				for (int i = 0; i < count; i++)
				{
					(int x, int y) = at(i); // the patch's own pixel at the edge; the one outside is a step (dx, dy) on
					says[i] = done(x + dx, y + dy);
					if (!says[i]) continue;
					for (int r = 0; r < Rim; r++)
					{
						int ix = Math.Max(0, Math.Min(pw - 1, x - r * dx - p.X0)), iy = Math.Max(0, Math.Min(ph - 1, y - r * dy - p.Y0));
						int ox = done(x + (r + 1) * dx, y + (r + 1) * dy) ? r + 1 : 1;
						for (int k = 0; k < 3; k++) differs[3 * i + k] += (now.At(x + ox * dx, y + ox * dy, k) - made[3 * (iy * pw + ix) + k]) / Rim;
					}
				}
				const int reach = 9;
				for (int c = 0; c < cells; c++)
				{
					int n = 0;
					float[] sum = new float[3];
					bool any = false;
					for (int i = c * Cell; i < Math.Min(count, (c + 1) * Cell); i++) any |= says[i];
					if (!any) continue;
					for (int i = Math.Max(0, c * Cell - reach); i < Math.Min(count, (c + 1) * Cell + reach); i++)
					{
						if (!says[i]) continue;
						n++;
						for (int k = 0; k < 3; k++) sum[k] += differs[3 * i + k];
					}
					int to = cell(c);
					held[to] = true;
					for (int k = 0; k < 3; k++) skin[k][to] = sum[k] / n;
				}
			}
			Edge('t', pw, gw, i => (p.X0 + i, p.Y0), 0, -1, c => c + 1);
			Edge('b', pw, gw, i => (p.X0 + i, p.Y1 - 1), 0, 1, c => (h - 1) * w + c + 1);
			Edge('l', ph, gh, i => (p.X0, p.Y0 + i), -1, 0, c => (c + 1) * w);
			Edge('r', ph, gh, i => (p.X1 - 1, p.Y0 + i), 1, 0, c => (c + 1) * w + w - 1);
			int holds = held.Count(b => b);
			if (holds == 0) return;
			for (int k = 0; k < 3; k++)
			{
				float[] s = skin[k];
				float mean = 0f;
				for (int i = 0; i < s.Length; i++) if (held[i]) mean += s[i] / holds;
				for (int i = 0; i < s.Length; i++) if (!held[i]) s[i] = mean;
				for (int pass = 0; pass < 400; pass++)
				{
					// edges that have no say follow the cell inside them
					for (int x = 0; x < w; x++) { if (!held[x]) s[x] = s[w + x]; if (!held[(h - 1) * w + x]) s[(h - 1) * w + x] = s[(h - 2) * w + x]; }
					for (int y = 0; y < h; y++) { if (!held[y * w]) s[y * w] = s[y * w + 1]; if (!held[y * w + w - 1]) s[y * w + w - 1] = s[y * w + w - 2]; }
					for (int y = 1; y < h - 1; y++) for (int x = 1; x < w - 1; x++) s[y * w + x] += 1.7f * (0.25f * (s[(y - 1) * w + x] + s[(y + 1) * w + x] + s[y * w + x - 1] + s[y * w + x + 1]) - s[y * w + x]);
				}
				for (int y = 0; y < ph; y++)
				{
					float v = (y + 0.5f) / Cell + 0.5f;
					int j = Math.Min(h - 2, (int)v);
					v -= j;
					for (int x = 0; x < pw; x++)
					{
						float u = (x + 0.5f) / Cell + 0.5f;
						int i = Math.Min(w - 2, (int)u);
						u -= i;
						made[3 * (y * pw + x) + k] += (s[j * w + i] * (1 - u) + s[j * w + i + 1] * u) * (1 - v) + (s[(j + 1) * w + i] * (1 - u) + s[(j + 1) * w + i + 1] * u) * v;
					}
				}
			}
		}
	}
}
