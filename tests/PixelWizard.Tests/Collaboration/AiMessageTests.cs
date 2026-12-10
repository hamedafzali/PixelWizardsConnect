using System;
using System.IO;
using System.Linq;
using System.Text;
using PixelWizard.Core.Ai;
using PixelWizard.Protocol;
using Xunit;

namespace PixelWizard.Tests.Collaboration;

/// <summary>Round trips and malformed input for TimelineMarker (101) and the AI messages (110-114).</summary>
public class AiMessageTests
{
    private static readonly Guid Id = new("00112233-4455-6677-8899-aabbccddeeff");
    private const string IdHex = "00112233445566778899aabbccddeeff";

    private static byte[] Hex(string h) => Convert.FromHexString(h);
    private static void Bad(Action a) => Assert.Throws<InvalidDataException>(a);

    [Fact]
    public void ProviderNameLimit_MatchesCore()
    {
        Assert.Equal(AiConsentRequest.MaxProviderNameChars, AiConsentRequestMessage.MaxProviderNameChars);
    }

    // ---- 101 ----

    [Fact]
    public void Marker_RoundTrips_AndKeepsIdByteOrder()
    {
        var bytes = new TimelineMarkerMessage { Id = Id, UtcTicks = 638000000000000000, Text = "Repro" }.Serialize();
        Assert.Equal(IdHex, Convert.ToHexString(bytes.AsSpan(0, 16)).ToLowerInvariant());
        var m = TimelineMarkerMessage.Deserialize(bytes);
        Assert.Equal(Id, m.Id);
        Assert.Equal("Repro", m.Text);
    }

    [Fact]
    public void Marker_Bounds()
    {
        var max = new string('a', 80);
        Assert.Equal(max, TimelineMarkerMessage.Deserialize(new TimelineMarkerMessage { Id = Id, Text = max }.Serialize()).Text);
        Bad(() => new TimelineMarkerMessage { Id = Id, Text = new string('a', 81) }.Serialize());
        Bad(() => new TimelineMarkerMessage { Id = Id, Text = new string('é', 81) }.Serialize());
        Bad(() => new TimelineMarkerMessage { Id = Id, UtcTicks = -1 }.Serialize());
    }

    [Fact]
    public void Marker_Malformed()
    {
        var good = new TimelineMarkerMessage { Id = Id, UtcTicks = 1, Text = "ok" }.Serialize();
        Bad(() => TimelineMarkerMessage.Deserialize(good.Concat(new byte[] { 0 }).ToArray())); // trailing
        Bad(() => TimelineMarkerMessage.Deserialize(good.Take(good.Length - 1).ToArray())); // short text
        Bad(() => TimelineMarkerMessage.Deserialize(good.Take(10).ToArray())); // short id
        Bad(() => TimelineMarkerMessage.Deserialize(good.Take(20).ToArray())); // short ticks
        Bad(() => TimelineMarkerMessage.Deserialize(Array.Empty<byte>()));
        var badUtf8 = good.ToArray(); badUtf8[^1] = 0xFF;
        Bad(() => TimelineMarkerMessage.Deserialize(badUtf8));
        var neg = good.ToArray(); neg[23] = 0x80; // negative ticks
        Bad(() => TimelineMarkerMessage.Deserialize(neg));
        var longLen = good.ToArray(); longLen[24] = 0x41; longLen[25] = 0x01; // 321 bytes declared
        Bad(() => TimelineMarkerMessage.Deserialize(longLen));
    }

    // ---- 110 ----

    [Fact]
    public void ConsentRequest_RoundTrips()
    {
        var m = AiConsentRequestMessage.Deserialize(new AiConsentRequestMessage { Scopes = 3, ProviderKind = 2, ProviderName = "api.example.com" }.Serialize());
        Assert.Equal(3, m.Scopes);
        Assert.Equal(2, m.ProviderKind);
        Assert.Equal("api.example.com", m.ProviderName);
    }

    [Theory]
    [InlineData("00" + "01" + "0100" + "61")] // no scopes
    [InlineData("04" + "01" + "0100" + "61")] // unknown scope bit
    [InlineData("01" + "00" + "0100" + "61")] // kind 0
    [InlineData("01" + "03" + "0100" + "61")] // kind 3
    [InlineData("01" + "01" + "0200" + "61")] // length beyond the buffer
    [InlineData("01" + "01" + "0100" + "61" + "00")] // trailing byte
    [InlineData("01" + "01" + "0100" + "ff")] // invalid UTF-8
    [InlineData("01" + "01" + "0100" + "0a")] // control character
    [InlineData("01" + "01" + "0100" + "7f")] // DEL
    [InlineData("01" + "01" + "0001")] // length 256 but no bytes
    [InlineData("01")] // truncated header
    public void ConsentRequest_Malformed(string hex) => Bad(() => AiConsentRequestMessage.Deserialize(Hex(hex)));

    [Fact]
    public void ConsentRequest_NameBounds()
    {
        var ok = new string('a', 64);
        Assert.Equal(ok, AiConsentRequestMessage.Deserialize(new AiConsentRequestMessage { Scopes = 1, ProviderKind = 1, ProviderName = ok }.Serialize()).ProviderName);
        Bad(() => new AiConsentRequestMessage { Scopes = 1, ProviderKind = 1, ProviderName = new string('a', 65) }.Serialize());
        Bad(() => new AiConsentRequestMessage { Scopes = 1, ProviderKind = 1, ProviderName = "a\nb" }.Serialize());
        // 65 characters inside the 256-byte cap on the wire is still too long.
        var b = new byte[] { 1, 1, 65, 0 }.Concat(Enumerable.Repeat((byte)'a', 65)).ToArray();
        Bad(() => AiConsentRequestMessage.Deserialize(b));
        // Declared length above 256 bytes.
        var big = new byte[] { 1, 1, 0x01, 0x01 }.Concat(Enumerable.Repeat((byte)'a', 257)).ToArray();
        Bad(() => AiConsentRequestMessage.Deserialize(big));
    }

    // ---- 111 ----

    [Theory]
    [InlineData("")]
    [InlineData("01")]
    [InlineData("010101")]
    [InlineData("0201")] // granted not 0/1
    [InlineData("0100")] // granted, no scopes
    [InlineData("0004")] // unknown scope bit
    [InlineData("0001")] // denied but scopes
    [InlineData("0104")]
    public void ConsentDecision_Malformed(string hex) => Bad(() => AiConsentDecisionMessage.Deserialize(Hex(hex)));

    [Fact]
    public void ConsentDecision_RoundTrips_AndSerializeValidates()
    {
        var m = AiConsentDecisionMessage.Deserialize(Hex("0103"));
        Assert.True(m.Granted);
        Assert.Equal(3, m.ScopesGranted);
        Bad(() => new AiConsentDecisionMessage { Granted = true, ScopesGranted = 0 }.Serialize());
        Bad(() => new AiConsentDecisionMessage { Granted = false, ScopesGranted = 1 }.Serialize());
    }

    // ---- 112 ----

    [Fact]
    public void ConsentRevoked_IsEmptyExactly()
    {
        Assert.Empty(AiConsentRevokedMessage.Serialize());
        AiConsentRevokedMessage.Validate(Array.Empty<byte>());
        Bad(() => AiConsentRevokedMessage.Validate(new byte[] { 0 }));
    }

    // ---- 113 ----

    private static byte[] Ctx(byte scope, int declared, byte[] text, ushort redactions = 0, uint seq = 1)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(scope); w.Write(seq); w.Write(redactions); w.Write(declared); w.Write(text);
        return ms.ToArray();
    }

    [Fact]
    public void Context_RoundTrips_IncludingMaxAndUnicode()
    {
        var m = AiContextMessage.Deserialize(new AiContextMessage { Scope = 2, Seq = uint.MaxValue, RedactionCount = ushort.MaxValue, Text = "café" }.Serialize());
        Assert.Equal(2, m.Scope);
        Assert.Equal(uint.MaxValue, m.Seq);
        Assert.Equal(ushort.MaxValue, m.RedactionCount);
        Assert.Equal("café", m.Text);
        var max = new string('a', 65536);
        Assert.Equal(65536, AiContextMessage.Deserialize(new AiContextMessage { Scope = 1, Text = max }.Serialize()).Text.Length);
        Bad(() => new AiContextMessage { Scope = 1, Text = new string('a', 65537) }.Serialize());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(4)]
    public void Context_ScopeMustBeExactlyOneOrTwo(byte scope)
    {
        Bad(() => AiContextMessage.Deserialize(Ctx(scope, 1, new byte[] { 0x61 })));
        Bad(() => new AiContextMessage { Scope = scope, Text = "a" }.Serialize());
    }

    [Fact]
    public void Context_Malformed()
    {
        Bad(() => AiContextMessage.Deserialize(Ctx(1, -1, Array.Empty<byte>())));
        Bad(() => AiContextMessage.Deserialize(Ctx(1, 65537, new byte[65537])));
        Bad(() => AiContextMessage.Deserialize(Ctx(1, 5, new byte[] { 0x61 }))); // beyond buffer
        Bad(() => AiContextMessage.Deserialize(Ctx(1, 1, new byte[] { 0x61, 0x62 }))); // trailing
        Bad(() => AiContextMessage.Deserialize(Ctx(1, 1, new byte[] { 0xFF }))); // invalid UTF-8
        Bad(() => AiContextMessage.Deserialize(new byte[10])); // truncated header
        Bad(() => AiContextMessage.Deserialize(Array.Empty<byte>()));
    }

    // ---- 114 ----

    private static byte[] Offer(int declared, byte[] text) =>
        Hex(IdHex).Concat(BitConverter.GetBytes(declared)).Concat(text).ToArray();

    [Fact]
    public void SummaryOffer_RoundTrips_AndBounds()
    {
        var m = AiSummaryOfferMessage.Deserialize(new AiSummaryOfferMessage { Id = Id, Text = "Done" }.Serialize());
        Assert.Equal(Id, m.Id);
        Assert.Equal("Done", m.Text);
        var max = new string('a', 32768);
        Assert.Equal(32768, AiSummaryOfferMessage.Deserialize(new AiSummaryOfferMessage { Id = Id, Text = max }.Serialize()).Text.Length);
        Bad(() => new AiSummaryOfferMessage { Id = Id, Text = new string('a', 32769) }.Serialize());
    }

    [Fact]
    public void SummaryOffer_Malformed()
    {
        Bad(() => AiSummaryOfferMessage.Deserialize(Offer(-1, Array.Empty<byte>())));
        Bad(() => AiSummaryOfferMessage.Deserialize(Offer(32769, new byte[32769])));
        Bad(() => AiSummaryOfferMessage.Deserialize(Offer(5, new byte[] { 0x61 })));
        Bad(() => AiSummaryOfferMessage.Deserialize(Offer(1, new byte[] { 0x61, 0x62 })));
        Bad(() => AiSummaryOfferMessage.Deserialize(Offer(1, new byte[] { 0xC3 }))); // truncated UTF-8
        Bad(() => AiSummaryOfferMessage.Deserialize(Hex(IdHex))); // no length
        Bad(() => AiSummaryOfferMessage.Deserialize(new byte[5]));
    }

    // ---- dispatch ----

    [Fact]
    public void Dispatch_Classifies_AndRequiresTheRightFeature()
    {
        Assert.Equal(CollaborationDispatchAction.Marker, MessageDispatch.ClassifyCollaboration(MessageType.TimelineMarker));
        Assert.Equal(PeerFeatures.Bookmarks, MessageDispatch.RequiredFeature(CollaborationDispatchAction.Marker));
        foreach (var t in new[] { MessageType.AiConsentRequest, MessageType.AiConsentDecision, MessageType.AiConsentRevoked,
                     MessageType.AiContext, MessageType.AiSummaryOffer })
        {
            var a = MessageDispatch.ClassifyCollaboration(t);
            Assert.NotEqual(CollaborationDispatchAction.None, a);
            Assert.Equal(PeerFeatures.AiCopilot, MessageDispatch.RequiredFeature(a));
            Assert.True(MessageDispatch.IsAiMessage(a));
            Assert.Equal(HostDispatchAction.Ignored, MessageDispatch.ClassifyForHost(t));
            Assert.Equal(ViewerDispatchAction.Ignored, MessageDispatch.ClassifyForViewer(t));
        }
        Assert.False(MessageDispatch.IsAiMessage(CollaborationDispatchAction.Marker));
    }
}
