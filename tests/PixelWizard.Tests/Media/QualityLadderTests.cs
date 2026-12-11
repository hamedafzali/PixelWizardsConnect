using PixelWizard.Core.Media;
using Xunit;

namespace PixelWizard.Tests.Media;

public class QualityLadderTests
{
    private static LinkSample Good(double s) => new(TimeSpan.FromSeconds(s), 50, 0, false);
    private static LinkSample Bad(double s) => new(TimeSpan.FromSeconds(s), 500, 0, false);
    private static LinkSample Lossy(double s, double loss) => new(TimeSpan.FromSeconds(s), 80, loss, false);
    private static LinkSample Neutral(double s) => new(TimeSpan.FromSeconds(s), 300, 0, false);

    [Fact]
    public void StartsOnTheBestRung_AndStaysThereOnAGoodLink()
    {
        var l = new QualityLadder();
        for (int i = 1; i <= 120; i++) Assert.Equal(LadderChange.None, l.Observe(Good(i)).Change);
        Assert.Equal(0, l.Current.Index);
    }

    [Fact]
    public void OneBadSample_DoesNotStepDown_TwoInARowDo()
    {
        var l = new QualityLadder();
        Assert.Equal(LadderChange.None, l.Observe(Bad(1)).Change);
        var d = l.Observe(Bad(2));
        Assert.Equal(LadderChange.Down, d.Change);
        Assert.Equal(1, d.Rung.Index);
        Assert.Contains("rtt 500 ms", d.Reason);
    }

    [Fact]
    public void AGoodSampleBetweenBadOnes_ResetsTheBadStreak()
    {
        var l = new QualityLadder();
        l.Observe(Bad(1));
        l.Observe(Good(2));
        Assert.Equal(LadderChange.None, l.Observe(Bad(3)).Change);
        Assert.Equal(0, l.Current.Index);
    }

    [Fact]
    public void SevereLoss_StepsDownAtOnce_ButOnlyOneRung()
    {
        var l = new QualityLadder();
        var d = l.Observe(Lossy(1, 0.30));
        Assert.Equal(LadderChange.Down, d.Change);
        Assert.Equal(1, l.Current.Index);
        Assert.StartsWith("severe", d.Reason);
    }

    [Fact]
    public void Backpressure_AloneIsBad()
    {
        var l = new QualityLadder();
        l.Observe(new LinkSample(TimeSpan.FromSeconds(1), null, null, true));
        var d = l.Observe(new LinkSample(TimeSpan.FromSeconds(2), null, null, true));
        Assert.Equal(LadderChange.Down, d.Change);
        Assert.Contains("send queue backed up", d.Reason);
    }

    [Fact]
    public void SustainedLoss_WalksDownEveryH264Rung_BeforeMediaJpeg()
    {
        var l = new QualityLadder();
        var seen = new List<int>();
        for (int i = 1; i <= 20; i++)
        {
            var d = l.Observe(Lossy(i, 0.08));
            if (d.Change == LadderChange.Down) seen.Add(d.Rung.Index);
        }
        Assert.Equal(new[] { 1, 2, 3, 4 }, seen);
        Assert.True(l.Current.Jpeg);
        Assert.Equal(LadderChange.None, l.Observe(Lossy(21, 0.08)).Change); // the floor holds
        Assert.Equal(LadderChange.None, l.Observe(Lossy(22, 0.08)).Change);
    }

    [Fact]
    public void Recovery_StepsUpOneRungPerUpHold_AllTheWayBack()
    {
        var l = new QualityLadder();
        for (int i = 1; i <= 8; i++) l.Observe(Bad(i));
        Assert.Equal(4, l.Current.Index);

        var ups = new List<(double At, int Rung)>();
        for (int t = 9; t <= 9 + 60; t++)
        {
            var d = l.Observe(Good(t));
            if (d.Change == LadderChange.Up) ups.Add((t, d.Rung.Index));
        }
        // the good streak starts at 9 s, each rung needs its own full 10 s hold
        Assert.Equal(new (double, int)[] { (19, 3), (29, 2), (39, 1), (49, 0) }, ups);
    }

    [Fact]
    public void NeutralSamples_NeitherStepDownNorCountTowardRecovery()
    {
        var l = new QualityLadder();
        l.Observe(Bad(1)); l.Observe(Bad(2));
        Assert.Equal(1, l.Current.Index);
        for (int t = 3; t <= 40; t++)
        {
            var d = l.Observe(t % 5 == 0 ? Neutral(t) : Good(t));
            Assert.Equal(LadderChange.None, d.Change); // a neutral sample every 5 s breaks each 10 s good streak
        }
        Assert.Equal(1, l.Current.Index);
    }

    [Fact]
    public void AFlap_DoublesTheUpHold_CappedAtTheMaximum_ThenSettles()
    {
        var o = new QualityLadderOptions();
        var l = new QualityLadder(options: o);
        double t = 0;
        void Down() { l.Observe(Bad(++t)); Assert.Equal(LadderChange.Down, l.Observe(Bad(++t)).Change); }
        void UpAfter(TimeSpan hold)
        {
            double start = ++t;
            l.Observe(Good(start));
            for (int i = 1; i < hold.TotalSeconds; i++) Assert.Equal(LadderChange.None, l.Observe(Good(++t)).Change);
            Assert.Equal(LadderChange.Up, l.Observe(Good(++t)).Change);
        }

        Down();
        UpAfter(TimeSpan.FromSeconds(10));
        Down();                                  // within 10 s of the step up: a flap
        Assert.Equal(TimeSpan.FromSeconds(20), l.CurrentUpHold);
        UpAfter(TimeSpan.FromSeconds(20));
        Down();
        Assert.Equal(TimeSpan.FromSeconds(40), l.CurrentUpHold);
        UpAfter(TimeSpan.FromSeconds(40));
        Down();
        Assert.Equal(o.MaxUpHold, l.CurrentUpHold); // 80 s capped at 60 s

        // 60 s with no step down: the link has settled and the hold returns to its base
        double settledAt = t + o.MaxUpHold.TotalSeconds;
        while (t < settledAt) l.Observe(Neutral(++t));
        Assert.Equal(o.UpHold, l.CurrentUpHold);
    }

    [Fact]
    public void AStepDownLongAfterAStepUp_IsNotAFlap()
    {
        var l = new QualityLadder();
        l.Observe(Bad(1)); l.Observe(Bad(2));
        for (int t = 3; t <= 13; t++) l.Observe(Good(t));
        Assert.Equal(0, l.Current.Index);
        for (int t = 14; t <= 40; t++) l.Observe(Good(t));
        l.Observe(Bad(41)); l.Observe(Bad(42));
        Assert.Equal(TimeSpan.FromSeconds(10), l.CurrentUpHold);
    }

    [Fact]
    public void StaleOrInvalidSamples_AreIgnored()
    {
        var l = new QualityLadder();
        l.Observe(Bad(5));
        Assert.Equal(LadderChange.None, l.Observe(Bad(5)).Change);   // same timestamp
        Assert.Equal(LadderChange.None, l.Observe(Bad(4)).Change);   // older
        Assert.Equal(LadderChange.None, l.Observe(new LinkSample(TimeSpan.FromSeconds(6), double.NaN, null, false)).Change);
        Assert.Equal(LadderChange.None, l.Observe(new LinkSample(TimeSpan.FromSeconds(7), null, 1.5, false)).Change);
        Assert.Equal(0, l.Current.Index);
        Assert.Equal(LadderChange.Down, l.Observe(Bad(8)).Change); // the streak from 5 s still counts
    }

    [Fact]
    public void UnknownTelemetryWithoutBackpressure_CountsAsGood()
    {
        // media-jpeg has no RTCP: recovery there relies on the send queue alone
        var l = new QualityLadder(QualityLadder.JpegOnlyRungs);
        l.Observe(new LinkSample(TimeSpan.FromSeconds(1), null, null, true));
        l.Observe(new LinkSample(TimeSpan.FromSeconds(2), null, null, true));
        Assert.Equal(1, l.Current.Index);
        for (int t = 3; t <= 13; t++) l.Observe(new LinkSample(TimeSpan.FromSeconds(t), null, null, false));
        Assert.Equal(0, l.Current.Index);
    }

    [Fact]
    public void Reset_ReturnsToTheBestRungWithNoHistory()
    {
        var l = new QualityLadder();
        for (int i = 1; i <= 6; i++) l.Observe(Bad(i));
        l.Reset();
        Assert.Equal(0, l.Current.Index);
        Assert.Equal(LadderChange.None, l.Observe(Bad(1)).Change); // timestamps may restart after a reset
    }

    [Fact]
    public void DefaultLadders_AreMonotonic()
    {
        foreach (var rungs in new[] { QualityLadder.DefaultRungs, QualityLadder.H264OnlyRungs, QualityLadder.JpegOnlyRungs })
        {
            for (int i = 1; i < rungs.Count; i++)
            {
                Assert.True(rungs[i].Fps <= rungs[i - 1].Fps);
                Assert.True(rungs[i].Scale <= rungs[i - 1].Scale);
                if (!rungs[i].Jpeg) Assert.True(rungs[i].BitrateFactor < rungs[i - 1].BitrateFactor);
                if (rungs[i].Jpeg && rungs[i - 1].Jpeg) Assert.True(rungs[i].JpegQuality <= rungs[i - 1].JpegQuality);
            }
        }
        Assert.DoesNotContain(QualityLadder.H264OnlyRungs, r => r.Jpeg);
        Assert.All(QualityLadder.JpegOnlyRungs, r => Assert.True(r.Jpeg));
    }

    [Fact]
    public void InvalidLadders_AreRejected()
    {
        Assert.Throws<ArgumentException>(() => new QualityLadder(Array.Empty<QualityRung>()));
        Assert.Throws<ArgumentException>(() => new QualityLadder(new[] { new QualityRung(1, "x", 1, 15, 1) }));
        Assert.Throws<ArgumentException>(() => new QualityLadder(new[] { new QualityRung(0, "x", 1, 15, 1.5) }));
        Assert.Throws<ArgumentException>(() => new QualityLadder(new[] { new QualityRung(0, "x", 0, 15, 1) }));
        Assert.Throws<ArgumentException>(() => new QualityLadder(new[] { new QualityRung(0, "j", 0, 5, 1, Jpeg: true, JpegQuality: 0) }));
        Assert.Throws<ArgumentException>(() => new QualityLadder(new[]
        {
            new QualityRung(0, "j", 0, 5, 1, Jpeg: true, JpegQuality: 50),
            new QualityRung(1, "h", 0.5, 5, 1),
        }));
        Assert.Throws<ArgumentException>(() => new QualityLadder(options: new QualityLadderOptions { BadSamplesToStepDown = 0 }));
    }
}
