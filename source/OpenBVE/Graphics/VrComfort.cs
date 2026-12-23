// OpenBVE VR: comfort options (DESIGN §17.41), all on the settings page and kept in vr.cfg:
//   - left-handed sticks: the right stick walks (its click sits and stands, B held changes size and speed) and the left one
//     turns and raises; the door key starts on the left hip. Everything the hands touch works with either hand anyway;
//   - seat height: your eyes this much higher or lower than the train's own driver's eye, whenever you sit down;
//   - vignette: the edges of the view go dark while a stick moves or smoothly turns you. The train's own motion doesn't
//     bring it in: the cab around you stands still, which is what keeps that comfortable.
using System;
using OpenTK.Graphics.OpenGL;

namespace OpenBve.Graphics
{
	internal static class VrComfort
	{
		// ---- left-handed sticks ----

		private static bool leftHanded;
		internal static bool LeftHanded
		{
			get => leftHanded;
			set
			{
				if (leftHanded == value) return;
				leftHanded = value;
				if (VrKey.At == VrKey.Where.Belt) VrKey.Hip = value ? 0 : 1;
			}
		}
		/// <summary>The hand whose stick walks (and sits, stands, and with its upper button changes size and speed).</summary>
		internal static int WalkHand => leftHanded ? 1 : 0;
		/// <summary>The hand whose stick turns and raises the view.</summary>
		internal static int TurnHand => leftHanded ? 0 : 1;

		// ---- seat height ----

		/// <summary>How far your eyes sit above the train's driver's eye (metres).</summary>
		internal static double SeatHeight;
		internal const double MinSeatHeight = -0.30, MaxSeatHeight = 0.30;

		// ---- the vignette ----

		/// <summary>0 off, 1 light, 2 strong.</summary>
		internal static int Vignette;
		/// <summary>A stick is moving or smoothly turning the view this frame (VrRenderer).</summary>
		internal static bool Moving;
		/// <summary>How far in it is now (0 to 1).</summary>
		internal static double Amount;
		private const double FadeIn = 0.15, FadeOut = 0.35;
		// where it starts and where it is fully dark: degrees from straight ahead
		private static readonly double[] ClearTo = { 0, 32, 20 }, DarkFrom = { 0, 46, 34 };

		private static int program, vao, uTan, uAhead, uEdge, uAmount;
		private static bool failed;

		internal static void Update(double dt)
		{
			double step = Math.Min(dt, 0.1);
			Amount = Vignette > 0 && Moving
				? Math.Min(1.0, Amount + step / FadeIn)
				: Math.Max(0.0, Amount - step / FadeOut);
		}

		/// <summary>Darkens the edges of the eye now bound. The tangents are the eye's view edges; (ax, ay, az) is the head's
		/// straight ahead in the eye's own frame (x right, y up, z back), so both eyes' circles meet on canted displays.</summary>
		internal static void Draw(double tanLeft, double tanRight, double tanUp, double tanDown, double ax, double ay, double az)
		{
			if (Amount <= 0.0 || Vignette <= 0 || failed || !Setup()) return;
			int oldProgram = GL.GetInteger(GetPName.CurrentProgram), oldVao = GL.GetInteger(GetPName.VertexArrayBinding);
			int oldSrc = GL.GetInteger(GetPName.BlendSrcRgb), oldDst = GL.GetInteger(GetPName.BlendDstRgb);
			int oldSrcA = GL.GetInteger(GetPName.BlendSrcAlpha), oldDstA = GL.GetInteger(GetPName.BlendDstAlpha);
			bool oldMask = GL.GetBoolean(GetPName.DepthWritemask);
			bool oldBlend = GL.IsEnabled(EnableCap.Blend), oldDepth = GL.IsEnabled(EnableCap.DepthTest), oldCull = GL.IsEnabled(EnableCap.CullFace);
			int level = Math.Min(Vignette, ClearTo.Length - 1);
			GL.UseProgram(program);
			GL.BindVertexArray(vao);
			GL.Disable(EnableCap.DepthTest);
			GL.Disable(EnableCap.CullFace);
			GL.DepthMask(false);
			GL.Enable(EnableCap.Blend);
			GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.OneMinusSrcAlpha, BlendingFactorSrc.Zero, BlendingFactorDest.One);
			GL.Uniform4(uTan, (float)tanLeft, (float)tanRight, (float)tanDown, (float)tanUp);
			GL.Uniform3(uAhead, (float)ax, (float)ay, (float)az);
			GL.Uniform2(uEdge, (float)(ClearTo[level] * Math.PI / 180.0), (float)(DarkFrom[level] * Math.PI / 180.0));
			GL.Uniform1(uAmount, (float)Amount);
			GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
			GL.UseProgram(oldProgram);
			GL.BindVertexArray(oldVao);
			GL.BlendFuncSeparate((BlendingFactorSrc)oldSrc, (BlendingFactorDest)oldDst, (BlendingFactorSrc)oldSrcA, (BlendingFactorDest)oldDstA);
			GL.DepthMask(oldMask);
			if (!oldBlend) GL.Disable(EnableCap.Blend);
			if (oldDepth) GL.Enable(EnableCap.DepthTest);
			if (oldCull) GL.Enable(EnableCap.CullFace);
		}

		private static bool Setup()
		{
			if (program != 0) return true;
			// one triangle over the whole eye
			const string vs = "#version 330 core\nuniform vec4 tangents;\nout vec2 at;\n" +
			                  "void main(){ vec2 c = vec2(gl_VertexID == 1 ? 2.0 : 0.0, gl_VertexID == 2 ? 2.0 : 0.0);\n" +
			                  "at = mix(tangents.xz, tangents.yw, c); gl_Position = vec4(c * 2.0 - 1.0, 0.0, 1.0); }\n";
			const string fs = "#version 330 core\nin vec2 at;\nuniform vec3 ahead;\nuniform vec2 edge;\nuniform float amount;\nout vec4 fragColor;\n" +
			                  "void main(){ float angle = acos(clamp(dot(normalize(vec3(at, -1.0)), ahead), -1.0, 1.0));\n" +
			                  "fragColor = vec4(0.0, 0.0, 0.0, amount * smoothstep(edge.x, edge.y, angle)); }\n";
			int p = GL.CreateProgram();
			int v = Compile(ShaderType.VertexShader, vs), f = Compile(ShaderType.FragmentShader, fs);
			GL.AttachShader(p, v);
			GL.AttachShader(p, f);
			GL.LinkProgram(p);
			GL.GetProgram(p, GetProgramParameterName.LinkStatus, out int linked);
			GL.DeleteShader(v);
			GL.DeleteShader(f);
			if (linked == 0)
			{
				Program.FileSystem.AppendToLogFile("VR: the comfort vignette is off, its shader didn't link: " + GL.GetProgramInfoLog(p));
				GL.DeleteProgram(p);
				failed = true;
				return false;
			}
			uTan = GL.GetUniformLocation(p, "tangents");
			uAhead = GL.GetUniformLocation(p, "ahead");
			uEdge = GL.GetUniformLocation(p, "edge");
			uAmount = GL.GetUniformLocation(p, "amount");
			vao = GL.GenVertexArray();
			program = p;
			return true;
		}

		private static int Compile(ShaderType type, string source)
		{
			int s = GL.CreateShader(type);
			GL.ShaderSource(s, source);
			GL.CompileShader(s);
			GL.GetShader(s, ShaderParameter.CompileStatus, out int ok);
			if (ok == 0) Program.FileSystem.AppendToLogFile("VR: comfort vignette " + type + ": " + GL.GetShaderInfoLog(s));
			return s;
		}
	}
}
