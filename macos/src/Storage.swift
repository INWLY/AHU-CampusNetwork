import Foundation
import Security

enum AppStorage {
    static let appSupportDir: URL = {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first!
        return base.appendingPathComponent("CampusNetwork", isDirectory: true)
    }()

    static var logURL: URL { appSupportDir.appendingPathComponent("monitor.log") }
    private static let defaults = UserDefaults.standard
    private static let keychainService = "com.inwly.CampusNetwork"
    private static let userKey = "campus_username"
    private static let intervalKey = "campus_interval_seconds"
    private static let resumeMonitorKey = "campus_resume_monitor_after_update"
    private static let logQueue = DispatchQueue(label: "com.inwly.CampusNetwork.logger")
    private static var lastPruneDay: String = ""

    static func ensureDir() {
        try? FileManager.default.createDirectory(at: appSupportDir, withIntermediateDirectories: true)
    }

    // MARK: - Settings
    static func loadIntervalSeconds() -> Int {
        let val = defaults.integer(forKey: intervalKey)
        return (val >= 5 && val <= 120) ? val : 10
    }

    static func saveIntervalSeconds(_ seconds: Int) {
        defaults.set(seconds, forKey: intervalKey)
    }

    static func setResumeMonitorAfterUpdate(_ enable: Bool) {
        if enable {
            defaults.set(true, forKey: resumeMonitorKey)
        } else {
            defaults.removeObject(forKey: resumeMonitorKey)
        }
        defaults.synchronize()
    }

    static func consumeResumeMonitorAfterUpdate() -> Bool {
        let shouldResume = defaults.bool(forKey: resumeMonitorKey)
        if shouldResume {
            defaults.removeObject(forKey: resumeMonitorKey)
            defaults.synchronize()
        }
        return shouldResume
    }

    // MARK: - Keychain Encrypted Credentials
    static func loadCredential() -> SavedCredential? {
        guard let user = defaults.string(forKey: userKey), !user.isEmpty else { return nil }
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: keychainService,
            kSecAttrAccount as String: user,
            kSecReturnData as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne
        ]
        var item: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &item)
        guard status == errSecSuccess, let data = item as? Data, let pwd = String(data: data, encoding: .utf8), !pwd.isEmpty else {
            return nil
        }
        return SavedCredential(username: user, password: pwd)
    }

    static func saveCredential(username: String, password: String) throws {
        let cleanUser = username.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !cleanUser.isEmpty, !password.isEmpty else {
            throw NSError(domain: "CampusNetwork", code: 1, userInfo: [NSLocalizedDescriptionKey: "账号和密码不能为空"])
        }

        // 如果更换了账号，清理旧账号条目
        if let oldUser = defaults.string(forKey: userKey), !oldUser.isEmpty, oldUser != cleanUser {
            let delQuery: [String: Any] = [
                kSecClass as String: kSecClassGenericPassword,
                kSecAttrService as String: keychainService,
                kSecAttrAccount as String: oldUser
            ]
            SecItemDelete(delQuery as CFDictionary)
        }

        let pwdData = Data(password.utf8)
        let matchQuery: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: keychainService,
            kSecAttrAccount as String: cleanUser
        ]
        let updateAttrs: [String: Any] = [
            kSecValueData as String: pwdData
        ]

        let updStatus = SecItemUpdate(matchQuery as CFDictionary, updateAttrs as CFDictionary)
        if updStatus == errSecItemNotFound {
            var addQuery = matchQuery
            addQuery[kSecValueData as String] = pwdData
            let addStatus = SecItemAdd(addQuery as CFDictionary, nil)
            if addStatus != errSecSuccess {
                throw NSError(domain: "CampusNetwork", code: Int(addStatus), userInfo: [NSLocalizedDescriptionKey: "写入钥匙串失败 (\(addStatus))"])
            }
        } else if updStatus != errSecSuccess {
            throw NSError(domain: "CampusNetwork", code: Int(updStatus), userInfo: [NSLocalizedDescriptionKey: "更新钥匙串失败 (\(updStatus))"])
        }

        defaults.set(cleanUser, forKey: userKey)
    }

    // MARK: - 30-Day Rolling Log Storage
    private static let dayFmt: DateFormatter = {
        let f = DateFormatter()
        f.dateFormat = "yyyy-MM-dd"
        return f
    }()

    private static let fullFmt: DateFormatter = {
        let f = DateFormatter()
        f.dateFormat = "yyyy-MM-dd HH:mm:ss"
        return f
    }()

    static func pruneExpiredLogs() {
        logQueue.sync { pruneLocked() }
    }

    private static func pruneLocked() {
        autoreleasepool {
            ensureDir()
            let todayStr = dayFmt.string(from: Date())
            lastPruneDay = todayStr
            guard FileManager.default.fileExists(atPath: logURL.path),
                  let content = try? String(contentsOf: logURL, encoding: .utf8) else { return }

            let cutoff = Calendar.current.date(byAdding: .day, value: -30, to: Calendar.current.startOfDay(for: Date())) ?? Date()
            let lines = content.components(separatedBy: .newlines)
            var kept: [String] = []
            var changed = false

            for line in lines {
                let trimmed = line.trimmingCharacters(in: .whitespacesAndNewlines)
                if trimmed.isEmpty { changed = true; continue }
                if trimmed.count >= 10, let d = dayFmt.date(from: String(trimmed.prefix(10))) {
                    if d >= cutoff { kept.append(trimmed) } else { changed = true }
                } else {
                    kept.append(trimmed)
                }
            }
            if kept.count > 2000 {
                kept.removeFirst(kept.count - 2000)
                changed = true
            }
            if changed {
                let out = kept.joined(separator: "\n") + (kept.isEmpty ? "" : "\n")
                try? out.write(to: logURL, atomically: true, encoding: .utf8)
            }
        }
    }

    static func appendLog(_ message: String) -> (String, String) {
        let ts = fullFmt.string(from: Date())
        let line = "\(ts) \(message)\n"
        logQueue.sync {
            autoreleasepool {
                ensureDir()
                let todayStr = dayFmt.string(from: Date())
                if lastPruneDay != todayStr {
                    pruneLocked()
                }
                if FileManager.default.fileExists(atPath: logURL.path),
                   let handle = try? FileHandle(forWritingTo: logURL) {
                    defer { try? handle.close() }
                    _ = try? handle.seekToEnd()
                    if let data = line.data(using: .utf8) {
                        try? handle.write(contentsOf: data)
                    }
                } else {
                    try? line.write(to: logURL, atomically: true, encoding: .utf8)
                }
            }
        }
        return (ts, message)
    }

    static func readRecentLogs(maxCount: Int) -> [(String, String)] {
        return logQueue.sync {
            guard let content = try? String(contentsOf: logURL, encoding: .utf8) else { return [] }
            let raw = content.components(separatedBy: .newlines).filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }
            let slice = raw.suffix(maxCount)
            return slice.map { line in
                if line.count > 20 {
                    let prefix = String(line.prefix(19))
                    if fullFmt.date(from: prefix) != nil {
                        let msg = String(line.dropFirst(20)).trimmingCharacters(in: .whitespaces)
                        return (prefix, msg)
                    }
                }
                return (fullFmt.string(from: Date()), line)
            }
        }
    }
}

enum AutostartManager {
    private static let label = "com.inwly.CampusNetwork"
    private static var plistURL: URL {
        FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/LaunchAgents/\(label).plist")
    }

    static func isEnabled() -> Bool {
        guard FileManager.default.fileExists(atPath: plistURL.path),
              let dict = NSDictionary(contentsOf: plistURL),
              let args = dict["ProgramArguments"] as? [String],
              let exe = args.first else {
            return false
        }
        return FileManager.default.fileExists(atPath: exe)
    }

    static func syncCurrentPathIfEnabled() {
        guard isEnabled(), let exePath = Bundle.main.executablePath else { return }
        if let dict = NSDictionary(contentsOf: plistURL),
           let args = dict["ProgramArguments"] as? [String],
           args.first == exePath {
            return
        }
        try? setEnabled(true)
    }

    static func setEnabled(_ enable: Bool) throws {
        let dir = plistURL.deletingLastPathComponent()
        if enable {
            guard let exePath = Bundle.main.executablePath else {
                throw NSError(domain: "CampusNetwork", code: 2, userInfo: [NSLocalizedDescriptionKey: "无法定位当前程序路径"])
            }
            try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
            let plist: [String: Any] = [
                "Label": label,
                "ProgramArguments": [exePath, "--tray"],
                "RunAtLoad": true,
                "KeepAlive": false
            ]
            let data = try PropertyListSerialization.data(fromPropertyList: plist, format: .xml, options: 0)
            try data.write(to: plistURL, options: .atomic)
        } else {
            if FileManager.default.fileExists(atPath: plistURL.path) {
                try FileManager.default.removeItem(at: plistURL)
            }
        }
    }
}
