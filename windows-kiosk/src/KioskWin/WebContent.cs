using System.Globalization;
using System.Text;

namespace KioskWin;

/// <summary>
/// A helyi oldalak (kezdőlap, dokumentumlista, tiltott oldal) előállítása a
/// <c>web</c> mappába. A WebView2 ezt <c>https://kiosk.example/</c> címen
/// szolgálja ki, a dokumentumokat pedig <c>https://files.kiosk.example/</c> alatt.
/// A stílus, az óra/névnap és a témaváltó ugyanaz, mint a Debian kioskon.
/// </summary>
internal static class WebContent
{
    public const string StartPath = "start.html";
    public const string DocsPath = "docs/index.html";
    public const string BlockedPath = "blocked.html";

    public static string StartUrl => $"https://{DomainFilter.AppHost}/{StartPath}";
    public static string DocsUrl => $"https://{DomainFilter.AppHost}/{DocsPath}";

    public static string BlockedUrl(string target) =>
        $"https://{DomainFilter.AppHost}/{BlockedPath}?url={Uri.EscapeDataString(target)}";

    private static readonly string[] StaticFiles = ["style.css", "clock.js", "theme.js", "win.js", "blocked.html"];

    public static readonly IReadOnlyDictionary<string, string> DocTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "PDF", [".txt"] = "Szöveg", [".md"] = "Szöveg",
        [".jpg"] = "Kép", [".jpeg"] = "Kép", [".png"] = "Kép", [".gif"] = "Kép",
        [".webp"] = "Kép", [".svg"] = "Kép", [".bmp"] = "Kép",
        [".mp4"] = "Videó", [".m4v"] = "Videó", [".webm"] = "Videó", [".ogv"] = "Videó", [".mov"] = "Videó",
        [".mkv"] = "Videó", [".avi"] = "Videó",
        [".mp3"] = "Hang", [".wav"] = "Hang", [".m4a"] = "Hang", [".ogg"] = "Hang",
    };

    /// <summary>A beágyazott stílus- és szkriptfájlok kiírása (induláskor).</summary>
    public static void WriteStaticFiles(string webDir)
    {
        var asm = typeof(WebContent).Assembly;
        foreach (var name in StaticFiles)
        {
            using var stream = asm.GetManifestResourceStream("web/" + name)
                ?? throw new InvalidOperationException($"Hiányzó beágyazott fájl: web/{name}");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            Paths.WriteAtomic(Path.Combine(webDir, name), reader.ReadToEnd());
        }
    }

    public static void RenderStart(string webDir, NormalizedAllowlist allowlist, string siteName, DateTime now)
    {
        Paths.WriteAtomic(Path.Combine(webDir, StartPath), BuildStart(allowlist, siteName, now));
    }

    public static void RenderDocs(string webDir, string docsDir)
    {
        Paths.WriteAtomic(Path.Combine(webDir, DocsPath), BuildDocs(docsDir));
    }

    internal static string BuildStart(NormalizedAllowlist allowlist, string siteName, DateTime now)
    {
        var sb = new StringBuilder();
        var name = Html(siteName);
        sb.Append($$"""
            <!DOCTYPE html>
            <html lang="hu">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{name}} - Kezdőlap</title>
            <link rel="stylesheet" href="style.css">
            <script src="theme.js"></script>
            </head>
            <body class="page-home">
            <header class="topbar">
              <button class="theme-toggle" id="theme-toggle" type="button"
                      title="Sötét téma" aria-label="Sötét téma" aria-pressed="false">🌙</button>
              <div class="brand">{{name}}</div>
              <form class="address" id="address-form" autocomplete="off">
                <input id="address" type="text" inputmode="url" spellcheck="false"
                       placeholder="Weboldal címe…" aria-label="Weboldal címe">
                <button type="submit">Ugrás</button>
              </form>
              <button class="pin-unlock" id="unlock-btn" type="button"
                      title="Szabad böngészés PIN-nel" aria-label="Szabad böngészés PIN-nel">
                <svg viewBox="0 0 24 24" aria-hidden="true">
                  <rect x="5" y="11" width="14" height="9" rx="2"></rect>
                  <path d="M8 11V8a4 4 0 0 1 8 0v3"></path>
                </svg>
                PIN
              </button>
              <button class="pin-unlock lock-now" id="lock-btn" type="button"
                      title="Böngészés azonnali lezárása" aria-label="Böngészés azonnali lezárása">
                <svg viewBox="0 0 24 24" aria-hidden="true">
                  <rect x="5" y="11" width="14" height="9" rx="2"></rect>
                  <path d="M8 11V8a4 4 0 0 1 8 0v3"></path>
                  <path d="M12 15v2"></path>
                </svg>
              </button>
              <div class="clock" id="clock">--:--</div>
            </header>
            <div class="unlock-toast" id="unlock-toast" role="status" hidden></div>
            <main class="grid">

            """);
        foreach (var s in allowlist.Sites)
        {
            var url = Html(s.Url);
            sb.Append($"<a class=\"tile{(s.Allowed ? "" : " tile-blocked")}\" href=\"{url}\" data-url=\"{url}\" rel=\"noreferrer\">\n");
            sb.Append($"  <span class=\"tile-title\">{Html(s.Title)}</span>\n");
            sb.Append($"  <span class=\"tile-url\">{url}</span>\n");
            if (!s.Allowed) sb.Append("  <span class=\"tile-lock\" title=\"PIN-nel nyitható meg\">PIN</span>\n");
            sb.Append("</a>\n");
        }
        sb.Append($$"""
            <a class="tile tile-docs" href="{{DocsPath}}">
              <span class="tile-title">Helyi dokumentumok</span>
              <span class="tile-url">PDF &middot; kép &middot; videó &middot; hang</span>
            </a>
            </main>
            <footer class="footer">
              {{name}} &middot; {{now:yyyy-MM-dd}} &middot; <span class="version" id="kiosk-version">verzió {{Html(AppInfo.Version)}} (Windows)</span>
            </footer>
            <script src="clock.js"></script>
            <script src="win.js"></script>
            </body>
            </html>

            """);
        return sb.ToString();
    }

    internal static string BuildDocs(string docsDir)
    {
        var sb = new StringBuilder();
        sb.Append("""
            <!DOCTYPE html>
            <html lang="hu">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Dokumentumok</title>
            <link rel="stylesheet" href="../style.css">
            <script src="../theme.js"></script>
            </head>
            <body class="page-docs">
            <header class="docs-head">
              <button class="theme-toggle" id="theme-toggle" type="button"
                      title="Sötét téma" aria-label="Sötét téma" aria-pressed="false">🌙</button>
              <a class="back" href="../start.html">&#8592; Kezdőlap</a>
              <div class="brand">Dokumentumok</div>
              <div class="clock" id="clock">--:--</div>
            </header>
            <main class="docs">

            """);

        var files = Directory.Exists(docsDir)
            ? new DirectoryInfo(docsDir).EnumerateFiles()
                .Where(f => DocTypes.ContainsKey(f.Extension) && (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .OrderByDescending(f => f.LastWriteTime)
                .ToList()
            : [];

        foreach (var f in files)
        {
            var badge = Html(DocTypes[f.Extension]);
            var url = Html($"https://{DomainFilter.FilesHost}/{Uri.EscapeDataString(f.Name)}");
            var fileName = Html(f.Name);
            var meta = $"{Html(HumanSize(f.Length))} &middot; {f.LastWriteTime:yyyy-MM-dd HH:mm}";
            switch (DocTypes[f.Extension])
            {
                case "Videó":
                    sb.Append("<article class=\"doc doc-video-wrap\">\n");
                    sb.Append($"  <video class=\"doc-video\" controls preload=\"metadata\" src=\"{url}\"></video>\n");
                    sb.Append($"  <span class=\"doc-badge\">{badge}</span>\n  <span class=\"doc-name\">{fileName}</span>\n");
                    sb.Append($"  <span class=\"doc-meta\">{meta}</span>\n</article>\n");
                    break;
                case "Hang":
                    sb.Append("<article class=\"doc\">\n");
                    sb.Append($"  <audio controls preload=\"metadata\" src=\"{url}\" style=\"width:100%\"></audio>\n");
                    sb.Append($"  <span class=\"doc-badge\">{badge}</span>\n  <span class=\"doc-name\">{fileName}</span>\n");
                    sb.Append("</article>\n");
                    break;
                default:
                    sb.Append($"<a class=\"doc\" href=\"{url}\">\n");
                    sb.Append($"  <span class=\"doc-badge\">{badge}</span>\n  <span class=\"doc-name\">{fileName}</span>\n");
                    sb.Append($"  <span class=\"doc-meta\">{meta}</span>\n</a>\n");
                    break;
            }
        }

        if (files.Count == 0)
        {
            sb.Append($"""
                <p class="empty">
                  <strong>Még nincs dokumentum.</strong><br>
                  Másold a fájlokat ide: {Html(docsDir)}
                </p>

                """);
        }

        sb.Append("""
            </main>
            <script src="../clock.js"></script>
            <script src="../win.js"></script>
            </body>
            </html>

            """);
        return sb.ToString();
    }

    private static string HumanSize(long bytes)
    {
        var hu = CultureInfo.GetCultureInfo("hu-HU");
        return bytes switch
        {
            >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", hu) + " GB",
            >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0.0", hu) + " MB",
            >= 1L << 10 => (bytes / (double)(1L << 10)).ToString("0", hu) + " kB",
            _ => bytes + " B",
        };
    }

    internal static string Html(string s) => s
        .Replace("&", "&amp;")
        .Replace("<", "&lt;")
        .Replace(">", "&gt;")
        .Replace("\"", "&quot;")
        .Replace("'", "&#39;");
}
