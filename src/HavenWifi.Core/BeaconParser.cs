using System.Buffers.Binary;
using System.Text;

namespace HavenWifi.Core;

/// <summary>Decodes the 802.11 information elements that Windows returns with every BSSID.
/// The bytes come from the air, so every length is checked and malformed elements are skipped.</summary>
public static class BeaconParser
{
    public static BssReading Parse(string bssid, ReadOnlySpan<byte> ssid, int rssi, int freqMhz, bool privacy, ReadOnlySpan<byte> ies)
    {
        var band = Channels.BandOf(freqMhz);
        int channel = Channels.FromFrequency(freqMhz), width = 20, center = freqMhz;
        int generation = 0;
        int? util = null, clients = null, power = null;
        double? minBasic = null;
        bool k = false, v = false, r = false, wpa1 = false;
        string? rsn = null;

        while (ies.Length >= 2 && ies.Length >= 2 + ies[1])
        {
            int id = ies[0];
            var d = ies.Slice(2, ies[1]);
            ies = ies[(2 + ies[1])..];
            switch (id)
            {
                case 1 or 50:
                    foreach (var rate in d)
                        // 0x80 marks a basic rate; 0xFB and up are "membership selectors", not rates.
                        if ((rate & 0x80) != 0 && (rate & 0x7F) < 0x7A)
                            minBasic = Math.Min(minBasic ?? 999, (rate & 0x7F) / 2.0);
                    break;
                case 11 when d.Length >= 5:
                    clients = BinaryPrimitives.ReadUInt16LittleEndian(d);
                    util = (int)Math.Round(d[2] / 2.55);
                    break;
                case 35 when d.Length >= 1:
                    if ((sbyte)d[0] is > 0 and <= 36) power = (sbyte)d[0];
                    break;
                case 45: generation = Math.Max(generation, 4); break;
                case 48: rsn = ParseRsn(d); break;
                case 54: r = true; break;
                case 61 when d.Length >= 2 && band != Band.GHz6 && width < 80:
                    if ((d[1] & 4) != 0 && (d[1] & 3) is 1 or 3)
                    {
                        width = 40;
                        center = freqMhz + ((d[1] & 3) == 1 ? 10 : -10);
                    }
                    break;
                case 70: k = true; break;
                case 127 when d.Length >= 3: v = (d[2] & 0x08) != 0; break;
                case 191 when band == Band.GHz5: generation = Math.Max(generation, 5); break;
                case 192 when d.Length >= 3 && band == Band.GHz5:
                    if (d[0] is 1 or 2 or 3 && d[1] > 0) (width, center) = Wide(d[0], d[1], d[2], Band.GHz5);
                    break;
                case 221 when d.Length >= 4 && d[0] == 0 && d[1] == 0x50 && d[2] == 0xF2 && d[3] == 1: wpa1 = true; break;
                case 255 when d.Length >= 1:
                    if (d[0] == 35) generation = Math.Max(generation, 6);
                    if (d[0] == 108) generation = Math.Max(generation, 7);
                    if (d[0] == 36 && band == Band.GHz6) ParseHe6(d[1..], ref width, ref center);
                    break;
            }
        }

        return new BssReading
        {
            Bssid = bssid, Ssid = DecodeSsid(ssid), Rssi = rssi, FreqMhz = freqMhz, Channel = channel,
            WidthMhz = width, CenterMhz = center,
            Standard = generation == 0 ? "legacy" : $"Wi-Fi {generation}",
            Security = rsn is not null ? (wpa1 ? "WPA/" + rsn : rsn) : wpa1 ? "WPA" : privacy ? "WEP" : "Open",
            Utilization = util, Clients = clients, TxPowerDbm = power, MinBasicRate = minBasic,
            Roaming = (k ? "k" : "") + (v ? "v" : "") + (r ? "r" : "")
        };
    }

    private static string DecodeSsid(ReadOnlySpan<byte> ssid)
    {
        var s = Encoding.UTF8.GetString(ssid).Trim('\0');
        return new string([.. s.Select(c => char.IsControl(c) ? '?' : c)]);
    }

    private static (int, int) Wide(int mode, int seg0, int seg1, Band band)
    {
        int f0 = Channels.ToFrequency(band, seg0);
        if (mode == 1 && Math.Abs(seg1 - seg0) == 8 && seg1 > 0) return (160, Channels.ToFrequency(band, seg1));
        return (mode == 2 ? 160 : 80, f0);
    }

    private static void ParseHe6(ReadOnlySpan<byte> d, ref int width, ref int center)
    {
        if (d.Length < 6) return;
        int flags = d[0] | d[1] << 8 | d[2] << 16;
        var at = 6 + ((flags & 1 << 14) != 0 ? 3 : 0) + ((flags & 1 << 15) != 0 ? 1 : 0);
        if ((flags & 1 << 17) == 0 || d.Length < at + 5) return;
        width = 20 << (d[at + 1] & 3);
        var seg = width == 160 && d[at + 3] > 0 ? d[at + 3] : d[at + 2];
        center = Channels.ToFrequency(Band.GHz6, seg);
    }

    private static string ParseRsn(ReadOnlySpan<byte> d)
    {
        bool psk = false, sae = false, ent = false, owe = false;
        if (d.Length >= 8)
        {
            int pairwise = BinaryPrimitives.ReadUInt16LittleEndian(d[6..]);
            int at = 8 + 4 * pairwise;
            if (d.Length >= at + 2)
            {
                int n = BinaryPrimitives.ReadUInt16LittleEndian(d[at..]);
                for (at += 2; n-- > 0 && d.Length >= at + 4; at += 4)
                {
                    if (d[at] != 0 || d[at + 1] != 0x0F || d[at + 2] != 0xAC) continue;
                    switch (d[at + 3])
                    {
                        case 1 or 3 or 5 or 11 or 12 or 13: ent = true; break;
                        case 2 or 4 or 6: psk = true; break;
                        case 8 or 9 or 24 or 25: sae = true; break;
                        case 18: owe = true; break;
                    }
                }
            }
        }
        return ent ? "Enterprise" : sae ? psk ? "WPA2/WPA3" : "WPA3" : owe ? "OWE" : "WPA2";
    }
}
