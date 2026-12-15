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
// ONE FILE, TWO COMPILERS. hei.exe builds it, for the measure (no elevation needed). And the Dev Drives job's
// script (compact.ps1) hands the same file to Windows PowerShell's Add-Type at a restart, where it runs as SYSTEM:
// that compiler is C# 5. So: no $"", no ?., no => members, no nameof, no "when" on a catch, no out var, no tuples,
// no records, no property initializers, no LINQ. HEI.Agent.Tests compiles it with Add-Type to keep it so.
#pragma warning disable 1591, 8600, 8601, 8602, 8603, 8604, 8618, 8625

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace HeiVhd {
	/// <summary>One volume on an attached virtual disk.</summary>
	public sealed class Volume {
		/// <summary>"\\?\Volume{…}\": what stays the same when the disk is detached and attached again.</summary>
		public string Guid;
		/// <summary>Where it's mounted: "E:\", a folder; none for a volume with no letter.</summary>
		public List<string> Paths = new List<string>();
		public string Label = "";
		public string FileSystem = "";
		public long TotalBytes;
		public long FreeBytes;
		/// <summary>Windows gave its size and free space (a volume it can't read, or one with no file system, doesn't).</summary>
		public bool Known;
		/// <summary>A Dev Drive, as Windows marks it; else ReFS stands for one (Windows 11 makes ReFS volumes only as Dev Drives).</summary>
		public bool DevDrive;
		public bool ReadOnly;

		public long UsedBytes { get { return Known ? Math.Max(0, TotalBytes - FreeBytes) : TotalBytes; } }
	}

	/// <summary>A virtual disk attached on this PC: a VHD or VHDX file on another drive, and the volumes on it.</summary>
	public sealed class Disk {
		/// <summary>"C:\Dev Data.vhdx" (with the host volume's GUID path in place of "C:\" when the host has no letter).</summary>
		public string File;
		/// <summary>"vhdx" or "vhd".</summary>
		public string Format;
		/// <summary>The volume the file is on: "\\?\Volume{…}\".</summary>
		public string HostVolume;
		/// <summary>The host's first mount point, "C:\"; its GUID path when it has none.</summary>
		public string Host;
		/// <summary>"\\.\PHYSICALDRIVE1".</summary>
		public string Device;
		/// <summary>The file's size on disk now.</summary>
		public long FileBytes;
		/// <summary>The disk's own size: as big as the file can grow. 0 when Windows didn't say.</summary>
		public long MaxBytes;
		public long HostTotalBytes;
		public long HostFreeBytes;
		/// <summary>The dependency flags Windows gave (DEPENDENT_DISK_FLAG).</summary>
		public uint Flags;
		/// <summary>Expandable (dynamic): its file grows as it fills, and a compaction can shrink it again.</summary>
		public bool Expandable;
		/// <summary>Windows boots from it, or from a disk inside it: never detached.</summary>
		public bool System;
		public List<Volume> Volumes = new List<Volume>();

		/// <summary>What its volumes hold, all of them together.</summary>
		public long UsedBytes {
			get { long used = 0; foreach (Volume v in Volumes) used += v.UsedBytes; return used; }
		}

		/// <summary>Every volume's size and free space is known: else the slack isn't.</summary>
		public bool Measured {
			get { foreach (Volume v in Volumes) if (!v.Known) return false; return Volumes.Count > 0 && FileBytes > 0; }
		}

		/// <summary>How much more the file holds than the volumes in it use: what a compaction could give back were the volumes' data packed tight.</summary>
		public long SlackBytes { get { return Measured ? Math.Max(0, FileBytes - UsedBytes) : 0; } }

		/// <summary>Which of the file's blocks hold data (<see cref="Disks.MeasureBlocks"/>, as administrator): null until measured.</summary>
		public Blocks Blocks;

		/// <summary>What a compaction can really give back: the file's blocks holding no data, once measured (never more than the slack); 0 until then.</summary>
		public long WinBytes { get { return Blocks != null ? Math.Min(Blocks.FreeBytes, SlackBytes) : 0; } }

		/// <summary>How much more the file can still grow.</summary>
		public long GrowBytes { get { return MaxBytes > 0 ? Math.Max(0, MaxBytes - FileBytes) : 0; } }

		/// <summary>How much more it can grow than its host drive has free: space its volumes show that isn't really there.</summary>
		public long BeyondHostBytes { get { return Math.Max(0, GrowBytes - HostFreeBytes); } }
	}

	/// <summary>The attached virtual disks, as any process can see them: no elevation, nothing opened but handles that read nothing.</summary>
	public static class Disks {
		public const uint FlagDifferencing = 0x1, FlagFullyAllocated = 0x2, FlagReadOnly = 0x4, FlagRemote = 0x8,
			FlagSystemVolume = 0x10, FlagSystemVolumeParent = 0x20, FlagPermanent = 0x400;
		const int DeviceVhd = 2, DeviceVhdx = 3;

		/// <summary>Every VHD and VHDX attached, fixed or expandable, with its volumes. Network-hosted ones are left out.</summary>
		public static List<Disk> Attached() {
			var byFile = new Dictionary<string, Disk>(StringComparer.OrdinalIgnoreCase);
			var order = new List<Disk>();
			foreach (string guid in Native.Volumes()) {
				Dependency dep = Native.DependencyOf(guid);
				if (dep == null || (dep.DeviceId != DeviceVhd && dep.DeviceId != DeviceVhdx) || (dep.Flags & FlagRemote) != 0) continue;
				string hostVolume = Native.WithSlash(dep.HostVolume);
				string host = Native.FirstPath(hostVolume);
				if (host == null) host = hostVolume;
				string file = host.TrimEnd('\\') + "\\" + dep.RelativePath.TrimStart('\\');
				Disk disk;
				if (!byFile.TryGetValue(file, out disk)) {
					disk = new Disk();
					disk.File = file;
					disk.Format = dep.DeviceId == DeviceVhdx ? "vhdx" : "vhd";
					disk.HostVolume = hostVolume;
					disk.Host = host;
					disk.Device = dep.Device;
					disk.Flags = dep.Flags;
					disk.Expandable = (dep.Flags & (FlagFullyAllocated | FlagDifferencing)) == 0 && !dep.Ancestors;
					disk.System = (dep.Flags & (FlagSystemVolume | FlagSystemVolumeParent)) != 0;
					disk.FileBytes = Native.SizeOnDisk(file);
					disk.MaxBytes = Native.DiskSize(dep.Device);
					long total, free;
					if (Native.Space(hostVolume, out total, out free)) { disk.HostTotalBytes = total; disk.HostFreeBytes = free; }
					byFile[file] = disk;
					order.Add(disk);
				}
				disk.Volumes.Add(Native.VolumeAt(guid));
			}
			return order;
		}

		/// <summary>
		/// Measures which of a disk's blocks hold data (<see cref="Disk.Blocks"/>): its file's block size, and each volume's
		/// clusters in use (the file system's own map of them, FSCTL_GET_VOLUME_BITMAP) laid on the blocks from where its
		/// partition starts. Reads that map and nothing else, writes nothing, locks nothing. Needs administrator rights
		/// (SYSTEM in the job): a volume's map is read through a handle that reads. False, with <paramref name="error"/>
		/// set (the Win32 error of what failed, -1 for an answer that didn't add up), when any volume's map can't be read:
		/// <see cref="Disk.Blocks"/> stays as it was then.
		/// </summary>
		public static bool MeasureBlocks(Disk disk, out int error) {
			long virtualBytes, blockBytes;
			error = VirtualDiskFile.Size(disk.File, out virtualBytes, out blockBytes);
			if (error != 0) return false;
			if (blockBytes <= 0 || virtualBytes <= 0 || disk.Volumes.Count == 0) { error = -1; return false; }
			long count = (virtualBytes + blockBytes - 1) / blockBytes;
			if (count > int.MaxValue) { error = -1; return false; }
			var data = new bool[count];
			// The partition table: the disk's first block, and its last (GPT's copy, at the disk's end).
			data[0] = true;
			data[count - 1] = true;
			foreach (Volume v in disk.Volumes) {
				error = Native.MarkUsedBlocks(v.Guid, blockBytes, data);
				if (error != 0) return false;
			}
			var b = new Blocks();
			b.BlockBytes = blockBytes;
			b.DiskBlocks = count;
			foreach (bool used in data) if (used) b.DataBlocks++;
			b.FileBytes = disk.FileBytes;
			b.HeaderBytes = string.Equals(disk.Format, "vhd", StringComparison.OrdinalIgnoreCase) ? VhdHeaderBytes : VhdxHeaderBytes;
			// Which blocks the file holds, as the disk says: then exactly those holding no data, not the file's size less
			// the blocks holding data (a file system leaves some of what it has allocated unwritten: ReFS, about a gigabyte).
			int heldError;
			bool[] held = Native.HeldBlocks(disk.Device, virtualBytes, blockBytes, out heldError);
			if (held != null) {
				b.HeldBlocks = 0;
				for (long i = 0; i < count; i++) {
					bool h = i < held.LongLength && held[i];
					if (h) b.HeldBlocks++;
					if (h && !data[i]) b.FreeBlocks++;
					if (!h && data[i]) b.DataUnheld++;
				}
			}
			disk.Blocks = b;
			return true;
		}

		/// <summary>
		/// What a file holds besides its blocks, at most: a VHDX's headers, log, block table and metadata take a few
		/// megabytes (here, 4 MB for 75 to 150 GB disks); a VHD's footer, header and block table, less.
		/// </summary>
		public const long VhdxHeaderBytes = 8L << 20, VhdHeaderBytes = 2L << 20;
	}

	/// <summary>
	/// A virtual disk's file, block by block. The file holds its disk in blocks (32 MB for a Dev Drive's VHDX), and a
	/// compaction can give back only a block that holds no data at all: one cluster in use keeps its whole block. A file
	/// system spreads what it writes (ReFS more than most), so a drive using half its file may have data in nearly every
	/// block, and a compaction then gives back next to nothing of "the file minus what's used".
	/// </summary>
	public sealed class Blocks {
		/// <summary>The size of the file's blocks.</summary>
		public long BlockBytes;
		/// <summary>The blocks the whole disk has, as big as it can grow.</summary>
		public long DiskBlocks;
		/// <summary>The blocks holding data: a cluster a volume uses, or the partition table.</summary>
		public long DataBlocks;
		/// <summary>The file's size when measured.</summary>
		public long FileBytes;
		/// <summary>What the file holds besides its blocks: its headers, log, block table and metadata.</summary>
		public long HeaderBytes;
		/// <summary>The blocks the file holds, as the disk says (DeviceDsmAction_Allocation); -1 when it wouldn't say.</summary>
		public long HeldBlocks = -1;
		/// <summary>The blocks the file holds that hold no data (when <see cref="HeldBlocks"/> is known).</summary>
		public long FreeBlocks;
		/// <summary>Blocks holding data the file doesn't hold: space a file system allocated and never wrote.</summary>
		public long DataUnheld;

		public long DataBytes { get { return DataBlocks * BlockBytes; } }

		/// <summary>
		/// What a compaction can give back, once those blocks are trimmed: the blocks the file holds that hold no data (no
		/// more than the file beyond the blocks it keeps: a block it holds may take less than its size in the file); when
		/// the disk won't say which it holds, the file's whole blocks beyond those holding data and its headers.
		/// </summary>
		public long FreeBytes {
			get {
				if (BlockBytes <= 0) return 0;
				if (HeldBlocks >= 0) return Math.Max(0, Math.Min(FreeBlocks * BlockBytes, FileBytes - (HeldBlocks - FreeBlocks) * BlockBytes));
				long free = FileBytes - HeaderBytes - DataBytes;
				return free <= 0 ? 0 : free / BlockBytes * BlockBytes;
			}
		}

		/// <summary>
		/// The volume's clusters lie on the disk where its map says, so a block its free space covers can be trimmed
		/// through the disk: the disk holds nearly every block holding data (a file system lays out some space it never
		/// writes, ReFS about a gigabyte). Were the map's clusters not where they are on the disk, many would differ.
		/// </summary>
		public bool Mapped { get { return HeldBlocks >= 0 && DataUnheld <= Math.Max(64, DataBlocks / 10); } }
	}

	/// <summary>What GetStorageDependencyInformation said a volume rests on.</summary>
	public sealed class Dependency {
		public int DeviceId;
		public uint Flags;
		public string Device;
		public string HostVolume;
		public string RelativePath;
		/// <summary>A parent in its chain too: a differencing disk.</summary>
		public bool Ancestors;
	}

	/// <summary>A session someone signed in to (or is signing in to) on this PC.</summary>
	public sealed class Session {
		public int Id;
		public string User;
		public int State;
	}

	/// <summary>Windows' own calls, and nothing else.</summary>
	public static class Native {
		const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, ShareRead = 1, ShareWrite = 2, OpenExisting = 3;
		const int IoctlDiskGeometryEx = 0x000700A0, FsctlLockVolume = 0x00090018, FsctlUnlockVolume = 0x0009001C, FsctlDismountVolume = 0x00090020;
		const int FsctlQueryPersistentVolumeState = 0x0009023C, PersistentVolumeStateDevVolume = 0x00002000;
		const uint FileReadOnlyVolume = 0x00080000;

		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		static extern IntPtr FindFirstVolumeW(StringBuilder name, int length);
		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		static extern bool FindNextVolumeW(IntPtr find, StringBuilder name, int length);
		[DllImport("kernel32.dll", SetLastError = true)]
		static extern bool FindVolumeClose(IntPtr find);
		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		static extern bool GetVolumePathNamesForVolumeNameW(string volume, char[] names, int length, out int needed);
		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		static extern bool GetVolumeInformationW(string root, StringBuilder label, int labelLength, out uint serial, out uint maxComponent, out uint flags, StringBuilder fileSystem, int fileSystemLength);
		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		static extern bool GetDiskFreeSpaceExW(string directory, out ulong freeToCaller, out ulong total, out ulong totalFree);
		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		static extern uint GetCompressedFileSizeW(string file, out uint high);
		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
		[DllImport("kernel32.dll", SetLastError = true)]
		static extern bool DeviceIoControl(SafeFileHandle device, int code, IntPtr input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);
		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		static extern bool SetVolumeMountPointW(string mountPoint, string volume);
		[DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
		static extern int GetStorageDependencyInformation(SafeFileHandle handle, int flags, int size, IntPtr info, out int used);

		/// <summary>"\\?\Volume{…}\" for every volume Windows has.</summary>
		public static List<string> Volumes() {
			var all = new List<string>();
			var name = new StringBuilder(64);
			IntPtr find = FindFirstVolumeW(name, name.Capacity);
			if (find == new IntPtr(-1)) return all;
			try {
				do { all.Add(name.ToString()); name.Length = 0; } while (FindNextVolumeW(find, name, name.Capacity));
			}
			finally { FindVolumeClose(find); }
			return all;
		}

		public static string WithSlash(string path) { return path.EndsWith("\\") ? path : path + "\\"; }
		static string NoSlash(string path) { return path.TrimEnd('\\'); }

		/// <summary>Where a volume is mounted ("E:\", folders), drive letters first.</summary>
		public static List<string> PathsOf(string guid) {
			var paths = new List<string>();
			char[] buffer = new char[1024];
			int needed;
			if (!GetVolumePathNamesForVolumeNameW(WithSlash(guid), buffer, buffer.Length, out needed)) {
				if (needed <= buffer.Length) return paths;
				buffer = new char[needed];
				if (!GetVolumePathNamesForVolumeNameW(WithSlash(guid), buffer, buffer.Length, out needed)) return paths;
			}
			foreach (string p in new string(buffer).Split('\0')) if (p.Length > 0) paths.Add(p);
			paths.Sort(delegate (string a, string b) {
				bool la = a.Length == 3, lb = b.Length == 3;
				return la == lb ? string.Compare(a, b, StringComparison.OrdinalIgnoreCase) : la ? -1 : 1;
			});
			return paths;
		}

		public static string FirstPath(string guid) {
			List<string> paths = PathsOf(guid);
			return paths.Count > 0 ? paths[0] : null;
		}

		/// <summary>Size and free space of a volume (its GUID path or a mount point); false when Windows won't say.</summary>
		public static bool Space(string root, out long total, out long free) {
			ulong caller, t, f;
			total = 0; free = 0;
			if (!GetDiskFreeSpaceExW(WithSlash(root), out caller, out t, out f)) return false;
			total = (long)t; free = (long)f;
			return true;
		}

		/// <summary>The volume's label, file system, size and free space, and where it's mounted.</summary>
		public static Volume VolumeAt(string guid) {
			var v = new Volume();
			v.Guid = WithSlash(guid);
			v.Paths = PathsOf(guid);
			var label = new StringBuilder(261);
			var fs = new StringBuilder(261);
			uint serial, max, flags;
			if (GetVolumeInformationW(v.Guid, label, label.Capacity, out serial, out max, out flags, fs, fs.Capacity)) {
				v.Label = label.ToString();
				v.FileSystem = fs.ToString();
				v.ReadOnly = (flags & FileReadOnlyVolume) != 0;
			}
			long total, free;
			if (Space(v.Guid, out total, out free)) { v.TotalBytes = total; v.FreeBytes = free; v.Known = true; }
			v.DevDrive = IsDevDrive(v.Guid) || string.Equals(v.FileSystem, "ReFS", StringComparison.OrdinalIgnoreCase);
			return v;
		}

		/// <summary>Windows marks the volume as a Dev Drive (false too when it won't say).</summary>
		static bool IsDevDrive(string guid) {
			using (SafeFileHandle h = CreateFileW(WithSlash(guid), 0, ShareRead | ShareWrite, IntPtr.Zero, OpenExisting, 0x02000000 /* backup semantics: the root folder */, IntPtr.Zero)) {
				if (h.IsInvalid) return false;
				// FILE_FS_PERSISTENT_VOLUME_INFORMATION: VolumeFlags, FlagMask, Version, Reserved.
				IntPtr buf = Marshal.AllocHGlobal(16);
				try {
					Marshal.WriteInt32(buf, 0, 0);
					Marshal.WriteInt32(buf, 4, PersistentVolumeStateDevVolume);
					Marshal.WriteInt32(buf, 8, 1);
					Marshal.WriteInt32(buf, 12, 0);
					int returned;
					if (!DeviceIoControl(h, FsctlQueryPersistentVolumeState, buf, 16, buf, 16, out returned, IntPtr.Zero)) return false;
					return (Marshal.ReadInt32(buf, 0) & PersistentVolumeStateDevVolume) != 0;
				}
				finally { Marshal.FreeHGlobal(buf); }
			}
		}

		/// <summary>The virtual disk a volume rests on; null for one that isn't on a virtual disk, or when Windows won't say.</summary>
		public static Dependency DependencyOf(string guid) {
			// A handle that reads and writes nothing: any user may open one.
			using (SafeFileHandle h = CreateFileW(NoSlash(guid), 0, ShareRead | ShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero)) {
				if (h.IsInvalid) return null;
				int size = 4096;
				for (int attempt = 0; attempt < 3; attempt++) {
					IntPtr buf = Marshal.AllocHGlobal(size);
					try {
						for (int i = 0; i < size; i += 4) Marshal.WriteInt32(buf, i, 0);
						Marshal.WriteInt32(buf, 0, 2); // STORAGE_DEPENDENCY_INFO_VERSION_2
						int used;
						int rc = GetStorageDependencyInformation(h, 1 /* GET_STORAGE_DEPENDENCY_FLAG_HOST_VOLUMES */, size, buf, out used);
						if (rc == 122 /* ERROR_INSUFFICIENT_BUFFER */ && used > size) { size = used; continue; }
						if (rc != 0) return null;
						int entries = Marshal.ReadInt32(buf, 4);
						if (entries < 1) return null;
						// STORAGE_DEPENDENCY_INFO_TYPE_2: DependencyTypeFlags, ProviderSpecificFlags, VirtualStorageType (DeviceId and
						// VendorId), AncestorLevel, then four strings. The first entry is the disk the volume is on.
						int stride = 32 + 4 * IntPtr.Size;
						var dep = new Dependency();
						for (int e = 0; e < entries; e++) {
							int at = 8 + e * stride;
							int level = Marshal.ReadInt32(buf, at + 28);
							if (e == 0) {
								dep.Flags = (uint)Marshal.ReadInt32(buf, at);
								dep.DeviceId = Marshal.ReadInt32(buf, at + 8);
								dep.Device = Text(buf, at + 32);
								dep.HostVolume = Text(buf, at + 32 + IntPtr.Size);
								dep.RelativePath = Text(buf, at + 32 + 3 * IntPtr.Size);
							}
							else if (level > 0) dep.Ancestors = true;
						}
						if (string.IsNullOrEmpty(dep.HostVolume) || string.IsNullOrEmpty(dep.RelativePath)) return null;
						return dep;
					}
					finally { Marshal.FreeHGlobal(buf); }
				}
				return null;
			}
		}

		static string Text(IntPtr buf, int at) {
			IntPtr p = Marshal.ReadIntPtr(buf, at);
			return p == IntPtr.Zero ? null : Marshal.PtrToStringUni(p);
		}

		/// <summary>The file's size on disk (what it takes of its drive); 0 when Windows won't say.</summary>
		public static long SizeOnDisk(string file) {
			uint high;
			uint low = GetCompressedFileSizeW(file, out high);
			if (low == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) {
				try { return new FileInfo(file).Length; }
				catch (IOException) { return 0; }
				catch (UnauthorizedAccessException) { return 0; }
			}
			return ((long)high << 32) | low;
		}

		/// <summary>A disk's size, asked with a handle that reads nothing (no elevation); 0 when Windows won't say.</summary>
		public static long DiskSize(string device) {
			if (string.IsNullOrEmpty(device)) return 0;
			using (SafeFileHandle h = CreateFileW(device, 0, ShareRead | ShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero)) {
				if (h.IsInvalid) return 0;
				IntPtr buf = Marshal.AllocHGlobal(256);
				try {
					int returned;
					if (!DeviceIoControl(h, IoctlDiskGeometryEx, IntPtr.Zero, 0, buf, 256, out returned, IntPtr.Zero) || returned < 32) return 0;
					return Marshal.ReadInt64(buf, 24); // DISK_GEOMETRY_EX.DiskSize, after the 24-byte DISK_GEOMETRY
				}
				finally { Marshal.FreeHGlobal(buf); }
			}
		}

		/// <summary>
		/// Locks a volume for this process alone: only when nothing else has a file open on it, and from then on nothing
		/// but this handle reads or writes it. Null when something has (or Windows refused): the caller leaves that disk
		/// alone. Disposing the handle lets the volume go.
		/// </summary>
		public static SafeFileHandle Lock(string guid) {
			SafeFileHandle h = CreateFileW(NoSlash(guid), GenericRead | GenericWrite, ShareRead | ShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
			if (h.IsInvalid) return null;
			int returned;
			if (!DeviceIoControl(h, FsctlLockVolume, IntPtr.Zero, 0, IntPtr.Zero, 0, out returned, IntPtr.Zero)) { h.Dispose(); return null; }
			return h;
		}

		/// <summary>Dismounts a volume this process has locked (<see cref="Lock"/>); false when Windows refused.</summary>
		public static bool Dismount(SafeFileHandle locked) {
			int returned;
			return DeviceIoControl(locked, FsctlDismountVolume, IntPtr.Zero, 0, IntPtr.Zero, 0, out returned, IntPtr.Zero);
		}

		public static bool Unlock(SafeFileHandle locked) {
			int returned;
			return DeviceIoControl(locked, FsctlUnlockVolume, IntPtr.Zero, 0, IntPtr.Zero, 0, out returned, IntPtr.Zero);
		}

		/// <summary>A handle to a volume that reads (mounting its file system, if it isn't); invalid when Windows refused.</summary>
		public static SafeFileHandle OpenToRead(string guid) {
			return CreateFileW(NoSlash(guid), GenericRead, ShareRead | ShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
		}

		[DllImport("kernel32.dll", SetLastError = true)]
		static extern bool FlushFileBuffers(SafeFileHandle file);

		/// <summary>
		/// Has the volume's file system write out everything it holds (ReFS: a checkpoint). ReFS reuses, and trims, what a
		/// deleted file held only from its next checkpoint on. The Win32 error, 0 when it worked.
		/// </summary>
		public static int Flush(string guid) {
			using (SafeFileHandle h = CreateFileW(NoSlash(guid), GenericRead | GenericWrite, ShareRead | ShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero)) {
				if (h.IsInvalid) return Marshal.GetLastWin32Error();
				return FlushFileBuffers(h) ? 0 : Marshal.GetLastWin32Error();
			}
		}

		/// <summary>Locks and dismounts (<see cref="Lock"/>, <see cref="Dismount"/>); null when either was refused.</summary>
		public static SafeFileHandle LockAndDismount(string guid) {
			SafeFileHandle h = Lock(guid);
			if (h == null) return null;
			if (!Dismount(h)) {
				int returned;
				DeviceIoControl(h, FsctlUnlockVolume, IntPtr.Zero, 0, IntPtr.Zero, 0, out returned, IntPtr.Zero);
				h.Dispose();
				return null;
			}
			return h;
		}

		// ---------------------------------------------------------------- trimming the free space, through the file system

		const int FsctlFileLevelTrim = 0x00098208;
		const uint CreateNew = 1, FileAttributeHidden = 0x2, FileAttributeTemporary = 0x100, FileFlagDeleteOnClose = 0x04000000;

		[DllImport("kernel32.dll", SetLastError = true)]
		static extern bool SetFilePointerEx(SafeFileHandle file, long distance, IntPtr newPosition, int method);
		[DllImport("kernel32.dll", SetLastError = true)]
		static extern bool SetEndOfFile(SafeFileHandle file);
		[DllImport("kernel32.dll", SetLastError = true)]
		static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, IntPtr info, int size);

		/// <summary>The trim's file name: in the volume's root, gone when its handle closes (even should the job stop).</summary>
		public const string TrimFilePrefix = "heiward-trim-";

		/// <summary>
		/// Has the file system tell the disk that the volume's free space holds nothing, in large runs: a file takes the
		/// free space (allocated, never written: the virtual disk doesn't grow), the file system trims that file's whole
		/// range (FSCTL_FILE_LEVEL_TRIM, its clusters and no others), and the file goes. Returns the bytes trimmed (0 when
		/// the file system can't: the caller goes on without), and <paramref name="error"/> the Win32 error of the step that
		/// stopped it. A virtual disk lets go only of the blocks a single trim covers whole, and ReFS's trims don't (on a
		/// Dev Drive it let go of 2 of 29 such blocks): see the overload that trims the blocks themselves.
		/// </summary>
		public static long TrimFreeSpace(string root, long keepBytes, out int error) {
			long blocks;
			return TrimFreeSpace(root, keepBytes, 0, out blocks, out error);
		}

		/// <summary>
		/// Has the disk let go of the blocks of <paramref name="blockBytes"/> (its file's) that the volume's free space
		/// covers whole. A file takes the free space (allocated, never written: the virtual disk doesn't grow), so nothing
		/// else can have those clusters meanwhile; the blocks its clusters cover whole are trimmed through the volume, a
		/// block a range, without the file system (whose own trims a virtual disk can't take whole blocks from: ReFS trims
		/// in pieces at its 64 MB bands, which a Dev Drive's partition, 16 MB in, lays across half its 32 MB blocks); and
		/// the file goes, unread. <paramref name="keepBytes"/> stay free throughout. Returns the bytes the file took (0 when
		/// nothing was trimmed: the caller goes on without), <paramref name="blocks"/> the blocks trimmed whole (-1 when that
		/// couldn't be done: the file system's own trim is used instead), and <paramref name="error"/> the Win32 error of the
		/// step that stopped either. <paramref name="blockBytes"/> 0: the file system's trim alone.
		/// </summary>
		public static long TrimFreeSpace(string root, long keepBytes, long blockBytes, out long blocks, out int error) {
			error = 0;
			blocks = -1;
			long total, free;
			if (!Space(root, out total, out free)) { error = Marshal.GetLastWin32Error(); return 0; }
			long size = (free - Math.Max(keepBytes, free / 50)) & ~((1L << 20) - 1);
			if (size < (64L << 20)) return 0;
			string path = WithSlash(root) + TrimFilePrefix + System.Guid.NewGuid().ToString("N") + ".tmp";
			// Windows lets a file's valid data be moved (below) only on a handle opened while this privilege is on.
			EnablePrivilege("SeManageVolumePrivilege");
			using (SafeFileHandle h = CreateFileW(path, GenericRead | GenericWrite, 0, IntPtr.Zero, CreateNew, FileAttributeHidden | FileAttributeTemporary | FileFlagDeleteOnClose, IntPtr.Zero)) {
				if (h.IsInvalid) { error = Marshal.GetLastWin32Error(); return 0; }
				// Allocated, not written: a smaller size when the file system wants more room than it said.
				bool sized = false;
				for (int attempt = 0; attempt < 6 && size >= (64L << 20); attempt++) {
					if (SetFilePointerEx(h, size, IntPtr.Zero, 0) && SetEndOfFile(h)) { sized = true; break; }
					error = Marshal.GetLastWin32Error();
					size = (size / 10 * 9) & ~((1L << 20) - 1);
				}
				if (!sized) return 0;
				error = 0;
				long allocated = AllocationOf(h);
				if (allocated <= 0) return 0;
				long length = Math.Min(size, allocated);
				// Its clusters count as written from here: its valid data is moved to its end, without writing (and without
				// reading: the file goes unread, and is gone when closed).
				if (!SetFileValidData(h, length)) { error = Marshal.GetLastWin32Error(); return 0; }
				if (blockBytes > 0) {
					blocks = TrimWholeBlocks(h, root, blockBytes, out error);
					if (blocks >= 0) return length;
				}
				// The file system trims only what the file holds as written. One range a gigabyte at a time, all in one call.
				const long Chunk = 1L << 30;
				int ranges = (int)((length + Chunk - 1) / Chunk);
				int inputSize = 8 + 16 * ranges;
				IntPtr input = Marshal.AllocHGlobal(inputSize);
				IntPtr output = Marshal.AllocHGlobal(8);
				try {
					Marshal.WriteInt32(input, 0, 0);
					Marshal.WriteInt32(input, 4, ranges);
					for (int i = 0; i < ranges; i++) {
						long offset = i * Chunk;
						Marshal.WriteInt64(input, 8 + 16 * i, offset);
						Marshal.WriteInt64(input, 16 + 16 * i, Math.Min(Chunk, length - offset));
					}
					int returned;
					if (!DeviceIoControl(h, FsctlFileLevelTrim, input, inputSize, output, 8, out returned, IntPtr.Zero)) { error = Marshal.GetLastWin32Error(); return 0; }
					return length;
				}
				finally { Marshal.FreeHGlobal(input); Marshal.FreeHGlobal(output); }
			}
		}

		const int FsctlGetRetrievalPointers = 0x00090073, ErrorHandleEof = 38;
		const int IoctlStorageManageDataSetAttributes = 0x002D9404;
		const uint DsmTrim = 0x00000001, DsmAllocation = 0x80000005;

		/// <summary>
		/// Trims, through the volume, the blocks <paramref name="file"/>'s clusters cover whole: the file holds them, so
		/// nothing else on the volume can. The blocks trimmed; -1, with <paramref name="error"/>, when it couldn't be done.
		/// </summary>
		static long TrimWholeBlocks(SafeFileHandle file, string root, long blockBytes, out int error) {
			error = 0;
			uint sectorsPerCluster, bytesPerSector, freeClusters, totalClusters;
			if (!GetDiskFreeSpaceW(WithSlash(root), out sectorsPerCluster, out bytesPerSector, out freeClusters, out totalClusters)) { error = Marshal.GetLastWin32Error(); return -1; }
			long clusterBytes = (long)sectorsPerCluster * bytesPerSector;
			if (clusterBytes <= 0 || blockBytes % clusterBytes != 0) { error = -1; return -1; }
			using (SafeFileHandle volume = CreateFileW(NoSlash(root), GenericRead | GenericWrite, ShareRead | ShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero)) {
				if (volume.IsInvalid) { error = Marshal.GetLastWin32Error(); return -1; }
				long offset = PartitionOffset(volume, out error);
				if (offset < 0) return -1;
				List<long[]> runs = Extents(file, clusterBytes, out error);
				if (runs == null) return -1;
				// Where the volume's clusters lie on its disk: the blocks are the disk's, the trim's ranges the volume's.
				var starts = new List<long>();
				foreach (long[] r in WholeBlocks(runs, offset, blockBytes)) for (long b = r[0]; b < r[1]; b++) starts.Add(b * blockBytes - offset);
				error = Dsm(volume, DsmTrim, starts, blockBytes);
				return error == 0 ? starts.Count : -1;
			}
		}

		/// <summary>A partition's offset on its disk, through a handle to its volume; -1 with <paramref name="error"/>.</summary>
		static long PartitionOffset(SafeFileHandle volume, out int error) {
			error = 0;
			IntPtr part = Marshal.AllocHGlobal(256);
			try {
				int returned;
				// PARTITION_INFORMATION_EX: PartitionStyle, then StartingOffset, PartitionLength.
				if (!DeviceIoControl(volume, IoctlDiskPartitionInfoEx, IntPtr.Zero, 0, part, 256, out returned, IntPtr.Zero)) { error = Marshal.GetLastWin32Error(); return -1; }
				long offset = Marshal.ReadInt64(part, 8);
				if (offset < 0) error = -1;
				return offset;
			}
			finally { Marshal.FreeHGlobal(part); }
		}

		/// <summary>A file's clusters on its volume, as runs of bytes from the volume's start, in order and joined where they touch.</summary>
		static List<long[]> Extents(SafeFileHandle file, long clusterBytes, out int error) {
			error = 0;
			var runs = new List<long[]>();
			const int Size = 1 << 16;
			IntPtr input = Marshal.AllocHGlobal(8), output = Marshal.AllocHGlobal(Size);
			try {
				long vcn = 0;
				while (true) {
					Marshal.WriteInt64(input, 0, vcn);
					int returned;
					bool ok = DeviceIoControl(file, FsctlGetRetrievalPointers, input, 8, output, Size, out returned, IntPtr.Zero);
					int e = ok ? 0 : Marshal.GetLastWin32Error();
					if (e == ErrorHandleEof) break;
					if (!ok && e != ErrorMoreData) { error = e; return null; }
					// RETRIEVAL_POINTERS_BUFFER: ExtentCount, StartingVcn, then { NextVcn, Lcn } each.
					int count = Marshal.ReadInt32(output, 0);
					long prev = Marshal.ReadInt64(output, 8);
					for (int i = 0; i < count; i++) {
						long next = Marshal.ReadInt64(output, 16 + 16 * i), lcn = Marshal.ReadInt64(output, 24 + 16 * i);
						if (lcn >= 0 && next > prev) runs.Add(new long[] { lcn * clusterBytes, (lcn + next - prev) * clusterBytes });
						prev = next;
					}
					if (ok || count == 0) break;
					vcn = prev;
				}
			}
			finally { Marshal.FreeHGlobal(input); Marshal.FreeHGlobal(output); }
			return Join(runs);
		}

		/// <summary>Runs of bytes, in order, those that touch or overlap joined.</summary>
		public static List<long[]> Join(List<long[]> runs) {
			runs.Sort(delegate (long[] a, long[] b) { return a[0].CompareTo(b[0]); });
			var joined = new List<long[]>();
			foreach (long[] r in runs) {
				if (joined.Count > 0 && r[0] <= joined[joined.Count - 1][1]) joined[joined.Count - 1][1] = Math.Max(joined[joined.Count - 1][1], r[1]);
				else joined.Add(new long[] { r[0], r[1] });
			}
			return joined;
		}

		/// <summary>
		/// The disk's blocks that runs of a volume's bytes (joined, from <see cref="Join"/>) cover whole, the volume
		/// <paramref name="offset"/> bytes into its disk: for each run, its first such block and the one past its last.
		/// </summary>
		public static List<long[]> WholeBlocks(List<long[]> runs, long offset, long blockBytes) {
			var blocks = new List<long[]>();
			foreach (long[] r in runs) {
				long first = (offset + r[0] + blockBytes - 1) / blockBytes, end = (offset + r[1]) / blockBytes;
				if (end > first) blocks.Add(new long[] { first, end });
			}
			return blocks;
		}

		/// <summary>
		/// IOCTL_STORAGE_MANAGE_DATA_SET_ATTRIBUTES with no output: <paramref name="action"/> on a range of
		/// <paramref name="length"/> at each of <paramref name="starts"/>, 256 at a time. The Win32 error, 0 when it worked.
		/// </summary>
		static int Dsm(SafeFileHandle h, uint action, List<long> starts, long length) {
			for (int at = 0; at < starts.Count; at += 256) {
				int count = Math.Min(256, starts.Count - at);
				// DEVICE_MANAGE_DATA_SET_ATTRIBUTES (28 bytes), then its DEVICE_DATA_SET_RANGEs from 32.
				int size = 32 + 16 * count;
				IntPtr input = Marshal.AllocHGlobal(size);
				try {
					for (int i = 0; i < 32; i += 4) Marshal.WriteInt32(input, i, 0);
					Marshal.WriteInt32(input, 0, 28);
					Marshal.WriteInt32(input, 4, unchecked((int)action));
					Marshal.WriteInt32(input, 20, 32);
					Marshal.WriteInt32(input, 24, 16 * count);
					for (int i = 0; i < count; i++) {
						Marshal.WriteInt64(input, 32 + 16 * i, starts[at + i]);
						Marshal.WriteInt64(input, 40 + 16 * i, length);
					}
					int returned;
					if (!DeviceIoControl(h, IoctlStorageManageDataSetAttributes, input, size, IntPtr.Zero, 0, out returned, IntPtr.Zero)) return Marshal.GetLastWin32Error();
				}
				finally { Marshal.FreeHGlobal(input); }
			}
			return 0;
		}

		/// <summary>
		/// Which of a virtual disk's blocks its file holds, as the disk says (DeviceDsmAction_Allocation, a question that
		/// changes nothing, though Windows wants it asked on a handle that may write: administrator rights). Null, with
		/// <paramref name="error"/>, when it won't say, or says it in pieces other than <paramref name="blockBytes"/>.
		/// </summary>
		public static bool[] HeldBlocks(string device, long diskBytes, long blockBytes, out int error) {
			error = 0;
			if (string.IsNullOrEmpty(device) || blockBytes <= 0 || diskBytes <= 0) { error = -1; return null; }
			long count = (diskBytes + blockBytes - 1) / blockBytes;
			if (count > int.MaxValue) { error = -1; return null; }
			var held = new bool[count];
			using (SafeFileHandle h = CreateFileW(device, GenericRead | GenericWrite, ShareRead | ShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero)) {
				if (h.IsInvalid) { error = Marshal.GetLastWin32Error(); return null; }
				// 16 GB at a time: 512 blocks of 32 MB, an answer of a few hundred bytes.
				long chunk = blockBytes * 512;
				const int Size = 1 << 12;
				IntPtr input = Marshal.AllocHGlobal(48), output = Marshal.AllocHGlobal(Size);
				try {
					for (long start = 0; start < diskBytes; start += chunk) {
						long length = Math.Min(chunk, diskBytes - start);
						for (int i = 0; i < 48; i += 4) Marshal.WriteInt32(input, i, 0);
						Marshal.WriteInt32(input, 0, 28);
						Marshal.WriteInt32(input, 4, unchecked((int)DsmAllocation));
						Marshal.WriteInt32(input, 20, 32);
						Marshal.WriteInt32(input, 24, 16);
						Marshal.WriteInt64(input, 32, start);
						Marshal.WriteInt64(input, 40, length);
						int returned;
						if (!DeviceIoControl(h, IoctlStorageManageDataSetAttributes, input, 48, output, Size, out returned, IntPtr.Zero)) { error = Marshal.GetLastWin32Error(); return null; }
						// DEVICE_MANAGE_DATA_SET_ATTRIBUTES_OUTPUT: OutputBlockOffset at 28, OutputBlockLength at 32; the block,
						// DEVICE_DATA_SET_LB_PROVISIONING_STATE: Size, Version, SlabSizeInBytes, then (version 1) a ULONG offset
						// delta, bit count and bitmap length, or (version 2, 40 bytes) ULONGLONG delta and count, then the bits.
						int at = Marshal.ReadInt32(output, 28), blockLength = Marshal.ReadInt32(output, 32);
						if (at <= 0 || blockLength < 28 || at + blockLength > returned) { error = -1; return null; }
						int version = Marshal.ReadInt32(output, at + 4);
						long slab = Marshal.ReadInt64(output, at + 8), delta, bits;
						int map;
						if (version >= 40) { delta = Marshal.ReadInt64(output, at + 16); bits = Marshal.ReadInt64(output, at + 24); map = at + 36; }
						else { delta = (uint)Marshal.ReadInt32(output, at + 16); bits = (uint)Marshal.ReadInt32(output, at + 20); map = at + 28; }
						if (slab != blockBytes || delta != 0 || bits != (length + slab - 1) / slab || map + (bits + 31) / 32 * 4 > returned) { error = -1; return null; }
						long first = start / blockBytes;
						for (long i = 0; i < bits; i++) {
							uint word = (uint)Marshal.ReadInt32(output, map + (int)(i / 32) * 4);
							held[first + i] = (word & (1u << (int)(i % 32))) != 0;
						}
					}
				}
				finally { Marshal.FreeHGlobal(input); Marshal.FreeHGlobal(output); }
			}
			return held;
		}

		[DllImport("kernel32.dll", SetLastError = true)]
		static extern bool SetFileValidData(SafeFileHandle file, long validDataLength);
		[DllImport("advapi32.dll", SetLastError = true)]
		static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
		[DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		static extern bool LookupPrivilegeValueW(string system, string name, out long luid);
		[DllImport("advapi32.dll", SetLastError = true)]
		static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, IntPtr newState, int length, IntPtr previous, IntPtr returned);
		[DllImport("kernel32.dll")]
		static extern IntPtr GetCurrentProcess();
		[DllImport("kernel32.dll")]
		static extern bool CloseHandle(IntPtr handle);

		/// <summary>Turns on a privilege this process's token holds (SYSTEM's and administrators' hold the volume ones); false when it can't.</summary>
		public static bool EnablePrivilege(string name) {
			IntPtr token;
			if (!OpenProcessToken(GetCurrentProcess(), 0x0020 | 0x0008 /* ADJUST_PRIVILEGES | QUERY */, out token)) return false;
			try {
				long luid;
				if (!LookupPrivilegeValueW(null, name, out luid)) return false;
				// TOKEN_PRIVILEGES: PrivilegeCount, then LUID_AND_ATTRIBUTES { Luid, Attributes (SE_PRIVILEGE_ENABLED) }.
				IntPtr state = Marshal.AllocHGlobal(16);
				try {
					Marshal.WriteInt32(state, 0, 1);
					Marshal.WriteInt64(state, 4, luid);
					Marshal.WriteInt32(state, 12, 2);
					return AdjustTokenPrivileges(token, false, state, 16, IntPtr.Zero, IntPtr.Zero) && Marshal.GetLastWin32Error() == 0;
				}
				finally { Marshal.FreeHGlobal(state); }
			}
			finally { CloseHandle(token); }
		}

		/// <summary>The clusters a file has, in bytes (FILE_STANDARD_INFO.AllocationSize); 0 when Windows won't say.</summary>
		static long AllocationOf(SafeFileHandle h) {
			IntPtr info = Marshal.AllocHGlobal(32);
			try { return GetFileInformationByHandleEx(h, 1 /* FileStandardInfo */, info, 32) ? Marshal.ReadInt64(info, 0) : 0; }
			finally { Marshal.FreeHGlobal(info); }
		}

		// ---------------------------------------------------------------- which blocks hold data

		const int IoctlDiskPartitionInfoEx = 0x00070048, FsctlGetVolumeBitmap = 0x0009006F, ErrorMoreData = 234;
		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		static extern bool GetDiskFreeSpaceW(string root, out uint sectorsPerCluster, out uint bytesPerSector, out uint freeClusters, out uint totalClusters);

		/// <summary>
		/// Marks in <paramref name="data"/> (a flag for each block of <paramref name="blockBytes"/> on the volume's disk) the
		/// blocks holding a cluster the volume uses. The Win32 error, 0 when it worked; -1 for an answer that didn't add up.
		/// Administrator rights: a volume opened without the right to read is answered by the disk, not its file system.
		/// </summary>
		public static int MarkUsedBlocks(string guid, long blockBytes, bool[] data) {
			uint sectorsPerCluster, bytesPerSector, freeClusters, totalClusters;
			if (!GetDiskFreeSpaceW(WithSlash(guid), out sectorsPerCluster, out bytesPerSector, out freeClusters, out totalClusters)) return Marshal.GetLastWin32Error();
			long clusterBytes = (long)sectorsPerCluster * bytesPerSector;
			// Eight clusters (a byte of the map) must fall in no more than two blocks: below, a byte marks its first and last.
			if (clusterBytes <= 0 || clusterBytes * 8 > blockBytes) return -1;
			using (SafeFileHandle h = CreateFileW(NoSlash(guid), GenericRead, ShareRead | ShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero)) {
				if (h.IsInvalid) return Marshal.GetLastWin32Error();
				int returned;
				// PARTITION_INFORMATION_EX: PartitionStyle, then StartingOffset, PartitionLength.
				IntPtr part = Marshal.AllocHGlobal(256);
				long offset;
				try {
					if (!DeviceIoControl(h, IoctlDiskPartitionInfoEx, IntPtr.Zero, 0, part, 256, out returned, IntPtr.Zero)) return Marshal.GetLastWin32Error();
					offset = Marshal.ReadInt64(part, 8);
				}
				finally { Marshal.FreeHGlobal(part); }
				if (offset < 0) return -1;
				// VOLUME_BITMAP_BUFFER: StartingLcn, BitmapSize (clusters from there to the volume's end), then the bits. A
				// megabyte at a time: 8 million clusters.
				const int Chunk = 1 << 20;
				IntPtr input = Marshal.AllocHGlobal(8);
				IntPtr output = Marshal.AllocHGlobal(16 + Chunk);
				byte[] bits = new byte[Chunk];
				try {
					long lcn = 0;
					while (true) {
						Marshal.WriteInt64(input, 0, lcn);
						bool ok = DeviceIoControl(h, FsctlGetVolumeBitmap, input, 8, output, 16 + Chunk, out returned, IntPtr.Zero);
						int e = ok ? 0 : Marshal.GetLastWin32Error();
						if (!ok && e != ErrorMoreData) return e;
						long start = Marshal.ReadInt64(output, 0);
						long size = Marshal.ReadInt64(output, 8);
						long bytes = Math.Min((long)returned - 16, (size + 7) / 8);
						if (start < 0 || start > lcn || bytes <= 0 || returned < 16) return -1;
						Marshal.Copy(new IntPtr(output.ToInt64() + 16), bits, 0, (int)bytes);
						long clusters = Math.Min(size, bytes * 8);
						Mark(bits, start, clusters, clusterBytes, offset, blockBytes, data);
						if (ok || clusters >= size) return 0;
						long next = start + clusters;
						if (next <= lcn) return -1;
						lcn = next;
					}
				}
				finally { Marshal.FreeHGlobal(input); Marshal.FreeHGlobal(output); }
			}
		}

		/// <summary>
		/// Marks in <paramref name="data"/> the blocks holding a cluster set in <paramref name="bits"/>: a piece of a volume's
		/// map, its bit 0 cluster <paramref name="start"/>, <paramref name="clusters"/> of them, on a volume whose partition
		/// starts <paramref name="offset"/> bytes into its disk. Eight clusters (a byte) fall in no more than two blocks, so
		/// a byte marks the blocks of its first and last cluster set, and those of any between.
		/// </summary>
		public static void Mark(byte[] bits, long start, long clusters, long clusterBytes, long offset, long blockBytes, bool[] data) {
			long bytes = Math.Min(bits.LongLength, (clusters + 7) / 8);
			for (long i = 0; i < bytes; i++) {
				int v = bits[i];
				if (v == 0) continue;
				int high = 7;
				while ((v & (1 << high)) == 0) high--;
				int low = 0;
				while ((v & (1 << low)) == 0) low++;
				// Only the clusters the volume has: the map's last byte may run past its end.
				if (i * 8 + low >= clusters) break;
				if (i * 8 + high >= clusters) high = (int)(clusters - 1 - i * 8);
				long c0 = start + i * 8;
				long first = (offset + (c0 + low) * clusterBytes) / blockBytes;
				long last = (offset + (c0 + high) * clusterBytes + clusterBytes - 1) / blockBytes;
				if (first < data.Length) data[first] = true;
				if (last < data.Length) data[last] = true;
			}
		}

		/// <summary>Mounts a volume at a mount point again ("E:\"); the Win32 error, 0 when it worked.</summary>
		public static int MountAt(string mountPoint, string guid) {
			return SetVolumeMountPointW(WithSlash(mountPoint), WithSlash(guid)) ? 0 : Marshal.GetLastWin32Error();
		}

		// ---------------------------------------------------------------- sessions

		[DllImport("wtsapi32.dll", SetLastError = true)]
		static extern bool WTSEnumerateSessionsW(IntPtr server, int reserved, int version, out IntPtr sessions, out int count);
		[DllImport("wtsapi32.dll", SetLastError = true)]
		static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int infoClass, out IntPtr buffer, out int bytes);
		[DllImport("wtsapi32.dll")]
		static extern void WTSFreeMemory(IntPtr memory);

		/// <summary>The sessions with someone signed in, or signing in: a user's name is set as soon as Windows has let them in.</summary>
		public static List<Session> SignedIn() {
			var signed = new List<Session>();
			IntPtr list;
			int count;
			if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out list, out count)) return signed;
			try {
				// WTS_SESSION_INFOW: SessionId, pWinStationName, State.
				int stride = IntPtr.Size == 8 ? 24 : 12;
				for (int i = 0; i < count; i++) {
					IntPtr at = new IntPtr(list.ToInt64() + i * stride);
					int id = Marshal.ReadInt32(at, 0);
					int state = Marshal.ReadInt32(at, IntPtr.Size == 8 ? 16 : 8);
					IntPtr name;
					int bytes;
					if (!WTSQuerySessionInformationW(IntPtr.Zero, id, 5 /* WTSUserName */, out name, out bytes)) continue;
					try {
						string user = Marshal.PtrToStringUni(name);
						if (!string.IsNullOrEmpty(user)) {
							var s = new Session();
							s.Id = id; s.User = user; s.State = state;
							signed.Add(s);
						}
					}
					finally { WTSFreeMemory(name); }
				}
			}
			finally { WTSFreeMemory(list); }
			return signed;
		}
	}

	/// <summary>
	/// A virtual disk file opened for its own operations: detach, attach, compact. Needs administrator rights (SYSTEM at a
	/// restart). Every call returns the Win32 error, 0 when it worked; nothing throws.
	/// </summary>
	public sealed class VirtualDiskFile : IDisposable {
		[StructLayout(LayoutKind.Sequential)]
		struct StorageType { public int DeviceId; public Guid VendorId; }

		[StructLayout(LayoutKind.Sequential)]
		struct OpenParameters { public int Version; public int GetInfoOnly; public int ReadOnly; public Guid ResiliencyGuid; }

		[StructLayout(LayoutKind.Sequential)]
		struct AttachParameters { public int Version; public int Reserved; }

		[StructLayout(LayoutKind.Sequential)]
		struct CompactParameters { public int Version; public int Reserved; }

		[StructLayout(LayoutKind.Sequential)]
		struct Progress { public int OperationStatus; public long CurrentValue; public long CompletionValue; }

		[DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
		static extern int OpenVirtualDisk(ref StorageType type, string path, int access, int flags, ref OpenParameters parameters, out SafeFileHandle handle);
		[DllImport("virtdisk.dll")]
		static extern int AttachVirtualDisk(SafeFileHandle disk, IntPtr securityDescriptor, int flags, int providerFlags, ref AttachParameters parameters, IntPtr overlapped);
		[DllImport("virtdisk.dll")]
		static extern int DetachVirtualDisk(SafeFileHandle disk, int flags, int providerFlags);
		[DllImport("virtdisk.dll")]
		static extern int CompactVirtualDisk(SafeFileHandle disk, int flags, ref CompactParameters parameters, IntPtr overlapped);
		[DllImport("virtdisk.dll")]
		static extern int GetVirtualDiskOperationProgress(SafeFileHandle disk, IntPtr overlapped, out Progress progress);
		[DllImport("kernel32.dll", SetLastError = true)]
		static extern bool CancelIoEx(SafeFileHandle file, IntPtr overlapped);

		public const int AttachReadOnly = 0x1, AttachNoDriveLetter = 0x2, AttachPermanent = 0x4;
		const int ErrorIoPending = 997, ErrorOperationAborted = 995;
		static readonly Guid Microsoft = new Guid("EC984AEC-A0F9-47E9-901F-71415A66345B");

		SafeFileHandle handle;
		public string Path;

		VirtualDiskFile(string path, SafeFileHandle h) { Path = path; handle = h; }

		/// <summary>Opens the file (attached or not) for its operations; null with <paramref name="error"/> set when Windows refused.</summary>
		public static VirtualDiskFile Open(string path, out int error) {
			var type = new StorageType();
			type.DeviceId = path.EndsWith(".vhd", StringComparison.OrdinalIgnoreCase) ? 2 : 3;
			type.VendorId = Microsoft;
			var p = new OpenParameters();
			p.Version = 2;
			SafeFileHandle h;
			error = OpenVirtualDisk(ref type, path, 0 /* VIRTUAL_DISK_ACCESS_NONE, as version 2 asks */, 0, ref p, out h);
			if (error != 0) { if (h != null) h.Dispose(); return null; }
			return new VirtualDiskFile(path, h);
		}

		public int Attach(int flags) {
			var p = new AttachParameters();
			p.Version = 1;
			return AttachVirtualDisk(handle, IntPtr.Zero, flags, 0, ref p, IntPtr.Zero);
		}

		public int Detach() { return DetachVirtualDisk(handle, 0, 0); }

		[DllImport("virtdisk.dll")]
		static extern int GetVirtualDiskInformation(SafeFileHandle disk, ref int size, IntPtr info, out int used);

		/// <summary>
		/// A virtual disk's size and its file's block size (GET_VIRTUAL_DISK_INFO_SIZE), opened only to ask, attached or not.
		/// The Win32 error, 0 when it worked.
		/// </summary>
		public static int Size(string path, out long virtualBytes, out long blockBytes) {
			virtualBytes = 0; blockBytes = 0;
			var type = new StorageType();
			type.DeviceId = path.EndsWith(".vhd", StringComparison.OrdinalIgnoreCase) ? 2 : 3;
			type.VendorId = Microsoft;
			var p = new OpenParameters();
			p.Version = 2;
			p.GetInfoOnly = 1;
			SafeFileHandle h;
			int error = OpenVirtualDisk(ref type, path, 0, 0, ref p, out h);
			if (error != 0) { if (h != null) h.Dispose(); return error; }
			using (h) {
				// GET_VIRTUAL_DISK_INFO: Version, then Size { VirtualSize, PhysicalSize, BlockSize, SectorSize }.
				int size = 64, used;
				IntPtr info = Marshal.AllocHGlobal(size);
				try {
					for (int i = 0; i < size; i += 4) Marshal.WriteInt32(info, i, 0);
					Marshal.WriteInt32(info, 0, 1 /* GET_VIRTUAL_DISK_INFO_SIZE */);
					error = GetVirtualDiskInformation(h, ref size, info, out used);
					if (error != 0) return error;
					virtualBytes = Marshal.ReadInt64(info, 8);
					blockBytes = (uint)Marshal.ReadInt32(info, 24);
					return 0;
				}
				finally { Marshal.FreeHGlobal(info); }
			}
		}

		/// <summary>
		/// Compacts the file, attached read-only or detached, checking <paramref name="stop"/> every half second: when it
		/// says so, the compaction is cancelled (what it moved so far stays moved; the file is whole either way).
		/// <paramref name="percent"/> hears how far it is. 995 (ERROR_OPERATION_ABORTED) when it was stopped.
		/// </summary>
		public int Compact(Func<bool> stop, Action<int> percent) {
			var p = new CompactParameters();
			p.Version = 1;
			// OVERLAPPED: Internal, InternalHigh, Offset and OffsetHigh (or Pointer), hEvent.
			int size = 3 * IntPtr.Size + 8;
			IntPtr overlapped = Marshal.AllocHGlobal(size);
			bool pending = false;
			using (var done = new ManualResetEvent(false)) {
				try {
					for (int i = 0; i < size; i++) Marshal.WriteByte(overlapped, i, 0);
					Marshal.WriteIntPtr(overlapped, 2 * IntPtr.Size + 8, done.SafeWaitHandle.DangerousGetHandle());
					int rc = CompactVirtualDisk(handle, 0, ref p, overlapped);
					if (rc != ErrorIoPending) return rc;
					pending = true;
					bool cancelled = false;
					while (true) {
						Progress progress;
						int q = GetVirtualDiskOperationProgress(handle, overlapped, out progress);
						if (q != 0) {
							if (!cancelled) CancelIoEx(handle, overlapped);
							return q;
						}
						if (progress.OperationStatus != ErrorIoPending) { pending = false; return progress.OperationStatus; }
						if (percent != null && progress.CompletionValue > 0) percent((int)(100 * progress.CurrentValue / progress.CompletionValue));
						if (!cancelled && stop != null && stop()) {
							CancelIoEx(handle, overlapped);
							cancelled = true;
						}
						done.WaitOne(500);
					}
				}
				finally {
					// An operation still under way must be over before its OVERLAPPED goes: else it's left, not freed.
					if (!pending || done.WaitOne(TimeSpan.FromMinutes(5))) Marshal.FreeHGlobal(overlapped);
				}
			}
		}

		public static bool Stopped(int error) { return error == ErrorOperationAborted; }

		public void Dispose() { if (handle != null) handle.Dispose(); }

		/// <summary>The message Windows has for an error: for the log, never the page.</summary>
		public static string Message(int error) { return new Win32Exception(error).Message + " (" + error + ")"; }
	}
}
