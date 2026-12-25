using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using BiliDanmuOverlay.Models;
using BiliDanmuOverlay.Native;
using BiliDanmuOverlay.Services;

namespace BiliDanmuOverlay.Views;

public partial class MainWindow : Window
{
    private const int HotkeyIdSend = 0x5001;
    private const int HotkeyIdLock = 0x5002;

    private static readonly TimeSpan IdleCheckInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan FadeAnimInterval = TimeSpan.FromMilliseconds(40);

    private readonly AppSettings _settings;
    private readonly BiliApiClient _api;
    private readonly BiliDanmuClient _danmuClient;
    private readonly DispatcherTimer _expireTimer;
    private readonly DispatcherTimer _memoryTrimTimer;

    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private TrayIconService? _trayIcon;
    private SettingsWindow? _settingsWindow;

    private bool _isInputMode;
    private bool _hotkeysPaused;
    private IntPtr _previousForegroundHwnd = IntPtr.Zero;

    public MainWindow()
    {
        InitializeComponent();

        _settings = SettingsManager.Load();
        _api = new BiliApiClient(_settings);
        _danmuClient = new BiliDanmuClient(_api, _settings);

        // Adaptive expiration timer: 250ms while waiting, 40ms only during 0.45s fade-out, STOPPED when empty (0% CPU!)
        _expireTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = IdleCheckInterval
        };
        _expireTimer.Tick += ExpireTimer_Tick;

        // Gentle periodic working-set hygiene every 90s to keep RAM flat over 10+ hour streams
        _memoryTrimTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(90)
        };
        _memoryTrimTimer.Tick += (_, _) => NativeMethods.TrimWorkingSet(aggressive: false);
        _memoryTrimTimer.Start();

        RestoreWindowBounds();
        ApplyAppearance();

        _danmuClient.MessageReceived += OnDanmuMessageReceived;
        _danmuClient.ConnectionStateChanged += OnConnectionStateChanged;
        _danmuClient.RoomCountUpdated += OnRoomCountUpdated;

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        Deactivated += MainWindow_Deactivated;
        Closing += MainWindow_Closing;
    }

    private void RestoreWindowBounds()
    {
        Width = _settings.WindowWidth;
        Height = _settings.WindowHeight;

        double vLeft = SystemParameters.VirtualScreenLeft;
        double vTop = SystemParameters.VirtualScreenTop;
        double vRight = vLeft + SystemParameters.VirtualScreenWidth;
        double vBottom = vTop + SystemParameters.VirtualScreenHeight;

        double left = _settings.WindowLeft;
        double top = _settings.WindowTop;
        if (left < vLeft - 100 || left > vRight - 80) left = 60;
        if (top < vTop - 50 || top > vBottom - 80) top = 160;

        Left = left;
        Top = top;
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        RegisterHotkeys();
        SetupTrayIcon();
        ApplyLockState(_settings.IsLocked);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_settings.IsLoggedIn)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var info = await _api.GetUserInfoAndRefreshWbiAsync();
                    if (!info.IsLoggedIn)
                    {
                        _ = Dispatcher.BeginInvoke(() =>
                            AppendMessage(DanmuMessage.CreateError("登录凭证已失效，请右键托盘打开设置重新扫码登录"), lifetimeOverrideSec: 6));
                    }
                }
                catch { }
            });
        }

        if (_settings.RoomId > 0)
        {
            await _danmuClient.ConnectAsync(_settings.RoomId);
        }
        else
        {
            OpenSettingsWindow();
        }

        // Release one-time WPF/JIT startup pages back to OS after UI settles
        _ = Task.Run(async () =>
        {
            await Task.Delay(3500);
            NativeMethods.TrimWorkingSet(aggressive: true);
        });
    }

    private void SetupTrayIcon()
    {
        var menu = new ContextMenu();

        var settingsItem = new MenuItem { Header = "打开设置..." };
        settingsItem.Click += (_, _) => OpenSettingsWindow();

        var toggleAdjustItem = new MenuItem { Header = "调整位置与大小 / 锁定穿透" };
        toggleAdjustItem.Click += (_, _) => ToggleLockState();

        var focusInputItem = new MenuItem { Header = "聚焦输入弹幕" };
        focusInputItem.Click += (_, _) => EnterInputMode(capturePreviousWindow: false);

        var clearItem = new MenuItem { Header = "清空当前弹幕" };
        clearItem.Click += (_, _) => ClearMessages();

        var resetPosItem = new MenuItem { Header = "重置窗口位置并进入调整模式" };
        resetPosItem.Click += (_, _) =>
        {
            Left = 60;
            Top = 160;
            Width = 380;
            Height = 460;
            ApplyLockState(locked: false);
        };

        var exitItem = new MenuItem { Header = "退出轻语弹幕姬" };
        exitItem.Click += (_, _) => Close();

        menu.Items.Add(settingsItem);
        menu.Items.Add(toggleAdjustItem);
        menu.Items.Add(focusInputItem);
        menu.Items.Add(clearItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(resetPosItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);

        _trayIcon = new TrayIconService(this, menu, "轻语弹幕姬（双击打开设置 / 右键菜单）");
        _trayIcon.LeftDoubleClick += () => Dispatcher.BeginInvoke(OpenSettingsWindow);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_NCHITTEST && !_settings.IsLocked)
        {
            IntPtr hit = HitTestResizeBorder(lParam);
            if (hit != IntPtr.Zero)
            {
                handled = true;
                return hit;
            }
        }

        if (msg == NativeMethods.WM_TRAYICON)
        {
            _trayIcon?.HandleWindowMessage(msg, lParam);
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == NativeMethods.WM_HOTKEY && !_hotkeysPaused)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyIdSend)
            {
                OnSendHotkeyPressed();
                handled = true;
            }
            else if (id == HotkeyIdLock)
            {
                ToggleLockState();
                handled = true;
            }
        }

        return IntPtr.Zero;
    }

    private IntPtr HitTestResizeBorder(IntPtr lParam)
    {
        int screenX = (short)(lParam.ToInt64() & 0xFFFF);
        int screenY = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
        Point pt = PointFromScreen(new Point(screenX, screenY));

        const double grip = 7.0;
        bool left = pt.X <= grip;
        bool right = pt.X >= ActualWidth - grip;
        bool top = pt.Y <= grip;
        bool bottom = pt.Y >= ActualHeight - grip;

        if (top && left) return new IntPtr(NativeMethods.HTTOPLEFT);
        if (top && right) return new IntPtr(NativeMethods.HTTOPRIGHT);
        if (bottom && left) return new IntPtr(NativeMethods.HTBOTTOMLEFT);
        if (bottom && right) return new IntPtr(NativeMethods.HTBOTTOMRIGHT);
        if (left) return new IntPtr(NativeMethods.HTLEFT);
        if (right) return new IntPtr(NativeMethods.HTRIGHT);
        if (top) return new IntPtr(NativeMethods.HTTOP);
        if (bottom) return new IntPtr(NativeMethods.HTBOTTOM);

        return IntPtr.Zero;
    }

    private void RegisterHotkeys()
    {
        if (_hwnd == IntPtr.Zero) return;

        UnregisterHotkeys();
        if (_hotkeysPaused) return;

        if (!_settings.SendHotkey.IsEmpty)
        {
            bool ok = NativeMethods.RegisterHotKey(
                _hwnd,
                HotkeyIdSend,
                _settings.SendHotkey.Modifiers | NativeMethods.MOD_NOREPEAT,
                _settings.SendHotkey.VirtualKey);

            if (!ok)
            {
                AppendMessage(DanmuMessage.CreateError(
                    $"发送快捷键 [{_settings.SendHotkey.DisplayText}] 已被其他程序占用，请在设置中更换"), lifetimeOverrideSec: 6);
            }
        }

        if (!_settings.LockHotkey.IsEmpty)
        {
            bool ok = NativeMethods.RegisterHotKey(
                _hwnd,
                HotkeyIdLock,
                _settings.LockHotkey.Modifiers | NativeMethods.MOD_NOREPEAT,
                _settings.LockHotkey.VirtualKey);

            if (!ok)
            {
                AppendMessage(DanmuMessage.CreateError(
                    $"调整/锁定快捷键 [{_settings.LockHotkey.DisplayText}] 已被占用，请在设置中更换"), lifetimeOverrideSec: 6);
            }
        }

        UpdateInputHints();
    }

    private void UnregisterHotkeys()
    {
        if (_hwnd == IntPtr.Zero) return;
        NativeMethods.UnregisterHotKey(_hwnd, HotkeyIdSend);
        NativeMethods.UnregisterHotKey(_hwnd, HotkeyIdLock);
    }

    private void OnSendHotkeyPressed()
    {
        if (_isInputMode)
            ExitInputMode(restorePreviousWindow: true);
        else
            EnterInputMode(capturePreviousWindow: true);
    }

    private void EnterInputMode(bool capturePreviousWindow)
    {
        if (capturePreviousWindow)
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            IntPtr settingsHwnd = _settingsWindow is not null
                ? new WindowInteropHelper(_settingsWindow).Handle
                : IntPtr.Zero;

            if (fg != IntPtr.Zero && fg != _hwnd && fg != settingsHwnd)
                _previousForegroundHwnd = fg;
        }

        _isInputMode = true;

        NativeMethods.SetOverlayClickThrough(_hwnd, clickThrough: false, hideFromAltTab: true);
        InputBarBorder.Visibility = Visibility.Visible;

        NativeMethods.ForceForegroundWindow(_hwnd);
        Activate();

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!_isInputMode) return;
            InputTextBox.Focus();
            Keyboard.Focus(InputTextBox);
            InputTextBox.CaretIndex = InputTextBox.Text.Length;
        });
    }

    private void ExitInputMode(bool restorePreviousWindow)
    {
        if (!_isInputMode) return;
        _isInputMode = false;

        Keyboard.ClearFocus();
        InputBarBorder.Visibility = Visibility.Collapsed;

        if (_settings.IsLocked)
            NativeMethods.SetOverlayClickThrough(_hwnd, clickThrough: true, hideFromAltTab: true);

        if (restorePreviousWindow && _previousForegroundHwnd != IntPtr.Zero &&
            NativeMethods.IsWindow(_previousForegroundHwnd) &&
            NativeMethods.IsWindowVisible(_previousForegroundHwnd))
        {
            NativeMethods.ForceForegroundWindow(_previousForegroundHwnd);
        }
    }

    private void UpdateInputHints()
    {
        InputPlaceholder.Text = _settings.SendHotkey.IsEmpty
            ? "输入弹幕 · Enter 发送 · Esc 保留文字返回"
            : $"输入弹幕 · Enter 发送 · 再按 {_settings.SendHotkey.DisplayText} 保留文字返回";
    }

    private void ToggleLockState() => ApplyLockState(!_settings.IsLocked);

    private void ApplyLockState(bool locked)
    {
        _settings.IsLocked = locked;
        SettingsManager.Save(_settings);

        if (locked && _isInputMode)
            ExitInputMode(restorePreviousWindow: false);

        NativeMethods.SetOverlayClickThrough(_hwnd, clickThrough: locked, hideFromAltTab: true);

        AdjustBar.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
        AdjustOutline.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
        ApplyRootBackground();
    }

    private void ApplyRootBackground()
    {
        if (!_settings.IsLocked)
        {
            RootBorder.Background = BrushCache.Get(52, 15, 22, 34);
            return;
        }

        if (_settings.BackgroundOpacity <= 0.001)
        {
            RootBorder.Background = BrushCache.Transparent;
        }
        else
        {
            byte bgAlpha = (byte)Math.Round(_settings.BackgroundOpacity * 255);
            var baseBg = BrushCache.FromHex(_settings.BackgroundColorHex, BrushCache.Get(255, 15, 20, 30));
            RootBorder.Background = BrushCache.Get(bgAlpha, baseBg.Color.R, baseBg.Color.G, baseBg.Color.B);
        }
    }

    private void ApplyAppearance()
    {
        Opacity = _settings.WindowOpacity;
        ApplyRootBackground();

        DanmuSurface.ApplyStyle(
            _settings.FontFamily,
            _settings.FontSize,
            _settings.ShowMedal,
            _settings.ShowTimestamp,
            _settings.ShowRoomCount,
            _settings.MaxMessages);

        UpdateInputHints();
    }

    private void OnDanmuMessageReceived(DanmuMessage msg)
    {
        double? overrideSec = msg.Kind is DanmuMessageKind.System or DanmuMessageKind.Error ? 4.5 : null;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => AppendMessage(msg, overrideSec));
    }

    public void AppendTestDanmu()
    {
        Dispatcher.BeginInvoke(() =>
        {
            string lifeHint = _settings.MessageLifetimeSeconds > 0
                ? $"（{_settings.MessageLifetimeSeconds:0.#} 秒后自动淡出消失）"
                : "（已设为常驻不消失）";

            AppendMessage(new DanmuMessage
            {
                Kind = DanmuMessageKind.Danmu,
                UserName = "测试观众",
                MedalName = "轻语",
                MedalLevel = 12,
                Content = $"这是一条预览弹幕 {lifeHint}",
                UserBrush = BrushCache.UserDefault,
                ContentBrush = BrushCache.White,
                MedalBrush = BrushCache.MedalDefaultBg
            });
        });
    }

    private void AppendMessage(DanmuMessage msg, double? lifetimeOverrideSec = null)
    {
        double lifetimeSec = lifetimeOverrideSec ?? _settings.MessageLifetimeSeconds;
        if (lifetimeSec > 0)
        {
            msg.ExpireAtTickMs = Environment.TickCount64 + (long)(lifetimeSec * 1000);
            if (!_expireTimer.IsEnabled)
            {
                _expireTimer.Interval = IdleCheckInterval;
                _expireTimer.Start();
            }
        }
        else
        {
            msg.ExpireAtTickMs = 0;
        }

        DanmuSurface.AddMessage(msg);
    }

    private void ExpireTimer_Tick(object? sender, EventArgs e)
    {
        var (needsMoreTicks, hasFadingNow) = DanmuSurface.TickExpiration(Environment.TickCount64);
        if (!needsMoreTicks)
        {
            _expireTimer.Stop();
            return;
        }

        var targetInterval = hasFadingNow ? FadeAnimInterval : IdleCheckInterval;
        if (_expireTimer.Interval != targetInterval)
            _expireTimer.Interval = targetInterval;
    }

    private void ClearMessages()
    {
        DanmuSurface.Clear();
        _expireTimer.Stop();
    }

    private void OnRoomCountUpdated(int count)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => DanmuSurface.SetRoomCount(count));
    }

    private void OnConnectionStateChanged(string status, bool connected)
    {
        Dispatcher.BeginInvoke(() =>
        {
            RoomStatusText.Text = status;
            StatusDot.Fill = connected
                ? BrushCache.Get(255, 52, 211, 153)
                : BrushCache.Get(255, 251, 191, 36);
            _trayIcon?.UpdateTooltip($"轻语弹幕姬 - {status}");
        });
    }

    private void InputTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        int len = InputTextBox.Text.Length;
        InputPlaceholder.Visibility = len == 0 ? Visibility.Visible : Visibility.Collapsed;
        CharCountText.Text = len > 0 ? $"{len}/40" : string.Empty;
        CharCountText.Foreground = len > 20 ? BrushCache.GiftText : BrushCache.TimestampText;
    }

    private void InputTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            string text = InputTextBox.Text.Trim();
            if (!string.IsNullOrEmpty(text))
            {
                InputTextBox.Text = string.Empty;
                _ = SendDanmuAndReportAsync(text);
            }

            ExitInputMode(restorePreviousWindow: true);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            ExitInputMode(restorePreviousWindow: true);
        }
    }

    private async Task SendDanmuAndReportAsync(string text)
    {
        long targetRoom = _danmuClient.CurrentRealRoomId > 0
            ? _danmuClient.CurrentRealRoomId
            : _settings.RoomId;

        var result = await _api.SendDanmuAsync(targetRoom, text);
        if (!result.Success)
        {
            await Dispatcher.BeginInvoke(() =>
                AppendMessage(DanmuMessage.CreateError($"发送失败「{text}」: {result.Message}"), lifetimeOverrideSec: 5));
        }
    }

    private void MainWindow_Deactivated(object? sender, EventArgs e)
    {
        if (_isInputMode)
            ExitInputMode(restorePreviousWindow: false);
    }

    private void AdjustBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_settings.IsLocked) return;
        DragMove();
    }

    private void FinishAdjustButton_Click(object sender, RoutedEventArgs e) => ApplyLockState(locked: true);

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => OpenSettingsWindow();

    private void OpenSettingsWindow()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(
            _settings,
            _api,
            onSettingsApplied: () =>
            {
                ApplyAppearance();
                RegisterHotkeys();
            },
            onConnectRoom: roomId => _ = _danmuClient.ConnectAsync(roomId),
            onToggleAdjustMode: () => ToggleLockState(),
            onTestDanmu: AppendTestDanmu,
            setHotkeysPaused: paused =>
            {
                _hotkeysPaused = paused;
                if (paused) UnregisterHotkeys();
                else RegisterHotkeys();
            });

        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            // Reclaim Settings window WPF visual memory immediately after closing
            _ = Task.Run(async () =>
            {
                await Task.Delay(500);
                NativeMethods.TrimWorkingSet(aggressive: true);
            });
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        _expireTimer.Stop();
        _memoryTrimTimer.Stop();

        if (WindowState == WindowState.Normal)
        {
            _settings.WindowLeft = Left;
            _settings.WindowTop = Top;
            _settings.WindowWidth = Width;
            _settings.WindowHeight = Height;
        }
        SettingsManager.Save(_settings);

        UnregisterHotkeys();
        _hwndSource?.RemoveHook(WndProc);
        _trayIcon?.Dispose();
        _danmuClient.Dispose();
        _api.Dispose();
    }
}
