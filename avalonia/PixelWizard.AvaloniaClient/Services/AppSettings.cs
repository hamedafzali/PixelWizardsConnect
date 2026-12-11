using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace PixelWizard.AvaloniaClient.Services;

/// <summary>Small JSON settings store in the user's app-data folder.</summary>
public sealed class AppSettings
{
    public bool OnboardingSeen { get; set; }
    public List<string> RecentHosts   { get; set; } = new();
    public List<string> RecentRouters { get; set; } = new();
    public string LastRouterAddress   { get; set; } = "";

    // AI copilot (expert side). Only the endpoint and model name are kept. The copilot is never remembered as
    // "on" (it starts off every session), and an API key is never written here: it is read from an environment
    // variable at the moment the expert enables the copilot.
    public string AiEndpoint { get; set; } = "";
    public string AiModel    { get; set; } = "";

    /// <summary>
    /// Save each session's event history on this computer (redacted, local only). Off until the person turns it on
    /// (ADR-002; PHASE7-PLAN P7.4). Turning it off stops new files but never deletes old ones: that is a separate,
    /// confirmed action.
    /// </summary>
    public bool PersistTimeline { get; set; }

    /// <summary>Where saved history lives: the app data folder plus "timeline" (beside the settings file).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string TimelineDirectory => Path.Combine(Path.GetDirectoryName(_filePath) ?? Dir, "timeline");

    internal static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PixelWizardConnect");
    private static readonly string DefaultFilePath = Path.Combine(Dir, "settings.json");

    private string _filePath = DefaultFilePath;

    public static AppSettings Load() => Load(DefaultFilePath);

    /// <summary>Loads from, and later saves to, <paramref name="filePath"/> (tests use a temp file).</summary>
    public static AppSettings Load(string filePath)
    {
        AppSettings settings;
        try
        {
            settings = File.Exists(filePath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(filePath)) ?? new AppSettings()
                : new AppSettings();
        }
        catch { settings = new AppSettings(); /* corrupt or missing — start fresh */ }
        settings._filePath = filePath;
        return settings;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            File.WriteAllText(_filePath, JsonSerializer.Serialize(this,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* best effort */ }
    }

    /// <summary>Adds value to the front of a recents list, de-duped, capped at 8.</summary>
    public static void PushRecent(List<string> list, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        list.RemoveAll(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, value);
        while (list.Count > 8) list.RemoveAt(list.Count - 1);
    }
}
