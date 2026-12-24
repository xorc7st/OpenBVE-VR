// OpenBVE VR (Quest): the OpenXR loop (stage S1). One thread: EGL context, OpenXR session, one swapchain of two layers
// drawn in one multiview pass, the ride, the pack's scenery. The log goes to logcat (tag OpenBveVr) and to
// log.txt beside the pack.
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Runtime.InteropServices;
using OpenBveVr.Pack;

namespace OpenBveVr.Quest
{
	internal sealed unsafe class XrApp
	{
		private readonly Activity activity;
		private readonly string folder;
		private Thread thread;
		private volatile bool quit;
		private StreamWriter logFile;

		private ulong instance, systemId, session, space, swapchain;
		private IntPtr display, config, context, surface;
		private int width, height;
		private uint[] images;
		private uint[] framebuffers;
		private uint depth;
		private bool running;
		private XrSessionState state;
		private byte* eventBuffer;
		private RoutePack pack;
		private PackRenderer renderer;
		private Ride ride;

		internal XrApp(Activity activity, string folder)
		{
			this.activity = activity;
			this.folder = folder;
		}

		internal void Start()
		{
			thread = new Thread(Run) { Name = "OpenBVE VR", IsBackground = true };
			thread.Start();
		}

		internal void Stop()
		{
			quit = true;
			thread?.Join(3000);
		}

		private void Log(string s)
		{
			Android.Util.Log.Info("OpenBveVr", s);
			try { logFile?.WriteLine(DateTime.Now.ToString("HH:mm:ss ") + s); logFile?.Flush(); } catch { }
		}

		private void Check(int result, string what)
		{
			if (result < 0) throw new InvalidOperationException($"{what} failed: XrResult {result}");
		}

		private void Run()
		{
			try
			{
				Directory.CreateDirectory(folder);
				logFile = new StreamWriter(Path.Combine(folder, "log.txt"), false);
			}
			catch { }
			try
			{
				Log("OpenBVE VR for standalone headsets, stage S1 (a ride through a baked route).");
				LoadPack();
				StartXr();
				StartGl();
				StartSession();
				Loop();
			}
			catch (DllNotFoundException ex)
			{
				Log("the OpenXR loader (libopenxr_loader.so) is not in this build: see quest/README.md. " + ex.Message);
			}
			catch (Exception ex)
			{
				Log("stopped: " + ex);
			}
			finally
			{
				Shutdown();
				logFile?.Dispose();
				activity.RunOnUiThread(() => activity.Finish());
			}
		}

		private void LoadPack()
		{
			string[] files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.obvrpack").OrderBy(f => f).ToArray() : new string[0];
			Stopwatch sw = Stopwatch.StartNew();
			string file = null, why = null;
			foreach (string f in files)
			{
				try
				{
					pack = RoutePack.Load(f);
					file = f;
					break;
				}
				catch (Exception ex)
				{
					// a damaged one, or one from another version: the next one may be good
					Log($"pack {Path.GetFileName(f)} can't be read: {ex.Message}");
					why ??= $"{Path.GetFileName(f)} can't be read:\n{ex.Message}\n\nBake it again on the PC\nand copy it here.";
				}
			}
			if (file == null)
			{
				Log($"no route pack (*.obvrpack) that can be read in {folder}: bake one on the PC with /vrbake and copy it there.");
				pack = MessagePack.Make("OpenBVE VR", why ?? "There is no route on this headset yet.\n\nBake one on the PC\n(see the README)\nand copy it to the app's files folder.");
				ride = new Ride(pack);
				return;
			}
			Log($"pack {Path.GetFileName(file)}: route {pack.RouteName}, {pack.Layers.Count} layers, {pack.Meshes.Count} meshes, {pack.Objects.Count} objects, {pack.Track.Count} track points, {pack.Stations.Count} stations, baked by {pack.BakedBy}; read in {sw.Elapsed.TotalSeconds:0.0} s, {GC.GetTotalMemory(false) / 1048576} MiB managed.");
			ride = new Ride(pack);
		}

		private void StartXr()
		{
			// the loader needs the app's VM and context first (XR_KHR_loader_init_android)
			Check(Xr.xrGetInstanceProcAddr(0, "xrInitializeLoaderKHR", out IntPtr initFn), "xrGetInstanceProcAddr(xrInitializeLoaderKHR)");
			IntPtr vm = Java.Interop.JniEnvironment.Runtime.InvocationPointer;
			XrLoaderInitInfoAndroidKHR init = new XrLoaderInitInfoAndroidKHR
			{
				type = XrTypeAndroid.LoaderInitInfoAndroidKHR, applicationVM = vm, applicationContext = activity.Handle
			};
			Check(Marshal.GetDelegateForFunctionPointer<XrAndroid.InitializeLoaderKHR>(initFn)(ref init), "xrInitializeLoaderKHR");

			XrInstanceCreateInfoAndroidKHR android = new XrInstanceCreateInfoAndroidKHR
			{
				type = XrTypeAndroid.InstanceCreateInfoAndroidKHR, applicationVM = vm, applicationActivity = activity.Handle
			};
			string[] extensions = { XrTypeAndroid.AndroidCreateInstance, XrTypeAndroid.OpenGLESEnable };
			IntPtr[] names = extensions.Select(Marshal.StringToHGlobalAnsi).ToArray();
			try
			{
				fixed (IntPtr* pn = names)
				{
					XrInstanceCreateInfo info = new XrInstanceCreateInfo
					{
						type = XrType.InstanceCreateInfo, next = (IntPtr)(&android),
						enabledExtensionCount = (uint)names.Length, enabledExtensionNames = (IntPtr)pn
					};
					Xr.WriteString(info.applicationInfo.applicationName, 128, "OpenBVE VR");
					Xr.WriteString(info.applicationInfo.engineName, 128, "OpenBVE VR");
					info.applicationInfo.applicationVersion = 1;
					info.applicationInfo.apiVersion = XrConst.MakeVersion(1, 0, 0);
					Check(Xr.xrCreateInstance(ref info, out instance), "xrCreateInstance");
				}
			}
			finally
			{
				foreach (IntPtr p in names) Marshal.FreeHGlobal(p);
			}
			XrInstanceProperties props = new XrInstanceProperties { type = 32 }; // XR_TYPE_INSTANCE_PROPERTIES
			if (Xr.xrGetInstanceProperties(instance, ref props) >= 0)
			{
				Log($"OpenXR runtime: {Xr.ReadString(props.runtimeName, 128)} {Xr.VersionString(props.runtimeVersion)}");
			}
			XrSystemGetInfo sys = new XrSystemGetInfo { type = XrType.SystemGetInfo, formFactor = XrConst.FormFactorHeadMountedDisplay };
			Check(Xr.xrGetSystem(instance, ref sys, out systemId), "xrGetSystem");
			Check(Xr.xrGetInstanceProcAddr(instance, "xrGetOpenGLESGraphicsRequirementsKHR", out IntPtr reqFn), "xrGetInstanceProcAddr(xrGetOpenGLESGraphicsRequirementsKHR)");
			XrGraphicsRequirementsOpenGLESKHR req = new XrGraphicsRequirementsOpenGLESKHR { type = XrTypeAndroid.GraphicsRequirementsOpenGLESKHR };
			Check(Marshal.GetDelegateForFunctionPointer<XrAndroid.GetOpenGLESGraphicsRequirementsKHR>(reqFn)(instance, systemId, ref req), "xrGetOpenGLESGraphicsRequirementsKHR");
			Log($"OpenGL ES wanted: {Xr.VersionString(req.minApiVersionSupported)} to {Xr.VersionString(req.maxApiVersionSupported)}");
		}

		private void StartGl()
		{
			display = Egl.eglGetDisplay(IntPtr.Zero);
			if (!Egl.eglInitialize(display, out int major, out int minor)) throw new InvalidOperationException("eglInitialize failed: " + Egl.eglGetError());
			int[] attribs =
			{
				Egl.RedSize, 8, Egl.GreenSize, 8, Egl.BlueSize, 8, Egl.AlphaSize, 8, Egl.DepthSize, 0, Egl.StencilSize, 0, Egl.Samples, 0,
				Egl.RenderableType, Egl.OpenGlEs3Bit, Egl.SurfaceType, Egl.PbufferBit, Egl.None
			};
			IntPtr[] configs = new IntPtr[16];
			if (!Egl.eglChooseConfig(display, attribs, configs, configs.Length, out int count) || count == 0) throw new InvalidOperationException("no EGL config for OpenGL ES 3");
			config = configs[0];
			context = Egl.eglCreateContext(display, config, IntPtr.Zero, new[] { Egl.ContextClientVersion, 3, Egl.None });
			if (context == IntPtr.Zero) throw new InvalidOperationException("eglCreateContext failed: " + Egl.eglGetError());
			surface = Egl.eglCreatePbufferSurface(display, config, new[] { Egl.Width, 16, Egl.Height, 16, Egl.None });
			if (!Egl.eglMakeCurrent(display, surface, surface, context)) throw new InvalidOperationException("eglMakeCurrent failed: " + Egl.eglGetError());
			string ext = Gl.String(Gl.Extensions);
			Log($"EGL {major}.{minor}; {Gl.String(Gl.Renderer)}; {Gl.String(Gl.Version)}; multiview2 {ext.Contains("GL_OVR_multiview2")}, multisampled multiview {ext.Contains("GL_OVR_multiview_multisampled_render_to_texture")}");
			if (!ext.Contains("GL_OVR_multiview2")) throw new InvalidOperationException("this headset's OpenGL ES has no GL_OVR_multiview2");
		}

		private void StartSession()
		{
			XrGraphicsBindingOpenGLESAndroidKHR binding = new XrGraphicsBindingOpenGLESAndroidKHR
			{
				type = XrTypeAndroid.GraphicsBindingOpenGLESAndroidKHR, display = display, config = config, context = context
			};
			XrSessionCreateInfo sci = new XrSessionCreateInfo { type = XrType.SessionCreateInfo, next = (IntPtr)(&binding), systemId = systemId };
			Check(Xr.xrCreateSession(instance, ref sci, out session), "xrCreateSession");
			XrReferenceSpaceCreateInfo rs = new XrReferenceSpaceCreateInfo { type = XrType.ReferenceSpaceCreateInfo, referenceSpaceType = XrConst.ReferenceSpaceLocal, poseInReferenceSpace = XrPosef.Identity };
			Check(Xr.xrCreateReferenceSpace(session, ref rs, out space), "xrCreateReferenceSpace");

			XrViewConfigurationView* views = stackalloc XrViewConfigurationView[2];
			views[0].type = views[1].type = XrType.ViewConfigurationView;
			Check(Xr.xrEnumerateViewConfigurationViews(instance, systemId, XrConst.ViewConfigurationPrimaryStereo, 2, out uint vc, views), "xrEnumerateViewConfigurationViews");
			width = (int)views[0].recommendedImageRectWidth;
			height = (int)views[0].recommendedImageRectHeight;

			Check(Xr.xrEnumerateSwapchainFormats(session, 0, out uint fc, null), "xrEnumerateSwapchainFormats");
			long* formats = stackalloc long[(int)fc];
			Check(Xr.xrEnumerateSwapchainFormats(session, fc, out fc, formats), "xrEnumerateSwapchainFormats");
			long format = 0;
			// sRGB first, as on the PC: OpenBVE's colours are ready for a monitor, and a runtime takes RGBA8 for linear light and
			// brightens it once more (a washed-out picture)
			foreach (long want in new long[] { Gl.Srgb8Alpha8, Gl.Rgba8 })
			{
				for (int i = 0; i < fc && format == 0; i++) if (formats[i] == want) format = want;
			}
			if (format == 0) format = formats[0];
			XrSwapchainCreateInfo sc = new XrSwapchainCreateInfo
			{
				type = XrType.SwapchainCreateInfo, usageFlags = XrConst.SwapchainUsageColorAttachment | XrConst.SwapchainUsageSampled,
				format = format, sampleCount = 1, width = (uint)width, height = (uint)height, faceCount = 1, arraySize = 2, mipCount = 1
			};
			Check(Xr.xrCreateSwapchain(session, ref sc, out swapchain), "xrCreateSwapchain");
			Check(XrAndroid.xrEnumerateSwapchainImagesES(swapchain, 0, out uint ic, null), "xrEnumerateSwapchainImages");
			XrSwapchainImageOpenGLESKHR* imgs = stackalloc XrSwapchainImageOpenGLESKHR[(int)ic];
			for (int i = 0; i < ic; i++) imgs[i].type = XrTypeAndroid.SwapchainImageOpenGLESKHR;
			Check(XrAndroid.xrEnumerateSwapchainImagesES(swapchain, ic, out ic, imgs), "xrEnumerateSwapchainImages");
			images = new uint[ic];
			for (int i = 0; i < ic; i++) images[i] = imgs[i].image;

			// one framebuffer per swapchain image: colour and depth, both eyes (multiview), 4x multisampling if the
			// headset resolves it on tile
			bool msaa = Gl.String(Gl.Extensions).Contains("GL_OVR_multiview_multisampled_render_to_texture");
			var multiview = Marshal.GetDelegateForFunctionPointer<Gl.FramebufferTextureMultiviewOVR>(Egl.eglGetProcAddress("glFramebufferTextureMultiviewOVR"));
			Gl.FramebufferTextureMultisampleMultiviewOVR multiviewMs = msaa
				? Marshal.GetDelegateForFunctionPointer<Gl.FramebufferTextureMultisampleMultiviewOVR>(Egl.eglGetProcAddress("glFramebufferTextureMultisampleMultiviewOVR"))
				: null;
			Gl.glGenTextures(1, out depth);
			Gl.glBindTexture(Gl.Texture2DArray, depth);
			Gl.glTexStorage3D(Gl.Texture2DArray, 1, Gl.DepthComponent24, width, height, 2);
			Gl.glBindTexture(Gl.Texture2DArray, 0);
			framebuffers = new uint[ic];
			for (int i = 0; i < ic; i++)
			{
				Gl.glGenFramebuffers(1, out framebuffers[i]);
				Gl.glBindFramebuffer(Gl.DrawFramebuffer, framebuffers[i]);
				if (multiviewMs != null)
				{
					multiviewMs(Gl.DrawFramebuffer, Gl.DepthAttachment, depth, 0, 4, 0, 2);
					multiviewMs(Gl.DrawFramebuffer, Gl.ColorAttachment0, images[i], 0, 4, 0, 2);
				}
				else
				{
					multiview(Gl.DrawFramebuffer, Gl.DepthAttachment, depth, 0, 0, 2);
					multiview(Gl.DrawFramebuffer, Gl.ColorAttachment0, images[i], 0, 0, 2);
				}
				int status = Gl.glCheckFramebufferStatus(Gl.DrawFramebuffer);
				if (status != Gl.FramebufferComplete) throw new InvalidOperationException($"framebuffer {i} incomplete: 0x{status:x}");
			}
			Gl.glBindFramebuffer(Gl.DrawFramebuffer, 0);
			Log($"swapchain: {width}x{height} per eye, {ic} images, format 0x{format:x}, {(msaa ? "4x" : "no")} multisampling");

			if (pack != null)
			{
				renderer = new PackRenderer(pack) { SrgbTarget = format == Gl.Srgb8Alpha8 };
				renderer.Upload(Log);
				GC.Collect();
				Log($"managed memory after upload: {GC.GetTotalMemory(true) / 1048576} MiB");
			}
			eventBuffer = (byte*)Marshal.AllocHGlobal(4016);
		}

		private void Loop()
		{
			Stopwatch clock = Stopwatch.StartNew();
			double last = 0, lastReport = 0;
			int frames = 0;
			XrView* views = stackalloc XrView[2];
			XrCompositionLayerProjectionView* layerViews = stackalloc XrCompositionLayerProjectionView[2];
			EyeView[] eyes = new EyeView[2];
			while (!quit)
			{
				PollEvents();
				if (state == XrSessionState.Exiting || state == XrSessionState.LossPending) break;
				if (!running)
				{
					Thread.Sleep(50);
					continue;
				}
				XrBaseInfo wait = new XrBaseInfo { type = XrType.FrameWaitInfo };
				XrFrameState fs = new XrFrameState { type = XrType.FrameState };
				Check(Xr.xrWaitFrame(session, ref wait, ref fs), "xrWaitFrame");
				XrBaseInfo begin = new XrBaseInfo { type = XrType.FrameBeginInfo };
				Check(Xr.xrBeginFrame(session, ref begin), "xrBeginFrame");
				double now = clock.Elapsed.TotalSeconds;
				ride?.Update(now - last);
				last = now;
				uint layerCount = 0;
				XrCompositionLayerProjection layer = default;
				if (fs.shouldRender != 0)
				{
					XrViewLocateInfo li = new XrViewLocateInfo { type = XrType.ViewLocateInfo, viewConfigurationType = XrConst.ViewConfigurationPrimaryStereo, displayTime = fs.predictedDisplayTime, space = space };
					XrViewState vs = new XrViewState { type = XrType.ViewState };
					views[0] = new XrView { type = XrType.View };
					views[1] = new XrView { type = XrType.View };
					Check(Xr.xrLocateViews(session, ref li, ref vs, 2, out uint n, views), "xrLocateViews");
					if ((vs.viewStateFlags & XrConst.ViewStateOrientationValid) != 0)
					{
						for (int e = 0; e < 2; e++)
						{
							XrPosef p = views[e].pose;
							eyes[e] = new EyeView
							{
								Px = p.position.x, Py = p.position.y, Pz = p.position.z,
								Qx = p.orientation.x, Qy = p.orientation.y, Qz = p.orientation.z, Qw = p.orientation.w,
								TanLeft = (float)Math.Tan(views[e].fov.angleLeft), TanRight = (float)Math.Tan(views[e].fov.angleRight),
								TanUp = (float)Math.Tan(views[e].fov.angleUp), TanDown = (float)Math.Tan(views[e].fov.angleDown)
							};
						}
						XrBaseInfo acquire = new XrBaseInfo { type = XrType.SwapchainImageAcquireInfo };
						Check(Xr.xrAcquireSwapchainImage(swapchain, ref acquire, out uint index), "xrAcquireSwapchainImage");
						XrSwapchainImageWaitInfo wi = new XrSwapchainImageWaitInfo { type = XrType.SwapchainImageWaitInfo, timeout = XrConst.InfiniteDuration };
						Check(Xr.xrWaitSwapchainImage(swapchain, ref wi), "xrWaitSwapchainImage");
						Gl.glBindFramebuffer(Gl.DrawFramebuffer, framebuffers[index]);
						Gl.glViewport(0, 0, width, height);
						float[] sky = pack?.FogColor ?? new[] { 0.1f, 0.1f, 0.2f };
						float g = renderer != null && renderer.SrgbTarget ? 2.2f : 1f;
						Gl.glClearColor((float)Math.Pow(sky[0], g), (float)Math.Pow(sky[1], g), (float)Math.Pow(sky[2], g), 1f);
						Gl.glClearDepthf(1f);
						Gl.glDepthMask(true);
						Gl.glClear(Gl.ColorBufferBit | Gl.DepthBufferBit);
						if (renderer != null) renderer.Draw(ride.Position + 0.0, ride.Frame(), eyes);
						Gl.glInvalidateFramebuffer(Gl.DrawFramebuffer, 1, new[] { Gl.DepthAttachment });
						Gl.glBindFramebuffer(Gl.DrawFramebuffer, 0);
						XrBaseInfo release = new XrBaseInfo { type = XrType.SwapchainImageReleaseInfo };
						Check(Xr.xrReleaseSwapchainImage(swapchain, ref release), "xrReleaseSwapchainImage");
						for (int e = 0; e < 2; e++)
						{
							layerViews[e] = new XrCompositionLayerProjectionView
							{
								type = XrType.CompositionLayerProjectionView, pose = views[e].pose, fov = views[e].fov,
								subImage = new XrSwapchainSubImage { swapchain = swapchain, imageRect = new XrRect2Di { width = width, height = height }, imageArrayIndex = (uint)e }
							};
						}
						layer = new XrCompositionLayerProjection { type = XrType.CompositionLayerProjection, space = space, viewCount = 2, views = (IntPtr)layerViews };
						layerCount = 1;
						frames++;
					}
				}
				XrCompositionLayerProjection* lp = &layer;
				XrFrameEndInfo end = new XrFrameEndInfo
				{
					type = XrType.FrameEndInfo, displayTime = fs.predictedDisplayTime, environmentBlendMode = XrConst.EnvironmentBlendModeOpaque,
					layerCount = layerCount, layers = layerCount > 0 ? (IntPtr)(&lp) : IntPtr.Zero
				};
				Check(Xr.xrEndFrame(session, ref end), "xrEndFrame");
				if (now - lastReport >= 10)
				{
					Log($"{frames / Math.Max(0.001, now - lastReport):0} fps; at {ride?.Position:0} m, {ride?.Status}; objects {renderer?.LastShown} shown, {renderer?.LastDrawn} drawn, {renderer?.LastCalls} draw calls; managed {GC.GetTotalMemory(false) / 1048576} MiB");
					frames = 0;
					lastReport = now;
				}
			}
		}

		private void PollEvents()
		{
			while (true)
			{
				*(int*)eventBuffer = XrType.EventDataBuffer;
				*(IntPtr*)(eventBuffer + 8) = IntPtr.Zero;
				if (Xr.xrPollEvent(instance, eventBuffer) != 0) return; // XR_EVENT_UNAVAILABLE or an error
				switch (*(int*)eventBuffer)
				{
					case XrType.EventDataSessionStateChanged:
						state = (XrSessionState)(*(int*)(eventBuffer + 24));
						Log("session " + state);
						if (state == XrSessionState.Ready)
						{
							XrSessionBeginInfo bi = new XrSessionBeginInfo { type = XrType.SessionBeginInfo, primaryViewConfigurationType = XrConst.ViewConfigurationPrimaryStereo };
							Check(Xr.xrBeginSession(session, ref bi), "xrBeginSession");
							running = true;
						}
						else if (state == XrSessionState.Stopping)
						{
							Xr.xrEndSession(session);
							running = false;
						}
						break;
					case XrType.EventDataInstanceLossPending:
						state = XrSessionState.LossPending;
						return;
				}
			}
		}

		private void Shutdown()
		{
			try
			{
				if (swapchain != 0) Xr.xrDestroySwapchain(swapchain);
				if (space != 0) Xr.xrDestroySpace(space);
				if (session != 0) Xr.xrDestroySession(session);
				if (instance != 0) Xr.xrDestroyInstance(instance);
			}
			catch (Exception)
			{
			}
			if (display != IntPtr.Zero)
			{
				Egl.eglMakeCurrent(display, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
				if (surface != IntPtr.Zero) Egl.eglDestroySurface(display, surface);
				if (context != IntPtr.Zero) Egl.eglDestroyContext(display, context);
				Egl.eglTerminate(display);
			}
			if (eventBuffer != null) { Marshal.FreeHGlobal((IntPtr)eventBuffer); eventBuffer = null; }
		}
	}
}
