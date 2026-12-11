using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Threading;
using PixelWizard.AvaloniaClient.Platform;
using PixelWizard.Core.Collaboration;

namespace PixelWizard.AvaloniaClient.Overlay;

/// <summary>
/// Owns the overlay windows for the captured screens and keeps them in step with <see cref="HostOverlayModel"/>.
/// All window work happens on the UI thread (model events are re-posted here). Nothing here touches input.
/// </summary>
public sealed class HostOverlayController : IDisposable
{
    private readonly HostOverlayModel _model;
    private readonly OverlayWindowGuard _guard;
    private readonly Func<IReadOnlyList<PixelRect>> _capturedScreens;
    private readonly Dictionary<PixelRect, OverlayWindow> _windows = new();
    private readonly DispatcherTimer _laserTimer;
    private readonly HashSet<PixelRect> _refused = new(); // screens whose overlay could not be made click-through: not retried until the overlay empties
    private bool _disposed;

    /// <summary>Raised on the UI thread right after an overlay window is first shown, so the badge and any dialog can re-assert their z-order above it.</summary>
    public event Action? OverlayShown;

    public HostOverlayController(HostOverlayModel model, IOverlayWindowNative native, Func<IReadOnlyList<PixelRect>> capturedScreens)
    {
        _model = model;
        _capturedScreens = capturedScreens;
        _guard = new OverlayWindowGuard(native, model.LogWarning);
        _laserTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _laserTimer.Tick += (_, _) => Refresh();
        _model.Changed += QueueRefresh;
    }

    private void QueueRefresh()
    {
        if (_disposed) return;
        // Model events can come from transport threads; drawing is UI-thread only.
        Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Render);
    }

    /// <summary>UI thread only.</summary>
    public void Refresh()
    {
        if (_disposed) return;
        Dispatcher.UIThread.VerifyAccess();
        var screens = _capturedScreens();
        var rects = screens.Select(s => new ScreenRect(s.X, s.Y, s.Width, s.Height)).ToList();
        var frames = _model.Build(rects);

        if (frames.Count == 0) { CloseAll(); _refused.Clear(); _laserTimer.Stop(); return; }

        // Drop windows for screens that are no longer captured.
        foreach (var gone in _windows.Keys.Where(k => !screens.Contains(k)).ToList()) CloseOne(gone);

        bool shownNew = false;
        for (int i = 0; i < frames.Count; i++)
        {
            var bounds = screens[i];
            if (_refused.Contains(bounds)) continue;
            if (!_windows.TryGetValue(bounds, out var win))
            {
                win = new OverlayWindow(bounds);
                // Before the first show, never after: click-through and capture exclusion must already be in place.
                if (!_guard.PrepareBeforeShow(win.NativeHandle)) { win.Close(); _refused.Add(bounds); continue; }
                _windows[bounds] = win;
                // macOS ScreenCaptureKit leaves the overlay out of the video by window number (registered on open).
                CaptureExclusionBinder.Bind(win, warn: _model.LogWarning);
                win.Update(frames[i]);
                win.Show();
                win.Update(frames[i]); // again: the render scaling is only known once the window exists on a screen
                shownNew = true;
            }
            else win.Update(frames[i]);
        }

        if (_model.HasLaser) _laserTimer.Start(); else _laserTimer.Stop();
        if (shownNew) OverlayShown?.Invoke();
    }

    private void CloseOne(PixelRect key)
    {
        if (_windows.Remove(key, out var w)) w.Close();
    }

    private void CloseAll()
    {
        foreach (var w in _windows.Values.ToList()) w.Close();
        _windows.Clear();
    }

    public void Dispose()
    {
        _disposed = true;
        _model.Changed -= QueueRefresh;
        _laserTimer.Stop();
        CloseAll();
    }
}
