using System.Net.Http.Headers;
using System.Text.Json;

namespace KioskWin;

internal sealed record SyncResult(bool Ok, bool Changed, string Message, NormalizedAllowlist? Allowlist);

/// <summary>
/// A <c>kiosk-sync.sh</c> megfelelője: letölti az allowlist.json-t a GitHub
/// Contents API-ról, normalizálja, ellenőrzi, és csak siker esetén cseréli a
/// helyi gyorsítótárat. Hibánál a korábbi, működő lista marad érvényben.
/// </summary>
internal static class GitHubSync
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("KioskClient-Windows", AppInfo.Version));
        c.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return c;
    }

    public static Uri ContentsUri(KioskConfig cfg)
    {
        var path = string.Join('/', cfg.GitHubPath.Trim('/').Split('/').Select(Uri.EscapeDataString));
        return new Uri($"https://api.github.com/repos/{Uri.EscapeDataString(cfg.GitHubOwner)}/" +
                       $"{Uri.EscapeDataString(cfg.GitHubRepo)}/contents/{path}?ref={Uri.EscapeDataString(cfg.GitHubRef)}");
    }

    public static async Task<SyncResult> SyncAsync(KioskConfig cfg, CancellationToken ct = default)
    {
        string body;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, ContentsUri(cfg));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github.raw+json"));
            if (cfg.GetToken() is { } token)
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var hint = (int)resp.StatusCode switch
                {
                    401 => " (érvénytelen vagy lejárt token)",
                    403 => " (nincs jogosultság vagy túl sok kérés)",
                    404 => " (rossz tulajdonos/repó/ág/fájl, vagy privát repó token nélkül)",
                    _ => "",
                };
                return Fail($"GitHub HTTP {(int)resp.StatusCode}{hint}");
            }
            var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                return Fail("A válasz HTML, nem JSON (captive portal vagy proxy válaszolt a GitHub helyett?)");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return Fail($"A GitHub nem érhető el: {ex.Message}");
        }

        NormalizedAllowlist norm;
        try
        {
            norm = AllowlistNormalizer.Normalize(body);
            AllowlistNormalizer.Validate(norm);
        }
        catch (AllowlistException ex)
        {
            var head = body.Length > 200 ? body[..200] : body;
            Log.Error($"Érvénytelen allowlist ({body.Length} bájt): {ex.Message}; eleje: {head.ReplaceLineEndings(" ")}");
            return Fail($"Érvénytelen allowlist: {ex.Message}");
        }

        var json = norm.ToJson();
        var old = File.Exists(Paths.AllowlistCache) ? File.ReadAllText(Paths.AllowlistCache) : null;
        var changed = old != json;
        if (changed)
        {
            Paths.WriteAtomic(Paths.AllowlistCache, json);
            Log.Info($"Új allowlist: {norm.SiteCount} oldal, {norm.Domains.Count} domain");
        }
        var ok = new SyncResult(true, changed, changed ? "Frissítve" : "Nincs változás", norm);
        SaveLast(ok);
        return ok;

        SyncResult Fail(string message)
        {
            Log.Warn($"Szinkron hiba: {message} – a korábbi lista marad érvényben");
            var r = new SyncResult(false, false, message, null);
            SaveLast(r);
            return r;
        }
    }

    /// <summary>A helyi gyorsítótár (offline indulás), vagy null.</summary>
    public static NormalizedAllowlist? LoadCached()
    {
        try
        {
            if (!File.Exists(Paths.AllowlistCache)) return null;
            var a = NormalizedAllowlist.FromJson(File.ReadAllText(Paths.AllowlistCache));
            if (a == null) return null;
            AllowlistNormalizer.Validate(a);
            return a;
        }
        catch (Exception ex)
        {
            Log.Error($"A helyi allowlist sérült: {ex.Message}");
            return null;
        }
    }

    public sealed record LastSync(DateTime Time, bool Ok, string Message);

    private static void SaveLast(SyncResult r)
    {
        try
        {
            Paths.WriteAtomic(Paths.LastSyncFile, JsonSerializer.Serialize(new LastSync(DateTime.Now, r.Ok, r.Message)));
        }
        catch (Exception ex)
        {
            Log.Warn($"last-sync.json írási hiba: {ex.Message}");
        }
    }

    public static LastSync? LoadLast()
    {
        try
        {
            return File.Exists(Paths.LastSyncFile)
                ? JsonSerializer.Deserialize<LastSync>(File.ReadAllText(Paths.LastSyncFile))
                : null;
        }
        catch
        {
            return null;
        }
    }
}
