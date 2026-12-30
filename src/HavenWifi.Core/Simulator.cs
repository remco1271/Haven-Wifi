namespace HavenWifi.Core;

/// <summary>A made-up harbour network for trying the program and for tests. Never mixed with real surveys.</summary>
public sealed class Simulator
{
    public sealed record Ap(string Name, Pt Pos, string Mac, int Ch24, int Ch5, int Width5, string[] Ssids, double Power = 28);

    /// <summary>Own stations, set up badly on purpose: 2.4 GHz on two channels, 5 GHz all on 36 at 80 MHz.</summary>
    public List<Ap> Own { get; init; } =
    [
        new("Office", L(-20, -178), "f4:92:bf:10:00:10", 1, 36, 80, ["JHmedewerker", "JHHuizen"]),
        new("Jetty A", L(-102, -128), "f4:92:bf:11:00:10", 1, 36, 80, ["JHmedewerker", "JHHuizen"]),
        new("Jetty C", L(-25, -130), "f4:92:bf:12:00:10", 1, 36, 80, ["JHmedewerker", "JHHuizen"]),
        new("Jetty E", L(62, -160), "f4:92:bf:13:00:10", 6, 36, 80, ["JHmedewerker", "JHHuizen"]),
        new("Jetty G", L(126, -170), "f4:92:bf:14:00:10", 6, 36, 80, ["JHmedewerker", "JHHuizen"]),
        new("Jetty J", L(205, -232), "f4:92:bf:15:00:10", 1, 36, 80, ["JHmedewerker", "JHHuizen"]),
    ];
    public List<Ap> Others { get; init; } =
    [
        new("n1", L(20, -265), "a0:11:22:01:00:20", 1, 44, 80, ["Golfstroom 12"]), new("n2", L(90, -275), "a0:11:22:02:00:20", 6, 100, 80, ["Ziggo1234567"]),
        new("n3", L(150, -280), "a0:11:22:03:00:20", 11, 52, 80, ["KPN-DEMO"]), new("n4", L(-210, -100), "a0:11:22:04:00:20", 11, 36, 80, ["Houseboat"]),
    ];

    // Listed in metres around 52.3114, 5.2481, the middle of the harbour.
    private static Pt L(double x, double y) => new(x, y);
    private static readonly LocalProjection Home = new(52.3114, 5.2481);
    private static readonly Pt[] Route =
    [
        L(-20,-178), L(-60,-150), L(-102,-130), L(-25,55), L(-102,-130), L(-126,-121), L(-52,82), L(-59,170), L(-110,60), L(-169,22), L(-140,-60),
        L(-126,-121), L(-72,-142), L(-8,17), L(-72,-142), L(-35,-156), L(14,-33), L(-35,-156), L(13,-175), L(40,-60), L(13,-175), L(54,-214),
        L(75,-64), L(54,-214), L(87,-219), L(106,-79), L(87,-219), L(119,-223), L(137,-88), L(119,-223), L(149,-228), L(165,-106), L(149,-228),
        L(176,-235), L(182,-124), L(176,-235), L(206,-234), L(208,-161), L(206,-234), L(20,-205), L(-20,-178), L(-60,-215), L(-90,-290), L(-140,-250), L(-190,-210), L(-130,-170), L(-20,-178)
    ];

    public Pt RouteAt(double metres)
    {
        while (true)
            for (int i = 1; i < Route.Length; i++)
            {
                var d = Route[i - 1].DistanceTo(Route[i]);
                if (metres <= d) { var t = metres / d; return new(Route[i - 1].X + t * (Route[i].X - Route[i - 1].X), Route[i - 1].Y + t * (Route[i].Y - Route[i - 1].Y)); }
                metres -= d;
            }
    }

    public static double RouteLength => Route.Zip(Route.Skip(1), (a, b) => a.DistanceTo(b)).Sum();
    public (double Lat, double Lon) ToGeo(Pt home) => Home.ToGeo(home);

    public List<BssReading> Scan(double lat, double lon, Random rng, double cardOffset = 0)
    {
        var here = Home.ToLocal(lat, lon);
        var list = new List<BssReading>();
        foreach (var ap in Own.Concat(Others))
        {
            var ours = Own.Contains(ap);
            for (int band = 0; band < 2; band++)
            {
                var freq = band == 0 ? Channels.ToFrequency(Band.GHz2_4, ap.Ch24) : Channels.ToFrequency(Band.GHz5, ap.Ch5);
                // Slow variation over the map stands in for masts and hulls in the way.
                var shadow = 4 * Math.Sin(here.X / 23 + ap.Pos.X) * Math.Cos(here.Y / 19 + ap.Pos.Y);
                var rssi = ap.Power + (band == 0 ? -42 : -48) - 27 * Math.Log10(Math.Max(1, here.DistanceTo(ap.Pos))) + shadow + rng.NextDouble() * 4 - 2 + cardOffset;
                if (rssi < -91 || rng.NextDouble() < .05) continue;
                for (int s = 0; s < ap.Ssids.Length; s++)
                {
                    var last = Convert.ToInt32(ap.Mac[^2..], 16) + band * 4 + s;
                    list.Add(new()
                    {
                        Bssid = $"{ap.Mac[..^2]}{last:x2}", Ssid = ap.Ssids[s], Rssi = (int)Math.Round(rssi), FreqMhz = freq,
                        Channel = band == 0 ? ap.Ch24 : ap.Ch5, WidthMhz = band == 0 ? 20 : ap.Width5,
                        CenterMhz = band == 0 ? freq : Channels.Block5(ap.Ch5, ap.Width5).CenterMhz,
                        Standard = ours ? "Wi-Fi 6" : "Wi-Fi 5", Security = ours ? "WPA3" : "WPA2",
                        Utilization = ours ? 35 + 10 * (1 - band) : null, Clients = ours ? 8 : null, MinBasicRate = band == 0 ? 1 : 6
                    });
                }
            }
        }
        return list;
    }

    /// <summary>A complete walk through the harbour, scanned with two cards.</summary>
    public List<Measurement> Walk(int seed = 1, double step = 5)
    {
        var rng = new Random(seed);
        var t = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
        var list = new List<Measurement>();
        for (double d = 0; d < RouteLength; d += step, t += TimeSpan.FromSeconds(step / 1.2))
        {
            var (lat, lon) = ToGeo(RouteAt(d));
            var usb = list.Count % 2 == 1;
            list.Add(new()
            {
                Id = $"m{list.Count}", Time = t, Lat = lat, Lon = lon, Hdop = 1,
                Scans = [new() { Adapter = usb ? "Demo USB card" : "Demo internal card", Time = t, Readings = Scan(lat, lon, rng, usb ? -5 : 0) }]
            });
        }
        return list;
    }

    public List<Station> Stations() => [.. Own.Select(a =>
    {
        var (lat, lon) = ToGeo(a.Pos);
        return new Station { Id = a.Name, Name = a.Name, Lat = lat, Lon = lon, Outdoor = a.Name != "Office", Bssids = [$"{a.Mac[..^2]}10", $"{a.Mac[..^2]}11", $"{a.Mac[..^2]}14", $"{a.Mac[..^2]}15"] };
    })];
}
