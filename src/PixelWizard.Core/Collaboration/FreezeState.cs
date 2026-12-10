namespace PixelWizard.Core.Collaboration;

/// <summary>Shared freeze-frame state: both peers show the same <see cref="Frame"/> while frozen.</summary>
public readonly record struct FreezeState(bool IsFrozen, FrameRef? Frame, ParticipantRole? Initiator)
{
    public static FreezeState Off => new(false, null, null);

    public static FreezeState On(FrameRef frame, ParticipantRole initiator) => new(true, frame, initiator);
}
