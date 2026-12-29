# 开发与测试

[返回首页](../README.md) · [发布检查](releasing.md)

## 环境

- 使用 64 位 Windows 10 或 Windows 11，安装 .NET Framework 4.8 和 Windows PowerShell 5.1。
- 构建脚本调用 `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`。代码使用该编译器支持的 C# 语法。无需还原 NuGet 包。
- 离线集成测试使用 Python 3.10 或以上版本的标准库。正式版运行和编译不依赖 Python。

## 在 VS Code 中操作

打开项目根目录而非单独的源文件。按 **Ctrl+Shift+B** 构建正式版。也可以从「终端 → 运行任务」选择以下任务。

| 任务 | 行为 |
| --- | --- |
| `PadRelay: Build` | 生成 `build\PadRelay.exe` |
| `PadRelay: Run` | 先构建再运行。使用当前用户配置，首次运行会尝试开启共享 |
| `PadRelay: Build tests` | 编译测试版 GUI 与测试服务器，不执行测试 |
| `PadRelay: Offline tests` | 编译测试程序并在回环地址执行集成测试，需要 PATH 中的 `python.exe` |

如提示输出文件正在使用，请先关闭从 `build` 运行的 PadRelay。项目使用 PowerShell 脚本编译，无需在 VS Code 中选择解决方案。

## 命令行构建

在仓库根目录执行下列命令。图标由 `src\Icon.cs` 生成，两个 XAML 文件作为资源嵌入可执行文件，因此分发时只需正式版 EXE。

```powershell
.\build.ps1
.\build\PadRelay.exe
```

## 验证

### 离线集成测试

```powershell
.\build.ps1 -Test
python.exe -I -B .\tests\integration.py .\build\ServerTest.exe
```

测试服务器和模拟上游只监听 `127.0.0.1` 的临时端口，不依赖网卡、Clash、真实平板或外网。测试覆盖空 TCP 探测、拒绝非 CONNECT 请求及非许可域名或端口、四路并发二进制传输、停止时断开现存连接和释放端口。该测试不能替代真实局域网下的平板接入验证。

### 可选的联网下载校验

```powershell
.\build.ps1
powershell.exe -NoProfile -File .\tests\verify-download.ps1
```

请先配置可用的 Windows 系统 HTTP 代理。脚本将正式版程序集加载到独立进程，只在回环地址监听，经过电脑代理从上游 v1.0.0 下载小型发布清单 `prebuilt-manifest.json`，核对 SHA-256 和转发字节数。网络错误、代理未启用或上游附件变更均可能使测试失败。

### 可选的桌面冒烟测试

```powershell
.\build.ps1 -Test
.\build\Preview.exe .\build\running.png .\build\stopped.png .\build\help.png
```

需要可用的桌面、私有网络、系统代理和空闲的 18080 端口。此测试会短时在局域网开启真实共享、验证更新域名的 TLS 连接、检查停止重开及非法设置，并渲染界面。输出图片可能包含本机网卡和地址，不要直接提交。

### 真机验收

1. 在同一可信网络内分别测试电脑使用有线和 Wi-Fi 两种情况。
2. 检查程序选中真实网卡。点「测试连接」后，平板不应被本机自测占用。
3. 填写平板端代理，检查更新。确认平板地址正确，下载时计数增加。
4. 等下载完成后停止共享，确认再次开启仍可连接。测试网络切换后重新检测和变更端口的操作。

## 代码结构

| 文件 | 职责 |
| --- | --- |
| [src/App.cs](../src/App.cs) | WPF 入口、设置、网络变化、连接测试和流量显示 |
| [src/Main.xaml](../src/Main.xaml) · [src/Help.xaml](../src/Help.xaml) | 主界面和操作说明 |
| [src/NetworkInfo.cs](../src/NetworkInfo.cs) | 筛选网卡、判断同网段、读取和解析系统代理 |
| [src/Relay.cs](../src/Relay.cs) | 限制来源与目标，建立上游 CONNECT 隧道，双向传输和回收空闲连接 |
| [src/Icon.cs](../src/Icon.cs) · [src/app.manifest](../src/app.manifest) | 构建时生成应用图标、声明权限及 DPI 设置 |
| [build.ps1](../build.ps1) | 编译正式版及测试程序 |
| [tests](../tests/) | 离线集成测试与联网下载校验 |

新增更新域名时，请同时检查目标匹配的边界、拒绝相似后缀的测试、桌面连接测试和[网络边界说明](usage.md#网络边界)。
