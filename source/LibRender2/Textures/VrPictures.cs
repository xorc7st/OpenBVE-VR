// OpenBVE VR: the pictures on the graphics card, at a quarter of the size and each of them once (DESIGN §17.46).
//
// OpenBVE puts a picture on the card with four bytes for every dot: once for each way it's repeated over a face, and once more
// for each file that has it (the cars of a train have copies of the same ones). The R142 on the Lexington line took 2.7 GB of
// the card like that, and the driver keeps much of it in the PC's own memory too, which is what ran out first.
//
// While the game loads for the headset:
// - a picture that's on the card already, for another file or another way of repeating it, is shown from there (a view of it:
//   the same dots, its own way of repeating them);
// - the others are squeezed 4 to 1 into BC7 blocks, which every card that can run a headset draws from directly. The card does
//   that itself (a compute shader). The driver could too, but it takes 70 times as long, comes out less clean (2.7 dB, on
//   twelve pictures) and makes nearly every solid dot very slightly see-through, which OpenBVE draws in another pass;
// - one that doesn't come out clean (under 34 dB: a few small noisy ones) stays as it was.
// What comes up during the ride goes to the card as before: squeezing a large picture takes as long as a few frames.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using OpenBveApi.Textures;
using OpenTK.Graphics.OpenGL;
using PixelFormat = OpenBveApi.Textures.PixelFormat;

namespace LibRender2.Textures
{
	public static class VrPictures
	{
		/// <summary>False with /vrsqueeze=0: every picture goes to the card as OpenBVE does it.</summary>
		public static bool Wanted = true;

		/// <summary>Why nothing is squeezed, or null.</summary>
		public static string Why = "not asked for";

		/// <summary>True between Start and Rest: pictures are squeezed.</summary>
		public static bool On { get; private set; }

		/// <summary>BC7: 16 bytes for each 4 x 4 dots.</summary>
		public const PixelInternalFormat Bc7 = (PixelInternalFormat)0x8E8C;
		/// <summary>The mean square error of 34 dB: a picture with more than that stays as it was. (Enlarged five times, the
		/// TOD's texts at 29 dB were still hard to tell from the file's.)</summary>
		private const double Clean = 25.9;
		/// <summary>Smaller ones aren't worth it (dots).</summary>
		private const int Least = 64 * 64;

		/// <summary>A picture by its dots: two of them with the same key are the same picture.</summary>
		private struct Key : IEquatable<Key>
		{
			internal ulong A, B;
			internal int Width, Height, Kind;
			public bool Equals(Key k) => A == k.A && B == k.B && Width == k.Width && Height == k.Height && Kind == k.Kind;
			public override bool Equals(object o) => o is Key k && Equals(k);
			public override int GetHashCode() => A.GetHashCode();
		}

		/// <summary>A squeezed picture on the card. Its own name is never drawn with: every use has a view of it.</summary>
		private sealed class Stored
		{
			internal Key Key;
			internal int Name, Levels, Users, Min, Mag;
			internal long Bytes; // as it was
			internal float Anisotropy, Bias;
		}

		private static readonly Dictionary<Key, Stored> byDots = new Dictionary<Key, Stored>();
		private static readonly Dictionary<int, Stored> byView = new Dictionary<int, Stored>();
		private static readonly HashSet<int> names = new HashSet<int>();
		private static readonly HashSet<Key> noisy = new HashSet<Key>();
		private static Key? waiting;

		/// <summary>The picture the card is squeezing: nobody waits for it, it's looked at when the next one comes.</summary>
		private sealed class Job
		{
			internal Key Key;
			internal OpenGlTexture For;
			internal int Name;
			internal OpenGlTextureWrapMode Wrap;
		}
		private static Job job;

		private static int program, tally, room, roomFor, program0, unit0, uLevel, uFrom, uCount, uBase, uOpaque, uEnough;
		private static long mostBytes;
		private static readonly Stopwatch clock = new Stopwatch();

		/// <summary>What was done since Start: squeezed, shared with another file or way of repeating, left as they were; and the
		/// bytes it would have taken, and takes.</summary>
		public static int Squeezed, Shared, LeftAlone;
		public static long BytesBefore, BytesNow;
		/// <summary>Seconds it took; and the least clean one that was squeezed (dB).</summary>
		public static double Seconds => clock.Elapsed.TotalSeconds;
		public static double LeastClean = 99;

		/// <summary>Is it a squeezed picture's own name (not a picture anything is drawn with)?</summary>
		public static bool IsStore(int name)
		{
			Finish();
			return names.Contains(name);
		}

		/// <summary>Something that is the same for two pictures with the same dots.</summary>
		public static int Dots(int name)
		{
			if (job != null && job.Name == name) { OpenGlTexture g = job.For; Finish(); name = g.Name; }
			return byView.TryGetValue(name, out Stored s) ? s.Name : name;
		}

		public static string Summary()
		{
			Finish();
			return string.Format(CultureInfo.InvariantCulture, "{0} pictures squeezed, {1} shared with another ({2:0} MB instead of {3:0}), {4} left as they are; the least clean {5:0.0} dB; {6:0.0} s",
				Squeezed, Shared, BytesNow / 1048576.0, BytesBefore / 1048576.0, LeftAlone, LeastClean, Seconds);
		}

		/// <summary>Makes ready, and tries it out on a small picture: whatever this card or its driver makes of it, the player
		/// must not see it.</summary>
		/// <returns>Why it stays off, or null.</returns>
		public static string Start()
		{
			return Why = TryStart();
		}

		private static string TryStart()
		{
			Rest();
			Squeezed = Shared = LeftAlone = 0;
			BytesBefore = BytesNow = 0;
			LeastClean = 99;
			clock.Reset();
			noisy.Clear();
			if (!Wanted) return "it is switched off";
			try
			{
				GL.GetInteger(GetPName.MajorVersion, out int major);
				GL.GetInteger(GetPName.MinorVersion, out int minor);
				if (major * 10 + minor < 43) return "it takes OpenGL 4.3, and this is " + major + "." + minor;
				while (GL.GetError() != ErrorCode.NoError) { }
				int shader = GL.CreateShader(ShaderType.ComputeShader);
				GL.ShaderSource(shader, Source);
				GL.CompileShader(shader);
				GL.GetShader(shader, ShaderParameter.CompileStatus, out int fine);
				if (fine == 0)
				{
					string log = GL.GetShaderInfoLog(shader);
					GL.DeleteShader(shader);
					return "its program doesn't compile: " + log;
				}
				program = GL.CreateProgram();
				GL.AttachShader(program, shader);
				GL.LinkProgram(program);
				GL.DeleteShader(shader);
				GL.GetProgram(program, GetProgramParameterName.LinkStatus, out fine);
				if (fine == 0)
				{
					string log = GL.GetProgramInfoLog(program);
					Rest();
					return "its program doesn't link: " + log;
				}
				uLevel = GL.GetUniformLocation(program, "uLevel");
				uFrom = GL.GetUniformLocation(program, "uFrom");
				uCount = GL.GetUniformLocation(program, "uCount");
				uBase = GL.GetUniformLocation(program, "uBase");
				uOpaque = GL.GetUniformLocation(program, "uOpaque");
				uEnough = GL.GetUniformLocation(program, "uEnough");
				tally = GL.GenBuffer();
				room = GL.GenBuffer();
				GL.GetInteger64((GetPName)All.MaxShaderStorageBlockSize, out mostBytes);
				string wrong = TryOut();
				if (wrong != null)
				{
					Rest();
					return wrong;
				}
			}
			catch (Exception e)
			{
				Rest();
				return e.Message;
			}
			LeastClean = 99;
			On = true;
			return null;
		}

		/// <summary>The loading is done: the room it worked in goes back. What is squeezed or shared stays so.</summary>
		public static void Rest()
		{
			if (On) Finish();
			On = false;
			waiting = null;
			job = null;
			if (program != 0) GL.DeleteProgram(program);
			if (tally != 0) GL.DeleteBuffer(tally);
			if (room != 0) GL.DeleteBuffer(room);
			program = tally = room = roomFor = 0;
		}

		// --- the texture manager's questions ---

		/// <summary>Is this picture on the card already, for another way of repeating it? Then it's shown from there.</summary>
		internal static bool Another(Texture handle, OpenGlTextureWrapMode wrap)
		{
			if (byView.Count == 0) return false;
			Finish();
			for (int k = 0; k < 4; k++)
			{
				OpenGlTexture g = handle.OpenGlTextures[k];
				if (k == (int)wrap || !g.Valid || !byView.TryGetValue(g.Name, out Stored s)) continue;
				int name = Show(s, wrap);
				if (name == 0) return false;
				handle.OpenGlTextures[(int)wrap].Name = name;
				handle.OpenGlTextures[(int)wrap].Valid = true;
				Shared++;
				BytesBefore += s.Bytes;
				return true;
			}
			return false;
		}

		/// <summary>Is a picture with the same dots on the card already? Then this one is shown from there.</summary>
		internal static bool Same(Texture handle, Texture texture, byte[] bytes, OpenGlTextureWrapMode wrap)
		{
			waiting = null;
			if (!On) return false;
			clock.Start();
			try
			{
				bool solid = handle.Transparency == TextureTransparencyType.Opaque;
				bool worth = !texture.MultipleFrames && handle.Origin is PathOrigin && texture.Width * texture.Height >= Least && Math.Min(texture.Width, texture.Height) >= 8 &&
				             !(solid && (texture.PixelFormat == PixelFormat.Grayscale || texture.PixelFormat == PixelFormat.GrayscaleAlpha)); // (a byte a dot already)
				Key key = new Key { Width = texture.Width, Height = texture.Height, Kind = (int)texture.PixelFormat * 2 + (solid ? 1 : 0) };
				if (worth)
				{
					Hash(bytes, ref key);
					if (texture.PixelFormat == PixelFormat.Paletted && texture.Palette32 != null)
					{
						foreach (OpenBveApi.Colors.Color32 c in texture.Palette32) key.B = (key.B ^ ((ulong)c.R | (ulong)c.G << 8 | (ulong)c.B << 16 | (ulong)c.A << 24)) * 0x9E3779B185EBCA87UL;
					}
				}
				Finish();
				if (!worth) return false;
				int name = byDots.TryGetValue(key, out Stored s) ? Show(s, wrap) : 0;
				if (name != 0)
				{
					GL.DeleteTexture(handle.OpenGlTextures[(int)wrap].Name); // (made for it just now, and still empty)
					handle.OpenGlTextures[(int)wrap].Name = name;
					Shared++;
					BytesBefore += s.Bytes;
					return true;
				}
				if (!noisy.Contains(key))
				{
					waiting = key;
					Remember();
				}
				return false;
			}
			finally
			{
				clock.Stop();
			}
		}

		/// <summary>A picture has just gone to the card as it is: the card starts to squeeze it, and meanwhile the next one is read.</summary>
		internal static void Squeeze(Texture handle, OpenGlTextureWrapMode wrap)
		{
			if (waiting == null) return;
			clock.Start();
			Key key = waiting.Value;
			waiting = null;
			OpenGlTexture g = handle.OpenGlTextures[(int)wrap];
			if (Begin(g.Name, key.Width, key.Height, Levels(key.Width, key.Height), (key.Kind & 1) != 0)) job = new Job { Key = key, For = g, Name = g.Name, Wrap = wrap };
			clock.Stop();
		}

		/// <summary>The picture the card was given last is done: from now on it's shown squeezed, or it stays as it was.</summary>
		private static void Finish()
		{
			if (job == null) return;
			Job j = job;
			job = null;
			if (!j.For.Valid || j.For.Name != j.Name) return; // (let go meanwhile)
			bool running = clock.IsRunning;
			clock.Start();
			int bound = GL.GetInteger(GetPName.TextureBinding2D), name = 0;
			Stored s = Off() <= Clean ? Make(j.Key.Width, j.Key.Height) : null;
			if (s != null)
			{
				s.Key = j.Key;
				s.Bytes = j.Key.Width * (long)j.Key.Height * 16 / 3;
				GL.BindTexture(TextureTarget.Texture2D, j.Name);
				GL.GetTexParameter(TextureTarget.Texture2D, GetTextureParameter.TextureMinFilter, out s.Min);
				GL.GetTexParameter(TextureTarget.Texture2D, GetTextureParameter.TextureMagFilter, out s.Mag);
				GL.GetTexParameter(TextureTarget.Texture2D, (GetTextureParameter)ExtTextureFilterAnisotropic.TextureMaxAnisotropyExt, out s.Anisotropy);
				GL.GetTexParameter(TextureTarget.Texture2D, (GetTextureParameter)All.TextureLodBias, out s.Bias);
				name = Show(s, j.Wrap);
				if (name == 0) GL.DeleteTexture(s.Name);
			}
			if (name != 0)
			{
				GL.DeleteTexture(j.Name);
				j.For.Name = name;
				byDots.Add(j.Key, s);
				names.Add(s.Name);
				Squeezed++;
				BytesBefore += s.Bytes;
				BytesNow += s.Bytes / 4;
			}
			else
			{
				noisy.Add(j.Key);
				LeftAlone++;
			}
			GL.BindTexture(TextureTarget.Texture2D, bound == j.Name ? j.For.Name : bound);
			if (!running) clock.Stop();
		}

		/// <summary>A picture is let go: when it was the last to show a squeezed one, that goes too.</summary>
		internal static void Forget(int name)
		{
			if (!byView.TryGetValue(name, out Stored s)) return;
			byView.Remove(name);
			if (--s.Users > 0) return;
			byDots.Remove(s.Key);
			names.Remove(s.Name);
			GL.DeleteTexture(s.Name);
		}

		/// <summary>A new name for a squeezed picture, with its own way of repeating it, bound; or 0.</summary>
		private static int Show(Stored s, OpenGlTextureWrapMode wrap)
		{
			while (GL.GetError() != ErrorCode.NoError) { }
			int name = GL.GenTexture();
			GL.TextureView(name, TextureTarget.Texture2D, s.Name, Bc7, 0, s.Levels, 0, 1);
			GL.BindTexture(TextureTarget.Texture2D, name);
			GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, s.Min);
			GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, s.Mag);
			GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)((wrap & OpenGlTextureWrapMode.RepeatClamp) != 0 ? TextureWrapMode.Repeat : TextureWrapMode.ClampToEdge));
			GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)((wrap & OpenGlTextureWrapMode.ClampRepeat) != 0 ? TextureWrapMode.Repeat : TextureWrapMode.ClampToEdge));
			if (s.Anisotropy > 1) GL.TexParameter(TextureTarget.Texture2D, (TextureParameterName)ExtTextureFilterAnisotropic.TextureMaxAnisotropyExt, s.Anisotropy);
			if (s.Bias != 0) GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureLodBias, s.Bias);
			if (GL.GetError() != ErrorCode.NoError)
			{
				GL.BindTexture(TextureTarget.Texture2D, 0);
				GL.DeleteTexture(name);
				return 0;
			}
			byView[name] = s;
			s.Users++;
			return name;
		}

		// --- the squeezing ---

		private static int Levels(int w, int h)
		{
			int levels = 1;
			while (Math.Max(w, h) >> levels > 0) levels++;
			return levels;
		}

		private static int Blocks(int w, int h, int level) => (Math.Max(1, w >> level) + 3) / 4 * ((Math.Max(1, h >> level) + 3) / 4);

		/// <summary>What Begin has to leave as it was. (Asked for before a picture goes to the card: after that the answer waits
		/// until it's there.)</summary>
		private static void Remember()
		{
			GL.GetInteger(GetPName.CurrentProgram, out program0);
			GL.GetInteger(GetPName.ActiveTexture, out unit0);
		}

		/// <summary>Gives the card a picture to squeeze, with all its smaller copies, into the room. Nothing waits for it here.</summary>
		private static bool Begin(int source, int w, int h, int levels, bool solid)
		{
			int total = 0;
			for (int l = 0; l < levels; l++) total += Blocks(w, h, l);
			if (total * 16L > mostBytes) return false;
			GL.ActiveTexture(TextureUnit.Texture0);
			GL.BindTexture(TextureTarget.Texture2D, source);
			GL.UseProgram(program);
			GL.Uniform1(uOpaque, solid ? 1 : 0);
			GL.Uniform1(uEnough, 200.0f);
			GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, room);
			if (total > roomFor)
			{
				GL.BufferData(BufferTarget.ShaderStorageBuffer, new IntPtr(total * 16L), IntPtr.Zero, BufferUsageHint.StreamCopy);
				roomFor = total;
			}
			GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 0, tally);
			GL.BufferData(BufferTarget.ShaderStorageBuffer, 16, new uint[4], BufferUsageHint.DynamicRead);
			GL.MemoryBarrier(MemoryBarrierFlags.ShaderStorageBarrierBit | MemoryBarrierFlags.PixelBufferBarrierBit); // (the last one is out of the room)
			for (int l = 0, at = 0; l < levels; at += Blocks(w, h, l), l++)
			{
				int bw = (Math.Max(1, w >> l) + 3) / 4, bh = (Math.Max(1, h >> l) + 3) / 4;
				GL.Uniform1(uLevel, l);
				GL.Uniform2(uCount, bw, bh);
				GL.Uniform1(uBase, at);
				// (in pieces a slow card has done well before Windows thinks it hangs)
				for (int y = 0; y < bh; y += 256)
				for (int x = 0; x < bw; x += 256)
				{
					GL.Uniform2(uFrom, x, y);
					GL.DispatchCompute((Math.Min(256, bw - x) + 7) / 8, (Math.Min(256, bh - y) + 7) / 8, 1);
				}
			}
			GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 0, 0);
			GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, 0);
			GL.UseProgram(program0);
			GL.ActiveTexture((TextureUnit)unit0);
			return true;
		}

		/// <summary>How far off the picture in the room is: the mean square error over the dots that show. Waits for the card.</summary>
		private static double Off()
		{
			uint[] sum = new uint[4];
			GL.MemoryBarrier(MemoryBarrierFlags.BufferUpdateBarrierBit);
			GL.BindBuffer(BufferTarget.ShaderStorageBuffer, tally);
			GL.GetBufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, 16, sum);
			GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
			if (sum[2] == 0) return double.MaxValue; // (it saw no dots: it didn't run)
			double off = (sum[0] + sum[1] * 4294967296.0) / (3.0 * sum[2]);
			if (off <= Clean) LeastClean = Math.Min(LeastClean, off <= 0 ? 99 : 10.0 * Math.Log10(65025.0 / off));
			return off;
		}

		/// <summary>A picture on the card from what is in the room; null when the card has no room for one or the other.</summary>
		private static Stored Make(int w, int h)
		{
			while (GL.GetError() != ErrorCode.NoError) { }
			Stored s = new Stored { Name = GL.GenTexture(), Levels = Levels(w, h) };
			GL.MemoryBarrier(MemoryBarrierFlags.PixelBufferBarrierBit);
			GL.BindTexture(TextureTarget.Texture2D, s.Name);
			GL.TexStorage2D(TextureTarget2d.Texture2D, s.Levels, (SizedInternalFormat)Bc7, w, h);
			GL.BindBuffer(BufferTarget.PixelUnpackBuffer, room);
			for (int l = 0, at = 0; l < s.Levels; at += Blocks(w, h, l), l++)
			{
				GL.CompressedTexSubImage2D(TextureTarget.Texture2D, l, 0, 0, Math.Max(1, w >> l), Math.Max(1, h >> l), (OpenTK.Graphics.OpenGL.PixelFormat)Bc7, Blocks(w, h, l) * 16, new IntPtr(at * 16L));
			}
			GL.BindBuffer(BufferTarget.PixelUnpackBuffer, 0);
			if (GL.GetError() == ErrorCode.NoError && !NoRoom) return s;
			GL.DeleteTexture(s.Name);
			roomFor = 0; // (the room itself may be what's missing: made again for the next one)
			return null;
		}

		/// <summary>For the self-test: as if the card had no room left.</summary>
		public static bool NoRoom;

		/// <summary>For Faster drawing (VrTexArray): a picture on the card with all its smaller copies, into one layer of a stack
		/// of squeezed ones, clean or not.</summary>
		public static bool Layer(int source, int size, int levels, int stack, int layer)
		{
			Finish();
			if (layer == 0) Remember();
			if (!On || !Begin(source, size, size, levels, false)) return false;
			GL.MemoryBarrier(MemoryBarrierFlags.PixelBufferBarrierBit);
			GL.BindTexture(TextureTarget.Texture2DArray, stack);
			GL.BindBuffer(BufferTarget.PixelUnpackBuffer, room);
			for (int l = 0, at = 0; l < levels; at += Blocks(size, size, l), l++)
			{
				int n = Math.Max(1, size >> l);
				GL.CompressedTexSubImage3D(TextureTarget.Texture2DArray, l, 0, 0, layer, n, n, 1, (OpenTK.Graphics.OpenGL.PixelFormat)Bc7, Blocks(size, size, l) * 16, new IntPtr(at * 16L));
			}
			GL.BindBuffer(BufferTarget.PixelUnpackBuffer, 0);
			return true;
		}

		/// <summary>Writing, a slope of colours, a cut-out and a pane of glass, squeezed and read back.</summary>
		/// <returns>What is wrong with it, or null.</returns>
		private static string TryOut()
		{
			const int n = 64;
			byte[] d = new byte[n * n * 4];
			for (int y = 0; y < n; y++)
			for (int x = 0; x < n; x++)
			{
				int i = (y * n + x) * 4;
				bool ink = (x / 3 + y / 5) % 3 == 0;
				if (y < 32 && x < 32) { d[i] = (byte)(ink ? y < 16 ? 200 : 0 : 255); d[i + 1] = d[i + 2] = (byte)(ink ? 0 : 255); d[i + 3] = 255; }
				else if (y < 32) { d[i] = (byte)(x * 4); d[i + 1] = (byte)(y * 8); d[i + 2] = (byte)(255 - x * 3); d[i + 3] = 255; }
				else if (x < 32) { d[i] = 40; d[i + 1] = 90; d[i + 2] = 60; d[i + 3] = (byte)((x + y) % 11 < 5 ? 255 : 0); }
				else { d[i] = d[i + 1] = d[i + 2] = 180; d[i + 3] = (byte)((x - 32) * 8); }
			}
			int bound = GL.GetInteger(GetPName.TextureBinding2D), t = GL.GenTexture();
			Stored s = null;
			try
			{
				GL.BindTexture(TextureTarget.Texture2D, t);
				GL.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
				GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, n, n, 0, OpenTK.Graphics.OpenGL.PixelFormat.Rgba, PixelType.UnsignedByte, d);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
				GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
				Remember();
				if (!Begin(t, n, n, Levels(n, n), false) || Off() > Clean) return "the graphics card made nothing of a test picture";
				s = Make(n, n);
				if (s == null) return "the graphics card has no room for a test picture";
				for (int level = 0; level < 4; level += 3)
				{
					int m = n >> level;
					byte[] a = new byte[m * m * 4], b = new byte[m * m * 4];
					GL.PixelStore(PixelStoreParameter.PackAlignment, 1);
					GL.BindTexture(TextureTarget.Texture2D, t);
					GL.GetTexImage(TextureTarget.Texture2D, level, OpenTK.Graphics.OpenGL.PixelFormat.Rgba, PixelType.UnsignedByte, a);
					GL.BindTexture(TextureTarget.Texture2D, s.Name);
					GL.GetTexImage(TextureTarget.Texture2D, level, OpenTK.Graphics.OpenGL.PixelFormat.Rgba, PixelType.UnsignedByte, b);
					double off = 0;
					int solidLost = 0;
					for (int i = 0; i < a.Length; i += 4)
					{
						for (int k = 0; k < 4; k++) off += Math.Abs(a[i + k] - b[i + k]);
						if (level == 0 && a[i + 3] == 255 && b[i + 3] != 255) solidLost++;
					}
					off /= a.Length;
					if (off > (level == 0 ? 2.0 : 8.0) || solidLost > 0)
					{
						return string.Format(CultureInfo.InvariantCulture, "the graphics card made something else of a test picture (level {0}: {1:0.0} off, {2} solid dots see-through)", level, off, solidLost);
					}
				}
				return GL.GetError() == ErrorCode.NoError ? null : "the graphics card reported an error with a test picture";
			}
			finally
			{
				if (s != null) GL.DeleteTexture(s.Name);
				GL.DeleteTexture(t);
				GL.BindTexture(TextureTarget.Texture2D, bound);
			}
		}

		/// <summary>128 bits from all the bytes of a picture (after xxHash, by Yann Collet): the same for the same picture.</summary>
		private static unsafe void Hash(byte[] d, ref Key key)
		{
			const ulong p1 = 0x9E3779B185EBCA87UL, p2 = 0xC2B2AE3D27D4EB4FUL, p3 = 0x165667B19E3779F9UL;
			ulong a = unchecked(p1 + p2), b = p2, c = 0, e = p3 ^ (ulong)d.Length;
			fixed (byte* start = d)
			{
				ulong* q = (ulong*)start, end = q + d.Length / 32 * 4;
				for (; q < end; q += 4)
				{
					a += q[0] * p2; a = (a << 31 | a >> 33) * p1;
					b += q[1] * p2; b = (b << 31 | b >> 33) * p1;
					c += q[2] * p2; c = (c << 31 | c >> 33) * p1;
					e += q[3] * p2; e = (e << 31 | e >> 33) * p1;
				}
				for (byte* r = (byte*)end; r < start + d.Length; r++) a = (a ^ *r) * p3;
			}
			key.A = Mix(a ^ (b << 7 | b >> 57)) + Mix(c ^ (e << 12 | e >> 52));
			key.B = Mix(a + p3) ^ Mix(b + p1) * 3 ^ Mix(c + p2) * 5 ^ Mix(e) * 7;
		}

		private static ulong Mix(ulong h)
		{
			h ^= h >> 33; h *= 0xC2B2AE3D27D4EB4FUL;
			h ^= h >> 29; h *= 0x165667B19E3779F9UL;
			return h ^ h >> 32;
		}

		/// <summary>4 x 4 dots of the picture as one BC7 block (128 bits), for each block: the ways of storing it that suit it are
		/// tried, and the one that's least off is kept.</summary>
		private const string Source = @"#version 430 core
layout(local_size_x = 8, local_size_y = 8) in;
layout(binding = 0) uniform sampler2D uPicture;
layout(std430, binding = 0) buffer uTally { uint tErrLo, tErrHi, tSeen; };
layout(std430, binding = 1) writeonly buffer uOut { uvec4 blocks[]; };
uniform int uLevel;
uniform ivec2 uFrom;   // the first block of this piece
uniform ivec2 uCount;  // blocks of this level
uniform int uBase;     // where this level starts in the buffer
uniform bool uOpaque;
uniform float uEnough; // an error (sum of squares over the block) that needs no second look

// which of its 16 dots belong to the second part, for the 64 ways to split a block in two; and that part's anchor dot
const uint SPLIT[64] = uint[64](
	0xCCCCu, 0x8888u, 0xEEEEu, 0xECC8u, 0xC880u, 0xFEECu, 0xFEC8u, 0xEC80u, 0xC800u, 0xFFECu, 0xFE80u, 0xE800u, 0xFFE8u, 0xFF00u, 0xFFF0u, 0xF000u,
	0xF710u, 0x008Eu, 0x7100u, 0x08CEu, 0x008Cu, 0x7310u, 0x3100u, 0x8CCEu, 0x088Cu, 0x3110u, 0x6666u, 0x366Cu, 0x17E8u, 0x0FF0u, 0x718Eu, 0x399Cu,
	0xAAAAu, 0xF0F0u, 0x5A5Au, 0x33CCu, 0x3C3Cu, 0x55AAu, 0x9696u, 0xA55Au, 0x73CEu, 0x13C8u, 0x324Cu, 0x3BDCu, 0x6996u, 0xC33Cu, 0x9966u, 0x0660u,
	0x0272u, 0x04E4u, 0x4E40u, 0x2720u, 0xC936u, 0x936Cu, 0x39C6u, 0x639Cu, 0x9336u, 0x9CC6u, 0x817Eu, 0xE718u, 0xCCF0u, 0x0FCCu, 0x7744u, 0xEE22u);
const int ANCHOR[64] = int[64](
	15,15,15,15,15,15,15,15, 15,15,15,15,15,15,15,15, 15, 2, 8, 2, 2, 8, 8,15,  2, 8, 2, 2, 8, 8, 2, 2,
	15,15, 6, 8, 2, 8,15,15,  2, 8, 2, 2, 2,15,15, 6,  6, 2, 6, 8,15,15, 2, 2, 15,15,15,15,15, 2, 2,15);

// Everything goes four dots at a time, without tables that are looked up in a loop: those end up in the card's slow memory, and
// it took ten times as long.
mat4 R, G, B, A; // the dots, 0 to 255: 4 rows of 4
mat4 IC, IA;     // how much the error of each one's colour counts, and of its see-through part

mat4 dots(uint mask)
{
	uvec4 n = uvec4(0u, 1u, 2u, 3u); uvec4 m = uvec4(mask);
	return mat4(vec4(m >> n & 1u), vec4(m >> n + 4u & 1u), vec4(m >> n + 8u & 1u), vec4(m >> n + 12u & 1u));
}
float sum(mat4 a, mat4 b) { return dot(a[0], b[0]) + dot(a[1], b[1]) + dot(a[2], b[2]) + dot(a[3], b[3]); }
float least(mat4 a) { vec4 v = min(min(a[0], a[1]), min(a[2], a[3])); return min(min(v.x, v.y), min(v.z, v.w)); }

// n stored bits (with the shared lowest bit p, if there is one) and what the card makes of them
vec4 quant(vec4 c, float bits, float p)
{
	if (p < 0.0) { float top = exp2(bits) - 1.0; return clamp(floor(c * (top / 255.0) + 0.5), 0.0, top); }
	float all = exp2(bits + 1.0) - 1.0;
	return clamp(floor((c * (all / 255.0) - p) * 0.5 + 0.5), 0.0, exp2(bits) - 1.0);
}
vec4 widen(vec4 q, float bits, float p)
{
	float n = p < 0.0 ? bits : bits + 1.0;
	vec4 v = (p < 0.0 ? q : q * 2.0 + p) * exp2(8.0 - n);
	return v + floor(v * exp2(-n));
}
float sq(vec4 a) { return dot(a, a); }

struct Part { vec4 a, b; float pa, pb; uvec2 idx; float err, show; }; // (show: what is off of the dots that show, each counted the same)

// the nearest step on the line from a to b for four dots, and on the way the sums for better ends (least squares)
struct Sums { float err, show, aa, ab, bb; vec4 sa, sb; };
uint four(vec4 r, vec4 g, vec4 b, vec4 al, vec4 ic, vec4 ia, vec4 m, vec4 a0, vec4 b0, vec4 d, vec4 use, float last, inout Sums s)
{
	vec4 step = floor(clamp((r - a0.r) * d.r + (g - a0.g) * d.g + (b - a0.b) * d.b + (al - a0.a) * d.a, 0.0, 1.0) * last + 0.5) * m;
	vec4 w = floor(step * (64.0 / last) + 0.5), x = 64.0 - w;
	vec4 er = floor((a0.r * x + b0.r * w + 32.0) / 64.0) - r, eg = floor((a0.g * x + b0.g * w + 32.0) / 64.0) - g;
	vec4 eb = floor((a0.b * x + b0.b * w + 32.0) / 64.0) - b, ea = floor((a0.a * x + b0.a * w + 32.0) / 64.0) - al;
	vec4 colour = (er * er * use.r + eg * eg * use.g + eb * eb * use.b) * m, clear = ea * ea * use.a * m;
	s.err += dot(colour, ic) + dot(clear, ia); s.show += dot(colour, floor(ic)) + dot(clear, vec4(1.0));
	vec4 v = w / 64.0, u = 1.0 - v, um = u * m, vm = v * m;
	s.aa += dot(u, um); s.ab += dot(u, vm); s.bb += dot(v, vm);
	s.sa += vec4(dot(r, um), dot(g, um), dot(b, um), dot(al, um));
	s.sb += vec4(dot(r, vm), dot(g, vm), dot(b, vm), dot(al, vm));
	uvec4 i = uvec4(step);
	return i.x | i.y << 4 | i.z << 8 | i.w << 12;
}

// The dots in 'mask' as steps on the line between two colours: the ends, the steps, and what is off
Part fit(uint mask, vec4 use, float bits, int pmode, float last, int rounds)
{
	// the line through them: from the middle, along the greatest spread
	mat4 m = dots(mask);
	vec4 mean = vec4(sum(R, m), sum(G, m), sum(B, m), sum(A, m)) / float(bitCount(mask));
	mat4 r = matrixCompMult(R - mean.r, m) * use.r, g = matrixCompMult(G - mean.g, m) * use.g, b = matrixCompMult(B - mean.b, m) * use.b, al = matrixCompMult(A - mean.a, m) * use.a;
	float rg = sum(r, g), rb = sum(r, b), ra = sum(r, al), gb = sum(g, b), ga = sum(g, al), ba = sum(b, al);
	vec4 dg = vec4(sum(r, r), sum(g, g), sum(b, b), sum(al, al));
	vec4 c0 = vec4(dg.x, rg, rb, ra), c1 = vec4(rg, dg.y, gb, ga), c2 = vec4(rb, gb, dg.z, ba), c3 = vec4(ra, ga, ba, dg.w);
	float most = max(max(dg.x, dg.y), max(dg.z, dg.w));
	vec4 ax = dg.x == most ? c0 : dg.y == most ? c1 : dg.z == most ? c2 : c3;
	for (int k = 0; k < 4; k++) { ax = vec4(dot(c0, ax), dot(c1, ax), dot(c2, ax), dot(c3, ax)); ax /= max(max(max(abs(ax.x), abs(ax.y)), max(abs(ax.z), abs(ax.w))), 1e-9); }
	ax /= max(length(ax), 1e-9);
	mat4 t = r * ax.r + g * ax.g + b * ax.b + al * ax.a;
	vec4 e0 = clamp(mean + ax * min(least(t), 0.0), 0.0, 255.0), e1 = clamp(mean - ax * min(least(-t), 0.0), 0.0, 255.0);

	Part best; best.err = best.show = 1e30; best.a = best.b = vec4(0.0); best.pa = best.pb = -1.0; best.idx = uvec2(0u);
	for (int n = 0; n < rounds; n++)
	{
		// the ends as they can be stored
		float pa = -1.0, pb = -1.0;
		if (pmode > 0)
		{
			vec4 ua = use * vec4(1.0, 1.0, 1.0, abs(e0.a - 127.5) > 127.0 ? 8.0 : 1.0), ub = use * vec4(1.0, 1.0, 1.0, abs(e1.a - 127.5) > 127.0 ? 8.0 : 1.0);
			float a0 = sq((widen(quant(e0, bits, 0.0), bits, 0.0) - e0) * ua), a1 = sq((widen(quant(e0, bits, 1.0), bits, 1.0) - e0) * ua);
			float b0 = sq((widen(quant(e1, bits, 0.0), bits, 0.0) - e1) * ub), b1 = sq((widen(quant(e1, bits, 1.0), bits, 1.0) - e1) * ub);
			pa = pmode == 3 || (pmode == 1 ? a1 + b1 < a0 + b0 : a1 < a0) ? 1.0 : 0.0; // (3, solid: the see-through part has to come out as 255)
			pb = pmode == 3 || (pmode == 1 ? a1 + b1 < a0 + b0 : b1 < b0) ? 1.0 : 0.0;
		}
		vec4 qa = quant(e0, bits, pa), qb = quant(e1, bits, pb), v0 = widen(qa, bits, pa), v1 = widen(qb, bits, pb);
		vec4 d = (v1 - v0) * use; d /= max(dot(d, d), 1e-6);
		Sums s = Sums(0.0, 0.0, 0.0, 0.0, 0.0, vec4(0.0), vec4(0.0));
		uint i0 = four(R[0], G[0], B[0], A[0], IC[0], IA[0], m[0], v0, v1, d, use, last, s);
		uint i1 = four(R[1], G[1], B[1], A[1], IC[1], IA[1], m[1], v0, v1, d, use, last, s);
		uint i2 = four(R[2], G[2], B[2], A[2], IC[2], IA[2], m[2], v0, v1, d, use, last, s);
		uint i3 = four(R[3], G[3], B[3], A[3], IC[3], IA[3], m[3], v0, v1, d, use, last, s);
		if (s.err < best.err) { best.err = s.err; best.show = s.show; best.a = qa; best.b = qb; best.pa = pa; best.pb = pb; best.idx = uvec2(i0 | i1 << 16, i2 | i3 << 16); }
		float det = s.aa * s.bb - s.ab * s.ab;
		if (det < 1e-4 || best.err == 0.0) break;
		e0 = clamp((s.sa * s.bb - s.sb * s.ab) / det, 0.0, 255.0);
		e1 = clamp((s.sb * s.aa - s.sa * s.ab) / det, 0.0, 255.0);
	}
	return best;
}

// what is off when a part's dots all go to the line that suits them best (d, o, p: the sums of their products; m: their sum)
float beside(vec4 d, vec4 o, vec2 p, vec4 m, float n)
{
	vec4 k = m / n; d -= m * k; o -= vec4(m.xxx * k.yzw, m.y * k.z); p -= m.yz * k.w;
	vec4 q0 = vec4(d.x, o.x, o.y, o.z), q1 = vec4(o.x, d.y, o.w, p.x), q2 = vec4(o.y, o.w, d.z, p.y), q3 = vec4(o.z, p.x, p.y, d.w);
	float g = max(max(d.x, d.y), max(d.z, d.w));
	vec4 v = d.x == g ? q0 : d.y == g ? q1 : d.z == g ? q2 : q3;
	v = vec4(dot(q0, v), dot(q1, v), dot(q2, v), dot(q3, v)); v /= max(length(v), 1e-9);
	v = vec4(dot(q0, v), dot(q1, v), dot(q2, v), dot(q3, v));
	return max(0.0, d.x + d.y + d.z + d.w - length(v));
}

uvec4 block; int at;
void put(uint v, int n)
{
	int w = at >> 5, s = at & 31;
	block[w] |= v << s;
	if (s + n > 32) block[w + 1] |= v >> (32 - s);
	at += n;
}
void ends(Part a, Part b, int c, int n, bool two)
{
	put(uint(a.a[c]), n); put(uint(a.b[c]), n);
	if (two) { put(uint(b.a[c]), n); put(uint(b.b[c]), n); }
}
// a part's anchor dot has to be on the first half of its line (its top bit isn't stored)
Part turn(Part p, uint mask, int anchor, uint last)
{
	if ((p.idx[anchor >> 3] >> ((anchor & 7) * 4) & 15u) <= last >> 1) return p;
	Part t = p; t.a = p.b; t.b = p.a; t.pa = p.pb; t.pb = p.pa; t.idx = uvec2(0u);
	uvec2 n = uvec2(mask, mask >> 8) & 0xFFu; // (each dot's bit to all four of its step's)
	n = (n | n << 12) & 0x000F000Fu; n = (n | n << 6) & 0x03030303u; n = (n | n << 3) & 0x11111111u;
	t.idx = (last * 0x11111111u - p.idx) & n * 15u;
	return t;
}
void steps(uvec2 idx, int bits, int anchor)
{
	for (int i = 0; i < 16; i++) put(idx[i >> 3] >> ((i & 7) * 4) & 15u, i == 0 || i == anchor ? bits - 1 : bits);
}

vec4 dot4(ivec2 at, ivec2 size)
{
	vec4 c = floor(texelFetch(uPicture, min(at, size - 1), uLevel) * 255.0 + 0.5);
	return uOpaque ? vec4(c.rgb, 255.0) : c;
}
const float CLEAR = 0.0625;
vec4 count(vec4 a, float clear) { return mix(vec4(clear), vec4(1.0), notEqual(a, vec4(0.0))); }
vec4 equals(vec4 a) { return mix(vec4(0.0), vec4(1.0), equal(a, vec4(255.0))); }

void main()
{
	ivec2 b = ivec2(gl_GlobalInvocationID.xy) + uFrom;
	if (any(greaterThanEqual(b, uCount))) return;
	ivec2 size = textureSize(uPicture, uLevel);
	bool solid = true, plain = true; uint seen = 0u;
	vec4 first = dot4(b * 4, size);
	for (int y = 0; y < 4; y++)
	{
		mat4 c = transpose(mat4(dot4(b * 4 + ivec2(0, y), size), dot4(b * 4 + ivec2(1, y), size), dot4(b * 4 + ivec2(2, y), size), dot4(b * 4 + ivec2(3, y), size)));
		if (y == 0) { R[0] = c[0]; G[0] = c[1]; B[0] = c[2]; A[0] = c[3]; }
		else if (y == 1) { R[1] = c[0]; G[1] = c[1]; B[1] = c[2]; A[1] = c[3]; }
		else if (y == 2) { R[2] = c[0]; G[2] = c[1]; B[2] = c[2]; A[2] = c[3]; }
		else { R[3] = c[0]; G[3] = c[1]; B[3] = c[2]; A[3] = c[3]; }
		solid = solid && c[3] == vec4(255.0);
		plain = plain && c[0] == vec4(first.r) && c[1] == vec4(first.g) && c[2] == vec4(first.b) && c[3] == vec4(first.a);
		seen += uint(dot(sign(c[3]), vec4(1.0)));
	}
	// a dot that's wholly there has to stay so (OpenBVE draws those first, and the rest blended); a wholly clear one too;
	// the colour of a clear one hardly shows
	IC = mat4(count(A[0], CLEAR), count(A[1], CLEAR), count(A[2], CLEAR), count(A[3], CLEAR));
	IA = mat4(count(A[0], 64.0), count(A[1], 64.0), count(A[2], 64.0), count(A[3], 64.0));
	IA += mat4(63.0 * equals(A[0]), 63.0 * equals(A[1]), 63.0 * equals(A[2]), 63.0 * equals(A[3]));
	const vec4 RGB = vec4(1.0, 1.0, 1.0, 0.0);

	// 0: one line for the whole block, 16 steps (mode 6). Solid: 1 to 4: the block split in two (mode 1), 5: with finer ends (mode 3).
	// See-through: 1 to 3: the see-through part apart from the colour (mode 5; mode 4 with finer steps for the one, or for the
	// other: 8 stands for that here), 4 and 5: split in two (mode 7).
	Part p0, p1; float err = 1e30, show = 0.0; int mode = 6, split = 0; uint s4 = 0u; // (the 4 best splits, a byte each)
	int tries = 6, ranked = solid ? 1 : 4;
	if (plain)
	{
		// one colour: exactly that (black has to stay black: a lamp's glow is added to what is behind it), as a third of the way
		// between two that can be stored (mode 5)
		vec4 e = vec4(floor(first.rgb * 0.5), 0.0);
		p0.a = e; p0.b = vec4(e.rgb + sign(first.rgb - widen(e, 7.0, -1.0).rgb), 0.0); p0.idx = uvec2(0x11111111u); p0.pa = p0.pb = -1.0;
		p1.a = p1.b = vec4(0.0, 0.0, 0.0, first.a); p1.idx = uvec2(0u); p1.pa = p1.pb = -1.0;
		mode = 5; err = 0.0; tries = 0;
	}
	for (int t = 0; t < tries; t++)
	{
		if (err <= uEnough) break;
		if (t == ranked)
		{
			// which splits leave the least beside their two lines
			vec4 e4 = vec4(1e30);
			// (from each dot's distance to the first: smaller numbers, less lost in the sums)
			mat4 one = mat4(vec4(1.0), vec4(1.0), vec4(1.0), vec4(1.0));
			mat4 r = R - first.r, g = G - first.g, bl = B - first.b, al = (A - first.a) * (solid ? 0.0 : 1.0);
			vec4 all = vec4(sum(r, one), sum(g, one), sum(bl, one), sum(al, one)), adg = vec4(sum(r, r), sum(g, g), sum(bl, bl), sum(al, al));
			vec4 aof = vec4(sum(r, g), sum(r, bl), sum(r, al), sum(g, bl)); vec2 aog = vec2(sum(g, al), sum(bl, al));
			for (int s = 0; s < 64; s++)
			{
				mat4 m = dots(SPLIT[s]), rm = matrixCompMult(r, m), gm = matrixCompMult(g, m), bm = matrixCompMult(bl, m), am = matrixCompMult(al, m);
				vec4 m1 = vec4(sum(rm, one), sum(gm, one), sum(bm, one), sum(am, one)), d1 = vec4(sum(rm, r), sum(gm, g), sum(bm, bl), sum(am, al));
				vec4 o1 = vec4(sum(rm, g), sum(rm, bl), sum(rm, al), sum(gm, bl)); vec2 p1 = vec2(sum(gm, al), sum(bm, al));
				float n1 = float(bitCount(SPLIT[s])), left = beside(d1, o1, p1, m1, n1) + beside(adg - d1, aof - o1, aog - p1, all - m1, 16.0 - n1);
				if (left < e4.x) { e4 = vec4(left, e4.xyz); s4 = s4 << 8 | uint(s); }
				else if (left < e4.y) { e4.yzw = vec3(left, e4.yz); s4 = (s4 & 0xFFFF00u) << 8 | uint(s) << 8 | s4 & 0xFFu; }
				else if (left < e4.z) { e4.zw = vec2(left, e4.z); s4 = (s4 & 0xFF0000u) << 8 | uint(s) << 16 | s4 & 0xFFFFu; }
				else if (left < e4.w) { e4.w = left; s4 = uint(s) << 24 | s4 & 0xFFFFFFu; }
			}
		}
		int md = t == 0 ? 6 : solid ? (t < 5 ? 1 : 3) : t == 1 ? 5 : t == 2 ? 4 : t == 3 ? 8 : 7;
		int sp = solid && t == 5 && mode == 1 ? split : int(s4 >> (solid ? t == 5 ? 0 : max(t - 1, 0) * 8 : max(t - 4, 0) * 8) & 63u);
		bool halves = md == 1 || md == 3 || md == 7;
		uint m1 = halves ? SPLIT[sp] : 0xFFFFu;
		Part q0, q1; float e = 0.0, es = 0.0;
		for (int k = 0; k < (md == 6 ? 1 : 2); k++)
		{
			uint mask = halves ? (k == 0 ? ~m1 & 0xFFFFu : m1) : 0xFFFFu;
			vec4 use = halves ? (solid ? RGB : vec4(1.0)) : md == 6 ? vec4(1.0) : k == 0 ? RGB : vec4(0.0, 0.0, 0.0, 1.0);
			float bits = md == 6 || md == 3 ? 7.0 : md == 1 ? 6.0 : md == 7 ? 5.0 : md == 5 ? (k == 0 ? 7.0 : 8.0) : (k == 0 ? 5.0 : 6.0);
			int pm = md == 6 ? (solid ? 3 : 2) : md == 1 ? 1 : halves ? 2 : 0;
			float last = md == 6 ? 15.0 : md == 1 || md == 4 && k == 1 || md == 8 && k == 0 ? 7.0 : 3.0;
			Part q = fit(mask, use, bits, pm, last, 3);
			e += q.err; es += q.show;
			if (k == 0) q0 = q; else q1 = q;
			if (e >= err) break;
		}
		if (e < err) { err = e; show = es; mode = md; split = sp; p0 = q0; if (md != 6) p1 = q1; }
	}

	if (uLevel == 0)
	{
		uint e = uint(min(show, 4.0e6) + 0.5), was = atomicAdd(tErrLo, e);
		if (was + e < was) atomicAdd(tErrHi, 1u);
		atomicAdd(tSeen, seen);
	}

	block = uvec4(0u); at = 0;
	bool halves = mode == 1 || mode == 3 || mode == 7, finer = mode == 8;
	if (finer) mode = 4;
	uint m1 = halves ? SPLIT[split] : 0xFFFFu; int an = halves ? ANCHOR[split] : 0;
	int ib = mode == 6 ? 4 : mode == 1 || finer ? 3 : 2, ib1 = finer ? 2 : mode == 4 ? 3 : ib;
	p0 = turn(p0, halves ? ~m1 & 0xFFFFu : 0xFFFFu, 0, (1u << ib) - 1u);
	if (mode != 6) p1 = turn(p1, m1, an, (1u << ib1) - 1u);
	put(1u << mode, mode + 1);
	if (halves) put(uint(split), 6);
	else if (mode == 5) put(0u, 2);
	else if (mode == 4) put(finer ? 4u : 0u, 3);
	int cb = mode == 6 || mode == 5 || mode == 3 ? 7 : mode == 1 ? 6 : 5;
	for (int c = 0; c < 3; c++) ends(p0, p1, c, cb, halves);
	if (mode == 6) ends(p0, p0, 3, 7, false);
	else if (mode == 7) ends(p0, p1, 3, 5, true);
	else if (!halves) ends(p1, p1, 3, mode == 5 ? 8 : 6, false);
	if (mode == 1) { put(uint(p0.pa), 1); put(uint(p1.pa), 1); }
	else if (mode == 6 || halves) { put(uint(p0.pa), 1); put(uint(p0.pb), 1); if (halves) { put(uint(p1.pa), 1); put(uint(p1.pb), 1); } }
	if (finer) steps(p1.idx, 2, 0);
	steps(halves ? p0.idx | p1.idx : p0.idx, ib, an);
	if (!finer && (mode == 5 || mode == 4)) steps(p1.idx, ib1, 0);
	blocks[uBase + b.y * uCount.x + b.x] = block;
}";
	}
}
