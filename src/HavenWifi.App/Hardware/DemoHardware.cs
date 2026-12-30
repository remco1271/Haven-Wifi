using HavenWifi.Core;

namespace HavenWifi.App.Hardware;

/// <summary>Simulated walk through the harbour, eight times normal speed.</summary>
public sealed class DemoGps(Simulator sim) : IGpsSource
{
    private readonly DateTime _start = DateTime.UtcNow;
    private readonly Random _rng = new(3);
    private Timer? _timer;
    public event Action<GpsFix>? FixReceived;
    public event Action<string>? StatusChanged;
    public Pt Position => sim.RouteAt((DateTime.UtcNow - _start).TotalSeconds * 9.6);

    public void Start()
    {
        StatusChanged?.Invoke("Simulated GPS");
        _timer = new(_ =>
        {
            var p = Position;
            var (lat, lon) = sim.ToGeo(new(p.X + _rng.NextDouble() - .5, p.Y + _rng.NextDouble() - .5));
            FixReceived?.Invoke(new(DateTimeOffset.Now, lat, lon, 1, 11, .9, 9.6, null));
        }, null, 0, 500);
    }

    public void Dispose() => _timer?.Dispose();
}

public sealed class DemoScanner(string name, double offset, Simulator sim, DemoGps gps) : IWifiScanner
{
    private readonly Random _rng = new(name.Length);
    public string Name { get; } = name;

    public async Task<AdapterScan> ScanAsync(CancellationToken ct)
    {
        await Task.Delay(400, ct);
        var time = DateTimeOffset.Now;
        var (lat, lon) = sim.ToGeo(gps.Position);
        await Task.Delay(400, ct);
        return new() { Adapter = Name, Time = time, Readings = [.. sim.Scan(lat, lon, _rng, offset).OrderByDescending(r => r.Rssi)] };
    }
}
