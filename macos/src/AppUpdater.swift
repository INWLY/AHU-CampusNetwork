import Foundation
import UserNotifications

struct UpdateCheckResult {
    let success: Bool
    let hasUpdate: Bool
    let isUrgent: Bool
    let currentVersion: String
    let latestVersion: String
    let tagName: String
    let releaseTitle: String
    let downloadUrl: String
    let releasePageUrl: String
    let releaseNotes: String
    let error: String
}

enum DesktopNotifier {
    static func send(title: String, body: String) {
        if Bundle.main.bundlePath.hasSuffix(".app") {
            let center = UNUserNotificationCenter.current()
            center.getNotificationSettings { settings in
                switch settings.authorizationStatus {
                case .authorized, .provisional:
                    postUNNotification(center: center, title: title, body: body)
                case .notDetermined:
                    center.requestAuthorization(options: [.alert, .sound]) { granted, _ in
                        if granted {
                            postUNNotification(center: center, title: title, body: body)
                        } else {
                            sendViaOsascript(title: title, body: body)
                        }
                    }
                default:
                    sendViaOsascript(title: title, body: body)
                }
            }
        } else {
            sendViaOsascript(title: title, body: body)
        }
    }

    private static func postUNNotification(center: UNUserNotificationCenter, title: String, body: String) {
        let content = UNMutableNotificationContent()
        content.title = title
        content.body = body
        content.sound = .default
        let req = UNNotificationRequest(identifier: "campus-update-\(UUID().uuidString)", content: content, trigger: nil)
        center.add(req, withCompletionHandler: nil)
    }

    private static func sendViaOsascript(title: String, body: String) {
        func esc(_ s: String) -> String {
            return s.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"")
        }
        let script = "display notification \"\(esc(body))\" with title \"\(esc(title))\""
        DispatchQueue.global(qos: .utility).async {
            let proc = Process()
            proc.executableURL = URL(fileURLWithPath: "/usr/bin/osascript")
            proc.arguments = ["-e", script]
            proc.standardOutput = FileHandle.nullDevice
            proc.standardError = FileHandle.nullDevice
            try? proc.run()
        }
    }
}

enum AppUpdater {
    static let releasesLatestUrl = "https://github.com/INWLY/AHU-CampusNetwork/releases/latest"
    private static let releasesApiUrl = "https://api.github.com/repos/INWLY/AHU-CampusNetwork/releases/latest"

    static var currentVersion: String {
        if let v = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String, !v.isEmpty {
            return v
        }
        return "1.1.2"
    }

    private final class NoRedirectDelegate: NSObject, URLSessionTaskDelegate {
        func urlSession(
            _ session: URLSession,
            task: URLSessionTask,
            willPerformHTTPRedirection response: HTTPURLResponse,
            newRequest request: URLRequest,
            completionHandler: @escaping (URLRequest?) -> Void
        ) {
            completionHandler(nil)
        }
    }

    private final class DownloadProgressDelegate: NSObject, URLSessionDownloadDelegate {
        let onPercent: (Int) -> Void
        let sem = DispatchSemaphore(value: 0)
        var tempFileURL: URL?
        var statusCode: Int = 0
        var error: Error?
        private var lastPct = -1

        init(onPercent: @escaping (Int) -> Void) {
            self.onPercent = onPercent
        }

        func urlSession(
            _ session: URLSession,
            downloadTask: URLSessionDownloadTask,
            didWriteData bytesWritten: Int64,
            totalBytesWritten: Int64,
            totalBytesExpectedToWrite: Int64
        ) {
            guard totalBytesExpectedToWrite > 0 else { return }
            let pct = Int(min(100, (totalBytesWritten * 100) / totalBytesExpectedToWrite))
            if pct != lastPct {
                lastPct = pct
                onPercent(pct)
            }
        }

        func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didFinishDownloadingTo location: URL) {
            statusCode = (downloadTask.response as? HTTPURLResponse)?.statusCode ?? 0
            // 立即拷贝到独立临时路径，避免回调返回后系统删除 location
            let dst = FileManager.default.temporaryDirectory
                .appendingPathComponent("CampusNetwork-dl-\(UUID().uuidString)")
            do {
                try FileManager.default.moveItem(at: location, to: dst)
                tempFileURL = dst
            } catch {
                self.error = error
            }
        }

        func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
            if let error = error {
                self.error = error
            }
            sem.signal()
        }
    }

    static func compareVersions(_ a: String, _ b: String) -> Int {
        let pa = parseParts(a)
        let pb = parseParts(b)
        let n = max(pa.count, pb.count)
        for i in 0..<n {
            let va = i < pa.count ? pa[i] : 0
            let vb = i < pb.count ? pb[i] : 0
            if va != vb { return va < vb ? -1 : 1 }
        }
        return 0
    }

    private static func parseParts(_ ver: String) -> [Int] {
        var clean = ver.trimmingCharacters(in: .whitespacesAndNewlines)
        if clean.hasPrefix("v") || clean.hasPrefix("V") {
            clean.removeFirst()
        }
        if let dashIdx = clean.firstIndex(of: "-") {
            clean = String(clean[..<dashIdx])
        }
        return clean.split(separator: ".").map { Int($0) ?? 0 }
    }

    private static func detectUrgentUpdate(title: String, notes: String) -> Bool {
        let titleLower = title.lowercased()
        let notesLower = notes.lowercased()
        let strictMarkers = [
            "[urgent]", "[force]", "[critical]",
            "[紧急更新]", "[强制更新]", "【紧急更新】", "【强制更新】"
        ]
        for marker in strictMarkers {
            if titleLower.contains(marker) || notesLower.contains(marker) { return true }
        }
        if titleLower.contains("紧急更新") || titleLower.contains("强制更新") {
            return true
        }
        return false
    }

    static func checkForUpdate() -> UpdateCheckResult {
        let cur = currentVersion
        var tag = ""
        var releaseTitle = ""
        var downloadUrl = ""
        var releasePageUrl = releasesLatestUrl
        var notes = ""

        // 1. 优先通过 /releases/latest 的 302 Location 获取最新版本号（不受 GitHub API 限流影响；短暂抖动自动重试一次）
        if let url = URL(string: releasesLatestUrl) {
            for attempt in 0..<2 where tag.isEmpty {
                if attempt > 0 { Thread.sleep(forTimeInterval: 1.2) }
                let cfg = URLSessionConfiguration.ephemeral
                cfg.urlCache = nil
                cfg.timeoutIntervalForRequest = 8.0
                cfg.timeoutIntervalForResource = 10.0
                cfg.requestCachePolicy = .reloadIgnoringLocalAndRemoteCacheData
                let del = NoRedirectDelegate()
                let session = URLSession(configuration: cfg, delegate: del, delegateQueue: nil)
                defer { session.invalidateAndCancel() }

                var req = URLRequest(url: url, timeoutInterval: 8.0)
                req.setValue("AHU-CampusNetwork/\(cur)", forHTTPHeaderField: "User-Agent")
                let sem = DispatchSemaphore(value: 0)
                var locHeader = ""
                let task = session.dataTask(with: req) { _, resp, _ in
                    if let http = resp as? HTTPURLResponse {
                        locHeader = http.value(forHTTPHeaderField: "Location") ?? ""
                    }
                    sem.signal()
                }
                task.resume()
                if sem.wait(timeout: .now() + 9.0) == .timedOut {
                    task.cancel()
                }

                if let range = locHeader.range(of: "/releases/tag/", options: .caseInsensitive) {
                    var rawTag = String(locHeader[range.upperBound...])
                    if let cut = rawTag.firstIndex(where: { $0 == "?" || $0 == "#" || $0 == "/" }) {
                        rawTag = String(rawTag[..<cut])
                    }
                    rawTag = rawTag.removingPercentEncoding ?? rawTag
                    if !rawTag.isEmpty {
                        tag = rawTag
                        releasePageUrl = "https://github.com/INWLY/AHU-CampusNetwork/releases/tag/\(tag)"
                        downloadUrl = "https://github.com/INWLY/AHU-CampusNetwork/releases/download/\(tag)/CampusNetwork-macOS.dmg"
                    }
                }
            }
        }

        // 2. 补充请求 GitHub API 获取标题、紧急标记、更新说明和精确资产链接（限流或超时时自动忽略）
        if let apiUrl = URL(string: releasesApiUrl) {
            let cfg = URLSessionConfiguration.ephemeral
            cfg.urlCache = nil
            cfg.timeoutIntervalForRequest = tag.isEmpty ? 7.0 : 4.0
            cfg.timeoutIntervalForResource = tag.isEmpty ? 9.0 : 5.0
            let session = URLSession(configuration: cfg)
            defer { session.invalidateAndCancel() }

            var req = URLRequest(url: apiUrl, timeoutInterval: tag.isEmpty ? 7.0 : 4.0)
            req.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
            req.setValue("AHU-CampusNetwork/\(cur)", forHTTPHeaderField: "User-Agent")
            let sem = DispatchSemaphore(value: 0)
            var apiData: Data?
            var apiCode = 0
            let task = session.dataTask(with: req) { data, resp, _ in
                apiData = data
                apiCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
                sem.signal()
            }
            task.resume()
            if sem.wait(timeout: .now() + (tag.isEmpty ? 8.0 : 5.0)) == .timedOut {
                task.cancel()
            }

            if apiCode == 200, let data = apiData,
               let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
                if tag.isEmpty, let apiTag = obj["tag_name"] as? String, !apiTag.isEmpty {
                    tag = apiTag
                    releasePageUrl = "https://github.com/INWLY/AHU-CampusNetwork/releases/tag/\(tag)"
                }
                if let name = obj["name"] as? String {
                    releaseTitle = name.trimmingCharacters(in: .whitespacesAndNewlines)
                }
                if let body = obj["body"] as? String {
                    notes = body.trimmingCharacters(in: .whitespacesAndNewlines)
                }
                if let assets = obj["assets"] as? [[String: Any]] {
                    var dmgUrl = ""
                    var zipUrl = ""
                    for asset in assets {
                        let name = (asset["name"] as? String ?? "").lowercased()
                        let dl = asset["browser_download_url"] as? String ?? ""
                        if name.hasSuffix(".dmg") && !dl.isEmpty { dmgUrl = dl }
                        if name.hasSuffix(".zip") && name.contains("mac") && !dl.isEmpty { zipUrl = dl }
                    }
                    if !dmgUrl.isEmpty {
                        downloadUrl = dmgUrl
                    } else if !zipUrl.isEmpty {
                        downloadUrl = zipUrl
                    }
                }
            }
        }

        // 3. 若 GitHub API 限流导致标题与正文皆为空，回退抓取 Release 网页标题以保留“紧急更新”标记识别
        if !tag.isEmpty && releaseTitle.isEmpty && notes.isEmpty, let pageUrl = URL(string: releasePageUrl) {
            let cfg = URLSessionConfiguration.ephemeral
            cfg.urlCache = nil
            cfg.timeoutIntervalForRequest = 5.0
            cfg.timeoutIntervalForResource = 6.0
            let session = URLSession(configuration: cfg)
            defer { session.invalidateAndCancel() }

            var req = URLRequest(url: pageUrl, timeoutInterval: 5.0)
            req.setValue("AHU-CampusNetwork/\(cur)", forHTTPHeaderField: "User-Agent")
            let sem = DispatchSemaphore(value: 0)
            var htmlData: Data?
            let task = session.dataTask(with: req) { data, _, _ in
                htmlData = data
                sem.signal()
            }
            task.resume()
            if sem.wait(timeout: .now() + 6.0) == .timedOut {
                task.cancel()
            }
            if let data = htmlData {
                let snippet = String(decoding: data.prefix(24576), as: UTF8.self)
                if let tRegex = try? NSRegularExpression(pattern: #"<title>([^<]+)</title>"#, options: [.caseInsensitive]),
                   let m = tRegex.firstMatch(in: snippet, range: NSRange(snippet.startIndex..<snippet.endIndex, in: snippet)),
                   let r = Range(m.range(at: 1), in: snippet) {
                    releaseTitle = String(snippet[r]).trimmingCharacters(in: .whitespacesAndNewlines)
                }
                if let dRegex = try? NSRegularExpression(pattern: #"<meta\s+name="description"\s+content="([^"]*)""#, options: [.caseInsensitive]),
                   let m = dRegex.firstMatch(in: snippet, range: NSRange(snippet.startIndex..<snippet.endIndex, in: snippet)),
                   let r = Range(m.range(at: 1), in: snippet) {
                    notes = String(snippet[r]).trimmingCharacters(in: .whitespacesAndNewlines)
                }
            }
        }

        if tag.isEmpty {
            return UpdateCheckResult(
                success: false,
                hasUpdate: false,
                isUrgent: false,
                currentVersion: cur,
                latestVersion: "",
                tagName: "",
                releaseTitle: "",
                downloadUrl: "",
                releasePageUrl: releasesLatestUrl,
                releaseNotes: "",
                error: "无法连接到 GitHub 检查更新，请检查网络连接（或开启代理后重试）。"
            )
        }

        var normalizedLatest = tag
        if normalizedLatest.hasPrefix("v") || normalizedLatest.hasPrefix("V") {
            normalizedLatest.removeFirst()
        }
        if downloadUrl.isEmpty {
            downloadUrl = "https://github.com/INWLY/AHU-CampusNetwork/releases/download/\(tag)/CampusNetwork-macOS.dmg"
        }

        let hasUpdate = compareVersions(cur, normalizedLatest) < 0
        let isUrgent = hasUpdate && detectUrgentUpdate(title: releaseTitle, notes: notes)

        return UpdateCheckResult(
            success: true,
            hasUpdate: hasUpdate,
            isUrgent: isUrgent,
            currentVersion: cur,
            latestVersion: normalizedLatest,
            tagName: tag,
            releaseTitle: releaseTitle,
            downloadUrl: downloadUrl,
            releasePageUrl: releasePageUrl,
            releaseNotes: notes,
            error: ""
        )
    }

    static func downloadAndInstall(downloadUrl: String, onPercent: @escaping (Int) -> Void) throws {
        let bundlePath = Bundle.main.bundlePath
        guard bundlePath.hasSuffix(".app") else {
            throw NSError(domain: "CampusNetworkUpdate", code: 1, userInfo: [
                NSLocalizedDescriptionKey: "当前未以 .app 应用包方式运行，请前往 Releases 页面手动更新。"
            ])
        }
        let parentDir = (bundlePath as NSString).deletingLastPathComponent
        guard FileManager.default.isWritableFile(atPath: parentDir) else {
            throw NSError(domain: "CampusNetworkUpdate", code: 2, userInfo: [
                NSLocalizedDescriptionKey: "当前正从只读目录（如 DMG 镜像）运行，请先将应用拖入「应用程序」文件夹后再使用一键更新。"
            ])
        }
        guard let url = URL(string: downloadUrl) else {
            throw NSError(domain: "CampusNetworkUpdate", code: 3, userInfo: [
                NSLocalizedDescriptionKey: "无效的更新下载地址。"
            ])
        }

        let cfg = URLSessionConfiguration.ephemeral
        cfg.urlCache = nil
        cfg.timeoutIntervalForRequest = 30.0
        cfg.timeoutIntervalForResource = 300.0
        let del = DownloadProgressDelegate(onPercent: onPercent)
        let session = URLSession(configuration: cfg, delegate: del, delegateQueue: nil)
        defer { session.invalidateAndCancel() }

        var req = URLRequest(url: url, timeoutInterval: 30.0)
        req.setValue("AHU-CampusNetwork/\(currentVersion)", forHTTPHeaderField: "User-Agent")
        let task = session.downloadTask(with: req)
        task.resume()
        _ = del.sem.wait(timeout: .now() + 305.0)

        if let err = del.error {
            throw err
        }
        guard del.statusCode == 200, let downloadedTemp = del.tempFileURL else {
            throw NSError(domain: "CampusNetworkUpdate", code: 4, userInfo: [
                NSLocalizedDescriptionKey: "下载安装包失败 (HTTP \(del.statusCode))。"
            ])
        }

        let attrs = try FileManager.default.attributesOfItem(atPath: downloadedTemp.path)
        let fileSize = (attrs[.size] as? NSNumber)?.int64Value ?? 0
        if fileSize < 100 * 1024 {
            try? FileManager.default.removeItem(at: downloadedTemp)
            throw NSError(domain: "CampusNetworkUpdate", code: 5, userInfo: [
                NSLocalizedDescriptionKey: "下载的安装包不完整，已取消替换。"
            ])
        }

        let workDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("CampusNetworkUpdate-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: workDir, withIntermediateDirectories: true)

        let ext = downloadUrl.lowercased().hasSuffix(".zip") ? "zip" : "dmg"
        let pkgPath = workDir.appendingPathComponent("package.\(ext)")
        try FileManager.default.moveItem(at: downloadedTemp, to: pkgPath)

        let scriptURL = workDir.appendingPathComponent("apply-update.sh")
        let pid = ProcessInfo.processInfo.processIdentifier

        let script = """
        #!/bin/sh
        PID="$1"
        PKG="$2"
        TARGET_APP="$3"
        WORKDIR="$4"
        EXT="$5"

        COUNT=0
        while kill -0 "$PID" 2>/dev/null; do
          sleep 0.25
          COUNT=$((COUNT + 1))
          if [ "$COUNT" -gt 60 ]; then
            break
          fi
        done

        STAGE="$WORKDIR/stage"
        mkdir -p "$STAGE"
        NEW_APP=""

        if [ "$EXT" = "zip" ]; then
          ditto -xk "$PKG" "$STAGE" >/dev/null 2>&1
          NEW_APP="$STAGE/CampusNetwork.app"
        else
          MNT="$WORKDIR/mnt"
          mkdir -p "$MNT"
          hdiutil attach "$PKG" -nobrowse -readonly -mountpoint "$MNT" >/dev/null 2>&1
          if [ -d "$MNT/CampusNetwork.app" ]; then
            ditto "$MNT/CampusNetwork.app" "$STAGE/CampusNetwork.app" >/dev/null 2>&1
            NEW_APP="$STAGE/CampusNetwork.app"
          fi
          hdiutil detach "$MNT" -force >/dev/null 2>&1
        fi

        if [ -z "$NEW_APP" ] || [ ! -x "$NEW_APP/Contents/MacOS/CampusNetwork" ]; then
          rm -rf "$WORKDIR"
          exit 1
        fi

        xattr -cr "$NEW_APP" >/dev/null 2>&1 || true

        BACKUP="$WORKDIR/old.app"
        rm -rf "$BACKUP"
        if mv "$TARGET_APP" "$BACKUP" 2>/dev/null; then
          if mv "$NEW_APP" "$TARGET_APP" 2>/dev/null; then
            rm -rf "$BACKUP"
          else
            mv "$BACKUP" "$TARGET_APP" 2>/dev/null || true
            rm -rf "$WORKDIR"
            exit 1
          fi
        else
          rm -rf "$WORKDIR"
          exit 1
        fi

        open -n "$TARGET_APP" >/dev/null 2>&1
        rm -rf "$WORKDIR"
        """

        try script.write(to: scriptURL, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: scriptURL.path)

        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: "/bin/sh")
        proc.arguments = [scriptURL.path, String(pid), pkgPath.path, bundlePath, workDir.path, ext]
        proc.standardInput = FileHandle.nullDevice
        proc.standardOutput = FileHandle.nullDevice
        proc.standardError = FileHandle.nullDevice
        try proc.run()
    }
}
