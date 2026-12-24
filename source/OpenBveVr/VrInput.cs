// OpenBVE VR: controller input through OpenXR actions.
// One action set, with suggested bindings for every major PC VR controller (DESIGN §17.23): Meta Touch (Quest, Rift),
// Valve Index, HTC Vive wands, Windows Mixed Reality and HP Reverb G2, Samsung Odyssey, Vive Cosmos and Focus 3,
// Pico 4, and the plain "simple controller" any runtime has. The game reads the same actions whatever the controller:
// grip, trigger, the lower and upper buttons (A/X, B/Y), the stick and its click.
using System;
using System.Collections.Generic;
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

	/// <summary>The two controllers.</summary>
	public sealed unsafe class VrInput : IDisposable
	{
		/// <summary>OpenXR extensions for controllers that aren't in the core spec: enabled on the instance when the runtime
		/// has them, so their bindings below can be suggested.</summary>
		internal static readonly string[] ControllerExtensions =
		{
			"XR_EXT_hp_mixed_reality_controller",
			"XR_EXT_samsung_odyssey_controller",
			"XR_HTC_vive_cosmos_controller_interaction",
			"XR_HTC_vive_focus3_controller_interaction",
			"XR_BD_controller_interaction",
		};
		private readonly HashSet<string> extensions;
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

		/// <summary>No hands: the headset has stopped showing the game.</summary>
		public void Clear()
		{
			hands[0] = hands[1] = new VrHandState();
			seenAt[0] = seenAt[1] = 0;
		}

		// where each controller was last seen, and when (display time, nanoseconds; 0 = not since it was last ours)
		private readonly VrHandState[] seen = new VrHandState[2];
		private readonly long[] seenAt = new long[2];
		/// <summary>The headset loses sight of a controller now and then (one hand behind the other, or down by your side). For
		/// this long (nanoseconds) it's taken to be where it was last seen, so the hand doesn't drop what it holds
		/// (DESIGN §17.44).</summary>
		public const long OutOfSight = 300000000;

		/// <summary>One controller's state for this frame; a place it doesn't give is the last one, for a moment.</summary>
		public void Take(int h, VrHandState s, long time)
		{
			if (s.PoseValid)
			{
				seen[h] = s;
				seenAt[h] = Math.Max(1, time);
			}
			else if (seenAt[h] != 0 && time - seenAt[h] <= OutOfSight)
			{
				VrHandState l = seen[h];
				s.PoseValid = true;
				s.Px = l.Px; s.Py = l.Py; s.Pz = l.Pz;
				s.Qx = l.Qx; s.Qy = l.Qy; s.Qz = l.Qz; s.Qw = l.Qw;
				if (!s.AimValid && l.AimValid)
				{
					s.AimValid = true;
					s.Ax = l.Ax; s.Ay = l.Ay; s.Az = l.Az;
					s.AQx = l.AQx; s.AQy = l.AQy; s.AQz = l.AQz; s.AQw = l.AQw;
				}
			}
			hands[h] = s;
		}

		/// <summary>Controllers without a headset, for the self-test: their states are put in with Take.</summary>
		public static VrInput MadeUp() => new VrInput { Ready = true };

		/// <summary>The controller state from the last Update: 0 = left, 1 = right.</summary>
		public VrHandState Hand(int index) => hands[index];

		internal VrInput(ulong instance, ulong session, ulong playSpace, VrSession.LogFunction log, HashSet<string> extensions)
		{
			this.extensions = extensions ?? new HashSet<string>();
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

		/// <summary>No runtime: for a look at the bindings only (Lacking), or made-up controllers (MadeUp).</summary>
		private VrInput()
		{
			trigger = 1;
			menu = 2;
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

			int accepted = 0;
			List<string> refused = new List<string>();
			foreach (Profile profile in Profiles())
			{
				if (profile.Extension != null && !extensions.Contains(profile.Extension))
				{
					continue;
				}
				string why = Suggest(profile);
				if (why == null) accepted++;
				else refused.Add(profile.Name + " (" + why + ")");
			}
			if (refused.Count > 0)
			{
				log("VR: the runtime refused the bindings for " + string.Join(", ", refused) + ".");
			}
			if (accepted == 0)
			{
				return false;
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
			log("VR: controller actions ready (" + accepted + " controller types bound).");
			return true;
		}

		/// <summary>One controller type's suggested bindings: (action, hand: 0 left, 1 right, -1 both, input path).</summary>
		private sealed class Profile
		{
			internal string Name, Path, Extension;
			internal readonly List<KeyValuePair<ulong, string>> Bindings = new List<KeyValuePair<ulong, string>>();
			private Profile Add(ulong action, int hand, string input)
			{
				if (hand <= 0) Bindings.Add(new KeyValuePair<ulong, string>(action, "/user/hand/left" + input));
				if (hand != 0) Bindings.Add(new KeyValuePair<ulong, string>(action, "/user/hand/right" + input));
				return this;
			}
			internal Profile Both(ulong action, string input) => Add(action, -1, input);
			internal Profile Left(ulong action, string input) => Add(action, 0, input);
			internal Profile Right(ulong action, string input) => Add(action, 1, input);
		}

		/// <summary>Every controller type, with the game's actions on the buttons it has. The jobs: grip holds, the trigger
		/// presses and points; the lower button (A/X) works the doors on a train you drive yourself; the left upper button
		/// (Y) held changes player size and walking speed; the left stick (or trackpad) walks and its click held sits or
		/// stands; the right stick turns. Controllers without A/B/X/Y use their menu button and trackpad click instead.</summary>
		/// <summary>The controller types that lack something the game can't do without: a trigger and a menu button (the
		/// self-test; without a menu button there is no way to pause, change a setting or leave).</summary>
		public static List<string> Lacking()
		{
			List<string> bad = new List<string>();
			foreach (Profile p in new VrInput().Profiles())
			{
				if (!p.Bindings.Exists(b => b.Key == 1)) bad.Add(p.Name + ": no trigger");
				if (!p.Bindings.Exists(b => b.Key == 2 && b.Value.StartsWith("/user/hand/left"))) bad.Add(p.Name + ": no menu button on the left hand");
			}
			return bad;
		}

		private IEnumerable<Profile> Profiles()
		{
			Profile P(string name, string path, string extension = null) =>
				new Profile { Name = name, Path = path, Extension = extension }
					.Both(gripPose, "/input/grip/pose").Both(aimPose, "/input/aim/pose").Both(haptic, "/output/haptic");

			// Meta Touch: Quest 1/2/3/Pro and Rift S over Link, Air Link, Virtual Desktop or SteamVR.
			yield return P("Meta Touch", "/interaction_profiles/oculus/touch_controller")
				.Both(squeeze, "/input/squeeze/value").Both(trigger, "/input/trigger/value").Both(triggerTouch, "/input/trigger/touch")
				.Both(thumbTouch, "/input/thumbrest/touch").Both(thumbTouch, "/input/thumbstick/touch")
				.Left(thumbTouch, "/input/x/touch").Left(thumbTouch, "/input/y/touch").Right(thumbTouch, "/input/a/touch").Right(thumbTouch, "/input/b/touch")
				.Left(primary, "/input/x/click").Left(secondary, "/input/y/click").Right(primary, "/input/a/click").Right(secondary, "/input/b/click")
				.Both(stickClick, "/input/thumbstick/click").Both(stick, "/input/thumbstick").Left(menu, "/input/menu/click");

			// Valve Index (Knuckles): A and B on each hand, a stick and a trackpad.
			yield return P("Valve Index", "/interaction_profiles/valve/index_controller")
				.Both(squeeze, "/input/squeeze/value").Both(trigger, "/input/trigger/value").Both(triggerTouch, "/input/trigger/touch")
				.Both(thumbTouch, "/input/thumbstick/touch").Both(thumbTouch, "/input/trackpad/touch").Both(thumbTouch, "/input/a/touch").Both(thumbTouch, "/input/b/touch")
				.Both(primary, "/input/a/click").Both(secondary, "/input/b/click")
				.Both(stickClick, "/input/thumbstick/click").Both(stick, "/input/thumbstick")
				.Left(menu, "/input/trackpad/force"); // it has no menu button for games: the left trackpad, pressed

			// HTC Vive / Vive Pro wands: a trackpad instead of a stick, a menu button instead of A/B/X/Y.
			yield return P("HTC Vive", "/interaction_profiles/htc/vive_controller")
				.Both(squeeze, "/input/squeeze/click").Both(trigger, "/input/trigger/value")
				.Both(thumbTouch, "/input/trackpad/touch").Both(stick, "/input/trackpad").Both(stickClick, "/input/trackpad/click")
				.Left(secondary, "/input/menu/click").Left(menu, "/input/menu/click").Right(primary, "/input/menu/click");

			// Windows Mixed Reality (and Samsung Odyssey): a stick and a trackpad, a menu button.
			foreach (string[] wmr in new[]
			{
				new[] { "Windows Mixed Reality", "/interaction_profiles/microsoft/motion_controller", null },
				new[] { "Samsung Odyssey", "/interaction_profiles/samsung/odyssey_controller", "XR_EXT_samsung_odyssey_controller" },
			})
			{
				yield return P(wmr[0], wmr[1], wmr[2])
					.Both(squeeze, "/input/squeeze/click").Both(trigger, "/input/trigger/value")
					.Both(stick, "/input/thumbstick").Both(stickClick, "/input/thumbstick/click")
					.Both(thumbTouch, "/input/trackpad/touch").Both(primary, "/input/trackpad/click")
					.Both(secondary, "/input/menu/click").Left(menu, "/input/menu/click");
			}

			// HP Reverb G2: A/B/X/Y and a stick, like Touch, without the touch sensors.
			yield return P("HP Reverb G2", "/interaction_profiles/hp/mixed_reality_controller", "XR_EXT_hp_mixed_reality_controller")
				.Both(squeeze, "/input/squeeze/value").Both(trigger, "/input/trigger/value")
				.Left(primary, "/input/x/click").Left(secondary, "/input/y/click").Right(primary, "/input/a/click").Right(secondary, "/input/b/click")
				.Both(stickClick, "/input/thumbstick/click").Both(stick, "/input/thumbstick").Both(menu, "/input/menu/click");

			// HTC Vive Cosmos.
			yield return P("HTC Vive Cosmos", "/interaction_profiles/htc/vive_cosmos_controller", "XR_HTC_vive_cosmos_controller_interaction")
				.Both(squeeze, "/input/squeeze/click").Both(trigger, "/input/trigger/value").Both(thumbTouch, "/input/thumbstick/touch")
				.Left(primary, "/input/x/click").Left(secondary, "/input/y/click").Right(primary, "/input/a/click").Right(secondary, "/input/b/click")
				.Both(stickClick, "/input/thumbstick/click").Both(stick, "/input/thumbstick").Left(menu, "/input/menu/click");

			// HTC Vive Focus 3 / XR Elite.
			yield return P("HTC Vive Focus 3", "/interaction_profiles/htc/vive_focus3_controller", "XR_HTC_vive_focus3_controller_interaction")
				.Both(squeeze, "/input/squeeze/click").Both(trigger, "/input/trigger/value").Both(triggerTouch, "/input/trigger/touch")
				.Both(thumbTouch, "/input/thumbstick/touch").Both(thumbTouch, "/input/thumbrest/touch")
				.Left(primary, "/input/x/click").Left(secondary, "/input/y/click").Right(primary, "/input/a/click").Right(secondary, "/input/b/click")
				.Both(stickClick, "/input/thumbstick/click").Both(stick, "/input/thumbstick").Left(menu, "/input/menu/click");

			// Pico 4 (on a runtime that has it; over SteamVR it shows as Touch).
			yield return P("Pico 4", "/interaction_profiles/bytedance/pico4_controller", "XR_BD_controller_interaction")
				.Both(squeeze, "/input/squeeze/value").Both(trigger, "/input/trigger/value").Both(triggerTouch, "/input/trigger/touch")
				.Both(thumbTouch, "/input/thumbstick/touch")
				.Left(thumbTouch, "/input/x/touch").Left(thumbTouch, "/input/y/touch").Right(thumbTouch, "/input/a/touch").Right(thumbTouch, "/input/b/touch")
				.Left(primary, "/input/x/click").Left(secondary, "/input/y/click").Right(primary, "/input/a/click").Right(secondary, "/input/b/click")
				.Both(stickClick, "/input/thumbstick/click").Both(stick, "/input/thumbstick").Left(menu, "/input/menu/click");

			// Anything else: the core "simple controller" (a select button and a menu button) every runtime maps.
			yield return P("simple controller", "/interaction_profiles/khr/simple_controller")
				.Both(trigger, "/input/select/click").Both(menu, "/input/menu/click");
		}

		/// <summary>Suggests one controller type's bindings. Returns null when the runtime takes them, else why not.</summary>
		private string Suggest(Profile profile)
		{
			XrActionSuggestedBinding[] bindings = new XrActionSuggestedBinding[profile.Bindings.Count];
			ulong profilePath;
			try
			{
				for (int i = 0; i < bindings.Length; i++)
				{
					bindings[i] = new XrActionSuggestedBinding { action = profile.Bindings[i].Key, binding = Path(profile.Bindings[i].Value) };
				}
				profilePath = Path(profile.Path);
			}
			catch (InvalidOperationException ex)
			{
				return ex.Message;
			}
			fixed (XrActionSuggestedBinding* p = bindings)
			{
				XrInteractionProfileSuggestedBinding suggest = new XrInteractionProfileSuggestedBinding
				{
					type = XrType.InteractionProfileSuggestedBinding,
					interactionProfile = profilePath,
					countSuggestedBindings = (uint)bindings.Length,
					suggestedBindings = p
				};
				int r = Xr.xrSuggestInteractionProfileBindings(instance, ref suggest);
				return r >= 0 ? null : "error " + r;
			}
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
			if (!synced)
			{
				// The headset's own menu is up, or it's off: the controllers belong to that, not to the cab. The hands are
				// gone from the game, so they let go of what they held and can't press anything (DESIGN §17.44).
				Clear();
				return;
			}
			for (int h = 0; h < 2; h++)
			{
				VrHandState s = new VrHandState
				{
					Grip = GetFloat(squeeze, h),
					Trigger = GetFloat(trigger, h),
					ThumbTouch = GetBool(thumbTouch, h),
					Primary = GetBool(primary, h),
					Secondary = GetBool(secondary, h),
					StickClick = GetBool(stickClick, h),
					Menu = h == 0 && GetBool(menu, h)
				};
				s.TriggerTouch = GetBool(triggerTouch, h) || s.Trigger > 0.05f;
				XrActionStateGetInfo info = new XrActionStateGetInfo { type = XrType.ActionStateGetInfo, action = stick, subactionPath = handPaths[h] };
				XrActionStateVector2f v = new XrActionStateVector2f { type = XrType.ActionStateVector2f };
				if (Xr.xrGetActionStateVector2f(session, ref info, ref v) >= 0 && v.isActive != 0)
				{
					s.StickX = v.x;
					s.StickY = v.y;
				}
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
				Take(h, s, displayTime);
			}
		}

		/// <summary>Buzzes one controller.</summary>
		/// <param name="hand">0 = left, 1 = right.</param>
		/// <param name="amplitude">Strength, 0 to 1.</param>
		/// <param name="seconds">How long; 0 or less gives the shortest pulse the controller can make.</param>
		/// <param name="frequency">Hz, or 0 to let the runtime choose.</param>
		public void Vibrate(int hand, float amplitude, double seconds, float frequency = 0.0f)
		{
			if (!Ready || session == 0 || hand < 0 || hand > 1)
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
