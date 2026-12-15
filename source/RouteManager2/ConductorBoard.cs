// OpenBVE VR: a conductor's indication board (a "zebra board": black and white stripes on the platform wall) that the
// route places. The conductor points at it when the train stops, to show the train is berthed right (DESIGN §17.14).
// Route parsers fill CurrentRoute.ConductorBoards: the CSV/RW parser takes every free object whose file name says it
// is one (IsBoardFile). A route editor can name its boards that way, or add them here itself.
using System;
using OpenBveApi.Math;

namespace RouteManager2
{
	/// <summary>A conductor's indication board on the route.</summary>
	public class ConductorBoard
	{
		/// <summary>The middle of the board, in the world.</summary>
		public Vector3 Position;
		/// <summary>The way the board's face looks (towards the track), in the world.</summary>
		public Vector3 Facing;
		/// <summary>The track position it was placed at (metres).</summary>
		public double TrackPosition;
		/// <summary>The rail it was placed against.</summary>
		public int Rail;
		/// <summary>Its file (for the log).</summary>
		public string File;

		/// <summary>Is this object file a conductor's board? (conductorsboard, conductor board, conductor_board, zebra.)</summary>
		public static bool IsBoardFile(string path)
		{
			if (string.IsNullOrEmpty(path)) return false;
			string name = System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", "").Replace("'", "");
			return name.Contains("conductorsboard") || name.Contains("conductorboard") || name.Contains("zebra");
		}
	}
}
