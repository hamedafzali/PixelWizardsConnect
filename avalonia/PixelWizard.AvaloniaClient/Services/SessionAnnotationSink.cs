using System;
using System.Threading.Tasks;
using PixelWizard.Core.Collaboration;
using PixelWizard.Session;

namespace PixelWizard.AvaloniaClient.Services;

/// <summary>Adapts the viewer session's annotation calls (gated by approval and the peer's features) to the toolbar's sink.</summary>
public sealed class SessionAnnotationSink : IAnnotationSink
{
    private readonly Func<ViewerSession?> _session;
    public SessionAnnotationSink(Func<ViewerSession?> session) => _session = session;

    public Task<ApplyResult> AddAsync(Annotation annotation) =>
        _session() is { IsConnected: true } s ? s.AddAnnotationAsync(annotation) : Task.FromResult(ApplyResult.Rejected_Unavailable);

    public Task<ApplyResult> RemoveAsync(Guid id) =>
        _session() is { IsConnected: true } s ? s.RemoveAnnotationAsync(id) : Task.FromResult(ApplyResult.Rejected_Unavailable);

    public Task<ApplyResult> ClearAllAsync() =>
        _session() is { IsConnected: true } s ? s.ClearAllAnnotationsAsync() : Task.FromResult(ApplyResult.Rejected_Unavailable);
}
