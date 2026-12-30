namespace HavenWifi.Core;

public readonly record struct ChannelBlock(int Primary, int WidthMhz, int CenterMhz)
{
    public double Low => CenterMhz - WidthMhz / 2.0;
    public double High => CenterMhz + WidthMhz / 2.0;
    public override string ToString() => $"{Primary} ({WidthMhz} MHz)";

    /// <summary>How strongly two blocks disturb each other, 0 (separate) to 1.2.
    /// Partly overlapping is worse than fully shared: the radios cannot decode each other to take turns.</summary>
    public double Overlap(ChannelBlock o)
    {
        var shared = Math.Min(High, o.High) - Math.Max(Low, o.Low);
        if (shared <= 0) return 0;
        var fraction = shared / Math.Min(WidthMhz, o.WidthMhz);
        return Channels.BandOf(CenterMhz) == Band.GHz2_4 && fraction < 1 ? 1.2 * Math.Sqrt(fraction) : fraction;
    }
}

public static class Channels
{
    public static Band BandOf(int mhz) => mhz < 3000 ? Band.GHz2_4 : mhz < 5930 ? Band.GHz5 : Band.GHz6;

    public static int FromFrequency(int mhz) => mhz switch
    {
        2484 => 14,
        < 3000 => (mhz - 2407) / 5,
        5935 => 2,
        < 5930 => (mhz - 5000) / 5,
        _ => (mhz - 5950) / 5
    };

    public static int ToFrequency(Band band, int channel) => band switch
    {
        Band.GHz2_4 => channel == 14 ? 2484 : 2407 + 5 * channel,
        Band.GHz5 => 5000 + 5 * channel,
        _ => 5950 + 5 * channel
    };

    // Channels the planner may pick, by EU rule (Decision (EU) 2022/179 as amended by 2022/2307):
    // 5150-5350 MHz (36-64) is not allowed on fixed outdoor installations, 5470-5725 MHz (100-140) is.
    private static readonly int[] Indoor5 = [36, 40, 44, 48, 52, 56, 60, 64];
    private static readonly int[] Outdoor5 = [100, 104, 108, 112, 116, 120, 124, 128, 132, 136, 140];

    /// <summary>120-128 share the band with weather radar: a 10 minute silent check and forced channel changes.</summary>
    public static bool IsWeatherRadar(ChannelBlock b) => b.High > 5600 && b.Low < 5650;
    public static bool IsIndoorOnly(ChannelBlock b) => b.CenterMhz is > 5150 and < 5350;
    public static bool NeedsDfs(ChannelBlock b) => b.High > 5250 && b.CenterMhz is > 5150 and < 5730;

    public static IReadOnlyList<ChannelBlock> Allowed(Band band, bool outdoor, int width, bool avoidWeatherRadar = true)
    {
        if (band == Band.GHz2_4)
            return [.. new[] { 1, 6, 11 }.Select(c => new ChannelBlock(c, 20, ToFrequency(band, c)))];
        IEnumerable<int> primaries = outdoor ? Outdoor5 : Indoor5.Concat(Outdoor5);
        var list = new List<ChannelBlock>();
        foreach (var ch in primaries)
        {
            var b = Block5(ch, width);
            // Only the lowest channel of each bonded block, and nothing past 5725 MHz.
            if (b.Low != ToFrequency(band, ch) - 10 || b.High > 5725) continue;
            if (avoidWeatherRadar && IsWeatherRadar(b)) continue;
            list.Add(b);
        }
        return list;
    }

    public static ChannelBlock Block5(int primary, int width)
    {
        var start = primary >= 149 ? 149 : primary >= 100 ? 100 : 36;
        var per = width / 20;
        var first = start + (primary - start) / 4 / per * per * 4;
        return new(primary, width, 5000 + 5 * first - 10 + width / 2);
    }

    public static ChannelBlock BlockOf(BssReading r) => new(r.Channel, r.WidthMhz, r.CenterMhz > 0 ? r.CenterMhz : r.FreqMhz);
}
