namespace PixelWizard.Core.Collaboration;

public enum ApplyResult
{
    Applied,
    Rejected_NotAuthor,
    Rejected_Unknown,
    Rejected_Duplicate,
    Rejected_Malformed,
    Rejected_Full,
    /// <summary>Session-level: collaboration is not negotiated or the session is not approved/connected.</summary>
    Rejected_Unavailable,
}
