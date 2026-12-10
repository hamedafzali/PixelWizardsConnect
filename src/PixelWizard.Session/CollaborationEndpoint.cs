using System;
using System.Collections.Generic;
using System.IO;
using PixelWizard.Core.Collaboration;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;

namespace PixelWizard.Session;

/// <summary>What a local collaboration action did, and the message to send when it applied.</summary>
internal readonly record struct CollabOutcome(ApplyResult Result, NetworkMessage? Message);

/// <summary>
/// Collaboration state and rules shared by <see cref="HostSession"/> and <see cref="ViewerSession"/>:
/// the three stores, applying messages from the peer, and building messages for local actions.
/// It knows nothing about input and never touches the transport; the sessions decide when collaboration
/// is available (negotiated, approved, connected) and do the sending.
///
/// The author of every received op is the peer's session role, never the authorRole byte. A message whose
/// authorRole disagrees is malformed: it is dropped and a Warning is recorded, the connection stays up.
/// Timeline entries carry ids, shapes, roles and frame refs only. Annotation text and bookmark labels and
/// notes (Personal data) are never written to the timeline, and annotation updates are not logged at all.
/// </summary>
internal sealed class CollaborationEndpoint
{
    private readonly ParticipantRole _self;
    private readonly ISessionTimeline _timeline;
    private readonly object _freezeGate = new();
    private FreezeState _freeze = FreezeState.Off;
    // Marker ids seen this session, so a repeated id is ignored. Bounded: a peer cannot grow it without limit.
    private readonly object _markerGate = new();
    private readonly HashSet<Guid> _markerIds = new();
    public const int MaxMarkers = 1000;

    public CollaborationEndpoint(ParticipantRole self, ISessionTimeline timeline)
    {
        _self = self;
        _timeline = timeline;
    }

    public AnnotationBoard Annotations { get; } = new();
    public BookmarkBook Bookmarks { get; } = new();
    public event Action<FreezeState>? FreezeChanged;

    public FreezeState Freeze { get { lock (_freezeGate) return _freeze; } }

    private ParticipantRole Peer => _self == ParticipantRole.Host ? ParticipantRole.Viewer : ParticipantRole.Host;

    public void Reset()
    {
        Annotations.Reset();
        Bookmarks.Reset();
        SetFreezeState(FreezeState.Off, log: false);
        lock (_markerGate) _markerIds.Clear();
    }

    // ---- timeline ----

    private static SessionEventSource Src(ParticipantRole r) =>
        r == ParticipantRole.Host ? SessionEventSource.Host : SessionEventSource.Viewer;

    private void Log(ParticipantRole by, SessionEventKind kind, SessionEventSeverity sev, string message,
        SessionEventSensitivity sens, Dictionary<string, string> fields)
    {
        try { _timeline.Append(Src(by), kind, sev, sens, message, fields); } catch { }
    }

    private void Reject(MessageType type, string reason)
    {
        Log(Peer, SessionEventKind.CollaborationMessageRejected, SessionEventSeverity.Warning,
            "Collaboration message rejected", SessionEventSensitivity.Public,
            new Dictionary<string, string> { ["type"] = type.ToString(), ["sender"] = Peer.ToString(), ["reason"] = reason });
    }

    private static Dictionary<string, string> AnnotationFields(Annotation a) => new()
    {
        ["id"] = a.Id.ToString(),
        ["shape"] = a.Shape.ToString(),
        ["author"] = a.Author.ToString(),
        ["frame"] = a.Frame.ToString(),
    };

    private static Dictionary<string, string> BookmarkFields(Bookmark b) => new()
    {
        ["id"] = b.Id.ToString(),
        ["author"] = b.Author.ToString(),
        ["frame"] = b.Frame.ToString(),
    };

    // ---- wire <-> model ----

    private static FrameRef ToCore(WireFrameRef f) => new(f.StreamId, (FrameRefKind)f.RefKind, f.Value);
    private static WireFrameRef ToWire(FrameRef f) => new(f.StreamId, (byte)f.Kind, f.Value);
    private static CollabRole ToWire(ParticipantRole r) => (CollabRole)(byte)r;

    private static Annotation ToCore(AnnotationOpMessage m, ParticipantRole author)
    {
        Pose? pose = m.Pose == null ? null : Pose.Create(m.Pose.AsSpan(0, 16), m.Pose.AsSpan(16, 4));
        return new Annotation(m.Id, author, ToCore(m.Frame), (AnnotationShape)m.Shape, m.ColorIndex, m.WidthPx, pose, m.Points, m.Text);
    }

    private static AnnotationOpMessage ToWire(AnnotationOpKind op, Annotation a)
    {
        float[]? pose = null;
        if (a.Pose is { } p)
        {
            pose = new float[20];
            p.Transform.Span.CopyTo(pose.AsSpan(0, 16));
            p.Intrinsics.Span.CopyTo(pose.AsSpan(16, 4));
        }
        return new AnnotationOpMessage
        {
            Op = op, Id = a.Id, AuthorRole = ToWire(a.Author), Frame = ToWire(a.Frame), Shape = (byte)a.Shape,
            ColorIndex = a.ColorIndex, WidthPx = a.WidthPx, Ephemeral = a.IsEphemeral, Pose = pose,
            Points = a.Points.ToArray(), Text = a.Text ?? ""
        };
    }

    private static Bookmark ToCore(BookmarkOpMessage m, ParticipantRole author, IReadOnlyList<string> tags) =>
        new(m.Id, ToCore(m.Frame), author, new DateTime(m.UtcTicks, DateTimeKind.Utc), m.Label, m.Note, tags);

    private static BookmarkOpMessage ToWire(BookmarkOpKind op, Bookmark b) => new()
    {
        Op = op, Id = b.Id, Frame = ToWire(b.Frame), AuthorRole = ToWire(b.Author),
        UtcTicks = b.UtcTime.ToUniversalTime().Ticks, Label = b.Label ?? "", Note = b.Note ?? ""
    };

    private static NetworkMessage Msg(MessageType type, byte[] data) => new() { Type = type, Data = data };

    // ---- inbound ----

    /// <summary>Applies one message from the peer. Malformed or disallowed input is dropped and recorded; never throws for bad input.</summary>
    public void Receive(NetworkMessage msg)
    {
        try
        {
            switch (MessageDispatch.ClassifyCollaboration(msg.Type))
            {
                case CollaborationDispatchAction.Annotation: ReceiveAnnotation(AnnotationOpMessage.Deserialize(msg.Data)); break;
                case CollaborationDispatchAction.Freeze: ReceiveFreeze(FreezeFrameMessage.Deserialize(msg.Data)); break;
                case CollaborationDispatchAction.Bookmark: ReceiveBookmark(BookmarkOpMessage.Deserialize(msg.Data)); break;
                case CollaborationDispatchAction.Marker: ReceiveMarker(TimelineMarkerMessage.Deserialize(msg.Data)); break;
            }
        }
        catch (InvalidDataException ex)
        {
            Reject(msg.Type, ex.Message);
        }
        catch (EndOfStreamException)
        {
            Reject(msg.Type, "truncated");
        }
    }

    private void ReceiveAnnotation(AnnotationOpMessage m)
    {
        var peer = Peer;
        switch (m.Op)
        {
            case AnnotationOpKind.Add:
            case AnnotationOpKind.Update:
            {
                if (m.AuthorRole != ToWire(peer)) { Reject(MessageType.AnnotationOp, "authorRole does not match sender role"); return; }
                var a = ToCore(m, peer);
                var r = m.Op == AnnotationOpKind.Add ? Annotations.Add(a, peer) : Annotations.Update(a, peer);
                if (r != ApplyResult.Applied) { Reject(MessageType.AnnotationOp, r.ToString()); return; }
                if (m.Op == AnnotationOpKind.Add)
                    Log(peer, SessionEventKind.AnnotationAdded, SessionEventSeverity.Info, "Annotation added",
                        SessionEventSensitivity.Public, AnnotationFields(a));
                break;
            }
            case AnnotationOpKind.Remove:
            {
                var existing = Annotations.Get(m.Id);
                var r = Annotations.Remove(m.Id, peer);
                if (r != ApplyResult.Applied || existing == null) { Reject(MessageType.AnnotationOp, r.ToString()); return; }
                var f = AnnotationFields(existing);
                f["removedBy"] = peer.ToString();
                Log(peer, SessionEventKind.AnnotationRemoved, SessionEventSeverity.Info, "Annotation removed", SessionEventSensitivity.Public, f);
                break;
            }
            case AnnotationOpKind.ClearAll:
            {
                int count = Annotations.Count;
                Annotations.ClearAll(peer);
                Log(peer, SessionEventKind.AnnotationsCleared, SessionEventSeverity.Info, "Annotations cleared",
                    SessionEventSensitivity.Public, new() { ["count"] = count.ToString(), ["by"] = peer.ToString() });
                break;
            }
        }
    }

    private void ReceiveFreeze(FreezeFrameMessage m)
    {
        if (m.InitiatorRole != ToWire(Peer)) { Reject(MessageType.FreezeFrame, "initiatorRole does not match sender role"); return; }
        SetFreezeState(m.IsOn ? FreezeState.On(ToCore(m.Frame), Peer) : new FreezeState(false, null, Peer), log: true);
    }

    private void ReceiveBookmark(BookmarkOpMessage m)
    {
        var peer = Peer;
        switch (m.Op)
        {
            case BookmarkOpKind.Add:
            case BookmarkOpKind.Update:
            {
                if (m.AuthorRole != ToWire(peer)) { Reject(MessageType.BookmarkOp, "authorRole does not match sender role"); return; }
                // Tags are local-only: an update from the peer must not wipe the ones kept here.
                var tags = Bookmarks.Get(m.Id)?.Tags ?? Array.Empty<string>();
                var b = ToCore(m, peer, tags);
                var r = m.Op == BookmarkOpKind.Add ? Bookmarks.Add(b, peer) : Bookmarks.Update(b, peer);
                if (r != ApplyResult.Applied) { Reject(MessageType.BookmarkOp, r.ToString()); return; }
                LogBookmark(peer, m.Op == BookmarkOpKind.Add ? SessionEventKind.BookmarkAdded : SessionEventKind.BookmarkUpdated, b);
                break;
            }
            case BookmarkOpKind.Remove:
            {
                var existing = Bookmarks.Get(m.Id);
                var r = Bookmarks.Remove(m.Id, peer);
                if (r != ApplyResult.Applied || existing == null) { Reject(MessageType.BookmarkOp, r.ToString()); return; }
                LogBookmark(peer, SessionEventKind.BookmarkRemoved, existing);
                break;
            }
        }
    }

    private void ReceiveMarker(TimelineMarkerMessage m)
    {
        // The author is the sender's session role; the payload carries none.
        if (string.IsNullOrWhiteSpace(m.Text)) { Reject(MessageType.TimelineMarker, "empty marker text"); return; }
        var r = RegisterMarker(m.Id);
        if (r == ApplyResult.Rejected_Duplicate) return; // ignored
        if (r != ApplyResult.Applied) { Reject(MessageType.TimelineMarker, r.ToString()); return; }
        LogMarker(Peer, m.Id, m.UtcTicks, m.Text);
    }

    private ApplyResult RegisterMarker(Guid id)
    {
        lock (_markerGate)
        {
            if (_markerIds.Contains(id)) return ApplyResult.Rejected_Duplicate;
            if (_markerIds.Count >= MaxMarkers) return ApplyResult.Rejected_Full;
            _markerIds.Add(id);
            return ApplyResult.Applied;
        }
    }

    // Marker text is user-typed, so it is Personal and lives in Fields["text"] only, never in Message.
    private void LogMarker(ParticipantRole author, Guid id, long utcTicks, string text) =>
        Log(author, SessionEventKind.TimelineMarker, SessionEventSeverity.Info, "Timeline marker",
            SessionEventSensitivity.Personal, new Dictionary<string, string>
            {
                ["id"] = id.ToString(),
                ["author"] = author.ToString(),
                ["utc"] = new DateTime(utcTicks, DateTimeKind.Utc).ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["text"] = text,
            });

    private void LogBookmark(ParticipantRole by, SessionEventKind kind, Bookmark b) =>
        Log(by, kind, SessionEventSeverity.Info, kind.ToString(), SessionEventSensitivity.Personal, BookmarkFields(b));

    private void SetFreezeState(FreezeState next, bool log)
    {
        lock (_freezeGate)
        {
            if (_freeze.IsFrozen == next.IsFrozen && _freeze.Frame == next.Frame) { _freeze = next; return; }
            _freeze = next;
        }
        if (log)
        {
            var f = new Dictionary<string, string>
            {
                ["state"] = next.IsFrozen ? "on" : "off",
                ["initiator"] = (next.Initiator ?? _self).ToString(),
            };
            if (next.Frame is { } fr) f["frame"] = fr.ToString();
            Log(next.Initiator ?? _self, SessionEventKind.FreezeChanged, SessionEventSeverity.Info, "Freeze changed",
                SessionEventSensitivity.Public, f);
        }
        FreezeChanged?.Invoke(next);
    }

    // ---- local actions ----

    private static CollabOutcome No(ApplyResult r) => new(r, null);

    public CollabOutcome AddAnnotation(Annotation a)
    {
        a = a with { Author = _self };
        var r = Annotations.Add(a, _self);
        if (r != ApplyResult.Applied) return No(r);
        Log(_self, SessionEventKind.AnnotationAdded, SessionEventSeverity.Info, "Annotation added", SessionEventSensitivity.Public, AnnotationFields(a));
        return new(r, Msg(MessageType.AnnotationOp, ToWire(AnnotationOpKind.Add, a).Serialize()));
    }

    public CollabOutcome UpdateAnnotation(Annotation a)
    {
        a = a with { Author = _self };
        var r = Annotations.Update(a, _self);
        return r != ApplyResult.Applied ? No(r) : new(r, Msg(MessageType.AnnotationOp, ToWire(AnnotationOpKind.Update, a).Serialize()));
    }

    public CollabOutcome RemoveAnnotation(Guid id)
    {
        var existing = Annotations.Get(id);
        var r = Annotations.Remove(id, _self);
        if (r != ApplyResult.Applied || existing == null) return No(r);
        var f = AnnotationFields(existing);
        f["removedBy"] = _self.ToString();
        Log(_self, SessionEventKind.AnnotationRemoved, SessionEventSeverity.Info, "Annotation removed", SessionEventSensitivity.Public, f);
        return new(r, Msg(MessageType.AnnotationOp, AnnotationOpMessage.Remove(id).Serialize()));
    }

    public CollabOutcome ClearAllAnnotations()
    {
        int count = Annotations.Count;
        Annotations.ClearAll(_self);
        Log(_self, SessionEventKind.AnnotationsCleared, SessionEventSeverity.Info, "Annotations cleared",
            SessionEventSensitivity.Public, new() { ["count"] = count.ToString(), ["by"] = _self.ToString() });
        return new(ApplyResult.Applied, Msg(MessageType.AnnotationOp, AnnotationOpMessage.ClearAll().Serialize()));
    }

    public CollabOutcome SetFreeze(bool on, FrameRef? frame)
    {
        if (on && (frame is not { } fr || !fr.IsValid)) return No(ApplyResult.Rejected_Malformed);
        SetFreezeState(on ? FreezeState.On(frame!.Value, _self) : new FreezeState(false, null, _self), log: true);
        var m = new FreezeFrameMessage
        {
            IsOn = on, Frame = on ? ToWire(frame!.Value) : default, InitiatorRole = ToWire(_self)
        };
        return new(ApplyResult.Applied, Msg(MessageType.FreezeFrame, m.Serialize()));
    }

    public CollabOutcome AddBookmark(Bookmark b)
    {
        b = b with { Author = _self };
        var r = Bookmarks.Add(b, _self);
        if (r != ApplyResult.Applied) return No(r);
        LogBookmark(_self, SessionEventKind.BookmarkAdded, b);
        return new(r, Msg(MessageType.BookmarkOp, ToWire(BookmarkOpKind.Add, b).Serialize()));
    }

    public CollabOutcome UpdateBookmark(Bookmark b)
    {
        b = b with { Author = _self };
        var r = Bookmarks.Update(b, _self);
        if (r != ApplyResult.Applied) return No(r);
        LogBookmark(_self, SessionEventKind.BookmarkUpdated, b);
        return new(r, Msg(MessageType.BookmarkOp, ToWire(BookmarkOpKind.Update, b).Serialize()));
    }

    public CollabOutcome RemoveBookmark(Guid id)
    {
        var existing = Bookmarks.Get(id);
        var r = Bookmarks.Remove(id, _self);
        if (r != ApplyResult.Applied || existing == null) return No(r);
        LogBookmark(_self, SessionEventKind.BookmarkRemoved, existing);
        return new(r, Msg(MessageType.BookmarkOp, BookmarkOpMessage.Remove(id).Serialize()));
    }

    public CollabOutcome AddMarker(string text, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(text)) return No(ApplyResult.Rejected_Malformed);
        var m = new TimelineMarkerMessage { Id = Guid.NewGuid(), UtcTicks = utcNow.ToUniversalTime().Ticks, Text = text };
        byte[] data;
        try { data = m.Serialize(); }
        catch (InvalidDataException) { return No(ApplyResult.Rejected_Malformed); }
        var r = RegisterMarker(m.Id);
        if (r != ApplyResult.Applied) return No(r);
        LogMarker(_self, m.Id, m.UtcTicks, text);
        return new(r, Msg(MessageType.TimelineMarker, data));
    }
}
