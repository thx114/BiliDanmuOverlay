using System.Windows.Media;
using BiliDanmuOverlay.Services;

namespace BiliDanmuOverlay.Models;

public enum DanmuMessageKind
{
    Danmu,
    SuperChat,
    Gift,
    Guard,
    Interact,
    System,
    Error
}

public sealed class DanmuMessage
{
    public DanmuMessageKind Kind { get; init; }
    public string Timestamp { get; init; } = DateTime.Now.ToString("HH:mm");
    public string UserName { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;
    public string MedalName { get; init; } = string.Empty;
    public int MedalLevel { get; init; }
    public int GuardLevel { get; init; } // 0=none, 1=总督, 2=提督, 3=舰长
    public string PriceBadge { get; init; } = string.Empty;

    /// <summary>
    /// Environment.TickCount64 when this message should be removed; 0 means never auto-expire.
    /// </summary>
    public long ExpireAtTickMs { get; set; }

    public SolidColorBrush UserBrush { get; init; } = BrushCache.UserDefault;
    public SolidColorBrush ContentBrush { get; init; } = BrushCache.White;
    public SolidColorBrush MedalBrush { get; init; } = BrushCache.MedalDefaultBg;
    public SolidColorBrush CardBackground { get; init; } = BrushCache.Transparent;
    public SolidColorBrush CardBorderBrush { get; init; } = BrushCache.Transparent;

    // Layout cache owned by DanmuCanvas (discarded automatically when message expires)
    internal FormattedText? CachedShadowText;
    internal FormattedText? CachedMainText;
    internal int LayoutVersion;

    public bool HasMedal => !string.IsNullOrEmpty(MedalName) && MedalLevel > 0;
    public bool HasUserName => !string.IsNullOrEmpty(UserName);
    public bool HasPriceBadge => !string.IsNullOrEmpty(PriceBadge);
    public bool IsCard => Kind is DanmuMessageKind.SuperChat or DanmuMessageKind.Guard;

    public string MedalText => HasMedal ? $"{MedalName} {MedalLevel}" : string.Empty;

    public string GuardBadge => GuardLevel switch
    {
        1 => "总",
        2 => "提",
        3 => "舰",
        _ => string.Empty
    };

    public bool HasGuardBadge => GuardLevel is 1 or 2 or 3;

    public static DanmuMessage CreateSystem(string message) => new()
    {
        Kind = DanmuMessageKind.System,
        Content = message,
        ContentBrush = BrushCache.SystemText
    };

    public static DanmuMessage CreateError(string message) => new()
    {
        Kind = DanmuMessageKind.Error,
        Content = message,
        ContentBrush = BrushCache.ErrorText
    };
}
