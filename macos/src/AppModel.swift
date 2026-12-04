import Foundation
import AppKit
import Network
import Combine

enum VisualState: Equatable {
    case stopped
    case online
    case working
    case warning
    case error
}

struct LogEntry: Identifiable, Equatable {
    let id = UUID()
    let time: String
    let message: String
}

final class AppModel: ObservableObject {
    @Published var visualState: VisualState = .stopped
    @Published var statusTitle: String = "网络检测中"
    @Published var statusSub: String = "正在检测当前网络状态..."
    @Published var lastCheckText: String = "上次检测：--  ·  自动巡检未开启"
    @Published var isMonitoring: Bool = false
    @Published var isBusyCheck: Bool = false
    @Published var isBusyLogout: Bool = false

    @Published var username: String = ""
    @Published var password: String = ""
    @Published var showPassword: Bool = false
    @Published var hasSavedCredential: Bool = false
    @Published var saveHint: String = ""
    @Published var intervalSeconds: Int = 10
    @Published var autostartEnabled: Bool = false
    @Published var logs: [LogEntry] = []
    @Published var isWindowVisible: Bool = true

    @Published var alertMessage: String?
    @Published var showLogoutConfirm: Bool = false

    var onTrayStateChanged: (() -> Void)?
    var onRequestQuit: (() -> Void)?

    private var lastKnownIp: String = ""
    private var lastCheckTime: Date?
    private var credentialsUpdated: Bool = false
    private var monitorStopFlag: Bool = false
    private let monitorLock = NSLock()
    private let wakeSem = DispatchSemaphore(value: 0)
    private var pathMonitor: NWPathMonitor?
    private let netQueue = DispatchQueue(label: "com.inwly.CampusNetwork.netpath")
    private var suppressAutostartSideEffect = false

    init() {
        loadInitialState()
        startNetworkPathMonitor()
    }

    deinit {
        pathMonitor?.cancel()
    }

    private func loadInitialState() {
        intervalSeconds = AppStorage.loadIntervalSeconds()

        if let cred = AppStorage.loadCredential() {
            username = cred.username
            password = cred.password
            hasSavedCredential = true
        } else {
            hasSavedCredential = false
        }

        AutostartManager.syncCurrentPathIfEnabled()
        suppressAutostartSideEffect = true
        autostartEnabled = AutostartManager.isEnabled()
        suppressAutostartSideEffect = false

        AppStorage.pruneExpiredLogs()
        let recent = AppStorage.readRecentLogs(maxCount: 30)
        logs = recent.map { LogEntry(time: $0.0, message: $0.1) }

        if hasSavedCredential {
            statusTitle = "网络检测中"
            statusSub = "账号已就绪，正在检测当前网络状态..."
        } else {
            statusTitle = "后台守护未启动"
            statusSub = "请先在下方填写校园网账号和密码"
        }
    }

    private func startNetworkPathMonitor() {
        let monitor = NWPathMonitor()
        monitor.pathUpdateHandler = { [weak self] _ in
            guard let self = self, self.isMonitoring else { return }
            self.wakeSem.signal()
        }
        monitor.start(queue: netQueue)
        self.pathMonitor = monitor
    }

    func onAppLaunched(startInTray: Bool) {
        if startInTray {
            if AppStorage.loadCredential() != nil {
                isWindowVisible = false
                startMonitoring()
            } else {
                appendLog("开机自启已运行，但尚未配置账号，请先保存账号。")
            }
        } else {
            runInitialProbe()
        }
    }

    func updateInterval(_ newSeconds: Int) {
        intervalSeconds = newSeconds
        AppStorage.saveIntervalSeconds(newSeconds)
        refreshMetaText()
    }

    @discardableResult
    func saveCredentialsFromUI(showToast: Bool) -> Bool {
        let u = username.trimmingCharacters(in: .whitespacesAndNewlines)
        let p = password
        if u.isEmpty {
            alertMessage = "请输入校园网账号。"
            return false
        }
        if p.isEmpty {
            alertMessage = "请输入校园网密码。"
            return false
        }
        do {
            try AppStorage.saveCredential(username: u, password: p)
            username = u
            hasSavedCredential = true
            credentialsUpdated = true
            if showToast {
                saveHint = "✓ 已加密保存"
                appendLog("已加密保存校园网账号：\(u)")
            }
            if isMonitoring {
                wakeSem.signal()
            }
            return true
        } catch {
            alertMessage = "保存账号失败：\(error.localizedDescription)"
            return false
        }
    }

    func setAutostart(_ enable: Bool) {
        guard !suppressAutostartSideEffect else { return }
        do {
            try AutostartManager.setEnabled(enable)
            autostartEnabled = enable
            appendLog(enable ? "已开启开机自启。" : "已关闭开机自启。")
            onTrayStateChanged?()
        } catch {
            suppressAutostartSideEffect = true
            autostartEnabled = !enable
            suppressAutostartSideEffect = false
            alertMessage = "设置开机自启失败：\(error.localizedDescription)"
        }
    }

    func toggleMonitoring() {
        if isMonitoring {
            stopMonitoring(logAndUpdateUI: true)
        } else {
            let u = username.trimmingCharacters(in: .whitespacesAndNewlines)
            if !u.isEmpty && !password.isEmpty {
                guard saveCredentialsFromUI(showToast: false) else { return }
            } else if AppStorage.loadCredential() == nil {
                alertMessage = "请先填写校园网账号和密码，再启动后台守护。"
                return
            }
            startMonitoring()
        }
    }

    func startMonitoring() {
        guard !isMonitoring else { return }
        monitorLock.lock()
        monitorStopFlag = false
        monitorLock.unlock()

        isMonitoring = true
        visualState = .working
        statusTitle = "正在检测网络..."
        statusSub = "正在检查校园网与外网连通性..."
        refreshMetaText()
        appendLog("后台守护已启动（每 \(intervalSeconds) 秒巡检一次）。")
        onTrayStateChanged?()

        DispatchQueue.global(qos: .utility).async { [weak self] in
            self?.monitorLoop()
        }
    }

    func stopMonitoring(logAndUpdateUI: Bool) {
        guard isMonitoring else { return }
        monitorLock.lock()
        monitorStopFlag = true
        monitorLock.unlock()
        wakeSem.signal()

        isMonitoring = false
        if logAndUpdateUI {
            // 保持左侧网络指示灯与文字不变，仅关闭外圈光效与守护状态
            refreshMetaText()
            appendLog("已停止后台守护。")
            onTrayStateChanged?()
        }
    }

    private func isMonitorStopped() -> Bool {
        monitorLock.lock()
        defer { monitorLock.unlock() }
        return monitorStopFlag
    }

    private func runInitialProbe() {
        DispatchQueue.global(qos: .utility).async { [weak self] in
            let session = CampusPortalClient.getSession()
            let online = CampusPortalClient.testInternetOnline()
            DispatchQueue.main.async {
                guard let self = self, !self.isMonitoring else { return }
                if session.reachable { self.lastKnownIp = session.clientIp }
                let ipText = self.lastKnownIp.isEmpty ? "未获取到校园网 IP" : "本机 IP：\(self.lastKnownIp)"
                if online {
                    self.visualState = .online
                    self.statusTitle = "网络正常"
                    self.statusSub = "\(ipText) · 点击右侧开启自动重连"
                } else if session.reachable {
                    self.visualState = .warning
                    self.statusTitle = "当前已掉线"
                    self.statusSub = "\(ipText) · 点击「立即检测 / 登录」或启动守护"
                } else {
                    self.visualState = .stopped
                    self.statusTitle = "未连接校园网"
                    self.statusSub = "未检测到校园网网关 (172.16.253.3)，请检查网线连接"
                }
                self.lastCheckTime = Date()
                self.refreshMetaText()
                self.onTrayStateChanged?()
            }
        }
    }

    func checkAndLoginNow() {
        guard !isBusyCheck, !isBusyLogout else { return }
        let u = username.trimmingCharacters(in: .whitespacesAndNewlines)
        if !u.isEmpty && !password.isEmpty {
            _ = saveCredentialsFromUI(showToast: false)
        }
        isBusyCheck = true
        let cred = AppStorage.loadCredential()

        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let session = CampusPortalClient.getSession()
            var online = CampusPortalClient.testInternetOnline()
            var loginRes: LoginResult? = nil
            if !online && session.reachable, let cred = cred {
                loginRes = CampusPortalClient.login(cred: cred, session: session)
                if loginRes?.accepted == true || loginRes?.alreadyOnline == true {
                    Thread.sleep(forTimeInterval: 1.5)
                    online = CampusPortalClient.testInternetOnline()
                }
            }

            DispatchQueue.main.async {
                guard let self = self else { return }
                self.isBusyCheck = false
                if session.reachable { self.lastKnownIp = session.clientIp }
                let ipPrefix = self.lastKnownIp.isEmpty ? "" : "IP: \(self.lastKnownIp) · "

                if let lr = loginRes {
                    if online {
                        self.appendLog("手动检测：登录成功，外网已恢复（\(self.lastKnownIp)）。")
                        self.visualState = .online
                        self.statusTitle = "网络正常"
                        self.statusSub = "\(ipPrefix)外网连通正常"
                    } else {
                        self.appendLog("手动检测：\(lr.message)")
                        self.visualState = lr.isAuthError ? .error : .warning
                        self.statusTitle = lr.isAuthError ? "登录失败" : "暂未恢复联网"
                        self.statusSub = lr.message
                    }
                } else if online {
                    let ipTag = self.lastKnownIp.isEmpty ? "外网可达" : "IP \(self.lastKnownIp)"
                    self.appendLog("手动检测：当前网络正常在线（\(ipTag)）。")
                    self.visualState = .online
                    self.statusTitle = "网络正常"
                    self.statusSub = "\(ipPrefix)当前已联网，无需重复登录"
                } else if !session.reachable {
                    self.appendLog("手动检测：无法访问校园网认证页 172.16.253.3。")
                    self.visualState = .warning
                    self.statusTitle = "无法连接校园网网关"
                    self.statusSub = "请检查网线是否插好或网卡是否已获取 IP"
                } else {
                    self.appendLog("手动检测：当前已掉线，但尚未配置账号密码。")
                    self.alertMessage = "检测到当前未联网，请先在下方填写并保存校园网账号密码。"
                }

                self.lastCheckTime = Date()
                self.refreshMetaText()
                self.onTrayStateChanged?()
            }
        }
    }

    func requestLogoutConfirmation() {
        guard !isBusyLogout, !isBusyCheck else { return }
        let u = username.trimmingCharacters(in: .whitespacesAndNewlines)
        if !u.isEmpty && !password.isEmpty {
            _ = saveCredentialsFromUI(showToast: false)
        }
        guard AppStorage.loadCredential() != nil else {
            alertMessage = "注销本机需要登录安大校园网自助服务平台，请先在下方填写并保存校园网账号密码。"
            return
        }
        showLogoutConfirm = true
    }

    func performLogoutConfirmed() {
        guard !isBusyLogout, let cred = AppStorage.loadCredential() else { return }
        if isMonitoring {
            stopMonitoring(logAndUpdateUI: true)
            appendLog("注销本机前已自动停止后台守护。")
        }

        isBusyLogout = true
        visualState = .working
        statusTitle = "正在将本机注销下线..."
        statusSub = "正在通过校园网自助服务系统强制踢下线，请稍候..."
        appendLog("正在执行本机强制注销下线...")
        onTrayStateChanged?()

        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let session = CampusPortalClient.getSession()
            let res = CampusPortalClient.logoutThisDevice(cred: cred, session: session)
            DispatchQueue.main.async {
                guard let self = self else { return }
                self.isBusyLogout = false
                if session.reachable { self.lastKnownIp = session.clientIp }
                if res.success {
                    self.appendLog(res.message)
                    self.visualState = .stopped
                    self.statusTitle = "本机已注销下线"
                    self.statusSub = res.message
                } else {
                    self.appendLog(res.message)
                    self.visualState = .warning
                    self.statusTitle = "注销未生效"
                    self.statusSub = res.message
                }
                self.lastCheckTime = Date()
                self.refreshMetaText()
                self.onTrayStateChanged?()
            }
        }
    }

    private func monitorLoop() {
        var wasOnline: Bool? = nil
        var authBackoffUntil = Date.distantPast
        var consecutiveAuthErrors = 0

        while !isMonitorStopped() {
            let session = CampusPortalClient.getSession()
            let online = CampusPortalClient.testInternetOnline()

            if session.reachable {
                DispatchQueue.main.async { self.lastKnownIp = session.clientIp }
            }

            if online {
                consecutiveAuthErrors = 0
                authBackoffUntil = Date.distantPast
                if wasOnline == false {
                    appendLogAsync("网络已恢复在线（IP: \(session.clientIp)）。")
                } else if wasOnline == nil {
                    let tag = session.clientIp.isEmpty ? "外网可达" : session.clientIp
                    appendLogAsync("初始巡检：网络正常在线（IP: \(tag)）。")
                }
                wasOnline = true
                let sub = session.clientIp.isEmpty ? "外网连通正常" : "校园网在线 · 本机 IP \(session.clientIp)"
                updateStatusAsync(.online, title: "网络正常", sub: sub)
            } else {
                // 1.5 秒快速复核，避免单包抖动误触发
                if wakeSem.wait(timeout: .now() + 1.5) == .success && isMonitorStopped() { break }
                if isMonitorStopped() { break }

                if CampusPortalClient.testInternetOnline() {
                    wasOnline = true
                    let sub = session.clientIp.isEmpty ? "外网连通正常" : "校园网在线 · 本机 IP \(session.clientIp)"
                    updateStatusAsync(.online, title: "网络正常", sub: sub)
                } else if !session.reachable {
                    if wasOnline != false {
                        appendLogAsync("检测到网络断开且无法访问认证网关 (172.16.253.3)，等待网卡恢复...")
                    }
                    wasOnline = false
                    updateStatusAsync(.warning, title: "网络断开", sub: "暂无法连接 172.16.253.3，网卡恢复后将自动登录")
                } else {
                    if wasOnline != false {
                        appendLogAsync("检测到校园网掉线（IP: \(session.clientIp)），正在自动重连...")
                    }
                    wasOnline = false

                    if credentialsUpdated {
                        credentialsUpdated = false
                        consecutiveAuthErrors = 0
                        authBackoffUntil = Date.distantPast
                    }

                    if Date() < authBackoffUntil {
                        let remain = Int(ceil(authBackoffUntil.timeIntervalSinceNow))
                        updateStatusAsync(.error, title: "登录失败", sub: "为防锁号，约 \(max(1, remain)) 秒后重试（保存新密码会立即生效）")
                    } else {
                        updateStatusAsync(.working, title: "正在自动重连...", sub: "正在向 172.16.253.3 提交认证（IP: \(session.clientIp)）")
                        if let cred = AppStorage.loadCredential() {
                            let lr = CampusPortalClient.login(cred: cred, session: session)
                            if lr.accepted {
                                consecutiveAuthErrors = 0
                                appendLogAsync("自动认证已提交成功，正在验证外网连通性...")
                                Thread.sleep(forTimeInterval: 2.0)
                                if CampusPortalClient.testInternetOnline() {
                                    wasOnline = true
                                    appendLogAsync("自动重连成功！外网已恢复（IP: \(session.clientIp)）。")
                                    updateStatusAsync(.online, title: "网络正常", sub: "已自动重连 · 本机 IP \(session.clientIp)")
                                } else {
                                    appendLogAsync("认证已通过，等待链路生效...")
                                    updateStatusAsync(.working, title: "等待网络恢复", sub: "将在下一次巡检确认外网状态")
                                }
                            } else if lr.alreadyOnline {
                                appendLogAsync("网关提示 IP 已在线，但外网暂不可达，继续监测...")
                                updateStatusAsync(.warning, title: "外网波动中", sub: "持续监测中，恢复后自动更新状态")
                            } else if lr.isAuthError {
                                consecutiveAuthErrors += 1
                                let waitSec = min(300, 60 * consecutiveAuthErrors)
                                authBackoffUntil = Date().addingTimeInterval(TimeInterval(waitSec))
                                appendLogAsync("自动登录失败：\(lr.message)（\(waitSec) 秒后重试）")
                                updateStatusAsync(.error, title: "登录失败", sub: lr.message)
                            } else {
                                appendLogAsync("自动登录未成功：\(lr.message)")
                                updateStatusAsync(.warning, title: "重连暂未成功", sub: lr.message)
                            }
                        } else {
                            appendLogAsync("未找到已保存的账号密码，请先保存账号。")
                            updateStatusAsync(.error, title: "缺少账号配置", sub: "请打开界面填写并保存校园网账号密码")
                            authBackoffUntil = Date().addingTimeInterval(60)
                        }
                    }
                }
            }

            DispatchQueue.main.async {
                self.lastCheckTime = Date()
                if self.isWindowVisible {
                    self.refreshMetaText()
                }
            }

            let sleepSec = AppStorage.loadIntervalSeconds()
            _ = wakeSem.wait(timeout: .now() + .seconds(sleepSec))
        }
    }

    private func updateStatusAsync(_ state: VisualState, title: String, sub: String) {
        DispatchQueue.main.async {
            guard self.isMonitoring else { return }
            let changed = (self.visualState != state || self.statusTitle != title || self.statusSub != sub)
            self.visualState = state
            self.statusTitle = title
            self.statusSub = sub
            if changed {
                self.onTrayStateChanged?()
            }
        }
    }

    private func appendLogAsync(_ message: String) {
        let (ts, msg) = AppStorage.appendLog(message)
        DispatchQueue.main.async {
            self.pushLogEntry(time: ts, message: msg)
        }
    }

    func appendLog(_ message: String) {
        let (ts, msg) = AppStorage.appendLog(message)
        if Thread.isMainThread {
            pushLogEntry(time: ts, message: msg)
        } else {
            DispatchQueue.main.async { self.pushLogEntry(time: ts, message: msg) }
        }
    }

    private func pushLogEntry(time: String, message: String) {
        if logs.count >= 30 {
            logs.removeFirst(logs.count - 29)
        }
        logs.append(LogEntry(time: time, message: message))
    }

    func clearDisplayedLogs() {
        logs.removeAll()
    }

    func openLogFolder() {
        AppStorage.ensureDir()
        NSWorkspace.shared.open(AppStorage.appSupportDir)
    }

    func refreshMetaText() {
        let fmt = DateFormatter()
        fmt.dateFormat = "HH:mm:ss"
        let t = lastCheckTime.map { fmt.string(from: $0) } ?? "--"
        if isMonitoring {
            lastCheckText = "上次检测：\(t)  ·  每 \(intervalSeconds) 秒自动巡检"
        } else {
            lastCheckText = "上次检测：\(t)  ·  自动巡检未开启"
        }
    }
}
