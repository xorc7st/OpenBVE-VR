// OpenBVE VR (Quest): the few EGL, OpenGL ES 3 and Android OpenXR calls the app uses.
using System.Runtime.InteropServices;

namespace OpenBveVr.Quest
{
	internal static class Egl
	{
		private const string Lib = "libEGL.so";
		internal const int RedSize = 0x3024, GreenSize = 0x3023, BlueSize = 0x3022, AlphaSize = 0x3021, DepthSize = 0x3025,
			StencilSize = 0x3026, Samples = 0x3031, RenderableType = 0x3040, SurfaceType = 0x3033, PbufferBit = 0x0001,
			OpenGlEs3Bit = 0x0040, None = 0x3038, ContextClientVersion = 0x3098, Width = 0x3057, Height = 0x3056;

		[DllImport(Lib)] internal static extern IntPtr eglGetDisplay(IntPtr displayId);
		[DllImport(Lib)] internal static extern bool eglInitialize(IntPtr display, out int major, out int minor);
		[DllImport(Lib)] internal static extern bool eglChooseConfig(IntPtr display, int[] attribs, IntPtr[] configs, int size, out int count);
		[DllImport(Lib)] internal static extern bool eglGetConfigAttrib(IntPtr display, IntPtr config, int attribute, out int value);
		[DllImport(Lib)] internal static extern IntPtr eglCreateContext(IntPtr display, IntPtr config, IntPtr share, int[] attribs);
		[DllImport(Lib)] internal static extern IntPtr eglCreatePbufferSurface(IntPtr display, IntPtr config, int[] attribs);
		[DllImport(Lib)] internal static extern bool eglMakeCurrent(IntPtr display, IntPtr draw, IntPtr read, IntPtr context);
		[DllImport(Lib)] internal static extern IntPtr eglGetProcAddress([MarshalAs(UnmanagedType.LPStr)] string name);
		[DllImport(Lib)] internal static extern int eglGetError();
		[DllImport(Lib)] internal static extern bool eglDestroySurface(IntPtr display, IntPtr surface);
		[DllImport(Lib)] internal static extern bool eglDestroyContext(IntPtr display, IntPtr context);
		[DllImport(Lib)] internal static extern bool eglTerminate(IntPtr display);
	}

	internal static unsafe class Gl
	{
		private const string Lib = "libGLESv3.so";
		internal const int Texture2D = 0x0DE1, Texture2DArray = 0x8C1A, Framebuffer = 0x8D40, DrawFramebuffer = 0x8CA9,
			ColorAttachment0 = 0x8CE0, DepthAttachment = 0x8D00, FramebufferComplete = 0x8CD5, ArrayBuffer = 0x8892,
			UniformBuffer = 0x8A11, StaticDraw = 0x88E4, DynamicDraw = 0x88E8, Float = 0x1406, UnsignedByte = 0x1401,
			Rgba = 0x1908, Rgba8 = 0x8058, Srgb8Alpha8 = 0x8C43, DepthComponent24 = 0x81A6, VertexShader = 0x8B31,
			FragmentShader = 0x8B30, CompileStatus = 0x8B81, LinkStatus = 0x8B82, Triangles = 0x0004, DepthTest = 0x0B71,
			CullFace = 0x0B44, Front = 0x0404, Blend = 0x0BE2, ColorBufferBit = 0x4000, DepthBufferBit = 0x0100,
			TextureMaxAnisotropy = 0x84FE, TextureMinFilter = 0x2801, TextureMagFilter = 0x2800, TextureWrapS = 0x2802, TextureWrapT = 0x2803,
			LinearMipmapLinear = 0x2703, Linear = 0x2601, Repeat = 0x2901, ClampToEdge = 0x812F, Texture0 = 0x84C0,
			MaxArrayTextureLayers = 0x88FF, SrcAlpha = 0x0302, OneMinusSrcAlpha = 0x0303, Extensions = 0x1F03, Renderer = 0x1F01, Version = 0x1F02, Lequal = 0x0203;

		[DllImport(Lib)] internal static extern void glGenFramebuffers(int n, out uint id);
		[DllImport(Lib)] internal static extern void glDeleteFramebuffers(int n, ref uint id);
		[DllImport(Lib)] internal static extern void glBindFramebuffer(int target, uint id);
		[DllImport(Lib)] internal static extern int glCheckFramebufferStatus(int target);
		[DllImport(Lib)] internal static extern void glGenTextures(int n, out uint id);
		[DllImport(Lib)] internal static extern void glDeleteTextures(int n, ref uint id);
		[DllImport(Lib)] internal static extern void glBindTexture(int target, uint id);
		[DllImport(Lib)] internal static extern void glActiveTexture(int unit);
		[DllImport(Lib)] internal static extern void glTexStorage3D(int target, int levels, int format, int w, int h, int d);
		[DllImport(Lib)] internal static extern void glTexSubImage3D(int target, int level, int x, int y, int z, int w, int h, int d, int format, int type, byte* pixels);
		[DllImport(Lib)] internal static extern void glTexParameteri(int target, int name, int value);
		[DllImport(Lib)] internal static extern void glGenerateMipmap(int target);
		[DllImport(Lib)] internal static extern void glGenVertexArrays(int n, out uint id);
		[DllImport(Lib)] internal static extern void glBindVertexArray(uint id);
		[DllImport(Lib)] internal static extern void glGenBuffers(int n, out uint id);
		[DllImport(Lib)] internal static extern void glBindBuffer(int target, uint id);
		[DllImport(Lib)] internal static extern void glBufferData(int target, IntPtr size, void* data, int usage);
		[DllImport(Lib)] internal static extern void glBufferSubData(int target, IntPtr offset, IntPtr size, void* data);
		[DllImport(Lib)] internal static extern void glBindBufferBase(int target, uint index, uint buffer);
		[DllImport(Lib)] internal static extern void glEnableVertexAttribArray(uint index);
		[DllImport(Lib)] internal static extern void glVertexAttribPointer(uint index, int size, int type, bool normalized, int stride, IntPtr offset);
		[DllImport(Lib)] internal static extern uint glCreateShader(int type);
		[DllImport(Lib)] internal static extern void glShaderSource(uint shader, int count, IntPtr[] sources, int[] lengths);
		[DllImport(Lib)] internal static extern void glCompileShader(uint shader);
		[DllImport(Lib)] internal static extern void glGetShaderiv(uint shader, int name, out int value);
		[DllImport(Lib)] internal static extern void glGetShaderInfoLog(uint shader, int size, out int length, byte* log);
		[DllImport(Lib)] internal static extern void glDeleteShader(uint shader);
		[DllImport(Lib)] internal static extern uint glCreateProgram();
		[DllImport(Lib)] internal static extern void glAttachShader(uint program, uint shader);
		[DllImport(Lib)] internal static extern void glLinkProgram(uint program);
		[DllImport(Lib)] internal static extern void glGetProgramiv(uint program, int name, out int value);
		[DllImport(Lib)] internal static extern void glGetProgramInfoLog(uint program, int size, out int length, byte* log);
		[DllImport(Lib)] internal static extern void glUseProgram(uint program);
		[DllImport(Lib)] internal static extern int glGetUniformLocation(uint program, [MarshalAs(UnmanagedType.LPStr)] string name);
		[DllImport(Lib)] internal static extern uint glGetUniformBlockIndex(uint program, [MarshalAs(UnmanagedType.LPStr)] string name);
		[DllImport(Lib)] internal static extern void glUniformBlockBinding(uint program, uint block, uint binding);
		[DllImport(Lib)] internal static extern void glUniform1i(int location, int v);
		[DllImport(Lib)] internal static extern void glUniform1f(int location, float v);
		[DllImport(Lib)] internal static extern void glUniform3f(int location, float x, float y, float z);
		[DllImport(Lib)] internal static extern void glUniform3fv(int location, int count, float* v);
		[DllImport(Lib)] internal static extern void glUniform4f(int location, float x, float y, float z, float w);
		[DllImport(Lib)] internal static extern void glUniformMatrix4fv(int location, int count, bool transpose, float* v);
		[DllImport(Lib)] internal static extern void glViewport(int x, int y, int w, int h);
		[DllImport(Lib)] internal static extern void glClearColor(float r, float g, float b, float a);
		[DllImport(Lib)] internal static extern void glClearDepthf(float d);
		[DllImport(Lib)] internal static extern void glClear(int mask);
		[DllImport(Lib)] internal static extern void glEnable(int cap);
		[DllImport(Lib)] internal static extern void glDisable(int cap);
		[DllImport(Lib)] internal static extern void glCullFace(int mode);
		[DllImport(Lib)] internal static extern void glBlendFunc(int source, int destination);
		[DllImport(Lib)] internal static extern void glDepthFunc(int func);
		[DllImport(Lib)] internal static extern void glDepthMask(bool flag);
		[DllImport(Lib)] internal static extern void glDrawArraysInstanced(int mode, int first, int count, int instances);
		[DllImport(Lib)] internal static extern void glGetIntegerv(int name, out int value);
		[DllImport(Lib)] internal static extern IntPtr glGetString(int name);
		[DllImport(Lib)] internal static extern int glGetError();
		[DllImport(Lib)] internal static extern void glInvalidateFramebuffer(int target, int count, int[] attachments);

		/// <summary>GL_OVR_multiview: both eyes in one pass (looked up through EGL).</summary>
		[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
		internal delegate void FramebufferTextureMultiviewOVR(int target, int attachment, uint texture, int level, int baseViewIndex, int numViews);

		/// <summary>GL_OVR_multiview_multisampled_render_to_texture: the same, with multisampling resolved on tile.</summary>
		[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
		internal delegate void FramebufferTextureMultisampleMultiviewOVR(int target, int attachment, uint texture, int level, int samples, int baseViewIndex, int numViews);

		internal static string String(int name)
		{
			IntPtr p = glGetString(name);
			return p == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(p);
		}
	}

	internal static class XrTypeAndroid
	{
		internal const int InstanceCreateInfoAndroidKHR = 1000008000;
		internal const int GraphicsBindingOpenGLESAndroidKHR = 1000024001;
		internal const int SwapchainImageOpenGLESKHR = 1000024002;
		internal const int GraphicsRequirementsOpenGLESKHR = 1000024003;
		internal const int LoaderInitInfoAndroidKHR = 1000089000;
		internal const string AndroidCreateInstance = "XR_KHR_android_create_instance";
		internal const string OpenGLESEnable = "XR_KHR_opengl_es_enable";
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrLoaderInitInfoAndroidKHR
	{
		internal int type;
		internal IntPtr next;
		internal IntPtr applicationVM;
		internal IntPtr applicationContext;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrInstanceCreateInfoAndroidKHR
	{
		internal int type;
		internal IntPtr next;
		internal IntPtr applicationVM;
		internal IntPtr applicationActivity;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrGraphicsBindingOpenGLESAndroidKHR
	{
		internal int type;
		internal IntPtr next;
		internal IntPtr display;
		internal IntPtr config;
		internal IntPtr context;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrSwapchainImageOpenGLESKHR
	{
		internal int type;
		internal IntPtr next;
		internal uint image;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrGraphicsRequirementsOpenGLESKHR
	{
		internal int type;
		internal IntPtr next;
		internal ulong minApiVersionSupported;
		internal ulong maxApiVersionSupported;
	}

	internal static unsafe class XrAndroid
	{
		[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
		internal delegate int InitializeLoaderKHR(ref XrLoaderInitInfoAndroidKHR info);

		[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
		internal delegate int GetOpenGLESGraphicsRequirementsKHR(ulong instance, ulong systemId, ref XrGraphicsRequirementsOpenGLESKHR requirements);

		[DllImport("openxr_loader", EntryPoint = "xrEnumerateSwapchainImages")]
		internal static extern int xrEnumerateSwapchainImagesES(ulong swapchain, uint capacity, out uint count, XrSwapchainImageOpenGLESKHR* images);
	}
}
