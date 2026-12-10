namespace PixelWizard.Core.Collaboration;

/// <summary>
/// Optional world pose for an annotation (ADR-001): a 4x4 camera transform plus intrinsics (fx, fy, cx, cy).
/// Unused by <see cref="ScreenSpaceResolver"/>. Value semantics: <see cref="Create"/> copies the inputs
/// and equality compares contents.
/// </summary>
public readonly record struct Pose
{
    public const int TransformLength = 16;
    public const int IntrinsicsLength = 4;

    private readonly float[]? _transform;
    private readonly float[]? _intrinsics;

    private Pose(float[] transform, float[] intrinsics)
    {
        _transform = transform;
        _intrinsics = intrinsics;
    }

    public ReadOnlyMemory<float> Transform => _transform ?? new float[TransformLength];
    public ReadOnlyMemory<float> Intrinsics => _intrinsics ?? new float[IntrinsicsLength];

    public static Pose Create(ReadOnlySpan<float> transform, ReadOnlySpan<float> intrinsics)
    {
        if (transform.Length != TransformLength) throw new ArgumentException("Transform must have 16 values.", nameof(transform));
        if (intrinsics.Length != IntrinsicsLength) throw new ArgumentException("Intrinsics must have 4 values.", nameof(intrinsics));
        return new Pose(transform.ToArray(), intrinsics.ToArray());
    }

    public bool Equals(Pose other) =>
        Transform.Span.SequenceEqual(other.Transform.Span) && Intrinsics.Span.SequenceEqual(other.Intrinsics.Span);

    public override int GetHashCode()
    {
        var h = new HashCode();
        foreach (var f in Transform.Span) h.Add(f);
        foreach (var f in Intrinsics.Span) h.Add(f);
        return h.ToHashCode();
    }
}
