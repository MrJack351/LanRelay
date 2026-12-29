# 开发与测试

[返回首页](../README.md) · [发布检查](releasing.md)

## 开发环境

在 64 位 Windows 10 或 11 上使用 Windows PowerShell 5.1 和 .NET Framework 4.8。构建调用 `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`。源码需兼容该编译器，无需还原 NuGet 包或安装 .NET SDK。离线集成测试另需 Python 3.10 或以上版本，只使用标准库。

## 构建

在项目根目录打开 PowerShell。

```powershell
.\build.ps1
.\build\LanRelay.exe
```

图标由构建脚本生成，XAML 资源嵌入正式版 EXE。分发时只需 `build\LanRelay.exe`。若编译提示文件被占用，先关闭从构建目录运行的程序再试。

在 VS Code 中打开整个项目，按 **Ctrl+Shift+B** 构建。也可选择「终端 → 运行任务」。

| 任务 | 行为 |
| --- | --- |
| `LanRelay: Build` | 编译正式版 |
| `LanRelay: Run` | 先构建再运行。首次启动默认尝试开启共享 |
| `LanRelay: Build tests` | 编译测试版 GUI 和测试服务器 |
| `LanRelay: Offline tests` | 编译后执行离线集成测试，需要 PATH 中的 `python.exe` |

## 验证

### 离线集成测试

```powershell
.\build.ps1 -Test
python.exe -I -B .\tests\integration.py .\build\ServerTest.exe
```

测试服务器和模拟上游只监听回环地址。覆盖设备绑定、域名与子域匹配、精确 IP、HTTP GET / POST、并发隧道、上游拒绝、策略切换和停止后释放端口。无需外网或真实手机。

### 可选的下载校验

```powershell
.\build.ps1
powershell.exe -NoProfile -File .\tests\verify-download.ps1
```

先开启 Windows 系统 HTTP 代理。脚本通过正式版中的转发代码，从本仓库 v1.0.0 读取旧版 `PadRelay.exe` 作为固定测试样本，核对 SHA-256 和传输量，不运行下载的程序。上游代理不可用、GitHub 网络异常或附件变化均可能导致校验失败。

### 桌面和真机验证

1. 确保在可信的测试网络内。运行程序后选择实际连接的网卡，检查共享地址与端口。
2. 在「全部放行」下测试 `www.google.com` 和 `github.com`。检查客户端浏览器能否访问上游允许的目标，并确认电脑显示设备地址和传输量。
3. 切到「指定放行」，只添加测试域名。确认允许的域名及其子域可访问，列表外目标被拦截。检查最近拦截项和快捷添加功能。
4. 保持两个不同目标的活动连接，收紧规则。确认合规连接保留、被移除的连接断开。
5. 重启后核对模式和列表，再切换网线与 Wi-Fi，重新检测共享地址。结束后还原客户端 Wi-Fi 代理。

仅做本机测试无法确认无线客户端之间是否允许互访。用于排错的截图可能包含真实地址，不要直接提交到仓库。

## 代码结构

| 模块 | 职责 |
| --- | --- |
| [App.cs](../src/App.cs) | WPF 入口、配置、模式切换、连接测试、流量显示 |
| [RulesUI.cs](../src/RulesUI.cs) | 编辑与保存放行列表、添加常用域名和最近拦截项 |
| [Main.xaml](../src/Main.xaml) · [Rules.xaml](../src/Rules.xaml) · [Help.xaml](../src/Help.xaml) | 主界面、放行列表和使用说明 |
| [NetworkInfo.cs](../src/NetworkInfo.cs) | 识别网卡、判断子网、检测上游代理 |
| [AccessPolicy.cs](../src/AccessPolicy.cs) | 解析、规范化和匹配目标域名及 IP |
| [Relay.cs](../src/Relay.cs) | 绑定来源、检查目标、转发 HTTP 与 CONNECT、清理连接 |
| [Icon.cs](../src/Icon.cs) · [app.manifest](../src/app.manifest) | 生成应用图标、声明版本和运行权限 |
| [build.ps1](../build.ps1) · [tests](../tests/) | 构建脚本和测试工具 |

修改转发策略时，请同步更新边界测试及[使用说明](usage.md)。
