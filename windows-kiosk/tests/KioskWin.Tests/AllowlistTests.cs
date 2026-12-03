using System.Text.Json.Nodes;
using KioskWin;

namespace KioskWin.Tests;

/// <summary>A debian-kiosk/tests/render-smoke.sh normalizáló eseteinek megfelelői.</summary>
public class AllowlistTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "debian-kiosk")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException("A repó gyökere nem található");
    }

    private static string Example => File.ReadAllText(Path.Combine(RepoRoot, "debian-kiosk", "examples", "allowlist.json"));
    private static string Legacy => File.ReadAllText(Path.Combine(RepoRoot, "debian-kiosk", "tests", "fixtures", "allowlist-legacy.json"));

    private static NormalizedAllowlist Norm(string json)
    {
        var a = AllowlistNormalizer.Normalize(json);
        AllowlistNormalizer.Validate(a);
        return a;
    }

    [Fact]
    public void Example_SitesSchema()
    {
        var a = Norm(Example);
        Assert.Equal(15, a.SiteCount);
        Assert.Equal("https://www.szerencsejatek.hu/", a.StartUrl);
        Assert.Equal("Szerencsejáték", a.Sites[0].Title);
        Assert.Contains("szerencsejatek.hu", a.Domains);
        Assert.Contains("tippmix.hu", a.Domains);
        Assert.DoesNotContain(a.Domains, d => d.StartsWith("www."));
        Assert.Equal(a.Domains.OrderBy(d => d, StringComparer.Ordinal), a.Domains);
        Assert.Equal(a.Domains.Count, a.Domains.Distinct().Count());
    }

    [Fact]
    public void Legacy_Schema()
    {
        var a = Norm(Legacy);
        Assert.Equal(15, a.SiteCount);
        Assert.Equal(15, a.Sites.Select(s => s.Url).Distinct().Count());
        Assert.Contains("tippmix.hu", a.Domains);
        // a start_url host alapján a meglévő elem helyére kerül (www/apex eltérés)
        Assert.Equal("https://www.szerencsejatek.hu/", a.Sites[0].Url);
        Assert.Equal("szerencsejatek.hu", a.Sites[0].Title);
        Assert.Contains(a.Sites, s => s.Title == "bet.szerencsejatek.hu - Nyeremenyjegyzek");
        Assert.Contains(a.Sites, s => s.Title == "bet.szerencsejatek.hu - Edzok Ligaja Archiv");
        Assert.Contains(a.Sites, s => s.Title == "v2.otr.hu");
        // generált azonosítót tartalmazó útvonal nem kerül a címbe
        Assert.Contains(a.Sites, s => s.Title == "schedulerzrh.aitcloud.de");
    }

    [Fact]
    public void HiddenUrls_OnlyInDomains()
    {
        var o = JsonNode.Parse(Example)!.AsObject();
        o["hidden_urls"] = new JsonArray(
            "https://hidden.example.org/secret/page",
            "static2.example.net",
            new JsonObject { ["title"] = "Objektum", ["url"] = "https://obj.example.org/x" });
        var a = Norm(o.ToJsonString());
        Assert.Contains("hidden.example.org", a.Domains);
        Assert.Contains("static2.example.net", a.Domains);
        Assert.Contains("obj.example.org", a.Domains);
        Assert.Equal(3, a.HiddenDomains.Count);
        Assert.Equal(15, a.SiteCount);
        Assert.DoesNotContain(a.Sites, s => s.Url.Contains("example."));
    }

    [Fact]
    public void BlockedSite_VisibleButNotAllowed()
    {
        var o = JsonNode.Parse(Example)!.AsObject();
        foreach (var s in o["sites"]!.AsArray())
        {
            if (s!["url"]!.GetValue<string>().Contains("eto.szerencsejatek.hu")) s["allowed"] = false;
        }
        var a = Norm(o.ToJsonString());
        Assert.False(a.Sites.Single(s => s.Url.Contains("eto.szerencsejatek.hu")).Allowed);
        Assert.DoesNotContain("eto.szerencsejatek.hu", a.Domains);
        Assert.Equal(15, a.SiteCount);
    }

    [Fact]
    public void StartUrl_MissingIsPrepended()
    {
        var a = Norm("""{ "start_url": "https://uj.example.com/", "sites": [ { "title": "A", "url": "https://a.example.org/" } ] }""");
        Assert.Equal(2, a.SiteCount);
        Assert.Equal("https://uj.example.com/", a.Sites[0].Url);
        Assert.Equal("uj.example.com", a.Sites[0].Title);
    }

    [Fact]
    public void ExtraDomains_LowercasedAndStripped()
    {
        var a = Norm("""{ "sites": [ { "title": "A", "url": "https://a.example.org/" } ], "extra_domains": ["WWW.CDN.Example.com", "*.akamaized.net", 5, ""] }""");
        Assert.Contains("cdn.example.com", a.Domains);
        Assert.Contains("*.akamaized.net", a.Domains);
        Assert.Equal("https://a.example.org/", a.StartUrl);
    }

    [Fact]
    public void Bom_And_InvalidInput()
    {
        var a = Norm("﻿" + """{ "sites": [ { "title": "A", "url": "https://a.example.org/" } ] }""");
        Assert.Equal(1, a.SiteCount);
        Assert.Throws<AllowlistException>(() => AllowlistNormalizer.Normalize("<html>nem json</html>"));
        Assert.Throws<AllowlistException>(() => AllowlistNormalizer.Normalize("""{ "sites": [ { "url": "https://a.hu/", "allowed": "igen" } ] }"""));
        Assert.Throws<AllowlistException>(() => Norm("""{ "sites": [] }"""));
        Assert.Throws<AllowlistException>(() => Norm("""{ "sites": [ { "title": "X", "url": "ftp://a.hu/" } ] }"""));
    }

    [Fact]
    public void RefreshInterval_DefaultsBelowMinimum()
    {
        var a = Norm("""{ "sites": [ { "title": "A", "url": "https://a.hu/" } ], "refresh_interval_seconds": 5 }""");
        Assert.Equal(300, a.RefreshIntervalSeconds);
    }

    [Fact]
    public void Json_RoundTrip()
    {
        var a = Norm(Example);
        var b = NormalizedAllowlist.FromJson(a.ToJson())!;
        Assert.Equal(a.ToJson(), b.ToJson());
        Assert.Contains("\"start_url\"", a.ToJson());
        Assert.Contains("Szerencsejáték", a.ToJson());
    }
}
