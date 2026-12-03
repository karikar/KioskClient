using System.Reflection;

namespace KioskWin;

internal static class AppInfo
{
    /// <summary>A program verziója (a debian-kiosk/VERSION fájlból, fordításkor).</summary>
    public static string Version { get; } =
        (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?")
        .Split('+')[0];

    /// <summary>
    /// Fejlesztői teszt: <c>KIOSK_WINDOWED=1</c> esetén ablakos módban fut (nincs
    /// teljes képernyő és billentyűzár), a mentett beállítástól függetlenül.
    /// </summary>
    public static bool ForceWindowed { get; } = Environment.GetEnvironmentVariable("KIOSK_WINDOWED") == "1";
}
