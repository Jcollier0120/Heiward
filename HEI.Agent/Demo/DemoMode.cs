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

using HEI.Core.Utils;

namespace HEI.Agent {
	/// <summary>
	/// Heiward's demo: its page as a customer sees it, on a made-up PC (<see cref="DemoWorld"/>), for screenshots and videos.
	/// Only <c>HEIWARD_DEMO=1</c> turns it on; without it nothing here runs and <see cref="World"/> stays null, so every hook
	/// (ExplorerView.Drives, DevDrives.Now, ScanScope.Roots and the others that read this PC) does what it always did.
	/// <para>
	/// With it on, <c>hei</c> runs nothing but the demo's page (<see cref="DemoServer"/>): its data folder is a fresh temp
	/// folder, filled through Heiward's own types and their Save methods; no scan, journal, disk watch, Dev Drives job,
	/// self-update or release check starts; Manor, Reeve and the Steward aren't looked for; and every POST is refused. What
	/// the page shows still comes from Heiward's own view builders (ReviewServer.State and the rest), fed the made-up PC.
	/// </para>
	/// </summary>
	static class DemoMode {
		/// <summary>The switch: <c>HEIWARD_DEMO=1</c>, nothing else.</summary>
		public const string Switch = "HEIWARD_DEMO";

		/// <summary>
		/// A folder of real pictures for the thumbnails, in place of the drawn ones (<see cref="DemoWorld.Thumbnail"/>): JPEGs
		/// that tools/demo-media.ts makes from freely licensed photos and videos (its --media). Without it, or with a folder
		/// that isn't there, every thumbnail is drawn.
		/// </summary>
		public const string PicturesSwitch = "HEIWARD_DEMO_PICTURES";

		/// <summary>Every POST's answer, as Manor's demo refuses them.</summary>
		public const string Refusal = "This is a demo: nothing changes.";

		/// <summary>The switch is on (exactly "1").</summary>
		public static bool Asked => Environment.GetEnvironmentVariable(Switch) == "1";

		/// <summary>The made-up PC while the demo runs; null otherwise (always, without the switch).</summary>
		public static DemoWorld? World { get; private set; }

		/// <summary>
		/// <c>hei</c> with the switch on: <c>hei</c>, <c>hei serve</c> or <c>hei open</c> runs the demo's page (<c>--port N</c>,
		/// <c>--no-browser</c>); any other command is refused, so an install, a scan or a cleanup never runs as a demo.
		/// </summary>
		public static async Task<int> RunAsync(string[] args) {
			int port = 0;
			bool openBrowser = true;
			for (int i = 0; i < args.Length; i++) {
				string a = args[i];
				if (a == "--port" && i + 1 < args.Length && int.TryParse(args[++i], out int p) && p is > 0 and < 65536) port = p;
				else if (a == "--no-browser") openBrowser = false;
				else if (a is not ("serve" or "open")) {
					Console.Error.WriteLine($"{Switch}=1: this is Heiward's demo, which only shows its page (hei serve [--port N] [--no-browser]). Nothing else runs in it.");
					return 2;
				}
			}

			// A data folder of its own, gone when the demo ends; Manor, Reeve, the Steward and the NPU agent looked for where
			// none is; the AI components' state (failure markers, card checks) kept there too; and never a development build's
			// schedule (a checkout would show no scheduled scans).
			string home = Path.Combine(Path.GetTempPath(), "heiward-demo-" + Guid.NewGuid().ToString("N")[..12]);
			Directory.CreateDirectory(home);
			Environment.SetEnvironmentVariable("HEIWARD_HOME", home);
			foreach (string v in new[] { "MANOR_HOME", "REEVE_HOME", "STEWARD_HOME", "NPU_AGENT_HOME" })
				Environment.SetEnvironmentVariable(v, Path.Combine(home, "none", v.ToLowerInvariant()));
			CoreUtils.UseStateFolder(Path.Combine(home, "components"));
			DevBuild.Override = false;

			using var stop = new CancellationTokenSource();
			Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
			try {
				string? pictures = Environment.GetEnvironmentVariable(PicturesSwitch);
				World = DemoWorld.Create(DateTime.UtcNow, Directory.Exists(pictures) ? Path.GetFullPath(pictures) : null);
				if (port == 0) port = DemoServer.FreePort();
				AgentConfig cfg = World.Seed(port);
				return await DemoServer.RunAsync(World, cfg, port, openBrowser, stop.Token);
			}
			finally {
				World = null;
				try { Directory.Delete(home, recursive: true); }
				catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
			}
		}
	}
}
