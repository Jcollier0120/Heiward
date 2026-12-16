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

using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace HEI.Agent {
	/// <summary>
	/// Two per-user Task Scheduler tasks (no admin rights), both only while the user is logged on,
	/// least privilege, low priority, one instance at a time:
	/// <list type="bullet">
	/// <item><see cref="ScanTask"/>: a scan every <see cref="AgentConfig.ScanEveryMinutes"/> minutes, catching
	/// up after the PC was off. On battery it runs only if allowed, and the scan itself steps aside in
	/// Battery Saver or below <see cref="AgentConfig.MinBatteryPercent"/>.</item>
	/// <item><see cref="OpenTask"/>, the Store version's: at sign-in, starts the review page, which stays up; and opens
	/// it in a window of its own, at most once a day and only when something waits for review (<see cref="AgentConfig.OpenPageAtSignIn"/>).
	/// Never at a manor: Manor's page lists what waits (<see cref="ReviewWaiting"/>). The copy from GitHub does the same
	/// from Windows' Startup apps instead (<see cref="Startup"/>), where it can be seen and turned off.</item>
	/// </list>
	/// Both run through conhost --headless: the console app gets its console, the user no window.
	/// </summary>
	static class Scheduler {
		/// <summary>
		/// This account's folder in Task Scheduler, \Heiward (&lt;account&gt;), as Manor and the Steward's kit name each
		/// program's (<see cref="Account"/>). Task Scheduler's names are the PC's, not each account's: with one folder for
		/// every account, two accounts of a PC had one Heiward\Scan between them, and the second one's install was refused.
		/// Each account makes its own folder. Older Heiwards' names (<see cref="OldNames"/>) are moved off (<see cref="DropOld"/>).
		/// </summary>
		public static readonly string Folder = $@"\Heiward ({Account(Environment.GetEnvironmentVariable("USERPROFILE"), Environment.GetEnvironmentVariable("USERNAME"))})";

		/// <summary>
		/// The account a folder is named for: its profile folder's name, which renaming the account doesn't change, else the
		/// user's name, else "user", with what a task's name can't hold as _. Manor and the Steward's kit name it the same way,
		/// so all three find one account's folder.
		/// </summary>
		internal static string Account(string? profile, string? userName) {
			string path = (profile ?? "").TrimEnd('\\', '/');
			int cut = path.LastIndexOfAny(['\\', '/']);
			string name = cut >= 0 ? path[(cut + 1)..] : path.Length >= 2 && path[1] == ':' && char.IsAsciiLetter(path[0]) ? path[2..] : path;
			if (name.Length == 0) name = userName ?? "";
			return Regex.Replace(name.Length > 0 ? name : "user", @"[\\/:*?""<>|]", "_");
		}

		const string Scan = "Scan", Open = "Open review page", Uninstall = "Uninstall", RemoveKeys = "Remove GitHub copy";
		static readonly string[] Tasks = [Scan, Open, Uninstall, RemoveKeys];

		public static string ScanTask => Folder + @"\" + Scan;
		public static string OpenTask => Folder + @"\" + Open;
		/// <summary>One run of the uninstall, which <see cref="Installer.Uninstall"/> hands over to Task Scheduler.</summary>
		public static string UninstallTask => Folder + @"\" + Uninstall;
		/// <summary>One run of reg.exe for the Store version, which removes a GitHub copy (<see cref="Installer.RemoveGitHubCopy"/>).</summary>
		public static string RemoveKeysTask => Folder + @"\" + RemoveKeys;

		/// <summary>
		/// The names Heiward gave <paramref name="task"/> before 1.9.72: in one Heiward folder for every account, or, where
		/// another account held that name, in a folder inside it named after the user.
		/// </summary>
		internal static string[] OldNames(string task) => [$@"\Heiward\{task}", $@"\Heiward\{Environment.UserName}\{task}"];

		/// <summary>This user's SID, as Task Scheduler keeps a task's principal; null when Windows won't say.</summary>
		static readonly Lazy<string?> Sid = new(() => {
			try { return WindowsIdentity.GetCurrent().User?.Value; }
			catch (Exception e) when (e is SecurityException or UnauthorizedAccessException) { return null; }
		});

		/// <summary>
		/// Whether a task's XML (schtasks /Query /XML) is this user's: the user it runs as, its principal, which Task Scheduler
		/// keeps as a SID (or a name), is <paramref name="sid"/> or <paramref name="user"/>; without one, its author is.
		/// </summary>
		internal static bool Owned(string xml, string? sid, string user) {
			Match principal = Regex.Match(xml, @"<Principal\b.*?</Principal>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
			Match m = Regex.Match(principal.Value, @"<UserId>\s*([^<]+?)\s*</UserId>", RegexOptions.IgnoreCase);
			if (!m.Success && !principal.Value.Contains("<GroupId>", StringComparison.OrdinalIgnoreCase))
				m = Regex.Match(xml, @"<Author>\s*([^<]+?)\s*</Author>", RegexOptions.IgnoreCase);
			if (!m.Success) return false;
			string owner = m.Groups[1].Value;
			if (owner.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)) return sid != null && owner.Equals(sid, StringComparison.OrdinalIgnoreCase);
			static string Name(string u) => u[(u.LastIndexOf('\\') + 1)..];
			return owner.Equals(user, StringComparison.OrdinalIgnoreCase)
				|| (!owner.Contains('\\') || !user.Contains('\\')) && Name(owner).Equals(Name(user), StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>Whether the task is there and this account's own (<see cref="Owned"/>).</summary>
		internal static bool IsOwn(string name, Func<string[], (int, string)>? run = null) {
			(int code, string xml) = (run ?? Run)(["/Query", "/TN", name, "/XML"]);
			return code == 0 && Owned(xml, Sid.Value, Environment.UserDomainName + @"\" + Environment.UserName);
		}

		/// <summary>
		/// Moves this account off the older names (<see cref="OldNames"/>), once its tasks are there under their own, and at
		/// uninstall: deletes each task of an old name that is this account's, ending its scan first. Another account's
		/// stays, even where Task Scheduler would let this one delete it: it's that account's Heiward. A name with no task
		/// is nothing to do. The other tasks' runs are short and are left to finish: one may be what started this page or
		/// runs this uninstall. Task Scheduler leaves the old folders, empty.
		/// </summary>
		/// <returns>The old names whose task went.</returns>
		public static List<string> DropOld(Func<string[], (int, string)>? run = null) {
			run ??= Run;
			var dropped = new List<string>();
			foreach (string task in Tasks)
				foreach (string old in OldNames(task)) {
					try {
						if (!IsOwn(old, run)) continue;
						if (task == Scan) run(["/End", "/TN", old]);
						if (run(["/Delete", "/TN", old, "/F"]).Item1 == 0) dropped.Add(old);
					}
					catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) {
						AgentPaths.AppendLog($"Task Scheduler's {old} stays for now: {e.Message}");
					}
				}
			if (dropped.Count > 0) AgentPaths.AppendLog("moved to " + Folder + ": " + string.Join(", ", dropped));
			return dropped;
		}

		/// <summary>Whether this account has a task of an older name (<see cref="OldNames"/>) for the scan or the sign-in, still to move.</summary>
		public static bool HasOld(Func<string[], (int, string)>? run = null) =>
			OldNames(Open).Concat(OldNames(Scan)).Any(old => IsOwn(old, run));

		/// <summary>
		/// The uninstall's: this account's tasks, and those of the older names that are its own (<see cref="DropOld"/>). The
		/// uninstall task's too: what ran this uninstall, if anything did, runs on regardless.
		/// </summary>
		public static void RemoveAll(Func<string[], (int, string)>? run = null) {
			run ??= Run;
			foreach (string task in Tasks) run(["/Delete", "/TN", Folder + @"\" + task, "/F"]);
			DropOld(run);
		}

		static string Conhost => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "conhost.exe");
		static string Reg => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "reg.exe");
		static string Schtasks => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe");
		static string Cmd => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");

		static string X(string s) => SecurityElement.Escape(s)!;

		/// <param name="removeWhenGone">The Store version: <paramref name="agentExe"/> is the "hei" alias (<see cref="StorePackage.Alias"/>).</param>
		public static string ScanXml(AgentConfig cfg, string agentExe, bool removeWhenGone = false) {
			int every = Math.Max(15, cfg.ScanEveryMinutes);
			DateTime start = DateTime.Now.AddMinutes(10);
			string battery = (!cfg.ScanOnBattery).ToString().ToLowerInvariant();
			return Task(
				"Looks for likely duplicate photos and videos and lists them for review. Deletes nothing on its own.",
				$"""
				    <TimeTrigger>
				      <StartBoundary>{start:yyyy-MM-ddTHH:mm:ss}</StartBoundary>
				      <Repetition><Interval>PT{every}M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>
				    </TimeTrigger>
				""",
				$"""
				    <DisallowStartIfOnBatteries>{battery}</DisallowStartIfOnBatteries>
				    <StopIfGoingOnBatteries>{battery}</StopIfGoingOnBatteries>
				    <ExecutionTimeLimit>PT4H</ExecutionTimeLimit>
				""",
				Action(ScanTask, agentExe, "scan --notify --scheduled", removeWhenGone));
		}

		/// <param name="openBrowser"><see cref="AgentConfig.OpenPageAtSignIn"/>: also open the browser, once a day, when something waits for review.</param>
		public static string OpenXml(string agentExe, bool openBrowser = true, bool removeWhenGone = false) => Task(
			openBrowser
				? "Starts Heiward's review page at sign-in, and opens it once a day when something waits for review."
				: "Starts Heiward's review page at sign-in.",
			$"""
			    <LogonTrigger>
			      <UserId>{X(Environment.UserDomainName + "\\" + Environment.UserName)}</UserId>
			      <Delay>PT1M</Delay>
			    </LogonTrigger>
			""",
			"""
			    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
			    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
			    <ExecutionTimeLimit>PT10M</ExecutionTimeLimit>
			""",
			Action(OpenTask, agentExe, openBrowser ? "open --if-pending --once-a-day" : "open --no-browser", removeWhenGone));

		/// <summary>
		/// <c>hei uninstall</c>, run once by <see cref="RunNow"/>: Task Scheduler starts it outside the package
		/// environment of whatever started the uninstall. Through conhost --headless, as every other task: no window
		/// (before, an empty console window stood open while it ran). Should it fail, it says so in a message box.
		/// </summary>
		public static string UninstallXml(string agentExe, bool purge) => Task(
			"Uninstalls Heiward, as Settings > Apps asked.",
			"",
			"""
			    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
			    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
			    <ExecutionTimeLimit>PT10M</ExecutionTimeLimit>
			""",
			Action(UninstallTask, agentExe, purge ? "uninstall --purge" : "uninstall", removeWhenGone: false));

		/// <summary>
		/// Deletes the HKCU <paramref name="keys"/> with reg.exe, then the task itself, run once by <see cref="RunNow"/>:
		/// Task Scheduler starts it outside the package, where the user's keys are.
		/// </summary>
		public static string DeleteKeysXml(IEnumerable<string> keys, IEnumerable<(string Key, string Value)>? values = null) => Task(
			"Removes the registry entries of the copy of Heiward from GitHub, which the Microsoft Store version replaces.",
			"",
			"""
			    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
			    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
			    <ExecutionTimeLimit>PT5M</ExecutionTimeLimit>
			""",
			DeleteKeysAction(keys, values));

		/// <summary>cmd's quotes around it all: a command that starts with a quote loses its first and last one.</summary>
		internal static string DeleteKeysAction(IEnumerable<string> keys, IEnumerable<(string Key, string Value)>? values = null) =>
			$"--headless \"{Cmd}\" /d /c \"{string.Concat(keys.Select(k => $"\"{Reg}\" delete \"HKCU\\{k}\" /f >nul 2>&1 & "))}" +
			$"{string.Concat((values ?? []).Select(v => $"\"{Reg}\" delete \"HKCU\\{v.Key}\" /v \"{v.Value}\" /f >nul 2>&1 & "))}\"{Schtasks}\" /Delete /TN \"{RemoveKeysTask}\" /F >nul\"";

		/// <summary>
		/// What conhost --headless runs. Uninstalling the Store version removes the alias and runs none of
		/// Heiward's code, so there the task checks for the alias first, and deletes itself once it's gone
		/// rather than failing at every trigger.
		/// </summary>
		internal static string Action(string task, string agentExe, string args, bool removeWhenGone) => !removeWhenGone
			? $"--headless \"{agentExe}\" {args}"
			: $"--headless \"{Cmd}\" /d /c if exist \"{agentExe}\" (\"{agentExe}\" {args}) else \"{Schtasks}\" /Delete /TN \"{task}\" /F";

		/// <param name="command">What the task runs: conhost --headless, unless it should have a window.</param>
		static string Task(string description, string trigger, string power, string action, string? command = null) => $"""
			<?xml version="1.0" encoding="UTF-16"?>
			<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
			  <RegistrationInfo><Description>{X(description)}</Description></RegistrationInfo>
			  <Triggers>
			{trigger}  </Triggers>
			  <Principals>
			    <Principal id="Author">
			      <LogonType>InteractiveToken</LogonType>
			      <RunLevel>LeastPrivilege</RunLevel>
			    </Principal>
			  </Principals>
			  <Settings>
			    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
			{power}    <StartWhenAvailable>true</StartWhenAvailable>
			    <Priority>7</Priority>
			  </Settings>
			  <Actions Context="Author">
			    <Exec>
			      <Command>{X(command ?? Conhost)}</Command>
			      <Arguments>{X(action)}</Arguments>
			    </Exec>
			  </Actions>
			</Task>
			""";

		/// <summary>Registers (or replaces) a task from its XML, in this account's folder (<see cref="Folder"/>), which Task Scheduler makes if need be.</summary>
		public static void Register(string name, string xml, Func<string, string, (int, string)>? create = null) {
			(int code, string output) = (create ?? Create)(name, xml);
			if (code != 0) throw new InvalidOperationException($"Task Scheduler refused '{name}': {output.Trim()}");
		}

		static (int, string) Create(string name, string xml) {
			string file = Path.Combine(Path.GetTempPath(), $"heiward-task-{Guid.NewGuid():N}.xml");
			File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
			try { return Run("/Create", "/TN", name, "/XML", file, "/F"); }
			finally { File.Delete(file); }
		}

		public static void Remove(string name) => Run("/Delete", "/TN", name, "/F");

		/// <summary>Starts a task now; false when Task Scheduler wouldn't.</summary>
		public static bool RunNow(string name) => Run("/Run", "/TN", name).Item1 == 0;

		public static bool Exists(string name) => Run("/Query", "/TN", name).Item1 == 0;

		/// <summary>"every hour", "every 6 hours on AC power", "only when you press Scan now".</summary>
		public static string Describe(AgentConfig cfg) {
			if (cfg.ScanEveryMinutes <= 0) return "scans only when you press Scan now";
			int m = Math.Max(15, cfg.ScanEveryMinutes);
			string every = m % 60 != 0 ? $"every {m} min" : m == 60 ? "every hour" : $"every {m / 60} hours";
			return "scans " + every + (cfg.ScanOnBattery ? "" : " on AC power");
		}

		/// <summary>When Task Scheduler was last asked, what it said, and when that next run is, if it was still to come.</summary>
		static (DateTime At, string? Next, DateTime? DueUtc) cachedQuery;

		/// <summary>An answer is kept (tests: <see cref="Forget"/> was called, or not).</summary>
		internal static bool Keeps => cachedQuery.At != default;

		/// <summary>Tests: keep <paramref name="next"/> as Task Scheduler's answer, as <see cref="NextRun"/> does.</summary>
		internal static void Keep(string? next, DateTime askedUtc) => cachedQuery = (askedUtc, next, null);

		/// <summary>How long <see cref="NextRun"/>'s answer is kept, unless the run it names comes first.</summary>
		internal static readonly TimeSpan NextRunKept = TimeSpan.FromMinutes(30);

		/// <summary>
		/// "Next Run Time" of the scan task, or null when it isn't registered or someone disabled it in Task
		/// Scheduler: either way no scheduled scan comes. Kept for half an hour, or until that run's time has come:
		/// each question starts schtasks.exe, and Manor's ping asks every round (<see cref="Forget"/> when the tasks
		/// change). A development build has none: the task runs the installed copy, with that copy's settings. The scan
		/// task of an older name is this account's until it moves (<see cref="OldNames"/>): the Store version updates
		/// without its install.
		/// </summary>
		public static string? NextRun() {
			if (DevBuild.Current) return null;
			// The demo (DemoMode, HEIWARD_DEMO=1): its made-up PC's next scheduled scan: Task Scheduler isn't asked.
			if (DemoMode.World is { } demo) return demo.NextRun(DateTime.UtcNow);
			DateTime now = DateTime.UtcNow;
			if (Kept(cachedQuery.At, cachedQuery.DueUtc, now)) return cachedQuery.Next;
			string? next = null;
			try {
				(int code, string output) = QueryScan(Run);
				if (code == 0) {
					var lines = output.Split('\n').Select(l => l.Trim()).ToList();
					string? Field(string name) => lines.FirstOrDefault(l => l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))?[(name.Length + 1)..].Trim();
					if (!string.Equals(Field("Scheduled Task State"), "Disabled", StringComparison.OrdinalIgnoreCase))
						next = Field("Next Run Time") ?? "scheduled";
				}
			}
			catch { }
			// A time already past (a run missed while the PC slept) isn't waited for: it would ask again every time.
			DateTime? due = DateTime.TryParse(next, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out DateTime local)
				&& local.ToUniversalTime() > now ? local.ToUniversalTime() : null;
			cachedQuery = (now, next, due);
			return next;
		}

		/// <summary>The scan task as schtasks /Query /V words it: this account's, else its own of an older name, until that moves.</summary>
		internal static (int, string) QueryScan(Func<string[], (int, string)> run) {
			(int code, string output) = run(["/Query", "/TN", ScanTask, "/FO", "LIST", "/V"]);
			if (code != 0 && OldNames(Scan).FirstOrDefault(old => IsOwn(old, run)) is string own)
				(code, output) = run(["/Query", "/TN", own, "/FO", "LIST", "/V"]);
			return (code, output);
		}

		/// <summary>
		/// An answer Task Scheduler gave at <paramref name="askedUtc"/> still stands: it's under half an hour old, and the
		/// run it named (<paramref name="dueUtc"/>) hasn't come, with half a minute for Task Scheduler to move on to the next.
		/// </summary>
		internal static bool Kept(DateTime askedUtc, DateTime? dueUtc, DateTime nowUtc) =>
			nowUtc >= askedUtc && nowUtc - askedUtc < NextRunKept && !(dueUtc is { } due && nowUtc >= due.AddSeconds(30));

		/// <summary>The next <see cref="NextRun"/> asks Task Scheduler again (the tasks just changed).</summary>
		public static void Forget() => cachedQuery = default;

		static (int, string) Run(params string[] args) {
			var psi = new ProcessStartInfo(Schtasks) { UseShellExecute = false, CreateNoWindow = HEI.Core.Utils.ChildConsole.OwnConsole, RedirectStandardOutput = true, RedirectStandardError = true };
			foreach (string a in args) psi.ArgumentList.Add(a);
			using var p = Process.Start(psi)!;
			string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
			p.WaitForExit(30_000);
			return (p.ExitCode, output);
		}
	}
}
