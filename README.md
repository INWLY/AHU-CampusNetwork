# AHU 校园网自动登录助手（CampusNetwork）

<p>
  <a href="https://github.com/INWLY/AHU-CampusNetwork/releases/latest">
    <img src="https://img.shields.io/badge/Windows-10%20%2F%2011-0078D6?style=for-the-badge&logo=windows&logoColor=white" alt="Windows 10/11" />
  </a>
  <a href="https://github.com/INWLY/AHU-CampusNetwork/releases/latest">
    <img src="https://img.shields.io/badge/macOS-13%2B%20(M%E7%B3%BB%E5%88%97%20%2F%20Intel)-18181B?style=for-the-badge&logo=apple&logoColor=white" alt="macOS 13+" />
  </a>
  <a href="https://github.com/INWLY/AHU-CampusNetwork/releases/latest">
    <img src="https://img.shields.io/github/v/release/INWLY/AHU-CampusNetwork?style=for-the-badge&label=Release&color=2563EB" alt="Latest Release" />
  </a>
  <a href="LICENSE">
    <img src="https://img.shields.io/badge/License-MIT-16A34A?style=for-the-badge" alt="MIT License" />
  </a>
</p>

专为安徽大学（AHU）有线校园网（`http://172.16.253.3/`）打造的 **Windows / macOS 原生轻量工具**：无黑窗口、断线自动重连、一键真正踢本机下线，适合长期挂机与远程桌面（SSH / RDP / 向日葵 / ToDesk 等）场景。

---

## 🚀 快速使用（普通用户直接看这里）

> [!IMPORTANT]
> **直接下载成品即可使用，无需安装任何运行环境（无需 Python / Node / Xcode / Visual Studio）！**
> 👉 **[点击这里前往 Releases 下载最新版（Windows `.exe` / macOS `.dmg`）](https://github.com/INWLY/AHU-CampusNetwork/releases/latest)**

### <img src="https://img.shields.io/badge/Windows-0078D6?style=flat-square&logo=windows&logoColor=white" height="20" align="absmiddle" alt="Windows" /> Windows 版使用步骤（Windows 10 / 11）

1. **下载并放入固定文件夹**
   从 **[Releases 页面](https://github.com/INWLY/AHU-CampusNetwork/releases/latest)** 下载 `CampusNetwork.exe`，建议单独新建一个文件夹存放（例如 `D:\Tools\CampusNetwork\`）。

2. **双击运行 `CampusNetwork.exe`**
   > [!TIP]
   > **首次双击遇到 Windows 安全提示怎么办？**
   > 由于个人开源程序未购买商业代码签名证书，首次双击时 Windows 可能会弹出蓝色提示框 **「Windows 已保护你的电脑」**。
   > 只需点击提示框中的 **「更多信息」** → 再点击 **「仍要运行」** 即可正常启动（后续再次打开不会再弹出；所有源码完全公开透明，也可以按下方步骤自行编译）。

3. **配置账号并开启守护**
   - 输入你的校园网账号与密码，点击 **「保存账号」**；
   - 点击 **「启动后台守护」**，按需打开 **「开机自启」** 开关；
   - 点击右上角 `×` 即可静默收进右下角系统托盘（托盘蓝标 = 守护中，灰标 = 未守护）。

### <img src="https://img.shields.io/badge/macOS-18181B?style=flat-square&logo=apple&logoColor=white" height="20" align="absmiddle" alt="macOS" /> macOS 版使用步骤（M 系列全系 & Intel，macOS 13+）

1. **下载并安装到「应用程序」**
   从 **[Releases 页面](https://github.com/INWLY/AHU-CampusNetwork/releases/latest)** 下载 `CampusNetwork-macOS.dmg`，打开镜像后将 `CampusNetwork.app` 拖入「应用程序（Applications）」文件夹。

2. **双击运行 `CampusNetwork.app`**
   > [!TIP]
   > **首次双击遇到 macOS 安全提示怎么办？**
   > 由于个人开源程序未购买 Apple 付费开发者公证证书，首次双击时 macOS 可能会提示 **「无法验证开发者」** 或 **「已损坏，无法打开」**。
   > 打开「终端（Terminal）」执行下面这一行命令解除隔离标记，随后再次**双击 `CampusNetwork.app`** 即可正常打开（后续再次打开不会再弹出）：
   > ```bash
   > xattr -cr /Applications/CampusNetwork.app
   > ```

3. **配置账号并开启守护**
   - 输入校园网账号密码并点击 **「保存账号」**（密码加密保存于 macOS 系统钥匙串 Keychain）；
   - 点击 **「启动后台守护」**，按需开启 **「开机自启」**；
   - 点击窗口左上角红叉会静默缩进**顶部菜单栏**（蓝标 = 守护中，灰标 = 未守护）。
   - **macOS 卸载**：先在软件内关闭 **「开机自启」** → 点右下角 **「彻底退出」** → 将 `CampusNetwork.app` 拖进废纸篓，并可按需删除 `~/Library/Application Support/CampusNetwork`。

### Windows 便携运行目录结构

Windows 版为**纯绿色便携模式**，所有配置和日志都会自动保存在 `CampusNetwork.exe` 同级目录的 `data/` 中，**绝不向 `AppData` 或系统目录写入任何文件**：

```text
CampusNetwork/                # 你自己存放软件的任意目录（如 D:\Tools\CampusNetwork\）
├── CampusNetwork.exe         # 下载的主程序（双击运行）
└── data/                     # 首次保存账号或运行后自动生成
    ├── credential.xml        # Windows DPAPI 加密保存的账号密码（本地加密，无明文）
    ├── gui-settings.ini      # 巡检间隔等本地配置
    └── monitor.log           # 运行记录（自动清理，最多保留 30 天）
```

> **Windows 如何彻底卸载**：在软件内先关闭 **「开机自启」** → 点击右下角 **「彻底退出」** → 直接把整个 `CampusNetwork` 文件夹删掉即可，零残留。

---

## ✨ 核心特性

- **纯原生极致轻量**：Windows 版约 `170 KB` 单文件便携零依赖；macOS 版约 `1.7 MB` Universal 双架构原生 SwiftUI 应用，零第三方运行库。
- **断线极速重连**：采用严格纯 IPv4 外网探测（免疫教育网免费 IPv6 假在线误判），并监听系统网卡变化（插拔网线 / 休眠唤醒立即触发）；自动向 `172.16.253.3` 获取真实校园网 IP（**兼容 Clash / Mihomo / Surge 代理**，不会误取虚拟 IP）。
- **真正有效的「注销下线」**：绕过校园网登录页假注销问题，通过安大用户自助服务平台（`172.16.254.19:8080/Self`）精准定位本机 IP 对应的在线会话，通过 RADIUS 强制踢本机下线（不影响同一账号下的其他设备）。
- **精致桌面界面 & 低占用常驻**：
  - 开启后台守护时呈现蓝色高斯呼吸光晕与环绕星尘粒子特效，托盘 / 菜单栏图标同步变蓝；未守护时为灰色，状态一目了然。
  - 关闭窗口静默缩入托盘 / 菜单栏并自动休眠动画、回收空闲内存（Windows 后台常驻物理内存仅约 `6~12 MB`）。
- **隐私与安全**：
  - 密码仅在本地通过系统级加密（Windows DPAPI / macOS Keychain）保存，绝不向任何第三方服务器上传数据。
  - 连续密码错误自动退避防锁号；界面最多显示最近 30 条日志，磁盘日志自动清理最多保留 30 天。

---

## 🛠️ 从源码自行编译（开发者）

- **Windows（无需 Visual Studio）**：
  ```powershell
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1
  ```
  编译产物输出至 `dist\CampusNetwork.exe`。

- **macOS（需 Xcode Command Line Tools，输出 Apple Silicon + Intel 通用包）**：
  ```bash
  chmod +x macos/scripts/build-macos.sh
  ./macos/scripts/build-macos.sh
  ```
  编译产物输出至 `dist-macos/CampusNetwork-macOS.dmg` 与 `.zip`（也可在 GitHub Actions 中免费云端自动构建）。

### 源码仓库目录结构

```text
AHU-CampusNetwork/
├── src/                        # Windows 原生 WPF 单文件源码
│   ├── CampusNetwork.cs
│   └── app.manifest
├── scripts/                    # Windows 一键编译脚本
│   ├── make-icon.ps1
│   └── build.ps1
├── macos/                      # macOS 原生 SwiftUI + 菜单栏版源码
│   ├── src/
│   ├── scripts/
│   └── Info.plist
├── .github/workflows/          # GitHub Actions 云端自动构建 macOS 通用包
├── LICENSE                     # MIT 开源协议
└── README.md
```

---

## 👤 开发者

- **作者**：INWLY
- **HomePage**：https://inwly.github.io/
- **GitHub**：https://github.com/INWLY
- **微信**：`INWLY_02`

如果这个小工具帮到了你，欢迎点个 **Star ⭐** 支持！
