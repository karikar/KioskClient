namespace KioskWin;

/// <summary>Érintésbarát PIN-kérő ablak számbillentyűzettel és próbálkozás-korláttal.</summary>
internal sealed class PinDialog : Form
{
    private const int MaxAttempts = 5;
    private static readonly TimeSpan LockoutTime = TimeSpan.FromMinutes(1);
    private static int _failures;
    private static DateTime _lockedUntil = DateTime.MinValue;

    private readonly TextBox _pin;
    private readonly Label _message;
    private readonly Func<string, bool> _check;

    private PinDialog(string title, string prompt, Func<string, bool> check)
    {
        _check = check;
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 14f);
        BackColor = Color.White;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(20);

        var layout = new TableLayoutPanel
        {
            ColumnCount = 3,
            AutoSize = true,
            Dock = DockStyle.Fill,
        };
        for (var i = 0; i < 3; i++) layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));

        var header = new Label { Text = prompt, AutoSize = true, Margin = new Padding(4, 0, 4, 10) };
        layout.Controls.Add(header, 0, 0);
        layout.SetColumnSpan(header, 3);

        _pin = new TextBox
        {
            UseSystemPasswordChar = true,
            MaxLength = 8,
            Font = new Font("Segoe UI", 24f),
            TextAlign = HorizontalAlignment.Center,
            Dock = DockStyle.Fill,
            Margin = new Padding(4, 0, 4, 8),
        };
        _pin.KeyPress += (_, e) =>
        {
            if (!char.IsControl(e.KeyChar) && !char.IsAsciiDigit(e.KeyChar)) e.Handled = true;
        };
        layout.Controls.Add(_pin, 0, 1);
        layout.SetColumnSpan(_pin, 3);

        _message = new Label { AutoSize = true, ForeColor = Color.Firebrick, Margin = new Padding(4, 0, 4, 8) };
        layout.Controls.Add(_message, 0, 2);
        layout.SetColumnSpan(_message, 3);

        string[] keys = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "⌫", "0", "OK"];
        for (var i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            var b = new Button
            {
                Text = key,
                Size = new Size(100, 64),
                Font = new Font("Segoe UI", 20f, key == "OK" ? FontStyle.Bold : FontStyle.Regular),
                FlatStyle = FlatStyle.Flat,
                BackColor = key == "OK" ? Color.FromArgb(0x0b, 0x57, 0xd0) : Color.FromArgb(0xf4, 0xf7, 0xfb),
                ForeColor = key == "OK" ? Color.White : Color.FromArgb(0x0e, 0x1a, 0x2f),
                Margin = new Padding(5),
                TabStop = false,
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(0xc7, 0xd4, 0xe6);
            b.Click += (_, _) => OnKey(key);
            layout.Controls.Add(b, i % 3, 3 + i / 3);
        }

        var cancel = new Button
        {
            Text = "Mégse",
            DialogResult = DialogResult.Cancel,
            Dock = DockStyle.Fill,
            Height = 52,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(5, 12, 5, 0),
        };
        layout.Controls.Add(cancel, 0, 7);
        layout.SetColumnSpan(cancel, 3);

        Controls.Add(layout);
        CancelButton = cancel;
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                OnKey("OK");
            }
        };
        Shown += (_, _) => _pin.Focus();
    }

    private void OnKey(string key)
    {
        switch (key)
        {
            case "⌫":
                if (_pin.Text.Length > 0) _pin.Text = _pin.Text[..^1];
                break;
            case "OK":
                Submit();
                break;
            default:
                if (_pin.Text.Length < _pin.MaxLength) _pin.Text += key;
                break;
        }
        _pin.Focus();
        _pin.SelectionStart = _pin.Text.Length;
    }

    private void Submit()
    {
        if (DateTime.Now < _lockedUntil)
        {
            _message.Text = $"Túl sok hibás próbálkozás. Várj {(int)Math.Ceiling((_lockedUntil - DateTime.Now).TotalSeconds)} mp-et.";
            return;
        }
        if (_check(_pin.Text))
        {
            _failures = 0;
            DialogResult = DialogResult.OK;
            Close();
            return;
        }
        _failures++;
        _pin.Clear();
        Log.Warn("Hibás PIN");
        if (_failures >= MaxAttempts)
        {
            _failures = 0;
            _lockedUntil = DateTime.Now + LockoutTime;
            _message.Text = "Túl sok hibás próbálkozás. Várj 1 percet.";
        }
        else
        {
            _message.Text = "Hibás PIN.";
        }
    }

    /// <summary>PIN bekérése; true, ha helyes.</summary>
    public static bool Ask(IWin32Window? owner, KioskConfig config, string title, string prompt)
    {
        if (!config.HasPin)
        {
            MessageBox.Show(owner, "Nincs beállítva PIN. Az admin felületen (Ctrl+Alt+A) állítható be.",
                title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        using var dlg = new PinDialog(title, prompt, config.CheckPin);
        return dlg.ShowDialog(owner) == DialogResult.OK;
    }
}
