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
    @Published var isBusyUpdate: Bool = false
    @Published var hasAvailableUpdate: Bool = false
    @Published var availableUpdate: UpdateCheckResult? = nil
    @Published var updateStatusHint: String? = nil
    @Published var updateBannerDismissed: Bool = false
    @Published var showUrgentUpdatePrompt: Bool = false
    @Published var updateDownloadPercent: Int? = nil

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
    @Published var showUpdateConfirm: Bool = false
    @Published var updateOpenFallbackUrl: String? = nil
    @Published var updateOpenFallbackMessage: String? = nil

    var onTrayStateChanged: (() -> Void)?
    var onRequestQuit: (() -> Void)?
    var onRequestShowWindow: (() -> Void)?

    private var notifiedUpdateTag: String = ""
    private var lastUpdateCheckDate: Date = .distantPast
    private var isSilentUpdateRunning: Bool = false
    private var periodicUpdateTimer: DispatchSourceTimer?

    private var lastKnownIp: String = ""
    private var lastCheckTime: Date?
    private var credentialsUpdated: Bool = false
    private var monitorStopFlag: Bool = false
    private var monitorGeneration: UInt64 = 0
    private var currentIntervalSeconds: Int = 10
    private var wakePending: Bool = false
    private var networkChangedFlag: Bool = false
    private var windowVisibleAtomic: Bool = true
    private let monitorLock = NSLock()
    private let wakeSem = DispatchSemaphore(value: 0)
    private var pathMonitor: NWPathMonitor?
    private let netQueue = DispatchQueue(label: "com.inwly.CampusNetwork.netpath")
    private var suppressAutostartSideEffect = false

    private static let timeFmt: DateFormatter = {
        let f = DateFormatter()
        f.dateFormat = "HH:mm:ss"
        return f
    }()

    init() {
        loadInitialState()
        startNetworkPathMonitor()
    }

    deinit {
        periodicUpdateTimer?.cancel()
        pathMonitor?.cancel()
    }

    private func loadInitialState() {
        intervalSeconds = AppStorage.loadIntervalSeconds()
        monitorLock.lock()
        currentIntervalSeconds = intervalSeconds
        monitorLock.unlock()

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
            guard let self = self else { return }
            self.monitorLock.lock()
            let active = !self.monitorStopFlag && self.monitorGeneration > 0
            if active {
                self.networkChangedFlag = true
            }
            self.monitorLock.unlock()
            if active {
                self.signalWake()
            }
        }
        monitor.start(queue: netQueue)
        self.pathMonitor = monitor
    }

    func setWindowVisible(_ visible: Bool) {
        monitorLock.lock()
        windowVisibleAtomic = visible
        monitorLock.unlock()
        if isWindowVisible != visible {
            isWindowVisible = visible
        }
        if visible && Date().timeIntervalSince(lastUpdateCheckDate) >= 1800 {
            runSilentUpdateCheck(delaySeconds: 0.3)
        }
    }

    private func isWindowVisibleNow() -> Bool {
        monitorLock.lock()
        defer { monitorLock.unlock() }
        return windowVisibleAtomic
    }

    private func signalWake() {
        monitorLock.lock()
        let shouldSignal = !wakePending
        wakePending = true
        monitorLock.unlock()
        if shouldSignal {
            wakeSem.signal()
        }
    }

    private func waitWake(seconds: Double) -> Bool {
        let res = wakeSem.wait(timeout: .now() + seconds)
        monitorLock.lock()
        wakePending = false
        monitorLock.unlock()
        return res == .success
    }

    private func consumeNetworkChanged() -> Bool {
        monitorLock.lock()
        let changed = networkChangedFlag
        networkChangedFlag = false
        monitorLock.unlock()
        return changed
    }

    private func recordLastCheckTime(_ date: Date) {
        monitorLock.lock()
        lastCheckTime = date
        monitorLock.unlock()
    }

    private func readLastCheckTime() -> Date? {
        monitorLock.lock()
        defer { monitorLock.unlock() }
        return lastCheckTime
    }

    private func readIntervalSeconds() -> Int {
        monitorLock.lock()
        defer { monitorLock.unlock() }
        return currentIntervalSeconds
    }

    func onAppLaunched(startInTray: Bool) {
        startPeriodicUpdateTimer()
        let resumeMonitor = AppStorage.consumeResumeMonitorAfterUpdate()

        if startInTray {
            if AppStorage.loadCredential() != nil {
                setWindowVisible(false)
                startMonitoring()
            } else {
                appendLog("开机自启已运行，但尚未配置账号，请先保存账号。")
            }
            // 静默菜单栏模式也自动检查更新（延迟 5 秒等校园网重连就绪）
            runSilentUpdateCheck(delaySeconds: 5.0)
        } else {
            if resumeMonitor && AppStorage.loadCredential() != nil {
                appendLog("更新完成（当前 v\(AppUpdater.currentVersion)），已自动恢复后台守护。")
                startMonitoring()
                runSilentUpdateCheck(delaySeconds: 3.0)
            } else {
                runInitialProbe()
                runSilentUpdateCheck(delaySeconds: 0.8)
            }
        }
    }

    private func startPeriodicUpdateTimer() {
        guard periodicUpdateTimer == nil else { return }
        let timer = DispatchSource.makeTimerSource(queue: DispatchQueue.global(qos: .utility))
        timer.schedule(deadline: .now() + 7200, repeating: 7200)
        timer.setEventHandler { [weak self] in
            self?.runSilentUpdateCheck(delaySeconds: 0)
        }
        timer.resume()
        periodicUpdateTimer = timer
    }

    func runSilentUpdateCheck(delaySeconds: Double = 0) {
        monitorLock.lock()
        if isSilentUpdateRunning {
            monitorLock.unlock()
            return
        }
        isSilentUpdateRunning = true
        monitorLock.unlock()

        DispatchQueue.global(qos: .utility).async { [weak self] in
            defer {
                if let self = self {
                    self.monitorLock.lock()
                    self.isSilentUpdateRunning = false
                    self.monitorLock.unlock()
                }
            }
            if delaySeconds > 0 {
                Thread.sleep(forTimeInterval: delaySeconds)
            }
            autoreleasepool {
                let info = AppUpdater.checkForUpdate()
                guard info.success else { return }
                DispatchQueue.main.async {
                    guard let self = self else { return }
                    self.lastUpdateCheckDate = Date()
                    if info.hasUpdate {
                        self.applyDetectedUpdate(info, fromManualCheck: false)
                    }
                }
            }
        }
    }

    private func applyDetectedUpdate(_ info: UpdateCheckResult, fromManualCheck: Bool) {
        let isNewTag = notifiedUpdateTag.caseInsensitiveCompare(info.tagName) != .orderedSame
        availableUpdate = info
        hasAvailableUpdate = true

        if isNewTag {
            notifiedUpdateTag = info.tagName
            updateBannerDismissed = false
            if !fromManualCheck {
                appendLog("\(info.isUrgent ? "发现紧急更新" : "发现新版本") \(info.tagName)（当前 v\(AppUpdater.currentVersion)）。")
                if info.isUrgent {
                    DesktopNotifier.send(
                        title: "紧急更新提醒 \(info.tagName)",
                        body: "发现重要/紧急更新，请立即更新以确保校园网功能正常！"
                    )
                } else {
                    DesktopNotifier.send(
                        title: "发现新版本 \(info.tagName)",
                        body: "可在窗口下方点击「立即更新」一键升级，或选择「暂不更新」。"
                    )
                }
            }
        }

        if info.isUrgent && !fromManualCheck && !isBusyUpdate {
            onRequestShowWindow?()
            showUrgentUpdatePrompt = true
        }
    }

    func dismissUpdateBanner() {
        guard availableUpdate?.isUrgent != true else { return }
        updateBannerDismissed = true
    }

    func checkForUpdatesManually() {
        guard !isBusyUpdate else { return }
        isBusyUpdate = true
        updateStatusHint = "正在检查更新..."
        appendLog("正在检查新版本（当前 v\(AppUpdater.currentVersion)）...")

        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            autoreleasepool {
                let info = AppUpdater.checkForUpdate()
                DispatchQueue.main.async {
                    guard let self = self else { return }
                    self.isBusyUpdate = false
                    self.updateStatusHint = nil

                    if !info.success {
                        self.appendLog("检查更新失败：\(info.error)")
                        self.updateOpenFallbackUrl = info.releasePageUrl
                        self.updateOpenFallbackMessage = "\(info.error)\n\n是否用浏览器打开 GitHub Releases 页面手动查看？"
                        return
                    }

                    self.lastUpdateCheckDate = Date()

                    if !info.hasUpdate {
                        self.hasAvailableUpdate = false
                        self.availableUpdate = nil
                        self.updateBannerDismissed = false
                        self.appendLog("当前已是最新版本（v\(AppUpdater.currentVersion)）。")
                        self.alertMessage = "当前已是最新版本（v\(AppUpdater.currentVersion)），无需更新。"
                        return
                    }

                    self.applyDetectedUpdate(info, fromManualCheck: true)
                    self.appendLog("\(info.isUrgent ? "发现紧急更新" : "发现新版本") \(info.tagName)（当前 v\(AppUpdater.currentVersion)）。")
                    if info.isUrgent {
                        self.showUrgentUpdatePrompt = true
                    } else {
                        self.showUpdateConfirm = true
                    }
                }
            }
        }
    }

    func performUpdateConfirmed() {
        guard !isBusyUpdate, let info = availableUpdate else { return }
        isBusyUpdate = true
        updateDownloadPercent = 0
        updateStatusHint = "正在下载更新 \(info.tagName)..."
        appendLog("正在下载新版本 \(info.tagName)，请稍候...")

        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            autoreleasepool {
                do {
                    try AppUpdater.downloadAndInstall(downloadUrl: info.downloadUrl) { pct in
                        DispatchQueue.main.async {
                            self?.updateDownloadPercent = pct
                            self?.updateStatusHint = "正在下载更新 \(info.tagName) (\(pct)%)..."
                        }
                    }
                    DispatchQueue.main.async {
                        guard let self = self else { return }
                        AppStorage.setResumeMonitorAfterUpdate(self.isMonitoring)
                        self.appendLog("下载完成，正在应用更新并自动重启...")
                        self.updateStatusHint = "正在替换程序并重启..."
                        self.onRequestQuit?()
                    }
                } catch {
                    DispatchQueue.main.async {
                        guard let self = self else { return }
                        AppStorage.setResumeMonitorAfterUpdate(false)
                        self.isBusyUpdate = false
                        self.updateDownloadPercent = nil
                        self.updateStatusHint = nil
                        let msg = error.localizedDescription
                        self.appendLog("自动更新失败：\(msg)")
                        self.updateOpenFallbackUrl = info.releasePageUrl
                        self.updateOpenFallbackMessage = "自动更新失败：\(msg)\n\n是否用浏览器打开 Releases 页面手动下载？"
                    }
                }
            }
        }
    }

    func updateInterval(_ newSeconds: Int) {
        intervalSeconds = newSeconds
        monitorLock.lock()
        currentIntervalSeconds = newSeconds
        monitorLock.unlock()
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
            monitorLock.lock()
            credentialsUpdated = true
            monitorLock.unlock()
            if showToast {
                saveHint = "✓ 已加密保存"
                appendLog("已加密保存校园网账号：\(u)")
            }
            if isMonitoring {
                signalWake()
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
        monitorGeneration &+= 1
        let gen = monitorGeneration
        networkChangedFlag = true
        wakePending = false
        monitorLock.unlock()

        isMonitoring = true
        visualState = .working
        statusTitle = "正在检测网络..."
        statusSub = "正在检查校园网与外网连通性..."
        refreshMetaText()
        appendLog("后台守护已启动（每 \(intervalSeconds) 秒巡检一次）。")
        onTrayStateChanged?()

        DispatchQueue.global(qos: .utility).async { [weak self] in
            self?.monitorLoop(generation: gen)
        }
    }

    func stopMonitoring(logAndUpdateUI: Bool) {
        guard isMonitoring else { return }
        monitorLock.lock()
        monitorStopFlag = true
        monitorGeneration &+= 1
        monitorLock.unlock()
        signalWake()

        isMonitoring = false
        if logAndUpdateUI {
            // 保持左侧网络指示灯与文字不变，仅关闭外圈光效与守护状态
            refreshMetaText()
            appendLog("已停止后台守护。")
            onTrayStateChanged?()
        }
    }

    private func isMonitorActive(generation: UInt64) -> Bool {
        monitorLock.lock()
        defer { monitorLock.unlock() }
        return !monitorStopFlag && monitorGeneration == generation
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
                self.recordLastCheckTime(Date())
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

                self.recordLastCheckTime(Date())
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
                self.recordLastCheckTime(Date())
                self.refreshMetaText()
                self.onTrayStateChanged?()
            }
        }
    }

    private func monitorLoop(generation: UInt64) {
        var wasOnline: Bool? = nil
        var authBackoffUntil = Date.distantPast
        var consecutiveAuthErrors = 0
        var cachedSession = PortalSession()
        var lastPushedState: VisualState? = nil
        var lastPushedTitle: String = ""
        var lastPushedSub: String = ""

        func pushStatusIfChanged(_ state: VisualState, title: String, sub: String) {
            if lastPushedState == state && lastPushedTitle == title && lastPushedSub == sub {
                return
            }
            lastPushedState = state
            lastPushedTitle = title
            lastPushedSub = sub
            updateStatusAsync(state, title: title, sub: sub)
        }

        while isMonitorActive(generation: generation) {
            autoreleasepool {
                let netChanged = consumeNetworkChanged()
                let online = CampusPortalClient.testInternetOnline()

                if online {
                    // 仅在首次巡检、尚未拿到 IP 或网卡/路由变化时请求网关，稳态在线只走纯 POSIX socket，零 URLSession 分配
                    if !cachedSession.reachable || cachedSession.clientIp.isEmpty || netChanged {
                        let fresh = CampusPortalClient.getSession()
                        if fresh.reachable {
                            cachedSession = fresh
                            let ip = fresh.clientIp
                            DispatchQueue.main.async {
                                if self.lastKnownIp != ip {
                                    self.lastKnownIp = ip
                                }
                            }
                        }
                    }

                    consecutiveAuthErrors = 0
                    authBackoffUntil = Date.distantPast
                    if wasOnline == false {
                        appendLogAsync("网络已恢复在线（IP: \(cachedSession.clientIp)）。")
                    } else if wasOnline == nil {
                        let tag = cachedSession.clientIp.isEmpty ? "外网可达" : cachedSession.clientIp
                        appendLogAsync("初始巡检：网络正常在线（IP: \(tag)）。")
                    }
                    wasOnline = true
                    let sub = cachedSession.clientIp.isEmpty ? "外网连通正常" : "校园网在线 · 本机 IP \(cachedSession.clientIp)"
                    pushStatusIfChanged(.online, title: "网络正常", sub: sub)
                } else {
                    // 1.5 秒快速复核，避免单包抖动误触发
                    if waitWake(seconds: 1.5) && !isMonitorActive(generation: generation) { return }
                    if !isMonitorActive(generation: generation) { return }

                    if CampusPortalClient.testInternetOnline() {
                        wasOnline = true
                        let sub = cachedSession.clientIp.isEmpty ? "外网连通正常" : "校园网在线 · 本机 IP \(cachedSession.clientIp)"
                        pushStatusIfChanged(.online, title: "网络正常", sub: sub)
                    } else {
                        let session = CampusPortalClient.getSession()
                        cachedSession = session
                        if session.reachable {
                            let ip = session.clientIp
                            DispatchQueue.main.async {
                                if self.lastKnownIp != ip {
                                    self.lastKnownIp = ip
                                }
                            }
                        }

                        if !session.reachable {
                            if wasOnline != false {
                                appendLogAsync("检测到网络断开且无法访问认证网关 (172.16.253.3)，等待网卡恢复...")
                            }
                            wasOnline = false
                            pushStatusIfChanged(.warning, title: "网络断开", sub: "暂无法连接 172.16.253.3，网卡恢复后将自动登录")
                        } else {
                            if wasOnline != false {
                                appendLogAsync("检测到校园网掉线（IP: \(session.clientIp)），正在自动重连...")
                            }
                            wasOnline = false

                            monitorLock.lock()
                            let credUpdated = credentialsUpdated
                            if credUpdated { credentialsUpdated = false }
                            monitorLock.unlock()

                            if credUpdated {
                                consecutiveAuthErrors = 0
                                authBackoffUntil = Date.distantPast
                            }

                            if Date() < authBackoffUntil {
                                let remain = Int(ceil(authBackoffUntil.timeIntervalSinceNow))
                                pushStatusIfChanged(.error, title: "登录失败", sub: "为防锁号，约 \(max(1, remain)) 秒后重试（保存新密码会立即生效）")
                            } else {
                                pushStatusIfChanged(.working, title: "正在自动重连...", sub: "正在向 172.16.253.3 提交认证（IP: \(session.clientIp)）")
                                if let cred = AppStorage.loadCredential() {
                                    let lr = CampusPortalClient.login(cred: cred, session: session)
                                    if lr.accepted {
                                        consecutiveAuthErrors = 0
                                        appendLogAsync("自动认证已提交成功，正在验证外网连通性...")
                                        Thread.sleep(forTimeInterval: 2.0)
                                        if CampusPortalClient.testInternetOnline() {
                                            wasOnline = true
                                            appendLogAsync("自动重连成功！外网已恢复（IP: \(session.clientIp)）。")
                                            pushStatusIfChanged(.online, title: "网络正常", sub: "已自动重连 · 本机 IP \(session.clientIp)")
                                        } else {
                                            appendLogAsync("认证已通过，等待链路生效...")
                                            pushStatusIfChanged(.working, title: "等待网络恢复", sub: "将在下一次巡检确认外网状态")
                                        }
                                    } else if lr.alreadyOnline {
                                        appendLogAsync("网关提示 IP 已在线，但外网暂不可达，继续监测...")
                                        pushStatusIfChanged(.warning, title: "外网波动中", sub: "持续监测中，恢复后自动更新状态")
                                    } else if lr.isAuthError {
                                        consecutiveAuthErrors += 1
                                        let waitSec = min(300, 60 * consecutiveAuthErrors)
                                        authBackoffUntil = Date().addingTimeInterval(TimeInterval(waitSec))
                                        appendLogAsync("自动登录失败：\(lr.message)（\(waitSec) 秒后重试）")
                                        pushStatusIfChanged(.error, title: "登录失败", sub: lr.message)
                                    } else {
                                        appendLogAsync("自动登录未成功：\(lr.message)")
                                        pushStatusIfChanged(.warning, title: "重连暂未成功", sub: lr.message)
                                    }
                                } else {
                                    appendLogAsync("未找到已保存的账号密码，请先保存账号。")
                                    pushStatusIfChanged(.error, title: "缺少账号配置", sub: "请打开界面填写并保存校园网账号密码")
                                    authBackoffUntil = Date().addingTimeInterval(60)
                                }
                            }
                        }
                    }
                }

                recordLastCheckTime(Date())
                if isWindowVisibleNow() {
                    DispatchQueue.main.async {
                        if self.isWindowVisible {
                            self.refreshMetaText()
                        }
                    }
                }
            }

            if !isMonitorActive(generation: generation) { break }
            let sleepSec = readIntervalSeconds()
            _ = waitWake(seconds: Double(sleepSec))
        }
    }

    private func updateStatusAsync(_ state: VisualState, title: String, sub: String) {
        DispatchQueue.main.async {
            guard self.isMonitoring else { return }
            let changed = (self.visualState != state || self.statusTitle != title || self.statusSub != sub)
            guard changed else { return }
            self.visualState = state
            self.statusTitle = title
            self.statusSub = sub
            self.onTrayStateChanged?()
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
        let t = readLastCheckTime().map { Self.timeFmt.string(from: $0) } ?? "--"
        let nextText: String
        if isMonitoring {
            nextText = "上次检测：\(t)  ·  每 \(intervalSeconds) 秒自动巡检"
        } else {
            nextText = "上次检测：\(t)  ·  自动巡检未开启"
        }
        if lastCheckText != nextText {
            lastCheckText = nextText
        }
    }
}
