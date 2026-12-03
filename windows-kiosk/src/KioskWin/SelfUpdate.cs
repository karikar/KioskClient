using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KioskWin;

/// <summary>
/// Az önfrissítés forrása és ütemezése: <c>update.json</c> a program mappájában.
/// Ezt az <c>install.ps1</c> írja, és csak rendszergazda módosíthatja – ezért
/// NEM a felhasználó által írható config.json-ban van (különben a kiosk
/// felhasználó a SYSTEM-ként futó frissítőt saját csomagra irányíthatná).
/// </summary>
internal sealed class UpdateSettings
{
    public bool Enabled { get; set; } = true;
    public string Owner { get; set; } = "karikar";
    public string Repo { get; set; } = "KioskClient";

    /// <summary>Karbantartási ablak órákban, pl. "02-05" (02:00–04:59); üres = bármikor.</summary>
    public string Window { get; set; } = "";

    public static string PathIn(string? installDir) => Path.Combine(installDir ?? AppContext.BaseDirectory, "update.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Null, ha nincs update.json (fejlesztői futás, nem telepített példány).</summary>
    public static UpdateSettings? Load(string? installDir = null)
    {
        var file = PathIn(installDir);
        try
        {
            return File.Exists(file)
                ? JsonSerializer.Deserialize<UpdateSettings>(File.ReadAllText(file), JsonOptions) ?? new UpdateSettings()
                : null;
        }
        catch (Exception ex)
        {
            Log.Error($"update.json hiba: {ex.Message}");
            return null;
        }
    }
}

internal sealed record ReleaseInfo(Version Version, string Tag, string ZipName, string ZipUrl, string? ShaUrl);

internal sealed record UpdateStatus(DateTime Checked, string Installed, string? Latest, string State, string Message);

/// <summary>
/// Program önfrissítés GitHub Release-ből – a Debian <c>kiosk-update.sh</c> megfelelője.
///
///   KioskClient-Update ütemezett feladat (SYSTEM, óránként)
///     → KioskClient.exe --self-update  (bemásolja magát: _update\runner\KioskClient.exe --runner)
///        1. releases/latest: újabb, mint a telepített?        (nem → kilép)
///        2. KioskClient-windows-X.Y.Z.zip + .sha256 letöltése a programmappába
///        3. SHA-256 + a csomagban lévő exe verziója egyezik?
///        4. fájlcsere (a futó exe átnevezhető), hiba esetén visszaállítás;
///           a hibás verziót megjegyzi, nem próbálja óránként újra
///        5. state\restart-requested → a böngésző kilép, a felügyelő az új exe-t indítja
/// </summary>
internal static partial class SelfUpdate
{
    public const string TaskName = "KioskClient-Update";
    public const string AssetPrefix = "KioskClient-windows-";
    private const long MaxDownloadBytes = 300L * 1024 * 1024;

    public static string RestartFlag => Path.Combine(Paths.StateDir, "restart-requested");
    public static string UpdateNowFlag => Path.Combine(Paths.StateDir, "update-now");
    public static string StatusFile => Path.Combine(Paths.StateDir, "update-status.json");

    /// <summary>A frissítő munkamappája: a programmappán belül, így csak rendszergazda/SYSTEM írhatja.</summary>
    private static string WorkDir(string installDir) => Path.Combine(installDir, "_update");

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("KioskClient-Windows", AppInfo.Version));
        c.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return c;
    }

    public static Version CurrentVersion => TryParseVersion(AppInfo.Version, out var v) ? v : new Version(0, 0, 0);

    // --- tiszta segédfüggvények (tesztelt) ------------------------------------

    [GeneratedRegex(@"^v?(\d+)\.(\d+)\.(\d+)$")] private static partial Regex VersionRx();
    [GeneratedRegex(@"^([0-9A-Fa-f]{64})\b")] private static partial Regex ShaRx();
    [GeneratedRegex(@"^(\d{1,2})-(\d{1,2})$")] private static partial Regex WindowRx();

    public static bool TryParseVersion(string? text, out Version version)
    {
        var m = VersionRx().Match(text?.Trim() ?? "");
        version = m.Success
            ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value))
            : new Version(0, 0, 0);
        return m.Success;
    }

    /// <summary>Benne vagyunk-e a karbantartási ablakban ("02-05" = 02:00–04:59, "22-03" átfordul éjfélen).</summary>
    public static bool InWindow(string? window, DateTime now)
    {
        var m = WindowRx().Match(window?.Trim() ?? "");
        if (!m.Success) return true;
        int start = int.Parse(m.Groups[1].Value), end = int.Parse(m.Groups[2].Value);
        if (start > 23 || end > 24 || start == end) return true;
        return start < end ? now.Hour >= start && now.Hour < end : now.Hour >= start || now.Hour < end;
    }

    public static string? ParseSha256(string text)
    {
        var m = ShaRx().Match(text.TrimStart('﻿').Trim());
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    /// <summary>A releases/latest válaszból a Windows csomag; null, ha nincs benne.</summary>
    public static ReleaseInfo? ParseRelease(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject;
        var tag = root?["tag_name"]?.GetValue<string>();
        if (root == null || !TryParseVersion(tag, out var version)) return null;
        if (root["draft"]?.GetValue<bool>() == true || root["prerelease"]?.GetValue<bool>() == true) return null;

        var zipName = $"{AssetPrefix}{version}.zip";
        string? zipUrl = null, shaUrl = null;
        if (root["assets"] is JsonArray assets)
        {
            foreach (var a in assets.OfType<JsonObject>())
            {
                var name = a["name"]?.GetValue<string>();
                var url = a["browser_download_url"]?.GetValue<string>();
                if (name == zipName) zipUrl = url;
                else if (name == zipName + ".sha256") shaUrl = url;
            }
        }
        return zipUrl == null ? null : new ReleaseInfo(version, tag!, zipName, zipUrl, shaUrl);
    }

    // --- GitHub ---------------------------------------------------------------

    public static async Task<ReleaseInfo?> GetLatestAsync(UpdateSettings s, CancellationToken ct = default)
    {
        var uri = $"https://api.github.com/repos/{Uri.EscapeDataString(s.Owner)}/{Uri.EscapeDataString(s.Repo)}/releases/latest";
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"GitHub HTTP {(int)resp.StatusCode} ({s.Owner}/{s.Repo} releases/latest)");
        }
        return ParseRelease(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    private static async Task DownloadAsync(string url, string path, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentLength > MaxDownloadBytes) throw new InvalidOperationException("A csomag túl nagy.");
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = File.Create(path);
        var buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += n;
            if (total > MaxDownloadBytes) throw new InvalidOperationException("A csomag túl nagy.");
            await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
        }
    }

    // --- állapot (az admin felület ebből olvas) --------------------------------

    public static UpdateStatus? LoadStatus()
    {
        try
        {
            return File.Exists(StatusFile) ? JsonSerializer.Deserialize<UpdateStatus>(File.ReadAllText(StatusFile)) : null;
        }
        catch
        {
            return null;
        }
    }

    private static void SaveStatus(string? latest, string state, string message)
    {
        try
        {
            Paths.WriteAtomic(StatusFile, JsonSerializer.Serialize(
                new UpdateStatus(DateTime.Now, CurrentVersion.ToString(), latest, state, message)));
        }
        catch (Exception ex)
        {
            Log.Warn($"update-status.json írási hiba: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // --- a frissítés (SYSTEM) -----------------------------------------------------

    /// <summary>
    /// Az ütemezett feladat a programmappában lévő exe-t indítja. Az egyfájlos exe a
    /// még be nem töltött .NET-részeket a saját fájljából olvassa, ezért a frissítést
    /// nem futtathatja a lecserélendő fájlból: bemásolja magát a <c>_update\runner</c>
    /// mappába (az is csak rendszergazdának írható), és onnan futtatja, megvárva.
    /// </summary>
    public static int RunViaRunner(bool force)
    {
        var installDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        if (UpdateSettings.Load(installDir) == null)
        {
            Log.Info("Önfrissítés: nincs update.json a programmappában (nem telepített példány) – kihagyva");
            return 0;
        }
        var runnerDir = Path.Combine(WorkDir(installDir), "runner");
        var runner = Path.Combine(runnerDir, "KioskClient.exe");
        Directory.CreateDirectory(runnerDir);
        File.Copy(Path.Combine(installDir, "KioskClient.exe"), runner, overwrite: true);

        var psi = new ProcessStartInfo(runner) { UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("--self-update");
        psi.ArgumentList.Add("--runner");
        psi.ArgumentList.Add("--install-dir");
        psi.ArgumentList.Add(installDir);
        if (force) psi.ArgumentList.Add("--force");
        using var p = Process.Start(psi)!;
        // Mire a runner lecseréli (átnevezi) ezt az exe-t, minden itt használt
        // kódnak már betöltve kell lennie: a HasExited betölti az ExitCode útvonalát is.
        _ = p.HasExited;
        p.WaitForExit();
        return p.ExitCode;
    }

    /// <summary>A tényleges frissítés (a runner példányban). Kilépési kód: 0 = rendben/nincs teendő, 1 = hiba.</summary>
    public static async Task<int> RunAsync(bool force, string installDir, CancellationToken ct = default)
    {
        installDir = installDir.TrimEnd(Path.DirectorySeparatorChar);
        var settings = UpdateSettings.Load(installDir);
        if (settings == null)
        {
            Log.Info("Önfrissítés: nincs update.json a programmappában (nem telepített példány) – kihagyva");
            return 0;
        }

        if (File.Exists(UpdateNowFlag))
        {
            force = true; // az admin felület „Frissítés most” gombja
            TryDelete(UpdateNowFlag);
        }
        if (!settings.Enabled && !force)
        {
            return 0;
        }

        CleanupOldFiles(installDir);

        ReleaseInfo? latest;
        try
        {
            latest = await GetLatestAsync(settings, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
        {
            Log.Warn($"Önfrissítés: ellenőrzési hiba: {ex.Message}");
            SaveStatus(null, "hiba", $"Ellenőrzési hiba: {ex.Message}");
            return 1;
        }

        if (latest == null)
        {
            SaveStatus(null, "hiba", "A legújabb kiadásban nincs Windows csomag.");
            return 0;
        }
        var current = CurrentVersion;
        if (latest.Version <= current)
        {
            SaveStatus(latest.Version.ToString(), "naprakész", $"A telepített {current} a legújabb.");
            return 0;
        }

        var failedFile = Path.Combine(WorkDir(installDir), "failed.txt");
        if (!force && File.Exists(failedFile) && File.ReadAllText(failedFile).Trim() == latest.Version.ToString())
        {
            SaveStatus(latest.Version.ToString(), "hiba", $"A {latest.Version} telepítése korábban nem sikerült; „Frissítés most” újrapróbálja.");
            return 0;
        }
        if (!force && !InWindow(settings.Window, DateTime.Now))
        {
            SaveStatus(latest.Version.ToString(), "elérhető", $"A {latest.Version} a karbantartási ablakban ({settings.Window}) települ.");
            return 0;
        }

        Log.Info($"Önfrissítés: {current} → {latest.Version}");
        try
        {
            await InstallAsync(latest, installDir, ct);
        }
        catch (Exception ex)
        {
            Log.Error($"Önfrissítés sikertelen ({latest.Version}): {ex.Message}");
            try
            {
                Directory.CreateDirectory(WorkDir(installDir));
                File.WriteAllText(failedFile, latest.Version.ToString());
            }
            catch
            {
                // a megjegyzés hiánya csak annyit jelent, hogy legközelebb újrapróbálja
            }
            SaveStatus(latest.Version.ToString(), "hiba", $"A {latest.Version} telepítése nem sikerült: {ex.Message}");
            return 1;
        }

        TryDelete(failedFile);
        Log.Info($"Önfrissítés kész: {latest.Version}; a kiosk újraindul");
        SaveStatus(latest.Version.ToString(), "frissítve", $"Frissítve: {current} → {latest.Version}");
        try
        {
            Paths.WriteAtomic(RestartFlag, latest.Version.ToString());
        }
        catch (Exception ex)
        {
            Log.Warn($"Újraindítási jelzés hiba: {ex.GetType().Name}: {ex.Message}");
        }
        return 0;
    }

    private static async Task InstallAsync(ReleaseInfo release, string installDir, CancellationToken ct)
    {
        var work = WorkDir(installDir);
        Directory.CreateDirectory(work);
        var zip = Path.Combine(work, release.ZipName);
        var staging = Path.Combine(work, release.Version.ToString());
        try
        {
            await DownloadAsync(release.ZipUrl, zip, ct);

            if (release.ShaUrl == null) throw new InvalidOperationException("A kiadásban nincs .sha256 ellenőrzőösszeg.");
            var expected = ParseSha256(await Http.GetStringAsync(release.ShaUrl, ct)) ??
                           throw new InvalidOperationException("Hibás .sha256 fájl.");
            string actual;
            await using (var fs = File.OpenRead(zip))
            {
                actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(fs, ct));
            }
            if (actual != expected) throw new InvalidOperationException("Az SHA-256 nem egyezik – a letöltés sérült.");

            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            ZipFile.ExtractToDirectory(zip, staging);
            VerifyPackage(staging, release.Version);
            ReplaceFiles(staging, installDir);
        }
        finally
        {
            TryDelete(zip);
            try
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
            }
            catch
            {
                // következő futáskor újra próbálja
            }
        }
    }

    /// <summary>A kicsomagolt csomag ép-e: van KioskClient.exe, és pont a várt verzió.</summary>
    internal static void VerifyPackage(string dir, Version expected)
    {
        var exe = Path.Combine(dir, "KioskClient.exe");
        if (!File.Exists(exe)) throw new InvalidOperationException("A csomagban nincs KioskClient.exe.");
        var pv = FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Split('+')[0];
        if (!TryParseVersion(pv, out var v) || v != expected)
        {
            throw new InvalidOperationException($"A csomag exe verziója ({pv}) nem egyezik a kiadással ({expected}).");
        }
    }

    /// <summary>
    /// Fájlcsere a programmappában. A futó exe nem írható felül, de átnevezhető:
    /// a régi fájlok <c>.old-*</c> néven maradnak, a következő futás törli őket.
    /// Bármilyen hibánál minden visszaáll az eredeti állapotra.
    /// </summary>
    internal static void ReplaceFiles(string staging, string installDir)
    {
        var stamp = DateTime.Now.Ticks;
        var replaced = new List<(string Dest, string Backup)>();
        var added = new List<string>();
        try
        {
            foreach (var src in Directory.GetFiles(staging))
            {
                var name = Path.GetFileName(src);
                if (name.Equals("update.json", StringComparison.OrdinalIgnoreCase)) continue; // helyi beállítás marad
                var dest = Path.Combine(installDir, name);
                if (File.Exists(dest))
                {
                    var backup = $"{dest}.old-{stamp}";
                    File.Move(dest, backup);
                    replaced.Add((dest, backup));
                }
                else
                {
                    added.Add(dest);
                }
                File.Copy(src, dest);
            }
        }
        catch
        {
            foreach (var dest in added) TryDelete(dest);
            foreach (var (dest, backup) in Enumerable.Reverse(replaced))
            {
                TryDelete(dest);
                try
                {
                    File.Move(backup, dest);
                }
                catch (Exception ex)
                {
                    Log.Error($"Visszaállítási hiba: {dest}: {ex.Message}");
                }
            }
            throw;
        }
    }

    internal static void CleanupOldFiles(string installDir)
    {
        foreach (var f in Directory.GetFiles(installDir, "*.old-*")) TryDelete(f);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // pl. még futó régi exe: majd legközelebb
        }
    }

    // --- az admin felületről ----------------------------------------------------

    /// <summary>
    /// „Frissítés most”: jelzőfájl + a SYSTEM feladat azonnali indítása
    /// (az install.ps1 engedi, hogy a felhasználók elindíthassák).
    /// </summary>
    public static string RequestUpdateNow()
    {
        Paths.WriteAtomic(UpdateNowFlag, DateTime.Now.ToString("o"));
        var psi = new ProcessStartInfo("schtasks.exe", $"/Run /TN \"{TaskName}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit(15_000);
        if (p.ExitCode != 0)
        {
            throw new InvalidOperationException($"A „{TaskName}” feladat nem indítható: {err.Trim()}");
        }
        return "A frissítés elindult. Ha van újabb verzió, néhány perc múlva a kiosk újraindul.";
    }
}
