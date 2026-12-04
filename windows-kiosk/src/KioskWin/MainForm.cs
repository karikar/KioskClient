using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace KioskWin;

/// <summary>Kilépési kódok a felügyelő (watchdog) folyamat felé.</summary>
internal static class ExitCodes
{
    /// <summary>Admin kilépés: a felügyelő sem indítja újra.</summary>
    public const int Exit = 0;
    /// <summary>Újraindítás kérése (pl. kiosk mód váltás).</summary>
    public const int Restart = 2;
    /// <summary>A böngészőmotor összeomlott.</summary>
    public const int Crashed = 3;
    /// <summary>Új programverzió települt: a folyamat kilép, a felügyelő az új exe-t indítja.</summary>
    public const int Updated = 4;
}

/// <summary>
/// A kiosk böngészőablaka: WebView2 + érintésbarát felső sáv
/// (Vissza / Előre / Kezdőlap / Engedélyezett oldalak). A Debian kiosk proxy
/// allowlistjét itt a WebView2 kérésszűrése valósítja meg, domain szinten.
/// </summary>
internal sealed class MainForm : Form
{
    private static readonly Color BarBack = Color.FromArgb(0xf4, 0xf7, 0xfb);
    private static readonly Color BarBorder = Color.FromArgb(0xc7, 0xd4, 0xe6);
    private static readonly Color Ink = Color.FromArgb(0x0e, 0x1a, 0x2f);
    private static readonly Color Accent = Color.FromArgb(0xf5, 0xb3, 0x01);
    private static readonly Color Link = Color.FromArgb(0x0b, 0x57, 0xd0);

    private KioskConfig _config;
    private NormalizedAllowlist _allowlist = new();
    private DomainFilter _filter = new([]);
    private DateTime? _bypassUntil;
    private bool _allowClose;
    private bool _syncing;
    private KeyboardLock? _keyboardLock;
    private CoreWebView2Environment? _env;

    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly Panel _bar = new() { Dock = DockStyle.Top };
    private readonly Button _back;
    private readonly Button _forward;
    private readonly Button _sites;
    private readonly Button _lockButton;
    private readonly Label _status = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight };
    private readonly ContextMenuStrip _sitesMenu = new();
    private readonly System.Windows.Forms.Timer _syncTimer = new();
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _usbTimer = new() { Interval = 3000 };
    private bool _usbBusy;
    private DateTime _statusUntil = DateTime.MinValue;

    public int ExitCode { get; private set; } = ExitCodes.Exit;

    public MainForm(KioskConfig config)
    {
        _config = config;
        Text = $"{config.SiteName} – KIOSK";
        BackColor = Color.White;
        Font = new Font("Segoe UI", 12f);
        KeyPreview = true;

        _bar.Height = LogicalToDeviceUnits(58);
        _bar.BackColor = BarBack;
        _bar.Padding = new Padding(LogicalToDeviceUnits(8), LogicalToDeviceUnits(6), LogicalToDeviceUnits(12), LogicalToDeviceUnits(6));
        _bar.Paint += (_, e) =>
        {
            using var pen = new Pen(BarBorder);
            e.Graphics.DrawLine(pen, 0, _bar.Height - 1, _bar.Width, _bar.Height - 1);
        };

        var left = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            WrapContents = false,
            BackColor = BarBack,
        };
        _back = BarButton("◀  Vissza", (_, _) => { if (_web.CanGoBack) _web.GoBack(); });
        _forward = BarButton("Előre  ▶", (_, _) => { if (_web.CanGoForward) _web.GoForward(); });
        var home = BarButton("⌂  Kezdőlap", (_, _) => GoHome());
        home.BackColor = Accent;
        home.FlatAppearance.BorderColor = Color.FromArgb(0xc9, 0x92, 0x00);
        home.Font = new Font(Font, FontStyle.Bold);
        _sites = BarButton("Engedélyezett oldalak  ▾", (s, _) =>
        {
            var b = (Button)s!;
            _sitesMenu.Show(b, new Point(0, b.Height));
        });
        var reload = BarButton("⟳", (_, _) => _web.Reload());
        _lockButton = BarButton("🔒  Lezárás", (_, _) => Lock(manual: true));
        _lockButton.Visible = false;
        left.Controls.AddRange([_back, _forward, home, _sites, reload, _lockButton]);

        _status.ForeColor = Color.FromArgb(0x3f, 0x4f, 0x6b);
        _status.Font = new Font("Segoe UI", 11f);
        _bar.Controls.Add(_status);
        _bar.Controls.Add(left);

        _sitesMenu.Font = new Font("Segoe UI", 14f);
        _sitesMenu.ShowImageMargin = false;

        Controls.Add(_web);
        Controls.Add(_bar);

        _syncTimer.Tick += async (_, _) => await SyncAsync(userInitiated: false);
        _tick.Tick += (_, _) => OnTick();
        _usbTimer.Tick += async (_, _) => await PollUsbAsync();

        ApplyWindowMode();
    }

    private Button BarButton(string text, EventHandler onClick)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(LogicalToDeviceUnits(52), LogicalToDeviceUnits(44)),
            Padding = new Padding(LogicalToDeviceUnits(8), 0, LogicalToDeviceUnits(8), 0),
            Margin = new Padding(LogicalToDeviceUnits(4), 0, LogicalToDeviceUnits(4), 0),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.White,
            ForeColor = Ink,
            TabStop = false,
            Cursor = Cursors.Hand,
        };
        b.FlatAppearance.BorderColor = Color.FromArgb(0x8e, 0xa6, 0xc6);
        b.Click += onClick;
        return b;
    }

    private bool KioskActive => _config.KioskMode && !AppInfo.ForceWindowed;

    private void ApplyWindowMode()
    {
        if (KioskActive)
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1366, 768);
            TopMost = true;
            ShowInTaskbar = false;
            try
            {
                _keyboardLock ??= new KeyboardLock();
            }
            catch (Exception ex)
            {
                Log.Warn($"Billentyűzár nem aktív: {ex.Message}");
            }
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(LogicalToDeviceUnits(1366), LogicalToDeviceUnits(820));
            TopMost = false;
            ShowInTaskbar = true;
        }
    }

    // --- indulás ---------------------------------------------------------------

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        try
        {
            WebContent.WriteStaticFiles(Paths.WebDir);
            ApplyAllowlist(GitHubSync.LoadCached() ?? new NormalizedAllowlist(), navigateIfBlocked: false);
            WebContent.RenderDocs(Paths.WebDir, Paths.DocsDir);
            await InitWebViewAsync();
        }
        catch (Exception ex)
        {
            Log.Error($"Indítási hiba: {ex}");
            MessageBox.Show(this,
                "A böngészőmotor (Microsoft Edge WebView2 Runtime) nem indítható.\n\n" + ex.Message,
                "KIOSK", MessageBoxButtons.OK, MessageBoxIcon.Error);
            ExitCode = ExitCodes.Crashed;
            _allowClose = true;
            Close();
            return;
        }

        _syncTimer.Interval = _config.SyncMinutes * 60_000;
        _syncTimer.Start();
        _tick.Start();
        _usbTimer.Start();
        await SyncAsync(userInitiated: false);
    }

    private async Task InitWebViewAsync()
    {
        var options = new CoreWebView2EnvironmentOptions
        {
            Language = "hu-HU",
            AllowSingleSignOnUsingOSPrimaryAccount = false,
        };
        _env = await CoreWebView2Environment.CreateAsync(null, Paths.WebViewDataDir, options);
        await _web.EnsureCoreWebView2Async(_env);
        var core = _web.CoreWebView2;

        var s = core.Settings;
        s.AreDefaultContextMenusEnabled = false;
        s.AreDevToolsEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsBuiltInErrorPageEnabled = true;
        s.IsSwipeNavigationEnabled = true;
        s.IsPinchZoomEnabled = true;
        s.IsZoomControlEnabled = true;
        s.AreHostObjectsAllowed = false;
        s.IsWebMessageEnabled = true;

        core.SetVirtualHostNameToFolderMapping(DomainFilter.AppHost, Paths.WebDir, CoreWebView2HostResourceAccessKind.Allow);
        core.SetVirtualHostNameToFolderMapping(DomainFilter.FilesHost, Paths.DocsDir, CoreWebView2HostResourceAccessKind.Allow);

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += OnWebResourceRequested;
        core.NavigationStarting += OnNavigationStarting;
        core.FrameNavigationStarting += OnFrameNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.DownloadStarting += (_, e) =>
        {
            e.Cancel = true;
            ShowStatus("A letöltés a kioskon nem engedélyezett.");
        };
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.WebMessageReceived += OnWebMessageReceived;
        core.HistoryChanged += (_, _) => UpdateNavButtons();
        core.ContainsFullScreenElementChanged += (_, _) => _bar.Visible = !core.ContainsFullScreenElement;
        core.ProcessFailed += OnProcessFailed;

        core.Navigate(WebContent.StartUrl);
    }

    // --- allowlist -------------------------------------------------------------

    private void ApplyAllowlist(NormalizedAllowlist allowlist, bool navigateIfBlocked)
    {
        _allowlist = allowlist;
        _filter = new DomainFilter(allowlist.Domains);
        WebContent.RenderStart(Paths.WebDir, allowlist, _config.SiteName, DateTime.Now);
        RebuildSitesMenu();
        if (navigateIfBlocked && _web.CoreWebView2 is { } core && !IsAllowed(core.Source))
        {
            GoHome();
        }
    }

    private void RebuildSitesMenu()
    {
        _sitesMenu.Items.Clear();
        _sitesMenu.Items.Add("⌂  Kezdőlap", null, (_, _) => GoHome());
        _sitesMenu.Items.Add(new ToolStripSeparator());
        foreach (var site in _allowlist.Sites)
        {
            var item = new ToolStripMenuItem((site.Allowed ? "" : "🔒  ") + site.Title) { ToolTipText = site.Url };
            item.Click += (_, _) =>
            {
                if (site.Allowed || IsAllowed(site.Url)) Navigate(site.Url);
                else Unlock(site.Url);
            };
            _sitesMenu.Items.Add(item);
        }
        _sitesMenu.Items.Add(new ToolStripSeparator());
        _sitesMenu.Items.Add("Helyi dokumentumok", null, (_, _) => Navigate(WebContent.DocsUrl));
        if (_allowlist.Sites.Count == 0)
        {
            _sitesMenu.Items.Add(new ToolStripMenuItem("(a lista még nem töltődött le)") { Enabled = false });
        }
    }

    private bool BypassActive => _bypassUntil is { } until && DateTime.Now < until;

    private bool IsAllowed(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme == "https" && DomainFilter.IsInternalHost(uri.Host)) return true;
        if (!_config.EnforceAllowlist || BypassActive)
        {
            return uri.Scheme is "http" or "https" or "ws" or "wss" or "about" or "data" or "blob";
        }
        return _filter.IsAllowedUrl(url);
    }

    private static bool IsInternal(string url, string path) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) &&
        u.Host.Equals(DomainFilter.AppHost, StringComparison.OrdinalIgnoreCase) &&
        u.AbsolutePath.TrimStart('/').Equals(path, StringComparison.OrdinalIgnoreCase);

    // --- WebView2 események -------------------------------------------------

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        // A kezdőlap és a dokumentumlista minden megnyitáskor friss (dátum, új fájlok).
        try
        {
            if (IsInternal(e.Uri, WebContent.StartPath))
                WebContent.RenderStart(Paths.WebDir, _allowlist, _config.SiteName, DateTime.Now);
            else if (IsInternal(e.Uri, WebContent.DocsPath))
                WebContent.RenderDocs(Paths.WebDir, Paths.DocsDir);
        }
        catch (Exception ex)
        {
            Log.Warn($"Helyi oldal frissítése sikertelen: {ex.Message}");
        }

        if (IsAllowed(e.Uri)) return;
        e.Cancel = true;
        Log.Info($"Tiltott oldal: {e.Uri}");
        if (e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            BeginInvoke(() => _web.CoreWebView2?.Navigate(WebContent.BlockedUrl(e.Uri)));
        }
    }

    private void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!IsAllowed(e.Uri)) e.Cancel = true;
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (IsAllowed(e.Request.Uri) || _env == null) return;
        e.Response = _env.CreateWebResourceResponse(null, 403, "Forbidden", "Content-Type: text/plain");
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // Nincs új ablak/fül: a cél ugyanebben a nézetben nyílik meg (a szűrő itt is érvényes).
        e.Handled = true;
        if (!string.IsNullOrEmpty(e.Uri) && e.Uri != "about:blank") Navigate(e.Uri);
    }

    // Ctrl+Alt+A: rendszerszintű gyorsbillentyű, így akkor is működik, ha a
    // fókusz a weboldalon (a WebView2 belsejében) van.
    private const int WM_HOTKEY = 0x0312;
    private const int AdminHotkeyId = 0x4B41;
    private const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!RegisterHotKey(Handle, AdminHotkeyId, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.A))
        {
            Log.Warn("A Ctrl+Alt+A gyorsbillentyű foglalt; az admin a --admin kapcsolóval is elérhető");
        }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        UnregisterHotKey(Handle, AdminHotkeyId);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && (int)m.WParam == AdminHotkeyId)
        {
            BeginInvoke(OpenAdmin);
            return;
        }
        base.WndProc(ref m);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // Csak a saját, helyi oldalaink üzenhetnek; a távoli weboldalak nem.
        if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var src) || !DomainFilter.IsInternalHost(src.Host)) return;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
            var target = root.TryGetProperty("target", out var g) ? g.GetString() : null;
            switch (type)
            {
                case "unlock":
                    BeginInvoke(() => Unlock(target));
                    break;
                case "lock":
                    BeginInvoke(() => Lock(manual: true));
                    break;
            }
        }
        catch (JsonException)
        {
            // érvénytelen üzenet: figyelmen kívül
        }
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        Log.Error($"WebView2 folyamathiba: {e.ProcessFailedKind} ({e.Reason})");
        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            ExitCode = ExitCodes.Crashed;
            _allowClose = true;
            BeginInvoke(Close);
        }
        else if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
        {
            BeginInvoke(() => _web.Reload());
        }
    }

    // --- navigáció ----------------------------------------------------------

    private void Navigate(string url)
    {
        try
        {
            _web.CoreWebView2?.Navigate(url);
        }
        catch (ArgumentException)
        {
            ShowStatus("Érvénytelen webcím.");
        }
    }

    private void GoHome() => Navigate(WebContent.StartUrl);

    private void UpdateNavButtons()
    {
        _back.Enabled = _web.CanGoBack;
        _forward.Enabled = _web.CanGoForward;
    }

    // --- PIN-es feloldás ------------------------------------------------------

    private void Unlock(string? target)
    {
        var minutes = _config.BypassMinutes;
        if (!PinDialog.Ask(this, _config, "Szabad böngészés", $"PIN a szabad böngészéshez ({minutes} perc):")) return;
        _bypassUntil = DateTime.Now.AddMinutes(minutes);
        Log.Info($"PIN-es feloldás {minutes} percre");
        OnTick();
        if (!string.IsNullOrEmpty(target) && Uri.TryCreate(target, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
        {
            Navigate(target);
        }
        else
        {
            Toast($"Szabad böngészés bekapcsolva ({minutes} perc). Utána automatikusan visszazár.");
        }
    }

    private void Lock(bool manual)
    {
        var wasOpen = _bypassUntil != null;
        _bypassUntil = null;
        _lockButton.Visible = false;
        if (wasOpen) Log.Info(manual ? "Böngészés visszazárva" : "A szabad böngészés lejárt");
        Toast(manual ? "Böngészés visszazárva." : "A szabad böngészés lejárt, a böngészés visszazárva.");
        if (_web.CoreWebView2 is { } core && !IsAllowed(core.Source)) GoHome();
        OnTick();
    }

    private void OnTick()
    {
        if (CheckRestartRequest()) return;
        if (_bypassUntil is { } until)
        {
            var left = until - DateTime.Now;
            if (left <= TimeSpan.Zero)
            {
                Lock(manual: false);
                return;
            }
            _lockButton.Visible = true;
            _status.ForeColor = Color.FromArgb(0x9a, 0x34, 0x12);
            _status.Text = $"🔓 Szabad böngészés: {(int)left.TotalMinutes:00}:{left.Seconds:00}";
            return;
        }
        if (DateTime.Now > _statusUntil)
        {
            _status.ForeColor = Color.FromArgb(0x3f, 0x4f, 0x6b);
            _status.Text = _allowlist.Sites.Count == 0 ? "⚠ Az engedélyezett oldalak listája még nem töltődött le" : "";
        }
    }

    private void ShowStatus(string text, int seconds = 8)
    {
        if (BypassActive) return;
        _status.ForeColor = Link;
        _status.Text = text;
        _statusUntil = DateTime.Now.AddSeconds(seconds);
    }

    /// <summary>Üzenet a helyi oldal toast-sávjába (ha az látszik), és a felső sávba.</summary>
    private void Toast(string text)
    {
        ShowStatus(text);
        try
        {
            _web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "toast", text }));
        }
        catch (Exception ex)
        {
            Log.Warn($"Toast hiba: {ex.Message}");
        }
    }

    // --- szinkron -------------------------------------------------------------

    private async Task<SyncResult> SyncAsync(bool userInitiated, KioskConfig? config = null)
    {
        if (_syncing) return new SyncResult(false, false, "Egy szinkron már folyamatban van.", null);
        _syncing = true;
        try
        {
            var r = await GitHubSync.SyncAsync(config ?? _config);
            if (r.Ok && r.Allowlist != null && (r.Changed || _allowlist.Sites.Count == 0))
            {
                ApplyAllowlist(r.Allowlist, navigateIfBlocked: true);
                if (_web.CoreWebView2 is { } core && (IsInternal(core.Source, WebContent.StartPath) || IsInternal(core.Source, WebContent.BlockedPath)))
                {
                    core.Reload();
                }
            }
            else if (!r.Ok && !userInitiated)
            {
                ShowStatus($"⚠ Szinkron hiba: {r.Message}", 60);
            }
            return r;
        }
        finally
        {
            _syncing = false;
        }
    }

    // --- USB automatikus import -------------------------------------------------

    /// <summary>
    /// Az admin felületen bekapcsolható „Automatikus import” mód: a bedugott USB
    /// minden támogatott fájlja a helyi dokumentumok közé kerül.
    /// </summary>
    private async Task PollUsbAsync()
    {
        if (_usbBusy) return;
        _usbBusy = true;
        try
        {
            var (copied, detail) = await Task.Run(() =>
            {
                var c = UsbDrives.PollAutoImport();
                return c.Count > 0 ? (c, DocsInbox.Process().Detail) : (c, "");
            });
            if (copied.Count == 0) return;
            Toast(detail.Length == 0
                ? $"USB: {copied.Count} fájl bekerült a helyi dokumentumok közé."
                : $"USB: {copied.Count} fájl bemásolva, de nem mind dolgozható fel: {detail}");
            if (_web.CoreWebView2 is { } core && IsInternal(core.Source, WebContent.DocsPath)) GoDocs();
        }
        catch (Exception ex)
        {
            Log.Warn($"USB figyelés hiba: {ex.Message}");
        }
        finally
        {
            _usbBusy = false;
        }
    }

    private void GoDocs() => Navigate(WebContent.DocsUrl);

    // --- admin ----------------------------------------------------------------

    private bool _adminOpen;
    private bool _restartFlagBroken;

    /// <summary>
    /// Az önfrissítő (SYSTEM) a state\restart-requested fájllal jelzi, hogy új
    /// verzió települt: a böngésző kilép, a felügyelő pedig már az új exe-t indítja.
    /// Nyitott PIN-/admin ablak alatt vár.
    /// </summary>
    private bool CheckRestartRequest()
    {
        if (_restartFlagBroken || _adminOpen || OwnedForms.Length > 0 || !File.Exists(SelfUpdate.RestartFlag)) return false;
        try
        {
            File.Delete(SelfUpdate.RestartFlag);
        }
        catch (Exception ex)
        {
            // Ha nem törölhető, ne induljon újra végtelen ciklusban.
            _restartFlagBroken = true;
            Log.Warn($"Az újraindítási jelzés nem törölhető: {ex.Message}");
            return false;
        }
        Log.Info("Programfrissítés miatt újraindulás");
        ExitCode = ExitCodes.Updated;
        _allowClose = true;
        Close();
        return true;
    }

    private void OpenAdmin()
    {
        if (_adminOpen) return;
        _adminOpen = true;
        try
        {
            if (!PinDialog.Ask(this, _config, "KIOSK admin", "Admin PIN:")) return;
            using var admin = new AdminForm(_config, c => SyncAsync(userInitiated: true, c), firstRun: false);
            admin.ShowDialog(this);
            switch (admin.Result)
            {
                case AdminResult.ExitKiosk:
                    ExitCode = ExitCodes.Exit;
                    _allowClose = true;
                    Close();
                    break;
                case AdminResult.Saved:
                    var old = _config;
                    _config = admin.UpdatedConfig;
                    if (old.KioskMode != _config.KioskMode)
                    {
                        ExitCode = ExitCodes.Restart;
                        _allowClose = true;
                        Close();
                        return;
                    }
                    _syncTimer.Interval = _config.SyncMinutes * 60_000;
                    Text = $"{_config.SiteName} – KIOSK";
                    ApplyAllowlist(_allowlist, navigateIfBlocked: true);
                    _ = SyncAsync(userInitiated: false);
                    break;
            }
        }
        finally
        {
            _adminOpen = false;
        }
    }

    // --- bezárás ----------------------------------------------------------------

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Alt+F4 és társai: kiosk módban a felhasználó nem zárhatja be az ablakot.
        if (!_allowClose && KioskActive && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            return;
        }
        if (!_allowClose && !KioskActive && e.CloseReason == CloseReason.UserClosing)
        {
            ExitCode = ExitCodes.Exit;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _keyboardLock?.Dispose();
            _syncTimer.Dispose();
            _tick.Dispose();
            _usbTimer.Dispose();
            _sitesMenu.Dispose();
        }
        base.Dispose(disposing);
    }
}
