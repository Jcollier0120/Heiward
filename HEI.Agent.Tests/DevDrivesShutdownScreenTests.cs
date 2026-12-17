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
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HEI.Agent.Tests;

/// <summary>
/// What the screen says while the Dev Drives job runs as Windows shuts down, and what the card says ahead of it. The
/// owner (2026-12-14): a shutdown that takes longer needs a panel like Windows Update's, saying it's Heiward giving back
/// Dev Drive space, not to turn off the PC, and what it's doing; and the card says beforehand how much longer the next
/// shutdown or restart takes. Two test restarts on the owner's PC (2026-12-14) showed what Windows allows: with "Display
/// highly detailed status messages" on, the screen shows a service's name as Windows asks it, and keeps it while it waits;
/// services listed in PreshutdownOrder are asked one after another; a name changed while Windows waits never shows, but
/// the next listed service's, changed before Windows asks it, does. So each step of a run (a drive) has a service of its
/// own, listed at the end of PreshutdownOrder while armed, whose name is the step's line. Nothing here changes Windows'
/// own settings or registers a service: the policy key and the list are scratch ones under HKCU.
/// </summary>
public sealed class DevDrivesShutdownScreenTests {
	const long GB = 1L << 30;
	static readonly DateTime Now = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
	static string Script => System.Text.Encoding.UTF8.GetString(DevDrives.Resource("compact.ps1")).ReplaceLineEndings("\n");
	static string Service => System.Text.Encoding.UTF8.GetString(DevDrives.Resource("service.cs"));
	const string Showing = "Heiward is giving back Dev Drive space. Don't turn off your PC.";

	static string? WindowsPowerShell() {
		string ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
		return File.Exists(ps) ? ps : null;
	}

	static readonly string[] Wanted = ["Now", "Iso", "Log", "Same", "Read-Json", "Write-Json", "Load-State", "Save-State", "Add-Run",
		"Get-Details", "Show-Details", "Hide-Details", "Sync-Details", "Get-Rate", "Estimate-Seconds", "Time-Text", "Step-Line", "Disk-Name",
		"Describe-Disk", "Plan-Steps", "Step-Seconds", "Name-Next", "Test-SignedIn", "Test-OutOfTime", "Fresh", "Do-Run", "Start-Run",
		"Finish-Shutdown", "Finish-Run", "Do-Boot", "Is-JobService", "Get-Order", "Sync-Order", "Trim-Free",
		"Plan-Off", "Note-Miss", "Back-Off-Days", "Days-Text"];

	/// <summary>
	/// Runs <paramref name="steps"/> in Windows PowerShell with compact.ps1's own variables and the functions above, from
	/// the shipped script; its folder, $PolicyKey and $OrderKey scratch ones. Each line it writes, in order.
	/// </summary>
	static string[] RunSteps(string steps) {
		string dir = Path.Combine(Path.GetTempPath(), "hei-screen-" + Guid.NewGuid().ToString("N"));
		string key = @"Software\HeiwardTests\Policy-" + Guid.NewGuid().ToString("N");
		string order = @"Software\HeiwardTests\Control-" + Guid.NewGuid().ToString("N");
		Directory.CreateDirectory(dir);
		try {
			File.WriteAllBytes(Path.Combine(dir, "compact.ps1"), DevDrives.Resource("compact.ps1"));
			string harness = $$"""
				$ErrorActionPreference = 'Stop'
				$Mode = 'Test'
				$Folder = '{{dir}}'
				$t = $null; $e = $null
				$ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $Folder 'compact.ps1'), [ref]$t, [ref]$e)
				# The script's own settings (its top-level assignments), then the scratch ones.
				foreach ($a in $ast.EndBlock.Statements) {
					if ($a -is [System.Management.Automation.Language.AssignmentStatementAst] -and $a.Left.Extent.Text -notmatch '^\$(ErrorActionPreference|Folder)$') { . ([scriptblock]::Create($a.Extent.Text)) }
				}
				$PolicyKey = 'HKCU:\{{key}}'
				New-Item -Path $PolicyKey -Force | Out-Null
				$OrderKey = 'HKCU:\{{order}}'
				New-Item -Path $OrderKey -Force | Out-Null
				$wanted = '{{string.Join("', '", Wanted)}}'
				foreach ($f in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
					if ($wanted -contains $f.Name) { . ([scriptblock]::Create($f.Extent.Text)) }
				}
				function Given($value) {
					Remove-Item -LiteralPath $StateFile -ErrorAction SilentlyContinue
					if ($null -eq $value) { Remove-ItemProperty -LiteralPath $PolicyKey -Name VerboseStatus -ErrorAction SilentlyContinue } else { Set-ItemProperty -LiteralPath $PolicyKey -Name VerboseStatus -Value $value -Type DWord }
				}
				# "label=<VerboseStatus now, empty for none>|<the state's note: set, and what it was>".
				function Show($label) { $s = Load-State; "$label=$(Get-Details)|$(if ($s.detailsSetUtc) { 'set:' + $s.detailsWas })" }
				function Listed([string[]]$names) { Set-ItemProperty -LiteralPath $OrderKey -Name PreshutdownOrder -Value $names -Type MultiString }
				try {
				{{steps}}
				} finally {
					Remove-Item -LiteralPath $PolicyKey -Recurse -Force -ErrorAction SilentlyContinue
					Remove-Item -LiteralPath $OrderKey -Recurse -Force -ErrorAction SilentlyContinue
				}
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
		finally {
			foreach (string k in new[] { key, order }) try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(k, false); } catch { }
			try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(@"Software\HeiwardTests", false); } catch (InvalidOperationException) { /* another case runs */ }
			try { Directory.Delete(dir, true); } catch { }
		}
	}

	[Fact]
	public void DetailedStatusMessages_AreOnWhileArmed_AndPutBackAsTheyWere() {
		if (WindowsPowerShell() == null) return;
		Assert.Equal([
			"none.armed=1|set:", "none.after=|",
			"off.armed=1|set:0", "off.after=0|",
			"on.armed=1|", "on.after=1|",
			"twice=1|set:", "twice.after=|",
		], RunSteps("""
			Given $null
			Show-Details (Load-State); Show 'none.armed'
			Hide-Details (Load-State); Show 'none.after'
			Given 0
			Show-Details (Load-State); Show 'off.armed'
			Hide-Details (Load-State); Show 'off.after'
			Given 1
			Show-Details (Load-State); Show 'on.armed'
			Hide-Details (Load-State); Show 'on.after'
			Given $null
			Sync-Details (Load-State) $true
			Sync-Details (Load-State) $true; Show 'twice'
			Sync-Details (Load-State) $false; Show 'twice.after'
			"""));
	}

	[Fact]
	public void DetailedStatusMessages_ChangedByThePersonMeanwhile_AreLeftAsTheySetThem() {
		if (WindowsPowerShell() == null) return;
		Assert.Equal(["off.after=0|", "removed.after=|"], RunSteps("""
			Given $null
			Show-Details (Load-State)
			Set-ItemProperty -LiteralPath $PolicyKey -Name VerboseStatus -Value 0 -Type DWord
			Hide-Details (Load-State); Show 'off.after'
			Given 0
			Show-Details (Load-State)
			Remove-ItemProperty -LiteralPath $PolicyKey -Name VerboseStatus
			Hide-Details (Load-State); Show 'removed.after'
			"""));
	}

	[Fact]
	public void EachStepsLine_SaysItsHeiward_NotToTurnOffThePC_WhichDrive_AndAboutHowLong() {
		if (WindowsPowerShell() == null) return;
		string[] said = RunSteps("""
			Step-Line 'D: Dev Projects' 0 2 240
			Step-Line 'E: Dev Data' 1 2 150
			Step-Line 'D: Dev Projects' 0 1 20
			Step-Line 'E: Dev Data' 1 2 $null
			# Windows allows a service's name 256 characters: a long drive name is cut.
			$long = Step-Line ('x' * 300) 0 2 60
			"$($long.Length) $($long.EndsWith('... (1 of 2), about a minute.'))"
			Time-Text 20; Time-Text 60; Time-Text 61; Time-Text 600
			""");
		Assert.Equal([
			Showing + " D: Dev Projects (1 of 2), about 4 minutes.",
			Showing + " E: Dev Data (2 of 2), about 3 minutes.",
			Showing + " D: Dev Projects, less than a minute.",
			Showing + " E: Dev Data (2 of 2), finishing up.",
			"255 True",
			"less than a minute", "about a minute", "about 2 minutes", "about 10 minutes",
		], said);
	}

	[Fact]
	public void AsTheJobArms_EachDiskIsAStep_NamedForTheScreen_NeverPastWhenTheRunStopsCompacting() {
		if (WindowsPowerShell() == null) return;
		string[] said = RunSteps("""
			$s = [pscustomobject]@{ runs = @(); run = $null; steps = $null }
			# By what each can give back, at 20 seconds a gigabyte before any run: 7.2 GB in 144 s; 1 GB, the least, 30 s.
			Plan-Steps $s @(
				[pscustomobject]@{ File = 'C:\Dev Projects.vhdx'; FileBytes = 72GB; WinBytes = 7.2GB; Volumes = @([pscustomobject]@{ Paths = @('D:\', 'C:\mnt\projects\'); Label = 'Dev Projects' }) },
				[pscustomobject]@{ File = 'C:\Scratch.vhdx'; FileBytes = 2GB; WinBytes = 1GB; Volumes = @([pscustomobject]@{ Paths = @(); Label = '' }) })
			$s.steps | ForEach-Object { "$($_.file)|$($_.name)|$($_.seconds)" }
			"fit=$(Step-Seconds $s.steps 0)|$(Step-Seconds $s.steps 1)"
			# Slower than a run may take: the second step's time is what's left and a minute to put it back; the third only finishes up.
			$slow = @([pscustomobject]@{ seconds = 500 }, [pscustomobject]@{ seconds = 400 }, [pscustomobject]@{ seconds = 300 })
			"slow=$(Step-Seconds $slow 0)|$(Step-Seconds $slow 1)|$($null -eq (Step-Seconds $slow 2))"
			""");
		Assert.Equal([@"C:\Dev Projects.vhdx|D: Dev Projects|144", @"C:\Scratch.vhdx|Scratch|30", "fit=144|30", "slow=500|160|True"], said);
	}

	[Fact]
	public void AsAStepEnds_TheNextOnesLineIsSetAtTheSpeedJustMeasured_OrSaysItOnlyFinishesUp() {
		if (WindowsPowerShell() == null) return;
		string[] said = RunSteps("""
			function Get-Attached { @([pscustomobject]@{ File = 'C:\Dev Data.vhdx'; FileBytes = 74GB; WinBytes = 12GB }) }
			function Measure-Blocks($s, $disks) { [Console]::WriteLine("measured $(@($disks).Count)"); @($disks) }
			function Set-StepName([int]$i, [string]$line) { "named ${i}: $line" }
			$script:ShuttingDown = $true
			$script:Until = (Get-Date).AddMinutes(8)
			$s = [pscustomobject]@{ runs = @()
				steps = @([pscustomobject]@{ file = 'C:\Dev Projects.vhdx'; name = 'D: Dev Projects'; seconds = 144 }, [pscustomobject]@{ file = 'C:\Dev Data.vhdx'; name = 'E: Dev Data'; seconds = 148 })
				run = [pscustomobject]@{ outcome = 'done'; files = @('C:\Dev Projects.vhdx', 'C:\Dev Data.vhdx'); disks = @([pscustomobject]@{ outcome = 'done'; seconds = 216; beforeBytes = 72GB; wonBytes = 12GB }) } }
			# This run's first disk went at 18 seconds a gigabyte it gave back: the next one's 12 GB, measured just now, take
			# about 4 minutes, not the 2 planned.
			Name-Next $s 1
			$s.run.outcome = 'stopped'; Name-Next $s 1
			$s.run.outcome = 'done'; $script:Until = (Get-Date).AddSeconds(-1); Name-Next $s 1
			$script:Until = (Get-Date).AddSeconds(30); Name-Next $s 1
			$s.run.files = @('C:\Dev Projects.vhdx'); $script:Until = (Get-Date).AddMinutes(8); Name-Next $s 1
			# After the last step, nothing to name.
			Name-Next $s 2
			""");
		Assert.Equal([
			"measured 1",
			"named 1: " + Showing + " E: Dev Data (2 of 2), about 4 minutes.",
			"named 1: " + Showing + " E: Dev Data (2 of 2), finishing up.", // the run stopped
			"named 1: " + Showing + " E: Dev Data (2 of 2), finishing up.", // out of time
			"measured 1",
			"named 1: " + Showing + " E: Dev Data (2 of 2), about 2 minutes.", // 30 seconds left, and a minute to put it back
			"named 1: " + Showing + " E: Dev Data (2 of 2), finishing up.", // not worth compacting now
		], said);
	}

	/// <summary>The steps of a run as Windows shuts down, one service after another, with what touches Windows or a disk stubbed.</summary>
	const string RunStubs = """
		Add-Type -TypeDefinition 'namespace HeiVhd { public static class Native { public static object[] SignedIn() { return new object[0]; } } }'
		function Task-Exists($name) { $true }
		function Backup-AutoAttach($plan) { }
		function Repair($plan) { [pscustomobject]@{ restored = @(); attached = @() } }
		function Restore-AutoAttach($plan, $files) { @() }
		$script:Disks = @([pscustomobject]@{ File = 'C:\Dev Projects.vhdx'; FileBytes = 72GB; WinBytes = 12GB }, [pscustomobject]@{ File = 'C:\Dev Data.vhdx'; FileBytes = 74GB; WinBytes = 43GB })
		$script:Worth = $script:Disks
		function Get-Attached { $script:Disks }
		function Measure-Blocks($s, $disks) { @($disks) }
		function Measure-Attached($plan, $s) { Get-Attached }
		function Get-Worth($plan, $attached) { $script:Worth }
		# Each gives back what it could, at 6 seconds a gigabyte.
		function Compact-Disk($plan, $d) {
			[Console]::WriteLine("compacted $($d.File)")
			[pscustomobject]@{ file = $d.File; beforeBytes = [long]$d.FileBytes; afterBytes = [long]($d.FileBytes - $d.WinBytes); wonBytes = [long]$d.WinBytes; seconds = [double](6 * $d.WinBytes / 1GB); outcome = 'done'; why = '' }
		}
		function Set-StepName([int]$i, [string]$line) { [Console]::WriteLine("named ${i}: $line") }
		function Disarm($plan, $s) { [Console]::WriteLine('disarmed'); $s.steps = $null; $s.run = $null; Save-State $s }
		function Say-Runs { $s = Load-State; [Console]::WriteLine("runs=$(@($s.runs).Count) at=$($s.runs[0].at) outcome=$($s.runs[0].outcome) won=$($s.runs[0].wonBytes / 1GB) disks=$(@($s.runs[0].disks | Where-Object { $_ }).Count) tries=$($s.tries) ran=$([bool]$s.ranAtShutdownUtc) run=$([bool]$s.run)") }
		$plan = [pscustomobject]@{ tasks = [pscustomobject]@{ restart = 'restart' }; maxTries = 3 }
		function Armed {
			Remove-Item -LiteralPath $StateFile -ErrorAction SilentlyContinue
			$s = Load-State
			$s.steps = @([pscustomobject]@{ file = 'C:\Dev Data.vhdx'; name = 'E: Dev Data'; seconds = 148 }, [pscustomobject]@{ file = 'C:\Dev Projects.vhdx'; name = 'D: Dev Projects'; seconds = 144 })
			Save-State $s
		}
		""";

	[Fact]
	public void AsWindowsShutsDown_TheFirstStepStartsTheRun_EachCompactsItsDrive_AndTheLastFinishesIt() {
		if (WindowsPowerShell() == null) return;
		string[] said = RunSteps(RunStubs + """

			[Console]::WriteLine('-- two drives')
			Armed; Do-Run $plan 1; Do-Run $plan 2; Say-Runs
			[Console]::WriteLine('-- nothing worth it any more')
			Armed; $script:Worth = @(); Do-Run $plan 1; Do-Run $plan 2; Say-Runs; $script:Worth = $script:Disks
			[Console]::WriteLine('-- the last step never came: the next start of Windows finishes the run')
			Armed; Do-Run $plan 1; Do-Boot $plan; Say-Runs
			[Console]::WriteLine('-- out of time before anything: armed still, for the next one')
			Armed; $ShutdownMinutes = -1; Do-Run $plan 1; Do-Run $plan 2; Say-Runs; $ShutdownMinutes = 10
			Do-Boot $plan; Say-Runs
			[Console]::WriteLine('-- a step not in the plan')
			Armed; Do-Run $plan 3; Say-Runs
			""");
		string line(string drive, string rest) => "named 1: " + Showing + " " + drive + " (2 of 2), " + rest + ".";
		Assert.Equal([
			"-- two drives",
			@"compacted C:\Dev Data.vhdx",
			line("D: Dev Projects", "about 2 minutes"), // 43 GB back in 258 seconds: the 12 GB next take 72
			@"compacted C:\Dev Projects.vhdx",
			"disarmed",
			"runs=1 at=shutdown outcome=done won=55 disks=2 tries=0 ran=False run=False",
			"-- nothing worth it any more",
			line("D: Dev Projects", "finishing up"),
			"disarmed",
			"runs=1 at=shutdown outcome=skipped won=0 disks=0 tries=0 ran=False run=False",
			"-- the last step never came: the next start of Windows finishes the run",
			@"compacted C:\Dev Data.vhdx",
			line("D: Dev Projects", "about 2 minutes"),
			"disarmed",
			"runs=1 at=shutdown outcome=done won=43 disks=1 tries=0 ran=False run=False",
			"-- out of time before anything: armed still, for the next one",
			line("D: Dev Projects", "finishing up"),
			"runs=1 at=shutdown outcome=stopped won=0 disks=0 tries=1 ran=True run=False",
			"runs=1 at=shutdown outcome=stopped won=0 disks=0 tries=1 ran=False run=False",
			"-- a step not in the plan",
			"runs=0 at= outcome= won=0 disks=0 tries=0 ran=False run=False",
		], said);
	}

	[Fact]
	public void TheJobsServices_AreListedAtTheEndOfPreshutdownOrder_InOrder_AndOnlyTheirNamesComeOff() {
		if (WindowsPowerShell() == null) return;
		string[] said = RunSteps("""
			Listed @('DeviceInstall', 'UsoSvc', 'wuauserv', 'dosvc', 'gpsvc', 'trustedinstaller')
			Sync-Order @('HeiwardDevDrives1', 'HeiwardDevDrives2'); (Get-Order) -join ','
			# An update of Windows wrote the list afresh, with one after the job's: the job's go back to the end, in order.
			Listed @('DeviceInstall', 'HeiwardDevDrives2', 'UsoSvc', 'HeiwardDevDrives1', 'NewOne')
			Sync-Order @('HeiwardDevDrives1', 'HeiwardDevDrives2'); (Get-Order) -join ','
			# Fewer steps now: the one left over comes off.
			Sync-Order @('HeiwardDevDrives1'); (Get-Order) -join ','
			# Nothing armed: only the job's names come off.
			Sync-Order @(); (Get-Order) -join ','
			# A list that held only the job's goes, as it wasn't there before.
			Remove-ItemProperty -LiteralPath $OrderKey -Name PreshutdownOrder
			Sync-Order @('HeiwardDevDrives1'); (Get-Order) -join ','
			Sync-Order @(); "there=$($null -ne (Get-ItemProperty -LiteralPath $OrderKey -Name PreshutdownOrder -ErrorAction SilentlyContinue))"
			# A name that only begins like the job's is someone else's; one the job's in another case is the job's.
			Listed @('HeiwardDevDrivesHelper', 'heiwarddevdrives3')
			Sync-Order @(); (Get-Order) -join ','
			""");
		Assert.Equal([
			"DeviceInstall,UsoSvc,wuauserv,dosvc,gpsvc,trustedinstaller,HeiwardDevDrives1,HeiwardDevDrives2",
			"DeviceInstall,UsoSvc,NewOne,HeiwardDevDrives1,HeiwardDevDrives2",
			"DeviceInstall,UsoSvc,NewOne,HeiwardDevDrives1",
			"DeviceInstall,UsoSvc,NewOne",
			"HeiwardDevDrives1",
			"there=False",
			"HeiwardDevDrivesHelper",
		], said);
		// Heiward's own turn-off, when the job's script is gone, takes the same names off.
		Assert.Equal(["DeviceInstall", "UsoSvc", "HeiwardDevDrivesHelper"], DevDrives.Unlisted(["DeviceInstall", "HeiwardDevDrives1", "UsoSvc", "heiwarddevdrives2", "HeiwardDevDrivesHelper"]));
		Assert.Null(DevDrives.Unlisted(["DeviceInstall", "UsoSvc"]));
		Assert.Null(DevDrives.Unlisted(null));
		Assert.Empty(DevDrives.Unlisted(["HeiwardDevDrives1"])!);
		Assert.True(DevDrives.IsJobService("HeiwardDevDrives") && DevDrives.IsJobService("HeiwardDevDrives12") && !DevDrives.IsJobService("HeiwardDevDrives1x"));
	}

	[Fact]
	public void TheScriptAndHeiward_EstimateADiskAlike_FromTheRunsMeasuredHere() {
		if (WindowsPowerShell() == null) return;
		// No run yet: the default rate. Done disks that gave back a gigabyte or more: their seconds over the gigabytes they
		// gave back (not their files': this PC's first run took 148 s for 8 GB of a 74 GB file, 29 s for 1.72 GB of 72).
		// Others don't count. A disk takes as long as what it can give back (WinBytes), 30 seconds at least.
		string[] said = RunSteps("""
			$s = [pscustomobject]@{ runs = @() }
			"none=$(Get-Rate $s)"
			$s = [pscustomobject]@{ runs = @(
				[pscustomobject]@{ disks = @([pscustomobject]@{ outcome = 'done'; seconds = 90; beforeBytes = 60GB; wonBytes = 6GB }, [pscustomobject]@{ outcome = 'failed'; seconds = 500; beforeBytes = 10GB; wonBytes = 0 }) },
				[pscustomobject]@{ disks = @([pscustomobject]@{ outcome = 'done'; seconds = 30; beforeBytes = 20GB; wonBytes = 2GB }, [pscustomobject]@{ outcome = 'done'; seconds = 40; beforeBytes = 70GB; wonBytes = 0.5GB }) }) }
			"measured=$(Get-Rate $s)"
			"small=$(Estimate-Seconds ([pscustomobject]@{ FileBytes = 72GB; WinBytes = 1GB }) 15)"
			"big=$(Estimate-Seconds ([pscustomobject]@{ FileBytes = 74GB; WinBytes = 8GB }) 15)"
			"unmeasured=$(Estimate-Seconds ([pscustomobject]@{ FileBytes = 74GB; WinBytes = 0 }) 15)"
			# The run working now counts too.
			$s = [pscustomobject]@{ runs = @(); run = [pscustomobject]@{ disks = @([pscustomobject]@{ outcome = 'done'; seconds = 148; beforeBytes = 74GB; wonBytes = 8GB }) } }
			"running=$(Get-Rate $s)"
			""");
		Assert.Equal(["none=20", "measured=15", "small=30", "big=120", "unmeasured=30", "running=18.5"], said);
		var state = new DevDrivesState {
			Runs = [
				new DevDrivesRun { Disks = [new DevDrivesDiskRun { Outcome = "done", Seconds = 90, BeforeBytes = 60 * GB, WonBytes = 6 * GB }, new DevDrivesDiskRun { Outcome = "failed", Seconds = 500, BeforeBytes = 10 * GB }] },
				new DevDrivesRun { Disks = [new DevDrivesDiskRun { Outcome = "done", Seconds = 30, BeforeBytes = 20 * GB, WonBytes = 2 * GB }, new DevDrivesDiskRun { Outcome = "done", Seconds = 40, BeforeBytes = 70 * GB, WonBytes = GB / 2 }] },
			],
		};
		Assert.Equal(DevDrives.SecondsPerGB, DevDrives.Rate(null));
		Assert.Equal(15, DevDrives.Rate(state), 6);
	}

	static VirtualDisk Disk(string file, string letter, long fileGb, long usedGb, double? winGb = null) =>
		new(file, [letter], "Dev", true, fileGb * GB, 150 * GB, usedGb * GB, (fileGb - usedGb) * GB, (150 - fileGb) * GB, @"C:\", 474 * GB, 39 * GB, 0) {
			WinBytes = winGb is { } w ? (long)(w * GB) : null,
		};

	[Fact]
	public void TheCard_SaysHowMuchLongerTheNextShutdownTakes_ByWhatCanComeBack_NeverMoreThanARunMayTake() {
		// This PC's two Dev Drives (2026-12-15): files of 74 and 72 GB, 39 and 11 GB more than they use, of which 8 and 2
		// GB can come back. Before any run, 20 s a gigabyte: 160 + 40 s, about 4 minutes (not the 5 its files' sizes said).
		VirtualDisk data = Disk(@"C:\Dev Data.vhdx", @"E:\", 74, 35, 8), projects = Disk(@"C:\Dev Projects.vhdx", @"D:\", 72, 61, 2);
		Assert.Equal(4, DevDrives.ExtraMinutes([data, projects], null));
		// Measured faster here: less.
		var fast = new DevDrivesState { Runs = [new DevDrivesRun { Disks = [new DevDrivesDiskRun { Outcome = "done", Seconds = 50, BeforeBytes = 146 * GB, WonBytes = 10 * GB }] }] };
		Assert.Equal(2, DevDrives.ExtraMinutes([data, projects], fast)); // 5 seconds a gigabyte: 40 s, and 30 s at least
		// A disk with little to give back, or not measured, takes 30 seconds at least.
		Assert.Equal(1, DevDrives.ExtraMinutes([Disk(@"C:\Small.vhdx", @"F:\", 3, 1, 1)], fast));
		Assert.Equal(1, DevDrives.ExtraMinutes([Disk(@"C:\Unmeasured.vhdx", @"F:\", 70, 10)], null));
		// Far slower: no more than the run may compact, and a minute to put the drive back.
		var slow = new DevDrivesState { Runs = [new DevDrivesRun { Disks = [new DevDrivesDiskRun { Outcome = "done", Seconds = 3600, BeforeBytes = 10 * GB, WonBytes = 2 * GB }] }] };
		Assert.Equal(DevDrives.ShutdownMinutes + 1, DevDrives.ExtraMinutes([data, projects], slow));
		Assert.Equal(1, DevDrives.ExtraMinutes([], null));
		Assert.Equal("a minute", DevDrives.Minutes(1));
		Assert.Equal("5 minutes", DevDrives.Minutes(5));

		// The page has it once the job measures (it's on, this job); before (off, or an older job), it can't know.
		var plan = new DevDrivesPlan { Disks = [data.File, projects.File] };
		JsonElement View(DevDrivesPlan? p, int? installed) => JsonSerializer.SerializeToElement(DevDrives.View(
			new DevDrives.Look([data, projects], p, null, false, new DevDrivesNotes(), Now, installed, DevDrives.JobVersion, true), paths: false, manor: false, pending: null));
		Assert.Equal(4, View(plan, DevDrives.JobVersion).GetProperty("extraMinutes").GetInt32());
		Assert.True(View(plan, DevDrives.JobVersion).GetProperty("measured").GetBoolean());
		Assert.Equal(JsonValueKind.Null, View(null, null).GetProperty("extraMinutes").ValueKind);
		Assert.False(View(null, null).GetProperty("measured").GetBoolean());
		Assert.Equal(JsonValueKind.Null, View(plan, 3).GetProperty("extraMinutes").ValueKind);
	}

	[Fact]
	public void TheScriptAndHeiward_AgreeOnTheNumbers_AndNoServiceRenamesItselfWhileWindowsWaits() {
		string script = Script, service = Service;
		double Number(string name) => double.Parse(Regex.Match(script, @"(?m)^\$" + name + @" = ([\d.]+)$").Groups[1].Value, CultureInfo.InvariantCulture);
		Assert.Equal(DevDrives.ShutdownMinutes, Number("ShutdownMinutes"));
		Assert.Equal(DevDrives.SecondsPerGB, Number("SecondsPerGB"));
		Assert.Equal(DevDrives.LeastSeconds, Number("LeastSeconds"));
		Assert.Contains($"$Showing = \"{Showing}\"", script);
		Assert.Contains(@"$OrderKey = 'HKLM:\SYSTEM\CurrentControlSet\Control'", script);
		// A name changed while Windows waits never reached the screen (2026-12-14): the services never change their own,
		// and the script names the next step's service, not its own.
		Assert.DoesNotContain("ChangeServiceConfigW", service);
		Assert.DoesNotContain("status.txt", script + service);
		Assert.Contains("Set-StepName $next (Step-Line", script);
		Assert.Contains("else { Name-Next $s $step }", script);
		// Each service is told its step on its command line, and passes it on.
		Assert.Contains("$bin = '\"' + $ServiceExe + '\" ' + ($i + 1)", script);
		Assert.Contains("int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out n) && n >= 1) step = n;", service);
		Assert.Contains("\" -Mode Shutdown -Step \" + step.ToString(CultureInfo.InvariantCulture)", service);
		Assert.Contains("'Shutdown' { Do-Run $plan $Step }", script);
	}

	[Fact]
	public void EachStep_MeasuresItsDiskAfresh_BeforeItCompactsIt() {
		// 1.12.6 compacted each disk as Windows gave it, unmeasured: its trim fell back to the file system's, and the first
		// PC's run won 0.53 of the 28 GB it was armed for (2026-12-15).
		if (WindowsPowerShell() == null) return;
		string[] said = RunSteps(RunStubs + """

			# As Windows gives them: a new object each time, never measured.
			function Get-Attached { @($script:Disks | ForEach-Object { [pscustomobject]@{ File = $_.File; FileBytes = $_.FileBytes; WinBytes = 0L; Blocks = $null } }) }
			function Measure-Blocks($s, $disks) {
				foreach ($d in @($disks)) { $d.Blocks = 'measured'; $d.WinBytes = @($script:Disks | Where-Object { $_.File -eq $d.File })[0].WinBytes }
				@($disks)
			}
			function Compact-Disk($plan, $d) {
				[Console]::WriteLine("compacted $($d.File): measured $([bool]$d.Blocks), $($d.WinBytes / 1GB) GB")
				[pscustomobject]@{ file = $d.File; beforeBytes = [long]$d.FileBytes; afterBytes = [long]($d.FileBytes - $d.WinBytes); wonBytes = [long]$d.WinBytes; seconds = 100.0; outcome = 'done'; why = '' }
			}
			Armed; Do-Run $plan 1; Do-Run $plan 2; Say-Runs
			""");
		Assert.Equal([
			@"compacted C:\Dev Data.vhdx: measured True, 43 GB",
			@"compacted C:\Dev Projects.vhdx: measured True, 12 GB",
			"disarmed",
			"runs=1 at=shutdown outcome=done won=55 disks=2 tries=0 ran=False run=False",
		], said.Where(l => !l.StartsWith("named ", StringComparison.Ordinal)));
	}

	[Fact]
	public void TheTrim_TakesWholeBlocks_ByTheDisksMeasure_MeasuringItIfItCameUnmeasured_AndSaysWhyWhenItCant() {
		if (WindowsPowerShell() == null) return;
		string[] said = RunSteps("""
			Add-Type -TypeDefinition @'
			namespace HeiVhd {
				public class Blocks { public bool Mapped { get; set; } public long BlockBytes { get; set; } public long HeldBlocks { get; set; } public Blocks() { BlockBytes = 33554432; HeldBlocks = 100; } }
				public static class Native {
					public static int Flush(string root) { return 0; }
					public static long TrimFreeSpace(string root, long keep, long blockBytes, out long blocks, out int error) {
						System.Console.WriteLine("trim " + root + " by " + (blockBytes > 0 ? (blockBytes >> 20) + " MB blocks" : "the file system"));
						blocks = blockBytes > 0 ? 7 : -1; error = 0; return 40L << 30;
					}
				}
				public static class Disks {
					public static int Answer;
					public static bool MeasureBlocks(System.Management.Automation.PSObject disk, out int error) {
						error = Answer;
						if (Answer != 0) return false;
						disk.Properties["Blocks"].Value = new Blocks { Mapped = true };
						disk.Properties["WinBytes"].Value = 19L << 30;
						return true;
					}
				}
				public static class VirtualDiskFile { public static string Message(int e) { return "error " + e; } }
			}
			'@
			function Disk($blocks) { [pscustomobject]@{ File = 'C:\Dev Data.vhdx'; WinBytes = 0L; Blocks = $blocks; Volumes = @([pscustomobject]@{ Guid = 'E'; Paths = @('E:\') }) } }
			function Logged {
				if (Test-Path $LogFile) { Get-Content $LogFile | ForEach-Object { [Console]::WriteLine('log: ' + ($_ -replace '^\S+ \[\S+\] ', '' -replace 'in [\d.]+ s$', 'in N s')) }; Remove-Item $LogFile }
			}
			[Console]::WriteLine('-- measured')
			Trim-Free (Disk (New-Object HeiVhd.Blocks -Property @{ Mapped = $true })); Logged
			[Console]::WriteLine('-- measured, but its volume''s map isn''t laid out as its disk')
			Trim-Free (Disk (New-Object HeiVhd.Blocks -Property @{ Mapped = $false })); Logged
			[Console]::WriteLine('-- unmeasured')
			Trim-Free (Disk $null); Logged
			[Console]::WriteLine('-- unmeasured, and it can''t be')
			[HeiVhd.Disks]::Answer = 5; Trim-Free (Disk $null); Logged
			""");
		Assert.Equal([
			"-- measured",
			"trim E by 32 MB blocks",
			"log: trimmed 7 whole blocks (0.22 GB) of free space on E in N s",
			"-- measured, but its volume's map isn't laid out as its disk",
			"trim E by the file system",
			@"log: C:\Dev Data.vhdx: its volume's map isn't laid out as its disk, so the file system trims it, not whole blocks",
			"log: the file system trimmed 40 GB of free space on E in N s",
			"-- unmeasured",
			"trim E by 32 MB blocks",
			@"log: C:\Dev Data.vhdx came to its trim unmeasured: measured now, 19 GB in blocks holding no data",
			"log: trimmed 7 whole blocks (0.22 GB) of free space on E in N s",
			"-- unmeasured, and it can't be",
			"trim E by the file system",
			@"log: C:\Dev Data.vhdx came to its trim unmeasured: couldn't measure it (error 5)",
			@"log: C:\Dev Data.vhdx: its blocks weren't measured, so the file system trims it, not whole blocks",
			"log: the file system trimmed 40 GB of free space on E in N s",
		], said);
	}

	[Fact]
	public void TheTrim_TakesWholeBlocks_OnlyWhereTheCountIsLaidOutAsTheDisk_ElseTheFileSystemsTrim() {
		// ReFS's own trims made a Dev Drive's file let go of 2 of 29 free blocks (2026-12-15): the job trims them itself.
		string script = Script;
		int start = script.IndexOf("\nfunction Trim-Free", StringComparison.Ordinal);
		string trim = script[start..script.IndexOf("\n}\n", start, StringComparison.Ordinal)];
		Assert.Contains("$block = if ($d.Blocks -and $d.Blocks.Mapped) { [long]$d.Blocks.BlockBytes } else { 0L }", trim);
		Assert.Contains("[HeiVhd.Native]::TrimFreeSpace($v.Guid, $KeepFreeBytes, $block, [ref]$blocks, [ref]$e)", trim);
		Assert.Contains("the file system's trim instead", trim);
		Assert.Contains("heldBlocks = [long]$b.HeldBlocks; mapped = [bool]$b.Mapped", script);
	}

	[Fact]
	public void TheServicesAndTheList_AndDetailedStatusMessages_FollowArmingOnEveryWayInAndOut() {
		string script = Script;
		string Function(string name) {
			int start = script.IndexOf("\nfunction " + name, StringComparison.Ordinal);
			Assert.True(start >= 0, name);
			return script[start..script.IndexOf("\n}\n", start, StringComparison.Ordinal)];
		}
		string arm = Function("Arm-Restart");
		Assert.True(arm.IndexOf("Register-Task", StringComparison.Ordinal) < arm.IndexOf("Show-Details $s", StringComparison.Ordinal));
		Assert.True(arm.IndexOf("Plan-Steps $s $worth", StringComparison.Ordinal) < arm.IndexOf("Sync-JobService $true", StringComparison.Ordinal));
		string disarm = Function("Disarm");
		Assert.Contains("Hide-Details $s", disarm);
		Assert.Contains("$s.steps = $null; $s.run = $null", disarm);
		string remove = Function("Remove-All");
		Assert.True(remove.IndexOf("Hide-Details (Load-State)", StringComparison.Ordinal) < remove.IndexOf("Remove-Item -LiteralPath $Folder", StringComparison.Ordinal));
		Assert.True(remove.IndexOf("Remove-JobService", StringComparison.Ordinal) < remove.IndexOf("Remove-Item -LiteralPath $Folder", StringComparison.Ordinal));
		Assert.Contains("function Remove-JobService { Sync-JobService $false }", script);
		string ready = Function("Do-Arm");
		Assert.Contains("Sync-Details $s $armed", ready);
		Assert.Contains("Sync-Details $s $false", ready);
		// Armed already: planned afresh, before the services are named and listed.
		Assert.True(ready.IndexOf("if ($armed) { Plan-Steps $s $worth; Save-State $s }", StringComparison.Ordinal) < ready.IndexOf("Sync-JobService $armed", StringComparison.Ordinal));
		// A service is there before its name is listed; a left-over one comes off the list before it goes.
		string sync = Function("Sync-JobService");
		Assert.True(sync.IndexOf("Register-StepService $i $line", StringComparison.Ordinal) < sync.IndexOf("Sync-Order $names", StringComparison.Ordinal));
		Assert.True(sync.IndexOf("Sync-Order $names", StringComparison.Ordinal) < sync.IndexOf("Remove-StepService $svc.Name", StringComparison.Ordinal));
		Assert.Contains(@"$PolicyKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'", script);
		Assert.Contains("'detailsSetUtc', 'detailsWas', 'ranAtShutdownUtc', 'steps', 'run'", script);
	}
}
