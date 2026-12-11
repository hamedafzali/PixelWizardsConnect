using PixelWizard.Core.Timeline;
using Xunit;

namespace PixelWizard.Tests;

public sealed class TimelineHistoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pw-hist-" + Guid.NewGuid().ToString("N"));
    private string Dir => Path.Combine(_root, "timeline");

    public TimelineHistoryTests() => Directory.CreateDirectory(Dir);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static string Name() => Guid.NewGuid().ToString("N") + ".jsonl";

    [Fact]
    public void DeletesOnlyFilesMatchingTheStoresPattern()
    {
        var a = Path.Combine(Dir, Name());
        var b = Path.Combine(Dir, Name());
        File.WriteAllText(a, "{}");
        File.WriteAllText(b, "{}");
        var notes = Path.Combine(Dir, "notes.txt");
        var other = Path.Combine(Dir, "other.jsonl");
        var dashed = Path.Combine(Dir, Guid.NewGuid().ToString("D") + ".jsonl");
        foreach (var f in new[] { notes, other, dashed }) File.WriteAllText(f, "keep");

        var r = TimelineHistory.Clear(Dir);

        Assert.Equal(new TimelineClearResult(2, 0), r);
        Assert.False(File.Exists(a));
        Assert.False(File.Exists(b));
        Assert.True(File.Exists(notes));
        Assert.True(File.Exists(other));
        Assert.True(File.Exists(dashed));
    }

    [Fact]
    public void CountMatchesWhatClearWouldDelete()
    {
        File.WriteAllText(Path.Combine(Dir, Name()), "{}");
        File.WriteAllText(Path.Combine(Dir, "x.txt"), "keep");
        Assert.Equal(1, TimelineHistory.Count(Dir));
    }

    [Fact]
    public void SubdirectoriesAreNotEnteredOrDeleted()
    {
        var sub = Path.Combine(Dir, "nested");
        Directory.CreateDirectory(sub);
        var inner = Path.Combine(sub, Name());
        File.WriteAllText(inner, "keep");
        // A directory that happens to carry a matching name is also left alone.
        var dirNamed = Path.Combine(Dir, Name());
        Directory.CreateDirectory(dirNamed);

        var r = TimelineHistory.Clear(Dir);

        Assert.Equal(0, r.Deleted);
        Assert.True(File.Exists(inner));
        Assert.True(Directory.Exists(sub));
        Assert.True(Directory.Exists(dirNamed));
    }

    [Fact]
    public void ASymlinkToAFileOutsideTheFolderIsNotFollowedOrDeleted()
    {
        var outside = Path.Combine(_root, "precious.txt");
        File.WriteAllText(outside, "precious");
        var link = Path.Combine(Dir, Name());
        try { File.CreateSymbolicLink(link, outside); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return; // symlink creation is not permitted here; nothing to verify
        }

        var r = TimelineHistory.Clear(Dir);

        Assert.Equal(0, r.Deleted);
        Assert.True(File.Exists(outside));
        Assert.Equal("precious", File.ReadAllText(outside));
    }

    [Fact]
    public void ASymlinkToAFolderOutsideIsNotFollowed()
    {
        var outsideDir = Path.Combine(_root, "elsewhere");
        Directory.CreateDirectory(outsideDir);
        var victim = Path.Combine(outsideDir, Name());
        File.WriteAllText(victim, "precious");
        try { Directory.CreateSymbolicLink(Path.Combine(Dir, "link"), outsideDir); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return;
        }

        var r = TimelineHistory.Clear(Dir);

        Assert.Equal(0, r.Deleted);
        Assert.True(File.Exists(victim));
    }

    [Fact]
    public void AMissingFolderMeansZero()
    {
        Assert.Equal(new TimelineClearResult(0, 0), TimelineHistory.Clear(Path.Combine(_root, "nope")));
        Assert.Equal(new TimelineClearResult(0, 0), TimelineHistory.Clear(""));
        Assert.Equal(0, TimelineHistory.Count(Path.Combine(_root, "nope")));
    }

    [Fact]
    public void ALockedOrReadOnlyFailureIsCountedNotThrown()
    {
        if (OperatingSystem.IsWindows())
        {
            var f = Path.Combine(Dir, Name());
            File.WriteAllText(f, "{}");
            using var held = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None);
            var r = TimelineHistory.Clear(Dir);
            Assert.Equal(new TimelineClearResult(0, 1), r);
        }
        else
        {
            // POSIX: a file in a read-only folder cannot be unlinked.
            var f = Path.Combine(Dir, Name());
            File.WriteAllText(f, "{}");
            var mode = File.GetUnixFileMode(Dir);
            try
            {
                File.SetUnixFileMode(Dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                if (Environment.UserName == "root") return;
                var r = TimelineHistory.Clear(Dir);
                Assert.Equal(new TimelineClearResult(0, 1), r);
            }
            finally { File.SetUnixFileMode(Dir, mode); }
        }
    }
}
