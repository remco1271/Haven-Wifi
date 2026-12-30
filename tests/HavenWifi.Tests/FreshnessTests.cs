using HavenWifi.Core;

namespace HavenWifi.Tests;

public class FreshnessTests
{
    private static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static ulong Ft(double s) => (ulong)Start.AddSeconds(s).ToFileTime();

    [Fact]
    public void Clock_timestamps_keep_only_beacons_from_this_scan()
    {
        var f = new FreshnessFilter();
        Assert.True(f.IsFresh("a", Ft(1), Start, Start.AddSeconds(3)));
        Assert.False(f.IsFresh("b", Ft(-20), Start, Start.AddSeconds(3)));
    }

    [Fact]
    public void Other_timestamps_must_change_between_scans()
    {
        var f = new FreshnessFilter();
        Assert.False(f.IsFresh("a", 500, Start, Start.AddSeconds(3)));
        Assert.False(f.IsFresh("a", 500, Start, Start.AddSeconds(3)));
        Assert.True(f.IsFresh("a", 900, Start, Start.AddSeconds(3)));
    }
}
