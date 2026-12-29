# LanRelay · 局域网代理共享

把 Windows 电脑上已有的 HTTP 代理分享给手机、平板和其他电脑。电脑可以接网线或 Wi-Fi，设备之间只需在同一个 IPv4 子网内互通。无需修改路由器，也无需让上游代理软件直接监听局域网。

**[下载 LanRelay.exe · v1.2.0](https://github.com/MrJack351/LanRelay/releases/download/v1.2.0/LanRelay.exe)** · [版本说明与校验值](https://github.com/MrJack351/LanRelay/releases/tag/v1.2.0) · [使用说明与排错](docs/usage.md) · [开发与测试](docs/development.md)

Windows 10 / 11 x64 · .NET Framework 4.8 · 单文件下载 · 中英文界面

<p align="center">
  <img src="docs/lanrelay.png" width="780" alt="共享概览，显示手机要填写的代理地址、二维码、双向速度和默认放行范围">
</p>

## 三步连接手机

1. **电脑开启代理。** 在可信的局域网内，先开启代理软件的系统代理，再运行 `LanRelay.exe`。默认尝试自动共享。若未检测到代理，在「连接设置」中手动填写无认证的 HTTP 或混合端口。
2. **手机设置 Wi-Fi 代理。** 编辑当前 Wi-Fi，选择「手动」。若「共享概览」显示 `192.168.1.100:18080`，主机名填 `192.168.1.100`，端口填 `18080`。请以实际显示为准。点二维码可以放大，扫码可查看地址和端口，仍需手动填写。
3. **打开网页验证。** 在手机浏览器访问目标网站，对照电脑上的「访问记录」和传输速度。最小化会在托盘继续共享。用完后先恢复手机原有的 Wi-Fi 代理设置，再退出程序。

手机 Wi-Fi 设置使用 **HTTP 代理**。支持 SOCKS5 的软件也可以使用同一端口，仅支持 TCP CONNECT。忽略系统代理的应用和 UDP 流量不会经过 LanRelay。

## 决定谁能用、能访问哪里

| 需求 | 操作 |
| --- | --- |
| 只给自己的手机使用 | 默认接入一台设备。可在「连接设置」指定手机的 IPv4 地址 |
| 手机和平板同时使用 | 停止共享，勾选「允许同一子网多台设备接入」，按需启用账号密码，再开始共享 |
| 让电脑代理软件决定如何分流 | 保持首次默认的「全部放行」，上游仍可直连、代理或拒绝请求 |
| 只允许部分网站 | 选择「指定放行」，粘贴网址或域名，也可快捷添加 Google 常用域名、最近拦截项 |
| 单独限制一台设备 | 在「设备管理」按 IP 设置独立规则或禁用。独立规则优先于默认范围，禁用优先于所有放行规则 |

<p align="center">
  <img src="docs/devices.png" width="780" alt="设备管理示例，查看每台设备的放行方式、连接状态和双向流量">
</p>

[查看指定放行窗口](docs/rules.png) · [查看英文界面](docs/english.png)

> **只在可信网络中共享。** 「全部放行」也可能让接入设备访问上游可达的内部站点。设备规则跟随 IP 地址。代理认证信息在局域网内以明文传输，请使用独立密码。二维码不含账号或密码。

## 升级与构建

退出旧版后再运行新版。v1.2.0 首次读取 v1.1.0 的设置和放行列表。v1.0.0 的 PadRelay 用户请重新检查放行范围。新版启动共享时会将内置的 GOST 3.3.3 解压到当前用户目录。更新检查可关闭，发现新版时仅提示，下载和替换由你决定。

[旧版 v1.1.0](https://github.com/MrJack351/LanRelay/releases/tag/v1.1.0) · [旧版 v1.0.0](https://github.com/MrJack351/LanRelay/releases/tag/v1.0.0) · [数据存储与隐私](docs/usage.md#数据存储与隐私)

从源码构建时，在项目根目录打开 PowerShell。首次构建会下载并校验 GOST 和 QRCoder。

```powershell
.\build.ps1
.\build\LanRelay.exe
```

[构建与测试](docs/development.md) · [发布检查](docs/releasing.md)
