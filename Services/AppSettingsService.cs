using System.Text.Json;
using CodaPulse.Models;
using Windows.Security.Credentials;
using Windows.Storage;

namespace CodaPulse.Services;

public sealed class AppSettingsService
{
    private const string SubsonicVaultResource = "CodaPulse.Subsonic";
    private const string HubVaultResource = "CodaPulse.TerminalHub";
    private const string HubVaultUser = "push_token";

    private const string KeyServerUrl = "ServerUrl";
    private const string KeyUsername = "Username";
    private const string KeyHubUrl = "HubUrl";
    private const string KeyDeviceName = "DeviceName";
    private const string KeyDeviceId = "DeviceId";
    private const string KeyVolume = "Volume";
    private const string KeyIsShuffle = "IsShuffle";
    private const string KeyRepeatMode = "RepeatMode";
    private const string KeyWindowWidthDip = "WindowWidthDip";
    private const string KeyWindowHeightDip = "WindowHeightDip";
    private const string KeyWindowX = "WindowX";
    private const string KeyWindowY = "WindowY";
    private const string KeyTheme = "Theme";

    private readonly Dictionary<string, string> _fallbackStore = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _fallbackPath;
    private readonly bool _useLocalSettings;

    public AppSettingsService()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _fallbackPath = Path.Combine(appData, "CodaPulse", "settings.json");

        try
        {
            _ = ApplicationData.Current.LocalSettings;
            _useLocalSettings = true;
        }
        catch
        {
            _useLocalSettings = false;
            LoadFallback();
        }

        if (string.IsNullOrWhiteSpace(DeviceId))
        {
            DeviceId = $"win-{Guid.NewGuid().ToString("N")[..12]}";
        }

        if (string.IsNullOrWhiteSpace(DeviceName))
        {
            DeviceName = "Surface Pro 11";
        }
    }

    public string ServerUrl
    {
        get => GetString(KeyServerUrl, string.Empty);
        set => SetString(KeyServerUrl, value?.Trim().TrimEnd('/') ?? string.Empty);
    }

    public string Username
    {
        get => GetString(KeyUsername, string.Empty);
        set => SetString(KeyUsername, value?.Trim() ?? string.Empty);
    }

    public string HubUrl
    {
        get => GetString(KeyHubUrl, string.Empty);
        set => SetString(KeyHubUrl, value?.Trim().TrimEnd('/') ?? string.Empty);
    }

    public string DeviceName
    {
        get => GetString(KeyDeviceName, "Surface Pro 11");
        set => SetString(KeyDeviceName, string.IsNullOrWhiteSpace(value) ? "Surface Pro 11" : value.Trim());
    }

    public string DeviceId
    {
        get => GetString(KeyDeviceId, string.Empty);
        private set => SetString(KeyDeviceId, value);
    }

    public double Volume
    {
        get => double.TryParse(GetString(KeyVolume, "0.85"), out var v) ? Math.Clamp(v, 0.0, 1.0) : 0.85;
        set => SetString(KeyVolume, Math.Clamp(value, 0.0, 1.0).ToString("0.###"));
    }

    public bool IsShuffle
    {
        get => bool.TryParse(GetString(KeyIsShuffle, "false"), out var b) && b;
        set => SetString(KeyIsShuffle, value ? "true" : "false");
    }

    public RepeatMode RepeatMode
    {
        get => Enum.TryParse<RepeatMode>(GetString(KeyRepeatMode, "Off"), out var r) ? r : RepeatMode.Off;
        set => SetString(KeyRepeatMode, value.ToString());
    }

    public int? WindowWidthDip
    {
        get => int.TryParse(GetString(KeyWindowWidthDip, string.Empty), out var v) && v > 0 ? v : null;
        set => SetString(KeyWindowWidthDip, value.HasValue ? value.Value.ToString() : string.Empty);
    }

    public int? WindowHeightDip
    {
        get => int.TryParse(GetString(KeyWindowHeightDip, string.Empty), out var v) && v > 0 ? v : null;
        set => SetString(KeyWindowHeightDip, value.HasValue ? value.Value.ToString() : string.Empty);
    }

    public int? WindowX
    {
        get => int.TryParse(GetString(KeyWindowX, string.Empty), out var v) ? v : null;
        set => SetString(KeyWindowX, value.HasValue ? value.Value.ToString() : string.Empty);
    }

    public int? WindowY
    {
        get => int.TryParse(GetString(KeyWindowY, string.Empty), out var v) ? v : null;
        set => SetString(KeyWindowY, value.HasValue ? value.Value.ToString() : string.Empty);
    }

    public string Theme
    {
        get => ThemeService.NormalizeThemeName(GetString(KeyTheme, ThemeService.TokyoStorm));
        set => SetString(KeyTheme, ThemeService.NormalizeThemeName(value));
    }

    public bool HasSubsonicCredentials =>
        !string.IsNullOrWhiteSpace(ServerUrl) &&
        !string.IsNullOrWhiteSpace(Username) &&
        !string.IsNullOrEmpty(GetSubsonicPassword());

    public bool HasHubConfigured => !string.IsNullOrWhiteSpace(HubUrl);

    public string GetSubsonicPassword()
    {
        var user = Username;
        if (string.IsNullOrWhiteSpace(user))
        {
            return string.Empty;
        }

        return ReadVaultSecret(SubsonicVaultResource, user);
    }

    public void SetSubsonicPassword(string username, string password)
    {
        ClearVaultResource(SubsonicVaultResource);
        if (!string.IsNullOrWhiteSpace(username) && !string.IsNullOrEmpty(password))
        {
            WriteVaultSecret(SubsonicVaultResource, username.Trim(), password);
        }
    }

    public string GetHubPushToken() => ReadVaultSecret(HubVaultResource, HubVaultUser);

    public void SetHubPushToken(string token)
    {
        ClearVaultResource(HubVaultResource);
        if (!string.IsNullOrWhiteSpace(token))
        {
            WriteVaultSecret(HubVaultResource, HubVaultUser, token.Trim());
        }
    }

    private static string ReadVaultSecret(string resource, string userName)
    {
        try
        {
            var vault = new PasswordVault();
            var cred = vault.Retrieve(resource, userName);
            cred.RetrievePassword();
            return cred.Password ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void WriteVaultSecret(string resource, string userName, string secret)
    {
        try
        {
            var vault = new PasswordVault();
            vault.Add(new PasswordCredential(resource, userName, secret));
        }
        catch
        {
            // Ignore vault errors if unavailable
        }
    }

    private static void ClearVaultResource(string resource)
    {
        try
        {
            var vault = new PasswordVault();
            var creds = vault.FindAllByResource(resource);
            foreach (var cred in creds)
            {
                vault.Remove(cred);
            }
        }
        catch
        {
            // FindAllByResource throws ElementNotFound when empty
        }
    }

    private string GetString(string key, string defaultValue)
    {
        if (_useLocalSettings)
        {
            if (ApplicationData.Current.LocalSettings.Values.TryGetValue(key, out var val) && val is string s)
            {
                return s;
            }
            return defaultValue;
        }

        return _fallbackStore.TryGetValue(key, out var fb) ? fb : defaultValue;
    }

    private void SetString(string key, string value)
    {
        if (_useLocalSettings)
        {
            ApplicationData.Current.LocalSettings.Values[key] = value;
            return;
        }

        _fallbackStore[key] = value;
        SaveFallback();
    }

    private void LoadFallback()
    {
        try
        {
            if (!File.Exists(_fallbackPath)) return;
            var json = File.ReadAllText(_fallbackPath);
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            if (dict is null) return;
            foreach (var kv in dict)
            {
                _fallbackStore[kv.Key] = kv.Value;
            }
        }
        catch
        {
            // Ignore corrupt fallback file
        }
    }

    private void SaveFallback()
    {
        try
        {
            var dir = Path.GetDirectoryName(_fallbackPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(_fallbackPath, JsonSerializer.Serialize(_fallbackStore));
        }
        catch
        {
            // Ignore I/O failures
        }
    }
}
