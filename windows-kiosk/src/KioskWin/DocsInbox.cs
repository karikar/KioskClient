using System.Diagnostics;

namespace KioskWin;

internal sealed record DocEntry(string Name, long Size, long Mtime);

/// <summary>
/// Helyi dokumentumok: a beérkezők (inbox) feldolgozása a dokumentumok közé – a
/// <c>debian-kiosk/bin/kiosk-docs.sh</c> megfelelője. A PDF, kép, szöveg, videó
/// és hang átkerül; az Office-fájlokból PDF készül, ha telepítve van a
/// LibreOffice (soffice.exe). A feldolgozott eredetik 7 napig az
/// <c>inbox\processed</c> mappában maradnak.
/// </summary>
internal static class DocsInbox
{
    public static readonly HashSet<string> OfficeExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".docx", ".odt", ".rtf", ".xls", ".xlsx", ".ods", ".csv", ".ppt", ".pptx", ".odp", ".pps", ".ppsx",
    };

    public static readonly HashSet<string> DirectExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".txt", ".md", ".jpg", ".jpeg", ".png", ".gif", ".webp", ".svg", ".bmp",
        ".mp4", ".m4v", ".webm", ".mkv", ".mov", ".avi", ".ogv", ".mp3", ".wav", ".m4a",
    };

    public const long MaxFileBytes = 2048L * 1024 * 1024;

    private static readonly object Lock = new();

    /// <summary>A kezelőfelületen használt fájlnév; minden útvonal- és tiltott elem kiesik.</summary>
    public static string SafeName(string? name)
    {
        var value = Uri.UnescapeDataString(name ?? "").Trim().Replace('\\', '/');
        var baseName = value[(value.LastIndexOf('/') + 1)..];
        if (baseName is "" or "." or ".." or "index.html" or ".origins" || baseName.Contains('\0')) return "";
        if (baseName.Length > 180 || baseName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "";
        return baseName;
    }

    private static List<DocEntry> Entries(string dir, bool docs)
    {
        if (!Directory.Exists(dir)) return [];
        return new DirectoryInfo(dir).EnumerateFiles()
            .Where(f => !f.Name.StartsWith('.') && !(docs && f.Name.Equals("index.html", StringComparison.OrdinalIgnoreCase)))
            .Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
            .Where(f => !f.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
            .Select(f => new DocEntry(f.Name, f.Length, new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeSeconds()))
            .OrderBy(e => e.Name.ToLowerInvariant(), StringComparer.Ordinal)
            .ToList();
    }

    public static List<DocEntry> DocsEntries() => Entries(Paths.DocsDir, docs: true);

    public static List<DocEntry> InboxEntries() => Entries(Paths.InboxDir, docs: false);

    /// <summary>Szabad cél-fájlnév: név.ext, név-1.ext, név-2.ext…</summary>
    public static string UniqueTarget(string dir, string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        var target = Path.Combine(dir, name);
        for (var counter = 1; File.Exists(target); counter++)
        {
            if (counter > 1000) throw new IOException("nem található szabad fájlnév");
            target = Path.Combine(dir, $"{stem}-{counter}{ext}");
        }
        return target;
    }

    public static string? FindSoffice()
    {
        var candidates = new List<string>();
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            if (root.Length > 0) candidates.Add(Path.Combine(root, "LibreOffice", "program", "soffice.exe"));
        }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            candidates.Add(Path.Combine(dir.Trim(), "soffice.exe"));
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// A beérkezők feldolgozása. Visszaad: siker, és a hibás fájlok leírása.
    /// A hibás fájl az <c>inbox\processed\failed-…</c> alá kerül (mint Debianon).
    /// </summary>
    public static (bool Ok, string Detail) Process()
    {
        lock (Lock)
        {
            Directory.CreateDirectory(Paths.DocsDir);
            var processed = Path.Combine(Paths.InboxDir, "processed");
            Directory.CreateDirectory(processed);
            var failures = new List<string>();
            var count = 0;
            var stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            foreach (var src in new DirectoryInfo(Paths.InboxDir).EnumerateFiles().ToList())
            {
                if (src.Name.StartsWith('.') || src.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) continue;
                var ext = src.Extension;
                if (src.Length > MaxFileBytes)
                {
                    Log.Warn($"Túl nagy fájl ({src.Length / 1048576} MB), kihagyva: {src.Name}");
                    TryMove(src.FullName, Path.Combine(processed, $"skipped-{stamp}-{src.Name}"));
                    failures.Add($"{src.Name}: túl nagy");
                    continue;
                }
                if (!WaitStable(src.FullName))
                {
                    Log.Warn($"A fájl még íródik, később dolgozzuk fel: {src.Name}");
                    continue;
                }

                string? error = null;
                if (OfficeExt.Contains(ext))
                {
                    error = ConvertOffice(src.FullName);
                    if (error == null) TryMove(src.FullName, Path.Combine(processed, $"{stamp}-{src.Name}"));
                }
                else if (DirectExt.Contains(ext))
                {
                    try
                    {
                        File.Move(src.FullName, Path.Combine(Paths.DocsDir, src.Name), overwrite: true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        error = ex.Message;
                    }
                }
                else
                {
                    error = $"nem támogatott fájltípus ({ext})";
                }

                if (error == null)
                {
                    count++;
                    continue;
                }
                Log.Warn($"Dokumentum feldolgozása sikertelen: {src.Name}: {error}");
                failures.Add($"{src.Name}: {error}");
                if (File.Exists(src.FullName)) TryMove(src.FullName, Path.Combine(processed, $"failed-{stamp}-{src.Name}"));
            }

            // Régi átmeneti példányok takarítása
            foreach (var old in new DirectoryInfo(processed).EnumerateFiles().Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7)))
            {
                try { old.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }

            Log.Info($"Dokumentumok feldolgozva: {count} fájl");
            return failures.Count == 0 ? (true, "") : (false, string.Join("; ", failures));
        }
    }

    private static void TryMove(string from, string to)
    {
        try
        {
            File.Move(from, to, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Áthelyezés sikertelen ({from}): {ex.Message}");
        }
    }

    /// <summary>A frissen írt fájl mérete néhány mérés alatt nem változik (a kiosk-docs.sh wait_stable-je).</summary>
    private static bool WaitStable(string path)
    {
        var info = new FileInfo(path);
        if (info.LastWriteTimeUtc < DateTime.UtcNow.AddSeconds(-5)) return true;
        for (var i = 0; i < 5; i++)
        {
            var s1 = new FileInfo(path).Length;
            Thread.Sleep(600);
            var s2 = new FileInfo(path).Length;
            if (s1 == s2 && s1 > 0) return true;
        }
        return false;
    }

    private static string? ConvertOffice(string src)
    {
        var soffice = FindSoffice();
        if (soffice == null) return "az Office-fájl PDF-re alakításához telepíteni kell a LibreOffice-t";
        var outDir = Path.Combine(Path.GetTempPath(), "kiosk-docs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDir);
        try
        {
            var psi = new ProcessStartInfo(soffice)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            };
            foreach (var a in new[] { "--headless", "--norestore", "--nolockcheck", "--nodefault", "--convert-to", "pdf", "--outdir", outDir, src })
            {
                psi.ArgumentList.Add(a);
            }
            using var p = System.Diagnostics.Process.Start(psi)!;
            if (!p.WaitForExit(240_000))
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return "a LibreOffice nem végzett időben";
            }
            var pdf = Directory.EnumerateFiles(outDir, "*.pdf").FirstOrDefault();
            if (pdf == null) return "a LibreOffice nem készített PDF-et";
            File.Copy(pdf, Path.Combine(Paths.DocsDir, Path.GetFileNameWithoutExtension(src) + ".pdf"), overwrite: true);
            Log.Info($"Konvertálva: {Path.GetFileName(src)} -> PDF");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return ex.Message;
        }
        finally
        {
            try { Directory.Delete(outDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Dokumentum törlése; a feldolgozott eredeti is törlődik.</summary>
    public static void Delete(string name)
    {
        var path = Path.Combine(Paths.DocsDir, name);
        if (!File.Exists(path)) throw new FileNotFoundException("nincs ilyen dokumentum");
        File.Delete(path);
        var processedDir = Path.Combine(Paths.InboxDir, "processed");
        if (!Directory.Exists(processedDir)) return;
        var stem = Path.GetFileNameWithoutExtension(name);
        foreach (var f in new DirectoryInfo(processedDir).EnumerateFiles())
        {
            // a Debian "*név" mintája, és az Office-eredeti (PDF-ből készült dokumentumnál)
            var match = f.Name.EndsWith(name, StringComparison.OrdinalIgnoreCase) ||
                        (name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) &&
                         OfficeExt.Contains(f.Extension) &&
                         Path.GetFileNameWithoutExtension(f.Name).EndsWith("-" + stem, StringComparison.OrdinalIgnoreCase) &&
                         !f.Name.StartsWith("failed-", StringComparison.OrdinalIgnoreCase));
            if (!match) continue;
            try { f.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
