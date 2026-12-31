using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using HavenWifi.Core;

namespace HavenWifi.App;

public partial class MainWindow : Window, IUi
{
    private readonly MainViewModel _vm;

    public MainWindow(bool demo, HarbourMap map, BitmapSource[] photo)
    {
        InitializeComponent();
        MapControl.Load(map, photo);
        MapControl.Dragged += () => { MapControl.Follow = false; FollowBox.IsChecked = false; };
        _vm = new MainViewModel(this, demo, map, photo);
        _vm.OverlayChanged += o => MapControl.Overlay = o;
        _vm.GpsMoved += (p, a) => MapControl.SetGps(p, a);
        MapControl.Clicked += _vm.Select;
        _vm.SelectionChanged += MapControl.SetSelection;
        DataContext = _vm;
        Closing += (_, _) => _vm.Dispose();
    }

    private void Photo_Click(object s, RoutedEventArgs e) => MapControl.UsePhoto = PhotoBox.IsChecked == true;
    private void Follow_Click(object s, RoutedEventArgs e) => MapControl.Follow = FollowBox.IsChecked == true;
    private void ZoomIn_Click(object s, RoutedEventArgs e) => MapControl.Zoom(1.4);
    private void ZoomOut_Click(object s, RoutedEventArgs e) => MapControl.Zoom(1 / 1.4);
    private void Fit_Click(object s, RoutedEventArgs e) { MapControl.Follow = false; FollowBox.IsChecked = false; MapControl.FitArea(); }

    private void Hits_SelectionChanged(object s, SelectionChangedEventArgs e) => DetailScroll.ScrollToTop();

    private void Map_RightClick(object sender, MouseButtonEventArgs e)
    {
        var at = e.GetPosition(MapControl);
        var world = MapControl.ToWorld(at);
        var menu = new ContextMenu();
        void Add(ItemsControl to, string text, Action a) { var i = new MenuItem { Header = text.Replace("_", "__") }; i.Click += (_, _) => a(); to.Items.Add(i); }
        if (MapControl.StationAt(at) is { } id && _vm.Stations.FirstOrDefault(s => s.Id == id) is { } st)
        {
            Add(menu, $"Edit {st.Name}...", () => _vm.EditStation(id));
            Add(menu, $"Delete {st.Name}...", () => _vm.DeleteStation(id));
            menu.Items.Add(new Separator());
        }
        Add(menu, "Add Wi-Fi station here...", () => _vm.AddStationAt(world));
        Add(menu, "Measure here (I am standing at this spot)", () => _ = _vm.MeasureAtAsync(world));
        if (_vm.Stations.Count > 0)
        {
            var move = new MenuItem { Header = "Move a station to this spot" };
            foreach (var s in _vm.Stations) Add(move, s.Name, () => _vm.MoveStation(s.Id, world));
            menu.Items.Add(move);
        }
        menu.PlacementTarget = MapControl;
        menu.IsOpen = true;
    }

    // ---- IUi ----

    public bool EditStation(Station s, IReadOnlyList<BssidChoice> choices, string hint, bool isNew) =>
        new StationDialog(s, choices, hint, isNew) { Owner = this }.ShowDialog() == true;
    public bool Confirm(string question, string title) => MessageBox.Show(this, question, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    public void Error(string message)
    {
        if (IsLoaded) MessageBox.Show(this, message, "Haven Wi-Fi", MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(message, "Haven Wi-Fi", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
    public string? PickSurveyFolder(string start)
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a survey folder", InitialDirectory = start };
        return d.ShowDialog(this) == true ? d.FolderName : null;
    }
    public string? AskText(string title, string label, string value)
    {
        var box = new TextBox { Text = value, Padding = new(4), Margin = new(0, 4, 0, 12) };
        var ok = new Button { Content = "Create", IsDefault = true, MinWidth = 80, Margin = new(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        var w = new Window
        {
            Title = title, Owner = this, Width = 360, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new(16), Children = { new Label { Content = label, Target = box, Padding = new(0) }, box, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } } } }
        };
        ok.Click += (_, _) => { if (box.Text.Trim() != "") w.DialogResult = true; };
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return w.ShowDialog() == true ? box.Text : null;
    }
}
