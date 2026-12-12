using System;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using PixelWizard.AvaloniaClient.Input;
using PixelWizard.Core.Collaboration;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.Protocol;

namespace PixelWizard.AvaloniaClient.Views;

public partial class LiveScreenView : UserControl
{
    // The chat panel, the sidebar toggle and pop out belong to the shell, not to the viewer.
    // A button whose command is not set is hidden.
    public static readonly StyledProperty<ChatViewModel?> ChatProperty =
        AvaloniaProperty.Register<LiveScreenView, ChatViewModel?>(nameof(Chat));

    public static readonly StyledProperty<ICommand?> ToggleSidebarCommandProperty =
        AvaloniaProperty.Register<LiveScreenView, ICommand?>(nameof(ToggleSidebarCommand));

    public static readonly StyledProperty<ICommand?> PopOutCommandProperty =
        AvaloniaProperty.Register<LiveScreenView, ICommand?>(nameof(PopOutCommand));

    public ChatViewModel? Chat
    {
        get => GetValue(ChatProperty);
        set => SetValue(ChatProperty, value);
    }

    public ICommand? ToggleSidebarCommand
    {
        get => GetValue(ToggleSidebarCommandProperty);
        set => SetValue(ToggleSidebarCommandProperty, value);
    }

    public ICommand? PopOutCommand
    {
        get => GetValue(PopOutCommandProperty);
        set => SetValue(PopOutCommandProperty, value);
    }

    private ViewerViewModel? _subscribedVm;
    private TopLevel? _keyboardSource;
    private bool _pointerOverScreen;

    public LiveScreenView()
    {
        InitializeComponent();
        FitInlineTextBox.KeyDown += OnInlineTextKeyDown;
        ZoomInlineTextBox.KeyDown += OnInlineTextKeyDown;
        DataContextChanged += (_, _) =>
        {
            if (_subscribedVm != null)
            {
                _subscribedVm.FrameRendered -= OnFrameRendered;
                _subscribedVm.AnnotationsRedrawNeeded -= RedrawOverlays;
                _subscribedVm.Annotations.PropertyChanged -= OnAnnotationsPropertyChanged;
            }
            _subscribedVm = VM;
            if (_subscribedVm != null)
            {
                _subscribedVm.FrameRendered += OnFrameRendered;
                _subscribedVm.AnnotationsRedrawNeeded += RedrawOverlays;
                foreach (var o in new[] { FitOverlay, ZoomOverlay })
                {
                    o.Target = o == FitOverlay ? FitScreenImage : ZoomScreenImage;
                    o.Marks = () => _subscribedVm?.BoardSnapshot ?? Array.Empty<Annotation>();
                    o.Preview = () => _subscribedVm?.Annotations.Preview;
                }
                _subscribedVm.Annotations.PropertyChanged += OnAnnotationsPropertyChanged;
            }
        };
    }

    // A tool change decides whether keys go to the host, so the "keyboard captured" state is re-derived.
    private void OnAnnotationsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AnnotationToolbarViewModel.Route)) UpdateKeyboardActive();
        if (e.PropertyName == nameof(AnnotationToolbarViewModel.Preview)) RedrawOverlays();
        if (e.PropertyName is nameof(AnnotationToolbarViewModel.IsTextEntry) or nameof(AnnotationToolbarViewModel.TextAnchor))
            PlaceInlineText();
    }

    // The text box sits at the anchor the user clicked, on whichever image (fit or zoom) is showing.
    private void PlaceInlineText()
    {
        var vm = VM;
        if (vm == null || !vm.Annotations.IsTextEntry || vm.Annotations.TextAnchor is not { } a) return;
        foreach (var (img, panel, box) in new[] { (FitScreenImage, FitInlineText, FitInlineTextBox), (ZoomScreenImage, ZoomInlineText, ZoomInlineTextBox) })
        {
            var r = AnnotationOverlay.ImageRect(img);
            double x = Math.Clamp(r.X + a.X * r.Width, 0, Math.Max(0, img.Bounds.Width - panel.Width));
            double y = Math.Clamp(r.Y + a.Y * r.Height, 0, Math.Max(0, img.Bounds.Height - 56));
            panel.Margin = new Thickness(x, y, 0, 0);
            if (img.IsEffectivelyVisible) Avalonia.Threading.Dispatcher.UIThread.Post(() => box.Focus());
        }
    }

    // Enter sends the text, Esc drops it. Typing never reaches the host: the box has focus, and the route is Draw.
    private async void OnInlineTextKeyDown(object? sender, KeyEventArgs e)
    {
        var vm = VM;
        if (vm == null) return;
        if (e.Key == Key.Enter) { e.Handled = true; await vm.Annotations.CommitTextAsync(); }
        else if (e.Key == Key.Escape) { e.Handled = true; vm.Annotations.CancelText(); }
    }

    private void RedrawOverlays()
    {
        FitOverlay.InvalidateVisual();
        ZoomOverlay.InvalidateVisual();
    }

    private ViewerViewModel? VM => DataContext as ViewerViewModel;

    // Frames are drawn into the same bitmap in place, so the Images must be told to repaint.
    private void OnFrameRendered()
    {
        FitScreenImage.InvalidateVisual();
        ZoomScreenImage.InvalidateVisual();
    }

    // ── Keyboard ─────────────────────────────────────────────────────────────

    // Keys are taken from the whole window, not just this view, so a key released while
    // focus is elsewhere still reaches the host.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _keyboardSource = TopLevel.GetTopLevel(this);
        _keyboardSource?.AddHandler(KeyDownEvent, OnKeyDown);
        _keyboardSource?.AddHandler(KeyUpEvent, OnKeyUp);
        if (_keyboardSource is WindowBase window)
            window.PropertyChanged += OnWindowPropertyChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _keyboardSource?.RemoveHandler(KeyDownEvent, OnKeyDown);
        _keyboardSource?.RemoveHandler(KeyUpEvent, OnKeyUp);
        if (_keyboardSource is WindowBase window)
            window.PropertyChanged -= OnWindowPropertyChanged;
        _keyboardSource = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        var vm = VM;
        if (vm == null) return;
        // Pro Workbench shortcuts: never while a text box has focus, never while keys go to the host.
        bool textFocused = _keyboardSource?.FocusManager?.GetFocusedElement() is TextBox;
        if (vm.Shortcuts.TryHandle(e.Key, e.KeyModifiers, textFocused, vm.KeyboardActive))
        {
            e.Handled = true;
            return;
        }
        if (!vm.KeyboardActive) return;
        int vk = KeyMapper.ToVirtualKey(e.Key);
        if (vk == 0) return;
        e.Handled = true;
        vm.SendKey(vk, isDown: true);
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        var vm = VM;
        if (vm?.IsConnected != true) return;
        int vk = KeyMapper.ToVirtualKey(e.Key);
        if (vk == 0) return;
        e.Handled = true;
        vm.SendKey(vk, isDown: false);
    }

    // ── Mouse ─────────────────────────────────────────────────────────────────

    private void OnScreenPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var vm = VM;
        if (vm?.IsConnected != true || vm.RemoteScreen == null) return;
        // The routing decision lives in the view model. A drawing tool draws and never sends remote input.
        if (vm.PointerRoute != PointerRoute.Remote)
        {
            if (vm.PointerRoute == PointerRoute.Draw && sender is Image img
                && e.GetCurrentPoint(img).Properties.IsLeftButtonPressed)
            {
                var p = e.GetPosition(img);
                if (vm.Annotations.BeginGesture(p.X, p.Y, AnnotationOverlay.ImageRect(img))) e.Pointer.Capture(img);
            }
            e.Handled = true;
            return;
        }
        var (rx, ry) = ToRemote(sender as Image, e.GetPosition((Image?)sender));
        bool left = e.GetCurrentPoint((Image?)sender).Properties.IsLeftButtonPressed;
        vm.SendMouseDown(rx, ry, leftButton: left);
        e.Handled = true;
    }

    private void OnScreenPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var vm = VM;
        if (vm?.IsConnected != true || vm.RemoteScreen == null) return;
        if (vm.PointerRoute != PointerRoute.Remote)
        {
            if (sender is Image img && e.InitialPressMouseButton == MouseButton.Left)
            {
                var p = e.GetPosition(img);
                e.Pointer.Capture(null);
                _ = vm.Annotations.EndGestureAsync(p.X, p.Y);
            }
            e.Handled = true;
            return;
        }
        var (rx, ry) = ToRemote(sender as Image, e.GetPosition((Image?)sender));
        bool left = e.InitialPressMouseButton == MouseButton.Left;
        vm.SendMouseUp(rx, ry, leftButton: left);
    }

    private void OnScreenPointerMoved(object? sender, PointerEventArgs e)
    {
        var vm = VM;
        if (vm?.IsConnected != true || vm.RemoteScreen == null) return;
        if (vm.PointerRoute != PointerRoute.Remote)
        {
            if (vm.PointerRoute == PointerRoute.Draw && sender is Image img)
            {
                var p = e.GetPosition(img);
                vm.Annotations.MoveGesture(p.X, p.Y);
            }
            return;
        }
        var (rx, ry) = ToRemote(sender as Image, e.GetPosition((Image?)sender));
        vm.SendMouseMove(rx, ry);
    }

    // Avalonia's delta is in notches, positive up and left; the message's is in 120ths of
    // a notch, positive up and right. Handled, so the zoom view's scroller doesn't also move.
    private void OnScreenPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        var vm = VM;
        if (vm?.IsConnected != true || vm.RemoteScreen == null) return;
        if (vm.PointerRoute != PointerRoute.Remote) return; // a drawing tool never scrolls the host
        var (rx, ry) = ToRemote(sender as Image, e.GetPosition((Image?)sender));
        vm.SendMouseWheel(rx, ry,
            (int)Math.Round(-e.Delta.X * MouseWheelMessage.NotchDelta),
            (int)Math.Round(e.Delta.Y * MouseWheelMessage.NotchDelta));
        e.Handled = true;
    }

    private void OnScreenPointerEntered(object? sender, PointerEventArgs e)
    {
        _pointerOverScreen = true;
        UpdateKeyboardActive();
        // With nothing focused, keys go to the window, so a focused chat box doesn't also
        // get the letters meant for the host.
        _keyboardSource?.FocusManager?.ClearFocus();
    }

    private void OnScreenPointerExited(object? sender, PointerEventArgs e)
    {
        _pointerOverScreen = false;
        UpdateKeyboardActive();
    }

    // Not Activated/Deactivated: Activated is raised before IsActive is set.
    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WindowBase.IsActiveProperty) UpdateKeyboardActive();
    }

    // Keys reach this window only while it is the active one. The pointer can hover an
    // inactive window, and "Keyboard captured" must not show while keys go to another app.
    private void UpdateKeyboardActive()
    {
        if (VM is { } vm)
            vm.KeyboardActive = _pointerOverScreen && (_keyboardSource as WindowBase)?.IsActive == true
                && vm.PointerRoute == PointerRoute.Remote; // with a drawing tool, keys belong to the toolbar, never the host
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static (int x, int y) ToRemote(Image? img, Avalonia.Point pos)
    {
        if (img?.Source == null || img.Bounds.Width <= 0 || img.Bounds.Height <= 0)
            return (0, 0);

        var src = img.Source;
        double srcW = src.Size.Width;
        double srcH = src.Size.Height;

        // Uniform stretch: find the rendered image area inside the Image control
        double ctrlW = img.Bounds.Width;
        double ctrlH = img.Bounds.Height;
        double scale = Math.Min(ctrlW / srcW, ctrlH / srcH);
        double rendW = srcW * scale;
        double rendH = srcH * scale;
        double offX  = (ctrlW - rendW) / 2;
        double offY  = (ctrlH - rendH) / 2;

        int rx = (int)Math.Clamp((pos.X - offX) / scale, 0, srcW - 1);
        int ry = (int)Math.Clamp((pos.Y - offY) / scale, 0, srcH - 1);
        return (rx, ry);
    }
}
