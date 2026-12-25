using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using BiliDanmuOverlay.Models;
using BiliDanmuOverlay.Services;

namespace BiliDanmuOverlay.Views;

/// <summary>
/// Ultra-lightweight direct-draw danmaku surface.
/// Eliminates ListBox, ScrollViewer, ListBoxItem, Run DependencyObjects, Storyboards, and DropShadowEffect,
/// slashing RAM footprint and avoiding all WPF recycling/animation leaks.
/// </summary>
public sealed class DanmuCanvas : FrameworkElement
{
    public const long FadeOutDurationMs = 450;

    private static readonly SolidColorBrush ShadowBrush = BrushCache.Get(225, 0, 0, 0);
    private static readonly SolidColorBrush RoomCountBrush = BrushCache.Get(235, 241, 245, 249);

    private readonly List<DanmuMessage> _messages = new(32);

    private Typeface _typeface = new("Microsoft YaHei UI");
    private double _fontSize = 14.5;
    private bool _showMedal = true;
    private bool _showTimestamp = false;
    private bool _showRoomCount = true;
    private int _maxMessages = 100;
    private double _lastRenderWidth = -1;
    private int _layoutVersion = 1;

    private int _roomCount = -1;
    private FormattedText? _roomCountMainFt;
    private FormattedText? _roomCountShadowFt;
    private int _roomCountLayoutVersion = -1;
    private int _roomCountCachedValue = int.MinValue;

    public int MessageCount => _messages.Count;

    public DanmuCanvas()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    public void ApplyStyle(
        string fontFamily,
        double fontSize,
        bool showMedal,
        bool showTimestamp,
        bool showRoomCount,
        int maxMessages)
    {
        _typeface = new Typeface(
            new FontFamily(string.IsNullOrWhiteSpace(fontFamily) ? "Microsoft YaHei UI" : fontFamily),
            FontStyles.Normal,
            FontWeights.Normal,
            FontStretches.Normal);
        _fontSize = fontSize;
        _showMedal = showMedal;
        _showTimestamp = showTimestamp;
        _showRoomCount = showRoomCount;
        _maxMessages = maxMessages;

        while (_messages.Count > _maxMessages)
            _messages.RemoveAt(0);

        _layoutVersion++;
        InvalidateVisual();
    }

    public void SetRoomCount(int count)
    {
        if (_roomCount == count) return;
        _roomCount = count;
        if (_showRoomCount)
            InvalidateVisual();
    }

    public void AddMessage(DanmuMessage msg)
    {
        _messages.Add(msg);
        while (_messages.Count > _maxMessages)
            _messages.RemoveAt(0);

        InvalidateVisual();
    }

    public void Clear()
    {
        if (_messages.Count == 0) return;
        _messages.Clear();
        InvalidateVisual();
    }

    /// <summary>
    /// Removes expired messages and returns whether the canvas needs a repaint right now
    /// and whether any expiring messages remain (so caller can stop timer when idle!).
    /// </summary>
    public (bool NeedsMoreTicks, bool HasFadingNow) TickExpiration(long nowTickMs)
    {
        if (_messages.Count == 0)
            return (false, false);

        bool changed = false;
        bool hasAnyExpiring = false;
        bool hasFadingNow = false;

        for (int i = _messages.Count - 1; i >= 0; i--)
        {
            var m = _messages[i];
            if (m.ExpireAtTickMs <= 0) continue;

            hasAnyExpiring = true;
            long remaining = m.ExpireAtTickMs - nowTickMs;
            if (remaining <= 0)
            {
                _messages.RemoveAt(i);
                changed = true;
            }
            else if (remaining <= FadeOutDurationMs)
            {
                hasFadingNow = true;
            }
        }

        if (changed || hasFadingNow)
            InvalidateVisual();

        return (_messages.Count > 0 && hasAnyExpiring, hasFadingNow);
    }

    protected override void OnRender(DrawingContext dc)
    {
        bool drawCount = _showRoomCount && _roomCount >= 0;
        if (_messages.Count == 0 && !drawCount) return;

        double width = ActualWidth;
        double height = ActualHeight;
        if (width < 40 || height < 20) return;

        if (Math.Abs(width - _lastRenderWidth) > 0.5)
        {
            _lastRenderWidth = width;
            _layoutVersion++;
        }

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double bottomY = height - 4;

        // Persistent pure-digit room count anchored cleanly at the bottom-left (no label text, zero border)
        if (drawCount)
        {
            EnsureRoomCountFormattedText(dpi);
            if (_roomCountMainFt is not null && _roomCountShadowFt is not null)
            {
                double countY = height - _roomCountMainFt.Height - 2;
                dc.DrawText(_roomCountShadowFt, new Point(8, countY + 1));
                dc.DrawText(_roomCountMainFt, new Point(7, countY));
                bottomY = countY - 4;
            }
        }

        if (_messages.Count == 0) return;

        double maxTextWidth = Math.Max(40, width - 16);
        long now = Environment.TickCount64;

        // Draw bottom-up so newest danmaku sit cleanly above the room count and older ones drift upward
        for (int i = _messages.Count - 1; i >= 0; i--)
        {
            var msg = _messages[i];
            EnsureFormattedText(msg, maxTextWidth, dpi);

            var mainText = msg.CachedMainText!;
            var shadowText = msg.CachedShadowText!;

            double padX = msg.IsCard ? 7 : 3;
            double padY = msg.IsCard ? 4 : 2;
            double itemHeight = mainText.Height + padY * 2;
            double topY = bottomY - itemHeight;

            if (topY + itemHeight < 0)
                break;

            double alpha = 1.0;
            if (msg.ExpireAtTickMs > 0)
            {
                long remaining = msg.ExpireAtTickMs - now;
                if (remaining <= 0) continue;
                if (remaining < FadeOutDurationMs)
                    alpha = Math.Clamp(remaining / (double)FadeOutDurationMs, 0.0, 1.0);
            }

            bool pushedOpacity = alpha < 0.999;
            if (pushedOpacity)
                dc.PushOpacity(alpha);

            if (msg.IsCard)
            {
                var cardRect = new Rect(4, topY, Math.Min(width - 8, mainText.Width + padX * 2 + 4), itemHeight);
                dc.DrawRoundedRectangle(msg.CardBackground, null, cardRect, 6, 6);
            }

            double textX = 4 + padX;
            double textY = topY + padY;

            dc.DrawText(shadowText, new Point(textX + 1, textY + 1));
            dc.DrawText(mainText, new Point(textX, textY));

            if (pushedOpacity)
                dc.Pop();

            bottomY = topY - 3;
        }
    }

    private void EnsureRoomCountFormattedText(double pixelsPerDip)
    {
        if (_roomCountLayoutVersion == _layoutVersion &&
            _roomCountCachedValue == _roomCount &&
            _roomCountMainFt is not null &&
            _roomCountShadowFt is not null)
        {
            return;
        }

        string digits = _roomCount.ToString(CultureInfo.InvariantCulture);
        double sz = Math.Max(11, _fontSize - 1.0);

        _roomCountMainFt = new FormattedText(
            digits,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            _typeface,
            sz,
            RoomCountBrush,
            null,
            TextFormattingMode.Display,
            pixelsPerDip);
        _roomCountMainFt.SetFontWeight(FontWeights.SemiBold);

        _roomCountShadowFt = new FormattedText(
            digits,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            _typeface,
            sz,
            ShadowBrush,
            null,
            TextFormattingMode.Display,
            pixelsPerDip);
        _roomCountShadowFt.SetFontWeight(FontWeights.SemiBold);

        _roomCountCachedValue = _roomCount;
        _roomCountLayoutVersion = _layoutVersion;
    }

    private void EnsureFormattedText(DanmuMessage msg, double maxTextWidth, double pixelsPerDip)
    {
        if (msg.LayoutVersion == _layoutVersion && msg.CachedMainText is not null && msg.CachedShadowText is not null)
            return;

        var sb = new StringBuilder(64);
        var spans = new List<(int Start, int Length, Brush Brush, bool Bold, double SizeDelta)>(6);

        if (_showTimestamp)
        {
            int s = sb.Length;
            sb.Append(msg.Timestamp).Append(' ');
            spans.Add((s, sb.Length - s, BrushCache.TimestampText, false, -2.0));
        }

        if (msg.HasPriceBadge)
        {
            int s = sb.Length;
            sb.Append('[').Append(msg.PriceBadge).Append("] ");
            spans.Add((s, sb.Length - s, msg.CardBorderBrush, true, -0.5));
        }

        if (_showMedal && msg.HasMedal)
        {
            int s = sb.Length;
            sb.Append('[').Append(msg.MedalText).Append("] ");
            spans.Add((s, sb.Length - s, msg.MedalBrush, false, -1.5));
        }

        if (msg.HasGuardBadge && msg.Kind == DanmuMessageKind.Danmu)
        {
            int s = sb.Length;
            sb.Append('[').Append(msg.GuardBadge).Append("] ");
            spans.Add((s, sb.Length - s, msg.UserBrush, true, -1.0));
        }

        if (msg.HasUserName)
        {
            int s = sb.Length;
            sb.Append(msg.UserName);
            spans.Add((s, sb.Length - s, msg.UserBrush, true, 0));

            int sepStart = sb.Length;
            sb.Append(msg.Kind is DanmuMessageKind.Danmu or DanmuMessageKind.SuperChat ? "：" : " ");
            spans.Add((sepStart, sb.Length - sepStart, BrushCache.MutedText, false, 0));
        }

        int contentStart = sb.Length;
        sb.Append(msg.Content);
        spans.Add((contentStart, sb.Length - contentStart, msg.ContentBrush, false, 0));

        string fullText = sb.ToString();

        var mainFt = new FormattedText(
            fullText,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            _typeface,
            _fontSize,
            msg.ContentBrush,
            null,
            TextFormattingMode.Display,
            pixelsPerDip)
        {
            MaxTextWidth = maxTextWidth,
            Trimming = TextTrimming.None
        };

        var shadowFt = new FormattedText(
            fullText,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            _typeface,
            _fontSize,
            ShadowBrush,
            null,
            TextFormattingMode.Display,
            pixelsPerDip)
        {
            MaxTextWidth = maxTextWidth,
            Trimming = TextTrimming.None
        };

        foreach (var (start, length, brush, bold, sizeDelta) in spans)
        {
            if (length <= 0) continue;
            mainFt.SetForegroundBrush(brush, start, length);
            if (bold)
            {
                mainFt.SetFontWeight(FontWeights.SemiBold, start, length);
                shadowFt.SetFontWeight(FontWeights.SemiBold, start, length);
            }
            if (sizeDelta != 0)
            {
                double sz = Math.Max(10, _fontSize + sizeDelta);
                mainFt.SetFontSize(sz, start, length);
                shadowFt.SetFontSize(sz, start, length);
            }
        }

        msg.CachedMainText = mainFt;
        msg.CachedShadowText = shadowFt;
        msg.LayoutVersion = _layoutVersion;
    }
}
