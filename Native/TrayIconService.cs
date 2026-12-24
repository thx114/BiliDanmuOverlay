using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace BiliDanmuOverlay.Native;

/// <summary>
/// Pure Win32 Shell_NotifyIcon tray icon with zero WinForms dependency, saving ~8-12MB RAM.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly IntPtr _hwnd;
    private readonly IntPtr _hIcon;
    private readonly ContextMenu _contextMenu;
    private bool _added;
    private bool _disposed;

    public event Action? LeftDoubleClick;

    public TrayIconService(Window owner, ContextMenu contextMenu, string tooltip)
    {
        _hwnd = new WindowInteropHelper(owner).Handle;
        _contextMenu = contextMenu;
        _hIcon = CreateOverlayIcon();

        var data = new NativeMethods.NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP,
            uCallbackMessage = NativeMethods.WM_TRAYICON,
            hIcon = _hIcon,
            szTip = tooltip.Length > 120 ? tooltip[..120] : tooltip
        };

        _added = NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_ADD, ref data);
    }

    public void UpdateTooltip(string tooltip)
    {
        if (!_added || _disposed) return;

        var data = new NativeMethods.NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NativeMethods.NIF_TIP,
            szTip = tooltip.Length > 120 ? tooltip[..120] : tooltip
        };
        NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_MODIFY, ref data);
    }

    public void HandleWindowMessage(int msg, IntPtr lParam)
    {
        if (msg != NativeMethods.WM_TRAYICON) return;

        int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
        if (mouseMsg == NativeMethods.WM_RBUTTONUP)
        {
            NativeMethods.ForceForegroundWindow(_hwnd);
            _contextMenu.IsOpen = true;
        }
        else if (mouseMsg == NativeMethods.WM_LBUTTONDBLCLK)
        {
            LeftDoubleClick?.Invoke();
        }
    }

    /// <summary>
    /// Generates a crisp 16x16 Bilibili-pink rounded badge icon directly in memory (zero external icon asset needed).
    /// </summary>
    private static IntPtr CreateOverlayIcon()
    {
        const int w = 16, h = 16;
        byte[] bgra = new byte[w * h * 4];
        byte[] mask = new byte[(w * h) / 8]; // all 0 -> alpha controlled by 32-bit BGRA

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = (y * w + x) * 4;
                bool isCorner = (x == 0 || x == w - 1) && (y == 0 || y == h - 1);
                if (isCorner)
                {
                    bgra[idx + 3] = 0;
                    continue;
                }

                // Cute Bili-style TV screen motif: pink outer frame (#FB7299), dark inner screen, two white "danmaku" bars
                bool border = x <= 1 || x >= w - 2 || y <= 1 || y >= h - 2;
                bool bar1 = y is 5 or 6 && x >= 4 && x <= 11;
                bool bar2 = y is 9 or 10 && x >= 5 && x <= 9;

                if (border)
                {
                    // #FB7299 (B=153, G=114, R=251)
                    bgra[idx + 0] = 153;
                    bgra[idx + 1] = 114;
                    bgra[idx + 2] = 251;
                    bgra[idx + 3] = 255;
                }
                else if (bar1 || bar2)
                {
                    // Crisp white/cyan danmaku strokes
                    bgra[idx + 0] = 255;
                    bgra[idx + 1] = (byte)(bar1 ? 255 : 230);
                    bgra[idx + 2] = (byte)(bar1 ? 255 : 130);
                    bgra[idx + 3] = 255;
                }
                else
                {
                    // Dark slate background #161B26
                    bgra[idx + 0] = 38;
                    bgra[idx + 1] = 27;
                    bgra[idx + 2] = 22;
                    bgra[idx + 3] = 255;
                }
            }
        }

        IntPtr hColor = NativeMethods.CreateBitmap(w, h, 1, 32, bgra);
        IntPtr hMask = NativeMethods.CreateBitmap(w, h, 1, 1, mask);
        try
        {
            var info = new NativeMethods.ICONINFO
            {
                fIcon = true,
                hbmColor = hColor,
                hbmMask = hMask
            };
            return NativeMethods.CreateIconIndirect(ref info);
        }
        finally
        {
            if (hColor != IntPtr.Zero) NativeMethods.DeleteObject(hColor);
            if (hMask != IntPtr.Zero) NativeMethods.DeleteObject(hMask);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_added)
        {
            var data = new NativeMethods.NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = 1
            };
            NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_DELETE, ref data);
            _added = false;
        }

        if (_hIcon != IntPtr.Zero)
            NativeMethods.DestroyIcon(_hIcon);
    }
}
