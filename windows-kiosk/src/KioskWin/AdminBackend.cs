using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KioskWin;

internal sealed record AdminResponse(int Status, JsonObject Body);

/// <summary>
/// A Debian admin felület (<c>debian-kiosk/web/admin.html</c>) végpontjai
/// Windowson: ugyanazok az útvonalak, kérések és válaszok, mint a
/// <c>kiosk-admin-ui.py</c>-ban, csak hálózati port nélkül – a WebView2
/// a kéréseket közvetlenül ennek az osztálynak adja (lásd <see cref="AdminWebForm"/>).
/// </summary>
internal sealed class AdminBackend
{
    private const int PinFailWindowSeconds = 60;
    private const int PinMaxFails = 5;
    private static readonly List<DateTime> PinFails = [];

    private readonly Func<KioskConfig> _config;
    private readonly string _sessionPin;
    private readonly Func<Task>? _afterSave;

    /// <param name="config">Az aktuális beállítások (GitHub forrás, tokenek, PIN).</param>
    /// <param name="sessionPin">
    /// Egyszer használatos belépőkód: a Windows PIN-ablak után az admin oldal ezzel lép be,
    /// így a PIN-t nem kell kétszer beírni. A valódi admin PIN is elfogadott.
    /// </param>
    /// <param name="afterSave">Sikeres GitHub mentés után (azonnali szinkron).</param>
    public AdminBackend(Func<KioskConfig> config, string sessionPin, Func<Task>? afterSave)
    {
        _config = config;
        _sessionPin = sessionPin;
        _afterSave = afterSave;
    }

    private static readonly string[] PinPaths =
    [
        "/auth", "/config", "/save", "/power", "/update", "/discover",
        "/usb/list", "/usb/import", "/usb/eject", "/usb/mode",
        "/docs/list", "/docs/inbox", "/docs/process", "/docs/inbox/delete", "/docs/delete",
    ];

    private static AdminResponse Json(int status, JsonObject body) => new(status, body);

    private static AdminResponse Ok(JsonObject? extra = null)
    {
        var body = new JsonObject { ["ok"] = true };
        if (extra != null)
        {
            foreach (var (k, v) in extra.ToList())
            {
                extra.Remove(k);
                body[k] = v;
            }
        }
        return Json(200, body);
    }

    private static AdminResponse Error(int status, string message, JsonObject? extra = null)
    {
        var body = new JsonObject { ["ok"] = false, ["error"] = message };
        if (extra != null)
        {
            foreach (var (k, v) in extra.ToList())
            {
                extra.Remove(k);
                body[k] = v;
            }
        }
        return Json(status, body);
    }

    private static JsonNode? ToNode<T>(T value) => JsonSerializer.SerializeToNode(value, JsonOpts);

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private static JsonArray DocsJson(List<DocEntry> list) =>
        new(list.Select(d => (JsonNode)new JsonObject { ["name"] = d.Name, ["size"] = d.Size, ["mtime"] = d.Mtime }).ToArray());

    // --- PIN -----------------------------------------------------------------

    private static bool RateLimited()
    {
        lock (PinFails)
        {
            PinFails.RemoveAll(t => (DateTime.UtcNow - t).TotalSeconds >= PinFailWindowSeconds);
            return PinFails.Count >= PinMaxFails;
        }
    }

    private bool PinOk(string pin) =>
        (pin.Length > 0 && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(pin), System.Text.Encoding.UTF8.GetBytes(_sessionPin))) ||
        _config().CheckPin(pin);

    // --- belépési pont -------------------------------------------------------

    public async Task<AdminResponse> HandleAsync(string method, string path, string? bodyText, bool apiHeader)
    {
        try
        {
            return await RouteAsync(method, path, bodyText, apiHeader);
        }
        catch (AdminException ex)
        {
            return Error(400, ex.Message);
        }
        catch (Exception ex)
        {
            Log.Error($"Admin végpont hiba ({path}): {ex}");
            return Error(500, $"belső hiba: {ex.Message}");
        }
    }

    private async Task<AdminResponse> RouteAsync(string method, string path, string? bodyText, bool apiHeader)
    {
        if (method == "GET")
        {
            return path switch
            {
                "/theme" => Ok(new JsonObject { ["theme"] = ReadTheme() }),
                "/version" => Ok(VersionSnapshot()),
                _ => Error(404, "ismeretlen végpont"),
            };
        }
        if (method != "POST") return Error(404, "ismeretlen végpont");

        JsonObject? data = null;
        try
        {
            data = string.IsNullOrEmpty(bodyText) ? null : JsonNode.Parse(bodyText) as JsonObject;
        }
        catch (JsonException)
        {
            data = null;
        }

        if (path == "/theme")
        {
            var theme = data?["theme"]?.GetValueKind() == JsonValueKind.String ? data["theme"]!.GetValue<string>() : "";
            if (theme is not ("light" or "dark")) return Error(400, "érvénytelen téma");
            Paths.WriteAtomic(ThemeFile, theme + "\n");
            return Ok(new JsonObject { ["theme"] = theme });
        }

        if (!apiHeader) return Error(403, "tiltott kérés");
        if (!PinPaths.Contains(path)) return Error(404, "ismeretlen végpont");
        if (data == null) return Error(400, "hibás kérés");

        if (RateLimited()) return Error(429, "túl sok próbálkozás, várj egy percet");
        if (!_config().HasPin) return Error(503, "nincs beállítva admin PIN");
        var pin = data["pin"] is JsonValue pv && pv.GetValueKind() == JsonValueKind.String ? pv.GetValue<string>() : "";
        if (!PinOk(pin))
        {
            lock (PinFails) PinFails.Add(DateTime.UtcNow);
            return Error(403, "rossz PIN");
        }
        lock (PinFails) PinFails.Clear();

        string Str(string key) => data[key] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : "";

        switch (path)
        {
            case "/auth":
                return Ok();

            case "/docs/list":
                return Ok(new JsonObject { ["docs"] = DocsJson(DocsInbox.DocsEntries()) });

            case "/docs/inbox":
                return Ok(new JsonObject { ["inbox"] = DocsJson(DocsInbox.InboxEntries()) });

            case "/docs/process":
            {
                var (ok, detail) = await Task.Run(DocsInbox.Process);
                var lists = new JsonObject
                {
                    ["docs"] = DocsJson(DocsInbox.DocsEntries()),
                    ["inbox"] = DocsJson(DocsInbox.InboxEntries()),
                };
                return ok ? Ok(lists) : Error(500, $"a feldolgozás nem sikerült: {detail}", lists);
            }

            case "/docs/inbox/delete":
            {
                var name = DocsInbox.SafeName(Str("name"));
                if (name.Length == 0) return Error(400, "érvénytelen fájlnév");
                var file = Path.Combine(Paths.InboxDir, name);
                if (!File.Exists(file)) return Error(404, "nincs ilyen beérkező fájl");
                File.Delete(file);
                return Ok(new JsonObject { ["inbox"] = DocsJson(DocsInbox.InboxEntries()) });
            }

            case "/docs/delete":
            {
                var name = DocsInbox.SafeName(Str("name"));
                if (name.Length == 0) return Error(400, "érvénytelen fájlnév");
                if (!File.Exists(Path.Combine(Paths.DocsDir, name))) return Error(404, "nincs ilyen dokumentum");
                DocsInbox.Delete(name);
                return Ok(new JsonObject { ["docs"] = DocsJson(DocsInbox.DocsEntries()) });
            }

            case "/discover":
            {
                var url = Str("url").Trim();
                if (!System.Text.RegularExpressions.Regex.IsMatch(url, "^https?://", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ||
                    !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Host.Length == 0 || u.UserInfo.Length > 0)
                {
                    return Error(400, "érvénytelen http(s) cím");
                }
                try
                {
                    var result = await Task.Run(() => SiteDiscovery.DiscoverAsync(url));
                    return Ok(ToNode(result)!.AsObject());
                }
                catch (AdminException ex)
                {
                    return Error(502, ex.Message);
                }
                catch (Exception ex)
                {
                    return Error(502, $"a domainek keresése nem sikerült: {ex.Message}");
                }
            }

            case "/config":
            {
                try
                {
                    var (config, _) = await AdminGitHub.FetchAsync(_config());
                    return Ok(new JsonObject { ["config"] = config, ["meta"] = ConfigMeta() });
                }
                catch (AdminException ex)
                {
                    return Error(502, ex.Message);
                }
                catch (Exception ex)
                {
                    return Error(502, $"a konfiguráció nem olvasható: {ex.Message}");
                }
            }

            case "/save":
            {
                var config = data["config"];
                var errors = AdminConfig.Validate(config);
                if (errors.Count > 0)
                {
                    return Error(400, errors[0], new JsonObject { ["errors"] = new JsonArray(errors.Select(e => (JsonNode)e).ToArray()) });
                }
                var normalized = AdminConfig.Normalize((JsonObject)config!);
                try
                {
                    await AdminGitHub.SaveAsync(_config(), normalized);
                }
                catch (AdminException ex)
                {
                    return Error(502, ex.Message);
                }
                Log.Info("Admin felület: allowlist mentve a GitHubra");
                if (_afterSave != null)
                {
                    try
                    {
                        await _afterSave();
                    }
                    catch (Exception ex)
                    {
                        Log.Warn($"Szinkron a mentés után sikertelen: {ex.Message}");
                    }
                }
                return Ok(new JsonObject
                {
                    ["message"] = "Mentve. A kiosk a következő frissítéskor (vagy újraindításkor) alkalmazza.",
                    ["config"] = JsonNode.Parse(normalized.ToJsonString()),
                });
            }

            case "/usb/list" or "/usb/mode" or "/usb/eject" or "/usb/import":
                return await UsbAsync(path, data, Str);

            case "/update":
                return await UpdateAsync(Str("action"));

            case "/power":
            {
                var action = Str("action");
                if (action is not ("reboot" or "poweroff")) return Error(400, "Ismeretlen művelet.");
                Log.Info($"Admin felület: {(action == "reboot" ? "újraindítás" : "leállítás")}");
                if (Environment.GetEnvironmentVariable("KIOSK_TEST_SKIP_POWER") != "1")
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo("shutdown.exe", action == "reboot" ? "/r /t 0" : "/s /t 0")
                        {
                            CreateNoWindow = true,
                            UseShellExecute = false,
                        });
                    }
                    catch (Exception ex)
                    {
                        return Error(400, $"A művelet nem indult el: {ex.Message}");
                    }
                }
                return Ok(new JsonObject { ["action"] = action });
            }
        }
        return Error(404, "ismeretlen végpont");
    }

    // --- USB ----------------------------------------------------------------

    private static async Task<AdminResponse> UsbAsync(string path, JsonObject data, Func<string, string> str)
    {
        try
        {
            switch (path)
            {
                case "/usb/mode":
                    UsbDrives.SetMode(str("mode"));
                    break;
                case "/usb/eject":
                    await Task.Run(() => UsbDrives.Eject(str("device")));
                    break;
                case "/usb/import":
                {
                    var files = data["files"] is JsonArray arr
                        ? arr.Select(n => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : "").ToList()
                        : null;
                    var (copied, skipped) = await Task.Run(() => UsbDrives.Import(str("device"), files));
                    var (ok, detail) = copied.Count > 0 ? await Task.Run(DocsInbox.Process) : (true, "");
                    var body = new JsonObject
                    {
                        ["ok"] = ok,
                        ["copied"] = new JsonArray(copied.Select(c => (JsonNode)c).ToArray()),
                        ["skipped"] = new JsonArray(skipped.Select(c => (JsonNode)c).ToArray()),
                        ["error"] = ok ? "" : $"a fájlok bekerültek, de a feldolgozás nem sikerült: {detail}",
                        ["docs"] = DocsJson(DocsInbox.DocsEntries()),
                    };
                    return Json(ok ? 200 : 500, body);
                }
            }
        }
        catch (AdminException ex)
        {
            return Error(400, ex.Message);
        }
        catch (IOException ex)
        {
            return Error(500, $"USB hiba: {ex.Message}");
        }

        // /usb/list (és a fenti műveletek után a friss állapot)
        var devices = await Task.Run(UsbDrives.Devices);
        var list = new JsonArray(devices.Select(d => (JsonNode)new JsonObject
        {
            ["id"] = d.Id,
            ["label"] = d.Label,
            ["fstype"] = d.FsType,
            ["size"] = d.Size,
            ["files"] = new JsonArray(d.Files.Select(f => (JsonNode)new JsonObject
            {
                ["path"] = f.Path,
                ["size"] = f.Size,
                ["too_big"] = f.TooBig,
            }).ToArray()),
            ["truncated"] = d.Truncated,
        }).ToArray());
        return Ok(new JsonObject { ["mode"] = UsbDrives.Mode, ["devices"] = list });
    }

    // --- programfrissítés ---------------------------------------------------------

    /// <summary>A /version válasza: telepített verzió, az önfrissítő utolsó állapota, platform.</summary>
    public static JsonObject VersionSnapshot()
    {
        var info = new JsonObject
        {
            ["version"] = AppInfo.Version,
            ["latest"] = "",
            ["result"] = "",
            ["checked"] = "",
            ["platform"] = "windows",
        };
        if (SelfUpdate.LoadStatus() is { } st)
        {
            info["latest"] = st.Latest ?? "";
            info["result"] = st.State switch
            {
                "naprakész" => "up-to-date",
                "frissítve" => "updated",
                "elérhető" => "available",
                "hiba" => "failed",
                _ => st.State,
            };
            info["checked"] = st.Checked.ToString("yyyy-MM-dd HH:mm");
        }
        return info;
    }

    private static async Task<AdminResponse> UpdateAsync(string action)
    {
        var settings = UpdateSettings.Load();
        if (action == "check")
        {
            try
            {
                var latest = await SelfUpdate.GetLatestAsync(settings ?? new UpdateSettings());
                var snap = VersionSnapshot();
                if (latest == null)
                {
                    return Ok(Merge(snap, new JsonObject { ["available"] = false, ["message"] = "A legújabb kiadásban nincs Windows csomag." }));
                }
                var available = latest.Version > SelfUpdate.CurrentVersion;
                snap["latest"] = latest.Version.ToString();
                return Ok(Merge(snap, new JsonObject
                {
                    ["available"] = available,
                    ["message"] = available ? $"Új verzió: {latest.Version}" : "Naprakész.",
                }));
            }
            catch (Exception ex)
            {
                return Error(500, $"A frissítés keresése nem sikerült: {ex.Message}", VersionSnapshot());
            }
        }
        if (action == "start")
        {
            if (settings == null)
            {
                return Error(500, "Ez a példány nem az install.ps1-gyel lett telepítve, ezért nem frissíthető innen.", VersionSnapshot());
            }
            try
            {
                var message = SelfUpdate.RequestUpdateNow();
                Log.Info("Admin felület: frissítés most");
                return Ok(Merge(VersionSnapshot(), new JsonObject { ["started"] = true, ["message"] = message }));
            }
            catch (Exception ex)
            {
                return Error(500, $"A frissítés nem indult el: {ex.Message}", VersionSnapshot());
            }
        }
        return Error(500, "Ismeretlen művelet.", VersionSnapshot());
    }

    private static JsonObject Merge(JsonObject a, JsonObject b)
    {
        foreach (var (k, v) in b.ToList())
        {
            b.Remove(k);
            a[k] = v;
        }
        return a;
    }

    // --- egyéb ----------------------------------------------------------------

    private JsonObject ConfigMeta()
    {
        var c = _config();
        return new JsonObject
        {
            ["owner"] = c.GitHubOwner,
            ["repo"] = c.GitHubRepo,
            ["path"] = c.GitHubPath,
            ["ref"] = c.GitHubRef,
            ["has_write_token"] = c.HasWriteToken,
            ["write_token_hint"] = "Add meg a Windows admin (Ctrl+Alt+A) „Írásjogú token” mezőjében, majd Mentés.",
        };
    }

    public static string ThemeFile => Path.Combine(Paths.StateDir, "theme");

    public static string ReadTheme()
    {
        try
        {
            return File.Exists(ThemeFile) && File.ReadAllText(ThemeFile).Trim() == "dark" ? "dark" : "light";
        }
        catch (IOException)
        {
            return "light";
        }
    }
}
