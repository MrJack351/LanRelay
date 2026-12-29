# LanRelay · 局域网代理共享

让手机、平板或另一台电脑通过 Windows 电脑上的 HTTP 代理访问网页。电脑可以插网线，也可以用 Wi-Fi，只要两台设备在同一个 IPv4 子网内且允许互访。

**[下载 LanRelay.exe · v1.1.0](https://github.com/MrJack351/LanRelay/releases/download/v1.1.0/LanRelay.exe)** · [版本与校验值](https://github.com/MrJack351/LanRelay/releases/tag/v1.1.0) · [使用说明与排错](docs/usage.md) · [开发与测试](docs/development.md)

Windows 10 / 11 · .NET Framework 4.8 · 单文件运行 · 无需安装

<p align="center">
  <img src="docs/lanrelay.png" width="580" alt="LanRelay 主窗口，可查看共享地址、放行方式、连接设备和传输速度">
</p>

## 三步连接手机

1. **电脑准备代理**。开启 Clash 等软件的系统代理，运行 `LanRelay.exe`。默认尝试自动共享。若未识别系统代理，停止共享后手动填写无认证的 HTTP 或混合端口。
2. **手机设置 Wi-Fi**。编辑当前连接的 Wi-Fi，选择「手动」配置代理。假设电脑窗口显示 `192.168.1.100:18080`，手机的「服务器」或「主机名」填 `192.168.1.100`，「端口」填 `18080`。使用窗口上的实际数值。
3. **打开浏览器验证**。打开希望访问的网站，查看电脑上的设备地址和流量。使用期间保持电脑开机、上游代理和 LanRelay 运行。结束时先把手机 Wi-Fi 代理恢复到原设置，再停止共享。

## 选择放行方式

| 模式 | 用途 |
| --- | --- |
| **全部放行**（首次默认） | 支持的代理请求直接交给电脑上的代理软件。由上游规则决定直连、代理或拦截 |
| **指定放行** | 只转发列表中的域名、子域名和精确 IP。可以粘贴网址，或快捷添加 Google 常用域名及最近拦截项 |

共享时可以直接切换。收紧规则后，不再符合条件的连接会断开。程序记住放行方式与规则。

<p align="center">
  <img src="docs/rules.png" width="460" alt="指定放行窗口，可添加 Google 常用域名和最近拦截项">
</p>

> **只在可信网络上共享。** 每次允许一台同子网设备，可指定设备 IP。来源 IP 不能验证用户身份。「全部放行」会放行该设备向上游提交的所有受支持目标，包括上游能访问的内部站点。

LanRelay 支持 HTTP 代理的 CONNECT 隧道和常见明文 HTTP 请求，不提供系统级 VPN。忽略 Wi-Fi 代理的应用、UDP 流量和分块上传不在支持范围内。详见[支持范围](docs/usage.md#支持范围与隐私)。

## 升级与构建

从 v1.0.0 升级时，先关闭旧程序，避免占用同一共享端口。新版取消了旧版的更新站点限制。若需要限定访问范围，请使用「指定放行」。[查看旧版 v1.0.0](https://github.com/MrJack351/LanRelay/releases/tag/v1.0.0)

在 64 位 Windows 的项目根目录用 PowerShell 执行以下命令即可从源码构建。

```powershell
.\build.ps1
.\build\LanRelay.exe
```

[构建与测试详情](docs/development.md) · [发布检查](docs/releasing.md)
