# owbm-desktop

> OpenWrt 构建管理器（`owbm`）的 **Windows 原生桌面客户端**，采用 **VS Code 经典双栏 IDE 架构**，基于 **.NET 11 + Avalonia UI 12 + FluentAvalonia 3** 构建，通过 HTTP REST + WebSocket 与 WSL / Linux 服务端 `owbmd` 协同工作。

[![Release](https://img.shields.io/github/v/release/kcro227/OWBM-DeaskTop?style=flat-square&color=3B82F6)](https://github.com/kcro227/OWBM-DeaskTop/releases)
[![Server Repo](https://img.shields.io/badge/Server-OpenWRT--BuildManger-22C55E?style=flat-square)](https://github.com/kcro227/OpenWRT-BuildManger)
[![.NET](https://img.shields.io/badge/.NET-11.0-512BD4?style=flat-square)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6?style=flat-square)]()

- **配套 WSL / Linux 服务端仓库**：[kcro227/OpenWRT-BuildManger](https://github.com/kcro227/OpenWRT-BuildManger)（分支 `rust`，提供 `owbmd` 守护服务与 `owbm` 终端 CLI）
- **预编译下载**：前往 [Releases](https://github.com/kcro227/OWBM-DeaskTop/releases) 获取最新 Windows 安装包或单文件独立版 `.exe`

---

## 核心特性

### 1. VS Code 经典双栏工作台体验
- **现代极客双主题**：默认「碳黑深灰 + 冰川蓝」暗色主题与配套浅色主题，一键切换，全控件单层渲染无闪烁。
- **38px 一体化自定义标题栏**：集成 Profile 切换、环境胶囊（点击打开 110+ OpenWrt 硬件平台管理弹窗）、居中 `Ctrl+K` 全局命令面板触发栏与快速编译/停止按钮。
- **48px 固定活动栏（Activity Bar）+ 可拖动/可折叠主侧边栏**：
  - 点击未选中活动图标自动切换工作区并展开侧栏；**再次点击当前已激活图标**平滑折叠/展开主侧栏（也可 `Ctrl+B` 切换）。
  - 4px 隐形边缘拖动热区（悬停/拖动亮起冰川蓝指示线），支持实时无滞后调宽、拖窄自动吸附折叠、双击还原默认，各页面侧栏与面板宽度自动持久化。
- **持久化 26px 底部状态栏**：实时显示连接状态、当前任务与错误/警告计数、Kconfig 后台解析状态、WSL 宿主机 CPU/RAM/Disk 遥测及主题开关。

### 2. Kconfig 配置工作室（VS Code 文件树风格）
- **VS Code 文件资源管理器样式目录树**：连续 1px 竖向缩进参考线、无底框旋转箭头、开合文件夹与配置文件图标、单击文件夹行即展开/折叠、一键全部折叠。
- **结构化配置列表**：自动去除 OpenWrt `menuconfig` 冗长的 `......` 点引导符并拆分为清晰标题与说明；语义三态胶囊开关（`内置 *` / `模块 M` / `关闭` / `锁定`）、280ms 防抖实时搜索、支持全部/已启用/已修改筛选及一键复制 `CONFIG_XXX`。
- **依赖检查器与后台自动重解析**：右侧展示 `DEPENDS ON` / `SELECTS` / `REV SELECTS` 可点击跳转标签；**切换硬件平台、源码目标、载入存档或执行 Feeds / defconfig 后自动在后台队列重解析 Kconfig**，防止切平台后看到过期配置。

### 3. 全屏实时任务输出 & 多标签 WSL PTY 终端
- **拟真终端日志渲染**：内置 ANSI SGR 真彩色解析器（16/256/24-bit 色彩与 `\r` 覆盖）与默认开启的长行自动换行开关、关键词搜索高亮、错误/警告统计与字体缩放。
- **多标签交互式 WSL PTY**：WebSocket 二进制流 + 原生 VT100 终端仿真器，支持新建工作区/源码目录终端，流畅运行 `vim` / `htop` / `make menuconfig`。
- **服务端零残留本地日志归档**：实时流式写入本地日志目录（默认 `<程序安装目录>\config\logs\`，可自定义）后自动通知 `owbmd` 清理临时缓冲，支持历史日志级别过滤、关键词高亮与一键跳至下一错误行。

### 4. 五阶段构建、扩展包源与流水线自动化
- **五阶段可视化工作台**：源码初始化/更新 → Feeds 拉取安装 → `make defconfig` → `make download` → 全核/单核排错编译，支持构建前后自动触发 PreBuild / PostBuild 钩子。
- **扩展与自动化中心**：统一 5 视图管理自定义包源（`feeds.config` 查更新/同步/原文编辑）、可视化+原文双栏 `packagelist.txt` 缺包检查、源码已安装自定义包更新与重装、可视化多步骤流水线编排与自定义脚本编辑器。

### 5. Windows 直连路由器安全部署向导
- **直连局域网 IP + Windows DPAPI 加密**：凭据仅经本地 DPAPI 加密存储，绝不传入 WSL，规避 WSL 代理 / fake-ip DNS 干扰。
- **Dropbear 全兼容三层自动回退上传**：默认「自动适配」模式按 **SFTP → SCP → 通用 SSH 管道（`cat > /tmp/...`）** 自动回退，无需在 OpenWrt / ImmortalWrt 额外安装 `openssh-sftp-server`；同时支持手动指定传输方式。
- **多层防误刷安全护栏**：上线前机型与 `/tmp` 剩余空间预检、上传后远端严格 `sha256sum` 校验（不符自动删除远端文件）、切换待部署固件自动失效旧校验状态、支持 `sysupgrade -T` 干跑验证、正式刷机强制二次弹窗确认及重启后自动探活与 Windows Toast 通知。

### 6. 便携配置目录与混合生命周期管理
- **便携式默认配置目录 + 自定义路径**：配置文件与默认日志归档默认保存在**程序安装目录的 `config\` 文件夹**（便携即拷贝即走；安装目录只读时自动回退至 `%LocalAppData%\owbm-desktop`），亦可在「系统设置 → 配置文件夹」中随时自定义路径并一键迁移，无需重启。
- 本机 WSL 模式打开客户端自动探测 `127.0.0.1:27410`，未运行时静默拉起 `owbmd --managed-by-client` 并自动读取 `0600` Bearer Token。
- 支持新增并管理多个 WSL 发行版或远端 Linux 构建机（推荐 `ssh -L 27410:127.0.0.1:27410 user@host`）。
- 可选 4 种关闭窗口策略：最小化到系统托盘、后台跑完编译后关闭 `owbmd`、立即终止编译并退出、编译中弹窗询问。

---

## 快速开始

### 1. 准备 WSL / Linux 服务端

请先按 [kcro227/OpenWRT-BuildManger](https://github.com/kcro227/OpenWRT-BuildManger) 说明编译安装服务端 `owbm` 与 `owbmd`：

```bash
cd /home/ikun/openwrt
bash scripts/build.sh release
```

### 2. 获取并运行 Windows 客户端

前往 [Releases](https://github.com/kcro227/OWBM-DeaskTop/releases) 下载：
- **单文件独立版**（推荐）：`owbm-desktop-vX.Y.Z-win-x64-standalone.exe`（内置 .NET 运行时，解压/复制到任意普通目录即可双击运行）
- **轻量框架依赖版**：`owbm-desktop-vX.Y.Z-win-x64-framework-dependent.zip`（需本机已安装 .NET 11 Desktop Runtime）

首次启动后，如需修改默认 WSL 发行版名（默认 `openwrt`）或工作区路径（默认 `/home/ikun/openwrt`），可在左侧最下方「系统设置」中调整并保存。

---

## 常用快捷键

| 快捷键 | 功能 |
| :--- | :--- |
| `Ctrl+K` / `Ctrl+Shift+P` | 打开全局命令面板（跳转页面、切平台、执行构建） |
| `Ctrl+E` | 打开源码目标与 110+ 硬件平台管理弹窗 |
| `Ctrl+B` | 折叠 / 展开主侧边栏（也可再次点击当前活动栏图标） |
| `Ctrl+1` ~ `Ctrl+6`、`Ctrl+,` | 快速切换 6 大工作区与系统设置 |
| `` Ctrl+` `` | 直达「终端与输出 → 实时任务输出」 |
| `Ctrl+Shift+T` | 新建工作区交互式 WSL PTY 终端 |
| `Ctrl+=` / `Ctrl+-` / `Ctrl+0` | 缩放当前页面（Kconfig / 日志 / 终端）字号 |
| `F5` | 刷新当前工作区状态、平台、阶段与产物 |
| `/`、`Space`、`Ctrl+S`（Kconfig） | 聚焦搜索框 / 切换选中项三态 / 保存平台配置存档 |
| `Ctrl+Shift+C` / `V`（PTY 终端） | 复制终端内容 / 粘贴到 PTY |

---

## 从源码构建、测试与打包

环境要求：Windows 10/11 x64 + [.NET 11 SDK](https://dotnet.microsoft.com/download)。

```powershell
# 1. （可选）从 WSL 服务端同步最新 OpenAPI 3.1 与 WebSocket Schema 契约
.\scripts\sync-protocol.ps1

# 2. 编译 Release 解决方案
dotnet build OwbmDesktop.slnx -c Release

# 3. 运行契约与核心单元测试（Microsoft Testing Platform / xUnit v3）
dotnet exec tests\Owbm.Protocol.Tests\bin\Release\net11.0\Owbm.Protocol.Tests.dll
dotnet exec tests\Owbm.Core.Tests\bin\Release\net11.0\Owbm.Core.Tests.dll

# 4. 启动桌面客户端
dotnet run --project src\Owbm.Desktop\Owbm.Desktop.csproj -c Release

# 5. 一键打包（同时产出框架依赖轻量版与单文件自包含 .exe）
.\scripts\publish.ps1 -Mode both
```

打包产物位于：
- `publish\self-contained-win-x64\owbm-desktop.exe`（单文件独立版，内置应用图标）
- `publish\framework-dependent-win-x64\`（框架依赖版 + `启动-owbm工作台.vbs` 无黑框启动器）

> **关于 Windows 低完整性目录（Low Mandatory Level）提示**：若代码所在目录曾被沙箱工具标记为 `Low Mandatory Level`，在该目录内直接双击 `.exe` 会被 Windows 降权导致无法访问 WSL（`Wsl/E_ACCESSDENIED`）。请将 `owbm-desktop.exe` 复制到普通目录（如桌面 / `C:\Tools`）运行，或直接双击 `启动-owbm工作台.vbs`，亦可以管理员身份执行一次：
> ```powershell
> icacls "<仓库目录>" /setintegritylevel (OI)(CI)Medium
> ```

---

## 项目结构

```text
owbm-desktop/
├── protocol/                  # 从服务端同步的 OpenAPI 3.1 & WS Event Schema
├── scripts/                   # 协议同步与双模式打包脚本 (sync-protocol.ps1 / publish.ps1)
├── src/
│   ├── Owbm.Protocol/         # 强类型 REST/WS DTO 与 OwbmApiClient
│   ├── Owbm.Core/             # WSL 自动拉起、本地日志归档、DPAPI 凭据、VT100 仿真、多协议路由器部署
│   └── Owbm.Desktop/          # Avalonia UI 12 + FluentAvalonia 3 桌面端（Views / ViewModels / Controls / Themes / Assets）
└── tests/                     # 协议契约与核心服务单元测试
```
