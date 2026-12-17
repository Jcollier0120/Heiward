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

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HEI.Agent {
	/// <summary>
	/// The demo's page (<see cref="DemoMode"/>): the review page's own files, and its GET answers from the review page's own
	/// builders (<see cref="ReviewServer.State"/>, Glance, Progress, Ping), which read the demo's data folder and, through the
	/// hooks, the made-up PC (<see cref="DemoWorld"/>). The folder tree, folder sizes, thumbnails and pull requests, which the
	/// review page reads from disk and the network, come from the made-up PC itself. Every POST is refused: nothing changes.
	/// None of the review page's background work (scans, the journals, the disk watch, the Dev Drives job, self-update) starts.
	/// </summary>
	static class DemoServer {
		/// <summary>A free port on 127.0.0.1, never the review page's own (18484 or 28484), so the demo runs beside Heiward.</summary>
		public static int FreePort() {
			var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			int port = ((IPEndPoint)listener.LocalEndpoint).Port;
			listener.Stop();
			return port;
		}

		public static async Task<int> RunAsync(DemoWorld world, AgentConfig cfg, int port, bool openBrowser, CancellationToken ct) {
			string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
			var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { $"{ReviewServer.HostName}:{port}", $"127.0.0.1:{port}", $"localhost:{port}" };

			var builder = WebApplication.CreateSlimBuilder();
			builder.Logging.ClearProviders();
			builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, port));
			var app = builder.Build();

			app.Use(async (ctx, next) => {
				if (!hosts.Contains(ctx.Request.Host.Value ?? "")) {
					ctx.Response.StatusCode = StatusCodes.Status421MisdirectedRequest;
					return;
				}
				ctx.Response.Headers.XContentTypeOptions = "nosniff";
				ctx.Response.Headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self'; style-src 'self'; script-src 'self'; frame-ancestors 'none'";
				// Nothing the page asks to do happens: no cleanup, no setting, no scan.
				if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)) {
					ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
					await ctx.Response.WriteAsJsonAsync(new { error = DemoMode.Refusal });
					return;
				}
				ctx.Response.Headers.CacheControl = "no-store";
				await next();
			});

			app.MapGet("/", () => Results.Content(Manor.Stamp(ReviewServer.Asset("index.html").Replace("__AGENT_TOKEN__", token), null), "text/html; charset=utf-8"));
			foreach (var (name, type) in new[] {
				("app.js", "text/javascript; charset=utf-8"), ("app.css", "text/css; charset=utf-8"), ("theme.js", "text/javascript; charset=utf-8"),
				("tour.js", "text/javascript; charset=utf-8"), ("trail.js", "text/javascript; charset=utf-8"),
			})
				app.MapGet("/" + name, () => Results.Content(ReviewServer.Asset(name), type));
			app.MapGet("/favicon.svg", (HttpContext ctx) => {
				ctx.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'";
				return Results.Content(ReviewServer.Asset("favicon.svg"), "image/svg+xml");
			});
			app.MapGet("/setup/{name}", (HttpContext ctx, string name) => {
				if (!ReviewServer.SetupArtName().IsMatch(name) || ReviewServer.SetupArt(name) is not string svg) return Results.NotFound();
				ctx.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:";
				return Results.Content(svg, "image/svg+xml");
			});
			app.MapGet("/license.txt", () => Results.Bytes(LicenseTexts.Read(LicenseTexts.License), "text/plain; charset=utf-8"));
			app.MapGet("/third-party-notices.txt", () => Results.Bytes(LicenseTexts.Read(LicenseTexts.Notices), "text/plain; charset=utf-8"));

			app.MapGet("/api/ping", () => Results.Content(Ping(cfg).ToJsonString(), "application/json; charset=utf-8"));
			app.MapGet("/api/state", () => Results.Content(State(world, cfg).ToJsonString(), "application/json; charset=utf-8"));
			app.MapGet("/api/progress", () => Results.Json(ReviewServer.Progress(cfg), AgentConfig.Json));
			app.MapGet("/api/glance", () => Results.Json(new { glance = ReviewServer.Glance(cfg) }, AgentConfig.Json));
			// Its window's place: none kept, so a window opens where Windows puts it.
			app.MapGet("/api/window", () => Results.Json(new { place = (object?)null }, AgentConfig.Json));
			app.MapGet("/api/tree", (string path, bool? all) =>
				world.Tree(path, all == true, cfg) is { } listing ? Results.Json(listing, AgentConfig.Json)
					: Results.NotFound(new { error = "That folder isn't one Heiward scans." }));
			app.MapGet("/api/sizes", (HttpContext ctx) => Results.Json(world.Sizes(ctx.Request.Query["path"]), AgentConfig.Json));
			app.MapGet("/api/thumb/{key}/{index:int}", (HttpContext ctx, string key, int index) => {
				if (world.Thumbnail(key, index) is not { } picture) return Results.NotFound();
				ctx.Response.Headers.ContentSecurityPolicy = "default-src 'none'";
				return Results.Bytes(picture.Body, picture.Type);
			});
			app.MapGet("/api/dev", () => DevMode.Now(cfg) is { On: false } off ? Results.Conflict(new { error = off.PageOffText })
				: Results.Json(new { report = DevReport.Load() ?? new DevReport(), projects = AgentConfig.Load().DevProjects, roles = ManorRoles.Standalone.Describe() }, AgentConfig.Json));
			app.MapGet("/api/dev/pulls", () => DevMode.Now(cfg) is { On: false } off ? Results.Conflict(new { error = off.PageOffText })
				: Results.Json(world.Pulls(DateTime.UtcNow), AgentConfig.Json));
			app.MapGet("/api/games", () => GameMode.Now(cfg) is { On: false } off ? Results.Conflict(new { error = off.PageOffText })
				: Results.Json(new { report = GameReport.Load() ?? new GameReport() }, AgentConfig.Json));

			await app.StartAsync(ct);
			Console.WriteLine($"Heiward's demo: {ReviewServer.PageUrl(port)}");
			if (openBrowser) ReviewServer.OpenBrowser(port);
			try { await app.WaitForShutdownAsync(ct); }
			catch (OperationCanceledException) { }
			return 0;
		}

		/// <summary>
		/// The review page's ping (<see cref="ReviewServer.Ping"/>), with <c>demo: true</c>: no exe path or account, and the
		/// Store's copy, as the made-up PC has.
		/// </summary>
		internal static JsonNode Ping(AgentConfig cfg) {
			JsonNode ping = JsonSerializer.SerializeToNode(ReviewServer.Ping(cfg), AgentConfig.Json)!;
			ping["exe"] = null;
			ping["account"] = null;
			ping["store"] = true;
			ping["demo"] = true;
			return ping;
		}

		/// <summary>
		/// The review page's state (<see cref="ReviewServer.State"/>). Its setup's version and NPU name are this build's and
		/// this PC's, which the page shows only during a setup the demo never has, and Settings' cores are this PC's
		/// processor's: the made-up PC's in their place, by the same settings.
		/// </summary>
		internal static JsonNode State(DemoWorld world, AgentConfig cfg) {
			JsonNode state = JsonSerializer.SerializeToNode(ReviewServer.State(cfg), AgentConfig.Json)!;
			if (state["setup"] is JsonObject setup) {
				setup["version"] = DemoWorld.Version;
				setup["npuName"] = world.NpuDisplayName;
			}
			if (state["config"] is JsonObject config) {
				config["fullSpeedCores"] = cfg.Parallelism > 0 ? cfg.Parallelism : Math.Max(2, DemoWorld.Processors - 1);
				config["backgroundCpuPercent"] = Math.Round(cfg.BackgroundCpuCap(DemoWorld.Processors));
			}
			return state;
		}
	}
}
