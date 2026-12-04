using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KioskWin;

internal sealed class AdminException(string message) : Exception(message);

/// <summary>
/// Az allowlist.json olvasása (a sha-val együtt) és visszaírása a GitHub
/// Contents API-val – a <c>kiosk-admin-ui.py</c> <c>fetch_github</c> és
/// <c>save_github</c> megfelelője. Olvasáshoz az írásjogú, majd az olvasási
/// tokent próbálja; íráshoz írásjogú token kell.
/// </summary>
internal static class AdminGitHub
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("KioskClient-Windows-Admin", AppInfo.Version));
        c.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return c;
    }

    private static string ContentsUrl(KioskConfig cfg)
    {
        var path = string.Join('/', cfg.GitHubPath.Trim('/').Split('/').Select(Uri.EscapeDataString));
        return $"https://api.github.com/repos/{Uri.EscapeDataString(cfg.GitHubOwner)}/{Uri.EscapeDataString(cfg.GitHubRepo)}/contents/{path}";
    }

    private static async Task<(int Status, JsonNode? Body)> RequestAsync(HttpMethod method, string url, string token, JsonObject? payload = null)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        if (payload != null) req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        try
        {
            using var resp = await Http.SendAsync(req).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            JsonNode? body;
            try
            {
                body = text.Length > 0 ? JsonNode.Parse(text) : new JsonObject();
            }
            catch (JsonException)
            {
                body = new JsonObject { ["message"] = text.Length > 300 ? text[..300] : text };
            }
            return ((int)resp.StatusCode, body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (0, new JsonObject { ["message"] = ex.Message });
        }
    }

    private static string ErrorText(JsonNode? body)
    {
        var message = body is JsonObject o && o["message"] is JsonValue v ? v.ToString() : "";
        if (message.Length > 300) message = message[..300];
        return message.Length > 0 ? message : "ismeretlen GitHub hiba";
    }

    public static async Task<(JsonNode Config, string Sha)> FetchAsync(KioskConfig cfg)
    {
        var tokens = new List<string>();
        foreach (var t in new[] { cfg.GetWriteToken(), cfg.GetToken() })
        {
            if (!string.IsNullOrEmpty(t) && !tokens.Contains(t)) tokens.Add(t);
        }
        if (tokens.Count == 0)
        {
            throw new AdminException("Nincs GitHub token. Add meg a Windows admin (Ctrl+Alt+A) „Token” vagy „Írásjogú token” mezőjében.");
        }

        var url = ContentsUrl(cfg) + "?ref=" + Uri.EscapeDataString(cfg.GitHubRef);
        var lastError = "ismeretlen GitHub hiba";
        JsonNode? payload = null;
        foreach (var token in tokens)
        {
            var (status, body) = await RequestAsync(HttpMethod.Get, url, token).ConfigureAwait(false);
            if (status == 200)
            {
                payload = body;
                break;
            }
            lastError = $"GitHub hiba (HTTP {status}): {ErrorText(body)}";
        }
        if (payload == null) throw new AdminException(lastError);
        if (payload is not JsonObject obj) throw new AdminException("A GitHub válasz nem objektum.");

        var content = obj["content"] is JsonValue c ? c.ToString() : "";
        var encoding = obj["encoding"] is JsonValue e ? e.ToString() : "";
        if (encoding != "base64" || content.Length == 0) throw new AdminException("A GitHub nem adott vissza base64 tartalmat.");
        JsonNode config;
        try
        {
            var raw = Encoding.UTF8.GetString(Convert.FromBase64String(content.Replace("\n", "").Replace("\r", "")));
            config = JsonNode.Parse(AllowlistNormalizer.StripBom(raw)) ?? throw new JsonException("üres");
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new AdminException($"A letöltött allowlist nem érvényes JSON: {ex.Message}");
        }
        var sha = obj["sha"] is JsonValue s ? s.ToString() : "";
        return (config, sha);
    }

    public static async Task SaveAsync(KioskConfig cfg, JsonObject config)
    {
        var token = cfg.GetWriteToken();
        if (string.IsNullOrEmpty(token))
        {
            throw new AdminException(
                "Nincs írásjogú GitHub token. Hozz létre egy Contents: Read and write tokent, " +
                "és add meg a Windows admin (Ctrl+Alt+A) „Írásjogú token” mezőjében.");
        }
        var (_, sha) = await FetchAsync(cfg).ConfigureAwait(false);
        var payload = new JsonObject
        {
            ["message"] = "Admin felület: allowlist frissítése",
            ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(AdminConfig.ToFileText(config))),
            ["branch"] = cfg.GitHubRef,
        };
        if (sha.Length > 0) payload["sha"] = sha;
        var (status, body) = await RequestAsync(HttpMethod.Put, ContentsUrl(cfg), token, payload).ConfigureAwait(false);
        if (status is not (200 or 201))
        {
            throw new AdminException($"A GitHub mentés nem sikerült (HTTP {status}): {ErrorText(body)}");
        }
    }
}
