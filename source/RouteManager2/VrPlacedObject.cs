// OpenBVE VR: where the route put a free object that its VR file (<route>.vr.xml, docs/route-vr-xml.md) names, so a punch
// box's buttons can sit exactly on its model (DESIGN §17.33). The game fills CurrentRoute.VrWatchedObjects before the
// route is read; the CSV/RW parser notes every free object with one of those files in CurrentRoute.VrPlacedObjects.
using System.Collections.Generic;
using OpenBveApi.Math;

namespace RouteManager2
{
	/// <summary>A free object the route placed, with the file a VR file asked about.</summary>
	public class VrPlacedObject
	{
		/// <summary>The file, as the VR file names it (see Key).</summary>
		public string File;
		/// <summary>The model's origin in the world.</summary>
		public Vector3 Position;
		/// <summary>The model's own x (right), y (up) and z (forward) in the world.</summary>
		public Vector3 X, Y, Z;
		/// <summary>The track position it was placed at (metres).</summary>
		public double TrackPosition;
		/// <summary>Placed against the ground (Track.FreeObj -1): how far the route's track is above it there (Track.Height).</summary>
		public double Height;

		/// <summary>A file name as the VR file and the parser compare them: lower case, backslashes, no leading slash.</summary>
		public static string Key(string path)
		{
			if (string.IsNullOrEmpty(path)) return string.Empty;
			return path.Trim().Replace('/', '\\').TrimStart('\\').ToLowerInvariant();
		}

		/// <summary>The watched name that the loaded file's full path ends with, or null.</summary>
		public static string Match(string fullPath, HashSet<string> watched)
		{
			if (watched == null || watched.Count == 0 || string.IsNullOrEmpty(fullPath)) return null;
			string full = Key(fullPath);
			foreach (string w in watched)
			{
				if (w.Length > 0 && (full == w || full.EndsWith("\\" + w))) return w;
			}
			return null;
		}
	}
}
