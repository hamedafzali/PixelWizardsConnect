namespace PixelWizard.Core.Collaboration;

/// <summary>A marked moment. Label and Note travel on the wire; Tags are local-only. Notes are Personal data.</summary>
public sealed record Bookmark(
    Guid Id,
    FrameRef Frame,
    ParticipantRole Author,
    DateTime UtcTime,
    string Label,
    string Note,
    IReadOnlyList<string> Tags)
{
    public string? Validate()
    {
        if (!Enum.IsDefined(Author)) return "author role";
        if (!Frame.IsValid) return "frame ref";
        if (CollaborationLimits.CharCount(Label ?? "") > CollaborationLimits.MaxLabelChars) return "label length";
        if (CollaborationLimits.CharCount(Note ?? "") > CollaborationLimits.MaxNoteChars) return "note length";
        return null;
    }
}

/// <summary>Thread-safe bookmarks. Update and remove are author-only; unlike annotations the host has no exception.</summary>
public sealed class BookmarkBook
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Bookmark> _items = new();
    private readonly List<Guid> _order = new();

    public event Action? Changed;

    public int Count { get { lock (_gate) return _items.Count; } }

    public IReadOnlyList<Bookmark> Snapshot()
    {
        lock (_gate) return _order.Select(id => _items[id]).ToArray();
    }

    public Bookmark? Get(Guid id)
    {
        lock (_gate) return _items.TryGetValue(id, out var b) ? b : null;
    }

    public ApplyResult Add(Bookmark b, ParticipantRole actor)
    {
        if (b is null || b.Validate() != null) return ApplyResult.Rejected_Malformed;
        if (b.Author != actor) return ApplyResult.Rejected_NotAuthor;
        b = Normalize(b);
        lock (_gate)
        {
            if (_items.ContainsKey(b.Id)) return ApplyResult.Rejected_Duplicate;
            if (_items.Count >= CollaborationLimits.MaxBookmarks) return ApplyResult.Rejected_Full;
            _items[b.Id] = b;
            _order.Add(b.Id);
        }
        Changed?.Invoke();
        return ApplyResult.Applied;
    }

    public ApplyResult Update(Bookmark b, ParticipantRole actor)
    {
        if (b is null || b.Validate() != null) return ApplyResult.Rejected_Malformed;
        b = Normalize(b);
        lock (_gate)
        {
            if (!_items.TryGetValue(b.Id, out var existing)) return ApplyResult.Rejected_Unknown;
            if (existing.Author != actor || b.Author != actor) return ApplyResult.Rejected_NotAuthor;
            _items[b.Id] = b;
        }
        Changed?.Invoke();
        return ApplyResult.Applied;
    }

    public ApplyResult Remove(Guid id, ParticipantRole actor)
    {
        lock (_gate)
        {
            if (!_items.TryGetValue(id, out var existing)) return ApplyResult.Rejected_Unknown;
            if (existing.Author != actor) return ApplyResult.Rejected_NotAuthor;
            _items.Remove(id);
            _order.Remove(id);
        }
        Changed?.Invoke();
        return ApplyResult.Applied;
    }

    public void Reset()
    {
        bool any;
        lock (_gate) { any = _items.Count > 0; _items.Clear(); _order.Clear(); }
        if (any) Changed?.Invoke();
    }

    private static Bookmark Normalize(Bookmark b) =>
        b with { Label = b.Label ?? "", Note = b.Note ?? "", Tags = b.Tags ?? Array.Empty<string>() };
}
