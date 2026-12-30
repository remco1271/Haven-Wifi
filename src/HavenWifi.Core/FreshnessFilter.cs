namespace HavenWifi.Core;

/// <summary>Windows also returns networks remembered from earlier scans. While walking, those belong to another
/// place, so only beacons received during the current scan may be used.</summary>
public sealed class FreshnessFilter
{
    private readonly Dictionary<string, ulong> _last = [];

    /// <param name="hostTimestamp">ullHostTimestamp: normally wall-clock FILETIME, but some drivers use their own counter.</param>
    public bool IsFresh(string bssid, ulong hostTimestamp, DateTimeOffset scanStart, DateTimeOffset now)
    {
        var known = _last.TryGetValue(bssid, out var previous);
        _last[bssid] = hostTimestamp;
        const ulong day = 864_000_000_000;
        var nowFt = (ulong)now.ToFileTime();
        if (hostTimestamp > nowFt - day && hostTimestamp < nowFt + day)
            return hostTimestamp + 5_000_000 >= (ulong)scanStart.ToFileTime();
        // Unknown clock: the first sighting may be old, after that a changed value means it was heard again.
        return known && previous != hostTimestamp;
    }
}
