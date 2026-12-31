# Field guide

## Before you go

- Charge the laptop and set Windows to stay awake with the lid open. While recording, the program prevents sleep by itself.
- Check that both cards appear under **Wi-Fi cards** and show a number of networks after each scan.
- Put the GPS where it sees the sky. The first position can take a few minutes.
- Ask the network administrator to **leave channels and power alone during the survey**. Ideally switch automatic
  channel selection off first; otherwise the measurements describe a network that keeps changing.
- Survey on a normal busy day if possible. Boats, masts and guests all affect Wi-Fi.

## Survey

1. **Mark the stations.** Stand next to each access point and press **Add Wi-Fi station here** (F6). When the signal is
   strong enough, its BSSIDs are ticked for you; check them. Tick **Outdoors** correctly, because it decides which
   channels are allowed. If the GPS cannot be used there, right-click the spot on the map instead.
2. **Walk.** Press **Start recording** (F8) and walk every jetty to the end and back at a slow pace, then the quay and the
   yard. Every scan is saved with its position. Coloured areas appear where you have measured.
3. **Measure problem spots.** Where people complain, stand still and press **Measure here** (F5). It takes three scans with
   each card. Without GPS, right-click the map and choose **Measure here**.
4. Go on until most of the harbour is coloured, including the yard. The plan shows how much is measured; below 60% the plan is only a first guess.

Everything is saved at once, so an empty battery costs at most the last measurement.

## Look something up on the map

- **Station:** click its symbol or name. The **Details** tab on the right shows its channels per band, how busy they are, the
  suggested channel and power (once there is a plan), its signal and its networks.
- **Measurement:** click a dot. The measurements at that spot turn yellow and are listed in **Details**; click one in the list to
  open it. It shows the time, position, and every network heard there.

Click an empty spot to clear the selection. Zoom in if many dots lie close together.

## Make the plan

Press **Make channel plan**. The program saves a folder `plan <date> <time>` inside the survey, with:

| File | Contents |
|---|---|
| `report.md` | Settings per station, problems found, weak areas |
| `channels-suggested-*.png` | Map with the suggested channel per station |
| `channels-now-*.png`, `signal-*.png` | The present situation |
| `plan.json`, `networks.csv`, `measurements.csv` | All details for further analysis |

Surveys are in `Documents\HavenWifi`. **Files** opens the folder. To have Claude look at the results, copy the whole
survey folder into `surveys\` in this project. Git ignores that folder, because it contains neighbours' network names.

## Apply the plan

1. Write down or export the current settings of the access points.
2. Set channel and width as listed, and switch automatic channel selection off.
3. Lower power only where the plan says so. The value is relative to the setting during the survey.
4. Outdoor stations use 5 GHz channels 100 and up. They are silent for about a minute after a change (radar check).
5. Start a new survey, keep the stations, walk the same route, and compare. The plan is a calculation; the second walk is
   the proof.

## Does lower power help?

Sometimes. It helps where stations on the same channel hear each other, or where devices cling to a station that is far
away. It does not help where there is too little signal: there you need a station nearer by. Phones transmit much
weaker than a station, so a very loud station can be received by a phone that it cannot hear back.

## Problems

| Problem | Solution |
|---|---|
| "Windows blocks Wi-Fi scanning" | Switch on Location, see the README. Then press **Refresh** next to Wi-Fi cards |
| A card says "Busy, trying again" | Normal now and then: the program gives that card more rest between scans |
| A card says "Keeps failing" | Switch Wi-Fi off and on in Windows, then press **Refresh**. If it stays, look in `Documents\HavenWifi\wifi-log.txt` for the error code |
| Alfa is not listed | Install the driver for its chip from Alfa, plug it in again, press **Refresh** |
| "No GPS found" | Look in Device Manager. Windows may install the M8030 as a *sensor* ("u-blox GNSS Location Sensor") without a COM port. Choose Update driver > Browse my computer > Let me pick > **USB Serial Device** |
| GPS port is in use | Close u-center or other GPS software |
| "Not saving: GPS too inaccurate" | Move away from buildings and masts, and wait |
| An own network is missing | A hidden network appears as "(hidden)". Link its BSSID in the station window |
