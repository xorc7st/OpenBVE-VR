// OpenBVE VR: the baked route pack for a standalone headset (docs/standalone-study.md §7, stage S3; DESIGN-LOG §17.40).
// Shared, as source, by the PC game (which writes and can draw it: /vrbake, /vrpack) and the Quest app (which draws it).
// Plain C# 7.3, no OpenBVE types, no graphics calls.
//
// What's in a pack (version 2):
// - Texture layers: every texture of the static scenery scaled to one square size, RGBA8, top row first
//   (as glGetTexImage gives them). Layer 0 is plain white (faces without a texture).
// - Meshes: one per distinct object model, its faces as triangles, already in draw order (grouped by layer array).
//   Each vertex is 24 floats: position 3, normal 3, uv 2, colour 4, material colour 4, layer / repeat u / repeat v /
//   flags (OpenBVE's material flags: 1 emissive, 4 unlit), emissive colour 3 / 0.
//   Positions are in the model's own coordinates, z as in the object files (OpenBVE flips z when drawing).
// - Placed objects: mesh, model matrix (OpenBVE's, row vectors: Row0..Row3, translation in Row3 with z already
//   flipped), and the track-position range in which OpenBVE shows it (start, end).
// - Track: Rail 0 sampled every few metres (track position, world position, direction, up), for placing the rider.
// - Stations: name and stop position.
// - Light and fog as at the start of the route (OpenBVE can change them along it: not kept yet).
// - The cab: the driver's car's parts, placed relative to the driver's eye (x right, y up, -z forward, as a headset's
//   space), and where that eye is above Rail 0. Only the parts the bake could draw; a cab's animated parts are baked
//   as they stood.
// The headset shows an object when start <= p + ahead and end >= p - behind, p being the camera's track position,
// just as OpenBVE's own visibility does (BaseRenderer.UpdateLegacyVisibility).
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace OpenBveVr.Pack
{
	public sealed class PackMesh
	{
		/// <summary>24 floats per vertex (see the file header).</summary>
		public float[] Vertices;
		/// <summary>Draw runs: for each, the texture array it uses, its first vertex and its vertex count.</summary>
		public int[] RunArray, RunFirst, RunCount;
		/// <summary>Per run: 0 solid and cut-outs (alpha test at 0.5), 1 see-through (blended after the solid runs, no depth
		/// writes). A mesh's solid runs come first.</summary>
		public int[] RunKind;
		/// <summary>Bounding sphere in model coordinates (z as drawn, i.e. flipped): centre and radius.</summary>
		public float CentreX, CentreY, CentreZ, Radius;

		public int VertexCount { get { return Vertices.Length / RoutePack.FloatsPerVertex; } }
	}

	public struct PackObject
	{
		public int Mesh;
		/// <summary>Model matrix, 16 doubles, row by row (Row0.X, Row0.Y, Row0.Z, Row0.W, Row1.X, ...).</summary>
		public double[] Matrix;
		public double Start, End;
	}

	public struct PackTrackPoint
	{
		public double TrackPosition;
		public double X, Y, Z;          // world position (OpenBVE world coordinates, z not flipped)
		public double DirX, DirY, DirZ; // forward
		public double UpX, UpY, UpZ;
	}

	public struct PackStation
	{
		public string Name;
		public double StopPosition;
	}

	/// <summary>A baked route pack (scenery, track, stations).</summary>
	public sealed class RoutePack
	{
		public const int FloatsPerVertex = 24;
		public const int Version = 2; // 2: see-through runs, emission and flags per vertex, light and fog, the cab
		private static readonly byte[] Magic = Encoding.ASCII.GetBytes("OBVRPACK");

		public string RouteName = "";
		/// <summary>Size of the route file and a hash of its text, to know the pack still matches it.</summary>
		public long RouteFileSize;
		public string RouteHash = "";
		public string BakedBy = "";
		public int LayerSize;
		/// <summary>Layers per texture array (the headset's GL_MAX_ARRAY_TEXTURE_LAYERS may be lower: it can split).</summary>
		public int LayersPerArray;
		public List<byte[]> Layers = new List<byte[]>();
		public List<PackMesh> Meshes = new List<PackMesh>();
		public List<PackObject> Objects = new List<PackObject>();
		public List<PackTrackPoint> Track = new List<PackTrackPoint>();
		public List<PackStation> Stations = new List<PackStation>();
		/// <summary>Drops the meshes no object or cab part uses, and (with one texture array) the layers no kept mesh
		/// uses. Returns what it did, for the log.</summary>
		public string Compact()
		{
			bool[] used = new bool[Meshes.Count];
			foreach (PackObject o in Objects) used[o.Mesh] = true;
			foreach (PackObject o in Cab) used[o.Mesh] = true;
			int[] newIndex = new int[Meshes.Count];
			List<PackMesh> kept = new List<PackMesh>();
			for (int i = 0; i < Meshes.Count; i++)
			{
				newIndex[i] = used[i] ? kept.Count : -1;
				if (used[i]) kept.Add(Meshes[i]);
			}
			int meshesBefore = Meshes.Count;
			Meshes = kept;
			foreach (List<PackObject> list in new[] { Objects, Cab })
			{
				for (int i = 0; i < list.Count; i++)
				{
					PackObject o = list[i];
					o.Mesh = newIndex[o.Mesh];
					list[i] = o;
				}
			}
			int layersBefore = Layers.Count;
			if (Layers.Count <= LayersPerArray)
			{
				// one array: renumber the layers kept (layer 0, white, always)
				int[] layerIndex = new int[Layers.Count];
				for (int i = 0; i < layerIndex.Length; i++) layerIndex[i] = -1;
				layerIndex[0] = 0;
				foreach (PackMesh m in Meshes)
				{
					for (int v = 16; v < m.Vertices.Length; v += FloatsPerVertex)
					{
						int l = (int)m.Vertices[v];
						if (l >= 0 && l < layerIndex.Length) layerIndex[l] = 0;
					}
				}
				List<byte[]> keptLayers = new List<byte[]>();
				for (int i = 0; i < layerIndex.Length; i++)
				{
					if (layerIndex[i] < 0) continue;
					layerIndex[i] = keptLayers.Count;
					keptLayers.Add(Layers[i]);
				}
				foreach (PackMesh m in Meshes)
				{
					for (int v = 16; v < m.Vertices.Length; v += FloatsPerVertex)
					{
						int l = (int)m.Vertices[v];
						if (l >= 0 && l < layerIndex.Length) m.Vertices[v] = layerIndex[l];
					}
				}
				Layers = keptLayers;
			}
			return string.Format(System.Globalization.CultureInfo.InvariantCulture, "kept {0} of {1} meshes and {2} of {3} layers", Meshes.Count, meshesBefore, Layers.Count, layersBefore);
		}

		/// <summary>The cab's parts: Matrix from the model to the driver's eye space (row vectors); Start and End unused.</summary>
		public List<PackObject> Cab = new List<PackObject>();
		/// <summary>The driver's eye: metres above Rail 0, to its right, and ahead of the track position the bake was at.</summary>
		public double CabEyeHeight = 2.3, CabEyeSide, CabEyeAhead;
		/// <summary>OpenBVE's viewing distances when baked: how far ahead / behind the visibility ranges reach.</summary>
		public double AheadDistance, BehindDistance;
		/// <summary>Light: ambient and diffuse colour (0..1), the direction towards the light (world, z not flipped),
		/// OpenBVE's light model and resulting amount (how dark the scene is: brightness = 1 - 0.7 * (1 - amount)).</summary>
		public float[] Ambient = { 0.63f, 0.63f, 0.63f }, Diffuse = { 0.63f, 0.63f, 0.63f };
		public double[] LightDirection = { 0.2236, 0.8660, -0.4472 };
		public float[] LightModel = { 0, 0, 0, 1 };
		public float LightingAmount = 1f;
		/// <summary>Fog: on, linear (else exponential), start, end, density, colour (0..1; also the sky colour here).</summary>
		public bool FogEnabled, FogLinear = true;
		public float FogStart, FogEnd = 1000f, FogDensity;
		public float[] FogColor = { 0.5f, 0.5f, 0.5f };

		/// <summary>Writes the pack: beside the old one first, which goes only when the new one is whole.</summary>
		public void Save(string file)
		{
			string part = file + ".part";
			try
			{
				Write(part);
				if (File.Exists(file)) File.Delete(file);
				File.Move(part, file);
			}
			catch
			{
				try { File.Delete(part); } catch { }
				throw;
			}
		}

		private void Write(string file)
		{
			using (FileStream fs = File.Create(file))
			{
				fs.Write(Magic, 0, Magic.Length);
				BinaryWriter head = new BinaryWriter(fs);
				head.Write(Version);
				head.Flush();
				using (DeflateStream z = new DeflateStream(fs, CompressionLevel.Fastest, true))
				using (BinaryWriter w = new BinaryWriter(z, Encoding.UTF8))
				{
					w.Write(RouteName); w.Write(RouteFileSize); w.Write(RouteHash); w.Write(BakedBy);
					w.Write(AheadDistance); w.Write(BehindDistance);
					w.Write(LayerSize); w.Write(LayersPerArray); w.Write(Layers.Count);
					foreach (byte[] l in Layers) w.Write(l);
					w.Write(Meshes.Count);
					foreach (PackMesh m in Meshes)
					{
						w.Write(m.Vertices.Length);
						byte[] raw = new byte[m.Vertices.Length * 4];
						Buffer.BlockCopy(m.Vertices, 0, raw, 0, raw.Length);
						w.Write(raw);
						w.Write(m.RunArray.Length);
						for (int i = 0; i < m.RunArray.Length; i++) { w.Write(m.RunArray[i]); w.Write(m.RunFirst[i]); w.Write(m.RunCount[i]); w.Write(m.RunKind == null ? 0 : m.RunKind[i]); }
						w.Write(m.CentreX); w.Write(m.CentreY); w.Write(m.CentreZ); w.Write(m.Radius);
					}
					w.Write(Objects.Count);
					foreach (PackObject o in Objects)
					{
						w.Write(o.Mesh);
						for (int i = 0; i < 16; i++) w.Write(o.Matrix[i]);
						w.Write(o.Start); w.Write(o.End);
					}
					w.Write(Track.Count);
					foreach (PackTrackPoint t in Track)
					{
						w.Write(t.TrackPosition); w.Write(t.X); w.Write(t.Y); w.Write(t.Z);
						w.Write(t.DirX); w.Write(t.DirY); w.Write(t.DirZ); w.Write(t.UpX); w.Write(t.UpY); w.Write(t.UpZ);
					}
					w.Write(Stations.Count);
					foreach (PackStation s in Stations) { w.Write(s.Name ?? ""); w.Write(s.StopPosition); }
					foreach (float f in Ambient) w.Write(f);
					foreach (float f in Diffuse) w.Write(f);
					foreach (double d in LightDirection) w.Write(d);
					foreach (float f in LightModel) w.Write(f);
					w.Write(LightingAmount);
					w.Write(FogEnabled); w.Write(FogLinear); w.Write(FogStart); w.Write(FogEnd); w.Write(FogDensity);
					foreach (float f in FogColor) w.Write(f);
					w.Write(Cab.Count);
					foreach (PackObject o in Cab)
					{
						w.Write(o.Mesh);
						for (int i = 0; i < 16; i++) w.Write(o.Matrix[i]);
					}
					w.Write(CabEyeHeight); w.Write(CabEyeSide); w.Write(CabEyeAhead);
				}
			}
		}

		public static RoutePack Load(string file)
		{
			using (FileStream fs = File.OpenRead(file)) return Load(fs);
		}

		public static RoutePack Load(Stream fs)
		{
			byte[] magic = new byte[Magic.Length];
			ReadFully(fs, magic);
			for (int i = 0; i < Magic.Length; i++) if (magic[i] != Magic[i]) throw new InvalidDataException("not an OpenBVE VR pack");
			byte[] ver = new byte[4];
			ReadFully(fs, ver);
			int version = BitConverter.ToInt32(ver, 0);
			if (version != Version) throw new InvalidDataException("pack version " + version + ", this build reads " + Version);
			RoutePack p = new RoutePack();
			using (DeflateStream z = new DeflateStream(fs, CompressionMode.Decompress, true))
			using (BinaryReader r = new BinaryReader(new BufferedStream(z, 1 << 20), Encoding.UTF8))
			{
				p.RouteName = r.ReadString(); p.RouteFileSize = r.ReadInt64(); p.RouteHash = r.ReadString(); p.BakedBy = r.ReadString();
				p.AheadDistance = r.ReadDouble(); p.BehindDistance = r.ReadDouble();
				p.LayerSize = r.ReadInt32(); p.LayersPerArray = r.ReadInt32();
				int layers = r.ReadInt32();
				int layerBytes = p.LayerSize * p.LayerSize * 4;
				for (int i = 0; i < layers; i++) p.Layers.Add(ReadBytes(r, layerBytes));
				int meshes = r.ReadInt32();
				for (int i = 0; i < meshes; i++)
				{
					PackMesh m = new PackMesh();
					int floats = r.ReadInt32();
					byte[] raw = ReadBytes(r, floats * 4);
					m.Vertices = new float[floats];
					Buffer.BlockCopy(raw, 0, m.Vertices, 0, raw.Length);
					int runs = r.ReadInt32();
					m.RunArray = new int[runs]; m.RunFirst = new int[runs]; m.RunCount = new int[runs]; m.RunKind = new int[runs];
					for (int k = 0; k < runs; k++) { m.RunArray[k] = r.ReadInt32(); m.RunFirst[k] = r.ReadInt32(); m.RunCount[k] = r.ReadInt32(); m.RunKind[k] = r.ReadInt32(); }
					m.CentreX = r.ReadSingle(); m.CentreY = r.ReadSingle(); m.CentreZ = r.ReadSingle(); m.Radius = r.ReadSingle();
					p.Meshes.Add(m);
				}
				int objects = r.ReadInt32();
				for (int i = 0; i < objects; i++)
				{
					PackObject o = new PackObject { Mesh = r.ReadInt32(), Matrix = new double[16] };
					for (int k = 0; k < 16; k++) o.Matrix[k] = r.ReadDouble();
					o.Start = r.ReadDouble(); o.End = r.ReadDouble();
					p.Objects.Add(o);
				}
				int track = r.ReadInt32();
				for (int i = 0; i < track; i++)
				{
					p.Track.Add(new PackTrackPoint
					{
						TrackPosition = r.ReadDouble(), X = r.ReadDouble(), Y = r.ReadDouble(), Z = r.ReadDouble(),
						DirX = r.ReadDouble(), DirY = r.ReadDouble(), DirZ = r.ReadDouble(),
						UpX = r.ReadDouble(), UpY = r.ReadDouble(), UpZ = r.ReadDouble()
					});
				}
				int stations = r.ReadInt32();
				for (int i = 0; i < stations; i++) p.Stations.Add(new PackStation { Name = r.ReadString(), StopPosition = r.ReadDouble() });
				for (int i = 0; i < 3; i++) p.Ambient[i] = r.ReadSingle();
				for (int i = 0; i < 3; i++) p.Diffuse[i] = r.ReadSingle();
				for (int i = 0; i < 3; i++) p.LightDirection[i] = r.ReadDouble();
				for (int i = 0; i < 4; i++) p.LightModel[i] = r.ReadSingle();
				p.LightingAmount = r.ReadSingle();
				p.FogEnabled = r.ReadBoolean(); p.FogLinear = r.ReadBoolean(); p.FogStart = r.ReadSingle(); p.FogEnd = r.ReadSingle(); p.FogDensity = r.ReadSingle();
				for (int i = 0; i < 3; i++) p.FogColor[i] = r.ReadSingle();
				int cab = r.ReadInt32();
				for (int i = 0; i < cab; i++)
				{
					PackObject o = new PackObject { Mesh = r.ReadInt32(), Matrix = new double[16], Start = double.MinValue, End = double.MaxValue };
					for (int k = 0; k < 16; k++) o.Matrix[k] = r.ReadDouble();
					p.Cab.Add(o);
				}
				p.CabEyeHeight = r.ReadDouble(); p.CabEyeSide = r.ReadDouble(); p.CabEyeAhead = r.ReadDouble();
			}
			return p;
		}

		private static byte[] ReadBytes(BinaryReader r, int n)
		{
			byte[] b = r.ReadBytes(n);
			if (b.Length != n) throw new EndOfStreamException("pack is cut short");
			return b;
		}

		private static void ReadFully(Stream s, byte[] b)
		{
			int got = 0;
			while (got < b.Length)
			{
				int n = s.Read(b, got, b.Length - got);
				if (n <= 0) throw new EndOfStreamException("pack is cut short");
				got += n;
			}
		}

		/// <summary>The track point at a track position (linear between samples).</summary>
		public PackTrackPoint TrackAt(double position)
		{
			if (Track.Count == 0) return new PackTrackPoint { DirZ = 1, UpY = 1 };
			int lo = 0, hi = Track.Count - 1;
			if (position <= Track[0].TrackPosition) return Track[0];
			if (position >= Track[hi].TrackPosition) return Track[hi];
			while (hi - lo > 1)
			{
				int mid = (lo + hi) / 2;
				if (Track[mid].TrackPosition <= position) lo = mid; else hi = mid;
			}
			PackTrackPoint a = Track[lo], b = Track[hi];
			double t = (position - a.TrackPosition) / Math.Max(1e-9, b.TrackPosition - a.TrackPosition);
			double s = 1 - t;
			PackTrackPoint q = new PackTrackPoint
			{
				TrackPosition = position,
				X = a.X * s + b.X * t, Y = a.Y * s + b.Y * t, Z = a.Z * s + b.Z * t,
				DirX = a.DirX * s + b.DirX * t, DirY = a.DirY * s + b.DirY * t, DirZ = a.DirZ * s + b.DirZ * t,
				UpX = a.UpX * s + b.UpX * t, UpY = a.UpY * s + b.UpY * t, UpZ = a.UpZ * s + b.UpZ * t
			};
			double dn = Math.Sqrt(q.DirX * q.DirX + q.DirY * q.DirY + q.DirZ * q.DirZ), un = Math.Sqrt(q.UpX * q.UpX + q.UpY * q.UpY + q.UpZ * q.UpZ);
			if (dn > 0) { q.DirX /= dn; q.DirY /= dn; q.DirZ /= dn; }
			if (un > 0) { q.UpX /= un; q.UpY /= un; q.UpZ /= un; }
			return q;
		}
	}

	/// <summary>Which placed objects are shown at a track position (OpenBVE's rule), fast: objects sorted by start.</summary>
	public sealed class PackVisibility
	{
		private readonly RoutePack pack;
		private readonly int[] byStart;
		private readonly double[] starts;
		private readonly double maxSpan;

		public PackVisibility(RoutePack pack)
		{
			this.pack = pack;
			int n = pack.Objects.Count;
			byStart = new int[n];
			starts = new double[n];
			for (int i = 0; i < n; i++) { byStart[i] = i; starts[i] = pack.Objects[i].Start; }
			Array.Sort((double[])starts.Clone(), byStart);
			Array.Sort(starts);
			double span = 0;
			foreach (PackObject o in pack.Objects) span = Math.Max(span, o.End - o.Start);
			maxSpan = span;
		}

		/// <summary>Adds to the list the objects shown with the camera at track position p.</summary>
		public void Shown(double p, List<int> into)
		{
			double hi = p + pack.AheadDistance, lo = p - pack.BehindDistance;
			// every shown object starts at or before hi, and (its span being at most maxSpan) at or after lo - maxSpan
			int first = LowerBound(lo - maxSpan);
			for (int i = first; i < starts.Length && starts[i] <= hi; i++)
			{
				int o = byStart[i];
				if (pack.Objects[o].End >= lo) into.Add(o);
			}
		}

		private int LowerBound(double v)
		{
			int a = 0, b = starts.Length;
			while (a < b)
			{
				int m = (a + b) / 2;
				if (starts[m] < v) a = m + 1; else b = m;
			}
			return a;
		}
	}
}
