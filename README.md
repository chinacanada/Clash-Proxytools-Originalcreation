# EDGE Clash

Windows 7 可用的 Clash 图形客户端，v2rayN 风格界面 + mihomo 内核。

新版 Clash 客户端（Clash Verge、FlClash 等）都要求 Windows 10 以上，老电脑用不了。EDGE Clash 用 .NET 6 + WPF 写，Windows 7 SP1 就能跑，界面照 v2rayN 6.21 的样子做，v2rayN 老用户不用重新学。

## 功能

- **订阅导入**：粘贴 Clash/Mihomo 订阅链接一键更新；下载自动兜底（直连 → 127.0.0.1:10809 → 127.0.0.1:7890），订阅站被墙也能拉。
- **节点逐个展开**：不像 v2rayN 里 Clash 订阅只显示一个 `clash_custom`，这里每个节点一行，分组标签切换（机房出口 / 家宽出口 / 一键连接等），双击切换节点。
- **支持 OpenVPN 家宽节点**：内核是 mihomo，支持 Clash 配置里的 `openvpn` 类型节点（老 Clash 内核不支持）。
- **测速脱离 v2rayN**：测延迟时自动检测系统代理，若指向 v2rayN 等其他程序（非本程序 7890 端口），临时关闭系统代理直连节点测真连接延迟，测完自动恢复；控制接口请求不走系统代理。
- **配置自动清理**：订阅配置启动前自动预处理——删远程规则集（rule-providers / RULE-SET）、GEOIP/GEOSITE 规则和 geodata 字段、强制控制接口 127.0.0.1:19090、去掉 secret，防止内核卡在下载 MMDB/规则集起不来。
- **系统代理开关**：底部一键开关，关窗口自动关代理、停内核。
- **路由模式**：规则 / 全局 / 直连，底部切换。
- **日志窗口**：内核日志实时显示，排障不用翻文件。

## 使用

1. 整个文件夹解压，别只拿 exe（运行时文件和内核都要在）。
2. 双击 `EDGE-Clash.exe`。
3. 粘贴 Clash 订阅链接，点「更新订阅」。
4. 内核自动启动、节点列表刷出后，勾底部「系统代理」。
5. 双击节点切换；「测速」批量测延迟（每个最多等 15 秒，OpenVPN 家宽握手慢，别急）。

说明：

- 内核 `mihomo-windows-amd64-v1.exe` 必须和 `EDGE-Clash.exe` 在同一文件夹（amd64-v1 版兼容老 CPU 和 Win7）。
- `config.yaml` 和 `gui.ini` 生成在同文件夹，订阅链接记在 `gui.ini`，**分享文件夹前先删掉这两个文件**。
- 本地端口：混合代理 7890，控制接口 19090（避开 v2rayN 内核的 9090，两个客户端可同时开，但系统代理只能指一个）。

## 构建

需要 .NET 6 SDK（.NET 6 是最后一个支持 Windows 7 的版本）：

```bash
dotnet publish -c Release -r win-x64 --self-contained true
```

产物在 `bin/Release/net6.0-windows/win-x64/publish/`。再把 mihomo 内核（[MetaCubeX/mihomo](https://github.com/MetaCubeX/mihomo) 的 `mihomo-windows-amd64-v1` 版）改名放进同一文件夹即可。

依赖：MaterialDesignThemes 4.7.1（NuGet 自动还原）。

## 许可

GPLv3，见 [LICENSE](LICENSE)。

界面主题与样式代码复制/改编自 [v2rayN](https://github.com/2dust/v2rayN) 6.21（GPLv3），在此致谢。mihomo 内核为独立项目（GPLv3），不包含在本仓库源码中，请自行下载。
