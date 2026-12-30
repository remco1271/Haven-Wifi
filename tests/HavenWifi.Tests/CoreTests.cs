using System.Diagnostics;
using HavenWifi.Core;

namespace HavenWifi.Tests;

public class CoreTests
{
    private static HarbourMap Map()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "HavenWifi.sln"))) dir = Path.GetDirectoryName(dir)!;
        using var s = File.OpenRead(Path.Combine(dir, "assets", "harbour-map.json"));
        return HarbourMap.Load(s);
    }

    private static string Nmea(string body) => $"${body}*{body.Aggregate(0, (a, c) => a ^ c):X2}";
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    // ---- GPS ----

    [Fact]
    public void Gga_gives_position_and_speed_from_rmc()
    {
        var p = new NmeaParser();
        Assert.Null(p.Feed(Nmea("GNRMC,120000.00,A,5218.68400,N,00514.88600,E,2.0,45.0,010126,,,A"), T0));
        var f = p.Feed(Nmea("GNGGA,120000.00,5218.68400,N,00514.88600,E,1,09,0.95,1.2,M,45.0,M,,"), T0)!;
        Assert.Equal(52.3114, f.Lat, 6);
        Assert.Equal(5.2481, f.Lon, 6);
        Assert.Equal(9, f.Satellites);
        Assert.Equal(1.029, f.SpeedMps, 3);
    }

    [Theory]
    [InlineData("$GNGGA,120000.00,5218.68400,N,00514.88600,E,1,09,0.95,1.2,M,45.0,M,,*00")]
    [InlineData("$GNGGA,1200")]
    [InlineData("")]
    [InlineData("garbage*zz")]
    public void Bad_nmea_is_ignored(string line) => Assert.Null(new NmeaParser().Feed(line, T0));

    [Fact]
    public void No_fix_is_reported_as_invalid_and_clears_the_position()
    {
        var f = new NmeaParser().Feed(Nmea("GNGGA,120000.00,,,,,0,03,99.99,,,,,,"), T0)!;
        Assert.False(f.IsValid);
        var t = new PositionTracker();
        t.Add(new(T0, 52, 5, 1, 8, 1, 0, null));
        t.Add(f);
        Assert.Null(t.At(T0));
    }

    [Fact]
    public void Tracker_interpolates_and_refuses_old_positions()
    {
        var t = new PositionTracker();
        t.Add(new(T0, 52, 5, 1, 8, 1, 0, null));
        t.Add(new(T0.AddSeconds(1), 52.0001, 5, 1, 8, 1, 0, null));
        Assert.Equal(52.00005, t.At(T0.AddSeconds(.5))!.Lat, 7);
        Assert.Null(t.At(T0.AddSeconds(10)));
    }

    [Fact]
    public void Projection_round_trips_and_matches_known_distance()
    {
        var p = new LocalProjection(52.3114, 5.2481);
        var (lat, lon) = p.ToGeo(new(123, -45));
        var q = p.ToLocal(lat, lon);
        Assert.Equal(123, q.X, 6); Assert.Equal(-45, q.Y, 6);
        Assert.Equal(111.27, p.ToLocal(52.3124, 5.2481).Y, 1);
    }

    // ---- beacons ----

    private static readonly byte[] Ssid = "JHHuizen"u8.ToArray();
    private static byte[] Ie(int id, params byte[] d) => [(byte)id, (byte)d.Length, .. d];

    [Fact]
    public void Beacon_wifi6_wpa3_80mhz()
    {
        byte[] ies = [
            .. Ie(1, 0x8C, 0x12, 0x98, 0x24), .. Ie(11, 12, 0, 128, 0, 0), .. Ie(35, 20, 0), .. Ie(45, new byte[26]),
            .. Ie(48, 1, 0, 0, 0x0F, 0xAC, 4, 1, 0, 0, 0x0F, 0xAC, 4, 1, 0, 0, 0x0F, 0xAC, 8, 0xC0, 0),
            .. Ie(61, 100, 5), .. Ie(70, 0, 0, 0, 0, 0), .. Ie(127, 0, 0, 8), .. Ie(191, new byte[12]), .. Ie(192, 1, 106, 0, 0, 0), .. Ie(255, 35, 0, 0)];
        var r = BeaconParser.Parse("aa:bb:cc:dd:ee:ff", Ssid, -60, 5500, true, ies);
        Assert.Equal(("JHHuizen", 100, 80, 5530, "Wi-Fi 6", "WPA3"), (r.Ssid, r.Channel, r.WidthMhz, r.CenterMhz, r.Standard, r.Security));
        Assert.Equal((50, 12, 20, 6.0, "kv"), (r.Utilization!.Value, r.Clients!.Value, r.TxPowerDbm!.Value, r.MinBasicRate!.Value, r.Roaming));
    }

    [Fact]
    public void Beacon_mixed_wpa2_wpa3_and_40mhz_below()
    {
        byte[] ies = [.. Ie(48, 1, 0, 0, 0x0F, 0xAC, 4, 1, 0, 0, 0x0F, 0xAC, 4, 2, 0, 0, 0x0F, 0xAC, 2, 0, 0x0F, 0xAC, 8), .. Ie(61, 11, 7)];
        var r = BeaconParser.Parse("aa:bb:cc:dd:ee:ff", Ssid, -60, 2462, true, ies);
        Assert.Equal(("WPA2/WPA3", 11, 40, 2452), (r.Security, r.Channel, r.WidthMhz, r.CenterMhz));
    }

    [Fact]
    public void Malformed_beacons_never_throw()
    {
        var rng = new Random(5);
        for (int i = 0; i < 50_000; i++)
        {
            var b = new byte[rng.Next(80)];
            rng.NextBytes(b);
            if (b.Length > 1 && i % 2 == 0) { b[0] = (byte)new[] { 1, 11, 48, 61, 127, 192, 221, 255 }[rng.Next(8)]; b[1] = (byte)rng.Next(b.Length); }
            BeaconParser.Parse("x", b.AsSpan(0, Math.Min(32, b.Length)), -50, new[] { 2412, 5180, 5975 }[i % 3], false, b);
        }
    }

    // ---- channels ----

    [Fact]
    public void Outdoor_never_gets_indoor_or_weather_channels()
    {
        foreach (var w in new[] { 20, 40, 80 })
            foreach (var b in Channels.Allowed(Band.GHz5, true, w))
            {
                Assert.True(b.Low >= 5490 && b.High <= 5725, b.ToString());
                Assert.False(Channels.IsWeatherRadar(b));
            }
        Assert.Equal([100, 104, 108, 112, 116, 132, 136, 140], Channels.Allowed(Band.GHz5, true, 20).Select(b => b.Primary));
        Assert.Equal([100, 108, 132], Channels.Allowed(Band.GHz5, true, 40).Select(b => b.Primary));
        Assert.Contains(Channels.Allowed(Band.GHz5, false, 20), b => b.Primary == 36);
    }

    [Fact]
    public void Overlap_is_right()
    {
        ChannelBlock C(int ch) => new(ch, 20, Channels.ToFrequency(Band.GHz2_4, ch));
        Assert.Equal(1, C(1).Overlap(C(1)));
        Assert.Equal(0, C(1).Overlap(C(6)));
        Assert.True(C(1).Overlap(C(3)) > 0);
        Assert.Equal(1, Channels.Block5(36, 80).Overlap(Channels.Block5(44, 20)));
        Assert.Equal(0, Channels.Block5(100, 40).Overlap(Channels.Block5(108, 40)));
    }

    // ---- storage ----

    [Fact]
    public void Store_survives_a_cut_off_last_line_and_deletes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "haven-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var s = SurveyStore.Create(dir, new() { Name = "t", Stations = [new() { Name = "A" }] });
            var data = new Simulator().Walk().Take(3).ToList();
            data.ForEach(s.Add);
            s.Delete(data[1].Id);
            File.AppendAllText(Path.Combine(dir, "measurements.jsonl"), "{\"m\":{\"id\":\"half");
            var again = SurveyStore.Open(dir);
            Assert.Equal(1, again.DamagedLines);
            again.Add(data[1]);
            var third = SurveyStore.Open(dir);
            Assert.Equal([data[0].Id, data[2].Id, data[1].Id], third.Measurements.Select(m => m.Id));
            Assert.Equal(data[0].Scans[0].Readings, third.Measurements[0].Scans[0].Readings);
            Assert.Equal("A", third.Info.Stations[0].Name);
            Assert.Throws<IOException>(() => SurveyStore.Create(dir, new()));
        }
        finally { Directory.Delete(dir, true); }
    }

    // ---- planning ----

    private static (SurveyInfo, List<Measurement>) Demo(bool stations = true) =>
        (new() { Name = "demo", Demo = true, Stations = stations ? new Simulator().Stations() : [] }, new Simulator().Walk());

    [Fact]
    public void Card_difference_is_found()
    {
        var map = Map();
        var m = new SignalMap(new Simulator().Walk(), map.Projection, map.SurveyArea);
        Assert.Equal(0, m.CardOffsets["Demo internal card"]);
        Assert.InRange(m.CardOffsets["Demo USB card"], 3.5, 6.5);
    }

    [Fact]
    public void Plan_reduces_disturbance_without_losing_coverage()
    {
        var (info, data) = Demo();
        var sw = Stopwatch.StartNew();
        var p = Planner.Create(info, data, Map());
        Assert.True(sw.Elapsed.TotalSeconds < 20, $"took {sw.Elapsed}");
        Assert.False(p.Preliminary, $"{p.SurveyedPercent}%");
        Assert.Equal(12, p.Radios.Count);
        foreach (var b in p.Bands)
        {
            Assert.True(b.InterferencePlanned < b.InterferenceNow * .7, b.ToString());
            Assert.True(b.CoveragePercentPlanned >= b.CoveragePercentNow - 1.1, b.ToString());
        }
        Assert.All(p.Radios.Where(r => r is { Outdoor: true, Band: Band.GHz5 }), r => Assert.True(r.Channel >= 100));
        Assert.All(p.Radios, r => Assert.InRange(r.ReducePowerDb!.Value, 0, 9));
        Assert.Contains(p.Radios, r => r.ReducePowerDb > 0);
        Assert.All(p.Gaps, g => Assert.True(g.AreaM2 <= 5000));
        Assert.Contains(p.Findings, f => f.Title.Contains("indoor-only"));
    }

    [Fact]
    public void Same_data_gives_same_plan()
    {
        var (info, data) = Demo();
        string Key() => string.Join(";", Planner.Create(info, data, Map()).Radios.Select(r => $"{r.AccessPoint}{r.Band}{r.Channel}{r.ReducePowerDb}"));
        Assert.Equal(Key(), Key());
    }

    [Fact]
    public void Unmarked_stations_are_grouped_and_located()
    {
        var (info, data) = Demo(false);
        var map = Map();
        var p = Planner.Create(info, data, map);
        var sim = new Simulator();
        Assert.Equal(6, p.Radios.Select(r => r.AccessPoint).Distinct().Count());
        foreach (var ap in sim.Own)
        {
            var (lat, lon) = sim.ToGeo(ap.Pos);
            var truth = map.Projection.ToLocal(lat, lon);
            Assert.True(p.Radios.Min(r => map.Projection.ToLocal(r.Lat, r.Lon).DistanceTo(truth)) < 25, ap.Name);
        }
    }

    [Fact]
    public void Planned_station_without_signal_still_gets_channels()
    {
        var (info, data) = Demo();
        info.Stations.Add(new() { Name = "New mast", Lat = 52.3122, Lon = 5.2475 });
        var mine = Planner.Create(info, data, Map()).Radios.Where(r => r.AccessPoint == "New mast").ToList();
        Assert.Equal(2, mine.Count);
        Assert.All(mine, r => { Assert.True(r.Predicted); Assert.Null(r.ReducePowerDb); });
    }

    [Fact]
    public void Empty_and_tiny_surveys_do_not_crash()
    {
        var empty = Planner.Create(new(), [], Map());
        Assert.True(empty.Preliminary); Assert.Empty(empty.Radios);
        var (info, data) = Demo();
        var tiny = Planner.Create(info, data[..3], Map());
        Assert.True(tiny.Preliminary);
        Assert.All(tiny.Radios, r => Assert.Null(r.ReducePowerDb));
        Exporter.Markdown(info, empty);
    }

    [Fact]
    public void Neighbour_moves_a_station_away_from_its_channel()
    {
        var sim = new Simulator
        {
            Own = [new("Solo", new(60, -150), "f4:92:bf:13:00:10", 6, 100, 20, ["JHHuizen"])],
            Others = [new("loud", new(65, -145), "a0:11:22:01:00:20", 6, 100, 20, ["x"]), new("loud2", new(55, -155), "a0:11:23:01:00:20", 11, 36, 20, ["y"])]
        };
        var p = Planner.Create(new() { TargetSsids = ["JHHuizen"], Stations = sim.Stations() }, sim.Walk(), Map());
        Assert.Equal(1, p.Radios.Single(r => r.Band == Band.GHz2_4).Channel);
        Assert.True(p.Radios.Single(r => r.Band == Band.GHz5).Channel > 104);
    }

    [Fact]
    public void Export_is_safe_to_open_in_excel()
    {
        var m = new Measurement { Scans = [new() { Adapter = "a", Readings = [new() { Bssid = "aa:bb:cc:dd:ee:ff", Ssid = "=cmd|'/c calc'!A1", FreqMhz = 2412, Channel = 1, Rssi = -50 }] }] };
        var dir = Path.Combine(Path.GetTempPath(), "haven-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Exporter.Write(dir, new(), [m], Planner.Create(new(), [m], Map()));
            Assert.DoesNotContain(",=cmd", File.ReadAllText(Path.Combine(dir, "networks.csv")));
            Assert.True(File.Exists(Path.Combine(dir, "report.md")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
