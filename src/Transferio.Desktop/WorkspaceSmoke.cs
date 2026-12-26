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

    internal static System.Security.Cryptography.X509Certificates.X509Certificate2 LoopbackCertificate()
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=Transferio synthetic loopback",key,System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        var names = new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder();
        names.AddIpAddress(System.Net.IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension(
            new System.Security.Cryptography.OidCollection { new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.1") },false));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-2),DateTimeOffset.UtcNow.AddMinutes(5));
        return System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(
            certificate.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pkcs12),
            ReadOnlySpan<char>.Empty,System.Security.Cryptography.X509Certificates.X509KeyStorageFlags.UserKeySet);
    }

    internal static async Task CheckRememberedLayout(BrowserPairingWindow window)
    {
        window.Show();
        foreach (var width in new[] { 1040,410 })
        {
            window.Width = width;
            window.Height = 720;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            if (!window.Start.IsVisible || window.Start.ActualHeight < 36 ||
                window.RememberedPanel.ActualWidth < 220 || window.TrustPanel.Visibility != Visibility.Collapsed ||
                window.NetworkPanel.Visibility != Visibility.Collapsed ||
                window.Hero.Visibility != (width>800 ? Visibility.Visible : Visibility.Collapsed))
                throw new InvalidOperationException("Remembered phone setup layout");
            var directory = Environment.GetEnvironmentVariable("TRANSFERIO_SMOKE_IMAGES");
            if (string.IsNullOrEmpty(directory)) continue;
            var content = (FrameworkElement)window.Content;
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth),(int)Math.Ceiling(content.ActualHeight),96,96,PixelFormats.Pbgra32);
            bitmap.Render(content);
            var image = new PngBitmapEncoder();
            image.Frames.Add(BitmapFrame.Create(bitmap));
            Directory.CreateDirectory(directory);
            using var output=File.Create(Path.Combine(directory,width>800?"remembered.png":"remembered-compact.png"));
            image.Save(output);
        }
        window.Hide();
    }
}