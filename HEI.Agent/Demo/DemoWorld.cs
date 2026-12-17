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

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using HEI.Core.Utils;
using DevDrivesJob = HEI.Agent.DevDrives;

namespace HEI.Agent {
	/// <summary>
	/// The demo's made-up PC (<see cref="DemoMode"/>): a family PC, STUDY-PC, whose owner (alex) keeps photos and videos on
	/// three drives (Windows, Media and a USB Backup drive scanned only when asked) and writes code on two Dev Drives. Nothing
	/// in it comes from this PC. What a scan, the developer check and the Dev Drives job would have written is made with
	/// Heiward's own types and saved with their own Save methods (<see cref="Seed"/>), so the page reads it as it reads a
	/// customer's; what the review page reads from the system (the drives, the Recycle Bin, Task Scheduler, the graphics cards,
	/// the Dev Drives' disks, the folders on disk and their sizes, the thumbnails, the pull requests) it answers from here.
	/// Everything is made from fixed seeds: the same PC every time, with its times relative to when the demo started.
	/// </summary>
	sealed class DemoWorld {
		/// <summary>The Heiward the made-up PC runs: the Store's copy.</summary>
		public const string Version = "1.12.7";

		/// <summary>The made-up PC's logical processors, as Manor's demo has them.</summary>
		public const int Processors = 12;

		const string User = "alex";
		const string Profile = @"C:\Users\" + User;
		const string Pictures = Profile + @"\Pictures", Videos = Profile + @"\Videos", Downloads = Profile + @"\Downloads";
		const string CodeFolder = @"C:\Code", PackagesFolder = @"C:\Packages";
		const string CodeVhdx = @"D:\DevDrives\code.vhdx", PackagesVhdx = @"D:\DevDrives\packages.vhdx";
		const long GiB = 1L << 30, MiB = 1L << 20;

		sealed record MadeDrive(string Root, string Label, string Type, long TotalBytes, long FreeBytes);

		/// <summary>The made-up PC's drives, as Manor's demo has them too.</summary>
		static readonly MadeDrive[] MadeDrives = {
			new(@"C:\", "Windows", "fixed", 953 * GiB, 412 * GiB),
			new(@"D:\", "Media", "fixed", 2_000_398_934_016, 240_000_000_000),
			new(@"E:\", "Backup", "removable", 1_000_204_886_016, 60_000_000_000),
		};

		public string NpuDisplayName => "Intel AI Boost NPU";

		/// <summary>Settings' "settings file" line (developer mode shows it): where the Store's copy keeps it on the made-up PC.</summary>
		public string ConfigPath => Profile + @"\AppData\Local\Heiward\settings.json";

		public long RecycleBinBytes => 3_200_000_000;

		/// <summary>Settings' About: the Store's copy, which the Store keeps up to date.</summary>
		public object About => new { build = Version, store = true, dev = false, update = new { @switch = false, on = true, by = "store", last = (object?)null } };

		public IReadOnlyList<GpuAdapter> Gpus { get; } = new GpuAdapter[] {
			new(0, "Intel(R) Arc(TM) Graphics", "Intel(R) Arc(TM) Graphics", 128UL * 1024 * 1024, 0x8086),
			new(1, "NVIDIA GeForce RTX 4070 Laptop GPU", "NVIDIA GeForce RTX 4070 Laptop GPU", 8UL * 1024 * 1024 * 1024, 0x10DE),
		};

		readonly DateTime created;
		readonly DateTime scanEnded;
		readonly List<(string Path, long Size)> files = new();
		readonly List<ReportGroup> groups = new();
		readonly Dictionary<string, Folder> folders = new(StringComparer.OrdinalIgnoreCase);
		readonly Random rnd = new(20261218);
		/// <summary>The folder of real pictures (<see cref="DemoMode.PicturesSwitch"/>), or null: every thumbnail drawn.</summary>
		readonly string? picturesFolder;
		/// <summary>Each set's file's picture in that folder: its name there, without ".jpg".</summary>
		readonly Dictionary<string, string> pictures = new(StringComparer.OrdinalIgnoreCase);
		readonly ConcurrentDictionary<string, byte[]?> real = new(StringComparer.OrdinalIgnoreCase);
		int photos, homeVideos;

		DemoWorld(DateTime nowUtc, string? picturesFolder) {
			created = nowUtc;
			scanEnded = nowUtc.AddMinutes(-38);
			this.picturesFolder = picturesFolder;
		}

		public static DemoWorld Create(DateTime nowUtc, string? picturesFolder = null) {
			var world = new DemoWorld(nowUtc, picturesFolder);
			world.MakeDuplicates();
			world.MakeLibrary();
			world.MakeFolders();
			return world;
		}

		// ---------------------------------------------------------------- what the hooks ask for

		public List<string> Roots() => MadeDrives.Select(d => d.Root).ToList();

		/// <summary>The drive cards, as <see cref="ExplorerView.Drives"/> makes them from the made-up drives.</summary>
		public List<DriveCard> Drives(AgentConfig cfg, ScanIndex? index, List<ReportGroup> pending) {
			var roots = Roots();
			var lastRead = DriveScans.Load();
			var cards = new List<DriveCard>();
			foreach (MadeDrive d in MadeDrives) {
				bool scanned = roots.Contains(d.Root, StringComparer.OrdinalIgnoreCase);
				DriveScan? scan = null;
				index?.Drives.TryGetValue(d.Root, out scan);
				bool onRequest = scanned && cfg.IsOnRequest(d.Root);
				var (scans, why) = ExplorerView.ScanMode(cfg, onRequest, devBuild: false);
				cards.Add(new DriveCard(d.Root, $"{d.Label} ({d.Root.TrimEnd('\\')})", d.Type, d.TotalBytes, d.FreeBytes, scanned, scanned ? scan : null,
					ExplorerView.Stats(d.Root, pending), onRequest, d.Label, scans, why, scanned ? ExplorerView.LastRead(d.Root, index, lastRead) : null));
			}
			return cards;
		}

		/// <summary>Task Scheduler's next run, as it words it: the hourly scan, the next one 22 minutes after the demo started.</summary>
		public string NextRun(DateTime nowUtc) {
			DateTime next = scanEnded.AddMinutes(60);
			while (next <= nowUtc) next = next.AddMinutes(60);
			return next.ToLocalTime().ToString(CultureInfo.CurrentCulture);
		}

		/// <summary>The Dev Drives job and its disks, as <see cref="DevDrivesJob.Now"/> looks at them: on, armed for the next shutdown.</summary>
		public DevDrivesJob.Look DevDrives(DateTime nowUtc) {
			DateTime armed = created.AddHours(-2);
			long codeWin = (long)(14.2 * GiB), packagesWin = (long)(0.6 * GiB);
			var disks = new List<VirtualDisk> {
				Disk(CodeVhdx, "Code", 61 * GiB, 200 * GiB, (long)(38.4 * GiB)) with { WinBytes = codeWin },
				Disk(PackagesVhdx, "Packages", 18 * GiB, 100 * GiB, (long)(13.8 * GiB)) with { WinBytes = packagesWin },
			};
			var plan = new DevDrivesPlan { Disks = [CodeVhdx, PackagesVhdx], SetUpUtc = created.AddDays(-41) };
			DateTime lastEnd = created.AddDays(-4).AddHours(-3);
			var state = new DevDrivesState {
				ArmedUtc = armed, ArmedBytes = codeWin, ArmedFiles = [CodeVhdx], LastRunUtc = lastEnd.AddSeconds(-184),
				FastStartupWas = 1, FastStartupPausedUtc = armed,
				Runs = [Run(lastEnd, 184, (long)(9.6 * GiB), 172, 70 * GiB), Run(created.AddDays(-17).AddHours(-5), 131, (long)(6.1 * GiB), 118, 64 * GiB)],
				Blocks = [Blocks(disks[0], codeWin, armed), Blocks(disks[1], packagesWin, armed)],
			};
			return new DevDrivesJob.Look(disks, plan, state, false, new DevDrivesNotes(), nowUtc, DevDrivesJob.JobVersion, DevDrivesJob.JobVersion, false);
		}

		static VirtualDisk Disk(string file, string label, long fileBytes, long maxBytes, long usedBytes) {
			MadeDrive host = MadeDrives[1];
			long grow = maxBytes - fileBytes;
			return new VirtualDisk(file, [], label, true, fileBytes, maxBytes, usedBytes, fileBytes - usedBytes, grow, host.Root, host.TotalBytes, host.FreeBytes,
				Math.Max(0, grow - host.FreeBytes));
		}

		static DevDrivesBlocks Blocks(VirtualDisk d, long free, DateTime at) => new() {
			File = d.File, FileBytes = d.FileBytes, UsedBytes = d.UsedBytes, DataBytes = d.FileBytes - free, FreeBytes = free, BlockBytes = 32 * MiB, MeasuredUtc = at,
		};

		static DevDrivesRun Run(DateTime ended, double seconds, long won, double diskSeconds, long before) => new() {
			StartedUtc = ended.AddSeconds(-seconds), EndedUtc = ended, Seconds = seconds, At = "shutdown", Outcome = "done", WonBytes = won,
			Disks = [new DevDrivesDiskRun { File = CodeVhdx, Label = "Code", BeforeBytes = before, AfterBytes = before - won, WonBytes = won, Seconds = diskSeconds, Outcome = "done" }],
		};

		// ---------------------------------------------------------------- the photos and videos

		/// <summary>
		/// The copies and look-alikes the last scan found, as ReportBuilder writes them: the kept file first, each copy's relation
		/// to it, the plain copies checked. Sized so that, with the developer files and the Recycle Bin, about 11.5 GB can go.
		/// </summary>
		void MakeDuplicates() {
			var fromCamera = new[] { 2024, 2025 };
			// Phone backups of the Camera Roll: the same files again, byte for byte.
			foreach (int year in fromCamera)
				for (int n = 0; n < (year == 2024 ? 18 : 12); n++) {
					DateTime t = Moment(year);
					long size = Size(4.4 * MiB);
					var (w, h) = rnd.Next(10) < 3 ? (3024, 4032) : (4032, 3024);
					string name = $"IMG_{t:yyyyMMdd_HHmmss}.jpg";
					AddGroup("image", null, Shown(Photo(),
						Item($@"{Pictures}\Camera Roll\{year}\{name}", size, w, h, t, "keep"),
						Item($@"{Pictures}\Phone backup\{year}\{name}", size, w, h, t.AddDays(rnd.Next(2, 40)), "identical")));
				}
			foreach (var (at, bytes, w, h, sec) in new[] {
				(new DateTime(2024, 8, 12, 14, 2, 33), 1_350_000_000L, 3840, 2160, 252.0), (new DateTime(2024, 11, 3, 10, 15, 44), 820_000_000L, 1920, 1080, 400.0),
				(new DateTime(2025, 4, 19, 16, 30, 12), 640_000_000L, 1920, 1080, 311.0),
			}) {
				string name = $"VID_{at:yyyyMMdd_HHmmss}.mp4";
				AddGroup("video", null, Shown(HomeVideo(),
					Video($@"{Videos}\Phone\{name}", bytes, w, h, sec, at, "keep"),
					Video($@"{Pictures}\Phone backup\{at.Year}\{name}", bytes, w, h, sec, at.AddDays(9), "identical")));
			}
			// The old laptop's backup, of what's on the Media drive now: a family video, and (below) a film at 720p.
			DateTime beach = new(2019, 7, 14, 15, 32, 0);
			AddGroup("video", null, Shown(HomeVideo(),
				Video(@"D:\Videos\Family\2019-07-14 Beach day.mp4", 1_080_000_000, 1920, 1080, 524, beach, "keep"),
				Video(@"E:\Backup\Old laptop\Videos\2019-07-14 Beach day.mp4", 1_080_000_000, 1920, 1080, 524, beach.AddMonths(5), "identical")));
			for (int n = 0; n < 9; n++) {
				DateTime t = Moment(2019);
				long size = Size(3.1 * MiB);
				string name = $"DSC{4100 + n * 7:00000}.JPG";
				AddGroup("image", null, Shown(Photo(),
					Item($@"D:\Photos\2019\{name}", size, 4000, 3000, t, "keep"),
					Item($@"E:\Backup\Old laptop\Pictures\2019\{name}", size, 4000, 3000, t.AddMonths(6), "identical")));
			}
			// Downloads: photos sent back.
			for (int n = 0; n < 6; n++) {
				DateTime t = Moment(2025);
				long size = Size(3.6 * MiB);
				string name = $"IMG_{t:yyyyMMdd_HHmmss}";
				AddGroup("image", null, Shown(Photo(),
					Item($@"{Pictures}\Camera Roll\2025\{name}.jpg", size, 4032, 3024, t, "keep"),
					Item($@"{Downloads}\{name} (1).jpg", size, 4032, 3024, t.AddDays(3), "identical")));
			}
			// A film in 4K, and the 720p copy the old laptop had: Big Buck Bunny (the Blender Foundation's open film, 9 min 56 s),
			// its frames when the demo has real pictures.
			DateTime film = new(2019, 5, 18, 9, 41, 0);
			AddGroup("video", "highest resolution (3840 × 2160)", Shown("movie",
				Video(@"D:\Videos\Movies\Big Buck Bunny (2008).mp4", 1_900_000_000, 3840, 2160, 596, film, "keep"),
				Video(@"E:\Backup\Old laptop\Videos\Big Buck Bunny (2008) 720p.mp4", 310_000_000, 1280, 720, 596, film.AddMonths(2), "smaller", similarity: 99.4f)));
			// Saved again by an app, smaller at the same size.
			for (int n = 0; n < 4; n++) {
				DateTime t = Moment(2024);
				string name = $"IMG_{t:yyyyMMdd_HHmmss}.jpg";
				AddGroup("image", "the original: same resolution, and the oldest file", Shown(Photo(),
					Item($@"{Pictures}\Camera Roll\2024\{name}", Size(4.6 * MiB), 4032, 3024, t, "keep"),
					Item($@"{Pictures}\Saved Pictures\{name}", Size(1.1 * MiB), 4032, 3024, t.AddDays(20), "compressed", similarity: 99.8f)));
			}
			// Look-alikes: other shots of one moment, and an edit; nothing checked, the person picks.
			int dsc = 23400; // above the library's own DSC numbers in that folder
			for (int n = 0; n < 6; n++) {
				DateTime t = new DateTime(2024, 4, 2, 9, 0, 0).AddDays(n).AddMinutes(rnd.Next(600));
				var shots = Enumerable.Range(0, 3).Select(k => Item($@"D:\Photos\2024\Germany\DSC{dsc + n * 37 + k * 2:00000}.JPG", Size(6.1 * MiB), 6000, 4000,
					t.AddSeconds(k * 14), k == 0 ? "keep" : "variant", similarity: k == 0 ? 100 : 95.1f + (float)rnd.NextDouble() * 1.7f, ai: k > 0)).ToArray();
				AddGroup("image", null, Shown(shots.Select((_, k) => $"trip-{n + 1}-{k + 1}").ToArray(), shots));
			}
			foreach (int number in new[] { 4512, 4588 }) {
				DateTime t = new DateTime(2019, 9, 21, 13, 0, 0).AddMinutes(number - 4500);
				string edit = number == 4512 ? "edit-1" : "edit-2";
				AddGroup("image", null, Shown([edit + "-1", edit + "-2"],
					Item($@"D:\Photos\2019\Valencia\DSC{number:00000}.JPG", Size(7.8 * MiB), 6000, 4000, t, "keep"),
					Item($@"D:\Photos\2019\Valencia\DSC{number:00000}-edited.jpg", Size(5.2 * MiB), 6000, 4000, t.AddDays(30), "edited", similarity: 98.2f, ai: true)));
			}
			DateTime garden = new(2025, 6, 8, 18, 12, 40);
			AddGroup("image", null, Shown(["moment-1", "moment-2"],
				Item($@"{Pictures}\Camera Roll\2025\IMG_{garden:yyyyMMdd_HHmmss}.jpg", Size(4.3 * MiB), 4032, 3024, garden, "keep"),
				Item($@"{Pictures}\Camera Roll\2025\IMG_{garden.AddSeconds(51):yyyyMMdd_HHmmss}.jpg", Size(4.2 * MiB), 4032, 3024, garden.AddSeconds(51), "variant", similarity: 95.6f, ai: true)));
		}

		/// <summary>The next plain copy's photo among the real pictures: photo-1, photo-2…, taken in turn (<see cref="Real"/>).</summary>
		string Photo() => $"photo-{++photos}";

		/// <summary>The next home video's frame among the real pictures: home-1, home-2….</summary>
		string HomeVideo() => $"home-{++homeVideos}";

		/// <summary>The set's files, every one shown by the same real picture: a copy is the same picture.</summary>
		ReportItem[] Shown(string picture, params ReportItem[] items) => Shown(items.Select(_ => picture).ToArray(), items);

		/// <summary>The set's files, each shown by its own real picture: <paramref name="names"/>[i] for items[i].</summary>
		ReportItem[] Shown(string[] names, params ReportItem[] items) {
			for (int i = 0; i < items.Length; i++) pictures[items[i].Path] = names[i];
			return items;
		}

		DateTime Moment(int year) =>
			new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(rnd.Next(year == created.Year ? Math.Max(1, created.DayOfYear - 20) : 360))
				.AddHours(8 + rnd.Next(12)).AddMinutes(rnd.Next(60)).AddSeconds(rnd.Next(60));

		long Size(double average) => (long)(average * (0.6 + rnd.NextDouble() * 0.8));

		static ReportItem Item(string path, long size, int w, int h, DateTime modified, string relation, float similarity = 100, bool ai = false) =>
			new(path, Path.GetFileName(path), Path.GetDirectoryName(path)!, size, w, h, "jpeg", 0, 0, 0, DateTime.SpecifyKind(modified, DateTimeKind.Utc),
				similarity, ai, relation, relation == "keep", ReportBuilder.IsPlainCopy(relation));

		static ReportItem Video(string path, long size, int w, int h, double seconds, DateTime modified, string relation, float similarity = 100) =>
			new(path, Path.GetFileName(path), Path.GetDirectoryName(path)!, size, w, h, "h264", seconds, Math.Round(size * 8m / 1000m / (decimal)seconds),
				h >= 2160 ? 30 : 29.97f, DateTime.SpecifyKind(modified, DateTimeKind.Utc), similarity, false, relation, relation == "keep", ReportBuilder.IsPlainCopy(relation));

		/// <summary>A set as ReportBuilder makes one: its kind and keep reason from its files' relations.</summary>
		void AddGroup(string media, string? copiesReason, params ReportItem[] items) {
			var list = items.Take(1).Concat(items.Skip(1).OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase)).ToList();
			string kind = list.All(i => i.Relation is "keep" or "identical") ? "identical" : list.Any(i => i.Suggested) ? "copies" : "similar";
			string reason = kind switch {
				"identical" => ReportBuilder.IdenticalReason,
				"similar" => ReportBuilder.SimilarReason(wordsDiffer: false, byResolution: false),
				_ => copiesReason ?? throw new ArgumentException("A set of copies needs its keep reason."),
			};
			groups.Add(new ReportGroup(ReportBuilder.GroupKey(list.Select(i => i.Path)), kind, media, list[0].Path, reason,
				list.Where(i => i.Suggested).Sum(i => i.Size), list.Min(i => i.Similarity), list));
			foreach (ReportItem i in list) files.Add((i.Path, i.Size));
		}

		/// <summary>A folder of photos or videos, named as cameras, phones and people name them.</summary>
		sealed record Shelf(string Folder, int Count, double AverageBytes, int FromYear, int ToYear, Func<DateTime, int, string> Name);

		/// <summary>The rest of the library: about 70,000 photos and videos on the three drives, around the sets.</summary>
		void MakeLibrary() {
			static string Img(DateTime t, int _) => $"IMG_{t:yyyyMMdd_HHmmss}.jpg";
			static string Heic(DateTime t, int _) => $"IMG_{t:yyyyMMdd_HHmmss}.heic";
			static string Vid(DateTime t, int _) => $"VID_{t:yyyyMMdd_HHmmss}.mp4";
			static string Mov(DateTime t, int _) => $"IMG_{t:yyyyMMdd_HHmmss}.mov";
			string[] family = { "Birthday", "Garden", "School play", "Picnic", "Snow day", "Park", "Sports day", "Swimming", "Grandparents", "Bonfire night" };
			string[] trips = { "Lisbon", "Lake District", "Kyoto", "Brittany", "Iceland", "Edinburgh", "Cornwall", "Barcelona" };
			var shelves = new List<Shelf> {
				new($@"{Pictures}\Camera Roll\2024", 3400, 4.1 * MiB, 2024, 2024, Img), new($@"{Pictures}\Camera Roll\2024", 120, 210 * MiB, 2024, 2024, Vid),
				new($@"{Pictures}\Camera Roll\2025", 3900, 4.1 * MiB, 2025, 2025, Img), new($@"{Pictures}\Camera Roll\2025", 140, 210 * MiB, 2025, 2025, Vid),
				new($@"{Pictures}\Phone backup\2023", 3300, 3.6 * MiB, 2023, 2023, Img), new($@"{Pictures}\Phone backup\2023", 1500, 2.4 * MiB, 2023, 2023, Heic),
				new($@"{Pictures}\Phone backup\2023", 160, 180 * MiB, 2023, 2023, Mov),
				new($@"{Pictures}\Phone backup\2024", 5200, 3.6 * MiB, 2024, 2024, Img), new($@"{Pictures}\Phone backup\2024", 150, 180 * MiB, 2024, 2024, Vid),
				new($@"{Pictures}\Phone backup\2025", 4700, 3.6 * MiB, 2025, 2025, Img), new($@"{Pictures}\Phone backup\2025", 130, 180 * MiB, 2025, 2025, Vid),
				new($@"{Pictures}\Screenshots", 2100, 0.9 * MiB, 2022, 2025, (t, _) => $"Screenshot {t:yyyy-MM-dd HHmmss}.png"),
				new($@"{Pictures}\Saved Pictures", 860, 1.2 * MiB, 2018, 2025, (_, n) => $"picture-{n + 1:0000}.jpg"),
				new(Downloads, 640, 2.1 * MiB, 2022, 2025, (t, _) => $"IMG-{t:yyyyMMdd}-{t:HHmmss}.jpg"), new(Downloads, 38, 95 * MiB, 2022, 2025, (t, _) => $"video-{t:yyyyMMdd-HHmmss}.mp4"),
				new($@"{Videos}\Phone", 210, 240 * MiB, 2023, 2025, Vid),
				new($@"{Videos}\Captures", 85, 160 * MiB, 2024, 2025, (t, _) => $"Recording {t:yyyy-MM-dd HHmmss}.mp4"),
				new($@"{Profile}\Desktop", 120, 2.4 * MiB, 2025, 2025, Img),
				new(@"D:\Photos\2022\Iceland", 1400, 6.1 * MiB, 2022, 2022, (_, n) => $"DSC{12000 + n:00000}.JPG"),
				new(@"D:\Photos\2024\Germany", 2300, 6.1 * MiB, 2024, 2024, (_, n) => $"DSC{20000 + n:00000}.JPG"),
				new(@"D:\Photos\2019\Valencia", 1150, 7.8 * MiB, 2019, 2019, (_, n) => $"DSC{3000 + n:00000}.JPG"),
				new(@"D:\Videos\Family", 420, 650 * MiB, 2016, 2025, (t, n) => $"{t:yyyy-MM-dd} {family[n % family.Length]}.mp4"),
				new(@"D:\Videos\Holidays", 310, 820 * MiB, 2016, 2025, (t, n) => $"{t:yyyy-MM} {trips[n % trips.Length]} {n / trips.Length + 1:00}.mp4"),
				new(@"D:\Videos\Drone", 180, 1400 * MiB, 2021, 2025, (t, n) => $"Flight {t:yyyy-MM-dd} {n % 9 + 1:00}.mp4"),
				new(@"D:\Videos\Phone", 640, 210 * MiB, 2019, 2023, Vid),
				new(@"E:\Backup\Old laptop\Videos", 380, 480 * MiB, 2012, 2019, (t, n) => $"{t:yyyy-MM-dd} {family[(n + 3) % family.Length]}.mp4"),
				new(@"E:\Backup\Phone 2021", 3100, 3.2 * MiB, 2021, 2021, Img), new(@"E:\Backup\Phone 2021", 260, 230 * MiB, 2021, 2021, Vid),
			};
			foreach (int year in Enumerable.Range(2016, 10))
				shelves.Add(new($@"D:\Photos\{year}", 3000, 5.8 * MiB, year, year, (_, n) => $"DSC{(year % 10) * 10000 + n:00000}.JPG"));
			foreach (int year in Enumerable.Range(2014, 6))
				shelves.Add(new($@"E:\Backup\Old laptop\Pictures\{year}", 1500, 3.1 * MiB, year, year, (_, n) => $"DSC{(year % 10) * 10000 + 5000 + n:00000}.JPG"));

			var taken = new HashSet<string>(files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
			foreach (Shelf s in shelves) {
				DateTime from = new(s.FromYear, 1, 1), to = s.ToYear == created.Year ? created.AddDays(-21) : new DateTime(s.ToYear, 12, 31, 20, 0, 0);
				double span = (to - from).TotalSeconds;
				for (int n = 0; n < s.Count; n++) {
					DateTime t = from.AddSeconds(Math.Floor(span * rnd.NextDouble()));
					string path = Path.Combine(s.Folder, s.Name(t, n));
					bool added = taken.Add(path);
					for (int tries = 0; !added && tries < 50; tries++)
						added = taken.Add(path = Path.Combine(s.Folder, s.Name(t = t.AddDays(1).AddMinutes(7), n)));
					if (added) files.Add((path, Size(s.AverageBytes)));
				}
			}
		}

		// ---------------------------------------------------------------- the folders on disk

		/// <summary>A folder of the made-up PC, with what's in it that isn't a photo or video (programs, documents, backups).</summary>
		sealed class Folder(string path, string name) {
			public string Path { get; } = path;
			public string Name { get; } = name;
			public long OtherBytes { get; set; }
			public long OtherFiles { get; set; }
			/// <summary>A Dev Drive mounted in it, which folder sizes don't walk into, as Windows has it.</summary>
			public bool Link { get; set; }
			public List<Folder> Children { get; } = new();
			public long Bytes, Files;
		}

		/// <summary>
		/// The folders the tree lists: every folder holding photos or videos, and the rest a PC has (Windows, programs, app
		/// data, the Dev Drives mounted in C:\Code and C:\Packages, a game library), each with its size on disk.
		/// </summary>
		void MakeFolders() {
			foreach (MadeDrive d in MadeDrives) folders[d.Root] = new Folder(d.Root, d.Root);
			Folder Ensure(string path) {
				if (folders.TryGetValue(path, out Folder? f)) return f;
				string parent = System.IO.Path.GetDirectoryName(path)!;
				Folder up = Ensure(parent);
				f = new Folder(path, System.IO.Path.GetFileName(path));
				folders[path] = f;
				up.Children.Add(f);
				return f;
			}
			foreach (var (path, _) in files) Ensure(System.IO.Path.GetDirectoryName(path)!);
			foreach (var (path, bytes, count, link) in new (string, long, long, bool)[] {
				(@"C:\$Recycle.Bin", RecycleBinBytes, 412, false), (@"C:\Windows", 34 * GiB, 210_000, false), (@"C:\Program Files", 41 * GiB, 96_000, false),
				(@"C:\Program Files (x86)", 12 * GiB, 38_000, false), (@"C:\ProgramData", 9 * GiB, 41_000, false), (@"C:\PerfLogs", 0, 0, false),
				(@"C:\System Volume Information", 6 * GiB, 30, false), (CodeFolder, 0, 0, true), (PackagesFolder, 0, 0, true),
				(@"C:\Users\Public", 210 * MiB, 120, false), (Profile + @"\AppData", 62 * GiB, 312_000, false), (Profile + @"\.vscode", 640 * MiB, 9_400, false),
				(Profile + @"\Documents", 7 * GiB, 4_100, false), (Profile + @"\Documents\Garden plans", 140 * MiB, 86, false),
				(Profile + @"\Documents\Recipes", 52 * MiB, 210, false), (Profile + @"\Music", 18 * GiB, 3_900, false),
				(Downloads, 11 * GiB, 1_600, false), (Profile + @"\Desktop", 2 * GiB, 140, false),
				(@"D:\$RECYCLE.BIN", 0, 0, false), (@"D:\System Volume Information", 9 * GiB, 40, false), (@"D:\DevDrives", 79 * GiB, 2, false),
				(@"D:\SteamLibrary", 410 * GiB, 168_000, false), (@"D:\Documents", 26 * GiB, 12_000, false),
				(@"E:\System Volume Information", 1 * GiB, 10, false), (@"E:\Backup\Old laptop\Documents", 38 * GiB, 21_000, false),
				(@"E:\WindowsImageBackup", 540 * GiB, 1_100, false),
			}) {
				Folder f = Ensure(path);
				f.OtherBytes = bytes;
				f.OtherFiles = count;
				f.Link = link;
			}
			foreach (Folder f in folders.Values) f.Children.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
			var direct = files.GroupBy(f => System.IO.Path.GetDirectoryName(f.Path)!, StringComparer.OrdinalIgnoreCase)
				.ToDictionary(g => g.Key, g => (Files: (long)g.Count(), Bytes: g.Sum(f => f.Size)), StringComparer.OrdinalIgnoreCase);
			void Total(Folder f) {
				foreach (Folder c in f.Children) Total(c);
				var own = direct.GetValueOrDefault(f.Path);
				f.Bytes = f.OtherBytes + own.Bytes + f.Children.Where(c => !c.Link).Sum(c => c.Bytes);
				f.Files = f.OtherFiles + own.Files + f.Children.Where(c => !c.Link).Sum(c => c.Files);
			}
			// A drive's own files (the page file, hibernation) make up the rest of what it uses.
			foreach (MadeDrive d in MadeDrives) {
				Folder root = folders[d.Root];
				Total(root);
				long rest = d.TotalBytes - d.FreeBytes - root.Bytes;
				// Its folders can't hold more than the drive uses: the page would add up wrong.
				if (rest < 0) throw new InvalidOperationException($"The demo's {d.Root} holds {-rest:N0} bytes more than the drive uses.");
				root.OtherBytes = rest;
				root.OtherFiles = 3;
				Total(root);
			}
		}

		Folder? Find(string? path) {
			if (string.IsNullOrWhiteSpace(path)) return null;
			string p = path.Length == 2 && path[1] == ':' ? path + "\\" : path.Length > 3 ? path.TrimEnd('\\') : path;
			return folders.GetValueOrDefault(p);
		}

		static IEnumerable<string> Ancestry(string path) {
			for (string? p = path; p != null && p.Length > 3; p = Path.GetDirectoryName(p)) yield return p;
		}

		/// <summary>
		/// The scan's own exclusions that hold on any PC (by folder name, at a drive's root, every profile's AppData): the rest
		/// name this PC's folders, which the made-up one hasn't. A Dev Drive mounted in a folder is a link, as Windows has it.
		/// </summary>
		static List<ScanScope.Rule> Rules(AgentConfig cfg) =>
			ScanScope.ExclusionRules(cfg).Where(r => r.Pattern.IndexOfAny(['*', '?']) >= 0 || !r.Pattern.Contains('\\')).ToList();

		string? ExemptOf(Folder f, List<ScanScope.Rule> rules) =>
			f.Link ? "Link to another folder" : rules.FirstOrDefault(r => FileUtils.IsExcludedFolder(r.Pattern, f.Path, f.Name)).Reason;

		/// <summary>The folder tree's listing, as <see cref="ExplorerView.Tree"/> makes it, of the made-up PC's folders.</summary>
		public TreeListing? Tree(string? path, bool all, AgentConfig cfg) {
			if (Find(path) is not { } f) return null;
			var rules = Rules(cfg);
			ScanIndex? index = ScanIndex.Load();
			var decisions = DecisionStore.Load();
			var pending = Estate.PageSets.Groups().Where(g => !decisions.ContainsKey(g.Key)).ToList();
			string? exempt = Ancestry(f.Path).Reverse().Select(a => ExemptOf(folders[a], rules)).FirstOrDefault(r => r != null);
			var (count, bytes) = exempt == null ? index?.Subtree(f.Path) ?? (0, 0) : (0, 0);
			bool topLevel = f.Path.Length == 3;
			var children = new List<TreeNode>();
			int hidden = 0;
			if (exempt == null)
				foreach (Folder c in f.Children) {
					string? reason = ExemptOf(c, rules);
					var (cf, cb) = reason == null ? index?.Subtree(c.Path) ?? (0, 0) : (0, 0);
					DupStats dup = reason == null ? ExplorerView.Stats(c.Path, pending) : new DupStats(0, 0, 0);
					if (reason == null && cf == 0 && dup.Copies + dup.Lookalikes == 0 && !topLevel && !all) {
						hidden++;
						continue;
					}
					bool expandable = reason == null && ((index?.HasFilesBelow(c.Path) ?? false) || c.Children.Count > 0);
					children.Add(new TreeNode(c.Name, c.Path, reason, cf, cb, dup, expandable));
				}
			return new TreeListing(f.Path, exempt, count, bytes, ExplorerView.Stats(f.Path, pending), children, hidden);
		}

		/// <summary>Folder sizes on disk, as /api/sizes gives them (ReviewServer.Sizes): all measured a few minutes ago.</summary>
		public object Sizes(IEnumerable<string?> asked) {
			DateTime at = created.AddMinutes(-6);
			FolderSizeView View(Folder f, string path) =>
				f.Link ? new FolderSizeView(path, null, null, 0, false, true, null) : new FolderSizeView(path, f.Bytes, f.Files, 0, false, false, at);
			var list = new List<FolderSizesView>();
			foreach (string? path in asked.Distinct(StringComparer.OrdinalIgnoreCase).Take(FolderSizes.MaxAsked))
				if (Find(path) is { } f)
					list.Add(new FolderSizesView(path!, View(f, path!), f.Children.Select(c => View(c, c.Path)).ToList(), false));
			return new { folders = list, pending = false };
		}

		// ---------------------------------------------------------------- thumbnails

		/// <summary>
		/// A thumbnail for a set's file, and its type. With a folder of real pictures (<see cref="DemoMode.PicturesSwitch"/>),
		/// the file's own JPEG there: a copy the same picture as the file it copies, a look-alike another shot of the moment,
		/// an edit the edited picture, a video a frame of a real video. Otherwise, or when the folder has none for it, the
		/// landscape picture Heiward's own art draws for a photo (tools/art/make-art.mjs's photo()), a scene of its own for each
		/// set: a plain copy is the kept file's picture; a look-alike moves a little, and an edit is warmer. Nothing from any PC.
		/// </summary>
		public (byte[] Body, string Type)? Thumbnail(string key, int index) {
			ReportGroup? g = Estate.PageSets.Groups().FirstOrDefault(x => x.Key == key);
			if (g == null || index < 0 || index >= g.Items.Count) return null;
			if (Real(g.Items[index]) is { } jpeg) return (jpeg, "image/jpeg");
			return (Encoding.UTF8.GetBytes(Scene(g, g.Items[index], index)), "image/svg+xml");
		}

		/// <summary>
		/// The file's real picture: <c>&lt;name&gt;.jpg</c> in the folder of them, read once. The plain copies' photos are
		/// taken in turn from those there (photo-1.jpg to photo-N.jpg), so a short folder serves them all.
		/// </summary>
		byte[]? Real(ReportItem item) {
			if (picturesFolder == null || !pictures.TryGetValue(item.Path, out string? name)) return null;
			return real.GetOrAdd(name, n => {
				if (n.StartsWith("photo-", StringComparison.Ordinal) && int.TryParse(n.AsSpan(6), out int number)) {
					int count = 0;
					while (File.Exists(Path.Combine(picturesFolder, $"photo-{count + 1}.jpg"))) count++;
					if (count == 0) return null;
					n = $"photo-{(number - 1) % count + 1}";
				}
				string file = Path.Combine(picturesFolder, n + ".jpg");
				return File.Exists(file) ? File.ReadAllBytes(file) : null;
			});
		}

		static readonly (string Top, string Bottom)[] Skies = {
			("#60a5fa", "#dbeafe"), ("#818cf8", "#f9a8d4"), ("#f97316", "#fde68a"), ("#38bdf8", "#ecfeff"), ("#a78bfa", "#fde2e4"), ("#0ea5e9", "#bae6fd"),
		};
		static readonly (string Far, string Near)[] Lands = {
			("#15803d", "#166534"), ("#65a30d", "#3f6212"), ("#0f766e", "#115e59"), ("#a16207", "#713f12"), ("#4d7c0f", "#365314"), ("#64748b", "#475569"),
		};

		static string Scene(ReportGroup g, ReportItem item, int index) {
			var r = new Random(StableHash(g.KeepPath));
			var sky = Skies[r.Next(Skies.Length)];
			var land = Lands[r.Next(Lands.Length)];
			double sunX = 8 + r.NextDouble() * 30, sunY = 5 + r.NextDouble() * 6, sunR = 3.2 + r.NextDouble() * 1.8;
			double h1 = 15 + r.NextDouble() * 5, h2 = 19 + r.NextDouble() * 4, c1 = r.NextDouble() * 6, c2 = r.NextDouble() * 6;
			bool water = r.Next(3) == 0, tree = r.Next(2) == 0, clouds = r.Next(3) != 0;
			double treeX = 6 + r.NextDouble() * 34;
			// The same picture for a plain copy; another shot or an edit of it otherwise.
			bool plain = item.Relation is "keep" || ReportBuilder.IsPlainCopy(item.Relation);
			double shift = plain ? 0 : 1.8 * index;
			var svg = new StringBuilder();
			int width = 320, height = Math.Max(1, (int)Math.Round(320.0 * Math.Max(1, item.Height) / Math.Max(1, item.Width)));
			svg.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 48 30\" width=\"{width}\" height=\"{height}\" preserveAspectRatio=\"xMidYMid slice\">");
			svg.Append(CultureInfo.InvariantCulture, $"<defs><linearGradient id=\"s\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\"><stop offset=\"0\" stop-color=\"{sky.Top}\"/><stop offset=\"1\" stop-color=\"{sky.Bottom}\"/></linearGradient></defs>");
			svg.Append(CultureInfo.InvariantCulture, $"<g transform=\"translate({-shift:0.##} 0) scale({1 + (plain ? 0 : 0.03 * index):0.###})\">");
			svg.Append("<rect x=\"-4\" y=\"-2\" width=\"60\" height=\"34\" fill=\"url(#s)\"/>");
			svg.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{sunX + shift * 0.6:0.##}\" cy=\"{sunY:0.##}\" r=\"{sunR:0.##}\" fill=\"#fef3c7\"/>");
			if (clouds)
				svg.Append(CultureInfo.InvariantCulture, $"<g fill=\"#ffffff\" opacity=\"0.85\"><ellipse cx=\"{(sunX + 17) % 44:0.##}\" cy=\"7\" rx=\"5\" ry=\"1.6\"/><ellipse cx=\"{(sunX + 19) % 44:0.##}\" cy=\"6\" rx=\"3\" ry=\"1.5\"/></g>");
			svg.Append(CultureInfo.InvariantCulture, $"<path d=\"M-4 {h1:0.##}c{8 + c1:0.##}-6 {15 + c2:0.##}-7 {22:0.##}-3s14 2 {30:0.##}-4V32H-4z\" fill=\"{land.Far}\"/>");
			if (water)
				svg.Append("<rect x=\"-4\" y=\"22\" width=\"60\" height=\"10\" fill=\"#3b82f6\" opacity=\"0.85\"/><path d=\"M4 25h10M22 27h12M36 24h8\" stroke=\"#bfdbfe\" stroke-width=\"0.5\"/>");
			else
				svg.Append(CultureInfo.InvariantCulture, $"<path d=\"M-4 {h2 + 4:0.##}c{10 + c2:0.##}-4 {20:0.##}-5 {30:0.##}-2s10 1 {26:0.##}-1V32H-4z\" fill=\"{land.Near}\"/>");
			if (tree)
				svg.Append(CultureInfo.InvariantCulture, $"<rect x=\"{treeX:0.##}\" y=\"{h2:0.##}\" width=\"0.9\" height=\"4\" fill=\"#422006\"/><circle cx=\"{treeX + 0.45:0.##}\" cy=\"{h2 - 1:0.##}\" r=\"2.6\" fill=\"#14532d\"/>");
			svg.Append("</g>");
			if (item.Relation == "edited") svg.Append("<rect width=\"48\" height=\"30\" fill=\"#f59e0b\" opacity=\"0.22\"/>");
			svg.Append("</svg>");
			return svg.ToString();
		}

		/// <summary>FNV-1a of the path in lower case: the same scene for a set on every run.</summary>
		static int StableHash(string s) {
			uint h = 2166136261;
			foreach (char c in s.ToLowerInvariant()) h = (h ^ c) * 16777619;
			return (int)(h & 0x7fffffff);
		}

		// ---------------------------------------------------------------- the developer files

		static string Repo(string name) => $@"{CodeFolder}\{name}";

		/// <summary>The open pull requests on the repositories' made-up host (example.com, which is no one's).</summary>
		public PullsView Pulls(DateTime nowUtc) {
			string web(string repo) => $"https://gitea.example.com/{User}/{repo}/pulls";
			PullRequest pr(string repo, int n, string title, string author, bool yours, bool asks, string head, double daysAgo, string waits) =>
				new($"#{n}", title, $"https://gitea.example.com/{User}/{repo}/pulls/{n}", author, yours, asks, head, "main", created.AddDays(-daysAgo), waits);
			return new PullsView(new Dictionary<string, RepoPulls> {
				[PullRequests.KeyOf(Repo("garden-planner"))] = new("Gitea", web("garden-planner"), 2, [
					pr("garden-planner", 41, "garden-planner 1.4.3: frost dates by postcode", User, true, false, "frost-dates", 0.2, "merge"),
					pr("garden-planner", 43, "garden-planner 1.4.4: a printable planting calendar", User, true, false, "print-calendar", 1.6, "draft"),
				], null),
				[PullRequests.KeyOf(Repo("recipe-box"))] = new("Gitea", web("recipe-box"), 1, [
					pr("recipe-box", 12, "Scale a recipe by the number of servings", "sam", false, true, "servings", 2.4, "review"),
				], null),
			}, nowUtc);
		}

		DevReport MakeDevReport(AgentConfig cfg) {
			DateTime checkedAt = created.AddHours(-3).AddMinutes(-10);
			DateTime ago(double days) => created.AddDays(-days);
			string temp = Profile + @"\AppData\Local\Temp";
			DevItem project(string repo, long bytes, double days, string detail, params string[] outputs) =>
				new(DevScanner.IdOf(DevScanner.Projects, Repo(repo)), DevScanner.Projects, repo, Repo(repo), outputs.Select(o => $@"{Repo(repo)}\{o}").ToList(),
					bytes, ago(days), days > cfg.StaleProjectDays, null, detail);
			DevItem worktree(string name, string repo, string branch, long bytes, double days) {
				string path = $@"{CodeFolder}\worktrees\{name}";
				return new(DevScanner.IdOf(DevScanner.Worktrees, path), DevScanner.Worktrees, name, path, [path], bytes, ago(days), days > cfg.StaleProjectDays, null,
					$"branch {branch} · worktree of {repo}", Repo(repo));
			}
			DevItem cache(string name, string path, long bytes, bool suggested, string detail) =>
				new(DevScanner.IdOf(DevScanner.Caches, name), DevScanner.Caches, name, path, [path], bytes, ago(1), suggested, null, detail);
			var categories = new Dictionary<string, List<DevItem>> {
				[DevScanner.Projects] = [
					project("garden-planner", 1_180_000_000, 0.8, "node_modules, .next", "node_modules", ".next"),
					project("recipe-box", 940_000_000, 52, "bin ×2, obj ×2, node_modules", @"src\RecipeBox\bin", @"src\RecipeBox\obj", @"tests\RecipeBox.Tests\bin", @"tests\RecipeBox.Tests\obj", @"web\node_modules"),
					project("weather-station", 410_000_000, 140, ".venv, build", ".venv", "build"),
				],
				[DevScanner.Orphans] = [
					new(DevScanner.IdOf(DevScanner.Orphans, $@"{Repo("recipe-box")}\src\RecipeBox.Old"), DevScanner.Orphans, @"src\RecipeBox.Old", $@"{Repo("recipe-box")}\src\RecipeBox.Old",
						[$@"{Repo("recipe-box")}\src\RecipeBox.Old\bin", $@"{Repo("recipe-box")}\src\RecipeBox.Old\obj"], 120_000_000, ago(210), false, null,
						"bin, obj · no project file beside them · nothing in git", Repo("recipe-box")),
				],
				[DevScanner.Worktrees] = [
					worktree("garden-planner-print-calendar", "garden-planner", "print-calendar", 1_300_000_000, 1.6),
					worktree("garden-planner-seed-list", "garden-planner", "seed-list", 1_210_000_000, 44),
				],
				[DevScanner.Caches] = [
					cache("NuGet", $@"{PackagesFolder}\nuget", 2_860_000_000, false, ""),
					cache("npm", $@"{PackagesFolder}\npm-cache", 1_920_000_000, false, ""),
					cache("npm, old location", Profile + @"\AppData\Local\npm-cache", 880_000_000, true, $@"npm keeps it in {PackagesFolder}\npm-cache now · nothing uses this one"),
				],
				[DevScanner.Android] = [],
				[DevScanner.Temp] = [
					new(DevScanner.IdOf(DevScanner.Temp, temp), "temp", "Temp folder", temp, [$@"{temp}\vs-build-cache", $@"{temp}\pip-install-x3k2"], 950_000_000, null, true, null,
						$"1,284 item(s) untouched for {DevScanner.ForDays(cfg.TempUntouchedDays)}"),
					new(DevScanner.IdOf(DevScanner.Temp, Profile + @"\AppData\Local\CrashDumps"), "dumps", "Crash dumps", Profile + @"\AppData\Local\CrashDumps",
						[Profile + @"\AppData\Local\CrashDumps\RecipeBox.exe.7712.dmp"], 310_000_000, ago(12), true, null, "3 dump file(s)"),
				],
			};
			string branchesId(string repo) => DevScanner.IdOf("branches", Repo(repo));
			return new DevReport {
				ScannedAtUtc = checkedAt, DurationSec = 41, StaleDays = cfg.StaleProjectDays, Build = AppBuild.Current,
				Categories = categories.Select(c => DevScanner.Category(c.Key, cfg, c.Value)).ToList(),
				Repositories = [
					new(branchesId("garden-planner"), "garden-planner", Repo("garden-planner"), "origin/main", 7, ["postcode-lookup", "fix-sowing-dates", "hardiness-zones"],
						["main", "frost-dates", "print-calendar", "seed-list"], null),
					new(branchesId("recipe-box"), "recipe-box", Repo("recipe-box"), "origin/main", 4, ["shopping-list"], ["main"], null),
					new(branchesId("weather-station"), "weather-station", Repo("weather-station"), "origin/main", 1, [], ["main"], null),
				],
				Sources = [
					new(Repo("garden-planner"), "git", $"https://gitea.example.com/{User}/garden-planner.git"),
					new(Repo("recipe-box"), "git", $"https://gitea.example.com/{User}/recipe-box.git"),
					new(Repo("weather-station"), "git", $"https://gitea.example.com/{User}/weather-station.git"),
				],
			};
		}

		// ---------------------------------------------------------------- the data folder

		/// <summary>
		/// Fills the demo's data folder (HEIWARD_HOME, a temp folder of its own) as Heiward would have: the settings, the last
		/// scan's index and report, the developer check, the History, the AI's last device, and when the drives were read.
		/// </summary>
		/// <returns>The settings, read back as the page reads them.</returns>
		public AgentConfig Seed(int port) {
			var cfg = new AgentConfig { Port = port, DeveloperMode = "on", GameMode = "off", OnRequestDrives = [@"E:\"], OpenPageAtSignIn = true };
			cfg.Save();
			cfg = AgentConfig.Load();

			DateTime started = scanEnded.AddSeconds(-371);
			var listing = new Dictionary<string, TimeSpan> { [@"C:\"] = TimeSpan.FromSeconds(48.2), [@"D:\"] = TimeSpan.FromSeconds(61.7), [@"E:\"] = TimeSpan.FromSeconds(118.4) };
			var analysis = new Dictionary<string, TimeSpan> { [@"C:\"] = TimeSpan.FromSeconds(96.1), [@"D:\"] = TimeSpan.FromSeconds(141.9), [@"E:\"] = TimeSpan.FromSeconds(204.6) };
			ScanIndex.Build(scanEnded, Roots(), files, listing, analysis).Save();
			new Report(Report.CurrentVersion, scanEnded, 371, "NPU", files.Count, Roots(), cfg.ExcludeExtensions, new(), groups, AppBuild.Current).Save();
			AgentPaths.WriteAtomic(AgentPaths.ScanStarted, started.ToString("O", CultureInfo.InvariantCulture));
			LastScan.Record(started, scanEnded, 0, null);
			DriveScans.Record([@"E:\"], created.AddDays(-9).AddHours(-4));
			DriveScans.Record([@"C:\", @"D:\"], started);
			MakeDevReport(cfg).Save();
			AgentPaths.WriteAtomic(Path.Combine(AgentPaths.Home, "ai-status.json"), JsonSerializer.Serialize(
				new AiStatus("NPU", "scan", scanEnded, cfg.AiDevice, "Intel", "Intel(R) AI Boost", NpuDisplayName, true, true, "npu"), AgentConfig.Json));
			DecisionStore.SetMany(cfg, History());
			return cfg;
		}

		/// <summary>What was done before, for the History and "Freed so far": none of it is a set still to review.</summary>
		IEnumerable<(string Key, Decision Decision)> History() {
			string backup = $@"{Pictures}\Phone backup\2023";
			DateTime batchAt = created.AddDays(-3).AddHours(-2);
			for (int n = 0; n < 46; n++) {
				DateTime t = Moment(2023);
				bool video = n < 2;
				string path = $@"{backup}\{(video ? "VID" : "IMG")}_{t:yyyyMMdd_HHmmss}{(video ? ".mp4" : ".jpg")}";
				long bytes = video ? (n == 0 ? 812_000_000 : 628_000_000) : Size(4 * MiB);
				yield return (ReportBuilder.GroupKey([path, path.Replace("Phone backup", "Camera Roll")]),
					new Decision("recycled", batchAt.AddSeconds(n), [path], bytes, Batch: "5c1e0a9b7d24", Folder: backup));
			}
			string iceland = @"D:\Photos\2022\Iceland";
			for (int n = 0; n < 5; n++)
				yield return (ReportBuilder.GroupKey([$@"{iceland}\DSC{12400 + n * 9:00000}.JPG", $@"{iceland}\DSC{12401 + n * 9:00000}.JPG"]),
					new Decision("kept", created.AddDays(-6).AddSeconds(n), [], 0, Batch: "a0f3c62e91b8", Folder: iceland));
			string edit = $@"{Downloads}\Lisbon holiday edit (1).mp4";
			yield return (ReportBuilder.GroupKey([edit, @"D:\Videos\Holidays\Lisbon holiday edit.mp4"]), new Decision("recycled", created.AddDays(-1).AddHours(-5), [edit], 2_700_000_000));
			yield return ("dev:" + DevScanner.IdOf(DevScanner.Temp, Profile + @"\AppData\Local\Temp"),
				new Decision("dev-cleaned", created.AddDays(-8), ["Temp folder (2,041 items untouched for a day)"], 1_900_000_000));
			yield return ("dev:" + DevScanner.IdOf(DevScanner.Projects, Repo("plant-tracker")),
				new Decision("dev-cleaned", created.AddDays(-12), ["plant-tracker"], 920_000_000));
			yield return ($"branches:{DevScanner.IdOf("branches", Repo("garden-planner"))}:{created.AddDays(-10).Ticks}",
				new Decision("branches-pruned", created.AddDays(-10), ["garden-planner", "soil-types", "fix-typo"], 0));
		}
	}
}
