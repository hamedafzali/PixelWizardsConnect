using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PixelWizard.AvaloniaClient.ViewModels;

namespace PixelWizard.AvaloniaClient.Views;

/// <summary>
/// The host's AI consent window. All decisions live in <see cref="AiConsentDialogViewModel"/>; this only wires
/// the keys and the close button to it: Escape and closing deny, focus starts on "Don't allow".
/// </summary>
public partial class AiConsentDialog : Window
{
    private AiConsentDialogViewModel? _vm;

    public AiConsentDialog()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { _vm?.Deny(); e.Handled = true; }
        };
        Opened += (_, _) => DenyButton.Focus();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null) _vm.Completed -= OnCompleted;
        _vm = DataContext as AiConsentDialogViewModel;
        if (_vm != null) _vm.Completed += OnCompleted;
    }

    // The decision may be made on any thread (a session event). Closing is done on the UI thread.
    private void OnCompleted() => Dispatcher.UIThread.Post(Close);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The close button, Alt+F4 or the system: nobody pressed Allow, so it is a deny.
        _vm?.Deny();
        base.OnClosing(e);
    }

    private void OnDeny(object? sender, RoutedEventArgs e) => _vm?.Deny();
    private void OnAllow(object? sender, RoutedEventArgs e) => _vm?.Allow();
}
