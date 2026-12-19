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

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HEI.Agent {
	/// <summary>An expandable virtual disk attached on this PC (a Dev Drive's file, mostly), as measured now.</summary>
	/// <param name="File">Its file: "C:\Dev Data.vhdx".</param>
	/// <param name="Letters">Where its volumes have drive letters: "E:\".</param>
	/// <param name="SlackBytes">How much more the file holds than its volumes use: what a compaction could give back, were the volumes' data packed tight. Often far more than it can: see <see cref="WinBytes"/>.</param>
	/// <param name="GrowBytes">How much more the file can still grow, up to the disk's size.</param>
	/// <param name="HostRoot">The drive the file is on: "C:\".</param>
	/// <param name="BeyondHostBytes">How much more it can grow than its host drive has free: space its drive shows that isn't there.</param>
	sealed record VirtualDisk(string File, IReadOnlyList<string> Letters, string Label, bool DevDrive, long FileBytes, long MaxBytes, long UsedBytes,
		long SlackBytes, long GrowBytes, string HostRoot, long HostTotalBytes, long HostFreeBytes, long BeyondHostBytes) {
		/// <summary>
		/// What a compaction can really give back: the blocks the file holds that hold no data, as the job last measured
		/// them (as SYSTEM: Heiward can't read a volume's map or ask the disk itself; <see cref="DevDrives.Measured"/>), which
		/// the job trims before it compacts. Null until it has.
		/// </summary>
		public long? WinBytes { get; init; }

		/// <summary>When the job took <see cref="WinBytes"/>'s measure; null without one, or from a job that didn't say.</summary>
		public DateTime? MeasuredUtc { get; init; }
		/// <summary>
		/// What that measure was taken against: the file's size and its volumes' used space then (state.json's blocks). Null
		/// without a measure, or from a state.json that doesn't say: then nothing tells it's out of date (<see cref="DevDrives.Stale"/>).
		/// </summary>
		public long? MeasuredFileBytes { get; init; }
		public long? MeasuredUsedBytes { get; init; }

		/// <summary>"E: Dev Data", "Dev Data", "E:": how the page names it.</summary>
		public string Name => string.Join(" ", new[] { string.Join(", ", Letters.Select(l => l.TrimEnd('\\'))), Label }.Where(s => s.Length > 0)) is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(File);
	}

	/// <summary>The job's plan.json (<see cref="DevDrives"/>): written by Heiward's setup, read by compact.ps1.</summary>
	sealed class DevDrivesPlan {
		/// <summary>
		/// <see cref="DevDrives.PlanVersion"/> as this Heiward writes it (its <see cref="EveryDays"/> is the person's choice);
		/// 1 from an older one, whose <see cref="EveryDays"/> was always 3, the fixed wait it had then (<see cref="DevDrives.Every"/>).
		/// </summary>
		public int Version { get; set; } = DevDrives.PlanVersion;
		/// <summary>The disks the person said yes to: the only ones the job touches.</summary>
		public List<string> Disks { get; set; } = new();
		/// <summary>The accounts (SIDs) that may read the job's tasks, and start "Get ready".</summary>
		public List<string> Users { get; set; } = new();
		/// <summary>hei.exe's paths: once none is there, Heiward is gone, and the job removes itself.</summary>
		public List<string> Heiward { get; set; } = new();
		public long WorthBytes { get; set; } = DevDrives.WorthBytes;
		public long LowHostWorthBytes { get; set; } = DevDrives.LowHostWorthBytes;
		public double LowHostPercent { get; set; } = DevDrives.LowHostPercent;
		public long MinDiskBytes { get; set; } = DevDrives.MinDiskBytes;
		/// <summary>
		/// The days the job waits after a run before it arms again, as the person chose on the card: 0 (whenever enough can
		/// come back) to <see cref="DevDrives.MostEveryDays"/>. Read through <see cref="DevDrives.Every"/>, as the job reads it.
		/// </summary>
		public int EveryDays { get; set; } = DevDrives.EveryDays;
		/// <summary>The person turned winning back space off on the card: the job neither arms nor runs, and stays set up (job version 6 on).</summary>
		public bool Off { get; set; }
		public int MaxTries { get; set; } = DevDrives.MaxTries;
		public DevDrivesTasks Tasks { get; set; } = new();
		public DateTime? SetUpUtc { get; set; }
	}

	sealed class DevDrivesTasks {
		public string Ready { get; set; } = DevDrives.ReadyTask;
		public string Restart { get; set; } = DevDrives.RestartTask;
	}

	/// <summary>The job's state.json, as compact.ps1 keeps it.</summary>
	sealed class DevDrivesState {
		/// <summary>When the restart task was registered; null while none is.</summary>
		public DateTime? ArmedUtc { get; set; }
		public long? ArmedBytes { get; set; }
		public List<string>? ArmedFiles { get; set; }
		public int Tries { get; set; }
		public DateTime? LastRunUtc { get; set; }
		/// <summary>Runs in a row that didn't work (job version 6 on): the job waits <see cref="DevDrives.BackOffDays"/> after the last (<see cref="MissedUtc"/>).</summary>
		public int Misses { get; set; }
		public DateTime? MissedUtc { get; set; }
		/// <summary>Newest first.</summary>
		public List<DevDrivesRun> Runs { get; set; } = new();
		/// <summary>Fast Startup's value (HiberbootEnabled) before the job paused it while armed; null while it hasn't.</summary>
		public int? FastStartupWas { get; set; }
		public DateTime? FastStartupPausedUtc { get; set; }
		/// <summary>What each approved disk can really give back, as the job last measured it (job version 4 on).</summary>
		public List<DevDrivesBlocks> Blocks { get; set; } = new();
	}

	/// <summary>One disk's blocks, as the job measured them (compact.ps1's Measure-Blocks).</summary>
	sealed class DevDrivesBlocks {
		public string File { get; set; } = "";
		/// <summary>The file's size then: once it's smaller (a compaction since), this is out of date.</summary>
		public long FileBytes { get; set; }
		public long UsedBytes { get; set; }
		/// <summary>The blocks holding data, together.</summary>
		public long DataBytes { get; set; }
		/// <summary>What a compaction can give back: the file's blocks holding no data.</summary>
		public long FreeBytes { get; set; }
		public long BlockBytes { get; set; }
		public DateTime? MeasuredUtc { get; set; }
		/// <summary>The Win32 error when the volumes' maps couldn't be read; 0 when they were.</summary>
		public int Error { get; set; }
	}

	sealed class DevDrivesRun {
		public DateTime? StartedUtc { get; set; }
		public DateTime? EndedUtc { get; set; }
		public double Seconds { get; set; }
		/// <summary>"shutdown" (as Windows shut down or restarted: job version 3 on), else as Windows started ("start", or empty from an older job).</summary>
		public string At { get; set; } = "";
		/// <summary>"done", "failed", "stopped" (a sign-in, out of time as Windows shut down, or a restart mid-run), "skipped" or "waited" (someone was signed in already).</summary>
		public string Outcome { get; set; } = "";
		public string Why { get; set; } = "";
		public long WonBytes { get; set; }
		public List<DevDrivesDiskRun> Disks { get; set; } = new();
	}

	sealed class DevDrivesDiskRun {
		public string File { get; set; } = "";
		public List<string> Letters { get; set; } = new();
		public string Label { get; set; } = "";
		public long BeforeBytes { get; set; }
		public long AfterBytes { get; set; }
		public long WonBytes { get; set; }
		public double Seconds { get; set; }
		public string Outcome { get; set; } = "";
		public string Why { get; set; } = "";
	}

	/// <summary>Heiward's own notes about the job, in its folder: what it asked of "Get ready" and what it toasted.</summary>
	sealed class DevDrivesNotes {
		public DateTime? AskedUtc { get; set; }
		public DateTime? OfferedUtc { get; set; }
		public DateTime? ToldRunUtc { get; set; }
		/// <summary>The last time turning the job on or off didn't work, and why, for the page.</summary>
		public string? Error { get; set; }
		public DateTime? ErrorUtc { get; set; }

		static string FilePath => Path.Combine(AgentPaths.Home, "devdrives.json");

		public static DevDrivesNotes Load() {
			try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<DevDrivesNotes>(File.ReadAllText(FilePath), AgentConfig.Json) ?? new() : new(); }
			catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
		}

		public void Save() {
			try { AgentPaths.WriteAtomic(FilePath, JsonSerializer.Serialize(this, AgentConfig.Json)); }
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
		}
	}

	/// <summary>
	/// Winning back the space Dev Drives hold on their host drive. A Dev Drive kept in an expandable VHDX file grows as it
	/// fills, and Windows never shrinks the file when things are deleted: here, 23 GB more than the drive used. Heiward
	/// measures every attached expandable virtual disk (no elevation: <see cref="Measure"/>), shows it where it shows disk
	/// space, and offers once to win it back. Turned on (one Windows prompt), it sets up a job in
	/// %ProgramFiles%\Heiward\Dev Drives that runs as SYSTEM as Windows next shuts down or restarts, once everyone has signed
	/// out: a service of its own, which Windows waits for then (as Windows started, a quick sign-in beat it). It pauses Fast
	/// Startup while it waits, so that a shutdown is a whole one. compact.ps1 trims
	/// each approved disk's free space, detaches it, compacts it read-only and attaches it again as Windows had it, with
	/// the same volumes at the same letters. It does nothing until the person turns it on, touches only the disks they saw
	/// and said yes to, and runs only when enough would come back: whenever it can, or at most every 1 to 7 days, or not at
	/// all, as they choose on the card (<see cref="SetEvery"/>); and after a run that didn't work, not for a while (<see cref="BackOffDays"/>).
	/// </summary>
	static class DevDrives {
		/// <summary>What a run must be able to win back, on one host drive, to be worth a restart's minute.</summary>
		public const long WorthBytes = 10L << 30;
		/// <summary>The same when the host drive is below <see cref="LowHostPercent"/>% free.</summary>
		public const long LowHostWorthBytes = 4L << 30;
		public const double LowHostPercent = 15;
		/// <summary>A disk with less to give back than this is left alone.</summary>
		public const long MinDiskBytes = 1L << 30;
		/// <summary>
		/// The days between runs unless the person chooses more on the card: none, whenever enough can come back (the owner,
		/// 2026-12-17: "attempt it as necessary"). At most <see cref="MostEveryDays"/>. Before job version 6 the wait was
		/// always <see cref="OldEveryDays"/>, and plans said so (<see cref="Every"/>).
		/// </summary>
		public const int EveryDays = 0, MostEveryDays = 7, OldEveryDays = 3;
		/// <summary>The plan as this Heiward writes it: 2, its everyDays the person's choice (<see cref="DevDrivesPlan.Version"/>).</summary>
		public const int PlanVersion = 2;
		public const int MaxTries = 3;
		/// <summary>The most the job waits after runs in a row that didn't work (<see cref="BackOffDays"/>).</summary>
		public const int MostBackOffDays = 7;
		public const string ReadyTask = @"\Heiward\Dev Drives\Get ready", RestartTask = @"\Heiward\Dev Drives\At the next restart";
		/// <summary>The job's services, this and a step's number (compact.ps1's $ServiceName), which Windows waits for one after another as it shuts down.</summary>
		public const string ServiceName = "HeiwardDevDrives";
		/// <summary>A run as Windows shuts down stops compacting after this long, the drive put back first (compact.ps1's $ShutdownMinutes).</summary>
		public const int ShutdownMinutes = 10;
		/// <summary>
		/// How long a disk takes, in seconds for each gigabyte it gives back, until a run on this PC measured its own
		/// (compact.ps1's $SecondsPerGB; its first PC took about 18); and never less than <see cref="LeastSeconds"/> (its $LeastSeconds).
		/// </summary>
		public const double SecondsPerGB = 20;
		public const int LeastSeconds = 30;
		/// <summary>"Get ready" asked at most this often, unless a disk needs putting back.</summary>
		static readonly TimeSpan AskEvery = TimeSpan.FromHours(6);
		/// <summary>"Get ready" asked to measure again, a measure out of date (<see cref="Stale"/>), at most this often.</summary>
		internal static readonly TimeSpan StaleAskEvery = TimeSpan.FromHours(1);
		/// <summary>The measure is kept this long: the page asks every 20 seconds, and it doesn't change by the second.</summary>
		static readonly TimeSpan KeepMeasure = TimeSpan.FromSeconds(60);

		/// <summary>Where the job lives: %ProgramFiles%\Heiward\Dev Drives, changed only by administrators and SYSTEM.</summary>
		public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Heiward", "Dev Drives");

		// ---------------------------------------------------------------- the measure

		static readonly object measureLock = new();
		static (DateTime At, IReadOnlyList<VirtualDisk> Disks)? measured;

		/// <summary>The expandable virtual disks attached now, Windows' own boot disk left out; empty where there are none (or Windows won't say).</summary>
		public static IReadOnlyList<VirtualDisk> Measure() {
			lock (measureLock) {
				if (measured is { } m && DateTime.UtcNow - m.At < KeepMeasure && DateTime.UtcNow >= m.At) return m.Disks;
				IReadOnlyList<VirtualDisk> disks;
				try { disks = HeiVhd.Disks.Attached().Where(d => d.Expandable && !d.System && d.Measured).Select(Of).ToList(); }
				catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or Win32Exception or IOException or UnauthorizedAccessException) { disks = []; }
				measured = (DateTime.UtcNow, disks);
				return disks;
			}
		}

		internal static VirtualDisk Of(HeiVhd.Disk d) {
			var letters = d.Volumes.SelectMany(v => v.Paths).Where(p => p.Length == 3).ToList();
			string label = d.Volumes.Select(v => v.Label).FirstOrDefault(l => !string.IsNullOrEmpty(l)) ?? "";
			return new VirtualDisk(d.File, letters, label, d.Volumes.Any(v => v.DevDrive), d.FileBytes, d.MaxBytes, d.UsedBytes, d.SlackBytes, d.GrowBytes,
				d.Host, d.HostTotalBytes, d.HostFreeBytes, d.BeyondHostBytes);
		}

		/// <summary>
		/// What each disk can really give back (<see cref="VirtualDisk.WinBytes"/>), as the job last measured it
		/// (state.json's blocks): only while its file is no smaller than then (a compaction since makes it out of date),
		/// and never more than its slack now.
		/// </summary>
		internal static IReadOnlyList<VirtualDisk> Measured(IReadOnlyList<VirtualDisk> disks, DevDrivesState? state) =>
			state?.Blocks is not { Count: > 0 } blocks ? disks : disks.Select(d =>
				blocks.FirstOrDefault(b => b.File.Equals(d.File, StringComparison.OrdinalIgnoreCase)) is { Error: 0, BlockBytes: > 0 } b && b.FileBytes <= d.FileBytes
					? d with {
						WinBytes = Math.Min(b.FreeBytes, d.SlackBytes), MeasuredUtc = b.MeasuredUtc,
						// A state.json without the file's size then (0) doesn't say what the measure was taken against either.
						MeasuredFileBytes = b.FileBytes > 0 ? b.FileBytes : null, MeasuredUsedBytes = b.FileBytes > 0 ? b.UsedBytes : null,
					} : d).ToList();

		/// <summary>
		/// How a disk changed since the job measured it (<see cref="Measured"/>), from what Heiward reads without SYSTEM: how
		/// much its file has grown, how much less its volumes use, and how much more its file holds than they use (its
		/// slack) than then. Null without a measure that says what it was taken against (an older state.json).
		/// </summary>
		internal static (long GrownBytes, long FreedBytes, long SlackGrownBytes)? Since(VirtualDisk d) =>
			d.WinBytes != null && d.MeasuredFileBytes is long file && d.MeasuredUsedBytes is long used
				? (d.FileBytes - file, used - d.UsedBytes, d.SlackBytes - Math.Max(0, file - used)) : null;

		/// <summary>
		/// A disk's measure is out of date: since the job took it, its file's slack has grown by what a run must win back on
		/// its host drive (<see cref="WorthOn"/>), or its volumes' used space has dropped by as much. Only the job can measure
		/// what can really come back (whole empty blocks, as SYSTEM), and it measures only when asked or daily: so an old small
		/// measure would keep it from being asked. Then "Get ready" is asked to measure again (<see cref="Ask"/>).
		/// </summary>
		internal static bool Stale(VirtualDisk d, DevDrivesPlan rules) => Since(d) is { } c && Math.Max(c.SlackGrownBytes, c.FreedBytes) >= WorthOn(d, rules);

		/// <summary>The host drive is below <see cref="DevDrivesPlan.LowHostPercent"/>% free.</summary>
		static bool LowHost(VirtualDisk d, DevDrivesPlan rules) => d.HostTotalBytes > 0 && 100.0 * d.HostFreeBytes / d.HostTotalBytes < rules.LowHostPercent;

		/// <summary>What a run must win back on a disk's host drive: <see cref="DevDrivesPlan.WorthBytes"/>, less when it's low on space.</summary>
		internal static long WorthOn(VirtualDisk d, DevDrivesPlan rules) => LowHost(d, rules) ? rules.LowHostWorthBytes : rules.WorthBytes;

		/// <summary>
		/// What a disk counts for: what it can really give back once the job measures it (<paramref name="measured"/>:
		/// nothing until it has); else, before the job is on, how much more its file holds than it uses, the most it could.
		/// </summary>
		internal static long Can(VirtualDisk d, bool measured) => measured ? d.WinBytes ?? 0 : d.SlackBytes;

		/// <summary>
		/// The disks a run would compact now, biggest first, as compact.ps1's Get-Worth chooses them: those of
		/// <paramref name="approved"/> (all, when null) with at least <see cref="DevDrivesPlan.MinDiskBytes"/> to give back, and
		/// only on a host drive where together they reach <see cref="DevDrivesPlan.WorthBytes"/> (less when it's low on space).
		/// What each gives back is <see cref="Can"/>: measured, once the job measures (<paramref name="measured"/>).
		/// </summary>
		internal static List<VirtualDisk> Worth(IReadOnlyList<VirtualDisk> disks, DevDrivesPlan rules, IReadOnlyCollection<string>? approved = null, bool measured = false) {
			var chosen = new List<VirtualDisk>();
			var fit = disks.Where(d => Can(d, measured) >= rules.MinDiskBytes && (approved == null || approved.Contains(d.File, StringComparer.OrdinalIgnoreCase)));
			foreach (var host in fit.GroupBy(d => d.HostRoot, StringComparer.OrdinalIgnoreCase))
				if (host.Sum(d => Can(d, measured)) >= WorthOn(host.First(), rules)) chosen.AddRange(host);
			return chosen.OrderByDescending(d => Can(d, measured)).ToList();
		}

		// ---------------------------------------------------------------- how often (the card's setting)

		/// <summary>
		/// The days the job waits after a run before it arms again, as job version 6 on reads the plan (compact.ps1's
		/// Plan-Every): its everyDays, 0 to <see cref="MostEveryDays"/>; but a plan an older Heiward wrote (version 1) always
		/// said <see cref="OldEveryDays"/>, the fixed wait it had then, which is none now. A plan set to 0 by hand meant none too.
		/// </summary>
		internal static int Every(DevDrivesPlan plan) =>
			plan.Version < PlanVersion && plan.EveryDays == OldEveryDays ? 0 : Math.Clamp(plan.EveryDays, 0, MostEveryDays);

		/// <summary>The plan as this Heiward writes it: version 1's fixed wait read as none (<see cref="Every"/>), and its version raised.</summary>
		internal static DevDrivesPlan Migrated(DevDrivesPlan plan) {
			plan.EveryDays = Every(plan);
			plan.Version = Math.Max(plan.Version, PlanVersion);
			return plan;
		}

		/// <summary>
		/// How long the job waits after the last of <paramref name="misses"/> runs in a row that didn't work (failed, or
		/// given up with nothing won back) before it arms again (compact.ps1's Back-Off-Days): a day, then 2, 4, and at most
		/// <see cref="MostBackOffDays"/>. A drive that can't be compacted isn't tried at every shutdown.
		/// </summary>
		internal static int BackOffDays(int misses) => misses <= 0 ? 0 : Math.Min(MostBackOffDays, 1 << Math.Min(misses - 1, 3));

		/// <summary>The card's choice, as <c>hei devdrives --every</c> takes it: "off", or 0 (whenever enough can come back) to <see cref="MostEveryDays"/> days; null for anything else.</summary>
		internal static (bool Off, int Days)? ParseEvery(string? value) =>
			value?.Trim().ToLowerInvariant() switch {
				"off" => (true, 0),
				{ } v when int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int days) && days <= MostEveryDays => (false, days),
				_ => null,
			};

		// ---------------------------------------------------------------- the job's files

		static T? Read<T>(string name) where T : class {
			try {
				string path = Path.Combine(Folder, name);
				return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path).TrimStart('\uFEFF'), AgentConfig.Json) : null;
			}
			catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
		}

		/// <summary>A job script's version, its <c>$JobVersion</c> line: 1 for the first, which had none.</summary>
		internal static int ScriptVersion(string script) =>
			Regex.Match(script, @"^\$JobVersion = (\d+)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant) is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 1;

		/// <summary>The version of the job this Heiward carries, which turning it on (or updating it) puts in <see cref="Folder"/>.</summary>
		public static int JobVersion => ScriptVersion(Encoding.UTF8.GetString(Resource("compact.ps1")));

		/// <summary>The version of the job set up on this PC; null without one.</summary>
		static int? InstalledJobVersion() {
			try { string path = Path.Combine(Folder, "compact.ps1"); return File.Exists(path) ? ScriptVersion(File.ReadAllText(path)) : null; }
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
		}

		/// <summary>Fast Startup (HiberbootEnabled 1), as Windows has it now: with it on, Shut down doesn't start Windows afresh.</summary>
		static bool FastStartupOn() {
			try {
				using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power");
				return key?.GetValue("HiberbootEnabled") is int v && v == 1;
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
		}

		/// <summary>The job's plan; null while it's off.</summary>
		public static DevDrivesPlan? Plan() => Read<DevDrivesPlan>("plan.json") is { Disks.Count: > 0 } p ? p : null;
		public static DevDrivesState? State() => Read<DevDrivesState>("state.json");
		/// <summary>A run of the job is under way, or one stopped mid-disk and something is still to put back.</summary>
		static bool RunningFile() { try { return File.Exists(Path.Combine(Folder, "running.json")); } catch { return false; } }

		// ---------------------------------------------------------------- what the page and /api/disk show

		/// <summary>One look at the job and the disks, for the page, /api/disk and the tend.</summary>
		/// <param name="Installed">The version of the job set up on this PC (<see cref="ScriptVersion"/>); null without one.</param>
		/// <param name="Current">The version this Heiward carries.</param>
		/// <param name="FastStartup">Fast Startup is on now.</param>
		internal sealed record Look(IReadOnlyList<VirtualDisk> Disks, DevDrivesPlan? Plan, DevDrivesState? State, bool Running, DevDrivesNotes Notes, DateTime NowUtc,
			int? Installed = null, int Current = 4, bool FastStartup = false) {
			public DevDrivesPlan Rules => Plan ?? new DevDrivesPlan();
			/// <summary>The job's version: the one set up here, or the one turning it on would set up.</summary>
			int Version => Plan != null ? Installed ?? 1 : Current;
			/// <summary>A shutdown starts the job too (version 2 on), not only a restart.</summary>
			public bool AtShutdown => Version >= 2;
			/// <summary>It runs as Windows shuts down or restarts, once everyone has signed out (version 3 on); before, as Windows started, and a quick sign-in stopped it.</summary>
			public bool AfterSignOut => Version >= 3;
			/// <summary>The job set up here is older than this Heiward's: the card offers to update it (one Windows prompt).</summary>
			public bool UpdateReady => Plan != null && (Installed ?? 1) < Current;
			/// <summary>The job paused Fast Startup while it's armed, and puts it back after.</summary>
			public bool FastStartupPaused => State?.FastStartupWas != null;
			/// <summary>
			/// The job set up here measures what each disk can really give back (version 4 on): the card goes by that. An
			/// older job, and the card before it's on, can only go by how much more the files hold than they use.
			/// </summary>
			public bool Measures => Plan != null && Version >= 4;
			/// <summary>The disks a run would compact now (approved ones, once it's on), by what they can really give back once measured.</summary>
			public List<VirtualDisk> Worth => DevDrives.Worth(Disks, Rules, Plan?.Disks, Measures);
			/// <summary>The same for every disk, approved or not, by how much more their files hold than they use: what the card offers.</summary>
			public List<VirtualDisk> Offer => DevDrives.Worth(Disks, Rules);
			/// <summary>The job measures, and an approved disk attached has no measure yet (or one a compaction made out of date): "Get ready" measures it.</summary>
			public bool Unmeasured => Measures && Disks.Any(d => d.WinBytes == null && Plan!.Disks.Contains(d.File, StringComparer.OrdinalIgnoreCase));
			/// <summary>The approved disks whose measure is out of date (<see cref="DevDrives.Stale"/>): the card doesn't show it as now, and "Get ready" measures them again.</summary>
			public List<VirtualDisk> Stale => Measures ? Disks.Where(d => Plan!.Disks.Contains(d.File, StringComparer.OrdinalIgnoreCase) && DevDrives.Stale(d, Rules)).ToList() : [];
			/// <summary>Heiward asked "Get ready" within the hour, after the out-of-date measures were taken: it's measuring again.</summary>
			public bool Measuring => Notes.AskedUtc is { } asked && asked <= NowUtc && NowUtc - asked < StaleAskEvery && Stale.All(d => d.MeasuredUtc is not { } at || asked >= at);
			/// <summary>What the next run would win back (the job on), or the most the card's offer could (off).</summary>
			public long WorthBytes => Plan != null ? Worth.Sum(d => Can(d, Measures)) : Offer.Sum(d => d.SlackBytes);
			public bool Armed => State?.ArmedUtc != null;
			public DevDrivesRun? LastRun => State?.Runs.FirstOrDefault(r => r.Outcome != "waited") ?? State?.Runs.FirstOrDefault();
			/// <summary>
			/// The job set up here goes by the card's choice (version 6 on): how often, or off, and a wait after runs that
			/// didn't work. An older one waits its plan's everyDays as written, and can't be off: choosing on the card updates it too.
			/// </summary>
			public bool FollowsChoice => Plan != null && Version >= 6;
			/// <summary>Turned off on the card: the job neither arms nor runs, set up still.</summary>
			public bool Off => FollowsChoice && Plan!.Off;
			/// <summary>The days the job waits after a run before it arms again (0: whenever enough can come back), as the job set up here reads its plan.</summary>
			public int EveryDays => Plan == null ? DevDrives.EveryDays : FollowsChoice ? Every(Plan) : Math.Max(0, Plan.EveryDays);
			/// <summary>From when the job waits after runs that didn't work (version 6 on: <see cref="BackOffDays"/>); null when it doesn't.</summary>
			DateTime? BackOffUntilUtc => FollowsChoice && State is { Misses: > 0, MissedUtc: { } missed } s ? missed.AddDays(BackOffDays(s.Misses)) : null;
			/// <summary>
			/// The next run may be armed from then: a run went less than <see cref="EveryDays"/> days ago, or the last didn't
			/// work (<see cref="BackOffDays"/>); null when now.
			/// </summary>
			public DateTime? WaitsUntilUtc {
				get {
					DateTime? every = EveryDays > 0 && State?.LastRunUtc is { } last ? last.AddDays(EveryDays) : null;
					DateTime? until = BackOffUntilUtc is { } back && (every == null || back > every) ? back : every;
					return until > NowUtc ? until : null;
				}
			}
			/// <summary>The wait is the one after a run that didn't work, not the person's days.</summary>
			public bool WaitsAfterMiss => WaitsUntilUtc is { } until && until == BackOffUntilUtc;
			/// <summary>An approved disk isn't attached although Windows attaches it (or a run stopped mid-disk): the job puts it back.</summary>
			public bool Missing => Plan != null && (Running || Plan.Disks.Any(f => !Disks.Any(d => d.File.Equals(f, StringComparison.OrdinalIgnoreCase)) && AutoAttached(f)));
			/// <summary>
			/// How much longer the next shutdown or restart takes for the run, in minutes (<see cref="DevDrives.ExtraMinutes"/>):
			/// once the job measures what can come back; null before (it takes as long as what really comes back).
			/// </summary>
			public int? ExtraMinutes => Measures ? DevDrives.ExtraMinutes(Worth, State) : null;
		}

		/// <summary>
		/// Seconds for each gigabyte a disk gives back, as this PC's runs measured it (compact.ps1's Get-Rate: the disks
		/// that gave back a gigabyte or more); <see cref="SecondsPerGB"/> before any did. A compaction moves a block from the
		/// file's end into each block it gives back: its time goes with what it gives back, not the file's size.
		/// </summary>
		internal static double Rate(DevDrivesState? state) {
			var done = (state?.Runs ?? []).SelectMany(r => r.Disks).Where(d => d.Outcome == "done" && d.Seconds > 0 && d.WonBytes >= 1L << 30).ToList();
			return done.Count > 0 ? done.Sum(d => d.Seconds) / (done.Sum(d => (double)d.WonBytes) / (1L << 30)) : SecondsPerGB;
		}

		/// <summary>
		/// How much longer a shutdown or restart takes for a run on <paramref name="disks"/>, in whole minutes: each disk's
		/// time as compact.ps1's Estimate-Seconds has it, together, and never more than a run may take (it stops compacting
		/// after <see cref="ShutdownMinutes"/>, then puts the drive back). At least a minute.
		/// </summary>
		/// <summary>"a minute", "4 minutes".</summary>
		public static string Minutes(int minutes) => minutes == 1 ? "a minute" : $"{minutes} minutes";

		internal static int ExtraMinutes(IEnumerable<VirtualDisk> disks, DevDrivesState? state) {
			double rate = Rate(state);
			double seconds = disks.Sum(d => Math.Max(LeastSeconds, rate * (d.WinBytes ?? 0) / (double)(1L << 30)));
			return (int)Math.Clamp(Math.Ceiling(seconds / 60), 1, ShutdownMinutes + 1);
		}

		public static Look Now(DateTime? nowUtc = null) {
			// The demo (DemoMode, HEIWARD_DEMO=1): its made-up PC's Dev Drives and job, never this one's.
			if (DemoMode.World is { } demo) return demo.DevDrives(nowUtc ?? DateTime.UtcNow);
			DevDrivesState? state = State();
			return new(Measured(Measure(), state), Plan(), state, RunningFile(), DevDrivesNotes.Load(), nowUtc ?? DateTime.UtcNow,
				InstalledJobVersion(), JobVersion, FastStartupOn());
		}

		/// <summary>Windows attaches the file at boot (its AutoAttachVirtualDisks entry, readable by everyone).</summary>
		static bool AutoAttached(string file) {
			try {
				using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\AutoAttachVirtualDisks");
				if (key == null) return false;
				foreach (string name in key.GetSubKeyNames()) {
					using var entry = key.OpenSubKey(name);
					if (entry?.GetValue("Path") is string path && path.Equals(file, StringComparison.OrdinalIgnoreCase)) return true;
				}
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
			return false;
		}

		/// <summary>
		/// /api/state's devDrives, for the page's Dev Drives block on the Drives tab: null on a PC without an expandable
		/// virtual disk and without the job. The files' paths only with developer mode on (<paramref name="paths"/>).
		/// <paramref name="pending"/> comes first: <see cref="Pending"/> notes a request that just ended, which <paramref name="look"/> then reads.
		/// </summary>
		internal static object? View(string? pending, Func<Look> look, bool paths, bool manor) {
			Look now = look();
			// A measure out of date, seen as the page asks: the tend asks "Get ready" now, not at its next hourly round.
			if (Ask(now) == StaleWhy) Wake(now.NowUtc);
			return View(now, paths, manor, pending);
		}

		internal static object? View(Look look, bool paths, bool manor, string? pending) {
			if (look.Disks.Count == 0 && look.Plan == null) return null;
			var worth = look.Plan != null ? look.Worth : look.Offer;
			var stale = look.Stale;
			DevDrivesRun? last = look.LastRun;
			return new {
				on = look.Plan != null,
				// The page waits for the Windows prompt and the setup ("on" or "off") while this says so.
				pending,
				manor,
				disks = look.Disks.Select(d => new {
					name = d.Name, letters = d.Letters, label = d.Label, devDrive = d.DevDrive, file = paths ? d.File : null, host = d.HostRoot.Length == 3 ? d.HostRoot : null,
					fileBytes = d.FileBytes, maxBytes = d.MaxBytes, usedBytes = d.UsedBytes, slackBytes = d.SlackBytes, growBytes = d.GrowBytes,
					// What a compaction can really give back, as the job measured it: null until it has.
					winBytes = d.WinBytes,
					measuredUtc = d.WinBytes != null ? d.MeasuredUtc : null,
					// That measure is out of date: how much the file has grown and how much less the drive holds since (each 0 at
					// least), which the card says in place of what could come back then. Null while it isn't.
					stale = stale.Contains(d) && Since(d) is { } c ? new { grownBytes = Math.Max(0, c.GrownBytes), freedBytes = Math.Max(0, c.FreedBytes) } : null,
					hostFreeBytes = d.HostFreeBytes, beyondHostBytes = d.BeyondHostBytes,
					approved = look.Plan?.Disks.Contains(d.File, StringComparer.OrdinalIgnoreCase) ?? false,
					chosen = worth.Contains(d),
				}),
				// An approved disk's measure is out of date, and whether Heiward has asked the job to measure again since.
				stale = stale.Count > 0,
				measuring = stale.Count > 0 && look.Measuring,
				slackBytes = look.Disks.Sum(d => d.SlackBytes),
				// What the next run would win back, or the card offers: 0 when it isn't worth a restart. Measured (the
				// disks' blocks holding no data) once the job measures; before, the most it could be.
				worthBytes = look.WorthBytes,
				measured = look.Measures,
				thresholds = new { worthBytes = look.Rules.WorthBytes, lowHostWorthBytes = look.Rules.LowHostWorthBytes, lowHostPercent = look.Rules.LowHostPercent, everyDays = look.EveryDays },
				// How often, as the card's setting shows it: off (the job set up, neither arming nor running), or the days it
				// waits after a run before it arms again (0: whenever enough can come back).
				off = look.Off,
				everyDays = look.EveryDays,
				// The job set up here goes by that choice; an older one waits its fixed days, and choosing updates it too.
				followsChoice = look.FollowsChoice,
				armed = look.Armed,
				armedBytes = look.Armed ? look.State?.ArmedBytes : null,
				waitsUntilUtc = look.Plan != null && !look.Armed && !look.Off ? look.WaitsUntilUtc : null,
				// That wait follows a run that didn't work (a day, then longer), not the person's days.
				waitsAfterMiss = look.Plan != null && !look.Armed && !look.Off && look.WaitsAfterMiss,
				running = look.Running,
				// A shutdown starts it too (the job set up here, or the one turning it on sets up); else a restart only.
				atShutdown = look.AtShutdown,
				// It runs as Windows shuts down, once everyone has signed out; else as Windows starts, before anyone signs in.
				afterSignOut = look.AfterSignOut,
				// How much longer the next shutdown or restart takes for the run, in minutes: the card says so ahead of time.
				// Null until the job measures what can come back.
				extraMinutes = look.ExtraMinutes,
				// The job set up here is older than this Heiward's: the card offers to update it.
				update = look.UpdateReady,
				// "paused": the job paused Fast Startup until its run; "on"; "off".
				fastStartup = look.FastStartupPaused ? "paused" : look.FastStartup ? "on" : "off",
				lastRun = last == null ? null : new {
					startedUtc = last.StartedUtc, endedUtc = last.EndedUtc, seconds = last.Seconds, at = AtOf(last), outcome = last.Outcome, why = last.Why, wonBytes = last.WonBytes,
					disks = last.Disks.Select(r => new {
						name = new VirtualDisk(r.File, r.Letters, r.Label, true, 0, 0, 0, 0, 0, "", 0, 0, 0).Name, file = paths ? r.File : null,
						beforeBytes = r.BeforeBytes, afterBytes = r.AfterBytes, wonBytes = r.WonBytes, seconds = r.Seconds, outcome = r.Outcome, why = r.Why,
					}),
				},
				// All the runs' total, for "won back so far".
				wonBytes = look.State?.Runs.Sum(r => r.WonBytes) ?? 0,
				error = look.Notes.ErrorUtc is { } at && look.NowUtc - at < TimeSpan.FromDays(1) ? look.Notes.Error : null,
			};
		}

		/// <summary>/api/disk's virtualDisks: every expandable virtual disk attached, measured now (see the README).</summary>
		internal static object Disks(Look look) => look.Disks.Select(d => new {
			file = d.File, name = d.Name, letters = d.Letters, label = d.Label, devDrive = d.DevDrive, host = d.HostRoot,
			fileBytes = d.FileBytes, maxBytes = d.MaxBytes, usedBytes = d.UsedBytes, slackBytes = d.SlackBytes, winBytes = d.WinBytes, growBytes = d.GrowBytes,
			hostFreeBytes = d.HostFreeBytes, beyondHostBytes = d.BeyondHostBytes,
		}).ToList();

		/// <summary>/api/disk's winBack: the job, on or off, what it would win back, and its last run (see the README).</summary>
		internal static object WinBack(Look look) {
			DevDrivesRun? last = look.LastRun;
			return new {
				on = look.Plan != null,
				off = look.Off,
				everyDays = look.EveryDays,
				worthBytes = look.WorthBytes,
				measured = look.Measures,
				armed = look.Armed,
				armedBytes = look.Armed ? look.State?.ArmedBytes : null,
				waitsUntilUtc = look.Plan != null && !look.Armed && !look.Off ? look.WaitsUntilUtc : null,
				lastRun = last == null ? null : new { endedUtc = last.EndedUtc, at = AtOf(last), outcome = last.Outcome, why = last.Why, wonBytes = last.WonBytes, seconds = last.Seconds },
			};
		}

		/// <summary>The stable start of every /api/disk warning about the Dev Drives job, which an alarm can be keyed on.</summary>
		public const string WarningPrefix = "Dev Drives: ";

		/// <summary>
		/// /api/disk's warnings about the job: enough to win back with the job off; the last run failed, or left a drive
		/// to put back. Each starts with <see cref="WarningPrefix"/>, never a drive's root, so it isn't taken for a drive's.
		/// </summary>
		internal static List<string> Warnings(Look look) {
			var warnings = new List<string>();
			if (look.Plan == null) {
				long offer = look.WorthBytes;
				if (offer > 0)
					warnings.Add($"{WarningPrefix}the files of {Names(look.Offer)} hold {Format.Bytes(offer)} more than they use, and some of it could come back. Turn it on at the top of Heiward's page: it measures how much can, and wins that back at a restart or shutdown when it's worth it.");
				return warnings;
			}
			if (look.Missing)
				warnings.Add($"{WarningPrefix}a drive Heiward compacts isn't attached as it was. Heiward puts it back within the hour; else restart the PC.");
			// A failed run: for two days, or a day longer than the person's days between runs.
			if (look.LastRun is { Outcome: "failed" } failed && failed.EndedUtc is { } ended && look.NowUtc - ended < TimeSpan.FromDays(Math.Max(look.EveryDays, 1) + 1))
				warnings.Add($"{WarningPrefix}winning back space as Windows {(AtOf(failed) == "shutdown" ? "shut down" : "started")} on {ended.ToLocalTime():d MMM HH:mm} didn't work: {failed.Why}");
			return warnings;
		}

		/// <summary>When a run was: "shutdown" (as Windows shut down or restarted) or "start" (as Windows started: an older job's runs too).</summary>
		internal static string AtOf(DevDrivesRun run) => run.At == "shutdown" ? "shutdown" : "start";

		static string Names(IReadOnlyList<VirtualDisk> disks) => disks.Count == 1 ? disks[0].Name : string.Join(", ", disks.Take(disks.Count - 1).Select(d => d.Name)) + " and " + disks[^1].Name;

		// ---------------------------------------------------------------- tending, from the page's process

		static TaskCompletionSource? waking;
		static DateTime wokenUtc;

		/// <summary>
		/// The page's own clock for the job: two minutes after it starts, then hourly, until it stops; and at once when the
		/// page sees a measure out of date (<see cref="Wake"/>).
		/// </summary>
		public static async Task RunAsync(AgentConfig cfg, CancellationToken ct) {
			try {
				await Task.Delay(TimeSpan.FromMinutes(2), ct);
				while (!ct.IsCancellationRequested) {
					var wake = waking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
					try { await TendAsync(cfg, ct); }
					catch (Exception e) when (e is not OperationCanceledException) { AgentPaths.AppendLog("Dev Drives: tending failed: " + e.Message); }
					try { await wake.Task.WaitAsync(TimeSpan.FromHours(1), ct); }
					catch (TimeoutException) { /* the hourly round */ }
				}
			}
			catch (OperationCanceledException) { /* the page is closing */ }
		}

		/// <summary>
		/// Wakes the tend now (<see cref="RunAsync"/>): at most every <see cref="StaleAskEvery"/>, so a page asking every 20
		/// seconds never asks "Get ready" that often, even were Heiward's notes not saved. Never in the demo.
		/// </summary>
		static void Wake(DateTime nowUtc) {
			if (DemoMode.World != null || (nowUtc - wokenUtc < StaleAskEvery && nowUtc >= wokenUtc)) return;
			wokenUtc = nowUtc;
			waking?.TrySetResult();
		}

		/// <summary><see cref="Ask"/>'s reason when a measure is out of date: the only one the page wakes the tend for.</summary>
		internal const string StaleWhy = "to measure again";

		/// <summary>
		/// Why the tend asks "Get ready" now, for its log; null when it doesn't. At once to put a drive back; to disarm, arm
		/// or measure what can come back at most every <see cref="AskEvery"/>; and to measure again, a measure out of date
		/// (<see cref="Stale"/>), at most every <see cref="StaleAskEvery"/>, although the old measure says too little.
		/// Turned off on the card: only to put a drive back, or to disarm (the choice disarms at once; this is if that didn't).
		/// </summary>
		internal static string? Ask(Look look) {
			if (look.Plan == null) return null;
			if (look.Missing) return "to put a drive back";
			// Since Heiward last asked; null when it hasn't, or the clock went back past it.
			TimeSpan? since = look.Notes.AskedUtc is { } asked && asked <= look.NowUtc ? look.NowUtc - asked : null;
			bool often = since < AskEvery;
			if (look.Armed && (look.Off || look.Worth.Count == 0)) return often ? null : "to disarm";
			if (look.Off) return null;
			if (!look.Armed && look.Worth.Count > 0 && look.WaitsUntilUtc == null) return often ? null : "to arm";
			if (look.Unmeasured) return often ? null : "to measure";
			return look.Stale.Count > 0 && !(since < StaleAskEvery) ? StaleWhy : null;
		}

		/// <summary>
		/// Once an hour from the page's process (<see cref="DiskWatch.RunAsync"/>): asks "Get ready" (as SYSTEM, which the
		/// person's account may start and nothing more) when the job should arm, disarm or put a drive back; and without a
		/// manor, a notification for each run's result and, once, the offer. At a manor, /api/disk's warnings reach the
		/// staff instead.
		/// </summary>
		public static async Task TendAsync(AgentConfig cfg, CancellationToken ct) {
			Look look = Now();
			DevDrivesNotes notes = look.Notes;
			bool standalone = Manor.Load() == null && cfg.Toast;
			if (look.Plan == null) {
				long offer = look.Offer.Sum(d => d.SlackBytes);
				if (standalone && offer > 0 && notes.OfferedUtc == null && !DevBuild.Current) {
					notes.OfferedUtc = look.NowUtc;
					notes.Save();
					await Toast.ShowAsync($"Your Dev Drives' files hold {Format.Bytes(offer)} more than they use",
						"Windows never gives any of it back by itself. Turned on from the top of its page, Heiward measures how much can come back, and wins it back at a restart or shutdown.", ReviewServer.PageUrl(cfg.Port));
				}
				return;
			}
			if (Ask(look) is { } why) {
				notes.AskedUtc = look.NowUtc;
				notes.Save();
				string? error = await AskReadyAsync(look.Plan, ct);
				// A measure out of date: which disk, and how it changed since, so the log says why.
				string what = why == StaleWhy ? why + ": " + string.Join("; ", look.Stale.Select(d => Since(d) is { } c
					? $"{d.Name} measured {d.MeasuredUtc:u}, its file grown {Format.Bytes(Math.Max(0, c.GrownBytes))} since and holding {Format.Bytes(c.SlackGrownBytes)} more than its drive uses" : d.Name)) : why;
				AgentPaths.AppendLog(error == null ? $"Dev Drives: asked the job to get ready ({what})" : $"Dev Drives: couldn't ask the job to get ready ({what}): " + error);
			}
			if (standalone && look.LastRun is { EndedUtc: { } ended } run && run.Outcome != "waited" && (notes.ToldRunUtc == null || ended > notes.ToldRunUtc)) {
				notes.ToldRunUtc = ended;
				notes.Save();
				if (look.NowUtc - ended < TimeSpan.FromDays(2) && Told(run) is var (title, body))
					await Toast.ShowAsync(title, body, ReviewServer.PageUrl(cfg.Port));
			}
		}

		/// <summary>A run's notification: what it won back, or why it couldn't; null for a run with nothing to say.</summary>
		internal static (string Title, string Body)? Told(DevDrivesRun run) => run.Outcome switch {
			"done" when run.WonBytes > 0 => ($"Won back {Format.Bytes(run.WonBytes)} from your Dev Drives",
				$"As Windows {(AtOf(run) == "shutdown" ? "shut down" : "started")}, in {Math.Max(1, Math.Round(run.Seconds))} seconds. Your drives are where they were."),
			"failed" => ("Couldn't win back space from your Dev Drives", run.Why + " Your drives are as they were."),
			"stopped" when run.WonBytes == 0 => ("Dev Drives: tries again at the next restart or shutdown", run.Why),
			_ => null,
		};

		/// <summary>Starts "Get ready" (schtasks /Run): null when it started, else why not.</summary>
		static async Task<string?> AskReadyAsync(DevDrivesPlan plan, CancellationToken ct) {
			try {
				var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
				psi.ArgumentList.Add("/Run");
				psi.ArgumentList.Add("/TN");
				psi.ArgumentList.Add(plan.Tasks.Ready);
				using Process p = Process.Start(psi)!;
				string err = await p.StandardError.ReadToEndAsync(ct);
				await p.WaitForExitAsync(ct);
				return p.ExitCode == 0 ? null : err.Trim() is { Length: > 0 } e ? e : "exit " + p.ExitCode;
			}
			catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException) { return e.Message; }
		}

		// ---------------------------------------------------------------- turning it on and off

		static readonly object pendingLock = new();
		static (string What, Process Process)? pending;

		/// <summary>"on", "off", "update" or "every" while the page's request waits for the Windows prompt and the setup; else null.</summary>
		public static string? Pending() {
			lock (pendingLock) {
				if (pending is not { } p) return null;
				bool exited;
				int code = 0;
				try { exited = p.Process.HasExited; if (exited) code = p.Process.ExitCode; }
				catch (InvalidOperationException) { exited = true; }
				if (!exited) return p.What;
				pending = null;
				measured = null;
				p.Process.Dispose();
				string doing = Doing(p.What);
				Noted(code == 0 ? null : $"{doing} didn't work. Nothing else changed.");
				AgentPaths.AppendLog($"Dev Drives: {doing.ToLowerInvariant()} {(code == 0 ? "done" : "failed: exit " + code)}");
				return null;
			}
		}

		/// <summary>"Updating it", "Turning it on", "Changing how often it runs": what the page's request is doing.</summary>
		static string Doing(string what) => what switch { "update" => "Updating it", "every" => "Changing how often it runs", _ => "Turning it " + what };

		/// <summary>
		/// The page's Turn on or Turn off: starts <c>hei devdrives --on</c> (with this account and the disks the card shows)
		/// or <c>--off</c> as administrator, which Windows asks the person about; its Update it, <c>--update</c>; its choice of
		/// how often (<paramref name="every"/>: "off", or 0 to 7 days), <c>--every</c>. Null when it started, else why not.
		/// </summary>
		public static string? Start(bool on, bool update = false, string? every = null) {
			lock (pendingLock) {
				if (pending != null && Pending() != null) return "Heiward is busy with it already: " + Doing(pending.Value.What).ToLowerInvariant() + ".";
				if (every != null && ParseEvery(every) == null) return "Choose Off, or 0 to " + MostEveryDays + " days.";
				var args = new List<string> { "devdrives" };
				if (every != null) { args.Add("--every"); args.Add(every.Trim().ToLowerInvariant()); }
				else args.Add(update ? "--update" : on ? "--on" : "--off");
				if (on && !update && every == null) {
					Look look = Now();
					var disks = look.Offer.Count > 0 ? look.Offer : look.Disks.Where(d => d.SlackBytes >= look.Rules.MinDiskBytes).ToList();
					if (disks.Count == 0) return "No Dev Drive holds enough it doesn't use to be worth it now.";
					if (WindowsIdentity.GetCurrent().User?.Value is { } sid) { args.Add("--user"); args.Add(sid); }
					foreach (VirtualDisk d in disks) { args.Add("--disk"); args.Add(d.File); }
				}
				try {
					var psi = new ProcessStartInfo(Environment.ProcessPath ?? "hei.exe") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
					foreach (string a in args) psi.ArgumentList.Add(a);
					Process? p = Process.Start(psi);
					if (p == null) return "Windows didn't start it.";
					pending = (every != null ? "every" : update ? "update" : on ? "on" : "off", p);
					return null;
				}
				catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return "Windows asked for permission, and it wasn't given: nothing changed."; }
				catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return e.Message; }
			}
		}

		static bool Elevated() {
			using var me = WindowsIdentity.GetCurrent();
			return new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator);
		}

		static readonly Regex UserSid = new(@"^S-1-5-21-\d+(-\d+)+$", RegexOptions.CultureInvariant);

		/// <summary>
		/// <c>hei devdrives --on</c>, as administrator: writes the job's files (from hei.exe's own resources) and plan into
		/// <see cref="Folder"/>, then runs compact.ps1's SetUp, which registers its tasks and arms the next restart when
		/// enough can come back. Only for <paramref name="files"/> attached now as expandable virtual disks. 0 when done.
		/// </summary>
		public static int TurnOn(IReadOnlyList<string> files, IReadOnlyList<string> users, Action<string> say) {
			if (!Elevated()) { say("Turning it on needs administrator rights: Heiward's page asks Windows for them."); return 2; }
			var attached = Measure();
			// The disks named, and only those (each attached now); every one worth it only when none is named.
			var disks = files.Count > 0
				? files.Select(f => attached.FirstOrDefault(d => d.File.Equals(f, StringComparison.OrdinalIgnoreCase))).OfType<VirtualDisk>().Select(d => d.File).Distinct().ToList()
				: Worth(attached, new DevDrivesPlan()).Select(d => d.File).ToList();
			if (files.Count > 0 && disks.Count < files.Count) { say("Not attached now as an expandable virtual disk: " + string.Join(", ", files.Where(f => !disks.Contains(f, StringComparer.OrdinalIgnoreCase)))); return 1; }
			if (disks.Count == 0) { say("No expandable virtual disk is attached that holds enough it doesn't use."); return 1; }
			try {
				string parent = Path.GetDirectoryName(Folder)!;
				foreach (string dir in new[] { parent, Folder }) {
					if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) { say($"{dir} is a link: Heiward won't put the job there."); return 1; }
					Directory.CreateDirectory(dir);
				}
				WriteJobFiles();
				// An older Heiward's plan, its fixed wait read as none (Migrated); and turned on, it isn't off.
				DevDrivesPlan plan = Migrated(Read<DevDrivesPlan>("plan.json") ?? new DevDrivesPlan());
				plan.Off = false;
				plan.Disks = plan.Disks.Concat(disks).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
				plan.Users = plan.Users.Concat(users.Where(u => UserSid.IsMatch(u))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
				var exes = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Heiward", "hei.exe") };
				if (Environment.ProcessPath is { } self && !DevBuild.Current) exes.Add(self);
				plan.Heiward = plan.Heiward.Concat(exes).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
				plan.SetUpUtc = DateTime.UtcNow;
				WritePlan(plan);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { say("Couldn't write the job's files: " + e.Message); return 1; }
			int rc = RunScript("SetUp", say);
			if (rc == 0) say($"Turned on for {string.Join(", ", disks)}.");
			return rc;
		}

		/// <summary>The job's script, its native code and its service's, from hei.exe's own resources (the script's setup builds the two).</summary>
		static void WriteJobFiles() {
			foreach (string name in new[] { "VhdNative.cs", "service.cs", "compact.ps1" }) File.WriteAllBytes(Path.Combine(Folder, name), Resource(name));
		}

		/// <summary>The job's plan.json, as compact.ps1 reads it (in <see cref="Folder"/>, which only administrators can change).</summary>
		static void WritePlan(DevDrivesPlan plan) => File.WriteAllText(Path.Combine(Folder, "plan.json"), JsonSerializer.Serialize(plan, AgentConfig.Json));

		/// <summary>
		/// <c>hei devdrives --update</c>, as administrator: puts this Heiward's job in place of an older one set up here,
		/// keeping its plan (the disks said yes to; an older Heiward's fixed wait read as none: <see cref="Migrated"/>) and its
		/// state, then runs its SetUp again (the tasks, and arming as before). The files in <see cref="Folder"/> are written
		/// only by an administrator: a newer Heiward can't update them by itself. 0 when done.
		/// </summary>
		public static int Update(Action<string> say) {
			if (!Elevated()) { say("Updating it needs administrator rights: Heiward's page asks Windows for them."); return 2; }
			if (Plan() is not { } plan) { say("It's off: turning it on sets up this Heiward's job."); return 1; }
			try {
				if ((File.GetAttributes(Folder) & FileAttributes.ReparsePoint) != 0) { say($"{Folder} is a link: Heiward won't write there."); return 1; }
				WriteJobFiles();
				WritePlan(Migrated(plan));
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { say("Couldn't write the job's files: " + e.Message); return 1; }
			int rc = RunScript("SetUp", say);
			if (rc == 0) say("Updated: it runs as Windows shuts down or restarts now, once you've signed out, " + EveryWords(plan) + ".");
			return rc;
		}

		/// <summary>"whenever enough can come back", "at most every 3 days", "turned off": how often the plan says the job runs.</summary>
		internal static string EveryWords(DevDrivesPlan plan) => plan.Off ? "turned off" : Every(plan) switch {
			0 => "whenever enough can come back",
			1 => "at most once a day",
			int days => $"at most every {days} days",
		};

		/// <summary>
		/// <c>hei devdrives --every</c>, as administrator: the card's choice of how often (<paramref name="value"/>: "off", or
		/// 0, whenever enough can come back, to <see cref="MostEveryDays"/> days), written in the plan, which only
		/// administrators can change and the job reads as data (range-checked: compact.ps1's Plan-Every). Then the job goes
		/// by it at once (its Arm: armed, or disarmed when off); an older job set up here is updated first, so that it does.
		/// Off keeps the job set up: choosing a number again turns it back on. 0 when done.
		/// </summary>
		public static int SetEvery(string value, Action<string> say) {
			if (!Elevated()) { say("Changing it needs administrator rights: Heiward's page asks Windows for them."); return 2; }
			if (ParseEvery(value) is not { } choice) { say($"Choose off, or 0 (whenever enough can come back) to {MostEveryDays} days."); return 1; }
			var (off, days) = choice;
			if (Plan() is not { } plan) { say("It isn't turned on: turning it on sets it up."); return 1; }
			bool older = (InstalledJobVersion() ?? 1) < JobVersion;
			try {
				if ((File.GetAttributes(Folder) & FileAttributes.ReparsePoint) != 0) { say($"{Folder} is a link: Heiward won't write there."); return 1; }
				if (older) WriteJobFiles();
				Migrated(plan).Off = off;
				if (!off) plan.EveryDays = days;
				WritePlan(plan);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { say("Couldn't write the job's plan: " + e.Message); return 1; }
			int rc = RunScript(older ? "SetUp" : "Arm", say);
			if (rc == 0) say((off ? "Turned off: it stays set up, and choosing how often turns it back on." : "It wins back space " + EveryWords(plan) + ".") + (older ? " The job was updated too." : ""));
			return rc;
		}

		/// <summary><c>hei devdrives --off</c>, as administrator: compact.ps1's Remove puts back anything a run left, removes its tasks and its folder.</summary>
		public static int TurnOff(Action<string> say) {
			if (!Elevated()) { say("Turning it off needs administrator rights: Heiward's page asks Windows for them."); return 2; }
			if (!File.Exists(Path.Combine(Folder, "compact.ps1"))) {
				// No script to do it: the tasks and the services alone, if any were left, and their names off Windows' list.
				foreach (string task in new[] { RestartTask, ReadyTask }) Tool("schtasks.exe", "/Delete", "/TN", task, "/F");
				foreach (string service in JobServices()) {
					Tool("sc.exe", "stop", service);
					Tool("sc.exe", "delete", service);
				}
				Unlist();
				say("It was off.");
				return 0;
			}
			int rc = RunScript("Remove", say);
			if (rc == 0) say("Turned off.");
			return rc;
		}

		static int RunScript(string mode, Action<string> say) {
			try {
				var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")) { UseShellExecute = false, CreateNoWindow = true };
				foreach (string a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(Folder, "compact.ps1"), "-Mode", mode }) psi.ArgumentList.Add(a);
				using Process p = Process.Start(psi)!;
				if (!p.WaitForExit(TimeSpan.FromMinutes(10))) { p.Kill(); say("The job's setup took over 10 minutes: stopped."); return 1; }
				if (p.ExitCode != 0) say("The job's setup failed: see " + Path.Combine(Folder, "log.txt"));
				return p.ExitCode;
			}
			catch (Exception e) when (e is Win32Exception or InvalidOperationException) { say("Couldn't run the job's setup: " + e.Message); return 1; }
		}

		static void Tool(string exe, params string[] args) {
			try {
				var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
				foreach (string a in args) psi.ArgumentList.Add(a);
				using Process p = Process.Start(psi)!;
				p.WaitForExit(30_000);
			}
			catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
		}

		/// <summary>Whether <paramref name="name"/> is one of the job's services (compact.ps1's Is-JobService).</summary>
		internal static bool IsJobService(string name) => Regex.IsMatch(name, "^" + ServiceName + @"\d*$", RegexOptions.IgnoreCase);

		/// <summary>The job's services on this PC, by name.</summary>
		static string[] JobServices() {
			try {
				using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
				return key == null ? [] : [.. key.GetSubKeyNames().Where(IsJobService)];
			}
			catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return []; }
		}

		/// <summary>The job's names taken off Windows' PreshutdownOrder (compact.ps1's Sync-Order with none), every other left as it is.</summary>
		internal static string[]? Unlisted(string[]? order) {
			if (order == null) return null;
			string[] kept = [.. order.Where(n => !IsJobService(n))];
			return kept.Length == order.Length ? null : kept;
		}

		static void Unlist() {
			try {
				using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control", writable: true);
				if (key == null || Unlisted(key.GetValue("PreshutdownOrder") as string[]) is not string[] kept) return;
				if (kept.Length > 0) key.SetValue("PreshutdownOrder", kept, Microsoft.Win32.RegistryValueKind.MultiString);
				else key.DeleteValue("PreshutdownOrder", throwOnMissingValue: false);
			}
			catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
		}

		/// <summary>One of the job's files, as hei.exe carries it (HEI.Agent.csproj embeds DevDrives\VhdNative.cs, service.cs and compact.ps1).</summary>
		internal static byte[] Resource(string name) {
			using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("DevDrives/" + name)
				?? throw new InvalidOperationException($"This build of Heiward has no {name}.");
			using var bytes = new MemoryStream();
			s.CopyTo(bytes);
			return bytes.ToArray();
		}

		/// <summary>The page's request is done: its result for the page (an error kept a day, or cleared).</summary>
		public static void Noted(string? error) {
			DevDrivesNotes notes = DevDrivesNotes.Load();
			notes.Error = error;
			notes.ErrorUtc = error == null ? null : DateTime.UtcNow;
			notes.Save();
		}
	}
}
