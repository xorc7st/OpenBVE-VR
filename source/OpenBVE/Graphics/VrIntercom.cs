// OpenBVE VR: the train's PA and intercom, spoken into your own microphone (DESIGN §17.43).
//
// Every train's cab has a talk panel (the communication panel of the newer trains, the PA box of the older ones) and some
// have push-to-talk buttons (PTT) on the desk. vr.xml makes them real buttons with the actions
//   Intercom:PA   held in: what you say comes out of the ceiling speakers of every car;
//   Intercom:IC   held in: the crew's own line, out of the other cabs' speakers (and quietly your own).
// The microphone runs only while such a button is held in: Hold is called every frame it is, and the line shuts by itself
// when that stops, whatever the reason (let go, the pause panel, another train). Nothing is kept or sent anywhere.
//
// The voice is cut to a PA's narrow band (300 to 3400 Hz), brought to one level whatever the microphone gives, quietened
// between words, and overdriven a little. Speakers are OpenAL streaming sources of our own, placed as OpenBVE places its
// sounds (the listener at 0, distances worked out here): the ones nearest you, two a car. The base game's own microphone
// sounds (Track.MicSound) are left as they are.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using LibRender2.Trains;
using OpenBveApi.Math;
using OpenTK.Audio;
using OpenTK.Audio.OpenAL;
using TrainManager.Car;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrIntercom
	{
		internal enum Line { None, PA, IC }

		/// <summary>Samples a second: a PA carries nothing above 3400 Hz.</summary>
		internal const int Rate = 22050;
		/// <summary>What is queued ahead before a speaker starts, and the most it may fall behind (seconds).</summary>
		private const double Ahead = 0.040, MostBehind = 0.200;
		/// <summary>The line stays open this long after the last frame it was held (the end of a word), and shuts at once
		/// after this long without a frame at all (the pause panel).</summary>
		private const double Tail = 0.12, Lost = 0.30;
		internal const int MostSpeakers = 6;
		/// <summary>Height of the car's speakers above the rail (metres), and how near one is at full loudness.</summary>
		private const double Ceiling = 3.1, Near = 1.5;
		/// <summary>How much of it comes through into another car, and what you hear of yourself on the crew's line.</summary>
		private const double ThroughEnds = 0.35, OwnCab = 0.25;

		/// <summary>vr.cfg microphone=: "" automatic, "off", or (part of) a recording device's name.</summary>
		internal static string Microphone = "";
		/// <summary>vr.cfg paVolume=: 0 to 2.</summary>
		internal static double Volume = 1.0;
		internal const double MaxVolume = 2.0;

		/// <summary>The line that is open now.</summary>
		internal static Line On { get; private set; }
		/// <summary>Self-test: the microphone is a tone made here (the real one is never opened).</summary>
		internal static bool Fake;
		internal static double FakeTone = 1000.0;

		// for the log and the self-test
		internal static int Calls;
		internal static double Level { get; private set; }
		internal static int SpeakerCount => speakers.Count;
		internal static string Problem { get; private set; }

		private sealed class Speaker
		{
			internal int Source;
			internal CarBase Car;
			internal int CarIndex;
			internal Vector3 At;          // in its car's frame
			internal bool Own;            // your own cab's, on the crew's line
			internal double Louder = 1.0; // a gain above 1: OpenAL Soft takes none, so the samples are made louder
			internal int Behind;          // samples queued and not yet played
			internal readonly Queue<KeyValuePair<int, int>> Queued = new Queue<KeyValuePair<int, int>>(); // buffer, samples
		}

		/// <summary>Self-test: the rules for a real microphone for a moment, not the test tone (with the setting "off": none is opened).</summary>
		internal static bool ForReal;

		private static readonly List<Speaker> speakers = new List<Speaker>();
		private static Line held;
		private static double sinceHeld;
		private static long lastHeld;
		private static double fakePhase, fakeDue;

		// ---- the buttons ----

		/// <summary>A talk button is held in this frame.</summary>
		internal static void Hold(Line line)
		{
			held = line;
			lastHeld = Environment.TickCount;
		}

		/// <summary>Called once a frame after the buttons.</summary>
		internal static void Update(TrainBase train, double dt)
		{
			Line want = held;
			held = Line.None;
			if (unheard)
			{
				// opened without a microphone: once it has been looked for again, say what's wrong
				string wrong = null;
				lock (gate)
				{
					if (!opening)
					{
						unheard = false;
						if (mic == null) wrong = Problem;
					}
				}
				if (wrong != null) VrNotice.Show("PA: " + wrong);
			}
			if (train == null) { Close(); return; }
			if (want != Line.None)
			{
				sinceHeld = 0.0;
				if (want != On)
				{
					Close();
					Open(train, want);
				}
			}
			else if (On != Line.None)
			{
				sinceHeld += dt;
				if (sinceHeld > Tail) Close();
			}
			if (On == Line.None) return;
			int n = Listen(dt);
			if (n > 0) Say(n);
			Place(train);
		}

		/// <summary>Called every frame whether or not the cab is live: shuts a line nobody has been holding (the buttons aren't
		/// looked at while the pause panel is up).</summary>
		internal static void Watch()
		{
			if (On != Line.None && unchecked(Environment.TickCount - lastHeld) > Lost * 1000.0) Close();
		}

		// ---- the microphone ----

		private static AudioCapture mic;
		private static string micName, micFor;
		private static bool opening;
		/// <summary>The line was opened with no microphone, and you haven't been told yet.</summary>
		private static bool unheard;
		private static short[] store = new short[Rate / 2];
		private static readonly object gate = new object();

		private static readonly object asking = new object();

		/// <summary>The recording devices there are now, and Windows' default one. (Asked of OpenAL itself: OpenTK's
		/// AudioCapture keeps the list it made when the game started, so a microphone plugged in since was never found:
		/// DESIGN §17.44.)</summary>
		internal static List<string> Devices(out string standard)
		{
			List<string> found = new List<string>();
			standard = null;
			try
			{
				lock (asking)
				{
					IList<string> there = Alc.GetString(IntPtr.Zero, AlcGetStringList.CaptureDeviceSpecifier);
					if (there != null)
					{
						foreach (string s in there)
						{
							if (!string.IsNullOrEmpty(s) && !found.Contains(s)) found.Add(s);
						}
					}
					if (found.Count > 0) standard = Alc.GetString(IntPtr.Zero, AlcGetString.CaptureDefaultDeviceSpecifier); // (it goes by the list just made)
				}
			}
			catch (Exception ex)
			{
				Program.FileSystem.AppendToLogFile("VR: PA: no list of microphones: " + ex.Message);
			}
			return found;
		}

		private static readonly string[] HeadsetMics = { "Oculus Virtual", "Virtual Desktop Audio", "Steam Streaming Microphone", "Headset Microphone" };

		/// <summary>The device to use: the one asked for; automatic: Windows' default if that is a headset's own microphone, else
		/// a headset's own if there is one (Quest Link's is "Headset Microphone (Oculus Virtual Audio Device)"), else Windows'
		/// default. Null: none (off).</summary>
		internal static string Choose(List<string> devices, string wanted, string standard)
		{
			if (string.Equals(wanted, "off", StringComparison.OrdinalIgnoreCase)) return null;
			if (!string.IsNullOrEmpty(wanted))
			{
				string named = devices.Find(d => d.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0);
				if (named != null) return named;
			}
			if (!string.IsNullOrEmpty(standard) && Array.Exists(HeadsetMics, k => standard.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)) return standard;
			foreach (string kind in HeadsetMics)
			{
				string own = devices.Find(d => d.IndexOf(kind, StringComparison.OrdinalIgnoreCase) >= 0);
				if (own != null) return own;
			}
			return string.IsNullOrEmpty(standard) ? (devices.Count > 0 ? devices[0] : null) : standard;
		}

		/// <summary>Gets the microphone ready (not running) ahead of the first call: opening one takes a while, so it's done
		/// off to the side. Called when a train with a talk button is loaded, and when the setting changes.</summary>
		internal static void Prepare()
		{
			if (Fake || VrSelfTest.Requested && !ForReal) { Fake = true; return; }
			lock (gate)
			{
				if (opening || mic != null && micFor == Microphone) return;
				opening = true;
				Problem = null; // what was wrong before may not be now
			}
			string wanted = Microphone;
			ThreadPool.QueueUserWorkItem(_ =>
			{
				AudioCapture made = null;
				string name = null, problem = null;
				try
				{
					name = Choose(Devices(out string standard), wanted, standard);
					if (name == null) problem = string.Equals(wanted, "off", StringComparison.OrdinalIgnoreCase) ? "the microphone is off in Settings" : "there is no microphone";
					else made = new AudioCapture(name, Rate, ALFormat.Mono16, Rate);
				}
				catch (Exception ex)
				{
					problem = "the microphone " + name + " couldn't be opened (" + ex.Message + ")";
				}
				AudioCapture old;
				lock (gate)
				{
					old = mic;
					mic = made;
					micName = name;
					micFor = wanted;
					Problem = problem;
					opening = false;
				}
				try { old?.Dispose(); } catch { }
				Program.FileSystem.AppendToLogFile("VR: PA: " + (problem ?? "microphone ready: " + name) + ".");
				if (wanted != Microphone) Prepare(); // the setting was changed meanwhile
			});
		}

		/// <summary>For the self-test: the real microphone that would be used can be opened as the PA opens it. It is closed
		/// again without being started: nothing is recorded. Null if it's fine, else what's wrong.</summary>
		internal static string TryOpening(out bool none)
		{
			none = false;
			try
			{
				string name = Choose(Devices(out string standard), "", standard);
				none = name == null;
				if (none) return null;
				using (AudioCapture c = new AudioCapture(name, Rate, ALFormat.Mono16, Rate)) return c.IsRunning ? "it runs before it's started" : null;
			}
			catch (Exception ex)
			{
				return ex.Message;
			}
		}

		/// <summary>The next (or previous) microphone, for the settings page: automatic, each device, off.</summary>
		internal static void StepMicrophone(int d)
		{
			List<string> choices = new List<string> { "" };
			choices.AddRange(Devices(out _));
			choices.Add("off");
			int now = choices.FindIndex(c => string.Equals(c, Microphone, StringComparison.OrdinalIgnoreCase));
			Microphone = choices[Math.Max(0, Math.Min(choices.Count - 1, Math.Max(0, now) + d))];
			if (On == Line.None) Prepare();
		}

		/// <summary>The setting, short enough for its row.</summary>
		internal static string MicrophoneText
		{
			get
			{
				if (Microphone.Length == 0) return "Automatic";
				if (string.Equals(Microphone, "off", StringComparison.OrdinalIgnoreCase)) return "Off";
				string s = Microphone.StartsWith("OpenAL Soft on ", StringComparison.OrdinalIgnoreCase) ? Microphone.Substring(15) : Microphone;
				return s.Length > 17 ? s.Substring(0, 16) + "…" : s;
			}
		}

		// ---- opening and shutting the line ----

		private static void Open(TrainBase train, Line line)
		{
			On = line;
			Calls++;
			voice.Clear();
			Level = 0.0;
			fakeDue = 0.0;
			quietFor = 0.0;
			reopened = false;
			if (!Fake)
			{
				lock (gate)
				{
					try
					{
						mic?.Start();
					}
					catch (Exception ex)
					{
						Problem = "the microphone " + micName + " wouldn't start (" + ex.Message + ")";
					}
				}
				if (mic == null || micFor != Microphone)
				{
					Prepare(); // (it may have been plugged in since)
					unheard = mic == null;
				}
			}
			// OpenAL keeps the first error until somebody reads it, and the game leaves some behind: with more sounds than the
			// sound card plays, those of far cars are taken away and still spoken to, every frame a train stands. Taken for
			// our own, one left the PA without a speaker at every stop but the first (DESIGN §17.44).
			AL.GetError();
			foreach (Speaker s in Where(train, line))
			{
				s.Source = AL.GenSource();
				if (AL.GetError() != ALError.NoError || s.Source == 0)
				{
					if (s.Source != 0) AL.DeleteSource(s.Source);
					break; // the sound card is full: the ones there are will do
				}
				speakers.Add(s);
			}
			Program.FileSystem.AppendToLogFile("VR: " + (line == Line.PA ? "PA" : "crew intercom") + " open: " + speakers.Count + " speaker(s)" +
				(Fake ? " (a test tone)" : mic != null ? ", " + micName : ", but " + (Problem ?? "the microphone isn't ready yet")) + ".");
			if (speakers.Count == 0) VrNotice.Show("PA: no speaker could be opened");
		}

		internal static void Close()
		{
			if (On == Line.None) return;
			Line was = On;
			On = Line.None;
			if (!Fake)
			{
				lock (gate)
				{
					try
					{
						if (mic != null && mic.IsRunning)
						{
							mic.Stop();
							// what it still holds isn't for the next call
							for (int left = mic.AvailableSamples; left > 0; left = mic.AvailableSamples) mic.ReadSamples(store, Math.Min(left, store.Length));
						}
					}
					catch { }
				}
			}
			foreach (Speaker s in speakers)
			{
				AL.SourceStop(s.Source);
				AL.Source(s.Source, ALSourcei.Buffer, 0);
				AL.DeleteSource(s.Source);
				foreach (KeyValuePair<int, int> b in s.Queued) AL.DeleteBuffer(b.Key);
				s.Queued.Clear();
			}
			speakers.Clear();
			AL.GetError();
			Program.FileSystem.AppendToLogFile("VR: " + (was == Line.PA ? "PA" : "crew intercom") + " shut.");
		}

		/// <summary>The speakers of a line, the nearest first: two in each car's ceiling, or one in each cab.</summary>
		private static List<Speaker> Where(TrainBase train, Line line)
		{
			List<Speaker> all = new List<Speaker>();
			int own = VrConductor.Active ? VrConductor.Car : train.DriverCar;
			for (int i = 0; i < train.Cars.Length; i++)
			{
				CarBase car = train.Cars[i];
				if (line == Line.PA)
				{
					double along = 0.25 * Math.Max(4.0, car.Length);
					all.Add(new Speaker { Car = car, CarIndex = i, At = new Vector3(0.0, Ceiling, along) });
					all.Add(new Speaker { Car = car, CarIndex = i, At = new Vector3(0.0, Ceiling, -along) });
				}
				else if (i == own || i == 0 || i == train.Cars.Length - 1)
				{
					double end = i == train.Cars.Length - 1 && i != 0 ? -1.0 : 1.0;
					Vector3 at = i == VrConductor.Car && VrConductor.Active && VrConductor.Twin != null ? VrConductor.Twin.Keyhole
						: i == train.DriverCar ? car.Driver : new Vector3(0.0, 2.6, end * (0.5 * car.Length - 1.0));
					all.Add(new Speaker { Car = car, CarIndex = i, At = at, Own = i == own });
				}
			}
			Vector3 ear = Program.Renderer.Camera.AbsolutePosition;
			all.Sort((a, b) => (VrWalk.FromCar(a.Car, a.At) - ear).NormSquared().CompareTo((VrWalk.FromCar(b.Car, b.At) - ear).NormSquared()));
			if (all.Count > MostSpeakers) all.RemoveRange(MostSpeakers, all.Count - MostSpeakers);
			return all;
		}

		/// <summary>How loud a speaker is this far from you (metres).</summary>
		internal static double Loudness(double distance, bool sameCar, bool ownCabOnCrewLine) =>
			Volume * Math.Min(1.0, Near / Math.Max(0.1, distance)) * (sameCar ? 1.0 : ThroughEnds) * (ownCabOnCrewLine ? OwnCab : 1.0);

		private static void Place(TrainBase train)
		{
			Vector3 ear = VrRenderer.Heard ? VrRenderer.EarAt : Program.Renderer.Camera.AbsolutePosition; // as Sounds.Update has it
			// You and the speakers ride the same train: without the listener's speed they'd change pitch with the train's, and
			// run dry or fall behind (DESIGN §17.44).
			AL.GetListener(ALListener3f.Velocity, out float vx, out float vy, out float vz);
			foreach (Speaker s in speakers)
			{
				Vector3 d = VrWalk.FromCar(s.Car, s.At) - ear;
				double gain = Program.Sounds.GlobalMute ? 0.0 : Loudness(d.Norm(), s.CarIndex == train.CameraCar, s.Own) * (Fake ? 0.05 : 1.0); // (a test tone needn't be loud)
				s.Louder = Math.Max(1.0, gain);
				AL.Source(s.Source, ALSource3f.Position, (float)d.X, (float)d.Y, (float)d.Z);
				AL.Source(s.Source, ALSource3f.Velocity, vx, vy, vz);
				AL.Source(s.Source, ALSourcef.Gain, (float)Math.Min(1.0, gain));
			}
		}

		// ---- from the microphone to the speakers ----

		/// <summary>Reads what the microphone has into the store. The number of samples.</summary>
		private static int Listen(double dt)
		{
			if (Fake)
			{
				fakeDue += Math.Min(dt, 0.1) * Rate;
				int n = Math.Min(store.Length, (int)fakeDue);
				fakeDue -= n;
				for (int i = 0; i < n; i++)
				{
					store[i] = (short)(3000.0 * Math.Sin(fakePhase));
					fakePhase += 2.0 * Math.PI * FakeTone / Rate;
				}
				return n;
			}
			lock (gate)
			{
				if (mic == null) return 0;
				try
				{
					if (!mic.IsRunning) mic.Start(); // it became ready while the button was held
					int n = Math.Min(mic.AvailableSamples, store.Length);
					if (n > 0) mic.ReadSamples(store, n);
					if (Gone(n, dt)) TryAgain();
					return n;
				}
				catch (Exception ex)
				{
					if (Problem == null)
					{
						Problem = "the microphone " + micName + " stopped (" + ex.Message + ")";
						Program.FileSystem.AppendToLogFile("VR: PA: " + Problem + ".");
					}
					return 0;
				}
			}
		}

		/// <summary>A microphone that gives nothing at all for this long while a line is open has been unplugged, or its
		/// headset switched off (seconds): OpenAL doesn't say so.</summary>
		internal const double QuietTooLong = 2.0;
		private static double quietFor;
		private static bool reopened;

		/// <summary>Has the microphone gone? n: the samples it gave this frame.</summary>
		internal static bool Gone(int n, double dt)
		{
			quietFor = n > 0 ? 0.0 : quietFor + Math.Min(dt, 0.1);
			return quietFor > QuietTooLong;
		}

		/// <summary>The microphone has gone quiet: say so, and look for one again (once a call).</summary>
		private static void TryAgain()
		{
			quietFor = 0.0;
			if (reopened) return;
			reopened = true;
			AudioCapture dead = mic;
			mic = null;
			VrNotice.Show("PA: the microphone gives no sound.\nIs it plugged in and switched on?");
			Program.FileSystem.AppendToLogFile("VR: PA: " + micName + " gives no samples; looking for a microphone again.");
			ThreadPool.QueueUserWorkItem(_ => { try { dead?.Dispose(); } catch { } });
			Prepare();
		}

		private static short[] Louder(short[] said, double by)
		{
			if (by <= 1.001) return said;
			short[] more = new short[said.Length];
			for (int i = 0; i < said.Length; i++) more[i] = (short)Math.Max(-32768.0, Math.Min(32767.0, said[i] * by));
			return more;
		}

		// for the self-test: speakers that ran dry, and pieces left out because one had fallen behind
		internal static int RanDry, LeftOut;

		private static void Say(int n)
		{
			short[] said = new short[n];
			Level = voice.Through(store, said, n);
			foreach (Speaker s in speakers)
			{
				AL.GetSource(s.Source, ALGetSourcei.BuffersProcessed, out int done);
				for (; done > 0 && s.Queued.Count > 0; done--)
				{
					int b = AL.SourceUnqueueBuffer(s.Source);
					KeyValuePair<int, int> first = s.Queued.Dequeue();
					s.Behind -= first.Value;
					AL.DeleteBuffer(b);
				}
				if (s.Behind > MostBehind * Rate)
				{
					LeftOut++;
					continue; // it has fallen behind: leave this bit out
				}
				bool playing = AL.GetSourceState(s.Source) == ALSourceState.Playing;
				if (!playing && s.Queued.Count == 0)
				{
					RanDry++;
					Queue(s, new short[(int)(Ahead * Rate)]); // a little silence first, so the next bit is there in time
				}
				Queue(s, Louder(said, s.Louder));
				if (!playing) AL.SourcePlay(s.Source);
			}
		}

		private static void Queue(Speaker s, short[] samples)
		{
			int b = AL.GenBuffer();
			AL.BufferData(b, ALFormat.Mono16, samples, samples.Length * 2, Rate);
			AL.SourceQueueBuffer(s.Source, b);
			s.Queued.Enqueue(new KeyValuePair<int, int>(b, samples.Length));
			s.Behind += samples.Length;
		}

		/// <summary>Speakers playing now, and the longest any is behind (seconds), for the self-test.</summary>
		internal static int Playing(out double behind)
		{
			int n = 0;
			behind = 0.0;
			foreach (Speaker s in speakers)
			{
				if (AL.GetSourceState(s.Source) == ALSourceState.Playing) n++;
				behind = Math.Max(behind, s.Behind / (double)Rate);
			}
			return n;
		}

		/// <summary>For the self-test: the speakers of the open line are inside their cars, and which cars those are.</summary>
		internal static bool InsideCars(out string where, out int cars)
		{
			List<string> seen = new List<string>();
			bool ok = speakers.Count > 0;
			foreach (Speaker s in speakers)
			{
				ok &= Math.Abs(s.At.X) < 1.6 && s.At.Y > 1.0 && s.At.Y < 3.6 && Math.Abs(s.At.Z) < 0.5 * s.Car.Length + 0.5;
				string car = (s.CarIndex + 1).ToString(CultureInfo.InvariantCulture);
				if (!seen.Contains(car)) seen.Add(car);
			}
			cars = seen.Count;
			where = "cars " + string.Join(" ", seen);
			return ok;
		}

		// ---- the PA's sound ----

		private static readonly Voice voice = new Voice();

		/// <summary>A PA's voice: a narrow band, one level, quiet between words, a little overdriven. The level is that of the
		/// last couple of seconds' speech, and what is well under it is held down: that's the room, or the PA itself coming back
		/// into the microphone from the headset's own speakers, which would echo round and round otherwise.</summary>
		internal sealed class Voice
		{
			private readonly Filter low1 = Filter.HighPass(300.0), low2 = Filter.HighPass(300.0), high1 = Filter.LowPass(3400.0), high2 = Filter.LowPass(3400.0);
			private double loud, speech, gain = 1.0;

			internal void Clear()
			{
				low1.Clear(); low2.Clear(); high1.Clear(); high2.Clear();
				loud = speech = 0.0;
				gain = 1.0;
			}

			/// <summary>Turns n samples of the microphone's into the speakers'. How loud they came out (RMS, 0 to 1).</summary>
			internal double Through(short[] from, short[] to, int n)
			{
				double up = 1.0 - Math.Exp(-1.0 / (0.005 * Rate)), down = 1.0 - Math.Exp(-1.0 / (0.080 * Rate)), fade = 1.0 - Math.Exp(-1.0 / (2.0 * Rate)), glide = 1.0 - Math.Exp(-1.0 / (0.020 * Rate));
				double sum = 0.0;
				for (int i = 0; i < n; i++)
				{
					double x = high2.Next(high1.Next(low2.Next(low1.Next(from[i] / 32768.0))));
					double a = Math.Abs(x);
					loud += (a - loud) * (a > loud ? up : down);
					speech += (loud - speech) * (loud > speech ? up : fade);
					// to one level, at most 10 times up; what's a quarter of the speech or less, or nearly silent, is held down
					double want = Math.Min(10.0, 0.45 / Math.Max(0.001, speech)) * Math.Min(1.0, Math.Max(0.1, loud / (0.25 * Math.Max(0.006, speech))));
					gain += (want - gain) * glide;
					double y = Math.Tanh(1.3 * x * gain) * 0.75;
					sum += y * y;
					to[i] = (short)(y * 32767.0);
				}
				return n > 0 ? Math.Sqrt(sum / n) : 0.0;
			}
		}

		/// <summary>A second-order low or high pass.</summary>
		private sealed class Filter
		{
			private double b0, b1, b2, a1, a2, x1, x2, y1, y2;

			internal static Filter LowPass(double hz) => Make(hz, false);
			internal static Filter HighPass(double hz) => Make(hz, true);

			private static Filter Make(double hz, bool high)
			{
				double w = 2.0 * Math.PI * hz / Rate, c = Math.Cos(w), alpha = Math.Sin(w) / (2.0 * 0.7071), a0 = 1.0 + alpha;
				double edge = high ? 1.0 + c : 1.0 - c;
				return new Filter { b0 = edge / 2.0 / a0, b1 = (high ? -edge : edge) / a0, b2 = edge / 2.0 / a0, a1 = -2.0 * c / a0, a2 = (1.0 - alpha) / a0 };
			}

			internal void Clear() => x1 = x2 = y1 = y2 = 0.0;

			internal double Next(double x)
			{
				double y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
				x2 = x1; x1 = x; y2 = y1; y1 = y;
				return y;
			}
		}

		/// <summary>Self-test: how loud a tone comes out of the PA, against how loud it went in (after it has settled).</summary>
		internal static double ToneThrough(double hz, double size)
		{
			Voice v = new Voice();
			short[] from = new short[Rate], to = new short[Rate];
			for (int i = 0; i < from.Length; i++) from[i] = (short)(size * 32767.0 * Math.Sin(2.0 * Math.PI * hz * i / Rate));
			v.Through(from, to, from.Length);
			double sum = 0.0;
			for (int i = Rate / 2; i < Rate; i++) sum += to[i] / 32768.0 * (to[i] / 32768.0);
			return Math.Sqrt(sum / (Rate / 2));
		}
	}
}
