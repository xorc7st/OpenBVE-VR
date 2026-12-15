// OpenBVE VR: Touch controller input through OpenXR actions.
// One action set, bound for the Oculus Touch profile (Quest 2 over Link / Air Link).
using System;
using System.Text;

namespace OpenBveVr
{
	/// <summary>What one controller is doing this frame.</summary>
	public struct VrHandState
	{
		/// <summary>True when the grip pose below is tracked this frame.</summary>
		public bool PoseValid;
		/// <summary>Grip pose in the play space: position in metres (x right, y up, z back) and orientation.</summary>
		public double Px, Py, Pz, Qx, Qy, Qz, Qw;
		/// <summary>True when the aim pose below is tracked this frame.</summary>
		public bool AimValid;
		/// <summary>Aim pose in the play space: the controller's pointing ray starts at A and runs along its -z
		/// (the runtime's own calibration for laser pointers).</summary>
		public double Ax, Ay, Az, AQx, AQy, AQz, AQw;
		/// <summary>Grip (squeeze) button, 0 to 1.</summary>
		public float Grip;
		/// <summary>Index trigger, 0 to 1.</summary>
		public float Trigger;
		/// <summary>Index finger resting on the trigger.</summary>
		public bool TriggerTouch;
		/// <summary>Thumb on the thumb rest, the stick or a face button.</summary>
		public bool ThumbTouch;
		/// <summary>Lower face button (X on the left, A on the right).</summary>
		public bool Primary;
		/// <summary>Upper face button (Y on the left, B on the right).</summary>
		public bool Secondary;
		/// <summary>Thumbstick pressed in.</summary>
		public bool StickClick;
		/// <summary>Thumbstick position, -1 to 1 (x right, y forward).</summary>
		public float StickX, StickY;
		/// <summary>Menu button (left controller only).</summary>
		public bool Menu;
	}

	/// <summary>The two Touch controllers.</summary>
	public sealed unsafe class VrInput : IDisposable
	{
		private readonly VrSession.LogFunction log;
		private readonly ulong instance;
		private readonly ulong session;
		private readonly ulong playSpace;
		private ulong actionSet;
		private readonly ulong[] handPaths = new ulong[2];
		private readonly ulong[] gripSpaces = new ulong[2];
		private readonly ulong[] aimSpaces = new ulong[2];
		private ulong aimPose;
		private ulong gripPose, squeeze, trigger, triggerTouch, thumbTouch, primary, secondary, stickClick, stick, menu, haptic;
		private readonly VrHandState[] hands = new VrHandState[2];
		private readonly bool[] everTracked = new bool[2];

		/// <summary>True once the actions are set up and attached.</summary>
		public bool Ready { get; private set; }

		/// <summary>The controller state from the last Update: 0 = left, 1 = right.</summary>
		public VrHandState Hand(int index) => hands[index];

		internal VrInput(ulong instance, ulong session, ulong playSpace, VrSession.LogFunction log)
		{
			this.instance = instance;
			this.session = session;
			this.playSpace = playSpace;
			this.log = log;
			try
			{
				Ready = Create();
			}
			catch (Exception ex)
			{
				log("VR: controllers could not be set up: " + ex.Message);
				Ready = false;
			}
			if (!Ready)
			{
				log("VR: no controller input; the headset view still works.");
			}
		}

		private ulong Path(string path)
		{
			int r = Xr.xrStringToPath(instance, path, out ulong p);
			if (r < 0)
			{
				throw new InvalidOperationException("bad path " + path + " (" + r + ")");
			}
			return p;
		}

		private static void Copy(byte* target, int capacity, string text)
		{
			byte[] bytes = Encoding.UTF8.GetBytes(text);
			int n = Math.Min(bytes.Length, capacity - 1);
			for (int i = 0; i < n; i++) target[i] = bytes[i];
			target[n] = 0;
		}

		private ulong CreateAction(string name, string label, int type)
		{
			XrActionCreateInfo info = new XrActionCreateInfo { type = XrType.ActionCreateInfo, actionType = type, countSubactionPaths = 2 };
			Copy(info.actionName, 64, name);
			Copy(info.localizedActionName, 128, label);
			fixed (ulong* paths = handPaths)
			{
				info.subactionPaths = paths;
				int r = Xr.xrCreateAction(actionSet, ref info, out ulong action);
				if (r < 0)
				{
					throw new InvalidOperationException("action " + name + " (" + r + ")");
				}
				return action;
			}
		}

		private bool Create()
		{
			handPaths[0] = Path("/user/hand/left");
			handPaths[1] = Path("/user/hand/right");

			XrActionSetCreateInfo setInfo = new XrActionSetCreateInfo { type = XrType.ActionSetCreateInfo, priority = 0 };
			Copy(setInfo.actionSetName, 64, "cab");
			Copy(setInfo.localizedActionSetName, 128, "Driving the train");
			if (Xr.xrCreateActionSet(instance, ref setInfo, out actionSet) < 0)
			{
				return false;
			}

			gripPose = CreateAction("hand_pose", "Hand position", XrConst.ActionTypePose);
			aimPose = CreateAction("aim_pose", "Pointing", XrConst.ActionTypePose);
			squeeze = CreateAction("grip", "Grip", XrConst.ActionTypeFloat);
			trigger = CreateAction("trigger", "Index finger", XrConst.ActionTypeFloat);
			triggerTouch = CreateAction("trigger_touch", "Index finger resting", XrConst.ActionTypeBoolean);
			thumbTouch = CreateAction("thumb_touch", "Thumb resting", XrConst.ActionTypeBoolean);
			primary = CreateAction("primary", "Lower button (A / X)", XrConst.ActionTypeBoolean);
			secondary = CreateAction("secondary", "Upper button (B / Y)", XrConst.ActionTypeBoolean);
			stickClick = CreateAction("stick_click", "Thumbstick press", XrConst.ActionTypeBoolean);
			stick = CreateAction("stick", "Thumbstick", XrConst.ActionTypeVector2f);
			menu = CreateAction("menu", "Menu", XrConst.ActionTypeBoolean);
			haptic = CreateAction("haptic", "Vibration", XrConst.ActionTypeVibration);

			// Oculus Touch: Quest 2, Quest Pro and Rift S controllers over Link.
			string[] side = { "/user/hand/left", "/user/hand/right" };
			var b = new System.Collections.Generic.List<XrActionSuggestedBinding>();
			void Bind(ulong action, string path) => b.Add(new XrActionSuggestedBinding { action = action, binding = Path(path) });
			for (int h = 0; h < 2; h++)
			{
				string s = side[h];
				Bind(gripPose, s + "/input/grip/pose");
				Bind(aimPose, s + "/input/aim/pose");
				Bind(squeeze, s + "/input/squeeze/value");
				Bind(trigger, s + "/input/trigger/value");
				Bind(triggerTouch, s + "/input/trigger/touch");
				Bind(thumbTouch, s + "/input/thumbrest/touch");
				Bind(thumbTouch, s + "/input/thumbstick/touch");
				Bind(thumbTouch, s + (h == 0 ? "/input/x/touch" : "/input/a/touch"));
				Bind(thumbTouch, s + (h == 0 ? "/input/y/touch" : "/input/b/touch"));
				Bind(primary, s + (h == 0 ? "/input/x/click" : "/input/a/click"));
				Bind(secondary, s + (h == 0 ? "/input/y/click" : "/input/b/click"));
				Bind(stickClick, s + "/input/thumbstick/click");
				Bind(stick, s + "/input/thumbstick");
				Bind(haptic, s + "/output/haptic");
			}
			Bind(menu, "/user/hand/left/input/menu/click");

			XrActionSuggestedBinding[] bindings = b.ToArray();
			fixed (XrActionSuggestedBinding* p = bindings)
			{
				XrInteractionProfileSuggestedBinding suggest = new XrInteractionProfileSuggestedBinding
				{
					type = XrType.InteractionProfileSuggestedBinding,
					interactionProfile = Path("/interaction_profiles/oculus/touch_controller"),
					countSuggestedBindings = (uint)bindings.Length,
					suggestedBindings = p
				};
				int r = Xr.xrSuggestInteractionProfileBindings(instance, ref suggest);
				if (r < 0)
				{
					log("VR: the runtime refused the Touch controller bindings (" + r + ").");
					return false;
				}
			}

			ulong set = actionSet;
			XrSessionActionSetsAttachInfo attach = new XrSessionActionSetsAttachInfo { type = XrType.SessionActionSetsAttachInfo, countActionSets = 1, actionSets = &set };
			if (Xr.xrAttachSessionActionSets(session, ref attach) < 0)
			{
				log("VR: could not attach the controller actions.");
				return false;
			}

			for (int h = 0; h < 2; h++)
			{
				XrActionSpaceCreateInfo spaceInfo = new XrActionSpaceCreateInfo
				{
					type = XrType.ActionSpaceCreateInfo,
					action = gripPose,
					subactionPath = handPaths[h],
					poseInActionSpace = XrPosef.Identity
				};
				if (Xr.xrCreateActionSpace(session, ref spaceInfo, out gripSpaces[h]) < 0)
				{
					log("VR: could not create the hand space.");
					return false;
				}
				spaceInfo.action = aimPose;
				if (Xr.xrCreateActionSpace(session, ref spaceInfo, out aimSpaces[h]) < 0)
				{
					aimSpaces[h] = 0;
					log("VR: could not create the pointing space (the menu points from the grip instead).");
				}
			}
			log("VR: Touch controller actions ready.");
			return true;
		}

		private float GetFloat(ulong action, int h)
		{
			XrActionStateGetInfo info = new XrActionStateGetInfo { type = XrType.ActionStateGetInfo, action = action, subactionPath = handPaths[h] };
			XrActionStateFloat state = new XrActionStateFloat { type = XrType.ActionStateFloat };
			return Xr.xrGetActionStateFloat(session, ref info, ref state) >= 0 && state.isActive != 0 ? state.currentState : 0.0f;
		}

		private bool GetBool(ulong action, int h)
		{
			XrActionStateGetInfo info = new XrActionStateGetInfo { type = XrType.ActionStateGetInfo, action = action, subactionPath = handPaths[h] };
			XrActionStateBoolean state = new XrActionStateBoolean { type = XrType.ActionStateBoolean };
			return Xr.xrGetActionStateBoolean(session, ref info, ref state) >= 0 && state.isActive != 0 && state.currentState != 0;
		}

		/// <summary>Reads both controllers, with poses predicted for the given display time. Call once per frame after xrWaitFrame.</summary>
		internal void Update(long displayTime, bool focused)
		{
			if (!Ready)
			{
				return;
			}
			bool synced = false;
			if (focused)
			{
				XrActiveActionSet active = new XrActiveActionSet { actionSet = actionSet, subactionPath = 0 };
				XrActionsSyncInfo sync = new XrActionsSyncInfo { type = XrType.ActionsSyncInfo, countActiveActionSets = 1, activeActionSets = &active };
				synced = Xr.xrSyncActions(session, ref sync) >= 0;
			}
			for (int h = 0; h < 2; h++)
			{
				VrHandState s = new VrHandState();
				if (synced)
				{
					s.Grip = GetFloat(squeeze, h);
					s.Trigger = GetFloat(trigger, h);
					s.TriggerTouch = GetBool(triggerTouch, h) || s.Trigger > 0.05f;
					s.ThumbTouch = GetBool(thumbTouch, h);
					s.Primary = GetBool(primary, h);
					s.Secondary = GetBool(secondary, h);
					s.StickClick = GetBool(stickClick, h);
					s.Menu = h == 0 && GetBool(menu, h);
					XrActionStateGetInfo info = new XrActionStateGetInfo { type = XrType.ActionStateGetInfo, action = stick, subactionPath = handPaths[h] };
					XrActionStateVector2f v = new XrActionStateVector2f { type = XrType.ActionStateVector2f };
					if (Xr.xrGetActionStateVector2f(session, ref info, ref v) >= 0 && v.isActive != 0)
					{
						s.StickX = v.x;
						s.StickY = v.y;
					}
				}
				// Poses can be located while the session is visible but not focused (e.g. the Oculus menu is up).
				XrSpaceLocation location = new XrSpaceLocation { type = XrType.SpaceLocation };
				if (Xr.xrLocateSpace(gripSpaces[h], playSpace, displayTime, ref location) >= 0)
				{
					const ulong both = XrConst.SpaceLocationOrientationValid | XrConst.SpaceLocationPositionValid;
					if ((location.locationFlags & both) == both)
					{
						s.PoseValid = true;
						s.Px = location.pose.position.x; s.Py = location.pose.position.y; s.Pz = location.pose.position.z;
						s.Qx = location.pose.orientation.x; s.Qy = location.pose.orientation.y; s.Qz = location.pose.orientation.z; s.Qw = location.pose.orientation.w;
					}
				}
				if (aimSpaces[h] != 0)
				{
					XrSpaceLocation aim = new XrSpaceLocation { type = XrType.SpaceLocation };
					if (Xr.xrLocateSpace(aimSpaces[h], playSpace, displayTime, ref aim) >= 0 && (aim.locationFlags & (XrConst.SpaceLocationOrientationValid | XrConst.SpaceLocationPositionValid)) == (XrConst.SpaceLocationOrientationValid | XrConst.SpaceLocationPositionValid))
					{
						s.AimValid = true;
						s.Ax = aim.pose.position.x; s.Ay = aim.pose.position.y; s.Az = aim.pose.position.z;
						s.AQx = aim.pose.orientation.x; s.AQy = aim.pose.orientation.y; s.AQz = aim.pose.orientation.z; s.AQw = aim.pose.orientation.w;
					}
				}
				if (s.PoseValid && !everTracked[h])
				{
					everTracked[h] = true;
					log("VR: " + (h == 0 ? "left" : "right") + " controller found.");
				}
				hands[h] = s;
			}
		}

		/// <summary>Buzzes one controller.</summary>
		/// <param name="hand">0 = left, 1 = right.</param>
		/// <param name="amplitude">Strength, 0 to 1.</param>
		/// <param name="seconds">How long; 0 or less gives the shortest pulse the controller can make.</param>
		/// <param name="frequency">Hz, or 0 to let the runtime choose.</param>
		public void Vibrate(int hand, float amplitude, double seconds, float frequency = 0.0f)
		{
			if (!Ready || hand < 0 || hand > 1)
			{
				return;
			}
			XrHapticActionInfo info = new XrHapticActionInfo { type = XrType.HapticActionInfo, action = haptic, subactionPath = handPaths[hand] };
			XrHapticVibration vibration = new XrHapticVibration
			{
				type = XrType.HapticVibration,
				duration = seconds > 0 ? (long)(seconds * 1e9) : XrConst.MinHapticDuration,
				frequency = frequency,
				amplitude = Math.Max(0.0f, Math.Min(1.0f, amplitude))
			};
			Xr.xrApplyHapticFeedback(session, ref info, ref vibration);
		}

		/// <summary>Logs which controller profile the runtime is using for each hand.</summary>
		internal void LogProfiles()
		{
			if (!Ready)
			{
				return;
			}
			byte* buffer = stackalloc byte[256];
			for (int h = 0; h < 2; h++)
			{
				XrInteractionProfileState state = new XrInteractionProfileState { type = XrType.InteractionProfileState };
				if (Xr.xrGetCurrentInteractionProfile(session, handPaths[h], ref state) < 0)
				{
					continue;
				}
				string name = "none";
				if (state.interactionProfile != 0 && Xr.xrPathToString(instance, state.interactionProfile, 256, out uint count, buffer) >= 0)
				{
					name = Xr.ReadString(buffer, 256);
				}
				log("VR: " + (h == 0 ? "left" : "right") + " hand profile: " + name);
			}
		}

		public void Dispose()
		{
			for (int h = 0; h < 2; h++)
			{
				if (gripSpaces[h] != 0)
				{
					Xr.xrDestroySpace(gripSpaces[h]);
					gripSpaces[h] = 0;
				}
				if (aimSpaces[h] != 0)
				{
					Xr.xrDestroySpace(aimSpaces[h]);
					aimSpaces[h] = 0;
				}
			}
			if (actionSet != 0)
			{
				// Destroying the set destroys its actions.
				Xr.xrDestroyActionSet(actionSet);
				actionSet = 0;
			}
			Ready = false;
		}
	}
}
