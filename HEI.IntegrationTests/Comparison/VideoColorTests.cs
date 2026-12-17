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
using HEI.Core.FFTools;
using HEI.Core.Utils;
using HEI.IntegrationTests.Fixtures;
using HEI.TestSupport;

namespace HEI.IntegrationTests.Comparison;

/// <summary>
/// A video's colours, which its gray frames leave out (<see cref="ColorLook.VideoFrames"/>): a resized copy keeps them, a
/// black-and-white or colour-graded one doesn't, on both of FFmpeg's paths.
/// </summary>
[Collection("Ffmpeg")]
public class VideoColorTests {
	/// <summary>The review's limit for a plain copy's colours (HEI.Agent's ReportBuilder.SameColorsLimit).</summary>
	const double SameColorsLimit = 6;
	static readonly double[] Positions = { 0.5, 1.5, 2.5, 3.5 };
	readonly FfmpegFixture _fixture;

	public VideoColorTests(FfmpegFixture fixture) => _fixture = fixture;

	/// <summary>A 4-second clip from <paramref name="input"/> through <paramref name="filter"/>, in the fixture's folder.</summary>
	string Encode(string name, string[] input, string? filter) {
		string ff = FfmpegEngine.FFmpegPath, path = Path.Combine(_fixture.TempDir, name);
		var psi = new ProcessStartInfo(ff) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
		foreach (string arg in new[] { "-y", "-v", "error" }) psi.ArgumentList.Add(arg);
		foreach (string arg in input) psi.ArgumentList.Add(arg);
		if (filter != null) { psi.ArgumentList.Add("-vf"); psi.ArgumentList.Add(filter); }
		foreach (string arg in TestVideoGenerator.VideoEncoderArguments(ff)) psi.ArgumentList.Add(arg);
		foreach (string arg in new[] { "-pix_fmt", "yuv420p", "-t", "4", path }) psi.ArgumentList.Add(arg);
		using var p = Process.Start(psi)!;
		var stdout = p.StandardOutput.ReadToEndAsync();
		string err = p.StandardError.ReadToEnd();
		p.WaitForExit();
		Assert.True(p.ExitCode == 0, err);
		return path;
	}

	[SkippableTheory]
	[InlineData(false)]
	[InlineData(true)]
	public void AResizedCopy_KeepsItsColours_AGradedOneDoesNot(bool native) {
		Skip.If(!_fixture.FfmpegCliAvailable, _fixture.FfmpegNotFoundReason);
		Skip.If(native && !_fixture.NativeBindingAvailable, "native FFmpeg libraries not present");

		using var guard = new FfmpegStaticStateGuard();
		FfmpegEngine.UseNativeBinding = native;
		FfmpegEngine.HardwareAccelerationMode = FFHardwareAccelerationMode.none;

		string original = Encode($"colors-{native}.mp4", ["-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25"], null);
		byte[]?[] frames = ColorLook.VideoFrames(original, Positions);
		Assert.All(frames, f => Assert.Equal(ColorLook.VideoSide * ColorLook.VideoSide * 3, f?.Length));

		double? Against(string name, string filter) => ColorLook.VideoDifference(frames, ColorLook.VideoFrames(Encode(name, ["-i", original], filter), Positions));
		Assert.InRange(Against($"colors-{native}-resized.mp4", "scale=320:180")!.Value, 0, SameColorsLimit);
		Assert.InRange(Against($"colors-{native}-bw.mp4", "hue=s=0")!.Value, 50, 255);
		Assert.InRange(Against($"colors-{native}-graded.mp4", "hue=h=8")!.Value, SameColorsLimit, 255);
		Assert.Null(ColorLook.VideoDifference(frames, new byte[]?[Positions.Length])); // nothing decoded: can't be told
	}
}
