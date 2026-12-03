using System.Diagnostics;

namespace KioskWin;

/// <summary>
/// Belépési pont. Paraméter nélkül <b>felügyelőként</b> fut (a Debian
/// <c>kiosk-session.sh</c> végtelen ciklusának megfelelője): elindítja a
/// böngészőt (<c>--browser</c>), és ha az bezárul vagy összeomlik, újraindítja.
/// Csak az admin felület „Kilépés a kioskból” gombja (0-s kilépési kód) állítja le.
///
///   KioskClient.exe                 felügyelő + böngésző (éles üzem)
///   KioskClient.exe --no-watchdog   csak a böngésző, felügyelő nélkül (teszt)
///   KioskClient.exe --admin         csak az admin beállítások
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try
        {
            Paths.Ensure();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"A kiosk adatmappája nem hozható létre: {Paths.Root}\n\n{ex.Message}",
                "KIOSK", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        if (args.Contains("--admin", StringComparer.OrdinalIgnoreCase)) return RunAdminOnly();
        if (args.Contains("--browser", StringComparer.OrdinalIgnoreCase) ||
            args.Contains("--no-watchdog", StringComparer.OrdinalIgnoreCase))
        {
            return RunBrowser();
        }
        return RunSupervisor();
    }

    private static int RunSupervisor()
    {
        using var mutex = new Mutex(true, @"Local\KioskClient.Supervisor", out var createdNew);
        if (!createdNew)
        {
            return 0; // már fut
        }

        Log.Info($"Felügyelő indul (verzió {AppInfo.Version})");
        var crashes = new Queue<DateTime>();
        while (true)
        {
            int code;
            try
            {
                using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--browser") { UseShellExecute = false })!;
                p.WaitForExit();
                code = p.ExitCode;
            }
            catch (Exception ex)
            {
                Log.Error($"A böngésző nem indítható: {ex.Message}");
                code = ExitCodes.Crashed;
            }

            if (code == ExitCodes.Exit)
            {
                Log.Info("Felügyelő leáll (admin kilépés)");
                return 0;
            }
            if (code == ExitCodes.Restart)
            {
                continue;
            }

            // Összeomlás vagy bezárás: újraindítás, sűrű hibánál lassítva.
            var now = DateTime.Now;
            crashes.Enqueue(now);
            while (crashes.Count > 0 && now - crashes.Peek() > TimeSpan.FromMinutes(2)) crashes.Dequeue();
            var delay = crashes.Count >= 5 ? TimeSpan.FromSeconds(30) : TimeSpan.FromSeconds(2);
            Log.Warn($"A böngésző kilépett ({code}), újraindítás {delay.TotalSeconds:0} mp múlva");
            Thread.Sleep(delay);
        }
    }

    private static int RunBrowser()
    {
        using var mutex = new Mutex(true, @"Local\KioskClient.Browser", out var createdNew);
        if (!createdNew)
        {
            return ExitCodes.Exit; // már fut egy böngészőpéldány
        }

        Application.ThreadException += (_, e) => Fatal(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Fatal(e.ExceptionObject as Exception);

        var config = KioskConfig.Load();
        if (!KioskConfig.Exists || !config.HasPin)
        {
            // Első indítás: beállítás PIN nélkül, utána már csak PIN-nel.
            using var setup = new AdminForm(config, c => GitHubSync.SyncAsync(c), firstRun: true);
            Application.Run(setup);
            if (setup.Result == AdminResult.ExitKiosk) return ExitCodes.Exit;
            config = KioskConfig.Load();
            if (!config.HasPin)
            {
                return ExitCodes.Exit; // a beállítás megszakítva
            }
        }

        Log.Info($"Böngésző indul (verzió {AppInfo.Version}, kiosk mód: {config.KioskMode})");
        while (true)
        {
            using var form = new MainForm(config);
            Application.Run(form);
            if (form.ExitCode != ExitCodes.Restart) return form.ExitCode;
            config = KioskConfig.Load();
        }
    }

    private static int RunAdminOnly()
    {
        var config = KioskConfig.Load();
        if (config.HasPin && !PinDialog.Ask(null, config, "KIOSK admin", "Admin PIN:")) return 1;
        using var admin = new AdminForm(config, c => GitHubSync.SyncAsync(c), firstRun: !config.HasPin);
        Application.Run(admin);
        return 0;
    }

    private static void Fatal(Exception? ex)
    {
        Log.Error($"Kezeletlen hiba: {ex}");
        Environment.Exit(ExitCodes.Crashed);
    }
}
