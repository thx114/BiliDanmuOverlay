using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using BiliDanmuOverlay.Models;

namespace BiliDanmuOverlay.Services;

public sealed class BiliDanmuClient : IDisposable
{
    private const int HeaderLength = 16;
    private const ushort ProtoPlain = 0;
    private const ushort ProtoHeartbeatOrAuth = 1;
    private const ushort ProtoZlib = 2;
    private const ushort ProtoBrotli = 3;

    private const uint OpHeartbeat = 2;
    private const uint OpHeartbeatReply = 3;
    private const uint OpMessage = 5;
    private const uint OpAuth = 7;
    private const uint OpAuthReply = 8;

    private readonly BiliApiClient _api;
    private readonly AppSettings _settings;

    private CancellationTokenSource? _sessionCts;
    private Task? _runTask;

    public long CurrentRealRoomId { get; private set; }
    public string CurrentRoomTitle { get; private set; } = string.Empty;
    public string CurrentAnchorName { get; private set; } = string.Empty;
    public bool IsConnected { get; private set; }

    public event Action<DanmuMessage>? MessageReceived;
    public event Action<string, bool>? ConnectionStateChanged;
    public event Action<RoomInfoResult>? RoomInfoUpdated;
    public event Action<int>? RoomCountUpdated;

    public BiliDanmuClient(BiliApiClient api, AppSettings settings)
    {
        _api = api;
        _settings = settings;
    }

    public async Task ConnectAsync(long roomId)
    {
        await DisconnectAsync().ConfigureAwait(false);

        if (roomId <= 0)
            return;

        _sessionCts = new CancellationTokenSource();
        var ct = _sessionCts.Token;
        _runTask = Task.Run(() => RunLoopAsync(roomId, ct), ct);
    }

    public async Task DisconnectAsync()
    {
        var cts = Interlocked.Exchange(ref _sessionCts, null);
        if (cts is not null)
        {
            try { await cts.CancelAsync().ConfigureAwait(false); } catch { }
            cts.Dispose();
        }

        var task = Interlocked.Exchange(ref _runTask, null);
        if (task is not null)
        {
            try { await task.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { }
        }

        IsConnected = false;
        CurrentRealRoomId = 0;
        RoomCountUpdated?.Invoke(-1);
        ConnectionStateChanged?.Invoke("未连接", false);
    }

    private async Task RunLoopAsync(long inputRoomId, CancellationToken ct)
    {
        int retryDelaySec = 2;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                ConnectionStateChanged?.Invoke($"正在获取房间 {inputRoomId} 信息...", false);
                var roomInfo = await _api.GetRoomInfoAsync(inputRoomId, ct).ConfigureAwait(false);
                CurrentRealRoomId = roomInfo.RealRoomId;
                CurrentRoomTitle = roomInfo.Title;
                CurrentAnchorName = roomInfo.AnchorName;
                RoomInfoUpdated?.Invoke(roomInfo);
                if (roomInfo.OnlineCount >= 0)
                    RoomCountUpdated?.Invoke(roomInfo.OnlineCount);

                ConnectionStateChanged?.Invoke("正在获取弹幕服务器...", false);
                var serverInfo = await _api.GetDanmuInfoAsync(roomInfo.RealRoomId, ct).ConfigureAwait(false);

                var host = serverInfo.Hosts[0];
                var uri = new Uri($"wss://{host.Host}:{host.WssPort}/sub");

                using var ws = new ClientWebSocket();
                ws.Options.SetRequestHeader("Origin", "https://live.bilibili.com");
                ws.Options.SetRequestHeader("User-Agent",
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(25);

                ConnectionStateChanged?.Invoke("正在连接弹幕服务器...", false);
                await ws.ConnectAsync(uri, ct).ConfigureAwait(false);

                // Send OP_AUTH immediately (must be within 5 seconds)
                await SendAuthPacketAsync(ws, roomInfo.RealRoomId, serverInfo.Token, ct).ConfigureAwait(false);

                IsConnected = true;
                retryDelaySec = 2;
                string liveTag = roomInfo.LiveStatus == 1 ? "直播中" : "未开播";
                string label = string.IsNullOrEmpty(roomInfo.AnchorName)
                    ? $"{roomInfo.Title} ({liveTag})"
                    : $"{roomInfo.AnchorName} · {liveTag}";
                ConnectionStateChanged?.Invoke(label, true);

                MessageReceived?.Invoke(DanmuMessage.CreateSystem(
                    string.IsNullOrEmpty(roomInfo.AnchorName)
                        ? $"已连接直播间：{roomInfo.Title}"
                        : $"已连接：{roomInfo.AnchorName} · {roomInfo.Title}"));

                using var linkCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var heartbeatTask = HeartbeatLoopAsync(ws, linkCts.Token);
                try
                {
                    await ReceiveLoopAsync(ws, linkCts.Token).ConfigureAwait(false);
                }
                finally
                {
                    await linkCts.CancelAsync().ConfigureAwait(false);
                    try { await heartbeatTask.ConfigureAwait(false); } catch { }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                IsConnected = false;
                ConnectionStateChanged?.Invoke($"连接断开，{retryDelaySec}s 后重连", false);
                MessageReceived?.Invoke(DanmuMessage.CreateError($"连接中断: {ex.Message}，{retryDelaySec}秒后自动重连..."));
            }

            IsConnected = false;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(retryDelaySec), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            retryDelaySec = Math.Min(retryDelaySec * 2, 30);
        }
    }

    private async Task SendAuthPacketAsync(ClientWebSocket ws, long realRoomId, string token, CancellationToken ct)
    {
        var payload = new
        {
            uid = _settings.IsLoggedIn ? _settings.SavedUid : 0,
            roomid = realRoomId,
            protover = 3,
            buvid = _settings.Buvid3 ?? string.Empty,
            platform = "web",
            type = 2,
            key = token ?? string.Empty
        };

        byte[] body = JsonSerializer.SerializeToUtf8Bytes(payload);
        byte[] packet = PackPacket(OpAuth, body);
        await ws.SendAsync(packet, WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
    }

    private static async Task HeartbeatLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        byte[] heartbeatPacket = PackPacket(OpHeartbeat, "[object Object]"u8);

        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                if (ws.State != WebSocketState.Open) break;
                await ws.SendAsync(heartbeatPacket, WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                break;
            }
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        byte[] rentBuf = ArrayPool<byte>.Shared.Rent(16 * 1024);
        using var messageStream = new MemoryStream(16 * 1024);
        using var decompressStream = new MemoryStream(32 * 1024);

        try
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                messageStream.SetLength(0);
                ValueWebSocketReceiveResult result;

                do
                {
                    result = await ws.ReceiveAsync(rentBuf.AsMemory(), ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                        return;

                    if (result.Count > 0)
                        messageStream.Write(rentBuf, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (messageStream.Length >= HeaderLength &&
                    messageStream.TryGetBuffer(out ArraySegment<byte> segment))
                {
                    ProcessBuffer(segment.AsSpan(), decompressStream);
                }

                // Prevent backing buffer from staying bloated after a rare giant packet
                if (messageStream.Capacity > 128 * 1024)
                {
                    messageStream.SetLength(0);
                    messageStream.Capacity = 16 * 1024;
                }
                if (decompressStream.Capacity > 256 * 1024)
                {
                    decompressStream.SetLength(0);
                    decompressStream.Capacity = 32 * 1024;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rentBuf);
        }
    }

    private void ProcessBuffer(ReadOnlySpan<byte> data, MemoryStream decompressBuffer, bool allowDecompress = true)
    {
        int offset = 0;
        while (offset + HeaderLength <= data.Length)
        {
            int packetLen = BinaryPrimitives.ReadInt32BigEndian(data.Slice(offset, 4));
            ushort headerLen = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 4, 2));
            ushort protoVer = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 6, 2));
            uint operation = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset + 8, 4));

            if (packetLen < headerLen || headerLen < HeaderLength || offset + packetLen > data.Length)
                break;

            ReadOnlySpan<byte> body = data.Slice(offset + headerLen, packetLen - headerLen);

            if (operation == OpMessage)
            {
                switch (protoVer)
                {
                    case ProtoPlain:
                        ParseCommandJson(body);
                        break;
                    case ProtoZlib when allowDecompress:
                        DecompressAndProcess(body, useBrotli: false, decompressBuffer);
                        break;
                    case ProtoBrotli when allowDecompress:
                        DecompressAndProcess(body, useBrotli: true, decompressBuffer);
                        break;
                }
            }

            offset += packetLen;
        }
    }

    private void DecompressAndProcess(ReadOnlySpan<byte> compressed, bool useBrotli, MemoryStream decompressBuffer)
    {
        try
        {
            byte[] src = ArrayPool<byte>.Shared.Rent(compressed.Length);
            try
            {
                compressed.CopyTo(src);
                using var input = new MemoryStream(src, 0, compressed.Length, writable: false);
                using Stream decompressor = useBrotli
                    ? new BrotliStream(input, CompressionMode.Decompress)
                    : new ZLibStream(input, CompressionMode.Decompress);

                decompressBuffer.SetLength(0);
                decompressor.CopyTo(decompressBuffer);

                if (decompressBuffer.TryGetBuffer(out ArraySegment<byte> seg))
                    ProcessBuffer(seg.AsSpan(), decompressBuffer, allowDecompress: false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(src);
            }
        }
        catch
        {
            // Ignore malformed compressed frame
        }
    }

    /// <summary>
    /// Zero-allocation fast pre-filter: checks the top-level "cmd" field with Utf8JsonReader
    /// and skips ~90% of Bilibili noise packets (ONLINE_RANK_V2, LIKE_INFO, ENTRY_EFFECT, etc.)
    /// without allocating any byte[] or JsonDocument!
    /// </summary>
    private bool IsInterestingCommand(ReadOnlySpan<byte> utf8Json)
    {
        try
        {
            var reader = new Utf8JsonReader(utf8Json);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return false;

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                    return false;

                if (reader.TokenType == JsonTokenType.PropertyName)
                {
                    if (reader.ValueTextEquals("cmd"u8))
                    {
                        if (!reader.Read() || reader.TokenType != JsonTokenType.String)
                            return false;

                        if (reader.ValueSpan.StartsWith("DANMU_MSG"u8)) return true;
                        if (_settings.ShowRoomCount && reader.ValueTextEquals("ONLINE_RANK_COUNT"u8)) return true;
                        if (_settings.ShowSuperChat && reader.ValueTextEquals("SUPER_CHAT_MESSAGE"u8)) return true;
                        if (_settings.ShowGift && reader.ValueTextEquals("SEND_GIFT"u8)) return true;
                        if (_settings.ShowGuard && reader.ValueTextEquals("GUARD_BUY"u8)) return true;
                        if (_settings.ShowInteract && reader.ValueTextEquals("INTERACT_WORD"u8)) return true;
                        if (reader.ValueTextEquals("LIVE"u8) || reader.ValueTextEquals("PREPARING"u8)) return true;
                        return false;
                    }

                    reader.Skip();
                }
            }
        }
        catch
        {
            // malformed json
        }
        return false;
    }

    private void ParseCommandJson(ReadOnlySpan<byte> utf8Json)
    {
        if (!IsInterestingCommand(utf8Json))
            return;

        try
        {
            var reader = new Utf8JsonReader(utf8Json);
            if (!JsonDocument.TryParseValue(ref reader, out var doc))
                return;

            using (doc)
            {
                var root = doc.RootElement;
                if (!root.TryGetProperty("cmd", out var cmdProp) || cmdProp.ValueKind != JsonValueKind.String)
                    return;

                string cmd = cmdProp.GetString() ?? string.Empty;

                if (cmd.StartsWith("DANMU_MSG", StringComparison.Ordinal))
                    HandleDanmuMsg(root);
                else if (cmd == "ONLINE_RANK_COUNT")
                    HandleOnlineRankCount(root);
                else if (cmd == "SUPER_CHAT_MESSAGE")
                    HandleSuperChat(root);
                else if (cmd == "SEND_GIFT")
                    HandleSendGift(root);
                else if (cmd == "GUARD_BUY")
                    HandleGuardBuy(root);
                else if (cmd == "INTERACT_WORD")
                    HandleInteractWord(root);
                else if (cmd == "LIVE")
                    MessageReceived?.Invoke(DanmuMessage.CreateSystem("直播间开播啦！"));
                else if (cmd == "PREPARING")
                    MessageReceived?.Invoke(DanmuMessage.CreateSystem("主播已下播"));
            }
        }
        catch
        {
            // Ignore single malformed JSON frame
        }
    }

    private void HandleOnlineRankCount(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return;

        // Prefer real-time room online_count if present, otherwise fallback to count
        if (data.TryGetProperty("online_count", out var oc) && oc.TryGetInt32(out int onlineCount))
        {
            RoomCountUpdated?.Invoke(onlineCount);
        }
        else if (data.TryGetProperty("count", out var cnt) && cnt.TryGetInt32(out int count))
        {
            RoomCountUpdated?.Invoke(count);
        }
    }

    private void HandleDanmuMsg(JsonElement root)
    {
        if (!root.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Array || info.GetArrayLength() < 3)
            return;

        string content = info[1].GetString() ?? string.Empty;
        if (string.IsNullOrEmpty(content)) return;

        long uid = 0;
        string uname = string.Empty;
        var userArr = info[2];
        if (userArr.ValueKind == JsonValueKind.Array && userArr.GetArrayLength() >= 2)
        {
            if (userArr[0].TryGetInt64(out long u)) uid = u;
            uname = userArr[1].GetString() ?? string.Empty;
        }

        string medalName = string.Empty;
        int medalLevel = 0;
        var medalBrush = BrushCache.MedalDefaultBg;
        if (info.GetArrayLength() > 3 && info[3].ValueKind == JsonValueKind.Array && info[3].GetArrayLength() >= 2)
        {
            if (info[3][0].TryGetInt32(out int lv)) medalLevel = lv;
            medalName = info[3][1].GetString() ?? string.Empty;
            if (info[3].GetArrayLength() > 4 && info[3][4].TryGetInt32(out int medalRgb) && medalRgb > 0)
                medalBrush = BrushCache.FromRgb(medalRgb, 210);
        }

        int guardLevel = 0;
        if (info.GetArrayLength() > 7 && info[7].TryGetInt32(out int gl))
            guardLevel = gl;

        var contentBrush = BrushCache.White;
        if (info[0].ValueKind == JsonValueKind.Array && info[0].GetArrayLength() > 3 &&
            info[0][3].TryGetInt32(out int colorRgb) && colorRgb > 0 && colorRgb != 16777215)
        {
            contentBrush = BrushCache.FromRgb(colorRgb);
        }

        var userBrush = guardLevel switch
        {
            1 => BrushCache.UserGovernor,
            2 => BrushCache.UserAdmiral,
            3 => BrushCache.UserCaptain,
            _ => (_settings.SavedUid > 0 && uid == _settings.SavedUid)
                ? BrushCache.UserSelf
                : BrushCache.UserDefault
        };

        MessageReceived?.Invoke(new DanmuMessage
        {
            Kind = DanmuMessageKind.Danmu,
            UserName = uname,
            Content = content,
            MedalName = medalName,
            MedalLevel = medalLevel,
            GuardLevel = guardLevel,
            UserBrush = userBrush,
            ContentBrush = contentBrush,
            MedalBrush = medalBrush
        });
    }

    private void HandleSuperChat(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return;

        string uname = data.TryGetProperty("user_info", out var ui) && ui.TryGetProperty("uname", out var un)
            ? un.GetString() ?? "用户"
            : "用户";
        string message = data.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
        int price = data.TryGetProperty("price", out var p) && p.TryGetInt32(out int pr) ? pr : 0;

        string medalName = string.Empty;
        int medalLevel = 0;
        if (data.TryGetProperty("medal_info", out var mi) && mi.ValueKind == JsonValueKind.Object)
        {
            if (mi.TryGetProperty("medal_name", out var mn)) medalName = mn.GetString() ?? "";
            if (mi.TryGetProperty("medal_level", out var ml) && ml.TryGetInt32(out int lv)) medalLevel = lv;
        }

        string bgHex = data.TryGetProperty("background_price_color", out var bgc) ? bgc.GetString() ?? "" : "";
        var borderBrush = BrushCache.FromHex(bgHex, BrushCache.SuperChatBorder);

        MessageReceived?.Invoke(new DanmuMessage
        {
            Kind = DanmuMessageKind.SuperChat,
            UserName = uname,
            Content = message,
            MedalName = medalName,
            MedalLevel = medalLevel,
            PriceBadge = $"SC ¥{price}",
            UserBrush = BrushCache.SuperChatBorder,
            ContentBrush = BrushCache.White,
            CardBackground = BrushCache.SuperChatBg,
            CardBorderBrush = borderBrush
        });
    }

    private void HandleSendGift(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return;

        string coinType = data.TryGetProperty("coin_type", out var ct) ? ct.GetString() ?? "" : "";
        if (_settings.HideFreeGift && !coinType.Equals("gold", StringComparison.OrdinalIgnoreCase))
            return;

        string uname = data.TryGetProperty("uname", out var un) ? un.GetString() ?? "" : "";
        string action = data.TryGetProperty("action", out var act) ? act.GetString() ?? "投喂" : "投喂";
        string giftName = data.TryGetProperty("giftName", out var gn) ? gn.GetString() ?? "礼物" : "礼物";
        int num = data.TryGetProperty("num", out var n) && n.TryGetInt32(out int count) ? count : 1;

        MessageReceived?.Invoke(new DanmuMessage
        {
            Kind = DanmuMessageKind.Gift,
            UserName = uname,
            Content = $"{action}了 {giftName} ×{num}",
            UserBrush = BrushCache.GiftText,
            ContentBrush = BrushCache.GiftText
        });
    }

    private void HandleGuardBuy(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return;

        string uname = data.TryGetProperty("username", out var un) ? un.GetString() ?? "" : "";
        string giftName = data.TryGetProperty("gift_name", out var gn) ? gn.GetString() ?? "舰长" : "舰长";
        int num = data.TryGetProperty("num", out var n) && n.TryGetInt32(out int count) ? count : 1;
        int guardLevel = data.TryGetProperty("guard_level", out var gl) && gl.TryGetInt32(out int g) ? g : 3;

        MessageReceived?.Invoke(new DanmuMessage
        {
            Kind = DanmuMessageKind.Guard,
            UserName = uname,
            Content = $"开通了 {giftName} ×{num}",
            GuardLevel = guardLevel,
            PriceBadge = giftName,
            UserBrush = BrushCache.GuardText,
            ContentBrush = BrushCache.White,
            CardBackground = BrushCache.GuardBg,
            CardBorderBrush = BrushCache.GuardText
        });
    }

    private void HandleInteractWord(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return;

        string uname = data.TryGetProperty("uname", out var un) ? un.GetString() ?? "" : "";
        if (string.IsNullOrEmpty(uname)) return;

        int msgType = data.TryGetProperty("msg_type", out var mt) && mt.TryGetInt32(out int t) ? t : 1;
        string action = msgType switch
        {
            1 => "进入了直播间",
            2 => "关注了主播",
            3 => "分享了直播间",
            _ => "进入了直播间"
        };

        MessageReceived?.Invoke(new DanmuMessage
        {
            Kind = DanmuMessageKind.Interact,
            UserName = uname,
            Content = action,
            UserBrush = BrushCache.InteractText,
            ContentBrush = BrushCache.InteractText
        });
    }

    private static byte[] PackPacket(uint operation, ReadOnlySpan<byte> body)
    {
        int totalLen = HeaderLength + body.Length;
        byte[] packet = new byte[totalLen];
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(0, 4), totalLen);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(4, 2), HeaderLength);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(6, 2), ProtoHeartbeatOrAuth);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8, 4), operation);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(12, 4), 1);
        body.CopyTo(packet.AsSpan(HeaderLength));
        return packet;
    }

    public void Dispose()
    {
        var cts = Interlocked.Exchange(ref _sessionCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }
}
