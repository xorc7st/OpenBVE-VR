// OpenBVE VR: a picture that is drawn while the game runs, on the parts of a train that show it (DESIGN §17.54): the New
// Technology Trains' signs and their operator display's pages.
//
// Drawing one takes tens of milliseconds, so another thread does it, one after the other; the game's own only hands it to the
// graphics card, one a frame. The parts' material has a texture of the game's (a small black picture), and that is made to stand for ours.
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using OpenBveApi.Textures;
using OpenTK.Graphics.OpenGL;
using GlPixelFormat = OpenTK.Graphics.OpenGL.PixelFormat;

namespace OpenBve.Graphics
{
	internal sealed class VrLivePicture
	{
		internal readonly string Name;
		internal readonly int Width, Height;
		/// <summary>The game's texture that shows it, for a model's material.</summary>
		internal readonly Texture Texture;
		/// <summary>What's on it: the key it was asked for with; null: nothing yet.</summary>
		internal string Shown { get; private set; }
		/// <summary>What's being drawn, or waits for its frame; null: nothing.</summary>
		internal string Drawing => drawing;
		/// <summary>How bright it is all in all (0 to 255), how long it took to draw and to hand over (ms) and how often it was drawn: the
		/// self-test's.</summary>
		internal double Light, Took, Handed;
		internal int Times;

		private sealed class Drawn
		{
			internal string Key;
			internal int[] Pixels;
			internal double Light, Took;
			internal string Fault;
		}

		/// <summary>OpenGL's number for it (0: not made yet).</summary>
		private int picture;
		/// <summary>What is being drawn, and what has been.</summary>
		private string drawing;
		private volatile Drawn done;
		private static bool faultLogged;

		private static readonly BlockingCollection<Action> work = new BlockingCollection<Action>();
		private static Thread painter;

		internal VrLivePicture(string name, int width, int height)
		{
			Name = name;
			Width = width;
			Height = height;
			string folder = Path.Combine(Path.GetTempPath(), "OpenBveVr"), file = Path.Combine(folder, "live-" + name + ".png");
			Directory.CreateDirectory(folder);
			if (!File.Exists(file))
			{
				using (System.Drawing.Bitmap b = new System.Drawing.Bitmap(4, 4))
				{
					using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(b)) g.Clear(System.Drawing.Color.Black);
					b.Save(file, System.Drawing.Imaging.ImageFormat.Png);
				}
			}
			Program.CurrentHost.RegisterTexture(file, TextureParameters.NoChange, out Texture);
		}

		/// <summary>Has it drawn anew if it should show something else than it does. While one is being drawn nothing is asked: the next
		/// time round it's the newest that counts.</summary>
		internal void Ask(string key, Func<int[]> draw)
		{
			if (drawing != null || key == Shown) return;
			drawing = key;
			if (painter == null)
			{
				painter = new Thread(() => { foreach (Action a in work.GetConsumingEnumerable()) a(); }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "VrLivePicture" };
				painter.Start();
			}
			work.Add(() =>
			{
				Drawn d = new Drawn { Key = key };
				try
				{
					System.Diagnostics.Stopwatch w = System.Diagnostics.Stopwatch.StartNew();
					d.Pixels = draw();
					d.Took = w.Elapsed.TotalMilliseconds;
					long sum = 0;
					int n = 0;
					for (int i = 0; i < d.Pixels.Length; i += 7, n++) sum += (d.Pixels[i] >> 16 & 255) + (d.Pixels[i] >> 8 & 255) + (d.Pixels[i] & 255);
					d.Light = sum / (3.0 * Math.Max(1, n));
				}
				catch (Exception e)
				{
					d.Fault = e.ToString();
				}
				done = d;
			});
		}

		/// <summary>Once a frame: hands one that's ready to the graphics card, if this frame may (true: it did), and keeps it on the
		/// parts.</summary>
		internal bool Keep(bool may)
		{
			Drawn d = may ? done : null;
			bool did = false;
			if (d != null)
			{
				done = null;
				drawing = null;
				Shown = d.Key;
				if (d.Fault != null || d.Pixels.Length != Width * Height)
				{
					if (!faultLogged) Program.FileSystem.AppendToLogFile("VR: the picture " + Name + " (" + d.Key + ") couldn't be drawn: " + (d.Fault ?? "it's the wrong size"));
					faultLogged = true;
				}
				else
				{
					Light = d.Light;
					Took = d.Took;
					Times++;
					long start = System.Diagnostics.Stopwatch.GetTimestamp();
					Upload(d.Pixels);
					Handed = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
					did = true;
				}
			}
			if (picture != 0 && Texture?.OpenGlTextures != null)
			{
				foreach (OpenGlTexture t in Texture.OpenGlTextures)
				{
					t.Name = picture;
					t.Valid = true;
				}
				Texture.LastAccess = Environment.TickCount; // never unloaded as unused
			}
			return did;
		}

		private void Upload(int[] pixels)
		{
			if (picture == 0)
			{
				picture = GL.GenTexture();
				GL.BindTexture(TextureTarget.Texture2D, picture);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat); // (the trains' plates count from -1 to 0)
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
				GL.TexParameter(TextureTarget.Texture2D, (TextureParameterName)0x84FE, 8.0f); // anisotropic filtering
			}
			GL.BindTexture(TextureTarget.Texture2D, picture);
			GL.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
			GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, Width, Height, 0, GlPixelFormat.Bgra, PixelType.UnsignedByte, pixels);
			GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
			GL.BindTexture(TextureTarget.Texture2D, 0);
			Program.Renderer.LastBoundTexture = null;
		}

		/// <summary>The train goes: the picture with it.</summary>
		internal void Drop()
		{
			if (picture == 0) return;
			if (Texture?.OpenGlTextures != null)
			{
				foreach (OpenGlTexture t in Texture.OpenGlTextures) if (t.Name == picture) { t.Name = 0; t.Valid = false; }
			}
			GL.DeleteTexture(picture);
			picture = 0;
			Shown = null;
		}
	}
}
