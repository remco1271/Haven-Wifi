namespace HavenWifi.Core;

/// <summary>One physical access point, with all BSSIDs it transmits.</summary>
public sealed class AccessPoint
{
    public required string Name { get; init; }
    public Station? Station { get; init; }
    public Pt Pos { get; set; }
    public bool PositionEstimated { get; init; }
    public bool Outdoor => Station?.Outdoor ?? true;
    public List<string> Bssids { get; init; } = [];
}

public static class RadioGrouping
{
    /// <summary>Access points number their networks closely together: the middle of the address is the same
    /// and only the first byte or the last few steps differ.</summary>
    public static bool LooksRelated(string a, string b)
    {
        if (!TryMac(a, out var x) || !TryMac(b, out var y)) return false;
        for (int i = 1; i < 5; i++) if (x[i] != y[i]) return false;
        return Math.Abs(x[5] - y[5]) <= 15;
    }

    private static bool TryMac(string s, out byte[] mac)
    {
        mac = new byte[6];
        var parts = s.Split(':');
        if (parts.Length != 6) return false;
        for (int i = 0; i < 6; i++)
            if (!byte.TryParse(parts[i], System.Globalization.NumberStyles.HexNumber, null, out mac[i])) return false;
        return true;
    }

    /// <summary>One access point never sends the same name twice in a band, nor uses two channels in one band.</summary>
    private static bool Conflicts(BssReading a, BssReading b) =>
        a.Bssid != b.Bssid && a.Band == b.Band && (a.Ssid == b.Ssid && a.Ssid != "" || a.Channel != b.Channel);

    public static bool CanJoin(IEnumerable<string> group, BssReading r, IReadOnlyDictionary<string, BssReading> latest)
    {
        var related = false;
        foreach (var id in group)
        {
            related |= LooksRelated(id, r.Bssid);
            if (latest.TryGetValue(id, out var other) && Conflicts(other, r)) return false;
        }
        return related;
    }

    public static List<AccessPoint> Build(SurveyInfo info, IReadOnlyDictionary<string, BssReading> latest, SignalMap map, LocalProjection proj)
    {
        var result = info.Stations.Select(s => new AccessPoint
        {
            Name = s.Name, Station = s, Pos = proj.ToLocal(s.Lat, s.Lon), Bssids = [.. s.Bssids]
        }).ToList();
        var taken = info.Stations.SelectMany(s => s.Bssids).ToHashSet();
        var loose = latest.Values.Where(r => info.TargetSsids.Contains(r.Ssid) && !taken.Contains(r.Bssid))
            .OrderBy(r => r.Bssid, StringComparer.Ordinal).ToList();

        var unmarked = new List<List<string>>();
        foreach (var r in loose)
        {
            var home = result.Select(a => a.Bssids).Concat(unmarked).FirstOrDefault(g => CanJoin(g, r, latest));
            if (home is not null) home.Add(r.Bssid);
            else unmarked.Add([r.Bssid]);
        }
        var n = 0;
        foreach (var g in unmarked)
            if (EstimatePosition(g, map) is { } pos)
                result.Add(new() { Name = $"Unmarked {++n}", Pos = pos, PositionEstimated = true, Bssids = g });
        return result;
    }

    /// <summary>Rough location: centre of the spots where the signal is within 6 dB of its best.</summary>
    public static Pt? EstimatePosition(IReadOnlyCollection<string> bssids, SignalMap map)
    {
        var heard = map.Bins.Select(b => (b.Pos, R: bssids.Max(id => b.Rssi.TryGetValue(id, out var v) ? v : -999))).Where(x => x.R > -999).ToList();
        if (heard.Count == 0) return null;
        var top = heard.Max(x => x.R);
        double sx = 0, sy = 0, sw = 0;
        foreach (var (p, r) in heard.Where(x => x.R >= top - 6))
        {
            var w = Math.Pow(10, (r - top) / 10);
            sx += p.X * w; sy += p.Y * w; sw += w;
        }
        return new(sx / sw, sy / sw);
    }
}
