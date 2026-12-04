# AHU 校园网自动登录助手（CampusNetwork）

专为安徽大学（AHU）有线校园网（`http://172.16.253.3/`）打造的 **Windows 原生单文件便携工具**：无需安装、无黑窗口、断线自动重连、一键真正踢本机下线，适合长期挂机与远程桌面（SSH / RDP / 向日葵 / ToDesk 等）场景。

## 核心特性

- **纯绿色便携单文件**：仅约 `170 KB`，零第三方依赖（无需安装 Python / Node / .NET 额外运行库，Windows 10/11 双击即用）；账号、设置与日志均保存在同级 `data/` 目录，不向 `AppData` 写任何文件。
- **断线极速重连**：定时直连探测外网连通性，并监听 Windows 网卡状态变化（插拔网线 / 休眠唤醒立即触发）；自动向 `172.16.253.3` 获取真实校园网 IP（**兼容 Clash / Mihomo TUN 虚拟网卡与系统代理**，不会误取虚拟 IP）。
- **真正有效的「注销下线」**：绕过校园网登录页假注销问题，通过安大用户自助服务平台（`172.16.254.19:8080/Self`）精准定位本机 IP 对应的在线会话，通过 RADIUS 强制踢本机下线（不影响同一账号下的其他设备）。
- **清晰直观的桌面界面 & 系统托盘**：
  - 开启后台守护时呈现蓝色柔和呼吸光晕与环绕星尘粒子特效，右下角托盘图标同步变蓝；未守护时托盘为灰色，状态一目了然。
  - 点击右上角 `×` 静默最小化到托盘且自动休眠 UI、回收空闲内存（后台常驻仅 ~6–12 MB）；点击右下角「彻底退出」或托盘右键菜单可完全退出。
- **隐私与安全**：
  - 密码仅在本地通过 **Windows DPAPI**（当前 Windows 用户密钥）加密存储于 `data/credential.xml`，硬盘不保存明文，程序绝不向任何第三方服务器上传数据。
  - 连续密码错误自动退避防锁号；日志自动清理，最多保留 30 天。

---

## 快速使用（推荐普通用户）

1. 打开本仓库右侧的 **[Releases](https://github.com/INWLY/AHU-CampusNetwork/releases)** 页面，下载最新版 `CampusNetwork.exe`。
2. 放到任意固定文件夹（如 `D:\Tools\CampusNetwork\`）中，双击运行。
3. 填写你的校园网账号和密码，点击 **「保存账号」**。
4. 点击 **「启动后台守护」**，按需打开 **「开机自启」** 开关，随后可直接点右上角 `×` 最小化到右下角托盘。

> **彻底卸载**：先关闭软件内的「开机自启」开关 → 点击「彻底退出」→ 直接删除整个文件夹即可，零残留。

---

## 从源码自行编译

无需 Visual Studio，在任意 Windows 10 / 11 上直接运行 PowerShell 脚本即可调用系统内置的 `.NET Framework 4.x csc.exe` 编译出独立 `CampusNetwork.exe`：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1
```

编译产物位于 `dist\CampusNetwork.exe`。

---

## 目录结构

```text
AHU-CampusNetwork/
├── src/
│   ├── CampusNetwork.cs    # 完整 WPF GUI + 托盘 + 校园网认证/注销引擎源码
│   └── app.manifest        # Windows HiDPI 清晰显示清单
├── scripts/
│   ├── make-icon.ps1       # 生成多分辨率应用图标
│   └── build.ps1           # 一键编译脚本（输出 dist/CampusNetwork.exe）
├── LICENSE                 # MIT 开源协议
└── README.md
```

---

## 开发者

- **作者**：INWLY
- **主页**：https://inwly.github.io/
- **GitHub**：https://github.com/INWLY
- **微信**：`INWLY_02`

如果这个小工具帮到了你，欢迎点个 **Star ⭐** 支持！
