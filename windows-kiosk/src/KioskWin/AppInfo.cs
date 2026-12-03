using System.Reflection;

namespace KioskWin;

internal static class AppInfo
{
    /// <summary>A program verziója (a debian-kiosk/VERSION fájlból, fordításkor).</summary>
    public static string Version { get; } =
        (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?")
        .Split('+')[0];
}
