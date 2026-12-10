using System;
using System.IO;
using System.Text;

namespace PixelWizard.Protocol
{
    /// <summary>Author / initiator role byte on the wire: 1 = host, 2 = viewer. Not the Hello <see cref="PeerRole"/>.</summary>
    public enum CollabRole : byte
    {
        Host = 1,
        Viewer = 2
    }

    public enum AnnotationOpKind : byte
    {
        Add = 1,
        Update = 2,
        Remove = 3,
        ClearAll = 4
    }

    public enum BookmarkOpKind : byte
    {
        Add = 1,
        Update = 2,
        Remove = 3
    }

    /// <summary>The 6-byte FrameRef: [StreamId][RefKind][uint32 Value LE]. RefKind 1 = StreamFrame sequence, 2 = RTP timestamp.</summary>
    public readonly record struct WireFrameRef(byte StreamId, byte RefKind, uint Value)
    {
        public const int Size = 6;
        public bool IsValidKind => RefKind == 1 || RefKind == 2;
    }

    /// <summary>
    /// Shared bounds and primitives for the collaboration messages (docs/PROTOCOL.md). Every
    /// length is checked against the bytes that remain and against its stated maximum, and every
    /// failure is an <see cref="InvalidDataException"/>: nothing is truncated silently.
    /// </summary>
    internal static class CollabWire
    {
        public const int MaxPoints = 4096;
        public const int MaxTextBytes = 480;
        public const int MaxTextChars = 120;
        public const int MaxLabelBytes = 320;
        public const int MaxLabelChars = 80;
        public const int MaxNoteBytes = 8000;
        public const int MaxNoteChars = 2000;
        public const int PoseFloats = 20;
        public const int ColorCount = 6;

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static InvalidDataException Bad(string what, string why) =>
            new InvalidDataException($"{what}: {why}.");

        public static long Remaining(BinaryReader r) => r.BaseStream.Length - r.BaseStream.Position;

        public static void Need(BinaryReader r, long bytes, string what)
        {
            if (bytes < 0 || bytes > Remaining(r))
                throw Bad(what, $"needs {bytes} byte(s) but only {Remaining(r)} remain");
        }

        public static void ExpectEnd(BinaryReader r, string what)
        {
            if (Remaining(r) != 0) throw Bad(what, $"{Remaining(r)} unexpected trailing byte(s)");
        }

        public static void CheckRole(byte role, string what)
        {
            if (role != 1 && role != 2) throw Bad(what, $"author role {role} is not 1 or 2");
        }

        // The id is 16 opaque bytes on the wire. .NET's Guid(byte[]) uses mixed-endian field order, so use
        // the big-endian (RFC 4122) order: the bytes then read the same as the canonical hex string.
        public static void WriteId(BinaryWriter w, Guid id) => w.Write(id.ToByteArray(bigEndian: true));

        public static Guid ReadId(BinaryReader r, string what)
        {
            Need(r, 16, what + " id");
            return new Guid(r.ReadBytes(16), bigEndian: true);
        }

        public static void WriteFrame(BinaryWriter w, WireFrameRef f)
        {
            w.Write(f.StreamId);
            w.Write(f.RefKind);
            w.Write(f.Value);
        }

        public static WireFrameRef ReadFrame(BinaryReader r, string what, bool validate = true)
        {
            Need(r, WireFrameRef.Size, what + " frame ref");
            var f = new WireFrameRef(r.ReadByte(), r.ReadByte(), r.ReadUInt32());
            if (validate && !f.IsValidKind) throw Bad(what, $"unknown frame ref kind {f.RefKind}");
            return f;
        }

        public static int CharCount(string s)
        {
            int n = 0;
            foreach (var _ in s.EnumerateRunes()) n++;
            return n;
        }

        /// <summary>Writes [uint16 len][utf8], enforcing both the byte and the character maximum.</summary>
        public static void WriteString16(BinaryWriter w, string? s, int maxBytes, int maxChars, string what)
        {
            s ??= "";
            byte[] bytes = StrictUtf8.GetBytes(s);
            if (bytes.Length > maxBytes || CharCount(s) > maxChars)
                throw Bad(what, $"exceeds {maxChars} characters / {maxBytes} bytes");
            w.Write((ushort)bytes.Length);
            w.Write(bytes);
        }

        public static string ReadString16(BinaryReader r, int maxBytes, int maxChars, string what)
        {
            Need(r, 2, what + " length");
            int len = r.ReadUInt16();
            if (len > maxBytes) throw Bad(what, $"declared {len} bytes, maximum is {maxBytes}");
            Need(r, len, what);
            string s;
            try { s = StrictUtf8.GetString(r.ReadBytes(len)); }
            catch (DecoderFallbackException) { throw Bad(what, "invalid UTF-8"); }
            if (CharCount(s) > maxChars) throw Bad(what, $"exceeds {maxChars} characters");
            return s;
        }
    }

    /// <summary>
    /// AnnotationOp (type 90). Layout and bounds: docs/PROTOCOL.md "AnnotationOp". Only the fields an
    /// op carries are written or read: remove is [op][id], clear-all is [op].
    /// </summary>
    public sealed class AnnotationOpMessage
    {
        public AnnotationOpKind Op { get; set; }
        public Guid Id { get; set; }
        /// <summary>1 = host, 2 = viewer. A receiver checks it against the sender's session role.</summary>
        public CollabRole AuthorRole { get; set; }
        public WireFrameRef Frame { get; set; }
        /// <summary>1 stroke, 2 arrow, 3 rectangle, 4 ellipse, 5 text, 6 laser.</summary>
        public byte Shape { get; set; }
        public byte ColorIndex { get; set; }
        public byte WidthPx { get; set; }
        /// <summary>flags bit1. Shape 6 (laser) is always ephemeral on the wire whatever this says.</summary>
        public bool Ephemeral { get; set; }
        /// <summary>16 transform floats then 4 intrinsics (fx, fy, cx, cy), or null (flags bit0 clear).</summary>
        public float[]? Pose { get; set; }
        public (float X, float Y)[] Points { get; set; } = Array.Empty<(float X, float Y)>();
        public string Text { get; set; } = "";

        public static AnnotationOpMessage ClearAll() => new() { Op = AnnotationOpKind.ClearAll };

        public static AnnotationOpMessage Remove(Guid id) => new() { Op = AnnotationOpKind.Remove, Id = id };

        private const string Name = "AnnotationOp";

        public byte[] Serialize()
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            if (Op < AnnotationOpKind.Add || Op > AnnotationOpKind.ClearAll) throw CollabWire.Bad(Name, $"unknown op {(byte)Op}");
            w.Write((byte)Op);
            if (Op == AnnotationOpKind.ClearAll) return ms.ToArray();
            CollabWire.WriteId(w, Id);
            if (Op == AnnotationOpKind.Remove) return ms.ToArray();

            CollabWire.CheckRole((byte)AuthorRole, Name);
            if (!Frame.IsValidKind) throw CollabWire.Bad(Name, $"unknown frame ref kind {Frame.RefKind}");
            if (Shape < 1 || Shape > 6) throw CollabWire.Bad(Name, $"unknown shape {Shape}");
            if (ColorIndex >= CollabWire.ColorCount) throw CollabWire.Bad(Name, $"colorIndex {ColorIndex} is outside the palette");
            var pts = Points ?? Array.Empty<(float X, float Y)>();
            if (pts.Length > CollabWire.MaxPoints) throw CollabWire.Bad(Name, $"{pts.Length} points exceeds {CollabWire.MaxPoints}");
            if (Shape == 5 && pts.Length != 1) throw CollabWire.Bad(Name, "a text shape has exactly one point");
            if (Shape == 6 && pts.Length < 1) throw CollabWire.Bad(Name, "a laser has at least one point");
            if (Shape != 5 && !string.IsNullOrEmpty(Text)) throw CollabWire.Bad(Name, "text is only allowed on the text shape");
            if (Pose != null && Pose.Length != CollabWire.PoseFloats) throw CollabWire.Bad(Name, "pose must have 20 floats");

            w.Write((byte)AuthorRole);
            CollabWire.WriteFrame(w, Frame);
            w.Write(Shape);
            w.Write(ColorIndex);
            w.Write(WidthPx);
            byte flags = 0;
            if (Pose != null) flags |= 1;
            if (Ephemeral || Shape == 6) flags |= 2;
            w.Write(flags);
            if (Pose != null) foreach (var f in Pose) w.Write(f);
            w.Write((ushort)pts.Length);
            foreach (var (x, y) in pts)
            {
                if (!(float.IsFinite(x) && float.IsFinite(y) && x >= 0f && x <= 1f && y >= 0f && y <= 1f))
                    throw CollabWire.Bad(Name, "coordinates must be finite and within 0..1");
                w.Write(x);
                w.Write(y);
            }
            CollabWire.WriteString16(w, Text, CollabWire.MaxTextBytes, CollabWire.MaxTextChars, Name + " text");
            return ms.ToArray();
        }

        public static AnnotationOpMessage Deserialize(byte[] buffer)
        {
            using var ms = new MemoryStream(buffer);
            using var r = new BinaryReader(ms);
            CollabWire.Need(r, 1, Name + " op");
            byte op = r.ReadByte();
            if (op < 1 || op > 4) throw CollabWire.Bad(Name, $"unknown op {op}");
            var msg = new AnnotationOpMessage { Op = (AnnotationOpKind)op };
            if (msg.Op == AnnotationOpKind.ClearAll)
            {
                CollabWire.ExpectEnd(r, Name);
                return msg;
            }
            msg.Id = CollabWire.ReadId(r, Name);
            if (msg.Op == AnnotationOpKind.Remove)
            {
                CollabWire.ExpectEnd(r, Name);
                return msg;
            }

            CollabWire.Need(r, 1, Name + " authorRole");
            byte role = r.ReadByte();
            CollabWire.CheckRole(role, Name);
            msg.AuthorRole = (CollabRole)role;
            msg.Frame = CollabWire.ReadFrame(r, Name);
            CollabWire.Need(r, 4, Name + " shape/color/width/flags");
            msg.Shape = r.ReadByte();
            if (msg.Shape < 1 || msg.Shape > 6) throw CollabWire.Bad(Name, $"unknown shape {msg.Shape}");
            msg.ColorIndex = r.ReadByte();
            if (msg.ColorIndex >= CollabWire.ColorCount) throw CollabWire.Bad(Name, $"colorIndex {msg.ColorIndex} is outside the palette");
            msg.WidthPx = r.ReadByte();
            byte flags = r.ReadByte();
            if ((flags & ~3) != 0) throw CollabWire.Bad(Name, $"reserved flag bits set (0x{flags:x2})");
            msg.Ephemeral = (flags & 2) != 0 || msg.Shape == 6;
            if ((flags & 1) != 0)
            {
                CollabWire.Need(r, CollabWire.PoseFloats * 4, Name + " pose");
                var pose = new float[CollabWire.PoseFloats];
                for (int i = 0; i < pose.Length; i++) pose[i] = r.ReadSingle();
                msg.Pose = pose;
            }
            CollabWire.Need(r, 2, Name + " pointCount");
            int count = r.ReadUInt16();
            if (count > CollabWire.MaxPoints) throw CollabWire.Bad(Name, $"pointCount {count} exceeds {CollabWire.MaxPoints}");
            CollabWire.Need(r, (long)count * 8, Name + " points");
            var pts = new (float X, float Y)[count];
            for (int i = 0; i < count; i++)
            {
                float x = r.ReadSingle(), y = r.ReadSingle();
                if (!(float.IsFinite(x) && float.IsFinite(y) && x >= 0f && x <= 1f && y >= 0f && y <= 1f))
                    throw CollabWire.Bad(Name, "coordinates must be finite and within 0..1");
                pts[i] = (x, y);
            }
            msg.Points = pts;
            if (msg.Shape == 5 && count != 1) throw CollabWire.Bad(Name, "a text shape has exactly one point");
            if (msg.Shape == 6 && count < 1) throw CollabWire.Bad(Name, "a laser has at least one point");
            msg.Text = CollabWire.ReadString16(r, CollabWire.MaxTextBytes, CollabWire.MaxTextChars, Name + " text");
            if (msg.Shape != 5 && msg.Text.Length != 0) throw CollabWire.Bad(Name, "text is only allowed on the text shape");
            CollabWire.ExpectEnd(r, Name);
            return msg;
        }
    }

    /// <summary>FreezeFrame (type 91): [state][FrameRef 6][initiatorRole], fixed 8 bytes.</summary>
    public sealed class FreezeFrameMessage
    {
        public const int Size = 8;
        private const string Name = "FreezeFrame";

        public bool IsOn { get; set; }
        /// <summary>Ignored (and written zero-filled) when <see cref="IsOn"/> is false.</summary>
        public WireFrameRef Frame { get; set; }
        public CollabRole InitiatorRole { get; set; }

        public byte[] Serialize()
        {
            CollabWire.CheckRole((byte)InitiatorRole, Name);
            if (IsOn && !Frame.IsValidKind) throw CollabWire.Bad(Name, $"unknown frame ref kind {Frame.RefKind}");
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write((byte)(IsOn ? 1 : 0));
            CollabWire.WriteFrame(w, IsOn ? Frame : default);
            w.Write((byte)InitiatorRole);
            return ms.ToArray();
        }

        public static FreezeFrameMessage Deserialize(byte[] buffer)
        {
            if (buffer.Length != Size) throw CollabWire.Bad(Name, $"expected {Size} bytes, got {buffer.Length}");
            byte state = buffer[0];
            if (state > 1) throw CollabWire.Bad(Name, $"state {state} is not 0 or 1");
            byte role = buffer[7];
            CollabWire.CheckRole(role, Name);
            var frame = new WireFrameRef(buffer[1], buffer[2], BitConverter.ToUInt32(buffer, 3));
            if (state == 1 && !frame.IsValidKind) throw CollabWire.Bad(Name, $"unknown frame ref kind {frame.RefKind}");
            return new FreezeFrameMessage
            {
                IsOn = state == 1,
                Frame = state == 1 ? frame : default,
                InitiatorRole = (CollabRole)role
            };
        }
    }

    /// <summary>BookmarkOp (type 100). Remove carries only [op][id]. Tags are not on the wire.</summary>
    public sealed class BookmarkOpMessage
    {
        private const string Name = "BookmarkOp";

        public BookmarkOpKind Op { get; set; }
        public Guid Id { get; set; }
        public WireFrameRef Frame { get; set; }
        public CollabRole AuthorRole { get; set; }
        public long UtcTicks { get; set; }
        public string Label { get; set; } = "";
        public string Note { get; set; } = "";

        public static BookmarkOpMessage Remove(Guid id) => new() { Op = BookmarkOpKind.Remove, Id = id };

        public byte[] Serialize()
        {
            if (Op < BookmarkOpKind.Add || Op > BookmarkOpKind.Remove) throw CollabWire.Bad(Name, $"unknown op {(byte)Op}");
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write((byte)Op);
            CollabWire.WriteId(w, Id);
            if (Op == BookmarkOpKind.Remove) return ms.ToArray();
            if (!Frame.IsValidKind) throw CollabWire.Bad(Name, $"unknown frame ref kind {Frame.RefKind}");
            CollabWire.CheckRole((byte)AuthorRole, Name);
            if (UtcTicks < 0 || UtcTicks > DateTime.MaxValue.Ticks) throw CollabWire.Bad(Name, "UtcTicks out of range");
            CollabWire.WriteFrame(w, Frame);
            w.Write((byte)AuthorRole);
            w.Write(UtcTicks);
            CollabWire.WriteString16(w, Label, CollabWire.MaxLabelBytes, CollabWire.MaxLabelChars, Name + " label");
            CollabWire.WriteString16(w, Note, CollabWire.MaxNoteBytes, CollabWire.MaxNoteChars, Name + " note");
            return ms.ToArray();
        }

        public static BookmarkOpMessage Deserialize(byte[] buffer)
        {
            using var ms = new MemoryStream(buffer);
            using var r = new BinaryReader(ms);
            CollabWire.Need(r, 1, Name + " op");
            byte op = r.ReadByte();
            if (op < 1 || op > 3) throw CollabWire.Bad(Name, $"unknown op {op}");
            var msg = new BookmarkOpMessage { Op = (BookmarkOpKind)op, Id = CollabWire.ReadId(r, Name) };
            if (msg.Op == BookmarkOpKind.Remove)
            {
                CollabWire.ExpectEnd(r, Name);
                return msg;
            }
            msg.Frame = CollabWire.ReadFrame(r, Name);
            CollabWire.Need(r, 9, Name + " authorRole/UtcTicks");
            byte role = r.ReadByte();
            CollabWire.CheckRole(role, Name);
            msg.AuthorRole = (CollabRole)role;
            msg.UtcTicks = r.ReadInt64();
            if (msg.UtcTicks < 0 || msg.UtcTicks > DateTime.MaxValue.Ticks) throw CollabWire.Bad(Name, "UtcTicks out of range");
            msg.Label = CollabWire.ReadString16(r, CollabWire.MaxLabelBytes, CollabWire.MaxLabelChars, Name + " label");
            msg.Note = CollabWire.ReadString16(r, CollabWire.MaxNoteBytes, CollabWire.MaxNoteChars, Name + " note");
            CollabWire.ExpectEnd(r, Name);
            return msg;
        }
    }

    /// <summary>TimelineMarker (type 101): [16 id][8 UtcTicks][2 len][text]. Text is at most 320 bytes / 80 characters.</summary>
    public sealed class TimelineMarkerMessage
    {
        private const string Name = "TimelineMarker";

        public Guid Id { get; set; }
        public long UtcTicks { get; set; }
        public string Text { get; set; } = "";

        public byte[] Serialize()
        {
            if (UtcTicks < 0 || UtcTicks > DateTime.MaxValue.Ticks) throw CollabWire.Bad(Name, "UtcTicks out of range");
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            CollabWire.WriteId(w, Id);
            w.Write(UtcTicks);
            CollabWire.WriteString16(w, Text, CollabWire.MaxLabelBytes, CollabWire.MaxLabelChars, Name + " text");
            return ms.ToArray();
        }

        public static TimelineMarkerMessage Deserialize(byte[] buffer)
        {
            using var ms = new MemoryStream(buffer);
            using var r = new BinaryReader(ms);
            var msg = new TimelineMarkerMessage { Id = CollabWire.ReadId(r, Name) };
            CollabWire.Need(r, 8, Name + " UtcTicks");
            msg.UtcTicks = r.ReadInt64();
            if (msg.UtcTicks < 0 || msg.UtcTicks > DateTime.MaxValue.Ticks) throw CollabWire.Bad(Name, "UtcTicks out of range");
            msg.Text = CollabWire.ReadString16(r, CollabWire.MaxLabelBytes, CollabWire.MaxLabelChars, Name + " text");
            CollabWire.ExpectEnd(r, Name);
            return msg;
        }
    }

    /// <summary>
    /// AiConsentRequest (type 110, viewer to host): [1 scopes][1 providerKind][2 len][provider name].
    /// The name is untrusted display text for the host's consent prompt: no control characters.
    /// </summary>
    public sealed class AiConsentRequestMessage
    {
        private const string Name = "AiConsentRequest";
        public const int MaxProviderNameBytes = 256;
        /// <summary>Must equal PixelWizard.Core.Ai.AiConsentRequest.MaxProviderNameChars (asserted by a test).</summary>
        public const int MaxProviderNameChars = 64;

        /// <summary>Bit flags: 1 Timeline, 2 ScreenText. At least one, no unknown bits.</summary>
        public byte Scopes { get; set; }
        /// <summary>1 local, 2 cloud.</summary>
        public byte ProviderKind { get; set; }
        public string ProviderName { get; set; } = "";

        private void Check()
        {
            if (Scopes == 0 || (Scopes & ~3) != 0) throw CollabWire.Bad(Name, $"scopes {Scopes} must be 1..3");
            if (ProviderKind != 1 && ProviderKind != 2) throw CollabWire.Bad(Name, $"unknown provider kind {ProviderKind}");
        }

        private static void CheckName(string s)
        {
            foreach (char c in s)
                if (char.IsControl(c)) throw CollabWire.Bad(Name, "provider name contains a control character");
        }

        public byte[] Serialize()
        {
            Check();
            CheckName(ProviderName ?? "");
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(Scopes);
            w.Write(ProviderKind);
            CollabWire.WriteString16(w, ProviderName, MaxProviderNameBytes, MaxProviderNameChars, Name + " provider name");
            return ms.ToArray();
        }

        public static AiConsentRequestMessage Deserialize(byte[] buffer)
        {
            using var ms = new MemoryStream(buffer);
            using var r = new BinaryReader(ms);
            CollabWire.Need(r, 2, Name + " scopes/providerKind");
            var msg = new AiConsentRequestMessage { Scopes = r.ReadByte(), ProviderKind = r.ReadByte() };
            msg.Check();
            msg.ProviderName = CollabWire.ReadString16(r, MaxProviderNameBytes, MaxProviderNameChars, Name + " provider name");
            CheckName(msg.ProviderName);
            CollabWire.ExpectEnd(r, Name);
            return msg;
        }
    }

    /// <summary>AiConsentDecision (type 111, host to viewer): [1 granted][1 scopesGranted], exactly 2 bytes.</summary>
    public sealed class AiConsentDecisionMessage
    {
        public const int Size = 2;
        private const string Name = "AiConsentDecision";

        public bool Granted { get; set; }
        public byte ScopesGranted { get; set; }

        private static void Check(bool granted, byte scopes)
        {
            if ((scopes & ~3) != 0) throw CollabWire.Bad(Name, $"unknown scope bits in {scopes}");
            if (granted && scopes == 0) throw CollabWire.Bad(Name, "granted with no scopes");
            if (!granted && scopes != 0) throw CollabWire.Bad(Name, "denied with scopes");
        }

        public byte[] Serialize()
        {
            Check(Granted, ScopesGranted);
            return new[] { (byte)(Granted ? 1 : 0), ScopesGranted };
        }

        public static AiConsentDecisionMessage Deserialize(byte[] buffer)
        {
            if (buffer.Length != Size) throw CollabWire.Bad(Name, $"expected {Size} bytes, got {buffer.Length}");
            if (buffer[0] > 1) throw CollabWire.Bad(Name, $"granted {buffer[0]} is not 0 or 1");
            Check(buffer[0] == 1, buffer[1]);
            return new AiConsentDecisionMessage { Granted = buffer[0] == 1, ScopesGranted = buffer[1] };
        }
    }

    /// <summary>AiConsentRevoked (type 112, either direction): an empty payload, exactly.</summary>
    public static class AiConsentRevokedMessage
    {
        public static byte[] Serialize() => Array.Empty<byte>();

        public static void Validate(byte[] buffer)
        {
            if (buffer.Length != 0) throw CollabWire.Bad("AiConsentRevoked", $"expected an empty payload, got {buffer.Length} byte(s)");
        }
    }

    /// <summary>
    /// AiContext (type 113, host to viewer): [1 scope][4 seq][2 redactionCount][4 len int32][redacted text].
    /// Scope is exactly one of 1 (Timeline) or 2 (ScreenText). Text is at most 65536 bytes.
    /// </summary>
    public sealed class AiContextMessage
    {
        private const string Name = "AiContext";
        public const int MaxTextBytes = 65536;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public byte Scope { get; set; }
        public uint Seq { get; set; }
        public ushort RedactionCount { get; set; }
        public string Text { get; set; } = "";

        private static void CheckScope(byte scope)
        {
            if (scope != 1 && scope != 2) throw CollabWire.Bad(Name, $"scope {scope} is not exactly 1 or 2");
        }

        public byte[] Serialize()
        {
            CheckScope(Scope);
            byte[] text = StrictUtf8.GetBytes(Text ?? "");
            if (text.Length > MaxTextBytes) throw CollabWire.Bad(Name, $"text is {text.Length} bytes, maximum is {MaxTextBytes}");
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(Scope);
            w.Write(Seq);
            w.Write(RedactionCount);
            w.Write(text.Length);
            w.Write(text);
            return ms.ToArray();
        }

        public static AiContextMessage Deserialize(byte[] buffer)
        {
            using var ms = new MemoryStream(buffer);
            using var r = new BinaryReader(ms);
            CollabWire.Need(r, 11, Name + " header");
            var msg = new AiContextMessage { Scope = r.ReadByte(), Seq = r.ReadUInt32(), RedactionCount = r.ReadUInt16() };
            CheckScope(msg.Scope);
            int len = r.ReadInt32();
            if (len < 0 || len > MaxTextBytes) throw CollabWire.Bad(Name, $"declared {len} bytes, maximum is {MaxTextBytes}");
            CollabWire.Need(r, len, Name + " text");
            try { msg.Text = StrictUtf8.GetString(r.ReadBytes(len)); }
            catch (DecoderFallbackException) { throw CollabWire.Bad(Name, "invalid UTF-8"); }
            CollabWire.ExpectEnd(r, Name);
            return msg;
        }
    }

    /// <summary>AiSummaryOffer (type 114, viewer to host): [16 id][4 len int32][summary UTF-8], text at most 32768 bytes.</summary>
    public sealed class AiSummaryOfferMessage
    {
        private const string Name = "AiSummaryOffer";
        public const int MaxTextBytes = 32768;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public Guid Id { get; set; }
        public string Text { get; set; } = "";

        public byte[] Serialize()
        {
            byte[] text = StrictUtf8.GetBytes(Text ?? "");
            if (text.Length > MaxTextBytes) throw CollabWire.Bad(Name, $"text is {text.Length} bytes, maximum is {MaxTextBytes}");
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            CollabWire.WriteId(w, Id);
            w.Write(text.Length);
            w.Write(text);
            return ms.ToArray();
        }

        public static AiSummaryOfferMessage Deserialize(byte[] buffer)
        {
            using var ms = new MemoryStream(buffer);
            using var r = new BinaryReader(ms);
            var msg = new AiSummaryOfferMessage { Id = CollabWire.ReadId(r, Name) };
            CollabWire.Need(r, 4, Name + " length");
            int len = r.ReadInt32();
            if (len < 0 || len > MaxTextBytes) throw CollabWire.Bad(Name, $"declared {len} bytes, maximum is {MaxTextBytes}");
            CollabWire.Need(r, len, Name + " text");
            try { msg.Text = StrictUtf8.GetString(r.ReadBytes(len)); }
            catch (DecoderFallbackException) { throw CollabWire.Bad(Name, "invalid UTF-8"); }
            CollabWire.ExpectEnd(r, Name);
            return msg;
        }
    }
}
