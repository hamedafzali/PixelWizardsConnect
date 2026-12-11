using System;
using System.Collections.Generic;
using Avalonia.Input;

namespace PixelWizard.AvaloniaClient.ViewModels;

public enum ViewerShortcut { None, Freeze, Bookmark, ErrorsOnly, ShortcutSheet }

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
        if (modifiers != KeyModifiers.None) return ViewerShortcut.None;

        return key switch
        {
            Key.F => ViewerShortcut.Freeze,
            Key.B => ViewerShortcut.Bookmark,
            Key.E => ViewerShortcut.ErrorsOnly,
            _ => ViewerShortcut.None,
        };
    }

    /// <summary>The rows of the "?" sheet. Keep in step with <see cref="Map"/>.</summary>
    public static readonly IReadOnlyList<ShortcutRow> Sheet = new[]
    {
        new ShortcutRow("F", "Freeze or unfreeze the shared frame"),
        new ShortcutRow("B", "Add a bookmark to the timeline"),
        new ShortcutRow("E", "Show only errors in the timeline"),
        new ShortcutRow("?", "Show or hide this list"),
    };

    public const string Note = "Shortcuts work while the pointer is outside the remote screen and no text box has focus. "
                            + "Over the remote screen, keys go to the other computer.";
}

public sealed record ShortcutRow(string Keys, string Action);

/// <summary>Runs the action for a shortcut. Separate from the view so it can be tested without a window.</summary>
public sealed class ViewerShortcutRouter
{
    private readonly Action _freeze, _bookmark, _errorsOnly, _sheet;

    public ViewerShortcutRouter(Action freeze, Action bookmark, Action errorsOnly, Action sheet)
    {
        _freeze = freeze; _bookmark = bookmark; _errorsOnly = errorsOnly; _sheet = sheet;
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
            default: return false;
        }
    }
}
