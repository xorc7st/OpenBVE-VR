// OpenBVE VR: a minimal OpenXR binding, only what the renderer needs.
// Layouts are copied from the Khronos openxr.h / openxr_platform.h (release 1.1.65).
// 64-bit only: handles are 64-bit integers and pointers are 8 bytes.
using System;
using System.Runtime.InteropServices;

namespace OpenBveVr
{
	internal static class XrType
	{
		internal const int InstanceCreateInfo = 3;
		internal const int SystemGetInfo = 4;
		internal const int SystemProperties = 5;
		internal const int ViewLocateInfo = 6;
		internal const int View = 7;
		internal const int SessionCreateInfo = 8;
		internal const int SwapchainCreateInfo = 9;
		internal const int SessionBeginInfo = 10;
		internal const int ViewState = 11;
		internal const int FrameEndInfo = 12;
		internal const int EventDataBuffer = 16;
		internal const int EventDataInstanceLossPending = 17;
		internal const int EventDataSessionStateChanged = 18;
		internal const int FrameWaitInfo = 33;
		internal const int CompositionLayerProjection = 35;
		internal const int ReferenceSpaceCreateInfo = 37;
		internal const int EventDataReferenceSpaceChangePending = 40;
		internal const int ViewConfigurationView = 41;
		internal const int FrameState = 44;
		internal const int FrameBeginInfo = 46;
		internal const int CompositionLayerProjectionView = 48;
		internal const int SwapchainImageAcquireInfo = 55;
		internal const int SwapchainImageWaitInfo = 56;
		internal const int SwapchainImageReleaseInfo = 57;
		// Controllers (actions)
		internal const int HapticVibration = 13;
		internal const int ActionStateBoolean = 23;
		internal const int ActionStateFloat = 24;
		internal const int ActionStateVector2f = 25;
		internal const int ActionStatePose = 27;
		internal const int ActionSetCreateInfo = 28;
		internal const int ActionCreateInfo = 29;
		internal const int ActionSpaceCreateInfo = 38;
		internal const int SpaceLocation = 42;
		internal const int InteractionProfileSuggestedBinding = 51;
		internal const int EventDataInteractionProfileChanged = 52;
		internal const int InteractionProfileState = 53;
		internal const int ActionStateGetInfo = 58;
		internal const int HapticActionInfo = 59;
		internal const int SessionActionSetsAttachInfo = 60;
		internal const int ActionsSyncInfo = 61;
		internal const int GraphicsBindingOpenGLWin32KHR = 1000023000;
		internal const int SwapchainImageOpenGLKHR = 1000023004;
		internal const int GraphicsRequirementsOpenGLKHR = 1000023005;
		internal const int GraphicsBindingD3D11KHR = 1000027000;
		internal const int SwapchainImageD3D11KHR = 1000027001;
		internal const int GraphicsRequirementsD3D11KHR = 1000027002;
	}

	internal enum XrSessionState
	{
		Unknown = 0, Idle = 1, Ready = 2, Synchronized = 3, Visible = 4, Focused = 5, Stopping = 6, LossPending = 7, Exiting = 8
	}

	internal static class XrConst
	{
		internal const int FormFactorHeadMountedDisplay = 1;
		internal const int ViewConfigurationPrimaryStereo = 2;
		internal const int ReferenceSpaceLocal = 2;
		internal const int ReferenceSpaceStage = 3;
		internal const int EnvironmentBlendModeOpaque = 1;
		internal const ulong SwapchainUsageColorAttachment = 0x1;
		internal const ulong SwapchainUsageSampled = 0x20;
		internal const ulong ViewStateOrientationValid = 0x1;
		internal const ulong ViewStatePositionValid = 0x2;
		internal const long InfiniteDuration = 0x7fffffffffffffff;
		// results: a wait that ran out (not an error), and the errors that say the headset's software let us go
		internal const int TimeoutExpired = 1, ErrorInstanceLost = -13, ErrorSessionLost = -17;
		internal const int EventUnavailable = 4;
		internal const string OpenGLExtension = "XR_KHR_opengl_enable";
		internal const string D3D11Extension = "XR_KHR_D3D11_enable";
		internal const int ActionTypeBoolean = 1;
		internal const int ActionTypeFloat = 2;
		internal const int ActionTypeVector2f = 3;
		internal const int ActionTypePose = 4;
		internal const int ActionTypeVibration = 100;
		internal const ulong SpaceLocationOrientationValid = 0x1;
		internal const ulong SpaceLocationPositionValid = 0x2;
		internal const long MinHapticDuration = -1;
		internal static ulong MakeVersion(ulong major, ulong minor, ulong patch) => (major << 48) | (minor << 32) | patch;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal unsafe struct XrApplicationInfo
	{
		internal fixed byte applicationName[128];
		internal uint applicationVersion;
		internal fixed byte engineName[128];
		internal uint engineVersion;
		internal ulong apiVersion;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrInstanceCreateInfo
	{
		internal int type;
		internal IntPtr next;
		internal ulong createFlags;
		internal XrApplicationInfo applicationInfo;
		internal uint enabledApiLayerCount;
		internal IntPtr enabledApiLayerNames;
		internal uint enabledExtensionCount;
		internal IntPtr enabledExtensionNames;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal unsafe struct XrExtensionProperties
	{
		internal int type;
		internal IntPtr next;
		internal fixed byte extensionName[128];
		internal uint extensionVersion;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal unsafe struct XrInstanceProperties
	{
		internal int type;
		internal IntPtr next;
		internal ulong runtimeVersion;
		internal fixed byte runtimeName[128];
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrSystemGetInfo
	{
		internal int type;
		internal IntPtr next;
		internal int formFactor;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrGraphicsRequirementsOpenGLKHR
	{
		internal int type;
		internal IntPtr next;
		internal ulong minApiVersionSupported;
		internal ulong maxApiVersionSupported;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal unsafe struct XrSystemProperties
	{
		internal int type;
		internal IntPtr next;
		internal ulong systemId;
		internal uint vendorId;
		internal fixed byte systemName[256];
		internal uint maxSwapchainImageHeight, maxSwapchainImageWidth, maxLayerCount;
		internal uint orientationTracking, positionTracking;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrGraphicsRequirementsD3D11KHR
	{
		internal int type;
		internal IntPtr next;
		/// <summary>The adapter's LUID (low part, then high part).</summary>
		internal long adapterLuid;
		internal int minFeatureLevel;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrGraphicsBindingD3D11KHR
	{
		internal int type;
		internal IntPtr next;
		internal IntPtr device;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrSwapchainImageD3D11KHR
	{
		internal int type;
		internal IntPtr next;
		internal IntPtr texture;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrGraphicsBindingOpenGLWin32KHR
	{
		internal int type;
		internal IntPtr next;
		internal IntPtr hDC;
		internal IntPtr hGLRC;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrSessionCreateInfo
	{
		internal int type;
		internal IntPtr next;
		internal ulong createFlags;
		internal ulong systemId;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrQuaternionf
	{
		internal float x, y, z, w;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrVector3f
	{
		internal float x, y, z;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrPosef
	{
		internal XrQuaternionf orientation;
		internal XrVector3f position;
		internal static XrPosef Identity => new XrPosef { orientation = new XrQuaternionf { w = 1.0f } };
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrFovf
	{
		internal float angleLeft, angleRight, angleUp, angleDown;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrReferenceSpaceCreateInfo
	{
		internal int type;
		internal IntPtr next;
		internal int referenceSpaceType;
		internal XrPosef poseInReferenceSpace;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrViewConfigurationView
	{
		internal int type;
		internal IntPtr next;
		internal uint recommendedImageRectWidth;
		internal uint maxImageRectWidth;
		internal uint recommendedImageRectHeight;
		internal uint maxImageRectHeight;
		internal uint recommendedSwapchainSampleCount;
		internal uint maxSwapchainSampleCount;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrSwapchainCreateInfo
	{
		internal int type;
		internal IntPtr next;
		internal ulong createFlags;
		internal ulong usageFlags;
		internal long format;
		internal uint sampleCount;
		internal uint width;
		internal uint height;
		internal uint faceCount;
		internal uint arraySize;
		internal uint mipCount;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrSwapchainImageOpenGLKHR
	{
		internal int type;
		internal IntPtr next;
		internal uint image;
	}

	/// <summary>Used for the acquire and release info structs, which carry nothing but type and next.</summary>
	[StructLayout(LayoutKind.Sequential)]
	internal struct XrBaseInfo
	{
		internal int type;
		internal IntPtr next;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrSwapchainImageWaitInfo
	{
		internal int type;
		internal IntPtr next;
		internal long timeout;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrSessionBeginInfo
	{
		internal int type;
		internal IntPtr next;
		internal int primaryViewConfigurationType;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrFrameState
	{
		internal int type;
		internal IntPtr next;
		internal long predictedDisplayTime;
		internal long predictedDisplayPeriod;
		internal uint shouldRender;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrViewLocateInfo
	{
		internal int type;
		internal IntPtr next;
		internal int viewConfigurationType;
		internal long displayTime;
		internal ulong space;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrViewState
	{
		internal int type;
		internal IntPtr next;
		internal ulong viewStateFlags;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrView
	{
		internal int type;
		internal IntPtr next;
		internal XrPosef pose;
		internal XrFovf fov;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrRect2Di
	{
		internal int x, y, width, height;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrSwapchainSubImage
	{
		internal ulong swapchain;
		internal XrRect2Di imageRect;
		internal uint imageArrayIndex;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrCompositionLayerProjectionView
	{
		internal int type;
		internal IntPtr next;
		internal XrPosef pose;
		internal XrFovf fov;
		internal XrSwapchainSubImage subImage;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrCompositionLayerProjection
	{
		internal int type;
		internal IntPtr next;
		internal ulong layerFlags;
		internal ulong space;
		internal uint viewCount;
		internal IntPtr views;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrFrameEndInfo
	{
		internal int type;
		internal IntPtr next;
		internal long displayTime;
		internal int environmentBlendMode;
		internal uint layerCount;
		internal IntPtr layers;
	}

	// ---- Controllers (actions) ----

	[StructLayout(LayoutKind.Sequential)]
	internal unsafe struct XrActionSetCreateInfo
	{
		internal int type;
		internal IntPtr next;
		internal fixed byte actionSetName[64];
		internal fixed byte localizedActionSetName[128];
		internal uint priority;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal unsafe struct XrActionCreateInfo
	{
		internal int type;
		internal IntPtr next;
		internal fixed byte actionName[64];
		internal int actionType;
		internal uint countSubactionPaths;
		internal ulong* subactionPaths;
		internal fixed byte localizedActionName[128];
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrActionSuggestedBinding
	{
		internal ulong action;
		internal ulong binding;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal unsafe struct XrInteractionProfileSuggestedBinding
	{
		internal int type;
		internal IntPtr next;
		internal ulong interactionProfile;
		internal uint countSuggestedBindings;
		internal XrActionSuggestedBinding* suggestedBindings;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal unsafe struct XrSessionActionSetsAttachInfo
	{
		internal int type;
		internal IntPtr next;
		internal uint countActionSets;
		internal ulong* actionSets;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrActionSpaceCreateInfo
	{
		internal int type;
		internal IntPtr next;
		internal ulong action;
		internal ulong subactionPath;
		internal XrPosef poseInActionSpace;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrActiveActionSet
	{
		internal ulong actionSet;
		internal ulong subactionPath;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal unsafe struct XrActionsSyncInfo
	{
		internal int type;
		internal IntPtr next;
		internal uint countActiveActionSets;
		internal XrActiveActionSet* activeActionSets;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrActionStateGetInfo
	{
		internal int type;
		internal IntPtr next;
		internal ulong action;
		internal ulong subactionPath;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrActionStateFloat
	{
		internal int type;
		internal IntPtr next;
		internal float currentState;
		internal uint changedSinceLastSync;
		internal long lastChangeTime;
		internal uint isActive;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrActionStateBoolean
	{
		internal int type;
		internal IntPtr next;
		internal uint currentState;
		internal uint changedSinceLastSync;
		internal long lastChangeTime;
		internal uint isActive;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrActionStateVector2f
	{
		internal int type;
		internal IntPtr next;
		internal float x;
		internal float y;
		internal uint changedSinceLastSync;
		internal long lastChangeTime;
		internal uint isActive;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrActionStatePose
	{
		internal int type;
		internal IntPtr next;
		internal uint isActive;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrSpaceLocation
	{
		internal int type;
		internal IntPtr next;
		internal ulong locationFlags;
		internal XrPosef pose;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrHapticActionInfo
	{
		internal int type;
		internal IntPtr next;
		internal ulong action;
		internal ulong subactionPath;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrHapticVibration
	{
		internal int type;
		internal IntPtr next;
		internal long duration;
		internal float frequency;
		internal float amplitude;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct XrInteractionProfileState
	{
		internal int type;
		internal IntPtr next;
		internal ulong interactionProfile;
	}

	/// <summary>The loader's exported core functions.</summary>
	internal static unsafe class Xr
	{
		private const string Lib = "openxr_loader";

		[DllImport(Lib)] internal static extern int xrEnumerateInstanceExtensionProperties(IntPtr layerName, uint capacity, out uint count, XrExtensionProperties* properties);
		[DllImport(Lib)] internal static extern int xrCreateInstance(ref XrInstanceCreateInfo info, out ulong instance);
		[DllImport(Lib)] internal static extern int xrDestroyInstance(ulong instance);
		[DllImport(Lib)] internal static extern int xrGetInstanceProperties(ulong instance, ref XrInstanceProperties properties);
		[DllImport(Lib)] internal static extern int xrGetInstanceProcAddr(ulong instance, [MarshalAs(UnmanagedType.LPStr)] string name, out IntPtr function);
		[DllImport(Lib)] internal static extern int xrResultToString(ulong instance, int result, byte* buffer);
		[DllImport(Lib)] internal static extern int xrGetSystem(ulong instance, ref XrSystemGetInfo info, out ulong systemId);
		[DllImport(Lib)] internal static extern int xrGetSystemProperties(ulong instance, ulong systemId, ref XrSystemProperties properties);
		[DllImport(Lib)] internal static extern int xrEnumerateViewConfigurationViews(ulong instance, ulong systemId, int viewConfigurationType, uint capacity, out uint count, XrViewConfigurationView* views);
		[DllImport(Lib)] internal static extern int xrCreateSession(ulong instance, ref XrSessionCreateInfo info, out ulong session);
		[DllImport(Lib)] internal static extern int xrDestroySession(ulong session);
		[DllImport(Lib)] internal static extern int xrBeginSession(ulong session, ref XrSessionBeginInfo info);
		[DllImport(Lib)] internal static extern int xrEndSession(ulong session);
		[DllImport(Lib)] internal static extern int xrCreateReferenceSpace(ulong session, ref XrReferenceSpaceCreateInfo info, out ulong space);
		[DllImport(Lib)] internal static extern int xrDestroySpace(ulong space);
		[DllImport(Lib)] internal static extern int xrEnumerateSwapchainFormats(ulong session, uint capacity, out uint count, long* formats);
		[DllImport(Lib)] internal static extern int xrCreateSwapchain(ulong session, ref XrSwapchainCreateInfo info, out ulong swapchain);
		[DllImport(Lib)] internal static extern int xrDestroySwapchain(ulong swapchain);
		[DllImport(Lib)] internal static extern int xrEnumerateSwapchainImages(ulong swapchain, uint capacity, out uint count, XrSwapchainImageOpenGLKHR* images);
		[DllImport(Lib, EntryPoint = "xrEnumerateSwapchainImages")] internal static extern int xrEnumerateSwapchainImagesD3D11(ulong swapchain, uint capacity, out uint count, XrSwapchainImageD3D11KHR* images);
		[DllImport(Lib)] internal static extern int xrAcquireSwapchainImage(ulong swapchain, ref XrBaseInfo info, out uint index);
		[DllImport(Lib)] internal static extern int xrWaitSwapchainImage(ulong swapchain, ref XrSwapchainImageWaitInfo info);
		[DllImport(Lib)] internal static extern int xrReleaseSwapchainImage(ulong swapchain, ref XrBaseInfo info);
		[DllImport(Lib)] internal static extern int xrPollEvent(ulong instance, byte* eventData);
		[DllImport(Lib)] internal static extern int xrWaitFrame(ulong session, ref XrBaseInfo info, ref XrFrameState state);
		[DllImport(Lib)] internal static extern int xrBeginFrame(ulong session, ref XrBaseInfo info);
		[DllImport(Lib)] internal static extern int xrEndFrame(ulong session, ref XrFrameEndInfo info);
		[DllImport(Lib)] internal static extern int xrLocateViews(ulong session, ref XrViewLocateInfo info, ref XrViewState state, uint capacity, out uint count, XrView* views);
		[DllImport(Lib)] internal static extern int xrStringToPath(ulong instance, [MarshalAs(UnmanagedType.LPStr)] string pathString, out ulong path);
		[DllImport(Lib)] internal static extern int xrPathToString(ulong instance, ulong path, uint capacity, out uint count, byte* buffer);
		[DllImport(Lib)] internal static extern int xrCreateActionSet(ulong instance, ref XrActionSetCreateInfo info, out ulong actionSet);
		[DllImport(Lib)] internal static extern int xrDestroyActionSet(ulong actionSet);
		[DllImport(Lib)] internal static extern int xrCreateAction(ulong actionSet, ref XrActionCreateInfo info, out ulong action);
		[DllImport(Lib)] internal static extern int xrSuggestInteractionProfileBindings(ulong instance, ref XrInteractionProfileSuggestedBinding info);
		[DllImport(Lib)] internal static extern int xrAttachSessionActionSets(ulong session, ref XrSessionActionSetsAttachInfo info);
		[DllImport(Lib)] internal static extern int xrCreateActionSpace(ulong session, ref XrActionSpaceCreateInfo info, out ulong space);
		[DllImport(Lib)] internal static extern int xrSyncActions(ulong session, ref XrActionsSyncInfo info);
		[DllImport(Lib)] internal static extern int xrGetActionStateBoolean(ulong session, ref XrActionStateGetInfo info, ref XrActionStateBoolean state);
		[DllImport(Lib)] internal static extern int xrGetActionStateFloat(ulong session, ref XrActionStateGetInfo info, ref XrActionStateFloat state);
		[DllImport(Lib)] internal static extern int xrGetActionStateVector2f(ulong session, ref XrActionStateGetInfo info, ref XrActionStateVector2f state);
		[DllImport(Lib)] internal static extern int xrGetActionStatePose(ulong session, ref XrActionStateGetInfo info, ref XrActionStatePose state);
		[DllImport(Lib)] internal static extern int xrLocateSpace(ulong space, ulong baseSpace, long time, ref XrSpaceLocation location);
		[DllImport(Lib)] internal static extern int xrApplyHapticFeedback(ulong session, ref XrHapticActionInfo info, ref XrHapticVibration feedback);
		[DllImport(Lib)] internal static extern int xrGetCurrentInteractionProfile(ulong session, ulong topLevelUserPath, ref XrInteractionProfileState state);

		/// <summary>xrGetOpenGLGraphicsRequirementsKHR is an extension function, so it is looked up at run time.</summary>
		[UnmanagedFunctionPointer(CallingConvention.Winapi)]
		internal delegate int GetOpenGLGraphicsRequirementsKHR(ulong instance, ulong systemId, ref XrGraphicsRequirementsOpenGLKHR requirements);

		[UnmanagedFunctionPointer(CallingConvention.Winapi)]
		internal delegate int GetD3D11GraphicsRequirementsKHR(ulong instance, ulong systemId, ref XrGraphicsRequirementsD3D11KHR requirements);

		internal static string VersionString(ulong v) => $"{v >> 48}.{(v >> 32) & 0xffff}.{v & 0xffffffff}";

		internal static string ReadString(byte* p, int max)
		{
			int n = 0;
			while (n < max && p[n] != 0) n++;
			return System.Text.Encoding.UTF8.GetString(p, n);
		}

		internal static void WriteString(byte* p, int max, string s)
		{
			byte[] b = System.Text.Encoding.UTF8.GetBytes(s);
			int n = Math.Min(b.Length, max - 1);
			for (int i = 0; i < n; i++) p[i] = b[i];
			p[n] = 0;
		}
	}
}
