using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using BiliDanmuOverlay.Views;

namespace BiliDanmuOverlay;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Crucial for memory & gaming: avoid loading Direct3D9 + NVIDIA/AMD GPU drivers (~200-300 MB WorkingSet + ~50 MB Private + GPU context switches).
        // Software rendering of a few text lines uses <0.2% CPU while active and 0% when idle.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "BiliDanmuOverlay_SingleInstance_Mutex_v1", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("轻语弹幕姬已经在运行中（请查看右下角系统托盘图标）。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch
        {
            // ignore
        }
        base.OnExit(e);
    }
}
