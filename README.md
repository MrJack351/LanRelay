# PadRelay · 一加平板更新代理

让一加平板 2 Pro 的 macOS 安装器通过 Windows 电脑上的 HTTP 代理检查更新、下载文件。电脑可以通过网线或 Wi-Fi 连接路由器，平板继续使用原来的 Wi-Fi。两台设备需要在同一 IPv4 子网内，且能互相访问。

PadRelay 是独立的社区工具。它只转发网络请求，系统安装和更新由 [onepluspad-2pro-macos](https://github.com/yzddmr6/onepluspad-2pro-macos) 的平板端安装器完成。

[快速开始](#快速开始) · [使用说明与排错](docs/usage.md) · [开发与测试](docs/development.md) · [发布检查](docs/releasing.md)

<p align="center">
  <img src="docs/padrelay.png" width="580" alt="PadRelay 主窗口，显示平板要填写的示例地址、流量统计、共享网卡和端口">
</p>

> 图中地址是示例。更新时请以你电脑上蓝色区域显示的地址为准。

## 快速开始

### 获取程序

已经有 `PadRelay.exe` 时可以直接运行，桌面上的中文文件名也可以使用。运行环境为 Windows 10 或 11、.NET Framework 4.8。使用无须登录验证的 HTTP 代理或兼容 HTTP 的混合端口。

从源码构建时，在 64 位 Windows 的项目根目录打开 PowerShell，执行以下命令。构建使用系统自带的 .NET Framework 编译器，无需安装 Visual Studio、.NET SDK 或 Python。

```powershell
.\build.ps1
.\build\PadRelay.exe
```

### 连接平板

1. **电脑开启共享**。打开 Clash 等代理软件并启用系统代理。启动 PadRelay，确认显示「共享中」。可以点击「测试连接」检查电脑到 GitHub 和 Apple 的 HTTPS 连接。
2. **平板填写地址**。在平板启动菜单选择「安装与更新」→「检查新版本」。在 Wi-Fi 页面选择网络，将蓝色区域中的完整 `IP:端口` 填入「HTTP 代理（可选）」。例如 `192.168.1.100:18080`，不用加 `http://`。
3. **确认流量**。开始下载后，电脑上应出现平板 IP，累计下载量会增加。已在下载时可以选择「更换网络或代理」。
4. **完成更新**。如需先更新安装环境，重启后再次进入「安装与更新」，选择目标版本的「更新」。期间请保持电脑开机、代理软件和 PadRelay 运行。完成后关闭窗口即可停止共享。

> **保留原有数据时请选择「更新」。**「全新安装」会清空用户数据，「重装 macOS」会清空 macOS 上的文件。具体版本的步骤请核对[上游安装说明](https://github.com/yzddmr6/onepluspad-2pro-macos/blob/main/docs/INSTALL.md)。

## 两个地址怎么填

| 位置 | 示例值 | 用途 |
| --- | --- | --- |
| 电脑代理 | `127.0.0.1:7890` | Windows 上代理软件提供的 HTTP 或混合端口，程序默认自动读取 |
| 平板端 HTTP 代理 | `192.168.1.100:18080` | 电脑局域网 IPv4 地址加共享端口，填写到平板安装器 |
| 指定平板 IP | 可留空 | 留空时锁定首台发出有效更新请求的设备。也可填写平板自己的局域网 IPv4 地址 |

## 共享范围与隐私

- 首次运行默认自动开启共享。只在受信任的局域网使用。最小化后继续运行，关闭窗口即停止。
- 只监听选定网卡，按来源 IP 限制一台同子网设备。本机可自测。IP 绑定不能验证设备身份。
- 仅接受指定 GitHub 和 Apple 域名的 HTTPS `CONNECT` 请求，目标端口为 443。程序不解密 TLS 内容，也无法限定下载路径。精确规则见[使用说明](docs/usage.md#网络边界)。
- 程序不修改路由器、系统代理、防火墙或开机启动项。配置仅保存在当前 Windows 用户的本地目录。

遇到连接问题时先看[排错表](docs/usage.md#排查问题)，也可参考[项目的代理说明](https://github.com/yzddmr6/onepluspad-2pro-macos/blob/main/docs/FAQ.md#平板连不上-github-或下载很慢怎么办)。
