// OpenBVE VR (Quest): a ride along the route with no train yet (stage S1): run to each station, stop, wait, go on.
using OpenBveVr.Pack;

namespace OpenBveVr.Quest
{
	internal sealed class Ride
	{
		private readonly RoutePack pack;
		private readonly double end;
		internal double Position, Speed;
		private double wait;
		private int next;
		internal const double MaxSpeed = 15.0, Accel = 1.0, Brake = 1.0, Dwell = 15.0;

		internal Ride(RoutePack pack)
		{
			this.pack = pack;
			end = pack.Track.Count > 0 ? pack.Track[pack.Track.Count - 1].TrackPosition : 0;
			// start at the first station
			Position = pack.Stations.Count > 0 ? pack.Stations[0].StopPosition : 0;
			next = 1;
			wait = 5.0;
		}

		internal string Status => next - 1 < pack.Stations.Count && wait > 0 && next >= 1
			? $"at {pack.Stations[Math.Min(next - 1, pack.Stations.Count - 1)].Name}" : $"{Speed * 3.6:0} km/h";

		internal void Update(double dt)
		{
			if (dt <= 0 || dt > 0.25) dt = 0.25;
			if (wait > 0)
			{
				wait -= dt;
				return;
			}
			if (next >= pack.Stations.Count && pack.Stations.Count > 1)
			{
				// the last station's stop is over: back to the first
				Speed = 0;
				Position = pack.Stations[0].StopPosition;
				next = 1;
				wait = Dwell;
				return;
			}
			double target = next < pack.Stations.Count ? pack.Stations[next].StopPosition : end;
			double left = target - Position;
			if (left <= 0.05)
			{
				Speed = 0;
				if (next >= pack.Stations.Count)
				{
					// the end: back to the start
					Position = pack.Stations.Count > 0 ? pack.Stations[0].StopPosition : 0;
					next = 1;
				}
				else
				{
					next++;
				}
				wait = Dwell;
				return;
			}
			// brake so as to stop at the target
			double stopping = Speed * Speed / (2 * Brake);
			if (stopping >= left) Speed = Math.Max(0.3, Speed - Brake * dt);
			else Speed = Math.Min(MaxSpeed, Speed + Accel * dt);
			Position = Math.Min(target, Position + Speed * dt);
		}

		internal RideFrame Frame()
		{
			// the driver's eye, as baked (the headset's own space starts there)
			return RideFrame.At(pack.TrackAt(Position + pack.CabEyeAhead), pack.CabEyeHeight, pack.CabEyeSide);
		}
	}
}
