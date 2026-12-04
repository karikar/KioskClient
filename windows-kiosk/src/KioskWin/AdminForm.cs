using System.Diagnostics;

namespace KioskWin;

internal enum AdminResult
{
    None,
    Saved,
    ExitKiosk,
}

/// <summary>
/// Helyi admin felület (Ctrl+Alt+A, PIN után): GitHub forrás és tokenek, PIN,
/// időzítések, kiosk mód, azonnali szinkron, kilépés, újraindítás/leállítás.
/// A „Tartalom szerkesztése” gomb a Debian kioskéval azonos admin felületet
/// nyitja meg (<see cref="AdminWebForm"/>): weboldalak, domainek, TV,
/// dokumentumok, USB, programfrissítés.
/// </summary>
internal sealed class AdminForm : Form
{
    private readonly KioskConfig _config;
    private readonly Func<KioskConfig, Task<SyncResult>> _syncNow;

    private readonly TextBox _siteName = new();
    private readonly TextBox _owner = new();
    private readonly TextBox _repo = new();
    private readonly TextBox _ref = new();
    private readonly TextBox _path = new();
    private readonly TextBox _token = new() { UseSystemPasswordChar = true, PlaceholderText = "változatlan" };
    private readonly CheckBox _clearToken = new() { Text = "Token törlése (nyilvános repó)", AutoSize = true };
    private readonly TextBox _writeToken = new() { UseSystemPasswordChar = true, PlaceholderText = "változatlan" };
    private readonly CheckBox _clearWriteToken = new() { Text = "Írásjogú token törlése", AutoSize = true };
    private readonly NumericUpDown _syncMinutes = new() { Minimum = 1, Maximum = 1440 };
    private readonly NumericUpDown _bypassMinutes = new() { Minimum = 1, Maximum = 240 };
    private readonly CheckBox _kioskMode = new() { Text = "Kiosk mód (teljes képernyő, rendszerbillentyűk tiltása)", AutoSize = true };
    private readonly CheckBox _enforce = new() { Text = "Csak az engedélyezett domainek érhetők el", AutoSize = true };
    private readonly TextBox _pin1 = new() { UseSystemPasswordChar = true, MaxLength = 8, PlaceholderText = "változatlan" };
    private readonly TextBox _pin2 = new() { UseSystemPasswordChar = true, MaxLength = 8 };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(640, 0) };
    private readonly Label _updateStatus = new() { AutoSize = true, MaximumSize = new Size(640, 0) };

    public AdminResult Result { get; private set; } = AdminResult.None;
    public KioskConfig UpdatedConfig { get; private set; }

    public AdminForm(KioskConfig config, Func<KioskConfig, Task<SyncResult>> syncNow, bool firstRun)
    {
        _config = config;
        _syncNow = syncNow;
        UpdatedConfig = config;

        Text = $"KIOSK admin – verzió {AppInfo.Version}";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        TopMost = true;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 11f);
        BackColor = Color.White;
        Padding = new Padding(16, 16, 16, 12);

        // A beállítások görgethető részben vannak, a gombsor mindig látszik alul:
        // kisebb képernyőn (vagy nagy méretezésnél) sem lóg ki semmi.
        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Location = new Point(0, 0) };
        _grid = grid;
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 420));

        void Section(string title)
        {
            var l = new Label
            {
                Text = title,
                AutoSize = true,
                Font = new Font(Font, FontStyle.Bold),
                ForeColor = Color.FromArgb(0x0b, 0x57, 0xd0),
                Margin = new Padding(0, 14, 0, 4),
            };
            grid.Controls.Add(l);
            grid.SetColumnSpan(l, 2);
        }

        void Row(string label, Control control)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 12, 6) });
            control.Dock = DockStyle.Fill;
            grid.Controls.Add(control);
        }

        void Full(Control control)
        {
            grid.Controls.Add(control);
            grid.SetColumnSpan(control, 2);
        }

        if (firstRun)
        {
            Full(new Label
            {
                Text = "Első indítás: add meg az allowlist helyét a GitHubon és egy admin PIN-t.",
                AutoSize = true,
                MaximumSize = new Size(640, 0),
            });
        }

        Section("Tartalom");
        Full(new Label
        {
            Text = "Kezdőoldal, weboldalak, extra domainek, rejtett URL-ek, Samsung TV, helyi dokumentumok, " +
                   "USB tallózó – ugyanaz a felület, mint a Debian kioskon. A mentés a GitHubra kerül " +
                   "(ehhez írásjogú token kell, lent).",
            AutoSize = true,
            MaximumSize = new Size(640, 0),
        });
        var content = new Button
        {
            Text = "Tartalom szerkesztése…",
            AutoSize = true,
            MinimumSize = new Size(0, 44),
            Padding = new Padding(10, 2, 10, 2),
            Margin = new Padding(0, 6, 0, 0),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(0x0b, 0x57, 0xd0),
            ForeColor = Color.White,
        };
        content.Click += (_, _) => OpenContentEditor();
        Full(content);

        Section("Kiosk");
        Row("Megjelenített név", _siteName);
        Row("Szinkron (perc)", _syncMinutes);
        Row("PIN-es feloldás (perc)", _bypassMinutes);
        Full(_kioskMode);
        Full(_enforce);

        Section("GitHub allowlist");
        Row("Tulajdonos", _owner);
        Row("Repó", _repo);
        Row("Ág (branch)", _ref);
        Row("Fájl", _path);
        Row("Token (Contents: Read-only)", _token);
        Full(_clearToken);
        Row("Írásjogú token (Read and write)", _writeToken);
        Full(_clearWriteToken);

        Section("Admin PIN (4–8 számjegy)");
        Row("Új PIN", _pin1);
        Row("Új PIN még egyszer", _pin2);

        Section("Programfrissítés");
        Full(_updateStatus);
        var updateButtons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0) };
        foreach (var (text, handler) in new (string, EventHandler)[]
                 {
                     ("Frissítés keresése", async (_, _) => await CheckUpdates()),
                     ("Frissítés most", (_, _) => UpdateNow()),
                 })
        {
            var b = new Button
            {
                Text = text,
                AutoSize = true,
                MinimumSize = new Size(0, 40),
                Padding = new Padding(8, 2, 8, 2),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(0xf4, 0xf7, 0xfb),
            };
            b.Click += handler;
            updateButtons.Controls.Add(b);
        }
        Full(updateButtons);

        Section("Állapot");
        Full(_status);

        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(0, 12, 0, 0), WrapContents = true };
        _buttons = buttons;
        Button Btn(string text, EventHandler onClick, bool primary = false)
        {
            var b = new Button
            {
                Text = text,
                AutoSize = true,
                MinimumSize = new Size(0, 40),
                Padding = new Padding(8, 2, 8, 2),
                FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Color.FromArgb(0x0b, 0x57, 0xd0) : Color.FromArgb(0xf4, 0xf7, 0xfb),
                ForeColor = primary ? Color.White : Color.Black,
            };
            b.Click += onClick;
            buttons.Controls.Add(b);
            return b;
        }

        var save = Btn("Mentés", (_, _) => Save(), primary: true);
        Btn("Szinkron most", async (_, _) => await SyncNow());
        Btn("Mégse", (_, _) => Close());
        Btn("Kilépés a kioskból", (_, _) => ExitKiosk());
        Btn("Windows újraindítása", (_, _) => Power(restart: true));
        Btn("Leállítás", (_, _) => Power(restart: false));

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(grid);
        Controls.Add(scroll);
        Controls.Add(buttons);
        AcceptButton = save;

        LoadValues();
        UpdateStatus(null);
        ShowUpdateStatus(null);
    }

    private readonly TableLayoutPanel _grid;
    private readonly FlowLayoutPanel _buttons;

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // Méret a tartalomhoz, de legfeljebb a képernyő munkaterülete.
        var area = Screen.FromControl(this).WorkingArea;
        var gridSize = _grid.PreferredSize;
        var chrome = Size - ClientSize;
        var width = Math.Min(gridSize.Width + SystemInformation.VerticalScrollBarWidth + Padding.Horizontal,
                             area.Width - chrome.Width);
        var buttonsHeight = _buttons.GetPreferredSize(new Size(width - Padding.Horizontal, 0)).Height;
        var height = Math.Min(gridSize.Height + buttonsHeight + Padding.Vertical,
                              area.Height - chrome.Height);
        ClientSize = new Size(width, height);
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
    }

    private void LoadValues()
    {
        _siteName.Text = _config.SiteName;
        _owner.Text = _config.GitHubOwner;
        _repo.Text = _config.GitHubRepo;
        _ref.Text = _config.GitHubRef;
        _path.Text = _config.GitHubPath;
        _syncMinutes.Value = Math.Clamp(_config.SyncMinutes, 1, 1440);
        _bypassMinutes.Value = Math.Clamp(_config.BypassMinutes, 1, 240);
        _kioskMode.Checked = _config.KioskMode;
        _enforce.Checked = _config.EnforceAllowlist;
        if (!_config.HasPin) _pin1.PlaceholderText = "kötelező";
    }

    private void ShowUpdateStatus(string? extra)
    {
        var settings = UpdateSettings.Load();
        var status = SelfUpdate.LoadStatus();
        var lines = new List<string> { $"Telepített verzió: {AppInfo.Version}" };
        if (settings == null)
        {
            lines.Add("Az önfrissítés nincs beállítva (nem az install.ps1-gyel telepített példány).");
        }
        else
        {
            var window = settings.Window.Length > 0 ? $", karbantartási ablak: {settings.Window}" : "";
            lines.Add($"Forrás: {settings.Owner}/{settings.Repo} – {(settings.Enabled ? "automatikus, óránként" : "KIKAPCSOLVA")}{window}");
        }
        if (status != null)
        {
            lines.Add($"Utolsó ellenőrzés: {status.Checked:yyyy-MM-dd HH:mm} – {status.State}: {status.Message}");
        }
        if (extra != null) lines.Add(extra);
        _updateStatus.Text = string.Join(Environment.NewLine, lines);
    }

    private async Task CheckUpdates()
    {
        UseWaitCursor = true;
        Enabled = false;
        try
        {
            var latest = await SelfUpdate.GetLatestAsync(UpdateSettings.Load() ?? new UpdateSettings());
            ShowUpdateStatus(latest == null
                ? "Keresés: a legújabb kiadásban nincs Windows csomag."
                : latest.Version > SelfUpdate.CurrentVersion
                    ? $"Keresés: ELÉRHETŐ az új verzió: {latest.Version} – „Frissítés most”."
                    : $"Keresés: naprakész (legújabb kiadás: {latest.Version}).");
        }
        catch (Exception ex)
        {
            ShowUpdateStatus($"Keresés: hiba – {ex.Message}");
        }
        finally
        {
            Enabled = true;
            UseWaitCursor = false;
        }
    }

    private void UpdateNow()
    {
        if (UpdateSettings.Load() == null)
        {
            Warn("Ez a példány nem az install.ps1-gyel lett telepítve, ezért nem frissíthető innen.");
            return;
        }
        if (MessageBox.Show(this, "Frissítés most? Ha van újabb verzió, települ, és a kiosk néhány percen belül újraindul.",
                "Programfrissítés", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }
        try
        {
            ShowUpdateStatus(SelfUpdate.RequestUpdateNow());
            Log.Info("Admin: frissítés most");
        }
        catch (Exception ex)
        {
            Warn(ex.Message);
        }
    }

    private void UpdateStatus(string? extra)
    {
        var last = GitHubSync.LoadLast();
        var cached = GitHubSync.LoadCached();
        var lines = new List<string>
        {
            $"Token: {(_config.HasToken ? "beállítva" : "nincs")} · Írásjogú token: {(_config.HasWriteToken ? "beállítva" : "nincs")} · PIN: {(_config.HasPin ? "beállítva" : "NINCS")}",
            cached != null
                ? $"Betöltött lista: {cached.SiteCount} oldal, {cached.Domains.Count} domain"
                : "Betöltött lista: nincs (még nem sikerült szinkronizálni)",
            last != null
                ? $"Utolsó szinkron: {last.Time:yyyy-MM-dd HH:mm:ss} – {(last.Ok ? "OK" : "HIBA")}: {last.Message}"
                : "Utolsó szinkron: –",
            $"Adatmappa: {Paths.Root}",
            $"Dokumentumok: {Paths.DocsDir}",
        };
        if (extra != null) lines.Add(extra);
        _status.Text = string.Join(Environment.NewLine, lines);
    }

    private KioskConfig? BuildConfig()
    {
        var c = _config.Clone();
        c.SiteName = _siteName.Text.Trim();
        c.GitHubOwner = _owner.Text.Trim();
        c.GitHubRepo = _repo.Text.Trim();
        c.GitHubRef = _ref.Text.Trim();
        c.GitHubPath = _path.Text.Trim();
        c.SyncMinutes = (int)_syncMinutes.Value;
        c.BypassMinutes = (int)_bypassMinutes.Value;
        c.KioskMode = _kioskMode.Checked;
        c.EnforceAllowlist = _enforce.Checked;

        if (c.GitHubOwner.Length == 0 || c.GitHubRepo.Length == 0)
        {
            Warn("A tulajdonos és a repó megadása kötelező.");
            return null;
        }

        if (_clearToken.Checked) c.SetToken(null);
        else if (_token.Text.Trim().Length > 0) c.SetToken(_token.Text);
        if (_clearWriteToken.Checked) c.SetWriteToken(null);
        else if (_writeToken.Text.Trim().Length > 0) c.SetWriteToken(_writeToken.Text);

        if (_pin1.Text.Length > 0 || _pin2.Text.Length > 0)
        {
            if (_pin1.Text != _pin2.Text)
            {
                Warn("A két PIN nem egyezik.");
                return null;
            }
            if (!KioskConfig.IsValidPinFormat(_pin1.Text))
            {
                Warn("A PIN 4–8 számjegy legyen.");
                return null;
            }
            c.SetPin(_pin1.Text);
        }
        else if (!c.HasPin)
        {
            Warn("Admin PIN megadása kötelező.");
            return null;
        }
        return c;
    }

    private void Save()
    {
        var c = BuildConfig();
        if (c == null) return;
        try
        {
            c.Save();
        }
        catch (Exception ex)
        {
            Warn($"A beállítás nem menthető ({Paths.ConfigFile}): {ex.Message}");
            return;
        }
        Log.Info("Admin: beállítások mentve");
        UpdatedConfig = c;
        Result = AdminResult.Saved;
        Close();
    }

    /// <summary>
    /// A tartalomszerkesztő a mezőkben éppen beírt beállításokkal (forrás, tokenek)
    /// dolgozik; ezek a „Mentés” gombbal maradnak meg tartósan.
    /// </summary>
    private void OpenContentEditor()
    {
        var c = BuildConfig();
        if (c == null) return;
        using var editor = new AdminWebForm(() => c, async () =>
        {
            var r = await _syncNow(c);
            UpdateStatus(r.Ok ? $"Szinkron a mentés után: OK – {r.Message}" : $"Szinkron a mentés után: HIBA – {r.Message}");
        });
        editor.ShowDialog(this);
        UpdateStatus(null);
        ShowUpdateStatus(null);
    }

    private async Task SyncNow()
    {
        var c = BuildConfig();
        if (c == null) return;
        UseWaitCursor = true;
        Enabled = false;
        try
        {
            var r = await _syncNow(c);
            UpdateStatus(r.Ok ? $"Szinkron most: OK – {r.Message}" : $"Szinkron most: HIBA – {r.Message}");
        }
        finally
        {
            Enabled = true;
            UseWaitCursor = false;
        }
    }

    private void ExitKiosk()
    {
        if (MessageBox.Show(this, "Biztosan kilépsz a kioskból? Újra a Start menüből vagy kijelentkezés/belépés után indul.",
                "Kilépés", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }
        Log.Info("Admin: kilépés a kioskból");
        Result = AdminResult.ExitKiosk;
        Close();
    }

    private void Power(bool restart)
    {
        var what = restart ? "újraindítod" : "leállítod";
        if (MessageBox.Show(this, $"Biztosan {what} a gépet?", "Windows", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }
        Log.Info(restart ? "Admin: újraindítás" : "Admin: leállítás");
        try
        {
            Process.Start(new ProcessStartInfo("shutdown.exe", restart ? "/r /t 0" : "/s /t 0")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            });
        }
        catch (Exception ex)
        {
            Warn($"Nem sikerült: {ex.Message}");
        }
    }

    private void Warn(string text) =>
        MessageBox.Show(this, text, "KIOSK admin", MessageBoxButtons.OK, MessageBoxIcon.Warning);
}
