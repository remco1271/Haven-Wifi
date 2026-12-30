namespace HavenWifi.Core;

/// <summary>Combines all measurements into small spots and interpolates between them.</summary>
public sealed class SignalMap
{
    /// <summary>Value used where a network was not heard: just under what the cards can receive.</summary>
    public const double Floor = -95;
    private const double BinSize = 4, SearchRadius = 25, MaxGap = 20;

    public sealed class Bin
    {
        public Pt Pos { get; internal set; }
        public int Scans { get; internal set; }
        public Dictionary<string, double> Rssi { get; } = [];
    }

    public sealed record Cell(Pt Pos, int Col, int Row, (int Bin, double Weight)[] Near);

    public IReadOnlyList<Bin> Bins { get; }
    /// <summary>Grid cells close enough to a measurement to say something about.</summary>
    public IReadOnlyList<Cell> Cells { get; }
    /// <summary>Number of cells inside the survey area, measured or not.</summary>
    public int AreaCells { get; }
    public int SurveyedAreaCells { get; }
    public double CellSize { get; }
    public Pt Origin { get; }
    public int Cols { get; }
    public int Rows { get; }
    /// <summary>dB added to each card's readings so that both cards agree.</summary>
    public IReadOnlyDictionary<string, double> CardOffsets { get; }

    public SignalMap(IReadOnlyList<Measurement> data, LocalProjection proj, IReadOnlyList<Pt> area, double cellSize = 5, string? onlyAdapter = null)
    {
        CellSize = cellSize;
        CardOffsets = Calibrate(data, proj);
        Bins = MakeBins(data, proj, onlyAdapter);

        Origin = new(area.Min(p => p.X), area.Min(p => p.Y));
        Cols = (int)Math.Ceiling((area.Max(p => p.X) - Origin.X) / cellSize);
        Rows = (int)Math.Ceiling((area.Max(p => p.Y) - Origin.Y) / cellSize);
        var cells = new List<Cell>();
        for (int row = 0; row < Rows; row++)
            for (int col = 0; col < Cols; col++)
            {
                var p = new Pt(Origin.X + (col + .5) * cellSize, Origin.Y + (row + .5) * cellSize);
                if (!Polygon.Contains(area, p)) continue;
                AreaCells++;
                var near = new List<(int, double)>();
                var closest = double.MaxValue;
                for (int b = 0; b < Bins.Count; b++)
                {
                    var d = p.DistanceTo(Bins[b].Pos);
                    if (d > SearchRadius) continue;
                    closest = Math.Min(closest, d);
                    near.Add((b, 1 / (d * d + 9)));
                }
                if (closest <= MaxGap) cells.Add(new(p, col, row, [.. near]));
            }
        Cells = cells;
        SurveyedAreaCells = cells.Count;
    }

    private static (int, int) BinKey(Pt p) => ((int)Math.Floor(p.X / BinSize), (int)Math.Floor(p.Y / BinSize));

    private List<Bin> MakeBins(IReadOnlyList<Measurement> data, LocalProjection proj, string? onlyAdapter)
    {
        var acc = new Dictionary<(int, int), (Bin Bin, double X, double Y, int N, Dictionary<string, (double Sum, int N)> R)>();
        foreach (var m in data)
        {
            var p = proj.ToLocal(m.Lat, m.Lon);
            foreach (var scan in m.Scans)
            {
                if (onlyAdapter is not null && scan.Adapter != onlyAdapter) continue;
                var key = BinKey(p);
                if (!acc.TryGetValue(key, out var a)) a = (new Bin(), 0, 0, 0, []);
                a.X += p.X; a.Y += p.Y; a.N++;
                var offset = onlyAdapter is null ? CardOffsets.GetValueOrDefault(scan.Adapter) : 0;
                foreach (var r in scan.Readings)
                {
                    var old = a.R.GetValueOrDefault(r.Bssid);
                    a.R[r.Bssid] = (old.Sum + r.Rssi + offset, old.N + 1);
                }
                acc[key] = a;
            }
        }
        var bins = new List<Bin>();
        foreach (var a in acc.Values)
        {
            a.Bin.Pos = new(a.X / a.N, a.Y / a.N);
            a.Bin.Scans = a.N;
            foreach (var (k, v) in a.R) a.Bin.Rssi[k] = v.Sum / v.N;
            bins.Add(a.Bin);
        }
        return bins;
    }

    private static bool IsUsbCard(string name) =>
        System.Text.RegularExpressions.Regex.IsMatch(name, @"USB|Alfa|88(11|12|14|21)[A-Z]*U", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The two cards have different antennas. Where both heard the same BSSID at the same spot,
    /// the median difference tells how much to shift the second card.</summary>
    private static Dictionary<string, double> Calibrate(IReadOnlyList<Measurement> data, LocalProjection proj)
    {
        var sums = new Dictionary<string, Dictionary<((int, int), string), (double Sum, int N)>>();
        var scanCount = new Dictionary<string, int>();
        foreach (var m in data)
        {
            var key = BinKey(proj.ToLocal(m.Lat, m.Lon));
            foreach (var s in m.Scans)
            {
                scanCount[s.Adapter] = scanCount.GetValueOrDefault(s.Adapter) + 1;
                if (!sums.TryGetValue(s.Adapter, out var d)) sums[s.Adapter] = d = [];
                foreach (var r in s.Readings)
                {
                    // Close to the noise floor only lucky strong beacons get through, which skews the difference.
                    if (r.Rssi < -82) continue;
                    var o = d.GetValueOrDefault((key, r.Bssid));
                    d[(key, r.Bssid)] = (o.Sum + r.Rssi, o.N + 1);
                }
            }
        }
        var offsets = new Dictionary<string, double>();
        if (scanCount.Count == 0) return offsets;
        // The built-in card is closest to what phones and laptops on board receive, so it sets the level.
        var reference = scanCount.OrderBy(x => IsUsbCard(x.Key)).ThenByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).First().Key;
        foreach (var (name, d) in sums)
        {
            offsets[name] = 0;
            if (name == reference) continue;
            var diffs = d.Where(x => sums[reference].ContainsKey(x.Key))
                .Select(x => { var o = sums[reference][x.Key]; return o.Sum / o.N - x.Value.Sum / x.Value.N; }).Order().ToList();
            if (diffs.Count >= 10) offsets[name] = Math.Round(diffs[diffs.Count / 2], 1);
        }
        return offsets;
    }

    /// <summary>Strongest of the given BSSIDs, estimated for every cell.</summary>
    public double[] Field(IReadOnlyCollection<string> bssids)
    {
        var value = new double[Bins.Count];
        var weight = new double[Bins.Count];
        for (int b = 0; b < Bins.Count; b++)
        {
            var best = double.MinValue;
            foreach (var id in bssids)
                if (Bins[b].Rssi.TryGetValue(id, out var v) && v > best) best = v;
            var heard = best > double.MinValue;
            value[b] = heard ? best : Floor;
            // One scan can miss a beacon by chance, so a single "not heard" counts less.
            weight[b] = heard || Bins[b].Scans > 1 ? 1 : .3;
        }
        var result = new double[Cells.Count];
        for (int c = 0; c < result.Length; c++)
        {
            double sum = 0, total = 0;
            foreach (var (b, w) in Cells[c].Near) { sum += value[b] * w * weight[b]; total += w * weight[b]; }
            result[c] = sum / total;
        }
        return result;
    }
}
