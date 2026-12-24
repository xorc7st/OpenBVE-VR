// OpenBVE VR (Quest): a few words in front of you when there's no route to ride. It is a pack with nothing in it but a
// board with the text, drawn as a cab part (those stay where the headset's space is).
using Android.Graphics;
using OpenBveVr.Pack;

namespace OpenBveVr.Quest
{
	internal static class MessagePack
	{
		private const int Size = 512;

		internal static RoutePack Make(string title, string text)
		{
			RoutePack pack = new RoutePack { LayerSize = Size, LayersPerArray = 16, RouteName = "(no route)", FogColor = new[] { 0.1f, 0.1f, 0.2f } };
			pack.Layers.Add(Draw(title, text));
			// a board 1.2 m wide, 1.5 m in front of the eye; both sides, whichever way the faces are culled
			List<float> v = new List<float>();
			float[][] corners = { new[] { -0.6f, -0.6f, 0f, 1f }, new[] { -0.6f, 0.6f, 0f, 0f }, new[] { 0.6f, 0.6f, 1f, 0f }, new[] { 0.6f, -0.6f, 1f, 1f } };
			foreach (int[] order in new[] { new[] { 0, 1, 2, 0, 2, 3 }, new[] { 0, 2, 1, 0, 3, 2 } })
			{
				foreach (int c in order)
				{
					float[] p = corners[c];
					// position (z as in OpenBVE: ahead), normal, picture, vertex colour, material, layer/wrap/flags (4: no light on it), emission
					v.AddRange(new[] { p[0], p[1], 1.5f, 0f, 0f, -1f, p[2], p[3], 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 0f, 0f, 0f, 4f, 0f, 0f, 0f, 0f });
				}
			}
			pack.Meshes.Add(new PackMesh
			{
				Vertices = v.ToArray(), RunArray = new[] { 0 }, RunFirst = new[] { 0 }, RunCount = new[] { v.Count / RoutePack.FloatsPerVertex }, RunKind = new[] { 0 },
				CentreZ = 1.5f, Radius = 1f
			});
			pack.Cab.Add(new PackObject { Mesh = 0, Matrix = new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }, Start = double.MinValue, End = double.MaxValue });
			for (int i = 0; i < 2; i++) pack.Track.Add(new PackTrackPoint { TrackPosition = 5.0 * i, Z = 5.0 * i, DirZ = 1, UpY = 1 });
			return pack;
		}

		private static byte[] Draw(string title, string text)
		{
			using Bitmap bitmap = Bitmap.CreateBitmap(Size, Size, Bitmap.Config.Argb8888);
			using Canvas canvas = new Canvas(bitmap);
			canvas.DrawColor(new Color(24, 28, 40));
			using Paint paint = new Paint(PaintFlags.AntiAlias) { TextAlign = Paint.Align.Center, Color = Color.White, TextSize = 44 };
			canvas.DrawText(title, Size / 2f, 90, paint);
			paint.TextSize = 26;
			float y = 170;
			foreach (string line in text.Split('\n'))
			{
				// (a long line, such as a file's name, is made to fit)
				paint.TextSize = Math.Min(26f, 26f * (Size - 40) / Math.Max(1f, paint.MeasureText(line)));
				canvas.DrawText(line, Size / 2f, y, paint);
				paint.TextSize = 26;
				y += 36;
			}
			byte[] pixels = new byte[Size * Size * 4];
			using Java.Nio.ByteBuffer buffer = Java.Nio.ByteBuffer.AllocateDirect(pixels.Length);
			bitmap.CopyPixelsToBuffer(buffer);
			buffer.Rewind();
			buffer.Get(pixels);
			return pixels;
		}
	}
}
