using LibRender2;
using LibRender2.Camera;
using LibRender2.Cameras;
using LibRender2.Smoke;
using LibRender2.Trains;
using OpenBveApi;
using OpenBveApi.Graphics;
using OpenBveApi.Math;
using OpenBveApi.Motor;
using OpenBveApi.Objects;
using OpenBveApi.Routes;
using OpenBveApi.Runtime;
using OpenBveApi.Trains;
using OpenBveApi.World;
using System;
using System.Collections.Generic;
using System.Linq;
using TrainManager.Brake;
using TrainManager.BrakeSystems;
using TrainManager.Car.Systems;
using TrainManager.Cargo;
using TrainManager.Handles;
using TrainManager.Motor;
using TrainManager.Power;
using TrainManager.SafetySystems;
using TrainManager.Trains;

namespace TrainManager.Car
{
	/*
	 * TEMPORARY NAME AND CLASS TO ALLOW FOR MOVE IN PARTS
	 */
	public class CarBase : AbstractCar
	{
		/// <summary>A reference to the base train</summary>
		public TrainBase baseTrain;
		/// <summary>The front bogie</summary>
		public Bogie FrontBogie;
		/// <summary>The rear bogie</summary>
		public Bogie RearBogie;
		/// <summary>The doors for this car</summary>
		public Door[] Doors;
		/// <summary>The horns attached to this car</summary>
		public Horn[] Horns;
		/// <summary>Contains the physics properties for the car</summary>
		public readonly CarPhysics Specs;
		/// <summary>The car brake for this car</summary>
		public CarBrake CarBrake;
		/// <summary>The car sections (objects) attached to the car</summary>
		public Dictionary<CarSectionType, CarSection> CarSections;
		/// <summary>The index of the current car section</summary>
		public CarSectionType CurrentCarSection;
		/// <summary>The driver's eye position within the car</summary>
		public Vector3 Driver;
		/// <summary>The current yaw of the driver's eyes</summary>
		public double DriverYaw;
		/// <summary>The current pitch of the driver's eyes</summary>
		public double DriverPitch;
		/// <summary>Whether currently visible from the in-game camera location</summary>
		public bool CurrentlyVisible;
		/// <summary>Whether currently derailed</summary>
		public bool Derailed;
		/// <summary>Whether currently toppled over</summary>
		public bool Topples;
		/// <summary>The coupler between cars</summary>
		public Coupler Coupler;
		/// <summary>The breaker</summary>
		public Breaker Breaker;
		/// <summary>The windscreen</summary>
		public Windscreen Windscreen;
		/// <summary>The hold brake for this car</summary>
		public CarHoldBrake HoldBrake;
		/// <summary>The readhesion device for this car</summary>
		public AbstractReAdhesionDevice ReAdhesionDevice;
		/// <summary>The position of the beacon receiver within the car</summary>
		public double BeaconReceiverPosition;
		/// <summary>The beacon receiver</summary>
		public TrackFollower BeaconReceiver;
		/// <summary>Stores the camera restriction mode for the interior view of this car</summary>
		public CameraRestrictionMode CameraRestrictionMode = CameraRestrictionMode.NotSpecified;
		/// <summary>The current camera restriction mode for this car</summary>
		public CameraRestriction CameraRestriction;
		/// <summary>Stores the camera interior camera alignment for this car</summary>
		public CameraAlignment InteriorCamera;
		/// <summary>Whether loading sway is enabled for this car</summary>
		public bool EnableLoadingSway = true;
		/// <summary>Whether this car has an interior view</summary>
		public bool HasInteriorView = false;
		/// <summary>Contains the generic sounds attached to the car</summary>
		public CarSounds Sounds;
		/// <summary>The cargo carried by the car</summary>
		public CargoBase Cargo;
		/// <summary>The car suspension</summary>
		public Suspension Suspension;
		/// <summary>The flange sounds</summary>
		public Flange Flange;
		/// <summary>The run sounds</summary>
		public RunSounds Run;
		/// <summary>The traction model</summary>
		public TractionModel TractionModel;

		public List<ParticleSource> ParticleSources;

		public Dictionary<SafetySystem, AbstractSafetySystem> SafetySystems;

		public override Dictionary<PowerSupplyTypes, PowerSupply> AvailablePowerSupplies
		{
			get
			{
				if (TractionModel.Components.TryGetTypedValue(EngineComponent.Pantograph, out Pantograph pantograph))
				{
					return pantograph.AvailablePowerSupplies;
				}
				return base.AvailablePowerSupplies;
			}
		}

		private int trainCarIndex;

		public CarBase(TrainBase train, int index, double coefficientOfFriction, double coefficientOfRollingResistance, double aerodynamicDragCoefficient)
		{
			Specs = new CarPhysics();
			Brightness = new Brightness(this);
			baseTrain = train;
			trainCarIndex = index;
			CarSections = new Dictionary<CarSectionType, CarSection>();
			FrontAxle = new BVEAxle(TrainManagerBase.currentHost, train, this, coefficientOfFriction, coefficientOfRollingResistance, aerodynamicDragCoefficient);
			FrontAxle.Follower.TriggerType = index == 0 ? EventTriggerType.FrontCarFrontAxle : EventTriggerType.OtherCarFrontAxle;
			RearAxle = new BVEAxle(TrainManagerBase.currentHost, train, this, coefficientOfFriction, coefficientOfRollingResistance, aerodynamicDragCoefficient);
			RearAxle.Follower.TriggerType = index == baseTrain.Cars.Length - 1 ? EventTriggerType.RearCarRearAxle : EventTriggerType.OtherCarRearAxle;
			BeaconReceiver = new TrackFollower(TrainManagerBase.currentHost, train);
			FrontBogie = new Bogie(this, false);
			RearBogie = new Bogie(this, true);
			Doors = new Door[2];
			Horns = new[]
			{
				new Horn(this),
				new Horn(this),
				new Horn(this)
			};
			Sounds = new CarSounds();
			ChangeCarSection(CarSectionType.NotVisible);
			Cargo = new Passengers(this);
			Suspension = new Suspension(this);
			Flange = new Flange(this);
			Run = new RunSounds(this);
			ParticleSources = new List<ParticleSource>();
			SafetySystems = new Dictionary<SafetySystem, AbstractSafetySystem>();
		}

		public CarBase(TrainBase train, int index)
		{
			baseTrain = train;
			trainCarIndex = index;
			CarSections = new Dictionary<CarSectionType, CarSection>();
			CurrentCarSection = CarSectionType.NotVisible;
			FrontAxle = new BVEAxle(TrainManagerBase.currentHost, train, this);
			RearAxle = new BVEAxle(TrainManagerBase.currentHost, train, this);
			BeaconReceiver = new TrackFollower(TrainManagerBase.currentHost, train);
			FrontBogie = new Bogie(this, false);
			RearBogie = new Bogie(this, true);
			Doors = new Door[2];
			Horns = new[]
			{
				new Horn(this),
				new Horn(this),
				new Horn(this)
			};
			Brightness = new Brightness(this);
			Cargo = new Passengers(this);
			Specs = new CarPhysics();
			Suspension = new Suspension(this);
			Flange = new Flange(this);
			Run = new RunSounds(this);
			Sounds = new CarSounds();
			Coupler = new Coupler(0, 0, this, null);
			ParticleSources = new List<ParticleSource>();
			SafetySystems = new Dictionary<SafetySystem, AbstractSafetySystem>();
		}

		/// <summary>Moves the car</summary>
		/// <param name="Delta">The delta to move</param>
		public void Move(double Delta)
		{
			if (baseTrain.State < TrainState.DisposePending)
			{
				FrontAxle.Follower.UpdateRelative(Delta, true, true);
				FrontBogie.FrontAxle.Follower.UpdateRelative(Delta, true, true);
				FrontBogie.RearAxle.Follower.UpdateRelative(Delta, true, true);
				if (baseTrain.State < TrainState.DisposePending)
				{
					RearAxle.Follower.UpdateRelative(Delta, true, true);
					RearBogie.FrontAxle.Follower.UpdateRelative(Delta, true, true);
					RearBogie.RearAxle.Follower.UpdateRelative(Delta, true, true);
					if (baseTrain.State < TrainState.DisposePending)
					{
						BeaconReceiver.UpdateRelative(Delta, true, false);
					}
				}
			}
		}

		/// <summary>Moves the car as a result of a collision</summary>
		/// <param name="Delta">The delta to move</param>
		public void MoveDueToCollision(double Delta)
		{
			FrontAxle.Follower.UpdateRelative(Delta, false, false);
			RearAxle.Follower.UpdateRelative(Delta, false, false);
			FrontBogie.FrontAxle.Follower.UpdateRelative(Delta, false, false);
			FrontBogie.RearAxle.Follower.UpdateRelative(Delta, false, false);
			RearBogie.FrontAxle.Follower.UpdateRelative(Delta, false, false);
			RearBogie.RearAxle.Follower.UpdateRelative(Delta, false, false);
		}

		/// <summary>Call this method to update all track followers attached to the car</summary>
		/// <param name="NewTrackPosition">The track position change</param>
		/// <param name="UpdateWorldCoordinates">Whether to update the world co-ordinates</param>
		/// <param name="AddTrackInaccuracy">Whether to add track inaccuracy</param>
		public void UpdateTrackFollowers(double NewTrackPosition, bool UpdateWorldCoordinates, bool AddTrackInaccuracy)
		{
			//Car axles
			FrontAxle.Follower.UpdateRelative(NewTrackPosition, UpdateWorldCoordinates, AddTrackInaccuracy);
			RearAxle.Follower.UpdateRelative(NewTrackPosition, UpdateWorldCoordinates, AddTrackInaccuracy);
			//Front bogie axles
			FrontBogie.FrontAxle.Follower.UpdateRelative(NewTrackPosition, UpdateWorldCoordinates, AddTrackInaccuracy);
			FrontBogie.RearAxle.Follower.UpdateRelative(NewTrackPosition, UpdateWorldCoordinates, AddTrackInaccuracy);
			//Rear bogie axles

			RearBogie.FrontAxle.Follower.UpdateRelative(NewTrackPosition, UpdateWorldCoordinates, AddTrackInaccuracy);
			RearBogie.RearAxle.Follower.UpdateRelative(NewTrackPosition, UpdateWorldCoordinates, AddTrackInaccuracy);
		}

		/// <summary>Initializes the car</summary>
		public void Initialize()
		{
			for (int i = 0; i < CarSections.Count; i++)
			{
				CarSectionType k = CarSections.ElementAt(i).Key;
				CarSections[k].Initialize(false);
			}

			for (int i = 0; i < FrontBogie.CarSections.Length; i++)
			{
				FrontBogie.CarSections[i].Initialize(false);
			}

			for (int i = 0; i < RearBogie.CarSections.Length; i++)
			{
				RearBogie.CarSections[i].Initialize(false);
			}

			Brightness.PreviousBrightness = 1.0f;
			Brightness.NextBrightness = 1.0f;
		}

		/// <summary>Synchronizes the car after a period of infrequent updates</summary>
		public void Synchronize()
		{
			double s = 0.5 * (FrontAxle.Follower.TrackPosition + RearAxle.Follower.TrackPosition);
			double d = 0.5 * (FrontAxle.Follower.TrackPosition - RearAxle.Follower.TrackPosition);
			FrontAxle.Follower.UpdateAbsolute(s + d, false, false);
			RearAxle.Follower.UpdateAbsolute(s - d, false, false);
			double b = FrontAxle.Follower.TrackPosition - FrontAxle.Position + BeaconReceiverPosition;
			BeaconReceiver.UpdateAbsolute(b, false, false);
		}

		public override void CreateWorldCoordinates(Vector3 Car, out Vector3 Position, out Vector3 Direction)
		{
			Direction = FrontAxle.Follower.WorldPosition - RearAxle.Follower.WorldPosition;
			double t = Direction.NormSquared();
			if (t != 0.0)
			{
				t = 1.0 / Math.Sqrt(t);
				Direction *= t;
				double sx = Direction.Z * Up.Y - Direction.Y * Up.Z;
				double sy = Direction.X * Up.Z - Direction.Z * Up.X;
				double sz = Direction.Y * Up.X - Direction.X * Up.Y;
				double rx = 0.5 * (FrontAxle.Follower.WorldPosition.X + RearAxle.Follower.WorldPosition.X);
				double ry = 0.5 * (FrontAxle.Follower.WorldPosition.Y + RearAxle.Follower.WorldPosition.Y);
				double rz = 0.5 * (FrontAxle.Follower.WorldPosition.Z + RearAxle.Follower.WorldPosition.Z);
				Position.X = rx + sx * Car.X + Up.X * Car.Y + Direction.X * Car.Z;
				Position.Y = ry + sy * Car.X + Up.Y * Car.Y + Direction.Y * Car.Z;
				Position.Z = rz + sz * Car.X + Up.Z * Car.Y + Direction.Z * Car.Z;
			}
			else
			{
				Position = FrontAxle.Follower.WorldPosition;
				Direction = Vector3.Down;
			}
		}

		public override double TrackPosition => FrontAxle.Follower.TrackPosition;

		/// <summary>Backing property for the index of the car within the train</summary>
		public override int Index
		{
			get => trainCarIndex;
			set
			{
				if (CarSections.TryGetTypedValue(CarSectionType.Interior, out CarSection interiorSection))
				{
					interiorSection.CorrectCarIndices(value - trainCarIndex);
				}
				if (CarSections.TryGetTypedValue(CarSectionType.Exterior, out CarSection exteriorSection))
				{
					exteriorSection.CorrectCarIndices(value - trainCarIndex);
				}

				for (int i = 0; i < ParticleSources.Count; i++)
				{
					ParticleSources[i].Controller.CorrectCarIndices(value - trainCarIndex);
				}
				trainCarIndex = value;
			}
		}

		public override void Reverse(bool flipInterior = false)
		{
			// reverse axle positions
			double temp = FrontAxle.Position;
			FrontAxle.Position = -RearAxle.Position;
			RearAxle.Position = -temp;
			if (flipInterior)
			{
				if (CarSections != null && CarSections.Count > 0)
				{
					for (int i = 0; i < CarSections.Count; i++)
					{
						CarSectionType k = CarSections.ElementAt(i).Key;
						if (CarSections[k].Type == ObjectType.Overlay)
						{
							for (int j = 0; j < CarSections[k].Groups.Length; j++)
							{
								CarSections[k].Groups[j].Reverse(Driver, TrainManagerBase.Renderer.Camera.CurrentRestriction == CameraRestrictionMode.NotAvailable); // restriction not available must equal 3D cab
							}
						}
						else
						{
							foreach (AnimatedObject animatedObject in CarSections[k].Groups[0].Elements)
							{
								animatedObject.Reverse();
							}

							CarSections[k].Groups[0].Keyframes?.Reverse();
						}
						
					}
				}
				Driver = new Vector3(-Driver.X, Driver.Y, -Driver.Z);
				CameraRestriction.Reverse();
			}
			else
			{
				if (CarSections.TryGetValue(CarSectionType.Exterior, out CarSection sectionToReverse))
				{
					foreach (AnimatedObject animatedObject in sectionToReverse.Groups[0].Elements)
					{
						animatedObject.Reverse();
					}

					for (int i = 0; i < sectionToReverse.Groups.Length; i++)
					{
						sectionToReverse.Groups[i].Keyframes?.Reverse();
					}
				}	
			}

			for (int i = 0; i < ParticleSources.Count; i++)
			{
				ParticleSources[i].Offset.Z = -ParticleSources[i].Offset.Z;
			}

			(FrontBogie, RearBogie) = (RearBogie, FrontBogie);
			FrontBogie.Reverse();
			RearBogie.Reverse();
			FrontBogie.FrontAxle.Follower.UpdateAbsolute(FrontAxle.Position + FrontBogie.FrontAxle.Position, true, false);
			FrontBogie.RearAxle.Follower.UpdateAbsolute(FrontAxle.Position + FrontBogie.RearAxle.Position, true, false);
			RearBogie.FrontAxle.Follower.UpdateAbsolute(RearAxle.Position + RearBogie.FrontAxle.Position, true, false);
			RearBogie.RearAxle.Follower.UpdateAbsolute(RearAxle.Position + RearBogie.RearAxle.Position, true, false);
		}

		public override void OpenDoors(bool Left, bool Right)
		{
			bool sl = false, sr = false;
			if (Left & !Doors[0].AnticipatedOpen & (baseTrain.SafetySystems.DoorInterlockState == DoorInterlockStates.Left | baseTrain.SafetySystems.DoorInterlockState == DoorInterlockStates.Unlocked))
			{
				Doors[0].AnticipatedOpen = true;
				sl = true;
			}

			if (Right & !Doors[1].AnticipatedOpen & (baseTrain.SafetySystems.DoorInterlockState == DoorInterlockStates.Right | baseTrain.SafetySystems.DoorInterlockState == DoorInterlockStates.Unlocked))
			{
				Doors[1].AnticipatedOpen = true;
				sr = true;
			}

			if (sl)
			{
				Doors[0].OpenSound.Play(Specs.DoorOpenPitch, 1.0, this, false);
				for (int i = 0; i < Doors.Length; i++)
				{
					if (Doors[i].Direction == -1)
					{
						Doors[i].DoorLockDuration = 0.0;
					}
				}
			}

			if (sr)
			{
				Doors[1].OpenSound.Play(Specs.DoorOpenPitch, 1.0, this, false);
				for (int i = 0; i < Doors.Length; i++)
				{
					if (Doors[i].Direction == 1)
					{
						Doors[i].DoorLockDuration = 0.0;
					}
				}
			}

			for (int i = 0; i < Doors.Length; i++)
			{
				if (Doors[i].AnticipatedOpen)
				{
					Doors[i].NextReopenTime = 0.0;
					Doors[i].ReopenCounter++;
				}
			}
		}

		public override void Uncouple(bool Front, bool Rear)
		{
			lock (baseTrain.updateLock)
			{
				if (!Front && !Rear)
					return;

				// Create new train
				TrainBase newTrain = new TrainBase(TrainState.Available, TrainType.StaticCars);
				UncouplingBehaviour uncouplingBehaviour = UncouplingBehaviour.Emergency;
				newTrain.Handles.Power = new PowerHandle(0, newTrain);
				newTrain.Handles.Brake = new BrakeHandle(0, newTrain.Handles.EmergencyBrake, newTrain);
				newTrain.Handles.HoldBrake = new HoldBrakeHandle(newTrain);
				if (Front)
				{
					int totalPreceedingCars = trainCarIndex;
					newTrain.Cars = new CarBase[trainCarIndex];
					for (int i = 0; i < totalPreceedingCars; i++)
					{
						newTrain.Cars[i] = baseTrain.Cars[i];
						newTrain.Cars[i].baseTrain = newTrain;
					}

					for (int i = totalPreceedingCars; i < baseTrain.Cars.Length; i++)
					{
						baseTrain.Cars[i - totalPreceedingCars] = baseTrain.Cars[i];
						baseTrain.Cars[i].Index = i - totalPreceedingCars;
					}

					Array.Resize(ref baseTrain.Cars, baseTrain.Cars.Length - totalPreceedingCars);
					baseTrain.Cars[baseTrain.Cars.Length - 1].Coupler.UncoupleSound.Play(baseTrain.Cars[baseTrain.Cars.Length - 1], false);
					uncouplingBehaviour = baseTrain.Cars[baseTrain.Cars.Length - 1].Coupler.UncouplingBehaviour;
					TrainManagerBase.currentHost.AddTrain(baseTrain, newTrain, false);

					if (baseTrain.DriverCar - totalPreceedingCars >= 0)
					{
						baseTrain.DriverCar -= totalPreceedingCars;
					}
				}

				if (Rear)
				{
					int totalFollowingCars = baseTrain.Cars.Length - (Index + 1);
					if (totalFollowingCars > 0)
					{
						newTrain.Cars = new CarBase[totalFollowingCars];
						// Move following cars to new train
						for (int i = 0; i < totalFollowingCars; i++)
						{
							newTrain.Cars[i] = baseTrain.Cars[Index + i + 1];
							newTrain.Cars[i].baseTrain = newTrain;
							newTrain.Cars[i].Index = i;
						}

						Array.Resize(ref baseTrain.Cars, baseTrain.Cars.Length - totalFollowingCars);
						baseTrain.Cars[baseTrain.Cars.Length - 1].Coupler.ConnectedCar = baseTrain.Cars[baseTrain.Cars.Length - 1];
					}
					else
					{
						return;
					}

					Coupler.UncoupleSound.Play(this, false);
					uncouplingBehaviour = Coupler.UncouplingBehaviour;
					TrainManagerBase.currentHost.AddTrain(baseTrain, newTrain, true);
				}

				for (int i = 0; i < newTrain.Cars.Length; i++)
				{
					/*
					 * Make visible if not part of player train
					 * Otherwise uncoupling from cab then changing to exterior, they will still be hidden
					 *
					 * Need to do this after everything has been done in case objects refer to other bits
					 */
					newTrain.Cars[i].ChangeCarSection(CarSectionType.Exterior);
				}

				if (baseTrain.DriverCar >= baseTrain.Cars.Length)
				{
					/*
					 * The driver car is no longer in the train
					 *
					 * Look for a car with an interior view to substitute
					 * If not found, this will stop at Car 0
					 */

					for (int i = baseTrain.Cars.Length; i > 0; i--)
					{
						baseTrain.DriverCar = i - 1;
						if (!baseTrain.Cars[i - 1].HasInteriorView)
						{
							/*
							 * Set the eye position to something vaguely sensible, rather than leaving it on the rails
							 * Whilst there will be no cab, at least it's a bit more usable like this
							 */
							baseTrain.Cars[i - 1].InteriorCamera = new CameraAlignment
							{
								Position = new Vector3(0, 2, 0.5 * Length)
							};
						}
						else
						{
							break;
						}
					}
				}

				if (Front)
				{
					// Uncoupling the front will always make the car our first
					baseTrain.CameraCar = 0;
				}
				else
				{
					if (baseTrain.CameraCar >= baseTrain.Cars.Length)
					{
						baseTrain.CameraCar = baseTrain.DriverCar;
					}
				}

				switch (uncouplingBehaviour)
				{
					case UncouplingBehaviour.Emergency:
						baseTrain.Handles.EmergencyBrake.Apply();
						newTrain.Handles.EmergencyBrake.Apply();
						break;
					case UncouplingBehaviour.EmergencyUncoupledConsist:
						newTrain.Handles.EmergencyBrake.Apply();
						break;
					case UncouplingBehaviour.EmergencyPlayer:
						baseTrain.Handles.EmergencyBrake.Apply();
						break;
					case UncouplingBehaviour.Released:
						baseTrain.Handles.Brake.ApplyState(0, false);
						baseTrain.Handles.EmergencyBrake.Release();
						newTrain.Handles.Brake.ApplyState(0, false);
						newTrain.Handles.EmergencyBrake.Release();
						break;
					case UncouplingBehaviour.ReleasedUncoupledConsist:
						newTrain.Handles.Brake.ApplyState(0, false);
						newTrain.Handles.EmergencyBrake.Release();
						break;
				}

				baseTrain.Cars[baseTrain.DriverCar].Sounds.UncoupleCab?.Play(1.0, 1.0, baseTrain.Cars[baseTrain.DriverCar], false);
			}
		}

		/// <summary>Returns the combination of door states what encountered at the specified car in a train.</summary>
		/// <param name="Left">Whether to include left doors.</param>
		/// <param name="Right">Whether to include right doors.</param>
		/// <returns>A bit mask combining encountered door states.</returns>
		public TrainDoorState GetDoorsState(bool Left, bool Right)
		{
			bool opened = false, closed = false, mixed = false;
			for (int i = 0; i < Doors.Length; i++)
			{
				if (Left && Doors[i].Direction == -1 || Right && Doors[i].Direction == 1)
				{
					switch (Doors[i].State)
					{
						case 0.0:
							closed = true;
							break;
						case 1.0:
							opened = true;
							break;
						default:
							mixed = true;
							break;
					}
				}
			}

			TrainDoorState Result = TrainDoorState.None;
			if (opened) Result |= TrainDoorState.Opened;
			if (closed) Result |= TrainDoorState.Closed;
			if (mixed) Result |= TrainDoorState.Mixed;
			if (opened & !closed & !mixed) Result |= TrainDoorState.AllOpened;
			if (!opened & closed & !mixed) Result |= TrainDoorState.AllClosed;
			if (!opened & !closed & mixed) Result |= TrainDoorState.AllMixed;
			return Result;
		}

		/// <summary>Changes the currently visible car section</summary>
		/// <param name="newCarSection">The type of new car section to display</param>
		/// <param name="trainVisible">Whether the train is visible</param>
		/// <param name="forceChange">Whether to force a show / rehide</param>
		public void ChangeCarSection(CarSectionType newCarSection, bool trainVisible = false, bool forceChange = false)
		{
			if(CurrentCarSection == newCarSection && !forceChange)
			{
				return;
			}
			if (trainVisible)
			{
				if (CurrentCarSection != CarSectionType.NotVisible && CarSections[CurrentCarSection].VisibleFromInterior)
				{
					return;
				}
			}

			if (CarSections.TryGetValue(CurrentCarSection, out CarSection currentCarSection))
			{
				for (int j = 0; j < currentCarSection.Groups.Length; j++)
				{
					for (int k = 0; k < currentCarSection.Groups[j].Elements.Length; k++)
					{
						TrainManagerBase.currentHost.HideObject(currentCarSection.Groups[j].Elements[k].internalObject);
					}

					if (currentCarSection.Groups[j].Keyframes != null)
					{
						for (int k = 0; k < currentCarSection.Groups[j].Keyframes.Objects.Length; k++)
						{
							TrainManagerBase.currentHost.HideObject(currentCarSection.Groups[j].Keyframes.Objects[k]);
						}
					}
				}
			}

			// HACK: Bogies are only visible in exterior views, hidden in all others, so do it once here to avoid duplication
			FrontBogie.ChangeSection(-1);
			RearBogie.ChangeSection(-1);
			Coupler?.ChangeSection(-1);
			switch (newCarSection)
			{
				case CarSectionType.NotVisible:
					this.CurrentCarSection = CarSectionType.NotVisible;
					break;
				case CarSectionType.Interior:
					if (CarSections.TryGetValue(CarSectionType.Interior, out CarSection interiorCarSection))
					{
						CurrentCarSection = CarSectionType.Interior;
						interiorCarSection.Initialize(false);
						interiorCarSection.Show();
						TrainManagerBase.Renderer.Camera.CurrentRestriction = CameraRestrictionMode;
					}
					break;
				case CarSectionType.Exterior:
					if (CarSections.TryGetValue(CarSectionType.Exterior, out CarSection exteriorCarSection))
					{
						CurrentCarSection = CarSectionType.Exterior;
						exteriorCarSection.Initialize(false);
						exteriorCarSection.Show();
					}
					else
					{
						CurrentCarSection = CarSectionType.NotVisible;
					}
					FrontBogie.ChangeSection(0);
					RearBogie.ChangeSection(0);
					Coupler?.ChangeSection(0);
					break;
				case CarSectionType.HeadOutLeft:
					if (CarSections.TryGetValue(CarSectionType.HeadOutLeft, out CarSection headOutLeftCarSection))
					{
						CurrentCarSection = CarSectionType.HeadOutLeft;
						headOutLeftCarSection.Initialize(false);
						headOutLeftCarSection.Show();
					}
					break;
				case CarSectionType.HeadOutRight:
					if (CarSections.TryGetValue(CarSectionType.HeadOutRight, out CarSection headOutRightCarSection))
					{
						CurrentCarSection = CarSectionType.HeadOutRight;
						headOutRightCarSection.Initialize(false);
						headOutRightCarSection.Show();
					}
					break;
			}

			//When changing car section, do not apply damping
			//This stops objects from spinning if the last position before they were hidden is different
			UpdateObjects(0.0, true, false);
		}

		/// <summary>OpenBVE VR: also show and move every car's body (exterior section, which holds its passenger
		/// interior) while the cab view is on, so the cab and the cars are one space. Set by the VR renderer each frame.</summary>
		public static bool VrTrainVisible;
		/// <summary>OpenBVE VR: your head is out of the train (a cab window): its trucks and couplers show as well. OpenBVE
		/// leaves them out of the cab view, and seen from outside the cars hung in the air (DESIGN §17.44).</summary>
		public static bool VrHeadOut;
		private bool vrTrucksShown;
		/// <summary>OpenBVE VR: with VrTrainVisible, only the cars within VrCarReach of this one show (and are moved); -1 all.</summary>
		public static int VrNearCar = -1;
		public static int VrCarReach = int.MaxValue;
		/// <summary>OpenBVE VR: of the cars shown, those further than this from VrNearCar show only their body: the small
		/// parts inside it (strip maps, signs, lights: a couple of thousand on an R142 car, each updated every frame) are left
		/// out. From inside you can't see them in a car that far away; it's the train update's biggest cost.</summary>
		public static int VrDetailReach = int.MaxValue;
		/// <summary>OpenBVE VR: one more car with its small parts (the next one, when you're near that end of yours), or -1.</summary>
		public static int VrDetailExtra = -1;

		/// <summary>OpenBVE VR: each car's own doors drive its door animations (leftdoors, rightdoors and their Target
		/// forms mean this car's doors, not the train's), so half the train can be open and the rest shut, and it shows.
		/// The car whose body is being updated, or -1.</summary>
		public static bool VrOwnDoors;
		public static int VrDoorsCar = -1;
		/// <summary>OpenBVE VR: partial close (one leaf of each doorway shut). While a leaf of side VrLeafSide is updated,
		/// that side's doors read VrLeafValue and its target VrLeafOpen; -1 when none.</summary>
		public static int VrLeafSide = -1;
		public static double VrLeafValue;
		public static bool VrLeafOpen;
		/// <summary>The partial-close leaves of this car, per side (0 left, 1 right), found once (VrDoorPanel); and their own
		/// state per side (negative: they follow the doors) and whether they are opening.</summary>
		public HashSet<AnimatedObject>[] VrLeaves;
		public readonly double[] VrLeaf = { -1.0, -1.0 };
		public readonly bool[] VrLeafOpening = new bool[2];

		private bool vrExteriorShown;
		/// <summary>OpenBVE VR: parts switched off in this car check their state every 8th frame (a car you're not in).</summary>
		private bool vrThrottle;
		private int vrFrame;

		/// <summary>OpenBVE VR: is this a part inside the car body, left out of a car that far from you? Small parts (strip
		/// maps, signs, lights: VrDetail 1) are left out of all but the car you're in (and the next one, near its end);
		/// the furniture (seats, poles, partitions: VrDetail 3) of all but it and its neighbours (detail 0): from outside,
		/// you see into a far car only at a slant through its windows; its floor, ceiling and walls stay (DESIGN §17.21).
		/// Hides it the first time. Never a part that moves (doors) or one on the outside: the door lights on the car's sides,
		/// its numbers, what's on the roof or underneath stay.</summary>
		private bool LeaveOut(AnimatedObject e, int detail)
		{
			if (e.VrDetail == 0)
			{
				e.VrDetail = 2;
				ObjectState st = null;
				if (e.States != null)
				{
					foreach (ObjectState o in e.States)
					{
						if (o?.Prototype?.Mesh?.Vertices != null && o.Prototype.Mesh.Vertices.Length > 0)
						{
							st = o;
							break;
						}
					}
				}
				if (st != null && e.TranslateXFunction == null && e.TranslateYFunction == null && e.TranslateZFunction == null && e.TrackFollowerFunction == null)
				{
					Vector3 min = new Vector3(double.MaxValue, double.MaxValue, double.MaxValue), max = new Vector3(double.MinValue, double.MinValue, double.MinValue);
					foreach (VertexTemplate v in st.Prototype.Mesh.Vertices)
					{
						Vector3 q = v.Coordinates;
						min = new Vector3(Math.Min(min.X, q.X), Math.Min(min.Y, q.Y), Math.Min(min.Z, q.Z));
						max = new Vector3(Math.Max(max.X, q.X), Math.Max(max.Y, q.Y), Math.Max(max.Z, q.Z));
					}
					Vector3 offset = new Vector3(st.Translation.Row3.X, st.Translation.Row3.Y, -st.Translation.Row3.Z);
					min += offset;
					max += offset;
					// its surface: a strip map's hundreds of lit dots spread over the car add up to little; seats, walls,
					// the ceiling (what you'd see through the windows) to a lot
					// Its surface, and whether any of it faces out of the car's side: a door light or a number on the side
					// faces out; a strip map or a sign on the inside wall faces in.
					double area = 0.0, half = 0.5 * (Width > 0.5 ? Width : 2.6), top = Height > 1.0 ? Height : 3.6;
					bool facesOut = false;
					VertexTemplate[] vs = st.Prototype.Mesh.Vertices;
					foreach (MeshFace f in st.Prototype.Mesh.Faces)
					{
						if (f.Vertices == null || f.Vertices.Length < 3) continue;
						Vector3 a = vs[f.Vertices[0].Index].Coordinates;
						for (int t = 1; t + 1 < f.Vertices.Length; t++)
						{
							Vector3 u = vs[f.Vertices[t].Index].Coordinates - a, w = vs[f.Vertices[t + 1].Index].Coordinates - a;
							area += 0.5 * Vector3.Cross(u, w).Norm();
						}
						double fx = a.X + offset.X, nx = f.Vertices[0].Normal.X;
						if (Math.Abs(fx) > half - 0.2 && nx * Math.Sign(fx) > 0.5) facesOut = true;
					}
					bool inside = min.X > -(half + 0.06) && max.X < half + 0.06 && min.Y > 0.9 && max.Y < top - 0.05;
					// the end doors (a tall part at either end of the body): through a train's end-door windows you see
					// down several cars, and left out they'd show a hole (the owner's R142 run, 2026-12-18; DESIGN §17.29)
					double carHalf = 0.5 * (Length > 1.0 ? Length : 18.0);
					bool endDoor = max.Y - min.Y > 1.4 && (max.Z > carHalf - 1.0 || min.Z < -carHalf + 1.0);
					if (endDoor) inside = false;
					// signs and lights (they switch: a state function) whatever their size; other small parts
					if (inside && !facesOut && (e.StateFunction != null || area < 0.6))
					{
						e.VrDetail = 1;
					}
					else if (inside && !facesOut && max.X - min.X < 0.75 * 2.0 * half && max.Z - min.Z < 0.6 * (Length > 1.0 ? Length : 18.0))
					{
						// furniture: not the floor, the ceiling or a wall lining (they span the car)
						e.VrDetail = 3;
					}

				}

			}
			if (!(e.VrDetail == 1 && detail < 2 || e.VrDetail == 3 && detail < 1))
			{
				return false;
			}
			if (!e.VrDetailHidden)
			{
				e.VrDetailHidden = true;
				TrainManagerBase.currentHost.HideObject(e.internalObject);
			}
			return true;
		}

		/// <summary>OpenBVE VR: another train's car (DESIGN §17.44). Each took as long as your own train, also out of sight and
		/// kilometres away: an R142's ten cars have 18,561 parts, and two such trains took more than a headset's frame. One out of
		/// sight is worked out every 8th frame, in turn; one beyond 60 m without the parts inside it.</summary>
		private void UpdateOther(CarSection section, Vector3 p, Vector3 d, Vector3 s, byte dnb, double timeElapsed, bool forceUpdate, bool enableDamping, double distanceSquared)
		{
			vrFrame++;
			if (!forceUpdate && !CurrentlyVisible && vrOtherShown == false && ((vrFrame + Index) & 7) != 0)
			{
				vrSkipped += timeElapsed;
				return;
			}
			vrOtherShown = CurrentlyVisible;
			int detail = distanceSquared < 60.0 * 60.0 ? 2 : 0;
			vrThrottle = true;
			vrDetailChanged = detail != vrLastDetail;
			vrLastDetail = detail;
			UpdateSection(section, p, d, s, dnb, timeElapsed + vrSkipped, forceUpdate, enableDamping, detail);
			vrThrottle = false;
			vrSkipped = 0.0;
		}

		private double vrSkipped;
		private bool vrOtherShown = true;

		/// <summary>Moves and animates one section's objects (the always-shown group and the current additional group).</summary>
		private void UpdateSection(CarSection section, Vector3 p, Vector3 d, Vector3 s, byte dnb, double TimeElapsed, bool ForceUpdate, bool EnableDamping, int detail = 2)
		{
			if (section.Groups.Length > 0)
			{
				UpdateElements(section, 0, p, d, s, dnb, TimeElapsed, ForceUpdate, EnableDamping, detail);
			}

			int add = section.CurrentAdditionalGroup + 1;
			if (add < section.Groups.Length)
			{
				UpdateElements(section, add, p, d, s, dnb, TimeElapsed, ForceUpdate, EnableDamping, detail);

				if (section.Groups[add].TouchElements != null)
				{
					for (int i = 0; i < section.Groups[add].TouchElements.Length; i++)
					{
						UpdateCarSectionTouchElement(section, add, i, p, d, s, false, TimeElapsed, ForceUpdate, EnableDamping);
					}
				}
			}
			if (section.Groups[0].Keyframes != null)
			{
				section.Groups[0].Keyframes.Update(TrackPosition, p, d, Up, s, TimeElapsed);
			}
			if (section.CurrentAdditionalGroup + 1 < section.Groups.Length)
			{
				section.Groups[section.CurrentAdditionalGroup + 1].Keyframes?.Update(TrackPosition, p, d, Up, s, TimeElapsed);
			}
		}

		/// <summary>OpenBVE VR: the parts of a group kept at a detail level (indices), worked out when the car's detail last
		/// changed; a far car's thousands of left-out parts aren't looked at again every frame (DESIGN §17.21).</summary>
		private readonly Dictionary<(AnimatedObject[], int), int[]> vrKept = new Dictionary<(AnimatedObject[], int), int[]>();
		/// <summary>OpenBVE VR: this car's detail level changed this frame (left-out parts are hidden again).</summary>
		private bool vrDetailChanged = true;
		private int vrLastDetail = -1;

		/// <summary>OpenBVE VR: where a flat cab's picture belongs in the car: round the driver's eye point, turned as the desktop's
		/// camera is for it (DriverYaw, DriverPitch: so that the track's far end lies where the picture has its windshield).</summary>
		private void VrPlaceFlat(Vector3 position, Vector3 d, Vector3 s)
		{
			Vector3 u = Up;
			AnimatedObject.VrOverlayAt = position + s * Driver.X + u * Driver.Y + d * Driver.Z;
			if (baseTrain != null && baseTrain.CurrentDirection == TrackDirection.Reverse)
			{
				d = -d; // the driver faces the car's back
				s = -s;
			}
			d.Rotate(u, DriverYaw);
			s.Rotate(u, DriverYaw);
			d.Rotate(s, -DriverPitch);
			u.Rotate(s, -DriverPitch);
			AnimatedObject.VrOverlayDirection = d;
			AnimatedObject.VrOverlayUp = u;
			AnimatedObject.VrOverlaySide = s;
		}

		private void UpdateElements(CarSection section, int g, Vector3 p, Vector3 d, Vector3 s, byte dnb, double TimeElapsed, bool ForceUpdate, bool EnableDamping, int detail)
		{
			AnimatedObject[] elements = section.Groups[g].Elements;
			if (detail < 2)
			{
				if (vrDetailChanged || !vrKept.TryGetValue((elements, detail), out int[] keep))
				{
					List<int> kept = new List<int>();
					for (int i = 0; i < elements.Length; i++)
					{
						if (!LeaveOut(elements[i], detail)) kept.Add(i);
					}
					keep = kept.ToArray();
					vrKept[(elements, detail)] = keep;
				}
				for (int k = 0; k < keep.Length; k++)
				{
					UpdateElement(section, g, keep[k], p, d, s, dnb, TimeElapsed, ForceUpdate, EnableDamping);
				}
				return;
			}
			for (int i = 0; i < elements.Length; i++)
			{
				UpdateElement(section, g, i, p, d, s, dnb, TimeElapsed, ForceUpdate, EnableDamping);
			}
		}

		private void UpdateElement(CarSection section, int g, int i, Vector3 p, Vector3 d, Vector3 s, byte dnb, double TimeElapsed, bool ForceUpdate, bool EnableDamping)
		{
			UpdateCarSectionElement(section, g, i, p, d, s, CurrentlyVisible, TimeElapsed, ForceUpdate, EnableDamping);

			// brightness change
			if (section.Groups[g].Elements[i].internalObject != null)
			{
				section.Groups[g].Elements[i].internalObject.DaytimeNighttimeBlend = dnb;
			}
		}

		/// <summary>Updates the currently displayed objects for this car</summary>
		/// <param name="TimeElapsed">The time elapsed</param>
		/// <param name="ForceUpdate">Whether this is a forced update</param>
		/// <param name="EnableDamping">Whether damping is applied during this update (Skipped on transitions between camera views etc.)</param>
		public void UpdateObjects(double TimeElapsed, bool ForceUpdate, bool EnableDamping)
		{
			// calculate positions and directions for section element update

			Vector3 d = new Vector3(FrontAxle.Follower.WorldPosition - RearAxle.Follower.WorldPosition);
			Vector3 s;
			double t = d.NormSquared();
			if (t != 0.0)
			{
				t = 1.0 / Math.Sqrt(t);
				d *= t;
				s.X = d.Z * Up.Y - d.Y * Up.Z;
				s.Y = d.X * Up.Z - d.Z * Up.X;
				s.Z = d.Y * Up.X - d.X * Up.Y;
			}
			else
			{
				s = Vector3.Right;
			}

			Vector3 p = new Vector3(0.5 * (FrontAxle.Follower.WorldPosition + RearAxle.Follower.WorldPosition));
			p -= d * (0.5 * (FrontAxle.Position + RearAxle.Position));
			// determine visibility
			Vector3 cd = new Vector3(p - TrainManagerBase.Renderer.Camera.AbsolutePosition);
			double dist = cd.NormSquared();
			double bid = TrainManagerBase.Renderer.Camera.ViewingDistance + Length;
			CurrentlyVisible = dist < bid * bid;
			// Updates the brightness value
			byte dnb = (byte)Brightness.CurrentBrightness(TrainManagerBase.Renderer.Lighting.DynamicCabBrightness, 0.0);
			// update current section
			bool other = VrTrainVisible && (baseTrain == null || !baseTrain.IsPlayerTrain); // OpenBVE VR: another train, while the headset draws the cab
			if (CarSections.TryGetValue(CurrentCarSection, out CarSection currentCarSection))
			{
				if (other && CurrentCarSection == CarSectionType.Exterior)
				{
					UpdateOther(currentCarSection, p, d, s, dnb, TimeElapsed, ForceUpdate, EnableDamping, dist);
				}
				else
				{
					UpdateSection(currentCarSection, p, d, s, dnb, TimeElapsed, ForceUpdate, EnableDamping);
				}
			}
			// OpenBVE VR: the car body (with its passenger interior) also shows in the cab view, so the cab and the train
			// are one space to walk through (DESIGN §10.1, D17).
			// Only the player's: another train that isn't there yet, or has gone, must not show (DESIGN §17.44).
			if (VrTrainVisible && !other && (VrNearCar < 0 || Math.Abs(Index - VrNearCar) <= VrCarReach) && CurrentCarSection != CarSectionType.Exterior && CarSections.TryGetValue(CarSectionType.Exterior, out CarSection exterior))
			{
				VrDoorsCar = VrOwnDoors ? Index : -1;
				int far = VrNearCar < 0 ? 0 : Math.Abs(Index - VrNearCar);
				int detail = VrNearCar < 0 || far <= VrDetailReach || Index == VrDetailExtra ? 2 : far <= VrDetailReach + 1 ? 1 : 0;
				vrThrottle = detail < 2;
				vrFrame++;
				vrDetailChanged = detail != vrLastDetail;
				vrLastDetail = detail;
				UpdateSection(exterior, p, d, s, dnb, TimeElapsed, ForceUpdate, EnableDamping, detail);
				vrThrottle = false;
				VrDoorsCar = -1;
				vrExteriorShown = true;
			}
			else if (vrExteriorShown)
			{
				vrExteriorShown = false;
				vrLastDetail = -1;
				if (CurrentCarSection != CarSectionType.Exterior && CarSections.TryGetValue(CarSectionType.Exterior, out CarSection hide))
				{
					foreach (ElementsGroup g in hide.Groups)
					{
						if (g?.Elements == null) continue;
						foreach (AnimatedObject e in g.Elements) TrainManagerBase.currentHost.HideObject(e.internalObject);
						if (g.Keyframes != null)
						{
							foreach (ObjectState o in g.Keyframes.Objects) TrainManagerBase.currentHost.HideObject(o);
						}
					}
				}
			}
			if (CurrentCarSection == CarSectionType.Exterior) vrTrucksShown = false; // (an outside view shows them itself, and leaving it hides them)
			bool trucks = VrHeadOut && vrExteriorShown;
			if (CurrentCarSection != CarSectionType.Exterior && trucks != vrTrucksShown)
			{
				// OpenBVE VR: see VrHeadOut
				vrTrucksShown = trucks;
				FrontBogie.ChangeSection(trucks ? 0 : -1);
				RearBogie.ChangeSection(trucks ? 0 : -1);
				Coupler?.ChangeSection(trucks ? 0 : -1);
			}
			//Update camera restriction

			CameraRestriction.AbsoluteBottomLeft = new Vector3(CameraRestriction.BottomLeft);
			CameraRestriction.AbsoluteBottomLeft += Driver;
			CameraRestriction.AbsoluteBottomLeft.Rotate(new Transformation(d, Up, s));
			CameraRestriction.AbsoluteBottomLeft.Translate(p);

			CameraRestriction.AbsoluteTopRight = new Vector3(CameraRestriction.TopRight);
			CameraRestriction.AbsoluteTopRight += Driver;
			CameraRestriction.AbsoluteTopRight.Rotate(new Transformation(d, Up, s));
			CameraRestriction.AbsoluteTopRight.Translate(p);
			
		}

		/// <summary>Updates the given car section element</summary>
		/// <param name="CarSection">The car section</param>
		/// <param name="GroupIndex">The group within the car section</param>
		/// <param name="ElementIndex">The element within the group</param>
		/// <param name="Position"></param>
		/// <param name="Direction"></param>
		/// <param name="Side"></param>
		/// <param name="Show"></param>
		/// <param name="TimeElapsed"></param>
		/// <param name="ForceUpdate"></param>
		/// <param name="EnableDamping"></param>
		private void UpdateCarSectionElement(CarSection CarSection, int GroupIndex, int ElementIndex, Vector3 Position, Vector3 Direction, Vector3 Side, bool Show, double TimeElapsed, bool ForceUpdate, bool EnableDamping)
		{
			Vector3 p;
			if (CarSection.Type == ObjectType.Overlay & (TrainManagerBase.Renderer.Camera.CurrentRestriction != CameraRestrictionMode.NotAvailable && TrainManagerBase.Renderer.Camera.CurrentRestriction != CameraRestrictionMode.Restricted3D))
			{
				p = new Vector3(Driver.X, Driver.Y, Driver.Z);
				if (AnimatedObject.VrFixedOverlay) VrPlaceFlat(Position, Direction, Side);
			}
			else
			{
				p = Position;
			}

			double timeDelta;
			bool updatefunctions;
			if (CarSection.Groups[GroupIndex].Elements[ElementIndex].RefreshRate != 0.0)
			{
				if (CarSection.Groups[GroupIndex].Elements[ElementIndex].SecondsSinceLastUpdate >= CarSection.Groups[GroupIndex].Elements[ElementIndex].RefreshRate)
				{
					timeDelta = CarSection.Groups[GroupIndex].Elements[ElementIndex].SecondsSinceLastUpdate;
					CarSection.Groups[GroupIndex].Elements[ElementIndex].SecondsSinceLastUpdate = TimeElapsed;
					updatefunctions = true;
				}
				else
				{
					timeDelta = TimeElapsed;
					CarSection.Groups[GroupIndex].Elements[ElementIndex].SecondsSinceLastUpdate += TimeElapsed;
					updatefunctions = false;
				}
			}
			else
			{
				timeDelta = CarSection.Groups[GroupIndex].Elements[ElementIndex].SecondsSinceLastUpdate;
				CarSection.Groups[GroupIndex].Elements[ElementIndex].SecondsSinceLastUpdate = TimeElapsed;
				updatefunctions = true;
			}

			if (ForceUpdate)
			{
				updatefunctions = true;
			}
			else if (updatefunctions && vrThrottle && CarSection.Groups[GroupIndex].Elements[ElementIndex].CurrentState == -1 && ((vrFrame + ElementIndex) & 7) != 0)
			{
				// OpenBVE VR (DESIGN §17.21): a part switched off (a sign or light in a state not shown) in a car you're not
				// in checks whether to come on every 8th frame, in turn (a sixth of a second at most); most of a train's parts are such
				CarSection.Groups[GroupIndex].Elements[ElementIndex].SecondsSinceLastUpdate += timeDelta;
				updatefunctions = false;
			}

			if (VrLeaves != null && VrDoorsCar == Index)
			{
				AnimatedObject element = CarSection.Groups[GroupIndex].Elements[ElementIndex];
				for (int side = 0; side < 2; side++)
				{
					if (VrLeaf[side] >= 0.0 && VrLeaves[side] != null && VrLeaves[side].Contains(element))
					{
						VrLeafSide = side;
						VrLeafValue = VrLeaf[side];
						VrLeafOpen = VrLeafOpening[side];
					}
				}
			}
			CarSection.Groups[GroupIndex].Elements[ElementIndex].Update(baseTrain, Index, FrontAxle.Follower.TrackPosition - FrontAxle.Position, p, Direction, Up, Side, updatefunctions, Show, timeDelta, EnableDamping, false, CarSection.Type == ObjectType.Overlay ? TrainManagerBase.Renderer.Camera : null);
			VrLeafSide = -1;
			if (CarSection.Groups[GroupIndex].Elements[ElementIndex].UpdateVAO)
			{
				VAOExtensions.CreateOrUpdateVAO(CarSection.Groups[GroupIndex].Elements[ElementIndex].internalObject.Prototype.Mesh, true, TrainManagerBase.Renderer.DefaultShader.VertexLayout, TrainManagerBase.Renderer);
			}

		}

		private void UpdateCarSectionTouchElement(CarSection CarSection, int GroupIndex, int ElementIndex, Vector3 Position, Vector3 Direction, Vector3 Side, bool Show, double TimeElapsed, bool ForceUpdate, bool EnableDamping)
		{
			Vector3 p;
			if (CarSection.Type == ObjectType.Overlay & (TrainManagerBase.Renderer.Camera.CurrentRestriction != CameraRestrictionMode.NotAvailable && TrainManagerBase.Renderer.Camera.CurrentRestriction != CameraRestrictionMode.Restricted3D))
			{
				p = new Vector3(Driver.X, Driver.Y, Driver.Z);
				if (AnimatedObject.VrFixedOverlay) VrPlaceFlat(Position, Direction, Side);
			}
			else
			{
				p = Position;
			}

			double timeDelta;
			bool updatefunctions;
			if (CarSection.Groups[GroupIndex].TouchElements[ElementIndex].Element.RefreshRate != 0.0)
			{
				if (CarSection.Groups[GroupIndex].TouchElements[ElementIndex].Element.SecondsSinceLastUpdate >= CarSection.Groups[GroupIndex].TouchElements[ElementIndex].Element.RefreshRate)
				{
					timeDelta = CarSection.Groups[GroupIndex].TouchElements[ElementIndex].Element.SecondsSinceLastUpdate;
					CarSection.Groups[GroupIndex].TouchElements[ElementIndex].Element.SecondsSinceLastUpdate = TimeElapsed;
					updatefunctions = true;
				}
				else
				{
					timeDelta = TimeElapsed;
					CarSection.Groups[GroupIndex].TouchElements[ElementIndex].Element.SecondsSinceLastUpdate += TimeElapsed;
					updatefunctions = false;
				}
			}
			else
			{
				timeDelta = CarSection.Groups[GroupIndex].TouchElements[ElementIndex].Element.SecondsSinceLastUpdate;
				CarSection.Groups[GroupIndex].TouchElements[ElementIndex].Element.SecondsSinceLastUpdate = TimeElapsed;
				updatefunctions = true;
			}

			if (ForceUpdate)
			{
				updatefunctions = true;
			}

			CarSection.Groups[GroupIndex].TouchElements[ElementIndex].Element.Update(baseTrain, Index, FrontAxle.Follower.TrackPosition - FrontAxle.Position, p, Direction, Up, Side, updatefunctions, Show, timeDelta, EnableDamping, true, CarSection.Type == ObjectType.Overlay ? TrainManagerBase.Renderer.Camera : null);
			if (CarSection.Groups[GroupIndex].TouchElements[ElementIndex].Element.UpdateVAO)
			{
				VAOExtensions.CreateOrUpdateVAO(CarSection.Groups[GroupIndex].TouchElements[ElementIndex].Element.internalObject.Prototype.Mesh, true, TrainManagerBase.Renderer.DefaultShader.VertexLayout, TrainManagerBase.Renderer);
			}
		}

		public void UpdateTopplingCantAndSpring(double TimeElapsed)
		{
			// get direction, up and side vectors
			Vector3 d = FrontAxle.Follower.WorldPosition == RearAxle.Follower.WorldPosition ? FrontAxle.Follower.WorldPosition : new Vector3(FrontAxle.Follower.WorldPosition - RearAxle.Follower.WorldPosition);
			double t = d.Magnitude();
			d *= t;
			t = 1.0 / Math.Sqrt(d.X * d.X + d.Z * d.Z);
			double ex = d.X * t;
			double ez = d.Z * t;
			Vector3 s = new Vector3(ez, 0.0, -ex);
			Up = Vector3.Cross(d, s);
			double r = 0.0, rs = 0.0;
			if (FrontAxle.Follower.CurveRadius != 0.0 & RearAxle.Follower.CurveRadius != 0.0)
			{
				r = Math.Sqrt(Math.Abs(FrontAxle.Follower.CurveRadius * RearAxle.Follower.CurveRadius));
				rs = Math.Sign(FrontAxle.Follower.CurveRadius + RearAxle.Follower.CurveRadius);
			}
			else if (FrontAxle.Follower.CurveRadius != 0.0)
			{
				r = Math.Abs(FrontAxle.Follower.CurveRadius);
				rs = Math.Sign(FrontAxle.Follower.CurveRadius);
			}
			else if (RearAxle.Follower.CurveRadius != 0.0)
			{
				r = Math.Abs(RearAxle.Follower.CurveRadius);
				rs = Math.Sign(RearAxle.Follower.CurveRadius);
			}

			// roll due to shaking
			double a0 = Specs.RollDueToShakingAngle;
			double a1 = 0.0;
			if (Specs.RollShakeDirection != 0.0)
			{
				const double c0 = 0.03;
				const double c1 = 0.15;
				a1 = c1 * Math.Atan(c0 * Specs.RollShakeDirection);
				double dr = 0.5 + Specs.RollShakeDirection * Specs.RollShakeDirection;
				if (Specs.RollShakeDirection < 0.0)
				{
					Specs.RollShakeDirection += dr * TimeElapsed;
					if (Specs.RollShakeDirection > 0.0) Specs.RollShakeDirection = 0.0;
				}
				else
				{
					Specs.RollShakeDirection -= dr * TimeElapsed;
					if (Specs.RollShakeDirection < 0.0) Specs.RollShakeDirection = 0.0;
				}
			}

			double springAcceleration = Derailed ? 15.0 : 1.5 * Math.Abs(a1 - a0);
			double springDeceleration = 0.25 * springAcceleration;

			Specs.RollDueToShakingAngularSpeed += Math.Sign(a1 - a0) * springAcceleration * TimeElapsed;
			double x = Math.Sign(Specs.RollDueToShakingAngularSpeed) * springDeceleration * TimeElapsed;
			if (Math.Abs(x) < Math.Abs(Specs.RollDueToShakingAngularSpeed))
			{
				Specs.RollDueToShakingAngularSpeed -= x;
			}
			else
			{
				Specs.RollDueToShakingAngularSpeed = 0.0;
			}

			a0 += Specs.RollDueToShakingAngularSpeed * TimeElapsed;
			Specs.RollDueToShakingAngle = a0;
			// roll due to cant (incorporates shaking)
			double cantAngle = Math.Atan(Math.Tan(0.5 * (Math.Atan(FrontAxle.Follower.CurveCant) + Math.Atan(RearAxle.Follower.CurveCant))) / TrainManagerBase.currentHost.Tracks[FrontAxle.Follower.TrackIndex].RailGauge);
			Specs.RollDueToCantAngle = cantAngle + Specs.RollDueToShakingAngle;
			// pitch due to acceleration
			for (int i = 0; i < 3; i++)
			{
				double a, v, j;
				switch (i)
				{
					case 0:
						a = Specs.Acceleration;
						v = Specs.PitchDueToAccelerationFastValue;
						j = 1.8;
						break;
					case 1:
						a = Specs.PitchDueToAccelerationFastValue;
						v = Specs.PitchDueToAccelerationMediumValue;
						j = 1.2;
						break;
					default:
						a = Specs.PitchDueToAccelerationFastValue;
						v = Specs.PitchDueToAccelerationSlowValue;
						j = 1.0;
						break;
				}

				double da = a - v;
				if (da < 0.0)
				{
					v -= j * TimeElapsed;
					if (v < a) v = a;
				}
				else
				{
					v += j * TimeElapsed;
					if (v > a) v = a;
				}

				switch (i)
				{
					case 0:
						Specs.PitchDueToAccelerationFastValue = v;
						break;
					case 1:
						Specs.PitchDueToAccelerationMediumValue = v;
						break;
					default:
						Specs.PitchDueToAccelerationSlowValue = v;
						break;
				}
			}

			Specs.PitchDueToAccelerationTargetAngle = 0.03 * Math.Atan(Specs.PitchDueToAccelerationSlowValue - Specs.PitchDueToAccelerationFastValue);
			double aa = 3.0 * Math.Sign(Specs.PitchDueToAccelerationTargetAngle - Specs.PitchDueToAccelerationAngle);
			Specs.PitchDueToAccelerationAngularSpeed += aa * TimeElapsed;
			double ds = Math.Abs(Specs.PitchDueToAccelerationTargetAngle - Specs.PitchDueToAccelerationAngle);
			if (Math.Abs(Specs.PitchDueToAccelerationAngularSpeed) > ds)
			{
				Specs.PitchDueToAccelerationAngularSpeed = ds * Math.Sign(Specs.PitchDueToAccelerationAngularSpeed);
			}

			Specs.PitchDueToAccelerationAngle += Specs.PitchDueToAccelerationAngularSpeed * TimeElapsed;
			// derailment
			if (TrainManagerBase.Derailments & !Derailed)
			{
				double a = Specs.RollDueToTopplingAngle + Specs.RollDueToCantAngle;
				double sa = Math.Sign(a);
				if (a * sa > Specs.CriticalTopplingAngle)
				{
					baseTrain.Derail(Index, TimeElapsed);
				}
			}

			// toppling roll
			if (TrainManagerBase.Toppling | Derailed)
			{
				double ab = Specs.RollDueToTopplingAngle + Specs.RollDueToCantAngle;
				double h = Specs.CenterOfGravityHeight;
				double sr = Math.Abs(CurrentSpeed);
				double rmax = 2.0 * h * sr * sr / (TrainManagerBase.CurrentRoute.Atmosphere.AccelerationDueToGravity * TrainManagerBase.currentHost.Tracks[FrontAxle.Follower.TrackIndex].RailGauge);
				double ta;
				Topples = false;
				if (Derailed)
				{
					double sab = Math.Sign(ab);
					ta = 0.5 * Math.PI * (sab == 0.0 ? TrainManagerBase.currentHost.Random.NextDouble() < 0.5 ? -1.0 : 1.0 : sab);
				}
				else
				{
					if (r != 0.0)
					{
						if (r < rmax)
						{
							double s0 = Math.Sqrt(r * TrainManagerBase.CurrentRoute.Atmosphere.AccelerationDueToGravity * TrainManagerBase.currentHost.Tracks[FrontAxle.Follower.TrackIndex].RailGauge / (2.0 * h));
							const double fac = 0.25; // arbitrary coefficient
							ta = -fac * (sr - s0) * rs;
							Topples = true;
							//FIXME: DEBUG MESSAGE
							//baseTrain.Topple(Index, TimeElapsed);
						}
						else
						{
							ta = 0.0;
						}
					}
					else
					{
						ta = 0.0;
					}
				}

				double td = 1.0;
				if (Derailed)
				{
					td = Math.Abs(ab);
					if (td < 0.1) td = 0.1;
				}

				if (Specs.RollDueToTopplingAngle > ta)
				{
					double da = Specs.RollDueToTopplingAngle - ta;
					if (td > da) td = da;
					Specs.RollDueToTopplingAngle -= td * TimeElapsed;
				}
				else if (Specs.RollDueToTopplingAngle < ta)
				{
					double da = ta - Specs.RollDueToTopplingAngle;
					if (td > da) td = da;
					Specs.RollDueToTopplingAngle += td * TimeElapsed;
				}
			}
			else
			{
				Specs.RollDueToTopplingAngle = 0.0;
			}

			// apply position due to cant/toppling
			double ca = Specs.RollDueToTopplingAngle + Specs.RollDueToCantAngle;
			double cx = Math.Sign(ca) * 0.5 * TrainManagerBase.currentHost.Tracks[FrontAxle.Follower.TrackIndex].RailGauge * (1.0 - Math.Cos(ca));
			double cy = Math.Abs(0.5 * TrainManagerBase.currentHost.Tracks[FrontAxle.Follower.TrackIndex].RailGauge * Math.Sin(ca));
			Vector3 cc = new Vector3(s.X * cx + Up.X * cy, s.Y * cx + Up.Y * cy, s.Z * cx + Up.Z * cy);
			FrontAxle.Follower.WorldPosition += cc;
			RearAxle.Follower.WorldPosition += cc;
			// apply rolling
			s.Rotate(d, -Specs.RollDueToTopplingAngle - Specs.RollDueToCantAngle);
			Up.Rotate(d, -Specs.RollDueToTopplingAngle - Specs.RollDueToCantAngle);
			// apply pitching
			if (CurrentCarSection >= 0 && CarSections[CurrentCarSection].Type == ObjectType.Overlay)
			{
				d.Rotate(s, Specs.PitchDueToAccelerationAngle);
				Up.Rotate(s, Specs.PitchDueToAccelerationAngle);
				Vector3 pc = new Vector3(0.5 * (FrontAxle.Follower.WorldPosition + RearAxle.Follower.WorldPosition));
				FrontAxle.Follower.WorldPosition -= pc;
				RearAxle.Follower.WorldPosition -= pc;
				FrontAxle.Follower.WorldPosition.Rotate(s, Specs.PitchDueToAccelerationAngle);
				RearAxle.Follower.WorldPosition.Rotate(s, Specs.PitchDueToAccelerationAngle);
				FrontAxle.Follower.WorldPosition += pc;
				RearAxle.Follower.WorldPosition += pc;
			}

			Suspension.Update(TimeElapsed);
			Flange.Update(TimeElapsed);
		}

		/// <summary>Updates the position of the camera relative to this car</summary>
		public void UpdateCamera(CarBase previousCar = null, double mu = 1.0)
		{
			var a2 = GetAnchor();
			var trackFollower = TrainManagerBase.Renderer.CameraTrackFollower;
			if (previousCar != null && mu < 1.0)
			{
				var a1 = previousCar.GetAnchor();
				trackFollower.WorldPosition = Vector3.CosineInterpolate(a1.worldPosition, a2.worldPosition, mu);
				trackFollower.WorldDirection = Vector3.CosineInterpolate(a1.worldDirection, a2.worldDirection, mu);
				trackFollower.WorldUp = Vector3.CosineInterpolate(a1.worldUp, a2.worldUp, mu);
				trackFollower.WorldSide = Vector3.CosineInterpolate(a1.worldSide, a2.worldSide, mu);
				double mu2 = (1.0 - Math.Cos(mu * Math.PI)) / 2.0;
				trackFollower.UpdateAbsolute(a1.trackPosition + (a2.trackPosition - a1.trackPosition) * mu2, false, false);
			}
			else
			{
				trackFollower.WorldPosition = a2.worldPosition; 
				trackFollower.WorldDirection = a2.worldDirection; 
				trackFollower.WorldUp = a2.worldUp; 
				trackFollower.WorldSide = a2.worldSide;
				trackFollower.UpdateAbsolute(a2.trackPosition, false, false);
			}
		}

		public (Vector3 worldPosition, Vector3 worldDirection, Vector3 worldUp, Vector3 worldSide, double trackPosition) GetAnchor()
		{
			Vector3 worldDirection = FrontAxle.Follower.WorldPosition - RearAxle.Follower.WorldPosition;
			worldDirection.Normalize();
			Vector3 worldSide = Vector3.Cross(Up, worldDirection);
			Vector3 worldPosition = 0.5 * (FrontAxle.Follower.WorldPosition + RearAxle.Follower.WorldPosition);
			Vector3 driverPosition = HasInteriorView ? Driver : baseTrain.Cars[baseTrain.DriverCar].Driver;
			worldPosition += worldSide * driverPosition.X + Up * driverPosition.Y + worldDirection * driverPosition.Z;
			double interpolationRatio = (Driver.Z - RearAxle.Position) / (FrontAxle.Position - RearAxle.Position);
			if (double.IsNaN(interpolationRatio))
			{
				// car with both axles at zero and a driver position of zero creates NaN (guarded against in original BVE parser)
				interpolationRatio = 0;
			}
			double trackPosition = (1.0 - interpolationRatio) * RearAxle.Follower.TrackPosition + interpolationRatio * FrontAxle.Follower.TrackPosition;
			return (worldPosition, worldDirection, new Vector3(Up), worldSide, trackPosition);
		}

		/// <summary>Returns a usable jerk value, falling back to the default if unset or invalid</summary>
		/// <remarks>A jerk of zero would prevent the acceleration from ever changing</remarks>
		private static double GetJerkValue(double jerk)
		{
			return jerk > 0.0 ? jerk : 10.0;
		}

		public void UpdateSpeed(double TimeElapsed, double DecelerationDueToMotor, double DecelerationDueToBrake, out double Speed)
		{

			double PowerRollingCouplerAcceleration;
			// rolling on an incline
			{
				double a = FrontAxle.Follower.WorldDirection.Y;
				double b = RearAxle.Follower.WorldDirection.Y;
				PowerRollingCouplerAcceleration = -0.5 * (a + b) * TrainManagerBase.CurrentRoute.Atmosphere.AccelerationDueToGravity;
			}
			// friction
			double FrictionBrakeAcceleration;
			{
				double v = Math.Abs(CurrentSpeed);
				double t = Index == 0 & CurrentSpeed >= 0.0 || Index == baseTrain.NumberOfCars - 1 & CurrentSpeed <= 0.0 ? Specs.ExposedFrontalArea : Specs.UnexposedFrontalArea;

				if (t == 0)
				{
					// if frontal area is zero, multiplication creates NaN so use default BVE value (guarded against in original BVE parser)
					t = 5.616;
				}

				double a = FrontAxle.GetResistance(v, t, TrainManagerBase.CurrentRoute.Atmosphere.GetAirDensity(FrontAxle.Follower.WorldPosition.Y), TrainManagerBase.CurrentRoute.Atmosphere.AccelerationDueToGravity);
				double b = RearAxle.GetResistance(v, t, TrainManagerBase.CurrentRoute.Atmosphere.GetAirDensity(RearAxle.Follower.WorldPosition.Y), TrainManagerBase.CurrentRoute.Atmosphere.AccelerationDueToGravity);
				FrictionBrakeAcceleration = 0.5 * (a + b);
			}
			// power
			double wheelspin = 0.0;
			double wheelSlipAccelerationMotorFront = 0.0;
			double wheelSlipAccelerationMotorRear = 0.0;
			double wheelSlipAccelerationBrakeFront = 0.0;
			double wheelSlipAccelerationBrakeRear = 0.0;
			if (!Derailed)
			{
				if (TrainManagerBase.CurrentOptions.AdhesionHack)
				{
					wheelSlipAccelerationMotorFront = double.MaxValue;
					wheelSlipAccelerationMotorRear = double.MaxValue;
					wheelSlipAccelerationBrakeFront = double.MaxValue;
					wheelSlipAccelerationBrakeRear = double.MaxValue;
				}
				else
				{
					wheelSlipAccelerationMotorFront = FrontAxle.CriticalWheelSlipAccelerationForElectricMotor(TrainManagerBase.CurrentRoute.Atmosphere.AccelerationDueToGravity);
					wheelSlipAccelerationMotorRear = RearAxle.CriticalWheelSlipAccelerationForElectricMotor(TrainManagerBase.CurrentRoute.Atmosphere.AccelerationDueToGravity);
					wheelSlipAccelerationBrakeFront = FrontAxle.CriticalWheelSlipAccelerationForFrictionBrake(TrainManagerBase.CurrentRoute.Atmosphere.AccelerationDueToGravity);
					wheelSlipAccelerationBrakeRear = RearAxle.CriticalWheelSlipAccelerationForFrictionBrake(TrainManagerBase.CurrentRoute.Atmosphere.AccelerationDueToGravity);
				}
			}

			if (DecelerationDueToMotor == 0.0)
			{
				double a;
				if (DecelerationDueToMotor == 0.0 || !TractionModel.ProvidesPower)
				{
					if (baseTrain.Handles.Reverser.Actual != 0 & baseTrain.Handles.Power.Actual > 0 &
					    !baseTrain.Handles.HoldBrake.Actual &
					    !baseTrain.Handles.EmergencyBrake.Actual)
					{
						// target acceleration
						a = TractionModel.TargetAcceleration;
						
						// readhesion device
						if (ReAdhesionDevice is BveReAdhesionDevice device)
						{
							if (a > device.MaximumAccelerationOutput)
							{
								a = device.MaximumAccelerationOutput;
							}
						}
						else if (ReAdhesionDevice is Sanders sanders)
						{
							if (sanders.State == SandersState.Active && CurrentSpeed < sanders.MaximumSpeed)
							{
								wheelSlipAccelerationMotorFront *= 2.0;
								wheelSlipAccelerationMotorRear *= 2.0;
								wheelSlipAccelerationBrakeFront *= 2.0;
								wheelSlipAccelerationBrakeRear *= 2.0;
							}
						}


						// wheel slip
						if (a < wheelSlipAccelerationMotorFront)
						{
							FrontAxle.CurrentWheelSlip = false;
						}
						else
						{
							FrontAxle.CurrentWheelSlip = true;
							wheelspin += (double)baseTrain.Handles.Reverser.Actual * a * CurrentMass;
						}

						if (a < wheelSlipAccelerationMotorRear)
						{
							RearAxle.CurrentWheelSlip = false;
						}
						else
						{
							RearAxle.CurrentWheelSlip = true;
							wheelspin += (double)baseTrain.Handles.Reverser.Actual * a * CurrentMass;
						}

						TractionModel.MaximumCurrentAcceleration = a;
						if (SafetySystems.TryGetTypedValue(SafetySystem.ConstantSpeedDevice, out CarConstSpeed constantSpeed))
						{
							constantSpeed.Update(ref a);
						}
						
						// finalize
						if (wheelspin != 0.0) a = 0.0;
					}
					else
					{
						a = 0.0;
						FrontAxle.CurrentWheelSlip = false;
						RearAxle.CurrentWheelSlip = false;
					}
				}
				else
				{
					// HACK: Use special value here to inform the BVE readhesion device it shouldn't update this frame
					TractionModel.MaximumCurrentAcceleration = -1;
					a = 0.0;
					FrontAxle.CurrentWheelSlip = false;
					RearAxle.CurrentWheelSlip = false;
				}


				if (!Derailed)
				{
					if (TractionModel.CurrentAcceleration < a)
					{
						if (TractionModel.CurrentAcceleration < 0.0)
						{
							TractionModel.CurrentAcceleration += GetJerkValue(CarBrake.JerkDown) * TimeElapsed;
						}
						else
						{
							TractionModel.CurrentAcceleration += GetJerkValue(Specs.JerkPowerUp) * TimeElapsed;
						}

						if (TractionModel.CurrentAcceleration > a)
						{
							TractionModel.CurrentAcceleration = a;
						}
					}
					else
					{
						TractionModel.CurrentAcceleration -= GetJerkValue(Specs.JerkPowerDown) * TimeElapsed;
						if (TractionModel.CurrentAcceleration < a)
						{
							TractionModel.CurrentAcceleration = a;
						}
					}
				}
				else
				{
					TractionModel.CurrentAcceleration = 0.0;
				}
			}

			ReAdhesionDevice?.Update(TimeElapsed);
			// brake
			bool wheellock = wheelspin == 0.0 & Derailed;
			if (!Derailed & wheelspin == 0.0)
			{
				double a;
				// motor
				if (TractionModel.ProvidesPower & DecelerationDueToMotor != 0.0)
				{
					a = -DecelerationDueToMotor;
					if (TractionModel.CurrentAcceleration > a)
					{
						if (TractionModel.CurrentAcceleration > 0.0)
						{
							TractionModel.CurrentAcceleration -= GetJerkValue(Specs.JerkPowerDown) * TimeElapsed;
						}
						else
						{
							TractionModel.CurrentAcceleration -= GetJerkValue(CarBrake.JerkUp) * TimeElapsed;
						}

						if (TractionModel.CurrentAcceleration < a)
						{
							TractionModel.CurrentAcceleration = a;
						}
					}
					else
					{
						TractionModel.CurrentAcceleration += GetJerkValue(CarBrake.JerkDown) * TimeElapsed;
						if (TractionModel.CurrentAcceleration > a)
						{
							TractionModel.CurrentAcceleration = a;
						}
					}
				}

				// brake
				a = DecelerationDueToBrake;
				if (CurrentSpeed >= -0.01 & CurrentSpeed <= 0.01)
				{
					double rf = FrontAxle.Follower.WorldDirection.Y;
					double rr = RearAxle.Follower.WorldDirection.Y;
					double ra = Math.Abs(0.5 * (rf + rr) * TrainManagerBase.CurrentRoute.Atmosphere.AccelerationDueToGravity);
					if (ra != 0 && a > ra) a = ra;
				}

				double factor = 1.0;
				if (EmptyMass != 0 && CurrentMass != 0)
				{
					// zero weight bugs out the factor
					factor = EmptyMass / CurrentMass;
				}
				if (a >= wheelSlipAccelerationBrakeFront)
				{
					wheellock = true;
				}
				else
				{
					FrictionBrakeAcceleration += 0.5 * a * factor;
				}

				if (a >= wheelSlipAccelerationBrakeRear)
				{
					wheellock = true;
				}
				else
				{
					FrictionBrakeAcceleration += 0.5 * a * factor;
				}
			}
			else if (Derailed)
			{
				FrictionBrakeAcceleration += TrainBase.CoefficientOfGroundFriction * TrainManagerBase.CurrentRoute.Atmosphere.AccelerationDueToGravity;
			}

			// motor
			if (baseTrain.Handles.Reverser.Actual != 0)
			{
				double factor = 1.0;
				if (EmptyMass != 0 && CurrentMass != 0)
				{
					// zero weight bugs out the factor
					factor = EmptyMass / CurrentMass;
				}
				if (TractionModel.CurrentAcceleration > 0.0)
				{
					PowerRollingCouplerAcceleration += (double) baseTrain.Handles.Reverser.Actual * TractionModel.CurrentAcceleration * factor;
				}
				else
				{
					double a = -TractionModel.CurrentAcceleration;
					if (a >= wheelSlipAccelerationMotorFront)
					{
						FrontAxle.CurrentWheelSlip = true;
					}
					else if (!Derailed)
					{
						FrictionBrakeAcceleration += 0.5 * a * factor;
					}

					if (a >= wheelSlipAccelerationMotorRear)
					{
						RearAxle.CurrentWheelSlip = true;
					}
					else
					{
						FrictionBrakeAcceleration += 0.5 * a * factor;
					}
				}
			}
			else
			{
				TractionModel.CurrentAcceleration = 0.0;
			}

			// perceived speed
			{
				double target;
				if (wheellock)
				{
					target = 0.0;
				}
				else if (wheelspin == 0.0)
				{
					target = CurrentSpeed;
				}
				else
				{
					target = CurrentSpeed + wheelspin / 2500.0;
				}

				double diff = target - Specs.PerceivedSpeed;
				double rate = (diff < 0.0 ? 5.0 : 1.0) * TrainManagerBase.CurrentRoute.Atmosphere.AccelerationDueToGravity * TimeElapsed;
				rate *= 1.0 - 0.7 / (diff * diff + 1.0);
				double factor = rate * rate;
				factor = 1.0 - factor / (factor + 1000.0);
				rate *= factor;
				if (diff >= -rate & diff <= rate)
				{
					Specs.PerceivedSpeed = target;
				}
				else
				{
					Specs.PerceivedSpeed += rate * Math.Sign(diff);
				}
			}
			// calculate new speed
			if (Math.Abs(PowerRollingCouplerAcceleration) < FrictionBrakeAcceleration)
			{
				if (Math.Sign(PowerRollingCouplerAcceleration) == Math.Sign(CurrentSpeed))
				{
					if (CurrentSpeed == 0)
					{
						Speed = 0.0;
					}
					else
					{
						double c = (FrictionBrakeAcceleration - Math.Abs(PowerRollingCouplerAcceleration)) * TimeElapsed;
						if (Math.Abs(CurrentSpeed) > c)
						{
							Speed = CurrentSpeed - Math.Sign(CurrentSpeed) * c;
						}
						else
						{
							Speed = 0.0;
						}
					}
				}
				else
				{
					double c = (Math.Abs(PowerRollingCouplerAcceleration) + FrictionBrakeAcceleration) * TimeElapsed;
					if (Math.Abs(CurrentSpeed) > c)
					{
						Speed = CurrentSpeed - Math.Sign(CurrentSpeed) * c;
					}
					else
					{
						Speed = 0.0;
					}
				}
			}
			else
			{
				Speed = CurrentSpeed + (PowerRollingCouplerAcceleration - FrictionBrakeAcceleration * Math.Sign(CurrentSpeed)) * TimeElapsed;
			}
		}

		public void DetermineDoorClosingSpeed()
		{
			if (Specs.DoorOpenFrequency <= 0.0)
			{
				if (Doors[0].OpenSound.Buffer != null & Doors[1].OpenSound.Buffer != null)
				{
					double a = Doors[0].OpenSound.Buffer.Duration;
					double b = Doors[1].OpenSound.Buffer.Duration;
					Specs.DoorOpenFrequency = a + b > 0.0 ? 2.0 / (a + b) : 0.8;
				}
				else if (Doors[0].OpenSound.Buffer != null)
				{
					double a = Doors[0].OpenSound.Buffer.Duration;
					Specs.DoorOpenFrequency = a > 0.0 ? 1.0 / a : 0.8;
				}
				else if (Doors[1].OpenSound.Buffer != null)
				{
					double b = Doors[1].OpenSound.Buffer.Duration;
					Specs.DoorOpenFrequency = b > 0.0 ? 1.0 / b : 0.8;
				}
				else
				{
					Specs.DoorOpenFrequency = 0.8;
				}
			}

			if (Specs.DoorCloseFrequency <= 0.0)
			{
				if (Doors[0].CloseSound.Buffer != null & Doors[1].CloseSound.Buffer != null)
				{
					double a = Doors[0].CloseSound.Buffer.Duration;
					double b = Doors[1].CloseSound.Buffer.Duration;
					Specs.DoorCloseFrequency = a + b > 0.0 ? 2.0 / (a + b) : 0.8;
				}
				else if (Doors[0].CloseSound.Buffer != null)
				{
					double a = Doors[0].CloseSound.Buffer.Duration;
					Specs.DoorCloseFrequency = a > 0.0 ? 1.0 / a : 0.8;
				}
				else if (Doors[1].CloseSound.Buffer != null)
				{
					double b = Doors[1].CloseSound.Buffer.Duration;
					Specs.DoorCloseFrequency = b > 0.0 ? 1.0 / b : 0.8;
				}
				else
				{
					Specs.DoorCloseFrequency = 0.8;
				}
			}

			const double f = 0.015;
			const double g = 2.75;
			Specs.DoorOpenPitch = Math.Exp(f * Math.Tan(g * (TrainManagerBase.currentHost.Random.NextDouble() - 0.5)));
			Specs.DoorClosePitch = Math.Exp(f * Math.Tan(g * (TrainManagerBase.currentHost.Random.NextDouble() - 0.5)));
			Specs.DoorOpenFrequency /= Specs.DoorOpenPitch;
			Specs.DoorCloseFrequency /= Specs.DoorClosePitch;
			/* 
			 * Remove the following two lines, then the pitch at which doors play
			 * takes their randomized opening and closing times into account.
			 * */
			Specs.DoorOpenPitch = 1.0;
			Specs.DoorClosePitch = 1.0;
		}

		public override void Derail()
		{
			baseTrain.Derail(this, 0.0);
		}
	}
}
