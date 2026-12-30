using System.Globalization;

namespace HavenWifi.Core;

/// <summary>Turns NMEA text from the u-blox M8030 into position fixes. One fix per GGA sentence.</summary>
public sealed class NmeaParser
{
    private double _speed;
    private double? _course;

    /// <summary>True when the text is a complete NMEA sentence with a correct checksum.</summary>
    public static bool IsValidSentence(string line)
    {
        line = line.Trim();
        int star = line.LastIndexOf('*');
        if (line.Length < 9 || line[0] != '$' || star != line.Length - 3) return false;
        int sum = 0;
        for (int i = 1; i < star; i++) sum ^= line[i];
        return int.TryParse(line.AsSpan(star + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var given) && given == sum;
    }

    /// <param name="time">Arrival time by the computer's clock, the same clock the Wi-Fi scans use.</param>
    public GpsFix? Feed(string line, DateTimeOffset time)
    {
        if (!IsValidSentence(line)) return null;
        line = line.Trim();
        var f = line[1..^3].Split(',');
        if (f[0].Length != 5) return null;
        switch (f[0][2..])
        {
            case "RMC" when f.Length >= 9:
                _speed = Num(f[7]) is { } kn ? kn * 0.514444 : 0;
                _course = Num(f[8]);
                return null;
            case "GGA" when f.Length >= 9:
                int quality = int.TryParse(f[6], out var q) ? q : 0;
                int sats = int.TryParse(f[7], out var s) ? s : 0;
                double hdop = Num(f[8]) ?? 99;
                if (quality == 0 || Coord(f[2], f[3], 2) is not { } lat || Coord(f[4], f[5], 3) is not { } lon)
                    return new GpsFix(time, 0, 0, 0, sats, hdop, 0, null);
                return new GpsFix(time, lat, lon, quality, sats, hdop, _speed, _course);
        }
        return null;
    }

    private static double? Num(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static double? Coord(string s, string hemi, int degDigits)
    {
        if (s.Length < degDigits + 2 || Num(s[..degDigits]) is not { } deg || Num(s[degDigits..]) is not { } min) return null;
        var v = deg + min / 60;
        return hemi is "S" or "W" ? -v : v;
    }
}

/// <summary>Remembers recent fixes so a scan can be placed where it happened, and a station averaged over time.</summary>
public sealed class PositionTracker
{
    private readonly List<GpsFix> _fixes = [];
    private readonly object _lock = new();

    public GpsFix? Latest { get { lock (_lock) return _fixes.Count > 0 ? _fixes[^1] : null; } }

    public void Add(GpsFix fix)
    {
        lock (_lock)
        {
            // No fix means the position is unknown, so old positions must not be reused.
            if (!fix.IsValid) { _fixes.Clear(); return; }
            _fixes.Add(fix);
            _fixes.RemoveAll(f => fix.Time - f.Time > TimeSpan.FromSeconds(120));
        }
    }

    public void Clear() { lock (_lock) _fixes.Clear(); }

    /// <summary>Position at a moment, interpolated between fixes; null if no fix lies within 3 seconds.</summary>
    public GpsFix? At(DateTimeOffset time)
    {
        lock (_lock)
        {
            var before = _fixes.LastOrDefault(f => f.Time <= time);
            var after = _fixes.FirstOrDefault(f => f.Time > time);
            var max = TimeSpan.FromSeconds(3);
            if (before is not null && time - before.Time > max) before = null;
            if (after is not null && after.Time - time > max) after = null;
            if (before is null || after is null) return before ?? after;
            var t = (time - before.Time) / (after.Time - before.Time);
            return before with
            {
                Time = time, Lat = before.Lat + t * (after.Lat - before.Lat), Lon = before.Lon + t * (after.Lon - before.Lon),
                Hdop = Math.Max(before.Hdop, after.Hdop)
            };
        }
    }

    /// <summary>Average since a moment, weighted by precision, plus how far the fixes wandered (metres).</summary>
    public (double Lat, double Lon, double SpreadM, double Hdop, int Count)? Average(DateTimeOffset since)
    {
        lock (_lock)
        {
            var use = _fixes.Where(f => f.Time >= since).ToList();
            if (use.Count == 0) return null;
            double W(GpsFix f) => 1 / Math.Max(0.5, f.Hdop * f.Hdop);
            var total = use.Sum(W);
            double lat = use.Sum(f => f.Lat * W(f)) / total, lon = use.Sum(f => f.Lon * W(f)) / total;
            var proj = new LocalProjection(lat, lon);
            return (lat, lon, use.Max(f => proj.ToLocal(f.Lat, f.Lon).DistanceTo(default)), use.Average(f => f.Hdop), use.Count);
        }
    }
}
