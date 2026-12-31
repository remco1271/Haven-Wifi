using System.Windows.Media;
using HavenWifi.Core;

namespace HavenWifi.App;

public enum MapMode { Signal, ChannelsNow, Plan, MapOnly }
public sealed record LegendItem(Brush Brush, Color Color, string Text);

/// <summary>What the map should show. Bssids set means one single transmitter.</summary>
public sealed record MapQuery(MapMode Mode, Band Band, string? Ssid, string? Bssid, string? Adapter);

/// <summary>Turns survey data into coloured map layers. Runs on a background thread.</summary>
public static class OverlayBuilder
{
    // Blue to red stays readable for colour-blind people, unlike green to red.
    private static readonly (double From, Color Color, string Text)[] Levels =
    [
        (-55, C("#2166AC"), "-55 or better: excellent"), (-67, C("#67A9CF"), "-55 to -67: good"),
        (-72, C("#FEE08B"), "-67 to -72: fair"), (-80, C("#F1863B"), "-72 to -80: weak"), (-999, C("#B2182B"), "below -80: unusable")
    ];
    private static readonly Color[] Palette =
        [C("#0072B2"), C("#E69F00"), C("#009E73"), C("#CC79A7"), C("#D55E00"), C("#56B4E9"), C("#F0E442"), C("#7A5195"), C("#8C564B"), C("#7F7F7F"), C("#17BECF"), C("#BCBD22")];
    private static readonly Color StationColor = C("#1F2A33"), EstimatedColor = C("#FFFFFF");

    private static Color C(string s) => (Color)ColorConverter.ConvertFromString(s);
    private static LegendItem Item(Color c, string t) { var b = new SolidColorBrush(c); b.Freeze(); return new(b, c, t); }

    public static (MapOverlay Overlay, List<LegendItem> Legend) Build(MapQuery q, SurveyInfo info, IReadOnlyList<Measurement> data, PlanResult? plan, HarbourMap map)
    {
        var dots = data.Select(m => new MapDot(map.Projection.ToLocal(m.Lat, m.Lon), m.Kind == "point", m.Id)).ToList();
        var signals = new SignalMap(data, map.Projection, map.SurveyArea, 3, q.Adapter);
        var latest = Planner.Latest(data);
        var aps = RadioGrouping.Build(info, latest, signals, map.Projection);
        var legend = new List<LegendItem>();
        var pixels = new uint[signals.Cols * signals.Rows];
        void Paint(int cell, Color c)
        {
            var k = signals.Cells[cell];
            pixels[(signals.Rows - 1 - k.Row) * signals.Cols + k.Col] = 0xFF000000u | (uint)(c.R << 16 | c.G << 8 | c.B);
        }

        if (q.Mode == MapMode.Signal)
        {
            var ids = q.Bssid is not null ? [q.Bssid]
                : aps.SelectMany(a => a.Bssids).Where(b => latest.TryGetValue(b, out var r) && r.Band == q.Band && (q.Ssid is null || r.Ssid == q.Ssid)).ToList();
            if (ids.Count > 0)
            {
                var field = signals.Field(ids);
                for (int i = 0; i < field.Length; i++) Paint(i, Levels.First(l => field[i] >= l.From).Color);
            }
            legend.AddRange(Levels.Select(l => Item(l.Color, l.Text)));
        }
        else if (q.Mode is MapMode.ChannelsNow or MapMode.Plan)
        {
            List<(int Channel, double[] Field)> radios = q.Mode == MapMode.Plan
                ? [.. (plan?.Radios ?? []).Where(r => r.Band == q.Band && r.Bssids.Count > 0).Select(r => (r.Channel, signals.Field(r.Bssids).Select(v => v - (r.ReducePowerDb ?? 0)).ToArray()))]
                : [.. aps.Select(a => a.Bssids.Where(b => latest.TryGetValue(b, out var r) && r.Band == q.Band).ToList()).Where(b => b.Count > 0).Select(b => (latest[b[0]].Channel, signals.Field(b)))];
            var channels = radios.Select(r => r.Channel).Distinct().Order().ToList();
            if (radios.Count > 0)
                for (int i = 0; i < signals.Cells.Count; i++)
                {
                    var best = radios.MaxBy(r => r.Field[i]);
                    if (best.Field[i] >= -80) Paint(i, Palette[channels.IndexOf(best.Channel) % Palette.Length]);
                }
            legend.AddRange(channels.Select((ch, i) => Item(Palette[i % Palette.Length], $"Channel {ch}")));
        }

        string? Detail(AccessPoint a)
        {
            if (q.Mode == MapMode.ChannelsNow)
            {
                var parts = a.Bssids.Where(latest.ContainsKey).Select(b => latest[b]).GroupBy(r => r.Band).OrderBy(g => g.Key)
                    .Select(g => $"{(g.Key == Band.GHz2_4 ? "2.4" : g.Key == Band.GHz5 ? "5" : "6")}: ch {g.First().Channel}");
                return string.Join("   ", parts) is { Length: > 0 } s ? s : "not heard";
            }
            if (q.Mode != MapMode.Plan || plan is null) return null;
            var mine = plan.Radios.Where(r => a.Station is not null ? r.StationId == a.Station.Id : r.AccessPoint == a.Name);
            return string.Join("   ", mine.Select(r => $"{(r.Band == Band.GHz2_4 ? "2.4" : "5")}: ch {r.Channel}{(r.ReducePowerDb > 0 ? $" (-{r.ReducePowerDb} dB)" : "")}"));
        }

        // An unmarked station heard only from far away could be anywhere, so leave it off the map.
        bool Located(AccessPoint a) => !a.PositionEstimated || signals.Bins.Any(b => a.Bssids.Any(id => b.Rssi.TryGetValue(id, out var v) && v >= -65));
        var markers = aps.Where(Located).Select(a => new MapMarker(a.Pos, a.Name, Detail(a), a.Station?.Id, a.Bssids, a.PositionEstimated, a.PositionEstimated ? EstimatedColor : StationColor)).ToList();
        var gaps = q.Mode == MapMode.Plan && plan is not null
            ? plan.Gaps.Select(g => new MapGap(map.Projection.ToLocal(g.Lat, g.Lon), $"Weak: {g.AverageRssi:0} dBm")).ToList() : [];
        var heat = q.Mode == MapMode.MapOnly ? null : new MapHeat(signals.Origin, signals.CellSize, signals.Cols, signals.Rows, pixels);
        return (new(heat, dots, markers, gaps), legend);
    }
}
