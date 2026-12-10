namespace PixelWizard.Core.Timeline;

public interface ITimelineRedactor
{
    SessionEvent Redact(SessionEvent e);
}

/// <summary>Blanks the content of Secret events (keys kept); Public and Personal stay as-is (local-first).</summary>
public sealed class SensitivityRedactor : ITimelineRedactor
{
    public const string Placeholder = "[redacted]";

    public SessionEvent Redact(SessionEvent e)
    {
        if (e.Sensitivity != SessionEventSensitivity.Secret) return e;
        var fields = new Dictionary<string, string>(e.Fields.Count);
        foreach (var kv in e.Fields) fields[kv.Key] = Placeholder;
        return e with { Message = Placeholder, Fields = fields };
    }
}
