using KioskWin;

namespace KioskWin.Tests;

public class DomainFilterTests
{
    private readonly DomainFilter _f = new(["tippmix.hu", "szerencsejatek.hu", "*.akamaized.net", "privatelelmiszer.hu"]);

    [Theory]
    [InlineData("https://www.tippmix.hu/", true)]
    [InlineData("https://tippmix.hu/", true)]
    [InlineData("https://cdn.static.tippmix.hu/a.js", true)]
    [InlineData("https://TIPPMIX.HU./", true)]
    [InlineData("http://privatelelmiszer.hu/", true)]
    [InlineData("wss://live.tippmix.hu/socket", true)]
    [InlineData("https://vgfrontendlive-vs001.akamaized.net/x", true)]
    [InlineData("https://akamaized.net/", false)]           // *.x = csak aldomain
    [InlineData("https://eviltippmix.hu/", false)]
    [InlineData("https://tippmix.hu.evil.com/", false)]
    [InlineData("https://facebook.com/", false)]
    [InlineData("file:///C:/Windows/win.ini", false)]
    [InlineData("edge://settings", false)]
    [InlineData("about:blank", true)]
    [InlineData("https://kiosk.example/start.html", true)]
    [InlineData("https://files.kiosk.example/a.pdf", true)]
    [InlineData("nem url", false)]
    public void Url(string url, bool expected) => Assert.Equal(expected, _f.IsAllowedUrl(url));
}

public class WebContentTests
{
    [Fact]
    public void StartPage_EscapesAndMarksBlocked()
    {
        var a = new NormalizedAllowlist
        {
            StartUrl = "https://a.hu/",
            Sites =
            [
                new Site("<script>x</script>", "https://a.hu/?q=1&b=\"2\"", true),
                new Site("Tiltott", "https://b.hu/", false),
            ],
            Domains = ["a.hu"],
        };
        var html = WebContent.BuildStart(a, "Bolt & Co", new DateTime(2026, 12, 3));
        Assert.DoesNotContain("<script>x</script>", html);
        Assert.Contains("&lt;script&gt;x&lt;/script&gt;", html);
        Assert.Contains("https://a.hu/?q=1&amp;b=&quot;2&quot;", html);
        Assert.Contains("class=\"tile tile-blocked\" href=\"https://b.hu/\"", html);
        Assert.Contains("tile-lock", html);
        Assert.Contains("Bolt &amp; Co &middot; 2026-12-03", html);
        Assert.Contains("<script src=\"win.js\"></script>", html);
        Assert.DoesNotContain("data-admin", html);
    }

    [Fact]
    public void DocsPage_ListsSupportedFilesOnly()
    {
        var dir = Directory.CreateTempSubdirectory("kiosk-docs-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "árlista 2026.pdf"), "x");
            File.WriteAllText(Path.Combine(dir.FullName, "film.mp4"), "x");
            File.WriteAllText(Path.Combine(dir.FullName, "virus.exe"), "x");
            var html = WebContent.BuildDocs(dir.FullName);
            Assert.Contains("https://files.kiosk.example/%C3%A1rlista%202026.pdf", html);
            Assert.Contains("<video class=\"doc-video\"", html);
            Assert.DoesNotContain("virus.exe", html);
            Assert.DoesNotContain("Még nincs dokumentum", html);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void StaticFiles_AreEmbedded()
    {
        var dir = Directory.CreateTempSubdirectory("kiosk-web-");
        try
        {
            WebContent.WriteStaticFiles(dir.FullName);
            foreach (var f in new[] { "style.css", "clock.js", "theme.js", "win.js", "blocked.html" })
            {
                Assert.True(new FileInfo(Path.Combine(dir.FullName, f)).Length > 100, f);
            }
        }
        finally
        {
            dir.Delete(true);
        }
    }
}

public class ConfigTests
{
    [Fact]
    public void Pin_HashAndCheck()
    {
        var c = new KioskConfig();
        Assert.False(c.CheckPin("1234"));
        c.SetPin("1234");
        Assert.True(c.CheckPin("1234"));
        Assert.False(c.CheckPin("4321"));
        Assert.DoesNotContain("1234", c.PinHash);
        Assert.Throws<ArgumentException>(() => c.SetPin("12a4"));
        Assert.Throws<ArgumentException>(() => c.SetPin("123"));
    }

    [Fact]
    public void Token_IsEncrypted()
    {
        var c = new KioskConfig();
        c.SetToken("github_pat_TESZT");
        Assert.DoesNotContain("github_pat", c.TokenProtected);
        Assert.Equal("github_pat_TESZT", c.GetToken());
        c.SetToken("");
        Assert.Null(c.GetToken());
    }

    [Fact]
    public void ContentsUri_IsEscaped()
    {
        var c = new KioskConfig { GitHubOwner = "karikar", GitHubRepo = "kiosk", GitHubRef = "main", GitHubPath = "/mappa/allow list.json" };
        Assert.Equal("https://api.github.com/repos/karikar/kiosk/contents/mappa/allow%20list.json?ref=main",
            GitHubSync.ContentsUri(c).AbsoluteUri);
    }
}
