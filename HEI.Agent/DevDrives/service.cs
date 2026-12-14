// /*
//     Copyright (C) 2026 Jeremy Collier
//     This file is part of VideoDuplicateFinder
//     VideoDuplicateFinder is free software: you can redistribute it and/or modify
//     it under the terms of the GNU Affero General Public License as published by
//     the Free Software Foundation, either version 3 of the License, or
//     (at your option) any later version.
//     VideoDuplicateFinder is distributed in the hope that it will be useful,
//     but WITHOUT ANY WARRANTY without even the implied warranty of
//     MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
//     GNU Affero General Public License for more details.
//     You should have received a copy of the GNU Affero General Public License
//     along with VideoDuplicateFinder.  If not, see <http://www.gnu.org/licenses/>.
// */
//
// The Dev Drives job's service program, HeiwardDevDrives.exe. compact.ps1 builds it from this file when the job is set up
// (as administrator), with Windows PowerShell's own compiler, into the job's folder. That compiler is C# 5, as for
// VhdNative.cs: no $"", no ?., no => members, no nameof, no "when" on a catch, no out var. hei.exe doesn't build it;
// HEI.Agent.Tests does, to keep it so.
//
// One service for each step of a run, a drive each (HeiwardDevDrives1, 2, ...), all of them this program: its step is
// its command line ("HeiwardDevDrives.exe" 2). Windows starts them only while a run is armed, and they do nothing then.
// As Windows shuts down or restarts, once everyone has signed out and before it stops its services, Windows tells each so
// (SERVICE_CONTROL_PRESHUTDOWN) and waits for it, as it does for its own updates: one after another, in the order
// compact.ps1 lists them at the end of PreshutdownOrder. Each runs compact.ps1 -Mode Shutdown -Step <its step> from its
// own folder, and tells Windows to keep waiting while that works, up to WaitMinutes.
//
// What the screen says meanwhile: with "Display highly detailed status messages" on (which compact.ps1 turns on only while
// a run is armed), Windows shows the name of the service it asks, as it asks it, and keeps showing it while it waits. So
// compact.ps1 names each step's service before Windows asks it: which drive, and about how long it takes. A service that
// renames itself while Windows waits for it changes nothing on the screen (tested on this job's first PC, 2026-12-14), so
// this program never does.
#pragma warning disable 1591

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace HeiDevDrives {
	public static class Service {
		/// <summary>How long Windows waits for a step as it shuts down, at most (its own default is 10 seconds). The run stops compacting well before.</summary>
		public const int WaitMinutes = 20;

		const int OwnProcess = 0x10, StateStopped = 1, StateStopPending = 3, StateRunning = 4;
		const int AcceptStop = 0x1, AcceptPreshutdown = 0x100;
		const int ControlStop = 1, ControlInterrogate = 4, ControlPreshutdown = 0xF;
		const int ErrorCallNotImplemented = 120;

		[StructLayout(LayoutKind.Sequential)]
		struct Status { public int Type; public int State; public int Accepted; public int ExitCode; public int SpecificExitCode; public int CheckPoint; public int WaitHint; }

		[StructLayout(LayoutKind.Sequential)]
		struct TableEntry { public IntPtr Name; public IntPtr Main; }

		delegate void MainFunction(int argc, IntPtr argv);
		delegate int HandlerFunction(int control, int eventType, IntPtr eventData, IntPtr context);

		[DllImport("advapi32.dll", SetLastError = true)]
		static extern bool StartServiceCtrlDispatcherW([In] TableEntry[] table);
		[DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
		static extern IntPtr RegisterServiceCtrlHandlerExW(string name, HandlerFunction handler, IntPtr context);
		[DllImport("advapi32.dll", SetLastError = true)]
		static extern bool SetServiceStatus(IntPtr handle, ref Status status);
		[DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
		static extern IntPtr OpenSCManagerW(string machine, string database, int access);
		[DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
		static extern IntPtr OpenServiceW(IntPtr manager, string name, int access);
		[DllImport("advapi32.dll", SetLastError = true)]
		static extern bool ChangeServiceConfig2W(IntPtr service, int level, ref int info);
		[DllImport("advapi32.dll", SetLastError = true)]
		static extern bool QueryServiceConfig2W(IntPtr service, int level, ref int info, int size, out int needed);
		[DllImport("advapi32.dll")]
		static extern bool CloseServiceHandle(IntPtr handle);
		[DllImport("kernel32.dll")]
		static extern IntPtr GetCurrentProcess();
		[DllImport("kernel32.dll")]
		static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

		// Kept for as long as the process lives: Windows calls them.
		static readonly MainFunction main = ServiceMain;
		static readonly HandlerFunction handler = Handler;
		static readonly object statusLock = new object();
		static readonly ManualResetEvent woken = new ManualResetEvent(false);
		static IntPtr statusHandle;
		static int checkPoint;
		static volatile bool shuttingDown;
		static string name = "HeiwardDevDrives1";
		static int step = 1;

		public static int Main(string[] args) {
			// Its step, from its command line: the first when there's none.
			int n;
			if (args.Length > 0 && int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out n) && n >= 1) step = n;
			var table = new TableEntry[2];
			// Its own process: Windows doesn't read the name, but it mustn't be null.
			table[0].Name = Marshal.StringToHGlobalUni("");
			table[0].Main = Marshal.GetFunctionPointerForDelegate(main);
			if (StartServiceCtrlDispatcherW(table)) return 0;
			Console.Error.WriteLine("This is Heiward's Dev Drives service: Windows starts it while the job waits for the next restart or shutdown, and nothing else does (" + Marshal.GetLastWin32Error() + ").");
			return 1;
		}

		static void ServiceMain(int argc, IntPtr argv) {
			if (argc > 0) name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv));
			statusHandle = RegisterServiceCtrlHandlerExW(name, handler, IntPtr.Zero);
			if (statusHandle == IntPtr.Zero) return;
			AskForTime();
			Report(StateRunning, AcceptStop | AcceptPreshutdown, 0);
			// Nothing to do until Windows shuts down: its memory back meanwhile.
			SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
			woken.WaitOne();
			if (shuttingDown) RunJob();
			Report(StateStopped, 0, 0);
		}

		static int Handler(int control, int eventType, IntPtr eventData, IntPtr context) {
			switch (control) {
				case ControlPreshutdown:
					shuttingDown = true;
					Report(StateStopPending, 0, 60000);
					woken.Set();
					return 0;
				case ControlStop:
					Report(StateStopPending, 0, 10000);
					woken.Set();
					return 0;
				case ControlInterrogate:
					return 0;
				default:
					return ErrorCallNotImplemented;
			}
		}

		static void Report(int state, int accepted, int waitHint) {
			lock (statusLock) {
				var s = new Status();
				s.Type = OwnProcess;
				s.State = state;
				s.Accepted = accepted;
				s.WaitHint = waitHint;
				s.CheckPoint = state == StateStopPending ? ++checkPoint : 0;
				SetServiceStatus(statusHandle, ref s);
			}
		}

		/// <summary>Asks Windows to wait for it as it shuts down, up to <see cref="WaitMinutes"/>: else it waits 10 seconds.</summary>
		static void AskForTime() {
			IntPtr manager = OpenSCManagerW(null, null, 0x1 /* SC_MANAGER_CONNECT */);
			if (manager == IntPtr.Zero) { Log("couldn't ask Windows to wait for a run: " + Marshal.GetLastWin32Error()); return; }
			try {
				IntPtr service = OpenServiceW(manager, name, 0x2 /* SERVICE_CHANGE_CONFIG */);
				if (service == IntPtr.Zero) { Log("couldn't ask Windows to wait for a run: " + Marshal.GetLastWin32Error()); return; }
				try {
					int ms = WaitMinutes * 60 * 1000;
					if (!ChangeServiceConfig2W(service, 7 /* SERVICE_CONFIG_PRESHUTDOWN_INFO */, ref ms)) Log("couldn't ask Windows to wait for a run: " + Marshal.GetLastWin32Error());
				}
				finally { CloseServiceHandle(service); }
			}
			finally { CloseServiceHandle(manager); }
		}

		/// <summary>How long Windows waits for it as it shuts down, in minutes, as Windows says now; 0 when it won't say.</summary>
		static int GrantedMinutes() {
			IntPtr manager = OpenSCManagerW(null, null, 0x1 /* SC_MANAGER_CONNECT */);
			if (manager == IntPtr.Zero) return 0;
			try {
				IntPtr service = OpenServiceW(manager, name, 0x1 /* SERVICE_QUERY_CONFIG */);
				if (service == IntPtr.Zero) return 0;
				try {
					int ms = 0, needed;
					return QueryServiceConfig2W(service, 7 /* SERVICE_CONFIG_PRESHUTDOWN_INFO */, ref ms, 4, out needed) ? ms / 60000 : 0;
				}
				finally { CloseServiceHandle(service); }
			}
			finally { CloseServiceHandle(manager); }
		}

		/// <summary>
		/// compact.ps1 -Mode Shutdown -Step <see cref="step"/>, from this program's folder, with Windows waiting: until it's
		/// done, or out of time. Not at all unless Windows waits as long as asked: cut short, a run could leave a drive
		/// detached until Windows starts.
		/// </summary>
		static void RunJob() {
			int granted = GrantedMinutes();
			if (granted < WaitMinutes) { Log("Windows waits " + granted + " minutes for it as it shuts down, not " + WaitMinutes + ": no run now, the next start of Windows has it"); return; }
			string folder = AppDomain.CurrentDomain.BaseDirectory;
			string ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
			DateTime until = DateTime.UtcNow.AddMinutes(WaitMinutes - 1);
			try {
				var psi = new ProcessStartInfo(ps, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + Path.Combine(folder, "compact.ps1") + "\" -Mode Shutdown -Step " + step.ToString(CultureInfo.InvariantCulture));
				psi.UseShellExecute = false;
				psi.CreateNoWindow = true;
				psi.WorkingDirectory = folder;
				using (Process p = Process.Start(psi)) {
					while (!p.WaitForExit(2000)) {
						if (DateTime.UtcNow > until) { Log("the run went on past " + (WaitMinutes - 1) + " minutes: Windows goes on shutting down"); return; }
						Report(StateStopPending, 0, 60000);
					}
					if (p.ExitCode != 0) Log("the run as Windows shut down ended with exit " + p.ExitCode);
				}
			}
			catch (Exception e) { Log("couldn't start the run as Windows shut down: " + e.Message); }
		}

		/// <summary>A line in the job's log, beside compact.ps1's own.</summary>
		static void Log(string line) {
			try {
				string at = DateTime.UtcNow.ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'Z'", CultureInfo.InvariantCulture);
				File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "log.txt"), at + " [Service " + step.ToString(CultureInfo.InvariantCulture) + "] " + line + "\r\n", new UTF8Encoding(false));
			}
			catch (Exception) { }
		}
	}
}
