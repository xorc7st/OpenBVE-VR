using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using LibRender2.Textures;
using OpenBveApi.Graphics;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Routes;
using OpenBveApi.Textures;

namespace LibRender2.Objects
{
	public class VisibleObjectLibrary
	{
		private readonly BaseRenderer renderer;

		public readonly QuadTree quadTree;

		public readonly ConcurrentDictionary<ObjectState, byte> Objects;
		private readonly List<FaceState> myOpaqueFaces;
		private readonly List<FaceState> myAlphaFaces;
		private readonly List<FaceState> myOverlayOpaqueFaces;
		private List<FaceState> myOverlayAlphaFaces;

		// Reusable buffers for the per-frame alpha sort (avoids LINQ allocation churn).
		private sealed class PolygonSortScratch
		{
			public double[] Distances = new double[0];
			public double[] Facings = new double[0];
			public int[] Order = new int[0];
			public readonly IComparer<int> Compare;

			public PolygonSortScratch()
			{
				Compare = new PolygonOrderComparer(this);
			}
		}

		private sealed class PolygonOrderComparer : IComparer<int>
		{
			private readonly PolygonSortScratch scratch;

			public PolygonOrderComparer(PolygonSortScratch scratch)
			{
				this.scratch = scratch;
			}

			public int Compare(int x, int y)
			{
				int c = scratch.Distances[x].CompareTo(scratch.Distances[y]);
				if (c != 0)
				{
					return c;
				}
				c = scratch.Facings[y].CompareTo(scratch.Facings[x]);
				return c != 0 ? c : x.CompareTo(y);
			}
		}

		private readonly PolygonSortScratch alphaSortScratch = new PolygonSortScratch();
		private readonly PolygonSortScratch overlaySortScratch = new PolygonSortScratch();

		public readonly ReadOnlyCollection<FaceState> OpaqueFaces;  // StaticOpaque and DynamicOpaque
		public readonly ReadOnlyCollection<FaceState> OverlayOpaqueFaces;
		public readonly ReadOnlyCollection<FaceState> AlphaFaces;  // DynamicAlpha
		public ReadOnlyCollection<FaceState> OverlayAlphaFaces;

		public readonly object LockObject = new object();

		internal VisibleObjectLibrary(BaseRenderer Renderer)
		{
			renderer = Renderer;
			// Note: .Net has no Concurrent HashSet, so use a dictionary with a byte value instead
			// previous approach used a List and Contains()
			Objects = new ConcurrentDictionary<ObjectState, byte>();
			myOpaqueFaces = new List<FaceState>();
			myAlphaFaces = new List<FaceState>();
			myOverlayOpaqueFaces = new List<FaceState>();
			myOverlayAlphaFaces = new List<FaceState>();

			OpaqueFaces = myOpaqueFaces.AsReadOnly();
			AlphaFaces = myAlphaFaces.AsReadOnly();
			OverlayOpaqueFaces = myOverlayOpaqueFaces.AsReadOnly();
			OverlayAlphaFaces = myOverlayAlphaFaces.AsReadOnly();
			quadTree = new QuadTree(renderer.currentOptions.ViewingDistance);
		}

		/// <summary>Hidden objects whose faces are still in the lists until Purge.</summary>
		private readonly HashSet<ObjectState> pendingHide = new HashSet<ObjectState>();

		/// <summary>Takes the faces of every object hidden since the last call out of the lists. Call before reading them.</summary>
		public void Purge()
		{
			lock (LockObject)
			{
				if (pendingHide.Count == 0)
				{
					return;
				}
				myOpaqueFaces.RemoveAll(x => pendingHide.Contains(x.Object));
				myAlphaFaces.RemoveAll(x => pendingHide.Contains(x.Object));
				myOverlayOpaqueFaces.RemoveAll(x => pendingHide.Contains(x.Object));
				myOverlayAlphaFaces.RemoveAll(x => pendingHide.Contains(x.Object));
				pendingHide.Clear();
			}
		}

		private bool AddObject(ObjectState state)
		{
			return state != null && state.Prototype != null && Objects.TryAdd(state, 0);
		}

		private void RemoveObject(ObjectState state)
		{
			if (state == null)
			{
				return;
			}
			lock (LockObject)
			{
				if (Objects.TryRemove(state, out _))
				{
					// OpenBVE VR: its faces leave the lists at the next Purge, all hidden objects in one pass (hiding a
					// car's couple of thousand parts one list scan each took tens of milliseconds)
					pendingHide.Add(state);
				}	
			}
			
		}

		public void Clear()
		{
			lock (LockObject)
			{
				Objects.Clear();
				pendingHide.Clear();
				lock (vrShows) vrShows.Clear();
				myOpaqueFaces.Clear();
				myAlphaFaces.Clear();
				myOverlayOpaqueFaces.Clear();
				myOverlayAlphaFaces.Clear();
				renderer.StaticObjectStates.Clear();
				renderer.DynamicObjectStates.Clear();
			}
		}

		public void ShowObject(ObjectState State, ObjectType Type)
		{
			bool result = AddObject(State);
			
			if (!result)
			{
				return;
			}
			lock (LockObject)
			{
				if (pendingHide.Remove(State))
				{
					// hidden and shown again before a purge: its old faces go first
					RemoveFaces(State);
				}
			}

			// Per-material cache: avoid repeated textureCache lookups for faces sharing the same material
			Dictionary<int, AlphaFaceClassification> materialCache = new Dictionary<int, AlphaFaceClassification>();

			foreach (MeshFace face in State.Prototype.Mesh.Faces)
			{
				if (face.Vertices.Length == 0)
				{
					// defensive, may occur if ObjectOptimisation is disabled or object is too big to optimise
					continue;
				}

				if (!materialCache.TryGetValue(face.Material, out AlphaFaceClassification classification))
				{
					classification = ClassifyFace(State, face, Type);
					materialCache[face.Material] = classification;
				}

				bool alpha = classification.Alpha;
				List<FaceState> list;

				if (alpha && classification.BinaryAlpha && Type != ObjectType.Overlay && VrDrawnOnce(State, face))
				{
					// OpenBVE VR: it shows nothing half see-through: with the solid ones, once. (At the end, without looking for others
					// of its kind: that takes a while with thousands of them, and they're brought together as they're drawn.)
					lock (LockObject)
					{
						myOpaqueFaces.Add(new FaceState(State, face, renderer));
					}
					continue;
				}

				switch (Type)
				{
					case ObjectType.Static:
					case ObjectType.Dynamic:
						list = alpha ? myAlphaFaces : myOpaqueFaces;
						break;
					case ObjectType.Overlay:
						list = alpha ? myOverlayAlphaFaces : myOverlayOpaqueFaces;
						break;
					default:
						throw new ArgumentOutOfRangeException(nameof(Type), Type, null);
				}

				lock (LockObject)
				{
					if (!alpha)
					{
						/*
						 * If an opaque face, itinerate through the list to see if the prototype is present in the list
						 * When the new renderer is in use, this prevents re-binding the VBO as it is simply re-drawn with
						 * a different translation matrix
						 * NOTE: The shader isn't currently smart enough to do depth discards, so if this changes may need to
						 * be revisited
						 */
						if (list.Count == 0)
						{
							list.Add(new FaceState(State, face, renderer, classification.AdditiveBlend, classification.BinaryAlpha));
						}
						else
						{
							for (int i = 0; i < list.Count; i++)
							{

								if (list[i].Object.Prototype == State.Prototype)
								{
									list.Insert(i, new FaceState(State, face, renderer, classification.AdditiveBlend, classification.BinaryAlpha));
									break;
								}

								if (i == list.Count - 1)
								{
									list.Add(new FaceState(State, face, renderer, classification.AdditiveBlend, classification.BinaryAlpha));
									break;
								}
							}
						}
					}
					else
					{
						/*
						 * Alpha faces should be inserted at the end of the list- We're going to sort it anyway so it makes no odds
						 */
						list.Add(new FaceState(State, face, renderer, classification.AdditiveBlend, classification.BinaryAlpha));
					}
				}
			}
		}

		/// <summary>OpenBVE VR: what each face shows of its picture, once it has been looked at (by its list of corners; and the
		/// picture it had then: a timetable's changes on the way)</summary>
		private readonly Dictionary<MeshFaceVertex[], KeyValuePair<VrSoftMap, VrSoftMap.Shows>> vrShows = new Dictionary<MeshFaceVertex[], KeyValuePair<VrSoftMap, VrSoftMap.Shows>>();

		/// <summary>OpenBVE VR: a face of a see-through picture that shows only solid places of it; on a train also a plain cut-out.
		/// (Not the route's cut-outs: with hard edges, trees far away go thin.)</summary>
		public bool VrDrawnOnce(ObjectState state, MeshFace face)
		{
			if (!VrSoftMap.On || state.VrSlides) return false;
			MeshMaterial material = state.Prototype.Mesh.Materials[face.Material];
			VrSoftMap map = material.DaytimeTexture?.VrSoft;
			if (map == null || (material.Flags & (MaterialFlags.CrossFadeTexture | MaterialFlags.DisableTextureAlpha)) != 0) return false;
			KeyValuePair<VrSoftMap, VrSoftMap.Shows> seen;
			lock (vrShows)
			{
				if (!vrShows.TryGetValue(face.Vertices, out seen) || seen.Key != map)
				{
					vrShows[face.Vertices] = seen = new KeyValuePair<VrSoftMap, VrSoftMap.Shows>(map, map.Of(state.Prototype.Mesh, face, material.WrapMode));
				}
			}
			return seen.Value == VrSoftMap.Shows.Solid || seen.Value == VrSoftMap.Shows.CutOut && state.VrTrainPart;
		}

		/// <summary>OpenBVE VR: on its own, or ShowObject made an object for these lines at every call, needed or not.</summary>
		private void RemoveFaces(ObjectState State)
		{
			myOpaqueFaces.RemoveAll(x => x.Object == State);
			myAlphaFaces.RemoveAll(x => x.Object == State);
			myOverlayOpaqueFaces.RemoveAll(x => x.Object == State);
			myOverlayAlphaFaces.RemoveAll(x => x.Object == State);
		}

		/// <summary>Describes how a single face of an object is drawn</summary>
		private struct AlphaFaceClassification
		{
			/// <summary>Whether the face is drawn in the blended alpha pass</summary>
			public bool Alpha;
			/// <summary>Whether the face is additively blended, and so independent of the draw order in every pass</summary>
			public bool AdditiveBlend;
			/// <summary>Whether the face's alpha is binary and it has no distinct nighttime texture</summary>
			public bool BinaryAlpha;
		}

		/// <summary>Determines how a single face of an object is drawn</summary>
		private AlphaFaceClassification ClassifyFace(ObjectState State, MeshFace face, ObjectType Type)
		{
			AlphaFaceClassification classification = new AlphaFaceClassification();
			MeshMaterial material = State.Prototype.Mesh.Materials[face.Material];

			if (Type == ObjectType.Overlay && renderer.Camera.CurrentRestriction != CameraRestrictionMode.NotAvailable)
			{
				classification.Alpha = true;
			}
			else if (material.Color.A != 255)
			{
				classification.Alpha = true;
			}
			else if (material.BlendMode == MeshMaterialBlendMode.Additive)
			{
				classification.Alpha = true;
				// Additive blending is commutative, so the draw order never matters
				classification.AdditiveBlend = true;
			}
			else if (material.GlowAttenuationData != 0)
			{
				classification.Alpha = true;
			}
			else
			{
				TextureTransparencyType transparencyType = GetTextureTransparencyType(material.DaytimeTexture);

				if (transparencyType == TextureTransparencyType.Alpha)
				{
					classification.Alpha = true;
					// A binary alpha contains only fully transparent or fully opaque pixels. A distinct nighttime
					// texture is drawn as a second blended polygon which may contribute partially transparent
					// pixels however, so such a face does not qualify.
					classification.BinaryAlpha = material.NighttimeTexture == null || material.NighttimeTexture == material.DaytimeTexture;
				}
				// Partial means the texture is binary, it's either fully solid or fully clear.
				// (This covers textures that use a colour key to make things transparent.)
				// So we clip it with a simple alpha test - blending would only smear the edge.
			}

			if (!classification.Alpha)
			{
				TextureTransparencyType transparencyType = GetTextureTransparencyType(material.NighttimeTexture);

				if (transparencyType == TextureTransparencyType.Alpha)
				{
					classification.Alpha = true;
				}
				// Same thing here binary texture, so just clip it.
				// Blending would create a faint, unwanted edge.
			}

			return classification;
		}

		/// <summary>OpenBVE VR: whether a static object's face is drawn in the solid pass (so its draw order never matters
		/// and it can be merged with others, VrStaticMerge, docs/standalone-study.md §4).</summary>
		public bool IsSolidStaticFace(ObjectState state, MeshFace face)
		{
			return !ClassifyFace(state, face, ObjectType.Static).Alpha;
		}

		/// <summary>OpenBVE VR: whether a see-through face is a cut-out (its texture's pixels are fully clear or fully solid,
		/// not additive), which could be drawn with an alpha test in the solid pass, unsorted (docs/standalone-study.md §4).</summary>
		public bool IsCutoutFace(ObjectState state, MeshFace face)
		{
			AlphaFaceClassification c = ClassifyFace(state, face, ObjectType.Static);
			return c.Alpha && c.BinaryAlpha && !c.AdditiveBlend;
		}

		/// <summary>Gets the transparency type of a material texture, defaulting to opaque if it cannot be decoded</summary>
		private TextureTransparencyType GetTextureTransparencyType(Texture handle)
		{
			Texture texture = GetTransparencySourceTexture(handle);

			// as loading the cached texture may have failed, e.g. corrupt file etc
			return texture == null ? TextureTransparencyType.Opaque : texture.GetTransparencyType();
		}

		public void HideObject(ObjectState State)
		{
			RemoveObject(State);
		}

		/// <summary>Gets a decoded texture for transparency classification without forcing a full re-decode.</summary>
		/// <param name="handle">The material texture handle.</param>
		/// <returns>A decoded texture, or null if unavailable.</returns>
		/// <remarks>Unload drops textureCache entries, but the register-time decode survives on the
		/// handle (DecodedTexture) and is reused while the source file is unchanged.</remarks>
		private Texture GetTransparencySourceTexture(Texture handle)
		{
			if (handle == null || handle.Origin == null) return null;
			if (TextureManager.TryGetCachedTexture(handle.Origin, out Texture cached) && cached != null) return cached;
			Texture decoded = handle.DecodedTexture;
			if (decoded != null && TextureManager.TextureFileUnchanged(handle.Origin))
			{
				TextureManager.StoreCachedTexture(handle.Origin, decoded);
				return decoded;
			}
			Stopwatch sw = Stopwatch.StartNew();
			bool ok = handle.Origin.GetTexture(out Texture fresh);
			sw.Stop();
			TextureManager.TextureDecodeTime += sw.ElapsedMilliseconds;
			if (!ok || fresh == null)
			{
				// Do not cache failures: a null value here caused NRE in TextureManager.LoadTextureInternal
				return null;
			}
			TextureManager.StoreCachedTexture(handle.Origin, fresh);
			return fresh;
		}

		public List<FaceState> GetSortedPolygons(bool overlay = false)
		{
			Purge();
			if (overlay)
			{
				List<FaceState> sorted = GetSortedPolygons(myOverlayAlphaFaces.AsReadOnly(), overlaySortScratch);
				myOverlayAlphaFaces = sorted;
				OverlayAlphaFaces = myOverlayAlphaFaces.AsReadOnly();
				return OverlayAlphaFaces.ToList();
			}
			return GetSortedPolygons(AlphaFaces, alphaSortScratch);
		}

		/// <summary>OpenBVE VR: some of the see-through faces, in the order they are drawn in. The headset sorts what's in view: all
		/// of them, with everything behind you, took up to 2 ms of a frame with a train of ten cars (DESIGN §17.44).</summary>
		public List<FaceState> GetSortedPolygons(List<FaceState> faces) => GetSortedPolygons(faces, alphaSortScratch);

		private List<FaceState> GetSortedPolygons(IList<FaceState> faces, PolygonSortScratch scratch)
		{
			// calculate distance
			int count = faces.Count;
			if (scratch.Distances.Length < count)
			{
				int size = scratch.Distances.Length == 0 ? Math.Max(count, 64) : scratch.Distances.Length;
				while (size < count)
				{
					size *= 2;
				}
				scratch.Distances = new double[size];
				scratch.Facings = new double[size];
				scratch.Order = new int[size];
			}
			double[] distances = scratch.Distances;
			double[] facings = scratch.Facings;
			Array.Clear(distances, 0, count);
			Array.Clear(facings, 0, count);

			void Measure(int i)
			{
				if (faces[i].Face.Vertices.Length >= 3)
				{
					Vector4 v0 = new Vector4(faces[i].Object.Prototype.Mesh.Vertices[faces[i].Face.Vertices[0]].Coordinates, 1.0);
					Vector4 v1 = new Vector4(faces[i].Object.Prototype.Mesh.Vertices[faces[i].Face.Vertices[1]].Coordinates, 1.0);
					Vector4 v2 = new Vector4(faces[i].Object.Prototype.Mesh.Vertices[faces[i].Face.Vertices[2]].Coordinates, 1.0);
					Vector4 w1 = v1 - v0;
					Vector4 w2 = v2 - v0;
					v0.Z *= -1.0;
					w1.Z *= -1.0;
					w2.Z *= -1.0;
					v0 = Vector4.Transform(v0, faces[i].Object.ModelMatrix);
					w1 = Vector4.Transform(w1, faces[i].Object.ModelMatrix);
					w2 = Vector4.Transform(w2, faces[i].Object.ModelMatrix);
					v0.Z *= -1.0;
					w1.Z *= -1.0;
					w2.Z *= -1.0;
					Vector3 d = Vector3.Cross(w1.Xyz, w2.Xyz);
					double t = d.Norm();

					if (t != 0.0)
					{
						d /= t;
						Vector3 w0 = v0.Xyz - renderer.Camera.AbsolutePosition;
						t = Vector3.Dot(d, w0);
						distances[i] = -t * t;

						//  Keep the sign of t (t > 0 is back-facing, t < 0 is front-facing) to break ties
						//  between overlapping transparent surfaces. Without this, equal distances result
						//  in random draw order and visible seam artifacts along shared edges.

						facings[i] = t;
					}
				}
			}
			// OpenBVE VR: handing a few faces out to other threads, and waiting for the last of them, takes longer than doing them
			if (count < 1000) for (int i = 0; i < count; i++) Measure(i);
			else Parallel.For(0, count, Measure);
			// sort
			// Primary sort: distance (far -> near). Secondary sort: back faces before front faces.
			// Putting back faces first keeps double-sided transparent meshes blending in the right
			// order no matter how they were inserted. The sort must stay stable so coplanar triangles
			// in the same face don't get scrambled.

			int[] order = scratch.Order;
			for (int i = 0; i < count; i++)
			{
				order[i] = i;
			}
			Array.Sort(order, 0, count, scratch.Compare);
			List<FaceState> result = new List<FaceState>(count);
			for (int i = 0; i < count; i++)
			{
				result.Add(faces[order[i]]);
			}
			return result;
		}
	}
}
