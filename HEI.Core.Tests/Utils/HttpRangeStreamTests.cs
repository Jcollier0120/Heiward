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
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using HEI.Core.AI;
using HEI.Core.Utils;

namespace HEI.Core.Tests.Utils;

/// <summary>
/// One entry read out of a large zip on the web without downloading the rest (HttpRangeStream): how setup shows the NPU
/// pack's license before it downloads the pack.
/// </summary>
public sealed class HttpRangeStreamTests {
	static readonly Uri Url = new("https://packages.example/pack.nupkg");

	/// <summary>A web server with one file, which answers HEAD and Range requests, and counts the bytes it sends.</summary>
	sealed class RangeServer(byte[] file, bool ranges = true) : HttpMessageHandler {
		public long Sent;
		public int Requests;

		protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) {
			Requests++;
			if (request.Method == HttpMethod.Head) {
				var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Array.Empty<byte>()) };
				head.Content.Headers.ContentLength = file.Length;
				if (ranges) head.Headers.AcceptRanges.Add("bytes");
				return head;
			}
			if (!ranges || request.Headers.Range?.Ranges.SingleOrDefault() is not { From: long from, To: long to })
				return Body(HttpStatusCode.OK, file);
			to = Math.Min(to, file.Length - 1);
			return Body(HttpStatusCode.PartialContent, file[(int)from..(int)(to + 1)]);
		}

		HttpResponseMessage Body(HttpStatusCode status, byte[] bytes) {
			Sent += bytes.Length;
			return new HttpResponseMessage(status) { Content = new ByteArrayContent(bytes) };
		}

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
			Task.FromResult(Send(request, cancellationToken));
	}

	/// <summary>A package of a few MB that doesn't compress, with a small license among its files.</summary>
	static byte[] Package(byte[] license) {
		var rng = new Random(1);
		using var bytes = new MemoryStream();
		using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true)) {
			foreach (string name in new[] { "runtimes/win-arm64/native/QnnHtp.dll", "runtimes/win-x64/native/QnnHtp.dll", "README.md" }) {
				var data = new byte[1_500_000];
				rng.NextBytes(data);
				using Stream s = zip.CreateEntry(name).Open();
				s.Write(data);
			}
			using (Stream s = zip.CreateEntry("Qualcomm_LICENSE.pdf").Open()) s.Write(license);
			using (Stream s = zip.CreateEntry("LICENSE").Open()) s.Write("MIT"u8);
		}
		return bytes.ToArray();
	}

	static readonly byte[] License = "%PDF-1.7 Qualcomm AI Stack License, page after page "u8.ToArray().Concat(Enumerable.Repeat((byte)'.', 150_000)).ToArray();

	[Fact]
	public async Task OneEntry_IsReadWithoutTheRest() {
		byte[] package = Package(License);
		var server = new RangeServer(package);
		using var http = new HttpClient(server);
		byte[]? read = await HttpRangeStream.ReadZipEntry(http, Url, "Qualcomm_LICENSE.pdf", 4_000_000, CancellationToken.None);
		Assert.Equal(License, read);
		Assert.True(server.Sent < package.Length / 10, $"{server.Sent:N0} of {package.Length:N0} bytes fetched");
	}

	[Fact]
	public async Task AnEntryTheZipLacks_IsNull() {
		using var http = new HttpClient(new RangeServer(Package(License)));
		Assert.Null(await HttpRangeStream.ReadZipEntry(http, Url, "Qualcomm_LICENSE.txt", 4_000_000, CancellationToken.None));
	}

	[Fact]
	public async Task AnEntryLargerThanExpected_IsRefused() {
		using var http = new HttpClient(new RangeServer(Package(License)));
		await Assert.ThrowsAsync<IOException>(() => HttpRangeStream.ReadZipEntry(http, Url, "Qualcomm_LICENSE.pdf", 1000, CancellationToken.None));
	}

	[Fact]
	public async Task AServerThatSendsOnlyTheWholeFile_IsRefused_BeforeItsSent() {
		var server = new RangeServer(Package(License), ranges: false);
		using var http = new HttpClient(server);
		await Assert.ThrowsAsync<IOException>(() => HttpRangeStream.ReadZipEntry(http, Url, "Qualcomm_LICENSE.pdf", 4_000_000, CancellationToken.None));
		Assert.Equal(0, server.Sent);
	}

	[Fact]
	public void ItReadsAndSeeksAsAFile() {
		byte[] file = Enumerable.Range(0, 200_000).Select(i => (byte)(i * 7)).ToArray();
		using var http = new HttpClient(new RangeServer(file));
		using HttpRangeStream stream = HttpRangeStream.Open(http, Url, CancellationToken.None);
		Assert.Equal(file.Length, stream.Length);
		var buffer = new byte[100];
		stream.Seek(-150, SeekOrigin.End);
		Assert.Equal(100, stream.Read(buffer, 0, 100));
		Assert.Equal(file[^150..^50], buffer);
		Assert.Equal(50, stream.Read(buffer, 0, 100)); // what's left
		Assert.Equal(0, stream.Read(buffer, 0, 100));
		stream.Position = 65_530; // across a block's end: what's in this one, then the next
		Assert.Equal(6, stream.Read(buffer, 0, 100));
		Assert.Equal(100, stream.Read(buffer, 0, 100));
		Assert.Equal(file[65_536..65_636], buffer);
	}

	[Fact]
	public void OnlyQualcommsPack_ComesUnderTermsOfItsOwn() {
		Assert.Equal("Qualcomm AI Stack License", new QnnPack().LicenseName);
		Assert.Null(new OpenVinoPack(acceptCpu: false).LicenseName);
		Assert.Null(WindowsMlPack.VitisAi().LicenseName);
	}
}
