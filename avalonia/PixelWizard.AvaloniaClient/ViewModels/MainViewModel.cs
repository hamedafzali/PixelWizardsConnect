using System;
using Avalonia.Threading;
using System.Reactive;
using System.Threading.Tasks;
using ReactiveUI;
using PixelWizard.AvaloniaClient.Platform;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.Core.Interfaces;
using PixelWizard.Media.H264;
using PixelWizard.Protocol;
using PixelWizard.Signaling;

namespace PixelWizard.AvaloniaClient.ViewModels;

public enum AppScreen { ModeSelection, Viewer, Host, LiveScreen }

public class MainViewModel : ReactiveObject, IDisposable, IViewerShell, IHostShell
{
    // ── Settings ──────────────────────────────────────────────────────────────

    private readonly AppSettings _settings;

    // ── Window title ──────────────────────────────────────────────────────────

    private string _windowTitle = "PixelWizard Connect";
    public string WindowTitle { get => _windowTitle; set => this.RaiseAndSetIfChanged(ref _windowTitle, value); }

    private void UpdateWindowTitle()
    {
        WindowTitle = _screen switch
        {
            AppScreen.LiveScreen => $"PixelWizard Connect — Viewing {Viewer.ConnectedAddress}",
            AppScreen.Host when Host.IsHostRunning => "PixelWizard Connect — Hosting",
            _ => "PixelWizard Connect"
        };
    }

    // ── Onboarding ────────────────────────────────────────────────────────────

    private bool _showOnboarding;
    public bool ShowOnboarding { get => _showOnboarding; set => this.RaiseAndSetIfChanged(ref _showOnboarding, value); }
    public ReactiveCommand<Unit, Unit> DismissOnboardingCommand { get; }

    private void DismissOnboarding()
    {
        ShowOnboarding = false;
        _settings.OnboardingSeen = true;
        _settings.Save();
    }

    // ── Navigation ────────────────────────────────────────────────────────────

    private AppScreen _screen = AppScreen.ModeSelection;
    private AppScreen Screen
    {
        get => _screen;
        set
        {
            _screen = value;
            this.RaisePropertyChanged(nameof(ShowModeSelection));
            this.RaisePropertyChanged(nameof(ShowViewerPanel));
            this.RaisePropertyChanged(nameof(ShowHostPanel));
            this.RaisePropertyChanged(nameof(IsViewing));
            RaiseRoleChanged();
            RaiseScreenPlacementChanged();
            UpdateWindowTitle();
        }
    }

    // ── Role (DESIGN-SYSTEM 6a): derived from what the person is doing, never stored or chosen ──

    public SessionRole Role => SessionRoles.Resolve(_screen, Host.IsHostRunning);
    public bool IsCalmHelper   => Role == SessionRole.CalmHelper;
    public bool IsProWorkbench => Role == SessionRole.ProWorkbench;

    private void RaiseRoleChanged()
    {
        this.RaisePropertyChanged(nameof(Role));
        this.RaisePropertyChanged(nameof(IsCalmHelper));
        this.RaisePropertyChanged(nameof(IsProWorkbench));
    }

    private void RaiseScreenPlacementChanged()
    {
        this.RaisePropertyChanged(nameof(ShowScreenDisplay));
        this.RaisePropertyChanged(nameof(ShowScreenWindow));
        this.RaisePropertyChanged(nameof(ShowSidebar));
    }

    void IViewerShell.ShowLiveScreen() => Screen = AppScreen.LiveScreen;
    void IViewerShell.ShowConnectScreen(bool onlyFromLive)
    {
        if (!onlyFromLive || Screen == AppScreen.LiveScreen) Screen = AppScreen.Viewer;
    }
    void IViewerShell.WriteClipboard(string text) => ClipboardCallback?.Invoke(text);
    bool IHostShell.TryWriteClipboard(string text)
    {
        if (ClipboardCallback == null) return false;
        _ = ClipboardCallback(text);
        return true;
    }

    public bool ShowModeSelection => _screen == AppScreen.ModeSelection;
    public bool ShowViewerPanel   => _screen == AppScreen.Viewer;
    public bool ShowHostPanel     => _screen == AppScreen.Host;
    // Live on a remote screen, whether it is shown in this window or in its own.
    public bool IsViewing         => _screen == AppScreen.LiveScreen;
    public bool ShowScreenDisplay => IsViewing && !_screenInOwnWindow;
    public bool ShowScreenWindow  => IsViewing && _screenInOwnWindow;

    // Pop out puts the remote screen in its own window. The choice lasts for the app run, so
    // the next connection opens the same way; closing that window brings the screen back.
    private bool _screenInOwnWindow;
    public bool ScreenInOwnWindow
    {
        get => _screenInOwnWindow;
        set
        {
            if (_screenInOwnWindow == value) return;
            _screenInOwnWindow = value;
            this.RaisePropertyChanged();
            RaiseScreenPlacementChanged();
        }
    }

    // The sidebar is collapsed while viewing so the remote screen gets the full width; the
    // toolbar's Panel button brings it back. Its live stats are duplicated in the toolbar.
    private bool _sidebarCollapsedWhileViewing = true;
    public bool ShowSidebar => !(ShowScreenDisplay && _sidebarCollapsedWhileViewing);

    // ── Platform ──────────────────────────────────────────────────────────────

    public bool CanHost => Host.CanHost;
    public string HostCardSubtitle => CanHost
        ? "Share your screen — available on this device"
        : "Share your screen — host not available on this platform";

    // ── Shared state ──────────────────────────────────────────────────────────

    private string _status = "Choose a mode to begin";
    public string Status { get => _status; set => this.RaiseAndSetIfChanged(ref _status, value); }

    // ── Feature 4: Chat (and clipboard send) ──────────────────────────────────

    public ChatViewModel Chat { get; }

    // ── Viewer role ───────────────────────────────────────────────────────────

    public ViewerViewModel Viewer { get; }

    // ── Host role ─────────────────────────────────────────────────────────────

    public HostViewModel Host { get; }

    // ── Commands ──────────────────────────────────────────────────────────────

    public ReactiveCommand<Unit, Unit> GoHostCommand             { get; }
    public ReactiveCommand<Unit, Unit> GoViewerCommand           { get; }
    public ReactiveCommand<Unit, Unit> BackCommand               { get; }
    public ReactiveCommand<Unit, Unit> ToggleSidebarCommand      { get; }
    public ReactiveCommand<Unit, Unit> PopOutScreenCommand       { get; }
    public ReactiveCommand<Unit, Unit> DockScreenCommand         { get; }

    // ── Internal state ────────────────────────────────────────────────────────

    /// <summary>The one dismissible panel for connection, screen-permission and AI failures.</summary>
    public FailurePanelViewModel Failure { get; } = new();

    /// <summary>The saved-history switch and clear button (shown on the start screen).</summary>
    public HistorySettingsViewModel History { get; }

    public Func<string, Task>?       ClipboardCallback   { get; set; }
    public Func<Task<string?>>?      GetClipboardCallback { get; set; }

    // ── Constructor ───────────────────────────────────────────────────────────

    // Tests pass their own settings so they never touch the user's settings file.
    public MainViewModel(AppSettings settings)
        : this(settings, HostProviderFactory.Create(), new WebRtcRelayConnector()) { }

    // App is the composition root: it builds the services and passes them in.
    public MainViewModel(AppSettings settings, IHostProvider hostProvider, IRelayConnector relay)
    {
        _settings = settings;
        GoHostCommand             = ReactiveCommand.Create(GoHost);
        GoViewerCommand           = ReactiveCommand.Create(() => { Screen = AppScreen.Viewer; });
        BackCommand               = ReactiveCommand.Create(GoBack);
        ToggleSidebarCommand      = ReactiveCommand.Create(() =>
        {
            _sidebarCollapsedWhileViewing = !_sidebarCollapsedWhileViewing;
            this.RaisePropertyChanged(nameof(ShowSidebar));
        });
        PopOutScreenCommand       = ReactiveCommand.Create(() => { ScreenInOwnWindow = true; });
        DockScreenCommand         = ReactiveCommand.Create(() => { ScreenInOwnWindow = false; });
        Chat = new ChatViewModel(ActiveChatLink,
            () => GetClipboardCallback?.Invoke() ?? Task.FromResult<string?>(null));
        System.Diagnostics.Debug.WriteLine($"[Video] {FfmpegBootstrap.Status}");
        Viewer = new ViewerViewModel(this, Chat, _settings, relay, HelloFactory.Viewer(FfmpegBootstrap.CanDecode));
        Host   = new HostViewModel(this, Chat, _settings, relay, HelloFactory.Host(FfmpegBootstrap.CanEncode), hostProvider);
        Host.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HostViewModel.IsHostRunning)) { UpdateWindowTitle(); RaiseRoleChanged(); }
        };
        DismissOnboardingCommand  = ReactiveCommand.Create(DismissOnboarding);
        History = new HistorySettingsViewModel(_settings);
        Viewer.Failed += n => Dispatcher.UIThread.Post(() => Failure.Show(n));
        Host.Failed   += n => Dispatcher.UIThread.Post(() => Failure.Show(n));

        ShowOnboarding = !_settings.OnboardingSeen;
    }

    // ── Navigation ────────────────────────────────────────────────────────────

    private void GoHost()
    {
        Host.LoadMonitors();
        Screen = AppScreen.Host;
    }

    private void GoBack()
    {
        if (Host.IsHostRunning) Host.Stop();
        Viewer.Disconnect();
        Screen = AppScreen.ModeSelection;
    }

    // ── Feature 1/4: Clipboard and chat go to whichever session is live ───────

    private ChatLink? ActiveChatLink()
    {
        if (Viewer.ActiveChatLink is { } viewer) return viewer;
        return Host.ActiveChatLink;
    }

    // ── Dispose ───────────────────────────────────────────────────────────────

    public void Dispose()
    {
        Host.Dispose();
        Viewer.Dispose();
    }
}
