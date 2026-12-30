using System.Globalization;
using System.Windows;
using HavenWifi.Core;

namespace HavenWifi.App;

public partial class StationDialog : Window
{
    private readonly Station _station;
    private readonly IReadOnlyList<BssidChoice> _choices;

    public StationDialog(Station s, IReadOnlyList<BssidChoice> choices, string hint, bool isNew)
    {
        InitializeComponent();
        _station = s; _choices = choices;
        Title = isNew ? "Add Wi-Fi station" : "Edit " + s.Name;
        NameBox.Text = s.Name;
        PosBox.Text = string.Create(CultureInfo.InvariantCulture, $"{s.Lat:0.0000000}, {s.Lon:0.0000000}");
        NotesBox.Text = s.Notes;
        OutdoorBox.IsChecked = s.Outdoor;
        HintText.Text = choices.Count == 0 ? "No own networks heard yet. You can save now and link the BSSIDs later." : hint;
        List.ItemsSource = choices;
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var parts = PosBox.Text.Split(',');
        if (NameBox.Text.Trim() == "") { ErrorText.Text = "Enter a name."; return; }
        if (parts.Length != 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lon)
            || Math.Abs(lat) > 90 || Math.Abs(lon) > 180) { ErrorText.Text = "Position must look like 52.311400, 5.248100"; return; }
        if (_choices.FirstOrDefault(c => c.Selected && c.UsedBy is not null) is { } c) { ErrorText.Text = $"{c.Bssid} already belongs to {c.UsedBy}."; return; }
        _station.Name = NameBox.Text.Trim(); _station.Lat = lat; _station.Lon = lon; _station.Notes = NotesBox.Text.Trim();
        _station.Outdoor = OutdoorBox.IsChecked == true;
        _station.Bssids = [.. _choices.Where(x => x.Selected).Select(x => x.Bssid)];
        DialogResult = true;
    }
}
