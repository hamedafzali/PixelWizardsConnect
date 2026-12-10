namespace PixelWizard.Core.Collaboration;

/// <summary>
/// Thread-safe annotation state with ADR-002 B3 ownership. Add needs a new id and the actor must be the
/// author; update and remove apply to the actor's own annotations, except that the host may remove any;
/// clear-all by either role removes everything. Laser annotations are kept for rendering but flagged
/// ephemeral and excluded from <see cref="SnapshotPersistent"/>.
/// </summary>
public sealed class AnnotationBoard
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Annotation> _items = new();
    private readonly List<Guid> _order = new();

    public event Action? Changed;

    public int Count { get { lock (_gate) return _items.Count; } }

    public IReadOnlyList<Annotation> Snapshot()
    {
        lock (_gate) return _order.Select(id => _items[id]).ToArray();
    }

    /// <summary>Everything except ephemeral (laser) annotations: the only thing that may ever be stored.</summary>
    public IReadOnlyList<Annotation> SnapshotPersistent() => Snapshot().Where(a => !a.IsEphemeral).ToArray();

    public Annotation? Get(Guid id)
    {
        lock (_gate) return _items.TryGetValue(id, out var a) ? a : null;
    }

    public ApplyResult Add(Annotation a, ParticipantRole actor)
    {
        if (a is null || a.Validate() != null) return ApplyResult.Rejected_Malformed;
        if (a.Author != actor) return ApplyResult.Rejected_NotAuthor;
        lock (_gate)
        {
            if (_items.ContainsKey(a.Id)) return ApplyResult.Rejected_Duplicate;
            if (_items.Count >= CollaborationLimits.MaxAnnotations) return ApplyResult.Rejected_Full;
            _items[a.Id] = a;
            _order.Add(a.Id);
        }
        Changed?.Invoke();
        return ApplyResult.Applied;
    }

    public ApplyResult Update(Annotation a, ParticipantRole actor)
    {
        if (a is null || a.Validate() != null) return ApplyResult.Rejected_Malformed;
        lock (_gate)
        {
            if (!_items.TryGetValue(a.Id, out var existing)) return ApplyResult.Rejected_Unknown;
            if (existing.Author != actor || a.Author != actor) return ApplyResult.Rejected_NotAuthor;
            _items[a.Id] = a;
        }
        Changed?.Invoke();
        return ApplyResult.Applied;
    }

    public ApplyResult Remove(Guid id, ParticipantRole actor)
    {
        lock (_gate)
        {
            if (!_items.TryGetValue(id, out var existing)) return ApplyResult.Rejected_Unknown;
            if (existing.Author != actor && actor != ParticipantRole.Host) return ApplyResult.Rejected_NotAuthor;
            _items.Remove(id);
            _order.Remove(id);
        }
        Changed?.Invoke();
        return ApplyResult.Applied;
    }

    /// <summary>Removes every annotation regardless of author; either role may do it.</summary>
    public ApplyResult ClearAll(ParticipantRole actor)
    {
        Reset();
        return ApplyResult.Applied;
    }

    /// <summary>Drops everything (new connection). Same effect as clear-all, not an op.</summary>
    public void Reset()
    {
        bool any;
        lock (_gate) { any = _items.Count > 0; _items.Clear(); _order.Clear(); }
        if (any) Changed?.Invoke();
    }
}
