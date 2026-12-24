using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using BiliDanmuOverlay.Services;
using QRCoder;

namespace BiliDanmuOverlay.Views;

public partial class QrLoginWindow : Window
{
    private readonly BiliApiClient _api;
    private CancellationTokenSource? _cts;

    public string ResultSessData { get; private set; } = string.Empty;
    public string ResultBiliJct { get; private set; } = string.Empty;
    public long ResultUid { get; private set; }

    public QrLoginWindow(BiliApiClient api)
    {
        InitializeComponent();
        _api = api;
        Loaded += (_, _) => _ = StartQrFlowAsync();
        Closed += (_, _) => CancelFlow();
    }

    private void CancelFlow()
    {
        var cts = Interlocked.Exchange(ref _cts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }

    private async Task StartQrFlowAsync()
    {
        CancelFlow();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        try
        {
            RefreshButton.IsEnabled = false;
            StatusText.Text = "正在获取登录二维码...";
            StatusText.Foreground = BrushCache.MutedText;

            var qr = await _api.GenerateQrCodeAsync(ct);
            QrImage.Source = RenderQrBitmap(qr.Url);
            StatusText.Text = "请打开手机哔哩哔哩 App 扫描二维码";
            RefreshButton.IsEnabled = true;

            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(2000, ct);
                var poll = await _api.PollQrCodeAsync(qr.QrCodeKey, ct);

                if (poll.Code == 0)
                {
                    if (string.IsNullOrEmpty(poll.SessData) || string.IsNullOrEmpty(poll.BiliJct))
                    {
                        StatusText.Text = "登录返回缺少凭证，请重试或改用 Cookie 登录";
                        StatusText.Foreground = BrushCache.ErrorText;
                        return;
                    }

                    ResultSessData = poll.SessData;
                    ResultBiliJct = poll.BiliJct;
                    ResultUid = poll.Uid;
                    StatusText.Text = "登录成功！";
                    StatusText.Foreground = BrushCache.UserSelf;
                    DialogResult = true;
                    Close();
                    return;
                }
                else if (poll.Code == 86101)
                {
                    StatusText.Text = "等待扫描二维码...";
                }
                else if (poll.Code == 86090)
                {
                    StatusText.Text = "已扫码，请在手机上点击确认登录";
                    StatusText.Foreground = BrushCache.UserDefault;
                }
                else if (poll.Code == 86038)
                {
                    StatusText.Text = "二维码已过期，请点击下方刷新";
                    StatusText.Foreground = BrushCache.GiftText;
                    return;
                }
                else
                {
                    StatusText.Text = $"状态 ({poll.Code}): {poll.Message}";
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Window closed or refreshed
        }
        catch (Exception ex)
        {
            StatusText.Text = $"获取二维码失败: {ex.Message}";
            StatusText.Foreground = BrushCache.ErrorText;
            RefreshButton.IsEnabled = true;
        }
    }

    private static BitmapImage RenderQrBitmap(string url)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        using var pngQr = new PngByteQRCode(data);
        byte[] bytes = pngQr.GetGraphic(8);

        var bmp = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) =>
        _ = StartQrFlowAsync();

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
