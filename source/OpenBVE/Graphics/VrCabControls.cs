// OpenBVE VR: train commands from the Touch controllers (reverser, doors).
// Each command gets its own entry in OpenBVE's control list, pressed and released like a key, so the
// train, its safety systems and its plugin see exactly what they would see from the keyboard.
using OpenBveApi.Interface;
using OpenBveVr;
using TrainManager.Trains;

namespace OpenBve.Graphics
{
	internal static class VrCabControls
	{
		/// <summary>Marks our entries in the control list (Option is unused for these commands).</summary>
		private const int VrOption = 0x5652;

		/// <summary>Holds the command down (true) or lets it go (false). Repeated calls with the same state do nothing.</summary>
		internal static void Set(Translations.Command command, bool down)
		{
			int i = Find(command, down);
			if (i < 0)
			{
				return;
			}
			bool isDown = Interface.CurrentControls[i].DigitalState == DigitalControlState.Pressed ||
			              Interface.CurrentControls[i].DigitalState == DigitalControlState.PressedAcknowledged;
			if (down == isDown)
			{
				return;
			}
			Interface.CurrentControls[i].AnalogState = down ? 1.0 : 0.0;
			Interface.CurrentControls[i].DigitalState = down ? DigitalControlState.Pressed : DigitalControlState.Released;
		}

		/// <summary>What a hand did isn't allowed now: a long low buzz in it (a working button clicks), and why, in the headset
		/// and the log (DESIGN §17.44).</summary>
		internal static void Refused(VrInput input, int hand, string why)
		{
			if (hand >= 0) input?.Vibrate(hand, 1.0f, 0.18, 60f);
			VrNotice.Show(why);
		}

		/// <summary>What the hands hold in or pull lets go at once: the pause panel is coming up, and with the game stopped
		/// nothing else would stop a horn or shut the PA (DESIGN §17.44). The cab's handles stay in the hand: VrCabHandle
		/// looks again when the game goes on.</summary>
		internal static void HandsOff(TrainBase train)
		{
			VrCabButtons.ReleaseAll(); // (the PA and the buzzers too)
			VrCord.ReleaseAll();
			VrWindow.ReleaseAll();
			VrKey.HandsOff();
			VrRadio.HandsOff();
			VrRollsign.HandsOff();
			VrFrontSign.HandsOff();
			VrPhoto.HandsOff();
			ReleaseAll();
			if (train == null) return;
			// the paused game doesn't look at a key let go, so its horns are stopped here
			Horn[] horns = train.Cars[train.DriverCar].Horns;
			for (int i = 0; i < Interface.CurrentControls.Length; i++)
			{
				if (Interface.CurrentControls[i].Method != ControlMethod.Touch || Interface.CurrentControls[i].Option != VrOption || Interface.CurrentControls[i].DigitalState != DigitalControlState.Released) continue;
				int horn = Interface.CurrentControls[i].Command == Translations.Command.HornPrimary ? 0 : Interface.CurrentControls[i].Command == Translations.Command.HornSecondary ? 1 : -1;
				if (horn < 0 || horn >= horns.Length || horns[horn] == null) continue;
				if (Program.Sounds.IsPlaying(horns[horn].Source)) horns[horn].Stop();
				Interface.CurrentControls[i].DigitalState = DigitalControlState.ReleasedAcknowledged;
			}
		}

		/// <summary>Lets go of every VR command (leaving the cab, pausing).</summary>
		internal static void ReleaseAll()
		{
			Control[] controls = Interface.CurrentControls;
			for (int i = 0; i < controls.Length; i++)
			{
				if (controls[i].Method == ControlMethod.Touch && controls[i].Option == VrOption &&
				    (controls[i].DigitalState == DigitalControlState.Pressed || controls[i].DigitalState == DigitalControlState.PressedAcknowledged))
				{
					controls[i].AnalogState = 0.0;
					controls[i].DigitalState = DigitalControlState.Released;
				}
			}
		}

		private static int Find(Translations.Command command, bool create)
		{
			Control[] controls = Interface.CurrentControls;
			for (int i = 0; i < controls.Length; i++)
			{
				if (controls[i].Method == ControlMethod.Touch && controls[i].Option == VrOption && controls[i].Command == command)
				{
					return i;
				}
			}
			if (!create)
			{
				return -1;
			}
			int n = controls.Length;
			System.Array.Resize(ref Interface.CurrentControls, n + 1);
			Interface.CurrentControls[n].Command = command;
			Interface.CurrentControls[n].Method = ControlMethod.Touch;
			Interface.CurrentControls[n].Option = VrOption;
			Interface.CurrentControls[n].InheritedType = Translations.CommandType.Digital;
			Interface.CurrentControls[n].DigitalState = DigitalControlState.Released;
			return n;
		}
	}
}
