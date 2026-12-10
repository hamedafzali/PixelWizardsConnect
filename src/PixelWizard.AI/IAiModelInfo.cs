namespace PixelWizard.AI;

/// <summary>Optional: a provider that can name its configured model for the audit record.</summary>
public interface IAiModelInfo
{
    string Model { get; }
}
