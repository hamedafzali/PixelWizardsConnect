using PixelWizard.Core.Timeline;
using Xunit;

namespace PixelWizard.Tests;

/// <summary>A fact that is skipped, with the reason shown, where this OS or account cannot create symbolic links.</summary>
public sealed class SymlinkFactAttribute : FactAttribute
{
    public SymlinkFactAttribute()
    {
        var probe = Path.Combine(Path.GetTempPath(), "pw-symprobe-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(probe + ".target", "x");
            File.CreateSymbolicLink(probe + ".link", probe + ".target");
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Skip = "This OS or account cannot create symbolic links, so the link case cannot be set up.";
        }
        finally
        {
            try { File.Delete(probe + ".link"); File.Delete(probe + ".target"); } catch { }
        }
    }
}

/// <summary>
/// Stage 4 QA (P7.4): extra Clear-history safety cases on top of TimelineHistoryTests. A symlink case is skipped with
/// a stated reason where the OS or account cannot create symbolic links.
/// </summary>
public sealed class Stage4QaTimelineHistoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pw-qa-hist-" + Guid.NewGuid().ToString("N"));
    private string Dir => Path.Combine(_root, "timeline");

    public Stage4QaTimelineHistoryTests() => Directory.CreateDirectory(Dir);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static string Name() => Guid.NewGuid().ToString("N") + ".jsonl";

    [SymlinkFact]
    public void ASymlinkWithAMatchingNameIsNotDeletedAndItsOutsideTargetSurvives()
    {
        var outsideDir = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outsideDir);
        var target = Path.Combine(outsideDir, Name());
        File.WriteAllText(target, "precious");
        var link = Path.Combine(Dir, Name());
        try { File.CreateSymbolicLink(link, target); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return; // unreachable in practice: SymlinkFact already skipped the test when links cannot be created
        }
        var regular = Path.Combine(Dir, Name());
        File.WriteAllText(regular, "{}");

        var r = TimelineHistory.Clear(Dir);

        Assert.Equal(new TimelineClearResult(1, 0), r);     // only the regular file
        Assert.False(File.Exists(regular));
        Assert.NotNull(new FileInfo(link).LinkTarget);      // the link entry itself is still there
        Assert.True(File.Exists(target));                    // and what it points at is untouched
        Assert.Equal("precious", File.ReadAllText(target));
        Assert.Equal(0, TimelineHistory.Count(Dir));        // Count agrees: nothing deletable remains
    }

    [SymlinkFact]
    public void ADanglingMatchingSymlinkIsLeftAlone()
    {
        var link = Path.Combine(Dir, Name());
        try { File.CreateSymbolicLink(link, Path.Combine(_root, "does-not-exist")); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return; // unreachable in practice: SymlinkFact already skipped the test when links cannot be created
        }

        var r = TimelineHistory.Clear(Dir);

        Assert.Equal(new TimelineClearResult(0, 0), r);
        Assert.NotNull(new FileInfo(link).LinkTarget);
    }

    [Fact]
    public void AMatchingNamedSubdirectoryAndItsContentsAreUntouched()
    {
        var dirNamed = Path.Combine(Dir, Name());
        Directory.CreateDirectory(dirNamed);
        var inside = Path.Combine(dirNamed, Name());   // a matching file name one level down must not be reached
        File.WriteAllText(inside, "keep");

        var r = TimelineHistory.Clear(Dir);

        Assert.Equal(new TimelineClearResult(0, 0), r);
        Assert.True(Directory.Exists(dirNamed));
        Assert.True(File.Exists(inside));
        Assert.Equal(0, TimelineHistory.Count(Dir));
    }

    [Theory]
    [InlineData("notes.jsonl")]
    [InlineData("0123456789abcdef.jsonl")]                          // hex, but not 32 digits
    [InlineData("0123456789abcdef0123456789abcdef0.jsonl")]         // 33 hex digits
    [InlineData("0123456789abcdef0123456789abcdeg.jsonl")]          // 32 chars, one not hex
    [InlineData("0123456789abcdef0123456789abcdef.JSONL.bak")]
    [InlineData("0123456789abcdef0123456789abcdef.jsonl.bak")]
    [InlineData("0123456789abcdef0123456789abcdef.json")]
    [InlineData("0123456789abcdef0123456789abcdef")]
    [InlineData("1b4e28ba-2fa1-11d2-883f-0016d3cca427.jsonl")]      // dashed GUID form
    [InlineData("{1b4e28ba2fa111d2883f0016d3cca427}.jsonl")]
    [InlineData("settings.json")]
    public void NonMatchingNamesAreUntouched(string name)
    {
        var f = Path.Combine(Dir, name);
        File.WriteAllText(f, "keep");
        var match = Path.Combine(Dir, Name());
        File.WriteAllText(match, "{}");

        var r = TimelineHistory.Clear(Dir);

        Assert.Equal(new TimelineClearResult(1, 0), r);
        Assert.True(File.Exists(f), $"'{name}' must survive Clear");
        Assert.Equal("keep", File.ReadAllText(f));
        Assert.False(File.Exists(match));
    }

    [Fact]
    public void FilesInTheParentFolderAndSiblingsAreUntouched_EvenWithMatchingNames()
    {
        var parentMatch = Path.Combine(_root, Name());        // right pattern, wrong folder
        var parentOther = Path.Combine(_root, "settings.json");
        var siblingDir = Path.Combine(_root, "sibling");
        Directory.CreateDirectory(siblingDir);
        var siblingMatch = Path.Combine(siblingDir, Name());
        foreach (var f in new[] { parentMatch, parentOther, siblingMatch }) File.WriteAllText(f, "keep");
        var mine = Path.Combine(Dir, Name());
        File.WriteAllText(mine, "{}");

        var r = TimelineHistory.Clear(Dir);

        Assert.Equal(new TimelineClearResult(1, 0), r);
        Assert.False(File.Exists(mine));
        Assert.True(File.Exists(parentMatch));
        Assert.True(File.Exists(parentOther));
        Assert.True(File.Exists(siblingMatch));
        Assert.True(Directory.Exists(Dir));                    // the folder itself is not removed
    }

    [Fact]
    public void ADotDotPathSegmentDoesNotWidenTheDeletion()
    {
        // A caller passing "<folder>/nested/.." still means that folder; it never reaches the parent.
        var parentMatch = Path.Combine(_root, Name());
        File.WriteAllText(parentMatch, "keep");
        Directory.CreateDirectory(Path.Combine(Dir, "nested"));
        var mine = Path.Combine(Dir, Name());
        File.WriteAllText(mine, "{}");

        var r = TimelineHistory.Clear(Path.Combine(Dir, "nested", ".."));

        Assert.Equal(new TimelineClearResult(1, 0), r);
        Assert.False(File.Exists(mine));
        Assert.True(File.Exists(parentMatch));
    }
}
