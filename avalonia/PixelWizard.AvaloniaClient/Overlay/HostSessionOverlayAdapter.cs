using PixelWizard.Core.Collaboration;
using PixelWizard.Core.Timeline;
using PixelWizard.Session;

namespace PixelWizard.AvaloniaClient.Overlay;

/// <summary>Presents a <see cref="HostSession"/> to the overlay model. Forwards events with proper unsubscribe.</summary>
public sealed class HostSessionOverlayAdapter : IOverlaySession
{
    private readonly HostSession _s;
    public HostSessionOverlayAdapter(HostSession session) => _s = session;

    public AnnotationBoard Annotations => _s.Annotations;
    public FreezeState Freeze => _s.Freeze;
    public bool IsApproved => _s.IsApproved;
    public ISessionTimeline Timeline => _s.Timeline;

    public event Action AnnotationsChanged { add => _s.AnnotationsChanged += value; remove => _s.AnnotationsChanged -= value; }
    public event Action<FreezeState> FreezeChanged { add => _s.FreezeChanged += value; remove => _s.FreezeChanged -= value; }
    public event Action Disconnected { add => _s.Disconnected += value; remove => _s.Disconnected -= value; }

    public Task<ApplyResult> ClearAllAnnotations() => _s.ClearAllAnnotations();
    public Task<ApplyResult> SetFreeze(bool on, FrameRef? frame = null) => _s.SetFreeze(on, frame);
}
