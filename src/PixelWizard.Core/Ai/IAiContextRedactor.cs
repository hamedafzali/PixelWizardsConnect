namespace PixelWizard.Core.Ai;

/// <summary>Runs on the host before any text leaves the host process (ADR-002 B4).</summary>
public interface IAiContextRedactor
{
    AiRedactionResult Redact(string text);
}

/// <summary>The redacted text plus how many replacements were made per category (never the removed values).</summary>
public sealed record AiRedactionResult(string Text, IReadOnlyDictionary<string, int> CountsByCategory)
{
    public int Total => CountsByCategory.Values.Sum();
}
