// OpenBVE VR: every picture on the graphics card before the game starts, and what is there (DESIGN §17.44).
//
// OpenBVE has a setting for it ("load textures in advance"), but its loop (TextureManager.LoadAllTextures) only takes the
// pictures marked as used, and nothing ever marked one: each was loaded the moment it was first seen, a stutter in the
// headset every time something new came into view. Mark() marks them, in the wrap modes they are drawn with.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using LibRender2.Trains;
using OpenBveApi.Objects;
using OpenBveApi.Routes;
using OpenBveApi.Textures;
using OpenTK.Graphics.OpenGL;
using RouteManager2.Events;
using TrainManager.Car;
using TrainManager.Trains;

namespace OpenBve.Graphics
{
	internal static class VrPreload
	{
		private sealed class SameMesh : IEqualityComparer<Mesh>
		{
			public bool Equals(Mesh a, Mesh b) => ReferenceEquals(a, b);
			public int GetHashCode(Mesh m) => RuntimeHelpers.GetHashCode(m);
		}

		private static readonly HashSet<Mesh> seen = new HashSet<Mesh>(new SameMesh());
		private static int marked;

		/// <summary>Marks every picture the route and its trains can show; LoadAllTextures then loads them.</summary>
		/// <returns>How many (one that is drawn in two wrap modes is on the card twice, and counts twice).</returns>
		internal static int Mark()
		{
			thinning = VrRenderer.Requested; // (until CleanUp, which only the headset's loading ends with)
			seen.Clear();
			marked = 0;
			foreach (ObjectState s in Program.Renderer.StaticObjectStates) Take(s);
			foreach (ObjectState s in Program.Renderer.DynamicObjectStates) Take(s);
			foreach (WorldObject w in ObjectManager.AnimatedWorldObjects)
			{
				Take(w?.Object);
				if (w is KeyframeWorldObject k) Take(k.Object);
			}
			foreach (TrainBase t in Program.TrainManager.Trains.Concat(Program.TrainManager.TFOs.OfType<TrainBase>()))
			{
				if (t?.Cars == null) continue;
				foreach (CarBase c in t.Cars)
				{
					if (c == null) continue;
					foreach (CarSection s in c.CarSections.Values) Take(s);
					foreach (CarSection s in c.FrontBogie.CarSections) Take(s);
					foreach (CarSection s in c.RearBogie.CarSections) Take(s);
				}
			}
			Take(Program.CurrentRoute.CurrentBackground);
			Take(Program.CurrentRoute.TargetBackground);
			foreach (OpenBveApi.Routes.Track track in Program.CurrentRoute.Tracks.Values)
			{
				if (track.Elements == null) continue;
				foreach (TrackElement e in track.Elements)
				{
					if (e.Events == null) continue;
					foreach (GeneralEvent ev in e.Events)
					{
						if (ev is BackgroundChangeEvent b) Take(b.nextBackground);
					}
				}
			}
			seen.Clear();
			return marked;
		}

		private static void Take(CarSection section)
		{
			if (section?.Groups == null) return;
			foreach (ElementsGroup g in section.Groups)
			{
				if (g == null) continue;
				if (g.Elements != null) foreach (AnimatedObject o in g.Elements) Take(o);
				if (g.Keyframes != null) Take(g.Keyframes);
			}
		}

		private static void Take(AnimatedObject o)
		{
			if (o?.States == null) return;
			foreach (ObjectState s in o.States) Take(s);
		}

		private static void Take(KeyframeAnimatedObject o)
		{
			if (o?.Objects == null) return;
			foreach (ObjectState s in o.Objects) Take(s);
		}

		private static void Take(BackgroundHandle b)
		{
			switch (b)
			{
				case StaticBackground s:
					Take(s.Texture, OpenGlTextureWrapMode.RepeatClamp);
					break;
				case DynamicBackground d:
					foreach (StaticBackground s in d.StaticBackgrounds) Take(s);
					break;
				case BackgroundObject o:
					Take(o.ObjectState);
					Take((o.Object as StaticObject)?.Mesh);
					break;
			}
		}

		private static void Take(ObjectState s) => Take(s?.Prototype?.Mesh);

		private static void Take(Mesh mesh)
		{
			if (mesh?.Materials == null || !seen.Add(mesh)) return;
			foreach (MeshMaterial m in mesh.Materials)
			{
				OpenGlTextureWrapMode wrap = m.WrapMode ?? OpenGlTextureWrapMode.ClampClamp;
				Take(m.DaytimeTexture, wrap);
				Take(m.NighttimeTexture, wrap);
			}
		}

		private static void Take(Texture t, OpenGlTextureWrapMode wrap)
		{
			if (t?.OpenGlTextures == null) return;
			OpenGlTexture g = t.OpenGlTextures[(int)wrap];
			if (g == null || g.Used) return;
			g.Used = true;
			marked++;
		}

		/// <summary>From here to the end of the loading, the pictures go to the card squeezed, and each once (VrPictures).</summary>
		internal static void Squeeze()
		{
			if (!VrRenderer.Requested && !VrSelfTest.Requested || VrTexArray.BakeFile != null) return; // (a pack gets them as they are)
			string why = LibRender2.Textures.VrPictures.Start();
			if (why != null) Program.FileSystem.AppendToLogFile("VR: the pictures go to the graphics card as they are: " + why + ".");
		}

		/// <summary>The loading is done: what comes up from now on goes to the card as it is.</summary>
		internal static void SqueezeDone()
		{
			if (LibRender2.Textures.VrPictures.On) Program.FileSystem.AppendToLogFile("VR: " + LibRender2.Textures.VrPictures.Summary() + ".");
			LibRender2.Textures.VrPictures.Rest();
		}

		/// <summary>The pictures on the graphics card: how many, how big together (with their smaller copies), and the sizes that
		/// weigh most.</summary>
		internal static string OnTheCard()
		{
			int bound = GL.GetInteger(GetPName.TextureBinding2D);
			SortedDictionary<long, int> sizes = new SortedDictionary<long, int>();
			double total = 0;
			int n = 0;
			HashSet<int> counted = new HashSet<int>();
			for (int i = 1, since = 0; since < 100000; i++, since++)
			{
				if (!GL.IsTexture(i)) continue;
				since = 0;
				while (GL.GetError() != ErrorCode.NoError) { }
				GL.BindTexture(TextureTarget.Texture2D, i);
				if (GL.GetError() != ErrorCode.NoError) continue; // an array or another kind
				GL.GetTexLevelParameter(TextureTarget.Texture2D, 0, GetTextureParameter.TextureWidth, out int w);
				GL.GetTexLevelParameter(TextureTarget.Texture2D, 0, GetTextureParameter.TextureHeight, out int h);
				if (w <= 0 || h <= 0 || LibRender2.Textures.VrPictures.IsStore(i)) continue;
				n++;
				if (!counted.Add(LibRender2.Textures.VrPictures.Dots(i))) continue; // (shown from another's: no room of its own)
				GL.GetTexLevelParameter(TextureTarget.Texture2D, 0, GetTextureParameter.TextureInternalFormat, out int f);
				total += w * (double)h * (f == 0x8E8C || f == (int)PixelInternalFormat.R8 ? 1.0 : 4.0) * 4.0 / 3.0;
				long key = (long)w << 32 | (uint)h;
				sizes[key] = sizes.TryGetValue(key, out int c) ? c + 1 : 1;
			}
			GL.BindTexture(TextureTarget.Texture2D, bound);
			Program.Renderer.LastBoundTexture = null;
			IEnumerable<string> biggest = sizes.OrderByDescending(s => (s.Key >> 32) * (double)(uint)s.Key * s.Value).Take(8)
				.Select(s => (s.Key >> 32) + "x" + (uint)s.Key + (s.Value > 1 ? " x " + s.Value : ""));
			return string.Format(CultureInfo.InvariantCulture, "{0} pictures on the graphics card, {1:0} MB ({2})", n, total / 1048576.0, string.Join(", ", biggest));
		}

		private const long Leavings = 600 * 1048576L;
		private static bool thinning;
		private static long kept;
		private static int thinned;
		private static double thinTook;

		/// <summary>During the last steps of the loading: what they let go (decoded pictures above all) goes back to Windows after
		/// each, and in between once it's a good half gigabyte, and doesn't pile up until the end. The R142 took 9.5 GB for a
		/// moment, to need 6.2 a second later, the R211A 12.1 and 8.2: that's what a PC with 16 GB, or a smaller one, ran out of
		/// (DESIGN §17.44). What's left is packed together, or the room stays the game's own, empty.</summary>
		internal static void Thin(bool step = false)
		{
			if (!thinning) return;
			long now = GC.GetTotalMemory(false);
			kept = Math.Min(kept, now); // (.NET cleans up by itself now and then too)
			if (!step && now < kept + Leavings) return;
			Stopwatch clock = Stopwatch.StartNew();
			System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
			GC.Collect();
			kept = GC.GetTotalMemory(false);
			thinned++;
			thinTook += clock.Elapsed.TotalSeconds;
		}

		/// <summary>The loading is done: the last clean-up. What it left behind goes now, and not in the first minutes of the ride
		/// (a full collection is a stutter).</summary>
		internal static void CleanUp()
		{
			thinning = false;
			LogMemory("ready");
			System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
			GC.Collect();
			LogMemory(string.Format(CultureInfo.InvariantCulture, "cleaned up ({0} times before, {1:0.0} s)", thinned, thinTook));
		}

		/// <summary>One line in the log: how much memory the game has now.</summary>
		internal static void LogMemory(string when)
		{
			using (Process p = Process.GetCurrentProcess())
			{
				Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture, "VR memory, {0}: {1:0} MB, {2:0} MB of it the game's own data.",
					when, p.PrivateMemorySize64 / 1048576.0, GC.GetTotalMemory(false) / 1048576.0));
			}
			Thin(true);
		}
	}
}
