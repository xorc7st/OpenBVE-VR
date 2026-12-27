// OpenBVE VR: a hand closing on something it can hold: the door key, the radio, a pull cord, a window sash (DESIGN §17.44). The cab's
// handles have the same rules, with the trigger and two hands on one lever on top (VrCabHandle).
//   - The grip must stay open a moment before the hand lets go: the Touch's sensor dips while you push or pull, and what it
//     held would be dropped on the way.
//   - One squeeze takes one thing: a hand that has something already doesn't take a second one.
//   - What hangs on the belt is felt: a light tap when an open hand comes to it. In some cabs you can't see it there: at the
//     R142's own seat your hips are inside the console.
using OpenBveVr;

namespace OpenBve.Graphics
{
	internal sealed class VrGrip
	{
		/// <summary>The grip button (0 to 1): pressed this far it closes, and below this it opens.</summary>
		private const double On = 0.60, Off = 0.20;
		/// <summary>How long it must stay open before the hand lets go (seconds).</summary>
		internal const double OpenFor = 0.15;

		internal bool Closed;
		/// <summary>It closed this frame.</summary>
		internal bool Rising;
		/// <summary>The fingers are open, or the sensor dips: it still holds, but where the hand goes now moves nothing.</summary>
		internal bool Opening => Closed && open > 0.0;
		private double open;

		internal void Update(double grip, double dt)
		{
			bool was = Closed;
			if (!was) Closed = grip > On;
			else if (grip > Off) open = 0.0;
			else if ((open += dt) >= OpenFor) Closed = false;
			if (Closed != was) open = 0.0;
			Rising = Closed && !was;
		}

		/// <summary>Taps given, for the self-test.</summary>
		internal static int Taps;
		private bool felt;

		/// <summary>Something on the belt, this far from the hand (metres): an open, empty hand that comes within reach feels it, once
		/// until it has been away.</summary>
		internal void Feel(VrInput input, int hand, double away, double reach)
		{
			if (away > reach + 0.03) felt = false;
			if (felt || Closed || away >= reach || Busy(hand)) return;
			felt = true;
			Taps++;
			input?.Vibrate(hand, 0.2f, 0.012);
		}

		/// <summary>The hand is gone: it holds nothing, and a fist that comes back closed takes hold again.</summary>
		internal void Clear()
		{
			Closed = Rising = false;
			open = 0.0;
		}

		/// <summary>This hand has hold of something: a cab handle, the door key, the signs' key or knob, the radio, the camera, a cord or a
		/// window.</summary>
		internal static bool Busy(int hand)
		{
			if (VrCabHandle.Holds(hand) || VrKey.InUse && VrKey.Holder == hand || VrRadio.Holder == hand || VrRollsign.Holder == hand || VrFrontSign.Holder == hand || VrPhoto.Holder == hand) return true;
			foreach (VrCord.Cord c in VrCord.Cords) if (c.Holder == hand) return true;
			foreach (VrWindow.Window w in VrWindow.Windows) if (w.Holder == hand) return true;
			return false;
		}
	}
}
