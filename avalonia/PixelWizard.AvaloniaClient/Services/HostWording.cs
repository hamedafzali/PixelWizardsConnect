namespace PixelWizard.AvaloniaClient.Services;

/// <summary>
/// Plain-language host status for the Calm Helper (DESIGN-SYSTEM 6a): no jargon, says whether anyone can
/// see the screen right now, and never names codecs, transports or protocol steps.
/// </summary>
public static class HostWording
{
    public const string NotSharing = "You are not sharing your screen.";
    public const string Waiting    = "Waiting for someone to connect. Nobody can see your screen yet.";
    public const string Sharing    = "Your screen is being shared.";
    public const string Refused    = "A connection was stopped. Nobody can see your screen.";
    public const string Ended      = "The other person left. Nobody can see your screen.";

    /// <summary>P7.5: shown while the capture withholds frames until its own overlay and badge windows are excluded (fail closed).</summary>
    public const string CaptureWithheld =
        "Sharing is paused. PixelWizard is making sure its own windows stay out of the picture. Your helper sees a still screen until this clears.";

    public static string Plain(string hostStatus, bool hostRunning)
    {
        if (!hostRunning) return NotSharing;
        var s = hostStatus ?? "";
        if (s.StartsWith("Client connected", StringComparison.Ordinal)) return Sharing;
        if (s.StartsWith("Connection denied", StringComparison.Ordinal)
            || s.StartsWith("Rejected", StringComparison.Ordinal)
            || s.StartsWith("Bad ", StringComparison.Ordinal)
            || s.StartsWith("Malformed", StringComparison.Ordinal)
            || s.Contains("incompatible", StringComparison.Ordinal)) return Refused;
        if (s.StartsWith("Client disconnected", StringComparison.Ordinal)) return Ended;
        return Waiting;
    }

    /// <summary>True while the person at this computer must be able to see that someone is watching.</summary>
    public static bool IsSharing(string hostStatus, bool hostRunning) =>
        hostRunning && (hostStatus ?? "").StartsWith("Client connected", StringComparison.Ordinal);
}
