using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Transferio.Desktop;

// Invoked only in packaged self-test; always uses synthetic data and never starts a LAN listener.
internal static class WorkspaceSmoke
{
    internal static async Task CheckLayout(BrowserPairingWindow window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -12000; window.Top = -12000;
        window.ShowInTaskbar = false; window.ShowActivated = false;
        window.Show();
        var directory = Environment.GetEnvironmentVariable("TRANSFERIO_SMOKE_IMAGES");
        foreach (var (width, height, name) in new[] { (1040,720,"workspace"), (410,670,"compact") })
        {
            window.Width = width; window.Height = height;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            if (window.NetworkSettings.ActualWidth < 30 || window.Find.ActualHeight < 32 ||
                window.Art.Visibility != (width > 800 ? Visibility.Visible : Visibility.Collapsed) ||
                window.Art.Source is not BitmapSource art || art.PixelWidth < 400 ||
                Grid.GetRow(window.PairCard) != (width > 800 ? 0 : 1))
                throw new InvalidOperationException("Workspace sizing or branded artwork");
            if (string.IsNullOrEmpty(directory)) continue;
            var content = (FrameworkElement)window.Content;
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var image = new PngBitmapEncoder(); image.Frames.Add(BitmapFrame.Create(bitmap));
            Directory.CreateDirectory(directory);
            using var output = File.Create(Path.Combine(directory, name + ".png"));
            image.Save(output);
        }
        window.Hide();
    }
}
