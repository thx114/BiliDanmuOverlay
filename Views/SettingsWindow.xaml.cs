using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BiliDanmuOverlay.Models;
using BiliDanmuOverlay.Native;
using BiliDanmuOverlay.Services;

namespace BiliDanmuOverlay.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly BiliApiClient _api;
    private readonly Action _onSettingsApplied;
    private readonly Action<long> _onConnectRoom;
    private readonly Action _onToggleAdjustMode;
    private readonly Action _onTestDanmu;
    private readonly Action<bool> _setHotkeysPaused;

    private HotkeyGesture _draftSendHotkey;
    private HotkeyGesture _draftLockHotkey;
    private bool _isInitializing = true;

    public SettingsWindow(
        AppSettings settings,
        BiliApiClient api,
        Action onSettingsApplied,
        Action<long> onConnectRoom,
        Action onToggleAdjustMode,
        Action onTestDanmu,
        Action<bool> setHotkeysPaused)
    {
        InitializeComponent();
        _settings = settings;
        _api = api;
        _onSettingsApplied = onSettingsApplied;
        _onConnectRoom = onConnectRoom;
        _onToggleAdjustMode = onToggleAdjustMode;
        _onTestDanmu = onTestDanmu;
        _setHotkeysPaused = setHotkeysPaused;

        _draftSendHotkey = settings.SendHotkey.Clone();
        _draftLockHotkey = settings.LockHotkey.Clone();

        PopulateFields();
        _isInitializing = false;

        Closed += (_, _) => _setHotkeysPaused(false);
    }

    private void PopulateFields()
    {
        RoomIdBox.Text = _settings.RoomId > 0 ? _settings.RoomId.ToString() : string.Empty;
        RenderRecentRooms();
        UpdateAccountStatusUi();
        UpdateAdjustButtonLabel();

        SendHotkeyBox.Text = _draftSendHotkey.DisplayText;
        LockHotkeyBox.Text = _draftLockHotkey.DisplayText;

        ShowRoomCountCheck.IsChecked = _settings.ShowRoomCount;
        ShowMedalCheck.IsChecked = _settings.ShowMedal;
        ShowTimestampCheck.IsChecked = _settings.ShowTimestamp;
        ShowGiftCheck.IsChecked = _settings.ShowGift;
        HideFreeGiftCheck.IsChecked = _settings.HideFreeGift;
        ShowSuperChatCheck.IsChecked = _settings.ShowSuperChat;
        ShowGuardCheck.IsChecked = _settings.ShowGuard;
        ShowInteractCheck.IsChecked = _settings.ShowInteract;

        LifetimeSlider.Value = Math.Clamp(_settings.MessageLifetimeSeconds, 0, 60);
        BgOpacitySlider.Value = Math.Clamp(_settings.BackgroundOpacity, 0, 0.85);
        WinOpacitySlider.Value = _settings.WindowOpacity;
        FontSizeSlider.Value = _settings.FontSize;
        MaxMessagesSlider.Value = _settings.MaxMessages;
        UpdateSliderLabels();

        string[] commonFonts = ["Microsoft YaHei UI", "HarmonyOS Sans SC", "PingFang SC", "Segoe UI", "SimHei", "Noto Sans SC"];
        FontFamilyCombo.ItemsSource = commonFonts;
        FontFamilyCombo.Text = string.IsNullOrWhiteSpace(_settings.FontFamily) ? "Microsoft YaHei UI" : _settings.FontFamily;

        RefreshMemoryDisplay();
    }

    private void RefreshMemoryDisplay()
    {
        var (privWs, totalWs) = NativeMethods.GetMemoryUsageMb();
        double managedMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
        MemoryText.Text = $"专用内存: {privWs:F1} MB";
        MemoryText.ToolTip = $"任务管理器专用工作集: {privWs:F1} MB\n总工作集 (含系统共享DLL): {totalWs:F1} MB\n托管堆 (GC): {managedMb:F1} MB";
    }

    private void TrimMemory_Click(object sender, RoutedEventArgs e)
    {
        NativeMethods.TrimWorkingSet(aggressive: true);
        RefreshMemoryDisplay();
    }

    private void UpdateAdjustButtonLabel()
    {
        AdjustPositionButton.Content = _settings.IsLocked
            ? "显示定位框（调整弹幕位置/大小）"
            : "完成位置调整并锁定穿透";
    }

    private void RenderRecentRooms()
    {
        RecentRoomsWrap.Children.Clear();
        if (_settings.RecentRooms.Count == 0)
        {
            RecentRoomsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        RecentRoomsPanel.Visibility = Visibility.Visible;
        foreach (long roomId in _settings.RecentRooms.Take(6))
        {
            var btn = new Button
            {
                Content = roomId.ToString(),
                Style = (Style)FindResource("SecondaryButtonStyle"),
                Padding = new Thickness(7, 2, 7, 2),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 5, 4)
            };
            btn.Click += (_, _) =>
            {
                RoomIdBox.Text = roomId.ToString();
                _onConnectRoom(roomId);
                SaveNoticeText.Text = $"正在切换至房间 {roomId}...";
            };
            RecentRoomsWrap.Children.Add(btn);
        }
    }

    private void UpdateAccountStatusUi()
    {
        if (_settings.IsLoggedIn)
        {
            string name = string.IsNullOrWhiteSpace(_settings.SavedUserName) ? $"UID {_settings.SavedUid}" : _settings.SavedUserName;
            AccountStatusText.Text = $"已登录：{name}";
            AccountStatusText.Foreground = BrushCache.UserSelf;
            LogoutButton.Visibility = Visibility.Visible;
        }
        else
        {
            AccountStatusText.Text = "当前状态：未登录（游客模式）";
            AccountStatusText.Foreground = BrushCache.MutedText;
            LogoutButton.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateSliderLabels()
    {
        int sec = (int)Math.Round(LifetimeSlider.Value);
        LifetimeVal.Text = sec == 0 ? "不消失" : $"{sec} 秒";

        int bgPct = (int)Math.Round(BgOpacitySlider.Value * 100);
        BgOpacityVal.Text = bgPct == 0 ? "0% 全透" : $"{bgPct}%";

        WinOpacityVal.Text = $"{(int)Math.Round(WinOpacitySlider.Value * 100)}%";
        FontSizeVal.Text = $"{FontSizeSlider.Value:0.#}px";
        MaxMessagesVal.Text = $"{(int)MaxMessagesSlider.Value}条";
    }

    private void AppearanceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing) return;
        UpdateSliderLabels();
        ApplyDraftSettingsToModel();
        _onSettingsApplied();
    }

    private void ToggleAdjustMode_Click(object sender, RoutedEventArgs e)
    {
        _onToggleAdjustMode();
        UpdateAdjustButtonLabel();
    }

    private void TestDanmu_Click(object sender, RoutedEventArgs e)
    {
        ApplyDraftSettingsToModel();
        _onSettingsApplied();
        _onTestDanmu();
    }

    private void ConnectRoom_Click(object sender, RoutedEventArgs e)
    {
        if (!long.TryParse(RoomIdBox.Text.Trim(), out long roomId) || roomId <= 0)
        {
            MessageBox.Show(this, "请输入有效的数字直播间号（支持短号或长号）。", "房间号无效",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _settings.RoomId = roomId;
        _settings.RecentRooms.Remove(roomId);
        _settings.RecentRooms.Insert(0, roomId);
        if (_settings.RecentRooms.Count > 8)
            _settings.RecentRooms.RemoveRange(8, _settings.RecentRooms.Count - 8);

        SettingsManager.Save(_settings);
        RenderRecentRooms();
        _onConnectRoom(roomId);
        SaveNoticeText.Text = $"已开始连接房间 {roomId}";
    }

    private async void QrLogin_Click(object sender, RoutedEventArgs e)
    {
        var qrWin = new QrLoginWindow(_api) { Owner = this };
        if (qrWin.ShowDialog() == true)
        {
            _settings.SessData = qrWin.ResultSessData;
            _settings.BiliJct = qrWin.ResultBiliJct;
            if (qrWin.ResultUid > 0) _settings.SavedUid = qrWin.ResultUid;

            try
            {
                await _api.GetUserInfoAndRefreshWbiAsync();
            }
            catch { }

            SettingsManager.Save(_settings);
            UpdateAccountStatusUi();
            SaveNoticeText.Text = "扫码登录成功！";
            if (_settings.RoomId > 0)
                _onConnectRoom(_settings.RoomId);
        }
    }

    private async void ApplyCookie_Click(object sender, RoutedEventArgs e)
    {
        string raw = CookieInputBox.Text.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            CookieHintText.Text = "请先粘贴 Cookie 字符串";
            return;
        }

        var (sess, jct, buvid3, uid) = BiliApiClient.ParseCookieString(raw);
        if (string.IsNullOrEmpty(sess) || string.IsNullOrEmpty(jct))
        {
            CookieHintText.Text = "未找到 SESSDATA 或 bili_jct";
            CookieHintText.Foreground = BrushCache.ErrorText;
            return;
        }

        _settings.SessData = sess;
        _settings.BiliJct = jct;
        if (!string.IsNullOrEmpty(buvid3)) _settings.Buvid3 = buvid3;
        if (uid > 0) _settings.SavedUid = uid;

        CookieHintText.Text = "正在验证登录状态...";
        CookieHintText.Foreground = BrushCache.MutedText;

        try
        {
            var info = await _api.GetUserInfoAndRefreshWbiAsync();
            if (info.IsLoggedIn)
            {
                SettingsManager.Save(_settings);
                UpdateAccountStatusUi();
                CookieHintText.Text = $"验证成功：{info.UserName}";
                CookieHintText.Foreground = BrushCache.UserSelf;
                CookieInputBox.Clear();
                if (_settings.RoomId > 0)
                    _onConnectRoom(_settings.RoomId);
            }
            else
            {
                _settings.SessData = string.Empty;
                _settings.BiliJct = string.Empty;
                CookieHintText.Text = "Cookie 已过期或无效，请重新复制";
                CookieHintText.Foreground = BrushCache.ErrorText;
            }
        }
        catch (Exception ex)
        {
            CookieHintText.Text = $"验证失败: {ex.Message}";
            CookieHintText.Foreground = BrushCache.ErrorText;
        }
    }

    private void Logout_Click(object sender, RoutedEventArgs e)
    {
        _settings.SessData = string.Empty;
        _settings.BiliJct = string.Empty;
        _settings.SavedUid = 0;
        _settings.SavedUserName = string.Empty;
        SettingsManager.Save(_settings);
        UpdateAccountStatusUi();
        SaveNoticeText.Text = "已退出登录";
    }

    private void HotkeyBox_GotFocus(object sender, RoutedEventArgs e)
    {
        _setHotkeysPaused(true);
        if (sender is TextBox tb)
            tb.Text = "请按下想要的快捷键...";
    }

    private void HotkeyBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _setHotkeysPaused(false);
        SendHotkeyBox.Text = _draftSendHotkey.DisplayText;
        LockHotkeyBox.Text = _draftLockHotkey.DisplayText;
    }

    private void SendHotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (TryCaptureGesture(e, out var gesture))
        {
            _draftSendHotkey = gesture;
            SendHotkeyBox.Text = gesture.DisplayText;
            Keyboard.ClearFocus();
        }
    }

    private void LockHotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (TryCaptureGesture(e, out var gesture))
        {
            _draftLockHotkey = gesture;
            LockHotkeyBox.Text = gesture.DisplayText;
            Keyboard.ClearFocus();
        }
    }

    private static bool TryCaptureGesture(KeyEventArgs e, out HotkeyGesture gesture)
    {
        gesture = new HotkeyGesture();
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
            or Key.ImeProcessed or Key.DeadCharProcessed)
        {
            return false;
        }

        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            Keyboard.ClearFocus();
            return false;
        }

        gesture = HotkeyGesture.FromWpfKey(key, Keyboard.Modifiers);
        return !gesture.IsEmpty;
    }

    private void ClearSendHotkey_Click(object sender, RoutedEventArgs e)
    {
        _draftSendHotkey = new HotkeyGesture();
        SendHotkeyBox.Text = _draftSendHotkey.DisplayText;
    }

    private void ClearLockHotkey_Click(object sender, RoutedEventArgs e)
    {
        _draftLockHotkey = new HotkeyGesture();
        LockHotkeyBox.Text = _draftLockHotkey.DisplayText;
    }

    private void PresetSendF8_Click(object sender, RoutedEventArgs e) => SetSendPreset(Key.F8, ModifierKeys.None);
    private void PresetSendAltEnter_Click(object sender, RoutedEventArgs e) => SetSendPreset(Key.Enter, ModifierKeys.Alt);
    private void PresetSendTilde_Click(object sender, RoutedEventArgs e) => SetSendPreset(Key.Oem3, ModifierKeys.None);
    private void PresetSendCtrlT_Click(object sender, RoutedEventArgs e) => SetSendPreset(Key.T, ModifierKeys.Control);

    private void SetSendPreset(Key key, ModifierKeys mods)
    {
        _draftSendHotkey = HotkeyGesture.FromWpfKey(key, mods);
        SendHotkeyBox.Text = _draftSendHotkey.DisplayText;
    }

    private void ApplyDraftSettingsToModel()
    {
        _settings.SendHotkey = _draftSendHotkey.Clone();
        _settings.LockHotkey = _draftLockHotkey.Clone();
        _settings.ShowRoomCount = ShowRoomCountCheck.IsChecked == true;
        _settings.ShowMedal = ShowMedalCheck.IsChecked == true;
        _settings.ShowTimestamp = ShowTimestampCheck.IsChecked == true;
        _settings.ShowGift = ShowGiftCheck.IsChecked == true;
        _settings.HideFreeGift = HideFreeGiftCheck.IsChecked == true;
        _settings.ShowSuperChat = ShowSuperChatCheck.IsChecked == true;
        _settings.ShowGuard = ShowGuardCheck.IsChecked == true;
        _settings.ShowInteract = ShowInteractCheck.IsChecked == true;

        _settings.MessageLifetimeSeconds = LifetimeSlider.Value;
        _settings.BackgroundOpacity = BgOpacitySlider.Value;
        _settings.WindowOpacity = WinOpacitySlider.Value;
        _settings.FontSize = FontSizeSlider.Value;
        _settings.MaxMessages = (int)MaxMessagesSlider.Value;
        _settings.FontFamily = string.IsNullOrWhiteSpace(FontFamilyCombo.Text)
            ? "Microsoft YaHei UI"
            : FontFamilyCombo.Text.Trim();
    }

    private void SaveAndClose_Click(object sender, RoutedEventArgs e)
    {
        if (!_draftSendHotkey.IsEmpty && _draftSendHotkey.EqualsGesture(_draftLockHotkey))
        {
            MessageBox.Show(this, "发送弹幕快捷键与调整/锁定快捷键不能相同。", "快捷键冲突",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ApplyDraftSettingsToModel();
        SettingsManager.Save(_settings);
        _onSettingsApplied();
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
