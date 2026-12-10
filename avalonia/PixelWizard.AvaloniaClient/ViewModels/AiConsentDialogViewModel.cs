using System;
using System.Threading.Tasks;
using ReactiveUI;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.Core.Ai;

namespace PixelWizard.AvaloniaClient.ViewModels;

/// <summary>
/// The decision logic of the host's AI consent step (DESIGN-SYSTEM section 7), separate from the screen-share
/// dialog. Deny is the default and the only way out other than an explicit Allow: closing, Escape, a lost session
/// and a changed consent state all end as <see cref="AiScopes.None"/>. No scope is ticked at the start, nothing is
/// remembered, there is no timeout, and the result can never include more than <see cref="AiConsent.GrantableScopes"/>
/// that was also requested. Thread-safe: a session event may deny from any thread.
/// </summary>
public sealed class AiConsentDialogViewModel : ReactiveObject
{
    private readonly object _gate = new();
    private readonly TaskCompletionSource<AiScopes> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly AiConsentRequest _request;
    private bool _timelineChecked;
    private bool _decided;

    public AiConsentDialogViewModel(AiConsentRequest request)
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
    }

    /// <summary>Raised once, when the decision is made. May be raised on any thread.</summary>
    public event Action? Completed;

    public string Title => AiWording.RequestTitle;
    public string Heading => "Your helper wants to use an AI assistant";

    /// <summary>"Your helper says the AI runs: ..." The provider name is untrusted text from the other side.</summary>
    public string ProviderLine => $"Your helper says the AI runs: {AiWording.ProviderForHost(_request)}";

    public string ScopesIntro => "Choose what the AI may see. Nothing is allowed until you tick it.";
    public string NeverSentPictures => AiWording.NeverSentPictures;
    public string NeverSentInput => AiWording.NeverSentInput;

    public bool TimelineRequested => (_request.Scopes & AiScopes.Timeline) != 0;
    public string TimelineText => AiWording.TimelineChoice;

    public bool ScreenTextRequested => (_request.Scopes & AiScopes.ScreenText) != 0;
    public string ScreenTextText => AiWording.ScreenTextChoice;
    public string ScreenTextUnavailable => AiWording.ScreenTextUnavailable;

    /// <summary>Unticked at the start, always.</summary>
    public bool TimelineChecked
    {
        get { lock (_gate) return _timelineChecked; }
        set
        {
            lock (_gate)
            {
                if (_decided || !TimelineRequested || (AiConsent.GrantableScopes & AiScopes.Timeline) == 0) value = false;
                if (_timelineChecked == value) return;
                _timelineChecked = value;
            }
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(CanAllow));
        }
    }

    /// <summary>Allow is on only while at least one grantable, requested scope is ticked.</summary>
    public bool CanAllow
    {
        get { lock (_gate) return !_decided && _timelineChecked; }
    }

    public bool IsDecided { get { lock (_gate) return _decided; } }

    /// <summary>None until decided, and None for every way of not pressing Allow.</summary>
    public AiScopes Decision { get; private set; } = AiScopes.None;

    /// <summary>Completes with the decision. Never faults.</summary>
    public Task<AiScopes> Result => _result.Task;

    /// <summary>The Allow button. Ignored unless a scope is ticked. The result is clamped to what can be granted.</summary>
    public void Allow()
    {
        lock (_gate)
        {
            if (_decided || !_timelineChecked) return;
            var granted = AiScopes.Timeline & _request.Scopes & AiConsent.GrantableScopes;
            if (granted == AiScopes.None) return;
            Decision = granted;
            _decided = true;
        }
        Finish();
    }

    /// <summary>The "Don't allow" button, Escape, closing the window, a lost session or a changed consent state.</summary>
    public void Deny()
    {
        lock (_gate)
        {
            if (_decided) return;
            _decided = true;
            Decision = AiScopes.None;
        }
        Finish();
    }

    private void Finish()
    {
        this.RaisePropertyChanged(nameof(CanAllow));
        this.RaisePropertyChanged(nameof(IsDecided));
        _result.TrySetResult(Decision);
        Completed?.Invoke();
    }
}
