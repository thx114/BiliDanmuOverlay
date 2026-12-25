using System.Text.Json.Serialization;

namespace BiliDanmuOverlay.Models;

public sealed class AppSettings
{
    public int SettingsVersion { get; set; } = 2;

    public long RoomId { get; set; } = 0;
    public List<long> RecentRooms { get; set; } = [];

    // Hotkeys
    public HotkeyGesture SendHotkey { get; set; } = HotkeyGesture.DefaultSendHotkey();
    public HotkeyGesture LockHotkey { get; set; } = HotkeyGesture.DefaultLockHotkey();

    // Overlay layout & state
    public double WindowLeft { get; set; } = 60;
    public double WindowTop { get; set; } = 160;
    public double WindowWidth { get; set; } = 380;
    public double WindowHeight { get; set; } = 460;
    public bool IsLocked { get; set; } = true;

    // Appearance (pure transparent by default)
    public double WindowOpacity { get; set; } = 1.0;
    public double BackgroundOpacity { get; set; } = 0.0;
    public string BackgroundColorHex { get; set; } = "#0F141E";
    public string FontFamily { get; set; } = "Microsoft YaHei UI";
    public double FontSize { get; set; } = 14.5;

    // Auto-disappear & memory limits
    /// <summary>
    /// Seconds before each danmaku fades out and disappears. 0 means never auto-expire.
    /// </summary>
    public double MessageLifetimeSeconds { get; set; } = 12.0;
    public int MaxMessages { get; set; } = 100;

    // Filtering & HUD
    public bool ShowRoomCount { get; set; } = true;
    public bool ShowMedal { get; set; } = true;
    public bool ShowTimestamp { get; set; } = false;
    public bool ShowGift { get; set; } = true;
    public bool HideFreeGift { get; set; } = true;
    public bool ShowSuperChat { get; set; } = true;
    public bool ShowGuard { get; set; } = true;
    public bool ShowInteract { get; set; } = false;

    // Credentials (stored DPAPI-encrypted on disk)
    public string EncryptedSessData { get; set; } = string.Empty;
    public string EncryptedBiliJct { get; set; } = string.Empty;
    public string Buvid3 { get; set; } = string.Empty;
    public string Buvid4 { get; set; } = string.Empty;
    public long SavedUid { get; set; } = 0;
    public string SavedUserName { get; set; } = string.Empty;

    [JsonIgnore]
    public string SessData { get; set; } = string.Empty;

    [JsonIgnore]
    public string BiliJct { get; set; } = string.Empty;

    [JsonIgnore]
    public bool IsLoggedIn => !string.IsNullOrWhiteSpace(SessData) && !string.IsNullOrWhiteSpace(BiliJct);
}
