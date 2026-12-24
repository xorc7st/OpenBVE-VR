// OpenBVE VR: car doors that a train's files leave standing still (DESIGN §17.42).
//
// The R32 Phase II sets' two end cars ("D" and "L") list the same four door leaves as their middle cars, but without the
// line that moves them: seen from inside, on foot, the first and last cars' doors never opened. The train's files stay as
// they are; here, in memory, a car none of whose doors move borrows the movement from another car of the same train that
// has the same leaf (the same model file) and faces the same way (a reversed car's functions name the other side's doors).
using System;
using System.Collections.Generic;
using LibRender2.Trains;
using OpenBveApi.FunctionScripting;
using OpenBveApi.Objects;
using TrainManager.Car;
using TrainManager.Trains;

namespace OpenBve.Graphics
{
	internal static class VrCarDoors
	{
		private static readonly HashSet<Instructions> DoorWords = new HashSet<Instructions>
		{
			Instructions.Doors, Instructions.DoorsIndex, Instructions.LeftDoors, Instructions.RightDoors, Instructions.LeftDoorsTarget, Instructions.RightDoorsTarget,
			Instructions.LeftDoorsIndex, Instructions.RightDoorsIndex, Instructions.LeftDoorsTargetIndex, Instructions.RightDoorsTargetIndex
		};

		/// <summary>Does this function follow the doors?</summary>
		internal static bool ByDoors(AnimationScript f) => f is FunctionScript s && s.InstructionSet != null && Array.Exists(s.InstructionSet, DoorWords.Contains);

		/// <summary>A part the doors move.</summary>
		internal static bool ByDoors(AnimatedObject e) => ByDoors(e.TranslateXFunction) || ByDoors(e.TranslateYFunction) || ByDoors(e.TranslateZFunction);

		/// <summary>At load, before the kit: gives the cars whose doors stand still the movement of the train's others.</summary>
		internal static void Lend(TrainBase train)
		{
			if (train?.Cars == null) return;
			Dictionary<string, AnimatedObject> movers = new Dictionary<string, AnimatedObject>();
			List<int> still = new List<int>();
			for (int i = 0; i < train.Cars.Length; i++)
			{
				bool moves = false;
				foreach (AnimatedObject e in Parts(train.Cars[i]))
				{
					if (!ByDoors(e)) continue;
					moves = true;
					string key = Key(e);
					if (key != null && !movers.ContainsKey(key)) movers[key] = e;
				}
				if (!moves && !VrWalk.Truck(train, i)) still.Add(i);
			}
			if (movers.Count == 0) return;
			foreach (int i in still)
			{
				int lent = 0;
				foreach (AnimatedObject e in Parts(train.Cars[i]))
				{
					if (e.TranslateXFunction != null || e.TranslateYFunction != null || e.TranslateZFunction != null) continue;
					string key = Key(e);
					if (key == null || !movers.TryGetValue(key, out AnimatedObject from)) continue;
					e.TranslateXFunction = from.TranslateXFunction?.Clone();
					e.TranslateYFunction = from.TranslateYFunction?.Clone();
					e.TranslateZFunction = from.TranslateZFunction?.Clone();
					e.TranslateXDirection = from.TranslateXDirection;
					e.TranslateYDirection = from.TranslateYDirection;
					e.TranslateZDirection = from.TranslateZDirection;
					e.RefreshRate = from.RefreshRate;
					lent++;
				}
				Program.FileSystem.AppendToLogFile("VR: car " + (i + 1) + "'s doors don't move in this train's files: " +
				                                   (lent > 0 ? lent + " leaf part(s) now move as in its other cars." : "no other car has the same doors to go by."));
			}
		}

		private static IEnumerable<AnimatedObject> Parts(CarBase car)
		{
			if (!car.CarSections.TryGetValue(CarSectionType.Exterior, out CarSection body) || body.Groups == null) yield break;
			foreach (ElementsGroup g in body.Groups)
			{
				if (g?.Elements == null) continue;
				foreach (AnimatedObject e in g.Elements)
				{
					if (e != null) yield return e;
				}
			}
		}

		/// <summary>The part's model file and which way round its car runs (a reversed car's directions are turned).</summary>
		private static string Key(AnimatedObject e)
		{
			if (e.StateFiles == null || e.StateFiles.Length == 0 || string.IsNullOrEmpty(e.StateFiles[0])) return null;
			return e.StateFiles[0].Replace('\\', '/').ToLowerInvariant() + (e.TranslateZDirection.Z < 0.0 ? "|reversed" : "|forward");
		}
	}
}
