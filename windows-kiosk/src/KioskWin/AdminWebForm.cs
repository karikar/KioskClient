using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace KioskWin;

/// <summary>
/// A kiosk tartalmának szerkesztése ugyanazzal a felülettel, mint a Debian
/// kioskon (<c>debian-kiosk/web/admin.html</c>): weboldalak, extra domainek,
/// rejtett URL-ek, Samsung TV, helyi dokumentumok, USB tallózó, frissítés,
/// újraindítás. Az oldal a <c>https://admin.kiosk.example/</c> virtuális
/// címen fut egy külön WebView2-ben; a kéréseit nem hálózat, hanem az
/// <see cref="AdminBackend"/> szolgálja ki, így más program nem éri el.
/// </summary>
internal sealed class AdminWebForm : Form
{
    public const string Host = "admin.kiosk.example";
    private static string Origin => $"https://{Host}";

    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly AdminBackend _backend;
    private readonly string _sessionPin = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    private CoreWebView2Environment? _env;

    public AdminWebForm(Func<KioskConfig> config, Func<Task>? afterSave)
    {
        _backend = new AdminBackend(config, _sessionPin, afterSave);
        Text = "KIOSK admin – tartalom (weboldalak, TV, dokumentumok, USB)";
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Color.White;
        Controls.Add(_web);
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        try
        {
            // Külön profil: a kiosk böngészőjétől független (más beállításokkal indul).
            _env = await CoreWebView2Environment.CreateAsync(null, Paths.AdminWebViewDataDir,
                new CoreWebView2EnvironmentOptions { Language = "hu-HU" });
            await _web.EnsureCoreWebView2Async(_env);
        }
        catch (Exception ex)
        {
            Log.Error($"Admin WebView2 hiba: {ex}");
            MessageBox.Show(this, "A böngészőmotor (WebView2) nem indítható:\n\n" + ex.Message, "KIOSK admin",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }

        var core = _web.CoreWebView2;
        var s = core.Settings;
        s.AreDefaultContextMenusEnabled = false;
        s.AreDevToolsEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.AreHostObjectsAllowed = false;

        core.AddWebResourceRequestedFilter($"{Origin}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnWebResourceRequested;
        core.NavigationStarting += (_, ev) =>
        {
            if (!ev.Uri.StartsWith(Origin + "/", StringComparison.OrdinalIgnoreCase)) ev.Cancel = true;
        };
        core.NewWindowRequested += (_, ev) => ev.Handled = true;
        core.DownloadStarting += (_, ev) => ev.Cancel = true;
        core.PermissionRequested += (_, ev) => ev.State = CoreWebView2PermissionState.Deny;

        // A Windows PIN-ablak már ellenőrizte a PIN-t: az oldal az egyszeri belépőkóddal
        // azonnal belép, nem kell még egyszer beírni.
        await core.AddScriptToExecuteOnDocumentCreatedAsync($$"""
            document.addEventListener('DOMContentLoaded', function () {
              var pin = document.getElementById('pin');
              var form = document.getElementById('gate-form');
              if (!pin || !form) return;
              pin.value = {{JsonSerializer.Serialize(_sessionPin)}};
              if (form.requestSubmit) form.requestSubmit(); else form.dispatchEvent(new Event('submit', { cancelable: true }));
            });
            """);
        core.Navigate($"{Origin}/");
    }

    private async void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_env == null || !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri) ||
            !uri.Host.Equals(Host, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var path = uri.AbsolutePath;
        var method = e.Request.Method.ToUpperInvariant();

        if (method == "GET" && path is "/" or "/index.html")
        {
            e.Response = Reply(200, "text/html", Resource("web/admin.html"));
            return;
        }
        if (method == "GET" && path == "/theme.js")
        {
            e.Response = Reply(200, "application/javascript", Resource("web/theme.js"));
            return;
        }

        // A kérés törzsét még a felületi szálon olvassuk ki (COM stream).
        string? body = null;
        if (e.Request.Content is { } stream)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);
            body = reader.ReadToEnd();
        }
        var apiHeader = e.Request.Headers.Contains("X-Kiosk-Admin") && e.Request.Headers.GetHeader("X-Kiosk-Admin") == "1";

        using var deferral = e.GetDeferral();
        AdminResponse result;
        try
        {
            result = await _backend.HandleAsync(method, path, body, apiHeader);
        }
        catch (Exception ex)
        {
            result = new AdminResponse(500, new System.Text.Json.Nodes.JsonObject { ["ok"] = false, ["error"] = ex.Message });
        }
        try
        {
            var json = result.Body.ToJsonString(new JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            e.Response = Reply(result.Status, "application/json", json);
        }
        catch (Exception ex)
        {
            Log.Warn($"Admin válasz hiba: {ex.Message}");
        }
        deferral.Complete();
    }

    private CoreWebView2WebResourceResponse Reply(int status, string contentType, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        return _env!.CreateWebResourceResponse(new MemoryStream(bytes), status, status == 200 ? "OK" : "Error",
            $"Content-Type: {contentType}; charset=utf-8\r\nCache-Control: no-store");
    }

    private static string Resource(string name)
    {
        using var stream = typeof(AdminWebForm).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Hiányzó beágyazott fájl: {name}");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
