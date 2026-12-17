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

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jint;

namespace HEI.Agent.Tests;

/// <summary>
/// How often the Dev Drives job wins back space (job version 6). The owner, 2026-12-17: "Let's drop the 3 day wait on the
/// compaction and attempt it as necessary. Add an option to the ui so the user can set it to delay for between 1-7 days,
/// or turn it off entirely." So: no wait by default, the person's 1 to 7 days or off on the card, a wait after runs that
/// didn't work (a day, then 2, 4, at most 7), and an older Heiward's plan (always 3 days) read as no wait. The page and the
/// job must agree on all of it, before the job set up here is updated too. Nothing here runs the job, arms or compacts.
/// </summary>
public sealed class DevDrivesEveryTests {
	const long GB = 1L << 30;
	static readonly DateTime Now = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);
	static string Script => System.Text.Encoding.UTF8.GetString(DevDrives.Resource("compact.ps1")).ReplaceLineEndings("\n");

	static VirtualDisk Disk(long winGb = 30) =>
		new(@"C:\Dev Data.vhdx", [@"E:\"], "Dev Data", true, 74 * GB, 150 * GB, 40 * GB, 34 * GB, 76 * GB, @"C:\", 500 * GB, 200 * GB, 0) { WinBytes = winGb * GB };

	static DevDrives.Look Look(DevDrivesPlan? plan, DevDrivesState? state = null, int? installed = null, DateTime? now = null) =>
		new([Disk()], plan, state, false, new DevDrivesNotes(), now ?? Now, installed ?? DevDrives.JobVersion, DevDrives.JobVersion);

	static DevDrivesPlan Plan(int everyDays = 0, bool off = false, int version = DevDrives.PlanVersion) =>
		new() { Version = version, EveryDays = everyDays, Off = off, Disks = [@"C:\Dev Data.vhdx"] };

	static JsonElement View(DevDrives.Look look) => JsonSerializer.SerializeToElement(DevDrives.View(look, paths: false, manor: false, pending: null));

	// ------------------------------------------------------------------ the rules, Heiward's side

	[Fact]
	public void TheChoice_IsOff_OrZeroToSevenDays_AndNothingElse() {
		Assert.Equal((true, 0), DevDrives.ParseEvery("off"));
		Assert.Equal((true, 0), DevDrives.ParseEvery(" OFF "));
		Assert.Equal((false, 0), DevDrives.ParseEvery("0"));
		Assert.Equal((false, 7), DevDrives.ParseEvery("7"));
		Assert.Equal((false, 3), DevDrives.ParseEvery(" 3 "));
		foreach (string? bad in new[] { null, "", "8", "-1", "1.5", "1e1", "+2", "on", "3 days", "07x" })
			Assert.Null(DevDrives.ParseEvery(bad));
		// The page asks for nothing else, and the request is refused before Windows is asked.
		Assert.Equal("Choose Off, or 0 to 7 days.", DevDrives.Start(on: true, every: "9"));
	}

	[Fact]
	public void ByDefault_ItWaitsNoDays_AndArmsWhenEverEnoughCanComeBack() {
		var plan = new DevDrivesPlan { Disks = [@"C:\Dev Data.vhdx"] };
		Assert.Equal(DevDrives.PlanVersion, plan.Version);
		Assert.Equal(0, DevDrives.Every(plan));
		Assert.False(plan.Off);
		// A run an hour ago, and enough to win back again: it may arm now.
		var look = Look(plan, new DevDrivesState { LastRunUtc = Now.AddHours(-1), Runs = [new DevDrivesRun { EndedUtc = Now.AddHours(-1), Outcome = "done", WonBytes = 8 * GB }] });
		Assert.Null(look.WaitsUntilUtc);
		Assert.NotEmpty(look.Worth);
		JsonElement view = View(look);
		Assert.Equal(0, view.GetProperty("everyDays").GetInt32());
		Assert.Equal(0, view.GetProperty("thresholds").GetProperty("everyDays").GetInt32());
		Assert.False(view.GetProperty("off").GetBoolean());
		Assert.True(view.GetProperty("followsChoice").GetBoolean());
		Assert.Equal(JsonValueKind.Null, view.GetProperty("waitsUntilUtc").ValueKind);
		JsonElement winBack = JsonSerializer.SerializeToElement(DevDrives.WinBack(look));
		Assert.Equal(0, winBack.GetProperty("everyDays").GetInt32());
		Assert.False(winBack.GetProperty("off").GetBoolean());
	}

	[Fact]
	public void ThePersonsDays_OneToSeven_AreWaitedFromTheLastRun_AndNothingBeyondSevenIsRead() {
		foreach (int days in Enumerable.Range(1, 7)) {
			var look = Look(Plan(days), new DevDrivesState { LastRunUtc = Now.AddHours(-12) });
			Assert.Equal(days, look.EveryDays);
			Assert.Equal(Now.AddHours(-12).AddDays(days), look.WaitsUntilUtc);
			Assert.Equal(days, View(look).GetProperty("everyDays").GetInt32());
		}
		// Written by hand out of range: the nearest the job reads (compact.ps1's Plan-Every).
		Assert.Equal(7, DevDrives.Every(Plan(12)));
		Assert.Equal(0, DevDrives.Every(Plan(-3)));
		Assert.Equal("at most every 4 days", DevDrives.EveryWords(Plan(4)));
		Assert.Equal("at most once a day", DevDrives.EveryWords(Plan(1)));
		Assert.Equal("whenever enough can come back", DevDrives.EveryWords(Plan(0)));
		Assert.Equal("turned off", DevDrives.EveryWords(Plan(3, off: true)));
	}

	[Fact]
	public void Off_TheJobNeitherArmsNorWaits_AndTheCardSaysSo_ButAnOlderJobCantBeOff() {
		var state = new DevDrivesState { LastRunUtc = Now.AddHours(-1) };
		var off = Look(Plan(3, off: true), state);
		Assert.True(off.Off);
		JsonElement view = View(off);
		Assert.True(view.GetProperty("on").GetBoolean()); // set up still
		Assert.True(view.GetProperty("off").GetBoolean());
		// Nothing to wait for: it doesn't run at all.
		Assert.Equal(JsonValueKind.Null, view.GetProperty("waitsUntilUtc").ValueKind);
		Assert.False(view.GetProperty("waitsAfterMiss").GetBoolean());
		// No warning offers to turn it on: it is on, and off by choice.
		Assert.Empty(DevDrives.Warnings(off));
		// The job version 5 knows nothing of off: until it's updated, the page says what it does (choosing updates it too).
		var older = Look(Plan(3, off: true), state, installed: 5);
		Assert.False(older.Off);
		Assert.False(View(older).GetProperty("followsChoice").GetBoolean());
	}

	[Fact]
	public void AfterARunThatDidntWork_ItWaitsADay_ThenTwo_Four_AndAtMostSeven() {
		Assert.Equal([0, 1, 2, 4, 7, 7, 7], Enumerable.Range(0, 7).Select(DevDrives.BackOffDays));
		var missed = Now.AddHours(-2);
		var state = new DevDrivesState { LastRunUtc = missed, Misses = 1, MissedUtc = missed, Runs = [new DevDrivesRun { EndedUtc = missed, Outcome = "failed", Why = "Windows couldn't compact the drive's file." }] };
		var look = Look(Plan(0), state);
		Assert.Equal(missed.AddDays(1), look.WaitsUntilUtc);
		Assert.True(look.WaitsAfterMiss);
		Assert.True(View(look).GetProperty("waitsAfterMiss").GetBoolean());
		state.Misses = 3;
		Assert.Equal(missed.AddDays(4), Look(Plan(0), state).WaitsUntilUtc);
		// The person's days, when longer, are the wait.
		state.Misses = 1;
		var longer = Look(Plan(5), state);
		Assert.Equal(missed.AddDays(5), longer.WaitsUntilUtc);
		Assert.False(longer.WaitsAfterMiss);
		// Over: it may arm again.
		Assert.Null(Look(Plan(0), state, now: missed.AddDays(1).AddMinutes(1)).WaitsUntilUtc);
		// An older job waits only its own days.
		Assert.Null(Look(Plan(0, version: 1), state, installed: 5).WaitsUntilUtc);
		// The warning about it: two days, or a day longer than the person's days.
		Assert.Single(DevDrives.Warnings(Look(Plan(0), state, now: missed.AddDays(1.5))));
		Assert.Empty(DevDrives.Warnings(Look(Plan(0), state, now: missed.AddDays(2.5))));
		Assert.Single(DevDrives.Warnings(Look(Plan(5), state, now: missed.AddDays(5.5))));
	}

	// ------------------------------------------------------------------ updating: an older Heiward's plan, and this one's

	/// <summary>plan.json as Heiward 1.12.9 and before wrote it (DevDrives.TurnOn): version 1, and the fixed 3 days.</summary>
	const string OlderPlan = """
		{
		  "version": 1,
		  "disks": [ "C:\\Dev Data.vhdx", "C:\\Dev Projects.vhdx" ],
		  "users": [ "S-1-5-21-1-2-3-1001" ],
		  "heiward": [ "C:\\Users\\someone\\AppData\\Local\\Programs\\Heiward\\hei.exe" ],
		  "worthBytes": 10737418240, "lowHostWorthBytes": 4294967296, "lowHostPercent": 15, "minDiskBytes": 1073741824,
		  "everyDays": 3,
		  "maxTries": 3,
		  "tasks": { "ready": "\\Heiward\\Dev Drives\\Get ready", "restart": "\\Heiward\\Dev Drives\\At the next restart" },
		  "setUpUtc": "2026-12-15T09:00:00Z"
		}
		""";

	/// <summary>The owner's PC, 2026-12-17: that plan with everyDays set to 0 by hand.</summary>
	static string HandSetPlan => OlderPlan.Replace("\"everyDays\": 3", "\"everyDays\": 0", StringComparison.Ordinal);

	static DevDrivesPlan Read(string json) => JsonSerializer.Deserialize<DevDrivesPlan>(json, AgentConfig.Json)!;

	[Fact]
	public void AnOlderHeiwardsThreeDays_BecomeNoWaitOnUpdate_AndUntilTheJobIsUpdated_ThePageSaysWhatItDoes() {
		var state = new DevDrivesState { LastRunUtc = Now.AddDays(-1) };
		DevDrivesPlan older = Read(OlderPlan);
		Assert.Equal(1, older.Version);
		Assert.Equal(3, older.EveryDays);
		Assert.False(older.Off);
		// Heiward updated, the job set up here not yet (version 5): it still waits 3 days after a run, and the page says so.
		var before = Look(older, state, installed: 5);
		Assert.Equal(3, before.EveryDays);
		Assert.Equal(Now.AddDays(2), before.WaitsUntilUtc);
		Assert.True(before.UpdateReady);
		JsonElement view = View(before);
		Assert.Equal(3, view.GetProperty("everyDays").GetInt32());
		Assert.False(view.GetProperty("followsChoice").GetBoolean());
		Assert.True(view.GetProperty("update").GetBoolean());
		// Once the job is updated, that plan means no wait, read as it stands and as the update writes it.
		Assert.Equal(0, Look(older, state).EveryDays);
		Assert.Null(Look(older, state).WaitsUntilUtc);
		DevDrivesPlan updated = DevDrives.Migrated(Read(OlderPlan));
		Assert.Equal(DevDrives.PlanVersion, updated.Version);
		Assert.Equal(0, updated.EveryDays);
		Assert.Equal(["C:\\Dev Data.vhdx", "C:\\Dev Projects.vhdx"], updated.Disks); // nothing else changes
		Assert.Equal(DevDrives.ReadyTask, updated.Tasks.Ready);
		Assert.Null(Look(Read(JsonSerializer.Serialize(updated, AgentConfig.Json)), state).WaitsUntilUtc);
	}

	[Fact]
	public void APlanThisHeiwardWrote_KeepsThePersonsChoice_ThroughAnUpdate() {
		var state = new DevDrivesState { LastRunUtc = Now.AddDays(-1) };
		foreach (DevDrivesPlan chosen in new[] { Plan(3), Plan(7), Plan(1), Plan(0), Plan(5, off: true) }) {
			DevDrivesPlan written = Read(JsonSerializer.Serialize(chosen, AgentConfig.Json));
			Assert.Equal(DevDrives.PlanVersion, written.Version);
			DevDrivesPlan again = DevDrives.Migrated(Read(JsonSerializer.Serialize(written, AgentConfig.Json)));
			Assert.Equal(chosen.EveryDays, again.EveryDays);
			Assert.Equal(chosen.Off, again.Off);
			Assert.Equal(chosen.EveryDays, Look(again, state).EveryDays);
			Assert.Equal(chosen.Off, Look(again, state).Off);
		}
		// Its 3 days are the person's: kept, not taken for an older Heiward's.
		Assert.Equal(Now.AddDays(2), Look(DevDrives.Migrated(Plan(3)), state).WaitsUntilUtc);
	}

	[Fact]
	public void APlanSetToZeroByHand_MeansNoWait_BeforeAndAfterTheUpdate() {
		var state = new DevDrivesState { LastRunUtc = Now.AddHours(-3) };
		DevDrivesPlan hand = Read(HandSetPlan);
		// The job version 5 waits while the last run is under 0 days ago: never.
		Assert.Equal(0, Look(hand, state, installed: 5).EveryDays);
		Assert.Null(Look(hand, state, installed: 5).WaitsUntilUtc);
		Assert.Equal(0, Look(hand, state).EveryDays);
		Assert.Equal(0, DevDrives.Migrated(hand).EveryDays);
	}

	[Fact]
	public void TheJob_ReadsEachPlanAsThePageDoes_WrittenOrNot() {
		if (DevDrivesShutdownTests.WindowsPowerShell() == null) return; // not on Windows' own PowerShell
		var plans = new (string Name, string Json)[] {
			("older", OlderPlan),
			("hand", HandSetPlan),
			("updated", JsonSerializer.Serialize(DevDrives.Migrated(Read(OlderPlan)), AgentConfig.Json)),
			("three", JsonSerializer.Serialize(Plan(3), AgentConfig.Json)),
			("seven", JsonSerializer.Serialize(Plan(7), AgentConfig.Json)),
			("off", JsonSerializer.Serialize(Plan(2, off: true), AgentConfig.Json)),
			("tooMany", JsonSerializer.Serialize(Plan(12), AgentConfig.Json)),
			("below", JsonSerializer.Serialize(Plan(-2), AgentConfig.Json)),
			("olderFive", OlderPlan.Replace("\"everyDays\": 3", "\"everyDays\": 5", StringComparison.Ordinal)),
		};
		string dir = DevDrivesShutdownTests.JobFolder();
		try {
			var steps = new List<string> { Vars("MostEveryDays", "OldEveryDays", "PlanVersion") };
			foreach (var (name, json) in plans) {
				File.WriteAllText(Path.Combine(dir, name + ".json"), json);
				steps.Add($"$p = Read-Json (Join-Path $Folder '{name}.json'); \"{name} every=$(Plan-Every $p) off=$(Plan-Off $p)\"");
			}
			string[] said = DevDrivesShutdownTests.RunSteps(dir, ["Now", "Iso", "Log", "Read-Json", "Plan-Every", "Plan-Off"], string.Join("\n", steps));
			Assert.Equal(plans.Select(p => {
				var look = Look(Read(p.Json));
				return $"{p.Name} every={look.EveryDays} off={look.Off}";
			}), said);
			Assert.Contains("older every=0 off=False", said);
			Assert.Contains("three every=3 off=False", said);
			Assert.Contains("off every=2 off=True", said);
		}
		finally { DevDrivesShutdownTests.Remove(dir); }
	}

	// ------------------------------------------------------------------ the job's side

	/// <summary>compact.ps1's own lines that set <paramref name="names"/>, for a test's steps.</summary>
	static string Vars(params string[] names) => string.Join("\n", names.Select(n => {
		Match m = Regex.Match(Script, @"(?m)^\$" + n + @" = .+$");
		Assert.True(m.Success, n);
		return m.Value;
	}));

	static readonly string[] WaitFunctions = ["Now", "Iso", "Log", "Plan-Every", "Plan-Off", "Back-Off-Days", "Days-Text", "Arm-Wait", "Note-Miss"];

	[Fact]
	public void TheJobsWaits_AreThePages() {
		if (DevDrivesShutdownTests.WindowsPowerShell() == null) return;
		Assert.Equal(DevDrives.MostEveryDays, int.Parse(Regex.Match(Script, @"(?m)^\$MostEveryDays = (\d+)$").Groups[1].Value, CultureInfo.InvariantCulture));
		Assert.Equal(DevDrives.OldEveryDays, int.Parse(Regex.Match(Script, @"(?m)^\$OldEveryDays = (\d+)$").Groups[1].Value, CultureInfo.InvariantCulture));
		Assert.Equal(DevDrives.PlanVersion, int.Parse(Regex.Match(Script, @"(?m)^\$PlanVersion = (\d+)$").Groups[1].Value, CultureInfo.InvariantCulture));
		Assert.Equal(DevDrives.MostBackOffDays, int.Parse(Regex.Match(Script, @"(?m)^\$MostBackOffDays = (\d+)$").Groups[1].Value, CultureInfo.InvariantCulture));
		// Each case: the person's days, the last run (hours ago), runs in a row that didn't work and the last (hours ago).
		var cases = new (int Every, double? RunHours, int Misses, double? MissHours)[] {
			(0, 1, 0, null),     // the default: no wait
			(3, 30, 0, null),    // 3 days, a run 30 hours ago: waits
			(3, 80, 0, null),    // and 80 hours ago: not any more
			(1, 23, 0, null),
			(1, 25, 0, null),
			(0, 2, 1, 2),        // a run that didn't work, 2 hours ago: a day
			(0, 30, 1, 30),      // 30 hours ago: over
			(0, 30, 2, 30),      // the second in a row: 2 days
			(0, 80, 3, 80),      // the third: 4 days
			(0, 150, 5, 150),    // the fifth: 7 days
			(0, 170, 5, 170),    // over
			(5, 30, 1, 30),      // the person's days, when longer
		};
		DateTime now = DateTime.UtcNow;
		string Iso(double? hours) => hours is { } h ? "'" + now.AddHours(-h).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) + "'" : "$null";
		var steps = new List<string> { Vars("MostEveryDays", "OldEveryDays", "PlanVersion", "MostBackOffDays") };
		foreach (var c in cases)
			steps.Add($"$plan = [pscustomobject]@{{ version = 2; everyDays = {c.Every} }}; $s = [pscustomobject]@{{ lastRunUtc = {Iso(c.RunHours)}; misses = {c.Misses}; missedUtc = {Iso(c.MissHours)} }}; \"waits=$([bool](Arm-Wait $plan $s))\"");
		for (int m = 0; m <= 6; m++) steps.Add($"\"backOff={m}:$(Back-Off-Days {m})\"");
		string dir = DevDrivesShutdownTests.JobFolder();
		try {
			string[] said = DevDrivesShutdownTests.RunSteps(dir, WaitFunctions, string.Join("\n", steps));
			Assert.Equal(cases.Select(c => {
				var state = new DevDrivesState {
					LastRunUtc = c.RunHours is { } r ? now.AddHours(-r) : null, Misses = c.Misses, MissedUtc = c.MissHours is { } h ? now.AddHours(-h) : null,
				};
				return "waits=" + (Look(Plan(c.Every), state, now: now).WaitsUntilUtc != null);
			}).Concat(Enumerable.Range(0, 7).Select(m => $"backOff={m}:{DevDrives.BackOffDays(m)}")), said);
			Assert.Equal(["waits=False", "waits=True", "waits=False"], said[..3]);
		}
		finally { DevDrivesShutdownTests.Remove(dir); }
	}

	[Fact]
	public void ARunThatDidntWork_CountsAMiss_OneThatWorked_ClearsThem_AndOneThatTriesAgain_LeavesThem() {
		if (DevDrivesShutdownTests.WindowsPowerShell() == null) return;
		string dir = DevDrivesShutdownTests.JobFolder();
		try {
			string[] said = DevDrivesShutdownTests.RunSteps(dir, WaitFunctions, Vars("MostBackOffDays") + "\n" + """
				$s = [pscustomobject]@{ misses = 0; missedUtc = $null }
				function Run($outcome, $won, $at) { [pscustomobject]@{ outcome = $outcome; wonBytes = $won; endedUtc = $at } }
				Note-Miss $s (Run 'failed' 0 '2026-12-17T01:00:00Z') $true
				"failed=$($s.misses) $($s.missedUtc)"
				Note-Miss $s (Run 'stopped' 0 '2026-12-17T02:00:00Z') $false
				"triesAgain=$($s.misses) $($s.missedUtc)"
				Note-Miss $s (Run 'waited' 0 '2026-12-17T03:00:00Z') $true
				"givenUp=$($s.misses) $($s.missedUtc)"
				Note-Miss $s (Run 'stopped' 0 '2026-12-17T04:00:00Z') $true
				"cutShort=$($s.misses)"
				Note-Miss $s (Run 'failed' 5 '2026-12-17T05:00:00Z') $true
				"failedSomeWon=$($s.misses)"
				Note-Miss $s (Run 'stopped' 5 '2026-12-17T06:00:00Z') $true
				"outOfTimeSomeWon=$($s.misses) $($s.missedUtc)"
				$s.misses = 2; $s.missedUtc = 'x'
				Note-Miss $s (Run 'done' 5 '2026-12-17T07:00:00Z') $true
				"done=$($s.misses) $($s.missedUtc)"
				$s.misses = 2
				Note-Miss $s (Run 'skipped' 0 '2026-12-17T08:00:00Z') $true
				"skipped=$($s.misses)"
				""");
			Assert.Equal([
				"failed=1 2026-12-17T01:00:00Z",
				"triesAgain=1 2026-12-17T01:00:00Z", // still armed: maxTries counts it
				"givenUp=2 2026-12-17T03:00:00Z",
				"cutShort=3",
				"failedSomeWon=4",
				"outOfTimeSomeWon=0",
				"done=0",
				"skipped=0",
			], said);
		}
		finally { DevDrivesShutdownTests.Remove(dir); }
	}

	static string Function(string script, string name) {
		int start = script.IndexOf("\nfunction " + name + " ", StringComparison.Ordinal);
		if (start < 0) start = script.IndexOf("\nfunction " + name + "(", StringComparison.Ordinal);
		Assert.True(start >= 0, name);
		return script[start..script.IndexOf("\n}\n", start, StringComparison.Ordinal)];
	}

	[Fact]
	public void TheJob_GoesByTheChoice_EverywhereItCouldArmOrRun() {
		string script = Script;
		Assert.Contains("$JobVersion = 6", script);
		// Its days only through Plan-Every, never the plan's raw number.
		Assert.Single(Regex.Matches(script, @"\$plan\.everyDays"));
		Assert.Contains("try { $days = [int]$plan.everyDays }", Function(script, "Plan-Every"));
		// Get ready: what a run left is put back first; off, nothing measured or armed, and disarmed.
		string arm = Function(script, "Do-Arm");
		int repair = arm.IndexOf("$repair = Repair $plan", StringComparison.Ordinal), off = arm.IndexOf("if (Plan-Off $plan) {", StringComparison.Ordinal);
		Assert.True(repair > 0 && off > repair && off < arm.IndexOf("Get-Worth", StringComparison.Ordinal));
		Assert.Contains("Disarm $plan $s", arm[off..]);
		// It arms only once Arm-Wait has nothing to say.
		Assert.True(arm.IndexOf("$wait = Arm-Wait $plan $s", StringComparison.Ordinal) < arm.IndexOf("Arm-Restart $plan $s $worth", StringComparison.Ordinal));
		// As Windows shuts down, off: no run, before anything is started or compacted.
		string run = Function(script, "Do-Run");
		Assert.True(run.IndexOf("if (Plan-Off $plan) {", StringComparison.Ordinal) < run.IndexOf("$script:ShuttingDown = $true", StringComparison.Ordinal));
		// As Windows starts, off: disarmed, no try counted, after what a cut-short run left is put back.
		string boot = Function(script, "Do-Boot");
		int bootOff = boot.IndexOf("if (Plan-Off $plan) {", StringComparison.Ordinal);
		Assert.True(bootOff > boot.IndexOf("Repair $plan", StringComparison.Ordinal) && bootOff < boot.IndexOf("$s.tries = [int]$s.tries + 1", StringComparison.Ordinal));
		// Every run's end notes whether it worked, before it's saved.
		string finish = Function(script, "Finish-Run");
		Assert.True(finish.IndexOf("Note-Miss $s $run $disarm", StringComparison.Ordinal) < finish.IndexOf("Add-Run $s $run", StringComparison.Ordinal));
		Assert.Contains("'misses', 'missedUtc'", Function(script, "Load-State"));
	}

	[Fact]
	public void TheStateTheJobWrites_IsReadByThePage() {
		var state = JsonSerializer.Deserialize<DevDrivesState>("""{ "tries": 0, "lastRunUtc": "2026-12-17T01:00:00Z", "misses": 2, "missedUtc": "2026-12-17T01:00:00Z", "runs": [] }""", AgentConfig.Json)!;
		Assert.Equal(2, state.Misses);
		Assert.Equal(new DateTime(2026, 12, 17, 1, 0, 0, DateTimeKind.Utc), state.MissedUtc!.Value.ToUniversalTime());
		var plan = JsonSerializer.SerializeToElement(Plan(4, off: true), AgentConfig.Json);
		Assert.Equal(4, plan.GetProperty("everyDays").GetInt32());
		Assert.True(plan.GetProperty("off").GetBoolean());
		Assert.Equal(2, plan.GetProperty("version").GetInt32());
	}

	// ------------------------------------------------------------------ the card

	const string FakeDom = """
		function makeEl(tag) {
		  return { tagName: tag.toUpperCase(), children: [], className: '', textContent: '', listeners: 0, value: '', disabled: false,
		    addEventListener: function () { this.listeners++; },
		    append: function () { for (var i = 0; i < arguments.length; i++) this.children.push(arguments[i]); } };
		}
		var document = { createElement: makeEl };
		function texts(e) { var out = []; (function walk(n) { if (n.textContent) out.push(n.className + '|' + n.textContent); n.children.forEach(walk); })(e); return out; }
		""";

	static Engine PageEngine() {
		string script = ThePage.Asset("app.js").ReplaceLineEndings("\n");
		var js = new Engine();
		js.Execute(FakeDom);
		foreach (string name in new[] { "el", "devDrivesChoice", "devDrivesEvery", "devDrivesNewer", "devDrivesDoing" }) js.Execute(ThePage.Function(script, name));
		return js;
	}

	sealed record Pick(string Value, bool Disabled, string[] Options, string[] Values, string[] Texts);

	static Pick Every(Engine js, object d) {
		js.SetValue("d", JsonSerializer.Serialize(d));
		string json = js.Evaluate("""
			var row = devDrivesEvery(JSON.parse(d), function () {});
			var pick = row.children[0].children[1];
			JSON.stringify({ value: pick.value, disabled: pick.disabled, options: pick.children.map(function (o) { return o.textContent; }),
			  values: pick.children.map(function (o) { return o.value; }), texts: texts(row) })
			""").AsString();
		return JsonSerializer.Deserialize<Pick>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
	}

	[Fact]
	public void TheCard_OffersWheneverOneToSevenDaysOrOff_ShowingWhatTheJobDoesNow() {
		Engine js = PageEngine();
		Pick pick = Every(js, new { on = true, off = false, everyDays = 0, followsChoice = true });
		Assert.Equal(["whenever enough can come back", "at most once a day", "at most every 2 days", "at most every 3 days", "at most every 4 days",
			"at most every 5 days", "at most every 6 days", "at most every 7 days", "never (off)"], pick.Options);
		Assert.Equal(["0", "1", "2", "3", "4", "5", "6", "7", "off"], pick.Values);
		Assert.Equal("0", pick.Value);
		Assert.False(pick.Disabled);
		Assert.Equal("|Wins back space", pick.Texts[0]);
		Assert.Equal("muted small|Windows asks once for permission.", pick.Texts[^1]);
		Assert.Equal("3", Every(js, new { on = true, off = false, everyDays = 3, followsChoice = true }).Value);
		Assert.Equal("off", Every(js, new { on = true, off = true, everyDays = 3, followsChoice = true }).Value);
		// While Windows asks, or a run works, it waits.
		Assert.True(Every(js, new { on = true, everyDays = 0, followsChoice = true, pending = "every" }).Disabled);
		Assert.True(Every(js, new { on = true, everyDays = 0, followsChoice = true, running = true }).Disabled);
		// An older job: what it does (its fixed 3 days), and choosing updates it too.
		Pick older = Every(js, new { on = true, off = false, everyDays = 3, followsChoice = false });
		Assert.Equal("3", older.Value);
		Assert.Contains("muted small|Windows asks once for permission, and this updates the job too.", older.Texts);
	}

	[Fact]
	public void TheCard_SaysWhatANewerJobDoes_AndWhatItsAskingWindows() {
		Engine js = PageEngine();
		string Newer(object d) { js.SetValue("d", JsonSerializer.Serialize(d)); return js.Evaluate("devDrivesNewer(JSON.parse(d))").AsString(); }
		Assert.Equal("it wins back space whenever enough can come back, or as often as you choose below, where this one waits 3 days after each run",
			Newer(new { afterSignOut = true, measured = true, followsChoice = false, everyDays = 3 }));
		Assert.Equal("it wins back space whenever enough can come back, or as often as you choose below",
			Newer(new { afterSignOut = true, measured = true, followsChoice = false, everyDays = 0 }));
		Assert.StartsWith("it runs as Windows shuts down or restarts, once you've signed out, so signing in quickly can't stop it; and it measures how much can really come back",
			Newer(new { afterSignOut = false, measured = false, followsChoice = false, everyDays = 3 }));
		string Doing(string p) => js.Evaluate($"devDrivesDoing('{p}')").AsString();
		Assert.Equal("Changing how often it runs", Doing("every"));
		Assert.Equal("Removing it", Doing("off"));
		Assert.Equal("Turning it on", Doing("on"));
		Assert.Equal("Updating it", Doing("update"));

		string page = ThePage.Asset("app.js").ReplaceLineEndings("\n");
		string card = ThePage.Function(page, "renderDevDrives");
		// Off: the card says so first, in place of when it runs next.
		Assert.True(card.IndexOf("else if (d.off) st.append(", StringComparison.Ordinal) < card.IndexOf("else if (d.armed) st.append(", StringComparison.Ordinal));
		Assert.Contains("'Off: Heiward doesn\\'t win back space from your Dev Drives. It stays set up, so choosing how often below turns it back on.'", card);
		// The choice goes to hei devdrives --every; the job's removal is its own link, not the choice's Off.
		Assert.Contains("await post('/api/devdrives', { on: true, every });", card);
		Assert.Contains("turn({ on: false }, 'Remove it', 'link')", card);
		Assert.DoesNotContain("'Turn off'", card);
		// Before it's on, no fixed days are promised.
		Assert.DoesNotContain("at most every ' + d.thresholds.everyDays", card);
		Assert.Contains("'Once it\\'s on, you can have it wait up to a week between runs, or turn it off. '", card);
		Assert.Contains(".devdrives-every {", ThePage.Asset("app.css"));
	}
}
