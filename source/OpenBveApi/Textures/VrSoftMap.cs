// OpenBVE VR: where a picture is really see-through (DESIGN §17.44).
//
// OpenBVE sorts everything whose picture has a half see-through dot anywhere among the see-through parts and draws it twice
// in each eye: first where it's solid, then the rest. A train's pictures nearly all have such a dot (the soft edge round a
// cut-out photograph is enough), so the headset drew ten cars twice over: with your head out of the window that was most of
// the frame. What a part shows of its picture is mostly solid, or a plain cut-out. With this map, made as the picture goes
// to the graphics card, that can be told, and such parts are drawn once, with the solid ones (VisibleObjectLibrary).
using System;
using System.Threading.Tasks;
using OpenBveApi.Math;
using OpenBveApi.Objects;

namespace OpenBveApi.Textures
{
	/// <summary>Where a picture is solid, cut out or half see-through (OpenBVE VR)</summary>
	public class VrSoftMap
	{
		/// <summary>Made and used (in the headset, and by its self-test). /vronce=0 draws everything as OpenBVE does, to compare.</summary>
		public static bool On;

		/// <summary>What a face shows of its picture</summary>
		public enum Shows
		{
			/// <summary>Only solid places</summary>
			Solid,
			/// <summary>Solid and clear places, with no more than a thin soft edge between them</summary>
			CutOut,
			/// <summary>Something half see-through: glass, a shadow, a light's glow</summary>
			Glass
		}

		/// <summary>The most squares each way</summary>
		private const int Most = 128;
		private readonly int width, height;
		/// <summary>Per square: 0 solid all over, 1 no glass in it, else 2 + 253 times the share of it that's glass</summary>
		private readonly byte[] squares;

		/// <summary>Makes the map of a picture</summary>
		/// <param name="rgba">Its dots, four bytes each</param>
		/// <param name="w">Its width</param>
		/// <param name="h">Its height</param>
		public VrSoftMap(byte[] rgba, int w, int h)
		{
			width = System.Math.Min(Most, w);
			height = System.Math.Min(Most, h);
			squares = new byte[width * height];
			// half see-through this far to all four sides as well: glass, not the soft edge of a cut-out
			int reach = System.Math.Max(1, System.Math.Min(4, System.Math.Min(w, h) / 64));
			Parallel.For(0, height, sy =>
			{
				int y0 = (sy * h + height - 1) / height, y1 = ((sy + 1) * h + height - 1) / height;
				for (int sx = 0; sx < width; sx++)
				{
					int x0 = (sx * w + width - 1) / width, x1 = ((sx + 1) * w + width - 1) / width;
					int open = 0, glass = 0;
					for (int y = y0; y < y1; y++)
					{
						int p = (y * w + x0) * 4 + 3;
						for (int x = x0; x < x1; x++, p += 4)
						{
							if (rgba[p] > 247) continue;
							open++;
							if (rgba[p] < 8) continue;
							if (x >= reach && !Soft(rgba[p - 4 * reach]) || x + reach < w && !Soft(rgba[p + 4 * reach])) continue;
							if (y >= reach && !Soft(rgba[p - 4 * reach * w]) || y + reach < h && !Soft(rgba[p + 4 * reach * w])) continue;
							glass++;
						}
					}
					if (open > 0) squares[sy * width + sx] = glass == 0 ? (byte)1 : (byte)(2 + 253 * glass / ((x1 - x0) * (y1 - y0)));
				}
			});
		}

		private static bool Soft(byte alpha) => alpha > 7 && alpha < 248;

		/// <summary>What a face shows, from the places of the picture its corners are at: glass, if that's more than 3 % of what
		/// one of its triangles shows</summary>
		public Shows Of(Mesh mesh, MeshFace face, OpenGlTextureWrapMode? wrap)
		{
			int corners = face.Vertices.Length, size = corners, step = corners;
			switch (face.Flags & FaceFlags.FaceTypeMask)
			{
				case FaceFlags.Triangles: size = step = 3; break;
				case FaceFlags.TriangleStrip: size = 3; step = 1; break;
				case FaceFlags.Quads: size = step = 4; break;
				case FaceFlags.QuadStrip: size = 4; step = 2; break;
			}
			Shows shows = Shows.Solid;
			for (int i = 0; i + size <= corners; i += step)
			{
				double u0 = double.MaxValue, v0 = double.MaxValue, u1 = double.MinValue, v1 = double.MinValue;
				for (int j = i; j < i + size; j++)
				{
					Vector2 at = mesh.Vertices[face.Vertices[j].Index].TextureCoordinates;
					if (at.X < u0) u0 = at.X;
					if (at.X > u1) u1 = at.X;
					if (at.Y < v0) v0 = at.Y;
					if (at.Y > v1) v1 = at.Y;
				}
				Range(u0, u1, width, wrap == OpenGlTextureWrapMode.RepeatRepeat || wrap == OpenGlTextureWrapMode.RepeatClamp, out int x0, out int x1);
				Range(v0, v1, height, wrap == OpenGlTextureWrapMode.RepeatRepeat || wrap == OpenGlTextureWrapMode.ClampRepeat, out int y0, out int y1);
				int glass = 0;
				for (int y = y0; y <= y1; y++)
				{
					for (int x = x0; x <= x1; x++)
					{
						byte s = squares[y * width + x];
						if (s == 0) continue;
						shows = Shows.CutOut;
						if (s > 1) glass += s - 1;
					}
				}
				if (glass > 0.03 * 254 * (x1 - x0 + 1) * (y1 - y0 + 1)) return Shows.Glass;
			}
			return shows;
		}

		/// <summary>The squares a stretch of the picture lies in: all of them, when it goes over the picture's edge</summary>
		private static void Range(double from, double to, int count, bool repeats, out int first, out int last)
		{
			const double little = 1e-4;
			first = 0;
			last = count - 1;
			double whole = System.Math.Floor(from + little);
			if (!(to - whole <= 1.0 + little) || !repeats && whole != 0.0) return; // (also for no number at all)
			first = System.Math.Max(0, System.Math.Min(last, (int)((from - whole) * count)));
			last = System.Math.Max(first, System.Math.Min(last, (int)System.Math.Ceiling((to - whole) * count) - 1));
		}
	}
}
