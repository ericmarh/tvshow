# TVShow · 局域网 4K60 投屏

Windows 电脑屏幕 + 系统数字音频 → 安卓电视/平板。发射端为 WinForms（.NET 10），接收端为纯 Android Framework APK。

## 2026-12-26 最终状态（以本节为准）

| 项目 | 结果 |
|---|---|
| 真实电视 | 雷鸟 **75S585C Pro**（`persist.sys.tvname=FF 75S585C Pro`，MT9653，Android 11 / API 30），有线千兆，IP `192.168.1.200` |
| 电视“到底是不是 4K” | **是 4K 面板**：`vendor.display-size=3840x2160`。TCL/雷鸟只给原厂桌面等白名单应用 4K UI 平面；第三方 App（包括本接收端）的 UI/Surface 平面由系统设为 1920×1080，再由电视放大。接收端仍实际解码 **3840×2160@60 HEVC**（`OMX.MS.HEVC.Decoder`），HUD 分辨率显示 3840×2160。`wm size` 显示 1920×1080 不代表面板是 1080p。 |
| 电视 4K60 HEVC 桌面（默认音画同步） | 逐秒统计 **59.8–60.7 FPS · 丢帧 0 · 音频已开启 · 延迟 110–111 ms**；HUD 抽帧 OCR：58.9 FPS / 11.6 Mbps / 丢帧 0 / 音频已开启 / 延迟 110 ms |
| 电视 4K60 HEVC 测试图卡（可选“视频优先”模式） | HUD 60.6 FPS · 42.3 Mbps · 丢帧 0 · 音频已开启 · 延迟 24 ms（该模式不保证音画同步） |
| 电视 1080p60 H.264（默认音画同步） | 58–61.6 FPS · 丢帧 0 · 音频已开启 · 延迟 246–248 ms；`OMX.MS.AVC.Decoder` + `OMX.google.h264.decoder` 回退验证 |
| 平板 Xiaomi Pad 5（Android 13，2K 面板） | 默认音画同步：约 59–62 FPS、0 丢帧；修正时钟后实测 4K 外置虚拟屏 **246 ms**、1080p 虚拟屏约 **229–237 ms**、4K 主屏约 **255–271 ms**（随音频路线/状态波动）；视频优先约 19 ms（历史实测） |
| 数字音频 | 48 kHz / 16-bit / 立体声 PCM；电视上 440 Hz 测试音 PCM RMS 0.1155→0.1273（non-silent）；平板同样验证过 RMS 0.1273 |
| 多设备（真机 + 真机） | 电视 4K60 HEVC + 平板 4K60 HEVC 同时在线：发射端显示 2 台，平板 HUD 51.9 FPS、电视统计约 50.9 FPS、双方 0 丢帧、延迟 <20 ms（视频优先测试时）。“2 台同时 4K60 仍满 60 fps”在本机未达到；总码率线性增加。 |
| 遥控器/键鼠/触摸控制 | 支持**输入目标：电脑 ⇄ 安卓**。电脑模式：遥控/键鼠/触摸映射到 PC（方向键移光标 36px/步、OK 左键、短按返回右键、长按返回退出、键盘/鼠标/触摸单指点击拖动）。安卓模式：触摸、遥控、键盘、鼠标都交还本机 Android（可操作 HUD、返回手势、退出等），再切回电脑。切换方式：TV 遥控长按/双击 **MENU**（或 INFO）；平板右上角“输入：电脑⇄/安卓⇄”浮动按钮。浮动按钮只显示 5 秒后自动隐藏，HUD 显示时也隐藏。**默认关闭，需发射端勾选“允许…控制电脑”**或 `--allow-input`。 |
| OTA 自安装 | 电视端“检查更新”经 HTTPS `/version.json` 下载、校验 SHA-256 并调 `PackageInstaller`。电视已实测 v25→v26、v27→v29；平板 v28→v29 验证了 MIUI 系统安装器回退，但 MIUI 还要求小米账号/开发者验证登录，无法自动完成。**最终 v35 平板用 `adb install` 更新，电视因休眠未升级到 v35**。OTA 的 HTTPS 端口会跟随发送端 `--http-port`/界面端口。 |
| 外置虚拟显示器（新增） | 发射端勾选并设置分辨率/刷新率/横竖屏/位置后，连接时创建 **Parsec VDD** 扩展屏并投该屏。实测 1920×1080@60 横屏右侧、1280×720@144 竖屏左侧；电视（v29）+平板（v29）同时投 1920×1080@60 HEVC 虚拟屏，约 60 FPS、0 丢帧、音频开，均可 OCR 到放到虚拟屏上的窗口。**真 4K 3840×2160@60 虚拟屏**在平板实测 246 ms（旧 HUD 的 702 ms 是时钟校准把虚拟屏创建耗时算进去的虚高值，v31 已修正）。**驱动器已随包放在 `drivers\`；关闭 TVShow.exe 窗口约 2 秒退出并移除虚拟屏。** |
| 虚拟音频设备（可选） | 已安装官方签名的 **VB-CABLE 46**（未改 Windows 默认播放设备）。TVShow 选择“系统声音来源 → **CABLE Input (VB-Audio Virtual Cable)**”，把应用声音送到 CABLE Input 后，发射端 WASAPI 回环与平板接收端均实测 440 Hz 非静音：发射端 RMS 0.1768、平板 `PCM level rms=0.1768 non-silent`、约 60 FPS/0 丢帧。VB-CABLE 是 donationware；官方原版压缩包 `VBCABLE_Driver_Pack46.zip` 已放入 `dist\TVShow-Sender\drivers\`，需要时解压后**手动**以管理员运行安装，不纳入 TVShow 自动安装流程。来源：https://vb-audio.com/Cable/ 。 |
| 可修改端口（新增） | 发射端界面新增“服务端口”：控制 TCP（默认 47800）、媒体 TCP（47801）、HTTPS/OTA TCP（47890），停止共享后可改；也支持 `--control-port`/`--media-port`/`--http-port`。**发现 UDP 固定 47801**（接收端广播 rendezvous）；发现回复带自定义控制端口，SESSION 带自定义媒体/HTTPS 端口。实测 48100/48101/48190：平板自动发现 `192.168.1.100:48100`、连接并 60 FPS 投屏，重启接收端后用保存的端口自动回连；发射端只监听 48100/48101/48190。 |
| 电视安装方式 | 该 TCL/雷鸟固件对所有 `adb install` / `pm install` 返回 `INSTALL_FAILED_VERIFICATION_FAILURE`（TCL `PmStrategy` 硬拦截）。本次用电视自带多屏互动（T-Cast）推送安装，见下方“电视侧载”。 |

### 音画同步与延迟（重要）

- **默认关闭“极低延迟视频优先”**，即默认音频主时钟同步。接收端使用 `AudioTrack.getTimestamp()` 的呈现时间戳推进音频时钟（`AudioTimestamp`）；时钟差用 4 个握手时间戳 `helloRecvUs + serverTimeUs - helloStartUs - helloEndUs` 计算，扣除服务端创建虚拟屏等处理耗时，避免延迟读数虚高。视频按音频呈现进度调度，HUD 的“延迟”是发送前时间戳→预计显示时间。
- 电视默认音频同步实测约 **110 ms**（4K HEVC）/ **247 ms**（1080p H.264），平板约 **270 ms**。这些数字高于视频优先模式，但用于音画同步，符合“同步优先，哪怕多一点延迟”的要求。
- 勾选“极低延迟视频优先（会牺牲音画同步）”后，视频解码完立即显示、不等音频设备，平板约 19 ms、电视图卡约 24 ms；但声音比画面慢约 50–150 ms，**不推荐看电影时使用**。
- “延迟”口径为发送→显示调度，不含采集、FFmpeg 缩放/编码、电视面板/MEMC；也未做相机/麦克风 glass-to-glass 口型实测。AudioTrack 输出路径延迟因设备而异；把接收端音频缓冲从约 160–180 ms 降到平台最小值（约 80–90 ms）后，平板 AudioFlinger 轨道延迟从约 181 ms 降到 101 ms，但 HUD 仍在 230–270 ms 左右——严格音画同步的下限是设备音频输出延迟，想再明显降低需要关闭电视/平板的音效、杜比/空间音频或换低延迟音频输出。

### 本次修复的两个实际兼容问题

1. **h264_amf 不按 `-g` 周期产生 IDR**：仅首个 IDR，导致接收端等待关键帧、H.264 画面 0 FPS。发射端已增加 FFmpeg 通用 `-force_key_frames "expr:gte(t,n_forced*1)"`；H.264 1080p 已在电视上跑到 60 FPS。H.264 解码恢复 `KEY_LOW_LATENCY=1` 后电视延迟从约 80 ms 降到约 10 ms（视频优先测试）。
2. **HUD 提示/发现页控件 ID 曾放错**：v22/23 的自定义 HUD 提示控件误绑到发现页标题；v24 已修正，并验证控制模式 HUD 提示正常显示。

### 电视侧载（TCL/雷鸟等禁止 adb install 的机型）

`adb install` 报 `INSTALL_FAILED_VERIFICATION_FAILURE` 时：

```powershell
# 控制机与电视同一局域网；脚本会启动临时 HTTP 服务、连接电视 6553 多屏互动端口、发安装指令，
# 电视弹出确认框后通过已授权的 ADB 发送「右→确认」；不依赖 ADB 安装权限。
python .\tests\tcl_tcast_install.py --tv 192.168.1.200 --timeout 70
```

- 电视上会出现“正在发起应用推送，同意后将接收应用并进行安装”：脚本会尝试自动按「右→确定」；若未自动确认，请用遥控器选“同意”。
- 该脚本只适用于支持 T-Cast 的 TCL/雷鸟电视；其他 Android TV 直接用浏览器 HTTPS 或 `adb install`。
- 侧载完成后的版本升级可直接用接收端“检查更新”完成，无需再次走 T-Cast。

## 功能与设置

### 发射端

- 输出画质：4K UHD（默认）/ 原始 / 2K / 1080p；帧率 60/30；编码 自动/H.264/HEVC；码率 20–80 Mbps。
- 系统声音来源（WASAPI 回环）；传输系统声音；捕获鼠标指针。
- **极低延迟视频优先（默认关闭）**；**允许电视遥控器 / 键鼠 / 触摸屏控制电脑（默认关闭）**。
- 4K60 测试图卡；多设备最多 4 台（每台独立 FFmpeg/TLS/音频回环会话）。
- 命令行：`--test-pattern`、`--log <path>`、`--no-start`、`--output 4k|2k|1080p|native`、`--codec auto|h264|hevc`、`--fps 60|30`、`--bitrate 20|30|40|60|80`、`--video-first`、`--allow-input`、`--audio-device "<播放设备名子串>"`、`--control-port <n>`、`--media-port <n>`、`--http-port <n>`。
- 设置只在下一台/下一次会话连接时生效；有多台在线时设置区锁定。

### 发射端新增：外置虚拟显示器

- 设置区勾选 **“外置虚拟显示器 1920×1080@60 横屏 · 右侧”**（文字随参数变化），旁边“参数…”可设置：
  - 分辨率：1920×1080 / 2560×1440 / 3840×2160 / 1280×720（横向基准）；
  - 刷新率：60 / 144 / 240 Hz（Parsec VDD 0.45 内置可用模式；其它值会被驱动拒绝）；
  - 方向：横屏或竖屏（竖屏自动交换宽高，例如 1280×720→720×1280）；
  - 位置：主屏右侧/左侧/上方/下方。
- 命令行：`--virtual-display 1920x1080@60 [--vd-portrait] [--vd-position right|left|above|below]`。
- 连接第一台设备时创建扩展屏（显示器参数由 VDD/DEVMODE 设置），所有在线设备捕获同一个虚拟屏（`ddagrab output_idx` 为该屏的 DXGI 输出索引，实测主屏+虚拟屏时为 1）；包含窗口的拖动/摆放由 Windows 桌面完成。停止共享、退出程序或空闲时更改设置会移除虚拟屏；若程序崩溃，VDD 停止收到 keepalive 后虚拟屏也会自动消失。
- 依赖 **Parsec Virtual Display Driver 0.45**（`Parsec Cloud, Inc.` 签名；本机已安装；驱动安装需要管理员权限）。未安装时连接会报出明确错误，不会静默退回主屏。驱动来源：https://github.com/nomi-san/parsec-vdd/releases/tag/v0.45.1（仅安装驱动的 `parsec-vdd-0.45.0.0.exe /S`，不需要 Parsec 客户端）。**最新分发包已带 `drivers\parsec-vdd-0.45.0.0.exe`、说明和 MIT 许可**（安装仍需管理员，TVShow 无法自行提权）。VDD 驱动的 IOCTL 协议参考该项目 MIT 许可的 `ParsecVDD.cs`/`parsec-vdd.h`，见 `VirtualDisplay.cs` 顶部注释。
- 本轮验证：参数 1920×1080@60 横屏右侧时，`ChangeDisplaySettings` 应用成功；窗口放到虚拟屏 `(2560,120)` 后，电视与平板截图 OCR 都读到该窗口文字。又用 `1280×720@144 竖屏 左侧` 验证实际 Windows 边界 `X=-720,Y=0,720×1280`，电视流为 720×1280@60 HEVC、约 60 FPS、0 丢帧。修复了“竖屏结束后再建横屏时按当前方向错误交换宽高导致 BADMODE”的问题。

### 服务端口（界面与命令行均可改）

- 设置区“服务端口”三个输入框：**控制 TCP / 媒体 TCP / HTTPS-OTA TCP**，默认 `47800 / 47801 / 47890`，取值 1–65535 且三者互不相同。共享运行中三个输入框禁用；停止共享后修改，再次点“开始共享”生效；非法值/端口被占用会在日志和按钮提示中报错。
- 命令行 `--control-port <n> --media-port <n> --http-port <n>`（初始填入界面）。例如 `TVShow.exe --control-port 48100 --media-port 48101 --http-port 48190`。
- **发现端口固定为 UDP 47801**：接收端向 47801 广播发现请求；发射端回复中带自定义控制端口 `port`；接收端连接控制端口后在 SESSION 中获得 `mediaPort` 和 `httpPort`。因此自动发现和 OTA 均不依赖默认 47800/47801/47890。若 UDP 47801 被其他程序占用，自动发现会不可用，仍可用接收端“手动输入 IP”填写 `电脑IP:控制端口` 连接投屏；OTA 需要先成功连接一次以保存控制/HTTPS端口。
- 实测（v35）：`48100/48101/48190` 时发送端只监听这三个端口；平板发现页显示 `192.168.1.100:48100`，点击后 59–62 FPS、0 丢帧、音频开启；强制重启接收端后自动用保存的 `192.168.1.100:48100` 回连成功；`https://127.0.0.1:48190/version.json` 返回 v35 元数据。证据：`custom-ports-sender.log`、`custom-ports-tablet-receiver.log`。

### 虚拟音频设备（可选 VB-CABLE 46）

- 外置虚拟显示器（Parsec VDD）**不带声卡**；TVShow 的音频仍来自“系统声音来源”所选播放设备的 WASAPI 回环。需要独立虚拟声卡时，安装官方签名的 **VB-CABLE**：官网 https://vb-audio.com/Cable/ 下载 `VBCABLE_Driver_Pack46.zip`，解压后以管理员运行 `VBCABLE_Setup_x64.exe`（本机实测装完重启一次 `Audiosrv` 音频服务即出现并可用端点；官方建议重启电脑）。
- **随包与许可**：`dist\TVShow-Sender\drivers\VBCABLE_Driver_Pack46.zip` 为官方原版压缩包，仅供用户手动解压/运行安装，TVShow 的构建与安装流程不自动调用它（其 readme 不允许把 VB-CABLE 集成进其他软件安装流程）。VB-CABLE 是 donationware，来源 https://vb-audio.com/Cable/ ，版权归 Vincent Burel/VB-Audio 所有；详见压缩包内 `readme.txt`。
- 使用：Windows 中让要投声音的应用输出到 **CABLE Input (VB-Audio Virtual Cable)**（可设默认播放设备或按应用路由）；发射端“系统声音来源”选择 `CABLE Input (VB-Audio Virtual Cable)`（也可用 `--audio-device "CABLE Input"`）。注意列表里还有 `CABLE In 16ch`/`CABLE In 16 Ch`，请选 `CABLE Input`。
- 验证：`tests/AudioProbe` 向 CABLE Input 播放 440 Hz，环回 RMS **0.5313**（non-silent）；TVShow 实测选择 `CABLE Input` 后发射端回环 RMS **0.1768**，Xiaomi Pad 5 接收端 `PCM level rms=0.1768 over 1.00s (level non-silent)`、60 FPS、0 丢帧。证据：`vbcable-loopback.txt`、`vbcable-install.log`、`vbcable-reactivate.log`、`vbcable-devices.txt`、`vbcable-tablet-sender.log`、`vbcable-tablet-receiver.log`。

### 接收端（APK versionCode 35 / 1.0.0）

- **检查更新**（发现页）：`GET /version.json` → 显示当前/新版 → 下载 APK → 校验长度与 SHA-256 → `PackageInstaller` 系统确认 → 安装结果由 `InstallResultReceiver` 处理。电视上的开发者/安装未知应用权限如被系统限制，会引导去设置。
- **遥控器/键盘/鼠标/触摸**（仅当发射端允许）：
  - **输入目标切换**：电脑模式下方向键移动 PC 光标 36 px/步、OK 左键、短按返回右键、长按返回退出；安卓模式（`Input target → Android`）下触摸/遥控/键鼠全部交还本机 Android。切换：遥控长按或双击 MENU/INFO，或平板右上角“输入：电脑 ⇄ / 输入：安卓 ⇄”按钮（只显示 5 秒后自动隐藏；HUD 可见时也隐藏）。单按 MENU/INFO 仍只显示/隐藏 HUD。
  - 键盘 A–Z/0–9/空格/Enter/Tab/Esc/Backspace/Delete/方向外导航键/Home/End/PageUp/PageDown/F1–F12/标点/小键盘/媒体键 → Windows 虚拟键（带 Ctrl/Alt/Shift/Win 组合）。
  - USB/蓝牙鼠标：悬停绝对定位、左/右/中键、滚轮。
  - 平板触摸（默认同样生效）：电脑模式下单指点按=绝对左键点击、拖动=按住左键拖动、双指点击=显示/隐藏 HUD；切到安卓模式后单指点击=操作本机（如显示 HUD/返回手势）。HUD 可见时轻触 HUD 可关闭。
  - 所有输入经现有 TLS 控制通道发送；仅当前允许的会话有效；请只在可信局域网开启。
- 4K/1080p H.264/HEVC、音频同步时钟、H.264/HEVC 硬解回退、电视遥控器焦点、Leanback 入口原功能保留。
- 多设备每台独立编码；本机 AMD 5600X + RX 6750 GRE 在 2 台同时 4K60 时约 50–52 FPS（未达满 60）；1080p 设备或减少并发时更稳。每路 40 Mbps，多台时总码率相加。
- 手动连接支持 `电脑IP:控制端口`（如 `192.168.1.100:48100`）；成功连接后会记住控制端口和 HTTPS端口，下次启动自动回连，检查更新也走该 HTTPS 端口。

## 已知限制 / 未完成

- 延迟数字的量测口径见上；没有做相机-麦克风 glass-to-glass 验证，默认音频同步是按 AudioTrack 呈现时钟对齐视频调度。
- 多台真实 4K60 设备同时解码的极限未验证；实测 2 台真机同时 4K60 时约 50–52 FPS。
- 物理/蓝牙键鼠、平板触摸的端到端注入做了协议/光标/点击/键盘探针验证；测试时桌面有用户并发输入，键盘字符的探针结果受到干扰，建议实际使用前在目标前台窗口确认。
- 外置虚拟显示器依赖 Parsec VDD 驱动（管理员安装）；**每台电脑首次使用前需安装驱动**。分辨率/刷新率实际受 VDD 内置模式限制，不支持的组合会明确报错。多台设备共享同一虚拟屏，不是每台设备各一块外置屏。PC 显示器因空闲关闭时 ddagrab 会超时（测试中实际遇到），先唤醒 PC 屏幕/保持显示开启即可；发送端已增加虚拟屏设置，但未内置“禁止睡眠”服务。
- 当前电脑默认桌面仍是 2560×1080 物理屏；外置虚拟屏只存在于共享会话期间，不会替代物理主屏。
- **平板 OTA 的系统级限制**：小米的 HyperOS/MIUI 拒绝应用内 PackageInstaller 自更新（`INSTALL_FAILED_ABORTED: User rejected permissions`；与安装权限开关无关）。v28 起改为回退到系统安装器（只读 ContentProvider），能显示“继续更新/仍然安装”等 MIUI 安全提醒，但在“仍然安装”后会跳转小米账号 QuickLogin，无法由 ADB/自动化完成。最终平板 v35 是用 `adb install` 更新的；TV 的 OTA 路径实测到 v29，最终 v35 未在电视上重跑（TV 休眠）。需平板端登录小米账号/完成开发者验证后 OTA 才能走完。
- **外置虚拟显示器退出与端口**：关闭 TVShow 主窗口时先 `Remove()` 虚拟屏，再在后台线程有界等待服务停止（修复 UI 线程同步阻塞导致的关窗挂死）；实测带活动会话关窗 **2.03 秒退出**，进程无残留、Windows 回到仅 `\\.\DISPLAY1`。发现 UDP 固定 47801，其余三个 TCP 端口可改；如 47801 被占用则自动发现不可用，可用手动 `IP:控制端口`。
- **虚拟音频**：VB-CABLE 原版安装包放在 `dist\TVShow-Sender\drivers\VBCABLE_Driver_Pack46.zip`，但只能由用户手动解压安装（不要集成到 TVShow 自动安装流程）；虚拟声卡提供的是可被回环的播放端点，不会自动把 Windows 其他应用的声音路由过去。VDD 自带音频驱动（Virtual Audio Driver by MTT，v25.7.23 签名驱动）在本机安装后报 `CM_PROB_UNSIGNED_DRIVER`，已移除该失败设备节点，改用 VB-CABLE。
- 4K 真桌面需 4K 显示器；当前电脑桌面 2560×1080，4K 输出来自上采样补边。电视为 4K 面板但第三方 App 只拿到 1080p UI 平面（解码仍为 4K）。
- 仅 AMD AMF 4K60 实机验证；非 AMD 软编 4K60 未验证；HDR/10-bit/DRM、多声道/Atmos 未支持；仅 Windows 10/11 x64 发射端；其他 TV 型号未逐一验证。
- 测试电视/电脑期间出现休眠导致网络/DDAGrab 不可达，已分别由用户唤醒电视、测试脚本唤醒 PC 显示后继续；**最终代码/APK 为 v35，平板已更新到 v35；电视停在 v29**（本轮 TV 休眠，未在电视上重测 v35 的新端口/输入切换）。测试进程已关闭，Windows 仅剩物理主屏。

## 构建与产物

- `receiver/build_receiver.ps1`：构建、签名 `dist\tvshow-receiver.apk`，并生成 `dist\receiver-version.json`（versionCode 35、versionName、size、SHA-256、apk 路径）。
- `sender/build_sender.ps1`：发布 `dist\TVShow-Sender\TVShow.exe`，复制 ffmpeg、APK、`receiver-version.json`、说明文档以及 `packaging\drivers`（Parsec VDD 安装器+许可+VB-CABLE 46 官方原版压缩包）。
- `build_all.ps1`：先接收端后发射端。
- 更新页面与 OTA 元数据要求 **电脑端 `TVShow-Sender` 目录同时有 `receiver-version.json` 和对应 APK**，否则 `/version.json` 返回 404。
- **公开仓库脱敏说明**：示例 IP 统一替换为 `192.168.1.100`/`192.168.1.200`，电脑名替换为 `DESKTOP-DEMO`，电视名后缀移除；原始截图（HUD/桌面）与含设备 MAC/标识的 T-Cast 原始日志未随公开仓库提供。Android 签名 keystore `receiver/signing/*.jks` 不入库（构建脚本在缺失时会生成新的本地调试签名）；`security/` 下的 TLS 证书/私钥与 `tvshow-server.pfx` 是 README 明示的公开演示凭据并内嵌在 EXE/APK 中，**不是生产秘密，不要用于可被不受信设备访问的网络**。
- 第三方：FFmpeg（GPL 构建，Gyan.dev 8.1.1）、NAudio（MIT）、Parsec VDD 0.45（驱动安装器随 `drivers\` 分发，说明见 `drivers\README.txt`）、VB-CABLE 46（donationware，官方原版安装包随 `drivers\` 提供供手动安装，来源 https://vb-audio.com/Cable/）见 `packaging/THIRD-PARTY-NOTICES.md`。
- 测试工具：`tests/mock_receiver.py`（多设备协议客户端）、`tests/tcl_tcast_install.py`（TCL T-Cast 侧载）、`tests/InputProbe`（输入注入探针）、`tests/AudioProbe`（VB-CABLE 440Hz 环回探针）。

## 验证证据（`docs/evidence/`）

> 公开仓库只保留脱敏文本证据；原始截图与含设备标识的 T-Cast 原始日志未包含在公开仓库中（本地私有备份）。下文 OCR 中的主机名/示例 IP 已替换为占位值。

- 电视默认音画同步：[HUD OCR](docs/evidence/tv-final-sync-hud.txt)、[接收端统计日志](docs/evidence/tv-final-sync-session.log)、[发射端日志](docs/evidence/tv-final-desktop.log)
- 电视 4K 测试图卡（视频优先模式）：[HUD OCR](docs/evidence/tv-testpattern-hud.txt)、[发送端日志](docs/evidence/tv-testpattern-sender.log)
- 电视 1080p H.264（默认音画同步）：[HUD OCR](docs/evidence/tv-h264-hud.txt)、[接收端日志](docs/evidence/tv-h264-session.log)、[发送端日志](docs/evidence/tv-h264-sender.log)
- 电视音频：[PCM 非静音日志](docs/evidence/tv-audio-tone.txt)
- 电视 4K 属性：[显示信息摘录](docs/evidence/tv-display-info.txt)（`vendor.display-size=3840x2160` vs 第三方 UI 平面 1920×1080）
- 遥控器/输入：[HUD OCR](docs/evidence/tv-input-hud-ocr.txt)、[输入消息日志](docs/evidence/tv-input-sender.log)、[输入注入 trace](docs/evidence/tv-input-trace.txt)、[输入探针状态](docs/evidence/tv-input-probe-state.json)
- 电视侧载：见 `docs/雷鸟电视测试指南.md`（原始 T-Cast 日志含设备标识，未随公开仓库提供）
- 真实双设备（电视+平板）发射端日志：[tv-multi-real-desktop-sender.log](docs/evidence/tv-multi-real-desktop-sender.log)
- **外置虚拟显示器：电视+平板同时显示测试窗口**：[电视 OCR](docs/evidence/final-all-tv-vd-ocr.txt)、[平板 OCR](docs/evidence/final-all-tablet-vd-ocr.txt)
- 外置虚拟显示器最终双设备 HUD/统计：[电视 HUD](docs/evidence/final-all-tv-hud.txt)、[电视会话日志](docs/evidence/final-all-tv-session.log)、[平板 HUD](docs/evidence/final-all-tablet-hud.txt)、[平板会话日志](docs/evidence/final-all-tablet-session.log)、[发射端日志](docs/evidence/final-all-vd-sender.log)、[发射端 UI 文本](docs/evidence/final-all-sender-ui.txt)
- 平板 H.264 1080p 回归：[接收端统计](docs/evidence/final-h264-tablet-session.log)、[发射端日志](docs/evidence/final-h264-tablet-sender.log)
- 延迟时钟校准修复（真 4K 外置虚拟屏）：修复前 HUD 672 ms 日志 [vd4k-audio-sync-test.log](docs/evidence/vd4k-audio-sync-test.log)；修复后 HUD 约 246 ms 日志 [vd4k-v31-test.log](docs/evidence/vd4k-v31-test.log)
- 输入目标/浮动按钮：[输入模式切换日志](docs/evidence/vd-touch-pill-test.log)
- 可修改端口：[自定义端口发射端日志](docs/evidence/custom-ports-sender.log)、[平板端统计](docs/evidence/custom-ports-tablet-receiver.log)
- VB-CABLE 虚拟声卡：[独立环回探针](docs/evidence/vbcable-loopback.txt)、[安装日志](docs/evidence/vbcable-install.log)、[音频服务重启日志](docs/evidence/vbcable-reactivate.log)、[设备端点](docs/evidence/vbcable-devices.txt)、[发射端回环日志](docs/evidence/vbcable-tablet-sender.log)、[平板接收端非静音 PCM 日志](docs/evidence/vbcable-tablet-receiver.log)
- 更长的 TV 测试报告：[docs/验证报告.md](docs/验证报告.md)
- 雷鸟安装/延迟说明：[docs/雷鸟电视测试指南.md](docs/雷鸟电视测试指南.md)

## 安全

控制/媒体/HTTPS 使用 TLS 1.2/1.3 固定信任内置 TVShow Local Root CA；TLS 私钥/PFX 与 Android 开发签名 keystore 属于开发演示材料（公开版不包含 `.jks`，构建时本地生成；TLS 演示密钥内嵌于公开二进制，不能作为生产身份认证）。UDP 发现使用 AES-256-GCM。证书、发现 PSK 为内置静态开发凭据，只提供链路加密，不是账号级身份认证。开启“允许遥控器/键鼠/触摸控制电脑”后，任何能连上该发射端并被允许的接收端都可以向 Windows 前台注入键鼠事件，因此**默认关闭**，只在可信局域网使用，用后关闭。不要把端口映射到公网；`REQUEST_INSTALL_PACKAGES` 仅用于接收端自更新，更新下载走固定 TLS 且校验 SHA-256。
