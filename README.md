# Claude Guard

原生 Windows WPF（.NET Framework 4.8）打造的 **美区纯净 AI 环境与 Claude 安全启动器**，采用苹果浅色界面设计，内置独立 Mihomo 内核管理、全并行环境审计与实时流量守护。

## 主要功能

- **内置独立 Mihomo VPN**：支持导入 Clash YAML / Base64 / 节点分享链接，内置规则校验与 TUN 零泄露接管。
- **18 项环境体检**：并行检测出口一致性、IP 信誉/ASN、DNS 零泄露、WebRTC/STUN、TLS/CF 链路、Claude 边缘风控头（`region_unavailable` / `cf-mitigated`）、系统时区/地区、IPv6、零代理特征透传与版本指纹面。
- **启动前 8 项实时门禁 & 基线锁**：每次启动前实时复核网络与上次锁定基线，异常或出口漂移自动拦截提示。
- **零代理特征透明启动**：适配 Claude Desktop `19.x`（Electron 45），启动时剥离代理环境变量并以 `--lang=en-US` 运行，底层由 L3 TUN 全程接管。
- **后台流量哨兵 & 断网急停**：实时审计 Claude 活跃连接，断线或检测到直连泄露时自动保护。
- **多账号槽位隔离（A–D）**：支持 Claude 桌面端、独立隔离 Chrome 网页版与 Claude Code CLI 快照切换。

## 快速使用 / 编译

可直接下载根目录的 **`ClaudeSwitcher.exe`** 双击运行（单文件开箱即用，无需手动摆放任何依赖目录）：

1. 首次以管理员身份打开 `ClaudeSwitcher.exe`，程序会自动下载并配置最新 [Mihomo](https://github.com/MetaCubeX/mihomo) 内核、GeoIP/GeoSite 地理库与 2026 全 AI/CN `.mrs` 规则集（内置直连 + 国内镜像源自动回退）。
2. 在「订阅与规则」页粘贴你的订阅链接（Clash YAML / Base64 / 节点链接）或导入本地 YAML，即可一键开启美区纯净环境。

如需从源码重新编译（无需 Visual Studio，直接调用 Windows 10/11 自带 `.NET Framework 4.8`）：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

> 注：`core/`、`data/`、本地日志与敏感凭据均已通过 `.gitignore` 排除，控制器密钥采用 Windows DPAPI 本机随机加密，不会包含任何个人订阅或账号数据。
