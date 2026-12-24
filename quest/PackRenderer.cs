// OpenBVE VR (Quest): draws a route pack's scenery, both eyes in one pass (GL_OVR_multiview2), the same way the PC's
// texture-array path does (source/OpenBVE/Graphics/VrTexArray.cs): one instanced call per mesh per texture array.
//
// Spaces: OpenBVE's world with z flipped ("GL world", right-handed, -z forward) is where the pack's matrices put things.
// The ride frame ("local") is the headset's reference space carried along the track: x right, y up, -z forward, its
// origin at the rider's seat. Instance matrices go from a model to local in doubles (the route is kilometres long),
// so the shader only works in small numbers.
using OpenBveVr.Pack;

namespace OpenBveVr.Quest
{
	internal sealed unsafe class PackRenderer
	{
		private const int Floats = RoutePack.FloatsPerVertex, MaxInstances = 256;
		private readonly RoutePack pack;
		private readonly PackVisibility visibility;
		private uint program, ubo;
		private uint[] arrays;
		private uint[] vaos;
		private int uViewProj, uEyePos, uTex, uHalfTexel, uBrightness, uLightDir, uAmbient, uDiffuse, uLightModel,
			uIsFog, uFogStart, uFogEnd, uFogColor, uFogDensity, uFogIsLinear, uGamma, uBlend;
		/// <summary>Per object: its bounding sphere in GL world (centre, radius).</summary>
		private readonly double[] cx, cy, cz, cr;
		private readonly List<int> shown = new List<int>();
		private readonly Dictionary<int, List<int>> byMesh = new Dictionary<int, List<int>>();
		private readonly float[] matrixData = new float[MaxInstances * 16];
		internal int LastShown, LastDrawn, LastCalls;
		internal float FarDistance = 350f;
		/// <summary>The swapchain is sRGB: the shader undoes the conversion so colours match the PC.</summary>
		internal bool SrgbTarget;

		internal PackRenderer(RoutePack pack)
		{
			this.pack = pack;
			visibility = new PackVisibility(pack);
			for (int i = 0; i < pack.Cab.Count; i++)
			{
				if (!cabByMesh.TryGetValue(pack.Cab[i].Mesh, out List<int> l)) cabByMesh.Add(pack.Cab[i].Mesh, l = new List<int>());
				l.Add(i);
				int[] kinds = pack.Meshes[pack.Cab[i].Mesh].RunKind;
				cabHasGlass |= kinds != null && Array.IndexOf(kinds, 1) >= 0;
			}
			int n = pack.Objects.Count;
			cx = new double[n]; cy = new double[n]; cz = new double[n]; cr = new double[n];
			for (int i = 0; i < n; i++)
			{
				PackObject o = pack.Objects[i];
				PackMesh m = pack.Meshes[o.Mesh];
				double[] a = o.Matrix;
				double x = m.CentreX, y = m.CentreY, z = -m.CentreZ;
				cx[i] = x * a[0] + y * a[4] + z * a[8] + a[12];
				cy[i] = x * a[1] + y * a[5] + z * a[9] + a[13];
				cz[i] = x * a[2] + y * a[6] + z * a[10] + a[14];
				double s = Math.Max(Math.Sqrt(a[0] * a[0] + a[1] * a[1] + a[2] * a[2]), Math.Max(Math.Sqrt(a[4] * a[4] + a[5] * a[5] + a[6] * a[6]), Math.Sqrt(a[8] * a[8] + a[9] * a[9] + a[10] * a[10])));
				cr[i] = m.Radius * s + 0.1;
			}
		}

		/// <summary>Puts the pack on the graphics card; the pixels and vertices are dropped from memory after.</summary>
		internal void Upload(Action<string> log)
		{
			program = MakeProgram(log);
			Gl.glGetIntegerv(Gl.MaxArrayTextureLayers, out int maxLayers);
			int per = Math.Max(1, pack.LayersPerArray);
			if (per > maxLayers) throw new InvalidOperationException($"the pack has {per} texture layers per array; this headset takes {maxLayers}. Bake it again with a smaller number.");
			int total = pack.Layers.Count, size = pack.LayerSize;
			int count = (total + per - 1) / per;
			arrays = new uint[count];
			int levels = 1 + (int)Math.Floor(Math.Log(size, 2));
			bool slant = Gl.String(Gl.Extensions).Contains("GL_EXT_texture_filter_anisotropic");
			Gl.glActiveTexture(Gl.Texture0);
			for (int a = 0; a < count; a++)
			{
				int layers = Math.Min(per, total - a * per);
				Gl.glGenTextures(1, out arrays[a]);
				Gl.glBindTexture(Gl.Texture2DArray, arrays[a]);
				Gl.glTexStorage3D(Gl.Texture2DArray, levels, Gl.Rgba8, size, size, layers);
				for (int l = 0; l < layers; l++)
				{
					fixed (byte* p = pack.Layers[a * per + l]) Gl.glTexSubImage3D(Gl.Texture2DArray, 0, 0, 0, l, size, size, 1, Gl.Rgba, Gl.UnsignedByte, p);
					pack.Layers[a * per + l] = null;
				}
				Gl.glGenerateMipmap(Gl.Texture2DArray);
				Gl.glTexParameteri(Gl.Texture2DArray, Gl.TextureMinFilter, Gl.LinearMipmapLinear);
				Gl.glTexParameteri(Gl.Texture2DArray, Gl.TextureMagFilter, Gl.Linear);
				if (slant) Gl.glTexParameteri(Gl.Texture2DArray, Gl.TextureMaxAnisotropy, 4); // the track ahead, seen at a slant, was a blur
				Gl.glTexParameteri(Gl.Texture2DArray, Gl.TextureWrapS, Gl.Repeat);
				Gl.glTexParameteri(Gl.Texture2DArray, Gl.TextureWrapT, Gl.Repeat);
			}
			pack.Layers.Clear();
			vaos = new uint[pack.Meshes.Count];
			long bytes = 0;
			for (int i = 0; i < pack.Meshes.Count; i++)
			{
				PackMesh m = pack.Meshes[i];
				Gl.glGenVertexArrays(1, out vaos[i]);
				Gl.glBindVertexArray(vaos[i]);
				Gl.glGenBuffers(1, out uint vbo);
				Gl.glBindBuffer(Gl.ArrayBuffer, vbo);
				fixed (float* p = m.Vertices) Gl.glBufferData(Gl.ArrayBuffer, new IntPtr(m.Vertices.Length * 4), p, Gl.StaticDraw);
				bytes += m.Vertices.Length * 4L;
				int[] sizes = { 3, 3, 2, 4, 4, 4, 4 };
				int offset = 0;
				for (uint loc = 0; loc < sizes.Length; loc++)
				{
					Gl.glEnableVertexAttribArray(loc);
					Gl.glVertexAttribPointer(loc, sizes[loc], Gl.Float, false, Floats * 4, new IntPtr(offset));
					offset += sizes[loc] * 4;
				}
				m.Vertices = null;
			}
			Gl.glBindVertexArray(0);
			Gl.glBindBuffer(Gl.ArrayBuffer, 0);
			Gl.glGenBuffers(1, out ubo);
			Gl.glBindBuffer(Gl.UniformBuffer, ubo);
			Gl.glBufferData(Gl.UniformBuffer, new IntPtr(MaxInstances * 64), null, Gl.DynamicDraw);
			Gl.glBindBuffer(Gl.UniformBuffer, 0);
			log($"pack on the GPU: {total} layers of {size} px in {count} array(s), {pack.Meshes.Count} meshes ({bytes / 1048576.0:0} MiB), {pack.Objects.Count} objects, {pack.Cab.Count} cab parts; GL error {Gl.glGetError()}");
		}

		/// <summary>Draws the scenery. ride: the ride frame (origin, right, up, forward; GL world). eyes: each eye's
		/// pose and field of view in the ride frame. The framebuffer (both eyes, multiview) is bound by the caller.</summary>
		internal void Draw(double trackPosition, RideFrame ride, EyeView[] eyes)
		{
			// 1. what OpenBVE would show here, less what neither eye can see
			shown.Clear();
			visibility.Shown(trackPosition, shown);
			foreach (List<int> l in byMesh.Values) l.Clear();
			LastShown = shown.Count;
			LastDrawn = 0;
			foreach (int o in shown)
			{
				double dx = cx[o] - ride.Ox, dy = cy[o] - ride.Oy, dz = cz[o] - ride.Oz;
				// into the ride frame
				double lx = dx * ride.Rx + dy * ride.Ry + dz * ride.Rz;
				double ly = dx * ride.Ux + dy * ride.Uy + dz * ride.Uz;
				double lz = -(dx * ride.Fx + dy * ride.Fy + dz * ride.Fz);
				if (!eyes[0].Sees(lx, ly, lz, cr[o], FarDistance) && !eyes[1].Sees(lx, ly, lz, cr[o], FarDistance)) continue;
				int mesh = pack.Objects[o].Mesh;
				if (!byMesh.TryGetValue(mesh, out List<int> list)) byMesh.Add(mesh, list = new List<int>());
				list.Add(o);
				LastDrawn++;
			}

			// 2. state
			Gl.glUseProgram(program);
			float* vp = stackalloc float[32];
			float* ep = stackalloc float[6];
			for (int e = 0; e < 2; e++)
			{
				eyes[e].ViewProjection(vp + 16 * e, 0.05f, Math.Max(FarDistance, 100f) + 50f);
				ep[3 * e] = eyes[e].Px; ep[3 * e + 1] = eyes[e].Py; ep[3 * e + 2] = eyes[e].Pz;
			}
			Gl.glUniformMatrix4fv(uViewProj, 2, false, vp);
			Gl.glUniform3fv(uEyePos, 2, ep);
			Gl.glUniform1i(uTex, 0);
			Gl.glUniform1f(uHalfTexel, 0.5f / pack.LayerSize);
			float bf = Math.Min(1f, 1f - pack.LightingAmount);
			Gl.glUniform1f(uBrightness, 1f - 0.7f * bf);
			// the light, from OpenBVE's world into GL world (z flipped) and then into the ride frame
			double wx = pack.LightDirection[0], wy = pack.LightDirection[1], wz = -pack.LightDirection[2];
			double llx = wx * ride.Rx + wy * ride.Ry + wz * ride.Rz, lly = wx * ride.Ux + wy * ride.Uy + wz * ride.Uz, llz = -(wx * ride.Fx + wy * ride.Fy + wz * ride.Fz);
			double ln = Math.Sqrt(llx * llx + lly * lly + llz * llz);
			if (ln > 0) { llx /= ln; lly /= ln; llz /= ln; }
			Gl.glUniform3f(uLightDir, (float)llx, (float)lly, (float)llz);
			Gl.glUniform3f(uAmbient, pack.Ambient[0], pack.Ambient[1], pack.Ambient[2]);
			Gl.glUniform3f(uDiffuse, pack.Diffuse[0], pack.Diffuse[1], pack.Diffuse[2]);
			Gl.glUniform4f(uLightModel, pack.LightModel[0], pack.LightModel[1], pack.LightModel[2], pack.LightModel[3]);
			Gl.glUniform1i(uIsFog, pack.FogEnabled ? 1 : 0);
			Gl.glUniform1f(uFogStart, pack.FogStart);
			Gl.glUniform1f(uFogEnd, pack.FogEnd);
			Gl.glUniform3f(uFogColor, pack.FogColor[0], pack.FogColor[1], pack.FogColor[2]);
			Gl.glUniform1f(uFogDensity, pack.FogDensity);
			Gl.glUniform1i(uFogIsLinear, pack.FogLinear ? 1 : 0);
			Gl.glUniform1i(uGamma, SrgbTarget ? 1 : 0);
			Gl.glEnable(Gl.DepthTest);
			Gl.glDepthFunc(Gl.Lequal);
			Gl.glDepthMask(true);
			Gl.glDisable(Gl.Blend);
			Gl.glEnable(Gl.CullFace);
			Gl.glCullFace(Gl.Front); // as OpenBVE (its faces wind the other way once z is flipped)
			Gl.glActiveTexture(Gl.Texture0);

			// 3. one instanced call per mesh per texture array: the solid and cut-out runs, then the see-through runs
			// blended without depth writes, the meshes far to near and their copies far to near (as the PC path)
			w2l = ride.WorldToLocal();
			bound = uint.MaxValue;
			LastCalls = 0;
			Gl.glUniform1i(uBlend, 0);
			foreach (KeyValuePair<int, List<int>> b in byMesh) DrawRuns(b.Key, b.Value, 0, pack.Objects, w2l);
			// the cab: already in the headset's space
			CabLight(true);
			foreach (KeyValuePair<int, List<int>> b in cabByMesh) DrawRuns(b.Key, b.Value, 0, pack.Cab, Identity);
			CabLight(false);
			blendOrder.Clear();
			foreach (KeyValuePair<int, List<int>> b in byMesh)
			{
				int[] kinds = pack.Meshes[b.Key].RunKind;
				if (b.Value.Count == 0 || kinds == null || Array.IndexOf(kinds, 1) < 0) continue;
				b.Value.Sort((x, y) => Distance2(y, ride).CompareTo(Distance2(x, ride)));
				blendOrder.Add(new KeyValuePair<double, int>(Distance2(b.Value[0], ride), b.Key));
			}
			if (blendOrder.Count > 0 || cabHasGlass)
			{
				blendOrder.Sort((x, y) => y.Key.CompareTo(x.Key));
				Gl.glEnable(Gl.Blend);
				Gl.glBlendFunc(Gl.SrcAlpha, Gl.OneMinusSrcAlpha);
				Gl.glDepthMask(false);
				Gl.glUniform1i(uBlend, 1);
				foreach (var e in blendOrder) DrawRuns(e.Value, byMesh[e.Value], 1, pack.Objects, w2l);
				CabLight(true);
				foreach (KeyValuePair<int, List<int>> b in cabByMesh) DrawRuns(b.Key, b.Value, 1, pack.Cab, Identity);
				Gl.glDepthMask(true);
				Gl.glDisable(Gl.Blend);
			}
			Gl.glBindVertexArray(0);
		}

		/// <summary>A window or a shield in the cab: drawn also when no see-through scenery is in view.</summary>
		private readonly bool cabHasGlass;

		/// <summary>The cab has a light of its own and no fog, as in the game: on a route with a dark light its panel was black.</summary>
		private void CabLight(bool on)
		{
			const float grey = 178f / 255f; // OpenBVE's light grey
			Gl.glUniform3f(uAmbient, on ? grey : pack.Ambient[0], on ? grey : pack.Ambient[1], on ? grey : pack.Ambient[2]);
			Gl.glUniform3f(uDiffuse, on ? grey : pack.Diffuse[0], on ? grey : pack.Diffuse[1], on ? grey : pack.Diffuse[2]);
			Gl.glUniform1i(uIsFog, !on && pack.FogEnabled ? 1 : 0);
		}

		private double[] w2l;
		private uint bound;
		private readonly List<KeyValuePair<double, int>> blendOrder = new List<KeyValuePair<double, int>>();

		private double Distance2(int o, RideFrame ride)
		{
			double x = cx[o] - ride.Ox, y = cy[o] - ride.Oy, z = cz[o] - ride.Oz;
			return x * x + y * y + z * z;
		}

		/// <summary>One mesh's runs of one kind for the given copies, 256 copies a call.</summary>
		private static readonly double[] Identity = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
		/// <summary>The cab's parts by mesh (fixed: made once).</summary>
		private readonly Dictionary<int, List<int>> cabByMesh = new Dictionary<int, List<int>>();

		private void DrawRuns(int mesh, List<int> inst, int kind, List<PackObject> source, double[] toLocal)
		{
			if (inst.Count == 0) return;
			PackMesh m = pack.Meshes[mesh];
			bool any = false;
			for (int k = 0; k < m.RunArray.Length; k++) if ((m.RunKind == null ? 0 : m.RunKind[k]) == kind) any = true;
			if (!any) return;
			Gl.glBindVertexArray(vaos[mesh]);
			for (int start = 0; start < inst.Count; start += MaxInstances)
			{
				int count = Math.Min(MaxInstances, inst.Count - start);
				for (int i = 0; i < count; i++) Multiply(source[inst[start + i]].Matrix, toLocal, i * 16);
				Gl.glBindBuffer(Gl.UniformBuffer, ubo);
				fixed (float* p = matrixData) Gl.glBufferSubData(Gl.UniformBuffer, IntPtr.Zero, new IntPtr(count * 64), p);
				Gl.glBindBufferBase(Gl.UniformBuffer, 2, ubo);
				for (int k = 0; k < m.RunArray.Length; k++)
				{
					if ((m.RunKind == null ? 0 : m.RunKind[k]) != kind) continue;
					uint name = arrays[m.RunArray[k]];
					if (name != bound) { Gl.glBindTexture(Gl.Texture2DArray, name); bound = name; }
					Gl.glDrawArraysInstanced(Gl.Triangles, m.RunFirst[k], m.RunCount[k], count);
					LastCalls++;
				}
			}
		}

		/// <summary>a * b (row vectors, as OpenBVE), written as floats with row i as GLSL column i.</summary>
		private void Multiply(double[] a, double[] b, int o)
		{
			for (int r = 0; r < 4; r++)
			{
				double a0 = a[4 * r], a1 = a[4 * r + 1], a2 = a[4 * r + 2], a3 = a[4 * r + 3];
				for (int c = 0; c < 4; c++)
				{
					matrixData[o + 4 * r + c] = (float)(a0 * b[c] + a1 * b[4 + c] + a2 * b[8 + c] + a3 * b[12 + c]);
				}
			}
		}

		private uint MakeProgram(Action<string> log)
		{
			uint vs = Compile(Gl.VertexShader, VertexSource, log), fs = Compile(Gl.FragmentShader, FragmentSource, log);
			uint p = Gl.glCreateProgram();
			Gl.glAttachShader(p, vs);
			Gl.glAttachShader(p, fs);
			Gl.glLinkProgram(p);
			Gl.glGetProgramiv(p, Gl.LinkStatus, out int ok);
			if (ok == 0)
			{
				byte* buf = stackalloc byte[4096];
				Gl.glGetProgramInfoLog(p, 4096, out int len, buf);
				throw new InvalidOperationException("shader link failed: " + System.Text.Encoding.UTF8.GetString(buf, len));
			}
			Gl.glDeleteShader(vs);
			Gl.glDeleteShader(fs);
			Gl.glUniformBlockBinding(p, Gl.glGetUniformBlockIndex(p, "uInstances"), 2);
			uViewProj = Gl.glGetUniformLocation(p, "uViewProj");
			uEyePos = Gl.glGetUniformLocation(p, "uEyePos");
			uTex = Gl.glGetUniformLocation(p, "uTex");
			uHalfTexel = Gl.glGetUniformLocation(p, "uHalfTexel");
			uBrightness = Gl.glGetUniformLocation(p, "uBrightness");
			uLightDir = Gl.glGetUniformLocation(p, "uLightDir");
			uAmbient = Gl.glGetUniformLocation(p, "uAmbient");
			uDiffuse = Gl.glGetUniformLocation(p, "uDiffuse");
			uLightModel = Gl.glGetUniformLocation(p, "uLightModel");
			uIsFog = Gl.glGetUniformLocation(p, "uIsFog");
			uFogStart = Gl.glGetUniformLocation(p, "uFogStart");
			uFogEnd = Gl.glGetUniformLocation(p, "uFogEnd");
			uFogColor = Gl.glGetUniformLocation(p, "uFogColor");
			uFogDensity = Gl.glGetUniformLocation(p, "uFogDensity");
			uFogIsLinear = Gl.glGetUniformLocation(p, "uFogIsLinear");
			uGamma = Gl.glGetUniformLocation(p, "uGamma");
			uBlend = Gl.glGetUniformLocation(p, "uBlend");
			log("shaders built");
			return p;
		}

		private static uint Compile(int type, string source, Action<string> log)
		{
			uint s = Gl.glCreateShader(type);
			IntPtr text = System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi(source);
			try
			{
				Gl.glShaderSource(s, 1, new[] { text }, null);
			}
			finally
			{
				System.Runtime.InteropServices.Marshal.FreeHGlobal(text);
			}
			Gl.glCompileShader(s);
			Gl.glGetShaderiv(s, Gl.CompileStatus, out int ok);
			if (ok == 0)
			{
				byte* buf = stackalloc byte[4096];
				Gl.glGetShaderInfoLog(s, 4096, out int len, buf);
				throw new InvalidOperationException((type == Gl.VertexShader ? "vertex" : "fragment") + " shader failed: " + System.Text.Encoding.UTF8.GetString(buf, len));
			}
			return s;
		}

		// As VrTexArray's shaders on the PC, in GLSL ES with both eyes at once; lit in the ride frame.
		private const string VertexSource = @"#version 300 es
#extension GL_OVR_multiview2 : require
layout(num_views = 2) in;
layout(location = 0) in vec3 iPosition;
layout(location = 1) in vec3 iNormal;
layout(location = 2) in vec2 iUv;
layout(location = 3) in vec4 iColor;
layout(location = 4) in vec4 iMaterial;
layout(location = 5) in vec4 iLayer;
layout(location = 6) in vec4 iEmission;
uniform mat4 uViewProj[2];
uniform vec3 uEyePos[2];
layout(std140) uniform uInstances { mat4 instances[256]; };
uniform vec3 uLightDir;
uniform vec3 uAmbient;
uniform vec3 uDiffuse;
uniform vec4 uLightModel;
out float oDist;
out vec2 oUv;
out vec4 oColor;
out vec4 oLight;
flat out vec4 oLayer;
out float oOpacity;
void main()
{
	mat4 mv = instances[gl_InstanceID];
	oOpacity = iMaterial.a;
	vec4 p = mv * vec4(iPosition.x, iPosition.y, -iPosition.z, 1.0);
	gl_Position = uViewProj[gl_ViewID_OVR] * p;
	oDist = length(p.xyz - uEyePos[gl_ViewID_OVR]);
	vec3 n = mat3(mv) * vec3(iNormal.x, iNormal.y, -iNormal.z);
	float l2 = dot(n, n);
	n = l2 < 1e-10 ? vec3(0.0, 1.0, 0.0) : n * inversesqrt(l2);
	float nDotVP = max(0.0, dot(n, uLightDir));
	int flags = int(iLayer.w + 0.5);
	vec4 scene = (flags & 1) != 0 ? vec4(iEmission.rgb, 1.0) + iMaterial * uLightModel : uLightModel;
	oLight = (flags & 4) != 0 ? iMaterial : clamp(scene + vec4(uAmbient, 1.0) * iMaterial + vec4(uDiffuse, 1.0) * nDotVP * iMaterial, 0.0, 1.0);
	oUv = iUv;
	oColor = iColor;
	oLayer = iLayer;
}";

		private const string FragmentSource = @"#version 300 es
precision highp float;
precision highp sampler2DArray;
in float oDist;
in vec2 oUv;
in vec4 oColor;
in vec4 oLight;
flat in vec4 oLayer;
in float oOpacity;
uniform bool uBlend;
uniform sampler2DArray uTex;
uniform float uHalfTexel;
uniform float uBrightness;
uniform bool uIsFog;
uniform float uFogStart;
uniform float uFogEnd;
uniform vec3 uFogColor;
uniform float uFogDensity;
uniform bool uFogIsLinear;
uniform bool uGamma;
out vec4 fragColor;
void main()
{
	vec2 uv = oUv;
	if (oLayer.y < 0.5) uv.x = clamp(uv.x, uHalfTexel, 1.0 - uHalfTexel);
	if (oLayer.z < 0.5) uv.y = clamp(uv.y, uHalfTexel, 1.0 - uHalfTexel);
	vec4 c = vec4(oColor.rgb, 1.0) * texture(uTex, vec3(uv, oLayer.x));
	c.a *= oOpacity;
	int flags = int(oLayer.w + 0.5);
	bool plain = (flags & 5) == 0;
	if (plain) c.a *= oLight.a; else c *= oLight;
	if (uBlend)
	{
		if (c.a < 0.004) discard;
	}
	else
	{
		if (c.a < (flags >= 256 ? 0.99 : 0.5)) discard; // (256: glass, whose rest is blended afterwards)
		c.a = 1.0;
	}
	if (plain) c.rgb *= uBrightness * oLight.rgb;
	float f = 1.0;
	if (uIsFog)
	{
		f = uFogIsLinear ? clamp((uFogEnd - oDist) / (uFogEnd - uFogStart), 0.0, 1.0) : exp(-pow(uFogDensity * oDist, 2.0));
	}
	vec3 o = mix(uFogColor, c.rgb, f);
	if (uGamma) o = pow(o, vec3(2.2));
	fragColor = vec4(o, c.a);
}";
	}

	/// <summary>The ride frame in GL world (OpenBVE's world with z flipped): origin and right / up / forward.</summary>
	internal struct RideFrame
	{
		internal double Ox, Oy, Oz, Rx, Ry, Rz, Ux, Uy, Uz, Fx, Fy, Fz;

		/// <summary>From a pack track point (OpenBVE's world), raised by height above the rail.</summary>
		internal static RideFrame At(PackTrackPoint t, double height, double side)
		{
			RideFrame f = new RideFrame
			{
				Fx = t.DirX, Fy = t.DirY, Fz = -t.DirZ,
				Ux = t.UpX, Uy = t.UpY, Uz = -t.UpZ
			};
			// right = forward x up (right-handed)
			f.Rx = f.Fy * f.Uz - f.Fz * f.Uy;
			f.Ry = f.Fz * f.Ux - f.Fx * f.Uz;
			f.Rz = f.Fx * f.Uy - f.Fy * f.Ux;
			double rn = Math.Sqrt(f.Rx * f.Rx + f.Ry * f.Ry + f.Rz * f.Rz);
			if (rn > 0) { f.Rx /= rn; f.Ry /= rn; f.Rz /= rn; }
			f.Ox = t.X + f.Ux * height + f.Rx * side;
			f.Oy = t.Y + f.Uy * height + f.Ry * side;
			f.Oz = -t.Z + f.Uz * height + f.Rz * side;
			return f;
		}

		/// <summary>GL world to the ride frame, as a row-vector matrix (16 doubles, row by row).</summary>
		internal double[] WorldToLocal()
		{
			return new[]
			{
				Rx, Ux, -Fx, 0,
				Ry, Uy, -Fy, 0,
				Rz, Uz, -Fz, 0,
				-(Ox * Rx + Oy * Ry + Oz * Rz), -(Ox * Ux + Oy * Uy + Oz * Uz), Ox * Fx + Oy * Fy + Oz * Fz, 1
			};
		}
	}

	/// <summary>One eye: its pose in the ride frame (OpenXR's local space) and its field of view.</summary>
	internal struct EyeView
	{
		internal float Px, Py, Pz, Qx, Qy, Qz, Qw;
		internal float TanLeft, TanRight, TanUp, TanDown;

		/// <summary>Whether a sphere (ride frame) can be in this eye's view (and within far).</summary>
		internal bool Sees(double x, double y, double z, double r, double far)
		{
			double dx = x - Px, dy = y - Py, dz = z - Pz;
			if (far > 0 && Math.Sqrt(dx * dx + dy * dy + dz * dz) - r > far) return false;
			// into eye space: rotate by the conjugate of the eye's orientation
			Rotate(-Qx, -Qy, -Qz, Qw, ref dx, ref dy, ref dz);
			double ahead = -dz;
			if (ahead < -r) return false;
			return dx <= ahead * TanRight + r * Math.Sqrt(1 + TanRight * TanRight)
				&& dx >= ahead * TanLeft - r * Math.Sqrt(1 + TanLeft * TanLeft)
				&& dy <= ahead * TanUp + r * Math.Sqrt(1 + TanUp * TanUp)
				&& dy >= ahead * TanDown - r * Math.Sqrt(1 + TanDown * TanDown);
		}

		internal static void Rotate(double qx, double qy, double qz, double qw, ref double x, ref double y, ref double z)
		{
			// v' = v + 2w(q x v) + 2 q x (q x v)
			double tx = 2 * (qy * z - qz * y), ty = 2 * (qz * x - qx * z), tz = 2 * (qx * y - qy * x);
			double nx = x + qw * tx + (qy * tz - qz * ty);
			double ny = y + qw * ty + (qz * tx - qx * tz);
			double nz = z + qw * tz + (qx * ty - qy * tx);
			x = nx; y = ny; z = nz;
		}

		/// <summary>Projection x view, column-major, as glUniformMatrix4fv wants.</summary>
		internal unsafe void ViewProjection(float* m, float near, float far)
		{
			// view: the inverse of the eye pose; its rotation part is the conjugate quaternion's matrix
			double x = -Qx, y = -Qy, z = -Qz, w = Qw;
			double[] r =
			{
				1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w),
				2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w),
				2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)
			};
			double tx = -(r[0] * Px + r[1] * Py + r[2] * Pz), ty = -(r[3] * Px + r[4] * Py + r[5] * Pz), tz = -(r[6] * Px + r[7] * Py + r[8] * Pz);
			double[] view =
			{
				r[0], r[3], r[6], 0,
				r[1], r[4], r[7], 0,
				r[2], r[5], r[8], 0,
				tx, ty, tz, 1
			}; // column-major
			double wdt = TanRight - TanLeft, hgt = TanUp - TanDown;
			double[] proj =
			{
				2 / wdt, 0, 0, 0,
				0, 2 / hgt, 0, 0,
				(TanRight + TanLeft) / wdt, (TanUp + TanDown) / hgt, -(far + near) / (far - near), -1,
				0, 0, -2 * far * near / (far - near), 0
			}; // column-major
			for (int c = 0; c < 4; c++)
			{
				for (int row = 0; row < 4; row++)
				{
					double s = 0;
					for (int k = 0; k < 4; k++) s += proj[4 * k + row] * view[4 * c + k];
					m[4 * c + row] = (float)s;
				}
			}
		}
	}
}
