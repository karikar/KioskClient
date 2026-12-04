using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace KioskWin;

internal sealed record DiscoveredDomain(
    [property: JsonPropertyName("domain")] string Domain,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("samples")] List<string> Samples);

internal sealed record DiscoveryResult(
    [property: JsonPropertyName("site")] string Site,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("domains")] List<DiscoveredDomain> Domains);

/// <summary>
/// Egy weboldal külső domainjeinek keresése (CDN, API, képek), hogy az admin
/// egy kattintással az Extra domainekhez adhassa őket – a <c>kiosk-admin-ui.py</c>
/// <c>discover_site</c> függvényének és <c>AssetParser</c>-ének megfelelője.
/// </summary>
internal static partial class SiteDiscovery
{
    public const int MaxBytes = 2 * 1024 * 1024;
    public const int MaxCss = 8;
    public const int MaxDomains = 100;

    private static readonly HashSet<string> NoiseHosts = new(StringComparer.Ordinal)
    {
        "w3.org", "schema.org", "purl.org", "xmlns.com", "ogp.me", "localhost", "127.0.0.1", "::1",
    };

    [GeneratedRegex(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase)] private static partial Regex AbsUrlRx();
    [GeneratedRegex(@"url\(\s*[""']?([^""')\s]+)", RegexOptions.IgnoreCase)] private static partial Regex CssUrlRx();
    [GeneratedRegex(@"@import\s+(?:url\()?[""']?([^""')\s;]+)", RegexOptions.IgnoreCase)] private static partial Regex CssImportRx();
    [GeneratedRegex(@"<(script|style)\b[^>]*>(.*?)</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex RawTextRx();
    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)] private static partial Regex CommentRx();
    [GeneratedRegex(@"<([a-zA-Z][a-zA-Z0-9:-]*)((?:\s+[^\s=/>]+(?:\s*=\s*(?:""[^""]*""|'[^']*'|[^\s>]+))?)*)\s*/?>", RegexOptions.Singleline)] private static partial Regex TagRx();
    [GeneratedRegex(@"([^\s=/>]+)(?:\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+)))?", RegexOptions.Singleline)] private static partial Regex AttrRx();
    [GeneratedRegex("^(data|blob|javascript|mailto|tel):", RegexOptions.IgnoreCase)] private static partial Regex SkipSchemeRx();

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:128.0) Gecko/20100101 Firefox/128.0");
        c.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        c.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "hu,en;q=0.8");
        return c;
    }

    /// <summary>A HTML-ben hivatkozott címek (és a stíluslapok) – az AssetParser szabályai.</summary>
    internal static (HashSet<string> Urls, HashSet<string> Css) Parse(string html)
    {
        var urls = new HashSet<string>(StringComparer.Ordinal);
        var css = new HashSet<string>(StringComparer.Ordinal);

        void Add(string? value)
        {
            value = (value ?? "").Trim();
            if (value.Length > 0) urls.Add(value);
        }

        void AddCss(string text)
        {
            foreach (Match m in CssUrlRx().Matches(text)) Add(m.Groups[1].Value.Trim('"', '\''));
            foreach (Match m in CssImportRx().Matches(text)) Add(m.Groups[1].Value.Trim('"', '\''));
        }

        html = CommentRx().Replace(html, "");
        // A <script>/<style> tartalma nyers szöveg: abból csak címek jönnek, tagek nem.
        var stripped = RawTextRx().Replace(html, m =>
        {
            var body = m.Groups[2].Value;
            if (m.Groups[1].Value.Equals("script", StringComparison.OrdinalIgnoreCase))
            {
                foreach (Match u in AbsUrlRx().Matches(body)) Add(u.Value);
            }
            else
            {
                AddCss(body);
            }
            var open = m.Value[..(m.Value.IndexOf('>') + 1)];
            return open + "</" + m.Groups[1].Value + ">";
        });

        foreach (Match tagMatch in TagRx().Matches(stripped))
        {
            var tag = tagMatch.Groups[1].Value.ToLowerInvariant();
            var a = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match am in AttrRx().Matches(tagMatch.Groups[2].Value))
            {
                var key = am.Groups[1].Value.ToLowerInvariant();
                var raw = am.Groups[2].Success ? am.Groups[2].Value : am.Groups[3].Success ? am.Groups[3].Value : am.Groups[4].Value;
                a[key] = WebUtility.HtmlDecode(raw);
            }
            string Attr(string key) => a.TryGetValue(key, out var v) ? v : "";

            switch (tag)
            {
                case "script":
                    if (Attr("src").Length > 0) Add(Attr("src"));
                    break;
                case "link":
                    var href = Attr("href");
                    if (href.Length > 0)
                    {
                        Add(href);
                        var rel = Attr("rel").ToLowerInvariant();
                        if (rel.Contains("stylesheet") || href.Split('?')[0].ToLowerInvariant().EndsWith(".css")) css.Add(href);
                    }
                    break;
                case "img" or "source":
                    foreach (var key in new[] { "src", "data-src", "data-url", "data-original" }) if (Attr(key).Length > 0) Add(Attr(key));
                    if (Attr("srcset").Length > 0)
                    {
                        foreach (var part in Attr("srcset").Split(','))
                        {
                            var candidate = part.Trim().Split(' ')[0];
                            if (candidate.Length > 0) Add(candidate);
                        }
                    }
                    break;
                case "iframe" or "embed" or "track" or "audio" or "video" or "input":
                    foreach (var key in new[] { "src", "poster", "data-src", "data-url" }) if (Attr(key).Length > 0) Add(Attr(key));
                    break;
                case "object":
                    if (Attr("data").Length > 0) Add(Attr("data"));
                    break;
                case "form":
                    if (Attr("action").Length > 0) Add(Attr("action"));
                    break;
                case "use":
                    foreach (var key in new[] { "href", "xlink:href" }) if (Attr(key).Length > 0) Add(Attr(key));
                    break;
                case "base":
                    if (Attr("href").Length > 0) Add(Attr("href"));
                    break;
                case "meta":
                    var prop = (Attr("property").Length > 0 ? Attr("property") : Attr("name")).ToLowerInvariant();
                    if (prop is "og:image" or "twitter:image" && Attr("content").Length > 0) Add(Attr("content"));
                    break;
            }
            if (Attr("style").Length > 0) AddCss(Attr("style"));
        }
        return (urls, css);
    }

    private static string NormHost(string? value)
    {
        var host = (value ?? "").Trim().ToLowerInvariant().TrimEnd('.');
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    private static bool SameSite(string host, string siteHost)
    {
        var h = NormHost(host);
        var s = NormHost(siteHost);
        if (h.Length == 0 || s.Length == 0) return false;
        return h == s || h.EndsWith("." + s, StringComparison.Ordinal) || s.EndsWith("." + h, StringComparison.Ordinal);
    }

    /// <summary>A HTML (és a letöltött CSS-ek) alapján a külső domainek listája.</summary>
    internal static DiscoveryResult Analyze(string html, string finalUrl, string siteHost, Func<string, (string Text, string Url)?>? fetchCss = null)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var samples = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        void Consider(string raw, string baseUrl)
        {
            raw = raw.Trim();
            if (raw.Length == 0 || raw.StartsWith('#')) return;
            if (raw.StartsWith("//", StringComparison.Ordinal)) raw = "https:" + raw;
            if (SkipSchemeRx().IsMatch(raw)) return;
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var b) || !Uri.TryCreate(b, raw, out var abs)) return;
            if (abs.Scheme is not ("http" or "https")) return;
            var host = NormHost(abs.Host);
            if (host.Length == 0 || host.Contains(':') || NoiseHosts.Contains(host)) return;
            if (SameSite(host, siteHost) || !host.Contains('.')) return;
            counts[host] = counts.GetValueOrDefault(host) + 1;
            var bucket = samples.TryGetValue(host, out var l) ? l : samples[host] = [];
            if (bucket.Count < 3)
            {
                var text = abs.ToString();
                bucket.Add(text.Length > 300 ? text[..300] : text);
            }
        }

        var (urls, css) = Parse(html);
        foreach (var raw in urls) Consider(raw, finalUrl);

        if (fetchCss != null)
        {
            var deadline = DateTime.UtcNow.AddSeconds(20);
            foreach (var raw in css.Take(MaxCss))
            {
                if (DateTime.UtcNow > deadline) break;
                if (!Uri.TryCreate(new Uri(finalUrl), raw, out var cssUri) || cssUri.Scheme is not ("http" or "https")) continue;
                if (fetchCss(cssUri.ToString()) is not { } fetched) continue;
                foreach (Match m in CssUrlRx().Matches(fetched.Text)) Consider(m.Groups[1].Value.Trim('"', '\''), fetched.Url);
                foreach (Match m in CssImportRx().Matches(fetched.Text)) Consider(m.Groups[1].Value.Trim('"', '\''), fetched.Url);
            }
        }

        var domains = counts.OrderBy(x => x.Key, StringComparer.Ordinal)
            .Take(MaxDomains)
            .Select(x => new DiscoveredDomain(x.Key, x.Value, samples.GetValueOrDefault(x.Key, [])))
            .ToList();
        return new DiscoveryResult(siteHost, finalUrl, domains);
    }

    public static async Task<DiscoveryResult> DiscoverAsync(string url)
    {
        var value = url.Trim();
        if (!Regex.IsMatch(value, "^https?://", RegexOptions.IgnoreCase))
            throw new AdminException("A külső domainek kereséséhez teljes http(s) cím kell.");
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || uri.Host.Length == 0)
            throw new AdminException("Érvénytelen cím.");
        var (html, finalUrl) = await FetchAsync(value, TimeSpan.FromSeconds(15));
        return Analyze(html, finalUrl, NormHost(uri.Host), cssUrl =>
        {
            try
            {
                return FetchAsync(cssUrl, TimeSpan.FromSeconds(6)).GetAwaiter().GetResult();
            }
            catch (AdminException)
            {
                return null;
            }
        });
    }

    private static async Task<(string Text, string Url)> FetchAsync(string url, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        HttpResponseMessage resp;
        try
        {
            resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new AdminException($"A céloldal nem érhető el: {ex.Message}");
        }
        using (resp)
        {
            var code = (int)resp.StatusCode;
            if (code is 401 or 403 or 429)
            {
                throw new AdminException(
                    $"A céloldal HTTP {code}-at adott (botvédelem/Cloudflare). " +
                    "A domainkeresés nem tud a challenge-en átmenni; vedd fel kézzel az Extra domaineket.");
            }
            if (!resp.IsSuccessStatusCode) throw new AdminException($"A céloldal HTTP {code} hibát adott.");
            var finalUrl = resp.RequestMessage?.RequestUri?.ToString() ?? url;
            await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            var buffer = new byte[MaxBytes];
            var read = 0;
            int n;
            while (read < buffer.Length && (n = await stream.ReadAsync(buffer.AsMemory(read), cts.Token).ConfigureAwait(false)) > 0)
            {
                read += n;
            }
            Encoding enc;
            try
            {
                enc = resp.Content.Headers.ContentType?.CharSet is { Length: > 0 } cs ? Encoding.GetEncoding(cs.Trim('"')) : Encoding.UTF8;
            }
            catch (ArgumentException)
            {
                enc = Encoding.UTF8;
            }
            return (enc.GetString(buffer, 0, read), finalUrl);
        }
    }
}
