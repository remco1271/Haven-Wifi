namespace HavenWifi.Core;

public sealed record Fact(string Label, string Value);
/// <summary>What one radio of a station does now, and what the plan suggests.</summary>
public sealed record ChannelFact(string Band, string Now, string Suggested, string Load);
public sealed record HeardNetwork(bool Own, string Name, string Signal, string Radio, string More);

/// <summary>Everything to show about one station or measurement.</summary>
public sealed record Details(string Title, string Subtitle, IReadOnlyList<ChannelFact> Channels, IReadOnlyList<Fact> Facts,
    string NetworksTitle, IReadOnlyList<HeardNetwork> Networks);

public static class DetailBuilder
{
    private static string Join(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrEmpty(p)));
    private static string Name(BssReading r) => r.Ssid == "" ? "(hidden)" : r.Ssid;
    private static string Block(BssReading r) => $"{r.Channel} ({r.WidthMhz} MHz)";
    private static string Position(double lat, double lon) => FormattableString.Invariant($"{lat:0.000000}, {lon:0.000000}");
    private static string Time(DateTimeOffset t) => t.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
    private static string Roaming(string s) => s == "" ? "" : "roaming help " + string.Join("/", s.Select(c => "802.11" + c));

    /// <param name="station">Null for an access point that was heard but not marked.</param>
    /// <param name="live">What the cards hear at this moment; newer than the survey.</param>
    public static Details Station(string name, Station? station, IReadOnlyCollection<string> bssids, SurveyInfo info,
        IReadOnlyList<Measurement> data, PlanResult? plan, IReadOnlyDictionary<string, BssReading> live)
    {
        var latest = Planner.Latest(data);
        foreach (var b in bssids) if (live.TryGetValue(b, out var r)) latest[b] = r.Ssid == "" && latest.TryGetValue(b, out var o) ? r with { Ssid = o.Ssid } : r;
        var known = bssids.Where(latest.ContainsKey).Select(b => latest[b]).OrderBy(r => r.Band).ThenBy(r => r.Ssid, StringComparer.Ordinal).ThenBy(r => r.Bssid, StringComparer.Ordinal).ToList();
        var planned = (plan?.Radios ?? []).Where(r => station is not null && r.StationId == station.Id || r.Bssids.Any(bssids.Contains)).ToList();

        var channels = new List<ChannelFact>();
        foreach (var band in known.Select(r => r.Band).Union(planned.Select(r => r.Band)).Order())
        {
            var mine = known.Where(r => r.Band == band).ToList();
            var power = mine.Max(r => r.TxPowerDbm);
            var busy = mine.Max(r => r.Utilization);
            int? clients = mine.Any(r => r.Clients is not null) ? mine.Sum(r => r.Clients ?? 0) : null;
            channels.Add(new(Planner.BandName(band),
                mine.Count == 0 ? "Not heard" : "Channel " + string.Join(" and ", mine.Select(Block).Distinct()),
                planned.FirstOrDefault(r => r.Band == band) is { } p
                    ? $"Suggested: channel {p.Channel} ({p.WidthMhz} MHz), power: {Exporter.Power(p)}{(p.Reason == "" ? "" : "\n" + p.Reason)}" : "",
                Join(busy is null ? null : $"channel {busy}% busy", clients is null ? null : $"{clients} connected device{(clients == 1 ? "" : "s")}", power is null ? null : $"reports {power} dBm power")));
        }

        var ids = bssids.ToHashSet();
        var best = new Dictionary<string, int>();
        int heardIn = 0;
        DateTimeOffset? last = null;
        foreach (var m in data)
        {
            var heard = false;
            foreach (var s in m.Scans)
                foreach (var r in s.Readings)
                {
                    if (!ids.Contains(r.Bssid)) continue;
                    heard = true;
                    if (!best.TryGetValue(r.Bssid, out var v) || r.Rssi > v) best[r.Bssid] = r.Rssi;
                    if (last is null || s.Time > last) last = s.Time;
                }
            if (heard) heardIn++;
        }

        var facts = new List<Fact>();
        if (station is null) facts.Add(new("Position", "Estimated from the signal"));
        else
        {
            facts.Add(new("Placed", station.Outdoor ? "Outdoors" : "Indoors"));
            facts.Add(new("Position", Position(station.Lat, station.Lon)));
        }
        var now = bssids.Where(live.ContainsKey).Select(b => live[b].Rssi).ToList();
        if (now.Count > 0) facts.Add(new("Signal now", $"{now.Max()} dBm at the laptop"));
        if (best.Count > 0) facts.Add(new("Best measured", $"{best.Values.Max()} dBm"));
        facts.Add(new("Heard in", $"{heardIn} of {data.Count} measurements"));
        if (last is { } l) facts.Add(new("Last recorded", Time(l)));
        if (known.Select(r => r.Standard).Where(s => s != "").Distinct().ToList() is { Count: > 0 } std) facts.Add(new("Wi-Fi type", string.Join(", ", std)));
        if (!string.IsNullOrWhiteSpace(station?.Notes)) facts.Add(new("Notes", station.Notes));

        var networks = known.Select(r => new HeardNetwork(info.TargetSsids.Contains(r.Ssid), Name(r), best.TryGetValue(r.Bssid, out var v) ? $"best {v} dBm" : "",
                $"{Planner.BandName(r.Band)}, channel {Block(r)}", Join(r.Bssid, r.Security, Roaming(r.Roaming))))
            .Concat(bssids.Where(b => !latest.ContainsKey(b)).Select(b => new HeardNetwork(false, b, "", "Not heard yet", ""))).ToList();
        return new(name, station is null ? "Station that is not marked yet" : "Wi-Fi station", channels, facts,
            networks.Count == 0 ? "No BSSID is linked. Right-click the station and choose Edit." : "Networks of this station", networks);
    }

    public static Details Measurement(Measurement m, SurveyInfo info)
    {
        var station = new Dictionary<string, string>();
        foreach (var s in info.Stations) foreach (var b in s.Bssids) station[b] = s.Name;
        var heard = m.Scans.SelectMany(s => s.Readings.Select(r => (s.Adapter, R: r))).GroupBy(x => x.R.Bssid).Select(g =>
        {
            var cards = g.GroupBy(x => x.Adapter).Select(c => (Card: c.Key, Rssi: c.Average(x => x.R.Rssi))).OrderByDescending(c => c.Rssi).ToList();
            var r = (g.FirstOrDefault(x => x.R.Ssid != "") is { R: not null } named ? named : g.First()).R;
            return (R: r, Cards: cards, Own: info.TargetSsids.Contains(r.Ssid) || station.ContainsKey(r.Bssid));
        }).OrderByDescending(x => x.Own).ThenByDescending(x => x.Cards[0].Rssi).ToList();

        var facts = new List<Fact> { new("Time", Time(m.Time)), new("Position", Position(m.Lat, m.Lon)) };
        facts.Add(new("Position from", m.PositionSource == "manual" ? "Picked on the map" : m.Hdop is { } h ? $"GPS, about {Math.Max(2, 2.5 * h):0} m accurate" : "GPS"));
        foreach (var c in m.Scans.GroupBy(s => s.Adapter))
            facts.Add(new(c.Key, $"{c.Count()} scan{(c.Count() == 1 ? "" : "s")}, {c.SelectMany(s => s.Readings).Select(r => r.Bssid).Distinct().Count()} networks"));
        foreach (var ssid in info.TargetSsids)
        {
            var top = heard.Where(x => x.R.Ssid == ssid).Select(x => ((BssReading R, List<(string Card, double Rssi)> Cards, bool Own)?)x).FirstOrDefault();
            facts.Add(new(ssid, top is { } t ? $"{t.Cards[0].Rssi:0} dBm, {Planner.BandName(t.R.Band)} channel {t.R.Channel}{(station.TryGetValue(t.R.Bssid, out var n) ? ", " + n : "")}" : "Not heard here"));
        }
        if (!string.IsNullOrWhiteSpace(m.Note)) facts.Add(new("Note", m.Note));

        var several = m.Scans.Select(s => s.Adapter).Distinct().Count() > 1;
        return new(MeasurementTitle(m), m.Kind == "point" ? "Made with Measure here" : "Recorded while walking", [], facts,
            heard.Count == 0 ? "No networks heard" : $"{heard.Count} networks heard, own networks first",
            [.. heard.Select(x => new HeardNetwork(x.Own, Name(x.R), $"{x.Cards[0].Rssi:0} dBm",
                Join($"{Planner.BandName(x.R.Band)}, channel {Block(x.R)}", station.GetValueOrDefault(x.R.Bssid)),
                Join(x.R.Bssid, x.R.Security, x.R.Utilization is { } u ? $"channel {u}% busy" : null)
                    + (several ? "\n" + string.Join(", ", x.Cards.Select(c => $"{c.Card}: {c.Rssi:0} dBm")) : "")))]);
    }

    public static string MeasurementTitle(Measurement m) => $"Measurement {m.Time.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)}";
}
