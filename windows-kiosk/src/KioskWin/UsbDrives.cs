using System.Text.RegularExpressions;

namespace KioskWin;

internal sealed record UsbFile(string Path, long Size, bool TooBig);

internal sealed record UsbDevice(string Id, string Label, string FsType, long Size, List<UsbFile> Files, bool Truncated);

/// <summary>
/// USB tallózó Windowson: a cserélhető meghajtók (pendrive, kártyaolvasó)
/// támogatott fájljai, kiválasztott fájlok bemásolása az inboxba, biztonságos
/// kiadás, és az automatikus import mód – a <c>kiosk-admin-ui.py</c> USB
/// részének és a <c>kiosk-usb-import.sh</c>-nak a megfelelője. Az USB-ről csak
/// olvasunk, rajta semmi nem változik.
/// </summary>
internal static partial class UsbDrives
{
    public const int MaxDepth = 4;
    public const int MaxFiles = 3000;

    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".txt", ".md",
        ".doc", ".docx", ".odt", ".rtf",
        ".xls", ".xlsx", ".ods", ".csv",
        ".ppt", ".pptx", ".odp",
        ".mp4", ".m4v", ".webm", ".mkv", ".mov", ".avi", ".ogv",
        ".mp3", ".wav", ".m4a",
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".svg", ".bmp",
    };

    private static readonly string[] SkipDirs = ["System Volume Information", "$RECYCLE.BIN"];

    [GeneratedRegex("^[A-Za-z]$")] private static partial Regex IdRx();

    /// <summary>Teszthez: a meghajtók helyett egy mappa almappái (KIOSK_TEST_USB_ROOT).</summary>
    private static string? TestRoot => Environment.GetEnvironmentVariable("KIOSK_TEST_USB_ROOT") is { Length: > 0 } r ? r : null;

    public static string ModeFile => Path.Combine(Paths.StateDir, "usb-import-mode");

    public static string Mode
    {
        get
        {
            try
            {
                var v = File.Exists(ModeFile) ? File.ReadAllText(ModeFile).Trim() : "";
                return v is "auto" or "manual" ? v : "manual";
            }
            catch (IOException)
            {
                return "manual";
            }
        }
    }

    public static void SetMode(string value)
    {
        if (value is not ("auto" or "manual")) throw new AdminException("Érvénytelen mód.");
        Paths.WriteAtomic(ModeFile, value + "\n");
    }

    /// <summary>A csatlakoztatott cserélhető meghajtók gyökere azonosító szerint (E → E:\).</summary>
    public static Dictionary<string, (string Root, string Label, string FsType, long Size)> Roots()
    {
        var result = new Dictionary<string, (string, string, string, long)>(StringComparer.OrdinalIgnoreCase);
        if (TestRoot is { } test)
        {
            foreach (var d in Directory.Exists(test) ? new DirectoryInfo(test).GetDirectories().OrderBy(x => x.Name).ToArray() : [])
            {
                if (IdRx().IsMatch(d.Name)) result[d.Name.ToUpperInvariant()] = (d.FullName, "TESZT", "test", 0);
            }
            return result;
        }
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Removable || !drive.IsReady) continue;
                var id = drive.Name[..1].ToUpperInvariant();
                result[id] = (drive.RootDirectory.FullName, drive.VolumeLabel, drive.DriveFormat, drive.TotalSize);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // közben kihúzták, vagy nem olvasható
            }
        }
        return result;
    }

    private static string RootOf(string id)
    {
        if (!IdRx().IsMatch(id ?? "")) throw new AdminException("Érvénytelen USB eszköz.");
        return Roots().TryGetValue(id!, out var r) ? r.Root : throw new AdminException("Az USB eszköz már nincs csatlakoztatva.");
    }

    public static List<UsbDevice> Devices()
    {
        var list = new List<UsbDevice>();
        foreach (var (id, info) in Roots().OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            List<UsbFile> files;
            bool truncated;
            try
            {
                (files, truncated) = Files(info.Root);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                (files, truncated) = ([], false);
            }
            var label = info.Label.Length > 64 ? info.Label[..64] : info.Label;
            list.Add(new UsbDevice(id, label, info.FsType, info.Size, files, truncated));
        }
        return list;
    }

    /// <summary>A támogatott fájlok (relatív útvonal, méret), linkek és rejtett mappák nélkül.</summary>
    public static (List<UsbFile> Files, bool Truncated) Files(string root)
    {
        var files = new List<UsbFile>();
        var truncated = false;
        Walk(new DirectoryInfo(root), 0);
        return (files, truncated);

        void Walk(DirectoryInfo dir, int depth)
        {
            if (truncated) return;
            FileInfo[] names;
            DirectoryInfo[] dirs;
            try
            {
                names = dir.GetFiles();
                dirs = dir.GetDirectories();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }
            foreach (var f in names.OrderBy(x => x.Name.ToLowerInvariant(), StringComparer.Ordinal))
            {
                if (f.Name.StartsWith('.') || !Extensions.Contains(f.Extension)) continue;
                if ((f.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var rel = Path.GetRelativePath(root, f.FullName).Replace('\\', '/');
                files.Add(new UsbFile(rel, f.Length, f.Length > DocsInbox.MaxFileBytes));
                if (files.Count >= MaxFiles)
                {
                    truncated = true;
                    return;
                }
            }
            if (depth >= MaxDepth - 1) return;
            foreach (var d in dirs.OrderBy(x => x.Name, StringComparer.Ordinal))
            {
                if (d.Name.StartsWith('.') || SkipDirs.Contains(d.Name, StringComparer.OrdinalIgnoreCase)) continue;
                if ((d.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
                Walk(d, depth + 1);
                if (truncated) return;
            }
        }
    }

    /// <summary>Relatív útvonal → abszolút, csak a meghajtón belül, link nélkül.</summary>
    public static string Resolve(string root, string? rel)
    {
        rel = (rel ?? "").Replace('\\', '/').Trim();
        var shown = rel.Length > 80 ? rel[..80] : rel;
        if (rel.Length == 0 || rel.StartsWith('/') || rel.Contains('\0') || rel.Contains(':') || rel.Length > 1024)
            throw new AdminException($"Érvénytelen fájl: {shown}");
        var parts = rel.Split('/');
        if (parts.Any(p => p is "" or "." or "..")) throw new AdminException($"Érvénytelen fájl: {shown}");
        var full = Path.GetFullPath(Path.Combine([root, .. parts]));
        var rootFull = Path.GetFullPath(root);
        if (!rootFull.EndsWith(Path.DirectorySeparatorChar)) rootFull += Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(full) ||
            (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new AdminException($"A fájl nem található az USB-n: {shown}");
        if (!Extensions.Contains(Path.GetExtension(full))) throw new AdminException($"Nem támogatott fájltípus: {shown}");
        return full;
    }

    /// <summary>A kijelölt fájlok bemásolása az inboxba (ütköző névnél név-1.ext).</summary>
    public static (List<string> Copied, List<string> Skipped) Import(string id, IReadOnlyList<string>? selected)
    {
        var root = RootOf(id);
        if (selected == null || selected.Count == 0) throw new AdminException("Nincs kijelölt fájl.");
        if (selected.Count > MaxFiles) throw new AdminException("Túl sok kijelölt fájl.");
        return CopyToInbox(selected.Select(rel => Resolve(root, rel)).ToList());
    }

    public static (List<string> Copied, List<string> Skipped) CopyToInbox(IEnumerable<string> sources)
    {
        Directory.CreateDirectory(Paths.InboxDir);
        var copied = new List<string>();
        var skipped = new List<string>();
        foreach (var src in sources)
        {
            var name = DocsInbox.SafeName(Path.GetFileName(src));
            if (name.Length == 0 || new FileInfo(src).Length > DocsInbox.MaxFileBytes)
            {
                skipped.Add(Path.GetFileName(src));
                continue;
            }
            string target;
            try
            {
                target = DocsInbox.UniqueTarget(Paths.InboxDir, name);
            }
            catch (IOException)
            {
                skipped.Add(name);
                continue;
            }
            var tmp = Path.Combine(Paths.InboxDir, "." + Path.GetFileName(target) + ".part");
            try
            {
                File.Copy(src, tmp, overwrite: true);
                File.Move(tmp, target);
                copied.Add(Path.GetFileName(target));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                Log.Warn($"USB másolás sikertelen ({src}): {ex.Message}");
                skipped.Add(Path.GetFileName(src));
            }
        }
        return (copied, skipped);
    }

    /// <summary>Biztonságos eltávolítás (az Intéző „Kiadás” parancsa), majd ellenőrzés.</summary>
    public static void Eject(string id)
    {
        var root = RootOf(id);
        if (TestRoot != null) return;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application") ?? throw new InvalidOperationException("Shell.Application nem érhető el");
                dynamic shell = Activator.CreateInstance(shellType)!;
                dynamic? item = shell.NameSpace(17).ParseName(root); // 17 = Ez a gép
                if (item == null) throw new InvalidOperationException("a meghajtó nem található");
                item.InvokeVerb("Eject");
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(30));
        if (error != null) throw new AdminException($"A kiadás nem sikerült: {error.Message}");

        for (var i = 0; i < 20; i++)
        {
            if (!Roots().ContainsKey(id)) return;
            Thread.Sleep(500);
        }
        throw new AdminException("A kiadás nem sikerült: a meghajtó foglalt (zárj be minden róla megnyitott fájlt), vagy a Windows nem engedte.");
    }

    // --- automatikus import -------------------------------------------------------

    private static readonly HashSet<string> Seen = new(StringComparer.OrdinalIgnoreCase);
    private static bool _primed;

    private static string Key(string id, (string Root, string Label, string FsType, long Size) info) =>
        $"{id}|{info.Label}|{info.FsType}|{info.Size}";

    /// <summary>
    /// Automatikus módban az újonnan bedugott meghajtó minden támogatott fájlja az
    /// inboxba kerül (a MainForm időzítője hívja). Az induláskor már bent lévő
    /// meghajtót nem importálja újra. Visszaadja a bemásolt fájlok nevét.
    /// </summary>
    public static List<string> PollAutoImport()
    {
        var roots = Roots();
        var keys = roots.ToDictionary(r => Key(r.Key, r.Value), r => r);
        Seen.IntersectWith(keys.Keys);
        if (!_primed)
        {
            _primed = true;
            Seen.UnionWith(keys.Keys);
            return [];
        }
        var copied = new List<string>();
        foreach (var (key, (id, info)) in keys)
        {
            if (!Seen.Add(key) || Mode != "auto") continue;
            try
            {
                var (files, _) = Files(info.Root);
                var sources = files.Where(f => !f.TooBig).Select(f => Path.Combine(info.Root, f.Path.Replace('/', '\\')));
                var (c, _) = CopyToInbox(sources);
                copied.AddRange(c);
                Log.Info($"USB automatikus import ({id}:): {c.Count} fájl");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"USB automatikus import sikertelen ({id}:): {ex.Message}");
            }
        }
        return copied;
    }
}
