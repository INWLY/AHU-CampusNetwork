import SwiftUI
import AppKit

// MARK: - 颜色工具
extension Color {
    init(hex: UInt32, alpha: Double = 1.0) {
        self.init(
            .sRGB,
            red: Double((hex >> 16) & 0xFF) / 255.0,
            green: Double((hex >> 8) & 0xFF) / 255.0,
            blue: Double(hex & 0xFF) / 255.0,
            opacity: alpha
        )
    }
}

// MARK: - 蓝色 Wi-Fi 徽标
struct WifiLogoBadge: View {
    let glowing: Bool

    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 11, style: .continuous)
                .fill(
                    LinearGradient(
                        colors: [Color(hex: 0x2563EB), Color(hex: 0x0EA5E9)],
                        startPoint: .topLeading,
                        endPoint: .bottomTrailing
                    )
                )
                .frame(width: 38, height: 38)
                .shadow(color: glowing ? Color(hex: 0x2563EB, alpha: 0.45) : .clear, radius: 10, x: 0, y: 0)

            Canvas { ctx, size in
                let cx = size.width * 0.5
                let cy = size.height * 0.68
                for ratio in [0.36, 0.22] {
                    let r = size.width * ratio
                    var p = Path()
                    p.addArc(center: CGPoint(x: cx, y: cy), radius: r, startAngle: .degrees(222), endAngle: .degrees(318), clockwise: false)
                    ctx.stroke(p, with: .color(.white), style: StrokeStyle(lineWidth: 2.2, lineCap: .round))
                }
                let dotR: CGFloat = 2.0
                ctx.fill(Path(ellipseIn: CGRect(x: cx - dotR, y: cy - dotR, width: dotR * 2, height: dotR * 2)), with: .color(.white))
            }
            .frame(width: 24, height: 24)
        }
    }
}

// MARK: - 外圈环绕蓝色星尘粒子特效（窗口隐藏或停止守护时自动停帧，0 CPU）
struct OrbitParticlesOverlay: View {
    let active: Bool

    private struct ParticleSpec {
        let basePhase: Double
        let speedFactor: Double
        let driftPhase: Double
        let driftAmp: Double
        let twinkleSpeed: Double
        let size: CGFloat
        let color: Color
        let baseOpacity: Double
    }

    private static let specs: [ParticleSpec] = {
        let palette: [Color] = [
            Color(hex: 0xE0F2FE),
            Color(hex: 0x7DD3FC),
            Color(hex: 0x38BDF8),
            Color(hex: 0x60A5FA),
            Color(hex: 0x3B82F6)
        ]
        return (0..<16).map { i in
            let frac = Double(i) / 16.0
            let jitter = sin(Double(i) * 1.7) * 0.018
            return ParticleSpec(
                basePhase: frac + jitter,
                speedFactor: 0.85 + Double(i % 4) * 0.08,
                driftPhase: Double(i) * 0.91,
                driftAmp: 1.5 + Double(i % 3) * 0.8,
                twinkleSpeed: 2.0 + Double(i % 4) * 0.45,
                size: CGFloat(2.8 + Double(i % 3) * 0.85),
                color: palette[i % palette.count],
                baseOpacity: 0.82
            )
        }
    }()

    var body: some View {
        if active {
            TimelineView(.animation(minimumInterval: 1.0 / 20.0, paused: !active)) { timeline in
                let sec = timeline.date.timeIntervalSinceReferenceDate
                Canvas { ctx, size in
                    let w = size.width
                    let h = size.height
                    guard w > 40, h > 40 else { return }
                    let r: CGFloat = 14
                    let lapPeriod = 15.0

                    for p in Self.specs {
                        var t = (sec / lapPeriod) * p.speedFactor + p.basePhase
                        t = t - floor(t)
                        let offsetOut = sin(sec * 1.8 + p.driftPhase) * p.driftAmp
                        let twinkle = 0.28 + 0.72 * (0.5 + 0.5 * sin(sec * p.twinkleSpeed + p.driftPhase * 1.5))
                        let (pt, normal) = pointOnRoundedRect(t: t, w: w, h: h, r: r)
                        let cx = pt.x + normal.x * offsetOut
                        let cy = pt.y + normal.y * offsetOut

                        // 柔光外晕 + 高亮星核
                        let haloR = p.size * 1.6
                        let haloRect = CGRect(x: cx - haloR, y: cy - haloR, width: haloR * 2, height: haloR * 2)
                        ctx.opacity = p.baseOpacity * twinkle * 0.45
                        ctx.fill(Path(ellipseIn: haloRect), with: .color(Color(hex: 0x38BDF8)))

                        let coreRect = CGRect(x: cx - p.size * 0.5, y: cy - p.size * 0.5, width: p.size, height: p.size)
                        ctx.opacity = p.baseOpacity * twinkle
                        ctx.fill(Path(ellipseIn: coreRect), with: .color(p.color))
                    }
                }
                .allowsHitTesting(false)
            }
        }
    }

    private func pointOnRoundedRect(t: Double, w: CGFloat, h: CGFloat, r: CGFloat) -> (CGPoint, CGPoint) {
        let lTop = max(0, w - 2 * r)
        let lSide = max(0, h - 2 * r)
        let arc = 0.5 * CGFloat.pi * r
        let total = 2 * lTop + 2 * lSide + 4 * arc
        var d = CGFloat(t) * total

        if d <= lTop { return (CGPoint(x: r + d, y: 0.5), CGPoint(x: 0, y: -1)) }
        d -= lTop
        if d <= arc {
            let a = -0.5 * CGFloat.pi + d / r
            let nx = cos(a), ny = sin(a)
            return (CGPoint(x: w - r + r * nx, y: r + r * ny), CGPoint(x: nx, y: ny))
        }
        d -= arc
        if d <= lSide { return (CGPoint(x: w - 0.5, y: r + d), CGPoint(x: 1, y: 0)) }
        d -= lSide
        if d <= arc {
            let a = d / r
            let nx = cos(a), ny = sin(a)
            return (CGPoint(x: w - r + r * nx, y: h - r + r * ny), CGPoint(x: nx, y: ny))
        }
        d -= arc
        if d <= lTop { return (CGPoint(x: w - r - d, y: h - 0.5), CGPoint(x: 0, y: 1)) }
        d -= lTop
        if d <= arc {
            let a = 0.5 * CGFloat.pi + d / r
            let nx = cos(a), ny = sin(a)
            return (CGPoint(x: r + r * nx, y: h - r + r * ny), CGPoint(x: nx, y: ny))
        }
        d -= arc
        if d <= lSide { return (CGPoint(x: 0.5, y: h - r - d), CGPoint(x: -1, y: 0)) }
        d -= lSide
        let aEnd = CGFloat.pi + d / r
        let nx = cos(aEnd), ny = sin(aEnd)
        return (CGPoint(x: r + r * nx, y: r + r * ny), CGPoint(x: nx, y: ny))
    }
}

// MARK: - 主界面
struct MainView: View {
    @ObservedObject var model: AppModel
    // 使用显式 State<Bool> 存储属性，兼容仅安装 CommandLineTools（无 SwiftUIMacros 插件）的本地编译环境
    private var _showAboutPopover = State(initialValue: false)
    private var _copiedWechat = State(initialValue: false)
    private var _glowBreath = State(initialValue: false)
    private var _pulseWave = State(initialValue: false)

    init(model: AppModel) {
        self._model = ObservedObject(wrappedValue: model)
    }

    private var showAboutPopover: Bool {
        get { _showAboutPopover.wrappedValue }
        nonmutating set { _showAboutPopover.wrappedValue = newValue }
    }
    private var copiedWechat: Bool {
        get { _copiedWechat.wrappedValue }
        nonmutating set { _copiedWechat.wrappedValue = newValue }
    }
    private var glowBreath: Bool {
        get { _glowBreath.wrappedValue }
        nonmutating set { _glowBreath.wrappedValue = newValue }
    }
    private var pulseWave: Bool {
        get { _pulseWave.wrappedValue }
        nonmutating set { _pulseWave.wrappedValue = newValue }
    }

    private var activeVisual: Bool {
        model.isMonitoring && model.isWindowVisible
    }

    private var dotColor: Color {
        switch model.visualState {
        case .online: return Color(hex: 0x2563EB)
        case .working: return Color(hex: 0x0EA5E9)
        case .warning: return Color(hex: 0xD97706)
        case .error: return Color(hex: 0xDC2626)
        case .stopped: return Color(hex: 0x64748B)
        }
    }

    private var haloColor: Color {
        switch model.visualState {
        case .online: return Color(hex: 0xDBEAFE)
        case .working: return Color(hex: 0xE0F2FE)
        case .warning: return Color(hex: 0xFEF3C7)
        case .error: return Color(hex: 0xFEE2E2)
        case .stopped: return Color(hex: 0xE2E8F0)
        }
    }

    private var cardBorderColor: Color {
        guard model.isMonitoring else { return Color(hex: 0xE2E8F0) }
        switch model.visualState {
        case .online: return Color(hex: 0x60A5FA)
        case .working: return Color(hex: 0x38BDF8)
        case .warning: return Color(hex: 0xFCD34D)
        case .error: return Color(hex: 0xFCA5A5)
        case .stopped: return Color(hex: 0xE2E8F0)
        }
    }

    private var cardTopTint: Color {
        guard model.isMonitoring else { return .white }
        switch model.visualState {
        case .online: return Color(hex: 0xF0F7FF)
        case .working: return Color(hex: 0xEFF9FF)
        case .warning: return Color(hex: 0xFFFBEB)
        case .error: return Color(hex: 0xFEF2F2)
        case .stopped: return .white
        }
    }

    var body: some View {
        VStack(spacing: 13) {
            headerSection
            statusHeroCard
            accountCard
            logCard
            updateBannerSection
            footerBar
        }
        .padding(.horizontal, 18)
        .padding(.top, 14)
        .padding(.bottom, 14)
        .frame(width: 548)
        .background(Color(hex: 0xF3F6FB))
        .onAppear {
            syncAnimations(running: activeVisual)
        }
        .onChange(of: activeVisual) { running in
            syncAnimations(running: running)
        }
        .alert("提示", isPresented: Binding(
            get: { model.alertMessage != nil },
            set: { if !$0 { model.alertMessage = nil } }
        )) {
            Button("确定", role: .cancel) { model.alertMessage = nil }
        } message: {
            Text(model.alertMessage ?? "")
        }
        .alert("确认注销下线", isPresented: $model.showLogoutConfirm) {
            Button("取消", role: .cancel) {}
            Button("确定注销", role: .destructive) {
                model.performLogoutConfirmed()
            }
        } message: {
            Text(model.isMonitoring
                 ? "确定要将本台设备从校园网强制踢下线吗？注销前将自动停止后台守护，避免立即重连。"
                 : "确定要将本台设备从校园网强制踢下线吗？")
        }
        .alert("发现新版本", isPresented: $model.showUpdateConfirm) {
            Button("暂不更新", role: .cancel) {}
            Button("立即更新") {
                model.performUpdateConfirmed()
            }
        } message: {
            Text(updateConfirmMessage)
        }
        .alert("紧急更新提示", isPresented: $model.showUrgentUpdatePrompt) {
            Button("立即更新") {
                model.performUpdateConfirmed()
            }
        } message: {
            Text(urgentUpdateMessage)
        }
        .alert("更新提示", isPresented: Binding(
            get: { model.updateOpenFallbackMessage != nil },
            set: { if !$0 { model.updateOpenFallbackMessage = nil; model.updateOpenFallbackUrl = nil } }
        )) {
            Button("取消", role: .cancel) {
                model.updateOpenFallbackMessage = nil
                model.updateOpenFallbackUrl = nil
            }
            Button("打开 Releases 页面") {
                if let urlStr = model.updateOpenFallbackUrl, let url = URL(string: urlStr) {
                    NSWorkspace.shared.open(url)
                }
                model.updateOpenFallbackMessage = nil
                model.updateOpenFallbackUrl = nil
            }
        } message: {
            Text(model.updateOpenFallbackMessage ?? "")
        }
    }

    private var updateConfirmMessage: String {
        guard let info = model.availableUpdate else { return "" }
        var text = "发现新版本：\(info.tagName)（当前版本：v\(AppUpdater.currentVersion)）"
        if !info.releaseNotes.isEmpty {
            let brief = info.releaseNotes.count > 360
                ? String(info.releaseNotes.prefix(360)) + "..."
                : info.releaseNotes
            text += "\n\n更新说明：\n\(brief)"
        }
        text += "\n\n是否立即自动下载并更新？（更新后将自动解除隔离并重启，账号、日志与后台守护状态完全保留）"
        return text
    }

    private var urgentUpdateMessage: String {
        guard let info = model.availableUpdate else { return "" }
        var text = "检测到紧急更新：\(info.tagName)（当前版本：v\(AppUpdater.currentVersion)）\n本版本包含重要修复，需要立即更新后继续使用。"
        if !info.releaseNotes.isEmpty {
            let brief = info.releaseNotes.count > 360
                ? String(info.releaseNotes.prefix(360)) + "..."
                : info.releaseNotes
            text += "\n\n更新说明：\n\(brief)"
        }
        text += "\n\n点击「立即更新」自动下载并重启（账号、日志与后台守护状态完全保留）。"
        return text
    }

    private func syncAnimations(running: Bool) {
        if running {
            glowBreath = false
            pulseWave = false
            withAnimation(.easeInOut(duration: 2.2).repeatForever(autoreverses: true)) {
                glowBreath = true
            }
            withAnimation(.easeOut(duration: 1.8).repeatForever(autoreverses: false)) {
                pulseWave = true
            }
        } else {
            withAnimation(.linear(duration: 0.01)) {
                glowBreath = false
                pulseWave = false
            }
        }
    }

    // MARK: - 顶部标题
    private var headerSection: some View {
        HStack(spacing: 12) {
            WifiLogoBadge(glowing: activeVisual)
            VStack(alignment: .leading, spacing: 2) {
                Text("AHU校园网自动登录助手")
                    .font(.system(size: 17, weight: .bold))
                    .foregroundColor(Color(hex: 0x0F172A))
                Text("适配 172.16.253.3 · 断线自动重连 · 顶部菜单栏静默运行")
                    .font(.system(size: 11.5))
                    .foregroundColor(Color(hex: 0x64748B))
            }
            Spacer()
        }
        .padding(.horizontal, 2)
    }

    // MARK: - 状态主卡片
    private var statusHeroCard: some View {
        ZStack {
            VStack(alignment: .leading, spacing: 0) {
                HStack(alignment: .center, spacing: 12) {
                    ZStack {
                        if activeVisual {
                            Circle()
                                .fill(dotColor)
                                .frame(width: 26, height: 26)
                                .scaleEffect(pulseWave ? 1.58 : 0.95)
                                .opacity(pulseWave ? 0.0 : 0.52)
                        }
                        Circle()
                            .fill(haloColor)
                            .frame(width: 26, height: 26)
                        Circle()
                            .fill(dotColor)
                            .frame(width: 12, height: 12)
                            .shadow(color: activeVisual ? dotColor.opacity(0.85) : .clear, radius: 6)
                    }
                    .frame(width: 32, height: 32)

                    VStack(alignment: .leading, spacing: 3) {
                        HStack(spacing: 8) {
                            Text(model.statusTitle)
                                .font(.system(size: 15.5, weight: .bold))
                                .foregroundColor(Color(hex: 0x0F172A))
                            Text(model.isMonitoring ? "● 守护中" : "未守护")
                                .font(.system(size: 10.5, weight: .semibold))
                                .foregroundColor(model.isMonitoring
                                                 ? (model.visualState == .error ? Color(hex: 0xDC2626) : Color(hex: 0x1D4ED8))
                                                 : Color(hex: 0x64748B))
                                .padding(.horizontal, 7)
                                .padding(.vertical, 2)
                                .background(
                                    Capsule().fill(model.isMonitoring
                                                   ? (model.visualState == .error ? Color(hex: 0xFEE2E2) : Color(hex: 0xDBEAFE))
                                                   : Color(hex: 0xF1F5F9))
                                )
                        }
                        Text(model.statusSub)
                            .font(.system(size: 12))
                            .foregroundColor(Color(hex: 0x475569))
                            .lineLimit(1)
                    }

                    Spacer()

                    Button(action: { model.toggleMonitoring() }) {
                        Text(model.isMonitoring ? "停止守护" : "启动后台守护")
                            .font(.system(size: 13, weight: .semibold))
                            .foregroundColor(model.isMonitoring ? Color(hex: 0xDC2626) : .white)
                            .frame(minWidth: 112)
                            .padding(.vertical, 8)
                            .padding(.horizontal, 12)
                            .background(
                                RoundedRectangle(cornerRadius: 8, style: .continuous)
                                    .fill(model.isMonitoring ? Color(hex: 0xFEF2F2) : Color(hex: 0x2563EB))
                            )
                            .overlay(
                                RoundedRectangle(cornerRadius: 8, style: .continuous)
                                    .stroke(model.isMonitoring ? Color(hex: 0xFECACA) : .clear, lineWidth: 1)
                            )
                    }
                    .buttonStyle(.plain)
                }

                Text(model.lastCheckText)
                    .font(.system(size: 11.5))
                    .foregroundColor(Color(hex: 0x94A3B8))
                    .padding(.leading, 44)
                    .padding(.top, 4)
                    .padding(.bottom, 12)

                Rectangle()
                    .fill(Color(hex: 0xF1F5F9))
                    .frame(height: 1)
                    .padding(.bottom, 12)

                HStack(spacing: 8) {
                    Button(action: { model.checkAndLoginNow() }) {
                        Text(model.isBusyCheck ? "检测中..." : "立即检测 / 登录")
                            .font(.system(size: 12.5))
                            .foregroundColor(Color(hex: 0x334155))
                            .padding(.horizontal, 12)
                            .padding(.vertical, 6)
                            .background(RoundedRectangle(cornerRadius: 7).fill(Color(hex: 0xF8FAFC)))
                            .overlay(RoundedRectangle(cornerRadius: 7).stroke(Color(hex: 0xCBD5E1), lineWidth: 1))
                    }
                    .buttonStyle(.plain)
                    .disabled(model.isBusyCheck || model.isBusyLogout)

                    Button(action: { model.requestLogoutConfirmation() }) {
                        Text(model.isBusyLogout ? "注销中..." : "注销下线")
                            .font(.system(size: 12.5))
                            .foregroundColor(Color(hex: 0xDC2626))
                            .padding(.horizontal, 12)
                            .padding(.vertical, 6)
                            .background(RoundedRectangle(cornerRadius: 7).fill(Color(hex: 0xFFF5F5)))
                            .overlay(RoundedRectangle(cornerRadius: 7).stroke(Color(hex: 0xFECACA), lineWidth: 1))
                    }
                    .buttonStyle(.plain)
                    .disabled(model.isBusyCheck || model.isBusyLogout)

                    Spacer()

                    HStack(spacing: 6) {
                        Text("开机自启")
                            .font(.system(size: 12.5))
                            .foregroundColor(Color(hex: 0x334155))
                        Toggle("", isOn: Binding(
                            get: { model.autostartEnabled },
                            set: { model.setAutostart($0) }
                        ))
                        .toggleStyle(.switch)
                        .labelsHidden()
                        .controlSize(.small)
                        Text(model.autostartEnabled ? "已开启" : "未开启")
                            .font(.system(size: 12))
                            .foregroundColor(model.autostartEnabled ? Color(hex: 0x16A34A) : Color(hex: 0x64748B))
                            .frame(width: 40, alignment: .leading)
                    }
                }
            }
            .padding(16)
            .background(
                ZStack {
                    if activeVisual {
                        // 独立静态阴影层 + 纯 GPU 图层透明度呼吸动画，避免每帧重绘整个卡片文字与控件的阴影
                        RoundedRectangle(cornerRadius: 14, style: .continuous)
                            .fill(.white)
                            .shadow(color: dotColor.opacity(0.38), radius: 14, x: 0, y: 0)
                            .opacity(glowBreath ? 1.0 : 0.42)
                    }
                    RoundedRectangle(cornerRadius: 14, style: .continuous)
                        .fill(LinearGradient(colors: [cardTopTint, .white], startPoint: .topLeading, endPoint: .bottomTrailing))
                }
            )
            .overlay(
                RoundedRectangle(cornerRadius: 14, style: .continuous)
                    .stroke(cardBorderColor, lineWidth: model.isMonitoring ? 1.5 : 1.0)
            )

            OrbitParticlesOverlay(active: activeVisual)
        }
    }

    // MARK: - 账号设置卡片
    private var accountCard: some View {
        VStack(alignment: .leading, spacing: 11) {
            HStack {
                Text("校园网账号设置")
                    .font(.system(size: 13.5, weight: .semibold))
                    .foregroundColor(Color(hex: 0x0F172A))
                Spacer()
                Text(model.hasSavedCredential ? "已加密保存" : "未配置")
                    .font(.system(size: 11.5, weight: .semibold))
                    .foregroundColor(model.hasSavedCredential ? Color(hex: 0x15803D) : Color(hex: 0xB45309))
                    .padding(.horizontal, 9)
                    .padding(.vertical, 3)
                    .background(Capsule().fill(model.hasSavedCredential ? Color(hex: 0xDCFCE7) : Color(hex: 0xFEF3C7)))
            }

            HStack(spacing: 10) {
                Text("账号")
                    .font(.system(size: 13))
                    .foregroundColor(Color(hex: 0x475569))
                    .frame(width: 44, alignment: .leading)
                TextField("请输入校园网账号", text: $model.username)
                    .textFieldStyle(.roundedBorder)
                    .onChange(of: model.username) { _ in model.saveHint = "" }
            }

            HStack(spacing: 10) {
                Text("密码")
                    .font(.system(size: 13))
                    .foregroundColor(Color(hex: 0x475569))
                    .frame(width: 44, alignment: .leading)
                Group {
                    if model.showPassword {
                        TextField("请输入校园网密码", text: $model.password)
                    } else {
                        SecureField("请输入校园网密码", text: $model.password)
                    }
                }
                .textFieldStyle(.roundedBorder)
                .onChange(of: model.password) { _ in model.saveHint = "" }

                Toggle("显示", isOn: $model.showPassword)
                    .toggleStyle(.checkbox)
                    .font(.system(size: 12))
                    .foregroundColor(Color(hex: 0x475569))
            }

            HStack {
                HStack(spacing: 8) {
                    Text("巡检间隔")
                        .font(.system(size: 12.5))
                        .foregroundColor(Color(hex: 0x475569))
                    Picker("", selection: Binding(
                        get: { model.intervalSeconds },
                        set: { model.updateInterval($0) }
                    )) {
                        Text("5 秒").tag(5)
                        Text("10 秒 (推荐)").tag(10)
                        Text("15 秒").tag(15)
                        Text("30 秒").tag(30)
                    }
                    .labelsHidden()
                    .frame(width: 118)
                }

                Spacer()

                if !model.saveHint.isEmpty {
                    Text(model.saveHint)
                        .font(.system(size: 12))
                        .foregroundColor(Color(hex: 0x16A34A))
                }

                Button(action: { _ = model.saveCredentialsFromUI(showToast: true) }) {
                    Text("保存账号")
                        .font(.system(size: 12.5))
                        .foregroundColor(Color(hex: 0x334155))
                        .padding(.horizontal, 14)
                        .padding(.vertical, 6)
                        .background(RoundedRectangle(cornerRadius: 7).fill(Color(hex: 0xF8FAFC)))
                        .overlay(RoundedRectangle(cornerRadius: 7).stroke(Color(hex: 0xCBD5E1), lineWidth: 1))
                }
                .buttonStyle(.plain)
            }
        }
        .padding(16)
        .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(.white))
        .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).stroke(Color(hex: 0xE2E8F0), lineWidth: 1))
    }

    // MARK: - 实时运行记录卡片（最多显示 30 条，8 行清晰可见）
    private var logCard: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("实时运行记录")
                    .font(.system(size: 13.5, weight: .semibold))
                    .foregroundColor(Color(hex: 0x0F172A))
                Spacer()
                Button("打开日志目录") { model.openLogFolder() }
                    .buttonStyle(.plain)
                    .font(.system(size: 12))
                    .foregroundColor(Color(hex: 0x2563EB))
                Button("清空显示") { model.clearDisplayedLogs() }
                    .buttonStyle(.plain)
                    .font(.system(size: 12))
                    .foregroundColor(Color(hex: 0x2563EB))
                    .padding(.leading, 8)
            }

            ScrollViewReader { proxy in
                ScrollView(.vertical, showsIndicators: true) {
                    LazyVStack(alignment: .leading, spacing: 0) {
                        ForEach(model.logs) { entry in
                            HStack(alignment: .top, spacing: 6) {
                                Text(entry.time)
                                    .font(.system(size: 12, design: .monospaced))
                                    .foregroundColor(Color(hex: 0x64748B))
                                    .frame(width: 146, alignment: .leading)
                                Text(entry.message)
                                    .font(.system(size: 12))
                                    .foregroundColor(logMessageColor(entry.message))
                                    .frame(maxWidth: .infinity, alignment: .leading)
                                    .fixedSize(horizontal: false, vertical: true)
                            }
                            .padding(.horizontal, 6)
                            .frame(minHeight: 26, alignment: .leading)
                            .id(entry.id)
                        }
                    }
                }
                .frame(height: 208)
                .background(RoundedRectangle(cornerRadius: 8).fill(Color(hex: 0xF8FAFC)))
                .overlay(RoundedRectangle(cornerRadius: 8).stroke(Color(hex: 0xE2E8F0), lineWidth: 1))
                .onChange(of: model.logs.last?.id) { lastId in
                    if let id = lastId {
                        proxy.scrollTo(id, anchor: .bottom)
                    }
                }
                .onAppear {
                    if let id = model.logs.last?.id {
                        proxy.scrollTo(id, anchor: .bottom)
                    }
                }
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 12)
        .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(.white))
        .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).stroke(Color(hex: 0xE2E8F0), lineWidth: 1))
    }

    private func logMessageColor(_ msg: String) -> Color {
        if msg.contains("成功") || msg.contains("恢复") || msg.contains("正常在线") {
            return Color(hex: 0x15803D)
        }
        if msg.contains("失败") || msg.contains("错误") || msg.contains("异常") {
            return Color(hex: 0xDC2626)
        }
        if msg.contains("掉线") || msg.contains("断开") || msg.contains("无法") {
            return Color(hex: 0xB45309)
        }
        return Color(hex: 0x334155)
    }

    // MARK: - 底部紧凑更新提示条（普通更新可选择暂不更新，紧急更新必须立即更新）
    @ViewBuilder
    private var updateBannerSection: some View {
        if let info = model.availableUpdate, model.hasAvailableUpdate, (!model.updateBannerDismissed || info.isUrgent) {
            let urgent = info.isUrgent
            HStack(spacing: 8) {
                Text(urgent ? "紧急更新" : "新版本")
                    .font(.system(size: 10.5, weight: .semibold))
                    .foregroundColor(urgent ? Color(hex: 0xDC2626) : Color(hex: 0x1D4ED8))
                    .padding(.horizontal, 7)
                    .padding(.vertical, 2)
                    .background(Capsule().fill(urgent ? Color(hex: 0xFEE2E2) : Color(hex: 0xDBEAFE)))

                Text(urgent
                     ? "发现紧急版本 \(info.tagName)，必须立即更新"
                     : "发现新版本 \(info.tagName)（当前 v\(AppUpdater.currentVersion)）")
                    .font(.system(size: 12, weight: .medium))
                    .foregroundColor(urgent ? Color(hex: 0x991B1B) : Color(hex: 0x1E3A8A))
                    .lineLimit(1)

                Spacer()

                if !urgent {
                    Button(action: { model.dismissUpdateBanner() }) {
                        Text("暂不更新")
                            .font(.system(size: 11.5))
                            .foregroundColor(Color(hex: 0x475569))
                            .padding(.horizontal, 9)
                            .padding(.vertical, 4)
                            .background(RoundedRectangle(cornerRadius: 6).fill(.white))
                            .overlay(RoundedRectangle(cornerRadius: 6).stroke(Color(hex: 0xCBD5E1), lineWidth: 1))
                    }
                    .buttonStyle(.plain)
                    .disabled(model.isBusyUpdate)
                }

                Button(action: { model.performUpdateConfirmed() }) {
                    Text(model.isBusyUpdate
                         ? (model.updateDownloadPercent.map { "下载中 \($0)%" } ?? "更新中...")
                         : "立即更新")
                        .font(.system(size: 11.5, weight: .semibold))
                        .foregroundColor(.white)
                        .padding(.horizontal, 11)
                        .padding(.vertical, 4)
                        .background(RoundedRectangle(cornerRadius: 6).fill(urgent ? Color(hex: 0xDC2626) : Color(hex: 0x2563EB)))
                }
                .buttonStyle(.plain)
                .disabled(model.isBusyUpdate)
            }
            .padding(.horizontal, 11)
            .padding(.vertical, 7)
            .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(urgent ? Color(hex: 0xFEF2F2) : Color(hex: 0xEFF6FF)))
            .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous).stroke(urgent ? Color(hex: 0xFCA5A5) : Color(hex: 0x93C5FD), lineWidth: 1))
            .help(info.releaseNotes.isEmpty ? "点击右侧立即更新至 \(info.tagName)" : info.releaseNotes)
        }
    }

    // MARK: - 底部栏（左下角 ⓘ + 检查更新图标 + 右下角 彻底退出）
    private var footerBar: some View {
        HStack {
            HStack(spacing: 6) {
                Button(action: {
                    copiedWechat = false
                    showAboutPopover.toggle()
                }) {
                    Image(systemName: "info.circle")
                        .font(.system(size: 14, weight: .medium))
                        .foregroundColor(Color(hex: 0x64748B))
                        .frame(width: 28, height: 28)
                        .background(Circle().fill(.white))
                        .overlay(Circle().stroke(Color(hex: 0xDCE3EE), lineWidth: 1))
                }
                .buttonStyle(.plain)
                .help("开发者信息")
                .popover(isPresented: _showAboutPopover.projectedValue, arrowEdge: .top) {
                    VStack(alignment: .leading, spacing: 9) {
                        HStack {
                            Text("开发者信息")
                                .font(.system(size: 12.5, weight: .bold))
                                .foregroundColor(Color(hex: 0x0F172A))
                            Spacer()
                            Text("INWLY · v\(AppUpdater.currentVersion)")
                                .font(.system(size: 11.5, weight: .semibold))
                                .foregroundColor(Color(hex: 0x2563EB))
                        }
                        Divider()
                        HStack {
                            Text("GitHub")
                                .font(.system(size: 12))
                                .foregroundColor(Color(hex: 0x64748B))
                                .frame(width: 74, alignment: .leading)
                            Link("https://github.com/INWLY", destination: URL(string: "https://github.com/INWLY")!)
                                .font(.system(size: 12))
                        }
                        HStack {
                            Text("HomePage")
                                .font(.system(size: 12))
                                .foregroundColor(Color(hex: 0x64748B))
                                .frame(width: 74, alignment: .leading)
                            Link("https://inwly.github.io/", destination: URL(string: "https://inwly.github.io/")!)
                                .font(.system(size: 12))
                        }
                        HStack {
                            Text("微信")
                                .font(.system(size: 12))
                                .foregroundColor(Color(hex: 0x64748B))
                                .frame(width: 74, alignment: .leading)
                            Text("INWLY_02")
                                .font(.system(size: 12, weight: .semibold, design: .monospaced))
                                .foregroundColor(Color(hex: 0x0F172A))
                            Spacer()
                            Button(copiedWechat ? "已复制" : "复制") {
                                NSPasteboard.general.clearContents()
                                NSPasteboard.general.setString("INWLY_02", forType: .string)
                                copiedWechat = true
                            }
                            .font(.system(size: 11))
                            .controlSize(.small)
                        }
                    }
                    .padding(13)
                    .frame(width: 288)
                }

                Button(action: { model.checkForUpdatesManually() }) {
                    ZStack(alignment: .topTrailing) {
                        Image(systemName: "arrow.triangle.2.circlepath")
                            .font(.system(size: 12.5, weight: .medium))
                            .foregroundColor(model.isBusyUpdate ? Color(hex: 0x94A3B8) : Color(hex: 0x64748B))
                            .frame(width: 28, height: 28)
                            .background(Circle().fill(.white))
                            .overlay(Circle().stroke(Color(hex: 0xDCE3EE), lineWidth: 1))
                        if model.hasAvailableUpdate {
                            Circle()
                                .fill(Color(hex: 0xEF4444))
                                .frame(width: 7, height: 7)
                                .overlay(Circle().stroke(.white, lineWidth: 1.2))
                                .offset(x: -1, y: 1)
                        }
                    }
                }
                .buttonStyle(.plain)
                .disabled(model.isBusyUpdate)
                .help(model.hasAvailableUpdate
                      ? "发现新版本 \(model.availableUpdate?.tagName ?? "")，点击更新"
                      : "检查更新 (v\(AppUpdater.currentVersion))")
            }

            Spacer()

            Text(model.updateStatusHint ?? (model.isMonitoring ? "守护运行中：关闭窗口将最小化到顶部菜单栏" : "关闭窗口将最小化到菜单栏，点右侧按钮彻底退出"))
                .font(.system(size: 11.5))
                .foregroundColor(Color(hex: 0x94A3B8))
                .lineLimit(1)

            Spacer()

            Button(action: { model.onRequestQuit?() }) {
                HStack(spacing: 5) {
                    Image(systemName: "power")
                        .font(.system(size: 11.5, weight: .semibold))
                    Text("彻底退出")
                        .font(.system(size: 12, weight: .medium))
                }
                .foregroundColor(Color(hex: 0x475569))
                .padding(.horizontal, 11)
                .padding(.vertical, 5)
                .background(Capsule().fill(.white))
                .overlay(Capsule().stroke(Color(hex: 0xDCE3EE), lineWidth: 1))
            }
            .buttonStyle(.plain)
        }
        .padding(.horizontal, 2)
    }
}
