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

using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using HEI.Core.Utils;

namespace HEI.Core.AI {
	/// <summary>
	/// Where AI embeddings run. Auto = the NPU when this machine has one, its pack is installed and it hasn't
	/// failed in the last 10 minutes; else the graphics card in use, with the GPU pack, once it has passed a
	/// check; else the CPU (<see cref="AcceleratorPlan.ChooseAuto"/>). Gpu = DirectML (<see cref="GpuComponents"/>).
	/// </summary>
	public enum AiDevice { Auto, Cpu, Npu, Gpu }

	/// <summary>
	/// The NPU pack: what AI matching needs to run on this PC's NPU, downloaded on demand like the rest of
	/// the AI components, never bundled. Which pack depends on who made the NPU (<see cref="NpuHardware"/>):
	/// <list type="bullet">
	/// <item>Qualcomm Hexagon (Snapdragon X / X2, Windows on ARM64): Qualcomm's QNN plugin from NuGet.</item>
	/// <item>Intel AI Boost (Core Ultra, Windows x64): Intel's OpenVINO plugin from NuGet, OpenVINO included.</item>
	/// <item>AMD Ryzen AI (Windows x64, Windows 11 24H2+): AMD's Vitis AI plugin, which Windows ML downloads
	/// and keeps updated (<see cref="WindowsMlCatalog"/>).</item>
	/// </list>
	/// All of them run DINOv2-small in FP32 (the same Xenova export VDF's int8 model was quantized from,
	/// SHA256-pinned) at lower precision on the NPU (FP16, or BF16 on AMD), which tracks FP32 far closer
	/// than the dynamic int8 model does on the CPU: measured cosine to FP32 ≥ 0.997 versus ≥ 0.92 (QNN).
	/// NPUs need static shapes: the export's dynamic dimensions are pinned with free-dimension overrides
	/// (batch <see cref="NpuBatch"/>, 3×224×224) and the compiled graph is cached. Each pack's vectors get
	/// their own embedding sidecars (<see cref="ModelKey"/>), since precisions differ slightly.
	/// </summary>
	public static class NpuComponents {
		public const string QnnPackageVersion = QnnPack.PackageVersion;
		public const string ModelFileName = "dinov2-small-fp32.onnx";
		const string ModelSha256 = "83141175ec78b4ff9a2bb58a4c7c264ba0054d1c2e122e5a8114b79a8d4179ea";
		const string ModelUrl = "https://huggingface.co/Xenova/dinov2-small/resolve/main/onnx/model.onnx";

		/// <summary>
		/// The NPU graph's fixed batch size (<see cref="NpuPack.Batch"/>); <see cref="OnnxEmbedder"/> pads the
		/// last chunk. HEI_NPU_BATCH overrides it, to measure others.
		/// </summary>
		public static int NpuBatch =>
			int.TryParse(Environment.GetEnvironmentVariable("HEI_NPU_BATCH"), out int batch) && batch is > 0 and <= 64 ? batch : Pack?.Batch ?? 8;

		public static string ModelPath => Path.Combine(AiComponents.AiFolder, ModelFileName);

		/// <summary>Run options for the NPU at either pace (<see cref="Pace"/>), or null when the pack has none.</summary>
		internal static Dictionary<string, string>? RunConfig(bool fullSpeed) => Pack?.RunConfig(fullSpeed);

		/// <summary>
		/// Developer test modes (environment variable HEI_NPU_TEST), which exercise a pack on a PC without
		/// that vendor's NPU: "openvino-cpu" runs the Intel pack on OpenVINO's CPU device (x64, or the x64
		/// build under emulation); "winml-qnn" gets Qualcomm's plugin through Windows ML on a Snapdragon PC.
		/// </summary>
		static readonly string? TestMode = Environment.GetEnvironmentVariable("HEI_NPU_TEST")?.Trim().ToLowerInvariant();

		static readonly Lazy<NpuPack?> chosen = new(ChoosePack);
		/// <summary>Tests pick the pack instead of the hardware.</summary>
		internal static NpuPack? PackOverride;
		internal static NpuPack? Pack => PackOverride ?? chosen.Value;

		static NpuPack? ChoosePack() {
			if (!CoreUtils.IsWindows) return null;
			Architecture arch = RuntimeInformation.ProcessArchitecture;
			switch (TestMode) {
				case "openvino-cpu": return arch == Architecture.X64 ? new OpenVinoPack(acceptCpu: true) : null;
				case "winml-qnn": return WindowsMlPack.QnnForTests();
			}
			return (NpuHardware.Vendor, arch) switch {
				(NpuVendor.Qualcomm, Architecture.Arm64) => new QnnPack(),
				(NpuVendor.Intel, Architecture.X64) => new OpenVinoPack(acceptCpu: false),
				(NpuVendor.Amd, Architecture.X64) when WindowsMlPack.OsSupported => WindowsMlPack.VitisAi(),
				_ => null,
			};
		}

		/// <summary>True when this PC has an NPU this build can drive (whether or not its pack is downloaded yet).</summary>
		public static bool IsSupportedPlatform => Pack != null;

		public static bool IsInstalled => Pack is { } p && File.Exists(ModelPath) && p.IsInstalled;

		public static string EpName => Pack?.EpName ?? QnnPack.QnnEpName;
		/// <summary>The NPU for messages: "Qualcomm Hexagon NPU", "Intel AI Boost NPU", "AMD Ryzen AI NPU".</summary>
		public static string NpuName => Pack?.DisplayName ?? "NPU";
		/// <summary>The pack for download messages: what it is and roughly how big.</summary>
		public static string PackDescription => Pack?.Description ?? "";
		/// <summary>
		/// The vendor's own terms this PC's pack comes under ("Qualcomm AI Stack License"), named before the pack downloads;
		/// null where there are none.
		/// </summary>
		public static string? PackLicenseName => Pack?.LicenseName;

		static Task<byte[]?>? packLicense;
		/// <summary>
		/// Those terms' text, a PDF (<see cref="PackLicenseName"/>): the copy kept with the pack, else read out of the package
		/// once, without downloading the rest; null where there are none. A read that failed is tried again next time.
		/// </summary>
		public static async Task<byte[]?> PackLicenseAsync(CancellationToken token) {
			if (Pack is not { LicenseName: not null } pack) return null;
			Task<byte[]?> read = packLicense ??= ReadAsync();
			try { return await read.WaitAsync(token); }
			catch when (read.IsFaulted || read.IsCanceled) {
				Interlocked.CompareExchange(ref packLicense, null, read);
				throw;
			}

			async Task<byte[]?> ReadAsync() {
				using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(1) };
				return await pack.LicenseAsync(http, CancellationToken.None);
			}
		}
		/// <summary>Cache key of NPU embeddings: they are FP16/BF16 DINOv2, not VDF's int8 model, so they get their own sidecars.</summary>
		public static string ModelKey => Pack?.ModelKey ?? QnnPack.QnnModelKey;
		/// <summary>The pack's folders under {ai} (to copy one another copy already has), and a file that shows it's all there.</summary>
		public static IReadOnlyList<string> PackFolders => Pack?.Folders ?? Array.Empty<string>();
		public static string? PackKeyFile => Pack?.KeyFile;
		/// <summary>Compiled NPU graphs, keyed by the plugin build that compiled them.</summary>
		internal static string ContextCacheFolder => Path.Combine(AiComponents.AiFolder, Pack!.CacheFolderName);
		internal static bool UsesEpContextModel => Pack?.UsesEpContextModel ?? false;

		/// <summary>
		/// The plugin that compiles the model, with its version ("VitisAIExecutionProvider 1.8.75.0"): an NPU check
		/// (<see cref="NpuChecks"/>) holds for this one only. "" without an NPU this build drives.
		/// </summary>
		public static string PackVersion => Pack is { } p ? $"{p.EpName} {p.Version}".Trim() : "";

		/// <summary>
		/// What an NPU check holds for (<see cref="NpuChecks"/>): <see cref="PackVersion"/>, and how Heiward sets the plugin up
		/// where that changed what a check finds (<see cref="NpuPack.CheckedSetup"/>). A check that Vitis AI failed when it was
		/// loaded from its own folder doesn't hold for it through a junction.
		/// </summary>
		public static string CheckedPack => Pack is { CheckedSetup: { Length: > 0 } setup } ? $"{PackVersion} ({setup})" : PackVersion;

		/// <summary>
		/// Deletes the compiled graphs (<see cref="ContextCacheFolder"/>), so the next open compiles from the model: after a
		/// compile killed its process, what it left half-written may be what kills the next one. Never throws.
		/// </summary>
		internal static void DropCompiledGraphs() {
			try {
				if (Pack == null || !Directory.Exists(ContextCacheFolder)) return;
				Directory.Delete(ContextCacheFolder, recursive: true);
				Logger.Instance.Info($"Deleted the compiled NPU graphs in {ContextCacheFolder}: the next open compiles the model again.");
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
				Logger.Instance.Info($"Couldn't delete the compiled NPU graphs in {ContextCacheFolder}: {e.Message}");
			}
		}

		static readonly object registerLock = new();
		static bool registered;
		static IReadOnlyList<OrtEpDevice>? npuDevices;

		/// <summary>
		/// Why <see cref="GetNpuDevices"/> found none, in one line ("the Qualcomm Hexagon NPU pack failed to load (…)"), once
		/// it has looked; null before, or when it found one.
		/// </summary>
		public static string? UnavailableReason { get; private set; }

		/// <summary>
		/// The NPU devices the pack's plugin reports, registering the plugin with ONNX Runtime on first
		/// use (once per process). Empty when the pack is missing, the platform has no NPU, or the plugin
		/// fails to load — callers then stay on the CPU.
		/// </summary>
		internal static IReadOnlyList<OrtEpDevice> GetNpuDevices() {
			// Tests pin the CPU test embedder: never let a dev machine's NPU pack leak into them.
			if (AiComponents.TestOverrideModelPath != null || !IsInstalled || !AiComponents.IsReady)
				return Array.Empty<OrtEpDevice>();
			lock (registerLock) {
				if (npuDevices != null)
					return npuDevices;
				NpuPack pack = Pack!;
				try {
					AiComponents.EnsureResolverInstalled();
					OrtEnv env = OrtEnv.Instance();
					if (!registered) {
						env.RegisterExecutionProviderLibrary(pack.EpName, pack.PluginLibraryPath());
						registered = true;
					}
					npuDevices = env.GetEpDevices()
						.Where(d => string.Equals(d.EpName, pack.EpName, StringComparison.OrdinalIgnoreCase) && pack.Accepts(d.HardwareDevice.Type))
						.ToList();
					if (npuDevices.Count == 0) {
						// What the plugin does offer, so a report from an untested NPU says why.
						Logger.Instance.Info($"The {pack.DisplayName} pack offers no NPU. ONNX Runtime devices: " +
							string.Join("; ", env.GetEpDevices().Select(d => $"{d.EpName} {d.HardwareDevice.Type} ({d.HardwareDevice.Vendor})")));
						UnavailableReason = $"the {pack.DisplayName} pack offers no NPU (see the log)";
					}
				}
				catch (Exception e) {
					Logger.Instance.Info($"NPU unavailable, AI matching stays on the CPU: {e.Message}");
					UnavailableReason = $"the {pack.DisplayName} pack failed to load ({Accelerators.OneLine(e.Message)})";
					npuDevices = Array.Empty<OrtEpDevice>();
				}
				return npuDevices;
			}
		}

		/// <summary>
		/// Whether <paramref name="device"/> resolves to the NPU on this machine (without opening a session).
		/// Never for Gpu: probing the NPU loads ONNX Runtime, which would lock out the DirectML build.
		/// </summary>
		public static bool WillUseNpu(AiDevice device) =>
			device is AiDevice.Auto or AiDevice.Npu && GetNpuDevices().Count > 0;

		/// <summary>
		/// The device the given setting will run on: "NPU", "GPU" or "CPU" (without opening a session). Asking about the
		/// NPU loads ONNX Runtime, so a GPU session can't follow in this process.
		/// </summary>
		public static string DeviceFor(AiDevice device) => AcceleratorPlan.For(device).Device switch {
			AiDevice.Gpu => "GPU",
			AiDevice.Npu => GetNpuDevices().Count > 0 ? "NPU" : "CPU",
			_ => "CPU",
		};

		/// <summary>The embedding-cache key the given device setting will produce (see <see cref="ModelKey"/>).</summary>
		public static string? CacheKeyFor(AiDevice device) => DeviceFor(device) switch {
			"NPU" => ModelKey,
			"GPU" => GpuComponents.ModelKey,
			_ => null,
		};

		internal static Dictionary<string, string> ProviderOptions() => Pack!.ProviderOptions(ContextCacheFolder);

		/// <summary>Downloads whatever part of the NPU pack is missing. Safe to call when installed.</summary>
		public static async Task DownloadAsync(IProgress<AiDownloadProgress>? progress, CancellationToken token) {
			NpuPack pack = Pack ?? throw new PlatformNotSupportedException("This PC has no NPU this build can drive.");
			Directory.CreateDirectory(AiComponents.AiFolder);
			using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
			var downloads = new List<Func<CancellationToken, Task>>(2);
			if (!pack.IsInstalled)
				downloads.Add(ct => pack.DownloadAsync(http, progress, ct));
			if (!File.Exists(ModelPath))
				downloads.Add(ct => DownloadModelAsync(http, progress, ct));
			await AiComponents.RunDownloadsAsync(downloads, token);
		}

		/// <summary>The FP32 model the NPU and the GPU both run (the GPU pack shares it).</summary>
		internal static Task DownloadModelAsync(HttpClient http, IProgress<AiDownloadProgress>? progress, CancellationToken token) =>
			DownloadVerifiedAsync(http, new Uri(ModelUrl), ModelPath, ModelSha256, "FP32 model", progress, token);

		internal static async Task DownloadVerifiedAsync(HttpClient http, Uri url, string destination, string sha256, string step,
			IProgress<AiDownloadProgress>? progress, CancellationToken token) {
			string tempPath = destination + $".{Guid.NewGuid():N}.download";
			try {
				await DownloadUtils.DownloadFileAsync(http, url, tempPath, step,
					(done, total) => progress?.Report(new AiDownloadProgress(step, done, total)), token);
				string hash;
				await using (FileStream fs = File.OpenRead(tempPath))
					hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, token));
				if (!hash.Equals(sha256, StringComparison.OrdinalIgnoreCase))
					throw new IOException($"{step} download failed the integrity check (SHA256 {hash}, expected {sha256}).");
				File.Move(tempPath, destination, overwrite: true);
			}
			finally {
				try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
			}
		}

		/// <summary>
		/// Downloads a NuGet package (SHA256-pinned) to a temp folder and extracts the entries <paramref name="pick"/>
		/// maps to a file name into <paramref name="folder"/>, each written aside and moved into place.
		/// </summary>
		internal static async Task ExtractFromNuGetAsync(HttpClient http, string url, string sha256, string step, string folder,
			Func<string, string?> pick, IProgress<AiDownloadProgress>? progress, CancellationToken token) {
			string tempRoot = Path.Combine(Path.GetTempPath(), $"HEI.NpuDownload.{Guid.NewGuid():N}");
			Directory.CreateDirectory(tempRoot);
			try {
				string package = Path.Combine(tempRoot, "pack.nupkg");
				await DownloadVerifiedAsync(http, new Uri(url), package, sha256, step, progress, token);
				Directory.CreateDirectory(folder);
				using ZipArchive zip = ZipFile.OpenRead(package);
				foreach (ZipArchiveEntry entry in zip.Entries) {
					if (pick(entry.FullName) is not string name) continue;
					string tmp = Path.Combine(folder, name + ".part");
					entry.ExtractToFile(tmp, overwrite: true);
					File.Move(tmp, Path.Combine(folder, name), overwrite: true);
				}
			}
			finally {
				try { Directory.Delete(tempRoot, true); } catch { }
			}
		}
	}

	/// <summary>One vendor's way onto its NPU (see <see cref="NpuComponents"/>).</summary>
	internal abstract class NpuPack {
		/// <summary>The execution provider name its devices report (also the name it is registered under).</summary>
		public abstract string EpName { get; }
		public abstract string DisplayName { get; }
		public abstract string Description { get; }
		public abstract string ModelKey { get; }
		/// <summary>The plugin's version (an NPU check holds for it only); "" when it can't be told.</summary>
		public virtual string Version => "";
		/// <summary>Where compiled graphs are kept, under {ai}.</summary>
		public abstract string CacheFolderName { get; }
		/// <summary>
		/// True: compiled graphs are cached as an ONNX Runtime EP-context model (<see cref="OnnxEmbedder"/>).
		/// False: the plugin keeps its own cache in <see cref="CacheFolderName"/> (a provider option).
		/// </summary>
		public virtual bool UsesEpContextModel => false;
		/// <summary>
		/// Images per NPU run. NPUs only run the batch size their graph was compiled for, so a smaller last
		/// chunk is padded. 8 where it hasn't been measured.
		/// </summary>
		public virtual int Batch => 8;
		/// <summary>
		/// How Heiward sets the plugin up, where that changed what an NPU check finds ("batch 1, through vitisai-plugin"); ""
		/// where nothing did. Part of what a check holds for (<see cref="NpuComponents.CheckedPack"/>).
		/// </summary>
		public virtual string CheckedSetup => "";
		/// <summary>Per-run options that set how hard the NPU works at either pace; null to leave it to the plugin.</summary>
		public virtual Dictionary<string, string>? RunConfig(bool fullSpeed) => null;
		/// <summary>The pack's folders under {ai}, and one file there that shows the pack is complete.</summary>
		public abstract IReadOnlyList<string> Folders { get; }
		public abstract string KeyFile { get; }
		public abstract bool IsInstalled { get; }
		/// <summary>The plugin DLL to register with ONNX Runtime.</summary>
		public abstract string PluginLibraryPath();
		public abstract Dictionary<string, string> ProviderOptions(string cacheFolder);
		/// <summary>Which of the plugin's devices count: its NPU.</summary>
		public virtual bool Accepts(OrtHardwareDeviceType type) => type == OrtHardwareDeviceType.NPU;
		public abstract Task DownloadAsync(HttpClient http, IProgress<AiDownloadProgress>? progress, CancellationToken token);
		/// <summary>
		/// The vendor's own terms the pack comes under, beyond the open-source licenses the notices name, which setup names before
		/// it downloads the pack; null where there are none.
		/// </summary>
		public virtual string? LicenseName => null;
		/// <summary>Those terms' text (<see cref="LicenseName"/>), as the pack carries it: a PDF; null where there are none.</summary>
		public virtual Task<byte[]?> LicenseAsync(HttpClient http, CancellationToken token) => Task.FromResult<byte[]?>(null);

		protected static string Ai(string relative) => Path.Combine(AiComponents.AiFolder, relative);
	}

	/// <summary>
	/// Qualcomm Hexagon (Snapdragon X / X2): Qualcomm's QNN execution provider plugin (NuGet package
	/// Qualcomm.ML.OnnxRuntime.QNN, SHA256-pinned), of which only the win-arm64 HTP files are kept, in
	/// {ai}/qnn, with the package's license files (<see cref="NoticeFiles"/>). It runs the FP32 model in FP16 on the HTP;
	/// compiling takes ~5 s, loading the cached EP-context model ~0.2 s. Needs ONNX Runtime ≥ 1.24.
	/// </summary>
	internal sealed class QnnPack : NpuPack {
		public const string PackageVersion = "2.6.0";
		public const string QnnEpName = "QNNExecutionProvider";
		public const string QnnModelKey = "dinov2s-fp16";
		const string PackageSha256 = "c2fe66eeaf92a0cb89faef1d4d05c23b939896aeb9dcfa2261d8fe70b54b8103";
		const string PackageUrl = "https://api.nuget.org/v3-flatcontainer/qualcomm.ml.onnxruntime.qnn/2.6.0/qualcomm.ml.onnxruntime.qnn.2.6.0.nupkg";
		const string PackageNativeDir = "runtimes/win-arm64/native/";

		/// <summary>
		/// The HTP backend's files. Genie (LLMs), the GPU backend and the x64 builds in the
		/// package are not needed. V73 = Snapdragon X, V81 = Snapdragon X2.
		/// </summary>
		static readonly string[] QnnFiles = {
			"onnxruntime_providers_qnn.dll", "QnnHtp.dll", "QnnHtpPrepare.dll", "QnnSystem.dll", "QnnHtpNetRunExtensions.dll",
			"QnnHtpV73Stub.dll", "libQnnHtpV73Skel.so", "libqnnhtpv73.cat",
			"QnnHtpV81Stub.dll", "libQnnHtpV81Skel.so", "libqnnhtpv81.cat",
		};

		/// <summary>
		/// The package's license files, kept beside the files above: the plugin's MIT license (LICENSE), Qualcomm's AI Stack
		/// License, under which the HTP libraries come (Qualcomm_LICENSE.pdf), and the third-party notices. Qualcomm's terms ask
		/// that no notice is removed from what they cover. Not part of <see cref="IsInstalled"/>: a pack downloaded before
		/// they were kept isn't downloaded again for them (THIRD-PARTY-NOTICES.txt names both licenses).
		/// </summary>
		internal static readonly IReadOnlyDictionary<string, string> NoticeFiles = new Dictionary<string, string>(StringComparer.Ordinal) {
			["LICENSE"] = "LICENSE.txt",
			["Qualcomm_LICENSE.pdf"] = "Qualcomm_LICENSE.pdf",
			["ThirdPartyNotices.txt"] = "ThirdPartyNotices.txt",
		};

		/// <summary>The name a package entry is kept under in {ai}/qnn, or null for the entries left out.</summary>
		internal static string? Keep(string entry) =>
			NoticeFiles.TryGetValue(entry, out string? notice) ? notice
			: entry.StartsWith(PackageNativeDir, StringComparison.Ordinal) && QnnFiles.Contains(entry[PackageNativeDir.Length..]) ? entry[PackageNativeDir.Length..]
			: null;

		static string QnnFolder => Ai("qnn");

		public override string EpName => QnnEpName;
		public override string DisplayName => "Qualcomm Hexagon NPU";
		public override string Description => $"Qualcomm QNN {PackageVersion} + model, ~230 MB";
		public override string ModelKey => QnnModelKey;
		public override string Version => PackageVersion;
		public override string CacheFolderName => $"qnn-cache-{PackageVersion}";
		public override bool UsesEpContextModel => true;
		/// <summary>
		/// One image per run: the HTP's per-run cost is small next to the model, and its compiler handles a
		/// single image best. On a Snapdragon X2: 2.12 ms per image at batch 1, 4.91 at 2, 2.96 at 4, 2.52 at
		/// 8, 2.64 at 16, 5.09 at 32, with identical embeddings. Batch 1 also never pads, and compiles in half the time.
		/// </summary>
		public override int Batch => 1;
		public override IReadOnlyList<string> Folders => new[] { "qnn", CacheFolderName };
		public override string KeyFile => Path.Combine("qnn", "onnxruntime_providers_qnn.dll");
		public override bool IsInstalled => QnnFiles.All(f => File.Exists(Path.Combine(QnnFolder, f)));
		public override string PluginLibraryPath() => Path.Combine(QnnFolder, "onnxruntime_providers_qnn.dll");

		/// <summary>
		/// The HTP's clocks follow the scan's pace, run by run: burst when someone waits, power_saver in the
		/// background. Measured on a Snapdragon X2 (batch 1): 2.12 ms per image in burst, 3.20 in power_saver,
		/// which still embeds 300 images a second, several times what the decoders hand it.
		/// </summary>
		public override Dictionary<string, string> RunConfig(bool fullSpeed) =>
			new() { ["qnn.htp_perf_mode"] = fullSpeed ? "burst" : "power_saver" };

		/// <summary>FP16 on the HTP; burst clocks until the first run says otherwise (<see cref="RunConfig"/>).</summary>
		public override Dictionary<string, string> ProviderOptions(string cacheFolder) => new() {
			["backend_path"] = Path.Combine(QnnFolder, "QnnHtp.dll"),
			["htp_performance_mode"] = "burst",
			["enable_htp_fp16_precision"] = "1",
			// File-mapped weights are not supported for this graph; skip the failing first attempt.
			["disable_file_mapped_weights"] = "1",
		};

		public override Task DownloadAsync(HttpClient http, IProgress<AiDownloadProgress>? progress, CancellationToken token) =>
			NpuComponents.ExtractFromNuGetAsync(http, PackageUrl, PackageSha256, $"Qualcomm QNN {PackageVersion}", QnnFolder, Keep, progress, token);

		/// <summary>Qualcomm's terms for the HTP libraries, which count as accepted by downloading or using them.</summary>
		public const string AiStackLicense = "Qualcomm AI Stack License";
		const string LicenseEntry = "Qualcomm_LICENSE.pdf";
		/// <summary>Larger than any license: the package's PDF is 147,577 bytes.</summary>
		const long LicenseMaxBytes = 4 * 1024 * 1024;
		/// <summary>The PDF in the pinned package (read out of it on 2026-12-17): one read on its own is checked against it.</summary>
		internal const string LicenseSha256 = "EC1DCCFDCBA5C6E64126E84199B8362BF4999107BFA567EBE831DBB4C461692B";

		public override string? LicenseName => AiStackLicense;

		/// <summary>
		/// The copy kept beside the pack once it's downloaded (<see cref="NoticeFiles"/>); before that, the one in the pinned
		/// package on nuget.org, read out of it on its own (Qualcomm publishes it nowhere else): setup links it before it downloads.
		/// </summary>
		public override async Task<byte[]?> LicenseAsync(HttpClient http, CancellationToken token) {
			string kept = Path.Combine(QnnFolder, NoticeFiles[LicenseEntry]);
			if (File.Exists(kept)) return await File.ReadAllBytesAsync(kept, token);
			byte[]? pdf = await HttpRangeStream.ReadZipEntry(http, new Uri(PackageUrl), LicenseEntry, LicenseMaxBytes, token);
			if (pdf != null && !Convert.ToHexString(SHA256.HashData(pdf)).Equals(LicenseSha256, StringComparison.OrdinalIgnoreCase))
				throw new IOException($"{AiStackLicense} read from the package failed the integrity check.");
			return pdf;
		}
	}

	/// <summary>
	/// Intel AI Boost (Core Ultra): Intel's OpenVINO execution provider plugin (NuGet package
	/// Intel.ML.OnnxRuntime.EP.OpenVINO, SHA256-pinned), which carries the whole OpenVINO runtime, NPU
	/// compiler included, in {ai}/openvino. OpenVINO caches the compiled NPU graph itself (CACHE_DIR).
	/// </summary>
	internal sealed class OpenVinoPack(bool acceptCpu) : NpuPack {
		public const string PackageVersion = "1.7.0";
		const string PackageSha256 = "483c6ac2c268f8fc3dcbbd951fdb41ebf053456c6718d60941f50fb392dd794d";
		const string PackageUrl = "https://api.nuget.org/v3-flatcontainer/intel.ml.onnxruntime.ep.openvino/1.7.0/intel.ml.onnxruntime.ep.openvino.1.7.0.nupkg";
		const string PackageNativeDir = "runtimes/win-x64/native/";
		const string Marker = "pack.version";
		const string Plugin = "onnxruntime_providers_openvino_plugin.dll";

		static string Folder => Ai("openvino");

		public override string EpName => "OpenVINOExecutionProvider";
		public override string DisplayName => "Intel AI Boost NPU";
		public override string Description => $"Intel OpenVINO {PackageVersion} + model, ~210 MB";
		public override string ModelKey => "dinov2s-openvino-fp16";
		public override string Version => PackageVersion;
		public override string CacheFolderName => $"openvino-cache-{PackageVersion}";
		public override IReadOnlyList<string> Folders => new[] { "openvino", CacheFolderName };
		public override string KeyFile => Path.Combine("openvino", Plugin);

		public override bool IsInstalled {
			get {
				try {
					return new[] { Plugin, "openvino.dll", "openvino_intel_npu_plugin.dll", "openvino_onnx_frontend.dll" }
						.All(f => File.Exists(Path.Combine(Folder, f))) &&
						File.ReadAllText(Path.Combine(Folder, Marker)).Trim() == PackageVersion;
				}
				catch { return false; }
			}
		}

		public override string PluginLibraryPath() => Path.Combine(Folder, Plugin);

		/// <summary>
		/// OpenVINO picks FP16 on the NPU by itself; the compiled graph goes to the cache folder. The plugin takes the
		/// folder as the NPU's CACHE_DIR in load_config: it ignores the cache_dir option ("Provider option cache_dir is
		/// ignored"), which left the folder empty and every open compiling again unless the NPU driver's own cache in
		/// %LOCALAPPDATA%\Intel\NPU still held the graph (18 s against 0.8 s on a Core Ultra 5 225U, 2026-10-14).
		/// </summary>
		public override Dictionary<string, string> ProviderOptions(string cacheFolder) {
			Directory.CreateDirectory(cacheFolder);
			var config = new Dictionary<string, Dictionary<string, string>> { ["NPU"] = new() { ["CACHE_DIR"] = cacheFolder } };
			return new() { ["load_config"] = System.Text.Json.JsonSerializer.Serialize(config) };
		}

		public override bool Accepts(OrtHardwareDeviceType type) => type == OrtHardwareDeviceType.NPU || acceptCpu && type == OrtHardwareDeviceType.CPU;

		public override async Task DownloadAsync(HttpClient http, IProgress<AiDownloadProgress>? progress, CancellationToken token) {
			// Every native file: the plugin loads OpenVINO's device plugins and frontends by name.
			await NpuComponents.ExtractFromNuGetAsync(http, PackageUrl, PackageSha256, $"Intel OpenVINO {PackageVersion}", Folder,
				entry => entry.StartsWith(PackageNativeDir, StringComparison.Ordinal) && !entry.EndsWith('/') ? entry[PackageNativeDir.Length..] : null,
				progress, token);
			File.WriteAllText(Path.Combine(Folder, Marker), PackageVersion);
		}
	}

	/// <summary>
	/// A vendor plugin that Windows ML downloads and keeps updated (AMD's Vitis AI): Heiward downloads only
	/// Windows ML's catalog DLL (NuGet package Microsoft.Windows.AI.MachineLearning, SHA256-pinned) into
	/// {ai}/winml, and asks the catalog for the plugin. Windows 11 24H2 or later.
	/// </summary>
	internal sealed partial class WindowsMlPack : NpuPack {
		public const string PackageVersion = "2.4.89";
		const string PackageSha256 = "5c68ecfb947223267abf159a023f5192ad42725e4e9cc995e7c1470dd54dff63";
		const string PackageUrl = "https://api.nuget.org/v3-flatcontainer/microsoft.windows.ai.machinelearning/2.4.89/microsoft.windows.ai.machinelearning.2.4.89.nupkg";

		readonly string provider, epName, displayName, modelKey, cacheFolderName;
		readonly Func<string, Dictionary<string, string>> options;
		readonly int batch;
		readonly string? linkFolder;

		WindowsMlPack(string provider, string epName, string displayName, string modelKey, string cacheFolderName,
			Func<string, Dictionary<string, string>> options, int batch = 8, string? linkFolder = null) {
			this.provider = provider;
			this.epName = epName;
			this.displayName = displayName;
			this.modelKey = modelKey;
			this.cacheFolderName = cacheFolderName;
			this.options = options;
			this.batch = batch;
			this.linkFolder = linkFolder;
		}

		/// <summary>
		/// AMD Ryzen AI: Windows ML runs the FP32 model in BF16 on the NPU (all 650 of its operators); Vitis AI caches the
		/// compiled graph. The plugin is loaded through a junction in {ai} (<see cref="PluginLink"/>): from its own folder in
		/// WindowsApps, its compiler can't open itself and ends the process. One image per run: compiled for 8, the graph
		/// gives the first image of each run its embedding and the other seven wrong ones (cosine to FP32 on the CPU 0.17–0.27),
		/// with nothing to say so. At batch 1 on a Ryzen AI 7 350 (plugin 1.8.75.0, 2026-10-15): cosine to FP32 on the CPU
		/// ≥ 0.9979 (median 0.9986), 8–17 ms per image, a compile of about 75 s and a cached open of about 2 s.
		/// </summary>
		public static WindowsMlPack VitisAi() => new("VitisAI", "VitisAIExecutionProvider", "AMD Ryzen AI NPU", "dinov2s-vitisai-bf16", "vitisai-cache",
			cache => {
				Directory.CreateDirectory(cache);
				return new() { ["cache_dir"] = cache, ["cache_key"] = $"dinov2s_b{NpuComponents.NpuBatch}" };
			},
			batch: 1, linkFolder: "vitisai-plugin");

		/// <summary>Test mode: Qualcomm's plugin through Windows ML, so a Snapdragon PC exercises this path.</summary>
		public static WindowsMlPack QnnForTests() => new("QNN", QnnPack.QnnEpName, "Qualcomm Hexagon NPU (Windows ML)", "dinov2s-winml-qnn-fp16", "winml-qnn-cache",
			_ => new() { ["htp_performance_mode"] = "burst", ["enable_htp_fp16_precision"] = "1" });

		/// <summary>Windows ML's downloadable providers need Windows 11 24H2 (build 26100) or later.</summary>
		public static bool OsSupported => CoreUtils.IsWindows && Environment.OSVersion.Version.Build >= 26100;

		static string Folder => Ai("winml");
		static string CatalogDll => Path.Combine(Folder, WindowsMlCatalog.DllName);
		static string PackageNativeDir => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "runtimes/win-arm64/native/" : "runtimes/win-x64/native/";

		public override string EpName => epName;
		public override string DisplayName => displayName;
		public override string Description => $"Windows ML {PackageVersion} catalog (the {provider} plugin comes from Windows) + model";
		public override string ModelKey => modelKey;
		public override string CacheFolderName => cacheFolderName;
		public override int Batch => batch;
		public override string CheckedSetup => linkFolder != null ? $"batch {batch}, through {linkFolder}" : "";
		/// <summary>The junction isn't one of them: a copy of the pack makes its own, to its PC's plugin.</summary>
		public override IReadOnlyList<string> Folders => new[] { "winml", cacheFolderName };

		/// <summary>
		/// The plugin build Windows has installed ("1.8.75.0"), which Windows updates by itself; "" when it has none. The catalog
		/// says it only once the plugin is in this process (<see cref="WindowsMlCatalog.Provider.EnsureReady"/>): before that the
		/// plugin is NotReady, with no version and no library path (Windows ML 2.4.89, plugin 1.8.75.0, 2026-10-15). So the agent
		/// keyed the NPU's check "VitisAIExecutionProvider" and the probe that ran it "VitisAIExecutionProvider 1.8.75.0", and a
		/// check never held. The plugin is added first (it's installed: 1–2 ms), as a scan's first NPU session adds it anyway.
		/// </summary>
		public override string Version {
			get {
				if (!File.Exists(CatalogDll)) return "";
				try {
					using var catalog = new WindowsMlCatalog(CatalogDll);
					if (catalog.Find(epName) is not { } p || p.State == WindowsMlCatalog.ReadyState.NotPresent) return "";
					if (p.State == WindowsMlCatalog.ReadyState.NotReady) p.EnsureReady();
					return VersionOf(p);
				}
				catch (Exception e) {
					Logger.Instance.Info($"Windows ML couldn't say its {provider} plugin's version: {e.Message}");
					return "";
				}
			}
		}
		public override string KeyFile => Path.Combine("winml", WindowsMlCatalog.DllName);

		/// <summary>The catalog DLL is here and Windows has the plugin (it may still need adding to this process).</summary>
		public override bool IsInstalled {
			get {
				if (!File.Exists(CatalogDll)) return false;
				try {
					using var catalog = new WindowsMlCatalog(CatalogDll);
					return catalog.Find(epName) is { } p && p.State != WindowsMlCatalog.ReadyState.NotPresent;
				}
				catch (Exception e) {
					Logger.Instance.Info($"Windows ML catalog unavailable: {e.Message}");
					return false;
				}
			}
		}

		public override string PluginLibraryPath() {
			using var catalog = new WindowsMlCatalog(CatalogDll);
			WindowsMlCatalog.Provider p = catalog.Find(epName) ?? throw new InvalidOperationException($"Windows ML offers no {provider} provider for this PC.");
			p.EnsureReady(); // quick once installed: adds the plugin's package to this process
			string path = p.LibraryPath;
			if (linkFolder != null)
				path = PluginLink.Through(path, Ai(linkFolder));
			Logger.Instance.Info($"Windows ML {provider} plugin {VersionOf(p)}: {path}");
			return path;
		}

		/// <summary>
		/// A plugin's version once it's in this process: the catalog's, else the one in its package's full name. The entry that
		/// was found before <see cref="WindowsMlCatalog.Provider.EnsureReady"/> has its library path after it, but still no
		/// version. The package's version is the one the catalog gives an entry found after. The DLL's own file version is
		/// another number (1.8.0.6 in package 1.8.75.0).
		/// </summary>
		static string VersionOf(WindowsMlCatalog.Provider p) => p.Version is { Length: > 0 } v ? v : PackageVersionIn(p.LibraryPath);

		/// <summary>
		/// The version in the full name of the package folder that holds <paramref name="libraryPath"/>, the nearest one up
		/// ("…\WindowsApps\Microsoft.WinML.AMD.NPU.EP.Framework.2_1.8.75.0_x64__8wekyb3d8bbwe\ExecutionProvider\…" gives
		/// "1.8.75.0"); "" when no folder on the path is one. A full name is name_version_architecture_resource_publisher ID.
		/// </summary>
		internal static string PackageVersionIn(string? libraryPath) {
			string[] parts = (libraryPath ?? "").Split('\\', '/');
			for (int i = parts.Length - 2; i >= 0; i--) // the folders, nearest first
				if (PackageFullName().Match(parts[i]) is { Success: true } m) return m.Groups["version"].Value;
			return "";
		}

		[GeneratedRegex(@"^[A-Za-z0-9.\-]+_(?<version>\d{1,5}\.\d{1,5}\.\d{1,5}\.\d{1,5})_[A-Za-z0-9]*_[^_]*_[a-z0-9]{13}$", RegexOptions.CultureInvariant)]
		private static partial Regex PackageFullName();

		public override Dictionary<string, string> ProviderOptions(string cacheFolder) => options(cacheFolder);

		public override async Task DownloadAsync(HttpClient http, IProgress<AiDownloadProgress>? progress, CancellationToken token) {
			if (!File.Exists(CatalogDll))
				await NpuComponents.ExtractFromNuGetAsync(http, PackageUrl, PackageSha256, $"Windows ML {PackageVersion}", Folder,
					entry => entry == PackageNativeDir + WindowsMlCatalog.DllName ? WindowsMlCatalog.DllName : null, progress, token);
			await Task.Run(() => {
				using var catalog = new WindowsMlCatalog(CatalogDll);
				WindowsMlCatalog.Provider p = catalog.Find(epName)
					?? throw new InvalidOperationException($"Windows ML offers no {provider} provider for this PC (check the NPU driver).");
				p.EnsureReady(); // Windows downloads and installs it: seconds to minutes
			}, token);
		}
	}
}
