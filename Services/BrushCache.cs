using System.Collections.Concurrent;
using System.Windows.Media;

namespace BiliDanmuOverlay.Services;

/// <summary>
/// Caches frozen WPF SolidColorBrush instances to eliminate per-message brush allocations
/// and dependency-property overhead, keeping memory usage low and flat over long sessions.
/// </summary>
public static class BrushCache
{
    private static readonly ConcurrentDictionary<uint, SolidColorBrush> Cache = new();

    public static SolidColorBrush Get(byte a, byte r, byte g, byte b)
    {
        uint key = ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;
        if (Cache.TryGetValue(key, out var existing))
            return existing;

        // Keep cache bounded so arbitrary incoming danmaku RGB colors cannot grow memory unboundedly
        if (Cache.Count > 256)
            Cache.Clear();

        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        Cache[key] = brush;
        return brush;
    }

    public static SolidColorBrush FromRgb(int rgb, byte alpha = 255)
    {
        byte r = (byte)((rgb >> 16) & 0xFF);
        byte g = (byte)((rgb >> 8) & 0xFF);
        byte b = (byte)(rgb & 0xFF);
        return Get(alpha, r, g, b);
    }

    public static SolidColorBrush FromHex(string hex, SolidColorBrush fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try
        {
            var span = hex.AsSpan().Trim();
            if (span.StartsWith("#")) span = span[1..];

            if (span.Length == 6)
            {
                byte r = Convert.ToByte(span[..2].ToString(), 16);
                byte g = Convert.ToByte(span[2..4].ToString(), 16);
                byte b = Convert.ToByte(span[4..6].ToString(), 16);
                return Get(255, r, g, b);
            }
            if (span.Length == 8)
            {
                byte a = Convert.ToByte(span[..2].ToString(), 16);
                byte r = Convert.ToByte(span[2..4].ToString(), 16);
                byte g = Convert.ToByte(span[4..6].ToString(), 16);
                byte b = Convert.ToByte(span[6..8].ToString(), 16);
                return Get(a, r, g, b);
            }
        }
        catch
        {
            // ignore invalid hex
        }
        return fallback;
    }

    public static readonly SolidColorBrush White = Get(255, 245, 247, 250);
    public static readonly SolidColorBrush MutedText = Get(220, 170, 180, 195);
    public static readonly SolidColorBrush TimestampText = Get(160, 150, 162, 178);
    public static readonly SolidColorBrush UserDefault = Get(255, 130, 212, 250);
    public static readonly SolidColorBrush UserSelf = Get(255, 110, 245, 180);
    public static readonly SolidColorBrush UserCaptain = Get(255, 90, 180, 255);
    public static readonly SolidColorBrush UserAdmiral = Get(255, 210, 130, 255);
    public static readonly SolidColorBrush UserGovernor = Get(255, 255, 190, 90);
    public static readonly SolidColorBrush GiftText = Get(255, 255, 210, 110);
    public static readonly SolidColorBrush GuardText = Get(255, 255, 145, 200);
    public static readonly SolidColorBrush SystemText = Get(220, 160, 195, 220);
    public static readonly SolidColorBrush ErrorText = Get(255, 255, 120, 120);
    public static readonly SolidColorBrush InteractText = Get(185, 165, 178, 194);
    public static readonly SolidColorBrush Transparent = Get(0, 0, 0, 0);
    public static readonly SolidColorBrush SuperChatBg = Get(210, 44, 62, 110);
    public static readonly SolidColorBrush SuperChatBorder = Get(255, 255, 196, 80);
    public static readonly SolidColorBrush GuardBg = Get(155, 86, 36, 90);
    public static readonly SolidColorBrush MedalDefaultBg = Get(200, 74, 110, 168);
}
