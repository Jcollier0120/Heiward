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
using HEI.Core;
using HEI.Core.ViewModels;

namespace HEI.Agent.Tests;

/// <summary>
/// What gets kept and what gets pre-checked for the Recycle Bin. Fingerprint values are the ones
/// measured on the test set (resized 99.9+, recompressed 99.8+, crops/flips/colour edits 96.2–98.0,
/// different shots 94.3), so these tests pin the calibration, not just the code paths.
/// </summary>
public sealed class ReportBuilderTests : IDisposable {
	readonly string dir = Path.Combine(Path.GetTempPath(), "heiward-tests-" + Guid.NewGuid().ToString("N"));
	readonly Guid group = Guid.NewGuid();
	readonly FakeFingerprints fingerprints = new();

	/// <summary>Each file's similarity to whichever file ends up kept (the builder asks "file vs keeper").</summary>
	sealed class FakeFingerprints : IFingerprints {
		public readonly Dictionary<string, (float Gray, float? Ai)> ToKeeper = new(StringComparer.OrdinalIgnoreCase);
		/// <summary>A video's soundtrack against the kept one's (unset: no sound to compare).</summary>
		public readonly Dictionary<string, float> AudioToKeeper = new(StringComparer.OrdinalIgnoreCase);
		public float? GrayPercent(string a, string b) => ToKeeper.TryGetValue(a, out var v) ? v.Gray : null;
		public float? AiPercent(string a, string b) => ToKeeper.TryGetValue(a, out var v) ? v.Ai : null;
		public float? AudioPercent(string a, string b) =>
			AudioToKeeper.TryGetValue(a, out float x) ? x : AudioToKeeper.TryGetValue(b, out float y) ? y : null;
		/// <summary>A photo's largest single-cell difference to the kept one (unset: 0, no cell moved).</summary>
		public readonly Dictionary<string, int> CellToKeeper = new(StringComparer.OrdinalIgnoreCase);
		/// <summary>A photo's close look against the kept one (unset: the same up close).</summary>
		public readonly Dictionary<string, bool?> UpCloseToKeeper = new(StringComparer.OrdinalIgnoreCase);
		public int CloseLooks;
		public int? MaxCellDifference(string a, string b) =>
			CellToKeeper.TryGetValue(a, out int c) ? c : CellToKeeper.TryGetValue(b, out int d) ? d : ToKeeper.ContainsKey(a) || ToKeeper.ContainsKey(b) ? 0 : null;
		public bool? SameUpClose(string a, string b) {
			CloseLooks++;
			return UpCloseToKeeper.TryGetValue(a, out bool? x) ? x : UpCloseToKeeper.TryGetValue(b, out bool? y) ? y : true;
		}
		/// <summary>A photo's colours against the kept one's (unset: the same colours).</summary>
		public readonly Dictionary<string, bool?> ColorsToKeeper = new(StringComparer.OrdinalIgnoreCase);
		public int ColorLooks;
		public bool? SameColors(string a, string b) {
			ColorLooks++;
			return ColorsToKeeper.TryGetValue(a, out bool? x) ? x : ColorsToKeeper.TryGetValue(b, out bool? y) ? y : true;
		}
		/// <summary>A photo with something for the close look to go on, against the kept one (unset: it has).</summary>
		public readonly Dictionary<string, bool?> TextureToKeeper = new(StringComparer.OrdinalIgnoreCase);
		public int TextureLooks;
		public bool? HasTexture(string a, string b) {
			TextureLooks++;
			return TextureToKeeper.TryGetValue(a, out bool? x) ? x : TextureToKeeper.TryGetValue(b, out bool? y) ? y : true;
		}
		/// <summary>A photo's sharpness against the kept one's (unset: as sharp).</summary>
		public readonly Dictionary<string, bool?> DetailToKeeper = new(StringComparer.OrdinalIgnoreCase);
		public int DetailLooks;
		public bool? SameDetail(string a, string b) {
			DetailLooks++;
			return DetailToKeeper.TryGetValue(a, out bool? x) ? x : DetailToKeeper.TryGetValue(b, out bool? y) ? y : true;
		}
		/// <summary>A photo lined up against the kept one (unset: can't be told).</summary>
		public readonly Dictionary<string, bool?> LinesUpWithKeeper = new(StringComparer.OrdinalIgnoreCase);
		public int Alignments;
		public bool? LinesUp(string keep, string other) {
			Interlocked.Increment(ref Alignments); // a set's look-alikes are lined up several at once
			return LinesUpWithKeeper.TryGetValue(other, out bool? x) ? x : LinesUpWithKeeper.TryGetValue(keep, out bool? y) ? y : null;
		}
		/// <summary>A photo's words as the text reader reads them, a word a space apart (unset: no text reader, judged by look alone).</summary>
		public readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase);
		public int Reads;
		public (int W, int H)? PictureSize(string path) => Words.ContainsKey(path) ? (1080, 2340) : null;
		public string? ReadWords(string path, (int W, int H) size) {
			Reads++;
			return Words.TryGetValue(path, out string? w) ? w : null;
		}
	}

	public ReportBuilderTests() => Directory.CreateDirectory(dir);
	public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

	/// <param name="gray">Grayscale similarity to the kept file; <paramref name="ai"/>: the AI's cosine to it.</param>
	DuplicateItem Photo(string relPath, int w, int h, byte[] content, float gray = 100f, float? ai = null, DateTime? modified = null) {
		string path = Path.Combine(dir, relPath);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllBytes(path, content);
		DateTime when = modified ?? new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(path, when);
		fingerprints.ToKeeper[path] = (gray, ai);
		return new DuplicateItem {
			Path = path, Folder = Path.GetDirectoryName(path)!, SizeLong = content.Length, IsImage = true,
			FrameSize = $"{w}x{h}", FrameSizeInt = w + h, Similarity = gray, GroupId = group,
			Flags = ai != null ? DuplicateFlags.AiMatched : DuplicateFlags.None, DateModified = when.ToLocalTime(),
		};
	}

	/// <param name="audio">Its soundtrack against the kept one's (null: not compared); <paramref name="languages"/>: its audio tracks' tags.</param>
	DuplicateItem Video(string relPath, byte[] content, float gray = 100f, float? audio = null, string languages = "", bool sound = true) {
		string path = Path.Combine(dir, relPath);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllBytes(path, content);
		var when = new DateTime(2004, 1, 1, 12, 0, 0, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(path, when);
		fingerprints.ToKeeper[path] = (gray, null);
		if (audio != null) fingerprints.AudioToKeeper[path] = audio.Value;
		return new DuplicateItem {
			Path = path, Folder = Path.GetDirectoryName(path)!, SizeLong = content.Length, IsImage = false,
			FrameSize = "640x480", FrameSizeInt = 1120, Duration = TimeSpan.FromSeconds(95), BitRateKbs = 1500, Fps = 25,
			Similarity = gray, GroupId = group, DateModified = when.ToLocalTime(),
			AudioFormat = sound ? "wmav2" : null, AudioLanguages = languages,
		};
	}

	static byte[] Bytes(int n, byte seed) => Enumerable.Range(0, n).Select(i => (byte)(i * 31 + seed)).ToArray();

	ReportGroup Single(params DuplicateItem[] items) => Assert.Single(ReportBuilder.Build(items, fingerprints));
	static ReportItem Named(ReportGroup g, string name) => g.Items.Single(i => i.Name == name);

	[Fact]
	public void IdenticalCopyInDownloads_KeepsTheOneOutsideDownloads() {
		byte[] content = Bytes(5000, 1);
		var g = Single(Photo(@"Downloads\IMG_1 - Copy.jpg", 4032, 3024, content), Photo(@"Pictures\IMG_1.jpg", 4032, 3024, content));
		Assert.Equal("identical", g.Kind);
		Assert.EndsWith(@"Pictures\IMG_1.jpg", g.KeepPath);
		Assert.Equal("identical", Named(g, "IMG_1 - Copy.jpg").Relation);
		Assert.True(Named(g, "IMG_1 - Copy.jpg").Suggested);
		Assert.Equal(5000, g.ReclaimBytes);
	}

	[Fact]
	public void ResizedAndRecompressedCopies_ArePreTicked() {
		var g = Single(
			Photo("p.jpg", 4032, 3024, Bytes(9000, 1)),
			Photo("p.resized.jpg", 1280, 960, Bytes(2000, 2), gray: 99.95f),
			Photo("p.recompressed.jpg", 4032, 3024, Bytes(3000, 3), gray: 99.8f));
		Assert.Equal("copies", g.Kind);
		Assert.EndsWith("p.jpg", g.KeepPath);
		Assert.Equal("smaller", Named(g, "p.resized.jpg").Relation);
		Assert.Equal("compressed", Named(g, "p.recompressed.jpg").Relation);
		Assert.All(g.Items.Where(i => !i.Keep), i => Assert.True(i.Suggested));
	}

	[Fact]
	public void BiggerColourEdit_DoesNotReplaceTheOlderOriginal() {
		// Regression: "same resolution, largest file" kept a colour-boosted edit over the original.
		var original = Photo("p.jpg", 4032, 3024, Bytes(8000, 1), modified: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		var edited = Photo("p.edited.jpg", 4032, 3024, Bytes(9500, 2), gray: 97.1f, modified: new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc));
		var g = Single(original, edited);
		Assert.EndsWith("p.jpg", g.KeepPath);
		Assert.Equal("variant", Named(g, "p.edited.jpg").Relation);
		Assert.False(Named(g, "p.edited.jpg").Suggested);
	}

	[Theory]
	[InlineData(97.66f, -1f, "variant")]   // crop: grayscale below the plain-copy line, no AI verdict
	[InlineData(96.16f, 94.0f, "variant")] // flip
	[InlineData(97.99f, 98.3f, "edited")]  // colour edit: the AI sees the same picture
	[InlineData(95.0f, 95.0f, "variant")]  // crop or look-alike
	public void ChangedPictures_AreLabelledButNeverTicked(float gray, float ai, string relation) {
		var g = Single(Photo("p.jpg", 4032, 3024, Bytes(8000, 1)), Photo("p.changed.jpg", 4032, 3024, Bytes(7000, 2), gray, ai < 0 ? null : ai));
		ReportItem changed = Named(g, "p.changed.jpg");
		Assert.Equal(relation, changed.Relation);
		Assert.False(changed.Suggested);
	}

	[Fact]
	public void LookAlikeShots_AreYourPickWithNothingTicked() {
		// Not numbered in a row: IMG_2 and IMG_3 next to each other would be a burst, and no set at all.
		var g = Single(Photo("Lake.heic", 4032, 3024, Bytes(8000, 1), gray: 94.3f, ai: 94.3f), Photo("Lake at dusk.heic", 4032, 3024, Bytes(8100, 2), gray: 94.3f, ai: 94.3f));
		Assert.Equal("similar", g.Kind);
		Assert.StartsWith("your pick", g.KeepReason);
		Assert.Equal(0, g.ReclaimBytes);
		Assert.DoesNotContain(g.Items, i => i.Suggested);
	}

	[Theory]
	[InlineData(40, null, "variant")]   // a signature or a changed chat line: one cell far off, the average 99.8%
	[InlineData(40, 99.2f, "edited")]   // the AI sees the same picture, changed
	[InlineData(9, 99.2f, "edited")]    // just past the cell limit
	public void ASmallLocalEdit_IsNotAPlainCopy(int cell, float? ai, string relation) {
		var signed = Photo("p.signed.jpg", 4032, 3024, Bytes(7000, 2), gray: 99.8f, ai: ai);
		fingerprints.CellToKeeper[signed.Path] = cell;
		var g = Single(Photo("p.jpg", 4032, 3024, Bytes(8000, 1)), signed);
		ReportItem edit = Named(g, "p.signed.jpg");
		Assert.Equal(relation, edit.Relation);
		Assert.False(edit.Suggested);
		Assert.Empty(AutoCleaner.Targets(g).Targets);
	}

	[Fact]
	public void ABlurredFace_SeenUpClose_IsNotAPlainCopy() {
		// A blur keeps every cell's average: only the closer look sees it.
		var original = Photo("p.jpg", 4032, 3024, Bytes(8000, 1));
		var blurred = Photo("p.blurred.jpg", 4032, 3024, Bytes(7000, 2), gray: 99.98f, ai: 99.4f);
		fingerprints.CellToKeeper[blurred.Path] = 3;
		fingerprints.UpCloseToKeeper[blurred.Path] = false;
		ReportItem edit = Named(Single(original, blurred), "p.blurred.jpg");
		Assert.Equal("edited", edit.Relation);
		Assert.False(edit.Suggested);
	}

	[Theory]
	[InlineData(false)] // a black-and-white or warmer copy: the same in gray, other colours
	[InlineData(null)]  // colours that can't be compared
	public void ACopyInOtherColours_StaysInTheSetAsAnEdit_NotPreChecked(bool? sameColors) {
		var original = Photo("p.jpg", 4032, 3024, Bytes(8000, 1));
		var bw = Photo("p bw.jpg", 4032, 3024, Bytes(7000, 2), gray: 99.9f, ai: 98.6f);
		fingerprints.ColorsToKeeper[bw.Path] = sameColors;
		ReportGroup g = Single(original, bw);
		ReportItem item = Named(g, "p bw.jpg");
		Assert.Equal("edited", item.Relation);
		Assert.False(item.Suggested);
		Assert.Equal(98.6f, item.Similarity); // as an edit: the AI's match
		Assert.Equal("similar", g.Kind);
		Assert.Equal(0, g.ReclaimBytes);
		Assert.Empty(AutoCleaner.Targets(g).Targets);
	}

	[Fact]
	public void ACopyInOtherColours_LeavesTheOtherCopiesPreChecked() {
		var original = Photo("p.jpg", 4032, 3024, Bytes(8000, 1));
		var resaved = Photo("p resaved.jpg", 4032, 3024, Bytes(5000, 2), gray: 99.9f);
		var small = Photo("p small.jpg", 1280, 960, Bytes(2000, 3), gray: 99.95f);
		var warm = Photo("p warm.jpg", 4032, 3024, Bytes(7000, 4), gray: 99.8f, ai: 98.9f);
		fingerprints.ColorsToKeeper[warm.Path] = false;
		ReportGroup g = Single(original, resaved, small, warm);
		Assert.Equal(4, g.Items.Count); // the set is the same; only what's checked changed
		Assert.EndsWith("p.jpg", g.KeepPath);
		Assert.Equal("copies", g.Kind);
		Assert.True(Named(g, "p resaved.jpg").Suggested);
		Assert.True(Named(g, "p small.jpg").Suggested);
		Assert.Equal("edited", Named(g, "p warm.jpg").Relation);
		Assert.False(Named(g, "p warm.jpg").Suggested);
		Assert.Equal(7000, g.ReclaimBytes);
	}

	[Fact]
	public void ColoursAreComparedForPlainCopiesAlone() {
		// An identical file is the same bytes; a crop or an edit isn't a plain copy anyway.
		byte[] same = Bytes(8000, 1);
		Single(Photo("p.jpg", 4032, 3024, same), Photo(@"backup\p.jpg", 4032, 3024, same));
		ReportBuilder.Build(new[] {
			Photo("q.jpg", 4032, 3024, Bytes(8000, 3)), Photo("q crop.jpg", 4032, 3024, Bytes(7000, 4), gray: 97.4f) }, fingerprints);
		byte[] video = Bytes(9000, 5);
		Single(Video("v.mp4", video), Video(@"backup\v.mp4", video));
		Assert.Equal(0, fingerprints.ColorLooks);

		Single(Photo("r.jpg", 4032, 3024, Bytes(8000, 7)), Photo("r small.jpg", 1280, 960, Bytes(2000, 8), gray: 99.9f));
		Assert.Equal(1, fingerprints.ColorLooks);
		Single(Video("w.mp4", Bytes(9000, 9)), Video("w small.mp4", Bytes(4000, 10), gray: 99.9f));
		Assert.Equal(2, fingerprints.ColorLooks);
	}

	[Theory]
	[InlineData(false)] // a black-and-white or colour-graded copy: the same in gray, other colours
	[InlineData(null)]  // colours that can't be compared
	public void AVideoInOtherColours_StaysInTheSetAsAnEdit_NotPreChecked(bool? sameColors) {
		// The same quality all round: the smallest file is kept.
		var original = Video(@"Videos\party.mp4", Bytes(3000, 1));
		var copy = Video(@"Videos\party copy.mp4", Bytes(5000, 2), gray: 99.9f);
		var graded = Video(@"Videos\party graded.mp4", Bytes(7000, 3), gray: 99.8f);
		fingerprints.ColorsToKeeper[graded.Path] = sameColors;
		ReportGroup g = Single(original, copy, graded);
		Assert.Equal(3, g.Items.Count); // the set is the same; only what's checked changed
		Assert.EndsWith("party.mp4", g.KeepPath);
		Assert.Equal("edited", Named(g, "party graded.mp4").Relation);
		Assert.False(Named(g, "party graded.mp4").Suggested);
		Assert.True(Named(g, "party copy.mp4").Suggested);
		Assert.Equal(5000, g.ReclaimBytes);
	}

	[Theory]
	[InlineData(false)] // two plain walls, fog, a blank page: nothing up close to tell them apart
	[InlineData(null)]  // their texture can't be told
	public void TwoPicturesTooEvenToTellApart_StayInTheSet_NotPreChecked(bool? texture) {
		var wall = Photo("wall.jpg", 4032, 3024, Bytes(8000, 1));
		var other = Photo("wall 2.jpg", 4032, 3024, Bytes(7000, 2), gray: 99.9f);
		fingerprints.TextureToKeeper[other.Path] = texture;
		ReportGroup g = Single(wall, other);
		ReportItem item = Named(g, "wall 2.jpg");
		Assert.Equal("variant", item.Relation);
		Assert.False(item.Suggested);
		Assert.Equal("similar", g.Kind);
		Assert.Equal(0, g.ReclaimBytes);
		Assert.Empty(AutoCleaner.Targets(g).Targets);
	}

	[Fact]
	public void TextureIsAskedOfPlainCopiesOfPhotosAlone() {
		// The same bytes are one picture however even; an edit isn't pre-checked anyway; a video's frames aren't looked at up close.
		byte[] same = Bytes(8000, 1);
		fingerprints.TextureToKeeper[Path.Combine(dir, @"backup\p.jpg")] = false;
		ReportGroup identical = Single(Photo("p.jpg", 4032, 3024, same), Photo(@"backup\p.jpg", 4032, 3024, same));
		Assert.Contains(identical.Items, i => i.Relation == "identical" && i.Suggested);
		var bw = Photo("q bw.jpg", 4032, 3024, Bytes(7000, 4), gray: 99.9f);
		fingerprints.ColorsToKeeper[bw.Path] = false;
		Single(Photo("q.jpg", 4032, 3024, Bytes(8000, 3)), bw);
		Single(Video("v.mp4", Bytes(9000, 5)), Video("v small.mp4", Bytes(4000, 6), gray: 99.9f));
		Assert.Equal(0, fingerprints.TextureLooks);

		Single(Photo("r.jpg", 4032, 3024, Bytes(8000, 7)), Photo("r small.jpg", 1280, 960, Bytes(2000, 8), gray: 99.9f));
		Assert.Equal(1, fingerprints.TextureLooks);
	}

	[Theory]
	[InlineData(false)] // blurred all over: every block keeps its average, the detail goes
	[InlineData(null)]  // sharpness that can't be compared
	public void ASofterCopy_StaysInTheSetAsAnEdit_NotPreChecked(bool? sameDetail) {
		var original = Photo("p.jpg", 4032, 3024, Bytes(8000, 1));
		var resaved = Photo("p resaved.jpg", 4032, 3024, Bytes(5000, 2), gray: 99.9f);
		var soft = Photo("p soft.jpg", 4032, 3024, Bytes(6000, 3), gray: 99.97f, ai: 99.1f);
		fingerprints.DetailToKeeper[soft.Path] = sameDetail;
		ReportGroup g = Single(original, resaved, soft);
		Assert.Equal(3, g.Items.Count); // the set is the same; only what's checked changed
		Assert.EndsWith("p.jpg", g.KeepPath);
		Assert.Equal("edited", Named(g, "p soft.jpg").Relation);
		Assert.False(Named(g, "p soft.jpg").Suggested);
		Assert.Equal(99.1f, Named(g, "p soft.jpg").Similarity); // as an edit: the AI's match
		Assert.True(Named(g, "p resaved.jpg").Suggested);
		Assert.Equal(5000, g.ReclaimBytes);
	}

	[Fact]
	public void SharpnessIsComparedForPlainCopiesOfPhotosAlone() {
		byte[] same = Bytes(8000, 1);
		Single(Photo("p.jpg", 4032, 3024, same), Photo(@"backup\p.jpg", 4032, 3024, same));
		ReportBuilder.Build(new[] {
			Photo("q.jpg", 4032, 3024, Bytes(8000, 3)), Photo("q crop.jpg", 4032, 3024, Bytes(7000, 4), gray: 97.4f) }, fingerprints);
		ReportBuilder.Build(new[] { Video("v.mp4", Bytes(9000, 5)), Video("v small.mp4", Bytes(4000, 6), gray: 99.9f) }, fingerprints);
		Assert.Equal(0, fingerprints.DetailLooks);

		Single(Photo("r.jpg", 4032, 3024, Bytes(8000, 7)), Photo("r small.jpg", 1280, 960, Bytes(2000, 8), gray: 99.9f));
		Assert.Equal(1, fingerprints.DetailLooks);
	}

	[Fact]
	public void AnotherShotOfTheScene_ThatDoesntLineUp_LeavesTheSet() {
		// Two shots of one bridge from two places score 95% by the AI, like a crop of one of them: only lining them up tells.
		var original = Photo("bridge.jpg", 4032, 3024, Bytes(8000, 1));
		var crop = Photo("bridge, cropped.jpg", 3500, 2625, Bytes(6000, 2), gray: 87f, ai: 95.9f);
		var other = Photo("bridge from the bank.jpg", 3500, 2625, Bytes(7000, 3), gray: 86f, ai: 95.4f);
		fingerprints.LinesUpWithKeeper[crop.Path] = true;
		fingerprints.LinesUpWithKeeper[other.Path] = false;
		ReportGroup g = Single(original, crop, other);
		Assert.Equal(new[] { "bridge, cropped.jpg", "bridge.jpg" }, g.Items.Select(i => i.Name).Order(StringComparer.Ordinal));
		Assert.Equal("variant", Named(g, "bridge, cropped.jpg").Relation);
	}

	[Fact]
	public void ASetsLookAlikes_AreEachLinedUpOnce() {
		// Lined up ahead, several at once: each once, and the one that doesn't line up still leaves.
		var original = Photo("lake.jpg", 4032, 3024, Bytes(8000, 1));
		var crops = new[] { "cropped", "square", "wide", "tight", "left" }
			.Select((name, k) => Photo($"lake, {name}.jpg", 3500, 2625, Bytes(6000 + k, (byte)(10 + k)), gray: 87f, ai: 96f - k * 0.1f)).ToList();
		var other = Photo("lake from the shore.jpg", 3500, 2625, Bytes(7000, 3), gray: 86f, ai: 95.4f);
		foreach (var crop in crops) fingerprints.LinesUpWithKeeper[crop.Path] = true;
		fingerprints.LinesUpWithKeeper[other.Path] = false;
		ReportGroup g = Single(crops.Prepend(other).Prepend(original).ToArray());
		Assert.Equal(6, g.Items.Count);
		Assert.DoesNotContain(g.Items, i => i.Name == "lake from the shore.jpg");
		Assert.Equal(6, fingerprints.Alignments);
	}

	[Fact]
	public void APhotoThatCantBeLinedUp_StaysAsBefore() {
		var original = Photo("p.jpg", 4032, 3024, Bytes(8000, 1));
		var crop = Photo("p.crop.jpg", 3500, 2625, Bytes(6000, 2), gray: 87f, ai: 95.9f); // LinesUp unset: null, can't be told
		Assert.Equal(2, Single(original, crop).Items.Count);
		Assert.Equal(1, fingerprints.Alignments);
	}

	[Fact]
	public void PlainCopiesAndClearEdits_AreNotLinedUp() {
		// The aligned look is for the close band alone: a resized copy or an edit the AI is sure of isn't decoded again.
		var original = Photo("p.jpg", 4032, 3024, Bytes(8000, 1));
		var resized = Photo("p.small.jpg", 2016, 1512, Bytes(2000, 2), gray: 99.95f);
		var warm = Photo("p.warm.jpg", 4032, 3024, Bytes(7000, 3), gray: 98f, ai: 98.5f);
		fingerprints.LinesUpWithKeeper[resized.Path] = false;
		fingerprints.LinesUpWithKeeper[warm.Path] = false;
		Assert.Equal(3, Single(original, resized, warm).Items.Count);
		Assert.Equal(0, fingerprints.Alignments);
	}

	[Fact]
	public void APhotoThatCantBeLookedAtUpClose_IsNotAPlainCopy() {
		var copy = Photo("p.resaved.jpg", 4032, 3024, Bytes(7000, 2), gray: 99.9f);
		fingerprints.UpCloseToKeeper[copy.Path] = null; // can't be decoded
		ReportItem item = Named(Single(Photo("p.jpg", 4032, 3024, Bytes(8000, 1)), copy), "p.resaved.jpg");
		Assert.Equal("variant", item.Relation);
		Assert.False(item.Suggested);
	}

	[Fact]
	public void TwoChatScreenshots_OneMessageApart_AreTheUsersCall() {
		// Pixel for pixel they match (the new message is a few cells of the 32×32 frame); their words don't.
		var before = Photo("chat with Sam.png", 1080, 2340, Bytes(9000, 1));
		var after = Photo("chat with Sam, later.png", 1080, 2340, Bytes(8000, 2), gray: 99.9f);
		fingerprints.Words[before.Path] = "Sam Taylor Are we still on for Saturday? 9:14 Yes see you at the station 9:20";
		fingerprints.Words[after.Path] = "Sam Taylor Are we still on for Saturday? 9:14 Can we make it Sunday instead 9:21";
		ReportGroup g = Single(before, after);
		ReportItem item = Named(g, "chat with Sam, later.png");
		Assert.Equal("wording", item.Relation);
		Assert.False(item.Suggested);
		Assert.Equal("similar", g.Kind);
		Assert.Contains("words differ", g.KeepReason);
	}

	[Fact]
	public void ACopyOfAScreenshot_ReadALittleDifferently_IsStillAPlainCopy() {
		// A smaller copy's words read from other pixels: a letter taken for a figure, a space lost.
		var original = Photo("settings.png", 1920, 1080, Bytes(9000, 1));
		var copy = Photo("settings small.png", 960, 540, Bytes(3000, 2), gray: 99.9f);
		fingerprints.Words[original.Path] = "Color profile sRGB Refresh rate 60 Hz Display resolution 1920 x 1080";
		fingerprints.Words[copy.Path] = "Color profile sRG8 Refreshrate 60 Hz Display resolutlon 1920 x 1O80";
		ReportItem item = Named(Single(original, copy), "settings small.png");
		Assert.Equal("smaller", item.Relation);
		Assert.True(item.Suggested);
	}

	[Fact]
	public void TwoReceipts_WithAnotherTotal_AreNotCopies() {
		var a = Photo("receipt.jpg", 800, 1800, Bytes(9000, 1));
		var b = Photo("receipt (1).jpg", 800, 1800, Bytes(8900, 2), gray: 99.95f);
		fingerprints.Words[a.Path] = "FRESH MART MILK 2L 1.20 BREAD 2.40 TOTAL 3.60";
		fingerprints.Words[b.Path] = "FRESH MART MILK 2L 1.20 BREAD 3.00 TOTAL 4.20";
		ReportItem item = Named(Single(a, b), "receipt (1).jpg");
		Assert.Equal("wording", item.Relation);
		Assert.False(item.Suggested);
	}

	[Fact]
	public void ClearlyAnotherDocument_LeavesTheSet() {
		// Two pages of one form: the same layout, other words throughout.
		var page1 = Photo("form page 1.png", 1700, 2200, Bytes(9000, 1));
		var copy = Photo("form page 1 (copy).png", 1700, 2200, Bytes(8000, 2), gray: 99.9f);
		var page2 = Photo("form page 2.png", 1700, 2200, Bytes(8500, 3), gray: 99.6f);
		fingerprints.Words[page1.Path] = fingerprints.Words[copy.Path] = "Full name Address Postcode Telephone Email Date of birth";
		fingerprints.Words[page2.Path] = "Vehicle registration Make and model Colour Permit zone Signature";
		ReportGroup g = Single(page1, copy, page2);
		Assert.DoesNotContain(g.Items, i => i.Name == "form page 2.png");
		Assert.True(Named(g, "form page 1 (copy).png").Suggested);
	}

	[Fact]
	public void EachPictureIsReadOnce() {
		var keep = Photo("chat.png", 1080, 2340, Bytes(9000, 1));
		var copy1 = Photo("chat (1).png", 1080, 2340, Bytes(8000, 2), gray: 99.9f);
		var copy2 = Photo("chat (2).png", 1080, 2340, Bytes(8100, 3), gray: 99.9f);
		foreach (var p in new[] { keep, copy1, copy2 }) fingerprints.Words[p.Path] = "See you at the station";
		ReportGroup g = Single(keep, copy1, copy2);
		Assert.All(g.Items.Where(i => !i.Keep), i => Assert.True(i.Suggested));
		Assert.Equal(3, fingerprints.Reads);
	}

	[Fact]
	public void EachPairIsLookedAtUpCloseOnce() {
		Single(Photo("p.jpg", 4032, 3024, Bytes(8000, 1)), Photo("p.small.jpg", 1280, 960, Bytes(2000, 2), gray: 99.9f,
			modified: new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc)));
		Assert.Equal(1, fingerprints.CloseLooks);
	}

	[Fact]
	public void AnEnlargedExport_DoesNotGetItsOriginalChecked() {
		// An AI upscale of a camera photo matches it pixel for pixel and wins on resolution; the older original is the user's call.
		var original = Photo(@"Camera\IMG_0042.jpg", 1600, 1200, Bytes(3000, 1), modified: new DateTime(2019, 6, 1, 0, 0, 0, DateTimeKind.Utc));
		var upscaled = Photo(@"Exports\IMG_0042 upscaled.png", 6400, 4800, Bytes(30000, 2), gray: 99.9f, modified: new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc));
		ReportGroup g = Single(original, upscaled);
		Assert.Equal(upscaled.Path, g.KeepPath);
		ReportItem item = Named(g, "IMG_0042.jpg");
		Assert.Equal("original", item.Relation);
		Assert.False(item.Suggested);
		Assert.Equal("similar", g.Kind);
		Assert.Contains("original", g.KeepReason);
		Assert.Empty(AutoCleaner.Targets(g).Targets);
	}

	[Fact]
	public void HigherResolution_WinsOverEverythingElse() {
		// The smaller picture is the newer file: an older one may be the original the larger was enlarged from (below).
		var small = Photo("big-file-small-picture.png", 1280, 960, Bytes(20000, 1), modified: new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));
		var large = Photo("small-file-big-picture.jpg", 4032, 3024, Bytes(9000, 2));
		var g = Single(small, large);
		Assert.EndsWith("small-file-big-picture.jpg", g.KeepPath);
		Assert.StartsWith("highest resolution", g.KeepReason);
	}

	[Fact]
	public void CopiesAreJudgedAgainstTheKeeper_NotAgainstWhateverPulledThemIntoTheGroup() {
		// Regression: VDF records each member's similarity to the member that pulled it into the group.
		// When that chain ran through an edited copy, plain resized copies of the original looked like
		// variants and lost their checks. Their own fingerprints against the kept file decide now.
		var original = Photo("p.jpg", 4032, 3024, Bytes(8000, 1), modified: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		var resized = Photo("p.resized.jpg", 1280, 960, Bytes(2000, 2), gray: 99.93f, modified: new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));
		resized.Similarity = 96.5f; // VDF's tree edge, e.g. to an edited copy: must not matter
		var g = Single(original, resized);
		Assert.Equal("smaller", Named(g, "p.resized.jpg").Relation);
		Assert.True(Named(g, "p.resized.jpg").Suggested);
	}

	[Fact]
	public void IdenticalCopiesSplitAcrossGroups_JoinTheGroupOfTheirClosestMatch() {
		// Regression (a real library): VDF grouped a burst shot's original with its neighbour as a
		// look-alike, and the original's copy with a JPEG export of it, where the copy was kept.
		byte[] heic = Bytes(8000, 1);
		var neighbour = Photo(@"iCloud\IMG_3727.heic", 4032, 3024, Bytes(8100, 2), gray: 96.2f, ai: 95f);
		var original = Photo(@"iCloud\IMG_3730.heic", 4032, 3024, heic, modified: new DateTime(2026, 2, 11, 0, 0, 0, DateTimeKind.Utc));
		var copy = Photo(@"Test\IMG_3730.heic", 4032, 3024, heic, modified: new DateTime(2026, 9, 27, 0, 0, 0, DateTimeKind.Utc));
		var export = Photo(@"Test\IMG_3730 (exported).jpg", 2016, 1512, Bytes(3000, 3), gray: 99.82f, modified: new DateTime(2026, 9, 27, 0, 0, 0, DateTimeKind.Utc));
		neighbour.GroupId = original.GroupId = Guid.NewGuid();

		var g = Single(neighbour, original, copy, export); // the neighbour, left alone, is no group
		Assert.Equal(original.Path, g.KeepPath);
		Assert.Equal("identical", g.Items.Single(i => i.Path == copy.Path).Relation);
		Assert.Equal("smaller", Named(g, "IMG_3730 (exported).jpg").Relation);
		Assert.All(g.Items.Where(i => !i.Keep), i => Assert.True(i.Suggested));
	}

	[Fact]
	public void TwoSetsOfCopiesInOneGroup_EachKeepsOneAndTicksTheOther() {
		// Regression (a real library): two look-alike burst shots, each imported twice, came as one
		// VDF group. Judged against one kept file, the second shot's copy was a look-alike, unchecked.
		byte[] a = Bytes(8000, 1), b = Bytes(8100, 2);
		var shotA = Photo("20151008_204237.jpg", 5312, 2988, a, modified: new DateTime(2015, 10, 8, 20, 42, 37, DateTimeKind.Utc));
		var copyA = Photo("20151008_204237(1).jpg", 5312, 2988, a, modified: new DateTime(2015, 10, 8, 20, 42, 37, DateTimeKind.Utc));
		var shotB = Photo("20151008_204240.jpg", 5312, 2988, b, gray: 93.97f, modified: new DateTime(2015, 10, 8, 20, 42, 40, DateTimeKind.Utc));
		var copyB = Photo("20151008_204240(1).jpg", 5312, 2988, b, gray: 93.97f, modified: new DateTime(2015, 10, 8, 20, 42, 40, DateTimeKind.Utc));

		var groups = ReportBuilder.Build(new[] { shotA, copyA, shotB, copyB }, fingerprints);
		Assert.Equal(2, groups.Count);
		Assert.Contains(groups, g => g.KeepPath == shotA.Path && g.Items.Single(i => i.Path == copyA.Path).Suggested);
		Assert.Contains(groups, g => g.KeepPath == shotB.Path && g.Items.Single(i => i.Path == copyB.Path).Suggested);
	}

	[Theory]
	[InlineData("IMG_20141118_180734.jpg", "IMG_20141118_180734_Original.jpg")] // Samsung, Picasa
	[InlineData("IMG_1234-edited.jpg", "IMG_1234.jpg")]                         // Google Photos
	public void APhotoAndItsNamedEdit_AreBothKept(string edited, string original) {
		// Regression (a real library): a light edit scored 99.68% against its original, above the
		// plain-copy line, and the original was pre-checked.
		var g = Single(
			Photo(edited, 1836, 3264, Bytes(7900, 1), modified: new DateTime(2014, 11, 18, 0, 0, 0, DateTimeKind.Utc)),
			Photo(original, 1836, 3264, Bytes(10900, 2), gray: 99.68f, modified: new DateTime(2014, 11, 19, 0, 0, 0, DateTimeKind.Utc)));
		Assert.DoesNotContain(g.Items, i => i.Suggested);
		Assert.Contains(g.Items, i => i.Relation == "edited");
	}

	[Theory]
	[InlineData("IMG_3345.GIF", "IMG_4327.GIF")]
	[InlineData("IMG_3785.GIF", "IMG_3784.JPG")]
	public void AnimatedPictures_MatchedByTheirFirstFrame_AreNotTicked(string a, string b) {
		// Regression (a real library): two different GIFs that start with the same frame, and a still
		// taken from a GIF, were pre-checked as copies. (IMG_3784 and IMG_3785 are also numbered in a
		// row, so they're now no set at all.)
		var groups = ReportBuilder.Build(new[] { Photo(a, 720, 404, Bytes(9000, 1)), Photo(b, 588, 330, Bytes(2000, 2), gray: 99.87f) }, fingerprints);
		Assert.DoesNotContain(groups.SelectMany(g => g.Items), i => i.Suggested);
	}

	[Fact]
	public void BurstShots_AreNoSet_ThoughTheyMatchLikeResavedCopies() {
		// Regression: burst shots score 99.9%, above the plain-copy line, and were checked as "compressed" copies.
		DuplicateItem Shot(int n) => Photo($@"Camera\IMG_{n}.jpg", 4032, 3024, Bytes(8000 + n, (byte)n), gray: 99.9f);
		Assert.Empty(ReportBuilder.Build(new[] { Shot(1001), Shot(1002), Shot(1003), Shot(1004) }, fingerprints));
	}

	[Fact]
	public void ABurstShotsCopy_StaysWithItsOwnShot_NotWithTheBurst() {
		// A backup of one shot of a burst, alone in its folder: a copy of that shot, not of the one kept from the burst.
		byte[] shot2 = Bytes(8002, 2);
		var burst = new[] {
			Photo(@"Camera\IMG_1001.jpg", 4032, 3024, Bytes(8001, 1), gray: 99.9f),
			Photo(@"Camera\IMG_1002.jpg", 4032, 3024, shot2),
			Photo(@"Camera\IMG_1003.jpg", 4032, 3024, Bytes(8003, 3), gray: 99.9f),
			Photo(@"Camera\IMG_1004.jpg", 4032, 3024, Bytes(9000, 4), gray: 99.9f), // the largest: kept first
			Photo(@"Backup\IMG_1002.jpg", 4032, 3024, shot2),
		};
		ReportGroup g = Single(burst);
		Assert.Equal("identical", g.Kind);
		Assert.Equal(new[] { "IMG_1002.jpg", "IMG_1002.jpg" }, g.Items.Select(i => i.Name));
	}

	[Fact]
	public void ShotsNamedAfterTheTimeTaken_SecondsApart_AreABurst() {
		// Regression (a real library): Samsung names each shot after its time, and read as plain numbers
		// 20:53:59 and 20:54:01 were 42 apart, too far for a burst: the three were a set of look-alikes.
		Assert.Empty(ReportBuilder.Build(new[] {
			Photo(@"Camera\20201105_205359_HDR.jpg", 4032, 3024, Bytes(8000, 1)),
			Photo(@"Camera\20201105_205401_HDR.jpg", 4032, 3024, Bytes(8100, 2), gray: 94.6f, ai: 95f),
			Photo(@"Camera\20201105_205411_HDR.jpg", 4032, 3024, Bytes(8200, 3), gray: 95.5f, ai: 96f),
		}, fingerprints));
	}

	[Fact]
	public void FramesOfAnImageSequence_AreNoSet() {
		// Regression (a real PC): an animation's frames, 0084.png to 0099.png, barely change from one to
		// the next and were 16 "more compressed copies" of 0093.png, all checked.
		var frames = Enumerable.Range(84, 16)
			.Select(n => Photo($@"Animator\Content\TestData\Color\{n:0000}.png", 480, 640, Bytes(n == 93 ? 9000 : 8000 + n, (byte)n), gray: 99.8f))
			.ToArray();
		Assert.Empty(ReportBuilder.Build(frames, fingerprints));
	}

	[Fact]
	public void IdenticalFramesOfAnImageSequence_AreNoSet() {
		// A still stretch of an animation: frames 0010 to 0012 are the same bytes, and each is still a frame.
		byte[] still = Bytes(8000, 1);
		Assert.Empty(ReportBuilder.Build(new[] {
			Photo(@"Frames\0010.png", 480, 640, still), Photo(@"Frames\0011.png", 480, 640, still), Photo(@"Frames\0012.png", 480, 640, still),
		}, fingerprints));
	}

	[Fact]
	public void TwoShotsOfOneBurst_AreNeverInOneSet_ThoughNeitherIsKept() {
		// Regression (a real library): IMG_0569 and IMG_0570, taken a minute apart two weeks after
		// IMG_0538, were both look-alikes of it. The one more like IMG_0538 stays; the other is no look-alike.
		var g = Single(
			Photo(@"Camera\IMG_0538.heic", 4032, 3024, Bytes(8000, 1), modified: new DateTime(2023, 1, 24, 0, 0, 0, DateTimeKind.Utc)),
			Photo(@"Camera\IMG_0569.heic", 4032, 3024, Bytes(8100, 2), gray: 95.7f, ai: 95.7f, modified: new DateTime(2023, 2, 6, 12, 6, 0, DateTimeKind.Utc)),
			Photo(@"Camera\IMG_0570.heic", 4032, 3024, Bytes(8200, 3), gray: 96f, ai: 96f, modified: new DateTime(2023, 2, 6, 12, 7, 0, DateTimeKind.Utc)));
		Assert.Equal(new[] { "IMG_0538.heic", "IMG_0570.heic" }, g.Items.Select(i => i.Name));
	}

	[Fact]
	public void ABurstShot_IsNoCopy_OfARenamedCopyOfItsNeighbour() {
		// holiday.jpg is IMG_1002 copied and renamed. IMG_1003, the next shot, scores 99.9% against it,
		// which passes for a resaved copy: it was checked for the Recycle Bin.
		byte[] shot = Bytes(8002, 2);
		var g = Single(
			Photo(@"Holiday\holiday.jpg", 4032, 3024, shot, modified: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
			Photo(@"Camera\IMG_1002.jpg", 4032, 3024, shot, modified: new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc)),
			Photo(@"Camera\IMG_1003.jpg", 4032, 3024, Bytes(8003, 3), gray: 99.9f, modified: new DateTime(2026, 2, 1, 0, 0, 5, DateTimeKind.Utc)));
		Assert.Equal("identical", g.Kind);
		Assert.Equal(new[] { "holiday.jpg", "IMG_1002.jpg" }, g.Items.Select(i => i.Name));
	}

	[Theory]
	[InlineData(@"Game\Movies\intro_en.wmv", @"Game\Movies\intro_de.wmv")]
	[InlineData(@"Game\Movies\intro.wmv", @"Game\Movies\intro_fr.wmv")]           // the default language unnamed
	[InlineData(@"Game\Movies\English\intro.bik", @"Game\Movies\German\intro.bik")] // a folder per language
	[InlineData(@"Game\Video\EN-US\intro.avi", @"Game\Video\EN-GB\intro.avi")]
	[InlineData(@"Game\Movies\INTRO_ENG.wmv", @"Old\intro_ger.wmv")]               // elsewhere, still the German one
	public void OneVideoInTwoLanguages_ByItsNames_IsNoSet(string a, string b) {
		// Regression: an older game's cutscenes, one per language with the same pictures, matched
		// frame for frame and were checked as resaved copies of each other.
		Assert.Empty(ReportBuilder.Build(new[] { Video(a, Bytes(9000, 1)), Video(b, Bytes(9000, 2), gray: 99.9f) }, fingerprints));
	}

	[Fact]
	public void OneVideoInTwoLanguages_WithTheSameBytes_IsNoSet() {
		// A game without a German dub ships the English cutscene twice; it opens both names.
		byte[] same = Bytes(9000, 1);
		Assert.Empty(ReportBuilder.Build(new[] { Video(@"Game\Movies\intro_en.wmv", same), Video(@"Game\Movies\intro_de.wmv", same) }, fingerprints));
	}

	[Fact]
	public void OneVideoInTwoLanguages_ByItsAudioTags_IsNoSet() =>
		Assert.Empty(ReportBuilder.Build(new[] {
			Video(@"Films\Heist.mkv", Bytes(9000, 1), languages: "ENG"),
			Video(@"Films\Heist (1).mkv", Bytes(9000, 2), gray: 99.9f, languages: "GER"),
		}, fingerprints));

	[Fact]
	public void AVideoWithAnotherSoundtrack_IsNoSet() =>
		// Nothing in the names: the sound is another voice over the same score (79–85% measured).
		Assert.Empty(ReportBuilder.Build(new[] {
			Video(@"Game\cine\c01.wmv", Bytes(9000, 1)),
			Video(@"Backup\cine\c01 old.wmv", Bytes(9000, 2), gray: 99.9f, audio: 80f),
		}, fingerprints));

	[Fact]
	public void AVideoReEncodedWithTheSameSoundtrack_IsStillACopy() {
		// Same quality: the smaller file is kept (VDF's order), and the other is a plain copy of it.
		var g = Single(Video(@"Videos\party.mp4", Bytes(9000, 1), gray: 99.8f, audio: 96f), Video(@"Downloads\party.wmv", Bytes(4000, 2)));
		Assert.Equal("copies", g.Kind);
		Assert.True(Named(g, "party.mp4").Suggested);
	}

	[Fact]
	public void AVideoWithoutSound_IsNoPlainCopyOfOneWithSound() {
		// The muted copy is smaller, which would make it the one kept; the one with sound is kept, and nothing is checked.
		var g = Single(Video(@"Videos\party.mp4", Bytes(9000, 1)), Video(@"Videos\party muted.mp4", Bytes(8000, 2), gray: 99.9f, sound: false));
		Assert.Equal(Path.Combine(dir, @"Videos\party.mp4"), g.KeepPath);
		Assert.Equal("variant", Named(g, "party muted.mp4").Relation);
		Assert.DoesNotContain(g.Items, i => i.Suggested);
	}

	[Fact]
	public void ALanguageVersionsOwnCopy_IsStillACopy() {
		// The German cutscene backed up elsewhere: a copy of the German one, while the English one leaves.
		byte[] german = Bytes(9000, 2);
		var g = Single(
			Video(@"Game\Movies\intro_en.wmv", Bytes(9000, 1)),
			Video(@"Game\Movies\intro_de.wmv", german, gray: 99.9f),
			Video(@"Backup\Movies\intro_de.wmv", german, gray: 99.9f));
		Assert.Equal("identical", g.Kind);
		Assert.All(g.Items, i => Assert.Equal("intro_de.wmv", i.Name));
	}

	[Theory]
	[InlineData(@"C:\G\intro_en.wmv", @"C:\G\intro_de.wmv", true)]
	[InlineData(@"C:\G\intro_en.wmv", @"C:\G\intro_english.wmv", false)] // one language, named two ways
	[InlineData(@"C:\G\intro_en.wmv", @"D:\Backup\intro_en.wmv", false)] // a copy of the English one
	[InlineData(@"C:\G\Movies\EN\intro.wmv", @"D:\Backup\Movies\EN\intro.wmv", false)]
	[InlineData(@"C:\G\intro_en.wmv", @"C:\G\outro_de.wmv", false)]      // two videos
	[InlineData(@"C:\G\Movies\intro.wmv", @"C:\Other\Films\intro.wmv", false)]
	[InlineData(@"C:\G\Movies Deutsch\intro.wmv", @"C:\G\Movies\intro.wmv", true)]
	[InlineData(@"C:\G\c01_pt-BR.webm", @"C:\G\c01_pt-PT.webm", true)]
	public void LanguageVersions_ReadTheNames(string a, string b, bool versions) =>
		Assert.Equal(versions, LanguageVersions.ByName(a, b));

	[Fact]
	public void AFileOnADriveScannedOnlyWhenAsked_IsJudgedWithoutTouchingIt() {
		// The archive copy isn't on disk any more, but its drive isn't to be read: the scan's
		// knowledge of it stands, so it isn't dropped for being missing, nor hashed, nor opened.
		var keep = Photo(@"Pictures\IMG_2001.jpg", 4032, 3024, Bytes(9000, 1), modified: new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		var archived = Photo(@"Archive\IMG_2001.jpg", 4032, 3024, Bytes(9000, 1), gray: 99.9f, modified: new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		File.Delete(archived.Path);
		bool Readable(string p) => !p.Contains(@"\Archive\", StringComparison.OrdinalIgnoreCase);

		ReportGroup g = Assert.Single(ReportBuilder.Build(new[] { keep, archived }, fingerprints, mayRead: Readable, known: new[] { keep.Path, archived.Path }));
		Assert.Equal(keep.Path, g.KeepPath);
		// Not "identical": its bytes weren't read. Nor a plain copy: it wasn't looked at up close, and no earlier scan did.
		Assert.Equal("variant", g.Items.Single(i => i.Path == archived.Path).Relation);
		Assert.Equal(0, fingerprints.CloseLooks);
		Assert.Empty(ReportBuilder.Build(new[] { keep, archived }, fingerprints)); // read as usual, the missing copy leaves
	}

	[Fact]
	public void NumberedCopies_OfOneShot_AreStillCopies() {
		// "(1)" and " - Copy" are the same shot, not the next one; IMG_1235 next to them makes a series.
		byte[] content = Bytes(8000, 1);
		Photo("IMG_1235.jpg", 4032, 3024, Bytes(8100, 2)); // on disk only: the neighbour
		var g = Single(Photo("IMG_1234.jpg", 4032, 3024, content), Photo("IMG_1234 (1).jpg", 4032, 3024, content), Photo("IMG_1234 - Copy.jpg", 4032, 3024, content));
		Assert.Equal("identical", g.Kind);
		Assert.Equal(3, g.Items.Count);
	}

	[Fact]
	public void NumberedAlikeFiles_WithoutASeriesAroundThem_AreJudgedAsUsual() {
		// Photo 1 and Photo 7 in two folders, each alone: nothing says burst.
		var g = Single(Photo(@"A\Photo 1.jpg", 4032, 3024, Bytes(9000, 1)), Photo(@"B\Photo 7.jpg", 4032, 3024, Bytes(8100, 2), gray: 95f, ai: 95f));
		Assert.Equal("similar", g.Kind);
	}

	[Fact]
	public void PicturesLessThan75PercentAlike_LeaveTheSet() {
		// VDF chains: q is like r, r is like p, but q looks nothing like the kept p.
		var g = Single(
			Photo("p.jpg", 4032, 3024, Bytes(9000, 1)), // the largest: kept
			Photo("r.jpg", 4032, 3024, Bytes(8100, 2), gray: 94f, ai: 95f),
			Photo("q.jpg", 4032, 3024, Bytes(8200, 3), gray: 70f, ai: 74.9f));
		Assert.Equal(new[] { "p.jpg", "r.jpg" }, g.Items.Select(i => i.Name));
		Assert.All(g.Items, i => Assert.True(i.Similarity >= ReportBuilder.MinAlikePercent));
	}

	[Fact]
	public void ASetOfOneLookAlikeUnder75Percent_IsNoSet() {
		Assert.Empty(ReportBuilder.Build(new[] { Photo("p.jpg", 4032, 3024, Bytes(9000, 1)), Photo("q.jpg", 4032, 3024, Bytes(8100, 2), gray: 60f, ai: 70f) }, fingerprints));
	}

	[Theory]
	[InlineData("IMG_1234", "img_#", 1234L)]
	[InlineData("IMG_1234 (1)", "img_#", 1234L)]
	[InlineData("IMG_1234 - Copy", "img_#", 1234L)]
	[InlineData("IMG_1234_Original", "img_#", 1234L)]
	[InlineData("IMG_1234-edited", "img_#", 1234L)]
	[InlineData("20260101_120000_003", "20260101_120000_#", 3L)]
	[InlineData("DSC01234", "dsc#", 1234L)]
	[InlineData("IMG-20201105-WA0001", "img-20201105-wa#", 1L)]  // WhatsApp: a date and a counter
	[InlineData("00001IMG_00001_BURST20260101120000123", "burst20260101120000123", 1L)]
	[InlineData("00000IMG_00000_BURST20260101120000123_COVER", "burst20260101120000123", 0L)]
	public void BurstSeries_ReadsTheSeriesAndTheNumber(string stem, string series, long number) =>
		Assert.Equal(new BurstSeries.Shot(series, number), BurstSeries.Parse(stem));

	[Theory]
	[InlineData("20201105_205359_HDR", "@", "2020-11-05 20:53:59.000")]         // Samsung
	[InlineData("20151008_204237(1)", "@", "2015-10-08 20:42:37.000")]
	[InlineData("IMG_20140830_092242", "img_@", "2014-08-30 09:22:42.000")]      // Android
	[InlineData("VID_20140830_092242", "vid_@", "2014-08-30 09:22:42.000")]
	[InlineData("PXL_20260101_120000123.MP", "pxl_@", "2026-01-01 12:00:00.123")] // Pixel, a motion photo
	[InlineData("Screenshot_20231105-205359_Chrome", "screenshot_@", "2023-11-05 20:53:59.000")]
	[InlineData("Screenshot 2024-05-08 104604", "screenshot @", "2024-05-08 10:46:04.000")] // Windows
	[InlineData("2020-11-05 20.53.59", "@", "2020-11-05 20:53:59.000")]         // Dropbox
	public void BurstSeries_ReadsTheTimeTaken(string stem, string series, string taken) {
		long ms = DateTime.ParseExact(taken, "yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture).Ticks / TimeSpan.TicksPerMillisecond;
		Assert.Equal(new BurstSeries.Shot(series, ms, Timed: true), BurstSeries.Parse(stem));
	}

	[Theory]
	[InlineData("20201345_205359", "20201345_#", 205359L)] // no 13th month: a number, not a time
	[InlineData("IMG_20140830_0922", "img_20140830_#", 922L)]
	public void BurstSeries_NumbersThatOnlyLookLikeATime_AreNumbers(string stem, string series, long number) =>
		Assert.Equal(new BurstSeries.Shot(series, number), BurstSeries.Parse(stem));

	[Theory]
	[InlineData("Beach")]
	[InlineData("Copy of holiday")]
	public void BurstSeries_NamesWithoutANumber_AreNoSeries(string stem) => Assert.Null(BurstSeries.Parse(stem));

	[Fact]
	public void GroupKey_IgnoresOrderAndCase() {
		Assert.Equal(ReportBuilder.GroupKey(new[] { @"C:\A\x.jpg", @"C:\B\y.jpg" }), ReportBuilder.GroupKey(new[] { @"c:\b\Y.JPG", @"C:\A\x.jpg" }));
		Assert.NotEqual(ReportBuilder.GroupKey(new[] { @"C:\A\x.jpg", @"C:\B\y.jpg" }), ReportBuilder.GroupKey(new[] { @"C:\A\x.jpg", @"C:\B\z.jpg" }));
	}

	[Fact]
	public void FilesThatVanishedSinceTheScan_AreLeftOut() {
		var a = Photo("a.jpg", 4032, 3024, Bytes(8000, 1));
		var b = Photo("b.jpg", 1280, 960, Bytes(2000, 2));
		File.Delete(b.Path);
		Assert.Empty(ReportBuilder.Build(new[] { a, b }, fingerprints)); // a group of one is no group
	}

	// A scan hands over its groups and their files in no particular order. The report must not
	// follow it: two equal videos keep the same one, and sets that free the same space keep their places.
	[Fact]
	public void SameSets_InAnyOrder_GiveTheSameReport() {
		byte[] video = Bytes(4000, 7), photo = Bytes(4000, 9);
		DuplicateItem[] items = {
			Video(@"Videos\clip.wmv", video), Video(@"Backup\clip.wmv", video),
			Photo(@"Pictures\a.jpg", 800, 600, photo), Photo(@"Old\a.jpg", 800, 600, photo),
		};
		items[2].GroupId = items[3].GroupId = Guid.NewGuid();
		string Report(params DuplicateItem[] order) => JsonSerializer.Serialize(ReportBuilder.Build(order, fingerprints));

		string expected = Report(items);
		Assert.Equal(2, ReportBuilder.Build(items, fingerprints).Count);
		Assert.Equal(expected, Report(Enumerable.Reverse(items).ToArray()));
		Assert.Equal(expected, Report(items[1], items[3], items[0], items[2]));
	}

	/// <summary>A set of screenshots: the same size, alike, none a copy of another, no two of a burst.</summary>
	DuplicateItem[] Screenshots(int n) => Enumerable.Range(0, n)
		.Select(i => Photo(Guid.NewGuid().ToString("N") + ".png", 1920, 1080, Bytes(100 + i, (byte)i), gray: 97f, ai: 90f,
			modified: new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddMinutes(i)))
		.ToArray();

	// A set's kept file is picked again every round, from what's left. Each round read every
	// photo's capture date again: a set of 15,000 screenshots in a Temp folder took hours.
	[Fact]
	public void ALargeSet_ReadsEachCaptureDateOnce() {
		DuplicateItem[] shots = Screenshots(300);
		ReportBuilder.DatesRead = 0;
		var g = Single(shots);
		Assert.Equal(300, g.Items.Count);
		Assert.Equal(300, ReportBuilder.DatesRead);
	}

	// A scan of another PC keeps what it knows of its photos' capture dates for the next scan: those given aren't
	// opened again, and those opened are added, so the next scan doesn't fetch a photo over the link for its date.
	[Fact]
	public void TheCaptureDatesGiven_AreNotReadAgain_AndThoseRead_AreAdded() {
		DuplicateItem[] shots = Screenshots(10);
		var known = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
		foreach (DuplicateItem s in shots.Take(4)) known[s.Path] = false;
		ReportBuilder.DatesRead = 0;
		Assert.Single(ReportBuilder.Build(shots, fingerprints, datesKnown: known));
		Assert.Equal(6, ReportBuilder.DatesRead);
		Assert.Equal(shots.Select(s => s.Path).Order(StringComparer.OrdinalIgnoreCase), known.Keys.Order(StringComparer.OrdinalIgnoreCase));
	}

	// Stop scan is heard while the report is made, and the page sees how far it is.
	[Fact]
	public void TheReport_SaysHowFarItIs_AndStopsWhenAsked() {
		DuplicateItem[] shots = Screenshots(6);
		var other = Photo(@"Other\x.jpg", 800, 600, Bytes(500, 1));
		var copy = Photo(@"Other\x copy.jpg", 800, 600, Bytes(500, 1));
		other.GroupId = copy.GroupId = Guid.NewGuid();
		var calls = new List<(int Done, int Total)>();
		var groups = ReportBuilder.Build(shots.Append(other).Append(copy), fingerprints, progress: (done, total) => calls.Add((done, total)));
		Assert.Equal(2, groups.Count);
		Assert.Equal((0, 8), calls[0]);
		Assert.Equal((8, 8), calls[^1]);
		Assert.True(calls.Zip(calls.Skip(1)).All(p => p.First.Done <= p.Second.Done));

		using var stop = new CancellationTokenSource();
		stop.Cancel();
		Assert.Throws<OperationCanceledException>(() => ReportBuilder.Build(shots, fingerprints, ct: stop.Token));
	}

	[Theory]
	[InlineData("IMG_1.jpg", "IMG_1_Original.jpg", true)]
	[InlineData("IMG_1-edited.jpg", "IMG_1.jpg", true)]
	[InlineData("img_1 (EDITED).png", "IMG_1.jpg", true)]
	[InlineData("IMG_1.jpg", "IMG_1.jpg", false)]
	[InlineData("IMG_1.jpg", "IMG_2_original.jpg", false)]
	[InlineData("IMG_1_original.jpg", "IMG_1_edited.jpg", false)]
	[InlineData("original.jpg", "_original.jpg", false)]
	public void OriginalAndEdit_ByName(string a, string b, bool expected) =>
		Assert.Equal(expected, ReportBuilder.IsOriginalAndEdit(Path.Combine(dir, a), Path.Combine(dir, "sub", b)));

	// An animation is compared by its first frame only: however alike, it's no plain copy (any case of extension).
	[Fact]
	public void AnimatedPictures_AreNeverPlainCopies() {
		var g = Single(Photo("anim.gif", 400, 300, Bytes(3000, 1)), Photo("anim copy.GIF", 400, 300, Bytes(2900, 2), gray: 99.9f, ai: 99f));
		Assert.Equal("variant", Named(g, "anim copy.GIF").Relation);
		Assert.False(Named(g, "anim copy.GIF").Suggested);
	}
}
