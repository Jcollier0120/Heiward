// /*
//     Copyright (C) 2026 0x90d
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
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace HEI.Core.Utils {
	static class GrayBytesUtils {
		internal const int OldSide = 16;
		internal const int Side = 32;

		/// <summary>
		/// VDF's 32×32 gray frame computed from a 224×224 RGB24 frame: box-averaged BT.601 luma over 7×7
		/// blocks. Every photo's gray frame is this, whichever decoder produced the
		/// RGB frame, so a JPEG through WIC and its HEIC original through FFmpeg get comparable frames:
		/// 99.85% apart on average (worst 99.79%) for the same picture, where each decoder's own gray
		/// scaling left them 96.4% apart (WIC's Fant vs FFmpeg's bicubic and video-range stretch).
		/// </summary>
		internal static byte[] FromRgb224(ReadOnlySpan<byte> rgb) {
			const int In = 224, Block = In / Side;
			if (rgb.Length != In * In * 3)
				throw new ArgumentException($"Expected {In * In * 3} bytes of RGB24, got {rgb.Length}.", nameof(rgb));
			var gray = new byte[Side * Side];
			for (int by = 0; by < Side; by++)
				for (int bx = 0; bx < Side; bx++) {
					int sum = 0; // luma × 1000, integer: 299 R + 587 G + 114 B
					for (int y = by * Block; y < (by + 1) * Block; y++) {
						int p = (y * In + bx * Block) * 3;
						for (int x = 0; x < Block; x++, p += 3)
							sum += 299 * rgb[p] + 587 * rgb[p + 1] + 114 * rgb[p + 2];
					}
					gray[by * Side + bx] = (byte)((sum + Block * Block * 500) / (Block * Block * 1000));
				}
			return gray;
		}
		const int GrayByteValueLength = Side * Side; //1024

		// The SIMD loops below iterate over img1's vectors while indexing img2, so a shorter
		// img2 is an IndexOutOfRangeException at some opaque offset (and a shorter img1
		// silently compares only a prefix). Mismatches mean a bug upstream — mixed legacy
		// 16x16 data must be resampled or dropped before comparing (#881); fail loudly here.
		static void ThrowIfLengthMismatch(byte[] img1, byte[] img2) {
			if (img1.Length != img2.Length)
				throw new ArgumentException($"Gray frame length mismatch: {img1.Length} vs {img2.Length} bytes. Wrong-sized cached scan data should have been resampled or excluded before comparing.");
		}
		const byte BlackPixelLimit = 0x20;
		const byte WhitePixelLimit = 0xF0;
		const int brightnessScalePerPixel = 256; // 0-255

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static bool VerifyGrayScaleValues(byte[] data, double darkProcent = 80) {
			int darkPixels = 0;
			// ReSharper disable once LoopCanBeConvertedToQuery
			for (int i = 0; i < data.Length; i++) {
				if (data[i] <= BlackPixelLimit)
					darkPixels++;
			}
			return 100d / data.Length * darkPixels < darkProcent;
		}

		/// <summary>
		/// Dark-frame check for RGB24 embedding inputs — same convention as
		/// <see cref="VerifyGrayScaleValues"/> (a pixel is dark when every channel is at
		/// or below the black-pixel limit; the frame fails when at least
		/// <paramref name="darkProcent"/> of pixels are dark). Dark frames embed
		/// near-identically regardless of content, so they must never feed AI matching.
		/// </summary>
		public static bool VerifyRgbFrameValues(byte[] rgb, double darkProcent = 80) {
			int pixels = rgb.Length / 3;
			if (pixels == 0)
				return false;
			int darkPixels = 0;
			for (int i = 0; i + 2 < rgb.Length; i += 3) {
				if (rgb[i] <= BlackPixelLimit && rgb[i + 1] <= BlackPixelLimit && rgb[i + 2] <= BlackPixelLimit)
					darkPixels++;
			}
			return 100d / pixels * darkPixels < darkProcent;
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static unsafe float PercentageDifferenceWithoutSpecificPixels(byte[] img1, byte[] img2, bool ignoreBlackPixels, bool ignoreWhitePixels) {
			ThrowIfLengthMismatch(img1, img2);

			// When neither filter is enabled this degenerates to PercentageDifference,
			// which is already AVX2-vectorized — go straight there.
			if (!ignoreBlackPixels && !ignoreWhitePixels)
				return PercentageDifference(img1, img2);

			long diff = 0;
			long counter = 0;

			if (Avx2.IsSupported && img1.Length >= Vector256<byte>.Count && img1.Length % Vector256<byte>.Count == 0) {
				// SIMD path: ~20× faster than scalar at 1024 bytes.
				//
				// Approach per 32-byte block:
				//   1. Build a per-byte "valid" mask (0xFF where the pixel passes the filter, 0x00 where excluded).
				//      Unsigned > / < comparisons are encoded via SubtractSaturate then CompareEqual-with-zero,
				//      since AVX2 native byte compares are signed-only.
				//   2. AND both inputs with the mask (excluded lanes become 0 in both → contribute 0 to SAD).
				//   3. Sum-absolute-differences for the diff total; SAD(mask, 0) for the count
				//      (each surviving 0xFF byte contributes 255, divide at the end).
				var blackThr = Vector256.Create(BlackPixelLimit);
				var whiteMinus1 = Vector256.Create((byte)(WhitePixelLimit - 1));
				var zero = Vector256<byte>.Zero;

				// Int64-lane accumulators (see PercentageDifference) so neither the difference nor
				// the surviving-pixel count can overflow the way a 16-bit accumulator would.
				Vector256<long> diffVec = Vector256<long>.Zero;
				Vector256<long> countVec = Vector256<long>.Zero;

				Span<Vector256<byte>> vImg1 = MemoryMarshal.Cast<byte, Vector256<byte>>(img1.AsSpan());
				Span<Vector256<byte>> vImg2 = MemoryMarshal.Cast<byte, Vector256<byte>>(img2.AsSpan());

				for (int i = 0; i < vImg1.Length; i++) {
					var v1 = vImg1[i];
					var v2 = vImg2[i];

					Vector256<byte> validMask = Vector256<byte>.AllBitsSet;

					if (ignoreBlackPixels) {
						// "Black" ⇔ v ≤ BlackPixelLimit ⇔ SubtractSaturate(v, blackThr) == 0.
						var v1IsBlack = Avx2.CompareEqual(Avx2.SubtractSaturate(v1, blackThr), zero);
						var v2IsBlack = Avx2.CompareEqual(Avx2.SubtractSaturate(v2, blackThr), zero);
						var anyBlack = Avx2.Or(v1IsBlack, v2IsBlack);
						validMask = Avx2.AndNot(anyBlack, validMask);
					}
					if (ignoreWhitePixels) {
						// "Not white" ⇔ v < WhitePixelLimit ⇔ v ≤ WhitePixelLimit-1
						// ⇔ SubtractSaturate(v, whiteMinus1) == 0.
						var v1NotWhite = Avx2.CompareEqual(Avx2.SubtractSaturate(v1, whiteMinus1), zero);
						var v2NotWhite = Avx2.CompareEqual(Avx2.SubtractSaturate(v2, whiteMinus1), zero);
						var bothNotWhite = Avx2.And(v1NotWhite, v2NotWhite);
						validMask = Avx2.And(validMask, bothNotWhite);
					}

					var v1Masked = Avx2.And(v1, validMask);
					var v2Masked = Avx2.And(v2, validMask);
					diffVec = Avx2.Add(diffVec, Avx2.SumAbsoluteDifferences(v1Masked, v2Masked).AsInt64());
					countVec = Avx2.Add(countVec, Avx2.SumAbsoluteDifferences(validMask, zero).AsInt64());
				}

				for (int i = 0; i < Vector256<long>.Count; i++) {
					diff += diffVec.GetElement(i);
					counter += countVec.GetElement(i);
				}
				counter /= 255; // PSADBW(mask, 0) accumulated 255 per surviving byte.
			}
			else if (AdvSimd.IsSupported) {
				// ARM64 (NEON), 16 pixels at a time: the same valid mask from unsigned compares (CMHI),
				// then |a − b| under the mask and the mask's 1s, folded into 32-bit lanes by pairwise
				// widening adds (at most 1,020 per lane and step, so no length overflows them). The
				// same whole-number sums as the scalar loop, so the same float. Without this branch
				// ARM64 ran the scalar loop for every pair with an ignore setting on, about 3 µs a pair.
				var blackLimit = Vector128.Create(BlackPixelLimit);
				var whiteLimit = Vector128.Create(WhitePixelLimit);
				var one = Vector128.Create((byte)1);
				Vector128<uint> diffAcc = Vector128<uint>.Zero, countAcc = Vector128<uint>.Zero;
				ref byte r1 = ref MemoryMarshal.GetArrayDataReference(img1);
				ref byte r2 = ref MemoryMarshal.GetArrayDataReference(img2);
				int i = 0;
				for (; i <= img1.Length - 16; i += 16) {
					Vector128<byte> v1 = Vector128.LoadUnsafe(ref r1, (nuint)i), v2 = Vector128.LoadUnsafe(ref r2, (nuint)i);
					Vector128<byte> valid = Vector128<byte>.AllBitsSet;
					if (ignoreBlackPixels)
						valid &= AdvSimd.CompareGreaterThan(v1, blackLimit) & AdvSimd.CompareGreaterThan(v2, blackLimit);
					if (ignoreWhitePixels)
						valid &= AdvSimd.CompareLessThan(v1, whiteLimit) & AdvSimd.CompareLessThan(v2, whiteLimit);
					diffAcc = AdvSimd.AddPairwiseWideningAndAdd(diffAcc, AdvSimd.AddPairwiseWidening(AdvSimd.AbsoluteDifference(v1, v2) & valid));
					countAcc = AdvSimd.AddPairwiseWideningAndAdd(countAcc, AdvSimd.AddPairwiseWidening(valid & one));
				}
				diff = Vector128.Sum(diffAcc);
				counter = Vector128.Sum(countAcc);
				SumValidPixels(img1, img2, i, ignoreBlackPixels, ignoreWhitePixels, ref diff, ref counter);
			}
			else
				SumValidPixels(img1, img2, 0, ignoreBlackPixels, ignoreWhitePixels, ref diff, ref counter);

			return (float)diff / counter / brightnessScalePerPixel;
		}

		// The scalar ignore-pixel compare, from pixel `start` on: adds each pixel both frames count
		// to the difference and the count.
		static void SumValidPixels(byte[] img1, byte[] img2, int start, bool ignoreBlackPixels, bool ignoreWhitePixels, ref long diff, ref long counter) {
			for (int i = start; i < img1.Length; i++) {
				bool isValid = true;
				if (ignoreBlackPixels)
					isValid = img1[i] > BlackPixelLimit && img2[i] > BlackPixelLimit;
				if (!isValid) continue;
				if (ignoreWhitePixels)
					isValid = img1[i] < WhitePixelLimit && img2[i] < WhitePixelLimit;
				if (!isValid) continue;
				diff += Math.Abs(img1[i] - img2[i]);
				counter++;
			}
		}
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static unsafe float PercentageDifference(byte[] img1, byte[] img2) {
			ThrowIfLengthMismatch(img1, img2);
			long diff = 0;
			if (Avx2.IsSupported) {
				// PSADBW emits each 8-byte SAD (≤ 8*255 = 2040) into its own 64-bit lane. Accumulate
				// those into a Vector256<long> so the running total can never overflow, whatever the
				// buffer size. A 16-bit accumulator wrapped once the per-lane sum passed 65535 — at
				// 32x32 = 1024 bytes that overflowed on the SSE2 path and reported wildly different
				// images as near-identical (#810); Int64 lanes remove the failure mode entirely.
				Vector256<long> acc = Vector256<long>.Zero;
				Span<Vector256<byte>> vImg1 = MemoryMarshal.Cast<byte, Vector256<byte>>(img1.AsSpan());
				Span<Vector256<byte>> vImg2 = MemoryMarshal.Cast<byte, Vector256<byte>>(img2.AsSpan());

				for (int i = 0; i < vImg1.Length; i++)
					acc = Avx2.Add(acc, Avx2.SumAbsoluteDifferences(vImg2[i], vImg1[i]).AsInt64());

				diff = acc.GetElement(0) + acc.GetElement(1) + acc.GetElement(2) + acc.GetElement(3);
			}
			else if (Sse2.IsSupported) {
				// Same overflow-proof Int64-lane accumulation as the AVX2 path (PSADBW puts two SAD
				// results in 64-bit lanes 0 and 1 here). The previous Vector128<ushort> accumulator
				// overflowed for dissimilar 1024-byte pairs and was the actual #810 bug.
				Vector128<long> acc = Vector128<long>.Zero;
				Span<Vector128<byte>> vImg1 = MemoryMarshal.Cast<byte, Vector128<byte>>(img1.AsSpan());
				Span<Vector128<byte>> vImg2 = MemoryMarshal.Cast<byte, Vector128<byte>>(img2.AsSpan());

				for (int i = 0; i < vImg1.Length; i++)
					acc = Sse2.Add(acc, Sse2.SumAbsoluteDifferences(vImg2[i], vImg1[i]).AsInt64());

				diff = acc.GetElement(0) + acc.GetElement(1);
			}
			else if (AdvSimd.IsSupported) {
				// ARM64 (NEON): UABD gives |a−b| per byte, then two pairwise widening adds fold
				// them into 32-bit lanes, overflow-proof like the x86 paths. Without this branch
				// ARM64 ran the scalar loop: 455 ns per 32×32 pair on a Snapdragon X2, and the
				// image compare phase calls this for every pair of images.
				Vector128<uint> acc = Vector128<uint>.Zero;
				ref byte r1 = ref MemoryMarshal.GetArrayDataReference(img1);
				ref byte r2 = ref MemoryMarshal.GetArrayDataReference(img2);
				int i = 0;
				for (; i <= img1.Length - 16; i += 16) {
					Vector128<byte> d = AdvSimd.AbsoluteDifference(Vector128.LoadUnsafe(ref r1, (nuint)i), Vector128.LoadUnsafe(ref r2, (nuint)i));
					acc = AdvSimd.AddPairwiseWideningAndAdd(acc, AdvSimd.AddPairwiseWidening(d));
				}
				diff = Vector128.Sum(acc);
				for (; i < img1.Length; i++)
					diff += Math.Abs(img1[i] - img2[i]);
			}
			else {
				for (int i = 0; i < img1.Length; i++)
					diff += Math.Abs(img1[i] - img2[i]);
			}
			return (float)diff / img1.Length / brightnessScalePerPixel;
		}

		/// <summary>
		/// The sum of absolute differences of two equal-length frames: the whole number
		/// <see cref="PercentageDifference"/> divides by the length and 256. It is a true metric (L1),
		/// which is what lets the compare index bound pairs by the triangle inequality.
		/// </summary>
		internal static int SumAbsoluteDifference(ReadOnlySpan<byte> img1, ReadOnlySpan<byte> img2) {
			if (img1.Length != img2.Length)
				throw new ArgumentException($"Gray frame length mismatch: {img1.Length} vs {img2.Length} bytes.");
			long diff = 0;
			int i = 0;
			if (Avx2.IsSupported) {
				Vector256<long> acc = Vector256<long>.Zero;
				for (; i <= img1.Length - 32; i += 32)
					acc = Avx2.Add(acc, Avx2.SumAbsoluteDifferences(Vector256.Create(img1.Slice(i, 32)), Vector256.Create(img2.Slice(i, 32))).AsInt64());
				diff = Vector256.Sum(acc);
			}
			else if (AdvSimd.IsSupported) {
				Vector128<uint> acc = Vector128<uint>.Zero;
				for (; i <= img1.Length - 16; i += 16) {
					Vector128<byte> d = AdvSimd.AbsoluteDifference(Vector128.Create(img1.Slice(i, 16)), Vector128.Create(img2.Slice(i, 16)));
					acc = AdvSimd.AddPairwiseWideningAndAdd(acc, AdvSimd.AddPairwiseWidening(d));
				}
				diff = Vector128.Sum(acc);
			}
			for (; i < img1.Length; i++)
				diff += Math.Abs(img1[i] - img2[i]);
			return checked((int)diff);
		}

		/// <summary>
		/// The frame the ignore-black/white compare can be bounded on: black pixels raised to the
		/// black limit, white ones lowered to the white limit. Where both frames' pixels count, the
		/// clamped frames differ exactly as much; where either is ignored they differ by at most
		/// <see cref="IgnoredPixelSpan"/>. Returns how many of the frame's pixels are ignored.
		/// </summary>
		internal static int ClampIgnoredPixels(ReadOnlySpan<byte> src, Span<byte> dst, bool ignoreBlackPixels, bool ignoreWhitePixels) {
			byte low = ignoreBlackPixels ? BlackPixelLimit : (byte)0;
			byte high = ignoreWhitePixels ? WhitePixelLimit : (byte)255;
			int ignored = 0;
			for (int i = 0; i < src.Length; i++) {
				byte v = src[i];
				if ((ignoreBlackPixels && v <= BlackPixelLimit) || (ignoreWhitePixels && v >= WhitePixelLimit))
					ignored++;
				dst[i] = v < low ? low : v > high ? high : v;
			}
			return ignored;
		}

		/// <summary>The most two clamped pixels can differ (see <see cref="ClampIgnoredPixels"/>).</summary>
		internal static int IgnoredPixelSpan(bool ignoreBlackPixels, bool ignoreWhitePixels) =>
			(ignoreWhitePixels ? WhitePixelLimit : 255) - (ignoreBlackPixels ? BlackPixelLimit : 0);

		/// <summary>
		/// The largest difference (0–255) between the two frames' cells. <see cref="PercentageDifference"/> averages a
		/// small local edit away: a signature or a changed line of text moves a few cells and leaves the average at 99.8%.
		/// </summary>
		public static int MaxCellDifference(byte[] img1, byte[] img2) {
			ThrowIfLengthMismatch(img1, img2);
			int max = 0;
			for (int i = 0; i < img1.Length; i++) {
				int d = Math.Abs(img1[i] - img2[i]);
				if (d > max) max = d;
			}
			return max;
		}

		/// <summary>
		/// Two <paramref name="side"/>×<paramref name="side"/> gray frames (side a multiple of 32), each softened by a
		/// 3×3 box against resampling noise, cut into a 32×32 grid of blocks: the largest block's mean per-pixel
		/// difference (0–255). Up close a blurred face or a changed line shows, where the 32×32 frame keeps only each
		/// block's average.
		/// </summary>
		public static double BlockDifference(byte[] img1, byte[] img2, int side) {
			ThrowIfLengthMismatch(img1, img2);
			if (img1.Length != side * side || side % Side != 0)
				throw new ArgumentException($"Expected {side}×{side} frames, a multiple of {Side} on a side.", nameof(side));
			int[] a = Box3(img1, side), b = Box3(img2, side);
			int block = side / Side;
			var sums = new long[Side * Side];
			for (int y = 0; y < side; y++) {
				int row = y / block * Side;
				for (int x = 0; x < side; x++)
					sums[row + x / block] += Math.Abs(a[y * side + x] - b[y * side + x]);
			}
			// Box3 keeps nine times the mean, so the block's sum is over 9 × block² values.
			long worst = 0;
			foreach (long s in sums) worst = Math.Max(worst, s);
			return worst / (9.0 * block * block);
		}

		/// <summary>
		/// How much a <paramref name="side"/>×<paramref name="side"/> gray frame (side a multiple of 32) varies within its own
		/// blocks, as <see cref="BlockDifference"/> softens and cuts it: the largest block's mean per-pixel distance (0–255)
		/// from that block's mean. Two frames whose block means agree (their 32×32 frames match) differ up close by at most
		/// both their textures together, block by block, however different they are: a picture with little of it (a plain
		/// wall, plaster, fog, a blank page) can't be told from another one like it.
		/// </summary>
		public static double BlockTexture(byte[] img, int side) {
			if (img.Length != side * side || side % Side != 0)
				throw new ArgumentException($"Expected a {side}×{side} frame, a multiple of {Side} on a side.", nameof(side));
			int[] a = Box3(img, side);
			int block = side / Side;
			var sums = new long[Side * Side];
			for (int y = 0; y < side; y++) {
				int row = y / block * Side;
				for (int x = 0; x < side; x++)
					sums[row + x / block] += a[y * side + x];
			}
			double pixels = block * block;
			var deviations = new double[Side * Side];
			for (int y = 0; y < side; y++) {
				int row = y / block * Side;
				for (int x = 0; x < side; x++) {
					int c = row + x / block;
					deviations[c] += Math.Abs(a[y * side + x] - sums[c] / pixels);
				}
			}
			double worst = 0;
			foreach (double d in deviations) worst = Math.Max(worst, d);
			return worst / (9.0 * pixels);
		}

		/// <summary>Each pixel's 3×3 sum (the edges repeat): separable, rows then columns.</summary>
		static int[] Box3(byte[] g, int n) {
			var rows = new int[g.Length];
			for (int y = 0; y < n; y++)
				for (int x = 0; x < n; x++) {
					int i = y * n + x;
					rows[i] = g[i] + g[x > 0 ? i - 1 : i] + g[x < n - 1 ? i + 1 : i];
				}
			var box = new int[g.Length];
			for (int y = 0; y < n; y++)
				for (int x = 0; x < n; x++) {
					int i = y * n + x;
					box[i] = rows[i] + rows[y > 0 ? i - n : i] + rows[y < n - 1 ? i + n : i];
				}
			return box;
		}

		static readonly byte[] shuffle16 =
		{
			15,14,13,12,11,10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 0
		};

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static byte[] FlipGrayScale(byte[] img) {
			Debug.Assert((int)Math.Sqrt(img.Length) * (int)Math.Sqrt(img.Length) == img.Length, "Invalid img.Length");

			int side = (int)Math.Sqrt(img.Length);
			byte[] dst = new byte[img.Length];

			if (Avx2.IsSupported && (side % 32) == 0) {
				// line by line: two 16-byte shuffles per 32-byte block + swap of halves
				var shuf = MemoryMarshal.Cast<byte, Vector128<byte>>(shuffle16.AsSpan())[0];

				for (int y = 0; y < side; y++) {
					int rowBase = y * side;

					for (int x = 0; x < side; x += 32) {
						int left = rowBase + x;
						int right = rowBase + (side - 32 - x);

						// read left[0..31] and right[0..31]
						var L_lo = Unsafe.ReadUnaligned<Vector128<byte>>(ref img[left + 0]);
						var L_hi = Unsafe.ReadUnaligned<Vector128<byte>>(ref img[left + 16]);
						var R_lo = Unsafe.ReadUnaligned<Vector128<byte>>(ref img[right + 0]);
						var R_hi = Unsafe.ReadUnaligned<Vector128<byte>>(ref img[right + 16]);

						// reverse 16B chunks
						var L_lo_rev = Ssse3.IsSupported ? Ssse3.Shuffle(L_lo, shuf) : SoftwareReverse16(L_lo);
						var L_hi_rev = Ssse3.IsSupported ? Ssse3.Shuffle(L_hi, shuf) : SoftwareReverse16(L_hi);
						var R_lo_rev = Ssse3.IsSupported ? Ssse3.Shuffle(R_lo, shuf) : SoftwareReverse16(R_lo);
						var R_hi_rev = Ssse3.IsSupported ? Ssse3.Shuffle(R_hi, shuf) : SoftwareReverse16(R_hi);

						// swap positions (mirror)
						Unsafe.WriteUnaligned(ref dst[right + 16], L_lo_rev);
						Unsafe.WriteUnaligned(ref dst[right + 0], L_hi_rev);
						Unsafe.WriteUnaligned(ref dst[left + 16], R_lo_rev);
						Unsafe.WriteUnaligned(ref dst[left + 0], R_hi_rev);
					}
				}
				return dst;
			}

			// fallback
			for (int y = 0; y < side; y++) {
				int baseIdx = y * side;
				Array.Copy(img, baseIdx, dst, baseIdx, side);
				Array.Reverse(dst, baseIdx, side);
			}
			return dst;

			// --- local helper for non-SSSE3 reverse16 ---
			static Vector128<byte> SoftwareReverse16(Vector128<byte> v) {
				Span<byte> t = stackalloc byte[16];
				Unsafe.WriteUnaligned(ref t[0], v);
				t.Reverse();
				return Unsafe.ReadUnaligned<Vector128<byte>>(ref t[0]);
			}
		}
	}
}
