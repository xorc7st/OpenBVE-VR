// OpenBVE VR: what you hear from outside the car (DESIGN §17.55). Every sound was as loud and as clear with the cab's window shut as
// with your head out of it, and a tunnel sounded like open country. Now:
//   - what is outside the car (wheels, motors, compressor, other trains, stations) comes in quieter and duller while the car is
//     shut, and louder and clear as you pull a window down, open the doors, or put your head out;
//   - in a tunnel or a covered station it echoes, faintly in a shut car and strongly through an open window. The horn echoes too,
//     and with its echo is as loud as it always was. What's in the car with you (buttons, buzzers, announcements, the PA) stays
//     as it is.
// How closed in a place is: rays from your ears up and to both sides against the route's own objects, once every ten metres, on a
// thread of its own. The echo is OpenAL's own reverb (its EFX extension); a sound card without it still has the louder and
// quieter part. Tried on the game's own OpenAL32.dll without a loudspeaker, with the wheels of the R211A and the R32: a shut car
// is 3 dB quieter than the game was, an open window in a tunnel 0.5 dB louder; the high notes are 8 dB apart.
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Sounds;
using OpenBveApi.Trains;
using OpenTK.Audio.OpenAL;
using SoundManager;
using TrainManager.BrakeSystems;
using TrainManager.Car;
using TrainManager.Motor;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrAcoustics
	{
		/// <summary>The settings page's "Tunnel echo".</summary>
		internal static bool Enabled = true;
		internal static bool On => Enabled && InVr;
		/// <summary>The game was started for VR (or for its self-test): OpenBVE without it sounds as it always did.</summary>
		private static bool InVr => VrRenderer.Requested || VrSelfTest.Requested;

		/// <summary>How open the car is where your ears are: 0 shut, 1 your head is out of it.</summary>
		internal static double Open;
		/// <summary>How closed in the train is: 0 under the sky, 1 in a tunnel; and how far off the walls are (metres).</summary>
		internal static double Closed, Size = 4.0;
		/// <summary>The echo's level now, 0 to 1.</summary>
		internal static double Echo;

		// shut, open: how loud what's outside is, how much of its high notes comes in, how much of it echoes
		internal const double LoudShut = 0.70, LoudOpen = 0.92, ClearShut = 0.60, EchoShut = 0.20, EchoOpen = 0.60;
		/// <summary>How far off other cars, trains and stations are heard, to what they'd be outside.</summary>
		private const double ReachShut = 0.5, ReachOpen = 0.9;
		/// <summary>Where it echoes most: how loud the horn itself is, and how much of it echoes (their sum is as loud as the horn was).</summary>
		private const double HornInEcho = 0.8, HornEchoes = 0.6;

		// ---- which sound is where ----

		internal enum Place { Here, NextCar, Outside, Horn }

		private static readonly HashSet<SoundBuffer> under = new HashSet<SoundBuffer>(), horns = new HashSet<SoundBuffer>();
		private static TrainBase known;
		/// <summary>The car your ears are in.</summary>
		private static int own;

		private static void Learn(TrainBase train)
		{
			known = train;
			under.Clear();
			horns.Clear();
			void Under(CarSound s) { if (s?.Buffer != null) under.Add(s.Buffer); }
			foreach (CarBase car in train.Cars)
			{
				if (car.Run?.Sounds != null) foreach (CarSound s in car.Run.Sounds.Values) Under(s);
				if (car.Flange?.Sounds != null) foreach (CarSound s in car.Flange.Sounds.Values) Under(s);
				foreach (var axle in new[] { car.FrontAxle, car.RearAxle }) if (axle.PointSounds != null) foreach (object s in axle.PointSounds) Under(s as CarSound);
				Under(car.Suspension?.SpringL);
				Under(car.Suspension?.SpringR);
				Under(car.CarBrake?.Rub);
				Compressor compressor = (car.CarBrake as AirBrake)?.Compressor;
				Under(compressor?.StartSound);
				Under(compressor?.LoopSound);
				Under(compressor?.EndSound);
				switch (car.TractionModel?.MotorSounds)
				{
					case BVEMotorSound motor:
						foreach (BVEMotorSoundTable t in motor.Tables) if (t.Entries != null) foreach (BVEMotorSoundTableEntry e in t.Entries) if (e.Buffer != null) under.Add(e.Buffer);
						break;
					case BVE5MotorSound motor:
						foreach (SoundBuffer b in motor.SoundBuffers) if (b != null) under.Add(b);
						break;
				}
				if (car.Horns != null) foreach (var h in car.Horns) foreach (SoundBuffer b in new[] { h?.StartSound, h?.LoopSound, h?.EndSound }) if (b != null) horns.Add(b);
			}
			under.ExceptWith(horns);
			// (read from the disk when it was first blown, a horn came a good half second late)
			foreach (SoundBuffer b in horns) if (b.Loaded == SoundBufferState.NotLoaded) Program.Sounds.LoadBuffer(b);
		}

		internal static Place Of(SoundSource s)
		{
			if (s.Parent is CarBase car && car.baseTrain == known) return horns.Contains(s.Buffer) ? Place.Horn : under.Contains(s.Buffer) ? Place.Outside : car.Index == own ? Place.Here : Place.NextCar;
			return s.Buffer == HUD.StationAdjustBeep || s.Buffer == HUD.StationAdjustPulse ? Place.Here : Place.Outside;
		}

		/// <summary>Of the distance a sound carries (its radius), what there is of it where you are. (OpenBVE halved it for all but the
		/// driver's car, also for a conductor five cars back.)</summary>
		internal static double Reach(SoundSource s)
		{
			Place at = Of(s);
			return at == Place.Here || at != Place.NextCar && s.Parent is CarBase car && car.baseTrain == known && car.Index == own ? 1.0 : at == Place.NextCar ? ReachShut : ReachShut + (ReachOpen - ReachShut) * Open;
		}

		/// <summary>How many sounds may play at once. OpenBVE's 16 are used up by a ten-car train standing in a station, and with a window
		/// open more of the train is heard: the quietest came and went.</summary>
		internal static int AtOnce(int number) => On ? Math.Max(32, number) : number;

		internal static double Loudness(SoundSource s)
		{
			if (!On) return 1.0;
			Place at = Of(s);
			return at == Place.Outside ? LoudShut + (LoudOpen - LoudShut) * Open : at == Place.Horn && Works ? 1.0 - (1.0 - HornInEcho) * Math.Min(1.0, Echo / EchoOpen) : 1.0;
		}

		// ---- the sound card's part ----

		/// <summary>OpenAL's effects (EFX). OpenTK has a class for them, but that only works with OpenTK's own AudioContext, and the game
		/// opens its sound device without one: so the functions are asked for here.</summary>
		private static class Efx
		{
			[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
			private delegate void Make(int n, out int name);
			[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
			private delegate void SetInt(int name, int what, int value);
			[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
			private delegate void SetFloat(int name, int what, float value);
			[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
			private delegate void GetFloat(int name, int what, out float value);

			private static Make effects, slots, filters;
			private static SetInt effectInt, slotInt, filterInt;
			private static SetFloat effectFloat, slotFloat, filterFloat;
			private static GetFloat slotGet;

			private static bool Find<T>(string name, out T function) where T : class
			{
				IntPtr at = AL.GetProcAddress(name);
				function = at == IntPtr.Zero ? null : (T)(object)Marshal.GetDelegateForFunctionPointer(at, typeof(T));
				return function != null;
			}

			/// <summary>False: this sound library has none.</summary>
			internal static bool Load() =>
				Find("alGenEffects", out effects) && Find("alEffecti", out effectInt) && Find("alEffectf", out effectFloat) &&
				Find("alGenAuxiliaryEffectSlots", out slots) && Find("alAuxiliaryEffectSloti", out slotInt) && Find("alAuxiliaryEffectSlotf", out slotFloat) && Find("alGetAuxiliaryEffectSlotf", out slotGet) &&
				Find("alGenFilters", out filters) && Find("alFilteri", out filterInt) && Find("alFilterf", out filterFloat);

			internal static int NewEffect(EfxEffectType kind)
			{
				effects(1, out int name);
				effectInt(name, (int)EfxEffecti.EffectType, (int)kind);
				return name;
			}

			internal static int NewFilter(EfxFilterType kind)
			{
				filters(1, out int name);
				filterInt(name, (int)EfxFilteri.FilterType, (int)kind);
				return name;
			}

			internal static int NewSlot()
			{
				slots(1, out int name);
				return name;
			}

			internal static void Effect(EfxEffectf what, double value) => effectFloat(effect, (int)what, (float)value);
			internal static void Filter(EfxFilterf what, double value) => filterFloat(filter, (int)what, (float)value);
			/// <summary>The slot takes the effect as it is now: later changes to it need this again.</summary>
			internal static void Use(int inSlot) => slotInt(inSlot, (int)EfxAuxiliaryi.EffectslotEffect, effect);
			internal static void Gain(int ofSlot, double value) => slotFloat(ofSlot, (int)EfxAuxiliaryf.EffectslotGain, (float)value);
			internal static double Gain(int ofSlot)
			{
				slotGet(ofSlot, (int)EfxAuxiliaryf.EffectslotGain, out float value);
				return value;
			}
		}

		private static int slot, effect, filter;
		private static bool tried;
		/// <summary>The sound card can do it (its EFX extension).</summary>
		internal static bool Works => slot != 0;
		/// <summary>What each playing source has of the high notes; by its OpenAL name. Not in it: nothing was done to it yet.</summary>
		private static readonly Dictionary<int, double> clear = new Dictionary<int, double>();
		private static double decay;

		private static void Prepare()
		{
			tried = true;
			try
			{
				AL.GetError();
				if (!Efx.Load())
				{
					Log("this sound card has no echo (EFX).");
					return;
				}
				effect = Efx.NewEffect(EfxEffectType.Reverb);
				Efx.Effect(EfxEffectf.ReverbDensity, 1.0);
				Efx.Effect(EfxEffectf.ReverbDiffusion, 0.9);
				Efx.Effect(EfxEffectf.ReverbGain, 0.32);
				Efx.Effect(EfxEffectf.ReverbGainHF, 0.75);
				Efx.Effect(EfxEffectf.ReverbDecayTime, decay = 1.5);
				Efx.Effect(EfxEffectf.ReverbDecayHFRatio, 0.65);
				Efx.Effect(EfxEffectf.ReverbReflectionsGain, 0.5);
				Efx.Effect(EfxEffectf.ReverbReflectionsDelay, 0.015);
				Efx.Effect(EfxEffectf.ReverbLateReverbGain, 1.26);
				Efx.Effect(EfxEffectf.ReverbLateReverbDelay, 0.025);
				Efx.Effect(EfxEffectf.ReverbRoomRolloffFactor, 0.0);
				int made = Efx.NewSlot();
				Efx.Use(made);
				Efx.Gain(made, 0.0);
				filter = Efx.NewFilter(EfxFilterType.Lowpass);
				ALError error = AL.GetError();
				if (error == ALError.NoError) slot = made;
				Log(slot != 0 ? "the sound card can echo." : "no echo: the sound card says " + error + ".");
			}
			catch (Exception e)
			{
				slot = 0;
				Log("no echo: " + e.Message);
			}
		}

		/// <summary>A source has just been made: OpenAL gives the names of old ones again.</summary>
		internal static void Fresh(int source) => clear.Remove(source);

		/// <summary>A sound that's playing: what the car's walls and windows let through of it, and its share of the echo.</summary>
		internal static void Through(SoundSource s)
		{
			if (slot == 0) return;
			bool had = clear.TryGetValue(s.OpenAlSourceName, out double was);
			if (!had && !On) return;
			Place at = Of(s);
			if (at != Place.Outside && at != Place.Horn) return;
			double now = at == Place.Horn || !On ? 1.0 : ClearShut + (1.0 - ClearShut) * Open;
			if (had && Math.Abs(now - was) < 0.01 && (now < 1.0 || was == 1.0)) return;
			clear[s.OpenAlSourceName] = now;
			// (a source takes the filter as it is when it's given it)
			Efx.Filter(EfxFilterf.LowpassGain, 1.0);
			Efx.Filter(EfxFilterf.LowpassGainHF, now);
			AL.Source(s.OpenAlSourceName, ALSourcei.EfxDirectFilter, now < 1.0 ? filter : 0);
			if (at == Place.Horn) Efx.Filter(EfxFilterf.LowpassGain, HornEchoes);
			AL.Source(s.OpenAlSourceName, ALSource3i.EfxAuxiliarySendFilter, slot, 0, now < 1.0 || at == Place.Horn ? filter : 0);
		}

		/// <summary>Once a frame, before the sounds are gone through.</summary>
		internal static void Update(Vector3 ear, double dt)
		{
			TrainBase train = TrainManager.PlayerTrain;
			if (!InVr || train?.Cars == null || train.Cars.Length == 0) return;
			if (!tried) Prepare();
			if (train != known) Learn(train);
			own = Math.Max(0, Math.Min(train.Cars.Length - 1, CarBase.VrNearCar >= 0 ? CarBase.VrNearCar : train.CameraCar));
			dt = Math.Min(dt, 0.1);
			Open = Towards(Open, OpenNow(train, ear), dt / 0.3);
			Look(ear, Program.Renderer.CameraTrackFollower.TrackPosition, Program.Renderer.CameraTrackFollower.WorldDirection);
			Closed = Pretend >= 0.0 ? Pretend : Towards(Closed, closedNow, dt / 0.8);
			Size = Towards(Size, sizeNow, dt / 0.8);
			Echo = On ? Closed * (EchoShut + (EchoOpen - EchoShut) * Open) : 0.0;
			if (slot == 0) return;
			Efx.Gain(slot, Echo);
			// a tight tube rings for a second and a bit, a big station for two
			double want = Math.Round(Math.Max(1.2, Math.Min(2.3, 1.1 + 0.1 * Size)), 1);
			if (Math.Abs(want - decay) < 0.15) return;
			decay = want;
			Efx.Effect(EfxEffectf.ReverbDecayTime, decay);
			Efx.Use(slot);
		}

		private static double Towards(double from, double to, double part) => from + (to - from) * Math.Min(1.0, part);

		/// <summary>How open the car is now, where your ears are.</summary>
		private static double OpenNow(TrainBase train, Vector3 ear)
		{
			if (!VrRenderer.InCar || VrRenderer.HeadOut) return 1.0;
			double open = 0.0;
			foreach (VrWindow.Window w in VrWindow.Windows)
			{
				if ((w.Car < 0 ? train.DriverCar : w.Car) != own || w.Open < 0.02 || !VrWindow.Where(train, w, out Vector3 bar, out _, out _)) continue;
				// most of it at the window, half three metres into the car
				open = Math.Max(open, Math.Min(1.0, w.Open / 0.4) * Math.Min(1.0, 1.5 / Math.Max(1.5, (bar - ear).Norm())));
			}
			// the doors by the seats: a good part of the outside, in the whole car
			foreach (Door d in train.Cars[own].Doors) open = Math.Max(open, 0.6 * d.State);
			return open;
		}

		// ---- how closed in it is ----

		/// <summary>Walls further off than this don't count (metres); the route is looked at once in each stretch of this length.</summary>
		private const double Far = 30.0, Stretch = 10.0;

		private static ObjectState[] objects;
		private static readonly Dictionary<int, double[]> seen = new Dictionary<int, double[]>();
		private static readonly ConcurrentDictionary<StaticObject, double> extents = new ConcurrentDictionary<StaticObject, double>();
		private static readonly Func<StaticObject, double> reach = Extent; // (one for all: every look asks for every object's)
		private static double closedNow, sizeNow = 4.0;
		private static double[] found;
		private static int foundAt, looking = int.MinValue;
		private static readonly AutoResetEvent wake = new AutoResetEvent(false);
		private static Thread worker;
		private static Vector3 lookEar, lookAhead;
		private static double lookTrack;
		/// <summary>For the self-test: how many looks there were, and what they took on their thread at most (ms).</summary>
		internal static int Looks;
		internal static double Longest;

		private static void Look(Vector3 ear, double track, Vector3 ahead)
		{
			double[] got = Interlocked.Exchange(ref found, null);
			if (got != null)
			{
				seen[foundAt] = got;
				looking = int.MinValue;
				Looks++;
				Longest = Math.Max(Longest, got[2]);
			}
			int at = KeyOf(track, VrRenderer.InCar);
			if (seen.TryGetValue(at, out double[] here))
			{
				closedNow = here[0];
				sizeNow = here[1];
				return;
			}
			if (looking != int.MinValue) return;
			if (objects == null || objects.Length != Program.Renderer.StaticObjectStates.Count)
			{
				objects = Program.Renderer.StaticObjectStates.ToArray();
				seen.Clear();
			}
			looking = foundAt = at;
			lookEar = ear;
			lookAhead = ahead;
			lookTrack = track;
			if (worker == null)
			{
				worker = new Thread(Work) { IsBackground = true, Name = "VrAcoustics", Priority = ThreadPriority.BelowNormal };
				worker.Start();
			}
			wake.Set();
		}

		/// <summary>What a look is kept by: its stretch of the route. A camera outside the train has looks of its own: it may stand behind
		/// a tunnel's wall or over its roof.</summary>
		private static int KeyOf(double track, bool inCar) => 2 * (int)Math.Floor(track / Stretch) + (inCar ? 0 : 1);

		private static void Work()
		{
			while (true)
			{
				wake.WaitOne();
				double[] r;
				try
				{
					r = Measure(objects, lookEar, lookTrack, lookAhead);
				}
				catch (Exception e)
				{
					r = new[] { 0.0, 4.0, 0.0 };
					Log("the walls at " + lookTrack.ToString("0", VrSettings.Inv) + " m couldn't be looked at: " + e.Message);
				}
				Interlocked.Exchange(ref found, r);
			}
		}

		/// <summary>How closed in a place is (0 to 1), how far off the walls are (metres), and what finding out took (ms).</summary>
		internal static double[] Measure(ObjectState[] all, Vector3 ear, double track, Vector3 ahead)
		{
			long start = System.Diagnostics.Stopwatch.GetTimestamp();
			// up, and to both sides from level to steep. Not ahead or behind: along the track a tunnel is as open as a field.
			Vector3 side = Vector3.Normalize(new Vector3(ahead.Z, 0.0, -ahead.X)), along = new Vector3(-side.Z, 0.0, side.X);
			List<Vector3> rays = new List<Vector3> { new Vector3(0.0, 1.0, 0.0) };
			int roofs = 0;
			foreach (double up in new[] { 70.0, 45.0, 20.0, 0.0 })
			{
				if (up == 20.0) roofs = rays.Count;
				foreach (double turn in new[] { -50.0, -18.0, 18.0, 50.0 })
				{
					double u = up * Math.PI / 180.0, t = turn * Math.PI / 180.0;
					Vector3 level = side * Math.Cos(t) + along * Math.Sin(t);
					rays.Add(level * Math.Cos(u) + new Vector3(0.0, Math.Sin(u), 0.0));
					rays.Add(level * -Math.Cos(u) + new Vector3(0.0, Math.Sin(u), 0.0));
				}
			}
			double[] hit = new double[rays.Count];
			for (int i = 0; i < hit.Length; i++) hit[i] = Far;
			Vector3[] v = new Vector3[256];
			foreach (ObjectState s in all)
			{
				Mesh mesh = s.Prototype?.Mesh;
				if (mesh?.Vertices == null || mesh.Faces == null) continue;
				// its range along the track only says which block it was put in: a station or a tunnel in one piece reaches far out of that.
				// (It's asked at all for a line that comes past the same spot twice. With quad-tree visibility there's no range.)
				double extent = extents.GetOrAdd(s.Prototype, reach);
				if (s.StartingDistance <= s.EndingDistance && (s.EndingDistance + extent < track - Far || s.StartingDistance - extent > track + Far)) continue;
				Matrix4D m = s.Scale * s.Rotate * s.Translation;
				if ((VrCabTouch.ModelToWorld(m, Vector3.Zero) - ear).Norm() > extent + Far) continue;
				if (v.Length < mesh.Vertices.Length) v = new Vector3[mesh.Vertices.Length + 256];
				for (int i = 0; i < mesh.Vertices.Length; i++) v[i] = VrCabTouch.ModelToWorld(m, mesh.Vertices[i].Coordinates) - ear;
				foreach (MeshFace f in mesh.Faces)
				{
					int n = f.Vertices.Length;
					switch (f.Flags & FaceFlags.FaceTypeMask)
					{
						case FaceFlags.Triangles:
							for (int i = 0; i + 2 < n; i += 3) Meet(v[f.Vertices[i].Index], v[f.Vertices[i + 1].Index], v[f.Vertices[i + 2].Index], rays, hit);
							break;
						case FaceFlags.TriangleStrip:
						case FaceFlags.QuadStrip:
							for (int i = 0; i + 2 < n; i++) Meet(v[f.Vertices[i].Index], v[f.Vertices[i + 1].Index], v[f.Vertices[i + 2].Index], rays, hit);
							break;
						case FaceFlags.Quads:
							for (int i = 0; i + 3 < n; i += 4)
							{
								Meet(v[f.Vertices[i].Index], v[f.Vertices[i + 1].Index], v[f.Vertices[i + 2].Index], rays, hit);
								Meet(v[f.Vertices[i].Index], v[f.Vertices[i + 2].Index], v[f.Vertices[i + 3].Index], rays, hit);
							}
							break;
						default:
							for (int i = 1; i + 1 < n; i++) Meet(v[f.Vertices[0].Index], v[f.Vertices[i].Index], v[f.Vertices[i + 1].Index], rays, hit);
							break;
					}
				}
			}
			int over = 0, beside = 0;
			double sum = 0.0;
			for (int i = 0; i < hit.Length; i++)
			{
				if (hit[i] >= Far) continue;
				if (i < roofs) over++;
				else beside++;
				sum += hit[i];
			}
			double roof = over / (double)roofs, sides = beside / (double)(hit.Length - roofs);
			return new[]
			{
				roof * (0.35 + 0.65 * sides), over + beside == 0 ? 4.0 : sum / (over + beside),
				(System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency
			};
		}

		/// <summary>How far an object reaches from its own origin.</summary>
		private static double Extent(StaticObject o)
		{
			double most = 0.0;
			foreach (VertexTemplate p in o.Mesh.Vertices) most = Math.Max(most, p.Coordinates.NormSquared());
			return Math.Sqrt(most);
		}

		/// <summary>Where the rays (from the origin) meet a triangle, if nearer than what they met before.</summary>
		private static void Meet(Vector3 a, Vector3 b, Vector3 c, List<Vector3> rays, double[] hit)
		{
			Vector3 e1 = b - a, e2 = c - a, n = Vector3.Cross(e1, e2);
			double area = n.NormSquared();
			if (area < 0.16) return; // under 0.2 m²: a pipe, a lamp, a sign
			double plane = Vector3.Dot(n, a);
			if (plane * plane > Far * Far * area) return; // its plane is too far off
			for (int i = 0; i < hit.Length; i++)
			{
				Vector3 d = rays[i];
				double towards = n.X * d.X + n.Y * d.Y + n.Z * d.Z;
				if (towards < 1e-9 && towards > -1e-9) continue;
				double t = plane / towards;
				if (t < 0.3 || t >= hit[i]) continue;
				Vector3 p = d * t - a;
				double d00 = Vector3.Dot(e1, e1), d01 = Vector3.Dot(e1, e2), d11 = Vector3.Dot(e2, e2), d20 = Vector3.Dot(p, e1), d21 = Vector3.Dot(p, e2);
				double q = d00 * d11 - d01 * d01, y = (d11 * d20 - d01 * d21) / q, z = (d00 * d21 - d01 * d20) / q;
				if (y >= 0.0 && z >= 0.0 && y + z <= 1.0) hit[i] = t;
			}
		}

		private static void Log(string what) => Program.FileSystem.AppendToLogFile("VR: sound: " + what);

		// ---- for the self-test ----

		/// <summary>0 or more: the place is as closed in as this, whatever the route has there.</summary>
		internal static double Pretend = -1.0;
		/// <summary>The echo's level as the sound card has it; -1 if it can't.</summary>
		internal static double CardEcho() => slot == 0 ? -1.0 : Efx.Gain(slot);
		/// <summary>How much of a playing sound's high notes come through; -1: it's in here with you, nothing was done to it.</summary>
		internal static double Clear(SoundSource s) => s != null && clear.TryGetValue(s.OpenAlSourceName, out double c) ? c : -1.0;
		/// <summary>What was found out about a place, from the cab or from an outside view; null: nothing yet.</summary>
		internal static double[] Seen(double track, bool inCar) => seen.TryGetValue(KeyOf(track, inCar), out double[] m) ? m : null;
		/// <summary>The route's objects as Measure wants them.</summary>
		internal static ObjectState[] All => Program.Renderer.StaticObjectStates.ToArray();
	}
}
