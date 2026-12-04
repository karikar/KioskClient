using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KioskWin;

/// <summary>
/// Az admin felület mentésének ellenőrzése és normalizálása: a
/// <c>debian-kiosk/bin/kiosk-admin-ui.py</c> <c>validate_config</c>,
/// <c>validate_tv</c>, <c>normalize_config</c> és <c>normalize_tv</c>
/// függvényeinek pontos megfelelője (ugyanazok a hibaüzenetek és ugyanaz a
/// GitHubra kerülő JSON), hogy a két admin felület ugyanazt a fájlt írja.
/// </summary>
internal static partial class AdminConfig
{
    public const int MaxUrl = 2048;
    public const int MaxSites = 300;
    public const int MaxExtra = 300;
    public const int MaxHidden = 300;
    public const int TvPanels = 4;

    [GeneratedRegex("^https?://", RegexOptions.IgnoreCase)] private static partial Regex SchemeRx();
    [GeneratedRegex(@"^[a-z0-9*][a-z0-9.*-]*$")] private static partial Regex HostRx();
    [GeneratedRegex(@"^[0-9]{3,4}x[0-9]{3,4}$")] private static partial Regex ResolutionRx();

    // --- segédfüggvények (a Python megfelelőkkel azonos szabályok) ------------

    /// <summary>URL-ből host; csupasz domain is elfogadható. Érvénytelen esetén üres.</summary>
    public static string ExtractHost(string? url)
    {
        var value = (url ?? "").Trim();
        if (value.Length == 0 || value.Length > MaxUrl) return "";
        var hasScheme = SchemeRx().IsMatch(value);
        if (value.Contains("://", StringComparison.Ordinal) && !hasScheme) return "";
        string host;
        if (hasScheme)
        {
            var rest = value[(value.IndexOf("://", StringComparison.Ordinal) + 3)..];
            var authority = rest.Split('/', 2)[0].Split('?', 2)[0].Split('#', 2)[0];
            if (authority.Contains('@')) return ""; // felhasználónév/jelszó a címben
            host = authority.StartsWith('[') ? authority : authority.Split(':', 2)[0];
            host = host.ToLowerInvariant();
        }
        else
        {
            var bare = value.Split('/', 2)[0].Split('?', 2)[0].Split('#', 2)[0];
            var at = bare.LastIndexOf('@');
            if (at >= 0) bare = bare[(at + 1)..];
            host = bare.Split(':', 2)[0].ToLowerInvariant();
        }
        host = host.TrimEnd('.');
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        return host.Length > 0 && HostRx().IsMatch(host) ? host : "";
    }

    public static string ValidDomain(string? value)
    {
        var v = (value ?? "").Trim().ToLowerInvariant();
        return v.Length is > 0 and <= 253 && HostRx().IsMatch(v) ? v : "";
    }

    public static string ValidResolution(string? value)
    {
        var v = (value ?? "").Trim();
        return v.Length > 0 && ResolutionRx().IsMatch(v) ? v : "";
    }

    public static string UrlKey(string? value) => (value ?? "").Trim().ToLowerInvariant().TrimEnd('/');

    public static bool DomainCovers(string source, string blocked)
    {
        source = source.Trim().ToLowerInvariant();
        if (source.StartsWith("*.", StringComparison.Ordinal)) return blocked.EndsWith("." + source[2..], StringComparison.Ordinal);
        return blocked == source || blocked.EndsWith("." + source, StringComparison.Ordinal);
    }

    private static int Len(string s) => s.EnumerateRunes().Count();

    private static bool IsString(JsonNode? n, out string value)
    {
        if (n is JsonValue v && v.GetValueKind() == JsonValueKind.String)
        {
            value = v.GetValue<string>();
            return true;
        }
        value = "";
        return false;
    }

    private static bool IsBool(JsonNode? n, out bool value)
    {
        var kind = n?.GetValueKind();
        value = kind == JsonValueKind.True;
        return kind is JsonValueKind.True or JsonValueKind.False;
    }

    /// <summary>Python <c>isinstance(x, int) and not isinstance(x, bool)</c>.</summary>
    private static bool IsInt(JsonNode? n, out long value)
    {
        value = 0;
        if (n is not JsonValue v || v.GetValueKind() != JsonValueKind.Number) return false;
        if (v.TryGetValue(out value)) return true;
        if (v.TryGetValue(out int i))
        {
            value = i;
            return true;
        }
        return false;
    }

    /// <summary>Python <c>str(x)</c> a JSON-ból jövő egyszerű értékekre.</summary>
    private static string PyStr(JsonNode? n) => n switch
    {
        null => "None",
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        JsonValue v when v.GetValueKind() == JsonValueKind.True => "True",
        JsonValue v when v.GetValueKind() == JsonValueKind.False => "False",
        _ => n.ToJsonString(),
    };

    /// <summary>Python <c>dict.get(key, default)</c>: hiányzó kulcs = alapérték, a <c>null</c> érték marad null.</summary>
    private static JsonNode? Get(JsonObject o, string key, JsonNode? fallback, out bool present)
    {
        present = o.TryGetPropertyValue(key, out var n);
        return present ? n : fallback;
    }

    // --- ellenőrzés ----------------------------------------------------------

    public static List<string> Validate(JsonNode? rawNode)
    {
        var errors = new List<string>();
        if (rawNode is not JsonObject raw) return ["A konfiguráció nem JSON objektum."];

        var startNode = Get(raw, "start_url", null, out _);
        if (!IsString(startNode, out var start) || start.Trim().Length == 0)
            errors.Add("A start_url kötelező.");
        else if (!SchemeRx().IsMatch(start.Trim()) || ExtractHost(start).Length == 0)
            errors.Add("A start_url érvénytelen (http:// vagy https:// kell).");
        else if (start.Trim().Length > MaxUrl)
            errors.Add("A start_url túl hosszú.");

        var siteKeys = new HashSet<string>(StringComparer.Ordinal);
        // Engedélyezett weboldalak (url_key -> cím): ezekből választható a TV panel.
        var allowedPages = new Dictionary<string, string>(StringComparer.Ordinal);
        var blockedHosts = new SortedSet<string>(StringComparer.Ordinal);
        var allowedHosts = new SortedSet<string>(StringComparer.Ordinal);

        if (Get(raw, "sites", null, out _) is not JsonArray sites)
        {
            errors.Add("A sites egy lista legyen.");
        }
        else if (sites.Count is < 1 or > MaxSites)
        {
            errors.Add($"A sites 1 és {MaxSites} közötti elemszámú legyen.");
        }
        else
        {
            var index = 0;
            foreach (var node in sites)
            {
                index++;
                if (node is not JsonObject site)
                {
                    errors.Add($"A(z) {index}. oldal nem objektum.");
                    continue;
                }
                var titleNode = Get(site, "title", null, out _);
                if (!IsString(titleNode, out var title) || Len(title.Trim()) is < 1 or > 80)
                    errors.Add($"A(z) {index}. oldal címe 1-80 karakter legyen.");
                if (!IsString(Get(site, "url", null, out _), out var url) || !SchemeRx().IsMatch(url.Trim()))
                {
                    errors.Add($"A(z) {index}. oldal webcíme érvénytelen.");
                    continue;
                }
                if (url.Trim().Length > MaxUrl || ExtractHost(url).Length == 0)
                {
                    errors.Add($"A(z) {index}. oldal webcíme érvénytelen.");
                    continue;
                }
                var allowedNode = Get(site, "allowed", JsonValue.Create(true), out _);
                var isBool = IsBool(allowedNode, out var allowed);
                if (!isBool) errors.Add($"A(z) {index}. oldal 'allowed' mezője igaz/hamis legyen.");
                var key = UrlKey(url);
                if (!siteKeys.Add(key)) errors.Add($"A(z) {index}. oldal webcíme duplikált.");
                var host = ExtractHost(url);
                if (isBool && !allowed)
                {
                    blockedHosts.Add(host);
                }
                else
                {
                    allowedHosts.Add(host);
                    allowedPages.TryAdd(key, (titleNode is null ? "" : PyStr(titleNode)).Trim());
                }
            }
        }

        var extraNode = Get(raw, "extra_domains", new JsonArray(), out _);
        if (extraNode is not JsonArray extra)
        {
            errors.Add("Az extra_domains egy lista legyen.");
        }
        else if (extra.Count > MaxExtra)
        {
            errors.Add($"Az extra_domains legfeljebb {MaxExtra} elemű lehet.");
        }
        else
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var index = 0;
            foreach (var node in extra)
            {
                index++;
                var value = IsString(node, out var d) ? ValidDomain(d) : "";
                if (value.Length == 0)
                {
                    errors.Add($"A(z) {index}. extra domain érvénytelen.");
                    continue;
                }
                if (!seen.Add(value)) errors.Add($"A(z) {index}. extra domain duplikált.");
                allowedHosts.Add(value);
            }
        }

        var hiddenNode = Get(raw, "hidden_urls", new JsonArray(), out _);
        var hiddenKeys = new HashSet<string>(StringComparer.Ordinal);
        if (hiddenNode is not JsonArray hidden)
        {
            errors.Add("A hidden_urls egy lista legyen.");
        }
        else if (hidden.Count > MaxHidden)
        {
            errors.Add($"A hidden_urls legfeljebb {MaxHidden} elemű lehet.");
        }
        else
        {
            var index = 0;
            foreach (var item in hidden)
            {
                index++;
                string url;
                string title;
                if (IsString(item, out var s))
                {
                    url = s.Trim();
                    title = "";
                }
                else if (item is JsonObject o)
                {
                    var urlNode = Get(o, "url", JsonValue.Create(""), out _);
                    if (!IsString(urlNode, out url))
                    {
                        errors.Add($"A(z) {index}. rejtett URL érvénytelen.");
                        continue;
                    }
                    var titleNode = Get(o, "title", JsonValue.Create(""), out _);
                    if (titleNode is null) title = "";
                    else if (!IsString(titleNode, out title))
                    {
                        errors.Add($"A(z) {index}. rejtett cím érvénytelen.");
                        continue;
                    }
                    if (Len(title.Trim()) > 80) errors.Add($"A(z) {index}. rejtett cím legfeljebb 80 karakter.");
                }
                else
                {
                    errors.Add($"A(z) {index}. rejtett elem string vagy objektum legyen.");
                    continue;
                }
                if (url.Trim().Length == 0 || url.Trim().Length > MaxUrl || ExtractHost(url).Length == 0)
                {
                    errors.Add($"A(z) {index}. rejtett URL érvénytelen.");
                    continue;
                }
                var key = UrlKey(url);
                if (hiddenKeys.Contains(key)) errors.Add($"A(z) {index}. rejtett URL duplikált.");
                if (siteKeys.Contains(key)) errors.Add($"A(z) {index}. rejtett URL már szerepel a weboldalak között.");
                hiddenKeys.Add(key);
                allowedHosts.Add(ExtractHost(url));
                if (SchemeRx().IsMatch(url.Trim())) allowedPages.TryAdd(key, title.Trim());
            }
        }

        foreach (var blocked in blockedHosts)
        {
            foreach (var source in allowedHosts)
            {
                if (DomainCovers(source, blocked))
                {
                    errors.Add($"A(z) {blocked} tiltott oldal domainjét a(z) {source} engedélyezés felülírja; " +
                               "a proxy domain szinten nem tud kivételt. Távolítsd el az ütközést.");
                    break;
                }
            }
        }

        if (allowedHosts.Count == 0)
        {
            errors.Add("Legalább egy engedélyezett domain kell; ha minden oldal tiltott, " +
                       "a proxy allowlist üres lenne.");
        }

        var refreshNode = Get(raw, "refresh_interval_seconds", JsonValue.Create(300), out _);
        if (!IsInt(refreshNode, out var refresh) || refresh is < 30 or > 86400)
            errors.Add("A refresh_interval_seconds 30 és 86400 közötti egész legyen.");

        var resolutionNode = Get(raw, "resolution", JsonValue.Create(""), out _);
        if (!IsString(resolutionNode, out var resolution))
            errors.Add("A felbontás szöveg legyen (pl. 1366x768).");
        else if (resolution.Trim().Length > 0 && ValidResolution(resolution).Length == 0)
            errors.Add("A felbontás formátuma ilyen legyen: 1366x768 (vagy üres).");

        errors.AddRange(ValidateTv(Get(raw, "tv", null, out _), allowedPages));
        return errors;
    }

    /// <summary>A Samsung TV osztott kijelzőjének panelei (opcionális "tv" rész).</summary>
    private static List<string> ValidateTv(JsonNode? tvNode, Dictionary<string, string> allowedPages)
    {
        if (tvNode is null) return [];
        if (tvNode is not JsonObject tv) return ["A tv rész egy objektum legyen."];
        var screensNode = Get(tv, "screens", JsonValue.Create(TvPanels), out _);
        if (!IsInt(screensNode, out var screens) || screens is < 1 or > TvPanels)
            return [$"A TV képernyőinek száma 1 és {TvPanels} közötti egész legyen."];
        if (!IsBool(Get(tv, "sound", JsonValue.Create(false), out _), out _))
            return ["A TV hang beállítása igaz/hamis legyen."];
        if (Get(tv, "panels", new JsonArray(), out _) is not JsonArray panels)
            return ["A tv.panels egy lista legyen."];
        if (panels.Count > TvPanels)
            return [$"A TV legfeljebb {TvPanels} panelt tud megjeleníteni."];

        var errors = new List<string>();
        var index = 0;
        foreach (var item in panels)
        {
            index++;
            // A nem látható (képernyőszámon túli) osztás mentéskor kiürül.
            if (item is null || index > screens) continue;
            if (item is not JsonObject o)
            {
                errors.Add($"A(z) {index}. TV panel üres vagy {{title, url}} objektum legyen.");
                continue;
            }
            var urlNode = Get(o, "url", null, out _);
            var titleNode = Get(o, "title", JsonValue.Create(""), out _);
            var title = "";
            if (!IsString(urlNode, out var url) || (titleNode is not null && !IsString(titleNode, out title)))
            {
                errors.Add($"A(z) {index}. TV panel érvénytelen.");
                continue;
            }
            if (Len(title.Trim()) > 80) errors.Add($"A(z) {index}. TV panel címe legfeljebb 80 karakter.");
            if (url.Trim().Length == 0) continue;
            if (!allowedPages.ContainsKey(UrlKey(url)))
            {
                var shown = url.Trim();
                if (shown.Length > 120) shown = shown[..120];
                errors.Add($"A(z) {index}. TV panel ({shown}) nem az engedélyezett weboldalak közül való.");
            }
        }
        return errors;
    }

    // --- normalizálás (csak sikeres ellenőrzés után) ------------------------

    public static JsonObject Normalize(JsonObject raw)
    {
        var sites = new JsonArray();
        var pages = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in raw["sites"] as JsonArray ?? [])
        {
            var site = (JsonObject)node!;
            var title = PyStr(Get(site, "title", JsonValue.Create(""), out _)).Trim();
            var url = PyStr(Get(site, "url", JsonValue.Create(""), out _)).Trim();
            var entry = new JsonObject { ["title"] = title, ["url"] = url };
            var blocked = Get(site, "allowed", JsonValue.Create(true), out _)?.GetValueKind() == JsonValueKind.False;
            if (blocked) entry["allowed"] = false;
            else pages.TryAdd(UrlKey(url), title);
            sites.Add(entry);
        }

        var extra = new JsonArray();
        foreach (var node in raw["extra_domains"] as JsonArray ?? [])
        {
            var value = IsString(node, out var d) ? ValidDomain(d) : "";
            if (value.Length > 0) extra.Add(value);
        }

        var hidden = new JsonArray();
        foreach (var item in raw["hidden_urls"] as JsonArray ?? [])
        {
            if (IsString(item, out var s))
            {
                if (s.Trim().Length > 0) hidden.Add(s.Trim());
            }
            else if (item is JsonObject o)
            {
                var url = PyStr(Get(o, "url", JsonValue.Create(""), out _)).Trim();
                var titleNode = Get(o, "title", null, out _);
                var title = (titleNode is null || titleNode.GetValueKind() is JsonValueKind.False || (IsString(titleNode, out var t0) && t0.Length == 0)
                    ? "" : PyStr(titleNode)).Trim();
                if (url.Length == 0) continue;
                if (title.Length > 0)
                {
                    hidden.Add(new JsonObject { ["title"] = title, ["url"] = url });
                    pages.TryAdd(UrlKey(url), title);
                }
                else
                {
                    hidden.Add(url);
                }
            }
        }

        var refresh = IsInt(Get(raw, "refresh_interval_seconds", JsonValue.Create(300), out _), out var r) ? r : 300;
        var result = new JsonObject
        {
            ["start_url"] = PyStr(Get(raw, "start_url", JsonValue.Create(""), out _)).Trim(),
            ["sites"] = sites,
            ["extra_domains"] = extra,
            ["hidden_urls"] = hidden,
            ["refresh_interval_seconds"] = (int)refresh,
            ["resolution"] = ValidResolution(PyStr(Get(raw, "resolution", JsonValue.Create(""), out _))),
        };
        // A "tv" rész csak akkor kerül a fájlba, ha van (vagy volt) beállítva.
        if (Get(raw, "tv", null, out _) is { } tv) result["tv"] = NormalizeTv(tv, pages);
        return result;
    }

    private static JsonObject NormalizeTv(JsonNode tvNode, Dictionary<string, string> pages)
    {
        var tv = tvNode as JsonObject ?? [];
        var screens = IsInt(Get(tv, "screens", JsonValue.Create(TvPanels), out _), out var sc) ? sc : TvPanels;
        var source = Get(tv, "panels", new JsonArray(), out _) as JsonArray ?? [];
        var panels = new JsonArray();
        for (var index = 0; index < TvPanels; index++)
        {
            var item = index < source.Count && index < screens ? source[index] : null;
            var url = item is JsonObject o ? Truthy(o["url"]).Trim() : "";
            if (url.Length == 0)
            {
                panels.Add(null);
                continue;
            }
            var title = Truthy(((JsonObject)item!)["title"]).Trim();
            if (title.Length == 0) title = pages.GetValueOrDefault(UrlKey(url), "");
            panels.Add(new JsonObject { ["title"] = title.Length > 0 ? title : url, ["url"] = url });
        }
        var sound = Get(tv, "sound", JsonValue.Create(false), out _)?.GetValueKind() == JsonValueKind.True;
        return new JsonObject { ["screens"] = (int)screens, ["sound"] = sound, ["panels"] = panels };
    }

    /// <summary>Python <c>str(x or "")</c>.</summary>
    private static string Truthy(JsonNode? n) =>
        n is null || n.GetValueKind() is JsonValueKind.False || (IsString(n, out var s) && s.Length == 0) ? "" : PyStr(n);

    /// <summary>A GitHubra kerülő szöveg: 2 szóközös behúzás, ékezetek escape nélkül, záró sortörés.</summary>
    public static string ToFileText(JsonObject config) =>
        config.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }) + "\n";
}
