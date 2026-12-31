using HavenWifi.Core;

namespace HavenWifi.Tests;

public class DetailsTests
{
    private static readonly Dictionary<string, BssReading> NoLive = [];
    private static BssReading R(string bssid, string ssid, int freq, int rssi, int width = 20) =>
        new() { Bssid = bssid, Ssid = ssid, FreqMhz = freq, Channel = Channels.FromFrequency(freq), WidthMhz = width, CenterMhz = freq, Rssi = rssi };
    private static Measurement M(int second, params AdapterScan[] scans) =>
        new() { Time = new DateTimeOffset(2026, 12, 31, 12, 0, second, TimeSpan.Zero), Lat = 52.3, Lon = 5.2, Hdop = 1, Scans = [.. scans.Select(s => s with { Time = new DateTimeOffset(2026, 12, 31, 12, 0, second, TimeSpan.Zero) })] };
    private static AdapterScan S(string card, params BssReading[] r) => new() { Adapter = card, Readings = [.. r] };

    [Fact]
    public void Station_shows_latest_channel_per_band()
    {
        var st = new Station { Name = "Jetty A", Bssids = ["a", "b", "c"] };
        var info = new SurveyInfo { Stations = [st] };
        Measurement[] data = [M(1, S("x", R("a", "JHHuizen", 2412, -50), R("b", "JHHuizen", 5180, -60, 80))), M(2, S("x", R("a", "JHHuizen", 2462, -70))), M(3, S("x", R("z", "Other", 2437, -40)))];
        var d = DetailBuilder.Station("Jetty A", st, st.Bssids, info, data, null, NoLive);
        Assert.Equal(["2.4 GHz: Channel 11 (20 MHz)", "5 GHz: Channel 36 (80 MHz)"], d.Channels.Select(c => $"{c.Band}: {c.Now}"));
        Assert.Contains(new Fact("Best measured", "-50 dBm"), d.Facts);
        Assert.Contains(new Fact("Heard in", "2 of 3 measurements"), d.Facts);
        Assert.Equal(3, d.Networks.Count);
        Assert.Contains(d.Networks, n => n is { Name: "c", Radio: "Not heard yet" });
    }

    [Fact]
    public void Station_uses_live_scan_before_anything_is_recorded()
    {
        var st = new Station { Name = "New", Bssids = ["a"] };
        var d = DetailBuilder.Station("New", st, st.Bssids, new() { Stations = [st] }, [], null, new Dictionary<string, BssReading> { ["a"] = R("a", "JHHuizen", 5500, -41) });
        Assert.Equal("Channel 100 (20 MHz)", Assert.Single(d.Channels).Now);
        Assert.Contains(new Fact("Signal now", "-41 dBm at the laptop"), d.Facts);
    }

    [Fact]
    public void Station_without_bssids_explains_what_to_do()
    {
        var st = new Station { Name = "Empty" };
        var d = DetailBuilder.Station("Empty", st, st.Bssids, new() { Stations = [st] }, [], null, NoLive);
        Assert.Empty(d.Channels);
        Assert.Contains("Edit", d.NetworksTitle);
    }

    [Fact]
    public void Station_shows_the_plan()
    {
        var sim = new Simulator();
        var info = new SurveyInfo { Stations = sim.Stations() };
        var plan = new PlanResult { Radios = [new() { AccessPoint = "x", StationId = info.Stations[0].Id, Band = Band.GHz5, Channel = 100, WidthMhz = 40, ReducePowerDb = 3 }] };
        var d = DetailBuilder.Station("x", info.Stations[0], info.Stations[0].Bssids, info, [], plan, NoLive);
        Assert.StartsWith("Suggested: channel 100 (40 MHz), power: -3 dB", Assert.Single(d.Channels).Suggested);
    }

    [Fact]
    public void Measurement_lists_own_networks_first_and_averages_per_card()
    {
        var info = new SurveyInfo { Stations = [new() { Name = "Jetty A", Bssids = ["a"] }] };
        var m = M(5, S("AX200", R("a", "JHHuizen", 2412, -60), R("z", "Other", 2437, -40)), S("AX200", R("a", "JHHuizen", 2412, -64)), S("Alfa", R("a", "JHHuizen", 2412, -70)));
        var d = DetailBuilder.Measurement(m, info);
        Assert.Equal(["JHHuizen", "Other"], d.Networks.Select(n => n.Name));
        Assert.Equal("-62 dBm", d.Networks[0].Signal);
        Assert.Contains("Jetty A", d.Networks[0].Radio);
        Assert.Contains("AX200: -62 dBm, Alfa: -70 dBm", d.Networks[0].More);
        Assert.Contains(new Fact("JHmedewerker", "Not heard here"), d.Facts);
        Assert.Contains(new Fact("AX200", "2 scans, 2 networks"), d.Facts);
    }
}
