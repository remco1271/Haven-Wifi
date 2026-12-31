using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HavenWifi.App.Hardware;
using HavenWifi.Core;

namespace HavenWifi.App;

/// <summary>Things the view model needs from the window.</summary>
public interface IUi
{
    /// <summary>Edits the station in place; true when saved.</summary>
    bool EditStation(Station s, IReadOnlyList<BssidChoice> choices, string hint, bool isNew);
    bool Confirm(string question, string title);
    void Error(string message);
    string? PickSurveyFolder(string start);
    string? AskText(string title, string label, string value);
}

public sealed partial class BssidChoice : ObservableObject
{
    [ObservableProperty] private bool _selected;
    public required string Bssid { get; init; }
    public required string Text { get; init; }
    public string? UsedBy { get; init; }
}

public sealed partial class CardViewModel(IWifiScanner scanner) : ObservableObject
{
    public IWifiScanner Scanner { get; } = scanner;
    public string Name => Scanner.Name;
    public SemaphoreSlim Lock { get; } = new(1, 1);
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private string _status = "Waiting for first scan";
    [ObservableProperty] private bool _hasError;
    public AdapterScan? Last { get; set; }
    public ScanPacer Pacer { get; } = new();
    public DateTimeOffset LastEnd { get; set; }
    public (Pt Pos, DateTimeOffset Time)? LastSaved { get; set; }
}

public sealed record NetworkRow(string Ssid, string Bssid, string Band, int Channel, int Width, int Rssi, string Card, string Station, string Security, string Busy, bool IsTarget);
/// <summary>One line in the list of things at the clicked spot. Marker is null for a measurement.</summary>
public sealed record MapHit(string Key, string Title, string Text, MapMarker? Marker);
public sealed record PlanRow(string Station, string Band, string Now, string New, string Power, string Why);
public sealed record Choice<T>(string Text, T Value) { public override string ToString() => Text; }

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private const double MaxHdop = 5;

    private readonly IUi _ui;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly CancellationTokenSource _stop = new();
    private readonly PositionTracker _tracker = new();
    private readonly DispatcherTimer _tick;
    private readonly string _root;
    private readonly Simulator _sim = new();
    private DemoGps? _demoGps;
    private NativeWifi? _wifi;
    private IGpsSource? _gps;
    private SurveyStore _store = null!;
    private PlanResult? _plan;
    private bool _mapDirty = true, _mapBusy, _reloadingChoices;
    private DateTime _lastMap, _lastDetail;
    private MapOverlay _overlay = MapOverlay.Empty;

    public bool Demo { get; }
    public HarbourMap Map { get; }
    public BitmapSource[] Photo { get; }

    public event Action<MapOverlay>? OverlayChanged;
    public event Action<Pt?, double>? GpsMoved;
    /// <summary>Everything selected on the map, and the one that is open.</summary>
    public event Action<IEnumerable<string>, string?>? SelectionChanged;

    public ObservableCollection<CardViewModel> Cards { get; } = [];
    public ObservableCollection<NetworkRow> Networks { get; } = [];
    public ObservableCollection<PlanRow> PlanRows { get; } = [];
    public ObservableCollection<Finding> Findings { get; } = [];
    public ObservableCollection<LegendItem> Legend { get; } = [];
    public ObservableCollection<MapHit> Hits { get; } = [];
    public ObservableCollection<string> GpsPorts { get; } = [];
    public ObservableCollection<Choice<string?>> SsidChoices { get; } = [];
    public ObservableCollection<Choice<string?>> CardChoices { get; } = [];
    public IReadOnlyList<Choice<MapMode>> Modes { get; } =
        [new("Signal strength", MapMode.Signal), new("Channels now", MapMode.ChannelsNow), new("Suggested channels", MapMode.Plan), new("Map only", MapMode.MapOnly)];
    public IReadOnlyList<Choice<Band>> Bands { get; } = [new("2.4 GHz", Core.Band.GHz2_4), new("5 GHz", Core.Band.GHz5)];

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _surveyStats = "";
    [ObservableProperty] private string _gpsStatus = "Starting...";
    [ObservableProperty] private string _gpsDetail = "";
    [ObservableProperty] private bool _gpsGood;
    [ObservableProperty] private string _selectedPort = "Automatic";
    [ObservableProperty] private bool _needsLocation;
    [ObservableProperty] private string _wifiMessage = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RecordText))] private bool _recording;
    [ObservableProperty] private string _recordHint = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(MeasureCommand))] private bool _measuring;
    [ObservableProperty] private double _measureProgress;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(MakePlanCommand))] private bool _planning;
    [ObservableProperty] private string _planSummary = "No plan yet. Walk the jetties while recording, then press Make channel plan.";
    [ObservableProperty] private string? _planFolder;
    [ObservableProperty] private bool _onlyOwn = true;
    [ObservableProperty] private Choice<MapMode> _mode;
    [ObservableProperty] private Choice<Band> _band;
    [ObservableProperty] private Choice<string?>? _ssid;
    [ObservableProperty] private Choice<string?>? _cardFilter;
    [ObservableProperty] private NetworkRow? _selectedNetwork;
    [ObservableProperty] private bool _showSingle;
    [ObservableProperty] private int _tab;
    [ObservableProperty] private MapHit? _selectedHit;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasDetail))] private Details? _detail;
    [ObservableProperty] private string _detailHint = NothingSelected;
    public bool HasDetail => Detail is not null;
    private const string NothingSelected = "Click a station or a measurement (dot) on the map.";

    public string RecordText => Recording ? "Stop recording" : "Start recording";

    public MainViewModel(IUi ui, bool demo, HarbourMap map, BitmapSource[] photo)
    {
        _ui = ui; Demo = demo; Map = map; Photo = photo;
        _mode = Modes[0]; _band = Bands[0];
        _root = demo ? Path.Combine(Path.GetTempPath(), "HavenWifi demo") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "HavenWifi");
        OpenFirstSurvey();
        RefreshPorts();
        StartGps();
        LoadCards();
        _tick = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick(), _dispatcher);
    }

    // ---- surveys ----

    private string LastFile => Path.Combine(_root, "last-survey.txt");

    private void OpenFirstSurvey()
    {
        Directory.CreateDirectory(_root);
        if (!Demo && File.Exists(LastFile) && File.ReadAllText(LastFile).Trim() is var last && File.Exists(Path.Combine(last, "survey.json")))
            try { UseSurvey(SurveyStore.Open(last)); return; }
            catch (Exception e) { _ui.Error($"The last survey could not be opened, so a new one was started.\n{last}\n\n{e.Message}"); }
        CreateSurvey((Demo ? "Demo " : "Survey ") + DateTime.Now.ToString("yyyy-MM-dd HHmm"));
    }

    private void CreateSurvey(string name)
    {
        var safe = string.Concat(name.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c)).TrimEnd('.', ' ');
        if (safe == "") safe = "Survey";
        var folder = Path.Combine(_root, safe);
        for (int i = 2; Directory.Exists(folder); i++) folder = Path.Combine(_root, $"{safe} ({i})");
        UseSurvey(SurveyStore.Create(folder, new() { Name = name.Trim(), Demo = Demo }));
    }

    private void UseSurvey(SurveyStore store)
    {
        _store = store; _plan = null;
        ClearSelection();
        foreach (var c in Cards) c.LastSaved = null;
        PlanRows.Clear(); Findings.Clear(); PlanFolder = null;
        PlanSummary = "No plan yet. Walk the jetties while recording, then press Make channel plan.";
        if (!Demo) File.WriteAllText(LastFile, store.Folder);
        Title = store.Info.Name + (Demo ? "  (DEMO, simulated data)" : "");
        _reloadingChoices = true;
        SsidChoices.Clear();
        SsidChoices.Add(new("Both networks", null));
        foreach (var s in store.Info.TargetSsids) SsidChoices.Add(new(s, s));
        Ssid = SsidChoices[0];
        _reloadingChoices = false;
        if (store.DamagedLines > 0) Message = $"{store.DamagedLines} unreadable line(s) skipped in this survey.";
        DataChanged();
    }

    [RelayCommand]
    private void NewSurvey()
    {
        if (_ui.AskText("New survey", "Name", "Survey " + DateTime.Now.ToString("yyyy-MM-dd HHmm")) is not { } name) return;
        Recording = false;
        // Station positions stay valid between surveys, so the before and after walks can be compared.
        var old = _store.Info.Stations;
        Try(() =>
        {
            CreateSurvey(name);
            if (old.Count > 0 && _ui.Confirm($"Copy the {old.Count} marked station(s) from the previous survey?", "New survey"))
            {
                _store.Info.Stations = [.. old.Select(s => new Station { Id = s.Id, Name = s.Name, Lat = s.Lat, Lon = s.Lon, Outdoor = s.Outdoor, Notes = s.Notes, Bssids = [.. s.Bssids] })];
                _store.SaveInfo();
                DataChanged();
            }
        });
    }

    [RelayCommand]
    private void OpenSurvey()
    {
        if (_ui.PickSurveyFolder(_root) is not { } folder) return;
        if (!File.Exists(Path.Combine(folder, "survey.json"))) { _ui.Error("This folder has no survey.json. Choose the folder of one survey."); return; }
        Recording = false;
        Try(() =>
        {
            var store = SurveyStore.Open(folder);
            if (store.Info.Demo != Demo) { _ui.Error("Demo surveys and real surveys are kept apart. This one belongs to the other mode."); return; }
            UseSurvey(store);
        });
    }

    [RelayCommand]
    private void OpenFolder() => Process.Start(new ProcessStartInfo(PlanFolder ?? _store.Folder) { UseShellExecute = true });

    private void DataChanged()
    {
        var all = _store.Measurements;
        var points = all.Count(m => m.Kind == "point");
        SurveyStats = $"{all.Count} measurements ({points} by button), {_store.Info.Stations.Count} stations";
        _mapDirty = true;
    }

    private bool Try(Action a)
    {
        try { a(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            Recording = false;
            _ui.Error("Saving or opening failed: " + e.Message);
            return false;
        }
    }

    // ---- GPS ----

    [RelayCommand]
    private void RefreshPorts()
    {
        var keep = SelectedPort;
        _reloadingChoices = true;
        GpsPorts.Clear();
        GpsPorts.Add("Automatic");
        if (!Demo) foreach (var p in SerialGps.Ports()) GpsPorts.Add(p);
        SelectedPort = GpsPorts.Contains(keep) ? keep : "Automatic";
        _reloadingChoices = false;
    }

    partial void OnSelectedPortChanged(string value) { if (!_reloadingChoices && value is not null) StartGps(); }

    private void StartGps()
    {
        _gps?.Dispose();
        _tracker.Clear();
        IGpsSource gps = Demo ? _demoGps = new DemoGps(_sim) : new SerialGps(SelectedPort == "Automatic" ? null : SelectedPort);
        _gps = gps;
        gps.StatusChanged += s => _dispatcher.BeginInvoke(() => { if (_gps == gps) GpsStatus = s; });
        gps.FixReceived += f =>
        {
            if (_gps != gps) return;
            _tracker.Add(f);
            _dispatcher.BeginInvoke(() => { if (_gps == gps) ShowFix(f); });
        };
        gps.Start();
    }

    private void ShowFix(GpsFix f)
    {
        GpsGood = f.IsValid && f.Hdop <= MaxHdop;
        GpsDetail = !f.IsValid ? $"Waiting for satellites ({f.Satellites} in use). Needs open sky."
            : FormattableString.Invariant($"{f.Lat:0.000000}, {f.Lon:0.000000}") + $"\n{f.Satellites} satellites, about {Accuracy(f):0} m accurate" + (GpsGood ? "" : ". Too inaccurate to record.");
        GpsMoved?.Invoke(f.IsValid ? Map.Projection.ToLocal(f.Lat, f.Lon) : null, f.IsValid ? Accuracy(f) : 0);
    }

    /// <summary>Rough accuracy: receiver error of about 2.5 m times the satellite geometry factor.</summary>
    private static double Accuracy(GpsFix f) => Math.Max(2, 2.5 * f.Hdop);

    private void Tick()
    {
        if (_tracker.Latest is { } f && DateTimeOffset.Now - f.Time > TimeSpan.FromSeconds(4))
        {
            GpsGood = false;
            GpsDetail = "No position for " + (int)(DateTimeOffset.Now - f.Time).TotalSeconds + " s";
            GpsMoved?.Invoke(null, 0);
        }
        // The signal of an open station changes with every scan.
        if (Tab == DetailsTab && SelectedHit?.Marker is not null && DateTime.UtcNow - _lastDetail > TimeSpan.FromSeconds(3)) ShowDetail();
        // Redrawing the colours for every scan would be wasteful while walking.
        if (_mapDirty && !_mapBusy && DateTime.UtcNow - _lastMap > TimeSpan.FromSeconds(Recording ? 4 : .5)) _ = RefreshMapAsync();
    }

    // ---- Wi-Fi ----

    [RelayCommand]
    private void LoadCards()
    {
        foreach (var c in Cards) c.Enabled = false;
        Cards.Clear();
        NeedsLocation = false; WifiMessage = "";
        try
        {
            IReadOnlyList<IWifiScanner> scanners;
            if (Demo) scanners = [new DemoScanner("Demo internal card", 0, _sim, _demoGps!), new DemoScanner("Demo USB card", -5, _sim, _demoGps!)];
            else
            {
                _wifi?.Dispose();
                _wifi = null;
                _wifi = new NativeWifi();
                scanners = _wifi.GetScanners();
            }
            foreach (var s in scanners) Cards.Add(new(s));
            if (Cards.Count == 0) WifiMessage = "No Wi-Fi card found.";
            else if (Cards.Count == 1) WifiMessage = "Only one Wi-Fi card found. Plug in the Alfa and press Refresh.";
        }
        catch (Exception e) when (e is WifiException or DllNotFoundException) { WifiMessage = e.Message; }

        _reloadingChoices = true;
        CardChoices.Clear();
        CardChoices.Add(new("Both cards", null));
        foreach (var c in Cards) CardChoices.Add(new(c.Name, c.Name));
        CardFilter = CardChoices[0];
        _reloadingChoices = false;
        foreach (var c in Cards) _ = ScanLoopAsync(c);
    }

    private async Task ScanLoopAsync(CardViewModel card)
    {
        while (!_stop.IsCancellationRequested && Cards.Contains(card))
        {
            if (!card.Enabled) { card.Status = "Off"; await Pause(500); continue; }
            if (await ScanOnceAsync(card) is { } scan && Recording && !Measuring) SaveWalk(card, scan);
            await Pause(NeedsLocation ? 3000 : Recording ? 20 : 1500);
        }
    }

    private async Task Pause(int ms) { try { await Task.Delay(ms, _stop.Token); } catch (OperationCanceledException) { } }

    private async Task<AdapterScan?> ScanOnceAsync(CardViewModel card)
    {
        try { await card.Lock.WaitAsync(_stop.Token); } catch (OperationCanceledException) { return null; }
        try
        {
            // Rest the card as long as it needs, also between the scans of one measurement.
            var rest = card.LastEnd + card.Pacer.Pause - DateTimeOffset.Now;
            if (rest > TimeSpan.Zero) await Task.Delay(rest, _stop.Token);
            var watch = Stopwatch.StartNew();
            var scan = await card.Scanner.ScanAsync(_stop.Token);
            if (!Cards.Contains(card)) return null;
            card.Last = scan;
            var own = scan.Readings.Count(r => _store.Info.TargetSsids.Contains(r.Ssid));
            // Nothing at all usually means that the card skipped the scan and only had old results.
            if (scan.Readings.Count == 0) { ScanFailed(card, "no new results"); return null; }
            card.Pacer.Succeeded();
            card.HasError = false;
            card.Status = $"{scan.Readings.Count} networks, {own} own ({watch.Elapsed.TotalSeconds:0.0} s)";
            NeedsLocation = false;
            ShowNetworks();
            return scan;
        }
        catch (OperationCanceledException) { return null; }
        catch (ObjectDisposedException) { return null; }
        catch (WifiException e)
        {
            if (!e.NeedsLocationPermission) { ScanFailed(card, e.Message); return null; }
            card.HasError = true;
            card.Status = "Blocked by Windows";
            NeedsLocation = true; WifiMessage = e.Message;
            return null;
        }
        finally { card.LastEnd = DateTimeOffset.Now; card.Lock.Release(); }
    }

    /// <summary>A single refused scan is normal. Slow down, try again, and only report it when it keeps happening.</summary>
    private void ScanFailed(CardViewModel card, string reason)
    {
        card.Pacer.Failed();
        card.HasError = card.Pacer.FailuresInARow >= 5;
        card.Status = card.HasError ? $"Keeps failing: {reason}" : $"Busy, trying again in {card.Pacer.Pause.TotalSeconds:0.0} s";
        try
        {
            var log = new FileInfo(Path.Combine(_root, "wifi-log.txt"));
            if (log.Exists && log.Length > 500_000) log.Delete();
            File.AppendAllText(log.FullName, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {card.Name}  {reason}  recording={Recording} measuring={Measuring} failures={card.Pacer.FailuresInARow} next pause={card.Pacer.Pause.TotalSeconds:0.0}s{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the log must never stop a survey
    }

    private void SaveWalk(CardViewModel card, AdapterScan scan)
    {
        if (_tracker.At(scan.Time) is not { } fix) { RecordHint = "Not saving: no GPS position."; return; }
        if (fix.Hdop > MaxHdop) { RecordHint = "Not saving: GPS too inaccurate."; return; }
        var pos = Map.Projection.ToLocal(fix.Lat, fix.Lon);
        if (card.LastSaved is { } l && l.Pos.DistanceTo(pos) < 2 && scan.Time - l.Time < TimeSpan.FromSeconds(20)) { RecordHint = "Standing still. Walk on to record more."; return; }
        if (!Try(() => _store.Add(new Measurement { Time = scan.Time, Lat = fix.Lat, Lon = fix.Lon, Hdop = fix.Hdop, Kind = "walk", Scans = [scan] }))) return;
        card.LastSaved = (pos, scan.Time);
        RecordHint = fix.SpeedMps > 2.5 && !Demo ? "Recording. Slow down: walking pace gives the best map." : "Recording";
        DataChanged();
    }

    private string StationOf(string bssid) => _store.Info.Stations.FirstOrDefault(s => s.Bssids.Contains(bssid))?.Name ?? "";

    private void ShowNetworks()
    {
        var keep = SelectedNetwork?.Bssid;
        var rows = Cards.Where(c => c.Enabled && c.Last is not null).SelectMany(c => c.Last!.Readings.Select(r => (Card: c.Name, R: r)))
            .GroupBy(x => x.R.Bssid).Select(g => g.MaxBy(x => x.R.Rssi))
            .Select(x => new NetworkRow(x.R.Ssid == "" ? "(hidden)" : x.R.Ssid, x.R.Bssid, x.R.Band == Core.Band.GHz2_4 ? "2.4" : x.R.Band == Core.Band.GHz5 ? "5" : "6", x.R.Channel, x.R.WidthMhz, x.R.Rssi, x.Card,
                StationOf(x.R.Bssid), x.R.Security, x.R.Utilization is { } u ? u + "%" : "", _store.Info.TargetSsids.Contains(x.R.Ssid)))
            .Where(r => !OnlyOwn || r.IsTarget || r.Station != "").OrderByDescending(r => r.Rssi).ToList();
        // A network chosen for display must stay chosen when it drops out of one scan.
        if (keep is not null && ShowSingle && rows.All(r => r.Bssid != keep)) rows.Add(SelectedNetwork!);
        _reloadingChoices = true;
        Networks.Clear();
        foreach (var r in rows) Networks.Add(r);
        SelectedNetwork = keep is null ? null : Networks.FirstOrDefault(r => r.Bssid == keep);
        _reloadingChoices = false;
    }

    partial void OnOnlyOwnChanged(bool value) => ShowNetworks();

    [RelayCommand] private static void OpenLocationSettings() => Process.Start(new ProcessStartInfo("ms-settings:privacy-location") { UseShellExecute = true });

    // ---- recording and measuring ----

    [RelayCommand]
    private void ToggleRecording() { Recording = !Recording; RecordHint = Recording ? "Waiting for the next scan..." : ""; }

    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    partial void OnRecordingChanged(bool value)
    {
        SetThreadExecutionState(value ? 0x80000003 : 0x80000000); // keep laptop and screen awake while walking
        if (!value) RecordHint = "";
    }

    private bool CanMeasure() => !Measuring;
    [RelayCommand(CanExecute = nameof(CanMeasure))]
    private Task Measure() => MeasureAtAsync(null);

    /// <summary>Three scans with every card at one spot, saved as one precise measurement.</summary>
    public async Task MeasureAtAsync(Pt? manual)
    {
        if (Measuring) return;
        var cards = Cards.Where(c => c.Enabled).ToList();
        if (cards.Count == 0) { Message = "No Wi-Fi card is switched on."; return; }
        if (manual is null && !GpsGood) { Message = "No good GPS position. Wait, or right-click the map and choose Measure here."; return; }
        Measuring = true; MeasureProgress = 0;
        Message = "Measuring. Stand still...";
        var store = _store;
        try
        {
            var start = DateTimeOffset.Now;
            var scans = new List<AdapterScan>();
            await Task.WhenAll(cards.Select(async c =>
            {
                for (int good = 0, tries = 0; good < 3 && tries < 6 && !_stop.IsCancellationRequested; tries++)
                {
                    if (await ScanOnceAsync(c) is not { } s) continue;
                    scans.Add(s); good++;
                    MeasureProgress += 100.0 / (3 * cards.Count);
                }
            }));
            if (_stop.IsCancellationRequested) return;
            if (store != _store) { Message = "Measurement dropped: another survey was opened."; return; }
            if (scans.Count == 0) { Message = "Nothing saved: no scan succeeded. See the Wi-Fi card status."; return; }
            double lat, lon; double? hdop = null; var warn = "";
            if (manual is { } p) (lat, lon) = Map.Projection.ToGeo(p);
            else
            {
                if (_tracker.Average(start) is not { } avg) { Message = "Nothing saved: GPS position lost while measuring."; return; }
                (lat, lon, hdop) = (avg.Lat, avg.Lon, avg.Hdop);
                if (avg.SpreadM > 8) warn = $" The position moved {avg.SpreadM:0} m, so stand still next time.";
            }
            if (!Try(() => _store.Add(new Measurement { Time = start, Lat = lat, Lon = lon, Hdop = hdop, Kind = "point", PositionSource = manual is null ? "gps" : "manual", Scans = scans }))) return;
            var best = scans.SelectMany(s => s.Readings).Where(r => _store.Info.TargetSsids.Contains(r.Ssid)).MaxBy(r => r.Rssi);
            Message = (best is null ? "Saved. No own network heard here." : $"Saved. Best: {best.Ssid}, channel {best.Channel}, {best.Rssi} dBm.") + warn;
            DataChanged();
        }
        finally { Measuring = false; }
    }

    [RelayCommand]
    private void UndoLast()
    {
        var last = _store.Measurements.LastOrDefault();
        if (last is null) { Message = "There is nothing to undo."; return; }
        if (!_ui.Confirm($"Remove the last measurement, made at {last.Time:HH:mm:ss}?", "Undo")) return;
        if (Try(() => _store.Delete(last.Id))) { Message = "Last measurement removed."; DataChanged(); }
    }

    // ---- stations ----

    [RelayCommand]
    private void AddStation()
    {
        if (_tracker.Average(DateTimeOffset.Now.AddSeconds(-10)) is not { } avg) { Message = "No GPS position. Right-click the map to add a station by hand."; return; }
        AddStationAt(avg.Lat, avg.Lon, atGps: true);
    }

    public void AddStationAt(Pt p) { var (lat, lon) = Map.Projection.ToGeo(p); AddStationAt(lat, lon, atGps: false); }

    private void AddStationAt(double lat, double lon, bool atGps)
    {
        var s = new Station { Name = $"Station {_store.Info.Stations.Count + 1}", Lat = lat, Lon = lon };
        var live = Live();
        // Only right beside a station does the strongest signal tell which one it is.
        var best = atGps ? live.Values.Where(r => _store.Info.TargetSsids.Contains(r.Ssid) && StationOf(r.Bssid) == "").MaxBy(r => r.Rssi) : null;
        var hint = "Tick the BSSIDs that this station transmits. They are often printed on its label.";
        if (best is { Rssi: >= -60 })
        {
            s.Bssids.Add(best.Bssid);
            for (var added = true; added;)
            {
                added = false;
                foreach (var r in live.Values.Where(r => !s.Bssids.Contains(r.Bssid) && StationOf(r.Bssid) == "" && RadioGrouping.CanJoin(s.Bssids, r, live)).ToList())
                { s.Bssids.Add(r.Bssid); added = true; break; }
            }
            hint = $"The strongest signal here ({best.Rssi} dBm) and its related addresses are ticked. Check them.";
        }
        else if (atGps) hint = "No strong own signal here, so nothing is ticked. Are you right next to the station?";
        if (!_ui.EditStation(s, ChoicesFor(s), hint, true)) return;
        _store.Info.Stations.Add(s);
        StationsChanged($"{s.Name} added.");
    }

    private Dictionary<string, BssReading> Live()
    {
        var d = Cards.Where(c => c.Enabled && c.Last is not null && DateTimeOffset.Now - c.Last.Time < TimeSpan.FromSeconds(20)).SelectMany(c => c.Last!.Readings)
            .GroupBy(r => r.Bssid).ToDictionary(g => g.Key, g => g.MaxBy(r => r.Rssi)!);
        return d;
    }

    private List<BssidChoice> ChoicesFor(Station s)
    {
        var live = Live();
        var known = Planner.Latest(_store.Measurements);
        return [.. live.Keys.Union(known.Keys).Union(s.Bssids)
            .Select(b => (Bssid: b, R: live.GetValueOrDefault(b) ?? known.GetValueOrDefault(b), IsLive: live.ContainsKey(b)))
            .Where(x => s.Bssids.Contains(x.Bssid) || x.R is { } r && (_store.Info.TargetSsids.Contains(r.Ssid) || r.Ssid == ""))
            .OrderByDescending(x => s.Bssids.Contains(x.Bssid)).ThenByDescending(x => x.IsLive).ThenByDescending(x => x.R?.Rssi ?? -999)
            .Select(x =>
            {
                var used = _store.Info.Stations.FirstOrDefault(o => o != s && o.Id != s.Id && o.Bssids.Contains(x.Bssid))?.Name;
                var text = x.R is null ? $"{x.Bssid}  (not heard yet)"
                    : $"{x.Bssid}  {(x.R.Ssid == "" ? "(hidden)" : x.R.Ssid)}  {Planner.BandName(x.R.Band)} ch {x.R.Channel}  {(x.IsLive ? x.R.Rssi + " dBm" : "heard earlier")}";
                return new BssidChoice { Bssid = x.Bssid, Text = text + (used is null ? "" : $"  [{used}]"), UsedBy = used, Selected = s.Bssids.Contains(x.Bssid) };
            })];
    }

    private void StationsChanged(string message)
    {
        if (!Try(_store.SaveInfo)) return;
        Message = message;
        ShowNetworks();
        DataChanged();
    }

    public IReadOnlyList<Station> Stations => _store.Info.Stations;

    public void EditStation(string id)
    {
        if (_store.Info.Stations.FirstOrDefault(s => s.Id == id) is not { } s) return;
        if (_ui.EditStation(s, ChoicesFor(s), "Tick the BSSIDs that this station transmits.", false)) StationsChanged($"{s.Name} saved.");
    }

    public void MoveStation(string id, Pt to)
    {
        if (_store.Info.Stations.FirstOrDefault(s => s.Id == id) is not { } s) return;
        (s.Lat, s.Lon) = Map.Projection.ToGeo(to);
        StationsChanged($"{s.Name} moved.");
    }

    public void DeleteStation(string id)
    {
        if (_store.Info.Stations.FirstOrDefault(s => s.Id == id) is not { } s) return;
        if (!_ui.Confirm($"Delete station \"{s.Name}\"? Measurements are kept.", "Delete station")) return;
        _store.Info.Stations.Remove(s);
        StationsChanged($"{s.Name} deleted.");
    }

    // ---- map ----

    partial void OnModeChanged(Choice<MapMode> value) => QueryChanged();
    partial void OnBandChanged(Choice<Band> value) => QueryChanged();
    partial void OnSsidChanged(Choice<string?>? value) => QueryChanged();
    partial void OnCardFilterChanged(Choice<string?>? value) => QueryChanged();
    partial void OnShowSingleChanged(bool value) => QueryChanged();
    partial void OnSelectedNetworkChanged(NetworkRow? value) { if (ShowSingle) QueryChanged(); }

    private void QueryChanged()
    {
        if (_reloadingChoices) return;
        _mapDirty = true;
        if (!_mapBusy) _ = RefreshMapAsync();
    }

    private async Task RefreshMapAsync()
    {
        _mapBusy = true; _mapDirty = false;
        try
        {
            var q = new MapQuery(Mode.Value, Band.Value, Ssid?.Value, ShowSingle ? SelectedNetwork?.Bssid : null, CardFilter?.Value);
            var (info, data, plan) = (Snapshot(), _store.Measurements, _plan);
            var (overlay, legend) = await Task.Run(() => OverlayBuilder.Build(q, info, data, plan, Map));
            _overlay = overlay;
            OverlayChanged?.Invoke(overlay);
            RefreshSelection();
            Legend.Clear();
            foreach (var l in legend) Legend.Add(l);
        }
        finally { _mapBusy = false; _lastMap = DateTime.UtcNow; }
    }

    /// <summary>Copy for background work, so that editing stations meanwhile is safe.</summary>
    private SurveyInfo Snapshot() => new()
    {
        Name = _store.Info.Name, Created = _store.Info.Created, Demo = _store.Info.Demo, TargetSsids = [.. _store.Info.TargetSsids],
        Stations = [.. _store.Info.Stations.Select(s => new Station { Id = s.Id, Name = s.Name, Lat = s.Lat, Lon = s.Lon, Outdoor = s.Outdoor, Notes = s.Notes, Bssids = [.. s.Bssids] })]
    };

    // ---- selection on the map ----

    private const int DetailsTab = 2, MaxHits = 50;

    /// <summary>A station opens at once. Measurements are listed first, because many can lie at one spot.</summary>
    public void Select(MapMarker? marker, IReadOnlyList<string> measurements)
    {
        ClearSelection();
        if (marker is null && measurements.Count == 0) return;
        if (marker is not null) Hits.Add(new(marker.Key, marker.Title, marker.Estimated ? "Station, not marked yet" : "Station", marker));
        var byId = _store.Measurements.ToDictionary(m => m.Id);
        foreach (var id in measurements.Where(byId.ContainsKey).Take(MaxHits))
        {
            var m = byId[id];
            var best = m.Scans.SelectMany(s => s.Readings).Where(r => _store.Info.TargetSsids.Contains(r.Ssid)).MaxBy(r => r.Rssi);
            Hits.Add(new(id, DetailBuilder.MeasurementTitle(m), (m.Kind == "point" ? "By button" : "Walking") + (best is null ? ", no own network" : $", best own {best.Rssi} dBm"), null));
        }
        DetailHint = marker is not null ? "" : Hits.Count == 1 ? "Click the measurement in the list to open it."
            : $"{measurements.Count} measurements here{(measurements.Count > MaxHits ? $", nearest {MaxHits} listed" : "")}. Click one in the list to open it.";
        if (marker is not null) SelectedHit = Hits[0];
        Tab = DetailsTab;
        ShowSelection();
    }

    private void ClearSelection()
    {
        SelectedHit = null; Detail = null; DetailHint = NothingSelected;
        Hits.Clear();
        ShowSelection();
    }

    private void ShowSelection() => SelectionChanged?.Invoke(Hits.Where(h => h.Marker is null).Select(h => h.Key), SelectedHit?.Key);

    partial void OnSelectedHitChanged(MapHit? value)
    {
        if (value is null) return;
        DetailHint = "";
        ShowDetail();
        ShowSelection();
    }

    private void ShowDetail()
    {
        _lastDetail = DateTime.UtcNow;
        if (SelectedHit is not { } hit) return;
        var data = _store.Measurements;
        if (hit.Marker is { } k)
        {
            // Read the marker again: its name or BSSIDs may have been edited since the click.
            k = _overlay.Markers.FirstOrDefault(m => m.Key == hit.Key) ?? k;
            var station = _store.Info.Stations.FirstOrDefault(s => s.Id == k.StationId);
            Detail = DetailBuilder.Station(station?.Name ?? k.Title, station, station?.Bssids ?? k.Bssids, _store.Info, data, _plan, Live());
        }
        else if (data.FirstOrDefault(m => m.Id == hit.Key) is { } m) Detail = DetailBuilder.Measurement(m, _store.Info);
    }

    /// <summary>After the map changed: drop the selection if something in it was deleted, else show the new facts.</summary>
    private void RefreshSelection()
    {
        if (Hits.Count == 0) return;
        var keys = _overlay.Markers.Select(m => m.Key).Concat(_overlay.Dots.Select(d => d.Id)).ToHashSet();
        if (Hits.Any(h => !keys.Contains(h.Key))) ClearSelection();
        else ShowDetail();
    }

    // ---- plan ----

    private bool CanPlan() => !Planning;
    [RelayCommand(CanExecute = nameof(CanPlan))]
    private async Task MakePlan()
    {
        if (_store.Count == 0) { Message = "There are no measurements yet."; return; }
        Planning = true;
        Message = "Calculating the plan...";
        var store = _store;
        try
        {
            var (info, data) = (Snapshot(), store.Measurements);
            var folder = Path.Combine(store.Folder, "plan " + DateTime.Now.ToString("yyyy-MM-dd HHmmss"));
            var plan = await Task.Run(() => { var p = Planner.Create(info, data, Map); Exporter.Write(folder, info, data, p); return p; });
            var maps = await Task.Run(() => (from m in new[] { MapMode.Signal, MapMode.ChannelsNow, MapMode.Plan }
                                             from b in new[] { Core.Band.GHz2_4, Core.Band.GHz5 }
                                             select (m, b, OverlayBuilder.Build(new(m, b, null, null, null), info, data, plan, Map))).ToList());
            foreach (var (m, b, (overlay, legend)) in maps)
            {
                var name = m switch { MapMode.Signal => "signal", MapMode.ChannelsNow => "channels-now", _ => "channels-suggested" };
                var title = $"{(Demo ? "DEMO  " : "")}{Modes.First(x => x.Value == m).Text}, {Planner.BandName(b)}";
                MapView.SavePng(Path.Combine(folder, $"{name}-{(b == Core.Band.GHz2_4 ? "2.4" : "5")}GHz.png"), Map, Photo, false, overlay, title, legend.Select(l => (l.Color, l.Text)));
            }
            if (store != _store) return;
            _plan = plan; PlanFolder = folder;
            PlanRows.Clear();
            foreach (var r in plan.Radios)
                PlanRows.Add(new(r.AccessPoint, Planner.BandName(r.Band), r.CurrentChannel is { } c ? $"{c} / {r.CurrentWidthMhz}" : "-", $"{r.Channel} / {r.WidthMhz}", Exporter.Power(r), r.Reason));
            Findings.Clear();
            foreach (var f in plan.Findings) Findings.Add(f);
            PlanSummary = $"{plan.SurveyedPercent:0}% of the area measured." + string.Concat(plan.Bands.Select(b =>
                $"\n{Planner.BandName(b.Band)}: good signal in {b.CoveragePercentNow:0}%, disturbance {b.InterferenceNow:0.00} to {b.InterferencePlanned:0.00}"));
            Message = "Plan saved.";
            Tab = 1;
            Mode = Modes[2];
            QueryChanged();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _ui.Error("The plan could not be saved: " + e.Message); }
        finally { Planning = false; }
    }

    /// <summary>Demo only: loads a finished walk, so that the plan can be tried at once.</summary>
    [RelayCommand]
    private void FillDemo()
    {
        if (!Demo) return;
        _store.Info.Stations = _sim.Stations();
        _store.SaveInfo();
        _store.AddRange([.. _sim.Walk().Select(m => m with { Id = Guid.NewGuid().ToString("N")[..12] })]);
        DataChanged();
    }

    public void Dispose()
    {
        Recording = false;
        _tick.Stop();
        _stop.Cancel();
        _gps?.Dispose();
        _wifi?.Dispose();
    }
}
