namespace HavenWifi.Core;

/// <summary>Learns how much rest a Wi-Fi card needs between scans. Some cards refuse a scan, or answer with old
/// results, when asked again too soon; others can go on without a pause.</summary>
public sealed class ScanPacer
{
    private static readonly TimeSpan Min = TimeSpan.FromMilliseconds(300), Max = TimeSpan.FromSeconds(6);
    private TimeSpan _learned = Min;
    private int _good;

    public TimeSpan Pause { get; private set; } = TimeSpan.FromMilliseconds(500);
    public int FailuresInARow { get; private set; }

    public void Failed()
    {
        _good = 0;
        FailuresInARow++;
        // The pause that just failed is too short, so do not come back to it later.
        _learned = Clamp(Pause * 1.25);
        Pause = Clamp(TimeSpan.FromSeconds(1) > Pause * 2 ? TimeSpan.FromSeconds(1) : Pause * 2);
    }

    public void Succeeded()
    {
        FailuresInARow = 0;
        if (++_good % 10 != 0) return;
        var shorter = Pause * .8;
        Pause = shorter > _learned ? shorter : _learned;
    }

    private static TimeSpan Clamp(TimeSpan t) => t < Min ? Min : t > Max ? Max : t;
}
