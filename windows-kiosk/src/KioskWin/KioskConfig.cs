using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KioskWin;

/// <summary>
/// Helyi beállítások (<c>config.json</c>). A GitHub token DPAPI-val titkosítva
/// (gépszintű kulcs), a PIN csak sózott PBKDF2-SHA256 hash-ként tárolódik.
/// </summary>
internal sealed class KioskConfig
{
    public string SiteName { get; set; } = "Kiosk";

    public string GitHubOwner { get; set; } = "karikar";
    public string GitHubRepo { get; set; } = "kiosk";
    public string GitHubRef { get; set; } = "main";
    public string GitHubPath { get; set; } = "allowlist.json";

    /// <summary>DPAPI-val (LocalMachine) titkosított token, base64.</summary>
    public string? TokenProtected { get; set; }

    public string? PinHash { get; set; }
    public string? PinSalt { get; set; }
    public int PinIterations { get; set; } = 100_000;

    /// <summary>GitHub szinkron gyakorisága (perc).</summary>
    public int SyncMinutes { get; set; } = 10;

    /// <summary>A PIN-es szabad böngészés időtartama (perc).</summary>
    public int BypassMinutes { get; set; } = 15;

    /// <summary>Csak az allowlist domainjei érhetők el (a Debian proxy megfelelője).</summary>
    public bool EnforceAllowlist { get; set; } = true;

    /// <summary>Teljes képernyő, mindig felül, rendszerbillentyűk (Win, Alt+Tab…) tiltása.</summary>
    public bool KioskMode { get; set; } = true;

    [JsonIgnore]
    public bool HasPin => !string.IsNullOrEmpty(PinHash) && !string.IsNullOrEmpty(PinSalt);

    [JsonIgnore]
    public bool HasToken => !string.IsNullOrEmpty(TokenProtected);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static bool Exists => File.Exists(Paths.ConfigFile);

    public static KioskConfig Load()
    {
        try
        {
            if (File.Exists(Paths.ConfigFile))
            {
                var cfg = JsonSerializer.Deserialize<KioskConfig>(File.ReadAllText(Paths.ConfigFile), JsonOptions);
                if (cfg != null)
                {
                    cfg.Clamp();
                    return cfg;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error($"A config.json nem olvasható, alapértékek: {ex.Message}");
        }
        return new KioskConfig();
    }

    public void Save()
    {
        Clamp();
        Paths.WriteAtomic(Paths.ConfigFile, JsonSerializer.Serialize(this, JsonOptions));
    }

    public KioskConfig Clone() =>
        JsonSerializer.Deserialize<KioskConfig>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions)!;

    private void Clamp()
    {
        SyncMinutes = Math.Clamp(SyncMinutes, 1, 1440);
        BypassMinutes = Math.Clamp(BypassMinutes, 1, 240);
        if (string.IsNullOrWhiteSpace(SiteName)) SiteName = "Kiosk";
        if (string.IsNullOrWhiteSpace(GitHubRef)) GitHubRef = "main";
        if (string.IsNullOrWhiteSpace(GitHubPath)) GitHubPath = "allowlist.json";
    }

    // --- token ---------------------------------------------------------------

    public string? GetToken()
    {
        if (!HasToken) return null;
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(TokenProtected!), Entropy, DataProtectionScope.LocalMachine);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex)
        {
            Log.Error($"A token nem fejthető vissza (más gépről másolt config?): {ex.Message}");
            return null;
        }
    }

    public void SetToken(string? token)
    {
        token = token?.Trim();
        if (string.IsNullOrEmpty(token))
        {
            TokenProtected = null;
            return;
        }
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.LocalMachine);
        TokenProtected = Convert.ToBase64String(bytes);
    }

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("KioskClient.Windows.GitHubToken");

    // --- PIN -----------------------------------------------------------------

    public static bool IsValidPinFormat(string pin) =>
        pin.Length is >= 4 and <= 8 && pin.All(char.IsAsciiDigit);

    public void SetPin(string pin)
    {
        if (!IsValidPinFormat(pin)) throw new ArgumentException("A PIN 4–8 számjegy legyen.");
        var salt = RandomNumberGenerator.GetBytes(16);
        PinIterations = 100_000;
        PinSalt = Convert.ToBase64String(salt);
        PinHash = Convert.ToBase64String(Derive(pin, salt, PinIterations));
    }

    public bool CheckPin(string pin)
    {
        if (!HasPin) return false;
        try
        {
            var expected = Convert.FromBase64String(PinHash!);
            var actual = Derive(pin, Convert.FromBase64String(PinSalt!), PinIterations);
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static byte[] Derive(string pin, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, Math.Max(10_000, iterations), HashAlgorithmName.SHA256, 32);
}
