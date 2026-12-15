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
/// The Dev Drives job at the top of the home page (the owner, 2026-12-14: a finding said "Turn it on in Heiward", and its
/// offer, at the foot of the Drives tab, went unfound in Settings and the Developer area: "Perhaps we should show this at
/// the top when it's not enabled", "maybe in the glance cards"). The tile's and the pointer's conditions run app.js's own
/// functions in a JavaScript engine, against /api/state's devDrives as the page gets it.
/// </summary>
public sealed class DevDrivesTileTests {
	const long GB = 1L << 30;
	const long Worth = 58_411_174_298; // 54.4 GB
	static string Script => ThePage.Asset("app.js").ReplaceLineEndings("\n");

	const string FakeDom = """
		function makeEl(tag) {
		  return { tagName: tag.toUpperCase(), children: [], className: '', textContent: '', listeners: 0,
		    addEventListener: function () { this.listeners++; },
		    append: function () { for (var i = 0; i < arguments.length; i++) this.children.push(arguments[i]); } };
		}
		var document = { createElement: makeEl };
		function openDevDrives() {}
		// Each piece of text the element shows, with its class, in order.
		function texts(e) { var out = []; (function walk(n) { if (n.textContent) out.push(n.className + '|' + n.textContent); n.children.forEach(walk); })(e); return out; }
		""";

	static Engine PageEngine() {
		string script = Script;
		var js = new Engine();
		js.Execute(FakeDom);
		foreach (string name in new[] { "el", "bytes", "devDrivesWhen", "devDrivesOffer", "devDrivesTile", "devDrivesPointer" }) js.Execute(ThePage.Function(script, name));
		return js;
	}

	/// <summary>/api/state's devDrives: the job off, with 54.4 GB the card offers, unless the test says otherwise.</summary>
	static object DevDrives(bool on = false, long worth = Worth, string? pending = null, bool armed = false, long? armedBytes = null, bool running = false,
		bool atShutdown = true, string fastStartup = "on", bool measured = false) => new {
		on, pending, manor = false, worthBytes = worth, measured, armed, armedBytes, running, atShutdown, fastStartup, update = !atShutdown,
		disks = new[] { new { name = "E: Dev Data", slackBytes = 34 * GB }, new { name = "D: Developer Projects", slackBytes = 20 * GB } },
		thresholds = new { worthBytes = 10 * GB, everyDays = 3 },
	};

	static Dictionary<string, string>? Tile(Engine js, object? devDrives) {
		js.SetValue("d", JsonSerializer.Serialize(devDrives));
		string json = js.Evaluate("JSON.stringify(devDrivesTile(JSON.parse(d)))").AsString();
		return JsonSerializer.Deserialize<Dictionary<string, string>?>(json);
	}

	static string[]? Pointer(Engine js, object? devDrives) {
		js.SetValue("d", JsonSerializer.Serialize(devDrives));
		return JsonSerializer.Deserialize<string[]?>(js.Evaluate("var p = devDrivesPointer(JSON.parse(d)); JSON.stringify(p && texts(p))").AsString());
	}

	[Fact]
	public void TheJobOff_WithSomethingToWinBack_IsATileThatSaysHowMuch_AndLeadsToTurningItOn() {
		Dictionary<string, string> tile = Tile(PageEngine(), DevDrives())!;
		Assert.Equal("54.4 GB", tile["value"]);
		// Off, all Heiward can know is how much its files don't use: some of that could come back, not all (this PC's first
		// run, 2026-12-15: 9.7 GB of 50).
		Assert.Equal("that your Dev Drives' files don't use: some of it could come back", tile["note"]);
		Assert.Equal("Turn it on", tile["act"]);
		Assert.Equal("offer", tile["tone"]);
	}

	[Fact]
	public void NoTile_WithoutDevDrives_OrWithNothingWorthARestart() {
		Engine js = PageEngine();
		Assert.Null(Tile(js, null));
		Assert.Null(Tile(js, DevDrives(worth: 0)));
	}

	[Fact]
	public void WhileWindowsAsks_TheTileSaysItsTurningOn_AndTurningOffShowsNone() {
		Engine js = PageEngine();
		Dictionary<string, string> asking = Tile(js, DevDrives(pending: "on"))!;
		Assert.Equal("54.4 GB", asking["value"]);
		Assert.Equal("Turning it on: Windows asks for your permission first.", asking["note"]);
		Assert.False(asking.ContainsKey("act"));
		Assert.Null(Tile(js, DevDrives(on: true, pending: "off", armed: true, armedBytes: Worth)));
	}

	[Fact]
	public void OnceItsOn_ATile_OnlyWhileTheNextRestartIsArmed_AndAQuietOne() {
		Engine js = PageEngine();
		Dictionary<string, string> armed = Tile(js, DevDrives(on: true, armed: true, armedBytes: 50 * GB))!;
		Assert.Equal("Up to 50.0 GB", armed["value"]);
		Assert.Equal("comes back at the next restart or shutdown.", armed["note"]);
		// The job measures what can come back: about that much.
		Assert.Equal("About 9.7 GB", Tile(js, DevDrives(on: true, armed: true, armedBytes: (long)(9.7 * GB), measured: true))!["value"]);
		Assert.False(armed.ContainsKey("tone"));
		Assert.False(armed.ContainsKey("act"));
		// Armed without its own figure: what could come back.
		Assert.Equal("Up to 54.4 GB", Tile(js, DevDrives(on: true, armed: true))!["value"]);
		// An older job, which a restart alone starts (until it's updated), says so; and the tile stays while it's updated.
		Assert.Equal("comes back at the next restart. Use Restart, not Shut down.", Tile(js, DevDrives(on: true, armed: true, atShutdown: false))!["note"]);
		Assert.Equal("Up to 54.4 GB", Tile(js, DevDrives(on: true, armed: true, atShutdown: false, pending: "update"))!["value"]);
		// Running now, waiting for enough, or getting ready: the card says so; the top says nothing.
		Assert.Null(Tile(js, DevDrives(on: true, armed: true, running: true)));
		Assert.Null(Tile(js, DevDrives(on: true)));
		Assert.Null(Tile(js, DevDrives(on: true, worth: 0)));
	}

	[Fact]
	public void SettingsAndTheDeveloperArea_SayWhereTheSwitchIs_OnlyWhileTheCardOffersSomething() {
		Engine js = PageEngine();
		Assert.Equal(new[] {
			"|Dev Drives: their files hold 54.4 GB they don't use, and some of it could come back at a restart or shutdown, once you turn it on. Its switch is on the Drives tab.",
			"link|Show me",
		}, Pointer(js, DevDrives()));
		Assert.Equal(1.0, js.Evaluate("devDrivesPointer(JSON.parse(d)).children[1].listeners").AsNumber());
		Assert.Null(Pointer(js, null));
		Assert.Null(Pointer(js, DevDrives(worth: 0)));
		Assert.Null(Pointer(js, DevDrives(pending: "on")));
		Assert.Null(Pointer(js, DevDrives(on: true, armed: true, armedBytes: Worth)));
	}

	[Fact]
	public void TheTile_IsBesideFreeSpace_AndOpensTheCard() {
		string home = ThePage.Function(Script, "renderHome");
		int free = home.IndexOf("tile('drives', 'Free space'", StringComparison.Ordinal);
		int dev = home.IndexOf("devDrivesTile(s.devDrives)", StringComparison.Ordinal);
		int copies = home.IndexOf("tiles.push(tile('copies'", StringComparison.Ordinal);
		Assert.True(free >= 0 && dev > free && copies > dev, "Free space, then Dev Drives, then the copies");
		Assert.Contains("tile(openDevDrives, 'Dev Drives', dd.value, dd.note, dd.tone)", home);
		// Asked for from another page, the card shows once the home page is drawn; the card itself stays where it was.
		Assert.True(home.IndexOf("renderDevDrives(s.devDrives);", StringComparison.Ordinal) < home.IndexOf("revealDevDrives();", StringComparison.Ordinal));
		Assert.Contains("<div class=\"glance devdrives hidden\" id=\"devdrives\"></div>", ThePage.Asset("index.html"));
		string reveal = ThePage.Function(Script, "revealDevDrives");
		Assert.Contains("pickTab('drives');", reveal);
		Assert.Contains("scrollIntoView", reveal);
		Assert.Contains("box.querySelector('.devdrives-card .btn')", reveal);
		string open = ThePage.Function(Script, "openDevDrives");
		Assert.Contains("devDrivesAsked = true;", open);
		Assert.Contains("go(null);", open);
	}

	[Fact]
	public void SettingsShowsThePointerFirst_AndTheDeveloperAreaUnderItsIntro() {
		string page = ThePage.Asset("index.html").ReplaceLineEndings("\n");
		int settings = page.IndexOf("<main id=\"settingsview\"", StringComparison.Ordinal);
		int slot = page.IndexOf("<div id=\"settings-devdrives\"></div>", StringComparison.Ordinal);
		Assert.True(settings > 0 && slot > settings && slot < page.IndexOf("<div class=\"cols\">", settings, StringComparison.Ordinal));
		Assert.Contains("$('settings-devdrives').replaceChildren(...(dd ? [dd] : []));", ThePage.Function(Script, "renderSettings"));
		string overview = ThePage.Function(Script, "devOverview");
		Assert.True(overview.IndexOf("devDrivesPointer(state.devDrives)", StringComparison.Ordinal) > overview.IndexOf("devHeader(", StringComparison.Ordinal));
		string css = ThePage.Asset("app.css");
		foreach (string rule in new[] { ".tile-offer {", ".tile-act {", ".devdrives-pointer {", ".devdrives-card.is-asked {" }) Assert.Contains(rule, css);
	}
}
