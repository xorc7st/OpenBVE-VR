using System.Linq;
using OpenBveApi.Hosts;
using OpenBveApi.Sounds;
using OpenTK.Audio.OpenAL;
using SoundManager;
using TrainManager.Trains;

namespace OpenBve
{
	internal partial class Sounds : SoundsBase
	{
		/// <summary>Stops all sounds that are attached to the specified train.</summary>
		/// <param name="train">The train.</param>
		public override void StopAllSounds(object train)
		{
			if (!(train is TrainBase t))
			{
				return;
			}
			for (int i = 0; i < SourceCount; i++)
			{
				if (t.Cars.Contains(Sources[i].Parent) || Sources[i].Parent == train)
				{
					if (Sources[i].State == SoundSourceState.Playing)
					{
						AL.DeleteSources(1, ref Sources[i].OpenAlSourceName);
						Sources[i].OpenAlSourceName = 0;
					}
					Sources[i].State = SoundSourceState.Stopped;
				}
			}
		}

		private bool held;

		/// <summary>OpenBVE VR: while the game is paused its sounds stand still too, and go on after it. Nothing updates them then,
		/// so whatever sounded as you paused went on all through it: a horn held in, the motors, a door chime
		/// (DESIGN §17.44).</summary>
		internal void Hold(bool still)
		{
			if (!still && !held) return;
			if (still && !held) Update(0.0); // what was told to stop as you paused does so first
			held = still;
			for (int i = 0; i < SourceCount; i++)
			{
				if (Sources[i].State != SoundSourceState.Playing || Sources[i].OpenAlSourceName == 0) continue;
				AL.GetSource(Sources[i].OpenAlSourceName, ALGetSourcei.SourceState, out int state);
				if (still && state == (int)ALSourceState.Playing) AL.SourcePause(Sources[i].OpenAlSourceName);
				else if (!still && state == (int)ALSourceState.Paused) AL.SourcePlay(Sources[i].OpenAlSourceName);
			}
		}

		/// <summary>OpenBVE VR: is this sound coming out of the speakers now? (IsPlaying says what is meant to.)</summary>
		internal static bool Heard(SoundSource source)
		{
			if (source == null || source.State != SoundSourceState.Playing || source.OpenAlSourceName == 0) return false;
			AL.GetSource(source.OpenAlSourceName, ALGetSourcei.SourceState, out int state);
			return state == (int)ALSourceState.Playing;
		}

		/// <summary>OpenBVE VR: how many sounds are.</summary>
		internal static int HeardNow()
		{
			int n = 0;
			for (int i = 0; i < SourceCount; i++)
			{
				if (Heard(Sources[i])) n++;
			}
			return n;
		}

		/// <summary>OpenBVE VR: a sound of the cab's own, read in now. (The others are read when they first play: a button's first
		/// press was late, or silent: DESIGN §17.53.)</summary>
		internal SoundBuffer RegisterNow(string path, double radius)
		{
			SoundBuffer b = RegisterBuffer(path, radius);
			if (b != null && b.Loaded == SoundBufferState.NotLoaded) LoadBuffer(b);
			return b;
		}

		public Sounds(HostInterface currentHost) : base(currentHost)
		{
		}
	}
}
