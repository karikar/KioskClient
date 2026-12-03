using KioskWin;

namespace KioskWin.Tests;

public class SelfUpdateTests
{
    [Theory]
    [InlineData("v1.7.0", "1.7.0", true)]
    [InlineData("1.10.2", "1.10.2", true)]
    [InlineData("v1.7", "0.0.0", false)]
    [InlineData("v1.7.0-beta", "0.0.0", false)]
    [InlineData(null, "0.0.0", false)]
    public void Version(string? tag, string expected, bool ok)
    {
        Assert.Equal(ok, SelfUpdate.TryParseVersion(tag, out var v));
        Assert.Equal(System.Version.Parse(expected), v);
    }

    [Fact]
    public void Version_ComparesNumerically()
    {
        SelfUpdate.TryParseVersion("v1.10.0", out var a);
        SelfUpdate.TryParseVersion("v1.9.9", out var b);
        Assert.True(a > b);
    }

    [Theory]
    [InlineData("", 14, true)]
    [InlineData("02-05", 2, true)]
    [InlineData("02-05", 4, true)]
    [InlineData("02-05", 5, false)]
    [InlineData("02-05", 1, false)]
    [InlineData("22-03", 23, true)]
    [InlineData("22-03", 2, true)]
    [InlineData("22-03", 3, false)]
    [InlineData("22-03", 12, false)]
    [InlineData("hibás", 12, true)]
    public void MaintenanceWindow(string window, int hour, bool expected) =>
        Assert.Equal(expected, SelfUpdate.InWindow(window, new DateTime(2026, 12, 3, hour, 30, 0)));

    [Fact]
    public void Sha256File()
    {
        var hash = new string('a', 64);
        Assert.Equal(hash, SelfUpdate.ParseSha256($"{hash.ToUpperInvariant()}  KioskClient-windows-1.8.0.zip"));
        Assert.Equal(hash, SelfUpdate.ParseSha256("﻿" + hash + "\n"));
        Assert.Null(SelfUpdate.ParseSha256("nem hash"));
        Assert.Null(SelfUpdate.ParseSha256(new string('a', 63)));
    }

    [Fact]
    public void Release_PicksWindowsAssetForTag()
    {
        var json = """
            {
              "tag_name": "v1.8.0", "draft": false, "prerelease": false,
              "assets": [
                { "name": "debian-kiosk-1.8.0.tar.gz", "browser_download_url": "https://x/deb" },
                { "name": "KioskClient-windows-1.7.0.zip", "browser_download_url": "https://x/old" },
                { "name": "KioskClient-windows-1.8.0.zip", "browser_download_url": "https://x/zip" },
                { "name": "KioskClient-windows-1.8.0.zip.sha256", "browser_download_url": "https://x/sha" }
              ]
            }
            """;
        var r = SelfUpdate.ParseRelease(json)!;
        Assert.Equal(new System.Version(1, 8, 0), r.Version);
        Assert.Equal("https://x/zip", r.ZipUrl);
        Assert.Equal("https://x/sha", r.ShaUrl);
    }

    [Fact]
    public void Release_WithoutWindowsAsset_OrPrerelease_IsIgnored()
    {
        Assert.Null(SelfUpdate.ParseRelease("""{ "tag_name": "v1.6.0", "assets": [ { "name": "debian-kiosk-1.6.0.tar.gz", "browser_download_url": "u" } ] }"""));
        Assert.Null(SelfUpdate.ParseRelease("""{ "tag_name": "v1.8.0", "prerelease": true, "assets": [ { "name": "KioskClient-windows-1.8.0.zip", "browser_download_url": "u" } ] }"""));
        Assert.Null(SelfUpdate.ParseRelease("""{ "tag_name": "kiadás" }"""));
    }

    [Fact]
    public void ReplaceFiles_KeepsBackupsAndUpdateJson()
    {
        var root = Directory.CreateTempSubdirectory("kiosk-upd-");
        try
        {
            var install = Directory.CreateDirectory(Path.Combine(root.FullName, "install")).FullName;
            var staging = Directory.CreateDirectory(Path.Combine(root.FullName, "staging")).FullName;
            File.WriteAllText(Path.Combine(install, "KioskClient.exe"), "régi");
            File.WriteAllText(Path.Combine(install, "update.json"), "helyi");
            File.WriteAllText(Path.Combine(staging, "KioskClient.exe"), "új");
            File.WriteAllText(Path.Combine(staging, "README.md"), "új readme");
            File.WriteAllText(Path.Combine(staging, "update.json"), "csomagból");

            SelfUpdate.ReplaceFiles(staging, install);

            Assert.Equal("új", File.ReadAllText(Path.Combine(install, "KioskClient.exe")));
            Assert.Equal("új readme", File.ReadAllText(Path.Combine(install, "README.md")));
            Assert.Equal("helyi", File.ReadAllText(Path.Combine(install, "update.json")));
            Assert.Single(Directory.GetFiles(install, "KioskClient.exe.old-*"));

            SelfUpdate.CleanupOldFiles(install);
            Assert.Empty(Directory.GetFiles(install, "*.old-*"));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void ReplaceFiles_RollsBackOnError()
    {
        var root = Directory.CreateTempSubdirectory("kiosk-upd-");
        try
        {
            var install = Directory.CreateDirectory(Path.Combine(root.FullName, "install")).FullName;
            var staging = Directory.CreateDirectory(Path.Combine(root.FullName, "staging")).FullName;
            File.WriteAllText(Path.Combine(install, "a.txt"), "régi a");
            File.WriteAllText(Path.Combine(install, "b.txt"), "régi b");
            File.WriteAllText(Path.Combine(staging, "a.txt"), "új a");
            File.WriteAllText(Path.Combine(staging, "b.txt"), "új b");

            // A b.txt-t zárolva tartjuk: az átnevezése elhasal, mindennek vissza kell állnia.
            using (new FileStream(Path.Combine(install, "b.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.ThrowsAny<IOException>(() => SelfUpdate.ReplaceFiles(staging, install));
            }

            Assert.Equal("régi a", File.ReadAllText(Path.Combine(install, "a.txt")));
            Assert.Equal("régi b", File.ReadAllText(Path.Combine(install, "b.txt")));
            Assert.Empty(Directory.GetFiles(install, "*.old-*"));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void VerifyPackage_RejectsMissingOrWrongExe()
    {
        var dir = Directory.CreateTempSubdirectory("kiosk-pkg-");
        try
        {
            Assert.Throws<InvalidOperationException>(() => SelfUpdate.VerifyPackage(dir.FullName, new System.Version(1, 8, 0)));
            File.WriteAllText(Path.Combine(dir.FullName, "KioskClient.exe"), "nem exe");
            Assert.Throws<InvalidOperationException>(() => SelfUpdate.VerifyPackage(dir.FullName, new System.Version(1, 8, 0)));
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
