# 发布检查

[返回首页](../README.md) · [开发与测试](development.md)

## 发布前

1. 核对仓库为 [MrJack351/LanRelay](https://github.com/MrJack351/LanRelay)。使用旧目录的维护者应先检查本地远程地址。
2. 核对 [App.cs](../src/App.cs) 中的程序集版本、[应用清单](../src/app.manifest) 和发布标签。更新首页的版本链接、说明和示例截图。截图请使用虚构局域网地址。
3. 检查提交身份、工作区和将发布的文件。排除个人配置、规则列表、测试截图和生成目录。
4. 确认目标提交已经推送，使用新标签。保留 v1.0.0 的标签和旧附件，以便旧用户下载和运行固定样本校验。

```powershell
git status --short --branch
git remote -v
git log -1 --format=fuller
git ls-files
git rev-parse HEAD
git ls-remote origin refs/heads/main
```

## 构建与校验

从目标提交的干净副本构建。执行[离线、联网和真机测试](development.md#验证)，记录实际覆盖范围。计算最终文件的 SHA-256。任何重新编译或签名都应重新计算校验值。

```powershell
.\build.ps1
.\build.ps1 -Test
python.exe -I -B .\tests\integration.py .\build\ServerTest.exe
powershell.exe -NoProfile -File .\tests\verify-download.ps1
Get-FileHash -Algorithm SHA256 .\build\LanRelay.exe
```

## GitHub Release

- 在目标提交上创建版本草稿。发布说明列出系统要求、升级变化、默认放行方式、已知限制、签名状态和文件校验值。
- 只上传正式版 `LanRelay.exe`。核对草稿附件名称、大小和 SHA-256，再公开发布。
- 用未登录的公开链接下载 EXE，确认哈希与原文件相同。检查首页下载链接、发布标签、最新版本及旧版下载入口。
- 构建脚本默认不附加数字签名。请如实标注，供使用者核对下载来源。
