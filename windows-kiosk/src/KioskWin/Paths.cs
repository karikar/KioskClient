namespace KioskWin;

/// <summary>
/// A kiosk fájljainak helye. Alapból <c>%ProgramData%\KioskClient</c>; tesztben
/// vagy hordozható módban a <c>KIOSK_HOME</c> környezeti változó felülírja.
/// </summary>
internal static class Paths
{
    public static string Root { get; } =
        Environment.GetEnvironmentVariable("KIOSK_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "KioskClient");

    public static string ConfigFile => Path.Combine(Root, "config.json");
    public static string StateDir => Path.Combine(Root, "state");
    public static string AllowlistCache => Path.Combine(StateDir, "allowlist.json");
    public static string LastSyncFile => Path.Combine(StateDir, "last-sync.json");
    public static string WebDir => Path.Combine(Root, "web");
    public static string DocsDir => Path.Combine(Root, "docs");
    public static string LogDir => Path.Combine(Root, "logs");

    /// <summary>A WebView2 profil felhasználónként külön (sütik, localStorage).</summary>
    public static string WebViewDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KioskClient", "WebView2");

    public static void Ensure()
    {
        foreach (var dir in new[] { Root, StateDir, WebDir, DocsDir, LogDir })
        {
            Directory.CreateDirectory(dir);
        }
    }

    /// <summary>
    /// Atomikus írás: ideiglenes fájl, majd csere. Változatlan tartalomnál nem ír.
    /// A cserét néhányszor újrapróbálja, mert a frissen írt fájlt a víruskereső
    /// vagy a WebView2 rövid ideig nyitva tarthatja.
    /// </summary>
    public static void WriteAtomic(string path, string content)
    {
        try
        {
            if (File.Exists(path) && File.ReadAllText(path) == content) return;
        }
        catch (IOException)
        {
            // olvasási hiba: írjuk felül
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp-" + Environment.ProcessId;
        File.WriteAllText(tmp, content, new System.Text.UTF8Encoding(false));
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tmp, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10)
            {
                Thread.Sleep(50 * attempt);
            }
            catch
            {
                File.Delete(tmp);
                throw;
            }
        }
    }
}
