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

namespace HEI.Core.Utils {
	/// <summary>
	/// A file on the web read in parts, as it's read: each read fetches the block it falls in (Range requests), so a zip's one
	/// entry is read out of a large package with its directory and that entry alone (<see cref="ReadZipEntry"/>). Read-only and
	/// seekable; it refuses to fetch more than <see cref="MaxFetched"/> in all, so it never turns into the whole download.
	/// </summary>
	internal sealed class HttpRangeStream : Stream {
		const int BlockSize = 64 * 1024;
		/// <summary>The most it fetches in all.</summary>
		internal const long MaxFetched = 16 * 1024 * 1024;

		readonly HttpClient http;
		readonly Uri url;
		readonly CancellationToken ct;
		long position;
		long blockStart = -1;
		byte[] block = Array.Empty<byte>();

		/// <summary>The bytes fetched so far.</summary>
		internal long Fetched { get; private set; }

		HttpRangeStream(HttpClient http, Uri url, long length, CancellationToken ct) {
			this.http = http;
			this.url = url;
			Length = length;
			this.ct = ct;
		}

		/// <summary>The file at <paramref name="url"/>, its length asked of the server; it must answer Range requests.</summary>
		internal static HttpRangeStream Open(HttpClient http, Uri url, CancellationToken ct) {
			using var head = new HttpRequestMessage(HttpMethod.Head, url);
			using HttpResponseMessage response = http.Send(head, ct);
			response.EnsureSuccessStatusCode();
			if (response.Content.Headers.ContentLength is not long length || !response.Headers.AcceptRanges.Contains("bytes"))
				throw new IOException($"{url.Host} doesn't serve {url.AbsolutePath} in parts.");
			return new HttpRangeStream(http, url, length, ct);
		}

		/// <summary>
		/// The bytes of the zip entry <paramref name="entryName"/> in the zip at <paramref name="url"/> (a NuGet package), at most
		/// <paramref name="maxBytes"/>, read without downloading the rest; null when the zip has no such entry.
		/// </summary>
		internal static async Task<byte[]?> ReadZipEntry(HttpClient http, Uri url, string entryName, long maxBytes, CancellationToken ct) =>
			await Task.Run(() => {
				using HttpRangeStream stream = Open(http, url, ct);
				using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
				if (zip.GetEntry(entryName) is not ZipArchiveEntry entry) return null;
				if (entry.Length > maxBytes) throw new IOException($"{entryName} is {entry.Length:N0} bytes, more than the {maxBytes:N0} expected.");
				using Stream data = entry.Open();
				var bytes = new MemoryStream((int)entry.Length);
				data.CopyTo(bytes);
				return bytes.ToArray();
			}, ct);

		public override int Read(byte[] buffer, int offset, int count) {
			if (position >= Length || count == 0) return 0;
			if (blockStart < 0 || position < blockStart || position >= blockStart + block.Length)
				Fetch(position - position % BlockSize);
			int at = (int)(position - blockStart);
			int n = Math.Min(count, block.Length - at);
			Array.Copy(block, at, buffer, offset, n);
			position += n;
			return n;
		}

		void Fetch(long start) {
			long end = Math.Min(start + BlockSize, Length) - 1;
			if (Fetched + end - start + 1 > MaxFetched)
				throw new IOException($"Reading {url.AbsolutePath} in parts fetched more than {MaxFetched:N0} bytes.");
			using var request = new HttpRequestMessage(HttpMethod.Get, url);
			request.Headers.Range = new RangeHeaderValue(start, end);
			using HttpResponseMessage response = http.Send(request, ct);
			if (response.StatusCode != HttpStatusCode.PartialContent)
				throw new IOException($"{url.Host} answered a part of {url.AbsolutePath} with {(int)response.StatusCode}, not the part.");
			using Stream body = response.Content.ReadAsStream(ct);
			var bytes = new MemoryStream((int)(end - start + 1));
			body.CopyTo(bytes);
			if (bytes.Length != end - start + 1)
				throw new IOException($"{url.Host} sent {bytes.Length:N0} bytes of {url.AbsolutePath} for a part of {end - start + 1:N0}.");
			block = bytes.ToArray();
			blockStart = start;
			Fetched += block.Length;
		}

		public override long Seek(long offset, SeekOrigin origin) {
			long to = origin switch {
				SeekOrigin.Begin => offset,
				SeekOrigin.Current => position + offset,
				_ => Length + offset,
			};
			if (to < 0) throw new IOException("Seek before the start.");
			return position = to;
		}

		public override bool CanRead => true;
		public override bool CanSeek => true;
		public override bool CanWrite => false;
		public override long Length { get; }
		public override long Position { get => position; set => Seek(value, SeekOrigin.Begin); }
		public override void Flush() { }
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}
}
