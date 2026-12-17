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
	public void OnceTheJobMeasures_ItGoesByWhatCanReallyComeBack_NotTheFilesUnusedSpace() {
		// This PC (2026-12-15): E: 39 GB and D: 11 GB more than they used, of which 8 and 1.7 GB came back: data in most blocks.
		var data = Disk(@"C:\Dev Data.vhdx", @"E:\", 74, 35) with { WinBytes = 8 * GB };
		var projects = Disk(@"C:\Dev Projects.vhdx", @"D:\", 72, 61) with { WinBytes = 17 * GB / 10 };
		var plan = new DevDrivesPlan { Disks = [data.File, projects.File] };
		// Off: the offer can only go by the files' unused space, the most that could come back.
		Assert.Equal(50 * GB, Look([data, projects]).WorthBytes);
		// On, with the job that measures: 9.7 GB, under the 10 GB bar: not worth a restart.
		var on = new DevDrives.Look([data, projects], plan, null, false, new DevDrivesNotes(), Now, DevDrives.JobVersion, DevDrives.JobVersion);
		Assert.True(on.Measures);
		Assert.Empty(on.Worth);
		Assert.Equal(0, on.WorthBytes);
		// More can come back on E: now: E: alone is worth it (D: has more than a gigabyte too, so it comes along).
		var more = new DevDrives.Look([data with { WinBytes = 9 * GB }, projects], plan, null, false, new DevDrivesNotes(), Now, DevDrives.JobVersion, DevDrives.JobVersion);
		Assert.Equal([data.File, projects.File], more.Worth.Select(d => d.File));
		Assert.Equal(9 * GB + 17 * GB / 10, more.WorthBytes);
		JsonElement view = JsonSerializer.SerializeToElement(DevDrives.View(more, paths: false, manor: false, pending: null));
		Assert.True(view.GetProperty("measured").GetBoolean());
		Assert.Equal(9 * GB, view.GetProperty("disks")[0].GetProperty("winBytes").GetInt64());
		Assert.Equal(39 * GB, view.GetProperty("disks")[0].GetProperty("slackBytes").GetInt64());
		// A disk the job hasn't measured counts for nothing: the job asks "Get ready" to measure it.
		var unmeasured = new DevDrives.Look([data with { WinBytes = null }, projects], plan, null, false, new DevDrivesNotes(), Now, DevDrives.JobVersion, DevDrives.JobVersion);
		Assert.True(unmeasured.Unmeasured);
		Assert.Empty(unmeasured.Worth);
		Assert.False(more.Unmeasured);
		// An older job goes by the files' unused space, as it does itself.
		var older = new DevDrives.Look([data, projects], plan, null, false, new DevDrivesNotes(), Now, 3, DevDrives.JobVersion);
		Assert.False(older.Measures);
		Assert.Equal(50 * GB, older.WorthBytes);
	}

	[Fact]
	public void WhatTheJobMeasured_IsWhatCanComeBack_WhileItsFileIsNoSmallerThanThen() {
		var data = Disk(@"C:\Dev Data.vhdx", @"E:\", 71, 35);
		DevDrivesBlocks Measure(long fileGb, long freeGb, int error = 0) =>
			new() { File = @"c:\dev data.vhdx", FileBytes = fileGb * GB, FreeBytes = freeGb * GB, BlockBytes = 32L << 20, Error = error };
		VirtualDisk Win(params DevDrivesBlocks[] blocks) => DevDrives.Measured([data], new DevDrivesState { Blocks = [.. blocks] })[0];
		Assert.Equal(5 * GB, Win(Measure(71, 5)).WinBytes);
		// Grown since (new data in new blocks): what it measured still holds.
		Assert.Equal(5 * GB, Win(Measure(66, 5)).WinBytes);
		// Smaller since (compacted): out of date.
		Assert.Null(Win(Measure(74, 8)).WinBytes);
		// Its maps couldn't be read: nothing known.
		Assert.Null(Win(Measure(71, 5, error: 5)).WinBytes);
		// Never more than the file holds beyond what its drive uses now.
		Assert.Equal(36 * GB, Win(Measure(71, 40)).WinBytes);
		Assert.Null(DevDrives.Measured([data], null)[0].WinBytes);
		Assert.Null(DevDrives.Measured([data], new DevDrivesState())[0].WinBytes);
		// As compact.ps1 writes it.
		var state = JsonSerializer.Deserialize<DevDrivesState>("""
			{ "tries": 0, "runs": [], "blocks": [ { "file": "C:\\Dev Data.vhdx", "fileBytes": 76235669504, "usedBytes": 38031724544, "dataBytes": 66571993088,
			  "freeBytes": 9663676416, "blockBytes": 33554432, "measuredUtc": "2026-12-15T01:00:00Z", "error": 0 } ] }
			""", AgentConfig.Json)!;
		Assert.Equal(9663676416, DevDrives.Measured([data], state)[0].WinBytes);
	}

	[Fact]
	public void ABlockHoldingOneCluster_IsKept_AndOnlyWholeFreeBlocksComeBack() {
		const long MB = 1L << 20, Block = 32 * MB, Cluster = 4096;
		// A volume 16 MB into its disk (as Windows partitions a Dev Drive), 4 KB clusters: 8192 a block.
		var data = new bool[8];
		var bits = new byte[(6 * Block / Cluster) / 8];
		void Set(long cluster) => bits[cluster / 8] |= (byte)(1 << (int)(cluster % 8));
		Set(0);                                    // 16 MB in: block 0
		Set(4096);                                 // 32 MB in: block 1's first cluster
		Set(3 * 8192 + 4095);                      // 128 MB less 4 KB in: block 3's last cluster
		Set(5 * 8192 + 100);                       // block 5
		HeiVhd.Native.Mark(bits, 0, bits.Length * 8, Cluster, 16 * MB, Block, data);
		Assert.Equal([true, true, false, true, false, true, false, false], data);
		// A piece of the map further in, and its last byte past the volume's end: those bits don't count.
		var tail = new bool[8];
		var piece = new byte[] { 0x01, 0xFF };
		HeiVhd.Native.Mark(piece, 2 * 8192 - 4096, 9, Cluster, 16 * MB, Block, tail);
		Assert.Equal([false, false, true, false, false, false, false, false], tail);

		// What a compaction can give back: the file's whole blocks beyond those holding data and its headers.
		// E:'s file now, 71.27 GB: with data in 1900 of its blocks, 223 whole blocks can come back (7.0 GB).
		var b = new HeiVhd.Blocks { BlockBytes = Block, DataBlocks = 1900, FileBytes = 71273807872, HeaderBytes = HeiVhd.Disks.VhdxHeaderBytes };
		Assert.Equal(223 * Block, b.FreeBytes);
		// With data in all 2124 of them, nothing (what compaction left it at, 2026-12-15).
		Assert.Equal(0, new HeiVhd.Blocks { BlockBytes = Block, DataBlocks = 2124, FileBytes = 71273807872, HeaderBytes = HeiVhd.Disks.VhdxHeaderBytes }.FreeBytes);
		Assert.Equal(0, new HeiVhd.Blocks { BlockBytes = Block, DataBlocks = 3000, FileBytes = 71273807872 }.FreeBytes);
		// When the disk says which blocks its file holds: exactly those holding no data (E: after the first run, 599 of 2124).
		var exact = new HeiVhd.Blocks { BlockBytes = Block, DataBlocks = 1545, FileBytes = 71273807872, HeaderBytes = HeiVhd.Disks.VhdxHeaderBytes, HeldBlocks = 2124, FreeBlocks = 599, DataUnheld = 20 };
		Assert.Equal(599 * Block, exact.FreeBytes);
		Assert.True(exact.Mapped);
		// D:'s: 299 of 2245 blocks, but its 70.00 GB file keeps 1946 blocks: 9.19 GB can come back, not 9.34.
		var d = new HeiVhd.Blocks { BlockBytes = Block, DataBlocks = 1980, FileBytes = 75166121984, HeldBlocks = 2245, FreeBlocks = 299, DataUnheld = 34 };
		Assert.Equal(75166121984 - 1946 * Block, d.FreeBytes);
		// Many blocks holding data the file doesn't hold: the volume's map isn't laid out as the disk, so no trimming through it.
		Assert.False(new HeiVhd.Blocks { BlockBytes = Block, DataBlocks = 1545, HeldBlocks = 2124, DataUnheld = 400 }.Mapped);
		Assert.False(new HeiVhd.Blocks { BlockBytes = Block, DataBlocks = 1545 }.Mapped);

		// The blocks a file's clusters cover whole, its runs joined where they touch (ReFS splits them at its 64 MB bands).
		var runs = new List<long[]> { new[] { 64 * MB, 96 * MB }, new[] { 16 * MB, 64 * MB }, new[] { 200 * MB, 210 * MB }, new[] { 300 * MB, 400 * MB } };
		List<long[]> joined = HeiVhd.Native.Join(runs);
		Assert.Equal([16 * MB, 96 * MB], joined[0]);
		Assert.Equal(3, joined.Count);
		// 16 MB into the disk: the volume's 16-96 MB are the disk's 32-112 MB, blocks 1 and 2; 300-400 MB, blocks 10 to 12.
		Assert.Equal([[1L, 3L], [10L, 13L]], HeiVhd.Native.WholeBlocks(joined, 16 * MB, Block));

		// A disk not measured promises nothing; measured, never more than its slack.
		var disk = new HeiVhd.Disk { FileBytes = 74 * GB };
		disk.Volumes.Add(new HeiVhd.Volume { TotalBytes = 75 * GB, FreeBytes = 40 * GB, Known = true });
		Assert.Equal(39 * GB, disk.SlackBytes);
		Assert.Equal(0, disk.WinBytes);
		disk.Blocks = new HeiVhd.Blocks { BlockBytes = Block, DataBlocks = 2112, FileBytes = 74 * GB, HeaderBytes = HeiVhd.Disks.VhdxHeaderBytes };
		Assert.Equal(74 * GB - 2112 * Block - Block, disk.WinBytes); // 8 MB of headers keep a block's worth back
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
		// Off, Heiward can't measure what can really come back (only the job can, as SYSTEM): it promises nothing.
		Assert.Contains("the files of E: Dev Data hold 23 GB more than they use, and some of it could come back.", w);
		Assert.DoesNotContain("23 GB could come back", w);
		// Where to turn it on: the tile at the top of the home page.
		Assert.EndsWith("Turn it on at the top of Heiward's page: it measures how much can, and wins that back at a restart or shutdown when it's worth it.", w);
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
	public void AfterARun_TheNextWaitsNothing_UnlessThePersonChoseDays() {
		var plan = new DevDrivesPlan { Disks = [@"C:\Dev Data.vhdx"] };
		var state = new DevDrivesState { LastRunUtc = Now.AddHours(-1) };
		// The default (the owner, 2026-12-17): no wait, whenever enough can come back.
		Assert.Equal(0, plan.EveryDays);
		Assert.Null(Current(plan, state).WaitsUntilUtc);
		// The person's days, from the last run.
		plan.EveryDays = 3;
		state.LastRunUtc = Now.AddDays(-1);
		Assert.Equal(Now.AddDays(2), Current(plan, state).WaitsUntilUtc);
		Assert.False(Current(plan, state).WaitsAfterMiss);
		state.LastRunUtc = Now.AddDays(-4);
		Assert.Null(Current(plan, state).WaitsUntilUtc);
	}

	/// <summary>A look with this Heiward's job set up (version 6 on: it goes by the card's choice).</summary>
	static DevDrives.Look Current(DevDrivesPlan plan, DevDrivesState? state = null, IReadOnlyList<VirtualDisk>? disks = null) =>
		new(disks ?? [], plan, state, false, new DevDrivesNotes(), Now, DevDrives.JobVersion, DevDrives.JobVersion);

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
