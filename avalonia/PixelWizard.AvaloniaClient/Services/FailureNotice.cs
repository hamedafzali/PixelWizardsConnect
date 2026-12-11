using System;
using PixelWizard.AI;

namespace PixelWizard.AvaloniaClient.Services;

public enum FailureKind { Connection, CapturePermission, AiProvider }

/// <summary>A failure in plain words: what happened and the one thing to try next. Never an exception type or a code.</summary>
public sealed record FailureNotice(FailureKind Kind, string Title, string What, string NextStep)
{
    /// <summary>The whole notice as one sentence group, for a screen reader.</summary>
    public string Spoken => $"{Title}. {What} {NextStep}";
}

/// <summary>Builds <see cref="FailureNotice"/>s. The "what happened" text comes from <see cref="FriendlyError"/>.</summary>
public static class FailureNotices
{
    public static FailureNotice ForConnection(Exception ex)
    {
        var next = ex switch
        {
            System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.ConnectionRefused } =>
                "Ask the other person to start sharing, then try again.",
            System.Net.Sockets.SocketException or TimeoutException =>
                "Check the address, make sure both computers are online, then try again.",
            PixelWizard.Transport.Tcp.CertificatePinMismatchException =>
                "Do not continue unless you can reach the other person another way and they confirm the change.",
            PixelWizard.Signaling.SignalingErrorException =>
                "Ask the other person for a new code, then try again.",
            _ => "Check the details you entered, then try again.",
        };
        return new FailureNotice(FailureKind.Connection, "Could not connect", FriendlyError.Describe(ex), next);
    }

    public static FailureNotice ForCapture() => new(FailureKind.CapturePermission,
        "This computer is not allowing screen sharing yet",
        "The app has not been given permission to record the screen, so nobody can see it.",
        "Open your computer's privacy settings, allow screen recording for this app, then start sharing again.");

    /// <summary>True when a failed host start looks like a refused screen permission rather than a network problem.</summary>
    public static bool LooksLikeCapturePermission(Exception ex) =>
        ex is UnauthorizedAccessException
        || ex.Message.Contains("screen recording", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("screen capture permission", StringComparison.OrdinalIgnoreCase);

    public static FailureNotice ForAi(Exception ex)
    {
        var (what, next) = ex is AiProviderException p ? p.Failure switch
        {
            AiProviderFailure.Configuration => ("The AI settings are not complete.", "Check the AI address, model name and key setting, then try again."),
            AiProviderFailure.Network => ("The AI service could not be reached.", "Check the AI address and your network, then try again."),
            AiProviderFailure.Timeout => ("The AI took too long to answer.", "Try again, or choose a faster model."),
            AiProviderFailure.HttpStatus when p.HttpStatus is 401 or 403 => ("The AI service did not accept the key.", "Check the key setting, then try again."),
            AiProviderFailure.HttpStatus => ("The AI service reported a problem.", "Wait a moment and try again."),
            _ => ("The AI sent back something that could not be used.", "Try again. If it keeps happening, check the model name."),
        } : ("The AI could not finish.", "Try again. The rest of the session is not affected.");
        return new FailureNotice(FailureKind.AiProvider, "The AI assistant had a problem", what, next);
    }
}
