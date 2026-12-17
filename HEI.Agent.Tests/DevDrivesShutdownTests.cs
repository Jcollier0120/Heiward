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
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jint;

namespace HEI.Agent.Tests;

/// <summary>
/// The Dev Drives job runs as Windows shuts down or restarts, once everyone has signed out (job version 3). On the
/// owner's PC (2026-12-14) the run as Windows started lost to a sign-in 17 seconds after boot: it reached its sign-in
/// check at 29 seconds. A startup script can't hold the sign-in screen on Windows Home (no Group Policy script extension
/// there), so a service of the job's own asks Windows to wait for it as it shuts down. Here: the service's program and
/// the native code build with Windows PowerShell's own compiler as the setup builds them, the script's ways in and out
/// keep the service running exactly while armed, and the page says what's true for the job set up. Nothing here
/// registers a service, attaches, detaches or compacts a disk.
/// </summary>
public sealed class DevDrivesShutdownTests {
	const long GB = 1L << 30;
	static readonly DateTime Now = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
	static string Script => System.Text.Encoding.UTF8.GetString(DevDrives.Resource("compact.ps1")).ReplaceLineEndings("\n");

	internal static string? WindowsPowerShell() {
		string ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
		return File.Exists(ps) ? ps : null;
	}

	/// <summary>
	/// Runs <paramref name="steps"/> in Windows PowerShell with compact.ps1's functions <paramref name="wanted"/> loaded from
	/// the shipped script, its folder <paramref name="dir"/> (which holds the job's files); each line it writes, in order.
	/// </summary>
	internal static string[] RunSteps(string dir, string[] wanted, string steps) {
		string harness = $$"""
			$ErrorActionPreference = 'Stop'
			$Mode = 'Test'
			$Folder = '{{dir}}'
			$LogFile = Join-Path $Folder 'log.txt'
			$SignInFile = ''
			$ServiceName = 'HeiwardDevDrivesTest'
			$ServiceExe = Join-Path $Folder 'HeiwardDevDrives.exe'
			$t = $null; $e = $null
			$ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $Folder 'compact.ps1'), [ref]$t, [ref]$e)
			$wanted = '{{string.Join("', '", wanted)}}'
			foreach ($f in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
				if ($wanted -contains $f.Name) { . ([scriptblock]::Create($f.Extent.Text)) }
			}
			$script:ShuttingDown = $false
			$script:Until = [datetime]::MaxValue
			{{steps}}
			""";
		string file = Path.Combine(dir, "harness.ps1");
		File.WriteAllText(file, harness);
		var psi = new ProcessStartInfo(WindowsPowerShell()!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
		foreach (string a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file }) psi.ArgumentList.Add(a);
		using var p = Process.Start(psi)!;
		string output = p.StandardOutput.ReadToEnd(), errors = p.StandardError.ReadToEnd();
		p.WaitForExit();
		Assert.True(p.ExitCode == 0 && errors.Length == 0, output + errors);
		return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
	}

	/// <summary>A scratch folder holding the job's files as Heiward writes them.</summary>
	internal static string JobFolder() {
		string dir = Path.Combine(Path.GetTempPath(), "hei-shutdown-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		foreach (string name in new[] { "VhdNative.cs", "service.cs", "compact.ps1" }) File.WriteAllBytes(Path.Combine(dir, name), DevDrives.Resource(name));
		return dir;
	}

	internal static void Remove(string dir) { try { Directory.Delete(dir, true); } catch { } }

	static readonly string[] BuildFunctions = ["Now", "Iso", "Log", "Same", "Native-Dll", "Load-Native", "Build"];

	[Fact]
	public void TheServicesProgram_BuildsAsTheSetupBuildsIt_AnExeThatRunsNatively_AndSaysWhatItIsWhenAPersonStartsIt() {
		if (WindowsPowerShell() == null) return; // not on Windows' own PowerShell: nothing to build with
		string dir = JobFolder();
		try {
			Assert.Equal(["built=True"], RunSteps(dir, BuildFunctions, """
				Build (Join-Path $Folder 'service.cs') $ServiceExe 'ConsoleApplication'
				"built=$(Test-Path -LiteralPath $ServiceExe)"
				"""));
			string exe = Path.Combine(dir, "HeiwardDevDrives.exe");
			using (var pe = new PEReader(File.OpenRead(exe))) {
				// A program, not a library (the compiler makes a library of a file not named .exe), and one that runs as the
				// PC's own kind: a 32-bit one would get Windows' 32-bit PowerShell, which isn't where the job's runs go.
				Assert.True(pe.PEHeaders.IsExe);
				Assert.False(pe.PEHeaders.CoffHeader.Characteristics.HasFlag(Characteristics.Dll));
				var flags = pe.PEHeaders.CorHeader!.Flags;
				Assert.False(flags.HasFlag(CorFlags.Requires32Bit) || flags.HasFlag(CorFlags.Prefers32Bit), flags.ToString());
			}
			// Nothing beside it from the build.
			Assert.False(File.Exists(Path.Combine(dir, "new-HeiwardDevDrives.exe")));
			var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
			using var p = Process.Start(psi)!;
			string said = p.StandardError.ReadToEnd();
			Assert.True(p.WaitForExit(30_000));
			Assert.Equal(1, p.ExitCode);
			Assert.Contains("Windows starts it", said);
		}
		finally { Remove(dir); }
	}

	[Fact]
	public void TheNativeCode_BuiltAhead_IsWhatARunLoads_AndAChangedSourceIsntTakenForIt() {
		if (WindowsPowerShell() == null) return;
		string dir = JobFolder();
		try {
			string[] said = RunSteps(dir, BuildFunctions, """
				$dll = Native-Dll
				Build (Join-Path $Folder 'VhdNative.cs') $dll 'Library'
				"name=$(Split-Path $dll -Leaf)"
				Load-Native
				"loaded=$(Same ([HeiVhd.Disks].Assembly.Location) $dll)"
				Add-Content -LiteralPath (Join-Path $Folder 'VhdNative.cs') -Value '// changed'
				"changed=$(Same (Native-Dll) $dll)"
				""");
			Assert.Matches("^name=VhdNative-[0-9a-f]{16}\\.dll$", said[0]);
			Assert.Equal(["loaded=True", "changed=False"], said[1..]);
		}
		finally { Remove(dir); }
	}

	[Fact]
	public void AsWindowsShutsDown_NoOneSignsIn_AndARunStopsCompactingOnceItsTimeIsUp() {
		if (WindowsPowerShell() == null) return;
		string dir = JobFolder();
		try {
			File.WriteAllText(Path.Combine(dir, "signed-in"), "");
			Assert.Equal(["start=True", "shutdown=False", "time=False", "late=True"], RunSteps(dir, ["Test-SignedIn", "Test-OutOfTime"], """
				$SignInFile = Join-Path $Folder 'signed-in'
				"start=$(Test-SignedIn)"
				$script:ShuttingDown = $true
				"shutdown=$(Test-SignedIn)"
				$script:Until = (Get-Date).AddMinutes(10)
				"time=$(Test-OutOfTime)"
				$script:Until = (Get-Date).AddSeconds(-1)
				"late=$(Test-OutOfTime)"
				"""));
		}
		finally { Remove(dir); }
	}

	static string Function(string script, string name) {
		int start = script.IndexOf("\nfunction " + name + " ", StringComparison.Ordinal);
		if (start < 0) start = script.IndexOf("\nfunction " + name + "(", StringComparison.Ordinal);
		if (start < 0) start = script.IndexOf("\nfunction " + name + "\n", StringComparison.Ordinal);
		Assert.True(start >= 0, name);
		return script[start..script.IndexOf("\n}\n", start, StringComparison.Ordinal)];
	}

	[Fact]
	public void TheService_RunsExactlyWhileArmed_OnEveryWayInAndOut() {
		string script = Script;
		// Armed: the service started, once the task and the state are saved.
		string arm = Function(script, "Arm-Restart");
		Assert.True(arm.IndexOf("Register-Task", StringComparison.Ordinal) < arm.IndexOf("Sync-JobService $true", StringComparison.Ordinal));
		// Disarmed (a run done, failed, skipped or given up; nothing to win back any more): stopped, left to start when asked.
		Assert.Contains("Sync-JobService $false", Function(script, "Disarm"));
		// Get ready: running while armed (a job armed by an older Heiward too, once it's updated), stopped when nothing is.
		string ready = Function(script, "Do-Arm");
		Assert.Contains("Sync-JobService $armed", ready);
		Assert.Contains("Sync-FastStartup $s $false; Sync-Details $s $false; Sync-JobService $false", ready);
		Assert.Contains("'Repair' { Repair $plan | Out-Null; Sync-FastStartup (Load-State) (Task-Exists $plan.tasks.restart); Sync-Details (Load-State) (Task-Exists $plan.tasks.restart); Sync-JobService (Task-Exists $plan.tasks.restart) }", script);
		// Turned off, or Heiward gone: the service goes before the folder its program is in.
		string remove = Function(script, "Remove-All");
		Assert.True(remove.IndexOf("Remove-JobService", StringComparison.Ordinal) < remove.IndexOf("Remove-Item -LiteralPath $Folder", StringComparison.Ordinal));
		// Set up: the helpers built before anything is armed; the services come as it arms.
		int setUp = script.IndexOf("'SetUp' {", StringComparison.Ordinal);
		Assert.True(setUp > 0);
		Assert.True(script.IndexOf("Build-Helpers", setUp, StringComparison.Ordinal) < script.IndexOf("Do-Arm $plan", setUp, StringComparison.Ordinal));
		Assert.DoesNotContain("Register-JobService", script);
		// Their program is replaced only while none of them runs.
		string build = Function(script, "Build-Helpers");
		Assert.True(build.IndexOf("Stop-JobService", StringComparison.Ordinal) < build.IndexOf("$ServiceExe 'ConsoleApplication'", StringComparison.Ordinal));
		Assert.Contains("foreach ($svc in Get-JobServices) { Stop-StepService $svc.Name }", Function(script, "Stop-JobService"));
		// A step stopping already (as Windows shuts down) is never stopped from within: only a running service is.
		Assert.Contains("if ($svc.Status -eq 'Running') { Stop-StepService $n }", Function(script, "Remove-StepService"));
		// Never "Sc": PowerShell's alias for Set-Content would run instead.
		Assert.DoesNotMatch(new Regex(@"(?m)^\s*function Sc\b"), script);
	}

	[Fact]
	public void AsWindowsShutsDown_TheServiceRunsTheScriptsShutdown_WhichRunsWhenArmed_WithTimeToSpare() {
		string script = Script;
		Assert.Contains("'Shutdown' { Do-Run $plan $Step }", script);
		Assert.Contains("'Boot' { Do-Boot $plan }", script);
		Assert.Contains("[ValidateSet('SetUp', 'Arm', 'Shutdown', 'Boot', 'Repair', 'Remove', 'Measure')]", script);
		// As Windows starts, nothing is compacted: someone may sign in any moment. Only what a cut-short run left is put back.
		string boot = Function(script, "Do-Boot");
		Assert.DoesNotContain("Compact-Disk", boot);
		Assert.DoesNotContain("Do-Run", boot);
		Assert.Contains("Repair $plan", boot);
		// A run as Windows shut down that leaves it armed isn't counted again as Windows starts.
		Assert.Contains("if (-not $disarm) { $s.ranAtShutdownUtc = Iso (Now) }", Function(script, "Finish-Shutdown"));
		Assert.Contains("if ($s.ranAtShutdownUtc) {", boot);
		// A run whose last step didn't come is finished as Windows starts.
		Assert.Contains("Finish-Shutdown $plan $s", boot);
		string run = Function(script, "Do-Run");
		Assert.Contains("if (-not (Task-Exists $plan.tasks.restart)) {", run);
		Assert.Contains("$script:ShuttingDown = $true", run);
		// The run's time, from when its first step started: every step stops compacting then.
		Assert.Contains("untilUtc = (Iso ((Now).AddMinutes($ShutdownMinutes)))", Function(script, "Start-Run"));
		Assert.Contains("$script:Until = [datetime]::Parse([string]$s.run.untilUtc).ToLocalTime()", run);
		Assert.Contains("elseif (Test-OutOfTime) {", run);
		Assert.Contains("if ($last) { Finish-Shutdown $plan $s }", run);
		Assert.Contains("(Test-SignedIn) -or (Test-OutOfTime)", Function(script, "Compact-Disk"));
		// Not removed from within its own run (its program is in the folder): Get ready does that.
		Assert.Contains("$Mode -ne 'Shutdown' -and (Test-HeiwardGone $plan)", script);

		string service = System.Text.Encoding.UTF8.GetString(DevDrives.Resource("service.cs"));
		Assert.Contains("\"\\\" -Mode Shutdown -Step \"", service);
		Assert.Contains("Path.Combine(folder, \"compact.ps1\")", service);
		Assert.Contains("AcceptStop | AcceptPreshutdown", service);
		Assert.Contains("ChangeServiceConfig2W(service, 7 /* SERVICE_CONFIG_PRESHUTDOWN_INFO */", service);
		// Windows waits longer than the run compacts, with time to put the drives back.
		int wait = int.Parse(Regex.Match(service, @"public const int WaitMinutes = (\d+);").Groups[1].Value);
		int compact = int.Parse(Regex.Match(script, @"(?m)^\$ShutdownMinutes = (\d+)$").Groups[1].Value);
		Assert.True(wait >= compact + 5, $"Windows waits {wait} minutes, the run compacts for {compact}");
		Assert.Contains($"$ServiceName = '{DevDrives.ServiceName}'", script);
	}

	// ------------------------------------------------------------------ Heiward's side

	static VirtualDisk Disk() =>
		new(@"C:\Dev Data.vhdx", [@"E:\"], "Dev Data", true, 74 * GB, 150 * GB, 51 * GB, 23 * GB, 76 * GB, @"C:\", 500 * GB, 200 * GB, 0);

	static DevDrives.Look Look(DevDrivesPlan? plan, DevDrivesState? state = null, int? installed = null) =>
		new([Disk()], plan, state, false, new DevDrivesNotes(), Now, installed, DevDrives.JobVersion, true);

	[Fact]
	public void OnlyThisJob_RunsAfterSignOut_AndAnOlderOneIsOfferedIt() {
		var plan = new DevDrivesPlan { Disks = [@"C:\Dev Data.vhdx"] };
		Assert.Equal(6, DevDrives.JobVersion);
		Assert.True(Look(null).AfterSignOut);
		Assert.True(Look(plan, installed: 6).AfterSignOut);
		Assert.False(Look(plan, installed: 6).UpdateReady);
		// Version 5 waited a fixed 3 days between runs, and knows nothing of the card's choice: it's offered 6.
		Assert.True(Look(plan, installed: 5).UpdateReady);
		Assert.True(Look(plan, installed: 5).AfterSignOut && Look(plan, installed: 5).Measures);
		Assert.False(Look(plan, installed: 5).FollowsChoice);
		// Version 4 measures, but its steps compacted their disks unmeasured, so it never trimmed whole blocks: it's offered 5.
		Assert.True(Look(plan, installed: 4).UpdateReady);
		Assert.True(Look(plan, installed: 4).Measures);
		// Version 3 runs after sign-out too, but goes by its files' unused space: it's offered the one that measures.
		Assert.True(Look(plan, installed: 3).AfterSignOut);
		Assert.True(Look(plan, installed: 3).UpdateReady);
		Assert.False(Look(plan, installed: 3).Measures);
		Assert.True(Look(plan, installed: 4).Measures);
		foreach (int? older in new int?[] { null, 1, 2 }) {
			Assert.False(Look(plan, installed: older).AfterSignOut);
			Assert.True(Look(plan, installed: older).UpdateReady);
		}
		JsonElement view = JsonSerializer.SerializeToElement(DevDrives.View(Look(plan, new DevDrivesState { ArmedUtc = Now }, installed: 2), paths: false, manor: false, pending: null));
		Assert.False(view.GetProperty("afterSignOut").GetBoolean());
		Assert.True(view.GetProperty("atShutdown").GetBoolean());
	}

	[Fact]
	public void ARunsWords_SayWhenItRan() {
		var shutdown = new DevDrivesRun { At = "shutdown", Outcome = "done", WonBytes = 23 * GB, Seconds = 70, EndedUtc = Now };
		Assert.StartsWith("As Windows shut down, in 70 seconds.", DevDrives.Told(shutdown)!.Value.Body);
		// An older job's runs say nothing of when: as Windows started.
		Assert.StartsWith("As Windows started, in 70 seconds.", DevDrives.Told(new DevDrivesRun { Outcome = "done", WonBytes = 23 * GB, Seconds = 70 })!.Value.Body);
		var plan = new DevDrivesPlan { Disks = [@"C:\Dev Data.vhdx"] };
		var failed = new DevDrivesState { LastRunUtc = Now, Runs = [new DevDrivesRun { At = "shutdown", EndedUtc = Now, Outcome = "failed", Why = "Windows couldn't compact the drive's file." }] };
		Assert.Contains("winning back space as Windows shut down on", Assert.Single(DevDrives.Warnings(Look(plan, failed, installed: 3))));
		JsonElement view = JsonSerializer.SerializeToElement(DevDrives.View(Look(plan, failed, installed: 3), paths: false, manor: false, pending: null));
		Assert.Equal("shutdown", view.GetProperty("lastRun").GetProperty("at").GetString());
		// As compact.ps1 writes it.
		var state = JsonSerializer.Deserialize<DevDrivesState>("""{ "tries": 0, "runs": [ { "at": "shutdown", "outcome": "done", "wonBytes": 1 } ] }""", AgentConfig.Json)!;
		Assert.Equal("shutdown", state.Runs[0].At);
	}

	static Engine PageEngine() {
		string script = ThePage.Asset("app.js").ReplaceLineEndings("\n");
		var js = new Engine();
		js.Execute(ThePage.Function(script, "devDrivesArmedNote"));
		return js;
	}

	static string ArmedNote(Engine js, bool afterSignOut, bool atShutdown, string fastStartup, int extraMinutes = 3) {
		js.SetValue("d", JsonSerializer.Serialize(new { afterSignOut, atShutdown, fastStartup, extraMinutes }));
		return js.Evaluate("devDrivesArmedNote(JSON.parse(d))").AsString();
	}

	[Fact]
	public void WhileArmed_TheCardSaysHowMuchLongerAShutdownTakes_AndAsksNoOneToWaitAtTheSignInScreen() {
		Engine js = PageEngine();
		js.Execute(ThePage.Function(ThePage.Asset("app.js").ReplaceLineEndings("\n"), "devDrivesMinutes"));
		js.Execute(ThePage.Function(ThePage.Asset("app.js").ReplaceLineEndings("\n"), "devDrivesLonger"));
		Assert.Equal("It takes about 3 minutes longer than usual, and the screen says which Dev Drive it's on and about how long that takes: don't turn off your PC then. Heiward has paused Windows' Fast Startup until then, so that start is a little slower.",
			ArmedNote(js, afterSignOut: true, atShutdown: true, fastStartup: "paused"));
		Assert.Equal("It takes about a minute longer than usual, and the screen says which Dev Drive it's on and about how long that takes: don't turn off your PC then.", ArmedNote(js, afterSignOut: true, atShutdown: true, fastStartup: "off", extraMinutes: 1));
		// Before the job has measured what can come back, it can't say how long that takes.
		Assert.StartsWith("It takes a few minutes longer than usual,", ArmedNote(js, afterSignOut: true, atShutdown: true, fastStartup: "off", extraMinutes: 0));
		// Older jobs, until they're updated: what they do, and no one asked to wait.
		Assert.Equal("Until you update it, it runs as Windows starts, and signing in stops it. Heiward has paused Windows' Fast Startup until then, so that start is a little slower.",
			ArmedNote(js, afterSignOut: false, atShutdown: true, fastStartup: "paused"));
		Assert.Equal("Until you update it, it runs only as Windows starts after a restart, and signing in stops it.", ArmedNote(js, afterSignOut: false, atShutdown: false, fastStartup: "on"));
		string page = ThePage.Asset("app.js").ReplaceLineEndings("\n");
		string card = ThePage.Function(page, "renderDevDrives");
		Assert.Contains("'Next: at ' + when + ', ' + about + bytes(d.armedBytes || d.worthBytes) + '. ' + devDrivesArmedNote(d)", card);
		// Ahead of turning it on, too: how much longer (a few minutes, until it has measured).
		Assert.Contains("'wins it back at ' + when + ', once you\\'ve signed out: that takes ' + devDrivesLonger(d) + ' longer, and while each Dev Drive is compacted and put back where it was, the screen says which one and about how long it takes. '", card);
		Assert.Contains("'A newer job comes with this Heiward: ' + devDrivesNewer(d) + '. '", card);
		Assert.Contains("if (!d.afterSignOut) newer.push('it runs as Windows shuts down or restarts, once you\\'ve signed out, so signing in quickly can\\'t stop it');", ThePage.Function(page, "devDrivesNewer"));
		foreach (string words in new[] { "sign-in screen", "Wait a minute", "minute or two" })
			Assert.DoesNotContain(words, card + ThePage.Function(page, "devDrivesArmedNote"));
	}
}
