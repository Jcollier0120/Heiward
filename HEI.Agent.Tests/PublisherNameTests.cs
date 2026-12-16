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

using System.Xml.Linq;

namespace HEI.Agent.Tests;

/// <summary>
/// Who Heiward names as its maker. The Store package's PublisherDisplayName must be the Partner Center account's
/// publisher display name, or the Store refuses the submission; the GitHub copy's Apps &amp; Features entry names the
/// same maker (<see cref="Installer.Publisher"/>). The reserved package identity keeps its own name whatever the
/// display name becomes.
/// </summary>
public sealed class PublisherNameTests {
	static readonly XNamespace Foundation = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";

	static XDocument Manifest() {
		for (string? d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
			if (File.Exists(Path.Combine(d, "Heiward.sln"))) return XDocument.Load(Path.Combine(d, "HEI.Agent", "Store", "AppxManifest.xml"));
		throw new InvalidOperationException("No Heiward.sln above " + AppContext.BaseDirectory);
	}

	[Fact]
	public void TheStorePackage_AndAppsAndFeatures_NameTheSameMaker() {
		string? shown = Manifest().Root!.Element(Foundation + "Properties")?.Element(Foundation + "PublisherDisplayName")?.Value;
		Assert.Equal("Jeremy Collier", Installer.Publisher);
		Assert.Equal(Installer.Publisher, shown);
	}

	[Fact]
	public void TheStorePackage_KeepsItsReservedIdentity() {
		// Partner Center reserved TheNexus.Heiward, package family TheNexus.Heiward_mcanr0hfqkj1g: a display name
		// renamed since leaves them as they are.
		XElement identity = Manifest().Root!.Element(Foundation + "Identity")!;
		Assert.Equal("TheNexus.Heiward", identity.Attribute("Name")?.Value);
		Assert.Equal("mcanr0hfqkj1g", StorePackage.PublisherId(identity.Attribute("Publisher")!.Value));
	}
}
