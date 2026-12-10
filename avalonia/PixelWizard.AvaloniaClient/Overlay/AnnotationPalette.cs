using PixelWizard.Core.Collaboration;

namespace PixelWizard.AvaloniaClient.Overlay;

/// <summary>
/// The fixed annotation palette (indexed, six colors) and the overlay's own chrome colors (DESIGN-SYSTEM 6b).
/// None of these is red (reserved for the session-active badge) or amber/green (status colors). The frame and
/// label use one dedicated teal that no mark can take, so "drawn by the helper" never depends on a mark's color.
/// </summary>
public static class AnnotationPalette
{
    // ARGB. Must match the wire palette in DESIGN-SYSTEM 6b.1 and router-server/viewer/tokens.css (--ann-0..5):
    // orange, cyan, magenta, yellow, lime, white. The index travels on the wire, so both peers must agree.
    public static readonly uint[] Colors =
    {
        0xFFF97316, 0xFF06B6D4, 0xFFD946EF, 0xFFEAB308, 0xFF84CC16, 0xFFFFFFFF,
    };

    public static uint ColorFor(byte index) => Colors[index % CollaborationLimits.PaletteSize];

    /// <summary>Dark halo drawn under every mark so it stays visible on any background (not color alone).</summary>
    public const uint Halo = 0xB3000000;

    /// <summary>Thin frame around the shared screen area, and the label background. Distinct from every palette color.</summary>
    public const uint Frame = 0xFF12A594;
    public const uint LabelBackground = 0xF00D3D38;
    public const uint LabelText = 0xFFFFFFFF;

    public const double FrameThickness = 3;
    public const double HaloExtra = 3;
    public const double AnnotationFontSize = 18;
    public const double LabelFontSize = 12;
    /// <summary>The one annotation font. Never taken from the wire.</summary>
    public const string FontFamily = "Inter";
}
