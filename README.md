# Claude Guard v4.0.0

原生 Windows WPF（**.NET 8 / C# 12**）打造的 **动态出口 IP 纯净 AI 环境与 Claude 安全启动器**，采用最小权限双进程架构（`asInvoker` UI + `requireAdministrator` 命名管道提权服务 `ClaudeGuard.Elevator`），内置独立 Mihomo 内核管理、18 项实时环境体检、动态地区指纹引擎与防火墙断网锁。

## 核心特性

- **三模式自适应内核接管**：
  1. **内置 `ClaudeGuardTUN` 单跳模式**：导入 Clash YAML / Base64 / 节点链接，或自动发现并导入 Clash Verge / Mihomo Party / Clash Nyanpasu / FlClash / CFW 订阅。
  2. **零订阅上游代理链模式**：无订阅时自动探测本地第三方代理端口（`7897 / 7890 / 10808 / 10809 / 2080 / 1080`），用内置 `ClaudeGuardTUN` 建立防回环透明接管。
  3. **外挂 TUN 增强模式**：直接在第三方 TUN 之上叠加 Windows 防火墙断网锁、SMHNR 禁用、IPv6 防泄露与动态地区环境对齐。
- **动态出口 IP 环境引擎**：根据当前真实出口 IP（美/日/英/新/加/德/法/澳/韩等所有 Claude 支持地区）自动解析并同步 Windows 时区、区域格式、隔离浏览器画像（`Preferences` / `Local State`）、Claude 客户端语言与终端环境变量（`TZ` / `LANG`）。
- **18 项实时环境体检 & 启动门禁**：并行实测多源出口一致性、IP 信誉/ASN、DNS 零泄露、WebRTC/STUN、TLS/CF 链路、Claude 边缘风控头、时区/地区、IPv6、零代理特征透传、防火墙断网锁与基线漂移；支持一键智能修复。
- **无痛兼容 Clash Verge 服务模式**：还原时将 `clash_verge_service` 恢复为纯空闲待命（`core_should_be_running: false`，不偷跑后台代理进程、不占 `7897` 端口），下次手动打开 Clash Verge 直接以正常服务模式启动，无需手动重启服务。
- **多账号槽位隔离（A–D）**：支持 Claude 桌面端、独立隔离 Chrome 网页版与 Claude Code CLI 的数据与指纹隔离切换。
- **自包含单文件安装程序**：通过 Inno Setup 打包为免 `.NET 8` 运行时依赖的单文件安装包，支持任意自定义安装路径。

## 工程结构

```text
ClaudeGuard.sln
├── src/
│   ├── ClaudeGuard.Core/       # 核心引擎（零 WPF 依赖）
│   ├── ClaudeGuard.Elevator/   # 命名管道提权守护进程（防火墙/网卡/服务/内核）
│   └── ClaudeGuard.App/        # .NET 8 WPF MVVM 界面
├── tests/
│   └── ClaudeGuard.Core.Tests/ # xUnit 单元与对抗测试（44 项）
├── installer/
│   └── ClaudeGuard.iss         # Inno Setup 打包脚本
└── tools/
    └── Build-Installer.ps1     # 一键测试 + 自包含发布 + 打包脚本
```

## 编译与打包

需安装 **.NET 8 SDK**（如需生成一键安装程序另需安装 **Inno Setup 6/7**）：

```powershell
# 运行全部单元测试
dotnet test ClaudeGuard.sln -c Release

# 一键编译自包含免依赖安装包 -> dist\installer\ClaudeGuard-Setup-4.0.0.exe
powershell -ExecutionPolicy Bypass -File .\tools\Build-Installer.ps1
```

> 注：`core/`、`data/`、`dist/`、本地日志与敏感凭据均已通过 `.gitignore` 排除，控制器密钥与系统快照均采用 Windows DPAPI 本机随机加密保护，仓库不包含任何个人订阅、IP 或账号数据。
