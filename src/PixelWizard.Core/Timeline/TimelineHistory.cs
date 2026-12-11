namespace PixelWizard.Core.Timeline;

/// <summary>What <see cref="TimelineHistory.Clear"/> did. A failure is counted, never thrown.</summary>
public sealed record TimelineClearResult(int Deleted, int Failed);

/// <summary>Housekeeping for the files <see cref="JsonLinesTimelineStore"/> writes.</summary>
public static class TimelineHistory
{
    /// <summary>
    /// Deletes saved session history in <paramref name="directory"/>: only regular files directly inside it whose
    /// name is the store's own (32 hex digits plus ".jsonl"). Symbolic links and other reparse points are skipped and
    /// never followed, subfolders are not entered, and nothing outside the folder is touched. A missing folder is zero.
    /// </summary>
    public static TimelineClearResult Clear(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return new TimelineClearResult(0, 0);

        int deleted = 0, failed = 0;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(directory, "*.jsonl", SearchOption.TopDirectoryOnly).ToList(); }
        catch { return new TimelineClearResult(0, 1); }

        foreach (var file in files)
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _)) continue;
            try
            {
                var info = new FileInfo(file);
                // A link (to a file or a folder) is not ours to delete through; the entry itself is left alone.
                if (info.LinkTarget != null || (info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if ((info.Attributes & FileAttributes.Directory) != 0) continue;
                info.Delete();
                deleted++;
            }
            catch { failed++; }
        }
        return new TimelineClearResult(deleted, failed);
    }

    /// <summary>Counts the files <see cref="Clear"/> would delete, for a confirm step that says how much is stored.</summary>
    public static int Count(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return 0;
        try
        {
            return Directory.EnumerateFiles(directory, "*.jsonl", SearchOption.TopDirectoryOnly)
                .Count(f => Guid.TryParseExact(Path.GetFileNameWithoutExtension(f), "N", out _)
                            && new FileInfo(f) is { LinkTarget: null } i && (i.Attributes & FileAttributes.ReparsePoint) == 0);
        }
        catch { return 0; }
    }
}
