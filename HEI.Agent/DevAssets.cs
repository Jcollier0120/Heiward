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
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HEI.Agent {
	/// <summary>
	/// Something a developer's tools recreate when needed, and what cleaning it takes. <see cref="Blocked"/>
	/// says why it can't be cleaned right now (in use, uncommitted work); <see cref="Suggested"/> items
	/// start checked on the page. <paramref name="Leftover"/>: what a worktree removal that stopped partway left behind, a
	/// folder git no longer knows (disk, not git state: Heiward's even where Reeve keeps the worktrees, <see cref="ManorRoles"/>).
	/// <paramref name="OnRequest"/>: the drive it's on ("E:\"), scanned only when you ask, when this check left it unread: it's as
	/// the check of <paramref name="MeasuredUtc"/> found it (<see cref="DevScanner.KeepResting"/>).
	/// <paramref name="HoldsWork"/>: a worktree <see cref="Blocked"/> for the work in it git would lose (<see cref="DevScanner.WorktreeBlocker"/>),
	/// not for being in use or someone else's. <paramref name="KeptForYou"/>: Reeve's reason for keeping a worktree for you
	/// ("has changes that aren't committed"), and <paramref name="KeptTouchedUtc"/> when it was last touched, as Reeve found it
	/// (<see cref="ManorRoles.View"/>): yours to remove, with that work, never checked for you.
	/// </summary>
	sealed record DevItem(string Id, string Kind, string Name, string Location, List<string> Paths, long Bytes,
		DateTime? LastUsedUtc, bool Suggested, string? Blocked, string Detail, string? Repo = null, bool Leftover = false,
		string? OnRequest = null, DateTime? MeasuredUtc = null, bool HoldsWork = false, string? KeptForYou = null, DateTime? KeptTouchedUtc = null);

	sealed record DevCategory(string Key, string Title, string Explain, List<DevItem> Items);

	/// <summary>The last developer-mode check (dev-report.json).</summary>
	sealed class DevReport {
		public DateTime ScannedAtUtc { get; set; }
		public double DurationSec { get; set; }
		public int StaleDays { get; set; }
		public List<DevCategory> Categories { get; set; } = new();
		/// <summary>Repositories with a remote, and their local branches merged into its default branch.</summary>
		public List<RepoBranches> Repositories { get; set; } = new();
		/// <summary>Every repository found, of any version control, with where it's hosted (<see cref="PullRequests"/> asks there).</summary>
		public List<RepoSource> Sources { get; set; } = new();
		/// <summary>The <see cref="AppBuild"/> that made it: another build's report is set aside, as the duplicates report is.</summary>
		public string? Build { get; set; }

		public static string FilePath => Path.Combine(AgentPaths.Home, "dev-report.json");
		static readonly object gate = new();

		/// <summary>The developer report, when this build made it (see <see cref="Report.Load"/>); otherwise the next check redoes it.</summary>
		public static DevReport? Load() => LoadAny() is { } report && report.Build == AppBuild.Current ? report : null;

		/// <summary>The developer report whichever build made it: what the next check keeps of a drive it leaves unread.</summary>
		public static DevReport? LoadAny() {
			try {
				return File.Exists(FilePath) ? JsonSerializer.Deserialize<DevReport>(File.ReadAllText(FilePath), AgentConfig.Json) : null;
			}
			catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
				return null;
			}
		}

		public void Save() => AgentPaths.WriteAtomic(FilePath, JsonSerializer.Serialize(this, AgentConfig.Json));

		/// <summary>Replaces one repository's branch state in the saved report.</summary>
		public static void UpdateRepository(RepoBranches repo) {
			lock (gate) {
				DevReport? report = Load();
				if (report == null) return;
				int i = report.Repositories.FindIndex(r => r.Id == repo.Id);
				if (i >= 0) report.Repositories[i] = repo;
				report.Save();
			}
		}

		/// <summary>Replaces one item (or drops it, when <paramref name="replacement"/> is null) in the saved report.</summary>
		public static void Update(string id, DevItem? replacement) {
			lock (gate) {
				DevReport? report = Load();
				if (report == null) return;
				foreach (DevCategory c in report.Categories) {
					int i = c.Items.FindIndex(x => x.Id == id);
					if (i < 0) continue;
					if (replacement == null) c.Items.RemoveAt(i);
					else c.Items[i] = replacement;
				}
				report.Save();
			}
		}
	}

	/// <summary>
	/// Developer mode: finds what builds and tools leave behind. Nothing here guesses: a folder counts as
	/// a build output only next to the project file that makes it (bin/obj beside a .csproj, build beside
	/// build.gradle), caches are the tools' own documented folders, and links are never followed.
	/// </summary>
	static class DevScanner {
		public const string Projects = "projects", Orphans = "orphans", Worktrees = "worktrees", Caches = "caches", Android = "android", Temp = "temp";

		static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

		/// <param name="drives">Drives scanned only when asked that this check reads too: Scan this drive now, on the drive's page.</param>
		/// <param name="previous">The last check (<see cref="DevReport.LoadAny"/>): its items on the drives left unread stay listed.</param>
		public static DevReport Run(AgentConfig cfg, CancellationToken ct = default, IReadOnlyCollection<string>? drives = null, DevReport? previous = null) {
			var timer = Stopwatch.StartNew();
			var report = new DevReport { ScannedAtUtc = DateTime.UtcNow, StaleDays = cfg.StaleProjectDays, Build = AppBuild.Current };
			DateTime staleBefore = DateTime.UtcNow.AddDays(-cfg.StaleProjectDays);
			Func<string, bool> resting = Resting(cfg, drives);
			// Not on a drive scanned only when asked: looking for projects would wake it. Nor in a Temp folder: tests leave repositories there.
			List<string> repos = FindRepositories(ScanScope.Roots(cfg).Where(r => !resting(r)).ToList(),
				ScanScope.ExclusionRules(cfg).Concat(ScanScope.TempFolders()).ToList(), ct).Where(r => !resting(r)).ToList();
			var use = new FolderUse(DateTime.UtcNow);

			// Main checkouts and other version control (a git worktree is listed as a worktree), each walked once.
			var walks = repos.Where(r => Directory.Exists(Path.Combine(r, ".git")) || !Path.Exists(Path.Combine(r, ".git")))
				.Select(r => (Repo: r, Walk: WalkBuildOutputs(r, ct))).ToList();

			report.Categories.Add(Category(Projects, cfg,
				walks.Select(w => ProjectItem(w.Repo, w.Walk.Outputs, staleBefore)).Where(i => i != null).Select(i => i!)
					.OrderByDescending(i => i.Bytes).ToList()));

			report.Categories.Add(Category(Orphans, cfg,
				walks.Where(w => w.Walk.Orphans.Count > 0 && Directory.Exists(Path.Combine(w.Repo, ".git")))
					.SelectMany(w => OrphanItems(w.Repo, w.Walk.Orphans, ct)).OrderByDescending(i => i.Bytes).ToList()));

			report.Categories.Add(Category(Worktrees, cfg,
				repos.SelectMany(r => WorktreeItems(r, staleBefore, ct, use, resting))
					.Concat(UnreadRepoWorktrees(repos, ct, use, resting, path => cfg.OnRequestDriveOf(path) ?? AgentConfig.DriveOf(path) ?? Path.GetPathRoot(path) ?? path))
					.OrderByDescending(i => i.Bytes).ToList()));

			report.Categories.Add(Category(Caches, cfg,
				CacheItems(resting).OrderByDescending(i => i.Bytes).ToList()));

			report.Categories.Add(Category(Android, cfg,
				AndroidItems(staleBefore, resting).OrderByDescending(i => i.Bytes).ToList()));

			report.Categories.Add(Category(Temp, cfg,
				TempItems(cfg.TempUntouchedDays, resting, ct: ct).ToList()));

			// Main checkouts only (a git worktree's .git is a file): what each uses, and where it's hosted.
			report.Sources = repos.Where(r => !File.Exists(Path.Combine(r, ".git")))
				.Select(r => VersionControl.Of(r) is { } vcs ? new RepoSource(r, vcs, VersionControl.RemoteOf(r, vcs)) : null)
				.Where(s => s != null).Select(s => s!).ToList();
			// Main checkouts only: a repository's worktrees share its branches.
			report.Repositories = repos.Where(r => Directory.Exists(Path.Combine(r, ".git")))
				.Select(r => BranchPruner.Inspect(r, resting)).Where(r => r != null).Select(r => r!).ToList();
			KeepResting(report, previous, cfg, resting);
			report.Categories.RemoveAll(c => c.Items.Count == 0);
			report.Repositories = report.Repositories
				.OrderByDescending(r => r.Merged.Count).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
			report.DurationSec = Math.Round(timer.Elapsed.TotalSeconds, 1);
			return report;
		}

		/// <summary>
		/// A category of the check, with its title and what it says of itself on the page, as the check makes it: for <see cref="Run"/>,
		/// and for the demo's made-up check (<see cref="DemoWorld"/>), which shows the page as a customer's.
		/// </summary>
		internal static DevCategory Category(string key, AgentConfig cfg, List<DevItem> items) {
			var (title, explain) = key switch {
				Projects => ("Build outputs and dependencies in your projects",
					"node_modules, bin and obj, Gradle build folders, target, Python virtual environments. The next install or build recreates them. " +
					$"Checked in projects untouched for {cfg.StaleProjectDays} days."),
				Orphans => ("Build outputs with no project beside them",
					"bin and obj folders whose project file is gone (a project renamed or moved, usually), with nothing in them that git keeps. " +
					"Nothing proves a build made them, so they're never checked and never cleaned automatically: look at each before you clean it."),
				Worktrees => ("Git worktrees",
					"Extra working folders of a repository; AI coding agents leave many behind. Git removes one only when it has no uncommitted changes, " +
					"and it's offered only when its commits are pushed and nothing works in it (a program, or a Claude Code session in the last day). The branch stays."),
				Caches => ("Package and build caches",
					"Downloads that Gradle, NuGet, npm and other tools keep, where their settings put them (a Dev Drive, say). They're downloaded again when " +
					"a build needs them, so the next build is slower. Never checked for you, but for a folder a tool moved its cache away from: nothing uses it."),
				Android => ("Android emulators",
					"Emulator system images that no emulator uses (checked), and emulators you haven't started in a while. Deleting an emulator deletes the apps and data inside it."),
				Temp => ("Temporary files and crash dumps",
					$"Files in your Temp folder untouched for {ForDays(cfg.TempUntouchedDays)} (never a folder a program still holds, nor the caches tools keep there), " +
					"Claude Code sessions' temp files idle as long (never those of a session that's running, can be resumed or has a file open), " +
					"and crash dumps apps left behind."),
				_ => throw new ArgumentOutOfRangeException(nameof(key), key, "Not a category of the developer check."),
			};
			return new DevCategory(key, title, explain, items);
		}

		/// <summary>
		/// Whether a path is on a drive scanned only when asked (<see cref="AgentConfig.IsOnRequest"/>, through a junction or a
		/// folder a drive is mounted in too) that this check doesn't read: it isn't listed, measured or asked of git.
		/// </summary>
		internal static Func<string, bool> Resting(AgentConfig cfg, IReadOnlyCollection<string>? drives) =>
			path => cfg.IsOnRequest(path) && !AgentConfig.IsOnDrive(path, drives);

		/// <summary>
		/// Brings over what <paramref name="previous"/> found on the drives this check leaves unread (<paramref name="resting"/>):
		/// unchanged, marked with the drive and when it was measured, until a check reads the drive again. Its items, and its
		/// repositories' merged branches and hosts. An item this check found anyway (it wasn't on such a drive after all) is this check's,
		/// and so is a worktree it found by another path; a worktree whose own folder is on a drive it read, and gone, is gone.
		/// </summary>
		internal static void KeepResting(DevReport report, DevReport? previous, AgentConfig cfg, Func<string, bool> resting) {
			if (previous == null) return;
			var found = report.Categories.SelectMany(c => c.Items).Select(i => i.Id).ToHashSet();
			// A worktree is listed by its real path, whichever way git or the walk found it (UnreadRepoWorktrees).
			var worktreesAt = report.Categories.Where(c => c.Key == Worktrees).SelectMany(c => c.Items).Select(i => i.Location)
				.ToHashSet(StringComparer.OrdinalIgnoreCase);
			bool Gone(DevItem i) => i.Kind == Worktrees && (worktreesAt.Contains(i.Location) || !resting(i.Location) && !Directory.Exists(i.Location));
			foreach (DevCategory was in previous.Categories) {
				if (report.Categories.FirstOrDefault(c => c.Key == was.Key) is not { } now) continue; // a category this build no longer has
				var kept = was.Items.Where(i => !found.Contains(i.Id) && !Gone(i))
					.Select(i => RestingDrive(i, cfg, resting) is { } drive ? i with { OnRequest = drive, MeasuredUtc = i.MeasuredUtc ?? previous.ScannedAtUtc } : null)
					.Where(i => i != null).Select(i => i!).ToList();
				if (kept.Count == 0) continue;
				now.Items.AddRange(kept);
				// Temp's items stay in their order (the folder, Claude Code's, the dumps); the others go biggest first.
				if (now.Key != Temp) now.Items.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
			}
			report.Repositories.AddRange(previous.Repositories.Where(r => resting(r.Path) && !report.Repositories.Any(n => n.Id == r.Id)));
			report.Sources.AddRange(previous.Sources.Where(s => resting(s.Path) && !report.Sources.Any(n => string.Equals(n.Path, s.Path, StringComparison.OrdinalIgnoreCase))));
		}

		/// <summary>
		/// The drive scanned only when asked that <paramref name="item"/> is on and this check leaves unread: its folder's, its
		/// repository's (a worktree's git status reads it), or that of any of its paths outside its folder (a cache's other folders);
		/// null when none. Paths inside its folder are on its drive, as no link is followed to them.
		/// </summary>
		internal static string? RestingDrive(DevItem item, AgentConfig cfg, Func<string, bool> resting) {
			string inside = item.Location.TrimEnd('\\') + "\\";
			var places = new[] { item.Location, item.Repo }.Concat(item.Paths.Where(p => !p.StartsWith(inside, StringComparison.OrdinalIgnoreCase)));
			foreach (string? place in places.Distinct(StringComparer.OrdinalIgnoreCase))
				if (place != null && resting(place)) return cfg.OnRequestDriveOf(place) ?? AgentConfig.DriveOf(place);
			return null;
		}

		/// <summary>The drive scanned only when asked that <paramref name="item"/> is on, by <see cref="RestingDrive"/>'s rules, whether or not this check read it.</summary>
		internal static string? OnRequestDrive(DevItem item, AgentConfig cfg) => item.OnRequest ?? RestingDrive(item, cfg, Resting(cfg, null));

		// ------------------------------------------------------------------ projects

		/// <summary>Code repositories below the roots, by the scan's own rules (a repository isn't descended into).</summary>
		internal static List<string> FindRepositories(IEnumerable<string> roots, IReadOnlyList<ScanScope.Rule> rules, CancellationToken ct) {
			var repos = new List<string>();
			var queue = new Queue<string>();
			foreach (string root in roots) {
				if (IsRepository(root)) repos.Add(root.TrimEnd(Path.DirectorySeparatorChar));
				else queue.Enqueue(root);
			}
			while (queue.Count > 0 && !ct.IsCancellationRequested) {
				string dir = queue.Dequeue();
				IEnumerable<DirectoryInfo> subfolders;
				try { subfolders = new DirectoryInfo(dir).EnumerateDirectories("*", ListOptions).ToList(); }
				catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
				foreach (DirectoryInfo d in subfolders) {
					string? reason = ScanScope.ExemptReason(d, rules);
					if (reason == ScanScope.RepositoryReason) repos.Add(d.FullName);
					else if (reason == null) queue.Enqueue(d.FullName);
				}
			}
			// A repository listed in folders is a root of its own, and the drive's walk finds it too: once, whatever path it was found by.
			return repos.DistinctBy(RealPath.Of, StringComparer.OrdinalIgnoreCase).ToList();
		}

		static bool IsRepository(string folder) => ScanScope.RepositoryMarkers.Any(m => Path.Exists(Path.Combine(folder, m)));

		static DevItem? ProjectItem(string repo, List<(string Path, string Label)> outputs, DateTime staleBefore) {
			if (outputs.Count == 0) return null;
			long bytes = outputs.Sum(o => Measure(o.Path).Bytes);
			if (bytes < 1 << 20) return null; // under 1 MB: not worth a row
			DateTime lastUsed = LastUsed(repo, GitDirOf(repo));
			bool stale = lastUsed < staleBefore;
			string detail = string.Join(", ", outputs.GroupBy(o => o.Label).Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key));
			return new DevItem(IdOf(Projects, repo), Projects, Path.GetFileName(repo), repo, outputs.Select(o => o.Path).ToList(), bytes,
				lastUsed == DateTime.MinValue ? null : lastUsed, stale, null, detail);
		}

		/// <summary>Build outputs inside a repository, each recognised by the project file beside it. Nested repositories are their own.</summary>
		internal static List<(string Path, string Label)> FindBuildOutputs(string repo, CancellationToken ct = default) => WalkBuildOutputs(repo, ct).Outputs;

		/// <summary>
		/// One walk of a repository for its build outputs (<see cref="FindBuildOutputs"/>), and the bin and obj folders
		/// that look like a .NET build's but have no project file beside them (<see cref="LooksLikeOrphanBuildOutput"/>):
		/// what's left when a project is renamed or moved. Neither is walked into.
		/// </summary>
		internal static (List<(string Path, string Label)> Outputs, List<string> Orphans) WalkBuildOutputs(string repo, CancellationToken ct = default) {
			var found = new List<(string, string)>();
			var orphans = new List<string>();
			var stack = new Stack<(string Dir, int Depth)>();
			stack.Push((repo, 0));
			while (stack.Count > 0 && !ct.IsCancellationRequested) {
				var (dir, depth) = stack.Pop();
				DirectoryInfo[] subfolders;
				try { subfolders = new DirectoryInfo(dir).GetDirectories("*", ListOptions); }
				catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
				foreach (DirectoryInfo d in subfolders) {
					if ((d.Attributes & FileAttributes.ReparsePoint) != 0) continue;
					if (BuildOutputLabel(d) is { } label) {
						found.Add((d.FullName, label));
						continue;
					}
					if (LooksLikeOrphanBuildOutput(d)) {
						orphans.Add(d.FullName);
						continue;
					}
					if (depth >= 6 || d.Name is ".vs" or ".idea" || ScanScope.RepositoryMarkers.Contains(d.Name, StringComparer.OrdinalIgnoreCase) || IsRepository(d.FullName)) continue;
					// Worktrees, and what removing one left behind, are listed as worktrees.
					if (string.Equals(d.FullName, AgentWorktrees(repo), StringComparison.OrdinalIgnoreCase)) continue;
					stack.Push((d.FullName, depth + 1));
				}
			}
			return (found, orphans);
		}

		/// <summary>
		/// A bin or obj folder with no project file beside it that looks like a .NET build's: a Debug or Release folder in
		/// it, or obj's project.assets.json. A folder that merely has the name (a tool's bin of scripts) has neither.
		/// Whether git keeps anything in it is <see cref="UntrackedOrIgnored"/>'s to say.
		/// </summary>
		internal static bool LooksLikeOrphanBuildOutput(DirectoryInfo folder) {
			if (folder.Name.ToLowerInvariant() is not ("bin" or "obj")) return false;
			if ((folder.Attributes & FileAttributes.ReparsePoint) != 0 || BuildOutputLabel(folder) != null) return false;
			try {
				return Directory.Exists(Path.Combine(folder.FullName, "Debug")) || Directory.Exists(Path.Combine(folder.FullName, "Release"))
					|| File.Exists(Path.Combine(folder.FullName, "project.assets.json"));
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
		}

		/// <summary>Of <paramref name="folders"/> inside <paramref name="repo"/>, those holding nothing git tracks (untracked, or ignored); none when git can't say.</summary>
		internal static List<string> UntrackedOrIgnored(string repo, IReadOnlyList<string> folders) {
			var kept = new List<string>();
			if (Git.Exe == null) return kept;
			foreach (var batch in folders.Chunk(50)) {
				var rel = batch.Select(f => Path.GetRelativePath(repo, f).Replace('\\', '/')).ToArray();
				if (rel.Any(r => r.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(r))) continue; // not inside: no telling
				var (code, tracked) = Git.Run(repo, new[] { "ls-files", "-z", "--" }.Concat(rel.Select(r => ":(literal)" + r)).ToArray());
				if (code != 0) continue;
				var files = tracked.Split('\0', StringSplitOptions.RemoveEmptyEntries);
				for (int i = 0; i < batch.Length; i++)
					if (!files.Any(f => f.StartsWith(rel[i] + "/", StringComparison.OrdinalIgnoreCase) || f.Equals(rel[i], StringComparison.OrdinalIgnoreCase)))
						kept.Add(batch[i]);
			}
			return kept;
		}

		/// <summary>
		/// The bin and obj folders with no project beside them that git keeps nothing of, one item per folder that holds
		/// them (VDF.Agent: bin, obj). Never checked: the user looks first.
		/// </summary>
		internal static IEnumerable<DevItem> OrphanItems(string repo, List<string> candidates, CancellationToken ct = default) {
			foreach (var folder in UntrackedOrIgnored(repo, candidates).GroupBy(p => Path.GetDirectoryName(p)!, StringComparer.OrdinalIgnoreCase)) {
				if (ct.IsCancellationRequested) yield break;
				var paths = folder.Order(StringComparer.OrdinalIgnoreCase).ToList();
				var sizes = paths.Select(Measure).ToList();
				long bytes = sizes.Sum(s => s.Bytes);
				if (bytes < 1 << 20) continue; // under 1 MB: not worth a row
				DateTime newest = sizes.Max(s => s.NewestUtc);
				string rel = Path.GetRelativePath(repo, folder.Key);
				yield return new DevItem(IdOf(Orphans, folder.Key), Orphans, rel == "." ? Path.GetFileName(repo) : rel, folder.Key, paths, bytes,
					newest == DateTime.MinValue ? null : newest, false, null,
					string.Join(", ", paths.Select(p => Path.GetFileName(p)!.ToLowerInvariant())) + " · no project file beside them · nothing in git", repo);
			}
		}

		/// <summary>What a folder is, when a build tool made it: judged by the project file in the folder above.</summary>
		internal static string? BuildOutputLabel(DirectoryInfo folder) {
			string? parent = folder.Parent?.FullName;
			if (parent == null) return null;
			bool Beside(params string[] patterns) {
				try { return patterns.Any(p => Directory.EnumerateFiles(parent, p).Any()); }
				catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
			}
			return folder.Name.ToLowerInvariant() switch {
				"node_modules" => Beside("package.json") ? "node_modules" : null,
				"bin" or "obj" => Beside("*.csproj", "*.fsproj", "*.vbproj") ? "bin/obj" : null,
				"build" or ".cxx" => Beside("build.gradle", "build.gradle.kts") ? "Gradle build" : null,
				".gradle" => Beside("settings.gradle", "settings.gradle.kts", "build.gradle", "build.gradle.kts", "gradlew") ? "Gradle build" : null,
				"target" => Beside("Cargo.toml", "pom.xml") ? "target" : null,
				".venv" or "venv" => File.Exists(Path.Combine(folder.FullName, "pyvenv.cfg")) ? "Python venv" : null,
				".next" => Beside("next.config.js", "next.config.mjs", "next.config.ts") ? ".next" : null,
				_ => null,
			};
		}

		/// <summary>
		/// When the project was last worked on: git's own files (every commit, checkout, add, fetch touches
		/// one) and the entries at the project's top level, build outputs aside.
		/// </summary>
		internal static DateTime LastUsed(string folder, string? gitDir) {
			var times = new List<DateTime>();
			if (gitDir != null)
				foreach (string f in new[] { "index", "HEAD", "FETCH_HEAD", "ORIG_HEAD", Path.Combine("logs", "HEAD") }) {
					string p = Path.Combine(gitDir, f);
					if (File.Exists(p)) times.Add(File.GetLastWriteTimeUtc(p));
				}
			try {
				foreach (FileSystemInfo e in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", ListOptions))
					if (e.Name is not ("node_modules" or "bin" or "obj" or "build" or ".gradle" or "target" or ".venv" or "venv" or ".next"))
						times.Add(e.LastWriteTimeUtc);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
			return times.Count > 0 ? times.Max() : DateTime.MinValue;
		}

		/// <summary>
		/// The repository's git folder: .git itself, or where a worktree's .git file points. Never one on another computer
		/// (<see cref="OnAnotherComputer"/>): reading it would send Windows' sign-in there.
		/// </summary>
		internal static string? GitDirOf(string repo) {
			string dotGit = Path.Combine(repo, ".git");
			if (Directory.Exists(dotGit)) return dotGit;
			try {
				if (File.Exists(dotGit) && File.ReadAllText(dotGit).Trim() is { } text && text.StartsWith("gitdir:", StringComparison.Ordinal)) {
					string target = text["gitdir:".Length..].Trim();
					if (OnAnotherComputer(target)) return null;
					string full = Path.GetFullPath(Path.IsPathRooted(target) ? target : Path.Combine(repo, target));
					return OnAnotherComputer(full) ? null : full;
				}
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
			return null;
		}

		/// <summary>
		/// A path on another computer (\\server\share, //server/share), or a device path (\\?\, \\.\): what a repository's
		/// records may name, and Heiward never goes to, as Windows would send your sign-in to that computer.
		/// </summary>
		internal static bool OnAnotherComputer(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)
			|| path.StartsWith(@"\/", StringComparison.Ordinal) || path.StartsWith(@"/\", StringComparison.Ordinal);

		// ------------------------------------------------------------------ worktrees

		/// <param name="use">What works in a folder now (<see cref="FolderUse"/>): a worktree in use isn't offered, nor what a removal left of one.</param>
		/// <param name="resting">A worktree on a drive this check leaves unread (<see cref="Resting"/>) isn't looked at: the last check's stays.</param>
		internal static IEnumerable<DevItem> WorktreeItems(string repo, DateTime staleBefore, CancellationToken ct, FolderUse? use = null, Func<string, bool>? resting = null) {
			use ??= new FolderUse(DateTime.UtcNow);
			resting ??= _ => false;
			foreach (var (w, path) in RecordedWorktrees(repo)) {
				if (ct.IsCancellationRequested) yield break;
				if (path == null || resting(path) || !Directory.Exists(path)) continue; // a deleted worktree's record takes no space
				long bytes = Measure(path).Bytes;
				DateTime lastUsed = LastUsed(path, w);
				string branch = BranchOf(w) ?? "detached";
				// In use first: it says what to close, where the others say why it stays for good.
				string? blocked = File.Exists(Path.Combine(w, "locked")) ? "Locked in git"
					: Git.Refusal(path) is { } refused ? refused // git isn't run there: nothing says what it holds
					: use.Why(path) is { } busy ? busy
					: ToolHome(path, resting) is { } tool ? $"Kept for the tool that made it ({tool})"
					: AScheduledTaskUses(path, resting) ? "A scheduled task uses it"
					: null;
				string? work = blocked == null ? WorktreeBlocker(path) : null;
				// Shown by the drive it's really on (git may have been given C:\worktrees for E:\worktrees), as Reeve shows it.
				string real = RealPath.Of(path);
				yield return new DevItem(IdOf(Worktrees, path), Worktrees, Path.GetFileName(path), real, new() { real }, bytes,
					lastUsed == DateTime.MinValue ? null : lastUsed, lastUsed < staleBefore && blocked == null && work == null, blocked ?? work,
					$"branch {branch} · worktree of {Path.GetFileName(repo)}", repo, HoldsWork: work != null);
			}
			foreach (string path in LeftoverWorktrees(repo, resting)) {
				if (ct.IsCancellationRequested) yield break;
				DateTime lastUsed = LastUsed(path, null);
				// A removal that stopped at the folder itself: Windows keeps a folder a process works in. It waits for that
				// process, rather than being offered, and failing, every day.
				string? blocked = use.Why(path);
				string real = RealPath.Of(path);
				yield return new DevItem(IdOf(Worktrees, path), Worktrees, Path.GetFileName(path), real, new() { real }, Measure(path).Bytes,
					lastUsed == DateTime.MinValue ? null : lastUsed, blocked == null, blocked,
					$"left over from a removal · worktree of {Path.GetFileName(repo)}", repo, Leftover: true);
			}
		}

		/// <summary>
		/// The worktrees on the drives this check reads whose repository is on a drive it leaves unread (<see cref="Resting"/>):
		/// E:\worktrees\x of a clone on D:\, scanned only when asked. Git would read the repository to say what's in one, so
		/// they're only measured: never checked, what git says checked when the user cleans one (<see cref="DevCleaner.Clean"/>).
		/// Found by the walk (a worktree's .git is a file naming its repository's record of it), not by the repository's records.
		/// Of the repository, only that record's line naming its folder is read, and whether git locked it: a copy of a worktree
		/// (C:\worktrees.old\x, left by a move) names the same record, which names another folder.
		/// </summary>
		/// <param name="repos">The repositories the walk found, worktrees among them.</param>
		/// <param name="driveOf">The drive a repository is on, as the user named it ("D:\").</param>
		internal static IEnumerable<DevItem> UnreadRepoWorktrees(IEnumerable<string> repos, CancellationToken ct, FolderUse use,
			Func<string, bool> resting, Func<string, string> driveOf) {
			foreach (string path in repos) {
				if (ct.IsCancellationRequested) yield break;
				if (!File.Exists(Path.Combine(path, ".git"))) continue; // a main checkout
				// <repo>\.git\worktrees\<id>; a submodule's .git names <repo>\.git\modules\<name> instead.
				if (GitDirOf(path) is not { } record || Path.GetDirectoryName(record) is not { } records || !Path.GetFileName(records).Equals("worktrees", StringComparison.OrdinalIgnoreCase)
					|| Path.GetDirectoryName(records) is not { } dotGit || !Path.GetFileName(dotGit).Equals(".git", StringComparison.OrdinalIgnoreCase)
					|| Path.GetDirectoryName(dotGit) is not { } repo || !resting(repo)) continue;
				if (WorktreePath(record) is not { } recorded || !RealPath.Same(recorded, path)) continue; // not the worktree git knows
				repo = RealPath.Of(repo); // one repository, however each worktree names it (C:\Projects\x is D:\x): listed once
				DateTime lastUsed = LastUsed(path, null);
				string? blocked = File.Exists(Path.Combine(record, "locked")) ? "Locked in git"
					: use.Why(path) is { } busy ? busy
					: ToolHome(path, resting) is { } tool ? $"Kept for the tool that made it ({tool})"
					: AScheduledTaskUses(path, resting) ? "A scheduled task uses it"
					: null;
				string real = RealPath.Of(path);
				yield return new DevItem(IdOf(Worktrees, path), Worktrees, Path.GetFileName(path), real, new() { real }, Measure(path).Bytes,
					lastUsed == DateTime.MinValue ? null : lastUsed, false, blocked,
					$"worktree of {Path.GetFileName(repo)} · its repository is on {driveOf(repo).TrimEnd('\\')} (scanned when you ask)", repo);
			}
		}

		/// <summary>Where Claude Code keeps a repository's worktrees.</summary>
		static string AgentWorktrees(string repo) => Path.Combine(repo, ".claude", "worktrees");

		/// <summary>
		/// What a worktree removal that stopped partway left behind: git lets go of the worktree, then deletes its
		/// folder, .git and all, until a file stops it (one in use, or a path too long without core.longpaths). Folders
		/// in the repository's .claude\worktrees with no .git that git doesn't list: nothing in them can be committed any more.
		/// </summary>
		/// <param name="resting">Drives left unread (<see cref="Resting"/>): .claude\worktrees on one isn't looked in, and with a worktree on
		/// one, git isn't asked to list them (it looks at each worktree's folder): the repository's own records say the same.</param>
		static List<string> LeftoverWorktrees(string repo, Func<string, bool>? resting = null) {
			string home = AgentWorktrees(repo);
			if (resting?.Invoke(home) == true) return [];
			List<string> candidates;
			try {
				candidates = Directory.Exists(home)
					? Directory.EnumerateDirectories(home).Where(p => !Path.Exists(Path.Combine(p, ".git"))).ToList()
					: [];
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
			if (candidates.Count == 0) return candidates;
			// By name: git may write the same folder another way (a short name, through a link).
			var recorded = RecordedWorktrees(repo);
			var listed = resting != null && recorded.Any(r => r.Path != null && resting(r.Path))
				? recorded.Where(r => r.Path != null).Select(r => r.Path!).ToHashSet(StringComparer.OrdinalIgnoreCase)
				: WorktreeFolders(repo);
			return listed == null ? [] : candidates.Where(p => !listed.Any(w => string.Equals(Path.GetFileName(w), Path.GetFileName(p), StringComparison.OrdinalIgnoreCase))).ToList();
		}

		/// <summary>The repository's worktrees as its own records keep them (.git\worktrees\&lt;id&gt;), each with its folder (null when the record can't be read).</summary>
		internal static List<(string Record, string? Path)> RecordedWorktrees(string repo) {
			string meta = Path.Combine(repo, ".git", "worktrees");
			try { return Directory.Exists(meta) ? Directory.EnumerateDirectories(meta).Select(w => (w, WorktreePath(w))).ToList() : []; }
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
		}

		internal static bool IsLeftoverWorktree(string repo, string path) {
			string real = RealPath.Of(path);
			return LeftoverWorktrees(repo).Any(p => string.Equals(RealPath.Of(p), real, StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>The folders git lists as the repository's worktrees; null when git can't say.</summary>
		internal static HashSet<string>? WorktreeFolders(string repo) {
			var (code, text) = Git.Run(repo, "worktree", "list", "--porcelain");
			if (code != 0) return null;
			var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (string line in text.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("worktree ", StringComparison.Ordinal))) {
				try { folders.Add(Path.GetFullPath(line["worktree ".Length..]).TrimEnd('\\')); }
				catch (ArgumentException) { return null; } // a path that can't be read: no telling what isn't listed
			}
			return folders;
		}

		/// <summary>
		/// The tool whose home holds <paramref name="path"/>: a dot-folder of the user profile
		/// (~\.&lt;tool&gt;\checkouts\...) or app data. A tool keeps a worktree there for its own use (its
		/// scheduled jobs may read it), so removing it would break the tool. Worktrees under a project's own folder
		/// (repo\.claude\worktrees) are the user's. Git names a worktree by its real path: one in ~\.steward\work, a
		/// junction to E:\steward-work, is E:\steward-work\x, and still the Steward's.
		/// </summary>
		/// <param name="resting">Drives left unread (<see cref="Resting"/>): a tool's home on one isn't followed to, and can't hold <paramref name="path"/>, which isn't on one.</param>
		internal static string? ToolHome(string path, Func<string, bool>? resting = null) {
			if (ToolHomeAsWritten(path) is { } tool) return tool;
			string real = RealPath.Of(path);
			return ToolHomes(resting).FirstOrDefault(h => ListingPlan.IsUnder(real, h.Folder)).Tool;
		}

		static string? ToolHomeAsWritten(string path) {
			foreach (string home in AppDataHomes)
				if (!string.IsNullOrEmpty(home) && path.StartsWith(home.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
					return "app data";
			string profile = Home.TrimEnd('\\') + "\\";
			if (!path.StartsWith(profile, StringComparison.OrdinalIgnoreCase)) return null;
			string first = path[profile.Length..].Split('\\')[0];
			return first.StartsWith('.') ? first : null;
		}

		static string[] AppDataHomes => new[] { Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) };

		static (DateTime ReadUtc, Func<string, bool>? Resting, List<(string Tool, string Folder)> Homes)? toolHomes;

		/// <summary>
		/// The tools' homes by their real paths: app data, each dot-folder of the profile, and the folders a link directly
		/// inside one leads to (~\.steward\work, a junction). Read again after a minute: tools come and go. A link onto a drive
		/// left unread (<paramref name="resting"/>) isn't followed: finding where it leads would read that drive.
		/// </summary>
		static List<(string Tool, string Folder)> ToolHomes(Func<string, bool>? resting) {
			if (toolHomes is { } known && ReferenceEquals(known.Resting, resting) && DateTime.UtcNow - known.ReadUtc < TimeSpan.FromMinutes(1)) return known.Homes;
			bool Rests(DirectoryInfo d) => resting != null && (d.Attributes & FileAttributes.ReparsePoint) != 0 && d.LinkTarget is { } target && resting(target);
			var homes = AppDataHomes.Where(h => !string.IsNullOrEmpty(h)).Select(h => (Tool: "app data", Folder: RealPath.Of(h))).ToList();
			var linkOptions = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
			try {
				foreach (DirectoryInfo dot in new DirectoryInfo(Home).EnumerateDirectories(".*", linkOptions)) {
					if (Rests(dot)) continue;
					homes.Add((dot.Name, RealPath.Of(dot.FullName)));
					try {
						foreach (DirectoryInfo inside in dot.EnumerateDirectories("*", linkOptions).Where(d => (d.Attributes & FileAttributes.ReparsePoint) != 0 && !Rests(d)))
							if (RealPath.Of(inside.FullName) is var target && Path.GetPathRoot(target) != target) // a link to a whole drive holds more than the tool's
								homes.Add((dot.Name, target));
					}
					catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
				}
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
			toolHomes = (DateTime.UtcNow, resting, homes);
			return homes;
		}

		/// <summary>
		/// A scheduled task runs in <paramref name="path"/> or names something in it, by its real path: a task written with
		/// C:\worktrees\x uses the worktree git lists as E:\worktrees\x.
		/// </summary>
		static bool AScheduledTaskUses(string path, Func<string, bool>? resting = null) {
			if (ScheduledTasksText.Value.Contains(path, StringComparison.OrdinalIgnoreCase)) return true;
			string real = RealPath.Of(path);
			return ScheduledTaskPaths(resting).Any(p => ListingPlan.IsUnder(p, real));
		}

		static (Func<string, bool>? Resting, List<string> Paths)? taskPaths;

		/// <summary>The paths in the scheduled tasks' commands and start folders, each by its real path, read once (for each set of drives left unread).</summary>
		static List<string> ScheduledTaskPaths(Func<string, bool>? resting) {
			if (taskPaths is { } known && ReferenceEquals(known.Resting, resting)) return known.Paths;
			var paths = TaskPaths(ScheduledTasksText.Value, resting);
			taskPaths = (resting, paths);
			return paths;
		}

		/// <summary>
		/// The local paths in <paramref name="text"/> ("C:\x\run.cmd" in "C:\x\run.cmd --now"), each by its real path. Not those on a
		/// drive left unread (<paramref name="resting"/>): finding their real paths would read it, and nothing there is looked at.
		/// </summary>
		internal static List<string> TaskPaths(string text, Func<string, bool>? resting = null) =>
			Regex.Matches(text, @"(?<![A-Za-z])[A-Za-z]:\\[^""\r\n,]*?(?=\s+(?:-|/|[A-Za-z]:\\)|[""\r\n,]|$)")
				.Select(m => m.Value.Trim()).Where(p => p.Length > 3).Distinct(StringComparer.OrdinalIgnoreCase)
				.Where(p => resting?.Invoke(p) != true)
				.Select(RealPath.Of).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

		/// <summary>Every scheduled task's command and start folder, read once: a worktree a task runs in stays.</summary>
		static readonly Lazy<string> ScheduledTasksText = new(() => {
			try {
				var psi = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe"), "/Query /FO CSV /V") {
					UseShellExecute = false, CreateNoWindow = HEI.Core.Utils.ChildConsole.OwnConsole, RedirectStandardOutput = true, RedirectStandardError = true,
				};
				using var p = Process.Start(psi)!;
				var stderr = p.StandardError.ReadToEndAsync();
				string output = p.StandardOutput.ReadToEnd();
				p.WaitForExit(30_000);
				return output;
			}
			catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { return ""; }
		});

		/// <summary>
		/// The folder a worktree record (.git\worktrees\&lt;id&gt;) names; null when it can't be read, or names one on another
		/// computer (<see cref="OnAnotherComputer"/>): that record is ignored, as looking would send Windows' sign-in there.
		/// </summary>
		internal static string? WorktreePath(string worktreeMeta) {
			try {
				string gitdir = File.ReadAllText(Path.Combine(worktreeMeta, "gitdir")).Trim(); // <worktree>\.git
				if (OnAnotherComputer(gitdir)) return null;
				string? folder = Path.GetDirectoryName(Path.GetFullPath(gitdir));
				return folder == null || OnAnotherComputer(folder) ? null : folder;
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
		}

		internal static string? BranchOf(string gitDir) {
			try {
				string head = File.ReadAllText(Path.Combine(gitDir, "HEAD")).Trim();
				return head.StartsWith("ref: refs/heads/", StringComparison.Ordinal) ? head["ref: refs/heads/".Length..] : null;
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
		}

		/// <summary>Why git shouldn't remove the worktree: uncommitted changes, or commits that exist nowhere else.</summary>
		internal static string? WorktreeBlocker(string worktree) {
			if (Git.Exe == null) return "git not found";
			if (Git.Refusal(worktree) is { } refused) return refused;
			var (code, status) = Git.Run(worktree, "status", "--porcelain");
			if (code != 0) return "git couldn't read it";
			if (status.Trim().Length > 0) return "Uncommitted changes";
			// git worktree remove deletes the files git ignores too: a .env, a local database, settings. Only build output may go.
			if (KeptIgnored(worktree) is not { } kept) return "git couldn't read it";
			if (kept.Count > 0) return $"Files git ignores that aren't build output, such as {kept[0]}: kept";
			var (upstreamCode, _) = Git.Run(worktree, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}");
			if (upstreamCode == 0) {
				var (c, ahead) = Git.Run(worktree, "rev-list", "--count", "@{u}..HEAD");
				return c == 0 && int.TryParse(ahead.Trim(), out int n) && n > 0 ? $"{n} commit(s) not pushed" : null;
			}
			// No upstream: fine only if a remote branch already has this commit.
			var (rc, remotes) = Git.Run(worktree, "branch", "-r", "--contains", "HEAD");
			return rc == 0 && remotes.Trim().Length > 0 ? null : "Commits not pushed";
		}

		/// <summary>Folders and files a build makes again by itself: in a worktree, the only ignored files it may lose (Reeve's worktree-tidy keeps the same list).</summary>
		static readonly HashSet<string> RebuiltFolders = new(StringComparer.OrdinalIgnoreCase) {
			"node_modules", "dist", "build", "out", "bin", "obj", ".next", ".nuxt", ".turbo", ".svelte-kit", ".parcel-cache", ".vite", ".cache",
			"coverage", ".nyc_output", "__pycache__", ".pytest_cache", ".mypy_cache", ".ruff_cache", ".tox", ".venv", "venv", "target", ".gradle",
			".dart_tool", "Pods", "DerivedData", "artifacts",
		};
		static readonly string[] RebuiltFiles = { ".tsbuildinfo", ".eslintcache", ".pyc", ".pyo", "next-env.d.ts" };

		/// <summary>
		/// The files and folders git ignores in <paramref name="worktree"/> that a build wouldn't make again (a .env, a local database,
		/// an editor's settings), which git worktree remove would delete with it; null when git can't say.
		/// </summary>
		internal static List<string>? KeptIgnored(string worktree) {
			if (Ignored(worktree) is not { } ignored) return null;
			bool kit = File.Exists(Path.Combine(worktree, "kit.json"));
			var kept = new List<string>();
			foreach (string e in ignored) {
				string rel = e.TrimEnd('/');
				// The Steward's kit, filled from its release: a manor agent's kit folder.
				if (kit && (rel == "kit" || rel.StartsWith("kit/", StringComparison.Ordinal) || ("/" + rel + "/").Contains("/src/kit/", StringComparison.Ordinal))) continue;
				string[] parts = rel.Split('/');
				if (parts.Any(RebuiltFolders.Contains) || RebuiltFiles.Any(f => parts[^1].EndsWith(f, StringComparison.OrdinalIgnoreCase))) continue;
				kept.Add(rel);
			}
			return kept;
		}

		/// <summary>
		/// The folders git ignores in <paramref name="worktree"/> that a build makes again (<see cref="RebuiltFolders"/>): what git
		/// worktree remove would delete with it that git doesn't track, so deleting it first changes nothing git checks.
		/// </summary>
		internal static List<string> RebuiltIgnored(string worktree) =>
			(Ignored(worktree) ?? new()).Where(e => e.EndsWith('/') && e.TrimEnd('/').Split('/').Any(RebuiltFolders.Contains))
				.Select(e => Path.Combine(worktree, e.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar))).ToList();

		/// <summary>What git ignores in <paramref name="worktree"/>, as git names it (a folder with a / at its end); null when git can't say.</summary>
		static List<string>? Ignored(string worktree) {
			var (code, status) = Git.Run(worktree, "status", "--porcelain=v1", "-z", "--ignored=matching", "--untracked-files=normal");
			if (code != 0) return null;
			return status.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(e => e.StartsWith("!! ", StringComparison.Ordinal)).Select(e => e[3..]).ToList();
		}

		static readonly string[] DataExtensions = { ".db", ".db3", ".sqlite", ".sqlite3", ".mdf", ".ldf", ".mdb", ".accdb" };

		/// <summary>
		/// Why a build output of the project <paramref name="repo"/> must stay although its name says a build made it: git
		/// tracks files in it (someone keeps them there on purpose), or it holds a database, which a build doesn't make again
		/// (a site's data in bin\Debug). Null: it may go.
		/// </summary>
		internal static string? BuildOutputKeeps(string repo, string folder) {
			// Without git's word it stays: git might keep files in it.
			if (Git.Exe != null && Path.Exists(Path.Combine(repo, ".git")) && Git.Refusal(repo) is { } refused) return refused;
			if (Git.Exe != null && Path.Exists(Path.Combine(repo, ".git")) && UntrackedOrIgnored(repo, new[] { folder }).Count == 0)
				return "git keeps files in it";
			if (Path.GetFileName(folder).ToLowerInvariant() is "node_modules" or ".venv" or "venv" or ".gradle" or ".next") return null;
			try {
				var all = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
				if (Directory.EnumerateFiles(folder, "*", all).FirstOrDefault(f => DataExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)) is { } data)
					return "it holds a database, " + Path.GetRelativePath(folder, data);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "Windows wouldn't let Heiward look inside"; }
			return null;
		}

		/// <summary>The build outputs below <paramref name="root"/> (<see cref="BuildOutputLabel"/>), not walked into, links never followed.</summary>
		internal static List<string> BuiltInside(string root) {
			var found = new List<string>();
			var stack = new Stack<string>();
			stack.Push(root);
			while (stack.Count > 0) {
				DirectoryInfo[] subfolders;
				try { subfolders = new DirectoryInfo(stack.Pop()).GetDirectories("*", ListOptions); }
				catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
				foreach (DirectoryInfo d in subfolders) {
					if ((d.Attributes & FileAttributes.ReparsePoint) != 0) continue;
					if (BuildOutputLabel(d) != null) found.Add(d.FullName);
					else stack.Push(d.FullName);
				}
			}
			return found;
		}

		// ------------------------------------------------------------------ caches

		/// <summary>
		/// A cache folder: where its tool keeps it by default (~: the profile, %L: local app data), and the setting that moves it
		/// (<see cref="CacheSetting"/>), with <paramref name="Sub"/> below the folder the setting names. Windows' Dev Drive guidance
		/// moves package caches to a Dev Drive with these settings.
		/// </summary>
		internal sealed record CachePlace(string Default, string? Setting = null, string Sub = "");

		const string NpmCache = "npm cache", PnpmStore = "pnpm store-dir", MavenRepo = "maven.repo.local";

		/// <summary>Tools' own cache folders; blocked while a process that uses them runs.</summary>
		static readonly (string Name, CachePlace[] Places, string[] Processes)[] CacheDefs = {
			("Gradle", [new(@"~\.gradle", "GRADLE_USER_HOME", "caches"), new(@"~\.gradle", "GRADLE_USER_HOME", @"wrapper\dists"), new(@"~\.gradle", "GRADLE_USER_HOME", "daemon")],
				new[] { "java", "javaw", "gradle", "studio64" }),
			("NuGet", [new(@"~\.nuget\packages", "NUGET_PACKAGES"), new(@"%L\NuGet\v3-cache", "NUGET_HTTP_CACHE_PATH"), new(@"%L\NuGet\plugins-cache", "NUGET_PLUGINS_CACHE_PATH")],
				new[] { "dotnet", "MSBuild", "devenv", "VBCSCompiler" }),
			("npm", [new(@"%L\npm-cache", NpmCache)], Array.Empty<string>()),
			("Yarn", [new(@"%L\Yarn\Cache", "YARN_CACHE_FOLDER")], Array.Empty<string>()),
			("pnpm", [new(@"%L\pnpm\store", PnpmStore)], Array.Empty<string>()),
			("pip", [new(@"%L\pip\Cache", "PIP_CACHE_DIR")], Array.Empty<string>()),
			("Maven", [new(@"~\.m2\repository", MavenRepo)], new[] { "java", "javaw", "mvn" }),
			("Cargo", [new(@"~\.cargo", "CARGO_HOME", @"registry\cache"), new(@"~\.cargo", "CARGO_HOME", @"registry\src"), new(@"~\.cargo", "CARGO_HOME", @"git\checkouts")],
				new[] { "cargo", "rustc" }),
			("Go", [new(@"%L\go-build", "GOCACHE")], new[] { "go" }),
		};

		static string Expand(string p) => p.Replace("~", Home).Replace("%L", Local);

		/// <summary>
		/// Each tool's cache where its settings put it now, and the folder it used before, when a setting moved it and the old
		/// one is still there: nothing uses that one any more, so it's checked. Either, on a drive left unread (<paramref name="resting"/>),
		/// isn't looked at: the last check's stays (<see cref="KeepResting"/>).
		/// </summary>
		/// <param name="setting">A tool's setting's value (<see cref="CacheSetting"/>); <paramref name="tools"/>: the tools and their caches (<see cref="CacheDefs"/>).</param>
		internal static IEnumerable<DevItem> CacheItems(Func<string, bool> resting, Func<string, string?>? setting = null,
			IEnumerable<(string Name, CachePlace[] Places, string[] Processes)>? tools = null) {
			setting ??= CacheSetting;
			foreach (var (name, places, processes) in tools ?? CacheDefs) {
				var located = places.Select(p => Locate(p, setting)).ToList();
				if (!located.Any(l => resting(l.Now)) &&
					CacheItem(IdOf(Caches, name), name, located.Select(l => l.Now), () => CacheBlocker(processes), false, null) is { } item)
					yield return item;
				var old = located.Where(l => l.Old != null).ToList();
				if (old.Count > 0 && !old.Any(l => resting(l.Old!)) &&
					CacheItem(IdOf(Caches, name + "|old"), name + ", old location", old.Select(l => l.Old!).Where(o => !IsLink(o)), () => null, true,
						$"{name} keeps it in {old[0].Now} now · nothing uses this one") is { } left)
					yield return left;
			}
		}

		static DevItem? CacheItem(string id, string name, IEnumerable<string> paths, Func<string?> blocker, bool suggested, string? detail) {
			var existing = paths.Where(Directory.Exists).ToList();
			if (existing.Count == 0) return null;
			var sizes = existing.Select(Measure).ToList();
			long bytes = sizes.Sum(s => s.Bytes);
			if (bytes < 1 << 20) return null;
			return new DevItem(id, Caches, name, existing[0], existing, bytes, sizes.Max(s => s.NewestUtc), suggested, blocker(),
				detail ?? (existing.Count > 1 ? $"{existing.Count} folders" : ""));
		}

		/// <summary>Where the tool keeps the cache now, and its default folder when a setting moved it elsewhere (null otherwise).</summary>
		internal static (string Now, string? Old) Locate(CachePlace place, Func<string, string?> setting) {
			string standard = Path.Combine(Expand(place.Default), place.Sub);
			if (place.Setting == null || setting(place.Setting) is not { } moved || !Path.IsPathFullyQualified(moved)) return (standard, null);
			string now = Path.Combine(moved, place.Sub);
			try {
				bool same = string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(now)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(standard)), StringComparison.OrdinalIgnoreCase);
				return (now, same ? null : standard);
			}
			catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return (standard, null); }
		}

		/// <summary>
		/// What a tool's setting says about where its cache is, or null when it's not set: an environment variable (NUGET_PACKAGES,
		/// PIP_CACHE_DIR, GRADLE_USER_HOME...), npm's cache and pnpm's store-dir (npm_config_*, or ~\.npmrc), Maven's maven.repo.local in MAVEN_OPTS.
		/// </summary>
		internal static string? CacheSetting(string setting) => setting switch {
			NpmCache => Env("npm_config_cache") ?? Npmrc("cache"),
			PnpmStore => Env("npm_config_store_dir") ?? Npmrc("store-dir"),
			MavenRepo => Env("MAVEN_OPTS") is { } opts && Regex.Match(opts, @"-Dmaven\.repo\.local=(""[^""]+""|\S+)") is { Success: true } m ? m.Groups[1].Value.Trim('"') : null,
			_ => Env(setting),
		};

		static string? Env(string name) =>
			Environment.GetEnvironmentVariable(name) is { } v && v.Trim().Trim('"') is { Length: > 0 } t ? Environment.ExpandEnvironmentVariables(t) : null;

		/// <summary>A setting of the user's ~\.npmrc, with the ${VARIABLE}s npm fills in filled in.</summary>
		static string? Npmrc(string key) =>
			IniValue(Path.Combine(Home, ".npmrc"), key) is { } v && Regex.Replace(v.Trim('"'), @"\$\{([^}]+)\}", m => Environment.GetEnvironmentVariable(m.Groups[1].Value) ?? "") is { Length: > 0 } t ? t : null;

		static bool IsLink(string path) {
			try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
		}

		internal static string? CacheBlocker(string[] processes) {
			foreach (string p in processes)
				if (Process.GetProcessesByName(p).Length > 0)
					return $"In use ({p} is running)";
			return null;
		}

		// ------------------------------------------------------------------ Android

		/// <summary>
		/// The Android SDK's folder (ANDROID_HOME, ANDROID_SDK_ROOT, or where Android Studio puts it), or null. One on a drive left
		/// unread (<paramref name="resting"/>) is taken as it's written: whether it's there would take reading the drive.
		/// </summary>
		static string? AndroidSdk(Func<string, bool> resting) =>
			new[] { Environment.GetEnvironmentVariable("ANDROID_HOME"), Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"), Path.Combine(Local, "Android", "Sdk") }
				.FirstOrDefault(p => !string.IsNullOrEmpty(p) && (resting(p) || Directory.Exists(p)));

		static string AvdHome() => Environment.GetEnvironmentVariable("ANDROID_AVD_HOME") is { Length: > 0 } h ? h : Path.Combine(Home, ".android", "avd");

		internal static bool EmulatorRunning() =>
			Process.GetProcesses().Any(p => { try { return p.ProcessName.StartsWith("qemu-system", StringComparison.OrdinalIgnoreCase) || p.ProcessName.Equals("emulator", StringComparison.OrdinalIgnoreCase); } catch { return false; } });

		/// <summary>
		/// Emulators, and the system images none of them uses. Neither is looked at on a drive left unread (<paramref name="resting"/>):
		/// the last check's stay (<see cref="KeepResting"/>). An emulator there may use any image, so then none is offered.
		/// </summary>
		/// <param name="avdHome">Where the emulators are listed (ANDROID_AVD_HOME, or ~\.android\avd); <paramref name="sdk"/>: the SDK (<see cref="AndroidSdk"/>).</param>
		internal static IEnumerable<DevItem> AndroidItems(DateTime staleBefore, Func<string, bool> resting, string? avdHome = null, string? sdk = null) {
			var usedImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			avdHome ??= AvdHome();
			string? blocked = EmulatorRunning() ? "An emulator is running" : null;
			bool unknownUse = resting(avdHome);
			if (!unknownUse && Directory.Exists(avdHome)) {
				foreach (string ini in Directory.EnumerateFiles(avdHome, "*.ini")) {
					string? avdDir = IniValue(ini, "path");
					if (avdDir != null && resting(avdDir)) {
						unknownUse = true;
						continue;
					}
					if (avdDir == null || !Directory.Exists(avdDir)) continue;
					string? sysdir = IniValue(Path.Combine(avdDir, "config.ini"), "image.sysdir.1");
					if (sysdir != null) usedImages.Add(sysdir.Replace('/', '\\').TrimEnd('\\'));
					var (bytes, newest) = Measure(avdDir);
					string name = Path.GetFileNameWithoutExtension(ini);
					yield return new DevItem(IdOf(Android, avdDir), "avd", name.Replace('_', ' '), avdDir, new() { avdDir, ini }, bytes, newest,
						false, blocked, "Emulator" + (sysdir != null ? " · " + sysdir.Replace('\\', '/').TrimEnd('/') : ""));
				}
			}
			sdk ??= AndroidSdk(resting);
			string images = sdk == null ? "" : Path.Combine(sdk, "system-images");
			if (sdk == null || resting(images) || !Directory.Exists(images)) yield break;
			string? imageBlocked = blocked ?? (unknownUse ? "An emulator on a drive scanned only when you ask may use it" : null);
			foreach (string api in Directory.EnumerateDirectories(images))
				foreach (string tag in Directory.EnumerateDirectories(api))
					foreach (string abi in Directory.EnumerateDirectories(tag)) {
						string rel = Path.GetRelativePath(sdk, abi).TrimEnd('\\');
						if (usedImages.Contains(rel)) continue;
						var (bytes, newest) = Measure(abi);
						yield return new DevItem(IdOf(Android, abi), "sysimage", $"{Path.GetFileName(api)} · {Path.GetFileName(tag)} · {Path.GetFileName(abi)}",
							abi, new() { abi }, bytes, newest, imageBlocked == null, imageBlocked, "System image no emulator uses (the SDK Manager downloads it again)");
					}
		}

		static string? IniValue(string file, string key) {
			try {
				foreach (string line in File.ReadLines(file)) {
					int eq = line.IndexOf('=');
					if (eq > 0 && line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
						return line[(eq + 1)..].Trim();
				}
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
			return null;
		}

		// ------------------------------------------------------------------ temp and crash dumps

		/// <summary>
		/// The Temp folder's old entries, Claude Code's idle sessions' temp files, and crash dumps. None is looked at on a drive left
		/// unread (<paramref name="resting"/>), which %TEMP% can be through a junction (C:\DevData\Temp): the last check's stay (<see cref="KeepResting"/>).
		/// </summary>
		/// <param name="temp">The Temp folder (%TEMP%); <paramref name="dumps"/>: where apps leave crash dumps (%LOCALAPPDATA%\CrashDumps).</param>
		internal static IEnumerable<DevItem> TempItems(int olderThanDays, Func<string, bool> resting, string? temp = null, string? dumps = null, CancellationToken ct = default) {
			temp ??= Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);
			if (!resting(temp)) {
				var old = OldTempEntries(temp, olderThanDays, ct);
				long bytes = old.Sum(e => e.Bytes);
				if (bytes >= 1 << 20)
					yield return new DevItem(IdOf(Temp, temp), "temp", "Temp folder", temp, old.Select(e => e.Path).ToList(), bytes, null, true, null,
						$"{old.Count:N0} item(s) untouched for {ForDays(olderThanDays)}");
				if (!resting(ClaudeTemp.In(temp)) && Directory.Exists(ClaudeTemp.In(temp))) {
					ClaudeKeeps? keeps = ClaudeKeeps.Now(olderThanDays);
					if (keeps == null) AgentPaths.AppendLog("developer check: Claude Code's sessions couldn't be read, so its temp files wait for the next check");
					else if (ClaudeTemp.Item(temp, olderThanDays, keeps) is { } claude) yield return claude;
				}
			}
			dumps ??= Path.Combine(Local, "CrashDumps");
			if (!resting(dumps) && Directory.Exists(dumps)) {
				var files = new DirectoryInfo(dumps).EnumerateFiles("*.dmp").ToList();
				long dumpBytes = files.Sum(f => f.Length);
				if (dumpBytes > 0)
					yield return new DevItem(IdOf(Temp, dumps), "dumps", "Crash dumps", dumps, files.Select(f => f.FullName).ToList(), dumpBytes,
						files.Max(f => f.LastWriteTimeUtc), true, null, $"{files.Count} dump file(s)");
			}
		}

		/// <summary>
		/// Top-level Temp entries with nothing inside changed for <paramref name="days"/> days, in the folder's order. Not Claude
		/// Code's temp folder, which is judged a session at a time (<see cref="ClaudeTemp"/>), nor the caches tools keep there
		/// (<see cref="KeptInTemp"/>). Measured several at once: a developer's Temp can hold millions of files, minutes walked one
		/// entry at a time. Stopped (<paramref name="ct"/>), the entries not yet measured are left out.
		/// </summary>
		internal static List<(string Path, long Bytes)> OldTempEntries(string temp, int days, CancellationToken ct = default) {
			DateTime before = DateTime.UtcNow.AddDays(-days);
			List<FileSystemInfo> entries;
			try { entries = new DirectoryInfo(temp).EnumerateFileSystemInfos("*", ListOptions).Where(e => !ClaudeTemp.IsIt(e) && !IsKeptInTemp(e)).ToList(); }
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(); }
			var found = new (string Path, long Bytes)?[entries.Count];
			Parallel.For(0, entries.Count, new ParallelOptions { MaxDegreeOfParallelism = SafeDelete.AtOnce },
				i => found[i] = ct.IsCancellationRequested ? null : Untouched(entries[i], before));
			return found.Where(e => e != null).Select(e => e!.Value).ToList();
		}

		/// <summary>
		/// What tools keep in Temp on purpose, by name, which stays whatever its age: caches that cost time to fill again, and
		/// markers that say something was done once. Everything else in Temp is a program's scratch, or what one left behind.
		/// </summary>
		static readonly HashSet<string> KeptInTemp = new(StringComparer.OrdinalIgnoreCase) {
			"node-compile-cache",                // Node.js's compiled modules
			".net",                              // what .NET single-file apps unpack to run
			"dotnet",                            // the .NET SDK's builds of file-based apps (dotnet run app.cs)
			"WinGet",                            // WinGet's downloads
			"chocolatey",                        // Chocolatey's downloads
			"NVIDIA Corporation",                // NVIDIA's shader cache, with older drivers
			"Low",                               // Temp for programs that run at low integrity (sandboxed browsers' and viewers')
			"system-commandline-sentinel-files", // .NET tools' first-run markers
		};

		static bool IsKeptInTemp(FileSystemInfo e) => KeptInTemp.Contains(e.Name);

		/// <summary>
		/// A Temp entry with nothing inside changed since <paramref name="before"/>, and its size; null otherwise. A folder only when
		/// all of it could be read: what's in one that can't be might be in use. A link (a junction, a symbolic link) by its own time,
		/// with no size: it goes as a link, never followed.
		/// </summary>
		internal static (string Path, long Bytes)? Untouched(FileSystemInfo e, DateTime before) {
			if ((e.Attributes & FileAttributes.ReparsePoint) != 0)
				return e.LinkTarget != null && e.LastWriteTimeUtc < before ? (e.FullName, 0) : null; // another kind (a cloud file's placeholder): left alone
			if (e is FileInfo f) return f.LastWriteTimeUtc < before ? (f.FullName, f.Length) : null;
			var (bytes, newest, whole) = MeasureWhole(e.FullName);
			return whole && newest < before && e.LastWriteTimeUtc < before ? (e.FullName, bytes) : null;
		}

		/// <summary>Whether <paramref name="path"/>, listed among <paramref name="temp"/>'s old entries, still is one (<see cref="OldTempEntries"/>).</summary>
		internal static bool StillOldTemp(string temp, string path, DateTime before) {
			if (!string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)), Path.TrimEndingDirectorySeparator(temp), StringComparison.OrdinalIgnoreCase))
				return false;
			FileSystemInfo e = File.Exists(path) ? new FileInfo(path) : new DirectoryInfo(path);
			return e.Exists && !ClaudeTemp.IsIt(e) && !IsKeptInTemp(e) && Untouched(e, before) != null;
		}

		/// <summary>"a day", "7 days": how long something has been untouched.</summary>
		internal static string ForDays(int days) => days == 1 ? "a day" : $"{days} days";

		// ------------------------------------------------------------------ helpers

		static readonly EnumerationOptions ListOptions = new() { IgnoreInaccessible = true, AttributesToSkip = 0 };

		/// <summary>Bytes and the newest change below a folder, never following links (pnpm's node_modules are full of them).</summary>
		internal static (long Bytes, DateTime NewestUtc) Measure(string path) {
			var (bytes, newest, _) = Measure(path, skipUnreadable: true);
			return (bytes, newest);
		}

		/// <summary>As <see cref="Measure(string)"/>, and whether all of it could be read: false at the first folder that can't be.</summary>
		internal static (long Bytes, DateTime NewestUtc, bool Whole) MeasureWhole(string path) => Measure(path, skipUnreadable: false);

		static (long Bytes, DateTime NewestUtc, bool Whole) Measure(string path, bool skipUnreadable) {
			long bytes = 0;
			DateTime newest = DateTime.MinValue;
			try {
				var files = new FileSystemEnumerable<(long, DateTime)>(path,
					(ref FileSystemEntry e) => (e.Length, e.LastWriteTimeUtc.UtcDateTime),
					new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = skipUnreadable, AttributesToSkip = 0 }) {
					ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory,
					ShouldRecursePredicate = (ref FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) == 0,
				};
				foreach (var (length, written) in files) {
					bytes += length;
					if (written > newest) newest = written;
				}
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (bytes, newest, false); }
			return (bytes, newest, true);
		}

		internal static string IdOf(string kind, string key) =>
			Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(kind + "|" + key.ToLowerInvariant())))[..16].ToLowerInvariant();
	}

	/// <summary>A repository's local branches, and those already merged into its remote's default branch.</summary>
	sealed record RepoBranches(string Id, string Name, string Path, string? Default, int LocalBranches, List<string> Merged,
		List<string> CheckedOut, string? Note);

	sealed record PruneKept(string Branch, string Reason);
	sealed record PruneResult(List<string> Deleted, List<PruneKept> Kept, bool Fetched, string? Error);

	/// <summary>
	/// Deletes local branches that are merged into the remote's default branch (origin/main or origin/master),
	/// the tidy-up developers do with a PowerShell one-liner, with the guards spelled out:
	/// <list type="bullet">
	/// <item>it fetches first (fetch --prune), so "merged" means merged on the remote; if the fetch fails, the
	/// last fetched state is used, which only ever finds fewer branches;</item>
	/// <item>only branches whose every commit is in the default branch (git branch --merged);</item>
	/// <item>never main, master, develop, dev, trunk, the default branch, or a branch checked out in any worktree;</item>
	/// <item>git branch -d first; -D only when git objects that the branch isn't merged into the current branch,
	/// after checking again that it is an ancestor of the remote default.</item>
	/// </list>
	/// Remote branches are never touched.
	/// </summary>
	static class BranchPruner {
		static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase) { "main", "master", "develop", "dev", "trunk" };

		/// <summary>From what's already fetched: no network.</summary>
		/// <param name="resting">Drives left unread (<see cref="DevScanner.Resting"/>): with a worktree on one, what's checked out comes from the repository's records.</param>
		public static RepoBranches? Inspect(string repo, Func<string, bool>? resting = null) {
			if (Git.Exe == null) return null;
			string name = System.IO.Path.GetFileName(repo.TrimEnd('\\'));
			string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("branches|" + repo.ToLowerInvariant())))[..16].ToLowerInvariant();
			// Listed with the reason, so the page says why nothing of it is checked.
			if (Git.Refusal(repo) is { } refused) return new RepoBranches(id, name, repo, null, 0, new(), new(), refused);
			var (rc, remotes) = Git.Run(repo, "remote");
			var remoteList = remotes.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
			if (rc != 0 || remoteList.Count == 0) return null; // no remote: nothing is "merged on the remote"
			string remote = remoteList.Contains("origin") ? "origin" : remoteList[0];
			string? defaultRef = DefaultBranch(repo, remote);
			var (_, all) = Git.Run(repo, "branch", "--format=%(refname:short)");
			int local = Lines(all).Count;
			if (defaultRef == null)
				return new RepoBranches(id, name, repo, null, local, new(), new(), $"No {remote}/main or {remote}/master to compare with");
			var (mc, mergedText) = Git.Run(repo, "branch", "--format=%(refname:short)", "--merged", defaultRef);
			if (mc != 0) return new RepoBranches(id, name, repo, defaultRef, local, new(), new(), "git couldn't list merged branches");
			string defaultShort = defaultRef[(defaultRef.IndexOf('/') + 1)..];
			var checkedOut = CheckedOutBranches(repo, resting);
			var merged = Lines(mergedText).Where(b => !Protected.Contains(b) && !b.Equals(defaultShort, StringComparison.OrdinalIgnoreCase)).ToList();
			return new RepoBranches(id, name, repo, defaultRef, local,
				merged.Where(b => !checkedOut.Contains(b)).ToList(), merged.Where(checkedOut.Contains).ToList(), null);
		}

		/// <param name="only">Only these of the merged branches (automatic cleanup's due ones); null for all.</param>
		public static PruneResult Prune(string repo, IReadOnlyCollection<string>? only = null) {
			if (Git.Exe == null) return new PruneResult(new(), new(), false, "git not found");
			if (Git.Refusal(repo) is { } refused) return new PruneResult(new(), new(), false, refused);
			var (_, remotes) = Git.Run(repo, "remote");
			var remoteList = Lines(remotes);
			if (remoteList.Count == 0) return new PruneResult(new(), new(), false, "The repository has no remote");
			string remote = remoteList.Contains("origin") ? "origin" : remoteList[0];
			bool fetched = Git.Run(repo, "fetch", "--prune", "--quiet", remote).Code == 0;
			RepoBranches? state = Inspect(repo);
			if (state?.Default == null) return new PruneResult(new(), new(), fetched, state?.Note ?? "Nothing to compare with");
			var deleted = new List<string>();
			var kept = state.CheckedOut.Select(b => new PruneKept(b, "checked out in a worktree")).ToList();
			foreach (string branch in state.Merged.Where(b => only == null || only.Contains(b, StringComparer.OrdinalIgnoreCase))) {
				var (code, output) = Git.Run(repo, "branch", "-d", "--", branch);
				if (code != 0 && output.Contains("not fully merged", StringComparison.OrdinalIgnoreCase) &&
					Git.Run(repo, "merge-base", "--is-ancestor", "refs/heads/" + branch, state.Default).Code == 0)
					(code, output) = Git.Run(repo, "branch", "-D", "--", branch); // merged on the remote, just not into this checkout
				if (code == 0) deleted.Add(branch);
				else kept.Add(new PruneKept(branch, FirstLine(output)));
			}
			return new PruneResult(deleted, kept, fetched, null);
		}

		static string? DefaultBranch(string repo, string remote) {
			var (code, head) = Git.Run(repo, "symbolic-ref", "--quiet", "--short", $"refs/remotes/{remote}/HEAD");
			if (code == 0 && head.Trim().Length > 0) return head.Trim();
			foreach (string b in new[] { "main", "master" })
				if (Git.Run(repo, "rev-parse", "--verify", "--quiet", $"refs/remotes/{remote}/{b}").Code == 0)
					return $"{remote}/{b}";
			return null;
		}

		/// <summary>
		/// The branches checked out in the repository or any of its worktrees. git worktree list looks at each worktree's folder,
		/// so with one on a drive left unread (<paramref name="resting"/>), each worktree's HEAD is read from the repository's own records.
		/// </summary>
		static HashSet<string> CheckedOutBranches(string repo, Func<string, bool>? resting = null) {
			if (resting != null && DevScanner.RecordedWorktrees(repo).Any(w => w.Path != null && resting(w.Path)))
				return new[] { System.IO.Path.Combine(repo, ".git") }.Concat(DevScanner.RecordedWorktrees(repo).Select(w => w.Record))
					.Select(DevScanner.BranchOf).Where(b => b != null).Select(b => b!).ToHashSet(StringComparer.OrdinalIgnoreCase);
			var (_, text) = Git.Run(repo, "worktree", "list", "--porcelain");
			return Lines(text).Where(l => l.StartsWith("branch refs/heads/", StringComparison.Ordinal))
				.Select(l => l["branch refs/heads/".Length..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
		}

		static List<string> Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
		static string FirstLine(string text) => Lines(text).FirstOrDefault() ?? "git refused";
	}

	/// <summary>One developer-mode check at a time (dev-scan.lock), from the scheduled scan or the page.</summary>
	static class DevScan {
		static string LockPath => Path.Combine(AgentPaths.Home, "dev-scan.lock");

		/// <summary>
		/// After a scheduled scan, with developer mode on (Manor's Developer options, or Heiward's own switch): at most
		/// once a day, so the caches aren't measured every hour.
		/// </summary>
		public static bool Due(DevMode mode) =>
			mode.On && (DevReport.Load() is not { } last || DateTime.UtcNow - last.ScannedAtUtc > TimeSpan.FromHours(20));

		/// <param name="drives">Drives scanned only when asked that this check reads too (Scan this drive now); the others' items stay as last found.</param>
		public static DevReport? RunAndSave(AgentConfig cfg, CancellationToken ct = default, IReadOnlyCollection<string>? drives = null) {
			Directory.CreateDirectory(AgentPaths.Home);
			FileStream? held;
			try { held = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
			catch (IOException) { return null; } // another check is running
			using (held) {
				DevReport report = DevScanner.Run(cfg, ct, drives, DevReport.LoadAny());
				if (!ct.IsCancellationRequested) report.Save();
				int resting = report.Categories.Sum(c => c.Items.Count(i => i.OnRequest != null));
				AgentPaths.AppendLog($"developer check: {report.Categories.Sum(c => c.Items.Count)} item(s), " +
					$"{Format.Bytes(report.Categories.SelectMany(c => c.Items).Where(i => i.Suggested).Sum(i => i.Bytes))} checked, in {report.DurationSec:N0} s" +
					(resting > 0 ? $"; {resting} on drives scanned only when you ask kept as last measured" : "") +
					(drives is { Count: > 0 } ? $"; read {string.Join(", ", drives)} as asked" : ""));
				return report;
			}
		}

		public static bool IsRunning() {
			if (!File.Exists(LockPath)) return false;
			try {
				using var probe = new FileStream(LockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
				return false;
			}
			catch (IOException) { return true; }
		}
	}

	/// <summary>git, when it's installed.</summary>
	static class Git {
		/// <summary>The git started: the real one behind Git for Windows' launcher (<see cref="RealBehind"/>), else the first git.exe on PATH.</summary>
		public static readonly string? Exe = Find() is { } found ? RealBehind(found, RuntimeInformation.OSArchitecture) : null;

		/// <summary>
		/// The git.exe Git for Windows' launcher, <c>&lt;Git&gt;\cmd\git.exe</c>, starts when <paramref name="git"/> is that
		/// launcher: <c>&lt;Git&gt;\&lt;clangarm64|mingw64|mingw32&gt;\bin\git.exe</c>. The launcher does nothing but start it, so
		/// every git was two processes, and three with the console host each started hidden gets. The real one sets up what
		/// the launcher would (its own folders, HOME) itself. Any other git, or none found there, as it is.
		/// </summary>
		internal static string RealBehind(string git, Architecture arch, Func<string, bool>? exists = null) {
			exists ??= File.Exists;
			string? dir = Path.GetDirectoryName(git);
			string? top = dir == null ? null : Path.GetDirectoryName(dir);
			if (top == null || !string.Equals(Path.GetFileName(dir), "cmd", StringComparison.OrdinalIgnoreCase)) return git;
			string[] builds = arch switch {
				Architecture.Arm64 => ["clangarm64", "mingw64", "mingw32"],
				Architecture.X86 => ["mingw32", "mingw64", "clangarm64"],
				_ => ["mingw64", "clangarm64", "mingw32"],
			};
			foreach (string build in builds) {
				string real = Path.Combine(top, build, "bin", "git.exe");
				if (exists(real)) return real;
			}
			return git;
		}

		static string? Find() {
			foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
				try {
					string p = Path.Combine(dir.Trim(), "git.exe");
					if (File.Exists(p)) return p;
				}
				catch (ArgumentException) { }
			}
			string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd", "git.exe");
			return File.Exists(pf) ? pf : null;
		}

		/// <summary>
		/// What every git Heiward runs is told first, over anything a repository's own settings say (git's command line wins):
		/// <list type="bullet">
		/// <item>core.longpaths: Git for Windows stops at 260 characters otherwise ("Filename too long"), and a worktree's
		/// node_modules goes deeper: removing it failed partway, after git had already let go of the worktree.</item>
		/// <item>core.fsmonitor off: reading the index would run the program a repository names there.</item>
		/// <item>core.hooksPath to a folder nothing makes: no hook runs (a fetch or a branch deleted runs reference-transaction).</item>
		/// <item>the ext:: transport never: a fetch would run a command. A remote that's a folder on this PC stays fine; one on
		/// another computer is never fetched (<see cref="Refusal"/>).</item>
		/// </list>
		/// </summary>
		internal static IEnumerable<string> SafeArgs() => [
			"-c", "core.longpaths=true", "-c", "core.fsmonitor=false", "-c", "core.hooksPath=" + Path.Combine(AgentPaths.Home, "no-git-hooks"),
			"-c", "protocol.ext.allow=never",
		];

		/// <summary>
		/// Runs git in <paramref name="workingDir"/>, a repository's or a worktree's own folder, with <see cref="SafeArgs"/>; never
		/// in one whose own settings could make git run a program or reach another computer (<see cref="Refusal"/>), which
		/// answers -1 with the reason.
		/// </summary>
		public static (int Code, string Output) Run(string workingDir, params string[] args) {
			if (Exe == null) return (-1, "");
			if (Refusal(workingDir) is { } refused) return (-1, refused);
			var psi = new ProcessStartInfo(Exe) { UseShellExecute = false, CreateNoWindow = HEI.Core.Utils.ChildConsole.OwnConsole, RedirectStandardOutput = true, RedirectStandardError = true };
			psi.Environment["GIT_TERMINAL_PROMPT"] = "0"; // a fetch that needs a password fails instead of waiting forever
			foreach (string a in SafeArgs()) psi.ArgumentList.Add(a);
			psi.ArgumentList.Add("-C");
			psi.ArgumentList.Add(workingDir);
			foreach (string a in args) psi.ArgumentList.Add(a);
			try {
				using var p = Process.Start(psi)!;
				var stderr = p.StandardError.ReadToEndAsync();
				string output = p.StandardOutput.ReadToEnd();
				if (!p.WaitForExit(60_000)) { try { p.Kill(); } catch { } return (-1, ""); }
				return (p.ExitCode, output + stderr.Result);
			}
			catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) {
				return (-1, "");
			}
		}

		/// <summary>
		/// Why git isn't run in <paramref name="folder"/>, as the page says it; null when it may be. A repository's own git
		/// settings, which come with the folder (a zip unzipped into Downloads with a .git in it), can name programs git runs
		/// as soon as it reads the repository, and the clean filters git status runs; Heiward runs as you, so they'd run as you.
		/// So git is run only in a folder with a .git of its own, and never where that repository's settings, or its worktree's
		/// or a submodule's, set any of these: core.fsmonitor, core.sshCommand, core.hooksPath, core.askPass, core.gitProxy, a
		/// filter, an include or includeIf, remote.*.uploadpack or receivepack, a credential helper, or a value on another
		/// computer (\\server\share, where Windows would send your sign-in); nor where its .git, or its objects, are there.
		/// </summary>
		internal static string? Refusal(string folder) {
			try {
				if (!Path.Exists(Path.Combine(folder, ".git"))) return Skipped("it has no .git of its own");
				if (DevScanner.GitDirOf(folder) is not { } gitDir) return Skipped("its .git points to another computer, or can't be read");
				string common = gitDir;
				string commonFile = Path.Combine(gitDir, "commondir"); // a worktree's: where its repository's own .git is
				if (File.Exists(commonFile)) {
					string named = File.ReadAllText(commonFile).Trim();
					if (DevScanner.OnAnotherComputer(named)) return Skipped("its .git points to another computer");
					common = Path.GetFullPath(Path.IsPathRooted(named) ? named : Path.Combine(gitDir, named));
					if (DevScanner.OnAnotherComputer(common)) return Skipped("its .git points to another computer");
				}
				var configs = new[] { Path.Combine(common, "config"), Path.Combine(common, "config.worktree"), Path.Combine(gitDir, "config"), Path.Combine(gitDir, "config.worktree") }
					.Concat(SubmoduleConfigs(common)).Distinct(StringComparer.OrdinalIgnoreCase);
				foreach (string config in configs) {
					var info = new FileInfo(config);
					if (!info.Exists) continue;
					if (info.Length > 1 << 20) return Skipped("its git settings are too large to read");
					if (RiskySetting(File.ReadAllText(config)) is { } setting) return Skipped($"its git settings set {setting}, which can run a program or reach another computer");
				}
				string alternates = Path.Combine(common, "objects", "info", "alternates");
				if (File.Exists(alternates) && File.ReadLines(alternates).Any(l => DevScanner.OnAnotherComputer(l.Trim())))
					return Skipped("its objects are on another computer");
				return null;
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
				return Skipped("its git settings can't be read");
			}
		}

		static string Skipped(string why) => "Not checked with git: " + why;

		/// <summary>
		/// The settings files of a repository's submodules (.git\modules\&lt;name&gt;\config, and theirs): git status reads them
		/// too. A name with a slash is a folder in a folder; the walk stops at a few hundred folders.
		/// </summary>
		static IEnumerable<string> SubmoduleConfigs(string gitDir) {
			var queue = new Queue<(string Dir, int Depth)>();
			queue.Enqueue((Path.Combine(gitDir, "modules"), 0));
			for (int seen = 0; queue.Count > 0 && seen < 300; seen++) {
				var (dir, depth) = queue.Dequeue();
				if (depth > 8 || !Directory.Exists(dir)) continue;
				foreach (string sub in Directory.EnumerateDirectories(dir)) {
					if (File.Exists(Path.Combine(sub, "HEAD"))) {
						yield return Path.Combine(sub, "config");
						queue.Enqueue((Path.Combine(sub, "modules"), depth + 1));
					}
					else queue.Enqueue((sub, depth + 1));
				}
			}
		}

		/// <summary>Key names, whatever section they're in (a value continued on the next line can't hide one), that name a program git runs.</summary>
		static readonly Regex RiskyKey = new(@"(?:^|\])[ \t]*(fsmonitor|sshcommand|hookspath|askpass|gitproxy|uploadpack|receivepack|helper)[ \t]*(?:=|;|#|$)",
			RegexOptions.Multiline | RegexOptions.CultureInvariant);

		/// <summary>Sections that run a program (a filter) or read settings from elsewhere (an include), however they're written: [filter "x"], [filter.x], [includeIf "…"].</summary>
		static readonly Regex RiskySection = new(@"(?:^|\])[ \t]*\[[ \t]*(filter|includeif|include)\b", RegexOptions.Multiline | RegexOptions.CultureInvariant);

		/// <summary>
		/// A value, or a quoted section name ([url "…"] insteadOf rewrites every remote's address to it), that starts with \\, //
		/// or file://server: a path on another computer, where Windows sends your sign-in.
		/// </summary>
		static readonly Regex AnotherComputer = new(@"(?:=[ \t]*""?|\[[^\]\n]*"")(?:[\\/]{2}|file://(?!/[a-z]:))", RegexOptions.CultureInvariant);

		/// <summary>
		/// The first setting in a git settings file (.git\config) that makes it unsafe to run git there (<see cref="Refusal"/>), as
		/// git names it; null for none. Read loosely, so anything that might be one counts: a repository is left alone rather
		/// than read wrong.
		/// </summary>
		internal static string? RiskySetting(string config) {
			string text = config.Replace("\r", "").ToLowerInvariant();
			if (RiskyKey.Match(text) is { Success: true } key) return key.Groups[1].Value switch {
				"fsmonitor" => "core.fsmonitor", "sshcommand" => "core.sshCommand", "hookspath" => "core.hooksPath", "askpass" => "core.askPass",
				"gitproxy" => "core.gitProxy", "helper" => "credential.helper", var other => "remote." + other,
			};
			if (RiskySection.Match(text) is { Success: true } section) return section.Groups[1].Value switch {
				"filter" => "a filter", "includeif" => "includeIf", _ => "include",
			};
			return AnotherComputer.IsMatch(text) ? "a path on another computer" : null;
		}
	}

	/// <param name="LeftInUse">How many files and folders were left, in use or refused.</param>
	/// <param name="LeftPath">The first of them.</param>
	/// <param name="HeldBy">
	/// Why they're left: the processes that hold them when Windows says ("Code (process 1234) works in it", "dotnet (process 99)
	/// has a file open"), otherwise Windows' own reason ("Access to the path is denied.").
	/// </param>
	/// <param name="Went">What went, in words, for the History and the log ("1,204 items untouched for a day"); null to say nothing more than the item's name.</param>
	/// <param name="Held">Listed folders a program holds, left whole and untouched (<see cref="SafeDelete.Away"/>): looked at again the next time.</param>
	/// <param name="Drive">The free space of the drive it's really on, before and after (<see cref="CleanupActions.Clean"/>).</param>
	sealed record CleanResult(long FreedBytes, int LeftInUse, string? Error, string? LeftPath = null, string? HeldBy = null,
		string? Went = null, int Held = 0, DriveFree? Drive = null) {
		/// <summary>A deletion's result, with what holds what it left (<paramref name="root"/>: the folder it was deleting).</summary>
		internal static CleanResult Of(SafeDelete.Result r, string root, FolderUse use, long? freed = null) {
			if (r.Left == 0) return new CleanResult(freed ?? r.Bytes, 0, null);
			var left = r.LeftPaths ?? [];
			var holders = use.Holders(root, left);
			return new CleanResult(freed ?? r.Bytes, r.Left, null, left.FirstOrDefault(),
				holders.Count > 0 ? string.Join("; ", holders) : r.Reason ?? "Windows didn't say why");
		}

		/// <summary>
		/// For the log: "1 left in use (C:\...\wt: claude (process 1348) works in it)"; without <paramref name="withPath"/>
		/// (no history kept), only what holds it, which names no file.
		/// </summary>
		public string? Describe(bool withPath) => LeftInUse == 0 ? null
			: $"{LeftInUse:N0} left in use (" + (withPath && LeftPath != null ? LeftPath + ": " : "") + (HeldBy ?? "Windows didn't say why") + ")";
	}

	/// <summary>
	/// Cleans one developer-mode item, re-checking it first. Deletion of build output is permanent (tools recreate all of
	/// it), removes links without touching what they point to, and leaves files in use alone, saying what holds them.
	/// </summary>
	static class DevCleaner {
		/// <param name="byHand">The user cleans it, from the page, which said first what goes with it: a worktree Reeve keeps
		/// for them (<see cref="ManorRoles.KeptFor"/>) goes too, work and all. Never automatic cleanup.</param>
		public static CleanResult Clean(DevItem item, AgentConfig cfg, bool byHand = false) {
			var use = new FolderUse(DateTime.UtcNow);
			switch (item.Kind) {
				case DevScanner.Projects: {
					var r = new SafeDelete.Result(0, 0);
					string? kept = null;
					foreach (string p in item.Paths) {
						var dir = new DirectoryInfo(p);
						if (!dir.Exists || DevScanner.BuildOutputLabel(dir) == null) continue; // no longer what it was
						if (DevScanner.BuildOutputKeeps(item.Location, p) is { } why) {
							kept ??= $"{Path.GetRelativePath(item.Location, p)} kept: {why}";
							continue;
						}
						r = r.Add(SafeDelete.Tree(p));
					}
					if (kept != null && r.Bytes == 0 && r.Left == 0) return new CleanResult(0, 0, kept);
					return CleanResult.Of(r, item.Location, use);
				}
				case DevScanner.Orphans: {
					var r = new SafeDelete.Result(0, 0);
					foreach (string p in item.Paths) {
						var dir = new DirectoryInfo(p);
						// Still a build output with no project beside it, and still nothing git keeps: otherwise it's let be.
						if (!dir.Exists || item.Repo == null || !DevScanner.LooksLikeOrphanBuildOutput(dir) || DevScanner.UntrackedOrIgnored(item.Repo, new[] { p }).Count == 0) continue;
						r = r.Add(SafeDelete.Tree(p));
					}
					return CleanResult.Of(r, item.Location, use);
				}
				case DevScanner.Worktrees: {
					if (item.Repo == null) return new CleanResult(0, 0, "Unknown repository");
					if (use.Why(item.Location) is { } busy) return new CleanResult(0, 0, busy);
					if (DevScanner.IsLeftoverWorktree(item.Repo, item.Location)) {
						// Git no longer knows the folder, so it can't say what in it was never committed: only what a build
						// makes again goes for good, and the rest to the Recycle Bin, where it can be put back.
						var built = SafeDelete.Each(DevScanner.BuiltInside(item.Location));
						if (built.Left > 0) return CleanResult.Of(built, item.Location, use);
						RecycleResult rest = Recycler.RecyclePaths(new[] { item.Location });
						return new CleanResult(built.Bytes + rest.RecycledBytes, rest.Failed.Count, null,
							rest.Failed.FirstOrDefault()?.Path, rest.Failed.FirstOrDefault()?.Reason);
					}
					// At a manor with Reeve, the worktrees its tidy round goes through are Reeve's to remove (ManorRoles), but for
					// those it keeps for you: they hold work, so they go only by your hand, work and all. Read fresh, whatever the
					// list said.
					if (ManorRoles.Now() is { Worktrees: { } reeve } roles) {
						if (roles.KeptFor(item.Location) is { } kept)
							return byHand ? RemoveWithWork(item, use) : new CleanResult(0, 0, ManorRoles.Tag(kept) + ": only you remove it, never automatic cleanup");
						if (roles.LooksAfter(item.Location)) return new CleanResult(0, 0, reeve.Note + ": Heiward leaves worktrees to it");
					}
					if (DevScanner.WorktreeBlocker(item.Location) is { } why) return new CleanResult(0, 0, why);
					// Git deletes a file at a time: the build output it would delete with the worktree goes first, several folders at once.
					var rebuilt = SafeDelete.Each(DevScanner.RebuiltIgnored(item.Location));
					long before = rebuilt.Bytes + DevScanner.Measure(item.Location).Bytes;
					string? record = DevScanner.GitDirOf(item.Location); // <repo>\.git\worktrees\<id>
					// Without --force git refuses a worktree with changes, a second guard behind the check above.
					var (code, output) = Git.Run(item.Repo, "worktree", "remove", item.Location);
					if (code == 0) return new CleanResult(before, 0, null);
					// Git found nothing uncommitted and let go of the worktree (its record is gone), then a file stopped
					// it partway: the rest goes too.
					if (record != null && !Directory.Exists(record)) {
						var rest = SafeDelete.Tree(item.Location);
						return CleanResult.Of(rest, item.Location, use, before - DevScanner.Measure(item.Location).Bytes);
					}
					return new CleanResult(rebuilt.Bytes, 0, "git: " + output.Trim());
				}
				case DevScanner.Caches: {
					var def = item.Name;
					string? blocked = DevScanner.CacheBlocker(ProcessesFor(def));
					if (blocked != null) return new CleanResult(0, 0, blocked);
					var r = new SafeDelete.Result(0, 0);
					foreach (string p in item.Paths.Where(Directory.Exists))
						r = r.Add(SafeDelete.Tree(p, keepRoot: true));
					return CleanResult.Of(r, item.Location, use);
				}
				case "avd":
				case "sysimage": {
					if (DevScanner.EmulatorRunning()) return new CleanResult(0, 0, "An emulator is running");
					var r = new SafeDelete.Result(0, 0);
					foreach (string p in item.Paths)
						r = r.Add(File.Exists(p) ? SafeDelete.File(p) : SafeDelete.Tree(p));
					return CleanResult.Of(r, item.Location, use);
				}
				case "temp": {
					// Only entries still untouched for the whole period, as they were when listed: each looked at again on its own
					// just before it goes, not all of Temp first (on a developer's PC, millions of files). A folder goes only whole:
					// one a program still holds (an installer waiting for a restart, say) stays as it is.
					DateTime before = DateTime.UtcNow.AddDays(-cfg.TempUntouchedDays);
					var r = SafeDelete.Each(item.Paths, p => DevScanner.StillOldTemp(item.Location, p, before), whole: true);
					return CleanResult.Of(r, item.Location, use) with {
						Went = r.Gone > 0 ? $"{r.Gone:N0} {(r.Gone == 1 ? "item" : "items")} untouched for {DevScanner.ForDays(cfg.TempUntouchedDays)}" : null,
						Held = r.Held,
					};
				}
				case ClaudeTemp.Kind:
					return ClaudeTemp.Clean(item, cfg.TempUntouchedDays, ClaudeKeeps.Now(cfg.TempUntouchedDays), use);
				case "dumps": {
					var r = new SafeDelete.Result(0, 0);
					foreach (string p in item.Paths.Where(p => p.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase)))
						r = r.Add(SafeDelete.File(p));
					return CleanResult.Of(r, item.Location, use);
				}
				default:
					return new CleanResult(0, 0, "Unknown item");
			}
		}

		/// <summary>
		/// A worktree Reeve keeps for you, removed by your hand with the work in it, after the page said what goes with it: what
		/// a build makes again goes for good, the rest to the Recycle Bin, where it can be put back, and then git's record of it
		/// (with any merge or rebase under way in it) the same way, so both can be put back together. The branch and its commits
		/// stay in the repository. One the Recycle Bin can't take stays whole, but for its build output.
		/// </summary>
		static CleanResult RemoveWithWork(DevItem item, FolderUse use) {
			string? record = DevScanner.GitDirOf(item.Location); // <repo>\.git\worktrees\<id>
			if (record == null || !Path.GetFileName(Path.GetDirectoryName(record))!.Equals("worktrees", StringComparison.OrdinalIgnoreCase))
				return new CleanResult(0, 0, "Not a worktree git knows any more; check again");
			if (File.Exists(Path.Combine(record, "locked"))) return new CleanResult(0, 0, "Locked in git");
			var built = SafeDelete.Each(DevScanner.RebuiltIgnored(item.Location));
			if (built.Left > 0) return CleanResult.Of(built, item.Location, use);
			RecycleResult rest = Recycler.RecyclePaths(new[] { item.Location });
			if (rest.Failed.Count == 0) {
				// The folder is in the bin: its record goes after it. Should the bin refuse that, git forgets a record whose folder is gone.
				RecycleResult r = Recycler.RecyclePaths(new[] { record });
				AgentPaths.AppendLog($"removed a worktree Reeve keeps for you, with its work, to the Recycle Bin; its record {(r.Failed.Count == 0 ? "too" : "left: " + r.Failed[0].Reason)}");
			}
			return new CleanResult(built.Bytes + rest.RecycledBytes, rest.Failed.Count, null,
				rest.Failed.FirstOrDefault()?.Path, rest.Failed.FirstOrDefault()?.Reason);
		}

		static string[] ProcessesFor(string cacheName) => cacheName switch {
			"Gradle" => new[] { "java", "javaw", "gradle", "studio64" },
			"NuGet" => new[] { "dotnet", "MSBuild", "devenv", "VBCSCompiler" },
			"Maven" => new[] { "java", "javaw", "mvn" },
			"Cargo" => new[] { "cargo", "rustc" },
			"Go" => new[] { "go" },
			_ => Array.Empty<string>(),
		};
	}

	/// <summary>
	/// Permanent deletion that removes links (junctions, symbolic links) without following them. Paths are used in
	/// their extended form (\\?\C:\...), so a tree deeper than 260 characters, or a name Windows' usual paths can't
	/// say (one ending in a dot or a space), is deleted as well. What it can't delete it says, and why. Several files and
	/// folders go at once (<see cref="AtOnce"/>); what is left, and why, is said in the order the folders list it.
	/// </summary>
	static class SafeDelete {
		/// <param name="Left">How many files and folders are left (in use, or refused).</param>
		/// <param name="Reason">Why the first of them is left, as Windows said it.</param>
		/// <param name="LeftPaths">The first of them (<see cref="PathsKept"/> at most), in their usual form.</param>
		/// <param name="Held">Folders left whole, untouched: a program holds them (<see cref="Away"/>).</param>
		/// <param name="Gone">Of a list's entries (<see cref="Each"/>), how many went whole.</param>
		public readonly record struct Result(long Bytes, int Left, string? Reason = null, IReadOnlyList<string>? LeftPaths = null, int Held = 0, int Gone = 0) {
			/// <summary>One path left, and why (Windows' message without the path, which <see cref="LeftPaths"/> has).</summary>
			public static Result Failed(string path, Exception e) =>
				new(0, 1, Regex.Replace(e.Message, @"\s*'[^']*'", "").Trim(), new[] { Plain(path) });

			public Result Add(Result other) => new(Bytes + other.Bytes, Left + other.Left, Reason ?? other.Reason,
				other.LeftPaths is not { Count: > 0 } ? LeftPaths
				: LeftPaths is not { Count: > 0 } ? other.LeftPaths
				: LeftPaths.Count >= PathsKept ? LeftPaths
				: LeftPaths.Concat(other.LeftPaths).Take(PathsKept).ToList(),
				Held + other.Held, Gone + other.Gone);
		}

		/// <summary>Added to a folder's name while it's renamed away (<see cref="Away"/>, <see cref="ClaudeTemp.Held"/>).</summary>
		internal const string AwaySuffix = ".heiward";

		/// <summary>How many of the paths left a result keeps: enough to say what held them.</summary>
		const int PathsKept = 20;

		/// <summary>The extended form of a full path: \\?\C:\... or \\?\UNC\server\share\...</summary>
		internal static string Extended(string path) {
			if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
			string full = Path.GetFullPath(path);
			return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
		}

		/// <summary>The usual form of a path <see cref="Extended"/> made, for the page and the log.</summary>
		internal static string Plain(string path) =>
			path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + path[8..]
			: path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..]
			: path;

		/// <summary>
		/// How many files and folders a deletion works on at once (and how many Temp entries the developer check measures at
		/// once). Both are mostly waiting on the disk, which keeps up with several: on an SSD, eight at once delete a tree of
		/// small files about three times as fast as one.
		/// </summary>
		internal static readonly int AtOnce = Math.Clamp(Environment.ProcessorCount, 2, 8);

		/// <summary>The threads one deletion may take beside the one that asked for it, shared by all its folders.</summary>
		sealed class Helpers(int count) {
			int free = count;

			public bool TryTake() {
				for (int now = Volatile.Read(ref free); now > 0; now = Volatile.Read(ref free))
					if (Interlocked.CompareExchange(ref free, now - 1, now) == now) return true;
				return false;
			}

			public void Give() => Interlocked.Increment(ref free);
		}

		/// <summary><paramref name="one"/> for 0 to <paramref name="count"/> − 1, each on a helper when one is free, their results added in turn.</summary>
		static Result InTurn(int count, Func<int, Result> one, Helpers helpers) {
			var results = new Result[count];
			var helping = new List<Task>();
			for (int i = 0; i < count; i++) {
				int at = i;
				if (helpers.TryTake()) helping.Add(Task.Run(() => { try { results[at] = one(at); } finally { helpers.Give(); } }));
				else results[at] = one(at);
			}
			Task.WaitAll(helping);
			var all = new Result(0, 0);
			foreach (Result r in results) all = all.Add(r);
			return all;
		}

		/// <summary>
		/// Deletes each of <paramref name="paths"/>, files or folders (<see cref="Tree"/>), several at once. <paramref name="stillGoes"/>,
		/// asked just before one is deleted, keeps it when it says no. <paramref name="whole"/>: a folder goes only whole, renamed away
		/// first (<see cref="Away"/>), so one a program holds stays as it is.
		/// </summary>
		public static Result Each(IReadOnlyList<string> paths, Func<string, bool>? stillGoes = null, bool whole = false) {
			var helpers = new Helpers(AtOnce - 1);
			return InTurn(paths.Count, i => {
				if (stillGoes?.Invoke(paths[i]) == false) return new Result(0, 0);
				Result r = System.IO.File.Exists(paths[i]) ? File(paths[i]) : whole ? Away(paths[i], helpers) : Tree(paths[i], false, helpers);
				return r.Left == 0 && r.Held == 0 ? r with { Gone = 1 } : r;
			}, helpers);
		}

		/// <summary>
		/// Deletes a folder renamed away first (<see cref="AwaySuffix"/>). Windows won't rename one while a program has a file in it
		/// open or works in it, whatever the program let others do with its files (Node lets them delete its open files, not rename
		/// their folder): such a folder is held, left whole and untouched, and counted in <see cref="Result.Held"/>. Renamed, nothing
		/// can open a file in it by its path while it goes. Whatever can't be deleted goes back under its name.
		/// </summary>
		public static Result Away(string folder) => Away(folder, new Helpers(AtOnce - 1));

		static Result Away(string folder, Helpers helpers) {
			string away = folder + AwaySuffix;
			try { Directory.Move(folder, away); }
			catch (DirectoryNotFoundException) { return new Result(0, 0); }
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new Result(0, 0, Held: 1); }
			Result r = Tree(away, false, helpers);
			if (r.Left > 0)
				try { Directory.Move(away, folder); }
				catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
			return r;
		}

		public static Result File(string path) => File(new FileInfo(Extended(path)));

		/// <param name="f">As its folder's listing gave it, so what it says of the file isn't asked of the disk again.</param>
		static Result File(FileInfo f) {
			try {
				if (!f.Exists) return new Result(0, 0);
				long length = (f.Attributes & FileAttributes.ReparsePoint) != 0 ? 0 : f.Length;
				if (f.IsReadOnly) f.IsReadOnly = false;
				f.Delete();
				return new Result(length, 0);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
				return Result.Failed(f.FullName, e);
			}
		}

		/// <param name="keepRoot">Empty the folder but keep it (a tool's cache folder).</param>
		public static Result Tree(string path, bool keepRoot = false) => Tree(path, keepRoot, new Helpers(AtOnce - 1));

		static Result Tree(string path, bool keepRoot, Helpers helpers) {
			if (new DirectoryInfo(Plain(path)).Parent == null) throw new InvalidOperationException("Refusing to delete a drive root");
			var root = new DirectoryInfo(Extended(path));
			if (!root.Exists) return new Result(0, 0);
			if ((root.Attributes & FileAttributes.ReparsePoint) != 0)
				return RemoveLink(root);
			List<FileSystemInfo> entries;
			// Nothing is skipped: what can't be read is left, and said so, rather than silently keeping the folder.
			try { entries = root.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 }).ToList(); }
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result.Failed(root.FullName, e); }
			var result = InTurn(entries.Count, i => entries[i] switch {
				DirectoryInfo d when (d.Attributes & FileAttributes.ReparsePoint) != 0 => RemoveLink(d),
				DirectoryInfo d => Tree(d.FullName, false, helpers),
				FileInfo f => File(f),
				var e => File(e.FullName),
			}, helpers);
			if (!keepRoot && result.Left == 0) {
				try {
					if ((root.Attributes & FileAttributes.ReadOnly) != 0) root.Attributes &= ~FileAttributes.ReadOnly;
					root.Delete(recursive: false);
				}
				// Nothing left inside, yet it stays: a process works in it (Windows says access is denied), or something
				// was added meanwhile.
				catch (Exception e) when (e is IOException or UnauthorizedAccessException) { result = result.Add(Result.Failed(root.FullName, e)); }
			}
			return result;
		}

		/// <summary>Removes the link itself; the folder it points to is untouched.</summary>
		static Result RemoveLink(DirectoryInfo link) {
			try {
				link.Delete(recursive: false);
				return new Result(0, 0);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
				return Result.Failed(link.FullName, e);
			}
		}
	}
}
