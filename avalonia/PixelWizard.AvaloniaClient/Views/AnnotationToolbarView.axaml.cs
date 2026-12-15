using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using PixelWizard.AvaloniaClient.ViewModels;

namespace PixelWizard.AvaloniaClient.Views;

public partial class AnnotationToolbarView : UserControl
{
    public AnnotationToolbarView()
    {
        InitializeComponent();
        // The colour swatches are one of a group: unchecking the current colour is not a choice, so it snaps back.
        AddHandler(ToggleButton.IsCheckedChangedEvent, OnUnchecked);
    }

    private static void OnUnchecked(object? sender, RoutedEventArgs e)
    {
        if (e.Source is ToggleButton { DataContext: AnnotationToolbarViewModel.Swatch { IsSelected: true } } t && t.IsChecked != true)
            t.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
    }
}
