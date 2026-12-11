using System;
using PixelWizard.Core.Timeline;

namespace PixelWizard.AvaloniaClient.Services;

/// <summary>
/// Opt-in saving of a session timeline. The app layer subscribes to the timeline; the session code is untouched.
/// Nothing is written unless the person turned the setting on, and the store redacts secrets before writing.
/// </summary>
public static class TimelinePersistence
{
    /// <summary>Saved files older than this are removed whenever a new session starts saving.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    /// <returns>The store that was attached, or null when saving is off.</returns>
    public static JsonLinesTimelineStore? AttachIfEnabled(AppSettings settings, ISessionTimeline timeline)
    {
        if (!settings.PersistTimeline) return null;
        try
        {
            var store = new JsonLinesTimelineStore(settings.TimelineDirectory, new SensitivityRedactor(), Retention);
            store.ApplyRetention();
            store.Attach(timeline);
            return store;
        }
        catch { return null; } // saving is a convenience; it must never stop a session
    }
}
