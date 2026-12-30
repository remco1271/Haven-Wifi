using System.IO.Ports;
using HavenWifi.Core;
using Microsoft.Win32;

namespace HavenWifi.App.Hardware;

/// <summary>Reads the u-blox GPS from its COM port, finds port and speed by itself, and reconnects after unplugging.</summary>
public sealed class SerialGps(string? fixedPort) : IGpsSource
{
    private static readonly int[] Bauds = [9600, 38400, 115200, 4800, 57600];
    private readonly CancellationTokenSource _stop = new();
    private Thread? _thread;
    public event Action<GpsFix>? FixReceived;
    public event Action<string>? StatusChanged;

    public static string[] Ports() => [.. SerialPort.GetPortNames().Distinct().OrderBy(p => p.Length).ThenBy(p => p)];

    /// <summary>Ports that belong to a u-blox USB device (vendor 1546).</summary>
    private static HashSet<string> UbloxPorts()
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
            foreach (var dev in usb?.GetSubKeyNames().Where(n => n.StartsWith("VID_1546", StringComparison.OrdinalIgnoreCase)) ?? [])
            {
                using var d = usb!.OpenSubKey(dev);
                foreach (var inst in d?.GetSubKeyNames() ?? [])
                {
                    using var par = d!.OpenSubKey(inst + @"\Device Parameters");
                    if (par?.GetValue("PortName") is string port) found.Add(port);
                }
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException) { }
        return found;
    }

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "GPS" };
        _thread.Start();
    }

    private void Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            var present = Ports();
            var ublox = UbloxPorts();
            var candidates = fixedPort is not null ? [fixedPort] : present.OrderByDescending(ublox.Contains).ToArray();
            if (candidates.Length == 0) StatusChanged?.Invoke("No GPS found. Plug in the receiver.");
            foreach (var port in candidates)
                foreach (var baud in Bauds)
                {
                    if (_stop.IsCancellationRequested) return;
                    StatusChanged?.Invoke($"Looking for GPS on {port}...");
                    if (!TryRead(port, baud, out var opened) && !opened) break; // port missing or in use: other speeds will not help
                }
            _stop.Token.WaitHandle.WaitOne(2000);
        }
    }

    /// <summary>Reads until the GPS disappears. False if no GPS answered at this port and speed.</summary>
    private bool TryRead(string name, int baud, out bool opened)
    {
        opened = false;
        var parser = new NmeaParser();
        var valid = 0;
        try
        {
            using var port = new SerialPort(name, baud) { ReadTimeout = 500, NewLine = "\n", DtrEnable = true };
            port.Open();
            opened = true;
            var lastGood = DateTime.UtcNow;
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    var line = port.ReadLine();
                    if (NmeaParser.IsValidSentence(line))
                    {
                        lastGood = DateTime.UtcNow;
                        if (++valid == 2) StatusChanged?.Invoke($"GPS on {name}");
                        if (parser.Feed(line, DateTimeOffset.Now) is { } fix) FixReceived?.Invoke(fix);
                    }
                }
                catch (TimeoutException) { }
                if (DateTime.UtcNow - lastGood > TimeSpan.FromSeconds(valid >= 2 ? 6 : 2.5)) break;
            }
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            if (!opened) StatusChanged?.Invoke($"{name} cannot be opened: {e.Message}");
        }
        if (valid >= 2 && !_stop.IsCancellationRequested) StatusChanged?.Invoke("GPS stopped sending. Trying again...");
        return valid >= 2;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _thread?.Join(1500);
    }
}
