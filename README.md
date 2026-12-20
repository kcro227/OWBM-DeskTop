# owbm-desktop

OpenWrt 构建管理器（`owbm`）的 Windows 原生桌面客户端，基于 **.NET 11 + Avalonia UI 12 + FluentAvalonia 3** 构建，通过 HTTP REST + WebSocket 与 WSL / Linux 侧 `owbmd` 守护服务协同工作。

## 核心能力

- **混合生命周期与多环境连接**：
  - 本机 WSL Profile 自动探测 `127.0.0.1:27410`，未运行时自动经 `wsl.exe` 后台拉起 `owbmd --managed-by-client` 并免手动读取 `0600` Bearer Token。
  - 支持新增并切换多个 WSL 发行版或远端 Linux 构建机（推荐 SSH 端口转发 `ssh -L 27410:127.0.0.1:27410 user@host`）。
  - 可配置窗口关闭策略：最小化到系统托盘、后台继续跑完编译后关闭 `owbmd`、立即终止编译并退出、或编译中弹窗询问。
- **工作台核心模块**：
  - **工作台概览**：当前源码目标/硬件平台、Git 与 `.config` 脏状态、五阶段就绪指示、实时宿主机 CPU / 内存 / Swap / ZRAM / 磁盘遥测、快捷入口与最近本地归档记录。
  - **源码与平台**：`targets/` 源码目标全生命周期 CRUD / 切换 / 导入导出，OpenWrt 硬件平台搜索筛选、脏配置保护切换与存档载入。
  - **Kconfig 配置工作室**：服务端托管完整 Rust `KconfigEngine` 会话，三栏 Fluent 2 界面（菜单树 | `menuconfig` 语义徽章选项 `-*-`/`-M-`/`(•)` | 符号详情与 `Selected by` 反向依赖一键跳转），支持 `conf --olddefconfig` 规范同步。
  - **五阶段构建 + 流水线与脚本**：源码/Feeds/配置/Download/编译五阶段独立执行与 PreBuild / PostBuild 钩子；自定义脚本编辑器（`targets/<target>/custom/`）与可视化多步骤流水线编排及内置模板。
  - **软件包中心**：自定义包源（`git ls-remote` 非破坏性查更新 / 同步 / 原始 `feeds.config` 编辑）、平台 `packagelist.txt` 可视化与原文双视图 + 缺包检查、源码 `package/custom/` 已安装包过期提示与重装/移除。
  - **客户端本地归档日志与固件产物**：服务端仅用短期临时缓冲，客户端落盘至 `%LocalAppData%\owbm-desktop\logs` 后自动 ACK 清理服务端零残留；支持级别筛选、关键词搜索、错误行跳转、Explorer 定位 `\\wsl.localhost\...` 及一键复制到 Windows 下载目录。
  - **全局底部工作台抽屉**：常驻实时任务日志流（自动滚动 + 错误/警告计数 + 停止按钮）与**多标签交互式 PTY 终端**（WS 二进制流 + 原生 VT100/ANSI 渲染，支持 `vim` / `htop` / `make menuconfig`）。
  - **Windows 直连路由器安全部署向导**：使用 `SSH.NET` + Windows DPAPI 凭据加密直接连接局域网路由器 IP，避开 WSL 代理 fake-ip 干扰；提供机型与 `/tmp` 空间预检、SFTP 进度上传、远端 `sha256sum` 强校验（不符自动删除）、`sysupgrade -T` 干跑验证、二次确认刷机及重启恢复自动探活 + Toast 提醒。

## 快捷键

| 快捷键 | 作用 |
| :--- | :--- |
| `` Ctrl+` `` | 展开 / 折叠底部任务与 PTY 终端抽屉 |
| `Ctrl+Shift+T` | 新建工作区交互式 PTY 终端标签页 |
| `F5` | 刷新当前工作区状态、平台、构建阶段与产物 |
| `/`（Kconfig 页） | 聚焦符号与标题搜索框 |
| `Space`（Kconfig 页） | 按 Kconfig 规则切换选中配置项 |
| `Ctrl+S`（Kconfig 页） | 将当前 `.config` 保存至平台存档 |
| `Ctrl+Shift+C` / `V`（PTY 终端） | 复制当前终端内容 / 粘贴到 PTY |

## 开发、测试与双模式打包

```powershell
# 1. 从 WSL 导出并同步最新 OpenAPI 3.1 与 WS Schema 契约
.\scripts\sync-protocol.ps1

# 2. 编译 Release 解决方案
dotnet build OwbmDesktop.slnx -c Release

# 3. 运行契约与核心单元测试（Microsoft Testing Platform / xUnit v3）
dotnet run --project tests\Owbm.Protocol.Tests\Owbm.Protocol.Tests.csproj -c Release
dotnet run --project tests\Owbm.Core.Tests\Owbm.Core.Tests.csproj -c Release

# 4. 启动桌面客户端
dotnet run --project src\Owbm.Desktop\Owbm.Desktop.csproj -c Release

# 5. 一键打包（同时产出框架依赖轻量版与单文件自包含 .exe）
.\scripts\publish.ps1 -Mode both
```

打包产物位于 `publish\framework-dependent-win-x64\` 与 `publish\self-contained-win-x64\owbm-desktop.exe`。

> **关于 Windows 低完整性目录（Low Mandatory Level）说明**：若本仓库所在父目录曾被沙箱工具标记为 `Low Mandatory Level`，直接在该目录内双击 `.exe` 会被 Windows 自动降权至低完整性级别，导致无法访问 `%TEMP%` 或 WSL（`Wsl/E_ACCESSDENIED`）。你有三种无缝运行方式：
> 1. 直接双击 `publish\framework-dependent-win-x64\启动-owbm工作台.vbs`（无黑框，经 Medium 完整性 `dotnet.exe` 启动）；
> 2. 将 `publish\self-contained-win-x64\owbm-desktop.exe` 复制到桌面或其他普通目录直接双击运行；
> 3. 以管理员身份运行一次 `icacls "<仓库目录>" /setintegritylevel (OI)(CI)Medium` 恢复普通目录完整性后，即可直接双击任意 `owbm-desktop.exe`。
