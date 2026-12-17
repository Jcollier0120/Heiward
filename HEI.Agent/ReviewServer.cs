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
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using HEI.Core.AI;
using HEI.Core.Utils;

namespace HEI.Agent {
	/// <param name="Batch">Set when the page cleans a whole folder (<paramref name="Folder"/>) set by set: one History row for them all.</param>
	sealed record RecycleRequest(List<string> Paths, string? Batch = null, string? Folder = null);
	sealed record SkipRequest(List<string> Keys, string? Batch, string? Folder);
	sealed record BatchRequest(string Batch);
	/// <summary>"Have &lt;PC&gt; scan this PC": the other PC on the Estate, by its id, and its name.</summary>
	sealed record RemoteScanRequest(string Pc, string Name);
	/// <param name="Gpu">The graphics card for GPU work, by name (<see cref="AgentConfig.Gpu"/>); "" for Windows' default.</param>
	/// <param name="GameMode">Heiward's own game mode switch (<see cref="AgentConfig.GameMode"/>), unless Manor decides it.</param>
	/// <param name="AutoUpdate">Update by itself (<see cref="AgentConfig.AutoUpdate"/>): the copy from GitHub, when nothing else updates it.</param>
	sealed record SettingsRequest(bool? KeepHistory, string? ScanSpeed, bool? MoreMemory = null, bool? DeveloperMode = null, string? Gpu = null,
		bool? GameMode = null, bool? AutoUpdate = null);
	/// <param name="Minutes">How long; null: until the user resumes.</param>
	sealed record PauseRequest(int? Minutes);
	/// <param name="Every">The card's choice of how often: "off", or 0 (whenever enough can come back) to 7 days (<see cref="DevDrives.SetEvery"/>).</param>
	sealed record DevDrivesRequest(bool On, bool Update = false, string? Every = null);
	sealed record FolderOverrideRequest(string Path, bool Include, string? RemoveRule);
	/// <param name="OnRequest">Scanned only when asked (<see cref="AgentConfig.OnRequestDrives"/>), or automatically again.</param>
	sealed record DriveRequest(string Root, bool OnRequest = false);
	/// <param name="SlotUtc">The next scheduled scan as the page showed it, to be brought forward.</param>
	sealed record BumpRequest(DateTime? SlotUtc);
	sealed record FolderScanRequest(string Path);
	/// <param name="Open">For a folder: open it, rather than show it selected in the folder it's in.</param>
	sealed record RevealRequest(string? Path, bool Open = false);
	sealed record AutoHoldRequest(string Target, bool Hold);
	sealed record AutoAllowRequest(string Pair, bool Allow);
	/// <param name="KeepData">Keep the settings and the report, for if Heiward is installed again; false deletes them too (--purge).</param>
	sealed record UninstallRequest(bool KeepData = true);

	/// <summary>
	/// The review page on http://127.0.0.1:{port}. LOCAL ONLY, AND THE BUTTONS ARE GUARDED:
	/// <list type="bullet">
	/// <item>It answers only programs of the Windows account it runs as (<see cref="PageAccount"/>): another account on
	/// this PC gets nothing, not even the page and its token. That account's own Heiward has a page of its own.</item>
	/// <item>It binds the loopback address only, and answers only requests whose Host is its own
	/// (a DNS-rebinding page can't talk to it).</item>
	/// <item>Every action (POST) needs the token that exists only inside the page this process served,
	/// and a same-origin Origin header, so no other web page can press a button.</item>
	/// <item>Thumbnails are served only for files in the current report — never for an arbitrary path.</item>
	/// </list>
	/// It stays up, as every agent's page does: it's how Heiward is reached, scans or no scans ('hei pause' stops
	/// those, not the page). Only another copy's installer (/api/quit) or stopping this copy's processes ends it;
	/// the sign-in task, each scheduled scan and each install start it again (<see cref="EnsureRunningInBackground"/>).
	/// </summary>
	static partial class ReviewServer {
		/// <param name="uninstaller">What a game's Uninstall reads and opens with: Windows' registry and shell, unless a test gives
		/// a fake registry and a recorder (no test ever starts an uninstaller).</param>
		/// <param name="caller">Who is at the other end of a connection (its remote end, then the page's own): its process and that
		/// process's account, from Windows' TCP table (<see cref="PageAccount.Caller"/>), unless a test says another account calls.</param>
		public static async Task<int> RunAsync(AgentConfig cfg, bool openBrowser, CancellationToken ct, GameUninstaller? uninstaller = null,
			Func<IPEndPoint, IPEndPoint, (int? Pid, string? Sid)>? caller = null) {
			caller ??= (remote, local) => PageAccount.Caller(remote.Address, remote.Port, local.Address, local.Port);
			// The Store version standing aside for Castellan's copy (CastellanCopy): a page that says so, on a free port of its
			// own, so it never stops or stands in for that copy's page; the one it started last, when that's still up.
			bool aside = CastellanCopy.StoreStandsAside;
			if (aside && CastellanCopy.PagePort() is int asidePort && await IsUpAsync(asidePort, fromStore: true)) {
				Console.WriteLine($"Heiward's page is already running: {PageUrl(asidePort)}");
				if (openBrowser) OpenBrowser(asidePort);
				return 0;
			}
			// Another account's page on the review page's port (more than one account signs in on this PC): this account's
			// moves to one of its own, kept in settings.json.
			int port = aside ? CastellanCopy.FreePort() : OwnPort(cfg);
			var actions = new CleanupActions(cfg, automatic: false);
			uninstaller ??= GameUninstaller.Windows();
			if (!aside && await IsUpAsync(port)) {
				Console.WriteLine($"The review page is already running: {PageUrl(port)}");
				if (openBrowser) OpenBrowser(port);
				return 0;
			}
			string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
			// heiward.localhost is the name the page is opened under: browsers resolve every *.localhost name to
			// this PC themselves (no hosts file, no admin rights), so no DNS answer can point it anywhere else.
			var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { $"{HostName}:{port}", $"127.0.0.1:{port}", $"localhost:{port}" };

			var builder = WebApplication.CreateSlimBuilder();
			builder.Logging.ClearProviders();
			// Each connection's caller is told once, as it's accepted: whose program opened it (PageAccount). Its requests
			// are answered, or refused below, by that.
			var callers = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
			builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, port, listen => listen.Use(next => async connection => {
				callers[connection.ConnectionId] = FromThisAccount(connection.RemoteEndPoint, connection.LocalEndPoint, caller);
				try { await next(connection); }
				finally { callers.TryRemove(connection.ConnectionId, out _); }
			})));
			var app = builder.Build();

			app.Use(async (ctx, next) => {
				bool thisAccount = callers.TryGetValue(ctx.Connection.Id, out bool told) ? told
					: FromThisAccount(ctx.Connection.RemoteIpAddress is { } ip ? new IPEndPoint(ip, ctx.Connection.RemotePort) : null,
						ctx.Connection.LocalIpAddress is { } own ? new IPEndPoint(own, ctx.Connection.LocalPort) : null, caller);
				if (!thisAccount) {
					ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
					ctx.Response.ContentType = "text/plain; charset=utf-8";
					ctx.Response.Headers.CacheControl = "no-store";
					await ctx.Response.WriteAsync(AnotherAccountsPage);
					return;
				}
				if (!hosts.Contains(ctx.Request.Host.Value ?? "")) {
					ctx.Response.StatusCode = StatusCodes.Status421MisdirectedRequest;
					return;
				}
				if (HttpMethods.IsPost(ctx.Request.Method)) {
					string? origin = ctx.Request.Headers.Origin;
					bool sameOrigin = origin == null || hosts.Any(h => origin.Equals("http://" + h, StringComparison.OrdinalIgnoreCase));
					if (!sameOrigin || ctx.Request.Headers["X-Agent-Token"] != token) {
						ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
						return;
					}
				}
				ctx.Response.Headers.XContentTypeOptions = "nosniff";
				ctx.Response.Headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self'; style-src 'self'; script-src 'self'; frame-ancestors 'none'";
				// The report, decisions and index stay parsed in memory while the page is in use, and only then (KeptFiles).
				if (KeptFiles.FromThePage(ctx.Request.Path)) KeptFiles.PageUsed(DateTime.UtcNow);
				await next();
			});

			// With Manor installed, "Back to <manor>" and Manor's theme, read fresh so a change there shows on the next load: see Manor.
			app.MapGet("/", (HttpContext ctx) => {
				ctx.Response.Headers.CacheControl = "no-cache";
				return Results.Content(Manor.Stamp(Asset("index.html").Replace("__AGENT_TOKEN__", token), Manor.Load()), "text/html; charset=utf-8");
			});
			// Revalidated on every load, so an updated agent's page never runs yesterday's script.
			app.MapGet("/app.js", (HttpContext ctx) => { ctx.Response.Headers.CacheControl = "no-cache"; return Results.Content(Asset("app.js"), "text/javascript; charset=utf-8"); });
			app.MapGet("/app.css", (HttpContext ctx) => { ctx.Response.Headers.CacheControl = "no-cache"; return Results.Content(Asset("app.css"), "text/css; charset=utf-8"); });
			// The tab icon. Its own policy lets its <style> (light and dark colours) apply; it holds no script.
			app.MapGet("/favicon.svg", (HttpContext ctx) => {
				ctx.Response.Headers.CacheControl = "no-cache";
				ctx.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'";
				return Results.Content(Asset("favicon.svg"), "image/svg+xml");
			});
			// Manor's icon, for "Back to <manor>" (ManorIcon): an SVG with nothing in it that runs, and its own policy as the tab icon has.
			app.MapGet("/manor-icon.svg", async (HttpContext ctx) => {
				ctx.Response.Headers.CacheControl = "no-cache";
				ctx.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:";
				return Results.Content(await ManorIcon.GetAsync(), "image/svg+xml");
			});
			// The setup's pictures (tools/art/make-art.mjs): SVGs with nothing in them that runs, their icons inlined as data: images.
			app.MapGet("/setup/{name}", (HttpContext ctx, string name) => {
				if (!SetupArtName().IsMatch(name) || SetupArt(name) is not string svg) return Results.NotFound();
				ctx.Response.Headers.CacheControl = "no-cache";
				ctx.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:";
				return Results.Content(svg, "image/svg+xml");
			});
			app.MapGet("/theme.js", (HttpContext ctx) => { ctx.Response.Headers.CacheControl = "no-cache"; return Results.Content(Asset("theme.js"), "text/javascript; charset=utf-8"); });
			app.MapGet("/tour.js", (HttpContext ctx) => { ctx.Response.Headers.CacheControl = "no-cache"; return Results.Content(Asset("tour.js"), "text/javascript; charset=utf-8"); });
			// Back and Forward by page, not by folder (wwwroot/trail.js), before app.js.
			app.MapGet("/trail.js", (HttpContext ctx) => { ctx.Response.Headers.CacheControl = "no-cache"; return Results.Content(Asset("trail.js"), "text/javascript; charset=utf-8"); });
			// About's links: the GNU AGPL's full text and the third-party notices, as this hei.exe carries them (LicenseTexts).
			app.MapGet("/license.txt", () => Results.Bytes(LicenseTexts.Read(LicenseTexts.License), "text/plain; charset=utf-8"));
			app.MapGet("/third-party-notices.txt", () => Results.Bytes(LicenseTexts.Read(LicenseTexts.Notices), "text/plain; charset=utf-8"));
			// The NPU pack's own terms (Qualcomm's AI Stack License), which setup names before it downloads the pack: the PDF the
			// pack carries, kept with it, or read out of the package on its own before then (NpuComponents.PackLicenseAsync).
			app.MapGet("/npu-license.pdf", async (HttpContext ctx) => {
				byte[]? pdf;
				try { pdf = await NpuComponents.PackLicenseAsync(ctx.RequestAborted); }
				catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or TaskCanceledException && !ctx.RequestAborted.IsCancellationRequested) {
					AgentPaths.AppendLog($"npu license: couldn't be read: {e.Message}");
					return Results.Text($"The {NpuComponents.PackLicenseName}'s text couldn't be fetched just now ({e.Message}). " +
						"Try again in a moment; once the NPU pack is downloaded, its copy is kept with it.", "text/plain; charset=utf-8", statusCode: 502);
				}
				if (pdf == null) return Results.NotFound();
				ctx.Response.Headers.CacheControl = "no-cache";
				ctx.Response.Headers.XContentTypeOptions = "nosniff";
				ctx.Response.Headers.ContentDisposition = $"inline; filename=\"{NpuComponents.PackLicenseName}.pdf\"";
				return Results.Bytes(pdf, "application/pdf");
			});
			app.MapGet("/api/ping", () => Results.Json(Ping(cfg)));
			// The manor's disk measurement: the drives' free space as Windows gives it now, and the big tool caches from the
			// last daily reading (DiskWatch), never measured for a request. Read-only, and like every GET here, for this PC only: the Host check
			// above, and no CORS, so another web page can't read it.
			app.MapGet("/api/disk", (HttpContext ctx) => {
				ctx.Response.Headers.CacheControl = "no-store";
				return Results.Json(DiskWatch.Answer(DiskReading.Load(), DiskWatch.Drives(), DevDrives.Now()));
			});
			// Heiward's eye for pictures, lent to another agent on this PC (Chamberlain, finding duplicate documents): are these
			// two sets of pictures the same pictures? Behind the token like every POST; 503 with Retry-After while the model is
			// busy or shouldn't run. It reads no file, keeps nothing, and never starts a scan (PicturesRoute).
			app.MapPost("/api/pictures/compare", (Func<HttpContext, Task<IResult>>)(ctx => PicturesRoute.HandleAsync(ctx, ScanBusy)));
			// seen=1: the page is showing, so scans run at full speed (ScanPace); a hidden tab leaves it out.
			app.MapGet("/api/state", (bool? seen) => {
				if (seen == true) ScanPace.MarkPageSeen();
				StoreSetup.Seen();
				return Results.Json(State(cfg), AgentConfig.Json);
			});
			// Where Heiward's window was, and how big (WindowPlace): asked as the page opens in its own window, which it then puts
			// back there, and sent whenever that window has moved or changed size (app.js, placeWindow). Nothing else reads it
			// but the next window's opening (Installer.EdgeArguments).
			app.MapGet("/api/window", (HttpContext ctx) => {
				ctx.Response.Headers.CacheControl = "no-store";
				return Results.Json(new { place = WindowPlace.Load() }, AgentConfig.Json);
			});
			app.MapPost("/api/window", (WindowPlace place) =>
				WindowPlace.Save(place) ? Results.NoContent() : Results.BadRequest(new { error = "Not a place a window can be put back to." }));
			// Manor's disk tile, once a minute: the glance alone, as /api/state gives it, without the review lists, the History
			// and the settings it reads and sends. Not the page's poll, so it leaves the page's marks (seen, the setup) alone.
			app.MapGet("/api/glance", (HttpContext ctx) => {
				ctx.Response.Headers.CacheControl = "no-store";
				return Results.Json(new { glance = Glance(cfg) }, AgentConfig.Json);
			});
			// While a scan runs, the page asks for its progress alone, every second or two: the scan status file, the lock and
			// the pause, not the report, the index and the rest that /api/state reads (that every 20 seconds).
			app.MapGet("/api/progress", (bool? seen) => {
				if (seen == true) ScanPace.MarkPageSeen();
				return Results.Json(Progress(cfg), AgentConfig.Json);
			});
			// Folder names only, and whether photos or videos are in them where the last scan counted none (MediaCheck, by the
			// files' names), and only below what the agent scans (a GET from another site can't read
			// the answer: no CORS, and a foreign Host header is refused above).
			// The page asks for the open folders' listings at once: one at a time per disk that seeks (DiskListingGate).
			app.MapGet("/api/tree", async (string path, bool? all, HttpContext ctx) => {
				var decisions = DecisionStore.Load();
				var pending = Estate.PageSets.Groups().Where(g => !decisions.ContainsKey(g.Key)).ToList();
				ScanIndex? index = ScanIndex.Load();
				var lastRead = DriveScans.Load();
				TreeListing? listing = await DiskListingGate.RunAsync(path, () => ExplorerView.Tree(path, all == true, cfg, index, pending, lastRead), ctx.RequestAborted);
				return listing == null ? Results.NotFound(new { error = "That folder isn't one Heiward scans." }) : Results.Json(listing, AgentConfig.Json);
			});
			// Folder sizes on disk, for the folders the page shows (?path=…, repeated: the tree's open folders, the one shown),
			// with their subfolders': what's measured, from memory. The rest is measured on a thread of its own (FolderSizes),
			// never here, and the page asks again while any is pending. Only below what Heiward scans, as /api/tree.
			app.MapGet("/api/sizes", (HttpContext ctx) => {
				ctx.Response.Headers.CacheControl = "no-store";
				return Results.Json(Sizes(ctx.Request.Query["path"], ScanScope.Roots(cfg), FolderSizes.Shared), AgentConfig.Json);
			});

			app.MapGet("/api/thumb/{key}/{index:int}", (string key, int index, HttpContext ctx) => {
				ReportGroup? g = Estate.PageSets.Groups().FirstOrDefault(x => x.Key == key);
				if (g == null || index < 0 || index >= g.Items.Count) return Results.NotFound();
				byte[]? jpeg = Thumbnails.Get(g.Items[index], g.Media == "image");
				if (jpeg == null) return Results.NotFound();
				ctx.Response.Headers.CacheControl = "private, max-age=3600";
				return Results.Bytes(jpeg, "image/jpeg");
			});

			// Another of the person's PCs, through Castellan's Estate (Estate.ScanForOthers): only GET, each naming the asking PC.
			app.MapGet("/api/peer/scan", Estate.ScanForOthers.OfferRouteAsync);
			app.MapGet("/api/peer/scan/out", Estate.ScanForOthers.OutRouteAsync);
			app.MapGet("/api/peer/scan/in", Estate.ScanForOthers.InRouteAsync);
			app.MapGet("/api/peer/scan/listing", Estate.ScanForOthers.ListingRouteAsync);
			app.MapGet("/api/peer/scan/pages", Estate.ScanForOthers.PagesRouteAsync);
			app.MapGet("/api/peer/scan/bytes", Estate.ScanForOthers.BytesRouteAsync);
			app.MapGet("/api/peer/scan/timing", Estate.ScanForOthers.TimingRouteAsync);
			// The records of a PC's scans by another (Estate.ScanRecords): the PC scanned's, lent as a scan starts, taken back as it ends.
			app.MapGet("/api/peer/scan/records", Estate.ScanForOthers.RecordsRouteAsync);
			app.MapGet("/api/peer/scan/records/bytes", Estate.ScanForOthers.RecordsBytesRouteAsync);
			app.MapGet("/api/peer/scan/take", Estate.ScanForOthers.TakeRouteAsync);
			app.MapGet("/api/peer/scan/kept", Estate.ScanForOthers.KeptRouteAsync);
			app.MapGet("/api/peer/scan/kept/bytes", Estate.ScanForOthers.KeptBytesRouteAsync);
			// This page: have another PC scan this one, stop it, or let go of what it found.
			app.MapPost("/api/remote/scan", async (RemoteScanRequest request, HttpContext ctx) =>
				await Estate.ScanForOthers.AskAsync(request.Pc, request.Name, ctx.RequestAborted) is string why
					? Results.Json(new { error = why }, statusCode: 409) : Results.Accepted());
			app.MapPost("/api/remote/stop", () => {
				Estate.ScanForOthers.Stop();
				return Results.Ok();
			});
			app.MapPost("/api/remote/clear", () => Guarded(() => {
				using (CleanLock.Acquire()) Estate.ForeignFindings.Clear();
				return Results.Ok();
			}));

			app.MapPost("/api/groups/{key}/recycle", (string key, RecycleRequest request) => {
				// A set another PC found here too (PageSets): its files are this PC's, removed with the same checks.
				ReportGroup? g = Estate.PageSets.Groups().FirstOrDefault(x => x.Key == key);
				if (g == null) return Results.NotFound(new { error = "That group is no longer in the report; scan again." });
				if (!ValidBatch(request.Batch, request.Folder)) return Results.BadRequest(new { error = "Unknown batch." });
				return Guarded(() => Results.Json(actions.Recycle(g, request.Paths ?? new(), request.Batch, request.Folder), AgentConfig.Json));
			});
			app.MapPost("/api/groups/{key}/keep", (string key) => Guarded(() => {
				using (CleanLock.Acquire()) DecisionStore.Record(cfg, key, new Decision("kept", DateTime.UtcNow, new(), 0));
				return Results.Ok();
			}));
			app.MapPost("/api/groups/{key}/reopen", (string key) => Guarded(() => {
				using (CleanLock.Acquire()) DecisionStore.Set(key, null);
				return Results.Ok();
			}));
			// "Skip all" on a folder's look-alikes: every set kept as it is, as one History row.
			app.MapPost("/api/groups/skip", (SkipRequest request) => Guarded(() => {
				if (!ValidBatch(request.Batch, request.Folder)) return Results.BadRequest(new { error = "Unknown batch." });
				var inReport = Estate.PageSets.Groups().Select(g => g.Key).ToHashSet();
				var now = DateTime.UtcNow;
				int skipped;
				using (CleanLock.Acquire()) {
					var open = DecisionStore.Load();
					var keys = (request.Keys ?? new()).Distinct().Where(k => inReport.Contains(k) && !open.ContainsKey(k)).ToList();
					DecisionStore.SetMany(cfg, keys.Select(k => (k, new Decision("kept", now, new(), 0, Batch: request.Batch, Folder: request.Folder))));
					skipped = keys.Count;
				}
				AgentPaths.AppendLog($"skipped {skipped} look-alike set(s)");
				return Results.Json(new { skipped });
			}));
			app.MapPost("/api/history/reopen", (BatchRequest request) => Guarded(() => {
				if (!ValidBatch(request.Batch, null)) return Results.BadRequest(new { error = "Unknown batch." });
				int reopened;
				using (CleanLock.Acquire()) reopened = DecisionStore.RemoveBatch(request.Batch, "kept");
				return Results.Json(new { reopened });
			}));
			app.MapPost("/api/history/clear", () => Guarded(() => {
				int cleared;
				using (CleanLock.Acquire()) cleared = DecisionStore.ClearHistory();
				AgentPaths.AppendLog($"history cleared ({cleared} entries)");
				return Results.Json(new { cleared });
			}));
			// The page's own settings: history on or off, how hard scans work, developer mode (unless Manor's Developer options
			// decide it), game mode, and updating by itself.
			app.MapPost("/api/settings", (SettingsRequest request) => {
				if (request.ScanSpeed != null && !AgentConfig.ScanSpeeds.Contains(request.ScanSpeed)) return Results.BadRequest(new { error = "Unknown scan speed." });
				DevMode devMode = DevMode.Now(cfg);
				// Heiward's own switch waits while Manor decides: it's changed in Manor, and Heiward's own stays as the user left it.
				if (request.DeveloperMode != null && devMode.ByManor) return Results.Conflict(new { error = devMode.ManorDecidesText });
				GameMode gameMode = GameMode.Now(cfg);
				if (request.GameMode != null && gameMode.ByManor) return Results.Conflict(new { error = gameMode.ManorDecidesText });
				string? gpu = null;
				if (request.Gpu != null) {
					// A scan keeps the card it started on (its decoders and AI session are open on it): the next one would
					// take the new one, but one starting now could go either way. So not while one runs or starts.
					if (ScanBusy() || StoreSetup.Running) return Results.Conflict(new { error = GpuLockedText });
					gpu = request.Gpu.Trim();
					if (gpu.Length > 0 && GpuAdapters.Find(gpu, Gpus()) == null) return Results.BadRequest(new { error = "That graphics card isn't on this PC." });
				}
				AgentConfig saved = AgentConfig.Load();
				if (gpu != null) {
					saved.Gpu = cfg.Gpu = GpuAdapters.Find(gpu, Gpus())?.Key ?? "";
					AgentPaths.AppendLog($"settings: GPU work on {(saved.Gpu.Length > 0 ? "the " + saved.Gpu : "Windows' default graphics card")}");
				}
				if (request.KeepHistory is bool keep) saved.KeepHistory = cfg.KeepHistory = keep;
				if (request.ScanSpeed is string speed) saved.ScanSpeed = cfg.ScanSpeed = speed;
				if (request.MoreMemory is bool more) saved.MoreMemory = cfg.MoreMemory = more;
				if (request.DeveloperMode is bool dev) saved.DeveloperMode = cfg.DeveloperMode = dev ? "on" : "off";
				if (request.GameMode is bool game) saved.GameMode = cfg.GameMode = game ? "on" : "off";
				if (request.AutoUpdate is bool update) saved.AutoUpdate = cfg.AutoUpdate = update;
				saved.Save();
				AgentPaths.AppendLog($"settings: history {(saved.KeepHistory ? "kept" : "off")}, scans " +
					(saved.AlwaysFullSpeed ? "always at full speed" : saved.AlwaysInBackground ? "always in the background" : "at full speed when you're here") +
					(saved.MoreMemory ? ", with more memory" : ", with less memory") + $", developer mode {(saved.DeveloperModeOn ? "on" : "off")}" +
					(devMode.ByManor ? $" (but {devMode.Manor.Name}'s Developer options turn it {(devMode.On ? "on" : "off")})" : "") +
					$", game mode {(saved.GameModeOn ? "on" : "off")}" + (gameMode.ByManor ? $" (but {gameMode.Manor.Name} turns it {(gameMode.On ? "on" : "off")})" : "") +
					$", updating by itself {(saved.AutoUpdate ? "on" : "off")}");
				return Results.Json(new { saved.KeepHistory, saved.ScanSpeed, saved.MoreMemory, DeveloperMode = saved.DeveloperModeOn, saved.Gpu,
					GameMode = saved.GameModeOn, saved.AutoUpdate }, AgentConfig.Json);
			});
			// The Store version's first run: the page's answers, installed in the background (StoreSetup).
			app.MapPost("/api/setup", (SetupRequest request) => {
				// Castellan keeps the copy from GitHub: nothing of it is removed, and this copy's tasks don't replace its.
				if (CastellanCopy.StoreStandsAside) return Results.Conflict(new { error = "Castellan already keeps Heiward on this PC: this copy from the Microsoft Store isn't set up." });
				if (!StoreSetup.Needed) return Results.Conflict(new { error = "Heiward is set up already." });
				// What the install writes to settings.json, which this page read before it ran.
				void Reload() {
					AgentConfig saved = AgentConfig.Load();
					cfg.AiDevice = saved.AiDevice;
					cfg.ScanEveryMinutes = saved.ScanEveryMinutes;
					cfg.ScanOnBattery = saved.ScanOnBattery;
					cfg.ScanSpeed = saved.ScanSpeed;
				}
				return StoreSetup.Start(request, Reload) is string error ? Results.BadRequest(new { error }) : Results.Accepted();
			});
			// Right-click "Include in scans" / "Leave out of scans", saved to folders / excludeFolders.
			app.MapPost("/api/folders/override", (FolderOverrideRequest request) => {
				AgentConfig saved = AgentConfig.Load();
				OverrideResult result = request.Include ? FolderOverride.Include(saved, request.Path ?? "", request.RemoveRule) : FolderOverride.Exclude(saved, request.Path ?? "");
				if (result.Error != null)
					return result.Rule != null ? Results.Conflict(new { error = result.Error, rule = result.Rule }) : Results.BadRequest(new { error = result.Error });
				saved.Save();
				cfg.Folders = saved.Folders;
				cfg.ExcludeFolders = saved.ExcludeFolders;
				AgentPaths.AppendLog($"folder {(request.Include ? "included" : "left out")} on the page: {request.Path}");
				return Results.Json(result, AgentConfig.Json);
			});
			// Right-click a drive: "Scan only when I ask" / "Scan automatically again", saved to onRequestDrives.
			app.MapPost("/api/drives/on-request", (DriveRequest request) => {
				string? drive = AgentConfig.DriveOf(request.Root ?? "");
				if (drive is not { Length: 3 }) return Results.BadRequest(new { error = "That isn't a drive." });
				AgentConfig saved = AgentConfig.Load();
				saved.OnRequestDrives.RemoveAll(d => string.Equals(AgentConfig.DriveOf(d), drive, StringComparison.OrdinalIgnoreCase));
				if (request.OnRequest) saved.OnRequestDrives.Add(drive);
				saved.Save();
				cfg.OnRequestDrives = saved.OnRequestDrives;
				AgentPaths.AppendLog($"{drive} {(request.OnRequest ? "scanned only on request" : "scanned automatically again")}, from the page");
				return Results.Json(new { message = OnRequestMessage(request.OnRequest, ScanEveryMinutes(cfg)) });
			});
			// "Show in File Explorer" on a file or folder the page lists (right-click): see Reveal.
			app.MapPost("/api/reveal", (RevealRequest request) => {
				if (Reveal.Check(request.Path) is string error) return Results.BadRequest(new { error });
				try { Reveal.Show(request.Path!, request.Open); }
				catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) {
					return Results.Problem("File Explorer didn't start: " + e.Message);
				}
				return Results.Ok();
			});
			// "Scan this drive now", on a drive's page (DriveScanNow): that drive alone, whether scheduled scans read it or it's
			// scanned only when asked. It brings no scheduled scan forward: they keep their times. Nor is it a new install's first
			// scan, which still waits for the person (AgentScanner.FirstScanDone): ending that wait put the first scan of every
			// other drive off until the next scheduled scan, hours later.
			app.MapPost("/api/scan/drive", (DriveRequest request) => {
				if (ScanBusy()) return Results.Conflict(new { error = BusyText("this drive") });
				if (StoreSetup.Needed) return Results.Conflict(new { error = "Set Heiward up first: the setup starts the first scan." });
				if (DriveScanNow(request.Root, ScanScope.Roots(AgentConfig.Load()), out string? error) is not { } scan) return Results.BadRequest(new { error });
				ScanLaunch.Started(StartDetached(scan.Args), DateTime.UtcNow, scan.Reads);
				return Results.Accepted();
			});
			// "Scan now instead of at 18:00", on the page of a drive scanned automatically: the next scheduled scan brought
			// forward. It scans now, and once that has gone through, the scheduled scan skips itself (ScanBump).
			app.MapPost("/api/scan/bump", (BumpRequest request) => {
				if (ScanBusy()) return Results.Conflict(new { error = "A scan is already running." });
				if (StoreSetup.Needed) return Results.Conflict(new { error = "Set Heiward up first: the setup starts the first scan." });
				if (BumpRefusal(request.SlotUtc, ScanEveryMinutes(cfg), RunTimes.Now(cfg).NextRunAt) is string why) return Results.Conflict(new { error = why });
				FirstScanWait.End("Scan now instead, on a drive's page");
				DateTime slot = request.SlotUtc!.Value.ToUniversalTime();
				AgentPaths.AppendLog($"scheduled scan at {slot.ToLocalTime():g} brought forward from the review page");
				ScanLaunch.Started(StartDetached("scan", "--bump", slot.ToString("O")), DateTime.UtcNow);
				return Results.Accepted();
			});
			// "Scan now" on a folder (its right-click menu, or "Scan this folder now" on its page): that folder and the
			// folders in it are read, and nothing else is, whatever drive it's on. It isn't the drive's scan, nor a scheduled
			// one brought forward: the drive's "Last scanned" and the next scheduled scan stay as they were. Nor is it a new
			// install's first scan, which still waits for the person, as Scan this drive now leaves it.
			app.MapPost("/api/scan/folder", (FolderScanRequest request) => {
				if (ScanBusy()) return Results.Conflict(new { error = BusyText("this folder") });
				if (StoreSetup.Needed) return Results.Conflict(new { error = "Set Heiward up first: the setup starts the first scan." });
				if (FolderOverride.ScanTarget(AgentConfig.Load(), request.Path ?? "", out string? error) is not { } target)
					return Results.BadRequest(new { error });
				var (folder, root) = target;
				ScanLaunch.Started(StartDetached("scan", "--folder", folder), DateTime.UtcNow, [root]);
				return Results.Accepted();
			});
			// Developer mode off (Settings, or Manor's Developer options, read fresh for each request): its part of the page is
			// hidden, and its requests are refused.
			var devApi = app.MapGroup("/api/dev").AddEndpointFilter(async (context, next) =>
				DevMode.Now(cfg) is { On: false } off ? Results.Conflict(new { error = off.PageOffText }) : await next(context));
			// The last check, and the projects the user bundled repositories into (read fresh: they're edited here). At a manor,
			// as Heiward acts on it: worktrees read-only and no merged branches where Reeve keeps them (ManorRoles), and who does.
			devApi.MapGet("", () => {
				ManorRoles roles = ManorRoles.Now();
				return Results.Json(new { report = roles.View(DevReport.Load()) ?? new DevReport(), projects = AgentConfig.Load().DevProjects, roles = roles.Describe() }, AgentConfig.Json);
			});
			devApi.MapPost("/projects", (List<DevProject> projects) => {
				var saved = AgentConfig.Load();
				saved.DevProjects = DevProject.Normalize(projects);
				saved.Save();
				return Results.Json(saved.DevProjects, AgentConfig.Json);
			});
			// The repositories' open pull requests, asked of their hosts while the developer page is open (?again: Refresh). Not
			// where the Steward merges them (ManorRoles): no host is asked.
			devApi.MapGet("/pulls", async (bool? again, CancellationToken requestAborted) =>
				ManorRoles.Now().PullRequests is { } steward
					? Results.Conflict(new { error = steward.Note + ": Heiward leaves pull requests to it." })
					: Results.Json(await PullRequests.GetAsync(DevReport.Load()?.Sources ?? new(), again == true, requestAborted), AgentConfig.Json));
			devApi.MapPost("/scan", () => {
				if (DevBusy()) return Results.Conflict(new { error = "A developer check is already running." });
				DevLaunch.Started(StartDetached("dev", "--scan"), DateTime.UtcNow);
				return Results.Accepted();
			});
			devApi.MapPost("/items/{id}/clean", (string id) => {
				DevItem? item = ManorRoles.Now().View(DevReport.Load())?.Categories.SelectMany(c => c.Items).FirstOrDefault(i => i.Id == id);
				if (item == null) return Results.NotFound(new { error = "That item is no longer in the list; check again." });
				if (item.Blocked != null) return Results.Conflict(new { error = item.Blocked });
				return Guarded(() => Results.Json(actions.Clean(item), AgentConfig.Json));
			});
			devApi.MapPost("/repos/{id}/prune", (string id) => {
				if (ManorRoles.Now().Worktrees is { } reeve) return Results.Conflict(new { error = reeve.Note + ": Heiward leaves branches to it." });
				RepoBranches? repo = DevReport.Load()?.Repositories.FirstOrDefault(r => r.Id == id);
				if (repo == null) return Results.NotFound(new { error = "That repository is no longer in the list; check again." });
				return Guarded(() => Results.Json(actions.Prune(repo, null), AgentConfig.Json));
			});
			// Game mode off (Settings, or Manor once it passes it down, read fresh for each request): the Games area is hidden,
			// and its requests are refused, as the developer ones are.
			var gamesApi = app.MapGroup("/api/games").AddEndpointFilter(async (context, next) =>
				GameMode.Now(cfg) is { On: false } off ? Results.Conflict(new { error = off.PageOffText }) : await next(context));
			gamesApi.MapGet("", () => Results.Json(new { report = GameReport.Load() ?? new GameReport() }, AgentConfig.Json));
			// A game's cover (GameCovers): only the picture the last check recorded for that game, sent from where its launcher keeps
			// it, never a path from the request. 404 when it has none, or the file has gone since. Streamed, and closed once sent.
			gamesApi.MapGet("/cover/{id}", (string id, HttpContext ctx) => {
				if (CoverFiles.Open(id) is not { } cover) return Results.NotFound();
				ctx.Response.Headers.CacheControl = "private, max-age=86400";
				return Results.Stream(cover.File, cover.ContentType);
			});
			gamesApi.MapPost("/scan", () => {
				if (GamesBusy()) return Results.Conflict(new { error = "A games check is already running." });
				GameLaunch.Started(StartDetached("games", "--scan"), DateTime.UtcNow);
				return Results.Accepted();
			});
			// To the Recycle Bin, checked again first (GameCleaner): never an installed game's files, never saves, nothing deleted outright.
			gamesApi.MapPost("/items/{id}/remove", (string id) => {
				GameItem? item = GameReport.Load()?.Items.FirstOrDefault(i => i.Id == id);
				if (item == null) return Results.NotFound(new { error = "That item is no longer in the list; check again." });
				if (item.Info) return Results.Conflict(new { error = "Heiward never moves or deletes a game itself. " + item.Removing });
				if (item.Blocked != null) return Results.Conflict(new { error = item.Blocked });
				return Guarded(() => Results.Json(actions.RemoveGame(item), AgentConfig.Json));
			});
			// A game's Uninstall (GameUninstall): the page sends only the game's id. The game is the last check's, and how its
			// launcher uninstalls it is read again here, never taken from the request. Heiward opens Steam's question, the game's own
			// uninstaller (after the page's own dialog) or Windows' Installed apps, each of which asks; it deletes nothing itself.
			gamesApi.MapPost("/{id}/uninstall", (string id) => {
				GameInstall? game = GameReport.Load()?.Games.FirstOrDefault(g => g.Id == id);
				if (game == null) return Results.NotFound(new { error = "That game isn't in the last check; check again." });
				GameUninstaller.Answer answer = uninstaller.Open(game);
				if (!answer.Opened) return Results.Conflict(new { error = answer.Message });
				AgentPaths.AppendLog($"{game.Name}: opened {(answer.Plan!.Way == GameUninstall.Entry ? "its uninstaller" : answer.Plan.Target)} from its page ({GameLaunchers.Name(game.Launcher)})");
				return Results.Json(new { message = answer.Message, way = answer.Plan.Way });
			});
			// Automatic cleanup: its settings (saved to settings.json), and "leave it" / "allow" per thing.
			app.MapPost("/api/auto/settings", (AutoCleanConfig wanted) => Guarded(() => {
				AutoCleanConfig next = wanted.Normalized();
				AgentConfig saved = AgentConfig.Load();
				saved.AutoClean = next;
				saved.Save();
				cfg.AutoClean = next;
				AutoCleanState.Update(s => AutoCleaner.SyncSince(next, s, DateTime.UtcNow));
				AgentPaths.AppendLog($"automatic cleanup set: duplicates {(next.Duplicates ? "on" : "off")}, developer " +
					(next.Developer ? $"on ({string.Join(", ", next.DeveloperKinds)})" : "off") +
					", games " + (next.Games ? $"on ({string.Join(", ", next.GameKinds)})" : "off") + $", after {next.AfterDays} day(s)");
				return Results.Json(next, AgentConfig.Json);
			}));
			app.MapPost("/api/auto/hold", (AutoHoldRequest request) => Guarded(() => {
				if (request.Target == null || !AutoTarget.IsMatch(request.Target)) return Results.BadRequest(new { error = "Unknown item." });
				AutoCleanState.Update(s => { if (request.Hold) s.Held.Add(request.Target); else s.Held.Remove(request.Target); });
				return Results.Ok();
			}));
			app.MapPost("/api/auto/allow", (AutoAllowRequest request) => Guarded(() => {
				if (request.Pair is not { Length: > 2 and < 2000 } pair || !pair.Contains('|')) return Results.BadRequest(new { error = "Unknown folders." });
				string key = pair.ToLowerInvariant();
				AutoCleanState.Update(s => { if (request.Allow) s.AllowedFolderPairs.Add(key); else s.AllowedFolderPairs.Remove(key); });
				return Results.Ok();
			}));
			// The agent: stop the scan that's running, pause scheduled scans for a while (and stop the running
			// one), resume them, or register the tasks again when they're gone or disabled.
			app.MapPost("/api/scan/stop", () => {
				if (!AgentScanner.IsRunning()) return Results.Conflict(new { error = "No scan is running." });
				ScanStop.Request();
				return Results.Accepted();
			});
			app.MapPost("/api/agent/pause", (PauseRequest request) => {
				if (request.Minutes is < 1 or > AgentPause.MaxMinutes) return Results.BadRequest(new { error = "Pause for 1 minute to a week, or until you resume." });
				AgentPause.Start(request.Minutes, DateTime.UtcNow);
				if (AgentScanner.IsRunning()) ScanStop.Request();
				return Results.Json(AgentView(cfg), AgentConfig.Json);
			});
			// The Dev Drives card's Turn on, Turn off, Update it and how often (DevDrives): hei devdrives as administrator, which
			// Windows asks the person about. The page follows it in /api/state's devDrives.pending.
			app.MapPost("/api/devdrives", (DevDrivesRequest request) => {
				if (DevDrives.Start(request.On, request.Update, request.Every) is string error) return Results.Conflict(new { error });
				AgentPaths.AppendLog($"Dev Drives: {(request.Every != null ? "choosing how often it runs" : request.Update ? "updating it" : request.On ? "turning it on" : "turning it off")} from the review page");
				return Results.Accepted();
			});
			app.MapPost("/api/agent/resume", () => {
				AgentPause.Resume();
				return Results.Json(AgentView(cfg), AgentConfig.Json);
			});
			app.MapPost("/api/agent/schedule", () => {
				if (Installer.RegisterTasks(AgentConfig.Load()) is string error) return Results.Conflict(new { error });
				AgentPause.Resume();
				AgentPaths.AppendLog("scheduled scans turned back on from the review page");
				return Results.Json(AgentView(cfg), AgentConfig.Json);
			});
			app.MapPost("/api/scan", () => {
				if (ScanBusy()) return Results.Conflict(new { error = "A scan is already running." });
				if (StoreSetup.Needed) return Results.Conflict(new { error = "Set Heiward up first: the setup starts the first scan." });
				FirstScanWait.End("Scan now, on the review page");
				ScanLaunch.Started(StartDetached("scan"), DateTime.UtcNow);
				return Results.Accepted();
			});
			// "Scan by itself", the other answer to a new install's first scan (FirstScanWait), on the tour's last step or the
			// page's banner: the next scheduled scan starts it. Scan now is /api/scan.
			app.MapPost("/api/first-scan/auto", () => {
				if (ScanEveryMinutes(AgentConfig.Load()) <= 0) return Results.Conflict(new { error = "Scans run only when you press Scan now: Settings turns on scheduled scans." });
				FirstScanWait.End("the person let it scan by itself");
				return Results.Json(AgentView(cfg), AgentConfig.Json);
			});
			// The tour was done or skipped (tour.js): it doesn't open by itself again (PageTour). Ending it when it wasn't
			// due writes nothing.
			app.MapPost("/api/tour/done", () => {
				PageTour.End();
				return Results.Ok();
			});
			// Another copy's installer wants the port for its own page (AskToCloseAsync). Only the page closes: scans
			// run in processes of their own. Not during the Store version's setup, whose progress only this page shows.
			// ?why=update: this copy's own installer, about to replace it. A scan for another PC then says so to that PC.
			app.MapPost("/api/quit", (HttpRequest request) => {
				if (StoreSetup.Running) return Results.Conflict(new { error = "Setting Heiward up." });
				Updating = request.Query["why"] == QuitForUpdate;
				AgentPaths.AppendLog(Updating ? "review page asked to close: Heiward is being updated" : "review page asked to close");
				app.Lifetime.StopApplication();
				return Results.Accepted();
			});
			// Settings > Apps' uninstall, asked on this page in a window of its own (Installer.OpenUninstallWindow): this
			// process runs it, answers, then stops, so the folder it runs from can go.
			app.MapPost("/api/uninstall", (UninstallRequest request) => {
				if (!Installer.PageCanUninstall) return Results.Conflict(new { error = "This copy of Heiward isn't the installed one: uninstall it from Settings > Apps > Installed apps." });
				if (StoreSetup.Running) return Results.Conflict(new { error = "Heiward is being set up: wait for it to finish." });
				var (ok, lines) = Installer.UninstallFromPage(purge: !request.KeepData);
				if (ok) _ = Task.Run(async () => {
					await Task.Delay(1500); // the answer reaches the page first
					app.Lifetime.StopApplication();
					await Task.Delay(10_000);
					Environment.Exit(0); // its folder goes only once this process has
				});
				return Results.Json(new { ok, lines });
			});

			await app.StartAsync(ct);
			Console.WriteLine($"Review page: {PageUrl(port)}");
			// What the page read stays in memory while it's in use, and is let go once it's gone unused a while.
			_ = KeptFiles.RunAsync(app.Lifetime.ApplicationStopping);
			// Standing aside, the page only says so: no scans, no journal or disk watch, no task moves (Castellan's copy does
			// that work), and it stops once nobody looks at it.
			if (aside) {
				CastellanCopy.SavePagePort(port);
				AgentPaths.AppendLog($"the Microsoft Store version's page up on port {port}: Castellan keeps Heiward on this PC, so it stands aside");
				if (openBrowser) OpenBrowser(port);
				_ = StopWhenAbandonedAsync(app.Lifetime);
				await app.WaitForShutdownAsync(ct);
				return 0;
			}
			AgentPaths.AppendLog($"review page up on port {port}");
			_ = DiskWatch.RunAsync(app.Lifetime.ApplicationStopping);
			// The Dev Drives job, once it's turned on: asked to get ready when it should, and its results told (DevDrives).
			_ = DevDrives.RunAsync(cfg, app.Lifetime.ApplicationStopping);
			// The drives' change journals, read between scans so the next one needn't walk a drive whose journal moved on.
			_ = JournalKeeper.RunAsync(ScanBusy, app.Lifetime.ApplicationStopping);
			// The copy from GitHub keeps itself up to date, once a day, never during a scan (SelfUpdate).
			_ = SelfUpdate.RunAsync(() => ScanBusy() || Estate.ScanForOthers.HoldsUpdate(DateTime.UtcNow) != null, app.Lifetime.ApplicationStopping);
			// The Store version's tasks of an older Heiward's names move to this account's folder, once.
			_ = Task.Run(() => Installer.MoveStoreTasks(cfg, ScanBusy()));
			app.Lifetime.ApplicationStopping.Register(PicturesRoute.Close);
			// A scan for another PC, or of this one by another, ends with the page: the other PC hears why.
			app.Lifetime.ApplicationStopping.Register(Estate.ScanForOthers.Shutdown);
			// What scans here for other PCs hold goes back to those PCs, and an older Heiward's stand-ins (a file for each of theirs) go, in the background.
			Estate.RemoteHomes.Start(app.Lifetime.ApplicationStopping);
			// A clean stop folds the listings' journals in, so a build from before them reads every drive's listing as it is.
			app.Lifetime.ApplicationStopping.Register(() => StoredListing.FoldAll(AgentPaths.AppendLog));
			ScanIfDue(cfg);
			if (openBrowser) OpenBrowser(port);
			if (StoreSetup.FirstRun) _ = StopWhenAbandonedAsync(app.Lifetime);
			await app.WaitForShutdownAsync(ct);
			return 0;
		}

		/// <summary>
		/// /api/ping's answer. exe: whose page this is. Copies share a port (all but a development build), so the
		/// installer asks another copy's to close (/api/quit). account: the Windows account it's for (<see cref="PageAccount.Hash"/>),
		/// so another account's page is never taken for this one's (<see cref="PingAsync"/>). running, stoppedSince and summary: as <c>hei status --json</c>
		/// says them (<see cref="AgentStatus"/>). Then the scans at a glance, for Manor's employee cards
		/// (<see cref="RunTimes"/>): lastRunAt, lastRunOk, nextRunAt and runningSince, UTC times or null. pictures: the version of
		/// /api/pictures/compare (<see cref="PicturesRoute"/>), for an agent that asks Heiward to compare pictures.
		/// </summary>
		internal static object Ping(AgentConfig cfg) {
			DateTime now = DateTime.UtcNow;
			AgentPause? pause = null;
			RunTimes runs;
			string? summary = null;
			// The ping says the page is up whatever else fails (and isn't logged: it's asked every few seconds).
			try { pause = AgentPause.Load(now); }
			catch { }
			try { runs = RunTimes.Now(cfg, now, pause); }
			catch { runs = new RunTimes(null, null, null, null); }
			try { summary = AgentStatus.PingSummary(cfg, now, pause, runs); }
			catch { }
			return new {
				app = "heiward", store = StorePackage.IsPackaged, exe = Environment.ProcessPath,
				// Whose page this is (PageAccount.Hash of the account's SID): this account's programs take no other account's page for theirs.
				account = PageAccount.Mine,
				// On duty (not paused), since when it's been stopped (always there, null while on duty), and the same in a
				// sentence: a ping that says them spares Manor running hei status --json every round to learn them.
				running = pause == null, stoppedSince = AgentStatus.Utc(pause?.SinceUtc), summary,
				lastRunAt = runs.LastRunAt, lastRunOk = runs.LastRunOk, nextRunAt = runs.NextRunAt, runningSince = runs.RunningSince,
				// Its first scan in the manor's first-round line, as a kit agent's rounds say it (the Steward's kit 2.43.0).
				firstRound = FirstRound.Now(),
				// Its page has a tour at #/tour (wwwroot/tour.js), as a kit agent's ping says: Manor's hire flow offers Take the tour.
				tour = true,
				// Its page asks Settings > Apps' uninstall at #/uninstall (Installer.OpenUninstallWindow), and runs it.
				uninstallPage = true,
				// POST /api/pictures/compare's version (PicturesRoute): Heiward compares pictures by look for another agent.
				pictures = PictureCompare.Version,
				// What waits for the person, as Manor's page lists it from its staff: at a manor, the page doesn't open at sign-in.
				needsYou = ReviewWaiting.NeedsYou(cfg.Port),
				// Manor installs an update only while this says nothing (its saysBusy): an update stops the page, and a scan for
				// another PC, or another's of this one, with it. At most a day from the scan's start (ScanForOthers.HoldsUpdate).
				busy = Busy(now),
			};
		}

		static string? Busy(DateTime now) {
			try { return Estate.ScanForOthers.HoldsUpdate(now); }
			catch { return null; } // the ping answers whatever else fails
		}

		/// <summary>A set, developer item, repository or game item automatic cleanup can be told to leave (see <see cref="AutoCleanState.Held"/>).</summary>
		static readonly Regex AutoTarget = new("^[gdbm]:[0-9a-f]{16}$", RegexOptions.CultureInvariant);

		static readonly Regex BatchId = new("^[0-9a-f]{8,32}$", RegexOptions.CultureInvariant);

		/// <summary>No batch, or the page's random id with the full path of the folder it was done in.</summary>
		static bool ValidBatch(string? batch, string? folder) =>
			batch == null ? folder == null : BatchId.IsMatch(batch) && (folder == null || folder.Length < 1024 && Path.IsPathFullyQualified(folder));

		/// <summary>A cleanup endpoint: another cleanup holding the lock too long is a 409, not a crash.</summary>
		static IResult Guarded(Func<IResult> action) {
			try { return action(); }
			catch (TimeoutException e) { return Results.Conflict(new { error = e.Message }); }
		}

		/// <summary>
		/// The page starting (opened, reloaded after it exited, restarted) starts a scan only when one is due
		/// by the schedule (<see cref="ScanWhenDue"/>): the last scan plus the interval between scans. A new
		/// build of Heiward sets the last report aside, since its sets were judged by the old build's rules,
		/// but no longer rescans at every start until one finishes: the next due scan, or Scan now, finds
		/// them again. Not while scans are paused, not before the Store version's setup, which starts its
		/// own first scan, and not while a new install's first scan waits for the person (<see cref="FirstScanWait"/>): a folder's
		/// scan since doesn't make a scan of every drive due.
		/// </summary>
		static void ScanIfDue(AgentConfig cfg) {
			if (ScanBusy() || StoreSetup.Needed || AgentPause.Load() != null || FirstScanWait.Waiting) return;
			Report? last = Report.LoadAny();
			bool setAside = last != null && last.Build != AppBuild.Current;
			if (ScanWhenDue.Due(last?.ScannedAtUtc, AgentScanner.LastStartedUtc(), ScanEveryMinutes(cfg), DateTime.UtcNow) is not { } why) {
				if (setAside) AgentPaths.AppendLog($"Heiward {AppBuild.Current} set aside the report of {last!.Build ?? "an older build"}: the next scan finds the sets again");
				return;
			}
			AgentPaths.AppendLog($"review page started: scanning, since {why}" + (setAside ? $" (and Heiward {AppBuild.Current} set aside the last report)" : ""));
			ScanLaunch.Started(StartDetached("scan"), DateTime.UtcNow);
		}

		/// <summary>
		/// /api/sizes' answer: <paramref name="asked"/> as each is measured so far, under the path the page asked by; the ones
		/// outside <paramref name="roots"/>, or gone, left out. At most <see cref="FolderSizes.MaxAsked"/>.
		/// </summary>
		internal static object Sizes(IEnumerable<string?> asked, IReadOnlyList<string> roots, FolderSizes sizes) {
			var shown = new List<(string Asked, string Full)>();
			foreach (string? path in asked.Distinct(StringComparer.OrdinalIgnoreCase).Take(FolderSizes.MaxAsked))
				if (ExplorerView.Shown(path, roots) is var (full, _)) shown.Add((path!, full));
			var views = sizes.Look(shown.Select(s => s.Full).ToList());
			var folders = views.Select((v, i) => v with { Path = shown[i].Asked }).ToList();
			return new { folders, pending = folders.Any(f => f.Pending) };
		}

		/// <summary>
		/// What the page says once a drive is scanned only when asked, or no longer: with no scheduled scans (the setup's "only
		/// when I press Scan now", <paramref name="everyMinutes"/> 0) the setting leaves it out of Scan now, or puts it back.
		/// </summary>
		internal static string OnRequestMessage(bool onRequest, int everyMinutes) =>
			everyMinutes > 0
				? onRequest
					? "scanned only when you ask, from its page. Scheduled scans leave it alone, and its sets stay listed."
					: "scanned automatically again, from the next scan."
				: onRequest
					? "left out of Scan now: scan it from its page. Its sets stay listed."
					: "included in Scan now again.";

		/// <summary>
		/// Why the next scheduled scan can't be brought forward to now, or null: there must be one (scheduled scans, not paused,
		/// the scan task there), and it must be the one the page showed, <paramref name="slotUtc"/>, give or take <see cref="ScanBump.Grace"/>.
		/// </summary>
		/// <param name="nextUtc">The next scheduled scan as Heiward knows it now (<see cref="RunTimes.NextRunAt"/>).</param>
		internal static string? BumpRefusal(DateTime? slotUtc, int everyMinutes, DateTime? nextUtc) {
			if (everyMinutes <= 0) return "Heiward has no scheduled scans: Scan now scans at once.";
			if (nextUtc is not { } next) return "No scheduled scan is coming to bring forward: Scan now scans at once.";
			if (slotUtc is not { } slot || (slot.ToUniversalTime() - next).Duration() > ScanBump.Grace)
				return "The next scheduled scan has moved: reload the page to see when it is.";
			return null;
		}

		/// <summary>What "Scan this drive now" starts: <c>hei scan</c>'s arguments, and the scanned folders it reads, for the page's cards.</summary>
		internal sealed record DriveScanStart(string[] Args, List<string> Reads);

		/// <summary>
		/// "Scan this drive now" on <paramref name="root"/>'s page (a drive card's root, or a folder scanned apart): that drive
		/// alone is read, whole, as any scan reads it (<c>scan --only</c>), whether scheduled scans read it or it's scanned only
		/// when asked. Each of <paramref name="roots"/> on it is read, and nothing else, so only its "Last scanned" moves
		/// (<see cref="DriveScans"/>). It's a scan you start: it brings no scheduled scan forward and skips none
		/// (<see cref="ScanBump"/>). Null with <paramref name="error"/> when Heiward doesn't scan it.
		/// </summary>
		internal static DriveScanStart? DriveScanNow(string? root, IReadOnlyList<string> roots, out string? error) {
			error = "That isn't a drive.";
			if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || AgentConfig.DriveOf(root) == null) return null;
			List<string> reads = roots.Where(r => ListingPlan.IsUnder(r, root)).ToList();
			if (reads.Count == 0) {
				error = "Heiward doesn't scan that drive.";
				return null;
			}
			error = null;
			return new DriveScanStart(["scan", "--only", root], reads);
		}

		/// <summary>The minutes between scheduled scans; 0 in a development build, which scans only when asked (it has no scan task).</summary>
		static int ScanEveryMinutes(AgentConfig cfg) => DevBuild.Current ? 0 : cfg.ScanEveryMinutes;

		/// <summary>The scan, the developer check and the games check this page started, until each holds its lock (see <see cref="Launch"/>).</summary>
		static readonly Launch ScanLaunch = new(), DevLaunch = new(), GameLaunch = new();

		/// <summary>Why the graphics card can't change now; the page says the same next to its disabled choice.</summary>
		internal const string GpuLockedText = "A scan is running on the graphics card. Let it finish, or stop it, to choose another one.";

		static readonly object gpusLock = new();
		static IReadOnlyList<GpuAdapter> gpus = Array.Empty<GpuAdapter>();
		static long gpusAt = -1;

		/// <summary>The graphics cards, looked up at most every 5 minutes: the page asks on every poll, and cards rarely come or go.</summary>
		static IReadOnlyList<GpuAdapter> Gpus() {
			// The demo (DemoMode, HEIWARD_DEMO=1): its made-up PC's graphics cards, never this one's.
			if (DemoMode.World is { } demo) return demo.Gpus;
			lock (gpusLock) {
				if (gpusAt < 0 || Environment.TickCount64 - gpusAt > 5 * 60_000) {
					gpus = GpuAdapters.List();
					gpusAt = Environment.TickCount64;
				}
				return gpus;
			}
		}

		/// <summary>
		/// For the page: the cards (the one Windows uses by default first in DXGI's list), the one to suggest, and
		/// whether the choice is locked (a scan running, or the Store version's setup).
		/// </summary>
		static object GpuView(AgentConfig cfg) {
			IReadOnlyList<GpuAdapter> cards = Gpus();
			string chosen = cfg.Gpu ?? "";
			return new {
				cards = cards.Select(g => new { key = g.Key, memory = (long)g.DedicatedMemory }),
				windowsDefault = cards.Count > 0 ? cards.MinBy(g => g.Index)!.Key : null,
				recommended = GpuAdapters.Recommended(cards)?.Key,
				chosen,
				// A card the settings name that isn't on this PC now: scans use Windows' default meanwhile.
				missing = chosen.Length > 0 && GpuAdapters.Find(chosen, cards) == null,
				locked = ScanBusy() || StoreSetup.Running,
				lockedText = GpuLockedText,
			};
		}

		/// <summary>
		/// For the page's Settings: the accelerator AI matching last ran on (as the manor names it), the card, why it fell
		/// back, the accelerators that failed for Heiward lately (its own markers), which Auto skips until their 10 minutes are up,
		/// and the graphics cards that can't be used on this PC (no failure: one plain line each).
		/// </summary>
		static object AcceleratorView(AiStatus? ai) => new {
			inUse = ai?.Kind == null ? null : ai.Accelerator,
			card = ai?.Kind == "gpu" ? ai.Card : null,
			fallback = ai?.Kind == null ? null : ai.Fallback,
			failed = AiStatus.Failures(Gpus()).Select(f => new { id = f.Id, name = f.Name, sinceUtc = f.SinceUtc, untilUtc = f.UntilUtc, reason = f.Reason, by = f.By }),
			unusable = AiStatus.Unusable(Gpus()).Select(u => new { id = u.Card.AcceleratorId, name = u.Card.Key, sinceUtc = u.Check.AtUtc, reason = u.Check.Reason }),
		};

		/// <summary>
		/// Why Scan now on <paramref name="what"/> ("this folder", "this drive") didn't start, and when it can: only one scan runs
		/// at a time, and this one isn't put off to a later time by itself.
		/// </summary>
		internal static string BusyText(string what) =>
			$"Another scan is running now, so {what} wasn't scanned. Once that scan has finished, scan {what} again.";

		/// <summary>A scan holds scan.lock, or one this page started is still starting.</summary>
		static bool ScanBusy() {
			bool locked = AgentScanner.IsRunning();
			return ScanLaunch.Starting(locked, DateTime.UtcNow) || locked;
		}

		static bool DevBusy() {
			bool locked = DevScan.IsRunning();
			return DevLaunch.Starting(locked, DateTime.UtcNow) || locked;
		}

		static bool GamesBusy() {
			bool locked = GameScan.IsRunning();
			return GameLaunch.Starting(locked, DateTime.UtcNow) || locked;
		}

		/// <summary>A running scan's progress, and whether scans are paused or it is stopping: what the page's light poll draws.</summary>
		internal static object Progress(AgentConfig cfg) => new { scan = ScanView(), agent = AgentView(cfg) };

		/// <summary>
		/// This PC's drives at a glance alone, for Manor's disk tile (/api/glance): read as <see cref="State"/> reads it, the
		/// report, the index, the decisions and the developer and games reports, and nothing else.
		/// </summary>
		internal static DiskGlance Glance(AgentConfig cfg) {
			ScanIndex? index = ScanIndex.Load();
			var decisions = DecisionStore.Load();
			var pending = Estate.PageSets.Groups().Where(g => !decisions.ContainsKey(g.Key)).ToList();
			Manor? manor = Manor.Load();
			DevReport? devReport = DevMode.Of(cfg, manor).On ? ManorRoles.Now().View(DevReport.Load()) : null;
			GameReport? gameReport = GameMode.Of(cfg, manor).On ? GameReport.Load() : null;
			return Glance(ExplorerView.Drives(cfg, index, pending), index, pending, devReport, gameReport);
		}

		/// <summary>This PC's drives at a glance, from what's here already (<see cref="DiskGlance"/>).</summary>
		static DiskGlance Glance(IReadOnlyList<DriveCard> drives, ScanIndex? index, List<ReportGroup> pending, DevReport? devReport, GameReport? gameReport) {
			var devItems = devReport?.Categories.SelectMany(c => c.Items).ToList() ?? [];
			// The games: what's installed, and what they left (a game installed twice or idle is installed already).
			var gameItems = gameReport?.Items.Where(i => !i.Info).ToList() ?? [];
			long gamesBytes = (gameReport?.Games.Sum(g => g.Bytes) ?? 0) + gameItems.Sum(i => i.Bytes);
			return DiskGlance.Build(drives, index, devItems.Sum(i => i.Bytes), devItems.Where(i => i.Suggested).Sum(i => i.Bytes),
				pending.Sum(g => g.ReclaimBytes), RecycleBinSize.Of(drives), gamesBytes, gameItems.Where(i => i.Suggested && i.Blocked == null).Sum(i => i.Bytes));
		}

		/// <summary>Everything the page draws, in one poll.</summary>
		internal static object State(AgentConfig cfg) {
			// The last report, whichever build made it, read once; the page shows this build's own (Report.Load).
			Report? anyReport = Report.LoadAny();
			Report? report = anyReport?.Build == AppBuild.Current ? anyReport : null;
			ScanIndex? index = ScanIndex.Load();
			var decisions = DecisionStore.Load();
			// Manor's Developer options, or Heiward's own switch: read on every poll, so the page follows a change in Manor.
			Manor? manor = Manor.Load();
			DevMode devMode = DevMode.Of(cfg, manor);
			// At a manor, who keeps git state and pull requests (ManorRoles), read on every poll too.
			ManorRoles roles = ManorRoles.Now();
			DevReport? devReport = devMode.On ? roles.View(DevReport.Load()) : null;
			// Game mode the same way: Heiward's own switch, or Manor once its settings say.
			GameMode gameMode = GameMode.Of(cfg, manor);
			GameReport? gameReport = gameMode.On ? GameReport.Load() : null;
			// This PC's own sets, then those another PC found here (Estate.ForeignFindings), each marked with that PC's name.
			var groups = Estate.PageSets.With(report?.Groups);
			var pending = groups.Where(g => !decisions.ContainsKey(g.Key)).ToList();
			var byKey = groups.DistinctBy(g => g.Key).ToDictionary(g => g.Key);
			var drives = ExplorerView.Drives(cfg, index, pending);
			var glance = Glance(drives, index, pending, devReport, gameReport);
			RunTimes runs;
			try { runs = RunTimes.Now(cfg); }
			catch { runs = new RunTimes(null, null, null, null); } // as the agent's status does: the page shows without the time
			AiStatus? ai = AiStatus.Load();
			// The History: newest first, a folder-wide action (a batch) as one row, cleared entries left out.
			var done = decisions
				.Where(d => !d.Value.Unlisted)
				.GroupBy(d => d.Value.Batch != null ? "batch:" + d.Value.Batch + ":" + d.Value.Action : "key:" + d.Key)
				.Select(rows => {
					var d = rows.MaxBy(r => r.Value.AtUtc);
					ReportGroup? g = rows.Count() == 1 ? byKey.GetValueOrDefault(d.Key) : null;
					return new {
						key = d.Key, batch = d.Value.Batch, folder = d.Value.Folder, sets = rows.Count(),
						action = d.Value.Action, atUtc = d.Value.AtUtc, recycled = rows.Sum(r => r.Value.Recycled.Count), recycledBytes = rows.Sum(r => r.Value.RecycledBytes),
						kind = g?.Kind, keepName = g?.Items.FirstOrDefault(i => i.Keep)?.Name, inReport = rows.Any(r => byKey.ContainsKey(r.Key)),
						label = d.Value.Action is "dev-cleaned" or "branches-pruned" or "game-recycled" ? d.Value.Recycled.FirstOrDefault() : null,
						auto = d.Value.Auto,
					};
				})
				.OrderByDescending(r => r.atUtc)
				.Take(100)
				.ToList();
			return new {
				report = report == null ? null : new {
					report.ScannedAtUtc, report.DurationSec, report.Device, report.FilesScanned, report.Folders, report.ExcludedExtensions, report.Notes,
				},
				// The last report is another build's, set aside until a scan with this one (ScanIfDue).
				updated = report == null && anyReport != null,
				pending,
				done,
				totals = new {
					groups = pending.Count,
					similar = pending.Count(g => g.Kind == "similar"),
					reclaimableBytes = pending.Sum(g => g.ReclaimBytes),
					recycledBytes = decisions.Values.Sum(d => d.RecycledBytes),
					decisions = decisions.Count,
				},
				dev = DevSummary(devMode, devReport, roles),
				games = GamesSummary(gameMode, gameReport),
				// Without Manor, About's Castellan card; with Manor, null: none (ManorCard).
				manorCard = ManorCard.For(manor),
				auto = AutoView(report, devReport, decisions, gameReport),
				drives,
				glance,
				// The Dev Drives' files and the job that wins back what they hold beyond what they use (DevDrives); null on a PC without.
				devDrives = DevDrives.View(DevDrives.Pending(), () => DevDrives.Now(), devMode.On, manor != null),
				hotspots = ExplorerView.Hotspots(pending, 6),
				scan = ScanView(),
				// Another of the person's PCs scanning this one, or this one scanning another's (Estate.ScanForOthers); null without the Estate.
				remote = DemoMode.World != null ? null : Estate.ScanForOthers.View(), // the demo's PC has no Estate to ask
				setup = StoreSetup.View(cfg.Port),
				// A new install's tour opens by itself once the setup is done (PageTour): the install says so, not the browser.
				tourDue = PageTour.Due,
				agent = AgentView(cfg),
				// Settings' About: this build ("1.6.0+<commit>") and where it came from.
				about = DemoMode.World?.About ?? new { build = AppBuild.Current, store = StorePackage.IsPackaged, dev = DevBuild.Current, update = SelfUpdate.View(cfg) },
				ai,
				accelerators = AcceleratorView(ai),
				gpu = GpuView(cfg),
				// dueUtc: when the next scan is due by the last one and the interval, as the page starting checks (ScanIfDue).
				// text: "scans every 6 hours on AC power", for Settings' "Where its work runs".
				// nextUtc: the next scheduled scan, after any a bump stands in for (skipped: those, ScanBump).
				schedule = new {
					next = Scheduler.NextRun(), everyMinutes = ScanEveryMinutes(cfg), text = Scheduler.Describe(cfg),
					dueUtc = ScanWhenDue.NextUtc(anyReport?.ScannedAtUtc, AgentScanner.LastStartedUtc(), ScanEveryMinutes(cfg)),
					nextUtc = runs.NextRunAt,
					skipped = ScanBump.Load() is { } bump && !bump.Spent(DateTime.UtcNow, ScanEveryMinutes(cfg))
						? new { firstUtc = bump.FirstSlotUtc, lastUtc = bump.LastSlotUtc, scannedUtc = bump.ScannedUtc } : null,
				},
				// The settings file's path only with developer mode on: the page shows no file names otherwise.
				config = new {
					folders = ScanScope.Roots(cfg), allDrives = cfg.ScanAllDrives, cfg.ExcludeExtensions, cfg.AiDevice, path = devMode.On ? DemoMode.World?.ConfigPath ?? AgentPaths.Config : null,
					cfg.KeepHistory, cfg.ScanSpeed, fullSpeedCores = cfg.ParallelismFor(true),
						backgroundCpuPercent = Math.Round(cfg.BackgroundCpuCap(Environment.ProcessorCount)),
						cfg.MoreMemory, moreMemoryBytes = HEI.Core.FFTools.FFmpegNative.HardwareVideoDecode.MoreMemoryBytes,
				},
			};
		}

		/// <summary>
		/// Whether Heiward scans on its own: paused (and until when), or with its scan task gone or disabled in
		/// Task Scheduler although settings.json asks for scheduled scans. A development build has no scan task:
		/// the page says so instead.
		/// </summary>
		static object AgentView(AgentConfig cfg) {
			DateTime now = DateTime.UtcNow;
			AgentPause? pause = AgentPause.Load(now);
			return new {
				paused = pause != null,
				pausedUntilUtc = pause?.UntilUtc,
				pausedText = pause?.Describe(now),
				// Its first scan in the manor's first-round line (FirstRound): "waiting" or "running", else null.
				firstRound = FirstRound.Now(),
				// A new install's first scan waits for the person (FirstScanWait): the tour's last step and the banner ask.
				firstScanWaits = FirstScanWait.Waiting,
				dev = DevBuild.Current,
				scheduleMissing = !DevBuild.Current && cfg.ScanEveryMinutes > 0 && Scheduler.NextRun() == null,
				stopping = AgentScanner.IsRunning() && ScanStop.Requested(AgentScanner.ReadStatus()?.StartedUtc ?? DateTime.MinValue),
			};
		}

		/// <summary>
		/// The home page's developer card: totals per category of the last check. And for Settings, whether developer mode
		/// is on, and with <c>manor</c>, that Manor's Developer options decide it: the page shows which way, with a link to
		/// Manor's page, in place of its switch. <c>roles</c>: at a manor, who keeps worktrees and branches (Reeve) and pull
		/// requests (the Steward) in Heiward's place, with their pages (<see cref="ManorRoles"/>).
		/// </summary>
		static object DevSummary(DevMode mode, DevReport? r, ManorRoles roles) {
			return new {
				enabled = mode.On,
				manor = mode.ByManor ? new { name = mode.Manor.Name, url = mode.Manor.Url, note = mode.ManorNote } : null,
				roles = roles.Describe(),
				running = mode.On && DevBusy(),
				scannedAtUtc = r?.ScannedAtUtc,
				totalBytes = r?.Categories.SelectMany(c => c.Items).Sum(i => i.Bytes) ?? 0,
				suggestedBytes = r?.Categories.SelectMany(c => c.Items).Where(i => i.Suggested).Sum(i => i.Bytes) ?? 0,
				// A category emptied by cleaning since the check has nothing to show.
				categories = r?.Categories.Where(c => c.Items.Count > 0).Select(c => new { c.Key, c.Title, bytes = c.Items.Sum(i => i.Bytes), count = c.Items.Count }).ToList(),
			};
		}

		/// <summary>
		/// The home page's games card and the Settings switch: whether game mode is on, and who decides it (Manor, once its settings
		/// say: the page shows which way, with a link, in place of its switch); then the last games check's totals per category.
		/// </summary>
		static object GamesSummary(GameMode mode, GameReport? r) {
			var items = r?.Items.Where(i => !i.Info).ToList() ?? [];
			return new {
				enabled = mode.On,
				manor = mode.ByManor ? new { name = mode.Manor.Name, url = mode.Manor.Url, note = mode.ManorNote } : null,
				running = mode.On && GamesBusy(),
				scannedAtUtc = r?.ScannedAtUtc,
				installed = r?.Games.Count ?? 0,
				installedBytes = r?.Games.Sum(g => g.Bytes) ?? 0,
				totalBytes = items.Sum(i => i.Bytes),
				suggestedBytes = items.Where(i => i.Suggested && i.Blocked == null).Sum(i => i.Bytes),
				categories = r?.Categories.Where(c => c.Items.Count > 0).Select(c => new { c.Key, c.Title, bytes = c.Items.Sum(i => i.Bytes), count = c.Items.Count }).ToList(),
			};
		}

		/// <summary>Automatic cleanup for the page: the settings, what happens to each thing and when, and the last run.</summary>
		static object AutoView(Report? report, DevReport? dev, Dictionary<string, Decision> decisions, GameReport? games) {
			AgentConfig fresh = AgentConfig.Load(); // settings.json, as the page or the user last left it
			AutoCleanState s = AutoCleanState.Load();
			AutoPlan plan = AutoCleaner.Plan(fresh, report, dev, decisions, s, DateTime.UtcNow, games);
			static object Upcoming(IEnumerable<AutoPlanEntry> entries) {
				var due = entries.Where(e => e.DueUtc != null).ToList();
				return new { count = due.Count, files = due.Sum(e => e.Count), bytes = due.Sum(e => e.Bytes), firstDueUtc = due.Min(e => e.DueUtc) };
			}
			return new {
				settings = fresh.AutoClean,
				fresh.StaleProjectDays,
				fresh.TempUntouchedDays,
				groups = plan.Groups,
				devItems = plan.DevItems,
				repos = plan.Repos,
				gameItems = plan.GameItems,
				upcoming = new { groups = Upcoming(plan.Groups.Values), dev = Upcoming(plan.DevItems.Values), branches = Upcoming(plan.Repos.Values), games = Upcoming(plan.GameItems.Values) },
				lastRun = s.Runs.FirstOrDefault(),
			};
		}

		/// <summary>
		/// The setup window closed before Heiward was set up: nothing else will ask for this page, and a Heiward that
		/// isn't installed has no business staying up. Once it's set up, the page stays as the installed copy's. The Store
		/// version's page standing aside for Castellan's copy stops the same way, once it's closed.
		/// </summary>
		static async Task StopWhenAbandonedAsync(IHostApplicationLifetime lifetime) {
			try {
				while (!lifetime.ApplicationStopping.IsCancellationRequested && StoreSetup.Needed) {
					await Task.Delay(TimeSpan.FromSeconds(30), lifetime.ApplicationStopping);
					if (StoreSetup.Abandoned(DateTime.UtcNow)) {
						AgentPaths.AppendLog(CastellanCopy.StoreStandsAside
							? "the Microsoft Store version's page was closed: it stops (Castellan keeps Heiward on this PC)"
							: "setup window closed before Heiward was set up: the page stops");
						lifetime.StopApplication();
						return;
					}
				}
			}
			catch (OperationCanceledException) { }
		}

		[System.Text.RegularExpressions.GeneratedRegex(@"^[a-z0-9-]+\.svg$")]
		internal static partial System.Text.RegularExpressions.Regex SetupArtName();

		/// <summary>A picture from wwwroot\setup; MSBuild names the resource with this OS's folder separator.</summary>
		internal static string? SetupArt(string name) {
			foreach (string sep in new[] { "/", "\\" }) {
				using Stream? s = Assembly.GetExecutingAssembly().GetManifestResourceStream("wwwroot/setup" + sep + name);
				if (s == null) continue;
				using var r = new StreamReader(s);
				return r.ReadToEnd();
			}
			return null;
		}

		internal static string Asset(string name) {
			using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("wwwroot/" + name)
				?? throw new FileNotFoundException(name);
			using var r = new StreamReader(s);
			return r.ReadToEnd();
		}

		/// <summary>This account's Heiward page answers on <paramref name="port"/> (<see cref="PingAsync"/>): never another account's.</summary>
		/// <param name="fromStore">Only the Store version's page counts (a GitHub copy's says "store":false, or nothing).</param>
		public static async Task<bool> IsUpAsync(int port, bool fromStore = false) =>
			await PingAsync(port) is { } ping && (!fromStore || ping.Store);

		/// <summary>
		/// The exe serving this account's Heiward page on <paramref name="port"/>: "" from a build whose ping doesn't say, null
		/// when none answers (another account's page is none).
		/// </summary>
		public static async Task<string?> PageExeAsync(int port) => (await PingAsync(port))?.Exe;

		/// <summary>What this account's Heiward page on a port says of itself: its exe ("" when it doesn't say), whether it's the Store version's, and whether it has #/uninstall.</summary>
		internal sealed record PagePing(string Exe, bool Store, bool UninstallPage);

		/// <summary>This account's Heiward page's /api/ping on <paramref name="port"/> (<see cref="ReadPing"/>); null when none answers there.</summary>
		internal static async Task<PagePing?> PingAsync(int port) {
			try {
				using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
				return ReadPing(await http.GetStringAsync($"http://127.0.0.1:{port}/api/ping"), () => PageAccount.ListenedByThisAccount(port));
			}
			catch { return null; }
		}

		/// <summary>
		/// A ping that's this account's Heiward page's: app "heiward", and account this account's (<see cref="PageAccount.Mine"/>).
		/// A build from before pings said the account is this account's when this account's program is the one listening
		/// (<paramref name="listenedByThisAccount"/>, Windows' TCP table). Null for anything else: another account's page, or not Heiward.
		/// </summary>
		internal static PagePing? ReadPing(string body, Func<bool> listenedByThisAccount) {
			try {
				using var ping = System.Text.Json.JsonDocument.Parse(body);
				var root = ping.RootElement;
				if (root.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
				string? Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
				bool True(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.True;
				if (Text("app") != "heiward") return null;
				bool ours = root.TryGetProperty("account", out _) ? Text("account") == PageAccount.Mine : listenedByThisAccount();
				return ours ? new PagePing(Text("exe") ?? "", True("store"), True("uninstallPage")) : null;
			}
			catch (System.Text.Json.JsonException) { return null; }
		}

		/// <summary>What another account's program gets from this page: nothing of it, and where its own Heiward is.</summary>
		internal const string AnotherAccountsPage =
			"This Heiward page belongs to another account on this PC. Each account has its own: open Heiward from your Start menu.";

		/// <summary>
		/// The connection from <paramref name="remote"/> to the page's <paramref name="local"/> end comes from a program of this
		/// account (<see cref="PageAccount"/>); false when it's another account's, or when that can't be told.
		/// </summary>
		static bool FromThisAccount(System.Net.EndPoint? remote, System.Net.EndPoint? local, Func<IPEndPoint, IPEndPoint, (int? Pid, string? Sid)> caller) {
			if (remote is not IPEndPoint from || local is not IPEndPoint to) return false;
			(int? pid, string? sid) = caller(from, to);
			if (PageAccount.IsThisAccount(sid)) return true;
			// Once in ten minutes at most: a program asking every few seconds would fill the log.
			DateTime now = DateTime.UtcNow;
			if (now - lastRefusalLogged > TimeSpan.FromMinutes(10)) {
				lastRefusalLogged = now;
				AgentPaths.AppendLog($"review page: refused {(pid is int p ? $"process {p}" : "a program Windows didn't name")}, " +
					(sid == null ? "whose account Windows wouldn't say (another account's, a service's or one run as administrator)" : "of another Windows account"));
			}
			return false;
		}

		static DateTime lastRefusalLogged = DateTime.MinValue;

		/// <summary>
		/// The port this account's page uses: <see cref="AgentConfig.Port"/>, unless a program of another account listens there
		/// (its Heiward, on a PC where more than one account signs in, or anything else). Then a free port of its own, saved in
		/// settings.json, so this account's programs find its page there from now on, and it keeps that port.
		/// </summary>
		/// <param name="heldByAnother">Whether another account's program listens on a port: Windows' TCP table (<see cref="PageAccount.HeldByAnother"/>), unless a test says.</param>
		internal static int OwnPort(AgentConfig cfg, Func<int, bool>? heldByAnother = null) {
			heldByAnother ??= PageAccount.HeldByAnother;
			if (!heldByAnother(cfg.Port)) return cfg.Port;
			int was = cfg.Port, port = CastellanCopy.FreePort();
			// What settings.json says now, and this port: never what this process changed in memory and didn't save.
			try {
				AgentConfig saved = AgentConfig.Load();
				saved.Port = port;
				saved.Save();
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
				AgentPaths.AppendLog($"review page: port {port} couldn't be kept in settings.json: {e.Message}");
			}
			cfg.Port = port;
			AgentPaths.AppendLog($"review page: another Windows account's program has port {was}, so this account's page moves to port {port}, kept in settings.json");
			return port;
		}

		/// <summary>
		/// Asks the page on <paramref name="port"/> to close (/api/quit), with the token from the page it serves, as
		/// its own buttons would. A program on this PC can read that page; another web page can't (the Host and
		/// Origin checks).
		/// </summary>
		/// <returns>True once it said it would: false from a build without /api/quit, during the Store version's setup, or
		/// for another account's page, which is never asked.</returns>
		/// <param name="why"><see cref="QuitForUpdate"/>: this copy's installer is about to replace it (a page of an older build closes all the same).</param>
		public static async Task<bool> AskToCloseAsync(int port, string? why = null) {
			if (await PingAsync(port) == null) return false;
			try {
				using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
				if (TokenIn(await http.GetStringAsync($"http://127.0.0.1:{port}/")) is not string token) return false;
				using var quit = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/api/quit" + (why != null ? "?why=" + Uri.EscapeDataString(why) : ""));
				quit.Headers.Add("X-Agent-Token", token);
				using HttpResponseMessage answer = await http.SendAsync(quit);
				return answer.IsSuccessStatusCode;
			}
			catch { return false; }
		}

		/// <summary>/api/quit's why when this copy's own installer asks: it's about to replace this copy (<see cref="Installer"/>).</summary>
		public const string QuitForUpdate = "update";

		/// <summary>The page was asked to close for an update (<see cref="QuitForUpdate"/>): what its stop tells another PC it scans or is scanned by.</summary>
		internal static bool Updating { get; set; }

		/// <summary>The token in a page this server served (index.html's agent-token), or null.</summary>
		internal static string? TokenIn(string page) =>
			PageToken.Match(page) is { Success: true } m ? m.Groups[1].Value : null;

		static readonly Regex PageToken = new("<meta name=\"agent-token\" content=\"([0-9a-f]+)\">", RegexOptions.CultureInvariant);

		/// <summary>
		/// Starts the review page in its own process (no window) unless it is already up: on this account's port (<see cref="OwnPort"/>),
		/// which <paramref name="cfg"/> then has.
		/// </summary>
		public static void EnsureRunningInBackground(AgentConfig cfg) {
			if (IsUpAsync(OwnPort(cfg)).GetAwaiter().GetResult()) return;
			StartDetached("serve", "--no-browser");
		}

		/// <summary>
		/// The Store version's page standing aside for Castellan's copy (<see cref="CastellanCopy"/>), started in its own
		/// process unless it's up: on a free port of its own, never the review page's. Its port once it answers; null when
		/// it didn't within 10 seconds.
		/// </summary>
		public static async Task<int?> EnsureAsideRunningAsync(CancellationToken ct) {
			if (CastellanCopy.PagePort() is int up && await IsUpAsync(up, fromStore: true)) return up;
			StartDetached("serve", "--no-browser");
			for (int i = 0; i < 40; i++) {
				await Task.Delay(250, ct);
				if (CastellanCopy.PagePort() is int port && await IsUpAsync(port, fromStore: true)) return port;
			}
			return null;
		}

		/// <summary>
		/// The scan for the page. A scan this page has just started counts as running from the moment it's
		/// started (<c>starting</c>), so the page shows it at once; its status file is the last scan's until
		/// it writes its own, so none is given, and <c>roots</c> says what it will read when that isn't every drive.
		/// <c>last</c>: how the last scan ended (<see cref="LastScan"/>), so the page that started one says how it went, what it
		/// found in the folder or drive it was asked for, or why it read nothing.
		/// </summary>
		static object ScanView() {
			bool locked = AgentScanner.IsRunning();
			bool starting = ScanLaunch.Starting(locked, DateTime.UtcNow);
			return new {
				running = locked || starting,
				starting,
				roots = starting ? ScanLaunch.Roots : null,
				status = starting ? null : AgentScanner.ReadStatus(),
				last = LastScan.Load(),
			};
		}

		static Process? StartDetached(params string[] args) {
			var psi = new ProcessStartInfo(Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "hei.exe")) { UseShellExecute = false, CreateNoWindow = true };
			foreach (string a in args) psi.ArgumentList.Add(a);
			Installer.KeepStdHandlesToSelf(); // it outlives this process, or may
			return Process.Start(psi);
		}

		/// <summary>The name the page goes by: Heiward's own, on this PC only (see the Host check).</summary>
		public const string HostName = "heiward.localhost";

		public static string PageUrl(int port) => $"http://{HostName}:{port}/";

		/// <summary>The page in an Edge app window, as the setup's (<see cref="Installer.OpenAppWindow"/>); the default browser without Edge.</summary>
		public static void OpenBrowser(int port) => Installer.OpenAppWindow(PageUrl(port));

		internal static void OpenInDefaultBrowser(string url) =>
			Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
	}
}
