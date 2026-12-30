using System.Globalization;
using System.Text;

namespace HavenWifi.Core;

/// <summary>Writes the plan as readable Markdown plus JSON and CSV for further analysis.</summary>
public static class Exporter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Write(string folder, SurveyInfo info, IReadOnlyList<Measurement> data, PlanResult plan)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "report.md"), Markdown(info, plan));
        File.WriteAllText(Path.Combine(folder, "plan.json"), SurveyStore.ToIndentedJson(plan));
        File.WriteAllText(Path.Combine(folder, "networks.csv"), Networks(info, data, plan), new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(folder, "measurements.csv"), Readings(data), new UTF8Encoding(true));
    }

    public static string Markdown(SurveyInfo info, PlanResult p)
    {
        var s = new StringBuilder();
        s.AppendLine($"# Wi-Fi plan: {info.Name}").AppendLine();
        if (p.Demo) s.AppendLine("> **DEMO DATA.** Made by the built-in simulator. Do not apply this plan to the harbour.").AppendLine();
        s.AppendLine(Inv, $"Made {p.Created:yyyy-MM-dd HH:mm} from {p.Measurements} measurements covering {p.SurveyedPercent:0}% of the survey area.").AppendLine();
        if (p.Preliminary) s.AppendLine("> **Preliminary.** Too little of the harbour is measured for a reliable plan.").AppendLine();

        s.AppendLine("## Settings per station").AppendLine();
        s.AppendLine("| Station | Band | Channel now | New channel | Width | Power | Why |").AppendLine("|---|---|---|---|---|---|---|");
        foreach (var r in p.Radios)
            s.AppendLine($"| {Cell(r.AccessPoint)}{(r.PositionEstimated ? " (position estimated)" : "")} | {Planner.BandName(r.Band)} | {(r.CurrentChannel is { } c ? $"{c} ({r.CurrentWidthMhz} MHz)" : "-")} | **{r.Channel}** | {r.WidthMhz} MHz | {Power(r)} | {r.Reason} |");
        s.AppendLine().AppendLine("Power is relative to the setting during the survey: 3 dB less is half the power.").AppendLine();

        s.AppendLine("## Expected effect").AppendLine();
        s.AppendLine($"| Band | Area at {p.TargetRssi:0} dBm or better now | After | Disturbance now | After |").AppendLine("|---|---|---|---|---|");
        foreach (var b in p.Bands)
            s.AppendLine(Inv, $"| {Planner.BandName(b.Band)} | {b.CoveragePercentNow:0}% | {b.CoveragePercentPlanned:0}% | {b.InterferenceNow:0.00} | {b.InterferencePlanned:0.00} |");
        s.AppendLine().AppendLine("Disturbance is a relative score (0 is none). It is a calculation, so measure again after the change.").AppendLine();

        s.AppendLine("## Findings").AppendLine();
        foreach (var f in p.Findings) s.AppendLine($"- **{f.Severity}: {Cell(f.Title)}.** {Cell(f.Detail)}");
        s.AppendLine().AppendLine("## Weak areas").AppendLine();
        if (p.Gaps.Count == 0) s.AppendLine("None found in the measured part.");
        else
        {
            s.AppendLine("| Centre | Size | Average signal |").AppendLine("|---|---|---|");
            foreach (var g in p.Gaps) s.AppendLine(Inv, $"| {g.Lat:0.000000}, {g.Lon:0.000000} | {g.AreaM2:0} m² | {g.AverageRssi:0} dBm |");
        }
        s.AppendLine().AppendLine("## Networks per channel").AppendLine();
        s.AppendLine("| Band | Channel | Own | Others | Strongest other | Busy |").AppendLine("|---|---|---|---|---|---|");
        foreach (var l in p.ChannelLoads)
            s.AppendLine($"| {Planner.BandName(l.Band)} | {l.Channel} | {l.OwnNetworks} | {l.OtherNetworks} | {(l.OtherNetworks > 0 ? l.StrongestOther + " dBm" : "-")} | {(l.BusyPercent is { } b ? b + "%" : "-")} |");
        if (p.CardOffsetsDb.Values.Any(v => v != 0))
            s.AppendLine().AppendLine("Card correction: " + string.Join(", ", p.CardOffsetsDb.Select(o => string.Create(Inv, $"{o.Key} {o.Value:+0.0;-0.0;0} dB"))) + ".");
        return s.ToString();
    }

    public static string Power(RadioPlan r) => r.ReducePowerDb switch
    {
        null => "not enough data",
        0 => "keep",
        { } d when r.AdvertisedPowerDbm is { } a => $"-{d} dB (to about {a - d} dBm)",
        { } d => $"-{d} dB"
    };

    private static string Networks(SurveyInfo info, IReadOnlyList<Measurement> data, PlanResult plan)
    {
        var station = new Dictionary<string, string>();
        foreach (var r in plan.Radios) foreach (var b in r.Bssids) station[b] = r.AccessPoint;
        var s = new StringBuilder("bssid,ssid,band,channel,width_mhz,standard,security,roaming,station,times_heard,best_dbm,average_dbm,busy_percent,clients,min_basic_rate\r\n");
        var latest = Planner.Latest(data);
        foreach (var g in data.SelectMany(m => m.Scans).SelectMany(x => x.Readings).GroupBy(r => r.Bssid).OrderByDescending(g => g.Max(r => r.Rssi)))
        {
            var r = latest[g.Key];
            s.AppendLine(string.Join(",", Csv(r.Bssid), Csv(r.Ssid), Planner.BandName(r.Band), r.Channel, r.WidthMhz, r.Standard, r.Security, r.Roaming,
                Csv(station.GetValueOrDefault(g.Key, "")), g.Count(), g.Max(x => x.Rssi), g.Average(x => x.Rssi).ToString("0.0", Inv), r.Utilization, r.Clients, r.MinBasicRate?.ToString(Inv)));
        }
        return s.ToString();
    }

    private static string Readings(IReadOnlyList<Measurement> data)
    {
        var s = new StringBuilder("measurement,time,lat,lon,hdop,kind,adapter,bssid,ssid,channel,rssi_dbm,note\r\n");
        foreach (var m in data)
            foreach (var a in m.Scans)
                foreach (var r in a.Readings)
                    s.AppendLine(string.Join(",", m.Id, a.Time.ToString("O"), m.Lat.ToString("0.0000000", Inv), m.Lon.ToString("0.0000000", Inv),
                        m.Hdop?.ToString("0.0", Inv), m.Kind, Csv(a.Adapter), r.Bssid, Csv(r.Ssid), r.Channel, r.Rssi, Csv(m.Note ?? "")));
        return s.ToString();
    }

    private static string Cell(string s) => s.Replace("|", "\\|").Replace("\n", " ").Replace("<", "&lt;");

    /// <summary>Network names come from strangers: a leading = + - @ would run as a formula in Excel.</summary>
    private static string Csv(string s)
    {
        if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s;
        return s.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
    }
}
