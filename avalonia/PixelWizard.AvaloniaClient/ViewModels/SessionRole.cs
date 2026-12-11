namespace PixelWizard.AvaloniaClient.ViewModels;

/// <summary>
/// Which interface the person gets (DESIGN-SYSTEM 6a). It is decided only by what they are doing:
/// hosting is the Calm Helper, viewing is the Pro Workbench. There is deliberately no setting,
/// toggle or preference that can change it, so a helped person can never land in the expert UI.
/// </summary>
public enum SessionRole { None, CalmHelper, ProWorkbench }

public static class SessionRoles
{
    /// <summary>Derives the role from the screen being shown and whether this computer is hosting.</summary>
    public static SessionRole Resolve(AppScreen screen, bool hostRunning)
    {
        // Hosting always wins: while a viewer may be watching this screen, the person at it is the helped one.
        if (hostRunning || screen == AppScreen.Host) return SessionRole.CalmHelper;
        if (screen is AppScreen.Viewer or AppScreen.LiveScreen) return SessionRole.ProWorkbench;
        return SessionRole.None;
    }
}
