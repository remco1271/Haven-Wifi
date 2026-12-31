using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using HavenWifi.Core;

namespace HavenWifi.App.Hardware;

public sealed class WifiException(string message, int code) : Exception(message)
{
    public int Code { get; } = code;
    /// <summary>Windows 11 hides Wi-Fi scan results until location access is allowed.</summary>
    public bool NeedsLocationPermission => Code == 5;
}

/// <summary>Session with the Windows WLAN service (wlanapi.dll); gives one scanner per Wi-Fi card.</summary>
public sealed class NativeWifi : IDisposable
{
    private const uint SourceAcm = 0x8;
    private const int ScanComplete = 7, ScanFail = 8;

    [StructLayout(LayoutKind.Sequential)]
    private struct NotificationData { public uint Source; public uint Code; public Guid Interface; public uint Size; public IntPtr Data; }
    private delegate void NotificationCallback(ref NotificationData data, IntPtr context);

    [DllImport("wlanapi.dll")] private static extern int WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern int WlanScan(IntPtr handle, in Guid iface, IntPtr ssid, IntPtr ie, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern int WlanGetNetworkBssList(IntPtr handle, in Guid iface, IntPtr ssid, int bssType, bool secure, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern int WlanRegisterNotification(IntPtr handle, uint source, bool ignoreDuplicate, NotificationCallback? cb, IntPtr context, IntPtr reserved, out uint previous);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr p);

    [StructLayout(LayoutKind.Explicit, Size = 360)]
    private unsafe struct BssEntry
    {
        [FieldOffset(0)] public uint SsidLength;
        [FieldOffset(4)] public fixed byte Ssid[32];
        [FieldOffset(40)] public fixed byte Bssid[6];
        [FieldOffset(56)] public int Rssi;
        [FieldOffset(80)] public ulong HostTimestamp;
        [FieldOffset(88)] public ushort Capability;
        [FieldOffset(92)] public uint FrequencyKhz;
        [FieldOffset(352)] public uint IeOffset;
        [FieldOffset(356)] public uint IeSize;
    }

    private readonly IntPtr _handle;
    private readonly NotificationCallback _callback; // kept in a field so the garbage collector leaves it alone
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<int>> _waiting = new();
    private readonly object _lock = new();
    private bool _closed;

    public NativeWifi()
    {
        Check(WlanOpenHandle(2, 0, out _, out _handle), "open the Windows Wi-Fi service");
        _callback = OnNotification;
        Check(WlanRegisterNotification(_handle, SourceAcm, false, _callback, 0, 0, out _), "listen for scan results");
    }

    private void OnNotification(ref NotificationData d, IntPtr _)
    {
        if (d.Source == SourceAcm && d.Code is ScanComplete or ScanFail && _waiting.TryRemove(d.Interface, out var t))
            // 0 is success; a failed scan carries a WLAN reason code.
            t.TrySetResult(d.Code == ScanComplete ? 0 : d.Data != 0 && d.Size >= 4 && Marshal.ReadInt32(d.Data) is not 0 and var reason ? reason : -1);
    }

    private static void Check(int code, string what)
    {
        if (code == 0) return;
        throw new WifiException(code == 5
            ? "Windows blocks Wi-Fi scanning. Turn on Location and allow desktop apps to use it."
            : $"Could not {what}: {new System.ComponentModel.Win32Exception(code).Message} (Windows error {code})", code);
    }

    public IReadOnlyList<Scanner> GetScanners()
    {
        Check(WlanEnumInterfaces(_handle, 0, out var p), "list the Wi-Fi cards");
        try
        {
            var count = Marshal.ReadInt32(p);
            var list = new List<Scanner>();
            for (int i = 0; i < count; i++)
            {
                var at = p + 8 + i * 532;
                var id = Marshal.PtrToStructure<Guid>(at);
                list.Add(new(this, id, Marshal.PtrToStringUni(at + 16, 256).Split('\0')[0]));
            }
            // Two identical cards would otherwise be indistinguishable in the data.
            foreach (var g in list.GroupBy(s => s.Name).Where(g => g.Count() > 1))
                foreach (var s in g) s.Name += " " + s.Id.ToString()[..4];
            return list;
        }
        finally { WlanFreeMemory(p); }
    }

    public sealed class Scanner(NativeWifi owner, Guid id, string name) : IWifiScanner
    {
        private readonly FreshnessFilter _fresh = new();
        public Guid Id { get; } = id;
        public string Name { get; internal set; } = name;

        public async Task<AdapterScan> ScanAsync(CancellationToken ct)
        {
            var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            owner._waiting[Id] = done;
            var start = DateTimeOffset.Now;
            var failure = 0;
            try
            {
                lock (owner._lock)
                {
                    ObjectDisposedException.ThrowIf(owner._closed, owner);
                    Check(WlanScan(owner._handle, Id, 0, 0, 0), "start a scan");
                }
                // Some USB drivers never report completion; after 8 s use whatever fresh results there are.
                try
                {
                    failure = await done.Task.WaitAsync(TimeSpan.FromSeconds(8), ct);
                }
                catch (TimeoutException) { }
            }
            finally { owner._waiting.TryRemove(new(Id, done)); }
            var end = DateTimeOffset.Now;
            // The middle of the scan is the best single moment to tie to a position.
            var readings = await Task.Run(() => Read(start), ct);
            // A scan reported as failed can still have received beacons, for example when Windows scanned at the same time.
            if (failure != 0 && readings.Count == 0) throw new WifiException($"The card could not finish the scan (reason {failure}).", -1);
            return new AdapterScan { Adapter = Name, Time = start + (end - start) / 2, Readings = readings };
        }

        private unsafe List<BssReading> Read(DateTimeOffset start)
        {
            IntPtr p;
            lock (owner._lock)
            {
                ObjectDisposedException.ThrowIf(owner._closed, owner);
                Check(WlanGetNetworkBssList(owner._handle, Id, 0, 3, false, 0, out p), "read the scan results");
            }
            try
            {
                long total = Marshal.ReadInt32(p);
                int count = Marshal.ReadInt32(p, 4);
                var now = DateTimeOffset.Now;
                var best = new Dictionary<string, (ulong Time, BssReading Reading)>();
                for (int i = 0; i < count; i++)
                {
                    long offset = 8 + (long)i * 360;
                    if (offset + 360 > total) break;
                    var e = (BssEntry*)(p + (nint)offset);
                    var mac = string.Join(":", new ReadOnlySpan<byte>(e->Bssid, 6).ToArray().Select(b => b.ToString("x2")));
                    if (!_fresh.IsFresh(mac, e->HostTimestamp, start, now)) continue;
                    if (best.TryGetValue(mac, out var old) && old.Time >= e->HostTimestamp) continue;
                    var ies = offset + e->IeOffset + e->IeSize <= total ? new ReadOnlySpan<byte>((byte*)e + e->IeOffset, (int)e->IeSize) : default;
                    best[mac] = (e->HostTimestamp, BeaconParser.Parse(mac, new ReadOnlySpan<byte>(e->Ssid, (int)Math.Min(32, e->SsidLength)),
                        e->Rssi, (int)(e->FrequencyKhz / 1000), (e->Capability & 0x10) != 0, ies));
                }
                return [.. best.Values.Select(v => v.Reading).OrderByDescending(r => r.Rssi)];
            }
            finally { WlanFreeMemory(p); }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_closed) return;
            _closed = true;
        }
        // Closing also ends the callback; it must run outside the lock because it waits for running callbacks.
        WlanCloseHandle(_handle, 0);
        GC.KeepAlive(_callback);
    }
}
