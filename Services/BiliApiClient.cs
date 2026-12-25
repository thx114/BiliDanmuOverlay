using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BiliDanmuOverlay.Models;

namespace BiliDanmuOverlay.Services;

public sealed record RoomInfoResult(
    long RealRoomId,
    long AnchorUid,
    string Title,
    string AnchorName,
    int LiveStatus,
    int OnlineCount);

public sealed record DanmuHostInfo(string Host, int WssPort);

public sealed record DanmuServerInfo(string Token, List<DanmuHostInfo> Hosts);

public sealed record UserInfoResult(bool IsLoggedIn, long Uid, string UserName);

public sealed record QrCodeGenerateResult(string Url, string QrCodeKey);

public sealed record QrCodePollResult(
    int Code,
    string Message,
    string SessData = "",
    string BiliJct = "",
    long Uid = 0);

public sealed record SendDanmuResult(bool Success, string Message);

public sealed class BiliApiClient : IDisposable
{
    private const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly int[] MixinKeyEncTab =
    [
        46, 47, 18, 2, 53, 8, 23, 32, 15, 50, 10, 31, 58, 3, 45, 35,
        27, 43, 5, 49, 33, 9, 42, 19, 29, 28, 14, 39, 12, 38, 41, 13,
        37, 48, 7, 16, 24, 55, 40, 61, 26, 17, 0, 1, 60, 51, 30, 4,
        22, 25, 54, 21, 56, 59, 6, 63, 57, 62, 11, 36, 20, 34, 44, 52
    ];

    private readonly HttpClient _http;
    private readonly AppSettings _settings;

    private string _wbiMixinKey = string.Empty;
    private DateTime _wbiFetchedAt = DateTime.MinValue;

    public BiliApiClient(AppSettings settings)
    {
        _settings = settings;
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(DefaultUserAgent);
    }

    private string BuildCookieHeader()
    {
        var parts = new List<string>(5);
        if (!string.IsNullOrWhiteSpace(_settings.Buvid3))
            parts.Add($"buvid3={_settings.Buvid3}");
        if (!string.IsNullOrWhiteSpace(_settings.Buvid4))
            parts.Add($"buvid4={_settings.Buvid4}");
        if (!string.IsNullOrWhiteSpace(_settings.SessData))
            parts.Add($"SESSDATA={_settings.SessData}");
        if (!string.IsNullOrWhiteSpace(_settings.BiliJct))
            parts.Add($"bili_jct={_settings.BiliJct}");
        if (_settings.SavedUid > 0)
            parts.Add($"DedeUserID={_settings.SavedUid}");
        return string.Join("; ", parts);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string url, string referer = "https://live.bilibili.com/")
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("Referer", referer);
        req.Headers.TryAddWithoutValidation("Origin", "https://live.bilibili.com");
        string cookie = BuildCookieHeader();
        if (!string.IsNullOrEmpty(cookie))
            req.Headers.TryAddWithoutValidation("Cookie", cookie);
        return req;
    }

    /// <summary>
    /// Ensures buvid3/buvid4 are populated (required to avoid -352 risk control on getDanmuInfo and masked names).
    /// </summary>
    public async Task EnsureBuvidAsync(CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(_settings.Buvid3))
            return;

        try
        {
            using var req = CreateRequest(HttpMethod.Get, "https://api.bilibili.com/x/frontend/finger/spi", "https://www.bilibili.com/");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (doc.RootElement.TryGetProperty("data", out var data))
            {
                if (data.TryGetProperty("b_3", out var b3) && b3.ValueKind == JsonValueKind.String)
                    _settings.Buvid3 = b3.GetString() ?? string.Empty;
                if (data.TryGetProperty("b_4", out var b4) && b4.ValueKind == JsonValueKind.String)
                    _settings.Buvid4 = b4.GetString() ?? string.Empty;
            }
        }
        catch
        {
            // Fallback random-looking buvid3 if spi temporarily fails
            if (string.IsNullOrWhiteSpace(_settings.Buvid3))
                _settings.Buvid3 = $"{Guid.NewGuid().ToString().ToUpperInvariant()}infoc";
        }
    }

    /// <summary>
    /// Fetches user login info and refreshes WBI keys in a single /x/web-interface/nav call.
    /// </summary>
    public async Task<UserInfoResult> GetUserInfoAndRefreshWbiAsync(CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, "https://api.bilibili.com/x/web-interface/nav", "https://www.bilibili.com/");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return new UserInfoResult(false, 0, string.Empty);

        // Extract WBI keys (present even when logged out!)
        if (data.TryGetProperty("wbi_img", out var wbiImg) && wbiImg.ValueKind == JsonValueKind.Object)
        {
            string imgUrl = wbiImg.TryGetProperty("img_url", out var iu) ? iu.GetString() ?? "" : "";
            string subUrl = wbiImg.TryGetProperty("sub_url", out var su) ? su.GetString() ?? "" : "";
            string mixin = ComputeMixinKey(ExtractKeyFromUrl(imgUrl), ExtractKeyFromUrl(subUrl));
            if (!string.IsNullOrEmpty(mixin))
            {
                _wbiMixinKey = mixin;
                _wbiFetchedAt = DateTime.UtcNow;
            }
        }

        bool isLogin = data.TryGetProperty("isLogin", out var il) && il.ValueKind == JsonValueKind.True;
        long uid = data.TryGetProperty("mid", out var mid) && mid.TryGetInt64(out long m) ? m : 0;
        string uname = data.TryGetProperty("uname", out var un) && un.ValueKind == JsonValueKind.String ? un.GetString() ?? "" : "";

        if (isLogin)
        {
            _settings.SavedUid = uid;
            _settings.SavedUserName = uname;
        }

        return new UserInfoResult(isLogin, uid, uname);
    }

    private async Task EnsureWbiKeyAsync(CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(_wbiMixinKey) && (DateTime.UtcNow - _wbiFetchedAt) < TimeSpan.FromHours(6))
            return;

        await GetUserInfoAndRefreshWbiAsync(ct).ConfigureAwait(false);
    }

    public async Task<RoomInfoResult> GetRoomInfoAsync(long roomId, CancellationToken ct = default)
    {
        await EnsureBuvidAsync(ct).ConfigureAwait(false);

        long realRoomId = roomId;
        long anchorUid = 0;
        int liveStatus = 0;

        // 1. Resolve short room ID to real room ID & anchor UID
        using (var initReq = CreateRequest(HttpMethod.Get, $"https://api.live.bilibili.com/room/v1/Room/room_init?id={roomId}"))
        using (var initResp = await _http.SendAsync(initReq, ct).ConfigureAwait(false))
        {
            initResp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await initResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            int code = doc.RootElement.TryGetProperty("code", out var c) ? c.GetInt32() : -1;
            if (code != 0)
            {
                string msg = doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() ?? "房间不存在" : "房间不存在";
                throw new InvalidOperationException($"获取房间失败 ({code}): {msg}");
            }

            if (doc.RootElement.TryGetProperty("data", out var data))
            {
                if (data.TryGetProperty("room_id", out var rid) && rid.TryGetInt64(out long r))
                    realRoomId = r;
                if (data.TryGetProperty("uid", out var uidProp) && uidProp.TryGetInt64(out long u))
                    anchorUid = u;
                if (data.TryGetProperty("live_status", out var ls) && ls.TryGetInt32(out int status))
                    liveStatus = status;
            }
        }

        // 2. Fetch room title and live status via public Room/get_info (not blocked by -352)
        string title = $"房间 {realRoomId}";
        string anchorName = string.Empty;
        int onlineCount = -1;

        try
        {
            using var infoReq = CreateRequest(
                HttpMethod.Get,
                $"https://api.live.bilibili.com/room/v1/Room/get_info?room_id={realRoomId}");
            using var infoResp = await _http.SendAsync(infoReq, ct).ConfigureAwait(false);
            if (infoResp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await infoResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                {
                    if (data.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String)
                        title = t.GetString() ?? title;
                    if (data.TryGetProperty("uid", out var uidProp) && uidProp.TryGetInt64(out long u) && u > 0)
                        anchorUid = u;
                    if (data.TryGetProperty("live_status", out var ls) && ls.TryGetInt32(out int s))
                        liveStatus = s;
                }
            }
        }
        catch
        {
            // Room metadata is best-effort
        }

        // 3. Fetch initial real-time room viewer count
        if (anchorUid > 0)
        {
            try
            {
                using var rankReq = CreateRequest(
                    HttpMethod.Get,
                    $"https://api.live.bilibili.com/xlive/general-interface/v1/rank/getOnlineGoldRank?ruid={anchorUid}&roomId={realRoomId}&page=1&pageSize=1",
                    $"https://live.bilibili.com/{realRoomId}");
                using var rankResp = await _http.SendAsync(rankReq, ct).ConfigureAwait(false);
                if (rankResp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await rankResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    if (doc.RootElement.TryGetProperty("data", out var data) &&
                        data.TryGetProperty("onlineNum", out var num) &&
                        num.TryGetInt32(out int cnt))
                    {
                        onlineCount = cnt;
                    }
                }
            }
            catch
            {
                // Will be updated live via WebSocket ONLINE_RANK_COUNT
            }
        }

        return new RoomInfoResult(realRoomId, anchorUid, title, anchorName, liveStatus, onlineCount);
    }

    public async Task<DanmuServerInfo> GetDanmuInfoAsync(long realRoomId, CancellationToken ct = default)
    {
        await EnsureBuvidAsync(ct).ConfigureAwait(false);
        await EnsureWbiKeyAsync(ct).ConfigureAwait(false);

        var queryParams = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["id"] = realRoomId.ToString(),
            ["type"] = "0"
        };

        string signedQuery = SignWbiQuery(queryParams);
        string url = $"https://api.live.bilibili.com/xlive/web-room/v1/index/getDanmuInfo?{signedQuery}";

        using var req = CreateRequest(HttpMethod.Get, url, $"https://live.bilibili.com/{realRoomId}");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        int code = doc.RootElement.TryGetProperty("code", out var c) ? c.GetInt32() : -1;

        var hosts = new List<DanmuHostInfo>();
        string token = string.Empty;

        if (code == 0 && doc.RootElement.TryGetProperty("data", out var data))
        {
            if (data.TryGetProperty("token", out var tok) && tok.ValueKind == JsonValueKind.String)
                token = tok.GetString() ?? string.Empty;

            if (data.TryGetProperty("host_list", out var hostList) && hostList.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in hostList.EnumerateArray())
                {
                    string host = item.TryGetProperty("host", out var h) ? h.GetString() ?? "" : "";
                    int wssPort = item.TryGetProperty("wss_port", out var p) && p.TryGetInt32(out int port) ? port : 443;
                    if (!string.IsNullOrEmpty(host))
                        hosts.Add(new DanmuHostInfo(host, wssPort));
                }
            }
        }

        if (hosts.Count == 0)
            hosts.Add(new DanmuHostInfo("broadcastlv.chat.bilibili.com", 443));

        return new DanmuServerInfo(token, hosts);
    }

    public async Task<SendDanmuResult> SendDanmuAsync(long realRoomId, string message, CancellationToken ct = default)
    {
        if (realRoomId <= 0)
            return new SendDanmuResult(false, "请先连接一个直播间");

        if (!_settings.IsLoggedIn)
            return new SendDanmuResult(false, "未登录：请先在设置中扫码或粘贴 Cookie 登录");

        string trimmed = message.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return new SendDanmuResult(false, "弹幕内容为空");

        var form = new Dictionary<string, string>
        {
            ["bubble"] = "0",
            ["msg"] = trimmed,
            ["color"] = "16777215",
            ["mode"] = "1",
            ["fontsize"] = "25",
            ["rnd"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
            ["roomid"] = realRoomId.ToString(),
            ["csrf"] = _settings.BiliJct,
            ["csrf_token"] = _settings.BiliJct
        };

        try
        {
            using var req = CreateRequest(
                HttpMethod.Post,
                "https://api.live.bilibili.com/msg/send",
                $"https://live.bilibili.com/{realRoomId}");
            req.Content = new FormUrlEncodedContent(form);

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            using var doc = JsonDocument.Parse(body);
            int code = doc.RootElement.TryGetProperty("code", out var c) ? c.GetInt32() : -1;
            string msg = doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            string extraMsg = doc.RootElement.TryGetProperty("msg", out var em) ? em.GetString() ?? "" : "";

            if (code == 0 && string.IsNullOrEmpty(extraMsg))
                return new SendDanmuResult(true, "已发送");

            if (code == 0 && !string.IsNullOrEmpty(extraMsg))
            {
                string friendly = extraMsg switch
                {
                    "f" => "弹幕包含敏感词或被房间屏蔽",
                    "k" => "弹幕包含房间屏蔽词",
                    "max limit exceeded" => "超出字数限制",
                    "fire" => "发言频率过快",
                    _ => $"弹幕未显示: {extraMsg}"
                };
                return new SendDanmuResult(false, friendly);
            }

            string err = !string.IsNullOrEmpty(msg) ? msg : $"发送失败 (code={code})";
            return new SendDanmuResult(false, err);
        }
        catch (Exception ex)
        {
            return new SendDanmuResult(false, $"网络错误: {ex.Message}");
        }
    }

    public async Task<QrCodeGenerateResult> GenerateQrCodeAsync(CancellationToken ct = default)
    {
        using var req = CreateRequest(
            HttpMethod.Get,
            "https://passport.bilibili.com/x/passport-login/web/qrcode/generate",
            "https://www.bilibili.com/");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var data = doc.RootElement.GetProperty("data");
        return new QrCodeGenerateResult(
            data.GetProperty("url").GetString() ?? string.Empty,
            data.GetProperty("qrcode_key").GetString() ?? string.Empty);
    }

    public async Task<QrCodePollResult> PollQrCodeAsync(string qrCodeKey, CancellationToken ct = default)
    {
        var cookieContainer = new CookieContainer();
        using var handler = new HttpClientHandler
        {
            CookieContainer = cookieContainer,
            UseCookies = true,
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(DefaultUserAgent);
        client.DefaultRequestHeaders.Referrer = new Uri("https://www.bilibili.com/");

        string pollUrl = $"https://passport.bilibili.com/x/passport-login/web/qrcode/poll?qrcode_key={Uri.EscapeDataString(qrCodeKey)}";
        using var resp = await client.GetAsync(pollUrl, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var data = doc.RootElement.GetProperty("data");

        int code = data.GetProperty("code").GetInt32();
        string message = data.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";

        if (code != 0)
            return new QrCodePollResult(code, message);

        // Harvest cookies from poll response and optional cross-domain URL
        string crossUrl = data.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";

        string sessData = ExtractCookieValue(cookieContainer, "SESSDATA");
        string biliJct = ExtractCookieValue(cookieContainer, "bili_jct");
        string dedeUid = ExtractCookieValue(cookieContainer, "DedeUserID");

        // Also parse from query params of crossDomain URL if present
        if (!string.IsNullOrEmpty(crossUrl))
        {
            ParseQueryIntoCookies(crossUrl, ref sessData, ref biliJct, ref dedeUid);
            try
            {
                using var crossResp = await client.GetAsync(crossUrl, ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(sessData)) sessData = ExtractCookieValue(cookieContainer, "SESSDATA");
                if (string.IsNullOrEmpty(biliJct)) biliJct = ExtractCookieValue(cookieContainer, "bili_jct");
                if (string.IsNullOrEmpty(dedeUid)) dedeUid = ExtractCookieValue(cookieContainer, "DedeUserID");
            }
            catch
            {
                // Non-fatal if we already extracted cookies from poll response / query params
            }
        }

        long.TryParse(dedeUid, out long uid);
        return new QrCodePollResult(0, "登录成功", sessData, biliJct, uid);
    }

    /// <summary>
    /// Parses a raw Cookie header string pasted from browser DevTools into SESSDATA, bili_jct, buvid3, DedeUserID.
    /// </summary>
    public static (string SessData, string BiliJct, string Buvid3, long Uid) ParseCookieString(string rawCookie)
    {
        string sess = string.Empty, jct = string.Empty, buvid3 = string.Empty;
        long uid = 0;

        foreach (var part in rawCookie.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string key = part[..eq].Trim();
            string val = part[(eq + 1)..].Trim();

            if (key.Equals("SESSDATA", StringComparison.OrdinalIgnoreCase))
                sess = val;
            else if (key.Equals("bili_jct", StringComparison.OrdinalIgnoreCase))
                jct = val;
            else if (key.Equals("buvid3", StringComparison.OrdinalIgnoreCase))
                buvid3 = val;
            else if (key.Equals("DedeUserID", StringComparison.OrdinalIgnoreCase))
                long.TryParse(val, out uid);
        }

        return (sess, jct, buvid3, uid);
    }

    private static string ExtractCookieValue(CookieContainer container, string name)
    {
        foreach (string domain in new[] { "https://bilibili.com", "https://www.bilibili.com", "https://passport.bilibili.com", "https://live.bilibili.com" })
        {
            var cookies = container.GetCookies(new Uri(domain));
            var c = cookies[name];
            if (c is not null && !string.IsNullOrEmpty(c.Value))
                return c.Value;
        }
        return string.Empty;
    }

    private static void ParseQueryIntoCookies(string url, ref string sessData, ref string biliJct, ref string dedeUid)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        string query = uri.Query.TrimStart('?');
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            string k = Uri.UnescapeDataString(pair[..eq]);
            string v = Uri.UnescapeDataString(pair[(eq + 1)..]);

            if (string.IsNullOrEmpty(sessData) && k == "SESSDATA") sessData = v;
            else if (string.IsNullOrEmpty(biliJct) && k == "bili_jct") biliJct = v;
            else if (string.IsNullOrEmpty(dedeUid) && k == "DedeUserID") dedeUid = v;
        }
    }

    private string SignWbiQuery(SortedDictionary<string, string> parameters)
    {
        parameters["wts"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();

        var sb = new StringBuilder();
        foreach (var kv in parameters)
        {
            if (sb.Length > 0) sb.Append('&');
            string cleaned = FilterWbiValue(kv.Value);
            sb.Append(Uri.EscapeDataString(kv.Key));
            sb.Append('=');
            sb.Append(Uri.EscapeDataString(cleaned));
        }

        string query = sb.ToString();
        if (string.IsNullOrEmpty(_wbiMixinKey))
            return query;

        byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes(query + _wbiMixinKey));
        string wRid = Convert.ToHexString(hash).ToLowerInvariant();
        return $"{query}&w_rid={wRid}";
    }

    private static string FilterWbiValue(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (c is not ('!' or '\'' or '(' or ')' or '*'))
                sb.Append(c);
        }
        return sb.ToString();
    }

    private static string ExtractKeyFromUrl(string url)
    {
        if (string.IsNullOrEmpty(url)) return string.Empty;
        int slash = url.LastIndexOf('/');
        int dot = url.LastIndexOf('.');
        if (slash >= 0 && dot > slash)
            return url[(slash + 1)..dot];
        return string.Empty;
    }

    private static string ComputeMixinKey(string imgKey, string subKey)
    {
        string raw = imgKey + subKey;
        if (raw.Length < 64) return string.Empty;

        char[] result = new char[32];
        for (int i = 0; i < 32; i++)
            result[i] = raw[MixinKeyEncTab[i]];
        return new string(result);
    }

    public void Dispose() => _http.Dispose();
}
