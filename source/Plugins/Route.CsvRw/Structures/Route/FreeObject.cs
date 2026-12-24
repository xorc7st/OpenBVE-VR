using System.Collections.Generic;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.World;
using RouteManager2;

namespace CsvRwRouteParser
{
	internal class FreeObj : AbstractStructure
	{
		/// <summary>The routefile index of the object</summary>
		private readonly int Type;
		/// <summary>The position of the object</summary>
		private readonly Vector2 Position;
		/// <summary>The yaw of the object (radians)</summary>
		private readonly double Yaw;
		/// <summary>The pitch of the object (radians)</summary>
		private readonly double Pitch;
		/// <summary>The roll of the object (radians)</summary>
		private readonly double Roll;

		/// <summary>OpenBVE VR: the free object types (route indices) that are conductor's boards, and their files.</summary>
		internal static readonly Dictionary<int, string> Boards = new Dictionary<int, string>();

		/// <summary>OpenBVE VR: the free object types whose files the route's VR file names (VrPlacedObject.Key).</summary>
		internal static readonly Dictionary<int, string> Watched = new Dictionary<int, string>();

		internal FreeObj(double trackPosition, int type, Vector2 position, double yaw, double pitch = 0, double roll = 0) : base(trackPosition)
		{
			Type = type;
			Position = position;
			Yaw = yaw;
			Pitch = pitch;
			Roll = roll;
		}

		internal void CreateRailAligned(ObjectDictionary FreeObjects, double TrackPositionOverride, Vector3 WorldPosition, Transformation RailTransformation, double StartingDistance, double EndingDistance)
		{
			double dz = TrackPositionOverride - StartingDistance;
			WorldPosition += Position.X * RailTransformation.X + Position.Y * RailTransformation.Y + dz * RailTransformation.Z;
			FreeObjects.TryGetValue(Type, out UnifiedObject obj);
			obj?.CreateObject(WorldPosition, RailTransformation, new Transformation(Yaw, Pitch, Roll), new ObjectCreationParameters(TrackPositionOverride, StartingDistance, EndingDistance));
			Board(obj, WorldPosition, RailTransformation, TrackPositionOverride);
			Watch(obj, WorldPosition, RailTransformation, TrackPositionOverride);
		}

		internal void CreateRailAligned(ObjectDictionary FreeObjects, Vector3 WorldPosition, Transformation RailTransformation, double StartingDistance, double EndingDistance)
		{
			double dz = TrackPosition - StartingDistance;
			WorldPosition += Position.X * RailTransformation.X + Position.Y * RailTransformation.Y + dz * RailTransformation.Z;
			FreeObjects.TryGetValue(Type, out UnifiedObject obj);
			obj?.CreateObject(WorldPosition, RailTransformation, new Transformation(Yaw, Pitch, Roll), new ObjectCreationParameters(TrackPosition, StartingDistance, EndingDistance));
			Board(obj, WorldPosition, RailTransformation, TrackPosition);
			Watch(obj, WorldPosition, RailTransformation, TrackPosition);
		}

		internal void CreateGroundAligned(ObjectDictionary FreeObjects, Vector3 WorldPosition, Transformation GroundTransformation, Vector2 Direction, double Height, double StartingDistance, double EndingDistance)
		{
			double d = TrackPosition - StartingDistance;
			Vector3 wpos = WorldPosition + new Vector3(Direction.X * d + Direction.Y * Position.X, Position.Y - Height, Direction.Y * d - Direction.X * Position.X);
			FreeObjects.TryGetValue(Type, out UnifiedObject obj);
			obj?.CreateObject(wpos, GroundTransformation, new Transformation(Yaw, Pitch, Roll), new ObjectCreationParameters(TrackPosition, StartingDistance, EndingDistance));
			Board(obj, wpos, GroundTransformation, TrackPosition);
			Watch(obj, wpos, GroundTransformation, TrackPosition, Height);
		}

		/// <summary>OpenBVE VR: if the route's VR file asks about this model, note where it went: its origin and its own axes.</summary>
		private void Watch(UnifiedObject obj, Vector3 position, Transformation baseTransformation, double trackPosition, double height = 0.0)
		{
			if (obj == null || !Watched.TryGetValue(Type, out string file) || Plugin.CurrentRoute?.VrPlacedObjects == null)
			{
				return;
			}
			Transformation own = new Transformation(Yaw, Pitch, Roll);
			Vector3 Axis(Vector3 a)
			{
				Vector3 v = new Vector3(a);
				v.Rotate(own);
				v.Rotate(baseTransformation);
				return v;
			}
			Plugin.CurrentRoute.VrPlacedObjects.Add(new VrPlacedObject
			{
				File = file, Position = position, X = Axis(new Vector3(1, 0, 0)), Y = Axis(new Vector3(0, 1, 0)), Z = Axis(new Vector3(0, 0, 1)), TrackPosition = trackPosition, Height = height
			});
		}

		/// <summary>OpenBVE VR: if this is a conductor's board, note where it went (its middle, and the way it faces).</summary>
		private void Board(UnifiedObject obj, Vector3 position, Transformation baseTransformation, double trackPosition)
		{
			if (obj == null || !Boards.TryGetValue(Type, out string file) || Plugin.CurrentRoute?.ConductorBoards == null)
			{
				return;
			}
			// the middle of its model, else its origin
			Vector3 middle = Vector3.Zero;
			if (obj is StaticObject s && s.Mesh?.Vertices != null && s.Mesh.Vertices.Length > 0)
			{
				Vector3 lo = s.Mesh.Vertices[0].Coordinates, hi = lo;
				foreach (VertexTemplate v in s.Mesh.Vertices)
				{
					Vector3 c = v.Coordinates;
					lo = new Vector3(System.Math.Min(lo.X, c.X), System.Math.Min(lo.Y, c.Y), System.Math.Min(lo.Z, c.Z));
					hi = new Vector3(System.Math.Max(hi.X, c.X), System.Math.Max(hi.Y, c.Y), System.Math.Max(hi.Z, c.Z));
				}
				middle = 0.5 * (lo + hi);
			}
			Transformation own = new Transformation(Yaw, Pitch, Roll);
			Vector3 m = new Vector3(middle);
			m.Rotate(own);
			m.Rotate(baseTransformation);
			// A board faces the track: from its side of the rail, back across it.
			Vector3 across = new Vector3(baseTransformation.X);
			Vector3 facing = Position.X > 0.0 ? -across : across;
			Plugin.CurrentRoute.ConductorBoards.Add(new ConductorBoard { Position = position + m, Facing = facing, TrackPosition = trackPosition, Rail = 0, File = file });
		}
	}
}
