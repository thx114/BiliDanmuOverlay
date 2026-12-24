using System.Windows.Input;

namespace BiliDanmuOverlay.Models;

public sealed class HotkeyGesture
{
    public uint Modifiers { get; set; } // Win32 MOD_ALT=1, MOD_CONTROL=2, MOD_SHIFT=4, MOD_WIN=8
    public uint VirtualKey { get; set; } // Win32 VK_*

    public bool IsEmpty => VirtualKey == 0;

    public HotkeyGesture() { }

    public HotkeyGesture(uint modifiers, uint virtualKey)
    {
        Modifiers = modifiers;
        VirtualKey = virtualKey;
    }

    public static HotkeyGesture FromWpfKey(Key key, ModifierKeys wpfModifiers)
    {
        uint mods = 0;
        if (wpfModifiers.HasFlag(ModifierKeys.Alt)) mods |= 0x0001;
        if (wpfModifiers.HasFlag(ModifierKeys.Control)) mods |= 0x0002;
        if (wpfModifiers.HasFlag(ModifierKeys.Shift)) mods |= 0x0004;
        if (wpfModifiers.HasFlag(ModifierKeys.Windows)) mods |= 0x0008;

        int vk = KeyInterop.VirtualKeyFromKey(key);
        return new HotkeyGesture(mods, (uint)vk);
    }

    public static HotkeyGesture DefaultSendHotkey() =>
        FromWpfKey(Key.F8, ModifierKeys.None);

    public static HotkeyGesture DefaultLockHotkey() =>
        FromWpfKey(Key.L, ModifierKeys.Control | ModifierKeys.Alt);

    public string DisplayText
    {
        get
        {
            if (IsEmpty) return "未设置";

            var parts = new List<string>(4);
            if ((Modifiers & 0x0002) != 0) parts.Add("Ctrl");
            if ((Modifiers & 0x0001) != 0) parts.Add("Alt");
            if ((Modifiers & 0x0004) != 0) parts.Add("Shift");
            if ((Modifiers & 0x0008) != 0) parts.Add("Win");

            parts.Add(FormatVirtualKey(VirtualKey));
            return string.Join(" + ", parts);
        }
    }

    private static string FormatVirtualKey(uint vk)
    {
        var key = KeyInterop.KeyFromVirtualKey((int)vk);
        return key switch
        {
            Key.Oem3 => "` (~)",
            Key.OemMinus => "-",
            Key.OemPlus => "=",
            Key.OemOpenBrackets => "[",
            Key.OemCloseBrackets => "]",
            Key.Oem5 => "\\",
            Key.Oem1 => ";",
            Key.OemQuotes => "'",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemQuestion => "/",
            Key.Return => "Enter",
            Key.Space => "Space",
            Key.Back => "Backspace",
            Key.Capital => "CapsLock",
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            _ => key.ToString()
        };
    }

    public HotkeyGesture Clone() => new(Modifiers, VirtualKey);

    public bool EqualsGesture(HotkeyGesture? other) =>
        other is not null && Modifiers == other.Modifiers && VirtualKey == other.VirtualKey;
}
