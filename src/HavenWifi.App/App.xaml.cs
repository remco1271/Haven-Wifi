using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using HavenWifi.Core;

namespace HavenWifi.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // English interface, so decimal points everywhere; a decimal comma also makes "lat, lon" unreadable.
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        DispatcherUnhandledException += (_, a) =>
        {
            var log = Path.Combine(Path.GetTempPath(), "HavenWifi-error.txt");
            File.AppendAllText(log, $"{DateTime.Now:O} {a.Exception}\n\n");
            MessageBox.Show($"Something went wrong: {a.Exception.Message}\n\nSaved measurements are safe. Details are in {log}", "Haven Wi-Fi", MessageBoxButton.OK, MessageBoxImage.Error);
            a.Handled = MainWindow is { IsLoaded: true };
        };
        using var s = Open("harbour-map.json");
        var map = HarbourMap.Load(s);
        var photo = new[] { "0-0", "0-1", "1-0", "1-1" }.Select(n =>
        {
            using var p = Open($"harbour-photo-{n}.jpg");
            var b = BitmapFrame.Create(p, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            b.Freeze();
            return (BitmapSource)b;
        }).ToArray();
        MainWindow = new MainWindow(e.Args.Contains("--demo"), map, photo);
        MainWindow.Show();
    }

    private static Stream Open(string name) => GetResourceStream(new Uri("/Assets/" + name, UriKind.Relative)).Stream;
}
