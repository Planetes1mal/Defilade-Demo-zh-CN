# 构建 Windows 安装包

在 64 位 Windows 上安装 Python 3.12 和 PowerShell 7。构建脚本使用 64 位 .NET Framework 4.x 随附的 C# 编译器和 WPF 程序集。在仓库根目录运行下列命令。

```powershell
pwsh -NoProfile -File ./scripts/Build-Release.ps1
```

首次构建会从 GitHub 下载固定版本的社区组件，从 PyPI 下载 polib 1.2.0。脚本将依赖存入本仓库的 `tools/`，并核对 SHA-256。后续构建可使用已校验的缓存。游戏安装目录不参与构建。

`build/release/` 中的三个文件用于同一个正式发行版。

| 文件 | 用途 |
| --- | --- |
| `Defilade-Demo-ZH.exe` | 玩家双击安装。已内置完整补丁。 |
| `payload.zip` | 供现有安装器下载并更新译表、字体和运行组件。保留文件原名。 |
| `SHA256SUMS.txt` | 核对本次构建的安装器和更新包。 |

发布前，核对 `build/catalog-report.json` 中的补丁版本和译文统计，并在游戏副本中验证安装与更新。创建正式发行版时，标签用 `v` 加补丁版本号，例如 `v0.2.2`。粘贴对应的中文发布说明，并上传同一次构建生成的三个附件。安装器读取最新正式发行版，跳过草稿和预发行版。

从 0.2.2 的重发版起，安装器使用本仓库 Releases 提供的附件大小和 SHA-256 来校验完整更新。新增模块放在 `defilade_zh/` 内，用小写英文字母、数字、下划线或连字符命名。新增文件支持 `.gd`、`.json`、`.cfg`、`.dat`、`.txt`、`.ttf` 和 `.otf`。每包最多 64 个补丁文件。其他仓库提供的更新仍须与安装器内置组件匹配。

GitHub Actions 的 **构建 Windows 安装包** 工作流可手动运行。它只生成构建产物。发布权限由仓库维护者单独掌握。

本地构建后，运行 `pwsh -NoProfile -File ./installer/test/TestFeed.ps1` 可复查下载和校验。测试用模拟的 GitHub 响应传送本次构建的 ZIP，验证附件重定向、散列值和版本号。正式发布后，加上 `-MetadataRepository Planetes1mal/Defilade-Demo-zh-CN` 可查询线上发行信息。
