using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;

namespace Reelkeeper.Hosting;

/// <summary>The clock: UTC now, and the PC's offset at an instant (DST-aware).</summary>
public sealed class SystemClock : IClock
{
    public DateTime UtcNow => DateTime.UtcNow;
    public TimeSpan LocalOffsetAt(DateTime utc) => TimeZoneInfo.Local.GetUtcOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
}

/// <summary>
/// IFileSystem on Windows (SDD 4.13). Video files are only ever opened read-only (sharing
/// read/write/delete); the one write is WriteSidecar, which refuses anything but .xmp/.json and
/// replaces atomically (temp file + rename). Identity: volume id = the volume GUID for fixed
/// drives, the volume serial for removable ones, \\server\share for network paths (mapped
/// letters are resolved to UNC); the relative path is case-folded. Paths are normalized: full,
/// no \\?\ prefix, 8.3 names expanded, links resolved.
/// </summary>
public sealed class WindowsFileSystem : IFileSystem
{
    private readonly ConcurrentDictionary<string, string> volumeIdByRoot = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<FileEntry> EnumerateFiles(string root, Action<string, string>? onError = null)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false, IgnoreInaccessible = false, ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.System,
        };
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(root));
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            List<string> files, dirs;
            try
            {
                files = [.. Directory.EnumerateFiles(dir, "*", options)];
                dirs = [.. Directory.EnumerateDirectories(dir, "*", options)];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                onError?.Invoke(dir, e.Message);
                continue;
            }
            foreach (var d in dirs.OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
            {
                // Don't follow junctions/symlinked folders (loops, double imports).
                try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { onError?.Invoke(d, e.Message); continue; }
                pending.Push(d);
            }
            foreach (var f in files.Order(StringComparer.OrdinalIgnoreCase))
            {
                FileInfo fi;
                try { fi = new FileInfo(f); _ = fi.Length; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { onError?.Invoke(f, e.Message); continue; }
                yield return new FileEntry(fi.FullName, fi.Length, fi.LastWriteTimeUtc);
            }
        }
    }

    public FileEntry? GetFile(string path)
    {
        var fi = new FileInfo(path);
        return fi.Exists ? new FileEntry(fi.FullName, fi.Length, fi.LastWriteTimeUtc) : null;
    }

    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);

    public Stream OpenRead(string path)
        => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);

    public string? ReadAllTextIfExists(string path)
    {
        if (!File.Exists(path)) return null;
        using var s = OpenRead(path);
        using var r = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return r.ReadToEnd();
    }

    public void WriteSidecar(string path, string text)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".xmp" or ".json"))
            throw new InvalidOperationException($"Refused: Reelkeeper only writes .xmp sidecars and .json exports ({path}).");
        var full = Path.GetFullPath(path);
        // The temp file sits beside the target (so the rename is atomic on NTFS) and is HIDDEN; a stale one left by a
        // crash is removed before writing (Peggy's review; SDD 4.13).
        var tmp = full + ".reelkeeper-tmp";
        if (File.Exists(tmp))
        {
            File.SetAttributes(tmp, FileAttributes.Normal);
            File.Delete(tmp);
        }
        // Create it empty and hidden FIRST, then write, so even a crash mid-write leaves nothing visible (Peggy).
        using (var create = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        File.SetAttributes(tmp, FileAttributes.Hidden);
        using (var stream = new FileStream(tmp, FileMode.Truncate, FileAccess.Write, FileShare.None))
        {
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
            stream.Write(bytes);
            // On disk BEFORE the rename: NTFS journals the rename, not the data, so without this a power loss could
            // leave an empty .xmp in place of the user's sidecar (Peggy; NF-N-002).
            stream.Flush(flushToDisk: true);
        }
        File.Move(tmp, full, overwrite: true);
        if (File.Exists(full)) File.SetAttributes(full, File.GetAttributes(full) & ~FileAttributes.Hidden);
    }

    public string Normalize(string path)
    {
        var p = Path.GetFullPath(path);
        if (p.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) p = @"\\" + p[8..];
        else if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) p = p[4..];
        // The OS's final path (Dale's fix): resolves folder junctions, directory and file symlinks, 8.3 names and
        // case in one call, so a clip imported through a junction is the same clip (CAT-F-004).
        if (FinalPath(p) is { } final) return final;
        // Not openable (e.g. gone): best effort without the handle.
        var buf = new StringBuilder(32768);
        if (GetLongPathName(p, buf, buf.Capacity) is var n && n > 0 && n < buf.Capacity) p = buf.ToString();
        return p;
    }

    private static string? FinalPath(string path)
    {
        const uint FILE_READ_ATTRIBUTES = 0x80, SHARE_ALL = 0x7, OPEN_EXISTING = 3, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        using var h = CreateFile(path, FILE_READ_ATTRIBUTES, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var buf = new StringBuilder(32768);
        var n = GetFinalPathNameByHandle(h, buf, buf.Capacity, 0 /* FILE_NAME_NORMALIZED | VOLUME_NAME_DOS */);
        if (n == 0 || n >= buf.Capacity) return null;
        var p = buf.ToString();
        if (p.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + p[8..];
        return p.StartsWith(@"\\?\", StringComparison.Ordinal) ? p[4..] : p;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetFinalPathNameByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, StringBuilder path, int length, uint flags);

    public FileLocation Locate(string path)
    {
        var p = Normalize(path);
        var unc = ToUnc(p);
        if (unc is not null)
        {
            // \\server\share\rest -> volume "\\server\share", relative "rest"
            var parts = unc.TrimStart('\\').Split('\\', 3);
            var share = $@"\\{parts[0]}\{(parts.Length > 1 ? parts[1] : "")}".ToLowerInvariant();
            return new FileLocation(share, parts.Length > 2 ? parts[2].ToLowerInvariant() : "", p);
        }
        var root = Path.GetPathRoot(p) ?? "";
        return new FileLocation(VolumeIdOf(root), p[root.Length..].ToLowerInvariant(), p);
    }

    public string? VolumeRoot(string volumeId)
    {
        if (volumeId.StartsWith(@"\\", StringComparison.Ordinal))
        {
            // A share: reachable directly, or through a mapped letter.
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Network))
                if (ToUnc(d.Name) is { } u && u.TrimEnd('\\').Equals(volumeId, StringComparison.OrdinalIgnoreCase)) return d.Name;
            return Directory.Exists(volumeId) ? volumeId + @"\" : null;
        }
        foreach (var d in DriveInfo.GetDrives())
        {
            if (!d.IsReady) continue;
            if (VolumeIdOf(d.Name).Equals(volumeId, StringComparison.OrdinalIgnoreCase)) return d.Name;
        }
        return null;
    }

    public bool IsNetworkPath(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith(@"\\?\", StringComparison.Ordinal)) return true;
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        try { return !string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType == DriveType.Network; }
        catch (ArgumentException) { return false; }
    }

    /// <summary>The volume GUID (fixed drives) or serial (removable), else the root letter.</summary>
    private string VolumeIdOf(string root) => volumeIdByRoot.GetOrAdd(root, r =>
    {
        try
        {
            var drive = new DriveInfo(r);
            if (drive.DriveType is DriveType.Removable or DriveType.CDRom)
            {
                if (GetVolumeInformation(r, null, 0, out var serial, out _, out _, null, 0)) return $"SER-{serial:X8}";
            }
            var buf = new StringBuilder(64);
            if (GetVolumeNameForVolumeMountPoint(r, buf, buf.Capacity)) return buf.ToString().TrimEnd('\\').Replace(@"\\?\", "").ToLowerInvariant();
            if (GetVolumeInformation(r, null, 0, out var s2, out _, out _, null, 0)) return $"SER-{s2:X8}";
        }
        catch (Exception e) when (e is ArgumentException or IOException) { }
        return "ROOT-" + r.TrimEnd('\\').ToUpperInvariant();
    });

    /// <summary>The UNC form of a network path (\\server\share\...) or a mapped drive path; null for local paths.</summary>
    private static string? ToUnc(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return path;
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root) || root.Length < 2 || root[1] != ':') return null;
        try { if (new DriveInfo(root).DriveType != DriveType.Network) return null; }
        catch (ArgumentException) { return null; }
        var buf = new StringBuilder(1024);
        var len = buf.Capacity;
        return WNetGetConnection(root[..2], buf, ref len) == 0 ? buf.ToString().TrimEnd('\\') + @"\" + path[root.Length..] : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, StringBuilder volumeName, int bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformation(string rootPath, StringBuilder? volumeName, int volumeNameSize,
        out uint serialNumber, out uint maxComponentLength, out uint fileSystemFlags, StringBuilder? fileSystemName, int fileSystemNameSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetLongPathName(string shortPath, StringBuilder longPath, int bufferLength);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);
}
