using System.Text.Json.Serialization;

namespace HavenWifi.Core;

[JsonConverter(typeof(JsonStringEnumConverter<Band>))]
public enum Band { GHz2_4, GHz5, GHz6 }

/// <summary>One BSSID as heard in one scan by one Wi-Fi card.</summary>
public sealed record BssReading
{
    public required string Bssid { get; init; }
    public string Ssid { get; init; } = "";
    public int Rssi { get; init; }
    public int FreqMhz { get; init; }
    public int Channel { get; init; }
    public int WidthMhz { get; init; } = 20;
    /// <summary>Centre of the whole channel block (differs from FreqMhz above 20 MHz width).</summary>
    public int CenterMhz { get; init; }
    public string Standard { get; init; } = "";
    public string Security { get; init; } = "";
    /// <summary>Channel busy time in percent, as advertised by the access point.</summary>
    public int? Utilization { get; init; }
    public int? Clients { get; init; }
    public int? TxPowerDbm { get; init; }
    public double? MinBasicRate { get; init; }
    /// <summary>Roaming help that is switched on: any of "k", "v", "r".</summary>
    public string Roaming { get; init; } = "";
    [JsonIgnore] public Band Band => Channels.BandOf(FreqMhz);
}

public sealed record AdapterScan
{
    public required string Adapter { get; init; }
    public DateTimeOffset Time { get; init; }
    public List<BssReading> Readings { get; init; } = [];
}

/// <summary>Everything heard at one position.</summary>
public sealed record Measurement
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public DateTimeOffset Time { get; init; }
    public double Lat { get; init; }
    public double Lon { get; init; }
    public double? Hdop { get; init; }
    /// <summary>"walk" for automatic recording, "point" for the measure button.</summary>
    public string Kind { get; init; } = "walk";
    /// <summary>"gps" or "manual" (position picked on the map).</summary>
    public string PositionSource { get; init; } = "gps";
    public string? Note { get; init; }
    public List<AdapterScan> Scans { get; init; } = [];
}

/// <summary>A Wi-Fi access point location marked by the user.</summary>
public sealed class Station
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";
    public double Lat { get; set; }
    public double Lon { get; set; }
    /// <summary>Outdoor masts may not use channels 36-64 in the EU.</summary>
    public bool Outdoor { get; set; } = true;
    public string Notes { get; set; } = "";
    public List<string> Bssids { get; set; } = [];
}

public sealed class SurveyInfo
{
    public int FormatVersion { get; set; } = 1;
    public string Name { get; set; } = "";
    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    /// <summary>True when the data came from the built-in simulator and not from the harbour.</summary>
    public bool Demo { get; set; }
    public List<string> TargetSsids { get; set; } = ["JHmedewerker", "JHHuizen"];
    public List<Station> Stations { get; set; } = [];
}

public sealed record GpsFix(DateTimeOffset Time, double Lat, double Lon, int Quality, int Satellites,
    double Hdop, double SpeedMps, double? CourseDeg)
{
    public bool IsValid => Quality > 0;
}

public interface IWifiScanner
{
    string Name { get; }
    Task<AdapterScan> ScanAsync(CancellationToken ct);
}

public interface IGpsSource : IDisposable
{
    event Action<GpsFix>? FixReceived;
    event Action<string>? StatusChanged;
    void Start();
}
