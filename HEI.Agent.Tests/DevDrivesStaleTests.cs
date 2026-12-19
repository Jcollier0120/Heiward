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

using System.Text.Json;
using Jint;

namespace HEI.Agent.Tests;

/// <summary>
/// A Dev Drive's measure gone out of date. On the owner's PC (2026-12-19) the card said "D: Developer Projects: 1.2 GB can
/// come back" and "Next: once 10.0 GB or more can come back" while D:'s file had grown from about 83 GB to 129.6 GB: the
/// measure was from the last run, only the job (as SYSTEM) can take another, and Heiward asked it only when the old measure
/// said enough could come back. Asked by hand, it armed 43.62 GB at once. So the page tells from what it reads itself (the
/// file's size, the drive's used space) that the measure is out of date, asks the job to measure again (at most hourly),
/// and the card says so in place of the old number. Nothing here runs the job, arms or compacts.
/// </summary>
public sealed class DevDrivesStaleTests {
	const long GB = 1L << 30;
	const string File = @"C:\Dev Projects.vhdx";
	static readonly DateTime Now = new(2026, 12, 19, 16, 40, 0, DateTimeKind.Utc);
	static readonly DateTime MeasuredAt = new(2026, 12, 18, 23, 1, 6, DateTimeKind.Utc);

	static VirtualDisk Disk(long fileBytes, long usedBytes, long hostFreeGb = 200, long hostTotalGb = 500) =>
		new(File, [@"D:\"], "Developer Projects", true, fileBytes, 200 * GB, usedBytes, Math.Max(0, fileBytes - usedBytes), Math.Max(0, 200 * GB - fileBytes),
			@"C:\", hostTotalGb * GB, hostFreeGb * GB, 0);

	/// <summary>state.json's block measure, as compact.ps1's Measure-Blocks writes it: what it found, and the file's size and used space then.</summary>
	static DevDrivesState Measure(long fileBytes, long usedBytes, long freeBytes, DateTime? at = null) => new() {
		LastRunUtc = MeasuredAt,
		Blocks = [new DevDrivesBlocks { File = File, FileBytes = fileBytes, UsedBytes = usedBytes, DataBytes = fileBytes - freeBytes, FreeBytes = freeBytes, BlockBytes = 32L << 20, MeasuredUtc = at ?? MeasuredAt }],
	};

	static DevDrivesPlan Plan() => new() { Disks = [File] };

	static DevDrives.Look Look(VirtualDisk disk, DevDrivesState? state, DateTime? askedUtc = null, bool running = false) =>
		new(DevDrives.Measured([disk], state), Plan(), state, running, new DevDrivesNotes { AskedUtc = askedUtc }, Now, DevDrives.JobVersion, DevDrives.JobVersion);

	static JsonElement View(DevDrives.Look look) => JsonSerializer.SerializeToElement(DevDrives.View(look, paths: false, manor: false, pending: null));

	// The owner's D: after the 12-18 run (its block measure then), and on 12-19 before the restart that won back 42.47 GB.
	const long ThenFile = 88_990_547_968, ThenUsed = 43_698_900_992, ThenFree = 1_241_513_984;
	const long NowFile = 129_658_519_552, NowUsed = 43_715_000_000;

	[Fact]
	public void GrownSlack_MakesTheMeasureOld_AndHeiwardAsksAlthoughTheOldMeasureSaysTooLittle() {
		var look = Look(Disk(NowFile, NowUsed), Measure(ThenFile, ThenUsed, ThenFree));
		VirtualDisk d = Assert.Single(look.Disks);
		// The old measure still says 1.2 GB: not worth a run by itself.
		Assert.Equal(ThenFree, d.WinBytes);
		Assert.Empty(look.Worth);
		Assert.False(look.Unmeasured);
		// But the file holds about 38 GB more than D: uses than then: past the 10 GB a run must win back.
		var since = DevDrives.Since(d)!.Value;
		Assert.Equal(NowFile - ThenFile, since.GrownBytes);
		Assert.True(since.SlackGrownBytes > 37 * GB, since.SlackGrownBytes.ToString());
		Assert.True(DevDrives.Stale(d, look.Rules));
		Assert.Same(d, Assert.Single(look.Stale));
		Assert.Equal(DevDrives.StaleWhy, DevDrives.Ask(look));
	}

	[Fact]
	public void DroppedUsedSpace_MakesTheMeasureOld_BySameBarARunMustReach() {
		// 25 GB moved off D:, its file no bigger.
		var state = Measure(100 * GB, 70 * GB, 2 * GB);
		var look = Look(Disk(100 * GB, 45 * GB), state);
		var since = DevDrives.Since(look.Disks[0])!.Value;
		Assert.Equal(0, since.GrownBytes);
		Assert.Equal(25 * GB, since.FreedBytes);
		Assert.Single(look.Stale);
		Assert.Equal(DevDrives.StaleWhy, DevDrives.Ask(look));
		// 6 GB less: under the 10 GB bar on a roomy C:...
		Assert.Empty(Look(Disk(100 * GB, 64 * GB), state).Stale);
		// ...but past it on a C: below 15% free, where a run must win back only 4 GB (as Worth has it).
		var low = Look(Disk(100 * GB, 64 * GB, hostFreeGb: 17, hostTotalGb: 475), state);
		Assert.Equal(4 * GB, DevDrives.WorthOn(low.Disks[0], low.Rules));
		Assert.Single(low.Stale);
	}

	[Fact]
	public void AFreshMeasure_IsNotOld_AndNothingIsAsked() {
		var state = Measure(ThenFile, ThenUsed, ThenFree);
		// Just as measured.
		var same = Look(Disk(ThenFile, ThenUsed), state);
		Assert.Empty(same.Stale);
		Assert.Null(DevDrives.Ask(same));
		// Grown by 9 GB, all of it data: no more slack than then.
		var filled = Look(Disk(ThenFile + 9 * GB, ThenUsed + 9 * GB), state);
		Assert.Empty(filled.Stale);
		Assert.Null(DevDrives.Ask(filled));
		// 9 GB more slack: under the bar still.
		var bit = Look(Disk(ThenFile + 9 * GB, ThenUsed), state);
		Assert.Empty(bit.Stale);
		Assert.Null(DevDrives.Ask(bit));
		JsonElement view = View(bit);
		Assert.False(view.GetProperty("stale").GetBoolean());
		JsonElement disk = view.GetProperty("disks")[0];
		Assert.Equal(JsonValueKind.Null, disk.GetProperty("stale").ValueKind);
		Assert.Equal(MeasuredAt, disk.GetProperty("measuredUtc").GetDateTime());
	}

	[Fact]
	public void NoMeasureYet_IsNotOld_ItsUnmeasured_AsBefore() {
		foreach (DevDrivesState? state in new[] { null, new DevDrivesState() }) {
			var look = Look(Disk(NowFile, NowUsed), state);
			Assert.Null(look.Disks[0].WinBytes);
			Assert.Null(DevDrives.Since(look.Disks[0]));
			Assert.Empty(look.Stale);
			Assert.True(look.Unmeasured);
			Assert.Equal("to measure", DevDrives.Ask(look));
			// That one is asked at most every 6 hours, as before.
			Assert.Null(DevDrives.Ask(Look(Disk(NowFile, NowUsed), state, askedUtc: Now.AddHours(-2))));
			JsonElement view = View(look);
			Assert.False(view.GetProperty("stale").GetBoolean());
			Assert.Equal(JsonValueKind.Null, view.GetProperty("disks")[0].GetProperty("measuredUtc").ValueKind);
		}
	}

	[Fact]
	public void AnOlderStateJson_WithoutWhatTheMeasureWasTakenAgainst_StillWorks_AndIsNeverOld() {
		// A block as an older job might have written it: no fileBytes, usedBytes or measuredUtc.
		const string json = """
			{ "armedUtc": null, "tries": 0, "runs": [], "blocks": [ { "file": "C:\\Dev Projects.vhdx", "dataBytes": 87000000000, "freeBytes": 1241513984, "blockBytes": 33554432, "error": 0 } ] }
			""";
		var state = JsonSerializer.Deserialize<DevDrivesState>(json, AgentConfig.Json)!;
		var look = Look(Disk(NowFile, NowUsed), state);
		VirtualDisk d = look.Disks[0];
		Assert.Equal(ThenFree, d.WinBytes);
		Assert.Null(d.MeasuredUtc);
		Assert.Null(d.MeasuredFileBytes);
		Assert.Null(d.MeasuredUsedBytes);
		Assert.Null(DevDrives.Since(d));
		Assert.Empty(look.Stale);
		Assert.Null(DevDrives.Ask(look));
		JsonElement view = View(look);
		Assert.False(view.GetProperty("stale").GetBoolean());
		Assert.False(view.GetProperty("measuring").GetBoolean());
		Assert.Equal(JsonValueKind.Null, view.GetProperty("disks")[0].GetProperty("stale").ValueKind);
	}

	[Fact]
	public void AnOldMeasure_IsAskedAboutAtMostHourly_ButADriveToPutBackAtOnce() {
		var state = Measure(ThenFile, ThenUsed, ThenFree);
		var disk = Disk(NowFile, NowUsed);
		Assert.Equal(DevDrives.StaleWhy, DevDrives.Ask(Look(disk, state)));
		// Asked 20 seconds ago, or 59 minutes ago: not again yet, however often the page looks.
		Assert.Null(DevDrives.Ask(Look(disk, state, askedUtc: Now.AddSeconds(-20))));
		Assert.Null(DevDrives.Ask(Look(disk, state, askedUtc: Now.AddMinutes(-59))));
		// An hour on, and still out of date (the job couldn't measure, say): again.
		Assert.Equal(DevDrives.StaleWhy, DevDrives.Ask(Look(disk, state, askedUtc: Now.AddHours(-1))));
		// The clock gone back past the last ask: asked, not held for hours.
		Assert.Equal(DevDrives.StaleWhy, DevDrives.Ask(Look(disk, state, askedUtc: Now.AddHours(3))));
		// A drive to put back (a run stopped mid-disk): at once, as before.
		Assert.Equal("to put a drive back", DevDrives.Ask(Look(disk, state, askedUtc: Now.AddSeconds(-20), running: true)));
		// Turned off on the card: never to measure.
		var off = new DevDrives.Look(DevDrives.Measured([disk], state), new DevDrivesPlan { Disks = [File], Off = true }, state, false, new DevDrivesNotes(), Now, DevDrives.JobVersion, DevDrives.JobVersion);
		Assert.Null(DevDrives.Ask(off));
		// A job too old to measure blocks: nothing to call out of date.
		var older = new DevDrives.Look(DevDrives.Measured([disk], state), Plan(), state, false, new DevDrivesNotes(), Now, 3, DevDrives.JobVersion);
		Assert.Empty(older.Stale);
	}

	[Fact]
	public void TheCard_SaysTheMeasureIsOld_NeverTheOldNumberAsNow() {
		var state = Measure(ThenFile, ThenUsed, ThenFree);
		var disk = Disk(NowFile, NowUsed);
		JsonElement view = View(Look(disk, state));
		Assert.True(view.GetProperty("stale").GetBoolean());
		Assert.False(view.GetProperty("measuring").GetBoolean());
		JsonElement d = view.GetProperty("disks")[0];
		Assert.Equal(NowFile - ThenFile, d.GetProperty("stale").GetProperty("grownBytes").GetInt64());
		Assert.Equal(0, d.GetProperty("stale").GetProperty("freedBytes").GetInt64());
		// Asked since the measure, within the hour: measuring again. Asked before it: not.
		Assert.True(View(Look(disk, state, askedUtc: Now.AddMinutes(-5))).GetProperty("measuring").GetBoolean());
		Assert.False(View(Look(disk, Measure(ThenFile, ThenUsed, ThenFree, at: Now.AddMinutes(-10)), askedUtc: Now.AddMinutes(-20))).GetProperty("measuring").GetBoolean());

		string page = ThePage.Asset("app.js").ReplaceLineEndings("\n");
		var js = new Engine();
		foreach (string name in new[] { "bytes", "ago", "devDrivesStale" }) js.Execute(ThePage.Function(page, name));
		string Said(object x, bool measuring) {
			js.SetValue("x", JsonSerializer.Serialize(x));
			return js.Evaluate($"devDrivesStale(JSON.parse(x), {(measuring ? "true" : "false")})").AsString();
		}
		string five = DateTime.UtcNow.AddHours(-5).ToString("o");
		Assert.Equal("its file has grown 37.9 GB since Heiward measured it 5 h ago, so Heiward is measuring again.",
			Said(new { measuredUtc = five, stale = new { grownBytes = NowFile - ThenFile, freedBytes = 0L } }, true));
		Assert.Equal("the drive holds 25.0 GB less than when Heiward measured it 5 h ago, so Heiward measures it again within the hour.",
			Said(new { measuredUtc = five, stale = new { grownBytes = 0L, freedBytes = 25 * GB } }, false));
		Assert.Equal("its file has grown 12.0 GB and the drive holds 3.0 GB less since Heiward measured it 5 h ago, so Heiward is measuring again.",
			Said(new { measuredUtc = five, stale = new { grownBytes = 12 * GB, freedBytes = 3 * GB } }, true));

		string card = ThePage.Function(page, "renderDevDrives");
		// The disk's line says what changed in place of what could come back then, and nothing about the old measure's blocks.
		Assert.Contains("disk.stale ? el('span', null, devDrivesStale(disk, d.measuring))", card);
		Assert.Contains("const spread = win != null && !disk.stale ?", card);
		// The next step says Heiward measures again, ahead of "once 10 GB or more can come back".
		Assert.True(card.IndexOf("else if (d.stale) st.append(", StringComparison.Ordinal) < card.IndexOf("'Next: once ' + bytes(d.thresholds.worthBytes)", StringComparison.Ordinal));
		Assert.DoesNotContain("agent", card, StringComparison.OrdinalIgnoreCase);
	}
}
