namespace KioskWin;

/// <summary>Egyszerű fájlnapló (logs\kiosk.log, 1 MB felett forgatva).</summary>
internal static class Log
{
    private static readonly object Gate = new();
    private const long MaxBytes = 1024 * 1024;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Paths.LogDir);
                var file = Path.Combine(Paths.LogDir, "kiosk.log");
                var info = new FileInfo(file);
                if (info.Exists && info.Length > MaxBytes)
                {
                    File.Move(file, file + ".1", overwrite: true);
                }
                File.AppendAllText(file,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{Environment.ProcessId}] {level} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // A napló hibája soha ne állítsa le a kiosket.
        }
    }
}
