using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace HEI.Agent.Tests;

/// <summary>
/// Heiward's demo (HEIWARD_DEMO=1, <see cref="DemoMode"/>), run as hei runs: in a process of its own, so its made-up PC
/// never stands in for this one in the other tests. It shows nothing of this PC, and changes nothing.
/// </summary>
public sealed class DemoModeTests : IClassFixture<DemoModeTests.Demo> {
	readonly Demo demo;

	public DemoModeTests(Demo demo) => this.demo = demo;

	/// <summary>hei in demo mode on a free port, its temp folder (and so its data folder) one of the test's own.</summary>
	public class Demo : IAsyncLifetime {
		public string Temp { get; } = Path.Combine(Path.GetTempPath(), "hei-demo-test-" + Guid.NewGuid().ToString("N")[..8]);
		public int Port { get; } = FreePort();
		public HttpClient Http { get; private set; } = null!;
		Process? hei;

		/// <summary>What else hei's environment has (none here).</summary>
		protected virtual IReadOnlyDictionary<string, string>? Environment => null;

		public async Task InitializeAsync() {
			Directory.CreateDirectory(Temp);
			hei = Start(Temp, Environment, "serve", "--no-browser", "--port", Port.ToString());
			Http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{Port}/"), Timeout = TimeSpan.FromSeconds(30) };
			var until = DateTime.UtcNow.AddSeconds(90);
			while (true) {
				try {
					using var ping = JsonDocument.Parse(await Http.GetStringAsync("api/ping"));
					if (ping.RootElement.GetProperty("demo").GetBoolean()) return;
				}
				catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
				if (hei.HasExited) throw new InvalidOperationException($"hei ended ({hei.ExitCode}): {await hei.StandardError.ReadToEndAsync()}");
				if (DateTime.UtcNow > until) throw new TimeoutException("The demo's page didn't come up.");
				await Task.Delay(250);
			}
		}

		public async Task DisposeAsync() {
			Http?.Dispose();
			if (hei != null) {
				try { if (!hei.HasExited) hei.Kill(entireProcessTree: true); }
				catch (InvalidOperationException) { }
				await hei.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)).ContinueWith(_ => { });
				hei.Dispose();
			}
			for (int i = 0; i < 20 && Directory.Exists(Temp); i++) {
				try { Directory.Delete(Temp, recursive: true); }
				catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(250); }
			}
		}

		/// <summary>The demo's data folder (heiward-demo-…, in its temp folder).</summary>
		public string Home => Directory.GetDirectories(Temp, "heiward-demo-*").Single();
	}

	/// <summary>
	/// The demo with a folder of real pictures (<see cref="DemoMode.PicturesSwitch"/>): photo-1.jpg and movie.jpg, made-up
	/// bytes the page is given as they are, and nothing for the other pictures.
	/// </summary>
	public sealed class DemoWithPictures : Demo {
		public static readonly byte[] Photo = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9];
		public static readonly byte[] Movie = [0xFF, 0xD8, 0xFF, 0xE0, 7, 8, 9, 0xFF, 0xD9];

		public string Pictures => Path.Combine(Temp, "pictures");

		protected override IReadOnlyDictionary<string, string> Environment {
			get {
				Directory.CreateDirectory(Pictures);
				File.WriteAllBytes(Path.Combine(Pictures, "photo-1.jpg"), Photo);
				File.WriteAllBytes(Path.Combine(Pictures, "movie.jpg"), Movie);
				return new Dictionary<string, string> { [DemoMode.PicturesSwitch] = Pictures };
			}
		}
	}

	/// <summary>hei, as the test's build has it beside the tests, with HEIWARD_DEMO=1 and its temp folder in <paramref name="temp"/>.</summary>
	internal static Process Start(string temp, params string[] args) => Start(temp, null, args);

	/// <summary>The same, with <paramref name="environment"/> in its environment too.</summary>
	internal static Process Start(string temp, IReadOnlyDictionary<string, string>? environment, params string[] args) {
		var psi = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "hei.exe")) {
			UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
		};
		foreach (string a in args) psi.ArgumentList.Add(a);
		psi.Environment["HEIWARD_DEMO"] = "1";
		psi.Environment["TMP"] = temp;
		psi.Environment["TEMP"] = temp;
		// The runtime these tests run on, wherever it's installed.
		psi.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
		foreach (var (name, value) in environment ?? new Dictionary<string, string>()) psi.Environment[name] = value;
		return Process.Start(psi)!;
	}

	static int FreePort() {
		var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		int port = ((IPEndPoint)listener.LocalEndpoint).Port;
		listener.Stop();
		return port;
	}

	/// <summary>Every string in the JSON, property names too.</summary>
	static IEnumerable<string> Strings(JsonElement e) {
		switch (e.ValueKind) {
			case JsonValueKind.String: yield return e.GetString()!; break;
			case JsonValueKind.Array: foreach (var i in e.EnumerateArray()) foreach (string s in Strings(i)) yield return s; break;
			case JsonValueKind.Object:
				foreach (var p in e.EnumerateObject()) {
					yield return p.Name;
					foreach (string s in Strings(p.Value)) yield return s;
				}
				break;
		}
	}

	/// <summary>
	/// What would say whose PC this is, each with what it is: the account's name and folders, the PC's name, the temp folder
	/// (the demo's data folder is in it), this checkout, and the drives' own names. But for the names that say nothing of
	/// whose PC it is, because they are words the demo says of its own: the made-up PC's drives (Windows, Media and Backup),
	/// and Temp, which GitHub's Windows runners call their D: drive and the page says of its own things (the Temp folder,
	/// developer files of the "temp" kind, the tempUntouchedDays setting).
	/// </summary>
	List<(string What, string Value)> ThisPc() {
		var found = new List<(string What, string Value)> {
			("the account's name", Environment.UserName), ("the PC's name", Environment.MachineName),
			("the account's folder", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
			("the account's local app data", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
			("the temp folder", Path.GetTempPath().TrimEnd('\\')), ("the demo's temp folder", demo.Temp),
			("the tests' folder", AppContext.BaseDirectory.TrimEnd('\\')), ("the current folder", Environment.CurrentDirectory),
		};
		foreach (DriveInfo d in DriveInfo.GetDrives()) {
			try {
				if (d.IsReady && d.VolumeLabel is { Length: >= 3 } label && label is not ("Windows" or "Media" or "Backup" or "Temp"))
					found.Add(($"the label of drive {d.Name.TrimEnd('\\')}", label));
			}
			catch (IOException) { }
			catch (UnauthorizedAccessException) { }
		}
		return found.Where(f => f.Value.Length >= 3).DistinctBy(f => f.Value, StringComparer.OrdinalIgnoreCase).ToList();
	}

	/// <summary>Fails, naming the string and what of this PC it holds, if any of <paramref name="strings"/> holds something of <see cref="ThisPc"/>.</summary>
	void HoldsNothingOfThisPc(string where, IEnumerable<string> strings) {
		var all = strings.ToList();
		foreach (var (what, mine) in ThisPc()) {
			string? hit = all.FirstOrDefault(s => s.Contains(mine, StringComparison.OrdinalIgnoreCase));
			Assert.True(hit is null, $"{where} holds \"{hit}\", which holds \"{mine}\", {what}.");
		}
	}

	[Theory]
	[InlineData("api/state")]
	[InlineData("api/ping")]
	[InlineData("api/glance")]
	[InlineData("api/progress")]
	[InlineData("api/dev")]
	[InlineData("api/dev/pulls")]
	[InlineData("api/tree?path=C:%5C")]
	[InlineData("api/tree?path=C:%5CUsers%5Calex%5CPictures%5CPhone%20backup")]
	[InlineData("api/sizes?path=C:%5C&path=D:%5C&path=E:%5C")]
	public async Task Answers_HoldNothingOfThisPc(string url) {
		using var doc = JsonDocument.Parse(await demo.Http.GetStringAsync(url));
		HoldsNothingOfThisPc(url, Strings(doc.RootElement));
	}

	[Fact]
	public async Task Settings_HoldNothingOfThisPc() {
		string settings = File.ReadAllText(Path.Combine(demo.Home, "settings.json"));
		using var doc = JsonDocument.Parse(settings);
		HoldsNothingOfThisPc("settings.json", Strings(doc.RootElement));
		// The settings the page shows, with developer mode on (the file's path among them): the made-up PC's.
		using var state = JsonDocument.Parse(await demo.Http.GetStringAsync("api/state"));
		JsonElement config = state.RootElement.GetProperty("config");
		Assert.Equal(@"C:\Users\alex\AppData\Local\Heiward\settings.json", config.GetProperty("path").GetString());
		Assert.Equal([@"C:\", @"D:\", @"E:\"], config.GetProperty("folders").EnumerateArray().Select(f => f.GetString()));
		Assert.Equal(11, config.GetProperty("fullSpeedCores").GetInt32());
	}

	[Fact]
	public async Task State_IsTheMadeUpPcs() {
		using var doc = JsonDocument.Parse(await demo.Http.GetStringAsync("api/state"));
		JsonElement s = doc.RootElement;
		Assert.Equal(["Windows (C:)", "Media (D:)", "Backup (E:)"], s.GetProperty("drives").EnumerateArray().Select(d => d.GetProperty("name").GetString()));
		Assert.Equal("1.12.7", s.GetProperty("about").GetProperty("build").GetString());
		Assert.True(s.GetProperty("about").GetProperty("store").GetBoolean());
		Assert.Equal("Intel AI Boost NPU", s.GetProperty("setup").GetProperty("npuName").GetString());
		Assert.Equal(["Intel(R) Arc(TM) Graphics", "NVIDIA GeForce RTX 4070 Laptop GPU"],
			s.GetProperty("gpu").GetProperty("cards").EnumerateArray().Select(c => c.GetProperty("key").GetString()));
		// The Dev Drives card: the job on and armed, with the made-up disks.
		JsonElement dd = s.GetProperty("devDrives");
		Assert.True(dd.GetProperty("on").GetBoolean());
		Assert.True(dd.GetProperty("armed").GetBoolean());
		Assert.Equal(["Code", "Packages"], dd.GetProperty("disks").EnumerateArray().Select(d => d.GetProperty("name").GetString()));
		Assert.Equal([@"D:\DevDrives\code.vhdx", @"D:\DevDrives\packages.vhdx"], dd.GetProperty("disks").EnumerateArray().Select(d => d.GetProperty("file").GetString()));
		// About 11.5 GB to free: the copies, the developer files checked, and the Recycle Bin.
		double reclaim = s.GetProperty("glance").GetProperty("reclaim").GetProperty("total").GetInt64() / (double)(1L << 30);
		Assert.InRange(reclaim, 11.45, 11.55);
		Assert.Equal(63, s.GetProperty("totals").GetProperty("groups").GetInt32());
		Assert.Null(s.GetProperty("remote").GetString());
	}

	[Fact]
	public async Task Thumbnails_AreDrawnPictures_WithNothingThatRuns() {
		using var doc = JsonDocument.Parse(await demo.Http.GetStringAsync("api/state"));
		JsonElement set = doc.RootElement.GetProperty("pending")[0];
		using var res = await demo.Http.GetAsync($"api/thumb/{set.GetProperty("key").GetString()}/0");
		Assert.Equal(HttpStatusCode.OK, res.StatusCode);
		Assert.Equal("image/svg+xml", res.Content.Headers.ContentType?.MediaType);
		string svg = await res.Content.ReadAsStringAsync();
		Assert.StartsWith("<svg ", svg);
		Assert.DoesNotContain("<script", svg, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("href", svg, StringComparison.OrdinalIgnoreCase);
	}

	[Theory]
	[InlineData("api/scan")]
	[InlineData("api/scan/drive")]
	[InlineData("api/settings")]
	[InlineData("api/devdrives")]
	[InlineData("api/groups/0123456789abcdef/recycle")]
	[InlineData("api/groups/0123456789abcdef/keep")]
	[InlineData("api/history/clear")]
	[InlineData("api/dev/items/0123456789abcdef/clean")]
	[InlineData("api/dev/scan")]
	[InlineData("api/agent/pause")]
	[InlineData("api/quit")]
	[InlineData("api/uninstall")]
	[InlineData("api/setup")]
	public async Task EveryPost_IsRefused(string url) {
		long decisions = await Decisions();
		using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
		using var res = await demo.Http.SendAsync(request);
		Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
		using var body = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
		Assert.Equal("This is a demo: nothing changes.", body.RootElement.GetProperty("error").GetString());
		Assert.Equal(decisions, await Decisions());
	}

	async Task<long> Decisions() {
		using var doc = JsonDocument.Parse(await demo.Http.GetStringAsync("api/state"));
		return doc.RootElement.GetProperty("totals").GetProperty("decisions").GetInt64();
	}

	[Fact]
	public async Task AnotherHost_IsRefused() {
		using var request = new HttpRequestMessage(HttpMethod.Get, "api/state");
		request.Headers.Host = "example.com";
		using var res = await demo.Http.SendAsync(request);
		Assert.Equal(HttpStatusCode.MisdirectedRequest, res.StatusCode);
	}

	[Theory]
	[InlineData("scan")]
	[InlineData("install")]
	[InlineData("dev")]
	public async Task OtherCommands_DoNotRun(string command) {
		string temp = Path.Combine(Path.GetTempPath(), "hei-demo-cmd-" + Guid.NewGuid().ToString("N")[..8]);
		Directory.CreateDirectory(temp);
		try {
			using Process p = Start(temp, command);
			await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
			Assert.Equal(2, p.ExitCode);
			Assert.Contains("demo", await p.StandardError.ReadToEndAsync());
			// Refused before anything was made: no data folder.
			Assert.Empty(Directory.GetDirectories(temp));
		}
		finally {
			Directory.Delete(temp, recursive: true);
		}
	}
}

/// <summary>Without HEIWARD_DEMO=1, the demo is off: no made-up PC, and every hook does what it always did.</summary>
public sealed class DemoSwitchTests {
	[Fact]
	public void Off_WithoutTheSwitch() {
		Assert.Null(Environment.GetEnvironmentVariable(DemoMode.Switch));
		Assert.False(DemoMode.Asked);
		Assert.Null(DemoMode.World);
	}

	[Theory]
	[InlineData("0")]
	[InlineData("true")]
	[InlineData("yes")]
	[InlineData(" 1")]
	[InlineData("")]
	public void OnlyOne_TurnsItOn(string value) {
		string? before = Environment.GetEnvironmentVariable(DemoMode.Switch);
		try {
			Environment.SetEnvironmentVariable(DemoMode.Switch, value);
			Assert.False(DemoMode.Asked);
			Environment.SetEnvironmentVariable(DemoMode.Switch, "1");
			Assert.True(DemoMode.Asked);
			// Asking isn't running: only hei's start runs it, so nothing here stands in for this PC.
			Assert.Null(DemoMode.World);
		}
		finally {
			Environment.SetEnvironmentVariable(DemoMode.Switch, before);
		}
	}

	[Fact]
	public void TheHooks_ReadThisPc_WithTheDemoOff() {
		string folder = Path.Combine(Path.GetTempPath(), "hei-demo-off-" + Guid.NewGuid().ToString("N")[..8]);
		Directory.CreateDirectory(folder);
		try {
			var cfg = new AgentConfig { ScanAllDrives = false, Folders = [folder] };
			// The folder asked for, as this PC has it: not the made-up PC's drives.
			Assert.Equal(RealPath.Of(folder), Assert.Single(ScanScope.Roots(cfg)), ignoreCase: true);
			var drives = ExplorerView.Drives(new AgentConfig(), null, [], devBuild: false, lastRead: new Dictionary<string, DateTime>());
			Assert.DoesNotContain(drives, d => d.Name == "Media (D:)" && d.TotalBytes == 2_000_398_934_016);
			Assert.Contains(drives, d => string.Equals(d.Root, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase));
		}
		finally {
			Directory.Delete(folder, recursive: true);
		}
	}
}

/// <summary>The demo with a folder of real pictures: the sets' thumbnails are those pictures, and the drawn ones where it has none.</summary>
public sealed class DemoPicturesTests : IClassFixture<DemoModeTests.DemoWithPictures> {
	readonly DemoModeTests.DemoWithPictures demo;

	public DemoPicturesTests(DemoModeTests.DemoWithPictures demo) => this.demo = demo;

	async Task<(string Type, byte[] Body)> Thumb(string key, int index) {
		using var res = await demo.Http.GetAsync($"api/thumb/{key}/{index}");
		Assert.Equal(HttpStatusCode.OK, res.StatusCode);
		return (res.Content.Headers.ContentType!.MediaType!, await res.Content.ReadAsByteArrayAsync());
	}

	async Task IsJpeg(byte[] expected, string key, int index) {
		var (type, body) = await Thumb(key, index);
		Assert.Equal("image/jpeg", type);
		Assert.Equal(expected, body);
	}

	[Fact]
	public async Task Thumbnails_AreTheFolders_Pictures() {
		using var doc = JsonDocument.Parse(await demo.Http.GetStringAsync("api/state"));
		var sets = doc.RootElement.GetProperty("pending").EnumerateArray()
			.Select(g => (Key: g.GetProperty("key").GetString()!, Paths: g.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("path").GetString()!).ToList()))
			.ToList();
		// The film and its 720p copy: both its frame.
		var film = sets.Single(g => g.Paths.Any(p => p.Contains("Big Buck Bunny")));
		for (int i = 0; i < film.Paths.Count; i++) await IsJpeg(DemoModeTests.DemoWithPictures.Movie, film.Key, i);
		// Every plain copy's photo, from the one photo there: the photos are taken in turn.
		foreach (var copies in sets.Where(g => g.Paths.Any(p => p.Contains(@"\Phone backup\") && p.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))).Take(3))
			await IsJpeg(DemoModeTests.DemoWithPictures.Photo, copies.Key, 1);
		// A look-alike set, which the folder has no pictures for: drawn.
		var alike = sets.First(g => g.Paths.Count == 3);
		var (type, body) = await Thumb(alike.Key, 0);
		Assert.Equal("image/svg+xml", type);
		Assert.StartsWith("<svg ", Encoding.UTF8.GetString(body));
	}
}
