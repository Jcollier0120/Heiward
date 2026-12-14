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
/// The Dev Drives job: which disks are worth a restart, what the page and /api/disk say, and the job's own files (the
/// script and the C# that Windows PowerShell compiles at a restart). Nothing here attaches, detaches or compacts a disk.
/// </summary>
public sealed class DevDrivesTests {
	const long GB = 1L << 30;
	static readonly DateTime Now = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

	static VirtualDisk Disk(string file, string letter, long fileGb, long usedGb, long maxGb = 150, string host = @"C:\", long hostFreeGb = 200, long hostTotalGb = 500, string label = "Dev") {
		long slack = Math.Max(0, (fileGb - usedGb) * GB), grow = Math.Max(0, (maxGb - fileGb) * GB);
		return new VirtualDisk(file, letter.Length > 0 ? [letter] : [], label, true, fileGb * GB, maxGb * GB, usedGb * GB, slack, grow, host, hostTotalGb * GB, hostFreeGb * GB,
			Math.Max(0, grow - hostFreeGb * GB));
	}

	static DevDrives.Look Look(IReadOnlyList<VirtualDisk> disks, DevDrivesPlan? plan = null, DevDrivesState? state = null, bool running = false) =>
		new(disks, plan, state, running, new DevDrivesNotes(), Now);

	[Fact]
	public void ARun_IsWorthIt_OnlyWhenAHostDrivesDisksTogetherReachTheBar_BiggestFirst() {
		var data = Disk(@"C:\Dev Data.vhdx", @"E:\", 74, 51);       // 23 GB
		var projects = Disk(@"C:\Dev Projects.vhdx", @"D:\", 70, 62); // 8 GB
		var tiny = Disk(@"C:\Tiny.vhdx", @"T:\", 2, 2);              // nothing
		var worth = DevDrives.Worth([projects, data, tiny], new DevDrivesPlan());
		Assert.Equal([data.File, projects.File], worth.Select(d => d.File));

		// 8 GB alone on its drive: under the 10 GB bar.
		Assert.Empty(DevDrives.Worth([projects], new DevDrivesPlan()));
		// The same on a host drive under 15% free: the bar is 4 GB.
		var lowHost = Disk(@"C:\Dev Projects.vhdx", @"D:\", 70, 62, hostFreeGb: 40, hostTotalGb: 500);
		Assert.Single(DevDrives.Worth([lowHost], new DevDrivesPlan()));
		// Under a gigabyte to give back: left alone, whatever the rest.
		var small = Disk(@"C:\Small.vhdx", @"S:\", 10, 10);
		Assert.DoesNotContain(DevDrives.Worth([data, small], new DevDrivesPlan()), d => d.File == small.File);
	}

	[Fact]
	public void OnceItsOn_OnlyTheDisksThePersonSaidYesTo_Count() {
		var data = Disk(@"C:\Dev Data.vhdx", @"E:\", 74, 51);
		var other = Disk(@"C:\Other.vhdx", @"O:\", 40, 10);
		var plan = new DevDrivesPlan { Disks = [@"c:\dev data.vhdx"] };
		var look = Look([data, other], plan);
		Assert.Equal([data.File], look.Worth.Select(d => d.File));
		// The card's offer (the job off) counts every one.
		Assert.Equal(2, Look([data, other]).Offer.Count);
	}

	[Fact]
	public void Disks_AreHostDrivesOwnPerHost_NotAddedAcrossDrives() {
		var onC = Disk(@"C:\A.vhdx", @"E:\", 16, 10);              // 6 GB on C:
		var onF = Disk(@"F:\B.vhdx", @"G:\", 16, 10, host: @"F:\"); // 6 GB on F:
		Assert.Empty(DevDrives.Worth([onC, onF], new DevDrivesPlan()));
	}

	[Fact]
	public void TheJobOff_WithEnoughToWinBack_IsOneWarning_ThatNeverStartsWithADrive() {
		var look = Look([Disk(@"C:\Dev Data.vhdx", @"E:\", 74, 51, label: "Dev Data")]);
		string w = Assert.Single(DevDrives.Warnings(look));
		Assert.StartsWith(DevDrives.WarningPrefix, w);
		Assert.Contains("23 GB could come back from E: Dev Data", w);
		// Where to turn it on: the tile at the top of the home page.
		Assert.EndsWith("Turn it on at the top of Heiward's page to win it back at the next restart or shutdown.", w);
		// Not enough: nothing to say.
		Assert.Empty(DevDrives.Warnings(Look([Disk(@"C:\Dev Data.vhdx", @"E:\", 74, 70)])));
		// A drive that can grow more than its host drive has free is information, never a warning.
		var growing = Disk(@"C:\Dev Projects.vhdx", @"D:\", 70, 70, maxGb: 150, hostFreeGb: 18);
		Assert.True(growing.BeyondHostBytes > 0);
		Assert.Empty(DevDrives.Warnings(Look([growing])));
		Assert.Empty(DevDrives.Warnings(Look([growing], new DevDrivesPlan { Disks = [growing.File] }, new DevDrivesState())));
	}

	[Fact]
	public void TheJobOn_WarnsOfAFailedRun_ForAFewDays_AndOfNothingElse() {
		var plan = new DevDrivesPlan { Disks = [@"C:\Dev Data.vhdx"] };
		var disks = new[] { Disk(@"C:\Dev Data.vhdx", @"E:\", 74, 51) };
		Assert.Empty(DevDrives.Warnings(Look(disks, plan, new DevDrivesState())));
		var failed = new DevDrivesState { LastRunUtc = Now.AddDays(-1), Runs = [new DevDrivesRun { EndedUtc = Now.AddDays(-1), Outcome = "failed", Why = "Windows couldn't compact the drive's file." }] };
		string w = Assert.Single(DevDrives.Warnings(Look(disks, plan, failed)));
		Assert.StartsWith(DevDrives.WarningPrefix, w);
		Assert.EndsWith("Windows couldn't compact the drive's file.", w);
		failed.Runs[0].EndedUtc = Now.AddDays(-10);
		Assert.Empty(DevDrives.Warnings(Look(disks, plan, failed)));
		// A run still under way (or one a restart cut short) is a drive to put back.
		Assert.Contains(DevDrives.Warnings(Look(disks, plan, new DevDrivesState(), running: true)), x => x.Contains("isn't attached as it was"));
	}

	[Fact]
	public void TheDiskAnswer_CarriesTheVirtualDisksAndTheJob_AndItsWarnings() {
		var drives = new List<DiskDrive> { DiskWatch.DriveOf(@"C:\", "OS", 500 * GB, 200 * GB) };
		var look = Look([Disk(@"C:\Dev Data.vhdx", @"E:\", 74, 51)]);
		var json = JsonSerializer.SerializeToElement(DiskWatch.Answer(null, drives, look));
		Assert.Equal("warn", json.GetProperty("status").GetString());
		var disk = json.GetProperty("virtualDisks")[0];
		Assert.Equal(@"C:\Dev Data.vhdx", disk.GetProperty("file").GetString());
		Assert.Equal(23 * GB, disk.GetProperty("slackBytes").GetInt64());
		var winBack = json.GetProperty("winBack");
		Assert.False(winBack.GetProperty("on").GetBoolean());
		Assert.Equal(23 * GB, winBack.GetProperty("worthBytes").GetInt64());

		// A PC without such disks: an empty list, no job, and the answer as before.
		var none = JsonSerializer.SerializeToElement(DiskWatch.Answer(null, drives, Look([])));
		Assert.Equal(0, none.GetProperty("virtualDisks").GetArrayLength());
		Assert.Equal(JsonValueKind.Null, none.GetProperty("winBack").ValueKind);
		Assert.Equal("ok", none.GetProperty("status").GetString());
	}

	[Fact]
	public void ThePagesView_IsNullWithoutDisks_AndShowsFilesOnlyInDeveloperMode() {
		Assert.Null(DevDrives.View(Look([]), paths: true, manor: false, pending: null));
		var look = Look([Disk(@"C:\Dev Data.vhdx", @"E:\", 74, 51, label: "Dev Data")]);
		var plain = JsonSerializer.SerializeToElement(DevDrives.View(look, paths: false, manor: true, pending: null));
		var disk = plain.GetProperty("disks")[0];
		Assert.Equal(JsonValueKind.Null, disk.GetProperty("file").ValueKind);
		Assert.Equal("E: Dev Data", disk.GetProperty("name").GetString());
		Assert.Equal(23 * GB, plain.GetProperty("worthBytes").GetInt64());
		Assert.True(plain.GetProperty("manor").GetBoolean());
		var dev = JsonSerializer.SerializeToElement(DevDrives.View(look, paths: true, manor: false, pending: "on"));
		Assert.Equal(@"C:\Dev Data.vhdx", dev.GetProperty("disks")[0].GetProperty("file").GetString());
		Assert.Equal("on", dev.GetProperty("pending").GetString());
	}

	[Fact]
	public void AfterARun_TheNextWaitsItsDays() {
		var plan = new DevDrivesPlan { Disks = [@"C:\Dev Data.vhdx"] };
		var state = new DevDrivesState { LastRunUtc = Now.AddDays(-1) };
		Assert.Equal(Now.AddDays(2), Look([], plan, state).WaitsUntilUtc);
		state.LastRunUtc = Now.AddDays(-4);
		Assert.Null(Look([], plan, state).WaitsUntilUtc);
	}

	[Fact]
	public void ARunsNotification_SaysWhatCameBack_OrWhyNot() {
		Assert.Equal("Won back 23 GB from your Dev Drives", DevDrives.Told(new DevDrivesRun { Outcome = "done", WonBytes = 23 * GB, Seconds = 70 })!.Value.Title);
		Assert.Null(DevDrives.Told(new DevDrivesRun { Outcome = "done", WonBytes = 0 }));
		Assert.Contains("as they were", DevDrives.Told(new DevDrivesRun { Outcome = "failed", Why = "Windows wouldn't let the drive go." })!.Value.Body);
		Assert.Null(DevDrives.Told(new DevDrivesRun { Outcome = "skipped" }));
	}

	[Fact]
	public void ADisksName_IsItsLettersAndLabel() {
		Assert.Equal("E: Dev Data", Disk(@"C:\Dev Data.vhdx", @"E:\", 1, 1, label: "Dev Data").Name);
		Assert.Equal("Dev Data", Disk(@"C:\Dev Data.vhdx", "", 1, 1, label: "Dev Data").Name);
		Assert.Equal("Scratch", Disk(@"C:\Scratch.vhdx", "", 1, 1, label: "").Name);
	}

	[Fact]
	public void ThePlan_IsWrittenInTheNamesTheScriptReads_AndTheState_ReadAsTheScriptWritesIt() {
		var plan = JsonSerializer.SerializeToElement(new DevDrivesPlan { Disks = [@"C:\Dev Data.vhdx"], Users = ["S-1-5-21-1-2-3-1001"] }, AgentConfig.Json);
		foreach (string name in new[] { "disks", "users", "heiward", "worthBytes", "lowHostWorthBytes", "lowHostPercent", "minDiskBytes", "everyDays", "maxTries" })
			Assert.True(plan.TryGetProperty(name, out _), name);
		Assert.Equal(DevDrives.ReadyTask, plan.GetProperty("tasks").GetProperty("ready").GetString());
		Assert.Equal(DevDrives.RestartTask, plan.GetProperty("tasks").GetProperty("restart").GetString());

		// As compact.ps1's ConvertTo-Json wrote it on a scratch disk's run.
		const string written = """
			{
			    "armedUtc":  null, "armedBytes":  null, "armedFiles":  null, "tries":  0,
			    "lastRunUtc":  "2026-11-28T23:16:54Z",
			    "runs":  [ { "startedUtc":  "2026-11-28T23:16:22Z", "endedUtc":  "2026-11-28T23:16:54Z", "seconds":  31.7, "outcome":  "done", "why":  "", "wonBytes":  2147483648,
			                 "disks":  [ { "file":  "C:\\HeiwardScratch\\two.vhdx", "letters":  [ "S:\\" ], "label":  "Scratch Two", "beforeBytes":  4970250240,
			                               "afterBytes":  2822766592, "wonBytes":  2147483648, "seconds":  1.4, "outcome":  "done", "why":  "" } ] } ]
			}
			""";
		var state = JsonSerializer.Deserialize<DevDrivesState>(written, AgentConfig.Json)!;
		Assert.Null(state.ArmedUtc);
		Assert.Equal(2 * GB, state.Runs[0].WonBytes);
		Assert.Equal("Scratch Two", state.Runs[0].Disks[0].Label);
		Assert.Equal(new DateTime(2026, 11, 28, 23, 16, 54, DateTimeKind.Utc), state.LastRunUtc!.Value.ToUniversalTime());
	}

	static string? WindowsPowerShell() {
		string ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
		return File.Exists(ps) ? ps : null;
	}

	static (int Code, string Output) RunPowerShell(string command) {
		var psi = new ProcessStartInfo(WindowsPowerShell()!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
		foreach (string a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command }) psi.ArgumentList.Add(a);
		using var p = Process.Start(psi)!;
		string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
		p.WaitForExit();
		return (p.ExitCode, output);
	}

	[Fact]
	public void TheNativeCode_ShippedInHei_CompilesWithWindowsPowerShellsCSharp5_AsTheRestartRunsIt() {
		if (WindowsPowerShell() == null) return; // not on Windows' own PowerShell: nothing to check against
		string dir = Path.Combine(Path.GetTempPath(), "hei-devdrives-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		try {
			string file = Path.Combine(dir, "VhdNative.cs");
			File.WriteAllBytes(file, DevDrives.Resource("VhdNative.cs"));
			var (code, output) = RunPowerShell($"$ErrorActionPreference = 'Stop'; Add-Type -Path '{file}' -IgnoreWarnings; [HeiVhd.Disks]::Attached().GetType().Name");
			Assert.True(code == 0, output);
			Assert.Contains("List", output);
		}
		finally { try { Directory.Delete(dir, true); } catch { } }
	}

	[Fact]
	public void TheJobsScript_ShippedInHei_ParsesInWindowsPowerShell() {
		if (WindowsPowerShell() == null) return;
		string dir = Path.Combine(Path.GetTempPath(), "hei-devdrives-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		try {
			string file = Path.Combine(dir, "compact.ps1");
			File.WriteAllBytes(file, DevDrives.Resource("compact.ps1"));
			var (code, output) = RunPowerShell($"$t = $null; $e = $null; [void][System.Management.Automation.Language.Parser]::ParseFile('{file}', [ref]$t, [ref]$e); if ($e) {{ $e | ForEach-Object {{ $_.Message }}; exit 1 }}; 'parsed'");
			Assert.True(code == 0, output);
		}
		finally { try { Directory.Delete(dir, true); } catch { } }
	}
}
