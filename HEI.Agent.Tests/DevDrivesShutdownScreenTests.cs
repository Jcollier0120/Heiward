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
/// Dev Drive space, not to turn off the PC, what it's doing and roughly how long is left; and the card says beforehand
/// how much longer the next shutdown or restart takes. Windows names the service it waits for when "Display highly
/// detailed status messages" is on: the job turns that on only while armed and puts it back as it was, as it does Fast
/// Startup, and the service's name is the run's line. Nothing here changes Windows' own settings: the policy key is a
/// scratch one under HKCU.
/// </summary>
public sealed class DevDrivesShutdownScreenTests {
	const long GB = 1L << 30;
	static readonly DateTime Now = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
	static string Script => System.Text.Encoding.UTF8.GetString(DevDrives.Resource("compact.ps1")).ReplaceLineEndings("\n");
	static string Service => System.Text.Encoding.UTF8.GetString(DevDrives.Resource("service.cs"));

	static string? WindowsPowerShell() {
		string ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
		return File.Exists(ps) ? ps : null;
	}

	static readonly string[] Wanted = ["Now", "Iso", "Log", "Read-Json", "Write-Json", "Load-State", "Save-State", "Get-Details", "Show-Details", "Hide-Details", "Sync-Details",
		"Get-Rate", "Estimate-Seconds", "Left-Text", "Say"];

	/// <summary>
	/// Runs <paramref name="steps"/> in Windows PowerShell with compact.ps1's own variables and the functions above, from
	/// the shipped script; its folder and $PolicyKey scratch ones. Each line it writes, in order.
	/// </summary>
	static string[] RunSteps(string steps) {
		string dir = Path.Combine(Path.GetTempPath(), "hei-screen-" + Guid.NewGuid().ToString("N"));
		string key = @"Software\HeiwardTests\Policy-" + Guid.NewGuid().ToString("N");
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
				function Screen { if (Test-Path -LiteralPath $StatusFile) { Get-Content -LiteralPath $StatusFile -Raw -Encoding UTF8 } else { '(none)' } }
				try {
				{{steps}}
				} finally { Remove-Item -LiteralPath $PolicyKey -Recurse -Force -ErrorAction SilentlyContinue }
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
			try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, false); } catch { }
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
	public void TheScreen_SaysItsHeiward_NotToTurnOffThePC_WhichDrive_HowFar_AndHowLongIsLeft() {
		if (WindowsPowerShell() == null) return;
		string[] said = RunSteps("""
			Screen
			Say 'compacting' 100; Screen
			$script:ShuttingDown = $true
			$script:Until = (Get-Date).AddMinutes(10)
			$script:Saying = 'D: Dev Projects (1 of 2): '
			$script:Ahead = 150
			Say 'compacting, 40%' 30; Screen
			$script:Ahead = 0
			Say 'putting the drive back' 15; Screen
			Say 'compacting, 1%' 75; Screen
			# Never past when it stops compacting: then it puts the drive back.
			$script:Until = (Get-Date).AddMinutes(2)
			Say 'compacting, 2%' 3000; Screen
			""");
		Assert.Equal([
			"(none)", // not as Windows shuts down: nothing for the screen
			"(none)",
			"Heiward is giving back Dev Drive space. Don't turn off your PC. D: Dev Projects (1 of 2): compacting, 40%. About 3 minutes left.",
			"Heiward is giving back Dev Drive space. Don't turn off your PC. D: Dev Projects (1 of 2): putting the drive back. Less than a minute left.",
			"Heiward is giving back Dev Drive space. Don't turn off your PC. D: Dev Projects (1 of 2): compacting, 1%. About 2 minutes left.",
			"Heiward is giving back Dev Drive space. Don't turn off your PC. D: Dev Projects (1 of 2): compacting, 2%. About 3 minutes left.",
		], said);
		// Windows allows a service's name 256 characters: the longest line fits.
		Assert.True(said.Max(s => s.Length) < 200);
	}

	[Fact]
	public void LeftText_SaysMinutesAsAPersonWould() {
		if (WindowsPowerShell() == null) return;
		Assert.Equal(["Less than a minute left.", "About a minute left.", "About 2 minutes left.", "About 10 minutes left."],
			RunSteps("Left-Text 20; Left-Text 60; Left-Text 61; Left-Text 600"));
	}

	[Fact]
	public void TheScriptAndHeiward_EstimateADiskAlike_FromTheRunsMeasuredHere() {
		if (WindowsPowerShell() == null) return;
		// No run yet: the default rate. Two done disks: their seconds over their gigabytes. Others don't count.
		string[] said = RunSteps("""
			$s = [pscustomobject]@{ runs = @() }
			"none=$(Get-Rate $s)"
			$s = [pscustomobject]@{ runs = @(
				[pscustomobject]@{ disks = @([pscustomobject]@{ outcome = 'done'; seconds = 90; beforeBytes = 60GB }, [pscustomobject]@{ outcome = 'failed'; seconds = 500; beforeBytes = 10GB }) },
				[pscustomobject]@{ disks = @([pscustomobject]@{ outcome = 'done'; seconds = 30; beforeBytes = 20GB }) }) }
			"measured=$(Get-Rate $s)"
			"small=$(Estimate-Seconds ([pscustomobject]@{ FileBytes = 2GB }) 1.5)"
			"big=$(Estimate-Seconds ([pscustomobject]@{ FileBytes = 72GB }) 1.5)"
			""");
		Assert.Equal(["none=2", "measured=1.5", "small=30", "big=108"], said);
		var state = new DevDrivesState {
			Runs = [
				new DevDrivesRun { Disks = [new DevDrivesDiskRun { Outcome = "done", Seconds = 90, BeforeBytes = 60 * GB }, new DevDrivesDiskRun { Outcome = "failed", Seconds = 500, BeforeBytes = 10 * GB }] },
				new DevDrivesRun { Disks = [new DevDrivesDiskRun { Outcome = "done", Seconds = 30, BeforeBytes = 20 * GB }] },
			],
		};
		Assert.Equal(DevDrives.SecondsPerGB, DevDrives.Rate(null));
		Assert.Equal(1.5, DevDrives.Rate(state), 6);
	}

	static VirtualDisk Disk(string file, string letter, long fileGb, long usedGb) =>
		new(file, [letter], "Dev", true, fileGb * GB, 150 * GB, usedGb * GB, (fileGb - usedGb) * GB, (150 - fileGb) * GB, @"C:\", 474 * GB, 39 * GB, 0);

	[Fact]
	public void TheCard_SaysHowMuchLongerTheNextShutdownTakes_NeverMoreThanARunMayTake() {
		// This PC's two Dev Drives (2026-12-14): files of 74 and 72 GB. Before any run, 2 s a gigabyte: about 5 minutes.
		VirtualDisk data = Disk(@"C:\Dev Data.vhdx", @"E:\", 74, 31), projects = Disk(@"C:\Dev Projects.vhdx", @"D:\", 72, 60);
		Assert.Equal(5, DevDrives.ExtraMinutes([data, projects], null));
		// Measured faster here: less.
		var fast = new DevDrivesState { Runs = [new DevDrivesRun { Disks = [new DevDrivesDiskRun { Outcome = "done", Seconds = 73, BeforeBytes = 146 * GB }] }] };
		Assert.Equal(2, DevDrives.ExtraMinutes([data, projects], fast)); // half a second a gigabyte: 37 + 36 s
		// A small disk takes 30 seconds at least.
		Assert.Equal(1, DevDrives.ExtraMinutes([Disk(@"C:\Small.vhdx", @"F:\", 3, 1)], fast));
		// Far slower: no more than the run may compact, and a minute to put the drive back.
		var slow = new DevDrivesState { Runs = [new DevDrivesRun { Disks = [new DevDrivesDiskRun { Outcome = "done", Seconds = 3600, BeforeBytes = 10 * GB }] }] };
		Assert.Equal(DevDrives.ShutdownMinutes + 1, DevDrives.ExtraMinutes([data, projects], slow));
		Assert.Equal(1, DevDrives.ExtraMinutes([], null));
		Assert.Equal("a minute", DevDrives.Minutes(1));
		Assert.Equal("5 minutes", DevDrives.Minutes(5));

		// The page has it, on and off.
		var look = new DevDrives.Look([data, projects], null, null, false, new DevDrivesNotes(), Now, null, DevDrives.JobVersion, true);
		JsonElement view = JsonSerializer.SerializeToElement(DevDrives.View(look, paths: false, manor: false, pending: null));
		Assert.Equal(5, view.GetProperty("extraMinutes").GetInt32());
	}

	[Fact]
	public void TheScriptAndHeiward_AgreeOnTheNumbers_AndTheServiceShowsTheScriptsLine() {
		string script = Script, service = Service;
		double Number(string name) => double.Parse(Regex.Match(script, @"(?m)^\$" + name + @" = ([\d.]+)$").Groups[1].Value, CultureInfo.InvariantCulture);
		Assert.Equal(DevDrives.ShutdownMinutes, Number("ShutdownMinutes"));
		Assert.Equal(DevDrives.SecondsPerGB, Number("SecondsPerGB"));
		Assert.Equal(DevDrives.LeastSeconds, Number("LeastSeconds"));
		string Const(string name) => Regex.Match(service, "public const string " + name + " = \"([^\"]*)\";").Groups[1].Value;
		Assert.Contains($"$ServiceDisplayName = '{Const("DisplayName")}'", script);
		Assert.Contains($"$Showing = \"{Const("Starting")}\"", script);
		Assert.Contains($"$StatusFile = Join-Path $Folder '{Const("StatusFile")}'", script);
		// The service: its name the line, while the run works; its own name again after, whatever happened.
		Assert.Contains("ChangeServiceConfigW(service, NoChange, NoChange, NoChange, null, null, IntPtr.Zero, null, null, null, text)", service);
		Assert.Contains("finally { Show(DisplayName); }", service);
		Assert.Contains("if (line != null && line != shown) { shown = line; Show(line); }", service);
		// A run cut short (the power went) left the name saying so: Get ready puts it back.
		Assert.Contains("Set-Service -Name $ServiceName -DisplayName $ServiceDisplayName", script);
	}

	[Fact]
	public void DetailedStatusMessages_FollowArmingOnEveryWayInAndOut() {
		string script = Script;
		string Function(string name) {
			int start = script.IndexOf("\nfunction " + name, StringComparison.Ordinal);
			Assert.True(start >= 0, name);
			return script[start..script.IndexOf("\n}\n", start, StringComparison.Ordinal)];
		}
		string arm = Function("Arm-Restart");
		Assert.True(arm.IndexOf("Register-Task", StringComparison.Ordinal) < arm.IndexOf("Show-Details $s", StringComparison.Ordinal));
		Assert.Contains("Hide-Details $s", Function("Disarm"));
		string remove = Function("Remove-All");
		Assert.True(remove.IndexOf("Hide-Details (Load-State)", StringComparison.Ordinal) < remove.IndexOf("Remove-Item -LiteralPath $Folder", StringComparison.Ordinal));
		string ready = Function("Do-Arm");
		Assert.Contains("Sync-Details $s $armed", ready);
		Assert.Contains("Sync-Details $s $false", ready);
		Assert.Contains(@"$PolicyKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'", script);
		Assert.Contains("'detailsSetUtc', 'detailsWas', 'ranAtShutdownUtc'", script);
		// What the screen says comes from every step of a disk, and how far a compaction is.
		string compact = Function("Compact-Disk");
		foreach (string step in new[] { "Say 'getting ready'", "Say 'clearing its free space'", "Say 'compacting'", "Say \"compacting, $p%\"", "Say 'putting the drive back'" })
			Assert.Contains(step, compact);
		Assert.Contains("$f.Compact($stop, $percent)", compact);
	}
}
