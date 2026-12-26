Parsec Virtual Display Driver 0.45（仅驱动安装器）
====================================================

TVShow 的“外置虚拟显示器”功能需要此驱动。本目录包含已签名的 Parsec VDD 驱动安装器；
安装后 TVShow 可动态添加/配置/移除虚拟显示器。

安装（需要管理员权限）：
  1. 右键以管理员身份运行 parsec-vdd-0.45.0.0.exe（或命令行：parsec-vdd-0.45.0.0.exe /S）。
  2. 在 Windows 的 UAC 提示中点“是”。
  3. 不需要安装 Parsec 客户端；这只是虚拟显示驱动。

来源：
  https://github.com/nomi-san/parsec-vdd/releases/tag/v0.45.1
  https://builds.parsec.app/vdd/parsec-vdd-0.45.0.0.exe
驱动版权归 Parsec Cloud, Inc. 所有；驱动安装器使用其自身许可。
参考控制代码与许可：parsec-vdd-LICENSE.txt（MIT，Copyright (c) 2023 Nguyen Duy）。
TVShow 的 VirtualDisplay.cs 通过该驱动的 IOCTL 接口创建和控制虚拟显示器。

VB-CABLE 46（可选虚拟声卡，官方原版压缩包，仅供手动安装）
==========================================================

本目录下的 VBCABLE_Driver_Pack46.zip 是 VB-Audio Virtual Cable 的官方原版包，
用于“需要独立虚拟声卡作为 TVShow 系统声音来源”的可选场景。
TVShow 不会自动调用其安装器；请用户自行解压并手动以管理员运行
VBCABLE_Setup_x64.exe（本机实测安装后重启一次 Audiosrv 音频服务即生效；
官方建议重启电脑）。安装后：
  1) 让需要出声的应用输出到 “CABLE Input (VB-Audio Virtual Cable)”；
  2) 在 TVShow 的“系统声音来源”中选择它（不要选 CABLE In 16ch）。

来源：https://vb-audio.com/Cable/ （VB-Audio / Vincent Burel）
VB-CABLE 是 donationware；其 readme 禁止未经作者同意把 VB-CABLE 集成进
其他软件的安装流程，因此这里只随附官方原版压缩包供手动安装。
相关条款与免责声明见压缩包内 readme.txt。
