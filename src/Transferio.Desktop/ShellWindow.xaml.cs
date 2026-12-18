using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using Transferio.Preview;

namespace Transferio.Desktop;

public partial class ShellWindow : Window
{
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private PreviewServer? preview;
    private bool closing, mayClose;
    public ShellWindow() => InitializeComponent();

    internal void ReportSettingsUnavailable() => Status.Text = "Could not read saved settings. Manual acceptance and the default theme are active.";

    private void History_Click(object sender, RoutedEventArgs e)
    {
        if (!closing) new HistoryWindow { Owner = this }.ShowDialog();
    }

    private void PairPhone_Click(object sender, RoutedEventArgs e)
    {
        if (!closing) new BrowserPairingWindow { Owner = this }.ShowDialog();
    }

    private async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (closing || !await lifecycle.WaitAsync(0)) return;
        try
        {
            ToggleButton.IsEnabled = false;
            OpenButton.IsEnabled = false;
            if (preview is null)
            {
                Status.Text = "Starting preview…";
                preview = await PreviewServer.StartAsync();
                AddressBox.Text = preview.Address.AbsoluteUri;
                AddressBox.Visibility = Visibility.Visible;
                OpenButton.IsEnabled = true;
                ToggleButton.Content = "_Stop preview";
                Status.Text = "Ready on this PC only.";
            }
            else
            {
                Status.Text = "Stopping preview…";
                await StopPreviewAsync();
                Status.Text = "Preview stopped. No network listener is running.";
            }
        }
        catch (Exception)
        {
            Status.Text = "The preview could not start or stop cleanly. Close the app and try again.";
        }
        finally { ToggleButton.IsEnabled = !closing; lifecycle.Release(); }
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (closing || preview is null) return;
        try { Process.Start(new ProcessStartInfo(preview.Address.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception) { Status.Text = "Windows could not open a browser. Copy the local address above."; }
    }

    private async Task StopPreviewAsync()
    {
        var running = preview;
        preview = null;
        OpenButton.IsEnabled = false;
        AddressBox.Clear();
        AddressBox.Visibility = Visibility.Collapsed;
        ToggleButton.Content = "_Start local preview";
        if (running is not null) await running.DisposeAsync();
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (mayClose || e.Cancel) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        IsEnabled = false;
        // Returning from this synchronous Closing event before calling Close avoids reentrancy.
        await System.Windows.Threading.Dispatcher.Yield();
        await lifecycle.WaitAsync();
        try { await StopPreviewAsync(); }
        catch (Exception) { /* Process shutdown also closes all listening sockets. */ }
        finally { lifecycle.Release(); mayClose = true; Close(); }
    }
}