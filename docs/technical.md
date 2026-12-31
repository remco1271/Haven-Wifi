# Technical notes

## Scanning

- Uses the Windows Native Wifi API (`wlanapi.dll`): `WlanScan`, wait for the completion message, then
  `WlanGetNetworkBssList`. Each card scans in its own loop, so two cards give about twice as many samples.
- Windows also returns networks remembered from earlier scans. `FreshnessFilter` drops them, using the time at which the
  beacon was received. While walking, old results would land in the wrong place.
- Cards need different pauses between scans. `ScanPacer` doubles the pause when a scan is refused or brings nothing new, and
  slowly shortens it when scans succeed. Refusals are written to `Documents\HavenWifi\wifi-log.txt`.
- `BeaconParser` reads channel width, Wi-Fi generation, security, channel load, client count, basic rates and 802.11k/v/r from
  the beacon itself.
- The Alfa AC1200 is Wi-Fi 5. It receives the beacons of Wi-Fi 6 stations normally, so it is fine for mapping.

## Position

- NMEA over a COM port. Port and speed are found automatically, u-blox devices (USB vendor 1546) first.
- A scan is placed at its middle moment, interpolated between GPS fixes. No fix within 3 s, or HDOP above 5: nothing is saved.
- **Measure here** averages the position during the scans; **Add Wi-Fi station here** averages the last 10 s.
- Expect 2 to 5 m accuracy.

## Files of a survey

- `survey.json`: name, networks to improve (`targetSsids`), stations with position and BSSIDs. Edit `targetSsids` here if a name changes.
- `measurements.jsonl`: one measurement per line, only ever appended. `{"m":{...}}` adds one, `{"delete":"id"}` removes one.
  A damaged line is skipped when opening.

## Signal map

1. Measurements are grouped into 4 m spots and averaged.
2. The cards differ in sensitivity. Where both heard the same BSSID at the same spot, the median difference is used to shift the
   USB card to the level of the built-in card, which is closer to what phones receive.
3. Between spots, the signal is interpolated by distance (up to 25 m). Areas more than 20 m from a measurement stay empty.
   "Not heard" counts as -95 dBm.

## Planning method

**Channels allowed**

| | Used by the planner |
|---|---|
| 2.4 GHz | 1, 6, 11, always 20 MHz |
| 5 GHz outdoors | 100-116 and 132-140 |
| 5 GHz indoors | also 36-64 |

EU rules (Decision (EU) 2022/179, amended by 2022/2307) do not allow 5150-5350 MHz (channels 36-64) on fixed outdoor equipment.
Channels 120-128 are avoided because of weather radar: they need a 10-minute silent check. Verify the rules with the
[official text](https://eur-lex.europa.eu/eli/dec_impl/2022/179/2022-11-25/eng) before changing this.

**Channel choice.** For every place, the strongest own station is the one that serves it. Every other transmitter that is audible
there on an overlapping channel counts as disturbance, more so when it is stronger or its channel is busier. Neighbours are
fixed; own channels are chosen to make the total as low as possible (local search from 300 starting points, fixed seed, so the
same data gives the same plan). 40 MHz is used on 5 GHz only if that costs almost nothing extra compared with 20 MHz.

**Power.** Lowered in steps of 3 dB, at most 9 dB, only if disturbance or crowding goes down and no more than 1% of the measured
area falls below -67 dBm.

**Access points that are not marked** are recognised by their related BSSIDs, and their position is estimated. Stations marked
but never heard get a channel based on distance.

## Limits

- Beacons show signal strength, not real speed. Interference that is not Wi-Fi (radar, microwave ovens, cameras) is only visible
  indirectly, through the channel load.
- The internet connection and the cabling or wireless links between stations are not measured, and can also be the cause of
  slow Wi-Fi.
- The grouping of BSSIDs is a guess based on how manufacturers number them. Marking stations by hand is more reliable.
- 6 GHz networks are listed but not planned.

## Offline map

`tools/build_map.py` gets the OpenStreetMap data and `tools/fetch_photo.py` the aerial photo. The survey area in
`tools/survey-area.json` was traced from the harbour's own sketch and fitted to 17 jetty ends, typically within about 3 m.
