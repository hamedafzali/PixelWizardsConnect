using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;
using System.Collections.Generic;
using PixelWizard.AvaloniaClient.Overlay;
using PixelWizard.AvaloniaClient.Platform;
using PixelWizard.Core.Collaboration;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.AvaloniaClient.Views;
using PixelWizard.Signaling;

namespace PixelWizard.AvaloniaClient;

public class App : Application
{
    private ViewingBadgeWindow? _badgeWindow;
    private MainWindow?         _mainWindow;
    private MainViewModel?      _vm;
    private ConsentDialog?      _consentDialog;
    private AiConsentDialog?    _aiConsentDialog;
    private HostOverlayController? _overlay;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _vm     = new MainViewModel(AppSettings.Load(), HostProviderFactory.Create(), new WebRtcRelayConnector());
            _mainWindow = new MainWindow { DataContext = _vm };

            // ── Feature 1 / Clipboard read ────────────────────────────────────
            _vm.ClipboardCallback = async text =>
            {
                var clipboard = TopLevel.GetTopLevel(_mainWindow)?.Clipboard;
                if (clipboard != null) await clipboard.SetTextAsync(text);
            };

            _vm.GetClipboardCallback = async () =>
            {
                var clipboard = TopLevel.GetTopLevel(_mainWindow)?.Clipboard;
                return clipboard == null ? null : await clipboard.GetTextAsync();
            };

            // ── Consent dialog ────────────────────────────────────────────────
            _vm.Host.ConsentCallback = async endpoint =>
            {
                var tcs    = new TaskCompletionSource<bool>();
                var dialog = new ConsentDialog(endpoint);
                _consentDialog = dialog;
                dialog.Closed += (_, _) =>
                {
                    if (_consentDialog == dialog) _consentDialog = null;
                    tcs.TrySetResult(dialog.Result == true);
                };
                dialog.Show();
                return await tcs.Task;
            };

            // ── Host AI consent step (separate from the screen-share dialog above) ──
            // Shown only when the session raises AiConsentRequested, which happens after screen-share approval.
            _vm.Host.Ai.ShowDialog = dialogVm =>
            {
                var tcs    = new TaskCompletionSource();
                var dialog = new AiConsentDialog { DataContext = dialogVm };
                _aiConsentDialog = dialog;
                dialog.Closed += (_, _) =>
                {
                    if (_aiConsentDialog == dialog) _aiConsentDialog = null;
                    tcs.TrySetResult();
                };
                dialog.Show();
                return tcs.Task;
            };

            // ── Pin-mismatch dialog (T12) ─────────────────────────────────────
            _vm.Viewer.PinMismatchCallback = async (key, expected, actual) =>
            {
                var tcs    = new TaskCompletionSource<bool>();
                var dialog = new PinMismatchDialog(key, expected, actual);
                dialog.Closed += (_, _) => tcs.TrySetResult(dialog.Result == true);
                dialog.Show();
                return await tcs.Task;
            };

            // ── AI summary: save to a local file (explicit button only) ───────
            _vm.Viewer.Ai.SaveFileCallback = async (suggestedName, text) =>
            {
                try
                {
                    var file = await _mainWindow.StorageProvider.SaveFilePickerAsync(
                        new Avalonia.Platform.Storage.FilePickerSaveOptions
                        {
                            Title = "Save the AI-generated summary",
                            SuggestedFileName = suggestedName,
                            DefaultExtension = "txt",
                        });
                    if (file == null) return false;
                    await using var stream = await file.OpenWriteAsync();
                    stream.SetLength(0);
                    await using var writer = new StreamWriter(stream);
                    await writer.WriteAsync(text);
                    return true;
                }
                catch { return false; }
            };

            // ── Feature 7: Tray icon ──────────────────────────────────────────
            var trayIcon = SetupTrayIcon(_mainWindow, _vm);

            // Update tray tooltip when TrayTooltip property changes.
            _vm.Host.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(HostViewModel.TrayTooltip) && trayIcon != null)
                    trayIcon.ToolTipText = _vm.Host.TrayTooltip;
            };

            // Feature 7: hide to tray on close while hosting instead of exiting.
            _mainWindow.Closing += (_, e) =>
            {
                if (_vm.Host.IsHostRunning)
                {
                    e.Cancel = true;
                    _mainWindow.Hide();
                }
            };

            // ── Host annotation overlay (ADR-002 B3) ─────────────────────────
            _vm.Host.Overlay.IsConsentOpen = () => _consentDialog != null || _aiConsentDialog != null;
            _overlay = new HostOverlayController(_vm.Host.Overlay, new OverlayWindowNative(), CapturedScreens);
            // The overlay is topmost too, so the badge and any dialog re-assert their order above it.
            _overlay.OverlayShown += () => { Reassert(_badgeWindow); Reassert(_consentDialog); Reassert(_aiConsentDialog); };

            // ── Feature 8: Viewing badge callbacks ────────────────────────────
            _vm.Host.ShowViewingBadgeCallback = () =>
            {
                if (_badgeWindow != null) return;
                _badgeWindow = new ViewingBadgeWindow { DataContext = _vm.Host };

                // Anchored to the top-right of the primary screen; re-anchored when the controls change its size.
                var badge = _badgeWindow;
                void Anchor()
                {
                    var screen = _mainWindow.Screens?.Primary;
                    if (screen == null) return;
                    double k = badge.RenderScaling;
                    int x = screen.WorkingArea.X + screen.WorkingArea.Width - (int)(badge.Bounds.Width * k) - 10;
                    int y = screen.WorkingArea.Y + 10;
                    badge.Position = new PixelPoint(x, y);
                }
                badge.SizeChanged += (_, _) => Anchor();

                // macOS: keep the badge out of the captured video too (registered by window number once open).
                CaptureExclusionBinder.Bind(_badgeWindow, warn: _vm.Host.Overlay.LogWarning);
                _badgeWindow.Show();
                PublishBadgeBounds();
                _badgeWindow.PositionChanged += (_, _) => PublishBadgeBounds();
                _badgeWindow.SizeChanged += (_, _) => PublishBadgeBounds();
            };

            _vm.Host.HideViewingBadgeCallback = () =>
            {
                _badgeWindow?.Close();
                _badgeWindow = null;
                _vm.Host.Overlay.BadgeBounds = null;
            };

            desktop.MainWindow = _mainWindow;
            // Not before: finishing launch resets the Dock icon, and that runs after Opened.
            _mainWindow.Opened += (_, _) => Dispatcher.UIThread.Post(MacDockIcon.Apply, DispatcherPriority.ApplicationIdle);
        }

        base.OnFrameworkInitializationCompleted();
    }

    // The captured monitor's bounds in physical pixels. Avalonia's screen order is matched to the capture
    // index best-effort; anything out of range falls back to the primary screen.
    private IReadOnlyList<PixelRect> CapturedScreens()
    {
        var screens = _mainWindow?.Screens;
        if (screens == null) return Array.Empty<PixelRect>();
        int i = _vm?.Host.SelectedMonitorIndex ?? 0;
        var all = screens.All;
        var s = i >= 0 && i < all.Count ? all[i] : screens.Primary;
        return s == null ? Array.Empty<PixelRect>() : new[] { s.Bounds };
    }

    private void PublishBadgeBounds()
    {
        if (_badgeWindow == null || _vm == null) return;
        double k = _badgeWindow.RenderScaling;
        _vm.Host.Overlay.BadgeBounds = new ScreenRect(_badgeWindow.Position.X, _badgeWindow.Position.Y,
            _badgeWindow.Bounds.Width * k, _badgeWindow.Bounds.Height * k);
    }

    private static void Reassert(Window? w)
    {
        if (w == null) return;
        w.Topmost = false;
        w.Topmost = true;
    }

    // ── Tray icon click handlers (wired from AXAML NativeMenuItem) ────────────

    public void OnTrayShow(object? sender, EventArgs e)
    {
        _mainWindow?.Show();
        _mainWindow?.Activate();
    }

    public void OnTrayQuit(object? sender, EventArgs e)
    {
        _overlay?.Dispose();
        _vm?.Dispose();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
            life.Shutdown();
    }

    // ── Feature 7: Build tray icon programmatically ───────────────────────────

    private static TrayIcon? SetupTrayIcon(MainWindow window, MainViewModel vm)
    {
        try
        {
            var trayIcons = TrayIcon.GetIcons(Current!);
            if (trayIcons == null || trayIcons.Count == 0) return null;

            var trayIcon = trayIcons[0];
            trayIcon.Icon = MakeTrayIcon();

            return trayIcon;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Loads the bundled app icon for the tray (falls back to a drawn square).</summary>
    private static WindowIcon? MakeTrayIcon()
    {
        try
        {
            var uri = new Uri("avares://PixelWizard.AvaloniaClient/Assets/app-icon.png");
            using var asset = AssetLoader.Open(uri);
            return new WindowIcon(asset);
        }
        catch
        {
            // Fallback: draw a simple blue square so the tray still has an icon.
            try
            {
                using var bmp = new SKBitmap(16, 16);
                using var canvas = new SKCanvas(bmp);
                canvas.Clear(SKColors.Transparent);
                using var paint = new SKPaint { Color = new SKColor(37, 99, 235), IsAntialias = true };
                canvas.DrawRoundRect(1, 1, 14, 14, 3, 3, paint);
                using var stream = new MemoryStream();
                bmp.Encode(stream, SKEncodedImageFormat.Png, 100);
                stream.Position = 0;
                return new WindowIcon(stream);
            }
            catch { return null; }
        }
    }
}
