namespace PixelWizard.Core.Collaboration;

public enum FrameRefKind : byte
{
    /// <summary>StreamFrame SequenceNumber (JPEG / media-jpeg path).</summary>
    SequenceNumber = 1,
    /// <summary>RTP timestamp (90 kHz) of an H.264 access unit.</summary>
    RtpTimestamp = 2,
}

/// <summary>Names one exact frame of one stream (ADR-002 B2). Six bytes on the wire.</summary>
public readonly record struct FrameRef(byte StreamId, FrameRefKind Kind, uint Value)
{
    public static bool IsValidKind(FrameRefKind kind) => kind is FrameRefKind.SequenceNumber or FrameRefKind.RtpTimestamp;

    public bool IsValid => IsValidKind(Kind);

    /// <summary>Compact, content-free text used in timeline fields.</summary>
    public override string ToString() => $"{StreamId}/{(byte)Kind}/{Value}";
}
