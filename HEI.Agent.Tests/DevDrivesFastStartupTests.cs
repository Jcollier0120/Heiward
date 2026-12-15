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
using System.Text.Json;

namespace HEI.Agent.Tests;

/// <summary>
/// A shutdown starts the Dev Drives job too, not only a restart (the owner, 2026-12-14). With Windows' Fast Startup on,
/// Shut down hibernates Windows' own session and the next start resumes it: no boot, so the job's boot task never ran.
/// While it's armed, the job pauses Fast Startup and puts it back after, and only what it changed. The script's own
/// functions run here in Windows PowerShell against a scratch key under HKCU, never Windows' own Fast Startup.
/// </summary>
public sealed class DevDrivesFastStartupTests {
	const long GB = 1L << 30;
	static readonly DateTime Now = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
	static string Script => System.Text.Encoding.UTF8.GetString(DevDrives.Resource("compact.ps1")).ReplaceLineEndings("\n");

	static string? WindowsPowerShell() {
		string ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
		return File.Exists(ps) ? ps : null;
	}

	/// <summary>
	/// Runs <paramref name="steps"/> with compact.ps1's Fast Startup functions (and those they use) loaded from the shipped
	/// script, $PowerKey a scratch key and the state in a scratch folder; each line it writes, in order.
	/// </summary>
	static string[] RunSteps(string steps) {
		string dir = Path.Combine(Path.GetTempPath(), "hei-faststartup-" + Guid.NewGuid().ToString("N"));
		string key = @"Software\HeiwardTests\Power-" + Guid.NewGuid().ToString("N");
		Directory.CreateDirectory(dir);
		try {
			File.WriteAllBytes(Path.Combine(dir, "compact.ps1"), DevDrives.Resource("compact.ps1"));
			string harness = $$"""
				$ErrorActionPreference = 'Stop'
				$Mode = 'Test'
				$Folder = '{{dir}}'
				$StateFile = Join-Path $Folder 'state.json'
				$LogFile = Join-Path $Folder 'log.txt'
				$PowerKey = 'HKCU:\{{key}}'
				New-Item -Path $PowerKey -Force | Out-Null
				$t = $null; $e = $null
				$ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $Folder 'compact.ps1'), [ref]$t, [ref]$e)
				$wanted = 'Now', 'Iso', 'Log', 'Read-Json', 'Write-Json', 'Load-State', 'Save-State', 'Get-FastStartup', 'Set-FastStartup', 'Pause-FastStartup', 'Resume-FastStartup', 'Sync-FastStartup'
				foreach ($f in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
					if ($wanted -contains $f.Name) { . ([scriptblock]::Create($f.Extent.Text)) }
				}
				# Fast Startup as Windows would have it before a case: 1, 0, or $null for no value at all; and no state.
				function Given($value) {
					Remove-Item -LiteralPath $StateFile -ErrorAction SilentlyContinue
					if ($null -eq $value) { Remove-ItemProperty -LiteralPath $PowerKey -Name HiberbootEnabled -ErrorAction SilentlyContinue } else { Set-FastStartup $value }
				}
				# "label=<Fast Startup now>|<the state's note of it>", empty for none.
				function Show($label) { $s = Load-State; "$label=$(Get-FastStartup)|$($s.fastStartupWas)" }
				try {
				{{steps}}
				} finally { Remove-Item -LiteralPath $PowerKey -Recurse -Force -ErrorAction SilentlyContinue }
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
			// The tests' own parent key too, once no other test's case is in it.
			try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(@"Software\HeiwardTests", false); } catch (InvalidOperationException) { /* another case runs */ }
			try { Directory.Delete(dir, true); } catch { }
		}
	}

	[Fact]
	public void On_IsPausedWhileArmed_AndPutBackAfter() {
		if (WindowsPowerShell() == null) return;
		Assert.Equal(new[] { "paused=0|1", "back=1|" }, RunSteps("""
			Given 1
			Pause-FastStartup (Load-State); Show 'paused'
			Resume-FastStartup (Load-State); Show 'back'
			"""));
	}

	[Fact]
	public void AlreadyOff_OrNeverSet_IsUntouched() {
		if (WindowsPowerShell() == null) return;
		Assert.Equal(new[] { "off.armed=0|", "off.after=0|", "none.armed=|", "none.after=|" }, RunSteps("""
			Given 0
			Pause-FastStartup (Load-State); Show 'off.armed'
			Resume-FastStartup (Load-State); Show 'off.after'
			Given $null
			Pause-FastStartup (Load-State); Show 'none.armed'
			Resume-FastStartup (Load-State); Show 'none.after'
			"""));
	}

	[Fact]
	public void ChangedByThePersonMeanwhile_IsLeftAlone() {
		if (WindowsPowerShell() == null) return;
		Assert.Equal(new[] { "on.again=1|1", "on.after=1|", "removed.after=|" }, RunSteps("""
			Given 1
			Pause-FastStartup (Load-State)
			Set-FastStartup 1
			# Get ready again while armed: their Fast Startup stays on.
			Sync-FastStartup (Load-State) $true; Show 'on.again'
			Resume-FastStartup (Load-State); Show 'on.after'
			Given 1
			Pause-FastStartup (Load-State)
			Remove-ItemProperty -LiteralPath $PowerKey -Name HiberbootEnabled
			Resume-FastStartup (Load-State); Show 'removed.after'
			"""));
	}

	[Fact]
	public void PausedOnce_RemembersWhatItWas_NotItsOwnPause() {
		if (WindowsPowerShell() == null) return;
		Assert.Equal(new[] { "twice=0|1", "back=1|" }, RunSteps("""
			Given 1
			Pause-FastStartup (Load-State)
			Pause-FastStartup (Load-State); Show 'twice'
			Resume-FastStartup (Load-State); Show 'back'
			"""));
	}

	[Fact]
	public void Sync_PausesWhileArmed_AndPutsBackWhenNothingIs_KeepingTheRestOfTheState() {
		if (WindowsPowerShell() == null) return;
		Assert.Equal(new[] { "armed=0|1", "runs=1", "disarmed=1|", "runs=1" }, RunSteps("""
			Given 1
			Save-State ([pscustomobject]@{ armedUtc = '2026-12-14T00:00:00Z'; tries = 0; runs = @([pscustomobject]@{ outcome = 'done' }) })
			Sync-FastStartup (Load-State) $true; Show 'armed'; "runs=$(@((Load-State).runs).Count)"
			Sync-FastStartup (Load-State) $false; Show 'disarmed'; "runs=$(@((Load-State).runs).Count)"
			"""));
	}

	[Fact]
	public void EveryWayOut_PutsItBack_AndArmingPausesIt() {
		string script = Script;
		string Function(string name) {
			int start = script.IndexOf("\nfunction " + name, StringComparison.Ordinal);
			Assert.True(start >= 0, name);
			return script[start..script.IndexOf("\n}\n", start, StringComparison.Ordinal)];
		}
		// Armed: paused once the task and the state are saved.
		string arm = Function("Arm-Restart");
		Assert.True(arm.IndexOf("Register-Task", StringComparison.Ordinal) < arm.IndexOf("Pause-FastStartup $s", StringComparison.Ordinal));
		// Disarmed (a run done, failed, skipped or given up; nothing to win back any more): put back.
		Assert.Contains("Resume-FastStartup $s", Function("Disarm"));
		Assert.Contains("Disarm $plan $s", Function("Finish-Run"));
		// Turned off, or Heiward gone: put back before the folder (and its note) goes.
		string remove = Function("Remove-All");
		Assert.True(remove.IndexOf("Resume-FastStartup (Load-State)", StringComparison.Ordinal) < remove.IndexOf("Remove-Item -LiteralPath $Folder", StringComparison.Ordinal));
		// Get ready: paused while armed (a job armed by an older Heiward too), put back when the run never came.
		string ready = Function("Do-Arm");
		Assert.Contains("Sync-FastStartup $s $armed", ready);
		Assert.Contains("Sync-FastStartup $s $false", ready);
		// Repair: as armed.
		Assert.Contains("'Repair' { Repair $plan | Out-Null; Sync-FastStartup (Load-State) (Task-Exists $plan.tasks.restart);", script);
		// Windows' own key, and the note's names, as the state reads them.
		Assert.Contains(@"$PowerKey = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power'", script);
		Assert.Contains("'fastStartupWas', 'fastStartupPausedUtc'", script);
	}

	// ------------------------------------------------------------------ Heiward's side

	static VirtualDisk Disk(string file, string letter, long fileGb, long usedGb) =>
		new(file, [letter], "Dev Data", true, fileGb * GB, 150 * GB, usedGb * GB, (fileGb - usedGb) * GB, (150 - fileGb) * GB, @"C:\", 500 * GB, 200 * GB, 0);

	static DevDrives.Look Look(DevDrivesPlan? plan, DevDrivesState? state = null, int? installed = null, bool fastStartup = true) =>
		new([Disk(@"C:\Dev Data.vhdx", @"E:\", 74, 51)], plan, state, false, new DevDrivesNotes(), Now, installed, DevDrives.JobVersion, fastStartup);

	[Fact]
	public void TheJobsVersion_IsItsScriptsLine_AndThisOneRunsAtAShutdown() {
		Assert.True(DevDrives.JobVersion >= 2);
		Assert.Equal(1, DevDrives.ScriptVersion("# the first job had no version line\n$ErrorActionPreference = 'Stop'\n"));
		Assert.Equal(7, DevDrives.ScriptVersion("$ErrorActionPreference = 'Stop'\r\n$JobVersion = 7\r\n"));
	}

	[Fact]
	public void AnOlderJob_RunsAtARestartOnly_AndIsOfferedTheUpdate() {
		var plan = new DevDrivesPlan { Disks = [@"C:\Dev Data.vhdx"] };
		// Off: turning it on sets up this one.
		Assert.True(Look(null).AtShutdown);
		Assert.False(Look(null).UpdateReady);
		// On, set up by an older Heiward (no version line, or 1).
		Assert.False(Look(plan, installed: 1).AtShutdown);
		Assert.True(Look(plan, installed: 1).UpdateReady);
		Assert.False(Look(plan, installed: null).AtShutdown);
		// On, this one.
		Assert.True(Look(plan, installed: DevDrives.JobVersion).AtShutdown);
		Assert.False(Look(plan, installed: DevDrives.JobVersion).UpdateReady);
	}

	[Fact]
	public void ThePage_IsToldWhenItRuns_AnUpdate_AndFastStartup() {
		var plan = new DevDrivesPlan { Disks = [@"C:\Dev Data.vhdx"] };
		JsonElement View(DevDrives.Look look) => JsonSerializer.SerializeToElement(DevDrives.View(look, paths: false, manor: false, pending: null));
		var off = View(Look(null));
		Assert.True(off.GetProperty("atShutdown").GetBoolean());
		Assert.False(off.GetProperty("update").GetBoolean());
		Assert.Equal("on", off.GetProperty("fastStartup").GetString());
		Assert.Equal("off", View(Look(null, fastStartup: false)).GetProperty("fastStartup").GetString());
		var older = View(Look(plan, new DevDrivesState { ArmedUtc = Now }, installed: 1));
		Assert.False(older.GetProperty("atShutdown").GetBoolean());
		Assert.True(older.GetProperty("update").GetBoolean());
		// Paused by the job: Windows says off, the page says paused.
		var paused = View(Look(plan, new DevDrivesState { ArmedUtc = Now, FastStartupWas = 1, FastStartupPausedUtc = Now }, installed: 2, fastStartup: false));
		Assert.Equal("paused", paused.GetProperty("fastStartup").GetString());
	}

	[Fact]
	public void TheState_ReadsTheNote_AsTheScriptWritesIt() {
		const string written = """
			{ "armedUtc": "2026-12-14T10:00:00Z", "armedBytes": 58308476928, "armedFiles": [ "C:\\Dev Data.vhdx" ], "tries": 0, "lastRunUtc": null, "runs": [],
			  "fastStartupWas": 1, "fastStartupPausedUtc": "2026-12-14T10:00:01Z" }
			""";
		var state = JsonSerializer.Deserialize<DevDrivesState>(written, AgentConfig.Json)!;
		Assert.Equal(1, state.FastStartupWas);
		Assert.True(Look(new DevDrivesPlan { Disks = [@"C:\Dev Data.vhdx"] }, state, installed: 2).FastStartupPaused);
		Assert.False(Look(new DevDrivesPlan { Disks = [@"C:\Dev Data.vhdx"] }, new DevDrivesState(), installed: 2).FastStartupPaused);
	}

	[Fact]
	public void TheWarning_AndTheCard_SayRestartOrShutdown_AndFastStartup() {
		string w = Assert.Single(DevDrives.Warnings(Look(null)));
		Assert.StartsWith(DevDrives.WarningPrefix, w);
		Assert.EndsWith("wins that back at a restart or shutdown when it's worth it.", w);
		string script = ThePage.Asset("app.js").ReplaceLineEndings("\n");
		string card = ThePage.Function(script, "renderDevDrives");
		Assert.Contains("'Until then Heiward pauses Windows\\' Fast Startup, so that one start is a little slower; it\\'s back on after. '", card);
		Assert.Contains("' Heiward has paused Windows\\' Fast Startup until then, so that start is a little slower.'", ThePage.Function(script, "devDrivesArmedNote"));
		Assert.Contains("turn({ on: true, update: true }, 'Update it', 'link')", card);
		Assert.DoesNotContain("Use Restart, not Shut down", card.Replace("!d.atShutdown ? 'Use Restart, not Shut down.", "", StringComparison.Ordinal));
	}
}
