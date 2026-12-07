import Foundation
import CryptoKit
import Darwin

struct SavedCredential {
    let username: String
    let password: String
}

struct PortalSession {
    var reachable: Bool = false
    var clientIp: String = ""
    var clientMac: String = "000000000000"
    var error: String = ""
}

struct LoginResult {
    let accepted: Bool
    let alreadyOnline: Bool
    let isAuthError: Bool
    let code: String
    let message: String
}

struct LogoutResult {
    let success: Bool
    let alreadyOffline: Bool
    let message: String
}

struct PortalConfig {
    var epHttpPort: Int = 803
    var pageDataEncrypt: Bool = true
    var encryptionType: Int = 1 // 0 = IP, 1 = secretKey
    var secretKey: String = "drcom"
    var programIndex: String = "Ybx2i91796459807"
    var pageIndex: String = "G2rfQ31796459860"
    var loginMethod: String = "1"
    var noFilterAccAndPwd: Bool = true
    var accountPrefix: Bool = false
    var accountSuffix: String = ""
    var registerMode: String = "1"
    var acLogout: String = "1"
}

final class CampusPortalClient {
    static let portalHost = "172.16.253.3"
    private static let portalBase = "http://172.16.253.3"
    private static let legacyLoginBase = "http://172.16.253.3:801/eportal/?c=Portal&a=login"
    private static let selfBase = "http://172.16.254.19:8080/Self"
    private static let jsVersion = "4.5.2"

    private static let probeHosts = [
        "www.qq.com",
        "www.bilibili.com",
        "www.taobao.com"
    ]

    private static let gbkEncoding: String.Encoding = {
        let cfEnc = CFStringEncodings.GB_18030_2000.rawValue
        let nsEnc = CFStringConvertEncodingToNSStringEncoding(CFStringEncoding(cfEnc))
        return String.Encoding(rawValue: nsEnc)
    }()

    // 复用单个直连 URLSession：显式关闭一切系统代理与缓存，避免反复创建/销毁 URLSession 造成 CFNetwork 内存累积
    private static let directSession: URLSession = {
        let config = URLSessionConfiguration.ephemeral
        config.connectionProxyDictionary = [:]
        config.urlCache = nil
        config.timeoutIntervalForRequest = 6.0
        config.timeoutIntervalForResource = 8.0
        config.requestCachePolicy = .reloadIgnoringLocalAndRemoteCacheData
        config.httpShouldSetCookies = false
        config.httpCookieStorage = nil
        config.httpMaximumConnectionsPerHost = 2
        config.httpAdditionalHeaders = [
            "User-Agent": "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) CampusNetwork/2.0"
        ]
        return URLSession(configuration: config, delegate: NoRedirectDelegate.shared, delegateQueue: nil)
    }()

    private static func makeCookieRedirectSession(timeout: TimeInterval) -> URLSession {
        let config = URLSessionConfiguration.ephemeral
        config.connectionProxyDictionary = [:]
        config.urlCache = nil
        config.timeoutIntervalForRequest = timeout
        config.timeoutIntervalForResource = timeout + 3
        config.requestCachePolicy = .reloadIgnoringLocalAndRemoteCacheData
        config.httpShouldSetCookies = true
        config.httpCookieAcceptPolicy = .always
        config.httpAdditionalHeaders = [
            "User-Agent": "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) CampusNetwork/2.0"
        ]
        return URLSession(configuration: config)
    }

    private final class NoRedirectDelegate: NSObject, URLSessionTaskDelegate {
        static let shared = NoRedirectDelegate()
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

    private static func syncRequest(_ session: URLSession, request: URLRequest) -> (Data?, HTTPURLResponse?, Error?) {
        let sem = DispatchSemaphore(value: 0)
        var outData: Data?
        var outResp: HTTPURLResponse?
        var outErr: Error?
        let task = session.dataTask(with: request) { data, resp, err in
            outData = data
            outResp = resp as? HTTPURLResponse
            outErr = err
            sem.signal()
        }
        task.resume()
        if sem.wait(timeout: .now() + request.timeoutInterval + 2.0) == .timedOut {
            task.cancel()
        }
        return (outData, outResp, outErr)
    }

    private static func decodeBody(_ data: Data) -> String {
        if let utf8 = String(data: data, encoding: .utf8) {
            return utf8
        }
        if let gbk = String(data: data, encoding: gbkEncoding) {
            return gbk
        }
        return String(decoding: data, as: UTF8.self)
    }

    private static func directGetText(_ urlString: String, timeout: TimeInterval = 4.5) -> (Int, String) {
        guard let url = URL(string: urlString) else { return (0, "") }
        var req = URLRequest(url: url, timeoutInterval: timeout)
        req.httpMethod = "GET"
        req.cachePolicy = .reloadIgnoringLocalAndRemoteCacheData
        let (data, resp, _) = syncRequest(directSession, request: req)
        let code = resp?.statusCode ?? 0
        let body = data.map { decodeBody($0) } ?? ""
        return (code, body)
    }

    // MARK: - 严格纯 IPv4 (AF_INET) 外网连通性探测，彻底杜绝教育网免费 IPv6 假在线误判
    static func testInternetOnline() -> Bool {
        for host in probeHosts {
            if probeSingleHostIPv4(host: host, timeoutMs: 3500) {
                return true
            }
        }
        return false
    }

    private static func probeSingleHostIPv4(host: String, timeoutMs: Int32) -> Bool {
        var hints = addrinfo()
        hints.ai_family = AF_INET // 强制仅解析 IPv4
        hints.ai_socktype = SOCK_STREAM
        var resPtr: UnsafeMutablePointer<addrinfo>?
        let gai = getaddrinfo(host, "80", &hints, &resPtr)
        guard gai == 0, let info = resPtr else { return false }
        defer { freeaddrinfo(resPtr) }

        let fd = Darwin.socket(info.pointee.ai_family, info.pointee.ai_socktype, info.pointee.ai_protocol)
        guard fd >= 0 else { return false }
        defer { Darwin.close(fd) }

        var noSigPipe: Int32 = 1
        _ = setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &noSigPipe, socklen_t(MemoryLayout<Int32>.size))

        // 设置非阻塞以精确控制连接超时
        let flags = fcntl(fd, F_GETFL, 0)
        _ = fcntl(fd, F_SETFL, flags | O_NONBLOCK)

        let connRet = Darwin.connect(fd, info.pointee.ai_addr, info.pointee.ai_addrlen)
        if connRet != 0 && errno != EINPROGRESS {
            return false
        }

        if connRet != 0 {
            var pfd = pollfd(fd: fd, events: Int16(POLLOUT), revents: 0)
            let pr = Darwin.poll(&pfd, 1, timeoutMs)
            if pr <= 0 { return false }
            var soErr: Int32 = 0
            var soLen = socklen_t(MemoryLayout<Int32>.size)
            if getsockopt(fd, SOL_SOCKET, SO_ERROR, &soErr, &soLen) != 0 || soErr != 0 {
                return false
            }
        }

        // 恢复阻塞并设置读写超时
        _ = fcntl(fd, F_SETFL, flags)
        var tv = timeval(tv_sec: Int(timeoutMs / 1000), tv_usec: Int32((timeoutMs % 1000) * 1000))
        _ = setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))
        _ = setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))

        let httpReq = "GET / HTTP/1.1\r\nHost: \(host)\r\nUser-Agent: Mozilla/5.0 CampusNetwork/2.0\r\nConnection: close\r\n\r\n"
        let sent = httpReq.withCString { ptr -> Int in
            Darwin.send(fd, ptr, strlen(ptr), 0)
        }
        if sent <= 0 { return false }

        var received = Data()
        received.reserveCapacity(2048)
        var buf = [UInt8](repeating: 0, count: 1024)
        let headerEndCRLF = Data([0x0D, 0x0A, 0x0D, 0x0A])
        let headerEndLF = Data([0x0A, 0x0A])
        while received.count < 2048 {
            let n = Darwin.recv(fd, &buf, min(buf.count, 2048 - received.count), 0)
            if n <= 0 { break }
            received.append(contentsOf: buf[0..<n])
            if received.range(of: headerEndCRLF) != nil || received.range(of: headerEndLF) != nil {
                break
            }
        }
        guard !received.isEmpty else { return false }

        let rawHead: Data
        if let endRange = received.range(of: headerEndCRLF) {
            rawHead = received[..<endRange.lowerBound]
        } else if let endRange = received.range(of: headerEndLF) {
            rawHead = received[..<endRange.lowerBound]
        } else {
            rawHead = received
        }

        // 注意：在 Swift 中 "\r\n" 是单个 Character (Extended Grapheme Cluster)，
        // 不可用 $0 == "\r" || $0 == "\n" 判断，必须使用 isNewline 才能正确按 CRLF 拆分 HTTP 响应头。
        let head = String(decoding: rawHead, as: UTF8.self)
        let lines = head.split(whereSeparator: { $0.isNewline })
        guard let statusLine = lines.first else { return false }
        let statusParts = statusLine.split(separator: " ")
        guard statusParts.count >= 2,
              statusParts[1] == "301" || statusParts[1] == "302" || statusParts[1] == "307" || statusParts[1] == "308" else {
            return false
        }

        let expectedPrefix = "https://\(host.lowercased())"
        for line in lines.dropFirst() {
            let lower = line.lowercased()
            if lower.hasPrefix("location:") {
                let loc = lower.dropFirst("location:".count).drop(while: { $0 == " " || $0 == "\t" })
                if loc.hasPrefix(expectedPrefix) {
                    return true
                }
            }
        }
        return false
    }

    // MARK: - 获取校园网认证网关分配的本机 IP / MAC
    static func getSession() -> PortalSession {
        var session = PortalSession()
        let rand = Int.random(in: 500...10499)
        let (code, body) = directGetText("\(portalBase)/drcom/chkstatus?callback=dr1001&v=\(rand)", timeout: 4.0)
        if code == 200, let json = firstCapture(in: body, pattern: #"dr1001\s*\(\s*(\{.*\})\s*\)"#) {
            var ip = jsonValue(json, key: "v46ip")
            if ip.isEmpty { ip = jsonValue(json, key: "ss5") }
            let mac = jsonValue(json, key: "ss4").replacingOccurrences(of: ":", with: "").replacingOccurrences(of: "-", with: "")
            if isValidIPv4(ip) {
                session.reachable = true
                session.clientIp = ip
                session.clientMac = matches(mac, pattern: "^[a-fA-F0-9]{12}$") ? mac : "000000000000"
                return session
            }
        }

        // 兜底：解析首页 v46ip / ss5
        let (hCode, html) = directGetText("\(portalBase)/", timeout: 4.0)
        if hCode == 200 {
            let ip = (firstCapture(in: html, pattern: #"v46ip='([^']+)'"#)
                ?? firstCapture(in: html, pattern: #"ss5="([^"]+)""#)
                ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            if isValidIPv4(ip) {
                session.reachable = true
                session.clientIp = ip
                if let rawMac = firstCapture(in: html, pattern: #"ss4="([^"]+)""#) {
                    let cleanMac = rawMac.trimmingCharacters(in: .whitespacesAndNewlines)
                        .replacingOccurrences(of: ":", with: "")
                        .replacingOccurrences(of: "-", with: "")
                    if matches(cleanMac, pattern: "^[a-fA-F0-9]{12}$") {
                        session.clientMac = cleanMac
                    }
                }
                return session
            }
        }

        session.reachable = false
        session.error = "无法连接校园网认证页 (\(portalHost))，请检查网线连接。"
        return session
    }

    // MARK: - 动态读取新版 ePortal v4.5.2 参数与传输加密配置
    private static func computeXorKey(_ keyStr: String) -> UInt8 {
        var ret: UInt8 = 0
        for b in keyStr.utf8 {
            ret ^= b
        }
        return ret
    }

    private static func xorHexEncode(_ value: String, key: UInt8) -> String {
        guard !value.isEmpty else { return "" }
        let hexChars: [UInt8] = Array("0123456789abcdef".utf8)
        let bytes = Array(value.utf8)
        var out: [UInt8] = []
        out.reserveCapacity(bytes.count * 2)
        for b in bytes {
            let x = b ^ key
            out.append(hexChars[Int(x >> 4)])
            out.append(hexChars[Int(x & 0x0F)])
        }
        return String(decoding: out, as: UTF8.self)
    }

    private static func toBase64Utf8(_ value: String) -> String {
        guard !value.isEmpty else { return "" }
        return Data(value.utf8).base64EncodedString()
    }

    private static func fetchPortalConfig(clientIp: String) -> PortalConfig {
        var cfg = PortalConfig()

        // 1. 动态读取 a41.js 中的端口与加密开关
        let (jsCode, js) = directGetText("\(portalBase)/a41.js", timeout: 4.0)
        if jsCode == 200 && !js.isEmpty {
            if let portStr = firstCapture(in: js, pattern: #"var\s+epHTTPPort\s*=\s*['"]?(\d+)['"]?\s*;"#),
               let portVal = Int(portStr), portVal > 0 && portVal <= 65535 {
                cfg.epHttpPort = portVal
            }
            if let encStr = firstCapture(in: js, pattern: #"var\s+page_data_encrypt\s*=\s*['"]?(\d+)['"]?\s*;"#) {
                cfg.pageDataEncrypt = (encStr == "1")
            }
            if let typeStr = firstCapture(in: js, pattern: #"var\s+encryption_type\s*=\s*['"]?(\d+)['"]?\s*;"#),
               let typeVal = Int(typeStr) {
                cfg.encryptionType = typeVal
            }
            if let keyStr = firstCapture(in: js, pattern: #"var\s+secret_key\s*=\s*['"]([^'"]*)['"]\s*;"#) {
                cfg.secretKey = keyStr
            }
        }

        // 2. 动态读取 loadConfig 中的方案索引、页面索引与编码参数
        let cfgUrl = "http://\(portalHost):\(cfg.epHttpPort)/eportal/portal/page/loadConfig"
            + "?callback=dr1002&program_index=&wlan_vlan_id=0"
            + "&wlan_user_ip=\(urlEncode(toBase64Utf8(clientIp)))"
            + "&wlan_user_ipv6=&wlan_user_ssid=&wlan_user_areaid=&wlan_ac_ip=&wlan_ap_mac=000000000000&gw_id="
            + "&jsVersion=4.X&v=\(Int.random(in: 500...10499))&lang=zh"
        let (cfgCode, cfgBody) = directGetText(cfgUrl, timeout: 4.0)
        if cfgCode == 200, let json = firstCapture(in: cfgBody, pattern: #"dr1002\s*\(\s*(\{.*\})\s*\)"#) {
            let progIdx = jsonValue(json, key: "program_index")
            let pageIdx = jsonValue(json, key: "page_index")
            let loginMethod = jsonValue(json, key: "login_method")
            let noFilter = jsonValue(json, key: "no_filter_accandpwd")
            let acctPrefix = jsonValue(json, key: "account_prefix")
            let acctSuffix = jsonValue(json, key: "account_suffix")
            let regMode = jsonValue(json, key: "register_mode")
            let acLogout = jsonValue(json, key: "ac_logout")

            if !progIdx.isEmpty { cfg.programIndex = progIdx }
            if !pageIdx.isEmpty { cfg.pageIndex = pageIdx }
            if !loginMethod.isEmpty { cfg.loginMethod = loginMethod }
            if !noFilter.isEmpty { cfg.noFilterAccAndPwd = (noFilter == "1") }
            if !acctPrefix.isEmpty { cfg.accountPrefix = (acctPrefix == "1") }
            cfg.accountSuffix = acctSuffix
            if !regMode.isEmpty { cfg.registerMode = regMode }
            if !acLogout.isEmpty { cfg.acLogout = acLogout }
        }

        return cfg
    }

    private static func buildPortalApiUrl(endpoint: String, data: [(String, String)], cfg: PortalConfig, clientIp: String) -> String {
        let xorKey: UInt8 = cfg.pageDataEncrypt
            ? computeXorKey(cfg.encryptionType == 1 ? cfg.secretKey : clientIp)
            : 0
        var parts: [String] = []
        parts.reserveCapacity(data.count + 3)
        for (k, rawVal) in data {
            let v = cfg.pageDataEncrypt ? xorHexEncode(rawVal, key: xorKey) : rawVal
            parts.append("\(urlEncode(k))=\(urlEncode(v))")
        }
        if cfg.pageDataEncrypt {
            parts.append("encrypt=1")
        }
        parts.append("v=\(Int.random(in: 500...10499))")
        parts.append("lang=zh")
        return "http://\(portalHost):\(cfg.epHttpPort)/eportal/portal/\(endpoint)?\(parts.joined(separator: "&"))"
    }

    // MARK: - 执行校园网 Portal 登录
    static func login(cred: SavedCredential, session: PortalSession) -> LoginResult {
        guard session.reachable, !session.clientIp.isEmpty else {
            return LoginResult(accepted: false, alreadyOnline: false, isAuthError: false, code: "unreachable",
                               message: "无法连接到校园网认证服务器 (\(portalHost))。")
        }

        let cfg = fetchPortalConfig(clientIp: session.clientIp)
        var account = cred.username
        if cfg.accountPrefix {
            account = ",0," + account
        }
        if !cfg.accountSuffix.isEmpty && !account.lowercased().hasSuffix(cfg.accountSuffix.lowercased()) {
            account += cfg.accountSuffix
        }
        let sendAccount = cfg.noFilterAccAndPwd ? toBase64Utf8(account) : account
        let sendPassword = cfg.noFilterAccAndPwd ? toBase64Utf8(cred.password) : cred.password

        let params: [(String, String)] = [
            ("callback", "dr1003"),
            ("login_method", cfg.loginMethod),
            ("is_base64encode", cfg.noFilterAccAndPwd ? "1" : "0"),
            ("user_account", sendAccount),
            ("user_password", sendPassword),
            ("wlan_user_ip", session.clientIp),
            ("wlan_user_ipv6", ""),
            ("wlan_user_mac", session.clientMac),
            ("wlan_vlan_id", "0"),
            ("wlan_ac_ip", ""),
            ("wlan_ac_name", ""),
            ("authex_enable", ""),
            ("terminal_type", "1"),
            ("lang", "zh"),
            ("jsVersion", jsVersion),
            ("program_index", cfg.programIndex),
            ("page_index", cfg.pageIndex)
        ]

        let url = buildPortalApiUrl(endpoint: "login", data: params, cfg: cfg, clientIp: session.clientIp)
        var (statusCode, body) = directGetText(url, timeout: 6.0)

        // 仅当新版接口不可用时兜底尝试旧版 801 接口
        if statusCode == 0 || statusCode == 404 {
            let legacyUrl = "\(legacyLoginBase)"
                + "&callback=dr1003&login_method=1"
                + "&user_account=\(urlEncode(account))"
                + "&user_password=\(urlEncode(cred.password))"
                + "&wlan_user_ip=\(urlEncode(session.clientIp))"
                + "&wlan_user_ipv6=&wlan_user_mac=\(urlEncode(session.clientMac))"
                + "&wlan_ac_ip=&wlan_ac_name=&jsVersion=3.3.2&v=\(Int.random(in: 500...10499))"
            (statusCode, body) = directGetText(legacyUrl, timeout: 6.0)
        }

        guard statusCode == 200 else {
            return LoginResult(accepted: false, alreadyOnline: false, isAuthError: false, code: "http_\(statusCode)",
                               message: "认证接口请求失败 (HTTP \(statusCode))。")
        }

        guard let json = firstCapture(in: body, pattern: #"dr1003\s*\(\s*(\{.*\})\s*\)"#) else {
            return LoginResult(accepted: false, alreadyOnline: false, isAuthError: false, code: "parse",
                               message: "认证服务器返回格式异常。")
        }

        let resultStr = jsonValue(json, key: "result")
        let retCode = jsonValue(json, key: "ret_code")
        let rawMsg = jsonValue(json, key: "msg")
        let errcode = jsonValue(json, key: "errcode")

        if resultStr == "1" || resultStr.lowercased() == "ok" {
            return LoginResult(accepted: true, alreadyOnline: false, isAuthError: false, code: "0",
                               message: "校园网登录成功 (IP: \(session.clientIp))。")
        }
        if retCode == "2" {
            return LoginResult(accepted: false, alreadyOnline: true, isAuthError: false, code: "2",
                               message: "当前 IP (\(session.clientIp)) 已在线。")
        }

        var detail = decodePortalMessage(rawMsg)
        if detail.isEmpty { detail = errcode }

        var hint: String
        switch retCode {
        case "1": hint = "账号或密码错误，或账号状态异常"
        case "3": hint = "校园网认证系统繁忙"
        case "5": hint = "Portal Challenge 失败"
        case "6": hint = "Portal Challenge 超时"
        case "7": hint = "RADIUS 认证被拒绝"
        case "8": hint = "RADIUS 认证超时"
        case "998": hint = "认证参数不完整"
        default: hint = "认证被拒绝 (代码 \(retCode.isEmpty ? "未知" : retCode))"
        }
        if !detail.isEmpty {
            hint += "（\(detail)）"
        }

        return LoginResult(accepted: false, alreadyOnline: false, isAuthError: retCode == "1", code: retCode, message: hint)
    }

    // MARK: - 真实注销本机（通过安大自助服务平台 RADIUS 强制踢本机下线）
    static func logoutThisDevice(cred: SavedCredential, session: PortalSession) -> LogoutResult {
        let targetIp = session.reachable ? session.clientIp : ""
        var kickedSessions: [String] = []
        var selfLoginOk = false
        var selfError = ""

        // 使用 ephemeral 默认隔离的内存 CookieStorage；注意直接实例化 HTTPCookieStorage() 会丢失所有 Cookie
        let selfSession = makeCookieRedirectSession(timeout: 6.0)
        defer { selfSession.invalidateAndCancel() }

        if let loginUrl = URL(string: "\(selfBase)/login/") {
            let (d1, _, _) = syncRequest(selfSession, request: URLRequest(url: loginUrl, timeoutInterval: 5.0))
            if let d1 = d1 {
                let html = decodeBody(d1)
                let checkcode = firstCapture(in: html, pattern: #"name="checkcode"\s+value="([^"]+)""#) ?? ""

                if let randUrl = URL(string: "\(selfBase)/login/randomCode?t=\(Int.random(in: 500...99999))") {
                    _ = syncRequest(selfSession, request: URLRequest(url: randUrl, timeoutInterval: 4.0))
                }

                if let verifyUrl = URL(string: "\(selfBase)/login/verify") {
                    var req = URLRequest(url: verifyUrl, timeoutInterval: 6.0)
                    req.httpMethod = "POST"
                    req.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
                    let md5Pass = md5Hex(cred.password)
                    let post = "foo=&bar=&checkcode=\(urlEncode(checkcode))&account=\(urlEncode(cred.username))&password=\(urlEncode(md5Pass))&code="
                    req.httpBody = post.data(using: .utf8)

                    let (d2, r2, _) = syncRequest(selfSession, request: req)
                    let finalUrl = r2?.url?.absoluteString ?? ""
                    let dashHtml = d2.map { decodeBody($0) } ?? ""
                    if finalUrl.lowercased().contains("/dashboard") || dashHtml.lowercased().contains("getonlinelist") {
                        selfLoginOk = true
                        if let listUrl = URL(string: "\(selfBase)/dashboard/getOnlineList") {
                            let (d3, _, _) = syncRequest(selfSession, request: URLRequest(url: listUrl, timeoutInterval: 5.0))
                            let listJson = d3.map { decodeBody($0) } ?? ""
                            for item in allMatches(in: listJson, pattern: #"\{[^{}]+\}"#) {
                                let itemIp = jsonValue(item, key: "ip")
                                let sid = jsonValue(item, key: "sessionId")
                                if !targetIp.isEmpty && itemIp.caseInsensitiveCompare(targetIp) == .orderedSame && !sid.isEmpty {
                                    if let offUrl = URL(string: "\(selfBase)/dashboard/tooffline?sessionid=\(urlEncode(sid))") {
                                        let (d4, _, _) = syncRequest(selfSession, request: URLRequest(url: offUrl, timeoutInterval: 6.0))
                                        let offResp = d4.map { decodeBody($0) } ?? ""
                                        if jsonValue(offResp, key: "success").lowercased() == "true" {
                                            kickedSessions.append(sid)
                                        }
                                    }
                                }
                            }
                        }
                    } else {
                        selfError = "自助服务平台登录失败（请确认账号密码正确）。"
                    }
                }
            } else {
                selfError = "连接自助服务平台 (172.16.254.19:8080) 失败。"
            }
        }

        // 补充调用新版 ePortal 注销接口
        if !targetIp.isEmpty {
            let cfg = fetchPortalConfig(clientIp: targetIp)
            let realMac = session.clientMac.isEmpty ? "000000000000" : session.clientMac
            for mode in [1, 0] {
                let params: [(String, String)] = [
                    ("callback", "dr1006"),
                    ("login_method", cfg.loginMethod),
                    ("user_account", cred.username),
                    ("user_password", cred.password),
                    ("ac_logout", String(mode)),
                    ("register_mode", cfg.registerMode),
                    ("wlan_user_ip", targetIp),
                    ("wlan_user_ipv6", ""),
                    ("wlan_vlan_id", "0"),
                    ("wlan_user_mac", realMac),
                    ("wlan_ac_ip", ""),
                    ("wlan_ac_name", ""),
                    ("jsVersion", jsVersion),
                    ("program_index", cfg.programIndex),
                    ("page_index", cfg.pageIndex)
                ]
                let url = buildPortalApiUrl(endpoint: "logout", data: params, cfg: cfg, clientIp: targetIp)
                _ = directGetText(url, timeout: 4.0)
            }
        }

        Thread.sleep(forTimeInterval: 1.5)
        let stillOnline = testInternetOnline()

        if !stillOnline {
            if !kickedSessions.isEmpty {
                return LogoutResult(success: true, alreadyOffline: false,
                                    message: "本机已成功注销下线（IP: \(targetIp)，会话 \(kickedSessions.joined(separator: ","))）。")
            }
            if selfLoginOk {
                return LogoutResult(success: true, alreadyOffline: true,
                                    message: "本机当前已处于离线状态（IP: \(targetIp.isEmpty ? "未知" : targetIp)）。")
            }
            return LogoutResult(success: true, alreadyOffline: false, message: "本机已注销下线，外网连接已断开。")
        }

        if !kickedSessions.isEmpty {
            return LogoutResult(success: false, alreadyOffline: false,
                                message: "已发送强制下线指令（会话 \(kickedSessions.joined(separator: ","))），但外网暂未断开，请稍后检测。")
        }
        if !selfError.isEmpty {
            return LogoutResult(success: false, alreadyOffline: false, message: "注销失败：\(selfError)")
        }
        return LogoutResult(success: false, alreadyOffline: false,
                            message: "未在自助服务在线列表中找到本机 IP（\(targetIp.isEmpty ? "未知" : targetIp)）。")
    }

    // MARK: - 工具函数
    private static func urlEncode(_ s: String) -> String {
        var allowed = CharacterSet.alphanumerics
        allowed.insert(charactersIn: "-._~")
        return s.addingPercentEncoding(withAllowedCharacters: allowed) ?? s
    }

    private static func md5Hex(_ text: String) -> String {
        let digest = Insecure.MD5.hash(data: Data(text.utf8))
        return digest.map { String(format: "%02x", $0) }.joined()
    }

    private static func decodePortalMessage(_ input: String) -> String {
        let trimmed = input.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return "" }
        // 新版 ePortal v4.5.2 直接返回明文 UTF-8 中文；仅当是纯 ASCII Base64 时尝试解码
        let isAsciiOnly = trimmed.unicodeScalars.allSatisfy { $0.value <= 127 }
        if isAsciiOnly && (trimmed.count % 4) == 0 && matches(trimmed, pattern: "^[A-Za-z0-9+/]+={0,2}$"),
           let data = Data(base64Encoded: trimmed) {
            let decoded = decodeBody(data).trimmingCharacters(in: .whitespacesAndNewlines)
            if !decoded.isEmpty { return decoded }
        }
        return trimmed
    }

    private static func isValidIPv4(_ ip: String) -> Bool {
        var addr = in_addr()
        return ip != "0.0.0.0" && ip.withCString { inet_pton(AF_INET, $0, &addr) == 1 }
    }

    private static func jsonValue(_ json: String, key: String) -> String {
        let escaped = NSRegularExpression.escapedPattern(for: key)
        let pattern = "\"\(escaped)\"\\s*:\\s*(?:\"([^\"]*)\"|([^,}\\s]+))"
        guard let regex = try? NSRegularExpression(pattern: pattern, options: []) else { return "" }
        let range = NSRange(json.startIndex..<json.endIndex, in: json)
        guard let m = regex.firstMatch(in: json, options: [], range: range) else { return "" }
        let g1 = m.range(at: 1)
        let g2 = m.range(at: 2)
        let picked = g1.location != NSNotFound ? g1 : g2
        guard picked.location != NSNotFound, let r = Range(picked, in: json) else { return "" }
        let val = String(json[r]).trimmingCharacters(in: .whitespacesAndNewlines)
        return val == "null" ? "" : val
    }

    private static func firstCapture(in text: String, pattern: String) -> String? {
        guard let regex = try? NSRegularExpression(pattern: pattern, options: [.dotMatchesLineSeparators]) else { return nil }
        let range = NSRange(text.startIndex..<text.endIndex, in: text)
        guard let m = regex.firstMatch(in: text, options: [], range: range), m.numberOfRanges > 1 else { return nil }
        let r = m.range(at: 1)
        guard r.location != NSNotFound, let sr = Range(r, in: text) else { return nil }
        return String(text[sr])
    }

    private static func allMatches(in text: String, pattern: String) -> [String] {
        guard let regex = try? NSRegularExpression(pattern: pattern, options: []) else { return [] }
        let range = NSRange(text.startIndex..<text.endIndex, in: text)
        return regex.matches(in: text, options: [], range: range).compactMap { m in
            Range(m.range, in: text).map { String(text[$0]) }
        }
    }

    private static func matches(_ text: String, pattern: String) -> Bool {
        return text.range(of: pattern, options: .regularExpression) != nil
    }
}
