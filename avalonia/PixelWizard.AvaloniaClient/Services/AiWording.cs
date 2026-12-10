using System.Collections.Generic;
using PixelWizard.Core.Ai;

namespace PixelWizard.AvaloniaClient.Services;

/// <summary>
/// The plain-language sentences for the AI feature (DESIGN-SYSTEM section 7). The host prompt and the expert's
/// copilot panel use the same words, so both people read the same description of what is shared.
/// </summary>
public static class AiWording
{
    public const string RequestTitle = "AI assistant request";
    public const string TimelineChoice = "Let the AI see a redacted list of what happens in this session";
    public const string ScreenTextChoice = "Let the AI read the words on your screen, with personal details removed on your computer first";
    public const string ScreenTextUnavailable = "Not available in this version";
    public const string NeverSentPictures = "Pictures of your screen are never sent to the AI.";
    public const string NeverSentInput = "Your mouse and keyboard are never sent, and the AI can never control your computer.";

    public const string AiGeneratedLabel = "AI-generated";
    public const string Footer = "Suggestions can be wrong. Check before you act.";

    /// <summary>What the expert sees for a granted scope, in the same words the host saw.</summary>
    public static string GrantedScopes(AiScopes scopes)
    {
        var parts = new List<string>();
        if ((scopes & AiScopes.Timeline) != 0) parts.Add("the AI can see a redacted list of what happens in this session");
        if ((scopes & AiScopes.ScreenText) != 0) parts.Add("the AI can read the words on the screen, with personal details removed first");
        return parts.Count == 0 ? "nothing" : string.Join("; ", parts);
    }

    /// <summary>"on their computer (local)" or "in the cloud: host". The name is the helper's own claim.</summary>
    public static string ProviderForHost(AiConsentRequest request) =>
        request.ProviderKind == AiProviderKind.Cloud
            ? $"in the cloud: {request.ProviderName}"
            : "on their computer (local)";

    public static string ProviderForExpert(AiProviderKind kind, string name) =>
        kind == AiProviderKind.Cloud ? $"In the cloud: {name}" : $"On this computer (local): {name}";
}
