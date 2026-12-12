using System;
using System.Collections.Generic;
using Avalonia.Input;

namespace PixelWizard.AvaloniaClient.ViewModels;

public enum ViewerShortcut
{
    None, Freeze, Bookmark, ErrorsOnly, ShortcutSheet,
    // Annotation toolbar. Ellipse has no single key: E is taken by errors-only.
    ToolStroke, ToolArrow, ToolRectangle, ToolText, ToolLaser, ToolPointer,
    Color1, Color2, Color3, Color4, Color5, Color6,
    WidthDown, WidthUp, Undo, ClearAll,
}

/// <summary>
/// Pro Workbench single-key shortcuts (DESIGN-SYSTEM 6a). They only trigger commands the viewer already has.
/// They are off while a text field has focus and while keys are being forwarded to the host, so typing
/// never fires one and the host never loses a keystroke to the workbench.
/// </summary>
public static class ViewerShortcuts
{
    public static ViewerShortcut Map(Key key, KeyModifiers modifiers, bool textInputFocused, bool keysForwardedToHost)
    {
        if (textInputFocused || keysForwardedToHost) return ViewerShortcut.None;

        // "?" is Shift + the slash key; every letter shortcut must be pressed bare.
        if (key == Key.OemQuestion && (modifiers & ~KeyModifiers.Shift) == KeyModifiers.None) return ViewerShortcut.ShortcutSheet;
        // Undo is Ctrl+Z (Cmd+Z on a Mac); clear all is Shift+Delete so it is never one stray key.
        if (key == Key.Z && (modifiers == KeyModifiers.Control || modifiers == KeyModifiers.Meta)) return ViewerShortcut.Undo;
        if (key == Key.Delete && modifiers == KeyModifiers.Shift) return ViewerShortcut.ClearAll;
        if (modifiers != KeyModifiers.None) return ViewerShortcut.None;

        return key switch
        {
            Key.F => ViewerShortcut.Freeze,
            Key.B => ViewerShortcut.Bookmark,
            Key.E => ViewerShortcut.ErrorsOnly,
            Key.P => ViewerShortcut.ToolStroke,
            Key.A => ViewerShortcut.ToolArrow,
            Key.R => ViewerShortcut.ToolRectangle,
            Key.T => ViewerShortcut.ToolText,
            Key.L => ViewerShortcut.ToolLaser,
            Key.Escape => ViewerShortcut.ToolPointer,
            Key.D1 or Key.NumPad1 => ViewerShortcut.Color1,
            Key.D2 or Key.NumPad2 => ViewerShortcut.Color2,
            Key.D3 or Key.NumPad3 => ViewerShortcut.Color3,
            Key.D4 or Key.NumPad4 => ViewerShortcut.Color4,
            Key.D5 or Key.NumPad5 => ViewerShortcut.Color5,
            Key.D6 or Key.NumPad6 => ViewerShortcut.Color6,
            Key.OemOpenBrackets => ViewerShortcut.WidthDown,
            Key.OemCloseBrackets => ViewerShortcut.WidthUp,
            _ => ViewerShortcut.None,
        };
    }

    /// <summary>The rows of the "?" sheet. Keep in step with <see cref="Map"/>.</summary>
    public static readonly IReadOnlyList<ShortcutRow> Sheet = new[]
    {
        new ShortcutRow("F", "Freeze or unfreeze the shared frame"),
        new ShortcutRow("B", "Add a bookmark to the timeline"),
        new ShortcutRow("E", "Show only errors in the timeline"),
        new ShortcutRow("P", "Draw freehand"),
        new ShortcutRow("A", "Draw an arrow"),
        new ShortcutRow("R", "Draw a rectangle"),
        new ShortcutRow("T", "Place text (the ellipse tool has no key; use the toolbar)"),
        new ShortcutRow("L", "Laser pointer"),
        new ShortcutRow("Esc", "Back to the pointer"),
        new ShortcutRow("1 to 6", "Pick a drawing colour"),
        new ShortcutRow("[ and ]", "Thinner or thicker lines"),
        new ShortcutRow("Ctrl or Cmd + Z", "Undo your last mark"),
        new ShortcutRow("Shift + Delete", "Clear all marks (asks first)"),
        new ShortcutRow("?", "Show or hide this list"),
    };

    public const string Note = "Shortcuts work while the pointer is outside the remote screen and no text box has focus. "
                            + "Over the remote screen with the pointer tool, keys go to the other computer; choose a drawing tool to use the drawing keys there.";
}

public sealed record ShortcutRow(string Keys, string Action);

/// <summary>Runs the action for a shortcut. Separate from the view so it can be tested without a window.</summary>
public sealed class ViewerShortcutRouter
{
    private readonly Action _freeze, _bookmark, _errorsOnly, _sheet;
    private readonly Func<ViewerShortcut, bool>? _annotation;

    /// <param name="annotation">Handles the drawing shortcuts; returns false when it did nothing, so the key is left alone (Esc in pointer mode).</param>
    public ViewerShortcutRouter(Action freeze, Action bookmark, Action errorsOnly, Action sheet, Func<ViewerShortcut, bool>? annotation = null)
    {
        _freeze = freeze; _bookmark = bookmark; _errorsOnly = errorsOnly; _sheet = sheet; _annotation = annotation;
    }

    /// <summary>True when the key was a shortcut and has been acted on.</summary>
    public bool TryHandle(Key key, KeyModifiers modifiers, bool textInputFocused, bool keysForwardedToHost)
    {
        switch (ViewerShortcuts.Map(key, modifiers, textInputFocused, keysForwardedToHost))
        {
            case ViewerShortcut.Freeze: _freeze(); return true;
            case ViewerShortcut.Bookmark: _bookmark(); return true;
            case ViewerShortcut.ErrorsOnly: _errorsOnly(); return true;
            case ViewerShortcut.ShortcutSheet: _sheet(); return true;
            case ViewerShortcut.None: return false;
            default: return _annotation?.Invoke(ViewerShortcuts.Map(key, modifiers, textInputFocused, keysForwardedToHost)) ?? false;
        }
    }
}
