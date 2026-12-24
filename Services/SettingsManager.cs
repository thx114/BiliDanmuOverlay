using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BiliDanmuOverlay.Models;

namespace BiliDanmuOverlay.Services;

public static class SettingsManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("BiliDanmuOverlay.v1.DPAPI");

    public static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BiliDanmuOverlay");

    public static string SettingsFilePath => Path.Combine(SettingsDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
                return new AppSettings();

            string json = File.ReadAllText(SettingsFilePath, Encoding.UTF8);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();

            settings.SessData = Unprotect(settings.EncryptedSessData);
            settings.BiliJct = Unprotect(settings.EncryptedBiliJct);
            settings.SendHotkey ??= HotkeyGesture.DefaultSendHotkey();
            settings.LockHotkey ??= HotkeyGesture.DefaultLockHotkey();
            settings.RecentRooms ??= [];

            // Migrate v1 boxed-overlay defaults to v2 pure transparent overlay defaults
            if (settings.SettingsVersion < 2)
            {
                settings.BackgroundOpacity = 0.0;
                settings.WindowOpacity = 1.0;
                settings.MessageLifetimeSeconds = 12.0;
                settings.IsLocked = true;
                settings.SettingsVersion = 2;
                Save(settings);
            }

            // Clamp sane bounds
            settings.MaxMessages = Math.Clamp(settings.MaxMessages, 20, 500);
            settings.MessageLifetimeSeconds = Math.Clamp(settings.MessageLifetimeSeconds, 0.0, 300.0);
            settings.FontSize = Math.Clamp(settings.FontSize, 10, 32);
            settings.WindowOpacity = Math.Clamp(settings.WindowOpacity, 0.25, 1.0);
            settings.BackgroundOpacity = Math.Clamp(settings.BackgroundOpacity, 0.0, 0.95);
            settings.WindowWidth = Math.Clamp(settings.WindowWidth, 240, 1400);
            settings.WindowHeight = Math.Clamp(settings.WindowHeight, 160, 1400);

            return settings;
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            settings.EncryptedSessData = Protect(settings.SessData);
            settings.EncryptedBiliJct = Protect(settings.BiliJct);

            string json = JsonSerializer.Serialize(settings, JsonOptions);
            string tempPath = SettingsFilePath + ".tmp";
            File.WriteAllText(tempPath, json, Encoding.UTF8);
            File.Move(tempPath, SettingsFilePath, overwrite: true);
        }
        catch
        {
            // Swallow disk save failures silently rather than crashing overlay
        }
    }

    private static string Protect(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return string.Empty;
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(plainText);
            byte[] protectedBytes = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(protectedBytes);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string Unprotect(string cipherText)
    {
        if (string.IsNullOrEmpty(cipherText)) return string.Empty;
        try
        {
            byte[] cipherBytes = Convert.FromBase64String(cipherText);
            byte[] plainBytes = ProtectedData.Unprotect(cipherBytes, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch
        {
            return string.Empty;
        }
    }
}
