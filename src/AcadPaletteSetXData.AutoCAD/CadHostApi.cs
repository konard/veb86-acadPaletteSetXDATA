using System.Windows;
#if NANOCAD
using HostMgd.ApplicationServices;
using Teigha.DatabaseServices;
using DialogHost = HostMgd.ApplicationServices.Application;
#else
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Internal.PropertyInspector;
using DialogHost = Autodesk.AutoCAD.ApplicationServices.Application;
#endif

namespace AcadPaletteSetXData.AutoCAD;

internal static class CadHostApi
{
    public static bool? ShowModalWindow(Window window) => DialogHost.ShowModalWindow(window);

#if NANOCAD
    // Editor.IsQuiescent and DocumentCreationCanceled report NOT_IMPLEMENTED in nanoCAD 24/25.
    // Check the command on each idle so a cancelled open cannot leave the palette waiting.
    public static bool IsIdle(Document document) =>
        DialogHost.IsQuiescent && string.IsNullOrEmpty(System.Convert.ToString(document.CommandInProgress));

    // The Autodesk internal Property Inspector is unavailable in HostMgd.
    public static string GetDisplayName(Entity entity) => entity.GetType().Name;
#else
    public static bool IsIdle(Document document) => document.Editor.IsQuiescent;

    public static string? GetDisplayName(Entity entity) => ObjectPropertyManagerProperties.GetDisplayName(entity);
#endif
}
