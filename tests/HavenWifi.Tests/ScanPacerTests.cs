using HavenWifi.Core;

namespace HavenWifi.Tests;

public class ScanPacerTests
{
    /// <summary>Simulates a card that refuses scans sooner than it needs; returns failures early and late.</summary>
    private static (int Early, int Late, ScanPacer Pacer) Run(double needsMs)
    {
        var p = new ScanPacer();
        int early = 0, late = 0;
        for (int i = 0; i < 400; i++)
        {
            if (p.Pause.TotalMilliseconds < needsMs) { p.Failed(); if (i < 100) early++; else late++; }
            else p.Succeeded();
        }
        return (early, late, p);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(700)]
    [InlineData(1500)]
    [InlineData(4000)]
    public void Settles_on_a_pause_the_card_accepts(double needsMs)
    {
        var (early, late, p) = Run(needsMs);
        Assert.True(early <= 6, $"{early} failures");
        Assert.True(late <= 3, $"{late} late failures");
        Assert.True(p.Pause.TotalMilliseconds >= needsMs * .8);
        Assert.Equal(0, p.FailuresInARow > 1 ? 1 : 0);
    }

    [Fact]
    public void Fast_card_stays_fast_and_pause_has_a_limit()
    {
        Assert.True(Run(0).Pacer.Pause.TotalMilliseconds <= 300);
        var p = new ScanPacer();
        for (int i = 0; i < 50; i++) p.Failed();
        Assert.Equal(6, p.Pause.TotalSeconds);
        Assert.Equal(50, p.FailuresInARow);
    }
}
