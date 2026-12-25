# 轻语弹幕姬 (BiliDanmuOverlay)

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6?logo=windows)](https://github.com/thx114/BiliDanmuOverlay)
[![.NET](https://img.shields.io/badge/.NET-9.0%20WPF-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

一款专为游戏场景打造的**纯净、极低内存、无边框全透明** **B站直播（Bilibili Live）** 桌面置顶弹幕姬，基于 .NET 9 WPF + Win32 原生开发，无 Electron / Chromium 内核。

---

## 核心特性

### 1. 纯净无边框全透明悬浮
- **无边框、无底色、无常驻文本与常驻控件**：默认直接进入鼠标穿透锁定模式，不影响游戏内点击与视角操作。
- **自动淡出消失**：每条弹幕停留指定时间（默认 12 秒，可在设置中自由调整 `1~60 秒` 或 `不消失`）后平滑淡出并释放内存。
- **无弹幕时 100% 全透明**：屏幕上没有弹幕时完全透明不可见（可选在左下角常驻极简纯数字房间在线人数），且过期定时器自动停止（空闲时 **0% CPU**）。

### 2. 游戏内快捷键秒发弹幕 & 草稿保留
- **平时完全隐藏输入框**：不遮挡游戏画面。
- **按下发送快捷键**（默认 `F8`，可自定义为任意单键或组合键，如 `Alt+Enter`、`` ` ``、`Ctrl+T`）：自动记住当前游戏窗口句柄，弹出并直接聚焦输入框。
- **按 `Enter` 发送**：异步发送弹幕、清空并立即隐藏输入框，**毫秒级切回游戏窗口**（兼容中文输入法，IME 选词回车不会误发）。
- **再次按下快捷键（或 `Esc`）取消**：隐藏输入框、**完整保留已输入的草稿文字**并立即切回游戏；下次按下快捷键可继续编辑发送。

### 3. 完整 B站直播协议与登录
- 自动获取 `buvid3` 与 **WBI 签名**，支持短号/长号自动解析、Brotli / Zlib 压缩包解压、30 秒心跳与断线指数退避重连。
- 内置 **B站手机扫码登录** 与 **手动 Cookie 登录**；登录后可发送弹幕，且弹幕用户名不再脱敏（`***`）。
- 支持按需过滤：粉丝勋章牌子、消息时间、礼物（可屏蔽免费/银瓜子礼物）、醒目留言 (SC)、上舰/续费、进房/关注提示。

### 4. 极度内存友好（针对游戏玩家深度优化）
- **零显存 / 零 GPU 竞争**：采用 `RenderMode.SoftwareOnly` + 自绘轻量画布 `DanmuCanvas`（`DrawingContext.DrawText` 直接渲染），完全不加载 Direct3D9 与显卡驱动，不与游戏争抢 GPU 资源。
- **零控件与动画泄漏**：无 `ListBox` / `ScrollViewer` / `DropShadowEffect` / `Storyboard`，搭配零分配 `Utf8JsonReader` 前置过滤（跳过约 90% 的直播间无关噪声包）、`ArrayPool<byte>` 缓冲复用、冻结画刷缓存与 .NET 9 `System.GC.ConserveMemory=9`。
- **实测占用**：运行态任务管理器专用工作集约 **8～20 MB**，总工作集约 **30 MB**，显存 **0 MB**。

---

## 快速开始

### 下载使用
1. 前往 [Releases](https://github.com/thx114/BiliDanmuOverlay/releases) 下载最新的 `BiliDanmuOverlay-v*-win-x64.zip` 并解压。
2. 如系统尚未安装运行库，请安装 [.NET 9 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/9.0)。
3. 运行 `BiliDanmuOverlay.exe`：
   - 首次启动会自动打开设置窗口，填入 B站直播间号并扫码登录即可使用。
   - 之后随时可**双击或右键右下角系统托盘图标**打开设置，或按 `Ctrl + Alt + L` 临时显示定位虚线框来拖动/缩放弹幕显示区域。

### 常用默认快捷键
| 操作 | 默认快捷键 | 说明 |
| :--- | :--- | :--- |
| 呼出/取消弹幕输入框 | `F8` | 按一次聚焦输入；`Enter` 发送回游戏；再按 `F8` 或 `Esc` 保留文字回游戏 |
| 切换位置调整 / 穿透锁定 | `Ctrl + Alt + L` | 临时显示定位框拖动或调整大小，完成后重新锁定全透明穿透 |

> 提示：
> - 程序默认以**管理员权限**启动（UAC 提权），以确保在以管理员权限运行或带反作弊的游戏窗口中，全局快捷键呼出与切回焦点不被 Windows UIPI 拦截。
> - 对于部分采用**独占全屏（Exclusive Fullscreen）**的游戏，Windows 系统限制普通置顶窗口覆盖在其上方，建议在游戏内切换为**无边框窗口模式（Borderless Windowed）**。

---

## 本地编译

需要 Windows 10/11 与 [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)。

```powershell
git clone https://github.com/thx114/BiliDanmuOverlay.git
cd BiliDanmuOverlay
dotnet build -c Release
.\bin\Release\net9.0-windows\BiliDanmuOverlay.exe
```

## 隐私与安全

- 所有配置保存在本地 `%AppData%\BiliDanmuOverlay\settings.json`。
- 登录凭证（`SESSDATA`、`bili_jct`）通过 Windows **DPAPI**（`DataProtectionScope.CurrentUser`）加密后存储，仅在本地当前 Windows 用户下可解密，不上传至任何第三方服务器。

## License

本项目基于 [MIT License](LICENSE) 开源。
