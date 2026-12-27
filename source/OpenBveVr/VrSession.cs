// OpenBVE VR: one OpenXR session on top of OpenBVE's OpenGL context.
// It owns the instance, the session, the LOCAL space, one swapchain per eye and the frame loop.
// The runtime gets the eyes as OpenGL images when it takes OpenGL (Meta's, SteamVR's), else as Direct3D 11 images
// through D3D11Bridge (Windows Mixed Reality's own runtime, Virtual Desktop's VDXR) (DESIGN §17.23).
// It knows nothing about trains or routes: the game asks it for eye poses and gets a framebuffer per eye.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL;

namespace OpenBveVr
{
	public sealed unsafe class VrSession : IDisposable
	{
		/// <summary>Writes a line to the game's log.</summary>
		public delegate void LogFunction(string message);

		private sealed class Eye
		{
			internal ulong Swapchain;
			internal int Width;
			internal int Height;
			internal uint[] Images;
			internal uint CurrentImage;
			internal bool Acquired, Waited; // the image is ours: asked for, and ready to draw in (until it's handed back)
			/// <summary>The framebuffer that holds the swapchain image (and depth when there is no MSAA).</summary>
			internal int TargetFbo;
			internal int TargetDepth;
			/// <summary>MSAA framebuffer, resolved into TargetFbo. Zero when MSAA is off.</summary>
			internal int MsaaFbo;
			internal int MsaaColor;
			internal int MsaaDepth;
			/// <summary>Direct3D 11 runtimes: the swapchain's images (ID3D11Texture2D), the eye's own OpenGL colour
			/// texture (in TargetFbo) and the texture shared with Direct3D it is copied through.</summary>
			internal IntPtr[] D3DImages;
			internal int ColorTex;
			internal D3D11Bridge.SharedTexture Shared;
		}

		private D3D11Bridge d3d;
		/// <summary>The OpenGL format the eyes are drawn in (the swapchain's own with OpenGL; RGBA8 with Direct3D 11).</summary>
		private long glColorFormat;
		/// <summary>How the eyes reach the runtime: "OpenGL" or "Direct3D 11".</summary>
		public string GraphicsApi { get; private set; } = "OpenGL";
		/// <summary>The OpenXR extensions enabled on the instance.</summary>
		internal readonly HashSet<string> EnabledExtensions = new HashSet<string>();

		private readonly LogFunction log;
		private ulong instance;
		private ulong systemId;
		private ulong session;
		private ulong localSpace;
		private Eye[] eyes;
		private readonly XrView[] views = new XrView[2];
		private XrFrameState frameState;
		private bool frameBegun;
		/// <summary>The layer holds the last picture that was shown, and where the eyes were for it.</summary>
		private bool hasPicture;
		private byte* eventBuffer;
		private XrCompositionLayerProjectionView* layerViews;
		private XrCompositionLayerProjection* layer;
		private IntPtr* layerList;
		private readonly Stopwatch clock = Stopwatch.StartNew();
		private double lastWaitReturn = -1;
		private readonly int[] gpuQueries = new int[3];
		private readonly bool[] gpuQueryPending = new bool[3];
		private int gpuQueryIndex;

		/// <summary>The headset's name as the runtime gives it, e.g. "Oculus Quest2" or "Index".</summary>
		public string SystemName { get; private set; } = "";
		/// <summary>The runtime's name and version, e.g. "Oculus 1.112.0".</summary>
		public string RuntimeName { get; private set; } = "";
		/// <summary>The session state the runtime last reported.</summary>
		public string State => sessionState.ToString();
		private XrSessionState sessionState = XrSessionState.Unknown;
		/// <summary>True while frames should be submitted to the headset.</summary>
		public bool IsRunning { get; private set; }
		/// <summary>True when the runtime has ended the session for good (quit from the headset menu, or the runtime went away).</summary>
		public bool Ended { get; private set; }
		/// <summary>It ended because the headset or its software went away (a cable, Quest Link, SteamVR closed), not because
		/// the player quit: a new session can be started once it's back.</summary>
		public bool Lost { get; private set; }
		/// <summary>Set when the runtime says the user re-centred; the game clears it after re-centring.</summary>
		public bool RecenterRequested;
		private bool startedOnce;
		/// <summary>The Touch controllers (never null after Create succeeds; check Input.Ready).</summary>
		public VrInput Input { get; private set; }
		/// <summary>MSAA samples per eye actually in use (0 = off).</summary>
		public int Msaa { get; private set; }
		/// <summary>Swapchain pixel format (GL internal format).</summary>
		public long SwapchainFormat { get; private set; }
		/// <summary>Time from one xrWaitFrame return to the next, in ms.</summary>
		public double FrameIntervalMs { get; private set; }
		/// <summary>How long the last xrWaitFrame blocked, in ms (time to spare before the headset's next frame).</summary>
		public double WaitMs { get; private set; }
		/// <summary>The headset's frame period, in ms (13.9 at 72 Hz).</summary>
		public double DisplayPeriodMs { get; private set; }
		/// <summary>GPU time of the last finished frame's eye rendering, in ms (-1 until known).</summary>
		public double GpuMs { get; private set; } = -1;

		public int EyeWidth(int eye) => eyes[eye].Width;
		public int EyeHeight(int eye) => eyes[eye].Height;

		private VrSession(LogFunction log)
		{
			this.log = log;
		}

		/// <summary>Starts OpenXR on the current OpenGL context. Returns null (and logs why) if VR is not available.</summary>
		/// <param name="hdc">The window's device context.</param>
		/// <param name="hglrc">The current OpenGL context.</param>
		/// <param name="msaa">Requested MSAA samples per eye (0, 2, 4 or 8).</param>
		/// <param name="log">Where to write log lines.</param>
		/// <param name="graphics">"auto" (OpenGL when the runtime takes it, else Direct3D 11), "opengl" or "d3d11".</param>
		public static VrSession Create(IntPtr hdc, IntPtr hglrc, int msaa, LogFunction log, string graphics = "auto")
		{
			if (IntPtr.Size != 8)
			{
				log("VR: needs a 64-bit process.");
				return null;
			}
			VrSession s = new VrSession(log);
			try
			{
				if (s.Initialize(hdc, hglrc, msaa, (graphics ?? "auto").Trim().ToLowerInvariant()))
				{
					return s;
				}
			}
			catch (DllNotFoundException)
			{
				log("VR: openxr_loader.dll was not found next to OpenBve.exe.");
			}
			catch (Exception ex)
			{
				log("VR: start-up failed: " + ex.Message);
			}
			s.Dispose();
			return null;
		}

		private bool Check(int result, string what)
		{
			if (result >= 0)
			{
				return true;
			}
			log("VR: " + what + " failed: " + ResultName(result));
			return false;
		}

		/// <summary>A session that gives nothing but errors for this long (seconds) is gone.</summary>
		private const double GiveUpAfter = 2.0;
		private double troubleSince = -1.0, troubleLogged = -10.0;
		/// <summary>A frame has been waited for and not begun yet (its xrBeginFrame failed): begin that one, don't wait for
		/// another, or the runtime never lets us go on.</summary>
		private bool waited;

		/// <summary>The result of a call made every frame. One failure costs that frame and a log line (not one a frame);
		/// an error that says the session is gone, or only errors for GiveUpAfter, ends it (Lost).</summary>
		private bool FrameCheck(int result, string what)
		{
			if (result >= 0)
			{
				return true;
			}
			double now = clock.Elapsed.TotalSeconds;
			if (troubleSince < 0.0) troubleSince = now;
			if (now - troubleLogged > 5.0)
			{
				troubleLogged = now;
				log("VR: " + what + " failed: " + ResultName(result));
			}
			if (!Ended && (result == XrConst.ErrorSessionLost || result == XrConst.ErrorInstanceLost || now - troubleSince > GiveUpAfter))
			{
				log("VR: the headset's session is gone (" + what + ": " + ResultName(result) + ").");
				IsRunning = false;
				Ended = Lost = true;
			}
			return false;
		}

		private string ResultName(int result)
		{
			byte* buffer = stackalloc byte[64];
			if (instance != 0 && Xr.xrResultToString(instance, result, buffer) >= 0)
			{
				return Xr.ReadString(buffer, 64) + " (" + result + ")";
			}
			return result.ToString();
		}

		private bool Initialize(IntPtr hdc, IntPtr hglrc, int msaa, string graphics)
		{
			// 1. The runtime must take OpenGL, or Direct3D 11 (drawn with OpenGL and handed over through D3D11Bridge).
			if (!Check(Xr.xrEnumerateInstanceExtensionProperties(IntPtr.Zero, 0, out uint extensionCount, null), "listing extensions"))
			{
				return false;
			}
			XrExtensionProperties[] extensions = new XrExtensionProperties[extensionCount];
			HashSet<string> available = new HashSet<string>();
			fixed (XrExtensionProperties* p = extensions)
			{
				for (int i = 0; i < extensionCount; i++)
				{
					p[i].type = 2; // XR_TYPE_EXTENSION_PROPERTIES
				}
				if (!Check(Xr.xrEnumerateInstanceExtensionProperties(IntPtr.Zero, extensionCount, out extensionCount, p), "listing extensions"))
				{
					return false;
				}
				for (int i = 0; i < extensionCount; i++)
				{
					available.Add(Xr.ReadString(p[i].extensionName, 128));
				}
			}
			bool hasOpenGl = available.Contains(XrConst.OpenGLExtension), hasD3D11 = available.Contains(XrConst.D3D11Extension);
			if (!hasOpenGl && !hasD3D11)
			{
				log("VR: the OpenXR runtime takes neither OpenGL nor Direct3D 11. Set SteamVR or your headset's own PC app as the OpenXR runtime.");
				return false;
			}
			bool wantD3D = graphics == "d3d11" || graphics == "direct3d" || graphics == "d3d", wantOpenGl = graphics == "opengl" || graphics == "gl";
			bool useD3D = hasD3D11 && (wantD3D || !hasOpenGl);
			if (wantD3D && !useD3D || wantOpenGl && useD3D)
			{
				// (the choice is made in the headset: refusing to start would leave no way to change it back)
				log("VR: vr.cfg asks for " + (wantD3D ? "Direct3D 11" : "OpenGL") + ", which this OpenXR runtime doesn't take: using " + (useD3D ? "Direct3D 11" : "OpenGL") + ".");
			}
			GraphicsApi = useD3D ? "Direct3D 11" : "OpenGL";

			// 2. Instance, with the graphics extension and every controller extension the runtime has
			List<string> enable = new List<string> { useD3D ? XrConst.D3D11Extension : XrConst.OpenGLExtension };
			foreach (string e in VrInput.ControllerExtensions)
			{
				if (available.Contains(e)) enable.Add(e);
			}
			IntPtr[] extensionName = new IntPtr[enable.Count];
			IntPtr extensionNames = Marshal.AllocHGlobal(IntPtr.Size * enable.Count);
			try
			{
				for (int i = 0; i < enable.Count; i++)
				{
					extensionName[i] = Marshal.StringToHGlobalAnsi(enable[i]);
					Marshal.WriteIntPtr(extensionNames, i * IntPtr.Size, extensionName[i]);
				}
				XrInstanceCreateInfo createInfo = new XrInstanceCreateInfo
				{
					type = XrType.InstanceCreateInfo,
					enabledExtensionCount = (uint)enable.Count,
					enabledExtensionNames = extensionNames
				};
				Xr.WriteString(createInfo.applicationInfo.applicationName, 128, "OpenBVE VR");
				Xr.WriteString(createInfo.applicationInfo.engineName, 128, "OpenBVE");
				createInfo.applicationInfo.applicationVersion = 1;
				createInfo.applicationInfo.apiVersion = XrConst.MakeVersion(1, 0, 0);
				if (!Check(Xr.xrCreateInstance(ref createInfo, out instance), "creating the OpenXR instance"))
				{
					return false;
				}
			}
			finally
			{
				Marshal.FreeHGlobal(extensionNames);
				foreach (IntPtr n in extensionName)
				{
					if (n != IntPtr.Zero) Marshal.FreeHGlobal(n);
				}
			}
			foreach (string e in enable) EnabledExtensions.Add(e);
			XrInstanceProperties properties = new XrInstanceProperties { type = 32 };
			if (Xr.xrGetInstanceProperties(instance, ref properties) >= 0)
			{
				RuntimeName = Xr.ReadString(properties.runtimeName, 128) + " " + Xr.VersionString(properties.runtimeVersion);
			}
			log("VR: OpenXR runtime " + RuntimeName + "; eyes handed over as " + GraphicsApi + "; extensions " + string.Join(", ", enable));

			// 3. Headset
			XrSystemGetInfo systemInfo = new XrSystemGetInfo { type = XrType.SystemGetInfo, formFactor = XrConst.FormFactorHeadMountedDisplay };
			int r = Xr.xrGetSystem(instance, ref systemInfo, out systemId);
			if (r == -35)
			{
				log("VR: no headset found. Connect the headset and start its PC app (Meta Quest Link, SteamVR, Virtual Desktop, ...), then start again.");
				return false;
			}
			if (!Check(r, "finding the headset"))
			{
				return false;
			}

			XrSystemProperties systemProperties = new XrSystemProperties { type = XrType.SystemProperties };
			if (Xr.xrGetSystemProperties(instance, systemId, ref systemProperties) >= 0)
			{
				SystemName = Xr.ReadString(systemProperties.systemName, 256);
				log("VR: headset " + SystemName);
			}

			// 4. Graphics requirements (required before creating the session)
			if (useD3D)
			{
				if (!Check(Xr.xrGetInstanceProcAddr(instance, "xrGetD3D11GraphicsRequirementsKHR", out IntPtr d3dFn), "looking up xrGetD3D11GraphicsRequirementsKHR"))
				{
					return false;
				}
				Xr.GetD3D11GraphicsRequirementsKHR getD3D = Marshal.GetDelegateForFunctionPointer<Xr.GetD3D11GraphicsRequirementsKHR>(d3dFn);
				XrGraphicsRequirementsD3D11KHR d3dRequirements = new XrGraphicsRequirementsD3D11KHR { type = XrType.GraphicsRequirementsD3D11KHR };
				if (!Check(getD3D(instance, systemId, ref d3dRequirements), "reading the Direct3D 11 requirements"))
				{
					return false;
				}
				log("VR: OpenGL " + GL.GetInteger(GetPName.MajorVersion) + "." + GL.GetInteger(GetPName.MinorVersion) + " on " + GL.GetString(StringName.Renderer) + ", handed over through Direct3D 11.");
				d3d = D3D11Bridge.Create(d3dRequirements.adapterLuid, d3dRequirements.minFeatureLevel, log);
				if (d3d == null)
				{
					if (!hasOpenGl)
					{
						return false;
					}
					log("VR: trying OpenGL instead, which this OpenXR runtime takes too.");
					Xr.xrDestroyInstance(instance);
					instance = 0;
					EnabledExtensions.Clear();
					return Initialize(hdc, hglrc, msaa, "opengl");
				}
			}
			else
			{
				if (!Check(Xr.xrGetInstanceProcAddr(instance, "xrGetOpenGLGraphicsRequirementsKHR", out IntPtr fn), "looking up xrGetOpenGLGraphicsRequirementsKHR"))
				{
					return false;
				}
				Xr.GetOpenGLGraphicsRequirementsKHR getRequirements = Marshal.GetDelegateForFunctionPointer<Xr.GetOpenGLGraphicsRequirementsKHR>(fn);
				XrGraphicsRequirementsOpenGLKHR requirements = new XrGraphicsRequirementsOpenGLKHR { type = XrType.GraphicsRequirementsOpenGLKHR };
				if (!Check(getRequirements(instance, systemId, ref requirements), "reading the OpenGL requirements"))
				{
					return false;
				}
				int glMajor = GL.GetInteger(GetPName.MajorVersion);
				int glMinor = GL.GetInteger(GetPName.MinorVersion);
				log("VR: OpenGL " + glMajor + "." + glMinor + " on " + GL.GetString(StringName.Renderer) + "; runtime wants " + Xr.VersionString(requirements.minApiVersionSupported) + " to " + Xr.VersionString(requirements.maxApiVersionSupported));
				if (XrConst.MakeVersion((ulong)glMajor, (ulong)glMinor, 0) < (requirements.minApiVersionSupported & 0xffffffff00000000))
				{
					log("VR: warning: this OpenGL version is older than the runtime asks for. Trying anyway.");
				}
			}

			// 5. Eye sizes
			if (!Check(Xr.xrEnumerateViewConfigurationViews(instance, systemId, XrConst.ViewConfigurationPrimaryStereo, 0, out uint viewCount, null), "reading eye sizes"))
			{
				return false;
			}
			if (viewCount != 2)
			{
				log("VR: expected 2 eyes, runtime has " + viewCount);
				return false;
			}
			XrViewConfigurationView* configViews = stackalloc XrViewConfigurationView[2];
			configViews[0].type = XrType.ViewConfigurationView;
			configViews[1].type = XrType.ViewConfigurationView;
			if (!Check(Xr.xrEnumerateViewConfigurationViews(instance, systemId, XrConst.ViewConfigurationPrimaryStereo, 2, out viewCount, configViews), "reading eye sizes"))
			{
				return false;
			}

			// 6. Session on OpenBVE's context
			XrGraphicsBindingOpenGLWin32KHR binding = new XrGraphicsBindingOpenGLWin32KHR { type = XrType.GraphicsBindingOpenGLWin32KHR, hDC = hdc, hGLRC = hglrc };
			XrGraphicsBindingD3D11KHR d3dBinding = new XrGraphicsBindingD3D11KHR { type = XrType.GraphicsBindingD3D11KHR, device = d3d != null ? d3d.Device : IntPtr.Zero };
			XrSessionCreateInfo sessionInfo = new XrSessionCreateInfo { type = XrType.SessionCreateInfo, next = d3d != null ? (IntPtr)(&d3dBinding) : (IntPtr)(&binding), systemId = systemId };
			if (!Check(Xr.xrCreateSession(instance, ref sessionInfo, out session), "creating the VR session"))
			{
				return false;
			}

			// 7. LOCAL space: origin is where the head was when the user last re-centred. Seated play.
			XrReferenceSpaceCreateInfo spaceInfo = new XrReferenceSpaceCreateInfo { type = XrType.ReferenceSpaceCreateInfo, referenceSpaceType = XrConst.ReferenceSpaceLocal, poseInReferenceSpace = XrPosef.Identity };
			if (!Check(Xr.xrCreateReferenceSpace(session, ref spaceInfo, out localSpace), "creating the play space"))
			{
				return false;
			}

			// 7b. Controllers. Failing here is not fatal: the headset view still works without hands.
			Input = new VrInput(instance, session, localSpace, log, EnabledExtensions);

			// 8. Swapchain format: sRGB storage so OpenBVE's colours look the same as on the monitor.
			if (!Check(Xr.xrEnumerateSwapchainFormats(session, 0, out uint formatCount, null), "listing swapchain formats"))
			{
				return false;
			}
			long[] formats = new long[formatCount];
			fixed (long* f = formats)
			{
				Xr.xrEnumerateSwapchainFormats(session, formatCount, out formatCount, f);
			}
			const long srgb8Alpha8 = 0x8C43, rgba8 = 0x8058;
			if (d3d != null)
			{
				// DXGI formats: R8G8B8A8 or B8G8R8A8, sRGB first. The eyes are drawn in plain RGBA8 and the bytes copied
				// as they are, so (as with OpenGL) the runtime reads OpenBVE's colours as sRGB, as the monitor does.
				long[] wanted = { 29, 91, 28, 87 };
				SwapchainFormat = -1;
				foreach (long f in wanted)
				{
					if (Array.IndexOf(formats, f) >= 0) { SwapchainFormat = f; break; }
				}
				if (SwapchainFormat < 0)
				{
					log("VR: the runtime offers no 8-bit RGBA Direct3D format.");
					return false;
				}
				glColorFormat = rgba8;
			}
			else
			{
				SwapchainFormat = Array.IndexOf(formats, srgb8Alpha8) >= 0 ? srgb8Alpha8 : Array.IndexOf(formats, rgba8) >= 0 ? rgba8 : formats[0];
				glColorFormat = SwapchainFormat;
			}

			int maxSamples = GL.GetInteger(GetPName.MaxSamples);
			Msaa = msaa <= 1 ? 0 : Math.Min(msaa, maxSamples);

			// 9. One swapchain and framebuffer set per eye
			eyes = new Eye[2];
			for (int i = 0; i < 2; i++)
			{
				eyes[i] = new Eye { Width = (int)configViews[i].recommendedImageRectWidth, Height = (int)configViews[i].recommendedImageRectHeight };
				if (!CreateEye(eyes[i], i))
				{
					return false;
				}
			}
			log("VR: eyes " + eyes[0].Width + "x" + eyes[0].Height + ", MSAA " + (Msaa == 0 ? "off" : Msaa + "x") + ", format " + (d3d != null ? "DXGI " + SwapchainFormat : "0x" + SwapchainFormat.ToString("X")) + " (" + GraphicsApi + ")");

			// 10. Buffers handed to the runtime every frame
			eventBuffer = (byte*)Marshal.AllocHGlobal(4016);
			layerViews = (XrCompositionLayerProjectionView*)Marshal.AllocHGlobal(sizeof(XrCompositionLayerProjectionView) * 2);
			layer = (XrCompositionLayerProjection*)Marshal.AllocHGlobal(sizeof(XrCompositionLayerProjection));
			layerList = (IntPtr*)Marshal.AllocHGlobal(IntPtr.Size);
			GL.GenQueries(gpuQueries.Length, gpuQueries);
			return true;
		}

		private bool CreateEye(Eye eye, int index)
		{
			XrSwapchainCreateInfo info = new XrSwapchainCreateInfo
			{
				type = XrType.SwapchainCreateInfo,
				usageFlags = XrConst.SwapchainUsageColorAttachment | XrConst.SwapchainUsageSampled,
				format = SwapchainFormat,
				sampleCount = 1,
				width = (uint)eye.Width,
				height = (uint)eye.Height,
				faceCount = 1,
				arraySize = 1,
				mipCount = 1
			};
			if (!Check(Xr.xrCreateSwapchain(session, ref info, out eye.Swapchain), "creating the swapchain for eye " + index))
			{
				return false;
			}
			if (d3d != null)
			{
				return CreateEyeD3D(eye, index);
			}
			Xr.xrEnumerateSwapchainImages(eye.Swapchain, 0, out uint imageCount, null);
			XrSwapchainImageOpenGLKHR[] images = new XrSwapchainImageOpenGLKHR[imageCount];
			fixed (XrSwapchainImageOpenGLKHR* p = images)
			{
				for (int i = 0; i < imageCount; i++)
				{
					p[i].type = XrType.SwapchainImageOpenGLKHR;
				}
				if (!Check(Xr.xrEnumerateSwapchainImages(eye.Swapchain, imageCount, out imageCount, p), "reading swapchain images"))
				{
					return false;
				}
			}
			eye.Images = new uint[imageCount];
			for (int i = 0; i < imageCount; i++)
			{
				eye.Images[i] = images[i].image;
			}

			eye.TargetFbo = GL.GenFramebuffer();
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, eye.TargetFbo);
			GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, (int)eye.Images[0], 0);
			if (Msaa == 0)
			{
				eye.TargetDepth = GL.GenRenderbuffer();
				GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, eye.TargetDepth);
				GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Depth32fStencil8, eye.Width, eye.Height);
				GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, eye.TargetDepth);
			}
			bool ok = CheckFramebuffer("eye " + index);
			return ok && CreateMsaa(eye, index);
		}

		/// <summary>Direct3D 11 runtimes: the swapchain's images, and the eye's own colour texture and the shared texture.</summary>
		private bool CreateEyeD3D(Eye eye, int index)
		{
			Xr.xrEnumerateSwapchainImagesD3D11(eye.Swapchain, 0, out uint imageCount, null);
			XrSwapchainImageD3D11KHR[] images = new XrSwapchainImageD3D11KHR[imageCount];
			fixed (XrSwapchainImageD3D11KHR* p = images)
			{
				for (int i = 0; i < imageCount; i++)
				{
					p[i].type = XrType.SwapchainImageD3D11KHR;
				}
				if (!Check(Xr.xrEnumerateSwapchainImagesD3D11(eye.Swapchain, imageCount, out imageCount, p), "reading swapchain images"))
				{
					return false;
				}
			}
			eye.D3DImages = new IntPtr[imageCount];
			for (int i = 0; i < imageCount; i++)
			{
				eye.D3DImages[i] = images[i].texture;
			}
			eye.Shared = d3d.CreateShared(eye.Width, eye.Height, SwapchainFormat);
			if (eye.Shared == null)
			{
				return false;
			}
			eye.ColorTex = GL.GenTexture();
			GL.BindTexture(TextureTarget.Texture2D, eye.ColorTex);
			GL.TexStorage2D(TextureTarget2d.Texture2D, 1, (SizedInternalFormat)(int)glColorFormat, eye.Width, eye.Height);
			GL.BindTexture(TextureTarget.Texture2D, 0);
			eye.TargetFbo = GL.GenFramebuffer();
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, eye.TargetFbo);
			GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, eye.ColorTex, 0);
			if (Msaa == 0)
			{
				eye.TargetDepth = GL.GenRenderbuffer();
				GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, eye.TargetDepth);
				GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Depth32fStencil8, eye.Width, eye.Height);
				GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, eye.TargetDepth);
			}
			bool ok = CheckFramebuffer("eye " + index);
			return ok && CreateMsaa(eye, index);
		}

		private bool CreateMsaa(Eye eye, int index)
		{
			bool ok = true;
			if (Msaa > 0)
			{
				eye.MsaaFbo = GL.GenFramebuffer();
				GL.BindFramebuffer(FramebufferTarget.Framebuffer, eye.MsaaFbo);
				eye.MsaaColor = GL.GenRenderbuffer();
				GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, eye.MsaaColor);
				GL.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, Msaa, (RenderbufferStorage)(int)glColorFormat, eye.Width, eye.Height);
				GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, eye.MsaaColor);
				eye.MsaaDepth = GL.GenRenderbuffer();
				GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, eye.MsaaDepth);
				GL.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, Msaa, RenderbufferStorage.Depth32fStencil8, eye.Width, eye.Height);
				GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, eye.MsaaDepth);
				ok = CheckFramebuffer("eye " + index + " MSAA");
			}
			GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
			return ok;
		}

		private bool CheckFramebuffer(string what)
		{
			FramebufferErrorCode status = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
			if (status == FramebufferErrorCode.FramebufferComplete)
			{
				return true;
			}
			log("VR: framebuffer for " + what + " is incomplete: " + status);
			return false;
		}

		/// <summary>Reads the runtime's messages. Call once per frame, before BeginFrame.</summary>
		public void PollEvents()
		{
			if (instance == 0 || eventBuffer == null)
			{
				return;
			}
			while (true)
			{
				*(int*)eventBuffer = XrType.EventDataBuffer;
				*(IntPtr*)(eventBuffer + 8) = IntPtr.Zero;
				int r = Xr.xrPollEvent(instance, eventBuffer);
				if (r != 0)
				{
					FrameCheck(r, "reading the headset's messages");
					return; // XR_EVENT_UNAVAILABLE or an error
				}
				switch (*(int*)eventBuffer)
				{
					case XrType.EventDataSessionStateChanged:
						// type(4) pad(4) next(8) session(8) state(4)
						OnStateChanged((XrSessionState)(*(int*)(eventBuffer + 24)));
						break;
					case XrType.EventDataInstanceLossPending:
						log("VR: the OpenXR runtime is going away.");
						IsRunning = false;
						Ended = Lost = true;
						break;
					case XrType.EventDataReferenceSpaceChangePending:
						// type(4) pad(4) next(8) session(8) space(4) pad(4) changeTime(8): the play space moves for the frames
						// from changeTime on, so until then the head is still measured in the old one
						if (*(int*)(eventBuffer + 24) == XrConst.ReferenceSpaceLocal)
						{
							recentring = true;
							recentreAt = *(long*)(eventBuffer + 32);
						}
						break;
					case XrType.EventDataInteractionProfileChanged:
						Input?.LogProfiles();
						break;
				}
			}
		}

		private void OnStateChanged(XrSessionState newState)
		{
			sessionState = newState;
			log("VR: session " + newState);
			switch (newState)
			{
				case XrSessionState.Ready:
					XrSessionBeginInfo begin = new XrSessionBeginInfo { type = XrType.SessionBeginInfo, primaryViewConfigurationType = XrConst.ViewConfigurationPrimaryStereo };
					if (Check(Xr.xrBeginSession(session, ref begin), "starting the session"))
					{
						IsRunning = true;
						waited = false;
						troubleSince = -1.0;
						RecenterRequested |= !startedOnce; // (back from a break its play space is the same one: DESIGN §17.44)
						startedOnce = true;
					}
					break;
				case XrSessionState.Stopping:
					IsRunning = false;
					Check(Xr.xrEndSession(session), "ending the session");
					break;
				case XrSessionState.Exiting:
				case XrSessionState.LossPending:
					IsRunning = false;
					Ended = true;
					Lost = newState == XrSessionState.LossPending;
					break;
			}
		}

		/// <summary>Waits for the headset's next frame and starts it.</summary>
		/// <returns>True when the eyes should be drawn. Always call EndFrame afterwards, either way.</returns>
		public bool BeginFrame()
		{
			frameBegun = false;
			if (!IsRunning)
			{
				return false;
			}
			if (!waited)
			{
				XrBaseInfo waitInfo = new XrBaseInfo { type = XrType.FrameWaitInfo };
				frameState = new XrFrameState { type = XrType.FrameState };
				double waitStart = clock.Elapsed.TotalMilliseconds;
				if (!FrameCheck(Xr.xrWaitFrame(session, ref waitInfo, ref frameState), "waiting for the frame"))
				{
					return false;
				}
				waited = true;
				double now = clock.Elapsed.TotalMilliseconds;
				WaitMs = now - waitStart;
				if (lastWaitReturn >= 0)
				{
					FrameIntervalMs = now - lastWaitReturn;
				}
				lastWaitReturn = now;
				DisplayPeriodMs = frameState.predictedDisplayPeriod / 1000000.0;
			}
			if (recentring && frameState.predictedDisplayTime >= recentreAt)
			{
				recentring = false;
				RecenterRequested = true;
			}

			XrBaseInfo beginInfo = new XrBaseInfo { type = XrType.FrameBeginInfo };
			if (!FrameCheck(Xr.xrBeginFrame(session, ref beginInfo), "beginning the frame"))
			{
				return false;
			}
			waited = false;
			frameBegun = true;
			Input?.Update(frameState.predictedDisplayTime, sessionState == XrSessionState.Focused);
			if (frameState.shouldRender == 0)
			{
				return false;
			}

			XrViewLocateInfo locateInfo = new XrViewLocateInfo
			{
				type = XrType.ViewLocateInfo,
				viewConfigurationType = XrConst.ViewConfigurationPrimaryStereo,
				displayTime = frameState.predictedDisplayTime,
				space = localSpace
			};
			XrViewState viewState = new XrViewState { type = XrType.ViewState };
			fixed (XrView* v = views)
			{
				v[0].type = XrType.View;
				v[1].type = XrType.View;
				if (!FrameCheck(Xr.xrLocateViews(session, ref locateInfo, ref viewState, 2, out uint count, v), "finding the eyes") || count != 2)
				{
					return false;
				}
			}
			if ((viewState.viewStateFlags & XrConst.ViewStateOrientationValid) == 0 || !IsTurn(views[0].pose.orientation) || !IsTurn(views[1].pose.orientation))
			{
				return false;
			}
			// only the way the head is turned is known (tracking lost in the dark): it stays where it was last seen
			bool placed = (viewState.viewStateFlags & XrConst.ViewStatePositionValid) != 0;
			for (int eye = 0; eye < 2; eye++)
			{
				if (placed) lastPosition[eye] = views[eye].pose.position;
				else if (everPlaced) views[eye].pose.position = lastPosition[eye];
			}
			everPlaced |= placed;
			return true;
		}

		/// <summary>A real orientation (a runtime may leave zeros, or worse, in one it has no idea of).</summary>
		private static bool IsTurn(XrQuaternionf q) => Math.Abs(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w - 1f) < 0.1f;

		// the headset's own re-centre button was held: its play space moves at this time
		private bool recentring;
		private long recentreAt;

		private readonly XrVector3f[] lastPosition = new XrVector3f[2];
		private bool everPlaced;

		/// <summary>Gets an eye's pose in the play space: position in metres (x right, y up, z back) and orientation.</summary>
		public void GetEyePose(int eye, out double px, out double py, out double pz, out double qx, out double qy, out double qz, out double qw)
		{
			XrPosef p = views[eye].pose;
			px = p.position.x; py = p.position.y; pz = p.position.z;
			qx = p.orientation.x; qy = p.orientation.y; qz = p.orientation.z; qw = p.orientation.w;
		}

		/// <summary>Gets an eye's field of view as tangents of the four edge angles (left and down are negative).</summary>
		public void GetEyeFov(int eye, out double tanLeft, out double tanRight, out double tanUp, out double tanDown)
		{
			XrFovf f = views[eye].fov;
			tanLeft = Math.Tan(f.angleLeft);
			tanRight = Math.Tan(f.angleRight);
			tanUp = Math.Tan(f.angleUp);
			tanDown = Math.Tan(f.angleDown);
		}

		/// <summary>Starts timing the GPU work of this frame's eyes.</summary>
		public void BeginGpuTimer()
		{
			int i = gpuQueryIndex;
			if (gpuQueryPending[i])
			{
				// Three frames old: read it, waiting if it is somehow still not ready.
				GL.GetQueryObject(gpuQueries[i], GetQueryObjectParam.QueryResult, out long ns);
				GpuMs = ns / 1000000.0;
				gpuQueryPending[i] = false;
			}
			GL.BeginQuery(QueryTarget.TimeElapsed, gpuQueries[i]);
			gpuTiming = true;
		}

		private bool gpuTiming;

		/// <summary>Stops timing the GPU work of this frame's eyes.</summary>
		public void EndGpuTimer()
		{
			GL.EndQuery(QueryTarget.TimeElapsed);
			gpuTiming = false;
			gpuQueryPending[gpuQueryIndex] = true;
			gpuQueryIndex = (gpuQueryIndex + 1) % gpuQueries.Length;
			// Read the oldest finished query early if it is ready, so the number stays fresh.
			int oldest = gpuQueryIndex;
			if (gpuQueryPending[oldest])
			{
				GL.GetQueryObject(gpuQueries[oldest], GetQueryObjectParam.QueryResultAvailable, out int available);
				if (available != 0)
				{
					GL.GetQueryObject(gpuQueries[oldest], GetQueryObjectParam.QueryResult, out long ns);
					GpuMs = ns / 1000000.0;
					gpuQueryPending[oldest] = false;
				}
			}
		}

		/// <summary>Takes the eye's next image from the runtime. False: it wouldn't give one, so this eye can't be drawn now.</summary>
		private bool TakeImage(Eye eye)
		{
			if (eye.Waited && !GiveImage(eye))
			{
				return false; // one that couldn't be handed back last time
			}
			if (!eye.Acquired)
			{
				XrBaseInfo acquire = new XrBaseInfo { type = XrType.SwapchainImageAcquireInfo };
				if (!FrameCheck(Xr.xrAcquireSwapchainImage(eye.Swapchain, ref acquire, out uint image), "getting a picture to draw in"))
				{
					return false;
				}
				eye.CurrentImage = image;
				eye.Acquired = true;
			}
			XrSwapchainImageWaitInfo wait = new XrSwapchainImageWaitInfo { type = XrType.SwapchainImageWaitInfo, timeout = XrConst.InfiniteDuration };
			int r = Xr.xrWaitSwapchainImage(eye.Swapchain, ref wait);
			if (!FrameCheck(r, "waiting for the picture to draw in") || r == XrConst.TimeoutExpired)
			{
				return false; // still ours: waited for again next frame
			}
			eye.Waited = true;
			return true;
		}

		/// <summary>Hands the eye's image back to the runtime.</summary>
		private bool GiveImage(Eye eye)
		{
			XrBaseInfo release = new XrBaseInfo { type = XrType.SwapchainImageReleaseInfo };
			if (!FrameCheck(Xr.xrReleaseSwapchainImage(eye.Swapchain, ref release), "handing a picture over"))
			{
				return false;
			}
			eye.Acquired = eye.Waited = false;
			return true;
		}

		/// <summary>Gets the eye's next swapchain image and binds the framebuffer to draw it into.</summary>
		/// <returns>The OpenGL framebuffer now bound, or -1 when the runtime gave no image: end the frame with nothing drawn.</returns>
		public int BindEye(int index)
		{
			Eye eye = eyes[index];
			if (!TakeImage(eye))
			{
				return -1;
			}
			if (eye.Images != null)
			{
				GL.BindFramebuffer(FramebufferTarget.Framebuffer, eye.TargetFbo);
				GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, (int)eye.Images[eye.CurrentImage], 0);
			}
			int fbo = Msaa > 0 ? eye.MsaaFbo : eye.TargetFbo;
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
			GL.Viewport(0, 0, eye.Width, eye.Height);
			return fbo;
		}

		/// <summary>Finishes drawing an eye: resolves MSAA, optionally copies it to the desktop window, and hands the image back to the runtime.</summary>
		/// <param name="index">The eye.</param>
		/// <param name="mirrorWidth">Window width to copy this eye into, or 0 for no copy.</param>
		/// <param name="mirrorHeight">Window height.</param>
		/// <param name="copyInto">A framebuffer of the eye's own size that gets its whole picture, or 0.</param>
		public void ReleaseEye(int index, int mirrorWidth, int mirrorHeight, int copyInto = 0)
		{
			Eye eye = eyes[index];
			GL.Disable(EnableCap.ScissorTest);
			if (Msaa > 0)
			{
				GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, eye.MsaaFbo);
				GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, eye.TargetFbo);
				GL.BlitFramebuffer(0, 0, eye.Width, eye.Height, 0, 0, eye.Width, eye.Height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
			}
			if (copyInto != 0)
			{
				GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, eye.TargetFbo);
				GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, copyInto);
				GL.BlitFramebuffer(0, 0, eye.Width, eye.Height, 0, 0, eye.Width, eye.Height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
			}
			if (mirrorWidth > 0 && mirrorHeight > 0)
			{
				// Crop the eye to the window's shape, centred, so the mirror is not squashed.
				double windowAspect = mirrorWidth / (double)mirrorHeight;
				int w = eye.Width, h = eye.Height;
				if (w / (double)h > windowAspect)
				{
					w = (int)(h * windowAspect);
				}
				else
				{
					h = (int)(w / windowAspect);
				}
				int x = (eye.Width - w) / 2, y = (eye.Height - h) / 2;
				GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, eye.TargetFbo);
				GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, 0);
				GL.BlitFramebuffer(x, y, x + w, y + h, 0, 0, mirrorWidth, mirrorHeight, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Linear);
			}
			if (eye.Shared != null)
			{
				d3d.Present(eye.Shared, eye.TargetFbo, eye.Width, eye.Height, eye.D3DImages[eye.CurrentImage]);
			}
			GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
			GiveImage(eye);
		}

		/// <summary>Gives up on a frame part-way (drawing it went wrong): what was taken is handed back and the frame ends empty.</summary>
		public void DropFrame()
		{
			if (gpuTiming)
			{
				EndGpuTimer();
			}
			EndFrame(false);
		}

		/// <summary>One more frame, with the picture the headset has, where it was drawn from: for as long as the game can't draw another. Waits
		/// for the headset, as every frame does.</summary>
		/// <returns>False when the headset isn't showing the game.</returns>
		public bool ShowAgain()
		{
			PollEvents();
			bool shows = BeginFrame(), had = frameBegun;
			EndFrame(false, shows && hasPicture);
			return had;
		}

		/// <summary>Ends the frame started by BeginFrame.</summary>
		/// <param name="rendered">True if both eyes were drawn and released.</param>
		public void EndFrame(bool rendered) => EndFrame(rendered, false);

		/// <param name="again">Nothing was drawn, and the last picture stays.</param>
		private void EndFrame(bool rendered, bool again)
		{
			if (!frameBegun)
			{
				return;
			}
			frameBegun = false;
			foreach (Eye eye in eyes)
			{
				if (eye.Waited) GiveImage(eye); // one the runtime wouldn't take back a moment ago
				rendered &= !eye.Acquired;      // still ours: it can't be shown
			}
			if (rendered)
			{
				for (int i = 0; i < 2; i++)
				{
					layerViews[i] = new XrCompositionLayerProjectionView
					{
						type = XrType.CompositionLayerProjectionView,
						pose = views[i].pose,
						fov = views[i].fov,
						subImage = new XrSwapchainSubImage
						{
							swapchain = eyes[i].Swapchain,
							imageRect = new XrRect2Di { width = eyes[i].Width, height = eyes[i].Height }
						}
					};
				}
				*layer = new XrCompositionLayerProjection
				{
					type = XrType.CompositionLayerProjection,
					space = localSpace,
					viewCount = 2,
					views = (IntPtr)layerViews
				};
				*layerList = (IntPtr)layer;
				hasPicture = true;
			}
			XrFrameEndInfo endInfo = new XrFrameEndInfo
			{
				type = XrType.FrameEndInfo,
				displayTime = frameState.predictedDisplayTime,
				environmentBlendMode = XrConst.EnvironmentBlendModeOpaque,
				layerCount = rendered || again ? 1u : 0u,
				layers = (IntPtr)layerList
			};
			if (FrameCheck(Xr.xrEndFrame(session, ref endInfo), "ending the frame"))
			{
				troubleSince = -1.0; // a whole frame went through
			}
		}

		/// <summary>Shuts VR down. Call on the render thread while the OpenGL context is current.</summary>
		public void Dispose()
		{
			if (eyes != null)
			{
				foreach (Eye eye in eyes)
				{
					if (eye == null)
					{
						continue;
					}
					if (eye.TargetFbo != 0) GL.DeleteFramebuffer(eye.TargetFbo);
					if (eye.TargetDepth != 0) GL.DeleteRenderbuffer(eye.TargetDepth);
					if (eye.MsaaFbo != 0) GL.DeleteFramebuffer(eye.MsaaFbo);
					if (eye.MsaaColor != 0) GL.DeleteRenderbuffer(eye.MsaaColor);
					if (eye.MsaaDepth != 0) GL.DeleteRenderbuffer(eye.MsaaDepth);
					if (eye.ColorTex != 0) GL.DeleteTexture(eye.ColorTex);
					d3d?.DestroyShared(eye.Shared);
					if (eye.Swapchain != 0) Xr.xrDestroySwapchain(eye.Swapchain);
				}
				eyes = null;
			}
			if (gpuQueries[0] != 0)
			{
				GL.DeleteQueries(gpuQueries.Length, gpuQueries);
				gpuQueries[0] = 0;
			}
			if (Input != null) { Input.Dispose(); Input = null; }
			if (localSpace != 0) { Xr.xrDestroySpace(localSpace); localSpace = 0; }
			if (session != 0)
			{
				// (a running session may be destroyed as it is; xrEndSession is only for one the runtime is stopping)
				Xr.xrDestroySession(session);
				session = 0;
			}
			if (instance != 0) { Xr.xrDestroyInstance(instance); instance = 0; }
			if (d3d != null) { d3d.Dispose(); d3d = null; }
			if (eventBuffer != null) { Marshal.FreeHGlobal((IntPtr)eventBuffer); eventBuffer = null; }
			if (layerViews != null) { Marshal.FreeHGlobal((IntPtr)layerViews); layerViews = null; }
			if (layer != null) { Marshal.FreeHGlobal((IntPtr)layer); layer = null; }
			if (layerList != null) { Marshal.FreeHGlobal((IntPtr)layerList); layerList = null; }
			IsRunning = false;
		}

		/// <summary>Self-test (no headset needed): the OpenGL-to-Direct3D 11 bridge used for runtimes that only take
		/// Direct3D. Null when it works, else what went wrong. Needs the OpenGL context current.</summary>
		public static string TestDirect3DBridge(LogFunction log)
		{
			try
			{
				return D3D11Bridge.SelfTest(log);
			}
			catch (Exception ex)
			{
				return "threw " + ex.Message;
			}
		}

		/// <summary>The window's device context and OpenGL context, read on the render thread.</summary>
		public static void GetCurrentContext(out IntPtr hdc, out IntPtr hglrc)
		{
			hdc = wglGetCurrentDC();
			hglrc = wglGetCurrentContext();
		}

		[DllImport("opengl32.dll")] private static extern IntPtr wglGetCurrentDC();
		[DllImport("opengl32.dll")] private static extern IntPtr wglGetCurrentContext();
	}
}
