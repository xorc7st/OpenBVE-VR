// OpenBVE VR: a hand closing on something it can hold: the door key, a pull cord, a window sash (DESIGN §17.44). The cab's
// handles have the same rules, with the trigger and two hands on one lever on top (VrCabHandle).
//   - The grip must stay open a moment before the hand lets go: the Touch's sensor dips while you push or pull, and what it
//     held would be dropped on the way.
//   - One squeeze takes one thing: a hand that has something already doesn't take a second one.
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

		/// <summary>The hand is gone: it holds nothing, and a fist that comes back closed takes hold again.</summary>
		internal void Clear()
		{
			Closed = Rising = false;
			open = 0.0;
		}

		/// <summary>This hand has hold of something: a cab handle, the door key, a cord or a window.</summary>
		internal static bool Busy(int hand)
		{
			if (VrCabHandle.Holds(hand) || VrKey.InUse && VrKey.Holder == hand) return true;
			foreach (VrCord.Cord c in VrCord.Cords) if (c.Holder == hand) return true;
			foreach (VrWindow.Window w in VrWindow.Windows) if (w.Holder == hand) return true;
			return false;
		}
	}
}
