# 发布检查

[返回首页](../README.md) · [开发与测试](development.md)

## 首次推送到 GitHub

以下操作适用于已有本地提交、准备推送到**空仓库**的情况。建仓时选择正确的个人账号或组织及可见性，不要在远端初始化 README 等文件。

1. 在 VS Code 的终端检查工作区、提交身份、将发布的文件和已有远端。Git 提交会包含作者名和邮箱，如需隐藏个人邮箱，请先使用本人 GitHub 账户提供的 noreply 地址。
2. 如果尚无 `origin`，将下方示例 URL 替换为自己的仓库地址再执行。已存在 `origin` 时请先核对目标，跳过添加远端的命令。
3. 推送后对比本地与远端的主分支提交。若远端已有不同历史，请先检查差异，不要强制覆盖。

```powershell
git status --short --branch
git log -1 --format=fuller
git ls-files
git remote -v
```

```powershell
git remote add origin https://github.com/OWNER/PadRelay.git
git push -u origin main
git rev-parse HEAD
git ls-remote origin refs/heads/main
```

也可在 VS Code 的「源代码管理」中选择「发布分支」，使用 GitHub 登录并选择仓库可见性。不要将访问令牌写入远端地址或源文件。

## 发布可执行文件

- 核对 [App.cs](../src/App.cs) 的程序集版本、[应用清单](../src/app.manifest) 及发布标签。PadRelay 的版本独立于平板安装器版本。
- 从干净工作区构建，按[开发文档](development.md#验证)执行测试，确认主界面、停止共享和重开正常。
- 将 `build\PadRelay.exe` 作为 GitHub Release 附件，发布说明写明支持系统、测试范围和下方命令生成的 SHA-256。测试程序和构建目录不需提交到 Git。
- 确认有权分发仓库内容并决定适用许可。不要附带设备日志、平板镜像、安装器、个人配置或含真实 IP 的截图。

```powershell
.\build.ps1
Get-FileHash -Algorithm SHA256 .\build\PadRelay.exe
git status --short
```

构建脚本不会给 EXE 添加数字签名。SHA-256 对应本次实际分发的文件，每次构建后应重新计算。
