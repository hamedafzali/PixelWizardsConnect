using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PixelWizard.AI;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.AvaloniaClient.Views;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

public sealed class AccessibilityTests
{
    private static Color Token(string key)
    {
        Assert.True(Application.Current!.TryFindResource(key, out var v), key);
        return ((SolidColorBrush)v!).Color;
    }

    private static double Lum(Color c)
    {
        static double L(byte b) { var s = b / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }

    private static double Ratio(Color a, Color b)
    {
        var (x, y) = (Lum(a), Lum(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    [AvaloniaTheory]
    [InlineData("Brush.Text.Muted", "Brush.Surface")]
    [InlineData("Brush.Text.Primary", "Brush.Surface")]
    [InlineData("Brush.Screen.EmptyText", "Brush.Screen.Bg")]
    [InlineData("Brush.Screen.EmptySubtext", "Brush.Screen.Bg")]
    public void TextTokensMeetAA(string fg, string bg)
    {
        Assert.True(Ratio(Token(fg), Token(bg)) >= 4.5, $"{fg} on {bg}");
    }

    [AvaloniaFact]
    public void UnreadBadgeAndDangerTextMeetAA()
    {
        Assert.True(Ratio(Token("Brush.Badge.Unread"), Colors.White) >= 4.5);
        Assert.True(Ratio(Color.Parse("#B91C1C"), Color.Parse("#FFF1F2")) >= 4.5);
        Assert.True(Ratio(Color.Parse("#7F1D1D"), Color.Parse("#FFF1F2")) >= 4.5);
        Assert.True(Ratio(Color.Parse("#1F2937"), Color.Parse("#FFF1F2")) >= 4.5);
    }

    [Fact]
    public void ConnectionNoticeUsesFriendlyWordsAndNeverAnExceptionName()
    {
        var n = FailureNotices.ForConnection(new TimeoutException("boom"));
        Assert.Equal(FailureKind.Connection, n.Kind);
        Assert.DoesNotContain("Exception", n.Spoken);
        Assert.False(string.IsNullOrWhiteSpace(n.What));
        Assert.False(string.IsNullOrWhiteSpace(n.NextStep));
    }

    [Fact]
    public void CaptureNoticeSaysWhatToDoAndHeuristicRecognisesIt()
    {
        var n = FailureNotices.ForCapture();
        Assert.Contains("screen recording", n.NextStep);
        Assert.True(FailureNotices.LooksLikeCapturePermission(new UnauthorizedAccessException()));
        Assert.True(FailureNotices.LooksLikeCapturePermission(new InvalidOperationException("Screen Recording is off")));
        Assert.False(FailureNotices.LooksLikeCapturePermission(new TimeoutException("x")));
    }

    [Fact]
    public void AiNoticeMapsProviderFailures()
    {
        var n = FailureNotices.ForAi(new AiProviderException(AiProviderFailure.Timeout, "x"));
        Assert.Equal(FailureKind.AiProvider, n.Kind);
        Assert.Contains("took too long", n.What);
        Assert.Contains("could not finish", FailureNotices.ForAi(new InvalidOperationException()).What);
    }

    [Fact]
    public void PanelShowsReplacesAndDismisses()
    {
        var p = new FailurePanelViewModel();
        Assert.False(p.IsVisible);
        p.Show(FailureNotices.ForCapture());
        Assert.True(p.IsVisible);
        p.Show(FailureNotices.ForConnection(new TimeoutException()));
        Assert.Equal("Could not connect", p.Title);
        p.DismissCommand.Execute().Subscribe();
        Assert.False(p.IsVisible);
        Assert.Equal("", p.What);
    }

    [AvaloniaFact]
    public void PanelRendersTextAndDismissButtonRemovesIt()
    {
        var p = new FailurePanelViewModel();
        var view = new FailurePanelView { DataContext = p };
        view.Bind(Visual.IsVisibleProperty, new Avalonia.Data.Binding(nameof(FailurePanelViewModel.IsVisible)));
        var w = new Window { Content = view, Width = 700, Height = 300 };
        w.Show();
        p.Show(FailureNotices.ForCapture());
        Dispatcher.UIThread.RunJobs();
        Assert.True(view.IsEffectivelyVisible);
        var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("This computer is not allowing screen sharing yet", texts);
        var btn = view.GetVisualDescendants().OfType<Button>().Single();
        Assert.True(btn.Bounds.Height >= 44);
        btn.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(view.IsEffectivelyVisible);
        w.Close();
    }
}
