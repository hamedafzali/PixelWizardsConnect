namespace PixelWizard.Core.Ai;

// AI output types are text only (ADR-002 B5). No type in the AI layer may represent a mouse, keyboard,
// clipboard or any other action on a machine. An architecture test enforces this.

/// <summary>One next-step suggestion for the expert to read. <see cref="CommandText"/> is for a human to read, never executed.</summary>
public sealed record AiSuggestion(Guid Id, DateTimeOffset CreatedUtc, string Title, string Body, string? CommandText);

/// <summary>A post-session summary, generated on the viewer. Shared with the host only by an explicit action.</summary>
public sealed record AiSummary(Guid Id, DateTimeOffset CreatedUtc, string Text);
