namespace HavenWifi.Core;

public sealed record PlanOptions
{
    /// <summary>Signal wanted everywhere, in dBm. -67 is the usual design value for reliable use.</summary>
    public double TargetRssi { get; init; } = -67;
    public int MaxReductionDb { get; init; } = 9;
    /// <summary>5 GHz channel width: 20, 40 or 0 to let the planner choose.</summary>
    public int Width5 { get; init; }
    public bool AvoidWeatherRadar { get; init; } = true;
}

public sealed record RadioPlan
{
    public required string AccessPoint { get; init; }
    public required string? StationId { get; init; }
    public required Band Band { get; init; }
    public double Lat { get; init; }
    public double Lon { get; init; }
    public bool PositionEstimated { get; init; }
    public bool Outdoor { get; init; }
    /// <summary>True when nothing was measured for this radio and distance was used instead.</summary>
    public bool Predicted { get; init; }
    public List<string> Bssids { get; init; } = [];
    public int? CurrentChannel { get; init; }
    public int? CurrentWidthMhz { get; init; }
    public int Channel { get; init; }
    public int WidthMhz { get; init; }
    /// <summary>dB to lower transmit power from today's setting; 0 is leave as is, null is not enough data.</summary>
    public int? ReducePowerDb { get; init; }
    public int? AdvertisedPowerDbm { get; init; }
    /// <summary>Share of the measured area where this is the strongest own radio in its band.</summary>
    public double ServesPercent { get; init; }
    public string Reason { get; init; } = "";
}

public enum Severity { Info, Advice, Problem }
public sealed record Finding(string Severity, string Title, string Detail);
public sealed record CoverageGap(double Lat, double Lon, double AreaM2, double AverageRssi);
public sealed record ChannelLoad(Band Band, int Channel, int OwnNetworks, int OtherNetworks, int StrongestOther, int? BusyPercent);

public sealed record BandSummary(Band Band, double CoveragePercentNow, double CoveragePercentPlanned,
    double InterferenceNow, double InterferencePlanned);

public sealed record PlanResult
{
    public DateTimeOffset Created { get; init; }
    public bool Demo { get; init; }
    public double SurveyedPercent { get; init; }
    public int Measurements { get; init; }
    public bool Preliminary { get; init; }
    public double TargetRssi { get; init; }
    public Dictionary<string, double> CardOffsetsDb { get; init; } = [];
    public List<BandSummary> Bands { get; init; } = [];
    public List<RadioPlan> Radios { get; init; } = [];
    public List<Finding> Findings { get; init; } = [];
    public List<CoverageGap> Gaps { get; init; } = [];
    public List<ChannelLoad> ChannelLoads { get; init; } = [];
}

/// <summary>Chooses channels and power so that own access points and neighbours disturb each other least
/// in the places where people actually use the Wi-Fi.</summary>
public static class Planner
{
    private sealed class Radio
    {
        public required AccessPoint Ap;
        public required Band Band;
        public List<string> Bssids = [];
        public BssReading? Info;
        public bool Predicted;
        public double[] Field = [];
        public ChannelBlock Current, Planned;
        public int Reduce;
        public double Shift => -Reduce;
    }

    private sealed record Foreign(ChannelBlock Block, double Weight, double[] Field);

    /// <summary>0 when inaudible, 1 when strong enough to block or drown out the wanted signal.</summary>
    private static double Harm(double rssi) => Math.Clamp((rssi + 92) / 30, 0, 1);

    public static Dictionary<string, BssReading> Latest(IEnumerable<Measurement> data)
    {
        var d = new Dictionary<string, (DateTimeOffset T, BssReading R)>();
        foreach (var m in data)
            foreach (var s in m.Scans)
                foreach (var r in s.Readings)
                    if (!d.TryGetValue(r.Bssid, out var o) || s.Time >= o.T)
                        // A beacon without a name must not erase a name that was heard before.
                        d[r.Bssid] = (s.Time, r.Ssid == "" && o.R is { Ssid: not "" } ? r with { Ssid = o.R.Ssid } : r);
        return d.ToDictionary(x => x.Key, x => x.Value.R);
    }

    public static PlanResult Create(SurveyInfo info, IReadOnlyList<Measurement> data, HarbourMap harbour, PlanOptions? options = null)
    {
        var opt = options ?? new();
        var map = new SignalMap(data, harbour.Projection, harbour.SurveyArea);
        var latest = Latest(data);
        var aps = RadioGrouping.Build(info, latest, map, harbour.Projection);
        var ownIds = aps.SelectMany(a => a.Bssids).ToHashSet();
        var surveyed = map.AreaCells == 0 ? 0 : 100.0 * map.SurveyedAreaCells / map.AreaCells;
        var preliminary = surveyed < 60 || map.Bins.Count < 30;

        var plans = new List<RadioPlan>();
        var bands = new List<BandSummary>();
        var all = new List<Radio>();
        foreach (var band in new[] { Band.GHz2_4, Band.GHz5 })
        {
            var radios = MakeRadios(aps, band, latest, map);
            if (radios.Count == 0 || map.Cells.Count == 0) continue;
            var foreign = MakeForeign(latest, ownIds, band, map);
            var before = Interference(radios, foreign, r => r.Current, false);
            ChooseChannels(radios, foreign, band, opt);
            var coverBefore = Coverage(radios, opt.TargetRssi, false);
            if (!preliminary) ChoosePower(radios, foreign, opt);
            bands.Add(new(band, coverBefore, Coverage(radios, opt.TargetRssi, true), Math.Round(before, 3),
                Math.Round(Interference(radios, foreign, r => r.Planned, true), 3)));
            var served = Served(radios, false);
            for (int i = 0; i < radios.Count; i++)
                plans.Add(ToPlan(radios[i], served[i].Count * 100.0 / map.Cells.Count, preliminary, harbour.Projection));
            all.AddRange(radios);
        }

        var gaps = FindGaps(all, map, harbour.Projection);
        var loads = Loads(latest, ownIds);
        return new PlanResult
        {
            Created = DateTimeOffset.Now, Demo = info.Demo, SurveyedPercent = Math.Round(surveyed, 1), Measurements = data.Count,
            Preliminary = preliminary, TargetRssi = opt.TargetRssi, CardOffsetsDb = new(map.CardOffsets), Bands = bands,
            Radios = [.. plans.OrderBy(p => p.AccessPoint, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Band)],
            Gaps = gaps, ChannelLoads = loads,
            Findings = Findings(info, data, latest, aps, plans, bands, gaps, ownIds, surveyed, preliminary, opt)
        };
    }

    // ---- input ----

    private static List<Radio> MakeRadios(List<AccessPoint> aps, Band band, Dictionary<string, BssReading> latest, SignalMap map)
    {
        var list = new List<Radio>();
        foreach (var ap in aps)
        {
            var ids = ap.Bssids.Where(b => latest.TryGetValue(b, out var r) && r.Band == band).ToList();
            var anyHeard = ap.Bssids.Any(latest.ContainsKey);
            // An access point heard only on the other band has no radio here. One never heard at all is a
            // planned or silent location: estimate it, so that it still gets a channel.
            if (ids.Count == 0 && anyHeard) continue;
            var radio = new Radio { Ap = ap, Band = band, Bssids = ids, Predicted = ids.Count == 0 };
            if (ids.Count > 0)
            {
                // Networks on one radio share its channel; the strongest-known details win.
                radio.Info = ids.Select(i => latest[i]).OrderByDescending(r => r.WidthMhz).First();
                radio.Current = Channels.BlockOf(radio.Info);
                radio.Field = map.Field(ids);
            }
            else
            {
                double at1m = band == Band.GHz2_4 ? -20 : -27;
                radio.Field = [.. map.Cells.Select(c => Math.Max(SignalMap.Floor, at1m - 29 * Math.Log10(Math.Max(1, c.Pos.DistanceTo(ap.Pos)))))];
            }
            list.Add(radio);
        }
        return list;
    }

    private static List<Foreign> MakeForeign(Dictionary<string, BssReading> latest, HashSet<string> own, Band band, SignalMap map)
    {
        var groups = new List<List<BssReading>>();
        foreach (var r in latest.Values.Where(r => r.Band == band && !own.Contains(r.Bssid)).OrderBy(r => r.Bssid, StringComparer.Ordinal))
        {
            // Several names on one neighbour's radio are one source of interference, not several.
            var g = groups.FirstOrDefault(g => g[0].Channel == r.Channel && g.Any(o => RadioGrouping.LooksRelated(o.Bssid, r.Bssid)));
            if (g is null) groups.Add([r]); else g.Add(r);
        }
        return [.. groups.Select(g =>
        {
            var ids = g.Select(r => r.Bssid).ToList();
            var spots = map.Bins.Count(b => ids.Any(b.Rssi.ContainsKey));
            var busy = g.Max(r => r.Utilization);
            // Passing phones and hotspots are heard in one or two spots only and count less.
            var weight = (busy is { } u ? .3 + .7 * u / 100 : .4) * Math.Min(1, spots / 3.0);
            return new Foreign(Channels.BlockOf(g.MaxBy(r => r.WidthMhz)!), weight, map.Field(ids));
        })];
    }

    // ---- scoring ----

    private static double At(Radio r, int cell, bool planned) => Math.Max(SignalMap.Floor, r.Field[cell] + (planned ? r.Shift : 0));

    /// <summary>For every radio the cells where it is the strongest own radio of the band.</summary>
    private static List<int>[] Served(List<Radio> radios, bool planned)
    {
        var served = radios.Select(_ => new List<int>()).ToArray();
        for (int c = 0; c < radios[0].Field.Length; c++)
        {
            int best = 0;
            for (int i = 1; i < radios.Count; i++) if (At(radios[i], c, planned) > At(radios[best], c, planned)) best = i;
            if (At(radios[best], c, planned) > -85) served[best].Add(c);
        }
        return served;
    }

    private static double Coverage(List<Radio> radios, double target, bool planned)
    {
        int n = radios[0].Field.Length, ok = 0;
        for (int c = 0; c < n; c++) if (radios.Any(r => At(r, c, planned) >= target)) ok++;
        return Math.Round(100.0 * ok / n, 1);
    }

    /// <summary>Average harm per served cell; 0 is no disturbance at all.</summary>
    private static double Interference(List<Radio> radios, List<Foreign> foreign, Func<Radio, ChannelBlock> block, bool planned)
    {
        var served = Served(radios, planned);
        double sum = 0; int n = 0;
        for (int i = 0; i < radios.Count; i++)
        {
            n += served[i].Count;
            if (radios[i].Predicted && !planned) continue;
            var mine = block(radios[i]);
            for (int j = 0; j < radios.Count; j++)
            {
                if (i == j || radios[j].Predicted && !planned) continue;
                var o = mine.Overlap(block(radios[j]));
                if (o > 0) foreach (var c in served[i]) sum += o * Harm(At(radios[j], c, planned));
            }
            foreach (var f in foreign)
            {
                var o = mine.Overlap(f.Block);
                if (o > 0) foreach (var c in served[i]) sum += o * f.Weight * Harm(f.Field[c]);
            }
        }
        return n == 0 ? 0 : sum / n;
    }

    // ---- channels ----

    private static void ChooseChannels(List<Radio> radios, List<Foreign> foreign, Band band, PlanOptions opt)
    {
        if (band == Band.GHz2_4 || opt.Width5 is 20 or 40 or 80)
        {
            Optimise(radios, foreign, band, band == Band.GHz2_4 ? 20 : opt.Width5, opt);
            return;
        }
        // Wider channels are faster but leave fewer to share out. Take 40 MHz only if that costs almost nothing.
        Optimise(radios, foreign, band, 40, opt);
        var wide = radios.Select(r => r.Planned).ToList();
        var costWide = Interference(radios, foreign, r => r.Planned, true);
        Optimise(radios, foreign, band, 20, opt);
        if (costWide <= Interference(radios, foreign, r => r.Planned, true) + .03)
            for (int i = 0; i < radios.Count; i++) radios[i].Planned = wide[i];
    }

    private static void Optimise(List<Radio> radios, List<Foreign> foreign, Band band, int width, PlanOptions opt)
    {
        int n = radios.Count;
        var served = Served(radios, false);
        var choices = radios.Select(r => Channels.Allowed(band, r.Ap.Outdoor, width, opt.AvoidWeatherRadar)).ToArray();
        var pair = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                if (i != j)
                {
                    var h = served[i].Sum(c => Harm(radios[j].Field[c]));
                    pair[i, j] += h; pair[j, i] += h;
                }
        var single = new double[n][];
        for (int i = 0; i < n; i++)
        {
            var harm = foreign.Select(f => f.Weight * served[i].Sum(c => Harm(f.Field[c]))).ToArray();
            single[i] = [.. choices[i].Select(b =>
            {
                double s = 0;
                for (int f = 0; f < foreign.Count; f++) s += harm[f] * b.Overlap(foreign[f].Block);
                // Tie-breakers only: stay where you are, and avoid radar channels if there is an equal alternative.
                if (b.Primary != radios[i].Current.Primary) s += .3;
                if (Channels.NeedsDfs(b)) s += .2;
                return s;
            })];
        }
        double Local(int[] a, int i, int k)
        {
            var s = single[i][k];
            for (int j = 0; j < n; j++) if (j != i) s += pair[i, j] * choices[i][k].Overlap(choices[j][a[j]]);
            return s;
        }
        double Total(int[] a)
        {
            double s = 0;
            for (int i = 0; i < n; i++)
            {
                s += single[i][a[i]];
                for (int j = i + 1; j < n; j++) s += pair[i, j] * choices[i][a[i]].Overlap(choices[j][a[j]]);
            }
            return s;
        }

        // Improve one radio at a time from many starting points; fixed seed, so the same data gives the same plan.
        var rng = new Random(1);
        int[]? best = null;
        var bestCost = double.MaxValue;
        for (int start = 0; start < 300; start++)
        {
            var a = Enumerable.Range(0, n).Select(i => rng.Next(choices[i].Count)).ToArray();
            for (var changed = true; changed;)
            {
                changed = false;
                for (int i = 0; i < n; i++)
                {
                    var now = Local(a, i, a[i]);
                    for (int k = 0; k < choices[i].Count; k++)
                    {
                        var c = Local(a, i, k);
                        if (c < now - 1e-9) { now = c; a[i] = k; changed = true; }
                    }
                }
            }
            var total = Total(a);
            if (total < bestCost - 1e-9) { bestCost = total; best = a; }
        }
        for (int i = 0; i < n; i++) radios[i].Planned = choices[i][best![i]];
    }

    // ---- power ----

    /// <summary>Lowers power in 3 dB steps where that reduces disturbance or needless overlap,
    /// as long as practically no spot drops below the wanted signal.</summary>
    private static void ChoosePower(List<Radio> radios, List<Foreign> foreign, PlanOptions opt)
    {
        int cells = radios[0].Field.Length;
        int Covered() { int n = 0; for (int c = 0; c < cells; c++) if (radios.Any(r => At(r, c, true) >= opt.TargetRssi)) n++; return n; }
        // More than two strong own signals in one spot makes devices cling to the wrong one.
        double Crowding() { double n = 0; for (int c = 0; c < cells; c++) n += Math.Max(0, radios.Count(r => At(r, c, true) >= opt.TargetRssi) - 2); return n / cells; }
        double Score() => Interference(radios, foreign, r => r.Planned, true) + .5 * Crowding();

        var minimum = Covered() - (int)Math.Floor(.01 * cells);
        var score = Score();
        while (true)
        {
            Radio? pick = null; var pickScore = score - .01;
            foreach (var r in radios)
            {
                if (r.Predicted || r.Reduce + 3 > opt.MaxReductionDb) continue;
                r.Reduce += 3;
                if (Covered() >= minimum && Score() is var s && s < pickScore) { pick = r; pickScore = s; }
                r.Reduce -= 3;
            }
            if (pick is null) return;
            pick.Reduce += 3; score = pickScore;
        }
    }

    // ---- output ----

    private static RadioPlan ToPlan(Radio r, double serves, bool preliminary, LocalProjection proj)
    {
        var (lat, lon) = proj.ToGeo(r.Ap.Pos);
        var why = new List<string>();
        if (r.Predicted) why.Add("not heard during the survey, estimated from its location");
        else if (r.Current.Primary == r.Planned.Primary && r.Current.WidthMhz == r.Planned.WidthMhz) why.Add("already on the best channel");
        else
        {
            if (r.Current.Primary != r.Planned.Primary) why.Add(r.Band == Band.GHz5 && r.Ap.Outdoor && Channels.IsIndoorOnly(r.Current)
                ? "current channel is for indoor use only" : "least disturbance where this station is used");
            if (r.Current.WidthMhz > r.Planned.WidthMhz) why.Add("narrower channel overlaps less");
        }
        if (r.Reduce > 0) why.Add($"{r.Reduce} dB less still covers its area");
        return new()
        {
            AccessPoint = r.Ap.Name, StationId = r.Ap.Station?.Id, Band = r.Band, Lat = Math.Round(lat, 6), Lon = Math.Round(lon, 6),
            PositionEstimated = r.Ap.PositionEstimated, Outdoor = r.Ap.Outdoor, Predicted = r.Predicted, Bssids = r.Bssids,
            CurrentChannel = r.Info?.Channel, CurrentWidthMhz = r.Info?.WidthMhz, Channel = r.Planned.Primary, WidthMhz = r.Planned.WidthMhz,
            ReducePowerDb = r.Predicted || preliminary ? null : r.Reduce, AdvertisedPowerDbm = r.Info?.TxPowerDbm,
            ServesPercent = Math.Round(serves, 1), Reason = string.Join("; ", why)
        };
    }

    private static List<CoverageGap> FindGaps(List<Radio> radios, SignalMap map, LocalProjection proj)
    {
        var real = radios.Where(r => !r.Predicted).ToList();
        var weak = new Dictionary<(int, int), (int Cell, double Rssi)>();
        for (int c = 0; c < map.Cells.Count; c++)
        {
            var best = real.Count == 0 ? SignalMap.Floor : real.Max(r => r.Field[c]);
            if (best < -72) weak[(map.Cells[c].Col, map.Cells[c].Row)] = (c, best);
        }
        var gaps = new List<CoverageGap>();
        while (weak.Count > 0)
        {
            var todo = new Stack<(int, int)>([weak.Keys.First()]);
            var part = new List<(int Cell, double Rssi)>();
            while (todo.TryPop(out var k))
            {
                if (!weak.Remove(k, out var v)) continue;
                part.Add(v);
                for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) todo.Push((k.Item1 + dx, k.Item2 + dy));
            }
            foreach (var piece in Split([.. part.Select(p => (map.Cells[p.Cell].Pos, p.Rssi))], (int)(5000 / (map.CellSize * map.CellSize))))
            {
                var area = piece.Count * map.CellSize * map.CellSize;
                if (area < 250) continue;
                // The middle of a bent area may lie outside it, so use the weak cell nearest to that middle.
                var mid = new Pt(piece.Average(p => p.Pos.X), piece.Average(p => p.Pos.Y));
                var (lat, lon) = proj.ToGeo(piece.MinBy(p => p.Pos.DistanceTo(mid)).Pos);
                gaps.Add(new(Math.Round(lat, 6), Math.Round(lon, 6), area, Math.Round(piece.Average(p => p.Rssi), 1)));
            }
        }
        return [.. gaps.OrderByDescending(g => g.AreaM2)];
    }

    /// <summary>Halves a large area along its longest side until each part is about what one station can serve.</summary>
    private static IEnumerable<List<(Pt Pos, double Rssi)>> Split(List<(Pt Pos, double Rssi)> part, int maxCells)
    {
        if (part.Count <= maxCells) return [part];
        var wide = part.Max(p => p.Pos.X) - part.Min(p => p.Pos.X) > part.Max(p => p.Pos.Y) - part.Min(p => p.Pos.Y);
        var sorted = part.OrderBy(p => wide ? p.Pos.X : p.Pos.Y).ToList();
        return Split(sorted[..(sorted.Count / 2)], maxCells).Concat(Split(sorted[(sorted.Count / 2)..], maxCells));
    }

    private static List<ChannelLoad> Loads(Dictionary<string, BssReading> latest, HashSet<string> own) =>
        [.. latest.Values.GroupBy(r => (r.Band, r.Channel)).OrderBy(g => g.Key.Band).ThenBy(g => g.Key.Channel).Select(g =>
        {
            var others = g.Where(r => !own.Contains(r.Bssid)).ToList();
            return new ChannelLoad(g.Key.Band, g.Key.Channel, g.Count() - others.Count, others.Count,
                others.Count == 0 ? 0 : others.Max(r => r.Rssi), g.Max(r => r.Utilization));
        })];

    private static List<Finding> Findings(SurveyInfo info, IReadOnlyList<Measurement> data, Dictionary<string, BssReading> latest,
        List<AccessPoint> aps, List<RadioPlan> plans, List<BandSummary> bands, List<CoverageGap> gaps, HashSet<string> own,
        double surveyed, bool preliminary, PlanOptions opt)
    {
        var f = new List<Finding>();
        void Add(Severity s, string title, string detail) => f.Add(new(s.ToString(), title, detail));
        static string Names(IEnumerable<string> n) => string.Join(", ", n.Distinct());
        var ownNow = own.Where(latest.ContainsKey).Select(b => latest[b]).ToList();

        if (preliminary)
            Add(Severity.Problem, "Not enough measurements yet", $"{surveyed:0}% of the survey area is measured. Channels below are a first guess and no power advice is given until at least 60% is measured.");
        foreach (var ssid in info.TargetSsids.Where(s => ownNow.All(r => r.Ssid != s)))
            Add(Severity.Problem, $"\"{ssid}\" was never received", "Check the exact spelling, including capitals, and whether the network is hidden or switched off.");
        foreach (var b in bands.Where(b => b.CoveragePercentNow < 90))
            Add(Severity.Problem, $"{BandName(b.Band)} covers {b.CoveragePercentNow:0}% of the measured area", $"Share of spots at {opt.TargetRssi:0} dBm or better. Below that, connections get slow or drop.");
        if (gaps.Count > 0)
            Add(Severity.Problem, $"{gaps.Count} spot(s) with weak signal on both bands", "Channel changes do not fix these. They need a station nearby, or an existing one moved or raised. See the gap list and the map.");

        var indoorOnly = plans.Where(p => p is { Band: Band.GHz5, Outdoor: true, CurrentChannel: { } c } && Channels.IsIndoorOnly(Channels.Block5(c, 20))).ToList();
        if (indoorOnly.Count > 0)
            Add(Severity.Problem, "Outdoor stations on indoor-only channels", $"{Names(indoorOnly.Select(p => p.AccessPoint))}: channels 36-64 are not allowed on fixed outdoor equipment in the EU. Channels 100-140 are, and may use more power.");

        var ownSet = plans.Where(p => p.CurrentChannel is not null).ToList();
        foreach (var g in ownSet.GroupBy(p => (p.Band, p.CurrentChannel)).Where(g => g.Count() > 1 && ownSet.Count(p => p.Band == g.Key.Band) <= 3 * g.Count()))
            Add(Severity.Advice, $"{g.Count()} own stations share {BandName(g.Key.Band)} channel {g.Key.CurrentChannel}", $"{Names(g.Select(p => p.AccessPoint))} have to wait for each other to transmit.");
        var odd = ownSet.Where(p => p is { Band: Band.GHz2_4, CurrentChannel: not (1 or 6 or 11) }).ToList();
        if (odd.Count > 0) Add(Severity.Advice, "2.4 GHz channels between 1, 6 and 11", $"{Names(odd.Select(p => p.AccessPoint))} disturb two groups of channels at once.");
        var wide24 = ownSet.Where(p => p is { Band: Band.GHz2_4, CurrentWidthMhz: > 20 }).ToList();
        if (wide24.Count > 0) Add(Severity.Advice, "40 MHz used on 2.4 GHz", $"{Names(wide24.Select(p => p.AccessPoint))}: this takes most of the band. Set 20 MHz.");

        var moved = data.SelectMany(m => m.Scans).SelectMany(s => s.Readings).Where(r => own.Contains(r.Bssid))
            .GroupBy(r => r.Bssid).Where(g => g.Select(r => r.Channel).Distinct().Count() > 1).Select(g => g.Key).ToHashSet();
        if (moved.Count > 0)
            Add(Severity.Advice, "Stations changed channel during the survey", $"{Names(aps.Where(a => a.Bssids.Any(moved.Contains)).Select(a => a.Name))}: automatic channel selection is on, or radar was detected. Switch automatic selection off when applying this plan.");

        var slow = ownNow.Where(r => r.Band == Band.GHz2_4 && r.MinBasicRate < 6).ToList();
        if (slow.Count > 0) Add(Severity.Advice, "Old low speeds are still enabled on 2.4 GHz", $"Lowest basic rate is {slow.Min(r => r.MinBasicRate):0.#} Mbit/s. Every beacon is sent at that speed and uses up air time. Set the minimum to 12 Mbit/s if no very old equipment is in use.");
        var busy = ownNow.Where(r => r.Utilization >= 50).ToList();
        if (busy.Count > 0) Add(Severity.Problem, "Channels are busy", $"Up to {busy.Max(r => r.Utilization)}% busy on channel(s) {Names(busy.Select(r => r.Channel.ToString()))}. Above 50% users notice delays even with a strong signal.");
        var sec = Names(ownNow.Select(r => r.Security));
        if (ownNow.Any(r => r.Security == "WPA3"))
            Add(Severity.Info, "Security: " + sec, "WPA3-only networks refuse devices without WPA3, such as older phones, boat routers and cameras. If guests cannot connect at all, WPA2/WPA3 mixed mode on the guest network is the first thing to test.");
        if (ownNow.Count > 0 && ownNow.All(r => !r.Roaming.Contains('k') || !r.Roaming.Contains('v')))
            Add(Severity.Advice, "Roaming help is off", "802.11k and 802.11v let devices move to a nearer station sooner. Switch both on. Leave 802.11r off unless tested, as some devices fail on it.");
        var none = info.Stations.Where(s => !s.Bssids.Any(latest.ContainsKey)).ToList();
        if (none.Count > 0) Add(Severity.Info, "Stations without a measured signal", $"{Names(none.Select(s => s.Name))}: link the BSSIDs in the station window, or leave as a planned location. Their channels are estimates.");
        var unmarked = aps.Where(a => a.PositionEstimated).ToList();
        if (unmarked.Count > 0) Add(Severity.Info, $"{unmarked.Count} access point(s) heard but not marked", $"{Names(unmarked.Select(a => a.Name))}: position is estimated from signal strength. Mark them at their real place for a better plan.");
        if (plans.Any(p => p.Band == Band.GHz5 && Channels.NeedsDfs(Channels.Block5(p.Channel, p.WidthMhz))))
            Add(Severity.Info, "Radar channels (DFS)", "The planned 5 GHz channels require radar detection. After a restart a station listens for 1 minute before it transmits, and it may switch channel by itself if it detects radar, for example from ships.");
        return f;
    }

    public static string BandName(Band b) => b switch { Band.GHz2_4 => "2.4 GHz", Band.GHz5 => "5 GHz", _ => "6 GHz" };
}
