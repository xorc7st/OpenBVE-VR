// OpenBVE VR: what ended the game without a word (DESIGN §17.44). Memory that runs out while a route loads: the graphics
// driver, and .NET itself, die of it before anybody can say so. And a crash inside a driver or another native library, which
// .NET reports to nobody. In the headset both dropped you out of the game with nothing to read; now both end at the start
// menu, which says why, and leave a report. The work is done on a thread of its own: the one that crashed is not to be trusted.
using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OpenBve.Graphics
{
	internal static class VrGuard
	{
		/// <summary>A route is being loaded: that's when the game asks for memory by the gigabyte.</summary>
		internal static volatile bool Loading;

		/// <summary>A load stops when the game could not have this much more (bytes): the graphics driver doesn't survive running out.</summary>
		private const long Least = 600 * 1048576L;

		private delegate int Filter(IntPtr pointers);
		[DllImport("kernel32.dll")] private static extern IntPtr SetUnhandledExceptionFilter(Filter filter);
		[DllImport("kernel32.dll")] private static extern IntPtr VirtualAlloc(IntPtr address, IntPtr size, uint type, uint protect);
		[DllImport("kernel32.dll")] private static extern bool VirtualFree(IntPtr address, IntPtr size, uint type);
		[DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint code);
		[DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool GetModuleHandleEx(uint flags, IntPtr address, out IntPtr module);
		[DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetModuleFileName(IntPtr module, StringBuilder name, int size);

		private static readonly AutoResetEvent wake = new AutoResetEvent(false);
		private static Filter ours, before; // (kept: Windows only has their addresses)
		private static Thread guard;
		private static uint crashCode;
		private static IntPtr crashAt;

		/// <summary>At the start of the program, when it's for the headset.</summary>
		internal static void Arm()
		{
			if (ours != null || !OpenTK.Configuration.RunningOnWindows) return;
			ours = Crashed;
			IntPtr was = SetUnhandledExceptionFilter(ours);
			if (was != IntPtr.Zero) before = Marshal.GetDelegateForFunctionPointer<Filter>(was);
			guard = new Thread(Watch) { IsBackground = true, Name = "VR guard", Priority = ThreadPriority.AboveNormal };
			guard.Start();
		}

		/// <summary>Self-test: is it there?</summary>
		internal static bool Armed => ours != null;

		/// <summary>Windows calls this, on the thread that crashed, when nobody dealt with a crash.</summary>
		private static int Crashed(IntPtr pointers)
		{
			IntPtr record = Marshal.ReadIntPtr(pointers);
			uint code = (uint)Marshal.ReadInt32(record);
			if (code != 0xE0434352 && Thread.CurrentThread != guard) // (that's one of .NET's own: CrashHandler hears of it)
			{
				if (crashCode == 0)
				{
					crashAt = Marshal.ReadIntPtr(record, 8 + IntPtr.Size);
					crashCode = code;
					wake.Set();
				}
				Thread.Sleep(20000); // (the guard ends the game long before)
			}
			return before?.Invoke(pointers) ?? 0;
		}

		private static void Watch()
		{
			int full = 0;
			while (true)
			{
				if (wake.WaitOne(Loading ? 100 : 1000))
				{
					string file = "";
					Thread look = new Thread(() => file = ModuleAt(crashAt)) { IsBackground = true };
					look.Start();
					look.Join(2000); // (the thread that crashed may hold a lock this needs)
					End("The game crashed" + (file.Length == 0 ? "" : " in " + file + (IsGraphics(file) ? ", the graphics card's driver" : "")) + ". A report is in " + Program.FileSystem.SettingsFolder, crashCode);
				}
				if (!Loading || Room())
				{
					full = 0;
				}
				else if (++full == 2)
				{
					End(NoMemory(), 1);
				}
			}
		}

		/// <summary>Could the game have a good deal more memory? Asking also makes Windows enlarge its page file, where it may.</summary>
		private static bool Room()
		{
			IntPtr m = VirtualAlloc(IntPtr.Zero, (IntPtr)Least, 0x3000, 4); // reserved and committed, never touched
			return m != IntPtr.Zero && VirtualFree(m, IntPtr.Zero, 0x8000);
		}

		private static string NoMemory()
		{
			double taken;
			using (Process p = Process.GetCurrentProcess()) taken = p.PrivateMemorySize64 / 1073741824.0;
			return string.Format(CultureInfo.InvariantCulture, "There isn't enough memory for this train and route: the game had taken {0:0.0} GB, and Windows has no more to give. Close other programs, or pick another train: the R32s and the R62a need the least", taken);
		}

		/// <summary>An error's words for a player: .NET's own for a lack of memory or a crash in a driver say nothing.</summary>
		internal static string Words(Exception ex)
		{
			for (Exception e = ex; e != null; e = e.InnerException)
			{
				if (e is OutOfMemoryException) return NoMemory();
				if (e is AccessViolationException || e is SEHException) return "it crashed in a driver or another library";
			}
			return ex.Message;
		}

		private static int taken;
		/// <summary>The program's own end and this both start the game again: only the first may (two games came up).</summary>
		private static bool First() => Interlocked.Exchange(ref taken, 1) == 0;

		/// <summary>For the program's own end: may it start the game again? Not when the guard is at it, which ends the process.</summary>
		internal static bool MayStartAgain()
		{
			if (First()) return true;
			Thread.Sleep(20000);
			return false;
		}

		/// <summary>The start menu again, with what happened; a report; and out.</summary>
		private static void End(string said, uint code)
		{
			if (!First())
			{
				if (crashCode == 0) return; // (memory: it's closing down anyway)
				Thread.Sleep(3000); // (time to start the new one)
				Terminate(code);
			}
			try
			{
				Program.FileSystem.AppendToLogFile("VR: " + said + ".");
				string args = Program.RestartArguments; // (it was about to start again anyway)
				// not when it's closing down: you chose to leave. Nor out of the start menu itself: that would go round and round
				if (args == null && !Leaving() && OpenBve.Loading.CurrentRouteFile != null) args = VrMenu.RestartAfter(said, null);
				if (args != null) VrMenu.StartAgain(args);
			}
			catch (Exception ex)
			{
				Program.FileSystem.AppendToLogFile("VR: could not start the game again: " + ex.Message);
			}
			Thread report = new Thread(() => CrashHandler.LogCrash(said + string.Format(CultureInfo.InvariantCulture, " (0x{0:X8} at 0x{1:X})", code, crashAt.ToInt64()))) { IsBackground = true };
			report.Start();
			report.Join(5000); // (it asks Windows this and that: not for ever)
			Terminate(code);
		}

		private static void Terminate(uint code)
		{
			using (Process p = Process.GetCurrentProcess()) TerminateProcess(p.Handle, code);
		}

		/// <summary>On its way out: a driver, or the headset's software, that crashes then must not bring the game back.</summary>
		private static bool Leaving()
		{
			try
			{
				return MainLoop.Quit != QuitMode.ContinueGame || Program.Renderer.GameWindow.IsExiting || !Program.Renderer.GameWindow.Exists;
			}
			catch
			{
				return true; // (the window is gone already)
			}
		}

		private static string ModuleAt(IntPtr address)
		{
			StringBuilder name = new StringBuilder(260);
			if (!GetModuleHandleEx(6, address, out IntPtr module) || GetModuleFileName(module, name, name.Capacity) == 0) return "";
			return System.IO.Path.GetFileName(name.ToString());
		}

		private static bool IsGraphics(string file)
		{
			file = file.ToLowerInvariant();
			return file.StartsWith("nvogl") || file.StartsWith("nvwgf") || file.StartsWith("ati") || file.StartsWith("amd") || file.StartsWith("ig") && file.Contains("icd") || file == "opengl32.dll" || file == "d3d11.dll";
		}

		[DllImport("kernel32.dll")] private static extern IntPtr CreateThread(IntPtr security, IntPtr stack, IntPtr start, IntPtr parameter, uint flags, IntPtr id);
		[DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")] private static extern void CopyMemory(IntPtr to, IntPtr from, IntPtr size);

		/// <summary>The stress test: crashes on purpose, as a driver would, on a thread of its own (1) or in a call the game made (2);
		/// as the game itself would, on another thread (3); or as a driver, while the game closes down (4).</summary>
		internal static void TestCrash(int how)
		{
			if (how == 4) MainLoop.Quit = QuitMode.QuitProgram;
			if (how == 1 || how == 4) CreateThread(IntPtr.Zero, IntPtr.Zero, (IntPtr)16, IntPtr.Zero, 0, IntPtr.Zero);
			else if (how == 2) CopyMemory((IntPtr)16, (IntPtr)16, (IntPtr)8);
			else
			{
				string nothing = null;
				new Thread(() => nothing.Trim()).Start();
			}
		}
	}
}
