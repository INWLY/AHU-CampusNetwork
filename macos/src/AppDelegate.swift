import AppKit
import SwiftUI
import UserNotifications

final class AppDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate, UNUserNotificationCenterDelegate {
    private let startInTray: Bool
    private var window: NSWindow?
    private var statusItem: NSStatusItem?
    private let model = AppModel()
    private var isExiting = false

    private enum MenuIconKind: Equatable {
        case stopped
        case monitoring
        case error
    }

    private var lastIconKind: MenuIconKind?
    private lazy var iconStopped: NSImage = makeMenuBarIcon(monitoring: false, isError: false)
    private lazy var iconMonitoring: NSImage = makeMenuBarIcon(monitoring: true, isError: false)
    private lazy var iconError: NSImage = makeMenuBarIcon(monitoring: true, isError: true)

    init(startInTray: Bool) {
        self.startInTray = startInTray
        super.init()
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        // 单实例检查：如果已有同 Bundle 进程在运行，激活它并退出
        if let bundleId = Bundle.main.bundleIdentifier {
            let others = NSRunningApplication.runningApplications(withBundleIdentifier: bundleId)
                .filter { $0.processIdentifier != ProcessInfo.processInfo.processIdentifier }
            if let existing = others.first {
                existing.activate(options: [.activateIgnoringOtherApps, .activateAllWindows])
                NSApp.terminate(nil)
                return
            }
        }

        if Bundle.main.bundlePath.hasSuffix(".app") {
            UNUserNotificationCenter.current().delegate = self
        }

        model.onTrayStateChanged = { [weak self] in
            self?.refreshMenuBarIconAndMenu()
        }
        model.onRequestQuit = { [weak self] in
            self?.exitCompletely()
        }
        model.onRequestShowWindow = { [weak self] in
            self?.showMainWindow()
        }

        setupMenuBar()
        refreshMenuBarIconAndMenu()

        if startInTray {
            NSApp.setActivationPolicy(.accessory)
            model.setWindowVisible(false)
            model.onAppLaunched(startInTray: true)
        } else {
            NSApp.setActivationPolicy(.regular)
            showMainWindow()
            model.onAppLaunched(startInTray: false)
        }
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        return false
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        showMainWindow()
        return true
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        return true
    }

    func windowWillClose(_ notification: Notification) {
        guard !isExiting else { return }
        // 点窗口红叉关闭并彻底释放 NSWindow / SwiftUI 视图树，仅留顶部菜单栏静默运行，后台内存降至最低
        model.setWindowVisible(false)
        let closingWin = window
        closingWin?.delegate = nil
        window = nil
        DispatchQueue.main.async {
            closingWin?.contentViewController = nil
        }
        NSApp.setActivationPolicy(.accessory)
    }

    func windowDidMiniaturize(_ notification: Notification) {
        model.setWindowVisible(false)
    }

    func windowDidDeminiaturize(_ notification: Notification) {
        syncWindowVisibility()
    }

    func windowDidChangeOcclusionState(_ notification: Notification) {
        syncWindowVisibility()
    }

    func applicationDidHide(_ notification: Notification) {
        model.setWindowVisible(false)
    }

    func applicationDidUnhide(_ notification: Notification) {
        syncWindowVisibility()
    }

    private func syncWindowVisibility() {
        guard let win = window else {
            model.setWindowVisible(false)
            return
        }
        let visible = win.isVisible && !win.isMiniaturized && win.occlusionState.contains(.visible)
        model.setWindowVisible(visible)
    }

    private func setupMainWindow() {
        let hosting = NSHostingController(rootView: MainView(model: model))
        let win = NSWindow(contentViewController: hosting)
        win.title = ""
        win.titleVisibility = .hidden
        win.styleMask = [.titled, .closable, .miniaturizable]
        win.isReleasedWhenClosed = false
        win.backgroundColor = NSColor(red: 0.953, green: 0.965, blue: 0.984, alpha: 1.0)
        win.delegate = self
        win.center()
        self.window = win
    }

    private func setupMenuBar() {
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        if let button = item.button {
            button.action = #selector(onStatusBarClicked(_:))
            button.target = self
            button.sendAction(on: [.leftMouseUp, .rightMouseUp])
        }
        self.statusItem = item
    }

    @objc private func onStatusBarClicked(_ sender: NSStatusBarButton) {
        let event = NSApp.currentEvent
        if event?.type == .rightMouseUp {
            let menu = buildContextMenu()
            statusItem?.menu = menu
            statusItem?.button?.performClick(nil)
            statusItem?.menu = nil
        } else {
            showMainWindow()
        }
    }

    private func buildContextMenu() -> NSMenu {
        let menu = NSMenu()
        let monitoring = model.isMonitoring

        let statusItemMenu = NSMenuItem(
            title: "状态：\(model.statusTitle) · \(monitoring ? "守护中" : "未守护")",
            action: nil,
            keyEquivalent: ""
        )
        statusItemMenu.isEnabled = false
        menu.addItem(statusItemMenu)
        menu.addItem(NSMenuItem.separator())

        let openItem = NSMenuItem(title: "打开主界面", action: #selector(onOpenWindow), keyEquivalent: "")
        openItem.target = self
        menu.addItem(openItem)

        let checkItem = NSMenuItem(title: "立即检测 / 登录", action: #selector(onCheckNow), keyEquivalent: "")
        checkItem.target = self
        menu.addItem(checkItem)

        let logoutItem = NSMenuItem(title: "注销本机下线", action: #selector(onLogout), keyEquivalent: "")
        logoutItem.target = self
        menu.addItem(logoutItem)

        let toggleItem = NSMenuItem(
            title: monitoring ? "停止守护" : "启动后台守护",
            action: #selector(onToggleMonitor),
            keyEquivalent: ""
        )
        toggleItem.target = self
        menu.addItem(toggleItem)

        let autostartItem = NSMenuItem(
            title: "开机自动启动",
            action: #selector(onToggleAutostart),
            keyEquivalent: ""
        )
        autostartItem.state = model.autostartEnabled ? .on : .off
        autostartItem.target = self
        menu.addItem(autostartItem)

        menu.addItem(NSMenuItem.separator())

        let quitItem = NSMenuItem(title: "彻底退出", action: #selector(onQuitMenu), keyEquivalent: "q")
        quitItem.target = self
        menu.addItem(quitItem)
        return menu
    }

    private func refreshMenuBarIconAndMenu() {
        let monitoring = model.isMonitoring
        let isError = (model.visualState == .error)
        let kind: MenuIconKind = (isError && monitoring) ? .error : (monitoring ? .monitoring : .stopped)
        if lastIconKind != kind {
            lastIconKind = kind
            switch kind {
            case .error: statusItem?.button?.image = iconError
            case .monitoring: statusItem?.button?.image = iconMonitoring
            case .stopped: statusItem?.button?.image = iconStopped
            }
        }
        statusItem?.button?.toolTip = "AHU校园网助手 - \(model.statusTitle)\(monitoring ? " (守护中)" : " (未守护)")"
    }

    private func makeMenuBarIcon(monitoring: Bool, isError: Bool) -> NSImage {
        let size = NSSize(width: 18, height: 18)
        let img = NSImage(size: size, flipped: false) { rect in
            let bgColor: NSColor
            if isError && monitoring {
                bgColor = NSColor(red: 0.86, green: 0.15, blue: 0.15, alpha: 1.0)
            } else if monitoring {
                bgColor = NSColor(red: 0.15, green: 0.39, blue: 0.92, alpha: 1.0) // 守护开启：蓝色
            } else {
                bgColor = NSColor(red: 0.45, green: 0.51, blue: 0.59, alpha: 1.0) // 未开启：灰色
            }

            let badgeRect = rect.insetBy(dx: 1, dy: 1)
            let path = NSBezierPath(roundedRect: badgeRect, xRadius: 4.5, yRadius: 4.5)
            bgColor.setFill()
            path.fill()

            NSColor.white.setStroke()
            NSColor.white.setFill()
            let cx = rect.midX
            let cy = rect.minY + rect.height * 0.31

            for r in [CGFloat(5.6), CGFloat(3.4)] {
                let arc = NSBezierPath()
                arc.appendArc(withCenter: NSPoint(x: cx, y: cy), radius: r, startAngle: 42, endAngle: 138)
                arc.lineWidth = 1.6
                arc.lineCapStyle = .round
                arc.stroke()
            }
            let dotR: CGFloat = 1.25
            NSBezierPath(ovalIn: NSRect(x: cx - dotR, y: cy - dotR, width: dotR * 2, height: dotR * 2)).fill()
            return true
        }
        img.isTemplate = false
        return img
    }

    private func showMainWindow() {
        if window == nil {
            setupMainWindow()
        }
        NSApp.setActivationPolicy(.regular)
        model.setWindowVisible(true)
        model.refreshMetaText()
        window?.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    private func exitCompletely() {
        isExiting = true
        model.stopMonitoring(logAndUpdateUI: false)
        if let item = statusItem {
            NSStatusBar.system.removeStatusItem(item)
            statusItem = nil
        }
        NSApp.terminate(nil)
    }

    @objc private func onOpenWindow() { showMainWindow() }
    @objc private func onCheckNow() { model.checkAndLoginNow() }
    @objc private func onLogout() {
        showMainWindow()
        model.requestLogoutConfirmation()
    }
    @objc private func onToggleMonitor() { model.toggleMonitoring() }
    @objc private func onToggleAutostart() { model.setAutostart(!model.autostartEnabled) }
    @objc private func onQuitMenu() { exitCompletely() }

    // MARK: - UNUserNotificationCenterDelegate（前台也展示桌面通知，点击通知弹出主窗口）
    func userNotificationCenter(
        _ center: UNUserNotificationCenter,
        willPresent notification: UNNotification,
        withCompletionHandler completionHandler: @escaping (UNNotificationPresentationOptions) -> Void
    ) {
        completionHandler([.banner, .sound, .list])
    }

    func userNotificationCenter(
        _ center: UNUserNotificationCenter,
        didReceive response: UNNotificationResponse,
        withCompletionHandler completionHandler: @escaping () -> Void
    ) {
        DispatchQueue.main.async { [weak self] in
            self?.showMainWindow()
        }
        completionHandler()
    }
}
