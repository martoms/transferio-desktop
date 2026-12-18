using System.Net.Http;
using System.Windows;
using Transferio.Preview;

namespace Transferio.Desktop;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length == 0)
        {
            var settingsLoaded = await DesktopData.LoadAsync();
            var shell = new ShellWindow();
            if (!settingsLoaded) shell.ReportSettingsUnavailable();
            MainWindow = shell;
            MainWindow.Show();
            return;
        }
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        int result = 2;
        if (e.Args.Length == 1 && e.Args[0] == "--self-test")
        {
            result = 1;
            try
            {
                // Exercise packaged WPF XAML, both embedded browser assets, and actual HTTP.
                var shell = new ShellWindow();
                var history = new HistoryWindow();
                var pairing = new BrowserPairingWindow(); // construction must not discover networks or provision trust.
                var qr = BrowserPairingWindow.LocalQr("https://example.invalid/#synthetic-test");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await using var preview = await PreviewServer.StartAsync(timeout.Token);
                using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
                var page = await client.GetStringAsync(preview.Address, timeout.Token);
                var css = await client.GetStringAsync(new Uri(preview.Address, "site.css"), timeout.Token);
                if (shell.Title == "Transferio" && history.Title.Contains("History") && pairing.Title.Contains("Pair a phone") && qr.PixelWidth > 20 && page.Contains("Not paired") && css.Contains("color-scheme"))
                    result = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine("Transferio self-test: " + ex.GetType().Name); }
        }
        Environment.ExitCode = result;
        Shutdown(result);
    }
}