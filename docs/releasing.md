# 发布检查

[返回首页](../README.md) · [开发与测试](development.md)

## 确定发布内容

1. 核对远程仓库为 [MrJack351/LanRelay](https://github.com/MrJack351/LanRelay)。检查目标提交、提交身份和待发布文件。排除个人设置、设备地址、真实访问记录、凭据、测试截图、依赖缓存和构建目录。
2. 对齐 [App.cs](../src/App.cs) 中的程序集版本、[应用清单](../src/app.manifest)、[主界面](../src/Main.xaml)、[首页](../README.md) 下载链接和发布标签。例如 `1.2.0.0` 对应 `v1.2.0`。检查更新依赖严格的 `vX.Y.Z` 格式和本仓库的正式发布页。
3. 核对 GOST 与 QRCoder 的版本、固定哈希和 MIT 许可。若升级引擎，同时核对 [gost.ps1](../deps/gost.ps1)、[GostCore.cs](../src/GostCore.cs) 中 EXE 的校验值、构建资源名及文档中的引擎目录。
4. 使用虚构地址更新 `docs/lanrelay.png` 和 `docs/rules.png`。放大检查二维码，确认解码结果只有示例代理地址。保留 v1.0.0 与 v1.1.0 的标签和附件。下载校验仍使用旧版 `PadRelay.exe`。

```powershell
git status --short --branch
git remote -v
git log -1 --format=fuller
git ls-files
git rev-parse HEAD
git ls-remote origin refs/heads/main
```

确认待发布提交已经推送，创建新标签前核实同名标签尚未使用。

## 构建并验证

在目标提交的干净副本中构建，使用 Windows x64 和 .NET Framework 4.8。准备 Python 3.10 以上版本及可访问 GitHub 的 Windows HTTP 代理。每一步失败都应先处理原因，再继续发布。

```powershell
.\build.ps1
.\build.ps1 -Test
python.exe -I -B .\tests\integration.py .\build\ServerTest.exe
if ($LASTEXITCODE -ne 0) { throw 'Relay tests failed.' }

$env:LANRELAY_TEST_GOST = '1'
try {
    python.exe -I -B .\tests\integration.py .\build\ServerTest.exe
    if ($LASTEXITCODE -ne 0) { throw 'GOST tests failed.' }
} finally {
    Remove-Item Env:\LANRELAY_TEST_GOST -ErrorAction SilentlyContinue
}

.\tests\extras.ps1 -Decode -Online
powershell.exe -NoProfile -File .\tests\verify-download.ps1
if ($LASTEXITCODE -ne 0) { throw 'Download verification failed.' }
Get-FileHash -Algorithm SHA256 .\build\LanRelay.exe
```

按[桌面和真机验证](development.md#桌面和真机验证)检查实际使用场景。记录测试覆盖范围，不把本机模拟测试视为真机验证。构建脚本默认不附加数字签名。若签名或重新编译，请用最终文件复核测试并重新计算 SHA-256。

## 发布 GitHub Release

1. 在目标提交上创建新版本草稿。写明 Windows x64 与 .NET Framework 4.8 要求、升级行为、功能限制、签名状态、文件大小和 SHA-256。提醒用户在可信局域网共享，认证凭据明文传输，旧版升级前先退出程序。
2. 上传正式版 `build\LanRelay.exe`。无需上传单独的引擎、DLL、调试版或测试服务器。核对草稿附件名称、大小和 SHA-256。
3. 发布正式版并将其设为最新版本。确认[最新发布接口](https://api.github.com/repos/MrJack351/LanRelay/releases/latest)返回正确的 `tag_name` 与 `html_url`，且 `draft` 与 `prerelease` 均为 `false`。
4. 从首页公开下载链接重新获取 EXE，在独立目录校验 SHA-256，确保与上传文件一致。检查首页图片、使用说明、版本页和旧版下载入口。
