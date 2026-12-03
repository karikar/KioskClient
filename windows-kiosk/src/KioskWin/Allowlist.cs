using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace KioskWin;

internal sealed record Site(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("allowed")] bool Allowed);

/// <summary>A normalizált allowlist – ugyanaz a szerkezet, mint a Debian kiosk <c>state/allowlist.json</c>-ja.</summary>
internal sealed class NormalizedAllowlist
{
    [JsonPropertyName("version")] public int Version { get; set; } = 1;
    [JsonPropertyName("start_url")] public string StartUrl { get; set; } = "";
    [JsonPropertyName("refresh_interval_seconds")] public double RefreshIntervalSeconds { get; set; } = 300;
    [JsonPropertyName("resolution")] public string Resolution { get; set; } = "";
    [JsonPropertyName("sites")] public List<Site> Sites { get; set; } = [];
    [JsonPropertyName("domains")] public List<string> Domains { get; set; } = [];
    [JsonPropertyName("hidden_domains")] public List<string> HiddenDomains { get; set; } = [];
    [JsonPropertyName("site_count")] public int SiteCount { get; set; }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static NormalizedAllowlist? FromJson(string json) =>
        JsonSerializer.Deserialize<NormalizedAllowlist>(json, JsonOptions);
}

internal sealed class AllowlistException(string message) : Exception(message);

/// <summary>
/// A <c>debian-kiosk/lib/allowlist.jq</c> és a <c>validate_allowlist</c> pontos
/// megfelelője: az A ("örökölt") és B ("sites") sémát is elfogadja.
/// </summary>
internal static partial class AllowlistNormalizer
{
    public const int MaxSites = 300;

    [GeneratedRegex(@"^https?://(?<h>[^/:?#]+)")] private static partial Regex HostRx();
    [GeneratedRegex(@"^https?://[^\s""<>]+$")] private static partial Regex ValidUrlRx();
    [GeneratedRegex(@"^https?://")] private static partial Regex SchemeRx();
    [GeneratedRegex(@"^https?://[^/:?#]+")] private static partial Regex UrlWithHostRx();
    [GeneratedRegex(@"^[A-Za-z0-9*][A-Za-z0-9.*-]*$")] private static partial Regex BareHostInputRx();
    [GeneratedRegex(@"^[a-z0-9*][a-z0-9.*-]*$")] private static partial Regex DomainRx();
    [GeneratedRegex(@"^[A-Za-z0-9*._-]+$")] private static partial Regex LegacyBareRx();
    [GeneratedRegex(@"^[0-9]{3,4}x[0-9]{3,4}$")] private static partial Regex ResolutionRx();

    public static NormalizedAllowlist Normalize(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(StripBom(json));
        }
        catch (JsonException ex)
        {
            throw new AllowlistException($"Nem érvényes JSON: {ex.Message}");
        }
        var input = root as JsonObject ?? new JsonObject();

        // 1) explicit "sites"
        var explicitSites = new List<Site>();
        if (input["sites"] is JsonArray sitesArr)
        {
            foreach (var node in sitesArr)
            {
                if (node is not JsonObject o) continue;
                bool allowed = o["allowed"] switch
                {
                    null => true,
                    JsonValue v when v.GetValueKind() == JsonValueKind.True => true,
                    JsonValue v when v.GetValueKind() == JsonValueKind.False => false,
                    _ => throw new AllowlistException("a sites[].allowed csak igaz/hamis lehet"),
                };
                explicitSites.Add(new Site(Str(Alt(o["title"])).Trim(), Str(Alt(o["url"])).Trim(), allowed));
            }
        }

        // 2) örökölt listák
        var legacyAll = new List<string>();
        foreach (var key in new[] { "allowed_prefixes", "allowed_domains" })
        {
            if (input[key] is not JsonArray arr) continue;
            foreach (var n in arr)
            {
                if (n is JsonValue v && v.GetValueKind() == JsonValueKind.String)
                {
                    var t = v.GetValue<string>().Trim();
                    if (t.Length > 0) legacyAll.Add(t);
                }
            }
        }
        var legacyUrls = legacyAll.Where(x => SchemeRx().IsMatch(x)).ToList();
        var legacyBare = legacyAll.Where(x => !SchemeRx().IsMatch(x) && LegacyBareRx().IsMatch(x)).ToList();

        var combined = explicitSites.Concat(legacyUrls.Select(u => new Site("", u, true)));

        // 3) szűrés, cím-generálás, duplikátumok (első nyer)
        var sites0 = new List<Site>();
        foreach (var s in combined)
        {
            if (!ValidUrlRx().IsMatch(s.Url)) continue;
            string? title = s.Title.Length == 0 ? TitleFor(s.Url) : Substr(s.Title, 80);
            if (title == null) continue;
            if (sites0.Any(x => x.Url == s.Url)) continue;
            sites0.Add(s with { Title = title });
        }

        // 4) start_url
        var start0 = Str(Alt(input["start_url"])).Trim();
        var sites = sites0;
        if (start0.Length > 0 && !sites0.Any(x => x.Url == start0))
        {
            var startKey = HostKey(start0);
            var byHost = startKey == null ? -1 : sites0.FindIndex(x => HostKey(x.Url) == startKey);
            if (byHost >= 0)
            {
                sites = [.. sites0];
                sites[byHost] = sites[byHost] with { Url = start0 };
            }
            else if (TitleFor(start0) is { } startTitle)
            {
                sites = [new Site(startTitle, start0, true), .. sites0];
            }
        }

        // 5) domainlista
        var hidden = new List<string>();
        if (input["hidden_urls"] is JsonArray hiddenArr)
        {
            foreach (var n in hiddenArr)
            {
                if (HiddenHost(n) is { } h) hidden.Add(h);
            }
        }

        var domainsRaw = new List<string>();
        domainsRaw.AddRange(sites.Where(x => x.Allowed).Select(x => HostKey(x.Url) ?? ""));
        domainsRaw.AddRange(legacyBare.Select(StripWww));
        if (input["extra_domains"] is JsonArray extraArr)
        {
            foreach (var n in extraArr)
            {
                var d = StripWww(Str(n).Trim().ToLowerInvariant());
                if (d.Length > 0) domainsRaw.Add(d);
            }
        }
        domainsRaw.AddRange(hidden);

        var blocked = sites.Where(x => !x.Allowed).Select(x => HostKey(x.Url) ?? "").ToHashSet(StringComparer.Ordinal);

        double refresh = 300;
        if (input["refresh_interval_seconds"] is JsonValue rv && rv.GetValueKind() == JsonValueKind.Number)
        {
            var r = rv.GetValue<double>();
            if (r >= 30) refresh = r;
        }

        return new NormalizedAllowlist
        {
            StartUrl = start0.Length > 0 ? start0 : (sites.FirstOrDefault()?.Url ?? ""),
            RefreshIntervalSeconds = refresh,
            Resolution = Str(Alt(input["resolution"])).Trim(),
            Sites = sites,
            Domains = UniqueSorted(domainsRaw).Where(d => !blocked.Contains(d)).ToList(),
            HiddenDomains = UniqueSorted(hidden).Where(d => !blocked.Contains(d)).ToList(),
            SiteCount = sites.Count,
        };
    }

    /// <summary>A <c>validate_allowlist</c> (lib/common.sh) szabályai; hiba esetén kivétel.</summary>
    public static void Validate(NormalizedAllowlist a)
    {
        if (a.Sites.Count < 1) throw new AllowlistException("Nincs egyetlen érvényes oldal sem.");
        if (a.Sites.Count > MaxSites) throw new AllowlistException($"Legfeljebb {MaxSites} oldal lehet.");
        if (!SchemeRx().IsMatch(a.StartUrl)) throw new AllowlistException("A start_url nem http(s) cím.");
        if (a.Sites.Select(s => s.Url).Distinct().Count() != a.Sites.Count) throw new AllowlistException("Ismétlődő webcím.");
        foreach (var s in a.Sites)
        {
            if (!ValidUrlRx().IsMatch(s.Url) || s.Url.Length > 2048) throw new AllowlistException($"Hibás webcím: {s.Url}");
            if (s.Title.Length is < 1 or > 80) throw new AllowlistException($"Hibás cím: {s.Url}");
        }
        if (a.RefreshIntervalSeconds is < 30 or > 86400) throw new AllowlistException("A refresh_interval_seconds 30–86400 lehet.");
        if (a.Resolution.Length > 0 && !ResolutionRx().IsMatch(a.Resolution)) throw new AllowlistException("Hibás resolution.");
        if (a.Domains.Count < 1) throw new AllowlistException("Nincs engedélyezett domain.");
        foreach (var d in a.Domains)
        {
            if (d.Length is < 1 or > 253 || !DomainRx().IsMatch(d)) throw new AllowlistException($"Hibás domain: {d}");
        }
    }

    // --- segédfüggvények (a jq def-ek megfelelői) -----------------------------

    internal static string StripBom(string s) => s.Length > 0 && s[0] == '﻿' ? s[1..] : s;

    /// <summary>jq <c>//</c>: a null és a false helyett üres.</summary>
    private static JsonNode? Alt(JsonNode? n) =>
        n is JsonValue v && v.GetValueKind() == JsonValueKind.False ? null : n;

    /// <summary>jq <c>s</c>: csak a string marad, minden más üres.</summary>
    private static string Str(JsonNode? n) =>
        n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : "";

    private static string Substr(string s, int max)
    {
        // A jq .[0:n] kódpontokra vág, nem UTF-16 egységekre.
        var runes = s.EnumerateRunes().Take(max);
        return string.Concat(runes.Select(r => r.ToString()));
    }

    internal static string? HostOf(string url)
    {
        var m = HostRx().Match(url);
        if (!m.Success) return null;
        var h = m.Groups["h"].Value.ToLowerInvariant();
        return h.EndsWith('.') ? h[..^1] : h;
    }

    private static string StripWww(string s) => s.StartsWith("www.", StringComparison.Ordinal) ? s[4..] : s;

    internal static string? HostKey(string url) => HostOf(url) is { } h ? StripWww(h) : null;

    private static string? HiddenHost(JsonNode? n)
    {
        var value = (n is JsonObject o ? Str(Alt(o["url"])) : Str(n)).Trim();
        string? host = null;
        if (UrlWithHostRx().IsMatch(value))
        {
            host = HostKey(value);
        }
        else if (BareHostInputRx().IsMatch(value))
        {
            var lc = value.ToLowerInvariant();
            if (lc.EndsWith('.')) lc = lc[..^1];
            host = StripWww(lc);
        }
        return host != null && DomainRx().IsMatch(host) ? host : null;
    }

    private static string PathOf(string url)
    {
        var p = Regex.Replace(url, @"^https?://[^/]*", "");
        p = Regex.Replace(p, @"[?#].*$", "", RegexOptions.Singleline);
        return Regex.Replace(p, "/+$", "");
    }

    private static string Humanize(string seg)
    {
        var t = Regex.Replace(seg, @"[_\-]+", " ");
        t = Regex.Replace(t, @"\.(html?|php|aspx?|jsp|cgi)$", "");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        t = Substr(t, 30);
        return string.Join(" ", t.Split(' ')
            .Where(w => w.Length > 0)
            .Select(w => (w[0] is >= 'a' and <= 'z' ? char.ToUpperInvariant(w[0]) : w[0]) + w[1..]));
    }

    private static bool LooksGenerated(string seg) =>
        Regex.IsMatch(seg, "[0-9a-fA-F]{16,}") || Regex.IsMatch(seg, "^[0-9]{6,}$") || seg.EnumerateRunes().Count() > 28;

    private static readonly HashSet<string> BoringSegments =
        ["", "index", "index.html", "index.php", "home", "main", "default.aspx"];

    internal static string? TitleFor(string url)
    {
        var b = HostKey(url);
        if (b == null) return null;
        var seg = PathOf(url).Split('/').LastOrDefault(x => x.Length > 0) ?? "";
        if (BoringSegments.Contains(seg.ToLowerInvariant()) || LooksGenerated(seg)) return b;
        return $"{b} - {Humanize(seg)}";
    }

    private static IEnumerable<string> UniqueSorted(IEnumerable<string> items) =>
        items.Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
}
