// OpenBVE VR: a line of text in the headset for a few seconds (DESIGN §17.44): why something you did didn't work (the doors
// while the train is moving, the PA without a microphone), or what's wrong with the installation. OpenBVE's own messages
// only show on the desktop window, which nobody in the headset sees.
namespace OpenBve.Graphics
{
	internal static class VrNotice
	{
		private static double left;

		/// <summary>What shows now, or null.</summary>
		internal static string Text { get; private set; }
		/// <summary>Self-test: the last one, and how many there were.</summary>
		internal static string Last = "";
		internal static int Count;

		internal static void Show(string text, double seconds = 4.0)
		{
			if (string.IsNullOrEmpty(text)) return;
			if (text != Text) Program.FileSystem.AppendToLogFile("VR: told the player: " + text.Replace('\n', ' '));
			Text = Last = text;
			left = seconds;
			Count++;
		}

		internal static void Update(double dt)
		{
			if (Text != null && (left -= dt) <= 0.0) Text = null;
		}

		internal static void Clear() => Text = null;
	}
}
