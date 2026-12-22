using System;
using System.Globalization;
using AcadPaletteSetXData.Core;
#if NANOCAD
using HostMgd.ApplicationServices;
using AcApplication = HostMgd.ApplicationServices.Application;
#else
using Autodesk.AutoCAD.ApplicationServices;
using AcApplication = Autodesk.AutoCAD.ApplicationServices.Core.Application;
#endif

namespace AcadPaletteSetXData.AutoCAD;

internal sealed class AutoCadThemeSource : IThemeSource, IDisposable
{
    public AutoCadThemeSource()
    {
        AcApplication.SystemVariableChanged += OnSystemVariableChanged;
    }

    public PaletteTheme CurrentTheme => Read();

    /// <summary>The theme of AutoCAD now (<c>COLORTHEME</c>), e.g. for a modal window.</summary>
    public static PaletteTheme Read()
    {
#if NANOCAD
        try
        {
            var value = AcApplication.GetSystemVariable("COLORTHEME");
            return value == null || Convert.ToInt32(value, CultureInfo.InvariantCulture) == 1
                ? PaletteTheme.Light : PaletteTheme.Dark;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            AutoCadStartup.Trace("COLORTHEME: " + error.Message);
            return PaletteTheme.Light;
        }
#else
        return Convert.ToInt32(AcApplication.GetSystemVariable("COLORTHEME"), CultureInfo.InvariantCulture) == 1
            ? PaletteTheme.Light : PaletteTheme.Dark;
#endif
    }

    public event EventHandler? ThemeChanged;

    private void OnSystemVariableChanged(object sender, SystemVariableChangedEventArgs args)
    {
        if (args.Changed && string.Equals(args.Name, "COLORTHEME", StringComparison.OrdinalIgnoreCase))
            ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        AcApplication.SystemVariableChanged -= OnSystemVariableChanged;
    }
}
