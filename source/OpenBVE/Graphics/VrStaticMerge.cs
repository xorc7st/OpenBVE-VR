// OpenBVE VR: merges the route's static objects, block by block, into one mesh per block with one face per material
// (docs/standalone-study.md §4, stage S0). OpenBve.exe /vrmerge=1. Off by default: plain OpenBVE stays plain.
//
// Static objects whose visibility range is the same (in OpenBVE's Accurate disposal mode: the same blocks) are joined.
// Each object's own rotation and position are baked into the vertices, relative to the first object of the group, so the
// float vertex data stays near its origin. Only faces drawn in the solid pass are merged (their draw order never
// matters); see-through faces keep their own objects, so their per-face sorting is unchanged.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.World;

namespace OpenBve.Graphics
{
	internal static class VrStaticMerge
	{
		/// <summary>/vrmerge=1 was given.</summary>
		internal static bool Requested;

		/// <summary>The result of the last run, for the log and the self-test.</summary>
		internal static int ObjectsBefore, ObjectsAfter, Groups, FacesBefore, FacesAfter, ObjectsKept;

		/// <summary>The most vertices in one merged mesh: keeps view culling useful and each buffer a sensible size.</summary>
		private const int MaxVertices = 65000;

		private struct GroupKey : IEquatable<GroupKey>
		{
			internal float Start, End;
			internal bool NoShadow;
			internal byte Blend;

			public bool Equals(GroupKey o) => Start == o.Start && End == o.End && NoShadow == o.NoShadow && Blend == o.Blend;
			public override bool Equals(object obj) => obj is GroupKey k && Equals(k);
			public override int GetHashCode() => Start.GetHashCode() ^ (End.GetHashCode() * 397) ^ (NoShadow ? 1 : 0) ^ (Blend << 8);
		}

		/// <summary>Whether a static object can be joined with others: no animation, no texture shift, no scale.</summary>
		private static bool Mergeable(ObjectState s)
		{
			if (s?.Prototype?.Mesh == null || s.Prototype.Dynamic) return false;
			if (s.Matricies != null && s.Matricies.Length > 0) return false;
			if (!IsIdentity(s.TextureTranslation) || !IsIdentity(s.Scale)) return false;
			foreach (VertexTemplate v in s.Prototype.Mesh.Vertices)
			{
				if (v is AnimatedVertex) return false;
			}
			return true;
		}

		private static bool IsIdentity(Matrix4D m)
		{
			return m.Row0.X == 1 && m.Row0.Y == 0 && m.Row0.Z == 0 && m.Row0.W == 0 &&
			       m.Row1.X == 0 && m.Row1.Y == 1 && m.Row1.Z == 0 && m.Row1.W == 0 &&
			       m.Row2.X == 0 && m.Row2.Y == 0 && m.Row2.Z == 1 && m.Row2.W == 0 &&
			       m.Row3.X == 0 && m.Row3.Y == 0 && m.Row3.Z == 0 && m.Row3.W == 1;
		}

		/// <summary>Merges the static objects. Call after the route has loaded (and its textures, if they are loaded in
		/// advance) and before InitializeVisibility.</summary>
		internal static void Run(NewRenderer r)
		{
			Stopwatch watch = Stopwatch.StartNew();
			List<ObjectState> states = r.StaticObjectStates;
			ObjectsBefore = states.Count;
			FacesBefore = 0;
			foreach (ObjectState s in states) FacesBefore += s.Prototype?.Mesh?.Faces.Length ?? 0;

			// which faces of each prototype are solid: depends only on the prototype's materials, so ask once
			Dictionary<StaticObject, bool[]> solidFaces = new Dictionary<StaticObject, bool[]>();
			bool[] SolidOf(ObjectState s)
			{
				if (!solidFaces.TryGetValue(s.Prototype, out bool[] solid))
				{
					MeshFace[] faces = s.Prototype.Mesh.Faces;
					solid = new bool[faces.Length];
					for (int i = 0; i < faces.Length; i++) solid[i] = faces[i].Vertices.Length >= 3 && r.VisibleObjects.IsSolidStaticFace(s, faces[i]);
					solidFaces.Add(s.Prototype, solid);
				}
				return solid;
			}

			// group by visibility range
			Dictionary<GroupKey, List<ObjectState>> groups = new Dictionary<GroupKey, List<ObjectState>>();
			List<ObjectState> result = new List<ObjectState>(states.Count);
			foreach (ObjectState s in states)
			{
				if (!Mergeable(s) || Array.IndexOf(SolidOf(s), true) < 0)
				{
					result.Add(s);
					continue;
				}
				GroupKey key = new GroupKey { Start = s.StartingDistance, End = s.EndingDistance, NoShadow = s.DisableShadowCasting, Blend = s.DaytimeNighttimeBlend };
				if (!groups.TryGetValue(key, out List<ObjectState> list))
				{
					list = new List<ObjectState>();
					groups.Add(key, list);
				}
				list.Add(s);
			}

			// the see-through rest of a prototype, shared by every object made from it
			Dictionary<StaticObject, StaticObject> rests = new Dictionary<StaticObject, StaticObject>();
			Groups = 0;
			ObjectsKept = 0;
			foreach (KeyValuePair<GroupKey, List<ObjectState>> g in groups)
			{
				if (g.Value.Count < 2)
				{
					result.AddRange(g.Value);
					ObjectsKept += g.Value.Count;
					continue;
				}
				int at = 0;
				while (at < g.Value.Count)
				{
					at = MergeRun(r, g.Value, at, SolidOf, rests, result);
					Groups++;
				}
			}

			states.Clear();
			states.AddRange(result);
			ObjectsAfter = states.Count;
			FacesAfter = 0;
			foreach (ObjectState s in states) FacesAfter += s.Prototype?.Mesh?.Faces.Length ?? 0;
			Program.FileSystem.AppendToLogFile(string.Format(CultureInfo.InvariantCulture,
				"VR merge: {0} static objects ({1} faces) became {2} ({3} faces): {4} merged meshes, {5} left alone in groups of one, in {6} ms.",
				ObjectsBefore, FacesBefore, ObjectsAfter, FacesAfter, Groups, ObjectsKept, watch.ElapsedMilliseconds));
		}

		/// <summary>Joins objects of one group from index <paramref name="start"/> until the mesh is full. Returns where it stopped.</summary>
		private static int MergeRun(NewRenderer r, List<ObjectState> group, int start, Func<ObjectState, bool[]> solidOf,
			Dictionary<StaticObject, StaticObject> rests, List<ObjectState> result)
		{
			ObjectState anchor = group[start];
			Vector3 origin = new Vector3(anchor.Translation.Row3.X, anchor.Translation.Row3.Y, anchor.Translation.Row3.Z);
			List<VertexTemplate> vertices = new List<VertexTemplate>();
			List<MeshMaterial> materials = new List<MeshMaterial>();
			// per (material, two-sided): the triangle list being built
			Dictionary<long, List<MeshFaceVertex>> tris = new Dictionary<long, List<MeshFaceVertex>>();
			List<long> order = new List<long>();
			Dictionary<int, int> remap = new Dictionary<int, int>();
			int i = start;
			for (; i < group.Count; i++)
			{
				ObjectState s = group[i];
				Mesh m = s.Prototype.Mesh;
				if (i > start && vertices.Count + m.Vertices.Length > MaxVertices) break;
				bool[] solid = solidOf(s);
				Matrix4D rotate = s.Rotate;
				Vector3 shift = new Vector3(s.Translation.Row3.X, s.Translation.Row3.Y, s.Translation.Row3.Z) - origin;
				remap.Clear();
				for (int f = 0; f < m.Faces.Length; f++)
				{
					if (!solid[f]) continue;
					MeshFace face = m.Faces[f];
					// MeshMaterial has == but no Equals, so not IndexOf
					int mat = -1;
					for (int k = 0; k < materials.Count; k++)
					{
						if (materials[k] == m.Materials[face.Material]) { mat = k; break; }
					}
					if (mat < 0)
					{
						mat = materials.Count;
						materials.Add(m.Materials[face.Material]);
					}
					long key = ((long)mat << 1) | ((face.Flags & FaceFlags.Face2Mask) != 0 ? 1L : 0L);
					if (!tris.TryGetValue(key, out List<MeshFaceVertex> list))
					{
						list = new List<MeshFaceVertex>();
						tris.Add(key, list);
						order.Add(key);
					}
					MeshFaceVertex Moved(MeshFaceVertex fv)
					{
						if (!remap.TryGetValue(fv.Index, out int n))
						{
							VertexTemplate v = m.Vertices[fv.Index].Clone();
							Vector3 p = new Vector3(v.Coordinates);
							p.Transform(rotate, false);
							v.Coordinates = p + shift;
							n = vertices.Count;
							vertices.Add(v);
							remap.Add(fv.Index, n);
						}
						Vector3 normal = new Vector3(fv.Normal);
						if (!normal.IsNullVector())
						{
							normal.Transform(rotate);
							normal.Normalize();
						}
						return new MeshFaceVertex(n, normal);
					}
					Triangulate(face, list, Moved);
				}
				// the see-through faces stay in an object of their own, at the same place as before
				if (Array.IndexOf(solid, false) >= 0)
				{
					if (!rests.TryGetValue(s.Prototype, out StaticObject rest))
					{
						rest = RestOf(s.Prototype, solid);
						rests.Add(s.Prototype, rest);
					}
					ObjectState kept = (ObjectState)s.Clone();
					kept.Prototype = rest;
					result.Add(kept);
				}
			}

			StaticObject merged = new StaticObject(Program.CurrentHost);
			merged.Mesh.Vertices = vertices.ToArray();
			merged.Mesh.Materials = materials.ToArray();
			MeshFace[] faces = new MeshFace[order.Count];
			for (int k = 0; k < order.Count; k++)
			{
				faces[k] = new MeshFace
				{
					Vertices = tris[order[k]].ToArray(),
					Material = (ushort)(order[k] >> 1),
					Flags = FaceFlags.Triangles | ((order[k] & 1) != 0 ? FaceFlags.Face2Mask : 0)
				};
			}
			merged.Mesh.Faces = faces;
			result.Add(new ObjectState
			{
				Prototype = merged,
				Translation = anchor.Translation,
				StartingDistance = anchor.StartingDistance,
				EndingDistance = anchor.EndingDistance,
				WorldPosition = anchor.WorldPosition,
				DisableShadowCasting = anchor.DisableShadowCasting,
				DaytimeNighttimeBlend = anchor.DaytimeNighttimeBlend
			});
			return i;
		}

		/// <summary>Adds a face's triangles to the list, in its own winding.</summary>
		internal static void Triangulate(MeshFace face, List<MeshFaceVertex> into, Func<MeshFaceVertex, MeshFaceVertex> move)
		{
			MeshFaceVertex[] v = face.Vertices;
			int n = v.Length;
			switch (face.Flags & FaceFlags.FaceTypeMask)
			{
				case FaceFlags.Triangles:
					for (int k = 0; k + 2 < n; k += 3)
					{
						into.Add(move(v[k])); into.Add(move(v[k + 1])); into.Add(move(v[k + 2]));
					}
					break;
				case FaceFlags.Quads:
					for (int k = 0; k + 3 < n; k += 4)
					{
						into.Add(move(v[k])); into.Add(move(v[k + 1])); into.Add(move(v[k + 2]));
						into.Add(move(v[k])); into.Add(move(v[k + 2])); into.Add(move(v[k + 3]));
					}
					break;
				case FaceFlags.TriangleStrip:
					for (int k = 0; k + 2 < n; k++)
					{
						if ((k & 1) == 0) { into.Add(move(v[k])); into.Add(move(v[k + 1])); into.Add(move(v[k + 2])); }
						else { into.Add(move(v[k + 1])); into.Add(move(v[k])); into.Add(move(v[k + 2])); }
					}
					break;
				case FaceFlags.QuadStrip:
					for (int k = 0; k + 3 < n; k += 2)
					{
						into.Add(move(v[k])); into.Add(move(v[k + 1])); into.Add(move(v[k + 3]));
						into.Add(move(v[k])); into.Add(move(v[k + 3])); into.Add(move(v[k + 2]));
					}
					break;
				default: // polygon (and not set): a fan
					for (int k = 1; k + 1 < n; k++)
					{
						into.Add(move(v[0])); into.Add(move(v[k])); into.Add(move(v[k + 1]));
					}
					break;
			}
		}

		/// <summary>A copy of the prototype with only its see-through faces (vertices and materials shared).</summary>
		private static StaticObject RestOf(StaticObject prototype, bool[] solid)
		{
			StaticObject rest = new StaticObject(Program.CurrentHost);
			rest.Mesh.Vertices = prototype.Mesh.Vertices;
			rest.Mesh.Materials = prototype.Mesh.Materials;
			List<MeshFace> faces = new List<MeshFace>();
			for (int f = 0; f < prototype.Mesh.Faces.Length; f++)
			{
				if (!solid[f]) faces.Add(prototype.Mesh.Faces[f]);
			}
			rest.Mesh.Faces = faces.ToArray();
			return rest;
		}
	}
}
