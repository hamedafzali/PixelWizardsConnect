using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;
using PixelWizard.Session;
using Xunit;

namespace PixelWizard.Tests.Session;

public class CaptureHoldbackAiContextTests
{
    [Fact]
    public async Task CaptureWithheldAndResumed_ReachAiContextAsKindAndMessageOnly_NeverFields()
    {
        const PeerFeatures f = PeerFeatures.Annotations | PeerFeatures.Bookmarks | PeerFeatures.AiCopilot;
        var time = new ManualTimeProvider();
        var pair = await LinkedSessionPair.CreateAsync(f, f, true, p =>
            new HostSession(p.HostTransport, LinkedSessionPair.Hello(f), "", null, null, time));
        pair.Host.AiConsentRequested += _ => Task.FromResult(AiScopes.Timeline);
        pair.Host.Timeline.Append(SessionEventSource.Host, SessionEventKind.CaptureWithheld, SessionEventSeverity.Warning,
            SessionEventSensitivity.Public, "withheld-marker", new Dictionary<string, string> { ["unresolved"] = "1" });
        pair.Host.Timeline.Append(SessionEventSource.Host, SessionEventKind.CaptureResumed, SessionEventSeverity.Info,
            SessionEventSensitivity.Public, "resumed-marker");
        pair.Host.Timeline.Append(SessionEventSource.System, SessionEventKind.HandlerError, SessionEventSeverity.Info,
            SessionEventSensitivity.Public, "kept-marker");

        await pair.Viewer.RequestAiConsentAsync(new AiConsentRequest(AiScopes.Timeline, AiProviderKind.Local, "ollama"));
        string text = string.Join("\n", pair.HostTransport.SentMessages
            .Where(m => m.Type == MessageType.AiContext).Select(m => AiContextMessage.Deserialize(m.Data).Text));

        // Ordinary public events: kind, time and Message are eligible (consent granted, redacted), Fields never are.
        Assert.Contains("kept-marker", text);
        Assert.Contains("CaptureWithheld", text);
        Assert.Contains("withheld-marker", text);
        Assert.Contains("CaptureResumed", text);
        Assert.Contains("resumed-marker", text);
        Assert.DoesNotContain("unresolved", text);
    }
}
