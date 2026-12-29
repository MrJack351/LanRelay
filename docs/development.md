# 开发与测试

[返回首页](../README.md) · [使用说明](usage.md) · [发布检查](releasing.md)

## 构建

使用 Windows 10 / 11 x64、Windows PowerShell 5.1 和 .NET Framework 4.8。脚本调用 `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`，源码需兼容 C# 5。无需另装 .NET SDK 或 NuGet 客户端。集成测试另需 Python 3.10 或更高版本，只使用标准库。

在项目根目录运行以下命令。首次构建需连接 GitHub 和 NuGet。若提示文件被占用，先从托盘退出正在运行的构建版本。

```powershell
.\build.ps1
.\build\LanRelay.exe
```

[构建脚本](../build.ps1) 将图标、XAML、引擎压缩包、二维码组件和许可文本打包到 `build\LanRelay.exe`，分发时只需要这一个文件。依赖缓存在 `build\deps`，脚本会检查 SHA-256。缓存有效时可离线构建。

| 依赖 | 来源与用途 | 校验和许可 |
| --- | --- | --- |
| GOST 3.3.3 Windows amd64 | [上游发布](https://github.com/go-gost/gost/releases/tag/v3.3.3)，通过 HTTP 代理建立转发链 | [下载脚本](../deps/gost.ps1) 校验 ZIP，[GostCore.cs](../src/GostCore.cs) 校验 EXE，[MIT 许可](../deps/GOST.LICENSE.txt) |
| QRCoder 1.7.0 | [NuGet 包](https://www.nuget.org/packages/QRCoder/1.7.0)，通过内嵌程序集在本机生成二维码 | [下载脚本](../deps/qr.ps1) 校验包和 DLL，[MIT 许可](../deps/QRCoder.LICENSE.txt) |
| ZXing.Net 0.16.11 | [NuGet 包](https://www.nuget.org/packages/ZXing.Net/0.16.11)，可选的独立解码器 | 仅供 [extras.ps1](../tests/extras.ps1) 的 `-Decode` 测试使用，校验包哈希，不随应用分发 |

在 VS Code 中打开整个项目，按 **Ctrl+Shift+B** 构建，或在「终端 → 运行任务」选择 `LanRelay: Build`、`LanRelay: Run`、`LanRelay: Build tests`、`LanRelay: Offline tests`。运行应用默认尝试共享，调试时请选择可信网络。

## 转发流程

```text
手机或其他客户端（HTTP 代理 / SOCKS5 TCP CONNECT）
    ↓ 同一 IPv4 子网，连接电脑的共享端口
LanRelay（C# 协议解析、认证、设备权限、目标规则、流量与记录）
    ↓ HTTP / CONNECT，127.0.0.1 的临时端口
GOST 3.3.3
    ↓ HTTP 代理
Windows 系统代理或手动指定的上游 → 由上游决定如何处理目标
```

- [NetworkInfo.cs](../src/NetworkInfo.cs) 选择私有 IPv4 网卡、检查来源子网并读取 Windows HTTP 代理设置。
- [Relay.cs](../src/Relay.cs) 处理 HTTP Basic 与 SOCKS5 用户名密码认证、设备绑定、转发和统计。[AccessPolicy.cs](../src/AccessPolicy.cs) 规范化目标域名与 IP。禁用设备优先，设备独立策略覆盖默认策略。收紧策略时重新检查活动连接。
- [GostCore.cs](../src/GostCore.cs) 将引擎解压到 `%LOCALAPPDATA%\LanRelay\engine\3.3.3-x64\gost.exe`。每次启动前验证哈希。子进程通过 Windows 作业对象随应用退出，配置通过启动参数传入。停止共享后释放子进程。
- [App.cs](../src/App.cs) 和 [Main.xaml](../src/Main.xaml) 管理 WPF 主窗口、共享状态和连接测试。[RulesUI.cs](../src/RulesUI.cs) 负责放行列表。[Extras.cs](../src/Extras.cs) 生成不含凭据的二维码，并校验 GitHub 最新正式版信息。
- [Preferences.cs](../src/Preferences.cs) 将设置存入 `%LOCALAPPDATA%\LanRelay\preferences-v2.json`。首次迁移兼容 `options.txt` 和 `rules.txt`，密码由当前用户的 Windows DPAPI 保护。测试和截图均应使用虚构地址与专用测试凭据。

## 验证

### 本机集成测试

```powershell
.\build.ps1 -Test
python.exe -I -B .\tests\integration.py .\build\ServerTest.exe
```

测试编译生成 `Preview.exe` 和 `ServerTest.exe`。集成测试仅使用回环地址和模拟上游，覆盖单设备绑定、指定 IP、多设备并发、HTTP 与 SOCKS5 认证、规则切换、禁用、统计、记录脱敏和停止后释放端口。

随后用相同入口单独运行 GOST 链路测试。它会启动随应用打包的引擎，将 HTTP CONNECT、SOCKS5 隧道、GET 和二进制 POST 请求转发给模拟上游。两组测试应分别执行。

```powershell
$env:LANRELAY_TEST_GOST = '1'
try {
    python.exe -I -B .\tests\integration.py .\build\ServerTest.exe
    if ($LASTEXITCODE -ne 0) { throw 'GOST integration tests failed.' }
} finally {
    Remove-Item Env:\LANRELAY_TEST_GOST -ErrorAction SilentlyContinue
}
```

### 二维码与更新检查

```powershell
.\tests\extras.ps1
.\tests\extras.ps1 -Decode -Online
```

第一条命令检查内嵌资源、地址和端口输入、二维码生成、正式版版本比较与无效发布信息。第二条命令增加两项独立检查，两个开关也可以单独使用。

- `-Decode` 首次使用时下载并校验 ZXing.Net，解码三组二维码并逐字比对 HTTP 与 SOCKS5 地址。检查二维码中不含任何凭据。
- `-Online` 实际请求[本项目最新发布接口](https://api.github.com/repos/MrJack351/LanRelay/releases/latest)。更新模块使用系统代理，禁止自动重定向，超时设为 12 秒。它检查发布页地址、正式版标记和 `vX.Y.Z` 格式，只将比当前程序集更新的版本交给界面提示。

### 下载校验

```powershell
.\build.ps1
powershell.exe -NoProfile -File .\tests\verify-download.ps1
```

该项需要可用的 Windows 系统 HTTP 代理和 GitHub 网络访问。脚本通过正式版转发代码下载 v1.0.0 的 `PadRelay.exe` 作为固定样本，核对 SHA-256 与传输量，不运行样本。

### 桌面和真机验证

可以先执行桌面回归测试。程序仅监听回环地址，使用临时配置，通过当前系统代理检查 Google 和 GitHub 的 HTTPS 连接，并生成含模拟设备与示例数据的界面截图。

```powershell
.\build.ps1 -Test
.\build\Preview.exe .\build\lanrelay.png .\build\settings.png .\build\help.png .\build\rules.png .\build\devices.png .\build\logs.png .\build\english.png
```

1. 在干净配置与旧版配置下各启动一次。检查默认单设备、设置迁移、中英文切换、最小化到托盘与关闭退出。
2. 检查二维码地址与网卡一致。用手机浏览器测试 HTTP 代理，再用支持 SOCKS5 的客户端测试同一端口。确认认证成功、失败时的表现及访问记录。
3. 启用多设备，让一台设备继承默认列表，另一台使用独立放行规则。收紧默认范围、禁用设备，检查哪些隧道断开，核对上下行统计。
4. 清空记录应保留本次累计流量。停止共享后检查记录清空、监听端口释放及 GOST 进程退出。
5. 测试手动检查更新和自动检查开关。检查连接失败时应用仍可正常使用。结束后还原客户端代理。

回环测试无法验证实际路由器的隔离策略、防火墙和手机应用对代理的支持。记录已执行的测试及尚未覆盖的场景。
