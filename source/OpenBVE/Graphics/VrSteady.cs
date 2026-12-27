// OpenBVE VR: a steady picture in the desktop window, for recording videos (DESIGN §17.56).
//
// The window shows the left eye's picture as it is: every nod and tremble of your head is in it, and it leans when you do. With
// "Desktop picture" on Steady (the settings page) a camera of its own looks into that picture instead: it looks where you look, a
// moment later and smoothly, and its horizon stays level with the car's floor. Turn quickly and it keeps up: it never leaves what
// the eye saw. It rides with the car (all of it is worked out in the car's frame), so the cab stands still in it and the world
// outside sways, as it does for you. Nothing is drawn a second time, the eye's picture is only bent to that camera's view, so it
// costs next to nothing.
// The game's own lines of text (messages, speed) are left out of it.
using System;
using LibRender2;
using OpenTK.Graphics.OpenGL;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrSteady
	{
		/// <summary>The settings page's "Desktop picture": steady, or as you see it.</summary>
		internal static bool Enabled;

		/// <summary>How wide it sees: half its width, and no more than this half height, at 1 m (tangents: 34 and 23 degrees).</summary>
		private const double HalfWidth = 0.675, HalfHeight = 0.425;
		/// <summary>How long it takes to come after you (s), and the longest step it's worked out in.</summary>
		private const double After = 0.28, LongestStep = 0.05;
		/// <summary>A little of the eye's edge is never shown (it's cut off slantwise when your head leans).</summary>
		private const double Edge = 0.004;

		/// <summary>The steady camera now, in the car's frame (x right, y up, z ahead): the way it looks, its right and its up; and half
		/// its picture's width and height at 1 m.</summary>
		internal static Vector3 Ahead, Right, Up;
		internal static double Wide, High;
		private static Vector3 ahead, aheadSpeed, up, upSpeed;
		private static bool follows;

		// the eye it looks into: its axes in the car's frame, and the edges of its picture (tangents)
		private static Vector3 eyeAhead, eyeUp, eyeRight;
		private static double left, right, top, bottom;

		internal static void Reset() => follows = false;

		/// <summary>Once a frame: the eye whose picture the window gets (its axes in the world and its edges as tangents), straight ahead
		/// of your head (on some headsets the eyes look a little outwards), the car's own axes, and the window's shape (width to
		/// height).</summary>
		internal static void Follow(Vector3 lookAhead, Vector3 lookUp, Vector3 lookRight, double tanLeft, double tanRight, double tanUp, double tanDown,
			Vector3 headAhead, Vector3 carRight, Vector3 carUp, Vector3 carAhead, double aspect, double dt)
		{
			Vector3 InCar(Vector3 v) => new Vector3(Vector3.Dot(v, carRight), Vector3.Dot(v, carUp), Vector3.Dot(v, carAhead));
			eyeAhead = InCar(lookAhead); eyeUp = InCar(lookUp); eyeRight = InCar(lookRight);
			left = tanLeft; right = tanRight; top = tanUp; bottom = tanDown;
			Vector3 to = Vector3.Normalize(InCar(headAhead));
			// level with the car; looking nearly straight up or down there's no level, and it turns with your head
			double level = Math.Max(0.0, Math.Min(1.0, (0.95 - Math.Abs(to.Y)) / 0.2));
			Vector3 toUp = Vector3.Normalize(new Vector3(0.0, level, 0.0) + eyeUp * (1.0 - level));
			if (!follows)
			{
				follows = true;
				ahead = to;
				up = toUp;
				aheadSpeed = upSpeed = Vector3.Zero;
			}
			for (double rest = Math.Min(Math.Max(dt, 0.0), 0.5); rest > 1e-9; rest -= LongestStep)
			{
				Glide(ref ahead, ref aheadSpeed, to, Math.Min(rest, LongestStep));
				Glide(ref up, ref upSpeed, toUp, Math.Min(rest, LongestStep));
			}
			ahead = ahead.NormSquared() > 0.01 ? Vector3.Normalize(ahead) : to;
			Wide = Math.Min(HalfWidth, HalfHeight * aspect);
			High = Wide / aspect;
			// as far towards where you look as it takes to stay inside the eye's picture
			Vector3 was = ahead;
			if (!Inside(was))
			{
				double far = 0.0, near = 1.0;
				while (!Inside(to) && Wide > 0.1) { Wide *= 0.95; High *= 0.95; } // (your head leans so far that it doesn't fit)
				for (int i = 0; i < 12; i++)
				{
					double mid = 0.5 * (far + near);
					if (Inside(Vector3.Normalize(was + (to - was) * mid))) near = mid; else far = mid;
				}
				ahead = Vector3.Normalize(was + (to - was) * near);
			}
			Aim(ahead);
		}

		/// <summary>After its target like something on a spring that doesn't swing past it.</summary>
		private static void Glide(ref Vector3 at, ref Vector3 speed, Vector3 to, double dt)
		{
			double w = 2.0 / After, x = w * dt, e = 1.0 / (1.0 + x + 0.48 * x * x + 0.235 * x * x * x);
			Vector3 off = at - to, step = (speed + off * w) * dt;
			speed = (speed - step * w) * e;
			at = to + (off + step) * e;
		}

		private static void Aim(Vector3 look)
		{
			Ahead = look;
			Right = Vector3.Cross(up, look); // (right is up times ahead in the game's coordinates)
			Right = Right.NormSquared() > 1e-6 ? Vector3.Normalize(Right) : eyeRight;
			Up = Vector3.Cross(look, Right);
		}

		/// <summary>Looking there, is all of its picture in the eye's?</summary>
		private static bool Inside(Vector3 look)
		{
			Aim(look);
			for (int c = 0; c < 4; c++)
			{
				if (!InEye((c & 1) == 0 ? -1.0 : 1.0, (c & 2) == 0 ? -1.0 : 1.0, out double u, out double v) || u < Edge || u > 1.0 - Edge || v < Edge || v > 1.0 - Edge) return false;
			}
			return true;
		}

		/// <summary>Where in the eye's picture (0 to 1 from its left and its bottom) a point of the steady one is (-1 to 1 each way).
		/// False: behind the eye.</summary>
		internal static bool InEye(double a, double b, out double u, out double v)
		{
			Vector3 d = Ahead + Right * (a * Wide) + Up * (b * High);
			double z = Vector3.Dot(d, eyeAhead);
			u = z > 1e-6 ? (Vector3.Dot(d, eyeRight) / z - left) / (right - left) : 0.0;
			v = z > 1e-6 ? (Vector3.Dot(d, eyeUp) / z - bottom) / (top - bottom) : 0.0;
			return z > 1e-6;
		}

		// ---- drawing ----

		private static int copy, copyFbo, copyW, copyH, program, vao, uRow;
		private static bool failed;

		/// <summary>A framebuffer of the eye's size, for its picture to be copied into (0: none to be had).</summary>
		internal static int Copy(int width, int height)
		{
			if (failed) return 0;
			if (copy != 0 && (copyW != width || copyH != height))
			{
				GL.DeleteTexture(copy);
				GL.DeleteFramebuffer(copyFbo);
				copy = copyFbo = 0;
			}
			if (copy == 0)
			{
				copyW = width;
				copyH = height;
				copy = GL.GenTexture();
				GL.BindTexture(TextureTarget.Texture2D, copy);
				GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, width, height, 0, PixelFormat.Bgra, PixelType.UnsignedByte, IntPtr.Zero);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
				GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
				GL.BindTexture(TextureTarget.Texture2D, 0);
				Program.Renderer.LastBoundTexture = null;
				int was = GL.GetInteger(GetPName.DrawFramebufferBinding);
				copyFbo = GL.GenFramebuffer();
				GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, copyFbo);
				GL.FramebufferTexture2D(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, copy, 0);
				bool whole = GL.CheckFramebufferStatus(FramebufferTarget.DrawFramebuffer) == FramebufferErrorCode.FramebufferComplete;
				GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, was);
				if (!whole)
				{
					Fail("the graphics card has no room for its copy");
					return 0;
				}
			}
			return copyFbo;
		}

		/// <summary>Fills this framebuffer with the steady picture, from the copy. False: it can't (the window shows the eye as it is).</summary>
		internal static bool Draw(int framebuffer, int width, int height)
		{
			if (failed || copy == 0 || !follows || !Setup()) return false;
			int oldProgram = GL.GetInteger(GetPName.CurrentProgram), oldVao = GL.GetInteger(GetPName.VertexArrayBinding);
			bool oldMask = GL.GetBoolean(GetPName.DepthWritemask);
			bool oldBlend = GL.IsEnabled(EnableCap.Blend), oldDepth = GL.IsEnabled(EnableCap.DepthTest), oldCull = GL.IsEnabled(EnableCap.CullFace);
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer);
			GL.Viewport(0, 0, width, height);
			GL.UseProgram(program);
			GL.BindVertexArray(vao);
			GL.Disable(EnableCap.ScissorTest);
			GL.Disable(EnableCap.DepthTest);
			GL.Disable(EnableCap.CullFace);
			GL.Disable(EnableCap.Blend);
			GL.DepthMask(false);
			GL.ActiveTexture(TextureUnit.Texture0);
			GL.BindTexture(TextureTarget.Texture2D, copy);
			// for its middle, its right and its up: where that is in the eye's picture (over the third number, which the card divides by)
			Vector3[] d = { Ahead, Right * Wide, Up * High };
			for (int i = 0; i < 3; i++)
			{
				double x = Vector3.Dot(d[i], eyeRight), y = Vector3.Dot(d[i], eyeUp), z = Vector3.Dot(d[i], eyeAhead);
				GL.Uniform3(uRow + i, (float)((x - left * z) / (right - left)), (float)((y - bottom * z) / (top - bottom)), (float)z);
			}
			GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
			GL.BindTexture(TextureTarget.Texture2D, 0);
			Program.Renderer.LastBoundTexture = null;
			GL.UseProgram(oldProgram);
			GL.BindVertexArray(oldVao);
			GL.DepthMask(oldMask);
			if (oldBlend) GL.Enable(EnableCap.Blend);
			if (oldDepth) GL.Enable(EnableCap.DepthTest);
			if (oldCull) GL.Enable(EnableCap.CullFace);
			return true;
		}

		private static bool Setup()
		{
			if (program != 0) return true;
			// one triangle over the whole window
			const string vs = "#version 330 core\nuniform vec3 row[3];\nout vec3 at;\n" +
			                  "void main(){ vec2 c = vec2(gl_VertexID == 1 ? 3.0 : -1.0, gl_VertexID == 2 ? 3.0 : -1.0);\n" +
			                  "at = row[0] + c.x * row[1] + c.y * row[2]; gl_Position = vec4(c, 0.0, 1.0); }\n";
			const string fs = "#version 330 core\nin vec3 at;\nuniform sampler2D eye;\nout vec4 fragColor;\n" +
			                  "void main(){ fragColor = vec4(textureProj(eye, at).rgb, 1.0); }\n";
			int p = GL.CreateProgram(), v = Compile(ShaderType.VertexShader, vs), f = Compile(ShaderType.FragmentShader, fs);
			GL.AttachShader(p, v);
			GL.AttachShader(p, f);
			GL.LinkProgram(p);
			GL.GetProgram(p, GetProgramParameterName.LinkStatus, out int linked);
			GL.DeleteShader(v);
			GL.DeleteShader(f);
			if (linked == 0)
			{
				string why = GL.GetProgramInfoLog(p);
				GL.DeleteProgram(p);
				Fail("its shader didn't link: " + why);
				return false;
			}
			uRow = GL.GetUniformLocation(p, "row[0]");
			vao = GL.GenVertexArray();
			program = p; // (its picture is on unit 0, where a sampler looks unless it's told otherwise)
			return true;
		}

		private static int Compile(ShaderType type, string source)
		{
			int s = GL.CreateShader(type);
			GL.ShaderSource(s, source);
			GL.CompileShader(s);
			return s;
		}

		private static void Fail(string why)
		{
			failed = true;
			Program.FileSystem.AppendToLogFile("VR: the desktop picture can't be steady: " + why + ".");
		}
	}
}
