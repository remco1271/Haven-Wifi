# Haven Wi-Fi

Windows program (C#, WPF) to map and improve the Wi-Fi of Stichting Jachthaven 't Huizerhoofd, Huizen.
It scans with two Wi-Fi cards at once, places every signal on an offline map using a u-blox M8030 GPS,
and suggests a channel and power setting for each Wi-Fi station.

Networks to improve: `JHmedewerker` and `JHHuizen` (Wi-Fi 6, WPA3).

## Start

1. Run `publish.ps1`, then copy `publish\HavenWifi.exe` to the survey laptop. Nothing else needs installing there.
2. On that laptop, open **Settings > Privacy & security > Location** and switch on **Location services** and
   **Let desktop apps access your location**. Windows 11 blocks Wi-Fi scanning without this.
3. Plug in the Alfa and the GPS, and start the program.

To try it without hardware, run `HavenWifi.exe --demo`. Demo data is simulated and kept apart from real surveys.

## Documentation

- [Field guide](docs/field-guide.md): doing the survey and applying the plan
- [Technical notes](docs/technical.md): how it works, file formats, planning method, limits

## Development

```
dotnet test tests/HavenWifi.Tests
dotnet run --project src/HavenWifi.App -- --demo
```

| Folder | Contents |
|---|---|
| `src/HavenWifi.Core` | GPS and beacon decoding, storage, signal map, planner, report, simulator. No user interface |
| `src/HavenWifi.App` | WPF program, Windows Wi-Fi API, serial GPS |
| `tests` | Automated tests |
| `assets` | Offline map and aerial photo |
| `tools` | Python scripts that made the offline map; only needed to refresh it |

## Status

Tested with automated tests and with the simulator. **Not yet tested:** a real Wi-Fi scan with the Intel and Alfa
cards, and the real GPS. Do a five-minute trial on the laptop before the full survey.

## Map sources

- Map: © OpenStreetMap contributors, ODbL
- Aerial photo: PDOK / Beeldmateriaal Nederland, CC BY 4.0
- App icon: [Wi-Fi icon by Icons8](https://icons8.com)
