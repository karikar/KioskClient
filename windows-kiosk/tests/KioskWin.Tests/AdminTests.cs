using System.Text.Json.Nodes;
using KioskWin;

namespace KioskWin.Tests;

/// <summary>
/// Az admin felület Windowsos háttere: a debian-kiosk/tests/admin-ui-test.sh
/// mentési, TV- és domainkeresési eseteinek megfelelői, plusz a dokumentum-
/// feldolgozás és az USB útvonal-védelem.
/// </summary>
public class AdminTests
{
    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "debian-kiosk"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("A repó gyökere nem található");
        }
    }

    private static JsonObject Obj(string json) => JsonNode.Parse(json)!.AsObject();

    private const string SaveJson = """
        {
          "start_url": "https://uj.example.org/",
          "sites": [
            { "title": "Új oldal", "url": "https://uj.example.org/", "allowed": false }
          ],
          "extra_domains": ["cdn.uj.hu"],
          "hidden_urls": [
            { "title": "Rejtett", "url": "https://rejtett.example.org/" },
            "https://raw.example.org/"
          ],
          "refresh_interval_seconds": 600,
          "resolution": "1920x1080"
        }
        """;

    [Fact]
    public void Save_ValidConfig_NormalizedLikeDebian()
    {
        var raw = Obj(SaveJson);
        Assert.Empty(AdminConfig.Validate(raw));
        var n = AdminConfig.Normalize(raw);
        Assert.Equal("https://uj.example.org/", (string?)n["start_url"]);
        Assert.Single(n["sites"]!.AsArray());
        Assert.False((bool)n["sites"]![0]!["allowed"]!);
        Assert.Equal("cdn.uj.hu", (string?)n["extra_domains"]![0]);
        Assert.Equal("Rejtett", (string?)n["hidden_urls"]![0]!["title"]);
        Assert.Equal("https://raw.example.org/", (string?)n["hidden_urls"]![1]);
        Assert.Equal(600, (int)n["refresh_interval_seconds"]!);
        Assert.Equal("1920x1080", (string?)n["resolution"]);
        Assert.False(n.ContainsKey("tv"));
        // a mezők sorrendje és a fájl formája a Python json.dumps(indent=2)-éval egyezik
        Assert.Equal(["start_url", "sites", "extra_domains", "hidden_urls", "refresh_interval_seconds", "resolution"],
            n.Select(p => p.Key).ToArray());
        var text = AdminConfig.ToFileText(n);
        Assert.EndsWith("}\n", text);
        Assert.Contains("\"title\": \"Új oldal\"", text);
    }

    [Theory]
    [InlineData("""{"start_url":"ftp://nope.example.org/","sites":[{"title":"X","url":"https://x.example.org/"}]}""", "A start_url érvénytelen")]
    [InlineData("""{"start_url":"https://a.example.org/","sites":[{"title":"A","url":"https://dup.example.org/"},{"title":"B","url":"https://dup.example.org/"}]}""", "duplikált")]
    [InlineData("""{"start_url":"https://a.example.org/","sites":[{"title":"Tiltott","url":"https://blocked.example.org/","allowed":false}],"extra_domains":["example.org"]}""", "felülírja")]
    [InlineData("""{"start_url":"https://a.example.org/","sites":[]}""", "1 és 300")]
    [InlineData("""{"start_url":"https://a.example.org/","sites":[{"title":"A","url":"https://a.example.org/"}],"refresh_interval_seconds":10}""", "refresh_interval_seconds")]
    [InlineData("""{"start_url":"https://a.example.org/","sites":[{"title":"A","url":"https://a.example.org/"}],"refresh_interval_seconds":true}""", "refresh_interval_seconds")]
    [InlineData("""{"start_url":"https://a.example.org/","sites":[{"title":"A","url":"https://a.example.org/"}],"resolution":"nagy"}""", "felbontás")]
    [InlineData("""{"start_url":"https://a.example.org/","sites":[{"title":"A","url":"https://user@a.example.org/"}]}""", "webcíme érvénytelen")]
    [InlineData("""{"start_url":"https://a.example.org/","sites":[{"title":"A","url":"https://a.example.org/","allowed":"igen"}]}""", "igaz/hamis")]
    public void Save_InvalidConfig_Rejected(string json, string expected)
    {
        var errors = AdminConfig.Validate(JsonNode.Parse(json));
        Assert.Contains(errors, e => e.Contains(expected, StringComparison.Ordinal));
    }

    private const string TvJson = """
        {
          "start_url": "https://uj.example.org/",
          "sites": [
            { "title": "Új oldal", "url": "https://uj.example.org/" },
            { "title": "Tiltott", "url": "https://tiltott.example.net/", "allowed": false }
          ],
          "extra_domains": [],
          "hidden_urls": [{ "title": "OTR", "url": "https://v2.otr.hu/" }],
          "refresh_interval_seconds": 300,
          "resolution": "",
          "tv": { "panels": [
            null,
            { "title": "", "url": "https://v2.otr.hu/" },
            { "title": "Új oldal", "url": "https://uj.example.org" }
          ] }
        }
        """;

    [Fact]
    public void Tv_PanelsNormalized()
    {
        var raw = Obj(TvJson);
        Assert.Empty(AdminConfig.Validate(raw));
        var tv = AdminConfig.Normalize(raw)["tv"]!;
        var panels = tv["panels"]!.AsArray();
        Assert.Equal(4, panels.Count);
        Assert.Null(panels[0]);
        Assert.Equal("https://v2.otr.hu/", (string?)panels[1]!["url"]);
        Assert.Equal("OTR", (string?)panels[1]!["title"]);
        Assert.Equal("Új oldal", (string?)panels[2]!["title"]);
        Assert.Null(panels[3]);
        Assert.Equal(4, (int)tv["screens"]!);
        Assert.False((bool)tv["sound"]!);
    }

    [Theory]
    [InlineData("https://v2.otr.hu/\" },", "https://tiltott.example.net/\" },", "nem az engedélyezett")]
    [InlineData("https://v2.otr.hu/\" },", "https://idegen.example.com/\" },", "nem az engedélyezett")]
    [InlineData("\"tv\": { \"panels\": [", "\"tv\": { \"panels\": [ null, null,", "legfeljebb 4 panelt")]
    [InlineData("\"tv\": { \"panels\": [", "\"tv\": { \"screens\": 5, \"panels\": [", "képernyőinek száma")]
    [InlineData("\"tv\": { \"panels\": [", "\"tv\": { \"sound\": \"igen\", \"panels\": [", "hang beállítása")]
    public void Tv_InvalidRejected(string from, string to, string expected)
    {
        var errors = AdminConfig.Validate(JsonNode.Parse(TvJson.Replace(from, to)));
        Assert.Contains(errors, e => e.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void Tv_TwoScreensWithSound_HiddenPanelsCleared()
    {
        var json = TvJson
            .Replace("\"tv\": { \"panels\": [", "\"tv\": { \"screens\": 2, \"sound\": true, \"panels\": [")
            .Replace("\"url\": \"https://uj.example.org\" }", "\"url\": \"https://tiltott.example.net/\" }");
        var raw = Obj(json);
        Assert.Empty(AdminConfig.Validate(raw)); // a 2-n túli tiltott oldal nem akadályoz
        var tv = AdminConfig.Normalize(raw)["tv"]!;
        Assert.Equal(2, (int)tv["screens"]!);
        Assert.True((bool)tv["sound"]!);
        Assert.Null(tv["panels"]![2]);
        Assert.Equal("https://v2.otr.hu/", (string?)tv["panels"]![1]!["url"]);
    }

    [Theory]
    [InlineData("https://www.Example.org/path", "example.org")]
    [InlineData("example.org/x", "example.org")]
    [InlineData("*.cdn.example.org", "*.cdn.example.org")]
    [InlineData("ftp://example.org/", "")]
    [InlineData("https://user:pw@example.org/", "")]
    [InlineData("https://example.org:8443/", "example.org")]
    public void ExtractHost_MatchesPython(string url, string expected) =>
        Assert.Equal(expected, AdminConfig.ExtractHost(url));

    [Fact]
    public void Discover_FixtureLikeDebian()
    {
        var html = File.ReadAllText(Path.Combine(RepoRoot, "debian-kiosk", "tests", "fixtures", "discover.html"));
        var r = SiteDiscovery.Analyze(html, "https://www.example.org/page", "example.org");
        Assert.DoesNotContain(r.Domains, d => d.Domain is "www.example.org" or "example.org");
        Assert.Equal(6, r.Domains.Count);
        Assert.DoesNotContain(r.Domains, d => d.Domain == "partner.example.com");
        Assert.Equal(3, r.Domains.Single(d => d.Domain == "images.example.net").Count);
    }

    [Fact]
    public void AdminHtml_IsEmbedded()
    {
        using var s = typeof(AdminConfig).Assembly.GetManifestResourceStream("web/admin.html");
        Assert.NotNull(s);
    }
}

/// <summary>
/// A tesztek saját, ideiglenes adatmappát kapnak (KIOSK_HOME), még mielőtt a
/// <see cref="Paths"/> először kiértékelődne – sosem a valódi %ProgramData%-t írják.
/// </summary>
internal static class TestHome
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Init()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KIOSK_HOME")))
        {
            Environment.SetEnvironmentVariable("KIOSK_HOME",
                Path.Combine(Path.GetTempPath(), "kiosk-tests-" + Environment.ProcessId));
        }
    }
}

/// <summary>Az adatmappát író tesztek nem futhatnak párhuzamosan.</summary>
[CollectionDefinition("kiosk-home", DisableParallelization = true)]
public class KioskHomeCollection;

[Collection("kiosk-home")]
public class DocsAndUsbTests
{
    [Fact]
    public void Docs_ProcessMovesSupportedAndRejectsUnknown()
    {
        Assert.StartsWith(Path.GetTempPath(), Paths.Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        Paths.Ensure();
        var inbox = Paths.InboxDir;
        var name = $"teszt-{Guid.NewGuid():N}";
        File.WriteAllText(Path.Combine(inbox, name + ".txt"), "hello");
        File.SetLastWriteTimeUtc(Path.Combine(inbox, name + ".txt"), DateTime.UtcNow.AddMinutes(-1));
        File.WriteAllText(Path.Combine(inbox, name + ".xyz"), "?");
        File.SetLastWriteTimeUtc(Path.Combine(inbox, name + ".xyz"), DateTime.UtcNow.AddMinutes(-1));
        try
        {
            var (ok, detail) = DocsInbox.Process();
            Assert.False(ok);
            Assert.Contains(name + ".xyz", detail);
            Assert.Contains(DocsInbox.DocsEntries(), d => d.Name == name + ".txt");
            Assert.DoesNotContain(DocsInbox.InboxEntries(), d => d.Name.StartsWith(name, StringComparison.Ordinal));

            DocsInbox.Delete(name + ".txt");
            Assert.DoesNotContain(DocsInbox.DocsEntries(), d => d.Name == name + ".txt");
        }
        finally
        {
            foreach (var f in Directory.GetFiles(Paths.Root, name + "*", SearchOption.AllDirectories)) File.Delete(f);
        }
    }

    [Theory]
    [InlineData("../titok.pdf")]
    [InlineData("a/../../titok.pdf")]
    [InlineData("/abs.pdf")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("ok.exe")]
    public void Usb_ResolveRejectsEscapes(string rel)
    {
        var root = Directory.CreateTempSubdirectory("kiosk-usb-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "ok.exe"), "x");
            Assert.Throws<AdminException>(() => UsbDrives.Resolve(root, rel));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Usb_FilesListsSupportedOnly()
    {
        var root = Directory.CreateTempSubdirectory("kiosk-usb-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "mappa", "b"));
            Directory.CreateDirectory(Path.Combine(root, "System Volume Information"));
            File.WriteAllText(Path.Combine(root, "a.pdf"), "x");
            File.WriteAllText(Path.Combine(root, "program.exe"), "x");
            File.WriteAllText(Path.Combine(root, "mappa", "b", "kep.JPG"), "x");
            File.WriteAllText(Path.Combine(root, "System Volume Information", "x.pdf"), "x");
            var (files, truncated) = UsbDrives.Files(root);
            Assert.False(truncated);
            Assert.Equal(["a.pdf", "mappa/b/kep.JPG"], files.Select(f => f.Path).ToArray());
            Assert.Equal(Path.Combine(root, "mappa", "b", "kep.JPG"), UsbDrives.Resolve(root, "mappa/b/kep.JPG"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
