// OpenBVE VR: hands OpenGL-drawn eyes to an OpenXR runtime that only takes Direct3D 11 (Windows Mixed Reality's own
// runtime, Virtual Desktop's VDXR and others). The game still draws with OpenGL; each eye ends in a Direct3D texture
// shared with OpenGL through the driver (WGL_NV_DX_interop2: NVIDIA, AMD and Intel on Windows), and the Direct3D
// device copies it into the runtime's swapchain image (DESIGN §17.23).
using System;
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL;

namespace OpenBveVr
{
	internal sealed unsafe class D3D11Bridge : IDisposable
	{
		/// <summary>The ID3D11Device the session is created on.</summary>
		internal IntPtr Device { get; private set; }
		private IntPtr context;
		private IntPtr interopDevice;
		private CopyResourceFn copyResource;
		private readonly VrSession.LogFunction log;

		[UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ReleaseFn(IntPtr self);
		[UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int EnumAdapters1Fn(IntPtr self, uint index, out IntPtr adapter);
		[UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetDesc1Fn(IntPtr self, byte* desc);
		[UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateTexture2DFn(IntPtr self, ref D3D11Texture2DDesc desc, IntPtr initialData, out IntPtr texture);
		[UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void CopyResourceFn(IntPtr self, IntPtr destination, IntPtr source);

		[UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate IntPtr DXOpenDeviceFn(IntPtr dxDevice);
		[UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DXCloseDeviceFn(IntPtr device);
		[UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate IntPtr DXRegisterObjectFn(IntPtr device, IntPtr dxObject, uint name, uint type, uint access);
		[UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DXUnregisterObjectFn(IntPtr device, IntPtr glObject);
		[UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DXLockObjectsFn(IntPtr device, int count, ref IntPtr objects);

		private DXCloseDeviceFn dxClose;
		private DXRegisterObjectFn dxRegister;
		private DXUnregisterObjectFn dxUnregister;
		private DXLockObjectsFn dxLock, dxUnlock;

		[StructLayout(LayoutKind.Sequential)]
		private struct D3D11Texture2DDesc
		{
			public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags;
		}

		[DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);
		[DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr featureLevels, uint featureLevelCount, uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr immediateContext);
		[DllImport("opengl32.dll")] private static extern IntPtr wglGetProcAddress(string name);

		private static T Method<T>(IntPtr comObject, int index)
		{
			IntPtr vtable = Marshal.ReadIntPtr(comObject);
			return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(vtable, index * IntPtr.Size));
		}

		private static void Release(IntPtr comObject)
		{
			if (comObject != IntPtr.Zero)
			{
				Method<ReleaseFn>(comObject, 2)(comObject);
			}
		}

		private static T Wgl<T>(string name) where T : class
		{
			IntPtr p = wglGetProcAddress(name);
			long v = p.ToInt64();
			// wglGetProcAddress can return small numbers instead of null for "not found"
			return v == 0 || v == 1 || v == 2 || v == 3 || v == -1 ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
		}

		private D3D11Bridge(VrSession.LogFunction log)
		{
			this.log = log;
		}

		/// <summary>Makes the Direct3D 11 device on the adapter the runtime asks for, and opens it to OpenGL. Needs the
		/// OpenGL context current. Returns null (and logs why) when it can't.</summary>
		internal static D3D11Bridge Create(long adapterLuid, int minFeatureLevel, VrSession.LogFunction log)
		{
			D3D11Bridge b = new D3D11Bridge(log);
			try
			{
				if (b.Initialize(adapterLuid, minFeatureLevel))
				{
					return b;
				}
			}
			catch (Exception ex)
			{
				log("VR: Direct3D 11 start-up failed: " + ex.Message);
			}
			b.Dispose();
			return null;
		}

		private bool Initialize(long adapterLuid, int minFeatureLevel)
		{
			DXOpenDeviceFn dxOpen = Wgl<DXOpenDeviceFn>("wglDXOpenDeviceNV");
			dxClose = Wgl<DXCloseDeviceFn>("wglDXCloseDeviceNV");
			dxRegister = Wgl<DXRegisterObjectFn>("wglDXRegisterObjectNV");
			dxUnregister = Wgl<DXUnregisterObjectFn>("wglDXUnregisterObjectNV");
			dxLock = Wgl<DXLockObjectsFn>("wglDXLockObjectsNV");
			dxUnlock = Wgl<DXLockObjectsFn>("wglDXUnlockObjectsNV");
			if (dxOpen == null || dxClose == null || dxRegister == null || dxUnregister == null || dxLock == null || dxUnlock == null)
			{
				log("VR: the graphics driver can't share OpenGL with Direct3D (WGL_NV_DX_interop2), which this runtime needs. Update the graphics driver, or set SteamVR as the OpenXR runtime.");
				return false;
			}

			// The adapter the headset is on (by its LUID).
			Guid factoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
			if (CreateDXGIFactory1(ref factoryId, out IntPtr factory) < 0)
			{
				log("VR: could not list the graphics adapters (DXGI).");
				return false;
			}
			IntPtr adapter = IntPtr.Zero;
			string adapterName = "the default adapter";
			try
			{
				EnumAdapters1Fn enumAdapters = Method<EnumAdapters1Fn>(factory, 12);
				byte* desc = stackalloc byte[312];
				for (uint i = 0; enumAdapters(factory, i, out IntPtr a) >= 0; i++)
				{
					Method<GetDesc1Fn>(a, 10)(a, desc);
					long luid = (long)*(uint*)(desc + 296) | ((long)*(int*)(desc + 300) << 32);
					if (luid == adapterLuid)
					{
						adapter = a;
						adapterName = new string((char*)desc).TrimEnd('\0');
						break;
					}
					Release(a);
				}
			}
			finally
			{
				Release(factory);
			}
			if (adapter == IntPtr.Zero && adapterLuid != 0)
			{
				log("VR: the headset's graphics adapter wasn't found; using the default one.");
			}

			const uint bgraSupport = 0x20;
			int r = D3D11CreateDevice(adapter, adapter == IntPtr.Zero ? 1 : 0, IntPtr.Zero, bgraSupport, IntPtr.Zero, 0, 7, out IntPtr device, out int level, out context);
			Release(adapter);
			if (r < 0)
			{
				log("VR: could not create the Direct3D 11 device (0x" + r.ToString("X8") + ").");
				return false;
			}
			Device = device;
			if (level < minFeatureLevel)
			{
				log("VR: the graphics card's Direct3D level 0x" + level.ToString("X") + " is below the runtime's 0x" + minFeatureLevel.ToString("X") + ". Trying anyway.");
			}
			copyResource = Method<CopyResourceFn>(context, 47);

			interopDevice = dxOpen(device);
			if (interopDevice == IntPtr.Zero)
			{
				log("VR: OpenGL can't open the Direct3D 11 device (wglDXOpenDeviceNV). The game window and the headset may be on different graphics cards.");
				return false;
			}
			log("VR: Direct3D 11 bridge ready on " + adapterName + ".");
			return true;
		}

		/// <summary>One eye's shared texture: a Direct3D texture OpenGL can draw into.</summary>
		internal sealed class SharedTexture
		{
			internal IntPtr D3DTexture;
			internal uint GlTexture;
			internal IntPtr Handle;
			internal int Fbo;
		}

		/// <summary>Makes a shared texture for one eye, of the swapchain's format family, and a framebuffer on it.</summary>
		internal SharedTexture CreateShared(int width, int height, long swapchainFormat)
		{
			// The same bytes as the swapchain (CopyResource copies within a format group): R8G8B8A8 or B8G8R8A8.
			uint format = swapchainFormat == 87 || swapchainFormat == 91 ? 87u : 28u;
			D3D11Texture2DDesc desc = new D3D11Texture2DDesc
			{
				Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = format,
				SampleCount = 1, SampleQuality = 0, Usage = 0, BindFlags = 0x8 | 0x20, CPUAccessFlags = 0, MiscFlags = 0x2
			};
			if (Method<CreateTexture2DFn>(Device, 5)(Device, ref desc, IntPtr.Zero, out IntPtr texture) < 0)
			{
				log("VR: could not create a shared eye texture.");
				return null;
			}
			SharedTexture s = new SharedTexture { D3DTexture = texture, GlTexture = (uint)GL.GenTexture() };
			const uint glTexture2D = 0x0DE1, writeDiscard = 0x0002;
			s.Handle = dxRegister(interopDevice, texture, s.GlTexture, glTexture2D, writeDiscard);
			if (s.Handle == IntPtr.Zero)
			{
				log("VR: OpenGL could not take the shared eye texture (wglDXRegisterObjectNV, GL error " + GL.GetError() + ").");
				DestroyShared(s);
				return null;
			}
			s.Fbo = GL.GenFramebuffer();
			IntPtr h = s.Handle;
			dxLock(interopDevice, 1, ref h);
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, s.Fbo);
			GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, (int)s.GlTexture, 0);
			FramebufferErrorCode status = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
			dxUnlock(interopDevice, 1, ref h);
			if (status != FramebufferErrorCode.FramebufferComplete)
			{
				log("VR: the shared eye framebuffer is incomplete: " + status);
				DestroyShared(s);
				return null;
			}
			return s;
		}

		/// <summary>Copies a finished eye (drawn upright in `sourceFbo`) into its shared texture, turned the right way up for
		/// Direct3D, then into the swapchain image.</summary>
		internal void Present(SharedTexture s, int sourceFbo, int width, int height, IntPtr swapchainImage)
		{
			IntPtr h = s.Handle;
			dxLock(interopDevice, 1, ref h);
			GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, sourceFbo);
			GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, s.Fbo);
			// OpenGL's rows run bottom-up, Direct3D's top-down: flip on the way.
			GL.BlitFramebuffer(0, 0, width, height, 0, height, width, 0, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
			dxUnlock(interopDevice, 1, ref h);
			copyResource(context, swapchainImage, s.D3DTexture);
		}

		/// <summary>Self-test, no headset needed: a picture drawn upright in OpenGL (red top, blue bottom) goes through the
		/// bridge into a Direct3D texture standing in for a swapchain image, and is read back. Direct3D's first row must be
		/// the picture's top. Returns null when it works, else what went wrong.</summary>
		internal static string SelfTest(VrSession.LogFunction log)
		{
			const int w = 64, h = 32;
			D3D11Bridge b = Create(0, 0, log);
			if (b == null)
			{
				return "the bridge could not start";
			}
			SharedTexture a = null, image = null;
			int source = 0, color = 0;
			try
			{
				a = b.CreateShared(w, h, 29);
				image = b.CreateShared(w, h, 29);
				if (a == null || image == null)
				{
					return "no shared texture";
				}
				color = GL.GenTexture();
				GL.BindTexture(TextureTarget.Texture2D, color);
				GL.TexStorage2D(TextureTarget2d.Texture2D, 1, SizedInternalFormat.Rgba8, w, h);
				GL.BindTexture(TextureTarget.Texture2D, 0);
				source = GL.GenFramebuffer();
				GL.BindFramebuffer(FramebufferTarget.Framebuffer, source);
				GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, color, 0);
				GL.Enable(EnableCap.ScissorTest);
				GL.Scissor(0, 0, w, h / 2);
				GL.ClearColor(0f, 0f, 1f, 1f);
				GL.Clear(ClearBufferMask.ColorBufferBit);
				GL.Scissor(0, h / 2, w, h / 2);
				GL.ClearColor(1f, 0f, 0f, 1f);
				GL.Clear(ClearBufferMask.ColorBufferBit);
				GL.Disable(EnableCap.ScissorTest);
				b.Present(a, source, w, h, image.D3DTexture);
				// read the stand-in swapchain image back through OpenGL: its row 0 is Direct3D's top row
				byte[] first = new byte[4], last = new byte[4];
				IntPtr handle = image.Handle;
				b.dxLock(b.interopDevice, 1, ref handle);
				GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, image.Fbo);
				GL.ReadPixels(w / 2, 0, 1, 1, PixelFormat.Rgba, PixelType.UnsignedByte, first);
				GL.ReadPixels(w / 2, h - 1, 1, 1, PixelFormat.Rgba, PixelType.UnsignedByte, last);
				GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
				b.dxUnlock(b.interopDevice, 1, ref handle);
				bool topRed = first[0] > 200 && first[2] < 50, bottomBlue = last[2] > 200 && last[0] < 50;
				return topRed && bottomBlue ? null : "Direct3D's first row is " + first[0] + "," + first[1] + "," + first[2] + " and its last " + last[0] + "," + last[1] + "," + last[2] + " (want red, then blue)";
			}
			finally
			{
				GL.ClearColor(0f, 0f, 0f, 1f);
				if (source != 0) GL.DeleteFramebuffer(source);
				if (color != 0) GL.DeleteTexture(color);
				b.DestroyShared(a);
				b.DestroyShared(image);
				b.Dispose();
			}
		}

		internal void DestroyShared(SharedTexture s)
		{
			if (s == null)
			{
				return;
			}
			if (s.Fbo != 0) GL.DeleteFramebuffer(s.Fbo);
			if (s.Handle != IntPtr.Zero && interopDevice != IntPtr.Zero) dxUnregister(interopDevice, s.Handle);
			if (s.GlTexture != 0) GL.DeleteTexture(s.GlTexture);
			Release(s.D3DTexture);
			s.Fbo = 0;
			s.Handle = IntPtr.Zero;
			s.GlTexture = 0;
			s.D3DTexture = IntPtr.Zero;
		}

		public void Dispose()
		{
			if (interopDevice != IntPtr.Zero)
			{
				dxClose(interopDevice);
				interopDevice = IntPtr.Zero;
			}
			Release(context);
			context = IntPtr.Zero;
			Release(Device);
			Device = IntPtr.Zero;
		}
	}
}
