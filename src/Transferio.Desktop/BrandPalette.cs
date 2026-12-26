using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using ShareTheme = Transferio.History.ThemeMode;

namespace Transferio.Desktop;

internal static class BrandPalette
{
    private static readonly string[] Keys = ["CanvasBrush","Paper","Ink","Muted","Accent","OnAccent","Soft","Rule"];
    private static readonly string[] Light = ["#F7FAF9","#FFFFFF","#132421","#465B57","#0F766E","#FFFFFF","#E9F5F2","#DCE6E3"];
    private static readonly string[] Dark = ["#0E1716","#152220","#ECF6F4","#AABFBB","#5EEAD4","#0E1716","#203C36","#304340"];
    internal static void Apply(Application app, ShareTheme theme)
    {
        bool dark = theme == ShareTheme.Dark || (theme == ShareTheme.System && SystemDark());
        Brush[] hc = [SystemColors.WindowBrush,SystemColors.WindowBrush,SystemColors.WindowTextBrush,SystemColors.WindowTextBrush,SystemColors.HighlightBrush,SystemColors.HighlightTextBrush,SystemColors.ControlBrush,SystemColors.WindowTextBrush];
        for (int i = 0; i < Keys.Length; i++)
            app.Resources[Keys[i]] = SystemParameters.HighContrast ? hc[i] : new SolidColorBrush((Color)ColorConverter.ConvertFromString((dark ? Dark : Light)[i])!);
        app.Resources["HeroArt"] = app.FindResource(dark ? "ArtDark" : "ArtLight");
    }
    private static bool SystemDark()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is int v && v == 0; }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { return false; }
    }
}
