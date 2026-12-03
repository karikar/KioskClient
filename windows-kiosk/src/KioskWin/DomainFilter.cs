namespace KioskWin;

/// <summary>
/// Domain-szintű allowlist, a Debian tinyproxy szűrő szabályaival:
/// <c>example.com</c> = az apex és minden aldomain, <c>*.example.com</c> = csak az aldomainek.
/// </summary>
internal sealed class DomainFilter
{
    /// <summary>A kiosk saját (virtuális) hostjai; ezek mindig elérhetők.</summary>
    public const string AppHost = "kiosk.example";
    public const string FilesHost = "files.kiosk.example";

    private readonly HashSet<string> _exact = new(StringComparer.Ordinal);
    private readonly List<string> _subOnly = [];

    public DomainFilter(IEnumerable<string> domains)
    {
        foreach (var raw in domains)
        {
            var d = raw.Trim().ToLowerInvariant().TrimEnd('.');
            if (d.Length == 0) continue;
            if (d.StartsWith("*.", StringComparison.Ordinal)) _subOnly.Add(d[2..]);
            else _exact.Add(d);
        }
    }

    public int Count => _exact.Count + _subOnly.Count;

    public static bool IsInternalHost(string host) =>
        host.Equals(AppHost, StringComparison.OrdinalIgnoreCase) ||
        host.Equals(FilesHost, StringComparison.OrdinalIgnoreCase);

    public bool IsAllowedHost(string host)
    {
        host = host.Trim().ToLowerInvariant().TrimEnd('.');
        if (host.Length == 0) return false;
        if (IsInternalHost(host)) return true;

        // Felfelé haladva minden szülő-domaint megnézünk: a.b.example.com → b.example.com → example.com
        if (_exact.Contains(host)) return true;
        for (var i = host.IndexOf('.'); i >= 0; i = host.IndexOf('.', i + 1))
        {
            var parent = host[(i + 1)..];
            if (_exact.Contains(parent)) return true;
            if (_subOnly.Contains(parent)) return true;
        }
        return false;
    }

    /// <summary>
    /// Mehet-e a kérés? A http(s) címeknél a host számít; a böngésző belső
    /// címei (about:, data:, blob:) engedettek, minden más séma tiltott.
    /// </summary>
    public bool IsAllowedUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return uri.Scheme switch
        {
            "http" or "https" or "ws" or "wss" => IsAllowedHost(uri.IdnHost),
            "about" or "data" or "blob" => true,
            _ => false,
        };
    }
}
