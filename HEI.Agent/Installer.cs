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
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using HEI.Core.AI;
using HEI.Core.FFTools;
using HEI.Core.Utils;

namespace HEI.Agent {
	/// <summary>
	/// The whole install, per user and without admin rights, from the one self-contained exe:
	/// <list type="number">
	/// <item>copy the exe to %LOCALAPPDATA%\Programs\Heiward (its downloads land next to it);</item>
	/// <item>fetch FFmpeg, the AI runtime and model, and the pack for the PC's NPU; probe the NPU;</item>
	/// <item>write settings.json: hourly scans on an NPU; without one, only if the user agrees, daily on the CPU;</item>
	/// <item>register the scan task and the sign-in "open the review page" task;</item>
	/// <item>add Start menu and desktop shortcuts to the review page, the name and icon its notifications show, and an Apps &amp; Features entry (so Windows can uninstall it);</item>
	/// <item>open the review page, where the first scan waits for the person: Scan now, or Scan by itself on the tour's last
	/// step (<see cref="FirstScanWait"/>); an update starts its scan, or none with scans only on demand (<see cref="AfterInstall"/>).</item>
	/// </list>
	/// <c>--dry-run</c> prints every step without changing anything.
	/// The Store version (<see cref="StorePackage"/>) is installed already: it skips the copy, the shortcuts, the
	/// notification name and Apps &amp; Features, which its package has, and its tasks run the "hei" alias. Its
	/// review page asks the questions and runs this with the answers (<c>install --yes --device ...</c>).
	/// </summary>
	static partial class Installer {
		const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Heiward";
		const string DisplayName = "Heiward";
		/// <summary>
		/// Heiward's maker as the Microsoft Store lists it, for the Apps &amp; Features entry: the Store manifest's
		/// PublisherDisplayName (Store\AppxManifest.xml), which must be the Partner Center account's publisher display
		/// name. Every install and update writes the entry again, so a copy already installed takes a new name when it
		/// updates.
		/// </summary>
		internal const string Publisher = "Jeremy Collier";

		public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Heiward");
		public static string InstalledExe => Path.Combine(InstallDir, "hei.exe");
		static string StartMenuShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Heiward.lnk");
		static string DesktopShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Heiward.lnk");
		/// <summary>The mark as a picture, for notifications (Windows shows the exe's icon everywhere else).</summary>
		static string IconPng => Path.Combine(InstallDir, "heiward.png");
		static string CurrentExe => StorePackage.IsPackaged ? StorePackage.ConsoleExe : Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "hei.exe");
		public static bool RunningInstalled => StorePackage.IsPackaged || StorePackage.InPackageFolder || string.Equals(Path.GetFullPath(CurrentExe), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase);
		/// <summary>What the scheduled tasks run: the installed exe, or the Store version's alias.</summary>
		static string TaskExe => StorePackage.IsPackaged ? StorePackage.Alias : InstalledExe;

		/// <summary>Scheduled scans without an NPU: every 6 hours, on AC power.</summary>
		internal const int GpuCpuScanMinutes = 6 * 60;

		/// <param name="device">Force the AI device (unattended installs); null = the NPU if there is one, else ask.</param>
		/// <param name="onDemand">True: no scheduled scans, only "Scan now". Null: ask when there's no NPU.</param>
		/// <param name="reuseFrom">Folders whose bin\ and ai\ may already hold the prerequisites (<see cref="ComponentReuse"/>).</param>
		/// <param name="scanSpeed">How hard scans work (<see cref="AgentConfig.ScanSpeed"/>); null: ask.</param>
		/// <param name="openPage">Open the review page once the first scan starts (the page itself runs the Store version's setup).</param>
		/// <param name="removeGitHubCopy">The Store version: remove a copy installed from GitHub (<see cref="RemoveGitHubCopy"/>).</param>
		/// <param name="gpu">The graphics card for GPU work on a PC with more than one: its number as <see cref="AskGpu"/> lists them, or its name. Null: ask.</param>
		/// <param name="keepSettings">
		/// An update (<see cref="SelfUpdate"/>): where the AI runs, when scans run and the graphics card stay as settings.json
		/// has them, unless <paramref name="device"/>, <paramref name="onDemand"/> or <paramref name="gpu"/> say otherwise.
		/// Without it, --yes would move a processor's AI to the graphics card, and reset a schedule of one's own.
		/// </param>
		/// <returns>0 once installed (or for a dry run); otherwise not 0, with the reason on stderr.</returns>
		public static async Task<int> InstallAsync(bool dryRun, bool assumeYes, AiDevice? device, CancellationToken ct, bool? onDemand = null, IReadOnlyList<string>? reuseFrom = null,
			string? scanSpeed = null, bool openPage = true, bool removeGitHubCopy = false, string? gpu = null, bool keepSettings = false) {
			// A development build installs the installed copy: its settings, tasks and folders, not its own.
			AgentPaths.ActAsInstalled();
			try {
				if (keepSettings && File.Exists(AgentPaths.Config)) {
					var kept = Kept(AgentConfig.Load());
					device ??= kept.Device;
					onDemand ??= kept.OnDemand;
					gpu ??= kept.Gpu;
				}
				else keepSettings = false;
				// The installed copy's own setup, run by hand ("hei install"): Heiward was here. One run by another copy's setup
				// (an update's) leaves starting it again to that setup, which knows whether it was.
				startAgainOnFailure = !dryRun && StartsAgainOnFailure(RunningInstalled, StorePackage.IsPackaged, Environment.GetEnvironmentVariable(FromSetup) == "1", wasHere: false);
				return await InstallStepsAsync(dryRun, assumeYes, device, ct, onDemand, reuseFrom, scanSpeed, openPage, removeGitHubCopy, gpu, keepSettings);
			}
			catch (Exception e) when (e is not OperationCanceledException) {
				AgentPaths.AppendLog("install failed: " + e);
				Console.Error.WriteLine($"Heiward couldn't finish installing: {e.Message}");
				if (startAgainOnFailure) StartAgainAfterFailure();
				return 1;
			}
		}

		/// <summary>Set for the setup another copy's setup runs (an update's second half, from the installed copy): it isn't the one that knows whether Heiward was here.</summary>
		const string FromSetup = "HEIWARD_FROM_SETUP";

		/// <summary>Whether a failed install starts the installed copy again (<see cref="StartAgainAfterFailure"/>): set once it's known Heiward was here.</summary>
		static bool startAgainOnFailure;

		/// <summary>
		/// Whether a failed install starts the copy that was installed again: an update (<paramref name="wasHere"/>, the exe there
		/// before this copy replaced it), or the installed copy's own setup run by hand. Never the Store version's (the Store
		/// keeps it), nor the second half of an update, whose first half does it.
		/// </summary>
		internal static bool StartsAgainOnFailure(bool runningInstalled, bool packaged, bool fromSetup, bool wasHere) =>
			!packaged && (wasHere || runningInstalled && !fromSetup);

		/// <summary>
		/// A failed install, of a copy that was running here, must never leave Heiward down: the installed exe (the one that was
		/// there when the copy over it failed, or the new one when a later step did) has its review page started again, unless
		/// it's up. The page runs the scans as before. Said in the log and the window.
		/// </summary>
		static void StartAgainAfterFailure() {
			if (StorePackage.IsPackaged || !File.Exists(InstalledExe)) return;
			try {
				int port = ReviewServer.OwnPort(File.Exists(AgentPaths.Config) ? AgentConfig.Load() : new AgentConfig());
				if (ReviewServer.IsUpAsync(port).GetAwaiter().GetResult()) return;
				string version = GitHubCopyVersion() is { Length: > 0 } v ? v : "as it was";
				StartDetached("serve", "--no-browser");
				AgentPaths.AppendLog($"install: started Heiward {version} again, so the failed install doesn't leave it down");
				Console.Error.WriteLine($"Heiward {version} is running again.");
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) {
				AgentPaths.AppendLog("install: Heiward couldn't be started again after the failed install: " + e.Message);
			}
		}

		/// <summary>
		/// What an update keeps from settings.json: the GPU or the processor when the AI was set there (null, Auto: the NPU
		/// where there is one, else asked); scans only on demand or not (null: no scheduled scans' question to answer); and
		/// the graphics card, "default" for Windows' default.
		/// </summary>
		internal static (AiDevice? Device, bool? OnDemand, string Gpu) Kept(AgentConfig cfg) => (
			cfg.AiDevice.ToLowerInvariant() switch { "gpu" => AiDevice.Gpu, "cpu" => AiDevice.Cpu, _ => null },
			cfg.ScanEveryMinutes == 0,
			cfg.Gpu.Length > 0 ? cfg.Gpu : "default");

		static async Task<int> InstallStepsAsync(bool dryRun, bool assumeYes, AiDevice? device, CancellationToken ct, bool? onDemand, IReadOnlyList<string>? reuseFrom,
			string? scanSpeed, bool openPage, bool removeGitHubCopy, string? gpu, bool keepSettings) {
			void Step(string s) => Console.WriteLine((dryRun ? "[dry run] " : "") + s);
			Console.WriteLine($"{DisplayName} setup");
			if (StorePackage.InPackageFolder && !StorePackage.IsPackaged) {
				Console.WriteLine("This is the Microsoft Store version, started by its path: open Heiward from the Start menu, or run \"hei\".");
				return 1;
			}
			// Castellan keeps the copy from GitHub (CastellanCopy): the Store version removes none of it, and its tasks,
			// which have the same names, never replace that copy's.
			if (CastellanCopy.StoreStandsAside) {
				Console.WriteLine(CastellanCopy.Refusal);
				AgentPaths.AppendLog("install: the Microsoft Store version isn't set up, because Castellan keeps Heiward on this PC");
				return 1;
			}
			// The Store installs the package built for the PC.
			if (!StorePackage.IsPackaged && !WrongBuildConfirmed(assumeYes)) {
				Console.WriteLine("Nothing installed.");
				return 3;
			}
			// The graphics cards, and --gpu checked against them before anything is downloaded.
			IReadOnlyList<GpuAdapter> gpus = GpuAdapters.List();
			string? gpuKey = null;
			if (gpu != null) {
				gpuKey = GpuArgument(gpu, gpus);
				// An update whose card has gone: Windows' default, rather than no update.
				if (gpuKey == null && keepSettings) gpuKey = "";
				if (gpuKey == null) {
					Console.WriteLine($"  No graphics card \"{gpu}\" on this PC." + (gpus.Count == 0 ? "" : " It has:"));
					for (int i = 0; i < gpus.Count; i++) Console.WriteLine($"    {i + 1}. {gpus[i].Key}");
					Console.WriteLine("Nothing installed.");
					return 3;
				}
			}

			if (!RunningInstalled) {
				Step($"Copy {CurrentExe} -> {InstalledExe}");
				if (!dryRun) {
					Directory.CreateDirectory(InstallDir);
					// An update: whatever fails from here on, the copy that was running is started again.
					if (File.Exists(InstalledExe)) startAgainOnFailure = StartsAgainOnFailure(false, StorePackage.IsPackaged, false, wasHere: true);
					await StopRunningAgentsAsync(ct);
					CopyOver(CurrentExe, InstalledExe, () => StopProcessesIn(InstallDir, "hei", TimeSpan.FromSeconds(5), line => AgentPaths.AppendLog("install: " + line)), CopyWait,
						AgentPaths.AppendLog);
					// Continue from the installed copy, so the downloads land next to it (its folder is
					// VDF's state folder) and everything it registers points at it.
					var psi = new ProcessStartInfo(InstalledExe) { UseShellExecute = false };
					psi.Environment[FromSetup] = "1";
					foreach (string a in Environment.GetCommandLineArgs().Skip(1)) psi.ArgumentList.Add(a);
					if (!psi.ArgumentList.Contains("install")) psi.ArgumentList.Insert(0, "install");
					// The installed copy starts empty: it can copy what the folder it came from already has.
					psi.ArgumentList.Add("--reuse-from");
					psi.ArgumentList.Add(Path.GetDirectoryName(Path.GetFullPath(CurrentExe))!);
					// Unattended (--yes, or run by a script or another program): its input is closed, so no question can
					// wait for an answer, and without a window here it gets none either. Its output is this one's.
					bool windowless = GetConsoleWindow() == IntPtr.Zero;
					if (assumeYes || windowless || Console.IsInputRedirected) {
						psi.RedirectStandardInput = true;
						psi.CreateNoWindow = windowless;
					}
					using var p = Process.Start(psi)!;
					if (psi.RedirectStandardInput) p.StandardInput.Close();
					await p.WaitForExitAsync(ct);
					if (p.ExitCode != 0 && startAgainOnFailure) {
						AgentPaths.AppendLog($"install: the installed copy's setup ended with {p.ExitCode}");
						StartAgainAfterFailure();
					}
					return p.ExitCode;
				}
			}

			// Prerequisites: copied from a copy that already has them, else downloaded. No admin rights needed.
			bool arm64 = RuntimeInformation.OSArchitecture == Architecture.Arm64;
			// The Store version brings FFmpeg along, and can copy the rest from a GitHub copy's folder.
			var sources = StorePackage.IsPackaged ? ComponentReuse.Sources((reuseFrom ?? Array.Empty<string>()).Append(InstallDir), CoreUtils.StateFolder)
				: ComponentReuse.Sources(RunningInstalled ? reuseFrom : (reuseFrom ?? Array.Empty<string>()).Append(Path.GetDirectoryName(Path.GetFullPath(CurrentExe))!), InstallDir);
			Step("Prerequisites: FFmpeg, ONNX Runtime + DINOv2 model" + (NpuComponents.IsSupportedPlatform ? $", {NpuComponents.NpuName} pack" : "") +
				(dryRun && !RunningInstalled ? $", in {InstallDir}" : ""));
			await EnsurePrerequisitesAsync(sources, dryRun, ct, RunningInstalled ? null : InstallDir);

			bool npu = device is null or AiDevice.Auto or AiDevice.Npu && (!dryRun ? NpuComponents.WillUseNpu(AiDevice.Auto) : NpuComponents.IsSupportedPlatform);
			Step(npu ? $"NPU found: AI matching runs on the {NpuComponents.NpuName}."
				: device is AiDevice.Gpu or AiDevice.Cpu && NpuComponents.IsSupportedPlatform ? $"AI matching set to the {device.Value.ToString().ToUpperInvariant()}, although this PC has a {NpuComponents.NpuName}."
				: NpuHardware.Vendor == NpuVendor.None ? $"No NPU on this PC ({(arm64 ? "ARM64" : RuntimeInformation.OSArchitecture.ToString())})."
				: NpuComponents.IsSupportedPlatform ? $"The {NpuComponents.NpuName} could not run the model here."
				: $"This build does not support this PC's NPU yet ({NpuHardware.Name}).");
			var cfg = File.Exists(AgentPaths.Config) ? AgentConfig.Load() : new AgentConfig();
			// An update on the GPU or the processor keeps its schedule; one that loses its NPU gets the GPU's and CPU's. Auto
			// on a PC with no NPU this build drives was on them already (its graphics card couldn't be used at install).
			bool keepSchedule = keepSettings && (cfg.AiDevice.ToLowerInvariant() is "gpu" or "cpu"
				|| cfg.AiDevice.Equals("auto", StringComparison.OrdinalIgnoreCase) && !npu && !NpuComponents.IsSupportedPlatform);
			cfg.AiDevice = "auto";
			bool cardUnusable = false;
			// With more than one graphics card, which one does the GPU work: asked once, before the GPU check, which runs on it.
			bool gpuPicked = false;
			void PickGpu(bool forAi) {
				if (gpuPicked) return;
				gpuPicked = true;
				cfg.Gpu = gpuKey ?? AskGpu(gpus, cfg.Gpu, assumeYes, forAi);
				if (gpus.Count > 1 || cfg.Gpu.Length > 0)
					Step($"Graphics card: {(cfg.Gpu.Length > 0 ? "the " + cfg.Gpu : "Windows' default")}.");
			}
			if (!npu) {
				AiDevice choice = device is AiDevice.Gpu or AiDevice.Cpu ? device.Value : AskDevice(assumeYes);
				if (choice == AiDevice.Auto) {
					Console.WriteLine("Nothing installed.");
					return 3;
				}
				if (choice == AiDevice.Gpu) {
					PickGpu(forAi: true);
					Step("GPU pack: ONNX Runtime DirectML + DirectML");
					if (dryRun && ComponentReuse.Find(ComponentReuse.GpuPack, sources) is string gpuFrom)
						Console.WriteLine($"  would be copied from {gpuFrom}");
					if (!dryRun) {
						// A process loads one ONNX Runtime, so the GPU check runs in its own process. A card that can't be used on
						// this PC isn't the copy's fault: the copy stays, as a download would only meet the same card.
						GpuProbe found = GpuProbe.Failed;
						string? from = GpuComponents.IsInstalled ? null : await ComponentReuse.TryCopyAsync(ComponentReuse.GpuPack, sources, CoreUtils.StateFolder,
							async () => GpuComponents.IsInstalled && (found = await GpuCheck.ProbeAsync(cfg.Gpu, null, ct)) != GpuProbe.Failed);
						if (from != null)
							Console.WriteLine($"  copied from {from}");
						else {
							Console.WriteLine("  downloading (~215 MB)...");
							await GpuComponents.DownloadAsync(null, ct);
							found = await GpuCheck.ProbeAsync(cfg.Gpu, null, ct);
						}
						if (found == GpuProbe.Unusable) {
							Console.WriteLine("  This PC's graphics card can't be used here: AI matching runs on the processor, and the card is checked again after a driver update or a restart.");
							choice = AiDevice.Cpu;
							cardUnusable = true;
						}
						else if (found == GpuProbe.Failed) {
							Console.WriteLine("  The GPU could not run the model here; using the CPU instead.");
							choice = AiDevice.Cpu;
						}
					}
				}
				// A card that can't be used on this PC leaves AI matching on Auto: on the processor until a scan's check finds
				// the card works, after a driver update or a restart (GpuCheck), rather than on the processor for good.
				cfg.AiDevice = cardUnusable ? "auto" : choice == AiDevice.Gpu ? "gpu" : "cpu";
				// An update keeps a schedule of one's own: battery and interval as they were, unless they were on demand.
				if (!keepSchedule || cfg.ScanEveryMinutes == 0 || onDemand == true) {
					cfg.ScanOnBattery = false;
					// Without an NPU a scan costs real power: every 6 hours on AC power, or only on demand.
					cfg.ScanEveryMinutes = (onDemand ?? AskOnDemand(assumeYes)) ? 0 : GpuCpuScanMinutes;
				}
				Step($"AI matching runs on the {(choice == AiDevice.Gpu ? "GPU (DirectML)" : "CPU")}.");
			}
			else if (onDemand == true) {
				cfg.ScanEveryMinutes = 0;
			}
			// On the NPU or the CPU, the graphics card still decodes videos and iPhone photos.
			PickGpu(forAi: false);
			cfg.ScanSpeed = scanSpeed ?? AskSpeed(assumeYes, cfg.ScanSpeed);
			Step($"Settings: {AgentPaths.Config} ({Scheduler.Describe(cfg)}, {SpeedText(cfg)}; {(cfg.ScanAllDrives ? "every fixed drive, minus system, app and game folders" : "folders: " + string.Join("; ", cfg.Folders))})");
			// A new install scans nothing until the person says so on the page (FirstScanWait); an update scans as before.
			bool firstScanWaits = FirstScanWait.ForInstall(keepSettings, FirstRound.Done());
			// Read before this install records its own version (Apps & Features, the Store's setup.txt).
			string? replaces = Replaces() ?? (keepSettings ? "" : null);
			// A new install's page opens its tour by itself, once (PageTour); an update leaves it as the tour's end did.
			bool tourDue = PageTour.ForInstall(replaces, firstScanWaits);
			if (firstScanWaits) Step("First scan: waits until you press Scan now on the review page, or choose there to let it scan by itself");
			if (!dryRun) {
				cfg.Save();
				if (firstScanWaits) FirstScanWait.Begin();
				// Before the Store version's setup.txt, which ends its setup: the page's next poll has it.
				if (tourDue) PageTour.Begin();
				// What the install found, for the review page's badge until the first scan says otherwise.
				AiStatus.Record(cfg, npu ? "NPU" : cfg.AiDevice == "gpu" ? "GPU" : "CPU", "install");
			}

			// After the prerequisites, which may have been copied from its folder; before the tasks, which have its tasks' names.
			if (removeGitHubCopy && StorePackage.IsPackaged && Directory.Exists(InstallDir)) {
				Step($"Remove the copy from GitHub: {InstallDir}, its shortcuts, its notification name and its Apps & Features entry");
				if (!dryRun) RemoveGitHubCopy();
			}

			bool fromStore = StorePackage.IsPackaged;
			string atSignIn = fromStore ? $"'{Scheduler.OpenTask}' at sign-in" : $"Startup apps: {Startup.LauncherExe} at sign-in (HKCU\\{Startup.RunKey})";
			Step(cfg.ScanEveryMinutes > 0
				? $"Task Scheduler: '{Scheduler.ScanTask}' {Scheduler.Describe(cfg)}; {atSignIn}"
				: $"Task Scheduler: no scan task (scans run when you press Scan now); {atSignIn}");
			if (dryRun) {
				if (cfg.ScanEveryMinutes > 0) Console.WriteLine(Scheduler.ScanXml(cfg, TaskExe, fromStore));
				Console.WriteLine(fromStore ? Scheduler.OpenXml(TaskExe, cfg.OpenPageAtSignIn, fromStore) : Startup.Command(Startup.LauncherExe, cfg.OpenPageAtSignIn));
			}
			else if (RegisterTasks(cfg) is string why) throw new InvalidOperationException(why);

			if (fromStore) {
				Step("Start menu, notifications and Apps & Features: the Store package's own");
				if (!dryRun) AgentPaths.WriteAtomic(AgentPaths.StoreSetUp, DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
			}
			else {
				Step($"Start menu and desktop: {StartMenuShortcut}, {DesktopShortcut} (open the review page)");
				if (!dryRun) {
					CreateShortcut(StartMenuShortcut);
					CreateShortcut(DesktopShortcut);
				}
				Step($"Notifications: shown as {DisplayName}, with its icon (HKCU\\{Toast.AppIdKey})");
				if (!dryRun) Toast.Register(DisplayName, WriteIconPng());
				Step($"Apps & Features entry: HKCU\\{UninstallKey}");
				if (!dryRun) RegisterUninstall();
				Step($"heiward: links start the review page (its \"Start Heiward\" button): HKCU\\{ProtocolKey}");
				if (!dryRun) RegisterProtocol();
				Step($"License and notices: {string.Join(", ", LicenseTexts.All)} in {InstallDir}");
				if (!dryRun) {
					// Also on About; one missing here is no reason to fail an install or an update.
					try { LicenseTexts.WriteBeside(InstallDir); }
					catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) {
						AgentPaths.AppendLog("install: the license and notices weren't written beside hei.exe: " + e.Message);
					}
				}
			}

			if (dryRun) return 0;
			// Opening another copy's page would show that copy's report as this one's.
			bool pageFree = fromStore || await MakeWayForPageAsync(cfg.Port, ct);
			if (!pageFree) openPage = false;
			bool onDemandOnly = cfg.ScanEveryMinutes <= 0;
			Console.WriteLine();
			foreach (string line in DoneWords(onDemandOnly, firstScanWaits, openPage, replaces, SelfUpdate.Current)) Console.WriteLine(line);
			foreach (string[] args in AfterInstall(openPage, pageFree, onDemandOnly, firstScanWaits)) StartDetached(args);
			return 0;
		}

		/// <summary>
		/// What the install starts once it's done, each a command line for <see cref="StartDetached"/>. Scheduled scans:
		/// the first scan, which waits its turn among the manor's agents' first rounds (FirstRound), where there is a manor,
		/// and the page (the scan's <c>--open</c> opens it). Scans only on demand: the page alone, and no scan until the
		/// person presses Scan now; an update with that choice doesn't scan either. A new install's first scan waits for
		/// the person in the same way (<see cref="FirstScanWait"/>): the page alone, until they press Scan now or let it
		/// scan by itself.
		/// </summary>
		/// <param name="openPage">Open the review page in the browser.</param>
		/// <param name="pageFree">No other copy's page holds the port: this one's page can start.</param>
		/// <param name="onDemandOnly">No scheduled scans (<see cref="AgentConfig.ScanEveryMinutes"/> 0).</param>
		/// <param name="firstScanWaits">A new install: its first scan waits for the person (<see cref="FirstScanWait.ForInstall"/>).</param>
		internal static List<string[]> AfterInstall(bool openPage, bool pageFree, bool onDemandOnly, bool firstScanWaits = false) {
			var starts = new List<string[]>();
			if (onDemandOnly || firstScanWaits) {
				if (openPage) starts.Add(["open"]);
				else if (pageFree) starts.Add(["serve", "--no-browser"]);
				return starts;
			}
			if (openPage) starts.Add(["scan", "--open", "--wait-turn"]);
			else {
				// The page stays up, browser or not: an update (which stopped the old copy's) or an unattended install
				// mustn't leave Heiward without one until the next sign-in.
				if (pageFree) starts.Add(["serve", "--no-browser"]);
				starts.Add(["scan", "--wait-turn"]);
			}
			return starts;
		}

		/// <summary>
		/// What the install says once it's done: what it did, then what happens next. A new install is "Installed"; one that
		/// replaced a copy (<see cref="Replaces"/>) says "Updated from 1.9.101 to 1.9.104", or "Updated to 1.9.104" when the
		/// copy's version isn't known, and its scan is no first scan. Manor shows these lines in its Updates box.
		/// </summary>
		/// <param name="replaces">The version of the copy this install replaced, "" when it isn't known; null for a new install.</param>
		/// <param name="version">This copy's version.</param>
		internal static string[] DoneWords(bool onDemandOnly, bool firstScanWaits, bool openPage, string? replaces, string version) {
			const string NothingDeleted = "Nothing is ever deleted unless you choose it on the page.";
			string next = onDemandOnly
				? openPage ? "Scans run when you press Scan now on the review page, which opens in your browser." : "Scans run when you press Scan now on the review page."
				: firstScanWaits
					? openPage ? "The review page opens in your browser: the first scan starts when you press Scan now there, or let it scan by itself." : "The first scan starts when you press Scan now on the review page, or let it scan by itself there."
				: replaces == null
					? openPage ? "The first scan starts now; the review page opens in your browser and shows its progress." : "The first scan starts now."
				: openPage ? "A scan starts now; it only looks at new files. The review page opens in your browser and shows its progress." : "A scan starts now; it only looks at new files.";
			if (replaces == null) return [$"Installed. {next}", "Later scans only look at new files. " + NothingDeleted];
			int order = Version.TryParse(replaces, out Version? was) && Version.TryParse(version, out Version? now) ? was.CompareTo(now)
				: replaces == version ? 0 : -1;
			string done = replaces.Length == 0 ? $"Updated to {version}."
				: order == 0 ? $"Reinstalled {version}."
				: order > 0 ? $"Went back from {replaces} to {version}."
				: $"Updated from {replaces} to {version}.";
			return [$"{done} {next}", NothingDeleted];
		}

		/// <summary>
		/// The version of the copy an install replaces, read before the install records its own: the GitHub copy's as its
		/// Apps &amp; Features entry has it (every install writes it, and uninstalling removes it), "" for an entry without
		/// one, or the Store version's "" when it was set up before (its package's old version has gone by then). Null: no
		/// copy was installed.
		/// </summary>
		static string? Replaces() {
			if (StorePackage.IsPackaged) return File.Exists(AgentPaths.StoreSetUp) ? "" : null;
			try {
				using RegistryKey? key = Registry.CurrentUser.OpenSubKey(UninstallKey);
				return key == null ? null : (key.GetValue("DisplayVersion") as string)?.Trim() ?? "";
			}
			catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
		}

		/// <summary>
		/// From Settings > Apps (Apps &amp; Features runs <c>hei uninstall</c> under conhost --headless, with no window),
		/// or the command line. Every step goes to heiward.log, which uninstalling keeps. Started in a window of its
		/// own, it says how it went before the window closes: an error stays until Enter, so it can be read (a first
		/// build's uninstall closed at once, and left no trace of why it did nothing). Without one, an error shows in
		/// a message box. From Settings > Apps, Heiward's page asks first, in a window of its own as the setup does
		/// (<see cref="OpenUninstallWindow"/>), and its process uninstalls; <paramref name="noWindow"/> never asks.
		/// </summary>
		public static int Uninstall(bool purge, bool dryRun, bool noWindow = false) {
			// From a development build too, it's the installed copy that goes, with its data; the build's own stays.
			AgentPaths.ActAsInstalled();
			// A console window the user sees: started from a terminal, or by an Apps & Features entry from before 1.9.18.
			// Settings > Apps now runs it under conhost --headless, and its task the same: no window, nothing to wait on.
			bool shown = ConsoleShown();
			bool ownWindow = shown && !Console.IsInputRedirected && !Console.IsOutputRedirected;
			uninstallLog = !dryRun;
			Log($"uninstall started ({AppBuild.Current}, from {Environment.ProcessPath}{(StorePackage.Identity is string id ? $", with the package identity {id}" : "")})");
			try {
				if (!dryRun && StorePackage.Identity != null && !StorePackage.IsPackaged && HandOver(purge)) {
					Console.WriteLine("Uninstalling Heiward in the background.");
					return 0;
				}
				if (!dryRun && !noWindow && !shown && UninstallWindowWanted() && OpenUninstallWindow(purge)) {
					Log("uninstall: Heiward's page asks, in a window of its own");
					return 0;
				}
				int code = UninstallSteps(purge, dryRun);
				Log("uninstall done");
				if (ownWindow && !dryRun) {
					Console.WriteLine();
					Console.WriteLine("Heiward is uninstalled. This window closes in a few seconds.");
					WaitForKey(TimeSpan.FromSeconds(8));
				}
				return code;
			}
			catch (Exception e) {
				Log("uninstall failed: " + e);
				Console.Error.WriteLine();
				Console.Error.WriteLine("Heiward couldn't finish uninstalling: " + e.Message);
				Console.Error.WriteLine("The details are in " + AgentPaths.Log + ". Running uninstall again picks up where it stopped.");
				if (ownWindow) {
					Console.Error.WriteLine("Press Enter to close.");
					Console.ReadLine();
				}
				// Without a window, nobody would read that: Windows' own message box says it instead.
				else if (!shown && !dryRun && !Console.IsOutputRedirected)
					MessageBoxW(IntPtr.Zero, "Heiward couldn't finish uninstalling: " + e.Message + "\n\nThe details are in " + AgentPaths.Log +
						". Uninstalling it again picks up where it stopped.", "Heiward", MessageBoxIconWarning);
				return 1;
			}
		}

		/// <summary>Whether this process has a console window on screen; not under conhost --headless, nor when it has none.</summary>
		static bool ConsoleShown() {
			try {
				IntPtr window = GetConsoleWindow();
				return window != IntPtr.Zero && IsWindowVisible(window);
			}
			catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return true; }
		}

		const uint MessageBoxIconWarning = 0x30;

		[DllImport("user32.dll", CharSet = CharSet.Unicode)]
		static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);

		[DllImport("user32.dll")]
		static extern bool IsWindowVisible(IntPtr window);

		/// <summary>
		/// Settings > Apps starts the uninstall inside its own package's environment (<see cref="StorePackage.Identity"/>),
		/// which keeps registry changes, and those of any program started from here, in that package's view of
		/// HKCU: the Apps &amp; Features entry would look gone to the uninstall and stay in Settings. Task Scheduler
		/// starts its tasks outside any, so a one-time task runs the uninstall again, with no window (<see cref="Scheduler.UninstallXml"/>).
		/// </summary>
		/// <returns>False when Task Scheduler wouldn't: then the uninstall goes ahead here.</returns>
		static bool HandOver(bool purge) {
			// A development build's uninstall hands over to the installed copy's: no task ever runs a development build.
			string exe = DevBuild.Current ? InstalledExe : Environment.ProcessPath ?? InstalledExe;
			if (!File.Exists(exe)) return false;
			try {
				Scheduler.Register(Scheduler.UninstallTask, Scheduler.UninstallXml(exe, purge));
				if (Scheduler.RunNow(Scheduler.UninstallTask)) {
					Log("uninstall: handed over to Task Scheduler");
					return true;
				}
				Log("uninstall: Task Scheduler didn't start the uninstall");
			}
			catch (Exception e) { Log("uninstall: couldn't hand over to Task Scheduler: " + e.Message); }
			return false;
		}

		/// <summary>Uninstall's steps go to heiward.log; not in a dry run, nor once --purge has deleted its folder.</summary>
		static bool uninstallLog;
		static void Log(string line) {
			if (uninstallLog) AgentPaths.AppendLog(line);
		}

		/// <summary>Waits until a key is pressed or the time is up.</summary>
		static void WaitForKey(TimeSpan most) {
			var until = DateTime.UtcNow + most;
			try {
				while (DateTime.UtcNow < until && !Console.KeyAvailable) Thread.Sleep(100);
			}
			catch (InvalidOperationException) { } // no console to read keys from
		}

		/// <param name="said">Each line it says, for the page's Details too (<see cref="UninstallFromPage"/>).</param>
		/// <param name="fromPage">Run by the page's own process: its folders go once that process has stopped.</param>
		static int UninstallSteps(bool purge, bool dryRun, Action<string>? said = null, bool fromPage = false) {
			void Say(string s) {
				Console.WriteLine(s);
				if (s.Length > 0) said?.Invoke(s);
			}
			void Step(string s) {
				Say((dryRun ? "[dry run] " : "") + s);
				Log("uninstall: " + s);
			}
			Step($"Remove tasks '{Scheduler.ScanTask}' and '{Scheduler.OpenTask}', and this account's of their older names" + (StorePackage.IsPackaged ? "" : ", and Heiward from Startup apps"));
			if (!dryRun) {
				Scheduler.RemoveAll(); // the uninstall task's too: what ran this uninstall, if anything did, runs on regardless
				if (!StorePackage.IsPackaged) Startup.Remove();
			}
			// The shortcuts, the notification name, Apps & Features and the folder are a GitHub copy's.
			if (!StorePackage.IsPackaged) {
				Step($"Remove {StartMenuShortcut}, {DesktopShortcut}, the notification name and the Apps & Features entry");
				if (!dryRun) {
					DeleteOwnShortcut(StartMenuShortcut);
					DeleteOwnShortcut(DesktopShortcut);
					Toast.Unregister();
					try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false); }
					catch (Exception e) { Log("uninstall: the Apps & Features entry stays: " + e.Message); }
					try { Registry.CurrentUser.DeleteSubKeyTree(ProtocolKey, throwOnMissingSubKey: false); } catch { }
					StopProcessesIn(InstallDir, "hei", StopWait, line => Log("uninstall: " + line));
					// Anything else still running from the folder (an FFmpeg a scan started) would keep it from going.
					StopProcessesIn(InstallDir, log: line => Log("uninstall: " + line));
				}
			}
			if (purge) {
				Step($"Delete settings, report and caches: {AgentPaths.Home}");
				if (!dryRun) {
					uninstallLog = false; // the log goes with the folder; writing to it would make the folder again
					// The page's process still has files open in it: the folder goes once it has stopped, as the install folder does.
					if (fromPage)
						Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
							DeleteFolderLater(AgentPaths.Home)) { UseShellExecute = false, CreateNoWindow = true });
					else try { Directory.Delete(AgentPaths.Home, recursive: true); } catch { }
				}
			}
			else Say($"Kept settings and the report in {AgentPaths.Home}{(fromPage ? "" : " (add --purge to delete them)")}.");
			if (StorePackage.IsPackaged) {
				if (!dryRun) try { File.Delete(AgentPaths.StoreSetUp); } catch { }
				Say(dryRun ? "" : "Scans are off. To remove Heiward itself: Settings > Apps > Installed apps > Heiward > Uninstall.");
				return 0;
			}
			if (Directory.Exists(InstallDir)) {
				Step($"Delete {InstallDir}");
				// The running exe can't delete itself: a detached cmd deletes the folder once this process has
				// exited. It tries every two seconds for half a minute, while anything else (an antivirus scan,
				// a file still closing) holds a file in it; whatever goes first, goes.
				if (!dryRun)
					Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
						DeleteFolderLater(InstallDir)) { UseShellExecute = false, CreateNoWindow = true });
			}
			Say(dryRun ? "" : "Uninstalled. Files you reviewed stay where they are; recycled ones are in the Recycle Bin.");
			return 0;
		}

		/// <summary>cmd's arguments that delete <paramref name="folder"/>, trying again every two seconds for half a minute.</summary>
		internal static string DeleteFolderLater(string folder) =>
			$"/d /c for /l %i in (1,1,15) do @(if exist \"{folder}\" (ping -n 3 127.0.0.1 >nul & rmdir /s /q \"{folder}\" 2>nul))";

		/// <summary>How long stopping a folder's processes waits for them all to have exited, at most.</summary>
		internal static readonly TimeSpan StopWait = TimeSpan.FromSeconds(30);
		/// <summary>How long an update waits for its review page to close by itself, a scan for another PC saving what it checked (<see cref="Estate.ScanForOthers.Shutdown"/>).</summary>
		internal static readonly TimeSpan PageStopWait = TimeSpan.FromSeconds(45);
		/// <summary>How long the copy over the installed exe is tried again while something still holds it.</summary>
		internal static readonly TimeSpan CopyWait = TimeSpan.FromSeconds(20);

		/// <summary>
		/// Stops every process whose program is in <paramref name="folder"/> (only those named <paramref name="name"/>,
		/// when given), but this one, and waits until none is left, at most <paramref name="within"/> (<see cref="StopWait"/>).
		/// Which they are goes by where their exe is (<see cref="RunningFrom"/>). Each is waited for, a child its parent's
		/// tree already took among them: one still ending holds its exe as long as it runs. One started meanwhile is stopped too.
		/// </summary>
		/// <returns>How many were still running at the end; 0 once all have exited.</returns>
		internal static int StopProcessesIn(string folder, string? name = null, TimeSpan? within = null, Action<string>? log = null) {
			var timer = Stopwatch.StartNew();
			TimeSpan most = within ?? StopWait;
			var told = new HashSet<int>();
			while (true) {
				Process[] running = name == null ? Process.GetProcesses() : Process.GetProcessesByName(name);
				try {
					var byId = running.ToDictionary(p => p.Id);
					var ours = RunningFrom(running.Select(p => (p.Id, ImagePathOrNull(p))), folder, Environment.ProcessId).ToList();
					if (ours.Count == 0) return 0;
					foreach (var (id, exe) in ours) {
						if (told.Add(id)) log?.Invoke($"stopping {Path.GetFileName(exe)} ({id})");
						// One that's ending already (its parent's tree was stopped first) can't be stopped again: it's waited for below.
						try { byId[id].Kill(entireProcessTree: true); }
						catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
					}
					int left = 0;
					foreach (var (id, _) in ours) {
						int ms = (int)Math.Max(0, (most - timer.Elapsed).TotalMilliseconds);
						try { if (!byId[id].WaitForExit(ms)) left++; }
						catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
					}
					if (timer.Elapsed >= most) {
						if (left > 0) log?.Invoke($"{left} of them still running after {most.TotalSeconds:N0} s");
						return left;
					}
				}
				finally {
					foreach (Process p in running) p.Dispose();
				}
			}
		}

		/// <summary>
		/// Copies the new exe over the installed one. An exe just let go can stay held a moment (a process still ending, the
		/// antivirus reading it): while Windows says another process uses it, the copy is tried again for <paramref name="within"/>,
		/// <paramref name="stopAgain"/> between tries (a process started meanwhile). Any other failure is thrown at once.
		/// </summary>
		internal static void CopyOver(string from, string to, Action stopAgain, TimeSpan within, Action<string>? log = null) {
			var timer = Stopwatch.StartNew();
			for (int tries = 1; ; tries++) {
				try {
					File.Copy(from, to, overwrite: true);
					if (tries > 1) log?.Invoke($"install: {Path.GetFileName(to)} copied on try {tries}, {timer.Elapsed.TotalSeconds:N1} s after the first");
					return;
				}
				catch (IOException e) when (InUse(e) && timer.Elapsed < within) {
					if (tries == 1) log?.Invoke($"install: {Path.GetFileName(to)} is still in use ({e.Message.Trim()}), so the copy is tried again");
					stopAgain();
					Thread.Sleep(500);
				}
			}
		}

		/// <summary>Windows' "used by another process" (a sharing violation) or a lock on part of the file: what goes once the holder lets go.</summary>
		internal static bool InUse(IOException e) => (e.HResult & 0xFFFF) is 32 or 33;

		/// <summary>
		/// The processes in <paramref name="processes"/> (id, exe) whose exe is in <paramref name="folder"/>, or a folder
		/// inside it, but <paramref name="self"/>. One whose exe can't be read (null) isn't: it can't be shown to be the
		/// installed copy's.
		/// </summary>
		internal static IEnumerable<(int Id, string Exe)> RunningFrom(IEnumerable<(int Id, string? Exe)> processes, string folder, int self) {
			// Windows names a process's exe by its real path: the folder is matched as written and as it really is (through a
			// junction or a drive mounted in a folder), or a copy run through one would be missed, and its exe still held.
			string real = RealPath.Of(folder);
			foreach (var (id, exe) in processes)
				if (id != self && (RunsFrom(exe, folder) || RunsFrom(exe, real))) yield return (id, exe!);
		}

		/// <summary>True when <paramref name="exe"/> is in <paramref name="folder"/>, or a folder inside it.</summary>
		internal static bool RunsFrom(string? exe, string folder) {
			if (string.IsNullOrEmpty(exe)) return false;
			try {
				string inside = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
				return Path.GetFullPath(exe).StartsWith(inside, StringComparison.OrdinalIgnoreCase);
			}
			catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
		}

		/// <summary>
		/// The scan task (when <see cref="AgentConfig.ScanEveryMinutes"/> asks for one) and the sign-in task, for
		/// the installed copy or the Store version. Also the review page's "Turn scheduled scans back on", after
		/// someone deleted or disabled them in Task Scheduler.
		/// </summary>
		/// <returns>Why they can't be registered, or null.</returns>
		public static string? RegisterTasks(AgentConfig cfg) {
			// The tasks are the installed copy's, with its settings: a development build's own aren't those.
			if (DevBuild.Current) return "A development build has no scheduled scans: build a release and install it to try them.";
			// A copy run from Downloads has nothing a task could run once it's gone: install it first.
			if (!StorePackage.IsPackaged && !File.Exists(InstalledExe)) return "Heiward isn't installed on this PC: run the downloaded Heiward once to install it.";
			bool fromStore = StorePackage.IsPackaged;
			if (cfg.ScanEveryMinutes > 0) Scheduler.Register(Scheduler.ScanTask, Scheduler.ScanXml(cfg, TaskExe, fromStore));
			else Scheduler.Remove(Scheduler.ScanTask);
			// Always: it's what brings the page back after a restart. The setting decides only whether the browser opens.
			// The copy from GitHub's is in Windows' Startup apps, where it can be seen and turned off; the Store version's a task.
			if (fromStore) Scheduler.Register(Scheduler.OpenTask, Scheduler.OpenXml(TaskExe, cfg.OpenPageAtSignIn, fromStore));
			else Startup.Register(cfg.OpenPageAtSignIn);
			// Once this account's are there under their own names: its tasks of older names go, never another account's.
			Scheduler.DropOld();
			Scheduler.Forget();
			return null;
		}

		/// <summary>
		/// The Store version's tasks keep an older Heiward's names (<see cref="Scheduler.OldNames"/>) until they're registered
		/// again: the Store updates it without its install. Its page moves them once it's up (<see cref="RegisterTasks"/>),
		/// unless a scan is running, which moving would end: then at the page's next start. Once moved, its sign-in task is
		/// there under its own name, and this asks Task Scheduler that alone. The copy from GitHub's move as it updates, by its install.
		/// </summary>
		public static void MoveStoreTasks(AgentConfig cfg, bool scanning) {
			// Not while it stands aside for Castellan's copy, whose tasks those names are now.
			if (!StorePackage.IsPackaged || DevBuild.Current || scanning || !File.Exists(AgentPaths.StoreSetUp) || CastellanCopy.StoreStandsAside) return;
			try {
				if (Scheduler.Exists(Scheduler.OpenTask) || !Scheduler.HasOld()) return;
				if (RegisterTasks(cfg) is string why) AgentPaths.AppendLog("the tasks keep their older names: " + why);
			}
			catch (Exception e) { AgentPaths.AppendLog("the tasks keep their older names for now: " + e.Message); }
		}

		/// <summary>
		/// True unless this is the Intel/AMD build on an Arm PC and the user declines. That build runs there,
		/// emulated, but slower and without the NPU; the Arm64 download is the one for the PC.
		/// </summary>
		static bool WrongBuildConfirmed(bool assumeYes) {
			if (RuntimeInformation.OSArchitecture != Architecture.Arm64 || RuntimeInformation.ProcessArchitecture == Architecture.Arm64) return true;
			Console.WriteLine("  This is the Intel/AMD build, and this PC has an Arm processor. It would run emulated: slower,");
			Console.WriteLine("  and without the NPU. The Arm64 download (Heiward-...-arm64.exe) is the one for this PC.");
			if (assumeYes || Console.IsInputRedirected) return true;
			Console.Write("  Install this build anyway? [y/N]: ");
			return (Console.ReadLine()?.Trim().ToLowerInvariant() ?? "").StartsWith('y');
		}

		/// <summary>GPU or CPU for a PC without an NPU; Auto means "cancel". --yes (and no console) picks the GPU.</summary>
		static AiDevice AskDevice(bool assumeYes) {
			if (assumeYes || Console.IsInputRedirected) return AiDevice.Gpu; // nobody to ask: no question either
			Console.WriteLine("  The AI step can run on your graphics card or on the processor:");
			Console.WriteLine("    [G] GPU (recommended if you have a graphics card; any DirectX 12 GPU): fast and light on power");
			Console.WriteLine("    [C] CPU: works everywhere, uses more power");
			Console.WriteLine("    [N] Don't install");
			Console.Write("  Your choice [G/c/n]: ");
			string answer = Console.ReadLine()?.Trim().ToLowerInvariant() ?? "";
			return answer.StartsWith('n') ? AiDevice.Auto : answer.StartsWith('c') ? AiDevice.Cpu : AiDevice.Gpu;
		}

		/// <summary>
		/// With more than one graphics card, which one does the GPU work: its <see cref="GpuAdapter.Key"/>. Suggested: the one
		/// <paramref name="current"/> names, else the one with the most memory of its own, which --yes (and no console) takes.
		/// One card or none: "", Windows' default.
		/// </summary>
		/// <param name="forAi">The AI runs on the graphics card too, not only the decoding.</param>
		internal static string AskGpu(IReadOnlyList<GpuAdapter> gpus, string? current, bool assumeYes, bool forAi) {
			if (gpus.Count < 2) return "";
			GpuAdapter recommended = GpuAdapters.Recommended(gpus)!;
			GpuAdapter suggested = GpuAdapters.Find(current, gpus) ?? recommended;
			if (assumeYes || Console.IsInputRedirected) return suggested.Key;
			Console.WriteLine($"  This PC has {gpus.Count} graphics cards. Which should Heiward use {(forAi ? "for AI matching, and " : "")}to decode videos and iPhone photos?");
			for (int i = 0; i < gpus.Count; i++)
				Console.WriteLine($"    [{i + 1}] {GpuText(gpus[i])}{(gpus[i] == recommended ? " (recommended)" : "")}");
			Console.WriteLine("  You can choose another one later, in Settings on the review page.");
			int number = gpus.ToList().IndexOf(suggested) + 1;
			Console.Write($"  Your choice [{number}]: ");
			string answer = Console.ReadLine()?.Trim() ?? "";
			return int.TryParse(answer, out int n) && n >= 1 && n <= gpus.Count ? gpus[n - 1].Key : suggested.Key;
		}

		/// <summary>"NVIDIA GeForce RTX 4070, 12 GB of its own memory", or "..., shares the PC's memory" for a graphics chip.</summary>
		internal static string GpuText(GpuAdapter gpu) =>
			gpu.Key + (gpu.DedicatedMemory >= 512UL << 20 ? $", {Format.Bytes((long)gpu.DedicatedMemory)} of its own memory" : ", shares the PC's memory");

		/// <summary>
		/// install --gpu: a card's number as <see cref="AskGpu"/> lists them, or its name (<see cref="GpuAdapter.Key"/>, any case);
		/// "default" for Windows' default (""). Null when this PC has no such card.
		/// </summary>
		internal static string? GpuArgument(string value, IReadOnlyList<GpuAdapter> gpus) {
			value = value.Trim();
			if (value.Equals("default", StringComparison.OrdinalIgnoreCase)) return "";
			if (int.TryParse(value, out int n)) return n >= 1 && n <= gpus.Count ? gpus[n - 1].Key : null;
			return GpuAdapters.Find(value, gpus)?.Key;
		}

		/// <summary>Without an NPU: scheduled scans every 6 hours, or only on demand. --yes picks the schedule.</summary>
		static bool AskOnDemand(bool assumeYes) {
			if (assumeYes || Console.IsInputRedirected) return false;
			Console.WriteLine("  When should it look for new duplicates?");
			Console.WriteLine("    [S] Every 6 hours, only on AC power, in Windows' efficiency mode (recommended)");
			Console.WriteLine("    [D] Only when I press \"Scan now\" on the review page");
			Console.Write("  Your choice [S/d]: ");
			return (Console.ReadLine()?.Trim().ToLowerInvariant() ?? "").StartsWith('d');
		}

		/// <summary>How hard scans work: in the background, or at full speed. --yes keeps what settings.json has.</summary>
		static string AskSpeed(bool assumeYes, string current) {
			if (assumeYes || Console.IsInputRedirected) return current;
			Console.WriteLine("  How hard should scans work?");
			Console.WriteLine("    [B] In the background: low power, in Windows' efficiency mode, and on the NPU where there is one. Slower (recommended)");
			Console.WriteLine("    [F] At full speed: as many cores as it takes, at normal priority, to finish as fast as possible");
			Console.Write("  Your choice [B/f]: ");
			return (Console.ReadLine()?.Trim().ToLowerInvariant() ?? "").StartsWith('f') ? "full" : "background";
		}

		static string SpeedText(AgentConfig cfg) =>
			cfg.AlwaysFullSpeed ? "at full speed" : cfg.AlwaysInBackground ? "in the background" : "at full speed when you're here";

		/// <summary>
		/// FFmpeg, ONNX Runtime and the model, and the pack for the PC's NPU, next to this exe: each copied
		/// from one of <paramref name="sources"/> when a copy there passes the same check (see
		/// <see cref="ComponentReuse"/>), otherwise downloaded. Downloads are SHA-256 pinned. Shared by
		/// install and setup.
		/// </summary>
		/// <param name="dryRunTarget">A dry run's folder they'd go to, when that isn't this exe's (the installed copy's).</param>
		internal static async Task EnsurePrerequisitesAsync(IReadOnlyList<string> sources, bool dryRun, CancellationToken ct, string? dryRunTarget = null) {
			if (dryRun) {
				var parts = new List<ComponentReuse.Part> { ComponentReuse.AiRuntime };
				// The Store version brings FFmpeg along.
				if (!File.Exists(Path.Combine(dryRunTarget ?? CoreUtils.CurrentFolder, "bin", "ffmpeg.exe"))) parts.Insert(0, ComponentReuse.Ffmpeg);
				if (NpuComponents.IsSupportedPlatform) parts.Add(ComponentReuse.NpuPack);
				foreach (var part in parts)
					Console.WriteLine(ComponentReuse.Find(part, sources) is string from ? $"  {Capital(part.Name)}: would be copied from {from}" : $"  {Capital(part.Name)}: would be downloaded, unless already here");
				return;
			}

			string ffmpegHere = Path.Combine(CoreUtils.CurrentFolder, "bin", "ffmpeg.exe");
			// Where Smart App Control is on, an FFmpeg no one signed doesn't start (Heiward's before 1.9.69, BtbN's): the
			// signed one replaces it, and a copy is taken only from a signed one, with no notice from a blocked try.
			bool sac = SmartAppControlOn();
			bool blocked = sac && File.Exists(ffmpegHere) && !Signed(ffmpegHere);
			if (File.Exists(ffmpegHere) && !blocked) { /* already here */ }
			else if (await ComponentReuse.TryCopyAsync(ComponentReuse.Ffmpeg, sac ? sources.Where(s => Signed(Path.Combine(s, "bin", "ffmpeg.exe"))) : sources, CoreUtils.CurrentFolder,
				() => Task.FromResult(Starts(ffmpegHere) && Starts(Path.Combine(CoreUtils.CurrentFolder, "bin", "ffprobe.exe")))) is string ffFrom)
				Console.WriteLine($"  FFmpeg: copied from {ffFrom}");
			else if (blocked) {
				try { Console.WriteLine($"  FFmpeg, signed for Smart App Control -> {await FfmpegDownloader.DownloadAndInstallAsync(null, ct)}"); }
				catch (Exception e) when (e is not OperationCanceledException) {
					// The rest of the install goes on: scans that need FFmpeg say so on the page, and the next update tries again.
					Console.WriteLine($"  FFmpeg: Smart App Control blocks the one here, and the signed one couldn't replace it yet: {e.Message}");
				}
			}
			else if (FFToolsUtils.GetPath(FFToolsUtils.FFTool.FFmpeg) == null || FFToolsUtils.GetPath(FFToolsUtils.FFTool.FFProbe) == null)
				Console.WriteLine($"  FFmpeg -> {await FfmpegDownloader.DownloadAndInstallAsync(null, ct)}");

			if (!AiComponents.IsReady) {
				if (await ComponentReuse.TryCopyAsync(ComponentReuse.AiRuntime, sources, CoreUtils.StateFolder, () => Task.FromResult(AiComponents.IsReady)) is string aiFrom)
					Console.WriteLine($"  AI components: copied from {aiFrom}");
				else {
					Console.WriteLine($"  AI components (ONNX Runtime {AiComponents.RuntimeVersion} + model, ~100 MB)...");
					await AiComponents.DownloadAsync(null, ct);
				}
			}

			// The text check (two pictures are copies only when their words match too) reads with its own small model.
			if (!TextComponents.IsInstalled) {
				Console.WriteLine($"  Text-reading model ({TextComponents.Description})...");
				try { await TextComponents.DownloadAsync(null, ct); }
				catch (Exception e) when (e is not OperationCanceledException) {
					// The rest of the install goes on: until it's here, pictures are judged by their look alone, and the next update tries again.
					Console.WriteLine($"  Text-reading model: not downloaded yet: {e.Message}");
				}
			}

			if (NpuComponents.IsSupportedPlatform && !NpuComponents.IsInstalled) {
				// The vendor's own terms, named before the pack comes: downloading or using Qualcomm's libraries accepts them.
				if (NpuComponents.PackLicenseName is string license)
					Console.WriteLine($"  {PackLicenseWords(NpuComponents.NpuName, license)} Its text is kept beside them, in {Path.Combine(AiComponents.AiFolder, NpuComponents.PackFolders[0])}.");
				// The pack carries no version marker, so a copy has to run the model on the NPU, in its own process: that is
				// the NPU's check too when the plugin ends the process (NpuCheck).
				if (await ComponentReuse.TryCopyAsync(ComponentReuse.NpuPack, sources, CoreUtils.StateFolder,
					async () => NpuComponents.IsInstalled && await NpuCheck.CopiedPackRunsAsync(ct)) is string npuFrom)
					Console.WriteLine($"  NPU pack: copied from {npuFrom}");
				else {
					Console.WriteLine($"  NPU pack ({NpuComponents.PackDescription})...");
					await NpuComponents.DownloadAsync(null, ct);
				}
			}
		}

		static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

		/// <summary>The NPU pack's own terms, as the console setup names them before it downloads the pack.</summary>
		internal static string PackLicenseWords(string npuName, string license) =>
			$"The {npuName} pack's libraries come under their maker's own terms, the {license}: downloading and using them accepts it.";

		/// <summary>
		/// Smart App Control on (1), or in evaluation (2), when Windows may turn it on at any time: it blocks a program or
		/// library no one signed that it doesn't know. Read from the registry, without elevation; off where it can't be read.
		/// </summary>
		internal static bool SmartAppControlOn(Func<object?>? read = null) {
			try {
				object? state = read != null ? read() : OperatingSystem.IsWindows()
					? Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\CI\Policy", "VerifiedAndReputablePolicyState", null)
					: null;
				return state is int s && (s == 1 || s == 2);
			}
			catch { return false; }
		}

		/// <summary>Whether a program carries a signature (whether Windows trusts it, it checks when it starts it).</summary>
		internal static bool Signed(string exe) {
			try {
#pragma warning disable SYSLIB0057 // the only way to an Authenticode signature's certificate
				using var cert = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(exe);
#pragma warning restore SYSLIB0057
				return true;
			}
			catch { return false; }
		}

		/// <summary>The tool starts and prints its version: an FFmpeg build that crashes on load (as some ARM64 ones do) fails this.</summary>
		static bool Starts(string exe) {
			try {
				using var p = Process.Start(new ProcessStartInfo(exe, "-hide_banner -version") {
					UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
				});
				if (p == null) return false;
				p.StandardOutput.ReadToEnd();
				return p.WaitForExit(15_000) && p.ExitCode == 0;
			}
			catch { return false; }
		}

		/// <summary>
		/// What a probe's process did: its exit code (0 the model ran there, 1 it didn't, <see cref="ProbeWrongEmbeddings"/>
		/// it ran on the NPU and gave wrong embeddings, <see cref="ProbeUnusable"/> the graphics card can't be used on this PC;
		/// anything else, the process was ended under it, as a plugin's native failure does), its id, to find a lock it may
		/// have left, and whether it hung past <see cref="ProbeTimeout"/> and was ended.
		/// </summary>
		internal readonly record struct ProbeResult(int ExitCode, int Pid, bool TimedOut = false) {
			/// <summary>The process didn't end by returning: a native failure past any catch, or a hang.</summary>
			public bool Crashed => TimedOut || ExitCode is not (0 or 1 or ProbeWrongEmbeddings or ProbeUnusable);
			/// <summary>The model ran on the NPU, and its embeddings didn't match the processor's (<see cref="EmbeddingCheck"/>).</summary>
			public bool WrongEmbeddings => !TimedOut && ExitCode == ProbeWrongEmbeddings;
			/// <summary>DirectML found no device on the graphics card, or it was found unusable since the PC started: the probe recorded it so.</summary>
			public bool Unusable => !TimedOut && ExitCode == ProbeUnusable;
		}

		/// <summary>The probe's exit code when the NPU ran the model and its embeddings were wrong: it recorded the failed check itself.</summary>
		internal const int ProbeWrongEmbeddings = 2;

		/// <summary>The probe's exit code when the graphics card can't be used on this PC (<see cref="GpuChecks.Unusable"/>): it recorded that itself.</summary>
		internal const int ProbeUnusable = 3;

		/// <summary>Tests start a stand-in for the probe: this program, with these arguments before the probe's own.</summary>
		internal static (string Exe, string[] Args)? ProbeOverride;

		/// <summary>
		/// How long a probe may take. An NPU's first compile is about a minute and a half on a Ryzen AI 7 350 and minutes on
		/// an Intel NPU 3720; Vitis AI's has also hung there, every thread waiting, with the NPU's lock held. Ten minutes is
		/// as long as the lock lets anyone hold the NPU.
		/// </summary>
		internal static readonly TimeSpan ProbeTimeout = TimeSpan.FromMinutes(10);

		/// <summary>Waits for a process, at most <paramref name="limit"/>: past it, its process tree is ended. True when it was.</summary>
		internal static async Task<bool> EndedAfterAsync(Process p, TimeSpan limit, CancellationToken ct) {
			using var within = CancellationTokenSource.CreateLinkedTokenSource(ct);
			within.CancelAfter(limit);
			try {
				await p.WaitForExitAsync(within.Token);
				return false;
			}
			catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
				try { p.Kill(entireProcessTree: true); }
				catch (InvalidOperationException) { } // it ended meanwhile
				await p.WaitForExitAsync(CancellationToken.None);
				return true;
			}
		}

		/// <summary>
		/// A probe's answer, or its last lines when a plugin wrote hundreds before it: Vitis AI's compiler writes some 800 lines
		/// to the process's output, which would otherwise fill the window and heiward.log.
		/// </summary>
		internal static string Tail(string said, int keep = 20) {
			string[] lines = said.Split('\n');
			return lines.Length <= keep ? said : $"({lines.Length - keep} lines of output before these)\n" + string.Join('\n', lines[^keep..]);
		}

		/// <summary>
		/// Runs "hei probe --device {device}" in its own process, and says how it ended. A GPU probe records the card's check
		/// (<see cref="GpuChecks"/>), and a failing one marks the card failed (Heiward's own marker); one that ends its process
		/// recorded nothing, which <see cref="GpuCheck.ProbeAsync"/> records.
		/// </summary>
		/// <param name="gpu">The graphics card to check, by name; null or empty: Windows' default.</param>
		/// <param name="say">Where the probe's answer goes; null: this window.</param>
		internal static async Task<ProbeResult> ProbeAsync(string device, CancellationToken ct, string? gpu = null, Action<string>? say = null) {
			var psi = new ProcessStartInfo(ProbeOverride?.Exe ?? CurrentExe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
			foreach (string arg in ProbeOverride?.Args ?? []) psi.ArgumentList.Add(arg);
			psi.ArgumentList.Add("probe");
			psi.ArgumentList.Add("--device");
			psi.ArgumentList.Add(device);
			if (!string.IsNullOrEmpty(gpu)) {
				psi.ArgumentList.Add("--gpu");
				psi.ArgumentList.Add(gpu);
			}
			using var p = Process.Start(psi)!;
			// ONNX Runtime writes its warnings to stderr: they go to the log when the probe fails, not the window. Both are read
			// to their end, which a hung probe's never reach until it's ended.
			Task<string> errors = p.StandardError.ReadToEndAsync(CancellationToken.None);
			Task<string> reading = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
			bool timedOut = await EndedAfterAsync(p, ProbeTimeout, ct);
			string output = await reading;
			if (output.Trim() is { Length: > 0 } said) (say ?? (line => Console.WriteLine("  " + line)))(Tail(said));
			string probe = $"probe --device {device}{(string.IsNullOrEmpty(gpu) ? "" : $" --gpu \"{gpu}\"")}";
			var result = new ProbeResult(p.ExitCode, p.Id, timedOut);
			if (timedOut) AgentPaths.AppendLog($"{probe} gave no answer in {ProbeTimeout.TotalMinutes:0} minutes: ended it");
			// A graphics card that can't be used on this PC isn't a failure: GpuCheck.ProbeAsync says so in plain words. Its
			// process's last words (.NET's "Fatal error.") would read as a fault to whoever reads the log.
			else if (device == "gpu" && (result.Unusable || result.Crashed)) { }
			else if (p.ExitCode != 0) AgentPaths.AppendLog($"{probe} failed (exit 0x{p.ExitCode:X8}): {(await errors).Trim()}");
			return result;
		}

		/// <summary>
		/// The Store version, with a copy from GitHub installed too: removes that copy so there aren't two
		/// Heiwards. Its tasks have the Store version's task names, which the install registers next. Settings,
		/// the report and the history in %LOCALAPPDATA%\Heiward stay: the Store version uses them.
		/// </summary>
		static void RemoveGitHubCopy() {
			StopGitHubCopy();
			DeleteOwnShortcut(StartMenuShortcut);
			DeleteOwnShortcut(DesktopShortcut);
			// The heiward: links' too: the Store version's own come with its package.
			bool entryLeft = !DeleteUserKeysOutside([Toast.AppIdKey, ProtocolKey, UninstallKey], [(Startup.RunKey, Startup.ValueName)]);
			// A process that just stopped can hold its exe for a moment. And .NET's first pass over the Vitis AI plugin's
			// junction (ai\vitisai-plugin, PluginLink) removes it and then throws: the next pass deletes the rest.
			for (int i = 0; i < 5 && Directory.Exists(InstallDir); i++) {
				try { Directory.Delete(InstallDir, recursive: true); }
				catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(1000); }
			}
			if (Directory.Exists(InstallDir) || entryLeft) {
				Console.WriteLine("  Some of it is still there: uninstall the other Heiward in Settings > Apps > Installed apps.");
				AgentPaths.AppendLog($"removing the copy from GitHub left {(entryLeft ? "its Apps & Features entry" : InstallDir)}");
			}
			else AgentPaths.AppendLog("removed the copy from GitHub");
		}

		/// <summary>
		/// Deletes a Heiward.lnk only if it's the GitHub copy's: the Store version's desktop shortcut has the
		/// same name and must survive the GitHub copy's removal or uninstall.
		/// </summary>
		static void DeleteOwnShortcut(string lnk) {
			try {
				if (File.Exists(lnk) && PointsAt(File.ReadAllBytes(lnk), InstallDir)) File.Delete(lnk);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
		}

		/// <summary>A .lnk file names <paramref name="folder"/> (its target and arguments are stored as UTF-16 or ANSI text).</summary>
		internal static bool PointsAt(byte[] lnk, string folder) =>
			System.Text.Encoding.Unicode.GetString(lnk).Contains(folder, StringComparison.OrdinalIgnoreCase) ||
			lnk.Length > 1 && System.Text.Encoding.Unicode.GetString(lnk, 1, lnk.Length - 1).Contains(folder, StringComparison.OrdinalIgnoreCase) ||
			System.Text.Encoding.Latin1.GetString(lnk).Contains(folder, StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// Deletes HKCU keys from outside the package. Its registry changes stay in its own view of HKCU, which
		/// shows them gone while the user's keys stay, and so do those of every program it starts, reg.exe
		/// included. Task Scheduler starts its tasks outside any package: a one-time task deletes them.
		/// </summary>
		/// <returns>True once the task has run; this view can't tell whether the keys are gone.</returns>
		static bool DeleteUserKeysOutside(string[] keys, (string Key, string Value)[] values) {
			try {
				Scheduler.Register(Scheduler.RemoveKeysTask, Scheduler.DeleteKeysXml(keys, values));
				if (Scheduler.RunNow(Scheduler.RemoveKeysTask))
					// The task deletes itself last.
					for (var until = DateTime.UtcNow.AddSeconds(15); DateTime.UtcNow < until; Thread.Sleep(250))
						if (!Scheduler.Exists(Scheduler.RemoveKeysTask)) return true;
				Scheduler.Remove(Scheduler.RemoveKeysTask);
			}
			catch (Exception e) { AgentPaths.AppendLog("Task Scheduler couldn't remove the GitHub copy's registry keys: " + e.Message); }
			return false;
		}

		/// <summary>
		/// Stops the GitHub copy's processes (its review page or a scan), found by their exe's path: the Store
		/// version's own are hei.exe too.
		/// </summary>
		public static void StopGitHubCopy() {
			foreach (var p in Process.GetProcessesByName("hei")) {
				try {
					if (string.Equals(ImagePath(p), InstalledExe, StringComparison.OrdinalIgnoreCase)) {
						p.Kill(entireProcessTree: true);
						p.WaitForExit(5000);
					}
				}
				catch { /* gone already, or not ours to stop */ }
				p.Dispose();
			}
		}

		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		static extern bool QueryFullProcessImageName(IntPtr process, int flags, System.Text.StringBuilder name, ref int size);

		/// <summary>A process's exe: works for an emulated x64 process too, unlike its MainModule.</summary>
		static string? ImagePath(Process p) {
			var name = new System.Text.StringBuilder(1024);
			int size = name.Capacity;
			return QueryFullProcessImageName(p.Handle, 0, name, ref size) ? name.ToString() : null;
		}

		/// <summary><see cref="ImagePath"/>, or null for a process this one may not look at, or that has exited.</summary>
		static string? ImagePathOrNull(Process p) {
			try { return ImagePath(p); }
			catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { return null; }
		}

		/// <summary>The GitHub copy's version ("1.2.2") when one is installed, else null.</summary>
		public static string? GitHubCopyVersion() {
			if (!File.Exists(InstalledExe)) return null;
			try { return FileVersionInfo.GetVersionInfo(InstalledExe).ProductVersion?.Split('+')[0] ?? ""; }
			catch { return ""; }
		}

		/// <summary>
		/// Stops the installed copy's hei processes (its review page or a scan) so its exe can be replaced or removed.
		/// Only those whose exe is in <see cref="InstallDir"/>: a hei.exe run from anywhere else (a development build,
		/// a USB drive, an unzipped release, a test build with its own HEIWARD_HOME) is another copy, and stopping it
		/// would lose its scan. Such a copy's review page can still hold the port; <see cref="MakeWayForPageAsync"/>
		/// sees to that (a development build's has a port of its own, <see cref="AgentPaths.DevPort"/>).
		/// </summary>
		static async Task StopRunningAgentsAsync(CancellationToken ct) {
			// The page first, asked to close as for an update (/api/quit?why=update): a scan it runs for another PC stops by
			// itself, keeping what it checked, and that PC hears Heiward is being updated here, rather than that it stopped
			// answering. Its port stops answering once that's done.
			int port = ReviewServer.OwnPort(File.Exists(AgentPaths.Config) ? AgentConfig.Load() : new AgentConfig());
			if (await ReviewServer.PageExeAsync(port) is string exe && (RunsFrom(exe, InstallDir) || RunsFrom(exe, RealPath.Of(InstallDir)))
				&& await ReviewServer.AskToCloseAsync(port, ReviewServer.QuitForUpdate)) {
				var waited = Stopwatch.StartNew();
				while (waited.Elapsed < PageStopWait && await ReviewServer.IsUpAsync(port)) await Task.Delay(250, ct);
				AgentPaths.AppendLog($"install: the review page closed for the update in {waited.Elapsed.TotalSeconds:N1} s");
			}
			// Then every hei.exe left from the install folder, each waited for: a scan, a listing for another PC, the page.
			StopProcessesIn(InstallDir, "hei", StopWait, line => AgentPaths.AppendLog("install: " + line));
		}

		/// <summary>
		/// Every copy's review page uses the same port (<see cref="AgentPaths.InstalledPort"/>), but a development
		/// build's without HEIWARD_HOME, and "open" opens whatever Heiward page answers there: another copy's (one run
		/// from elsewhere, or the Store version) would stand in for the installed copy's, with that copy's report. That page is asked to close, as its own page would ask
		/// (<see cref="ReviewServer.AskToCloseAsync"/>). Only the page closes: its copy's scans run in processes of
		/// their own, and carry on.
		/// </summary>
		/// <returns>True when the port is free, or the installed copy's page has it.</returns>
		static async Task<bool> MakeWayForPageAsync(int port, CancellationToken ct) {
			string? exe = await ReviewServer.PageExeAsync(port);
			if (exe == null || RunsFrom(exe, InstallDir)) return true;
			string whose = exe.Length > 0 ? exe : "another copy of Heiward";
			if (await ReviewServer.AskToCloseAsync(port)) {
				AgentPaths.AppendLog($"install: asked the review page of {whose} to close, for this copy's on port {port}");
				for (int i = 0; i < 20; i++) {
					if (!await ReviewServer.IsUpAsync(port)) return true;
					await Task.Delay(250, ct);
				}
			}
			// A build from before /api/quit, or one that's busy with the Store version's setup.
			Console.WriteLine($"  The review page on port {port} is {whose}'s, and it stays up.");
			Console.WriteLine("  Close that copy (end its hei.exe in Task Manager); then the Heiward shortcut opens this copy's.");
			AgentPaths.AppendLog($"install: the review page of {whose} kept port {port}");
			return false;
		}

		/// <summary>Writes the mark's picture next to the installed exe; null if it can't.</summary>
		static string? WriteIconPng() => Toast.WriteIconPng(IconPng);

		/// <summary>
		/// A .lnk through WScript.Shell (always present): conhost --headless runs the console exe without a
		/// window, and "open" starts the review page if it isn't running. The icon is the exe's own.
		/// </summary>
		static void CreateShortcut(string lnk) {
			string conhost = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "conhost.exe");
			RunPowerShell(ShortcutScript(lnk, conhost, InstalledExe, InstallDir));
		}

		/// <summary>The script that makes the shortcut: every path in it a PowerShell literal (<see cref="PsQuote"/>), never code.</summary>
		internal static string ShortcutScript(string lnk, string conhost, string exe, string dir) => $"""
			$s = (New-Object -ComObject WScript.Shell).CreateShortcut({PsQuote(lnk)})
			$s.TargetPath = {PsQuote(conhost)}
			$s.Arguments = {PsQuote($"--headless \"{exe}\" open")}
			$s.IconLocation = {PsQuote(exe + ",0")}
			$s.Description = 'Review duplicate photos and videos, and stale developer files'
			$s.WorkingDirectory = {PsQuote(dir)}
			$s.Save()
			""";

		/// <summary>
		/// A PowerShell single-quoted string that PowerShell reads back as exactly <paramref name="s"/>. PowerShell ends
		/// one at the curly quotes U+2018 to U+201B as well as at ', so each of those is doubled too (a quote doubled is
		/// how a single-quoted string holds one), as the Steward's kit psQuote does: a profile like O’Brien stays a name.
		/// </summary>
		internal static string PsQuote(string s) {
			var b = new System.Text.StringBuilder(s.Length + 2).Append('\'');
			foreach (char c in s) {
				if (c is '\'' or '‘' or '’' or '‚' or '‛') b.Append(c);
				b.Append(c);
			}
			return b.Append('\'').ToString();
		}

		/// <summary>heiward: links, which the review page offers when it can't reach Heiward ("Start Heiward").</summary>
		const string ProtocolKey = @"Software\Classes\heiward";

		static void RegisterProtocol() {
			string conhost = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "conhost.exe");
			using RegistryKey key = Registry.CurrentUser.CreateSubKey(ProtocolKey);
			key.SetValue("", "URL:Heiward");
			key.SetValue("URL Protocol", "");
			using (RegistryKey icon = key.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{InstalledExe}\",0");
			using RegistryKey command = key.CreateSubKey(@"shell\open\command");
			// The link itself is the argument: heiward://start starts Heiward, any other opens the page (Program.cs).
			command.SetValue("", $"\"{conhost}\" --headless \"{InstalledExe}\" \"%1\"");
		}

		/// <summary>Apps &amp; Features' command: the console exe under conhost --headless, which gives it a console and the user no window.</summary>
		/// <param name="quiet">The quiet uninstall (QuietUninstallString), for winget and other tools: no window asks.</param>
		internal static string UninstallCommand(string conhost, string exe, bool quiet = false) => $"\"{conhost}\" --headless \"{exe}\" uninstall{(quiet ? " --no-window" : "")}";

		static void RegisterUninstall() {
			using RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey);
			string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
			key.SetValue("DisplayName", DisplayName);
			key.SetValue("DisplayVersion", version);
			key.SetValue("Publisher", Publisher); // as the Microsoft Store lists it
			key.SetValue("DisplayIcon", InstalledExe);
			key.SetValue("InstallLocation", InstallDir);
			// Through conhost --headless, as its shortcuts and tasks: Settings > Apps uninstalls it without a console window.
			key.SetValue("UninstallString", UninstallCommand(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "conhost.exe"), InstalledExe));
			key.SetValue("QuietUninstallString", UninstallCommand(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "conhost.exe"), InstalledExe, quiet: true));
			key.SetValue("NoModify", 1, RegistryValueKind.DWord);
			key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
			try {
				long kb = Directory.EnumerateFiles(InstallDir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) / 1024;
				key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, kb), RegistryValueKind.DWord);
			}
			catch { }
		}

		static void RunPowerShell(string script) {
			string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
			var psi = new ProcessStartInfo(ps) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
			foreach (string a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)) })
				psi.ArgumentList.Add(a);
			using var p = Process.Start(psi)!;
			string err = p.StandardError.ReadToEnd();
			p.WaitForExit(30_000);
			if (p.ExitCode != 0) throw new InvalidOperationException($"PowerShell failed: {err.Trim()}");
		}

		public static void StartDetached(params string[] args) {
			// The Store version runs its own exe, even with a GitHub copy installed too.
			string exe = !StorePackage.IsPackaged && File.Exists(InstalledExe) ? InstalledExe : CurrentExe;
			var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
			foreach (string a in args) psi.ArgumentList.Add(a);
			KeepStdHandlesToSelf();
			Process.Start(psi);
		}

		[DllImport("kernel32.dll")]
		static extern IntPtr GetConsoleWindow();

		[DllImport("kernel32.dll")]
		static extern IntPtr GetStdHandle(int which);

		[DllImport("kernel32.dll")]
		static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);

		/// <summary>
		/// A process started here inherits every handle this one lets it, its input and output among them. A scan
		/// outlives the install that starts it: holding the install's output open, it would keep whatever reads that
		/// (a script, another program) waiting for the end of a first scan, which takes a while.
		/// </summary>
		internal static void KeepStdHandlesToSelf() {
			const int StdInput = -10, StdOutput = -11, StdError = -12;
			const uint HandleFlagInherit = 1;
			foreach (int which in new[] { StdInput, StdOutput, StdError }) {
				IntPtr handle = GetStdHandle(which);
				if (handle != IntPtr.Zero && handle != new IntPtr(-1)) SetHandleInformation(handle, HandleFlagInherit, 0);
			}
		}
	}
}
