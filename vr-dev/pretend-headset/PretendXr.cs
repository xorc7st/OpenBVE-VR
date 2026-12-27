// A pretend headset for testing OpenBVE VR's headset code with no headset (DESIGN-LOG §17.44).
// Built by make.sh into an openxr_loader.dll that stands in for the real one in a COPY of the game's folder. It answers
// every OpenXR call the game makes: a head and two hands that go where the game's stress mode (VrStress.cs) puts them, one
// set of pictures per eye, frames paced like a headset's, and on request the things a real one does at bad moments (taken
// off, put back on, its session stopped, lost, or its software gone without a word). It also keeps the rules: a call out of
// turn, a bad pose, a picture not handed back or something not cleaned up is counted and written to its log.
//
// Environment: PRETEND_SIZE=2080x2096 (each eye), PRETEND_HZ=72 (0 = no waiting), PRETEND_API=opengl | d3d11 | both,
//              PRETEND_NOHEADSET=1 (the software is there, the headset isn't), PRETEND_LOG=file,
//              PRETEND_CONTROLLER=touch | index | vive | wmr | odyssey | g2 | cosmos | focus3 | pico4 | simple (in the hands),
//              PRETEND_SHOTS=folder;3 (every 3 s, what both eyes get, side by side at half size; OpenGL only)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static unsafe class PretendXr
{
	// ---- results (openxr.h) ----
	private const int Ok = 0, TimeoutExpired = 1, EventUnavailable = 4, NotFocused = 8, FrameDiscarded = 9;
	private const int Validation = -1, RuntimeFailure = -2, SizeInsufficient = -11, HandleInvalid = -12, InstanceLost = -13, SessionRunning = -14,
		SessionNotRunning = -16, SessionLost = -17, SystemInvalid = -18, PathInvalid = -19, LayerInvalid = -23, RectInvalid = -25,
		FormatUnsupported = -26, TypeMismatch = -27, SessionNotReady = -28, SessionNotStopping = -29, FormFactorUnavailable = -35,
		CallOrder = -37, PoseInvalid = -39, FunctionUnsupported = -7, PathUnsupported = -22;
	private const int Idle = 1, Ready = 2, Synchronized = 3, Visible = 4, Focused = 5, Stopping = 6, LossPending = 7, Exiting = 8;

	// ---- set up from the environment ----
	private static int width, height;
	private static readonly double hz;
	private static readonly string api, logFile;
	private static readonly bool noHeadset;
	private static readonly object gate = new object();
	private static readonly Stopwatch clock = Stopwatch.StartNew();
	private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

	static PretendXr()
	{
		string size = Environment.GetEnvironmentVariable("PRETEND_SIZE") ?? "2080x2096";
		string[] p = size.Split('x');
		width = p.Length == 2 && int.TryParse(p[0], out int w) ? w : 2080;
		height = p.Length == 2 && int.TryParse(p[1], out int h) ? h : 2096;
		hz = double.TryParse(Environment.GetEnvironmentVariable("PRETEND_HZ") ?? "72", NumberStyles.Float, Inv, out double z) ? z : 72.0;
		api = (Environment.GetEnvironmentVariable("PRETEND_API") ?? "both").ToLowerInvariant();
		noHeadset = Environment.GetEnvironmentVariable("PRETEND_NOHEADSET") == "1";
		string[] s = (Environment.GetEnvironmentVariable("PRETEND_SHOTS") ?? "").Split(';');
		shots = s[0];
		shotEvery = s.Length > 1 && double.TryParse(s[1], NumberStyles.Float, Inv, out double every) ? every : 3.0;
		if (shots != "") Directory.CreateDirectory(shots);
		logFile = Environment.GetEnvironmentVariable("PRETEND_LOG") ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pretend-headset.log");
		try { File.WriteAllText(logFile, ""); } catch (IOException) { }
		Log(string.Format(Inv, "pretend headset: eyes {0}x{1}, {2} Hz, {3}.", width, height, hz, api));
	}

	private static void Log(string text)
	{
		try { File.AppendAllText(logFile, DateTime.Now.ToString("HH:mm:ss.fff", Inv) + "  " + text + Environment.NewLine); } catch (IOException) { }
	}

	// ---- rule breaks ----
	private static readonly Dictionary<string, int> broken = new Dictionary<string, int>();
	private static long ruleBreaks;

	private static int Broken(string rule, int result)
	{
		ruleBreaks++;
		broken.TryGetValue(rule, out int n);
		broken[rule] = n + 1;
		if (n < 3 || n == 100 || n == 10000) Log("RULE BROKEN (" + (n + 1) + "x): " + rule);
		return result;
	}

	// ---- failures on demand ----
	private static readonly Dictionary<string, int[]> fail = new Dictionary<string, int[]>();
	private static bool dead;

	/// <summary>What this call should return instead of doing its job (null: carry on).</summary>
	private static int? Fails(string call)
	{
		if (dead) return InstanceLost;
		if (fail.Count > 0 && fail.TryGetValue(call, out int[] f) && f[1] > 0)
		{
			f[1]--;
			return f[0];
		}
		return null;
	}

	// ---- handles ----
	private sealed class Thing
	{
		internal string Kind, Name;
		internal ulong Parent;
		internal int Type;                 // an action's type
		internal bool Hand, Aim;           // an action space's pose
		internal int Side;
		internal uint[] Images;            // a swapchain's OpenGL pictures
		internal IntPtr[] Textures;        // or Direct3D ones
		internal int Next, Held = -1;
		internal bool Waited;
		internal long Released = -1;       // the frame it was last handed back in
	}
	private static readonly Dictionary<ulong, Thing> things = new Dictionary<ulong, Thing>();
	private static ulong lastHandle = 0x1000;

	private static ulong Add(Thing t)
	{
		things[++lastHandle] = t;
		return lastHandle;
	}

	private static Thing Get(ulong handle, string kind, string call)
	{
		if (things.TryGetValue(handle, out Thing t) && t.Kind == kind) return t;
		Broken(call + " with " + (handle == 0 ? "no " : "an unknown or destroyed ") + kind, 0);
		return null;
	}

	private static readonly Dictionary<string, ulong> pathIds = new Dictionary<string, ulong>();
	private static readonly List<string> paths = new List<string> { "" };

	// ---- the session ----
	private static int state;
	private static bool running, exitAfterEnd, attached;
	private static bool notWorn; // the next sessions start with the headset off (event 13), until it's put on (event 1)
	private static long waits, begins, ends, framesDrawn, framesAgain, framesEmpty, lateFrames, haptics;
	private static bool frameOpen;
	private static double nextFrame;
	private static IntPtr d3dDevice;
	private static readonly Queue<byte[]> events = new Queue<byte[]>();

	private static void Queue(int type, ulong session, int value, bool withState, long time = 0)
	{
		byte[] e = new byte[96];
		fixed (byte* b = e)
		{
			*(int*)b = type;
			*(ulong*)(b + 16) = session;
			if (withState) *(int*)(b + 24) = value;
			*(long*)(b + 32) = time != 0 ? time : Now();
		}
		events.Enqueue(e);
	}

	private static ulong theSession;
	private static void State(int s)
	{
		state = s;
		Queue(18, theSession, s, true);
		Log("state " + new[] { "UNKNOWN", "IDLE", "READY", "SYNCHRONIZED", "VISIBLE", "FOCUSED", "STOPPING", "LOSS_PENDING", "EXITING" }[s]);
	}

	private static long Now() => (long)(clock.Elapsed.TotalSeconds * 1e9) + 1000000000L;

	// ---- where the play space is in the room ----

	// Re-centring moves the play space: from a moment after the event on (its changeTime), its origin is where the head was then,
	// turned as the head was but level. 3 numbers for the place, 4 for the turn (x y z w), in the room.
	private static double[] origin = { 0, 0, 0, 0, 0, 0, 1 }, nextOrigin;
	private static long originAt;

	private static void Recentre()
	{
		double x = head[3], y = head[4], z = head[5], w = head[6];
		double yaw = Math.Atan2(2 * (x * z + w * y), 1 - 2 * (x * x + y * y));
		nextOrigin = new[] { head[0], head[1], head[2], 0.0, Math.Sin(0.5 * yaw), 0.0, Math.Cos(0.5 * yaw) };
		originAt = Now() + 30000000;
		Queue(40, theSession, 2, true, originAt);
	}

	/// <summary>A pose of the room as the play space has it at this time.</summary>
	private static double[] InSpace(double[] p, long time)
	{
		if (nextOrigin != null && time >= originAt)
		{
			origin = nextOrigin;
			nextOrigin = null;
			Log(string.Format(Inv, "the play space is where the head was: {0:0.00}, {1:0.00}, {2:0.00}.", origin[0], origin[1], origin[2]));
		}
		double s = origin[4], c = origin[6], sin = 2 * s * c, cos = c * c - s * s;
		double dx = p[0] - origin[0], dy = p[1] - origin[1], dz = p[2] - origin[2];
		return new[]
		{
			dx * cos - dz * sin, dy, dx * sin + dz * cos,
			c * p[3] - s * p[5], c * p[4] - s * p[6], c * p[5] + s * p[3], c * p[6] + s * p[4]
		};
	}

	// ---- the head and the hands, in the room ----
	private sealed class HandState
	{
		internal bool Active = true, PoseValid = true, AimValid = true, TriggerTouch, ThumbTouch, Primary, Secondary, StickClick, Menu;
		internal readonly double[] Grip = { 0, 0, 0, 0, 0, 0, 1 }, Aim = { 0, 0, 0, 0, 0, 0, 1 };
		internal float Squeeze, Trigger, StickX, StickY;
	}
	private static readonly double[] head = { 0, 1.15, 0, 0, 0, 0, 1 };
	private static bool headValid = true, headPlaced = true;
	private static readonly HandState[] hands = { new HandState(), new HandState() };

	// ---- OpenGL and Direct3D, for the eyes' pictures ----
	[DllImport("opengl32.dll")] private static extern void glGenTextures(int n, uint* textures);
	[DllImport("opengl32.dll")] private static extern void glDeleteTextures(int n, uint* textures);
	[DllImport("opengl32.dll")] private static extern void glBindTexture(uint target, uint texture);
	[DllImport("opengl32.dll")] private static extern void glGetIntegerv(uint what, int* value);
	[DllImport("opengl32.dll")] private static extern void glTexParameteri(uint target, uint name, int value);
	[DllImport("opengl32.dll")] private static extern void glTexImage2D(uint target, int level, int format, int w, int h, int border, uint from, uint type, IntPtr pixels);
	[DllImport("opengl32.dll")] private static extern uint glGetError();
	[UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateTexture2DFn(IntPtr self, uint* desc, IntPtr initial, out IntPtr texture);
	[UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ReleaseFn(IntPtr self);

	private static T Method<T>(IntPtr com, int index) => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(com), index * IntPtr.Size));

	// ==== instance ====

	private static string[] Extensions()
	{
		List<string> e = new List<string>();
		if (api != "d3d11") e.Add("XR_KHR_opengl_enable");
		if (api != "opengl") e.Add("XR_KHR_D3D11_enable");
		foreach (Controller c in controllers) if (c.Extension != null) e.Add(c.Extension);
		return e.ToArray();
	}

	public static int xrEnumerateInstanceExtensionProperties(IntPtr layer, uint capacity, IntPtr count, IntPtr properties)
	{
		string[] e = Extensions();
		*(uint*)count = (uint)e.Length;
		if (capacity == 0) return Ok;
		if (capacity < e.Length) return SizeInsufficient;
		for (int i = 0; i < e.Length; i++)
		{
			byte* p = (byte*)properties + i * 152; // type 4, pad 4, next 8, name 128, version 4, pad 4
			if (*(int*)p != 2) Broken("extension properties without their type", 0);
			Text(p + 16, 128, e[i]);
			*(uint*)(p + 144) = 1;
		}
		return Ok;
	}

	private static void Text(byte* to, int max, string s)
	{
		byte[] b = Encoding.UTF8.GetBytes(s);
		int n = Math.Min(b.Length, max - 1);
		for (int i = 0; i < n; i++) to[i] = b[i];
		to[n] = 0;
	}

	public static int xrCreateInstance(IntPtr info, IntPtr instance)
	{
		int? f = Fails("xrCreateInstance");
		if (f != null) return f.Value;
		*(ulong*)instance = Add(new Thing { Kind = "instance" });
		return Ok;
	}

	public static int xrDestroyInstance(ulong instance)
	{
		if (Get(instance, "instance", "xrDestroyInstance") == null) return HandleInvalid;
		things.Remove(instance);
		if (things.Count > 0)
		{
			Dictionary<string, int> left = new Dictionary<string, int>();
			foreach (Thing t in things.Values) { left.TryGetValue(t.Kind, out int n); left[t.Kind] = n + 1; }
			foreach (KeyValuePair<string, int> k in left)
			{
				if (k.Key != "action") Broken("the instance was destroyed with " + k.Value + " " + k.Key + "(s) left over", 0);
			}
			things.Clear();
		}
		Summary();
		return Ok;
	}

	private static void Summary()
	{
		Log(string.Format(Inv, "frames: {0} waited for, {1} begun, {2} ended ({3} with a picture, {8} of them with the one before, {4} without), {5} late; {6} buzzes; rules broken {7}.",
			waits, begins, ends, framesDrawn, framesEmpty, lateFrames, haptics, ruleBreaks, framesAgain));
		foreach (KeyValuePair<string, int> k in broken) Log("  " + k.Value + "x " + k.Key);
	}

	public static int xrGetInstanceProperties(ulong instance, IntPtr properties)
	{
		*(ulong*)((byte*)properties + 16) = (1UL << 48) | (2UL << 32) | 3;
		Text((byte*)properties + 24, 128, "Pretend headset");
		return Ok;
	}

	[UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int Requirements(ulong instance, ulong system, IntPtr requirements);
	private static readonly Requirements glRequirements = GlRequirements, d3dRequirements = D3DRequirements;
	private static int GlRequirements(ulong instance, ulong system, IntPtr r)
	{
		*(ulong*)((byte*)r + 16) = 4UL << 48;
		*(ulong*)((byte*)r + 24) = (4UL << 48) | (6UL << 32);
		return Ok;
	}
	private static int D3DRequirements(ulong instance, ulong system, IntPtr r)
	{
		*(long*)((byte*)r + 16) = 0; // the default adapter
		*(int*)((byte*)r + 24) = 0xb000;
		return Ok;
	}

	public static int xrGetInstanceProcAddr(ulong instance, IntPtr name, IntPtr function)
	{
		string n = Marshal.PtrToStringAnsi(name);
		*(IntPtr*)function = n == "xrGetOpenGLGraphicsRequirementsKHR" ? Native(glRequirements) : n == "xrGetD3D11GraphicsRequirementsKHR" ? Native(d3dRequirements) : IntPtr.Zero;
		return *(IntPtr*)function == IntPtr.Zero ? FunctionUnsupported : Ok;
	}

	[DllImport("kernel32.dll")] private static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint type, uint protect);

	/// <summary>A plain function pointer to one of ours: a jump in memory of its own (mov rax, address; jmp rax). .NET knows a
	/// delegate's own pointer again when it gets it back, and refuses to call it as the game's kind of delegate.</summary>
	private static IntPtr Native(Requirements f)
	{
		byte* m = (byte*)VirtualAlloc(IntPtr.Zero, (UIntPtr)16, 0x3000, 0x40);
		m[0] = 0x48; m[1] = 0xB8;
		*(long*)(m + 2) = Marshal.GetFunctionPointerForDelegate(f).ToInt64();
		m[10] = 0xFF; m[11] = 0xE0;
		return (IntPtr)m;
	}

	public static int xrResultToString(ulong instance, int result, IntPtr buffer)
	{
		string s = result == InstanceLost ? "XR_ERROR_INSTANCE_LOST" : result == SessionLost ? "XR_ERROR_SESSION_LOST" : result == RuntimeFailure ? "XR_ERROR_RUNTIME_FAILURE" :
			result == CallOrder ? "XR_ERROR_CALL_ORDER_INVALID" : result == SessionNotRunning ? "XR_ERROR_SESSION_NOT_RUNNING" : result == PoseInvalid ? "XR_ERROR_POSE_INVALID" :
			"XR_RESULT_" + result.ToString(Inv);
		Text((byte*)buffer, 64, s);
		return Ok;
	}

	public static int xrGetSystem(ulong instance, IntPtr info, IntPtr system)
	{
		*(ulong*)system = 1;
		return noHeadset ? FormFactorUnavailable : Fails("xrGetSystem") ?? Ok;
	}

	public static int xrGetSystemProperties(ulong instance, ulong system, IntPtr properties)
	{
		// type 4, pad 4, next 8, id 8, vendor 4, name 256
		Text((byte*)properties + 28, 256, "Pretend Quest 2");
		return Ok;
	}

	public static int xrEnumerateViewConfigurationViews(ulong instance, ulong system, int kind, uint capacity, IntPtr count, IntPtr views)
	{
		*(uint*)count = 2;
		if (capacity == 0) return Ok;
		for (int i = 0; i < 2; i++)
		{
			uint* v = (uint*)((byte*)views + i * 40 + 16);
			v[0] = (uint)width; v[1] = 8192; v[2] = (uint)height; v[3] = 8192; v[4] = 1; v[5] = 1;
		}
		return Ok;
	}

	// ==== session ====

	public static int xrCreateSession(ulong instance, IntPtr info, IntPtr session)
	{
		int? f = Fails("xrCreateSession");
		if (f != null) return f.Value;
		byte* binding = *(byte**)((byte*)info + 8);
		if (binding == null) return Broken("a session without a graphics binding", Validation);
		d3dDevice = *(int*)binding == 1000027000 ? *(IntPtr*)(binding + 16) : IntPtr.Zero;
		theSession = Add(new Thing { Kind = "session", Parent = instance });
		*(ulong*)session = theSession;
		running = attached = frameOpen = false;
		waits = begins = ends = 0;
		State(Idle);
		State(Ready);
		return Ok;
	}

	public static int xrDestroySession(ulong session)
	{
		if (Get(session, "session", "xrDestroySession") == null) return HandleInvalid;
		things.Remove(session); // (allowed in any state)
		running = frameOpen = false;
		state = 0;
		return Ok;
	}

	public static int xrBeginSession(ulong session, IntPtr info)
	{
		int? f = Fails("xrBeginSession");
		if (f != null) return f.Value;
		if (Get(session, "session", "xrBeginSession") == null) return HandleInvalid;
		if (running) return Broken("xrBeginSession while it is running", SessionRunning);
		if (state != Ready) return Broken("xrBeginSession before READY", SessionNotReady);
		running = true;
		frameOpen = false;
		State(Synchronized);
		if (notWorn) return Ok;
		State(Visible);
		State(Focused);
		return Ok;
	}

	public static int xrEndSession(ulong session)
	{
		if (Get(session, "session", "xrEndSession") == null) return HandleInvalid;
		if (!running) return Broken("xrEndSession when it isn't running", SessionNotRunning);
		if (state != Stopping) return Broken("xrEndSession before STOPPING", SessionNotStopping);
		running = false;
		State(Idle);
		if (exitAfterEnd) State(Exiting);
		return Ok;
	}

	public static int xrCreateReferenceSpace(ulong session, IntPtr info, IntPtr space)
	{
		if (Get(session, "session", "xrCreateReferenceSpace") == null) return HandleInvalid;
		*(ulong*)space = Add(new Thing { Kind = "space", Parent = session });
		return Ok;
	}

	public static int xrDestroySpace(ulong space)
	{
		if (Get(space, "space", "xrDestroySpace") == null) return HandleInvalid;
		things.Remove(space);
		return Ok;
	}

	// ==== the eyes' pictures ====

	public static int xrEnumerateSwapchainFormats(ulong session, uint capacity, IntPtr count, IntPtr formats)
	{
		long[] have = d3dDevice != IntPtr.Zero ? new long[] { 29, 28 } : new long[] { 0x8C43, 0x8058 };
		*(uint*)count = (uint)have.Length;
		for (int i = 0; i < Math.Min(capacity, have.Length); i++) ((long*)formats)[i] = have[i];
		return Ok;
	}

	public static int xrCreateSwapchain(ulong session, IntPtr info, IntPtr swapchain)
	{
		int? f = Fails("xrCreateSwapchain");
		if (f != null) return f.Value;
		if (Get(session, "session", "xrCreateSwapchain") == null) return HandleInvalid;
		byte* p = (byte*)info;
		long format = *(long*)(p + 32);
		int w = *(int*)(p + 44), h = *(int*)(p + 48);
		Thing t = new Thing { Kind = "swapchain", Parent = session };
		if (d3dDevice != IntPtr.Zero)
		{
			t.Textures = new IntPtr[3];
			uint* d = stackalloc uint[11];
			d[0] = (uint)w; d[1] = (uint)h; d[2] = 1; d[3] = 1; d[4] = (uint)format; d[5] = 1; d[6] = 0; d[7] = 0; d[8] = 0x28; d[9] = 0; d[10] = 0;
			for (int i = 0; i < 3; i++)
			{
				if (Method<CreateTexture2DFn>(d3dDevice, 5)(d3dDevice, d, IntPtr.Zero, out t.Textures[i]) < 0) return RuntimeFailure;
			}
		}
		else
		{
			t.Images = new uint[3];
			int was;
			glGetIntegerv(0x8069, &was);
			fixed (uint* g = t.Images) glGenTextures(3, g);
			foreach (uint g in t.Images)
			{
				glBindTexture(0x0DE1, g);
				glTexParameteri(0x0DE1, 0x2801, 0x2601);
				glTexParameteri(0x0DE1, 0x2800, 0x2601);
				glTexImage2D(0x0DE1, 0, (int)format, w, h, 0, 0x1908, 0x1401, IntPtr.Zero);
			}
			glBindTexture(0x0DE1, (uint)was);
			uint e = glGetError();
			if (e != 0) Log("OpenGL error 0x" + e.ToString("X") + " making the eye pictures (or before)");
		}
		*(ulong*)swapchain = Add(t);
		return Ok;
	}

	public static int xrDestroySwapchain(ulong swapchain)
	{
		Thing t = Get(swapchain, "swapchain", "xrDestroySwapchain");
		if (t == null) return HandleInvalid;
		if (t.Images != null) fixed (uint* g = t.Images) glDeleteTextures(t.Images.Length, g);
		if (t.Textures != null) foreach (IntPtr x in t.Textures) if (x != IntPtr.Zero) Method<ReleaseFn>(x, 2)(x);
		things.Remove(swapchain);
		return Ok;
	}

	public static int xrEnumerateSwapchainImages(ulong swapchain, uint capacity, IntPtr count, IntPtr images)
	{
		Thing t = Get(swapchain, "swapchain", "xrEnumerateSwapchainImages");
		if (t == null) return HandleInvalid;
		*(uint*)count = 3;
		for (int i = 0; i < Math.Min(capacity, 3u); i++)
		{
			byte* p = (byte*)images + i * 24;
			if (t.Images != null) *(uint*)(p + 16) = t.Images[i];
			else *(IntPtr*)(p + 16) = t.Textures[i];
		}
		return Ok;
	}

	public static int xrAcquireSwapchainImage(ulong swapchain, IntPtr info, IntPtr index)
	{
		int? f = Fails("xrAcquireSwapchainImage");
		if (f != null) return f.Value;
		Thing t = Get(swapchain, "swapchain", "xrAcquireSwapchainImage");
		if (t == null) return HandleInvalid;
		if (t.Held >= 0) return Broken("an eye's picture was asked for again before the last one was handed back", CallOrder);
		t.Held = t.Next;
		t.Next = (t.Next + 1) % 3;
		t.Waited = false;
		*(uint*)index = (uint)t.Held;
		return Ok;
	}

	public static int xrWaitSwapchainImage(ulong swapchain, IntPtr info)
	{
		int? f = Fails("xrWaitSwapchainImage");
		if (f != null) return f.Value;
		Thing t = Get(swapchain, "swapchain", "xrWaitSwapchainImage");
		if (t == null) return HandleInvalid;
		if (t.Held < 0) return Broken("waiting for a picture nobody asked for", CallOrder);
		t.Waited = true;
		return Ok;
	}

	public static int xrReleaseSwapchainImage(ulong swapchain, IntPtr info)
	{
		int? f = Fails("xrReleaseSwapchainImage");
		if (f != null) return f.Value;
		Thing t = Get(swapchain, "swapchain", "xrReleaseSwapchainImage");
		if (t == null) return HandleInvalid;
		if (t.Held < 0 || !t.Waited) return Broken("a picture was handed back that wasn't taken and waited for", CallOrder);
		t.Held = -1;
		t.Released = begins;
		return Ok;
	}

	// ==== events and frames ====

	public static int xrPollEvent(ulong instance, IntPtr buffer)
	{
		if (dead) return InstanceLost;
		if (Get(instance, "instance", "xrPollEvent") == null) return HandleInvalid;
		if (*(int*)buffer != 16) Broken("xrPollEvent with a buffer that isn't marked as one", 0);
		if (events.Count == 0) return EventUnavailable;
		byte[] e = events.Dequeue();
		Marshal.Copy(e, 0, buffer, e.Length);
		return Ok;
	}

	[DllImport("kernel32.dll")] private static extern IntPtr CreateWaitableTimerExW(IntPtr security, IntPtr name, uint flags, uint access);
	[DllImport("kernel32.dll")] private static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr done, IntPtr with, bool resume);
	[DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint ms);
	private static IntPtr timer;

	/// <summary>Sleeps this long to within a fraction of a millisecond (Thread.Sleep(1) can take 15).</summary>
	private static void Doze(double seconds)
	{
		if (timer == IntPtr.Zero) timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 2, 0x1F0003); // high resolution
		long due = -(long)(seconds * 1e7);
		if (timer != IntPtr.Zero && SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) WaitForSingleObject(timer, 1000);
		else Thread.Sleep(1);
	}

	public static int xrWaitFrame(ulong session, IntPtr info, IntPtr frame)
	{
		int? f = Fails("xrWaitFrame");
		if (f != null) return f.Value;
		if (Get(session, "session", "xrWaitFrame") == null) return HandleInvalid;
		if (!running) return Broken("xrWaitFrame when the session isn't running", SessionNotRunning);
		if (waits > begins) return Broken("xrWaitFrame twice without xrBeginFrame", CallOrder);
		waits++;
		double period = hz > 0 ? 1.0 / hz : 0.0;
		double now = clock.Elapsed.TotalSeconds;
		if (hz > 0)
		{
			if (nextFrame < now - period) // too late for the next one: on to the first that can still be made
			{
				if (nextFrame > 0) lateFrames++;
				nextFrame = Math.Ceiling(now / period) * period;
			}
			if (nextFrame - clock.Elapsed.TotalSeconds > 0.0015) Doze(nextFrame - clock.Elapsed.TotalSeconds - 0.001);
			while (clock.Elapsed.TotalSeconds < nextFrame) Thread.SpinWait(100);
			nextFrame += period;
		}
		byte* s = (byte*)frame;
		*(long*)(s + 16) = Now() + (long)(2 * (hz > 0 ? period : 1.0 / 72.0) * 1e9);
		*(long*)(s + 24) = (long)((hz > 0 ? period : 1.0 / 72.0) * 1e9);
		*(uint*)(s + 32) = state == Visible || state == Focused ? 1u : 0u;
		return Ok;
	}

	public static int xrBeginFrame(ulong session, IntPtr info)
	{
		int? f = Fails("xrBeginFrame");
		if (f != null) return f.Value;
		if (!running) return Broken("xrBeginFrame when the session isn't running", SessionNotRunning);
		if (begins >= waits) return Broken("xrBeginFrame without xrWaitFrame", CallOrder);
		begins++;
		if (frameOpen)
		{
			Broken("a frame was begun and never ended", 0);
			return FrameDiscarded;
		}
		frameOpen = true;
		return Ok;
	}

	private static bool Finite(float* v, int n)
	{
		for (int i = 0; i < n; i++) if (float.IsNaN(v[i]) || float.IsInfinity(v[i])) return false;
		return true;
	}

	// ---- pictures of what the eyes get ----
	[DllImport("opengl32.dll")] private static extern void glGetTexImage(uint target, int level, uint to, uint type, IntPtr pixels);
	private static readonly string shots;
	private static readonly double shotEvery;
	private static double nextShot;
	private static int shotsTaken;

	private static void Shoot(Thing[] eyes)
	{
		if (shots == "" || clock.Elapsed.TotalSeconds < nextShot || eyes[0].Images == null) return;
		int packing;
		glGetIntegerv(0x88ED, &packing);
		if (packing != 0) return; // (the game reads something back itself: the next frame will do)
		nextShot = clock.Elapsed.TotalSeconds + shotEvery;
		int was;
		glGetIntegerv(0x8069, &was);
		Bitmap[] whole = new Bitmap[2];
		for (int i = 0; i < 2; i++)
		{
			whole[i] = new Bitmap(width, height, PixelFormat.Format32bppRgb);
			BitmapData d = whole[i].LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
			glBindTexture(0x0DE1, eyes[i].Images[(eyes[i].Next + 2) % 3]); // the one handed back last
			glGetTexImage(0x0DE1, 0, 0x80E1, 0x1401, d.Scan0);
			whole[i].UnlockBits(d);
		}
		glBindTexture(0x0DE1, (uint)was);
		string file = Path.Combine(shots, (++shotsTaken).ToString("000", Inv) + "_" + DateTime.Now.ToString("HHmmss", Inv) + ".png");
		ThreadPool.QueueUserWorkItem(_ =>
		{
			using (Bitmap both = new Bitmap(width, height / 2, PixelFormat.Format24bppRgb))
			{
				using (Graphics g = Graphics.FromImage(both))
				{
					g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
					for (int i = 0; i < 2; i++)
					{
						whole[i].RotateFlip(RotateFlipType.RotateNoneFlipY); // (OpenGL's pictures start at the bottom)
						g.DrawImage(whole[i], i * width / 2, 0, width / 2, height / 2);
						whole[i].Dispose();
					}
				}
				both.Save(file, ImageFormat.Png);
			}
		});
	}

	public static int xrEndFrame(ulong session, IntPtr info)
	{
		int? f = Fails("xrEndFrame");
		if (f != null) { frameOpen = false; return f.Value; }
		if (!running) return Broken("xrEndFrame when the session isn't running", SessionNotRunning);
		if (!frameOpen) return Broken("xrEndFrame without xrBeginFrame", CallOrder);
		frameOpen = false;
		ends++;
		byte* e = (byte*)info;
		uint count = *(uint*)(e + 28);
		if (count == 0) { framesEmpty++; return Ok; }
		if (state != Visible && state != Focused) Broken("a picture was sent while the headset shows nothing", 0);
		byte* layer = **(byte***)(e + 32);
		if (*(int*)layer != 35) return Broken("a layer of a kind it doesn't know", LayerInvalid);
		if (Get(*(ulong*)(layer + 24), "space", "xrEndFrame") == null) return HandleInvalid;
		if (*(uint*)(layer + 32) != 2) return Broken("a layer without two eyes", Validation);
		byte* view = *(byte**)(layer + 40);
		Thing[] eyes = new Thing[2];
		for (int i = 0; i < 2; i++, view += 96)
		{
			float* pose = (float*)(view + 16), fov = (float*)(view + 44);
			double n = pose[0] * pose[0] + pose[1] * pose[1] + pose[2] * pose[2] + pose[3] * pose[3];
			if (!Finite(pose, 7) || Math.Abs(n - 1.0) > 0.02) return Broken("an eye with a bad pose", PoseInvalid);
			if (!Finite(fov, 4) || fov[0] >= fov[1] || fov[3] >= fov[2]) return Broken("an eye with a bad field of view", Validation);
			Thing t = Get(*(ulong*)(view + 64), "swapchain", "xrEndFrame");
			if (t == null) return HandleInvalid;
			eyes[i] = t;
			if (t.Held >= 0) return Broken("a frame was sent with an eye's picture not handed back", CallOrder);
			int* rect = (int*)(view + 72);
			if (rect[2] != width || rect[3] != height) return Broken("an eye with a bad rectangle", RectInvalid);
		}
		// (both eyes' last pictures once more, while the game is busy with something else, are right: an eye's alone isn't)
		if (eyes[0].Released == eyes[1].Released && eyes[0].Released >= 0 && eyes[0].Released < begins) framesAgain++;
		else if (eyes[0].Released != begins || eyes[1].Released != begins) Broken("a frame was sent with an eye's old picture", 0);
		framesDrawn++;
		Shoot(eyes);
		return Ok;
	}

	public static int xrLocateViews(ulong session, IntPtr info, IntPtr viewState, uint capacity, IntPtr count, IntPtr views)
	{
		int? f = Fails("xrLocateViews");
		if (f != null) return f.Value;
		*(uint*)count = 2;
		*(ulong*)((byte*)viewState + 16) = !headValid ? 0UL : headPlaced ? 15UL : 5UL;
		if (capacity < 2) return Ok;
		double[] head = InSpace(PretendXr.head, *(long*)((byte*)info + 24));
		for (int i = 0; i < 2; i++)
		{
			float* v = (float*)((byte*)views + i * 64 + 16);
			double x = head[3], y = head[4], z = head[5], w = head[6], side = i == 0 ? -0.0317 : 0.0317;
			// the eye's own right, in the play space
			double rx = 1 - 2 * (y * y + z * z), ry = 2 * (x * y + w * z), rz = 2 * (x * z - w * y);
			v[0] = (float)x; v[1] = (float)y; v[2] = (float)z; v[3] = (float)w;
			v[4] = (float)(head[0] + side * rx); v[5] = (float)(head[1] + side * ry); v[6] = (float)(head[2] + side * rz);
			if (!headPlaced) v[4] = v[5] = v[6] = 0f; // whatever was there
			v[7] = i == 0 ? -0.9424778f : -0.8028515f; v[8] = i == 0 ? 0.8028515f : 0.9424778f; v[9] = 0.7679449f; v[10] = -0.9599311f;
		}
		return Ok;
	}

	// ==== controllers ====

	/// <summary>A kind of controller: what the OpenXR specification says it has (L: and R: only in that hand).</summary>
	private sealed class Controller
	{
		internal string Name, Path, Extension;
		internal readonly HashSet<string> Inputs = new HashSet<string>();
		internal readonly HashSet<string> Bound = new HashSet<string>(); // "hand action"
	}

	private static Controller Kind(string name, string path, string extension, string inputs)
	{
		Controller c = new Controller { Name = name, Path = "/interaction_profiles/" + path, Extension = extension };
		foreach (string i in (inputs + " grip/pose aim/pose").Split(' '))
		{
			string input = i.StartsWith("L:") || i.StartsWith("R:") ? i.Substring(2) : i;
			if (!i.StartsWith("R:")) c.Inputs.Add("/user/hand/left/input/" + input);
			if (!i.StartsWith("L:")) c.Inputs.Add("/user/hand/right/input/" + input);
		}
		c.Inputs.Add("/user/hand/left/output/haptic");
		c.Inputs.Add("/user/hand/right/output/haptic");
		return c;
	}

	private const string Letters = " L:x/click L:y/click R:a/click R:b/click", Stick = " thumbstick thumbstick/x thumbstick/y thumbstick/click", Pad = " trackpad trackpad/x trackpad/y";
	private static readonly Controller[] controllers =
	{
		Kind("touch", "oculus/touch_controller", null, "squeeze/value trigger/value trigger/touch thumbstick/touch thumbrest/touch L:x/touch L:y/touch R:a/touch R:b/touch L:menu/click R:system/click" + Letters + Stick),
		Kind("index", "valve/index_controller", null, "system/click system/touch a/click a/touch b/click b/touch squeeze/value squeeze/force trigger/click trigger/value trigger/touch thumbstick/touch trackpad/force trackpad/touch" + Stick + Pad),
		Kind("vive", "htc/vive_controller", null, "system/click squeeze/click menu/click trigger/click trigger/value trackpad/click trackpad/touch" + Pad),
		Kind("wmr", "microsoft/motion_controller", null, "menu/click squeeze/click trigger/value trackpad/click trackpad/touch" + Stick + Pad),
		Kind("odyssey", "samsung/odyssey_controller", "XR_EXT_samsung_odyssey_controller", "menu/click squeeze/click trigger/value trackpad/click trackpad/touch" + Stick + Pad),
		Kind("g2", "hp/mixed_reality_controller", "XR_EXT_hp_mixed_reality_controller", "menu/click squeeze/value trigger/value" + Letters + Stick),
		Kind("cosmos", "htc/vive_cosmos_controller", "XR_HTC_vive_cosmos_controller_interaction", "L:menu/click R:system/click shoulder/click squeeze/click trigger/click trigger/value thumbstick/touch" + Letters + Stick),
		Kind("focus3", "htc/vive_focus3_controller", "XR_HTC_vive_focus3_controller_interaction", "L:menu/click R:system/click squeeze/click squeeze/touch squeeze/value trigger/click trigger/touch trigger/value thumbstick/touch thumbrest/touch" + Letters + Stick),
		Kind("pico4", "bytedance/pico4_controller", "XR_BD_controller_interaction", "L:menu/click system/click squeeze/click squeeze/value trigger/click trigger/touch trigger/value thumbstick/touch L:x/touch L:y/touch R:a/touch R:b/touch" + Letters + Stick),
		Kind("simple", "khr/simple_controller", null, "select/click menu/click"),
	};
	private static readonly string wanted = (Environment.GetEnvironmentVariable("PRETEND_CONTROLLER") ?? "touch").ToLowerInvariant();
	/// <summary>The one in the hands.</summary>
	private static readonly Controller held = Array.Find(controllers, c => c.Name == wanted) ?? controllers[0];

	/// <summary>An action works in this hand if it's bound to something this kind of controller has.</summary>
	private static bool Works(int side, string action) => held.Bound.Contains(side + " " + action);

	public static int xrStringToPath(ulong instance, IntPtr text, IntPtr path)
	{
		string s = Marshal.PtrToStringAnsi(text);
		if (string.IsNullOrEmpty(s) || s[0] != '/') return Broken("a bad path: " + s, PathInvalid);
		if (!pathIds.TryGetValue(s, out ulong id))
		{
			id = (ulong)paths.Count;
			paths.Add(s);
			pathIds[s] = id;
		}
		*(ulong*)path = id;
		return Ok;
	}

	public static int xrPathToString(ulong instance, ulong path, uint capacity, IntPtr count, IntPtr buffer)
	{
		string s = path < (ulong)paths.Count ? paths[(int)path] : "";
		*(uint*)count = (uint)s.Length + 1;
		if (capacity > 0) Text((byte*)buffer, (int)capacity, s);
		return Ok;
	}

	public static int xrCreateActionSet(ulong instance, IntPtr info, IntPtr set)
	{
		*(ulong*)set = Add(new Thing { Kind = "action set", Parent = instance });
		return Ok;
	}

	public static int xrDestroyActionSet(ulong set)
	{
		if (Get(set, "action set", "xrDestroyActionSet") == null) return HandleInvalid;
		things.Remove(set);
		List<ulong> gone = new List<ulong>();
		foreach (KeyValuePair<ulong, Thing> k in things) if (k.Value.Kind == "action" && k.Value.Parent == set) gone.Add(k.Key);
		foreach (ulong g in gone) things.Remove(g);
		return Ok;
	}

	public static int xrCreateAction(ulong set, IntPtr info, IntPtr action)
	{
		if (Get(set, "action set", "xrCreateAction") == null) return HandleInvalid;
		*(ulong*)action = Add(new Thing { Kind = "action", Parent = set, Name = Marshal.PtrToStringAnsi(info + 16), Type = *(int*)((byte*)info + 80) });
		return Ok;
	}

	public static int xrSuggestInteractionProfileBindings(ulong instance, IntPtr info)
	{
		if (attached) return Broken("bindings suggested after the actions were attached", -47);
		uint n = *(uint*)((byte*)info + 24);
		ulong* b = *(ulong**)((byte*)info + 32);
		ulong profile = *(ulong*)((byte*)info + 16);
		string path = profile < (ulong)paths.Count ? paths[(int)profile] : "";
		Controller kind = Array.Find(controllers, c => c.Path == path);
		if (kind == null) return Broken("bindings for a controller there isn't: " + path, PathUnsupported);
		List<string> bound = new List<string>();
		for (uint i = 0; i < n; i++)
		{
			Thing action = Get(b[2 * i], "action", "xrSuggestInteractionProfileBindings");
			if (action == null) return HandleInvalid;
			string input = b[2 * i + 1] < (ulong)paths.Count ? paths[(int)b[2 * i + 1]] : "";
			if (!kind.Inputs.Contains(input)) return Broken(action.Name + " bound to " + input + ", which the " + kind.Name + " controller hasn't got", PathUnsupported);
			bool pose = input.EndsWith("/pose"), haptic = input.EndsWith("/haptic"), two = input.EndsWith("/thumbstick") || input.EndsWith("/trackpad");
			if (pose != (action.Type == 4) || haptic != (action.Type == 100) || two != (action.Type == 3)) return Broken(action.Name + " bound to " + input + ", which is another kind of input", PathUnsupported);
			bound.Add((input.StartsWith("/user/hand/right") ? 1 : 0) + " " + action.Name);
		}
		kind.Bound.Clear();
		foreach (string s in bound) kind.Bound.Add(s);
		return Ok;
	}

	public static int xrAttachSessionActionSets(ulong session, IntPtr info)
	{
		attached = true;
		return Ok;
	}

	public static int xrCreateActionSpace(ulong session, IntPtr info, IntPtr space)
	{
		Thing a = Get(*(ulong*)((byte*)info + 16), "action", "xrCreateActionSpace");
		if (a == null) return HandleInvalid;
		ulong sub = *(ulong*)((byte*)info + 24);
		*(ulong*)space = Add(new Thing { Kind = "space", Parent = session, Hand = true, Aim = a.Name == "aim_pose", Side = Side(sub) });
		return Ok;
	}

	private static int Side(ulong path) => path < (ulong)paths.Count && paths[(int)path] == "/user/hand/right" ? 1 : 0;

	public static int xrSyncActions(ulong session, IntPtr info)
	{
		int? f = Fails("xrSyncActions");
		if (f != null) return f.Value;
		if (!attached) return Broken("actions read before they were attached", -46);
		return state == Focused ? Ok : NotFocused;
	}

	private static HandState Read(IntPtr info, int type, string call, out string name)
	{
		name = "";
		Thing a = Get(*(ulong*)((byte*)info + 16), "action", call);
		if (a == null) return null;
		if (a.Type != type) { Broken(call + " on " + a.Name + ", which isn't that kind", 0); return null; }
		name = a.Name;
		return hands[Side(*(ulong*)((byte*)info + 24))];
	}

	public static int xrGetActionStateBoolean(ulong session, IntPtr info, IntPtr result)
	{
		HandState h = Read(info, 1, "xrGetActionStateBoolean", out string n);
		if (h == null) return TypeMismatch;
		bool on = n == "trigger_touch" ? h.TriggerTouch : n == "thumb_touch" ? h.ThumbTouch : n == "primary" ? h.Primary : n == "secondary" ? h.Secondary :
			n == "stick_click" ? h.StickClick : n == "menu" && h.Menu;
		bool active = h.Active && state == Focused && Works(Array.IndexOf(hands, h), n);
		*(uint*)((byte*)result + 16) = active && on ? 1u : 0u;
		*(uint*)((byte*)result + 32) = active ? 1u : 0u;
		return Ok;
	}

	public static int xrGetActionStateFloat(ulong session, IntPtr info, IntPtr result)
	{
		HandState h = Read(info, 2, "xrGetActionStateFloat", out string n);
		if (h == null) return TypeMismatch;
		bool active = h.Active && state == Focused && Works(Array.IndexOf(hands, h), n);
		*(float*)((byte*)result + 16) = active ? (n == "grip" ? h.Squeeze : h.Trigger) : 0f;
		*(uint*)((byte*)result + 32) = active ? 1u : 0u;
		return Ok;
	}

	public static int xrGetActionStateVector2f(ulong session, IntPtr info, IntPtr result)
	{
		HandState h = Read(info, 3, "xrGetActionStateVector2f", out string n);
		if (h == null) return TypeMismatch;
		bool active = h.Active && state == Focused && Works(Array.IndexOf(hands, h), n);
		*(float*)((byte*)result + 16) = active ? h.StickX : 0f;
		*(float*)((byte*)result + 20) = active ? h.StickY : 0f;
		*(uint*)((byte*)result + 40) = active ? 1u : 0u;
		return Ok;
	}

	public static int xrGetActionStatePose(ulong session, IntPtr info, IntPtr result)
	{
		*(uint*)((byte*)result + 16) = 1;
		return Ok;
	}

	public static int xrLocateSpace(ulong space, ulong baseSpace, long time, IntPtr location)
	{
		int? f = Fails("xrLocateSpace");
		if (f != null) return f.Value;
		Thing t = Get(space, "space", "xrLocateSpace");
		if (t == null || Get(baseSpace, "space", "xrLocateSpace") == null) return HandleInvalid;
		if (time <= 0) return Broken("xrLocateSpace for no time", -30);
		HandState h = hands[t.Side];
		bool valid = h.Active && (t.Aim ? h.AimValid : h.PoseValid);
		*(ulong*)((byte*)location + 16) = valid ? 15UL : 0UL;
		double[] p = InSpace(t.Aim ? h.Aim : h.Grip, time);
		float* o = (float*)((byte*)location + 24);
		o[0] = (float)p[3]; o[1] = (float)p[4]; o[2] = (float)p[5]; o[3] = (float)p[6];
		o[4] = (float)p[0]; o[5] = (float)p[1]; o[6] = (float)p[2];
		return Ok;
	}

	public static int xrApplyHapticFeedback(ulong session, IntPtr info, IntPtr buzz)
	{
		haptics++;
		float amplitude = *(float*)((byte*)buzz + 28);
		long duration = *(long*)((byte*)buzz + 16);
		if (float.IsNaN(amplitude) || amplitude < 0 || amplitude > 1 || duration == 0 || duration < -1) return Broken("a buzz with a bad strength or length", Validation);
		return Ok;
	}

	public static int xrGetCurrentInteractionProfile(ulong session, ulong hand, IntPtr result)
	{
		pathIds.TryGetValue(held.Path, out ulong id);
		*(ulong*)((byte*)result + 16) = id;
		return Ok;
	}

	// ==== for the game's stress mode (VrStress.cs) ====

	/// <summary>Puts the head here (x y z, then a quaternion x y z w); valid 0: the headset doesn't know where it is, 2: only
	/// which way it's turned.</summary>
	public static int pretendHead(IntPtr pose, int valid)
	{
		for (int i = 0; i < 7; i++) head[i] = ((double*)pose)[i];
		headValid = valid != 0;
		headPlaced = valid == 1;
		return Ok;
	}

	/// <summary>Where the play space's origin is in the room now (x y z, then a quaternion x y z w): it moves when the player
	/// re-centres.</summary>
	public static int pretendOrigin(IntPtr pose)
	{
		for (int i = 0; i < 7; i++) ((double*)pose)[i] = origin[i];
		return Ok;
	}

	/// <summary>Puts a hand here: 7 numbers for the grip and 7 for the aim; values: squeeze, trigger, stick x, stick y; flags:
	/// 1 on, 2 grip tracked, 4 aim tracked, 8 finger on the trigger, 16 thumb down, 32 A/X, 64 B/Y, 128 stick click, 256 menu.</summary>
	public static int pretendHand(int hand, IntPtr poses, IntPtr values, int flags)
	{
		HandState h = hands[hand & 1];
		double* p = (double*)poses;
		for (int i = 0; i < 7; i++) { h.Grip[i] = p[i]; h.Aim[i] = p[7 + i]; }
		float* v = (float*)values;
		h.Squeeze = v[0]; h.Trigger = v[1]; h.StickX = v[2]; h.StickY = v[3];
		h.Active = (flags & 1) != 0; h.PoseValid = (flags & 2) != 0; h.AimValid = (flags & 4) != 0; h.TriggerTouch = (flags & 8) != 0;
		h.ThumbTouch = (flags & 16) != 0; h.Primary = (flags & 32) != 0; h.Secondary = (flags & 64) != 0; h.StickClick = (flags & 128) != 0; h.Menu = (flags & 256) != 0;
		return Ok;
	}

	/// <summary>Something happens to the headset: 0 taken off, 1 put back on, 2 its own menu opens, 3 closes, 4 the session is
	/// stopped, 5 offered again, 6 re-centred, 7 the session is lost, 8 the player quits from its menu, 9 its software says it is
	/// going, 10 its software is gone without a word, 11 other controllers, 12 its software is there again.</summary>
	public static int pretendEvent(int what)
	{
		Log("event " + what);
		switch (what)
		{
			case 0: if (state == Focused) State(Visible); if (state == Visible) State(Synchronized); break;
			case 1: notWorn = false; if (state == Synchronized) State(Visible); if (state == Visible) State(Focused); break;
			case 2: if (state == Focused) State(Visible); break;
			case 3: if (state == Visible) State(Focused); break;
			case 4: if (state == Focused) State(Visible); if (state == Visible) State(Synchronized); if (state == Synchronized) State(Stopping); break;
			case 5: if (state == Idle) State(Ready); break;
			case 6: Recentre(); break;
			case 7: State(LossPending); break;
			case 8: exitAfterEnd = true; if (running) State(Stopping); break;
			case 9: Queue(17, 0, 0, false); break;
			case 10: dead = true; break;
			case 11: Queue(52, theSession, 0, false); break;
			case 12: dead = running = frameOpen = false; events.Clear(); fail.Clear(); break;
			case 13: notWorn = true; break;
		}
		return state;
	}

	/// <summary>The next `count` calls of this function return `result` and do nothing.</summary>
	public static int pretendFail(IntPtr call, int result, int count)
	{
		string n = Marshal.PtrToStringAnsi(call);
		fail[n] = new[] { result, count };
		Log("the next " + count + " " + n + " will return " + result);
		return Ok;
	}

	/// <summary>Eyes of this size, from the next session on.</summary>
	public static int pretendSize(int w, int h)
	{
		width = w;
		height = h;
		Log(string.Format(Inv, "the eyes are {0}x{1} from the next session on.", w, h));
		return 0;
	}

	/// <summary>Counts so far: frames waited, drawn, empty, late, rules broken, buzzes, things not destroyed, state.</summary>
	public static int pretendStats(IntPtr numbers, int n)
	{
		long[] v = { waits, framesDrawn, framesEmpty, lateFrames, ruleBreaks, haptics, things.Count, dead ? 0 : state };
		for (int i = 0; i < Math.Min(n, v.Length); i++) ((long*)numbers)[i] = v[i];
		return Ok;
	}
}
