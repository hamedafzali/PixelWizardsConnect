namespace PixelWizard.AI;

public enum AiProviderFailure { Configuration, Network, Timeout, HttpStatus, ResponseTooLarge, MalformedResponse, EmptyResponse }

/// <summary>A provider failure with a short sanitized message. It never contains the API key, prompt or answer text.</summary>
public sealed class AiProviderException : Exception
{
    public AiProviderFailure Failure { get; }
    public int? HttpStatus { get; }

    public AiProviderException(AiProviderFailure failure, string message, int? httpStatus = null)
        : base(message)
    {
        Failure = failure;
        HttpStatus = httpStatus;
    }
}
