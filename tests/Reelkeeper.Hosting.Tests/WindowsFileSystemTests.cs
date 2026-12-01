// WindowsFileSystem on real temp folders (owner: Dale). SDD 4.13; CAT-F-003/004/006/010, XMP-F-001.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Reelkeeper.TestKit;

namespace Reelkeeper.Hosting.Tests;

public class WindowsFileSystemTests
{
    readonly WindowsFileSystem fs = new();

    static string Touch(string path, string text = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [IntegFact("CAT-F-004,CAT-F-010")]
    public void LocateAndVolumeRootRoundTrip()
    {
        using var tmp = new TestEnv.TempDir();
        var file = Touch(tmp.Combine("Trips", "Borrego", "IMG_0101.MOV"));
        var loc = fs.Locate(file);
        Assert.False(string.IsNullOrEmpty(loc.VolumeId));
        Assert.DoesNotContain(':', loc.RelativePath);
        Assert.Equal(loc.RelativePath, loc.RelativePath.ToLowerInvariant());   // identity is case-folded
        var root = fs.VolumeRoot(loc.VolumeId);
        Assert.NotNull(root);
        Assert.True(File.Exists(Path.Combine(root!, loc.RelativePath)), $"{root} + {loc.RelativePath} should be the file");
        Assert.Equal(loc, fs.Locate(file.ToUpperInvariant()) with { Path = loc.Path });   // same identity whatever the case
        Assert.Null(fs.VolumeRoot("no-such-volume"));
    }

    [IntegFact("CAT-F-004")]
    public void NormalizeExpandsShortNamesAndResolvesAFileLink()
    {
        using var tmp = new TestEnv.TempDir();
        var longFile = Touch(tmp.Combine("A long folder name", "A long file name.mov"));
        var shortPath = new StringBuilder(1024);
        int n = GetShortPathName(longFile, shortPath, shortPath.Capacity);
        Assert.True(n > 0, "GetShortPathName failed");
        // With 8.3 names disabled on this volume the short form equals the long one; the expansion is then trivially right.
        Assert.Equal(Path.GetFullPath(longFile), fs.Normalize(shortPath.ToString()));
        Assert.Equal(Path.GetFullPath(longFile), fs.Normalize(@"\\?\" + longFile));

        // a file symlink resolves to its target (needs Developer Mode or admin; a hard requirement for this check)
        var link = tmp.Combine("link.mov");
        try { File.CreateSymbolicLink(link, longFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Fail("cannot create a symbolic link here (enable Windows Developer Mode for the test runner): " + e.Message);
        }
        Assert.Equal(Path.GetFullPath(longFile), fs.Normalize(link));
    }

    [IntegFact("CAT-F-004")]
    public void NormalizeResolvesAFolderJunction()
    {
        // A junction (no admin needed) to a folder: a clip reached through it must get the SAME identity.
        using var tmp = new TestEnv.TempDir();
        var real = Touch(tmp.Combine("real", "clip.mov"));
        var junction = tmp.Combine("via");
        var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{tmp.Combine("real")}\"")
                              { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        var viaJunction = Path.Combine(junction, "clip.mov");
        Assert.True(File.Exists(viaJunction));
        Assert.Equal(fs.Locate(real), fs.Locate(viaJunction) with { Path = fs.Locate(real).Path });
    }

    [IntegFact("CAT-F-003,XMP-F-001")]
    public void WriteSidecarRefusesVideosAndReplacesAtomically()
    {
        using var tmp = new TestEnv.TempDir();
        var video = Touch(tmp.Combine("clip.mp4"), "VIDEO BYTES");
        Assert.Throws<InvalidOperationException>(() => fs.WriteSidecar(video, "overwritten"));
        Assert.Throws<InvalidOperationException>(() => fs.WriteSidecar(tmp.Combine("clip.MOV"), "x"));
        Assert.Equal("VIDEO BYTES", File.ReadAllText(video));

        var xmp = tmp.Combine("clip.xmp");
        fs.WriteSidecar(xmp, "<first/>");
        // another program holding the sidecar open: the write fails cleanly and the old sidecar is untouched
        using (var reader = new FileStream(xmp, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<Exception>(() => fs.WriteSidecar(xmp, "<half/>"));
            Assert.Equal("<first/>", new StreamReader(reader).ReadToEnd());
        }
        Assert.Equal("<first/>", File.ReadAllText(xmp));
        fs.WriteSidecar(xmp, "<second/>");                 // and the next write (with no reader) replaces it
        Assert.Equal("<second/>", File.ReadAllText(xmp));
        Assert.Equal("<second/>", fs.ReadAllTextIfExists(xmp));
        Assert.False(File.GetAttributes(xmp).HasFlag(FileAttributes.Hidden));
        Assert.Empty(Directory.GetFiles(tmp.Path, "*reelkeeper-tmp*"));
        // a stale temp file from a crash is cleaned up by the next write
        File.WriteAllText(xmp + ".reelkeeper-tmp", "stale");
        fs.WriteSidecar(xmp, "<third/>");
        Assert.Equal("<third/>", File.ReadAllText(xmp));
        Assert.Empty(Directory.GetFiles(tmp.Path, "*reelkeeper-tmp*"));
        // no BOM: other tools read it as plain UTF-8
        Assert.Equal((byte)'<', File.ReadAllBytes(xmp)[0]);
    }

    [IntegFact("CAT-F-003")]
    public void OpenReadIsReadOnlyAndSharesWithOthers()
    {
        using var tmp = new TestEnv.TempDir();
        var file = Touch(tmp.Combine("clip.mov"), "bytes");
        using var s = fs.OpenRead(file);
        Assert.False(s.CanWrite);
        File.AppendAllText(file, "!");   // another program can still write while we read
        Assert.Equal("bytes!", File.ReadAllText(file));
    }

    [IntegFact("CAT-F-002,CAT-F-009")]
    public void EnumerateFilesRecursesInOrderSkipsLinkedFoldersAndSystemFiles()
    {
        using var tmp = new TestEnv.TempDir();
        Touch(tmp.Combine("b", "IMG_2.MOV"), "22");
        Touch(tmp.Combine("a", "deep", "IMG_3.MOV"), "333");
        Touch(tmp.Combine("A_top.mp4"), "1");
        var sys = Touch(tmp.Combine("a", "thumbs.db"));
        File.SetAttributes(sys, FileAttributes.System | FileAttributes.Hidden);
        Junction(tmp.Combine("loop"), tmp.Path);   // a junction back to the root: must not loop or double-import

        var errors = new List<string>();
        var found = fs.EnumerateFiles(tmp.Path, (p, m) => errors.Add(p + ": " + m)).ToList();
        Assert.Empty(errors);
        Assert.Equal([tmp.Combine("A_top.mp4"), tmp.Combine("a", "deep", "IMG_3.MOV"), tmp.Combine("b", "IMG_2.MOV")],
                     found.Select(f => f.Path));
        Assert.Equal([1L, 3L, 2L], found.Select(f => f.Size));
        var mtime = File.GetLastWriteTimeUtc(tmp.Combine("b", "IMG_2.MOV"));
        Assert.Equal(mtime, found[2].LastWriteUtc);
    }

    [IntegFact("CAT-F-009")]
    public void EnumerateFilesReportsAnUnreadableFolderAndCarriesOn()
    {
        using var tmp = new TestEnv.TempDir();
        Touch(tmp.Combine("ok", "IMG_1.MOV"));
        var locked = tmp.Combine("locked");
        Touch(Path.Combine(locked, "IMG_9.MOV"));
        Icacls(locked, "/deny", $"{Environment.UserName}:(OI)(CI)(RD)");
        try
        {
            var errors = new List<(string Path, string Message)>();
            var found = fs.EnumerateFiles(tmp.Path, (p, m) => errors.Add((p, m))).ToList();
            Assert.Equal([tmp.Combine("ok", "IMG_1.MOV")], found.Select(f => f.Path));
            var e = Assert.Single(errors);
            Assert.Equal(locked, e.Path);
            Assert.False(string.IsNullOrWhiteSpace(e.Message));
        }
        finally { Icacls(locked, "/remove:d", Environment.UserName); }
    }

    [IntegFact("CAT-F-006")]
    public void GetFileAndReadAllTextIfExists()
    {
        using var tmp = new TestEnv.TempDir();
        Assert.Null(fs.GetFile(tmp.Combine("gone.mov")));
        Assert.Null(fs.ReadAllTextIfExists(tmp.Combine("gone.xmp")));
        Assert.False(fs.FileExists(tmp.Combine("gone.mov")));
        Assert.True(fs.DirectoryExists(tmp.Path));

        var f = Touch(tmp.Combine("clip.mov"), "12345");
        var e = fs.GetFile(f)!;
        Assert.Equal((Path.GetFullPath(f), 5L, File.GetLastWriteTimeUtc(f)), (e.Path, e.Size, e.LastWriteUtc));

        // a sidecar another tool wrote WITH a BOM reads without it, even while that tool still has it open for writing
        var xmp = tmp.Combine("clip.xmp");
        File.WriteAllText(xmp, "<x>é</x>", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        using var writer = new FileStream(xmp, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Assert.Equal("<x>é</x>", fs.ReadAllTextIfExists(xmp));
    }

    [IntegFact("CAT-F-004")]
    public void APathLongerThan260CharactersIsLocatedAndRoundTrips()
    {
        using var tmp = new TestEnv.TempDir();
        var parts = Enumerable.Range(0, 8).Select(i => $"folder-{i}-" + new string('x', 30)).Append("IMG_0101.MOV").ToArray();
        var file = Touch(tmp.Combine(parts));
        Assert.True(file.Length > 300);
        Assert.Equal(Path.GetFullPath(file), fs.Normalize(file));
        var loc = fs.Locate(file);
        Assert.True(File.Exists(Path.Combine(fs.VolumeRoot(loc.VolumeId)!, loc.RelativePath)));
        Assert.Equal(1L, fs.EnumerateFiles(tmp.Path).Single().Size);
    }

    [UnitFact("CAT-F-010")]
    public void IsNetworkPathWithoutTouchingTheNetwork()
    {
        Assert.True(fs.IsNetworkPath(@"\\nas\video\Trips\clip.mov"));
        Assert.False(fs.IsNetworkPath(@"\\?\C:\Videos\clip.mov"));
        Assert.False(fs.IsNetworkPath(Path.GetTempPath()));
        Assert.False(fs.IsNetworkPath(@"relative\clip.mov"));
    }

    [UnitFact("META-F-001")]
    public void SystemClockGivesThePcsOffsetAtThatInstantIncludingDst()
    {
        var clock = new SystemClock();
        Assert.Equal(DateTimeKind.Utc, clock.UtcNow.Kind);
        Assert.True(Math.Abs((clock.UtcNow - DateTime.UtcNow).TotalSeconds) < 5);
        foreach (var utc in new[] { new DateTime(2019, 1, 15, 12, 0, 0), new DateTime(2019, 7, 15, 12, 0, 0) })
            Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)), clock.LocalOffsetAt(utc));
        // an Unspecified instant is taken as UTC, not local
        var u = new DateTime(2019, 7, 15, 12, 0, 0, DateTimeKind.Unspecified);
        Assert.Equal(clock.LocalOffsetAt(DateTime.SpecifyKind(u, DateTimeKind.Utc)), clock.LocalOffsetAt(u));
    }

    static void Junction(string link, string target)
    {
        var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                              { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    static void Icacls(string path, string op, string arg)
    {
        var r = TestEnv.Run("icacls.exe", [path, op, arg]);
        Assert.True(r.ExitCode == 0, "icacls failed: " + r.All);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int GetShortPathName(string longPath, StringBuilder shortPath, int bufferLength);
}
